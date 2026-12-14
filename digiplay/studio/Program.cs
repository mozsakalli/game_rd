using System;
using System.IO;
using Digiplay;

namespace Digiplay.Studio;

static class Program
{
    static int Main(string[] args)
    {
        Console.WriteLine("[Digiplay Studio] starting...");
        bool ok = SelfTests.RunAll();

        bool testOnly = false;
        bool buildAot = false;
        string projectArg = null;
        string entryType = "GinRummy.GinEntry";

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--test") testOnly = true;
            else if (args[i] == "--build-aot") buildAot = true;
            else if (args[i] == "--entry" && i + 1 < args.Length) entryType = args[++i];
            else if (!args[i].StartsWith("-", StringComparison.Ordinal)) projectArg = args[i];
        }

        if (testOnly)
            return ok ? 0 : 1;

        string digiplayRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        string gamesDir = Path.Combine(digiplayRoot, "games");

        if (buildAot)
        {
            string proj = !string.IsNullOrEmpty(projectArg) ? projectArg : Path.Combine(gamesDir, "ginrummy");
            Console.WriteLine($"[aot] Building '{proj}' (entry={entryType})...");
            var r = Digiplay.Build.ReleaseBuilder.BuildAot(digiplayRoot, proj, entryType);
            Console.WriteLine(r.LogOutput);
            if (!r.Success)
            {
                Console.Error.WriteLine("[aot] FAILED: " + r.Error);
                return 1;
            }
            Console.WriteLine($"[aot] OK -> {r.OutputExe} (+ {r.PakPath})");
            return 0;
        }

        if (GLFW.Init() == 0)
        {
            Console.Error.WriteLine("[Digiplay Studio] GLFW.Init failed");
            return 1;
        }

        GLFW.DefaultWindowHints();
        GLFW.WindowHint(GLFWConst.CONTEXT_VERSION_MAJOR, 3);
        GLFW.WindowHint(GLFWConst.CONTEXT_VERSION_MINOR, 3);
        GLFW.WindowHint(GLFWConst.OPENGL_FORWARD_COMPAT, GLFWConst.TRUE);
        GLFW.WindowHint(GLFWConst.OPENGL_PROFILE, GLFWConst.OPENGL_CORE_PROFILE);
        GLFW.WindowHint(GLFWConst.SAMPLES, 4);
        GLFW.WindowHint(0x0002200C, GLFWConst.TRUE); // GLFW_SCALE_TO_MONITOR

        IntPtr win = GLFW.CreateWindow(1280, 720, "Digiplay Studio", IntPtr.Zero, IntPtr.Zero);
        if (win == IntPtr.Zero)
        {
            GLFW.Terminate();
            Console.Error.WriteLine("[Digiplay Studio] GLFW.CreateWindow failed");
            return 1;
        }

        GLFW.MakeContextCurrent(win);
        GLFW.SwapInterval(1);
        Sokol.LogError = msg => Log.Error("gpu", msg);
        Sokol.Setup();

        var stage = new Stage(1280, 720);
        using var shell = new StudioShell(stage, gamesDir, digiplayRoot);

        if (!string.IsNullOrEmpty(projectArg) && Directory.Exists(projectArg))
            shell.OpenProject(projectArg);
        else
            shell.ShowLauncher();

        int rpcPort = 5158;
        if (int.TryParse(Environment.GetEnvironmentVariable("DIGIPLAY_RPC_PORT"), out int envPort) && envPort > 0)
            rpcPort = envPort;
        using var rpc = new DevRpc(stage, shell, rpcPort);
        rpc.Start();
        using var webInspector = new WebInspectorServer(stage, shell, rpcPort + 1);
        webInspector.Start();
        shell.WebInspectorUrl = webInspector.Url;

        bool wasDown = false, wasR = false, wasSpace = false, wasF1 = false, wasF2 = false, wasF12 = false;
        double lastTime = GLFW.GetTime();

        while (GLFW.WindowShouldClose(win) == 0)
        {
            GLFW.PollEvents();
            if (GLFW.GetKey(win, GLFWConst.KEY_ESCAPE) == GLFWConst.PRESS)
                GLFW.SetWindowShouldClose(win, GLFWConst.TRUE);

            bool keyR = GLFW.GetKey(win, 82) == GLFWConst.PRESS;       // R
            bool keySpace = GLFW.GetKey(win, 32) == GLFWConst.PRESS;   // Space
            bool keyF1 = GLFW.GetKey(win, 290) == GLFWConst.PRESS;     // F1 = Element Inspector
            bool keyF2 = GLFW.GetKey(win, 291) == GLFWConst.PRESS;     // F2 = Live Console
            bool keyF12 = GLFW.GetKey(win, 301) == GLFWConst.PRESS;    // F12 = Hide/Show Toolbar
            if (keyR && !wasR) shell.ReplayAnimations();
            if (keySpace && !wasSpace) KeyframePlayer.Paused = !KeyframePlayer.Paused;
            if (keyF1 && !wasF1) shell.ToggleInspect();
            if (keyF2 && !wasF2) shell.ToggleConsole();
            if (keyF12 && !wasF12) shell.ToggleToolbar();
            if (GLFW.GetKey(win, 49) == GLFWConst.PRESS) KeyframePlayer.TimeScale = 1f;
            else if (GLFW.GetKey(win, 50) == GLFWConst.PRESS) KeyframePlayer.TimeScale = 0.5f;
            else if (GLFW.GetKey(win, 51) == GLFWConst.PRESS) KeyframePlayer.TimeScale = 0.25f;
            wasR = keyR; wasSpace = keySpace; wasF1 = keyF1; wasF2 = keyF2; wasF12 = keyF12;

            double now = GLFW.GetTime();
            float dt = (float)Math.Clamp(now - lastTime, 0.0, 0.1);
            lastTime = now;

            GLFW.GetWindowSize(win, out int ww, out int wh);
            GLFW.GetFramebufferSize(win, out int fbw, out int fbh);
            GLFW.GetWindowContentScale(win, out float csx, out _);
            float scale = csx > 0f ? csx : 1f;
            float logicalW = fbw > 0 ? fbw / scale : 1280f;
            float logicalH = fbh > 0 ? fbh / scale : 720f;
            Screen.SetMetrics(logicalW, logicalH, scale);

            rpc.Pump();
            webInspector.Pump();
            shell.Tick(dt, logicalW, logicalH);

            GLFW.GetCursorPos(win, out double mx, out double my);
            float ptrScale = (ww > 0 && fbw > 0) ? (fbw / (float)ww) / scale : 1f;
            float px = (float)mx * ptrScale;
            float py = (float)my * ptrScale;

            bool isDown = GLFW.GetMouseButton(win, GLFWConst.MOUSE_BUTTON_LEFT) == GLFWConst.PRESS;
            if (isDown && !wasDown)
            {
                if (!shell.TryInspectTap(px, py))
                    stage.Pointer.Down(px, py);
            }
            else if (isDown && wasDown) stage.Pointer.Move(px, py);
            else if (!isDown && wasDown) stage.Pointer.Up(px, py);
            wasDown = isDown;

            Sokol.PollErrors();
            stage.Tick(dt);
            if (fbw > 0 && fbh > 0)
                stage.Render(fbw, fbh);

            GLFW.SwapBuffers(win);
        }

        Sokol.Shutdown();
        GLFW.DestroyWindow(win);
        GLFW.Terminate();
        return 0;
    }
}
