# =====================================================================
#  EB-1a: Pruefungen im Produktionstest (Echtbetrieb) - nur gegen localhost, nur mit erfundenen Namen
#  Laeuft mit Windows PowerShell 5.1 und PowerShell 7 (HttpClient - 4xx werfen keine Ausnahme). Nur ASCII.
#
#  Prueft ueber die Desktop-Schnittstelle. Push-Schluessel: Wegwerf-Schluessel aus -SchluesselDatei (Standard
#  C:\Vertretung\eb1_wegwerf.txt, dieselbe Datei setzt die API ueber $env:Api__PushKey), sonst verdeckt abgefragt; nie angezeigt:
#    -Teil probe    (Probebetrieb) legt Probedaten an wie der Desktop: Kalender und Grundplan "TS-Plan" aus TS_daten.json,
#       Pseudo-Import von drei erfundenen Schuelern (mit "volljaehrig ab"), einen leeren Vertretungstag; echte Vorschau ->
#       Sperre "Umgebung"; SchILD-Status ohne Umstellung.
#    -Teil vorher   (Echtbetrieb, echte Daten noch NICHT freigegeben)
#       SchILD-Status meldet umstellungOffen; Pseudo-Vorschau -> Sperre "Umgebung"; echte Vorschau -> Sperre "Freigabe"
#       ohne Zeilen; ein (leerer) Vertretungstag am naechsten Samstag wird angenommen (Vertretungen sind nicht gesperrt).
#    -Teil nachher  (Echtbetrieb, echte Daten freigegeben, Probedaten entfernt)
#       Kalender und Grundplan "TS-Plan" aus TS_daten.json hochladen; echte Vorschau mit drei erfundenen Schuelern (einer ohne
#       "volljaehrig ab") -> keine Sperre, Hinweis "fehlt"; Import; zweite Vorschau mit geaendertem "volljaehrig ab" -> Zeile
#       "Status/Jahrgang geaendert" mit "volljaehrig ab geaendert", Hinweis "erstmals" fuer den dritten.
#  Danach stehen in der Datenbank drei "echte" Testschueler - der Produktionstest endet deshalb mit der Ruecksicherung.
#
#  EB-1a-N (B1, B3, Entscheidung 399): Mit -Admin <name> fragt das Skript Passwort und Code dieses Admins verdeckt ab (nie
#  angezeigt, nie gespeichert) und prueft zusaetzlich Punkt 1 der Checkliste ("Probedaten entfernt") ueber api/betrieb/status
#  und api/betrieb/probedaten/zaehlen: Knopf und "moeglich" nur im Echtbetrieb ohne echte Daten vor der Freigabe; Text ohne
#  "1 Datensaetze". probe: kein Knopf; vorher: Knopf da; nachher: vor dem Import kein Knopf (freigegeben), nach dem Import
#  kein Knopf (echte Daten). Ohne -Admin entfallen diese Pruefungen.
#
#  Aufruf (Terminal 2, Ordner z64, API laeuft im Produktionstest in Terminal 1):
#    powershell -ExecutionPolicy Bypass -File .\pruefungen\api\EB-1.ps1 -Teil probe
#    powershell -ExecutionPolicy Bypass -File .\pruefungen\api\EB-1.ps1 -Teil vorher
#    powershell -ExecutionPolicy Bypass -File .\pruefungen\api\EB-1.ps1 -Teil nachher
#  -Adresse         Standard http://localhost:5080 (nur localhost, 127.0.0.1 oder ::1)
#  -SchluesselDatei Standard C:\Vertretung\eb1_wegwerf.txt
#  -Admin           (EB-1a-N) Benutzername eines Admins fuer die Pruefung von Punkt 1, z. B. -Admin admin
# =====================================================================
param(
  [ValidateSet("probe", "vorher", "nachher")][string]$Teil = "vorher",
  [string]$Adresse = "http://localhost:5080",
  [string]$SchluesselDatei = "C:\Vertretung\eb1_wegwerf.txt",
  [string]$Admin = ""
)

$ErrorActionPreference = "Stop"
$uri = [Uri]$Adresse
if (@("localhost", "127.0.0.1", "[::1]", "::1") -notcontains $uri.Host) {
  Write-Host ("EB-1.ps1 laeuft nur gegen localhost (nicht " + $uri.Host + ").") -ForegroundColor Red
  exit 1
}

Add-Type -AssemblyName System.Net.Http
$client = New-Object System.Net.Http.HttpClient
$client.Timeout = [TimeSpan]::FromSeconds(120)
$script:ok = 0
$script:fehl = 0

function Pruefe([string]$name, [bool]$bedingung, [string]$info = "") {
  if ($bedingung) { $script:ok++; Write-Host ("OK    " + $name) -ForegroundColor Green }
  else { $script:fehl++; Write-Host ("FEHL  " + $name + $(if ($info) { " - " + $info } else { "" })) -ForegroundColor Red }
}

# JSON-Wert schreiben (Texte mit Escape, Zahlen, true/false, null)
function J($w) {
  if ($null -eq $w) { return "null" }
  if ($w -is [bool]) { if ($w) { return "true" } else { return "false" } }
  if ($w -is [int] -or $w -is [long]) { return [string]$w }
  $sb = New-Object System.Text.StringBuilder
  [void]$sb.Append('"')
  foreach ($c in ([string]$w).ToCharArray()) {
    $n = [int]$c
    if ($n -eq 34) { [void]$sb.Append('\"') }
    elseif ($n -eq 92) { [void]$sb.Append('\\') }
    elseif ($n -lt 32 -or $n -gt 126) { [void]$sb.Append(('\u{0:x4}' -f $n)) }
    else { [void]$sb.Append($c) }
  }
  [void]$sb.Append('"')
  return $sb.ToString()
}

function Tag($w) {
  if ($w -is [datetime]) { return $w.ToString("yyyy-MM-dd", [Globalization.CultureInfo]::InvariantCulture) }
  return [string]$w
}

function Kurz([string]$t) {
  if ($null -eq $t) { return "" }
  $t = $t -replace "[\r\n]+", " "
  if ($t.Length -gt 300) { return $t.Substring(0, 300) + " ..." }
  return $t
}

function Anfrage([string]$methode, [string]$pfad, $body = $null) {
  # $body bewusst ohne [string]: sonst wird $null zu "" und GET bekaeme einen Koerper
  $req = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::new($methode), ($Adresse.TrimEnd("/") + "/" + $pfad))
  [void]$req.Headers.TryAddWithoutValidation("X-Api-Key", $script:Schluessel)
  if ($null -ne $body) { $req.Content = New-Object System.Net.Http.StringContent($body, [Text.Encoding]::UTF8, "application/json") }
  $antwort = $client.SendAsync($req).Result
  $text = $antwort.Content.ReadAsStringAsync().Result
  $json = $null
  try { if ($text) { $json = $text | ConvertFrom-Json } } catch { $json = $null }
  return [pscustomobject]@{ Status = [int]$antwort.StatusCode; Text = $text; Json = $json }
}

# EB-1a-N: Anfrage mit dem Token des Admins (ohne Push-Schluessel)
function AdminAnfrage([string]$methode, [string]$pfad, $body = $null) {
  $req = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::new($methode), ($Adresse.TrimEnd("/") + "/" + $pfad))
  if ($script:AdminToken) { [void]$req.Headers.TryAddWithoutValidation("Authorization", ("Bearer " + $script:AdminToken)) }
  if ($null -ne $body) { $req.Content = New-Object System.Net.Http.StringContent($body, [Text.Encoding]::UTF8, "application/json") }
  $antwort = $client.SendAsync($req).Result
  $text = $antwort.Content.ReadAsStringAsync().Result
  $json = $null
  try { if ($text) { $json = $text | ConvertFrom-Json } } catch { $json = $null }
  return [pscustomobject]@{ Status = [int]$antwort.StatusCode; Text = $text; Json = $json }
}

function Verdeckt([string]$frage) {
  $sicher = Read-Host -AsSecureString $frage
  return [Net.NetworkCredential]::new("", $sicher).Password
}

# EB-1a-N: Admin anmelden - Passwort und (bei zweitem Faktor) Code verdeckt; $true = Token da
function AdminAnmelden() {
  $script:AdminToken = ""
  $pw = Verdeckt ("Passwort von " + $Admin + " (wird nicht angezeigt)")
  $r = AdminAnfrage "POST" "api/auth/login" ('{"benutzername":' + (J $Admin) + ',"passwort":' + (J $pw) + '}')
  $pw = $null
  if ($r.Status -ne 200 -or $null -eq $r.Json) {
    Write-Host ("Anmeldung " + $Admin + ": HTTP " + $r.Status + " " + (Kurz $r.Text)) -ForegroundColor Red
    return $false
  }
  if ($r.Json.codeNoetig) {
    $code = Verdeckt ("Code aus der Authenticator-App fuer " + $Admin + " (wird nicht angezeigt)")
    $r = AdminAnfrage "POST" "api/auth/login/code" ('{"vorgang":' + (J ([string]$r.Json.vorgang)) + ',"code":' + (J $code) + '}')
    $code = $null
    if ($r.Status -ne 200 -or $null -eq $r.Json) {
      Write-Host ("Code fuer " + $Admin + ": HTTP " + $r.Status + " " + (Kurz $r.Text)) -ForegroundColor Red
      return $false
    }
  }
  if (-not $r.Json.token) { Write-Host ("Anmeldung " + $Admin + ": kein Token in der Antwort.") -ForegroundColor Red; return $false }
  $script:AdminToken = [string]$r.Json.token
  return $true
}

# EB-1a-N (B1, B3, 399): Punkt 1 der Checkliste und "Probedaten zaehlen" pruefen.
#   $knopf = erwarteter Knopf bzw. "moeglich"; $textTeil / $grundTeil = Teil des Punkttexts bzw. des Grunds (leer = egal)
function Punkt1Pruefen([string]$name, [bool]$knopf, [string]$textTeil, [string]$grundTeil) {
  $r = AdminAnfrage "GET" "api/betrieb/status"
  $p = $null
  if ($r.Status -eq 200 -and $null -ne $r.Json -and $null -ne $r.Json.umstellung) {
    foreach ($x in @($r.Json.umstellung.punkte)) { if ([string]$x.id -eq "probedaten") { $p = $x } }
  }
  if ($null -eq $p) { Pruefe ($name + ": Punkt 1 lesbar") $false ("api/betrieb/status: HTTP " + $r.Status); return }
  $t = [string]$p.text
  $soll = "weg"
  if ($knopf) { $soll = "da" }
  Pruefe ($name + ": Knopf 'Probedaten entfernen' " + $soll) ($p.knopfMoeglich -eq $knopf) ("knopfMoeglich " + $p.knopfMoeglich + ", Text: " + (Kurz $t))
  if ($textTeil) { Pruefe ($name + ": Text nennt '" + $textTeil + "'") ($t -like ("*" + $textTeil + "*")) ("Text: " + (Kurz $t)) }
  Pruefe ($name + ": Text ohne '1 Datensaetze' (B3)") (-not ($t -match ("(^|[^0-9])1 Datens" + $ae + "tze"))) ("Text: " + (Kurz $t))
  $z = AdminAnfrage "POST" "api/betrieb/probedaten/zaehlen" $null
  $moeglich = $null
  $grund = ""
  if ($null -ne $z.Json) { $moeglich = $z.Json.moeglich; $grund = [string]$z.Json.grund }
  Pruefe ($name + ": probedaten/zaehlen moeglich = " + $knopf) ($z.Status -eq 200 -and $moeglich -eq $knopf) ("HTTP " + $z.Status + ", moeglich " + $moeglich + ", Grund: " + (Kurz $grund))
  if ($grundTeil) { Pruefe ($name + ": Grund nennt '" + $grundTeil + "'") ($grund -like ("*" + $grundTeil + "*")) ("Grund: " + (Kurz $grund)) }
}

function SperrenArten($o) {
  $arten = New-Object System.Collections.Generic.List[string]
  if ($null -ne $o -and $null -ne $o.sperren) { foreach ($s in @($o.sperren)) { $arten.Add([string]$s.art) } }
  return , $arten
}

function HinweisMit($o, [string]$text) {
  if ($null -eq $o -or $null -eq $o.hinweise) { return $false }
  foreach ($h in @($o.hinweise)) { if ([string]$h -like ("*" + $text + "*")) { return $true } }
  return $false
}

# Nutzlast einer Vorschau (pseudo = $true/$false); $schueler = Liste von @(extId, nachname, vorname, stufe, klasse, kurs, volljaehrigAb)
function Nutzlast([bool]$pseudo, $schueler, [string]$vorschau) {
  $zeilen = New-Object System.Collections.Generic.List[string]
  foreach ($s in $schueler) {
    $kurse = "[]"
    if ($s[5]) { $kurse = "[" + (J $s[5]) + "]" }
    $klasse = "null"
    if ($s[4]) { $klasse = J $s[4] }
    $v = ""
    if ($s[6]) { $v = ',"volljaehrigAb":' + (J $s[6]) }
    $zeilen.Add('{"extId":' + (J $s[0]) + ',"nachname":' + (J $s[1]) + ',"vorname":' + (J $s[2]) + ',"stufe":' + (J $s[3]) +
      ',"klasse":' + $klasse + ',"status":2,"kurse":' + $kurse + $v + '}')
  }
  $probe = "true"
  $vs = ""
  if ($vorschau) { $probe = "false"; $vs = ',"vorschau":' + (J $vorschau) + ',"abgaenge":[]' }
  return ('{"probelauf":' + $probe + $vs + ',"akteur":"EB-1.ps1","schuljahr":' + (J $script:Schuljahr) + ',"abschnitt":1,"giltAb":' +
    (J $script:Heute) + ',"pseudo":' + (J $pseudo) + ',"plan":"TS-Plan","kennung":"EB1A-0001","planSchluessel":["05A","07A","DL1_Q1_L2"],' +
    '"schueler":[' + ($zeilen -join ",") + ']}')
}

# Kalender und Grundplan "TS-Plan" wie der Desktop (TS_daten.json, wie TS.ps1)
function GrundplanHochladen() {
  $WTag = @{ "montag" = 1; "dienstag" = 2; "mittwoch" = 3; "donnerstag" = 4; "freitag" = 5; "samstag" = 6; "sonntag" = 7 }
  $rt = New-Object System.Collections.Generic.List[string]
  foreach ($x in @($daten.kalender.rasterTage)) { $rt.Add((J ([string]$x))) }
  $fz = New-Object System.Collections.Generic.List[string]
  foreach ($f in @($daten.kalender.freieZeiten)) {
    $fz.Add('{"typ":' + (J ([string]$f.typ)) + ',"von":' + (J (Tag $f.von)) + ',"bis":' + (J (Tag $f.bis)) +
      ',"bezeichnung":' + (J ([string]$f.bezeichnung)) + ',"klassen":""}')
  }
  $kalender = '{"start":' + (J (Tag $daten.kalender.start)) + ',"ende":' + (J (Tag $daten.kalender.ende)) +
    ',"rasterTage":[' + ($rt -join ",") + '],"freieZeiten":[' + ($fz -join ",") + ']}'
  $slots = New-Object System.Collections.Generic.List[string]
  foreach ($s in @($daten.grundplan.stunden)) {
    $idx = $WTag[([string]$s.tag).ToLowerInvariant()]
    $kurs = [string]$s.kurs
    $klasse = [string]$s.klasse
    if ($kurs) { $typ = "Kurs"; $gruppe = $kurs; $sg = $kurs } else { $typ = "Klasse"; $gruppe = $klasse; $sg = $null }
    $slots.Add('{"wTag":' + (J ([string]$s.tag)) + ',"wTagIndex":' + $idx + ',"stunde":' + (J ([int]$s.stunde)) + ',"uNr":' + (J ([int]$s.unr)) +
      ',"lehrer":' + (J ([string]$s.lehrer)) + ',"fach":' + (J ([string]$s.fach)) + ',"fachraum":null,"stammraum":null' +
      ',"lerngruppeTyp":' + (J $typ) + ',"lerngruppeKey":' + (J $gruppe) + ',"klasse":' + (J $klasse) +
      ',"schuelergruppe":' + (J $sg) + ',"art":"Unterricht"}')
  }
  $grundplan = '{"schuljahr":' + (J $script:Schuljahr) + ',"gueltigAb":' + (J (Tag $daten.grundplan.gueltigAb)) +
    ',"bezeichnung":' + (J ([string]$daten.grundplan.bezeichnung)) + ',"kalender":' + $kalender + ',"slots":[' + ($slots -join ",") + ']}'
  return (Anfrage "POST" "api/grundplan/push" $grundplan)
}

# Push-Schluessel: Wegwerf-Schluessel aus -SchluesselDatei (wie PB-2 Teil D), sonst $env:Api__PushKey, sonst verdeckt abfragen
$script:Schluessel = ""
if ($SchluesselDatei -and (Test-Path $SchluesselDatei)) {
  $script:Schluessel = ([string](Get-Content -Path $SchluesselDatei -Raw)).Trim()
  if ($script:Schluessel) { Write-Host ("Push-Schluessel aus " + $SchluesselDatei + " (nicht angezeigt).") }
}
if (-not $script:Schluessel -and $env:Api__PushKey) { $script:Schluessel = $env:Api__PushKey }
if (-not $script:Schluessel) {
  $sicher = Read-Host -AsSecureString "Push-Schluessel der laufenden API (Api:PushKey, wird nicht angezeigt)"
  $script:Schluessel = [Net.NetworkCredential]::new("", $sicher).Password
}
if (-not $script:Schluessel) { Write-Host "Kein Schluessel." -ForegroundColor Red; exit 1 }

$daten = Get-Content -Path (Join-Path $PSScriptRoot "TS_daten.json") -Raw -Encoding UTF8 | ConvertFrom-Json
$script:Schuljahr = [string]$daten.schuljahr
$script:Heute = (Get-Date).ToString("yyyy-MM-dd", [Globalization.CultureInfo]::InvariantCulture)
$ae = [string][char]0xE4
$aenderungText = "vollj" + $ae + "hrig ab ge" + $ae + "ndert"

Write-Host ("EB-1: API " + $Adresse + ", Teil " + $Teil + ", Schuljahr " + $script:Schuljahr + ", heute " + $script:Heute)

# 0. Lebenszeichen und Betriebsart
$r = Anfrage "GET" "api/gesundheit"
Pruefe "0 api/gesundheit -> ok" ($r.Status -eq 200) ("HTTP " + $r.Status)
$st = Anfrage "GET" ("api/schild/status?schuljahr=" + [Uri]::EscapeDataString($script:Schuljahr))
if ($st.Status -ne 200 -or $null -eq $st.Json) {
  Write-Host ("api/schild/status: HTTP " + $st.Status + " " + (Kurz $st.Text) + " - Schluessel richtig? API im Produktionstest?") -ForegroundColor Red
  exit 1
}
$sollArt = "Echtbetrieb"
if ($Teil -eq "probe") { $sollArt = "Probebetrieb" }
if ([string]$st.Json.betrieb -ne $sollArt) {
  Write-Host ("Die API laeuft nicht im " + $sollArt + " (" + $st.Json.betrieb + ") - fuer -Teil " + $Teil + " neu starten.") -ForegroundColor Red
  exit 1
}
Pruefe ("0 Betriebsart " + $sollArt) $true

# EB-1a-N: Admin fuer die Pruefung von Punkt 1 (nur mit -Admin)
$script:AdminToken = ""
$mitAdmin = $false
if ($Admin) {
  $mitAdmin = AdminAnmelden
  Pruefe ("0 Admin " + $Admin + " angemeldet (fuer Punkt 1)") $mitAdmin
} else {
  Write-Host "  (Punkt 1 der Checkliste wird nicht geprueft - dafuer: -Admin <name>)"
}

$schueler = @(
  , @("EB1aTestSchueler0001", "EB1-Test", "Anna", "05", "05A", "", "2034-05-01")
  , @("EB1aTestSchueler0002", "EB1-Test", "Ben", "07", "07A", "", "2032-11-01")
  , @("EB1aTestSchueler0003", "EB1-Test", "Cem", "Q1", "", "DL1_Q1_L2", "")
)

$pseudo = @(
  , @("EB1aPseudoSchueler0001", "EB1-Probe", "Paul", "05", "05A", "", "2034-02-01")
  , @("EB1aPseudoSchueler0002", "EB1-Probe", "Pia", "07", "07A", "", "")
  , @("EB1aPseudoSchueler0003", "EB1-Probe", "Pit", "Q1", "", "DL1_Q1_L2", "2026-10-01")
)

if ($Teil -eq "probe") {
  Pruefe "1 SchILD-Status: umstellungOffen = false (Probebetrieb)" ($st.Json.umstellungOffen -eq $false) ("geliefert: " + $st.Json.umstellungOffen)
  $r = GrundplanHochladen
  Pruefe "2 Kalender und Grundplan TS-Plan hochgeladen" ($r.Status -eq 200) ("HTTP " + $r.Status + " " + (Kurz $r.Text))
  $r = Anfrage "POST" "api/schild/import" (Nutzlast $false $schueler "")
  $arten = SperrenArten $r.Json
  Pruefe "3 echte Vorschau -> Sperre Umgebung" ($r.Status -eq 200 -and $arten -contains "Umgebung") ("HTTP " + $r.Status + " " + (Kurz $r.Text))
  $r = Anfrage "POST" "api/schild/import" (Nutzlast $true $pseudo "")
  $o = $r.Json
  $arten = SperrenArten $o
  Pruefe "4 Pseudo-Vorschau ohne Sperre" ($r.Status -eq 200 -and $arten.Count -eq 0) ("HTTP " + $r.Status + ", Sperren: " + ($arten -join ", ") + " " + (Kurz $r.Text))
  Pruefe "4 kein Hinweis 'fehlt' bei Pseudodaten" (-not (HinweisMit $o "fehlt")) ("Hinweise: " + (Kurz ((@($o.hinweise)) -join " | ")))
  if ($null -ne $o -and $o.vorschau -and $arten.Count -eq 0) {
    $r = Anfrage "POST" "api/schild/import" (Nutzlast $true $pseudo ([string]$o.vorschau))
    Pruefe "5 Pseudo-Import ausgefuehrt (drei Schueler)" ($r.Status -eq 200 -and $null -ne $r.Json -and $r.Json.importiert -eq $true -and [int]$r.Json.zahlen.neu -eq 3) ("HTTP " + $r.Status + " " + (Kurz $r.Text))
  } else {
    Pruefe "5 Pseudo-Import ausgefuehrt (drei Schueler)" $false "keine Vorschau ohne Sperre - Import uebersprungen"
  }
  $d = Get-Date
  while ($d.DayOfWeek -ne [DayOfWeek]::Saturday) { $d = $d.AddDays(1) }
  $sa = $d.ToString("yyyy-MM-dd", [Globalization.CultureInfo]::InvariantCulture)
  $r = Anfrage "POST" "api/plan/push" ('{"schuljahr":' + (J $script:Schuljahr) + ',"datum":' + (J $sa) + ',"eintraege":[]}')
  Pruefe ("6 Vertretungstag " + $sa + " (leer) angenommen") ($r.Status -eq 200) ("HTTP " + $r.Status + " " + (Kurz $r.Text))
  if ($mitAdmin) { Punkt1Pruefen "7 (B1) Probebetrieb" $false "vertretung echtbetrieb" "Probebetrieb" }
} elseif ($Teil -eq "vorher") {
  Pruefe "1 SchILD-Status: umstellungOffen = true" ($st.Json.umstellungOffen -eq $true) ("geliefert: " + $st.Json.umstellungOffen)
  Write-Host ("  offene Punkte der Checkliste: " + $st.Json.offenePunkte)

  $r = Anfrage "POST" "api/schild/import" (Nutzlast $true $schueler "")
  $arten = SperrenArten $r.Json
  Pruefe "2 Pseudo-Vorschau -> Sperre Umgebung" ($r.Status -eq 200 -and $arten -contains "Umgebung") ("HTTP " + $r.Status + " " + (Kurz $r.Text))

  $r = Anfrage "POST" "api/schild/import" (Nutzlast $false $schueler "")
  $arten = SperrenArten $r.Json
  Pruefe "3 echte Vorschau -> Sperre Freigabe" ($r.Status -eq 200 -and $arten -contains "Freigabe") ("HTTP " + $r.Status + " " + (Kurz $r.Text))
  $zeilen = 0
  if ($null -ne $r.Json -and $null -ne $r.Json.schueler) { $zeilen = @($r.Json.schueler).Count }
  Pruefe "3 echte Vorschau ohne Zeilen (keine Namen zurueck)" ($zeilen -eq 0) ("Zeilen: " + $zeilen)
  Pruefe "3 echte Vorschau: nur diese Sperre" ($arten.Count -eq 1) ("Sperren: " + ($arten -join ", "))

  $d = Get-Date
  while ($d.DayOfWeek -ne [DayOfWeek]::Saturday) { $d = $d.AddDays(1) }
  $sa = $d.ToString("yyyy-MM-dd", [Globalization.CultureInfo]::InvariantCulture)
  $r = Anfrage "POST" "api/plan/push" ('{"schuljahr":' + (J $script:Schuljahr) + ',"datum":' + (J $sa) + ',"eintraege":[]}')
  Pruefe ("4 Vertretungstag " + $sa + " (leer) wird angenommen - Vertretungen sind nicht gesperrt") ($r.Status -eq 200) ("HTTP " + $r.Status + " " + (Kurz $r.Text))
  if ($mitAdmin) { Punkt1Pruefen "5 (B1) vor der Freigabe" $true "" "" }
} else {
  Pruefe "1 SchILD-Status: umstellungOffen = false (freigegeben)" ($st.Json.umstellungOffen -eq $false) ("geliefert: " + $st.Json.umstellungOffen)

  # 2. Kalender und Grundplan wie der Desktop (TS_daten.json, wie TS.ps1)
  $r = GrundplanHochladen
  Pruefe "2 Kalender und Grundplan TS-Plan hochgeladen" ($r.Status -eq 200) ("HTTP " + $r.Status + " " + (Kurz $r.Text))
  if ($mitAdmin) { Punkt1Pruefen "2b (399) freigegeben, noch kein Import" $false "freigegeben" "freigegeben" }

  # 3. Echte Vorschau
  $r = Anfrage "POST" "api/schild/import" (Nutzlast $false $schueler "")
  $o = $r.Json
  $arten = SperrenArten $o
  Pruefe "3 echte Vorschau ohne Sperre" ($r.Status -eq 200 -and $arten.Count -eq 0) ("HTTP " + $r.Status + ", Sperren: " + ($arten -join ", ") + " " + (Kurz $r.Text))
  $neu = -1
  if ($null -ne $o -and $null -ne $o.zahlen) { $neu = [int]$o.zahlen.neu }
  Pruefe "3 drei neue Schueler" ($neu -eq 3) ("neu: " + $neu)
  Pruefe "3 Hinweis: bei 1 Schueler fehlt volljaehrig ab" (HinweisMit $o "fehlt") ("Hinweise: " + (Kurz ((@($o.hinweise)) -join " | ")))

  # 4. Import
  if ($null -ne $o -and $o.vorschau -and $arten.Count -eq 0) {
    $r = Anfrage "POST" "api/schild/import" (Nutzlast $false $schueler ([string]$o.vorschau))
    Pruefe "4 Import ausgefuehrt" ($r.Status -eq 200 -and $null -ne $r.Json -and $r.Json.importiert -eq $true) ("HTTP " + $r.Status + " " + (Kurz $r.Text))
  } else {
    Pruefe "4 Import ausgefuehrt" $false "keine Vorschau ohne Sperre - Import uebersprungen"
  }
  if ($mitAdmin) { Punkt1Pruefen "4b (B1) nach dem Import" $false "Inzwischen sind echte Daten da" "echte Daten" }

  # 5. Zweite Vorschau: Anna mit anderem Monat, Cem erstmals mit Feld
  $schueler2 = @(
    , @("EB1aTestSchueler0001", "EB1-Test", "Anna", "05", "05A", "", "2034-06-01")
    , @("EB1aTestSchueler0002", "EB1-Test", "Ben", "07", "07A", "", "2032-11-01")
    , @("EB1aTestSchueler0003", "EB1-Test", "Cem", "Q1", "", "DL1_Q1_L2", "2027-03-01")
  )
  $r = Anfrage "POST" "api/schild/import" (Nutzlast $false $schueler2 "")
  $o = $r.Json
  $arten = SperrenArten $o
  Pruefe "5 zweite Vorschau ohne Sperre" ($r.Status -eq 200 -and $arten.Count -eq 0) ("HTTP " + $r.Status + ", Sperren: " + ($arten -join ", "))
  $sg = -1
  if ($null -ne $o -and $null -ne $o.zahlen) { $sg = [int]$o.zahlen.statusGeaendert }
  Pruefe "5 genau ein Schueler mit geaendertem Status (volljaehrig ab)" ($sg -eq 1) ("statusGeaendert: " + $sg)
  $zeile = $null
  if ($null -ne $o -and $null -ne $o.schueler) { foreach ($z in @($o.schueler)) { if ([string]$z.kategorie -eq "statusGeaendert") { $zeile = $z } } }
  Pruefe "5 Zeile 'volljaehrig ab geaendert' ohne Datum" ($null -ne $zeile -and [string]$zeile.aenderung -eq $aenderungText) ("Zeile: " + $(if ($null -ne $zeile) { [string]$zeile.aenderung } else { "keine" }))
  Pruefe "5 Hinweis: bei 1 Schueler erstmals uebernommen" (HinweisMit $o "erstmals") ("Hinweise: " + (Kurz ((@($o.hinweise)) -join " | ")))
  Write-Host "  (Die zweite Vorschau wird nicht importiert.)"
}

Write-Host ""
$farbe = "Green"
if ($script:fehl -gt 0) { $farbe = "Red" }
Write-Host ("EB-1 (" + $Teil + "): " + $script:ok + " OK, " + $script:fehl + " FEHL") -ForegroundColor $farbe
$client.Dispose()
if ($script:fehl -gt 0) { exit 1 }
exit 0
