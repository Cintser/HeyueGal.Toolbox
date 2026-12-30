using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace HeyueGal.Toolbox.Services;

public class ModuleRegistryEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Version { get; set; } = "";
    public string MinHostVersion { get; set; } = "";
    public string MaxHostVersion { get; set; } = "";
    public int ApiVersion { get; set; }
    public string Publisher { get; set; } = "";
    public string Channel { get; set; } = "";
    public string Runtime { get; set; } = "";
    public string Entry { get; set; } = "";
    public string EntryType { get; set; } = "";
    public string WebEntry { get; set; } = "";
    public string Icon { get; set; } = "";
    public int NavOrder { get; set; }
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public string Url { get; set; } = "";
}

public class ModuleRegistry
{
    public int Schema { get; set; }
    public string Updated { get; set; } = "";
    public List<ModuleRegistryEntry> Modules { get; set; } = new();
}

public class ModuleInstallContext
{
    public string HostVersion { get; set; } = "2.0";
    public List<string> RegistryUrls { get; set; } = new();
    public List<string> SigUrls { get; set; } = new();
    public string PackageMirrorBase { get; set; } = "";
    public string ModulesDir { get; set; } = AppPaths.ModulesDir;
    public string DataRoot { get; set; } = Path.Combine(AppPaths.DataDir, "module-data");
    public Action<string, object> Emit { get; set; }
    public Func<string, ModuleStateRecord, string> OnEnable { get; set; }
    public Action<string> OnDisable { get; set; }
}

public static class ModuleInstaller
{
    public const int SupportedApiVersion = 1;

    public static string RegistryError { get; private set; } = "";

    public static async Task<(string text, string url)> FetchFirstTextAsync(IEnumerable<string> urls, int timeoutSec)
    {
        var r = await FetchFirstAsync(urls, timeoutSec);
        if (r.data == null) return (null, null);
        return (Encoding.UTF8.GetString(r.data), r.url);
    }

    public static async Task<(byte[] data, string url)> FetchFirstBytesAsync(IEnumerable<string> urls, int timeoutSec)
    {
        var list = (urls ?? Enumerable.Empty<string>()).Where(u => !string.IsNullOrWhiteSpace(u)).Distinct().ToList();
        if (list.Count == 0) return (null, null);
        var tasks = list.Select(async u =>
        {
            try
            {
                if (u.StartsWith("file://", StringComparison.OrdinalIgnoreCase) || (u.Length > 2 && u[1] == ':' && !u.Contains("://")))
                {
                    var p = u.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ? new Uri(u).LocalPath : u;
                    return (u, data: await File.ReadAllBytesAsync(p), err: (Exception)null);
                }
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec));
                using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
                http.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.UserAgent);
                var bytes = await http.GetByteArrayAsync(u, cts.Token);
                return (u, data: bytes, err: (Exception)null);
            }
            catch (Exception ex)
            {
                return (u, data: (byte[])null, err: ex);
            }
        }).ToList();
        while (tasks.Count > 0)
        {
            var done = await Task.WhenAny(tasks);
            tasks.Remove(done);
            var r = await done;
            if (r.data != null) return (r.data, r.u);
            Logger.Write("module fetch fail " + r.u + ": " + r.err?.Message);
        }
        return (null, null);
    }

    private static async Task<(byte[] data, string url)> FetchFirstAsync(IEnumerable<string> urls, int timeoutSec)
    {
        return await FetchFirstBytesAsync(urls, timeoutSec);
    }

    public static ModuleRegistry VerifyAndParseRegistry(string regText, string sigText, out string error)
    {
        error = "";
        if (string.IsNullOrEmpty(regText)) { error = "install_failed"; return null; }
        var keyId = ModuleSignature.Verify(regText, sigText, out var sigErr);
        if (keyId == null) { error = string.IsNullOrEmpty(sigErr) ? "signature_invalid" : sigErr; return null; }
        try
        {
            using var doc = JsonDocument.Parse(regText);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { error = "bad_request"; return null; }
            var reg = new ModuleRegistry
            {
                Schema = root.TryGetProperty("schema", out var sc) && sc.ValueKind == JsonValueKind.Number && sc.TryGetInt32(out var scv) ? scv : 0,
                Updated = root.TryGetProperty("updated", out var up) && up.ValueKind == JsonValueKind.String ? (up.GetString() ?? "") : ""
            };
            if (!root.TryGetProperty("modules", out var mods)) { error = "bad_request"; return null; }
            if (mods.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in mods.EnumerateObject())
                {
                    if (p.Value.ValueKind != JsonValueKind.Object) continue;
                    var e = ReadEntry(p.Value);
                    e.Id = p.Name;
                    reg.Modules.Add(e);
                }
            }
            else if (mods.ValueKind == JsonValueKind.Array)
            {
                foreach (var x in mods.EnumerateArray())
                {
                    if (x.ValueKind != JsonValueKind.Object) continue;
                    reg.Modules.Add(ReadEntry(x));
                }
            }
            else { error = "bad_request"; return null; }
            if (reg.Schema < 1) { error = "bad_request"; return null; }
            foreach (var e in reg.Modules)
            {
                if (string.IsNullOrEmpty(e.Id) || string.IsNullOrEmpty(e.Version) || string.IsNullOrEmpty(e.Url) || (e.Sha256 ?? "").Length != 64)
                {
                    error = "bad_request";
                    return null;
                }
            }
            return reg;
        }
        catch
        {
            error = "bad_request";
            return null;
        }
    }

    private static ModuleRegistryEntry ReadEntry(JsonElement r)
    {
        return new ModuleRegistryEntry
        {
            Id = JsonStr(r, "id"),
            Name = JsonStr(r, "name"),
            Description = JsonStr(r, "description"),
            Version = JsonStr(r, "version"),
            MinHostVersion = JsonStr(r, "minHostVersion"),
            MaxHostVersion = JsonStr(r, "maxHostVersion"),
            ApiVersion = JsonInt(r, "apiVersion"),
            Publisher = JsonStr(r, "publisher"),
            Channel = JsonStr(r, "channel"),
            Runtime = JsonStr(r, "runtime"),
            Entry = JsonStr(r, "entry"),
            EntryType = JsonStr(r, "entryType"),
            WebEntry = JsonStr(r, "webEntry"),
            Icon = JsonStr(r, "icon"),
            NavOrder = JsonInt(r, "navOrder"),
            Size = JsonLong(r, "size"),
            Sha256 = JsonStr(r, "sha256"),
            Url = JsonStr(r, "url")
        };
    }

    private static string JsonStr(JsonElement r, string n) => r.TryGetProperty(n, out var el) && el.ValueKind == JsonValueKind.String ? (el.GetString() ?? "") : "";
    private static int JsonInt(JsonElement r, string n) => r.TryGetProperty(n, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var v) ? v : 0;
    private static long JsonLong(JsonElement r, string n) => r.TryGetProperty(n, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var v) ? v : 0;

    public static string CompareVersions(string a, string b)
    {
        var pa = ParseVer(a);
        var pb = ParseVer(b);
        for (int i = 0; i < 4; i++)
        {
            if (pa[i] != pb[i]) return pa[i] < pb[i] ? "-1" : "1";
        }
        return "0";
    }

    private static int[] ParseVer(string v)
    {
        var res = new int[4];
        if (string.IsNullOrEmpty(v)) return res;
        var core = v.Split('-', '+')[0];
        var parts = core.Split('.');
        for (int i = 0; i < parts.Length && i < 4; i++)
        {
            int.TryParse(parts[i], out res[i]);
        }
        return res;
    }

    public static string CheckCompat(string hostVersion, string minHost, string maxHost, int apiVersion)
    {
        if (apiVersion > 0 && apiVersion > SupportedApiVersion) return "bad_request";
        if (!string.IsNullOrEmpty(minHost) && CompareVersions(hostVersion, minHost) == "-1") return "host_too_old";
        if (!string.IsNullOrEmpty(maxHost) && CompareVersions(hostVersion, maxHost) == "1") return "host_too_new";
        return "";
    }

    public static async Task<Dictionary<string, object>> CheckUpdateAsync(ModuleInstallContext ctx)
    {
        var res = new Dictionary<string, object> { ["updated"] = false, ["modules"] = new List<object>() };
        var (regText, _) = await FetchFirstTextAsync(ctx.RegistryUrls, 8);
        var (sigText, _) = await FetchFirstTextAsync(ctx.SigUrls, 8);
        var reg = VerifyAndParseRegistry(regText, sigText, out var err);
        if (reg == null)
        {
            res["error"] = string.IsNullOrEmpty(err) ? "install_failed" : err;
            return res;
        }
        var st = ModuleHost.LoadState();
        var installed = st.Modules.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var list = new List<object>();
        bool anyUpdate = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in reg.Modules)
        {
            seen.Add(e.Id);
            installed.TryGetValue(e.Id, out var rec);
            bool inv = rec != null && rec.State != "not_installed";
            bool upd = inv && CompareVersions(e.Version, rec.Version) == "1";
            if (upd) anyUpdate = true;
            list.Add(new Dictionary<string, object>
            {
                ["id"] = e.Id,
                ["name"] = string.IsNullOrEmpty(e.Name) ? e.Id : e.Name,
                ["description"] = e.Description,
                ["version"] = inv ? rec.Version : e.Version,
                ["latestVersion"] = e.Version,
                ["installedVersion"] = inv ? rec.Version : "",
                ["size"] = e.Size,
                ["icon"] = string.IsNullOrEmpty(e.Icon) ? rec?.Icon : e.Icon,
                ["runtime"] = string.IsNullOrEmpty(e.Runtime) ? rec?.Runtime : e.Runtime,
                ["publisher"] = e.Publisher,
                ["navOrder"] = e.NavOrder,
                ["webEntry"] = string.IsNullOrEmpty(e.WebEntry) ? "" : e.WebEntry,
                ["state"] = inv ? rec.State : "not_installed",
                ["updateAvailable"] = upd,
                ["error"] = inv ? (rec.Error ?? "") : ""
            });
        }
        foreach (var rec in st.Modules)
        {
            if (seen.Contains(rec.Id)) continue;
            list.Add(new Dictionary<string, object>
            {
                ["id"] = rec.Id,
                ["name"] = string.IsNullOrEmpty(rec.Name) ? rec.Id : rec.Name,
                ["version"] = rec.Version,
                ["latestVersion"] = "",
                ["installedVersion"] = rec.State == "not_installed" ? "" : rec.Version,
                ["size"] = null,
                ["icon"] = rec.Icon,
                ["runtime"] = rec.Runtime,
                ["updateAvailable"] = false,
                ["state"] = rec.State,
                ["error"] = rec.Error ?? ""
            });
        }
        res["updated"] = anyUpdate;
        res["modules"] = list;
        res["registryUpdated"] = reg.Updated;
        return res;
    }

    private static ModuleStateRecord Upsert(ModuleStateFile state, string id)
    {
        var rec = state.Modules.FirstOrDefault(x => x.Id == id);
        if (rec == null)
        {
            rec = new ModuleStateRecord { Id = id, State = "not_installed" };
            state.Modules.Add(rec);
        }
        return rec;
    }

    private static void ApplyEntry(ModuleStateRecord rec, ModuleRegistryEntry e)
    {
        rec.Name = string.IsNullOrEmpty(e.Name) ? e.Id : e.Name;
        rec.Version = e.Version;
        rec.Runtime = e.Runtime;
        rec.Icon = e.Icon;
        rec.NavOrder = e.NavOrder;
        rec.WebEntry = e.WebEntry;
    }

    private static void Emit(ModuleInstallContext ctx, string id, string state, int? progress = null, string error = "")
    {
        var d = new Dictionary<string, object> { ["id"] = id, ["state"] = state };
        if (progress.HasValue) d["progress"] = progress.Value;
        if (!string.IsNullOrEmpty(error)) d["error"] = error;
        try { ctx.Emit?.Invoke(id, d); } catch { }
    }

    private static Dictionary<string, object> Result(bool ok, string state, string error = "")
    {
        var d = new Dictionary<string, object> { ["ok"] = ok, ["state"] = state };
        if (!string.IsNullOrEmpty(error)) d["error"] = error;
        return d;
    }

    public static bool IsValidModuleId(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 64) return false;
        foreach (var ch in id)
        {
            if (!((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '-' || ch == '_' || ch == '.')) return false;
        }
        return id != "." && id != "..";
    }

    private static async Task<Dictionary<string, object>> InstallCoreAsync(string id, ModuleInstallContext ctx, bool update)
    {
        if (!IsValidModuleId(id)) return Result(false, "install_failed", "bad_request");
        var state = ModuleHost.LoadState();
        var existing = state.Modules.FirstOrDefault(x => x.Id == id);
        if (update && (existing == null || existing.State == "not_installed"))
        {
            return Result(false, "not_installed", "module_not_installed");
        }

        var (regText, _) = await FetchFirstTextAsync(ctx.RegistryUrls, 8);
        var (sigText, _) = await FetchFirstTextAsync(ctx.SigUrls, 8);
        var reg = VerifyAndParseRegistry(regText, sigText, out var regErr);
        if (reg == null)
        {
            var code = string.IsNullOrEmpty(regErr) ? "install_failed" : regErr;
            if (existing != null)
            {
                existing.State = update ? "update_failed" : "install_failed";
                existing.Error = code;
                ModuleHost.SaveState(state);
                Emit(ctx, id, existing.State, null, code);
            }
            return Result(false, existing?.State ?? (update ? "update_failed" : "install_failed"), code);
        }
        var entry = reg.Modules.FirstOrDefault(x => x.Id == id);
        if (entry == null)
        {
            return Result(false, existing?.State ?? "not_installed", "module_not_found");
        }
        if (update && existing == null)
        {
            return Result(false, "not_installed", "module_not_installed");
        }
        if (!update && existing != null && existing.State != "not_installed" && existing.State != "install_failed" && existing.State != "incompatible")
        {
            return Result(false, existing.State, "already_installed");
        }

        var rec = Upsert(state, id);
        ApplyEntry(rec, entry);
        var compat = CheckCompat(ctx.HostVersion, entry.MinHostVersion, entry.MaxHostVersion, entry.ApiVersion);
        if (compat != "")
        {
            rec.State = "incompatible";
            rec.Error = compat;
            ModuleHost.SaveState(state);
            Emit(ctx, id, "incompatible", null, compat);
            return Result(false, "incompatible", compat);
        }

        rec.State = update ? "updating" : "downloading";
        rec.Error = "";
        ModuleHost.SaveState(state);
        Emit(ctx, id, rec.State, 0);

        string zipPath = null;
        string stagingDir = null;
        try
        {
            var urls = new List<string> { entry.Url };
            if (!string.IsNullOrEmpty(ctx.PackageMirrorBase) && !entry.Url.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                var fn = entry.Url.Split('/').LastOrDefault();
                if (!string.IsNullOrEmpty(fn)) urls.Add(ctx.PackageMirrorBase.TrimEnd('/') + "/" + fn);
            }
            var (bytes, _) = await FetchFirstBytesAsync(urls, 60);
            if (bytes == null)
            {
                return Fail(ctx, state, rec, update, "install_failed");
            }
            if (entry.Size > 0 && bytes.LongLength != entry.Size) return Fail(ctx, state, rec, update, "integrity_failed");
            var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            if (!string.Equals(sha, entry.Sha256, StringComparison.OrdinalIgnoreCase)) return Fail(ctx, state, rec, update, "integrity_failed");
            Emit(ctx, id, update ? "updating" : "pending_install", 100);

            Directory.CreateDirectory(ctx.ModulesDir);
            var tmpDir = Path.Combine(ctx.ModulesDir, ".tmp");
            var stageRoot = Path.Combine(ctx.ModulesDir, ".staging");
            Directory.CreateDirectory(tmpDir);
            Directory.CreateDirectory(stageRoot);
            var token = Guid.NewGuid().ToString("N").Substring(0, 12);
            zipPath = Path.Combine(tmpDir, id + "-" + token + ".zip");
            await File.WriteAllBytesAsync(zipPath, bytes);
            Emit(ctx, id, "installing", null);

            string manifestJson;
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                var me = zip.GetEntry("manifest.json");
                if (me == null) return Fail(ctx, state, rec, update, "integrity_failed");
                if (me.Length > 1024 * 1024) return Fail(ctx, state, rec, update, "integrity_failed");
                using var sr = new StreamReader(me.Open(), Encoding.UTF8);
                manifestJson = await sr.ReadToEndAsync();
            }
            var manifest = ModuleManifestParser.Parse(manifestJson, out var manErr);
            if (manifest == null) return Fail(ctx, state, rec, update, string.IsNullOrEmpty(manErr) ? "integrity_failed" : manErr);
            if (!string.Equals(manifest.Id, id, StringComparison.Ordinal)) return Fail(ctx, state, rec, update, "integrity_failed");
            if (!string.Equals(manifest.Version, entry.Version, StringComparison.Ordinal)) return Fail(ctx, state, rec, update, "integrity_failed");
            var mcompat = CheckCompat(ctx.HostVersion, manifest.MinHostVersion, manifest.MaxHostVersion, manifest.ApiVersion);
            if (mcompat != "")
            {
                rec.State = "incompatible";
                rec.Error = mcompat;
                ModuleHost.SaveState(state);
                Emit(ctx, id, "incompatible", null, mcompat);
                return Result(false, "incompatible", mcompat);
            }

            stagingDir = Path.Combine(stageRoot, id + "-" + token);
            var recErr = ModuleManifestParser.ReconcileWithZip(zipPath, stagingDir, manifest);
            if (recErr != "") return Fail(ctx, state, rec, update, recErr);

            Directory.CreateDirectory(stagingDir);
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                foreach (var e in zip.Entries)
                {
                    if (e.FullName.EndsWith("/")) continue;
                    var rel = e.FullName.Replace('\\', '/');
                    var pErr = ModulePathSafety.ValidateUnderRoot(stagingDir, rel) ?? ModulePathSafety.ValidatePath(rel);
                    if (pErr != null) return Fail(ctx, state, rec, update, pErr);
                    var dest = Path.Combine(stagingDir, rel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    e.ExtractToFile(dest, true);
                }
            }

            var target = Path.Combine(ctx.ModulesDir, id);
            string oldDir = null;
            if (Directory.Exists(target))
            {
                oldDir = Path.Combine(stageRoot, id + "-old-" + token);
                Directory.Move(target, oldDir);
            }
            try
            {
                Directory.Move(stagingDir, target);
                stagingDir = null;
            }
            catch
            {
                if (oldDir != null && Directory.Exists(oldDir) && !Directory.Exists(target))
                {
                    try { Directory.Move(oldDir, target); } catch { }
                }
                return Fail(ctx, state, rec, update, "install_failed");
            }
            if (oldDir != null) { try { Directory.Delete(oldDir, true); } catch { } }

            rec.State = "installed";
            rec.Error = "";
            ModuleHost.SaveState(state);
            Emit(ctx, id, "installed", 100);
            return Result(true, "installed");
        }
        catch (Exception ex)
        {
            Logger.Write("module install " + id + " failed: " + ex.Message);
            return Fail(ctx, state, rec, update, "install_failed");
        }
        finally
        {
            if (zipPath != null) { try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { } }
            if (stagingDir != null) { try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, true); } catch { } }
        }
    }

    private static Dictionary<string, object> Fail(ModuleInstallContext ctx, ModuleStateFile state, ModuleStateRecord rec, bool update, string code)
    {
        rec.State = update ? "update_failed" : "install_failed";
        rec.Error = code;
        ModuleHost.SaveState(state);
        Emit(ctx, rec.Id, rec.State, null, code);
        return Result(false, rec.State, code);
    }

    public static Task<Dictionary<string, object>> InstallAsync(string id, ModuleInstallContext ctx) => InstallCoreAsync(id, ctx, false);

    public static Task<Dictionary<string, object>> UpdateAsync(string id, ModuleInstallContext ctx) => InstallCoreAsync(id, ctx, true);

    public static Dictionary<string, object> Uninstall(string id, bool purgeData, ModuleInstallContext ctx)
    {
        if (!IsValidModuleId(id)) return Result(false, "not_installed", "bad_request");
        var state = ModuleHost.LoadState();
        var rec = state.Modules.FirstOrDefault(x => x.Id == id);
        if (rec == null || rec.State == "not_installed")
        {
            return Result(false, "not_installed", "module_not_installed");
        }
        Emit(ctx, id, "uninstalling");
        try
        {
            var target = Path.Combine(ctx.ModulesDir, id);
            if (Directory.Exists(target))
            {
                try { Directory.Delete(target, true); }
                catch
                {
                    var trash = Path.Combine(ctx.ModulesDir, ".staging", id + "-rm-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                    Directory.CreateDirectory(Path.GetDirectoryName(trash));
                    Directory.Move(target, trash);
                    try { Directory.Delete(trash, true); } catch { }
                }
            }
            if (purgeData)
            {
                var data = Path.Combine(ctx.DataRoot, id);
                try { if (Directory.Exists(data)) Directory.Delete(data, true); } catch { }
            }
        }
        catch (Exception ex)
        {
            Logger.Write("module uninstall " + id + " failed: " + ex.Message);
            rec.Error = "uninstall_failed";
            ModuleHost.SaveState(state);
            Emit(ctx, id, rec.State, null, "uninstall_failed");
            return Result(false, rec.State, "uninstall_failed");
        }
        state.Modules.Remove(rec);
        ModuleHost.SaveState(state);
        Emit(ctx, id, "not_installed");
        return Result(true, "not_installed");
    }

    public static Dictionary<string, object> SetEnabled(string id, bool enabled, ModuleInstallContext ctx)
    {
        if (!IsValidModuleId(id)) return Result(false, "not_installed", "bad_request");
        var state = ModuleHost.LoadState();
        var rec = state.Modules.FirstOrDefault(x => x.Id == id);
        if (rec == null || rec.State == "not_installed")
        {
            return Result(false, "not_installed", "module_not_installed");
        }
        if (enabled)
        {
            if (rec.State != "installed" && rec.State != "disabled")
            {
                return Result(false, rec.State, "bad_request");
            }
            var dir = Path.Combine(ctx.ModulesDir, id);
            if (!Directory.Exists(dir))
            {
                rec.State = "install_failed";
                rec.Error = "install_failed";
                ModuleHost.SaveState(state);
                Emit(ctx, id, rec.State, null, rec.Error);
                return Result(false, rec.State, rec.Error);
            }
            var post = ctx.OnEnable?.Invoke(id, rec);
            if (!string.IsNullOrEmpty(post))
            {
                rec.State = "installed";
                rec.Error = post;
                ModuleHost.SaveState(state);
                Emit(ctx, id, "installed", null, post);
                return Result(false, "installed", post);
            }
            rec.State = "enabled";
            rec.Error = "";
            ModuleHost.SaveState(state);
            Emit(ctx, id, "enabled");
            return Result(true, "enabled");
        }
        else
        {
            if (rec.State == "disabled") return Result(true, "disabled");
            if (rec.State != "enabled" && rec.State != "installed")
            {
                return Result(false, rec.State, "bad_request");
            }
            ctx.OnDisable?.Invoke(id);
            rec.State = "disabled";
            rec.Error = "";
            ModuleHost.SaveState(state);
            Emit(ctx, id, "disabled");
            return Result(true, "disabled");
        }
    }
}
