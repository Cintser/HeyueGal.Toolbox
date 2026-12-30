using System;
using System.Collections.Generic;
using System.Text.Json;
using HeyueGal.Toolbox.Services;

namespace HelloModuleInProc;

public class HelloModule : IModule
{
    private ModuleInitContext _ctx;
    private DateTime _started;

    public string Id => "hellomodule";
    public string Name => "HelloModule(inproc)";
    public string Version => "1.0.0";

    public void Initialize(ModuleInitContext context)
    {
        _ctx = context;
        _started = DateTime.UtcNow;
    }

    public bool Health() => true;

    public string Handle(string method, string paramsJson)
    {
        switch (method)
        {
            case "hello":
                return JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    ["moduleId"] = Id,
                    ["apiVersion"] = 1,
                    ["name"] = Name,
                    ["version"] = Version,
                    ["pid"] = Environment.ProcessId
                });
            case "health":
                return JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    ["status"] = "ok",
                    ["uptimeMs"] = (long)(DateTime.UtcNow - _started).TotalMilliseconds
                });
            case "echo":
                return paramsJson ?? "null";
            default:
                return JsonSerializer.Serialize(new Dictionary<string, object> { ["ok"] = false, ["error"] = "method_not_found" });
        }
    }
}
