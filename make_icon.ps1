# Erzeugt app.ico im Stil von www.bollisoft.ch:
# dunkler Hintergrund (#080b0d / #151b1f), Linien #263137, Akzent Mintgrün #58f0a8, Text #f0f4f2,
# BolliSoft-Logo = Sechseck-Würfel mit weißem "B".
# Aufruf:  powershell -ExecutionPolicy Bypass -File make_icon.ps1 -OutIco app.ico [-PreviewPng vorschau.png]
param([string]$OutIco, [string]$PreviewPng)
Add-Type -AssemblyName System.Drawing

function C([string]$hex) { return [System.Drawing.ColorTranslator]::FromHtml($hex) }
function P([double]$x, [double]$y) { return New-Object System.Drawing.PointF ([single]$x), ([single]$y) }

function New-RoundRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

# Sechseck-Würfel (Spitze oben) wie im BolliSoft-Logo
function Draw-HexLogo($g, [double]$cx, [double]$cy, [double]$r, [double]$s, [bool]$withB) {
    $v = @()
    foreach ($a in 270, 330, 30, 90, 150, 210) {
        $rad = $a * [Math]::PI / 180
        $v += , (P ($cx + $r * [Math]::Cos($rad)) ($cy + $r * [Math]::Sin($rad)))
    }
    $c = P $cx $cy
    $g.FillPolygon((New-Object System.Drawing.SolidBrush (C '#222c31')), [System.Drawing.PointF[]]@($c, $v[5], $v[0], $v[1]))  # oben
    $g.FillPolygon((New-Object System.Drawing.SolidBrush (C '#101518')), [System.Drawing.PointF[]]@($c, $v[3], $v[4], $v[5]))  # links
    $g.FillPolygon((New-Object System.Drawing.SolidBrush (C '#050708')), [System.Drawing.PointF[]]@($c, $v[1], $v[2], $v[3]))  # rechts
    $edge = New-Object System.Drawing.Pen (C '#58f0a8'), ([single]([Math]::Max(1, $s * 0.022)))
    $edge.LineJoin = 'Round'
    $g.DrawPolygon($edge, [System.Drawing.PointF[]]$v)
    if ($withB) {
        $font = New-Object System.Drawing.Font 'Segoe UI', ([single]($r * 1.15)), ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
        $sf = New-Object System.Drawing.StringFormat
        $sf.Alignment = 'Center'; $sf.LineAlignment = 'Center'
        $box = New-Object System.Drawing.RectangleF ([single]($cx - $r)), ([single]($cy - $r + $r * 0.06)), ([single](2 * $r)), ([single](2 * $r))
        $g.DrawString('B', $font, (New-Object System.Drawing.SolidBrush (C '#ffffff')), $box, $sf)
    }
}

function Draw-Icon([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.Clear([System.Drawing.Color]::Transparent)

    # Hintergrund: dunkle Karte wie auf der Website, feine Linie
    $m = [single]([Math]::Max(0.5, $s * 0.03))
    $bg = New-RoundRect $m $m ($s - 2 * $m) ($s - 2 * $m) ([single]($s * 0.2))
    $rect = New-Object System.Drawing.RectangleF 0, 0, $s, $s
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, (C '#151b1f'), (C '#080b0d'), 90
    $g.FillPath($grad, $bg)
    $g.DrawPath((New-Object System.Drawing.Pen (C '#263137'), ([single]([Math]::Max(1, $s * 0.015)))), $bg)

    # Monitor (helle Textfarbe)
    $light = C '#f0f4f2'
    $pw = [single]([Math]::Max(1.2, $s * 0.06))
    $pen = New-Object System.Drawing.Pen $light, $pw
    $pen.LineJoin = 'Round'
    $mon = New-RoundRect ([single]($s * 0.15)) ([single]($s * 0.17)) ([single]($s * 0.66)) ([single]($s * 0.44)) ([single]($s * 0.05))
    $g.DrawPath($pen, $mon)
    $lb = New-Object System.Drawing.SolidBrush $light
    $g.FillRectangle($lb, [single]($s * 0.435), [single]($s * 0.61), [single]($s * 0.09), [single]($s * 0.1))
    $base = New-RoundRect ([single]($s * 0.29)) ([single]($s * 0.70)) ([single]($s * 0.38)) ([single]([Math]::Max(1, $s * 0.055))) ([single]([Math]::Max(0.5, $s * 0.027)))
    $g.FillPath($lb, $base)

    # Umzugs-Pfeil in Mintgrün (Akzentfarbe der Website)
    $mint = New-Object System.Drawing.SolidBrush (C '#58f0a8')
    $cy = $s * 0.39
    $pts = @(
        (P ($s * 0.26) ($cy - $s * 0.045)), (P ($s * 0.50) ($cy - $s * 0.045)), (P ($s * 0.50) ($cy - $s * 0.12)),
        (P ($s * 0.70) $cy),
        (P ($s * 0.50) ($cy + $s * 0.12)), (P ($s * 0.50) ($cy + $s * 0.045)), (P ($s * 0.26) ($cy + $s * 0.045))
    )
    $g.FillPolygon($mint, [System.Drawing.PointF[]]$pts)

    # BolliSoft-Logo unten rechts (ab 32 px, darunter zu klein)
    if ($s -ge 32) { Draw-HexLogo $g ($s * 0.755) ($s * 0.745) ($s * 0.215) $s $true }

    $g.Dispose()
    return $bmp
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = @()
foreach ($s in $sizes) {
    $b = Draw-Icon $s
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += , $ms.ToArray()
    if ($s -eq 256 -and $PreviewPng) { $b.Save($PreviewPng, [System.Drawing.Imaging.ImageFormat]::Png) }
    if ($s -eq 32 -and $PreviewPng) { $b.Save(($PreviewPng -replace '\.png$', '_32.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    $b.Dispose()
}

$fs = [System.IO.File]::Create($OutIco)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $len = $pngs[$i].Length
    $dim = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32); $w.Write([UInt32]$len); $w.Write([UInt32]$offset)
    $offset += $len
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
"ICO geschrieben: $OutIco"
