using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HeyueGal.Toolbox.Services;

// Resolve only published versions of the official repository. No URLs or commands from WebView.
internal sealed class PortableUpdates
{
    internal const string Releases = "https://github.com/Cintser/HeyueGal.Toolbox/releases/";
    internal const long Limit = 512L * 1024 * 1024;
    internal sealed record Package(string Tag, string Digest);
    internal sealed record Status(string Latest, string Local, bool Stale, bool Failed, string Error);
    private readonly string folder;
    private readonly HttpClient http;
    private readonly Version current;
    private readonly SemaphoreSlim gate = new(1,1);
    private string StateFile => Path.Combine(folder,"pending.json");
    private string Failure => Path.Combine(folder,"retry.txt");
    private string Archive(Package p) => Path.Combine(folder,p.Digest+".zip");

    internal PortableUpdates(string data, string version, HttpClient client = null)
    {
        folder = Path.Combine(data,"更新");
        current = Number(version);
        http = client ?? new HttpClient { Timeout = TimeSpan.FromMinutes(8), MaxResponseContentBufferSize = 2*1024*1024 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("HeyueGalToolbox/"+version);
    }

    internal static Version Number(string tag)
    {
        if (tag == null || !Regex.IsMatch(tag,@"\A[vV]?[0-9]{1,5}(\.[0-9]{1,5}){1,3}\z") ||
            !Version.TryParse(tag.TrimStart('v','V'),out var v)) throw new InvalidDataException("无法识别发布版本");
        return new(v.Major,v.Minor,Math.Max(v.Build,0),Math.Max(v.Revision,0));
    }

    private static string Filename(string tag) => $"HeyueGalToolbox-{tag}-win-x64.zip";
    private static string Url(string tag) => Releases+"download/"+tag+"/"+Filename(tag);

    private async Task<string> Latest()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Head, Releases+"latest");
        using var response = await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        response.EnsureSuccessStatusCode();
        var uri = response.RequestMessage?.RequestUri?.AbsoluteUri ?? "";
        const string prefix = Releases+"tag/";
        if (!uri.StartsWith(prefix,StringComparison.Ordinal)) throw new InvalidDataException("仓库暂无正式发布版本");
        string tag=uri[prefix.Length..];
        _=Number(tag);
        return tag;
    }

    private async Task<Package> Resolve(string tag)
    {
        _=Number(tag);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(18));
        using var reply=await http.GetAsync(Url(tag)+".sha256",timeout.Token);
        string digest;
        if (reply.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            var json = await http.GetStringAsync("https://api.github.com/repos/Cintser/HeyueGal.Toolbox/releases/tags/"+tag, timeout.Token);
            using var doc=JsonDocument.Parse(json);
            var asset=doc.RootElement.GetProperty("assets").EnumerateArray().FirstOrDefault(x=>x.GetProperty("name").GetString()==Filename(tag));
            digest=asset.ValueKind==JsonValueKind.Object && asset.TryGetProperty("digest",out var d) ? d.GetString() : null;
            digest=digest?.StartsWith("sha256:",StringComparison.Ordinal)==true ? digest[7..] : null;
        }
        else
        {
            reply.EnsureSuccessStatusCode();
            var line=(await reply.Content.ReadAsStringAsync(timeout.Token)).Trim();
            digest=line.Split((char[])null,StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        }
        if (!ValidHash(digest)) throw new InvalidDataException("发布页缺少可验证的 Windows 更新包");
        return new(tag,digest.ToUpperInvariant());
    }

    private static bool ValidHash(string s) => s is { Length:64 } && s.All(Uri.IsHexDigit);
    private Package Read()
    {
        if (!File.Exists(StateFile)) return null;
        var p=JsonSerializer.Deserialize<Package>(File.ReadAllText(StateFile));
        if (p==null || !ValidHash(p.Digest)) throw new InvalidDataException("更新记录已损坏，请重新下载");
        if (Number(p.Tag)<=current || !File.Exists(Archive(p))) return null;
        return p;
    }

    internal async Task<Status> Inspect(bool localOnly)
    {
        Package p;
        try { p=Read(); }
        catch(Exception) { if(localOnly) return new(null,null,false,false,"更新记录已损坏，请重新检查更新"); p=null; }
        if (localOnly && p==null) return new(null,null,false,false,null);
        bool failed=p!=null && File.Exists(Failure);
        string tag=null;
        try
        {
            tag=await Latest();
            return new(Number(tag)>current ? tag : null,p?.Tag,p!=null && Number(tag)>Number(p.Tag),failed,null);
        }
        catch(Exception) { return new(null,p?.Tag,false,failed,"无法连接 GitHub 核对最新版本，请稍后重试"); }
    }

    internal async Task<string> Download(string requested,Action<int> progress)
    {
        if (!await gate.WaitAsync(0)) throw new IOException("正在处理另一个更新请求");
        string temp=null;
        try
        {
            if (Number(requested)<=current || await Latest()!=requested) throw new InvalidDataException("发布版本已变化，请重新检查更新");
            var p=await Resolve(requested);
            UpdateFiles.SafeDirectory(folder);
            Package old=null;
            try { old=Read(); } catch { }
            temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".part");
            using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(8));
            var ct=deadline.Token;
            using var reply=await http.GetAsync(Url(requested),HttpCompletionOption.ResponseHeadersRead,ct);
            reply.EnsureSuccessStatusCode();
            var size=reply.Content.Headers.ContentLength;
            if (size>Limit || size==0) throw new InvalidDataException("更新包大小异常");
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total=0;
            int last=-1;
            await using(var source=await reply.Content.ReadAsStreamAsync(ct))
            await using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true))
            {
                byte[] buffer=new byte[131072];
                int count;
                while((count=await source.ReadAsync(buffer,ct))>0)
                {
                    total+=count;
                    if(total>Limit) throw new InvalidDataException("更新包超过大小限制");
                    await output.WriteAsync(buffer.AsMemory(0,count),ct);
                    hash.AppendData(buffer,0,count);
                    int pct=size>0 ? (int)Math.Min(99,total*100/size.Value) : 0;
                    if(pct!=last) { progress(pct); last=pct; }
                }
                output.Flush(true);
            }
            if((size.HasValue && size!=total) || Convert.ToHexString(hash.GetHashAndReset())!=p.Digest)
                throw new InvalidDataException("下载不完整或校验失败，请重新下载");
            File.Move(temp,Archive(p),true);
            temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
            File.WriteAllText(temp,JsonSerializer.Serialize(p));
            File.Move(temp,StateFile,true);
            temp=null;
            try { File.Delete(Failure); if(old!=null && old.Digest!=p.Digest) File.Delete(Archive(old)); } catch(IOException) { }
            progress(100);
            return p.Tag;
        }
        finally { gate.Release(); if(temp!=null) { try { File.Delete(temp); } catch { } } }
    }

    // Repeat the version and digest checks at the point of installation.
    internal async Task<Status> Install(string expected, string acceptedLatest, Func<Task<bool>> ready, Func<string,Package,Task> launch)
    {
        if (!await gate.WaitAsync(0)) throw new IOException("更新操作尚未结束");
        try
        {
            var p=Read() ?? throw new FileNotFoundException("未找到更新包，请重新下载");
            if(p.Tag!=expected) throw new InvalidDataException("本地更新包已变更，请重新进入设置");
            var latest=await Latest();
            if(Number(latest)>Number(p.Tag) && acceptedLatest!=latest) return new(latest,p.Tag,true,File.Exists(Failure),null);
            if(await Resolve(p.Tag)!=p) throw new InvalidDataException("发布包校验信息已变化，请重新下载");
            if(!await ready()) throw new IOException("当前操作尚未结束，更新包已保留，可稍后在设置中安装");
            File.WriteAllText(Failure,p.Tag);
            await launch(Archive(p),p);
            return new(latest,p.Tag,false,false,null);
        }
        finally { gate.Release(); }
    }
}
