using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace HeyueGal.Toolbox.Services;

public static class Logger
{
    private static readonly object Lock = new();
    private static string _fallbackDir;

    /// <summary>首选程序目录 logs；程序目录只读/不可写时兜底到 %LOCALAPPDATA%\HeyueGal\logs。</summary>
    public static string LogDir
    {
        get
        {
            var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HeyueGal", "logs");
            if (_fallbackDir != null)
            {
                try { Directory.CreateDirectory(_fallbackDir); } catch { }
                return _fallbackDir;
            }
            var primary = Path.Combine(AppContext.BaseDirectory, "logs");
            try
            {
                Directory.CreateDirectory(primary);
                // 探针：确认目录可写（只读安装目录时 Write 会失败）
                var probe = Path.Combine(primary, ".write-probe");
                File.WriteAllText(probe, "");
                try { File.Delete(probe); } catch { }
                return primary;
            }
            catch
            {
                _fallbackDir = local;
                try { Directory.CreateDirectory(local); } catch { }
                return local;
            }
        }
    }

    public static void Write(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}";
        lock (Lock)
        {
            try
            {
                var file = Path.Combine(LogDir, DateTime.Now.ToString("yyyy-MM-dd") + ".log");
                File.AppendAllText(file, line, Encoding.UTF8);
                return;
            }
            catch
            {
            }
            // 首次写入失败（例如程序目录被设为只读）→ 切换到兜底目录重试
            try
            {
                _fallbackDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HeyueGal", "logs");
                Directory.CreateDirectory(_fallbackDir);
                var file = Path.Combine(_fallbackDir, DateTime.Now.ToString("yyyy-MM-dd") + ".log");
                File.AppendAllText(file, line, Encoding.UTF8);
            }
            catch
            {
            }
        }
    }
}

public static class AppAssets
{
    private static string CurrentStamp(Assembly asm)
    {
        try
        {
            var exe = Environment.ProcessPath;
            var ticks = !string.IsNullOrEmpty(exe) && File.Exists(exe) ? File.GetLastWriteTimeUtc(exe).Ticks : 0;
            return asm.ManifestModule.ModuleVersionId.ToString("N") + "-" + ticks;
        }
        catch
        {
            return (asm.GetName().Version?.ToString() ?? "0") + "-1";
        }
    }

    private static string ExtractResources(string prefix, string root)
    {
        var asm = Assembly.GetExecutingAssembly();
        var stamp = CurrentStamp(asm);
        var stampFile = Path.Combine(root, ".stamp");
        var names = asm.GetManifestResourceNames().Where(n => n.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        if (names.Count == 0) throw new InvalidDataException("发行包缺少内嵌资源 " + prefix);
        bool Complete() => names.All(n => File.Exists(Path.Combine(root, n.Substring(prefix.Length))));
        if (Directory.Exists(root) && File.Exists(stampFile) && File.ReadAllText(stampFile) == stamp && Complete())
        {
            return root;
        }
        Directory.CreateDirectory(root);
        foreach (var name in names)
        {
            var rel = name.Substring(prefix.Length).Replace('/', Path.DirectorySeparatorChar);
            var dest = Path.Combine(root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            using var input = asm.GetManifestResourceStream(name);
            if (input == null) throw new InvalidDataException("缺少内嵌资源 " + name);
            var tmp = dest + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write)) input.CopyTo(output);
                File.Move(tmp, dest, true);
            }
            finally { File.Delete(tmp); }
        }
        File.WriteAllText(stampFile, stamp);
        return root;
    }

    public static string ExtractWebRoot()
    {
#if DEBUG && HY_LOCAL_MODULES
        // 本地增量更新可能只换程序集；不复用旧窗口仍在使用的页面缓存。
        var buildId = typeof(AppAssets).Module.ModuleVersionId.ToString("N");
        return ExtractResources("wwwroot/", Path.Combine(AppPaths.DataDir, "web-builds", buildId));
#else
        return ExtractResources("wwwroot/", Path.Combine(AppPaths.DataDir, "wwwroot"));
#endif
    }

    public static string EnsureEngines()
    {
        return ExtractResources("tools/", Path.Combine(AppPaths.DataDir, "engine"));
    }
}

public class PropRow
{
    public string K { get; set; } = "";
    public string V { get; set; } = "";
}

public static class FileInspector
{
    public static string Sha256(string path)
    {
        using var sha = SHA256.Create();
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
    }

    public static List<PropRow> Describe(string path)
    {
        var fi = new FileInfo(path);
        var head = Formats.ReadHead(path, 512);
        var fmt = Formats.Detect(head);
        var rows = new List<PropRow>
        {
            new() { K = "文件名", V = fi.Name },
            new() { K = "完整路径", V = fi.FullName },
            new() { K = "所在目录", V = fi.DirectoryName ?? "" },
            new() { K = "大小", V = $"{fi.Length:N0} 字节（{Formats.FormatSize(fi.Length)}）" },
            new() { K = "检测格式", V = DescribeFormat(path, fmt) },
            new() { K = "扩展名", V = string.IsNullOrEmpty(fi.Extension) ? "（无）" : fi.Extension }
        };
        try
        {
            rows.Add(new PropRow { K = "创建时间", V = fi.CreationTime.ToString("yyyy-MM-dd HH:mm:ss") });
            rows.Add(new PropRow { K = "修改时间", V = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss") });
            rows.Add(new PropRow { K = "访问时间", V = fi.LastAccessTime.ToString("yyyy-MM-dd HH:mm:ss") });
        }
        catch
        {
        }
        rows.Add(new PropRow { K = "属性", V = DescribeAttributes(fi.Attributes) });
        try
        {
            rows.Add(new PropRow { K = "SHA-256", V = HashHex(HashAlgorithmName.SHA256, path) });
            rows.Add(new PropRow { K = "SHA-1", V = HashHex(HashAlgorithmName.SHA1, path) });
            rows.Add(new PropRow { K = "MD5", V = HashHex(HashAlgorithmName.MD5, path) });
        }
        catch
        {
        }
        if (fi.Length > 0)
        {
            var sample = Formats.ReadHead(path, (int)Math.Min(fi.Length, 1024 * 1024));
            rows.Add(new PropRow { K = "熵值", V = $"{Formats.Entropy(sample):0.00} / 8.00" });
            rows.Add(new PropRow { K = "头部 16 字节", V = Formats.HexLine(head, 0, 16) });
        }
        return rows;
    }

    private static string DescribeFormat(string path, Fmt fmt)
    {
        if (Formats.IsSsef(Formats.ReadHead(path, 16))) return "ENC（Paranoia S.S.E. File Encryptor 容器）";
        if (fmt == Fmt.Unknown) return "未知（未命中已知魔数）";
        if (Formats.IsImage(fmt) && Formats.FindTrailingZip(path, out var start) >= 0) return $"{Formats.Label(fmt)}（图种：偏移 {start} 起含 ZIP）";
        if (fmt == Fmt.Ole && Formats.FindEmbeddedZip(path) != null) return "OLE 复合文档（含可拆出的内嵌 ZIP）";
        return Formats.Label(fmt);
    }

    private static string DescribeAttributes(FileAttributes a)
    {
        var list = new List<string>();
        if (a.HasFlag(FileAttributes.ReadOnly)) list.Add("只读");
        if (a.HasFlag(FileAttributes.Hidden)) list.Add("隐藏");
        if (a.HasFlag(FileAttributes.System)) list.Add("系统");
        if (a.HasFlag(FileAttributes.Archive)) list.Add("存档");
        if (a.HasFlag(FileAttributes.Temporary)) list.Add("临时");
        if (a.HasFlag(FileAttributes.Offline)) list.Add("脱机");
        if (a.HasFlag(FileAttributes.SparseFile)) list.Add("稀疏");
        if (a.HasFlag(FileAttributes.ReparsePoint)) list.Add("重解析点");
        return list.Count == 0 ? "无" : string.Join("、", list);
    }

    private static string HashHex(HashAlgorithmName name, string path)
    {
        using var alg = name == HashAlgorithmName.SHA256 ? (HashAlgorithm)SHA256.Create() : name == HashAlgorithmName.SHA1 ? SHA1.Create() : MD5.Create();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(alg.ComputeHash(fs)).ToLowerInvariant();
    }
}
