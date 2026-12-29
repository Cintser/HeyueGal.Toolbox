using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace HeyueGal.Toolbox.Services;

/// <summary>阶段 3 P0：Windows 路径安全 9 条规则（见 docs/architecture/module-api.md §3）。</summary>
public static class ModulePathSafety
{
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly char[] IllegalChars = { '<', '>', ':', '"', '|', '?', '*' };

    public const int MaxEntryCount = 2000;
    public const long MaxEntrySize = 512L * 1024 * 1024;
    public const long MaxTotalSize = 2L * 1024 * 1024 * 1024;
    public const double MaxCompressionRatio = 200.0;

    /// <summary>校验单个相对路径（manifest.files[].path 与 zip entry 通用）。返回 null=通过，否则错误码。</summary>
    public static string ValidatePath(string path)
    {
        if (string.IsNullOrEmpty(path)) return "path_invalid";
        var p = path.Replace('/', '\\');
        if (p.StartsWith("\\\\")) return "path_traversal_blocked";
        if (p.Length >= 2 && p[1] == ':') return "path_traversal_blocked";
        if (p.StartsWith("\\")) return "path_traversal_blocked";
        if (p.IndexOf('\0') >= 0) return "path_invalid";
        if (p.Length > 240) return "path_invalid";
        var segs = p.Split('\\');
        foreach (var seg in segs)
        {
            if (seg.Length == 0) return "path_invalid";
            if (seg == "." || seg == "..") return "path_traversal_blocked";
            if (seg.Length > 255) return "path_invalid";
            foreach (var ch in seg)
            {
                if (ch < 0x20) return "path_invalid";
                if (Array.IndexOf(IllegalChars, ch) >= 0) return "path_invalid";
            }
            if (seg.EndsWith(" ") || seg.EndsWith(".")) return "path_invalid";
            var stem = seg;
            var dot = stem.IndexOf('.');
            if (dot > 0) stem = stem.Substring(0, dot);
            if (ReservedNames.Contains(stem)) return "path_reserved_name";
        }
        return null;
    }

    /// <summary>把相对路径拼到 root 下并做规范化边界检查。返回 null=通过。</summary>
    public static string ValidateUnderRoot(string root, string relPath)
    {
        var err = ValidatePath(relPath);
        if (err != null) return err;
        try
        {
            var rootFull = Path.GetFullPath(root);
            if (!rootFull.EndsWith(Path.DirectorySeparatorChar)) rootFull += Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(Path.Combine(root, relPath.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) return "path_traversal_blocked";
            return null;
        }
        catch
        {
            return "path_invalid";
        }
    }

    /// <summary>检查一组路径：大小写碰撞 / 重复。返回 null=通过。</summary>
    public static string ValidatePathSet(IEnumerable<string> paths)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in paths)
        {
            var norm = (p ?? "").Replace('/', '\\');
            if (!seen.Add(norm)) return "path_case_collision";
        }
        return null;
    }
}
