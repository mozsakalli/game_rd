using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Digiplay.Build;

// Authored .css dosyalarindaki .class { ... } kurallarini okur ve yerinde gunceller.
// Runtime/computed degerleri asla dosyaya sizdirmaz; var(--...) ve % degerleri aynen korunur.
public static class CssRuleEditor
{
    public sealed class PropEntry
    {
        public string Name;
        public string Value;
    }

    public sealed class RuleInfo
    {
        public string ClassName;
        public int Line;
        public readonly List<PropEntry> Props = new();
    }

    public static RuleInfo ReadRule(string cssPath, string className)
    {
        if (string.IsNullOrEmpty(cssPath) || !File.Exists(cssPath) || string.IsNullOrWhiteSpace(className))
            return null;
        string text = File.ReadAllText(cssPath);
        if (!TryFindClassBlock(text, className.Trim(), out int line, out int bodyStart, out int bodyEnd))
            return null;

        var info = new RuleInfo { ClassName = className.Trim(), Line = line };
        string body = text.Substring(bodyStart, bodyEnd - bodyStart);
        ParseDeclarations(body, info.Props);
        return info;
    }

    public static bool WriteRule(
        string cssPath,
        string className,
        IReadOnlyDictionary<string, string> updates,
        IReadOnlyCollection<string> removals = null)
    {
        if (string.IsNullOrEmpty(cssPath) || !File.Exists(cssPath) || string.IsNullOrWhiteSpace(className))
            return false;

        string text = File.ReadAllText(cssPath);
        string nl = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string cls = className.Trim();

        if (!TryFindClassBlock(text, cls, out _, out int bodyStart, out int bodyEnd))
        {
            // Kural henuz dosyada yoksa sona temiz blok ekle
            if (updates == null || updates.Count == 0)
                return false;
            var sbNew = new StringBuilder(text);
            if (sbNew.Length > 0 && sbNew[sbNew.Length - 1] != '\n') sbNew.Append(nl);
            sbNew.Append(nl).Append('.').Append(cls).Append(" {").Append(nl);
            foreach (var kv in updates)
                if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                    sbNew.Append("  ").Append(kv.Key.Trim()).Append(": ").Append(kv.Value.Trim()).Append(';').Append(nl);
            sbNew.Append('}').Append(nl);
            File.WriteAllText(cssPath, sbNew.ToString(), new UTF8Encoding(false));
            return true;
        }

        var existing = new List<PropEntry>();
        ParseDeclarations(text.Substring(bodyStart, bodyEnd - bodyStart), existing);

        var removeSet = removals != null
            ? new HashSet<string>(removals, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var pending = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (updates != null)
            foreach (var kv in updates)
                if (!string.IsNullOrWhiteSpace(kv.Key))
                    pending[kv.Key.Trim()] = (kv.Value ?? "").Trim();

        var merged = new List<PropEntry>(existing.Count + pending.Count);
        for (int i = 0; i < existing.Count; i++)
        {
            var e = existing[i];
            if (removeSet.Contains(e.Name))
                continue;
            if (pending.TryGetValue(e.Name, out string newVal))
            {
                if (!string.IsNullOrWhiteSpace(newVal))
                    merged.Add(new PropEntry { Name = e.Name, Value = newVal });
                pending.Remove(e.Name);
            }
            else
            {
                merged.Add(e);
            }
        }
        foreach (var kv in pending)
        {
            if (!removeSet.Contains(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                merged.Add(new PropEntry { Name = kv.Key, Value = kv.Value });
        }

        var bodySb = new StringBuilder();
        bodySb.Append(nl);
        for (int i = 0; i < merged.Count; i++)
            bodySb.Append("  ").Append(merged[i].Name).Append(": ").Append(merged[i].Value).Append(';').Append(nl);

        string updated = text.Substring(0, bodyStart) + bodySb + text.Substring(bodyEnd);
        File.WriteAllText(cssPath, updated, new UTF8Encoding(false));
        return true;
    }

    static bool TryFindClassBlock(string css, string className, out int line, out int bodyStart, out int bodyEnd)
    {
        line = 0; bodyStart = bodyEnd = 0;
        string needle = "." + className;
        int pos = 0;
        int n = css.Length;

        while (pos < n)
        {
            int idx = css.IndexOf(needle, pos, StringComparison.Ordinal);
            if (idx < 0) return false;
            int after = idx + needle.Length;
            bool beforeOk = idx == 0 || char.IsWhiteSpace(css[idx - 1]) || css[idx - 1] == '}' || css[idx - 1] == ',';
            // :active / :disabled gibi pseudo varyant degil, yalin kural blogu olsun
            bool afterOk = after < n && (char.IsWhiteSpace(css[after]) || css[after] == '{' || css[after] == ',');
            if (beforeOk && afterOk)
            {
                // Yorum icinde degilse
                int openBrace = css.IndexOf('{', after);
                if (openBrace < 0) return false;
                // Araya baska '}' veya ':' girmesin (pseudo-class veya ic ice blok olmasin)
                string between = css.Substring(after, openBrace - after);
                if (between.IndexOf('}') < 0 && between.IndexOf(':') < 0)
                {
                    int closeBrace = css.IndexOf('}', openBrace + 1);
                    if (closeBrace < 0) return false;
                    line = 1;
                    for (int k = 0; k < idx; k++) if (css[k] == '\n') line++;
                    bodyStart = openBrace + 1;
                    bodyEnd = closeBrace;
                    return true;
                }
            }
            pos = after;
        }
        return false;
    }

    static void ParseDeclarations(string body, List<PropEntry> outList)
    {
        // Basit /* ... */ yorum temizleme
        var clean = new StringBuilder(body.Length);
        for (int i = 0; i < body.Length; i++)
        {
            if (i + 1 < body.Length && body[i] == '/' && body[i + 1] == '*')
            {
                int end = body.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) break;
                i = end + 1;
                continue;
            }
            clean.Append(body[i]);
        }

        string s = clean.ToString();
        int start = 0, depth = 0;
        for (int i = 0; i <= s.Length; i++)
        {
            char c = i < s.Length ? s[i] : ';';
            if (c == '(') depth++;
            else if (c == ')' && depth > 0) depth--;
            else if (c == ';' && depth == 0)
            {
                string decl = s.Substring(start, i - start).Trim();
                int col = decl.IndexOf(':');
                if (col > 0)
                {
                    string prop = decl.Substring(0, col).Trim();
                    string val = decl.Substring(col + 1).Trim();
                    if (prop.Length > 0 && val.Length > 0)
                        outList.Add(new PropEntry { Name = prop, Value = val });
                }
                start = i + 1;
            }
        }
    }
}
