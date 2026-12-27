using System.Diagnostics;
using System.Text;
using Microsoft.Win32;

namespace HeyueGal.Uninstall;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

public class MainForm : Form
{
    private readonly Label _title = new();
    private readonly Label _summary = new();
    private readonly TextBox _report = new();
    private readonly Label _warn = new();
    private readonly Button _btnClean = new();
    private readonly Button _btnUninstall = new();
    private readonly Button _btnClose = new();

    private string _dir = "";
    private List<string> _unknown = new();

    public MainForm()
    {
        Text = "合月亭｜GAL工具箱 · 卸载工具";
        Width = 640;
        Height = 520;
        MinimumSize = new Size(640, 520);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Microsoft YaHei UI", 9F);
        BackColor = Color.FromArgb(245, 247, 251);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;

        _title.Text = "合月亭｜GAL工具箱 卸载工具";
        _title.Font = new Font("Microsoft YaHei UI", 13F, FontStyle.Bold);
        _title.Location = new Point(20, 16);
        _title.AutoSize = true;

        _summary.Text = "正在检查程序目录与用户数据…";
        _summary.Location = new Point(22, 50);
        _summary.AutoSize = true;
        _summary.ForeColor = Color.FromArgb(90, 100, 120);

        _report.Multiline = true;
        _report.ReadOnly = true;
        _report.ScrollBars = ScrollBars.Vertical;
        _report.Location = new Point(22, 78);
        _report.Size = new Size(584, 250);
        _report.BackColor = Color.White;
        _report.Font = new Font("Consolas", 9F);

        _warn.Location = new Point(22, 338);
        _warn.Size = new Size(584, 62);
        _warn.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);

        _btnClean.Text = "清理注册表与用户数据";
        _btnClean.Location = new Point(22, 424);
        _btnClean.Size = new Size(180, 36);
        _btnClean.Click += (s, e) => CleanUserData(true);

        _btnUninstall.Text = "卸载并删除本工具";
        _btnUninstall.Location = new Point(214, 424);
        _btnUninstall.Size = new Size(160, 36);
        _btnUninstall.Click += (s, e) => Uninstall();

        _btnClose.Text = "退出";
        _btnClose.Location = new Point(516, 424);
        _btnClose.Size = new Size(90, 36);
        _btnClose.Click += (s, e) => Close();

        Controls.AddRange(new Control[] { _title, _summary, _report, _warn, _btnClean, _btnUninstall, _btnClose });
        Load += (s, e) => Scan();
    }

    private void Scan()
    {
        _dir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var manifestPath = Path.Combine(_dir, "appfiles.txt");
        var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "appfiles.txt" };
        if (File.Exists(manifestPath))
        {
            foreach (var line in File.ReadAllLines(manifestPath))
            {
                var t = line.Trim();
                if (t.Length > 0) expected.Add(t.Replace('/', Path.DirectorySeparatorChar));
            }
        }
        var actual = Directory.GetFiles(_dir, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(_dir, f))
            .ToList();
        var logPrefix = "logs" + Path.DirectorySeparatorChar;
        _unknown = actual.Where(f => !expected.Contains(f) && !f.StartsWith(logPrefix, StringComparison.OrdinalIgnoreCase)).OrderBy(f => f).ToList();
        var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HeyueGal");
        var hasData = Directory.Exists(dataDir);
        var regHits = RegistryKeys().Where(KeyExists).ToList();

        var sb = new StringBuilder();
        sb.AppendLine("程序目录：" + _dir);
        sb.AppendLine("目录文件总数：" + actual.Count);
        sb.AppendLine("清单文件：appfiles.txt" + (File.Exists(manifestPath) ? "（已读取）" : "（缺失，按未知文件处理）"));
        sb.AppendLine();
        if (_unknown.Count == 0)
        {
            sb.AppendLine("✔ 目录内所有文件均为本工具所有。");
        }
        else
        {
            sb.AppendLine($"✘ 发现 {_unknown.Count} 个不属于本工具的文件：");
            foreach (var u in _unknown) sb.AppendLine("  - " + u);
        }
        sb.AppendLine();
        sb.AppendLine("C 盘用户数据：" + (hasData ? dataDir : "无（或已清理）"));
        sb.AppendLine("注册表项：" + (regHits.Count == 0 ? "无" : string.Join("；", regHits)));
        sb.AppendLine();
        sb.AppendLine("说明：logs 目录为本工具运行日志，卸载时会随目录一并清除。");
        _report.Text = sb.ToString();

        if (_unknown.Count > 0)
        {
            _warn.ForeColor = Color.FromArgb(200, 60, 40);
            _warn.Text = $"检测到 {_unknown.Count} 个不明文件，为避免误删请手动删除整个文件夹：\n{_dir}\n删除前可先点「清理注册表与用户数据」移除本工具写入 C 盘的数据。";
            _btnUninstall.Enabled = false;
        }
        else
        {
            _warn.ForeColor = Color.FromArgb(30, 150, 90);
            _warn.Text = "目录内文件均为本工具所有，可安全卸载。";
            _btnUninstall.Enabled = true;
        }
        _summary.Text = _unknown.Count == 0 ? "检查完成：目录干净" : "检查完成：存在不明文件，已禁用自动删除";
    }

    private static IEnumerable<string> RegistryKeys()
    {
        yield return @"HKCU\Software\HeyueGal";
        yield return @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\HeyueGalToolbox";
    }

    private static bool KeyExists(string path)
    {
        try
        {
            return Registry.CurrentUser.OpenSubKey(path.Replace(@"HKCU\", "")) != null;
        }
        catch
        {
            return false;
        }
    }

    private void CleanUserData(bool showMessage)
    {
        var msgs = new List<string>();
        try
        {
            var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HeyueGal");
            if (Directory.Exists(dataDir))
            {
                Directory.Delete(dataDir, true);
                msgs.Add("已删除用户数据目录");
            }
            else msgs.Add("用户数据目录不存在");
        }
        catch (Exception ex)
        {
            msgs.Add("删除用户数据失败：" + ex.Message);
        }
        foreach (var key in RegistryKeys())
        {
            try
            {
                var sub = key.Replace(@"HKCU\", "");
                using var k = Registry.CurrentUser.OpenSubKey(sub);
                if (k != null)
                {
                    Registry.CurrentUser.DeleteSubKeyTree(sub, false);
                    msgs.Add("已删除注册表项 " + key);
                }
            }
            catch (Exception ex)
            {
                msgs.Add("删除注册表失败：" + key + " " + ex.Message);
            }
        }
        var text = string.Join("；", msgs);
        if (showMessage) MessageBox.Show(text, "清理结果", MessageBoxButtons.OK, MessageBoxIcon.Information);
        Scan();
    }

    private void Uninstall()
    {
        if (_unknown.Count > 0)
        {
            MessageBox.Show("存在不属于本工具的文件，自动删除已禁用，请手动删除整个文件夹。", "无法卸载", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (MessageBox.Show("将删除用户数据并移除整个程序目录：\n" + _dir + "\n\n确认继续？", "确认卸载", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        CleanUserData(false);
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", $"/c timeout /t 2 /nobreak >nul & rmdir /s /q \"{_dir}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process.Start(psi);
        }
        catch
        {
        }
        Close();
    }
}
