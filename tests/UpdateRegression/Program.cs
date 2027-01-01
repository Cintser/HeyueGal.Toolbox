using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using HeyueGal.Toolbox.Services;

string zip=Path.GetFullPath(args[0]);
string oldFolder=Path.GetFullPath(args[1]);
var dir=Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,Guid.NewGuid().ToString("N"))).FullName;
using var stream=File.OpenRead(zip);
string hash=Convert.ToHexString(SHA256.HashData(stream));
var service=new Publisher(zip,hash);
using var client=new HttpClient(service);
var updates=new PortableUpdates(dir,"1.1.2",client);
int count=0;
void Check(bool ok,string test)
{
    if(!ok)throw new Exception(test);
    count++;
    Console.WriteLine("PASS "+test);
}
Check((await updates.Inspect(true)).Local==null && service.Checks==0,"no background check when empty");
Check((await updates.Inspect(false)).Latest=="v1.1.3","latest");
service.Broken=true;
try{await updates.Download("v1.1.3",_=>{});throw new Exception("bad hash accepted");}
catch(InvalidDataException){Check((await updates.Inspect(true)).Local==null,"corrupt download rejected");}
service.Broken=false;
int pct=0;
await updates.Download("v1.1.3",p=>pct=p);
Check(pct==100 && (await updates.Inspect(true)).Local=="v1.1.3","verified download");
Func<Task<bool>> ready=()=>Task.FromResult(true);
try{await updates.Install("v1.1.3",null,ready,(_,_)=>throw new IOException("test failure"));throw new Exception("unexpected install");}
catch(IOException){Check((await updates.Inspect(true)).Failed,"failure remembered");}
var resumed=new PortableUpdates(dir,"1.1.2",client);
service.Tag="v1.1.4";
Check((await resumed.Inspect(true)).Stale && (await resumed.Inspect(true)).Failed,"recheck after restart");
Check((await resumed.Install("v1.1.3",null,ready,(_,_)=>throw new Exception("stale launched"))).Stale,"stale guard");
service.Tag="v1.1.5";
Check((await resumed.Install("v1.1.3","v1.1.4",ready,(_,_)=>throw new Exception("stale launched"))).Stale,"changed again during confirmation");
var root=Directory.CreateDirectory(Path.Combine(dir,"本机 副本")).FullName;
var stage=Path.Combine(root,"stage");
Directory.CreateDirectory(Path.Combine(root,"catalog"));
foreach(var f in new[]{"HeyueGalToolbox.exe","卸载工具.exe","appfiles.txt","LICENSE.txt","catalog/gamecenter.zip","catalog/translation.zip","catalog/modules.json","catalog/modules.json.sig"})
    File.Copy(Path.Combine(oldFolder,f),Path.Combine(root,f));
string old=File.ReadAllText(Path.Combine(root,"appfiles.txt"));
var data=Directory.CreateDirectory(Path.Combine(root,"用户数据")).FullName;
File.WriteAllText(Path.Combine(data,"keep.txt"),"保留");
await resumed.Install("v1.1.3","v1.1.5",ready,(file,p)=>{
    UpdateFiles.Extract(file,Path.Combine(stage,"new"),p);
    try{UpdateFiles.ReplaceFiles(root,stage,()=>throw new IOException("restart failed"));throw new Exception("rollback skipped");}
    catch(IOException e) when(e.Message=="restart failed"){
        Check(File.ReadAllText(Path.Combine(root,"appfiles.txt"))==old,"restart failure rollback");
    }
    var next=Path.Combine(root,"second");
    UpdateFiles.Extract(file,Path.Combine(next,"new"),p);
    UpdateFiles.ReplaceFiles(root,next,()=>{});
    Check(File.ReadAllText(Path.Combine(root,"appfiles.txt"))!=old && File.ReadAllText(Path.Combine(data,"keep.txt"))=="保留","accepted install retains user data");
    return Task.CompletedTask;
});
var vault=new SavedPasswords(data);
var values=new Dictionary<string,string>{{"entry","sample only"}};
int before=vault.Epoch;
vault.Save(values,before);
var saved=Path.Combine(data,"passwords.dat");
var cipher=File.ReadAllBytes(saved);
cipher[^1]^=4;
File.WriteAllBytes(saved,cipher);
try{vault.Find("entry");throw new Exception("tamper missed");}catch(CryptographicException){Check(true,"protected storage rejects corruption");}
vault.Clear();
Check(!vault.Save(values,before) && !File.Exists(saved),"clear cancels pending saves");
Console.WriteLine("SUMMARY pass="+count);
class Publisher(string zip,string hash) : HttpMessageHandler
{
    public bool Broken;
    public string Tag="v1.1.3";
    public int Checks;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage m,CancellationToken ct)
    {
        var res=new HttpResponseMessage(HttpStatusCode.OK);
        if(m.Method==HttpMethod.Head){Checks++;res.RequestMessage=new HttpRequestMessage(HttpMethod.Head,PortableUpdates.Releases+"tag/"+Tag);}
        else if(m.RequestUri.AbsolutePath.EndsWith(".sha256"))res.Content=new StringContent(hash+"  example.zip");
        else res.Content=Broken?new ByteArrayContent([1,2]):new StreamContent(File.OpenRead(zip));
        return Task.FromResult(res);
    }
}
