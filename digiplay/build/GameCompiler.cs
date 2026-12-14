using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Digiplay.Build;

public sealed class GameCompileResult
{
    public bool Success;
    public byte[] AssemblyBytes;
    public BuildReport AssetReport;
    public long ElapsedMs;
    public readonly List<string> Errors = new();
    public readonly List<string> Warnings = new();
}

// In-process Roslyn oyun derleyicisi:
// 1) BuildPipeline.Run (incremental MTSDF/SVG + Assets.g.cs + *.ui.g.cs)
// 2) ui/**/*.cs + game/**/*.cs + library/generated/**/*.cs -> bellek ici DLL (ALC hot-reload icin).
public static class GameCompiler
{
    static List<MetadataReference> _cachedRefs;

    public static GameCompileResult Compile(string projectRoot, string assemblyName = null, bool releaseMode = false, string themeOverride = null)
    {
        var sw = Stopwatch.StartNew();
        var res = new GameCompileResult();

        try
        {
            var cfg = ProjectConfig.LoadOrDefault(projectRoot);
            res.AssetReport = BuildPipeline.Run(projectRoot, releaseMode, themeOverride);
            res.Warnings.AddRange(res.AssetReport.Warnings);

            var trees = new List<SyntaxTree>();
            var parseOpts = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);

            CollectCs(Path.Combine(projectRoot, "library", "generated"), trees, parseOpts, skipReserved: false);
            CollectCs(Path.Combine(projectRoot, "src"), trees, parseOpts, skipReserved: true);

            if (trees.Count == 0)
            {
                res.Errors.Add("No C# source files found under src/.");
                res.ElapsedMs = sw.ElapsedMilliseconds;
                return res;
            }

            string asmName = (assemblyName ?? DependencyGraph.ToIdentifier(cfg.Name)) + "_" + Environment.TickCount64;
            var compOpts = new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                optimizationLevel: releaseMode ? OptimizationLevel.Release : OptimizationLevel.Debug,
                allowUnsafe: true);

            var compilation = CSharpCompilation.Create(asmName, trees, GetReferences(), compOpts);

            using var peStream = new MemoryStream();
            var emit = compilation.Emit(peStream);
            for (int i = 0; i < emit.Diagnostics.Length; i++)
            {
                var d = emit.Diagnostics[i];
                if (d.Severity == DiagnosticSeverity.Error)
                {
                    var span = d.Location.GetLineSpan();
                    string loc = span.IsValid
                        ? $"{Path.GetFileName(span.Path)}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1})"
                        : "";
                    res.Errors.Add($"{loc}: {d.Id}: {d.GetMessage()}");
                }
            }

            res.Success = emit.Success;
            if (emit.Success)
                res.AssemblyBytes = peStream.ToArray();
        }
        catch (Exception ex)
        {
            res.Success = false;
            res.Errors.Add($"{ex.GetType().Name}: {ex.Message}");
        }

        res.ElapsedMs = sw.ElapsedMilliseconds;
        return res;
    }

    static void CollectCs(string dir, List<SyntaxTree> trees, CSharpParseOptions opts, bool skipReserved)
    {
        if (!Directory.Exists(dir))
            return;
        foreach (string file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
        {
            if (skipReserved)
            {
                string rel = Path.GetRelativePath(dir, file).Replace('\\', '/');
                if (DependencyGraph.IsReservedSubdir(rel))
                    continue;
            }
            string code = File.ReadAllText(file);
            trees.Add(CSharpSyntaxTree.ParseText(code, opts, path: file));
        }
    }

    static List<MetadataReference> GetReferences()
    {
        if (_cachedRefs != null)
            return _cachedRefs;

        var refs = new List<MetadataReference>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string path)
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path) && seen.Add(path))
                refs.Add(MetadataReference.CreateFromFile(path));
        }

        // Digiplay.Core + Digiplay.Board + Digitoy.Common (M.*)
        Add(typeof(Stage).Assembly.Location);
        string boardDll = typeof(Digiplay.Board.BoardClient).Assembly.Location;
        Add(boardDll);
        Add(Path.Combine(Path.GetDirectoryName(boardDll) ?? "", "Digitoy.Common.dll"));

        // .NET runtime temel assembly'leri (TPA listesinden)
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
        {
            foreach (string p in tpa.Split(Path.PathSeparator))
            {
                string fn = Path.GetFileName(p);
                if (fn.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
                    || fn.Equals("netstandard.dll", StringComparison.OrdinalIgnoreCase)
                    || fn.Equals("mscorlib.dll", StringComparison.OrdinalIgnoreCase))
                    Add(p);
            }
        }
        else
        {
            Add(typeof(object).Assembly.Location);
            Add(typeof(List<>).Assembly.Location);
        }

        _cachedRefs = refs;
        return refs;
    }
}
