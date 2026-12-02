$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing
$assets=Join-Path $PSScriptRoot '..\src\Aeris\Assets'
$null=New-Item -ItemType Directory -Path $assets -Force
$images=@()
foreach($size in @(16,24,32,48,64,128,256)) {
    $bitmap=New-Object Drawing.Bitmap($size,$size)
    $g=[Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode='AntiAlias';$g.ScaleTransform($size/64.0,$size/64.0)
    $brush=New-Object Drawing.SolidBrush([Drawing.Color]::FromArgb(133,227,187))
    $tile=New-Object Drawing.Drawing2D.GraphicsPath
    $tile.AddArc(1,1,22,22,180,90);$tile.AddArc(41,1,22,22,270,90);$tile.AddArc(41,41,22,22,0,90);$tile.AddArc(1,41,22,22,90,90);$tile.CloseFigure()
    $g.FillPath($brush,$tile)
    $pen=New-Object Drawing.Pen([Drawing.Color]::FromArgb(12,30,24),4)
    $pen.StartCap='Round';$pen.EndCap='Round'
    $g.DrawBezier($pen,31,13,50,10,54,29,40,33)
    $g.DrawBezier($pen,49,43,41,58,21,53,23,38)
    $g.DrawBezier($pen,17,44,1,30,15,15,28,23)
    $dark=New-Object Drawing.SolidBrush([Drawing.Color]::FromArgb(12,30,24))
    $g.FillEllipse($dark,27,27,10,10)
    $stream=New-Object IO.MemoryStream
    $bitmap.Save($stream,[Drawing.Imaging.ImageFormat]::Png)
    $images+=,[pscustomobject]@{Size=$size;Bytes=$stream.ToArray()}
    if($size -eq 256){$bitmap.Save((Join-Path $assets 'aeris.png'),[Drawing.Imaging.ImageFormat]::Png)}
    $stream.Dispose();$dark.Dispose();$pen.Dispose();$brush.Dispose();$tile.Dispose();$g.Dispose();$bitmap.Dispose()
}
$file=[IO.File]::Create((Join-Path $assets 'aeris.ico'));$writer=New-Object IO.BinaryWriter($file)
try {
    $writer.Write([uint16]0);$writer.Write([uint16]1);$writer.Write([uint16]$images.Count)
    $offset=6+16*$images.Count
    foreach($entry in $images){$width=if($entry.Size -eq 256){0}else{$entry.Size};$writer.Write([byte]$width);$writer.Write([byte]$width);$writer.Write([byte]0);$writer.Write([byte]0);$writer.Write([uint16]1);$writer.Write([uint16]32);$writer.Write([uint32]$entry.Bytes.Length);$writer.Write([uint32]$offset);$offset+=$entry.Bytes.Length}
    foreach($entry in $images){$writer.Write([byte[]]$entry.Bytes)}
} finally{$writer.Dispose();$file.Dispose()}
Write-Output 'Aeris branding generated: multiresolution ICO and PNG.'
$banner=New-Object Drawing.Bitmap(328,628)
$g=[Drawing.Graphics]::FromImage($banner)
$g.Clear([Drawing.Color]::FromArgb(12,18,22));$g.SmoothingMode='AntiAlias'
$mark=[Drawing.Image]::FromFile((Join-Path $assets 'aeris.png'))
$g.DrawImage($mark,44,48,74,74)
$white=New-Object Drawing.SolidBrush([Drawing.Color]::FromArgb(238,244,243))
$muted=New-Object Drawing.SolidBrush([Drawing.Color]::FromArgb(134,151,150))
$brandFont=New-Object Drawing.Font('Segoe UI',36,[Drawing.FontStyle]::Bold)
$bodyFont=New-Object Drawing.Font('Segoe UI',18)
$smallFont=New-Object Drawing.Font('Segoe UI',10)
$g.DrawString('aeris',$brandFont,$white,40,142)
$g.DrawString("Your system.`nCooler.",$bodyFont,$white,44,263)
$g.DrawString("THERMAL CONTROL`nWINDOWS 11 / G15 5525",$smallFont,$muted,44,529)
$banner.Save((Join-Path $assets 'installer-banner.bmp'),[Drawing.Imaging.ImageFormat]::Bmp)
foreach($obj in @($mark,$brandFont,$bodyFont,$smallFont,$white,$muted,$g,$banner)){$obj.Dispose()}
