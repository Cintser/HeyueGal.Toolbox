using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace HeyueGal.Toolbox.Services;

/// <summary>采集电脑硬件与系统环境信息，供启动日志记录（便于排错）。</summary>
public static class SystemInfo
{
    [StructLayout(LayoutKind.Sequential)]
    private class MEMORYSTATUSEX
    {
        public uint dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

    public static List<string> Describe()
    {
        var list = new List<string>();
        void Add(string k, string v) => list.Add(k + "=" + (string.IsNullOrWhiteSpace(v) ? "未知" : v.Trim()));

        try { Add("os", RuntimeInformation.OSDescription + " (" + RuntimeInformation.OSArchitecture + ")"); } catch { }
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (k != null)
            {
                var prod = k.GetValue("ProductName") as string ?? "";
                var disp = k.GetValue("DisplayVersion") as string ?? "";
                var build = k.GetValue("CurrentBuildNumber") as string ?? "";
                var ubr = k.GetValue("UBR")?.ToString() ?? "";
                if (prod.Length > 0) Add("windows", prod + " " + disp + " build " + build + "." + ubr);
            }
        }
        catch { }
        try { Add("dotnet", RuntimeInformation.FrameworkDescription); } catch { }
        try { Add("cpu", CpuName()); } catch { }
        try { Add("cpu_cores", Environment.ProcessorCount + " logical"); } catch { }
        try
        {
            var ms = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(ms))
                Add("memory", string.Format("{0:0.0} GB total, {1:0.0} GB free", ms.ullTotalPhys / 1073741824.0, ms.ullAvailPhys / 1073741824.0));
            else Add("memory", "");
        }
        catch { }
        try { Add("gpu", string.Join(" / ", Gpus())); } catch { }
        try
        {
            var sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
            var root = Path.GetPathRoot(sys);
            if (!string.IsNullOrEmpty(root))
            {
                var di = new DriveInfo(root);
                if (di.IsReady)
                    Add("system_disk", root + " " + string.Format("{0:0.0} GB free / {1:0.0} GB", di.AvailableFreeSpace / 1073741824.0, di.TotalSize / 1073741824.0));
            }
        }
        catch { }
        try { Add("app", "v" + AppInfo.Version + " dir=" + AppContext.BaseDirectory); } catch { }
        try { Add("appdata", AppPaths.DataDir); } catch { }
        try { Add("webview2", Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString()); } catch { Add("webview2", "未检测到"); }
        try { Add("display", System.Windows.SystemParameters.PrimaryScreenWidth + "x" + System.Windows.SystemParameters.PrimaryScreenHeight); } catch { }
        return list;
    }

    private static string CpuName()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return (k?.GetValue("ProcessorNameString") as string ?? "").Trim();
        }
        catch
        {
            return "";
        }
    }

    private static List<string> Gpus()
    {
        var list = new List<string>();
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cls == null) return list;
            foreach (var name in cls.GetSubKeyNames())
            {
                if (name.Length != 4 || !char.IsDigit(name[0])) continue;
                try
                {
                    using var k = cls.OpenSubKey(name);
                    var desc = (k?.GetValue("DriverDesc") as string ?? "").Trim();
                    if (desc.Length > 0 && !list.Contains(desc)) list.Add(desc);
                }
                catch { }
            }
        }
        catch { }
        return list;
    }
}
