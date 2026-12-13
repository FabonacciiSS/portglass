# Downloads the FFmpeg shared libraries Portglass needs and nothing else.
#
#   .\tools\fetch-ffmpeg.ps1
#   .\tools\fetch-ffmpeg.ps1 -Version 8.1 -Force
#
# Only avcodec / avutil / swscale / swresample are copied into vendor\ffmpeg\bin.
# avformat, avfilter and avdevice are skipped: the probe and the app never touch them, and
# avformat alone is ~19 MB. swresample must stay even though we do not call it directly -
# the shared avcodec build links against it, and removing it makes every decoder call fail
# with a bare NotSupportedException.

[CmdletBinding()]
param(
    [string]$Version = '8.1',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dest = Join-Path $root 'vendor\ffmpeg\bin'
New-Item -ItemType Directory -Force -Path $dest | Out-Null

$keep = @('avcodec-*.dll', 'avutil-*.dll', 'swscale-*.dll', 'swresample-*.dll')
$skip = @('avformat-*.dll', 'avfilter-*.dll', 'avdevice-*.dll')

$existing = @(Get-ChildItem $dest -Filter '*.dll' -ErrorAction SilentlyContinue)
if (-not $Force -and $existing.Count -ge 4) {
    Write-Host "already present: $($existing.Count) DLLs in $dest (use -Force to refetch)"
    exit 0
}

$name = "ffmpeg-n$Version-latest-win64-lgpl-shared-$Version.zip"
$url = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/$name"

$tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("ffmpeg-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
$zip = "$tmp.zip"

try {
    Write-Host "downloading $name ..."
    & curl.exe -L --retry 3 --retry-delay 3 --max-time 1800 -o $zip $url
    if ($LASTEXITCODE -ne 0) { throw "download failed: $url" }

    Write-Host 'extracting ...'
    tar.exe -xf $zip -C $tmp
    if ($LASTEXITCODE -ne 0) { throw 'tar extraction failed' }

    $bin = Get-ChildItem $tmp -Recurse -Directory -Filter bin | Select-Object -First 1
    if (-not $bin) { throw 'no bin/ directory in the archive' }

    Get-ChildItem $bin.FullName -Filter '*.dll' | ForEach-Object {
        $wanted = $false
        foreach ($pattern in $keep) { if ($_.Name -like $pattern) { $wanted = $true } }
        foreach ($pattern in $skip) { if ($_.Name -like $pattern) { $wanted = $false } }
        if ($wanted) { Copy-Item $_.FullName $dest -Force }
    }
}
finally {
    Remove-Item $zip -Force -ErrorAction SilentlyContinue
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
}

$copied = Get-ChildItem $dest -Filter '*.dll'
if ($copied.Count -eq 0) { throw 'nothing copied - check the release asset name' }

$total = ($copied | Measure-Object Length -Sum).Sum / 1MB
$copied | Sort-Object Name | ForEach-Object {
    Write-Host ("{0,-18} {1,6:N1} MB" -f $_.Name, ($_.Length / 1MB))
}
Write-Host ("total              {0,6:N1} MB" -f $total)
