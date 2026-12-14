using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Digiplay;
using Digiplay.Build;

namespace Digiplay.Studio;

// Digiplay Studio kabugu: tamamen Digiplay'in kendi Box/LayoutBox motoruyla cizilir (dogfooding).
// - Proje Launcher ekrani (kesfedilen + son projeler + "+ New Project")
// - Ince ust Toolbar (38px, F12 ile gizlenebilir): Projects, Device/Orientation, Theme, Replay, Speed, FPS
// - Kirmizi derleme hatasi banner'i (oyun cokmeden ustte gorunur, duzelince kaybolur)
public sealed class StudioShell : IDisposable
{
    public const float ToolbarHeight = 38f;

    readonly Stage _stage;
    readonly string _digiplayRoot;
    readonly string _gamesDir;
    readonly StudioSettings _settings;
    readonly AssetDatabase _studioAssets;

    HotReloadHost _activeHost;
    int _deviceIdx;
    bool _portrait;
    bool _toolbarVisible = true;
    int _themeIdx;
    List<string> _themes = new() { "" };

    // F1 Element Inspector
    bool _inspectMode;
    Node _inspectedNode;
    Box _inspectHighlight;
    VBox _inspectCard;
    Label _inspectTitle;
    Label _inspectBody;
    Box _btnOpenHtml;
    Box _btnOpenCss;
    Box _btnInspect;

    // F2 Canli Konsol & Fault Cekmecesi
    bool _consoleOpen;
    LogLevel _logFilter = LogLevel.Info;
    VBox _consoleDrawer;
    Label _consoleText;
    Box _btnLogs;
    readonly LogEntry[] _logBuf = new LogEntry[64];
    int _lastLogCount = -1;

    // Arka plan AOT Build
    Box _btnBuild;
    volatile bool _buildingAot;
    volatile string _buildDoneStatus;
    volatile string _buildDoneError;

    // Overlay UI elemanlari
    Box _overlayRoot;
    HBox _toolbar;
    Box _errorBanner;
    Label _errorText;
    Label _lblProject;
    Box _btnDevice;
    Box _btnOrient;
    Box _btnTheme;
    Box _btnSpeed;
    Label _lblFps;

    // FPS olcumu
    float _fpsAccum;
    int _fpsFrames;
    float _fpsDisplay;

    public HotReloadHost ActiveHost => _activeHost;
    public DevicePreset CurrentDevice => DevicePresets.All[_deviceIdx];
    public bool Portrait => _portrait;
    public bool ToolbarVisible => _toolbarVisible;
    public bool InspectMode => _inspectMode;
    public bool ConsoleOpen => _consoleOpen;
    public Node InspectedNode => _inspectedNode;

    public StudioShell(Stage stage, string gamesDir, string digiplayRoot = null)
    {
        _stage = stage;
        _gamesDir = gamesDir;
        _digiplayRoot = digiplayRoot ?? (string.IsNullOrEmpty(gamesDir) ? "" : Path.GetFullPath(Path.Combine(gamesDir, "..")));
        _settings = StudioSettings.Load();
        _deviceIdx = DevicePresets.FindIndex(_settings.LastDevice);
        _portrait = _settings.Portrait;

        string cacheDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Digiplay", "studio_font");
        Directory.CreateDirectory(cacheDir);
        _studioAssets = new AssetDatabase(new LooseFileSource(cacheDir));
        AssetCodec.Install(_studioAssets);
        EnsureStudioFont(cacheDir);

        BuildOverlay();
    }

    void EnsureStudioFont(string cacheDir)
    {
        try
        {
            string sysFont = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf");
            if (!File.Exists(sysFont)) return;

            string key = "studio.ttf";
            string outBase = Path.Combine(cacheDir, key);
            string fontPath = outBase + ".font";
            string tablePath = outBase + ".sprites";
            string sheetPath = outBase + ".sheet.png";

            if (!File.Exists(fontPath) || !File.Exists(tablePath) || !File.Exists(sheetPath))
            {
                var baked = FontBaker.Bake(sysFont, key, sdfSize: 32f);
                File.WriteAllBytes(fontPath, baked.FontBytes);
                File.WriteAllBytes(tablePath, baked.TableBytes);
                File.WriteAllBytes(sheetPath, baked.SheetPng);
            }
            BuildPipeline.LoadBakedFont(_studioAssets, cacheDir, key, "main");
        }
        catch (Exception ex)
        {
            Log.Warn("studio", "Studio font init skipped: " + ex.Message);
        }
    }

    void BuildOverlay()
    {
        _overlayRoot = _stage.OverlayLayer.AddChild(new VBox
        {
            Name = "StudioOverlay",
            FitScreen = true,
            SortingOrder = 100
        });

        _toolbar = _overlayRoot.AddChild(new HBox
        {
            Name = "StudioToolbar",
            Height = ToolbarHeight,
            AlignSelf = LayoutAlignSelf.Stretch,
            AlignChildren = LayoutAlign.Center,
            Padding = new Vec4(10, 4, 10, 4),
            Spacing = 8,
            Fill = new Gradient(new Color(20, 24, 34, 242)),
            Border = new Vec4(0, 0, 0, 1),
            BorderFill = new Gradient(new Color(62, 72, 98, 255)),
            BlocksRaycast = true
        });

        var btnProjects = MakeToolBtn("Projects", 82);
        btnProjects.Clicked += _ => ShowLauncher();
        _toolbar.AddChild(btnProjects);

        _lblProject = _toolbar.AddChild(new Label("Launcher", 14f)
        {
            Name = "LblProject",
            Height = 28,
            TextAlignV = LayoutAlign.Center,
            TextFill = new Gradient(new Color(210, 220, 245, 255)),
            TextWeight = RichText.BoldWeight,
            TextEllipsis = false
        });

        _toolbar.AddChild(new Box { Name = "ToolSpacer", Grow = 1, Height = 20 });

        _btnDevice = MakeToolBtn("Free", 118);
        _btnDevice.Clicked += _ => CycleDevice();
        _toolbar.AddChild(_btnDevice);

        _btnOrient = MakeToolBtn("L", 32);
        _btnOrient.Clicked += _ => ToggleOrientation();
        _toolbar.AddChild(_btnOrient);

        _btnTheme = MakeToolBtn("Theme: Default", 126);
        _btnTheme.Clicked += _ => CycleTheme();
        _toolbar.AddChild(_btnTheme);

        var btnReplay = MakeToolBtn("Replay", 68);
        btnReplay.Clicked += _ => ReplayAnimations();
        _toolbar.AddChild(btnReplay);

        _btnSpeed = MakeToolBtn("1x", 44);
        _btnSpeed.Clicked += _ => CycleSpeed();
        _toolbar.AddChild(_btnSpeed);

        _btnInspect = MakeToolBtn("Inspect", 68);
        _btnInspect.Clicked += _ => ToggleInspect();
        _toolbar.AddChild(_btnInspect);

        var btnWeb = MakeToolBtn("DevTools", 74);
        btnWeb.Clicked += _ => OpenWebInspector();
        _toolbar.AddChild(btnWeb);

        _btnLogs = MakeToolBtn("Logs", 68);
        _btnLogs.Clicked += _ => ToggleConsole();
        _toolbar.AddChild(_btnLogs);

        _btnBuild = MakeToolBtn("Build AOT", 86);
        _btnBuild.Clicked += _ => StartBackgroundAotBuild();
        _toolbar.AddChild(_btnBuild);

        _lblFps = _toolbar.AddChild(new Label("60 FPS", 13f)
        {
            Name = "LblFps",
            Width = 64,
            Height = 28,
            TextAlign = TextAlign.Right,
            TextAlignV = LayoutAlign.Center,
            TextFill = new Gradient(new Color(140, 220, 165, 255)),
            TextEllipsis = false
        });

        // Kirmizi derleme hatasi banner'i (varsayilan gizli)
        _errorBanner = _overlayRoot.AddChild(new Box
        {
            Name = "ErrorBanner",
            AlignSelf = LayoutAlignSelf.Stretch,
            Padding = new Vec4(14, 8, 14, 8),
            Fill = new Gradient(new Color(156, 28, 36, 245)),
            Visible = false,
            BlocksRaycast = true
        });
        _errorText = _errorBanner.AddChild(new Label("", 14f)
        {
            Name = "ErrorText",
            AlignSelf = LayoutAlignSelf.Stretch,
            TextFill = new Gradient(Color.White),
            TextWrap = true,
            TextEllipsis = false
        });

        // F1 Element Inspector vurgu cercevesi (serbest dunya konumunda)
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

        // F1 Element Inspector bilgi karti (sag-alt kose)
        _inspectCard = _overlayRoot.AddChild(new VBox
        {
            Name = "InspectCard",
            IgnoreLayout = true,
            Pivot = new Vec2(1f, 1f),
            AnchorMin = new Vec2(1f, 1f),
            AnchorMax = new Vec2(1f, 1f),
            AnchoredPos = new Vec2(-14, -14),
            Width = 390,
            Padding = new Vec4(12, 10, 12, 10),
            Spacing = 6,
            Fill = new Gradient(new Color(18, 22, 32, 242)),
            Border = new Vec4(1, 1, 1, 1),
            BorderFill = new Gradient(new Color(62, 195, 255, 220)),
            Radius = new Vec4(8, 8, 8, 8),
            Visible = false,
            BlocksRaycast = true
        });
        _inspectTitle = _inspectCard.AddChild(new Label("Inspector", 14f)
        {
            TextWeight = RichText.BoldWeight,
            TextFill = new Gradient(new Color(120, 215, 255, 255)),
            TextEllipsis = false
        });
        _inspectBody = _inspectCard.AddChild(new Label("", 13f)
        {
            AlignSelf = LayoutAlignSelf.Stretch,
            TextFill = new Gradient(new Color(225, 232, 248, 255)),
            TextWrap = true,
            TextEllipsis = false
        });
        var inspectBtns = _inspectCard.AddChild(new HBox { Height = 28, Spacing = 8, AlignChildren = LayoutAlign.Center });
        _btnOpenHtml = MakeToolBtn("Open HTML", 104);
        _btnOpenHtml.Clicked += _ => OpenInVsCode(_inspectedNode?.DebugSourceFile, _inspectedNode?.DebugSourceLine ?? 1);
        _btnOpenHtml.Visible = false;
        inspectBtns.AddChild(_btnOpenHtml);
        _btnOpenCss = MakeToolBtn("Open CSS", 96);
        _btnOpenCss.Clicked += _ => OpenInVsCode(_inspectedNode?.DebugCssFile, _inspectedNode?.DebugCssLine ?? 1);
        _btnOpenCss.Visible = false;
        inspectBtns.AddChild(_btnOpenCss);

        // F2 Canli Konsol & Fault cekmecesi (alt kenar)
        _overlayRoot.AddChild(new Box { Name = "OverlayMiddleSpacer", Grow = 1 });
        _consoleDrawer = _overlayRoot.AddChild(new VBox
        {
            Name = "ConsoleDrawer",
            Height = 200,
            AlignSelf = LayoutAlignSelf.Stretch,
            Padding = new Vec4(12, 8, 12, 8),
            Spacing = 6,
            Fill = new Gradient(new Color(16, 19, 28, 244)),
            Border = new Vec4(0, 1, 0, 0),
            BorderFill = new Gradient(new Color(68, 80, 110, 255)),
            Visible = false,
            BlocksRaycast = true
        });
        var conBar = _consoleDrawer.AddChild(new HBox { Height = 26, Spacing = 6, AlignChildren = LayoutAlign.Center });
        var fAll = MakeToolBtn("All", 46); fAll.Clicked += _ => SetLogFilter(LogLevel.Debug); conBar.AddChild(fAll);
        var fWarn = MakeToolBtn("Warn+", 58); fWarn.Clicked += _ => SetLogFilter(LogLevel.Warn); conBar.AddChild(fWarn);
        var fErr = MakeToolBtn("Errors", 62); fErr.Clicked += _ => SetLogFilter(LogLevel.Error); conBar.AddChild(fErr);
        var fClr = MakeToolBtn("Clear", 54); fClr.Clicked += _ => { Log.Clear(); RefreshConsole(); }; conBar.AddChild(fClr);
        _consoleText = _consoleDrawer.AddChild(new Label("", 12f)
        {
            AlignSelf = LayoutAlignSelf.Stretch,
            Grow = 1,
            OverflowY = OverflowMode.Hidden,
            TextFill = new Gradient(new Color(215, 224, 242, 255)),
            TextWrap = true,
            TextEllipsis = false
        });

        RefreshToolbarLabels();
    }

    static Box MakeToolBtn(string text, float width)
    {
        var s = new BoxStyle { transition = 0.12f, transitionEase = Ease.OutCubic };
        s.normal.overrides = BoxLookFields.Fill | BoxLookFields.Radius | BoxLookFields.TextFill | BoxLookFields.Opacity;
        s.normal.look.fill = new Gradient(new Color(44, 52, 74, 255));
        s.normal.look.radius = new Vec4(6, 6, 6, 6);
        s.normal.look.textFill = new Gradient(new Color(235, 240, 255, 255));
        s.normal.look.scale = BoxLook.UnitScale;
        s.normal.look.opacity = 1f;
        var p = new BoxStyleState { key = BoxStyle.PressedKey, overrides = BoxLookFields.Fill | BoxLookFields.Transform };
        p.look.fill = new Gradient(new Color(62, 74, 106, 255));
        p.look.scale = new Vec2(0.96f, 0.96f);
        s.variants.Add(p);

        return new Box
        {
            Name = "Btn_" + text,
            Width = width,
            Height = 28,
            Text = text,
            TextSize = 13f,
            TextAlign = TextAlign.Center,
            TextAlignV = LayoutAlign.Center,
            TextEllipsis = false,
            Style = s,
            Interactive = true
        };
    }

    // --- Proje Launcher ---

    public void ShowLauncher()
    {
        CloseActiveProject();
        var scene = new Scene { Name = "StudioLauncher" };
        var root = scene.AddChild(new VBox
        {
            Name = "LauncherRoot",
            FitScreen = true,
            Padding = new Vec4(40, ToolbarHeight + 36, 40, 36),
            Spacing = 22
        });

        var header = root.AddChild(new HBox
        {
            Name = "LauncherHeader",
            AlignSelf = LayoutAlignSelf.Stretch,
            AlignChildren = LayoutAlign.Center,
            Spacing = 16
        });
        header.AddChild(new Label("Digiplay Studio", 30f)
        {
            TextWeight = RichText.BoldWeight,
            TextFill = new Gradient(Color.White),
            TextEllipsis = false
        });
        header.AddChild(new Box { Grow = 1, Height = 10 });

        var btnNew = new Box
        {
            Name = "BtnNewProject",
            Width = 160,
            Height = 42,
            Text = "+ New Project",
            TextSize = 15f,
            TextWeight = RichText.BoldWeight,
            TextAlign = TextAlign.Center,
            TextAlignV = LayoutAlign.Center,
            TextEllipsis = false,
            Fill = new Gradient { type = GradientType.Linear, direction = GradientDirection.Vertical, color = new Color(64, 198, 118, 255), color2 = new Color(40, 158, 86, 255), stops = 2 },
            Radius = new Vec4(8, 8, 8, 8),
            Interactive = true
        };
        btnNew.Clicked += _ => CreateAndOpenNewProject();
        header.AddChild(btnNew);

        var grid = root.AddChild(new HBox
        {
            Name = "ProjectGrid",
            AlignSelf = LayoutAlignSelf.Stretch,
            OverflowX = OverflowMode.Wrap,
            Spacing = 18
        });

        var projects = _settings.DiscoverProjects(_gamesDir);
        for (int i = 0; i < projects.Count; i++)
        {
            string projPath = projects[i];
            var cfg = ProjectConfig.LoadOrDefault(projPath);
            var card = new VBox
            {
                Name = "Proj_" + cfg.Name,
                Width = 280,
                Height = 124,
                Padding = new Vec4(18, 16, 18, 16),
                Spacing = 8,
                Fill = new Gradient(new Color(38, 46, 68, 255)),
                Border = new Vec4(2, 2, 2, 2),
                BorderFill = new Gradient(new Color(76, 92, 134, 255)),
                Radius = new Vec4(12, 12, 12, 12),
                ShadowColor = new Color(0, 0, 0, 110),
                ShadowBlur = 12f,
                Interactive = true
            };
            card.AddChild(new Label(cfg.Name, 22f)
            {
                TextWeight = RichText.BoldWeight,
                TextFill = new Gradient(Color.White),
                TextEllipsis = false
            });
            card.AddChild(new Label($"{cfg.DesignWidth}x{cfg.DesignHeight}  {cfg.Orientation}", 14f)
            {
                TextFill = new Gradient(new Color(175, 190, 225, 255)),
                TextEllipsis = false
            });
            card.Clicked += _ => OpenProject(projPath);
            grid.AddChild(card);
        }

        _stage.Goto(scene);
        _errorBanner.Visible = false;
        RefreshToolbarLabels();
    }

    void CreateAndOpenNewProject()
    {
        if (string.IsNullOrEmpty(_gamesDir)) return;
        Directory.CreateDirectory(_gamesDir);
        int idx = 1;
        string name, dir;
        do
        {
            name = "Game" + idx++;
            dir = Path.Combine(_gamesDir, name.ToLowerInvariant());
        } while (Directory.Exists(dir));

        ProjectScaffolder.CreateProject(dir, name);
        Log.Info("studio", $"Created new project '{name}' at {dir}");
        OpenProject(dir);
    }

    public bool OpenProject(string projectRoot)
    {
        if (string.IsNullOrWhiteSpace(projectRoot) || !Directory.Exists(projectRoot))
            return false;

        CloseActiveProject();
        _activeHost = new HotReloadHost(projectRoot, _stage);
        _themes = _activeHost.AvailableThemes();
        _themeIdx = 0;
        _activeHost.ThemeOverride = null;
        _activeHost.Reloaded += OnProjectReloaded;

        bool ok = _activeHost.CompileAndLoad();
        _activeHost.StartWatching();
        _settings.RecordRecent(projectRoot);
        RefreshToolbarLabels();
        return ok;
    }

    void CloseActiveProject()
    {
        if (_activeHost != null)
        {
            _activeHost.Reloaded -= OnProjectReloaded;
            _activeHost.Dispose();
            _activeHost = null;
        }
        _themes = new List<string> { "" };
        _themeIdx = 0;
    }

    void OnProjectReloaded(bool ok)
    {
        if (ok)
        {
            _errorBanner.Visible = false;
            _errorText.Text = "";
        }
        else
        {
            _errorBanner.Visible = true;
            _errorText.Text = "BUILD ERROR: " + (_activeHost?.LastError ?? "unknown");
        }
        RefreshToolbarLabels();
    }

    // --- Toolbar kontrolleri ---

    public void ToggleToolbar()
    {
        _toolbarVisible = !_toolbarVisible;
        _toolbar.Visible = _toolbarVisible;
    }

    public void SetDevice(string name, bool portrait)
    {
        _deviceIdx = DevicePresets.FindIndex(name);
        _portrait = portrait;
        _settings.LastDevice = CurrentDevice.Name;
        _settings.Portrait = _portrait;
        _settings.Save();
        RefreshToolbarLabels();
    }

    public void CycleDevice()
    {
        _deviceIdx = (_deviceIdx + 1) % DevicePresets.All.Length;
        _settings.LastDevice = CurrentDevice.Name;
        _settings.Save();
        RefreshToolbarLabels();
    }

    public void ToggleOrientation()
    {
        _portrait = !_portrait;
        _settings.Portrait = _portrait;
        _settings.Save();
        RefreshToolbarLabels();
    }

    public void SetTheme(string theme)
    {
        if (_activeHost == null) return;
        _themes = _activeHost.AvailableThemes();
        int idx = _themes.FindIndex(t => string.Equals(t, theme ?? "", StringComparison.OrdinalIgnoreCase));
        _themeIdx = idx >= 0 ? idx : 0;
        _activeHost.ThemeOverride = _themes[_themeIdx];
        _activeHost.CompileAndLoad();
        RefreshToolbarLabels();
    }

    public void CycleTheme()
    {
        if (_activeHost == null) return;
        _themes = _activeHost.AvailableThemes();
        if (_themes.Count <= 1) return;
        _themeIdx = (_themeIdx + 1) % _themes.Count;
        _activeHost.ThemeOverride = _themes[_themeIdx];
        _activeHost.CompileAndLoad();
        RefreshToolbarLabels();
    }

    public void CycleSpeed()
    {
        KeyframePlayer.TimeScale = KeyframePlayer.TimeScale >= 0.9f ? 0.5f
            : KeyframePlayer.TimeScale >= 0.4f ? 0.25f : 1f;
        RefreshToolbarLabels();
    }

    public int ReplayAnimations()
    {
        int n = 0;
        if (_stage.CurrentScene != null)
        {
            for (int i = 0; i < _stage.CurrentScene.ChildCount; i++)
                if (_stage.CurrentScene.ChildAt(i) is UiView v) { v.ReplayAnimations(); n++; }
        }
        return n;
    }

    // --- F1 Element Inspector ---

    public void ToggleInspect()
    {
        _inspectMode = !_inspectMode;
        if (!_inspectMode)
        {
            _inspectedNode = null;
            _inspectHighlight.Visible = false;
            _inspectCard.Visible = false;
        }
        RefreshToolbarLabels();
    }

    // Inspect modu acikken toolbar disindaki tiklamayi yakalar ve en ustteki oyun dugumunu secer.
    public bool TryInspectTap(float x, float y)
    {
        if (!_inspectMode)
            return false;
        if (_toolbarVisible && y <= ToolbarHeight)
            return false; // toolbar dugmeleri normal calissin
        // Inspector kartinin kendi uzerine (Open HTML / Open CSS butonlari) dusen tiklama normal calissin
        if (_inspectCard.Visible && _inspectCard.GetLocalBounds(out var ic, out var ih))
        {
            ref var iwm = ref _inspectCard.GetWorldMatrix();
            var ip0 = Mat4.TransformPoint(ref iwm, new Vec3(ic.x - ih.x, ic.y - ih.y, 0f));
            var ip1 = Mat4.TransformPoint(ref iwm, new Vec3(ic.x + ih.x, ic.y + ih.y, 0f));
            if (x >= MathF.Min(ip0.x, ip1.x) && x <= MathF.Max(ip0.x, ip1.x)
                && y >= MathF.Min(ip0.y, ip1.y) && y <= MathF.Max(ip0.y, ip1.y))
                return false;
        }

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
            if (n == null || n.IsDestroyed || !n.Visible || n.EffectiveAlpha <= 0f)
                continue;
            if (n == _stage.Root || n == _stage.SceneLayer || n == _stage.DialogLayer || n == _stage.OverlayLayer || n is Scene)
                continue;
            if (IsDescendantOf(n, _overlayRoot))
                continue;
            if (!n.HitTest(in ray, out _, out _))
                continue;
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
        for (var cur = n; cur != null; cur = cur.Parent)
            if (ReferenceEquals(cur, ancestor)) return true;
        return false;
    }

    void UpdateInspectorOverlay()
    {
        var n = _inspectedNode;
        if (!_inspectMode || n == null || n.IsDestroyed)
        {
            _inspectHighlight.Visible = false;
            _inspectCard.Visible = false;
            return;
        }
        if (!n.GetLocalBounds(out var c, out var h))
        {
            _inspectHighlight.Visible = false;
            _inspectCard.Visible = false;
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

        _inspectTitle.Text = $"{n.Name} ({n.GetType().Name})";
        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(n.DebugSourceFile))
            sb.AppendLine($"HTML: {Path.GetFileName(n.DebugSourceFile)}:{n.DebugSourceLine}");
        if (!string.IsNullOrEmpty(n.DebugCssClass))
        {
            string cssLoc = !string.IsNullOrEmpty(n.DebugCssFile) && n.DebugCssLine > 0
                ? $"  ({Path.GetFileName(n.DebugCssFile)}:{n.DebugCssLine})"
                : "";
            sb.AppendLine($"CSS: .{n.DebugCssClass.Replace(" ", " .")}{cssLoc}");
        }
        sb.AppendLine($"Rect: ({rx:0.#}, {ry:0.#})  {w:0.#} x {hh:0.#}");
        if (n is LayoutBox lb)
        {
            sb.AppendLine($"Layout: {lb.Layout}  Gap: {lb.Spacing:0.#}  Pad: ({lb.PadLeft:0.#},{lb.PadTop:0.#},{lb.PadRight:0.#},{lb.PadBottom:0.#})");
            if (!string.IsNullOrEmpty(lb.Text))
                sb.AppendLine($"Text: \"{lb.Text}\" ({lb.TextSize:0.#}px)");
        }
        sb.Append($"Path: {n.GetPath()}");
        _inspectBody.Text = sb.ToString();
        _btnOpenHtml.Visible = !string.IsNullOrEmpty(n.DebugSourceFile);
        _btnOpenCss.Visible = !string.IsNullOrEmpty(n.DebugCssFile) && n.DebugCssLine > 0;
        _inspectCard.Visible = true;
    }

    public void SelectNode(Node n)
    {
        _inspectedNode = n;
        if (n != null && !_inspectMode)
        {
            _inspectMode = true;
            RefreshToolbarLabels();
        }
        UpdateInspectorOverlay();
    }

    public string WebInspectorUrl { get; set; } = "http://127.0.0.1:5159/";

    void OpenWebInspector()
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = WebInspectorUrl, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("studio", $"Could not open Web Inspector: {ex.Message}");
        }
    }

    static void OpenInVsCode(string filePath, int line)
    {
        if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            return;
        try
        {
            int ln = Math.Max(1, line);
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c code -g \"{filePath}:{ln}\"",
                CreateNoWindow = true,
                UseShellExecute = false
            });
            Log.Info("studio", $"Opened in VS Code: {Path.GetFileName(filePath)}:{ln}");
        }
        catch (Exception ex)
        {
            Log.Warn("studio", $"Could not launch VS Code: {ex.Message}");
        }
    }

    // --- F2 Canli Konsol & Fault Cekmecesi ---

    public void ToggleConsole()
    {
        _consoleOpen = !_consoleOpen;
        _consoleDrawer.Visible = _consoleOpen;
        if (_consoleOpen) RefreshConsole();
        RefreshToolbarLabels();
    }

    public void SetLogFilter(LogLevel minLevel)
    {
        _logFilter = minLevel;
        RefreshConsole();
    }

    void RefreshConsole()
    {
        int n = Log.Tail(_logBuf, _logBuf.Length);
        _lastLogCount = Log.Count;
        var sb = new StringBuilder();
        int shown = 0;
        int errCount = 0;
        for (int i = 0; i < n; i++)
            if (_logBuf[i].Level >= LogLevel.Error) errCount++;

        for (int i = Math.Max(0, n - 12); i < n; i++)
        {
            if (_logBuf[i].Level < _logFilter) continue;
            if (shown > 0) sb.Append('\n');
            sb.Append(_logBuf[i].ToString());
            shown++;
        }
        _consoleText.Text = shown > 0 ? sb.ToString() : "(no log entries for filter)";
        _btnLogs.Text = errCount > 0 ? $"Logs ({errCount})" : "Logs";
    }

    // --- Arka Plan AOT Build ---

    public void StartBackgroundAotBuild()
    {
        if (_buildingAot || _activeHost == null)
            return;
        string projRoot = _activeHost.ProjectRoot;
        string entryType = _activeHost.EntryTypeFullName;
        if (string.IsNullOrEmpty(entryType))
        {
            Log.Error("studio", "Cannot build AOT: no IGameEntry detected.");
            return;
        }
        _buildingAot = true;
        _buildDoneStatus = null;
        _buildDoneError = null;
        _btnBuild.Text = "Building...";
        Log.Info("studio", $"Starting background AOT build for '{_activeHost.ProjectName}'...");

        Task.Run(() =>
        {
            var r = ReleaseBuilder.BuildAot(_digiplayRoot, projRoot, entryType);
            if (r.Success)
            {
                Log.Info("studio", $"AOT Build OK -> {r.OutputExe}");
                _buildDoneStatus = "Build OK";
            }
            else
            {
                Log.Error("studio", $"AOT Build FAILED: {r.Error}");
                _buildDoneError = r.Error + "\n" + r.LogOutput;
                _buildDoneStatus = "Build FAIL";
            }
            _buildingAot = false;
        });
    }

    void RefreshToolbarLabels()
    {
        _lblProject.Text = _activeHost != null
            ? $"{_activeHost.ProjectName}  #{_activeHost.ReloadCount} ({_activeHost.LastElapsedMs}ms)"
            : "Launcher";
        _btnDevice.Text = CurrentDevice.Name;
        _btnOrient.Text = _portrait ? "P" : "L";
        string curTheme = _themeIdx < _themes.Count && !string.IsNullOrEmpty(_themes[_themeIdx]) ? _themes[_themeIdx] : "Default";
        _btnTheme.Text = "Theme: " + curTheme;
        _btnSpeed.Text = KeyframePlayer.TimeScale >= 0.9f ? "1x" : KeyframePlayer.TimeScale >= 0.4f ? "0.5x" : "0.25x";
        _btnInspect.Text = _inspectMode ? "Inspect *" : "Inspect";
        if (!_buildingAot && _buildDoneStatus == null)
            _btnBuild.Text = "Build AOT";
    }

    public void Tick(float dt, float windowW, float windowH)
    {
        _studioAssets.Tick(4, dt);
        _activeHost?.Poll();
        _activeHost?.Assets.Tick(4, dt);

        if (_buildDoneStatus != null)
        {
            _btnBuild.Text = _buildDoneStatus;
            if (_buildDoneError != null)
            {
                _errorBanner.Visible = true;
                _errorText.Text = "AOT BUILD FAILED: " + _buildDoneError;
                _buildDoneError = null;
            }
            _buildDoneStatus = null;
        }

        if (_inspectMode && _inspectedNode != null)
            UpdateInspectorOverlay();

        if (_consoleOpen && _lastLogCount != Log.Count)
            RefreshConsole();

        float topPad = _toolbarVisible ? 38f : 0f;
        float availW = MathF.Max(1f, windowW);
        float availH = MathF.Max(1f, windowH - topPad);

        CurrentDevice.Resolve(_portrait, availW, availH, out float vw, out float vh);
        _stage.Resize(vw, vh);
        _stage.SetOverlayOrtho(windowW, windowH);

        // Aspect-korumali ortalanmis oyun viewport'u (germe/yassilasma = 0)
        float devAspect = vw / MathF.Max(1f, vh);
        float availAspect = availW / availH;
        float fitW, fitH;
        if (availAspect > devAspect) { fitH = availH; fitW = availH * devAspect; }
        else { fitW = availW; fitH = availW / devAspect; }
        float lx = (availW - fitW) * 0.5f;
        float ly = topPad + (availH - fitH) * 0.5f;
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
            _lblFps.Text = $"{(int)(_fpsDisplay + 0.5f)} FPS";
        }
    }

    public void Dispose()
    {
        CloseActiveProject();
    }
}
