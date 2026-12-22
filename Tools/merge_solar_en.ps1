# Fuehrt die Uebersetzungen (Gemma, en_*.cs im Arbeitsordner) zu Loc.SolarBodies.cs zusammen.
# Nur Paare, deren deutscher Text exakt in den exportierten Quelltexten vorkommt (--solartexts [missionen]).
#   .\merge_solar_en.ps1 -Dir <ordner mit texte.txt, m_texte.txt, en_*.cs>
param([Parameter(Mandatory)][string]$Dir)
$ErrorActionPreference = "Stop"
$src = @{}
foreach ($f in @("$Dir\texte.txt", "$Dir\m_texte.txt")) { if (Test-Path $f) { foreach ($l in Get-Content $f -Encoding utf8) { $src[$l] = 1 } } }
$pairs = [ordered]@{}
$bad = 0
foreach ($f in Get-ChildItem $Dir -Filter 'en_*.cs' | Sort-Object Name) {
  foreach ($l in Get-Content $f.FullName -Encoding utf8) {
    if ($l -match '^\s*\("((?:[^"\\]|\\.)*)",\s*"((?:[^"\\]|\\.)*)"\),?\s*$') {
      $de = $matches[1].Replace('\"', '"'); $en = $matches[2]
      # angehaengte Kommas/Punkte, die im Deutschen nicht stehen, entfernen (Modellfehler)
      if (-not $de.EndsWith(",")) { $en = $en.TrimEnd(",", " ") }
      if ($de -notmatch "[\.!?]$" -and $en -match "[^\.]\.$") { $en = $en.TrimEnd(".") }
      if ($de -eq "Start") { continue }                        # globaler Begriff (Startseite) – nicht ueberschreiben
      if ($src.ContainsKey($de) -and $en.Length -gt 0) { $pairs[$de] = $en } else { $bad++ }
    }
  }
}
$missing = $src.Keys | Where-Object { -not $pairs.Contains($_) }
$sb = New-Object System.Text.StringBuilder
[void]$sb.AppendLine('namespace PrimSieb;')
[void]$sb.AppendLine('')
[void]$sb.AppendLine('/// <summary>Englische Texte der Himmelskoerper und Missionen (Typ, Infotext, Steckbrief, Ablauf, Mathematik) - Entwurf vom lokalen Modell, geprueft; erzeugt von Tools/merge_solar_en.ps1.</summary>')
[void]$sb.AppendLine('public static partial class Loc')
[void]$sb.AppendLine('{')
[void]$sb.AppendLine('    static IEnumerable<(string de, string en)> SolarBodyEntries() => new (string, string)[]')
[void]$sb.AppendLine('    {')
foreach ($k in $pairs.Keys) {
  $de = $k.Replace('\', '\\').Replace('"', '\"')
  $en = $pairs[$k]
  [void]$sb.AppendLine("        (`"$de`", `"$en`"),")
}
[void]$sb.AppendLine('    };')
[void]$sb.AppendLine('}')
[IO.File]::WriteAllText("$PSScriptRoot\..\Loc.SolarBodies.cs", $sb.ToString(), (New-Object Text.UTF8Encoding($true)))
"Paare: $($pairs.Count)  verworfen: $bad  ohne Uebersetzung: $($missing.Count)"
$missing | Select-Object -First 10
