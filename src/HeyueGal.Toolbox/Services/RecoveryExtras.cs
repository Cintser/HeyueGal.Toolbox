using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HeyueGal.Toolbox.Services;

public static class RuleEngine
{
    public static string Apply(string word, string rule)
    {
        if (string.IsNullOrEmpty(rule)) return word;
        var s = word;
        var i = 0;
        while (i < rule.Length)
        {
            var op = rule[i++];
            switch (op)
            {
                case ':': break;
                case 'l': s = s.ToLowerInvariant(); break;
                case 'u': s = s.ToUpperInvariant(); break;
                case 'c': s = s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1).ToLowerInvariant(); break;
                case 'C': s = s.Length == 0 ? s : char.ToLowerInvariant(s[0]) + s.Substring(1).ToUpperInvariant(); break;
                case 't': s = ToggleAll(s); break;
                case 'T':
                    if (i < rule.Length && char.IsDigit(rule[i]))
                    {
                        var pos = rule[i++] - '0';
                        if (pos < s.Length) s = s.Substring(0, pos) + Toggle(s[pos]) + s.Substring(pos + 1);
                    }
                    break;
                case 'r': s = Reverse(s); break;
                case 'd': s = s + s; break;
                case '$':
                    if (i < rule.Length) s += rule[i++];
                    break;
                case '^':
                    if (i < rule.Length) s = rule[i++] + s;
                    break;
                case 's':
                    if (i + 1 < rule.Length)
                    {
                        var a = rule[i++];
                        var b = rule[i++];
                        s = s.Replace(a, b);
                    }
                    break;
                case '[': s = s.Length > 0 ? s.Substring(1) : s; break;
                case ']': s = s.Length > 0 ? s.Substring(0, s.Length - 1) : s; break;
                case 'D':
                    if (i < rule.Length && char.IsDigit(rule[i]))
                    {
                        var pos = rule[i++] - '0';
                        if (pos < s.Length) s = s.Remove(pos, 1);
                    }
                    break;
            }
        }
        return s;
    }

    private static char Toggle(char c) => char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c);

    private static string ToggleAll(string s)
    {
        var a = s.ToCharArray();
        for (var k = 0; k < a.Length; k++) a[k] = Toggle(a[k]);
        return new string(a);
    }

    private static string Reverse(string s)
    {
        var a = s.ToCharArray();
        Array.Reverse(a);
        return new string(a);
    }

    public static string Key(RecoverOptions o)
    {
        var raw = string.Join("|", o.Mode, o.Mask, o.Charset, o.MinLen, o.MaxLen, o.WordlistPath, o.DictStartLine, o.SmartMutations, o.CasePerms, o.Oem, o.StartFrom, o.EndAt, o.RulesText, o.Rules);
        return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(raw)));
    }
}

public class RecoverState
{
    public string Key { get; set; } = "";
    public long Next { get; set; }
    public long Tries { get; set; }
}

public static class RecStore
{
    private static string Dir => Path.Combine(AppPaths.DataDir, "recover");

    private static string FileFor(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            var id = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(fi.FullName + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks)));
            Directory.CreateDirectory(Dir);
            return Path.Combine(Dir, id + ".json");
        }
        catch
        {
            return "";
        }
    }

    public static RecoverState Load(string path, string key)
    {
        try
        {
            var f = FileFor(path);
            if (string.IsNullOrEmpty(f) || !File.Exists(f)) return null;
            var st = JsonSerializer.Deserialize<RecoverState>(File.ReadAllText(f));
            return st != null && st.Key == key ? st : null;
        }
        catch
        {
            return null;
        }
    }

    public static void Save(string path, RecoverState st)
    {
        try
        {
            var f = FileFor(path);
            if (string.IsNullOrEmpty(f)) return;
            File.WriteAllText(f, JsonSerializer.Serialize(st));
        }
        catch
        {
        }
    }

    public static void Clear(string path)
    {
        try
        {
            var f = FileFor(path);
            if (!string.IsNullOrEmpty(f) && File.Exists(f)) File.Delete(f);
        }
        catch
        {
        }
    }
}

public static class GpuBridge
{
    public static RecoverResult Run(string archivePath, string hashPath, string wordlistPath, Action<RecoverProgress> progress, CancellationToken ct)
    {
        var res = new RecoverResult();
        var hashcat = FindHashcat();
        if (string.IsNullOrEmpty(hashcat))
        {
            res.Message = "未检测到 GPU 加速组件，已跳过 GPU 模式";
            return res;
        }
        if (string.IsNullOrEmpty(hashPath) || !File.Exists(hashPath))
        {
            var auto = Rar5Hash.Extract(archivePath);
            if (string.IsNullOrEmpty(auto))
            {
                res.Message = "当前文件不支持 GPU 模式，请使用内置的字典 / 掩码 / 暴力模式";
                return res;
            }
            hashPath = Path.Combine(Path.GetTempPath(), "heyue_rar5_" + Guid.NewGuid().ToString("N") + ".hash");
            File.WriteAllText(hashPath, auto);
            progress?.Invoke(new RecoverProgress { Message = "已内置提取 RAR5 哈希，正在启动 GPU 引擎…" });
        }
        string hashText;
        try { hashText = File.ReadAllText(hashPath); } catch (Exception ex) { res.Message = "读取哈希失败：" + ex.Message; return res; }
        string mode;
        if (hashText.Contains("$rar5$")) mode = "13000";
        else if (hashText.Contains("$zip2$")) mode = "13600";
        else if (hashText.Contains("$pkzip2$")) mode = "17200";
        else
        {
            res.Message = "无法识别哈希前缀（支持 $rar5$、$zip2$、$pkzip2$）";
            return res;
        }
        var outFile = Path.Combine(Path.GetTempPath(), "heyue_hashcat_" + Guid.NewGuid().ToString("N") + ".txt");
        var potFile = Path.Combine(Path.GetTempPath(), "heyue_hashcat_" + Guid.NewGuid().ToString("N") + ".pot");
        var hcArgs = new List<string> { "-m", mode, hashPath };
        if (!string.IsNullOrEmpty(wordlistPath) && File.Exists(wordlistPath)) hcArgs.Add(wordlistPath);
        else { hcArgs.Add("-a"); hcArgs.Add("3"); hcArgs.Add("?d?d?d?d?d?d"); }
        hcArgs.AddRange(new[] { "-o", outFile, "--potfile-path", potFile, "--force", "--quiet" });
        progress?.Invoke(new RecoverProgress { Message = $"已启动 GPU 引擎 hashcat（-m {mode}）…" });
        try
        {
            var psi = new ProcessStartInfo(hashcat)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var a in hcArgs) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) { res.Message = "hashcat 启动失败"; return res; }
            while (!p.HasExited)
            {
                if (ct.IsCancellationRequested)
                {
                    try { p.Kill(true); } catch { }
                    res.Message = "已停止 GPU 任务";
                    return res;
                }
                Thread.Sleep(200);
            }
            if (File.Exists(outFile))
            {
                foreach (var line in File.ReadAllLines(outFile))
                {
                    var idx = line.LastIndexOf(':');
                    if (idx > 0 && idx < line.Length - 1)
                    {
                        res.Found = true;
                        res.Password = line.Substring(idx + 1);
                        res.Message = "GPU 引擎（hashcat）已找到密码";
                        return res;
                    }
                }
            }
            res.Message = $"hashcat 未找到密码（退出码 {p.ExitCode}）";
            return res;
        }
        catch (Exception ex)
        {
            res.Message = "hashcat 调用失败：" + ex.Message;
            return res;
        }
        finally
        {
            try { if (File.Exists(outFile)) File.Delete(outFile); } catch { }
            try { if (File.Exists(potFile)) File.Delete(potFile); } catch { }
            if (hashPath != null && hashPath.Contains("heyue_rar5_", StringComparison.OrdinalIgnoreCase))
            {
                try { if (File.Exists(hashPath)) File.Delete(hashPath); } catch { }
            }
        }
    }

    private static string FindHashcat()
    {
        var baseDir = AppContext.BaseDirectory;
        foreach (var p in new[]
        {
            Path.Combine(baseDir, "tools", "hashcat.exe"),
            Path.Combine(baseDir, "hashcat.exe"),
            Path.Combine(AppPaths.DataDir, "engine", "hashcat.exe")
        })
        {
            if (File.Exists(p)) return p;
        }
        try
        {
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                var p = Path.Combine(dir.Trim(), "hashcat.exe");
                if (File.Exists(p)) return p;
            }
        }
        catch
        {
        }
        return "";
    }
}
