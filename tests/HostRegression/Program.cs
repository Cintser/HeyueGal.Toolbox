using HeyueGal.Toolbox.Services;
using System.Collections.Concurrent;

int passed = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException("FAIL " + name);
    Console.WriteLine("PASS " + name);
    passed++;
}

async Task ExpectCanceled(Task task)
{
    try { await task.WaitAsync(TimeSpan.FromSeconds(3)); }
    catch (OperationCanceledException) when (task.IsCanceled) { return; }
    throw new InvalidOperationException("Expected cancellation");
}

async Task Sessions()
{
    var s = new TaskSessions();
    var a = s.Start();
    var b = s.Start();
    var c = s.Start();
    string firstId = null;
    var next = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    var first = s.AskAsync(a.Token, id => firstId = id);
    var second = s.AskAsync(b.Token, _ => throw new Exception("Unexpected second prompt"));
    var third = s.AskAsync(c.Token, id => next.TrySetResult(id));
    s.Cancel(b.Id);
    s.Cancel(b.Id);
    await ExpectCanceled(second);
    Check(!first.IsCompleted && !next.Task.IsCompleted, "cancel_queued_only");
    Check(!s.Answer("invalid", "x") && !first.IsCompleted, "wrong_prompt_ignored");
    Check(s.Answer(firstId, "a") && await first.WaitAsync(TimeSpan.FromSeconds(3)) == "a", "first_answer");
    var nextId = await next.Task.WaitAsync(TimeSpan.FromSeconds(3));
    Check(firstId != nextId && !s.Answer(firstId, "x") && !third.IsCompleted, "stale_answer_ignored");
    s.Cancel(c.Id);
    await ExpectCanceled(third);
    Check(!a.Token.IsCancellationRequested, "cancel_active_only");
    var legacy = s.AskAsync(a.Token, _ => { });
    Check(s.Answer(null, "v1") && await legacy.WaitAsync(TimeSpan.FromSeconds(3)) == "v1", "legacy_answer");
    var broken = s.AskAsync(a.Token, _ => throw new IOException("display failed"));
    try { await broken.WaitAsync(TimeSpan.FromSeconds(3)); } catch (IOException) { }
    var after = s.AskAsync(a.Token, id => firstId = id);
    Check(broken.IsFaulted && s.Answer(firstId, "retry") && await after.WaitAsync(TimeSpan.FromSeconds(3)) == "retry", "prompt_slot_after_failure");
    foreach (var id in new[] { a.Id, b.Id, c.Id }) s.Finish(id);
    var tasks = new ConcurrentBag<(string Id, CancellationToken Token)>();
    Parallel.For(0, 10000, _ => tasks.Add(s.Start()));
    Check(tasks.Select(t => t.Id).Distinct().Count() == 10000, "unique_active_ids_10000");
    Parallel.Invoke(() => Parallel.ForEach(tasks, t => s.Cancel(t.Id)), () => Parallel.ForEach(tasks, t => s.Finish(t.Id)), s.CancelAll);
    Check(!s.Answer(firstId, "late"), "no_prompt_after_concurrent_finish");
    var d = s.Start();
    var e = s.Start();
    var active = s.AskAsync(d.Token, _ => { });
    var queued = s.AskAsync(e.Token, _ => { });
    s.CancelAll();
    await ExpectCanceled(Task.WhenAll(active, queued));
    Check(active.IsCanceled && queued.IsCanceled, "shutdown_cancels_prompts");
    s.Finish(d.Id);
    s.Finish(e.Id);
}

async Task OutputSafety()
{
    var root = Directory.CreateTempSubdirectory("HeyueHostTests-");
    try
    {
        string P(string name) => Path.Combine(root.FullName, name);
        var input = Directory.CreateDirectory(P("in")).FullName;
        var output = Directory.CreateDirectory(P("out")).FullName;
        var one = P("in/a.zip");
        var two = P("in/b.txt");
        var report = P("report.txt");
        File.WriteAllText(one, "fixture");
        File.WriteAllText(two, "skip");
        File.WriteAllText(P("out/other"), "untouched");
        Check(CliRunner.Run(one, P("single"), null) == 0 && File.ReadAllText(P("single/_cli_result.txt")).Contains("SUMMARY ok=1 fail=0 total=1"), "single_default_report");
        Check(CliRunner.Run(input, output, report) == 1 && File.ReadAllText(report).Contains("SUMMARY ok=1 fail=1 total=2"), "mixed_results");
        Check(File.ReadAllText(P("out/other")) == "untouched", "unrelated_file_preserved");
        var marker = P("out/a.zip_out/keep.txt");
        File.WriteAllText(marker, "retain");
        Check(CliRunner.Run(input, output, P("new.txt")) == 2 && File.ReadAllText(marker) == "retain" && !File.Exists(P("new.txt")), "existing_output_preserved");
        var saved = File.ReadAllBytes(report);
        Check(CliRunner.Run(input, P("next"), report) == 2 && File.ReadAllBytes(report).SequenceEqual(saved) && !Directory.Exists(P("next/a.zip_out")), "existing_report_preserved");
        Check(CliRunner.Run(input, P("next"), one) == 2 && File.ReadAllText(one) == "fixture", "report_cannot_replace_input");
        Directory.CreateDirectory(P("later/b.txt_out"));
        Check(CliRunner.Run(input, P("later"), null) == 2 && !Directory.Exists(P("later/a.zip_out")), "preflight_before_first_output");
        Directory.CreateDirectory(P("clash"));
        File.WriteAllText(P("clash/a.zip_out"), "retain");
        Check(CliRunner.Run(input, P("clash"), null) == 2 && File.ReadAllText(P("clash/a.zip_out")) == "retain", "existing_file_preserved");
        Check(CliRunner.Run(one, output, P("out/a.zip_out")) == 2 && File.Exists(marker), "report_directory_collision");
        var racers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => CliRunner.Run(one, P("race"), null))));
        Check(racers.Count(x => x == 0) == 1 && racers.Count(x => x == 2) == 7 && File.ReadAllText(P("race/_cli_result.txt")).Contains("SUMMARY ok=1 fail=0 total=1"), "one_concurrent_writer");
    }
    finally { root.Delete(true); }
}

await Sessions();
await OutputSafety();
Console.WriteLine($"HOST pass={passed} fail=0");
