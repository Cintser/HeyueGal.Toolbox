using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using HeyueGal.Toolbox.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace HeyueGal.Toolbox.Services
{
    public static class AppAssets { public static string ExtractWebRoot() => Path.Combine(AppContext.BaseDirectory, "main"); }
    public static class Logger { public static void Write(string s) => Console.WriteLine(s); }
}

class BusinessTest
{
    static readonly string Root = Path.Combine(AppContext.BaseDirectory, "runs", Guid.NewGuid().ToString("N"));
    static readonly string[] Ids = ["gamecenter", "translation"];
    static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    static int passed;
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr ChildWindowFromPointEx(IntPtr parent, System.Drawing.Point p, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr GetParent(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool ScreenToClient(IntPtr hwnd, ref System.Drawing.Point point);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError=true)]
    static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    // Send a complete XBUTTON press only to this off-screen test view, never to the desktop.
    static void SideButton(WebView2 web, int button)
    {
        var screen = web.PointToScreen(new Point(320, 240));
        var target = web.Handle;
        for (int depth = 0; depth < 12; depth++)
        {
            var point = new System.Drawing.Point((int)screen.X, (int)screen.Y);
            if (!ScreenToClient(target, ref point)) throw new Exception("No WebView client");
            var next = ChildWindowFromPointEx(target, point, 1 | 2);
            if (next == target || next == IntPtr.Zero)
            {
                if (target == web.Handle) throw new Exception("Missing WebView child");
                var pos = (IntPtr)((point.Y << 16) | (point.X & 65535));
                if (!PostMessage(target, 0x020B, (IntPtr)((button << 16) | (button == 1 ? 32 : 64)), pos) ||
                    !PostMessage(target, 0x020C, (IntPtr)(button << 16), pos)) throw new Exception("XBUTTON delivery failed");
                return;
            }
            target = next;
        }
        throw new Exception("Unexpected child hierarchy");
    }
    static bool Front(WebView2 web, double x, double y)
    {
        var point = web.PointToScreen(new Point(x,y));
        var parent = GetParent(web.Handle);
        var client = new System.Drawing.Point((int)Math.Round(point.X),(int)Math.Round(point.Y));
        if (!ScreenToClient(parent, ref client)) throw new Exception("Invalid parent HWND");
        // The WPF hosting HWNDs both carry WS_EX_TRANSPARENT. Test their actual
        // stacking, then require a visible browser child at the same point.
        var hit = ChildWindowFromPointEx(parent, client, 1 | 2);
        if (hit != web.Handle || !IsWindowVisible(hit)) return false;
        var inside = new System.Drawing.Point((int)Math.Round(point.X),(int)Math.Round(point.Y));
        if (!ScreenToClient(hit, ref inside)) return false;
        var browser = ChildWindowFromPointEx(hit, inside, 1 | 2);
        return browser != IntPtr.Zero && browser != hit && IsWindowVisible(browser);
    }
    static string Json(object value) => JsonSerializer.Serialize(value, Options);
    static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    static void Check(string name, bool success)
    {
        if (!success) throw new Exception(name);
        Console.WriteLine("PASS " + name);
        passed++;
    }
    static ModuleInstallContext Package(string build, string output = null)
    {
        var destination = output ?? Root;
        Directory.CreateDirectory(destination);
        Console.WriteLine(destination);
        if (output == null)
        {
            ModuleHost.StateFileOverride = Path.Combine(Root, "modules-state.json");
            Directory.CreateDirectory(AppPaths.ModulesDir);
        }
        var catalog = new JsonObject();
        foreach (string project in new[]{"GameCenter", "Translation"})
        {
            var bin = Path.Combine(build, "bin", project, "debug");
            var portable = Directory.Exists(Path.Combine(build, project, "web"));
            if (portable) bin = Path.Combine(build,project);
            string id = project.ToLowerInvariant();
            var m = JsonNode.Parse(File.ReadAllText(Path.Combine(bin, "module.json"))).AsObject();
            var payload = (portable ? new[] {id+".exe","web/index.html","web/app.js","web/bridge.js","web/module.css"} : new[] {id+".exe", id+".dll", id+".deps.json", id+".runtimeconfig.json", "web/index.html", "web/app.js", "web/bridge.js", "web/module.css"}).ToDictionary(path => path, path => File.ReadAllBytes(Path.Combine(bin, path)));
            // Package-only scripts must never run on the privileged host surface.
            if (output == null) payload["web/app.js"] = System.Text.Encoding.UTF8.GetBytes("throw Error('package script executed')");
            var mf = m.DeepClone();
            mf["files"] = JsonSerializer.SerializeToNode(payload.Select(p => new { path = p.Key, size = p.Value.Length, sha256 = Hash(p.Value) }));
            var manifest = JsonSerializer.SerializeToUtf8Bytes(mf);
            payload["manifest.json"] = manifest;
            string zip = Path.Combine(destination, id + ".zip");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
                foreach (var pair in payload)
                {
                    using var stream = archive.CreateEntry(pair.Key).Open();
                    stream.Write(pair.Value);
                }
            m["url"] = output == null ? new Uri(zip).AbsoluteUri : id + ".zip";
            m["size"] = new FileInfo(zip).Length;
            m["sha256"] = Hash(File.ReadAllBytes(zip));
            m["manifestSha256"] = Hash(manifest);
            m["channel"] = "stable";
            catalog[id] = m;
        }
        var registry = Json(new { schema = 1, modules = catalog });
        string file = Path.Combine(destination, "modules.json");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        if (output != null)
        {
            var signature = ModuleSignature.Sign(registry, key.ExportPkcs8PrivateKeyPem(), "local-business");
            if (ModuleSignature.Verify(registry, signature, out var code) != null || code != "untrusted_key")
                throw new InvalidOperationException("Unexpected default trust");
            File.WriteAllText(file, registry);
            File.WriteAllText(file + ".sig", signature);
            File.WriteAllText(Path.Combine(destination, "local-public.pem"), key.ExportSubjectPublicKeyInfoPem());
            Console.WriteLine("PASS default trust rejected local catalog; packages ready");
            return null;
        }
        ModuleSignature.RegisterTestKey("business", key.ExportSubjectPublicKeyInfoPem());
        ModuleSignature.AllowTestKeys = true;
        File.WriteAllText(file, registry);
        File.WriteAllText(file + ".sig", ModuleSignature.Sign(registry, key.ExportPkcs8PrivateKeyPem(), "business"));
        var ctx = new ModuleInstallContext { RegistryEnabled = true, RegistryUrls = [new Uri(file).AbsoluteUri], SigUrls = [new Uri(file + ".sig").AbsoluteUri], Emit = (_,_) => {}, OnDisable = ModuleSupervisor.Disable };
        ctx.OnEnable = (id, record) => ModuleSupervisor.Enable(id, record, ctx.ModulesDir, ctx.DataRoot, ctx.HostVersion, ctx.Emit);
        return ctx;
    }
    [STAThread] static int Main(string[] args)
    {
        if (args.Length == 0 && Path.GetFileName(Environment.ProcessPath) == "gameCHS.exe" && File.Exists("probe.input"))
        {
            using var marker = new StreamWriter(new FileStream("probe.result", FileMode.CreateNew));
            marker.Write(Environment.CurrentDirectory);
            return 0;
        }
        if (args.Length == 3 && args[0] == "--local-catalog")
        {
            Package(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]));
            return 0;
        }
        if (args.Length != 1) return 2;
        var app = new Application();
        var grid = new Grid();
        var window = new Window { Content = grid, Left = -3200, Top = -1600, Width = 1080, Height = 648, ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None, WindowStartupLocation = WindowStartupLocation.Manual };
        window.Loaded += async (_,_) =>
        {
            int code = 0;
            try { await Test(grid, Path.GetFullPath(args[0])).WaitAsync(TimeSpan.FromSeconds(65)); }
            catch (Exception ex) { Console.WriteLine(ex); code = 1; }
            finally { ModuleSupervisor.ShutdownAll(); app.Shutdown(code); }
        };
        return app.Run(window);
    }
    static async Task Test(Grid grid, string build)
    {
        var ctx = Package(build);
        void Ok(string op, Dictionary<string,object> result) => Check(op + " " + Json(result), (bool)result["ok"]);
        foreach (var id in Ids)
        {
            Ok("install " + id, await ModuleInstaller.InstallAsync(id, ctx));
            Ok("enable " + id, await Task.Run(() => ModuleInstaller.SetEnabled(id, true, ctx)));
            Check(id + " assets", ModuleSupervisor.Page(id)?.ReadAssets(default).Count == 4);
        }
        Check("isolated settings", AppPaths.DataDir == Root);
        Check("legacy channel cannot invoke official workers", Ids.All(id => ModuleSupervisor.Call(id,"health",new()) == null));
        var config = new AppSettings { Theme = "custom", BgZoom = 1.8, BgOffsetX = .25, BgOffsetY = -.1, CardBrightness = 55 };
        SettingsStore.Save(config);
        var copy = SettingsStore.Load();
        Check("settings crop roundtrip", copy.BgZoom == 1.8 && copy.BgOffsetX == .25 && copy.BgOffsetY == -.1);
        copy.Theme = "day";
        using (File.Open(AppPaths.SettingsFile + ".lock", FileMode.Open, FileAccess.Write, FileShare.None))
        {
            try { SettingsStore.Save(copy); throw new Exception("write should have failed"); } catch (IOException) { }
            Check("blocked save keeps old settings", SettingsStore.Load().Theme == "custom");
        }
        SettingsStore.Save(copy);
        File.WriteAllText(AppPaths.SettingsFile, "{");
        Check("corrupt settings recover", SettingsStore.Load().CardBrightness == 55 && SettingsStore.Load().Theme == "custom");
        var backup = File.ReadAllBytes(AppPaths.SettingsFile + ".bak");
        SettingsStore.Save(copy);
        Check("repair retains good backup", SettingsStore.Load().Theme == "day" && backup.SequenceEqual(File.ReadAllBytes(AppPaths.SettingsFile + ".bak")));
        var png = Path.Combine(Root,"sample.png");
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(3000,1200,96,96,System.Windows.Media.PixelFormats.Gray8,null,Enumerable.Range(0,3600000).Select(i => (byte)((i % 24 < 12) ? 0 : 255)).ToArray(),3000)));
        using (var stream = File.Create(png)) encoder.Save(stream);
        var preview = await Task.Run(() => BackgroundImageLoader.Load(png));
        using (var jpeg = new MemoryStream(Convert.FromBase64String(preview.Split(',')[1]))) {
            var frame = System.Windows.Media.Imaging.BitmapFrame.Create(jpeg);
            Check("bounded JPEG preview", preview.StartsWith("data:image/jpeg;base64,") && frame.PixelWidth == 2560 && frame.PixelHeight == 1024);
        }
        foreach (int size in new[] {0, 1024, 32*1024*1024+1}) {
            using (var invalid = File.Create(png)) invalid.SetLength(size);
            try { BackgroundImageLoader.Load(png); throw new Exception("accepted invalid image"); }
            catch (InvalidDataException) { Check("reject invalid image " + size,true); }
        }
        Check("reject unsigned runtime image", !RuntimeService.MicrosoftSigned(png));
        var x86 = new RuntimeService.VcStatus("x86",true,"14.1");
        var x64 = new RuntimeService.VcStatus("x64",false,"");
        Check("VC 32-bit only", RuntimeService.DescribeVc([x86]).State == "ok");
        Check("VC partial", RuntimeService.DescribeVc([x86,x64]).State == "partial");
        Check("VC missing", RuntimeService.DescribeVc([x86 with {Installed=false},x64]).State == "missing");
        Check("VC uncertain blocks installer", RuntimeService.DescribeVc([x86,x64 with {Installed=null}]) is { State: "unknown", Actionable: false });
        var installed = x64 with { Installed = true };
        Task<int?> Never(string _) => throw new Exception("unexpected installer");
        Check("skip installed", (await RuntimeService.InstallVcAsync(() => [x86,installed], Never)).Contains("无需"));
        Check("skip unknown", (await RuntimeService.InstallVcAsync(() => [x86,x64 with {Installed=null}], Never)).Contains("无法确认"));
        var finish = new TaskCompletionSource<int?>();
        bool done = false;
        var pending = RuntimeService.InstallVcAsync(() => [x86,done ? installed : x64], arch => arch == "x64" ? finish.Task : Never(arch));
        Check("wait for missing architecture only", !pending.IsCompleted);
        Check("block concurrent installer", (await RuntimeService.InstallVcAsync(() => [x86,x64], Never)).Contains("进行"));
        done = true;
        finish.SetResult(0);
        Check("detect success after exit", (await pending).Contains("安装完成"));
        foreach (var (code,expected) in new (int?,string)[] { (1223,"取消"),(1602,"取消"),(3010,"重启"),(1641,"重启"),(1603,"失败"),(null,"失败"),(0,"未检测到") })
            Check("simulate installer exit " + (code?.ToString() ?? "null"), (await RuntimeService.InstallVcAsync(() => [x86,x64], _ => Task.FromResult(code))).Contains(expected));
        var localVc = RuntimeService.Scan().Single(r => r.Key == "vc2022");
        Console.WriteLine("VC local " + localVc.State + " " + localVc.Sub);
        var games = Path.Combine(Root, "样本", "晨光");
        Directory.CreateDirectory(games);
        File.WriteAllText(Path.Combine(games, "game.exe"), "fixture");
        // The test executable has a no-argument probe mode; no real game is started.
        foreach (var file in new[]{"BusinessModules.dll","BusinessModules.deps.json","BusinessModules.runtimeconfig.json","Microsoft.Web.WebView2.Core.dll","Microsoft.Web.WebView2.Wpf.dll"})
            File.Copy(Path.Combine(AppContext.BaseDirectory,file),Path.Combine(games,file));
        File.Copy(Path.Combine(AppContext.BaseDirectory,"BusinessModules.exe"),Path.Combine(games,"gameCHS.exe"));
        File.WriteAllText(Path.Combine(games,"probe.input"),"only in test");
        File.WriteAllText(Path.Combine(games, "エンジン設定.exe"), "text fixture");
        Directory.CreateDirectory(Path.Combine(games, "修正补丁"));
        File.WriteAllText(Path.Combine(games, "修正补丁", "gameCHS.exe"), "old fixture");
        var script = Path.Combine(Root, "对白.ks");
        const string original = ";注释\n桜が咲く。\n\nこんにちは、[name]。";
        File.WriteAllText(script, original);
        int picks = 0;
        string input = Path.Combine(Root, "补丁源"), output = Path.Combine(Root, "补丁恢复");
        Directory.CreateDirectory(Path.Combine(input, "data"));
        Directory.CreateDirectory(output);
        string patchFile = Path.Combine(input, "data", "中文.ks");
        File.WriteAllText(patchFile, "第一版");
        File.WriteAllText(Path.Combine(input, "说明.txt"), "fixture");
        string saves = Path.Combine(games, "savedata"), restoredSaves = Path.Combine(Root, "存档恢复");
        Directory.CreateDirectory(saves);
        Directory.CreateDirectory(restoredSaves);
        string saveFile = Path.Combine(saves, "slot 01.sav");
        File.WriteAllText(saveFile, "进度一");
        var chosenExe = Path.Combine(Directory.CreateDirectory(Path.Combine(Root,"新安装")).FullName,"Star.exe");
        File.WriteAllText(chosenExe,"fixture");
        string Pick(string action)
        {
            picks++;
            return action switch { "library.pick" => chosenExe, "library.scan" => games, "patch.importFile" => patchFile, "patch.importFolder" => input, "patch.restore" => output, "save.importFile" => saveFile, "save.importFolder" => saves, "save.restore" => restoredSaves, "text.extract" => script, _ => null };
        }
        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Root, "wv"));
        using var main = new WebView2();
        grid.Children.Add(main);
        await main.EnsureCoreWebView2Async(env);
        var host = main.CoreWebView2;
        var starts = new List<System.Diagnostics.ProcessStartInfo>();
        var view = new ModulePageView(grid, main, AppInfo.Version, _ => {}, Pick, info => {
            starts.Add(info);
            if (info.FileName != Path.Combine(games,"gameCHS.exe")) return;
            using var probe = System.Diagnostics.Process.Start(info);
            if (!probe.WaitForExit(5000) || probe.ExitCode != 0) throw new InvalidOperationException("probe failed");
        });
        string session = null;
        host.SetVirtualHostNameToFolderMapping("app.local", AppAssets.ExtractWebRoot(), CoreWebView2HostResourceAccessKind.Allow);
        host.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        host.WebResourceRequested += (_, e) =>
        {
            if (!e.Request.Uri.StartsWith("https://app.local/", StringComparison.Ordinal))
                e.Response = env.CreateWebResourceResponse(null, 403, "test", "Cache-Control: no-store");
        };
        host.WebMessageReceived += async (_, e) =>
        {
            if (e.Source != "https://app.local/index.html") return;
            using var d = JsonDocument.Parse(e.WebMessageAsJson);
            var r = d.RootElement;
            var id = r.GetProperty("id").GetInt32();
            var p = r.GetProperty("payload").Clone();
            object data = null;
            switch (r.GetProperty("action").GetString())
            {
                case "init":
                    var saved = SettingsStore.Load();
                    data = new { version="1.1.3", settings = new { saved.Theme, saved.AfterAction, saved.BgZoom, saved.BgOffsetX, saved.BgOffsetY, saved.CardBrightness, saved.BgBrightness, saved.FontBrightness, saved.CardBlur, customBg = saved.CustomBgData }, modules = Array.Empty<object>(), engines = Array.Empty<object>(), runtime = Array.Empty<object>() }; break;
                case "runtime.scan": data = RuntimeService.Scan(); break;
                case "background.pick": data = preview; break;
                case "settings.save":
                    if (p.TryGetProperty("afterAction", out var after)) {
                        var s = SettingsStore.Load();
                        s.AfterAction = after.GetString();
                        try { SettingsStore.Save(s); } catch (IOException) { host.PostWebMessageAsJson(Json(new { id, ok = false, error = "locked" })); return; }
                    }
                    if (p.TryGetProperty("customBg",out var bg)) {
                        var s = SettingsStore.Load();
                        s.Theme = p.GetProperty("theme").GetString();
                        s.CustomBgData = bg.GetString();
                        s.BgZoom = p.GetProperty("bgZoom").GetDouble();
                        s.BgOffsetX = p.GetProperty("bgOffsetX").GetDouble();
                        s.BgOffsetY = p.GetProperty("bgOffsetY").GetDouble();
                        try { SettingsStore.Save(s); } catch (IOException) { host.PostWebMessageAsJson(Json(new { id, ok = false, error = "locked" })); return; }
                    }
                    data = true; break;
                case "module.list":
                    var state = ModuleHost.List();
                    foreach (var m in state.Modules) { m.WebEntry = ModuleSupervisor.Page(m.Id)?.Entry; m.RuntimeState = "running"; }
                    data = state; break;
                case "module.ui.open": data = session = view.OpenOfficial(p.GetProperty("id").GetString()); break;
                case "module.ui.call": data = await view.CallOfficialAsync(p); break;
                case "module.page.open": data = await view.OpenAsync(p.GetProperty("id").GetString(), p); break;
                case "module.page.close": session = null; view.Close(); data = true; break;
                case "module.page.layout": data = view.Layout(p); break;
            }
            host.PostWebMessageAsJson(Json(new { id, ok = true, data }));
        };
        async Task Until(string name, Func<Task<bool>> predicate)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 6500)
            {
                if (await predicate()) { Check(name, true); return; }
                await Task.Delay(40);
            }
            var current = host;
            throw new Exception(name + " " + await current.ExecuteScriptAsync("[currentPage,document.querySelector('.page.active')?.shadowRoot?.textContent.slice(0,300),window.viewError]"));
        }
        const string active = "document.querySelector('.page.active').shadowRoot";
        Task<string> Js(string js) => host.ExecuteScriptAsync("(()=>{const scope=" + active + ", $=id=>scope.getElementById(id);" + js + "})()");
        Task Expect(string name, string test) => Until(name, async () => await Js("return !scope.querySelector('.surface').inert && (" + test + ")") == "true");
        async Task Shot(string name)
        {
            using var file = File.Create(Path.Combine(Root, name + ".png"));
            await host.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);
        }
        async Task<byte[]> Pixels(int x, int y, int width, int height)
        {
            using var png = new MemoryStream();
            await host.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, png);
            png.Position = 0;
            var image = System.Windows.Media.Imaging.BitmapFrame.Create(png);
            var pixels = new System.Windows.Media.Imaging.FormatConvertedBitmap(image, System.Windows.Media.PixelFormats.Gray8, null, 0);
            double scale = pixels.PixelWidth / main.ActualWidth;
            int w = (int)(width * scale), h = (int)(height * scale);
            var buffer = new byte[w * h];
            pixels.CopyPixels(new Int32Rect((int)(x*scale), (int)(y*scale), w, h), buffer, w, 0);
            return buffer;
        }
        async Task Paint()
        {
            await host.ExecuteScriptAsync("window.painted=false;requestAnimationFrame(()=>requestAnimationFrame(()=>window.painted=true))");
            await Until("compositor frames", async () => await host.ExecuteScriptAsync("window.painted") == "true");
        }
        byte[] top = null;
        async Task Open(string id)
        {
            await host.ExecuteScriptAsync("document.querySelector('[data-page=mod-" + id + "]').click()");
            await HostCheck("visible " + id, "currentPage==='mod-" + id + "' && !!document.querySelector('.page.active:not([aria-busy])')?.shadowRoot?.querySelector('header button')");
            Check("one native surface " + id, grid.Children.Count == 1 && Front(main,300,220) && Front(main,main.ActualWidth-70,96) && Front(main,35,180));
            await Expect("initial request settled " + id, "!$('notice').textContent");
            Check("button hit " + id, await Js("const b=scope.querySelector('header button'),r=b.getBoundingClientRect();return b.contains(scope.elementFromPoint(r.x+r.width/2,r.y+r.height/2))") == "true");
            Check("shared wallpaper " + id, await Js("return customImg===window.originalBg && !scope.querySelector('img,script,iframe') && !performance.getEntriesByType('resource').some(e=>e.name.includes('host-'))") == "true");
            Check("card transparency and blur " + id, await Js("const s=getComputedStyle(scope.querySelector('#intro,#rows'));return s.backgroundColor.includes('0.45') && s.backdropFilter.includes('blur(14px)') && s.opacity==='1'") == "true");
            Check("opaque primary button " + id, await Js("return getComputedStyle(scope.querySelector('header button')).backgroundImage.includes('linear-gradient')") == "true");
            await Paint();
            var strip = await Pixels(5,42,1040,12);
            var diff = strip.Select((v,i) => Math.Abs(v-top[i])).ToArray();
            Console.WriteLine($"strip {id} changed={diff.Count(d=>d!=0)} max={diff.Max()} first={Array.FindIndex(diff,d=>d!=0)} last={Array.FindLastIndex(diff,d=>d!=0)}");
            // Grayscale conversion can round a channel by one; a missing border or
            // shifted stripe produces a much larger step. Check every pixel, not an average.
            Check("divider and wallpaper stable " + id, diff.Max() <= 1);
        }
        async Task Deny(string name, string action, object args, string key = null, string id = "gamecenter")
        {
            var msg = new { source = "hy-module", id, requestId = 1, action, @params = args };
            var reply = await view.CallOfficialAsync(JsonSerializer.SerializeToElement(new {session = key ?? session, message = msg}));
            Check(name, reply == null || !reply.Value.GetProperty("ok").GetBoolean());
        }
        host.Navigate("https://app.local/index.html");
        await Until("both navigation entries", async () => await host.ExecuteScriptAsync("document.querySelectorAll('.rail [data-page^=mod-]').length") == "2");
        await host.ExecuteScriptAsync("go('analyze');go('env');go('env')");
        SideButton(main, 1);
        await HostCheck("native X1 back one distinct page", "currentPage==='analyze' && document.querySelector('.rail .nav.active').dataset.page==='analyze'");
        SideButton(main, 2);
        await HostCheck("native X2 forward one page", "currentPage==='env' && !hostState?.error");
        const string sideEvents = """
            window.side=(button,target=document.body)=>['mousedown','mouseup','auxclick'].map(type=>
              !target.dispatchEvent(new MouseEvent(type,{composed:true,bubbles:true,cancelable:true,button,buttons:type==='mousedown'?(button===3?8:16):0}))).every(Boolean);
            """;
        await host.ExecuteScriptAsync(sideEvents);
        Check("cancel complete mouse sequence; one step only", await host.ExecuteScriptAsync("side(3) && currentPage==='analyze' && side(4) && currentPage==='env'")=="true");
        Check("middle click ignored", await host.ExecuteScriptAsync("!side(1) && currentPage==='env'")=="true");
        Check("modal keeps cursor in history", await host.ExecuteScriptAsync("openMask('helpMask');side(3);closeMask('helpMask');currentPage==='env' && side(3) && currentPage==='analyze'")=="true");
        Check("branch discards forward history", await host.ExecuteScriptAsync("go('wiki');side(4);currentPage==='wiki'")=="true");
        Check("history boundaries and adjacent presses", await host.ExecuteScriptAsync("side(3);side(3);side(3);currentPage==='tasks' && side(4) && side(4) && currentPage==='wiki'")=="true");
        await host.ExecuteScriptAsync("go('tasks')");
        const string rail = "[...document.querySelectorAll('.rail .nav')].map(b=>b.dataset.page).join(',')";
        const string standard = "tasks,analyze,env,wiki,mod-gamecenter,mod-translation,nav,settings";
        async Task Order(string label, string expected) => await Until(label, async () => await host.ExecuteScriptAsync(rail) == Json(expected));
        await Order("modules before navigation and settings", standard);
        const string changeAction = "window.chooseDone=v=>{doneSelect.value=v;doneSelect.dispatchEvent(new Event('change'))};";
        await HostCheck("completion selector", "doneSelect.tagName==='SELECT' && doneSelect.options.length===3 && doneSelect.value==='仅通知'");
        await host.ExecuteScriptAsync(changeAction + "window.finishSample=id=>applyTaskSnapshot({id,status:'done',file:id+'.zip',layers:[]});finishSample('alpha');finishSample('alpha')");
        await HostCheck("one notification for completion", "[...document.querySelectorAll('.toast')].filter(t=>t.textContent.includes('alpha.zip')).length===1");
        await host.ExecuteScriptAsync("chooseDone('完成后打开输出目录')");
        await HostCheck("select open folder", "!doneSelect.disabled && savedAction==='完成后打开输出目录'");
        using (File.Open(AppPaths.SettingsFile + ".lock",FileMode.Open,FileAccess.Write,FileShare.None))
        {
            await host.ExecuteScriptAsync("chooseDone('完成后无动作')");
            await HostCheck("failed save restores previous selection", "!doneSelect.disabled && doneSelect.value==='完成后打开输出目录' && document.getElementById('toasts').textContent.includes('未能保存')");
        }
        await host.ExecuteScriptAsync("chooseDone('完成后无动作')");
        await HostCheck("silence saved", "!doneSelect.disabled && savedAction==='完成后无动作'");
        await host.ExecuteScriptAsync("finishSample('beta')");
        await HostCheck("silent completion still updates card", "hostTasks.get('beta').status==='done' && !document.getElementById('toasts').textContent.includes('beta.zip')");
        await host.ExecuteScriptAsync("go('settings');document.getElementById('railToggle').click()");
        Check("order buttons at boundaries", await host.ExecuteScriptAsync("railList.children.length===8 && railList.firstChild.querySelector('button').disabled && railList.lastChild.querySelector('button:last-child').disabled") == "true");
        await host.ExecuteScriptAsync("railList.children[4].querySelector('button').click();railList.lastChild.querySelector('button').click()");
        const string custom = "tasks,analyze,env,mod-gamecenter,wiki,mod-translation,settings,nav";
        await Order("move module and built-in", custom);
        await Until("selection follows settings", async () => await host.ExecuteScriptAsync("Math.abs(pill.getBoundingClientRect().top-document.querySelector('.rail .active').getBoundingClientRect().top)<1") == "true");
        await host.ExecuteScriptAsync("window.beforeReload=true");
        host.Reload();
        await Until("order restored after reload", async () => await host.ExecuteScriptAsync("!window.beforeReload && (" + rail + ")==='" + custom + "'") == "true");
        await HostCheck("completion setting restored after reload", "doneSelect.value==='完成后无动作'");
        await host.ExecuteScriptAsync("removeModulePages('gamecenter')");
        await Order("disabled module omitted", "tasks,analyze,env,wiki,mod-translation,settings,nav");
        await host.ExecuteScriptAsync("refreshModules()");
        await Order("module position retained", custom);
        await host.ExecuteScriptAsync("go('settings');railToggle.click();railReset.click()");
        await Order("restore defaults", standard);
        Check("preference removed", await host.ExecuteScriptAsync("localStorage.getItem(railOrderKey)===null") == "true");
        await host.ExecuteScriptAsync("railDrag={row:railList.lastChild,pointer:7};railList.onpointermove({pointerId:7,clientY:0});railList.onpointerup({pointerId:7})");
        await Order("drag last to first", "settings,tasks,analyze,env,wiki,mod-gamecenter,mod-translation,nav");
        await host.ExecuteScriptAsync("railReset.click();railToggle.click();go('env');document.getElementById('rescanBtn').click()");
        async Task HostCheck(string label, string code) => await Until(label, async () => await host.ExecuteScriptAsync(code) == "true");
        await HostCheck("rescan shows registry details", "document.querySelector('#runtimeBox .env-sub')?.textContent===" + Json(localVc.Sub));
        await host.ExecuteScriptAsync("renderRuntime([{state:'partial',key:'vc2022'},{state:'unknown',actionable:false}])");
        await HostCheck("partial vs unknown", "document.querySelector('#runtimeBox .chip').textContent==='部分缺失' && document.querySelector('#runtimeBox .env-row:last-child button').disabled");
        await host.ExecuteScriptAsync("go('settings');document.getElementById('customCard').click()");
        await HostCheck("host preview opens crop", "cropMask.classList.contains('show') && cropImg.naturalWidth===2560");
        await host.ExecuteScriptAsync("window.wheelTest=(d,ctrl=true)=>{const r=cropFrame.getBoundingClientRect();return cropFrame.dispatchEvent(new WheelEvent('wheel',{bubbles:true,cancelable:true,ctrlKey:ctrl,deltaY:d,clientX:r.left+r.width*.65,clientY:r.top+r.height*.4}))}");
        await HostCheck("ordinary wheel unchanged", "wheelTest(-120,false)&&cropState.zoom===1");
        await HostCheck("Ctrl wheel intercepted", "!wheelTest(-120)&&cropState.zoom===1.12");
        await host.ExecuteScriptAsync("for(let i=0;i<500;i++)wheelTest(-120)");
        await HostCheck("500 wheel events bounded", "cropState.zoom===3 && document.getElementById('cropPercent').textContent.includes('300%') && devicePixelRatio>0");
        Check("host zoom unchanged", main.ZoomFactor == 1);
        await host.ExecuteScriptAsync("for(let i=0;i<500;i++)wheelTest(120);document.getElementById('cropCancel').click()");
        await HostCheck("cancel releases image", "!cropMask.classList.contains('show') && !cropImg.hasAttribute('src') && !customBg.url && cropState.zoom===1");
        await host.ExecuteScriptAsync("document.getElementById('customCard').click()");
        await HostCheck("reopen preview", "cropMask.classList.contains('show')");
        using (File.Open(AppPaths.SettingsFile + ".lock",FileMode.Open,FileAccess.Write,FileShare.None)) {
            await host.ExecuteScriptAsync("wheelTest(-120);document.getElementById('cropApply').click()");
            await HostCheck("save error preserves crop", "!document.getElementById('cropApply').disabled && cropMask.classList.contains('show') && !customBg.url");
        }
        await host.ExecuteScriptAsync("document.getElementById('cropApply').click()");
        await HostCheck("save crop on retry", "root.dataset.theme==='custom' && !cropMask.classList.contains('show') && customBg.zoom===1.12 && customBg.fx<0 && customBg.fy>0");
        await host.ExecuteScriptAsync("window.beforeReload=true");
        host.Reload();
        await HostCheck("restore crop on reload", "!window.beforeReload && customImg.naturalWidth===2560 && customBg.zoom===1.12 && customBg.fx<0 && customBg.fy>0 && modulePages.size===2");
        await host.ExecuteScriptAsync("window.originalBg=customImg;window.viewError='';for(const id of officialViews.keys()) officialTemplate(id).catch(e=>window.viewError=String(e));go('analyze')");
        await HostCheck("analysis visible", "document.querySelector('#anMapCard').getBoundingClientRect().height>150");
        await Paint();
        top = await Pixels(5,42,1040,12);
        int rowWidth = (int)(1040 * System.Windows.Media.VisualTreeHelper.GetDpi(main).DpiScaleX);
        var border = top.Chunk(rowWidth).Select(row => row.Average(x=>(double)x)).ToArray();
        Check("actual bright divider present", border.Max() - border.Min() > 5);
        var box = JsonSerializer.Deserialize<int[]>(await host.ExecuteScriptAsync("(()=>{const r=document.querySelector('#anMapCard').getBoundingClientRect();return [Math.round(r.x+25),Math.round(r.y+r.height*.5)]})()"));
        async Task<int> Contrast()
        {
            var row = await Pixels(box[0],box[1],180,3);
            return row.Max()-row.Min();
        }
        var stable = await Contrast();
        // Reproduce the intermediate state of the old whole-page fade on the same frame geometry.
        await host.ExecuteScriptAsync("document.querySelector('#page-analyze').style.opacity='.95'");
        await Paint();
        var faded = await Contrast();
        await host.ExecuteScriptAsync("document.querySelector('#page-analyze').style.removeProperty('opacity');go('tasks')");
        await Paint();
        await host.ExecuteScriptAsync("go('analyze');window.samples=[];function sample(){const p=getComputedStyle(document.querySelector('#page-analyze'));samples.push([p.opacity,p.transform,getComputedStyle(document.querySelector('#anMapCard')).backdropFilter]);if(samples.length<16)requestAnimationFrame(sample)}sample()");
        var first = await Contrast();
        Console.WriteLine($"stripe contrast old opacity={faded} stable={stable} first capture={first}");
        Check("blur active on return", stable < 10 && first < 10 && faded > stable + 15);
        await HostCheck("sixteen transition samples", "samples.length===16 && samples.every(([o,t,b])=>o==='1' && t==='none' && b.includes('blur(14px)'))");
        Check("reject unknown inline id", view.OpenOfficial("other") == null);
        Check("reject old window path", !await view.OpenAsync("gamecenter", default));
        await Open("gamecenter");
        await Expect("empty library", "$('stats').textContent.includes('共 0')");
        var window = Window.GetWindow(grid);
        var oldWidth = main.ActualWidth;
        var oldHeight = main.ActualHeight;
        string Geometry() => $"window={window.ActualWidth}x{window.ActualHeight} client={main.ActualWidth}x{main.ActualHeight} zoom={main.ZoomFactor}";
        Console.WriteLine("initial " + Geometry() + " web=" + await host.ExecuteScriptAsync("[innerWidth,innerHeight,devicePixelRatio]"));
        await HostCheck("baseline viewport matches browser client", $"Math.abs(innerWidth-{Json(oldWidth/main.ZoomFactor)})<=1 && Math.abs(innerHeight-{Json(oldHeight/main.ZoomFactor)})<=1");
        window.Width = 870;
        window.Height = 525;
        await HostCheck("resize keeps module and rail accessible", "innerWidth<900 && document.querySelector('.page.active').shadowRoot.querySelector('#scan').getBoundingClientRect().right<=innerWidth");
        Check("one surface resized", main.ActualWidth < oldWidth - 100 && grid.Children.Count==1 && Front(main,35,180));
        window.Width = 1080;
        window.Height = 648;
        // WM_SIZE can deliver width and height separately. Compare the WebView client,
        // not the outer WPF window, whose resize frame varies with system settings.
        await Until("restore module full viewport", async () => Math.Abs(main.ActualWidth-oldWidth)<=1 && Math.Abs(main.ActualHeight-oldHeight)<=1 &&
            await host.ExecuteScriptAsync($"Math.abs(innerWidth-{Json(oldWidth/main.ZoomFactor)})<=1 && Math.abs(innerHeight-{Json(oldHeight/main.ZoomFactor)})<=1") == "true");
        Console.WriteLine("restored " + Geometry() + " web=" + await host.ExecuteScriptAsync("[innerWidth,innerHeight,devicePixelRatio]"));
        // Check actual page content each animation tick, not just the navigation state.
        await host.ExecuteScriptAsync("""
            window.switchSamples=[];window.missed=[];
            (async()=>{
              const frame=()=>new Promise(resolve=>requestAnimationFrame(resolve));
              const bg=customImg.getBoundingClientRect(), line=document.querySelector('.body').getBoundingClientRect().top;
              for(let n=0;n<8;n++) for(const id of ['mod-translation','analyze','mod-gamecenter']) {
                go(id);
                await frame();
                const page=document.querySelector('.page.active');
                const card=id==='analyze'?page.querySelector('#anMapCard'):page.shadowRoot?.querySelector('#intro,#filters');
                const rect=customImg.getBoundingClientRect();
                switchSamples.push(!!card && card.getBoundingClientRect().height>0 && getComputedStyle(card).backdropFilter.includes('blur(14px)') &&
                  page.id==='page-'+id && getComputedStyle(page).opacity==='1' && win.scrollTop===0 && win.scrollLeft===0 &&
                  rect.x===bg.x && rect.y===bg.y && rect.width===bg.width && rect.height===bg.height && document.querySelector('.body').getBoundingClientRect().top===line);
                if(!switchSamples.at(-1)) missed.push([id,page.id,card?.getBoundingClientRect().height,card && getComputedStyle(card).backdropFilter,rect.x-bg.x,rect.y-bg.y,rect.width-bg.width,rect.height-bg.height,win.scrollTop,win.scrollLeft]);
              }
            })();
            """);
        await HostCheck("24 frame-paced switches", "switchSamples.length===24");
        Check("controls, wallpaper and divider stable " + await host.ExecuteScriptAsync("missed.slice(0,3)"), await host.ExecuteScriptAsync("switchSamples.every(Boolean)")=="true");
        await HostCheck("session settled", "pendingReqs.size===0");
        var oldSession = session;
        await host.ExecuteScriptAsync("for(let i=0;i<12;i++){go('mod-translation');go('mod-gamecenter')}go('tasks')");
        await Until("rapid close cancels pending module", async () => session==null && await host.ExecuteScriptAsync("pendingReqs.size===0 && [...modulePages.values()].every(x=>!x.page.shadowRoot?.childElementCount)")=="true");
        await Open("gamecenter");
        await Expect("reopened library", "$('stats').textContent.includes('共 0')");
        await host.ExecuteScriptAsync(sideEvents);
        var sessionBeforeBack = session;
        await Js("side(3,$('scan'))");
        await HostCheck("side button exits official module", "currentPage==='tasks'");
        await host.ExecuteScriptAsync("side(4)");
        await Expect("forward reopens clean library", "$('stats').textContent.includes('共 0')");
        Check("history creates fresh authorization", session!=null && session!=sessionBeforeBack);
        await Deny("history revoked prior session", "library.scan",new {},sessionBeforeBack);
        await Deny("reject stale session", "library.scan", new {}, oldSession);
        await Deny("reject mismatched identity", "library.scan", new {}, id:"translation");
        await Deny("reject wrong module", "text.extract", new {});
        await Deny("reject page path", "library.scan", new { directory = "forbidden" });
        await Deny("reject host action", "task.start", new {});
        await Deny("reject injected manual EXE", "library.pick", new { file = "forbidden" });
        await Deny("reject injected relocation path", "library.attach", new { candidate = "fake", executable = "forbidden" });
        await Deny("no delete option", "library.remove", new { gameId="fake",revision=0,deleteFiles=true });
        Check("no unauthorized picker", picks == 0);
        await Js("$('scan').click()");
        await Expect("scan", "$('choices').textContent.includes('晨光')");
        await Js("side(3,$('choices'))");
        await Expect("scan back", "!$('library').hidden && $('candidates').hidden && !$('manual').hidden");
        await Js("side(4)");
        await Expect("scan forward", "$('library').hidden && !$('candidates').hidden && $('manual').hidden");
        Check("scan navigation never repeats picker", picks==1);
        await Expect("one game, two launchers", "$('choices').children.length===1 && $('choices').querySelector('select').options.length===2 && $('choices').querySelector('select').selectedOptions[0].textContent.includes('CHS')");
        await Expect("tools and archived launchers collapsed", "!$('otherFiles').open && $('excluded').children.length===2 && !$('excluded').querySelector('button') && !$('choices').textContent.includes('設定')");
        await Shot("scan-groups");
        await Js("const s=$('choices').querySelector('select');s.selectedIndex=1;s.dispatchEvent(new Event('change'));$('choices').querySelector('button').click()");
        await Expect("add", "$('stats').textContent.includes('共 1') && $('rows').textContent.includes('game.exe')");
        await Js("const s=$('choices').querySelector('select');s.selectedIndex=0;s.dispatchEvent(new Event('change'));$('choices').querySelector('button').click()");
        await Expect("change launcher without duplicating game", "$('stats').textContent.includes('共 1') && $('rows').textContent.includes('gameCHS.exe') && $('choices').querySelector('button').disabled");
        await Js("$('done').click()");
        await Expect("return", "!$('library').hidden");
        await Expect("game actions in requested order", "[...$('rows').querySelector('.game-actions').children].map(x=>x.title||x.textContent).join('|')==='启动游戏|打开文件位置|想玩|补丁|存档|收藏|编辑游戏资料'");
        await Expect("star and pencil icons", "$('rows').querySelectorAll('.star svg,.edit svg').length===2 && $('rows').querySelector('.star').getAttribute('aria-pressed')==='false'");
        await Deny("no launch path from page", "library.launch",new { gameId="fake",revision=0,path="game.exe" });
        await Deny("no reveal path from page", "library.reveal",new { gameId="fake",revision=0,directory=games });
        await Deny("no launch from closed session", "library.launch",new { gameId="fake",revision=0 },oldSession);
        Check("no unexpected start",starts.Count==0);
        await Js("$('rows').querySelector('.launch').click()");
        await Expect("launch request", "$('notice').textContent.includes('已发送启动请求')");
        Check("launch uses selected exe with game working directory", starts.Count==1 && starts[0].FileName==Path.Combine(games,"gameCHS.exe") && starts[0].WorkingDirectory==games && !starts[0].UseShellExecute && starts[0].ArgumentList.Count==0);
        Check("probe ran in game folder", File.ReadAllText(Path.Combine(games,"probe.result"))==games);
        await Js("$('rows').querySelector('.folder').click()");
        await Expect("reveal request", "!$('notice').textContent");
        Check("explorer targets selected launcher", starts.Count==2 && Path.GetFileName(starts[1].FileName)=="explorer.exe" && starts[1].ArgumentList.SequenceEqual(new[]{"/select,",Path.Combine(games,"gameCHS.exe")}));
        await Js("$('rows').querySelector('.star').click()");
        await Expect("star on", "$('rows').querySelector('.star').getAttribute('aria-pressed')==='true' && $('stats').textContent.includes('收藏 1')");
        await Js("$('rows').querySelector('.star').click()");
        await Expect("star off", "$('rows').querySelector('.star').title==='收藏' && $('stats').textContent.includes('收藏 0')");
        await Js("$('rows').querySelector('.edit').click()");
        await Expect("editor", "$('editor').open");
        await Js("$('tags').value='剧情，日常';$('progress').value='playing';$('favorite').checked=true;$('save').click()");
        await Expect("metadata", "$('rows').textContent.includes('剧情') && $('rows').textContent.includes('在玩') && $('stats').textContent.includes('收藏 1')");
        await Shot("library");
        window.Width=860;
        await HostCheck("minimum width applied", "innerWidth<880");
        await Expect("all controls fit at minimum width", "[...$('rows').querySelectorAll('.game-actions>*')].every(x=>{let r=x.getBoundingClientRect();return r.left>0 && r.right<innerWidth && r.width>0 && r.height>0 && $('rows').getBoundingClientRect().right>=r.right})");
        await Shot("library-small");
        window.Width=1080;
        await HostCheck("normal width restored", "innerWidth>1000");
        await Js("window.hit=(id,label)=>Array.from($(id).querySelectorAll('button')).find(b=>b.textContent===label).click();hit('rows','补丁')");
        await Expect("patch manager", "!$('patches').hidden && $('patchTitle').textContent.includes('晨光')");
        foreach (var method in new [] { "importFile", "importFolder", "restore" })
            await Deny("reject patch path " + method, "patch."+method, new { file = "fake", directory = "fake" });
        Check("no extra picker", picks == 1);
        await Js("$('patchName').value='简体中文补丁';$('patchVersion').value='1.0';$('patchNote').value='初版';$('patchFolder').click()");
        await Expect("backup folder", "$('patchRows').textContent.includes('初版') && $('patchRows').textContent.includes('2 个文件')");
        await Js("hit('patchRows','清单')");
        await Expect("patch manifest", "$('fileRows').textContent.includes('data/中文.ks') && $('fileRows').textContent.includes('说明.txt')");
        await HostCheck("scrolling manifest keeps shell anchored", "win.scrollTop===0 && win.scrollLeft===0 && document.querySelector('.titlebar').getBoundingClientRect().top===0 && document.querySelector('.page.active').shadowRoot.querySelector('#patchFiles').getBoundingClientRect().top<innerHeight");
        await Js("side(3,$('fileRows'))");
        await Expect("manifest back", "$('patchFiles').hidden && !$('patches').hidden");
        await Js("side(3)");
        await Expect("patch back", "!$('library').hidden && $('patches').hidden");
        await Js("side(4);side(4)");
        await Expect("patch and manifest forward", "!$('patchFiles').hidden && !$('patches').hidden && $('fileRows').textContent.includes('说明.txt')");
        await Js("hit('patchRows','校验')");
        await Expect("patch verify", "$('notice').textContent.includes('2 个文件校验通过')");
        File.WriteAllText(patchFile, "第二版");
        await Js("hit('patchRows','恢复到…')");
        await Expect("restore", "$('notice').textContent.includes('已恢复 2 个文件')");
        var recovered = Directory.GetDirectories(output).Single();
        Check("restore safe", File.ReadAllText(Path.Combine(recovered, "data", "中文.ks")) == "第一版" && File.ReadAllText(patchFile) == "第二版");
        await Js("$('patchName').value='简体中文补丁';$('patchVersion').value='1.1';$('patchNote').value='修正对白';$('patchFile').click()");
        await Expect("backup single", "$('patchRows').children.length===2 && $('patchRows').textContent.includes('修正对白')");
        await Shot("patches");
        await Js("$('patchSearch').value='初版';$('patchSearch').dispatchEvent(new Event('input'))");
        await Expect("filter patch versions", "$('patchRows').children.length===1 && !$('patchRows').textContent.includes('修正对白')");
        await Js("hit('patchRows','归档')");
        await Expect("archive", "$('patchStats').textContent.includes('已归档 1 份')");
        await Js("$('patchHistory').click()");
        await Expect("archived only", "$('patchRows').textContent.includes('初版') && !$('patchRows').textContent.includes('修正对白')");
        await Js("hit('patchRows','取消归档')");
        await Expect("unarchive", "$('patchStats').textContent.includes('已归档 0 份')");
        await Js("$('patchBack').click()");
        await Expect("back to games", "!$('library').hidden && $('patches').hidden");
        await Js("hit('rows','存档')");
        await Expect("separate saves view", "$('patchTitle').textContent.includes('存档管理') && $('patchRows').textContent.includes('尚无存档') && !$('patches').textContent.includes('修正对白')");
        foreach (var method in new [] { "importFile", "importFolder", "restore" })
            await Deny("reject save path " + method, "save."+method, new { file = "fake", directory = "fake" });
        await Expect("discover savedata without a picker", "!$('saveSources').hidden && $('sourcePath').textContent.endsWith('savedata') && $('sourceMeta').textContent.includes('1 个文件') && !$('saveNow').disabled && $('saveForget').hidden");
        await Deny("reject injected save discovery path", "save.discover", new { directory = games });
        await Deny("reject injected backup path", "save.backup", new { candidate = "fake", directory = games });
        await Js("$('patchNote').value='备份备注';side(3)");
        await Expect("save form protected", "!$('patches').hidden && $('patchNote').value==='备份备注' && $('notice').textContent.includes('请先备份')");
        await Js("$('patchNote').value='';side(3)");
        await Expect("save back to list", "!$('library').hidden");
        await Js("side(4)");
        await Expect("save forward retains selection", "!$('patches').hidden && !$('saveNow').disabled && $('sourcePath').textContent.endsWith('savedata')");
        var beforeSavePicks = picks;
        var extraSave = Path.Combine(games,"game","saves");
        Directory.CreateDirectory(extraSave);
        File.WriteAllText(Path.Combine(extraSave,"1.save"),"alternative");
        await Js("$('saveAgain').click()");
        await Expect("two locations require choice", "$('saveChoice').options.length===3 && !$('saveChoice').value && $('saveNow').disabled");
        await Js("const s=$('saveChoice');s.value=[...s.options].find(o=>o.text.endsWith('savedata')).value;s.dispatchEvent(new Event('change'));$('patchName').value='第一章';$('saveNow').click()");
        await Expect("backup saves", "$('patchRows').textContent.includes('第一章') && $('patchRows').textContent.includes('1 个文件')");
        Check("automatic choice does not open picker",picks==beforeSavePicks);
        await Expect("saved location takes precedence", "$('sourcePath').textContent.endsWith('savedata') && $('sourceMeta').textContent.includes('已记住') && !$('saveForget').hidden");
        await Paint();
        await Shot("saves");
        File.WriteAllText(saveFile,"进度二");
        await Js("hit('patchRows','恢复到…')");
        await Expect("restore save", "$('notice').textContent.includes('已恢复 1 个文件')");
        Check("save progress protected",File.ReadAllText(Path.Combine(Directory.GetDirectories(restoredSaves).Single(),"slot 01.sav"))=="进度一" && File.ReadAllText(saveFile)=="进度二");
        await Js("$('saveForget').click()");
        await Expect("forget without deleting history", "$('saveForget').hidden && $('saveNow').disabled && $('patchRows').textContent.includes('第一章')");
        await Js("$('patchFolder').click()");
        await Expect("manual save fallback remembers folder", "$('patchRows').children.length===2 && $('sourceMeta').textContent.includes('已记住')");
        await Js("$('patchBack').click()");
        await Expect("back from saves", "!$('library').hidden && $('patches').hidden");
        await Js("hit('rows','补丁')");
        await Expect("patches unchanged", "$('saveSources').hidden && $('rememberLabel').hidden && $('patchTitle').textContent.includes('补丁管理') && $('patchRows').children.length===2 && !$('patchRows').textContent.includes('第一章')");
        await Js("$('patchBack').click()");
        await Expect("library after patch", "!$('library').hidden");
        await Js("$('rows').querySelector('.edit').click()");
        await Expect("manage game", "$('editor').open && $('editPath').textContent.includes('gameCHS.exe')");
        await Js("$('notes').value='草稿';$('removeGame').click()");
        await Expect("unsaved metadata protected", "!$('decision').open && $('manageHint').textContent.includes('先保存')");
        await Js("side(3,$('notes'));side(4)");
        await Expect("metadata modal blocks both buttons", "$('editor').open && $('notes').value==='草稿'");
        await Js("$('notes').value='';$('removeGame').click()");
        await Expect("remove confirmation", "$('decision').open && $('decisionHint').textContent.includes('不删除')");
        await Js("$('decline').click()");
        await Expect("cancel removal", "!$('decision').open && $('editor').open && $('stats').textContent.includes('共 1')");
        await Js("$('removeGame').click()");
        await Expect("remove confirmed again", "$('decision').open");
        await Js("$('accept').click()");
        await Expect("removed not hidden", "$('stats').textContent.includes('共 0') && $('stats').textContent.includes('已移出 1') && !$('rows').querySelector('.launch')");
        await Js("$('group').value='removed';$('filters').requestSubmit()");
        await Expect("recovery view", "$('rows').textContent.includes('恢复入库') && !$('rows').querySelector('.launch')");
        await Js("hit('rows','恢复入库')");
        await Expect("restored original tags and star", "$('group').value==='all' && $('rows').textContent.includes('剧情') && $('rows').querySelector('.star')?.getAttribute('aria-pressed')==='true'");
        await Js("$('rows').querySelector('.edit').click()");
        await Expect("editor for relocation", "$('editor').open");
        await Js("$('relocate').click()");
        await Expect("relocation preview", "$('decision').open && $('decisionBody').textContent.includes('gameCHS.exe') && $('decisionBody').textContent.includes('Star.exe')");
        await Shot("relocation");
        await Js("$('accept').click()");
        await Expect("relinked", "$('rows').textContent.includes('Star.exe') && $('stats').textContent.includes('共 1')");
        await Js("hit('rows','存档')");
        await Expect("relinked save history without old source", "$('patchRows').children.length===2 && $('saveForget').hidden && $('saveNow').disabled && !$('patches').hidden");
        await Js("$('patchBack').click()");
        await Expect("return to manual add", "!$('library').hidden && !$('manual').hidden");
        chosenExe=Path.Combine(games,"game.exe");
        await Js("$('manual').click()");
        await Expect("manual add preview only", "$('decision').open && $('decisionBody').textContent.includes('game.exe') && $('stats').textContent.includes('共 1')");
        await Js("$('accept').click()");
        await Expect("manual add committed", "$('stats').textContent.includes('共 2') && $('rows').querySelectorAll('.launch').length===2");
        await Open("translation");
        await Js("$('open').click()");
        await Expect("extract", "$('rows').querySelectorAll('input').length===2");
        await Js("$('terms').click()");
        await Expect("glossary open", "!$('glossary').hidden");
        await Js("side(3);side(3)");
        await Expect("glossary and workspace back", "$('workspace').hidden && !$('intro').hidden");
        await Js("side(4);side(4)");
        await Expect("workspace and glossary forward", "!$('workspace').hidden && !$('glossary').hidden && $('rows').children.length===2");
        await Js("$('termsText').value='桜=樱花';$('termsText').dispatchEvent(new Event('input'));side(3)");
        await Expect("unsaved terms stay in place", "!$('glossary').hidden && $('termsText').value==='桜=樱花' && $('notice').textContent.includes('未保存')");
        await Js("$('store').click()");
        await Expect("terms", "$('notice').textContent.includes('已保存 1 条术语')");
        await Js("const x=$('rows').querySelector('input');x.value='樱花开了。';x.dispatchEvent(new Event('input'));side(3,x)");
        await Expect("unsaved translation protected", "!$('workspace').hidden && $('rows').querySelector('input').value==='樱花开了。' && $('notice').textContent.includes('未保存')");
        await Js("$('save').click();side(3)");
        await Expect("side press during save ignored", "!$('workspace').hidden");
        await Expect("save", "$('summary').textContent.includes('第 2 版') && $('summary').textContent.includes('已译 1/2')");
        await host.ExecuteScriptAsync("setTheme('night');applyLookSettings(38,38,70,50)");
        await Task.Delay(550);
        await Shot("translation-buttons");
        await Js("$('review').click()");
        await Expect("quality", "$('results').textContent.includes('第 4 行') && $('results').textContent.includes('未译')");
        await Shot("translation");
        await Js("$('export').click()");
        await Expect("export", "$('notice').textContent.includes('已导出 2 行')");
        var export = Directory.GetFiles(Path.Combine(ctx.DataRoot, "translation"), "draft-*.json").Single();
        Check("export content", JsonNode.Parse(File.ReadAllText(export))["lines"][0]["translation"].GetValue<string>() == "樱花开了。" && File.ReadAllText(script) == original);
        await host.ExecuteScriptAsync("go('tasks')");
        await Until("close", () => Task.FromResult(session == null && grid.Children.Count==1));
        foreach (var (theme,background,tint,blur) in new[]{ ("day","rgb(246, 248, 252)",0,0), ("yin","rgb(33, 27, 59)",75,35), ("night","rgb(25, 29, 39)",100,100) })
        {
            await host.ExecuteScriptAsync($"setTheme('{theme}');applyLookSettings(38,{tint},{blur});go('mod-gamecenter')");
            await HostCheck("theme " + theme, $"root.dataset.theme==='{theme}' && getComputedStyle(win).backgroundColor==='{background}' && root.style.getPropertyValue('--card-tint')==='{100-tint}%' && !!document.querySelector('.page.active').shadowRoot?.querySelector('#rows') && getComputedStyle(document.querySelector('.page.active').shadowRoot.querySelector('#rows')).backdropFilter.includes('blur({blur/5}px)')");
            await host.ExecuteScriptAsync("go('tasks')");
            await Until("close " + theme, () => Task.FromResult(session == null && grid.Children.Count==1));
        }
        foreach (var id in Ids)
        {
            Ok("disable " + id, await Task.Run(() => ModuleInstaller.SetEnabled(id, false, ctx)));
            Ok("uninstall " + id, await Task.Run(() => ModuleInstaller.Uninstall(id, false, ctx)));
            Check(id + " stopped", !ModuleSupervisor.IsRunning(id) && !Directory.Exists(Path.Combine(ctx.ModulesDir, id)));
        }
        Check("retained patches", Directory.GetFiles(Path.Combine(ctx.DataRoot, "gamecenter", "patches"), "manifest.json", SearchOption.AllDirectories).Length == 2);
        Check("retained data", File.Exists(export) && File.Exists(Path.Combine(ctx.DataRoot, "gamecenter", "games.json")));
        Console.WriteLine($"SUMMARY ok={passed} fail=0 total={passed}");
    }
}
