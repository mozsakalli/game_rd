using System;
using System.Globalization;
using Digiplay;

namespace Digiplay.Board;

// Sunucu api/config/{gameId}/settings yanitindaki "settings" objesi (Unity GameSettings.cs ile birebir).
// AOT-safe: harici JSON kutuphanesi kullanmaz.
public sealed class GameSettings
{
    const string PrivacyPrefKey = "privacy_policy_date";

    public string IosSoftVersion = "";
    public string IosForceVersion = "";
    public string AndroidSoftVersion = "";
    public string AndroidForceVersion = "";
    public bool Maintenance;
    public string PrivacyUrl = "";
    public string TermsUrl = "";
    public string SupportUrl = "";
    public string DeleteAccountUrl = "";
    public int PolicyVersion;
    public bool Loaded;

    public bool ShouldForceUpdate(string appVersion = null)
    {
        string minVer = Platform.IsIOS ? IosForceVersion
            : Platform.IsAndroid ? AndroidForceVersion
            : "";
        if (string.IsNullOrWhiteSpace(minVer))
            return false;
        string cur = string.IsNullOrWhiteSpace(appVersion) ? AppInfo.Version : appVersion;
        return CompareSemver(cur, minVer) < 0;
    }

    public bool IsPrivacyChanged()
    {
        int saved = PlayerPrefs.GetInt(PrivacyPrefKey, 0);
        // Ilk kurulumda (saved == 0) kullanici henuz kabul etmemistir -> degisiklik uyarisi gosterme.
        if (saved == 0) return false;
        return PolicyVersion > saved;
    }

    public void AcceptPrivacy()
    {
        if (PolicyVersion > 0)
        {
            PlayerPrefs.SetInt(PrivacyPrefKey, PolicyVersion);
            PlayerPrefs.Save();
        }
    }

    public static int CompareSemver(string current, string target)
    {
        var p1 = (current ?? "").Split('.');
        var p2 = (target ?? "").Split('.');
        int len = Math.Max(p1.Length, p2.Length);
        for (int i = 0; i < len; i++)
        {
            int a = i < p1.Length && int.TryParse(p1[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int av) ? av : 0;
            int b = i < p2.Length && int.TryParse(p2[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int bv) ? bv : 0;
            if (a != b) return a < b ? -1 : 1;
        }
        return 0;
    }

    public void ParseFromSettingsJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return;
        IosSoftVersion = ReadString(json, "ios_soft_version") ?? IosSoftVersion;
        IosForceVersion = ReadString(json, "ios_force_version") ?? IosForceVersion;
        AndroidSoftVersion = ReadString(json, "android_soft_version") ?? AndroidSoftVersion;
        AndroidForceVersion = ReadString(json, "android_force_version") ?? AndroidForceVersion;
        if (TryReadBool(json, "maintenance", out bool m)) Maintenance = m;
        PrivacyUrl = ReadString(json, "privacy_url") ?? PrivacyUrl;
        TermsUrl = ReadString(json, "terms_url") ?? TermsUrl;
        SupportUrl = ReadString(json, "support_url") ?? SupportUrl;
        DeleteAccountUrl = ReadString(json, "delete_account_url") ?? DeleteAccountUrl;
        if (TryReadInt(json, "policy_version", out int pv)) PolicyVersion = pv;
        Loaded = true;
    }

    static int FindValueStart(string json, string key)
    {
        string needle = "\"" + key + "\"";
        int idx = json.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return -1;
        int colon = json.IndexOf(':', idx + needle.Length);
        if (colon < 0) return -1;
        int i = colon + 1;
        while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
        return i < json.Length ? i : -1;
    }

    static string ReadString(string json, string key)
    {
        int i = FindValueStart(json, key);
        if (i < 0 || json[i] != '"') return null;
        int end = i + 1;
        while (end < json.Length)
        {
            if (json[end] == '\\') { end += 2; continue; }
            if (json[end] == '"') break;
            end++;
        }
        if (end >= json.Length) return null;
        return json.Substring(i + 1, end - i - 1).Replace("\\/", "/");
    }

    static bool TryReadBool(string json, string key, out bool val)
    {
        val = false;
        int i = FindValueStart(json, key);
        if (i < 0) return false;
        if (json.Length - i >= 4 && string.Compare(json, i, "true", 0, 4, StringComparison.OrdinalIgnoreCase) == 0)
        { val = true; return true; }
        if (json.Length - i >= 5 && string.Compare(json, i, "false", 0, 5, StringComparison.OrdinalIgnoreCase) == 0)
        { val = false; return true; }
        return false;
    }

    static bool TryReadInt(string json, string key, out int val)
    {
        val = 0;
        int i = FindValueStart(json, key);
        if (i < 0) return false;
        int end = i;
        if (end < json.Length && json[end] == '-') end++;
        while (end < json.Length && char.IsDigit(json[end])) end++;
        if (end == i) return false;
        return int.TryParse(json.Substring(i, end - i), NumberStyles.Integer, CultureInfo.InvariantCulture, out val);
    }
}
