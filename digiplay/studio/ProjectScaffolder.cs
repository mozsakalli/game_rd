using System;
using System.IO;
using System.Text;

namespace Digiplay.Studio;

// Tek tik 'New Project' sablon ureticisi: standart HTML/CSS + C# ile aninda calisan temiz proje.
public static class ProjectScaffolder
{
    public static string CreateProject(string targetDir, string projectName)
    {
        string safeName = Digiplay.Build.DependencyGraph.ToIdentifier(string.IsNullOrWhiteSpace(projectName) ? "NewGame" : projectName);
        Directory.CreateDirectory(Path.Combine(targetDir, "src", "shared", "fonts"));
        Directory.CreateDirectory(Path.Combine(targetDir, "src", "shared", "sprites"));
        Directory.CreateDirectory(Path.Combine(targetDir, "src", "locales"));
        Directory.CreateDirectory(Path.Combine(targetDir, "src", "features", "home"));

        string sharedFonts = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "shared", "fonts"));
        string dstFonts = Path.Combine(targetDir, "src", "shared", "fonts");
        if (Directory.Exists(sharedFonts))
        {
            foreach (string f in Directory.EnumerateFiles(sharedFonts, "*.ttf"))
                File.Copy(f, Path.Combine(dstFonts, Path.GetFileName(f)), overwrite: true);
        }
        else
        {
            string sysFont = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf");
            if (File.Exists(sysFont))
                File.Copy(sysFont, Path.Combine(dstFonts, "Digitoy-Regular.ttf"), overwrite: true);
        }

        var utf8 = new UTF8Encoding(false);
        File.WriteAllText(Path.Combine(targetDir, "digiplay.json"),
            "{\n" +
            $"  \"name\": \"{safeName}\",\n" +
            "  \"designWidth\": 1280,\n" +
            "  \"designHeight\": 720,\n" +
            "  \"orientation\": \"Landscape\",\n" +
            "  \"defaultFont\": \"regular\",\n" +
            "  \"activeTheme\": \"\",\n" +
            "  \"fonts\": {\n" +
            "    \"primary\": \"shared/fonts/Digitoy-Primary.ttf\",\n" +
            "    \"bold\": \"shared/fonts/Digitoy-Bold.ttf\",\n" +
            "    \"regular\": \"shared/fonts/Digitoy-Regular.ttf\",\n" +
            "    \"light\": \"shared/fonts/Digitoy-Light.ttf\"\n" +
            "  }\n" +
            "}\n", utf8);

        File.WriteAllText(Path.Combine(targetDir, "src", "locales", "strings.csv"),
            "key,en,tr\n" +
            "home.play,PLAY,OYNA\n", utf8);

        File.WriteAllText(Path.Combine(targetDir, "src", "shared", "tokens.css"),
            ":root {\n" +
            "  --bg: #1e2436;\n" +
            "  --accent: #40c676;\n" +
            "  --accent-dark: #289e56;\n" +
            "  --text: #ffffff;\n" +
            "}\n", utf8);

        File.WriteAllText(Path.Combine(targetDir, "src", "features", "home", "HomeScreen.html"),
            "<link rel=\"stylesheet\" href=\"../../shared/tokens.css\" />\n" +
            "<link rel=\"stylesheet\" href=\"./HomeScreen.css\" />\n" +
            "<div id=\"root\" class=\"home\">\n" +
            $"  <span id=\"title\" class=\"title\">{safeName} ({{Clicks}})</span>\n" +
            "  <button id=\"playBtn\" class=\"btn\" data-loc=\"home.play\" onclick=\"OnPlay\">PLAY</button>\n" +
            "</div>\n", utf8);

        File.WriteAllText(Path.Combine(targetDir, "src", "features", "home", "HomeScreen.css"),
            "@keyframes fadeIn { 0% { opacity: 0; transform: scale(0.95); } 100% { opacity: 1; transform: scale(1); } }\n" +
            ".home { display: flex; flex-direction: column; align-items: center; justify-content: center; width: 100%; height: 100%; gap: 20px; padding: 32px; animation: fadeIn 220ms ease-out; }\n" +
            ".title { font-family: primary; font-size: 32px; color: var(--text); }\n" +
            ".btn { width: 180px; height: 52px; background: linear-gradient(var(--accent), var(--accent-dark)); border-radius: 12px; font-family: primary; font-size: 20px; color: var(--text); transition: all 150ms ease-out; }\n" +
            ".btn:active { transform: scale(0.95); }\n", utf8);

        File.WriteAllText(Path.Combine(targetDir, "src", "features", "home", "HomeScreen.cs"),
            "using Digiplay;\n\n" +
            $"namespace {safeName}.UI;\n\n" +
            "[UiTemplate(\"./HomeScreen.html\")]\n" +
            "public partial class HomeScreen\n{\n" +
            "    public int Clicks;\n" +
            "    void OnPlay() => Clicks++;\n" +
            "}\n", utf8);

        File.WriteAllText(Path.Combine(targetDir, "src", "GameEntry.cs"),
            "using Digiplay;\n" +
            $"using {safeName}.UI;\n\n" +
            $"namespace {safeName};\n\n" +
            "public sealed class HomeScene : Scene\n{\n" +
            "    public override void OnEnter() => AddChild(new HomeScreen { Name = \"HomeScreen\", FitScreen = true });\n" +
            "}\n\n" +
            "public sealed class GameEntry : IGameEntry\n{\n" +
            "    public void Start(Stage stage, AssetDatabase assets) => stage.Goto(new HomeScene());\n" +
            "}\n", utf8);

        return targetDir;
    }
}
