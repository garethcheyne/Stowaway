Add-Type -AssemblyName System.Drawing

$src = 'c:\Apps\Projects\c#\SyncWorkFolder\assets\logo.png'
$dst = 'c:\Apps\Projects\c#\SyncWorkFolder\src\Stowaway.App\Assets\logo.png'

$img = [System.Drawing.Image]::FromFile($src)
$bmp = New-Object System.Drawing.Bitmap $img
$img.Dispose()

$w = $bmp.Width
$h = $bmp.Height
$rect = New-Object System.Drawing.Rectangle 0, 0, $w, $h
$data = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)

$stride = $data.Stride
$bytes = New-Object byte[] ($stride * $h)
[System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $bytes, 0, $bytes.Length)
$bmp.UnlockBits($data)

$threshold = 8  # alpha must exceed this to count as non-transparent
$minX = $w; $minY = $h; $maxX = -1; $maxY = -1
for ($y = 0; $y -lt $h; $y++) {
    $row = $y * $stride
    for ($x = 0; $x -lt $w; $x++) {
        $alpha = $bytes[$row + $x * 4 + 3]
        if ($alpha -gt $threshold) {
            if ($x -lt $minX) { $minX = $x }
            if ($x -gt $maxX) { $maxX = $x }
            if ($y -lt $minY) { $minY = $y }
            if ($y -gt $maxY) { $maxY = $y }
        }
    }
}

if ($maxX -lt 0) { throw "Image is fully transparent." }

Write-Host "Original: ${w}x${h}"
Write-Host "Trim bounds: ($minX,$minY) - ($maxX,$maxY)  => $($maxX-$minX+1)x$($maxY-$minY+1)"

$cropRect = New-Object System.Drawing.Rectangle $minX, $minY, ($maxX - $minX + 1), ($maxY - $minY + 1)
$cropped = $bmp.Clone($cropRect, $bmp.PixelFormat)
$bmp.Dispose()

if (Test-Path $dst) { Remove-Item $dst -Force }
$cropped.Save($dst, [System.Drawing.Imaging.ImageFormat]::Png)
$cropped.Dispose()
Write-Host "Saved trimmed logo to $dst"
