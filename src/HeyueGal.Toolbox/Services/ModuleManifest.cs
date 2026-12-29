using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace HeyueGal.Toolbox.Services;

public class ModuleFileEntry
{
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
}

public class ModuleManifest
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string MinHostVersion { get; set; } = "";
    public string MaxHostVersion { get; set; } = "";
    public int ApiVersion { get; set; }
    public string Publisher { get; set; } = "";
    public List<string> Dependencies { get; set; } = new();
    public List<string> Permissions { get; set; } = new();
    public string Runtime { get; set; } = "";
    public string Entry { get; set; } = "";
    public string EntryType { get; set; } = "";
    public List<string> Args { get; set; } = new();
    public string WebEntry { get; set; } = "";
    public string Icon { get; set; } = "";
    public int DataSchemaVersion { get; set; }
    public List<ModuleFileEntry> Files { get; set; } = new();
}

public static class ModuleManifestParser
{
    public static ModuleManifest Parse(string json, out string errorCode)
    {
        errorCode = "";
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) { errorCode = "bad_request"; return null; }
            var m = new ModuleManifest
            {
                Id = GetStr(r, "id"),
                Name = GetStr(r, "name"),
                Version = GetStr(r, "version"),
                MinHostVersion = GetStr(r, "minHostVersion"),
                MaxHostVersion = GetStr(r, "maxHostVersion"),
                ApiVersion = GetInt(r, "apiVersion"),
                Publisher = GetStr(r, "publisher"),
                Runtime = GetStr(r, "runtime"),
                Entry = GetStr(r, "entry"),
                EntryType = GetStr(r, "entryType"),
                WebEntry = GetStr(r, "webEntry"),
                Icon = GetStr(r, "icon"),
                DataSchemaVersion = GetInt(r, "dataSchemaVersion")
            };
            m.Dependencies = GetStrList(r, "dependencies");
            m.Permissions = GetStrList(r, "permissions");
            m.Args = GetStrList(r, "args");
            if (r.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in files.EnumerateArray())
                {
                    if (f.ValueKind != JsonValueKind.Object) continue;
                    m.Files.Add(new ModuleFileEntry
                    {
                        Path = GetStr(f, "path"),
                        Size = GetLong(f, "size"),
                        Sha256 = GetStr(f, "sha256")
                    });
                }
            }
            errorCode = ValidateStructure(m);
            return errorCode == "" ? m : null;
        }
        catch
        {
            errorCode = "bad_request";
            return null;
        }
    }

    public static string ValidateStructure(ModuleManifest m)
    {
        if (string.IsNullOrEmpty(m.Id) || string.IsNullOrEmpty(m.Name) || string.IsNullOrEmpty(m.Version)) return "bad_request";
        if (m.Runtime != "process" && m.Runtime != "inproc") return "bad_request";
        if (string.IsNullOrEmpty(m.Entry)) return "bad_request";
        if (m.Runtime == "inproc" && string.IsNullOrEmpty(m.EntryType)) return "bad_request";
        if (string.IsNullOrEmpty(m.ApiVersion.ToString()) || m.ApiVersion < 1) return "bad_request";
        if (m.WebEntry.Length > 0 && !m.WebEntry.StartsWith("web/", StringComparison.OrdinalIgnoreCase)) return "path_invalid";
        if (m.WebEntry.Length > 0 && !m.Files.Any(f => string.Equals(f.Path, m.WebEntry, StringComparison.OrdinalIgnoreCase))) return "path_invalid";

        var paths = new List<string>();
        foreach (var f in m.Files)
        {
            var e = ModulePathSafety.ValidatePath(f.Path);
            if (e != null) return e;
            if (f.Size < 0 || string.IsNullOrEmpty(f.Sha256) || f.Sha256.Length != 64) return "bad_request";
            paths.Add(f.Path);
        }
        var dupOrCase = ModulePathSafety.ValidatePathSet(paths);
        if (dupOrCase != null) return dupOrCase;
        var entryErr = ModulePathSafety.ValidatePath(m.Entry);
        if (entryErr != null) return entryErr;
        return "";
    }

    /// <summary>对账：zip 包内的实际文件集合必须 == files[] ∪ {manifest.json}。</summary>
    public static string ReconcileWithZip(string zipPath, string rootDir, ModuleManifest m)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            if (zip.Entries.Count > ModulePathSafety.MaxEntryCount) return "install_failed";
            var actual = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (var e in zip.Entries)
            {
                if (e.FullName.EndsWith("/")) continue;
                actual.Add(e.FullName.Replace('\\', '/'));
            }
            var expected = new HashSet<string>(m.Files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
            expected.Add("manifest.json");
            if (!actual.SetEquals(expected)) return "integrity_failed";
            foreach (var e in zip.Entries)
            {
                if (e.FullName.EndsWith("/")) continue;
                total += e.Length;
                if (e.Length > ModulePathSafety.MaxEntrySize || total > ModulePathSafety.MaxTotalSize) return "install_failed";
                if (e.CompressedLength > 0 && e.Length / (double)e.CompressedLength > ModulePathSafety.MaxCompressionRatio && e.Length > 32 * 1024 * 1024) return "install_failed";
                var pathErr = ModulePathSafety.ValidateUnderRoot(rootDir, e.FullName);
                if (pathErr != null) return pathErr;
            }
            foreach (var f in m.Files)
            {
                var e = zip.GetEntry(f.Path.Replace('/', '/'));
                if (e == null) return "integrity_failed";
                if (e.Length != f.Size) return "integrity_failed";
                using var s = e.Open();
                using var sha = SHA256.Create();
                var h = Convert.ToHexString(sha.ComputeHash(s)).ToLowerInvariant();
                if (!string.Equals(h, f.Sha256, StringComparison.OrdinalIgnoreCase)) return "integrity_failed";
            }
            return "";
        }
        catch
        {
            return "integrity_failed";
        }
    }

    private static string GetStr(JsonElement r, string n) => r.TryGetProperty(n, out var el) && el.ValueKind == JsonValueKind.String ? (el.GetString() ?? "") : "";
    private static int GetInt(JsonElement r, string n) => r.TryGetProperty(n, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var v) ? v : 0;
    private static long GetLong(JsonElement r, string n) => r.TryGetProperty(n, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var v) ? v : 0;
    private static List<string> GetStrList(JsonElement r, string n)
    {
        var list = new List<string>();
        if (r.TryGetProperty(n, out var el) && el.ValueKind == JsonValueKind.Array)
            foreach (var x in el.EnumerateArray()) if (x.ValueKind == JsonValueKind.String) list.Add(x.GetString() ?? "");
        return list;
    }
}
