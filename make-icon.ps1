param([string]$Out)
Add-Type -AssemblyName System.Drawing
# Faithful redraw of ember-2-mark.svg (paths use only absolute M, C, Z).
$flame = 'M 560 160 C 570 270 786 366 786 604 C 786 768 666 868 512 868 C 358 868 238 768 238 604 C 238 520 276 452 330 400 C 344 456 384 490 424 490 C 406 380 484 266 560 160 Z'
$core  = 'M 520 520 C 544 590 650 622 650 708 C 650 768 592 806 520 806 C 448 806 390 768 390 708 C 390 650 482 600 520 520 Z'

function ConvertTo-Path([string]$d, [double]$scale, [double]$ox, [double]$oy) {
    $t = $d -split '\s+' | Where-Object { $_ }
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $i = 0; $cur = $null
    function Pt($x, $y) { [System.Drawing.PointF]::new([float](($x - $ox) * $scale), [float](($y - $oy) * $scale)) }
    while ($i -lt $t.Count) {
        switch ($t[$i]) {
            'M' { $cur = Pt ([double]$t[$i+1]) ([double]$t[$i+2]); $i += 3 }
            'C' {
                $p1 = Pt ([double]$t[$i+1]) ([double]$t[$i+2]); $p2 = Pt ([double]$t[$i+3]) ([double]$t[$i+4])
                $p3 = Pt ([double]$t[$i+5]) ([double]$t[$i+6])
                $path.AddBezier($cur, $p1, $p2, $p3); $cur = $p3; $i += 7
            }
            'Z' { $path.CloseFigure(); $i += 1 }
            default { throw "unexpected token $($t[$i])" }
        }
    }
    $path
}

# Tight square crop of the mark (viewBox units): centre (512, 514), side 780.
$box = 780; $ox = 512 - $box/2; $oy = 514 - $box/2

function New-Frame([int]$S) {
    $scale = $S / $box
    $bmp = New-Object System.Drawing.Bitmap $S, $S, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.Clear([System.Drawing.Color]::Transparent)

    # SVG clamps the gradient beyond y=150..870; GDI+ would tile it. Widen the span and hold the
    # end colours flat so the tip and base (which the round stroke pushes past those lines) match.
    $c1 = [System.Drawing.Color]::FromArgb(255, 0xFF, 0x9A, 0x3D); $c2 = [System.Drawing.Color]::FromArgb(255, 0xFF, 0x4F, 0x6B)
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush `
        ([System.Drawing.PointF]::new(0, [float]((100 - $oy) * $scale))), `
        ([System.Drawing.PointF]::new(0, [float]((920 - $oy) * $scale))), $c1, $c2
    $cb = New-Object System.Drawing.Drawing2D.ColorBlend 4
    $cb.Colors = $c1, $c1, $c2, $c2
    $cb.Positions = [single[]](0, (50/820), (770/820), 1)
    $grad.InterpolationColors = $cb
    $pen = New-Object System.Drawing.Pen $grad, ([float](44 * $scale)); $pen.LineJoin = 'Round'
    $p1 = ConvertTo-Path $flame $scale $ox $oy
    $g.FillPath($grad, $p1); $g.DrawPath($pen, $p1)

    $yel = [System.Drawing.Color]::FromArgb(255, 0xFF, 0xD8, 0x66)
    $pen2 = New-Object System.Drawing.Pen $yel, ([float](24 * $scale)); $pen2.LineJoin = 'Round'
    $p2 = ConvertTo-Path $core $scale $ox $oy
    $g.FillPath((New-Object System.Drawing.SolidBrush $yel), $p2); $g.DrawPath($pen2, $p2)
    $g.Dispose(); $bmp
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) { $b = New-Frame $s; $ms = New-Object System.IO.MemoryStream; $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose(); ,$ms.ToArray() }

$fs = [System.IO.File]::Create($Out); $bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $wh = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([byte]$wh); $bw.Write([byte]$wh); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$pngs[$i].Length); $bw.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $bw.Write($p) }
$bw.Dispose(); $fs.Dispose()

# Previews: 256 on checker-free light and dark backgrounds, plus a 16/32 strip
$prev = New-Object System.Drawing.Bitmap 560, 300
$g = [System.Drawing.Graphics]::FromImage($prev)
$g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(32,33,36))), 0, 0, 280, 300)
$g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(245,245,245))), 280, 0, 280, 300)
$big = New-Frame 256
$g.DrawImage($big, 12, 22, 256, 256); $g.DrawImage($big, 292, 22, 256, 256)
$g.Dispose(); $prev.Save(($Out -replace '\.ico$', '-preview.png'), [System.Drawing.Imaging.ImageFormat]::Png)
"wrote $Out"
