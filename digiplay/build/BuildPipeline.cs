using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Digiplay.Build;

public sealed class BuildReport
{
    public int TotalAssets;
    public int UsedAssets;
    public int UnusedAssets;
    public int BakedFonts;
    public int CachedFonts;
    public int CompiledSvgs;
    public int CompiledUiViews;
    public AtlasPlan AtlasPlan;
    public string GeneratedAssetsCsPath;
    public readonly List<string> Warnings = new();
}

// Incremental Asset Pipeline:
// - assets/ tarar -> DependencyGraph (tree-shaking + akilli atlas plani)
// - library/artifacts/ altina yalniz degisen fontlari (MTSDF) ve SVG'leri (DVEC) pisirir
// - library/generated/Assets.g.cs uretir (tipli sabitler: Assets.Fonts.*, Assets.Sprites.*, Assets.Audio.*)
public static class BuildPipeline
{
    public static BuildReport Run(string projectRoot, bool releaseMode = false, string themeOverride = null)
    {
        var cfg = ProjectConfig.LoadOrDefault(projectRoot);
        if (themeOverride != null)
            cfg.ActiveTheme = themeOverride;
        string srcDir = Path.Combine(projectRoot, "src");
        string libDir = Path.Combine(projectRoot, "library");
        string artifactsDir = Path.Combine(libDir, "artifacts");
        string genDir = Path.Combine(libDir, "generated");
        Directory.CreateDirectory(artifactsDir);
        Directory.CreateDirectory(genDir);

        string themeName = cfg.ActiveTheme?.Trim();
        string themeDir = !string.IsNullOrEmpty(themeName)
            ? Path.Combine(srcDir, "themes", themeName)
            : null;

        string boardAssetsDir = FindBoardAssetsDir(projectRoot);
        var assets = DependencyGraph.ScanAssets(srcDir, themeDir, boardAssetsDir);
        DependencyGraph.AnalyzeUsage(projectRoot, cfg, assets);
        var atlasPlan = DependencyGraph.BuildSmartAtlasPlan(cfg, assets);

        var report = new BuildReport
        {
            TotalAssets = assets.Count,
            UnusedAssets = atlasPlan.ExcludedUnused.Count,
            UsedAssets = assets.Count - atlasPlan.ExcludedUnused.Count,
            AtlasPlan = atlasPlan
        };

        // Locale CSV dosyalarindaki tum benzersiz UTF-8 karakterleri topla -> font bake'e dahil et
        var localeCodepoints = CollectLocaleCodepoints(projectRoot, out string localeStamp);

        // 1) Fontlar (MTSDF) + SVG'ler (DVEC) — incremental stamp kontrolu
        foreach (var kv in assets)
        {
            var a = kv.Value;
            if (releaseMode && a.UsedBy.Count == 0)
                continue; // deneysel/kullanilmayan asset release'te hic pisirilmez!

            if (a.Kind == AssetKind.Font)
            {
                string outBase = Path.Combine(artifactsDir, a.Key.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(outBase)!);
                string fontPath = outBase + ".font";
                string tablePath = outBase + ".sprites";
                string sheetPath = outBase + ".sheet.png";
                string stampPath = outBase + ".stamp";
                string curStamp = MakeStamp(a.FullPath) + "|loc=" + localeStamp;

                if (File.Exists(fontPath) && File.Exists(tablePath) && File.Exists(sheetPath)
                    && File.Exists(stampPath) && File.ReadAllText(stampPath) == curStamp)
                {
                    report.CachedFonts++;
                    continue;
                }

                var baked = FontBaker.Bake(a.FullPath, a.Key, extraCodepoints: localeCodepoints);
                File.WriteAllBytes(fontPath, baked.FontBytes);
                File.WriteAllBytes(tablePath, baked.TableBytes);
                File.WriteAllBytes(sheetPath, baked.SheetPng);
                File.WriteAllText(stampPath, curStamp);
                report.BakedFonts++;
                Log.Info("build", $"Baked MTSDF font '{a.Key}' ({baked.GlyphCount} glyphs, {baked.SheetWidth}x{baked.SheetHeight})");
            }
            else if (a.Kind == AssetKind.Sprite && a.Key.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) && !IconAtlasBaker.IsIconSvg(a.Key))
            {
                string outPath = Path.Combine(artifactsDir, a.Key.Replace('/', Path.DirectorySeparatorChar)) + ".dvec";
                string stampPath = outPath + ".stamp";
                string curStamp = MakeStamp(a.FullPath);
                if (File.Exists(outPath) && File.Exists(stampPath) && File.ReadAllText(stampPath) == curStamp)
                    continue;

                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                byte[] svgBytes = File.ReadAllBytes(a.FullPath);
                byte[] dvec = Sokol.SvgCompile(svgBytes, 1f, 2048, out int w, out int h);
                if (dvec != null)
                {
                    File.WriteAllBytes(outPath, dvec);
                    File.WriteAllText(stampPath, curStamp);
                    a.Width = w;
                    a.Height = h;
                    report.CompiledSvgs++;
                }
            }
        }

        // 1b) MSDF SVG Icon Atlas (shared/icons/*.svg -> __icons.sprites + __icons.sheet.png)
        IconAtlasBaker.BakeIfChanged(assets, artifactsDir, releaseMode);

        // 2) Assets.g.cs uretimi
        string csPath = Path.Combine(genDir, "Assets.g.cs");
        File.WriteAllText(csPath, EmitAssetsCs(cfg, assets), new UTF8Encoding(false));
        report.GeneratedAssetsCsPath = csPath;

        // 3) UI Compiler: src/**/*.html (themes/ ve modules/ haric) + src/shared/tokens.css -> library/generated/*.ui.g.cs
        HashSet<string> knownLocKeys = null;
        void AddLocKeys(string csvPath)
        {
            if (string.IsNullOrEmpty(csvPath) || !File.Exists(csvPath)) return;
            var locTab = LocaleCsv.Parse(File.ReadAllText(csvPath));
            knownLocKeys ??= new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < locTab.Entries.Count; i++)
                knownLocKeys.Add(locTab.Entries[i].Key);
        }
        if (boardAssetsDir != null)
            AddLocKeys(Path.Combine(boardAssetsDir, "locales", "common.csv"));
        AddLocKeys(Path.Combine(srcDir, LocaleCsv.DefaultPath.Replace('/', Path.DirectorySeparatorChar)));

        if (Directory.Exists(srcDir))
        {
            string tokensPath = Path.Combine(srcDir, "shared", "tokens.css");
            string tokensCss = File.Exists(tokensPath) ? File.ReadAllText(tokensPath) : "";
            if (themeDir != null)
            {
                string themeTokensPath = Path.Combine(themeDir, "tokens.css");
                if (File.Exists(themeTokensPath))
                    tokensCss = tokensCss + "\n" + File.ReadAllText(themeTokensPath);
            }
            string ns = DependencyGraph.ToIdentifier(cfg.Name) + ".UI";

            foreach (string htmlFile in Directory.EnumerateFiles(srcDir, "*.html", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(srcDir, htmlFile).Replace('\\', '/');
                if (DependencyGraph.IsReservedSubdir(rel))
                    continue;
                string className = Path.GetFileNameWithoutExtension(htmlFile);
                string cssFile = Path.ChangeExtension(htmlFile, ".css");
                string csFile = Path.ChangeExtension(htmlFile, ".cs");
                string css = File.Exists(cssFile) ? File.ReadAllText(cssFile) : "";
                string html = File.ReadAllText(htmlFile);
                string sourceDirRel = Path.GetDirectoryName(rel)?.Replace('\\', '/') ?? "";
                bool hasCustomBase = File.Exists(csFile) && HasCustomPartialBase(File.ReadAllText(csFile), className);

                var uiRes = UiCompiler.Compile(className, ns, html, css, tokensCss, cfg, assets, knownLocKeys, sourceDirRel,
                    htmlSourcePath: releaseMode ? null : htmlFile,
                    cssSourcePath: (!releaseMode && File.Exists(cssFile)) ? cssFile : null,
                    hasCustomBase: hasCustomBase);
                string outFile = Path.Combine(genDir, className + ".ui.g.cs");
                File.WriteAllText(outFile, uiRes.GeneratedCode, new UTF8Encoding(false));
                report.CompiledUiViews++;
                for (int w = 0; w < uiRes.Warnings.Count; w++)
                {
                    report.Warnings.Add(uiRes.Warnings[w]);
                    Log.Warn("uigen", uiRes.Warnings[w]);
                }
            }

            // 4b) Ortak Digiplay.Board diyaloglari (digiplay/board/ui/*.html + oyunun src/shared/dialogs.css tema ezmesi)
            CompileBoardDialogs(projectRoot, genDir, tokensCss, cfg, assets, knownLocKeys, releaseMode, report);
        }

        return report;
    }

    // Runtime yardimcisi: projedeki TUM pisirilmis MTSDF fontlari tek FontTable + ortak ArtifactResolver ile yukler.
    public static void LoadAllBakedFonts(AssetDatabase db, string artifactsDir, ProjectConfig cfg)
    {
        if (db == null || cfg == null || cfg.Fonts == null || cfg.Fonts.Count == 0)
            return;
        AssetCodec.Install(db);

        var bytesMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pathMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var validKeys = new List<(string LogicalName, string AssetKey)>();

        foreach (var kv in cfg.Fonts)
        {
            string key = kv.Value?.Replace('\\', '/');
            if (string.IsNullOrEmpty(key)) continue;
            string outBase = Path.Combine(artifactsDir, key.Replace('/', Path.DirectorySeparatorChar));
            string fontPath = outBase + ".font";
            string tablePath = outBase + ".sprites";
            string sheetPath = outBase + ".sheet.png";
            if (!File.Exists(fontPath) || !File.Exists(tablePath) || !File.Exists(sheetPath))
                continue;

            bytesMap[key] = fontPath;
            bytesMap[key + "#sprites"] = tablePath;
            bytesMap[key + "#sheet"] = sheetPath;
            pathMap[key + "#sheet"] = sheetPath;
            validKeys.Add((kv.Key, key));
        }

        string iconTablePath = Path.Combine(artifactsDir, IconAtlasBaker.AtlasKey + ".sprites");
        string iconSheetPath = Path.Combine(artifactsDir, IconAtlasBaker.AtlasKey + ".sheet.png");
        bool hasIcons = File.Exists(iconTablePath) && File.Exists(iconSheetPath);
        if (hasIcons)
        {
            bytesMap[IconAtlasBaker.AtlasKey + "#sprites"] = iconTablePath;
            bytesMap[IconAtlasBaker.AtlasKey + "#sheet"] = iconSheetPath;
            pathMap[IconAtlasBaker.AtlasKey + "#sheet"] = iconSheetPath;
        }

        if (validKeys.Count == 0 && !hasIcons)
            return;

        db.ArtifactResolver = key => bytesMap.TryGetValue(key, out string p) && File.Exists(p) ? File.ReadAllBytes(p) : null;
        db.ArtifactPathResolver = key => pathMap.TryGetValue(key, out string p) ? p : null;

        if (hasIcons)
            db.LoadSpriteTable(IconAtlasBaker.AtlasKey, IconAtlasBaker.AtlasKey + "#sprites");

        if (validKeys.Count == 0)
            return;

        string defName = !string.IsNullOrEmpty(cfg.DefaultFont) ? cfg.DefaultFont : validKeys[0].LogicalName;
        var table = new FontTable { DefaultFont = defName };
        Font defaultFont = null;

        for (int i = 0; i < validKeys.Count; i++)
        {
            var (logicalName, assetKey) = validKeys[i];
            db.LoadSpriteTable(assetKey, assetKey + "#sprites");
            var font = db.LoadObject(assetKey, typeof(Font)) as Font;
            if (font == null) continue;
            table.Entries.Add(new FontEntry { Name = logicalName, Font = font });
            if (defaultFont == null || string.Equals(logicalName, defName, StringComparison.OrdinalIgnoreCase))
                defaultFont = font;
        }

        if (defaultFont != null)
        {
            UiPieces.DefaultFont = defaultFont;
            Fonts.SetHost(table);
        }
    }

    // Tek font yukleme yardimcisi (test/tekil kullanim icin).
    public static Font LoadBakedFont(AssetDatabase db, string artifactsDir, string fontAssetKey, string logicalName = "main")
    {
        var cfg = new ProjectConfig { DefaultFont = logicalName };
        cfg.Fonts[logicalName] = fontAssetKey;
        LoadAllBakedFonts(db, artifactsDir, cfg);
        return Fonts.Resolve(logicalName);
    }

    static string MakeStamp(string filePath)
    {
        var fi = new FileInfo(filePath);
        return $"v2:{fi.Length}:{fi.LastWriteTimeUtc.Ticks}";
    }

    static void CompileBoardDialogs(
        string projectRoot,
        string genDir,
        string tokensCss,
        ProjectConfig cfg,
        Dictionary<string, AssetInfo> assets,
        HashSet<string> knownLocKeys,
        bool releaseMode,
        BuildReport report)
    {
        string boardUiDir = FindBoardUiDir(projectRoot);
        if (boardUiDir == null) return;

        string gameThemePath = Path.Combine(projectRoot, "src", "shared", "dialogs.css");
        string gameThemeCss = File.Exists(gameThemePath) ? File.ReadAllText(gameThemePath) : "";

        var specs = new (string Name, string BaseType, string RegMethod)[]
        {
            ("PromptDialog", "Digiplay.Board.PromptDialogBase", "RegisterPrompt"),
            ("AccountConflictDialog", "Digiplay.Board.AccountConflictDialogBase", "RegisterConflict"),
            ("ToastBanner", "Digiplay.Board.ToastBannerBase", "RegisterToast")
        };

        var regLines = new StringBuilder();
        for (int i = 0; i < specs.Length; i++)
        {
            var (name, baseType, regMethod) = specs[i];
            string htmlFile = Path.Combine(boardUiDir, name + ".html");
            if (!File.Exists(htmlFile)) continue;
            string cssFile = Path.Combine(boardUiDir, name + ".css");
            string css = (File.Exists(cssFile) ? File.ReadAllText(cssFile) : "")
                + (string.IsNullOrEmpty(gameThemeCss) ? "" : "\n" + gameThemeCss);
            string html = File.ReadAllText(htmlFile);

            var uiRes = UiCompiler.Compile(name, "Digiplay.Board.UI", html, css, tokensCss, cfg, assets, knownLocKeys, "shared",
                htmlSourcePath: releaseMode ? null : htmlFile,
                cssSourcePath: (!releaseMode && File.Exists(gameThemePath)) ? gameThemePath : (File.Exists(cssFile) ? cssFile : null),
                hasCustomBase: false,
                baseClass: baseType);
            File.WriteAllText(Path.Combine(genDir, name + ".ui.g.cs"), uiRes.GeneratedCode, new UTF8Encoding(false));
            report.CompiledUiViews++;
            regLines.AppendLine($"        Dialogs.{regMethod}(() => new global::Digiplay.Board.UI.{name}());");
        }

        if (regLines.Length > 0)
        {
            string boot = "// <auto-generated by Digiplay.Build.BuildPipeline>\nnamespace Digiplay.Board;\n\npublic static class BoardDialogs\n{\n    public static void Register()\n    {\n"
                + regLines.ToString()
                + "    }\n}\n";
            File.WriteAllText(Path.Combine(genDir, "BoardDialogs.g.cs"), boot, new UTF8Encoding(false));
        }
    }

    static string FindBoardUiDir(string projectRoot)
    {
        var dir = new DirectoryInfo(projectRoot);
        for (int i = 0; i < 6 && dir != null; i++, dir = dir.Parent)
        {
            string cand = Path.Combine(dir.FullName, "board", "ui");
            if (Directory.Exists(cand)) return cand;
            cand = Path.Combine(dir.FullName, "digiplay", "board", "ui");
            if (Directory.Exists(cand)) return cand;
        }
        return null;
    }

    static bool HasCustomPartialBase(string csText, string className)
    {
        if (string.IsNullOrEmpty(csText)) return false;
        string needle = "partial class " + className;
        int idx = csText.IndexOf(needle, StringComparison.Ordinal);
        if (idx < 0) return false;
        int i = idx + needle.Length;
        while (i < csText.Length && char.IsWhiteSpace(csText[i])) i++;
        return i < csText.Length && csText[i] == ':';
    }

    // src/locales/*.csv (UTF-8) icindeki tum benzersiz Unicode codepoint'leri toplar ve deterministik hash uretir.
    public static List<int> CollectLocaleCodepoints(string projectRoot, out string hashHex)
    {
        var set = new SortedSet<int>();
        void ScanDir(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            var files = Directory.GetFiles(dir, "*.csv", SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            for (int f = 0; f < files.Length; f++)
            {
                string text = File.ReadAllText(files[f], System.Text.Encoding.UTF8);
                for (int i = 0; i < text.Length; i++)
                {
                    int cp = char.ConvertToUtf32(text, i);
                    if (char.IsHighSurrogate(text[i])) i++;
                    if (cp >= 32 && cp != '\uFEFF') set.Add(cp);
                }
            }
        }
        string sharedDir = FindBoardAssetsDir(projectRoot);
        if (sharedDir != null) ScanDir(Path.Combine(sharedDir, "locales"));
        ScanDir(Path.Combine(projectRoot, "src", "locales"));
        ulong h = 14695981039346656037UL;
        var list = new List<int>(set.Count);
        foreach (int cp in set)
        {
            list.Add(cp);
            h = (h ^ (ulong)cp) * 1099511628211UL;
        }
        hashHex = h.ToString("x16");
        return list;
    }

    public static string FindBoardAssetsDir(string projectRoot)
    {
        var dir = new DirectoryInfo(projectRoot);
        for (int i = 0; i < 6 && dir != null; i++, dir = dir.Parent)
        {
            string cand = Path.Combine(dir.FullName, "board", "assets");
            if (Directory.Exists(cand)) return cand;
            cand = Path.Combine(dir.FullName, "digiplay", "board", "assets");
            if (Directory.Exists(cand)) return cand;
        }
        return null;
    }

    static string EmitAssetsCs(ProjectConfig cfg, Dictionary<string, AssetInfo> assets)
    {
        var sb = new StringBuilder(1024);
        sb.AppendLine("// <auto-generated by Digiplay.Build — do not edit manually>");
        sb.AppendLine("namespace Digiplay.Generated;");
        sb.AppendLine();
        sb.AppendLine("public static class Assets");
        sb.AppendLine("{");

        EmitGroup(sb, "Fonts", assets, AssetKind.Font);
        EmitGroup(sb, "Sprites", assets, AssetKind.Sprite);
        EmitGroup(sb, "Audio", assets, AssetKind.Audio);
        EmitGroup(sb, "Meshes", assets, AssetKind.Mesh);

        sb.AppendLine("}");
        return sb.ToString();
    }

    static void EmitGroup(StringBuilder sb, string groupName, Dictionary<string, AssetInfo> assets, AssetKind kind)
    {
        sb.AppendLine($"    public static class {groupName}");
        sb.AppendLine("    {");
        var list = new List<string>();
        foreach (var kv in assets)
            if (kv.Value.Kind == kind)
                list.Add(kv.Key);
        list.Sort(StringComparer.Ordinal);
        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < list.Count; i++)
        {
            string key = list[i];
            string id = DependencyGraph.ToIdentifier(key);
            if (!usedIds.Add(id))
                id += "_" + i;
            sb.AppendLine($"        public const string {id} = \"{key}\";");
        }
        sb.AppendLine("    }");
    }
}
