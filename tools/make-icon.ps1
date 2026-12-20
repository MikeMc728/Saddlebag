# Draws the Saddlebag icon (a leather saddlebag with an envelope flap) and writes a multi-size .ico.
# Usage: powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1
param([string]$Out = "$PSScriptRoot\..\src\Saddlebag.App\Assets\saddlebag.ico")

Add-Type -AssemblyName System.Drawing

function Draw([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $u = $s / 32.0

    function RoundRect($x, $y, $w, $h, $r) {
        $p = New-Object System.Drawing.Drawing2D.GraphicsPath
        $d = $r * 2
        $p.AddArc($x, $y, $d, $d, 180, 90)
        $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
        $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
        $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
        $p.CloseFigure()
        return $p
    }

    # bag body
    $body = RoundRect (3*$u) (7*$u) (26*$u) (22*$u) (5*$u)
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 139, 84, 45))), $body)
    # flap (envelope V)
    $flap = New-Object System.Drawing.Drawing2D.GraphicsPath
    $flap.AddLine((3*$u), (9*$u), (16*$u), (19*$u))
    $flap.AddLine((16*$u), (19*$u), (29*$u), (9*$u))
    $flap.AddLine((29*$u), (9*$u), (29*$u), (7.5*$u))
    $flap.AddArc((24*$u), (7*$u), (5*$u), (5*$u), 0, -90)
    $flap.AddLine((26.5*$u), (7*$u), (5.5*$u), (7*$u))
    $flap.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 181, 118, 66))), $flap)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 250, 235, 215)), ([Math]::Max(1, 1.6*$u))
    $pen.LineJoin = 'Round'
    $g.DrawLine($pen, (4*$u), (9.5*$u), (16*$u), (19*$u))
    $g.DrawLine($pen, (16*$u), (19*$u), (28*$u), (9.5*$u))
    # buckle
    $g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 230, 190, 90))), (14*$u), (17.5*$u), (4*$u), (5*$u))
    $g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 139, 84, 45))), (15.2*$u), (18.8*$u), (1.6*$u), (2.4*$u))
    # handle strap
    $strap = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 101, 60, 30)), ([Math]::Max(1, 2.2*$u))
    $g.DrawArc($strap, (10*$u), (1.5*$u), (12*$u), (11*$u), 180, 180)
    $g.Dispose()
    return $bmp
}

$sizes = 16, 24, 32, 48, 64, 128, 256
# 256 as PNG (Vista+); smaller sizes as classic 32-bit DIBs so every icon loader can read them.
function ToDib([System.Drawing.Bitmap]$b) {
    $s = $b.Width
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter $ms
    $bw.Write([UInt32]40); $bw.Write([Int32]$s); $bw.Write([Int32]($s * 2)); $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]0); $bw.Write([UInt32]0); $bw.Write([Int32]0); $bw.Write([Int32]0); $bw.Write([UInt32]0); $bw.Write([UInt32]0)
    for ($y = $s - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $s; $x++) {
            $c = $b.GetPixel($x, $y)
            $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A)
        }
    }
    $maskRow = [int]([Math]::Ceiling($s / 32.0) * 4)
    $bw.Write((New-Object byte[] ($maskRow * $s)))   # AND mask unused with alpha
    $bw.Flush()
    return ,$ms.ToArray()
}
$pngs = foreach ($s in $sizes) {
    $b = Draw $s
    if ($s -ge 256) {
        $ms = New-Object System.IO.MemoryStream
        $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $b.Save("$env:TEMP\saddlebag-icon-256.png", [System.Drawing.Imaging.ImageFormat]::Png)
        $bytes = $ms.ToArray()
    } else { $bytes = ToDib $b }
    $b.Dispose()
    ,$bytes
}

New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
$fs = [System.IO.File]::Create($Out)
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
"Wrote $Out"
