using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Digiplay;

namespace Digiplay.Board;

// Sunucu adres defteri: GET {bootstrapUrl}/api/config/{gameId}/settings -> gateways[] + seeds[].
// AOT-safe: harici JSON kutuphanesi kullanmaz (Digitoy.CoreLib uyumlu).
public sealed class ServerDirectory
{
    readonly List<string> _gateways = new();
    readonly List<string> _seeds = new();
    int _index;

    public IReadOnlyList<string> Gateways => _gateways;
    public IReadOnlyList<string> Seeds => _seeds;
    public GameSettings Settings { get; } = new();
    public bool HasGateways => _gateways.Count > 0 && _index < _gateways.Count;

    public async Task<bool> FetchAsync(int gameId, string bootstrapUrl = "https://api.digitoy.co")
    {
        string url = bootstrapUrl.TrimEnd('/') + "/api/config/" + gameId + "/settings";
        try
        {
            var req = new HttpRequest { Method = "GET", Url = url, TimeoutMs = 8000 };
            var res = await Http.SendAsync(req);
            if (res == null || !res.Ok)
            {
                Log.Warn("net", $"Settings fetch failed ({res?.Status ?? 0}): {url}");
                return false;
            }
            return ApplyJson(res.Text);
        }
        catch (Exception ex)
        {
            Log.Warn("net", $"Settings fetch error ({url}): {ex.Message}");
            return false;
        }
    }

    public bool ApplyJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return false;
        var g = ParseStringArray(json, "gateways");
        if (g.Count > 0)
        {
            _gateways.Clear();
            _gateways.AddRange(g);
            _index = 0;
        }
        var s = ParseStringArray(json, "seeds");
        if (s.Count > 0)
        {
            _seeds.Clear();
            _seeds.AddRange(s);
        }
        Settings.ParseFromSettingsJson(json);
        return _gateways.Count > 0;
    }

    public string CurrentWebSocketUrl(string fallbackHost = "node0.digitoy.co")
    {
        string host = (_index < _gateways.Count) ? _gateways[_index] : fallbackHost;
        return ToWebSocketUrl(host);
    }

    public bool MarkUnreachable()
    {
        if (_index + 1 < _gateways.Count)
        {
            _index++;
            return true;
        }
        return false;
    }

    public static string ToWebSocketUrl(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
            host = "node0.digitoy.co";
        host = host.Trim();
        if (host.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) || host.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
            return host;
        return "ws://" + host + "/api/websocket/connect";
    }

    // Minimal, AOT-safe JSON string array okuyucu: "key": ["a", "b", ...]
    public static List<string> ParseStringArray(string json, string key)
    {
        var list = new List<string>();
        if (string.IsNullOrEmpty(json)) return list;
        string needle = "\"" + key + "\"";
        int idx = json.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return list;
        int lb = json.IndexOf('[', idx + needle.Length);
        if (lb < 0) return list;
        int rb = json.IndexOf(']', lb + 1);
        if (rb < 0) return list;

        int i = lb + 1;
        while (i < rb)
        {
            int q1 = json.IndexOf('"', i);
            if (q1 < 0 || q1 >= rb) break;
            int q2 = json.IndexOf('"', q1 + 1);
            if (q2 < 0 || q2 >= rb) break;
            string val = json.Substring(q1 + 1, q2 - q1 - 1).Trim();
            if (val.Length > 0) list.Add(val);
            i = q2 + 1;
        }
        return list;
    }
}
