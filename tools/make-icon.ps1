# Generates assets/app.ico (multi-size) and assets/icon-256.png.
#
# Design (rebuilt from the user's Win-Andiod concept, not copied bitmap):
#   black disc -> white inner disc (annulus) -> 8 white dots on the band ->
#   black phone -> white screen -> black ring on the screen (the "porthole")
#
# Why code instead of downscaling the source PNG:
#   * the 8 dots are ~0.055 of the canvas, i.e. <1px at 16px, so they turn to grey mush
#   * the screen ring stroke goes sub-pixel below 32px
# So small sizes get a simplified drawing (no dots, no ring) instead of a blurry full one.

[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$assets = Join-Path $root 'assets'
New-Item -ItemType Directory -Force -Path $assets | Out-Null

$ink = [System.Drawing.Color]::FromArgb(255, 5, 6, 10)       # near-pure black
$paper = [System.Drawing.Color]::FromArgb(255, 255, 255, 255)

function New-RoundedPath([double]$x, [double]$y, [double]$w, [double]$h, [double]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $r = [Math]::Min($r, [Math]::Min($w, $h) / 2)
    $d = $r * 2
    if ($d -le 0.01) {
        $path.AddRectangle([System.Drawing.RectangleF]::new([float]$x, [float]$y, [float]$w, [float]$h))
        return $path
    }
    $path.AddArc([float]$x, [float]$y, [float]$d, [float]$d, 180, 90)
    $path.AddArc([float]($x + $w - $d), [float]$y, [float]$d, [float]$d, 270, 90)
    $path.AddArc([float]($x + $w - $d), [float]($y + $h - $d), [float]$d, [float]$d, 0, 90)
    $path.AddArc([float]$x, [float]($y + $h - $d), [float]$d, [float]$d, 90, 90)
    $path.CloseFigure()
    return $path
}

function Fill-Circle($g, [double]$cx, [double]$cy, [double]$r, $color) {
    $brush = New-Object System.Drawing.SolidBrush $color
    $g.FillEllipse($brush, [float]($cx - $r), [float]($cy - $r), [float]($r * 2), [float]($r * 2))
    $brush.Dispose()
}

function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $k = $size / 256.0
    $cx = 128 * $k
    $cy = 128 * $k

    # Below ~32px the dots and the screen ring cannot survive; drop them and thicken what
    # remains so the silhouette still reads at 16px in the taskbar.
    $detailed = $size -ge 32
    $insetScale = if ($size -le 24) { 1.0 } else { 0.94 }

    $outerR = 128 * $insetScale * $k
    $innerR = 96 * $insetScale * $k

    Fill-Circle $g $cx $cy $outerR $ink
    Fill-Circle $g $cx $cy $innerR $paper

    if ($detailed) {
        # Dots sit on the centreline of the band: (outerR + innerR) / 2, so the black margin
        # outside and inside each dot is the same.
        $dotR = 7.0 * $insetScale * $k
        $dotOrbit = ($outerR + $innerR) / 2
        for ($i = 0; $i -lt 8; $i++) {
            $angle = $i * [Math]::PI / 4
            $dx = $cx + $dotOrbit * [Math]::Cos($angle)
            $dy = $cy + $dotOrbit * [Math]::Sin($angle)
            Fill-Circle $g $dx $dy $dotR $paper
        }
    }

    # phone body
    $phoneW = 92 * $insetScale * $k
    $phoneH = 140 * $insetScale * $k
    $phoneX = $cx - $phoneW / 2
    $phoneY = $cy - $phoneH / 2
    $phonePath = New-RoundedPath $phoneX $phoneY $phoneW $phoneH (14 * $insetScale * $k)
    $brush = New-Object System.Drawing.SolidBrush $ink
    $g.FillPath($brush, $phonePath)
    $brush.Dispose()

    # screen
    $screenW = 72 * $insetScale * $k
    $screenH = 108 * $insetScale * $k
    $screenX = $cx - $screenW / 2
    $screenY = $cy - $screenH / 2
    $screenPath = New-RoundedPath $screenX $screenY $screenW $screenH ([Math]::Max(0.5, 4 * $insetScale * $k))
    $brush = New-Object System.Drawing.SolidBrush $paper
    $g.FillPath($brush, $screenPath)
    $brush.Dispose()

    if ($detailed) {
        # Ring: 29 is the OUTER radius, so the stroke has to be drawn inside it. Without
        # this the ring's outer edge reaches the screen edge and the white margin vanishes.
        $ringOuter = 29 * $insetScale * $k
        $stroke = [Math]::Max(1.2, 9 * $insetScale * $k)
        $ringR = $ringOuter - $stroke / 2
        $pen = New-Object System.Drawing.Pen $ink, ([float]$stroke)
        $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
        $g.DrawEllipse($pen, [float]($cx - $ringR), [float]($cy - $ringR), [float]($ringR * 2), [float]($ringR * 2))
        $pen.Dispose()
    }

    $g.Dispose()
    $phonePath.Dispose()
    $screenPath.Dispose()
    return $bmp
}

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$pngs = @()
foreach ($s in $sizes) {
    $bmp = New-IconBitmap $s
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += , $ms.ToArray()
    if ($s -eq 256) {
        $bmp.Save((Join-Path $assets 'icon-256.png'), [System.Drawing.Imaging.ImageFormat]::Png)
    }
    if ($s -eq 32) {
        $bmp.Save((Join-Path $assets 'icon-32.png'), [System.Drawing.Imaging.ImageFormat]::Png)
    }
    $bmp.Dispose(); $ms.Dispose()
}

# MSIX wants specific logo sizes; render them from the same drawing code.
$msixDir = Join-Path $assets 'msix'
New-Item -ItemType Directory -Force -Path $msixDir | Out-Null
$msixAssets = @{
    'Square44x44Logo.png'   = 44
    'Square150x150Logo.png' = 150
    'StoreLogo.png'         = 50
}
foreach ($name in $msixAssets.Keys) {
    $bmp = New-IconBitmap $msixAssets[$name]
    $bmp.Save((Join-Path $msixDir $name), [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

$icoPath = Join-Path $assets 'app.ico'
$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)

$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $data = $pngs[$i]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([Byte]$dim); $bw.Write([Byte]$dim)
    $bw.Write([Byte]0); $bw.Write([Byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$data.Length); $bw.Write([UInt32]$offset)
    $offset += $data.Length
}
foreach ($data in $pngs) { $bw.Write($data) }
$bw.Flush(); $bw.Dispose(); $fs.Dispose()

Write-Host ("app.ico   {0:N1} KB  ({1} sizes)" -f ((Get-Item $icoPath).Length / 1KB), $sizes.Count)
Write-Host ("icon-256  {0:N1} KB" -f ((Get-Item (Join-Path $assets 'icon-256.png')).Length / 1KB))
