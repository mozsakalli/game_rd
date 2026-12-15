using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Digiplay.Build;

public sealed class ProjectConfig
{
    public string Name { get; set; } = "Game";
    public int GameId { get; set; }
    public string Version { get; set; } = "1.0.0";
    public string BuildNumber { get; set; } = "1";
    public string BundleId { get; set; } = "";
    public int DesignWidth { get; set; } = 1280;
    public int DesignHeight { get; set; } = 720;
    public string Orientation { get; set; } = "Landscape";
    public string Camera { get; set; } = "ortho"; // "ortho" | "fit-perspective"
    public float Fov { get; set; } = 60f;
    public string DefaultFont { get; set; } = "main";
    // Build-time tema adi (orn. "xmas"; bos = varsayilan). Runtime'a sadece bu tema derlenir.
    public string ActiveTheme { get; set; } = "";
    public int AtlasMaxSize { get; set; } = 2048;
    public int AtlasMaxSingleSize { get; set; } = 512; // bundan buyuk gorseller atlastan otomatik haric (tekil doku)

    // Mantiksal font adi -> assets/ altindaki goreli ttf/otf yolu (orn. "main": "fonts/main.ttf")
    public Dictionary<string, string> Fonts { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // Acik atlas gruplari: grup adi -> goreli yol onekleri (orn. "common": ["ui/common/"])
    public Dictionary<string, List<string>> AtlasGroups { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // Release reachability kokleri (bos ise ui/screens/ altindaki tum ekranlar kok sayilir)
    public List<string> EntryScreens { get; set; } = new();

    public static ProjectConfig LoadOrDefault(string projectRoot)
    {
        string path = Path.Combine(projectRoot, "digiplay.json");
        if (!File.Exists(path))
            return new ProjectConfig { Name = Path.GetFileName(projectRoot.TrimEnd('\\', '/')) };

        try
        {
            var opt = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            };
            return JsonSerializer.Deserialize<ProjectConfig>(File.ReadAllText(path), opt) ?? new ProjectConfig();
        }
        catch (Exception ex)
        {
            Log.Error("build", $"digiplay.json okunamadi: {ex.Message}", path);
            return new ProjectConfig();
        }
    }
}
