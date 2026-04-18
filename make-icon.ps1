Add-Type -AssemblyName System.Drawing

$src = 'c:\Apps\Projects\c#\SyncWorkFolder\src\Stowaway.App\Assets\logo.png'
$dst = 'c:\Apps\Projects\c#\SyncWorkFolder\src\Stowaway.App\Assets\logo.ico'

$img = [System.Drawing.Image]::FromFile($src)
$srcW = $img.Width; $srcH = $img.Height

# Build a square canvas so the ICO is not stretched.
$side = [Math]::Max($srcW, $srcH)
$sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256

function New-SquarePng([System.Drawing.Image]$src, [int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)
    # fit preserving aspect ratio, centered
    $scale = [Math]::Min($size / $src.Width, $size / $src.Height)
    $w = [int]($src.Width * $scale)
    $h = [int]($src.Height * $scale)
    $x = [int](($size - $w) / 2)
    $y = [int](($size - $h) / 2)
    $g.DrawImage($src, $x, $y, $w, $h)
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return ,$ms.ToArray()
}

$pngs = @()
foreach ($s in $sizes) { $pngs += ,(New-SquarePng $img $s) }
$img.Dispose()

$fs = [System.IO.File]::Open($dst, [System.IO.FileMode]::Create)
$bw = New-Object System.IO.BinaryWriter $fs
# ICONDIR
$bw.Write([uint16]0)
$bw.Write([uint16]1)
$bw.Write([uint16]$pngs.Count)
# ICONDIRENTRYs
$offset = 6 + 16 * $pngs.Count
for ($i = 0; $i -lt $pngs.Count; $i++) {
    $size = $sizes[$i]
    $w = if ($size -ge 256) { [byte]0 } else { [byte]$size }
    $h = $w
    $bw.Write([byte]$w)
    $bw.Write([byte]$h)
    $bw.Write([byte]0)   # palette
    $bw.Write([byte]0)   # reserved
    $bw.Write([uint16]1) # planes
    $bw.Write([uint16]32)# bpp
    $bw.Write([uint32]$pngs[$i].Length)
    $bw.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
# Image data
foreach ($data in $pngs) { $bw.Write([byte[]]$data) }
$bw.Flush()
$fs.Close()
Write-Host "Wrote $dst ($(Get-Item $dst | Select-Object -ExpandProperty Length) bytes, $($pngs.Count) sizes)"
