# Fetches the third-party binaries this project needs into .\vendor (gitignored).
#
#   .\tools\fetch-vendor.ps1            # scrcpy-server + adb
#   .\tools\fetch-vendor.ps1 -SkipAdb   # scrcpy-server only
#
# scrcpy-server version is pinned to match Porthole upstream; do not bump without
# re-checking docs/protocol-notes.md.

[CmdletBinding()]
param(
    [string]$ScrcpyVersion = '5.0.1',
    [switch]$SkipAdb,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$vendor = Join-Path $root 'vendor'
New-Item -ItemType Directory -Force -Path $vendor | Out-Null

function Get-Curl {
    $c = Get-Command curl.exe -ErrorAction SilentlyContinue
    if (-not $c) { throw 'curl.exe not found (Windows 10 1803+ ships it)' }
    return $c.Source
}

$curl = Get-Curl

# --- scrcpy-server -----------------------------------------------------------
$jar = Join-Path $vendor 'scrcpy-server.jar'
$expected = '764eb6f79811d5211fe9df341120882ba9994c7a61b897d7bf3fb662e53bc536'

if ($Force -or -not (Test-Path $jar)) {
    $url = "https://github.com/Genymobile/scrcpy/releases/download/v$ScrcpyVersion/scrcpy-server-v$ScrcpyVersion"
    Write-Host "downloading scrcpy-server $ScrcpyVersion ..."
    & $curl -fsSL --retry 3 --max-time 300 -o $jar $url
    if ($LASTEXITCODE -ne 0) { throw "download failed: $url" }
}

$hash = (Get-FileHash $jar -Algorithm SHA256).Hash.ToLower()
if ($ScrcpyVersion -eq '5.0.1' -and $hash -ne $expected) {
    throw "sha256 mismatch for scrcpy-server.jar`n  expected $expected`n  actual   $hash"
}
Write-Host ("scrcpy-server.jar  {0:N1} KB  sha256={1}" -f ((Get-Item $jar).Length / 1KB), $hash)

# --- platform-tools (adb) ----------------------------------------------------
if (-not $SkipAdb) {
    $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("platform-tools-" + [guid]::NewGuid().ToString('N'))
    $zip = "$tmp.zip"
    New-Item -ItemType Directory -Force -Path $tmp | Out-Null

    $need = @('adb.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll') |
        Where-Object { $Force -or -not (Test-Path (Join-Path $vendor $_)) }

    if ($need.Count -gt 0) {
        Write-Host 'downloading platform-tools ...'
        & $curl -fsSL --retry 3 --max-time 600 -o $zip 'https://dl.google.com/android/repository/platform-tools-latest-windows.zip'
        if ($LASTEXITCODE -ne 0) { throw 'platform-tools download failed' }

        tar.exe -xf $zip -C $tmp
        foreach ($f in @('adb.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll')) {
            $src = Join-Path $tmp "platform-tools\$f"
            if (-not (Test-Path $src)) { throw "missing $f in platform-tools archive" }
            Copy-Item $src (Join-Path $vendor $f) -Force
        }
        Remove-Item $zip, $tmp -Recurse -Force -ErrorAction SilentlyContinue
    }

    foreach ($f in @('adb.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll')) {
        $p = Join-Path $vendor $f
        Write-Host ("{0,-16} {1:N1} KB" -f $f, ((Get-Item $p).Length / 1KB))
    }

    $ver = & (Join-Path $vendor 'adb.exe') version 2>&1 | Select-Object -First 1
    Write-Host $ver
}

Write-Host "vendor ready: $vendor"
