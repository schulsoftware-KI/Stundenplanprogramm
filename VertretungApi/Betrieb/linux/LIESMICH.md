# Server einrichten (Linux) – Kurzanleitung

Stand: PB-1b, Korrekturen nach PB-E, **EB-1b** (Zweig, Umstellung auf Echtbetrieb, Sicherung mit öffentlichem Schlüssel) ·
Ubuntu 24.04 LTS, z. B. ein gemieteter VPS bei Hostinger. Installiert wird **immer im Probebetrieb** (nur Pseudodaten);
umgestellt wird mit `vertretung echtbetrieb` (Abschnitt „Umstellung auf Echtbetrieb“). Echte Schülerdaten gehören erst nach
der Freigabe in der App auf einen Server – und nie auf einen Testserver mit Kolleg:innen-Zugängen. Der Echtserver einer
Schule wird eigens eingerichtet (Installationspaket, P9).

## Voraussetzungen

- VPS mit **Ubuntu 24.04 LTS ohne Control Panel** (kein cPanel, Plesk, Coolify …), Standort Deutschland, mindestens
  4 GB RAM und 50 GB Platte (bei Hostinger: KVM 1).
- Ein Name, der auf den Server zeigt. Ohne gekaufte Domain reicht meist der Name des Servers bei Hostinger
  (`srv…hstgr.cloud`); sonst schlägt das Skript `<ip-mit-bindestrichen>.sslip.io` vor.
- Die Firewall im hPanel bleibt **aus** – es gilt nur `ufw` auf dem Server (SSH, 80, 443).
- Zugang als root: Browser-Terminal im hPanel (VPS → Verwalten → Terminal) oder SSH.

## Einrichten (zwei Zeilen im Browser-Terminal)

```bash
curl -fsSLO https://raw.githubusercontent.com/schulsoftware-KI/Stundenplanprogramm/master/VertretungApi/Betrieb/linux/installieren.sh
bash installieren.sh
```

**Anderer Zweig** (z. B. Server 2 „Testschule Echt“ von `weiterbau`): in der ersten Zeile `master` durch den Zweig ersetzen
und den Zweig angeben – Updates folgen danach diesem Zweig (`/etc/vertretung/zweig`):

```bash
curl -fsSLO https://raw.githubusercontent.com/schulsoftware-KI/Stundenplanprogramm/weiterbau/VertretungApi/Betrieb/linux/installieren.sh
bash installieren.sh --zweig weiterbau
```

Das Skript fragt nur dreimal:

1. **„Diesen Stand installieren?“** – zeigt den neuesten Commit des Zweigs (Kurzform, Datum, Betreff). `j` = weiter; danach
   läuft alles mit den Skripten genau dieses Commits.
2. **Adresse** – Vorschlag mit Enter übernehmen oder einen anderen Namen eintippen. Das Skript prüft, ob der Name auf
   diesen Server zeigt – im öffentlichen DNS (bei den DNS-Servern, die der Server nach außen nutzt), nicht in
   `/etc/hosts`; die gefundenen Adressen stehen in der Meldung („DNS: …“).
3. **SSH-Passwortanmeldung abschalten?** – nur, wenn ein SSH-Schlüssel hinterlegt ist; Standard ist „nein“ (siehe unten).

Dann richtet es ein (dauert etwa 10–20 Minuten): Zeitzone Europe/Berlin, Updates, Swap 2 GB, Journal 30 Tage/500 MB,
PostgreSQL 17 und Caddy aus den offiziellen Quellen (Schlüssel mit Fingerabdruck geprüft), .NET 10 und `age` aus Ubuntu,
automatische Sicherheitsupdates (Neustart bei Bedarf um 04:30), die Benutzer `vertretung` (Dienst) und `vertretung-bau` (Bau),
das Programm (gebaut aus dem Repo), die Datenbank, die Einstellungsdatei mit neuen Schlüsseln, den Dienst, die Firewall,
HTTPS mit Let's-Encrypt-Zertifikat und die Sicherung (täglich 01:30, monatlich ein Rücksicherungstest).

**Einmal angezeigt** werden am Ende: die Adresse, der **Push-Schlüssel** (für den Desktop) und die **Passphrase der
Sicherung** (in den Passwortmanager – ohne sie ist jede gpg-Sicherung wertlos), dazu das **Startpasswort** des Kontos
`admin`. Nicht abfotografieren, nicht in einen Chat kopieren; danach `clear` eingeben. Schlüssel und Passphrase zeigt
`vertretung schluessel` später noch einmal.

**Wiederholbar:** `bash installieren.sh` noch einmal ergänzt nur, was fehlt – keine neuen Schlüssel, keine neue Datenbank,
kein neues Admin-Konto, kein Update; ein eingetragener Sicherungsschlüssel (age) bleibt.

## Nach der Einrichtung

1. Browser: `https://<adresse>` → Band **„Probebetrieb – nur Testdaten“** → anmelden als `admin` mit dem Startpasswort →
   eigenes Passwort → **zweiter Faktor** (Pflicht für Admins, z. B. Microsoft Authenticator) → Einstellungen der Schule.
2. Desktop verbinden: Wocheneditor → „Server verbinden…“ → Verbindung „Testserver“ (bzw. mit „Neu…“ eine eigene, z. B.
   „Testserver 2“ – ab EB-2): `https://<adresse>` und den Push-Schlüssel (`vertretung schluessel`) eintragen →
   „Verbindung testen“ (zeigt „Probebetrieb“, die Anzeige wird violett) → „Diese Verbindung benutzen“ → OK; danach
   Grundplan veröffentlichen, SchILD-Pseudo-Import.
3. Kolleg:innen nur mit Pseudo-Konten (z. B. ein Kürzel aus dem Pseudo-SchILD), nie mit echten Namen.

## Befehle (als root)

| Befehl | Wirkung |
|---|---|
| `vertretung status` | Dienst, Version, **Zweig**, Betriebsart (im Echtbetrieb: Stand der Freigabe), Adresse, Zertifikat, Datenbank, Sicherung (Art, letzte, Volltest), Platz |
| `vertretung log [n] [-f] [caddy\|sicherung\|pruefung]` | Log der API (Standard 50 Zeilen; `-f` laufend, Ende mit Strg+C) |
| `vertretung admin-anlegen [name]` | Admin-Konto anlegen bzw. neues Startpasswort (setzt auch den zweiten Faktor zurück) |
| `vertretung neustart` | API neu starten und prüfen |
| `vertretung sicherung` | jetzt sichern |
| `vertretung pruefen [datei] [--schluessel <datei>]` | Rücksicherungstest einer gpg-Sicherung · mit dem privaten Schlüssel: **Volltest** einer age-Sicherung |
| `vertretung zurueckspielen [datei] [--schluessel <datei>]` | Datenbank auf den Stand einer Sicherung setzen (ohne Datei: Liste; age-Sicherung nur mit Schlüssel) |
| `vertretung aktualisieren [commit]` | Update auf den neuesten Stand des Zweigs bzw. einen Commit daraus |
| `vertretung zurueck` | eine Version zurück |
| `vertretung zweig [name]` | Zweig zeigen bzw. wechseln (nur, wenn der laufende Commit im neuen Zweig liegt); danach `vertretung aktualisieren` |
| `vertretung echtbetrieb` | Umstellen auf Echtbetrieb (Sicherung, **eine** Rückfrage: Wort `ECHTBETRIEB`, Neustart, Prüfung) |
| `vertretung probebetrieb` | zurück in den Probebetrieb – nur ohne echte Schüler und ohne echten SchILD-Import |
| `vertretung sicherungsschluessel` | Schlüsselpaar für die Sicherung (age) erzeugen, erste Sicherung, Volltest, Abholen |
| `vertretung schluessel` | Push-Schlüssel und Passphrase noch einmal zeigen |
| `vertretung adresse <name>` | andere Adresse (AllowedHosts, Caddy, Zertifikat); mit der jetzigen Adresse: nur DNS prüfen und Caddy an die Vorlage angleichen, ohne Neustart der API |
| `vertretung ssh-passwort-aus` | SSH nur noch mit Schlüssel |

## Update und Rückweg

`vertretung aktualisieren` zeigt Zweig, alten und neuen Commit und die **neuen Migrationen** und fragt „Weiter?“. Dann: bauen
(als `vertretung-bau`; scheitert der Bau, läuft die alte Version unverändert weiter) → **Sicherung** (`…_vor-update-<commit>`;
ohne Sicherung kein Update) → anhalten → umstellen → starten → prüfen (Lebenszeichen, alle Migrationen in der Datenbank,
HTTPS). **Scheitert der Start**, geht das Skript auf die alte Version zurück; hat das Update schon Migrationen angewendet,
fragt es, ob die Datenbank aus der Sicherung von eben zurückgespielt wird (empfohlen: ja – das alte Programm kennt das
neue Schema nicht). Es bleiben die laufende und die zwei neuesten anderen Versionen.

`vertretung zurueck` geht eine Version zurück. Kennt die vorige Version eine Migration der Datenbank nicht, geht das nur mit
der Sicherung von vor dem Update (Rückfrage; alles seitdem Eingetragene geht verloren, der jetzige Stand wird vorher
gesichert). Ein älterer Commit über `vertretung aktualisieren <commit>` wird in diesem Fall abgelehnt.

**Zweig wechseln** (z. B. Server 2 nach dem Zusammenführen von `weiterbau` in `master`): `vertretung zweig master` – geht nur,
wenn der laufende Commit in `master` liegt –, dann `vertretung aktualisieren`.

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

**Kopie in die Schule holen** (normales PowerShell-Fenster am PC; Zielordner vorher anlegen, nie OneDrive):
`scp root@<adresse>:/var/backups/vertretung/<datei>.dump.age C:\Vertretung\Testserver2\` – ohne privaten Schlüssel ist sie
wertlos. Eine gpg-Sicherung öffnet `gpg --decrypt datei.dump.gpg > sicherung.dump` (fragt nach der Passphrase), eine
age-Sicherung `age -d -i <schlüsseldatei> -o sicherung.dump datei.dump.age` (fragt nach dem Kennwort des Schlüssels); weiter
wie in der README („Sicherung und Rücksicherung“).

## Sicherungsschlüssel (age)

`vertretung sicherungsschluessel` – am besten noch im Probebetrieb:

1. erzeugt mit `age-keygen` ein Schlüsselpaar; der **private Schlüssel** geht nur durch eine Pipe an `age -p` und wird sofort
   mit einem **Kennwort** verschlüsselt (age fragt es zweimal, die Eingabe ist unsichtbar; **nicht leer lassen** – sonst
   erzeugt age selbst eins und zeigt es an). Unverschlüsselt liegt er nie auf der Platte.
2. legt ihn als `/root/sicherungsschluessel_<datum>.age` ab (600) und trägt den **öffentlichen Schlüssel** als
   `SICHERUNG_EMPFAENGER="age1…"` in `/etc/vertretung/sicherung.conf` ein (ein früherer bleibt als Kommentar stehen –
   frühere age-Sicherungen öffnet nur der frühere private Schlüssel).
3. legt gleich eine age-Sicherung an und macht den **Volltest** mit der neuen Datei (Kennwort noch einmal – das prüft es;
   bis zu drei Versuche).
4. zeigt die Zeile zum Abholen: `scp root@<adresse>:/root/sicherungsschluessel_<datum>.age C:\Vertretung\Testserver2\`
5. fragt „Abgeholt und Kopie geprüft?“ – bei `j` wird die Datei auf dem Server mit `shred` gelöscht.

Aufheben: mindestens zwei Kopien an getrennten Orten (z. B. USB-Stick im Tresor), das Kennwort getrennt davon. **Ohne
Schlüssel UND Kennwort ist keine age-Sicherung mehr lesbar.** Für den Volltest bzw. eine Rücksicherung die Datei wieder per
`scp` nach `/root/` legen (`scp <datei> root@<adresse>:/root/`); `vertretung pruefen|zurueckspielen … --schluessel /root/<datei>`
fragt am Ende, ob sie wieder gelöscht wird (Standard ja).

## Umstellung auf Echtbetrieb

1. Vorher (empfohlen): `vertretung sicherungsschluessel` (sonst bleibt Punkt 3 der Checkliste offen).
2. `vertretung echtbetrieb` zeigt Version, Zweig, Betriebsart und die Zahlen der Datenbank (Konten, Admins, Pseudo- und echte
   Schüler, echte SchILD-Importe), legt die Sicherung `vor-echtbetrieb` an und fragt **einmal**: Wort `ECHTBETRIEB` eintippen.
   Dann setzt es `Betrieb:Probebetrieb = false` (und `Betrieb:Sicherungsordner`, falls er fehlt), startet neu und prüft die
   Betriebsart. Startet der Echtbetrieb nicht, stellt es den Schalter zurück.
3. In der App (Admin): Kontomenü → **„Betrieb“** → „Probedaten entfernen…“ → Checkliste → „Echte Daten freigeben…“. Bis zur
   Freigabe nimmt die App keinen echten SchILD-Import an; „Probedaten entfernen“ geht nur vor der Freigabe.

**Zurück:** `vertretung probebetrieb` – nur ohne echte Schüler und ohne echten SchILD-Import (Prüfung per SQL; sonst Abbruch).
Beim Start im Probebetrieb nimmt die API Freigabe und Vermerk „Probedaten entfernt“ zurück; die Bestätigungen bleiben.
Enthält die Datenbank doch echte Daten, verweigert die API den Start („PROBEBETRIEB VERWEIGERT“), und das Skript stellt den
Echtbetrieb wieder her.

## Server 2 „Testschule Echt“ (EB-E, kurz)

Neuer VPS (1 Monat) → Einrichten mit `--zweig weiterbau` → Desktop (Stand weiterbau, ab EB-2): **eigene Verbindung
„Testserver 2“** anlegen – nicht „Testserver“ umstellen, dessen Schlüssel braucht z63 für Server 1 → Probebetrieb mit eigenen
Pseudodaten (Anzeige violett) → `vertretung
sicherungsschluessel` (Abholen nach `C:\Vertretung\Testserver2\`) → `vertretung echtbetrieb` (der Desktop fragt beim nächsten Senden nach, die
Anzeige wird weiß auf Dunkelrot „ECHTBETRIEB“) → im SchILD-Fenster „Schlüssel für echte Daten anlegen…“ → in der App die
Checkliste als Simulation ausfüllen („SIMULATION – Testschule Echt“), Probedaten entfernen, freigeben → Import der SchILD-Musterdaten →
Update, Volltest und Rücksicherung mit Schlüssel, `vertretung probebetrieb` (muss abgelehnt werden). Vor dem Kündigen:
„Betriebssystem neu installieren“. Einzelheiten: Testanleitung EB-E.

## Aufbau auf dem Server

| Ort | Inhalt |
|---|---|
| `/opt/vertretung/quelle` | Klon des Repos (root; nur `VertretungApi/`) |
| `/opt/vertretung/versionen/<zeit>_<commit>/` | gebaute Version: `app/` (Programm), `betrieb/` (Skripte und Units desselben Commits), `COMMIT`, `STAND` |
| `/opt/vertretung/aktuell` | Verweis auf die laufende Version |
| `/etc/vertretung/appsettings.Production.json` | Einstellungen und Schlüssel (root:vertretung, 640) – per `VERTRETUNG_EINSTELLUNGEN` |
| `/etc/vertretung/sicherung.conf`, `sicherung-passphrase`, `pgpass`, `adresse`, `zweig` | Sicherung (mit `SICHERUNG_EMPFAENGER`), Datenbankpasswort, Adresse, Zweig (fehlt = master) |
| `/var/backups/vertretung` | Sicherungen und Vermerke (nur `vertretung`) |
| `/etc/caddy/Caddyfile` | aus `Caddyfile.vorlage` (ohne Zugriffsprotokoll, ohne die Köpfe `Server` und `Via`); ein Update ändert sie nicht – eine neue Vorlage übernimmt `vertretung adresse <jetzige adresse>` |

**Einstellungen ändern** (z. B. Schuladressen für die Tests der Adressbeschränkung): `nano /etc/vertretung/appsettings.Production.json`
→ speichern → `vertretung neustart` (meldet Tippfehler aus der Startprüfung). Schulwerte (Name, Fristen …) stehen in der
App unter „Einstellungen“, nicht in der Datei. Die Betriebsart nur mit `vertretung echtbetrieb` bzw. `vertretung
probebetrieb` umstellen.

Sicherheit: Der Dienst läuft ohne Rechte nur auf `127.0.0.1:5080`; nach außen geht es nur über Caddy (HTTPS). PostgreSQL hört
nur auf localhost. Gebaut wird als `vertretung-bau` in dessen eigenem Ordner; root übernimmt nur das fertige Programm, und
die Skripte, die root ausführt, kommen nur aus dem Klon von root. Logs: Journal 30 Tage, Caddy ohne Zugriffsprotokoll.

## SSH-Schlüssel

Schlüssel im hPanel hinterlegen, die Anmeldung vom PC aus testen (`ssh root@<adresse>`), erst dann
`vertretung ssh-passwort-aus`. Das Browser-Terminal (Webkonsole) von Hostinger meldet sich mit einem eigenen, vorübergehenden
Schlüssel an und geht danach weiter (root bleibt mit Schlüssel erlaubt). Dieser Schlüssel steht in
`/root/.ssh/authorized_keys` mit dem Kommentar `hostinger-managed-key`; er bleibt dort stehen und gilt nur bis zu seiner
Ablaufzeit (`expiry-time="…"`). Rückgängig: `/etc/ssh/sshd_config.d/01-vertretung.conf` löschen, `systemctl reload ssh`.

**Unter Windows:** Die Passphrase des SSH-Schlüssels **tippen, nie einfügen** – `ssh` und `ssh-keygen` nehmen eingefügte
Passphrasen falsch an (Windows Terminal wie klassisches Fenster). Den Schlüssel gleich nach dem Anlegen prüfen:
`ssh-keygen -y -f <schlüsseldatei>` zeigt den öffentlichen Schlüssel nur bei richtiger Passphrase. Dasselbe gilt für das
Kennwort des Sicherungsschlüssels: tippen.

## Prüfwerkzeuge

`apt-get install -y shellcheck`, dann
`shellcheck -S warning -x /opt/vertretung/aktuell/betrieb/*.sh /opt/vertretung/aktuell/betrieb/vertretung` → ohne
Meldung, Rückgabe 0 (die deutschen Anführungszeichen sind je Datei mit `disable=SC1111` erlaubt).
`systemd-analyze security vertretung` → etwa 2.9 („OK“).

## Neu aufbauen

hPanel → VPS → „Betriebssystem neu installieren“ (Ubuntu 24.04 ohne Panel) → die zwei Zeilen oben. Alles entsteht neu
(neue Schlüssel, neue Datenbank, neue Passphrase – alte gpg-Sicherungen lassen sich nur mit der alten Passphrase öffnen,
age-Sicherungen mit dem privaten Schlüssel). **Let's Encrypt** stellt für **denselben Namen höchstens 5 Zertifikate in 7
Tagen** aus – also höchstens etwa fünf Neuaufbauten je Woche mit derselben Adresse.

## Typische Meldungen

- **`fail: … Failed executing DbCommand` (`__EFMigrationsHistory`) beim allerersten Start** – erwartet (leere Datenbank),
  kein Fehler. Danach steht „Datenbank auf den neuesten Stand gebracht: …“ mit allen Migrationen.
- **„https://… antwortet nicht“** – der Name zeigt nicht auf den Server (DNS), Port 80/443 ist zu (Firewall im hPanel an?),
  oder Let's Encrypt hat eine Mengengrenze erreicht (bei sslip.io häufig, weil sich alle Nutzer den Namen teilen). Log:
  `vertretung log caddy`; anderen Namen: `vertretung adresse <name>`.
- **„Die API startet nicht“** – die Zeilen darunter stammen aus der Startprüfung bzw. dem Log (oft ein Tippfehler in der
  Einstellungsdatei); nach der Korrektur `vertretung neustart`. `systemctl status vertretung` zeigt dann
  `status=78/CONFIG` – bei diesen Fehlern startet systemd die API absichtlich **nicht** immer wieder neu.
- **„PROBEBETRIEB VERWEIGERT“** (`vertretung log`) – die Einstellungsdatei steht auf Probebetrieb, die Datenbank enthält aber
  echte Daten. Zurück: `vertretung echtbetrieb` (bzw. von Hand `Betrieb:Probebetrieb = false`, `vertretung neustart`).
- **„Es läuft schon ein anderer Vorgang“** – Installieren, Update, Zurück, Zurückspielen, Umstellen und Schlüssel laufen nie
  gleichzeitig.
- **„Entschlüsseln fehlgeschlagen – Kennwort falsch …“** – Kennwort des Sicherungsschlüssels tippen (nicht einfügen); passt
  der Schlüssel zur Sicherung? (`vertretung status` zeigt den Anfang des öffentlichen Schlüssels.)
- **Neustart nötig** (`vertretung status`) – nach Kernel-Updates; geschieht automatisch um 04:30.
