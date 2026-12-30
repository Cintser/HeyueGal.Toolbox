using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

namespace HeyueGal.Toolbox.Services;

/// <summary>进程内模块接口（候选 II）：模块程序集实现该接口，由宿主经 ALC 加载。</summary>
public interface IModule
{
    string Id { get; }
    string Name { get; }
    string Version { get; }

    void Initialize(ModuleInitContext context);

    bool Health();

    string Handle(string method, string paramsJson);
}

public class ModuleInitContext
{
    public string HostVersion { get; set; } = "";
    public string ModuleDir { get; set; } = "";
    public string DataDir { get; set; } = "";
}

/// <summary>进程内模块宿主骨架（ALC 加载 + 按 entryType 实例化）。PoC 用，不接真实安装流程。</summary>
public static class ModuleInProcHost
{
    private class ModuleAlc : AssemblyLoadContext
    {
        private readonly string _dir;
        public ModuleAlc(string name, string dir) : base(name, isCollectible: true) { _dir = dir; }
        protected override Assembly Load(AssemblyName assemblyName)
        {
            var path = Path.Combine(_dir, assemblyName.Name + ".dll");
            return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
        }
    }

    private static readonly Dictionary<string, (ModuleAlc alc, IModule mod)> Loaded = new(StringComparer.Ordinal);

    public static bool IsLoaded(string id) => Loaded.ContainsKey(id);

    public static string Load(string id, string moduleDir, string entryFile, string entryType, string dataDir, string hostVersion)
    {
        try
        {
            if (Loaded.ContainsKey(id)) return "";
            var entry = Path.Combine(moduleDir, entryFile);
            if (!File.Exists(entry)) return "module_start_failed";
            var alc = new ModuleAlc("hy-mod-" + id, moduleDir);
            var asm = alc.LoadFromAssemblyPath(entry);
            var type = asm.GetType(entryType, throwOnError: false);
            if (type == null || !typeof(IModule).IsAssignableFrom(type)) { alc.Unload(); return "module_init_failed"; }
            var mod = (IModule)Activator.CreateInstance(type);
            mod.Initialize(new ModuleInitContext { HostVersion = hostVersion, ModuleDir = moduleDir, DataDir = dataDir });
            if (!mod.Health()) { alc.Unload(); return "module_health_failed"; }
            Loaded[id] = (alc, mod);
            return "";
        }
        catch (Exception ex)
        {
            Logger.Write("inproc load " + id + " failed: " + ex.Message);
            return "module_start_failed";
        }
    }

    public static string Call(string id, string method, string paramsJson)
    {
        if (!Loaded.TryGetValue(id, out var item)) return null;
        try { return item.mod.Handle(method, paramsJson); }
        catch (Exception ex) { Logger.Write("inproc call " + id + "." + method + " failed: " + ex.Message); return null; }
    }

    public static void Unload(string id)
    {
        if (Loaded.TryGetValue(id, out var item))
        {
            Loaded.Remove(id);
            try { item.alc.Unload(); } catch { }
        }
    }

    public static void UnloadAll()
    {
        foreach (var id in new List<string>(Loaded.Keys)) Unload(id);
    }
}
