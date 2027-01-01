using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace HeyueGal.Toolbox.Services;

internal static class DesktopOutput
{
    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool TryCreateDirectory(string path, IntPtr securityAttributes);

    internal static string Create(string root, string source, string suffix = "_out", bool keepExtension = false)
    {
        var parent = Directory.CreateDirectory(Path.GetFullPath(root)).FullName;
        var stem = (keepExtension ? Path.GetFileName(source) : Path.GetFileNameWithoutExtension(source)).TrimEnd(' ', '.');
        if (stem.Length == 0) stem = "提取结果";
        if (stem.Length > 180) stem = stem[..(char.IsHighSurrogate(stem[179]) ? 179 : 180)];
        for (var i = 0; i < 10000; i++)
        {
            var name = i == 0 ? stem + suffix : $"{stem}{suffix} ({i})";
            var target = Path.Combine(parent, name);
            var native = target;
            if (target.Length >= 248 && !target.StartsWith(@"\\?\",StringComparison.Ordinal))
                native = target.StartsWith(@"\\",StringComparison.Ordinal) ? @"\\?\UNC\" + target[2..] : @"\\?\" + target;
            if (TryCreateDirectory(native, IntPtr.Zero)) return target;
            var error = Marshal.GetLastWin32Error();
            if (error is not (80 or 183))
                throw new IOException($"无法创建任务输出目录：{new Win32Exception(error).Message}");
        }
        throw new IOException("同名输出目录过多，请选择其他输出位置。");
    }
}
