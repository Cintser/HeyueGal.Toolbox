param([Parameter(Mandatory)][string]$Source,[Parameter(Mandatory)][string]$Output)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$src=(Resolve-Path -LiteralPath $Source).Path
$version=(Get-Item -LiteralPath "$src\HeyueGalToolbox.exe").VersionInfo.ProductVersion.Split('+')[0]
if ($version -notmatch '^\d+\.\d+\.\d+$'){throw "无效的版本号"}
$names=@('HeyueGalToolbox.exe','卸载工具.exe','LICENSE.txt','catalog\gamecenter.zip','catalog\translation.zip','catalog\modules.json','catalog\modules.json.sig')
$rows=Get-Content -LiteralPath "$src\appfiles.txt" -Encoding UTF8
if($rows.Count -ne $names.Count){throw "程序清单不完整"}
foreach($file in $names){
    $digest=(Get-FileHash -LiteralPath (Join-Path $src $file) -Algorithm SHA256).Hash
    if("$digest  $file" -notin $rows){throw "文件内容与清单不一致 $file"}
}
$dest=[IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($Output)).FullName
$name="HeyueGalToolbox-v$version-win-x64.zip"
$zip=Join-Path $dest $name
if((Test-Path -LiteralPath $zip) -or (Test-Path -LiteralPath "$zip.sha256")){throw "同名发行文件已存在"}
$archive=[IO.Compression.ZipFile]::Open($zip,[IO.Compression.ZipArchiveMode]::Create)
try{
    foreach($item in ($names+@('appfiles.txt'))){
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,(Join-Path $src $item),$item.Replace('\','/'),[IO.Compression.CompressionLevel]::NoCompression) | Out-Null
    }
}finally{$archive.Dispose()}
$sha=(Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$zip.sha256","$sha  $name"+[Environment]::NewLine,[Text.Encoding]::ASCII)
Write-Output "$name  $sha"
