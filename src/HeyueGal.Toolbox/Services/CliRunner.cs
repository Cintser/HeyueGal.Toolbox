using System.IO;
using System.Text;

namespace HeyueGal.Toolbox.Services;

public static class CliRunner
{
    public static int Run(string input, string outRoot, string resultFile)
    {
        try { return RunBatch(input, outRoot, resultFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Logger.Write("CLI 无法完成读写：" + ex.Message);
            return 2;
        }
    }

    // Only collapse complete numeric sequences. Gaps remain visible as individual jobs.
    private static string[] CollapseVolumes(string[] files)
    {
        var skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var volumes = files.Select(f => (file: f, match: System.Text.RegularExpressions.Regex.Match(
            Path.GetFileName(f), @"^(.+)\.([0-9]{3})$"))).Where(v => v.match.Success);
        foreach (var group in volumes.GroupBy(v => v.match.Groups[1].Value, StringComparer.Ordinal))
        {
            var parts = group.OrderBy(v => v.file, StringComparer.Ordinal).ToList();
            if (parts.Count > 1 && parts.Select((v,i) => int.Parse(v.match.Groups[2].Value) == i + 1).All(ok => ok))
                foreach (var part in parts.Skip(1)) skipped.Add(part.file);
        }
        return files.Where(f => !skipped.Contains(f)).ToArray();
    }

    private static int RunBatch(string input, string outRoot, string resultFile)
    {
        var sb = new StringBuilder();
        var files = Directory.Exists(input)
            ? Directory.GetFiles(input).OrderBy(f => f, StringComparer.Ordinal).ToArray()
            : new[] { input };
        files = CollapseVolumes(files);
        var target = Path.GetFullPath(string.IsNullOrEmpty(resultFile) ? Path.Combine(outRoot, "_cli_result.txt") : resultFile);
        var jobs = files.Select(f => (File: f, Output: Path.GetFullPath(Path.Combine(outRoot, Path.GetFileName(f) + "_out")))).ToArray();
        if (Path.Exists(target) || jobs.Any(j => Path.Exists(j.Output) || string.Equals(target, j.Output, StringComparison.OrdinalIgnoreCase)))
        {
            Logger.Write("CLI 输出目录或报告已存在或冲突，请使用新的输出位置。未覆盖原文件。");
            return 2;
        }
        Directory.CreateDirectory(outRoot);
        using var report = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var engines = new EngineLocator();
        var runner = new ExtractionRunner(engines);
        var ok = 0;
        var fail = 0;
        foreach (var (f, outDir) in jobs)
        {
            var fresh = Path.Combine(outRoot, ".cli-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(fresh);
            try { Directory.Move(fresh, outDir); }
            catch
            {
                Directory.Delete(fresh, false);
                throw;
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
            sb.AppendLine($"[{status}] {Path.GetFileName(f)} | {layers} | {last?.Error}");
            Logger.Write($"CLI {Path.GetFileName(f)} -> {status} {last?.Error} {layers}");
        }
        sb.AppendLine($"SUMMARY ok={ok} fail={fail} total={files.Length}");
        using var writer = new StreamWriter(report, Encoding.UTF8);
        writer.Write(sb.ToString());
        return fail == 0 ? 0 : 1;
    }
}
