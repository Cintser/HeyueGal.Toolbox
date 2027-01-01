using System.IO;
using System.IO.Compression;
using System.Formats.Tar;

namespace HeyueGal.Toolbox.Services;

// A read-only preview. Never creates an output directory or starts an external engine.
internal sealed class AnalysisPreview
{
    internal sealed class Layer
    {
        public int NodeId { get; init; }
        public int ParentId { get; init; }
        public string File { get; init; }
        public string Label { get; init; }
        public string Mark { get; set; } = "已识别";
        public string Tone { get; set; } = "known";
        public string Detail { get; set; }
        public List<string> Entries { get; } = new();
        public int EntryCount { get; set; }
        public bool DirectoryVisible => Entries.Count > 0;
    }

    private const int MaxNodes = 48, MaxDepth = 5, MaxInner = 8 * 1024 * 1024;
    private int remaining = 16 * 1024 * 1024, probes = 256;
    private readonly List<Layer> layers = new();
    private readonly CancellationToken ct;
    private AnalysisPreview(CancellationToken token) => ct = token;

    public static List<Layer> Read(string path, CancellationToken token)
    {
        var preview = new AnalysisPreview(token);
        token.ThrowIfCancellationRequested();
        using var file = File.OpenRead(path);
        var fmt = Formats.Detect(Formats.ReadHead(path,512));
        var root = preview.Add(null,Path.GetFileName(path),fmt,file.Length);
        preview.Visit(file,root,fmt,1);
        if ((Formats.IsImage(fmt) || fmt == Fmt.Exe) && Formats.FindTrailingZip(path,out var start) >= 0)
        {
            using var zip = new SubStream(file,start,file.Length-start);
            var inner = preview.Add(root,"尾部 ZIP",Fmt.Zip,zip.Length);
            root.Detail += $" · 从偏移 {start} 处发现 ZIP";
            preview.Visit(zip,inner,Fmt.Zip,2);
        }
        return preview.layers;
    }

    private static string Short(string s) => s.Length <= 240 ? s : s[..239] + "…";

    private Layer Add(Layer parent, string name, Fmt fmt, long bytes)
    {
        var item = new Layer { NodeId = layers.Count+1, ParentId = parent?.NodeId ?? 0,
            Label = Formats.Label(fmt), File = Short(name), Detail = Formats.FormatSize(bytes) };
        if (fmt == Fmt.Unknown) { item.Mark = "未识别"; item.Tone = "limited"; }
        else if (fmt == Fmt.Enc) { item.Mark = "加密容器"; item.Tone = "sealed"; }
        else if (Formats.IsArchive(fmt)) item.Mark = "仅识别外层";
        layers.Add(item);
        return item;
    }

    private static void Limited(Layer layer, string reason)
    {
        layer.Tone = "limited";
        layer.Mark = "部分预览";
        layer.Detail += " · " + reason;
    }

    private void Visit(Stream stream, Layer node, Fmt fmt, int depth)
    {
        ct.ThrowIfCancellationRequested();
        if (depth >= MaxDepth) { Limited(node,"已达预览层数上限"); return; }
        try
        {
            if (fmt == Fmt.Zip) Zip(stream,node,depth);
            else if (fmt == Fmt.Gzip)
            {
                using var gz = new GZipStream(stream,CompressionMode.Decompress,true);
                var name = Path.GetFileNameWithoutExtension(node.File);
                if (string.IsNullOrWhiteSpace(name)) name = "内部数据";
                Peek(gz,node,name,depth);
                if (node.Tone == "known") node.Mark = "已读取内层";
            }
            else if (fmt == Fmt.Tar)
            {
                using var tar = new TarReader(stream,leaveOpen:true);
                node.Mark = "目录可见";
                while (node.EntryCount < 256 && tar.GetNextEntry() is { } entry)
                {
                    ct.ThrowIfCancellationRequested();
                    if (++node.EntryCount <= 32) node.Entries.Add(Short(entry.Name));
                    if (entry.DataStream != null && entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                    {
                        if (!CanProbe()) { Limited(node,"只显示部分目录和内包"); break; }
                        Peek(entry.DataStream,node,entry.Name,depth,entry.Length);
                    }
                }
                if (node.EntryCount == 256) Limited(node,"只读取前 256 项");
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or NotSupportedException or OverflowException)
        {
            node.Tone = "blocked";
            node.Mark = "预览受阻";
            node.Detail += " · 无法读取完整结构，文件可能损坏或格式不受支持";
        }
    }

    private bool CanProbe() => probes > 0 && remaining >= 512 && layers.Count < MaxNodes;

    private void Zip(Stream stream, Layer node, int depth)
    {
        var entries = ZipCryptoExtractor.ReadEntries(stream,ct,8*1024*1024);
        node.EntryCount = entries.Count;
        node.Entries.AddRange(entries.Take(32).Select(e => Short(e.Name)));
        node.Mark = entries.Count == 0 ? "空归档" : "目录可见";
        if (entries.Any(e => (e.Flags & 1) != 0))
        {
            node.Mark = "含加密项";
            node.Tone = "sealed";
            node.Detail += " · 加密条目仅显示名称";
        }
        using var archive = new ZipArchive(stream,ZipArchiveMode.Read,true);
        if (archive.Entries.Count != entries.Count) throw new InvalidDataException();
        for (int i=0; i<entries.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var entry = entries[i];
            if (entry.UncompSize == 0 || (entry.Flags & 1) != 0) continue;
            if (!CanProbe()) { Limited(node,"已达内包预览上限"); break; }
            if (entry.Method is not (0 or 8)) { Limited(node,"部分压缩方式仅显示名称"); break; }
            using var content = archive.Entries[i].Open();
            Peek(content,node,entry.Name,depth,entry.UncompSize,entry.Crc);
        }
    }

    private void Peek(Stream input, Layer parent, string name, int depth, long length=-1, uint? crc=null)
    {
        if (!CanProbe()) { Limited(parent,"已达预览上限"); return; }
        probes--;
        var head = new byte[512];
        int count = input.ReadAtLeast(head,head.Length,throwOnEndOfStream:false);
        remaining -= count;
        var fmt = Formats.Detect(head[..count]);
        if (!Formats.IsArchive(fmt))
        {
            if (length == -1) { parent.Entries.Add(Short(name)); parent.EntryCount = 1; }
            return;
        }
        var child = Add(parent,name,fmt,Math.Max(0,length));
        if (length < 0) child.Detail = "根据文件头识别";
        if (length > Math.Min(MaxInner,remaining+count)) { Limited(child,"内包过大，仅识别文件头"); return; }
        using var inner = new MemoryStream();
        inner.Write(head,0,count);
        var buf = new byte[65536];
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int max = Math.Min(remaining,MaxInner-(int)inner.Length);
            int n = input.Read(buf,0,Math.Min(buf.Length,max+1));
            if (n==0) break;
            if (n>max) { Limited(child,"已达读取上限，仅识别文件头"); return; }
            remaining -= n;
            inner.Write(buf,0,n);
        }
        if (length >= 0 && (inner.Length != length || Crc32.Update(0,inner.GetBuffer().AsSpan(0,(int)inner.Length)) != crc))
        {
            child.Mark = "校验异常";
            child.Tone = "blocked";
            child.Detail += " · 内包长度或 CRC 不符";
            return;
        }
        child.Detail = Formats.FormatSize(inner.Length);
        inner.Position = 0;
        Visit(inner,child,fmt,depth+1);
    }
}
