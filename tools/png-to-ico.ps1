# Converts a single square PNG into a multi-size Windows .ico.
#
#   .\tools\png-to-ico.ps1 -Source C:\path\art.png -Destination assets\app.ico
#
# Unlike most online converters this keeps alpha, uses high-quality resampling per size
# (a 2048px source downscaled straight to 16px turns to mush), and writes PNG-compressed
# entries, which Vista and later accept.

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Source,
    [string]$Destination = (Join-Path (Split-Path -Parent $PSScriptRoot) 'assets\app.ico'),
    [int[]]$Sizes = @(16, 24, 32, 48, 64, 128, 256),
    [switch]$Flatten,
    [string]$Background = '#16171C',
    [double]$Padding = 0.06
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

if (-not (Test-Path $Source)) { throw "source not found: $Source" }

$src = [System.Drawing.Bitmap]::FromFile((Resolve-Path $Source))
try {
    if ($src.Width -ne $src.Height) {
        throw "source must be square, got $($src.Width)x$($src.Height)"
    }

    $bgColor = [System.Drawing.ColorTranslator]::FromHtml($Background)
    $pngs = @()

    foreach ($size in $Sizes) {
        $bmp = New-Object System.Drawing.Bitmap $size, $size
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
        $g.Clear([System.Drawing.Color]::Transparent)

        $inset = [int][Math]::Round($size * $Padding)
        $target = $size - 2 * $inset

        if ($Flatten) {
            # Optional: draw a solid rounded backdrop first (for art without its own plate).
            $radius = [Math]::Round($size * 0.22)
            $path = New-Object System.Drawing.Drawing2D.GraphicsPath
            $d = $radius * 2
            $path.AddArc(0, 0, $d, $d, 180, 90)
            $path.AddArc($size - $d, 0, $d, $d, 270, 90)
            $path.AddArc($size - $d, $size - $d, $d, $d, 0, 90)
            $path.AddArc(0, $size - $d, $d, $d, 90, 90)
            $path.CloseFigure()
            $brush = New-Object System.Drawing.SolidBrush $bgColor
            $g.FillPath($brush, $path)
            $brush.Dispose()
            $path.Dispose()
        }

        $destRect = New-Object System.Drawing.Rectangle $inset, $inset, $target, $target
        $srcRect = New-Object System.Drawing.Rectangle 0, 0, $src.Width, $src.Height
        $g.DrawImage($src, $destRect, $srcRect, [System.Drawing.GraphicsUnit]::Pixel)
        $g.Dispose()

        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $pngs += , $ms.ToArray()
        $bmp.Dispose()
        $ms.Dispose()
    }
}
finally {
    $src.Dispose()
}

$dir = Split-Path -Parent $Destination
if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }

$fs = [System.IO.File]::Create($Destination)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([UInt16]0)
$bw.Write([UInt16]1)
$bw.Write([UInt16]$Sizes.Count)

$offset = 6 + 16 * $Sizes.Count
for ($i = 0; $i -lt $Sizes.Count; $i++) {
    $s = $Sizes[$i]
    $data = $pngs[$i]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([Byte]$dim)
    $bw.Write([Byte]$dim)
    $bw.Write([Byte]0)
    $bw.Write([Byte]0)
    $bw.Write([UInt16]1)
    $bw.Write([UInt16]32)
    $bw.Write([UInt32]$data.Length)
    $bw.Write([UInt32]$offset)
    $offset += $data.Length
}

foreach ($data in $pngs) { $bw.Write($data) }
$bw.Flush(); $bw.Dispose(); $fs.Dispose()

Write-Host ("wrote {0}  ({1:N1} KB, sizes {2})" -f $Destination, ((Get-Item $Destination).Length / 1KB), ($Sizes -join ', '))
