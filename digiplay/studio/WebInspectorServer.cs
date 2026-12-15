using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using Digiplay;
using Digiplay.Build;

namespace Digiplay.Studio;

// Digiplay Studio Web Inspector (http://127.0.0.1:5159):
// - Authored HTML agaci + Up/Down/Duplicate/Delete (kaynak .html uzerinde)
// - Authored CSS kural editoru (color picker, font/flex dropdown, px stepper, + Add Property)
// - 0ms canli onizleme + Save CSS (Ctrl+S) + Revert
// - Studio F1 Inspect ile cift yonlu secim senkronu
public sealed class WebInspectorServer : IDisposable
{
    readonly Stage _stage;
    readonly StudioShell _shell;
    readonly int _port;

    sealed class PendingHttp
    {
        public HttpListenerContext Ctx;
        public string Body;
        public string ResponseJson;
        public string ContentType = "application/json; charset=utf-8";
        public int StatusCode = 200;
        public readonly ManualResetEventSlim Done = new(false);
    }

    readonly ConcurrentQueue<PendingHttp> _queue = new();
    readonly Dictionary<int, Node> _idToNode = new();
    readonly Dictionary<Node, int> _nodeToId = new();
    int _nextId = 1;

    HttpListener _listener;
    Thread _thread;
    volatile bool _running;

    public int Port => _port;
    public string Url => $"http://127.0.0.1:{_port}/";
    public bool IsListening => _running;

    public WebInspectorServer(Stage stage, StudioShell shell, int port = 5159)
    {
        _stage = stage;
        _shell = shell;
        _port = port;
    }

    public bool Start()
    {
        if (_running) return true;
        try
        {
            _listener = new HttpListener();
            _listener.Prefixes.Add(Url);
            _listener.Start();
            _running = true;
            _thread = new Thread(AcceptLoop) { IsBackground = true, Name = "Digiplay.WebInspector" };
            _thread.Start();
            Log.Info("studio", $"Web Inspector ready at {Url}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("studio", $"Web Inspector failed to bind {Url}: {ex.Message}");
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
                var ctx = _listener.GetContext();
                ThreadPool.QueueUserWorkItem(_ => HandleRequest(ctx));
            }
            catch { if (!_running) break; }
        }
    }

    void HandleRequest(HttpListenerContext ctx)
    {
        try
        {
            string path = ctx.Request.Url?.AbsolutePath ?? "/";
            if (ctx.Request.HttpMethod == "GET" && (path == "/" || path == "/index.html" || path == "/style.css" || path == "/app.js"))
            {
                string file = path == "/" ? "index.html" : path.TrimStart('/');
                string full = Path.Combine(ResolveWebDir(), file);
                if (File.Exists(full))
                {
                    byte[] data = File.ReadAllBytes(full);
                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentType = file.EndsWith(".css") ? "text/css; charset=utf-8"
                        : file.EndsWith(".js") ? "application/javascript; charset=utf-8"
                        : "text/html; charset=utf-8";
                    ctx.Response.Headers.Add("Cache-Control", "no-store");
                    ctx.Response.OutputStream.Write(data, 0, data.Length);
                }
                else
                {
                    ctx.Response.StatusCode = 404;
                }
                ctx.Response.Close();
                return;
            }

            string body = "";
            if (ctx.Request.HasEntityBody)
            {
                using var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                body = sr.ReadToEnd();
            }

            var req = new PendingHttp { Ctx = ctx, Body = body };
            _queue.Enqueue(req);
            if (!req.Done.Wait(10000))
            {
                req.StatusCode = 504;
                req.ResponseJson = "{\"ok\":false,\"error\":\"timeout\"}";
            }
            byte[] bytes = Encoding.UTF8.GetBytes(req.ResponseJson ?? "{}");
            ctx.Response.StatusCode = req.StatusCode;
            ctx.Response.ContentType = req.ContentType;
            ctx.Response.Headers.Add("Cache-Control", "no-store");
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
            req.Done.Dispose();
        }
        catch { try { ctx.Response.Close(); } catch { } }
    }

    public void Pump()
    {
        int limit = 16;
        while (limit-- > 0 && _queue.TryDequeue(out var req))
        {
            try
            {
                string path = req.Ctx.Request.Url?.AbsolutePath ?? "/";
                req.ResponseJson = Dispatch(req.Ctx.Request.HttpMethod, path, req.Body);
            }
            catch (Exception ex)
            {
                req.StatusCode = 500;
                req.ResponseJson = JsonSerializer.Serialize(new { ok = false, error = ex.Message });
            }
            req.Done.Set();
        }
    }

    int IdOf(Node n)
    {
        if (n == null) return 0;
        if (_nodeToId.TryGetValue(n, out int id)) return id;
        id = _nextId++;
        _nodeToId[n] = id;
        _idToNode[id] = n;
        return id;
    }

    void PruneDeadNodes()
    {
        if (_idToNode.Count < 512) return;
        var dead = new List<int>();
        foreach (var kv in _idToNode)
            if (kv.Value == null || kv.Value.IsDestroyed) dead.Add(kv.Key);
        for (int i = 0; i < dead.Count; i++)
        {
            var n = _idToNode[dead[i]];
            _idToNode.Remove(dead[i]);
            if (n != null) _nodeToId.Remove(n);
        }
    }

    string Dispatch(string method, string path, string body)
    {
        PruneDeadNodes();
        if (method == "GET" && path == "/api/state") return BuildStateJson();
        if (method == "GET" && path == "/api/logs") return HandleLogs(body);
        if (method == "POST" && path == "/api/select") return HandleSelect(body);
        if (method == "POST" && path == "/api/css/preview") return HandleCssPreview(body);
        if (method == "POST" && path == "/api/css/save") return HandleCssSave(body);
        if (method == "POST" && path == "/api/html/action") return HandleHtmlAction(body);
        if (method == "POST" && path == "/api/node/set") return HandleNodeSet(body);
        if (method == "POST" && path == "/api/save-all") return HandleSaveAll(body);
        if (method == "POST" && path == "/api/file/restore") return HandleFileRestore(body);
        if (method == "POST" && path == "/api/project/open") return HandleProjectOpen(body);
        if (method == "POST" && path == "/api/project/new") return HandleProjectNew(body);
        if (method == "POST" && path == "/api/device") return HandleDevice(body);
        if (method == "POST" && path == "/api/theme") return HandleTheme(body);
        if (method == "POST" && path == "/api/language") return HandleLanguage(body);
        if (method == "POST" && path == "/api/platform") return HandlePlatform(body);
        if (method == "POST" && path == "/api/anim") return HandleAnim(body);
        if (method == "POST" && path == "/api/inspect") return HandleInspect(body);
        if (method == "POST" && path == "/api/build-aot") return HandleBuildAot();
        if (method == "POST" && path == "/api/reload") return HandleReload();
        if (method == "POST" && path == "/api/dev-action") return HandleDevAction(body);
        return JsonSerializer.Serialize(new { ok = false, error = "not found: " + path });
    }

    string BuildStateJson()
    {
        var roots = new List<object>();
        for (int i = 0; i < _stage.Root.ChildCount; i++)
            roots.Add(BuildTreeNode(_stage.Root.ChildAt(i), 0));

        var sel = _shell?.InspectedNode;
        if (sel != null && sel.IsDestroyed) sel = null;

        var fonts = new List<string>();
        var hr = _shell?.ActiveHost;
        if (hr != null)
        {
            var cfg = ProjectConfig.LoadOrDefault(hr.ProjectRoot);
            foreach (var k in cfg.Fonts.Keys) fonts.Add(k);
        }

        object selectedObj = null;
        if (sel != null)
        {
            var rules = new List<object>();
            if (!string.IsNullOrEmpty(sel.DebugCssClass) && !string.IsNullOrEmpty(sel.DebugCssFile))
            {
                var classes = sel.DebugCssClass.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < classes.Length; i++)
                {
                    var ri = CssRuleEditor.ReadRule(sel.DebugCssFile, classes[i]);
                    var props = new List<object>();
                    if (ri != null)
                        for (int p = 0; p < ri.Props.Count; p++)
                            props.Add(new { name = ri.Props[p].Name, value = ri.Props[p].Value });
                    rules.Add(new
                    {
                        className = classes[i],
                        cssFile = sel.DebugCssFile,
                        cssFileName = Path.GetFileName(sel.DebugCssFile),
                        line = ri?.Line ?? 0,
                        props
                    });
                }
            }

            float rx = 0, ry = 0, rw = 0, rh = 0;
            if (sel.GetLocalBounds(out var c, out var h))
            {
                ref var wm = ref sel.GetWorldMatrix();
                var p0 = Mat4.TransformPoint(ref wm, new Vec3(c.x - h.x, c.y - h.y, 0f));
                var p1 = Mat4.TransformPoint(ref wm, new Vec3(c.x + h.x, c.y + h.y, 0f));
                rx = MathF.Min(p0.x, p1.x); ry = MathF.Min(p0.y, p1.y);
                rw = MathF.Abs(p1.x - p0.x); rh = MathF.Abs(p1.y - p0.y);
            }

            var lb = sel as LayoutBox;
            selectedObj = new
            {
                id = IdOf(sel),
                name = sel.Name,
                type = sel.GetType().Name,
                path = sel.GetPath(),
                isAuthored = !string.IsNullOrEmpty(sel.DebugSourceFile) && sel is not ParticleNode,
                htmlFile = sel is ParticleNode ? "" : (sel.DebugSourceFile ?? ""),
                htmlFileName = (sel is ParticleNode || string.IsNullOrEmpty(sel.DebugSourceFile)) ? "" : Path.GetFileName(sel.DebugSourceFile),
                htmlLine = sel is ParticleNode ? 0 : sel.DebugSourceLine,
                hasDataFile = sel is ParticleNode && !string.IsNullOrEmpty(sel.DebugSourceFile),
                cssClass = sel.DebugCssClass ?? "",
                rules,
                schema = NodeSchema.Inspect(sel),
                computed = new
                {
                    x = MathF.Round(rx, 1), y = MathF.Round(ry, 1),
                    w = MathF.Round(rw, 1), h = MathF.Round(rh, 1),
                    alpha = MathF.Round(sel.Alpha, 2),
                    layout = lb?.Layout.ToString() ?? "-",
                    text = lb?.Text ?? "",
                    font = lb?.FontName ?? "",
                    textSize = lb?.TextSize ?? 0f
                }
            };
        }

        var devices = new List<string>(DevicePresets.All.Length);
        for (int i = 0; i < DevicePresets.All.Length; i++) devices.Add(DevicePresets.All[i].Name);

        var projects = new List<object>();
        if (_shell != null)
            foreach (var pr in _shell.ListProjects())
                projects.Add(new { name = pr.Name, path = pr.Path });

        var devActions = new List<object>();
        CollectDevActions(_stage.Root, devActions);

        var languages = new List<string>();
        var tables = Localize.LoadedTables;
        for (int ti = 0; ti < tables.Count; ti++)
            for (int li = 0; li < tables[ti].Languages.Count; li++)
                if (!languages.Contains(tables[ti].Languages[li]))
                    languages.Add(tables[ti].Languages[li]);
        string curLang = !string.IsNullOrEmpty(Localize.Language)
            ? Localize.Language
            : (languages.Count > 0 ? languages[0] : "");

        return JsonSerializer.Serialize(new
        {
            ok = true,
            project = hr?.ProjectName ?? "-",
            projectRoot = hr?.ProjectRoot ?? "",
            reloadCount = hr?.ReloadCount ?? 0,
            fps = MathF.Round(_shell?.Fps ?? 60f),
            inspectMode = _shell?.InspectMode ?? false,
            devices,
            currentDevice = _shell?.CurrentDevice.Name ?? "Free",
            portrait = _shell?.Portrait ?? false,
            themes = _shell?.AvailableThemes() ?? new List<string> { "" },
            currentTheme = _shell?.ActiveTheme ?? "",
            languages,
            currentLanguage = curLang,
            platformOverride = Platform.Override?.ToString() ?? "",
            currentPlatform = Platform.Current.ToString(),
            paused = KeyframePlayer.Paused,
            timeScale = KeyframePlayer.TimeScale,
            buildRunning = _shell?.AotBuilding ?? false,
            buildStatus = _shell?.AotStatus ?? "",
            lastError = _shell?.LastError ?? "",
            projects,
            devActions,
            viewport = new { w = MathF.Round(_stage.ViewportWidth, 1), h = MathF.Round(_stage.ViewportHeight, 1) },
            fonts,
            tree = roots,
            selected = selectedObj
        });
    }

    void CollectDevActions(Node n, List<object> dst)
    {
        if (n == null || n.IsDestroyed) return;
        const System.Reflection.BindingFlags Flags =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var t = n.GetType(); t != null && t != typeof(object); t = t.BaseType)
        {
            var methods = t.GetMethods(Flags);
            for (int i = 0; i < methods.Length; i++)
            {
                var m = methods[i];
                if (m.GetParameters().Length != 0 || !seen.Add(m.Name)) continue;
                var attr = (DevActionAttribute)Attribute.GetCustomAttribute(m, typeof(DevActionAttribute));
                if (attr == null) continue;
                dst.Add(new
                {
                    nodeId = IdOf(n),
                    owner = t.Name,
                    method = m.Name,
                    label = string.IsNullOrWhiteSpace(attr.Label) ? m.Name : attr.Label
                });
            }
        }
        for (int i = 0; i < n.ChildCount; i++)
            CollectDevActions(n.ChildAt(i), dst);
    }

    string HandleDevAction(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var r = doc.RootElement;
        int nodeId = r.TryGetProperty("nodeId", out var idP) ? idP.GetInt32() : 0;
        string method = r.TryGetProperty("method", out var mP) ? mP.GetString() : "";
        if (!_idToNode.TryGetValue(nodeId, out var node) || node == null || node.IsDestroyed || string.IsNullOrEmpty(method))
            return JsonSerializer.Serialize(new { ok = false, error = "action target not found" });
        const System.Reflection.BindingFlags Flags =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
        System.Reflection.MethodInfo mi = null;
        for (var t = node.GetType(); t != null && t != typeof(object) && mi == null; t = t.BaseType)
            mi = t.GetMethod(method, Flags, null, Type.EmptyTypes, null);
        if (mi == null || Attribute.GetCustomAttribute(mi, typeof(DevActionAttribute)) == null)
            return JsonSerializer.Serialize(new { ok = false, error = "dev action not found: " + method });
        try
        {
            mi.Invoke(node, null);
            return JsonSerializer.Serialize(new { ok = true });
        }
        catch (Exception ex)
        {
            var inner = ex.InnerException ?? ex;
            Log.Error("devaction", $"{node.GetType().Name}.{method} failed: {inner.Message}");
            return JsonSerializer.Serialize(new { ok = false, error = inner.Message });
        }
    }

    object BuildTreeNode(Node n, int depth)
    {
        var children = new List<object>();
        if (depth < 16)
            for (int i = 0; i < n.ChildCount; i++)
                children.Add(BuildTreeNode(n.ChildAt(i), depth + 1));

        return new
        {
            id = IdOf(n),
            name = n.Name,
            type = n.GetType().Name,
            visible = n.Visible,
            isAuthored = !string.IsNullOrEmpty(n.DebugSourceFile),
            htmlLine = n.DebugSourceLine,
            cssClass = n.DebugCssClass ?? "",
            text = (n is LayoutBox lb && !string.IsNullOrEmpty(lb.Text)) ? lb.Text : "",
            children
        };
    }

    string HandleSelect(string body)
    {
        using var doc = JsonDocument.Parse(body);
        int id = doc.RootElement.TryGetProperty("id", out var p) ? p.GetInt32() : 0;
        if (id > 0 && _idToNode.TryGetValue(id, out var node) && !node.IsDestroyed)
        {
            _shell?.SelectNode(node);
            return BuildStateJson();
        }
        _shell?.SelectNode(null);
        return BuildStateJson();
    }

    // 0ms canli onizleme: yalniz kullanicinin dokundugu authored property'yi canli dugume uygular (diske yazmaz).
    string HandleCssPreview(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        int id = root.TryGetProperty("id", out var idP) ? idP.GetInt32() : 0;
        string prop = root.TryGetProperty("prop", out var prP) ? (prP.GetString() ?? "").Trim().ToLowerInvariant() : "";
        string val = root.TryGetProperty("value", out var vP) ? (vP.GetString() ?? "").Trim() : "";

        if (!_idToNode.TryGetValue(id, out var node) || node.IsDestroyed)
            return JsonSerializer.Serialize(new { ok = false, error = "node not found" });

        ApplyLivePreview(node, prop, val);
        return JsonSerializer.Serialize(new { ok = true });
    }

    static void ApplyLivePreview(Node node, string prop, string val)
    {
        if (prop == "opacity" && TryFloat(val, out float op))
        {
            node.Alpha = Math.Clamp(op, 0f, 1f);
            return;
        }
        if (node is not LayoutBox lb) return;

        switch (prop)
        {
            case "width": if (TryPx(val, out float w)) lb.Width = w; break;
            case "height": if (TryPx(val, out float h)) lb.Height = h; break;
            case "left": if (TryPx(val, out float lx)) lb.AnchoredPos = new Vec2(lx, lb.AnchoredPos.y); break;
            case "top": if (TryPx(val, out float ty)) lb.AnchoredPos = new Vec2(lb.AnchoredPos.x, ty); break;
            case "right": if (TryPx(val, out float rx)) lb.AnchoredPos = new Vec2(-rx, lb.AnchoredPos.y); break;
            case "bottom": if (TryPx(val, out float by)) lb.AnchoredPos = new Vec2(lb.AnchoredPos.x, -by); break;
            case "gap": if (TryPx(val, out float gp)) lb.Spacing = gp; break;
            case "margin-left": if (TryPx(val, out float ml)) { var m = lb.Margin; m.x = ml; lb.Margin = m; } break;
            case "margin-top": if (TryPx(val, out float mt)) { var m = lb.Margin; m.y = mt; lb.Margin = m; } break;
            case "margin-right": if (TryPx(val, out float mr)) { var m = lb.Margin; m.z = mr; lb.Margin = m; } break;
            case "margin-bottom": if (TryPx(val, out float mb)) { var m = lb.Margin; m.w = mb; lb.Margin = m; } break;
            case "padding":
                if (TryPx(val, out float pd)) lb.Padding = new Vec4(pd, pd, pd, pd);
                break;
            case "border-radius":
                if (TryPx(val, out float br)) lb.Radius = new Vec4(br, br, br, br);
                break;
            case "font-size": if (TryPx(val, out float fs)) lb.TextSize = fs; break;
            case "font-family": lb.FontName = val.Trim('"', '\''); break;
            case "color":
                if (TryHexColor(val, out var tc)) lb.TextFill = new Gradient(tc);
                break;
            case "background":
                if (TryHexColor(val, out var bc)) lb.Fill = new Gradient(bc);
                break;
            case "flex-direction":
                if (val == "row") lb.Layout = LayoutMode.Horizontal;
                else if (val == "column") lb.Layout = LayoutMode.Vertical;
                break;
            case "align-items":
                lb.AlignChildren = val switch { "center" => LayoutAlign.Center, "flex-end" => LayoutAlign.End, _ => LayoutAlign.Start };
                break;
            case "justify-content":
                lb.JustifyChildren = val switch
                {
                    "center" => LayoutJustify.Center,
                    "flex-end" => LayoutJustify.End,
                    "space-between" => LayoutJustify.SpaceBetween,
                    "space-around" => LayoutJustify.SpaceAround,
                    _ => LayoutJustify.Start
                };
                break;
        }
    }

    string HandleCssSave(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        string cssFile = root.TryGetProperty("cssFile", out var fP) ? fP.GetString() : "";
        string className = root.TryGetProperty("className", out var cP) ? cP.GetString() : "";
        var updates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var removals = new List<string>();

        if (root.TryGetProperty("updates", out var uP) && uP.ValueKind == JsonValueKind.Object)
            foreach (var kv in uP.EnumerateObject())
                updates[kv.Name] = kv.Value.GetString() ?? "";
        if (root.TryGetProperty("removals", out var rP) && rP.ValueKind == JsonValueKind.Array)
            foreach (var item in rP.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String) removals.Add(item.GetString()!);

        bool ok = CssRuleEditor.WriteRule(cssFile, className, updates, removals);
        if (ok) Log.Info("studio", $"Saved CSS .{className} -> {Path.GetFileName(cssFile)}");
        return JsonSerializer.Serialize(new { ok });
    }

    string HandleHtmlAction(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        string htmlFile = root.TryGetProperty("htmlFile", out var fP) ? fP.GetString() : "";
        int line = root.TryGetProperty("line", out var lP) ? lP.GetInt32() : 0;
        string act = root.TryGetProperty("action", out var aP) ? aP.GetString() : "";

        var kind = act switch
        {
            "up" => HtmlSourceEditor.ActionKind.MoveUp,
            "down" => HtmlSourceEditor.ActionKind.MoveDown,
            "duplicate" => HtmlSourceEditor.ActionKind.Duplicate,
            "delete" => HtmlSourceEditor.ActionKind.Delete,
            _ => (HtmlSourceEditor.ActionKind?)null
        };
        if (kind == null || string.IsNullOrEmpty(htmlFile) || !File.Exists(htmlFile))
            return JsonSerializer.Serialize(new { ok = false, error = "unknown action or missing file" });

        string before = File.ReadAllText(htmlFile);
        bool ok = HtmlSourceEditor.Apply(htmlFile, line, kind.Value);
        string after = ok ? File.ReadAllText(htmlFile) : before;
        if (ok) Log.Info("studio", $"HTML {act} -> {Path.GetFileName(htmlFile)}:{line}");
        return JsonSerializer.Serialize(new { ok, file = htmlFile, before, after });
    }

    string HandleSaveAll(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        int savedCss = 0, savedPresets = 0;

        if (root.TryGetProperty("cssRules", out var cssArr) && cssArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var r in cssArr.EnumerateArray())
            {
                string cssFile = r.TryGetProperty("cssFile", out var fP) ? fP.GetString() : "";
                string className = r.TryGetProperty("className", out var cP) ? cP.GetString() : "";
                var updates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var removals = new List<string>();
                if (r.TryGetProperty("updates", out var uP) && uP.ValueKind == JsonValueKind.Object)
                    foreach (var kv in uP.EnumerateObject()) updates[kv.Name] = kv.Value.GetString() ?? "";
                if (r.TryGetProperty("removals", out var rP) && rP.ValueKind == JsonValueKind.Array)
                    foreach (var it in rP.EnumerateArray()) if (it.ValueKind == JsonValueKind.String) removals.Add(it.GetString()!);
                if (CssRuleEditor.WriteRule(cssFile, className, updates, removals))
                    savedCss++;
            }
        }

        // Veri dosyasi destekli Node degisikliklerini (orn. ParticleNode -> *.particle.json) geri yaz
        var hr = _shell?.ActiveHost;
        if (hr != null && root.TryGetProperty("presetNodeIds", out var pnArr) && pnArr.ValueKind == JsonValueKind.Array)
        {
            var touchedFiles = new Dictionary<string, List<ParticleNode>>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in pnArr.EnumerateArray())
            {
                if (it.ValueKind != JsonValueKind.Number) continue;
                if (!_idToNode.TryGetValue(it.GetInt32(), out var n) || n.IsDestroyed || n is not ParticleNode pn) continue;
                if (string.IsNullOrEmpty(pn.DebugSourceFile)) continue;
                string full = Path.Combine(hr.ProjectRoot, "src", pn.DebugSourceFile.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(full)) continue;
                if (!touchedFiles.TryGetValue(full, out var list)) touchedFiles[full] = list = new List<ParticleNode>();
                list.Add(pn);
            }
            foreach (var kv in touchedFiles)
            {
                var preset = ParticlePreset.Parse(File.ReadAllText(kv.Key));
                for (int i = 0; i < kv.Value.Count; i++)
                {
                    var pn = kv.Value[i];
                    int idx = pn.DebugSourceLine;
                    if (idx < 0 || idx >= preset.Layers.Count) continue;
                    var d = preset.Layers[idx];
                    d.Name = pn.Name;
                    d.BlendMode = pn.BlendMode;
                    d.MaxParticles = pn.maxParticles;
                    d.Rate = pn.emission.rateOverTime;
                    d.LifeMin = pn.lifetime.min; d.LifeMax = pn.lifetime.max;
                    d.SizeMin = pn.size.min; d.SizeMax = pn.size.max;
                    d.SpeedMin = pn.speed.min; d.SpeedMax = pn.speed.max;
                    d.BoxW = pn.shape.boxSize.x; d.BoxH = pn.shape.boxSize.y;
                    var col = pn.color.color;
                    d.ColorHex = $"#{col.r:X2}{col.g:X2}{col.b:X2}";
                    d.MaxAlpha = pn.alpha.max;
                    d.NoiseStrength = pn.noise.strength;
                    d.NoiseFrequency = pn.noise.frequency;
                    d.NoiseScroll = pn.noise.scrollSpeed;
                }
                File.WriteAllText(kv.Key, preset.ToJson(), new UTF8Encoding(false));
                savedPresets++;
            }
        }

        Log.Info("studio", $"Save All: {savedCss} CSS rule(s), {savedPresets} data preset(s)");
        return JsonSerializer.Serialize(new { ok = true, savedCss, savedPresets });
    }

    string HandleFileRestore(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        string file = root.TryGetProperty("file", out var fP) ? fP.GetString() : "";
        string content = root.TryGetProperty("content", out var cP) ? cP.GetString() : null;
        var hr = _shell?.ActiveHost;
        if (hr == null || string.IsNullOrEmpty(file) || content == null)
            return JsonSerializer.Serialize(new { ok = false, error = "invalid restore" });

        string full = Path.GetFullPath(file);
        string projRoot = Path.GetFullPath(hr.ProjectRoot);
        if (!full.StartsWith(projRoot, StringComparison.OrdinalIgnoreCase))
            return JsonSerializer.Serialize(new { ok = false, error = "outside project root" });

        File.WriteAllText(full, content, new UTF8Encoding(false));
        Log.Info("studio", $"Restored {Path.GetFileName(full)} (Undo/Redo)");
        return JsonSerializer.Serialize(new { ok = true });
    }

    static string ResolveWebDir()
    {
        // Gelistirme sirasinda dogrudan studio/web/ klasorunden servis eder (F5 = aninda guncelleme)
        string devDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "web"));
        if (Directory.Exists(devDir)) return devDir;
        return Path.Combine(AppContext.BaseDirectory, "web");
    }

    // Tek generic property yazici: herhangi bir Node / nested struct yolunu reflection ile gunceller.
    string HandleNodeSet(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        int id = root.TryGetProperty("id", out var idP) ? idP.GetInt32() : 0;
        string path = root.TryGetProperty("path", out var pP) ? pP.GetString() : "";
        if (!root.TryGetProperty("value", out var valP))
            return JsonSerializer.Serialize(new { ok = false, error = "value required" });
        if (!_idToNode.TryGetValue(id, out var node) || node.IsDestroyed)
            return JsonSerializer.Serialize(new { ok = false, error = "node not found" });

        bool ok = NodeSchema.SetPath(node, path, valP);
        // ParticleNode gibi prewarm simulasyonlarda degisim aninda gorunsun diye yeniden on-isit
        if (ok && node is ParticleNode pn)
            pn.Play();
        return JsonSerializer.Serialize(new { ok });
    }

    string HandleProjectOpen(string body)
    {
        using var doc = JsonDocument.Parse(body);
        string path = doc.RootElement.TryGetProperty("path", out var p) ? p.GetString() : "";
        bool ok = _shell != null && !string.IsNullOrEmpty(path) && _shell.OpenProject(path);
        return JsonSerializer.Serialize(new { ok });
    }

    string HandleProjectNew(string body)
    {
        using var doc = JsonDocument.Parse(body);
        string name = doc.RootElement.TryGetProperty("name", out var p) ? p.GetString() : "NewGame";
        bool ok = _shell != null && _shell.CreateAndOpenProject(name);
        return JsonSerializer.Serialize(new { ok });
    }

    string HandleDevice(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var r = doc.RootElement;
        string name = r.TryGetProperty("name", out var nP) ? nP.GetString() : (_shell?.CurrentDevice.Name ?? "Free");
        bool portrait = r.TryGetProperty("portrait", out var pP) ? pP.GetBoolean() : (_shell?.Portrait ?? false);
        _shell?.SetDevice(name, portrait);
        return JsonSerializer.Serialize(new { ok = true });
    }

    string HandleTheme(string body)
    {
        using var doc = JsonDocument.Parse(body);
        string name = doc.RootElement.TryGetProperty("name", out var p) ? (p.GetString() ?? "") : "";
        _shell?.SetTheme(name);
        return JsonSerializer.Serialize(new { ok = true });
    }

    string HandleLanguage(string body)
    {
        using var doc = JsonDocument.Parse(body);
        string code = doc.RootElement.TryGetProperty("code", out var p) ? (p.GetString() ?? "") : "";
        Localize.Language = code;
        return JsonSerializer.Serialize(new { ok = true, language = Localize.Language ?? "" });
    }

    string HandlePlatform(string body)
    {
        using var doc = JsonDocument.Parse(body);
        string name = doc.RootElement.TryGetProperty("platform", out var p) ? (p.GetString() ?? "") : "";
        if (string.IsNullOrWhiteSpace(name))
            Platform.Override = null;
        else if (Enum.TryParse<RuntimePlatform>(name, true, out var rp))
            Platform.Override = rp;
        else
            return JsonSerializer.Serialize(new { ok = false, error = "unknown platform: " + name });
        return JsonSerializer.Serialize(new { ok = true, platformOverride = Platform.Override?.ToString() ?? "", currentPlatform = Platform.Current.ToString() });
    }

    string HandleAnim(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var r = doc.RootElement;
        string action = r.TryGetProperty("action", out var aP) ? aP.GetString() : "";
        if (action == "replay") _shell?.ReplayAnimations();
        else if (action == "pause") KeyframePlayer.Paused = !KeyframePlayer.Paused;
        else if (action == "speed" && r.TryGetProperty("scale", out var sP)) KeyframePlayer.TimeScale = sP.GetSingle();
        return JsonSerializer.Serialize(new { ok = true, paused = KeyframePlayer.Paused, timeScale = KeyframePlayer.TimeScale });
    }

    string HandleInspect(string body)
    {
        using var doc = JsonDocument.Parse(body);
        bool en = doc.RootElement.TryGetProperty("enabled", out var p) ? p.GetBoolean() : !(_shell?.InspectMode ?? false);
        _shell?.SetInspectMode(en);
        return JsonSerializer.Serialize(new { ok = true, inspectMode = _shell?.InspectMode ?? false });
    }

    string HandleBuildAot()
    {
        bool started = _shell?.StartAotBuild() ?? false;
        return JsonSerializer.Serialize(new { ok = started });
    }

    static string HandleLogs(string _)
    {
        var buf = new LogEntry[120];
        int n = Log.Tail(buf, 120);
        var list = new List<object>(n);
        for (int i = 0; i < n; i++)
            list.Add(new { level = buf[i].Level.ToString(), tag = buf[i].Tag, msg = buf[i].Message, ctx = buf[i].Context });
        return JsonSerializer.Serialize(new { ok = true, entries = list });
    }

    string HandleReload()
    {
        bool ok = _shell?.ActiveHost?.CompileAndLoad() ?? false;
        return JsonSerializer.Serialize(new { ok });
    }

    static bool TryPx(string s, out float v)
    {
        v = 0f;
        if (string.IsNullOrWhiteSpace(s)) return false;
        s = s.Trim();
        if (s.EndsWith("px", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 2).Trim();
        return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
    }

    static bool TryFloat(string s, out float v)
        => float.TryParse((s ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v);

    static bool TryHexColor(string s, out Color c)
    {
        c = default;
        if (string.IsNullOrEmpty(s) || s[0] != '#' || (s.Length != 7 && s.Length != 9)) return false;
        if (!byte.TryParse(s.Substring(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r)) return false;
        if (!byte.TryParse(s.Substring(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g)) return false;
        if (!byte.TryParse(s.Substring(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b)) return false;
        byte a = 255;
        if (s.Length == 9 && !byte.TryParse(s.Substring(7, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out a)) return false;
        c = new Color(r, g, b, a);
        return true;
    }

    public void Dispose()
    {
        _running = false;
        try { _listener?.Stop(); _listener?.Close(); } catch { }
    }

}
