using System.Text.Json;

var discovery = new GameDiscovery();
var saves = new SaveLocations();
await ModuleRpc.Run("gamecenter", "游戏库", (method, p) => method switch
{
    "library.scan" => discovery.Scan(p.Required("directory"), ReadLibrary),
    "library.add" => Add(p.Required("candidate")),
    "library.pick" => discovery.Pick(p.Required("file")),
    "library.attach" or "library.remove" or "library.restore" => Manage(method, p),
    "library.list" => new { games = ReadLibrary().Where(g => !g.Removed).Select(g => new { g.Id, g.Name, g.Executable, available = Available(g) }) },
    "library.update" => Update(p),
    "library.query" => Query(p),
    "library.launch" or "library.reveal" => ResolveTarget(p, method == "library.launch"),
    "patch.list" or "patch.importFile" or "patch.importFolder" or "patch.inspect" or "patch.verify" or "patch.restore" or "patch.archive" or
    "save.list" or "save.inspect" or "save.verify" or "save.restore" or "save.archive" =>
        SnapshotStore.Run(FindGame(p), method, p),
    "save.discover" or "save.backup" or "save.forget" or "save.importFile" or "save.importFolder" =>
        saves.Run(FindGame(p), method, p),
    _ => throw new NotSupportedException()
});

string LibraryFile() => Path.Combine(ModuleRpc.Data(), "games.json");
List<Game> ReadLibrary()
{
    var file = LibraryFile();
    if (!File.Exists(file)) return [];
    using var stream = File.OpenRead(ModuleRpc.LocalPath(file));
    var games = JsonSerializer.Deserialize<List<Game>>(stream, ModuleRpc.Json);
    if (games == null || games.Any(g => g == null || g.Revision < 0 || g.SaveBinding < 0 || g.SaveBinding > g.Revision || !Guid.TryParseExact(g.Id, "N", out _) || string.IsNullOrWhiteSpace(g.Name) || g.Tags == null || g.Tags.Any(string.IsNullOrWhiteSpace) || g.Developer == null || g.Notes == null || !ValidStatus(g.Status) || !string.Equals(Path.GetExtension(g.Executable), ".exe", StringComparison.OrdinalIgnoreCase) || ModuleRpc.LocalName(g.Executable) != g.Executable) || games.Select(g => g.Id).Distinct().Count() != games.Count) throw new ModuleError("invalid_library");
    return games;
}

Game FindGame(JsonElement p)
{
    var id = p.Required("gameId");
    return ReadLibrary().FirstOrDefault(g => g.Id == id && !g.Removed) ?? throw new ModuleError("unknown_game");
}

// Resolve only; the supervising host owns the desktop action, not this worker's process tree.
object ResolveTarget(JsonElement p, bool launch)
{
    if (p.EnumerateObject().Any(x => x.Name is not ("gameId" or "revision"))) throw new ModuleError("invalid_params");
    var game = FindGame(p);
    if (game.Revision != p.Number("revision", 0, int.MaxValue)) throw new ModuleError("stale_revision");
    var folder = Path.GetDirectoryName(game.Executable)!;
    if (!Directory.Exists(folder)) throw new ModuleError("folder_missing");
    ModuleRpc.LocalPath(folder);
    if (File.Exists(game.Executable)) ModuleRpc.LocalPath(game.Executable);
    else if (launch) throw new ModuleError("candidate_missing");
    return new { game.Id, game.Revision, game.Executable };
}

object Add(string id)
{
    var game = discovery.Resolve(id);
    using var gate = File.Open(LibraryFile() + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    var games = ReadLibrary();
    var existing = games.FirstOrDefault(g => GameDiscovery.SameFolder(g, game));
    if (existing?.Removed == true) throw new ModuleError("already_removed");
    if (existing != null) return new { added = false, game = existing };
    if (games.Any(g => g.Id == game.Id)) throw new ModuleError("unknown_candidate");
    games.Add(game);
    ModuleRpc.Save(LibraryFile(), games, true);
    return new { added = true, game };
}

object Manage(string method, JsonElement p)
{
    bool attach = method == "library.attach";
    bool add = attach && !p.TryGetProperty("gameId", out _);
    if (add && p.TryGetProperty("revision", out _)) throw new ModuleError("invalid_params");
    using var gate = File.Open(LibraryFile() + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    var games = ReadLibrary();
    Game? old = null;
    if (!add)
    {
        string id = p.Required("gameId");
        old = games.FirstOrDefault(g => g.Id == id) ?? throw new ModuleError("unknown_game");
        if (old.Revision != p.Number("revision", 0, int.MaxValue - 1)) throw new ModuleError("stale_revision");
        if (old.Removed != (method == "library.restore")) throw new ModuleError("unknown_game");
    }
    Game next;
    bool resetSource = false;
    if (attach)
    {
        var picked = discovery.Take(p.Required("candidate"));
        var conflict = games.FirstOrDefault(g => g.Id != old?.Id && GameDiscovery.SameFolder(g, picked));
        if (conflict != null) throw new ModuleError(conflict.Removed ? "already_removed" : "folder_in_use");
        resetSource = old != null && !GameDiscovery.SameFolder(old, picked);
        next = old == null ? picked : old with {
            Executable = picked.Executable,
            SaveBinding = resetSource ? old.Revision + 1 : old.SaveBinding
        };
    }
    else next = old! with { Removed = method == "library.remove" };
    if (old == null) games.Add(next);
    else
    {
        next = next with { Revision = old.Revision + 1 };
        games[games.IndexOf(old)] = next;
    }
    ModuleRpc.Save(LibraryFile(), games, true);
    return new { game = next, resetSource };
}

static bool ValidStatus(string value) => value is "planned" or "playing" or "completed" or "paused" or "dropped";

static bool Available(Game game)
{
    try { return File.Exists(ModuleRpc.LocalPath(game.Executable)); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ModuleError) { return false; }
}

static string Field(JsonElement v, int max, bool empty = false)
{
    if (v.ValueKind != JsonValueKind.String) throw new ModuleError("invalid_field");
    var text = v.GetString()!.Trim();
    if (text.Length > max || (!empty && text.Length == 0) || text.Contains('\0')) throw new ModuleError("invalid_field");
    return text;
}

static bool Flag(JsonElement value) => value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : throw new ModuleError("invalid_flag");

static string[] Tags(JsonElement value)
{
    if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > 64) throw new ModuleError("invalid_tags");
    return value.EnumerateArray().Select(v => Field(v, 64)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}

object Update(JsonElement p)
{
    var id = p.Required("id");
    if (!p.TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Object || !changes.EnumerateObject().Any()) throw new ModuleError("invalid_changes");
    using var gate = File.Open(LibraryFile() + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    var games = ReadLibrary();
    var index = games.FindIndex(g => g.Id == id && !g.Removed);
    if (index < 0) throw new ModuleError("unknown_game");
    var game = games[index];
    if (p.Number("revision", 0, int.MaxValue - 1) != game.Revision) throw new ModuleError("stale_revision");
    foreach (var field in changes.EnumerateObject())
    {
        var v = field.Value;
        game = field.Name switch
        {
            "candidate" when games.Count(g => GameDiscovery.SameFolder(g, game)) == 1 =>
                game with { Executable = discovery.Resolve(Field(v, 32), game).Executable },
            "name" => game with { Name = Field(v, 256) },
            "developer" => game with { Developer = Field(v, 256, true) },
            "notes" => game with { Notes = Field(v, 4096, true) },
            "status" when ValidStatus(Field(v, 20)) => game with { Status = Field(v, 20) },
            "favorite" => game with { Favorite = Flag(v) },
            "hidden" => game with { Hidden = Flag(v) },
            "tags" => game with { Tags = Tags(v) },
            _ => throw new ModuleError("invalid_field")
        };
    }
    games[index] = game with { Revision = game.Revision + 1 };
    ModuleRpc.Save(LibraryFile(), games, true);
    return new { game = games[index] };
}

object Query(JsonElement p)
{
    if (p.ValueKind != JsonValueKind.Object) throw new ModuleError("invalid_query");
    var keyword = p.TryGetProperty("keyword", out var k) ? Field(k, 256, true) : "";
    var status = p.TryGetProperty("status", out var s) ? Field(s, 20) : null;
    if (status != null && !ValidStatus(status)) throw new ModuleError("invalid_status");
    string[] tags = p.TryGetProperty("tags", out var t) ? Tags(t) : [];
    bool? Filter(string key) => p.TryGetProperty(key, out var v) ? Flag(v) : null;
    var favorite = Filter("favorite");
    var available = Filter("available");
    var hidden = Filter("hidden") ?? false;
    int offset = p.Number("offset", 0, int.MaxValue, 0), limit = p.Number("limit", 1, 100, 40);
    bool removed = Filter("removed") ?? false;
    var records = ReadLibrary();
    var all = records.Where(g => !g.Removed).Select(game => new { game, available = Available(game) }).ToList();
    var rows = removed ? records.Where(g => g.Removed).Select(game => new { game, available = false }) : all.AsEnumerable();
    bool Contains(string value) => value.Contains(keyword, StringComparison.OrdinalIgnoreCase);
    var matches = rows.Where(x => (removed || x.game.Hidden == hidden) && (favorite == null || x.game.Favorite == favorite) && (available == null || x.available == available)
        && (status == null || x.game.Status == status) && tags.All(tag => x.game.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
        && (Contains(x.game.Name) || Contains(x.game.Developer) || Contains(x.game.Notes) || x.game.Tags.Any(Contains)))
        .OrderBy(x => x.game.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.game.Id, StringComparer.Ordinal).ToList();
    return new { total = all.Count, removed = records.Count - all.Count, favorites = all.Count(x => x.game.Favorite), hidden = all.Count(x => x.game.Hidden), missing = all.Count(x => !x.available), matched = matches.Count, items = matches.Skip(offset).Take(limit) };
}

internal sealed record Game(string Id, string Name, string Executable)
{
    public int Revision { get; init; }
    public bool Removed { get; init; }
    public int SaveBinding { get; init; }
    public string Developer { get; init; } = "";
    public string Notes { get; init; } = "";
    public string Status { get; init; } = "planned";
    public bool Favorite { get; init; }
    public bool Hidden { get; init; }
    public string[] Tags { get; init; } = [];
}
