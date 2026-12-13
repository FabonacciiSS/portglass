# Builds and launches the Avalonia app.
#
#   .\tools\run-app.ps1
#
# Why this exists: if the .NET SDK lives in tools\dotnet\sdk instead of the default
# C:\Program Files\dotnet, the generated apphost (PortholeWin.exe) cannot locate the runtime
# and dies with "You must install .NET to run this application". Setting DOTNET_ROOT fixes it
# without touching the machine-wide environment.

[CmdletBinding()]
param(
    [switch]$NoBuild,
    [string]$Snapshot
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

$localSdk = Join-Path $root 'tools\dotnet\sdk'
if (Test-Path (Join-Path $localSdk 'dotnet.exe')) {
    $env:DOTNET_ROOT = $localSdk
    $env:PATH = "$localSdk;$env:PATH"
}

$project = Join-Path $root 'src\PortholeWin.App\PortholeWin.App.csproj'
$exe = Join-Path $root 'src\PortholeWin.App\bin\Debug\net8.0\PortholeWin.exe'

if (-not $NoBuild) {
    & dotnet build $project --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'build failed' }
}

if (-not (Test-Path $exe)) { throw "not built: $exe" }

if ($Snapshot) {
    $env:PORTHOLE_SNAPSHOT = [System.IO.Path]::GetFullPath($Snapshot)
    Write-Host "snapshot will be written to $env:PORTHOLE_SNAPSHOT"
}

Write-Host 'launching PortholeWin ...'
Start-Process -FilePath $exe -WorkingDirectory $root
