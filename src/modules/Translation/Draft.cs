using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

internal sealed partial record Draft
{
    private sealed record Checkpoint(string Key, int Revision, Dictionary<int, string> Edits, Dictionary<string, string> Terms);
    private static readonly Regex Controls = new(@"\[[^\[\]\r\n]{1,128}\]|\{[^{}\r\n]{1,128}\}|\\[nrt]|%(?:\d+\$)?[sdf]", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private string key = "";
    private string cache = "";
    private readonly Dictionary<int, int> positions = new();
    public int Revision { get; private set; }
    public Dictionary<string, string> Terms { get; private set; } = new();
    public int Translated => Lines.Count(x => !string.IsNullOrWhiteSpace(x.Translation));

    internal void Open(string path, byte[] bytes, bool resume)
    {
        var fingerprint = Convert.ToHexString(SHA256.HashData(bytes));
        var identity = string.Join('\0', "1", path, Encoding, fingerprint);
        key = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity)));
        cache = Path.Combine(ModuleRpc.Data(), "work-" + key + ".json");
        for (int i = 0; i < Lines.Count; i++) positions.Add(Lines[i].Line, i);
        if (!File.Exists(cache))
        {
            if (resume) throw new ModuleError("no_checkpoint");
            return;
        }
        var snapshot = Read();
        Validate(snapshot.Edits, snapshot.Terms);
        foreach (var (line, text) in snapshot.Edits) Lines[positions[line]] = Lines[positions[line]] with { Translation = text };
        Terms = snapshot.Terms;
        Revision = snapshot.Revision;
    }

    private Checkpoint Read()
    {
        using var file = File.Open(ModuleRpc.LocalPath(cache), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (file.Length > 64 * 1024 * 1024) throw new ModuleError("invalid_checkpoint");
        var saved = JsonSerializer.Deserialize<Checkpoint>(file, ModuleRpc.Json);
        if (saved == null || saved.Key != key || saved.Revision < 1 || saved.Edits == null || saved.Terms == null) throw new ModuleError("invalid_checkpoint");
        return saved;
    }

    private void Validate(Dictionary<int, string> edits, Dictionary<string, string> terms)
    {
        if (edits.Any(x => !positions.ContainsKey(x.Key) || x.Value == null || x.Value.Length > 16384 || x.Value.Any(c => char.IsControl(c) && c != '\t')) || edits.Sum(x => (long)x.Value.Length) > 8388608) throw new ModuleError("invalid_edit");
        if (terms.Count > 512 || terms.Any(x => string.IsNullOrWhiteSpace(x.Key) || string.IsNullOrWhiteSpace(x.Value) || x.Key.Length > 128 || x.Value.Length > 256 || x.Key.Any(char.IsControl) || x.Value.Any(char.IsControl))) throw new ModuleError("invalid_terms");
    }

    private object Commit(JsonElement p, bool glossary)
    {
        if (p.Number("revision", 0, int.MaxValue - 1) != Revision) throw new ModuleError("stale_revision");
        var edits = Lines.Where(x => x.Translation.Length > 0).ToDictionary(x => x.Line, x => x.Translation);
        var terms = Terms;
        if (glossary)
        {
            if (!p.TryGetProperty("terms", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > 512) throw new ModuleError("invalid_terms");
            terms = new();
            foreach (var item in list.EnumerateArray())
                if (!terms.TryAdd(item.Required("source").Trim(), item.Required("target").Trim())) throw new ModuleError("duplicate_term");
        }
        else
        {
            if (!p.TryGetProperty("edits", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() is < 1 or > 500) throw new ModuleError("invalid_edit");
            var changed = new HashSet<int>();
            foreach (var item in list.EnumerateArray())
            {
                int line = item.Number("line", 1, int.MaxValue);
                if (!positions.ContainsKey(line) || !changed.Add(line) || !item.TryGetProperty("translation", out var text) || text.ValueKind != JsonValueKind.String) throw new ModuleError("invalid_edit");
                if (string.IsNullOrWhiteSpace(text.GetString())) edits.Remove(line);
                else edits[line] = text.GetString()!;
            }
        }
        Validate(edits, terms);
        using var gate = File.Open(cache + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if ((File.Exists(cache) ? Read().Revision : 0) != Revision) throw new ModuleError("stale_revision");
        ModuleRpc.Save(cache, new Checkpoint(key, Revision + 1, edits, terms), Revision > 0);
        Revision++;
        Terms = terms;
        for (int i = 0; i < Lines.Count; i++)
        {
            var value = edits.GetValueOrDefault(Lines[i].Line, "");
            if (Lines[i].Translation != value) Lines[i] = Lines[i] with { Translation = value };
        }
        return new { Revision, Translated, count = Lines.Count, Terms };
    }

    private object Lookup(string original)
    {
        var values = Lines.Where(l => l.Original == original && l.Translation.Length != 0).Select(l => l.Translation).Distinct(StringComparer.Ordinal).Take(21).ToArray();
        var terms = Terms.Where(x => original.Contains(x.Key, StringComparison.Ordinal)).OrderByDescending(x => x.Key.Length);
        return new { translation = values.Length == 1 ? values[0] : null, ambiguous = values.Length > 1, alternatives = values.Take(20), truncated = values.Length > 20, terms };
    }

    private IEnumerable<string> Issues(Entry row)
    {
        if (row.Translation.Length == 0) { yield return "untranslated"; yield break; }
        if (row.Original == row.Translation) yield return "unchanged";
        if (row.Translation.Any(c => c is >= 'ぁ' and <= 'ゖ' or >= 'ァ' and <= 'ヺ')) yield return "kana";
        static IEnumerable<string> Tokens(string s) => Controls.Matches(s).Select(m => m.Value);
        if (!Tokens(row.Original).SequenceEqual(Tokens(row.Translation))) yield return "controls";
        if (Terms.Any(t => row.Original.Contains(t.Key, StringComparison.Ordinal) && !row.Translation.Contains(t.Value, StringComparison.Ordinal))) yield return "terminology";
    }

    internal object Apply(string method, JsonElement p)
    {
        if (method == "text.edit" || method == "text.terms") return Commit(p, method == "text.terms");
        if (method == "text.lookup") return Lookup(p.Required("original"));
        int offset = p.Number("offset", 0, Lines.Count, 0), limit = p.Number("limit", 1, 100, 20);
        string search = p.TryGetProperty("search", out _) ? p.Required("search") : "";
        var rows = Lines.Where(l => l.Original.Contains(search, StringComparison.OrdinalIgnoreCase) || l.Translation.Contains(search, StringComparison.OrdinalIgnoreCase));
        if (method == "text.page") return new { Revision, Translated, count = Lines.Count, matched = rows.Count(), items = rows.Skip(offset).Take(limit) };
        string? filter = p.TryGetProperty("issue", out _) ? p.Required("issue") : null;
        if (filter is not (null or "untranslated" or "unchanged" or "kana" or "controls" or "terminology")) throw new ModuleError("invalid_issue");
        var issues = rows.Select(row => new { row.Line, issues = Issues(row).ToArray() }).Where(x => x.issues.Length > 0 && (filter == null || x.issues.Contains(filter))).ToList();
        return new { Revision, matched = issues.Count, items = issues.Skip(offset).Take(limit), totals = issues.SelectMany(x => x.issues).GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count()) };
    }
}
