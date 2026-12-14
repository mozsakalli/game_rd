using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Digiplay.Build;

public sealed class ModulePackResult
{
    public bool Success;
    public string PakPath;
    public int IncludedAssets;
    public int ExcludedUnusedAssets;
    public readonly List<string> Errors = new();
}

// Remote Module (.pak) paketleyici:
// 1) GameCompiler.Compile(moduleRoot, releaseMode: true) -> tree-shaking + UiCompiler + Roslyn DLL
// 2) Yalniz kullanilan (reachable) asset'ler + baked font/SVG'ler + __module/code.dll -> DPK3 .pak
public static class ModulePacker
{
    public static ModulePackResult BuildPak(string moduleRoot, string outputPakPath)
    {
        var res = new ModulePackResult { PakPath = outputPakPath };
        var cfg = ProjectConfig.LoadOrDefault(moduleRoot);

        var comp = GameCompiler.Compile(moduleRoot, cfg.Name, releaseMode: true);
        if (!comp.Success)
        {
            res.Errors.AddRange(comp.Errors);
            return res;
        }

        var pak = new PakWriter();
        pak.Add(RemoteModule.MetaKey, Encoding.UTF8.GetBytes(cfg.Name + "\n1\n"), compress: false);
        pak.Add(RemoteModule.DllKey, comp.AssemblyBytes, compress: true);

        // Yalniz kullanilan asset'leri (tree-shaking) .pak'a koy
        string srcDir = Path.Combine(moduleRoot, "src");
        string artDir = Path.Combine(moduleRoot, "library", "artifacts");
        var assets = DependencyGraph.ScanAssets(srcDir);
        DependencyGraph.AnalyzeUsage(moduleRoot, cfg, assets);

        foreach (var kv in assets)
        {
            var a = kv.Value;
            if (a.UsedBy.Count == 0)
            {
                res.ExcludedUnusedAssets++;
                continue;
            }
            if (a.Kind == AssetKind.Font)
            {
                string b = Path.Combine(artDir, a.Key.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(b + ".font")) pak.Add(a.Key, File.ReadAllBytes(b + ".font"), compress: true);
                if (File.Exists(b + ".sprites")) pak.Add(a.Key + "#sprites", File.ReadAllBytes(b + ".sprites"), compress: true);
                if (File.Exists(b + ".sheet.png")) pak.Add(a.Key + "#sheet", File.ReadAllBytes(b + ".sheet.png"), compress: false);
            }
            else if (a.Key.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            {
                string dvec = Path.Combine(artDir, a.Key.Replace('/', Path.DirectorySeparatorChar)) + ".dvec";
                if (File.Exists(dvec)) pak.Add(a.Key, File.ReadAllBytes(dvec), compress: true);
            }
            else
            {
                pak.Add(a.Key, File.ReadAllBytes(a.FullPath), compress: false);
            }
            res.IncludedAssets++;
        }

        string locCsv = Path.Combine(srcDir, LocaleCsv.DefaultPath.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(locCsv))
            pak.Add(LocaleCsv.DefaultPath, File.ReadAllBytes(locCsv), compress: true);

        pak.Write(outputPakPath);
        res.Success = true;
        Log.Info("module", $"Built module pak '{outputPakPath}' (assets={res.IncludedAssets}, excludedUnused={res.ExcludedUnusedAssets})");
        return res;
    }
}
