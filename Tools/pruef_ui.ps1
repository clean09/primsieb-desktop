# Oberflaeche pruefen: alle Seiten im Ruhezustand je Design als Bilder (prim\Pruefung\ui_<design>)
# Aufruf: Tools\pruef_ui.ps1 [-Designs nebel,labor]
param([string[]]$Designs = @('nebel', 'studio', 'observatorium', 'labor', 'papier'))
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root 'bin\Release\net9.0-windows\win-x64\PrimSieb.exe'
$out = Join-Path (Split-Path $root -Parent) 'Pruefung'
foreach ($d in $Designs) {
    $dir = Join-Path $out "ui_$d"
    Remove-Item $dir -Recurse -ErrorAction SilentlyContinue
    # echte Ergebnisse mitnehmen (Bestenliste, Bestwerte), die Konfiguration bleibt im Test unangetastet
    New-Item -ItemType Directory -Force $dir | Out-Null
    $sc = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'PrimSieb\scores.jsonl'
    if (Test-Path $sc) { Copy-Item $sc $dir }
    $env:PRIMSIEB_THEME = $d
    $p = Start-Process $exe -ArgumentList '--shot', $dir, 'pages' -PassThru
    $p.WaitForExit(180000) | Out-Null
    Write-Output "$d : $((Get-ChildItem $dir -Filter *.png).Count) Bilder"
}
Remove-Item Env:PRIMSIEB_THEME

