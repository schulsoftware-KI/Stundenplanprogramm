# =====================================================================
#  Stundenplan – lokaler Testserver für Windows (LT, Entscheidungen 437, 439–441)
#
#  Wird von „Testserver starten.cmd“ aufgerufen. Läuft mit Windows PowerShell 5.1 und PowerShell 7, ohne Installation:
#  Das Programm im Ordner app ist self-contained (win-x64) und bringt .NET mit.
#
#  Erster Start (Ordner daten fehlt):
#    - daten\einstellungen.json mit zufälligen Schlüsseln (Jwt:Key, Api:PushKey), Kennzeichen „lokaler Test“, Probebetrieb,
#      SQLite; DefaultSchuljahr und Klassenbuch-Daten leer (die App rechnet sie nach dem Datum bzw. dem Kalender)
#    - daten\push-schluessel.txt (für das Desktop-Programm: „Server verbinden“)
#    - Admin-Konto „admin“ mit Startpasswort (Befehl admin-anlegen) – das Startpasswort steht nur im Fenster
#  Jeder Start: API im Modus Production, nur http://localhost:5080 (auf diesem Rechner). Betriebsart, Kennzeichen, Datenbank und
#  Adresse setzt dieses Skript bei jedem Start über die Umgebung bzw. die Befehlszeile – eine geänderte Einstellungsdatei hebt
#  sie nicht auf. Ohne Probebetrieb, mit PostgreSQL oder mit einer Adresse außerhalb dieses Rechners startet die API ohnehin
#  nicht (Startprüfung).
#  Beenden: Strg+C bzw. Fenster schließen. Neu beginnen: Testserver beenden, Ordner Server\daten löschen, neu starten.
#
#  Schalter:
#    -NeuesAdminPasswort  neues Startpasswort für „admin“ (läuft der Testserver schon, nur das; sonst danach starten)
#    -KeinBrowser         den Browser nicht öffnen
#    -Port <zahl>         anderer Port als 5080 (z. B. wenn 5080 belegt ist)
# =====================================================================
param(
  [switch]$NeuesAdminPasswort,
  [switch]$KeinBrowser,
  [int]$Port = 5080
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }

$Adresse = "http://localhost:" + $Port
$Hier = $PSScriptRoot                                  # ...\Server
$App = Join-Path $Hier "app"
$Exe = Join-Path $App "VertretungApi.exe"
$Daten = Join-Path $Hier "daten"
$Datei = Join-Path $Daten "einstellungen.json"
$Db = Join-Path $Daten "vertretung.db"
$PushDatei = Join-Path $Daten "push-schluessel.txt"
$Utf8 = New-Object System.Text.UTF8Encoding($false)

function Zeile([string]$text, [string]$farbe = "") {
  if ($farbe) { Write-Host $text -ForegroundColor $farbe } else { Write-Host $text }
}

function Kasten([string[]]$zeilen, [string]$farbe) {
  $strich = "=" * 78
  Zeile ""
  Zeile $strich $farbe
  foreach ($z in $zeilen) { Zeile (" " + $z) $farbe }
  Zeile $strich $farbe
  Zeile ""
}

function Abbruch([string]$text) {
  Kasten @("Der Testserver startet nicht:", $text) "Red"
  exit 1
}

# Zufällige Zeichen (hex) aus dem Zufallsgenerator von Windows
function Zufall([int]$bytes) {
  $b = New-Object byte[] $bytes
  $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
  try { $rng.GetBytes($b) } finally { $rng.Dispose() }
  return (-join ($b | ForEach-Object { $_.ToString("x2") }))
}

# Läuft schon ein Testserver unter dieser Adresse? (ohne Proxy, 2 Sekunden)
function Laeuft() {
  try {
    $req = [System.Net.HttpWebRequest]::Create($Adresse + "/api/gesundheit")
    $req.Proxy = $null
    $req.Timeout = 2000
    $resp = $req.GetResponse()
    $ok = ([int]$resp.StatusCode -eq 200)
    $resp.Close()
    return $ok
  } catch {
    return $false
  }
}

# Ist der Port auf diesem Rechner schon belegt (anderes Programm)?
function PortBelegt() {
  $l = $null
  try {
    $l = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, $Port)
    $l.Start()
    return $false
  } catch {
    return $true
  } finally {
    if ($null -ne $l) { try { $l.Stop() } catch { } }
  }
}

# Admin-Konto „admin“ anlegen bzw. neues Startpasswort – Rückgabe: das Startpasswort. Scheitert es beim ersten Start, wird
# die neue Einstellungsdatei wieder entfernt (der nächste Start richtet dann alles neu ein).
function AdminAnlegen([bool]$ersterStart) {
  # Windows PowerShell 5.1: Meldungen auf stderr wären mit „Stop“ ein Abbruch – hier nur sammeln
  $alt = $ErrorActionPreference
  $ErrorActionPreference = "Continue"
  try {
    $ausgabe = & $Exe admin-anlegen admin 2>&1 | Out-String
    $rueck = $LASTEXITCODE
  } finally {
    $ErrorActionPreference = $alt
  }
  $m = [regex]::Match($ausgabe, 'Startpasswort \(wird nur jetzt angezeigt\):\s*(\S+)')
  if ($rueck -ne 0 -or -not $m.Success) {
    Zeile $ausgabe
    if ($ersterStart) {
      foreach ($d in @($Datei, $PushDatei)) { if (Test-Path $d) { Remove-Item -Path $d -Force -ErrorAction SilentlyContinue } }
    }
    Abbruch ("Das Admin-Konto ließ sich nicht anlegen (Rückgabe " + $rueck + ") – Meldungen siehe oben.")
  }
  return $m.Groups[1].Value
}

Zeile ""
Zeile "Stundenplan – lokaler Testserver (nur auf diesem Rechner, nur Testdaten)" "Cyan"

if (-not (Test-Path $Exe)) {
  Abbruch ("Das Programm fehlt (" + $Exe + "). Bitte die Zip-Datei noch einmal vollständig entpacken (Rechtsklick → 'Alle extrahieren…').")
}
if ($Port -lt 1024 -or $Port -gt 65535) { Abbruch "Der Port muss zwischen 1024 und 65535 liegen." }

# Einstellungen aus der Umgebung dieses Fensters (z. B. von einer Entwicklungsumgebung) gelten für den Testserver nicht.
foreach ($e in @(Get-ChildItem Env:)) {
  $n = [string]$e.Name
  if ($n -match '^[A-Za-z][A-Za-z0-9]*__' -or $n -like "ASPNETCORE_*" -or $n -eq "DOTNET_ENVIRONMENT" -or $n -eq "DOTNET_URLS" -or
      $n -eq "DOTNET_HTTP_PORTS" -or $n -eq "DOTNET_HTTPS_PORTS" -or $n -eq "VERTRETUNG_EINSTELLUNGEN") {
    [Environment]::SetEnvironmentVariable($n, $null, "Process")
  }
}

$laeuftSchon = Laeuft
if ($laeuftSchon -and -not $NeuesAdminPasswort) {
  Kasten @("Der Testserver läuft schon (anderes Fenster).", ("Im Browser öffnen: " + $Adresse),
    "Beenden: im Fenster des Testservers Strg+C drücken bzw. das Fenster schließen.") "Yellow"
  if (-not $KeinBrowser) { try { Start-Process $Adresse } catch { } }
  exit 0
}
if (-not $laeuftSchon -and (PortBelegt)) {
  Abbruch ("Port " + $Port + " ist schon belegt – ein anderes Programm nutzt ihn (z. B. eine laufende Entwicklungs-API). Das " +
    "Programm beenden oder den Testserver mit anderem Port starten: 'Testserver starten.cmd' -Port 5090.")
}

# --- Umgebung für die API (jeder Start) ---
$env:ASPNETCORE_ENVIRONMENT = "Production"
$env:VERTRETUNG_EINSTELLUNGEN = $Datei
$env:Betrieb__LokalerTest = "true"
$env:Betrieb__Probebetrieb = "true"
$env:Betrieb__HttpsErzwingen = "false"
$env:Database__Provider = "Sqlite"
$env:ConnectionStrings__Sqlite = "Data Source=" + $Db

$erster = -not (Test-Path $Datei)
$startpasswort = ""
$push = ""

Push-Location $App
try {
  if ($erster) {
    Zeile "Erster Start: Einstellungen und Schlüssel werden angelegt ..."
    if (-not (Test-Path $Daten)) { [void](New-Item -ItemType Directory -Path $Daten) }
    $jwt = Zufall 48
    $push = Zufall 24
    $json = @"
{
  "_hinweis": "Lokaler Testserver (Stundenplan-Testserver.zip) - beim ersten Start erzeugt. Nur Testdaten. Neu beginnen: Testserver beenden, Ordner daten loeschen.",
  "Betrieb": {
    "LokalerTest": true,
    "Probebetrieb": true,
    "HttpsErzwingen": false,
    "Zeitzone": "Europe/Berlin"
  },
  "Database": {
    "Provider": "Sqlite",
    "SchemaNachruesten": true
  },
  "Jwt": {
    "Key": "$jwt"
  },
  "Api": {
    "PushKey": "$push"
  },
  "AllowedHosts": "localhost;127.0.0.1;[::1]",
  "DefaultSchuljahr": "",
  "Klassenbuch": {
    "ErfassungAb": "",
    "ThemaAb": "",
    "HalbjahrAb": ""
  },
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.AspNetCore": "Warning",
      "Microsoft.EntityFrameworkCore": "Warning"
    }
  }
}
"@
    [IO.File]::WriteAllText($Datei, $json.Replace("`r`n", "`n").Replace("`n", "`r`n"), $Utf8)
    [IO.File]::WriteAllText($PushDatei, $push + "`r`n", $Utf8)
    $startpasswort = AdminAnlegen $true
  } elseif ($NeuesAdminPasswort) {
    $startpasswort = AdminAnlegen $false
  }
  if (Test-Path $PushDatei) { $push = ([IO.File]::ReadAllText($PushDatei, $Utf8)).Trim() }

  # Version und Zweig für die Seite „Betrieb“ (Datei „zweig“ neben der Einstellungsdatei)
  $zweigQuelle = Join-Path $Hier "ZWEIG"
  if (Test-Path $zweigQuelle) { Copy-Item -Path $zweigQuelle -Destination (Join-Path $Daten "zweig") -Force }

  $info = New-Object System.Collections.Generic.List[string]
  if ($startpasswort) {
    $info.Add("Anmelden im Browser: " + $Adresse)
    $info.Add("  Benutzername:  admin")
    $info.Add("  Startpasswort: " + $startpasswort + "   (nur jetzt sichtbar - gleich ein eigenes festlegen)")
    $info.Add("")
  } else {
    $info.Add("Im Browser: " + $Adresse + "   (Konto admin; Passwort vergessen: 'Admin-Passwort neu.cmd')")
  }
  if ($push) {
    $info.Add("Push-Schlüssel für das Desktop-Programm ('Server verbinden', Adresse " + $Adresse + "):")
    $info.Add("  " + $push)
    $info.Add("  (steht auch in " + $PushDatei + ")")
  }
  if ($laeuftSchon) {
    $info.Add("")
    $info.Add("Der Testserver läuft schon in einem anderen Fenster – dort geht es weiter.")
    Kasten $info.ToArray() "Green"
    exit 0
  }
  $info.Add("")
  $info.Add("Nur auf diesem Rechner erreichbar, nur Testdaten. Beenden: Strg+C bzw. dieses Fenster schließen.")
  Kasten $info.ToArray() "Green"

  # Browser öffnen, sobald der Testserver antwortet (im Hintergrund, höchstens eine Minute)
  if (-not $KeinBrowser) {
    try {
      $null = Start-Job -ArgumentList $Adresse -ScriptBlock {
        param($u)
        for ($i = 0; $i -lt 60; $i++) {
          try {
            $req = [System.Net.HttpWebRequest]::Create($u + "/api/gesundheit")
            $req.Proxy = $null
            $req.Timeout = 2000
            $resp = $req.GetResponse()
            $resp.Close()
            Start-Process $u
            return
          } catch { Start-Sleep -Seconds 1 }
        }
      }
    } catch {
      Zeile ("Bitte im Browser öffnen: " + $Adresse) "Yellow"
    }
  }

  & $Exe --urls $Adresse
  $rueck = $LASTEXITCODE
  if ($rueck -eq 78) {
    Kasten @("Die Startprüfung hat den Start abgelehnt – Meldung siehe oben.",
      "Neu beginnen: dieses Fenster schließen, den Ordner Server\daten löschen und neu starten.") "Red"
  }
  exit $rueck
} finally {
  Pop-Location
}
