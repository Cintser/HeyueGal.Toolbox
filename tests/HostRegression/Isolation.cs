namespace HeyueGal.Toolbox.Services;

internal sealed class EngineLocator { }
internal sealed record TaskSnapshot(string Status, string Error = "")
{
    public (string Label, string State, string Detail)[] Layers => [];
}
internal static class Logger
{
    public static void Write(string message) { }
}
internal static class PasswordGuesser
{
    public static List<string> FromFileName(string file) => throw new InvalidOperationException("Unexpected input request");
}
internal sealed class ExtractionRunner
{
    public ExtractionRunner(EngineLocator engines) { }
    public Task RunAsync(string file, string output, Action<TaskSnapshot> notify, Func<string, int, Task<string>> ask, CancellationToken token)
    {
        if (File.ReadAllText(file) == "skip") notify(new TaskSnapshot("failed", "not an archive"));
        else
        {
            File.WriteAllText(Path.Combine(output, "result.txt"), "提取成功");
            notify(new TaskSnapshot("done"));
        }
        return Task.CompletedTask;
    }
}
