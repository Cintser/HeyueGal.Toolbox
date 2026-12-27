using System.IO;
using System.Text;

namespace HeyueGal.Toolbox.Services;

public static class Rar5Hash
{
    private static readonly byte[] Magic = { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00 };

    private static ulong ReadVInt(Stream fs, out int bytes)
    {
        ulong n = 0;
        bytes = 0;
        for (var i = 0; i < 10; i++)
        {
            var c = fs.ReadByte();
            if (c < 0) break;
            bytes++;
            n |= (ulong)(c & 0x7F) << (7 * i);
            if ((c & 0x80) == 0) break;
        }
        return n;
    }

    private static byte[] ReadBytes(Stream fs, int n)
    {
        var b = new byte[n];
        var r = 0;
        while (r < n)
        {
            var k = fs.Read(b, r, n - r);
            if (k <= 0) break;
            r += k;
        }
        if (r < n) Array.Resize(ref b, r);
        return b;
    }

    private static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    public static string Extract(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var head = ReadBytes(fs, 8);
            if (head.Length < 8) return null;
            var start = 0L;
            if (head[0] == 'M' && head[1] == 'Z')
            {
                fs.Seek(0, SeekOrigin.Begin);
                var buf = new byte[1 << 20];
                var pos = 0L;
                var found = -1L;
                int read;
                while ((read = fs.Read(buf, (int)(pos % 1), 0)) > 0) { break; }
                fs.Seek(0, SeekOrigin.Begin);
                var carry = new List<byte>();
                var chunk = new byte[1 << 16];
                while ((read = fs.Read(chunk, 0, chunk.Length)) > 0)
                {
                    var data = new byte[carry.Count + read];
                    carry.CopyTo(data);
                    Array.Copy(chunk, 0, data, carry.Count, read);
                    for (var i = 0; i <= data.Length - 8; i++)
                    {
                        var ok = true;
                        for (var j = 0; j < 8; j++) if (data[i + j] != Magic[j]) { ok = false; break; }
                        if (ok) { found = pos - carry.Count + i; break; }
                    }
                    if (found >= 0) break;
                    pos += read;
                    carry.Clear();
                    for (var i = Math.Max(0, data.Length - 8); i < data.Length; i++) carry.Add(data[i]);
                    if (carry.Count > 0) pos -= carry.Count;
                }
                if (found < 0) return null;
                start = found;
            }
            else
            {
                for (var i = 0; i < 8; i++) if (head[i] != Magic[i]) return null;
            }
            fs.Seek(start + 8, SeekOrigin.Begin);
            var encrypted = false;
            byte[] salt = null;
            byte[] pswCheck = null;
            int lg2 = 0;
            for (var guard = 0; guard < 64; guard++)
            {
                var blockStart = fs.Position;
                var crc = ReadBytes(fs, 4);
                if (crc.Length < 4) break;
                var blockSize = ReadVInt(fs, out var bsBytes);
                var typeByte = fs.ReadByte();
                if (typeByte < 0) break;
                var type = (int)typeByte;
                var flags = ReadVInt(fs, out _);
                ulong extraSize = 0;
                ulong dataSize = 0;
                if ((flags & 1) != 0) extraSize = ReadVInt(fs, out _);
                if ((flags & 2) != 0) dataSize = ReadVInt(fs, out _);
                var headSize = blockSize + 4 + (ulong)bsBytes;
                if (encrypted)
                {
                    var iv = ReadBytes(fs, 16);
                    if (iv.Length < 16 || salt == null || pswCheck == null) return null;
                    return $"$rar5$16${Hex(salt)}${lg2}${Hex(iv)}${pswCheck.Length}${Hex(pswCheck)}";
                }
                if (type == 4)
                {
                    ReadVInt(fs, out _);
                    var encFlags = ReadVInt(fs, out _);
                    lg2 = fs.ReadByte();
                    salt = ReadBytes(fs, 16);
                    if ((encFlags & 1) != 0)
                    {
                        pswCheck = ReadBytes(fs, 8);
                        ReadBytes(fs, 4);
                    }
                    if (salt.Length < 16) return null;
                    encrypted = true;
                    var next = blockStart + (long)headSize + (long)dataSize;
                    if (next <= blockStart) return null;
                    fs.Seek(next, SeekOrigin.Begin);
                    continue;
                }
                if ((type == 2 || type == 3) && extraSize > 0)
                {
                    var fileFlags = 0UL;
                    {
                        fs.Seek(blockStart + 4, SeekOrigin.Begin);
                        var hb = ReadVInt(fs, out _);
                        var tb = fs.ReadByte();
                        var fb = ReadVInt(fs, out _);
                        if ((fb & 1) != 0) ReadVInt(fs, out _);
                        if ((fb & 2) != 0) ReadVInt(fs, out _);
                        fileFlags = ReadVInt(fs, out _);
                        if ((fileFlags & 0x0001) != 0) ReadBytes(fs, 4);
                        if ((fileFlags & 0x0002) != 0) ReadBytes(fs, 4);
                        ReadVInt(fs, out _);
                        ReadVInt(fs, out _);
                        var nameSize = ReadVInt(fs, out _);
                        fs.Seek((long)nameSize, SeekOrigin.Current);
                        var extraStart = fs.Position;
                        var extraEnd = extraStart + (long)extraSize;
                        while (fs.Position + 2 <= extraEnd)
                        {
                            var fieldSize = ReadVInt(fs, out _);
                            if (fieldSize == 0 || fs.Position + (long)fieldSize > extraEnd + 1) break;
                            var fieldStart = fs.Position;
                            var fieldType = ReadVInt(fs, out _);
                            if (fieldType == 1)
                            {
                                ReadVInt(fs, out _);
                                var fFlags = ReadVInt(fs, out _);
                                if ((fFlags & 1) != 0)
                                {
                                    var l2 = fs.ReadByte();
                                    var s2 = ReadBytes(fs, 16);
                                    var iv2 = ReadBytes(fs, 16);
                                    var pc2 = ReadBytes(fs, 8);
                                    if (s2.Length == 16 && iv2.Length == 16 && pc2.Length == 8)
                                    {
                                        return $"$rar5$16${Hex(s2)}${l2}${Hex(iv2)}$8${Hex(pc2)}";
                                    }
                                }
                                return null;
                            }
                            fs.Seek(fieldStart + (long)fieldSize, SeekOrigin.Begin);
                        }
                        fs.Seek(extraEnd, SeekOrigin.Begin);
                    }
                    var next2 = blockStart + (long)headSize + (long)dataSize;
                    if (next2 <= blockStart) return null;
                    fs.Seek(next2, SeekOrigin.Begin);
                    continue;
                }
                if (type == 5) break;
                var nextPos = blockStart + (long)headSize + (long)dataSize;
                if (nextPos <= blockStart) break;
                fs.Seek(nextPos, SeekOrigin.Begin);
            }
            return null;
        }
        catch
        {
            return null;
        }
    }
}
