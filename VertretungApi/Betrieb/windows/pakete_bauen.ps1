# =====================================================================
#  Windows-Pakete bauen (Entscheidungen 433 Desktop im Workflow, 437 Testserver-Paket, F1: getrennte Lieferung)
#
#    Stundenplan-Desktop.zip     Desktop-Programm (self-contained win-x64, ohne .NET-Installation), ferien_nrw.json,
#                                LIESMICH.txt, LICENSE
#    Stundenplan-Testserver.zip  lokaler Testserver: Testserver starten.cmd, Admin-Passwort neu.cmd, LIESMICH.txt, LICENSE,
#                                Server\starten.ps1, Server\app\ (API self-contained win-x64), Server\STAND, Server\COMMIT,
#                                Server\ZWEIG, Testdaten\Beispiel-Stundenplan.xlsx
#    SHA256SUMS-windows          Pruefsummen beider Zips (der Workflow haengt sie an SHA256SUMS des Release an)
#  Feste Dateinamen ohne Versionsnummer (433): .../releases/latest/download/Stundenplan-Desktop.zip bzw. ...-Testserver.zip.
#  Beide Zips ohne Oberordner: "Alle extrahieren..." legt ohnehin einen Ordner mit dem Namen der Zip an.
#
#  Aufruf (Workflow: windows-latest, pwsh; lokal: Developer PowerShell von Visual Studio im Repo bzw. in z64):
#    powershell -ExecutionPolicy Bypass -File .\VertretungApi\Betrieb\windows\pakete_bauen.ps1
#  Schalter: -Version v0.9.0-wb.4 (Standard "lokal"), -Ausgabe <ordner> (Standard C:\Vertretung\Pakete),
#            -Nur Desktop | Testserver, -Beispiel <pfad> (Beispiel-Stundenplan.xlsx, falls nicht unter docs\)
#  Ordner: Repo (src\Stundenplan V4.csproj) oder z64 (Stundenplan V4\Stundenplan V4.csproj) - beides wird erkannt.
#  Commit und Zweig aus git, wenn vorhanden (sonst "unbekannt" bzw. "lokal").
#  Nur ASCII (Windows PowerShell 5.1 liest .ps1 ohne BOM als ANSI).
# =====================================================================
param(
  [string]$Version = "",
  [string]$Ausgabe = "",
  [ValidateSet("", "Desktop", "Testserver")][string]$Nur = "",
  [string]$Beispiel = ""
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Schritt([string]$text) { Write-Host ""; Write-Host ("== " + $text) -ForegroundColor Cyan }
function Fehler([string]$text) { Write-Host ("FEHLER: " + $text) -ForegroundColor Red; exit 1 }

$Hier = $PSScriptRoot                                              # VertretungApi\Betrieb\windows
$Wurzel = (Resolve-Path (Join-Path $Hier "..\..\..")).Path         # Repo bzw. z64
$ApiProjekt = Join-Path $Wurzel "VertretungApi\VertretungApi.csproj"
$DesktopProjekt = Join-Path $Wurzel "src\Stundenplan V4.csproj"
if (-not (Test-Path $DesktopProjekt)) { $DesktopProjekt = Join-Path $Wurzel "Stundenplan V4\Stundenplan V4.csproj" }
if (-not $Ausgabe) {
  if ($env:RUNNER_TEMP) { $Ausgabe = Join-Path $env:RUNNER_TEMP "windowspakete" } else { $Ausgabe = "C:\Vertretung\Pakete" }
}
if (-not $Version) { $Version = "lokal" }
if ($Version -ne "lokal" -and $Version -notmatch '^v[0-9]{1,4}\.[0-9]{1,4}\.[0-9]{1,4}(-[0-9A-Za-z][0-9A-Za-z.-]{0,40})?$') {
  Fehler ("'" + $Version + "' ist kein gueltiger Paketname (z. B. v1.2.0 bzw. v1.2.0-wb.4).")
}
$mitDesktop = ($Nur -ne "Testserver")
$mitTestserver = ($Nur -ne "Desktop")

# --- Commit, Zweig, Zeit (wie paket_bauen.sh) ---
function Git([string[]]$teile) {
  if (-not (Get-Command git -ErrorAction SilentlyContinue)) { return "" }
  $alt = $ErrorActionPreference
  $ErrorActionPreference = "Continue"
  try {
    $r = & git -C $Wurzel @teile 2>$null
    if ($LASTEXITCODE -ne 0) { return "" }
    return (($r | Out-String).Trim())
  } catch {
    return ""
  } finally {
    $ErrorActionPreference = $alt
  }
}
$Commit = Git @("rev-parse", "HEAD")
if ($Commit -notmatch '^[0-9a-f]{40}$') { $Commit = "" }
$Zweig = "lokal"
$Zeit = [DateTimeOffset]::Now
if ($Commit) {
  $Zweig = "unbekannt"
  $zweige = @((Git @("branch", "-r", "--contains", $Commit)) -split "`n" | ForEach-Object { ($_.Trim() -replace '^\*\s*', '') -replace '^origin/', '' } |
    Where-Object { $_ -and $_ -notmatch '->' })
  foreach ($z in @("master", "weiterbau") + $zweige) { if ($zweige -contains $z) { $Zweig = $z; break } }
  if ($Zweig -notmatch '^[A-Za-z0-9][A-Za-z0-9._/-]{0,99}$' -or $Zweig.Contains("..")) { $Zweig = "unbekannt" }
  $sek = Git @("log", "-1", "--format=%ct", $Commit)
  if ($sek -match '^[0-9]+$') { $Zeit = [DateTimeOffset]::FromUnixTimeSeconds([long]$sek) }
}
$zone = $null
foreach ($id in @("Europe/Berlin", "W. Europe Standard Time")) {
  if ($null -eq $zone) { try { $zone = [TimeZoneInfo]::FindSystemTimeZoneById($id) } catch { $zone = $null } }
}
if ($null -ne $zone) { $Zeit = [TimeZoneInfo]::ConvertTime($Zeit, $zone) }
$punkt = [string][char]0x00B7
$kurz = "lokal"
if ($Commit) { $kurz = $Commit.Substring(0, 7) }
$Stand = $Version + " " + $punkt + " " + $kurz + " " + $punkt + " " + $Zeit.ToString("dd.MM.yyyy HH:mm", [Globalization.CultureInfo]::InvariantCulture)

Write-Host ("Windows-Pakete " + $Stand + " (Zweig " + $Zweig + ")")
Write-Host ("Quelle: " + $Wurzel)
Write-Host ("Ziel:   " + $Ausgabe)

# --- Pruefen, was da ist ---
if ($mitTestserver -and -not (Test-Path $ApiProjekt)) { Fehler ("Projekt fehlt: " + $ApiProjekt) }
if ($mitDesktop -and -not (Test-Path $DesktopProjekt)) { Fehler ("Desktop-Projekt fehlt (src\Stundenplan V4.csproj bzw. Stundenplan V4\Stundenplan V4.csproj unter " + $Wurzel + ").") }
foreach ($f in @("starten.ps1", "Testserver starten.cmd", "Admin-Passwort neu.cmd", "LIESMICH-Testserver.txt", "LIESMICH-Desktop.txt")) {
  if (-not (Test-Path (Join-Path $Hier $f))) { Fehler ("Datei fehlt: " + (Join-Path $Hier $f)) }
}
$Lizenz = Join-Path $Wurzel "LICENSE"
if (-not (Test-Path $Lizenz)) { Write-Host ("Hinweis: " + $Lizenz + " fehlt - Pakete ohne LICENSE (nur fuer den lokalen Test).") -ForegroundColor Yellow; $Lizenz = "" }
if (-not $Beispiel) { $Beispiel = Join-Path $Wurzel "docs\Beispiel-Stundenplan.xlsx" }
if ($mitTestserver -and -not (Test-Path $Beispiel)) {
  if ($env:GITHUB_ACTIONS) { Fehler ("Beispiel-Stundenplan fehlt: " + $Beispiel) }
  Write-Host ("Hinweis: " + $Beispiel + " fehlt - Testserver ohne Testdaten (mit -Beispiel <pfad> angeben).") -ForegroundColor Yellow
  $Beispiel = ""
}

$Arbeit = Join-Path $Ausgabe "_bau"
if (Test-Path $Arbeit) { Remove-Item -Path $Arbeit -Recurse -Force }
[void](New-Item -ItemType Directory -Path $Arbeit -Force)
$Utf8 = New-Object System.Text.UTF8Encoding($false)
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"

function Veroeffentlichen([string]$projekt, [string]$ziel) {
  & dotnet publish $projekt -c Release -r win-x64 --self-contained true -o $ziel -p:DebugType=None -p:DebugSymbols=false --nologo -v minimal
  if ($LASTEXITCODE -ne 0) { Fehler ("dotnet publish ist gescheitert (Rueckgabe " + $LASTEXITCODE + "): " + $projekt) }
}

function Kopie([string]$quelle, [string]$ziel) {
  $ordner = Split-Path -Parent $ziel
  if (-not (Test-Path $ordner)) { [void](New-Item -ItemType Directory -Path $ordner -Force) }
  Copy-Item -LiteralPath $quelle -Destination $ziel -Force
}

function Packen([string]$ordner, [string]$zip) {
  if (Test-Path $zip) { Remove-Item -Path $zip -Force }
  [IO.Compression.ZipFile]::CreateFromDirectory($ordner, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
  $mb = [math]::Round((Get-Item $zip).Length / 1MB, 1)
  Write-Host ("  " + (Split-Path -Leaf $zip) + ": " + $mb + " MB")
}

$zips = New-Object System.Collections.Generic.List[string]

if ($mitDesktop) {
  Schritt "Desktop-Programm (self-contained win-x64)"
  $d = Join-Path $Arbeit "desktop"
  Veroeffentlichen $DesktopProjekt $d
  if (-not (Test-Path (Join-Path $d "Stundenplan V4.exe"))) { Fehler "Stundenplan V4.exe fehlt im Ergebnis." }
  $ferien = Join-Path (Split-Path -Parent $DesktopProjekt) "ferien_nrw.json"
  if (Test-Path $ferien) { Kopie $ferien (Join-Path $d "ferien_nrw.json") }
  Kopie (Join-Path $Hier "LIESMICH-Desktop.txt") (Join-Path $d "LIESMICH.txt")
  if ($Lizenz) { Kopie $Lizenz (Join-Path $d "LICENSE") }
  [IO.File]::WriteAllText((Join-Path $d "STAND"), $Stand + "`r`n", $Utf8)
  $zip = Join-Path $Ausgabe "Stundenplan-Desktop.zip"
  Packen $d $zip
  $zips.Add($zip)
}

if ($mitTestserver) {
  Schritt "Lokaler Testserver (API self-contained win-x64)"
  $t = Join-Path $Arbeit "testserver"
  $s = Join-Path $t "Server"
  Veroeffentlichen $ApiProjekt (Join-Path $s "app")
  foreach ($f in @("VertretungApi.exe", "VertretungApi.dll", "appsettings.json", "wwwroot\index.html")) {
    if (-not (Test-Path (Join-Path $s ("app\" + $f)))) { Fehler ("Selbstpruefung: app\" + $f + " fehlt.") }
  }
  if (Test-Path (Join-Path $s "app\daten")) { Fehler "Selbstpruefung: app\daten darf es im Paket nicht geben." }
  Kopie (Join-Path $Hier "starten.ps1") (Join-Path $s "starten.ps1")
  Kopie (Join-Path $Hier "Testserver starten.cmd") (Join-Path $t "Testserver starten.cmd")
  Kopie (Join-Path $Hier "Admin-Passwort neu.cmd") (Join-Path $t "Admin-Passwort neu.cmd")
  Kopie (Join-Path $Hier "LIESMICH-Testserver.txt") (Join-Path $t "LIESMICH.txt")
  if ($Lizenz) { Kopie $Lizenz (Join-Path $t "LICENSE") }
  if ($Beispiel) { Kopie $Beispiel (Join-Path $t "Testdaten\Beispiel-Stundenplan.xlsx") }
  [IO.File]::WriteAllText((Join-Path $s "STAND"), $Stand + "`n", $Utf8)
  [IO.File]::WriteAllText((Join-Path $s "ZWEIG"), $Zweig + "`n", $Utf8)
  $c = $Commit
  if (-not $c) { $c = "lokal" }
  [IO.File]::WriteAllText((Join-Path $s "COMMIT"), $c + "`n", $Utf8)
  $zip = Join-Path $Ausgabe "Stundenplan-Testserver.zip"
  Packen $t $zip
  $zips.Add($zip)
}

Schritt "Pruefsummen"
$zeilen = New-Object System.Collections.Generic.List[string]
foreach ($z in $zips) {
  $h = (Get-FileHash -Algorithm SHA256 -LiteralPath $z).Hash.ToLowerInvariant()
  $zeilen.Add($h + "  " + (Split-Path -Leaf $z))
}
$summen = Join-Path $Ausgabe "SHA256SUMS-windows"
[IO.File]::WriteAllText($summen, (($zeilen -join "`n") + "`n"), $Utf8)
$zeilen | ForEach-Object { Write-Host ("  " + $_) }
Remove-Item -Path $Arbeit -Recurse -Force
Write-Host ""
Write-Host ("Fertig: " + ($zips -join ", ")) -ForegroundColor Green
exit 0
