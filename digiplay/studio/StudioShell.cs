using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Digiplay;
using Digiplay.Build;

namespace Digiplay.Studio;

// Digiplay Studio Native Host:
// Pencerenin %100'u saf 60 FPS oyun ekranidir; tum kontrol UI'i (Projects, Device, Theme,
// Hierarchy, Authored CSS, Generic Schema, Console, Build AOT) Web Studio (http://127.0.0.1:5159) uzerinden yurur.
// Native OverlayLayer'da yalniz F1 Inspect secim cercevesi + derleme hata seridi bulunur.
public sealed class StudioShell : IDisposable
{
    readonly Stage _stage;
    readonly string _gamesDir;
    readonly string _digiplayRoot;
    readonly StudioSettings _settings;
    readonly AssetDatabase _studioAssets;

    Box _overlayRoot;
    Box _errorBanner;
    Label _errorText;
    Box _inspectHighlight;

    HotReloadHost _activeHost;
    int _deviceIdx;
    bool _portrait;
    string _activeTheme = "";

    bool _inspectMode;
    Node _inspectedNode;
    bool _consoleOpen;

    volatile bool _aotBuilding;
    volatile string _aotStatus = "";
    volatile string _aotError;

    float _fpsAccum;
    int _fpsFrames;
    float _fpsDisplay = 60f;

    public HotReloadHost ActiveHost => _activeHost;
    public DevicePreset CurrentDevice => DevicePresets.All[_deviceIdx];
    public bool Portrait => _portrait;
    public string ActiveTheme => _activeTheme;
    public bool InspectMode => _inspectMode;
    public Node InspectedNode => _inspectedNode;
    public bool ConsoleOpen => _consoleOpen;
    public float Fps => _fpsDisplay;
    public bool AotBuilding => _aotBuilding;
    public string AotStatus => _aotStatus;
    public string LastError => _aotError ?? _activeHost?.LastError ?? "";
    public string WebInspectorUrl { get; set; } = "http://127.0.0.1:5159/";

    public StudioShell(Stage stage, string gamesDir, string digiplayRoot = null)
    {
        _stage = stage;
        _gamesDir = Path.GetFullPath(gamesDir);
        _digiplayRoot = digiplayRoot ?? Path.GetFullPath(Path.Combine(_gamesDir, ".."));
        _settings = StudioSettings.Load();
        _studioAssets = new AssetDatabase(new LooseFileSource(_gamesDir));
        AssetCodec.Install(_studioAssets);

        EnsureStudioFont();
        BuildMinimalOverlay();
    }

    void EnsureStudioFont()
    {
        if (Fonts.Default != null) return;
        string sharedReg = Path.Combine(_digiplayRoot, "shared", "fonts", "Digitoy-Regular.ttf");
        string fontPath = File.Exists(sharedReg)
            ? sharedReg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf");
        if (!File.Exists(fontPath)) return;

        string artDir = Path.Combine(Path.GetTempPath(), "DigiplayStudio", "studio_font");
        Directory.CreateDirectory(artDir);
        const string key = "studio.ttf";
        string outBase = Path.Combine(artDir, key);
        if (!File.Exists(outBase + ".font") || !File.Exists(outBase + ".sprites") || !File.Exists(outBase + ".sheet.png"))
        {
            var baked = FontBaker.Bake(fontPath, key);
            File.WriteAllBytes(outBase + ".font", baked.FontBytes);
            File.WriteAllBytes(outBase + ".sprites", baked.TableBytes);
            File.WriteAllBytes(outBase + ".sheet.png", baked.SheetPng);
        }
        BuildPipeline.LoadBakedFont(_studioAssets, artDir, key, "studio");
    }

    void BuildMinimalOverlay()
    {
        _overlayRoot = new Box { Name = "StudioOverlay", FitScreen = true };
        _stage.HostOverlay.AddChild(_overlayRoot);

        // Yalniz derleme/AOT hatasi varken gorunen ince kirmizi serit
        _errorBanner = _overlayRoot.AddChild(new Box
        {
            Name = "ErrorBanner",
            IgnoreLayout = true,
            AnchorMin = new Vec2(0f, 0f),
            AnchorMax = new Vec2(1f, 0f),
            Pivot = new Vec2(0.5f, 0f),
            Height = 32,
            Padding = new Vec4(14, 0, 14, 0),
            Layout = LayoutMode.Horizontal,
            AlignChildren = LayoutAlign.Center,
            Fill = new Gradient(new Color(145, 28, 38, 240)),
            Visible = false
        });
        _errorText = _errorBanner.AddChild(new Label("", 13f)
        {
            TextFill = new Gradient(new Color(255, 232, 235, 255)),
            TextEllipsis = true
        });

        // F1 Element Inspector secim cercevesi
        _inspectHighlight = _overlayRoot.AddChild(new Box
        {
            Name = "InspectHighlight",
            IgnoreLayout = true,
            Pivot = new Vec2(0f, 0f),
            AnchorMin = new Vec2(0f, 0f),
            AnchorMax = new Vec2(0f, 0f),
            Fill = new Gradient(new Color(62, 180, 255, 42)),
            Border = new Vec4(2, 2, 2, 2),
            BorderFill = new Gradient(new Color(62, 195, 255, 255)),
            Visible = false
        });
    }

    public List<(string Name, string Path)> ListProjects()
    {
        var list = new List<(string Name, string Path)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(_gamesDir))
        {
            foreach (string sub in Directory.GetDirectories(_gamesDir))
            {
                string full = Path.GetFullPath(sub);
                if (File.Exists(Path.Combine(full, "digiplay.json")) && seen.Add(full))
                    list.Add((ProjectConfig.LoadOrDefault(full).Name, full));
            }
        }
        foreach (string r in _settings.RecentProjects)
        {
            string full = Path.GetFullPath(r);
            if (Directory.Exists(full) && File.Exists(Path.Combine(full, "digiplay.json")) && seen.Add(full))
                list.Add((ProjectConfig.LoadOrDefault(full).Name, full));
        }
        return list;
    }

    public bool OpenProject(string projectDir)
    {
        projectDir = Path.GetFullPath(projectDir);
        if (!Directory.Exists(projectDir)) return false;

        CloseActiveProject();
        _aotError = null;
        _aotStatus = "";
        _activeTheme = ProjectConfig.LoadOrDefault(projectDir).ActiveTheme ?? "";
        _activeHost = new HotReloadHost(projectDir, _stage) { ThemeOverride = _activeTheme };
        _activeHost.Reloaded += OnProjectReloaded;

        bool ok = _activeHost.CompileAndLoad();
        _activeHost.StartWatching();
        _settings.RecordRecent(projectDir);
        _settings.Save();
        SyncErrorBanner();
        return ok;
    }

    public bool CreateAndOpenProject(string name)
    {
        string safe = DependencyGraph.ToIdentifier(string.IsNullOrWhiteSpace(name) ? "NewGame" : name);
        string dir = Path.Combine(_gamesDir, safe.ToLowerInvariant());
        int n = 2;
        while (Directory.Exists(dir)) dir = Path.Combine(_gamesDir, safe.ToLowerInvariant() + "_" + (n++));
        ProjectScaffolder.CreateProject(dir, safe);
        return OpenProject(dir);
    }

    public void CloseActiveProject()
    {
        _inspectedNode = null;
        if (_activeHost != null)
        {
            _activeHost.Reloaded -= OnProjectReloaded;
            _activeHost.Dispose();
            _activeHost = null;
        }
        _stage.Goto(null);
    }

    void OnProjectReloaded(bool ok)
    {
        _inspectedNode = null;
        SyncErrorBanner();
    }

    void SyncErrorBanner()
    {
        string err = LastError;
        bool hasErr = !string.IsNullOrEmpty(err);
        _errorBanner.Visible = hasErr;
        if (hasErr) _errorText.Text = err;
    }

    public void SetDevice(string name, bool portrait)
    {
        int idx = DevicePresets.FindIndex(name);
        if (idx >= 0) _deviceIdx = idx;
        _portrait = portrait;
    }

    public void SetTheme(string theme)
    {
        _activeTheme = theme ?? "";
        if (_activeHost != null)
        {
            _activeHost.ThemeOverride = _activeTheme;
            _activeHost.CompileAndLoad();
        }
    }

    public List<string> AvailableThemes()
        => _activeHost != null ? _activeHost.AvailableThemes() : new List<string> { "" };

    public int ReplayAnimations() => ReplayRecursive(_stage.Root);

    static int ReplayRecursive(Node n)
    {
        int c = 0;
        if (n is UiView v) { v.ReplayAnimations(); c++; }
        for (int i = 0; i < n.ChildCount; i++) c += ReplayRecursive(n.ChildAt(i));
        return c;
    }

    public void ToggleInspect() => SetInspectMode(!_inspectMode);

    public void SetInspectMode(bool enabled)
    {
        _inspectMode = enabled;
        if (!_inspectMode)
        {
            _inspectedNode = null;
            _inspectHighlight.Visible = false;
        }
    }

    public void SelectNode(Node n)
    {
        _inspectedNode = n;
        if (n != null && !_inspectMode) _inspectMode = true;
        UpdateInspectorOverlay();
    }

    public void ToggleConsole() => _consoleOpen = !_consoleOpen;

    public bool StartAotBuild()
    {
        if (_aotBuilding || _activeHost == null) return false;
        string projRoot = _activeHost.ProjectRoot;
        string entry = _activeHost.EntryTypeFullName;
        if (string.IsNullOrEmpty(entry)) return false;

        _aotBuilding = true;
        _aotError = null;
        _aotStatus = "Building AOT...";
        ThreadPool.QueueUserWorkItem(_ =>
        {
            var r = ReleaseBuilder.BuildAot(_digiplayRoot, projRoot, entry, _activeTheme);
            _aotBuilding = false;
            _aotStatus = r.Success ? $"AOT OK -> {Path.GetFileName(r.OutputExe)}" : "AOT FAILED";
            _aotError = r.Success ? null : r.Error;
        });
        return true;
    }

    public bool TryInspectTap(float x, float y)
    {
        if (!_inspectMode) return false;
        float gx = x, gy = y;
        if (_stage.HasGameViewport && _stage.GameRectW > 0f && _stage.GameRectH > 0f)
        {
            if (x < _stage.GameRectX || x > _stage.GameRectX + _stage.GameRectW
                || y < _stage.GameRectY || y > _stage.GameRectY + _stage.GameRectH)
                return false;
            gx = (x - _stage.GameRectX) / _stage.GameRectW * _stage.ViewportWidth;
            gy = (y - _stage.GameRectY) / _stage.GameRectH * _stage.ViewportHeight;
        }

        var list = _stage.ResolveDrawList();
        var ray = new Ray { Origin = new Vec3(gx, gy, -16384f), Dir = new Vec3(0f, 0f, 1f) };
        Node best = null;
        int bestOrder = int.MinValue, bestPaint = int.MinValue;

        for (int i = 0; i < list.Count; i++)
        {
            var n = list[i];
            if (n == null || n.IsDestroyed || !n.Visible || n.EffectiveAlpha <= 0f) continue;
            if (n == _stage.Root || n is Scene) continue;
            if (IsDescendantOf(n, _overlayRoot)) continue;
            if (!n.HitTest(in ray, out _, out _)) continue;
            if (best == null || n.EffectiveOrder > bestOrder || (n.EffectiveOrder == bestOrder && n.PaintOrder > bestPaint))
            {
                best = n;
                bestOrder = n.EffectiveOrder;
                bestPaint = n.PaintOrder;
            }
        }

        _inspectedNode = best;
        UpdateInspectorOverlay();
        return true;
    }

    static bool IsDescendantOf(Node n, Node ancestor)
    {
        for (var p = n; p != null; p = p.Parent)
            if (p == ancestor) return true;
        return false;
    }

    void UpdateInspectorOverlay()
    {
        var n = _inspectedNode;
        if (!_inspectMode || n == null || n.IsDestroyed || !n.GetLocalBounds(out var c, out var h))
        {
            _inspectHighlight.Visible = false;
            return;
        }
        ref var wm = ref n.GetWorldMatrix();
        var p0 = Mat4.TransformPoint(ref wm, new Vec3(c.x - h.x, c.y - h.y, 0f));
        var p1 = Mat4.TransformPoint(ref wm, new Vec3(c.x + h.x, c.y + h.y, 0f));
        float rx = MathF.Min(p0.x, p1.x), ry = MathF.Min(p0.y, p1.y);
        float w = MathF.Abs(p1.x - p0.x), hh = MathF.Abs(p1.y - p0.y);

        float sx = rx, sy = ry, sw = w, sh = hh;
        if (_stage.HasGameViewport && _stage.ViewportWidth > 0f && _stage.ViewportHeight > 0f)
        {
            float kx = _stage.GameRectW / _stage.ViewportWidth;
            float ky = _stage.GameRectH / _stage.ViewportHeight;
            sx = _stage.GameRectX + rx * kx;
            sy = _stage.GameRectY + ry * ky;
            sw = w * kx;
            sh = hh * ky;
        }
        _inspectHighlight.AnchoredPos = new Vec2(sx, sy);
        _inspectHighlight.Width = sw;
        _inspectHighlight.Height = sh;
        _inspectHighlight.Visible = true;
    }

    public void Tick(float dt, float windowW, float windowH)
    {
        _studioAssets.Tick(4, dt);
        _activeHost?.Poll();
        _activeHost?.Assets.Tick(4, dt);
        SyncErrorBanner();

        if (_inspectMode && _inspectedNode != null)
            UpdateInspectorOverlay();

        // Pencerenin %100'u saf oyun alani (toolbar yok!)
        float availW = MathF.Max(1f, windowW);
        float availH = MathF.Max(1f, windowH);
        CurrentDevice.Resolve(_portrait, availW, availH, out float vw, out float vh);
        _stage.Resize(vw, vh);
        _stage.SetOverlayOrtho(availW, availH);

        float devAspect = vw / MathF.Max(1f, vh);
        float availAspect = availW / availH;
        float fitW, fitH;
        if (availAspect > devAspect) { fitH = availH; fitW = availH * devAspect; }
        else { fitW = availW; fitH = availW / devAspect; }
        float lx = (availW - fitW) * 0.5f;
        float ly = (availH - fitH) * 0.5f;
        float pr = MathF.Max(1f, Screen.pixelRatio);
        _stage.SetGameViewport(
            (int)MathF.Round(lx * pr), (int)MathF.Round(ly * pr),
            Math.Max(1, (int)MathF.Round(fitW * pr)), Math.Max(1, (int)MathF.Round(fitH * pr)),
            lx, ly, fitW, fitH);

        _fpsAccum += dt;
        _fpsFrames++;
        if (_fpsAccum >= 0.5f)
        {
            _fpsDisplay = _fpsFrames / _fpsAccum;
            _fpsAccum = 0f;
            _fpsFrames = 0;
        }
    }

    public void Dispose() => CloseActiveProject();
}