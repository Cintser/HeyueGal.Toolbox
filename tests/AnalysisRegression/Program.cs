using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using HeyueGal.Toolbox;
using HeyueGal.Toolbox.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.IO.Compression;

class Program
{
    static int count;
    static void Check(bool ok,string name)
    {
        if(!ok) throw new Exception(name);
        Console.WriteLine("PASS "+name);
        count++;
    }
    [STAThread]
    static int Main(string[] args)
    {
        var app = new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var w = new MainWindow {Left=-3000,Top=-2000,ShowActivated=false,ShowInTaskbar=false};
        if(!AppPaths.DataDir.StartsWith(AppContext.BaseDirectory,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Use the portable build only");
        w.Loaded+=async (_,_)=>{
            int result=0;
            try{await Test(w,args).WaitAsync(TimeSpan.FromSeconds(100));}
            catch(Exception e){Console.WriteLine(e);result=1;}
            finally {Console.WriteLine($"SUMMARY pass={count} fail={result}");w.Close();app.Shutdown(result);}
        };
        return app.Run(w);
    }

    static async Task Test(MainWindow w,string[] args)
    {
        var dir = AppContext.BaseDirectory;
        var web = (WebView2)w.FindName("Web");
        Task<string> Js(string s)=>web.CoreWebView2.ExecuteScriptAsync(s);
        async Task Expect(string js,string name,int tries=120)
        {
            for(int i=0;i<tries;i++){
                if(web.CoreWebView2!=null && await Js("!!("+js+")")=="true"){Check(true,name);return;}
                await Task.Delay(100);
            }
            if(web.CoreWebView2!=null) Console.WriteLine(await Js("[document.body.innerText.slice(0,640),document.querySelector('#anStatusTxt')?.textContent]"));
            throw new Exception(name);
        }
        async Task Shot(string name)
        {
            await Task.Delay(390);
            using var img=File.Create(Path.Combine(dir,name+".png"));
            await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,img);
        }
        var time=new DateTime(2027,1,1,23,59,59);
        var clock=new NoticeClock(time);
        Check(NoticeClock.Delay(time).TotalSeconds==1 && !clock.Due(time)&&clock.Due(time.AddSeconds(1))&&!clock.Due(time.AddSeconds(2))&&clock.Due(time.AddDays(4)),"midnight once and sleep catch-up");
        Check(Announcements.Parse("{\"id\":\"a\",\"title\":\"A\"}")[0].Mode=="once","legacy mode");
        Check(Announcements.Parse("""{"announcements":[{"id":"a","title":"A","mode":"confirm"},{"active":false}]}""").Single().Mode=="confirm","confirm & inactive");
        await Expect("typeof notices!=='undefined' && document.querySelector('#anChoose') && document.querySelector('#appVer').textContent==='v1.1.3'","real host ready",260);
        await Expect("notices.fetching===null","GitHub request finished");
        Console.WriteLine(await Js("JSON.stringify({offline:notices.offline,id:notices.current?.id})"));
        var protectedSample=Path.Combine(dir,"protected.zip");
        string openSample="if(notices.current)closeMask('announceMask');go('tasks');callHost('task.start',{path:"+JsonSerializer.Serialize(protectedSample)+"})";
        if(args.Length>0 && args[0]=="restart"){
            await Expect("lookFont.value==='88' && seenNotices.has('check-test') && seenNotices.has('once-test')","saved brightness and dismissals after restart");
            if(File.Exists(protectedSample)){
                await Js(openSample);
                await Expect("hostPwPending && !useSaved.hidden","saved entry available after restart");
                await Js("useSaved.click()");
                await Expect("[...hostTasks.values()].some(t=>t.status==='done')","saved entry works without revealing password");
                await Js("go('settings');clearSaved.click();clearSaved.click()");
                await Expect("!clearSaved.disabled","clear saved records");
                Check(!File.Exists(Path.Combine(AppPaths.DataDir,"passwords.dat")) && !File.Exists(Path.Combine(AppPaths.DataDir,"passwords.key")),"removed encrypted data and key");
            }
            return;
        }
        await Js("if(notices.current)closeMask('announceMask');go('analyze')");
        await Expect("!document.querySelector('#guideBtn,#guideMask') && noticeBtn.nextElementSibling.id==='helpBtn'","guide removed, bell before about");
        await Js("""
          window.originalOpen=window.open;
          window.openedLinks=[];
          window.open=(url)=>openedLinks.push(url);
          helpBtn.click();
        """);
        await Expect("helpMask.classList.contains('show') && ideasBtn && feedbackBtn","about links");
        await Shot("about");
        await Js("ideasBtn.click()");
        await Expect("linkDialog.open && linkTitle.textContent==='新功能投票' && linkQuestion.textContent==='是否要打开新功能投票网页？' && !openedLinks.length && document.activeElement===linkCancel","vote requires confirmation");
        await Shot("vote");
        await Js("linkCancel.click();linkOpen.click()");
        await Expect("!linkDialog.open && !openedLinks.length && helpMask.classList.contains('show')","cancel preserves about without opening");
        await Js("feedbackBtn.click()");
        await Expect("linkDialog.open && linkQuestion.textContent==='是否要打开反馈网页？' && !openedLinks.length","feedback requires confirmation");
        await Shot("feedback");
        await Js("document.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape'}))");
        await Expect("!linkDialog.open && !openedLinks.length && helpMask.classList.contains('show')","escape only closes link prompt");
        await Js("ideasBtn.click();linkDialog.dispatchEvent(new MouseEvent('click',{clientX:0,clientY:0}))");
        await Expect("!linkDialog.open && !openedLinks.length","backdrop cancels prompt");
        await Js("feedbackBtn.click();linkOpen.click();linkOpen.click();ideasBtn.click();linkOpen.click()");
        await Expect("openedLinks.length===2 && openedLinks[0]==='https://github.com/Heyue-org/web/issues' && openedLinks[1]==='https://github.com/Cintser/HeyueGal.Toolbox/discussions/categories/新功能投票-ideas'","one exact GitHub target per confirmation");
        await Js("window.open=originalOpen;closeMask('helpMask')");
        await Js("""
          window.requestCount=0;
          window.realCall = callHost;
          window.testNotices = [{id:'once-test',title:'文件结构现在可以预览了',body:'在分析页切换层墙视图和结构树，即可查看各层信息。',mode:'once',publishedAt:'2027-01-01'},
            {id:'check-test',title:'存档备份提醒',body:'切换游戏版本前，请先备份存档。\n可在游戏库中选择游戏，打开存档管理，确认备份已经保存。',mode:'confirm',level:'warn',publishedAt:'2027-01-01'}];
          callHost=(action,...args)=>action==='announce.get'?(requestCount++,Promise.resolve({items:testNotices})):realCall(action,...args);
          openMask('helpMask');handleHostEvent('announcement.refresh',{});
        """);
        await Expect("notices.pending.length===2 && !notices.current","wait for other dialogs");
        await Js("closeMask('helpMask')");
        await Expect("notices.current?.id==='once-test' && ann.annOpt.hidden","automatic once");
        await Js("ann.annClose.click()");
        await Expect("notices.current?.id==='check-test' && !ann.annOpt.hidden","next requires opt out");
        await Shot("notice");
        await Js("document.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape'}));handleHostEvent('announcement.refresh',{})");
        await Expect("requestCount===2 && notices.pending.length===1 && notices.current?.id==='check-test'","unchecked reappears");
        await Js("ann.annNever.click();document.getElementById('announceMask').click();handleHostEvent('announcement.refresh',{})");
        await Expect("requestCount===3 && !notices.fetching && !notices.current && !notices.pending.length","checked suppressed");
        await Js("ann.noticeBtn.click()");
        await Expect("requestCount===4 && !ann.annList.hidden && notices.current?.id==='once-test'","manual review");
        await Js("ann.annClose.click();callHost=realCall;go('settings');lookFont.value=88;lookFont.dispatchEvent(new Event('input'));lookFont.dispatchEvent(new Event('change'))");
        await Expect("lookFontVal.textContent==='88%' && lookBg.value==='38' && lookCard.value==='38' && lookBlur.value==='70'","font is independent");
        await Js("setTheme('custom');document.querySelector('.custom-scrim').style.background='linear-gradient(123deg,#e7b38a,#725e82 45%,#e3b763)';lookFont.scrollIntoView({block:'center'})");
        await Shot("font");
        await Js("""
          go('nav');
          window.ink=(s)=>getComputedStyle(document.querySelector(s)).color;
          window.inkBytes=()=>{
            const ctx=document.createElement('canvas').getContext('2d');
            ctx.fillStyle=ink('.nv-label');ctx.fillRect(0,0,1,1);
            return Array.from(ctx.getImageData(0,0,1,1).data).join(',');
          };
          window.navSynced=()=>ink('.nv-label')===ink('.rail .nav:not(.active)') &&
            ink('.nv-cat:not(.on)')===ink('.nv-label') && ink('.nv-cat.on')===ink('.rail .nav.active');
        """);
        await Expect("navSynced() && getComputedStyle(document.querySelector('.nv-cat')).textShadow!=='none'","navigation labels and selected item track rail at 88%");
        await Expect("nvData?.gal?.length>0 && document.querySelector('.nv-card')","bundled navigation on clean start");
        await Shot("navigation");
        if(args.Contains("online")){
            await Js("nvRefresh.click()");
            await Expect("!nvRefreshing && nvUpdatedAt && nvData?.gal?.length>0","manual navigation download and verification",360);
            await Js("go('wiki');syncBtn.click()");
            await Expect("!syncBtn.disabled && syncMeta.textContent.includes('数据 ')","Wiki manual sync and verification",360);
            await Js("go('settings');checkBtn.click()");
            await Expect("!updating && (upd.updateStatus.textContent.includes('已是最新') || updPop.classList.contains('show'))","official GitHub release check",240);
            await Js("hideUpdate();go('nav')");
        }
        await Js("window.oldInk=ink('.nv-label');document.querySelector('.nv-cat:not(.on)').click();lookFont.value=0;lookFont.dispatchEvent(new Event('input'))");
        await Expect("navSynced() && ink('.nv-label')!==oldInk && inkBytes()==='10,16,28,255'","navigation changes with slider at 0% after selection");
        await Js("lookFont.value=100;lookFont.dispatchEvent(new Event('input'))");
        await Expect("navSynced() && inkBytes()==='255,255,255,255'","navigation changes with slider at 100%");
        await Js("document.querySelector('.custom-scrim').style.removeProperty('background');setTheme('night');applyLookSettings(38,38,70,50);go('analyze')");
        await Js("""
          window.updatedCalls=[];window.testPending={};window.testRelease={latest:'v1.2.0'};
          callHost=(a,p,...rest)=>{
            if(!a.startsWith('update.'))return realCall(a,p,...rest);
            updatedCalls.push([a,p]);
            if(a==='update.pending')return Promise.resolve(testPending);
            if(a==='update.check')return Promise.resolve(testRelease);
            if(a==='update.download')return Promise.resolve(p.tag);
            if(a==='update.install')return Promise.resolve({stale:false});
          };
          go('settings');updateMode.scrollIntoView({block:'center'});
        """);
        await Expect("mode==='off' && updateMode.options.length===3 && installBtn.hidden && !updatedCalls.some(c=>c[0]==='update.download')","manual mode by default");
        await Shot("settings");
        await Js("checkBtn.click()");
        await Expect("updPop.classList.contains('show') && nowBtn.textContent==='立即下载并安装' && laterBtn.textContent==='取消'","manual update prompt");
        await Shot("check");
        await Js("laterBtn.click()");
        await Expect("!updatedCalls.some(c=>c[0]==='update.download')","cancel does not download");
        await Js("checkBtn.click()");
        await Expect("updPop.classList.contains('show')","check again");
        await Js("nowBtn.click()");
        await Expect("!updating && updatedCalls.slice(-2).map(c=>c[0]).join()==='update.download,update.install'","manual download then install");
        await Js("updatedCalls=[];showUpdateMode('ask');runUpdateCheck(true)");
        await Expect("!updating && updPop.classList.contains('show') && nowBtn.textContent==='立即安装' && !updatedCalls.some(c=>c[0]==='update.install')","automatic download waits for consent");
        await Js("laterBtn.click();updatedCalls=[];showUpdateMode('auto');runUpdateCheck(true)");
        await Expect("!updating && updatedCalls.at(-1)[0]==='update.install' && updatedCalls.at(-1)[1].automatic==='auto'","automatic installation");
        await Js("updatedCalls=[];showUpdateMode('off');testPending={local:'v1.1.4',failed:true,stale:true,latest:'v1.2.0'};go('tasks');go('settings');go('tasks');go('settings')");
        await Expect("!installBtn.hidden && !installBtn.disabled && updatedCalls.filter(c=>c[0]==='update.pending').length===2","retry rechecked on each settings visit");
        await Js("installBtn.click()");
        await Expect("updPop.classList.contains('show') && updateMessage.textContent.includes('此数据包版本已过时，是否继续安装')","old package requires confirmation");
        await Shot("stale");
        await Js("laterBtn.click();installBtn.click();nowBtn.click()");
        await Expect("updatedCalls.at(-1)[1]?.acceptedLatest==='v1.2.0'","stale consent bound to latest version");
        await Js("callHost=realCall;go('analyze')");
        var input=Path.Combine(dir,"示例资源.zip");
        using (var zip=ZipFile.Open(input,ZipArchiveMode.Create))
        foreach(var part in new[]{"原版","补丁"})
        {
            using var buf=new MemoryStream();
            using(var inner=new ZipArchive(buf,ZipArchiveMode.Create,true)){
                using var txt=new StreamWriter(inner.CreateEntry(part+"/对白.ks").Open());
                txt.Write("测试文本");
            }
            using var outp=zip.CreateEntry(part+"/资源.zip").Open();
            buf.WriteTo(outp);
        }
        await Js("setAnPath("+JsonSerializer.Serialize(input)+");runAnalysis()");
        await Expect("anView.facts.has('head') && anState.running","real analysis started");
        await Js("anSwitch.children[1].click()");
        await Expect("!anMind.hidden && anBranches.querySelector('.mleaf') && anState.running","live tree");
        await Js("anSwitch.children[0].click()");
        await Expect("!anVisual.hidden && anVisual.querySelector('[data-step=head]')","live wall");
        await Expect("anResult.classList.contains('show') && !anState.running && anView.layers.length===3","two real nested branches");
        await Expect("anVisual.querySelectorAll('.rv-wall').length===2 && anVisual.querySelectorAll('option').length===2 && !document.querySelector('#resCopy,#resCopyConcl') && document.querySelector('#resExport')","wall and export");
        await Shot("wall");
        await Js("const branches=anVisual.querySelector('select');branches.selectedIndex=0;branches.dispatchEvent(new Event('change'));anSwitch.children[1].click()");
        await Expect("anVisual.querySelectorAll('.rv-row').length===3 && anView.chosen.id===2 && resourceMode==='wall'","independent views preserve selection");
        await Shot("tree");
        await Js("anTabs.children[0].click();anSwitch.children[0].click();anVisual.querySelector('[data-step=ext]').click()");
        await Expect("anVisual.querySelectorAll('.an-fact').length===2 && anView.facts.has('concl')","both size and entropy");
        await Shot("steps");
        var log=w.GetType().GetField("_analysisLog",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(w);
        var save=log.GetType().GetMethod("SaveAsync");
        string target=Path.Combine(dir,"示例分析日志.txt");
        await (Task)save.Invoke(log,[target,false]);
        string text=File.ReadAllText(target);
        Check(text.Contains("原版/资源.zip") && text.Contains("补丁/资源.zip") && text.Contains("熵值") && text.Contains("分析结论") && !text.Contains(dir),"actual TXT export and all branches");
        Check(!Directory.Exists(Path.Combine(dir,"示例资源_out")),"no extraction");
        await Js("setAnPath("+JsonSerializer.Serialize(input)+");handleAnalyzeEvent({run:'0',type:'done',text:'stale'})");
        await Expect("!anResult.classList.contains('show') && !anView.facts.size && !anView.layers.length","file change clears both views");
        if(File.Exists(protectedSample)){
            var folder=Directory.CreateDirectory(Path.Combine(dir,"测试输出")).FullName;
            await Js("window.configured=false;callHost('settings.save',{outputDir:"+JsonSerializer.Serialize(folder)+"}).then(()=>configured=true)");
            await Expect("configured","test output directory");
            await Js(openSample);
            await Expect("hostPwPending && !rememberControls.hidden && !rememberChk.checked && useSaved.hidden","per-file saving opt-in");
            await Shot("password");
            await Js("pwInput.value='demo-2027-only';rememberChk.click();pwOk.click()");
            await Expect("[...hostTasks.values()].some(t=>t.status==='done')","successful encrypted sample");
            await Task.Delay(400);
            var data=File.ReadAllBytes(Path.Combine(AppPaths.DataDir,"passwords.dat"));
            Check(!System.Text.Encoding.UTF8.GetString(data).Contains("demo-2027-only"),"no plaintext in password store");
        }
    }
}
