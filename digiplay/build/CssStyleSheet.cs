using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

using Digiplay;

namespace Digiplay.Build;

// Game-CSS stil sayfasi: kisitli, %100 LayoutBox + BoxStyle karsiligi olan performansli CSS alt kumesi.
// - :root { --token: value; } degiskenleri
// - .class, .class:active, .class:disabled, .class:hover, .class.selected, .class.<state>
// - transition: yalniz BoxLook (compositor) alanlari -> 0 relayout, 0 alloc.
// - Bilinmeyen ozellik veya bozuk deger cokmez: yapisal Log.Warn atar ve atlar.
public sealed class CssAnimationSpec
{
    public string Name;
    public float Duration = 0.25f;
    public Ease Ease = Ease.OutCubic;
    public bool Loop;
    public bool Alternate;
}

public sealed class CssStyleSheet
{
    readonly Dictionary<string, string> _vars = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, ClassDef> _classes = new(StringComparer.Ordinal);
    readonly Dictionary<string, BoxStyle> _mergedCache = new(StringComparer.Ordinal);
    readonly Dictionary<string, KeyframeClip> _keyframes = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, KeyframeClip> Keyframes => _keyframes;

    sealed class ClassDef
    {
        public readonly List<(string Prop, string Val)> NormalDecls = new();
        public readonly Dictionary<string, List<(string Prop, string Val)>> StateDecls = new(StringComparer.Ordinal);
    }

    public static CssStyleSheet Parse(string css)
    {
        var sheet = new CssStyleSheet();
        if (string.IsNullOrWhiteSpace(css))
            return sheet;
        try
        {
            sheet.ParseCore(StripComments(css));
        }
        catch (Exception ex)
        {
            Log.Error("css", "Parse error: " + ex.Message);
        }
        return sheet;
    }

    static string StripComments(string s)
    {
        if (s.IndexOf("/*", StringComparison.Ordinal) < 0)
            return s;
        var sb = new StringBuilder(s.Length);
        int i = 0, n = s.Length;
        while (i < n)
        {
            if (i + 1 < n && s[i] == '/' && s[i + 1] == '*')
            {
                int end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) break;
                i = end + 2;
            }
            else
            {
                sb.Append(s[i++]);
            }
        }
        return sb.ToString();
    }

    void ParseCore(string s)
    {
        int i = 0, n = s.Length;
        while (i < n)
        {
            int ob = s.IndexOf('{', i);
            if (ob < 0) break;
            string selRaw = s.Substring(i, ob - i).Trim();

            if (selRaw.StartsWith("@keyframes", StringComparison.OrdinalIgnoreCase))
            {
                int end = FindMatchingBrace(s, ob);
                if (end < 0) break;
                string kfName = selRaw.Substring(10).Trim();
                string kfBody = s.Substring(ob + 1, end - ob - 1);
                if (kfName.Length > 0)
                    ParseKeyframes(kfName, kfBody);
                i = end + 1;
                continue;
            }

            int cb = s.IndexOf('}', ob + 1);
            if (cb < 0) break;

            string body = s.Substring(ob + 1, cb - ob - 1);
            i = cb + 1;

            if (selRaw.Length == 0)
                continue;

            var decls = ParseDeclarations(body);
            var selectors = selRaw.Split(',');
            for (int si = 0; si < selectors.Length; si++)
            {
                string sel = selectors[si].Trim();
                if (sel.Length == 0) continue;

                if (sel == ":root")
                {
                    for (int di = 0; di < decls.Count; di++)
                        if (decls[di].Prop.StartsWith("--", StringComparison.Ordinal))
                            _vars[decls[di].Prop] = decls[di].Val;
                    continue;
                }

                if (!TryParseSelector(sel, out string cls, out string stateKey))
                {
                    Log.Warn("css", $"Unsupported selector '{sel}' (only .class, .class:state, .class.state)");
                    continue;
                }

                if (!_classes.TryGetValue(cls, out var def))
                    _classes[cls] = def = new ClassDef();

                List<(string Prop, string Val)> target;
                if (stateKey == null)
                {
                    target = def.NormalDecls;
                }
                else
                {
                    if (!def.StateDecls.TryGetValue(stateKey, out target))
                        def.StateDecls[stateKey] = target = new List<(string, string)>();
                }
                for (int di = 0; di < decls.Count; di++)
                    target.Add(decls[di]);
            }
        }
    }

    static int FindMatchingBrace(string s, int openIdx)
    {
        int depth = 0;
        for (int i = openIdx; i < s.Length; i++)
        {
            if (s[i] == '{') depth++;
            else if (s[i] == '}')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    void ParseKeyframes(string name, string body)
    {
        var stops = new List<KeyframeStop>();
        int i = 0, n = body.Length;
        while (i < n)
        {
            int ob = body.IndexOf('{', i);
            if (ob < 0) break;
            int cb = body.IndexOf('}', ob + 1);
            if (cb < 0) break;
            string header = body.Substring(i, ob - i).Trim().ToLowerInvariant();
            string declText = body.Substring(ob + 1, cb - ob - 1);
            i = cb + 1;

            float offset;
            if (header == "from") offset = 0f;
            else if (header == "to") offset = 1f;
            else if (header.EndsWith("%", StringComparison.Ordinal) && TryFloat(header.Substring(0, header.Length - 1), out float pct))
                offset = Math.Clamp(pct * 0.01f, 0f, 1f);
            else continue;

            var decls = ParseDeclarations(declText);
            KeyframeMask mask = KeyframeMask.None;
            float op = 1f, sx = 1f, sy = 1f, rot = 0f;
            for (int d = 0; d < decls.Count; d++)
            {
                string prop = decls[d].Prop;
                string val = ResolveVars(decls[d].Val);
                if (prop == "opacity" && TryFloat(val, out float o))
                {
                    op = Math.Clamp(o, 0f, 1f);
                    mask |= KeyframeMask.Opacity;
                }
                else if (prop == "transform" && TryTransform(val, out var sc, out float r))
                {
                    sx = sc.x; sy = sc.y; rot = r;
                    mask |= KeyframeMask.Scale | KeyframeMask.Rotation;
                }
            }
            if (mask != KeyframeMask.None)
                stops.Add(new KeyframeStop(offset, mask, op, sx, sy, rot));
        }
        stops.Sort((a, b) => a.Offset.CompareTo(b.Offset));
        if (stops.Count > 0)
            _keyframes[name] = new KeyframeClip(name, stops.ToArray());
    }

    // UiCompiler icin: classList'in birlesik BoxStyle'ini dondurur.
    public BoxStyle ResolveBoxStyle(string classList)
    {
        string key = classList?.Trim() ?? "";
        if (key.Length == 0) return null;
        if (_mergedCache.TryGetValue(key, out var cached)) return cached;
        var names = key.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var built = BuildBoxStyle(names);
        _mergedCache[key] = built;
        return built;
    }

    // UiCompiler icin: classList + inlineStyle'dan tum cozulmus (Prop, Val) ciftlerini dondurur.
    public List<(string Prop, string Val)> ResolveAllDecls(string classList, string inlineStyle = null)
    {
        var result = new List<(string, string)>();
        string key = classList?.Trim() ?? "";
        if (key.Length > 0)
        {
            var names = key.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < names.Length; i++)
                if (_classes.TryGetValue(names[i], out var def))
                    for (int d = 0; d < def.NormalDecls.Count; d++)
                        result.Add((def.NormalDecls[d].Prop, ResolveVars(def.NormalDecls[d].Val)));
        }
        if (!string.IsNullOrWhiteSpace(inlineStyle))
        {
            var inline = ParseDeclarations(inlineStyle);
            for (int d = 0; d < inline.Count; d++)
                result.Add((inline[d].Prop, ResolveVars(inline[d].Val)));
        }
        return result;
    }

    // UiCompiler icin: classList icindeki "animation: name 220ms out-back infinite alternate" tanimini cozer.
    public CssAnimationSpec ResolveAnimation(string classList, string inlineStyle = null)
    {
        var decls = ResolveAllDecls(classList, inlineStyle);
        CssAnimationSpec spec = null;
        for (int i = 0; i < decls.Count; i++)
        {
            if (decls[i].Prop != "animation") continue;
            var parts = SplitSpacesTopLevel(decls[i].Val);
            if (parts.Count == 0 || parts[0].Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                spec = null;
                continue;
            }
            spec = new CssAnimationSpec { Name = parts[0] };
            for (int p = 1; p < parts.Count; p++)
            {
                string tok = parts[p].ToLowerInvariant();
                if (tok == "infinite") spec.Loop = true;
                else if (tok == "alternate") spec.Alternate = true;
                else TryTransition(tok, ref spec.Duration, ref spec.Ease);
            }
        }
        return spec;
    }

    static bool TryParseSelector(string sel, out string className, out string stateKey)
    {
        className = null;
        stateKey = null;
        if (!sel.StartsWith(".", StringComparison.Ordinal) || sel.Contains(' '))
            return false;

        int colon = sel.IndexOf(':');
        int secondDot = sel.IndexOf('.', 1);
        if (colon > 1)
        {
            className = sel.Substring(1, colon - 1).Trim();
            string pseudo = sel.Substring(colon + 1).Trim().ToLowerInvariant();
            stateKey = pseudo switch
            {
                "active" => BoxStyle.PressedKey,
                "disabled" => BoxStyle.DisabledKey,
                "hover" => BoxStyle.HoverKey,
                _ => pseudo
            };
            return className.Length > 0 && stateKey.Length > 0;
        }
        if (secondDot > 1)
        {
            className = sel.Substring(1, secondDot - 1).Trim();
            stateKey = sel.Substring(secondDot + 1).Trim().ToLowerInvariant();
            return className.Length > 0 && stateKey.Length > 0;
        }
        className = sel.Substring(1).Trim();
        return className.Length > 0;
    }

    static List<(string Prop, string Val)> ParseDeclarations(string body)
    {
        var list = new List<(string, string)>();
        int i = 0, n = body.Length;
        while (i < n)
        {
            int semi = FindTopLevel(body, i, ';');
            string part = semi < 0 ? body.Substring(i) : body.Substring(i, semi - i);
            i = semi < 0 ? n : semi + 1;
            int col = part.IndexOf(':');
            if (col <= 0) continue;
            string prop = part.Substring(0, col).Trim().ToLowerInvariant();
            string val = part.Substring(col + 1).Trim();
            if (prop.Length > 0 && val.Length > 0)
                list.Add((prop, val));
        }
        return list;
    }

    static int FindTopLevel(string s, int start, char ch)
    {
        int depth = 0;
        for (int i = start; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '(') depth++;
            else if (c == ')' && depth > 0) depth--;
            else if (c == ch && depth == 0) return i;
        }
        return -1;
    }

    string ResolveVars(string val)
    {
        if (string.IsNullOrEmpty(val) || val.IndexOf("var(", StringComparison.OrdinalIgnoreCase) < 0)
            return val;
        string cur = val;
        for (int guard = 0; guard < 8; guard++)
        {
            int idx = cur.IndexOf("var(", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) break;
            int end = cur.IndexOf(')', idx + 4);
            if (end < 0) break;
            string inner = cur.Substring(idx + 4, end - idx - 4).Trim();
            string name = inner, fallback = "";
            int comma = inner.IndexOf(',');
            if (comma > 0)
            {
                name = inner.Substring(0, comma).Trim();
                fallback = inner.Substring(comma + 1).Trim();
            }
            string rep = _vars.TryGetValue(name, out var v) ? v : fallback;
            cur = cur.Substring(0, idx) + rep + cur.Substring(end + 1);
        }
        return cur;
    }

    // Bir LayoutBox'a space-ayrimli class listesi + opsiyonel inline style uygular.
    public void ApplyTo(LayoutBox box, string classList, string inlineStyle = null)
    {
        if (box == null)
            return;

        string cacheKey = classList?.Trim() ?? "";
        string[] names = cacheKey.Length > 0
            ? cacheKey.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            : Array.Empty<string>();

        // 1) Layout ozellikleri (aninda uygulanir, transition'a girmez)
        for (int i = 0; i < names.Length; i++)
        {
            if (_classes.TryGetValue(names[i], out var def))
                ApplyLayoutDecls(box, def.NormalDecls);
        }

        // 2) Gorunum + durum varyantlari + transition -> paylasilan BoxStyle (cache'li)
        if (names.Length > 0)
        {
            if (!_mergedCache.TryGetValue(cacheKey, out var style))
            {
                style = BuildBoxStyle(names);
                _mergedCache[cacheKey] = style;
            }
            if (style != null)
                box.Style = style;
        }

        // 3) Inline style override (layout + dogrudan gorunum)
        if (!string.IsNullOrWhiteSpace(inlineStyle))
        {
            var decls = ParseDeclarations(inlineStyle);
            ApplyLayoutDecls(box, decls);
            ApplyInlineLook(box, decls);
        }
    }

    BoxStyle BuildBoxStyle(string[] names)
    {
        var st = new BoxStyle
        {
            transition = 0f,
            transitionEase = Ease.OutCubic
        };
        st.normal.look.fill = new Gradient(Color.Transparent);
        st.normal.look.borderFill = new Gradient(Color.Transparent);
        st.normal.look.textFill = new Gradient(Color.White);
        st.normal.look.textOutline = new Gradient(Color.Transparent);
        st.normal.look.scale = BoxLook.UnitScale;
        st.normal.look.opacity = 1f;
        st.normal.overrides = BoxLookFields.Opacity;

        bool anyLook = false;
        var stateOrder = new List<string>();
        var stateMap = new Dictionary<string, BoxStyleState>(StringComparer.Ordinal);

        for (int i = 0; i < names.Length; i++)
        {
            if (!_classes.TryGetValue(names[i], out var def))
                continue;
            if (ApplyLookDecls(ref st.normal, def.NormalDecls, ref st.transition, ref st.transitionEase))
                anyLook = true;

            foreach (var kv in def.StateDecls)
            {
                if (!stateMap.TryGetValue(kv.Key, out var vs))
                {
                    vs = new BoxStyleState { key = kv.Key };
                    vs.look.scale = BoxLook.UnitScale;
                    vs.look.opacity = 1f;
                    stateOrder.Add(kv.Key);
                }
                float dummyT = st.transition;
                Ease dummyE = st.transitionEase;
                ApplyLookDecls(ref vs, kv.Value, ref dummyT, ref dummyE);
                stateMap[kv.Key] = vs;
                anyLook = true;
            }
        }

        if (!anyLook)
            return null;

        for (int i = 0; i < stateOrder.Count; i++)
            st.variants.Add(stateMap[stateOrder[i]]);
        return st;
    }

    void ApplyLayoutDecls(LayoutBox box, List<(string Prop, string Val)> decls)
    {
        bool hasAbs = false;
        bool hasExplicitTextAlign = false;
        bool hasAlignItems = false;
        bool hasJustify = false;
        bool isFlex = false;
        float? left = null, top = null, right = null, bottom = null;
        bool widthFull = false, heightFull = false;

        for (int i = 0; i < decls.Count; i++)
        {
            string prop = decls[i].Prop;
            string val = ResolveVars(decls[i].Val);
            switch (prop)
            {
                case "display":
                    if (val == "none") box.Visible = false;
                    else if (val == "flex") { isFlex = true; box.Layout = LayoutMode.Horizontal; }
                    else if (val == "block") { isFlex = false; box.Layout = LayoutMode.Vertical; }
                    break;
                case "flex-direction":
                    isFlex = true;
                    switch (val)
                    {
                        case "row": box.Layout = LayoutMode.Horizontal; box.Reverse = false; break;
                        case "row-reverse": box.Layout = LayoutMode.Horizontal; box.Reverse = true; break;
                        case "column": box.Layout = LayoutMode.Vertical; box.Reverse = false; break;
                        case "column-reverse": box.Layout = LayoutMode.Vertical; box.Reverse = true; break;
                    }
                    break;
                case "flex-wrap":
                    if (val == "wrap")
                    {
                        if (box.Layout == LayoutMode.Vertical) box.OverflowY = OverflowMode.Wrap;
                        else box.OverflowX = OverflowMode.Wrap;
                    }
                    break;
                case "flex-grow":
                case "flex":
                    if (TryPx(val, out float g)) box.Grow = g;
                    break;
                case "flex-shrink":
                    if (TryPx(val, out float sh)) box.Shrink = sh;
                    break;
                case "gap":
                    if (TryPx(val, out float gap)) box.Spacing = gap;
                    break;
                case "align-items":
                    hasAlignItems = true;
                    box.AlignChildren = ParseAlign(val);
                    break;
                case "align-self":
                    box.AlignSelf = ParseAlignSelf(val);
                    break;
                case "justify-content":
                    hasJustify = true;
                    box.JustifyChildren = ParseJustify(val);
                    break;
                case "width":
                    if (val == "100%") { widthFull = true; box.AlignSelf = LayoutAlignSelf.Stretch; }
                    else if (TryPx(val, out float w)) box.Width = w;
                    break;
                case "height":
                    if (val == "100%") { heightFull = true; if (box.Grow <= 0f) box.Grow = 1f; }
                    else if (TryPx(val, out float h)) box.Height = h;
                    break;
                case "min-width":
                    if (TryPx(val, out float minW)) box.MinWidth = minW;
                    break;
                case "max-width":
                    if (TryPx(val, out float maxW)) box.MaxWidth = maxW;
                    break;
                case "min-height":
                    if (TryPx(val, out float minH)) box.MinHeight = minH;
                    break;
                case "max-height":
                    if (TryPx(val, out float maxH)) box.MaxHeight = maxH;
                    break;
                case "padding":
                    if (TryBox4(val, out var pad)) box.Padding = pad;
                    break;
                case "padding-left": if (TryPx(val, out float pl)) box.PadLeft = pl; break;
                case "padding-top": if (TryPx(val, out float pt)) box.PadTop = pt; break;
                case "padding-right": if (TryPx(val, out float pr)) box.PadRight = pr; break;
                case "padding-bottom": if (TryPx(val, out float pb)) box.PadBottom = pb; break;
                case "margin":
                    if (TryBox4(val, out var mar)) box.Margin = mar;
                    break;
                case "margin-left": if (TryPx(val, out float ml)) { var m = box.Margin; m.x = ml; box.Margin = m; } break;
                case "margin-top": if (TryPx(val, out float mt)) { var m = box.Margin; m.y = mt; box.Margin = m; } break;
                case "margin-right": if (TryPx(val, out float mr)) { var m = box.Margin; m.z = mr; box.Margin = m; } break;
                case "margin-bottom": if (TryPx(val, out float mb)) { var m = box.Margin; m.w = mb; box.Margin = m; } break;
                case "overflow":
                    var ov = ParseOverflow(val);
                    box.OverflowX = ov;
                    box.OverflowY = ov;
                    break;
                case "overflow-x": box.OverflowX = ParseOverflow(val); break;
                case "overflow-y": box.OverflowY = ParseOverflow(val); break;
                case "position":
                    if (val == "absolute") { hasAbs = true; box.IgnoreLayout = true; }
                    break;
                case "left": if (TryPx(val, out float lv)) left = lv; break;
                case "top": if (TryPx(val, out float tv)) top = tv; break;
                case "right": if (TryPx(val, out float rv)) right = rv; break;
                case "bottom": if (TryPx(val, out float bv)) bottom = bv; break;
                case "font-family":
                    box.FontName = val.Trim('"', '\'');
                    break;
                case "font-size":
                    if (TryPx(val, out float fs)) box.TextSize = fs;
                    break;
                case "font-weight":
                    if (val == "bold" || val == "700" || val == "800") box.TextWeight = RichText.BoldWeight;
                    else if (val == "normal" || val == "400") box.TextWeight = 0f;
                    else if (TryPx(val, out float fw)) box.TextWeight = fw;
                    break;
                case "font-style":
                    box.TextSkew = val.Equals("italic", StringComparison.OrdinalIgnoreCase)
                        || val.Equals("oblique", StringComparison.OrdinalIgnoreCase) ? 0.22f : 0f;
                    break;
                case "background-size":
                    box.SpriteFit = val.ToLowerInvariant() switch
                    {
                        "cover" => SpriteFit.Cover,
                        "contain" => SpriteFit.Contain,
                        _ => SpriteFit.Stretch
                    };
                    break;
                case "text-align":
                    hasExplicitTextAlign = true;
                    box.TextAlign = val switch
                    {
                        "center" => TextAlign.Center,
                        "right" => TextAlign.Right,
                        _ => TextAlign.Left
                    };
                    break;
                case "text-overflow":
                    box.TextEllipsis = val == "ellipsis";
                    break;
                case "white-space":
                    box.TextWrap = val != "nowrap";
                    break;
                case "z-index":
                    if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int zi))
                        box.SortingOrder = zi;
                    break;
            }
        }

        // Standart HTML/CSS Flexbox: align-items ve justify-content kutu ici metni de hizalar.
        if (isFlex)
        {
            if (box.Layout == LayoutMode.Horizontal)
            {
                if (hasAlignItems) box.TextAlignV = box.AlignChildren;
                if (hasJustify && !hasExplicitTextAlign) box.TextAlign = JustifyToTextAlign(box.JustifyChildren);
            }
            else if (box.Layout == LayoutMode.Vertical)
            {
                if (hasJustify) box.TextAlignV = JustifyToLayoutAlign(box.JustifyChildren);
                if (hasAlignItems && !hasExplicitTextAlign) box.TextAlign = AlignToTextAlign(box.AlignChildren);
            }
        }

        if (hasAbs)
        {
            if ((left.HasValue && right.HasValue) || widthFull)
            {
                box.AnchorMin = new Vec2(0f, box.AnchorMin.y);
                box.AnchorMax = new Vec2(1f, box.AnchorMax.y);
                var m = box.Margin;
                m.x = left ?? 0f;
                m.z = right ?? 0f;
                box.Margin = m;
            }
            else if (left.HasValue)
            {
                box.Pivot = new Vec2(0f, box.Pivot.y);
                box.AnchorMin = new Vec2(0f, box.AnchorMin.y);
                box.AnchorMax = new Vec2(0f, box.AnchorMax.y);
                box.AnchoredPos = new Vec2(left.Value, box.AnchoredPos.y);
            }
            else if (right.HasValue)
            {
                box.Pivot = new Vec2(1f, box.Pivot.y);
                box.AnchorMin = new Vec2(1f, box.AnchorMin.y);
                box.AnchorMax = new Vec2(1f, box.AnchorMax.y);
                box.AnchoredPos = new Vec2(-right.Value, box.AnchoredPos.y);
            }
            if ((top.HasValue && bottom.HasValue) || heightFull)
            {
                box.AnchorMin = new Vec2(box.AnchorMin.x, 0f);
                box.AnchorMax = new Vec2(box.AnchorMax.x, 1f);
                var m = box.Margin;
                m.y = top ?? 0f;
                m.w = bottom ?? 0f;
                box.Margin = m;
            }
            else if (top.HasValue)
            {
                box.Pivot = new Vec2(box.Pivot.x, 0f);
                box.AnchorMin = new Vec2(box.AnchorMin.x, 0f);
                box.AnchorMax = new Vec2(box.AnchorMax.x, 0f);
                box.AnchoredPos = new Vec2(box.AnchoredPos.x, top.Value);
            }
            else if (bottom.HasValue)
            {
                box.Pivot = new Vec2(box.Pivot.x, 1f);
                box.AnchorMin = new Vec2(box.AnchorMin.x, 1f);
                box.AnchorMax = new Vec2(box.AnchorMax.x, 1f);
                box.AnchoredPos = new Vec2(box.AnchoredPos.x, -bottom.Value);
            }
        }
    }

    bool ApplyLookDecls(ref BoxStyleState st, List<(string Prop, string Val)> decls, ref float transition, ref Ease ease)
    {
        bool touched = false;
        for (int i = 0; i < decls.Count; i++)
        {
            string prop = decls[i].Prop;
            string val = ResolveVars(decls[i].Val);
            switch (prop)
            {
                case "background":
                case "background-color":
                    if (TryGradient(val, out var bg))
                    {
                        st.look.fill = bg;
                        st.overrides |= BoxLookFields.Fill;
                        touched = true;
                    }
                    break;
                case "border":
                    if (TryBorderShorthand(val, out float bw, out var bc))
                    {
                        st.look.border = new Vec4(bw, bw, bw, bw);
                        st.look.borderFill = new Gradient(bc);
                        st.overrides |= BoxLookFields.Border | BoxLookFields.BorderFill;
                        touched = true;
                    }
                    break;
                case "border-width":
                    if (TryBox4(val, out var b4))
                    {
                        st.look.border = b4;
                        st.overrides |= BoxLookFields.Border;
                        touched = true;
                    }
                    break;
                case "border-color":
                    if (TryGradient(val, out var bfg))
                    {
                        st.look.borderFill = bfg;
                        st.overrides |= BoxLookFields.BorderFill;
                        touched = true;
                    }
                    break;
                case "border-radius":
                    if (TryRadius4(val, out var r4))
                    {
                        st.look.radius = r4;
                        st.overrides |= BoxLookFields.Radius;
                        touched = true;
                    }
                    break;
                case "box-shadow":
                    if (TryShadow(val, out bool inset, out float sx, out float sy, out float blur, out float spread, out var sc))
                    {
                        if (inset)
                        {
                            st.look.innerShadowColor = sc;
                            st.look.innerShadowBlur = blur;
                            st.overrides |= BoxLookFields.InnerShadow;
                        }
                        else
                        {
                            st.look.shadowOffset = new Vec2(sx, sy);
                            st.look.shadowBlur = blur;
                            st.look.shadowGrow = spread;
                            st.look.shadowColor = sc;
                            st.overrides |= BoxLookFields.Shadow;
                        }
                        touched = true;
                    }
                    break;
                case "color":
                    if (TryGradient(val, out var tc))
                    {
                        st.look.textFill = tc;
                        st.overrides |= BoxLookFields.TextFill;
                        touched = true;
                    }
                    break;
                case "text-shadow":
                    if (TryShadow(val, out _, out float tsx, out float tsy, out float tsb, out _, out var tsc))
                    {
                        st.look.textShadowOffset = new Vec2(tsx, tsy);
                        st.look.textShadowBlur = tsb;
                        st.look.textShadowColor = tsc;
                        st.overrides |= BoxLookFields.TextShadow;
                        touched = true;
                    }
                    break;
                case "opacity":
                    if (TryFloat(val, out float op))
                    {
                        st.look.opacity = Math.Clamp(op, 0f, 1f);
                        st.overrides |= BoxLookFields.Opacity;
                        touched = true;
                    }
                    break;
                case "transform":
                    if (TryTransform(val, out var sc2, out float rot))
                    {
                        st.look.scale = sc2;
                        st.look.rotation = rot;
                        st.overrides |= BoxLookFields.Transform;
                        touched = true;
                    }
                    break;
                case "transition":
                    TryTransition(val, ref transition, ref ease);
                    break;
                default:
                    if (!IsKnownLayoutProp(prop))
                        Log.Warn("css", $"Unsupported property '{prop}: {val}'");
                    break;
            }
        }
        return touched;
    }

    void ApplyInlineLook(LayoutBox box, List<(string Prop, string Val)> decls)
    {
        for (int i = 0; i < decls.Count; i++)
        {
            string prop = decls[i].Prop;
            string val = ResolveVars(decls[i].Val);
            switch (prop)
            {
                case "background":
                case "background-color":
                    if (TryGradient(val, out var bg)) box.Fill = bg;
                    break;
                case "border-radius":
                    if (TryRadius4(val, out var r4)) box.Radius = r4;
                    break;
                case "color":
                    if (TryGradient(val, out var tc)) box.TextFill = tc;
                    break;
                case "opacity":
                    if (TryFloat(val, out float op)) box.Alpha = Math.Clamp(op, 0f, 1f);
                    break;
            }
        }
    }

    static bool IsKnownLayoutProp(string p) => p is
        "display" or "flex-direction" or "flex-wrap" or "flex-grow" or "flex" or "flex-shrink" or
        "gap" or "align-items" or "align-self" or "justify-content" or
        "width" or "height" or "min-width" or "max-width" or "min-height" or "max-height" or
        "padding" or "padding-left" or "padding-top" or "padding-right" or "padding-bottom" or
        "margin" or "margin-left" or "margin-top" or "margin-right" or "margin-bottom" or
        "overflow" or "overflow-x" or "overflow-y" or
        "position" or "left" or "top" or "right" or "bottom" or
        "font-family" or "font-size" or "font-weight" or "font-style" or "text-align" or "text-overflow" or
        "white-space" or "z-index" or "animation" or "background-image" or "background-size";

    // --- Deger cozumleyiciler ---

    static bool TryFloat(string s, out float v)
        => float.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v);

    static bool TryPx(string s, out float v)
    {
        s = s.Trim();
        if (s.EndsWith("px", StringComparison.OrdinalIgnoreCase))
            s = s.Substring(0, s.Length - 2);
        return TryFloat(s, out v);
    }

    // CSS box shorthand: 1 -> all, 2 -> (V, H), 4 -> (T, R, B, L) => LayoutBox (L, T, R, B).
    static bool TryBox4(string s, out Vec4 v)
    {
        v = default;
        var p = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (p.Length == 1 && TryPx(p[0], out float a)) { v = new Vec4(a, a, a, a); return true; }
        if (p.Length == 2 && TryPx(p[0], out float tb) && TryPx(p[1], out float lr)) { v = new Vec4(lr, tb, lr, tb); return true; }
        if (p.Length == 4 && TryPx(p[0], out float t) && TryPx(p[1], out float r) && TryPx(p[2], out float b) && TryPx(p[3], out float l))
        { v = new Vec4(l, t, r, b); return true; }
        return false;
    }

    // CSS border-radius: 1 -> all, 4 -> (TL, TR, BR, BL) (LayoutBox ile ayni sira).
    static bool TryRadius4(string s, out Vec4 v)
    {
        v = default;
        var p = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (p.Length == 1 && TryPx(p[0], out float a)) { v = new Vec4(a, a, a, a); return true; }
        if (p.Length == 4 && TryPx(p[0], out float tl) && TryPx(p[1], out float tr) && TryPx(p[2], out float br) && TryPx(p[3], out float bl))
        { v = new Vec4(tl, tr, br, bl); return true; }
        return false;
    }

    public static bool TryColor(string s, out Color c)
    {
        c = default;
        s = s.Trim();
        if (s.Equals("transparent", StringComparison.OrdinalIgnoreCase)) { c = Color.Transparent; return true; }
        if (s.Equals("white", StringComparison.OrdinalIgnoreCase)) { c = Color.White; return true; }
        if (s.Equals("black", StringComparison.OrdinalIgnoreCase)) { c = Color.Black; return true; }
        if (s.StartsWith("#", StringComparison.Ordinal))
        {
            string h = s.Substring(1);
            if (h.Length == 3)
            {
                if (HexByte(h[0], h[0], out byte r) && HexByte(h[1], h[1], out byte g) && HexByte(h[2], h[2], out byte b))
                { c = new Color(r, g, b, 255); return true; }
            }
            else if (h.Length == 6)
            {
                if (HexByte(h[0], h[1], out byte r) && HexByte(h[2], h[3], out byte g) && HexByte(h[4], h[5], out byte b))
                { c = new Color(r, g, b, 255); return true; }
            }
            else if (h.Length == 8)
            {
                if (HexByte(h[0], h[1], out byte r) && HexByte(h[2], h[3], out byte g) && HexByte(h[4], h[5], out byte b) && HexByte(h[6], h[7], out byte a))
                { c = new Color(r, g, b, a); return true; }
            }
            return false;
        }
        if (s.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase) && s.EndsWith(")", StringComparison.Ordinal))
        {
            var p = s.Substring(5, s.Length - 6).Split(',');
            if (p.Length == 4 && TryFloat(p[0], out float r) && TryFloat(p[1], out float g) && TryFloat(p[2], out float b) && TryFloat(p[3], out float a))
            {
                byte ab = a <= 1f ? (byte)Math.Clamp((int)(a * 255f + 0.5f), 0, 255) : (byte)Math.Clamp((int)a, 0, 255);
                c = new Color((byte)Math.Clamp((int)r, 0, 255), (byte)Math.Clamp((int)g, 0, 255), (byte)Math.Clamp((int)b, 0, 255), ab);
                return true;
            }
        }
        if (s.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase) && s.EndsWith(")", StringComparison.Ordinal))
        {
            var p = s.Substring(4, s.Length - 5).Split(',');
            if (p.Length == 3 && TryFloat(p[0], out float r) && TryFloat(p[1], out float g) && TryFloat(p[2], out float b))
            {
                c = new Color((byte)Math.Clamp((int)r, 0, 255), (byte)Math.Clamp((int)g, 0, 255), (byte)Math.Clamp((int)b, 0, 255), 255);
                return true;
            }
        }
        return false;
    }

    static bool HexByte(char hi, char lo, out byte val)
    {
        int a = HexVal(hi), b = HexVal(lo);
        if (a < 0 || b < 0) { val = 0; return false; }
        val = (byte)((a << 4) | b);
        return true;
    }

    static int HexVal(char c)
        => c >= '0' && c <= '9' ? c - '0'
         : c >= 'a' && c <= 'f' ? c - 'a' + 10
         : c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;

    static bool TryGradient(string s, out Gradient g)
    {
        g = default;
        s = s.Trim();
        if (s.StartsWith("linear-gradient(", StringComparison.OrdinalIgnoreCase) && s.EndsWith(")", StringComparison.Ordinal))
        {
            string inner = s.Substring(16, s.Length - 17);
            var parts = SplitTopLevel(inner, ',');
            if (parts.Count < 2)
                return false;
            var dir = GradientDirection.Vertical;
            int idx = 0;
            string first = parts[0].Trim().ToLowerInvariant();
            if (first.StartsWith("to ", StringComparison.Ordinal) || first.EndsWith("deg", StringComparison.Ordinal))
            {
                if (first.Contains("right") || first == "90deg") dir = GradientDirection.Horizontal;
                else if (first.Contains("bottom right") || first == "135deg") dir = GradientDirection.Diagonal;
                else if (first.Contains("bottom left") || first == "225deg") dir = GradientDirection.DiagonalReverse;
                idx = 1;
            }
            if (parts.Count - idx < 2)
                return false;
            if (!TryColor(parts[idx], out var c0) || !TryColor(parts[idx + 1], out var c1))
                return false;
            g = new Gradient { type = GradientType.Linear, direction = dir, color = c0, color2 = c1, stops = 2 };
            return true;
        }
        if (s.StartsWith("radial-gradient(", StringComparison.OrdinalIgnoreCase) && s.EndsWith(")", StringComparison.Ordinal))
        {
            string inner = s.Substring(16, s.Length - 17);
            var parts = SplitTopLevel(inner, ',');
            if (parts.Count < 2) return false;
            int idx = 0;
            if (!TryColor(parts[0], out _)) idx = 1; // "circle", "ellipse at center" vb. atla
            if (parts.Count - idx < 2) return false;
            if (!TryColor(parts[idx], out var c0) || !TryColor(parts[parts.Count - 1], out var c1))
                return false;
            g = new Gradient { type = GradientType.Radial, color = c0, color2 = c1, stops = 2 };
            return true;
        }
        if (TryColor(s, out var col))
        {
            g = new Gradient(col);
            return true;
        }
        return false;
    }

    static List<string> SplitTopLevel(string s, char sep)
    {
        var res = new List<string>();
        int start = 0, depth = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '(') depth++;
            else if (c == ')' && depth > 0) depth--;
            else if (c == sep && depth == 0)
            {
                res.Add(s.Substring(start, i - start).Trim());
                start = i + 1;
            }
        }
        res.Add(s.Substring(start).Trim());
        return res;
    }

    static bool TryBorderShorthand(string s, out float width, out Color color)
    {
        width = 0f;
        color = Color.Transparent;
        if (s == "none" || s == "0")
            return true;
        var tokens = SplitSpacesTopLevel(s);
        bool gotW = false, gotC = false;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (!gotW && TryPx(tokens[i], out float w)) { width = w; gotW = true; }
            else if (!gotC && TryColor(tokens[i], out var c)) { color = c; gotC = true; }
        }
        return gotW || gotC;
    }

    static bool TryShadow(string s, out bool inset, out float x, out float y, out float blur, out float spread, out Color color)
    {
        inset = false; x = y = blur = spread = 0f; color = Color.Transparent;
        if (s == "none")
            return true;
        var tokens = SplitSpacesTopLevel(s);
        int nums = 0;
        bool gotColor = false;
        for (int i = 0; i < tokens.Count; i++)
        {
            string t = tokens[i];
            if (t.Equals("inset", StringComparison.OrdinalIgnoreCase)) { inset = true; continue; }
            if (TryColor(t, out var c)) { color = c; gotColor = true; continue; }
            if (TryPx(t, out float v))
            {
                if (nums == 0) x = v;
                else if (nums == 1) y = v;
                else if (nums == 2) blur = v;
                else if (nums == 3) spread = v;
                nums++;
            }
        }
        return gotColor || nums > 0;
    }

    static bool TryTransform(string s, out Vec2 scale, out float rot)
    {
        scale = BoxLook.UnitScale;
        rot = 0f;
        if (s == "none")
            return true;
        bool ok = false;
        int i = 0;
        while (i < s.Length)
        {
            int op = s.IndexOf('(', i);
            if (op < 0) break;
            int cp = s.IndexOf(')', op + 1);
            if (cp < 0) break;
            string fn = s.Substring(i, op - i).Trim().ToLowerInvariant();
            string arg = s.Substring(op + 1, cp - op - 1).Trim();
            i = cp + 1;

            if (fn == "scale")
            {
                var p = arg.Split(',');
                if (p.Length == 1 && TryFloat(p[0], out float sc)) { scale = new Vec2(sc, sc); ok = true; }
                else if (p.Length == 2 && TryFloat(p[0], out float sx) && TryFloat(p[1], out float sy)) { scale = new Vec2(sx, sy); ok = true; }
            }
            else if (fn == "rotate")
            {
                if (arg.EndsWith("deg", StringComparison.OrdinalIgnoreCase))
                    arg = arg.Substring(0, arg.Length - 3);
                if (TryFloat(arg, out float deg)) { rot = deg; ok = true; }
            }
        }
        return ok;
    }

    static void TryTransition(string s, ref float duration, ref Ease ease)
    {
        s = s.Trim().ToLowerInvariant();
        if (s == "none" || s == "0" || s == "0s" || s == "0ms")
        {
            duration = 0f;
            return;
        }
        // Coklu transition (orn. "transform 150ms ease-out, opacity 200ms"): ilk gecerli girisi al
        var entries = SplitTopLevel(s, ',');
        var tokens = SplitSpacesTopLevel(entries[0]);
        for (int i = 0; i < tokens.Count; i++)
        {
            string p = tokens[i].Trim();
            if (p.EndsWith("ms", StringComparison.Ordinal) && TryFloat(p.Substring(0, p.Length - 2), out float ms))
                duration = ms * 0.001f;
            else if (p.EndsWith("s", StringComparison.Ordinal) && TryFloat(p.Substring(0, p.Length - 1), out float sec))
                duration = sec;
            else if (TryEase(p, out var parsedEase))
                ease = parsedEase;
        }
    }

    static bool TryEase(string p, out Ease ease)
    {
        ease = Ease.OutCubic;
        switch (p)
        {
            case "linear": ease = Ease.Linear; return true;
            case "ease": ease = Ease.OutQuad; return true;
            case "ease-in": ease = Ease.InCubic; return true;
            case "ease-out": ease = Ease.OutCubic; return true;
            case "ease-in-out": ease = Ease.InOutCubic; return true;
        }
        if (p.StartsWith("cubic-bezier(", StringComparison.Ordinal) && p.EndsWith(")", StringComparison.Ordinal))
        {
            var args = p.Substring(13, p.Length - 14).Split(',');
            if (args.Length == 4
                && TryFloat(args[0], out _) && TryFloat(args[1], out float y1)
                && TryFloat(args[2], out _) && TryFloat(args[3], out float y2))
            {
                if (y1 > 1.0f || y2 > 1.0f) ease = Ease.OutBack;
                else if (y1 < 0.0f || y2 < 0.0f) ease = Ease.InBack;
                else ease = Ease.OutCubic;
                return true;
            }
        }
        return false;
    }

    // UiCompiler icin: background-image: url("...") yolunu dondurur.
    public string ResolveBackgroundImage(string classList, string inlineStyle = null)
    {
        var decls = ResolveAllDecls(classList, inlineStyle);
        string found = null;
        for (int i = 0; i < decls.Count; i++)
        {
            if (decls[i].Prop != "background-image") continue;
            string v = decls[i].Val.Trim();
            if (v.StartsWith("url(", StringComparison.OrdinalIgnoreCase) && v.EndsWith(")", StringComparison.Ordinal))
                found = v.Substring(4, v.Length - 5).Trim().Trim('"', '\'');
        }
        return found;
    }

    static List<string> SplitSpacesTopLevel(string s)
    {
        var list = new List<string>();
        int start = -1, depth = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '(') { if (start < 0) start = i; depth++; }
            else if (c == ')') { if (depth > 0) depth--; }
            else if (char.IsWhiteSpace(c) && depth == 0)
            {
                if (start >= 0) { list.Add(s.Substring(start, i - start)); start = -1; }
            }
            else if (start < 0) start = i;
        }
        if (start >= 0) list.Add(s.Substring(start));
        return list;
    }

    static TextAlign AlignToTextAlign(LayoutAlign a) => a switch
    {
        LayoutAlign.Center => TextAlign.Center,
        LayoutAlign.End => TextAlign.Right,
        _ => TextAlign.Left
    };

    static TextAlign JustifyToTextAlign(LayoutJustify j) => j switch
    {
        LayoutJustify.Center or LayoutJustify.SpaceAround or LayoutJustify.SpaceEvenly => TextAlign.Center,
        LayoutJustify.End => TextAlign.Right,
        _ => TextAlign.Left
    };

    static LayoutAlign JustifyToLayoutAlign(LayoutJustify j) => j switch
    {
        LayoutJustify.Center or LayoutJustify.SpaceAround or LayoutJustify.SpaceEvenly => LayoutAlign.Center,
        LayoutJustify.End => LayoutAlign.End,
        _ => LayoutAlign.Start
    };

    static LayoutAlign ParseAlign(string s) => s switch
    {
        "center" => LayoutAlign.Center,
        "flex-end" or "end" => LayoutAlign.End,
        _ => LayoutAlign.Start
    };

    static LayoutAlignSelf ParseAlignSelf(string s) => s switch
    {
        "flex-start" or "start" => LayoutAlignSelf.Start,
        "center" => LayoutAlignSelf.Center,
        "flex-end" or "end" => LayoutAlignSelf.End,
        "stretch" => LayoutAlignSelf.Stretch,
        _ => LayoutAlignSelf.Auto
    };

    static LayoutJustify ParseJustify(string s) => s switch
    {
        "center" => LayoutJustify.Center,
        "flex-end" or "end" => LayoutJustify.End,
        "space-between" => LayoutJustify.SpaceBetween,
        "space-around" => LayoutJustify.SpaceAround,
        "space-evenly" => LayoutJustify.SpaceEvenly,
        _ => LayoutJustify.Start
    };

    static OverflowMode ParseOverflow(string s) => s switch
    {
        "visible" => OverflowMode.Visible,
        "hidden" => OverflowMode.Hidden,
        "scroll" or "auto" => OverflowMode.Scroll,
        _ => OverflowMode.Grow
    };
}
