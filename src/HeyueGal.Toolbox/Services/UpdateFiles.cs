using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using HeyueGal.Uninstall;

namespace HeyueGal.Toolbox.Services;

internal static class UpdateFiles
{
    const string Host="HeyueGalToolbox.exe";
    const string Worker="安装更新.exe";
    const string Manifest="appfiles.txt";
    static readonly string[] Files=[@"catalog\gamecenter.zip",@"catalog\translation.zip",@"catalog\modules.json",
        @"catalog\modules.json.sig","卸载工具.exe","LICENSE.txt",Manifest,Host];

    internal static void SafeDirectory(string path)
    {
        var info=Directory.CreateDirectory(path);
        for(var dir=info;dir!=null;dir=dir.Parent)
            if((dir.Attributes & FileAttributes.ReparsePoint)!=0) throw new IOException("更新目录不能是链接");
    }

    static void Verify(string root)
    {
        var entries=OwnedFiles.Read(root);
        foreach(var (name,digest) in entries)
            if(!OwnedFiles.Matches(root,name,digest)) throw new InvalidDataException(name+" 已更改，停止安装");
    }

    internal static void Extract(string archive,string target,PortableUpdates.Package pkg)
    {
        SafeDirectory(target);
        SafeDirectory(Path.Combine(target,"catalog"));
        using var stream=File.OpenRead(archive);
        if(stream.Length>PortableUpdates.Limit || Convert.ToHexString(SHA256.HashData(stream))!=pkg.Digest)
            throw new InvalidDataException("安装包已更改，请重新下载");
        stream.Position=0;
        using var zip=new ZipArchive(stream,ZipArchiveMode.Read);
        var remaining=Files.ToHashSet(StringComparer.Ordinal);
        long available=PortableUpdates.Limit;
        if(zip.Entries.Count!=Files.Length) throw new InvalidDataException("更新包文件数量不正确");
        byte[] buffer=new byte[131072];
        foreach(var entry in zip.Entries)
        {
            var name=entry.FullName.Replace('/','\\');
            if(!remaining.Remove(name) || entry.Length<=0 || entry.Length>available)
                throw new InvalidDataException("更新包结构不正确");
            using var src=entry.Open();
            using var dst=File.Open(Path.Combine(target,name),FileMode.CreateNew,FileAccess.Write,FileShare.None);
            int n;
            while((n=src.Read(buffer))>0)
            {
                available-=n;
                if(available<0 || dst.Length+n>entry.Length) throw new InvalidDataException("更新包大小不符");
                dst.Write(buffer,0,n);
            }
            if(dst.Length!=entry.Length) throw new InvalidDataException("更新包文件不完整");
        }
        Verify(target);
        var version=FileVersionInfo.GetVersionInfo(Path.Combine(target,Host)).FileVersion;
        if(PortableUpdates.Number(version)!=PortableUpdates.Number(pkg.Tag)) throw new InvalidDataException("主程序版本与发布版本不一致");
    }

    internal static void ReplaceFiles(string root,string stage,Action restart)
    {
        var next=Path.Combine(stage,"new");
        var previous=Path.Combine(stage,"old");
        SafeDirectory(root);
        SafeDirectory(Path.Combine(previous,"catalog"));
        Verify(root);
        Verify(next);
        var replaced=new Stack<string>();
        try
        {
            foreach(var name in Files)
            {
                File.Replace(Path.Combine(next,name),Path.Combine(root,name),Path.Combine(previous,name));
                replaced.Push(name);
            }
            Verify(root);
            restart();
        }
        catch
        {
            var failures=new List<Exception>();
            foreach(var name in replaced)
            {
                try { File.Move(Path.Combine(previous,name),Path.Combine(root,name),true); }
                catch(Exception e) { failures.Add(e); }
            }
            if(failures.Count>0) throw new AggregateException("回退未完成，备份在 "+previous,failures);
            throw;
        }
    }

    internal static async Task Launch(string archive,PortableUpdates.Package p,Func<bool> ready)
    {
        string root=AppContext.BaseDirectory;
        if(!string.Equals(Environment.ProcessPath,Path.Combine(root,Host),StringComparison.OrdinalIgnoreCase))
            throw new IOException("请使用便携版主程序进行安装");
        var id=Guid.NewGuid().ToString("N");
        var stage=Path.Combine(root,".heyue-update-"+id);
        var exe=Path.Combine(stage,Worker);
        try
        {
            await Task.Run(()=>{
                Verify(root);
                Extract(archive,Path.Combine(stage,"new"),p);
                File.Copy(Environment.ProcessPath,exe);
            });
            if(!ready()) throw new IOException("操作尚未结束，请稍后在设置中安装");
            var start=new ProcessStartInfo(exe){WorkingDirectory=stage,UseShellExecute=false};
            start.ArgumentList.Add("--finish-update");
            start.ArgumentList.Add(Environment.ProcessId.ToString());
            using var worker=Process.Start(start) ?? throw new IOException("安装程序启动失败");
        }
        catch { Clean(stage); throw; }
    }

    internal static int Finish(string pid)
    {
        var stage=new DirectoryInfo(AppContext.BaseDirectory);
        if(!stage.Name.StartsWith(".heyue-update-",StringComparison.Ordinal) ||
           !Guid.TryParseExact(stage.Name[14..],"N",out var id) || !int.TryParse(pid,out int parentId)) return 1;
        var root=stage.Parent.FullName;
        void Restart()
        {
            var info=new ProcessStartInfo(Path.Combine(root,Host)){UseShellExecute=false,WorkingDirectory=root};
            info.ArgumentList.Add("--updated");
            info.ArgumentList.Add(id.ToString("N"));
            using var proc=Process.Start(info) ?? throw new IOException("重启失败");
        }
        try
        {
            try
            {
                using var parent=Process.GetProcessById(parentId);
                if(!parent.WaitForExit(45000)) return 1;
            }
            catch(ArgumentException) { }
            Verify(root);
            Verify(Path.Combine(stage.FullName,"new"));
            var target=FileVersionInfo.GetVersionInfo(Path.Combine(stage.FullName,"new",Host)).FileVersion;
            var old=FileVersionInfo.GetVersionInfo(Path.Combine(root,Host)).FileVersion;
            if(PortableUpdates.Number(target)<=PortableUpdates.Number(old)) throw new IOException("安装包版本无效");
            ReplaceFiles(root,stage.FullName,Restart);
            return 0;
        }
        catch(Exception e)
        {
            System.Windows.MessageBox.Show("安装更新失败。已保留安装包，可在设置中重试。\n"+e.Message,"合月亭");
            if(e is not AggregateException) { try { Verify(root); Restart(); } catch { } }
            return 1;
        }
    }

    internal static async Task CleanupAfterRestart(Guid id)
    {
        var stage=Path.Combine(AppContext.BaseDirectory,".heyue-update-"+id.ToString("N"));
        await Task.Delay(2500);
        Clean(stage);
    }

    static void Clean(string stage)
    {
        try
        {
            if(!Directory.Exists(stage)) return;
            SafeDirectory(stage);
            foreach(string name in new[]{"old","new"})
            {
                var dir=Path.Combine(stage,name);
                if(!Directory.Exists(dir)) continue;
                SafeDirectory(Path.Combine(dir,"catalog"));
                foreach(var file in Files) File.Delete(Path.Combine(dir,file));
                Directory.Delete(Path.Combine(dir,"catalog"));
                Directory.Delete(dir);
            }
            File.Delete(Path.Combine(stage,Worker));
            Directory.Delete(stage);
        }
        catch(Exception) { /* Retain unexpected or locked files. */ }
    }
}
