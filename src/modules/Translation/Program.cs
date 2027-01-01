using System.Text;
using System.Text.Json;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
Draft? current = null;
await ModuleRpc.Run("translation", "汉化工具", (method, p) => method switch
{
    "text.extract" => Extract(p),
    "text.resume" => Extract(p, true),
    "text.export" => Export(p.Required("draftId")),
    "text.page" or "text.edit" or "text.terms" or "text.lookup" or "text.review" => current != null && current.DraftId == p.Required("draftId") ? current.Apply(method, p) : throw new ModuleError("unknown_draft"),
    _ => throw new NotSupportedException()
});

object Extract(JsonElement p, bool resume = false)
{
    current = null;
    var path = ModuleRpc.LocalPath(p.Required("file"));
    var ext = Path.GetExtension(path).ToLowerInvariant();
    if (ext is not (".txt" or ".ks" or ".rpy")) throw new ModuleError("unsupported_format");
    var choice = p.TryGetProperty("encoding", out _) ? p.Required("encoding").ToLowerInvariant() : "auto";
    using var input = File.OpenRead(path);
    if (input.Length > 4 * 1024 * 1024) throw new ModuleError("file_too_large");
    var bytes = new byte[input.Length];
    input.ReadExactly(bytes);
    var (text, encoding, inferred) = Decode(bytes, choice);
    if (text.Any(c => char.IsControl(c) && c is not ('\t' or '\r' or '\n'))) throw new ModuleError("binary_content");
    using var reader = new StringReader(text);
    int number = 0;
    var lines = new List<Entry>();
    while (reader.ReadLine() is { } line)
    {
        number++;
        var trimmed = line.TrimStart();
        if (trimmed.Length == 0) continue;
        if (ext == ".ks" && trimmed[0] is ';' or '*' or '@') continue;
        if (ext == ".rpy" && trimmed.StartsWith('#')) continue;
        if (line.Length > 16384 || lines.Count >= 50000) throw new ModuleError("text_limit");
        lines.Add(new Entry(number, line, ""));
    }
    if (lines.Count == 0) throw new ModuleError("no_text");
    var next = new Draft(Guid.NewGuid().ToString("N"), Path.GetFileName(path), encoding, inferred, lines);
    next.Open(path, bytes, resume);
    current = next;
    return new { current.DraftId, current.Source, encoding, inferred, count = lines.Count, preview = lines.Take(20), current.Revision, current.Terms, current.Translated };
}

object Export(string id)
{
    if (current == null || current.DraftId != id) throw new ModuleError("unknown_draft");
    var suffix = current.Revision == 0 ? "" : "-r" + current.Revision;
    var dest = Path.Combine(ModuleRpc.Data(), "draft-" + id + suffix + ".json");
    if (File.Exists(dest)) throw new ModuleError("already_exported");
    ModuleRpc.Save(dest, current);
    return new { file = dest, count = current.Lines.Count };
}

static (string Text, string Encoding, bool Inferred) Decode(byte[] bytes, string choice)
{
    var utf8 = new UTF8Encoding(false, true);
    var le = new UnicodeEncoding(false, false, true);
    var be = new UnicodeEncoding(true, false, true);
    var sjis = Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    var gb = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    var source = bytes.AsSpan();
    if (source.StartsWith(new byte[] {255,254,0,0}) || source.StartsWith(new byte[] {0,0,254,255})) throw new ModuleError("unsupported_encoding");
    try
    {
        if (source.StartsWith(new byte[] {239,187,191})) return (utf8.GetString(source[3..]), "utf-8", false);
        if (source.StartsWith(new byte[] {255,254})) return (le.GetString(source[2..]), "utf-16le", false);
        if (source.StartsWith(new byte[] {254,255})) return (be.GetString(source[2..]), "utf-16be", false);
        if (choice != "auto")
        {
            Encoding decoder = choice switch
            {
                "utf-8" => utf8, "utf-16le" => le, "utf-16be" => be,
                "cp932" or "shift_jis" => sjis, "gbk" => gb,
                _ => throw new ModuleError("unsupported_encoding")
            };
            return (decoder.GetString(bytes), choice, false);
        }
        if (source.Contains((byte)0)) throw new ModuleError("binary_content");
        try { return (utf8.GetString(bytes), "utf-8", true); }
        catch (DecoderFallbackException) { }
        string? TryRead(Encoding encoding)
        {
            try { return encoding.GetString(bytes); }
            catch (DecoderFallbackException) { return null; }
        }
        var japanese = TryRead(sjis);
        var chinese = TryRead(gb);
        if (japanese != null && chinese != null) throw new ModuleError("choose_cp932_or_gbk");
        if (japanese != null) return (japanese, "cp932", true);
        if (chinese != null) return (chinese, "gbk", true);
        throw new ModuleError("invalid_encoding");
    }
    catch (DecoderFallbackException) { throw new ModuleError("invalid_encoding"); }
}

internal sealed record Entry(int Line, string Original, string Translation);
internal sealed partial record Draft(string DraftId, string Source, string Encoding, bool Inferred, List<Entry> Lines);
