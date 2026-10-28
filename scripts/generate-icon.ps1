[CmdletBinding()]
param()

# Draws the app icon with WPF and writes a multi-size .ico (PNG entries) to src\NaxFolders\Assets\AppIcon.ico.

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase

$root = Split-Path -Parent $PSScriptRoot
$iconPath = Join-Path $root "src\NaxFolders\Assets\AppIcon.ico"
$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)

function New-Brush([string]$color) {
    $brush = [System.Windows.Media.SolidColorBrush]::new([System.Windows.Media.ColorConverter]::ConvertFromString($color))
    $brush.Freeze()
    return $brush
}

function Render-Icon([int]$size) {
    $visual = [System.Windows.Media.DrawingVisual]::new()
    $context = $visual.RenderOpen()
    $scale = $size / 256.0
    $context.PushTransform([System.Windows.Media.ScaleTransform]::new($scale, $scale))

    # A desktop plate with a violet to blue gradient.
    $plate = [System.Windows.Media.LinearGradientBrush]::new(
        [System.Windows.Media.ColorConverter]::ConvertFromString("#FF3B1F6E"),
        [System.Windows.Media.ColorConverter]::ConvertFromString("#FF1C6FB8"), 45.0)
    $context.DrawRoundedRectangle($plate, $null, [System.Windows.Rect]::new(8, 8, 240, 240), 48, 48)

    # A fence: a translucent box with a title bar and four icons.
    $box = New-Brush "#66FFFFFF"
    $border = [System.Windows.Media.Pen]::new((New-Brush "#E6FFFFFF"), 6)
    $context.DrawRoundedRectangle($box, $border, [System.Windows.Rect]::new(40, 52, 176, 152), 22, 22)
    $context.DrawRoundedRectangle((New-Brush "#F2FFFFFF"), $null, [System.Windows.Rect]::new(40, 52, 176, 34), 18, 18)
    $context.DrawRectangle((New-Brush "#F2FFFFFF"), $null, [System.Windows.Rect]::new(40, 70, 176, 16))
    $tiles = @("#FFFFC857", "#FF7EE0A8", "#FFFF8FB1", "#FF8EC5FF")
    $positions = @(@(64, 104), @(140, 104), @(64, 150), @(140, 150))
    for ($i = 0; $i -lt 4; $i++) {
        $context.DrawRoundedRectangle((New-Brush $tiles[$i]), $null, [System.Windows.Rect]::new($positions[$i][0], $positions[$i][1], 52, 36), 8, 8)
    }
    $context.Pop()
    $context.Close()

    $bitmap = [System.Windows.Media.Imaging.RenderTargetBitmap]::new($size, $size, 96, 96, [System.Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = [System.Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [System.IO.MemoryStream]::new()
    $encoder.Save($stream)
    return ,$stream.ToArray()
}

$images = foreach ($size in $sizes) { ,(Render-Icon $size) }

$output = [System.IO.MemoryStream]::new()
$writer = [System.IO.BinaryWriter]::new($output)
$writer.Write([uint16]0)
$writer.Write([uint16]1)
$writer.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dimension = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $writer.Write([byte]$dimension)
    $writer.Write([byte]$dimension)
    $writer.Write([byte]0)
    $writer.Write([byte]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]32)
    $writer.Write([uint32]$images[$i].Length)
    $writer.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($image in $images) { $writer.Write([byte[]]$image) }
$writer.Flush()
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $iconPath) | Out-Null
[System.IO.File]::WriteAllBytes($iconPath, $output.ToArray())
Write-Host "Wrote $iconPath"
