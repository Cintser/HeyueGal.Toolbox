using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HeyueGal.Toolbox.Services;

string root = args.Single();
string catalog = Directory.CreateDirectory(Path.Combine(root, "catalog")).FullName;
var modules = new JsonObject();
string Hash(string path)
{
    using var stream = File.OpenRead(path);
    return Convert.ToHexString(SHA256.HashData(stream));
}
foreach (var id in new[] { "gamecenter", "translation" })
{
    var dir = Path.Combine(root, id);
    var entry = JsonNode.Parse(File.ReadAllText(Path.Combine(dir,"module.json"))).AsObject();
    if ((string)entry["id"] != id || (string)entry["entry"] != id + ".exe") throw new InvalidDataException("Module identity");
    var manifest = entry.DeepClone().AsObject();
    var files = new JsonArray();
    var zipPath = Path.Combine(catalog, id + ".zip");
    using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
    {
        foreach (var path in new[]{id + ".exe","web/app.js","web/index.html","web/bridge.js","web/module.css"})
        {
            var src = Path.Combine(dir, path);
            files.Add(new JsonObject { ["path"]=path, ["size"]=new FileInfo(src).Length, ["sha256"]=Hash(src) });
            zip.CreateEntryFromFile(src, path, CompressionLevel.NoCompression);
        }
        manifest["files"] = files;
        using var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open(), new UTF8Encoding(false));
        writer.Write(manifest.ToJsonString());
    }
    var parsed = ModuleManifestParser.Parse(manifest.ToJsonString(), out var err);
    if (parsed == null || ModuleManifestParser.ReconcileWithZip(zipPath, dir, parsed) != "")
        throw new InvalidDataException("Module payload mismatch " + err);
    entry["url"] = id + ".zip";
    entry["size"] = new FileInfo(zipPath).Length;
    entry["sha256"] = Hash(zipPath);
    entry["manifestSha256"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(manifest.ToJsonString())));
    entry["channel"] = "stable";
    modules[id] = entry;
}
var payload = new JsonObject { ["schema"]=1, ["modules"]=modules }.ToJsonString();
// Offline candidate. No author key is inferred or installed. Private material never leaves this process.
using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
byte[] bytes = Encoding.UTF8.GetBytes(payload);
var signature = key.SignData(bytes, HashAlgorithmName.SHA256);
using var verifier = ECDsa.Create();
verifier.ImportFromPem(key.ExportSubjectPublicKeyInfoPem());
if (!verifier.VerifyData(bytes, signature, HashAlgorithmName.SHA256)) throw new InvalidDataException("Invalid signature");
File.WriteAllBytes(Path.Combine(catalog,"modules.json"), bytes);
File.WriteAllText(Path.Combine(catalog,"modules.json.sig"), JsonSerializer.Serialize(new {alg="ES256", keyId="hy-offline-1",value=Convert.ToBase64String(signature)}));
File.WriteAllText(Path.Combine(catalog,"public.pem"), key.ExportSubjectPublicKeyInfoPem());
