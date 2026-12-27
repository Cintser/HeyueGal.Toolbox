using System.IO;

namespace HeyueGal.Toolbox.Services;

public class EngineInfo
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Desc { get; set; } = "";
    public bool Available { get; set; }
    public string StateText { get; set; } = "";
    public string Path { get; set; } = "";
}

public class EngineLocator
{
    public string SevenZip { get; private set; }
    public string Paranoia { get; private set; }
    public string SsefJar { get; private set; }
    public string Java { get; private set; }
    public string Archpr { get; private set; }

    public EngineLocator()
    {
        var baseDir = AppContext.BaseDirectory;
        var eng = AppAssets.EnsureEngines();
        SevenZip = FirstExisting(Path.Combine(eng, "7zip", "7z.exe"));
        SsefJar = FirstExisting(Path.Combine(eng, "ssefenc", "ssefenc.jar"));
        Java = FirstExisting(Path.Combine(eng, "ssefenc", "jre", "bin", "java.exe"));
        Paranoia = SsefJar;
        Archpr = FirstExisting(
            Path.Combine(baseDir, "ARCHPR.exe"),
            Path.Combine(baseDir, "tools", "ARCHPR.exe"),
            @"F:\备用工具\ARCHPR.exe");
    }

    private static string FirstExisting(params string[] paths)
    {
        foreach (var p in paths)
        {
            if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p;
        }
        return "";
    }

    public List<EngineInfo> Describe() => new()
    {
        new EngineInfo { Key = "enc", Name = "解密内核", Desc = "S.S.E. 加密容器 / 加密 ZIP（ZipCrypto）解密 · 内置引擎与精简运行时", Available = !string.IsNullOrEmpty(SsefJar) && !string.IsNullOrEmpty(Java), StateText = "已内置" },
        new EngineInfo { Key = "7z", Name = "解压内核", Desc = "ZIP / 7z / RAR / RAR5 / TAR / GZ / XZ / BZ2 / ZSTD / LZ4 解压 · 内置", Available = !string.IsNullOrEmpty(SevenZip), StateText = "已内置" }
    };
}
