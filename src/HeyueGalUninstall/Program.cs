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
    readonly string root = AppContext.BaseDirectory;
    readonly Button remove = new() { Text = "卸载程序", Enabled = false, Width = 118, Height = 36 };
    readonly TextBox report = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Color.White };
    Dictionary<string,string> files;

    public MainForm()
    {
        Text = "合月亭｜GAL工具箱 · 卸载工具";
        Font = new Font("Microsoft YaHei UI", 10F);
        ClientSize = new Size(610, 435);
        MinimumSize = new Size(550, 400);
        StartPosition = FormStartPosition.CenterScreen;
        Padding = new Padding(20);
        var heading = new Label { Text = "保留游戏库、存档、设置和日志。\r\n仅移除下方标为「可移除」的文件。其他文件、清单和卸载工具都会保留。", Dock = DockStyle.Top, Height = 68 };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 52, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0,8,0,0) };
        var close = new Button { Text = "退出", Width = 100, Height = 36 };
        close.Click += (_,_) => Close();
        buttons.Controls.AddRange([close,remove]);
        Controls.AddRange([report,heading,buttons]);
        Shown += (_,_) => Scan();
        remove.Click += (_,_) => Uninstall();
    }

    void Scan()
    {
        try
        {
            files = OwnedFiles.Read(root);
            report.Text = root + "\r\n\r\n";
            foreach (var (name, hash) in files)
            {
                var can = name != "卸载工具.exe" && OwnedFiles.Matches(root,name,hash);
                report.AppendText((can ? "可移除    " : "保留或缺失    ") + name + "\r\n");
                remove.Enabled |= can;
            }
        }
        catch (Exception ex) { remove.Enabled = false; report.Text = "无法核实程序清单，未删除任何文件。\r\n" + ex.Message; }
    }

    void Uninstall()
    {
        if (MessageBox.Show("请先关闭工具箱。确认移除清单中校验一致的程序文件？\n用户数据将保留。",Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        try
        {
            var skipped = OwnedFiles.Remove(root,files);
            MessageBox.Show(skipped.Count == 0 ? "程序已移除。用户数据、日志、清单和卸载工具已保留。" :
                "下列文件已更改、缺失或正在使用，未移除。\n" + string.Join("\n",skipped), Text);
        }
        catch (Exception ex) { MessageBox.Show(ex.Message,Text); }
        Close();
    }
}
