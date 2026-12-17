# Setup Switcher 用のテレビ型アイコン (tv.ico) を作る
param([string]$Path = (Join-Path $PSScriptRoot 'tv.ico'))

Add-Type -AssemblyName System.Drawing

function New-RoundedRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function New-TvPng([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)
    $u = $s / 32.0

    # スタンド
    $stand = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 88, 92, 104))
    $g.FillRectangle($stand, 13.5 * $u, 23 * $u, 5 * $u, 4 * $u)
    $foot = New-RoundedRect (8 * $u) (26 * $u) (16 * $u) (3 * $u) (1.2 * $u)
    $g.FillPath($stand, $foot)

    # 枠
    $bezel = New-RoundedRect (1 * $u) (3 * $u) (30 * $u) (21 * $u) (2.6 * $u)
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 36, 38, 46))), $bezel)

    # 画面
    $sx = 3 * $u; $sy = 5 * $u; $sw = 26 * $u; $sh = 17 * $u
    $screen = New-RoundedRect $sx $sy $sw $sh (1 * $u)
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF $sx, $sy), (New-Object System.Drawing.PointF ($sx + $sw), ($sy + $sh)), ([System.Drawing.Color]::FromArgb(255, 92, 180, 255)), ([System.Drawing.Color]::FromArgb(255, 34, 96, 210))
    $g.FillPath($grad, $screen)

    # 電源マーク
    $penW = [Math]::Max(1.0, 2.2 * $u)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), $penW
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $cx = 16 * $u; $cy = 13.8 * $u; $r = 5 * $u
    $g.DrawArc($pen, $cx - $r, $cy - $r, 2 * $r, 2 * $r, -60, 300)
    $g.DrawLine($pen, $cx, $cy - $r - 0.8 * $u, $cx, $cy - 0.6 * $u)

    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return , $ms.ToArray()
}

$sizes = @(16, 24, 32, 48, 64, 256)
$images = New-Object 'System.Collections.Generic.List[byte[]]'
foreach ($s in $sizes) { $images.Add((New-TvPng $s)) }

$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$images[$i].Length); $w.Write([UInt32]$offset)
    $offset += $images[$i].Length
}
foreach ($img in $images) { $w.Write($img) }
$w.Flush()
[System.IO.File]::WriteAllBytes($Path, $out.ToArray())
