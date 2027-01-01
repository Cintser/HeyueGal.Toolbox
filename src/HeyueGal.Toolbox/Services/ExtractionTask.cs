using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;

namespace HeyueGal.Toolbox.Services;

// .NET 8 otherwise permits EOF before a DEFLATE stream or a GZIP member is complete.
internal static class ArchiveRuntime
{
    [ModuleInitializer]
    internal static void Configure() => AppContext.SetSwitch("System.IO.Compression.UseStrictValidation", true);
}

internal sealed class ExtractionTask : IDisposable
{
    private readonly string _root;
    private readonly string _output;
    internal string Staging { get; }
    internal string Scratch { get; }
    private readonly int _entryLimit;
    private readonly long _byteLimit;
    private int _entries;
    private long _bytes;

    internal ExtractionTask(string output, int entries, long bytes)
    {
        _entryLimit = entries;
        _byteLimit = bytes;
        _output = Directory.CreateDirectory(output).FullName;
        _root = Path.Combine(_output, ".heyue-" + Guid.NewGuid().ToString("N"));
        Staging = Path.Combine(_root, "result");
        Scratch = Path.Combine(_root, "scratch");
        try
        {
            Directory.CreateDirectory(Staging);
            Directory.CreateDirectory(Scratch);
        }
        catch { Dispose(); throw; }
    }

    internal void Check(int entries, long bytes)
    {
        if (entries < 0 || entries > _entryLimit - _entries) throw new InvalidDataException("整个任务的条目数超过上限");
        if (bytes < 0 || bytes > _byteLimit - _bytes) throw new InvalidDataException("整个任务的展开大小超过上限");
    }

    internal void Charge(int entries, long bytes)
    {
        Check(entries, bytes);
        _entries += entries;
        _bytes += bytes;
    }

    internal void Copy(Stream input, string dest, long expected, CancellationToken ct, uint? crc = null)
    {
        if (expected < 0 || expected > ExtractLimits.MaxEntryUncompressed) throw new InvalidDataException("条目大小不合法或超过上限");
        Charge(1, expected);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        if (Path.Exists(dest)) throw new IOException("归档内文件重名，已停止以避免覆盖：" + Path.GetFileName(dest));
        using var file = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            uint sum = 0;
            long size = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int n = input.Read(buffer, 0, buffer.Length);
                if (n == 0) break;
                size += n;
                if (size > expected) throw new InvalidDataException("条目超出声明长度");
                if (crc.HasValue) sum = Crc32.Update(sum, buffer.AsSpan(0, n));
                file.Write(buffer, 0, n);
            }
            if (size != expected || (crc.HasValue && crc.Value != sum))
                throw new InvalidDataException("文件长度或 CRC 校验失败：" + Path.GetFileName(dest));
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }

    internal void InspectExternal(string dir, bool commit, CancellationToken ct)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(dir));
        long total = 0;
        int count = 0;
        while (pending.TryPop(out var current))
        {
            foreach (var item in current.EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("不支持包含链接的解包结果");
                if (item is DirectoryInfo sub) pending.Push(sub);
                else if (item is FileInfo file)
                {
                    var length = file.Length;
                    if (length > ExtractLimits.MaxEntryUncompressed) throw new InvalidDataException("外部解包单文件超过上限");
                    total = checked(total + length);
                }
                Check(++count, total);
            }
        }
        if (commit) Charge(count, total);
    }

    internal async Task WatchAsync(Process process, string dir, CancellationToken ct)
    {
        try
        {
            var exit = process.WaitForExitAsync(ct);
            while (!exit.IsCompleted)
            {
                await Task.WhenAny(exit, Task.Delay(150, ct));
                if (!exit.IsCompleted) InspectExternal(dir, false, ct);
            }
            await exit;
        }
        catch
        {
            try { if (!process.HasExited) process.Kill(true); process.WaitForExit(3000); } catch { }
            throw;
        }
    }

    internal void Commit(CancellationToken ct)
    {
        // Same-volume renames never replace an existing destination.
        var moves = Directory.GetFileSystemEntries(Staging).Select(src =>
            (src, dst: Path.Combine(_output, Path.GetFileName(src)), dir: Directory.Exists(src))).ToArray();
        if (moves.Any(m => Path.Exists(m.dst))) throw new IOException("输出目录已有同名内容，未覆盖");
        var completed = 0;
        try
        {
            foreach (var m in moves)
            {
                ct.ThrowIfCancellationRequested();
                if (m.dir) Directory.Move(m.src, m.dst); else File.Move(m.src, m.dst);
                completed++;
            }
        }
        catch
        {
            for (int i = completed - 1; i >= 0; i--)
            {
                var m = moves[i];
                try { if (m.dir) Directory.Move(m.dst, m.src); else File.Move(m.dst, m.src); }
                catch (Exception ex) { Logger.Write("回退失败 " + ex.Message); }
            }
            throw;
        }
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (Exception ex) { Logger.Write("临时目录清理失败 " + _root + " " + ex.Message); }
    }
}
