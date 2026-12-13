using namespace System.Windows
using namespace System.Windows.Media
using namespace System.Windows.Media.Imaging
using namespace System.IO

# Generate the native Windows icon from vector geometry without opening any windows.
[CmdletBinding()]
param([string]$Output = (Join-Path $PSScriptRoot '../src/App/Assets/workbench.ico'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase

function New-ApexGradient([string]$From, [string]$To, [double]$Angle) {
    return [LinearGradientBrush]::new([ColorConverter]::ConvertFromString($From), [ColorConverter]::ConvertFromString($To), $Angle)
}

function New-ApexFrame([int]$Size) {
    $visual = [DrawingVisual]::new()
    $dc = $visual.RenderOpen()
    $scale = $Size / 256.0
    $dc.PushTransform([ScaleTransform]::new($scale,$scale))
    $small = $Size -le 24
    $inset = if ($small) { 0 } else { 5 }
    $bg = New-ApexGradient '#1B4585' '#061327' 63
    $bg.GradientStops.Add([GradientStop]::new([ColorConverter]::ConvertFromString('#102957'),0.43))
    $bounds = [Rect]::new($inset, $inset, (256-2*$inset), (256-2*$inset))
    $dc.DrawRoundedRectangle($bg, $null, $bounds, 57, 57)
    if (!$small) {
        $line = [Pen]::new((New-ApexGradient '#708DCB' '#081633' 90), 2)
        $dc.DrawRoundedRectangle($null, $line, [Rect]::new(6,6,244,244), 56, 56)
    }
    $blue = New-ApexGradient '#0A91FC' '#2152E9' 70
    $blue.GradientStops.Add([GradientStop]::new([ColorConverter]::ConvertFromString('#27C4FF'),0.56))
    $white = New-ApexGradient '#FFFFFF' '#BDEEFF' 90
    $mint = New-ApexGradient '#31DCDE' '#85FFE1' 0
    if ($small) {
        $dc.DrawGeometry($blue, $null, [Geometry]::Parse('M105,64 L145,48 L224,192 H176 Z'))
        $dc.DrawGeometry($white, $null, [Geometry]::Parse('M32,192 L104,58 Q109,48 121,48 H147 L76,192 Z'))
        $dc.DrawRoundedRectangle($mint,$null,[Rect]::new(98,163,60,29),6,6)
    } else {
        # A folded peak and a separate command cursor. The two strokes share a single silhouette.
        $dc.DrawGeometry($blue,$null,[Geometry]::Parse('M109,63 L147,51 L220,188 Q222,193 216,193 H181 Q176,193 174,188 Z'))
        $dc.DrawGeometry((New-ApexGradient '#102A9E' '#00296800' 62),$null,[Geometry]::Parse('M108,65 L147,51 L174,102 L151,145 Z'))
        $dc.DrawGeometry($white,$null,[Geometry]::Parse('M36,188 L103,63 Q109,51 121,51 H147 L81,187 Q78,193 72,193 H39 Q33,193 36,188 Z'))
        $dc.DrawRoundedRectangle($mint,$null,[Rect]::new(100,170,55,23),6,6)
    }
    $dc.Pop()
    $dc.Close()
    $bitmap = [RenderTargetBitmap]::new($Size,$Size,96,96,[PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $png = [PngBitmapEncoder]::new()
    $png.Frames.Add([BitmapFrame]::Create($bitmap))
    $stream = [MemoryStream]::new()
    try {
        $png.Save($stream)
        return ,$stream.ToArray()
    } finally { $stream.Dispose() }
}

$sizes = @(16,20,24,28,32,36,40,48,60,64,72,80,96,128,256)
$frames = @{}
foreach ($size in $sizes) { $frames[$size] = New-ApexFrame $size }
$writer = [BinaryWriter]::new([File]::Create($Output))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    foreach ($size in $sizes) {
        $dim = [byte]($size % 256)
        $writer.Write($dim)
        $writer.Write($dim)
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$frames[$size].Length)
        $writer.Write([uint32]$offset)
        $offset += $frames[$size].Length
    }
    foreach ($size in $sizes) { $writer.Write([byte[]]$frames[$size]) }
} finally { $writer.Dispose() }
