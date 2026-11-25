param([string]$Variant = 'mono', [string]$Ico, [string]$Preview)
Add-Type -AssemblyName System.Drawing
$C = { param($a, $r, $g, $b) [System.Drawing.Color]::FromArgb($a, $r, $g, $b) }

function Squircle([double]$s, [double]$inset) {
    # superellipse (n=5): continuous corners like modern app icons, not a plain rounded rect
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $n = 5.0; $r = $s / 2 - $inset; $cx = $s / 2; $cy = $s / 2
    $pts = for ($i = 0; $i -lt 360; $i++) {
        $t = $i * [Math]::PI / 180; $c = [Math]::Cos($t); $sn = [Math]::Sin($t)
        $x = [Math]::Sign($c) * [Math]::Pow([Math]::Abs($c), 2 / $n) * $r + $cx
        $y = [Math]::Sign($sn) * [Math]::Pow([Math]::Abs($sn), 2 / $n) * $r + $cy
        New-Object System.Drawing.PointF ([single]$x), ([single]$y)
    }
    $p.AddPolygon([System.Drawing.PointF[]]$pts); $p
}

function ZPoints([double]$s, [double]$m) {
    # the Znatch Z, same geometry as the in-app mark (M14,13 H50 L14,51 H50 in a 64 box), scaled with margin
    $k = ($s - 2 * $m) / 64.0
    @((New-Object System.Drawing.PointF ([single]($m + 14 * $k)), ([single]($m + 13 * $k))),
      (New-Object System.Drawing.PointF ([single]($m + 50 * $k)), ([single]($m + 13 * $k))),
      (New-Object System.Drawing.PointF ([single]($m + 14 * $k)), ([single]($m + 51 * $k))),
      (New-Object System.Drawing.PointF ([single]($m + 50 * $k)), ([single]($m + 51 * $k))))
}

function Glow($g, [double]$x, [double]$y, [double]$rad, $color) {
    $e = New-Object System.Drawing.Drawing2D.GraphicsPath
    $e.AddEllipse([single]($x - $rad), [single]($y - $rad), [single]($rad * 2), [single]($rad * 2))
    $b = New-Object System.Drawing.Drawing2D.PathGradientBrush $e
    $b.CenterColor = $color; $b.SurroundColors = @((& $C 0 $color.R $color.G $color.B))
    $g.FillPath($b, $e)
}

function Render([int]$s, [bool]$small) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
    $inset = [Math]::Max(0.5, $s * 0.02)
    $shape = Squircle $s $inset

    if ($Variant -eq 'snatch') {
        $g.FillPath((New-Object System.Drawing.SolidBrush (& $C 255 0x10 0x10 0x14)), $shape)
        $w = if ($small) { [Math]::Max(1.8, $s * 0.12) } else { $s * 0.083 }
        # like Snatch: the mark, round caps included, fills the middle half of the icon (0.25-0.75)
        $a = 0.25 * $s + $w / 2; $b = 0.75 * $s - $w / 2; $t = 0.24 * $s + $w / 2; $u = 0.76 * $s - $w / 2
        $pts = @((New-Object System.Drawing.PointF ([single]$b), ([single]$t)), (New-Object System.Drawing.PointF ([single]$a), ([single]$t)),
                 (New-Object System.Drawing.PointF ([single]$b), ([single]$u)), (New-Object System.Drawing.PointF ([single]$a), ([single]$u)))
        $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ([single]$w)
        $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
        $g.DrawLines($pen, [System.Drawing.PointF[]]$pts)
        $g.Dispose(); return $bmp
    }
    # background: deep graphite, lighter at the top (one light source from above)
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF 0, $s), (& $C 255 0x24 0x24 0x2C), (& $C 255 0x07 0x07 0x0A)
    $g.FillPath($bg, $shape)
    $g.SetClip($shape)
    if (-not $small) {
        if ($Variant -eq 'aurora') {
            Glow $g ($s * 0.18) ($s * 0.12) ($s * 0.62) (& $C 120 0x2E 0xE6 0xD6)
            Glow $g ($s * 0.92) ($s * 0.95) ($s * 0.70) (& $C 150 0x7C 0x5C 0xFF)
        } elseif ($Variant -eq 'gradient') {
            Glow $g ($s * 0.5) ($s * 0.55) ($s * 0.55) (& $C 70 0x7C 0x5C 0xFF)
        } else {
            Glow $g ($s * 0.5) ($s * 0.0) ($s * 0.75) (& $C 46 255 255 255)
        }
    }
    $g.ResetClip()
    # lit top rim, shaded bottom rim
    if (-not $small) {
        $rim = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF 0, $s), (& $C 110 255 255 255), (& $C 0 255 255 255)
        $g.DrawPath((New-Object System.Drawing.Pen $rim, ([single]($s * 0.006))), (Squircle $s ($inset + $s * 0.003)))
    }

    # the Z: thicker at small sizes so it stays crisp (weight matched to the pixel grid)
    $m = if ($small) { $s * 0.12 } else { $s * 0.17 }
    $w = if ($small) { [Math]::Max(1.8, $s * 0.14) } else { $s * 0.085 }
    $pts = [System.Drawing.PointF[]](ZPoints $s $m)
    if (-not $small) {
        # soft contact shadow under the stroke
        $sh = New-Object System.Drawing.Pen (& $C 120 0 0 0), ([single]($w * 1.35))
        $sh.StartCap = 'Round'; $sh.EndCap = 'Round'; $sh.LineJoin = 'Round'
        $g.TranslateTransform(0, [single]($s * 0.02)); $g.DrawLines($sh, $pts); $g.ResetTransform()
    }
    $zb = switch ($Variant) {
        'gradient' {
            $lb = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF ([single]($s * 0.2)), ([single]($s * 0.2))), (New-Object System.Drawing.PointF ([single]($s * 0.8)), ([single]($s * 0.8))), (& $C 255 0x7C 0xF0 0xFF), (& $C 255 0xFF 0x2E 0x88)
            $blend = New-Object System.Drawing.Drawing2D.ColorBlend 3
            $blend.Colors = @((& $C 255 0x7C 0xF0 0xFF), (& $C 255 0x8B 0x6C 0xFF), (& $C 255 0xFF 0x4E 0x9A))
            $blend.Positions = @([single]0, [single]0.5, [single]1); $lb.InterpolationColors = $blend; $lb
        }
        default {
            New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, ([single]($s * 0.2))), (New-Object System.Drawing.PointF 0, ([single]($s * 0.85))), (& $C 255 255 255 255), (& $C 255 0xC8 0xC8 0xD2)
        }
    }
    $pen = New-Object System.Drawing.Pen $zb, ([single]$w)
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    $g.DrawLines($pen, $pts)
    $g.Dispose(); $bmp
}

function Downscale($src, [int]$s) {
    $b = New-Object System.Drawing.Bitmap $s, $s
    $g = [System.Drawing.Graphics]::FromImage($b)
    $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
    $g.DrawImage($src, 0, 0, $s, $s); $g.Dispose(); $b
}

$big = Render 1024 $false
$sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256
$imgs = foreach ($s in $sizes) { if ($s -le 32) { , (Render $s $true) } else { , (Downscale $big $s) } }

if ($Preview) {
    $pv = New-Object System.Drawing.Bitmap 420, 280
    $g = [System.Drawing.Graphics]::FromImage($pv); $g.Clear((& $C 255 0x30 0x30 0x34))
    $g.DrawImage($imgs[9], 10, 10, 256, 256)
    $g.DrawImage($imgs[7], 280, 10); $g.DrawImage($imgs[5], 280, 120); $g.DrawImage($imgs[3], 340, 120)
    $g.DrawImage($imgs[2], 280, 180); $g.DrawImage($imgs[0], 320, 184)
    $g.Clear; $g.Dispose(); $pv.Save($Preview)
}

if ($Ico) {
    $pngs = foreach ($im in $imgs) { $ms = New-Object System.IO.MemoryStream; $im.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); , $ms.ToArray() }
    $f = New-Object System.IO.BinaryWriter ([System.IO.File]::Create($Ico))
    $f.Write([uint16]0); $f.Write([uint16]1); $f.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $s = $sizes[$i]; $b = if ($s -ge 256) { 0 } else { $s }
        $f.Write([byte]$b); $f.Write([byte]$b); $f.Write([byte]0); $f.Write([byte]0)
        $f.Write([uint16]1); $f.Write([uint16]32); $f.Write([uint32]$pngs[$i].Length); $f.Write([uint32]$offset)
        $offset += $pngs[$i].Length
    }
    foreach ($p in $pngs) { $f.Write($p) }
    $f.Close()
}
