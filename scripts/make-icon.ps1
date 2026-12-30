<#
.SYNOPSIS
  Draws the Windslop app icon and writes it as src\Windslop.App\app.ico.

.DESCRIPTION
  The icon is the mark from the app window: a dark tile with a blue pulse line. It is drawn here as shapes, once per
  size, so the small sizes get a thicker line and no border instead of a blurred copy of the large one. Nothing is
  downloaded and no drawing program is needed: the script uses the drawing library that comes with Windows.

  Run it again after changing the drawing, and commit the new app.ico.

.PARAMETER Out
  Where to write the icon. Default: src\Windslop.App\app.ico.

.PARAMETER Preview
  Also write a picture of every size, on a dark and on a light background, to this PNG file.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\make-icon.ps1 -Preview icon-preview.png
#>
[CmdletBinding()]
param([string]$Out, [string]$Preview)

$ErrorActionPreference = 'Stop'
if (-not $Out) { $Out = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\Windslop.App\app.ico' }
Add-Type -AssemblyName PresentationCore, WindowsBase

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256

function New-Brush([string]$hex) {
    $brush = New-Object System.Windows.Media.SolidColorBrush ([System.Windows.Media.ColorConverter]::ConvertFromString($hex))
    $brush.Freeze()
    return $brush
}

# The drawing, on a 40 by 40 grid (the same grid as the mark in wwwroot\index.html).
function New-Frame([int]$size) {
    $small = $size -le 24
    $tile = New-Brush '#151B23'
    $edge = New-Brush '#2B3440'
    $line = New-Brush '#6CB6FF'

    $visual = New-Object System.Windows.Media.DrawingVisual
    $dc = $visual.RenderOpen()
    $dc.PushTransform((New-Object System.Windows.Media.ScaleTransform ($size / 40.0), ($size / 40.0)))

    if ($small) {
        # Small sizes: the tile fills the whole square and has no border, so every pixel goes to the pulse.
        $dc.DrawRoundedRectangle($tile, $null, (New-Object System.Windows.Rect 0, 0, 40, 40), 8, 8)
    }
    else {
        $pen = New-Object System.Windows.Media.Pen $edge, 2
        $dc.DrawRoundedRectangle($tile, $pen, (New-Object System.Windows.Rect 2, 2, 36, 36), 9, 9)
    }

    $pulse = New-Object System.Windows.Media.StreamGeometry
    $g = $pulse.Open()
    $g.BeginFigure((New-Object System.Windows.Point 7.5, 21), $false, $false)
    foreach ($p in @(@(13.5, 21), @(17, 12.5), @(22.5, 28.5), @(25.5, 21), @(32.5, 21))) {
        $g.LineTo((New-Object System.Windows.Point $p[0], $p[1]), $true, $true)
    }
    $g.Close()
    $pulse.Freeze()

    $width = if ($small) { 4.2 } else { 3.2 }
    $stroke = New-Object System.Windows.Media.Pen $line, $width
    $stroke.StartLineCap = $stroke.EndLineCap = [System.Windows.Media.PenLineCap]::Round
    $stroke.LineJoin = [System.Windows.Media.PenLineJoin]::Round
    $dc.DrawGeometry($null, $stroke, $pulse)
    $dc.Pop()
    $dc.Close()

    $bitmap = New-Object System.Windows.Media.Imaging.RenderTargetBitmap $size, $size, 96, 96, ([System.Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $bitmap.Freeze()
    return $bitmap
}

function Get-Png($bitmap) {
    $encoder = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = New-Object System.IO.MemoryStream
    $encoder.Save($stream)
    return , $stream.ToArray()
}

# One picture inside the .ico file. Sizes below 256 are stored the classic way (an uncompressed bitmap, bottom row
# first, followed by an all-zero mask), which every program that reads icons understands. 256 is stored as PNG.
function Get-IconImage($bitmap) {
    $size = $bitmap.PixelWidth
    if ($size -ge 256) { return , (Get-Png $bitmap) }

    $straight = New-Object System.Windows.Media.Imaging.FormatConvertedBitmap $bitmap, ([System.Windows.Media.PixelFormats]::Bgra32), $null, 0
    $rowBytes = $size * 4
    $pixels = New-Object byte[] ($rowBytes * $size)
    $straight.CopyPixels($pixels, $rowBytes, 0)

    $maskRow = [int][Math]::Ceiling($size / 32.0) * 4
    $stream = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter $stream
    $w.Write([int]40); $w.Write([int]$size); $w.Write([int]($size * 2)); $w.Write([int16]1); $w.Write([int16]32)
    $w.Write([int]0); $w.Write([int]($rowBytes * $size + $maskRow * $size)); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0)
    for ($y = $size - 1; $y -ge 0; $y--) { $w.Write($pixels, $y * $rowBytes, $rowBytes) }
    $w.Write((New-Object byte[] ($maskRow * $size)))
    $w.Flush()
    return , $stream.ToArray()
}

$frames = foreach ($size in $sizes) { New-Frame $size }
$images = foreach ($frame in $frames) { , (Get-IconImage $frame) }

$file = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter $file
$writer.Write([int16]0); $writer.Write([int16]1); $writer.Write([int16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $side = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $writer.Write([byte]$side); $writer.Write([byte]$side); $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([int16]1); $writer.Write([int16]32); $writer.Write([int]$images[$i].Length); $writer.Write([int]$offset)
    $offset += $images[$i].Length
}
foreach ($image in $images) { $writer.Write($image) }
$writer.Flush()

$Out = [System.IO.Path]::GetFullPath($Out)
[System.IO.File]::WriteAllBytes($Out, $file.ToArray())
Write-Host ("Wrote {0} ({1} sizes, {2:N0} bytes)" -f $Out, $sizes.Count, $file.Length)

if ($Preview) {
    # Every size next to each other, on the dark and on the light taskbar colour, to judge the small ones by eye.
    $gap = 16
    $widthAll = $gap
    foreach ($size in $sizes) { $widthAll += $size + $gap }
    $band = 256 + 2 * $gap
    $visual = New-Object System.Windows.Media.DrawingVisual
    $dc = $visual.RenderOpen()
    $dc.DrawRectangle((New-Brush '#202020'), $null, (New-Object System.Windows.Rect 0, 0, $widthAll, $band))
    $dc.DrawRectangle((New-Brush '#F3F3F3'), $null, (New-Object System.Windows.Rect 0, $band, $widthAll, $band))
    foreach ($row in 0, 1) {
        $x = $gap
        for ($i = 0; $i -lt $sizes.Count; $i++) {
            $y = $row * $band + $band - $gap - $sizes[$i]
            $dc.DrawImage($frames[$i], (New-Object System.Windows.Rect $x, $y, $sizes[$i], $sizes[$i]))
            $x += $sizes[$i] + $gap
        }
    }
    $dc.Close()
    $sheet = New-Object System.Windows.Media.Imaging.RenderTargetBitmap $widthAll, (2 * $band), 96, 96, ([System.Windows.Media.PixelFormats]::Pbgra32)
    $sheet.Render($visual)
    $Preview = [System.IO.Path]::GetFullPath($Preview)
    [System.IO.File]::WriteAllBytes($Preview, (Get-Png $sheet))
    Write-Host "Wrote $Preview"
}
