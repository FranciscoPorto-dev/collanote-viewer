# Render the vector paths at each Windows icon size.
param([string]$Path)
Add-Type -AssemblyName WindowsBase, PresentationCore
[xml]$svg = Get-Content -Raw (Join-Path $PSScriptRoot 'icon.svg')
$frames = foreach ($size in 16, 20, 24, 32, 40, 48, 64, 128, 256) {
    $drawing = [Windows.Media.DrawingVisual]::new()
    $context = $drawing.RenderOpen()
    $context.PushTransform([Windows.Media.ScaleTransform]::new($size / 64.0, $size / 64.0))
    foreach ($shape in $svg.svg.path) {
        $brush = [Windows.Media.BrushConverter]::new().ConvertFromString($shape.fill)
        $context.DrawGeometry($brush, $null, [Windows.Media.Geometry]::Parse($shape.d))
    }
    $context.Pop()
    $context.Close()
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size, $size, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($drawing)
    $png = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $memory = [IO.MemoryStream]::new()
    $png.Save($memory)
    [pscustomobject]@{ Size = $size % 256; Bytes = $memory.ToArray() }
    $memory.Dispose()
}
$writer = [IO.BinaryWriter]::new([IO.File]::Create($Path))
try {
    $writer.Write([int16]0)
    $writer.Write([int16]1)
    $writer.Write([int16]$frames.Count)
    $offset = 6 + 16 * $frames.Count
    foreach ($frame in $frames) {
        $writer.Write([byte]$frame.Size)
        $writer.Write([byte]$frame.Size)
        $writer.Write([int16]0)
        $writer.Write([int16]1)
        $writer.Write([int16]32)
        $writer.Write([int]$frame.Bytes.Length)
        $writer.Write([int]$offset)
        $offset += $frame.Bytes.Length
    }
    foreach ($frame in $frames) { $writer.Write([byte[]]$frame.Bytes) }
} finally { $writer.Dispose() }
