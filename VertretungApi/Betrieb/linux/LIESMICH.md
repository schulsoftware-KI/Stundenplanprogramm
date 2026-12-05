# Server (Linux) – technische Referenz

Stand: EB-1b/EB-2, SA-1, PK (Pakete) · Ubuntu 24.04 LTS. **Schritt für Schritt für Schulen:**
[`docs/Server_einrichten_und_betreiben.md`](../../../docs/Server_einrichten_und_betreiben.md) – dort stehen Mieten, Installieren,
Desktop verbinden, Sicherungsschlüssel, Umstellung auf Echtbetrieb, laufender Betrieb, Meldungen und Begriffe. Diese Datei ist
die Nachschlage-Seite für Betreuer:innen mit Linux-Kenntnissen, Dienstleister und die Entwicklung: was wo liegt, wie die Skripte
arbeiten und wie man sie prüft.

Installiert wird **immer im Probebetrieb** (nur Pseudodaten); umgestellt wird mit `vertretung echtbetrieb`, echte SchILD-Daten
nimmt der Server erst nach der Freigabe in der App (Kontomenü → „Betrieb“). Echte Daten nie auf einen Testserver mit
Kolleg:innen-Zugängen.

## Kurzfassung

**Schulen – fertiges Paket aus dem neuesten Release** (es wird nichts gebaut):

```bash
curl -fsSLO https://github.com/schulsoftware-KI/Stundenplanprogramm/releases/latest/download/installieren.sh
```

```bash
bash installieren.sh
```

Vorab-Release (Tests, z. B. Server 2): `…/releases/download/<version>/installieren.sh`, Start wie oben. **Bau aus dem Quellcode**
(Tests, wie bis EB-2): das Skript aus dem Repo laden
(`https://raw.githubusercontent.com/schulsoftware-KI/Stundenplanprogramm/master/VertretungApi/Betrieb/linux/installieren.sh`) und
`bash installieren.sh` bzw. `bash installieren.sh --zweig <name>`.

Voraussetzungen: VPS mit **Ubuntu 24.04 LTS ohne Control Panel**, ≥ 4 GB RAM, ≥ 50 GB Platte; ein Name, der öffentlich auf den
Server zeigt (sonst schlägt das Skript `<ip-mit-bindestrichen>.sslip.io` vor); Firewall des Anbieters **aus** (es gilt `ufw`:
SSH, 80, 443); root über das Browser-Terminal des Anbieters oder SSH.

Das Skript fragt höchstens dreimal: „Diesen Stand installieren?“ (zeigt das Paket bzw. den neuesten Commit des Zweigs), die Adresse (prüft sie
im öffentlichen DNS, nicht in `/etc/hosts`; Meldung „DNS: …“) und – nur mit hinterlegtem SSH-Schlüssel – „SSH-Passwortanmeldung
abschalten?“ (Standard nein). Dann (Paket etwa 5–15 Min., Bau 10–20 Min.): Zeitzone Europe/Berlin, Updates, Swap 2 GB, Journal 30 Tage/500 MB, PostgreSQL 17
und Caddy aus den offiziellen Quellen (Schlüssel mit Fingerabdruck geprüft), ASP.NET-Laufzeit 10 (beim Bau das .NET SDK 10) und
`age` aus Ubuntu, unattended-upgrades (Neustart bei Bedarf 04:30), Benutzer `vertretung` (Dienst) und `vertretung-bau` (Bau),
Programm (Paket übernehmen bzw. aus dem Repo bauen),
Datenbank, Einstellungsdatei mit neuen Schlüsseln, Dienst, Firewall, HTTPS (Let's Encrypt), Sicherung (täglich 01:30, monatlich
Rücksicherungstest). Am Ende **einmal**: Adresse, Push-Schlüssel, Passphrase der Sicherung (später `vertretung schluessel`) und das
Startpasswort von `admin`.

**Wiederholbar:** Ein zweiter Lauf ergänzt nur, was fehlt – keine neuen Schlüssel, keine neue Datenbank, kein neues Admin-Konto,
kein Update; ein eingetragener Sicherungsschlüssel (age) bleibt.

**Bau aus dem Quellcode, anderer Zweig:** in der Adresse des Repo-Skripts `master` durch den Zweig ersetzen und
`bash installieren.sh --zweig <name>` (bzw. `VERTRETUNG_ZWEIG=<name>`). Der Zweig steht dann in `/etc/vertretung/zweig`; Updates
folgen ihm. `vertretung zweig <name>` wechselt nur, wenn der laufende Commit im neuen Zweig liegt, danach `vertretung aktualisieren`.

## Pakete und Releases (PK)

- **Workflow** `.github/workflows/serverpaket.yml`: bei jedem Push auf `master`/`weiterbau` mit Änderungen unter `VertretungApi/`
  bauen und Paket zusammenstellen – nur zur Probe (Artefakt 7 Tage). Bei einem **Tag `v…`** zusätzlich ein **Release** mit
  `vertretung-server-<tag>.tar.gz`, `installieren.sh` (Paketname eingesetzt: `PAKET_VERSION_EINGEBAUT`) und `SHA256SUMS`. Tags mit
  Bindestrich (`v0.9.0-wb.1`) werden **Vorab-Releases**, ohne Bindestrich „latest“ (Schulen). Gibt es den Release schon (im Browser
  angelegt), werden die Anhänge ergänzt.
- **Windows (LT, 433/437):** Derselbe Workflow (Anzeigename jetzt „Pakete“) baut im Job `windows` auch `Stundenplan-Desktop.zip`
  und `Stundenplan-Testserver.zip` (self-contained win-x64, `VertretungApi/Betrieb/windows/pakete_bauen.ps1`) und hängt sie an
  den Release; `SHA256SUMS` enthält dann alle vier Anhänge (`installieren.sh` liest nur die Zeile seines Pakets).
- **Release anlegen:** `git tag -a v1.0.0 -m "…" <commit>` und `git push origin v1.0.0` – oder im Browser „Releases → Draft a new
  release“ mit neuem Tag (bei einem Vorab-Release „Set as a pre-release“ anhaken). Danach den Lauf unter „Actions“ abwarten
  (≈ 3–5 Min.); erst wenn die Anhänge da sind, zählt der Release für Updates.
- **Gebaut** wird wie auf dem Server (`dotnet publish … -c Release -p:UseAppHost=false`, framework-abhängig); zusammengestellt von
  `VertretungApi/Betrieb/paket_bauen.sh` (reproduzierbar; auch lokal unter Linux: `--app <publish-ordner> --version v… --ausgabe …`).
- **Inhalt** `vertretung-server-<tag>/`: `app/`, `betrieb/` (= `Betrieb/linux/*` + `sicherung.sh`), `COMMIT`, `MIGRATIONEN`, `STAND`
  (`<tag> · <commit> · <datum>`), `VERSION`, `ZWEIG` (Zweig mit dem Commit – nur Anzeige auf der Seite „Betrieb“).
- **Auf dem Server:** laden → Prüfsumme gegen `SHA256SUMS` desselben Releases → Inhalt prüfen (nur Dateien und Ordner unter
  `vertretung-server-<tag>/`, Pflichtdateien, `VERSION`) → auspacken → als Version übernehmen (Datei `VERSION` = Bezug „Paket“).
- **Kanal** `/etc/vertretung/kanal`: `stabil` (nur Releases ohne Bindestrich) bzw. `vorab` (auch Vorab-Releases); bei der Installation
  aus dem Paketnamen; `vertretung kanal [name]`. Das neueste Paket eines Kanals kommt aus der Liste der Releases (GitHub-API, ohne
  Entwürfe, nur mit beiden Anhängen, Reihenfolge nach SemVer). Ein älteres Paket als das installierte nimmt `vertretung aktualisieren`
  nur, wenn man es ausdrücklich nennt.
- **Andere Quelle** (`bash installieren.sh --paketquelle https://…`, steht dann in `/etc/vertretung/paketquelle`): dieselbe Ordnung
  `<quelle>/<tag>/vertretung-server-<tag>.tar.gz` und `<quelle>/<tag>/SHA256SUMS`, dazu `<quelle>/stabil.txt` bzw. `vorab.txt` mit
  dem Namen des neuesten Pakets. Ohne Datei gilt `https://github.com/schulsoftware-KI/Stundenplanprogramm/releases/download`.
- **Windows-Pakete** (seit LT): `Stundenplan-Desktop.zip` und `Stundenplan-Testserver.zip` hängen am selben Release (Job `windows`, `pakete_bauen.ps1`).
- **Folgt (P9):** Signatur der Pakete.

## Befehle (als root)

| Befehl | Wirkung |
|---|---|
| `vertretung status` | Dienst, Version, **Bezug** (Paket und Kanal bzw. Zweig), Betriebsart (im Echtbetrieb: Stand der Freigabe), Adresse, Zertifikat, Datenbank, Sicherung (Art, letzte, Volltest), Platz |
| `vertretung log [n] [-f] [caddy\|sicherung\|pruefung]` | Log der API (Standard 50 Zeilen; `-f` laufend, Ende mit Strg+C) |
| `vertretung admin-anlegen [name]` | Admin-Konto anlegen bzw. neues Startpasswort (entsperrt, setzt den zweiten Faktor zurück; Konten anderer Rollen bleiben unberührt) |
| `vertretung neustart` | API neu starten und prüfen |
| `vertretung sicherung` | jetzt sichern |
| `vertretung pruefen [datei] [--schluessel <datei>]` | Rücksicherungstest einer gpg-Sicherung · mit dem privaten Schlüssel: **Volltest** einer age-Sicherung (ohne Datei: die neueste) |
| `vertretung zurueckspielen [datei] [--schluessel <datei>]` | Datenbank auf den Stand einer Sicherung setzen (ohne Datei: Liste; age-Sicherung nur mit Schlüssel) |
| `vertretung aktualisieren [version]` | Update auf das neueste Paket des Kanals bzw. das genannte; beim Bau aus dem Quellcode: neuester Stand des Zweigs bzw. ein Commit daraus |
| `vertretung zurueck` | eine Version zurück |
| `vertretung kanal [stabil\|vorab]` | Kanal der Pakete zeigen bzw. wechseln |
| `vertretung zweig [name]` | beim Bau aus dem Quellcode: Zweig zeigen bzw. wechseln |
| `vertretung echtbetrieb` | Umstellen auf Echtbetrieb (Sicherung, **eine** Rückfrage: Wort `ECHTBETRIEB`, Neustart, Prüfung) |
| `vertretung probebetrieb` | zurück in den Probebetrieb – nur ohne echte Schüler und ohne echten SchILD-Import |
| `vertretung sicherungsschluessel` | Schlüsselpaar für die Sicherung (age) erzeugen, erste Sicherung, Volltest, Abholen |
| `vertretung schluessel` | Push-Schlüssel und Passphrase noch einmal zeigen |
| `vertretung adresse <name>` | andere Adresse (AllowedHosts, Caddy, Zertifikat); mit der jetzigen Adresse: nur DNS prüfen und Caddy an die Vorlage angleichen, ohne Neustart der API |
| `vertretung ssh-passwort-aus` | SSH nur noch mit Schlüssel |

## Update und Rückweg

`vertretung aktualisieren` zeigt Bezug, alten und neuen Stand. **Paket:** laden und prüfen (scheitert das, bleibt alles, wie es ist) →
**neue Migrationen** aus dem Paket → „Weiter?“. **Quelle:** neue Commits und **neue Migrationen** → „Weiter?“ → bauen (als
`vertretung-bau`; scheitert der Bau, läuft die alte Version unverändert weiter). Dann jeweils: **Sicherung** (`…_vor-update-<commit>`;
ohne Sicherung kein Update) → anhalten → umstellen → starten → prüfen (Lebenszeichen, alle Migrationen in der Datenbank,
HTTPS). **Scheitert der Start**, geht das Skript auf die alte Version zurück; hat das Update schon Migrationen angewendet,
fragt es, ob die Datenbank aus der Sicherung von eben zurückgespielt wird (empfohlen: ja – das alte Programm kennt das
neue Schema nicht). Es bleiben die laufende und die zwei neuesten anderen Versionen.

`vertretung zurueck` geht eine Version zurück. Kennt die vorige Version eine Migration der Datenbank nicht, geht das nur mit
der Sicherung von vor dem Update (Rückfrage; alles seitdem Eingetragene geht verloren, der jetzige Stand wird vorher
gesichert). Ein älterer Commit über `vertretung aktualisieren <commit>` wird in diesem Fall abgelehnt.

## Sicherung und Rücksicherung

Sicherungen liegen in `/var/backups/vertretung` (30 Tage), in zwei Arten:

- **gpg** (Standard nach der Einrichtung): symmetrisch verschlüsselt (AES-256) mit der Passphrase, die auf dem Server liegt.
  Der monatliche Timer und `vertretung pruefen` spielen die neueste in eine Testdatenbank und vermerken das in
  `.letzte-pruefung`.
- **age** (nach `vertretung sicherungsschluessel`, für den Echtbetrieb): Jede Sicherung wird **vor** dem Verschlüsseln in eine
  Testdatenbank zurückgespielt und gezählt (Konten, Schüler, Stunden), erst dann mit dem **öffentlichen Schlüssel**
  verschlüsselt; der Klartext wird mit `shred` gelöscht. Danach kann der Server sie nicht mehr lesen – nur der private
  Schlüssel, der offline in der Schule liegt. Scheitert der Test, wird nicht verschlüsselt, und die Seite „Betrieb“ der App
  zeigt die Sicherung rot. Der monatliche Timer meldet nur noch „übersprungen“. Halbjährlich: **Volltest** mit dem privaten
  Schlüssel (`vertretung pruefen --schluessel /root/<datei>`).
- **Rückweg-Sicherungen** der Skripte (`vor-update-…`, `vor-zurueck-…`, `vor-rueckspielen`, `vor-echtbetrieb`,
  `vor-probebetrieb`) bleiben immer gpg – damit ein gescheitertes Update ohne den privaten Schlüssel zurückkann. Mit
  age-Schlüssel werden sie schon nach **7 Tagen** gelöscht (`SICHERUNG_TAGE_RUECKWEG` in `/etc/vertretung/sicherung.conf`).

Vermerke für die Seite „Betrieb“ der App und `vertretung status`: `.letzte-sicherung` (nur die tägliche bzw. `vertretung
sicherung`), `.letzter-volltest`, `.letzte-pruefung`. `vertretung zurueckspielen <datei>` sichert erst den jetzigen Stand, hält
die API an, spielt die Sicherung in eine neue Datenbank, prüft sie und tauscht dann (scheitert etwas vorher, bleibt die
Datenbank, wie sie war); bei einer age-Sicherung fragt es vorher das Kennwort des Schlüssels ab (falsches Kennwort = nichts
geändert).

**Sicherungsschlüssel:** `vertretung sicherungsschluessel` erzeugt mit `age-keygen` ein Paar; der private Schlüssel geht nur durch
eine Pipe an `age -p -a` (Kennwort zweimal, unsichtbar; **nicht leer lassen**) und liegt danach als
`/root/sicherungsschluessel_<datum>.age` (600) vor – unverschlüsselt nie auf der Platte. Der öffentliche Schlüssel kommt als
`SICHERUNG_EMPFAENGER="age1…"` in `sicherung.conf` (ein früherer bleibt als Kommentar „# bis …“ – frühere age-Sicherungen öffnet nur
der frühere private Schlüssel). Danach: erste age-Sicherung, Volltest mit der neuen Datei, Zeile zum Abholen per `scp`
(Zielordner `C:\Vertretung\Sicherung\`), Rückfrage
„Abgeholt?“ → `shred`.

**Kopie holen** (PowerShell am PC, Zielordner außerhalb von OneDrive):
`scp root@<adresse>:/var/backups/vertretung/<datei>.dump.age C:\Vertretung\Sicherung\`. Öffnen außerhalb des Servers:
gpg `gpg --decrypt datei.dump.gpg > sicherung.dump` (Passphrase), age `age -d -i <schlüsseldatei> -o sicherung.dump datei.dump.age`
(Kennwort des Schlüssels); weiter wie in der README („Sicherung und Rücksicherung“).

## Umstellung auf Echtbetrieb

`vertretung echtbetrieb` zeigt Version, Zweig, Betriebsart und die Zahlen der Datenbank (Konten, Admins, Pseudo- und echte
Schüler, echte SchILD-Importe), legt die Sicherung `vor-echtbetrieb` an und fragt **einmal** (Wort `ECHTBETRIEB`). Dann setzt es
`Betrieb:Probebetrieb = false` (und `Betrieb:Sicherungsordner`, falls er fehlt), startet neu und prüft die Betriebsart. Startet der
Echtbetrieb nicht, stellt es den Schalter zurück. Weiter in der App (Admin): Kontomenü → „Betrieb“ → „Probedaten entfernen…“ →
Checkliste → „Echte Daten freigeben…“.

**Zurück:** `vertretung probebetrieb` – nur ohne echte Schüler und ohne echten SchILD-Import (Prüfung per SQL; sonst Abbruch).
Beim Start im Probebetrieb nimmt die API Freigabe und Vermerk „Probedaten entfernt“ zurück; die Bestätigungen bleiben. Enthält
die Datenbank doch echte Daten, verweigert die API den Start („PROBEBETRIEB VERWEIGERT“, Rückgabe 78), und das Skript stellt den
Echtbetrieb wieder her. Hat jemand den Schalter **von Hand** auf `true` gestellt, nennt `vertretung neustart` den Weg zurück:
`vertretung echtbetrieb` erkennt den verweigerten Start (ohne die API zu fragen), stellt nach einer Rückfrage (`[J/n]`) auf
`false` und startet neu – ohne Sicherung, der verweigerte Start hat nichts geändert (EB-E-2).

## Aufbau auf dem Server

| Ort | Inhalt |
|---|---|
| `/opt/vertretung/quelle` | Klon des Repos (root; nur `VertretungApi/`) – nur beim Bau aus dem Quellcode |
| `/opt/vertretung/versionen/<zeit>_<commit>/` | Version: `app/` (Programm), `betrieb/` (Skripte und Units desselben Commits), `COMMIT`, `MIGRATIONEN`, `STAND`; beim Paket zusätzlich `VERSION`, `ZWEIG` |
| `/opt/vertretung/einrichtung/`, `download/` | ausgepacktes bzw. geladenes Paket während Installation und Update (danach gelöscht) |
| `/opt/vertretung/aktuell` | Verweis auf die laufende Version; `/usr/local/bin/vertretung` → `aktuell/betrieb/vertretung` |
| `/etc/vertretung/appsettings.Production.json` | Einstellungen und Schlüssel (root:vertretung, 640) – per `VERTRETUNG_EINSTELLUNGEN` |
| `/etc/vertretung/sicherung.conf`, `sicherung-passphrase`, `pgpass`, `adresse`, `zweig`, `kanal`, `paketquelle` | Sicherung (mit `SICHERUNG_EMPFAENGER`), Datenbankpasswort, Adresse, Zweig (fehlt = master; beim Paket: Herkunft), Kanal und Quelle der Pakete |
| `/var/backups/vertretung` | Sicherungen und Vermerke (nur `vertretung`) |
| `/etc/caddy/Caddyfile` | aus `Caddyfile.vorlage` (ohne Zugriffsprotokoll, ohne die Köpfe `Server` und `Via`); ein Update ändert sie nicht – eine neue Vorlage übernimmt `vertretung adresse <jetzige adresse>` |

**Einstellungen ändern** (z. B. Schuladressen für die Adressbeschränkung): `nano /etc/vertretung/appsettings.Production.json` →
speichern → `vertretung neustart` (meldet Tippfehler aus der Startprüfung; bei Konfigurationsfehlern beendet sich die API mit
Rückgabe **78**, und systemd startet sie wegen `RestartPreventExitStatus=78` nicht immer wieder neu). Schulwerte (Name, Fristen …)
stehen in der App unter „Einstellungen“. Die Betriebsart nur mit `vertretung echtbetrieb` bzw. `vertretung probebetrieb` umstellen.

**Sicherheit:** Der Dienst läuft ohne Rechte nur auf `127.0.0.1:5080`; nach außen geht es nur über Caddy (HTTPS). PostgreSQL hört
nur auf localhost. Gebaut wird als `vertretung-bau` in dessen eigenem Ordner; root übernimmt nur das fertige Programm, und die
Skripte, die root ausführt, kommen nur aus dem Klon von root. Logs: Journal 30 Tage, Caddy ohne Zugriffsprotokoll.

## SSH-Schlüssel

Schlüssel beim Anbieter hinterlegen (Hostinger: hPanel → VPS → Einstellungen → „SSH-Schlüssel“), die Anmeldung vom PC aus testen
(`ssh root@<adresse>`), erst dann `vertretung ssh-passwort-aus`. Das Browser-Terminal (Webkonsole) von Hostinger meldet sich mit
einem eigenen, vorübergehenden Schlüssel an und geht danach weiter (`PermitRootLogin prohibit-password`). Dieser Schlüssel steht in
`/root/.ssh/authorized_keys` mit dem Kommentar `hostinger-managed-key` und gilt nur bis zu seiner Ablaufzeit (`expiry-time="…"`).
Rückgängig: `/etc/ssh/sshd_config.d/01-vertretung.conf` löschen, `systemctl reload ssh`.

**Unter Windows:** Passphrasen von SSH-Schlüsseln **tippen, nie einfügen** – `ssh` und `ssh-keygen` nehmen eingefügte Passphrasen
falsch an (Windows Terminal wie klassisches Fenster). Den Schlüssel gleich nach dem Anlegen prüfen: `ssh-keygen -y -f
<schlüsseldatei>`. Dasselbe gilt für das Kennwort des Sicherungsschlüssels.

## Neu aufbauen

Anbieter → „Betriebssystem neu installieren“ (Ubuntu 24.04 ohne Panel) → die zwei Zeilen oben. Alles entsteht neu (neue
Schlüssel, neue Datenbank, neue Passphrase – alte gpg-Sicherungen öffnet nur die alte Passphrase, age-Sicherungen der private
Schlüssel). Am PC danach `ssh-keygen -R <adresse>` (neuer Hostschlüssel). **Let's Encrypt** stellt für **denselben Namen höchstens
5 Zertifikate in 7 Tagen** aus. Wiederherstellung einer Sicherung auf einem neuen Server: folgt (P9).

## Prüfpunkte für die Entwicklung

Nach einer Installation bzw. einem Update auf einem Testserver (Ziel jeweils angegeben):

1. **shellcheck** – Skripte an Kopien prüfen, bevor sie ins Repo gehen, danach am laufenden Stand:
   `apt-get install -y shellcheck`, dann
   `shellcheck -S warning -x /opt/vertretung/aktuell/betrieb/*.sh /opt/vertretung/aktuell/betrieb/vertretung; echo "Rückgabe $?"` →
   ohne Meldung, **Rückgabe 0** (die deutschen Anführungszeichen sind je Datei mit `disable=SC1111` erlaubt; nie eine
   Kommentarzeile mit `# shellcheck` beginnen, die keine Direktive ist). Kopien: `mkdir -p /tmp/sc`, Dateien dorthin,
   `cd /tmp/sc && shellcheck -S warning -x *.sh vertretung`.
2. **Schutz des Dienstes:** `systemd-analyze security vertretung --no-pager | tail -n 1` → etwa **2.9** („OK“).
3. **Keine Neustart-Schleife:** `systemctl show -p RestartPreventExitStatus vertretung` → **78**.
4. **Paket und Bezug:** Lauf des Workflows unter „Actions“ grün, Release mit drei Anhängen; auf dem Server `vertretung status` →
   „Bezug: Pakete, Kanal …“; App → „Betrieb“ → Version `<tag> · <commit> · <datum> · Zweig …`, Zertifikat grün;
   `vertretung aktualisieren` ohne neues Paket → „nichts zu tun“, mit neuem Paket → Update ohne Bau.
5. **Probebetrieb mit echten Daten verweigert** (nur auf einem Server mit Musterdaten): `vertretung probebetrieb` → abgelehnt; von
   Hand `Betrieb:Probebetrieb = true` + `vertretung neustart` → `vertretung log` „PROBEBETRIEB VERWEIGERT“,
   `systemctl status vertretung` → `status=78/CONFIG`, `systemctl show -p NRestarts vertretung` bleibt gleich;
   `vertretung neustart` endet mit „Die API verweigert den Probebetrieb … zurück in den Echtbetrieb: vertretung echtbetrieb“
   (nicht mit „oft ein Tippfehler …“) → `vertretung echtbetrieb` erkennt den Fall (EB-E-2: letzter Start mit Rückgabe 78 und
   „PROBEBETRIEB VERWEIGERT“, ohne API-Abfragen), zeigt die Zahlen, fragt „Zurück in den Echtbetrieb? [J/n]“, setzt
   `Betrieb:Probebetrieb = false` (ohne Sicherung – der verweigerte Start hat nichts geändert), startet neu → „läuft wieder im
   Echtbetrieb“, Freigabe unverändert. Andere Startfehler bleiben bei „Die API antwortet nicht“.
6. **Sicherung age:** `vertretung sicherungsschluessel` → Volltest ok; `vertretung status` → age, Volltest; App Punkt 3 grün; nach
   einem Update die Rückweg-Sicherung gpg; nach 8 Tagen Rückweg-gpg gelöscht (`vertretung log sicherung`);
   `vertretung zurueckspielen <age> --schluessel …` und `vertretung pruefen --schluessel …` mit falschem und richtigem Kennwort.
7. **TS lesend:** `pruefungen/api/TS.ps1 -Testserver <adresse>` mit den Prüfkonten des Servers (`pruefungen/api/LIESMICH.md`);
   im Echtbetrieb (nur Server 2 mit Musterdaten) zusätzlich `-Echtbetrieb` (TS-E: Adresse eintippen, keine Antworttexte).
8. **Rechte von kanal/paketquelle/zweig** (EB-E-1): `stat -c '%U:%G %a' /etc/vertretung/{kanal,zweig}` → `root:vertretung 640`;
   Seite „Betrieb“ zeigt den Zweig des Pakets. Nach einer Erstinstallation und nach jedem `vertretung aktualisieren`.
