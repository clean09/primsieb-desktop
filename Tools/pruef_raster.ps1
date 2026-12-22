# Raster Masse × Zeitpunkt: je Masse 5 Phasen (gleichmäßig über die Phasen ab Hauptreihe verteilt),
# damit man sieht, ob Größe und Farbe zur Fusionsphase passen.
#   .\pruef_raster.ps1 [-Masses 0.3,1,8,25] [-Z 0.014] [-Name raster]
param(
  [double[]]$Masses = @(0.3, 1, 8, 25), [double]$Z = 0.014, [double]$Rot = 0.1,
  [int]$Points = 5, [string]$Name = "raster", [int]$W = 480, [int]$H = 300,
  [string]$OutDir = "$PSScriptRoot\..\..\Pruefung"
)
$ErrorActionPreference = "Stop"
$exe = "$PSScriptRoot\..\bin\Release\net9.0-windows\win-x64\PrimSieb.exe"
$ic = [Globalization.CultureInfo]::InvariantCulture
$dir = Join-Path $OutDir $Name
New-Item -ItemType Directory -Force $dir | Out-Null

$imgs = @(); $labels = @(); $rows = @()
foreach ($m in $Masses) {
  $ms = $m.ToString($ic)
  $segFile = Join-Path $dir "segs_$ms.txt"
  Start-Process -FilePath $exe -ArgumentList @("--lifesegs", "m=$ms", "z=$($Z.ToString($ic))", "rot=$($Rot.ToString($ic))", $segFile) -Wait -NoNewWindow
  $segs = Get-Content $segFile -Encoding UTF8 | Where-Object { $_ -match '^\d+;' } | ForEach-Object {
    $p = $_ -split ';'; [pscustomobject]@{ I = [int]$p[0]; Name = $p[1]; Look = $p[2]; Group = [int]$p[3]; R = $p[4]; T = $p[5] }
  }
  $cand = @($segs | Where-Object { $_.Group -ge 1 -and $_.Look -ne 'Nothing' })
  $n = $cand.Count
  $pick = @(); for ($k = 0; $k -lt $Points; $k++) { $s = $cand[[int][Math]::Round($k * ($n - 1) / [Math]::Max($Points - 1, 1))]; if ($pick -notcontains $s) { $pick += $s } }
  while ($pick.Count -lt $Points) { $pick += $null }
  $rows += "$ms Msun"
  $c = 0
  foreach ($s in $pick) {
    if ($null -eq $s) { $imgs += "-"; $labels += ""; continue }
    $nm = "m$($ms)_s$($s.I)"
    Start-Process -FilePath $exe -ArgumentList @("--lifeshot", "m=$ms", "z=$($Z.ToString($ic))", "rot=$($Rot.ToString($ic))",
      "seg=$($s.I)", "f=0.5", "cut=0", "w=$W", "h=$H", "name=$nm", (Join-Path $dir "$nm.txt")) -Wait -NoNewWindow
    $imgs += (Join-Path $dir "$nm.png")
    $labels += "$($s.Name)  R=$($s.R) T=$($s.T)K"
    $c++
  }
}
& "$PSScriptRoot\pruef_montage.ps1" -Images $imgs -Labels $labels -RowLabels $rows -Cols $Points -TileWidth $W `
  -Title "$Name  (Z=$Z)  Masse x Phase" -Out (Join-Path $OutDir "$Name.png")
