# Builds the downloadable Windows build.
#
#   .\tools\publish.ps1            # single-file Portglass.exe (bundled runtime assets)
#   .\tools\publish.ps1 -Folder    # folder build + zip (for debugging the layout)
#
# Single-file output: publish\Portglass.exe
#
# The exe carries adb, scrcpy-server.jar and the FFmpeg DLLs as embedded resources and
# unpacks them to %LOCALAPPDATA%\Portglass\runtime on first launch, so nothing has to sit
# next to it.

[CmdletBinding()]
param(
    [switch]$Folder,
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
$publishRoot = Join-Path $root 'publish'

if ($Folder) {
    $outDir = Join-Path $publishRoot 'folder'
    Write-Host 'publishing folder build ...'
    & dotnet publish $project -c Release -r $Runtime --self-contained true `
        -p:DebugType=none -p:BundleRuntime=false -o $outDir --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'publish failed' }

    $vendorOut = Join-Path $outDir 'vendor'
    New-Item -ItemType Directory -Force -Path $vendorOut | Out-Null
    foreach ($name in @('adb.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll', 'scrcpy-server.jar')) {
        $src = Join-Path $root "vendor\$name"
        if (-not (Test-Path $src)) { throw "missing vendor\$name - run tools/fetch-vendor.ps1" }
        Copy-Item $src $vendorOut -Force
    }

    $ffmpegSrc = Join-Path $root 'vendor\ffmpeg\bin'
    $ffmpegOut = Join-Path $vendorOut 'ffmpeg\bin'
    New-Item -ItemType Directory -Force -Path $ffmpegOut | Out-Null
    Get-ChildItem $ffmpegSrc -Filter '*.dll' |
        Where-Object { $_.Name -notmatch '^av(format|filter|device)-' } |
        ForEach-Object { Copy-Item $_.FullName $ffmpegOut -Force }

    $zipPath = Join-Path $publishRoot "Portglass-$Runtime.zip"
    Remove-Item $zipPath -ErrorAction SilentlyContinue
    Compress-Archive -Path (Join-Path $outDir '*') -DestinationPath $zipPath -CompressionLevel Optimal

    $size = (Get-ChildItem $outDir -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
    Write-Host ("folder   {0}  ({1:N0} MB)" -f $outDir, $size)
    Write-Host ("zip      {0}  ({1:N0} MB)" -f $zipPath, ((Get-Item $zipPath).Length / 1MB))
    return
}

$tmp = Join-Path $publishRoot 'single'
Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue

Write-Host 'publishing single file (bundling adb, scrcpy-server, FFmpeg) ...'
& dotnet publish $project -c Release -r $Runtime --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:BundleRuntime=true `
    -p:DebugType=none `
    -o $tmp --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'publish failed' }

$built = Join-Path $tmp 'Portglass.exe'
if (-not (Test-Path $built)) { throw "no Portglass.exe in $tmp" }

$final = Join-Path $publishRoot 'Portglass.exe'
New-Item -ItemType Directory -Force -Path $publishRoot | Out-Null
Move-Item $built $final -Force
Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue

Write-Host ("exe      {0}  ({1:N1} MB)" -f $final, ((Get-Item $final).Length / 1MB))
