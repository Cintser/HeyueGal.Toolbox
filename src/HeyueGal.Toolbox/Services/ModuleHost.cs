using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace HeyueGal.Toolbox.Services;

public enum ModuleState
{
    NotInstalled,
    Installed,
    Starting,
    Running,
    Stopping,
    Stopped,
    Updating,
    Uninstalling,
    Error,
    Disabled,
    Crashed
}

public class ModuleInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string State { get; set; } = "not_installed";
    public string Runtime { get; set; } = "";
    public string Icon { get; set; } = "";
    public int NavOrder { get; set; }
    public string WebEntry { get; set; } = "";
    public string RuntimeState { get; set; } = "";
    public string Error { get; set; } = "";
}

public class ModuleListResult
{
    public List<ModuleInfo> Modules { get; set; } = new();
}

public class ModuleStateRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string State { get; set; } = "not_installed";
    public string Runtime { get; set; } = "";
    public string Icon { get; set; } = "";
    public int NavOrder { get; set; }
    public string WebEntry { get; set; } = "";
    public string Error { get; set; } = "";
}

public class ModuleStateFile
{
    public int Schema { get; set; } = 1;
    public List<ModuleStateRecord> Modules { get; set; } = new();
}

public static class ModuleHost
{
    private static readonly JsonSerializerOptions Opt = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static bool Enabled => false;

    public static string StateFileOverride { get; set; }

    public static string StateFile => string.IsNullOrEmpty(StateFileOverride) ? Path.Combine(AppPaths.DataDir, "modules-state.json") : StateFileOverride;

    public static ModuleStateFile LoadState()
    {
        try
        {
            if (File.Exists(StateFile))
            {
                var st = JsonSerializer.Deserialize<ModuleStateFile>(File.ReadAllText(StateFile), Opt);
                if (st != null) return st;
            }
        }
        catch
        {
        }
        return new ModuleStateFile();
    }

    public static void SaveState(ModuleStateFile state)
    {
        try
        {
            File.WriteAllText(StateFile, JsonSerializer.Serialize(state, Opt));
        }
        catch
        {
        }
    }

    public static ModuleListResult List()
    {
        var st = LoadState();
        var res = new ModuleListResult();
        if (st.Modules == null) return res;
        foreach (var m in st.Modules.OrderBy(x => x.NavOrder).ThenBy(x => x.Id, StringComparer.Ordinal))
        {
            res.Modules.Add(new ModuleInfo
            {
                Id = m.Id,
                Name = m.Name,
                Version = m.Version,
                State = string.IsNullOrEmpty(m.State) ? "not_installed" : m.State,
                Runtime = m.Runtime,
                Icon = m.Icon,
                NavOrder = m.NavOrder,
                WebEntry = m.WebEntry,
                RuntimeState = "",
                Error = m.Error ?? ""
            });
        }
        return res;
    }
}
