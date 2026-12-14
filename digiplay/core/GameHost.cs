using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Digiplay;

// Platform host (host_desktop.c / host_android.c / host_ios.m / host_wasm.c) <-> Digiplay.Core ABI'si.
// de_app.h uzerinden aotcompiler tarafindan uretilen C kopruleri bu 6 metodu cagirir.
public static class GameHost
{
    public const string GameMetaKey = "__game/meta";

    public static Func<IGameEntry> EntryFactory;
    public static Stage Stage { get; private set; }
    public static AssetDatabase Assets { get; private set; }

    static bool _initialized;
    static bool _paused;
    static bool _started;
    static string _dataRoot;
    static int _fbW, _fbH;
    static float _scale = 1f;

    public static void Init(string root, int fbw, int fbh, float scale)
    {
        if (_initialized)
            return;
        _initialized = true;
        _dataRoot = string.IsNullOrEmpty(root) ? "." : root;
        _fbW = fbw > 0 ? fbw : 1280;
        _fbH = fbh > 0 ? fbh : 720;
        _scale = scale > 0f ? scale : 1f;

        Sokol.LogError = msg => Log.Error("gpu", msg);
        Sokol.Setup();

        float lw = _fbW / _scale;
        float lh = _fbH / _scale;
        Screen.width = lw;
        Screen.height = lh;
        Screen.pixelRatio = _scale;
        Stage = new Stage(lw, lh);

        _ = BootAsync();
    }

    static async Task BootAsync()
    {
        try
        {
            string r = _dataRoot.TrimEnd('/', '\\');
            var pak = await PakSource.OpenAsync(r + "/Build/game.pak")
                   ?? await PakSource.OpenAsync(r + "/game.pak");
            if (pak != null)
            {
                Assets = new AssetDatabase(pak);
                AssetCodec.Install(Assets);
                UiView.DefaultAssets = Assets;
                var locBytes = await pak.ReadBytesAsync(LocaleCsv.DefaultPath);
                if (locBytes != null && locBytes.Length > 0)
                    Localize.AddScope(LocaleCsv.Parse(Encoding.UTF8.GetString(locBytes)));
                await LoadBundledFontsAsync(pak, Assets);
                if (pak.Exists("__icons#sprites"))
                    Assets.LoadSpriteTable("__icons", "__icons#sprites");
            }
            if (!_started)
            {
                _started = true;
                var entry = EntryFactory?.Invoke();
                entry?.Start(Stage, Assets);
            }
        }
        catch (Exception ex)
        {
            Log.Fault("host", $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    static async Task LoadBundledFontsAsync(PakSource pak, AssetDatabase db)
    {
        var metaBytes = await pak.ReadBytesAsync(GameMetaKey);
        if (metaBytes == null)
            return;
        string meta = Encoding.UTF8.GetString(metaBytes);
        var lines = meta.Split('\n');
        var table = new FontTable();
        string camMode = "ortho";
        float designW = 1280f, designH = 720f, camFov = 60f;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.StartsWith("camera=", StringComparison.Ordinal))
            {
                camMode = line.Substring(7).Trim();
                continue;
            }
            if (line.StartsWith("design=", StringComparison.Ordinal))
            {
                var p = line.Substring(7).Trim().Split('x');
                if (p.Length == 2 && float.TryParse(p[0], out float dw) && float.TryParse(p[1], out float dh))
                { designW = dw; designH = dh; }
                continue;
            }
            if (line.StartsWith("fov=", StringComparison.Ordinal))
            {
                if (float.TryParse(line.Substring(4).Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float fv))
                    camFov = fv;
                continue;
            }
            if (line.StartsWith("defaultFont=", StringComparison.Ordinal))
            {
                table.DefaultFont = line.Substring(12).Trim();
                continue;
            }
            if (!line.StartsWith("font:", StringComparison.Ordinal))
                continue;
            string rest = line.Substring(5);
            int eq = rest.IndexOf('=');
            if (eq <= 0) continue;
            string name = rest.Substring(0, eq).Trim();
            string key = rest.Substring(eq + 1).Trim();
            await db.PreloadAsync(key);
            await db.PreloadAsync(key + "#sprites");
            db.LoadSpriteTable(key, key + "#sprites");
            var f = db.LoadObject(key, typeof(Font)) as Font;
            if (f != null)
            {
                if (UiPieces.DefaultFont == null) UiPieces.DefaultFont = f;
                if (string.IsNullOrEmpty(table.DefaultFont)) table.DefaultFont = name;
                table.Entries.Add(new FontEntry { Name = name, Font = f });
            }
        }
        if (string.Equals(camMode, "fit-perspective", StringComparison.OrdinalIgnoreCase))
            Stage?.UseFitPerspective(designW, designH, camFov);
        if (table.Entries.Count > 0)
            Fonts.SetHost(table);
    }

    public static void Event(int type, int id, float x, float y, int a, int b)
    {
        if (Stage == null) return;
        switch (type)
        {
            case 1: Stage.Pointer.Down(x, y); break;   // DE_EV_POINTER_DOWN
            case 2: Stage.Pointer.Move(x, y); break;   // DE_EV_POINTER_MOVE
            case 3: Stage.Pointer.Up(x, y); break;     // DE_EV_POINTER_UP
            case 22:                                   // DE_EV_RESIZE
                if (a > 0 && b > 0) Stage.Resize(a / _scale, b / _scale);
                break;
        }
    }

    public static bool Frame(float dt, int fbw, int fbh, float scale)
    {
        if (!_initialized || Stage == null)
            return true;
        float nextScale = scale > 0f ? scale : _scale;
        if (fbw > 0 && fbh > 0 && (fbw != _fbW || fbh != _fbH || nextScale != _scale))
        {
            _fbW = fbw;
            _fbH = fbh;
            _scale = nextScale;
            float lw = _fbW / _scale;
            float lh = _fbH / _scale;
            Screen.width = lw;
            Screen.height = lh;
            Screen.pixelRatio = _scale;
            Stage.Resize(lw, lh);
        }

        NativeAsync.Pump(dt);
        Assets?.Tick(4, dt);
        Sokol.PollErrors();

        if (!_paused)
            Stage.Tick(dt);
        if (_fbW > 0 && _fbH > 0)
            Stage.Render(_fbW, _fbH);
        return true;
    }

    public static void Pause() => _paused = true;
    public static void Resume() => _paused = false;

    public static void Shutdown()
    {
        if (!_initialized) return;
        _initialized = false;
        Stage?.Goto(null);
        Sokol.Shutdown();
    }
}
