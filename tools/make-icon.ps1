param([string]$Out)
Add-Type -AssemblyName System.Drawing

function New-RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function Render([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)

    # Battery body (vertical), cap on top
    $bw = $s * 0.56; $bh = $s * 0.80
    $bx = ($s - $bw) / 2; $by = $s * 0.14
    $stroke = [Math]::Max(1.5, $s * 0.07)
    $capW = $bw * 0.40; $capH = $s * 0.08
    $cap = New-RoundRect (($s - $capW) / 2) ($by - $capH + 1) $capW $capH ([Math]::Max(1, $capH * 0.35))
    $dark = [System.Drawing.Color]::FromArgb(255, 40, 44, 52)
    $g.FillPath((New-Object System.Drawing.SolidBrush $dark), $cap)
    $body = New-RoundRect $bx $by $bw $bh ([Math]::Max(2, $s * 0.10))
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 250, 250, 250))), $body)
    $g.DrawPath((New-Object System.Drawing.Pen $dark, $stroke), $body)

    # Charge fill (bottom ~70%)
    $inset = $stroke * 1.35
    $fh = ($bh - 2 * $inset) * 0.70
    $fill = New-RoundRect ($bx + $inset) ($by + $bh - $inset - $fh) ($bw - 2 * $inset) $fh ([Math]::Max(1, $s * 0.04))
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 16, 185, 129))), $fill)

    # Lightning bolt
    if ($s -ge 24) {
        $cx = $s / 2; $cy = $by + $bh / 2
        $u = $s * 0.075
        $pts = @(
            (New-Object System.Drawing.PointF ($cx + 0.6 * $u), ($cy - 3.6 * $u)),
            (New-Object System.Drawing.PointF ($cx - 1.8 * $u), ($cy + 0.4 * $u)),
            (New-Object System.Drawing.PointF ($cx - 0.1 * $u), ($cy + 0.4 * $u)),
            (New-Object System.Drawing.PointF ($cx - 0.6 * $u), ($cy + 3.6 * $u)),
            (New-Object System.Drawing.PointF ($cx + 1.8 * $u), ($cy - 0.6 * $u)),
            (New-Object System.Drawing.PointF ($cx + 0.1 * $u), ($cy - 0.6 * $u))
        )
        $g.FillPolygon((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 255, 255, 255))), $pts)
        $g.DrawPolygon((New-Object System.Drawing.Pen $dark, ([Math]::Max(1, $s * 0.02))), $pts)
    }
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    if ($s -ge 256) {
        # Large frame as PNG (Vista+ format)
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    } else {
        # Small frames as classic 32-bit DIB so every icon reader can decode them
        $bw = New-Object System.IO.BinaryWriter $ms
        $bw.Write([UInt32]40); $bw.Write([Int32]$s); $bw.Write([Int32]($s * 2))
        $bw.Write([UInt16]1); $bw.Write([UInt16]32); $bw.Write([UInt32]0)
        $maskStride = [int]([Math]::Ceiling($s / 32.0) * 4)
        $bw.Write([UInt32]($s * $s * 4 + $maskStride * $s))
        $bw.Write([Int32]0); $bw.Write([Int32]0); $bw.Write([UInt32]0); $bw.Write([UInt32]0)
        for ($y = $s - 1; $y -ge 0; $y--) {
            for ($x = 0; $x -lt $s; $x++) {
                $c = $bmp.GetPixel($x, $y)
                $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A)
            }
        }
        $bw.Write((New-Object byte[] ($maskStride * $s)))
        $bw.Flush()
    }
    $bmp.Dispose()
    return , $ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = foreach ($s in $sizes) { , (Render $s) }

$fs = [System.IO.File]::Create($Out)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $len = $images[$i].Length
    $w.Write([byte]($(if ($s -ge 256) { 0 } else { $s }))); $w.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$len); $w.Write([UInt32]$offset)
    $offset += $len
}
foreach ($img in $images) { $w.Write($img) }
$w.Close()
