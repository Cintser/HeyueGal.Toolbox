using System.Text.RegularExpressions;

// Only the last successful scan issues launcher IDs. No executable contents are read.
internal sealed class GameDiscovery
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private const int MaxFiles = 500, MaxEntries = 30000, MaxDepth = 5;
    private static readonly Regex Tool = new(@"^(?:unins(?:tall)?|setup|install(?:er)?|vc_?redist|dxsetup|config(?:uration)?|settings?|update[r]?|patch(?:er)?|delfile|bgi_config|krz_xp3conv|xp3conv|winsetup|uninst)(?:[\W_\d].*|x(?:64|86))?$|^(?:unitycrashhandler|crashreport)|(?:^|[_. -])(?:patch(?:er)?|updater?|setup|installer|config|uninstall)(?:[_. -]|\d|$)|(?:引擎设置|环境设置|系统设置|エンジン設定|環境設定|アンインストール|アップデート|安装补丁|升级补丁|更新补丁|補丁安裝|卸载程序|卸載程式|卸载工具|删除工具)|^(?:设置|設定|卸载|卸載|安装|安裝|补丁|補丁)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Archive = new(@"补丁|補丁|修正パッチ|パッチ集|^(?:patch(?:es)?|backup|bak|tools?|extras?|updates?|修正包|备份|備份|工具|工具箱)(?:[\W_\d].*|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Chinese = new(@"(?:chs|zh[-_]?cn|简中|简体|簡體|汉化版|漢化版)(?:[_. -]?v?\d[\d.]*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private readonly Dictionary<string, Game> candidates = new();
    private sealed record Launcher(string Id, string File, bool ChineseHint);
    private sealed record Other(string Executable, string Reason);
    private sealed record Group(string Id, string Name, string Executable, Launcher[] Choices, object? Existing, bool Conflict);

    public static bool SameFolder(Game a, Game b) => Paths.Equals(Path.GetDirectoryName(a.Executable), Path.GetDirectoryName(b.Executable));

    // A manual choice never shares a ticket with a directory scan.
    private Game? picked;
    public object Pick(string input)
    {
        picked = null;
        string path = ModuleRpc.LocalPath(input);
        if (!File.Exists(path) || !Paths.Equals(Path.GetExtension(path), ".exe") || Path.GetFileName(path).Length <= 4)
            throw new ModuleError("invalid_launcher");
        string folder = Path.GetDirectoryName(path)!;
        string stem = Path.GetFileNameWithoutExtension(path);
        string title = Title(folder, folder, stem, 1, true);
        if (string.IsNullOrWhiteSpace(title)) title = stem;
        if (string.IsNullOrWhiteSpace(title)) throw new ModuleError("invalid_launcher");
        picked = new Game(Guid.NewGuid().ToString("N"), title, path);
        return new { candidate = picked.Id, picked.Name, picked.Executable, warning = Tool.IsMatch(stem) || Archive.IsMatch(Path.GetFileName(folder)) };
    }

    public Game Take(string ticket)
    {
        if (picked == null || picked.Id != ticket) throw new ModuleError("unknown_candidate");
        var game = picked;
        picked = null;
        if (!File.Exists(game.Executable) || ModuleRpc.LocalPath(game.Executable) != game.Executable) throw new ModuleError("candidate_missing");
        return game;
    }

    public Game Resolve(string id, Game? current = null)
    {
        if (!candidates.TryGetValue(id, out var game)) throw new ModuleError("unknown_candidate");
        if (current != null && !SameFolder(current, game)) throw new ModuleError("wrong_folder");
        if (!File.Exists(game.Executable) || ModuleRpc.LocalPath(game.Executable) != game.Executable) throw new ModuleError("candidate_missing");
        return game;
    }

    private static string Title(string dir, string root, string stem, int count, bool uniqueBranch)
    {
        var folder = new DirectoryInfo(dir);
        string name = folder.Name;
        // Prefer the localized wrapper only if it leads to one installation.
        if (uniqueBranch && folder.Parent is { } parent && !Paths.Equals(dir, root) &&
            Regex.IsMatch(parent.Name, "[一-龥]{2}") && !Regex.IsMatch(parent.Name, "^(?:我的)?(?:游戏|遊戲|游戏库|遊戲庫|合集|下载|日系游戏)$") &&
            Regex.IsMatch(name, "[ぁ-ヿ]")) name = parent.Name;
        name = Regex.Replace(name, @"^\s*(?:【PC】|\[PC\])\s*", "", RegexOptions.IgnoreCase).Trim();
        if (name.Length > 1 && (count > 1 || Regex.IsMatch(name, "[一-龥ぁ-ヿ]"))) return name;
        return stem.ToLowerInvariant() is "game" or "start" or "launcher" or "adv" ? folder.Name : stem;
    }

    public object Scan(string input, Func<List<Game>> readLibrary)
    {
        candidates.Clear();
        var root = ModuleRpc.LocalPath(input);
        if (!Directory.Exists(root)) throw new ModuleError("not_directory");
        var pending = new Queue<(string Path, int Depth, bool Archive)>();
        pending.Enqueue((root, 0, Archive.IsMatch(new DirectoryInfo(root).Name)));
        var folders = new Dictionary<string, List<Launcher>>(Paths);
        var excluded = new List<Other>();
        int skipped = 0, visited = 0, files = 0, omitted = 0;
        bool truncated = false;
        while (!truncated && pending.TryDequeue(out var node))
        {
            try
            {
                var dir = new DirectoryInfo(ModuleRpc.LocalPath(node.Path));
                foreach (var item in dir.EnumerateFileSystemInfos())
                {
                    if (++visited > MaxEntries) { truncated = true; break; }
                    if ((item.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden)) != 0) { skipped++; continue; }
                    if (item is DirectoryInfo folder)
                    {
                        if (node.Depth >= MaxDepth || folder.Name.ToLowerInvariant() is "redist" or "_commonredist" or "savedata" or "__macosx" or "directx") { skipped++; continue; }
                        pending.Enqueue((folder.FullName, node.Depth + 1, node.Archive || Archive.IsMatch(folder.Name)));
                        continue;
                    }
                    if (!item.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                    var stem = Path.GetFileNameWithoutExtension(item.Name);
                    if (node.Archive || Tool.IsMatch(stem))
                    {
                        if (excluded.Count < MaxFiles) excluded.Add(new(item.FullName, node.Archive ? "archive" : "tool"));
                        else omitted++;
                        continue;
                    }
                    if (files >= MaxFiles) { truncated = true; break; }
                    if (!folders.TryGetValue(dir.FullName, out var list)) folders.Add(dir.FullName, list = []);
                    list.Add(new(Guid.NewGuid().ToString("N"), item.Name, Chinese.IsMatch(stem)));
                    files++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ModuleError) { skipped++; }
        }
        var library = readLibrary().ToLookup(g => Path.GetDirectoryName(g.Executable)!, Paths);
        var siblings = folders.Keys.ToLookup(dir => Path.GetDirectoryName(dir)!, Paths);
        var groups = new List<Group>();
        foreach (var (dir, list) in folders)
        {
            var known = library[dir].ToArray();
            var existing = known.Length == 1 ? known[0] : null;
            var choices = list.OrderByDescending(x => Paths.Equals(x.File, Path.GetFileName(existing?.Executable)))
                .ThenByDescending(x => x.ChineseHint).ThenBy(x => x.File, Paths).ToArray();
            var first = choices[0];
            var name = existing?.Name ?? Title(dir, root, Path.GetFileNameWithoutExtension(first.File), list.Count, siblings[Path.GetDirectoryName(dir)!].Count() == 1);
            foreach (var choice in choices) candidates.Add(choice.Id, new Game(choice.Id, name, Path.Combine(dir, choice.File)));
            groups.Add(new(first.Id, name, candidates[first.Id].Executable, choices,
                existing == null ? null : new { existing.Id, existing.Revision, existing.Removed, file = Path.GetFileName(existing.Executable) }, known.Length > 1));
        }
        return new { candidates = groups.OrderBy(g => g.Name, Paths).ThenBy(g => g.Executable, Paths), excluded, omitted, skipped, truncated };
    }
}
