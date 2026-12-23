using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Digiplay.Build;

public sealed class UiCompileResult
{
    public string ClassName;
    public string GeneratedCode;
    public readonly List<string> Warnings = new();
    public readonly HashSet<string> ReferencedAssets = new(StringComparer.OrdinalIgnoreCase);
}

// HTML + Game-CSS -> duz, tipli, sifir-reflection C# (partial class <Ad> : UiView).
// Dev (Roslyn -> ALC), Release (aotcompiler) ve Remote Module (.dmod -> vmint) BIREBIR ayni uretilen kodu calistirir.
public static class UiCompiler
{
    sealed class EmitCtx
    {
        public string ClassName;
        public CssStyleSheet Sheet;
        public ProjectConfig Config;
        public Dictionary<string, AssetInfo> KnownAssets;
        public HashSet<string> KnownLocKeys;
        public string SourceDirRel;
        public string HtmlSourcePath;
        public string CssSourcePath;
        public string RawCss;
        public UiCompileResult Result;

        public readonly List<(string FieldType, string FieldName)> IdFields = new();
        public readonly List<(string VarName, BoxStyle Style)> Styles = new();
        public readonly Dictionary<string, string> StyleKeyToVar = new(StringComparer.Ordinal);
        public readonly List<(string VarName, KeyframeClip Clip)> Clips = new();
        public readonly Dictionary<string, string> ClipNameToVar = new(StringComparer.Ordinal);
        public readonly List<string> SyncFields = new();
        public readonly List<string> SyncLines = new();
        public readonly List<CssStyleSheet.MatchNode> Ancestors = new();
        public readonly StringBuilder BuildBody = new();
        public string SlotField;

        public int NodeSeq;
        public int SyncSeq;

        public string NextNodeVar() => "_n" + (NodeSeq++);
        public string NextSyncVar() => "_v" + (SyncSeq++);
    }

    public static UiCompileResult Compile(
        string className,
        string ns,
        string html,
        string css = null,
        string globalTokensCss = null,
        ProjectConfig config = null,
        Dictionary<string, AssetInfo> knownAssets = null,
        HashSet<string> knownLocKeys = null,
        string sourceDirRel = null,
        string htmlSourcePath = null,
        string cssSourcePath = null,
        bool hasCustomBase = false,
        string baseClass = "UiView",
        Func<string, string, (string ResolvedPath, string Content)> resolveFile = null,
        string templateBasePath = null)
    {
        var result = new UiCompileResult { ClassName = className };
        var doc = HtmlTemplate.Parse(html ?? "");

        // 1) Belge sirasina gore tum <link rel="stylesheet"> ve <style> bloklarini + @import'lari topla.
        var cssSb = new StringBuilder();
        var visitedCss = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string lastLinkedCssPath = null;
        string basePath = !string.IsNullOrEmpty(templateBasePath) ? templateBasePath : (htmlSourcePath ?? "");

        if (!string.IsNullOrEmpty(globalTokensCss))
        {
            cssSb.Append(CssStyleSheet.ExpandImports(globalTokensCss, basePath, resolveFile, visitedCss, result.Warnings));
            cssSb.Append('\n');
        }

        CollectStylesFromTree(doc, basePath, resolveFile, visitedCss, cssSb, result.Warnings, className, ref lastLinkedCssPath);

        if (!string.IsNullOrEmpty(css))
        {
            cssSb.Append(CssStyleSheet.ExpandImports(css, cssSourcePath ?? basePath, resolveFile, visitedCss, result.Warnings));
            cssSb.Append('\n');
        }

        string combinedCss = cssSb.ToString();
        var sheet = CssStyleSheet.Parse(combinedCss);
        string effectiveCssPath = !string.IsNullOrEmpty(cssSourcePath) ? cssSourcePath : lastLinkedCssPath;

        var ctx = new EmitCtx
        {
            ClassName = className,
            Sheet = sheet,
            Config = config,
            KnownAssets = knownAssets,
            KnownLocKeys = knownLocKeys,
            SourceDirRel = sourceDirRel,
            HtmlSourcePath = htmlSourcePath,
            CssSourcePath = effectiveCssPath,
            RawCss = combinedCss,
            Result = result
        };

        // 2) Render koku: tam HTML belgesinde <body> cocuklari, fragment'ta metadata haric kok elemanlar.
        var renderRoot = FindBodyContainer(doc) ?? doc;
        for (int i = 0; i < renderRoot.Children.Count; i++)
        {
            var ch = renderRoot.Children[i];
            if (IsMetadataTag(ch.Tag))
                continue;
            EmitElement(ctx, ch, "this");
        }

        result.GeneratedCode = AssembleClass(ctx, ns, hasCustomBase, baseClass);
        return result;
    }

    static bool IsMetadataTag(string tag)
        => tag is "head" or "link" or "style" or "meta" or "title" or "script";

    static HtmlElement FindBodyContainer(HtmlElement doc)
    {
        for (int i = 0; i < doc.Children.Count; i++)
        {
            var ch = doc.Children[i];
            if (ch.Tag == "body") return ch;
            if (ch.Tag == "html")
            {
                for (int j = 0; j < ch.Children.Count; j++)
                    if (ch.Children[j].Tag == "body")
                        return ch.Children[j];
            }
        }
        return null;
    }

    static void CollectStylesFromTree(
        HtmlElement node,
        string htmlBasePath,
        Func<string, string, (string ResolvedPath, string Content)> resolveFile,
        HashSet<string> visited,
        StringBuilder cssSb,
        List<string> warnings,
        string className,
        ref string lastLinkedCssPath)
    {
        for (int i = 0; i < node.Children.Count; i++)
        {
            var el = node.Children[i];
            if (el.Tag == "link")
            {
                el.Attrs.TryGetValue("href", out string href);
                el.Attrs.TryGetValue("rel", out string rel);
                bool isStylesheet = string.Equals(rel, "stylesheet", StringComparison.OrdinalIgnoreCase)
                    || (string.IsNullOrEmpty(rel) && !string.IsNullOrEmpty(href) && href.EndsWith(".css", StringComparison.OrdinalIgnoreCase));
                if (isStylesheet && !string.IsNullOrEmpty(href))
                {
                    if (resolveFile == null)
                    {
                        warnings.Add($"[{className}] Cannot resolve <link href=\"{href}\"> without file resolver.");
                    }
                    else
                    {
                        var (resolved, content) = resolveFile(htmlBasePath, href);
                        if (content == null)
                        {
                            warnings.Add($"[{className}] Stylesheet not found: '{href}'");
                        }
                        else
                        {
                            string key = resolved ?? href;
                            if (visited.Add(key))
                            {
                                lastLinkedCssPath = resolved ?? lastLinkedCssPath;
                                cssSb.Append(CssStyleSheet.ExpandImports(content, key, resolveFile, visited, warnings));
                                cssSb.Append('\n');
                            }
                        }
                    }
                }
            }
            else if (el.Tag == "style")
            {
                if (!string.IsNullOrWhiteSpace(el.Text))
                {
                    cssSb.Append(CssStyleSheet.ExpandImports(el.Text, htmlBasePath, resolveFile, visited, warnings));
                    cssSb.Append('\n');
                }
            }
            else if (el.Tag is "html" or "head" or "body")
            {
                CollectStylesFromTree(el, htmlBasePath, resolveFile, visited, cssSb, warnings, className, ref lastLinkedCssPath);
            }
        }
    }

    static void EmitElement(EmitCtx ctx, HtmlElement el, string parentVar)
    {
        if (el.Tag == "for")
        {
            ctx.Result.Warnings.Add($"<for> in {ctx.ClassName}: bind dynamic lists via UiListPool<TItem, TRow> in partial class.");
            return;
        }
        if (el.Tag == "slot")
        {
            // Kapsayici bilesen: <slot /> icindeki cocuklar bu parent kutuya yerlesir.
            if (ctx.SlotField == null && parentVar != "this")
            {
                ctx.SlotField = "_slotHost";
                ctx.SyncFields.Add("Box _slotHost;");
                ctx.BuildBody.AppendLine($"        _slotHost = {parentVar};");
            }
            return;
        }

        el.Attrs.TryGetValue("class", out string cls);
        el.Attrs.TryGetValue("style", out string inlineStyle);
        el.Attrs.TryGetValue("id", out string elId);
        ctx.Ancestors.Add(new CssStyleSheet.MatchNode(el.Tag, elId, cls));

        string csharpType = ResolveNodeType(ctx.Sheet, el, cls, inlineStyle, ctx.Ancestors, out bool isCustomComponent);
        string varName = ctx.NextNodeVar();
        ctx.BuildBody.AppendLine($"        var {varName} = new {csharpType}();");

        // id -> tipli protected alan
        if (el.Attrs.TryGetValue("id", out string id) && !string.IsNullOrEmpty(id))
        {
            string fieldName = ToPascalIdent(id);
            ctx.IdFields.Add((csharpType, fieldName));
            ctx.BuildBody.AppendLine($"        {varName}.Name = {Quote(id)};");
            ctx.BuildBody.AppendLine($"        {fieldName} = {varName};");
        }
        else
        {
            ctx.BuildBody.AppendLine($"        {varName}.Name = {Quote(el.Tag)};");
        }

        // Dev Inspector kaynak haritasi (AOT release build'de hic uretilmez)
        if (!string.IsNullOrEmpty(ctx.HtmlSourcePath))
        {
            ctx.BuildBody.AppendLine("#if !DE_AOT");
            ctx.BuildBody.AppendLine($"        {varName}.DebugSourceFile = {Quote(ctx.HtmlSourcePath)};");
            ctx.BuildBody.AppendLine($"        {varName}.DebugSourceLine = {el.Line};");
            if (!string.IsNullOrWhiteSpace(cls))
            {
                ctx.BuildBody.AppendLine($"        {varName}.DebugCssClass = {Quote(cls.Trim())};");
                if (!string.IsNullOrEmpty(ctx.CssSourcePath))
                {
                    int cssLine = FindCssClassLine(ctx.RawCss, cls);
                    if (cssLine > 0)
                    {
                        ctx.BuildBody.AppendLine($"        {varName}.DebugCssFile = {Quote(ctx.CssSourcePath)};");
                        ctx.BuildBody.AppendLine($"        {varName}.DebugCssLine = {cssLine};");
                    }
                }
            }
            ctx.BuildBody.AppendLine("#endif");
        }

        // Standart HTML varsayilanlari + CSS layout ozellikleri
        EmitLayoutProps(ctx, varName, el.Tag, isCustomComponent, cls, inlineStyle);

        // Paylasilan BoxStyle (normal + :active/:disabled/.selected + transition + inline style + tag/descendant)
        var bs = ctx.Sheet.ResolveBoxStyle(cls, inlineStyle, ctx.Ancestors);

        // background-image: url("...") — radius/border/arka plan/shine/light varsa FillImage (yuvarlak kirpma + katmanlar),
        // yoksa geriye uyumlu Sprite yolu.
        string bgImg = ctx.Sheet.ResolveBackgroundImage(cls, inlineStyle, ctx.Ancestors);
        bool bgAsFillImage = false;
        if (!string.IsNullOrEmpty(bgImg))
        {
            bgImg = DependencyGraph.ResolveAssetKey(bgImg, ctx.SourceDirRel);
            ctx.Result.ReferencedAssets.Add(bgImg);
            if (ctx.KnownAssets != null && !ctx.KnownAssets.ContainsKey(bgImg))
                ctx.Result.Warnings.Add($"[{ctx.ClassName}] Missing background-image asset '{bgImg}'");
            const BoxLookFields FillImageTriggers =
                BoxLookFields.Radius | BoxLookFields.Border | BoxLookFields.Fill |
                BoxLookFields.Shine | BoxLookFields.InnerShadow | BoxLookFields.Light | BoxLookFields.FillImage;
            bgAsFillImage = bs != null && (bs.normal.overrides & FillImageTriggers) != 0;
            if (!bgAsFillImage)
                ctx.BuildBody.AppendLine($"        {varName}.Sprite = LoadSprite({Quote(bgImg)});");
        }

        if (bs != null)
        {
            if (bgAsFillImage)
            {
                bs.normal.overrides |= BoxLookFields.FillImage;
                if (bs.normal.look.fillImageTint.a == 0) bs.normal.look.fillImageTint = Color.White;
            }
            string sVar = "_s" + ctx.Styles.Count;
            ctx.Styles.Add((sVar, bs));
            if (bgAsFillImage)
                ctx.BuildBody.AppendLine($"        {sVar}.normal.fillImage = LoadSprite({Quote(bgImg)});");
            ctx.BuildBody.AppendLine($"        {varName}.Style = {sVar};");
        }

        // @keyframes animation
        var anim = ctx.Sheet.ResolveAnimation(cls, inlineStyle, ctx.Ancestors);
        if (anim != null && ctx.Sheet.Keyframes.TryGetValue(anim.Name, out var clip))
        {
            if (!ctx.ClipNameToVar.TryGetValue(anim.Name, out string cVar))
            {
                cVar = "_kf" + ctx.Clips.Count;
                ctx.ClipNameToVar[anim.Name] = cVar;
                ctx.Clips.Add((cVar, clip));
            }
            ctx.BuildBody.AppendLine(
                $"        AttachAnim({varName}, {cVar}, {F(anim.Duration)}, Ease.{anim.Ease}, {B(anim.Loop)}, {B(anim.Alternate)}, {F(anim.Delay)}, AnimFillMode.{anim.FillMode});");
        }

        // CSS filter: shine(...) / pulse(...) / stripe(...) / grayscale(...) / vignette(...) / url("...fx") -> PixelEffect zinciri
        var flt = ctx.Sheet.ResolveFilter(cls, inlineStyle, ctx.Ancestors);
        if (flt != null && flt.EffectKeys.Count > 0)
        {
            ctx.BuildBody.AppendLine($"        {varName}.Effects = new List<PixelEffect>();");
            for (int fi = 0; fi < flt.EffectKeys.Count; fi++)
            {
                string fxKey = flt.EffectKeys[fi].StartsWith("shared/", StringComparison.OrdinalIgnoreCase)
                    ? flt.EffectKeys[fi]
                    : DependencyGraph.ResolveAssetKey(flt.EffectKeys[fi], ctx.SourceDirRel);
                ctx.Result.ReferencedAssets.Add(fxKey);
                ctx.BuildBody.AppendLine($"        if (LoadEffect({Quote(fxKey)}) is PixelEffect _fx_{varName}_{fi}) {varName}.Effects.Add(_fx_{varName}_{fi});");
            }
            if (flt.FxParams.x != 0f || flt.FxParams.y != 0f || flt.FxParams.z != 0f || flt.FxParams.w != 0f)
                ctx.BuildBody.AppendLine($"        {varName}.FxParams = {V4(flt.FxParams)};");
        }

        // CSS border-filter: bagimsiz border FX zinciri
        var bflt = ctx.Sheet.ResolveBorderFilter(cls, inlineStyle, ctx.Ancestors);
        if (bflt != null && bflt.EffectKeys.Count > 0)
        {
            for (int fi = 0; fi < bflt.EffectKeys.Count; fi++)
            {
                string fxKey = bflt.EffectKeys[fi].StartsWith("shared/", StringComparison.OrdinalIgnoreCase)
                    ? bflt.EffectKeys[fi]
                    : DependencyGraph.ResolveAssetKey(bflt.EffectKeys[fi], ctx.SourceDirRel);
                ctx.Result.ReferencedAssets.Add(fxKey);
                ctx.BuildBody.AppendLine($"        if (LoadEffect({Quote(fxKey)}) is PixelEffect _bfx_{varName}_{fi}) {varName}.BorderEffects.Add(_bfx_{varName}_{fi});");
            }
            if (bflt.FxParams.x != 0f || bflt.FxParams.y != 0f || bflt.FxParams.z != 0f || bflt.FxParams.w != 0f)
                ctx.BuildBody.AppendLine($"        {varName}.BorderFxParams = {V4(bflt.FxParams)};");
        }

        // <img src="..."> runtime sprite + asset dogrulama
        if (el.Attrs.TryGetValue("src", out string src) && !string.IsNullOrEmpty(src) && !IsExpr(src))
        {
            src = DependencyGraph.ResolveAssetKey(src, ctx.SourceDirRel);
            ctx.Result.ReferencedAssets.Add(src);
            if (ctx.KnownAssets != null && !ctx.KnownAssets.ContainsKey(src))
                ctx.Result.Warnings.Add($"[{ctx.ClassName}] Missing image asset '{src}'");
            ctx.BuildBody.AppendLine($"        {varName}.Sprite = LoadSprite({Quote(src)});");
        }

        // Standart HTML5 data-loc="key" -> Localize.Version kiyasiyla 0-alloc coklu dil sync
        bool hasDataLoc = el.Attrs.TryGetValue("data-loc", out string locKey) && !string.IsNullOrWhiteSpace(locKey);
        if (hasDataLoc)
        {
            locKey = locKey.Trim();
            if (ctx.KnownLocKeys != null && !ctx.KnownLocKeys.Contains(locKey))
                ctx.Result.Warnings.Add($"[{ctx.ClassName}] Missing localization key '{locKey}'");
            string targetField = EnsureSyncTargetField(ctx, csharpType, varName);
            string cacheField = ctx.NextSyncVar();
            ctx.SyncFields.Add($"int {cacheField}_lv = -1;");
            ctx.SyncLines.Add($"        if ({cacheField}_lv != Localize.Version) {{ {cacheField}_lv = Localize.Version; {targetField}.Text = Localize.Get({Quote(locKey)}); }}");
        }

        // Metin veya standart HTML inline rich-text (<b>, <i>, <u>, <br>, <a href>, <span class/style>)
        bool inlineRich = !isCustomComponent && IsInlineRichContainer(el);
        string effectiveText = inlineRich ? FlattenRichText(ctx, el).Trim() : el.Text;

        if (!hasDataLoc && !string.IsNullOrEmpty(effectiveText))
        {
            if (effectiveText.IndexOf('{') >= 0)
            {
                string targetField = EnsureSyncTargetField(ctx, csharpType, varName);
                string cacheField = ctx.NextSyncVar();
                var deps = ExtractTextDeps(effectiveText);
                string exprCode = BuildTextExpr(effectiveText);
                if (deps.Count > 0)
                {
                    ctx.SyncFields.Add($"bool {cacheField}_set; ulong {cacheField}_h;");
                    ctx.SyncLines.Add($"        ulong {cacheField}_nh = UiHash.Seed;");
                    for (int di = 0; di < deps.Count; di++)
                        ctx.SyncLines.Add($"        {cacheField}_nh = UiHash.Add({cacheField}_nh, {deps[di]});");
                    ctx.SyncLines.Add($"        if (!{cacheField}_set || {cacheField}_h != {cacheField}_nh) {{ {cacheField}_set = true; {cacheField}_h = {cacheField}_nh; {targetField}.Text = {exprCode}; }}");
                }
                else
                {
                    ctx.SyncFields.Add($"string {cacheField};");
                    ctx.SyncLines.Add($"        var {cacheField}_n = {exprCode};");
                    ctx.SyncLines.Add($"        if ({cacheField} != {cacheField}_n) {{ {cacheField} = {cacheField}_n; {targetField}.Text = {cacheField}_n; }}");
                }
            }
            else
            {
                ctx.BuildBody.AppendLine($"        {varName}.Text = {Quote(effectiveText)};");
            }
        }

        // Dinamik oznitelikler: standart HTML onclick/onmousedown/onmouseup, disabled, hidden + class:<state>
        // Herhangi bir element (<div>, <img>, <span>, <button>...) tiklanabilir olabilir.
        bool needsInteractive = el.Tag == "button";
        foreach (var kv in el.Attrs)
        {
            string k = kv.Key;
            string v = kv.Value;
            if (k.Equals("onclick", StringComparison.OrdinalIgnoreCase))
            {
                string mName = v.Trim();
                needsInteractive = true;
                ctx.BuildBody.AppendLine($"        {varName}.Clicked += _ => InvokeSafe({Quote(mName)}, {mName});");
            }
            else if (k.Equals("onmousedown", StringComparison.OrdinalIgnoreCase))
            {
                string mName = v.Trim();
                needsInteractive = true;
                ctx.BuildBody.AppendLine($"        {varName}.PointerDown += _ => InvokeSafe({Quote(mName)}, {mName});");
            }
            else if (k.Equals("onmouseup", StringComparison.OrdinalIgnoreCase))
            {
                string mName = v.Trim();
                needsInteractive = true;
                ctx.BuildBody.AppendLine($"        {varName}.PointerUp += _ => InvokeSafe({Quote(mName)}, {mName});");
            }
            else if (k.Equals("disabled", StringComparison.OrdinalIgnoreCase))
            {
                if (IsExpr(v))
                {
                    string targetField = EnsureSyncTargetField(ctx, csharpType, varName);
                    string cacheField = ctx.NextSyncVar();
                    ctx.SyncFields.Add($"bool {cacheField}_set, {cacheField};");
                    string boolExpr = UnwrapBoolExpr(v);
                    ctx.SyncLines.Add($"        bool {cacheField}_n = {boolExpr};");
                    ctx.SyncLines.Add($"        if (!{cacheField}_set || {cacheField} != {cacheField}_n) {{ {cacheField}_set = true; {cacheField} = {cacheField}_n; {targetField}.Disabled = {cacheField}_n; }}");
                }
                else
                {
                    bool d = !v.Equals("false", StringComparison.OrdinalIgnoreCase);
                    ctx.BuildBody.AppendLine($"        {varName}.Disabled = {B(d)};");
                }
            }
            else if (k.Equals("hidden", StringComparison.OrdinalIgnoreCase))
            {
                if (IsExpr(v))
                {
                    string targetField = EnsureSyncTargetField(ctx, csharpType, varName);
                    string cacheField = ctx.NextSyncVar();
                    ctx.SyncFields.Add($"bool {cacheField}_set, {cacheField};");
                    string boolExpr = UnwrapBoolExpr(v);
                    ctx.SyncLines.Add($"        bool {cacheField}_n = {boolExpr};");
                    ctx.SyncLines.Add($"        if (!{cacheField}_set || {cacheField} != {cacheField}_n) {{ {cacheField}_set = true; {cacheField} = {cacheField}_n; {targetField}.Visible = !{cacheField}_n; }}");
                }
                else
                {
                    bool hid = !v.Equals("false", StringComparison.OrdinalIgnoreCase);
                    ctx.BuildBody.AppendLine($"        {varName}.Visible = {B(!hid)};");
                }
            }
            else if (k.StartsWith("class:", StringComparison.OrdinalIgnoreCase))
            {
                string stateName = k.Substring(6).Trim().ToLowerInvariant();
                if (stateName.Length > 0 && IsExpr(v))
                {
                    string targetField = EnsureSyncTargetField(ctx, csharpType, varName);
                    string cacheField = ctx.NextSyncVar();
                    int hash = BoxStyle.Hash(stateName);
                    ctx.SyncFields.Add($"bool {cacheField}_set, {cacheField};");
                    string boolExpr = UnwrapBoolExpr(v);
                    ctx.SyncLines.Add($"        bool {cacheField}_n = {boolExpr};");
                    ctx.SyncLines.Add($"        if (!{cacheField}_set || {cacheField} != {cacheField}_n) {{ {cacheField}_set = true; {cacheField} = {cacheField}_n; if ({cacheField}_n) {targetField}.AddState({hash}); else {targetField}.RemoveState({hash}); }}");
                }
            }
            else if (isCustomComponent && !IsStandardAttr(k))
            {
                // Reusable component prop gecirimi: <TopBar Nick="Ali" Money="{MyMoney}" />
                string propName = ToPascalIdent(k);
                if (IsExpr(v))
                {
                    string expr = v.Substring(1, v.Length - 2).Trim();
                    string targetField = EnsureSyncTargetField(ctx, csharpType, varName);
                    string cacheField = ctx.NextSyncVar();
                    ctx.SyncFields.Add($"bool {cacheField}_set; ulong {cacheField}_h;");
                    ctx.SyncLines.Add($"        var {cacheField}_v = {expr};");
                    ctx.SyncLines.Add($"        ulong {cacheField}_nh = UiHash.Add(UiHash.Seed, {cacheField}_v);");
                    ctx.SyncLines.Add($"        if (!{cacheField}_set || {cacheField}_h != {cacheField}_nh) {{ {cacheField}_set = true; {cacheField}_h = {cacheField}_nh; {targetField}.{propName} = {cacheField}_v; }}");
                }
                else
                {
                    ctx.BuildBody.AppendLine($"        {varName}.{propName} = {FormatPropLiteral(v)};");
                }
            }
        }

        if (needsInteractive)
            ctx.BuildBody.AppendLine($"        {varName}.Interactive = true;");

        ctx.BuildBody.AppendLine($"        {parentVar}.AddChild({varName});");

        if (el.Children.Count > 0 && !inlineRich)
        {
            string childParent = varName;
            if (isCustomComponent)
            {
                ctx.BuildBody.AppendLine($"        {varName}.EnsureBuilt();");
                childParent = varName + ".SlotContainer";
            }
            for (int i = 0; i < el.Children.Count; i++)
                EmitElement(ctx, el.Children[i], childParent);
        }
        ctx.Ancestors.RemoveAt(ctx.Ancestors.Count - 1);
    }

    static string EnsureSyncTargetField(EmitCtx ctx, string csharpType, string varName)
    {
        string fName = "_ref" + varName;
        string decl = $"{csharpType} {fName};";
        if (!ctx.SyncFields.Contains(decl))
        {
            ctx.SyncFields.Add(decl);
            ctx.BuildBody.AppendLine($"        {fName} = {varName};");
        }
        return fName;
    }

    static string FV(FlexValue v) => v.Unit switch
    {
        FlexUnit.Point => $"FlexValue.Px({F(v.Value)})",
        FlexUnit.Percent => $"FlexValue.Percent({F(v.Value)})",
        FlexUnit.Auto => "FlexValue.Auto",
        _ => "FlexValue.Undefined",
    };

    static void EmitLayoutProps(EmitCtx ctx, string varName, string tag, bool isCustomComponent, string cls, string inlineStyle)
    {
        var probe = new Box();
        var def = new Box();

        // Standart HTML/CSS tarayici (UA) varsayilanlari
        if (!isCustomComponent)
        {
            probe.TextSize = 16f;
            probe.TextEllipsis = false;
            if (tag == "div")
                probe.FlexDir = FlexDirection.Column;
            else if (tag == "button")
            {
                probe.TextAlign = TextAlign.Center;
                probe.TextAlignV = LayoutAlign.Center;
            }
        }

        ctx.Sheet.ApplyTo(probe, cls, inlineStyle, ctx.Ancestors);

        if (probe.FlexDir != def.FlexDir) ctx.BuildBody.AppendLine($"        {varName}.FlexDir = FlexDirection.{probe.FlexDir};");
        if (probe.FlexWrap != def.FlexWrap) ctx.BuildBody.AppendLine($"        {varName}.FlexWrap = FlexWrap.{probe.FlexWrap};");
        if (probe.WidthVal != def.WidthVal) ctx.BuildBody.AppendLine($"        {varName}.WidthVal = {FV(probe.WidthVal)};");
        if (probe.HeightVal != def.HeightVal) ctx.BuildBody.AppendLine($"        {varName}.HeightVal = {FV(probe.HeightVal)};");
        if (probe.MinWidthVal != def.MinWidthVal) ctx.BuildBody.AppendLine($"        {varName}.MinWidthVal = {FV(probe.MinWidthVal)};");
        if (probe.MaxWidthVal != def.MaxWidthVal) ctx.BuildBody.AppendLine($"        {varName}.MaxWidthVal = {FV(probe.MaxWidthVal)};");
        if (probe.MinHeightVal != def.MinHeightVal) ctx.BuildBody.AppendLine($"        {varName}.MinHeightVal = {FV(probe.MinHeightVal)};");
        if (probe.MaxHeightVal != def.MaxHeightVal) ctx.BuildBody.AppendLine($"        {varName}.MaxHeightVal = {FV(probe.MaxHeightVal)};");
        if (probe.BasisVal != def.BasisVal) ctx.BuildBody.AppendLine($"        {varName}.BasisVal = {FV(probe.BasisVal)};");
        if (probe.Grow != def.Grow) ctx.BuildBody.AppendLine($"        {varName}.Grow = {F(probe.Grow)};");
        if (probe.Shrink != def.Shrink) ctx.BuildBody.AppendLine($"        {varName}.Shrink = {F(probe.Shrink)};");
        if (probe.RowGap != def.RowGap) ctx.BuildBody.AppendLine($"        {varName}.RowGap = {F(probe.RowGap)};");
        if (probe.ColumnGap != def.ColumnGap) ctx.BuildBody.AppendLine($"        {varName}.ColumnGap = {F(probe.ColumnGap)};");
        if (probe.AlignItems != def.AlignItems) ctx.BuildBody.AppendLine($"        {varName}.AlignItems = FlexAlign.{probe.AlignItems};");
        if (probe.AlignContent != def.AlignContent) ctx.BuildBody.AppendLine($"        {varName}.AlignContent = FlexAlign.{probe.AlignContent};");
        if (probe.AlignSelfVal != def.AlignSelfVal) ctx.BuildBody.AppendLine($"        {varName}.AlignSelfVal = FlexAlign.{probe.AlignSelfVal};");
        if (probe.JustifyContent != def.JustifyContent) ctx.BuildBody.AppendLine($"        {varName}.JustifyContent = FlexJustify.{probe.JustifyContent};");
        if (probe.PositionType != def.PositionType) ctx.BuildBody.AppendLine($"        {varName}.PositionType = FlexPosition.{probe.PositionType};");
        if (probe.BoxSizing != def.BoxSizing) ctx.BuildBody.AppendLine($"        {varName}.BoxSizing = FlexBoxSizing.{probe.BoxSizing};");
        if (probe.InsetLeft != def.InsetLeft) ctx.BuildBody.AppendLine($"        {varName}.InsetLeft = {FV(probe.InsetLeft)};");
        if (probe.InsetTop != def.InsetTop) ctx.BuildBody.AppendLine($"        {varName}.InsetTop = {FV(probe.InsetTop)};");
        if (probe.InsetRight != def.InsetRight) ctx.BuildBody.AppendLine($"        {varName}.InsetRight = {FV(probe.InsetRight)};");
        if (probe.InsetBottom != def.InsetBottom) ctx.BuildBody.AppendLine($"        {varName}.InsetBottom = {FV(probe.InsetBottom)};");
        if (!float.IsNaN(probe.AspectRatio)) ctx.BuildBody.AppendLine($"        {varName}.AspectRatio = {F(probe.AspectRatio)};");
        if (probe.Order != def.Order) ctx.BuildBody.AppendLine($"        {varName}.Order = {probe.Order};");
        if (probe.TranslateX != def.TranslateX) ctx.BuildBody.AppendLine($"        {varName}.TranslateX = {FV(probe.TranslateX)};");
        if (probe.TranslateY != def.TranslateY) ctx.BuildBody.AppendLine($"        {varName}.TranslateY = {FV(probe.TranslateY)};");
        if (probe.OverflowX != def.OverflowX) ctx.BuildBody.AppendLine($"        {varName}.OverflowX = OverflowMode.{probe.OverflowX};");
        if (probe.OverflowY != def.OverflowY) ctx.BuildBody.AppendLine($"        {varName}.OverflowY = OverflowMode.{probe.OverflowY};");
        if (probe.SortingOrder != def.SortingOrder) ctx.BuildBody.AppendLine($"        {varName}.SortingOrder = {probe.SortingOrder};");
        if (probe.BlocksRaycast != def.BlocksRaycast) ctx.BuildBody.AppendLine($"        {varName}.BlocksRaycast = {B(probe.BlocksRaycast)};");
        if (!probe.Visible) ctx.BuildBody.AppendLine($"        {varName}.Visible = false;");
        if (probe.PadLeftVal != def.PadLeftVal) ctx.BuildBody.AppendLine($"        {varName}.PadLeftVal = {FV(probe.PadLeftVal)};");
        if (probe.PadTopVal != def.PadTopVal) ctx.BuildBody.AppendLine($"        {varName}.PadTopVal = {FV(probe.PadTopVal)};");
        if (probe.PadRightVal != def.PadRightVal) ctx.BuildBody.AppendLine($"        {varName}.PadRightVal = {FV(probe.PadRightVal)};");
        if (probe.PadBottomVal != def.PadBottomVal) ctx.BuildBody.AppendLine($"        {varName}.PadBottomVal = {FV(probe.PadBottomVal)};");
        if (probe.MarginLeftVal != def.MarginLeftVal) ctx.BuildBody.AppendLine($"        {varName}.MarginLeftVal = {FV(probe.MarginLeftVal)};");
        if (probe.MarginTopVal != def.MarginTopVal) ctx.BuildBody.AppendLine($"        {varName}.MarginTopVal = {FV(probe.MarginTopVal)};");
        if (probe.MarginRightVal != def.MarginRightVal) ctx.BuildBody.AppendLine($"        {varName}.MarginRightVal = {FV(probe.MarginRightVal)};");
        if (probe.MarginBottomVal != def.MarginBottomVal) ctx.BuildBody.AppendLine($"        {varName}.MarginBottomVal = {FV(probe.MarginBottomVal)};");
        if (NotEq(probe.Pivot, def.Pivot)) ctx.BuildBody.AppendLine($"        {varName}.Pivot = {V2(probe.Pivot)};");
        if (NotEq(probe.AnchoredPos, def.AnchoredPos)) ctx.BuildBody.AppendLine($"        {varName}.AnchoredPos = {V2(probe.AnchoredPos)};");
        if (probe.TextSize != def.TextSize) ctx.BuildBody.AppendLine($"        {varName}.TextSize = {F(probe.TextSize)};");
        if (probe.TextWeight != def.TextWeight) ctx.BuildBody.AppendLine($"        {varName}.TextWeight = {F(probe.TextWeight)};");
        if (probe.TextSkew != def.TextSkew) ctx.BuildBody.AppendLine($"        {varName}.TextSkew = {F(probe.TextSkew)};");
        if (probe.SpriteFit != def.SpriteFit) ctx.BuildBody.AppendLine($"        {varName}.SpriteFit = SpriteFit.{probe.SpriteFit};");
        if (probe.SpriteFillCenter != def.SpriteFillCenter) ctx.BuildBody.AppendLine($"        {varName}.SpriteFillCenter = {B(probe.SpriteFillCenter)};");
        if (probe.SpriteFillMethod != def.SpriteFillMethod) ctx.BuildBody.AppendLine($"        {varName}.SpriteFillMethod = SpriteFillMethod.{probe.SpriteFillMethod};");
        if (probe.SpriteFillAmount != def.SpriteFillAmount) ctx.BuildBody.AppendLine($"        {varName}.SpriteFillAmount = {F(probe.SpriteFillAmount)};");
        if (probe.SpriteFillFromEnd != def.SpriteFillFromEnd) ctx.BuildBody.AppendLine($"        {varName}.SpriteFillFromEnd = {B(probe.SpriteFillFromEnd)};");
        if (probe.TextAlign != def.TextAlign) ctx.BuildBody.AppendLine($"        {varName}.TextAlign = TextAlign.{probe.TextAlign};");
        if (probe.TextAlignV != def.TextAlignV) ctx.BuildBody.AppendLine($"        {varName}.TextAlignV = LayoutAlign.{probe.TextAlignV};");
        if (probe.TextEllipsis != def.TextEllipsis) ctx.BuildBody.AppendLine($"        {varName}.TextEllipsis = {B(probe.TextEllipsis)};");
        if (probe.TextWrap != def.TextWrap) ctx.BuildBody.AppendLine($"        {varName}.TextWrap = {B(probe.TextWrap)};");
        if (!string.IsNullOrEmpty(probe.FontName))
        {
            ctx.BuildBody.AppendLine($"        {varName}.FontName = {Quote(probe.FontName)};");
            if (ctx.Config != null && ctx.Config.Fonts.Count > 0 && !ctx.Config.Fonts.ContainsKey(probe.FontName))
                ctx.Result.Warnings.Add($"[{ctx.ClassName}] Unknown font-family '{probe.FontName}'");
        }
    }

    static string AssembleClass(EmitCtx ctx, string ns, bool hasCustomBase = false, string baseClass = "UiView")
    {
        var sb = new StringBuilder(4096);
        sb.AppendLine("// <auto-generated by Digiplay.Build.UiCompiler — do not edit manually>");
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Collections.Generic;");
        sb.AppendLine("using Digiplay;");
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(ns))
        {
            sb.AppendLine($"namespace {ns};");
            sb.AppendLine();
        }
        sb.AppendLine(hasCustomBase || string.IsNullOrEmpty(baseClass)
            ? $"public partial class {ctx.ClassName}"
            : $"public partial class {ctx.ClassName} : {baseClass}");
        sb.AppendLine("{");

        // Paylasilan BoxStyle static alanlari
        for (int i = 0; i < ctx.Styles.Count; i++)
        {
            var (v, st) = ctx.Styles[i];
            sb.AppendLine($"    static readonly BoxStyle {v} = MakeStyle_{v}();");
        }
        // Paylasilan KeyframeClip static alanlari
        for (int i = 0; i < ctx.Clips.Count; i++)
        {
            var (v, clip) = ctx.Clips[i];
            sb.Append($"    static readonly KeyframeClip {v} = new({Quote(clip.Name)}");
            for (int s = 0; s < clip.Stops.Length; s++)
            {
                ref readonly var st = ref clip.Stops[s];
                sb.Append($", new KeyframeStop({F(st.Offset)}, (KeyframeMask){(int)st.Mask}, {F(st.Opacity)}, {F(st.ScaleX)}, {F(st.ScaleY)}, {F(st.Rotation)}, {F(st.TranslateX)}, {F(st.TranslateY)}, {F(st.TranslateXPct)}, {F(st.TranslateYPct)})");
            }
            sb.AppendLine(");");
        }
        if (ctx.Styles.Count > 0 || ctx.Clips.Count > 0)
            sb.AppendLine();

        // id alanlari
        for (int i = 0; i < ctx.IdFields.Count; i++)
            sb.AppendLine($"    protected {ctx.IdFields[i].FieldType} {ctx.IdFields[i].FieldName};");

        // Sync cache alanlari
        for (int i = 0; i < ctx.SyncFields.Count; i++)
            sb.AppendLine($"    {ctx.SyncFields[i]}");

        if (ctx.SlotField != null)
            sb.AppendLine($"    public override Box SlotContainer => {ctx.SlotField} ?? this;");

        sb.AppendLine();
        sb.AppendLine("    protected override void BuildUi()");
        sb.AppendLine("    {");
        sb.Append(ctx.BuildBody);
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    protected override void SyncUi()");
        sb.AppendLine("    {");
        for (int i = 0; i < ctx.SyncLines.Count; i++)
            sb.AppendLine(ctx.SyncLines[i]);
        sb.AppendLine("    }");

        // BoxStyle fabrika metotlari
        for (int i = 0; i < ctx.Styles.Count; i++)
        {
            var (v, st) = ctx.Styles[i];
            sb.AppendLine();
            sb.AppendLine($"    static BoxStyle MakeStyle_{v}()");
            sb.AppendLine("    {");
            sb.AppendLine($"        var s = new BoxStyle {{ transition = {F(st.transition)}, transitionEase = Ease.{st.transitionEase} }};");
            EmitStyleState(sb, "s.normal", in st.normal);
            for (int vi = 0; vi < st.variants.Count; vi++)
            {
                sb.AppendLine($"        var v{vi} = new BoxStyleState {{ key = {Quote(st.variants[vi].key)} }};");
                EmitStyleState(sb, $"v{vi}", st.variants[vi]);
                sb.AppendLine($"        s.variants.Add(v{vi});");
            }
            sb.AppendLine("        return s;");
            sb.AppendLine("    }");
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    static void EmitStyleState(StringBuilder sb, string target, in BoxStyleState st)
    {
        sb.AppendLine($"        {target}.overrides = (BoxLookFields){(int)st.overrides};");
        ref readonly var l = ref st.look;
        sb.AppendLine($"        {target}.look.fill = {G(in l.fill)};");
        sb.AppendLine($"        {target}.look.border = {V4(l.border)};");
        sb.AppendLine($"        {target}.look.borderFill = {G(in l.borderFill)};");
        sb.AppendLine($"        {target}.look.radius = {V4(l.radius)};");
        sb.AppendLine($"        {target}.look.shadowColor = {C(l.shadowColor)};");
        sb.AppendLine($"        {target}.look.shadowOffset = {V2(l.shadowOffset)};");
        sb.AppendLine($"        {target}.look.shadowBlur = {F(l.shadowBlur)};");
        sb.AppendLine($"        {target}.look.shadowGrow = {F(l.shadowGrow)};");
        if (l.shadowOuterOnly)
            sb.AppendLine($"        {target}.look.shadowOuterOnly = true;");
        sb.AppendLine($"        {target}.look.innerShadowColor = {C(l.innerShadowColor)};");
        sb.AppendLine($"        {target}.look.innerShadowBlur = {F(l.innerShadowBlur)};");
        if (l.innerShadowOffset.x != 0f || l.innerShadowOffset.y != 0f)
            sb.AppendLine($"        {target}.look.innerShadowOffset = {V2(l.innerShadowOffset)};");
        if (l.lightColor.a != 0)
        {
            sb.AppendLine($"        {target}.look.lightColor = {C(l.lightColor)};");
            sb.AppendLine($"        {target}.look.lightWidth = {F(l.lightWidth)};");
            sb.AppendLine($"        {target}.look.lightHeight = {F(l.lightHeight)};");
            sb.AppendLine($"        {target}.look.lightHeightUnit = LightHeightUnit.{l.lightHeightUnit};");
            sb.AppendLine($"        {target}.look.lightOffset = {V2(l.lightOffset)};");
        }
        if (l.shineColor.a != 0)
        {
            sb.AppendLine($"        {target}.look.shineColor = {C(l.shineColor)};");
            sb.AppendLine($"        {target}.look.shineEdge = ShineEdge.{l.shineEdge};");
            sb.AppendLine($"        {target}.look.shineHeight = {F(l.shineHeight)};");
            sb.AppendLine($"        {target}.look.shineEndAlpha = {F(l.shineEndAlpha)};");
        }
        if ((st.overrides & BoxLookFields.FillImage) != 0)
        {
            sb.AppendLine($"        {target}.fillImageMode = ImageFillMode.{st.fillImageMode};");
            sb.AppendLine($"        {target}.look.fillImageTint = {C(l.fillImageTint)};");
            sb.AppendLine($"        {target}.look.fillImageSize = {V2(l.fillImageSize)};");
            sb.AppendLine($"        {target}.look.fillImagePosition = {V2(l.fillImagePosition)};");
            sb.AppendLine($"        {target}.look.fillImageOffset = {V2(l.fillImageOffset)};");
        }
        if ((st.overrides & BoxLookFields.Shape) != 0)
        {
            sb.AppendLine($"        {target}.look.shear = {F(l.shear)};");
            sb.AppendLine($"        {target}.look.taper = {V2(l.taper)};");
            sb.AppendLine($"        {target}.look.tail = TailCorner.{l.tail};");
            sb.AppendLine($"        {target}.look.tailSize = {F(l.tailSize)};");
        }
        sb.AppendLine($"        {target}.look.textFill = {G(in l.textFill)};");
        sb.AppendLine($"        {target}.look.textShadowColor = {C(l.textShadowColor)};");
        sb.AppendLine($"        {target}.look.textShadowOffset = {V2(l.textShadowOffset)};");
        sb.AppendLine($"        {target}.look.textShadowBlur = {F(l.textShadowBlur)};");
        sb.AppendLine($"        {target}.look.scale = {V2(l.scale)};");
        sb.AppendLine($"        {target}.look.rotation = {F(l.rotation)};");
        sb.AppendLine($"        {target}.look.opacity = {F(l.opacity)};");
    }

    static string ResolveNodeType(CssStyleSheet sheet, HtmlElement el, string cls, string inlineStyle, IReadOnlyList<CssStyleSheet.MatchNode> chain, out bool isCustom)
    {
        isCustom = false;
        switch (el.Tag)
        {
            case "div":
                // Standart HTML: CSS'te overflow: scroll / auto varsa otomatik ScrollBox uretilir.
                {
                    var probe = new Box();
                    sheet.ApplyTo(probe, cls, inlineStyle, chain);
                    if (probe.OverflowX == OverflowMode.Scroll || probe.OverflowY == OverflowMode.Scroll)
                        return "ScrollBox";
                }
                return "Box";
            case "span":
            case "p":
            case "label": return "Label";
            case "img": return "Image";
            case "button": return "Box";
            default:
                isCustom = true;
                return string.IsNullOrEmpty(el.RawTag) ? ToPascalIdent(el.Tag) : el.RawTag;
        }
    }

    // Standart HTML inline bicimlendirme tag'leri (<b>, <strong>, <i>, <em>, <u>, <br>, <a href>, <span class/style>)
    // ayri Box dugumu yaratmadan tek bir LayoutBox RichText metnine derlenir (tek draw call, 0 ekstra node).
    static bool IsInlineRichTag(string tag) => tag is "b" or "strong" or "i" or "em" or "u" or "br" or "a" or "span";

    static bool IsInlineRichContainer(HtmlElement el)
    {
        if (el.Children.Count == 0)
            return false;
        // Sadece metin tasiyan tag'ler veya icinde en az bir #text + tamamen inline tag bulunan <div>
        bool isTextTag = el.Tag is "p" or "span" or "label" or "button";
        bool hasText = !string.IsNullOrEmpty(el.Text);
        if (!isTextTag && !hasText)
            return false;
        for (int i = 0; i < el.Children.Count; i++)
        {
            var c = el.Children[i];
            if (!IsInlineRichTag(c.Tag))
                return false;
            if (c.Attrs.ContainsKey("id") || c.Attrs.ContainsKey("onclick") || c.Attrs.ContainsKey("onmousedown"))
                return false; // id/event tasiyan span gercek node kalir
            if (!AllInlineSubtree(c))
                return false;
        }
        return true;
    }

    static bool AllInlineSubtree(HtmlElement el)
    {
        for (int i = 0; i < el.Children.Count; i++)
        {
            if (!IsInlineRichTag(el.Children[i].Tag) || !AllInlineSubtree(el.Children[i]))
                return false;
        }
        return true;
    }

    static string FlattenRichText(EmitCtx ctx, HtmlElement el)
    {
        var sb = new StringBuilder();
        AppendRichNodes(ctx, el, sb);
        return sb.ToString();
    }

    static void AppendRichNodes(EmitCtx ctx, HtmlElement parent, StringBuilder sb)
    {
        for (int i = 0; i < parent.Nodes.Count; i++)
        {
            var n = parent.Nodes[i];
            if (n.Tag == "#text")
            {
                sb.Append(n.Text);
                continue;
            }
            switch (n.Tag)
            {
                case "br":
                    sb.Append('\n');
                    break;
                case "b":
                case "strong":
                    sb.Append("<b>");
                    AppendRichNodes(ctx, n, sb);
                    sb.Append("</b>");
                    break;
                case "i":
                case "em":
                    sb.Append("<i>");
                    AppendRichNodes(ctx, n, sb);
                    sb.Append("</i>");
                    break;
                case "u":
                    sb.Append("<u>");
                    AppendRichNodes(ctx, n, sb);
                    sb.Append("</u>");
                    break;
                case "a":
                    n.Attrs.TryGetValue("href", out string href);
                    if (!string.IsNullOrEmpty(href))
                    {
                        sb.Append("<link=").Append(href).Append('>');
                        AppendRichNodes(ctx, n, sb);
                        sb.Append("</link>");
                    }
                    else
                    {
                        AppendRichNodes(ctx, n, sb);
                    }
                    break;
                case "span":
                    EmitRichSpan(ctx, n, sb);
                    break;
            }
        }
    }

    static void EmitRichSpan(EmitCtx ctx, HtmlElement span, StringBuilder sb)
    {
        span.Attrs.TryGetValue("class", out string cls);
        span.Attrs.TryGetValue("style", out string style);
        var decls = ctx.Sheet.ResolveAllDecls(cls, style);

        string colorHex = null, sizeStr = null, fontName = null;
        bool bold = false, italic = false;
        for (int i = 0; i < decls.Count; i++)
        {
            string p = decls[i].Prop;
            string v = decls[i].Val;
            if (p == "color" && CssStyleSheet.TryColor(v, out var col))
                colorHex = $"#{col.r:X2}{col.g:X2}{col.b:X2}{col.a:X2}";
            else if (p == "font-size")
            {
                string s = v.Trim();
                if (s.EndsWith("px", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 2);
                sizeStr = s;
            }
            else if (p == "font-family")
                fontName = v.Trim('"', '\'');
            else if (p == "font-weight" && (v == "bold" || v == "700" || v == "800"))
                bold = true;
            else if (p == "font-style" && v.Equals("italic", StringComparison.OrdinalIgnoreCase))
                italic = true;
        }

        if (colorHex != null) sb.Append("<color=").Append(colorHex).Append('>');
        if (sizeStr != null) sb.Append("<size=").Append(sizeStr).Append('>');
        if (fontName != null) sb.Append("<font=").Append(fontName).Append('>');
        if (bold) sb.Append("<b>");
        if (italic) sb.Append("<i>");

        AppendRichNodes(ctx, span, sb);

        if (italic) sb.Append("</i>");
        if (bold) sb.Append("</b>");
        if (fontName != null) sb.Append("</font>");
        if (sizeStr != null) sb.Append("</size>");
        if (colorHex != null) sb.Append("</color>");
    }

    static bool IsStandardAttr(string k)
    {
        string l = k.ToLowerInvariant();
        return l is "id" or "class" or "style" or "src" or "disabled" or "hidden" or "onclick" or "onmousedown" or "onmouseup" or "data-loc";
    }

    static string FormatPropLiteral(string v)
    {
        if (v.Equals("true", StringComparison.OrdinalIgnoreCase)) return "true";
        if (v.Equals("false", StringComparison.OrdinalIgnoreCase)) return "false";
        if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) return v;
        if (float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) return v + "f";
        return Quote(v);
    }

    static List<string> ExtractTextDeps(string tpl)
    {
        var deps = new List<string>();
        int i = 0, n = tpl.Length;
        while (i < n)
        {
            int ob = tpl.IndexOf('{', i);
            if (ob < 0) break;
            int cb = tpl.IndexOf('}', ob + 1);
            if (cb < 0) break;
            string expr = tpl.Substring(ob + 1, cb - ob - 1).Trim();
            int col = expr.IndexOf(':');
            if (col > 0) expr = expr.Substring(0, col).Trim();
            if (expr.Length > 0) deps.Add(expr);
            i = cb + 1;
        }
        return deps;
    }

    static string BuildTextExpr(string tpl)
    {
        var parts = new List<string>();
        int i = 0, n = tpl.Length;
        while (i < n)
        {
            int ob = tpl.IndexOf('{', i);
            if (ob < 0)
            {
                parts.Add(Quote(tpl.Substring(i)));
                break;
            }
            if (ob > i) parts.Add(Quote(tpl.Substring(i, ob - i)));
            int cb = tpl.IndexOf('}', ob + 1);
            if (cb < 0)
            {
                parts.Add(Quote(tpl.Substring(ob)));
                break;
            }
            string expr = tpl.Substring(ob + 1, cb - ob - 1).Trim();
            int col = expr.IndexOf(':');
            if (col > 0)
            {
                string prop = expr.Substring(0, col).Trim();
                string fmt = expr.Substring(col + 1).Trim();
                parts.Add($"LocFormat.Apply({prop}, {Quote(fmt)}, Localize.Language, null)");
            }
            else
            {
                parts.Add($"({expr})");
            }
            i = cb + 1;
        }
        return parts.Count == 0 ? "\"\"" : string.Join(" + ", parts);
    }

    static bool IsExpr(string v) => v != null && v.Length >= 2 && v[0] == '{' && v[v.Length - 1] == '}';

    static string UnwrapBoolExpr(string v)
    {
        string s = v.Substring(1, v.Length - 2).Trim();
        return s.Length > 0 ? s : "false";
    }

    static string ToPascalIdent(string s)
    {
        var sb = new StringBuilder(s.Length);
        bool cap = true;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (!char.IsLetterOrDigit(c)) { cap = true; continue; }
            sb.Append(cap ? char.ToUpperInvariant(c) : c);
            cap = false;
        }
        return sb.Length > 0 ? sb.ToString() : "Node";
    }

    static bool NotEq(Vec2 a, Vec2 b) => a.x != b.x || a.y != b.y;
    static bool NotEq(Vec4 a, Vec4 b) => a.x != b.x || a.y != b.y || a.z != b.z || a.w != b.w;
    static string B(bool v) => v ? "true" : "false";
    static string F(float v) => v.ToString("0.####", CultureInfo.InvariantCulture) + "f";
    static string V2(Vec2 v) => $"new Vec2({F(v.x)}, {F(v.y)})";
    static string V4(Vec4 v) => $"new Vec4({F(v.x)}, {F(v.y)}, {F(v.z)}, {F(v.w)})";
    static string C(Color c) => $"new Color({c.r}, {c.g}, {c.b}, {c.a})";
    static string G(in Gradient g)
        => $"new Gradient {{ type = GradientType.{g.type}, direction = GradientDirection.{g.direction}, color = {C(g.color)}, color2 = {C(g.color2)}, color3 = {C(g.color3)}, color4 = {C(g.color4)}, stops = {g.stops}, stop3 = {F(g.stop3)}, stop4 = {F(g.stop4)} }}";
    static int FindCssClassLine(string css, string classAttr)
    {
        if (string.IsNullOrEmpty(css) || string.IsNullOrWhiteSpace(classAttr))
            return 0;
        var names = classAttr.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // En spesifik olan son class'tan geriye dogru ara (orn. "btn-icon fb-icon" -> ".fb-icon")
        for (int n = names.Length - 1; n >= 0; n--)
        {
            string needle = "." + names[n].Trim();
            int pos = 0;
            while (pos < css.Length)
            {
                int idx = css.IndexOf(needle, pos, StringComparison.Ordinal);
                if (idx < 0) break;
                int after = idx + needle.Length;
                bool boundaryOk = after >= css.Length || (!char.IsLetterOrDigit(css[after]) && css[after] != '-' && css[after] != '_');
                bool beforeOk = idx == 0 || char.IsWhiteSpace(css[idx - 1]) || css[idx - 1] == '}' || css[idx - 1] == ',';
                if (boundaryOk && beforeOk)
                {
                    int line = 1;
                    for (int k = 0; k < idx; k++)
                        if (css[k] == '\n') line++;
                    return line;
                }
                pos = after;
            }
        }
        return 0;
    }

    static string Quote(string s) => "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "") + "\"";
}
