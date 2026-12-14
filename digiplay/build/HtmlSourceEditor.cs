using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Digiplay.Build;

// Authored .html kaynak dosyalarinda element duzeyi guvenli islemler (MoveUp, MoveDown, Duplicate, Delete).
// {Binding}, onclick, data-loc ve tum attribute/girintiler birebir korunur.
public static class HtmlSourceEditor
{
    public enum ActionKind { MoveUp, MoveDown, Duplicate, Delete }

    public static bool Apply(string htmlPath, int line1Based, ActionKind action)
    {
        if (string.IsNullOrEmpty(htmlPath) || !File.Exists(htmlPath) || line1Based < 1)
            return false;

        string raw = File.ReadAllText(htmlPath);
        string nl = raw.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = new List<string>(raw.Replace("\r\n", "\n").Split('\n'));
        int idx = line1Based - 1;
        if (idx < 0 || idx >= lines.Count)
            return false;

        if (!TryFindElementSpan(lines, idx, out int start, out int end))
            return false;

        switch (action)
        {
            case ActionKind.Delete:
                lines.RemoveRange(start, end - start + 1);
                break;

            case ActionKind.Duplicate:
            {
                var copy = lines.GetRange(start, end - start + 1);
                lines.InsertRange(end + 1, copy);
                break;
            }

            case ActionKind.MoveUp:
            {
                int prev = start - 1;
                while (prev >= 0 && string.IsNullOrWhiteSpace(lines[prev])) prev--;
                if (prev < 0) return false;
                // Ayni girinti duzeyindeki onceki kardes blogunu bul
                int myIndent = CountIndent(lines[start]);
                int prevEnd = prev;
                int prevStart = prev;
                while (prevStart > 0 && CountIndent(lines[prevStart]) > myIndent) prevStart--;
                if (CountIndent(lines[prevStart]) < myIndent) return false; // parent'in acilis satiri -> yukari cikilamaz
                var block = lines.GetRange(start, end - start + 1);
                lines.RemoveRange(start, end - start + 1);
                lines.InsertRange(prevStart, block);
                break;
            }

            case ActionKind.MoveDown:
            {
                int next = end + 1;
                while (next < lines.Count && string.IsNullOrWhiteSpace(lines[next])) next++;
                if (next >= lines.Count) return false;
                int myIndent = CountIndent(lines[start]);
                if (CountIndent(lines[next]) < myIndent) return false; // parent'in kapanis satiri -> asagi inilemez
                if (!TryFindElementSpan(lines, next, out int nextStart, out int nextEnd))
                    return false;
                var block = lines.GetRange(start, end - start + 1);
                lines.RemoveRange(start, end - start + 1);
                int insertAt = nextEnd - (end - start);
                lines.InsertRange(insertAt, block);
                break;
            }
        }

        File.WriteAllText(htmlPath, string.Join(nl, lines), new UTF8Encoding(false));
        return true;
    }

    static bool TryFindElementSpan(List<string> lines, int startLine, out int start, out int end)
    {
        start = end = startLine;
        string first = lines[startLine].Trim();
        if (!first.StartsWith("<", StringComparison.Ordinal) || first.StartsWith("</", StringComparison.Ordinal))
            return false;

        // Tek satirda kendini kapatan (<img ... />) veya ayni satirda </tag> ile biten element
        if (first.EndsWith("/>", StringComparison.Ordinal))
            return true;
        string tagName = ExtractTagName(first);
        if (string.IsNullOrEmpty(tagName))
            return false;
        if (first.Contains("</" + tagName + ">", StringComparison.OrdinalIgnoreCase))
            return true;

        // Cok satirli element: acilis/kapanis derinligini takip et
        int depth = 0;
        string openPrefix = "<" + tagName;
        string closeTag = "</" + tagName + ">";
        for (int i = startLine; i < lines.Count; i++)
        {
            string t = lines[i].Trim();
            if (t.StartsWith(openPrefix, StringComparison.OrdinalIgnoreCase))
            {
                int after = openPrefix.Length;
                bool boundary = after >= t.Length || char.IsWhiteSpace(t[after]) || t[after] == '>' || t[after] == '/';
                if (boundary && !t.EndsWith("/>", StringComparison.Ordinal))
                    depth++;
            }
            if (t.Contains(closeTag, StringComparison.OrdinalIgnoreCase))
            {
                depth--;
                if (depth <= 0)
                {
                    end = i;
                    return true;
                }
            }
        }
        return false;
    }

    static string ExtractTagName(string trimmed)
    {
        int i = 1;
        while (i < trimmed.Length && !char.IsWhiteSpace(trimmed[i]) && trimmed[i] != '>' && trimmed[i] != '/')
            i++;
        return trimmed.Substring(1, i - 1);
    }

    static int CountIndent(string line)
    {
        int c = 0;
        while (c < line.Length && (line[c] == ' ' || line[c] == '\t')) c++;
        return c;
    }
}
