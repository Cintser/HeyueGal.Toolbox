using System.Text;
using System.Text.Json;

internal sealed class ModuleError(string message) : Exception(message);

internal static class ModuleRpc
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Required(this JsonElement p, string key) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
        ? v.GetString()! : throw new ModuleError("invalid_" + key);

    public static int Number(this JsonElement p, string key, int min, int max, int? fallback = null)
    {
        if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty(key, out var field))
        {
            if (field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out int value) && value >= min && value <= max) return value;
        }
        else if (fallback.HasValue) return fallback.Value;
        throw new ModuleError("invalid_" + key);
    }

    public static string LocalName(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length < 3 || !char.IsAsciiLetter(value[0]) || value[1] != ':' || !Path.IsPathFullyQualified(value) || value.AsSpan(2).Contains(':')) throw new ModuleError("invalid_path");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        if (Path.GetPathRoot(full) == full || new DriveInfo(Path.GetPathRoot(full)!).DriveType == DriveType.Network) throw new ModuleError("invalid_path");
        return full;
    }

    public static string LocalPath(string value)
    {
        var full = LocalName(value);
        for (string? s = full; s != null; s = Path.GetDirectoryName(s))
            if ((File.GetAttributes(s) & FileAttributes.ReparsePoint) != 0) throw new ModuleError("linked_path");
        return full;
    }

    public static string Data()
    {
        var dir = LocalPath(Environment.GetEnvironmentVariable("HY_MODULE_DATA") ?? "");
        return Directory.Exists(dir) ? dir : throw new ModuleError("invalid_data_dir");
    }

    public static void Save(string target, object value, bool replace = false)
    {
        var temp = Path.Combine(Path.GetDirectoryName(target)!, Guid.NewGuid().ToString("N") + ".tmp");
        var created = false;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                JsonSerializer.Serialize(output, value, Json);
                output.Flush(true);
            }
            File.Move(temp, target, replace);
            created = false;
        }
        finally { if (created) File.Delete(temp); }
    }

    public static async Task Run(string moduleId, string name, Func<string, JsonElement, object> handle)
    {
        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        var ready = false;
        Task work = Task.CompletedTask;
        void Send(object reply) => Console.WriteLine(JsonSerializer.Serialize(reply, Json));
        void Fail(int id, int code, string message) => Send(new { jsonrpc = "2.0", id, error = new { code, message } });
        void Ok(int id, object result) => Send(new { jsonrpc = "2.0", id, result });
        while (Console.ReadLine() is { } line)
        {
            int id = 0;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var req = doc.RootElement;
                if (req.ValueKind != JsonValueKind.Object || !req.TryGetProperty("id", out var rid) || rid.ValueKind != JsonValueKind.Number || !rid.TryGetInt32(out id) || req.Required("jsonrpc") != "2.0") throw new ModuleError("invalid_request");
                var method = req.Required("method");
                var p = req.TryGetProperty("params", out var args) ? args.Clone() : default;
                if (method == "shutdown") { await work; Ok(id, new { ok = true }); return; }
                if (method == "hello")
                {
                    ready = false;
                    if (p.Required("moduleId") != moduleId || Environment.GetEnvironmentVariable("HY_MODULE_ID") != moduleId || !p.TryGetProperty("apiVersion", out var av) || av.ValueKind != JsonValueKind.Number || !av.TryGetInt32(out var apiVersion) || apiVersion != 1) throw new ModuleError("incompatible_host");
                    ready = true;
                    Ok(id, new { moduleId, name, apiVersion, version = typeof(ModuleRpc).Assembly.GetName().Version!.ToString(3) });
                }
                else if (!ready) Fail(id, -32000, "not_initialized");
                else if (method == "health") Ok(id, new { status = "ok" });
                else
                {
                    await work;
                    work = Task.Run(() =>
                    {
                        try { Ok(id, handle(method, p)); }
                        catch (ModuleError ex) { Fail(id, -32001, ex.Message); }
                        catch (NotSupportedException) { Fail(id, -32601, "method_not_found"); }
                        catch (JsonException) { Fail(id, -32002, "invalid_data"); }
                        catch (Exception) { Fail(id, -32003, "operation_failed"); }
                    });
                }
            }
            catch (JsonException) { Fail(id, -32700, "parse_error"); }
            catch (ModuleError ex) { Fail(id, -32600, ex.Message); }
        }
        await work;
    }
}
