# Draws the OfficeSight logo (a white lens on a black rounded tile) for every place it is used:
#   assets\OfficeSight.ico          Windows .exe icon (16-256 px), built in by build.ps1
#   mac\Resources\AppIcon.png       Mac app icon (1024 px, with the standard macOS margin)
#   website\public\*.png            favicon, home-screen icons and the share image
# Run again after changing the logo:  powershell -File tools\make-icons.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Split-Path $PSScriptRoot -Parent
$ink = [System.Drawing.Color]::FromArgb(9, 9, 11)

function Draw-Mark([System.Drawing.Graphics]$g, [float]$x, [float]$y, [float]$s, [float]$radius) {
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $black = New-Object System.Drawing.SolidBrush $ink
    $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    $u = $s / 32.0
    if ($radius -gt 0) {
        $d = $radius * 2
        $p = New-Object System.Drawing.Drawing2D.GraphicsPath
        $p.AddArc($x, $y, $d, $d, 180, 90)
        $p.AddArc($x + $s - $d, $y, $d, $d, 270, 90)
        $p.AddArc($x + $s - $d, $y + $s - $d, $d, $d, 0, 90)
        $p.AddArc($x, $y + $s - $d, $d, $d, 90, 90)
        $p.CloseFigure()
        $g.FillPath($black, $p)
    } else {
        $g.FillRectangle($black, $x, $y, $s, $s)
    }
    $cx = $x + 16 * $u; $cy = $y + 16 * $u
    $g.FillEllipse($white, $cx - 9.5 * $u, $cy - 9.5 * $u, 19 * $u, 19 * $u)
    $g.FillEllipse($black, $cx - 6.5 * $u, $cy - 6.5 * $u, 13 * $u, 13 * $u)
    $g.FillEllipse($white, $cx - 3 * $u, $cy - 3 * $u, 6 * $u, 6 * $u)
}

function New-MarkBitmap([int]$size, [float]$pad, [bool]$square) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = $size - 2 * $pad
    $r = 0
    if (-not $square) { $r = $s * 8 / 32 }
    if ($square) { $g.Clear($ink) }
    Draw-Mark $g $pad $pad $s $r
    $g.Dispose()
    return $bmp
}

# Classic icon image: a 32-bit bitmap (bottom-up, double height) plus a 1-bit mask. The C# compiler
# only takes icons in this form; it skips PNG images inside an .ico without a word.
function Get-DibBytes($bmp) {
    $n = $bmp.Width
    $ms = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter $ms
    $w.Write([uint32]40); $w.Write([int32]$n); $w.Write([int32]($n * 2)); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]0); $w.Write([uint32]0); $w.Write([int32]0); $w.Write([int32]0); $w.Write([uint32]0); $w.Write([uint32]0)
    for ($y = $n - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $n; $x++) { $c = $bmp.GetPixel($x, $y); $w.Write([byte]$c.B); $w.Write([byte]$c.G); $w.Write([byte]$c.R); $w.Write([byte]$c.A) }
    }
    $stride = [int]([math]::Ceiling($n / 32.0) * 4)
    $w.Write((New-Object byte[] ($stride * $n)))   # mask unused: the alpha channel decides
    $w.Flush()
    return ,$ms.ToArray()   # the comma keeps it one byte array instead of a list of bytes
}

function Get-PngBytes($bmp) {
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    return ,$ms.ToArray()
}

function Save-Png([string]$path, [int]$size, [float]$pad, [bool]$square) {
    $bmp = New-MarkBitmap $size $pad $square
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

# Windows: one .ico with classic bitmap images at the sizes Explorer and the taskbar ask for.
New-Item -ItemType Directory -Force (Join-Path $root 'assets') | Out-Null
$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$images = @(foreach ($n in $sizes) { $b = New-MarkBitmap $n 0 $false; ,(Get-DibBytes $b); $b.Dispose() })
$ico = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $ico
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $n = $sizes[$i]; if ($n -ge 256) { $n = 0 }
    $w.Write([byte]$n); $w.Write([byte]$n); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$images[$i].Length); $w.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($img in $images) { $w.Write($img) }
$w.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $root 'assets\OfficeSight.ico'), $ico.ToArray())

# Mac: 1024 px with the usual macOS icon margin (824 px tile, 185 px corners).
Save-Png (Join-Path $root 'mac\Resources\AppIcon.png') 1024 100 $false

# Website.
$web = Join-Path $root 'website\public'
Save-Png (Join-Path $web 'favicon-64.png') 64 0 $false
Save-Png (Join-Path $web 'icon-192.png') 192 0 $false
Save-Png (Join-Path $web 'icon-512.png') 512 0 $false
Save-Png (Join-Path $web 'apple-touch-icon.png') 180 0 $true

# Share image: the logo and the website's two-tone headline.
$bmp = New-Object System.Drawing.Bitmap 1200, 630
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.Clear([System.Drawing.Color]::FromArgb(244, 244, 245))
$g.SmoothingMode = 'AntiAlias'
$g.TextRenderingHint = 'AntiAliasGridFit'
$g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(253, 253, 253))), 24, 24, 1152, 582)
Draw-Mark $g 96 96 72 18
$fontName = 'Segoe UI Variable Display'
if (-not ((New-Object System.Drawing.Text.InstalledFontCollection).Families | Where-Object { $_.Name -eq $fontName })) { $fontName = 'Segoe UI' }
$px = [System.Drawing.GraphicsUnit]::Pixel
$g.DrawString('OfficeSight', (New-Object System.Drawing.Font($fontName, 34, [System.Drawing.FontStyle]::Bold, $px)), (New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(24, 24, 27))), 186, 110)
$big = New-Object System.Drawing.Font($fontName, 84, [System.Drawing.FontStyle]::Regular, $px)
$g.DrawString('Every office computer.', $big, (New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(24, 24, 27))), 88, 250)
$g.DrawString('In one view.', $big, (New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(140, 140, 148))), 88, 350)
$g.DrawString('Live screens, remote help, rules and reports. Windows and Mac.', (New-Object System.Drawing.Font($fontName, 28, [System.Drawing.FontStyle]::Regular, $px)), (New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(110, 110, 118))), 96, 490)
$bmp.Save((Join-Path $web 'og-image.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
'Icons written.'
