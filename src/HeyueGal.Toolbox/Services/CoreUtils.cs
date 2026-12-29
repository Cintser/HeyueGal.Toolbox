using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HeyueGal.Toolbox.Services;

/// <summary>阶段 2A 抽出的纯函数（行为与抽取前完全一致）：JSON 取值、数值夹取、哈希、版本比较、文件读取、评分键。</summary>
public static class CoreUtils
{
    public static string GetString(JsonElement p, string name)
    {
        if (p.ValueKind != JsonValueKind.Object) return null;
        if (!p.TryGetProperty(name, out var el)) return null;
        return el.ValueKind == JsonValueKind.String ? el.GetString() : null;
    }

    public static int ClampPercent(JsonElement el)
    {
        var v = el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var i) ? i : 0;
        return Math.Max(0, Math.Min(100, v));
    }

    public static string Sha256Hex(string text)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    public static bool IsNewer(string latest, string current)
    {
        if (string.IsNullOrWhiteSpace(latest) || string.IsNullOrWhiteSpace(current)) return false;
        if (Version.TryParse(latest, out var lv) && Version.TryParse(current, out var cv)) return lv > cv;
        return string.CompareOrdinal(latest, current) > 0;
    }

    public static string TryReadText(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
        }
        catch
        {
            return null;
        }
    }

    public static string RatingKeyOf(JsonElement it)
    {
        var uid = it.TryGetProperty("uid", out var u) && u.ValueKind == JsonValueKind.String ? (u.GetString() ?? "").Trim() : "";
        if (uid.Length > 0) return "uid:" + uid;
        var name = it.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? (n.GetString() ?? "") : "";
        var url = it.TryGetProperty("url", out var l) && l.ValueKind == JsonValueKind.String ? (l.GetString() ?? "") : "";
        return "site:" + name + "_" + Regex.Replace(url, @"\s+", "_");
    }
}
