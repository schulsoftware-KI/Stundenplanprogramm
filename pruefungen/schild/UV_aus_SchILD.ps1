# =====================================================================
#  UV_aus_SchILD.ps1 - Unterrichtsverteilung (GPU002.TXT) aus einem SchILD-NRW-3-Export erzeugen
#  (Vorschlag claude/UV-aus-SchILD_Vorschlag.md, Entscheidungen 380-386; Ziel weiterbau/z64)
#
#  Zweck: Fuer die Testschule Echt (Server 2) einen Stundenplan bauen, dessen Klassen, Kurse, Faecher und
#  Kuerzel genau zu den SchILD-Musterdaten passen. SchILD liefert keine fertige Unterrichtsverteilung; sie steckt
#  aber im Export:
#    - Kurse.dat                     Kurse mit Fach, Kursart, Wochenstunden, Kursleiter (Oberstufe und Sek I)
#    - SchuelerLeistungsdaten.dat    Zeilen ohne Kurs = Unterricht im Klassenverband (Klasse, Fach, Fachlehrer)
#    - SchuelerBasisdaten.dat        nur fuer die Klasse jedes Schuelers (Leistungsdaten nennen keine Klasse)
#  Ergebnis: GPU002.TXT im Untis-Format; der Desktop liest sie mit Knopf 6 "UV als GPU importieren"
#  ("Ueberschreiben") in das Blatt UV der Plandatei ein. Dazu ein Bericht nur mit Zahlen, Kuerzeln und Faechern.
#
#  Datenschutz: Die Exporte gelten als echte Daten (SchILD3_Testumgebung). Das Skript liest Schuelernamen nur im
#  Speicher, um Klasse und Kurs zusammenzufuehren; in GPU002.TXT und Bericht stehen keine Schuelerdaten.
#  Quell- und Zielordner duerfen nicht in OneDrive liegen (Abbruch).
#
#  Aufruf (Windows PowerShell 5.1 oder PowerShell 7), z. B. aus dem Ordner z64:
#    powershell -ExecutionPolicy Bypass -File .\pruefungen\schild\UV_aus_SchILD.ps1 -Ordner C:\Vertretung\SchILD3-Muster_2026-11-23
#  Angaben:
#    -Ordner     SchILD-Export (Pflicht)
#    -Ziel       Zielordner (Standard C:\Vertretung\Testschule_Echt)
#    -Jahr, -Abschnitt   Lernabschnitt (Standard: der haeufigste in Kurse.dat)
#    -OhneSchienen  Oberstufenkurse NICHT nach der Spalte "Schienen" koppeln (Standard: koppeln - je Stufe, Schiene und
#                   Wochenstunden eine U-Nr, KKK = <Stufe>-<Schiene>, damit Teile einer Schiene parallel liegen duerfen)
#    -Schienen   (aelter, ohne Wirkung - Koppeln ist jetzt Standard)
#    -OhneSchaetzung  Klassenunterricht ohne Wochenstunden weglassen (Standard: Stunden schaetzen, Spalte Text)
#    -ErsteUNr   erste U-Nr (Standard 1)
#  Die Datei ist bewusst nur ASCII (Windows PowerShell 5.1 liest Skripte ohne BOM als ANSI).
# =====================================================================
param(
  [Parameter(Mandatory = $true)][string]$Ordner,
  [string]$Ziel = "C:\Vertretung\Testschule_Echt",
  [string]$Jahr = "",
  [string]$Abschnitt = "",
  [switch]$Schienen,
  [switch]$OhneSchienen,
  [switch]$OhneSchaetzung,
  [int]$ErsteUNr = 1
)

Set-StrictMode -Version 2
$Koppeln = -not $OhneSchienen
$ErrorActionPreference = "Stop"

# ---------------------------------------------------------------------
#  Hilfen
# ---------------------------------------------------------------------

function Abbruch([string]$text) {
  Write-Host ""
  Write-Host ("ABBRUCH: " + $text) -ForegroundColor Red
  exit 1
}

# Spaltenkopf vergleichbar machen: klein, Leerraum zusammengefasst, Punkt am Ende weg ("Wochenstd." = "wochenstd")
function Norm([string]$s) {
  $t = ($s -replace '\s+', ' ').Trim().ToLowerInvariant()
  if ($t.EndsWith(".")) { $t = $t.Substring(0, $t.Length - 1).Trim() }
  return $t
}

# Textdatei lesen: UTF-8 mit BOM, sonst gueltiges UTF-8, sonst Windows-1252
function LiesText([string]$pfad) {
  $bytes = [IO.File]::ReadAllBytes($pfad)
  if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
    return [Text.Encoding]::UTF8.GetString($bytes, 3, $bytes.Length - 3)
  }
  try {
    $streng = New-Object System.Text.UTF8Encoding($false, $true)
    return $streng.GetString($bytes)
  } catch {
    return [Text.Encoding]::GetEncoding(1252).GetString($bytes)
  }
}

# Eine .dat-Datei (Trenner |, erste Zeile = Kopf) als Tabelle: Kopf (normiert -> Spalte) und Zeilen (string[])
function LiesDat([string]$name, [bool]$pflicht) {
  $pfad = Join-Path $Ordner $name
  if (-not (Test-Path -LiteralPath $pfad)) {
    if ($pflicht) { Abbruch ("Datei fehlt: " + $pfad) }
    return $null
  }
  $zeilen = (LiesText $pfad) -split "`r?`n"
  if ($zeilen.Count -lt 1 -or $zeilen[0].Trim().Length -eq 0) { Abbruch ("Datei ohne Kopfzeile: " + $name) }
  $kopf = @{}
  $teile = $zeilen[0].Split('|')
  for ($i = 0; $i -lt $teile.Length; $i++) {
    $k = Norm $teile[$i]
    if ($k.Length -gt 0 -and -not $kopf.ContainsKey($k)) { $kopf[$k] = $i }
  }
  $daten = New-Object System.Collections.Generic.List[object]
  for ($z = 1; $z -lt $zeilen.Count; $z++) {
    if ($zeilen[$z].Trim().Length -eq 0) { continue }
    $daten.Add([string[]]$zeilen[$z].Split('|'))
  }
  return [pscustomobject]@{ Name = $name; Kopf = $kopf; Zeilen = $daten }
}

function Spalte($tab, [string]$kopf, [bool]$pflicht) {
  $k = Norm $kopf
  if ($tab.Kopf.ContainsKey($k)) { return [int]$tab.Kopf[$k] }
  if ($pflicht) { Abbruch ("Spalte '" + $kopf + "' fehlt in " + $tab.Name) }
  return -1
}

function Wert([string[]]$zeile, [int]$i) {
  if ($i -lt 0 -or $i -ge $zeile.Length) { return "" }
  return $zeile[$i].Trim()
}

# Wochenstunden "3", "3,0", "3.0" -> 3 (sonst 0)
function Stunden([string]$s) {
  $t = $s.Trim().Replace(',', '.')
  $d = 0.0
  if ([double]::TryParse($t, [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$d)) {
    return [int][Math]::Round($d)
  }
  return 0
}

# Person ohne Namen im Ergebnis: Nachname ohne "#Klasse", Vorname, Geburtsdatum (T.M.JJJJ ohne fuehrende Nullen)
function Person([string]$nach, [string]$vor, [string]$geb) {
  $n = $nach
  $p = $n.IndexOf('#')
  if ($p -ge 0) { $n = $n.Substring(0, $p) }
  $g = $geb.Trim()
  $t = $g.Split('.')
  if ($t.Length -eq 3) {
    $a = 0; $b = 0; $c = 0
    if ([int]::TryParse($t[0], [ref]$a) -and [int]::TryParse($t[1], [ref]$b) -and [int]::TryParse($t[2], [ref]$c)) {
      $g = "$a.$b.$c"
    }
  }
  return ($n.Trim().ToUpperInvariant() + "|" + $vor.Trim().ToUpperInvariant() + "|" + $g)
}

# Text fuer GPU002: Trennzeichen und Anfuehrungszeichen duerfen nicht vorkommen
function Feld([string]$s) {
  if ($null -eq $s -or $s.Length -eq 0) { return "" }
  return '"' + ($s -replace '[;"]', '_') + '"'
}

function IstOberstufe([string]$jg) {
  return ($jg.Trim().ToUpperInvariant() -match '^(EF|Q1|Q2|E1|E2|Q3|Q4|11|12|13)$')
}

# Kursart aus Kurse.dat -> Kennung im Plan-Fach ("D G1", "M L2", "E Ver1"); unbekannt -> "K"
function ArtKennung([string]$art) {
  switch ($art.Trim().ToUpperInvariant()) {
    "LK" { return "L" }
    "GK" { return "G" }
    "ZK" { return "ZK" }
    "VTF" { return "Ver" }
    "PJK" { return "PJ" }
    default { return "K" }
  }
}

function OhneLeer([string]$s) { return ($s -replace '\s', '') }

function JahrgangVon([string]$kla) {
  if ($kla -match '^(\d{2})') { return $matches[1] }
  return $kla.ToUpperInvariant()
}

# Sek I: Gruppen, die in einem Jahrgang parallel liegen duerfen (gleiche KKK): Religion/Philosophie, Wahlpflicht,
# zweite bzw. dritte Fremdsprache (Fach mit Ziffer, z. B. F7, L7). Sonst leer.
function ParallelKennung([string]$jg, [string]$fach) {
  $f = $fach.Trim().ToUpperInvariant()
  if ($f -in @("ER", "KR", "PP", "PL", "IR", "RK", "EV", "ORR", "JR")) { return ($jg + "-REL") }
  if ($f -match '^WP') { return ($jg + "-WP") }
  if ($f -match '^[A-Z]{1,2}[5-9]$') { return ($jg + "-SPR") }
  return ""
}

# ---------------------------------------------------------------------
#  Ordner pruefen
# ---------------------------------------------------------------------

Write-Host "UV aus SchILD - GPU002.TXT fuer die Testschule Echt"
if (-not (Test-Path -LiteralPath $Ordner -PathType Container)) { Abbruch ("Ordner nicht gefunden: " + $Ordner) }
$Ordner = (Resolve-Path -LiteralPath $Ordner).Path
if ($Ordner -match 'OneDrive' -or $Ziel -match 'OneDrive') {
  Abbruch "Quelle bzw. Ziel liegt in OneDrive. SchILD-Exporte gelten als echte Daten - bitte z. B. C:\Vertretung\... benutzen."
}
if (-not (Test-Path -LiteralPath $Ziel -PathType Container)) { Abbruch ("Zielordner nicht gefunden: " + $Ziel) }
$Ziel = (Resolve-Path -LiteralPath $Ziel).Path
$istPseudo = Test-Path -LiteralPath (Join-Path $Ordner "PSEUDODATEN.json")

# ---------------------------------------------------------------------
#  Dateien lesen
# ---------------------------------------------------------------------

$kurse = LiesDat "Kurse.dat" $true
$leist = LiesDat "SchuelerLeistungsdaten.dat" $true
$basis = LiesDat "SchuelerBasisdaten.dat" $true

if ((Spalte $kurse "Klasse" $false) -lt 0) {
  Abbruch "Kurse.dat hat das alte Format (ohne Spalte 'Klasse'). SchILD-NRW 3 exportiert das neue Format - bitte neu exportieren."
}
$kBez = Spalte $kurse "KursBez" $true
$kKla = Spalte $kurse "Klasse" $true
$kJahr = Spalte $kurse "Jahr" $true
$kAbs = Spalte $kurse "Abschnitt" $true
$kJg = Spalte $kurse "Jahrgang" $true
$kFach = Spalte $kurse "Fach" $true
$kArt = Spalte $kurse "Kursart" $true
$kWst = Spalte $kurse "Wochenstd." $true
$kLeit = Spalte $kurse "Kursleiter" $true
$kSch = Spalte $kurse "Schienen" $false

$lNach = Spalte $leist "Nachname" $true
$lVor = Spalte $leist "Vorname" $true
$lGeb = Spalte $leist "Geburtsdatum" $true
$lJahr = Spalte $leist "Jahr" $true
$lAbs = Spalte $leist "Abschnitt" $true
$lFach = Spalte $leist "Fach" $true
$lLehr = Spalte $leist "Fachlehrer" $true
$lKurs = Spalte $leist "Kurs" $true
$lWst = Spalte $leist "Wochenstd." $true

$bNach = Spalte $basis "Nachname" $true
$bVor = Spalte $basis "Vorname" $true
$bGeb = Spalte $basis "Geburtsdatum" $true
$bStat = Spalte $basis "Status" $true
$bKla = Spalte $basis "Klasse" $true

# Lernabschnitt: angegeben bzw. der haeufigste in Kurse.dat
if ($Jahr -eq "" -or $Abschnitt -eq "") {
  $zaehl = @{}
  foreach ($z in $kurse.Zeilen) {
    $s = (Wert $z $kJahr) + "/" + (Wert $z $kAbs)
    if ($zaehl.ContainsKey($s)) { $zaehl[$s]++ } else { $zaehl[$s] = 1 }
  }
  if ($zaehl.Count -eq 0) { Abbruch "Kurse.dat enthaelt keine Kurse." }
  $haeufig = ($zaehl.GetEnumerator() | Sort-Object -Property Value -Descending | Select-Object -First 1).Key
  $Jahr = $haeufig.Split('/')[0]
  $Abschnitt = $haeufig.Split('/')[1]
}
Write-Host ("Lernabschnitt: Jahr " + $Jahr + ", Abschnitt " + $Abschnitt + $(if ($istPseudo) { " (Pseudodaten)" } else { "" }))

# Klasse je Schueler (nur im Speicher)
$klasseVon = @{}
foreach ($z in $basis.Zeilen) {
  $st = Wert $z $bStat
  if ($st -notin @("0", "2", "3", "6")) { continue }
  $klasseVon[(Person (Wert $z $bNach) (Wert $z $bVor) (Wert $z $bGeb))] = (Wert $z $bKla)
}

# ---------------------------------------------------------------------
#  Unterrichte sammeln
# ---------------------------------------------------------------------

$unterrichte = New-Object System.Collections.Generic.List[object]
$hinweise = New-Object System.Collections.Generic.List[string]
$nnZaehler = 0
function NeuerNN([string]$wofuer) {
  $script:nnZaehler++
  return ("NN" + $script:nnZaehler)
}

# Teilnehmer-Klassen je Sek-I-Kurs aus den Leistungsdaten
$kursKlassen = @{}
foreach ($z in $leist.Zeilen) {
  if ((Wert $z $lJahr) -ne $Jahr -or (Wert $z $lAbs) -ne $Abschnitt) { continue }
  $kb = Wert $z $lKurs
  if ($kb -eq "") { continue }
  $p = Person (Wert $z $lNach) (Wert $z $lVor) (Wert $z $lGeb)
  if (-not $klasseVon.ContainsKey($p)) { continue }
  $kl = $klasseVon[$p]
  if ($kl -eq "") { continue }
  $schl = $kb.ToUpperInvariant()
  if (-not $kursKlassen.ContainsKey($schl)) { $kursKlassen[$schl] = New-Object 'System.Collections.Generic.SortedSet[string]' -ArgumentList @(,[StringComparer]::Ordinal) }
  [void]$kursKlassen[$schl].Add($kl)
}

# 1) Kurse.dat: Oberstufe, Sek-I-Kurse, Klassenverband (nur Klasse)
$nummer = @{}
$klassenverbandAusKurse = @{}
$oberstufe = 0; $sek1Kurse = 0; $ohneKlassen = 0
$kursZeilen = @($kurse.Zeilen | Where-Object { (Wert $_ $kJahr) -eq $Jahr -and (Wert $_ $kAbs) -eq $Abschnitt } |
  Sort-Object -Property @{ Expression = { (Wert $_ $kJg) } }, @{ Expression = { (Wert $_ $kFach) } }, @{ Expression = { (Wert $_ $kBez) } })
foreach ($z in $kursZeilen) {
  $bez = Wert $z $kBez
  $kla = Wert $z $kKla
  $jg = Wert $z $kJg
  $fach = Wert $z $kFach
  $wst = Stunden (Wert $z $kWst)
  $lehrer = Wert $z $kLeit
  if ($fach -eq "" -or $wst -le 0) { $hinweise.Add("Kurs '" + $bez + "' (" + $jg + "): ohne Fach bzw. ohne Wochenstunden - uebersprungen."); continue }
  if ($lehrer -eq "") { $lehrer = NeuerNN $bez; $hinweise.Add("Kurs '" + $bez + "' (" + $jg + ", " + $fach + "): ohne Kursleiter - Platzhalter " + $lehrer + ".") }

  if ($bez -eq "") {
    # nur Klasse = Unterricht im Klassenverband
    if ($kla -eq "") { continue }
    $klassenverbandAusKurse[($kla.ToUpperInvariant() + "|" + $fach.ToUpperInvariant())] = $true
    $unterrichte.Add([pscustomobject]@{ Art = "Klasse"; Klassen = @($kla); Fach = $fach; Lehrer = $lehrer; Wst = $wst;
        Gruppe = ""; ZT2 = "S1 Vorm."; Kopplung = ""; Herkunft = "Kurse.dat (Klasse)" })
    continue
  }

  if (IstOberstufe $jg) {
    $art = ArtKennung (Wert $z $kArt)
    $nk = $jg.ToUpperInvariant() + "|" + $fach.ToUpperInvariant() + "|" + $art
    if ($nummer.ContainsKey($nk)) { $nummer[$nk]++ } else { $nummer[$nk] = 1 }
    $nr = $nummer[$nk]
    $planFach = $fach + " " + $art + $nr
    $gruppe = (OhneLeer $fach) + $art + $nr + "_" + $jg + "_" + $lehrer
    $kopp = ""
    $kkk = ""
    if ($Koppeln -and $kSch -ge 0) {
      $sch = Wert $z $kSch
      if ($sch -ne "") {
        # eine U-Nr je Stufe + Schiene + Wochenstunden (sonst verloere ein 4-stuendiger Kurs in einer 3er-Schiene eine
        # Stunde); dieselbe KKK erlaubt, dass Bloecke einer Schiene mit verschiedenen Stunden gleichzeitig liegen
        $kopp = $jg.ToUpperInvariant() + "|" + $sch + "|" + $wst
        $kkk = $jg.ToUpperInvariant() + "-" + $sch
      }
    }
    $unterrichte.Add([pscustomobject]@{ Art = "Oberstufe"; Klassen = @($jg); Fach = $planFach; Lehrer = $lehrer; Wst = $wst;
        Gruppe = $gruppe; ZT2 = "S2 Block"; Kopplung = $kopp; Herkunft = $bez; KKK = $kkk })
    $oberstufe++
  } else {
    $klassen = @()
    if ($kla -ne "") { $klassen = @($kla) }
    elseif ($kursKlassen.ContainsKey($bez.ToUpperInvariant())) { $klassen = @($kursKlassen[$bez.ToUpperInvariant()]) }
    if ($klassen.Count -eq 0) {
      $hinweise.Add("Sek-I-Kurs '" + $bez + "' (" + $jg + ", " + $fach + "): keine Teilnehmer mit Klasse - uebersprungen.")
      $ohneKlassen++
      continue
    }
    $gruppe = (OhneLeer $fach) + "_" + (($klassen | ForEach-Object { OhneLeer $_ }) -join "") + "_" + $lehrer
    $unterrichte.Add([pscustomobject]@{ Art = "Sek1Kurs"; Klassen = $klassen; Fach = $fach; Lehrer = $lehrer; Wst = $wst;
        Gruppe = $gruppe; ZT2 = "S1 Vorm."; Kopplung = ""; Herkunft = $bez; KKK = (ParallelKennung (JahrgangVon $klassen[0]) $fach) })
    $sek1Kurse++
  }
}

# 2) Leistungsdaten ohne Kurs: Klassenverband je Klasse + Fach + Fachlehrer, Wochenstunden = haeufigster Wert > 0.
#    Ohne Stunden (leer oder 0 - in den Musterdaten haeufig, in 10A-10D immer) schaetzt das Skript (Standard):
#    haeufigster Wert desselben Fachs im selben Jahrgang, sonst desselben Fachs ueberhaupt, sonst 2.
#    -OhneSchaetzung laesst solche Unterrichte weg.
function Merke($tabelle, [string]$schl, [int]$wst) {
  if (-not $tabelle.ContainsKey($schl)) { $tabelle[$schl] = @{} }
  $h = $tabelle[$schl]
  if ($h.ContainsKey($wst)) { $h[$wst]++ } else { $h[$wst] = 1 }
}
# haeufigster Wert > 0 (0 = keiner)
function Haeufigster($h) {
  $best = 0; $anz = 0
  foreach ($e in $h.GetEnumerator()) {
    $w = [int]$e.Key
    if ($w -le 0) { continue }
    if ($e.Value -gt $anz -or ($e.Value -eq $anz -and $w -gt $best)) { $best = $w; $anz = $e.Value }
  }
  return $best
}
$verband = @{}
$refJgFach = @{}
$refFach = @{}
$ohneKlasse = 0
foreach ($z in $leist.Zeilen) {
  if ((Wert $z $lJahr) -ne $Jahr -or (Wert $z $lAbs) -ne $Abschnitt) { continue }
  if ((Wert $z $lKurs) -ne "") { continue }
  $fach = Wert $z $lFach
  if ($fach -eq "") { continue }
  $wst = Stunden (Wert $z $lWst)
  $p = Person (Wert $z $lNach) (Wert $z $lVor) (Wert $z $lGeb)
  if (-not $klasseVon.ContainsKey($p) -or $klasseVon[$p] -eq "") { $ohneKlasse++; continue }
  $kla = $klasseVon[$p]
  if ($klassenverbandAusKurse.ContainsKey(($kla.ToUpperInvariant() + "|" + $fach.ToUpperInvariant()))) { continue }
  $lehrer = Wert $z $lLehr
  Merke $verband ($kla + "|" + $fach + "|" + $lehrer) $wst
  if ($wst -gt 0) {
    Merke $refJgFach ((JahrgangVon $kla) + "|" + $fach.ToUpperInvariant()) $wst
    Merke $refFach $fach.ToUpperInvariant() $wst
  }
}
$ohneLehrer = @{}
$klassenverband = 0
$geschaetzt = 0
$geschaetztFaecher = New-Object System.Collections.Generic.SortedSet[string]
$ohneStunden = 0
foreach ($schl in ($verband.Keys | Sort-Object)) {
  $t = $schl.Split('|')
  $kla = $t[0]; $fach = $t[1]; $lehrer = $t[2]
  $wst = Haeufigster $verband[$schl]
  $text = ""
  if ($wst -le 0) {
    if ($OhneSchaetzung) { $ohneStunden++; continue }
    $jf = (JahrgangVon $kla) + "|" + $fach.ToUpperInvariant()
    if ($refJgFach.ContainsKey($jf)) { $wst = Haeufigster $refJgFach[$jf] }
    if ($wst -le 0 -and $refFach.ContainsKey($fach.ToUpperInvariant())) { $wst = Haeufigster $refFach[$fach.ToUpperInvariant()] }
    if ($wst -le 0) { $wst = 2 }
    $text = "Wst geschaetzt"
    $geschaetzt++
    [void]$geschaetztFaecher.Add($fach)
  }
  if ($lehrer -eq "") {
    # ein Platzhalter je Klasse und Fach (einer je Klasse muesste alle ihre Stunden allein halten - unloesbar)
    $lehrer = NeuerNN $kla
    if ($ohneLehrer.ContainsKey($kla)) { $ohneLehrer[$kla] += ", " + $lehrer } else { $ohneLehrer[$kla] = $lehrer }
  }
  $unterrichte.Add([pscustomobject]@{ Art = "Klasse"; Klassen = @($kla); Fach = $fach; Lehrer = $lehrer; Wst = $wst;
      Gruppe = ""; ZT2 = "S1 Vorm."; Kopplung = ""; Herkunft = "Leistungsdaten"; Text = $text;
      KKK = (ParallelKennung (JahrgangVon $kla) $fach) })
  $klassenverband++
}
foreach ($kla in ($ohneLehrer.Keys | Sort-Object)) {
  $hinweise.Add("Klasse " + $kla + ": Leistungsdaten ohne Fachlehrer - Platzhalter je Fach " + $ohneLehrer[$kla] + " (in der UV von Hand ersetzen).")
}

if ($unterrichte.Count -eq 0) { Abbruch "Keine Unterrichte gefunden (Lernabschnitt pruefen: -Jahr, -Abschnitt)." }

# ---------------------------------------------------------------------
#  U-Nr vergeben (Kopplung = gleiche U-Nr) und GPU002.TXT schreiben
# ---------------------------------------------------------------------

$unrVon = @{}
$naechste = $ErsteUNr
$wstJeUNr = @{}
foreach ($u in $unterrichte) {
  if ($u.Kopplung -ne "" -and $unrVon.ContainsKey($u.Kopplung)) {
    $u | Add-Member -NotePropertyName UNr -NotePropertyValue $unrVon[$u.Kopplung]
    if ($wstJeUNr[$unrVon[$u.Kopplung]] -ne $u.Wst) {
      $hinweise.Add("Schiene " + $u.Kopplung + ": Wochenstunden verschieden (" + $wstJeUNr[$unrVon[$u.Kopplung]] + " und " + $u.Wst +
        ") - es gilt die erste Zeile.")
    }
    continue
  }
  $u | Add-Member -NotePropertyName UNr -NotePropertyValue $naechste
  $wstJeUNr[$naechste] = $u.Wst
  if ($u.Kopplung -ne "") { $unrVon[$u.Kopplung] = $naechste }
  $naechste++
}

$zeilen = New-Object System.Collections.Generic.List[string]
foreach ($u in $unterrichte) {
  $dmin = "0"; $dmax = "0"
  if ($u.Art -eq "Oberstufe") { if ($u.Wst -ge 2) { $dmin = "1"; $dmax = "1" } }
  elseif ($u.Wst -ge 2) { $dmax = "1" }
  foreach ($kl in $u.Klassen) {
    $f = New-Object string[] 46
    for ($i = 0; $i -lt 46; $i++) { $f[$i] = "" }
    $f[0] = [string]$u.UNr
    $f[1] = [string]$u.Wst
    $f[2] = [string]$u.Wst
    $f[3] = [string]$u.Wst
    $f[4] = Feld $kl
    $f[5] = Feld $u.Lehrer
    $f[6] = Feld $u.Fach
    $f[27] = $dmin
    $f[28] = $dmax
    $f[38] = Feld $u.ZT2
    $f[41] = Feld $u.Gruppe
    if ($u.PSObject.Properties.Match('Text').Count -gt 0) { $f[17] = Feld $u.Text }
    if ($u.PSObject.Properties.Match('KKK').Count -gt 0) { $f[26] = Feld $u.KKK }
    $zeilen.Add(($f -join ";"))
  }
}

$gpuPfad = Join-Path $Ziel "GPU002_aus_SchILD.TXT"
$berichtPfad = Join-Path $Ziel "Bericht_UV_aus_SchILD.txt"
$utf8Bom = New-Object System.Text.UTF8Encoding($true)
[IO.File]::WriteAllLines($gpuPfad, $zeilen.ToArray(), $utf8Bom)

# ---------------------------------------------------------------------
#  Bericht (nur Zahlen, Kuerzel, Faecher, Kursbezeichnungen)
# ---------------------------------------------------------------------

$lehrkraefte = @($unterrichte | ForEach-Object { $_.Lehrer } | Sort-Object -Unique)
$klassenAlle = @($unterrichte | ForEach-Object { $_.Klassen } | Sort-Object -Unique)
$unrAnzahl = @($unterrichte | ForEach-Object { $_.UNr } | Sort-Object -Unique).Count
$wstSumme = 0
foreach ($k in $wstJeUNr.Keys) { $wstSumme += [int]$wstJeUNr[$k] }

$b = New-Object System.Collections.Generic.List[string]
$b.Add("UV aus SchILD - " + (Get-Date -Format "dd.MM.yyyy HH:mm"))
$b.Add("Quelle: " + $Ordner + $(if ($istPseudo) { " (Pseudodaten)" } else { " (echte Daten bzw. Musterdaten)" }))
$b.Add("Lernabschnitt: Jahr " + $Jahr + ", Abschnitt " + $Abschnitt)
$b.Add("Datei: " + $gpuPfad)
$b.Add("")
$b.Add("Unterrichte: " + $unterrichte.Count + " (U-Nr " + $ErsteUNr + " bis " + ($naechste - 1) + ", " + $unrAnzahl + " verschiedene)")
$b.Add("  Oberstufenkurse:          " + $oberstufe + $(if ($Koppeln) { " (nach Schienen gekoppelt)" } else { " (nicht gekoppelt)" }))
$b.Add("  Sek-I-Kurse:              " + $sek1Kurse + $(if ($ohneKlassen -gt 0) { " (+" + $ohneKlassen + " ohne Teilnehmer uebersprungen)" } else { "" }))
$b.Add("  Klassenverband:           " + $klassenverband)
$b.Add("Wochenstunden gesamt (je U-Nr): " + $wstSumme)
$b.Add("Klassen/Stufen: " + $klassenAlle.Count + " - " + ($klassenAlle -join ", "))
$b.Add("Lehrkraefte (Kuerzel): " + $lehrkraefte.Count + " - " + ($lehrkraefte -join ", "))
$b.Add("Platzhalter NN: " + $nnZaehler)
$b.Add("Klassenunterricht mit geschaetzten Wochenstunden: " + $geschaetzt + $(if ($geschaetzt -gt 0) { " (" + (@($geschaetztFaecher) -join ", ") + ") - in der UV Spalte Text = Wst geschaetzt" } else { "" }))
if ($ohneStunden -gt 0) { $b.Add("Klassenunterricht ohne Wochenstunden weggelassen (-OhneSchaetzung): " + $ohneStunden) }
if ($ohneKlasse -gt 0) { $b.Add("Leistungszeilen ohne Kurs, deren Schueler keine Klasse hat (nicht aktiv): " + $ohneKlasse) }
$b.Add("")
$b.Add("Hinweise (" + $hinweise.Count + "):")
foreach ($h in $hinweise) { $b.Add("  - " + $h) }
$b.Add("")
$b.Add("Weiter: Desktop (z64) -> Knopf 1 Plandatei in C:\Vertretung\Testschule_Echt\ -> Knopf 6 'UV als GPU importieren'")
$b.Add("        -> diese Datei, 'Ueberschreiben' -> danach Fix UNrn leeren, Stammdaten (Knopf 21) pruefen, Solverlauf (Knopf 10).")
[IO.File]::WriteAllLines($berichtPfad, $b.ToArray(), $utf8Bom)

Write-Host ""
foreach ($zeile in $b) { Write-Host $zeile }
Write-Host ""
Write-Host ("Fertig: " + $zeilen.Count + " Zeilen in " + $gpuPfad) -ForegroundColor Green
exit 0
