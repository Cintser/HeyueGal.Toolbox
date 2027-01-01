using System.IO;
﻿using System.Security.Cryptography;

namespace HeyueGal.Uninstall;

internal static class OwnedFiles
{
    private static readonly string[] Allowed = {
        "HeyueGalToolbox.exe", "卸载工具.exe", "LICENSE.txt", @"catalog\gamecenter.zip",
        @"catalog\translation.zip", @"catalog\modules.json", @"catalog\modules.json.sig"
    };

    internal static Dictionary<string,string> Read(string root)
    {
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) throw new IOException("程序目录是链接");
        var file = Path.Combine(root,"appfiles.txt");
        if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new IOException("清单不能是链接");
        var rows = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadLines(file))
        {
            var pair = line.Split("  ", 2);
            if (pair.Length != 2 || pair[0].Length != 64 || !pair[0].All(Uri.IsHexDigit) ||
                !Allowed.Contains(pair[1],StringComparer.OrdinalIgnoreCase) || !rows.TryAdd(pair[1],pair[0]))
                throw new InvalidDataException("卸载清单含有未登记的路径或无效摘要，已停止。");
        }
        if (rows.Count != Allowed.Length) throw new InvalidDataException("清单不完整，已停止。");
        return rows;
    }

    internal static bool Matches(string root, string path, string hash)
    {
        try
        {
            if (!Allowed.Contains(path, StringComparer.OrdinalIgnoreCase)) return false;
            var full = Path.Combine(root,path);
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(Path.GetDirectoryName(full)!) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) return false;
            using var stream = File.OpenRead(full);
            return Convert.ToHexString(SHA256.HashData(stream)).Equals(hash,StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static List<string> Remove(string root, Dictionary<string,string> original)
    {
        var current = Read(root);
        if (current.Any(p => !original.TryGetValue(p.Key,out var h) || h != p.Value))
            throw new IOException("确认期间清单已改变，请重新检查。");
        var skipped = new List<string>();
        foreach (var (name, hash) in current)
        {
            if (name.Equals("卸载工具.exe",StringComparison.OrdinalIgnoreCase)) continue;
            var file = Path.Combine(root,name);
            if (!Matches(root,name,hash)) { skipped.Add(name); continue; }
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped.Add(name); }
        }
        return skipped;
    }
}
