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
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string Warning { get; set; }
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
    public string Registry { get; set; }
    public string Signature { get; set; }
}

public class ModuleStateFile
{
    [System.Text.Json.Serialization.JsonRequired]
    public int Schema { get; set; } = 1;
    [System.Text.Json.Serialization.JsonRequired]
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

    private static readonly object StateGate = new();

    internal static FileStream TryBeginOperation(string id)
    {
        if (!ModuleInstaller.IsValidModuleId(id)) return null;
        var dir = Path.GetDirectoryName(Path.GetFullPath(StateFile));
        Directory.CreateDirectory(dir);
        try
        {
            return new FileStream(Path.Combine(dir, ".module-" + id + ".lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33) { return null; }
    }

    internal static void CommitRecord(ModuleStateRecord record, bool remove = false)
    {
        lock (StateGate)
        {
            using var gate = new System.Threading.Mutex(false, "Local\\HeyueGal.ModuleState.Commit");
            try
            {
                if (!gate.WaitOne(3000)) throw new IOException("模块清单正忙，请稍后重试。");
            }
            catch (System.Threading.AbandonedMutexException) { }
            try
            {
                var state = LoadState();
                var index = state.Modules.FindIndex(m => m.Id == record.Id);
                if (remove)
                {
                    if (index < 0) return;
                    state.Modules.RemoveAt(index);
                }
                else if (index >= 0) state.Modules[index] = record;
                else state.Modules.Add(record);
                SaveState(state);
            }
            finally { gate.ReleaseMutex(); }
        }
    }

    private static void Validate(ModuleStateFile state)
    {
        if (state?.Modules == null) throw new JsonException("模块列表缺失");
        if (state.Schema != 1) throw new InvalidDataException("无法识别模块清单版本，已保留原文件。");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in state.Modules)
        {
            if (m == null || !ModuleInstaller.IsValidModuleId(m.Id) || !ids.Add(m.Id) || string.IsNullOrWhiteSpace(m.State))
                throw new JsonException("模块记录无效或重复");
        }
    }

    private static ModuleStateFile ReadState(string path, out bool missing)
    {
        missing = false;
        try
        {
            var state = JsonSerializer.Deserialize<ModuleStateFile>(File.ReadAllText(path), Opt);
            Validate(state);
            return state;
        }
        catch (FileNotFoundException) { missing = true; return null; }
        catch (JsonException ex)
        {
            Logger.Write("module state invalid: " + path + ": " + ex.Message);
            return null;
        }
    }

    private static void WriteAtomic(string path, byte[] bytes)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Logger.Write("module temp: " + ex.Message); }
        }
    }

    private static ModuleStateFile LoadCore(string path)
    {
        var current = ReadState(path, out var missing);
        if (current != null) return current;
        var backup = ReadState(path + ".bak", out var backupMissing);
        if (backup == null)
        {
            if (missing && backupMissing) return new ModuleStateFile();
            throw new InvalidDataException("模块清单损坏且无可用备份，已保留原文件并暂停模块操作。");
        }
        WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(backup, Opt));
        Logger.Write("module state restored from backup");
        return backup;
    }

    public static ModuleStateFile LoadState()
    {
        lock (StateGate)
        {
            try { return LoadCore(StateFile); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logger.Write("module state read failed: " + ex.Message);
                throw new IOException("无法读取或恢复模块清单，请检查文件占用和目录权限。", ex);
            }
        }
    }

    public static void SaveState(ModuleStateFile state)
    {
        lock (StateGate)
        {
            try
            {
                Validate(state);
                var path = StateFile;
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                LoadCore(path);
                var bytes = JsonSerializer.SerializeToUtf8Bytes(state, Opt);
                WriteAtomic(path, bytes);
                try { WriteAtomic(path + ".bak", bytes); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Logger.Write("module backup refresh failed: " + ex.Message);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                Logger.Write("module state save failed: " + ex.Message);
                throw new IOException("模块清单保存失败，请检查磁盘空间、文件占用和目录权限。", ex);
            }
        }
    }

    public static ModuleListResult List()
    {
        var res = new ModuleListResult();
        ModuleStateFile st;
        try { st = LoadState(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            res.Warning = ex.Message;
            return res;
        }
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
