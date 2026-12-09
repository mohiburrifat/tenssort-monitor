# Converts logo-source.webp (white background) into a transparent logo.png and a multi-size app.ico.
# Uses WPF/WIC to decode WebP (built into Windows 10/11).
param([string]$Root = (Split-Path $PSScriptRoot -Parent))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase, System.Drawing

$src = Join-Path $Root 'assets\logo-source.webp'
$fs = [System.IO.File]::OpenRead($src)
$dec = [System.Windows.Media.Imaging.BitmapDecoder]::Create($fs, 'PreservePixelFormat', 'OnLoad')
$frame = New-Object System.Windows.Media.Imaging.FormatConvertedBitmap($dec.Frames[0], [System.Windows.Media.PixelFormats]::Bgra32, $null, 0)
$w = $frame.PixelWidth; $h = $frame.PixelHeight; $stride = $w * 4
$px = New-Object byte[] ($stride * $h)
$frame.CopyPixels($px, $stride, 0)
$fs.Close()

# Remove the white background: pixels close to white become transparent, edges are un-blended from white.
$minX = $w; $minY = $h; $maxX = 0; $maxY = 0
for ($y = 0; $y -lt $h; $y++) {
    for ($x = 0; $x -lt $w; $x++) {
        $i = $y * $stride + $x * 4
        $b = $px[$i]; $g = $px[$i + 1]; $r = $px[$i + 2]
        $m = [Math]::Min($r, [Math]::Min($g, $b))
        $a = (250.0 - $m) / 80.0
        if ($a -le 0) { $px[$i + 3] = 0; continue }
        if ($a -gt 1) { $a = 1 }
        if ($a -lt 1) {
            $px[$i]     = [byte][Math]::Max(0, [Math]::Min(255, ($b - (1 - $a) * 255) / $a))
            $px[$i + 1] = [byte][Math]::Max(0, [Math]::Min(255, ($g - (1 - $a) * 255) / $a))
            $px[$i + 2] = [byte][Math]::Max(0, [Math]::Min(255, ($r - (1 - $a) * 255) / $a))
        }
        $px[$i + 3] = [byte]($a * 255)
        if ($a -gt 0.1) {
            if ($x -lt $minX) { $minX = $x }; if ($x -gt $maxX) { $maxX = $x }
            if ($y -lt $minY) { $minY = $y }; if ($y -gt $maxY) { $maxY = $y }
        }
    }
}

$full = New-Object System.Drawing.Bitmap $w, $h, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$data = $full.LockBits((New-Object System.Drawing.Rectangle 0, 0, $w, $h), 'WriteOnly', $full.PixelFormat)
[System.Runtime.InteropServices.Marshal]::Copy($px, 0, $data.Scan0, $px.Length)
$full.UnlockBits($data)

# Crop to a square around the artwork with a little padding.
$cw = $maxX - $minX + 1; $ch = $maxY - $minY + 1
$side = [int]([Math]::Max($cw, $ch) * 1.04)
$cx = $minX + $cw / 2; $cy = $minY + $ch / 2

function Render([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'; $g.SmoothingMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $srcRect = New-Object System.Drawing.RectangleF ([float]($cx - $side / 2)), ([float]($cy - $side / 2)), ([float]$side), ([float]$side)
    $g.DrawImage($full, (New-Object System.Drawing.RectangleF 0, 0, $s, $s), $srcRect, 'Pixel')
    $g.Dispose()
    return $bmp
}

$logo = Render 256
$logo.Save((Join-Path $Root 'assets\logo.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$logo.Dispose()

$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$pngs = @()
foreach ($s in $sizes) {
    $b = Render $s
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += , $ms.ToArray()
    $b.Dispose()
}
$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $out
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $dim = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([Byte]$dim); $bw.Write([Byte]$dim); $bw.Write([Byte]0); $bw.Write([Byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$pngs[$i].Length); $bw.Write([UInt32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $bw.Write($p) }
[System.IO.File]::WriteAllBytes((Join-Path $Root 'assets\app.ico'), $out.ToArray())
$full.Dispose()
"logo.png and app.ico written (artwork ${cw}x${ch} in ${w}x${h})"
