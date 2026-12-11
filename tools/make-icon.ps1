# TuneShelf のアイコン (.ico) を生成する: 紫→ピンクの角丸背景に、棚に並んだレコードジャケットと音符
param([string]$Out = "$PSScriptRoot\..\src\Gui\Assets\TuneShelf.ico")
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = "Stop"

function New-RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure(); return $p
}

function Render([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = "AntiAlias"; $g.PixelOffsetMode = "HighQuality"
    $s = $size / 256.0
    $g.ScaleTransform($s, $s)

    $bg = New-RoundRect 8 8 240 240 52
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF 256, 256), ([System.Drawing.Color]::FromArgb(255, 124, 58, 237)), ([System.Drawing.Color]::FromArgb(255, 236, 72, 153))
    $g.FillPath($grad, $bg)

    # 棚に並ぶジャケット (奥から手前へ)
    $c1 = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(110, 255, 255, 255))
    $c2 = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(170, 255, 255, 255))
    $g.FillPath($c1, (New-RoundRect 40 58 92 120 10))
    $g.FillPath($c2, (New-RoundRect 70 70 92 120 10))
    $g.FillPath([System.Drawing.Brushes]::White, (New-RoundRect 100 82 112 112 12))
    # ジャケット上の音符
    $note = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 147, 51, 234))
    $g.FillEllipse($note, 122, 150, 30, 24)
    $g.FillEllipse($note, 166, 140, 30, 24)
    $g.FillRectangle($note, 144, 104, 8, 58)
    $g.FillRectangle($note, 188, 94, 8, 58)
    $pts = [System.Drawing.PointF[]]@((New-Object System.Drawing.PointF 144, 104), (New-Object System.Drawing.PointF 196, 94), (New-Object System.Drawing.PointF 196, 110), (New-Object System.Drawing.PointF 144, 120))
    $g.FillPolygon($note, $pts)
    # 棚板
    $g.FillPath([System.Drawing.Brushes]::White, (New-RoundRect 30 204 196 14 7))
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    return ,$ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = $sizes | ForEach-Object { ,(Render $_) }
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
$fs = [System.IO.File]::Create($Out); $bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]; $len = $images[$i].Length
    $bw.Write([byte]($(if ($sz -ge 256) { 0 } else { $sz }))); $bw.Write([byte]($(if ($sz -ge 256) { 0 } else { $sz })))
    $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$len); $bw.Write([uint32]$offset); $offset += $len
}
foreach ($img in $images) { $bw.Write($img) }
$bw.Close()
[System.IO.File]::WriteAllBytes([System.IO.Path]::ChangeExtension($Out, ".png"), $images[-1])
"icon written: $Out"
