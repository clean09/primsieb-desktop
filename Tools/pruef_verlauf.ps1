# Bildreihe über einen Abschnitt des Lebens (z. B. über Phasengrenzen), um fließende Übergänge zu prüfen.
#   .\pruef_verlauf.ps1 -M 1 -From 2.6 -To 7.5 [-N 10] [-Cut 1] [-Name sonne_verlauf]
#   From/To in Phasen-Einheiten (Phase k + Anteil), wie in --lifesegs.
param(
  [double]$M = 1, [double]$Z = 0.014, [double]$Rot = 0.1,
  [double]$From = 2.5, [double]$To = 7.5, [int]$N = 10, [int]$Cut = 0,
  [string]$Name = "verlauf", [int]$W = 480, [int]$H = 300, [int]$Cols = 5,
  [string]$OutDir = "$PSScriptRoot\..\..\Pruefung"
)
$ErrorActionPreference = "Stop"
$exe = "$PSScriptRoot\..\bin\Release\net9.0-windows\win-x64\PrimSieb.exe"
$ic = [Globalization.CultureInfo]::InvariantCulture
$dir = Join-Path $OutDir $Name
New-Item -ItemType Directory -Force $dir | Out-Null
$imgs = @(); $labels = @()
for ($i = 0; $i -lt $N; $i++) {
  $u = $From + ($To - $From) * $i / [Math]::Max($N - 1, 1)
  $k = [Math]::Floor($u); $f = $u - $k
  $nm = "v$i"
  Start-Process -FilePath $exe -ArgumentList @("--lifeshot", "m=$($M.ToString($ic))", "z=$($Z.ToString($ic))", "rot=$($Rot.ToString($ic))",
    "seg=$k", "f=$($f.ToString($ic))", "cut=$Cut", "w=$W", "h=$H", "name=$nm", (Join-Path $dir "$nm.txt")) -Wait -NoNewWindow
  $imgs += (Join-Path $dir "$nm.png")
  $info = (Get-Content (Join-Path $dir "$nm.txt") -Encoding UTF8 | Select-Object -First 1) -replace ' · .*', ''
  $labels += ("u={0:0.00} {1}" -f $u, $info)
}
& "$PSScriptRoot\pruef_montage.ps1" -Images $imgs -Labels $labels -Cols $Cols -TileWidth $W `
  -Title "$Name  (M=$M, u $From .. $To)" -Out (Join-Path $OutDir "$Name.png")
