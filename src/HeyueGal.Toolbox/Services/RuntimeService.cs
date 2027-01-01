using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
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

        list.Add(DescribeVc(CheckVc()));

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

    internal record VcStatus(string Arch, bool? Installed, string Version);
    private static VcStatus[] CheckVc() => Environment.Is64BitOperatingSystem
        ? [Probe("x86"), Probe("x64")] : [Probe("x86")];

    private static VcStatus Probe(string arch)
    {
        bool uncertain = false;
        foreach (var view in arch == "x86" ? new[] { RegistryView.Registry32, RegistryView.Registry64 } : new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            if (view == RegistryView.Registry64 && !Environment.Is64BitOperatingSystem) continue;
            try
            {
                using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var key = machine.OpenSubKey(@"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\" + arch);
                if (key == null) continue;
                if (!int.TryParse(key.GetValue("Installed")?.ToString(), out var flag)) { uncertain = true; continue; }
                if (flag == 1) return new(arch, true, key.GetValue("Version")?.ToString()?.TrimStart('v','V') ?? "");
                if (flag != 0) uncertain = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { uncertain = true; }
        }
        return new(arch, uncertain ? null : false, "");
    }

    internal static RuntimeItem DescribeVc(VcStatus[] states)
    {
        var sub = string.Join(" · ", states.Select(s => s.Arch + " " + (s.Installed switch { true => s.Version.Length == 0 ? "已安装" : s.Version, false => "缺失", _ => "无法确认" })));
        var item = Item("vc2022", "Visual C++ 2015–2022", sub, states.All(s => s.Installed == true));
        if (states.Any(s => s.Installed == null)) { item.State = "unknown"; item.Actionable = false; }
        else if (item.State == "missing" && states.Any(s => s.Installed == true)) item.State = "partial";
        return item;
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
        if (key == "vc2022") return await InstallVcAsync(CheckVc, arch =>
            DownloadAndRunAsync("https://aka.ms/vs/17/release/vc_redist." + arch + ".exe"));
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

    private static readonly SemaphoreSlim InstallGate = new(1, 1);

    internal static async Task<string> InstallVcAsync(Func<VcStatus[]> check, Func<string,Task<int?>> install)
    {
        if (!await InstallGate.WaitAsync(0)) return "安装正在进行，请稍候。";
        try
        {
            var before = check();
            if (before.Any(s => s.Installed == null)) return "无法确认运行库状态，未重复安装。";
            if (before.All(s => s.Installed == true)) return "所需架构均已安装，无需重复安装。";
            bool restart = false;
            foreach (var missing in before.Where(s => s.Installed == false))
            {
                var code = await install(missing.Arch);
                var after = check();
                if (code is 3010 or 1641) restart = true;
                else if (code is 1602 or 1223 or unchecked((int)0x80070642) or unchecked((int)0x800704C7)) return "已取消安装。";
                else if (code != 0 && !after.Any(s => s.Arch == missing.Arch && s.Installed == true))
                    return missing.Arch + (code == null ? " 下载或启动失败。" : " 安装失败，退出码：" + code);
            }
            if (restart) return "安装程序提示需要重启电脑，重启后再检测。";
            var final = check();
            if (final.Any(s => s.Installed == null)) return "安装程序已结束，暂时无法确认安装状态。";
            return final.All(s => s.Installed == true) ? "运行库安装完成，已检测到所有所需架构。" : "安装程序已结束，仍有组件未检测到。";
        }
        finally { InstallGate.Release(); }
    }

    private static async Task<int?> DownloadAndRunAsync(string url)
    {
        string file = null;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2), MaxResponseContentBufferSize = 64 * 1024 * 1024 };
            var bytes = await http.GetByteArrayAsync(url).ConfigureAwait(false);
            var path = Path.Combine(Path.GetTempPath(), "HeyueGal-" + Guid.NewGuid().ToString("N") + ".exe");
            await using (var output = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file = path;
                await output.WriteAsync(bytes).ConfigureAwait(false);
            }
            using var guard = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!MicrosoftSigned(file)) throw new InvalidDataException("无法验证安装包的微软签名，已停止安装。");
            var psi = new ProcessStartInfo(file, "/install /passive /norestart") { UseShellExecute = true, Verb = "runas" };
            using var process = Process.Start(psi);
            if (process == null) return null;
            await process.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { return 1223; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            Logger.Write("runtime installer: " + ex.GetType().Name);
            return null;
        }
        finally
        {
            if (file != null) try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Logger.Write("runtime temporary file busy"); }
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct TrustFile { public uint Size; public IntPtr Path, Handle, KnownSubject; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size;
        public IntPtr Policy, Sip;
        public uint UiChoice, Revocation, Choice;
        public IntPtr File;
        public uint StateAction;
        public IntPtr State, Url;
        public uint Flags, Context;
        public IntPtr SignatureSettings;
    }
    [System.Runtime.InteropServices.DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(IntPtr owner, ref Guid action, ref TrustData data);

    internal static bool MicrosoftSigned(string path)
    {
        var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        var info = new TrustFile { Size = (uint)Marshal.SizeOf<TrustFile>(), Path = Marshal.StringToCoTaskMemUni(path) };
        var data = new TrustData { Size = (uint)Marshal.SizeOf<TrustData>(), UiChoice = 2, Choice = 1, Flags = 0x80 };
        try
        {
            data.File = Marshal.AllocCoTaskMem((int)info.Size);
            Marshal.StructureToPtr(info, data.File, false);
            if (WinVerifyTrust(new IntPtr(-1), ref action, ref data) != 0) return false;
            using var signer = System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(path);
            using var cert = new System.Security.Cryptography.X509Certificates.X509Certificate2(signer);
            return cert.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false) == "Microsoft Corporation";
        }
        catch (System.Security.Cryptography.CryptographicException) { return false; }
        finally { Marshal.FreeCoTaskMem(data.File); Marshal.FreeCoTaskMem(info.Path); }
    }
}
