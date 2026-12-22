# Setzt PNG-Bilder zu einem beschrifteten Bogen zusammen (für Prüfrender).
#   .\pruef_montage.ps1 -Images a.png,b.png -Labels "A","B" [-RowLabels ...] [-Cols 3] [-TileWidth 480] [-Title "..."] -Out bogen.png
param(
  [Parameter(Mandatory)][string[]]$Images,
  [string[]]$Labels = @(),
  [int]$Cols = 3,
  [int]$TileWidth = 480,
  [string[]]$RowLabels = @(),
  [string]$Title = "",
  [Parameter(Mandatory)][string]$Out
)
Add-Type -AssemblyName System.Drawing

$sp = 6
$strip = if ($Labels.Count -gt 0) { 26 } else { 0 }
$left = if ($RowLabels.Count -gt 0) { 120 + $sp } else { 0 }
$top = if ($Title) { 40 } else { 0 }

$th = 320
if ($Images.Count -gt 0 -and (Test-Path $Images[0])) {
  $i0 = [Drawing.Image]::FromFile((Resolve-Path $Images[0]).Path)
  $th = [int][Math]::Round($i0.Height / $i0.Width * $TileWidth)
  $i0.Dispose()
}
$rows = [int][Math]::Ceiling($Images.Count / $Cols)
$cw = $left + $Cols * $TileWidth + ($Cols - 1) * $sp
$ch = $top + $rows * ($th + $strip) + ($rows - 1) * $sp

$bmp = New-Object Drawing.Bitmap $cw, $ch
$g = [Drawing.Graphics]::FromImage($bmp)
$g.Clear([Drawing.Color]::FromArgb(18, 18, 22))
$g.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
$g.TextRenderingHint = [Drawing.Text.TextRenderingHint]::AntiAliasGridFit
$white = New-Object Drawing.SolidBrush ([Drawing.Color]::White)
$red = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(60, 0, 0))
$fTitle = New-Object Drawing.Font "Segoe UI", 14, ([Drawing.FontStyle]::Bold)
$fText = New-Object Drawing.Font "Segoe UI", 11

function New-Rect([double]$x, [double]$y, [double]$w, [double]$h) {
  New-Object Drawing.RectangleF -ArgumentList ([single]$x), ([single]$y), ([single]$w), ([single]$h)
}

if ($Title) { $g.DrawString($Title, $fTitle, $white, (New-Rect 6 6 ($cw - 12) 32)) }

for ($i = 0; $i -lt $Images.Count; $i++) {
  $r = [Math]::Floor($i / $Cols); $c = $i % $Cols
  $x = $left + $c * ($TileWidth + $sp)
  $y = $top + $r * ($th + $strip + $sp)
  if ($c -eq 0 -and $r -lt $RowLabels.Count) {
    $g.DrawString($RowLabels[$r], $fTitle, $white, (New-Rect 6 ($y + $th / 2 - 14) 114 40))
  }
  if ($Images[$i] -eq "-") { continue }                       # bewusst leere Kachel
  if (Test-Path $Images[$i]) {
    $img = [Drawing.Image]::FromFile((Resolve-Path $Images[$i]).Path)
    $g.DrawImage($img, (New-Rect $x $y $TileWidth $th))
    $img.Dispose()
  } else {
    $g.FillRectangle($red, (New-Rect $x $y $TileWidth $th))
    $g.DrawString("fehlt", $fText, $white, (New-Rect ($x + 10) ($y + $th / 2 - 10) ($TileWidth - 20) 30))
  }
  if ($strip -gt 0 -and $i -lt $Labels.Count) {
    $g.DrawString($Labels[$i], $fText, $white, (New-Rect ($x + 4) ($y + $th + 3) ($TileWidth - 8) ($strip - 3)))
  }
}

$Out = [IO.Path]::GetFullPath($Out)
$od = Split-Path -Parent $Out
if (-not (Test-Path $od)) { New-Item -ItemType Directory -Force $od | Out-Null }
$bmp.Save($Out, [Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose(); $white.Dispose(); $red.Dispose(); $fTitle.Dispose(); $fText.Dispose()
Write-Output "Bogen: $Out ($($cw)x$($ch))"
