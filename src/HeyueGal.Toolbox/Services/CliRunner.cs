using System.IO;
using System.Text;

namespace HeyueGal.Toolbox.Services;

public static class CliRunner
{
    public static int Run(string input, string outRoot, string resultFile)
    {
        var sb = new StringBuilder();
        var engines = new EngineLocator();
        var runner = new ExtractionRunner(engines);
        Directory.CreateDirectory(outRoot);
        var files = Directory.Exists(input)
            ? Directory.GetFiles(input).OrderBy(f => f, StringComparer.Ordinal).ToArray()
            : new[] { input };
        var ok = 0;
        var fail = 0;
        foreach (var f in files)
        {
            var outDir = Path.Combine(outRoot, Path.GetFileName(f) + "_out");
            try
            {
                if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
            }
            catch
            {
            }
            TaskSnapshot last = null;
            try
            {
                runner.RunAsync(f, outDir, s => last = s, (file, layer) =>
                {
                    var cands = PasswordGuesser.FromFileName(f);
                    return Task.FromResult(cands.Count > 0 ? cands[0] : null);
                }, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                sb.AppendLine($"[CRASH] {Path.GetFileName(f)} : {ex.Message}");
                fail++;
                continue;
            }
            var status = last?.Status ?? "unknown";
            if (status == "done") ok++; else fail++;
            var layers = last == null ? "" : string.Join(" > ", last.Layers.Select(l => $"{l.Label}:{l.State}({l.Detail})"));
            var found = "NO";
            try
            {
                if (Directory.Exists(outDir))
                {
                    foreach (var t in Directory.GetFiles(outDir, "*.txt", SearchOption.AllDirectories))
                    {
                        var content = File.ReadAllText(t);
                        if (content.Contains("提取成功")) { found = "YES"; break; }
                    }
                }
            }
            catch
            {
            }
            sb.AppendLine($"[{status}] {Path.GetFileName(f)} | 提取成功={found} | {layers} | {last?.Error}");
            Logger.Write($"CLI {Path.GetFileName(f)} -> {status} {found} {last?.Error} {layers}");
        }
        sb.AppendLine($"SUMMARY ok={ok} fail={fail} total={files.Length}");
        var target = string.IsNullOrEmpty(resultFile) ? Path.Combine(outRoot, "_cli_result.txt") : resultFile;
        File.WriteAllText(target, sb.ToString(), Encoding.UTF8);
        return fail == 0 ? 0 : 1;
    }
}
