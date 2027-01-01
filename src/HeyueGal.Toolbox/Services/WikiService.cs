using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace HeyueGal.Toolbox.Services;

public class WikiPage
{
    public string Title { get; set; } = "";
    public string Content { get; set; } = "";
}

public class WikiState
{
    public List<WikiPage> Pages { get; set; } = new();
    public string SyncedAt { get; set; } = "";
    public string Version { get; set; } = "";
}

public static class WikiService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public static WikiState Load()
    {
        if (File.Exists(AppPaths.WikiCacheFile) && TryParse(File.ReadAllText(AppPaths.WikiCacheFile), out var cached))
        {
            cached.SyncedAt = File.GetLastWriteTime(AppPaths.WikiCacheFile).ToString("yyyy-MM-dd HH:mm");
            var meta = MetaStore.Load(AppPaths.WikiMetaFile);
            if (meta != null && !string.IsNullOrEmpty(meta.Version)) cached.Version = meta.Version;
            return cached;
        }
        var builtin = Path.Combine(AppPaths.WebRoot, "wiki-data.json");
        if (File.Exists(builtin) && TryParse(File.ReadAllText(builtin), out var d))
        {
            d.SyncedAt = "内置快照";
            return d;
        }
        return new WikiState { SyncedAt = "无数据" };
    }

    public static async Task<WikiState> SyncAsync(string url, string manifestUrl = null)
    {
        var json = await Http.GetStringAsync(url);
        return await SyncFromTextAsync(json, url, manifestUrl);
    }

    public static async Task<WikiState> SyncFromTextAsync(string json, string sourceUrl, string manifestUrl = null, string version = null)
    {
        if (!TryParse(json, out var state)) throw new InvalidDataException("数据不是有效的 Wiki 清单");
        var temp=AppPaths.WikiCacheFile+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { await File.WriteAllTextAsync(temp,json); File.Move(temp,AppPaths.WikiCacheFile,true); }
        finally { if(File.Exists(temp)) File.Delete(temp); }
        state.SyncedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        state.Version = version ?? await TryReadManifestVersionAsync(manifestUrl, "wiki") ?? "";
        MetaStore.Save(AppPaths.WikiMetaFile, new DataMeta { Version = state.Version, UpdatedAt = state.SyncedAt, Source = sourceUrl });
        return state;
    }

    private static async Task<string> TryReadManifestVersionAsync(string manifestUrl, string key)
    {
        var candidates = new List<string> { "https://cintser.github.io/HeyueGal.Toolbox/data/manifest.json" };
        if (!string.IsNullOrWhiteSpace(manifestUrl)) candidates.Add(manifestUrl);
        foreach (var u in candidates)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                var mf = await Http.GetStringAsync(u, cts.Token);
                using var doc = JsonDocument.Parse(mf);
                if (doc.RootElement.TryGetProperty("data", out var data) &&
                    data.TryGetProperty(key, out var node) &&
                    node.TryGetProperty("version", out var v))
                {
                    return v.GetString() ?? "";
                }
                return null;
            }
            catch
            {
            }
        }
        return null;
    }

    private static bool TryParse(string json, out WikiState state)
    {
        state = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("pages", out var pages) || pages.ValueKind != JsonValueKind.Array) return false;
            var list = new List<WikiPage>();
            foreach (var p in pages.EnumerateArray())
            {
                var title = p.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                var content = p.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "";
                if (title.Length == 0) continue;
                list.Add(new WikiPage { Title = title, Content = Sanitize(content) });
            }
            if (list.Count == 0) return false;
            state = new WikiState { Pages = list };
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string Sanitize(string html)
    {
        return HtmlSanitizer.Sanitize(html);
    }
}
