// node tests/Check-Audit.cjs <original audit folder> <folder with CLI outputs files, extra, vol>
const fs=require("fs"), path=require("path"), crypto=require("crypto"), assert=require("assert/strict");
const [audit,result]=process.argv.slice(2);
const read=(...parts)=>fs.readFileSync(path.join(...parts));
const hash=b=>crypto.createHash("sha256").update(b).digest("hex");
const sample=Buffer.from("sample-123"), one=read(audit,"matrix/files/store.zip");
const big=Buffer.alloc(67108864);
for(let i=0;i<big.length;i++)big[i]=i&255;
let cases=0, files=0;
function list(folder,sub=""){
  const all=[];
  for(const item of fs.readdirSync(path.join(folder,sub),{withFileTypes:true})){
    assert(!item.name.startsWith(".heyue-"));
    const key=sub+item.name;
    if(item.isDirectory())all.push(...list(folder,key+"/"));else all.push(key);
  }
  return all.sort();
}
function batch(folder, tests){
 const root=path.join(result,folder), report=read(root,"_cli_result.txt").toString("utf8").replace(/^\ufeff/,"");
 let ok=0;
 assert.deepEqual(fs.readdirSync(root).sort(),["_cli_result.txt",...Object.keys(tests).map(x=>x+"_out")].sort());
 for(const [name,contents] of Object.entries(tests)){
   const out=path.join(root,name+"_out"), status=contents?"done":"failed";
   assert(report.includes("["+status+"] "+name+" | "),name);
   assert.deepEqual(list(out),Object.keys(contents||{}).sort(),name);
   for(const [file,data] of Object.entries(contents||{})){
     assert.equal(hash(read(out,file)),hash(data),name+"/"+file);
     files++;
   }
   if(contents)ok++;
   cases++;
   console.log("PASS",name,status);
 }
 const total=Object.keys(tests).length;
 assert(report.includes("SUMMARY ok="+ok+" fail="+(total-ok)+" total="+total));
}
const txt={"file.txt":sample}, twins=read(audit,"matrix/files/twins.zip");
const offset=twins.indexOf(Buffer.from("PK\x03\x04"),twins.indexOf(Buffer.from("b/item.zip"))+10);
assert(offset>0);
const two=twins.subarray(offset,offset+one.length);
batch("files",{
 "broken.gz":null,"crc.zip":null,"deflate.zip":{"中文 目录/[测试]+# &.txt":sample},"force64.zip":txt,
 "inner.zip":{"dir/item.zip":one,"dir/item_unpacked/file.txt":sample},"large.zip":{"large.bin":big},
 "pic.png":txt,"plain.7z":txt,"plain.gz":{plain:sample},"plain.lz4":{plain:sample},"rename.dat":txt,
 "short.zip":null,"store.zip":txt,"test.tar":txt,"test.tar.gz":{"test.tar":read(audit,"matrix/files/test.tar"),"test.tar_unpacked/file.txt":sample},
 "text.txt":null,"twins.zip":{"a/item.zip":one,"b/item.zip":two,"a/item_unpacked/file.txt":sample,"b/item_unpacked/file.txt":Buffer.from("sample-456")},
 "two.bin":null,"zero.bin":null
});
batch("extra",{"empty.zip":{},"intact.gz":{intact:require("zlib").gunzipSync(read(audit,"extra/intact.gz"))},
 "layer.zip":{"item.zip":one,"item_unpacked/file.txt":Buffer.from("saved-parent"),"item_unpacked (1)/file.txt":sample},
 "many.zip":null,"partial.gz":null,"synthetic.ole":txt});
batch("vol",{"parts.zip.001":txt});
console.log("PASS",cases,"tasks",files,"output hashes");
