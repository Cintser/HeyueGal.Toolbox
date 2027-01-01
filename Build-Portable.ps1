param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
$dest = [IO.Path]::GetFullPath($Destination)
if (Test-Path -LiteralPath $dest) { throw "请指定全新输出目录" }
$build = Join-Path ([IO.Path]::GetDirectoryName($dest)) ("build-" + [guid]::NewGuid().ToString('N'))
$stage = Join-Path $build 'ready'
$catalog = Join-Path $build 'catalog'
$opts = @('-c','Release','-r','win-x64','--self-contained','true','-p:PublishSingleFile=true','-p:EnableCompressionInSingleFile=true','-p:IncludeNativeLibrariesForSelfExtract=true','-p:DebugSymbols=false','-p:DebugType=none','--disable-build-servers')
$common = @()
if ($env:HEYUE_LOCAL_NUGET) { $common = @("-p:RestoreSources=$env:HEYUE_LOCAL_NUGET", '-p:NuGetAudit=false') }
function Invoke-BuildDotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw '编译失败，未交付' }
}
Push-Location $PSScriptRoot
try {
    foreach ($module in 'GameCenter','Translation') {
        Invoke-BuildDotnet publish "src/modules/$module" @opts @common -o "$build\$module"
    }
    Invoke-BuildDotnet build packaging @common -c Release -o "$build\builder" --disable-build-servers
    Invoke-BuildDotnet "$build\builder\OfflineCatalog.dll" $build
    Invoke-BuildDotnet publish src/HeyueGalUninstall @opts @common -o "$build\uninstall"
    Copy-Item "$build\uninstall\卸载工具.exe" $catalog
    Invoke-BuildDotnet publish src/HeyueGal.Toolbox @opts @common "-p:OfflineCatalog=$catalog" -o $stage
    $expected = @('HeyueGalToolbox.exe','卸载工具.exe','LICENSE.txt','catalog\gamecenter.zip','catalog\translation.zip','catalog\modules.json','catalog\modules.json.sig')
    $rows = foreach ($name in $expected) {
        $file = Get-Item -LiteralPath (Join-Path $stage $name)
        if ($file.Length -le 0) { throw "缺少文件 $name" }
        (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash + '  ' + $name
    }
    $rows | Set-Content "$stage\appfiles.txt" -Encoding UTF8
    if ((Get-ChildItem -LiteralPath $stage -Recurse -File).Count -ne $expected.Count+1) { throw "发布目录含未登记的文件" }
    [IO.Directory]::Move($stage,$dest)
    Write-Output "离线包已生成 $dest"
} finally { Pop-Location }
