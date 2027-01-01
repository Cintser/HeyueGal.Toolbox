using System.IO.Compression;
using System.Text;
using System.Formats.Tar;
using System.Security.Cryptography;
using HeyueGal.Toolbox.Services;
using HeyueGal.Uninstall;

internal static class Reliability
{
    internal static async Task Verify(string root, Action<bool,string> check)
    {
        string dir = Directory.CreateDirectory(Path.Combine(root,"reliability")).FullName;
        static byte[] Zip(params (string name, byte[] data)[] entries)
        {
            using var ms = new MemoryStream();
            using (var z = new ZipArchive(ms,ZipArchiveMode.Create,true))
            foreach (var e in entries)
            {
                using var s = z.CreateEntry(e.name,CompressionLevel.NoCompression).Open();
                s.Write(e.data);
            }
            return ms.ToArray();
        }
        static byte[] Gzip(byte[] data)
        {
            using var ms = new MemoryStream();
            using (var gz = new GZipStream(ms,CompressionMode.Compress,true)) gz.Write(data);
            return ms.ToArray();
        }
        async Task<string> Case(string name, byte[] data, bool success, int entries = 50000, long size = long.MaxValue,
            Func<string,bool> inspect = null)
        {
            var source = Path.Combine(dir,name);
            File.WriteAllBytes(source,data);
            string dest = source+".out";
            TaskSnapshot last = null;
            await new ExtractionRunner(new()) { EntryLimit=entries, ByteLimit=size }
                .RunAsync(source,dest,x=>last=x,(_,_)=>Task.FromResult<string>(null),default);
            check(last.Status == (success?"done":"failed") && File.ReadAllBytes(source).SequenceEqual(data) &&
                !Directory.EnumerateDirectories(dest,".heyue-*").Any() &&
                (success || !Directory.EnumerateFileSystemEntries(dest).Any()) && (inspect?.Invoke(dest) ?? true),
                name+" "+last.Error);
            return dest;
        }
        byte[] a = "alpha"u8.ToArray(), b = "bravo"u8.ToArray();
        var one=Zip(("x.txt",a));
        var two=Zip(("x.txt",b));
        var bad=Zip(("x.txt",a),("y.txt",b));
        bad[bad.AsSpan().IndexOf(b)] ^= 1;
        await Case("late-crc.zip",bad,false);
        await Case("truncated.zip",one[..^7],false);
        await Case("empty.zip",Zip(),true);
        await Case("duplicate.zip",Zip(("x.txt",a),("x.txt",b)),false);
        var wrongCount=one.ToArray();
        wrongCount[^12]=2;
        await Case("wrong-count.zip",wrongCount,false);
        var wrongLength=one.ToArray();
        wrongLength[22]++;
        await Case("wrong-length.zip",wrongLength,false);
        var twins=Zip(("a/item.zip",one),("b/item.zip",two),("a/item_unpacked/x.txt",b));
        await Case("twins.zip",twins,true,inspect:d=>
            File.ReadAllBytes(Path.Combine(d,"a/item_unpacked/x.txt")).SequenceEqual(b) &&
            File.ReadAllBytes(Path.Combine(d,"a/item_unpacked (1)/x.txt")).SequenceEqual(a) &&
            File.ReadAllBytes(Path.Combine(d,"b/item_unpacked/x.txt")).SequenceEqual(b));
        await Case("nested-limit.zip",twins,false,4);
        await Case("nested-byte-limit.zip",twins,false,size:one.Length+two.Length+b.Length+a.Length);
        var gz=Gzip(a);
        var more=Gzip(b);
        await Case("multi.gz",[..gz,..more],true,inspect:d=>File.ReadAllBytes(Path.Combine(d,"multi")).SequenceEqual(a.Concat(b)));
        await Case("multi-truncated.gz",[..gz,..more[..^1]],false);
        await Case("missing-trailer.gz",gz[..^8],false);
        var corrupt=gz.ToArray();
        corrupt[^8]^=1;
        await Case("bad-crc.gz",corrupt,false);
        var random=new byte[1024*1024];
        new Random(73).NextBytes(random);
        var full=Gzip(random);
        await Case("half.gz",full[..(full.Length/2)],false);
        await Case("intact.gz",full,true,inspect:d=>File.ReadAllBytes(Path.Combine(d,"intact")).SequenceEqual(random));
        await Case("gzip-budget.gz",full,false,size:1000);
        using var tar = new MemoryStream();
        using(var writer = new TarWriter(tar,leaveOpen:true))
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile,"data"){DataStream=new MemoryStream(random)});
        await Case("tar-budget.tar",tar.ToArray(),false,size:1000);
        await Case("tar-ok.tar",tar.ToArray(),true,inspect:d=>File.ReadAllBytes(Path.Combine(d,"data")).SequenceEqual(random));
        foreach(var len in new[]{0,1,2,3}) check(Formats.Detect(new byte[]{255,216,255}[..len])==(len==3?Fmt.Jpeg:Fmt.Unknown),"header "+len);
        var limited = new ExtractionTask(Path.Combine(dir,"cancel"),3,random.Length);
        using(var cts=new CancellationTokenSource())
        using(limited)
        {
            try
            {
                limited.Copy(new CancelStream(random,cts), Path.Combine(limited.Staging,"file"), random.Length,cts.Token);
                check(false,"cancel must throw");
            }
            catch (OperationCanceledException) { check(true,"cancel mid copy"); }
        }
        check(!Directory.EnumerateFileSystemEntries(Path.Combine(dir,"cancel")).Any(),"cancel cleanup");
        var dest=Directory.CreateDirectory(Path.Combine(dir,"uninstall")).FullName;
        Directory.CreateDirectory(Path.Combine(dest,"logs"));
        Directory.CreateDirectory(Path.Combine(dest,"catalog"));
        Directory.CreateDirectory(Path.Combine(dest,"用户数据"));
        var names=new[]{"HeyueGalToolbox.exe","卸载工具.exe","LICENSE.txt",@"catalog\gamecenter.zip",@"catalog\translation.zip",@"catalog\modules.json",@"catalog\modules.json.sig"};
        var extra=new[]{"keep.txt",@"logs\keep.txt",@"用户数据\keep.txt",@"catalog\keep.txt"};
        foreach(var file in names.Concat(extra)) File.WriteAllBytes(Path.Combine(dest,file),a);
        var list=Path.Combine(dest,"appfiles.txt");
        File.WriteAllLines(list,names.Select(n=>Convert.ToHexString(SHA256.HashData(a))+"  "+n));
        var original=OwnedFiles.Read(dest);
        File.WriteAllBytes(Path.Combine(dest,"LICENSE.txt"),b);
        var kept=OwnedFiles.Remove(dest,original);
        check(extra.All(n=>File.ReadAllBytes(Path.Combine(dest,n)).SequenceEqual(a)) &&
              !File.Exists(Path.Combine(dest,names[0])) && kept.SequenceEqual(new[]{"LICENSE.txt"}) &&
              File.ReadAllBytes(Path.Combine(dest,"LICENSE.txt")).SequenceEqual(b), "uninstall keeps modified, logs, data and unlisted files");
        File.AppendAllText(list,Convert.ToHexString(SHA256.HashData(a))+"  keep.txt");
        try { OwnedFiles.Remove(dest,original);check(false,"invalid list"); }
        catch (InvalidDataException) { check(File.Exists(Path.Combine(dest,"keep.txt")),"uninstall rejects changed list"); }
    }

    private sealed class CancelStream(byte[] bytes, CancellationTokenSource cts) : MemoryStream(bytes)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = base.Read(buffer,offset,count);
            cts.Cancel();
            return n;
        }
    }
}
