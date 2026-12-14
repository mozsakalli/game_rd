using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using Digiplay;
using Digiplay.Build;

namespace Digiplay.Studio;

// Digiplay Studio hafif AI / otomasyon JSON-satir TCP RPC sunucusu (varsayilan localhost:5158).
public sealed unsafe class DevRpc : IDisposable
{
    [DllImport("digiplay_native", EntryPoint = "de_sokol_read_image")]
    static extern int ReadImage(uint img, int w, int h, void* rgba);

    readonly Stage _stage;
    readonly StudioShell _shell;
    readonly int _port;
    Texture _shotRt;
    int _shotSeq;

    sealed class PendingReq
    {
        public string Line;
        public string Response;
        public readonly ManualResetEventSlim Done = new(false);
    }

    readonly ConcurrentQueue<PendingReq> _queue = new();
    TcpListener _listener;
    Thread _acceptThread;
    volatile bool _running;

    public int Port => _port;
    public bool IsListening => _running;

    public DevRpc(Stage stage, StudioShell shell = null, int port = 5158)
    {
        _stage = stage;
        _shell = shell;
        _port = port;
    }

    public bool Start()
    {
        try
        {
            _listener = new TcpListener(IPAddress.Loopback, _port);
            _listener.Start();
            _running = true;
            _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "DigiplayStudio.Rpc" };
            _acceptThread.Start();
            Log.Info("rpc", $"Listening on 127.0.0.1:{_port}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("rpc", $"Could not bind port {_port}: {ex.Message}");
            _running = false;
            return false;
        }
    }

    void AcceptLoop()
    {
        while (_running)
        {
            try
            {
                var client = _listener.AcceptTcpClient();
                ThreadPool.QueueUserWorkItem(_ => HandleClient(client));
            }
            catch { if (!_running) break; }
        }
    }

    void HandleClient(TcpClient client)
    {
        using (client)
        {
            try
            {
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.UTF8, false, 4096, leaveOpen: true);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };

                string line;
                while (_running && (line = reader.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    var req = new PendingReq { Line = line };
                    _queue.Enqueue(req);
                    if (!req.Done.Wait(15000)) writer.WriteLine("{\"ok\":false,\"error\":\"timeout\"}");
                    else writer.WriteLine(req.Response);
                    req.Done.Dispose();
                }
            }
            catch { }
        }
    }

    public void Pump()
    {
        int limit = 16;
        while (limit-- > 0 && _queue.TryDequeue(out var req))
        {
            try { req.Response = HandleJson(req.Line); }
            catch (Exception ex) { req.Response = JsonSerializer.Serialize(new { ok = false, error = ex.Message }); }
            req.Done.Set();
        }
    }

    public string HandleJson(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        string cmd = root.TryGetProperty("cmd", out var cProp) ? cProp.GetString() : "";
        JsonElement args = root.TryGetProperty("args", out var aProp) ? aProp : default;

        return cmd switch
        {
            "rpc.describe" => JsonSerializer.Serialize(new
            {
                ok = true,
                commands = new[] { "rpc.describe", "node.tree", "render.describe", "render.screenshot", "inspect.selected", "input.tap", "input.drag", "log.tail", "anim.replay", "hotreload.now", "project.open", "device.set", "theme.set" }
            }),
            "node.tree" => JsonSerializer.Serialize(new { ok = true, tree = BuildTree(_stage.Root, 0, 12) }),
            "render.describe" => JsonSerializer.Serialize(new
            {
                ok = true,
                viewport = new { w = _stage.ViewportWidth, h = _stage.ViewportHeight },
                items = DescribeRender()
            }),
            "render.screenshot" => HandleScreenshot(args),
            "inspect.selected" => HandleInspectSelected(),
            "input.tap" => HandleTap(args),
            "input.drag" => HandleDrag(args),
            "log.tail" => HandleLogTail(args),
            "anim.replay" => HandleAnimReplay(),
            "hotreload.now" => HandleHotReload(),
            "project.open" => HandleProjectOpen(args),
            "device.set" => HandleDeviceSet(args),
            "theme.set" => HandleThemeSet(args),
            _ => JsonSerializer.Serialize(new { ok = false, error = "unknown command: " + cmd })
        };
    }

    static object BuildTree(Node n, int depth, int maxDepth)
    {
        var kids = new List<object>();
        if (depth < maxDepth)
            for (int i = 0; i < n.ChildCount; i++)
                kids.Add(BuildTree(n.ChildAt(i), depth + 1, maxDepth));
        return new { name = n.Name, type = n.GetType().Name, visible = n.Visible, interactive = n.Interactive, faulted = n.Faulted, children = kids };
    }

    List<object> DescribeRender()
    {
        var items = new List<object>();
        var list = _stage.ResolveDrawList();
        for (int i = 0; i < list.Count; i++)
        {
            var n = list[i];
            if (!n.GetLocalBounds(out var c, out var h) || h.x <= 0f || h.y <= 0f)
                continue;
            ref var wm = ref n.GetWorldMatrix();
            var wc = Mat4.TransformPoint(ref wm, new Vec3(c.x, c.y, 0f));
            string txt = n is LayoutBox lb ? lb.Text : "";
            items.Add(new
            {
                path = n.GetPath(),
                type = n.GetType().Name,
                x = MathF.Round(wc.x - h.x, 1),
                y = MathF.Round(wc.y - h.y, 1),
                w = MathF.Round(h.x * 2f, 1),
                h = MathF.Round(h.y * 2f, 1),
                cx = MathF.Round(wc.x, 1),
                cy = MathF.Round(wc.y, 1),
                interactive = n.Interactive,
                text = txt
            });
        }
        return items;
    }

    string HandleTap(JsonElement args)
    {
        float x = GetFloat(args, "x"), y = GetFloat(args, "y");
        _stage.Pointer.Down(x, y);
        _stage.Pointer.Up(x, y);
        return JsonSerializer.Serialize(new
        {
            ok = true,
            missed = _stage.Pointer.LastDownMissed,
            target = _stage.Pointer.LastDownTarget?.GetPath(),
            handlers = _stage.Pointer.LastGestureHandlers
        });
    }

    string HandleDrag(JsonElement args)
    {
        float x0 = GetFloat(args, "x0"), y0 = GetFloat(args, "y0");
        float x1 = GetFloat(args, "x1"), y1 = GetFloat(args, "y1");
        int steps = Math.Clamp((int)GetFloat(args, "steps", 6f), 1, 60);
        _stage.Pointer.Down(x0, y0);
        for (int i = 1; i <= steps; i++)
        {
            float t = i / (float)steps;
            _stage.Pointer.Move(x0 + (x1 - x0) * t, y0 + (y1 - y0) * t);
        }
        _stage.Pointer.Up(x1, y1);
        return JsonSerializer.Serialize(new { ok = true, target = _stage.Pointer.LastDownTarget?.GetPath(), handlers = _stage.Pointer.LastGestureHandlers });
    }

    static string HandleLogTail(JsonElement args)
    {
        int count = Math.Clamp((int)GetFloat(args, "count", 20f), 1, 200);
        var buf = new LogEntry[count];
        int n = Log.Tail(buf, count);
        var rows = new List<object>(n);
        for (int i = 0; i < n; i++)
            rows.Add(new { level = buf[i].Level.ToString(), tag = buf[i].Tag, msg = buf[i].Message, ctx = buf[i].Context });
        return JsonSerializer.Serialize(new { ok = true, entries = rows });
    }

    string HandleAnimReplay()
    {
        int replayed = _shell != null ? _shell.ReplayAnimations() : 0;
        return JsonSerializer.Serialize(new { ok = true, replayed });
    }

    string HandleHotReload()
    {
        var hr = _shell?.ActiveHost;
        if (hr == null) return JsonSerializer.Serialize(new { ok = false, error = "no active project" });
        bool ok = hr.CompileAndLoad();
        return JsonSerializer.Serialize(new { ok, reloadCount = hr.ReloadCount, ms = hr.LastElapsedMs, error = hr.LastError });
    }

    string HandleProjectOpen(JsonElement args)
    {
        string path = GetString(args, "path");
        if (_shell == null || string.IsNullOrEmpty(path))
            return JsonSerializer.Serialize(new { ok = false, error = "path required" });
        bool ok = _shell.OpenProject(path);
        return JsonSerializer.Serialize(new { ok, project = _shell.ActiveHost?.ProjectName, error = _shell.ActiveHost?.LastError });
    }

    string HandleDeviceSet(JsonElement args)
    {
        if (_shell == null) return JsonSerializer.Serialize(new { ok = false, error = "no shell" });
        string name = GetString(args, "name");
        bool portrait = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("portrait", out var p) && p.ValueKind == JsonValueKind.True;
        _shell.SetDevice(name, portrait);
        return JsonSerializer.Serialize(new { ok = true, device = _shell.CurrentDevice.Name, portrait = _shell.Portrait });
    }

    // game_rd/editor/GameOutput.cs ile birebir: offscreen RT -> de_sokol_read_image -> kutu filtreli kucultme -> jpg/png.
    string HandleScreenshot(JsonElement args)
    {
        float vw = MathF.Max(1f, _stage.ViewportWidth);
        float vh = MathF.Max(1f, _stage.ViewportHeight);
        float pr = MathF.Max(1f, Screen.pixelRatio);
        int sw = Math.Clamp((int)MathF.Round(vw * pr), 16, 2560);
        int sh = Math.Clamp((int)MathF.Round(vh * pr), 16, 2560);

        int maxSize = (int)GetFloat(args, "maxSize", 1024f);
        int quality = Math.Clamp((int)GetFloat(args, "quality", 80f), 10, 100);
        string fmt = GetString(args, "format");
        bool isJpg = !string.Equals(fmt, "png", StringComparison.OrdinalIgnoreCase);
        bool hideOverlay = !(args.ValueKind == JsonValueKind.Object
            && args.TryGetProperty("overlay", out var ov) && ov.ValueKind == JsonValueKind.True);

        string path = GetString(args, "path");
        if (string.IsNullOrWhiteSpace(path))
        {
            string baseDir = _shell?.ActiveHost?.ProjectRoot ?? Environment.CurrentDirectory;
            path = Path.Combine(baseDir, "library", "screenshots", $"shot_{++_shotSeq}.{(isJpg ? "jpg" : "png")}");
        }

        if (_shotRt == null || _shotRt.Width != sw || _shotRt.Height != sh)
        {
            _shotRt?.Destroy();
            _shotRt = Texture.CreateRenderTarget(sw, sh, depth: true);
        }

        bool prevOverlay = _stage.OverlayLayer.Visible;
        if (hideOverlay) _stage.OverlayLayer.Visible = false;
        var prevTarget = _stage.Camera.Target;
        _stage.Camera.Target = _shotRt;
        try
        {
            _stage.Render(sw, sh);
        }
        finally
        {
            _stage.Camera.Target = prevTarget;
            if (hideOverlay) _stage.OverlayLayer.Visible = prevOverlay;
        }

        float eff = 1f;
        if (maxSize > 0)
        {
            float longEdge = MathF.Max(vw, vh);
            if (longEdge > maxSize) eff = maxSize / longEdge;
        }
        int dw = Math.Max(1, (int)MathF.Round(vw * eff));
        int dh = Math.Max(1, (int)MathF.Round(vh * eff));

        byte* src = (byte*)NativeMemory.Alloc((nuint)(sw * sh * 4));
        try
        {
            if (ReadImage(_shotRt.ImageId, sw, sh, src) == 0)
                return JsonSerializer.Serialize(new { ok = false, error = "GPU readback failed" });

            float kx = sw / (float)dw, ky = sh / (float)dh;
            var rgb = new byte[dw * dh * 3];
            for (int y = 0; y < dh; y++)
            {
                int y0 = (int)(y * ky), y1 = Math.Max(y0 + 1, (int)((y + 1) * ky));
                for (int x = 0; x < dw; x++)
                {
                    int x0 = (int)(x * kx), x1 = Math.Max(x0 + 1, (int)((x + 1) * kx));
                    int r = 0, g = 0, b = 0, n = 0;
                    for (int yy = y0; yy < y1 && yy < sh; yy++)
                    {
                        byte* row = src + ((sh - 1 - yy) * sw) * 4;
                        for (int xx = x0; xx < x1 && xx < sw; xx++)
                        {
                            byte* p = row + xx * 4;
                            r += p[0]; g += p[1]; b += p[2]; n++;
                        }
                    }
                    int o = (y * dw + x) * 3;
                    if (n > 0) { rgb[o] = (byte)(r / n); rgb[o + 1] = (byte)(g / n); rgb[o + 2] = (byte)(b / n); }
                }
            }

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            int bytes;
            if (isJpg)
            {
                var enc = Sokol.ImageEncode(rgb, dw, dh, 3, jpg: true, quality, flip: false)
                    ?? throw new InvalidOperationException("jpg encode failed");
                File.WriteAllBytes(path, enc);
                bytes = enc.Length;
            }
            else
            {
                using var fs = File.Create(path);
                PngWriter.WriteRgb(fs, dw, dh, rgb);
                bytes = (int)fs.Length;
            }

            return JsonSerializer.Serialize(new { ok = true, path = Path.GetFullPath(path), w = dw, h = dh, bytes, toScreen = vw / dw });
        }
        finally
        {
            NativeMemory.Free(src);
        }
    }

    string HandleInspectSelected()
    {
        var n = _shell?.InspectedNode;
        if (n == null || n.IsDestroyed)
            return JsonSerializer.Serialize(new { ok = true, selected = (object)null });
        return JsonSerializer.Serialize(new
        {
            ok = true,
            selected = new
            {
                name = n.Name,
                type = n.GetType().Name,
                path = n.GetPath(),
                html = n.DebugSourceFile,
                htmlLine = n.DebugSourceLine,
                css = n.DebugCssFile,
                cssLine = n.DebugCssLine,
                cssClass = n.DebugCssClass
            }
        });
    }

    string HandleThemeSet(JsonElement args)
    {
        if (_shell == null) return JsonSerializer.Serialize(new { ok = false, error = "no shell" });
        string theme = GetString(args, "theme") ?? "";
        _shell.SetTheme(theme);
        return JsonSerializer.Serialize(new { ok = true, theme });
    }

    static float GetFloat(JsonElement args, string name, float def = 0f)
        => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var p) && p.TryGetSingle(out float v) ? v : def;

    static string GetString(JsonElement args, string name)
        => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    public void Dispose()
    {
        _running = false;
        try { _listener?.Stop(); } catch { }
        _listener = null;
    }
}
