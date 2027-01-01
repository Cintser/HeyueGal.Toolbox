using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace HelloModule;

internal static class Program
{
    private static readonly DateTime Started = DateTime.UtcNow;

    private static int Main()
    {
        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            Console.InputEncoding = new UTF8Encoding(false);
        }
        catch
        {
        }
        string line;
        while ((line = Console.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (!root.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number)
                {
                    continue;
                }
                int id = idEl.GetInt32();
                var method = root.TryGetProperty("method", out var mEl) && mEl.ValueKind == JsonValueKind.String ? (mEl.GetString() ?? "") : "";
                JsonElement pr = default;
                bool hasParams = root.TryGetProperty("params", out pr) && pr.ValueKind == JsonValueKind.Object;
                switch (method)
                {
                    case "hello":
                        Reply(id, new
                        {
                            moduleId = Env("HY_MODULE_ID"),
                            apiVersion = hasParams && pr.TryGetProperty("apiVersion", out var av) && av.ValueKind == JsonValueKind.Number ? av.GetInt32() : 1,
                            name = "HelloModule",
                            version = "1.0.0",
                            pid = Environment.ProcessId,
                            dataDir = Env("HY_MODULE_DATA")
                        });
                        break;
                    case "health":
                        if (File.Exists(Path.Combine(Env("HY_MODULE_DATA"),"no-reply"))) break;
                        Reply(id, new { status = File.Exists(Path.Combine(Env("HY_MODULE_DATA"),"unhealthy")) ? "bad" : "ok", uptimeMs = (long)(DateTime.UtcNow - Started).TotalMilliseconds });
                        break;
                    case "echo":
                        Console.Out.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":" + (hasParams && pr.TryGetProperty("value", out var v) ? v.GetRawText() : "null") + "}");
                        Console.Out.Flush();
                        break;
                    case "shutdown":
                        Reply(id, new { ok = true });
                        return 0;
                    default:
                        Error(id, -32601, "method_not_found");
                        break;
                }
            }
            catch (Exception ex)
            {
                try { Console.Error.WriteLine("hello-module error: " + ex.Message); } catch { }
            }
        }
        return 0;
    }

    private static string Env(string name) => Environment.GetEnvironmentVariable(name) ?? "";

    private static void Reply(int id, object result)
    {
        var json = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result });
        Console.Out.WriteLine(json);
        Console.Out.Flush();
    }

    private static void Error(int id, int code, string message)
    {
        var json = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, error = new { code, message } });
        Console.Out.WriteLine(json);
        Console.Out.Flush();
    }
}
