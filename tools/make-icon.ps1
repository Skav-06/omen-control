# Generates src/OmenControl/Assets/OmenControl.ico: the accent-gradient diamond (same as the tray icon) at
# 16, 20, 24, 32, 40, 48, 64, 128 and 256 px, stored as PNG entries (supported since Windows Vista).
Add-Type -AssemblyName System.Drawing
$out = Join-Path $PSScriptRoot '..\src\OmenControl\Assets\OmenControl.ico'
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null

function Draw-Diamond([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $s = $size / 32.0
    $pt = { param($x, $y) New-Object System.Drawing.PointF ($x * $s), ($y * $s) }
    $outer = @((& $pt 16 1), (& $pt 31 16), (& $pt 16 31), (& $pt 1 16))
    $inner = @((& $pt 16 9), (& $pt 23 16), (& $pt 16 23), (& $pt 9 16))
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, $size), (New-Object System.Drawing.PointF $size, 0), ([System.Drawing.Color]::FromArgb(0xE8, 0x33, 0x6F)), ([System.Drawing.Color]::FromArgb(0xF7, 0x93, 0x1E))
    $g.FillPolygon($brush, $outer)
    $g.FillPolygon([System.Drawing.Brushes]::Black, $inner)
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    ,$ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = $sizes | ForEach-Object { ,(Draw-Diamond $_) }

$fs = [System.IO.File]::Create($out)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)   # ICONDIR
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {                                  # ICONDIRENTRY
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$images[$i].Length); $w.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($img in $images) { $w.Write($img) }
$w.Close()
"Wrote $out ($((Get-Item $out).Length) bytes, $($sizes.Count) sizes)"
