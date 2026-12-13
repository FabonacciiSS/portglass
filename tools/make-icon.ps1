# Generates assets/app.ico (multi-size) and assets/icon-256.png.
#
# The mark is deliberately simple so it stays readable at 16x16 in the taskbar:
# a dark rounded square (the app chrome), a light window frame, and a blue phone screen.
# Drawn from primitives - no third-party artwork, no upstream logo.

[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$assets = Join-Path $root 'assets'
New-Item -ItemType Directory -Force -Path $assets | Out-Null

function New-RoundedPath([double]$x, [double]$y, [double]$w, [double]$h, [double]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $path.AddArc([float]$x, [float]$y, [float]$d, [float]$d, 180, 90)
    $path.AddArc([float]($x + $w - $d), [float]$y, [float]$d, [float]$d, 270, 90)
    $path.AddArc([float]($x + $w - $d), [float]($y + $h - $d), [float]$d, [float]$d, 0, 90)
    $path.AddArc([float]$x, [float]($y + $h - $d), [float]$d, [float]$d, 90, 90)
    $path.CloseFigure()
    return $path
}

function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.Clear([System.Drawing.Color]::Transparent)

    $k = $size / 256.0

    # background: rounded square in the same tone as the app window
    $bgPath = New-RoundedPath 0 0 $size $size (58 * $k)
    $bgBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 22, 23, 28))
    $g.FillPath($bgBrush, $bgPath)

    # window frame
    $winX = 34 * $k; $winY = 48 * $k; $winW = 188 * $k; $winH = 160 * $k
    $winPath = New-RoundedPath $winX $winY $winW $winH (18 * $k)
    $winBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 233, 235, 238))
    $g.FillPath($winBrush, $winPath)

    # title bar strip, clipped to the window so it keeps the rounded corners
    $clip = $g.Clip
    $g.SetClip($winPath)
    $barBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 199, 203, 210))
    $g.FillRectangle($barBrush, [float]$winX, [float]$winY, [float]$winW, [float](22 * $k))
    $g.Clip = $clip

    # traffic-light dots, muted so they read as a window without shouting
    $dotColors = @(
        [System.Drawing.Color]::FromArgb(255, 224, 108, 96),
        [System.Drawing.Color]::FromArgb(255, 229, 192, 123),
        [System.Drawing.Color]::FromArgb(255, 152, 195, 121)
    )
    $dotR = [Math]::Max(1.0, 3.4 * $k)
    for ($i = 0; $i -lt 3; $i++) {
        $cx = $winX + (16 + $i * 12) * $k
        $cy = $winY + 11 * $k
        $dotBrush = New-Object System.Drawing.SolidBrush $dotColors[$i]
        $g.FillEllipse($dotBrush, [float]($cx - $dotR), [float]($cy - $dotR), [float]($dotR * 2), [float]($dotR * 2))
        $dotBrush.Dispose()
    }

    # phone screen, vertically centred in the window body below the title bar
    $bodyTop = $winY + 22 * $k
    $bodyHeight = $winH - 22 * $k
    $phW = 56 * $k
    $phH = 100 * $k
    $phX = $winX + ($winW - $phW) / 2
    $phY = $bodyTop + ($bodyHeight - $phH) / 2
    $phPath = New-RoundedPath $phX $phY $phW $phH (11 * $k)

    # dark bezel keeps the silhouette readable at 16x16
    $bezelPen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 26, 29, 36)), ([float](3 * $k))
    $g.DrawPath($bezelPen, $phPath)

    $gradRect = New-Object System.Drawing.RectangleF ([float]$phX), ([float]$phY), ([float]$phW), ([float]$phH)
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush (
        $gradRect,
        [System.Drawing.Color]::FromArgb(255, 47, 128, 237),
        [System.Drawing.Color]::FromArgb(255, 79, 195, 247),
        [System.Drawing.Drawing2D.LinearGradientMode]::Vertical)
    $g.FillPath($grad, $phPath)

    # speaker slit
    $slitW = 14 * $k
    $slitH = [Math]::Max(1.0, 2.2 * $k)
    $slitX = $phX + ($phW - $slitW) / 2
    $slitY = $phY + 5 * $k
    $slitPath = New-RoundedPath $slitX $slitY $slitW $slitH ($slitH / 2)
    $slitBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(150, 10, 20, 35))
    $g.FillPath($slitBrush, $slitPath)

    # home indicator, dark enough to survive on the light end of the gradient
    $barW = 20 * $k
    $barH = [Math]::Max(1.0, 3 * $k)
    $barX = $phX + ($phW - $barW) / 2
    $barY = $phY + $phH - 10 * $k
    $homeBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(190, 12, 24, 40))
    $homePath = New-RoundedPath $barX $barY $barW $barH ($barH / 2)
    $g.FillPath($homeBrush, $homePath)

    $g.Dispose()
    return $bmp
}

# PNG bytes per size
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
    $bmp.Dispose()
    $ms.Dispose()
}

# ICO container: ICONDIR + ICONDIRENTRY per image + PNG payloads
$icoPath = Join-Path $assets 'app.ico'
$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter $fs

$bw.Write([UInt16]0)                 # reserved
$bw.Write([UInt16]1)                 # type = icon
$bw.Write([UInt16]$sizes.Count)      # image count

$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $data = $pngs[$i]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([Byte]$dim)            # width
    $bw.Write([Byte]$dim)            # height
    $bw.Write([Byte]0)               # palette
    $bw.Write([Byte]0)               # reserved
    $bw.Write([UInt16]1)             # planes
    $bw.Write([UInt16]32)            # bits per pixel
    $bw.Write([UInt32]$data.Length)  # size
    $bw.Write([UInt32]$offset)       # offset
    $offset += $data.Length
}

foreach ($data in $pngs) { $bw.Write($data) }
$bw.Flush()
$bw.Dispose()
$fs.Dispose()

Write-Host ("app.ico     {0:N1} KB  ({1} sizes: {2})" -f ((Get-Item $icoPath).Length / 1KB), $sizes.Count, ($sizes -join ', '))
Write-Host ("icon-256    {0:N1} KB" -f ((Get-Item (Join-Path $assets 'icon-256.png')).Length / 1KB))
