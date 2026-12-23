# Run after editing QigeLogo.xaml to regenerate the Windows icon used by both executables.
param([string]$Output = (Join-Path $PSScriptRoot 'Qige.ico'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase
$inputFile = [IO.File]::OpenRead((Join-Path $PSScriptRoot 'QigeLogo.xaml'))
try { $logo = ([Windows.Markup.XamlReader]::Load($inputFile))['QigeLogo'] }
finally { $inputFile.Dispose() }

# Supersample the curved corners and diagonal cuts before encoding each transparent PNG.
$sizes = 16,20,24,28,32,36,40,48,60,64,72,80,96,128,256
$images = foreach ($size in $sizes) {
    $side = $size * 4
    $drawing = [Windows.Media.DrawingVisual]::new()
    $context = $drawing.RenderOpen()
    $context.DrawImage($logo, [Windows.Rect]::new(0,0,$side,$side))
    $context.Close()
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($side,$side,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($drawing)
    $frame = [Windows.Media.Imaging.TransformedBitmap]::new($bitmap,[Windows.Media.ScaleTransform]::new(0.25,0.25))
    $png = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($frame))
    $buffer = [IO.MemoryStream]::new()
    try { $png.Save($buffer); ,$buffer.ToArray() }
    finally { $buffer.Dispose() }
}

$writer = [IO.BinaryWriter]::new([IO.File]::Create($Output))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $dimension = [byte]($sizes[$i] % 256)
        $writer.Write($dimension)
        $writer.Write($dimension)
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$images[$i].Length)
        $writer.Write([uint32]$offset)
        $offset += $images[$i].Length
    }
    foreach ($bytes in $images) { $writer.Write([byte[]]$bytes) }
}
finally { $writer.Dispose() }
