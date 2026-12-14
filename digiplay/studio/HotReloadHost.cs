using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using Digiplay;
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
    readonly Stage _stage;
    readonly AssetDatabase _assets;

    GameLoadContext _alc;
    FileSystemWatcher _watcher;
    volatile bool _dirty;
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
        string srcDir = Path.Combine(_projectRoot, "src");
        _assets = new AssetDatabase(new LooseFileSource(srcDir));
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
        if (ext is ".html" or ".css" or ".cs" or ".json" or ".csv" or ".png" or ".jpg" or ".svg" or ".ttf" or ".otf")
        {
            _lastChangeTicks = Environment.TickCount64;
            _dirty = true;
        }
    }

    public void Poll()
    {
        if (!_dirty) return;
        if (Environment.TickCount64 - _lastChangeTicks < 150) return;
        _dirty = false;
        CompileAndLoad();
    }

    public bool CompileAndLoad()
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

            _stage.Goto(null);
            _stage.DialogLayer.RemoveAllChildren();
            var oldAlc = _alc;
            _alc = nextAlc;
            oldAlc?.Unload();

            entry.Start(_stage, _assets);
            ReloadCount++;
            LastError = null;
            Log.Info("hotreload", $"Reloaded '{ProjectName}' #{ReloadCount} in {result.ElapsedMs}ms");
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

    LocalizationTable _hostLoc;

    void LoadProjectLocales()
    {
        if (_hostLoc != null) { Localize.RemoveScope(_hostLoc); _hostLoc = null; }
        string locPath = Path.Combine(_projectRoot, "src", LocaleCsv.DefaultPath.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(locPath))
        {
            _hostLoc = LocaleCsv.Parse(File.ReadAllText(locPath));
            Localize.AddScope(_hostLoc);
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
        _stage.Goto(null);
        _alc?.Unload();
        _alc = null;
    }
}
