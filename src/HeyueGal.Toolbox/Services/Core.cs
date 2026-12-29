using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace HeyueGal.Toolbox.Services;

public enum Fmt { Unknown, Zip, Gzip, Tar, Rar4, Rar5, SevenZip, Bzip2, Xz, Zstd, Lz4, Enc, Png, Jpeg, Gif, Bmp, Webp, Exe, Iso, Ole }

/// <summary>解压资源上限：防止压缩炸弹/磁盘耗尽，超出时可控终止。</summary>
public static class ExtractLimits
{
    public const int MaxEntries = 50000;                                 // 单归档最大条目数
    public const long MaxEntryUncompressed = 1024L * 1024 * 1024;         // 单条目展开上限 1 GiB
    public const long MaxTotalUncompressed = 32L * 1024 * 1024 * 1024;    // 单任务总展开上限 32 GiB
    public const long RatioCheckMinSize = 32L * 1024 * 1024;              // 仅对 >32 MiB 的条目做压缩比检查
    public const double MaxCompressionRatio = 200.0;                      // 压缩比上限
    public const int MaxLz4Block = 16 * 1024 * 1024;                      // LZ4 单块长度上限（正常 ≤4 MiB）
}

public static class Formats
{
    public static byte[] ReadHead(string path, int n)
    {
        var buf = new byte[n];
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var read = fs.Read(buf, 0, n);
        if (read == n) return buf;
        var small = new byte[read];
        Array.Copy(buf, small, read);
        return small;
    }

    public static bool IsSsef(byte[] h)
    {
        return h != null && h.Length >= 5 && h[0] == 'S' && h[1] == 'S' && h[2] == 'E' && h[3] == 'F' && h[4] == 'E';
    }

    public static Fmt Detect(byte[] h)
    {
        if (h == null || h.Length < 2) return Fmt.Unknown;
        if (IsSsef(h)) return Fmt.Enc;
        if (h.Length >= 4 && (Encoding.ASCII.GetString(h, 0, 4) == "ENC1" || Encoding.ASCII.GetString(h, 0, 4) == "ENC0")) return Fmt.Enc;
        if (h.Length >= 8 && h[0] == 0x89 && h[1] == 0x50 && h[2] == 0x4E && h[3] == 0x47 && h[4] == 0x0D && h[5] == 0x0A && h[6] == 0x1A && h[7] == 0x0A) return Fmt.Png;
        if (h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF) return Fmt.Jpeg;
        if (h.Length >= 6 && (Encoding.ASCII.GetString(h, 0, 6) == "GIF87a" || Encoding.ASCII.GetString(h, 0, 6) == "GIF89a")) return Fmt.Gif;
        if (h.Length >= 2 && h[0] == (byte)'B' && h[1] == (byte)'M') return Fmt.Bmp;
        if (h.Length >= 12 && Encoding.ASCII.GetString(h, 0, 4) == "RIFF" && Encoding.ASCII.GetString(h, 8, 4) == "WEBP") return Fmt.Webp;
        if (h.Length >= 8 && h[0] == 0xD0 && h[1] == 0xCF && h[2] == 0x11 && h[3] == 0xE0 && h[4] == 0xA1 && h[5] == 0xB1 && h[6] == 0x1A && h[7] == 0xE1) return Fmt.Ole;
        if (h.Length >= 4 && h[0] == (byte)'P' && h[1] == (byte)'K' && (h[2] == 3 || h[2] == 5) && (h[3] == 4 || h[3] == 6)) return Fmt.Zip;
        if (h.Length >= 8 && Encoding.ASCII.GetString(h, 0, 6) == "Rar!\x1A\x07")
        {
            return h[6] == 1 ? Fmt.Rar5 : Fmt.Rar4;
        }
        if (h.Length >= 4 && h[0] == 0x37 && h[1] == 0x7A && h[2] == 0xBC && h[3] == 0xAF) return Fmt.SevenZip;
        if (h[0] == 0x1F && h[1] == 0x8B) return Fmt.Gzip;
        if (h.Length >= 3 && h[0] == (byte)'B' && h[1] == (byte)'Z' && h[2] == (byte)'h') return Fmt.Bzip2;
        if (h.Length >= 6 && h[0] == 0xFD && h[1] == 0x37 && h[2] == 0x7A && h[3] == 0x58 && h[4] == 0x5A && h[5] == 0x00) return Fmt.Xz;
        if (h.Length >= 4 && h[0] == 0x28 && h[1] == 0xB5 && h[2] == 0x2F && h[3] == 0xFD) return Fmt.Zstd;
        if (h.Length >= 4 && h[0] == 0x04 && h[1] == 0x22 && h[2] == 0x4D && h[3] == 0x18) return Fmt.Lz4;
        if (h.Length >= 262 && Encoding.ASCII.GetString(h, 257, 5) == "ustar") return Fmt.Tar;
        if (h[0] == (byte)'M' && h[1] == (byte)'Z') return Fmt.Exe;
        return Fmt.Unknown;
    }

    public static bool IsArchive(Fmt f) => f is Fmt.Zip or Fmt.Gzip or Fmt.Tar or Fmt.Rar4 or Fmt.Rar5 or Fmt.SevenZip or Fmt.Bzip2 or Fmt.Xz or Fmt.Zstd or Fmt.Lz4 or Fmt.Enc or Fmt.Ole;

    public static bool IsImage(Fmt f) => f is Fmt.Png or Fmt.Jpeg or Fmt.Gif or Fmt.Bmp or Fmt.Webp;

    public static string Label(Fmt f) => f switch
    {
        Fmt.Zip => "ZIP",
        Fmt.Gzip => "GZIP",
        Fmt.Tar => "TAR",
        Fmt.Rar4 => "RAR4",
        Fmt.Rar5 => "RAR5",
        Fmt.SevenZip => "7z",
        Fmt.Bzip2 => "BZIP2",
        Fmt.Xz => "XZ",
        Fmt.Zstd => "ZSTD",
        Fmt.Lz4 => "LZ4",
        Fmt.Enc => "ENC",
        Fmt.Png => "PNG",
        Fmt.Jpeg => "JPEG",
        Fmt.Gif => "GIF",
        Fmt.Bmp => "BMP",
        Fmt.Webp => "WEBP",
        Fmt.Exe => "PE 可执行",
        Fmt.Ole => "OLE 复合文档",
        Fmt.Iso => "ISO",
        _ => "未知"
    };

    public static string[] ExpectedExt(Fmt f) => f switch
    {
        Fmt.Zip => new[] { ".zip", ".docx", ".xlsx", ".pptx", ".apk", ".jar", ".cbz", ".001" },
        Fmt.Gzip => new[] { ".gz", ".tgz" },
        Fmt.Tar => new[] { ".tar" },
        Fmt.Rar4 or Fmt.Rar5 => new[] { ".rar", ".001" },
        Fmt.SevenZip => new[] { ".7z", ".001" },
        Fmt.Bzip2 => new[] { ".bz2", ".tbz2" },
        Fmt.Xz => new[] { ".xz", ".txz" },
        Fmt.Zstd => new[] { ".zst", ".zstd" },
        Fmt.Lz4 => new[] { ".lz4" },
        Fmt.Enc => new[] { ".enc" },
        Fmt.Png => new[] { ".png" },
        Fmt.Jpeg => new[] { ".jpg", ".jpeg" },
        Fmt.Gif => new[] { ".gif" },
        Fmt.Bmp => new[] { ".bmp" },
        Fmt.Webp => new[] { ".webp" },
        Fmt.Exe => new[] { ".exe" },
        Fmt.Ole => new[] { ".ppt", ".doc", ".xls", ".msi" },
        _ => Array.Empty<string>()
    };

    public static double Entropy(byte[] data)
    {
        if (data == null || data.Length == 0) return 0;
        var counts = new long[256];
        foreach (var b in data) counts[b]++;
        double e = 0;
        var total = (double)data.Length;
        foreach (var c in counts)
        {
            if (c == 0) continue;
            var p = c / total;
            e -= p * Math.Log2(p);
        }
        return e;
    }

    public static long FindTrailingZip(string path, out long start)
    {
        start = -1;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var len = fs.Length;
            if (len < 22) return -1;
            var window = (int)Math.Min(65557, len);
            var buf = new byte[window];
            fs.Seek(len - window, SeekOrigin.Begin);
            var read = fs.Read(buf, 0, window);
            var eocd = -1;
            for (var i = read - 22; i >= 0; i--)
            {
                if (buf[i] == 0x50 && buf[i + 1] == 0x4B && buf[i + 2] == 0x05 && buf[i + 3] == 0x06)
                {
                    eocd = i;
                    break;
                }
            }
            if (eocd < 0) return -1;
            var eocdAbs = len - window + eocd;
            var cdSize = BitConverter.ToUInt32(buf, eocd + 12);
            var cdOffset = BitConverter.ToUInt32(buf, eocd + 16);
            var candidate = eocdAbs - cdSize - cdOffset;
            if (candidate > 0 && candidate < len - 4)
            {
                fs.Seek(candidate, SeekOrigin.Begin);
                var sig = new byte[4];
                if (fs.Read(sig, 0, 4) == 4 && sig[0] == 0x50 && sig[1] == 0x4B && sig[2] == 0x03 && sig[3] == 0x04)
                {
                    if (ZipOpensAt(fs, candidate))
                    {
                        start = candidate;
                        return eocdAbs;
                    }
                }
            }
            var cdStart = eocdAbs - cdSize;
            var scanLen = (int)Math.Min(cdStart, 4 * 1024 * 1024);
            if (scanLen > 4)
            {
                var scan = new byte[scanLen];
                fs.Seek(cdStart - scanLen, SeekOrigin.Begin);
                fs.ReadExactly(scan, 0, scanLen);
                for (var i = scanLen - 4; i >= 0; i--)
                {
                    if (scan[i] == 0x50 && scan[i + 1] == 0x4B && scan[i + 2] == 0x03 && scan[i + 3] == 0x04)
                    {
                        var abs = cdStart - scanLen + i;
                        if (abs > 0 && ZipOpensAt(fs, abs))
                        {
                            start = abs;
                            return eocdAbs;
                        }
                        break;
                    }
                }
            }
            return -1;
        }
        catch
        {
            return -1;
        }
    }

    private static bool ZipOpensAt(FileStream fs, long offset)
    {
        try
        {
            var remaining = fs.Length - offset;
            if (remaining < 30) return false;
            using var sub = new SubStream(fs, offset, remaining);
            using var zip = new ZipArchive(sub, ZipArchiveMode.Read, true);
            return zip.Entries.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    public static string CarveTrailingZip(string src, long start)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "heyue_carve_" + Guid.NewGuid().ToString("N") + ".zip");
        using (var fs = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var outFs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        {
            fs.Seek(start, SeekOrigin.Begin);
            fs.CopyTo(outFs);
        }
        return tmp;
    }

    public static bool HasEmbeddedArchive(string path, out string inner)
    {
        inner = "";
        try
        {
            var len = (int)Math.Min(new FileInfo(path).Length, 64 * 1024 * 1024);
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buf = new byte[len];
            fs.ReadExactly(buf, 0, len);
            var rar = IndexOf(buf, Encoding.ASCII.GetBytes("Rar!\x1A\x07"), 2);
            var zip = IndexOf(buf, new byte[] { 0x50, 0x4B, 0x03, 0x04 }, 2);
            var seven = IndexOf(buf, new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C }, 2);
            var best = -1;
            if (rar >= 0) { best = rar; inner = "RAR"; }
            if (zip >= 0 && (best < 0 || zip < best)) { best = zip; inner = "ZIP"; }
            if (seven >= 0 && (best < 0 || seven < best)) { best = seven; inner = "7z"; }
            return best >= 0;
        }
        catch
        {
            return false;
        }
    }

    public static string FindEmbeddedZip(string path)
    {
        try
        {
            var len = (int)Math.Min(new FileInfo(path).Length, 64 * 1024 * 1024);
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buf = new byte[len];
            fs.ReadExactly(buf, 0, len);
            var pos = 0;
            while (true)
            {
                var i = IndexOf(buf, new byte[] { 0x50, 0x4B, 0x03, 0x04 }, pos);
                if (i < 0) return null;
                pos = i + 1;
                try
                {
                    using var ms = new MemoryStream(buf, i, len - i, false);
                    using var zip = new ZipArchive(ms, ZipArchiveMode.Read, true);
                    if (zip.Entries.Count == 0) continue;
                    if (!zip.Entries.Any(e => e.Name.Length > 0)) continue;
                    var tmp = Path.Combine(Path.GetTempPath(), "heyue_ole_" + Guid.NewGuid().ToString("N") + ".zip");
                    using (var outFs = File.Create(tmp))
                    {
                        fs.Seek(i, SeekOrigin.Begin);
                        fs.CopyTo(outFs);
                    }
                    return tmp;
                }
                catch
                {
                }
            }
        }
        catch
        {
            return null;
        }
    }

    public static int IndexOf(byte[] hay, byte[] needle, int from)
    {
        for (var i = Math.Max(0, from); i <= hay.Length - needle.Length; i++)
        {
            var ok = true;
            for (var j = 0; j < needle.Length; j++)
            {
                if (hay[i + j] != needle[j]) { ok = false; break; }
            }
            if (ok) return i;
        }
        return -1;
    }

    public static string HexLine(byte[] data, int offset, int count)
    {
        var sb = new StringBuilder();
        var n = Math.Min(count, data.Length - offset);
        if (n <= 0) return "";
        for (var i = 0; i < n && i < 16; i++) sb.Append(data[offset + i].ToString("X2") + " ");
        return sb.ToString().TrimEnd();
    }

    public static string HexDumpRange(string path, long offset, int count, out long total)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        total = fs.Length;
        if (offset < 0) offset = 0;
        if (offset > total) offset = total;
        var take = (int)Math.Min(count, total - offset);
        var data = new byte[take];
        fs.Seek(offset, SeekOrigin.Begin);
        var read = fs.Read(data, 0, take);
        if (read < take) Array.Resize(ref data, read);
        var sb = new StringBuilder();
        for (var i = 0; i < data.Length; i += 16)
        {
            var chunk = Math.Min(16, data.Length - i);
            sb.Append((offset + i).ToString("X8"));
            sb.Append("  ");
            for (var j = 0; j < 16; j++)
            {
                if (j < chunk) sb.Append(data[i + j].ToString("X2") + " ");
                else sb.Append("   ");
                if (j == 7) sb.Append(' ');
            }
            sb.Append(" |");
            for (var j = 0; j < chunk; j++)
            {
                var b = data[i + j];
                sb.Append(b >= 32 && b < 127 ? (char)b : '.');
            }
            sb.Append("|\n");
        }
        return sb.ToString();
    }

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0") + " KB";
        if (bytes < 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024.0).ToString("0.0") + " MB";
        return (bytes / 1024.0 / 1024.0 / 1024.0).ToString("0.00") + " GB";
    }
}

internal sealed class SubStream : Stream
{
    private readonly Stream _base;
    private readonly long _start;
    private long _pos;
    private readonly long _len;

    public SubStream(Stream baseStream, long start, long len)
    {
        _base = baseStream;
        _start = start;
        _len = len;
        _base.Seek(_start, SeekOrigin.Begin);
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _len;
    public override long Position { get => _pos; set => Seek(value, SeekOrigin.Begin); }
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin)
    {
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _pos + offset,
            SeekOrigin.End => _len + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        _pos = Math.Max(0, Math.Min(_len, target));
        _base.Seek(_start + _pos, SeekOrigin.Begin);
        return _pos;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var remain = _len - _pos;
        if (remain <= 0) return 0;
        var toRead = (int)Math.Min(count, remain);
        var n = _base.Read(buffer, offset, toRead);
        _pos += n;
        return n;
    }
}

public static class PasswordGuesser
{
    public static List<string> FromText(string text)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(text)) return result;
        var m = Regex.Match(text, @"(?:解压码|解压密码|密码|提取码|口令|pass(?:word)?|pwd)\s*([^\s】\]\)）】,，;；=]+)", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            var raw = m.Groups[1].Value.Trim();
            const string lead = "@#-_=:.：";
            AddVariant(result, raw.TrimStart('@', '#', '-', '_', '=', ':', '：', '.'));
            AddVariant(result, Regex.Replace(raw, @"\.[A-Za-z0-9]{1,6}$", "").TrimStart('@', '#', '-', '_', '=', ':', '：', '.'));
            AddVariant(result, raw);
            AddVariant(result, Regex.Replace(raw, @"\.[A-Za-z0-9]{1,6}$", ""));
        }
        return result;
    }

    private static void AddVariant(List<string> list, string v)
    {
        if (string.IsNullOrEmpty(v)) return;
        if (!list.Contains(v)) list.Add(v);
    }

    public static List<string> FromAsciiTokens(string raw)
    {
        var list = new List<string>();
        if (string.IsNullOrEmpty(raw)) return list;
        foreach (Match m in Regex.Matches(raw, @"[A-Za-z0-9@#!\+=\-_\.\$\^&~]{4,}"))
        {
            var t = m.Value.Trim('.');
            if (t.Length < 4) continue;
            var stripped = Regex.Replace(t, @"\.(txt|zip|rar|7z|jpg|png|enc|bin|exe|dat)$", "", RegexOptions.IgnoreCase);
            if (stripped != t && stripped.Length >= 3 && !list.Contains(stripped)) list.Add(stripped);
            if (!list.Contains(t)) list.Add(t);
        }
        return list;
    }

    public static List<string> FromFileName(string path)
    {
        var list = new List<string>();
        var name = Path.GetFileName(path);
        foreach (var c in FromText(name))
        {
            if (!list.Contains(c)) list.Add(c);
        }
        return list;
    }
}

public static class Crc32
{
    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[i] = c;
        }
        return t;
    }

    public static uint Compute(byte[] data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in data) c = Table[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
}

public sealed class ZipCrypto
{
    private uint _k0 = 0x12345678;
    private uint _k1 = 0x23456789;
    private uint _k2 = 0x34567890;

    public ZipCrypto(string password) : this(Encoding.UTF8.GetBytes(password))
    {
    }

    public ZipCrypto(byte[] passwordBytes)
    {
        foreach (var ch in passwordBytes) Update(ch);
    }

    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[i] = c;
        }
        return t;
    }

    private void Update(byte c)
    {
        _k0 = Table[(_k0 ^ c) & 0xFF] ^ (_k0 >> 8);
        _k1 = (_k1 + (_k0 & 0xFF)) * 134775813u + 1;
        _k2 = Table[(_k2 ^ (byte)(_k1 >> 24)) & 0xFF] ^ (_k2 >> 8);
    }

    public byte DecryptByte(byte c)
    {
        var temp = (_k2 | 2) & 0xFFFF;
        var p = (byte)(c ^ ((temp * (temp ^ 1)) >> 8));
        Update(p);
        return p;
    }

    public byte[] Decrypt(byte[] data)
    {
        var result = new byte[data.Length];
        for (var i = 0; i < data.Length; i++) result[i] = DecryptByte(data[i]);
        return result;
    }
}

public sealed class ZipEntryInfo
{
    public string Name = "";
    public string RawName = "";
    public int Flags;
    public int Method;
    public uint Crc;
    public byte TimeCheck;
    public bool IsAes;
    public int AesStrength;
    public int AesRawMethod;
    public long CompSize;
    public long UncompSize;
    public long LocalOffset;
    public long DataOffset;
}

public static class ZipCryptoExtractor
{
    static ZipCryptoExtractor()
    {
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { }
    }

    public static byte[] PasswordBytes(string password, bool oem)
    {
        if (!oem) return Encoding.UTF8.GetBytes(password);
        try { return Encoding.GetEncoding(936).GetBytes(password); } catch { return Encoding.UTF8.GetBytes(password); }
    }

    public static string DecodeName(byte[] raw, int flags)
    {
        if ((flags & 0x800) != 0)
        {
            return Encoding.UTF8.GetString(raw);
        }
        try
        {
            var strict = new UTF8Encoding(false, true);
            return strict.GetString(raw);
        }
        catch
        {
            try { return Encoding.GetEncoding(936).GetString(raw); } catch { return Encoding.UTF8.GetString(raw); }
        }
    }
    public static List<ZipEntryInfo> ReadEntries(Stream fs)
    {
        var list = new List<ZipEntryInfo>();
        fs.Seek(0, SeekOrigin.Begin);
        var len = fs.Length;
        var tailLen = (int)Math.Min(65557, len);
        var tail = new byte[tailLen];
        fs.Seek(len - tailLen, SeekOrigin.Begin);
        fs.ReadExactly(tail, 0, tailLen);
        var eocd = -1;
        for (var i = tailLen - 22; i >= 0; i--)
        {
            if (tail[i] == 0x50 && tail[i + 1] == 0x4B && tail[i + 2] == 0x05 && tail[i + 3] == 0x06) { eocd = i; break; }
        }
        if (eocd < 0) return list;
        var eocdAbs = len - tailLen + eocd;
        long count = BitConverter.ToUInt16(tail, eocd + 10);
        long cdSize = BitConverter.ToUInt32(tail, eocd + 12);
        long cdOffset = BitConverter.ToUInt32(tail, eocd + 16);
        // ZIP64：EOCD 字段为哨兵时，读取位于 EOCD 前 20 字节的 ZIP64 locator，再定位 ZIP64 EOCD 记录
        if (eocd >= 20 && tail[eocd - 20] == 0x50 && tail[eocd - 19] == 0x4B && tail[eocd - 18] == 0x06 && tail[eocd - 17] == 0x07)
        {
            var z64Off = BitConverter.ToInt64(tail, eocd - 20 + 8);
            if (z64Off > 0 && z64Off + 56 <= len)
            {
                fs.Seek(z64Off, SeekOrigin.Begin);
                var z64 = new byte[56];
                if (fs.Read(z64, 0, 56) == 56 &&
                    z64[0] == 0x50 && z64[1] == 0x4B && z64[2] == 0x06 && z64[3] == 0x06)
                {
                    var z64Count = BitConverter.ToInt64(z64, 32);
                    var z64CdSize = BitConverter.ToInt64(z64, 40);
                    var z64CdOffset = BitConverter.ToInt64(z64, 48);
                    if (z64Count > 0) count = z64Count;
                    if (z64CdSize > 0 && z64CdOffset >= 0) { cdSize = z64CdSize; cdOffset = z64CdOffset; }
                }
            }
        }
        if (cdOffset < 0 || cdSize <= 0) return list;
        // 若偏移不可信（数据前有前缀），按 EOCD 位置反推 CD 起点
        if (cdOffset + cdSize > len) cdOffset = eocdAbs - cdSize;
        if (cdOffset < 0 || cdOffset >= len) return list;
        if (cdSize > len - cdOffset) cdSize = len - cdOffset;
        if (cdSize > int.MaxValue) return list;
        fs.Seek(cdOffset, SeekOrigin.Begin);
        var cd = new byte[(int)cdSize];
        fs.ReadExactly(cd, 0, (int)cdSize);
        var pos = 0;
        for (long n = 0; n < count && pos + 46 <= cd.Length; n++)
        {
            if (cd[pos] != 0x50 || cd[pos + 1] != 0x4B || cd[pos + 2] != 0x01 || cd[pos + 3] != 0x02) break;
            var e = new ZipEntryInfo
            {
                Flags = BitConverter.ToUInt16(cd, pos + 8),
                Method = BitConverter.ToUInt16(cd, pos + 10),
                Crc = BitConverter.ToUInt32(cd, pos + 16),
                CompSize = BitConverter.ToUInt32(cd, pos + 20),
                UncompSize = BitConverter.ToUInt32(cd, pos + 24),
                LocalOffset = BitConverter.ToUInt32(cd, pos + 42),
                TimeCheck = (byte)(BitConverter.ToUInt16(cd, pos + 12) >> 8)
            };
            var nameLen = BitConverter.ToUInt16(cd, pos + 28);
            var extraLen = BitConverter.ToUInt16(cd, pos + 30);
            var commentLen = BitConverter.ToUInt16(cd, pos + 32);
            if (pos + 46 + nameLen > cd.Length) break;
            var rawName = new byte[nameLen];
            Array.Copy(cd, pos + 46, rawName, 0, nameLen);
            e.Name = DecodeName(rawName, e.Flags);
            e.RawName = Encoding.Latin1.GetString(rawName);
            // ZIP64 extra（0x0001）：按规范顺序仅包含「值为 0xFFFFFFFF 的字段」的 8 字节值
            if (extraLen >= 4 && pos + 46 + nameLen + extraLen <= cd.Length)
            {
                ReadZip64Extra(cd, pos + 46 + nameLen, extraLen, e);
            }
            pos += 46 + nameLen + extraLen + commentLen;

            var lh = new byte[30];
            fs.Seek(e.LocalOffset, SeekOrigin.Begin);
            if (fs.Read(lh, 0, 30) < 30) continue;
            var lName = BitConverter.ToUInt16(lh, 26);
            var lExtra = BitConverter.ToUInt16(lh, 28);
            e.DataOffset = e.LocalOffset + 30 + lName + lExtra;
            if (e.Method == 99)
            {
                var ex = new byte[lExtra];
                fs.Seek(e.LocalOffset + 30 + lName, SeekOrigin.Begin);
                fs.Read(ex, 0, lExtra);
                var p2 = 0;
                while (p2 + 4 <= ex.Length)
                {
                    var id = BitConverter.ToUInt16(ex, p2);
                    var sz = BitConverter.ToUInt16(ex, p2 + 2);
                    if (p2 + 4 + sz > ex.Length) break;
                    if (id == 0x9901 && sz >= 7)
                    {
                        e.IsAes = true;
                        e.AesStrength = ex[p2 + 4 + 4];
                        e.AesRawMethod = BitConverter.ToUInt16(ex, p2 + 4 + 5);
                        break;
                    }
                    p2 += 4 + sz;
                }
            }
            list.Add(e);
        }
        return list;
    }

    /// <summary>解析中央目录条目 extra 中的 ZIP64 扩展（0x0001），提升 UncompSize/CompSize/LocalOffset。</summary>
    private static void ReadZip64Extra(byte[] cd, int off, int extraLen, ZipEntryInfo e)
    {
        var p = off;
        var end = off + extraLen;
        while (p + 4 <= end)
        {
            var id = BitConverter.ToUInt16(cd, p);
            var sz = BitConverter.ToUInt16(cd, p + 2);
            if (p + 4 + sz > end) break;
            if (id == 0x0001)
            {
                var q = p + 4;
                var qe = q + sz;
                if (e.UncompSize == 0xFFFFFFFF && q + 8 <= qe) { e.UncompSize = (long)BitConverter.ToUInt64(cd, q); q += 8; }
                if (e.CompSize == 0xFFFFFFFF && q + 8 <= qe) { e.CompSize = (long)BitConverter.ToUInt64(cd, q); q += 8; }
                if (e.LocalOffset == 0xFFFFFFFF && q + 8 <= qe) { e.LocalOffset = (long)BitConverter.ToUInt64(cd, q); q += 8; }
                break;
            }
            p += 4 + sz;
        }
    }

    public static bool CheckPassword(Stream fs, ZipEntryInfo e, string password, bool oem = false)
    {
        try
        {
            fs.Seek(e.DataOffset, SeekOrigin.Begin);
            var buf = new byte[12];
            if (fs.Read(buf, 0, 12) < 12) return false;
            var zc = new ZipCrypto(PasswordBytes(password, oem));
            var d = zc.Decrypt(buf);
            var check = (e.Flags & 8) != 0 ? e.TimeCheck : (byte)(e.Crc >> 24);
            return d[11] == check;
        }
        catch
        {
            return false;
        }
    }

    public static bool AesCheckPassword(Stream fs, ZipEntryInfo e, string password, bool oem = false)
    {
        try
        {
            var saltLen = 8 + 4 * (Math.Max(1, Math.Min(3, e.AesStrength)) - 1);
            fs.Seek(e.DataOffset, SeekOrigin.Begin);
            var salt = new byte[saltLen + 2];
            if (fs.Read(salt, 0, salt.Length) < salt.Length) return false;
            var keyLen = 16 + 8 * (Math.Max(1, Math.Min(3, e.AesStrength)) - 1);
            var derived = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(
                PasswordBytes(password, oem), salt.AsSpan(0, saltLen).ToArray(), 1000,
                System.Security.Cryptography.HashAlgorithmName.SHA1, keyLen * 2 + 2);
            if (derived[keyLen * 2] != salt[saltLen] || derived[keyLen * 2 + 1] != salt[saltLen + 1]) return false;
            var dataLen = e.CompSize - saltLen - 2 - 10;
            if (dataLen < 0) return false;
            var enc = new byte[dataLen];
            if (fs.Read(enc, 0, enc.Length) < enc.Length) return false;
            var mac = new byte[10];
            if (fs.Read(mac, 0, 10) < 10) return false;
            var authKey = derived.AsSpan(keyLen, keyLen).ToArray();
            using var hmac = new System.Security.Cryptography.HMACSHA1(authKey);
            var calc = hmac.ComputeHash(enc);
            for (var i = 0; i < 10; i++)
            {
                if (calc[i] != mac[i]) return false;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>WinZip AES 解密（AE-1/AE-2）：PBKDF2-SHA1 派生密钥→AES-CTR 解密→HMAC-SHA1 校验→原始压缩方法还原。</summary>
    public static bool TryExtractAes(Stream fs, ZipEntryInfo e, string password, out byte[] plain, out string error, bool oem = false)
    {
        plain = null;
        error = "";
        try
        {
            if (!e.IsAes) { error = "不是 WinZip AES 条目"; return false; }
            var strength = Math.Max(1, Math.Min(3, e.AesStrength));
            var saltLen = 8 + 4 * (strength - 1);
            var keyLen = 16 + 8 * (strength - 1);
            fs.Seek(e.DataOffset, SeekOrigin.Begin);
            var header = new byte[saltLen + 2];
            if (fs.Read(header, 0, header.Length) < header.Length) { error = "数据过短"; return false; }
            var salt = new byte[saltLen];
            Array.Copy(header, 0, salt, 0, saltLen);
            var derived = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(
                PasswordBytes(password, oem), salt, 1000,
                System.Security.Cryptography.HashAlgorithmName.SHA1, keyLen * 2 + 2);
            if (derived[keyLen * 2] != header[saltLen] || derived[keyLen * 2 + 1] != header[saltLen + 1])
            {
                error = "密码错误";
                return false;
            }
            var dataLen = e.CompSize - saltLen - 2 - 10;
            if (dataLen < 0) { error = "数据长度异常"; return false; }
            var enc = new byte[dataLen];
            if (fs.Read(enc, 0, enc.Length) < enc.Length) { error = "数据不完整"; return false; }
            var mac = new byte[10];
            if (fs.Read(mac, 0, mac.Length) < mac.Length) { error = "数据不完整"; return false; }
            var aesKey = derived.AsSpan(0, keyLen).ToArray();
            var authKey = derived.AsSpan(keyLen, keyLen).ToArray();
            var calc = System.Security.Cryptography.HMACSHA1.HashData(authKey, enc);
            for (var i = 0; i < 10; i++)
            {
                if (calc[i] != mac[i]) { error = "HMAC 校验失败（密码错误或数据损坏）"; return false; }
            }
            // AES-CTR：计数器为 little-endian（从 1 开始）——已用 7z 样本反推确认：block = 01 00 00 ... 00
            var counter = new byte[16];
            counter[0] = 1;
            using var aes = System.Security.Cryptography.Aes.Create();
            aes.KeySize = keyLen * 8;
            aes.Mode = System.Security.Cryptography.CipherMode.ECB;
            aes.Padding = System.Security.Cryptography.PaddingMode.None;
            aes.Key = aesKey;
            // 注意：CTR 模式的密钥流是 AES_Encrypt(key, counter)，必须用 CreateEncryptor
            using var enc2 = aes.CreateEncryptor();
            var comp = new byte[dataLen];
            var ks = new byte[16];
            var blk = new byte[16];
            for (var off = 0; off < dataLen; off += 16)
            {
                Array.Copy(counter, ks, 16);
                var n = Math.Min(16, dataLen - off);
                enc2.TransformBlock(counter, 0, 16, blk, 0);
                for (var j = 0; j < n; j++) comp[off + j] = (byte)(enc[off + j] ^ blk[j]);
                for (var k = 0; k < 16; k++)
                {
                    if (++counter[k] != 0) break;
                }
            }
            // 原始压缩方法还原：0x9901 的 method 字段（0=Store, 8=Deflate）优先；
            // 部分写入器（如 7z）把该字段写 0 表示「沿用外层的压缩方法」，此时取主方法字段；
            // 只有主方法为 99（AES）且 0x9901 为 0 时才无法判定。
            var rawMethod = e.AesRawMethod != 0 ? e.AesRawMethod : (e.Method != 99 ? e.Method : 0);
            byte[] payload;
            if (rawMethod == 0) payload = comp;
            else if (rawMethod == 8)
            {
                using var ms = new MemoryStream(comp);
                payload = InflateBounded(ms, ExtractLimits.MaxEntryUncompressed);
            }
            else { error = "不支持的压缩方式 " + rawMethod; return false; }
            // WinZip AES 规范允许用 HMAC 取代 CRC（7z 等写入器把 CRC 写 0），CRC 非 0 时才校验
            if (payload.Length != e.UncompSize) { error = "长度校验失败"; return false; }
            if (e.Crc != 0 && Crc32.Compute(payload) != e.Crc) { error = "CRC 校验失败"; return false; }
            plain = payload;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static byte[] ReadEntryData(Stream fs, ZipEntryInfo e)
    {
        fs.Seek(e.DataOffset, SeekOrigin.Begin);
        var comp = new byte[e.CompSize];
        fs.ReadExactly(comp, 0, comp.Length);
        if (e.Method == 0) return comp;
        if (e.Method == 8)
        {
            using var ms = new MemoryStream(comp);
            return InflateBounded(ms, ExtractLimits.MaxEntryUncompressed);
        }
        throw new Exception("不支持的压缩方式 " + e.Method);
    }

    /// <summary>有界 Deflate 解压：超过上限立即抛错，避免恶意/畸形数据无限膨胀占用内存。</summary>
    public static byte[] InflateBounded(Stream compressed, long maxOut)
    {
        using var ds = new DeflateStream(compressed, CompressionMode.Decompress);
        using var outMs = new MemoryStream();
        var buf = new byte[81920];
        long total = 0;
        int n;
        while ((n = ds.Read(buf, 0, buf.Length)) > 0)
        {
            total += n;
            if (total > maxOut) throw new InvalidDataException("解压数据超过单条目大小上限（" + Formats.FormatSize(maxOut) + "）");
            outMs.Write(buf, 0, n);
        }
        return outMs.ToArray();
    }

    public static bool TryExtract(Stream fs, ZipEntryInfo e, string password, out byte[] plain, out string error, bool oem = false)
    {
        plain = null;
        error = "";
        try
        {
            fs.Seek(e.DataOffset, SeekOrigin.Begin);
            var comp = new byte[e.CompSize];
            fs.ReadExactly(comp, 0, comp.Length);
            var zc = new ZipCrypto(PasswordBytes(password, oem));
            var decrypted = zc.Decrypt(comp);
            if (decrypted.Length < 12) { error = "数据过短"; return false; }
            // 数据描述符条目（Flags&8）：本地头 CRC 为 0，首字节校验值改用 DOS 时间高字节（TimeCheck），
            // 最终仍以解压后 CRC32 与 CD 中的 UncompSize/CRC 双重确认。
            var check = (e.Flags & 0x8) != 0 ? e.TimeCheck : (byte)(e.Crc >> 24);
            if (decrypted[11] != check)
            {
                error = "密码错误";
                return false;
            }
            byte[] payload;
            if (e.Method == 0)
            {
                payload = new byte[decrypted.Length - 12];
                Array.Copy(decrypted, 12, payload, 0, payload.Length);
            }
            else if (e.Method == 8)
            {
                using var ms = new MemoryStream(decrypted, 12, decrypted.Length - 12);
                payload = InflateBounded(ms, ExtractLimits.MaxEntryUncompressed);
            }
            else
            {
                error = "不支持的压缩方式 " + e.Method;
                return false;
            }
            if (payload.Length != e.UncompSize) { error = "长度校验失败"; return false; }
            if (Crc32.Compute(payload) != e.Crc) { error = "CRC 校验失败"; return false; }
            plain = payload;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}

public static class Lz4
{
    public static byte[] DecompressFrame(Stream input)
    {
        var output = new MemoryStream();
        var magic = ReadUInt32(input);
        if (magic != 0x184D2204) throw new InvalidDataException("不是 LZ4 帧格式");
        var flg = input.ReadByte();
        var bd = input.ReadByte();
        var hasContentSize = (flg & 0x08) != 0;
        var hasDictId = (flg & 0x01) != 0;
        var hasBlockChecksum = (flg & 0x10) != 0;
        var hasContentChecksum = (flg & 0x04) != 0;
        if (hasContentSize)
        {
            var sizeBytes = new byte[8];
            input.ReadExactly(sizeBytes, 0, 8);
        }
        if (hasDictId)
        {
            var dictBytes = new byte[4];
            input.ReadExactly(dictBytes, 0, 4);
        }
        var hc = input.ReadByte();
        var compressedBlock = new MemoryStream();
        while (true)
        {
            var blockHeader = ReadUInt32(input);
            if (blockHeader == 0xFFFFFFFF) throw new InvalidDataException("不支持的 LZ4 独立块");
            if (blockHeader == 0) break;
            var uncompressed = (blockHeader & 0x80000000) != 0;
            var blockSize = (int)(blockHeader & 0x7FFFFFFF);
            if (blockSize <= 0 || blockSize > ExtractLimits.MaxLz4Block) throw new InvalidDataException("LZ4 数据块长度异常");
            var block = new byte[blockSize];
            input.ReadExactly(block, 0, blockSize);
            byte[] decoded;
            if (uncompressed)
            {
                decoded = block;
            }
            else
            {
                decoded = DecompressBlock(block, blockSize);
            }
            output.Write(decoded, 0, decoded.Length);
            if (output.Length > ExtractLimits.MaxEntryUncompressed) throw new InvalidDataException("LZ4 解压数据超过大小上限");
            if (hasBlockChecksum)
            {
                var bc = new byte[4];
                input.ReadExactly(bc, 0, 4);
                var expected = BitConverter.ToUInt32(bc, 0);
                var actual = XxHash32(decoded, 0, decoded.Length);
                if (expected != actual)
                    throw new InvalidDataException($"LZ4 块校验和不匹配（期望 {expected:X8}，实际 {actual:X8}）");
            }
        }
        var all = output.ToArray();
        if (hasContentChecksum)
        {
            var cc = new byte[4];
            input.ReadExactly(cc, 0, 4);
            var expected = BitConverter.ToUInt32(cc, 0);
            var actual = XxHash32(all, 0, all.Length);
            if (expected != actual)
                throw new InvalidDataException($"LZ4 内容校验和不匹配（期望 {expected:X8}，实际 {actual:X8}）");
        }
        return all;
    }

    /// <summary>xxHash32（LZ4 帧校验和标准算法）。</summary>
    private static uint XxHash32(byte[] data, int offset, int len)
    {
        const uint P1 = 0x9E3779B1, P2 = 0x85EBCA77, P3 = 0xC2B2AE3D, P4 = 0x27D4EB2F, P5 = 0x165667B1;
        uint Rotl(uint x, int r) => (x << r) | (x >> (32 - r));
        var i = offset;
        var end = offset + len;
        uint h;
        if (len >= 16)
        {
            uint v1 = unchecked(P1 + P2), v2 = P2, v3 = 0, v4 = unchecked(0 - P1);
            var limit = end - 16;
            while (i <= limit)
            {
                v1 = unchecked(Rotl(v1 + BitConverter.ToUInt32(data, i) * P2, 13) * P1); i += 4;
                v2 = unchecked(Rotl(v2 + BitConverter.ToUInt32(data, i) * P2, 13) * P1); i += 4;
                v3 = unchecked(Rotl(v3 + BitConverter.ToUInt32(data, i) * P2, 13) * P1); i += 4;
                v4 = unchecked(Rotl(v4 + BitConverter.ToUInt32(data, i) * P2, 13) * P1); i += 4;
            }
            h = unchecked(Rotl(v1, 1) + Rotl(v2, 7) + Rotl(v3, 12) + Rotl(v4, 18));
        }
        else
        {
            h = P5;
        }
        h = unchecked(h + (uint)len);
        while (i + 4 <= end)
        {
            h = unchecked(Rotl(h + BitConverter.ToUInt32(data, i) * P3, 17) * P4);
            i += 4;
        }
        while (i < end)
        {
            h = unchecked(Rotl(h + data[i] * P5, 11) * P1);
            i++;
        }
        h ^= h >> 15; h = unchecked(h * P2);
        h ^= h >> 13; h = unchecked(h * P3);
        h ^= h >> 16;
        return h;
    }

    public static byte[] DecompressBlock(byte[] src, int srcLen)
    {
        var result = new List<byte>(srcLen * 4);
        var ip = 0;
        while (ip < srcLen)
        {
            if (result.Count > ExtractLimits.MaxEntryUncompressed) throw new InvalidDataException("LZ4 解压数据超过大小上限");
            var token = src[ip++];
            var litLen = token >> 4;
            if (litLen == 15)
            {
                int b;
                do
                {
                    b = src[ip++];
                    litLen += b;
                } while (b == 255);
            }
            for (var i = 0; i < litLen; i++) result.Add(src[ip + i]);
            ip += litLen;
            if (ip >= srcLen) break;
            var offset = src[ip] | (src[ip + 1] << 8);
            ip += 2;
            if (offset == 0 || offset > result.Count) throw new InvalidDataException("LZ4 数据损坏");
            var matchLen = token & 0x0F;
            if (matchLen == 15)
            {
                int b;
                do
                {
                    b = src[ip++];
                    matchLen += b;
                } while (b == 255);
            }
            matchLen += 4;
            var start = result.Count - offset;
            for (var i = 0; i < matchLen; i++) result.Add(result[start + i]);
        }
        return result.ToArray();
    }

    private static uint ReadUInt32(Stream s)
    {
        var b = new byte[4];
        s.ReadExactly(b, 0, 4);
        return BitConverter.ToUInt32(b, 0);
    }
}

public class AnalyzeStep
{
    public string Status { get; set; } = "";
    public string Branch { get; set; } = "";
    public string Text { get; set; } = "";
    public bool Deep { get; set; }
    public string Ask { get; set; } = "";
    public string Stop { get; set; } = "";
}

public static class Analyzer
{
    public static List<AnalyzeStep> BuildPlan(string path, bool deep)
    {
        var steps = new List<AnalyzeStep>();
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var head = Formats.ReadHead(path, 512);
        var fmt = Formats.Detect(head);
        var label = Formats.Label(fmt);
        var size = new FileInfo(path).Length;
        var mismatch = fmt != Fmt.Unknown && !Formats.ExpectedExt(fmt).Contains(ext);
        var hello = Formats.HexLine(head, 0, 16);
        var hasTailZip = (Formats.IsImage(fmt) || fmt == Fmt.Exe) && Formats.FindTrailingZip(path, out _) >= 0;
        var embedded = false;
        var inner = "";
        if (fmt == Fmt.Exe) embedded = Formats.HasEmbeddedArchive(path, out inner);
        var isOle = fmt == Fmt.Ole;
        var isSsef = Formats.IsSsef(head);

        steps.Add(new AnalyzeStep
        {
            Status = "正在分析文件头…",
            Branch = "head",
            Text = $"读取前 16 字节：{hello} → {(fmt == Fmt.Unknown ? "未命中已知魔数，可能是普通数据或加密数据" : "可能是 " + (isSsef ? "ENC（Paranoia S.S.E.）" : label) + " 格式")}"
        });

        steps.Add(new AnalyzeStep
        {
            Status = "校验后缀与文件体积…",
            Branch = "ext",
            Text = fmt == Fmt.Unknown
                ? $"无法按文件头判断，后缀 {ext} 仅供参考；大小 {Formats.FormatSize(size)}"
                : mismatch
                    ? $"后缀 {ext} 与实际格式 {label} 不符 → 后缀不可信；大小 {Formats.FormatSize(size)}"
                    : $"后缀 {ext} 与文件头一致；大小 {Formats.FormatSize(size)}"
        });

        if (deep && size > 0)
        {
            var sample = Formats.ReadHead(path, (int)Math.Min(size, 1024 * 1024));
            var ent = Formats.Entropy(sample);
            steps.Add(new AnalyzeStep
            {
                Status = "计算整体熵值…",
                Branch = "ext",
                Deep = true,
                Text = $"熵值 {ent:0.00} / 8.00（{(ent > 7.2 ? "高熵" : ent > 5 ? "中等" : "低熵")}）→ {(ent > 7.2 ? "可能含压缩或加密数据" : "结构偏普通数据")}"
            });
        }

        steps.Add(new AnalyzeStep
        {
            Status = "检查文件尾部结构…",
            Branch = "tail",
            Text = hasTailZip
                ? "末尾发现 ZIP 结束记录 50 4B 05 06 → 可能是图种"
                : fmt == Fmt.Zip
                    ? "文件头已是 ZIP，按 ZIP 结构继续"
                    : isOle
                        ? "OLE 复合文档：内嵌对象数据通常位于 PowerPoint Document 流中"
                        : "未发现 ZIP 结束记录、无分卷标记"
        });

        string mid = null;
        if (hasTailZip) mid = $"图种（{label} + ZIP）";
        else if (isSsef) mid = "ENC 加密容器（Paranoia S.S.E.）";
        else if (fmt == Fmt.Enc) mid = "ENC 加密文件";
        else if (fmt == Fmt.Exe && embedded) mid = $"自解压程序（SFX，内嵌 {inner}）";
        else if (isOle) mid = "PPT / Office 打包（OLE 复合文档）";
        else if (mismatch && Formats.IsArchive(fmt)) mid = $"{label} 归档（后缀伪装为 {ext}）";

        if (mid != null)
        {
            steps.Add(new AnalyzeStep
            {
                Ask = $"当前分析结果为「{mid}」，是否继续分析？",
                Stop = mid + " · 未继续深入"
            });
        }

        if (hasTailZip)
        {
            Formats.FindTrailingZip(path, out var start);
            steps.Add(new AnalyzeStep
            {
                Status = "提取尾部 ZIP 结构…",
                Branch = "rule",
                Text = $"末尾 ZIP 从偏移 {start} 开始，可独立拆出为 .zip 归档"
            });
        }

        if (isSsef)
        {
            steps.Add(new AnalyzeStep
            {
                Status = "匹配内置规则库…",
                Branch = "rule",
                Text = "命中规则：SSEFE 魔数 → Paranoia S.S.E. File Encryptor 容器（需口令解密）"
            });
        }
        else if (fmt == Fmt.Enc)
        {
            steps.Add(new AnalyzeStep
            {
                Status = "匹配内置规则库…",
                Branch = "rule",
                Text = "命中规则：ENC 魔数 → Paranoia Works 加密容器"
            });
        }

        if (isOle)
        {
            var embeddedZip = Formats.FindEmbeddedZip(path) != null;
            steps.Add(new AnalyzeStep
            {
                Status = "扫描 OLE 流…",
                Branch = "rule",
                Text = embeddedZip ? "在 OLE 流中发现可解析的 ZIP 打包对象 → 可按 PPT 打包拆出内嵌文档" : "未在 OLE 流中发现可解析的内嵌 ZIP 对象"
            });
        }

        if (fmt == Fmt.Exe && embedded)
        {
            steps.Add(new AnalyzeStep
            {
                Status = "扫描内嵌归档签名…",
                Branch = "rule",
                Text = $"内嵌 {inner} 归档签名 → 可能是自解压程序（SFX），建议按归档解析而非运行"
            });
        }

        if (mismatch)
        {
            steps.Add(new AnalyzeStep
            {
                Status = "匹配内置规则库…",
                Branch = "rule",
                Text = $"命中规则：{label} 魔数 + 后缀伪装 → 以后缀为准会误判"
            });
        }

        if (deep && size > 0)
        {
            var kw = ScanKeywords(path);
            steps.Add(new AnalyzeStep
            {
                Status = "扫描关键字符串…",
                Branch = "rule",
                Deep = true,
                Text = kw ?? "未命中关键字字符串"
            });
        }

        return steps;
    }

    private static string ScanKeywords(string path)
    {
        try
        {
            var len = (int)Math.Min(new FileInfo(path).Length, 4 * 1024 * 1024);
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buf = new byte[len];
            fs.ReadExactly(buf, 0, len);
            var text = Encoding.Latin1.GetString(buf);
            foreach (var kw in new[] { "Paranoia Works", "SSEFE", "ENC1", "ENC0" })
            {
                if (text.Contains(kw, StringComparison.Ordinal)) return $"命中字符串 \"{kw}\" → 支持当前判断";
            }
        }
        catch
        {
        }
        return null;
    }

    public static string ComposeFinal(string path, bool stoppedAtMid, string midResult)
    {
        if (stoppedAtMid && !string.IsNullOrEmpty(midResult)) return midResult;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var head = Formats.ReadHead(path, 512);
        var fmt = Formats.Detect(head);
        var label = Formats.Label(fmt);
        var mismatch = fmt != Fmt.Unknown && !Formats.ExpectedExt(fmt).Contains(ext);
        var hasTailZip = Formats.IsImage(fmt) && Formats.FindTrailingZip(path, out _) >= 0;
        if (hasTailZip) return $"图种（{label} + ZIP）→ 建议流程：图种拆分 → 按内层内容继续处理";
        if (Formats.IsSsef(head)) return $"ENC 加密容器（后缀 {ext}）→ 建议流程：ENC 解密（S.S.E.）→ 解密后继续分析";
        if (fmt == Fmt.Enc) return $"ENC 加密文件（后缀 {ext}）→ 建议流程：ENC 解密 → 解密后重新分析";
        if (fmt == Fmt.Ole) return Formats.FindEmbeddedZip(path) != null ? "PPT / Office 打包 → 建议流程：按 OLE 内嵌对象拆分后继续处理" : "OLE 复合文档（未发现可拆出的内嵌 ZIP）";
        if (fmt == Fmt.Exe)
        {
            if (Formats.HasEmbeddedArchive(path, out var inner)) return $"自解压程序（SFX，内嵌 {inner}）→ 建议流程：按 {inner} 归档解包（不执行 exe）";
            return "PE 可执行文件 → 未发现内嵌归档，可能是普通程序或安装器";
        }
        if (mismatch && Formats.IsArchive(fmt)) return $"{label} 归档（后缀 {ext} 与文件头不符）→ 建议流程：按 {label} 直接解包";
        if (Formats.IsArchive(fmt)) return $"{label} 压缩容器 → 可进入任务页直接解包";
        if (Formats.IsImage(fmt)) return $"{label} 图片（未发现尾部归档）→ 未检测到隐藏数据";
        return "未识别格式 → 建议使用专业工具人工分析";
    }
}

public class TaskLayer
{
    public string Label { get; set; } = "";
    public string State { get; set; } = "run";
    public string Detail { get; set; } = "";
}

public class TaskSnapshot
{
    public string Id { get; set; } = "";
    public string File { get; set; } = "";
    public string Status { get; set; } = "running";
    public int Progress { get; set; }
    public string Log { get; set; } = "";
    public string Error { get; set; } = "";
    public string OutputDir { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public List<TaskLayer> Layers { get; set; } = new();
}

public class ExtractionRunner
{
    private readonly EngineLocator _engines;
    // 单次 RunAsync 内已处理的文件/输出目录集合，防止循环解压
    private HashSet<string> _visited;

    public ExtractionRunner(EngineLocator engines)
    {
        _engines = engines;
    }

    public async Task RunAsync(string path, string outputDir, Action<TaskSnapshot> push, Func<string, string, Task<string>> askPassword, CancellationToken ct, string taskId = null)
    {
        _visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var snap = new TaskSnapshot
        {
            Id = string.IsNullOrEmpty(taskId) ? Guid.NewGuid().ToString("N")[..8] : taskId,
            File = Path.GetFileName(path),
            Status = "running",
            OutputDir = outputDir,
            SourcePath = path
        };
        push(snap);
        try
        {
            Directory.CreateDirectory(outputDir);
            await ProcessAsync(path, outputDir, 0, snap, push, askPassword, ct);
            if (snap.Layers.Count == 0) throw new Exception("未识别为压缩 / 加密容器，未产生输出");
            snap.Status = "done";
            snap.Progress = 100;
            snap.Log = "已输出至 " + outputDir;
        }
        catch (OperationCanceledException)
        {
            snap.Status = "failed";
            snap.Error = "已取消";
            snap.Log = "任务已取消";
        }
        catch (Exception ex)
        {
            snap.Status = "failed";
            snap.Error = ex.Message;
            snap.Log = "失败：" + ex.Message;
        }
        push(snap);
    }

    private static void Bump(TaskSnapshot snap, int add, Action<TaskSnapshot> push)
    {
        snap.Progress = Math.Min(92, snap.Progress + add);
        push(snap);
    }

    private static TaskLayer AddLayer(TaskSnapshot snap, string label, Action<TaskSnapshot> push)
    {
        snap.Log = $"正在执行：{label}…";
        var l = new TaskLayer { Label = label, State = "run", Detail = "进行中" };
        snap.Layers.Add(l);
        push(snap);
        return l;
    }

    private sealed class VolumeScheme
    {
        public string Key = "";      // 文件名中的固定前缀（用于排序同名分卷）
        public int Width = 3;        // 序号位数
        public Func<int, string> Format; // 第 n 卷的文件名（n 从 1 开始）
        public Func<string, int> Parse;  // 从文件名解析卷号，非本卷返回 -1
    }

    /// <summary>按扩展名/命名规则枚举分卷方案：.001 / .7z.001 / .partN.rar / .part0N.rar / .r00 / .zNN。</summary>
    private static VolumeScheme MatchVolumeScheme(string name, string fullPath)
    {
        Match m;
        // xxx.7z.001 / xxx.zip.001 / xxx.rar.001（含其它扩展的 3 位分卷）
        m = Regex.Match(name, @"^(.+)\.(\d{3})$");
        if (m.Success)
        {
            var pfx = m.Groups[1].Value;
            return new VolumeScheme
            {
                Key = pfx,
                Format = n => pfx + "." + n.ToString("000"),
                Parse = s => { var mm = Regex.Match(s, @"^" + Regex.Escape(pfx) + @"\.(\d{3})$"); return mm.Success ? int.Parse(mm.Groups[1].Value) : -1; }
            };
        }
        // xxx.part1.rar / xxx.part01.rar
        m = Regex.Match(name, @"^(.+?)\.part(\d+)\.(rar)$", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            var baseP = m.Groups[1].Value;
            var ext = m.Groups[3].Value;
            var width = m.Groups[2].Value.Length;
            return new VolumeScheme
            {
                Key = baseP + ".part",
                Width = width,
                Format = n => baseP + ".part" + n.ToString(width == 1 ? "0" : new string('0', width)) + "." + ext,
                Parse = s =>
                {
                    var mm = Regex.Match(s, @"^" + Regex.Escape(baseP) + @"\.part(\d+)\.(rar)$", RegexOptions.IgnoreCase);
                    return mm.Success ? int.Parse(mm.Groups[1].Value) : -1;
                }
            };
        }
        // xxx.rar + xxx.r00, xxx.r01 ...（RAR 旧式分卷：首卷为 .rar，后续 .rNN）
        m = Regex.Match(name, @"^(.+)\.r(\d{2,3})$", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            var baseP = m.Groups[1].Value;
            return new VolumeScheme
            {
                Key = baseP,
                Format = n => n == 1 ? baseP + ".rar" : baseP + ".r" + (n - 2).ToString("00"),
                Parse = s =>
                {
                    if (Regex.IsMatch(s, @"^" + Regex.Escape(baseP) + @"\.rar$", RegexOptions.IgnoreCase)) return 1;
                    var mm = Regex.Match(s, @"^" + Regex.Escape(baseP) + @"\.r(\d{2,3})$", RegexOptions.IgnoreCase);
                    return mm.Success ? int.Parse(mm.Groups[1].Value) + 2 : -1;
                }
            };
        }
        // xxx.zip + xxx.z01, xxx.z02 ...（ZIP 旧式分卷：末卷为 .zip，前面为 .zNN）
        m = Regex.Match(name, @"^(.+)\.z(\d{2,3})$", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            var baseP = m.Groups[1].Value;
            return new VolumeScheme
            {
                Key = baseP,
                Format = n => baseP + ".z" + n.ToString("00"),
                Parse = s =>
                {
                    var mm = Regex.Match(s, @"^" + Regex.Escape(baseP) + @"\.z(\d{2,3})$", RegexOptions.IgnoreCase);
                    if (mm.Success) return int.Parse(mm.Groups[1].Value);
                    // 旧式 ZIP 分卷的最后一卷是同名 .zip：卷号设为 999，排序时排在所有 zNN 之后
                    if (string.Equals(s, baseP + ".zip", StringComparison.OrdinalIgnoreCase)) return 999;
                    return -1;
                }
            };
        }
        // 末卷 xxx.zip：同目录存在 xxx.z01 时按 zNN 方案处理（zip 是最后一段）
        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            var baseZip = name.Substring(0, name.Length - 4);
            var dir2 = Path.GetDirectoryName(fullPath) ?? ".";
            var z01 = Path.Combine(dir2, baseZip + ".z01");
            if (File.Exists(z01))
            {
                var b = baseZip;
                return new VolumeScheme
                {
                    Key = b,
                    Format = n => b + ".z" + n.ToString("00"),
                    Parse = x =>
                    {
                        var mm = Regex.Match(x, @"^" + Regex.Escape(b) + @"\.z(\d{2,3})$", RegexOptions.IgnoreCase);
                        if (mm.Success) return int.Parse(mm.Groups[1].Value);
                        if (string.Equals(x, b + ".zip", StringComparison.OrdinalIgnoreCase)) return 999;
                        return -1;
                    }
                };
            }
        }
        return null;
    }

    private static bool TryCombineVolumes(string path, out string combined, out int parts)
    {
        combined = null;
        parts = 0;
        var dir = Path.GetDirectoryName(path) ?? ".";
        var name = Path.GetFileName(path);
        var scheme = MatchVolumeScheme(name, path);
        if (scheme == null) return false;
        var found = new List<string>();
        if (scheme.Key.Contains(".z", StringComparison.OrdinalIgnoreCase) || scheme.Key.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
        {
            // zNN 分卷：按 z01, z02... 顺序合并（末卷 .zip 由调用方在错误时回退）
        }
        // 通用：枚举同目录里属于同一方案的所有文件，按卷号排序
        var numbered = new List<(int n, string f)>();
        try
        {
            foreach (var f in Directory.GetFiles(dir))
            {
                var fn = Path.GetFileName(f);
                var n = scheme.Parse(fn);
                if (n > 0) numbered.Add((n, f));
            }
        }
        catch
        {
            return false;
        }
        if (numbered.Count < 2) return false;
        // 999 = 旧式 ZIP 分卷的末卷（同名 .zip）：排在 zNN 之后，按「最大卷号 + 1」参与连续性检查
        var hasTail = numbered.Any(x => x.n == 999);
        var maxN = numbered.Where(x => x.n != 999).Select(x => x.n).DefaultIfEmpty(0).Max();
        for (var i = 0; i < numbered.Count; i++)
        {
            if (numbered[i].n == 999) numbered[i] = (maxN + 1, numbered[i].f);
        }
        numbered.Sort((a, b) => a.n.CompareTo(b.n));
        // 卷号必须从 1 开始连续，缺卷则判失败（避免误拼其它文件）
        for (var i = 0; i < numbered.Count; i++)
        {
            if (numbered[i].n != i + 1) return false;
        }
        foreach (var (_, f) in numbered) found.Add(f);
        combined = Path.Combine(Path.GetTempPath(), "heyue_vol_" + Guid.NewGuid().ToString("N") + "_" + Path.GetFileNameWithoutExtension(scheme.Key) + ".bin");
        using (var outFs = File.Create(combined))
        {
            foreach (var f in found)
            {
                using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                fs.CopyTo(outFs);
            }
        }
        parts = found.Count;
        return true;
    }

    private async Task ProcessAsync(string src, string outDir, int depth, TaskSnapshot snap, Action<TaskSnapshot> push, Func<string, string, Task<string>> askPassword, CancellationToken ct)
    {
        if (depth > 5) return;
        ct.ThrowIfCancellationRequested();

        if (TryCombineVolumes(src, out var combined, out var parts))
        {
            var vl = AddLayer(snap, "分卷合并", push);
            vl.State = "done";
            vl.Detail = $"{parts} 卷";
            snap.Log = $"已合并 {parts} 个分卷";
            Bump(snap, 8, push);
            await ProcessAsync(combined, outDir, depth + 1, snap, push, askPassword, ct);
            try { File.Delete(combined); } catch { }
            return;
        }

        var head = Formats.ReadHead(src, 512);
        var fmt = Formats.Detect(head);

        if (Formats.IsImage(fmt) && Formats.FindTrailingZip(src, out var start) >= 0)
        {
            var layer = AddLayer(snap, "图种拆分", push);
            var carved = Formats.CarveTrailingZip(src, start);
            layer.State = "done";
            layer.Detail = "拆出内嵌 ZIP";
            snap.Log = $"图种拆分完成（偏移 {start}）";
            Bump(snap, 12, push);
            await ProcessAsync(carved, outDir, depth + 1, snap, push, askPassword, ct);
            return;
        }

        switch (fmt)
        {
            case Fmt.Ole:
            {
                var layer = AddLayer(snap, "PPT / Office 打包", push);
                var embedded = Formats.FindEmbeddedZip(src);
                if (embedded == null)
                {
                    layer.State = "fail";
                    layer.Detail = "未找到可拆出的内嵌 ZIP";
                    throw new Exception("OLE 内未发现可解析的内嵌 ZIP 对象");
                }
                layer.State = "done";
                layer.Detail = "拆出内嵌 ZIP 对象";
                snap.Log = "已从 OLE 流中拆出内嵌 ZIP";
                Bump(snap, 10, push);
                await ProcessAsync(embedded, outDir, depth + 1, snap, push, askPassword, ct);
                return;
            }
            case Fmt.Zip:
            {
                var layer = AddLayer(snap, "ZIP 解包", push);
                var result = await ExtractZipAutoAsync(src, outDir, snap, layer, push, askPassword, ct);
                layer.State = "done";
                layer.Detail = result;
                snap.Log = "ZIP 解包完成（" + result + "）";
                Bump(snap, 16, push);
                await RecurseAsync(outDir, depth, snap, push, askPassword, ct);
                return;
            }
            case Fmt.Gzip:
            {
                var layer = AddLayer(snap, "GZIP 解压", push);
                var outFile = await ExtractGzipAsync(src, outDir, ct);
                layer.State = "done";
                layer.Detail = Path.GetFileName(outFile);
                snap.Log = "GZIP 解压完成";
                Bump(snap, 16, push);
                await ProcessAsync(outFile, Path.Combine(outDir, Path.GetFileName(outFile) + "_unpacked"), depth + 1, snap, push, askPassword, ct);
                return;
            }
            case Fmt.Tar:
            {
                var layer = AddLayer(snap, "TAR 解包", push);
                var n = ExtractTar(src, outDir);
                layer.State = "done";
                layer.Detail = $"{n} 个条目";
                snap.Log = "TAR 解包完成";
                Bump(snap, 16, push);
                await RecurseAsync(outDir, depth, snap, push, askPassword, ct);
                return;
            }
            case Fmt.Lz4:
            {
                var layer = AddLayer(snap, "LZ4 解压", push);
                var outFile = await ExtractLz4Async(src, outDir, ct);
                layer.State = "done";
                layer.Detail = Path.GetFileName(outFile);
                snap.Log = "LZ4 解压完成";
                Bump(snap, 16, push);
                await ProcessAsync(outFile, Path.Combine(outDir, Path.GetFileName(outFile) + "_unpacked"), depth + 1, snap, push, askPassword, ct);
                return;
            }
            case Fmt.Enc:
            {
                var layer = AddLayer(snap, Formats.IsSsef(head) ? "ENC 解密（S.S.E.）" : "ENC 解密", push);
                var pw = await askPassword(Path.GetFileName(src), "ENC");
                if (pw == null)
                {
                    layer.State = "fail";
                    layer.Detail = "等待密码";
                    snap.Log = "已取消输入，任务暂停在 ENC 层";
                    throw new OperationCanceledException();
                }
                var outputs = await TrySsefDecryptAsync(src, outDir, pw, ct);
                if (outputs == null || outputs.Count == 0)
                {
                    layer.State = "fail";
                    layer.Detail = "ENC 解密内核不可用";
                    throw new Exception("ENC 解密失败：未找到可用 S.S.E. 解密引擎（需要 ssefenc.jar + Java，放在程序目录或 tools 目录）");
                }
                layer.State = "done";
                layer.Detail = "已解密";
                snap.Log = "ENC 解密完成";
                Bump(snap, 16, push);
                foreach (var o in outputs)
                {
                    if (Formats.IsArchive(Formats.Detect(Formats.ReadHead(o, 64))))
                        await ProcessAsync(o, outDir, depth + 1, snap, push, askPassword, ct);
                }
                return;
            }
            case Fmt.Rar4:
            case Fmt.Rar5:
            case Fmt.SevenZip:
            case Fmt.Bzip2:
            case Fmt.Xz:
            case Fmt.Zstd:
            {
                var label = Formats.Label(fmt) + " 解包";
                var layer = AddLayer(snap, label, push);
                layer.Detail = "解压中…";
                var basePct = snap.Progress;
                var onPct = new Action<int>(pv =>
                {
                    snap.Progress = Math.Min(95, basePct + (int)(pv * 0.14));
                    snap.Log = $"{label} 解压中 {pv}%";
                    push(snap);
                });
                var (ok, failure) = await TryExternalAsync(fmt, src, outDir, ct, null, onPct);
                if (!ok && (fmt is Fmt.Rar4 or Fmt.Rar5) && failure.StartsWith("内核执行失败"))
                {
                    layer.Detail = "等待密码";
                    push(snap);
                    var pw = await askPassword(Path.GetFileName(src), "RAR 密码");
                    if (pw == null)
                    {
                        layer.State = "fail";
                        layer.Detail = "等待密码";
                        snap.Log = "已取消输入，任务暂停在 RAR 层";
                        throw new OperationCanceledException();
                    }
                    (ok, failure) = await TryExternalAsync(fmt, src, outDir, ct, pw, onPct);
                }
                if (!ok)
                {
                    layer.State = "fail";
                    layer.Detail = failure.StartsWith("内核执行失败") ? "内核执行失败" : "未检测到可用内核";
                    throw new Exception(failure);
                }
                layer.State = "done";
                layer.Detail = failure;
                snap.Log = label + "完成";
                Bump(snap, 16, push);
                await RecurseAsync(outDir, depth, snap, push, askPassword, ct);
                return;
            }
        }
    }

    private async Task<string> ExtractZipAutoAsync(string src, string outDir, TaskSnapshot snap, TaskLayer layer, Action<TaskSnapshot> push, Func<string, string, Task<string>> askPassword, CancellationToken ct)
    {
        List<ZipEntryInfo> entries;
        using (var fs = File.OpenRead(src))
        {
            entries = ZipCryptoExtractor.ReadEntries(fs);
        }
        ValidateZipLimits(entries, outDir);
        var encrypted = entries.Any(e => (e.Flags & 1) != 0);
        if (!encrypted)
        {
            return ExtractZipEntriesPlain(src, entries, outDir, ct);
        }
        if (entries.Count == 0)
        {
            return ExtractZipPlain(src, outDir, ct) + " 个条目";
        }

        var target = entries.FirstOrDefault(e => (e.Flags & 1) != 0) ?? entries[0];
        var candidates = new List<string>();
        foreach (var e in entries)
        {
            foreach (var c in PasswordGuesser.FromText(e.Name))
            {
                if (!candidates.Contains(c)) candidates.Add(c);
            }
            foreach (var c in PasswordGuesser.FromAsciiTokens(e.RawName))
            {
                if (!candidates.Contains(c)) candidates.Add(c);
            }
        }
        foreach (var c in PasswordGuesser.FromFileName(src))
        {
            if (!candidates.Contains(c)) candidates.Add(c);
        }

        var password = await FindZipPassword(src, target, candidates, ct);
        while (password == null)
        {
            var ask = await askPassword(Path.GetFileName(src), "ZIP 密码");
            if (ask == null)
            {
                layer.State = "fail";
                layer.Detail = "等待密码";
                throw new OperationCanceledException();
            }
            var test = new List<string> { ask };
            password = await FindZipPassword(src, target, test, ct);
            if (password == null)
            {
                layer.Detail = "密码错误";
                push(snap);
            }
        }

        var isAesTarget = target.IsAes;
        layer.Detail = (isAesTarget ? "WinZip AES" : "ZipCrypto") + " 解密中";
        push(snap);
        long written = 0;
        var root = Path.GetFullPath(outDir);
        if (!root.EndsWith(Path.DirectorySeparatorChar)) root += Path.DirectorySeparatorChar;
        var count = 0;
        using (var fs = File.OpenRead(src))
        {
            foreach (var e in entries)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(e.Name)) continue;
                var dest = Path.GetFullPath(Path.Combine(outDir, e.Name.Replace('/', Path.DirectorySeparatorChar)));
                if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new Exception("压缩包包含非法路径：" + e.Name);
                if (e.Name.EndsWith("/") || e.Name.EndsWith("\\"))
                {
                    Directory.CreateDirectory(dest);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                byte[] plain;
                if ((e.Flags & 1) != 0)
                {
                    var ok = e.IsAes
                        ? ZipCryptoExtractor.TryExtractAes(fs, e, password, out plain, out var error)
                        : ZipCryptoExtractor.TryExtract(fs, e, password, out plain, out error);
                    if (!ok)
                        throw new Exception($"条目 {e.Name} 解密失败：{(e.IsAes ? "WinZip AES" : "ZipCrypto")} 解密失败");
                }
                else
                {
                    fs.Seek(e.DataOffset, SeekOrigin.Begin);
                    var comp = new byte[e.CompSize];
                    fs.ReadExactly(comp, 0, comp.Length);
                    if (e.Method == 0) plain = comp;
                    else if (e.Method == 8)
                    {
                        using var ms = new MemoryStream(comp);
                        plain = ZipCryptoExtractor.InflateBounded(ms, ExtractLimits.MaxEntryUncompressed);
                    }
                    else throw new Exception("不支持的压缩方式 " + e.Method);
                }
                written += plain.Length;
                if (written > ExtractLimits.MaxTotalUncompressed) throw new Exception("解压数据总量超过上限（" + Formats.FormatSize(ExtractLimits.MaxTotalUncompressed) + "），已终止");
                await File.WriteAllBytesAsync(dest, plain, ct);
                count++;
            }
        }
        return $"{count} 个条目 · {(isAesTarget ? "WinZip AES" : "ZipCrypto")} 已解密";
    }

    private static void ValidateZipLimits(List<ZipEntryInfo> entries, string outDir)
    {
        if (entries.Count > ExtractLimits.MaxEntries)
            throw new Exception($"压缩包条目过多（{entries.Count} 个，上限 {ExtractLimits.MaxEntries}），已拒绝解包");
        long total = 0;
        foreach (var e in entries)
        {
            var name = string.IsNullOrEmpty(e.Name) ? "(未命名)" : e.Name;
            if (e.UncompSize > ExtractLimits.MaxEntryUncompressed)
                throw new Exception($"条目「{name}」展开大小超过上限（{Formats.FormatSize(e.UncompSize)} > {Formats.FormatSize(ExtractLimits.MaxEntryUncompressed)}），已拒绝解包");
            if (e.CompSize > ExtractLimits.MaxEntryUncompressed)
                throw new Exception($"条目「{name}」压缩数据超过上限，已拒绝解包");
            if (e.CompSize > 0 && e.UncompSize > ExtractLimits.RatioCheckMinSize && e.UncompSize / (double)e.CompSize > ExtractLimits.MaxCompressionRatio)
                throw new Exception($"条目「{name}」压缩比异常（{e.UncompSize / (double)e.CompSize:0} 倍），疑似压缩炸弹，已拒绝解包");
            total += e.UncompSize;
            if (total > ExtractLimits.MaxTotalUncompressed)
                throw new Exception($"压缩包总展开大小超过上限（{Formats.FormatSize(ExtractLimits.MaxTotalUncompressed)}），已拒绝解包");
        }
        long free = -1;
        try
        {
            var rootPath = Path.GetPathRoot(Path.GetFullPath(outDir));
            if (!string.IsNullOrEmpty(rootPath))
            {
                var di = new DriveInfo(rootPath);
                if (di.IsReady) free = di.AvailableFreeSpace;
            }
        }
        catch
        {
        }
        if (free >= 0 && total > 0 && free < total)
            throw new Exception($"磁盘可用空间不足：需要约 {Formats.FormatSize(total)}，可用 {Formats.FormatSize(free)}");
    }

    private static async Task<string> FindZipPassword(string src, ZipEntryInfo first, List<string> candidates, CancellationToken ct)
    {
        using var fs = File.OpenRead(src);
        foreach (var c in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var hit = first.IsAes
                ? ZipCryptoExtractor.TryExtractAes(fs, first, c, out _, out _)
                : ZipCryptoExtractor.TryExtract(fs, first, c, out _, out _);
            if (hit) return c;
            await Task.Yield();
        }
        return null;
    }

    private static string ExtractZipEntriesPlain(string src, List<ZipEntryInfo> entries, string outDir, CancellationToken ct)
    {
        ValidateZipLimits(entries, outDir);
        var root = Path.GetFullPath(outDir);
        if (!root.EndsWith(Path.DirectorySeparatorChar)) root += Path.DirectorySeparatorChar;
        var count = 0;
        long written = 0;
        using var fs = File.OpenRead(src);
        foreach (var e in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(e.Name)) continue;
            var dest = Path.GetFullPath(Path.Combine(outDir, e.Name.Replace('/', Path.DirectorySeparatorChar)));
            if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                Logger.Write("zip skip unsafe path: " + e.Name);
                continue;
            }
            if (e.Name.EndsWith("/") || e.Name.EndsWith("\\"))
            {
                Directory.CreateDirectory(dest);
                continue;
            }
            if (e.Method == 99)
            {
                Logger.Write("zip aes entry skipped: " + e.Name);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            var data = ZipCryptoExtractor.ReadEntryData(fs, e);
            written += data.Length;
            if (written > ExtractLimits.MaxTotalUncompressed) throw new Exception("解压数据总量超过上限（" + Formats.FormatSize(ExtractLimits.MaxTotalUncompressed) + "），已终止");
            File.WriteAllBytes(dest, data);
            count++;
        }
        return count + " 个条目";
    }

    private static int ExtractZipPlain(string src, string outDir, CancellationToken ct)
    {
        var root = Path.GetFullPath(outDir);
        if (!root.EndsWith(Path.DirectorySeparatorChar)) root += Path.DirectorySeparatorChar;
        var count = 0;
        try
        {
            using var zip = ZipFile.OpenRead(src);
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                var dest = Path.GetFullPath(Path.Combine(outDir, entry.FullName));
                if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new Exception("压缩包包含非法路径：" + entry.FullName);
                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(dest);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                entry.ExtractToFile(dest, true);
                count++;
            }
        }
        catch (InvalidDataException)
        {
            throw new Exception("ZIP 数据损坏或已加密，内置内核无法解包");
        }
        return count;
    }

    private async Task RecurseAsync(string outDir, int depth, TaskSnapshot snap, Action<TaskSnapshot> push, Func<string, string, Task<string>> askPassword, CancellationToken ct)
    {
        if (depth >= 5) return;
        // 扫描 outDir 及子目录（跳过 _unpacked 输出目录）；已访问集合防循环
        var visited = _visited ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var all = new List<string>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(outDir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(outDir, f);
                if (rel.StartsWith("_unpacked" + Path.DirectorySeparatorChar) ||
                    rel.Contains(Path.DirectorySeparatorChar + "_unpacked" + Path.DirectorySeparatorChar))
                    continue;
                all.Add(f);
            }
        }
        catch { return; }
        all.Sort(StringComparer.OrdinalIgnoreCase);
        foreach (var f in all)
        {
            ct.ThrowIfCancellationRequested();
            if (Path.GetFileName(f).StartsWith("heyue_")) continue;
            string key;
            try { key = Path.GetFullPath(f).ToUpperInvariant(); } catch { continue; }
            if (!visited.Add(key)) continue;
            var fmt = Formats.Detect(Formats.ReadHead(f, 512));
            var nested = Formats.IsArchive(fmt) || (Formats.IsImage(fmt) && Formats.FindTrailingZip(f, out _) >= 0);
            if (!nested) continue;
            var sub = Path.Combine(outDir, Path.GetFileNameWithoutExtension(f) + "_unpacked");
            var dirKey = "D|" + Path.GetFullPath(sub).ToUpperInvariant();
            if (visited.Contains(dirKey)) continue;
            visited.Add(dirKey);
            await ProcessAsync(f, sub, depth + 1, snap, push, askPassword, ct);
        }
    }

    /// <summary>输出重名去冲突：dest 已存在则追加 (1)/(2)…，避免覆盖已有文件。</summary>
    private static string UniquePath(string outDir, string name)
    {
        var dest = Path.Combine(outDir, name);
        if (!File.Exists(dest)) return dest;
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var i = 1; i < 10000; i++)
        {
            var cand = Path.Combine(outDir, stem + " (" + i + ")" + ext);
            if (!File.Exists(cand)) return cand;
        }
        return Path.Combine(outDir, stem + " (" + Guid.NewGuid().ToString("N")[..6] + ")" + ext);
    }

    private static async Task<string> ExtractGzipAsync(string src, string outDir, CancellationToken ct)
    {
        var name = Path.GetFileNameWithoutExtension(src);
        if (string.IsNullOrWhiteSpace(name)) name = "output";
        var dest = UniquePath(outDir, name);
        await using var input = File.OpenRead(src);
        await using var gz = new GZipStream(input, CompressionMode.Decompress);
        await using var output = File.Create(dest);
        var buf = new byte[81920];
        long total = 0;
        try
        {
            int n;
            while ((n = await gz.ReadAsync(buf.AsMemory(0, buf.Length), ct)) > 0)
            {
                total += n;
                if (total > ExtractLimits.MaxEntryUncompressed) throw new InvalidDataException("GZIP 解压数据超过大小上限（" + Formats.FormatSize(ExtractLimits.MaxEntryUncompressed) + "）");
                await output.WriteAsync(buf.AsMemory(0, n), ct);
            }
        }
        catch
        {
            try { await output.DisposeAsync(); } catch { }
            try { if (File.Exists(dest)) File.Delete(dest); } catch { }
            throw;
        }
        return dest;
    }

    private static async Task<string> ExtractLz4Async(string src, string outDir, CancellationToken ct)
    {
        var name = Path.GetFileNameWithoutExtension(src);
        if (string.IsNullOrWhiteSpace(name)) name = "output";
        var dest = UniquePath(outDir, name);
        await using var input = File.OpenRead(src);
        var data = await Task.Run(() => Lz4.DecompressFrame(input), ct);
        await File.WriteAllBytesAsync(dest, data, ct);
        return dest;
    }

    private static int ExtractTar(string src, string outDir)
    {
        var count = 0;
        var root = Path.GetFullPath(outDir);
        if (!root.EndsWith(Path.DirectorySeparatorChar)) root += Path.DirectorySeparatorChar;
        using var fs = File.OpenRead(src);
        using var tar = new TarReader(fs);
        TarEntry entry;
        while ((entry = tar.GetNextEntry()) != null)
        {
            var name = entry.Name.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            if (string.IsNullOrEmpty(name)) continue;
            var dest = Path.GetFullPath(Path.Combine(outDir, name));
            if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(dest);
                continue;
            }
            if (entry.DataStream == null) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            using var outFs = File.Create(dest);
            entry.DataStream.CopyTo(outFs);
            count++;
        }
        return count;
    }

    private async Task<List<string>> TrySsefDecryptAsync(string src, string outDir, string password, CancellationToken ct)
    {
        var jar = _engines.SsefJar;
        var java = _engines.Java;
        Logger.Write($"ssef try jar={jar} java={java}");
        if (string.IsNullOrEmpty(jar) || string.IsNullOrEmpty(java)) return null;
        Directory.CreateDirectory(outDir);
        var jarDir = Path.GetDirectoryName(jar) ?? AppContext.BaseDirectory;
        var before = new HashSet<string>(Directory.GetFiles(outDir));
        {
            try
            {
                var psi = new ProcessStartInfo(java)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = jarDir
                };
                psi.ArgumentList.Add("-Djava.library.path=" + jarDir);
                psi.ArgumentList.Add("-Dfile.encoding=UTF-8");
                psi.ArgumentList.Add("-jar");
                psi.ArgumentList.Add(jar);
                psi.ArgumentList.Add("dec");
                psi.ArgumentList.Add("--password");
                psi.ArgumentList.Add(password);
                psi.ArgumentList.Add("-o");
                psi.ArgumentList.Add(outDir);
                psi.ArgumentList.Add(src);
                using var p = Process.Start(psi);
                if (p == null) return null;
                var stdoutTask = p.StandardOutput.ReadToEndAsync(ct);
                var stderrTask = p.StandardError.ReadToEndAsync(ct);
                await p.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromMinutes(20), ct);
                var so = await stdoutTask;
                var se = await stderrTask;
                Logger.Write($"ssef exit={p.ExitCode} out={outDir} stdout={(so.Length > 300 ? so[^300..] : so)} stderr={(se.Length > 300 ? se[^300..] : se)}");
                if (p.ExitCode == 0)
                {
                    var created = Directory.GetFiles(outDir).Where(f => !before.Contains(f)).ToList();
                    if (created.Count > 0) return created;
                }
            }
            catch (Exception ex)
            {
                Logger.Write("ssef error: " + ex.Message);
            }
        }
        return null;
    }

    /// <summary>7z 超时按输入体积动态计算：基础 2 分钟 + 每 20MB 加 15 秒，[2 分钟, 30 分钟]。</summary>
    private static TimeSpan Compute7zTimeout(string src)
    {
        long size = 0;
        try { size = new FileInfo(src).Length; } catch { }
        var seconds = 120.0 + (size / (20.0 * 1024 * 1024)) * 15.0;
        if (seconds < 120) seconds = 120;
        if (seconds > 1800) seconds = 1800;
        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>外部内核解包后的二次校验：统计 outDir 内文件（数/大小/越界路径），超限或越界视为失败。</summary>
    private static string ValidateExtractedDir(string outDir)
    {
        try
        {
            if (!Directory.Exists(outDir)) return null;
            var root = Path.GetFullPath(outDir);
            if (!root.EndsWith(Path.DirectorySeparatorChar)) root += Path.DirectorySeparatorChar;
            long total = 0;
            var count = 0;
            foreach (var fi in new DirectoryInfo(outDir).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                count++;
                if (count > ExtractLimits.MaxEntries) return $"外部解包条目数超过上限（{ExtractLimits.MaxEntries}）";
                if (fi.Length > ExtractLimits.MaxEntryUncompressed)
                    return $"外部解包单文件超过上限（{Formats.FormatSize(fi.Length)}）";
                total += fi.Length;
                if (total > ExtractLimits.MaxTotalUncompressed) return $"外部解包总大小超过上限（{Formats.FormatSize(ExtractLimits.MaxTotalUncompressed)}）";
                try
                {
                    if (!Path.GetFullPath(fi.FullName).StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        return "外部解包产物路径越界：" + fi.Name;
                }
                catch { }
            }
            // 检查符号链接/重解析点（防同目录外写）
            foreach (var di in new DirectoryInfo(outDir).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
            {
                if ((di.Attributes & FileAttributes.ReparsePoint) != 0)
                    return "外部解包产物包含链接/重解析点，已拒绝：" + di.Name;
            }
            return null;
        }
        catch (Exception ex)
        {
            return "外部解包校验失败：" + ex.Message;
        }
    }

    private async Task<(bool ok, string detail)> TryExternalAsync(Fmt fmt, string src, string outDir, CancellationToken ct, string password = null, Action<int> onProgress = null)
    {
        var detail = "";
        if (fmt == Fmt.Lz4)
        {
            detail = "LZ4 由内置引擎解压";
            return (false, detail);
        }
        if (string.IsNullOrEmpty(_engines.SevenZip))
        {
            detail = $"{Formats.Label(fmt)} 解压失败：内置解压内核不可用";
            return (false, detail);
        }
        Process p = null;
        try
        {
            var psi = new ProcessStartInfo(_engines.SevenZip)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("x");
            psi.ArgumentList.Add("-y");
            psi.ArgumentList.Add("-bsp1");
            psi.ArgumentList.Add(password == null ? "-p" : "-p" + password);
            psi.ArgumentList.Add("-o" + outDir);
            psi.ArgumentList.Add(src);
            p = Process.Start(psi);
            if (p == null)
            {
                detail = "解压失败：内置内核启动失败";
                return (false, detail);
            }
            try { p.StandardInput.Close(); } catch { }
            var outTask = Task.Run(async () =>
            {
                var sb = new StringBuilder();
                try
                {
                    string line;
                    while ((line = await p.StandardOutput.ReadLineAsync()) != null)
                    {
                        sb.AppendLine(line);
                        if (onProgress != null)
                        {
                            var idx = line.IndexOf('%');
                            if (idx > 0)
                            {
                                var j = idx - 1;
                                while (j >= 0 && (char.IsDigit(line[j]) || line[j] == ' ')) j--;
                                var num = line.Substring(j + 1, idx - j - 1).Trim();
                                if (int.TryParse(num, out var pv) && pv >= 0 && pv <= 100) onProgress(pv);
                            }
                        }
                    }
                }
                catch
                {
                }
                return sb.ToString();
            });
            var errTask = p.StandardError.ReadToEndAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var timeoutSpan = Compute7zTimeout(src);
            timeout.CancelAfter(timeoutSpan);
            try
            {
                await p.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { if (!p.HasExited) p.Kill(true); } catch { }
                if (ct.IsCancellationRequested) throw;
                detail = "解压失败：内置内核超时";
                Logger.Write("engine timeout: " + src);
                return (false, detail);
            }
            string so = "", se = "";
            try { so = await outTask.WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
            try { se = await errTask.WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
            if (p.ExitCode == 0 || p.ExitCode == 1)
            {
                var v = ValidateExtractedDir(outDir);
                if (v != null)
                {
                    Logger.Write("engine output rejected: " + v);
                    try
                    {
                        if (Directory.Exists(outDir))
                        {
                            foreach (var fi in new DirectoryInfo(outDir).EnumerateFiles("*", SearchOption.AllDirectories))
                            {
                                try { fi.Delete(); } catch { }
                            }
                        }
                    }
                    catch { }
                    return (false, "内核执行失败：" + v);
                }
                detail = "内置内核完成";
                return (true, detail);
            }
            Logger.Write($"engine fail: exit={p.ExitCode} src={src} out={(so.Length > 400 ? so[^400..] : so)} err={(se.Length > 400 ? se[^400..] : se)}");
            detail = $"内核执行失败：退出码 {p.ExitCode}（可能是密码保护、分卷缺失或文件损坏，详情见 logs）";
            return (false, detail);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            detail = "内核执行失败：" + ex.Message;
            Logger.Write("engine error: " + ex.Message);
            return (false, detail);
        }
        finally
        {
            try { p?.Dispose(); } catch { }
        }

    }
}
