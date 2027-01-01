using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace HeyueGal.Toolbox.Services;

internal sealed class ModulePageSource
{
    private readonly string _root;
    private readonly ModuleFileEntry[] _files;
    private readonly HashSet<string> _grants;
    private int _busy;
    private readonly string _origin = "https://mod-" + Guid.NewGuid().ToString("N") + ".invalid/";
    internal string Id { get; }
    internal string Entry { get; }
    internal string Url => Address(Entry);
    internal bool Current => ReferenceEquals(ModuleSupervisor.Page(Id), this);

    private ModulePageSource(ModuleManifest manifest, string root)
    {
        Id = manifest.Id;
        Entry = manifest.WebEntry;
        _root = root;
        _grants = new HashSet<string>(manifest.Permissions, StringComparer.Ordinal);
        _files = manifest.Files.Where(f => f.Path.Replace('\\', '/').StartsWith("web/", StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    internal static ModulePageSource Create(ModuleManifest verified, string root)
    {
        if (verified == null || string.IsNullOrEmpty(verified.WebEntry) || Mime(verified.WebEntry) != "text/html"
            || !verified.WebEntry.StartsWith("web/", StringComparison.OrdinalIgnoreCase)
            || !verified.Files.Any(f => f.Path.Equals(verified.WebEntry, StringComparison.OrdinalIgnoreCase))) return null;
        return new ModulePageSource(verified, root);
    }

    private string Address(string path) => _origin + string.Join("/", path.Replace('\\', '/').Split('/').Skip(1).Select(Uri.EscapeDataString));

    private static string Mime(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".htm" or ".html" => "text/html",
        ".css" => "text/css",
        ".mjs" or ".js" => "text/javascript",
        ".json" => "application/json",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".webp" => "image/webp",
        ".gif" => "image/gif",
        ".svg" => "image/svg+xml",
        ".ico" => "image/x-icon",
        ".woff" => "font/woff",
        ".woff2" => "font/woff2",
        ".ttf" => "font/ttf",
        _ => null
    };

    internal Dictionary<string, (string Type, byte[] Bytes)> ReadAssets(CancellationToken token)
    {
        var assets = new Dictionary<string, (string, byte[])>(StringComparer.OrdinalIgnoreCase);
        long remaining = 64L * 1024 * 1024;
        foreach (var f in _files)
        {
            token.ThrowIfCancellationRequested();
            var type = Mime(f.Path);
            if (type == null) continue;
            if (f.Size < 0 || f.Size > remaining || ModulePathSafety.ValidateUnderRoot(_root, f.Path) != null) throw new InvalidDataException();
            var path = _root;
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
            foreach (var part in f.Path.Replace('\\', '/').Split('/'))
            {
                path = Path.Combine(path, part);
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
            }
            using var stream = File.OpenRead(path);
            if (stream.Length != f.Size) throw new InvalidDataException();
            var bytes = new byte[(int)f.Size];
            stream.ReadExactly(bytes);
            if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(f.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
            assets.Add(Address(f.Path), (type, bytes));
            remaining -= bytes.Length;
        }
        if (!assets.TryGetValue(Url, out var entry) || entry.Item2.Length == 0) throw new InvalidDataException();
        return assets;
    }

    internal string Reply(string source, string json, string version) => ReplyAsync(source, json, version, null, null).GetAwaiter().GetResult();

    internal async Task<string> ReplyAsync(string source, string json, string version, Func<string, string> pick, Func<bool> active)
    {
        if (source != Url) return null;
        return await DispatchAsync(json, version, pick, active);
    }

    internal async Task<string> DispatchAsync(string json, string version, Func<string, string> pick, Func<bool> active,
        Func<string, JsonElement, JsonElement, string> gameAction = null)
    {
        if (string.IsNullOrEmpty(json) || json.Length > (Id is "gamecenter" or "translation" ? 262144 : 4096)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("source", out var tag) || tag.GetString() != "hy-module"
                || !r.TryGetProperty("id", out var id) || id.GetString() != Id
                || !r.TryGetProperty("requestId", out var n) || !n.TryGetInt32(out int requestId) || requestId < 0) return null;
            string Error(string error) => JsonSerializer.Serialize(new { source = "hy-host", id = Id, requestId, ok = false, error });
            string Success(object data) => JsonSerializer.Serialize(new { source = "hy-host", id = Id, requestId, ok = true, data });
            if (!r.TryGetProperty("action", out var action) || !_grants.Contains(action.GetString())) return Error("permission_denied");
            string method = action.GetString();
            if (method == "app.info") return Success(new { version });
            string allowed = (Id, method) switch
            {
                ("gamecenter", "library.scan") => "",
                ("gamecenter", "library.add") => "candidate",
                ("gamecenter", "library.pick") => "",
                ("gamecenter", "library.attach") => "candidate gameId revision",
                ("gamecenter", "library.remove" or "library.restore") => "gameId revision",
                ("gamecenter", "library.query") => "keyword tags status hidden favorite available offset limit removed",
                ("gamecenter", "library.update") => "id revision changes",
                ("gamecenter", "library.launch" or "library.reveal") when gameAction != null => "gameId revision",
                ("gamecenter", "patch.list" or "save.list" or "save.forget") => "gameId",
                ("gamecenter", "save.discover") => "gameId system",
                ("gamecenter", "save.backup") => "gameId candidate name version note remember",
                ("gamecenter", "save.importFolder" or "save.importFile") => "gameId name version note remember",
                ("gamecenter", "patch.importFolder" or "patch.importFile") => "gameId name version note",
                ("gamecenter", "patch.inspect" or "save.inspect") => "gameId patchId offset",
                ("gamecenter", "patch.verify" or "patch.restore" or "save.verify" or "save.restore") => "gameId patchId",
                ("gamecenter", "patch.archive" or "save.archive") => "gameId patchId archived",
                ("translation", "text.extract") => "encoding",
                ("translation", "text.page") => "draftId offset limit search",
                ("translation", "text.review") => "draftId offset limit search issue",
                ("translation", "text.lookup") => "draftId original",
                ("translation", "text.terms") => "draftId revision terms",
                ("translation", "text.edit") => "draftId revision edits",
                ("translation", "text.export") => "draftId",
                _ => null
            };
            if (allowed == null || active == null || !active() || !Current) return Error("permission_denied");
            var args = new Dictionary<string, object>(StringComparer.Ordinal);
            if (!r.TryGetProperty("params", out var fields) || fields.ValueKind != JsonValueKind.Object) return Error("invalid_params");
            var names = allowed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            foreach (var f in fields.EnumerateObject())
                if (!names.Contains(f.Name, StringComparer.Ordinal) || !args.TryAdd(f.Name, f.Value.Clone())) return Error("invalid_params");
            if (Interlocked.Exchange(ref _busy, 1) != 0) return Error("busy");
            try
            {
                bool folder = method is "library.scan" or "patch.importFolder" or "patch.restore" or "save.importFolder" or "save.restore";
                if (folder || method is "library.pick" or "text.extract" or "patch.importFile" or "save.importFile")
                {
                    var path = pick(method);
                    if (string.IsNullOrEmpty(path)) return Error("cancelled");
                    if (!active() || !Current) return null;
                    args.Add(folder ? "directory" : "file", path);
                }
                var result = await Task.Run(() => ModuleSupervisor.CallPage(this, method, args));
                if (!active() || !Current) return null;
                if (string.IsNullOrEmpty(result)) return Error("unavailable");
                using var answer = JsonDocument.Parse(result);
                var data = answer.RootElement;
                if (data.ValueKind != JsonValueKind.Object) return Error("operation_failed");
                if (data.TryGetProperty("__error", out var err)) return Error(err.TryGetProperty("message", out var msg) ? msg.GetString() : "operation_failed");
                if (gameAction != null && Id == "gamecenter" && method is "library.query" or "library.launch" or "library.reveal")
                {
                    string failure = gameAction(method, fields, data);
                    if (failure != null) return Error(failure);
                    if (method != "library.query") return Success(new { requested = true });
                }
                return Success(data);
            }
            catch (Exception) { return Error("operation_failed"); }
            finally { Volatile.Write(ref _busy, 0); }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }
}
