using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace HeyueGal.Toolbox.Services;

internal sealed record Announcement(string Id, string Title, string Body, string PublishedAt, string Level, string Mode);

internal static class Announcements
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(9), MaxResponseContentBufferSize = 256 * 1024 };
    internal static List<Announcement> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json,new JsonDocumentOptions { MaxDepth = 12 });
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("announcements", out var list)) root = list;
        var items = new List<Announcement>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        void Add(JsonElement source)
        {
            if (source.ValueKind != JsonValueKind.Object) throw new InvalidDataException("公告条目无效");
            if (source.TryGetProperty("active",out var active) && active.ValueKind == JsonValueKind.False) return;
            string Read(string field,int limit)
            {
                if (!source.TryGetProperty(field,out var node) || node.ValueKind != JsonValueKind.String) return "";
                var text = node.GetString()?.Trim() ?? "";
                if (text.Length > limit) throw new InvalidDataException("公告过长");
                return text;
            }
            var id=Read("id",128);
            var title=Read("title",128);
            var mode=Read("mode",16);
            if (id.Length==0 || title.Length==0 || mode is not ("" or "once" or "confirm")) throw new InvalidDataException("公告格式不正确");
            if (!ids.Add(id)) return;
            items.Add(new(id,title,Read("body",24000),Read("publishedAt",48),Read("level",16),mode=="" ? "once" : mode));
        }
        if (root.ValueKind==JsonValueKind.Array)
        {
            if (root.GetArrayLength()>30) throw new InvalidDataException("公告条目过多");
            foreach (var entry in root.EnumerateArray()) Add(entry);
        }
        else Add(root);
        return items;
    }

    internal static async Task<object> GetAsync()
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, AppSettings.DefaultRepoRaw + "data/announcement.json");
            request.Headers.UserAgent.ParseAdd(AppInfo.UserAgent);
            request.Headers.CacheControl = new() { NoCache = true };
            using var response = await Client.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return new { items = Parse(await response.Content.ReadAsStringAsync()) };
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidDataException or JsonException)
        {
            Logger.Write("公告获取失败 " + ex.GetType().Name);
            return new { unavailable = true };
        }
    }
}

// WPF continues scheduling when WebView is minimized. Recheck local date after sleep and clock changes.
internal sealed class NoticeClock(DateTime start)
{
    private DateTime last = start.Date;
    internal bool Due(DateTime now)
    {
        if (now.Date <= last) return false;
        last = now.Date;
        return true;
    }
    internal static TimeSpan Delay(DateTime now) =>
        TimeSpan.FromMilliseconds(Math.Clamp((now.Date.AddDays(1)-now).TotalMilliseconds, 100, 60000));
}
