# =====================================================================
#  TS: Testsammlung der API (Entscheidungen 330-337)
#    Stufe 1 "Tor" (TS-1): TS_rechte.csv - jeder Aufruf mit allen Zugaengen
#    Stufe 2 "Objekte" (TS-2): TS_objekte.csv - fremde Klasse/Stufe, eigener/fremder Unterricht, nur eigene Daten,
#      Gruende nur fuer Berechtigte, Export nicht mehr als die Ansicht (46), schreibende Faelle; dazu Sonderzustaende
#    P7a: Zugang "sekretariat" (Konto sek, Rolle Sekretariat) in beiden Tabellen; Fehlmeldungen (api/meldungen) im
#      Datenstand, in Abschnitt F der Objekt-Tabelle und in den Sonderzustaenden (Schalter der Gruppe Sekretariat).
#    P7b-1: Zugang "eltern" (Konto eltern, Rolle Eltern, verknuepft mit den Kindern von s05A und sQ1) in beiden Tabellen;
#      Elternzugang in Abschnitt G der Objekt-Tabelle und in den Sonderzustaenden (Code, Einrichten, Grenze, Kind hinzufuegen,
#      Passwort, Trennen, Schalter der Gruppen Eltern und Schueler, Leseprotokoll, Login-Bremse fuer Codes).
#    P7b-2: Krankmeldung durch Eltern und Eintraege zum Kind (Abschnitt H der Objekt-Tabelle); in den Sonderzustaenden "gilt als
#      Entschuldigung" mit Ruecknahme, "sichtbar ab dem Einschalten", das volljaehrige Testkonto sVoll (selbst krank melden,
#      Zustimmung "Meine Eltern duerfen weiter sehen"), Leseprotokoll und Auskunft (PDF) eines Elternkontos.
#    EB-1a: Seite Betrieb (api/betrieb/...) in der Tor-Tabelle; in den Sonderzustaenden Status, Einordnung der Tabellen,
#      Entfernen/Freigeben nur im Echtbetrieb (409), Checkliste mit Protokoll, ungueltige Eingaben, Band in api/auth/me,
#      "volljaehrig ab" nur Monatserster. Die Faelle des Echtbetriebs prueft EB-1.ps1 im Produktionstest.
#    LT (437, 439-441): Testkonten (api/konten/testkonten) in der Tor-Tabelle und als letzter Sonderzustand; danach Schritt 12:
#      zweite Wegwerf-API als lokaler Testserver (Production, Probebetrieb, Kennzeichen "lokaler Test", SQLite, Port 5082) -
#      Startpruefung, Anmeldung ohne zweiten Faktor, Band, Seite Betrieb, Echtbetrieb gesperrt, Testkonten, PB-1a, Faktor-Pflicht.
#  Laeuft mit Windows PowerShell 5.1 und PowerShell 7. Nur ASCII (5.1 liest .ps1 ohne BOM als ANSI).
#
#  Lokaler Lauf (keine laufende API noetig, die Entwicklungs-API und vertretung.db bleiben unberuehrt):
#    1. Vorbereitung: Dateien lesen, Port 5081 frei?
#    2. Release-Build nach C:\Vertretung\TS\app (eigener Ordner, stoert eine laufende Debug-API nicht)
#    3. Wegwerf-API starten: Entwicklung, Port 5081, Datenbank C:\Vertretung\TS\ts.db (vorher geloescht),
#       Anfragebegrenzung aus, Testdatum aus TS_daten.json, eigener Push-Schluessel, Log C:\Vertretung\TS\api.log
#    4. Datenstand aus TS_daten.json ueber die Desktop-Schnittstelle, dann seed/pseudodaten und auth/seed-konten
#    5. Anmeldungen (admin, L1, kl05A, koQ1, s05A, sQ1, sek, eltern); admin schaltet das Sekretariat ein (Faktor-Pflicht
#       dafuer aus) und den Elternzugang (Plan Sek I/II, Fehlzeiten Sek I, Hausaufgaben Sek I/II, Themen Sek I; P7b-2:
#       Krankmeldung Sek I, Eintraege Sek I mit der Kategorie Hinweis)
#    6. Vollstaendigkeit: /openapi/v1.json gegen TS_rechte.csv (neuer Aufruf ohne Zeile = FEHL)
#    7. Tor-Tabelle, 8. PB-1a.ps1 gegen die Wegwerf-API
#    9. Datenstand TS-2 (Konten L3, L4, s07A; Stundenblaetter, Entschuldigung; P7a: drei Fehlmeldungen; P7b-1: Kinder und
#       Verknuepfungen von eltern; P7b-2: Eintraege, Meldung fuer morgen, Anmeldung sVoll) mit Sonderzustand "Startpasswort"
#   10. Objekt-Tabelle: erst alle lesenden Zeilen, dann die schreibenden
#   11. Sonderzustaende: gesperrtes Konto (Klassenleitung/Stufenkoordination sperren und entsperren), Faktor-Pflicht,
#       Sekretariat (aus, Faktor-Pflicht, "gilt als Entschuldigung" mit Ruecknahme), Elternzugang (P7b-1), Testkonten (LT)
#   12. LT: lokaler Testserver (zweite Wegwerf-API, Port 5082, C:\Vertretung\TS\lt) - siehe LokalerTestTeil
#    Am Ende: API beenden, Bericht C:\Vertretung\TS\bericht_<zeit>.csv, "TS: n OK, 0 FEHL".
#
#  Lesender Lauf gegen den Testserver (336): -Testserver <adresse>
#    Nur GET bzw. Ablehnungen, nichts wird geaendert; hoechstens 60 Anfragen je Minute; kein admin.
#    Tor-Tabelle ohne Anmeldung und mit falschem Schluessel fuer alle Zeilen (Endung E dort 404), dazu fuenf Pruefkonten
#    (ts-lehrer, ts-klassenltg, ts-schueler, ts-sekretariat, ts-eltern; Passwoerter werden verdeckt abgefragt, nie
#    gespeichert; hat ein Konto einen zweiten Faktor, fragt das Skript nach dem Code) fuer die lesenden Zeilen; die Objekte
#    (Klasse, Unterricht, Schueler, Kind von ts-eltern) ermittelt das Skript aus dem Server. Ist das Sekretariat dort aus:
#    -OhneSekretariat; ist der Elternzugang aus bzw. ts-eltern nicht eingerichtet: -OhneEltern.
#    Ohne weiteren Schalter nur gegen einen Server im Probebetrieb (Abbruch sonst).
#    LT: auch gegen den lokalen Testserver dieses Rechners: -Testserver localhost:5080 (dann http; verlangt das Kennzeichen
#    "lokaler Test"), Pruefkonten z. B. die Testkonten: -PruefLehrer test-lehrkraft -PruefKlassenleitung test-klassenleitung
#    -PruefSchueler test-schueler -PruefEltern test-eltern -OhneSekretariat.
#
#  TS-E (EB-E): lesender Lauf gegen einen Server im Echtbetrieb: -Testserver <adresse> -Echtbetrieb
#    Nur fuer einen Testserver mit Musterdaten (Server 2). Verlangt: kein Probebetrieb, kein Testdatum, OpenAPI 404 (kein
#    Entwicklungsserver); vor dem Lauf die Adresse noch einmal eintippen (auch mit -Ja). Sonst wie oben (nur GET bzw.
#    Ablehnungen, eine Anfrage je Sekunde, kein admin). Antworten des Servers erscheinen nie in Ausgabe und Bericht (nur ihre
#    Laenge; Werte in Inhaltspruefungen als [Wert]) - sie koennen Namen enthalten. Bericht bericht_echtbetrieb_<zeit>.csv.
#
#  Aufruf (Terminal 2, Ordner z63):
#    powershell -ExecutionPolicy Bypass -File .\pruefungen\api\TS.ps1
#    powershell -ExecutionPolicy Bypass -File .\pruefungen\api\TS.ps1 -Testserver <adresse ohne https://>
#  Schalter:
#    -OhneBuild     den Build aus dem letzten Lauf nehmen (schneller, nur wenn sich am Code nichts geaendert hat)
#    -Filter text   nur Zeilen, deren "METHODE pfad" den Text enthaelt (beide Tabellen); Vollstaendigkeit immer
#    -Offenlassen   die Wegwerf-API danach weiterlaufen lassen (zum Nachsehen; Beenden: siehe Ausgabe)
#    -NurTor        nur Stufe 1 (TS-1), ohne Objekte, Sonderzustaende und lokalen Testserver (LT)
#    -FremdeKlasse  Testserver: fremde Klasse (Standard 06B)
#    -PruefLehrer, -PruefKlassenleitung, -PruefSchueler, -PruefSekretariat, -PruefEltern   Testserver: Namen der Pruefkonten
#    -OhneSekretariat  Testserver: ohne das Pruefkonto des Sekretariats (z. B. wenn das Sekretariat dort aus ist)
#    -OhneEltern       Testserver: ohne das Pruefkonto der Eltern (z. B. wenn der Elternzugang dort aus ist)
#    -Ja            Testserver: ohne Rueckfrage "weiter? (j/n)"
#    -Echtbetrieb   Testserver im Echtbetrieb (TS-E, nur Server 2 mit Musterdaten; Adresse eintippen, keine Antworttexte)
#  Rueckgabe: 0 = alles OK, 1 = mindestens ein FEHL oder Abbruch.
# =====================================================================
param(
  [switch]$OhneBuild,
  [string]$Filter = "",
  [switch]$Offenlassen,
  [switch]$NurTor,
  [string]$Testserver = "",
  [string]$FremdeKlasse = "06B",
  [string]$PruefLehrer = "ts-lehrer",
  [string]$PruefKlassenleitung = "ts-klassenltg",
  [string]$PruefSchueler = "ts-schueler",
  [string]$PruefSekretariat = "ts-sekretariat",
  [switch]$OhneSekretariat,
  [string]$PruefEltern = "ts-eltern",
  [switch]$OhneEltern,
  [switch]$Ja,
  [switch]$Echtbetrieb
)

$ErrorActionPreference = "Stop"
$TsModus = ($Testserver.Trim().Length -gt 0)
if ($Echtbetrieb -and -not $TsModus) { Write-Host "-Echtbetrieb nur zusammen mit -Testserver <adresse>." -ForegroundColor Red; exit 1 }
# TS-E: im Echtbetrieb keine Antworttexte des Servers in Ausgabe und Bericht (Musterdaten gelten als echt)
$script:OhneAntworttext = [bool]$Echtbetrieb
$Port = 5081
$script:Adresse = "http://localhost:" + $Port
$Basis = "C:\Vertretung\TS"
$AppOrdner = Join-Path $Basis "app"
$DbDatei = Join-Path $Basis "ts.db"
$LogDatei = Join-Path $Basis "api.log"
$LogFehlerDatei = Join-Path $Basis "api_fehler.log"
$PidDatei = Join-Path $Basis "api.pid"
# LT (437): zweite Wegwerf-API als lokaler Testserver (Production, Probebetrieb, Kennzeichen "lokaler Test")
$LtPort = 5082
$LtOrdner = Join-Path $Basis "lt"
$LtDatei = Join-Path $LtOrdner "einstellungen.json"
$LtDb = Join-Path $LtOrdner "lt.db"
$LtLog = Join-Path $LtOrdner "api.log"
$LtLogFehler = Join-Path $LtOrdner "api_fehler.log"
$CsvDatei = Join-Path $PSScriptRoot "TS_rechte.csv"
$ObjDatei = Join-Path $PSScriptRoot "TS_objekte.csv"
$DatenDatei = Join-Path $PSScriptRoot "TS_daten.json"
$Pb1aDatei = Join-Path $PSScriptRoot "PB-1a.ps1"
$Zugaenge = @("anonym", "desktop", "desktop_falsch", "admin", "lehrer", "klassenltg", "stufenkoord", "schueler_si", "schueler_sii", "sekretariat", "eltern")
$Spalten = "methode;pfad;koerper;" + ($Zugaenge -join ";") + ";hinweis"
$ObjZugaenge = @("admin", "lehrer", "klassenltg", "stufenkoord", "schueler_si", "schueler_sii", "lehrer3", "lehrer4", "sekretariat", "eltern")
$ObjSpalten = "methode;pfad;koerper;" + ($ObjZugaenge -join ";") + ";ort;pruefung;hinweis"
$TsZugaenge = @("lehrer", "klassenltg", "schueler_si")
if (-not $OhneSekretariat) { $TsZugaenge += "sekretariat" }
if (-not $OhneEltern) { $TsZugaenge += "eltern" }
$KaputtKoerper = '{"ts-pruefung":'
$FalscherSchluessel = "ts-falscher-schluessel-0000000000"
$WTagIndex = @{ "montag" = 1; "dienstag" = 2; "mittwoch" = 3; "donnerstag" = 4; "freitag" = 5; "samstag" = 6; "sonntag" = 7 }
$StartZeit = Get-Date

$script:ok = 0
$script:fehl = 0
$script:nicht = 0
$script:uebersprungen = 0
$script:OkJe = @{}
$script:FehlJe = @{}
$script:abbruch = $null
$script:proc = $null
$script:ltProc = $null
$script:pb1a = $false
$script:Tokens = @{}
$script:Werte = @{}
$script:ZWerte = @{}
$script:Anfragen = 0
$script:Ser = $null
$script:MinAbstand = 0
$script:Uhr = [Diagnostics.Stopwatch]::StartNew()
$script:Letzte = [long]-100000
$Tabelle = New-Object System.Collections.Generic.List[object]
$script:Objekte = New-Object System.Collections.Generic.List[object]
$script:Ops = New-Object System.Collections.Generic.List[object]
$script:Bericht = New-Object System.Collections.Generic.List[string]
$script:Bericht.Add("nr;teil;methode;pfad;zugang;soll;ist;ergebnis;antwort")
$Schluessel = -join ((1..40) | ForEach-Object { [char](Get-Random -Minimum 97 -Maximum 123) })

if ($TsModus) {
  try { [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12 } catch { }
}
Add-Type -AssemblyName System.Net.Http
$handler = New-Object System.Net.Http.HttpClientHandler
$handler.UseProxy = $false
$handler.AllowAutoRedirect = $false
$handler.UseCookies = $false
$client = New-Object System.Net.Http.HttpClient($handler)
$client.Timeout = [TimeSpan]::FromSeconds(120)

# ---------------------------------------------------------------------
#  Hilfen
# ---------------------------------------------------------------------

function Schritt([string]$text) { Write-Host ""; Write-Host ("== " + $text) -ForegroundColor Cyan }

function Innerste($ex) {
  while ($null -ne $ex.InnerException) { $ex = $ex.InnerException }
  return $ex.Message
}

# JSON-Wert schreiben (Texte mit Escape, Zahlen, true/false, null)
function J($w) {
  if ($null -eq $w) { return "null" }
  if ($w -is [bool]) { if ($w) { return "true" } else { return "false" } }
  if ($w -is [int] -or $w -is [long] -or $w -is [int16] -or $w -is [byte]) { return [string]$w }
  $s = [string]$w
  $sb = New-Object System.Text.StringBuilder
  [void]$sb.Append('"')
  foreach ($c in $s.ToCharArray()) {
    $n = [int]$c
    if ($n -eq 34) { [void]$sb.Append('\"') }
    elseif ($n -eq 92) { [void]$sb.Append('\\') }
    elseif ($n -lt 32 -or $n -gt 126) { [void]$sb.Append(('\u{0:x4}' -f $n)) }
    else { [void]$sb.Append($c) }
  }
  [void]$sb.Append('"')
  return $sb.ToString()
}

# Datum aus TS_daten.json (PowerShell 7 macht aus "2026-11-30" teils ein DateTime)
function Tag($w) {
  if ($w -is [datetime]) { return $w.ToString("yyyy-MM-dd", [Globalization.CultureInfo]::InvariantCulture) }
  return [string]$w
}

# Antworttext kuerzen: eine Zeile, Tokens unkenntlich, Semikolon raus (Bericht ist ;-getrennt)
function Kuerzen([string]$text, [int]$max) {
  if ($null -eq $text) { return "" }
  $t = ($text -replace "[\r\n\t]+", " ") -replace "eyJ[A-Za-z0-9_\-]+\.[A-Za-z0-9_\-]+\.[A-Za-z0-9_\-]+", "[token]"
  $t = $t.Replace(";", ",")
  if ($t.Length -gt $max) { $t = $t.Substring(0, $max) + " ..." }
  return $t
}

# TS-E: Text einer Antwort des Servers - im Echtbetrieb nur ihre Laenge (sie kann Namen enthalten)
function Auszug([string]$text, [int]$max) {
  if ($script:OhneAntworttext) {
    if ($null -eq $text -or $text.Length -eq 0) { return "" }
    return ("[Antwort " + $text.Length + " Zeichen - im Echtbetrieb nicht angezeigt]")
  }
  return (Kuerzen $text $max)
}

# Eine Anfrage; 4xx/5xx werfen keine Ausnahme (HttpClient). Status 0 = keine Antwort.
# Gegen den Testserver hoechstens eine Anfrage je Sekunde (336).
function Anfrage([string]$methode, [string]$pfad, $koerper, [hashtable]$kopf) {
  if ($script:MinAbstand -gt 0) {
    $warte = $script:Letzte + $script:MinAbstand - $script:Uhr.ElapsedMilliseconds
    if ($warte -gt 0) { Start-Sleep -Milliseconds ([int]$warte) }
    $script:Letzte = $script:Uhr.ElapsedMilliseconds
  }
  $script:Anfragen++
  $req = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::new($methode), ($script:Adresse + "/" + $pfad))
  if ($null -ne $kopf) { foreach ($k in $kopf.Keys) { [void]$req.Headers.TryAddWithoutValidation($k, [string]$kopf[$k]) } }
  if ($null -ne $koerper) { $req.Content = New-Object System.Net.Http.StringContent([string]$koerper, [Text.Encoding]::UTF8, "application/json") }
  try {
    $antwort = $client.SendAsync($req).Result
  } catch {
    $req.Dispose()
    return [pscustomobject]@{ Status = 0; Text = ("keine Antwort: " + (Innerste $_.Exception)); Laenge = 0; Typ = "" }
  }
  $status = [int]$antwort.StatusCode
  $bytes = New-Object byte[] 0
  $typ = ""
  if ($null -ne $antwort.Content) {
    $bytes = $antwort.Content.ReadAsByteArrayAsync().Result
    if ($null -ne $antwort.Content.Headers.ContentType) { $typ = [string]$antwort.Content.Headers.ContentType.MediaType }
  }
  $text = ""
  if ($bytes.Length -gt 0 -and ($typ -like "*json*" -or $typ -like "text/*")) { $text = [Text.Encoding]::UTF8.GetString($bytes) }
  $antwort.Dispose()
  $req.Dispose()
  return [pscustomobject]@{ Status = $status; Text = $text; Laenge = $bytes.Length; Typ = $typ }
}

# Antwort als Objekt (kleine Antworten: Anmeldung, Seeds). Listen immer mit @( ) umschliessen.
function Objekt($r) {
  try { if ($r.Text) { return ($r.Text | ConvertFrom-Json) } } catch { }
  return $null
}

# JSON als Woerterbuch/Liste (OpenAPI, Pruefungen) - unabhaengig von Gross-/Kleinschreibung der Schluessel
function JsonLesen([string]$text) {
  if ($PSVersionTable.PSVersion.Major -ge 7) { return , (ConvertFrom-Json -InputObject $text -AsHashtable -NoEnumerate) }
  if ($PSVersionTable.PSVersion.Major -ge 6) { return , ($text | ConvertFrom-Json -AsHashtable) }
  if ($null -eq $script:Ser) {
    Add-Type -AssemblyName System.Web.Extensions
    $script:Ser = New-Object System.Web.Script.Serialization.JavaScriptSerializer
    $script:Ser.MaxJsonLength = [int]::MaxValue
    $script:Ser.RecursionLimit = 10000
  }
  return , $script:Ser.DeserializeObject($text)
}

# Feld eines Woerterbuchs, Schluessel ohne Ruecksicht auf die Schreibung; Listen bleiben Listen
function Feld($o, [string]$name) {
  if ($null -eq $o -or -not ($o -is [System.Collections.IDictionary])) { return $null }
  foreach ($k in @($o.Keys)) { if ([string]$k -ieq $name) { return , $o[$k] } }
  return $null
}

# Wert an einer Stelle "a.b" (@ = das Dokument selbst)
function PfadWert($o, [string]$pfad) {
  if ($pfad -eq "@") { return , $o }
  $cur = $o
  foreach ($t in $pfad.Split(".")) {
    if ($null -eq $cur -or -not ($cur -is [System.Collections.IDictionary])) { return $null }
    $cur = Feld $cur $t
  }
  return , $cur
}

function IstListe($v) {
  return ($null -ne $v -and ($v -is [System.Collections.IList]) -and -not ($v -is [System.Collections.IDictionary]))
}

# Gleich (ohne Schreibung); "null" = kein Wert. Bei einer Liste: enthaelt den Wert.
function Enthaelt($v, [string]$w) {
  if ($w -eq "null") { return ($null -eq $v -or [string]$v -eq "") }
  if (IstListe $v) {
    foreach ($x in $v) { if ([string]$x -ieq $w) { return $true } }
    return $false
  }
  return ([string]$v -ieq $w)
}

function Zeige($v) {
  if ($null -eq $v) { return "null" }
  if ($script:OhneAntworttext) { return "[Wert]" }
  if (IstListe $v) { return "[" + (($v | ForEach-Object { [string]$_ }) -join ",") + "]" }
  return [string]$v
}

function KopfFuer([string]$zugang) {
  if ($zugang -eq "anonym") { return @{} }
  if ($zugang -eq "desktop") { return @{ "X-Api-Key" = $Schluessel } }
  if ($zugang -eq "desktop_falsch") { return @{ "X-Api-Key" = $FalscherSchluessel } }
  return @{ "Authorization" = ("Bearer " + $script:Tokens[$zugang]) }
}

# Soll gegen Ist der Tor-Tabelle (Werte siehe LIESMICH.md)
function Bewerten([string]$soll, $r) {
  $s = $r.Status
  if ($soll -eq "+") { return ($s -ge 200 -and $s -lt 500 -and $s -ne 401 -and $s -ne 403 -and $s -ne 429) }
  if ($soll -eq "200") { return ($s -ge 200 -and $s -lt 300) }
  if ($soll -eq "401") { return ($s -eq 401) }
  if ($soll -eq "404") { return ($s -eq 404) }
  if ($soll -eq "400") { return ($s -eq 400) }   # P7a: Pruefung in der Aktion (z. B. Zeitraum des Sekretariats)
  if ($soll -eq "409") { return ($s -eq 409) }   # P7a: gibt es schon
  if ($soll -eq "403") { return ($s -eq 403 -and $r.Laenge -eq 0) }
  if ($soll -eq "403A") { return ($s -eq 403 -and $r.Laenge -gt 0) }
  return $false
}

function IstText($r) {
  if ($r.Status -eq 0) { return "keine Antwort" }
  if ($r.Status -eq 403 -and $r.Laenge -gt 0) { return "403A" }
  return [string]$r.Status
}

# Teure Abrufe mit Eintrag im Download-Protokoll: gegen den Testserver nur die Ablehnungen pruefen
function Teuer([string]$pfad) {
  $p = $pfad.Split("?")[0].ToLowerInvariant()
  return ($p -eq "api/berichte/klassenbuch" -or $p -eq "api/berichte/kursheft" -or $p -eq "api/berichte/fehlzeiten-csv")
}

# Platzhalter {name} ersetzen; WerteFuer = allgemeine Werte + die des Zugangs ({ich}, {zust}, {ich_schueler})
function Ersetze([string]$text, [hashtable]$werte) {
  if ([string]::IsNullOrEmpty($text)) { return $text }
  $t = $text
  foreach ($k in @($werte.Keys)) { $t = $t.Replace("{" + $k + "}", [string]$werte[$k]) }
  return $t
}

function OffenerPlatzhalter([string]$text) {
  if ([string]::IsNullOrEmpty($text)) { return "" }
  $m = [regex]::Match($text, '\{[a-z][a-z0-9_]*\}')
  if ($m.Success) { return $m.Value }
  return ""
}

function WerteFuer([string]$zugang) {
  $w = @{}
  foreach ($k in @($script:Werte.Keys)) { $w[$k] = $script:Werte[$k] }
  if ($script:ZWerte.ContainsKey($zugang)) {
    $zw = $script:ZWerte[$zugang]
    foreach ($k in @($zw.Keys)) { $w[$k] = $zw[$k] }
  }
  return $w
}

function Zaehlen([string]$teil, [bool]$gut) {
  if ($gut) { $script:ok++; $script:OkJe[$teil] = 1 + [int]$script:OkJe[$teil] }
  else { $script:fehl++; $script:FehlJe[$teil] = 1 + [int]$script:FehlJe[$teil] }
}

function Ergebnis([string]$teil, [string]$nr, [string]$methode, [string]$pfad, [string]$zugang, [string]$soll, [string]$ist, [bool]$gut, [string]$text, $r) {
  Zaehlen $teil $gut
  $erg = "FEHL"
  if ($gut) { $erg = "OK" }
  $script:Bericht.Add(($nr, $teil, $methode, $pfad, $zugang, $soll.Replace(";", ","), $ist, $erg, (Kuerzen $text 300)) -join ";")
  return [pscustomobject]@{ Gut = $gut; Text = $text; R = $r }
}

function NichtAusgefuehrt([string]$teil, [string]$nr, [string]$methode, [string]$pfad, [string]$zugang, [string]$soll) {
  $script:nicht++
  $script:Bericht.Add(($nr, $teil, $methode, $pfad, $zugang, $soll, "-", "nicht ausgefuehrt", "") -join ";")
}

# Einfache Feststellung (Sonderzustaende, Abgleiche)
function Feststellen([string]$teil, [string]$name, [bool]$gut, [string]$info) {
  [void](Ergebnis $teil "-" "-" $name "-" "-" "-" $gut $info $null)
  if ($gut) { Write-Host ("OK    " + $name) -ForegroundColor Green }
  else { Write-Host ("FEHL  " + $name + " - " + $info) -ForegroundColor Red }
}

# ---------------------------------------------------------------------
#  Pruefungen des Inhalts (TS_objekte.csv, LIESMICH.md)
# ---------------------------------------------------------------------

function CsvFelder([string]$zeile) {
  $felder = New-Object System.Collections.Generic.List[string]
  $sb = New-Object System.Text.StringBuilder
  $inQ = $false
  for ($i = 0; $i -lt $zeile.Length; $i++) {
    $c = [string]$zeile[$i]
    if ($inQ) {
      if ($c -eq '"') {
        if ($i + 1 -lt $zeile.Length -and [string]$zeile[$i + 1] -eq '"') { [void]$sb.Append('"'); $i++ } else { $inQ = $false }
      } else { [void]$sb.Append($c) }
    } elseif ($c -eq '"') { $inQ = $true }
    elseif ($c -eq ';') { $felder.Add($sb.ToString()); [void]$sb.Clear() }
    else { [void]$sb.Append($c) }
  }
  $felder.Add($sb.ToString())
  return , $felder
}

# Schueler einer Fehlzeiten-CSV (Zeilen ohne Kurs): "Name|Vorname"
function CsvNamen([string]$text) {
  $namen = New-Object System.Collections.Generic.List[string]
  $kopfGesehen = $false
  foreach ($zeile in ($text.TrimStart([char]0xFEFF) -split "\r?\n")) {
    if (-not $kopfGesehen) { if ($zeile.StartsWith("SchILD-Id")) { $kopfGesehen = $true }; continue }
    if ($zeile.Length -eq 0) { continue }
    $f = CsvFelder $zeile
    if ($f.Count -ge 5 -and $f[4] -eq "") { $namen.Add($f[1] + "|" + $f[2]) }
  }
  return , $namen
}

function CsvWie($r, [string]$ansicht, [hashtable]$kopf) {
  if (-not $r.Text) { return "CSV leer oder kein Text (" + $r.Typ + ")" }
  $csv = CsvNamen $r.Text
  $a = Anfrage "GET" $ansicht $null $kopf
  if ($a.Status -ne 200) { return "Ansicht " + $ansicht + ": HTTP " + $a.Status }
  $doc = JsonLesen $a.Text
  $liste = PfadWert $doc "schueler"
  $ans = New-Object System.Collections.Generic.List[string]
  foreach ($e in $liste) { $ans.Add([string](Feld $e "nachname") + "|" + [string](Feld $e "vorname")) }
  if ($ans.Count -eq 0) { return "Ansicht ohne Schueler - Pruefung ohne Wirkung" }
  $x = (@($csv) | Sort-Object) -join ","
  $y = (@($ans) | Sort-Object) -join ","
  if ($x -ne $y) { return "CSV mit " + $csv.Count + " Schuelern, Ansicht mit " + $ans.Count + " - nicht dieselben" }
  return ""
}

# Leer = alles erfuellt, sonst die erste Abweichung
function InhaltPruefen([string[]]$pruefungen, $r, [string]$zugang, [hashtable]$werte, [hashtable]$kopf) {
  $doc = $null
  $docGelesen = $false
  $docOk = $false
  foreach ($p in $pruefungen) {
    if ($p -ceq "kein-grund") {
      if ($r.Text -match '(?i)"(grund|bemerkung)"\s*:') { return "Feld grund bzw. bemerkung in der Antwort" }
      continue
    }
    if ($p.StartsWith("!T:")) {
      $t = $p.Substring(3)
      if ($r.Text.Contains($t)) { return "Text '" + $t + "' kommt vor" }
      continue
    }
    if ($p.StartsWith("T:")) {
      $t = $p.Substring(2)
      if (-not $r.Text.Contains($t)) { return "Text '" + $t + "' fehlt" }
      continue
    }
    if ($p.StartsWith("typ:")) {
      if ($r.Typ -ine $p.Substring(4)) { return "Art " + $r.Typ + " statt " + $p.Substring(4) }
      continue
    }
    if ($p.StartsWith("csv-wie:")) {
      $m = CsvWie $r $p.Substring(8) $kopf
      if ($m) { return $m }
      continue
    }
    if (-not $docGelesen) {
      $docGelesen = $true
      try { $doc = JsonLesen $r.Text; $docOk = $true } catch { $docOk = $false }
    }
    if (-not $docOk) { return "Antwort ist kein JSON" }
    if ($p -ceq "grund-nur-eigene") {
      if ($zugang -eq "admin") { continue }
      $ich = [string]$werte["ich"]
      if (-not $ich) { return "kein eigenes Kuerzel" }
      if (-not (IstListe $doc)) { return "Antwort ist keine Liste" }
      foreach ($e in $doc) {
        $ol = [string](Feld $e "originalLehrer")
        $g = Feld $e "grund"
        if ($ol -ine $ich -and $null -ne $g -and [string]$g -ne "") {
          return "Grund bei fremder Stunde " + [string](Feld $e "stunde") + " (originalLehrer " + $ol + ")"
        }
      }
      continue
    }
    $m = [regex]::Match($p, '^(json|alle|jede|anzahl):([^=]+)=(.*)$')
    if (-not $m.Success) { return "unbekannte Pruefung " + $p }
    $art = $m.Groups[1].Value
    $stelle = $m.Groups[2].Value
    $soll = $m.Groups[3].Value
    if ($art -eq "json") {
      $v = PfadWert $doc $stelle
      if (-not (Enthaelt $v $soll)) { return $stelle + " = " + (Zeige $v) + " statt " + $soll }
    } elseif ($art -eq "anzahl") {
      $v = PfadWert $doc $stelle
      if (-not (IstListe $v)) { return $stelle + " ist keine Liste" }
      if ($v.Count -ne [int]$soll) { return $stelle + ": " + $v.Count + " statt " + $soll }
    } else {
      $i = $stelle.LastIndexOf(".")
      if ($i -lt 1) { return "Pruefung " + $p + ": liste.feld erwartet" }
      $listeName = $stelle.Substring(0, $i)
      $feldName = $stelle.Substring($i + 1)
      $v = PfadWert $doc $listeName
      if (-not (IstListe $v)) { return $listeName + " ist keine Liste" }
      if ($art -eq "alle" -and $v.Count -eq 0) { return $listeName + " ist leer - Pruefung ohne Wirkung" }
      foreach ($e in $v) {
        $f = Feld $e $feldName
        if (-not (Enthaelt $f $soll)) { return $listeName + ": ein Element hat " + $feldName + " = " + (Zeige $f) + " statt " + $soll }
      }
    }
  }
  return ""
}

# Ein Feld einer Objekt-Zeile ausfuehren: "Status [Pruefungen]"
function Zelle([string]$teil, [string]$nr, [string]$methode, [string]$pfadV, [string]$koerperV, [string]$zugang, [string]$feld, [string[]]$zeilenPruef, $kopf) {
  $teile = @($feld.Trim() -split '\s+')
  $soll = $teile[0]
  $pruef = New-Object System.Collections.Generic.List[string]
  # Inhaltspruefungen gelten nur bei 2xx - bei Soll 401/403/403A/404 weder aufloesen noch pruefen
  if ($soll -eq "200") {
    for ($i = 1; $i -lt $teile.Count; $i++) { $pruef.Add($teile[$i]) }
    foreach ($p in $zeilenPruef) { if ($p) { $pruef.Add($p) } }
  }
  $werte = WerteFuer $zugang
  $pfad = Ersetze $pfadV $werte
  $koerper = $null
  if ($koerperV -eq "kaputt") { $koerper = $KaputtKoerper } elseif ($koerperV) { $koerper = Ersetze $koerperV $werte }
  $aufg = New-Object System.Collections.Generic.List[string]
  foreach ($p in $pruef) { $aufg.Add((Ersetze $p $werte)) }
  $offen = OffenerPlatzhalter ($pfad + " " + [string]$koerper + " " + ($aufg -join " "))
  if ($offen) { return (Ergebnis $teil $nr $methode $pfadV $zugang $feld "-" $false ("Platzhalter " + $offen + " fuer " + $zugang + " unbekannt") $null) }
  if ($null -eq $kopf) { $kopf = KopfFuer $zugang }
  $r = Anfrage $methode $pfad $koerper $kopf
  $ist = IstText $r
  if (-not (Bewerten $soll $r)) {
    $auszug = Auszug $r.Text 200
    if (-not $auszug -and $r.Laenge -gt 0) { $auszug = "(" + $r.Laenge + " Bytes " + $r.Typ + ")" }
    $zusatz = ""
    if ($auszug) { $zusatz = " - " + $auszug }
    return (Ergebnis $teil $nr $methode $pfadV $zugang $feld $ist $false ("Soll " + $soll + ", Ist " + $ist + $zusatz) $r)
  }
  if ($r.Status -ge 200 -and $r.Status -lt 300 -and $aufg.Count -gt 0) {
    $m = InhaltPruefen $aufg.ToArray() $r $zugang $werte $kopf
    if ($m) { return (Ergebnis $teil $nr $methode $pfadV $zugang $feld $ist $false ("Ist " + $ist + ", Inhalt: " + $m) $r) }
  }
  return (Ergebnis $teil $nr $methode $pfadV $zugang $feld $ist $true "" $r)
}

# Sonderzustand: eine Anfrage mit eigenem Kopf und Feld "Status [Pruefungen]"
function Sonder([string]$name, [string]$methode, [string]$pfad, $koerper, $kopf, [string]$feld, [string]$zugang) {
  $e = Zelle "Sonder" "-" $methode $pfad ([string]$koerper) $zugang $feld @() $kopf
  if ($e.Gut) { Write-Host ("OK    " + $name) -ForegroundColor Green }
  else { Write-Host ("FEHL  " + $name + " - " + $e.Text) -ForegroundColor Red }
  return $e
}

# Passender Aufruf aus /openapi/v1.json: gleiche Methode, Pfad passt zur Vorlage; bei mehreren der genaueste
function AufrufZu([string]$methode, [string]$pfad) {
  $p = $pfad.Split("?")[0].ToLowerInvariant()
  $best = $null
  foreach ($o in $script:Ops) {
    if ($o.Methode -ne $methode) { continue }
    if ($p -match $o.Muster) {
      if ($null -eq $best -or $o.Parameter -lt $best.Parameter) { $best = $o }
    }
  }
  return $best
}

function ApiBeenden() {
  if ($null -ne $script:proc -and -not $script:proc.HasExited) {
    Stop-Process -Id $script:proc.Id -Force -ErrorAction SilentlyContinue
    [void]$script:proc.WaitForExit(15000)
  }
  if (Test-Path $PidDatei) { Remove-Item -Path $PidDatei -Force -ErrorAction SilentlyContinue }
}

function LogZeigen() {
  foreach ($datei in @($LogDatei, $LogFehlerDatei)) {
    if (Test-Path $datei) {
      Write-Host ("--- letzte Zeilen " + $datei + " ---") -ForegroundColor Yellow
      Get-Content -Path $datei -Tail 25 | ForEach-Object { Write-Host ("  " + $_) }
    }
  }
}

# ---------------------------------------------------------------------
#  Tabellen lesen
# ---------------------------------------------------------------------

function TorLesen() {
  $kopf = $null
  $roh = [IO.File]::ReadAllLines($CsvDatei, [Text.Encoding]::UTF8)
  for ($i = 0; $i -lt $roh.Length; $i++) {
    $l = $roh[$i]
    if ($l.Trim().Length -eq 0 -or $l.TrimStart().StartsWith("#")) { continue }
    if ($null -eq $kopf) {
      $kopf = $l.Trim()
      if ($kopf -ne $Spalten) { throw ("TS_rechte.csv: Kopfzeile passt nicht. Erwartet: " + $Spalten) }
      continue
    }
    $n = $Zugaenge.Count
    $t = $l.Split([char[]]@(';'), $n + 4)
    if ($t.Length -ne $n + 4) { throw ("TS_rechte.csv Zeile " + ($i + 1) + ": " + $t.Length + " statt " + ($n + 4) + " Spalten") }
    $werte = @{}
    for ($k = 0; $k -lt $n; $k++) {
      $w = $t[3 + $k].Trim().Replace([string][char]0x2013, "-")
      if ($w -cnotmatch '^(\+|401|403|403A|-)E?$') { throw ("TS_rechte.csv Zeile " + ($i + 1) + ", " + $Zugaenge[$k] + ": unbekannter Wert '" + $w + "'") }
      $werte[$Zugaenge[$k]] = $w
    }
    $Tabelle.Add([pscustomobject]@{ Nr = ($i + 1); Methode = $t[0].Trim().ToUpperInvariant(); Pfad = $t[1].Trim(); Koerper = $t[2].Trim(); Werte = $werte; Hinweis = $t[$n + 3].Trim() })
  }
}

$PruefMuster = '^(kein-grund|grund-nur-eigene|!?T:\S+|typ:\S+|csv-wie:\S+|(json|alle|jede|anzahl):[^=\s]+=\S*)$'

function ObjekteLesen() {
  $kopf = $null
  $roh = [IO.File]::ReadAllLines($ObjDatei, [Text.Encoding]::UTF8)
  $n = $ObjZugaenge.Count
  $spalten = 3 + $n + 3
  for ($i = 0; $i -lt $roh.Length; $i++) {
    $l = $roh[$i]
    if ($l.Trim().Length -eq 0 -or $l.TrimStart().StartsWith("#")) { continue }
    if ($null -eq $kopf) {
      $kopf = $l.Trim()
      if ($kopf -ne $ObjSpalten) { throw ("TS_objekte.csv: Kopfzeile passt nicht. Erwartet: " + $ObjSpalten) }
      continue
    }
    $wo = "TS_objekte.csv Zeile " + ($i + 1)
    $t = $l.Split([char[]]@(';'), $spalten)
    if ($t.Length -ne $spalten) { throw ($wo + ": " + $t.Length + " statt " + $spalten + " Spalten") }
    $methode = $t[0].Trim().ToUpperInvariant()
    if (@("GET", "POST", "PUT", "DELETE") -notcontains $methode) { throw ($wo + ": unbekannte Methode '" + $t[0] + "'") }
    $werte = @{}
    for ($k = 0; $k -lt $n; $k++) {
      $w = $t[3 + $k].Trim()
      $teile = @($w -split '\s+')
      if ($teile[0] -cnotmatch '^(200|400|401|403|403A|404|409|-)$') { throw ($wo + ", " + $ObjZugaenge[$k] + ": unbekannter Status '" + $teile[0] + "'") }
      if ($teile[0] -eq "-" -and $teile.Count -gt 1) { throw ($wo + ", " + $ObjZugaenge[$k] + ": '-' ohne Pruefungen") }
      for ($j = 1; $j -lt $teile.Count; $j++) {
        if ($teile[$j] -cnotmatch $PruefMuster) { throw ($wo + ", " + $ObjZugaenge[$k] + ": unbekannte Pruefung '" + $teile[$j] + "'") }
      }
      $werte[$ObjZugaenge[$k]] = $w
    }
    $ort = $t[3 + $n].Trim()
    if ($ort -cne "beide" -and $ort -cne "lokal") { throw ($wo + ": ort muss beide oder lokal sein") }
    if ($ort -eq "beide" -and $methode -ne "GET") { throw ($wo + ": schreibende Zeilen nur lokal") }
    $pr = @()
    $pt = $t[4 + $n].Trim()
    if ($pt) {
      $pr = @($pt -split '\s+')
      foreach ($p in $pr) { if ($p -cnotmatch $PruefMuster) { throw ($wo + ": unbekannte Pruefung '" + $p + "'") } }
    }
    $script:Objekte.Add([pscustomobject]@{ Nr = ($i + 1); Methode = $methode; Pfad = $t[1].Trim(); Koerper = $t[2].Trim(); Werte = $werte; Ort = $ort; Pruefung = $pr; Hinweis = $t[5 + $n].Trim() })
  }
}

# ---------------------------------------------------------------------
#  Tabellen abarbeiten
# ---------------------------------------------------------------------

function PasstFilter([string]$methode, [string]$pfad) {
  if (-not $Filter) { return $true }
  return (($methode + " " + $pfad) -like ("*" + $Filter + "*"))
}

# Stufe 1. Lokal: alle Zugaenge (Endung E: Wert davor). Testserver: anonym und desktop_falsch fuer alle Zeilen
# (Endung E -> 404), die Pruefkonten nur fuer lesende Zeilen; erlaubte teure Exporte nicht.
function TorTabelle() {
  if ($Filter) { Write-Host ("nur Zeilen mit '" + $Filter + "'") -ForegroundColor Yellow }
  foreach ($zeile in $Tabelle) {
    if (-not (PasstFilter $zeile.Methode $zeile.Pfad)) { continue }
    $fehler = New-Object System.Collections.Generic.List[string]
    $geprueft = 0
    foreach ($z in $Zugaenge) {
      $w = [string]$zeile.Werte[$z]
      $soll = $w
      if ($TsModus) {
        if ($z -eq "anonym" -or $z -eq "desktop_falsch") {
          if ($w.EndsWith("E")) { $soll = "404" }
          if ($soll -eq "-") { continue }
        } elseif ($TsZugaenge -contains $z) {
          if ($zeile.Methode -ne "GET" -or $w.EndsWith("E") -or $w -eq "-") { continue }
          if ($w -eq "+" -and (Teuer $zeile.Pfad)) { $script:uebersprungen++; continue }
        } else { continue }
      } else {
        if ($soll.EndsWith("E")) { $soll = $soll.Substring(0, $soll.Length - 1) }
        if ($soll -eq "-") { NichtAusgefuehrt "Tor" $zeile.Nr $zeile.Methode $zeile.Pfad $z $w; continue }
      }
      $werte = WerteFuer $z
      $pfad = Ersetze $zeile.Pfad $werte
      $offen = OffenerPlatzhalter $pfad
      $geprueft++
      if ($offen) {
        [void](Ergebnis "Tor" $zeile.Nr $zeile.Methode $zeile.Pfad $z $w "-" $false ("Platzhalter " + $offen + " unbekannt") $null)
        $fehler.Add("      " + $z + ": Platzhalter " + $offen + " unbekannt")
        continue
      }
      $koerper = $null
      if ($zeile.Koerper -eq "kaputt") { $koerper = $KaputtKoerper } elseif ($zeile.Koerper.Length -gt 0) { $koerper = $zeile.Koerper }
      $r = Anfrage $zeile.Methode $pfad $koerper (KopfFuer $z)
      $ist = IstText $r
      if (Bewerten $soll $r) {
        [void](Ergebnis "Tor" $zeile.Nr $zeile.Methode $zeile.Pfad $z $w $ist $true "" $r)
      } else {
        $auszug = Auszug $r.Text 200
        if (-not $auszug -and $r.Laenge -gt 0) { $auszug = "(" + $r.Laenge + " Bytes " + $r.Typ + ")" }
        [void](Ergebnis "Tor" $zeile.Nr $zeile.Methode $zeile.Pfad $z $w $ist $false $auszug $r)
        $zusatz = ""
        if ($auszug) { $zusatz = " - " + $auszug }
        $fehler.Add("      " + $z + ": Soll " + $soll + ", Ist " + $ist + $zusatz)
      }
    }
    if ($geprueft -eq 0) { continue }
    $kennung = $zeile.Methode.PadRight(7) + $zeile.Pfad
    if ($fehler.Count -eq 0) {
      Write-Host ("OK    " + $kennung + "  (" + $geprueft + ")") -ForegroundColor Green
    } else {
      Write-Host ("FEHL  " + $kennung + "  (Zeile " + $zeile.Nr + ")") -ForegroundColor Red
      foreach ($f in $fehler) { Write-Host $f -ForegroundColor Red }
    }
  }
}

# Stufe 2: lesende bzw. schreibende Zeilen der Objekt-Tabelle
function ObjektTabelle([bool]$schreibend) {
  foreach ($zeile in $script:Objekte) {
    if (($zeile.Methode -ne "GET") -ne $schreibend) { continue }
    if ($TsModus -and $zeile.Ort -ne "beide") { continue }
    if (-not (PasstFilter $zeile.Methode $zeile.Pfad)) { continue }
    $fehler = New-Object System.Collections.Generic.List[string]
    $geprueft = 0
    foreach ($z in $ObjZugaenge) {
      if ($TsModus -and $TsZugaenge -notcontains $z) { continue }
      $feld = [string]$zeile.Werte[$z]
      $soll = @($feld -split '\s+')[0]
      if ($soll -eq "-") {
        if (-not $TsModus) { NichtAusgefuehrt "Objekte" $zeile.Nr $zeile.Methode $zeile.Pfad $z $feld }
        continue
      }
      if ($TsModus -and $soll -eq "200" -and (Teuer $zeile.Pfad)) { $script:uebersprungen++; continue }
      $e = Zelle "Objekte" $zeile.Nr $zeile.Methode $zeile.Pfad $zeile.Koerper $z $feld $zeile.Pruefung $null
      $geprueft++
      if (-not $e.Gut) { $fehler.Add("      " + $z + ": " + $e.Text) }
    }
    if ($geprueft -eq 0) { continue }
    $kennung = $zeile.Methode.PadRight(7) + $zeile.Pfad
    if ($fehler.Count -eq 0) {
      Write-Host ("OK    " + $kennung + "  (" + $geprueft + ")") -ForegroundColor Green
    } else {
      Write-Host ("FEHL  " + $kennung + "  (Zeile " + $zeile.Nr + ")") -ForegroundColor Red
      foreach ($f in $fehler) { Write-Host $f -ForegroundColor Red }
    }
  }
}

# ---------------------------------------------------------------------
#  Anmeldungen und Werte je Zugang
# ---------------------------------------------------------------------

# PUT api/einstellungen: @(@("Schluessel", "wert"), ...)
function EinstellungKoerper($paare) {
  $teile = New-Object System.Collections.Generic.List[string]
  foreach ($p in $paare) { $teile.Add('{"schluessel":' + (J ([string]$p[0])) + ',"wert":' + (J ([string]$p[1])) + '}') }
  return ('{"aenderungen":[' + ($teile -join ",") + ']}')
}

# P7a: Fehlmeldung (heute bzw. von/bis, ganzer Tag, Eltern) als JSON-Koerper
function MeldungKoerper([string]$schuelerId, [string]$von, [string]$bis, [string]$weg) {
  return ('{"schuelerId":' + $schuelerId + ',"vonDatum":' + (J $von) + ',"vonStunde":null,"bisDatum":' + (J $bis) +
    ',"bisStunde":null,"gemeldetVon":"Eltern","weg":' + (J $weg) + '}')
}

function Anmelden([string]$name, [string]$passwort) {
  return (Anfrage "POST" "api/auth/login" ('{"benutzername":' + (J $name) + ',"passwort":' + (J $passwort) + '}') @{})
}

# {ich} = Kuerzel, {zust} = Zustaendigkeit (Klassenleitung/Stufenkoordination), {ich_schueler} = eigene Schueler-Id
function ZugangsWerte([string[]]$liste) {
  foreach ($z in $liste) {
    $kopf = KopfFuer $z
    $zw = @{}
    $r = Anfrage "GET" "api/auth/me" $null $kopf
    $o = Objekt $r
    if ($r.Status -ne 200 -or $null -eq $o) { throw ("api/auth/me fuer " + $z + ": HTTP " + $r.Status) }
    $zw["rolle"] = [string]$o.rolle
    $zw["passwortpflicht"] = [string]$o.mussPasswortAendern
    $zw["faktor"] = [string]$o.faktorEinrichten
    if ($o.lehrerKuerzel) { $zw["ich"] = [string]$o.lehrerKuerzel }
    # P7a/P7b-1: Sekretariat und Eltern haben kein Kuerzel - fuer die Zeilen mit {ich} ein fremdes (die Mittelschicht antwortet 403)
    if (($o.rolle -eq "Sekretariat" -or $o.rolle -eq "Eltern") -and -not $zw.ContainsKey("ich")) { $zw["ich"] = "L1" }
    if ($o.rolle -eq "Klassenlehrer" -or $o.rolle -eq "Stufenkoordination") {
      $r2 = Anfrage "GET" "api/konten/rechte" $null $kopf
      $o2 = Objekt $r2
      if ($r2.Status -ne 200 -or $null -eq $o2) { throw ("api/konten/rechte fuer " + $z + ": HTTP " + $r2.Status) }
      $zs = @($o2.zustaendig)
      if ($zs.Count -ge 1 -and $zs[0]) { $zw["zust"] = [string]$zs[0] }
      if ($zs.Count -gt 1) { Write-Host ("Hinweis: " + $z + " ist fuer mehrere zustaendig (" + ($zs -join ", ") + ") - TS nimmt " + $zs[0]) -ForegroundColor Yellow }
    }
    if ($o.rolle -eq "Schueler") {
      $r3 = Anfrage "GET" "api/woche/ich" $null $kopf
      $o3 = Objekt $r3
      if ($r3.Status -ne 200 -or $null -eq $o3 -or $null -eq $o3.schueler) { throw ("api/woche/ich fuer " + $z + ": HTTP " + $r3.Status) }
      $zw["ich_schueler"] = [string]$o3.schueler.id
      $zw["gruppen"] = (@($o3.schueler.lerngruppen) -join ",")
    }
    $script:ZWerte[$z] = $zw
  }
}

# GET als JSON (Woerterbuch/Liste); Fehler -> Abbruch
function HoleJson([string]$pfad, [string]$zugang) {
  $r = Anfrage "GET" $pfad $null (KopfFuer $zugang)
  if ($r.Status -ne 200) { throw ("GET " + $pfad + " (" + $zugang + "): HTTP " + $r.Status + " " + (Auszug $r.Text 200)) }
  return , (JsonLesen $r.Text)
}

# Letzte zurueckliegende Stunde eines Wochenplans mit Klassenbuch und Status Normal, die zu den Bedingungen passt
function StundeWaehlen($plan, [string]$vor, [string]$nurLehrer, [string]$nichtLehrer, [string]$mitKlasse, [string]$ohneKlasse) {
  $treffer = $null
  $tage = Feld $plan "tage"
  foreach ($tg in $tage) {
    $d = Tag (Feld $tg "datum")
    if ([string]::CompareOrdinal($d, $vor) -ge 0) { continue }
    $stunden = Feld $tg "stunden"
    foreach ($st in $stunden) {
      if ((Feld $st "klassenbuch") -ne $true) { continue }
      if ([string](Feld $st "status") -ne "Normal") { continue }
      $gl = [string](Feld $st "grundLehrer")
      $le = [string](Feld $st "lehrer")
      $kl = Feld $st "klassen"
      if ($nurLehrer -and ($gl -ine $nurLehrer -or $le -ine $nurLehrer)) { continue }
      if ($nichtLehrer -and ($gl -ieq $nichtLehrer -or $le -ieq $nichtLehrer)) { continue }
      if ($mitKlasse -and -not (Enthaelt $kl $mitKlasse)) { continue }
      if ($ohneKlasse -and (Enthaelt $kl $ohneKlasse)) { continue }
      $treffer = [pscustomobject]@{ Datum = $d; Stunde = [string](Feld $st "stunde"); UNr = [string](Feld $st "grundUNr"); Lehrer = $gl; Fach = [string](Feld $st "fach"); Klassen = (Zeige $kl) }
    }
  }
  return $treffer
}

function UnterrichtSetzen([string]$endung, $st) {
  $script:Werte["datum" + $endung] = $st.Datum
  $script:Werte["stunde" + $endung] = $st.Stunde
  $script:Werte["unr" + $endung] = $st.UNr
  $script:Werte["lehrer" + $endung] = $st.Lehrer
}

function UnterrichtText($st) {
  return ("UNr " + $st.UNr + " " + $st.Fach + " " + $st.Lehrer + " " + $st.Klassen + ", " + $st.Datum + " " + $st.Stunde + ". Std.")
}

# ---------------------------------------------------------------------
#  Lokaler Lauf: Datenstand TS-2 und Sonderzustaende
# ---------------------------------------------------------------------

function NeuesPasswort() {
  return ("Ts2-" + (-join ((1..20) | ForEach-Object { [char](Get-Random -Minimum 97 -Maximum 123) })) + "-7")
}

function KlassenSchueler($gruppen, [string]$klasse) {
  $g = @($gruppen | Where-Object { [string]$_.bezeichnung -ieq $klasse -and [string]$_.typ -eq "Klasse" })
  if ($g.Count -ne 1) { throw ("Klasse " + $klasse + " nicht eindeutig gefunden (" + $g.Count + ")") }
  $r = Anfrage "GET" ("api/lerngruppen/" + $g[0].id + "/schueler") $null (KopfFuer "admin")
  $o = Objekt $r
  if ($r.Status -ne 200 -or $null -eq $o) { throw ("Teilnehmer der " + $klasse + ": HTTP " + $r.Status) }
  return @($o.schueler | ForEach-Object { [string]$_.id })
}

function Ts2Datenstand() {
  $admin = KopfFuer "admin"
  # Schueler-Platzhalter
  $r = Anfrage "GET" "api/lerngruppen?typ=Klasse" $null $admin
  if ($r.Status -ne 200) { throw ("api/lerngruppen: HTTP " + $r.Status) }
  $gruppen = @(Objekt $r)
  $eigene = @(KlassenSchueler $gruppen $script:Werte["klasse"])
  $fremde = @(KlassenSchueler $gruppen $script:Werte["klasse_fremd"])
  $script:Werte["schueler"] = $script:ZWerte["schueler_si"]["ich_schueler"]
  $script:Werte["schueler_stufe"] = $script:ZWerte["schueler_sii"]["ich_schueler"]
  if ($eigene -notcontains $script:Werte["schueler"]) { throw ("s05A gehoert nicht zur " + $script:Werte["klasse"]) }
  $andere = @($eigene | Where-Object { $_ -ne $script:Werte["schueler"] })
  if ($andere.Count -lt 1 -or $fremde.Count -lt 1) { throw "zu wenige Schueler in den Klassen" }
  $script:Werte["schueler2"] = $andere[0]
  $script:Werte["schueler_fremd"] = $fremde[0]
  Write-Host ("Schueler: " + $script:Werte["klasse"] + " Id " + $script:Werte["schueler"] + " (s05A) und " + $script:Werte["schueler2"] + ", " +
    $script:Werte["klasse_fremd"] + " Id " + $script:Werte["schueler_fremd"] + ", Stufe Id " + $script:Werte["schueler_stufe"] + " (sQ1)")

  # Konten anlegen (admin). Erste Lehrkraft: Sonderzustand "Startpasswort", dann eigenes Passwort.
  $ersteLehrkraft = $true
  foreach ($k in @($Daten.ts2.konten)) {
    $sid = "null"
    if ([string]$k.schueler) { $sid = [string]$script:Werte[[string]$k.schueler] }
    $kz = "null"
    if ([string]$k.kuerzel) { $kz = J ([string]$k.kuerzel) }
    $body = '{"rolle":' + (J ([string]$k.rolle)) + ',"benutzername":' + (J ([string]$k.benutzername)) + ',"lehrerKuerzel":' + $kz +
      ',"schuelerId":' + $sid + ',"zustaendig":null}'
    $r = Anfrage "POST" "api/konten" $body $admin
    $o = Objekt $r
    if ($r.Status -ne 200 -or $null -eq $o -or -not $o.startPasswort) { throw ("Konto " + $k.benutzername + " nicht angelegt: HTTP " + $r.Status + " " + (Auszug $r.Text 200)) }
    $start = [string]$o.startPasswort
    Write-Host ("Konto " + $k.benutzername + " (" + $k.rolle + ") angelegt, Id " + $o.konto.id)
    if (-not [string]$k.zugang) { continue }
    $r = Anmelden ([string]$k.benutzername) $start
    $o = Objekt $r
    if ($r.Status -ne 200 -or $null -eq $o -or -not $o.token) { throw ("Anmeldung " + $k.benutzername + " mit Startpasswort: HTTP " + $r.Status) }
    $k0 = @{ "Authorization" = ("Bearer " + [string]$o.token) }
    if ($ersteLehrkraft) {
      $ersteLehrkraft = $false
      Write-Host ("Sonderzustand Startpasswort (" + $k.benutzername + "):")
      [void](Sonder "Startpasswort: api/auth/me erlaubt" "GET" "api/auth/me" $null $k0 "200 json:mussPasswortAendern=true" "")
      [void](Sonder "Startpasswort: eigener Plan gesperrt" "GET" "api/woche/ich?datum={heute}" $null $k0 "403A T:passwortAendern" "")
      [void](Sonder "Startpasswort: Vertretungen gesperrt" "GET" ("api/plan/lehrer/" + $k.kuerzel + "?datum={heute}") $null $k0 "403A T:passwortAendern" "")
      [void](Sonder "Startpasswort: Admin-Bereich gesperrt (Mittelschicht vor dem Tor)" "GET" "api/einstellungen" $null $k0 "403A T:passwortAendern" "")
    }
    $neu = NeuesPasswort
    $r = Anfrage "POST" "api/auth/passwort" ('{"altesPasswort":' + (J $start) + ',"neuesPasswort":' + (J $neu) + '}') $k0
    $o = Objekt $r
    if ($r.Status -ne 200 -or $null -eq $o -or -not $o.token) { throw ("Passwort von " + $k.benutzername + " nicht geaendert: HTTP " + $r.Status + " " + (Auszug $r.Text 200)) }
    $script:Tokens[[string]$k.zugang] = [string]$o.token
  }
  ZugangsWerte @("lehrer3", "lehrer4")
  if ($script:ZWerte["lehrer3"]["passwortpflicht"] -ne "False") { Feststellen "Sonder" "Startpasswort: nach dem Aendern frei" $false "mussPasswortAendern noch gesetzt" }
  else { Feststellen "Sonder" "Startpasswort: nach dem Aendern frei" $true "" }

  # Konto-Ids der Schuelerkonten
  $r = Anfrage "GET" "api/konten?rolle=Schueler&limit=1000" $null $admin
  $o = Objekt $r
  if ($r.Status -ne 200 -or $null -eq $o) { throw ("api/konten: HTTP " + $r.Status) }
  foreach ($paar in @(@("konto", $Daten.zugaenge.schueler_si.benutzername), @("konto_stufe", $Daten.zugaenge.schueler_sii.benutzername), @("konto_fremd", "s07A"))) {
    $treffer = @($o.konten | Where-Object { [string]$_.benutzername -ieq [string]$paar[1] })
    if ($treffer.Count -ne 1) { throw ("Konto " + $paar[1] + " nicht gefunden") }
    $script:Werte[$paar[0]] = [string]$treffer[0].id
  }

  # Stundenblaetter (admin): wer fehlt, Thema, Hausaufgabe
  foreach ($b in @($Daten.ts2.stundenblaetter)) {
    $ein = New-Object System.Collections.Generic.List[string]
    foreach ($s in @($b.fehlt)) { $ein.Add('{"schuelerId":' + [string]$script:Werte[[string]$s] + ',"status":"Fehlt","minuten":null}') }
    $body = '{"datum":' + (J (Tag $b.datum)) + ',"stunde":' + (J $b.stunde) + ',"grundUNr":' + (J $b.unr) + ',"grundLehrer":' + (J ([string]$b.lehrer)) +
      ',"version":0,"eintraege":[' + ($ein -join ",") + '],"anwesenheitErfassen":true,"folgestundeUebernehmen":false' +
      ',"inhalt":{"thema":' + (J ([string]$b.thema)) + ',"hausaufgabe":' + (J ([string]$b.hausaufgabe)) + ',"faellig":' + (J (Tag $b.faellig)) + '}}'
    $r = Anfrage "PUT" "api/klassenbuch/stunde" $body $admin
    if ($r.Status -ne 200) { throw ("Stundenblatt UNr " + $b.unr + " nicht gespeichert: HTTP " + $r.Status + " " + (Auszug $r.Text 200)) }
  }
  Write-Host ("Stundenblaetter: " + @($Daten.ts2.stundenblaetter).Count + " (Fehlzeiten, Thema, Hausaufgabe)")

  $e = $Daten.ts2.entschuldigung
  $body = '{"von":' + (J (Tag $e.von)) + ',"bis":' + (J (Tag $e.bis)) + ',"grund":' + (J ([string]$e.grund)) + '}'
  $r = Anfrage "POST" ("api/fehlzeiten/schueler/" + $script:Werte[[string]$e.schueler] + "/entschuldigung") $body $admin
  if ($r.Status -ne 200) { throw ("Entschuldigung nicht eingetragen: HTTP " + $r.Status + " " + (Auszug $r.Text 200)) }

  # Ids der Fehlstunden am Testdatum
  foreach ($paar in @(@("fz", "schueler"), @("fz_fremd", "schueler_fremd"), @("fz_stufe", "schueler_stufe"))) {
    $r = Anfrage "GET" ("api/fehlzeiten/schueler/" + $script:Werte[$paar[1]]) $null $admin
    if ($r.Status -ne 200) { throw ("Fehlzeiten " + $paar[1] + ": HTTP " + $r.Status) }
    $doc = JsonLesen $r.Text
    $id = $null
    foreach ($x in (Feld $doc "eintraege")) { if ((Tag (Feld $x "datum")) -eq $script:Werte["heute"]) { $id = [string](Feld $x "id") } }
    if (-not $id) { throw ("keine Fehlstunde am " + $script:Werte["heute"] + " fuer " + $paar[1]) }
    $script:Werte[$paar[0]] = $id
  }
  Write-Host ("Konten-Ids: s05A " + $script:Werte["konto"] + ", sQ1 " + $script:Werte["konto_stufe"] + ", s07A " + $script:Werte["konto_fremd"] +
    "; Fehlstunden-Ids " + $script:Werte["fz"] + ", " + $script:Werte["fz_fremd"] + ", " + $script:Werte["fz_stufe"])

  # P7a: Fehlmeldungen heute, ganzer Tag - sek fuer {schueler} (05A), admin fuer {schueler_fremd} (07A), koQ1 fuer {schueler_stufe}
  $h = $script:Werte["heute"]
  foreach ($m in @(@("meldung", "sekretariat", "schueler"), @("meldung_fremd", "admin", "schueler_fremd"), @("meldung_stufe", "stufenkoord", "schueler_stufe"))) {
    $r = Anfrage "POST" "api/meldungen" (MeldungKoerper ([string]$script:Werte[$m[2]]) $h $h "Telefonisch") (KopfFuer $m[1])
    $o = Objekt $r
    if ($r.Status -ne 200 -or $null -eq $o -or -not $o.id) { throw ("Meldung (" + $m[1] + ") nicht eingetragen: HTTP " + $r.Status + " " + (Auszug $r.Text 200)) }
    $script:Werte[$m[0]] = [string]$o.id
  }
  # Suchtext fuer api/meldungen/suche: Vor- und Nachname von {schueler}
  $r = Anfrage "GET" ("api/schueler/" + $script:Werte["schueler"]) $null $admin
  $o = Objekt $r
  if ($r.Status -ne 200 -or $null -eq $o) { throw ("api/schueler/" + $script:Werte["schueler"] + ": HTTP " + $r.Status) }
  $script:Werte["schueler_q"] = [Uri]::EscapeDataString(([string]$o.vorname + " " + [string]$o.nachname).Trim())
  Write-Host ("Meldungen-Ids: sek " + $script:Werte["meldung"] + " (05A), admin " + $script:Werte["meldung_fremd"] + " (07A), koQ1 " +
    $script:Werte["meldung_stufe"] + " (Q1)")

  # P7b-1: eltern (seed-konten) ist mit dem Kind von s05A (Sek I) und dem von sQ1 (Sek II) verknuepft, nicht mit dem der 07A
  $script:Werte["kind"] = $script:Werte["schueler"]
  $script:Werte["kind_stufe"] = $script:Werte["schueler_stufe"]
  $script:Werte["kind_fremd"] = $script:Werte["schueler_fremd"]
  $r = Anfrage "GET" "api/eltern/kinder" $null (KopfFuer "eltern")
  if ($r.Status -ne 200) { throw ("api/eltern/kinder (eltern): HTTP " + $r.Status + " " + (Auszug $r.Text 200)) }
  $doc = JsonLesen $r.Text
  $ids = New-Object System.Collections.Generic.List[string]
  foreach ($k in (Feld $doc "kinder")) { $ids.Add([string](Feld $k "id")) }
  $soll = (@($script:Werte["kind"], $script:Werte["kind_stufe"]) | Sort-Object) -join ","
  $ist = (@($ids) | Sort-Object) -join ","
  if ($soll -ne $ist) { throw ("eltern ist mit den Schueler-Ids " + $ist + " verknuepft statt mit " + $soll + " (Kinder von s05A und sQ1)") }
  foreach ($paar in @(@("verkn", "kind"), @("verkn_stufe", "kind_stufe"))) {
    $doc = HoleJson ("api/eltern/schueler/" + $script:Werte[$paar[1]]) "admin"
    $v = ""
    foreach ($x in (Feld $doc "konten")) {
      if ([string](Feld $x "benutzername") -eq "eltern") { $v = [string](Feld $x "verknuepfungId"); $script:Werte["konto_eltern"] = [string](Feld $x "kontoId") }
    }
    if (-not $v) { throw ("Verknuepfung eltern - Schueler-Id " + $script:Werte[$paar[1]] + " nicht gefunden") }
    $script:Werte[$paar[0]] = $v
  }
  Write-Host ("Elternzugang: eltern (Konto-Id " + $script:Werte["konto_eltern"] + ") mit Schueler-Id " + $script:Werte["kind"] + " (05A, Verknuepfung " +
    $script:Werte["verkn"] + ") und " + $script:Werte["kind_stufe"] + " (Q1, Verknuepfung " + $script:Werte["verkn_stufe"] + ")")

  # P7b-2: Eintraege zum Kind - nach dem Einschalten in Schritt 5 geschrieben: L1 in {unr} fuer {kind} Hinweis (fuer Eltern frei)
  # und Lob (nicht frei), fuer {schueler2} eine Ermahnung, ein Klasseneintrag; koQ1 (Kuerzel L2) in UNr 201 (DL1_Q1_L2, Montag
  # 1. Stunde, siehe TS_daten.json) fuer {kind_stufe} einen Hinweis (Sek II fuer Eltern aus)
  $st = '"datum":' + (J $script:Werte["datum"]) + ',"stunde":' + $script:Werte["stunde"] + ',"grundUNr":' + $script:Werte["unr"] +
    ',"grundLehrer":' + (J $script:Werte["lehrer"])
  $st201 = '"datum":' + (J $h) + ',"stunde":1,"grundUNr":201,"grundLehrer":"L2"'
  $eintraege = @(
    @("lehrer", $st, "Schueler", $script:Werte["kind"], "Hinweis", "TS-Eintrag-Hinweis"),
    @("lehrer", $st, "Schueler", $script:Werte["kind"], "Lob", "TS-Eintrag-Lob"),
    @("lehrer", $st, "Schueler", $script:Werte["schueler2"], "Ermahnung", "TS-Eintrag-andere"),
    @("lehrer", $st, "Klasse", "", "Hinweis", "TS-Klasseneintrag"),
    @("stufenkoord", $st201, "Schueler", $script:Werte["kind_stufe"], "Hinweis", "TS-Eintrag-Q1"))
  foreach ($e in $eintraege) {
    $ids = "[]"
    if ($e[3]) { $ids = "[" + $e[3] + "]" }
    $body = '{' + $e[1] + ',"art":' + (J $e[2]) + ',"schuelerIds":' + $ids + ',"kategorie":' + (J $e[4]) + ',"text":' + (J $e[5]) + '}'
    $r = Anfrage "POST" "api/eintraege/stunde" $body (KopfFuer $e[0])
    if ($r.Status -ne 200) { throw ("Eintrag " + $e[5] + " nicht angelegt: HTTP " + $r.Status + " " + (Auszug $r.Text 200)) }
  }
  # P7b-2: admin meldet {kind} fuer morgen krank ({meldung_kind} - Eltern duerfen sie nicht zuruecknehmen)
  $morgen = ([datetime]::ParseExact($h, "yyyy-MM-dd", [Globalization.CultureInfo]::InvariantCulture)).AddDays(1).ToString("yyyy-MM-dd")
  $r = Anfrage "POST" "api/meldungen" (MeldungKoerper ([string]$script:Werte["kind"]) $morgen $morgen "Telefonisch") (KopfFuer "admin")
  $o = Objekt $r
  if ($r.Status -ne 200 -or $null -eq $o -or -not $o.id) { throw ("Meldung (admin, morgen) nicht eingetragen: HTTP " + $r.Status + " " + (Auszug $r.Text 200)) }
  $script:Werte["meldung_kind"] = [string]$o.id
  # P7b-2: volljaehriger Schueler sVoll (seed-konten: erster volljaehriger Pseudo-Schueler) - nur fuer die Sonderzustaende
  $sv = $Daten.zugaenge.schueler_voll
  $r = Anmelden ([string]$sv.benutzername) ([string]$sv.passwort)
  $o = Objekt $r
  if ($r.Status -ne 200 -or $null -eq $o -or -not $o.token) { throw ("Anmeldung " + $sv.benutzername + ": HTTP " + $r.Status + " " + (Auszug $r.Text 200)) }
  $script:Tokens["schueler_voll"] = [string]$o.token
  $doc = HoleJson "api/woche/ich" "schueler_voll"
  $script:Werte["kind_voll"] = [string](PfadWert $doc "schueler.id")
  $me = HoleJson "api/auth/me" "schueler_voll"
  if ([string](PfadWert $me "schueler.volljaehrig") -ne "True") { throw ($sv.benutzername + " ist nicht volljaehrig - seed/pseudodaten pruefen") }
  Write-Host ("P7b-2: " + $eintraege.Count + " Eintraege, Meldung fuer morgen (Id " + $script:Werte["meldung_kind"] + "), " + $sv.benutzername +
    " volljaehrig (Schueler-Id " + $script:Werte["kind_voll"] + ")")
}

function Sonderzustaende() {
  $kl = KopfFuer "klassenltg"
  $sk = KopfFuer "stufenkoord"
  $alt = KopfFuer "schueler_si"
  $s1 = $Daten.zugaenge.schueler_si
  $gut = '{"benutzername":' + (J ([string]$s1.benutzername)) + ',"passwort":' + (J ([string]$s1.passwort)) + '}'
  $falsch = '{"benutzername":' + (J ([string]$s1.benutzername)) + ',"passwort":"ts-falsch-0000"}'
  Write-Host "Gesperrtes Konto (B6: Klassenleitung/Stufenkoordination sperren Schuelerkonten ihrer Zustaendigkeit):"
  [void](Sonder "KL sperrt das Schuelerkonto der eigenen Klasse" "POST" "api/konten/{konto}/sperren" $null $kl "200 json:gesperrt=true" "klassenltg")
  [void](Sonder "gesperrt: das alte Token gilt nicht mehr" "GET" "api/auth/me" $null $alt "401" "")
  [void](Sonder "gesperrt: Anmeldung mit falschem Passwort -> 401 (verraet nichts)" "POST" "api/auth/login" $falsch @{} "401" "")
  [void](Sonder "gesperrt: Anmeldung mit richtigem Passwort -> 403 mit Hinweis" "POST" "api/auth/login" $gut @{} "403A" "")
  [void](Sonder "KL entsperrt" "POST" "api/konten/{konto}/entsperren" $null $kl "200 json:gesperrt=false" "klassenltg")
  [void](Sonder "entsperrt: Anmeldung wieder moeglich" "POST" "api/auth/login" $gut @{} "200 T:token" "")
  [void](Sonder "SK sperrt das Schuelerkonto der eigenen Stufe" "POST" "api/konten/{konto_stufe}/sperren" $null $sk "200 json:gesperrt=true" "stufenkoord")
  [void](Sonder "SK entsperrt" "POST" "api/konten/{konto_stufe}/entsperren" $null $sk "200 json:gesperrt=false" "stufenkoord")

  Write-Host "Faktor-Pflicht fuer Lehrkraefte (Einstellung, nur Wegwerf-Datenbank):"
  $admin = KopfFuer "admin"
  $l4 = KopfFuer "lehrer4"
  $an = '{"aenderungen":[{"schluessel":"Anmeldung.FaktorPflichtLehrkraefte","wert":"true"}]}'
  $aus = '{"aenderungen":[{"schluessel":"Anmeldung.FaktorPflichtLehrkraefte","wert":"false"}]}'
  [void](Sonder "admin schaltet die Faktor-Pflicht fuer Lehrkraefte an" "PUT" "api/einstellungen" $an $admin "200" "admin")
  [void](Sonder "Faktor-Pflicht: api/auth/me meldet einrichten" "GET" "api/auth/me" $null $l4 "200 json:faktorEinrichten=einrichten" "")
  [void](Sonder "Faktor-Pflicht: eigener Plan gesperrt" "GET" "api/woche/ich?datum={heute}" $null $l4 "403A T:faktorEinrichten" "")
  [void](Sonder "Faktor-Pflicht: Einrichtung erlaubt" "GET" "api/auth/zweiter-faktor" $null $l4 "200" "")
  [void](Sonder "admin schaltet die Faktor-Pflicht wieder aus" "PUT" "api/einstellungen" $aus $admin "200" "admin")
  [void](Sonder "ohne Faktor-Pflicht: eigener Plan wieder frei" "GET" "api/woche/ich?datum={heute}" $null $l4 "200" "")

  # P7a (Entscheidungen 350, 354, 355): Schalter der Gruppe Sekretariat
  Write-Host "Sekretariat (Einstellungen, nur Wegwerf-Datenbank):"
  $sek = KopfFuer "sekretariat"
  $h = $script:Werte["heute"]
  $neu2 = MeldungKoerper "{schueler2}" $h $h "Telefonisch"
  [void](Sonder "admin schaltet das Sekretariat aus" "PUT" "api/einstellungen" (EinstellungKoerper @(,@("Sekretariat.An", "false"))) $admin "200" "admin")
  [void](Sonder "Sekretariat aus: Rechte -> 403 mit Hinweis" "GET" "api/meldungen/rechte" $null $sek "403A" "")
  [void](Sonder "Sekretariat aus: Eintragen -> 403 mit Hinweis" "POST" "api/meldungen" $neu2 $sek "403A" "")
  [void](Sonder "Sekretariat aus: Anmeldung bleibt (api/auth/me)" "GET" "api/auth/me" $null $sek "200 json:rolle=Sekretariat" "")
  [void](Sonder "admin schaltet das Sekretariat wieder an" "PUT" "api/einstellungen" (EinstellungKoerper @(,@("Sekretariat.An", "true"))) $admin "200" "admin")
  [void](Sonder "admin schaltet die Faktor-Pflicht fuer das Sekretariat an" "PUT" "api/einstellungen" (EinstellungKoerper @(,@("Sekretariat.FaktorPflicht", "true"))) $admin "200" "admin")
  [void](Sonder "Faktor-Pflicht Sekretariat: api/auth/me meldet einrichten" "GET" "api/auth/me" $null $sek "200 json:faktorEinrichten=einrichten" "")
  [void](Sonder "Faktor-Pflicht Sekretariat: Meldungen gesperrt" "GET" "api/meldungen/rechte" $null $sek "403A T:faktorEinrichten" "")
  [void](Sonder "Faktor-Pflicht Sekretariat: Einrichtung erlaubt" "GET" "api/auth/zweiter-faktor" $null $sek "200" "")
  [void](Sonder "admin schaltet die Faktor-Pflicht fuer das Sekretariat aus" "PUT" "api/einstellungen" (EinstellungKoerper @(,@("Sekretariat.FaktorPflicht", "false"))) $admin "200" "admin")
  [void](Sonder "ohne Faktor-Pflicht: Meldungen wieder frei" "GET" "api/meldungen/rechte" $null $sek "200 json:giltAlsEntschuldigung=false" "")
  [void](Sonder "admin: Meldung des Sekretariats gilt als Entschuldigung" "PUT" "api/einstellungen" (EinstellungKoerper @(,@("Sekretariat.GiltAlsEntschuldigung", "true"))) $admin "200" "admin")
  $e = Sonder "Sekretariat traegt ein (ganzer Tag) -> Entschuldigung entsteht" "POST" "api/meldungen" $neu2 $sek "200 json:entschuldigt=true" ""
  $o = $null
  if ($e.Gut) { $o = Objekt $e.R }
  if ($null -ne $o -and $o.id) {
    $script:Werte["meldung_auto"] = [string]$o.id
    [void](Sonder "Entschuldigung mit Vermerk aus Meldung" "GET" "api/fehlzeiten/schueler/{schueler2}" $null $admin '200 anzahl:entschuldigungen=1 T:"herkunft":"aus' "")
    [void](Sonder "Sekretariat uebernimmt nicht doppelt (409)" "POST" "api/meldungen/{meldung_auto}/entschuldigen" $null $sek "409" "")
    [void](Sonder "Ruecknahme durch das Sekretariat" "DELETE" "api/meldungen/{meldung_auto}" $null $sek "200" "")
    [void](Sonder "Ruecknahme loescht die automatische Entschuldigung mit" "GET" "api/fehlzeiten/schueler/{schueler2}" $null $admin '200 anzahl:entschuldigungen=0 !T:"herkunft":"aus' "")
  } else {
    Feststellen "Sonder" "Meldung mit Entschuldigung: weitere Pruefungen" $false "keine Meldungs-Id - siehe oben"
  }
  $ab3 = '{"schuelerId":{schueler2},"vonDatum":"{heute}","vonStunde":3,"bisDatum":"{heute}","bisStunde":null,"gemeldetVon":"Schule","weg":"Persoenlich"}'
  [void](Sonder "Meldung ab der 3. Stunde -> keine Entschuldigung (nur ganze Tage)" "POST" "api/meldungen" $ab3 $sek "200 json:entschuldigt=false" "")
  [void](Sonder "admin: Meldung gilt wieder nicht als Entschuldigung" "PUT" "api/einstellungen" (EinstellungKoerper @(,@("Sekretariat.GiltAlsEntschuldigung", "false"))) $admin "200" "admin")

  BetriebSonder           # EB-1a
  ElternP7b2Sonder
  ElternSonderzustaende
  TestkontenSonder        # LT (437, F3) - zuletzt: legt vier Konten an
}

# EB-1a (389-396): Seite Betrieb in der Entwicklung - Status, Einordnung aller Tabellen fuer "Probedaten entfernen", Entfernen und
# Freigeben nur im Echtbetrieb (409), Checkliste bestaetigen / teilweise / zuruecknehmen mit Protokoll, ungueltige Eingaben (400),
# Band in api/auth/me (nur Admin), SchILD-Status ohne Umstellung, "volljaehrig ab" nur Monatserster (400). Die Faelle des
# Echtbetriebs (Entfernen, Freigabe, Sperre "Freigabe") prueft EB-1.ps1 im Produktionstest. Am Ende ist die Checkliste leer.
function BtStand() {
  $r = Anfrage "GET" "api/betrieb/status" $null (KopfFuer "admin")
  if ($r.Status -ne 200) { return $null }
  return , (JsonLesen $r.Text)
}

function BtPunkt($doc, [string]$id) {
  if ($null -eq $doc) { return $null }
  foreach ($p in (PfadWert $doc "umstellung.punkte")) { if ([string](Feld $p "id") -eq $id) { return , $p } }
  return $null
}

# Ampel eines Punkts der Checkliste nach dem letzten Speichern (und optional: bestaetigt gesetzt bzw. leer)
function BtPunktPruefen([string]$name, [string]$id, [string]$ampel, [string]$bestaetigt) {
  $p = BtPunkt (BtStand) $id
  $gut = ($null -ne $p -and [string](Feld $p "ampel") -eq $ampel)
  $b = $null
  if ($null -ne $p) { $b = Feld (Feld $p "bestaetigung") "bestaetigt" }
  if ($gut -and $bestaetigt -eq "ja") { $gut = ($null -ne $b -and [string]$b -ne "") }
  if ($gut -and $bestaetigt -eq "nein") { $gut = ($null -eq $b -or [string]$b -eq "") }
  $info = "Punkt " + $id + ": ampel " + [string](Feld $p "ampel") + ", bestaetigt " + (Zeige $b)
  Feststellen "Sonder" $name $gut $info
  return , $p
}

function BetriebSonder() {
  $admin = KopfFuer "admin"
  $desktop = @{ "X-Api-Key" = $Schluessel }
  $punkt = "api/betrieb/umstellung/punkt"
  Write-Host "Seite Betrieb (EB-1a, Entwicklung):"
  [void](Sonder "Betrieb: Status (Entwicklung, nicht freigegeben, 7 Punkte, 7 Zeilen)" "GET" "api/betrieb/status" $null $admin "200 json:status.betrieb=Entwicklung json:umstellung.betrieb=Entwicklung json:umstellung.freigabe.freigegeben=false json:umstellung.freigabe.moeglich=false anzahl:umstellung.punkte=7 anzahl:status.zeilen=7" "admin")
  [void](Sonder "Betrieb: Probedaten zaehlen - jede Tabelle eingeordnet, entfernen nur im Echtbetrieb" "POST" "api/betrieb/probedaten/zaehlen" $null $admin "200 json:moeglich=false anzahl:probleme=0 json:behalten=3 T:Echtbetrieb" "admin")
  [void](SonderFehler "Betrieb: Probedaten entfernen in der Entwicklung -> 409" "POST" "api/betrieb/probedaten/entfernen" '{"passwort":"ts-falsch","pruefsumme":"0"}' $admin 409 "Echtbetrieb" "")
  [void](SonderFehler "Betrieb: echte Daten freigeben in der Entwicklung -> 409" "POST" "api/betrieb/umstellung/freigeben" '{"passwort":"ts-falsch","verantwortung":true}' $admin 409 "Echtbetrieb" "")
  [void](Sonder "Betrieb: Band in api/auth/me fuer den Admin" "GET" "api/auth/me" $null $admin "200 json:betrieb.art=Entwicklung json:betrieb.umstellungOffen=false json:betrieb.sicherungFehlt=false" "admin")
  [void](Sonder "Betrieb: kein Band fuer Lehrkraefte" "GET" "api/auth/me" $null (KopfFuer "lehrer") "200 json:betrieb=null" "lehrer")
  [void](Sonder "Betrieb: SchILD-Status ohne Umstellung (Entwicklung)" "GET" "api/schild/status" $null $desktop "200 json:umstellungOffen=false json:offenePunkte=0" "desktop")
  # EB-1a-N (B1, 399): Punkt 1 hat den Knopf nur im Echtbetrieb ohne echte Daten vor der Freigabe - Gegenprobe in der Entwicklung
  # (der Echtbetrieb selbst: EB-1.ps1 -Admin im Produktionstest)
  $p1 = BtPunkt (BtStand) "probedaten"
  $k1 = $null
  if ($null -ne $p1) { $k1 = Feld $p1 "knopfMoeglich" }
  Feststellen "Sonder" "Betrieb: Punkt 1 ohne Knopf in der Entwicklung (B1)" ($null -ne $p1 -and $k1 -eq $false -and [string](Feld $p1 "ampel") -eq "gelb") ("knopfMoeglich " + (Zeige $k1) + ", ampel " + [string](Feld $p1 "ampel"))

  # Checkliste: Punkt 4 bestaetigen, teilweise, zuruecknehmen (Protokoll der Einstellungen)
  $vor = BtStand
  $offenVor = -1
  if ($null -ne $vor) { $offenVor = [int](PfadWert $vor "umstellung.offen") }
  [void](BtPunktPruefen "Betrieb: Punkt 4 vorher offen" "sicherungOrga" "gelb" "nein")
  [void](Sonder "Betrieb: Punkt 4 mit allen drei Haken bestaetigen" "POST" $punkt '{"punkt":"sicherungOrga","haken":["schluessel","kopie","anbieter"],"text":"TS-Pruefung Tresor"}' $admin "200" "admin")
  [void](BtPunktPruefen "Betrieb: Punkt 4 gruen und bestaetigt" "sicherungOrga" "gruen" "ja")
  $nach = BtStand
  $offenNach = -2
  if ($null -ne $nach) { $offenNach = [int](PfadWert $nach "umstellung.offen") }
  Feststellen "Sonder" "Betrieb: ein offener Punkt weniger" ($offenVor -ge 1 -and $offenNach -eq $offenVor - 1) ("vorher " + $offenVor + ", nachher " + $offenNach)
  [void](Sonder "Betrieb: Punkt 4 nur mit einem Haken" "POST" $punkt '{"punkt":"sicherungOrga","haken":["schluessel"]}' $admin "200" "admin")
  [void](BtPunktPruefen "Betrieb: Punkt 4 teilweise -> gelb, bestaetigt" "sicherungOrga" "gelb" "ja")
  [void](Sonder "Betrieb: Aenderungen im Protokoll der Einstellungen" "GET" "api/einstellungen/protokoll" $null $admin "200 T:Umstellung.Sicherung" "admin")
  [void](Sonder "Betrieb: Punkt 4 zuruecknehmen (alles leer)" "POST" $punkt '{"punkt":"sicherungOrga","haken":[]}' $admin "200" "admin")
  [void](BtPunktPruefen "Betrieb: Punkt 4 wieder offen, nicht bestaetigt" "sicherungOrga" "gelb" "nein")

  # Punkt 5 mit Kennung, Punkt 7 mit Pflichttext
  [void](Sonder "Betrieb: Punkt 5 mit Kennung (klein geschrieben)" "POST" $punkt '{"punkt":"schild","haken":["gesichert"],"kennung":"7f2a-91c3"}' $admin "200" "admin")
  $p5 = BtPunktPruefen "Betrieb: Punkt 5 gruen" "schild" "gruen" "ja"
  $k = $null
  if ($null -ne $p5) { $k = Feld (Feld $p5 "bestaetigung") "kennung" }
  Feststellen "Sonder" "Betrieb: Kennung gross gespeichert" ([string]$k -ceq "7F2A-91C3") ("kennung " + (Zeige $k))
  [void](Sonder "Betrieb: Punkt 7 alle Haken, ohne Zustaendigkeit" "POST" $punkt '{"punkt":"unterlagen","haken":["av","vvt","dsfa","tom","art13","personalrat","geraete"]}' $admin "200" "admin")
  [void](BtPunktPruefen "Betrieb: Punkt 7 ohne Zustaendigkeit -> gelb" "unterlagen" "gelb" "ja")
  [void](Sonder "Betrieb: Punkt 7 mit Zustaendigkeit" "POST" $punkt '{"punkt":"unterlagen","haken":["av","vvt","dsfa","tom","art13","personalrat","geraete"],"text":"TS: Schule (Verwaltung)"}' $admin "200" "admin")
  [void](BtPunktPruefen "Betrieb: Punkt 7 gruen" "unterlagen" "gruen" "ja")
  [void](Sonder "Betrieb: Punkt 5 zuruecknehmen" "POST" $punkt '{"punkt":"schild","haken":[],"kennung":""}' $admin "200" "admin")
  [void](Sonder "Betrieb: Punkt 7 zuruecknehmen" "POST" $punkt '{"punkt":"unterlagen","haken":[],"text":""}' $admin "200" "admin")
  [void](BtPunktPruefen "Betrieb: Punkt 7 wieder offen" "unterlagen" "gelb" "nein")

  # Ungueltige Eingaben (400 mit Feld)
  [void](SonderFehler "Betrieb: unbekannter Punkt -> 400" "POST" $punkt '{"punkt":"ts-gibt-es-nicht"}' $admin 400 '"feld":"punkt"' "")
  [void](SonderFehler "Betrieb: Probedaten sind kein Punkt mit Bestaetigung -> 400" "POST" $punkt '{"punkt":"probedaten","haken":[]}' $admin 400 '"feld":"punkt"' "")
  [void](SonderFehler "Betrieb: unbekannter Haken -> 400" "POST" $punkt '{"punkt":"sicherungOrga","haken":["ts-falsch"]}' $admin 400 '"feld":"haken"' "")
  [void](SonderFehler "Betrieb: Kennung im falschen Format -> 400" "POST" $punkt '{"punkt":"schild","haken":["gesichert"],"kennung":"ZZZZ"}' $admin 400 '"feld":"kennung"' "")
  [void](SonderFehler "Betrieb: Kennung bei Punkt 7 -> 400" "POST" $punkt '{"punkt":"unterlagen","kennung":"7F2A-91C3"}' $admin 400 '"feld":"kennung"' "")
  $lang = "x" * 1001
  [void](SonderFehler "Betrieb: Text zu lang -> 400" "POST" $punkt ('{"punkt":"sicherungOrga","text":"' + $lang + '"}') $admin 400 '"feld":"text"' "")

  # SchILD-Import: "volljaehrig ab" nur der Monatserste (Pruefung der Nutzlast, vor allem anderen)
  $imp = '{"probelauf":true,"schuljahr":' + (J $Schuljahr) + ',"abschnitt":1,"giltAb":' + (J $script:Werte["heute"]) +
    ',"pseudo":true,"schueler":[{"extId":"TSEB1aPruefsumme0001","nachname":"Test","vorname":"Eins","stufe":"05","klasse":"05A","status":2,"volljaehrigAb":"2034-05-15"}]}'
  [void](SonderFehler "SchILD: volljaehrig ab nicht am Monatsersten -> 400" "POST" "api/schild/import" $imp $desktop 400 "volljaehrigAb" "")
}

# P7b-2 (153, 154, 350, 362, 363; Nutzer 01.12.2026): Krankmeldung der Eltern mit "gilt als Entschuldigung" und Ruecknahme,
# Eintraege zum Kind "sichtbar ab dem Einschalten", volljaehrige Schueler (sVoll): selbst krank melden, Zustimmung "Meine Eltern
# duerfen weiter sehen"; Leseprotokoll, Auskunft (PDF). Laeuft vor ElternSonderzustaende - deren Login-Bremse fuer Codes am Ende
# sperrt "Kind hinzufuegen" fuer diese Adresse. Am Ende stehen die Schalter wie in Schritt 5, eltern hat wieder zwei Kinder.
function ElternP7b2Sonder() {
  $admin = KopfFuer "admin"
  $kl = KopfFuer "klassenltg"
  $sk = KopfFuer "stufenkoord"
  $l1 = KopfFuer "lehrer"
  $el = KopfFuer "eltern"
  $sv = KopfFuer "schueler_voll"
  $h = $script:Werte["heute"]
  Write-Host "P7b-2: Krankmeldung der Eltern, Eintraege zum Kind, Volljaehrige (nur Wegwerf-Datenbank):"
  # sQ1 neu anmelden (das Token von Schritt 5 gilt seit "SK sperrt das Schuelerkonto" nicht mehr)
  $s2 = $Daten.zugaenge.schueler_sii
  $r = Anmelden ([string]$s2.benutzername) ([string]$s2.passwort)
  $o = Objekt $r
  if ($r.Status -ne 200 -or $null -eq $o -or -not $o.token) { Feststellen "Sonder" "P7b-2: Anmeldung sQ1" $false ("HTTP " + $r.Status); return }
  $sq = @{ "Authorization" = ("Bearer " + [string]$o.token) }

  # Krankmeldung der Eltern: gilt als Entschuldigung (nur ganze Tage), die Ruecknahme nimmt sie mit (350)
  Schalten "admin: Krankmeldung in der App gilt als Entschuldigung" "Eltern.GiltAlsEntschuldigung" "true"
  $kh = '{"vonDatum":' + (J $h) + ',"vonStunde":null,"bisDatum":' + (J $h) + '}'
  $e = Sonder "Eltern melden das Kind fuer heute krank -> Entschuldigung entsteht" "POST" "api/eltern/kind/{kind}/meldungen" $kh $el "200 json:entschuldigt=true" ""
  $o = $null
  if ($e.Gut) { $o = Objekt $e.R }
  if ($null -ne $o -and $o.id) {
    $script:Werte["meldung_eltern"] = [string]$o.id
    [void](Sonder "Entschuldigung mit Vermerk aus Meldung (Eltern, App)" "GET" "api/fehlzeiten/schueler/{kind}" $null $admin "200 T:App)" "admin")
    [void](Sonder "KL sieht die Meldung der Eltern (Quelle Eltern, Weg App)" "GET" "api/meldungen/klasse/{klasse}" $null $kl '200 T:"id":{meldung_eltern},"schuelerId" T:"quelle":"Eltern" T:"weg":"App"' "klassenltg")
    [void](Sonder "Stundenblatt: abgemeldet (Eltern, App) ohne Art" "GET" "api/klassenbuch/stunde?datum={datum}&stunde={stunde}&unr={unr}&lehrer={lehrer}" $null $l1 "200 T:App) !T:Krankheit" "lehrer")
    [void](Sonder "Eltern sehen die Meldung als eigene, entschuldigt, zuruecknehmbar" "GET" "api/eltern/kind/{kind}/meldungen" $null $el '200 T:"id":{meldung_eltern},"vonDatum" T:"eigene":true T:"stand":"entschuldigt" T:"darfZuruecknehmen":true' "")
    [void](Sonder "Eltern nehmen die Meldung zurueck" "DELETE" "api/eltern/kind/{kind}/meldungen/{meldung_eltern}" $null $el "200" "")
    [void](Sonder "Ruecknahme loescht die automatische Entschuldigung mit" "GET" "api/fehlzeiten/schueler/{kind}" $null $admin "200 !T:App)" "admin")
    [void](Sonder "zurueckgenommen: noch einmal -> 404" "DELETE" "api/eltern/kind/{kind}/meldungen/{meldung_eltern}" $null $el "404" "")
  } else {
    Feststellen "Sonder" "Krankmeldung der Eltern: weitere Pruefungen" $false "keine Meldungs-Id - siehe oben"
  }
  Schalten "admin: gilt wieder nicht als Entschuldigung" "Eltern.GiltAlsEntschuldigung" "false"
  Schalten "admin: Krankmeldung Sek I fuer Eltern aus" "Eltern.KrankmeldungSekI" "false"
  [void](Sonder "Krankmeldung aus: Meldungen des Kindes -> 403 mit Hinweis" "GET" "api/eltern/kind/{kind}/meldungen" $null $el "403A" "")
  [void](Sonder "Krankmeldung aus: Bereich fehlt bei den Kindern" "GET" "api/eltern/kinder" $null $el '200 !T:"krankmeldung":true' "")
  Schalten "admin: Krankmeldung Sek I fuer Eltern wieder an" "Eltern.KrankmeldungSekI" "true"

  # Eintraege zum Kind (362): sichtbar nur, was nach dem Einschalten geschrieben wurde; Hinweis im Formular (363)
  [void](Sonder "Eltern sehen den Hinweis zum Kind" "GET" "api/eltern/kind/{kind}/eintraege" $null $el "200 T:TS-Eintrag-Hinweis" "")
  Schalten "admin: Kategorie Hinweis fuer Eltern aus" "Eltern.Eintrag.Hinweis" "false"
  [void](Sonder "keine Kategorie frei: Bereich Eintraege aus (403 mit Hinweis)" "GET" "api/eltern/kind/{kind}/eintraege" $null $el "403A" "")
  [void](Sonder "Formular: kein Hinweis fuer Eltern" "GET" "api/eintraege/stunde?datum={datum}&stunde={stunde}&unr={unr}&lehrer={lehrer}" $null $l1 '200 T:"fuerEltern":[]' "lehrer")
  Schalten "admin: Kategorie Hinweis wieder an (neuer Zeitpunkt)" "Eltern.Eintrag.Hinweis" "true"
  [void](Sonder "wieder an: der alte Hinweis bleibt verborgen" "GET" "api/eltern/kind/{kind}/eintraege" $null $el "200 !T:TS-Eintrag-Hinweis" "")
  $st = '"datum":' + (J $script:Werte["datum"]) + ',"stunde":' + $script:Werte["stunde"] + ',"grundUNr":' + $script:Werte["unr"] +
    ',"grundLehrer":' + (J $script:Werte["lehrer"])
  $neuH = '{' + $st + ',"art":"Schueler","schuelerIds":[' + $script:Werte["kind"] + '],"kategorie":"Hinweis","text":"TS-Eintrag-neu"}'
  $neuK = '{' + $st + ',"art":"Klasse","schuelerIds":[],"kategorie":"Hinweis","text":"TS-Klasse-neu"}'
  [void](Sonder "L1 schreibt einen neuen Hinweis zum Kind (Formular: fuer Eltern sichtbar)" "POST" "api/eintraege/stunde" $neuH $l1 '200 T:"fuerEltern":["Hinweis"]' "lehrer")
  [void](Sonder "L1 schreibt einen Klasseneintrag" "POST" "api/eintraege/stunde" $neuK $l1 "200" "lehrer")
  [void](Sonder "Eltern sehen den neuen Hinweis - nicht den Klasseneintrag" "GET" "api/eltern/kind/{kind}/eintraege" $null $el "200 T:TS-Eintrag-neu !T:TS-Klasse-neu !T:TS-Eintrag-Hinweis" "")
  $dsb = '{"aenderungen":[{"schluessel":"Eltern.Eintrag.Hinweis","wert":"true","abgestimmtAm":' + (J $h) + ',"abgestimmtMit":"TS"}]}'
  [void](Sonder "admin traegt nur die Abstimmung ein" "PUT" "api/einstellungen" $dsb $admin "200" "admin")
  [void](Sonder "nur Abstimmung: der Zeitpunkt bleibt, der neue Hinweis bleibt sichtbar" "GET" "api/eltern/kind/{kind}/eintraege" $null $el "200 T:TS-Eintrag-neu" "")
  Schalten "admin: Eintraege Sek I fuer Eltern aus" "Eltern.EintraegeSekI" "false"
  [void](Sonder "Sek I aus: 403 mit Hinweis" "GET" "api/eltern/kind/{kind}/eintraege" $null $el "403A" "")
  Schalten "admin: Eintraege Sek I wieder an (neuer Zeitpunkt)" "Eltern.EintraegeSekI" "true"
  [void](Sonder "Sek I wieder an: auch der neue Hinweis ist verborgen" "GET" "api/eltern/kind/{kind}/eintraege" $null $el "200 !T:TS-Eintrag-neu" "")

  # Leseprotokoll (P6b): Eintraege und Meldungen eines Kindes durch Eltern
  Schalten "admin: Leseprotokoll an" "Datenschutz.Leseprotokoll" "true"
  [void](Sonder "Eltern sehen die Eintraege des Kindes" "GET" "api/eltern/kind/{kind}/eintraege" $null $el "200" "")
  [void](Sonder "Eltern sehen die Meldungen des Kindes" "GET" "api/eltern/kind/{kind}/meldungen" $null $el "200" "")
  [void](Sonder "Leseprotokoll: Eintraege zum Kind, Rolle Eltern" "GET" "api/zugriffe/ansichten?ansicht=EintraegeEltern&konto=eltern" $null $admin '200 T:"rolle":"Eltern" T:"schuelerId":{kind},' "admin")
  [void](Sonder "Leseprotokoll: Krankmeldungen des Kindes, Rolle Eltern" "GET" "api/zugriffe/ansichten?ansicht=MeldungenKind&konto=eltern" $null $admin '200 T:"rolle":"Eltern" T:"schuelerId":{kind},' "admin")
  Schalten "admin: Leseprotokoll wieder aus" "Datenschutz.Leseprotokoll" "false"

  # Volljaehrige melden sich selbst krank (Schalter der Karte Schueler, Standard aus); sQ1 ist minderjaehrig
  [void](Sonder "sVoll: api/auth/me meldet volljaehrig, ohne Krankmeldung, ohne Eltern" "GET" "api/auth/me" $null $sv "200 json:schueler.volljaehrig=true json:schueler.krankmeldung=false json:schueler.eltern=0 json:schueler.elternzugang=true" "")
  [void](Sonder "Schalter aus: selbst krank melden -> 403 mit Hinweis" "GET" "api/meldungen/ich" $null $sv "403A" "")
  Schalten "admin: Volljaehrige melden sich selbst krank - an" "Schueler.KrankmeldungVolljaehrig" "true"
  [void](Sonder "an: api/auth/me meldet krankmeldung" "GET" "api/auth/me" $null $sv "200 json:schueler.krankmeldung=true" "")
  [void](Sonder "an: sQ1 (minderjaehrig) weiter 403 mit Hinweis" "GET" "api/meldungen/ich" $null $sq "403A" "")
  [void](Sonder "an: eigene Meldungen mit Grenzen" "GET" "api/meldungen/ich" $null $sv '200 T:"frueh":"{heute}" T:"spaet":"2026-12-07"' "")
  $e = Sonder "sVoll meldet sich fuer heute krank" "POST" "api/meldungen/ich" $kh $sv "200 json:entschuldigt=false" ""
  $o = $null
  if ($e.Gut) { $o = Objekt $e.R }
  if ($null -ne $o -and $o.id) {
    $script:Werte["meldung_selbst"] = [string]$o.id
    [void](Sonder "dieselbe Meldung noch einmal -> 409" "POST" "api/meldungen/ich" $kh $sv "409" "")
    [void](Sonder "SK sieht die Meldung (Quelle Schueler, Weg App)" "GET" "api/meldungen/klasse/{stufe}" $null $sk '200 T:"id":{meldung_selbst},"schuelerId" T:"quelle":"Schueler" T:"weg":"App"' "stufenkoord")
    [void](Sonder "Meldung eines anderen Schuelers -> 404" "DELETE" "api/meldungen/ich/{meldung_stufe}" $null $sv "404" "")
    [void](Sonder "sVoll nimmt die eigene Meldung zurueck" "DELETE" "api/meldungen/ich/{meldung_selbst}" $null $sv "200" "")
    [void](Sonder "zurueckgenommen: noch einmal -> 404" "DELETE" "api/meldungen/ich/{meldung_selbst}" $null $sv "404" "")
  } else {
    Feststellen "Sonder" "Krankmeldung selbst: weitere Pruefungen" $false "keine Meldungs-Id - siehe oben"
  }
  [void](Sonder "zu weit im Voraus -> 400" "POST" "api/meldungen/ich" ('{"vonDatum":' + (J $h) + ',"vonStunde":null,"bisDatum":"2026-12-14"}') $sv "400" "")
  Schalten "admin: Volljaehrige melden sich selbst krank - wieder aus" "Schueler.KrankmeldungVolljaehrig" "false"

  # Zustimmung (154): ohne Zustimmung kein Code, mit Zustimmung sehen Eltern das volljaehrige Kind, Widerruf wirkt sofort
  [void](Sonder "sVoll: Meine Eltern - volljaehrig, noch kein Elternkonto" "GET" "api/eltern/ich" $null $sv "200 json:volljaehrig=true json:darfAendern=true json:elternWeiterSehen=false anzahl:konten=0 T:erlaube" "")
  [void](Sonder "SK: Elternzugang... volljaehrig ohne Zustimmung, kein Code" "GET" "api/eltern/schueler/{kind_voll}" $null $sk "200 json:volljaehrig=true json:elternWeiterSehen=false json:darfCode=false" "stufenkoord")
  [void](Sonder "kein Code fuer ein volljaehriges Kind ohne Zustimmung -> 409" "POST" "api/eltern/schueler/{kind_voll}/code" $null $sk "409" "stufenkoord")
  [void](Sonder "sQ1 (minderjaehrig) kann nicht zustimmen -> 403 mit Hinweis" "POST" "api/eltern/ich/zustimmung" '{"an":true}' $sq "403A" "")
  [void](Sonder "sVoll stimmt zu" "POST" "api/eltern/ich/zustimmung" '{"an":true}' $sv "200" "")
  [void](Sonder "Kontenprotokoll: Zustimmung" "GET" "api/konten/protokoll" $null $admin "200 T:Zustimmung" "admin")
  $c = CodeAus (Sonder "mit Zustimmung: SK erzeugt einen Code" "POST" "api/eltern/schueler/{kind_voll}/code" $null $sk '200 T:"code":"' "stufenkoord")
  if ($c) {
    [void](Sonder "eltern verknuepft das volljaehrige Kind" "POST" "api/eltern/kinder" ('{"code":' + (J $c) + '}') $el "200" "")
    [void](Sonder "eltern sieht den Plan des volljaehrigen Kindes (Zustimmung)" "GET" "api/eltern/kind/{kind_voll}/woche?datum={heute}" $null $el "200 json:schueler.id={kind_voll}" "")
    [void](Sonder "sVoll: ein verknuepftes Elternkonto" "GET" "api/eltern/ich" $null $sv '200 anzahl:konten=1 json:elternWeiterSehen=true T:"benutzername":"eltern"' "")
    [void](Sonder "sVoll: api/auth/me meldet eltern=1" "GET" "api/auth/me" $null $sv "200 json:schueler.eltern=1" "")
    [void](Sonder "sVoll widerruft die Zustimmung" "POST" "api/eltern/ich/zustimmung" '{"an":false}' $sv "200" "")
    [void](Sonder "widerrufen: Plan des Kindes -> 404" "GET" "api/eltern/kind/{kind_voll}/woche?datum={heute}" $null $el "404" "")
    [void](Sonder "widerrufen: Kind mit ruhendem Zugang" "GET" "api/eltern/kinder" $null $el '200 T:"id":{kind_voll}, T:"zugang":"volljaehrig"' "")
    [void](Sonder "widerrufen: SK sieht den Stand" "GET" "api/eltern/schueler/{kind_voll}" $null $sk "200 json:verknuepft=1 json:elternWeiterSehen=false" "stufenkoord")
    # aufraeumen: die Verknuepfung wieder trennen (eltern hat danach wieder genau zwei Kinder)
    $doc = HoleJson ("api/eltern/schueler/" + $script:Werte["kind_voll"]) "admin"
    $v = ""
    foreach ($x in (Feld $doc "konten")) { if ([string](Feld $x "benutzername") -eq "eltern") { $v = [string](Feld $x "verknuepfungId") } }
    $script:Werte["verkn_voll"] = $v
    if ($v) { [void](Sonder "admin trennt die Verknuepfung wieder" "DELETE" "api/eltern/verknuepfung/{verkn_voll}" $null $admin "200" "admin") }
    else { Feststellen "Sonder" "Verknuepfung eltern - volljaehriges Kind gefunden" $false "siehe oben" }
  } else {
    Feststellen "Sonder" "Code fuer das volljaehrige Kind" $false "siehe oben"
  }

  # Auskunft (Art. 15): Elternkonto mit eigener Auskunft, beim Kind der Abschnitt Elternzugang
  [void](Sonder "Auskunft eines Elternkontos (PDF)" "GET" "api/auskunft/konto/{konto_eltern}" $null $admin "200 typ:application/pdf" "admin")
  [void](Sonder "Auskunft des Kindes mit Elternzugang (PDF)" "GET" "api/auskunft/schueler/{kind}" $null $admin "200 typ:application/pdf" "admin")
}

# P7b-1: Koerper fuer api/eltern/einrichten
function ElternKoerper([string]$code, [string]$name, [string]$passwort) {
  return ('{"code":' + (J $code) + ',"benutzername":' + (J $name) + ',"passwort":' + (J $passwort) + '}')
}

# P7b-1: Status und Text einer Antwort pruefen (Sonder prueft Inhalte nur bei 2xx); mit = Text muss vorkommen, ohne = darf nicht
function SonderFehler([string]$name, [string]$methode, [string]$pfad, $koerper, $kopf, [int]$status, [string]$mit, [string]$ohne) {
  $werte = WerteFuer ""
  $k = $null
  if ($null -ne $koerper) { $k = Ersetze ([string]$koerper) $werte }
  $r = Anfrage $methode (Ersetze $pfad $werte) $k $kopf
  $gut = ($r.Status -eq $status)
  $info = "Soll " + $status + ", Ist " + (IstText $r) + " - " + (Auszug $r.Text 160)
  if ($gut -and $mit -and -not $r.Text.Contains($mit)) { $gut = $false; $info = "Text '" + $mit + "' fehlt - " + (Auszug $r.Text 160) }
  if ($gut -and $ohne -and $r.Text.Contains($ohne)) { $gut = $false; $info = "Text '" + $ohne + "' kommt vor - " + (Auszug $r.Text 160) }
  Feststellen "Sonder" $name $gut $info
  return $r
}

# P7b-1: Code aus der Antwort von POST api/eltern/schueler/{id}/code (leer, wenn es keinen gibt). Der Code wird nicht ausgegeben.
function CodeAus($e) {
  if ($null -eq $e -or -not $e.Gut) { return "" }
  $o = Objekt $e.R
  if ($null -eq $o) { return "" }
  return [string]$o.code
}

function Schalten([string]$name, [string]$schluessel, [string]$wert) {
  [void](Sonder $name "PUT" "api/einstellungen" (EinstellungKoerper @(,@($schluessel, $wert))) (KopfFuer "admin") "200" "admin")
}

# P7b-1 (Entscheidungen 149-157, 346-363, 361): Code, Einrichten ohne Anmeldung, Grenze "Konten je Kind", Kind hinzufuegen,
# Passwort zuruecksetzen, Trennen, Konto loeschen, Schalter (Elternzugang, Bereich, was Schueler sehen, Codes des Sekretariats),
# Leseprotokoll; am Ende die Login-Bremse fuer Codes (Bereich elterncode - die Anmeldung mit Passwort bleibt frei).
# Fehlversuche ohne Anmeldung (je Adresse): hoechstens zwei seit dem letzten Erfolg, bis die Bremse am Ende geprueft wird.
function ElternSonderzustaende() {
  $admin = KopfFuer "admin"
  $kl = KopfFuer "klassenltg"
  $sek = KopfFuer "sekretariat"
  $el = KopfFuer "eltern"
  $ohne = @{}
  Write-Host "Elternzugang (Code, Einrichten, Verknuepfungen, Schalter - nur Wegwerf-Datenbank):"
  # s05A neu anmelden (das Token von Schritt 5 gilt seit "KL sperrt das Schuelerkonto" nicht mehr)
  $s1 = $Daten.zugaenge.schueler_si
  $r = Anmelden ([string]$s1.benutzername) ([string]$s1.passwort)
  $o = Objekt $r
  if ($r.Status -ne 200 -or $null -eq $o -or -not $o.token) { Feststellen "Sonder" "Elternzugang: Anmeldung s05A" $false ("HTTP " + $r.Status); return }
  $sch = @{ "Authorization" = ("Bearer " + [string]$o.token) }

  # Code (356): nur in der Antwort, 12 Zeichen in Vierergruppen; nicht in "Elternzugang...", nicht im Kontenprotokoll
  $c1 = CodeAus (Sonder "KL erzeugt einen Code fuer das Kind der 05A" "POST" "api/eltern/schueler/{kind}/code" $null $kl '200 json:ersetzt=false T:"code":"' "klassenltg")
  $form = '^[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}$'
  $passt = ($c1 -cmatch $form)
  Feststellen "Sonder" "Code: 12 Zeichen Crockford-Base32 in Vierergruppen" $passt ("Laenge " + $c1.Length)
  if (-not $passt) { return }
  $roh = $c1.Replace("-", "")
  [void](Sonder "Elternzugang...: offener Code vermerkt, der Code selbst nicht" "GET" "api/eltern/schueler/{kind}" $null $kl ('200 json:verknuepft=1 !T:"offenerCode":null !T:' + $c1 + ' !T:' + $roh) "klassenltg")
  [void](Sonder "Kontenprotokoll: Elterncode erzeugt - ohne den Code" "GET" "api/konten/protokoll" $null $admin ('200 T:Elterncode !T:' + $c1 + ' !T:' + $roh) "admin")

  # Einrichten ohne Anmeldung (151): Reihenfolge Schalter - Code - Grenze - Benutzername - Passwort
  $pw2 = NeuesPasswort
  [void](SonderFehler "Einrichten mit falschem Code -> 400 (Text wie bei abgelaufen)" "POST" "api/eltern/einrichten" (ElternKoerper "ZZZZ-ZZZZ-ZZZZ" "ts-eltern2" $pw2) $ohne 400 "abgelaufen" "")
  Schalten "admin: Elternkonten je Kind 1" "Eltern.KontenJeKind" "1"
  [void](SonderFehler "Grenze erreicht (1 von 1): gueltiger Code -> 409, Code bleibt gueltig" "POST" "api/eltern/einrichten" (ElternKoerper $c1 "ts-eltern2" $pw2) $ohne 409 "" "abgelaufen")
  Schalten "admin: Elternkonten je Kind wieder 2" "Eltern.KontenJeKind" "2"
  [void](SonderFehler "Benutzername vergeben -> 409, Code bleibt gueltig" "POST" "api/eltern/einrichten" (ElternKoerper $c1 "eltern" $pw2) $ohne 409 "" "abgelaufen")
  [void](SonderFehler "Passwort zu kurz -> 400, Code bleibt gueltig" "POST" "api/eltern/einrichten" (ElternKoerper $c1 "ts-eltern2" "kurz") $ohne 400 "" "abgelaufen")
  $c1n = " " + $c1.ToLowerInvariant().Replace("-", " ").Replace("0", "o").Replace("1", "l") + " "
  [void](Sonder "Einrichten: Code klein, mit Leerzeichen, o/l statt 0/1 -> Konto ts-eltern2" "POST" "api/eltern/einrichten" (ElternKoerper $c1n "ts-eltern2" $pw2) $ohne "200 json:benutzername=ts-eltern2" "")
  [void](SonderFehler "derselbe Code noch einmal -> 400 (verbraucht)" "POST" "api/eltern/einrichten" (ElternKoerper $c1 "ts-eltern3" $pw2) $ohne 400 "abgelaufen" "")
  $r = Anmelden "ts-eltern2" $pw2
  $o = Objekt $r
  $ok = ($r.Status -eq 200 -and $null -ne $o -and [string]$o.token -ne "" -and [string]$o.rolle -eq "Eltern")
  Feststellen "Sonder" "Anmeldung ts-eltern2 (Rolle Eltern, eigenes Passwort)" $ok ("HTTP " + $r.Status)
  if (-not $ok) { return }
  $e2 = @{ "Authorization" = ("Bearer " + [string]$o.token) }
  [void](Sonder "ts-eltern2 sieht genau das Kind der 05A" "GET" "api/eltern/kinder" $null $e2 '200 anzahl:kinder=1 T:"id":{kind},' "")
  [void](Sonder "ts-eltern2: Plan des Kindes" "GET" "api/eltern/kind/{kind}/woche?datum={heute}" $null $e2 "200 json:schueler.id={kind} kein-grund" "")
  [void](Sonder "ts-eltern2: Kind der Q1 nicht verknuepft -> 404" "GET" "api/eltern/kind/{kind_stufe}/woche?datum={heute}" $null $e2 "404" "")

  # Grenze (151): zwei von zwei Konten - kein neuer Code
  [void](SonderFehler "zwei von zwei Konten: kein neuer Code -> 409" "POST" "api/eltern/schueler/{kind}/code" $null $kl 409 "" "")
  $e = Sonder "Elternzugang...: zwei Konten, Code gesperrt" "GET" "api/eltern/schueler/{kind}" $null $kl '200 json:verknuepft=2 anzahl:konten=2 json:darfCode=false T:"benutzername":"ts-eltern2"' "klassenltg"
  $script:Werte["verkn2"] = ""
  $script:Werte["konto_eltern2"] = ""
  if ($e.Gut) {
    $doc = JsonLesen $e.R.Text
    foreach ($x in (Feld $doc "konten")) {
      if ([string](Feld $x "benutzername") -eq "ts-eltern2") {
        $script:Werte["verkn2"] = [string](Feld $x "verknuepfungId")
        $script:Werte["konto_eltern2"] = [string](Feld $x "kontoId")
      }
    }
  }

  # Kind hinzufuegen (151): mit Code als Elternkonto; ein Code je Kind (ein neuer ersetzt den offenen)
  $c2 = CodeAus (Sonder "admin erzeugt einen Code fuer das Kind der 07A" "POST" "api/eltern/schueler/{kind_fremd}/code" $null $admin '200 json:ersetzt=false T:"code":"' "admin")
  [void](SonderFehler "Kind hinzufuegen mit falschem Code -> 400" "POST" "api/eltern/kinder" '{"code":"ZZZZ-ZZZZ-ZZZY"}' $e2 400 "abgelaufen" "")
  [void](Sonder "ts-eltern2 verknuepft das Kind der 07A" "POST" "api/eltern/kinder" ('{"code":' + (J $c2) + '}') $e2 "200" "")
  [void](Sonder "ts-eltern2 sieht zwei Kinder" "GET" "api/eltern/kinder" $null $e2 '200 anzahl:kinder=2 T:"id":{kind_fremd},' "")
  [void](Sonder "ts-eltern2: Plan des Kindes der 07A" "GET" "api/eltern/kind/{kind_fremd}/woche?datum={heute}" $null $e2 "200 json:schueler.id={kind_fremd}" "")
  [void](SonderFehler "derselbe Code noch einmal -> 400" "POST" "api/eltern/kinder" ('{"code":' + (J $c2) + '}') $e2 400 "abgelaufen" "")
  $c3 = CodeAus (Sonder "admin erzeugt noch einen Code fuer das Kind der 07A" "POST" "api/eltern/schueler/{kind_fremd}/code" $null $admin "200 json:ersetzt=false" "admin")
  [void](SonderFehler "Kind schon verknuepft -> 409, Code bleibt gueltig" "POST" "api/eltern/kinder" ('{"code":' + (J $c3) + '}') $e2 409 "" "abgelaufen")
  $c4 = CodeAus (Sonder "neuer Code ersetzt den offenen (ein Code je Kind)" "POST" "api/eltern/schueler/{kind_fremd}/code" $null $admin "200 json:ersetzt=true" "admin")
  [void](SonderFehler "ersetzter Code gilt nicht mehr -> 400" "POST" "api/eltern/einrichten" (ElternKoerper $c3 "ts-eltern3" $pw2) $ohne 400 "abgelaufen" "")

  # Passwort zuruecksetzen, Trennen (152, 357, 358): Leitung des Kindes; das Konto bleibt
  if ($script:Werte["verkn2"]) {
    $e = Sonder "KL setzt das Passwort von ts-eltern2 zurueck (Startpasswort)" "POST" "api/eltern/verknuepfung/{verkn2}/passwort" $null $kl '200 json:benutzername=ts-eltern2 T:"passwort":"' "klassenltg"
    $start = ""
    if ($e.Gut) { $o = Objekt $e.R; if ($null -ne $o) { $start = [string]$o.passwort } }
    [void](Sonder "zurueckgesetzt: das alte Token gilt nicht mehr" "GET" "api/auth/me" $null $e2 "401" "")
    Feststellen "Sonder" "zurueckgesetzt: altes Passwort -> 401" ((Anmelden "ts-eltern2" $pw2).Status -eq 401) ""
    $r = Anmelden "ts-eltern2" $start
    $o = Objekt $r
    if ($r.Status -eq 200 -and $null -ne $o -and [string]$o.token -ne "") {
      $e2s = @{ "Authorization" = ("Bearer " + [string]$o.token) }
      [void](Sonder "Startpasswort: api/auth/me meldet mussPasswortAendern" "GET" "api/auth/me" $null $e2s "200 json:mussPasswortAendern=true" "")
      [void](Sonder "Startpasswort: Kinder gesperrt (403 mit Hinweis)" "GET" "api/eltern/kinder" $null $e2s "403A" "")
      $pw4 = NeuesPasswort
      $r = Anfrage "POST" "api/auth/passwort" ('{"altesPasswort":' + (J $start) + ',"neuesPasswort":' + (J $pw4) + '}') $e2s
      $o = Objekt $r
      $ok = ($r.Status -eq 200 -and $null -ne $o -and [string]$o.token -ne "")
      if ($ok) { $e2 = @{ "Authorization" = ("Bearer " + [string]$o.token) } }
      Feststellen "Sonder" "ts-eltern2 legt ein eigenes Passwort fest" $ok ("HTTP " + $r.Status)
    } else {
      Feststellen "Sonder" "Anmeldung ts-eltern2 mit dem Startpasswort" $false ("HTTP " + $r.Status)
    }
    [void](Sonder "KL trennt die Verknuepfung ts-eltern2 - Kind der 05A" "DELETE" "api/eltern/verknuepfung/{verkn2}" $null $kl "200" "klassenltg")
    [void](Sonder "getrennt: noch einmal -> 404" "DELETE" "api/eltern/verknuepfung/{verkn2}" $null $kl "404" "klassenltg")
    [void](Sonder "getrennt: ein Konto beim Kind, Code wieder moeglich" "GET" "api/eltern/schueler/{kind}" $null $kl "200 json:verknuepft=1 json:darfCode=true" "klassenltg")
    [void](Sonder "getrennt: ts-eltern2 sieht nur noch das Kind der 07A" "GET" "api/eltern/kinder" $null $e2 '200 anzahl:kinder=1 T:"id":{kind_fremd},' "")
    [void](Sonder "getrennt: Plan des Kindes der 05A -> 404" "GET" "api/eltern/kind/{kind}/woche?datum={heute}" $null $e2 "404" "")
    [void](Sonder "getrennt: das Elternkonto bleibt (357)" "GET" "api/konten/{konto_eltern2}" $null $admin "200 json:rolle=Eltern json:benutzername=ts-eltern2" "admin")
    [void](Sonder "KL sieht das Elternkonto nicht (nur Schuelerkonten)" "GET" "api/konten/{konto_eltern2}" $null $kl "403A" "klassenltg")
    [void](Sonder "admin loescht das Konto ts-eltern2" "DELETE" "api/konten/{konto_eltern2}" $null $admin "200" "admin")
    [void](Sonder "geloescht: keine Verknuepfung mehr beim Kind der 07A" "GET" "api/eltern/schueler/{kind_fremd}" $null $admin "200 json:verknuepft=0" "admin")
    [void](Sonder "geloescht: das Token gilt nicht mehr" "GET" "api/auth/me" $null $e2 "401" "")
  } else {
    Feststellen "Sonder" "Verknuepfung von ts-eltern2 gefunden" $false "siehe oben"
  }

  # Schalter "Elternzugang anbieten" (149, 254): aus - Eltern sehen nur den Hinweis, keine Codes, kein Einrichten
  Schalten "admin schaltet den Elternzugang aus" "Eltern.An" "false"
  [void](Sonder "aus: Kinder -> 403 mit Hinweis" "GET" "api/eltern/kinder" $null $el "403A" "")
  [void](Sonder "aus: Plan des Kindes -> 403 mit Hinweis" "GET" "api/eltern/kind/{kind}/woche?datum={heute}" $null $el "403A" "")
  [void](Sonder "aus: Anmeldung bleibt (api/auth/me)" "GET" "api/auth/me" $null $el "200 json:rolle=Eltern" "")
  [void](Sonder "aus: Anmeldeseite ohne Elternzugang" "GET" "api/auth/optionen" $null $ohne "200 json:elternZugang=false" "")
  [void](Sonder "aus: kein neuer Code" "POST" "api/eltern/schueler/{kind}/code" $null $kl "403A" "klassenltg")
  [void](SonderFehler "aus: Einrichten -> 403 (vor dem Code, kein Fehlversuch)" "POST" "api/eltern/einrichten" (ElternKoerper $c4 "ts-eltern3" $pw2) $ohne 403 "" "")
  Schalten "admin schaltet den Elternzugang wieder an" "Eltern.An" "true"
  [void](Sonder "an: Anmeldeseite mit Elternzugang" "GET" "api/auth/optionen" $null $ohne "200 json:elternZugang=true" "")

  # Bereich je Sek I/II (150)
  Schalten "admin: Plan Sek I fuer Eltern aus" "Eltern.PlanSekI" "false"
  [void](Sonder "Plan Sek I aus: Kind der 05A -> 403 mit Hinweis" "GET" "api/eltern/kind/{kind}/woche?datum={heute}" $null $el "403A" "")
  [void](Sonder "Plan Sek I aus: Kind der Q1 weiter sichtbar" "GET" "api/eltern/kind/{kind_stufe}/woche?datum={heute}" $null $el "200" "")
  Schalten "admin: Plan Sek I fuer Eltern wieder an" "Eltern.PlanSekI" "true"

  # Was Schueler sehen (361) - Eltern nie mehr als das Kind
  Schalten "admin: Hausaufgaben fuer Schueler (Sek I) aus" "Schueler.HausaufgabenSekI" "false"
  [void](Sonder "Schueler: Hausaufgaben -> 403 mit Hinweis" "GET" "api/hausaufgaben/ich" $null $sch "403A" "")
  [void](Sonder "Schueler: api/auth/me meldet Hausaufgaben aus, Themen an" "GET" "api/auth/me" $null $sch "200 json:schueler.hausaufgaben=false json:schueler.themen=true" "")
  [void](Sonder "Schueler: Plan ohne Hausaufgabe, mit Thema" "GET" "api/woche/ich?datum={heute}" $null $sch "200 !T:TS-HA-05A T:TS-Thema-05A" "")
  [void](Sonder "Eltern: Hausaufgaben des Kindes aus (Kind sieht sie nicht)" "GET" "api/eltern/kind/{kind}/hausaufgaben" $null $el "403A" "")
  [void](Sonder "Eltern: Plan des Kindes ohne Hausaufgabe" "GET" "api/eltern/kind/{kind}/woche?datum={heute}" $null $el "200 !T:TS-HA-05A T:TS-Thema-05A" "")
  [void](Sonder "Sek II unberuehrt: Hausaufgaben des Kindes der Q1" "GET" "api/eltern/kind/{kind_stufe}/hausaufgaben" $null $el "200 T:TS-HA-Q1" "")
  Schalten "admin: Hausaufgaben fuer Schueler (Sek I) wieder an" "Schueler.HausaufgabenSekI" "true"
  Schalten "admin: Themen fuer Schueler (Sek I) aus" "Schueler.ThemenSekI" "false"
  [void](Sonder "Schueler: Themen -> 403 mit Hinweis" "GET" "api/themen/ich" $null $sch "403A" "")
  [void](Sonder "Schueler: Plan mit Hausaufgabe, ohne Thema" "GET" "api/woche/ich?datum={heute}" $null $sch "200 T:TS-HA-05A !T:TS-Thema-05A" "")
  [void](Sonder "Schueler: Hausaufgaben ohne Thema" "GET" "api/hausaufgaben/ich" $null $sch "200 T:TS-HA-05A !T:TS-Thema-05A" "")
  [void](Sonder "Eltern: Themen des Kindes aus" "GET" "api/eltern/kind/{kind}/themen" $null $el "403A" "")
  [void](Sonder "Eltern: Hausaufgaben des Kindes ohne Thema" "GET" "api/eltern/kind/{kind}/hausaufgaben" $null $el "200 T:TS-HA-05A !T:TS-Thema-05A" "")
  Schalten "admin: Themen fuer Schueler (Sek I) wieder an" "Schueler.ThemenSekI" "true"

  # Codes des Sekretariats (358): nur mit Schalter; das Sekretariat sieht nur die Zahl der Konten und trennt nicht
  Schalten "admin: Sekretariat gibt Codes aus - an" "Eltern.CodesSekretariat" "true"
  [void](Sonder "Sekretariat: Rechte melden elternCodes" "GET" "api/meldungen/rechte" $null $sek "200 json:elternCodes=true" "")
  [void](Sonder "Sekretariat: Elternzugang... nur die Zahl, keine Konten" "GET" "api/eltern/schueler/{kind}" $null $sek '200 json:verknuepft=1 anzahl:konten=0 json:darfVerwalten=false !T:"benutzername":"eltern"' "")
  $c5 = CodeAus (Sonder "Sekretariat erzeugt einen Code (ersetzt den offenen)" "POST" "api/eltern/schueler/{kind_fremd}/code" $null $sek '200 json:ersetzt=true T:"code":"' "")
  [void](Sonder "Sekretariat trennt nicht (Mittelschicht)" "DELETE" "api/eltern/verknuepfung/{verkn}" $null $sek "403" "")
  Schalten "admin: Sekretariat gibt Codes aus - wieder aus" "Eltern.CodesSekretariat" "false"
  [void](Sonder "Sekretariat: Rechte ohne elternCodes" "GET" "api/meldungen/rechte" $null $sek "200 json:elternCodes=false" "")
  [void](Sonder "Sekretariat: Code ohne Schalter -> 403 mit Hinweis" "POST" "api/eltern/schueler/{kind_fremd}/code" $null $sek "403A" "")

  # Leseprotokoll (P6b): Ansichten der Eltern und "Elternzugang..." stehen darin
  Schalten "admin: Leseprotokoll an" "Datenschutz.Leseprotokoll" "true"
  [void](Sonder "Eltern sehen den Plan des Kindes" "GET" "api/eltern/kind/{kind}/woche?datum={heute}" $null $el "200" "")
  [void](Sonder "Eltern sehen die Fehlzeiten des Kindes" "GET" "api/eltern/kind/{kind}/fehlzeiten" $null $el "200" "")
  [void](Sonder "KL oeffnet Elternzugang... beim Kind" "GET" "api/eltern/schueler/{kind}" $null $kl "200" "klassenltg")
  [void](Sonder "Leseprotokoll: Plan des Kindes, Rolle Eltern" "GET" "api/zugriffe/ansichten?ansicht=PlanSchueler&konto=eltern" $null $admin '200 T:"rolle":"Eltern" T:"schuelerId":{kind},' "admin")
  [void](Sonder "Leseprotokoll: Fehlzeiten des Kindes, Rolle Eltern" "GET" "api/zugriffe/ansichten?ansicht=FehlzeitenSchueler&konto=eltern" $null $admin '200 T:"rolle":"Eltern" T:"schuelerId":{kind},' "admin")
  [void](Sonder "Leseprotokoll: Elternzugang... der KL" "GET" "api/zugriffe/ansichten?ansicht=Elternzugang" $null $admin '200 T:"akteur":"kl05A" T:"schuelerId":{kind},' "admin")
  Schalten "admin: Leseprotokoll wieder aus" "Datenschutz.Leseprotokoll" "false"

  # Login-Bremse fuer Codes (230; Bereich elterncode, ohne Anmeldung je Adresse): 5 Fehlversuche, dann 30 s (verdoppelt)
  $gebremst = 0
  $letzter = 0
  for ($i = 1; $i -le 6; $i++) {
    $r = Anfrage "POST" "api/eltern/einrichten" (ElternKoerper ("ZZZZ-ZZZZ-ZZ" + $i + "Z") "ts-eltern3" $pw2) $ohne
    $letzter = $r.Status
    if ($r.Status -eq 429) { $gebremst = $i; break }
    if ($r.Status -ne 400) { break }
  }
  Feststellen "Sonder" "Login-Bremse: falsche Codes ohne Anmeldung -> 429 nach hoechstens 5 Fehlversuchen" ($gebremst -gt 0) ("kein 429 (zuletzt HTTP " + $letzter + ")")
  if ($gebremst -gt 0) {
    [void](SonderFehler "gebremst: auch ein gueltiger Code wartet (429)" "POST" "api/eltern/einrichten" (ElternKoerper $c5 "ts-eltern3" $pw2) $ohne 429 "Sekunden" "")
    $el0 = $Daten.zugaenge.eltern
    Feststellen "Sonder" "gebremst: die Anmeldung mit Passwort bleibt frei" ((Anmelden ([string]$el0.benutzername) ([string]$el0.passwort)).Status -eq 200) ""
  }
}

# ---------------------------------------------------------------------
#  LT (437, 439-441): Testkonten und lokaler Testserver
# ---------------------------------------------------------------------

# Startpasswort aus einer Antwort von api/konten/testkonten (leer, wenn keins). Wird nicht ausgegeben.
function TestkontenPasswort($e) {
  if ($null -eq $e -or -not $e.Gut) { return "" }
  $doc = JsonLesen $e.R.Text
  foreach ($z in (Feld $doc "zeilen")) {
    $p = [string](Feld $z "startPasswort")
    if ($p) { return $p }
  }
  return ""
}

# LT (437, F3): Knopf "Testkonten anlegen" in der Entwicklung (Grundplan TS-Plan, Pseudodaten): Vorschau, Anlegen, zweiter Aufruf,
# Zuordnung (Klassenleitung 05A mit L1, Schueler der 05A, Eltern mit Kind), Anmeldung mit dem gemeinsamen Startpasswort.
# Laeuft als letzter Sonderzustand - die vier neuen Konten stoeren so keine andere Pruefung.
function TestkontenSonder() {
  $admin = KopfFuer "admin"
  Write-Host "Testkonten (LT, Entwicklung):"
  [void](Sonder "Testkonten: Knopf in der Sammelanlage angeboten" "GET" "api/konten/sammel/uebersicht" $null $admin "200 json:testkonten=true" "admin")
  [void](Sonder "Testkonten: Vorschau - vier neu, nichts angelegt" "POST" "api/konten/testkonten" '{"anlegen":false}' $admin "200 json:art=Test json:neu=4 json:angelegt=0 anzahl:zeilen=4 alle:zeilen.status=neu" "admin")
  $e = Sonder "Testkonten anlegen - vier Konten mit einem Startpasswort" "POST" "api/konten/testkonten" '{"anlegen":true}' $admin "200 json:angelegt=4 json:neu=0 alle:zeilen.status=angelegt" "admin"
  $pw = TestkontenPasswort $e
  [void](Sonder "Testkonten: zweiter Aufruf legt nichts an (alle vorhanden)" "POST" "api/konten/testkonten" '{"anlegen":true}' $admin "200 json:angelegt=0 json:vorhanden=4" "admin")
  [void](Sonder "Testkonten: Lehrkraft mit Kuerzel L1" "GET" "api/konten?q=test-lehrkraft" $null $admin "200 anzahl:konten=1 alle:konten.rolle=Lehrer alle:konten.lehrerKuerzel=L1 alle:konten.mussPasswortAendern=true" "admin")
  [void](Sonder "Testkonten: Klassenleitung 05A mit Kuerzel L1" "GET" "api/konten?q=test-klassenleitung" $null $admin "200 anzahl:konten=1 alle:konten.rolle=Klassenlehrer alle:konten.zustaendig=05A alle:konten.lehrerKuerzel=L1" "admin")
  [void](Sonder "Testkonten: Schueler der 05A" "GET" "api/konten?q=test-schueler" $null $admin "200 anzahl:konten=1 alle:konten.rolle=Schueler alle:konten.klasse=05A" "admin")
  [void](Sonder "Testkonten: Elternkonto mit Kind" "GET" "api/konten?q=test-eltern" $null $admin '200 anzahl:konten=1 alle:konten.rolle=Eltern T:"kinder":" !T:"kinder":""' "admin")
  [void](Sonder "Testkonten: Lehrkraft darf den Knopf nicht" "POST" "api/konten/testkonten" '{"anlegen":true}' (KopfFuer "lehrer") "403" "lehrer")
  if ($pw) {
    [void](Sonder "Testkonten: Anmeldung mit dem Startpasswort -> eigenes Passwort festlegen" "POST" "api/auth/login" ('{"benutzername":"test-klassenleitung","passwort":' + (J $pw) + '}') @{} "200 json:mussPasswortAendern=true json:rolle=Klassenlehrer" "")
    [void](Sonder "Testkonten: Elternkonto mit demselben Startpasswort" "POST" "api/auth/login" ('{"benutzername":"test-eltern","passwort":' + (J $pw) + '}') @{} "200 json:mussPasswortAendern=true json:rolle=Eltern" "")
  } else {
    Feststellen "Sonder" "Testkonten: Startpasswort in der Antwort" $false "kein Startpasswort - siehe oben"
  }
}

# Wie Sonder, aber im Teil "LT" gezaehlt
function LtSonder([string]$name, [string]$methode, [string]$pfad, $koerper, $kopf, [string]$feld, [string]$zugang) {
  $e = Zelle "LT" "-" $methode $pfad ([string]$koerper) $zugang $feld @() $kopf
  if ($e.Gut) { Write-Host ("OK    " + $name) -ForegroundColor Green }
  else { Write-Host ("FEHL  " + $name + " - " + $e.Text) -ForegroundColor Red }
  return $e
}

function LtBeenden() {
  if ($null -ne $script:ltProc -and -not $script:ltProc.HasExited) {
    Stop-Process -Id $script:ltProc.Id -Force -ErrorAction SilentlyContinue
    [void]$script:ltProc.WaitForExit(15000)
  }
  $script:ltProc = $null
}

# Einstellungsdatei des lokalen Testservers (wie Server\starten.ps1; Provider und Probebetrieb fuer die Faelle der Startpruefung)
function LtEinstellungen([string]$provider, [string]$probe) {
  $json = '{"Betrieb":{"LokalerTest":true,"Probebetrieb":' + $probe + ',"HttpsErzwingen":false,"Zeitzone":"Europe/Berlin"},' +
    '"Database":{"Provider":' + (J $provider) + ',"SchemaNachruesten":true},' +
    '"ConnectionStrings":{"Sqlite":' + (J ("Data Source=" + $LtDb)) + '},' +
    '"Jwt":{"Key":' + (J $script:LtJwt) + '},"Api":{"PushKey":' + (J $script:LtSchluessel) + '},' +
    '"AllowedHosts":"localhost;127.0.0.1;[::1]","DefaultSchuljahr":"","Klassenbuch":{"ErfassungAb":"","ThemaAb":"","HalbjahrAb":""}}'
  [IO.File]::WriteAllText($LtDatei, $json, (New-Object System.Text.UTF8Encoding($false)))
}

# Umgebung fuer die LT-API: alles aus diesem Lauf (Entwicklung) weg, dann Umgebung und Einstellungsdatei; $extra = weitere Variablen
function LtUmgebung([string]$umgebung, [hashtable]$extra) {
  foreach ($e in @(Get-ChildItem Env:)) {
    $n = [string]$e.Name
    if ($n -match '^[A-Za-z][A-Za-z0-9]*__' -or $n -like "ASPNETCORE_*" -or $n -eq "DOTNET_ENVIRONMENT" -or $n -eq "VERTRETUNG_EINSTELLUNGEN" -or $n -eq "DefaultSchuljahr") {
      [Environment]::SetEnvironmentVariable($n, $null, "Process")
    }
  }
  $env:ASPNETCORE_ENVIRONMENT = $umgebung
  $env:VERTRETUNG_EINSTELLUNGEN = $LtDatei
  if ($null -ne $extra) { foreach ($k in $extra.Keys) { [Environment]::SetEnvironmentVariable($k, [string]$extra[$k], "Process") } }
}

# LT-API mit Argumenten starten; mit $warten: bis zum Ende (hoechstens 90 s) und Rueckgabe/Ausgabe liefern
function LtProzess([string[]]$argumente, [bool]$warten) {
  foreach ($d in @($LtLog, $LtLogFehler)) { if (Test-Path $d) { Remove-Item -Path $d -Force } }
  $liste = @(('"' + $dll + '"')) + $argumente
  $p = Start-Process -FilePath "dotnet" -ArgumentList $liste -WorkingDirectory $AppOrdner `
    -RedirectStandardOutput $LtLog -RedirectStandardError $LtLogFehler -NoNewWindow -PassThru
  $null = $p.Handle   # sonst fehlt ExitCode (Windows PowerShell 5.1)
  if (-not $warten) { return $p }
  $fertig = $p.WaitForExit(90000)
  if (-not $fertig) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
  $text = ""
  foreach ($d in @($LtLog, $LtLogFehler)) { if (Test-Path $d) { $text += [IO.File]::ReadAllText($d) + "`n" } }
  $code = -1
  if ($fertig) { $code = [int]$p.ExitCode }
  return [pscustomobject]@{ Fertig = $fertig; Code = $code; Text = $text }
}

# Startpruefung: die API startet nicht (Rueckgabe 78) und nennt den Grund
function LtStartAbgelehnt([string]$name, [string]$umgebung, [string]$provider, [string]$probe, [string]$urls, [hashtable]$extra, [string]$erwartet) {
  LtEinstellungen $provider $probe
  LtUmgebung $umgebung $extra
  $e = LtProzess @("--urls", $urls) $true
  $gut = ($e.Fertig -and $e.Code -eq 78 -and $e.Text.Contains($erwartet))
  $info = "Rueckgabe " + $e.Code + ", Text '" + $erwartet + "' "
  if ($e.Text.Contains($erwartet)) { $info += "da" } else { $info += "fehlt - " + (Kuerzen $e.Text 300) }
  Feststellen "LT" ("Startpruefung: " + $name) $gut $info
}

# LT (437, 439-441): zweite Wegwerf-API als lokaler Testserver - wie Server\starten.ps1 (Production, Probebetrieb, Kennzeichen,
# SQLite, nur localhost), mit dem Release-Build aus Schritt 2 (framework-abhaengig; das Paket ist self-contained, sonst gleich).
function LokalerTestTeil() {
  $sicher = $script:Adresse
  $script:Adresse = "http://localhost:" + $LtPort
  try {
    if (Test-Path $LtOrdner) { Remove-Item -Path $LtOrdner -Recurse -Force }
    [void](New-Item -ItemType Directory -Path $LtOrdner)
    $script:LtJwt = -join ((1..64) | ForEach-Object { [char](Get-Random -Minimum 97 -Maximum 123) })
    $script:LtSchluessel = -join ((1..40) | ForEach-Object { [char](Get-Random -Minimum 97 -Maximum 123) })
    $belegt = $null
    try { $belegt = @(Get-NetTCPConnection -LocalPort $LtPort -State Listen -ErrorAction SilentlyContinue) } catch { $belegt = $null }
    if ($null -ne $belegt -and $belegt.Count -gt 0) { throw ("Port " + $LtPort + " ist belegt - fuer den lokalen Test (LT) bitte freigeben.") }
    $url = $script:Adresse

    Write-Host "Startpruefung (die API startet nicht, Rueckgabe 78):"
    LtStartAbgelehnt "in der Entwicklung" "Development" "Sqlite" "true" $url $null "nur im Modus Production"
    LtStartAbgelehnt "ohne Probebetrieb (keine Umstellung auf den Echtbetrieb)" "Production" "Sqlite" "false" $url $null "Betrieb:Probebetrieb muss true"
    LtStartAbgelehnt "mit PostgreSQL" "Production" "Postgres" "true" $url $null "nur mit SQLite"
    LtStartAbgelehnt "Adresse 0.0.0.0 (alle Netzwerkkarten)" "Production" "Sqlite" "true" ("http://0.0.0.0:" + $LtPort) $null ("http://0.0.0.0:" + $LtPort)
    LtStartAbgelehnt "Rechnername statt localhost" "Production" "Sqlite" "true" ("http://ts-rechner:" + $LtPort) $null ("http://ts-rechner:" + $LtPort)
    LtStartAbgelehnt "ASPNETCORE_HTTP_PORTS" "Production" "Sqlite" "true" $url @{ "ASPNETCORE_HTTP_PORTS" = "5083" } "HTTP_PORTS"
    LtStartAbgelehnt "Kestrel-Endpunkt im Netz" "Production" "Sqlite" "true" $url @{ "Kestrel__Endpoints__Netz__Url" = "http://0.0.0.0:5084" } "Kestrel:Endpoints:Netz"

    Write-Host "Lokaler Testserver (Production, Probebetrieb, lokaler Test, SQLite, nur localhost):"
    LtEinstellungen "Sqlite" "true"
    LtUmgebung "Production" $null
    $a = LtProzess @("admin-anlegen", "admin") $true
    $m = [regex]::Match($a.Text, 'Startpasswort \(wird nur jetzt angezeigt\):\s*(\S+)')
    Feststellen "LT" "admin-anlegen: Startpasswort und Hinweis 'zweiter Faktor freiwillig'" ($a.Code -eq 0 -and $m.Success -and $a.Text.Contains("lokalen Test freiwillig")) ("Rueckgabe " + $a.Code)
    if (-not $m.Success) { throw "admin-anlegen ohne Startpasswort - LT abgebrochen." }
    $start = $m.Groups[1].Value

    $script:ltProc = LtProzess @("--urls", $url) $false
    $bereit = $false
    for ($i = 0; $i -lt 180; $i++) {
      if ($script:ltProc.HasExited) { break }
      $r = Anfrage "GET" "api/gesundheit" $null @{}
      if ($r.Status -eq 200) { $bereit = $true; break }
      Start-Sleep -Milliseconds 500
    }
    if (-not $bereit) {
      foreach ($d in @($LtLog, $LtLogFehler)) { if (Test-Path $d) { Get-Content -Path $d -Tail 25 | ForEach-Object { Write-Host ("  " + $_) } } }
      throw "Der lokale Testserver (LT) ist nicht bereit geworden (Log oben)."
    }
    $o = Objekt (Anfrage "GET" "api/auth/optionen" $null @{})
    Feststellen "LT" "optionen: probebetrieb = true, lokalerTest = true (Band 'Lokaler Test')" ($null -ne $o -and $o.probebetrieb -eq $true -and $o.lokalerTest -eq $true) ("probebetrieb " + $o.probebetrieb + ", lokalerTest " + $o.lokalerTest)
    Feststellen "LT" "kein Testdatum, OpenAPI 404 (kein Entwicklungsserver)" ($null -eq $o.testdatum -and (Anfrage "GET" "openapi/v1.json" $null @{}).Status -eq 404) ""

    # Anmeldung mit dem Startpasswort -> eigenes Passwort -> kein zweiter Faktor noetig (Schalter Standard aus, 439)
    $r = Anfrage "POST" "api/auth/login" ('{"benutzername":"admin","passwort":' + (J $start) + '}') @{}
    $o = Objekt $r
    Feststellen "LT" "Anmeldung admin mit dem Startpasswort (ohne Code)" ($r.Status -eq 200 -and $null -ne $o -and $o.token -and $o.mussPasswortAendern -eq $true -and -not $o.codeNoetig) ("HTTP " + $r.Status)
    if ($r.Status -ne 200 -or $null -eq $o -or -not $o.token) { throw "Anmeldung admin (LT) gescheitert - LT abgebrochen." }
    $neu = NeuesPasswort
    $r = Anfrage "POST" "api/auth/passwort" ('{"altesPasswort":' + (J $start) + ',"neuesPasswort":' + (J $neu) + '}') @{ "Authorization" = ("Bearer " + [string]$o.token) }
    $o = Objekt $r
    if ($r.Status -ne 200 -or $null -eq $o -or -not $o.token) { throw ("Passwort admin (LT): HTTP " + $r.Status + " " + (Kuerzen $r.Text 200)) }
    $admin = @{ "Authorization" = ("Bearer " + [string]$o.token) }
    $desktop = @{ "X-Api-Key" = $script:LtSchluessel }
    [void](LtSonder "LT: ohne zweiten Faktor angemeldet, Band nennt den lokalen Test" "GET" "api/auth/me" $null $admin "200 json:faktorEinrichten=null json:betrieb.art=Probebetrieb json:betrieb.lokalerTest=true json:betrieb.umstellungOffen=false" "")
    [void](LtSonder "LT: Seite Betrieb - Probebetrieb, lokaler Test, keine Freigabe" "GET" "api/betrieb/status" $null $admin "200 json:status.betrieb=Probebetrieb json:umstellung.freigabe.moeglich=false T:Lokaler T:lokalen" "")
    $r = Anfrage "POST" "api/betrieb/umstellung/freigeben" '{"passwort":"ts-falsch","verantwortung":true}' $admin
    Feststellen "LT" "LT: echte Daten freigeben -> 409 (kein Echtbetrieb im lokalen Test)" ($r.Status -eq 409 -and $r.Text.Contains("lokalen")) ("HTTP " + $r.Status + " " + (Kuerzen $r.Text 160))
    [void](LtSonder "LT: Probedaten entfernen nicht moeglich" "POST" "api/betrieb/probedaten/zaehlen" $null $admin "200 json:moeglich=false T:lokalen" "")
    [void](LtSonder "LT: Testkonten angeboten" "GET" "api/konten/sammel/uebersicht" $null $admin "200 json:testkonten=true" "")
    [void](LtSonder "LT: Testkonten ohne Grundplan und Schueler - nichts moeglich" "POST" "api/konten/testkonten" '{"anlegen":true}' $admin "200 json:angelegt=0 json:konflikte=4" "")

    # Grundplan wie vom Desktop (aus Schritt 4) und Pseudo-SchILD-Import von zwei Schuelern der 05A (wie EB-1.ps1 -Teil probe)
    $r = Anfrage "POST" "api/grundplan/push" $grundplan $desktop
    Feststellen "LT" "Grundplan vom Desktop angenommen" ($r.Status -eq 200) ("HTTP " + $r.Status + " " + (Kuerzen $r.Text 200))
    $heuteEcht = (Get-Date).ToString("yyyy-MM-dd", [Globalization.CultureInfo]::InvariantCulture)
    $zeilen = '{"extId":"TSLTPseudoSchueler01","nachname":"LT-Probe","vorname":"Lea","stufe":"05","klasse":"05A","status":2,"kurse":[]},' +
      '{"extId":"TSLTPseudoSchueler02","nachname":"LT-Probe","vorname":"Leo","stufe":"05","klasse":"05A","status":2,"kurse":[]}'
    $kopf = '"akteur":"TS.ps1","schuljahr":' + (J $Schuljahr) + ',"abschnitt":1,"giltAb":' + (J $heuteEcht) +
      ',"pseudo":true,"plan":"TS-Plan","kennung":"7E57-0001","planSchluessel":["05A","07A","DL1_Q1_L2"],"schueler":[' + $zeilen + ']}'
    $r = Anfrage "POST" "api/schild/import" ('{"probelauf":true,' + $kopf) $desktop
    $o = Objekt $r
    $vorschau = ""
    if ($r.Status -eq 200 -and $null -ne $o) { $vorschau = [string]$o.vorschau }
    Feststellen "LT" "Pseudo-SchILD-Vorschau ohne Sperre" ($vorschau -ne "") ("HTTP " + $r.Status + " " + (Kuerzen $r.Text 200))
    if ($vorschau) {
      $r = Anfrage "POST" "api/schild/import" ('{"probelauf":false,"vorschau":' + (J $vorschau) + ',"abgaenge":[],' + $kopf) $desktop
      $o = Objekt $r
      Feststellen "LT" "Pseudo-SchILD-Import (zwei Schueler der 05A)" ($r.Status -eq 200 -and $null -ne $o -and $o.importiert -eq $true) ("HTTP " + $r.Status + " " + (Kuerzen $r.Text 200))
    }
    [void](LtSonder "LT: Testkonten anlegen - jetzt alle vier" "POST" "api/konten/testkonten" '{"anlegen":true}' $admin "200 json:angelegt=4 json:konflikte=0" "")
    [void](LtSonder "LT: Klassenleitung 05A mit Kuerzel L1" "GET" "api/konten?q=test-klassenleitung" $null $admin "200 alle:konten.zustaendig=05A alle:konten.lehrerKuerzel=L1" "")

    # PB-1a gegen den lokalen Testserver (Betriebsart Probebetrieb, Seeds 404, Desktop-Schnittstelle)
    $ok = $false
    try {
      $global:LASTEXITCODE = 0
      & $Pb1aDatei -Erwartet Probebetrieb -Adresse $url -PushKey $script:LtSchluessel
      $ok = ($LASTEXITCODE -eq 0)
    } catch {
      Write-Host ("PB-1a (LT) abgebrochen: " + (Innerste $_.Exception)) -ForegroundColor Red
    }
    Feststellen "LT" "PB-1a gegen den lokalen Testserver (Probebetrieb)" $ok ""

    # Zuletzt: Schalter "Zweiter Faktor fuer Admins Pflicht" an -> auch das eigene Konto muss ihn einrichten (439)
    [void](LtSonder "LT: Faktor-Pflicht fuer Admins einschalten" "PUT" "api/einstellungen" (EinstellungKoerper @(,@("Anmeldung.FaktorPflichtAdmin", "true"))) $admin "200" "")
    [void](LtSonder "LT: Faktor-Pflicht wirkt (api/auth/me meldet einrichten)" "GET" "api/auth/me" $null $admin "200 json:faktorEinrichten=einrichten" "")
    [void](LtSonder "LT: Faktor-Pflicht - Seite Betrieb gesperrt bis zur Einrichtung" "GET" "api/betrieb/status" $null $admin "403A T:faktorEinrichten" "")
  } finally {
    LtBeenden
    $script:Adresse = $sicher
  }
}

# ---------------------------------------------------------------------
#  Lesender Lauf gegen den Testserver: Anmeldung und Objekte
# ---------------------------------------------------------------------

function TsAnmelden([string]$zugang, [string]$name, [string]$rolle) {
  $sec = Read-Host -AsSecureString ("Passwort von " + $name)
  $body = '{"benutzername":' + (J $name) + ',"passwort":' + (J ([Net.NetworkCredential]::new("", $sec).Password)) + '}'
  $sec = $null
  $r = Anfrage "POST" "api/auth/login" $body @{}
  $body = $null
  $o = Objekt $r
  if ($r.Status -eq 401) { throw ("Anmeldung " + $name + ": Benutzername oder Passwort falsch. Abbruch (kein zweiter Versuch wegen der Login-Bremse).") }
  if ($r.Status -ne 200 -or $null -eq $o) { throw ("Anmeldung " + $name + ": HTTP " + $r.Status + " " + (Auszug $r.Text 200)) }
  if ($o.codeNoetig) {
    # P7a: Das Sekretariat hat meist die Faktor-Pflicht - Code aus der Authenticator-App (gilt nur einmal, nicht gespeichert)
    $secCode = Read-Host -AsSecureString ("Code des zweiten Faktors von " + $name + " (6 Ziffern, verdeckt)")
    $code = ([Net.NetworkCredential]::new("", $secCode).Password).Trim()
    $secCode = $null
    $r = Anfrage "POST" "api/auth/login/code" ('{"vorgang":' + (J ([string]$o.vorgang)) + ',"code":' + (J $code) + '}') @{}
    $code = $null
    $o = Objekt $r
    if ($r.Status -ne 200 -or $null -eq $o) { throw ("Anmeldung " + $name + " mit Code: HTTP " + $r.Status + " " + (Auszug $r.Text 200) + ". Abbruch (kein zweiter Versuch).") }
  }
  if (-not $o.token) { throw ("Anmeldung " + $name + ": kein Token") }
  if ([string]$o.rolle -ne $rolle) { throw ("Konto " + $name + " hat die Rolle " + $o.rolle + " statt " + $rolle) }
  $script:Tokens[$zugang] = [string]$o.token
}

function TsObjekte() {
  $K = [string]$script:ZWerte["lehrer"]["ich"]
  if (-not $K) { throw ($PruefLehrer + " hat kein Kuerzel.") }
  if ([string]$script:ZWerte["klassenltg"]["ich"] -ine $K) { throw ($PruefKlassenleitung + " braucht dasselbe Kuerzel wie " + $PruefLehrer + " (" + $K + ").") }
  $C = [string]$script:ZWerte["klassenltg"]["zust"]
  if (-not $C) { throw ($PruefKlassenleitung + " hat keine Zustaendigkeit.") }
  $C2 = $FremdeKlasse.Trim().ToUpperInvariant()
  if ($C2 -ieq $C) { throw "Die fremde Klasse ist die Klasse der Klassenleitung - anderen Wert fuer -FremdeKlasse waehlen." }
  foreach ($z in $TsZugaenge) {
    if ($script:ZWerte[$z]["passwortpflicht"] -ne "False") { throw ("Konto von " + $z + " hat noch das Startpasswort - bitte zuerst im Browser ein eigenes Passwort festlegen.") }
    if ($script:ZWerte[$z]["faktor"]) { throw ("Konto von " + $z + " muss einen zweiten Faktor einrichten (Faktor-Pflicht) - bitte zuerst im Browser einrichten.") }
  }
  $zr = HoleJson "api/fehlzeiten/zeitraeume" "lehrer"
  $heute = Tag (Feld $zr "heute")
  if (-not $heute) { $heute = (Get-Date).ToString("yyyy-MM-dd") }
  $sj = [string](Feld $zr "schuljahr")
  $script:Werte["heute"] = $heute
  $script:Werte["schuljahr"] = [Uri]::EscapeDataString($sj)
  $ab = ([datetime]::ParseExact($heute, "yyyy-MM-dd", [Globalization.CultureInfo]::InvariantCulture)).AddDays(-14).ToString("yyyy-MM-dd")
  $script:Werte["klasse"] = $C
  $script:Werte["klasse_fremd"] = $C2

  $wl = HoleJson ("api/woche/lehrer/" + [Uri]::EscapeDataString($K) + "?datum=" + $ab + "&wochen=3") "lehrer"
  $eigen = StundeWaehlen $wl $heute $K "" $C ""
  if ($null -eq $eigen) { throw ("Keine zurueckliegende Stunde von " + $K + " in " + $C + " mit Klassenbuch (letzte 14 Tage).") }
  UnterrichtSetzen "" $eigen
  $wk = HoleJson ("api/woche/klasse/" + [Uri]::EscapeDataString($C) + "?datum=" + $ab + "&wochen=3") "lehrer"
  $andere = StundeWaehlen $wk $heute "" $K $C ""
  if ($null -eq $andere) { throw ("Keine zurueckliegende Stunde einer anderen Lehrkraft in " + $C + ".") }
  UnterrichtSetzen "_kl" $andere
  $wf = HoleJson ("api/woche/klasse/" + [Uri]::EscapeDataString($C2) + "?datum=" + $ab + "&wochen=3") "lehrer"
  foreach ($tg in (Feld $wf "tage")) {
    foreach ($st in (Feld $tg "stunden")) {
      if ([string](Feld $st "grundLehrer") -ieq $K -or [string](Feld $st "lehrer") -ieq $K) { throw ($K + " unterrichtet auch in " + $C2 + " - andere fremde Klasse mit -FremdeKlasse waehlen.") }
    }
  }
  $fremd = StundeWaehlen $wf $heute "" $K "" $C
  if ($null -eq $fremd) { throw ("Keine zurueckliegende Stunde in " + $C2 + " (ohne " + $C + ").") }
  UnterrichtSetzen "_fremd" $fremd

  $aus = HoleJson ("api/woche/auswahl?datum=" + $heute) "lehrer"
  $kurs = ""
  foreach ($g in (Feld $aus "kurse")) { if (-not $kurs) { $kurs = [string](Feld $g "schluessel") } }
  if (-not $kurs) { foreach ($g in (Feld $aus "gruppen")) { if (-not $kurs) { $kurs = [string](Feld $g "schluessel") } } }
  if (-not $kurs) { throw "Kein Kurs bzw. keine Gruppe im Grundplan des Servers." }
  $script:Werte["kurs"] = $kurs

  $lgs = HoleJson "api/lerngruppen?typ=Klasse" "lehrer"
  $lgId = ""
  foreach ($g in $lgs) { if ([string](Feld $g "bezeichnung") -ieq $C2) { $lgId = [string](Feld $g "id") } }
  if (-not $lgId) { throw ("Klasse " + $C2 + " nicht gefunden.") }
  $tn = HoleJson ("api/lerngruppen/" + $lgId + "/schueler") "lehrer"
  $sf = ""
  foreach ($s in (Feld $tn "schueler")) { if (-not $sf) { $sf = [string](Feld $s "id") } }
  if (-not $sf) { throw ("Klasse " + $C2 + " ohne Schueler.") }
  $script:Werte["schueler_fremd"] = $sf
  $script:Werte["schueler"] = $script:ZWerte["schueler_si"]["ich_schueler"]
  # P7b-1: {kind} = erstes Kind von ts-eltern, {kind_fremd} = der fremde Schueler (darf nicht verknuepft sein)
  $script:Werte["kind_fremd"] = $sf
  if ($TsZugaenge -contains "eltern") {
    $kinder = @(([string]$script:ZWerte["eltern"]["kinder"]).Split(","))
    if ($kinder -contains $sf) { throw ("Der fremde Schueler (Id " + $sf + ", " + $C2 + ") ist mit " + $PruefEltern + " verknuepft - andere fremde Klasse mit -FremdeKlasse waehlen.") }
    $script:Werte["kind"] = $kinder[0]
  }

  $kn = HoleJson "api/konten?rolle=Schueler" "klassenltg"
  $kid = ""
  foreach ($x in (Feld $kn "konten")) { if ([string](Feld $x "benutzername") -ieq $PruefSchueler) { $kid = [string](Feld $x "id") } }
  if (-not $kid) { throw ($PruefKlassenleitung + " sieht das Konto " + $PruefSchueler + " nicht - gehoert der Schueler zur " + $C + "?") }
  $script:Werte["konto"] = $kid

  Write-Host "Objekte auf dem Testserver:"
  Write-Host ("  Pruefkonten: " + $PruefLehrer + " = Lehrkraft " + $K + " | " + $PruefKlassenleitung + " = Klassenleitung " + $C + " (Kuerzel " + $K + ") | " +
    $PruefSchueler + " = Schueler-Id " + $script:Werte["schueler"] + " (" + $script:ZWerte["schueler_si"]["gruppen"] + ")")
  Write-Host ("  heute " + $heute + ", Schuljahr " + $sj)
  Write-Host ("  eigener Unterricht:      " + (UnterrichtText $eigen))
  Write-Host ("  andere Lehrkraft in " + $C + ": " + (UnterrichtText $andere))
  Write-Host ("  fremde Klasse " + $C2 + ":      " + (UnterrichtText $fremd))
  Write-Host ("  Kurs " + $kurs + ", fremder Schueler Id " + $sf + " (" + $C2 + "), Konto " + $PruefSchueler + " Id " + $kid)
  if ($TsZugaenge -contains "sekretariat") { Write-Host ("  Sekretariat: " + $PruefSekretariat + " (nur api/meldungen)") }
  else { Write-Host "  Sekretariat: ohne (-OhneSekretariat)" -ForegroundColor Yellow }
  if ($TsZugaenge -contains "eltern") {
    Write-Host ("  Eltern: " + $PruefEltern + " mit Schueler-Id " + $script:ZWerte["eltern"]["kinder"] + " (geprueft wird Id " + $script:Werte["kind"] +
      "; fremdes Kind Id " + $sf + ")")
  } else { Write-Host "  Eltern: ohne (-OhneEltern)" -ForegroundColor Yellow }
  $gruppenText = "," + $script:ZWerte["schueler_si"]["gruppen"] + ","
  if ($gruppenText.ToUpperInvariant().IndexOf("," + $C.ToUpperInvariant() + ",") -lt 0) {
    Write-Host ("  Hinweis: " + $PruefSchueler + " gehoert nicht zur " + $C + ".") -ForegroundColor Yellow
  }
}

# ---------------------------------------------------------------------
#  Lauf
# ---------------------------------------------------------------------

try {
  if (-not (Test-Path $Basis)) { [void](New-Item -ItemType Directory -Path $Basis) }
  foreach ($datei in @($CsvDatei, $ObjDatei, $DatenDatei)) {
    if (-not (Test-Path $datei)) { throw ("Datei fehlt: " + $datei) }
  }
  $Daten = Get-Content -Path $DatenDatei -Raw -Encoding UTF8 | ConvertFrom-Json

  if ($TsModus) {
    # =================== lesender Lauf gegen den Testserver ===================
    $h = $Testserver.Trim().TrimEnd("/")
    # LT: der lokale Testserver dieses Rechners laeuft ohne https (http://localhost:5080) - sonst nur https
    $lokalerTs = ($h -match '^(http://)?(localhost|127\.0\.0\.1)(:[0-9]{1,5})?$')
    if ($lokalerTs) {
      if ($Echtbetrieb) { throw "-Echtbetrieb nicht gegen localhost - der lokale Testserver laeuft immer im Probebetrieb." }
      if ($h -notmatch '^http://') { $h = "http://" + $h }
    } else {
      if ($h -match '^http://') { throw "Der Testserver nur mit https." }
      if ($h -notmatch '^https://') { $h = "https://" + $h }
    }
    $script:Adresse = $h
    $script:MinAbstand = 1000
    $wohin = "den Testserver"
    if ($Echtbetrieb) { $wohin = "den Server im ECHTBETRIEB" }
    Write-Host ("TS gegen " + $wohin + " " + $script:Adresse + " - nur lesend, hoechstens 60 Anfragen je Minute (PowerShell " + $PSVersionTable.PSVersion.ToString() + ")")

    Schritt "1/5 Server pruefen"
    TorLesen
    ObjekteLesen
    $r = Anfrage "GET" "api/gesundheit" $null @{}
    if ($r.Status -ne 200) { throw ("api/gesundheit: HTTP " + $r.Status + " " + (Auszug $r.Text 200)) }
    $o = Objekt (Anfrage "GET" "api/auth/optionen" $null @{})
    if ($null -eq $o) { throw "api/auth/optionen: keine lesbare Antwort." }
    $openApi = (Anfrage "GET" "openapi/v1.json" $null @{}).Status
    if ($Echtbetrieb) {
      # TS-E: nur gegen einen Server im Echtbetrieb (Server 2 mit Musterdaten) - nie Probebetrieb, nie Entwicklung
      if ($o.probebetrieb -eq $true) { throw "Der Server meldet Probebetrieb - ohne -Echtbetrieb starten." }
      if ($null -ne $o.testdatum) { throw "Der Server meldet ein Testdatum (Entwicklung) - -Echtbetrieb nur gegen einen Server im Echtbetrieb." }
      if ($openApi -ne 404) { throw ("openapi/v1.json antwortet mit HTTP " + $openApi + " - das ist kein Server im Echtbetrieb.") }
      Write-Host ("Lebenszeichen ok, ECHTBETRIEB, Schule: " + $o.schule.name) -ForegroundColor Yellow
      Write-Host "TS liest nur (GET bzw. Ablehnungen), kein admin; Antworten erscheinen nicht in Ausgabe und Bericht." -ForegroundColor Yellow
      $eingabe = (Read-Host ("Zum Bestaetigen die Adresse eintippen (" + ($h -replace '^https://', '') + ")")).Trim().TrimEnd("/") -replace '^https://', ''
      if ($eingabe -ine ($h -replace '^https://', '')) { throw "Adresse nicht bestaetigt - abgebrochen." }
      Feststellen "Server" "OpenAPI im Echtbetrieb nicht erreichbar (404)" ($openApi -eq 404) "openapi/v1.json antwortet"
    } else {
      if ($o.probebetrieb -ne $true) { throw "Der Server meldet keinen Probebetrieb - TS laeuft nur gegen den Testserver mit Pseudodaten (Server im Echtbetrieb: -Echtbetrieb, nur Server 2)." }
      if ($lokalerTs -and $o.lokalerTest -ne $true) { throw "Unter localhost nur gegen den lokalen Testserver (Kennzeichen 'lokaler Test', Testserver starten.cmd)." }
      Write-Host ("Lebenszeichen ok, Probebetrieb, Schule: " + $o.schule.name)
      Feststellen "Server" "OpenAPI im Probebetrieb nicht erreichbar (404)" ($openApi -eq 404) "openapi/v1.json antwortet"
    }

    Schritt "2/5 Anmeldung der Pruefkonten (Passwort wird verdeckt abgefragt, nicht gespeichert)"
    TsAnmelden "lehrer" $PruefLehrer "Lehrer"
    TsAnmelden "klassenltg" $PruefKlassenleitung "Klassenlehrer"
    TsAnmelden "schueler_si" $PruefSchueler "Schueler"
    if ($TsZugaenge -contains "sekretariat") { TsAnmelden "sekretariat" $PruefSekretariat "Sekretariat" }
    if ($TsZugaenge -contains "eltern") { TsAnmelden "eltern" $PruefEltern "Eltern" }
    ZugangsWerte $TsZugaenge
    if ($TsZugaenge -contains "sekretariat") {
      # P7a: Ist das Sekretariat auf dem Server aus, antworten alle Aufrufe mit 403 und Hinweis - dann ohne pruefen
      $r = Anfrage "GET" "api/meldungen/rechte" $null (KopfFuer "sekretariat")
      if ($r.Status -eq 403 -and $r.Laenge -gt 0) { throw ("Das Sekretariat ist auf dem Testserver ausgeschaltet (" + (Auszug $r.Text 120) + ") - im Browser einschalten (Einstellungen, Sekretariat) oder TS mit -OhneSekretariat starten.") }
      if ($r.Status -ne 200) { throw ("api/meldungen/rechte (" + $PruefSekretariat + "): HTTP " + $r.Status + " " + (Auszug $r.Text 200)) }
    }
    if ($TsZugaenge -contains "eltern") {
      # P7b-1: Ist der Elternzugang aus, antworten alle Aufrufe der Eltern mit 403 und Hinweis - dann ohne pruefen
      $r = Anfrage "GET" "api/eltern/kinder" $null (KopfFuer "eltern")
      if ($r.Status -eq 403 -and $r.Laenge -gt 0) { throw ("Der Elternzugang ist auf dem Testserver ausgeschaltet (" + (Auszug $r.Text 120) + ") - im Browser einschalten (Einstellungen, Eltern) oder TS mit -OhneEltern starten.") }
      if ($r.Status -ne 200) { throw ("api/eltern/kinder (" + $PruefEltern + "): HTTP " + $r.Status + " " + (Auszug $r.Text 200)) }
      $doc = JsonLesen $r.Text
      $ids = New-Object System.Collections.Generic.List[string]
      foreach ($k in (Feld $doc "kinder")) { if ([string](Feld $k "zugang") -eq "ok") { $ids.Add([string](Feld $k "id")) } }
      if ($ids.Count -eq 0) { throw ($PruefEltern + " ist mit keinem Kind (mit Zugang) verknuepft - Code ausgeben und mit " + $PruefEltern + " einloesen (LIESMICH.md) oder TS mit -OhneEltern starten.") }
      $script:ZWerte["eltern"]["kinder"] = ($ids -join ",")
    }
    Write-Host "angemeldet."

    Schritt "3/5 Objekte aus dem Grundplan des Servers"
    TsObjekte
    if (-not $Ja) {
      $antwort = Read-Host "weiter? (j/n)"
      if ($antwort -notmatch '^[jJyY]') { throw "vom Nutzer abgebrochen" }
    }

    Schritt "4/5 Tor-Tabelle (anonym, falscher Schluessel, Pruefkonten - lesend)"
    TorTabelle

    Schritt "5/5 Objekt-Tabelle (lesend, Zeilen 'beide')"
    ObjektTabelle $false
  } else {
    # =================== lokaler Lauf mit Wegwerf-API ===================
    Write-Host ("TS: Testsammlung der API - Wegwerf-API " + $script:Adresse + " (PowerShell " + $PSVersionTable.PSVersion.ToString() + ")")

    Schritt "1/12 Vorbereitung"
    $repo = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
    $csproj = Join-Path $repo "VertretungApi\VertretungApi.csproj"
    if (-not (Test-Path $csproj)) { throw ("Datei fehlt: " + $csproj) }
    Write-Host ("Code: " + $repo)
    $Heute = Tag $Daten.heute
    $Schuljahr = [string]$Daten.schuljahr
    $script:Werte["heute"] = $Heute
    $script:Werte["schuljahr"] = [Uri]::EscapeDataString($Schuljahr)
    foreach ($p in $Daten.objekte.PSObject.Properties) { if ($p.Name -ne "hinweis") { $script:Werte[$p.Name] = Tag $p.Value } }
    Write-Host ("Datenstand: Schuljahr " + $Schuljahr + ", Testdatum " + $Heute + ", " + @($Daten.grundplan.stunden).Count + " Stunden im Grundplan")
    TorLesen
    ObjekteLesen
    Write-Host ("Tabellen: " + $Tabelle.Count + " Zeilen x " + $Zugaenge.Count + " Zugaenge (Tor), " + $script:Objekte.Count + " Zeilen x " + $ObjZugaenge.Count + " Zugaenge (Objekte)")

    # Port frei? Eine alte TS-API (api.pid) wird beendet, alles andere nicht.
    $belegt = $null
    try { $belegt = @(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue) } catch { $belegt = $null }
    if ($null -ne $belegt -and $belegt.Count -gt 0) {
      $prozesse = @($belegt | ForEach-Object { [int]$_.OwningProcess } | Select-Object -Unique)
      $alt = 0
      if (Test-Path $PidDatei) { [void][int]::TryParse(([string](Get-Content -Path $PidDatei -Raw)).Trim(), [ref]$alt) }
      if ($alt -gt 0 -and ($prozesse -contains $alt)) {
        Write-Host ("Alte TS-API (Prozess " + $alt + ") wird beendet.")
        Stop-Process -Id $alt -Force
        Start-Sleep -Seconds 2
      } else {
        throw ("Port " + $Port + " ist belegt (Prozess " + ($prozesse -join ", ") + "). Bitte das Programm beenden, das ihn nutzt.")
      }
    }

    Schritt "2/12 Release-Build nach C:\Vertretung\TS\app"
    if ($OhneBuild) {
      Write-Host "uebersprungen (-OhneBuild) - es laeuft der Build aus dem letzten Lauf."
    } else {
      if (Test-Path $AppOrdner) { Remove-Item -Path $AppOrdner -Recurse -Force }
      Write-Host "dotnet publish (Release) ... dauert etwa eine Minute"
      & dotnet publish $csproj -c Release -o $AppOrdner --nologo -v q
      if ($LASTEXITCODE -ne 0) { throw ("dotnet publish ist gescheitert (Rueckgabe " + $LASTEXITCODE + ") - Meldungen siehe oben.") }
    }
    $dll = Join-Path $AppOrdner "VertretungApi.dll"
    if (-not (Test-Path $dll)) { throw ("Kein Build vorhanden: " + $dll + " fehlt (ohne -OhneBuild starten).") }

    Schritt "3/12 Wegwerf-API starten (Entwicklung, Port 5081, C:\Vertretung\TS\ts.db)"
    foreach ($datei in @($DbDatei, ($DbDatei + "-wal"), ($DbDatei + "-shm"), $LogDatei, $LogFehlerDatei)) {
      if (Test-Path $datei) { Remove-Item -Path $datei -Force }
    }
    # Einstellungen aus diesem Terminal (z. B. Database__Provider, Zugriff__..., Entwicklung__Heute) gelten nicht
    # fuer die TS-API - nur in diesem Skript-Prozess entfernt, das Terminal behaelt sie.
    $entfernt = New-Object System.Collections.Generic.List[string]
    foreach ($e in @(Get-ChildItem Env:)) {
      $n = [string]$e.Name
      if ($n -match '^[A-Za-z][A-Za-z0-9]*__' -or $n -like "ASPNETCORE_*" -or $n -eq "DOTNET_ENVIRONMENT" -or $n -eq "VERTRETUNG_EINSTELLUNGEN" -or $n -eq "DefaultSchuljahr") {
        [Environment]::SetEnvironmentVariable($n, $null, "Process")
        $entfernt.Add($n)
      }
    }
    if ($entfernt.Count -gt 0) { Write-Host ("Nicht uebernommen aus dem Terminal: " + ($entfernt -join ", ")) -ForegroundColor Yellow }
    $env:ASPNETCORE_ENVIRONMENT = "Development"
    $env:Database__Provider = "Sqlite"
    $env:ConnectionStrings__Sqlite = "Data Source=" + $DbDatei
    $env:Api__PushKey = $Schluessel
    $env:Begrenzung__JeKontoJeMinute = "0"
    $env:Begrenzung__OhneAnmeldungJeMinute = "0"
    $env:Begrenzung__DesktopJeMinute = "0"
    $env:Entwicklung__Heute = $Heute
    $env:Woche__OhneLogin = "false"
    $env:Zugriff__DesktopNurSchule = "false"
    $env:Zugriff__AdminNurSchule = "false"
    $env:Betrieb__Zeitzone = "Europe/Berlin"
    # R1 (LT-B1): appsettings.json bringt keine Schuljahr- bzw. Klassenbuch-Daten mehr mit - die TS-API bekommt die
    # bisherigen Startwerte ausdruecklich (Pruefungen des Klassenbuchs rechnen damit).
    $env:DefaultSchuljahr = "2026/27"
    $env:Klassenbuch__ErfassungAb = "2026-11-02"
    $env:Klassenbuch__ThemaAb = "2026-11-03"
    $env:Klassenbuch__HalbjahrAb = "2027-02-01"

    $argumente = @(('"' + $dll + '"'), "--urls", $script:Adresse,
      "--Logging:LogLevel:Default=Information",
      "--Logging:LogLevel:Microsoft.AspNetCore=Warning",
      "--Logging:LogLevel:Microsoft.EntityFrameworkCore=Warning",
      "--Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command=Warning")
    $script:proc = Start-Process -FilePath "dotnet" -ArgumentList $argumente -WorkingDirectory $AppOrdner `
      -RedirectStandardOutput $LogDatei -RedirectStandardError $LogFehlerDatei -NoNewWindow -PassThru
    Set-Content -Path $PidDatei -Value $script:proc.Id -Encoding ASCII
    $bereit = $false
    for ($i = 0; $i -lt 180; $i++) {
      if ($script:proc.HasExited) { break }
      $r = Anfrage "GET" "api/gesundheit" $null @{}
      if ($r.Status -eq 200) { $bereit = $true; break }
      Start-Sleep -Milliseconds 500
    }
    if (-not $bereit) {
      LogZeigen
      throw "Die Wegwerf-API ist nicht bereit geworden (siehe Log oben)."
    }
    Write-Host ("bereit (Prozess " + $script:proc.Id + ", Log " + $LogDatei + ")")

    Schritt "4/12 Datenstand aus TS_daten.json"
    $desktop = @{ "X-Api-Key" = $Schluessel }
    # Grundplan + Kalender wie vom Desktop (GrundplanSync.Baue)
    $rt = New-Object System.Collections.Generic.List[string]
    foreach ($x in @($Daten.kalender.rasterTage)) { $rt.Add((J ([string]$x))) }
    $fz = New-Object System.Collections.Generic.List[string]
    foreach ($f in @($Daten.kalender.freieZeiten)) {
      $fz.Add('{"typ":' + (J ([string]$f.typ)) + ',"von":' + (J (Tag $f.von)) + ',"bis":' + (J (Tag $f.bis)) +
        ',"bezeichnung":' + (J ([string]$f.bezeichnung)) + ',"klassen":""}')
    }
    $kalender = '{"start":' + (J (Tag $Daten.kalender.start)) + ',"ende":' + (J (Tag $Daten.kalender.ende)) +
      ',"rasterTage":[' + ($rt -join ",") + '],"freieZeiten":[' + ($fz -join ",") + ']}'
    $slots = New-Object System.Collections.Generic.List[string]
    foreach ($s in @($Daten.grundplan.stunden)) {
      $tagName = [string]$s.tag
      $idx = $WTagIndex[$tagName.ToLowerInvariant()]
      if (-not $idx) { throw ("TS_daten.json: unbekannter Tag '" + $tagName + "'") }
      $kurs = [string]$s.kurs
      $klasse = [string]$s.klasse
      if ($kurs) { $typ = "Kurs"; $gruppe = $kurs; $sg = $kurs } else { $typ = "Klasse"; $gruppe = $klasse; $sg = $null }
      $slots.Add('{"wTag":' + (J $tagName) + ',"wTagIndex":' + $idx + ',"stunde":' + (J $s.stunde) + ',"uNr":' + (J $s.unr) +
        ',"lehrer":' + (J ([string]$s.lehrer)) + ',"fach":' + (J ([string]$s.fach)) + ',"fachraum":null,"stammraum":null' +
        ',"lerngruppeTyp":' + (J $typ) + ',"lerngruppeKey":' + (J $gruppe) + ',"klasse":' + (J $klasse) +
        ',"schuelergruppe":' + (J $sg) + ',"art":"Unterricht"}')
    }
    $grundplan = '{"schuljahr":' + (J $Schuljahr) + ',"gueltigAb":' + (J (Tag $Daten.grundplan.gueltigAb)) +
      ',"bezeichnung":' + (J ([string]$Daten.grundplan.bezeichnung)) + ',"kalender":' + $kalender + ',"slots":[' + ($slots -join ",") + ']}'
    $r = Anfrage "POST" "api/grundplan/push" $grundplan $desktop
    if ($r.Status -ne 200) { throw ("Grundplan nicht angenommen: HTTP " + $r.Status + " " + (Auszug $r.Text 300)) }
    Write-Host ("Grundplan: " + $slots.Count + " Stunden ab " + (Tag $Daten.grundplan.gueltigAb) + ", Kalender " + (Tag $Daten.kalender.start) + " bis " + (Tag $Daten.kalender.ende))

    # Vertretungstag wie vom Desktop (OnlineSync.BaueDto)
    $ein = New-Object System.Collections.Generic.List[string]
    foreach ($e in @($Daten.vertretungstag.eintraege)) {
      $ein.Add('{"stunde":' + (J $e.stunde) + ',"klassen":' + (J $e.klassen) + ',"fach":' + (J $e.fach) + ',"lehrer":' + (J $e.lehrer) +
        ',"originalLehrer":' + (J $e.originalLehrer) + ',"raum":null,"art":' + (J $e.art) + ',"status":' + (J $e.status) +
        ',"grund":' + (J $e.grund) + ',"bemerkung":' + (J $e.bemerkung) + ',"fachgerecht":' + (J $e.fachgerecht) +
        ',"istAenderung":true,"uNr":' + (J $e.unr) + ',"grundUNr":' + (J $e.grundUnr) + '}')
    }
    $tagJson = '{"schuljahr":' + (J $Schuljahr) + ',"datum":' + (J (Tag $Daten.vertretungstag.datum)) + ',"eintraege":[' + ($ein -join ",") + ']}'
    $r = Anfrage "POST" "api/plan/push" $tagJson $desktop
    if ($r.Status -ne 200) { throw ("Vertretungstag nicht angenommen: HTTP " + $r.Status + " " + (Auszug $r.Text 300)) }
    Write-Host ("Vertretungstag " + (Tag $Daten.vertretungstag.datum) + ": " + $ein.Count + " Eintraege")

    $r = Anfrage "POST" ("api/seed/pseudodaten?schuljahr=" + [Uri]::EscapeDataString($Schuljahr)) $null $desktop
    $o = Objekt $r
    if ($r.Status -ne 200 -or $null -eq $o -or [string]$o.quelle -ne "grundplan") { throw ("Pseudodaten nicht angelegt: HTTP " + $r.Status + " " + (Auszug $r.Text 300)) }
    Write-Host ("Pseudodaten: " + $o.schueler + " Schueler, " + $o.klassen + " Klassen, " + $o.kurse + " Kurse")

    $r = Anfrage "POST" "api/auth/seed-konten" $null $desktop
    if ($r.Status -ne 200) { throw ("Testkonten nicht angelegt: HTTP " + $r.Status + " " + (Auszug $r.Text 300)) }
    foreach ($k in @(Objekt $r)) {
      if ($k.hinweis) { throw ("Testkonto " + $k.name + ": " + $k.hinweis) }
    }
    Write-Host "Testkonten angelegt (seed-konten)"

    Schritt "5/12 Anmeldungen"
    $liste = New-Object System.Collections.Generic.List[string]
    $angemeldet = New-Object System.Collections.Generic.List[string]
    foreach ($z in $Zugaenge) {
      $konto = $Daten.zugaenge.$z
      if ($null -eq $konto) { continue }
      $r = Anmelden ([string]$konto.benutzername) ([string]$konto.passwort)
      $o = Objekt $r
      if ($r.Status -ne 200 -or $null -eq $o -or -not $o.token) { throw ("Anmeldung " + $konto.benutzername + " gescheitert: HTTP " + $r.Status + " " + (Auszug $r.Text 200)) }
      if ([string]$o.rolle -ne [string]$konto.rolle) { throw ("Konto " + $konto.benutzername + " hat die Rolle " + $o.rolle + " statt " + $konto.rolle) }
      $script:Tokens[$z] = [string]$o.token
      $liste.Add($z + " = " + $konto.benutzername + " (" + $o.rolle + ")")
      $angemeldet.Add($z)
    }
    Write-Host ("angemeldet: " + ($liste -join ", "))
    ZugangsWerte $angemeldet.ToArray()
    # P7a: Standard ist "aus" bzw. Faktor-Pflicht "an" - fuer die Tabellen einschalten bzw. ausschalten (nur Wegwerf-Datenbank)
    $r = Anfrage "PUT" "api/einstellungen" (EinstellungKoerper @(@("Sekretariat.An", "true"), @("Sekretariat.FaktorPflicht", "false"))) (KopfFuer "admin")
    if ($r.Status -ne 200) { throw ("Sekretariat nicht eingeschaltet: HTTP " + $r.Status + " " + (Auszug $r.Text 200)) }
    Write-Host "Sekretariat eingeschaltet (Sekretariat.An = true, Sekretariat.FaktorPflicht = false)"
    # P7b-1: Elternzugang an (Standard aus); Bereiche so, dass Sek I und Sek II verschieden sind (Abschnitt G der Objekt-Tabelle)
    $elternEin = @(@("Eltern.An", "true"), @("Eltern.PlanSekI", "true"), @("Eltern.PlanSekII", "true"),
      @("Eltern.FehlzeitenSekI", "true"), @("Eltern.FehlzeitenSekII", "false"), @("Eltern.HausaufgabenSekI", "true"),
      @("Eltern.HausaufgabenSekII", "true"), @("Eltern.ThemenSekI", "true"), @("Eltern.ThemenSekII", "false"),
      @("Eltern.KrankmeldungSekI", "true"), @("Eltern.KrankmeldungSekII", "false"), @("Eltern.EintraegeSekI", "true"),
      @("Eltern.EintraegeSekII", "false"), @("Eltern.Eintrag.Hinweis", "true"))
    $r = Anfrage "PUT" "api/einstellungen" (EinstellungKoerper $elternEin) (KopfFuer "admin")
    if ($r.Status -ne 200) { throw ("Elternzugang nicht eingeschaltet: HTTP " + $r.Status + " " + (Auszug $r.Text 200)) }
    Write-Host "Elternzugang eingeschaltet (Plan Sek I und II, Fehlzeiten Sek I, Hausaufgaben Sek I und II, Themen Sek I, Krankmeldung Sek I, Eintraege Sek I: Hinweis)"

    Schritt "6/12 Vollstaendigkeit (/openapi/v1.json)"
    $r = Anfrage "GET" "openapi/v1.json" $null @{}
    $doc = $null
    try {
      if ($r.Status -eq 200 -and $r.Text) { $doc = JsonLesen $r.Text }
      if ($null -ne $doc -and -not $doc.ContainsKey("paths")) { $doc = $null }
    } catch { $doc = $null }
    if ($null -eq $doc) {
      Feststellen "Tor" "/openapi/v1.json lesbar (Vollstaendigkeit)" $false ("HTTP " + $r.Status + " - Vollstaendigkeit nicht geprueft, die Tabellen laufen trotzdem")
    }
    $methoden = @("get", "put", "post", "delete", "patch")
    $pfade = @()
    if ($null -ne $doc) { $pfade = @($doc["paths"].Keys) }
    foreach ($p in $pfade) {
      $eintrag = $doc["paths"][$p]
      foreach ($m in @($eintrag.Keys)) {
        if ($methoden -notcontains ([string]$m).ToLowerInvariant()) { continue }
        $vorlage = ([string]$p).TrimStart("/")
        $teile = New-Object System.Collections.Generic.List[string]
        $anzahl = 0
        foreach ($seg in $vorlage.Split("/")) {
          if ($seg.StartsWith("{")) { $teile.Add("[^/]+"); $anzahl++ } else { $teile.Add([regex]::Escape($seg.ToLowerInvariant())) }
        }
        $script:Ops.Add([pscustomobject]@{ Methode = ([string]$m).ToUpperInvariant(); Vorlage = $vorlage; Muster = ("^" + ($teile -join "/") + "$"); Parameter = $anzahl; Gedeckt = $false })
      }
    }
    $ohneAufruf = 0
    if ($script:Ops.Count -gt 0) {
      foreach ($zeile in $Tabelle) {
        $o = AufrufZu $zeile.Methode $zeile.Pfad
        if ($null -eq $o) {
          $ohneAufruf++
          Feststellen "Tor" ("TS_rechte.csv Zeile " + $zeile.Nr + " passt zu keinem Aufruf: " + $zeile.Methode + " " + $zeile.Pfad) $false "Pfad pruefen"
        } else { $o.Gedeckt = $true }
      }
      foreach ($zeile in $script:Objekte) {
        if ($null -eq (AufrufZu $zeile.Methode $zeile.Pfad)) {
          $ohneAufruf++
          Feststellen "Objekte" ("TS_objekte.csv Zeile " + $zeile.Nr + " passt zu keinem Aufruf: " + $zeile.Methode + " " + $zeile.Pfad) $false "Pfad pruefen"
        }
      }
    }
    $neu = 0
    foreach ($o in $script:Ops) {
      if (-not $o.Gedeckt) {
        $neu++
        Feststellen "Tor" ("neuer Aufruf ohne Rechtezeile: " + $o.Methode + " " + $o.Vorlage) $false "Zeile in TS_rechte.csv ergaenzen"
      }
    }
    if ($script:Ops.Count -gt 0 -and $neu -eq 0 -and $ohneAufruf -eq 0) {
      Write-Host ("OK    " + $script:Ops.Count + " Aufrufe, alle mit Rechtezeile; jede Zeile beider Tabellen passt zu einem Aufruf") -ForegroundColor Green
    }

    Schritt "7/12 Tor-Tabelle (TS_rechte.csv)"
    TorTabelle

    Schritt "8/12 PB-1a gegen die Wegwerf-API"
    $script:pb1a = $false
    try {
      $global:LASTEXITCODE = 0
      & $Pb1aDatei -Erwartet Entwicklung -Adresse $script:Adresse -PushKey $Schluessel
      $script:pb1a = ($LASTEXITCODE -eq 0)
    } catch {
      Write-Host ("PB-1a abgebrochen: " + (Innerste $_.Exception)) -ForegroundColor Red
    }
    Zaehlen "PB-1a" $script:pb1a
    if ($NurTor) {
      Write-Host ""
      Write-Host "-NurTor: Objekt-Tabelle und Sonderzustaende uebersprungen." -ForegroundColor Yellow
    } else {
      Schritt "9/12 Datenstand TS-2 (Konten, Stundenblaetter, Entschuldigung, Meldungen, Elternzugang) und Startpasswort"
      Ts2Datenstand

      Schritt "10/12 Objekt-Tabelle (TS_objekte.csv): erst lesend, dann schreibend"
      if ($Filter) { Write-Host ("nur Zeilen mit '" + $Filter + "'") -ForegroundColor Yellow }
      ObjektTabelle $false
      Write-Host "-- schreibende Zeilen --"
      ObjektTabelle $true

      Schritt "11/12 Sonderzustaende"
      Sonderzustaende

      # LT (437, 439-441): zweite Wegwerf-API als lokaler Testserver (die Entwicklungs-API laeuft weiter)
      Schritt "12/12 Lokaler Testserver (LT): Production, Probebetrieb, Kennzeichen, Port 5082, C:\Vertretung\TS\lt"
      LokalerTestTeil
    }
  }
} catch {
  $script:abbruch = Innerste $_.Exception
  Write-Host ""
  Write-Host ("ABBRUCH: " + $script:abbruch) -ForegroundColor Red
  if ($null -ne $script:proc -and $script:proc.HasExited) { LogZeigen }
} finally {
  LtBeenden   # LT: zweite Wegwerf-API immer beenden (auch mit -Offenlassen)
  if (-not $TsModus) {
    if ($Offenlassen -and $null -ne $script:proc -and -not $script:proc.HasExited) {
      Set-Content -Path (Join-Path $Basis "pushkey.txt") -Value $Schluessel -Encoding ASCII
      Write-Host ""
      Write-Host ("Die Wegwerf-API laeuft weiter: " + $script:Adresse + " (Prozess " + $script:proc.Id + "), Push-Schluessel in " + (Join-Path $Basis "pushkey.txt")) -ForegroundColor Yellow
      Write-Host ("Beenden: Stop-Process -Id " + $script:proc.Id) -ForegroundColor Yellow
    } else {
      ApiBeenden
      if (Test-Path (Join-Path $Basis "pushkey.txt")) { Remove-Item -Path (Join-Path $Basis "pushkey.txt") -Force -ErrorAction SilentlyContinue }
    }
  }
  $script:Tokens = @{}
  $client.Dispose()
}

# ---------------------------------------------------------------------
#  Bericht und Ergebnis
# ---------------------------------------------------------------------
$dauer = (Get-Date) - $StartZeit
$name = "bericht_"
if ($TsModus) { $name = "bericht_testserver_" }
if ($Echtbetrieb) { $name = "bericht_echtbetrieb_" }
$berichtDatei = Join-Path $Basis ($name + $StartZeit.ToString("yyyy-MM-dd_HHmm") + ".csv")
if (Test-Path $Basis) {
  if ($script:abbruch) { $script:Bericht.Add(("-", "-", "-", "-", "-", "-", "-", "ABBRUCH", (Kuerzen $script:abbruch 300)) -join ";") }
  [IO.File]::WriteAllLines($berichtDatei, $script:Bericht.ToArray(), (New-Object System.Text.UTF8Encoding($false)))
}
$teile = New-Object System.Collections.Generic.List[string]
foreach ($t in @("Server", "Tor", "PB-1a", "Objekte", "Sonder", "LT")) {
  $a = [int]$script:OkJe[$t]
  $b = [int]$script:FehlJe[$t]
  if ($a + $b -eq 0) { continue }
  $teile.Add($t + " " + $a + "/" + $b)
}
$zusatz = "OK/FEHL je Teil: " + ($teile -join ", ") + "; " + $script:nicht + " nicht ausgefuehrt"
if ($script:uebersprungen -gt 0) { $zusatz += ", " + $script:uebersprungen + " erlaubte Exporte uebersprungen" }
$zusatz += "; " + $script:Anfragen + " Anfragen"
Write-Host ""
$farbe = "Green"
if ($script:fehl -gt 0 -or $script:abbruch) { $farbe = "Red" }
$kennung = "TS"
if ($TsModus) { $kennung = "TS Testserver" }
if ($Echtbetrieb) { $kennung = "TS Echtbetrieb" }
if ($script:abbruch) {
  Write-Host ($kennung + ": ABGEBROCHEN nach " + $script:ok + " OK, " + $script:fehl + " FEHL (" + $zusatz + ")") -ForegroundColor $farbe
} else {
  Write-Host ($kennung + ": " + $script:ok + " OK, " + $script:fehl + " FEHL (" + $zusatz + ")") -ForegroundColor $farbe
}
Write-Host ("Bericht: " + $berichtDatei + " - Dauer " + [math]::Floor($dauer.TotalMinutes) + ":" + $dauer.Seconds.ToString("00") + " min")
if ($script:fehl -gt 0 -or $script:abbruch) { exit 1 }
exit 0
