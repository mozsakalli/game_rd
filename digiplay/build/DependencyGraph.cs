using System;
using System.Collections.Generic;
using System.IO;

namespace Digiplay.Build;

public enum AssetKind { Unknown, Sprite, Font, Audio, Mesh, Data }

public sealed class AssetInfo
{
    public string Key;       // assets/ kokune goreli, '/' ayrimli ("ui/coin.png")
    public string FullPath;
    public AssetKind Kind;
    public int Width, Height; // gorseller icin basliktan (ImageHeader)
    public long FileSize;
    public readonly HashSet<string> UsedBy = new(StringComparer.OrdinalIgnoreCase); // kullanan ekran/kaynak adlari
}

public sealed class AtlasPlan
{
    // Grup adi -> o atlasa girecek kullanilan gorsel anahtarlari
    public readonly Dictionary<string, List<string>> Groups = new(StringComparer.OrdinalIgnoreCase);
    // Buyuk (AtlasMaxSingleSize ustu) veya atlas disi kullanilan gorseller
    public readonly List<string> Standalone = new();
    // Hicbir kod/HTML/CSS tarafindan kullanilmayan (deneysel/olu) asset'ler -> Release'e GIRMEZ!
    public readonly List<string> ExcludedUnused = new();
}

// Asset bagimlilik agaci (reachability / tree-shaking) + akilli atlas planlayici.
public static class DependencyGraph
{
    public static Dictionary<string, AssetInfo> ScanAssets(string srcDir, string themeDir = null, string sharedAssetsDir = null)
    {
        var map = new Dictionary<string, AssetInfo>(StringComparer.OrdinalIgnoreCase);
        // 1) En altta ortak board/assets/ (fontlar, sosyal ikonlar) — oyun ayni key'i koyarsa ezer
        if (!string.IsNullOrEmpty(sharedAssetsDir) && Directory.Exists(sharedAssetsDir))
            ScanDirInto(sharedAssetsDir, map, skipReservedRoots: true);
        // 2) Oyunun kendi src/ klasoru
        ScanDirInto(srcDir, map, skipReservedRoots: true);
        // 3) Aktif tema varsa ayni goreli anahtardaki gorsel/font/ses varsayilanin yerine gecer:
        //    ezilen varsayilan dosya haritadan duser -> release'e/atlasa HIC girmez.
        if (!string.IsNullOrEmpty(themeDir) && Directory.Exists(themeDir))
            ScanDirInto(themeDir, map, skipReservedRoots: false);
        return map;
    }

    static void ScanDirInto(string dir, Dictionary<string, AssetInfo> map, bool skipReservedRoots = false)
    {
        if (!Directory.Exists(dir))
            return;

        foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(dir, file).Replace('\\', '/');
            if (skipReservedRoots && IsReservedSubdir(rel))
                continue;
            var kind = Classify(Path.GetExtension(file));
            if (kind == AssetKind.Unknown)
                continue;
            var fi = new FileInfo(file);
            var info = new AssetInfo
            {
                Key = rel,
                FullPath = file,
                Kind = kind,
                FileSize = fi.Length
            };
            if (kind == AssetKind.Sprite && ImageHeader.TryReadSize(file, out int w, out int h))
            {
                info.Width = w;
                info.Height = h;
            }
            map[rel] = info;
        }
    }

    public static bool IsReservedSubdir(string relSlash)
        => relSlash.StartsWith("themes/", StringComparison.OrdinalIgnoreCase)
        || relSlash.StartsWith("modules/", StringComparison.OrdinalIgnoreCase);

    // "./sprites/logo.png" veya "../shared/bg.png" gibi goreli yollari src/ kokune goreli kanonik anahtara cevirir.
    public static string ResolveAssetKey(string raw, string sourceDirRel)
    {
        if (string.IsNullOrWhiteSpace(raw)) return raw;
        string s = raw.Trim().Replace('\\', '/');
        if (!s.StartsWith("./", StringComparison.Ordinal) && !s.StartsWith("../", StringComparison.Ordinal))
            return s.TrimStart('/');

        var parts = new List<string>();
        if (!string.IsNullOrEmpty(sourceDirRel))
        {
            foreach (string seg in sourceDirRel.Replace('\\', '/').Split('/'))
                if (seg.Length > 0 && seg != ".")
                    parts.Add(seg);
        }
        foreach (string seg in s.Split('/'))
        {
            if (seg.Length == 0 || seg == ".") continue;
            if (seg == "..")
            {
                if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
            }
            else parts.Add(seg);
        }
        return string.Join("/", parts);
    }

    public static AssetKind Classify(string ext) => ext.ToLowerInvariant() switch
    {
        ".png" or ".jpg" or ".jpeg" or ".svg" => AssetKind.Sprite,
        ".ttf" or ".otf" => AssetKind.Font,
        ".mp3" or ".ogg" or ".wav" => AssetKind.Audio,
        ".fbx" => AssetKind.Mesh,
        ".json" or ".fx" => AssetKind.Data,
        _ => AssetKind.Unknown
    };

    // Tum .html, .css, .cs kaynaklarini tarayarak hangi ekran/kaynak hangi asset'i kullaniyor isaretler.
    public static void AnalyzeUsage(string projectRoot, ProjectConfig cfg, Dictionary<string, AssetInfo> assets)
    {
        // digiplay.json'da tanimli fontlar kok kabul edilir
        foreach (var kv in cfg.Fonts)
        {
            string norm = kv.Value?.Replace('\\', '/');
            if (norm != null && assets.TryGetValue(norm, out var fi))
                fi.UsedBy.Add("config:fonts");
        }

        // Kisa ad -> tam anahtar esleme (uzantisiz veya Assets.g.cs sabit adiyla)
        var byNoExt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var byIdent = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in assets)
        {
            string key = kv.Key;
            int dot = key.LastIndexOf('.');
            if (dot > 0)
                byNoExt[key.Substring(0, dot)] = key;
            byIdent[ToIdentifier(key)] = key;
        }

        string srcDir = Path.Combine(projectRoot, "src");
        if (!Directory.Exists(srcDir))
            return;

        foreach (string file in Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(srcDir, file).Replace('\\', '/');
            if (IsReservedSubdir(rel))
                continue;
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext != ".html" && ext != ".css" && ext != ".cs" && ext != ".json")
                continue;
            string owner = Path.GetFileNameWithoutExtension(file);
            string fileDirRel = Path.GetDirectoryName(rel)?.Replace('\\', '/') ?? "";
            string content = File.ReadAllText(file);

            // 1) HTML src="..." / CSS url(...) — tam ve ./ goreli yollar
            ScanQuotedRefs(content, fileDirRel, owner, assets, byNoExt);

            // 2) C# Assets.Sprites.<Ident> / Assets.Fonts.<Ident> / Assets.Audio.<Ident>
            if (ext == ".cs")
                ScanCsAssetIdents(content, owner, assets, byIdent);

            // 3) CSS font-family: <name> -> cfg.Fonts[name]
            if (ext == ".css")
                ScanCssFonts(content, owner, cfg, assets);
        }
    }

    static void ScanQuotedRefs(string text, string fileDirRel, string owner, Dictionary<string, AssetInfo> assets, Dictionary<string, string> byNoExt)
    {
        foreach (var kv in assets)
        {
            if (text.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase) >= 0)
                kv.Value.UsedBy.Add(owner);
        }
        foreach (var kv in byNoExt)
        {
            if (text.IndexOf("\"" + kv.Key + "\"", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("'" + kv.Key + "'", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("(" + kv.Key + ")", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                assets[kv.Value].UsedBy.Add(owner);
            }
        }
        // "./..." ve "../..." goreli yollarini coz
        int pos = 0;
        while (pos < text.Length)
        {
            int idx = text.IndexOf("./", pos, StringComparison.Ordinal);
            if (idx < 0) break;
            int start = idx;
            if (start > 0 && text[start - 1] == '.') start--;
            int end = idx + 2;
            while (end < text.Length)
            {
                char c = text[end];
                if (c == '"' || c == '\'' || c == ')' || c == ' ' || c == '\r' || c == '\n' || c == '\t' || c == '>')
                    break;
                end++;
            }
            string raw = text.Substring(start, end - start);
            string resolved = ResolveAssetKey(raw, fileDirRel);
            if (assets.TryGetValue(resolved, out var info))
                info.UsedBy.Add(owner);
            else if (byNoExt.TryGetValue(resolved, out string fullKey))
                assets[fullKey].UsedBy.Add(owner);
            pos = end;
        }
    }

    static void ScanCsAssetIdents(string text, string owner, Dictionary<string, AssetInfo> assets, Dictionary<string, string> byIdent)
    {
        foreach (var kv in byIdent)
        {
            if (text.IndexOf("." + kv.Key, StringComparison.Ordinal) >= 0)
                assets[kv.Value].UsedBy.Add(owner);
        }
    }

    static void ScanCssFonts(string css, string owner, ProjectConfig cfg, Dictionary<string, AssetInfo> assets)
    {
        int i = 0;
        while ((i = css.IndexOf("font-family", i, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            int col = css.IndexOf(':', i);
            if (col < 0) break;
            int semi = css.IndexOf(';', col);
            if (semi < 0) semi = css.Length;
            string name = css.Substring(col + 1, semi - col - 1).Trim().Trim('"', '\'');
            if (cfg.Fonts.TryGetValue(name, out string rel))
            {
                rel = rel.Replace('\\', '/');
                if (assets.TryGetValue(rel, out var info))
                    info.UsedBy.Add(owner);
            }
            i = semi;
        }
    }

    // Akilli Atlas Planlayici:
    // - Kullanilmayan (deneysel) asset'ler ExcludedUnused listesine (Release'e GIRMEZ).
    // - Buyuk gorseller (> AtlasMaxSingleSize) Standalone kalir.
    // - Acik digiplay.json gruplari oncelikli; kalanlar: 2+ ekran -> "common", 1 ekran -> o ekranin grubu.
    public static AtlasPlan BuildSmartAtlasPlan(ProjectConfig cfg, Dictionary<string, AssetInfo> assets)
    {
        var plan = new AtlasPlan();
        int maxSingle = Math.Max(64, cfg.AtlasMaxSingleSize);

        foreach (var kv in assets)
        {
            var a = kv.Value;
            if (a.UsedBy.Count == 0)
            {
                plan.ExcludedUnused.Add(a.Key);
                continue;
            }
            if (a.Kind != AssetKind.Sprite)
                continue;

            if (a.Width > maxSingle || a.Height > maxSingle)
            {
                plan.Standalone.Add(a.Key);
                continue;
            }

            string group = MatchExplicitGroup(cfg, a.Key);
            if (group == null)
            {
                if (a.UsedBy.Count >= 2)
                    group = "common";
                else
                {
                    foreach (var u in a.UsedBy) { group = u.ToLowerInvariant(); break; }
                    group ??= "common";
                }
            }

            if (!plan.Groups.TryGetValue(group, out var list))
                plan.Groups[group] = list = new List<string>();
            list.Add(a.Key);
        }

        plan.Standalone.Sort(StringComparer.Ordinal);
        plan.ExcludedUnused.Sort(StringComparer.Ordinal);
        foreach (var list in plan.Groups.Values)
            list.Sort(StringComparer.Ordinal);

        return plan;
    }

    static string MatchExplicitGroup(ProjectConfig cfg, string key)
    {
        foreach (var kv in cfg.AtlasGroups)
        {
            if (kv.Value == null) continue;
            for (int i = 0; i < kv.Value.Count; i++)
            {
                string prefix = kv.Value[i]?.Replace('\\', '/');
                if (!string.IsNullOrEmpty(prefix) && key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return kv.Key;
            }
        }
        return null;
    }

    // "ui/icon-coin.png" -> "Ui_IconCoin" (C# gecerli sabit adi)
    public static string ToIdentifier(string assetKey)
    {
        int dot = assetKey.LastIndexOf('.');
        string stem = dot > 0 ? assetKey.Substring(0, dot) : assetKey;
        var chars = new List<char>(stem.Length);
        bool cap = true;
        for (int i = 0; i < stem.Length; i++)
        {
            char c = stem[i];
            if (c == '/' || c == '\\')
            {
                chars.Add('_');
                cap = true;
            }
            else if (!char.IsLetterOrDigit(c))
            {
                cap = true;
            }
            else
            {
                chars.Add(cap ? char.ToUpperInvariant(c) : c);
                cap = false;
            }
        }
        if (chars.Count == 0 || char.IsDigit(chars[0]))
            chars.Insert(0, '_');
        return new string(chars.ToArray());
    }
}
