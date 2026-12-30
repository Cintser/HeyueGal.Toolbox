using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace HeyueGal.Toolbox.Services;

/// <summary>进程外模块监管：JSON-RPC over stdio（行分隔），hello/health 握手 + 心跳 + 崩溃退避重启。</summary>
public static class ModuleSupervisor
{
    public const int HelloTimeoutMs = 10000;
    public const int HealthTimeoutMs = 5000;
    public const int HeartbeatIntervalMs = 10000;
    public const int MaxCrashesInWindow = 3;
    public const int CrashWindowMs = 600000;
    public static readonly int[] BackoffMs = { 1000, 5000, 30000 };

    private class Proc
    {
        public string Id;
        public Process P;
        public StreamWriter In;
        public int NextId;
        public readonly object Wlock = new();
        public readonly ConcurrentDictionary<int, TaskCompletionSource<string>> Pending = new();
        public readonly List<long> CrashTicks = new();
        public string DataDir;
        public string ModuleDir;
        public string EntryFile;
        public List<string> Args = new();
        public Action<string, object> Emit;
        public Timer Heartbeat;
        public int HealthFails;
        public int RestartIndex;
        public volatile bool Stopping;
        public DateTime StartedAt;
    }

    private static readonly ConcurrentDictionary<string, Proc> Running = new(StringComparer.Ordinal);
    private static readonly JsonSerializerOptions Opt = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static bool IsRunning(string id) => Running.ContainsKey(id);

    public static int Pid(string id)
    {
        try { return Running.TryGetValue(id, out var p) && p.P != null ? p.P.Id : 0; }
        catch { return 0; }
    }

    public static long WorkingSetMb(string id)
    {
        try
        {
            if (!Running.TryGetValue(id, out var p) || p.P == null) return 0;
            p.P.Refresh();
            return p.P.WorkingSet64 / (1024 * 1024);
        }
        catch { return 0; }
    }

    public static void KillForTest(string id)
    {
        try { if (Running.TryGetValue(id, out var p) && p.P != null && !p.P.HasExited) p.P.Kill(true); } catch { }
    }

    public static string Enable(string id, ModuleStateRecord rec, string modulesDir, string dataRoot, string hostVersion, Action<string, object> emit)
    {
        try
        {
            if (Running.ContainsKey(id)) return "";
            var moduleDir = Path.Combine(modulesDir, id);
            var manifestPath = Path.Combine(moduleDir, "manifest.json");
            if (!File.Exists(manifestPath)) return "module_start_failed";
            var m = ModuleManifestParser.Parse(File.ReadAllText(manifestPath), out var pe);
            if (m == null) return string.IsNullOrEmpty(pe) ? "module_start_failed" : pe;
            if (m.Runtime != "process") return "module_start_failed";
            var entryRel = m.Entry;
            var perr = ModulePathSafety.ValidatePath(entryRel) ?? ModulePathSafety.ValidateUnderRoot(moduleDir, entryRel);
            if (perr != null) return "path_invalid";
            var entryFull = Path.Combine(moduleDir, entryRel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(entryFull)) return "module_start_failed";

            var p = Spawn(id, moduleDir, entryFull, m.Args ?? new List<string>(), Path.Combine(dataRoot, id), emit);
            if (p == null) return "module_start_failed";

            var hello = Send(p, "hello", new Dictionary<string, object> { ["moduleId"] = id, ["apiVersion"] = m.ApiVersion, ["hostVersion"] = hostVersion }, HelloTimeoutMs);
            if (hello == null) { Kill(p); return "module_start_failed"; }
            var health = Send(p, "health", new Dictionary<string, object>(), HealthTimeoutMs);
            if (health == null) { Kill(p); return "module_start_failed"; }

            p.StartedAt = DateTime.UtcNow;
            Running[id] = p;
            p.Heartbeat = new Timer(_ => HeartbeatTick(id), null, HeartbeatIntervalMs, HeartbeatIntervalMs);
            return "";
        }
        catch (Exception ex)
        {
            Logger.Write("module enable " + id + " failed: " + ex.Message);
            return "module_start_failed";
        }
    }

    private static Proc Spawn(string id, string moduleDir, string entryFull, List<string> args, string dataDir, Action<string, object> emit, Proc reuse = null)
    {
        try
        {
            Directory.CreateDirectory(dataDir);
            var psi = new ProcessStartInfo
            {
                WorkingDirectory = moduleDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            var ext = Path.GetExtension(entryFull).ToLowerInvariant();
            if (ext == ".cmd" || ext == ".bat")
            {
                psi.FileName = "cmd.exe";
                psi.Arguments = "/c \"" + entryFull + "\"" + (args.Count > 0 ? " " + string.Join(" ", args.Select(QuoteArg)) : "");
            }
            else
            {
                psi.FileName = entryFull;
                psi.Arguments = string.Join(" ", args.Select(QuoteArg));
            }
            psi.Environment["HY_MODULE_ID"] = id;
            psi.Environment["HY_MODULE_DATA"] = dataDir;
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            var proc = reuse ?? new Proc();
            proc.Id = id; proc.P = p; proc.ModuleDir = moduleDir; proc.EntryFile = entryFull; proc.Args = args; proc.DataDir = dataDir; proc.Emit = emit;
            proc.Pending.Clear();
            p.OutputDataReceived += (s, e) => { if (e.Data != null) OnLine(proc, e.Data); };
            p.ErrorDataReceived += (s, e) => { if (e.Data != null) Logger.Write("module " + id + " stderr: " + e.Data); };
            p.Exited += (s, e) => OnExited(proc);
            if (!p.Start()) return null;
            proc.In = p.StandardInput;
            proc.In.AutoFlush = true;
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            return proc;
        }
        catch (Exception ex)
        {
            Logger.Write("module spawn " + id + " failed: " + ex.Message);
            return null;
        }
    }

    private static string QuoteArg(string a)
    {
        if (string.IsNullOrEmpty(a)) return "\"\"";
        return a.IndexOf(' ') >= 0 || a.IndexOf('"') >= 0 ? "\"" + a.Replace("\"", "\\\"") + "\"" : a;
    }

    private static void OnLine(Proc proc, string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            if (r.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt32(out var id))
            {
                if (proc.Pending.TryRemove(id, out var tcs))
                {
                    if (r.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
                        tcs.TrySetResult("{\"__error\":" + err.GetRawText() + "}");
                    else if (r.TryGetProperty("result", out var res))
                        tcs.TrySetResult(res.GetRawText());
                    else
                        tcs.TrySetResult("null");
                }
            }
        }
        catch
        {
        }
    }

    private static string Send(Proc proc, string method, object paramObj, int timeoutMs)
    {
        if (proc == null || proc.P == null) return null;
        int id;
        lock (proc.Wlock) { id = ++proc.NextId; }
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        proc.Pending[id] = tcs;
        var msg = new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = paramObj ?? new Dictionary<string, object>() };
        try
        {
            lock (proc.Wlock)
            {
                proc.In.WriteLine(JsonSerializer.Serialize(msg, Opt));
            }
        }
        catch
        {
            proc.Pending.TryRemove(id, out _);
            return null;
        }
        var done = tcs.Task.Wait(timeoutMs);
        if (!done)
        {
            proc.Pending.TryRemove(id, out _);
            return null;
        }
        var res = tcs.Task.Result;
        if (res != null && res.StartsWith("{\"__error\"", StringComparison.Ordinal)) return null;
        return res;
    }

    public static string Call(string id, string method, Dictionary<string, object> parameters, int timeoutMs = 5000)
    {
        if (!Running.TryGetValue(id, out var proc)) return null;
        return Send(proc, method, parameters ?? new Dictionary<string, object>(), timeoutMs);
    }

    private static void HeartbeatTick(string id)
    {
        if (!Running.TryGetValue(id, out var proc) || proc.Stopping) return;
        var r = Send(proc, "health", new Dictionary<string, object>(), HealthTimeoutMs);
        if (r != null) { proc.HealthFails = 0; return; }
        proc.HealthFails++;
        if (proc.HealthFails >= 3 && proc.P != null)
        {
            Logger.Write("module " + id + " heartbeat timeout, killing");
            try { if (!proc.P.HasExited) proc.P.Kill(true); } catch { }
        }
    }

    private static void OnExited(Proc proc)
    {
        if (proc.Stopping)
        {
            proc.Emit?.Invoke(proc.Id, new Dictionary<string, object> { ["id"] = proc.Id, ["state"] = "disabled" });
            return;
        }
        var now = Environment.TickCount64;
        lock (proc.CrashTicks)
        {
            proc.CrashTicks.Add(now);
            proc.CrashTicks.RemoveAll(t => now - t > CrashWindowMs);
        }
        proc.Emit?.Invoke(proc.Id, new Dictionary<string, object> { ["id"] = proc.Id, ["state"] = "enabled", ["runtimeState"] = "crashed", ["error"] = "module_crashed" });
        int crashes;
        lock (proc.CrashTicks) { crashes = proc.CrashTicks.Count; }
        if (crashes > MaxCrashesInWindow)
        {
            Running.TryRemove(proc.Id, out _);
            try { proc.Heartbeat?.Dispose(); } catch { }
            Logger.Write("module " + proc.Id + " crashed " + crashes + " times, giving up");
            try
            {
                var state = ModuleHost.LoadState();
                var rec = state.Modules.FirstOrDefault(x => x.Id == proc.Id);
                if (rec != null)
                {
                    rec.State = "installed";
                    rec.Error = "module_crashed";
                    ModuleHost.SaveState(state);
                }
            }
            catch { }
            proc.Emit?.Invoke(proc.Id, new Dictionary<string, object> { ["id"] = proc.Id, ["state"] = "installed", ["runtimeState"] = "error", ["error"] = "module_crashed" });
            return;
        }
        var delay = BackoffMs[Math.Min(proc.RestartIndex, BackoffMs.Length - 1)];
        proc.RestartIndex++;
        Task.Run(async () =>
        {
            await Task.Delay(delay);
            if (proc.Stopping) return;
            if (proc.Stopping) return;
            var restart = Spawn(proc.Id, proc.ModuleDir, proc.EntryFile, proc.Args, proc.DataDir, proc.Emit, proc);
            if (restart == null) return;
            if (proc.Stopping) { Kill(proc); return; }
            var hello = Send(proc, "hello", new Dictionary<string, object> { ["moduleId"] = proc.Id, ["apiVersion"] = 1 }, HelloTimeoutMs);
            if (hello == null) { Kill(proc); return; }
            Running[proc.Id] = proc;
            proc.Emit?.Invoke(proc.Id, new Dictionary<string, object> { ["id"] = proc.Id, ["state"] = "enabled", ["runtimeState"] = "running" });
        });
    }

    public static int CrashCount(string id)
    {
        if (!Running.TryGetValue(id, out var proc)) return 0;
        lock (proc.CrashTicks) { return proc.CrashTicks.Count; }
    }

    public static void Disable(string id)
    {
        if (!Running.TryRemove(id, out var proc)) return;
        proc.Stopping = true;
        try { proc.Heartbeat?.Dispose(); } catch { }
        try
        {
            if (proc.P != null && !proc.P.HasExited)
            {
                Send(proc, "shutdown", new Dictionary<string, object>(), 2000);
                if (!proc.P.WaitForExit(2000)) proc.P.Kill(true);
            }
        }
        catch { }
    }

    public static void ShutdownAll()
    {
        foreach (var id in Running.Keys.ToList()) Disable(id);
    }

    private static void Kill(Proc proc)
    {
        try { if (proc.P != null && !proc.P.HasExited) proc.P.Kill(true); } catch { }
    }
}
