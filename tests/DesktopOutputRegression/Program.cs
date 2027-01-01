using System.IO.Compression;
using System.Text;
using HeyueGal.Toolbox.Services;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var root = Path.Combine(AppContext.BaseDirectory, "cases", Guid.NewGuid().ToString("N"));
var output = Directory.CreateDirectory(Path.Combine(root, "结果 目录")).FullName;
var passed = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException(name);
    Console.WriteLine("PASS " + name);
    passed++;
}
string MakeZip(string dir, string text)
{
    var file = Path.Combine(Directory.CreateDirectory(dir).FullName, "样本.zip");
    using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
    using var entry = zip.CreateEntry("answer.txt").Open();
    entry.Write(Encoding.UTF8.GetBytes(text));
    return file;
}
async Task<TaskSnapshot> Run(string source, CancellationToken token = default)
{
    var dir = DesktopOutput.Create(output, source);
    TaskSnapshot result = null;
    await new ExtractionRunner(new()).RunAsync(source, dir, s => result = s,
        (_, _) => throw new InvalidOperationException("Unexpected prompt"), token);
    return result;
}
string Answer(string dir) => File.ReadAllText(Path.Combine(dir, "answer.txt"));
var old = Directory.CreateDirectory(Path.Combine(output, "样本_out")).FullName;
var conflict = Path.Combine(output, "样本_out (1)");
File.WriteAllText(conflict, "file");
File.WriteAllText(Path.Combine(old, "answer.txt"), "old");
File.WriteAllText(Path.Combine(output, "answer.txt"), "existing-test-only");
var unrelated = MakeZip(output, "other");
var bytes = File.ReadAllBytes(unrelated);
var inputs = Enumerable.Range(0, 16).Select(i => MakeZip(Path.Combine(root, i.ToString()), "abc" + i)).ToArray();
var first = await Run(inputs[0]);
Console.WriteLine($"OUTPUT status={first.Status} root={Answer(output)} target={first.OutputDir} content={Answer(first.OutputDir)}");
Check(first.Status == "done" && first.OutputDir == Path.Combine(output, "样本_out (2)") && Answer(first.OutputDir) == "abc0", "skip_existing_directory_and_file");
var tasks = await Task.WhenAll(inputs.Select(path => Task.Run(() => Run(path))));
Check(tasks.Select(s => s.OutputDir).Distinct(StringComparer.OrdinalIgnoreCase).Count() == inputs.Length, "concurrent_unique_16");
Check(tasks.Select((s,i) => s.Status == "done" && s.SourcePath == inputs[i] && Answer(s.OutputDir) == "abc" + i).All(x => x), "concurrent_contents_16");
Check(tasks.All(s => s.Layers.Count == 1) && !Directory.Exists(Path.Combine(output, "样本_unpacked")), "ignore_old_archive");
var retry = await Run(inputs[0]);
Check(retry.OutputDir != first.OutputDir && Answer(retry.OutputDir) == "abc0" && Answer(first.OutputDir) == "abc0", "retry_isolated");
var canceled = await Run(inputs[1], new CancellationToken(true));
Check(canceled.Status == "failed" && canceled.Error == "已取消" && !Directory.EnumerateFileSystemEntries(canceled.OutputDir).Any(), "cancel_isolated");
var bad = Path.Combine(root, "样本.txt");
File.WriteAllText(bad, "not an archive");
var failed = await Run(bad);
Check(failed.Status == "failed" && failed.OutputDir != first.OutputDir && Answer(first.OutputDir) == "abc0", "failure_isolated");
Check(Answer(output) == "existing-test-only" && Answer(old) == "old" && File.ReadAllText(conflict) == "file" && bytes.SequenceEqual(File.ReadAllBytes(unrelated)), "existing_data_preserved");
var sameRoot = await Run(unrelated);
Check(sameRoot.Status == "done" && Answer(sameRoot.OutputDir) == "other" && bytes.SequenceEqual(File.ReadAllBytes(unrelated)), "source_in_output_root");
var rejected = false;
try { DesktopOutput.Create(conflict, inputs[0]); } catch (IOException) { rejected = true; }
Check(rejected && File.ReadAllText(conflict) == "file", "invalid_root_no_fallback");
var cli = Path.Combine(root, "cli");
Check(CliRunner.Run(inputs[0], cli, null) == 0 && Answer(Path.Combine(cli, "样本.zip_out")) == "abc0", "cli_layout_unchanged");
Console.WriteLine(File.ReadLines(Path.Combine(cli, "_cli_result.txt")).Last());
await Reliability.Verify(root, Check);
Console.WriteLine($"DESKTOP pass={passed} fail=0");

namespace HeyueGal.Toolbox.Services
{
    public class EngineLocator
    {
        public string SevenZip => "";
        public string Java => "";
        public string SsefJar => "";
    }
    internal static class Logger
    {
        public static void Write(string message) { }
    }
}
