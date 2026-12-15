param([string]$Destination=$PSScriptRoot, [string]$AvatarPath)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationCore,WindowsBase
$culture=[Globalization.CultureInfo]::InvariantCulture
$geometry=[Windows.Media.Geometry]::Parse('F1 M3,56 L16.714286,8 H29.714286 L16,56 Z M23,56 L32.714286,22 H45.714286 L36,56 Z M43,56 L48.714286,36 H61.714286 L56,56 Z')
$data=$geometry.ToString($culture) -replace '^F[01]\s*',''
[IO.File]::WriteAllText((Join-Path $Destination 'BrandMark.svg'),'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64"><path fill="#BAF3A0" fill-rule="nonzero" d="'+$data+'"/></svg>')
[IO.File]::WriteAllText((Join-Path $Destination 'BrandMark.xaml'),'<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><DrawingImage x:Key="BrandSymbol"><DrawingImage.Drawing><DrawingGroup><GeometryDrawing Brush="Transparent" Geometry="M0,0 H64 V64 H0 Z"/><GeometryDrawing Brush="#BAF3A0" Geometry="'+$geometry.ToString($culture)+'"/></DrawingGroup></DrawingImage.Drawing></DrawingImage></ResourceDictionary>')
$brush=[Windows.Media.BrushConverter]::new().ConvertFromString('#BAF3A0')
$sizes=@(16,24,32,48,64,128,256)
$images=@()
foreach($size in $sizes){
    $visual=[Windows.Media.DrawingVisual]::new()
    $context=$visual.RenderOpen()
    $context.PushTransform([Windows.Media.ScaleTransform]::new($size/64.0,$size/64.0))
    $context.DrawGeometry($brush,$null,$geometry)
    $context.Pop();$context.Close()
    $bitmap=[Windows.Media.Imaging.RenderTargetBitmap]::new($size,$size,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream=[IO.MemoryStream]::new();$encoder.Save($stream)
    $images+=,@($stream.ToArray());$stream.Dispose()
}
[IO.File]::WriteAllBytes((Join-Path $Destination 'BrandMark.png'),[byte[]]$images[-1])
$file=[IO.File]::Create((Join-Path $Destination 'SwitcherTool.ico'))
$writer=[IO.BinaryWriter]::new($file)
try{
    $writer.Write([uint16]0);$writer.Write([uint16]1);$writer.Write([uint16]$sizes.Count)
    $offset=6+16*$sizes.Count
    for($i=0;$i -lt $sizes.Count;$i++){
        $value=if($sizes[$i] -eq 256){0}else{$sizes[$i]}
        $writer.Write([byte]$value);$writer.Write([byte]$value);$writer.Write([byte]0);$writer.Write([byte]0)
        $writer.Write([uint16]1);$writer.Write([uint16]32)
        $writer.Write([uint32]$images[$i].Length);$writer.Write([uint32]$offset);$offset+=$images[$i].Length
    }
    foreach($bytes in $images){$writer.Write([byte[]]$bytes)}
}finally{$writer.Dispose()}

if($AvatarPath){
    $visual=[Windows.Media.DrawingVisual]::new()
    $context=$visual.RenderOpen()
    $context.DrawRectangle([Windows.Media.BrushConverter]::new().ConvertFromString('#101612'),$null,[Windows.Rect]::new(0,0,512,512))
    $context.PushTransform([Windows.Media.TranslateTransform]::new(71,53))
    $context.PushTransform([Windows.Media.ScaleTransform]::new(6,6))
    $context.DrawGeometry($brush,$null,$geometry)
    $context.Pop();$context.Pop();$context.Close()
    $bitmap=[Windows.Media.Imaging.RenderTargetBitmap]::new(512,512,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream=[IO.File]::Create($AvatarPath)
    try{$encoder.Save($stream)}finally{$stream.Dispose()}
}