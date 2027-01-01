using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using HeyueGal.Toolbox.Services;

class Program
{
    static readonly JsonSerializerOptions Opt = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    static string Root, ModDir, DataRoot, RegDir, StatePath;
    static string PrivPem, PubPem;
    static int Pass = 0, Fail = 0;

    static void Check(string name, bool ok, string detail = "")
    {
        if (ok) { Pass++; Console.WriteLine("PASS " + name); }
        else { Fail++; Console.WriteLine("FAIL " + name + " " + detail); }
    }

    static string Sha256(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

    static (string zip, long size, string sha) MakePkg(string id, string version, string minHost, string payload, string extraEntry = null, string[] extraManifestFiles = null)
    {
        var files = new Dictionary<string, byte[]>
        {
            ["run.cmd"] = Encoding.UTF8.GetBytes(payload),
            ["web/index.html"] = Encoding.UTF8.GetBytes("<html><body>" + id + " " + version + "</body></html>")
        };
        var manifest = new Dictionary<string, object>
        {
            ["id"] = id, ["name"] = id + " 测试模块", ["version"] = version, ["apiVersion"] = 1,
            ["minHostVersion"] = minHost, ["maxHostVersion"] = "3.0", ["publisher"] = "official",
            ["runtime"] = "process", ["entry"] = "run.cmd", ["webEntry"] = "web/index.html", ["icon"] = "gamepad",
            ["files"] = files.Select(kv => new Dictionary<string, object> { ["path"] = kv.Key, ["size"] = kv.Value.Length, ["sha256"] = Sha256(kv.Value) }).ToList()
        };
        if (id == "live")
        {
            files.Remove("run.cmd");
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "fixture")))
                if (!file.EndsWith(".pdb")) files[Path.GetFileName(file)]=File.ReadAllBytes(file);
            manifest["entry"]="HelloModule.exe";
            manifest["permissions"] = new[] { "app.info" };
            manifest["files"]=files.Select(kv=>new {path=kv.Key,size=kv.Value.Length,sha256=Sha256(kv.Value)}).ToArray();
        }
        if (extraManifestFiles != null)
        {
            var arr = (List<Dictionary<string, object>>)manifest["files"];
            foreach (var p in extraManifestFiles) arr.Add(new Dictionary<string, object> { ["path"] = p, ["size"] = 1, ["sha256"] = Sha256(new byte[] { 1 }) });
        }
        var mj = JsonSerializer.Serialize(manifest, Opt);
        var zipPath = Path.Combine(Root, "pkg-" + id + "-" + version + "-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".zip");
        using (var fs = File.Create(zipPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            void Add(string name, byte[] data)
            {
                var e = zip.CreateEntry(name, CompressionLevel.Optimal);
                using var s = e.Open();
                s.Write(data, 0, data.Length);
            }
            Add("manifest.json", Encoding.UTF8.GetBytes(mj));
            foreach (var kv in files) Add(kv.Key, kv.Value);
            if (extraEntry != null) Add(extraEntry, new byte[] { 1, 2, 3 });
        }
        var bytes = File.ReadAllBytes(zipPath);
        return (zipPath, bytes.LongLength, Sha256(bytes));
    }

    static string WriteRegistry(string regJson, string keyId = "t1", string privPem = null)
    {
        File.WriteAllText(Path.Combine(RegDir, "modules.json"), regJson, new UTF8Encoding(false));
        var sig = privPem == null ? ModuleSignature.Sign(regJson, PrivPem, keyId) : ModuleSignature.Sign(regJson, privPem, keyId);
        File.WriteAllText(Path.Combine(RegDir, "modules.json.sig"), sig, new UTF8Encoding(false));
        return regJson;
    }

    static string Registry(params (string id, string version, long size, string sha, string url, string minHost, string desc)[] mods)
    {
        var dict = new Dictionary<string, object>();
        foreach (var m in mods)
        {
            dict[m.id] = new Dictionary<string, object>
            {
                ["name"] = m.id + " 测试模块", ["description"] = m.desc, ["version"] = m.version, ["apiVersion"] = 1,
                ["minHostVersion"] = m.minHost, ["maxHostVersion"] = "3.0", ["publisher"] = "official", ["channel"] = "stable",
                ["runtime"] = "process", ["entry"] = "run.cmd", ["webEntry"] = "web/index.html", ["icon"] = "gamepad",
                ["size"] = m.size, ["sha256"] = m.sha, ["url"] = m.url
            };
        }
        return JsonSerializer.Serialize(new Dictionary<string, object> { ["schema"] = 1, ["updated"] = "2026-12-30", ["modules"] = dict }, Opt);
    }

    static ModuleInstallContext Ctx(bool registryEnabled = true) => new()
    {
        RegistryEnabled = registryEnabled,
        HostVersion = "2.0",
        RegistryUrls = new List<string> { new Uri(Path.Combine(RegDir, "modules.json")).AbsoluteUri },
        SigUrls = new List<string> { new Uri(Path.Combine(RegDir, "modules.json.sig")).AbsoluteUri },
        ModulesDir = ModDir,
        DataRoot = DataRoot,
        Emit = (id, d) => { }
    };

    static async Task StateChecks(string mdir)
    {
        if (Fail != 0) return;
        Pass = 0;
        var main = StatePath;
        var bak = main + ".bak";
        var seed = File.ReadAllText(main);
        var state = ModuleHost.LoadState();
        void Seed() { File.WriteAllText(main, seed); File.WriteAllText(bak, seed); }
        bool Rejected(Action act) { try { act(); return false; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return true; } }
        bool IsFailure(Func<Dictionary<string,object>> f) { bool failed = false; return Rejected(() => failed = !(bool)f()["ok"]) || failed; }
        bool Restored() => ModuleHost.LoadState().Modules.SingleOrDefault()?.State == "enabled" && File.ReadAllText(main) == seed && File.ReadAllText(bak) == seed;
        Check("latest_backup", File.Exists(bak) && File.ReadAllText(bak) == seed);
        foreach (var bad in new[]{"{", "{}", "null", "{\"schema\":1,\"modules\":null}", "{\"schema\":1,\"modules\":[null]}", "{\"schema\":1,\"modules\":[{}]}","{\"schema\":1,\"modules\":[{\"id\":\"x\",\"state\":\"enabled\"},{\"id\":\"x\",\"state\":\"enabled\"}]}"})
        {
            Seed(); File.WriteAllText(main,bad);
            bool ok; try { ok=Restored(); } catch { ok=false; }
            Check("recover_"+bad.Length,ok);
        }
        Seed(); File.Move(main,main+".moved"); Check("recover_missing", Restored());
        File.WriteAllText(main,"{"); File.WriteAllText(bak,"[");
        Check("broken_pair_blocks_load",Rejected(()=>ModuleHost.LoadState()));
        var result=ModuleHost.List();
        Check("broken_pair_list_warning",result.Modules.Count==0 && JsonSerializer.Serialize(result,Opt).Contains("\"warning\": \""));
        Check("broken_pair_not_overwritten",Rejected(()=>ModuleHost.SaveState(state)) && File.ReadAllText(main)=="{" && File.ReadAllText(bak)=="[");
        Seed(); var newer=seed.Replace("\"schema\": 1","\"schema\": 2"); File.WriteAllText(main,newer);
        Check("newer_schema_untouched",Rejected(()=>ModuleHost.LoadState()) && File.ReadAllText(main)==newer);
        Seed(); using (var hold=File.Open(main,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
        {
            var changed=ModuleHost.LoadState(); changed.Modules[0].State="disabled";
            Check("locked_save_fails", Rejected(()=>ModuleHost.SaveState(changed)) && File.ReadAllText(main)==seed && File.ReadAllText(bak)==seed);
            Check("no_temp",!Directory.EnumerateFiles(Root,"*.tmp").Any());
        }
        Seed(); using(var hold=File.Open(main,FileMode.Open,FileAccess.Read,FileShare.None))
            Check("busy_not_empty",Rejected(()=>ModuleHost.LoadState()));
        Seed(); var ctx=Ctx(); var events = new List<string>(); ctx.Emit=(id,d)=>events.Add((string)((Dictionary<string,object>)d)["state"]);
        using(var hold=File.Open(main,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            bool refused; try { refused=!(bool)(await ModuleInstaller.UpdateAsync("testmod",ctx))["ok"]; } catch(IOException) { refused=true; }
            Check("locked_update_rejected", refused && !events.Contains("installed"));
            Check("old_files_intact",File.ReadAllText(Path.Combine(mdir,"run.cmd"))=="echo v1" && File.ReadAllText(main)==seed);
            Directory.CreateDirectory(Path.Combine(DataRoot,"testmod")); var data=Path.Combine(DataRoot,"testmod","keep.txt"); File.WriteAllText(data,"keep");
            Check("locked_uninstall_rejected",IsFailure(()=>ModuleInstaller.Uninstall("testmod",true,ctx)) && !events.Contains("not_installed"));
            Check("uninstall_keeps_files",Directory.Exists(mdir) && File.Exists(data));
        }
        Seed(); Directory.CreateDirectory(mdir); var stopped=0; var started=0;
        ctx.OnEnable=(id,m)=>{started++;return "";};ctx.OnDisable=id=>stopped++;
        File.WriteAllText(main,seed.Replace("\"enabled\"","\"disabled\""));
        using(var hold=File.Open(main,FileMode.Open,FileAccess.Read,FileShare.Read))
            Check("failed_enable_compensated",IsFailure(()=>ModuleInstaller.SetEnabled("testmod",true,ctx)) && started==stopped);
        Seed(); started=stopped=0;
        using(var hold=File.Open(main,FileMode.Open,FileAccess.Read,FileShare.Read))
            Check("failed_disable_not_stopped",IsFailure(()=>ModuleInstaller.SetEnabled("testmod",false,ctx)) && stopped==0);
        Seed(); File.WriteAllText(bak,"["); Check("primary_preferred",ModuleHost.LoadState().Modules.Single().State=="enabled");
        ModuleHost.SaveState(state); Check("backup_refreshed",File.ReadAllText(bak)==seed);
        ModuleHost.StateFileOverride=Path.Combine(Root,"new.json"); Check("new_profile_empty",ModuleHost.LoadState().Modules.Count==0);
        ModuleHost.SaveState(state); Check("first_save_backup",File.Exists(ModuleHost.StateFileOverride+".bak"));
        Console.WriteLine($"STATE pass={Pass} fail={Fail}");
    }

    static async Task<int> Main(string[] args)
    {
        string[] suites = { "normal", "state", "overlap", "proc", "crash", "heartbeat" };
        if (args.SequenceEqual(new[] { "--help" }))
        {
            Console.WriteLine("从项目根目录运行：dotnet run --project tests/ModuleRegression/ModuleRegression.csproj");
            Console.WriteLine("默认执行全部测试；追加 -- --quick 执行前四组；追加 -- 组名 只执行该组。");
            Console.WriteLine("normal 安装与更新回退 | state 状态保护 | overlap 并发互斥 | proc 进程与恢复");
            Console.WriteLine("crash 崩溃退避 | heartbeat 心跳超时");
            Console.WriteLine("文件保存在测试输出目录 runs/<随机编号>-<组名>，不使用正式用户数据或线上仓库。测试进程不随主程序发布。");
            return 0;
        }
        if (args.Length == 0 || args.SequenceEqual(new[] { "--quick" }))
        {
            var selected = args.Length == 0 ? suites : suites.Take(4);
            var failed = 0;
            foreach (var suite in selected)
            {
                var psi = new System.Diagnostics.ProcessStartInfo("dotnet") { UseShellExecute = false };
                psi.ArgumentList.Add(typeof(Program).Assembly.Location);
                psi.ArgumentList.Add(suite);
                using var child = System.Diagnostics.Process.Start(psi);
                await child.WaitForExitAsync();
                if (child.ExitCode != 0) failed++;
            }
            Console.WriteLine($"SUITES failed={failed}");
            return failed == 0 ? 0 : 1;
        }
        if (args.Length != 1 || !suites.Contains(args[0])) return 2;
        Root = Path.Combine(AppContext.BaseDirectory, "runs", Guid.NewGuid().ToString("N") + "-" + args[0]);
        args[0] = Root;
        if (Directory.Exists(Root)) throw new IOException("Fresh test directory required");
        ModDir = Path.Combine(Root, "modules");
        DataRoot = Path.Combine(Root, "module-data");
        RegDir = Path.Combine(Root, "reg");
        Directory.CreateDirectory(ModDir);
        Directory.CreateDirectory(RegDir);
        Directory.CreateDirectory(DataRoot);
        StatePath = Path.Combine(Root, "modules-state.json");
        ModuleHost.StateFileOverride = StatePath;

        using (var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        {
            PrivPem = ec.ExportPkcs8PrivateKeyPem();
            PubPem = ec.ExportSubjectPublicKeyInfoPem();
        }
        if (args[0].EndsWith("-normal"))
        {
            const string sample = "{\"schema\":1,\"modules\":{},\"check\":\"4286ae7188cf496793be394f7015dae6\"}";
            const string proof = "{\"alg\":\"ES256\",\"keyId\":\"hy-modules-2026-01\",\"value\":\"LmEbHoHIOAVYKHnV3FzjM7ge6YzSf3xjAwheuSIv05m9qfu7p4Jp4+y++AaJpc28GnIKrgfaZDpCJn1cE4Apig==\"}";
            Check("release_valid", ModuleInstaller.VerifyAndParseRegistry(sample, proof, out _)?.Modules.Count == 0);
            Check("release_changed", ModuleSignature.Verify(sample + " ", proof, out var err) == null && err == "signature_invalid");
            ModuleSignature.RegisterTestKey("t1", PubPem);
            Check("test_key_default_denied", ModuleSignature.Verify(sample, ModuleSignature.Sign(sample, PrivPem, "t1"), out err) == null && err == "untrusted_key");
            Check("release_wrong_signer", ModuleSignature.Verify(sample, ModuleSignature.Sign(sample, PrivPem, ModuleSignature.ReleaseKeyId), out err) == null && err == "signature_invalid");
            var unavailable = await ModuleInstaller.CheckUpdateAsync(Ctx(false));
            Check("catalog_disabled_with_key", !new ModuleInstallContext().RegistryEnabled && unavailable.TryGetValue("error", out var code) && (string)code == "registry_unconfigured");
        }
        ModuleSignature.RegisterTestKey("t1", PubPem);
        ModuleSignature.AllowTestKeys = true;

        if (args[0].EndsWith("-proc") || args[0].EndsWith("-crash") || args[0].EndsWith("-heartbeat"))
        {
            return await ProcessChecks();
        }
        async Task<int> ProcessChecks()
        {
            var ctx=Ctx(); const string id="live";
            var exe=Path.Combine(ModDir,id,"HelloModule.exe");
            var userData=Path.Combine(DataRoot,id,"prefs.txt");
            void Publish(string version){var pkg=MakePkg(id,version,"2.0","live");using var zip=ZipFile.OpenRead(pkg.zip);using var mf=zip.GetEntry("manifest.json").Open();var hash=Convert.ToHexString(SHA256.HashData(mf));WriteRegistry(Registry((id,version,pkg.size,pkg.sha,new Uri(pkg.zip).AbsoluteUri,"2.0","live")).Replace("\"sha256\":", "\"manifestSha256\":\""+hash+"\",\"sha256\":"));}
            bool Echo()=>ModuleSupervisor.Call(id,"echo",new(){{"value","tested"}},1500)=="\"tested\"";
            bool Gone(int pid){try{using var p=System.Diagnostics.Process.GetProcessById(pid);return p.HasExited;}catch(ArgumentException){return true;}}
            ctx.OnEnable=(key,m)=>ModuleSupervisor.Enable(key,m,ModDir,DataRoot,"2.0",(k,d)=>Console.WriteLine("EVENT "+JsonSerializer.Serialize(d)));
            ctx.OnDisable=ModuleSupervisor.Disable;
            var start=ctx.OnEnable;
            try
            {
                Publish("1.0.0");var ins=await ModuleInstaller.InstallAsync(id,ctx);Check("live_install",(bool)ins["ok"],JsonSerializer.Serialize(ins));
                var en=ModuleInstaller.SetEnabled(id,true,ctx);Check("live_start",(bool)en["ok"] && Echo(),JsonSerializer.Serialize(en));
                File.WriteAllText(userData,"keep");
                var original=ModuleHost.LoadState();
                if (Root.EndsWith("-crash") || Root.EndsWith("-heartbeat"))
                {
                    if (Fail != 0) return 1;
            Pass = 0;
                    var events2=new System.Collections.Concurrent.ConcurrentQueue<string>();
                    var signal=new SemaphoreSlim(0);
                    ModuleSupervisor.Disable(id);
                    ctx.OnEnable=(key,m)=>ModuleSupervisor.Enable(key,m,ModDir,DataRoot,"2.0",(k,d)=>{var runtime=(string)((Dictionary<string,object>)d)["runtimeState"];events2.Enqueue(runtime);signal.Release();});
                    ModuleInstaller.RestoreEnabled(ctx);
                    async Task<bool> Next(string expected,int seconds){return await signal.WaitAsync(TimeSpan.FromSeconds(seconds)) && events2.TryDequeue(out var value) && value==expected;}
                    var flag=Path.Combine(DataRoot,id,"unhealthy");
                    if(Root.EndsWith("-heartbeat"))
                    {
                        var mute=Path.Combine(DataRoot,id,"no-reply");File.WriteAllText(mute,"mute");
                        var watch=System.Diagnostics.Stopwatch.StartNew();
                        Check("three_timeouts",await Next("crashed",45) && watch.Elapsed.TotalSeconds>=30 && !ModuleSupervisor.IsRunning(id));
                        Console.WriteLine("RESULT heartbeat_ms="+watch.ElapsedMilliseconds);
                        File.Move(mute,mute+".done");
                        Check("heartbeat_recovers",await Next("running",6) && Echo());
                        File.WriteAllText(flag,"bad");ModuleSupervisor.KillForTest(id);
                        Check("bad_restart_exited",await Next("crashed",3));
                        Check("bad_restart_rejected",await Next("crashed",10) && !ModuleSupervisor.IsRunning(id));
                        ModuleSupervisor.Disable(id); File.Move(flag,flag+".done");
                    }
                    else
                    {
                        foreach(var seconds in new[]{1,5,30})
                        {
                            int pid=ModuleSupervisor.Pid(id);ModuleSupervisor.KillForTest(id);
                            Check("exit_"+seconds,await Next("crashed",4) && !ModuleSupervisor.IsRunning(id));
                            var watch=System.Diagnostics.Stopwatch.StartNew();
                            Check("backoff_"+seconds,await Next("running",seconds+6) && watch.Elapsed.TotalSeconds>=seconds-0.2 && Gone(pid) && Echo());
                            Console.WriteLine("RESULT restart_ms="+watch.ElapsedMilliseconds);
                        }
                        ModuleSupervisor.KillForTest(id);
                        Check("fourth_stops",await Next("crashed",3) && await Next("error",3) && !ModuleSupervisor.IsRunning(id) && ModuleHost.List().Modules.Single().State=="installed");
                        File.WriteAllText(flag,"bad");var unhealthy=ModuleInstaller.SetEnabled(id,true,ctx);
                        Check("bad_health",!(bool)unhealthy["ok"] && (string)unhealthy["error"]=="module_health_failed" && !ModuleSupervisor.IsRunning(id));
                        File.Move(flag,flag+".done");Check("manual_recovery",(bool)ModuleInstaller.SetEnabled(id,true,ctx)["ok"] && Echo());
                        ModuleSupervisor.KillForTest(id);Check("crash_before_disable",await Next("crashed",3));
                        ModuleInstaller.SetEnabled(id,false,ctx);Check("backoff_cancelled",!await signal.WaitAsync(2000) && !ModuleSupervisor.IsRunning(id));
                    }
                    Console.WriteLine($"EXTRA {Path.GetFileName(Root)} pass={Pass} fail={Fail}");return Fail==0?0:1;
                }
                ModuleSupervisor.Disable(id);
                Check("restart_persisted",!ModuleSupervisor.IsRunning(id) && ModuleHost.List().Modules.Single().State=="enabled");
                var target = Path.Combine(ModDir, id);
                var stage = Path.Combine(ModDir, ".staging");
                var oldSlot = Path.Combine(stage, id + "-old-012345abcdef");
                Directory.Move(target, oldSlot);
                using (var hold = ModuleHost.TryBeginOperation(id))
                {
                    ModuleInstaller.RestoreEnabled(ctx);
                    Check("interruption_busy_skipped", Directory.Exists(oldSlot) && !Directory.Exists(target) && !ModuleSupervisor.IsRunning(id));
                }
                ModuleInstaller.RestoreEnabled(ctx);
                Check("interruption_old_restored", Echo() && File.Exists(exe) && !Directory.Exists(oldSlot));
                if (Fail != 0) return 1;
                ModuleSupervisor.Disable(id);
                Directory.Move(target, oldSlot);
                var next = MakePkg(id, "1.1.0", "2.0", "live");
                ZipFile.ExtractToDirectory(next.zip, target);
                ModuleInstaller.RestoreEnabled(ctx);
                Check("interruption_swap_rollback", Echo() && File.ReadAllText(Path.Combine(target, "manifest.json")).Contains("1.0.0") && File.ReadAllText(userData) == "keep");
                Check("interruption_preserve_uncommitted", Directory.EnumerateDirectories(stage).Any(d => File.Exists(Path.Combine(d, "manifest.json")) && File.ReadAllText(Path.Combine(d, "manifest.json")).Contains("1.1.0")));
                if (Fail != 0) return 1;
                ModuleSupervisor.Disable(id);
                var disabled = ModuleHost.LoadState();
                disabled.Modules[0].State = "disabled";
                ModuleHost.SaveState(disabled);
                var rmSlot = Path.Combine(stage, id + "-rm-" + Guid.NewGuid().ToString("N"));
                Directory.Move(target, rmSlot);
                ModuleInstaller.RestoreEnabled(ctx);
                Check("interruption_uninstall_disabled", File.Exists(exe) && !ModuleSupervisor.IsRunning(id) && ModuleHost.List().Modules.Single().State == "disabled");
                if (Fail != 0) return 1;
                Directory.Move(target, oldSlot);
                var stagedWeb = Path.Combine(oldSlot, "web", "index.html");
                var intact = File.ReadAllBytes(stagedWeb);
                File.AppendAllText(stagedWeb, "changed");
                ModuleInstaller.RestoreEnabled(ctx);
                Check("interruption_corrupt_refused", Directory.Exists(oldSlot) && !Directory.Exists(target) && !ModuleSupervisor.IsRunning(id));
                File.WriteAllBytes(stagedWeb, intact);
                Directory.Move(oldSlot, target);
                ModuleHost.SaveState(original);
                ModuleInstaller.RestoreEnabled(ctx);
                Check("restart_ready",Echo());
                var web = ModuleSupervisor.Page(id);
                Check("page_available", web != null && web.Current && web.Entry == "web/index.html");
                var assets = web.ReadAssets(default);
                Check("page_assets_only", assets.Count == 1 && assets[web.Url].Type == "text/html" && Encoding.UTF8.GetString(assets[web.Url].Bytes).Contains("live 1.0.0"));
                var message = JsonSerializer.Serialize(new { source = "hy-module", id, requestId = 1, action = "app.info" });
                Check("page_info", web.Reply(web.Url, message, "2.0").Contains("\"version\":\"2.0\""));
                Check("page_no_host_actions", web.Reply(web.Url, message.Replace("app.info", "task.start"), "2.0").Contains("permission_denied"));
                Check("page_wrong_control", web.Reply("https://app.local/index.html", message, "2.0") == null);
                Check("page_wrong_id", web.Reply(web.Url, message.Replace("live", "other"), "2.0") == null);
                Check("page_wrong_tag", web.Reply(web.Url, message.Replace("hy-module", "unknown"), "2.0") == null);
                Check("page_malformed", web.Reply(web.Url, "{", "2.0") == null && web.Reply(web.Url, new string('x', 4097), "2.0") == null);
                var noGrant = ModuleManifestParser.Parse(File.ReadAllText(Path.Combine(ModDir, id, "manifest.json")), out _);
                noGrant.Permissions.Clear();
                var restricted = ModulePageSource.Create(noGrant, Path.Combine(ModDir, id));
                Check("page_permission_required", restricted.Reply(restricted.Url, message, "2.0").Contains("permission_denied"));
                noGrant.WebEntry = "";
                Check("page_no_entry", ModulePageSource.Create(noGrant, Path.Combine(ModDir, id)) == null);
                var restoredPid=ModuleSupervisor.Pid(id);ModuleInstaller.RestoreEnabled(ctx);
                Check("restore_idempotent",restoredPid==ModuleSupervisor.Pid(id));
                ModuleSupervisor.Disable(id);
                Check("page_disposed_on_stop", !web.Current && ModuleSupervisor.Page(id) == null);
                var oldState=ModuleHost.LoadState();oldState.Modules[0].Registry=null;oldState.Modules[0].Signature=null;ModuleHost.SaveState(oldState);
                ModuleInstaller.RestoreEnabled(ctx);Check("legacy_no_auto",!ModuleSupervisor.IsRunning(id) && ModuleHost.List().Modules.Single().Error=="module_reverify");
                var manual = ModuleInstaller.SetEnabled(id, true, ctx);
                Check("legacy_no_manual", (string)manual.GetValueOrDefault("error") == "module_reverify" && !ModuleSupervisor.IsRunning(id));
                var edited=ModuleHost.LoadState();edited.Modules[0].State="enabled";edited.Modules[0].Signature="{}";edited.Modules[0].Registry=original.Modules[0].Registry;ModuleHost.SaveState(edited);
                ModuleInstaller.RestoreEnabled(ctx);Check("bad_proof_no_auto",!ModuleSupervisor.IsRunning(id) && ModuleHost.List().Modules.Single().State=="installed");
                var page=Path.Combine(ModDir,id,"web/index.html");var oldPage=File.ReadAllText(page);File.AppendAllText(page,"modified");ModuleHost.SaveState(original);ModuleInstaller.RestoreEnabled(ctx);
                bool changedRejected = false;
                try { web.ReadAssets(default); } catch (InvalidDataException) { changedRejected = true; }
                Check("page_tamper_rejected", changedRejected);
                Check("changed_file_no_auto",!ModuleSupervisor.IsRunning(id) && ModuleHost.List().Modules.Single().Error=="integrity_failed");File.WriteAllText(page,oldPage);
                ModuleHost.SaveState(original);ModuleInstaller.RestoreEnabled(ctx);Check("restore_after_fix",Echo());
                int first=ModuleSupervisor.Pid(id);Publish("1.1.0");
                ctx.OnDisable=key=>throw new IOException("blocked");
                Check("stop_fail_update",!(bool)(await ModuleInstaller.UpdateAsync(id,ctx))["ok"] && ModuleSupervisor.Pid(id)==first && Echo());
                Check("stop_fail_uninstall",!(bool)ModuleInstaller.Uninstall(id,true,ctx)["ok"] && File.Exists(userData) && File.Exists(exe));
                Check("stop_fail_disable",!(bool)ModuleInstaller.SetEnabled(id,false,ctx)["ok"] && ModuleHost.List().Modules.Single().State=="enabled");
                ctx.OnDisable=ModuleSupervisor.Disable;
                ctx.OnEnable=(k,m)=>m.Version=="1.1.0"?"module_start_failed":start(k,m);
                var bad=await ModuleInstaller.UpdateAsync(id,ctx);
                Check("bad_new_back_to_old",!(bool)bad["ok"] && Gone(first) && Echo() && ModuleHost.List().Modules.Single().Version=="1.0.0" && File.ReadAllText(Path.Combine(ModDir,id,"manifest.json")).Contains("1.0.0"));
                ctx.OnEnable=start;int old=ModuleSupervisor.Pid(id);
                using(var hold=File.Open(StatePath,FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    var err=await ModuleInstaller.UpdateAsync(id,ctx);
                    Check("live_update_lock_recovery",!(bool)err["ok"] && Gone(old) && Echo() && ModuleHost.List().Modules.Single().Version=="1.0.0");
                    Check("live_uninstall_lock_recovery",!(bool)ModuleInstaller.Uninstall(id,true,ctx)["ok"] && Echo() && File.Exists(userData));
                }
                old=ModuleSupervisor.Pid(id);var up=await ModuleInstaller.UpdateAsync(id,ctx);
                Check("live_update",(bool)up["ok"] && Gone(old) && Echo() && ModuleHost.List().Modules.Single().Version=="1.1.0" && (string)up["state"]=="enabled",JsonSerializer.Serialize(up));
                old=ModuleSupervisor.Pid(id);
                Check("live_uninstall",(bool)ModuleInstaller.Uninstall(id,false,ctx)["ok"] && Gone(old) && !File.Exists(exe) && !ModuleSupervisor.IsRunning(id));
                Check("data_kept",File.ReadAllText(userData)=="keep");
            }
            finally {ModuleSupervisor.ShutdownAll();}
            Console.WriteLine($"PROC pass={Pass} fail={Fail}"); return Fail==0?0:1;
        }
        var pkg1 = MakePkg("testmod", "1.0.0", "2.0", "echo v1");
        var reg1 = Registry(("testmod", "1.0.0", pkg1.size, pkg1.sha, new Uri(pkg1.zip).AbsoluteUri, "2.0", "测试模块一"));

        // --- 验签矩阵 ---
        WriteRegistry(reg1);
        var (t1, _) = await ModuleInstaller.FetchFirstTextAsync(Ctx().RegistryUrls, 5);
        var (s1, _) = await ModuleInstaller.FetchFirstTextAsync(Ctx().SigUrls, 5);
        Check("registry_verify_ok", ModuleInstaller.VerifyAndParseRegistry(t1, s1, out var e0) != null, e0);
        Check("registry_tampered", ModuleInstaller.VerifyAndParseRegistry(t1 + " ", s1, out var e1) == null && e1 == "signature_invalid", e1);
        Check("sig_missing", ModuleInstaller.VerifyAndParseRegistry(t1, "", out var e2) == null && e2 == "signature_missing", e2);
        var sigUnknown = ModuleSignature.Sign(t1, PrivPem, "unknown-key");
        Check("sig_untrusted_key", ModuleInstaller.VerifyAndParseRegistry(t1, sigUnknown, out var e3) == null && e3 == "untrusted_key", e3);
        WriteRegistry("{\"schema\":1,\"modules\":{}}");
        var rs2 = await ModuleInstaller.CheckUpdateAsync(Ctx());
        Check("checkUpdate_empty_catalog", rs2.ContainsKey("updated") && !rs2.ContainsKey("error"), rs2.ContainsKey("error") ? rs2["error"].ToString() : "");
        WriteRegistry(reg1);

        // --- 安装主流程 ---
        var catalog = await ModuleInstaller.CheckUpdateAsync(Ctx());
        var only = (Dictionary<string, object>)((List<object>)catalog["modules"]).Single();
        Check("catalog_first_install", (string)only["state"] == "not_installed" && (string)only["latestVersion"] == "1.0.0" && !File.Exists(StatePath));
        File.AppendAllText(Path.Combine(RegDir, "modules.json"), " ");
        var invalidCatalog = await ModuleInstaller.CheckUpdateAsync(Ctx());
        Check("catalog_reject_tampered", (string)invalidCatalog["error"] == "signature_invalid" && ((List<object>)invalidCatalog["modules"]).Count == 0);
        WriteRegistry(reg1);
        var duplicateEntry = new { id = "testmod", version = "1.0.0", sha256 = pkg1.sha, url = new Uri(pkg1.zip).AbsoluteUri };
        WriteRegistry(JsonSerializer.Serialize(new { schema = 1, modules = new[] { duplicateEntry, duplicateEntry } }));
        Check("catalog_duplicate_rejected", (string)(await ModuleInstaller.CheckUpdateAsync(Ctx()))["error"] == "bad_request");
        WriteRegistry(reg1.Replace("testmod", "../other"));
        Check("catalog_invalid_id_rejected", (string)(await ModuleInstaller.CheckUpdateAsync(Ctx()))["error"] == "bad_request");
        WriteRegistry(reg1);
        if (args[0].EndsWith("-normal"))
        {
            var closed = await ModuleInstaller.InstallAsync("testmod", Ctx(false));
            Check("closed_install_no_write", (string)closed.GetValueOrDefault("error") == "registry_unconfigured" && !File.Exists(StatePath) && !Directory.Exists(Path.Combine(ModDir, "testmod")));
            if (Fail != 0) return 1;
        }
        var r1 = await ModuleInstaller.InstallAsync("testmod", Ctx());
        Check("install_ok", (bool)r1["ok"] && (string)r1["state"] == "installed", JsonSerializer.Serialize(r1));
        var mdir = Path.Combine(ModDir, "testmod");
        Check("install_files_exist", File.Exists(Path.Combine(mdir, "manifest.json")) && File.Exists(Path.Combine(mdir, "run.cmd")) && File.Exists(Path.Combine(mdir, "web", "index.html")));
        Check("install_state_file", File.ReadAllText(StatePath).Contains("\"state\": \"installed\""));
        var list = ModuleHost.List();
        Check("list_after_install", list.Modules.Count == 1 && list.Modules[0].Id == "testmod" && list.Modules[0].State == "installed" && list.Modules[0].Name == "testmod 测试模块", JsonSerializer.Serialize(list));
        var rdup = await ModuleInstaller.InstallAsync("testmod", Ctx());
        Check("install_duplicate_rejected", !(bool)rdup["ok"] && (string)rdup["error"] == "already_installed", JsonSerializer.Serialize(rdup));
        var r404 = await ModuleInstaller.InstallAsync("nosuch", Ctx());
        Check("install_unknown_module", !(bool)r404["ok"] && (string)r404["error"] == "module_not_found", JsonSerializer.Serialize(r404));
        var rbad = await ModuleInstaller.InstallAsync("../evil", Ctx());
        Check("install_bad_id", !(bool)rbad["ok"] && (string)rbad["error"] == "bad_request", JsonSerializer.Serialize(rbad));

        // --- 启用/停用 ---
        var en1 = ModuleInstaller.SetEnabled("testmod", true, Ctx());
        Check("enable_ok", (bool)en1["ok"] && (string)en1["state"] == "enabled", JsonSerializer.Serialize(en1));
        var dis1 = ModuleInstaller.SetEnabled("testmod", false, Ctx());
        Check("disable_ok", (bool)dis1["ok"] && (string)dis1["state"] == "disabled", JsonSerializer.Serialize(dis1));
        var en2 = ModuleInstaller.SetEnabled("testmod", true, Ctx());
        Check("enable_again_ok", (bool)en2["ok"] && (string)en2["state"] == "enabled", JsonSerializer.Serialize(en2));
        var ens = ModuleInstaller.SetEnabled("nosuch", true, Ctx());
        Check("enable_missing_module", !(bool)ens["ok"] && (string)ens["error"] == "module_not_installed", JsonSerializer.Serialize(ens));

        // --- 更新检查与更新 ---
        var pkg2 = MakePkg("testmod", "1.1.0", "2.0", "echo v2");
        WriteRegistry(Registry(("testmod", "1.1.0", pkg2.size, pkg2.sha, new Uri(pkg2.zip).AbsoluteUri, "2.0", "测试模块二")));
        var chk = await ModuleInstaller.CheckUpdateAsync(Ctx());
        var mods = (List<object>)chk["modules"];
        var first = JsonSerializer.Serialize(mods[0]);
        Check("checkUpdate_detects_newer", (bool)chk["updated"] && first.Contains("\"updateAvailable\":true") && first.Contains("1.1.0"), first);
        var good = File.ReadAllText(Path.Combine(RegDir, "modules.json"));
        var initial = File.ReadAllText(StatePath);
        if (args[0].EndsWith("-normal"))
        {
            var blocked = await ModuleInstaller.UpdateAsync("testmod", Ctx(false));
            Check("closed_update_unchanged", (string)blocked.GetValueOrDefault("error") == "registry_unconfigured" && File.ReadAllText(StatePath) == initial);
        }
        File.AppendAllText(Path.Combine(RegDir, "modules.json"), " ");
        var dupBad = await ModuleInstaller.InstallAsync("testmod", Ctx());
        Check("duplicate_invalid_registry_keeps_enabled", (string)dupBad["error"] == "already_installed" && File.ReadAllText(StatePath) == initial);
        File.WriteAllText(StatePath, initial);
        WriteRegistry(good);
        var oldManifest = File.ReadAllText(Path.Combine(mdir, "manifest.json"));
        var high = MakePkg("testmod", "1.2.0", "9.0", "incompatible");
        var highReg = Registry(("testmod", "1.2.0", high.size, high.sha, new Uri(high.zip).AbsoluteUri, "2.0", "incompatible"));
        foreach (var mode in new[] { "enabled", "disabled", "installed" })
        {
            foreach (var reason in new[] { "download", "hash", "size", "registry_compat", "manifest_compat", "signature", "manifest_version" })
            {
                var snapshot = initial.Replace("\"enabled\"", "\"" + mode + "\"");
                File.WriteAllText(StatePath, snapshot);
                var reg = reason switch
                {
                    "download" => good.Replace(new Uri(pkg2.zip).AbsoluteUri, new Uri(Path.Combine(RegDir, "missing.zip")).AbsoluteUri),
                    "hash" => good.Replace(pkg2.sha, new string('0', 64)),
                    "size" => Registry(("testmod", "1.1.0", pkg2.size+1, pkg2.sha, new Uri(pkg2.zip).AbsoluteUri, "2.0", "wrong size")),
                    "registry_compat" => Registry(("testmod", "1.1.0", pkg2.size, pkg2.sha, new Uri(pkg2.zip).AbsoluteUri, "9.0", "incompatible")),
                    "manifest_compat" => highReg,
                    "manifest_version" => Registry(("testmod", "1.3.0", pkg2.size, pkg2.sha, new Uri(pkg2.zip).AbsoluteUri, "2.0", "wrong version")),
                    _ => good
                };
                WriteRegistry(reg);
                if (reason == "signature") File.AppendAllText(Path.Combine(RegDir, "modules.json"), " ");
                var ctx = Ctx();
                var seen = new List<string>();
                bool intact = true;
                ctx.Emit = (id, d) => {
                    seen.Add((string)((Dictionary<string,object>)d)["state"]);
                    intact &= File.ReadAllText(StatePath) == snapshot;
                };
                var result = await ModuleInstaller.UpdateAsync("testmod", ctx);
                var now = ModuleHost.List().Modules.Single();
                var same = File.ReadAllText(StatePath) == snapshot && File.ReadAllText(Path.Combine(mdir,"run.cmd")) == "echo v1" && File.ReadAllText(Path.Combine(mdir,"manifest.json")) == oldManifest;
                WriteRegistry(good);
                var status = await ModuleInstaller.CheckUpdateAsync(Ctx());
                var expected = reason switch { "download" => "install_failed", "signature" => "signature_invalid", "manifest_compat" or "registry_compat" => "host_too_old", _ => "integrity_failed" };
                Check("rollback_" + mode + "_" + reason, !(bool)result["ok"] && (string)result["error"] == expected && same && intact && (bool)status["updated"] && seen.LastOrDefault() == mode, $"version={now.Version}, state={now.State}, updated={status["updated"]}, response={JsonSerializer.Serialize(result)}");
            }
        }
        File.WriteAllText(StatePath, initial);
        WriteRegistry(good);
        if (args[0].EndsWith("-overlap"))
        {
            if (Fail != 0) return 1;
            Pass = 0;
            using var started=new ManualResetEventSlim(); using var release=new ManualResetEventSlim();
            var ctx=Ctx();ctx.Emit=(id,data)=>{if((string)((Dictionary<string,object>)data)["state"]=="installing"){started.Set();release.Wait(10000);}};
            var task=Task.Run(()=>ModuleInstaller.UpdateAsync("testmod",ctx));
            Check("reach_replace",started.Wait(5000));
            try
            {
                Check("same_uninstall_busy",(string)ModuleInstaller.Uninstall("testmod",false,Ctx()).GetValueOrDefault("error")=="module_busy");
                Check("same_disable_busy",(string)ModuleInstaller.SetEnabled("testmod",false,Ctx()).GetValueOrDefault("error")=="module_busy");
                Check("same_install_busy",(string)(await ModuleInstaller.InstallAsync("testmod",Ctx())).GetValueOrDefault("error")=="module_busy");
                Check("same_update_busy",(string)(await ModuleInstaller.UpdateAsync("testmod",Ctx())).GetValueOrDefault("error")=="module_busy");
                var entries=Enumerable.Range(0,12).Select(i=>{var name="other"+i; var p=MakePkg(name,"1.0.0","2.0","other");return (name,"1.0.0",p.size,p.sha,new Uri(p.zip).AbsoluteUri,"2.0","other");}).ToArray();
                WriteRegistry(Registry(entries));
                var installs=await Task.WhenAll(entries.Select(e=>ModuleInstaller.InstallAsync(e.name,Ctx())));
                Check("other_12_installed",installs.All(r=>(bool)r["ok"]) && ModuleHost.List().Modules.Count==13);
                Check("other_can_uninstall",(bool)ModuleInstaller.Uninstall("other1",false,Ctx())["ok"]);
            }
            finally {release.Set();}
            Check("first_update_ok",(bool)(await task)["ok"]);
            var list2=ModuleHost.List().Modules;
            Check("no_lost_changes",list2.Count==12 && list2.All(m=>m.Id!="other1") && list2.Single(m=>m.Id=="testmod").Version=="1.1.0");
            Check("retry_ready",(bool)ModuleInstaller.SetEnabled("testmod",true,Ctx())["ok"]);
            Check("no_locks",!Directory.EnumerateFiles(Root,"*.lock").Any());
            Console.WriteLine($"OVERLAP pass={Pass} fail={Fail}");return Fail==0?0:1;
        }
        if (args[0].EndsWith("-state"))
        {
            await StateChecks(mdir);
            return Fail == 0 ? 0 : 1;
        }
        var up = await ModuleInstaller.UpdateAsync("testmod", Ctx());
        Check("update_ok", (bool)up["ok"] && (string)up["state"] == "installed", JsonSerializer.Serialize(up));
        Check("update_files_replaced", File.ReadAllText(Path.Combine(mdir, "run.cmd")) == "echo v2" && File.ReadAllText(Path.Combine(mdir, "manifest.json")).Contains("1.1.0"));
        var chk2 = await ModuleInstaller.CheckUpdateAsync(Ctx());
        Check("checkUpdate_no_longer_updated", !(bool)chk2["updated"], JsonSerializer.Serialize(chk2["updated"]));
        var up404 = await ModuleInstaller.UpdateAsync("nosuch", Ctx());
        Check("update_missing_module", !(bool)up404["ok"] && (string)up404["error"] == "module_not_installed", JsonSerializer.Serialize(up404));

        // --- 卸载（含 purgeData） ---
        var en3 = ModuleInstaller.SetEnabled("testmod", true, Ctx());
        Check("enable_after_update", (bool)en3["ok"], JsonSerializer.Serialize(en3));
        Directory.CreateDirectory(Path.Combine(DataRoot, "testmod"));
        File.WriteAllText(Path.Combine(DataRoot, "testmod", "settings.json"), "{}");
        var un = ModuleInstaller.Uninstall("testmod", true, Ctx());
        Check("uninstall_ok", (bool)un["ok"] && (string)un["state"] == "not_installed" && !Directory.Exists(mdir) && !Directory.Exists(Path.Combine(DataRoot, "testmod")), JsonSerializer.Serialize(un));
        Check("list_after_uninstall_empty", ModuleHost.List().Modules.Count == 0);
        var un2 = ModuleInstaller.Uninstall("testmod", false, Ctx());
        Check("uninstall_missing", !(bool)un2["ok"] && (string)un2["error"] == "module_not_installed", JsonSerializer.Serialize(un2));

        // --- 完整性/篡改 ---
        var badReg = Registry(("testmod", "1.0.0", pkg1.size, new string('0', 64), new Uri(pkg1.zip).AbsoluteUri, "2.0", "坏哈希"));
        WriteRegistry(badReg);
        var rb = await ModuleInstaller.InstallAsync("testmod", Ctx());
        Check("install_bad_sha_rejected", !(bool)rb["ok"] && (string)rb["error"] == "integrity_failed" && (string)rb["state"] == "install_failed", JsonSerializer.Serialize(rb));
        Check("install_bad_sha_no_dir", !Directory.Exists(Path.Combine(ModDir, "testmod")));
        var badSizeReg = Registry(("testmod", "1.0.0", pkg1.size + 1, pkg1.sha, new Uri(pkg1.zip).AbsoluteUri, "2.0", "坏大小"));
        WriteRegistry(badSizeReg);
        var rbs = await ModuleInstaller.InstallAsync("testmod", Ctx());
        Check("install_bad_size_rejected", !(bool)rbs["ok"] && (string)rbs["error"] == "integrity_failed", JsonSerializer.Serialize(rbs));

        // --- 包内多出未声明文件 → 对账失败 ---
        var pkgExtra = MakePkg("testmod", "1.0.0", "2.0", "echo v1", extraEntry: "evil.dll");
        WriteRegistry(Registry(("testmod", "1.0.0", pkgExtra.size, pkgExtra.sha, new Uri(pkgExtra.zip).AbsoluteUri, "2.0", "多文件")));
        var rex = await ModuleInstaller.InstallAsync("testmod", Ctx());
        Check("install_undeclared_entry_rejected", !(bool)rex["ok"] && (string)rex["error"] == "integrity_failed", JsonSerializer.Serialize(rex));

        // --- 路径穿越条目 ---
        var pkgTrav = MakePkg("testmod", "1.0.0", "2.0", "echo v1", extraManifestFiles: new[] { "../escape.txt" });
        WriteRegistry(Registry(("testmod", "1.0.0", pkgTrav.size, pkgTrav.sha, new Uri(pkgTrav.zip).AbsoluteUri, "2.0", "穿越")));
        var rtv = await ModuleInstaller.InstallAsync("testmod", Ctx());
        Check("install_traversal_path_rejected", !(bool)rtv["ok"] && (string)rtv["error"] != "" && !File.Exists(Path.Combine(ModDir, "escape.txt")) && !File.Exists(Path.Combine(Root, "escape.txt")), JsonSerializer.Serialize(rtv));

        // --- 不兼容 ---
        var pkgInc = MakePkg("testmod", "1.0.0", "9.0", "echo v1");
        WriteRegistry(Registry(("testmod", "1.0.0", pkgInc.size, pkgInc.sha, new Uri(pkgInc.zip).AbsoluteUri, "9.0", "高版本")));
        Directory.CreateDirectory(Path.Combine(ModDir, ".tmp"));
        var ric = await ModuleInstaller.InstallAsync("testmod", Ctx());
        Check("install_incompatible_host_too_old", !(bool)ric["ok"] && (string)ric["error"] == "host_too_old" && (string)ric["state"] == "incompatible", JsonSerializer.Serialize(ric));
        Check("install_incompatible_no_dir", !Directory.Exists(Path.Combine(ModDir, "testmod")));

        // --- 事件序列（安装全程）---
        var events = new List<string>();
        var pkgEv = MakePkg("testmod", "1.0.0", "2.0", "echo v1");
        WriteRegistry(Registry(("testmod", "1.0.0", pkgEv.size, pkgEv.sha, new Uri(pkgEv.zip).AbsoluteUri, "2.0", "事件")));
        var ctxEv = Ctx();
        ctxEv.Emit = (id, d) => { lock (events) { events.Add(((Dictionary<string, object>)d)["state"] + ":" + id); } };
        var rev = await ModuleInstaller.InstallAsync("testmod", ctxEv);
        var seq = string.Join(",", events);
        Check("install_event_sequence", (bool)rev["ok"] && seq == "downloading:testmod,pending_install:testmod,installing:testmod,installed:testmod", seq);

        Console.WriteLine("SUMMARY pass=" + Pass + " fail=" + Fail);
        return Fail == 0 ? 0 : 1;
    }
}
