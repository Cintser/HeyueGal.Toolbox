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
}

public static class WikiService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public static WikiState Load()
    {
        if (File.Exists(AppPaths.WikiCacheFile) && TryParse(File.ReadAllText(AppPaths.WikiCacheFile), out var cached))
        {
            cached.SyncedAt = File.GetLastWriteTime(AppPaths.WikiCacheFile).ToString("yyyy-MM-dd HH:mm");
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

    public static async Task<WikiState> SyncAsync(string url)
    {
        var json = await Http.GetStringAsync(url);
        if (!TryParse(json, out var state)) throw new InvalidDataException("数据不是有效的 Wiki 清单");
        File.WriteAllText(AppPaths.WikiCacheFile, json);
        state.SyncedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        return state;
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
        html = System.Text.RegularExpressions.Regex.Replace(html, @"(?is)<(script|style|iframe|object|embed)[^>]*>.*?</\1>", "");
        html = System.Text.RegularExpressions.Regex.Replace(html, @"(?i)\son\w+\s*=\s*(""[^""]*""|'[^']*')", "");
        html = System.Text.RegularExpressions.Regex.Replace(html, @"(?i)javascript:", "");
        return html;
    }
}
