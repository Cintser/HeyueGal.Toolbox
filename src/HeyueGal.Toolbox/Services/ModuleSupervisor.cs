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
        public string HostVersion;
        public ModuleStateRecord Record;
        public volatile ModulePageSource Page;
        public volatile bool Ready;
        public int Checking;
        public volatile bool Stopping;
        public DateTime StartedAt;
    }

    private static readonly ConcurrentDictionary<string, Proc> Running = new(StringComparer.Ordinal);
    private static readonly JsonSerializerOptions Opt = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static volatile bool Closing;

    public static bool IsRunning(string id) => Running.TryGetValue(id, out var p) && p.Ready && !p.Stopping;

    internal static ModulePageSource Page(string id)
    {
        if (Closing || string.IsNullOrEmpty(id) || !Running.TryGetValue(id, out var p) || !p.Ready || p.Stopping) return null;
        var page = p.Page;
        return p.Ready && !p.Stopping ? page : null;
    }

    private static bool Healthy(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String && status.ValueEquals("ok");
    }

    private static string Handshake(Proc p, int apiVersion)
    {
        var hello = Send(p, "hello", new { moduleId = p.Id, apiVersion, hostVersion = p.HostVersion }, HelloTimeoutMs);
        if (hello == null) return "module_start_failed";
        using var doc = JsonDocument.Parse(hello);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("moduleId", out var mid) || mid.ValueKind != JsonValueKind.String || !mid.ValueEquals(p.Id)
            || !root.TryGetProperty("apiVersion", out var ver) || ver.ValueKind != JsonValueKind.Number || !ver.TryGetInt32(out int v) || v != apiVersion) return "module_init_failed";
        if (!Healthy(Send(p, "health", new { }, HealthTimeoutMs))) return "module_health_failed";
        return p.P.HasExited || p.Stopping || Closing ? "module_start_failed" : "";
    }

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
            if (Closing || rec == null || id != rec.Id || !ModuleInstaller.IsValidModuleId(id)) return "module_start_failed";
            if (Running.ContainsKey(id)) return IsRunning(id) ? "" : "module_busy";
            var moduleDir = Path.Combine(modulesDir, id);
            var verification = ModuleInstaller.VerifyInstalled(rec, modulesDir, hostVersion, out var m);
            if (verification != "") return verification;
            if (ModulePathSafety.ValidateUnderRoot(moduleDir, m.Entry) != null) return "path_invalid";
            var entryFull = Path.Combine(moduleDir, m.Entry.Replace('/', Path.DirectorySeparatorChar));
            var p = new Proc { Id = id, Record = rec, HostVersion = hostVersion };
            lock (p)
            {
                if (!Running.TryAdd(id, p)) return "module_busy";
                try
                {
                    if (Closing || Spawn(id, moduleDir, entryFull, m.Args, Path.Combine(dataRoot, id), emit, p) == null) return "module_start_failed";
                    var error = Handshake(p, m.ApiVersion);
                    if (error != "") return error;
                    if (!string.IsNullOrEmpty(rec.Signature)) p.Page = ModulePageSource.Create(m, moduleDir);
                    p.StartedAt = DateTime.UtcNow;
                    p.Heartbeat = new Timer(_ => HeartbeatTick(p), null, HeartbeatIntervalMs, HeartbeatIntervalMs);
                    p.Ready = true;
                    return "";
                }
                finally
                {
                    if (!p.Ready)
                    {
                        p.Stopping = true;
                        Kill(p);
                        Running.TryRemove(new KeyValuePair<string, Proc>(id, p));
                    }
                }
            }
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
            p.Exited += (s, e) =>
            {
                if (proc.P != p) return;
                foreach (var item in proc.Pending)
                    if (proc.Pending.TryRemove(item.Key, out var pending)) pending.TrySetResult(null);
                if (!proc.Stopping) Task.Run(() => OnExited(proc, p));
            };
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

    internal static string CallPage(ModulePageSource page, string method, object parameters)
    {
        if (!Running.TryGetValue(page.Id, out var proc) || !page.Current) return null;
        int timeout = method is "patch.importFile" or "patch.importFolder" or "patch.verify" or "patch.restore"
            or "save.importFile" or "save.importFolder" or "save.backup" or "save.verify" or "save.restore" ? 600000 : 30000;
        return Send(proc, method, parameters, timeout, page);
    }

    private static string Send(Proc proc, string method, object paramObj, int timeoutMs, ModulePageSource page = null)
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
                var writer = proc.In;
                if (page != null && (!page.Current || !ReferenceEquals(page, proc.Page)))
                {
                    proc.Pending.TryRemove(id, out _);
                    return null;
                }
                writer.WriteLine(JsonSerializer.Serialize(msg, Opt));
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
        if (page == null && res != null && res.StartsWith("{\"__error\"", StringComparison.Ordinal)) return null;
        return res;
    }

    public static string Call(string id, string method, Dictionary<string, object> parameters, int timeoutMs = 5000)
    {
        // Official business actions must pass the current page's grants, picker and session checks.
        if (id is "gamecenter" or "translation") return null;
        if (!Running.TryGetValue(id, out var proc) || !proc.Ready || proc.Stopping) return null;
        return Send(proc, method, parameters ?? new Dictionary<string, object>(), timeoutMs);
    }

    private static void HeartbeatTick(Proc proc)
    {
        if (proc.Stopping || !proc.Ready || Interlocked.Exchange(ref proc.Checking, 1) != 0) return;
        try
        {
            var process = proc.P;
            var ok = Healthy(Send(proc, "health", new { }, HealthTimeoutMs));
            if (proc.P != process || proc.Stopping || !proc.Ready) return;
            if (ok) { proc.HealthFails = 0; return; }
            if (++proc.HealthFails < 3) return;
            Logger.Write("module " + proc.Id + " heartbeat failed");
            if (!process.HasExited) process.Kill(true);
        }
        catch (Exception ex) { Logger.Write("module heartbeat: " + ex.Message); }
        finally { Volatile.Write(ref proc.Checking, 0); }
    }

    private static void OnExited(Proc proc, Process exited)
    {
        lock (proc)
        {
            if (Closing || proc.Stopping || !proc.Ready || proc.P != exited) return;
            proc.Ready = false;
        }
        ScheduleRestart(proc);
    }

    private static void ScheduleRestart(Proc proc)
    {
        if (Closing || proc.Stopping) return;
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
            if (!Running.TryRemove(new KeyValuePair<string, Proc>(proc.Id, proc))) return;
            try { proc.Heartbeat?.Dispose(); } catch { }
            Logger.Write("module " + proc.Id + " crashed " + crashes + " times, giving up");
            try
            {
                using var operation = ModuleHost.TryBeginOperation(proc.Id);
                var rec = operation == null ? null : ModuleHost.LoadState().Modules.FirstOrDefault(x => x.Id == proc.Id);
                if (rec?.State == "enabled")
                {
                    rec.State = "installed";
                    rec.Error = "module_crashed";
                    ModuleHost.CommitRecord(rec);
                }
            }
            catch { }
            proc.Emit?.Invoke(proc.Id, new Dictionary<string, object> { ["id"] = proc.Id, ["state"] = "installed", ["runtimeState"] = "error", ["error"] = "module_crashed" });
            return;
        }
        var delay = BackoffMs[Math.Min(crashes - 1, BackoffMs.Length - 1)];
        Task.Run(async () =>
        {
            await Task.Delay(delay);
            lock (proc)
            {
                if (Closing || proc.Stopping || !Running.TryGetValue(proc.Id, out var active) || active != proc) return;
                try
                {
                    var error = ModuleInstaller.VerifyInstalled(proc.Record, Path.GetDirectoryName(proc.ModuleDir), proc.HostVersion, out var manifest);
                    if (error == "" && Spawn(proc.Id, proc.ModuleDir, proc.EntryFile, proc.Args, proc.DataDir, proc.Emit, proc) != null
                        && Handshake(proc, manifest.ApiVersion) == "")
                    {
                        proc.Page = ModulePageSource.Create(manifest, proc.ModuleDir);
                        proc.HealthFails = 0;
                        proc.Ready = true;
                        proc.Emit?.Invoke(proc.Id, new Dictionary<string, object> { ["id"] = proc.Id, ["state"] = "enabled", ["runtimeState"] = "running" });
                        return;
                    }
                }
                catch (Exception ex) { Logger.Write("module restart " + proc.Id + ": " + ex.Message); }
                Kill(proc);
            }
            ScheduleRestart(proc);
        });
    }

    public static int CrashCount(string id)
    {
        if (!Running.TryGetValue(id, out var proc)) return 0;
        lock (proc.CrashTicks) { return proc.CrashTicks.Count; }
    }

    public static void Disable(string id)
    {
        if (!Running.TryGetValue(id, out var proc)) return;
        lock (proc)
        {
            proc.Stopping = true;
            proc.Heartbeat?.Dispose();
            try
            {
                if (proc.P != null && !proc.P.HasExited)
                {
                    Send(proc, "shutdown", new Dictionary<string, object>(), 2000);
                    if (!proc.P.WaitForExit(2000))
                    {
                        proc.P.Kill(true);
                        if (!proc.P.WaitForExit(2000)) throw new IOException("模块仍在运行，已取消操作。");
                    }
                }
            }
            catch (Exception ex) when (proc.P != null && !proc.P.HasExited)
            {
                Logger.Write("module stop " + id + ": " + ex.Message);
                throw new IOException("未能停止模块，已取消操作。", ex);
            }
            catch (InvalidOperationException) when (proc.P == null || proc.P.HasExited) { }
            Running.TryRemove(new KeyValuePair<string, Proc>(id, proc));
        }
    }

    public static void ShutdownAll()
    {
        Closing = true;
        foreach (var id in Running.Keys.ToList())
        {
            try { Disable(id); }
            catch (Exception ex) { Logger.Write("module shutdown " + id + ": " + ex.Message); }
        }
    }

    private static void Kill(Proc proc)
    {
        try
        {
            if (proc.P == null || proc.P.HasExited) return;
            proc.P.Kill(true);
            proc.P.WaitForExit(2000);
        }
        catch (Exception ex) { Logger.Write("module stop " + proc.Id + ": " + ex.Message); }
    }
}
