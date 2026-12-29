using System.Diagnostics;
using System.IO;
using System.Text;

namespace HeyueGal.Toolbox.Services;

public class RecoverOptions
{
    public string Mode { get; set; } = "dict";
    public string WordlistPath { get; set; } = "";
    public bool Rules { get; set; }
    public string Mask { get; set; } = "";
    public string Charset { get; set; } = "0123456789";
    public int MinLen { get; set; } = 1;
    public int MaxLen { get; set; } = 6;
    public int Threads { get; set; } = Math.Max(1, Environment.ProcessorCount);
    public string StartFrom { get; set; } = "";
    public string EndAt { get; set; } = "";
    public int DictStartLine { get; set; } = 0;
    public bool SmartMutations { get; set; }
    public bool CasePerms { get; set; }
    public bool Oem { get; set; }
    public string RulesText { get; set; } = "";
    public bool AutoSave { get; set; } = true;
    public string HashFilePath { get; set; } = "";
}

public class RecoverProgress
{
    public long Tries { get; set; }
    public double Speed { get; set; }
    public string Current { get; set; } = "";
    public string Message { get; set; } = "";
}

public class RecoverResult
{
    public bool Found { get; set; }
    public string Password { get; set; } = "";
    public string Message { get; set; } = "";
    public long Tries { get; set; }
}

public static class RecoveryService
{
    private const string Digits = "0123456789";
    private const string Lower = "abcdefghijklmnopqrstuvwxyz";
    private const string Upper = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const string Symbols = " !\"#$%&'()*+,-./:;<=>?@[\\]^_`{|}~";

    public static RecoverResult Recover(string path, RecoverOptions opt, Action<RecoverProgress> progress, CancellationToken ct)
    {
        opt ??= new RecoverOptions();
        var result = new RecoverResult();
        if (!File.Exists(path))
        {
            result.Message = "文件不存在";
            return result;
        }
        if ((opt.Mode ?? "").ToLowerInvariant() == "gpu")
        {
            return GpuBridge.Run(path, opt.HashFilePath, opt.WordlistPath, progress, ct);
        }
        var fmt = Formats.Detect(Formats.ReadHead(path, 512));
        if (fmt == Fmt.Zip) return RecoverZip(path, opt, progress, ct);
        if (fmt is Fmt.Rar4 or Fmt.Rar5) return RecoverRar(path, opt, progress, ct);
        result.Message = "当前支持 ZIP（ZipCrypto / WinZip AES）与 RAR 的密码恢复";
        return result;
    }

    private static List<string> LoadDictionary(string path, RecoverOptions opt)
    {
        var list = new List<string>();
        var seen = new HashSet<string>();
        void Add(string v)
        {
            if (string.IsNullOrEmpty(v)) return;
            if (seen.Add(v)) list.Add(v);
        }
        foreach (var c in PasswordGuesser.FromFileName(path)) Add(c);
        var files = new List<string>();
        if (!string.IsNullOrEmpty(opt.WordlistPath) && File.Exists(opt.WordlistPath)) files.Add(opt.WordlistPath);
        var builtin = Path.Combine(AppPaths.DataDir, "engine", "wordlist.txt");
        if (File.Exists(builtin)) files.Add(builtin);
        foreach (var f in files)
        {
            try
            {
                var lines = File.ReadAllLines(f);
                for (var i = Math.Max(0, opt.DictStartLine); i < lines.Length; i++)
                {
                    var t = lines[i].Trim();
                    if (t.Length == 0) continue;
                    Add(t);
                    if (opt.SmartMutations || opt.Rules)
                    {
                        Add(t.ToUpperInvariant());
                        Add(t.ToLowerInvariant());
                        Add(char.ToUpperInvariant(t[0]) + t.Substring(1));
                        foreach (var suf in new[] { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9", "00", "11", "66", "88", "99", "123", "1234", "2024", "2025", "2026", "!" })
                        {
                            Add(t + suf);
                        }
                    }
                    if (opt.CasePerms)
                    {
                        var letters = 0;
                        foreach (var ch in t)
                        {
                            if (char.IsLetter(ch)) letters++;
                        }
                        if (letters > 0 && letters <= 10)
                        {
                            var combos = 1 << letters;
                            var buf = t.ToCharArray();
                            for (var m = 0; m < combos; m++)
                            {
                                var bit = 0;
                                for (var k = 0; k < buf.Length; k++)
                                {
                                    if (!char.IsLetter(t[k])) { buf[k] = t[k]; continue; }
                                    buf[k] = ((m >> bit) & 1) == 1 ? char.ToUpperInvariant(t[k]) : char.ToLowerInvariant(t[k]);
                                    bit++;
                                }
                                Add(new string(buf));
                            }
                        }
                    }
                }
            }
            catch
            {
            }
        }
        if (!string.IsNullOrWhiteSpace(opt.RulesText))
        {
            var rules = opt.RulesText.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => x.Length > 0 && !x.StartsWith("#")).ToList();
            if (rules.Count > 0)
            {
                var baseWords = list.ToList();
                foreach (var w in baseWords)
                {
                    foreach (var r in rules)
                    {
                        string v;
                        try { v = RuleEngine.Apply(w, r); } catch { continue; }
                        if (!string.IsNullOrEmpty(v)) Add(v);
                    }
                }
            }
        }
        return list;
    }

    private static long MaskTotal(string mask, out List<char[]> slots)
    {
        slots = new List<char[]>();
        if (string.IsNullOrEmpty(mask)) return 0;
        long total = 1;
        for (var i = 0; i < mask.Length; i++)
        {
            if (mask[i] == '?' && i + 1 < mask.Length)
            {
                var c = mask[i + 1];
                i++;
                char[] set = c switch
                {
                    'd' => Digits.ToCharArray(),
                    'l' => Lower.ToCharArray(),
                    'u' => Upper.ToCharArray(),
                    's' => Symbols.ToCharArray(),
                    'a' => (Lower + Upper + Digits).ToCharArray(),
                    _ => new[] { c }
                };
                slots.Add(set);
                total = total > 1_000_000_000_000L / set.Length ? long.MaxValue : total * set.Length;
            }
            else
            {
                slots.Add(new[] { mask[i] });
            }
        }
        return total;
    }

    private static string MaskAt(List<char[]> slots, long idx)
    {
        var chars = new char[slots.Count];
        for (var i = slots.Count - 1; i >= 0; i--)
        {
            var n = slots[i].Length;
            chars[i] = slots[i][(int)(idx % n)];
            idx /= n;
        }
        return new string(chars);
    }

    private class Space
    {
        public List<string> Dict;
        public List<char[]> MaskSlots;
        public long Total;
        public string Charset = "";
        public int MinLen;
        public long[] LenOffset;
        public long[] LenSize;
        public int RangeLen;
        public long RangeOffset;

        public string At(long idx)
        {
            if (Dict != null) return idx < Dict.Count ? Dict[(int)idx] : null;
            if (MaskSlots != null) return MaskAt(MaskSlots, idx);
            if (idx < 0) idx = 0;
            if (RangeLen > 0)
            {
                var n0 = Charset.Length;
                var k0 = RangeOffset + idx;
                var sb0 = new StringBuilder(RangeLen);
                for (var j = 0; j < RangeLen; j++)
                {
                    sb0.Insert(0, Charset[(int)(k0 % n0)]);
                    k0 /= n0;
                }
                return sb0.ToString();
            }
            var n = Charset.Length;
            if (n == 0) return null;
            for (var l = 0; l < LenSize.Length; l++)
            {
                if (idx < LenOffset[l] + LenSize[l])
                {
                    var k = idx - LenOffset[l];
                    var len = MinLen + l;
                    var sb = new StringBuilder(len);
                    for (var j = 0; j < len; j++)
                    {
                        sb.Insert(0, Charset[(int)(k % n)]);
                        k /= n;
                    }
                    return sb.ToString();
                }
            }
            return null;
        }
    }

    private static Space BuildSpace(string path, RecoverOptions opt)
    {
        var sp = new Space();
        var mode = (opt.Mode ?? "dict").ToLowerInvariant();
        if (mode == "mask")
        {
            var total = MaskTotal(opt.Mask ?? "", out var slots);
            sp.MaskSlots = slots;
            sp.Total = total;
            return sp;
        }
        if (mode == "brute")
        {
            var cs = new StringBuilder();
            foreach (var ch in opt.Charset ?? "")
            {
                if (cs.ToString().IndexOf(ch) < 0) cs.Append(ch);
            }
            var min = Math.Max(1, opt.MinLen);
            var max = Math.Max(min, Math.Min(20, opt.MaxLen));
            sp.Charset = cs.ToString();
            sp.MinLen = min;
            sp.LenOffset = new long[max - min + 1];
            sp.LenSize = new long[max - min + 1];
            long acc = 0;
            for (var len = min; len <= max; len++)
            {
                long size = 1;
                for (var i = 0; i < len; i++)
                {
                    size = size > long.MaxValue / Math.Max(1, cs.Length) ? long.MaxValue / 2 : size * Math.Max(1, cs.Length);
                }
                sp.LenOffset[len - min] = acc;
                sp.LenSize[len - min] = size;
                acc = acc > long.MaxValue - size ? long.MaxValue / 2 : acc + size;
            }
            sp.Total = acc;
            var sf = opt.StartFrom ?? "";
            var ea = opt.EndAt ?? "";
            if (sf.Length > 0 && ea.Length > 0 && sf.Length == ea.Length && cs.Length > 0)
            {
                long Idx(string v)
                {
                    long r = 0;
                    foreach (var ch in v)
                    {
                        var i = cs.ToString().IndexOf(ch);
                        if (i < 0) return -1;
                        r = r * cs.Length + i;
                    }
                    return r;
                }
                var a0 = Idx(sf);
                var b0 = Idx(ea);
                if (a0 >= 0 && b0 >= a0 && a0 <= long.MaxValue / 4 && b0 <= long.MaxValue / 4)
                {
                    sp.RangeLen = sf.Length;
                    sp.RangeOffset = a0;
                    sp.Total = b0 - a0 + 1;
                }
            }
            return sp;
        }
        sp.Dict = LoadDictionary(path, opt);
        sp.Total = sp.Dict.Count;
        return sp;
    }

    private static RecoverResult RecoverZip(string path, RecoverOptions opt, Action<RecoverProgress> progress, CancellationToken ct)
    {
        var result = new RecoverResult();
        List<ZipEntryInfo> entries;
        using (var fs = File.OpenRead(path))
        {
            entries = ZipCryptoExtractor.ReadEntries(fs);
        }
        var target = entries.FirstOrDefault(e => (e.Flags & 1) != 0);
        if (target == null)
        {
            result.Message = "压缩包未加密（或未发现加密条目）";
            return result;
        }
        var aes = target.IsAes;
        var space = BuildSpace(path, opt);
        if (space.Total <= 0 || space.At(0) == null)
        {
            result.Message = "没有可用的候选密码（请检查词表 / 掩码 / 字符集 / 规则）";
            return result;
        }
        var key = RuleEngine.Key(opt);
        long resumeFrom = 0;
        if (opt.AutoSave)
        {
            var st = RecStore.Load(path, key);
            if (st != null && st.Next > 0 && st.Next < space.Total)
            {
                resumeFrom = st.Next;
                progress?.Invoke(new RecoverProgress { Tries = st.Tries, Message = $"从上次进度继续（第 {st.Next:N0} 个）" });
            }
        }
        var threads = Math.Max(1, Math.Min(64, opt.Threads));
        var sw = Stopwatch.StartNew();
        long tries = 0;
        long claimed = resumeFrom;
        var gate = new object();
        string found = null;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = cts.Token;
        const long chunk = 2048;
        var workerTasks = new List<Task>();
        for (var t = 0; t < threads; t++)
        {
            workerTasks.Add(Task.Run(() =>
            {
                try
                {
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536);
                    while (true)
                    {
                        long s0, e0;
                        lock (gate)
                        {
                            if (token.IsCancellationRequested || Volatile.Read(ref found) != null || claimed >= space.Total) break;
                            s0 = claimed;
                            e0 = Math.Min(space.Total, s0 + chunk);
                            claimed = e0;
                        }
                        long processed = 0;
                        for (var idx = s0; idx < e0; idx++)
                        {
                            if (token.IsCancellationRequested) break;
                            var pw = space.At(idx);
                            if (pw == null) break;
                            processed++;
                            var hit = aes
                                ? ZipCryptoExtractor.AesCheckPassword(fs, target, pw, opt.Oem)
                                : (ZipCryptoExtractor.CheckPassword(fs, target, pw, opt.Oem) && ZipCryptoExtractor.TryExtract(fs, target, pw, out _, out _, opt.Oem));
                            if (hit)
                            {
                                Interlocked.CompareExchange(ref found, pw, null);
                                cts.Cancel();
                                break;
                            }
                        }
                        Interlocked.Add(ref tries, processed);
                        if (token.IsCancellationRequested) break;
                    }
                }
                catch
                {
                }
            }));
        }
        var lastSave = DateTime.UtcNow;
        while (!Task.WaitAll(workerTasks.ToArray(), 250))
        {
            if (ct.IsCancellationRequested)
            {
                cts.Cancel();
                break;
            }
            var el = Math.Max(0.001, sw.Elapsed.TotalSeconds);
            var tr = Interlocked.Read(ref tries);
            progress?.Invoke(new RecoverProgress { Tries = tr, Speed = tr / el, Message = "恢复中…" });
            if (opt.AutoSave && (DateTime.UtcNow - lastSave).TotalSeconds >= 3)
            {
                lastSave = DateTime.UtcNow;
                long pos;
                lock (gate) pos = claimed;
                RecStore.Save(path, new RecoverState { Key = key, Next = pos, Tries = tr });
            }
        }
        cts.Cancel();
        var elapsed = Math.Max(0.001, sw.Elapsed.TotalSeconds);
        result.Tries = Interlocked.Read(ref tries);
        if (found != null)
        {
            RecStore.Clear(path);
            result.Found = true;
            result.Password = found;
            result.Message = $"已找到密码（{result.Tries:N0} 次，{elapsed:0.0}s，{result.Tries / elapsed:N0} 次/秒，{(aes ? "WinZip AES" : "ZipCrypto")}）";
            return result;
        }
        long finalPos;
        lock (gate) finalPos = claimed;
        if (opt.AutoSave && finalPos < space.Total)
        {
            RecStore.Save(path, new RecoverState { Key = key, Next = finalPos, Tries = result.Tries });
            result.Message = ct.IsCancellationRequested
                ? $"已停止，进度已保存（已试 {result.Tries:N0} 次，下次自动续跑）"
                : $"未找到（已试 {result.Tries:N0} 次，{elapsed:0.0}s）";
        }
        else
        {
            RecStore.Clear(path);
            result.Message = ct.IsCancellationRequested ? $"已停止（已试 {result.Tries:N0} 次）" : $"未找到（已试 {result.Tries:N0} 次，{elapsed:0.0}s）";
        }
        return result;
    }

    private static RecoverResult RecoverRar(string path, RecoverOptions opt, Action<RecoverProgress> progress, CancellationToken ct)
    {
        var result = new RecoverResult();
        var engines = new EngineLocator();
        if (string.IsNullOrEmpty(engines.SevenZip))
        {
            result.Message = "内置解压内核不可用";
            return result;
        }
        var mode = (opt.Mode ?? "dict").ToLowerInvariant();
        if (mode != "dict")
        {
            result.Message = "RAR5（AES-256 + KDF）不适合 CPU 掩码/暴力穷举，内置仅支持字典模式；高速恢复需 GPU 算法工具";
            return result;
        }
        var cands = LoadDictionary(path, opt);
        var sw = Stopwatch.StartNew();
        long tries = 0;
        foreach (var c in cands)
        {
            if (ct.IsCancellationRequested) break;
            if (sw.Elapsed.TotalSeconds > 90) break;
            tries++;
            if (TryRarPassword(engines.SevenZip, path, c, ct))
            {
                result.Found = true;
                result.Password = c;
                result.Tries = tries;
                result.Message = $"已找到密码（字典第 {tries} 个，{sw.Elapsed.TotalSeconds:0.0}s）";
                return result;
            }
            if (tries % 3 == 0) progress?.Invoke(new RecoverProgress { Tries = tries, Speed = tries / Math.Max(0.001, sw.Elapsed.TotalSeconds), Current = c, Message = $"RAR 字典尝试：{tries}/{cands.Count}" });
        }
        result.Tries = tries;
        result.Message = ct.IsCancellationRequested ? $"已停止（已试 {tries} 个）" : $"字典 {tries} 个未命中（RAR5 为 AES-256，建议 GPU 工具）";
        return result;
    }

    private static bool TryRarPassword(string sevenZip, string archive, string password, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo(sevenZip)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("t");
            psi.ArgumentList.Add("-p" + password);
            psi.ArgumentList.Add(archive);
            using var p = Process.Start(psi);
            if (p == null) return false;
            try { p.StandardInput.Close(); } catch { }
            p.WaitForExit(3500);
            if (!p.HasExited)
            {
                try { p.Kill(true); } catch { }
                return false;
            }
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
