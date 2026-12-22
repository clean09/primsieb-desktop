# Testbilder Sonnensystem: mehrere Ansichten, einzeln + Kontaktbogen
#   .\pruef_solar.ps1 [-Set basis] [-W 960] [-H 540]
param([string]$Set = "basis", [int]$W = 960, [int]$H = 540, [string]$OutDir = "$PSScriptRoot\..\..\Pruefung\solar")
$ErrorActionPreference = "Stop"
$exe = "$PSScriptRoot\..\bin\Release\net9.0-windows\win-x64\PrimSieb.exe"
New-Item -ItemType Directory -Force $OutDir | Out-Null
$sets = @{
  basis = @(
    "name=erde target=Erde dist=25000 syaw=0.5 pitch=0.25",
    "name=mond target=Mond dist=6000 syaw=1.3 pitch=0.1",
    "name=sonne target=Sonne dist=3500000 syaw=0.5 pitch=0.2",
    "name=mars target=Mars dist=14000 syaw=0.5 pitch=0.2",
    "name=jupiter target=Jupiter dist=300000 syaw=0.4 pitch=0.15",
    "name=saturn target=Saturn dist=420000 syaw=0.5 pitch=-0.35",
    "name=uranus target=Uranus dist=110000 syaw=0.5 pitch=0.3",
    "name=neptun target=Neptun dist=100000 syaw=0.5 pitch=0.2",
    "name=pluto target=Pluto dist=5000 syaw=0.4 pitch=0.2",
    "name=innen target=Sonne dist=500000000 syaw=0.5 pitch=0.9",
    "name=aussen target=Sonne dist=12000000000 syaw=0.5 pitch=0.7",
    "name=komet target=Halley date=1986-02-20 dist=40000000 syaw=1.6 pitch=0.3"
  )
  monde = @(
    "name=io target=Io dist=6000 syaw=0.4",
    "name=europa target=Europa dist=5500 syaw=0.4",
    "name=ganymed target=Ganymed dist=9000 syaw=0.4",
    "name=kallisto target=Kallisto dist=8000 syaw=0.4",
    "name=titan target=Titan dist=9000 syaw=0.4",
    "name=enceladus target=Enceladus dist=900 syaw=0.4 pitch=-0.4",
    "name=iapetus target=Iapetus dist=2800 syaw=1.6",
    "name=triton target=Triton dist=4500 syaw=0.4 pitch=-0.4",
    "name=phobos target=Phobos dist=60 syaw=0.4",
    "name=vesta target=Vesta dist=1100 syaw=0.4 pitch=-0.5",
    "name=67p target=Tschurjumow-Gerassimenko dist=10 syaw=0.6",
    "name=charon target=Charon dist=2500 syaw=0.4 pitch=0.5"
  )
}
$ic = [Globalization.CultureInfo]::InvariantCulture
$files = @()
foreach ($v in $sets[$Set]) {
  $a = @("--solarshot") + ($v -split " ") + @("w=$W", "h=$H", "$OutDir\out.txt")
  if ($v -notmatch "date=") { $a = @("--solarshot", "date=2026-10-23T12:00") + ($v -split " ") + @("w=$W", "h=$H", "$OutDir\out.txt") }
  Start-Process -FilePath $exe -ArgumentList $a -Wait -NoNewWindow
  $n = ($v -split " " | Where-Object { $_ -like "name=*" }) -replace "name=", ""
  $files += "$OutDir\$n.png"
  Get-Content "$OutDir\out.txt" -Tail 1
}
Add-Type -AssemblyName System.Drawing
$cols = 4; $tw = 480; $th = [int]($tw * $H / $W)
$rows = [math]::Ceiling($files.Count / $cols)
$bmp = New-Object Drawing.Bitmap ($cols * $tw), ($rows * $th)
$g = [Drawing.Graphics]::FromImage($bmp); $g.Clear([Drawing.Color]::Black)
$font = New-Object Drawing.Font "Segoe UI", 11
for ($i = 0; $i -lt $files.Count; $i++) {
  if (-not (Test-Path $files[$i])) { continue }
  $im = [Drawing.Image]::FromFile($files[$i])
  $x = ($i % $cols) * $tw; $y = [math]::Floor($i / $cols) * $th
  $g.DrawImage($im, $x, $y, $tw, $th); $im.Dispose()
  $g.DrawString([IO.Path]::GetFileNameWithoutExtension($files[$i]), $font, [Drawing.Brushes]::White, $x + 6, $y + 4)
}
$bmp.Save("$OutDir\bogen_$Set.png"); $g.Dispose(); $bmp.Dispose()
"Bogen: $OutDir\bogen_$Set.png"
