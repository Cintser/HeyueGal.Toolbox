using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HeyueGal.Toolbox.Services;

// Portable convenience storage. Moving both files transfers access to the saved entries.
internal sealed class SavedPasswords(string folder)
{
    private readonly object gate=new();
    private string KeyFile=>Path.Combine(folder,"passwords.key");
    private string DataFile=>Path.Combine(folder,"passwords.dat");
    private int epoch;
    internal int Epoch { get {lock(gate)return epoch;} }

    internal static string Identity(string path,string layer,int node)
    {
        var file=new FileInfo(path);
        var id=string.Join("\n",file.FullName.ToUpperInvariant(),file.Length,file.LastWriteTimeUtc.Ticks,layer,node);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
    }

    private Dictionary<string,string> Load()
    {
        if(!File.Exists(DataFile)) return new();
        if(new FileInfo(DataFile).Length>4*1024*1024) throw new InvalidDataException();
        var encrypted=File.ReadAllBytes(DataFile);
        if(encrypted.Length<29)throw new InvalidDataException();
        var json=new byte[encrypted.Length-28];
        try
        {
            using var aes=new AesGcm(File.ReadAllBytes(KeyFile),16);
            aes.Decrypt(encrypted.AsSpan(0,12),encrypted.AsSpan(28),encrypted.AsSpan(12,16),json);
            return JsonSerializer.Deserialize<Dictionary<string,string>>(json) ?? throw new InvalidDataException();
        }
        finally { CryptographicOperations.ZeroMemory(json); }
    }

    internal string Find(string id)
    {
        lock(gate)return Load().GetValueOrDefault(id);
    }

    internal bool Save(Dictionary<string,string> entries,int started)
    {
        lock(gate)
        {
            if(started!=epoch || entries.Count==0)return false;
            Directory.CreateDirectory(folder);
            var existing=Load();
            foreach(var pair in entries) existing[pair.Key]=pair.Value;
            var plain=JsonSerializer.SerializeToUtf8Bytes(existing);
            var temp=DataFile+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                if(plain.Length>4*1024*1024-28)throw new IOException("密码记录过多");
                if(!File.Exists(KeyFile)){
                    using var created=File.Open(KeyFile,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                    created.Write(RandomNumberGenerator.GetBytes(32));
                    created.Flush(true);
                }
                using var aes=new AesGcm(File.ReadAllBytes(KeyFile),16);
                var encrypted=new byte[plain.Length+28];
                RandomNumberGenerator.Fill(encrypted.AsSpan(0,12));
                aes.Encrypt(encrypted.AsSpan(0,12),plain,encrypted.AsSpan(28),encrypted.AsSpan(12,16));
                File.WriteAllBytes(temp,encrypted);
                File.Move(temp,DataFile,true);
                return true;
            }
            finally { CryptographicOperations.ZeroMemory(plain); if(File.Exists(temp))File.Delete(temp); }
        }
    }

    internal void Clear()
    {
        lock(gate)
        {
            epoch++;
            File.Delete(DataFile);
            File.Delete(KeyFile);
        }
    }
}
