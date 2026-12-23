using System;
using System.Collections.Generic;
using System.Text;

using Digiplay;

namespace Digiplay.Build;

// Hafif, AOT-uyumlu HTML-benzeri UI sablon AST ve parser.
// Bozuk/eksik tag'de cokmez: Log.Warn atar ve toparlanir.
public sealed class HtmlElement
{
    public string Tag = "";
    public string RawTag = "";
    public int Line; // 1-bazli kaynak satir numarasi (dev Inspector icin)
    public readonly Dictionary<string, string> Attrs = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<HtmlElement> Children = new();
    public readonly List<HtmlElement> Nodes = new(); // sirali #text + element dugumleri (inline rich text icin)
    public string Text = ""; // dogrudan ic metin (<span>{Nick}</span> vb.)
}

public static class HtmlTemplate
{
    public static HtmlElement Parse(string html)
    {
        var root = new HtmlElement { Tag = "#root" };
        if (string.IsNullOrWhiteSpace(html))
            return root;

        try
        {
            var stack = new Stack<HtmlElement>();
            stack.Push(root);
            int i = 0, n = html.Length;

            while (i < n)
            {
                int lt = html.IndexOf('<', i);
                if (lt < 0)
                {
                    AppendText(stack.Peek(), html.Substring(i));
                    break;
                }
                if (lt > i)
                    AppendText(stack.Peek(), html.Substring(i, lt - i));

                // Yorum <!-- ... -->
                if (lt + 3 < n && html[lt + 1] == '!' && html[lt + 2] == '-' && html[lt + 3] == '-')
                {
                    int end = html.IndexOf("-->", lt + 4, StringComparison.Ordinal);
                    if (end < 0) break;
                    i = end + 3;
                    continue;
                }

                // <!DOCTYPE html> veya benzeri bildirim
                if (lt + 1 < n && html[lt + 1] == '!')
                {
                    int gt = html.IndexOf('>', lt + 2);
                    if (gt < 0) break;
                    i = gt + 1;
                    continue;
                }

                // Kapanis tag'i </tag>
                if (lt + 1 < n && html[lt + 1] == '/')
                {
                    int gt = html.IndexOf('>', lt + 2);
                    if (gt < 0) break;
                    string closeTag = html.Substring(lt + 2, gt - lt - 2).Trim().ToLowerInvariant();
                    i = gt + 1;
                    if (stack.Count > 1)
                    {
                        if (stack.Peek().Tag == closeTag)
                        {
                            stack.Pop();
                        }
                        else
                        {
                            Log.Warn("html", $"Mismatched closing tag </{closeTag}> (expected </{stack.Peek().Tag}>)");
                            while (stack.Count > 1 && stack.Peek().Tag != closeTag)
                                stack.Pop();
                            if (stack.Count > 1 && stack.Peek().Tag == closeTag)
                                stack.Pop();
                        }
                    }
                    continue;
                }

                // Acilis tag'i <tag attr="val" ...> veya <tag ... />
                int p = lt + 1;
                SkipWs(html, ref p);
                int tagStart = p;
                while (p < n && !char.IsWhiteSpace(html[p]) && html[p] != '>' && html[p] != '/')
                    p++;
                string rawTag = html.Substring(tagStart, p - tagStart);
                string tag = rawTag.ToLowerInvariant();
                if (tag.Length == 0)
                {
                    i = lt + 1;
                    continue;
                }

                var el = new HtmlElement { Tag = tag, RawTag = rawTag, Line = CountLine(html, lt) };
                bool selfClose = false;

                while (p < n)
                {
                    SkipWs(html, ref p);
                    if (p >= n) break;
                    if (html[p] == '/')
                    {
                        selfClose = true;
                        p++;
                        if (p < n && html[p] == '>') p++;
                        break;
                    }
                    if (html[p] == '>')
                    {
                        p++;
                        break;
                    }

                    int aStart = p;
                    while (p < n && !char.IsWhiteSpace(html[p]) && html[p] != '=' && html[p] != '>' && html[p] != '/')
                        p++;
                    string attrName = html.Substring(aStart, p - aStart);
                    SkipWs(html, ref p);
                    string attrVal = "true";
                    if (p < n && html[p] == '=')
                    {
                        p++;
                        SkipWs(html, ref p);
                        if (p < n && (html[p] == '"' || html[p] == '\''))
                        {
                            char q = html[p++];
                            int vStart = p;
                            while (p < n && html[p] != q) p++;
                            attrVal = DecodeEntities(html.Substring(vStart, p - vStart));
                            if (p < n && html[p] == q) p++;
                        }
                        else
                        {
                            int vStart = p;
                            while (p < n && !char.IsWhiteSpace(html[p]) && html[p] != '>' && html[p] != '/')
                                p++;
                            attrVal = DecodeEntities(html.Substring(vStart, p - vStart));
                        }
                    }
                    if (attrName.Length > 0)
                        el.Attrs[attrName] = attrVal;
                }

                stack.Peek().Children.Add(el);
                stack.Peek().Nodes.Add(el);
                if (!selfClose && tag == "style")
                {
                    // Raw text: CSS icindeki '>' / '<' kombinatorleri HTML tag sanilmasin.
                    int close = html.IndexOf("</style", p, StringComparison.OrdinalIgnoreCase);
                    if (close < 0)
                    {
                        el.Text = html.Substring(p);
                        i = n;
                    }
                    else
                    {
                        el.Text = html.Substring(p, close - p);
                        int gt = html.IndexOf('>', close + 7);
                        i = gt >= 0 ? gt + 1 : n;
                    }
                    continue;
                }
                if (!selfClose && tag != "img" && tag != "br" && tag != "hr" && tag != "link" && tag != "meta" && tag != "input")
                    stack.Push(el);
                i = p;
            }
        }
        catch (Exception ex)
        {
            Log.Error("html", "Parse error: " + ex.Message);
        }
        return root;
    }

    static void SkipWs(string s, ref int p)
    {
        while (p < s.Length && char.IsWhiteSpace(s[p]))
            p++;
    }

    static void AppendText(HtmlElement el, string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return;
        string trimmed = raw.Trim();
        if (trimmed.Length == 0)
            return;
        // Satir ici bosluklari tek bosluga indirge (standart HTML whitespace collapse; bas/son bosluk korunur).
        bool leadWs = char.IsWhiteSpace(raw[0]);
        bool trailWs = char.IsWhiteSpace(raw[raw.Length - 1]);
        string decoded = DecodeEntities(trimmed);
        string nodeText = (leadWs ? " " : "") + decoded + (trailWs ? " " : "");
        el.Nodes.Add(new HtmlElement { Tag = "#text", Text = nodeText });
        el.Text = el.Text.Length == 0 ? decoded : el.Text + " " + decoded;
    }

    static int CountLine(string s, int offset)
    {
        int line = 1;
        for (int k = 0; k < offset && k < s.Length; k++)
            if (s[k] == '\n') line++;
        return line;
    }

    static string DecodeEntities(string s)
    {
        if (s.IndexOf('&') < 0)
            return s;
        return s.Replace("&amp;", "&").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"");
    }
}
