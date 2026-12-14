using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Digiplay.Studio;

public sealed class StudioSettings
{
    public List<string> RecentProjects { get; set; } = new();
    public string LastDevice { get; set; } = "Free";
    public bool Portrait { get; set; }

    static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Digiplay", "studio.json");

    public static StudioSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var s = JsonSerializer.Deserialize<StudioSettings>(File.ReadAllText(SettingsPath));
                if (s != null)
                {
                    s.RecentProjects ??= new();
                    s.RecentProjects.RemoveAll(p => string.IsNullOrWhiteSpace(p) || !Directory.Exists(p));
                    return s;
                }
            }
        }
        catch { }
        return new StudioSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public void RecordRecent(string projectRoot)
    {
        if (string.IsNullOrWhiteSpace(projectRoot)) return;
        string full = Path.GetFullPath(projectRoot);
        RecentProjects.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
        RecentProjects.Insert(0, full);
        if (RecentProjects.Count > 12)
            RecentProjects.RemoveRange(12, RecentProjects.Count - 12);
        Save();
    }

    // digiplay/games/ altindaki digiplay.json iceren projeleri + recent listesini birlestirir.
    public List<string> DiscoverProjects(string gamesDir)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddIfValid(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            string full = Path.GetFullPath(dir);
            if (File.Exists(Path.Combine(full, "digiplay.json")) && seen.Add(full))
                list.Add(full);
        }

        for (int i = 0; i < RecentProjects.Count; i++)
            AddIfValid(RecentProjects[i]);

        if (!string.IsNullOrEmpty(gamesDir) && Directory.Exists(gamesDir))
        {
            foreach (string sub in Directory.GetDirectories(gamesDir))
                AddIfValid(sub);
        }
        return list;
    }
}
