# =====================================================================
#  TS-1: Testsammlung der API - Stufe 1 "Tor" (Rechtetabelle TS_rechte.csv, Entscheidungen 330-337)
#  Laeuft mit Windows PowerShell 5.1 und PowerShell 7. Nur ASCII (5.1 liest .ps1 ohne BOM als ANSI).
#
#  Ablauf (keine laufende API noetig, die Entwicklungs-API und vertretung.db bleiben unberuehrt):
#    1. Vorbereitung: Dateien lesen, Port 5081 frei?
#    2. Release-Build nach C:\Vertretung\TS\app (eigener Ordner, stoert eine laufende Debug-API nicht)
#    3. Wegwerf-API starten: Entwicklung, Port 5081, Datenbank C:\Vertretung\TS\ts.db (vorher geloescht),
#       Anfragebegrenzung aus, Testdatum aus TS_daten.json, eigener Push-Schluessel, Log C:\Vertretung\TS\api.log
#    4. Datenstand aus TS_daten.json ueber die Desktop-Schnittstelle (api/grundplan/push, api/plan/push),
#       dann api/seed/pseudodaten und api/auth/seed-konten
#    5. Anmeldungen (admin, L1, kl05A, koQ1, s05A, sQ1)
#    6. Vollstaendigkeit: /openapi/v1.json gegen TS_rechte.csv (neuer Aufruf ohne Zeile = FEHL)
#    7. Tabelle abarbeiten (je Zeile und Zugang Soll gegen Ist), danach PB-1a.ps1 gegen die Wegwerf-API
#    Am Ende: API beenden, Bericht C:\Vertretung\TS\bericht_<zeit>.csv, "TS-1: n OK, 0 FEHL".
#
#  Aufruf (Terminal 2, Ordner z63):
#    powershell -ExecutionPolicy Bypass -File .\pruefungen\api\TS.ps1
#  Schalter:
#    -OhneBuild     den Build aus dem letzten Lauf nehmen (schneller, nur wenn sich am Code nichts geaendert hat)
#    -Filter text   nur Zeilen, deren "METHODE pfad" den Text enthaelt (z. B. -Filter konten); Vollstaendigkeit immer
#    -Offenlassen   die Wegwerf-API danach weiterlaufen lassen (zum Nachsehen; Beenden: siehe Ausgabe)
#  Rueckgabe: 0 = alles OK, 1 = mindestens ein FEHL oder Abbruch.
# =====================================================================
param(
  [switch]$OhneBuild,
  [string]$Filter = "",
  [switch]$Offenlassen
)

$ErrorActionPreference = "Stop"
$Port = 5081
$Adresse = "http://localhost:" + $Port
$Basis = "C:\Vertretung\TS"
$AppOrdner = Join-Path $Basis "app"
$DbDatei = Join-Path $Basis "ts.db"
$LogDatei = Join-Path $Basis "api.log"
$LogFehlerDatei = Join-Path $Basis "api_fehler.log"
$PidDatei = Join-Path $Basis "api.pid"
$CsvDatei = Join-Path $PSScriptRoot "TS_rechte.csv"
$DatenDatei = Join-Path $PSScriptRoot "TS_daten.json"
$Pb1aDatei = Join-Path $PSScriptRoot "PB-1a.ps1"
$Zugaenge = @("anonym", "desktop", "desktop_falsch", "admin", "lehrer", "klassenltg", "stufenkoord", "schueler_si", "schueler_sii")
$Spalten = "methode;pfad;koerper;" + ($Zugaenge -join ";") + ";hinweis"
$KaputtKoerper = '{"ts-pruefung":'
$FalscherSchluessel = "ts-falscher-schluessel-0000000000"
$WTagIndex = @{ "montag" = 1; "dienstag" = 2; "mittwoch" = 3; "donnerstag" = 4; "freitag" = 5; "samstag" = 6; "sonntag" = 7 }
$StartZeit = Get-Date

$script:ok = 0
$script:fehl = 0
$script:nicht = 0
$script:abbruch = $null
$script:proc = $null
$script:pb1a = $false
$script:Tokens = @{}
$Tabelle = New-Object System.Collections.Generic.List[object]
$script:Ops = New-Object System.Collections.Generic.List[object]
$script:Bericht = New-Object System.Collections.Generic.List[string]
$script:Bericht.Add("nr;methode;pfad;zugang;soll;ist;ergebnis;antwort")
$Schluessel = -join ((1..40) | ForEach-Object { [char](Get-Random -Minimum 97 -Maximum 123) })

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

# Eine Anfrage; 4xx/5xx werfen keine Ausnahme (HttpClient). Status 0 = keine Antwort.
function Anfrage([string]$methode, [string]$pfad, $koerper, [hashtable]$kopf) {
  $req = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::new($methode), ($Adresse + "/" + $pfad))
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

# Antwort als Objekt (kleine Antworten: Anmeldung, Seeds)
function Objekt($r) {
  try { if ($r.Text) { return ($r.Text | ConvertFrom-Json) } } catch { }
  return $null
}

# Grosse JSON-Dokumente (OpenAPI) als Woerterbuch - unabhaengig von Gross-/Kleinschreibung der Schluessel
function JsonLesen([string]$text) {
  if ($PSVersionTable.PSVersion.Major -ge 6) { return , ($text | ConvertFrom-Json -AsHashtable) }
  Add-Type -AssemblyName System.Web.Extensions
  $ser = New-Object System.Web.Script.Serialization.JavaScriptSerializer
  $ser.MaxJsonLength = [int]::MaxValue
  $ser.RecursionLimit = 10000
  return , $ser.DeserializeObject($text)
}

function KopfFuer([string]$zugang) {
  if ($zugang -eq "anonym") { return @{} }
  if ($zugang -eq "desktop") { return @{ "X-Api-Key" = $Schluessel } }
  if ($zugang -eq "desktop_falsch") { return @{ "X-Api-Key" = $FalscherSchluessel } }
  return @{ "Authorization" = ("Bearer " + $script:Tokens[$zugang]) }
}

# Soll gegen Ist (Werte siehe LIESMICH.md)
function Bewerten([string]$soll, $r) {
  $s = $r.Status
  if ($soll -eq "+") { return ($s -ge 200 -and $s -lt 500 -and $s -ne 401 -and $s -ne 403 -and $s -ne 429) }
  if ($soll -eq "401") { return ($s -eq 401) }
  if ($soll -eq "403") { return ($s -eq 403 -and $r.Laenge -eq 0) }
  if ($soll -eq "403A") { return ($s -eq 403 -and $r.Laenge -gt 0) }
  return $false
}

function IstText($r) {
  if ($r.Status -eq 0) { return "keine Antwort" }
  if ($r.Status -eq 403 -and $r.Laenge -gt 0) { return "403A" }
  return [string]$r.Status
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
#  Lauf
# ---------------------------------------------------------------------

Write-Host ("TS-1: Rechtetabelle der API - Wegwerf-API " + $Adresse + " (PowerShell " + $PSVersionTable.PSVersion.ToString() + ")")

try {
  Schritt "1/7 Vorbereitung"
  $repo = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
  $csproj = Join-Path $repo "VertretungApi\VertretungApi.csproj"
  foreach ($datei in @($csproj, $CsvDatei, $DatenDatei)) {
    if (-not (Test-Path $datei)) { throw ("Datei fehlt: " + $datei) }
  }
  Write-Host ("Code: " + $repo)
  if (-not (Test-Path $Basis)) { [void](New-Item -ItemType Directory -Path $Basis) }

  # Datenstand
  $Daten = Get-Content -Path $DatenDatei -Raw -Encoding UTF8 | ConvertFrom-Json
  $Heute = Tag $Daten.heute
  $Schuljahr = [string]$Daten.schuljahr
  Write-Host ("Datenstand: Schuljahr " + $Schuljahr + ", Testdatum " + $Heute + ", " + @($Daten.grundplan.stunden).Count + " Stunden im Grundplan")

  # Tabelle lesen und pruefen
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
    $t = $l.Split([char[]]@(';'), 13)
    if ($t.Length -ne 13) { throw ("TS_rechte.csv Zeile " + ($i + 1) + ": " + $t.Length + " statt 13 Spalten") }
    $werte = @{}
    for ($k = 0; $k -lt 9; $k++) {
      $w = $t[3 + $k].Trim().Replace([string][char]0x2013, "-")
      if ($w -cnotmatch '^(\+|401|403|403A|-)E?$') { throw ("TS_rechte.csv Zeile " + ($i + 1) + ", " + $Zugaenge[$k] + ": unbekannter Wert '" + $w + "'") }
      $werte[$Zugaenge[$k]] = $w
    }
    $Tabelle.Add([pscustomobject]@{ Nr = ($i + 1); Methode = $t[0].Trim().ToUpperInvariant(); Pfad = $t[1].Trim(); Koerper = $t[2].Trim(); Werte = $werte; Hinweis = $t[12].Trim() })
  }
  Write-Host ("Tabelle: " + $Tabelle.Count + " Zeilen x " + $Zugaenge.Count + " Zugaenge")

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

  Schritt "2/7 Release-Build nach C:\Vertretung\TS\app"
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

  Schritt "3/7 Wegwerf-API starten (Entwicklung, Port 5081, C:\Vertretung\TS\ts.db)"
  foreach ($datei in @($DbDatei, ($DbDatei + "-wal"), ($DbDatei + "-shm"), $LogDatei, $LogFehlerDatei)) {
    if (Test-Path $datei) { Remove-Item -Path $datei -Force }
  }
  # Einstellungen aus diesem Terminal (z. B. Database__Provider, Zugriff__..., Entwicklung__Heute) gelten nicht
  # fuer die TS-API - nur in diesem Skript-Prozess entfernt, das Terminal behaelt sie.
  $entfernt = New-Object System.Collections.Generic.List[string]
  foreach ($e in @(Get-ChildItem Env:)) {
    $n = [string]$e.Name
    if ($n -match '^[A-Za-z][A-Za-z0-9]*__' -or $n -like "ASPNETCORE_*" -or $n -eq "DOTNET_ENVIRONMENT" -or $n -eq "VERTRETUNG_EINSTELLUNGEN") {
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

  $argumente = @(('"' + $dll + '"'), "--urls", $Adresse,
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

  Schritt "4/7 Datenstand aus TS_daten.json"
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
  if ($r.Status -ne 200) { throw ("Grundplan nicht angenommen: HTTP " + $r.Status + " " + (Kuerzen $r.Text 300)) }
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
  if ($r.Status -ne 200) { throw ("Vertretungstag nicht angenommen: HTTP " + $r.Status + " " + (Kuerzen $r.Text 300)) }
  Write-Host ("Vertretungstag " + (Tag $Daten.vertretungstag.datum) + ": " + $ein.Count + " Eintraege")

  $r = Anfrage "POST" ("api/seed/pseudodaten?schuljahr=" + [Uri]::EscapeDataString($Schuljahr)) $null $desktop
  $o = Objekt $r
  if ($r.Status -ne 200 -or $null -eq $o -or [string]$o.quelle -ne "grundplan") { throw ("Pseudodaten nicht angelegt: HTTP " + $r.Status + " " + (Kuerzen $r.Text 300)) }
  Write-Host ("Pseudodaten: " + $o.schueler + " Schueler, " + $o.klassen + " Klassen, " + $o.kurse + " Kurse")

  $r = Anfrage "POST" "api/auth/seed-konten" $null $desktop
  if ($r.Status -ne 200) { throw ("Testkonten nicht angelegt: HTTP " + $r.Status + " " + (Kuerzen $r.Text 300)) }
  foreach ($k in @(Objekt $r)) {
    if ($k.hinweis) { throw ("Testkonto " + $k.name + ": " + $k.hinweis) }
  }
  Write-Host "Testkonten angelegt (seed-konten)"

  Schritt "5/7 Anmeldungen"
  $liste = New-Object System.Collections.Generic.List[string]
  foreach ($z in $Zugaenge) {
    $konto = $Daten.zugaenge.$z
    if ($null -eq $konto) { continue }
    $r = Anfrage "POST" "api/auth/login" ('{"benutzername":' + (J $konto.benutzername) + ',"passwort":' + (J $konto.passwort) + '}') @{}
    $o = Objekt $r
    if ($r.Status -ne 200 -or $null -eq $o -or -not $o.token) { throw ("Anmeldung " + $konto.benutzername + " gescheitert: HTTP " + $r.Status + " " + (Kuerzen $r.Text 200)) }
    if ([string]$o.rolle -ne [string]$konto.rolle) { throw ("Konto " + $konto.benutzername + " hat die Rolle " + $o.rolle + " statt " + $konto.rolle) }
    $script:Tokens[$z] = [string]$o.token
    $liste.Add($z + " = " + $konto.benutzername + " (" + $o.rolle + ")")
  }
  Write-Host ("angemeldet: " + ($liste -join ", "))

  Schritt "6/7 Vollstaendigkeit (/openapi/v1.json)"
  $r = Anfrage "GET" "openapi/v1.json" $null @{}
  $doc = $null
  try {
    if ($r.Status -eq 200 -and $r.Text) { $doc = JsonLesen $r.Text }
    if ($null -ne $doc -and -not $doc.ContainsKey("paths")) { $doc = $null }
  } catch { $doc = $null }
  if ($null -eq $doc) {
    $script:fehl++
    Write-Host ("FEHL  /openapi/v1.json nicht lesbar (HTTP " + $r.Status + ") - Vollstaendigkeit nicht geprueft, die Tabelle laeuft trotzdem") -ForegroundColor Red
    $script:Bericht.Add(("-", "GET", "openapi/v1.json", "-", "200", $r.Status, "FEHL", "Vollstaendigkeit nicht geprueft") -join ";")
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
  if ($script:Ops.Count -gt 0) { foreach ($zeile in $Tabelle) {
    $o = AufrufZu $zeile.Methode $zeile.Pfad
    if ($null -eq $o) {
      $ohneAufruf++
      $script:fehl++
      Write-Host ("FEHL  Zeile " + $zeile.Nr + " passt zu keinem Aufruf: " + $zeile.Methode + " " + $zeile.Pfad) -ForegroundColor Red
      $script:Bericht.Add(($zeile.Nr, $zeile.Methode, $zeile.Pfad, "-", "-", "-", "FEHL", "Zeile passt zu keinem Aufruf") -join ";")
    } else { $o.Gedeckt = $true }
  } }
  $neu = 0
  foreach ($o in $script:Ops) {
    if (-not $o.Gedeckt) {
      $neu++
      $script:fehl++
      Write-Host ("FEHL  neuer Aufruf ohne Rechtezeile: " + $o.Methode + " " + $o.Vorlage) -ForegroundColor Red
      $script:Bericht.Add(("-", $o.Methode, $o.Vorlage, "-", "-", "-", "FEHL", "neuer Aufruf ohne Rechtezeile") -join ";")
    }
  }
  if ($script:Ops.Count -gt 0 -and $neu -eq 0 -and $ohneAufruf -eq 0) {
    Write-Host ("OK    " + $script:Ops.Count + " Aufrufe, alle mit Rechtezeile; jede Zeile passt zu einem Aufruf") -ForegroundColor Green
  }

  Schritt "7/7 Rechtetabelle"
  if ($Filter) { Write-Host ("nur Zeilen mit '" + $Filter + "'") -ForegroundColor Yellow }
  foreach ($zeile in $Tabelle) {
    if ($Filter -and -not (($zeile.Methode + " " + $zeile.Pfad) -like ("*" + $Filter + "*"))) { continue }
    $pfad = $zeile.Pfad.Replace("{heute}", $Heute).Replace("{schuljahr}", [Uri]::EscapeDataString($Schuljahr))
    $koerper = $null
    if ($zeile.Koerper -eq "kaputt") { $koerper = $KaputtKoerper } elseif ($zeile.Koerper.Length -gt 0) { $koerper = $zeile.Koerper }
    $fehler = New-Object System.Collections.Generic.List[string]
    $geprueft = 0
    foreach ($z in $Zugaenge) {
      $w = [string]$zeile.Werte[$z]
      $soll = $w
      if ($soll.EndsWith("E")) { $soll = $soll.Substring(0, $soll.Length - 1) }   # nur Entwicklung: TS-1 laeuft in der Entwicklung
      if ($soll -eq "-") {
        $script:nicht++
        $script:Bericht.Add(($zeile.Nr, $zeile.Methode, $zeile.Pfad, $z, $w, "-", "nicht ausgefuehrt", "") -join ";")
        continue
      }
      $r = Anfrage $zeile.Methode $pfad $koerper (KopfFuer $z)
      $ist = IstText $r
      $geprueft++
      if (Bewerten $soll $r) {
        $script:ok++
        $script:Bericht.Add(($zeile.Nr, $zeile.Methode, $zeile.Pfad, $z, $w, $ist, "OK", "") -join ";")
      } else {
        $script:fehl++
        $auszug = Kuerzen $r.Text 200
        if (-not $auszug -and $r.Laenge -gt 0) { $auszug = "(" + $r.Laenge + " Bytes " + $r.Typ + ")" }
        $fehler.Add("      " + $z + ": Soll " + $w + ", Ist " + $ist + $(if ($auszug) { " - " + $auszug } else { "" }))
        $script:Bericht.Add(($zeile.Nr, $zeile.Methode, $zeile.Pfad, $z, $w, $ist, "FEHL", $auszug) -join ";")
      }
    }
    $kennung = $zeile.Methode.PadRight(7) + $zeile.Pfad
    if ($fehler.Count -eq 0) {
      Write-Host ("OK    " + $kennung + "  (" + $geprueft + ")") -ForegroundColor Green
    } else {
      Write-Host ("FEHL  " + $kennung + "  (Zeile " + $zeile.Nr + ")") -ForegroundColor Red
      foreach ($f in $fehler) { Write-Host $f -ForegroundColor Red }
    }
  }

  Schritt "PB-1a gegen die Wegwerf-API"
  $script:pb1a = $false
  try {
    $global:LASTEXITCODE = 0
    & $Pb1aDatei -Erwartet Entwicklung -Adresse $Adresse -PushKey $Schluessel
    $script:pb1a = ($LASTEXITCODE -eq 0)
  } catch {
    Write-Host ("PB-1a abgebrochen: " + (Innerste $_.Exception)) -ForegroundColor Red
  }
  if (-not $script:pb1a) { $script:fehl++ }
} catch {
  $script:abbruch = Innerste $_.Exception
  Write-Host ""
  Write-Host ("ABBRUCH: " + $script:abbruch) -ForegroundColor Red
  if ($null -ne $script:proc -and $script:proc.HasExited) { LogZeigen }
} finally {
  if ($Offenlassen -and $null -ne $script:proc -and -not $script:proc.HasExited) {
    Set-Content -Path (Join-Path $Basis "pushkey.txt") -Value $Schluessel -Encoding ASCII
    Write-Host ""
    Write-Host ("Die Wegwerf-API laeuft weiter: " + $Adresse + " (Prozess " + $script:proc.Id + "), Push-Schluessel in " + (Join-Path $Basis "pushkey.txt")) -ForegroundColor Yellow
    Write-Host ("Beenden: Stop-Process -Id " + $script:proc.Id) -ForegroundColor Yellow
  } else {
    ApiBeenden
    if (Test-Path (Join-Path $Basis "pushkey.txt")) { Remove-Item -Path (Join-Path $Basis "pushkey.txt") -Force -ErrorAction SilentlyContinue }
  }
  $client.Dispose()
}

# ---------------------------------------------------------------------
#  Bericht und Ergebnis
# ---------------------------------------------------------------------
$dauer = (Get-Date) - $StartZeit
$berichtDatei = Join-Path $Basis ("bericht_" + $StartZeit.ToString("yyyy-MM-dd_HHmm") + ".csv")
if (Test-Path $Basis) {
  if ($script:abbruch) { $script:Bericht.Add(("-", "-", "-", "-", "-", "-", "ABBRUCH", (Kuerzen $script:abbruch 300)) -join ";") }
  [IO.File]::WriteAllLines($berichtDatei, $script:Bericht.ToArray(), (New-Object System.Text.UTF8Encoding($false)))
}
Write-Host ""
$farbe = "Green"
if ($script:fehl -gt 0 -or $script:abbruch) { $farbe = "Red" }
if ($script:abbruch) {
  Write-Host ("TS-1: ABGEBROCHEN nach " + $script:ok + " OK, " + $script:fehl + " FEHL") -ForegroundColor $farbe
} else {
  Write-Host ("TS-1: " + $script:ok + " OK, " + $script:fehl + " FEHL (" + $script:nicht + " nicht ausgefuehrt; " + $Tabelle.Count + " Zeilen, " + $script:Ops.Count + " Aufrufe; PB-1a " + $(if ($script:pb1a) { "OK" } else { "FEHL" }) + ")") -ForegroundColor $farbe
}
Write-Host ("Bericht: " + $berichtDatei + " - Dauer " + [math]::Floor($dauer.TotalMinutes) + ":" + $dauer.Seconds.ToString("00") + " min")
if ($script:fehl -gt 0 -or $script:abbruch) { exit 1 }
exit 0
