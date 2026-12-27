using System.Diagnostics;
using System.IO;
using System.Net.Http;
using Microsoft.Win32;

namespace HeyueGal.Toolbox.Services;

public class RuntimeItem
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Sub { get; set; } = "";
    public string State { get; set; } = "missing";
    public bool Actionable { get; set; } = true;
}

public static class RuntimeService
{
    public static List<RuntimeItem> Scan()
    {
        var names = CollectUninstallNames();
        var list = new List<RuntimeItem>();

        bool vc2015 = KeyInstalled(@"HKLM\SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64") || KeyInstalled(@"HKLM\SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x86");
        list.Add(Item("vc2022", "Visual C++ 2015–2022", "x86 · x64", vc2015));

        foreach (var (key, year) in new[] { ("vc2013", "2013"), ("vc2012", "2012"), ("vc2010", "2010"), ("vc2008", "2008"), ("vc2005", "2005") })
        {
            var hit = names.Any(n => n.Contains("Visual C++") && n.Contains(year));
            list.Add(Item(key, "Visual C++ " + year, "x86 · x64", hit));
        }

        var dx = false;
        var sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
        if (Directory.Exists(sys))
        {
            try { dx = Directory.EnumerateFiles(sys, "d3dx9_*.dll").Any(); } catch { }
        }
        list.Add(Item("dx9", "DirectX 9.0c 运行库", "d3dx9 / XAudio2 等旧版组件", dx));
        return list;
    }

    private static RuntimeItem Item(string key, string name, string sub, bool ok) => new()
    {
        Key = key,
        Name = name,
        Sub = sub,
        State = ok ? "ok" : "missing"
    };

    private static bool KeyInstalled(string path)
    {
        try
        {
            var v = Registry.GetValue(path, "Installed", 0);
            return v is int i && i == 1;
        }
        catch
        {
            return false;
        }
    }

    private static List<string> CollectUninstallNames()
    {
        var result = new List<string>();
        var roots = new[]
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        };
        foreach (var root in roots)
        {
            ScanUninstall(root, result);
        }
        ScanUninstallHKCU(result);
        return result;
    }

    private static void ScanUninstall(string root, List<string> result)
    {
        try
        {
            using var baseKey = Registry.LocalMachine.OpenSubKey(root);
            if (baseKey == null) return;
            foreach (var sub in baseKey.GetSubKeyNames())
            {
                try
                {
                    using var k = baseKey.OpenSubKey(sub);
                    var dn = k?.GetValue("DisplayName") as string;
                    if (!string.IsNullOrEmpty(dn)) result.Add(dn);
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }

    private static void ScanUninstallHKCU(List<string> result)
    {
        try
        {
            using var baseKey = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            if (baseKey == null) return;
            foreach (var sub in baseKey.GetSubKeyNames())
            {
                try
                {
                    using var k = baseKey.OpenSubKey(sub);
                    var dn = k?.GetValue("DisplayName") as string;
                    if (!string.IsNullOrEmpty(dn)) result.Add(dn);
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }

    public static async Task<string> InstallAsync(string key)
    {
        if (key == "vc2022")
        {
            var ok = await DownloadAndRunAsync("https://aka.ms/vs/17/release/vc_redist.x64.exe");
            var ok86 = await DownloadAndRunAsync("https://aka.ms/vs/17/release/vc_redist.x86.exe");
            return ok || ok86 ? "已启动安装程序，按提示完成安装后点「重新检测」" : "安装程序启动失败";
        }
        var url = key switch
        {
            "dx9" => "https://www.microsoft.com/download/details.aspx?id=35",
            "vc2013" => "https://www.microsoft.com/download/details.aspx?id=40784",
            "vc2012" => "https://www.microsoft.com/download/details.aspx?id=30679",
            "vc2010" => "https://www.microsoft.com/download/details.aspx?id=26999",
            "vc2008" => "https://www.microsoft.com/download/details.aspx?id=29",
            _ => "https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist"
        };
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return "已打开微软官方下载页，安装后点「重新检测」";
        }
        catch
        {
            return "无法打开浏览器";
        }
    }

    private static async Task<bool> DownloadAndRunAsync(string url)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            var file = Path.Combine(Path.GetTempPath(), Path.GetFileName(new Uri(url).AbsolutePath));
            var bytes = await http.GetByteArrayAsync(url);
            await File.WriteAllBytesAsync(file, bytes);
            var psi = new ProcessStartInfo(file, "/install /quiet /norestart") { UseShellExecute = true, Verb = "runas" };
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
