using System.IO;
using System.Text.Json;

namespace HeyueGal.Toolbox.Services;

/// <summary>版本号单一来源：读程序集版本（csproj &lt;Version&gt;），未设置时回退 1.0。</summary>
public static class AppInfo
{
    public static string Version
    {
        get
        {
            try
            {
                var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
                if (v != null) return v.Major + "." + v.Minor;
            }
            catch
            {
            }
            return "1.0";
        }
    }

    public static string UserAgent => "HeyueGalToolbox/" + Version;
}

public class AppSettings
{
    public const string DefaultRepoRaw = "https://raw.githubusercontent.com/Cintser/HeyueGal.Toolbox/main/";

    public string Theme { get; set; } = "night";
    public bool AspectLocked { get; set; } = true;
    public string OutputDir { get; set; } = "";
    public bool RememberPassword { get; set; } = true;
    public bool AutoCheckUpdate { get; set; } = true;
    public bool AutoSyncWiki { get; set; } = true;
    public string UpdateRepo { get; set; } = "Cintser/HeyueGal.Toolbox";
    public string WikiSourceUrl { get; set; } = DefaultRepoRaw + "data/wiki-data.json";
    public string NavSourceUrl { get; set; } = DefaultRepoRaw + "data/nav-data.json";
    public string DataManifestUrl { get; set; } = DefaultRepoRaw + "data/manifest.json";
    public string CustomBgData { get; set; } = "";
    public int BgBrightness { get; set; } = 38;
    public int CardBrightness { get; set; } = 38;
    public int CardBlur { get; set; } = 70;
    public string ArchprPath { get; set; } = "";
    public string AfterAction { get; set; } = "仅通知";
}

public class DataMeta
{
    public string Version { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
    public string Source { get; set; } = "";
}

public static class MetaStore
{
    private static readonly JsonSerializerOptions Opt = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static DataMeta Load(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            return JsonSerializer.Deserialize<DataMeta>(File.ReadAllText(file), Opt);
        }
        catch
        {
            return null;
        }
    }

    public static void Save(string file, DataMeta meta)
    {
        try
        {
            File.WriteAllText(file, JsonSerializer.Serialize(meta, Opt));
        }
        catch
        {
        }
    }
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
    public static string WikiMetaFile => Path.Combine(DataDir, "wiki-meta.json");
    public static string NavCacheFile => Path.Combine(DataDir, "nav-data.json");
    public static string NavMetaFile => Path.Combine(DataDir, "nav-meta.json");
    public static string RatingsCacheFile => Path.Combine(DataDir, "ratings-cache.json");
    public static string RatingsMetaFile => Path.Combine(DataDir, "ratings-meta.json");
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
                if (s != null)
                {
                    // 旧版设置迁移：Wiki 源从官方静态站改到本仓库 raw；缺失的新字段补默认值
                    if (string.IsNullOrWhiteSpace(s.WikiSourceUrl) || s.WikiSourceUrl.IndexOf("heyue-org.github.io", StringComparison.OrdinalIgnoreCase) >= 0)
                        s.WikiSourceUrl = AppSettings.DefaultRepoRaw + "data/wiki-data.json";
                    if (string.IsNullOrWhiteSpace(s.NavSourceUrl)) s.NavSourceUrl = AppSettings.DefaultRepoRaw + "data/nav-data.json";
                    if (string.IsNullOrWhiteSpace(s.DataManifestUrl)) s.DataManifestUrl = AppSettings.DefaultRepoRaw + "data/manifest.json";
                    return s;
                }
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
