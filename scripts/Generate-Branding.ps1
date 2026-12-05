param([string]$OutputDirectory = (Join-Path $PSScriptRoot '../src/MeetingAssistant.Wpf/Assets/Branding'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$target = [IO.Path]::GetFullPath($OutputDirectory)
[IO.Directory]::CreateDirectory($target) | Out-Null
$bubble = 'M112 64 H400 Q448 64 448 112 V320 Q448 368 400 368 H240 L128 448 V368 H112 Q64 368 64 320 V112 Q64 64 112 64 Z'
$wave = 'M160 200 V248 M208 168 V280 M256 144 V304 M304 184 V264 M352 208 V240'
$svg = '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 512 512"><title>Meeting Assistant</title><path fill="#2563EB" d="' + $bubble + '"/><path d="' + $wave + '" fill="none" stroke="white" stroke-width="20" stroke-linecap="round"/><path d="M192 332 H320" stroke="white" stroke-width="12" stroke-linecap="round"/></svg>'
[IO.File]::WriteAllText((Join-Path $target 'logo.svg'), $svg)
[IO.File]::WriteAllText((Join-Path $target 'logo-light.svg'), $svg)
[IO.File]::WriteAllText((Join-Path $target 'logo-dark.svg'), $svg.Replace('fill="#2563EB"', 'fill="#2563EB" stroke="#93C5FD" stroke-width="3"'))
$xaml = '<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><DrawingImage x:Key="BrandLogo"><DrawingImage.Drawing><DrawingGroup><GeometryDrawing Brush="#2563EB" Geometry="' + $bubble + '"/><GeometryDrawing Geometry="' + $wave + '"><GeometryDrawing.Pen><Pen Brush="White" Thickness="20" StartLineCap="Round" EndLineCap="Round"/></GeometryDrawing.Pen></GeometryDrawing><GeometryDrawing Geometry="M192,332 H320"><GeometryDrawing.Pen><Pen Brush="White" Thickness="12" StartLineCap="Round" EndLineCap="Round"/></GeometryDrawing.Pen></GeometryDrawing></DrawingGroup></DrawingImage.Drawing></DrawingImage></ResourceDictionary>'
[IO.File]::WriteAllText((Join-Path $target 'Logo.xaml'), $xaml)
$frames = @{}
foreach ($size in @(16,24,32,48,64,128,256,512)) {
    $bitmap = [Drawing.Bitmap]::new($size,$size,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $graphics.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $graphics.Clear([Drawing.Color]::Transparent)
    $graphics.ScaleTransform($size/512.0,$size/512.0)
    $path = [Drawing.Drawing2D.GraphicsPath]::new()
    $path.StartFigure()
    $path.AddLine(112,64,400,64); $path.AddBezier(400,64,432,64,448,80,448,112)
    $path.AddLine(448,112,448,320); $path.AddBezier(448,320,448,352,432,368,400,368)
    $path.AddLine(400,368,240,368); $path.AddLine(240,368,128,448); $path.AddLine(128,448,128,368)
    $path.AddLine(128,368,112,368); $path.AddBezier(112,368,80,368,64,352,64,320)
    $path.AddLine(64,320,64,112); $path.AddBezier(64,112,64,80,80,64,112,64); $path.CloseFigure()
    $brush = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#2563EB'))
    $graphics.FillPath($brush,$path)
    $pen = [Drawing.Pen]::new([Drawing.Color]::White,20)
    $pen.StartCap = [Drawing.Drawing2D.LineCap]::Round; $pen.EndCap = [Drawing.Drawing2D.LineCap]::Round
    if ($size -le 32) { foreach ($bar in @(@(176,196,252),@(256,156,292),@(336,196,252))) { $graphics.DrawLine($pen,$bar[0],$bar[1],$bar[0],$bar[2]) } }
    else { foreach ($bar in @(@(160,200,248),@(208,168,280),@(256,144,304),@(304,184,264),@(352,208,240))) { $graphics.DrawLine($pen,$bar[0],$bar[1],$bar[0],$bar[2]) }; $pen.Width=12; $graphics.DrawLine($pen,192,332,320,332) }
    $stream = [IO.MemoryStream]::new(); $bitmap.Save($stream,[Drawing.Imaging.ImageFormat]::Png); $frames[$size]=$stream.ToArray()
    if ($size -in @(128,256,512)) { [IO.File]::WriteAllBytes((Join-Path $target "app-icon-$size.png"),$frames[$size]) }
    $stream.Dispose(); $pen.Dispose(); $brush.Dispose(); $path.Dispose(); $graphics.Dispose(); $bitmap.Dispose()
}
$sizes = @(16,24,32,48,64,128,256)
$iconStream=[IO.MemoryStream]::new(); $writer=[IO.BinaryWriter]::new($iconStream)
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
$offset=6+16*$sizes.Count
foreach ($size in $sizes) {
    $dimension=if($size -eq 256){0}else{$size}
    $writer.Write([byte]$dimension); $writer.Write([byte]$dimension); $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32); $writer.Write([uint32]$frames[$size].Length); $writer.Write([uint32]$offset)
    $offset+=$frames[$size].Length
}
foreach ($size in $sizes) { $writer.Write([byte[]]$frames[$size]) }
$writer.Flush(); [IO.File]::WriteAllBytes((Join-Path $target 'app.ico'),$iconStream.ToArray()); $writer.Dispose(); $iconStream.Dispose()
Write-Output "Generated original vector, PNG and seven-resolution ICO assets in $target"
