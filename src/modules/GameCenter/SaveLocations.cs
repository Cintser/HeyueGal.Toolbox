using System.Text.Json;
using System.Text.Json.Nodes;

// Discovery reads metadata only. Never turn a path supplied by the page into a backup source.
internal sealed class SaveLocations
{
    private sealed record Source(string Path, bool Folder);
    private sealed record Choice(string Id, string Path, bool Folder, string Reason, bool Remembered,
        int Count, long Size, DateTime? Modified, bool HasSaveFiles);
    private sealed record Ticket(string GameId, int Revision, Source Source, Choice Preview);
    private readonly Dictionary<string, Ticket> tickets = new();
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> SaveDirs = new(Paths) { "savedata", "save", "saves", "save_data", "save-data", "savegame", "savegames", "存档", "セーブデータ" };
    private static readonly HashSet<string> Extensions = new(Paths) { ".sav", ".save", ".lsd", ".rpgsave", ".rmmzsave", ".rvdata2", ".rvdata", ".rxdata", ".ksd", ".asd", ".sl2" };
    private static readonly HashSet<string> Containers = new(Paths) { "game", "www", "data", "user", "userdata", "system", "resources", "app", "saved" };
    private static bool Recoverable(Exception ex) => ex is IOException or UnauthorizedAccessException or ModuleError or JsonException or ArgumentException or NotSupportedException;
    private static bool Flag(JsonElement p, string key) => p.TryGetProperty(key, out var field) && field.ValueKind switch
    {
        JsonValueKind.True => true, JsonValueKind.False => false, _ => throw new ModuleError("invalid_flag")
    };
    // Changing installations invalidates the old association in the same games.json commit.
    private static string Config(Game game) => Path.Combine(ModuleRpc.Data(), "save-source-" + game.Id + (game.SaveBinding == 0 ? "" : "-" + game.SaveBinding) + ".json");
    private static bool Under(string path, string root) => Paths.Equals(path, root) || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    private static bool LooksLikeSave(string path)
    {
        string name = Path.GetFileName(path);
        string ext = Path.GetExtension(name);
        if (ext.Equals(".rvdata2", StringComparison.OrdinalIgnoreCase) || ext.Equals(".rvdata", StringComparison.OrdinalIgnoreCase) || ext.Equals(".rxdata", StringComparison.OrdinalIgnoreCase))
            return name.StartsWith("save", StringComparison.OrdinalIgnoreCase);
        return Extensions.Contains(ext) || Paths.Equals(name, "persistent") ||
            ((name.StartsWith("save", StringComparison.OrdinalIgnoreCase) || name.StartsWith("slot", StringComparison.OrdinalIgnoreCase)) &&
            (name.EndsWith(".dat", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)));
    }
    private static Choice Preview(Game game, Source source, string reason, bool remembered, string id, ref int budget)
    {
        string path = ModuleRpc.LocalPath(source.Path), data = ModuleRpc.Data();
        if (!Paths.Equals(source.Path, path) || Under(path, data) || Under(data, path) || Under(game.Executable, path) || source.Folder != Directory.Exists(path)) throw new ModuleError("invalid_path");
        int count = 0;
        long size = 0;
        DateTime? modified = null;
        bool recognized = false;
        foreach (var (full, _) in SnapshotStore.Sources(path, source.Folder))
        {
            if (--budget < 0) throw new ModuleError("patch_limit");
            var file = new FileInfo(full);
            if (!remembered && (file.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) || file.Extension.Equals(".dll", StringComparison.OrdinalIgnoreCase))) throw new ModuleError("invalid_path");
            count++;
            size += file.Length;
            recognized |= LooksLikeSave(file.Name);
            if (modified == null || file.LastWriteTimeUtc > modified) modified = file.LastWriteTimeUtc;
        }
        return new(id, path, source.Folder, reason, remembered, count, size, modified, recognized);
    }

    // Probe specific names only; never traverse the entire profile, Documents or AppData.
    internal static IEnumerable<string> ProfilePaths(Game game, string documents, string roaming, string local, string home)
    {
        static bool Usable(string s) => !string.IsNullOrWhiteSpace(s) && s.Length is >= 2 and <= 128 && s.TrimEnd(' ', '.') == s &&
            s.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !new[] { "game", "games", "start", "launcher", "data", "save", "system", "user", "main", "setup", "play", "bin", "win64", "win32", "www" }.Contains(s, Paths);
        string stem = Path.GetFileNameWithoutExtension(game.Executable);
        var names = new[] { game.Name, Path.GetFileName(Path.GetDirectoryName(game.Executable)!), stem,
            System.Text.RegularExpressions.Regex.Replace(stem, @"(?i)[_\- ]?(chs|cht|zh-cn|简中|汉化版)$", "") }.Where(Usable).Distinct(Paths);
        string Child(string root, string name) => string.IsNullOrWhiteSpace(root) ? "" : Path.Combine(root, name);
        var roots = new[] { documents, Child(documents,"My Games"), Child(home,"Saved Games"), roaming, Child(roaming,"RenPy"), local, Child(home,"AppData\\LocalLow") };
        foreach (string root in roots.Where(Path.IsPathFullyQualified).Distinct(Paths))
            foreach (string name in names)
            {
                yield return Path.Combine(root, name);
                if (Usable(game.Developer)) yield return Path.Combine(root, game.Developer, name);
            }
    }

    private object Discover(Game game, bool system)
    {
        tickets.Clear();
        var choices = new List<Choice>();
        var seen = new HashSet<string>(Paths);
        bool partial = false, invalid = false;
        int budget = 24000, entries = 4096;
        string? pinned = null;
        void Offer(Source source, string reason, bool remembered = false, bool requireEvidence = false)
        {
            if (choices.Count >= 32 || budget <= 0) { partial = true; return; }
            if (!seen.Add(source.Path)) return;
            try
            {
                var item = Preview(game, source, reason, remembered, Guid.NewGuid().ToString("N"), ref budget);
                if (requireEvidence && !item.HasSaveFiles) return;
                choices.Add(item);
                if (item.Count > 0) tickets.Add(item.Id, new(game.Id, game.Revision, source, item));
            }
            catch (Exception ex) when (Recoverable(ex)) { if (remembered) invalid = true; else partial = true; }
        }
        string file = Config(game);
        if (File.Exists(file))
        {
            try
            {
                using var stream = File.OpenRead(ModuleRpc.LocalPath(file));
                if (stream.Length > 131072) throw new ModuleError("invalid_data");
                var source = JsonSerializer.Deserialize<Source>(stream, ModuleRpc.Json);
                if (source != null)
                {
                    pinned = ModuleRpc.LocalName(source.Path);
                    Offer(source, "已记住", true);
                }
            }
            catch (Exception ex) when (Recoverable(ex)) { invalid = true; }
        }
        void Inspect(string folder, bool external, int depth)
        {
            if (entries <= 0 || budget <= 0 || choices.Count >= 32) { partial = true; return; }
            try
            {
                if (!Directory.Exists(folder)) return;
                var children = new List<string>();
                var loose = new List<string>();
                bool hasFolder = false;
                foreach (var item in new DirectoryInfo(ModuleRpc.LocalPath(folder)).EnumerateFileSystemInfos())
                {
                    if (--entries < 0) { partial = true; return; }
                    if ((item.Attributes & (FileAttributes.System | FileAttributes.ReparsePoint | FileAttributes.Hidden)) != 0) continue;
                    if (item is DirectoryInfo)
                    {
                        if (SaveDirs.Contains(item.Name)) { hasFolder = true; Offer(new(item.FullName, true), external ? "系统目录 · 同名游戏" : "游戏目录 · 存档文件夹"); }
                        else if (depth < 2 && Containers.Contains(item.Name)) children.Add(item.FullName);
                    }
                    else if (LooksLikeSave(item.Name)) loose.Add(item.FullName);
                }
                if (external && depth == 0 && loose.Count > 0 && !hasFolder && children.Count == 0)
                    Offer(new(folder, true), "系统目录 · 同名且有存档特征", false, true);
                else foreach (var path in loose.Take(32)) Offer(new(path, false), "疑似存档文件 · 仅备份该文件");
                if (loose.Count > 32 && !external) partial = true;
                foreach (var child in children) Inspect(child, external, depth + 1);
            }
            catch (Exception ex) when (Recoverable(ex)) { partial = true; }
        }
        string root = Path.GetDirectoryName(game.Executable)!;
        bool missing = !Directory.Exists(root);
        if (!missing) Inspect(root, false, 0);
        if (system)
        {
            foreach (var dir in ProfilePaths(game, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))
            {
                try { Inspect(ModuleRpc.LocalName(dir), true, 0); }
                catch (Exception ex) when (Recoverable(ex)) { partial = true; }
            }
        }
        return new { items = choices.OrderByDescending(x => x.Remembered).ThenByDescending(x => x.HasSaveFiles).ThenByDescending(x => x.Modified), pinned, invalid, partial, missing };
    }

    internal object Run(Game game, string method, JsonElement p)
    {
        if (method == "save.discover") return Discover(game, Flag(p, "system"));
        if (method == "save.forget")
        {
            ModuleRpc.Save(Config(game), null!, true);
            tickets.Clear();
            return new { forgotten = true };
        }
        bool remember = Flag(p, "remember");
        Source source;
        if (method == "save.backup")
        {
            if (p.TryGetProperty("directory", out _) || p.TryGetProperty("file", out _)) throw new ModuleError("invalid_params");
            if (!tickets.TryGetValue(p.Required("candidate"), out var ticket) || ticket.GameId != game.Id || ticket.Revision != game.Revision) throw new ModuleError("unknown_candidate");
            source = ticket.Source;
            var before = ticket.Preview;
            int budget = 24000;
            try
            {
                if (Preview(game, source, before.Reason, before.Remembered, before.Id, ref budget) != before) throw new ModuleError("save_changed");
            }
            catch (Exception ex) when (Recoverable(ex)) { throw new ModuleError("save_changed"); }
            var fields = JsonSerializer.SerializeToNode(p)!.AsObject();
            fields[source.Folder ? "directory" : "file"] = source.Path;
            p = JsonSerializer.SerializeToElement(fields);
            method = source.Folder ? "save.importFolder" : "save.importFile";
        }
        else
        {
            bool folder = method == "save.importFolder";
            source = new(ModuleRpc.LocalPath(p.Required(folder ? "directory" : "file")), folder);
        }
        object result = SnapshotStore.Run(game, method, p);
        if (!remember) return result;
        try { ModuleRpc.Save(Config(game), source, true); }
        catch (Exception ex) when (Recoverable(ex))
        {
            var response = JsonSerializer.SerializeToNode(result, ModuleRpc.Json)!.AsObject();
            response["rememberFailed"] = true;
            return response;
        }
        return result;
    }
}
