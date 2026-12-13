# Produces a self-contained Windows build that runs without .NET installed.
#
#   .\tools\publish.ps1              # publish + copy vendor assets
#   .\tools\publish.ps1 -Zip         # also produce publish\Portglass-win-x64.zip
#
# Output: publish\Portglass\Portglass.exe
#
# The vendor folder must sit next to the exe: AdbClient and FfmpegRuntime walk up from
# AppContext.BaseDirectory looking for vendor\adb.exe, vendor\scrcpy-server.jar and
# vendor\ffmpeg\bin, so the published layout mirrors the repo layout.

[CmdletBinding()]
param(
    [switch]$Zip,
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

$localSdk = Join-Path $root 'tools\dotnet\sdk'
if (Test-Path (Join-Path $localSdk 'dotnet.exe')) {
    $env:DOTNET_ROOT = $localSdk
    $env:PATH = "$localSdk;$env:PATH"
}

$project = Join-Path $root 'src\Portglass.App\Portglass.App.csproj'
$outDir = Join-Path $root "publish\Portglass"

Write-Host 'publishing (self-contained) ...'
& dotnet publish $project `
    -c Release `
    -r $Runtime `
    --self-contained true `
    -p:DebugType=none `
    -p:GenerateDocumentationFile=false `
    -o $outDir `
    --nologo -v q

if ($LASTEXITCODE -ne 0) { throw 'publish failed' }

Write-Host 'copying vendor assets ...'
$vendorOut = Join-Path $outDir 'vendor'
New-Item -ItemType Directory -Force -Path $vendorOut | Out-Null

$vendor = Join-Path $root 'vendor'
foreach ($name in @('adb.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll', 'scrcpy-server.jar')) {
    $src = Join-Path $vendor $name
    if (-not (Test-Path $src)) { throw "missing vendor/$name - run tools/fetch-vendor.ps1" }
    Copy-Item $src $vendorOut -Force
}

$ffmpegSrc = Join-Path $vendor 'ffmpeg\bin'
if (-not (Test-Path $ffmpegSrc)) { throw 'missing vendor\ffmpeg\bin - run tools\fetch-ffmpeg.ps1' }
$ffmpegOut = Join-Path $vendorOut 'ffmpeg\bin'
New-Item -ItemType Directory -Force -Path $ffmpegOut | Out-Null

# Only the libraries the app actually loads. avformat/avfilter/avdevice are unused and
# avformat alone is ~19 MB; swresample must stay because the shared avcodec links against it.
Get-ChildItem $ffmpegSrc -Filter '*.dll' |
    Where-Object { $_.Name -notmatch '^av(format|filter|device)-' } |
    ForEach-Object { Copy-Item $_.FullName $ffmpegOut -Force }

$exe = Join-Path $outDir 'Portglass.exe'
if (-not (Test-Path $exe)) { throw "publish produced no exe at $exe" }

$size = (Get-ChildItem $outDir -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
Write-Host ("published   {0}" -f $exe)
Write-Host ("size        {0:N0} MB" -f $size)

if ($Zip) {
    $zipPath = Join-Path $root "publish\Portglass-$Runtime.zip"
    Remove-Item $zipPath -ErrorAction SilentlyContinue
    Compress-Archive -Path (Join-Path $outDir '*') -DestinationPath $zipPath -CompressionLevel Optimal
    Write-Host ("zip         {0}  ({1:N0} MB)" -f $zipPath, ((Get-Item $zipPath).Length / 1MB))
}
