using System.IO;
using System.Windows;
using HeyueGal.Toolbox.Services;

namespace HeyueGal.Toolbox;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
#if HY_PORTABLE
        if (e.Args.Length==2 && e.Args[0]=="--finish-update")
        {
            Shutdown(UpdateFiles.Finish(e.Args[1]));
            return;
        }
        if (e.Args.Length==2 && e.Args[0]=="--updated" && Guid.TryParseExact(e.Args[1],"N",out var stage))
            _=UpdateFiles.CleanupAfterRestart(stage);
#endif
        Logger.Write("app start " + string.Join(" ", e.Args));
        try
        {
            foreach (var line in SystemInfo.Describe()) Logger.Write("env " + line);
        }
        catch
        {
        }
#if DEBUG && HY_LOCAL_MODULES
        using (var key = new StreamReader(typeof(App).Assembly.GetManifestResourceStream("LocalModules.PublicKey")))
        {
            ModuleSignature.ClearTestKeys();
            ModuleSignature.RegisterTestKey("local-business", key.ReadToEnd());
            ModuleSignature.AllowTestKeys = true;
        }

#endif
        if (e.Args.Length >= 2 && e.Args[0] == "--rarhash")
        {
            File.WriteAllText(e.Args[2], Rar5Hash.Extract(e.Args[1]) ?? "NULL");
            Shutdown(0);
            return;
        }
        if (e.Args.Length >= 3 && e.Args[0] == "--recover")
        {
            var fp = e.Args[1];
            var outFile = e.Args[2];
            var opt = new RecoverOptions { Mode = e.Args.Length > 3 ? e.Args[3] : "dict" };
            if (opt.Mode == "mask" && e.Args.Length > 4) opt.Mask = e.Args[4];
            if (opt.Mode == "brute" && e.Args.Length > 4)
            {
                opt.Charset = e.Args[4];
                if (e.Args.Length > 5) opt.MinLen = int.Parse(e.Args[5]);
                if (e.Args.Length > 6) opt.MaxLen = int.Parse(e.Args[6]);
            }
            var res = Task.Run(() => RecoveryService.Recover(fp, opt, null, CancellationToken.None)).GetAwaiter().GetResult();
            File.WriteAllText(outFile, $"found={res.Found} password={res.Password} tries={res.Tries} msg={res.Message}", System.Text.Encoding.UTF8);
            Shutdown(0);
            return;
        }
        if (e.Args.Length >= 3 && (e.Args[0] == "--cli" || e.Args[0] == "--selftest"))
        {
            var input = e.Args[1];
            var outRoot = e.Args[2];
            var resultFile = e.Args.Length > 3 ? e.Args[3] : null;
            var rc = Task.Run(() => CliRunner.Run(input, outRoot, resultFile)).GetAwaiter().GetResult();
            Shutdown(rc);
            return;
        }
        var win = new MainWindow();
        MainWindow = win;
        win.Show();
    }
}
