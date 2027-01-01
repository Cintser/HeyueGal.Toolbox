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
                if (v != null) return v.ToString(3);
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
    public bool RememberPassword { get; set; } = true; // individual prompts always start unchecked
    public string UpdateMode { get; set; } = "off";
    public bool AutoSyncWiki { get; set; }
    public string UpdateRepo { get; set; } = "Cintser/HeyueGal.Toolbox";
    public string WikiSourceUrl { get; set; } = DefaultRepoRaw + "data/wiki-data.json";
    public string NavSourceUrl { get; set; } = DefaultRepoRaw + "data/nav-data.json";
    public string DataManifestUrl { get; set; } = DefaultRepoRaw + "data/manifest.json";
    public string CustomBgData { get; set; } = "";
    public double BgZoom { get; set; } = 1;
    public double BgOffsetX { get; set; }
    public double BgOffsetY { get; set; }
    internal AppSettings Copy() => (AppSettings)MemberwiseClone();
    public int BgBrightness { get; set; } = 38;
    public int FontBrightness { get; set; } = 50;
    public int CardBrightness { get; set; } = 38;
    public int CardBlur { get; set; } = 70;
    public string ArchprPath { get; set; } = "";
    public string AfterAction { get; set; } = "仅通知";
    public bool ModulesEnabled { get; set; } = false;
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
#if BUSINESS_MODULE_TEST
            var dir = Path.GetDirectoryName(ModuleHost.StateFileOverride) ?? throw new InvalidOperationException("Test root not set");
#elif HY_PORTABLE
            var dir = Path.Combine(AppContext.BaseDirectory, "用户数据");
#elif DEBUG && HY_LOCAL_MODULES
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HeyueGal.Local");
#else
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HeyueGal");
#endif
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
    public static string ModulesDir => Path.Combine(DataDir, "modules");
    public static string WebViewDataDir => Path.Combine(DataDir, "WebView2");
}

public static class SettingsStore
{
    private static readonly JsonSerializerOptions Opt = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static AppSettings Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<AppSettings>(stream, Opt);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Logger.Write("settings read: " + ex.GetType().Name);
            return null;
        }
    }

    public static AppSettings Load()
    {
        var path = AppPaths.SettingsFile;
        var s = Read(path) ?? Read(path + ".bak");
#if DEBUG && HY_LOCAL_MODULES
        if (s == null && !File.Exists(path) && !File.Exists(path + ".bak"))
        {
            var original = Read(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HeyueGal", "settings.json"));
            if (original != null)
                s = new AppSettings { Theme = original.Theme, CustomBgData = original.CustomBgData,
                    BgBrightness = original.BgBrightness, FontBrightness = original.FontBrightness, CardBrightness = original.CardBrightness, CardBlur = original.CardBlur,
                    BgZoom = original.BgZoom, BgOffsetX = original.BgOffsetX, BgOffsetY = original.BgOffsetY,
                    AspectLocked = original.AspectLocked, UpdateMode = "off", AutoSyncWiki = false };
        }
#endif
        s ??= new AppSettings();
        if (s.UpdateMode is not ("auto" or "ask" or "off")) s.UpdateMode = "off";
        if (string.IsNullOrWhiteSpace(s.WikiSourceUrl) || s.WikiSourceUrl.Contains("heyue-org.github.io", StringComparison.OrdinalIgnoreCase))
            s.WikiSourceUrl = AppSettings.DefaultRepoRaw + "data/wiki-data.json";
        if (string.IsNullOrWhiteSpace(s.NavSourceUrl)) s.NavSourceUrl = AppSettings.DefaultRepoRaw + "data/nav-data.json";
        if (string.IsNullOrWhiteSpace(s.DataManifestUrl)) s.DataManifestUrl = AppSettings.DefaultRepoRaw + "data/manifest.json";
        return s;
    }

    public static void Save(AppSettings s)
    {
        var path = AppPaths.SettingsFile;
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using var gate = File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        bool pending = false;
        try
        {
            using (var output = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                pending = true;
                JsonSerializer.Serialize(output, s, Opt);
                output.Flush(true);
            }
            if (!File.Exists(path)) File.Move(temp, path);
            else if (Read(path) != null) File.Replace(temp, path, path + ".bak");
            else if (Read(path + ".bak") != null) File.Replace(temp, path, null);
            else throw new InvalidDataException("设置文件无法读取，已保留原文件。");
            pending = false;
        }
        finally { if (pending) { try { File.Delete(temp); } catch (IOException) { } } }
    }
}
