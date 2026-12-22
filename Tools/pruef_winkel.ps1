# Rendert einen Sternzustand aus 6 Blickwinkeln (4 rundum, oben, unten) und setzt sie zu einem Bogen zusammen.
#   .\pruef_winkel.ps1 -M 1 -Seg 3 [-F 0.5] [-Z 0.014] [-Cut 0] [-Name sonne_hr]
#   (statt -Seg geht -Prog 0..1 über das ganze Leben)
param(
  [double]$M = 1, [double]$Z = 0.014, [double]$Rot = 0.1, [double]$Comp = 0, [double]$Sep = 0,
  [int]$Seg = -1, [double]$F = 0.5, [double]$Prog = 0.5,
  [int]$Cut = 0, [string]$Name = "winkel",
  [int]$W = 640, [int]$H = 360,
  [string]$OutDir = "$PSScriptRoot\..\..\Pruefung"
)
$ErrorActionPreference = "Stop"
$exe = "$PSScriptRoot\..\bin\Release\net9.0-windows\win-x64\PrimSieb.exe"
$ic = [Globalization.CultureInfo]::InvariantCulture
$dir = Join-Path $OutDir $Name
New-Item -ItemType Directory -Force $dir | Out-Null

$views = @(
  @{ n = "vorn";   yaw = 0.6;            pitch = 0.22 },
  @{ n = "rechts"; yaw = 0.6 + 1.5708;   pitch = 0.22 },
  @{ n = "hinten"; yaw = 0.6 + 3.1416;   pitch = 0.22 },
  @{ n = "links";  yaw = 0.6 + 4.7124;   pitch = 0.22 },
  @{ n = "oben";   yaw = 0.6;            pitch = 1.35 },
  @{ n = "unten";  yaw = 0.6;            pitch = -0.9 }
)
$imgs = @(); $labels = @()
foreach ($v in $views) {
  $a = @("--lifeshot", "m=$($M.ToString($ic))", "z=$($Z.ToString($ic))", "rot=$($Rot.ToString($ic))",
         "yaw=$($v.yaw.ToString($ic))", "pitch=$($v.pitch.ToString($ic))", "cut=$Cut", "w=$W", "h=$H", "name=$($v.n)")
  if ($Seg -ge 0) { $a += "seg=$Seg"; $a += "f=$($F.ToString($ic))" } else { $a += "prog=$($Prog.ToString($ic))" }
  if ($Comp -gt 0) { $a += "comp=$($Comp.ToString($ic))"; $a += "sep=$($Sep.ToString($ic))" }
  $log = Join-Path $dir "$($v.n).txt"
  $a += $log
  Start-Process -FilePath $exe -ArgumentList $a -Wait -NoNewWindow
  $imgs += (Join-Path $dir "$($v.n).png")
  $info = if (Test-Path $log) { (Get-Content $log -Encoding UTF8 | Select-Object -First 1) -replace ' · .*', '' } else { "?" }
  $labels += "$($v.n): $info"
}
& "$PSScriptRoot\pruef_montage.ps1" -Images $imgs -Labels $labels -Cols 3 -TileWidth $W `
  -Title "$Name  (M=$M, Z=$Z, seg=$Seg f=$F)" -Out (Join-Path $OutDir "$Name.png")
