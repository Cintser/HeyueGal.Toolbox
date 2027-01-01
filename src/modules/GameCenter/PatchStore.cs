using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

// Keep the original patchId manifest field for compatibility. The store root separates the two kinds.
internal static class SnapshotStore
{
    private const int MaxFiles = 20000;
    private const long MaxBytes = 16L * 1024 * 1024 * 1024;
    private sealed record Item(string Path, long Size, string Hash);
    private sealed record Snapshot(string GameId, string PatchId, string Name, string Version, string Note, DateTimeOffset Created, List<Item> Files);
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool MakeDirectoryNative(string path, IntPtr security);

    // ModuleRpc has already limited all parents to absolute local drive paths.
    private static bool MakeDirectory(string path, IntPtr security) =>
        MakeDirectoryNative(@"\\?\" + Path.GetFullPath(path), security);

    private static string Folder(string root, string name)
    {
        var path = Path.Combine(root, name);
        Directory.CreateDirectory(path);
        return ModuleRpc.LocalPath(path);
    }

    private static bool Within(string path, string root) => Paths.Equals(path, root) || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static string Text(JsonElement p, string key, int max, string fallback = "")
    {
        if (!p.TryGetProperty(key, out var v)) return fallback;
        if (v.ValueKind != JsonValueKind.String) throw new ModuleError("invalid_label");
        string s = v.GetString()!.Trim();
        if (s.Length > max || s.Any(char.IsControl)) throw new ModuleError("invalid_label");
        return s.Length == 0 ? fallback : s;
    }

    private static string[] Parts(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 1024) throw new ModuleError("invalid_patch_path");
        var parts = path.Split('/');
        if (parts.Length > 32) throw new ModuleError("invalid_patch_path");
        foreach (var part in parts)
        {
            if (part.Length is 0 or > 255 || part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new ModuleError("invalid_patch_path");
            var stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && "0123456789¹²³".Contains(stem[3]))) throw new ModuleError("invalid_patch_path");
        }
        return parts;
    }

    private static string Digest(string path, long size)
    {
        using var stream = File.OpenRead(ModuleRpc.LocalPath(path));
        if (stream.Length != size) throw new ModuleError("patch_damaged");
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static object Summary(Snapshot s, bool archived) => new { s.PatchId, s.Name, s.Version, s.Note, s.Created, count = s.Files.Count, size = s.Files.Sum(x => x.Size), archived };

    private static Snapshot Read(string dir, string game, string id)
    {
        var meta = ModuleRpc.LocalPath(Path.Combine(ModuleRpc.LocalPath(dir), "manifest.json"));
        using var input = File.OpenRead(meta);
        if (input.Length > 32L * 1024 * 1024) throw new ModuleError("patch_damaged");
        var proof = ModuleRpc.LocalPath(Path.Combine(dir, "manifest.sha256"));
        if (new FileInfo(proof).Length != 64 || File.ReadAllText(proof) != Convert.ToHexString(SHA256.HashData(input))) throw new ModuleError("patch_damaged");
        input.Position = 0;
        var s = JsonSerializer.Deserialize<Snapshot>(input, ModuleRpc.Json);
        if (s == null || s.GameId != game || s.PatchId != id || s.Files == null || s.Files.Count is 0 or > MaxFiles || string.IsNullOrWhiteSpace(s.Name) || s.Name.Length > 255 || s.Note == null || s.Note.Length > 256 || s.Version == null || s.Version.Length > 64) throw new ModuleError("patch_damaged");
        long remaining = MaxBytes;
        var names = new HashSet<string>(Paths);
        foreach (var item in s.Files)
        {
            if (item == null || item.Size < 0 || item.Size > remaining || item.Hash?.Length != 64 || !names.Add(item.Path)) throw new ModuleError("patch_damaged");
            Parts(item.Path);
            remaining -= item.Size;
        }
        return s;
    }

    internal static IEnumerable<(string Full, string Relative)> Sources(string source, bool folder)
    {
        if (!folder) { yield return (source, Path.GetFileName(source)); yield break; }
        var pending = new Queue<string>();
        pending.Enqueue(source);
        int visited = 0;
        while (pending.TryDequeue(out var dir))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(ModuleRpc.LocalPath(dir)))
            {
                if (++visited > MaxFiles * 2) throw new ModuleError("patch_limit");
                string relative = Path.GetRelativePath(source, entry).Replace('\\', '/');
                Parts(relative);
                string path = ModuleRpc.LocalPath(entry);
                if (Directory.Exists(path)) pending.Enqueue(path);
                else yield return (path, relative);
            }
        }
    }

    private sealed class Stage : IDisposable
    {
        public string Root { get; }
        private readonly Stack<string> files = new();
        private readonly Stack<string> dirs = new();
        private bool committed;
        public Stage(string parent)
        {
            Root = Path.Combine(parent, ".hy-pending-" + Guid.NewGuid().ToString("N"));
            if (!MakeDirectory(Root, IntPtr.Zero)) throw new ModuleError("patch_write_failed");
            dirs.Push(Root);
        }
        public string FilePath(string relative)
        {
            var parts = Parts(relative);
            string dir = ModuleRpc.LocalPath(Root);
            foreach (var part in parts[..^1])
            {
                dir = Path.Combine(dir, part);
                if (MakeDirectory(dir, IntPtr.Zero)) dirs.Push(dir);
                else if (!Directory.Exists(dir)) throw new ModuleError("patch_write_failed");
                ModuleRpc.LocalPath(dir);
            }
            var target = Path.Combine(dir, parts[^1]);
            if (File.Exists(target) || Directory.Exists(target)) throw new ModuleError("patch_conflict");
            return target;
        }
        public string Copy(string source, string relative)
        {
            var dest = FilePath(relative);
            File.Copy(ModuleRpc.LocalPath(source), dest, false);
            files.Push(dest);
            return dest;
        }
        public void Write(string relative, byte[] bytes)
        {
            string dest = FilePath(relative);
            using var stream = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            files.Push(dest);
            stream.Write(bytes);
            stream.Flush(true);
        }
        public void Commit(string destination)
        {
            ModuleRpc.LocalPath(Root);
            Directory.Move(Root, destination);
            committed = true;
        }
        public void Dispose()
        {
            if (committed) return;
            foreach (var file in files)
            {
                try { File.Delete(ModuleRpc.LocalPath(file)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ModuleError) { }
            }
            foreach (var dir in dirs)
            {
                try { Directory.Delete(ModuleRpc.LocalPath(dir), false); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ModuleError) { }
            }
        }
    }

    private static object Import(Game game, string dir, JsonElement p, bool folder)
    {
        string source = ModuleRpc.LocalPath(p.Required(folder ? "directory" : "file"));
        if (folder ? !Directory.Exists(source) : !File.Exists(source)) throw new ModuleError("invalid_path");
        string data = ModuleRpc.Data();
        if (Within(source, data) || Within(data, source) || Within(game.Executable, source)) throw new ModuleError("patch_overlap");
        string id = Guid.NewGuid().ToString("N");
        var list = new List<Item>();
        var snap = new Snapshot(game.Id, id, Text(p, "name", 128, Path.GetFileName(source)), Text(p, "version", 64), Text(p, "note", 256), DateTimeOffset.UtcNow, list);
        using var stage = new Stage(dir);
        long remaining = MaxBytes;
        var seen = new HashSet<string>(Paths);
        foreach (var (full, relative) in Sources(source, folder))
        {
            Parts(relative);
            if (!seen.Add(relative)) throw new ModuleError("patch_conflict");
            using var input = File.OpenRead(ModuleRpc.LocalPath(full));
            long length = input.Length;
            if (list.Count >= MaxFiles || length > remaining) throw new ModuleError("patch_limit");
            remaining -= length;
            string hash = Convert.ToHexString(SHA256.HashData(input));
            string dest = stage.Copy(full, $"{list.Count:D6}.bin");
            if (Digest(dest, length) != hash) throw new ModuleError("patch_damaged");
            list.Add(new Item(relative, length, hash));
        }
        if (list.Count == 0) throw new ModuleError("empty_patch");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(snap, ModuleRpc.Json);
        if (bytes.Length > 32L * 1024 * 1024) throw new ModuleError("patch_limit");
        stage.Write("manifest.json", bytes);
        stage.Write("manifest.sha256", System.Text.Encoding.ASCII.GetBytes(Convert.ToHexString(SHA256.HashData(bytes))));
        stage.Commit(Path.Combine(dir, id));
        return Summary(snap, false);
    }

    private static object CheckFiles(Snapshot s, string dir, string? parent, bool save)
    {
        if (parent != null && (!Directory.Exists(parent) || Within(parent, ModuleRpc.Data()))) throw new ModuleError("patch_overlap");
        using var stage = parent == null ? null : new Stage(parent);
        for (int i = 0; i < s.Files.Count; i++)
        {
            var item = s.Files[i];
            string source = Path.Combine(dir, $"{i:D6}.bin");
            if (!File.Exists(source) || Digest(source, item.Size) != item.Hash) throw new ModuleError("patch_damaged");
            if (stage != null && Digest(stage.Copy(source, item.Path), item.Size) != item.Hash) throw new ModuleError("patch_damaged");
        }
        if (stage == null) return new { verified = true, count = s.Files.Count };
        string root = Path.Combine(parent!, (save ? "存档-" : "补丁-") + s.PatchId[..8]);
        for (int n = 1; n <= 9999; n++)
        {
            string destination = n == 1 ? root : root + $" ({n})";
            try { stage.Commit(destination); return new { directory = destination, count = s.Files.Count }; }
            catch (IOException) when (File.Exists(destination) || Directory.Exists(destination)) { }
        }
        throw new ModuleError("patch_conflict");
    }

    internal static object Run(Game game, string method, JsonElement p)
    {
        bool save = method.StartsWith("save.", StringComparison.Ordinal);
        string operation = method[(method.IndexOf('.') + 1)..];
        string dir = Folder(Folder(ModuleRpc.Data(), save ? "saves" : "patches"), game.Id);
        using var gate = File.Open(Path.Combine(dir, "store.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (operation == "list")
        {
            var valid = new List<(Snapshot Snap, bool Archived)>();
            var damaged = new List<string>();
            foreach (var path in Directory.EnumerateDirectories(dir))
            {
                string name = Path.GetFileName(path);
                bool archived = name.EndsWith(".archived", StringComparison.Ordinal);
                string key = archived ? name[..^9] : name;
                if (!Guid.TryParseExact(key, "N", out _)) continue;
                try { valid.Add((Read(path, game.Id, key), archived)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ModuleError or JsonException) { damaged.Add(key); }
            }
            return new { items = valid.OrderByDescending(x => x.Snap.Created).Select(x => Summary(x.Snap, x.Archived)), damaged };
        }
        if (operation is "importFile" or "importFolder") return Import(game, dir, p, operation == "importFolder");
        string id = p.Required("patchId");
        if (!Guid.TryParseExact(id, "N", out var guid) || guid.ToString("N") != id) throw new ModuleError("unknown_patch");
        string activePath = Path.Combine(dir, id), oldPath = activePath + ".archived";
        bool old = Directory.Exists(oldPath);
        if (old && Directory.Exists(activePath)) throw new ModuleError("patch_conflict");
        string slot = old ? oldPath : activePath;
        if (!Directory.Exists(slot)) throw new ModuleError("unknown_patch");
        var snap = Read(slot, game.Id, id);
        if (operation == "archive")
        {
            if (!p.TryGetProperty("archived", out var field) || field.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new ModuleError("invalid_flag");
            bool archived = field.GetBoolean();
            if (old != archived) Directory.Move(slot, archived ? oldPath : activePath);
            return Summary(snap, archived);
        }
        if (operation == "inspect")
        {
            int offset = p.Number("offset", 0, snap.Files.Count, 0);
            return new { count = snap.Files.Count, files = snap.Files.Skip(offset).Take(50) };
        }
        if (operation == "verify") return CheckFiles(snap, slot, null, save);
        if (operation == "restore") return CheckFiles(snap, slot, ModuleRpc.LocalPath(p.Required("directory")), save);
        throw new NotSupportedException();
    }
}
