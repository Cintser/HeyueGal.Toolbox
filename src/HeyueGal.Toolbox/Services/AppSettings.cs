using System.IO;
using System.Text.Json;

namespace HeyueGal.Toolbox.Services;

public class AppSettings
{
    public string Theme { get; set; } = "night";
    public bool AspectLocked { get; set; } = true;
    public string OutputDir { get; set; } = "";
    public bool RememberPassword { get; set; } = true;
    public bool AutoCheckUpdate { get; set; } = true;
    public bool AutoSyncWiki { get; set; } = true;
    public string UpdateRepo { get; set; } = "Cintser/HeyueGal.Toolbox";
    public string WikiSourceUrl { get; set; } = "https://heyue-org.github.io/web/WIKI-data.json";
    public string CustomBgData { get; set; } = "";
    public string ArchprPath { get; set; } = "";
    public string AfterAction { get; set; } = "仅通知";
}

public static class AppPaths
{
    public static string DataDir
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HeyueGal");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string WebRoot => AppAssets.ExtractWebRoot();
    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string WikiCacheFile => Path.Combine(DataDir, "wiki-data.json");
    public static string WebViewDataDir => Path.Combine(DataDir, "WebView2");
}

public static class SettingsStore
{
    private static readonly JsonSerializerOptions Opt = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile), Opt);
                if (s != null) return s;
            }
        }
        catch
        {
        }
        return new AppSettings();
    }

    public static void Save(AppSettings s)
    {
        try
        {
            File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(s, Opt));
        }
        catch
        {
        }
    }
}
