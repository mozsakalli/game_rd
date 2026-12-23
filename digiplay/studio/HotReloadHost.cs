using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using Digiplay;
using Digiplay.Board;
using Digiplay.Build;

namespace Digiplay.Studio;

sealed class GameLoadContext : AssemblyLoadContext
{
    public GameLoadContext() : base(isCollectible: true) { }
    protected override Assembly Load(AssemblyName assemblyName) => null;
}

// Oyun klasorunu izler, .html/.css/.cs/asset degisiminde in-process Roslyn -> ALC hot-reload yapar.
// Derleme hatasi olursa eski calisan sahne bozulmaz; LastError dolar ve Studio banner'inda gorunur.
public sealed class HotReloadHost : IDisposable
{
    readonly string _projectRoot;
    readonly string _sharedAssetsDir;
    readonly Stage _stage;
    readonly AssetDatabase _assets;

    GameLoadContext _alc;
    FileSystemWatcher _watcher;
    FileSystemWatcher _sharedFxWatcher;
    volatile bool _dirty;
    volatile bool _fxDirty;
    long _lastChangeTicks;

    public string ProjectRoot => _projectRoot;
    public string ProjectName { get; private set; }
    public string EntryTypeFullName { get; private set; }
    public string ThemeOverride { get; set; } // null = digiplay.json degeri, "" = default, "xmas" = tema
    public int ReloadCount { get; private set; }
    public long LastElapsedMs { get; private set; }
    public string LastError { get; private set; }
    public bool IsLoaded => _alc != null;
    public AssetDatabase Assets => _assets;

    public event Action<bool> Reloaded;

    public HotReloadHost(string projectRoot, Stage stage)
    {
        _projectRoot = Path.GetFullPath(projectRoot);
        _stage = stage;
        var cfg = ProjectConfig.LoadOrDefault(_projectRoot);
        ProjectName = cfg.Name;
        AppInfo.Set(cfg.Name, cfg.Version, cfg.BuildNumber, cfg.BundleId, cfg.GameId);
        string srcDir = Path.Combine(_projectRoot, "src");
        _sharedAssetsDir = BuildPipeline.FindBoardAssetsDir(_projectRoot);
        _assets = new AssetDatabase(new LooseFileSource(srcDir, _sharedAssetsDir));
        AssetCodec.Install(_assets);
    }

    public List<string> AvailableThemes()
    {
        var list = new List<string> { "" }; // "" = Default
        string dir = Path.Combine(_projectRoot, "src", "themes");
        if (Directory.Exists(dir))
        {
            foreach (string sub in Directory.GetDirectories(dir))
                list.Add(Path.GetFileName(sub));
        }
        return list;
    }

    public void StartWatching()
    {
        if (_watcher != null) return;
        _watcher = new FileSystemWatcher(_projectRoot)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime
        };
        _watcher.Changed += OnFsEvent;
        _watcher.Created += OnFsEvent;
        _watcher.Renamed += OnFsEvent;
        _watcher.Deleted += OnFsEvent;
        _watcher.EnableRaisingEvents = true;

        // Ortak board/assets/*.fx degisikliklerini izle: sahneyi sifirlamadan canli shader yenile.
        if (!string.IsNullOrEmpty(_sharedAssetsDir) && Directory.Exists(_sharedAssetsDir))
        {
            _sharedFxWatcher = new FileSystemWatcher(_sharedAssetsDir, "*.fx")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime
            };
            _sharedFxWatcher.Changed += OnSharedFxEvent;
            _sharedFxWatcher.Created += OnSharedFxEvent;
            _sharedFxWatcher.Renamed += OnSharedFxEvent;
            _sharedFxWatcher.EnableRaisingEvents = true;
        }
    }

    void OnSharedFxEvent(object sender, FileSystemEventArgs e)
    {
        _lastChangeTicks = Environment.TickCount64;
        _fxDirty = true;
    }

    void OnFsEvent(object sender, FileSystemEventArgs e)
    {
        string rel = Path.GetRelativePath(_projectRoot, e.FullPath).Replace('\\', '/');
        if (rel.StartsWith("library/", StringComparison.OrdinalIgnoreCase)
            || rel.StartsWith("Build/", StringComparison.OrdinalIgnoreCase)
            || rel.StartsWith("bin/", StringComparison.OrdinalIgnoreCase)
            || rel.StartsWith("obj/", StringComparison.OrdinalIgnoreCase))
            return;
        string ext = Path.GetExtension(rel).ToLowerInvariant();
        if (ext == ".fx")
        {
            _lastChangeTicks = Environment.TickCount64;
            _fxDirty = true;
            return;
        }
        if (ext is ".html" or ".css" or ".cs" or ".json" or ".csv" or ".png" or ".jpg" or ".svg" or ".ttf" or ".otf")
        {
            _lastChangeTicks = Environment.TickCount64;
            _dirty = true;
        }
    }

    public void Poll()
    {
        if (!_dirty && !_fxDirty) return;
        if (Environment.TickCount64 - _lastChangeTicks < 150) return;
        if (_fxDirty)
        {
            _fxDirty = false;
            int n = _assets.ReloadEffects();
            if (n > 0) Log.Info("hotreload", $"Reloaded {n} .fx effect(s) live");
        }
        if (_dirty)
        {
            _dirty = false;
            CompileAndLoad();
        }
    }

    // Reload sirasinda korunacak Host-ALC oturum durumu (eski oyun ALC'sine HIC referans tutmaz -> leak yok).
    readonly struct HotState
    {
        public readonly string SceneTypeName;
        public readonly BoardClient Client;
        public readonly Dictionary<string, Vec2> ScrollOffsets;

        public HotState(string sceneTypeName, BoardClient client, Dictionary<string, Vec2> scrollOffsets)
        {
            SceneTypeName = sceneTypeName;
            Client = client;
            ScrollOffsets = scrollOffsets;
        }
    }

    HotState CaptureHotState()
    {
        var cur = _stage.CurrentScene;
        if (cur == null) return default;
        string typeName = cur.GetType().FullName;
        var client = ExtractBoardClient(cur);
        var scrolls = new Dictionary<string, Vec2>(StringComparer.Ordinal);
        CollectScrollOffsets(cur, scrolls);
        return new HotState(typeName, client, scrolls);
    }

    static BoardClient ExtractBoardClient(Node node)
    {
        if (node == null) return null;
        if (node is LobbyScreenBase lb && lb.Client != null) return lb.Client;
        if (node is LoginScreenBase lg && lg.Client != null) return lg.Client;
        var t = node.GetType();
        var prop = t.GetProperty("Client", BindingFlags.Public | BindingFlags.Instance);
        if (prop != null && typeof(BoardClient).IsAssignableFrom(prop.PropertyType))
        {
            if (prop.GetValue(node) is BoardClient bc) return bc;
        }
        var fld = t.GetField("Client", BindingFlags.Public | BindingFlags.Instance);
        if (fld != null && typeof(BoardClient).IsAssignableFrom(fld.FieldType))
        {
            if (fld.GetValue(node) is BoardClient bc) return bc;
        }
        for (int i = 0; i < node.ChildCount; i++)
        {
            var found = ExtractBoardClient(node.ChildAt(i));
            if (found != null) return found;
        }
        return null;
    }

    static void CollectScrollOffsets(Node node, Dictionary<string, Vec2> dst)
    {
        if (node is ScrollBox sb && !string.IsNullOrEmpty(sb.Name))
            dst[sb.Name] = sb.ScrollOffset;
        for (int i = 0; i < node.ChildCount; i++)
            CollectScrollOffsets(node.ChildAt(i), dst);
    }

    static void RestoreScrollOffsets(Node node, Dictionary<string, Vec2> src)
    {
        if (src == null || src.Count == 0 || node == null) return;
        if (node is ScrollBox sb && !string.IsNullOrEmpty(sb.Name) && src.TryGetValue(sb.Name, out var off))
            sb.ScrollOffset = off;
        for (int i = 0; i < node.ChildCount; i++)
            RestoreScrollOffsets(node.ChildAt(i), src);
    }

    bool TryRestoreHotState(Assembly asm, in HotState state)
    {
        if (string.IsNullOrEmpty(state.SceneTypeName))
            return false;
        var sceneType = asm.GetType(state.SceneTypeName);
        if (sceneType == null || sceneType.IsAbstract || !typeof(Node).IsAssignableFrom(sceneType))
            return false;

        // Yeni ALC'nin BoardDialogs fabrikalarini kaydet (eski ALC delegesi kalmasin).
        var bdType = asm.GetType("BoardDialogs");
        if (bdType == null)
        {
            foreach (var t in asm.GetTypes())
                if (t.Name == "BoardDialogs" && t.IsAbstract && t.IsSealed) { bdType = t; break; }
        }
        bdType?.GetMethod("Register", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null)?.Invoke(null, null);
        Dialogs.Bind(_stage);

        Node nextScene = null;
        if (state.Client != null)
        {
            var ctorClient = sceneType.GetConstructor(new[] { typeof(BoardClient) });
            if (ctorClient != null)
                nextScene = (Node)ctorClient.Invoke(new object[] { state.Client });
        }
        if (nextScene == null)
        {
            var ctorEmpty = sceneType.GetConstructor(Type.EmptyTypes);
            if (ctorEmpty == null) return false;
            nextScene = (Node)ctorEmpty.Invoke(null);
            if (state.Client != null)
            {
                var prop = sceneType.GetProperty("Client", BindingFlags.Public | BindingFlags.Instance);
                if (prop != null && prop.CanWrite && typeof(BoardClient).IsAssignableFrom(prop.PropertyType))
                    prop.SetValue(nextScene, state.Client);
            }
        }

        _stage.Goto(nextScene);
        RestoreScrollOffsets(nextScene, state.ScrollOffsets);
        return true;
    }

    public bool CompileAndLoad(bool preserveState = true)
    {
        var result = GameCompiler.Compile(_projectRoot, themeOverride: ThemeOverride);
        LastElapsedMs = result.ElapsedMs;
        if (!result.Success)
        {
            LastError = string.Join(" | ", result.Errors);
            for (int i = 0; i < result.Errors.Count; i++)
                Log.Error("hotreload", result.Errors[i]);
            Reloaded?.Invoke(false);
            return false;
        }

        LoadProjectFonts();
        LoadProjectLocales();
        _assets.ReloadEffects();
        UiView.DefaultAssets = _assets;

        var nextAlc = new GameLoadContext();
        try
        {
            using var ms = new MemoryStream(result.AssemblyBytes);
            var asm = nextAlc.LoadFromStream(ms);

            IGameEntry entry = FindEntry(asm, out string entryFullName);
            if (entry == null)
            {
                nextAlc.Unload();
                LastError = "No IGameEntry implementation found in game assembly.";
                Log.Error("hotreload", LastError);
                Reloaded?.Invoke(false);
                return false;
            }
            EntryTypeFullName = entryFullName;

            // Unload oncesi aktif ekran tipi + Host-ALC BoardClient oturumunu yakala (eski ALC referansi yok).
            HotState prevState = preserveState && ReloadCount > 0 ? CaptureHotState() : default;

            _stage.Goto(null);
            _stage.Root.RemoveAllChildren();
            var oldAlc = _alc;
            _alc = nextAlc;
            oldAlc?.Unload();

            bool restored = preserveState && TryRestoreHotState(asm, in prevState);
            if (!restored)
                entry.Start(_stage, _assets);

            ReloadCount++;
            LastError = null;
            Log.Info("hotreload", $"Reloaded '{ProjectName}' #{ReloadCount} in {result.ElapsedMs}ms" + (restored ? $" (restored {prevState.SceneTypeName})" : ""));
            Reloaded?.Invoke(true);
            return true;
        }
        catch (Exception ex)
        {
            nextAlc.Unload();
            LastError = $"{ex.GetType().Name}: {ex.Message}";
            Log.Error("hotreload", "Load failed: " + LastError);
            Reloaded?.Invoke(false);
            return false;
        }
    }

    LocalizationTable _sharedLoc;
    LocalizationTable _hostLoc;

    void LoadProjectLocales()
    {
        if (_hostLoc != null) { Localize.RemoveScope(_hostLoc); _hostLoc = null; }
        if (_sharedLoc != null) { Localize.RemoveScope(_sharedLoc); _sharedLoc = null; }

        // 1) Ortak board/assets/locales/common.csv (dusuk oncelik — taban)
        string sharedDir = BuildPipeline.FindBoardAssetsDir(_projectRoot);
        if (sharedDir != null)
        {
            string commonPath = Path.Combine(sharedDir, "locales", "common.csv");
            if (File.Exists(commonPath))
            {
                _sharedLoc = LocaleCsv.Parse(File.ReadAllText(commonPath));
                Localize.AddScope(_sharedLoc, highPriority: false);
            }
        }

        // 2) Oyunun kendi src/locales/strings.csv (yuksek oncelik — ortak key'leri ezebilir)
        string locPath = Path.Combine(_projectRoot, "src", LocaleCsv.DefaultPath.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(locPath))
        {
            _hostLoc = LocaleCsv.Parse(File.ReadAllText(locPath));
            Localize.AddScope(_hostLoc, highPriority: true);
            // Oyunun kaynak dilini aktif dil yap ki ortak common.csv ile karisik dil cikmasin
            if (string.IsNullOrEmpty(Localize.Language) && _hostLoc.Languages.Count > 0)
                Localize.Language = _hostLoc.Languages[0];
        }
    }

    void LoadProjectFonts()
    {
        var cfg = ProjectConfig.LoadOrDefault(_projectRoot);
        if (string.Equals(cfg.Camera, "fit-perspective", StringComparison.OrdinalIgnoreCase))
            _stage.UseFitPerspective(cfg.DesignWidth, cfg.DesignHeight, cfg.Fov);
        else
            _stage.UsePixelOrtho();

        string artDir = Path.Combine(_projectRoot, "library", "artifacts");
        BuildPipeline.LoadAllBakedFonts(_assets, artDir, cfg);
    }

    static IGameEntry FindEntry(Assembly asm, out string fullName)
    {
        fullName = null;
        foreach (var t in asm.GetTypes())
            if (!t.IsAbstract && typeof(IGameEntry).IsAssignableFrom(t))
            {
                fullName = t.FullName;
                return (IGameEntry)Activator.CreateInstance(t);
            }
        return null;
    }

    public void Dispose()
    {
        if (_hostLoc != null) { Localize.RemoveScope(_hostLoc); _hostLoc = null; }
        if (_watcher != null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }
        if (_sharedFxWatcher != null)
        {
            _sharedFxWatcher.EnableRaisingEvents = false;
            _sharedFxWatcher.Dispose();
            _sharedFxWatcher = null;
        }
        _stage.Goto(null);
        _alc?.Unload();
        _alc = null;
    }
}
