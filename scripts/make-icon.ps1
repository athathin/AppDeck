# Draws AppDeck's icon (four rounded app tiles filling the icon, one of them warm) as icon-256.png + a multi-size icon.ico.
# -Beta draws AppDeck Beta's (orange tiles, one purple) as beta-icon-256.png + beta-icon.ico.
param([string]$Out = (Join-Path $PSScriptRoot '..\AppDeck\Assets'), [switch]$Beta)
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

function Add-Rounded($path, [float]$x, [float]$y, [float]$w, [float]$r) {
  $d = 2 * $r
  $path.AddArc($x, $y, $d, $d, 180, 90); $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
  $path.AddArc($x + $w - $d, $y + $w - $d, $d, $d, 0, 90); $path.AddArc($x, $y + $w - $d, $d, $d, 90, 90)
  $path.CloseFigure()
}

function New-Frame([int]$s) {
  $bmp = New-Object System.Drawing.Bitmap $s, $s
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.Clear([System.Drawing.Color]::Transparent)
  $f = $s / 256.0
  $gap = [Math]::Max(1, 16 * $f); $tile = ($s - $gap) / 2; $r = [Math]::Max(1, 30 * $f)
  if ($Beta) {
    $purple = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF 0, $s), ([System.Drawing.Color]::FromArgb(255, 0xFF, 0xA9, 0x4D)), ([System.Drawing.Color]::FromArgb(255, 0xF0, 0x6A, 0x24))
    $warm = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0x8F, 0x74, 0xFF))
  } else {
  $purple = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF 0, $s), ([System.Drawing.Color]::FromArgb(255, 0x9A, 0x82, 0xFF)), ([System.Drawing.Color]::FromArgb(255, 0x62, 0x3F, 0xF0))
  $warm = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0xFF, 0xD3, 0x6E))
  }
  foreach ($cell in @(@(0, 0), @(1, 0), @(0, 1), @(1, 1))) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    Add-Rounded $p ([float]($cell[0] * ($tile + $gap))) ([float]($cell[1] * ($tile + $gap))) ([float]$tile) ([float]$r)
    $g.FillPath($(if ($cell[0] -eq 1 -and $cell[1] -eq 0) { $warm } else { $purple }), $p)
  }
  $g.Dispose(); $bmp
}

$prefix = if ($Beta) { 'beta-' } else { '' }
$big = New-Frame 256; $big.Save((Join-Path $Out "${prefix}icon-256.png"), [System.Drawing.Imaging.ImageFormat]::Png)
$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) { $ms = New-Object IO.MemoryStream; (New-Frame $s).Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); ,$ms.ToArray() }
$fs = [IO.File]::Create((Join-Path $Out "${prefix}icon.ico")); $w = New-Object IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $d = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
  $w.Write([byte]$d); $w.Write([byte]$d); $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32)
  $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset); $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
"icon written to $Out"
