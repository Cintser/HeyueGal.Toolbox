using System.IO;
using System.Text;

namespace HeyueGal.Toolbox.Services;

internal sealed class AnalysisLog(string source, string run)
{
    public string Run { get; } = run;
    private readonly DateTimeOffset started = DateTimeOffset.Now;
    private readonly StringBuilder events = new();
    private string result;
    private string snapshot;
    public string SuggestedName
    {
        get
        {
            var name = Path.GetFileName(source);
            if (name.Length > 96) name = name[..(char.IsHighSurrogate(name[95]) ? 95 : 96)];
            return $"{name}-分析日志-{started:yyyyMMdd-HHmmss}.txt";
        }
    }

    private static string Line(string text) => (text ?? "").Replace("\r"," ").Replace("\n"," ").Replace("\t"," ");
    public void Record(string label, string text) =>
        events.AppendLine($"[{DateTimeOffset.Now:HH:mm:ss}] {label}　{Line(text)}");

    public void Structure(List<AnalysisPreview.Layer> layers)
    {
        var data = new StringBuilder();
        var byParent = layers.ToLookup(x => x.ParentId);
        void Print(int parent,int level)
        {
            var indent = new string(' ',level*4);
            foreach (var node in byParent[parent])
            {
                data.AppendLine($"{indent}└─ {Line(node.File)}  [{node.Label} · {node.Mark}]  {Line(node.Detail)}");
                foreach (var entry in node.Entries) data.AppendLine($"{indent}    · {Line(entry)}");
                if (node.EntryCount > node.Entries.Count)
                    data.AppendLine($"{indent}    共读取 {node.EntryCount} 项，仅列出前 {node.Entries.Count} 项");
                Print(node.NodeId,level+1);
            }
        }
        Print(0,0);
        snapshot = data.ToString();
    }

    public void Finish(string conclusion)
    {
        var log = new StringBuilder();
        log.AppendLine("合月亭 GAL 工具箱 · 分析日志    v" + AppInfo.Version);
        log.AppendLine("文件名　" + Line(Path.GetFileName(source)));
        log.AppendLine($"开始时间　{started:yyyy-MM-dd HH:mm:ss zzz}");
        log.AppendLine($"结束时间　{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        log.AppendLine().AppendLine("【推理过程】").Append(events);
        log.AppendLine().AppendLine("【文件结构】").AppendLine(snapshot ?? "未生成文件结构预览");
        log.AppendLine("【分析结论】").AppendLine(Line(conclusion));
        log.AppendLine().AppendLine("本次仅做只读分析，未执行完整解包校验。");
        result = log.ToString();
    }

    public async Task SaveAsync(string target, bool replace)
    {
        if (result == null) throw new InvalidOperationException("请等待本次分析完成");
        string full = Path.GetFullPath(target);
        if (string.Equals(full,Path.GetFullPath(source),StringComparison.OrdinalIgnoreCase))
            throw new IOException("不能覆盖分析源文件，请换一个文件名");
        if (!string.Equals(Path.GetExtension(full),".txt",StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择 .txt 文件");
        var temp = Path.Combine(Path.GetDirectoryName(full)!, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var output = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            await using (var writer = new StreamWriter(output,new UTF8Encoding(true)))
                await writer.WriteAsync(result);
            File.Move(temp,full,replace);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
