# Server einrichten und betreiben – Anleitung für Schulen

**Stundenplanprogramm mit Vertretungsmodul und digitalem Klassenbuch** · Version 1.0, Stand Dezember 2026 · geprüft auf einem
Testserver (Hostinger KVM 1, Ubuntu 24.04): Installation, Probebetrieb, Umstellung auf Echtbetrieb mit den SchILD-Musterdaten des
Landes, Sicherung, Rücksicherung und Update. Rückmeldungen bitte an die Entwicklung (Issues im Projekt auf GitHub).

Diese Anleitung führt Sie vom leeren Konto bei einem Server-Anbieter bis zum laufenden Betrieb mit echten Daten. Sie ist für
die Person geschrieben, die in der Schule den Server betreut (Admin, IT-Beauftragte:r oder ein Dienstleister). Sie brauchen
**keine Linux-Kenntnisse** – nur Browser, Windows und Kopieren/Einfügen. Teil 1 richtet sich an Schulleitung und
Datenschutzbeauftragte:n (DSB).

Was es noch nicht gibt, steht als **„folgt“** an der Stelle, an der es später hingehört (Übersicht in Anhang E).

**Erst einmal nur ansehen?** Alle Teile des Programms – auch App und Klassenbuch – lassen sich ohne gemieteten Server mit
Testdaten auf einem Windows-Rechner ausprobieren: Anleitung [„Lokal ausprobieren“](Lokal_ausprobieren.md) (Downloads
[`Stundenplan-Testserver.zip`](https://github.com/schulsoftware-KI/Stundenplanprogramm/releases/latest/download/Stundenplan-Testserver.zip) und
[`Stundenplan-Desktop.zip`](https://github.com/schulsoftware-KI/Stundenplanprogramm/releases/latest/download/Stundenplan-Desktop.zip)).

---

## Inhalt

- [0 Auf einen Blick](#0-auf-einen-blick)
- [1 Vorher klären (Schulleitung, DSB)](#1-vorher-klären-schulleitung-dsb)
- [2 Server mieten](#2-server-mieten)
- [3 Installieren](#3-installieren)
- [4 Erste Anmeldung in der App](#4-erste-anmeldung-in-der-app)
- [5 Desktop verbinden](#5-desktop-verbinden)
- [6 Probebetrieb](#6-probebetrieb)
- [7 SSH vom PC und Sicherungsschlüssel](#7-ssh-vom-pc-und-sicherungsschlüssel)
- [8 Umstellung auf Echtbetrieb](#8-umstellung-auf-echtbetrieb)
- [9 Laufender Betrieb](#9-laufender-betrieb)
- [10 Ende und Notfall](#10-ende-und-notfall)
- [Anhang A – Befehle](#anhang-a--befehle)
- [Anhang B – Meldungen und was zu tun ist](#anhang-b--meldungen-und-was-zu-tun-ist)
- [Anhang C – Begriffe](#anhang-c--begriffe)
- [Anhang D – Notizblatt „Was liegt wo“](#anhang-d--notizblatt-was-liegt-wo)
- [Anhang E – Folgt](#anhang-e--folgt)

---

## 0 Auf einen Blick

```
  Verwaltungsrechner (Windows)            gemieteter Server (Linux)              Lehrkräfte, Schüler, Eltern
  ┌───────────────────────────┐  HTTPS   ┌──────────────────────────────┐  HTTPS  ┌─────────────────────────┐
  │ Desktop-Programm          │ ───────► │ App (API + Datenbank)        │ ◄────── │ Browser / Handy (App)   │
  │ Stundenplan, Vertretungen │  Push-   │ Sicherung jede Nacht         │         │                         │
  │ SchILD-Export, Untis      │ Schlüssel│ Befehl „vertretung …“ (root) │         │                         │
  └───────────────────────────┘          └──────────────────────────────┘         └─────────────────────────┘
```

Der **Desktop** schickt Grundplan, Vertretungen und SchILD-Daten an den **Server**; alle anderen benutzen nur die **App** im
Browser. Der Server läuft zuerst immer im **Probebetrieb** (nur erfundene Daten) und wird erst nach Teil 8 auf
**Echtbetrieb** umgestellt.

Das Programm für den Server kommt als **fertiges Paket** aus den
[Releases](https://github.com/schulsoftware-KI/Stundenplanprogramm/releases) des Projekts: Der Server lädt es selbst, prüft die
Prüfsumme und richtet es ein. Sie brauchen dafür kein GitHub-Konto und laden nichts von Hand herunter.

### Die Schritte

| | Schritt | Wer | Zeit |
|---|---|---|---|
| ☐ | **1** Vorher klären: Anbieter, Vertrag, Zuständigkeit | Schulleitung, DSB | Tage bis Wochen |
| ☐ | **2** Server mieten | Betreuer:in | 30 Min. |
| ☐ | **3** Installieren | Betreuer:in | 20 Min. (davon etwa 5 Min. warten) |
| ☐ | **4** Erste Anmeldung, zweiter Faktor | Admin | 15 Min. |
| ☐ | **5** Desktop-Programm einrichten und verbinden | Admin bzw. Vertretungsplanung | 30 Min. |
| ☐ | **6** Probebetrieb – ausprobieren | alle, die mögen | beliebig |
| ☐ | **7** SSH vom PC, Sicherungsschlüssel | Betreuer:in | 45 Min. |
| ☐ | **8** Umstellung auf Echtbetrieb | Betreuer:in + Admin | 2–3 Std. (ohne Unterlagen; davon 30–40 Min. Einstellungen mit der bzw. dem DSB) |
| ☐ | **9** Laufender Betrieb | Betreuer:in | ≈ 15 Min. je Woche; ein Programm-Update dauert unter einer Minute |

### Bereitlegen

- Ein **Windows-PC** (der Verwaltungsrechner) für das Desktop-Programm (Teil 5) und SSH (Teil 7), mit Firefox, Edge oder Chrome.
- Ein **Handy mit einer Authenticator-App** (z. B. Microsoft Authenticator) für den zweiten Faktor.
- Ein **Ort für Geheimnisse:** Passwortmanager der Schule oder ein versiegelter Umschlag im Tresor.
- **Zwei USB-Sticks** für den Sicherungsschlüssel (Teil 7).
- Ein Ordner auf dem PC **außerhalb von OneDrive**, z. B. `C:\Vertretung\Sicherung\` (Sicherungen und Schlüssel gehören nicht
  in eine Cloud).
- Das **Notizblatt** aus [Anhang D](#anhang-d--notizblatt-was-liegt-wo) (ausgedruckt oder als Datei).

### Regeln

> **Geheimnisse** – Root-Passwort, Push-Schlüssel, Passphrase der Sicherung, Startpasswörter, Kennwörter von Schlüsseln, QR-Codes
> und Wiederherstellungscodes des zweiten Faktors – gehören **nie** in einen Chat, eine E-Mail, ein Foto oder einen Screenshot.
> Steht so etwas auf dem Bildschirm: erst `clear` (Server) bzw. Fenster schließen, dann ein Bildschirmfoto.
>
> **Zwischenablage:** Windows merkt sich kopierte Texte, wenn der Zwischenablageverlauf an ist (Einstellungen → System →
> Zwischenablage). Für die Einrichtung ausschalten oder danach Win+V → „Alle löschen“. „Geräteübergreifend synchronisieren“ muss aus
> sein.
>
> **Echte Daten** (Namen von Schüler:innen, Lehrkräften, Eltern) kommen erst nach der Freigabe in Teil 8 auf den Server.

### Zwei Fenster – nicht verwechseln

| Fenster | erkennbar an | wofür |
|---|---|---|
| **Server-Konsole** (Browser-Terminal des Anbieters oder SSH) | Zeile endet mit `root@srv…:~#` | alle Befehle `vertretung …`, `bash …`, `clear` |
| **PowerShell** am PC (Start → „PowerShell“) | Zeile beginnt mit `PS C:\…>` | `ssh`, `scp`, `ssh-keygen`, `New-Item`, `Get-Content` |

Jeder Befehl dieser Anleitung steht in einem eigenen Kasten; auf GitHub kopiert die Taste oben rechts im Kasten genau diesen
Befehl. Teile in spitzen Klammern (`<adresse>`) ersetzen Sie durch Ihren Wert – ohne die Klammern.

---

## 1 Vorher klären (Schulleitung, DSB)

Diese Punkte entscheidet nicht die Technik. Sie tauchen später als **Checkliste in der App** wieder auf (Teil 8) – wer sie jetzt
klärt, ist dort schnell fertig.

### 1.1 Anbieter

Das Programm braucht einen **eigenen virtuellen Server (VPS)** mit Linux – reines Webhosting genügt nicht. Mindestkriterien für
den Echtbetrieb:

- Sitz und Rechenzentrum in Deutschland, mindestens in der EU bzw. im EWR;
- **kein Mutterkonzern in einem Drittland** (sonst drohen Herausgabepflichten nach dortigem Recht, z. B. dem US CLOUD Act);
- **Vertrag zur Auftragsverarbeitung (AV-Vertrag)** nach Art. 28 DSGVO mit Liste der Unterauftragnehmer;
- Zertifizierung nach ISO 27001 (besser auf Basis von IT-Grundschutz) oder ein BSI-C5-Testat;
- dokumentierte Löschung bei Vertragsende; Zugriff des Supports auf den Server nur nach Freigabe.

Orientierung: Datenschutzkonferenz (DSK), „Kriterien für Souveräne Clouds“. **Ob ein Anbieter diese Kriterien erfüllt, klärt die
Schule mit ihrer bzw. ihrem DSB.** In dieser Anleitung dient **Hostinger** nur als Beispiel für die Klickwege, weil das
Programm dort erprobt wurde – das ist keine Empfehlung.

**Größe:** Erprobt mit 1 vCPU, 4 GB Arbeitsspeicher, 50 GB Platte (Hostinger „KVM 1“) und den erfundenen Daten einer Schule mit
rund 1000 Schüler:innen. Für den Echtbetrieb eher 2 vCPU. Betriebssystem: **Ubuntu 24.04 LTS**.

### 1.2 Adresse

Die App und das Desktop-Programm erreichen den Server über eine **Internetadresse** – wie eine Webseite. Dafür gibt es zwei
Möglichkeiten:

- **Eigener Name der Schule**, z. B. `klassenbuch.meine-schule.de`. Dafür muss, wer die Domain der Schule verwaltet (meist der
  Schulträger oder sein IT-Dienstleister), einen Eintrag anlegen, der diesen Namen zur IP-Adresse des Servers führt (DNS-Eintrag
  vom Typ „A“). Die IP-Adresse steht erst nach dem Mieten fest (Teil 2.4). Fragen Sie am besten jetzt schon, wer das erledigt – es kann
  einige Tage dauern.
- **Name vom Anbieter** – ohne eigene Domain. Jeder gemietete Server hat schon einen Namen, bei Hostinger z. B.
  `srv123456.hstgr.cloud`. Er funktioniert sofort und kostet nichts, ist aber schwer zu merken.

Bei der Installation schlägt das Skript den Namen vom Anbieter vor. Einen eigenen Namen tippen Sie stattdessen ein (Teil 3.3).
Wechseln können Sie später noch (Teil 9.6). Dann müssen aber alle die neue Adresse benutzen, also legen Sie die Adresse am besten
vor dem Echtbetrieb fest.

**Für die Domain-Verwaltung:** A-Eintrag auf die IPv4-Adresse des Servers. Gibt es für den Namen auch einen AAAA-Eintrag (IPv6),
muss er auf die IPv6-Adresse dieses Servers zeigen – sonst bekommt der Server kein Zertifikat.

Um das **HTTPS-Zertifikat** (das Schloss im Browser) müssen Sie sich nicht kümmern: Der Server holt es bei der Installation selbst,
kostenlos (Let's Encrypt), und verlängert es von allein.

### 1.3 Sicherungen des Anbieters

Viele Anbieter sichern den ganzen Server von sich aus (Hostinger: wöchentlich). Darin stecken dann auch alle Daten der App –
unverschlüsselt aus Sicht des Anbieters und mit dessen Fristen. Die Schule entscheidet: **abschalten** (wenn möglich) oder
**ins Löschkonzept aufnehmen**. Das Programm sichert sich selbst jede Nacht verschlüsselt (Teil 7).

Warum das eine eigene Entscheidung ist, obwohl der Anbieter einen AV-Vertrag hat oder zertifiziert ist: Vertrag und Zertifikat
regeln, wie der Anbieter mit den Daten umgeht – nicht, wie lange die Schule sie aufhebt. Ein Abbild des Servers enthält auch Daten,
die in der App längst gelöscht sind (Löschfristen, Teil 8.5 Punkt 6), es ist nicht mit dem Schlüssel der Schule verschlüsselt und
lässt sich über das Konto beim Anbieter wiederherstellen. Bei Auskunft, Löschung und Kündigung gibt es dann zwei Sicherungswege.
Beides ist zulässig – bewusst entscheiden und in Punkt 4 der Checkliste eintragen.

### 1.4 Wer betreut was

Vor dem Echtbetrieb steht fest, wer zuständig ist für: **Updates von Ubuntu, PostgreSQL und Caddy** (laufen automatisch, aber
jemand schaut nach), **Updates des Programms** (nie automatisch – nur von Hand, Teil 9.2), Überwachung (läuft der Server?),
Kontrolle der Sicherung und die Kopie in der Schule – jeweils Schule, Schulträger oder Dienstleister **mit Namen**. Das ist später
Punkt 7 der Checkliste.

### 1.5 Unterlagen

Für den Echtbetrieb braucht die Schule (Punkt 7 der Checkliste): AV-Vertrag mit dem Anbieter · Eintrag im Verzeichnis der
Verarbeitungstätigkeiten · Datenschutz-Folgenabschätzung (bzw. Begründung, warum keine nötig ist) · geprüfte technische und
organisatorische Maßnahmen (TOM) des Anbieters · Datenschutzhinweise nach Art. 13 DSGVO für Schüler:innen, Eltern und Lehrkräfte ·
Dienstvereinbarung bzw. Beteiligung des Personalrats · Nutzungsordnung, auch für private Geräte (Genehmigung nach § 2 Abs. 2
VO-DV I). Dazu kommen die **Fragen an die bzw. den DSB** zu den Einstellungen der App (Punkt 6, siehe Teil 8.5).

*Folgt:* ein Datenschutz-Steckbrief und Vorlagen für diese Unterlagen.

### 1.6 Kosten

Monatliche Miete des Servers (bei Hostinger KVM 1 je nach Laufzeit etwa 5–18 € netto im Monat, Stand Ende 2026), ggf. eine
Domain. Das Programm selbst ist für Schulen kostenlos (Lizenz PolyForm Noncommercial 1.0.0 – nur nicht-kommerzielle
Nutzung; Betreuung durch Schulträger oder Dienstleister ist ausdrücklich erlaubt, siehe [`LICENSE`](../LICENSE)).

---

## 2 Server mieten

Am Beispiel **Hostinger**; bei anderen Anbietern heißen die Schritte ähnlich. Bezeichnungen im Kundenbereich (hPanel) können
sich ändern.

1. **Tarif wählen** (hostinger.com → VPS; mit vorhandenem Konto: hPanel → VPS → „VPS kaufen“) und Laufzeit. Zusatzangebote
   (Domain, E-Mail, „Daily Backup“, KI-Assistent) nicht dazunehmen, wenn sie nicht gebraucht werden.
2. **Konto anlegen** und bezahlen. Im Konto sofort den **zweiten Faktor** einschalten (Kontoeinstellungen → Sicherheit →
   Zwei-Faktor-Authentifizierung). Wiederherstellungscodes an den Ort für Geheimnisse.
3. **Server einrichten** (Assistent nach dem Kauf bzw. hPanel → VPS → „Einrichten“):
   - **Standort: Deutschland.**
   - **Betriebssystem: Ubuntu 24.04 als reines Betriebssystem** („Plain OS“) – **keine** Vorlage mit Control Panel oder App
     (kein cPanel, Plesk, CyberPanel, Coolify, Docker …). Sie belegen sonst die Ports, die das Programm braucht.
   - **Root-Passwort:** lang und zufällig, an den Ort für Geheimnisse. (Hostinger erlaubt nicht jedes Sonderzeichen.) Sie brauchen
     es nur im Notfall.
   - **SSH-Schlüssel:** jetzt überspringen – kommt in Teil 7. Bietet der Assistent schon vorhandene Schlüssel des Kontos an:
     ebenfalls überspringen.
   - **Malware-Scanner** und ähnliche Zusätze: aus.
   - Hostname so lassen (`srv….hstgr.cloud`).
4. **Übersicht des Servers** (hPanel → VPS → „Verwalten“): Hostname und IPv4-Adresse aufs **Notizblatt**.
5. **Firewall des Anbieters: aus** (hPanel → VPS → Sicherheit/Firewall → keine Regeln, nicht aktiviert). Das Programm richtet
   auf dem Server selbst eine Firewall ein (nur SSH, 80, 443).
6. **Sicherung des Anbieters** – nach der Entscheidung aus 1.3. Abschalten bei Hostinger: hPanel → Server → „Backups und
   Überwachung“ → „Snapshots und Backups“ → **„Backup-Zeitplan verwalten“** → „Automatische Backups deaktivieren“ → „Speichern“ →
   erwartet „Aktueller Backup-Zeitplan: Ausgeschaltet“. Die Werbung für tägliche Backups oben auf der Seite einfach übergehen.
   Schon vorhandene Backups bleiben – sie von Hand löschen.
7. KI-Assistenten des Anbieters (bei Hostinger „Kodee“ bzw. „Agent“, auch der Knopf unten rechts im Browser-Terminal) für diesen
   Server **nicht** benutzen – sie bekämen Zugriff auf den Server.

Eigene Domain? Jetzt den DNS-Eintrag (A-Eintrag auf die IPv4-Adresse) setzen lassen – bis er überall bekannt ist, kann es dauern.

---

## 3 Installieren

### 3.1 Konsole öffnen

**Weg 1 – Browser-Terminal (empfohlen für den Anfang):** hPanel → VPS → „Verwalten“ → **„Browser-Terminal“** (bei Hostinger auch
„Webkonsole“). Es öffnet sich ein schwarzes Fenster, angemeldet als `root` – ohne Passwort.

**Weg 2 – SSH vom PC:** erst nach Teil 7.1 (SSH-Schlüssel). Für die Installation reicht Weg 1.

**Einfügen in das Browser-Terminal:** Rechtsklick → **„Einfügen“** (**nicht** Strg+V – das geht dort nicht). **Kopieren** aus
dem Browser-Terminal: markieren, dann Strg+Umschalt+C bzw. Rechtsklick → „Kopieren“. Text aus einem PowerShell-Fenster kommt manchmal nur als `^V` an – dann über den Editor gehen
(Text im Editor markieren, Strg+C, im Browser-Terminal Rechtsklick → „Einfügen“). Hängt das Fenster danach (`^M`): Strg+C, dann
`stty sane` eintippen und Enter.

Kurzer Test – zeigt Namen, Datum und Ubuntu-Version:

```bash
hostname -f; date; lsb_release -ds
```

→ `srv….hstgr.cloud`, das Datum und `Ubuntu 24.04.x LTS`.

Die Begrüßung beim Anmelden nennt manchmal ein neues Ubuntu („New release … Run 'do-release-upgrade' …“) und Updates über „ESM“.
**`do-release-upgrade` nicht ausführen** – ein Wechsel der Ubuntu-Version braucht eine eigene Anleitung; der ESM-Hinweis ist
Werbung und kann übergangen werden. Die normalen Sicherheitsupdates laufen von selbst (Teil 9.1).

### 3.2 Installation starten

Zwei Zeilen, **nacheinander** – zuerst das Skript des neuesten Releases laden (keine Ausgabe ist richtig):

```bash
curl -fsSLO https://github.com/schulsoftware-KI/Stundenplanprogramm/releases/latest/download/installieren.sh
```

Starten:

```bash
bash installieren.sh
```

Das Skript kennt sein Paket: Es lädt `vertretung-server-<version>.tar.gz` aus demselben Release, prüft die Prüfsumme und
richtet dann alles ein. Auf dem Server wird nichts gebaut.

> **Anderer Stand (nur für Tests):** Ein **Vorab-Release** (Name mit Bindestrich, z. B. `v1.1.0-rc.1`) lädt man über seinen
> Namen – zwei Zeilen, nacheinander, `<version>` ersetzen:
>
> ```bash
> curl -fsSLO https://github.com/schulsoftware-KI/Stundenplanprogramm/releases/download/<version>/installieren.sh
> ```
>
> ```bash
> bash installieren.sh
> ```
>
> Der Server folgt danach dem Kanal „vorab“ (Teil 9.2). Bau aus dem Quellcode statt Paket: `VertretungApi/Betrieb/linux/LIESMICH.md`.

> **Pakete von einer anderen Quelle** (z. B. ein Server des Schulträgers, der die Releases spiegelt): Das Skript von dort laden
> und mit der Quelle starten – ohne `--paketquelle` sucht es die Pakete auf GitHub:
>
> ```bash
> bash installieren.sh --paketquelle https://<quelle>
> ```
>
> Die Quelle braucht dieselbe Ordnung wie die Releases: `<quelle>/<version>/vertretung-server-<version>.tar.gz` und
> `<quelle>/<version>/SHA256SUMS`, dazu `<quelle>/stabil.txt` bzw. `vorab.txt` mit dem Namen des neuesten Pakets. Sie steht danach in
> `/etc/vertretung/paketquelle` (später nur dort von Hand zu ändern).

### 3.3 Die drei Fragen

1. **„Diesen Stand installieren? [j/N]“** – darüber stehen „Lade vertretung-server-… “ mit einem Fortschrittsbalken, „✓ Prüfsumme
   in Ordnung (SHA-256 …)“ und „Paket: v… · <Kurzform des Commits> · <Datum>“. `j` und Enter. (Bei Großbuchstaben in eckigen
   Klammern ist das die Vorgabe, wenn Sie nur Enter drücken – hier also „nein“.) Passt die Prüfsumme nicht, bricht das Skript ab,
   bevor es etwas installiert – dann einfach noch einmal laden.
2. **Adresse** (Schritt „3/15 Adresse“) – das Skript zeigt die öffentliche IPv4-Adresse und einen **Vorschlag**: den Namen des
   Servers beim Anbieter oder, wenn der nicht passt, einen Namen über `sslip.io`. Haben Sie eine eigene Domain mit DNS-Eintrag,
   tippen Sie sie ein; sonst **Enter** für den Vorschlag. Erwartet: „✓ … zeigt auf diesen Server“. Zeigt der Name noch nicht
   hierher, fragt es „Trotzdem nehmen …?“ – bei einem gerade erst angelegten DNS-Eintrag `j`, sonst `n` und den Namen prüfen.
3. **„SSH-Passwortanmeldung abschalten …? [j/N]“** (Schritt „14/15 SSH“) – kommt, sobald ein SSH-Schlüssel hinterlegt ist; bei
   Hostinger also **immer**, weil das Browser-Terminal selbst einen Schlüssel einträgt. Jetzt **`n`** (das kommt in Teil 7.2).

Dazwischen läuft alles allein: 15 Schritte, **etwa 5 Minuten** (Updates des Systems, Pakete, Programm, Datenbank, Firewall,
HTTPS, Sicherung). Nichts tippen, Fenster offen lassen.

### 3.4 Was am Ende einmal angezeigt wird

In einem Kasten (zwischen zwei Linien):

- **Adresse** – `https://…` → aufs Notizblatt.
- **Push-Schlüssel** – verbindet den Desktop mit dem Server (Teil 5) → an den Ort für Geheimnisse.
- **Passphrase der Sicherung** – öffnet die Sicherungen bis zur Umstellung auf den Sicherungsschlüssel (Teil 7) → an den Ort für
  Geheimnisse.

Darunter: „Erstes Admin-Konto (Benutzername admin) – das Startpasswort steht nur hier:“ mit dem **Startpasswort** → aufschreiben
(nur bis zur ersten Anmeldung gebraucht).

Zum Übernehmen: markieren, Strg+Umschalt+C, im Passwortmanager einfügen. **Kein Foto, kein Screenshot.** Push-Schlüssel und
Passphrase zeigt `vertretung schluessel` später noch einmal; das Startpasswort nicht (dann: neues mit `vertretung admin-anlegen`).

Am Ende: „✓ Fertig (n Änderung(en)).“ und „Nächste Schritte: Browser → https://…“. Jetzt den Bildschirm leeren:

```bash
clear
```

Und einmal den Zustand ansehen:

```bash
vertretung status
```

→ „✓ Dienst läuft“, Version, „Bezug: Pakete, Kanal stabil (Paket v…, gebaut aus master)“, „Betriebsart: Probebetrieb (nur
Pseudodaten)“, „✓ https://…: ok“, Zertifikat, Datenbank, Sicherung, Platz, Firewall. Paket (z. B. `v1.0.0`) und Datum aufs
Notizblatt.

**Noch einmal starten** (`bash installieren.sh`) ist ungefährlich: Ein zweiter Lauf ergänzt nur, was fehlt – keine neuen
Schlüssel, keine neue Datenbank, kein neues Admin-Konto.

**Klappt HTTPS nicht** („HTTPS steht noch nicht“): siehe [Anhang B](#anhang-b--meldungen-und-was-zu-tun-ist), „https://… antwortet
nicht“.

---

## 4 Erste Anmeldung in der App

1. Browser: die Adresse aus 3.4. Oben steht das Band **„Probebetrieb – nur Testdaten“**.
2. Anmelden als `admin` mit dem Startpasswort → **eigenes Passwort** festlegen (lang; an den Ort für Geheimnisse).
3. **Zweiten Faktor einrichten** – für Admins Pflicht. QR-Code mit der Authenticator-App scannen, Code eingeben.
   **Wiederherstellungscodes** an den Ort für Geheimnisse. Kein Screenshot vom QR-Code.
4. Kontomenü → **„Einstellungen“**: Name der Schule und die übrigen Werte. Jede Einstellung erklärt sich selbst (Hilfetext,
   Standard); Einstellungen mit Datenschutzwirkung haben eine **Frage an die bzw. den DSB** und das Feld „abgestimmt am / mit“ –
   das wird in Teil 8 gebraucht.
5. Ein **zweites Admin-Konto** für eine Vertretung ist sinnvoll (Kontomenü → Konten verwalten → „Neues Konto“, Rolle „Verwaltung
   (Admin)“). Fällt ein Admin aus, geht es über `vertretung admin-anlegen` auf dem Server weiter (Teil 9.5).

Hilfe zu jeder Seite gibt der Knopf **„?“**; alle Themen stehen im Kontomenü unter „Hilfe“.

*Folgt:* eine Anleitung für Admins (Einstellungen, Konten, Rechte, Jahresablauf).

---

## 5 Desktop verbinden

### 5.0 Desktop-Programm auf dem Verwaltungsrechner

**Wo:** auf dem Verwaltungsrechner der Schule (Windows 10 oder 11), an dem die Vertretungsplanung arbeitet. Derselbe Rechner bekommt
später den SchILD-Schlüssel für echte Daten (8.3). Plan- und Vertretungsdateien gehören **nicht** in einen Cloud-Ordner (OneDrive,
Teams …).

**Wann:** vor 5.1 – also nach der ersten Anmeldung in der App.

**Wie:**

1. [`Stundenplan-Desktop.zip`](https://github.com/schulsoftware-KI/Stundenplanprogramm/releases/latest/download/Stundenplan-Desktop.zip) herunterladen (immer die neueste Version; ältere
   stehen unter [Releases](https://github.com/schulsoftware-KI/Stundenplanprogramm/releases)). Eine .NET-Installation ist nicht nötig.
2. Rechtsklick → **„Alle extrahieren…“** → einen Ordner außerhalb von OneDrive wählen, z. B. `C:\Stundenplan\Desktop`.
3. **`Stundenplan V4.exe`** starten. Fragt Windows nach („Der Computer wurde durch Windows geschützt“): „Weitere Informationen“ →
   „Trotzdem ausführen“.
4. Knopf **1** → die Plandatei der Schule öffnen (bzw. den Plan aus Untis mit Knopf 3 einlesen) – Einzelheiten in der
   [Anleitung für die Vertretungsplanung](Anleitung_Vertretungsplaner.docx).

Bei einem neuen Programm-Update (Teil 9.2) das Zip neu herunterladen und in denselben Ordner entpacken („Dateien ersetzen“); die
Plandateien liegen woanders und bleiben unberührt.

### 5.1 Schuljahreskalender

Der Vertretungseditor öffnet sich erst, wenn es einen Kalender für das Schuljahr gibt. Hauptfenster → **„22. Vertretung:
Schuljahreskalender“** → Schuljahr prüfen → **„Erster Schultag:“** und **„Letzter Schultag:“** wählen (das Datumsfeld schlägt den
aktuellen Monat vor – Datum im Feld prüfen) → **„Feiertage + NRW-Ferien importieren“** → **„Speichern und schließen“**. „Ferien-JSON
wählen …“ braucht es nur, wenn der Kalender keine Ferien-Quelle findet. Bewegliche Ferientage trägt die Schule selbst ein.

**Ferientermine:** Sie kommen aus der Datei `ferien_nrw.json`, die im Desktop-Zip neben `Stundenplan V4.exe` liegt – die amtlichen NRW-Ferien bis zum Schuljahr 2029/30 (für 2029/30 bisher ohne Sommerferien). Bewegliche Ferientage sind nicht enthalten. Bei einem Programm-Update kommt die Datei neu mit. Vorrang hat eine `ferien_nrw.json` neben der Plandatei oder eine mit „Ferien-JSON wählen …“ gewählte Datei – liegt dort eine ältere, ersetzen Sie sie. Für ein Schuljahr ohne Eintrag ergänzt der Import nur die Feiertage und weist darauf hin.

### 5.2 Verbindung anlegen

1. Hauptfenster → **„24. Vertretungseditor“** → **„Server verbinden…“**.
2. **„Neu…“** → Name der Verbindung, z. B. `Schulserver` (1–30 Zeichen: Buchstaben, Ziffern, Leerzeichen, `-`, `_`).
3. Rechts **„Adresse:“** `https://<adresse>` · **„Schlüssel:“** den Push-Schlüssel (Feld zuerst anklicken, dann einfügen –
   „Nur den Schlüssel selbst einfügen.“). Auf dem Server zeigt ihn `vertretung schluessel`.
4. **„Verbindung testen“** → vier Zeilen:
   „1. Lebenszeichen: ok …“ · „2. Schule: …“ · „3. Schlüssel: gültig.“ · „4. Betriebsart: Probebetrieb – nimmt nur Pseudodaten …“.
5. **Zuerst „Diese Verbindung benutzen“, dann OK.** Ohne den ersten Knopf bleibt die bisherige Verbindung aktiv. Der Schlüssel
   liegt danach verschlüsselt für Ihren Windows-Benutzer auf diesem Rechner – nicht in der Datei neben dem Plan. Löschen Sie ihn überall
   sonst (Zettel, Nachricht, Zwischenablage).

Die Werkzeugleiste des Vertretungseditors (ebenso das SchILD- und das Untis-Fenster) zeigt jetzt „veröffentlicht nach: …“ in der
**Farbe der Betriebsart**:

| Farbe | Bedeutung |
|---|---|
| grau | Entwicklung (nur auf einem Entwicklungsrechner) |
| **violett** „(Probebetrieb)“ | Server im Probebetrieb – nur erfundene Daten |
| **weiß auf Dunkelrot „ECHTBETRIEB – veröffentlicht nach: …“** | echte Lehrkräfte, Schüler:innen und Eltern sehen, was gesendet wird |
| orange | Betriebsart noch nicht festgestellt („Verbindung testen“) oder ein Problem |

### 5.3 Grundplan veröffentlichen

Im Vertretungseditor unter „Plan:“ den Plan der Schule wählen → **„Grundplan veröffentlichen…“** → „gilt ab“ = **erster Schultag**
des Schuljahres (sonst bleiben die Wochen davor in der App leer). Das schickt den Kalender mit. Einzelheiten:
[Anleitung für die Vertretungsplanung](Anleitung_Vertretungsplaner.docx), Teil 4.

> **Grundplan oder „Online veröffentlichen“?**
> **„Grundplan veröffentlichen…“** schickt den regulären Stundenplan samt Kalender mit einem Datum „gilt ab“ – selten: bei der
> Einrichtung, zum Schuljahr bzw. Halbjahr, bei einem neuen oder geänderten Plan und nach „Probedaten entfernen“ (8.4).
> **„Online veröffentlichen“** bzw. **„Zeitraum veröffentlichen…“** schickt die Änderungen eines Tages bzw. Zeitraums (Vertretung,
> Entfall, Raum) – täglich. Ohne Grundplan zeigt die App keine Stunden; „Online veröffentlichen“ ersetzt ihn nicht.

---

## 6 Probebetrieb

Im Probebetrieb nimmt der Server **nur erfundene Daten** an (SchILD-Daten nur mit dem Kennzeichen „Pseudodaten“; ein echter
SchILD-Export wird abgelehnt). Alles andere funktioniert wie später: Anmeldung, zweiter Faktor, HTTPS, Sicherung, Updates.

- **Pseudodaten:** im Vertretungseditor „SchILD-Daten…“ → „Pseudo-Export erzeugen…“ → Ordner → „Prüflauf“ → Reiter „Import“ →
  „Vorschau berechnen“ → „Importieren…“. Danach gibt es erfundene Schüler:innen, Klassen und Kurse.
- **Ausprobieren lassen:** Kolleg:innen bekommen Konten mit einem Kürzel aus Ihrem Plan, **nie** mit echten Namen; in Textfelder
  keine echten Namen oder Vorfälle. Beim Anlegen (Konten verwalten → „Neues Konto“): für eine Klassenleitung die Rolle
  **„Klassenleitung“** wählen – erst dann erscheint „Zuständig für Klasse“. Stufenkoordination: Rolle „Stufenkoordination“,
  Zuständigkeit als Jahrgänge, z. B. `05, 06` (Unterstufe) oder `07, 08, 09, 10` (Mittelstufe). Prüfen: In der Liste steht neben dem
  Kürzel der Name der Lehrkraft – sonst ist das Kürzel vertippt.
- **Testkonten:** Konten verwalten → „Sammelanlage“ → **„Testkonten anlegen“** legt je ein Konto für eine Lehrkraft, eine
  Klassenleitung, eine Schülerin bzw. einen Schüler und die Eltern an (`test-…`, ein gemeinsames Startpasswort) – nur im
  Probebetrieb.
- Der Probebetrieb kann beliebig lange dauern. Teil 7 lässt sich schon jetzt erledigen.
- Wer das Programm nur kennenlernen will, kann das auch ohne Server tun: [„Lokal ausprobieren“](Lokal_ausprobieren.md).

---

## 7 SSH vom PC und Sicherungsschlüssel

**Worum es geht:** Bisher haben Sie den Server nur über das Browser-Terminal des Anbieters bedient. Für den Betrieb müssen Sie
außerdem **Dateien vom Server auf den PC holen** – den Sicherungsschlüssel (7.4) und Kopien der Sicherung (7.5). Dafür gibt es zwei
Werkzeuge, die Windows 10 und 11 schon mitbringen (nichts zu installieren):

- **SSH** („Secure Shell“) ist eine **verschlüsselte Verbindung** von Ihrem PC zum Server. Mit `ssh root@<adresse>` öffnen Sie in der
  PowerShell eine Server-Konsole – wie das Browser-Terminal, nur vom eigenen PC aus.
- **scp** („secure copy“) **kopiert Dateien** über diese Verbindung, z. B. vom Server auf den PC. Die Zeile hat immer die Form
  `scp <von> <nach>`; ein Pfad auf dem Server beginnt mit `root@<adresse>:`, ein Pfad am PC sieht aus wie gewohnt (`C:\…`).

Damit sich nicht jeder mit dem Root-Passwort per SSH anmelden kann, melden Sie sich mit einem **SSH-Schlüssel** an statt mit einem
Passwort. Er besteht aus zwei Dateien: dem **privaten Schlüssel**, der nur auf Ihrem PC liegt und mit einer **Passphrase** (einem
Kennwort) geschützt ist, und dem **öffentlichen Schlüssel**, den Sie beim Server hinterlegen. Bild: Der öffentliche Schlüssel ist ein
Schloss, das Sie am Server anbringen; öffnen kann es nur, wer den passenden privaten Schlüssel und dessen Passphrase hat.

**Ablauf von Teil 7:** Schlüssel am PC erzeugen und beim Anbieter hinterlegen, Anmeldung testen (7.1) → Anmeldung mit Passwort
abschalten (7.2) → Sicherungsschlüssel erzeugen und mit `scp` abholen (7.3, 7.4) → eine Kopie der Sicherung holen (7.5). Sie
arbeiten dabei in **zwei Fenstern** (Teil 0, „Zwei Fenster“): Befehle `vertretung …` in der Server-Konsole, `ssh-keygen`, `ssh`,
`scp` in der PowerShell am PC.

### 7.1 SSH-Schlüssel am PC

Normales PowerShell-Fenster (Start → „PowerShell“). Schlüssel erzeugen (`ssh-keygen` legt beide Dateien an):

```powershell
ssh-keygen -t ed25519 -C "vertretung-server"
```

- „Enter file in which to save the key“ → **Enter** (Standardort `C:\Users\<Benutzer>\.ssh\id_ed25519`). Fragt es „Overwrite?“, gibt
  es schon einen Schlüssel – dann `n` und den vorhandenen benutzen. Er darf auch von einem anderen Dienst stammen; der Kommentar am
  Ende ist egal.
- **Passphrase** zweimal – **tippen, nie einfügen**: Unter Windows nehmen `ssh` und `ssh-keygen` eingefügte Passphrasen falsch
  an. Nehmen Sie eine tippbare, z. B. mehrere Wörter mit Bindestrich. An den Ort für Geheimnisse.

Sofort prüfen (zeigt den öffentlichen Schlüssel nur bei richtiger Passphrase):

```powershell
ssh-keygen -y -f "$env:USERPROFILE\.ssh\id_ed25519"
```

→ eine Zeile `ssh-ed25519 AAAA… vertretung-server`. Die Datei `id_ed25519` (ohne `.pub`) ist **privat** und bleibt auf diesem PC.

Fragt der Befehl **nicht** nach einer Passphrase, hat der (vorhandene) Schlüssel keine – dann eine setzen (wirkt auch für andere
Dienste, die diesen Schlüssel benutzen):

```powershell
ssh-keygen -p -f "$env:USERPROFILE\.ssh\id_ed25519"
```

Beim Anbieter hinterlegen: hPanel → VPS → „Verwalten“ → Einstellungen → **„SSH-Schlüssel“** → **„SSH-Schlüssel hinzufügen“** →
**„Neuen SSH-Schlüssel erstellen“** (das erzeugt keinen Schlüssel, es öffnet nur das Formular) → Dialog „SSH-Schlüssel hinzufügen“
mit einem Feld „SSH-Schlüsselinhalt“. **Erst jetzt** den öffentlichen Schlüssel in die Zwischenablage legen:

```powershell
Get-Content "$env:USERPROFILE\.ssh\id_ed25519.pub" | Set-Clipboard
```

Feld anklicken, Strg+V (im Browserformular geht das), **„Speichern“**. Der Server braucht keinen Neustart; ein offenes
Browser-Terminal kann sich dabei schließen – einfach neu öffnen.

Anmelden vom PC (`<adresse>` ersetzen):

```powershell
ssh root@<adresse>
```

Beim ersten Mal: „Are you sure you want to continue connecting“ → `yes`. Passphrase **tippen**. Es erscheint `root@srv…:~#` – ab
jetzt geht alles auch hier statt im Browser-Terminal. Abmelden mit `exit`.

### 7.2 SSH nur noch mit Schlüssel

Erst wenn 7.1 geklappt hat – in der Server-Konsole:

```bash
vertretung ssh-passwort-aus
```

Es zeigt die hinterlegten Schlüssel. Darunter steht der vorübergehende Schlüssel des Browser-Terminals – zu erkennen an
`expiry-time=` und `(RSA)` – er bleibt, das Browser-Terminal geht weiter. Rückfrage mit `j` bestätigen. Danach kann sich niemand mehr
mit dem Root-Passwort per SSH anmelden.

### 7.3 Sicherung – wie sie funktioniert

Der Server sichert die Datenbank **jede Nacht um 01:30** und hebt die Sicherungen **30 Tage** auf
(`/var/backups/vertretung`).

- **Nach der Installation** sind sie mit der Passphrase verschlüsselt, die auch auf dem Server liegt („gpg“) – gut genug für den
  Probebetrieb.
- **Für den Echtbetrieb** stellen Sie auf einen **Sicherungsschlüssel** um („age“): Der Server bekommt nur den **öffentlichen**
  Schlüssel. Jede Sicherung wird **vor** dem Verschlüsseln probeweise zurückgespielt und gezählt, dann verschlüsselt – danach kann
  der Server sie selbst nicht mehr lesen. Öffnen kann sie nur der **private** Schlüssel, und der liegt offline in der Schule.

> **Ohne privaten Schlüssel UND sein Kennwort ist keine Sicherung mehr lesbar.** Zwei Kopien an getrennten Orten, das Kennwort
> getrennt davon.

### 7.4 Sicherungsschlüssel erzeugen

Am PC vorher den Zielordner anlegen (PowerShell, nie OneDrive):

```powershell
New-Item -ItemType Directory -Force -Path C:\Vertretung\Sicherung
```

In der Server-Konsole:

```bash
vertretung sicherungsschluessel
```

1. Es erklärt, was passiert, und **age fragt zweimal nach einem Kennwort** für den privaten Schlüssel (Eingabe unsichtbar). Lang,
   z. B. fünf zufällige Wörter, **tippen** – und **nicht leer lassen** (sonst erzeugt age selbst eins und zeigt es an). An den Ort
   für Geheimnisse.
2. „✓ Öffentlicher Schlüssel eingetragen …“ und „✓ Privater Schlüssel (mit Kennwort verschlüsselt): /root/sicherungsschluessel_<datum_uhrzeit>.age“.
3. Es legt gleich eine Sicherung an und macht den **Volltest**: Kennwort noch einmal tippen → „✓ Volltest in Ordnung – Schlüssel
   und Kennwort passen.“ (bis zu drei Versuche).
4. Es zeigt eine Zeile zum Abholen mit `scp` (Zielordner `C:\Vertretung\Sicherung\` – haben Sie einen anderen angelegt, ersetzen
   Sie ihn). Die Frage „Abgeholt und Kopie geprüft?“ jetzt **noch nicht** beantworten.

Am PC (zweites Fenster, PowerShell) – Dateinamen aus der Zeile des Servers übernehmen. Die Zeile heißt: kopiere **von** der Datei
`/root/sicherungsschluessel_<datum_uhrzeit>.age` auf dem Server (`root@<adresse>:`) **nach** `C:\Vertretung\Sicherung\` auf diesem PC. `scp`
fragt nach der **Passphrase Ihres SSH-Schlüssels** (tippen) und zeigt beim Kopieren eine Zeile mit 100 %:

```powershell
scp root@<adresse>:/root/sicherungsschluessel_<datum_uhrzeit>.age C:\Vertretung\Sicherung\
```

Prüfen – die erste Zeile der Datei:

```powershell
Get-Content C:\Vertretung\Sicherung\sicherungsschluessel_<datum_uhrzeit>.age -TotalCount 1
```

→ `-----BEGIN AGE ENCRYPTED FILE-----`. Die Datei auf **zwei USB-Sticks** kopieren (getrennt aufbewahren, z. B. Tresor der
Schulleitung und Sekretariat), das Kennwort getrennt davon.

Zurück in der Server-Konsole die Frage „Abgeholt und Kopie geprüft?“ mit `j` → „✓ Privater Schlüssel auf dem Server gelöscht.“

Ab jetzt ist jede nächtliche Sicherung eine age-Sicherung. `vertretung status` zeigt „Sicherung: age – öffentlicher Schlüssel
age1…“. Die Rückweg-Sicherungen vor Updates bleiben gpg (damit ein Update auch ohne privaten Schlüssel zurückkann) und werden
nach 7 Tagen gelöscht.

*Notweg, wenn `scp` gar nicht geht:* Der private Schlüssel ist Text. `cat /root/sicherungsschluessel_<datum_uhrzeit>.age` zeigt ihn im
Browser-Terminal; markieren, kopieren, im Editor als Datei mit derselben Endung speichern. Für Kopien der Sicherungen selbst gibt
es keinen solchen Notweg.

### 7.5 Kopie einer Sicherung holen

Liste der Sicherungen (ohne Dateiangabe ändert der Befehl nichts):

```bash
vertretung zurueckspielen
```

Die neueste Datei `vertretung_<datum>_<zeit>.dump.age` am PC holen:

```powershell
scp root@<adresse>:/var/backups/vertretung/<datei>.dump.age C:\Vertretung\Sicherung\
```

Ohne privaten Schlüssel ist diese Datei wertlos – sie darf deshalb in der Schule auch auf einem normalen Laufwerk liegen (das
bestätigt die bzw. der DSB). Regel: **mindestens monatlich** eine Kopie holen (Teil 9). *Folgt:* ein automatischer zweiter
Speicherort.

---

## 8 Umstellung auf Echtbetrieb

**Voraussetzungen:** Teil 1 ist geklärt (mindestens Anbieter, AV-Vertrag, Zuständigkeit), Teil 7 ist erledigt, der Desktop ist
verbunden.

### 8.1 Server umstellen

In der Server-Konsole:

```bash
vertretung echtbetrieb
```

Es zeigt Version, Zweig, Betriebsart und die Zahlen der Datenbank (Konten, Admins, Pseudo- und echte Schüler, echte SchILD-Importe)
und ob die Sicherung schon mit Sicherungsschlüssel läuft. Dann: „Zum Umstellen das Wort ECHTBETRIEB eintippen (sonst Abbruch):“ →
`ECHTBETRIEB` tippen, Enter.

Es sichert („vor-echtbetrieb“), stellt um, startet neu und prüft. Erwartet: „✓ Der Server läuft im Echtbetrieb – echte Daten sind
noch NICHT freigegeben.“ Das Band in der App wechselt: Admins sehen rot „Echtbetrieb – echte Daten noch nicht freigegeben …“ mit
dem Knopf „Betrieb öffnen“.

**Zurück** geht es, solange keine echten Daten da sind: `vertretung probebetrieb`.

### 8.2 Desktop bestätigt den Wechsel

Der Desktop merkt den Wechsel erst beim nächsten Senden. Deshalb gleich nach 8.1:

1. Desktop starten, Plandatei öffnen → **„24. Vertretungseditor“**.
2. „Plan:“ prüfen → „Woche um:“ einen Schultag → **„Online veröffentlichen“**.
3. Rückfrage „Die Verbindung „…“ (…) zeigt jetzt auf einen Server im ECHTBETRIEB (bisher Probebetrieb). … Weiter senden?“ → **Ja**.
4. Die Anzeige der Verbindung wird **weiß auf Dunkelrot „ECHTBETRIEB – veröffentlicht nach: …“** – auch in „SchILD-Daten…“ und
   „Untis-Vertretungen…“. Ab jetzt nennt jede Bestätigung das Ziel mit ⚠.

Kommt keine Rückfrage, zeigt die Verbindung auf einen anderen Server: „Server verbinden…“ prüfen (5.2).

### 8.3 SchILD-Schlüssel für echte Daten

Der Desktop schickt SchILD-Daten nie im Klartext: Statt Geburtsdatum und SchILD-ID gehen nur Prüfsummen an den Server. Dafür
braucht er einen eigenen Schlüssel für echte Daten, der **auf dem Verwaltungsrechner** liegt.

Vertretungseditor → „SchILD-Daten…“ → Reiter „Import“ → **„Schlüssel für echte Daten anlegen…“**:

1. Erklärung lesen → **Speicherort** für die Sicherungsdatei wählen: ein USB-Stick oder ein Ordner außerhalb von OneDrive (bei
   einem Cloud-Ordner warnt das Programm). Datei: `SchILD-Schluessel_<Kennung>_<Datum>.schluessel`.
2. **Kennwort** zweimal (mindestens 12 Zeichen) → an den Ort für Geheimnisse.
3. Das Programm schreibt die Sicherung, liest sie zur Probe wieder ein und meldet die **Kennung** (Form `1A2B-3C4D`) → aufs
   Notizblatt.

Die Sicherungsdatei getrennt vom Verwaltungsrechner aufbewahren. Geht der Rechner kaputt, stellt sie den Schlüssel auf einem neuen
Rechner wieder her (Reiter „Import“ → „Schlüssel einlesen…“) – ohne sie passen die Daten auf dem Server nicht mehr zu den neuen
Exporten.

### 8.4 In der App: „Betrieb“

App → Kontomenü → **„Betrieb“**. Zwei Karten:

- **„Status“** – Version, Betriebsart, letzte Sicherung, letzter Rücksicherungstest, Zertifikat, freier Speicher, Hinweise der
  Startprüfung (Teil 9).
- **„Umstellung auf Echtbetrieb“** – sieben Punkte und unten „Echte Daten freigeben…“.

**Zuerst Punkt 1: „Probedaten entfernen…“** – Pflicht. Alles aus dem Probebetrieb kommt weg: Schüler:innen, Klassenbuch, Pläne,
Vertretungen, Konten (außer Admin) und Protokolle. Es bleiben nur die Admin-Konten (mit Passwort und zweitem Faktor) und die
Einstellungen. Auch **Grundpläne und Kalender** kommen weg – sie werden in 8.7 neu veröffentlicht. Der Dialog zeigt die Zahlen je
Bereich und aufklappbar „Was bleibt“; mit Ihrem Passwort → **„Endgültig entfernen“**. Das geht nur vor der Freigabe und nur,
solange keine echten Daten da sind.

### 8.5 Die Checkliste

Grün = erledigt, gelb = teilweise, grau/rot = offen. Punkte 4, 5 und 7 bestätigen Sie mit „Bestätigen…“ (später „Ändern…“);
jede Änderung steht im Protokoll der Einstellungen.

| Nr. | Punkt | gemeint ist | erledigt, wenn … |
|---|---|---|---|
| 1 | **Probedaten entfernt** (Pflicht) | 8.4 | der Knopf gelaufen ist |
| 2 | **HTTPS und Startprüfung** | die App läuft verschlüsselt, die Einstellungsdatei ist sicher | automatisch – nach der Installation in der Regel grün; sonst nennt der Punkt, was zu prüfen ist |
| 3 | **Sicherung und Rücksicherungstest** | age-Sicherung höchstens 26 Stunden alt, Volltest höchstens ein halbes Jahr alt | automatisch – nach 7.4 grün |
| 4 | **Sicherung: Schlüssel, Kopie, Anbieter** | drei Häkchen: „Schlüssel offline“ · „Kopie außerhalb“ (7.5, regelmäßig) · „Sicherung des Anbieters“ (1.3); Feld „Wo liegen Schlüssel und Kopie, wer holt die Kopie?“ – **Orte, keine Kennwörter** | bestätigt |
| 5 | **SchILD-Schlüssel für echte Daten** | 8.3; Feld „Kennung“ (freiwillig) | bestätigt |
| 6 | **Fragen an die bzw. den Datenschutzbeauftragten** | jede Einstellung mit Datenschutzwirkung hat „abgestimmt am / mit“ – **auch die, die auf Standard stehen** (unten genauer) | automatisch |
| 7 | **Zuständigkeit und Unterlagen** | sieben Häkchen (AV-Vertrag, Verzeichnis, DSFA, TOM, Art. 13, Personalrat, Nutzungsordnung – 1.5) und das Feld „Wer betreut den Betrieb?“ (1.4) | bestätigt |

**Punkt 6 genauer:** Die Karte listet alle Einstellungen mit Datenschutzwirkung, die noch nicht abgestimmt sind. **„Zu den
Einstellungen →“** (oder Kontomenü → „Einstellungen“). Bei jedem Kasten **„Frage an den DSB“**: den Wert mit der bzw. dem DSB klären,
**„Abgestimmt am“** und **„mit“** eintragen; **jede Karte mit „Speichern“ ganz unten** sichern. Die Fragen verteilen sich auf alle Karten
(Datenschutz, Sekretariat, Anmeldung, Eltern …). Danach auf „Betrieb“ nachsehen – Punkt 6 nennt die noch offenen. Zeitbedarf mit
vorbereiteten Antworten etwa 30–40 Minuten. Wer **nach der Freigabe** eine solche Einstellung ändert, stimmt sie neu ab (Punkt 6);
die Freigabe bleibt bestehen.

### 8.6 Freigabe

**„Echte Daten freigeben…“** → Dialog „Echte Daten freigeben?“ mit den offenen Punkten. Sind noch Punkte offen, braucht die Freigabe
den Haken „Ich habe die offenen Punkte zur Kenntnis genommen. Die Schule übernimmt die Verantwortung für die Freigabe …“ – die
offenen Punkte stehen dann im Protokoll und auf der Karte. Passwort → **„Echte Daten freigeben“**. Das rote Band verschwindet.

Erst ab jetzt nimmt der Server echte SchILD-Daten an. Die Checkliste bleibt sichtbar; Bestätigungen lassen sich weiter ändern.

### 8.7 Erster echter Import

1. **Desktop:** „Grundplan veröffentlichen…“ noch einmal, „gilt ab“ = erster Schultag – „Probedaten entfernen“ (8.4) hat Grundplan
   und Kalender entfernt; ohne Grundplan kann der Import die Kurse nicht zuordnen.
2. **SchILD-NRW 3:** die Textdateien der Schnittstelle in einen Ordner **außerhalb von OneDrive** exportieren (welche Dateien:
   im SchILD-Fenster des Desktops „Welche Dateien?“).
3. **Desktop:** „SchILD-Daten…“ → „Ordner wählen…“ → **„Prüflauf“** → Reiter „Zuordnung“ → Reiter „Import“: „Status abfragen“ →
   **„Änderungen gelten ab:“** → **„Vorschau berechnen“** → prüfen → **„Importieren…“**. Was die Knöpfe tun:
   - **„Prüflauf“** liest die Dateien nur auf diesem Rechner, es wird nichts gesendet. Fehler müssen weg; Warnungen und Hinweise lesen.
   - Reiter **„Zuordnung“**: Kurse, Fächer und Kürzel des Plans zu denen aus SchILD; **„Vorschläge übernehmen“**, dann
     **„Zuordnungen speichern“**. Die Ansichten zeigen Zähler; offene Zuordnungen verhindern den Import nicht – deren Teilnahmen fehlen
     dann (die Vorschau nennt die Zahl). Ein Fach ohne Unterricht im Plan ist eine Lücke im Plan, nicht im Export: im Plan ergänzen
     oder offen lassen.
   - **„Status abfragen“** zeigt Betriebsart, Freigabe, Grundpläne und Schülerzahl – erwartet grün „echte Daten freigegeben“.
   - **„Änderungen gelten ab:“** – der Stichtag. Der Server schlägt den Beginn des Abschnitts vor. Beim **ersten** Import mitten im
     Halbjahr: den Abschnitt des **laufenden** Halbjahrs exportieren und **heute** eintragen; den Beginn des nächsten Halbjahrs nur,
     wenn der Export schon das kommende Halbjahr enthält. Datum im Feld prüfen. Klassenlisten gelten ab dem Stichtag – für Tage davor
     gibt es keine Schülerliste (Fehlzeiten davor lassen sich nicht nachtragen); wer nachtragen will, wählt einen früheren Stichtag.
   - **„Vorschau berechnen“** ist ein Probelauf: Der Server rechnet aus, was sich ändern würde, **gespeichert wird nichts**. Zahlen
     und Warnungen prüfen, Abgänge einzeln bestätigen.
   - **„Importieren…“** fragt noch einmal (Ziel mit ⚠ „(Echtbetrieb)“) und speichert. Die Protokoll-Nummer steht danach in der App
     unter Konten verwalten → „SchILD“ → „SchILD-Importe“ (die Nummer zählt die Importe des Probebetriebs mit). Rückgängig nur über
     eine Rücksicherung (9.4).

   Ausführlich erklärt es das Fenster selbst: Reiter „Import“, linke Spalte „So geht der Import“.
4. **App:** Konten für Lehrkräfte und Schüler:innen anlegen und Startpasswörter verteilen (Hilfe in der App; *folgt:* Admin-Anleitung).
5. **Elternzugang** (wenn die Schule ihn anbietet): Einstellungen → Karte „Eltern“ → **„Elternzugang anbieten“** und die Bereiche,
   die Eltern sehen. Codes gibt die Klassenleitung aus: Kontomenü → „Klassenbuch“ → Reiter der Klasse → Name → **„Elternzugang …“**
   (Admin auch über Konten verwalten → Schülerkonto). Eltern geben den Code auf der Anmeldeseite unter **„Elternzugang einrichten“**
   ein – **nicht** bei „Anmelden“. Ohne „Elternzugang anbieten“ fehlt der Knopf überall.

Der Desktop schickt zu jeder Schülerin und jedem Schüler nur den **Monat der Volljährigkeit** – das Geburtsdatum bleibt auf dem
Verwaltungsrechner.

---

## 9 Laufender Betrieb

### 9.1 Routine

| Wann | Was | Wie |
|---|---|---|
| täglich | nichts – die App meldet Probleme | Admins sehen ein rotes Band, wenn die letzte Sicherung fehlt, fehlgeschlagen oder älter als 26 Stunden ist |
| wöchentlich | Zustand ansehen | App → „Betrieb“ → Karte „Status“ (alles grün?) bzw. `vertretung status` |
| monatlich | Kopie der Sicherung in die Schule | 7.5; ältere Kopien nach der Frist der Schule löschen |
| halbjährlich | **Volltest** mit dem privaten Schlüssel | 9.3 |
| bei einem neuen Paket | Programm-Update | 9.2 |
| bei Bedarf | Rücksicherung, Admin-Zugang, Adresse | 9.4–9.6 |

**Updates von Ubuntu, PostgreSQL und Caddy** laufen **automatisch**; ist ein Neustart nötig, geschieht er um **04:30**
(`vertretung status` zeigt „Neustart: nötig …“). **Updates des Programms** dagegen nie von selbst (9.2). Das HTTPS-Zertifikat erneuert sich selbst. Die **Statusseite** zeigt das Zertifikat gelb, wenn es in weniger als 21 Tagen
abläuft, und den Speicher gelb unter 15 % bzw. rot unter 5 % frei.

### 9.2 Programm-Update

Das Programm aktualisiert sich **nie von selbst** – nur mit `vertretung aktualisieren` und der Bestätigung durch den Admin. Neue
Pakete erscheinen unter [Releases](https://github.com/schulsoftware-KI/Stundenplanprogramm/releases). Wer ein GitHub-Konto hat, kann
sich benachrichtigen lassen (oben auf der Seite des Projekts „Watch“ → „Custom“ → „Releases“). Aktualisieren, wenn ein neues Paket
da ist und die Statusseite grün ist:

```bash
vertretung aktualisieren
```

Es zeigt „Bezug: Pakete, Kanal stabil“, das installierte und das neueste Paket. Gibt es nichts Neues: „✓ Dieses Paket ist schon
installiert – nichts zu tun.“ Sonst: Paket laden und Prüfsumme prüfen (scheitert das, bleibt alles, wie es ist) → die **neuen
Migrationen** (Änderungen der Datenbank) → „Weiter? [j/N]“ → `j` → **Sicherung** → anhalten → umstellen → starten → prüfen.
Erwartet: „✓ Update fertig: …“ – meist nach weniger als einer Minute. **Enter** (ohne `j`) bricht ab: „Abgebrochen – nichts
geändert“; das geladene Paket bleibt für einen späteren Versuch. Startet die neue Version nicht, geht das Skript **selbst** zurück; hat das Update schon die
Datenbank geändert, fragt es, ob die Sicherung von eben zurückgespielt wird – **Ja** (empfohlen).

Ein bestimmtes Paket statt des neuesten: `vertretung aktualisieren v1.2.0`.

**Kanal:** Schulen folgen dem Kanal „stabil“ (nur freigegebene Releases). Ein Testserver, der mit einem Vorab-Release eingerichtet
wurde, folgt „vorab“. Anzeigen bzw. wechseln: `vertretung kanal` bzw. `vertretung kanal stabil`.

Danach in der App zweimal Strg+F5 (neue Version laden), das Desktop-Programm neu herunterladen (5.0) und dort „Verbindung testen“.

**Eine Version zurück:**

```bash
vertretung zurueck
```

Kennt die vorige Version eine Änderung der Datenbank nicht, geht das nur mit der Sicherung von vor dem Update – alles seitdem
Eingetragene geht dann verloren (Rückfrage).

### 9.3 Volltest (halbjährlich)

Der Volltest beweist, dass Schlüssel und Kennwort die Sicherungen wirklich öffnen.

> **Welches Kennwort wann?** `ssh` und `scp` fragen nach der **Passphrase des SSH-Schlüssels** (7.1). `vertretung pruefen` und
> `vertretung zurueckspielen` fragen – auf Englisch, „Enter passphrase for identity file …“ – nach dem **Kennwort des
> Sicherungsschlüssels** (7.4). Die Passphrase der Sicherung aus der Installation tippt man hier nie. Ein falsches Kennwort ist
> harmlos: „Nichts geändert“; die englischen Zeilen von age gehören dazu.

Schlüsseldatei vom USB-Stick auf den Server legen – **am PC in der PowerShell**, nicht in der Server-Konsole. Der Dateiname enthält
Datum **und** Uhrzeit; so lässt er sich ablesen:

```powershell
Get-ChildItem C:\Vertretung\Sicherung\sicherungsschluessel_*.age
```

Dann (beide Platzhalter ersetzen, z. B. `sicherungsschluessel_2026-12-04_203537.age`):

```powershell
scp C:\Vertretung\Sicherung\sicherungsschluessel_<datum_uhrzeit>.age root@<adresse>:/root/
```

In der Server-Konsole (prüft die neueste age-Sicherung):

```bash
vertretung pruefen --schluessel /root/sicherungsschluessel_<datum_uhrzeit>.age
```

Kennwort tippen → „✓ Volltest in Ordnung – vermerkt (Seite „Betrieb“, Punkt 3).“ Am Ende: „Schlüsseldatei … jetzt hier löschen
(shred)? [J/n]“ → **Enter** löscht sie. Der Schlüssel gehört nicht auf den Server.

### 9.4 Rücksicherung

Wenn Daten versehentlich gelöscht oder verfälscht wurden. **Alles, was seit der Sicherung eingetragen wurde, geht verloren** – vorher
mit der Schulleitung abstimmen.

Liste:

```bash
vertretung zurueckspielen
```

Schlüssel wie in 9.3 nach `/root/` legen, dann (Datei aus der Liste):

```bash
vertretung zurueckspielen <datei> --schluessel /root/sicherungsschluessel_<datum_uhrzeit>.age
```

Ablauf: Rückfrage „Zurückspielen?“ `[j/N]` → Kennwort (falsch = nichts geändert) → Sicherung des jetzigen Stands
(`…_vor-rueckspielen.dump.gpg` – der Weg zurück, falls die falsche Sicherung gewählt war) → App anhalten, Sicherung in eine neue
Datenbank spielen, prüfen, erst dann tauschen → „✓ Die Datenbank ist auf dem Stand von …“ → Löschfrage für die Schlüsseldatei. Folgt
gleich ein Volltest (9.3), hier `n` – sonst muss der Schlüssel erneut hochgeladen werden. Bleibt die Datei liegen, später löschen
mit `shred -u /root/sicherungsschluessel_<datum_uhrzeit>.age`. Rückweg-Sicherungen (`…_vor-update-…`, gpg) gehen ohne `--schluessel`.

### 9.5 Admin-Zugang verloren

Passwort vergessen oder Handy mit dem zweiten Faktor weg:

```bash
vertretung admin-anlegen admin
```

Setzt für das Konto `admin` ein neues Startpasswort, entsperrt es und setzt den zweiten Faktor zurück. Mit einem anderen Namen
gilt das für dieses Admin-Konto bzw. legt ein neues an (Konten anderer Rollen ändert der Befehl nicht). Danach wie in Teil 4. Hat
noch ein zweiter Admin Zugang, kann er das Passwort und den zweiten Faktor auch in der App zurücksetzen.

### 9.6 Andere Adresse

Neue Domain bzw. neuer DNS-Eintrag:

```bash
vertretung adresse <neuer-name>
```

Prüft den DNS-Eintrag, stellt HTTPS und die erlaubte Adresse um und holt ein Zertifikat. Danach im Desktop die Adresse der
Verbindung ändern und „Verbindung testen“.

### 9.7 Einstellungsdatei

Was vor dem Start feststehen muss (Datenbank, Schlüssel, Adresse, Schuladressen für die Adressbeschränkung …), steht in
`/etc/vertretung/appsettings.Production.json`; alles andere (Name der Schule, Fristen …) in der App unter „Einstellungen“. Die Datei
nur ändern, wenn eine Anleitung es sagt – danach `vertretung neustart` (meldet Tippfehler). Die Betriebsart **nur** mit
`vertretung echtbetrieb` bzw. `vertretung probebetrieb` umstellen.

---

## 10 Ende und Notfall

### 10.1 Server kaputt oder Anbieter weg

*Folgt:* Aufbau auf einem neuen Server und Einspielen der letzten Sicherung mit dem privaten Schlüssel – wird vor der ersten
Schule im Echtbetrieb beschrieben und erprobt. Bis dahin gilt: **Sicherungsschlüssel, Kennwort und die monatlichen Kopien
aufheben** (7.4, 7.5) – das ist alles, was es für eine Wiederherstellung braucht. Den Support des Anbieters nur nach
Rücksprache auf den Server lassen.

### 10.2 Kündigen bzw. Anbieter wechseln

1. Letzte Kopie der Sicherung holen (7.5) und einmal mit dem Volltest prüfen (9.3).
2. Beim Anbieter das **Betriebssystem neu installieren** – das löscht den Server. Bei Hostinger: hPanel → Server → „Betriebssystem
   und …“ → „Betriebssystem ändern“ → Haken „Mir ist bewusst …“ → den Hostnamen zur Bestätigung eintippen. **Vorher prüfen, dass es
   der richtige Server ist.**
3. Sicherungen und Snapshots des Anbieters löschen (1.3); Löschbestätigung nach AV-Vertrag anfordern.
4. Vertrag kündigen, automatische Verlängerung abschalten.
5. Kopien in der Schule nach der Frist des Löschkonzepts löschen.

*Folgt:* Archiv-Export der Jahresakten (Aufbewahrung unabhängig vom Mietvertrag).

---

## Anhang A – Befehle

Alle Befehle in der Server-Konsole als `root`. `vertretung hilfe` zeigt die Übersicht.

**Oft gebraucht**

| Befehl | Wirkung |
|---|---|
| `vertretung status` | Dienst, Version, Bezug (Paket und Kanal), Betriebsart (im Echtbetrieb mit Stand der Freigabe), Adresse, Zertifikat, Datenbank, Sicherung, Volltest, Platz, Firewall |
| `vertretung sicherung` | jetzt sichern |
| `vertretung aktualisieren` | Update auf das neueste Paket (9.2); `vertretung aktualisieren v1.2.0` auf ein bestimmtes |
| `vertretung log` | die letzten 50 Zeilen des Protokolls der App; `vertretung log 200` mehr; `vertretung log -f` laufend (Ende mit Strg+C); `vertretung log caddy` HTTPS, `… sicherung`, `… pruefung` |
| `clear` | Bildschirm leeren |

**Selten**

| Befehl | Wirkung |
|---|---|
| `vertretung pruefen --schluessel <datei>` | Volltest der neuesten age-Sicherung (9.3) |
| `vertretung zurueckspielen` | Liste der Sicherungen; mit Datei (und `--schluessel`) Rücksicherung (9.4) |
| `vertretung zurueck` | eine Version zurück (9.2) |
| `vertretung admin-anlegen [name]` | Admin-Konto anlegen bzw. neues Startpasswort, zweiter Faktor zurückgesetzt (9.5) |
| `vertretung schluessel` | Push-Schlüssel und Passphrase noch einmal zeigen (danach `clear`) |
| `vertretung neustart` | App neu starten und prüfen |
| `vertretung adresse <name>` | andere Adresse (9.6) |

**Nur mit dieser Anleitung**

| Befehl | Wirkung |
|---|---|
| `bash installieren.sh` | Installation (Teil 3); ein zweiter Lauf ergänzt nur, was fehlt |
| `vertretung ssh-passwort-aus` | SSH nur noch mit Schlüssel (7.2) |
| `vertretung sicherungsschluessel` | Sicherungsschlüssel erzeugen (7.4); ein zweites Mal nur, wenn der alte verloren ist – alte Sicherungen öffnet nur der alte Schlüssel |
| `vertretung echtbetrieb` | Umstellung auf Echtbetrieb (8.1) |
| `vertretung probebetrieb` | zurück in den Probebetrieb – nur ohne echte Daten |
| `vertretung kanal [stabil\|vorab]` | Kanal der Pakete anzeigen bzw. wechseln (9.2) |
| `vertretung zweig [name]` | nur beim Bau aus dem Quellcode (Tests): Zweig anzeigen bzw. wechseln |

---

## Anhang B – Meldungen und was zu tun ist

**In der Server-Konsole**

| Meldung | Bedeutung, was tun |
|---|---|
| „https://… antwortet nicht“ bzw. „HTTPS steht noch nicht“ | Der Name zeigt nicht auf den Server (DNS), Port 80/443 ist zu (Firewall des Anbieters an?) oder Let's Encrypt hat eine Mengengrenze erreicht (bei `sslip.io` häufig; je Name höchstens 5 neue Zertifikate in 7 Tagen). Ansehen: `vertretung log caddy`. Später bzw. mit anderem Namen: `vertretung adresse <name>` |
| „Die Prüfsumme von … passt nicht“ | Download unvollständig oder verändert – es wurde nichts installiert bzw. geändert. Noch einmal versuchen; bleibt es so, der Entwicklung melden |
| „Das Paket … lässt sich nicht laden“ bzw. „Kein Paket gefunden“ | Internet bzw. GitHub nicht erreichbar, oder den genannten Release gibt es nicht (Name prüfen: `v1.2.0`) |
| „Port 80 bzw. 443 ist von einem anderen Programm belegt“ | Es wurde eine Vorlage mit Panel gewählt – Betriebssystem neu installieren (Ubuntu 24.04 ohne Panel) |
| „… zeigt (noch) nicht auf …“ | DNS-Eintrag fehlt oder ist noch nicht überall bekannt – warten bzw. Eintrag prüfen |
| `fail: … Failed executing DbCommand` (`__EFMigrationsHistory`) beim allerersten Start | erwartet (leere Datenbank), kein Fehler |
| „Die API startet nicht“, `status=78/CONFIG` | meist ein Tippfehler in der Einstellungsdatei – die Zeilen darüber nennen ihn; nach der Korrektur `vertretung neustart` |
| „PROBEBETRIEB VERWEIGERT“ (`vertretung log`) | Die Datei steht auf Probebetrieb, die Datenbank enthält aber echte Daten. Zurück: `vertretung echtbetrieb` |
| „Es läuft schon ein anderer Vorgang“ | Installieren, Update, Zurück, Zurückspielen, Umstellen und Schlüssel laufen nie gleichzeitig – warten |
| „Entschlüsseln fehlgeschlagen – Kennwort falsch …“ | Kennwort **tippen** (nicht einfügen); passt der Schlüssel zur Sicherung? (`vertretung status` zeigt den Anfang des öffentlichen Schlüssels) |
| „Volltest: … älter als ein halbes Jahr“ | Volltest fällig (9.3) |
| „Letzte: … älter als 26 Stunden“ bzw. „FEHLER“ bei der Sicherung | `vertretung log sicherung` ansehen, `vertretung sicherung` von Hand; Platz prüfen |
| „Neustart: nötig nach Updates“ | geschieht automatisch um 04:30 |
| Browser-Terminal reagiert nicht mehr (`^M`) | Strg+C, dann `stty sane` |

**In der App**

| Meldung | Bedeutung, was tun |
|---|---|
| rotes Band „Echtbetrieb – echte Daten noch nicht freigegeben …“ | Teil 8.4–8.6 |
| rotes Band „… die letzte Sicherung fehlt bzw. ist älter als 26 Stunden …“ | wie oben „Letzte: …“ |
| „Es sind schon echte Daten da …“ bei „Probedaten entfernen“ | richtig – nach dem ersten echten Import wird nichts mehr entfernt |
| Seite sieht alt aus nach einem Update | zweimal Strg+F5 |
| Eltern: „Benutzername oder Passwort falsch“ mit einem Elterncode | Der Code gehört unter „Elternzugang einrichten“, nicht bei „Anmelden“ (8.7, Schritt 5) |

**Im Desktop**

| Meldung | Bedeutung, was tun |
|---|---|
| „3. Schlüssel: passt nicht zu „Api:PushKey“ dieses Servers (HTTP 401).“ | Push-Schlüssel neu eintragen (`vertretung schluessel`) |
| „… zeigt jetzt auf einen Server im ECHTBETRIEB … Weiter senden?“ | nach der Umstellung erwartet (8.2); kam es unerwartet: **Nein** und klären |
| „Nicht gesendet: Echtbetrieb – die echten Daten sind in der App noch nicht freigegeben …“ | Teil 8.4–8.6, danach „Vorschau berechnen“ |
| Anzeige orange „Betriebsart noch nicht festgestellt“ | „Server verbinden…“ → „Verbindung testen“ → OK |

---

## Anhang C – Begriffe

| Begriff | Bedeutung |
|---|---|
| **VPS** | virtueller Server, den die Schule mietet; darauf laufen App und Datenbank |
| **root** | Verwalter des Servers; alle Befehle dieser Anleitung laufen als root |
| **Browser-Terminal** | Konsole des Servers im Kundenbereich des Anbieters (Hostinger: „Webkonsole“) |
| **Server-Konsole** | Fenster, in dem Befehle auf dem Server laufen: das Browser-Terminal des Anbieters oder eine SSH-Verbindung; Zeile endet mit `root@srv…:~#` |
| **PowerShell** | Befehlsfenster von Windows (Start → „PowerShell“); Zeile beginnt mit `PS C:\…>` |
| **SSH** | „Secure Shell“: verschlüsselte Verbindung vom PC zum Server; `ssh root@<adresse>` öffnet in der PowerShell eine Server-Konsole |
| **scp** | „secure copy“: kopiert Dateien über SSH, Form `scp <von> <nach>`; ein Pfad auf dem Server beginnt mit `root@<adresse>:` |
| **SSH-Schlüssel** | Paar aus privatem (bleibt am PC, mit Passphrase geschützt) und öffentlichem Schlüssel (liegt auf dem Server) statt eines Passworts |
| **Passphrase** | Kennwort, das einen privaten Schlüssel schützt (SSH-Schlüssel); unter Windows **tippen**, nie einfügen |
| **DNS** | Telefonbuch des Internets: ordnet dem Namen des Servers seine IP-Adresse zu – über einen Eintrag vom Typ „A“ (für IPv4) bzw. „AAAA“ (für IPv6) |
| **Domain** | Name im Internet, der einer Schule bzw. Stelle gehört, z. B. `meine-schule.de`; darunter lassen sich eigene Namen wie `klassenbuch.meine-schule.de` anlegen; verwaltet meist der Schulträger |
| **IP-Adresse, IPv4** | Nummer eines Rechners im Internet, z. B. `203.0.113.10`; jeder gemietete Server hat eine feste |
| **IPv6** | neuere, längere Form der IP-Adresse, z. B. `2001:db8::1`; viele Server und Anschlüsse haben beide; Anschlüsse zu Hause bekommen oft täglich eine neue |
| **Zertifikat, HTTPS** | macht die Verbindung verschlüsselt; der Server holt es selbst bei Let's Encrypt |
| **Push-Schlüssel** | Geheimnis, mit dem sich der Desktop beim Server ausweist |
| **Passphrase der Sicherung** | Geheimnis für die gpg-Sicherungen; liegt auch auf dem Server |
| **Sicherungsschlüssel (age)** | öffentlicher Schlüssel auf dem Server, privater mit Kennwort offline in der Schule; nur der private öffnet die Sicherungen |
| **Volltest** | Probe, ob der private Schlüssel eine Sicherung wirklich öffnet |
| **SchILD-Schlüssel** | Schlüssel des Desktops, mit dem er Geburtsdatum und SchILD-ID in Prüfsummen verwandelt; einer für Pseudodaten, einer für echte Daten |
| **Kennung** | Kurzname eines SchILD-Schlüssels (`1A2B-3C4D`) |
| **Probebetrieb** | Server nimmt nur erfundene Daten an |
| **Echtbetrieb** | Server für echte Daten; echte SchILD-Daten erst nach der Freigabe |
| **Freigabe** | Schritt in der App, ab dem echte SchILD-Daten angenommen werden |
| **Migration** | Änderung am Aufbau der Datenbank, die ein Update mitbringt |
| **Release, Paket** | veröffentlichter Stand des Programms (z. B. `v1.0.0`) mit dem fertigen Paket für den Server, `installieren.sh` und den Prüfsummen |
| **Prüfsumme** | „Fingerabdruck“ einer Datei (SHA-256); der Server vergleicht ihn vor dem Einrichten mit der Liste im Release |
| **Kanal** | welche Pakete der Server nimmt: „stabil“ (Schulen) bzw. „vorab“ (Testserver, auch Vorab-Releases) |
| **Zweig** | Entwicklungslinie im Repo; Pakete für Schulen kommen aus `master` |
| **DSB** | Datenschutzbeauftragte:r der Schule |

---

## Anhang D – Notizblatt „Was liegt wo“

Hier stehen **Orte, keine Geheimnisse**. Das Blatt selbst ist nicht geheim, aber nicht öffentlich.

| Angabe | Wert bzw. Ort |
|---|---|
| Anbieter, Tarif, Vertragsnummer | |
| Zugang zum Kundenbereich (wer, Ort des Passworts, zweiter Faktor auf welchem Gerät) | |
| Adresse der App (`https://…`) | |
| Hostname, IPv4-Adresse | |
| Installiert am, Paket (z. B. `v1.0.0`) | |
| Root-Passwort – Ort | |
| Push-Schlüssel – Ort | |
| Passphrase der Sicherung (gpg) – Ort | |
| Sicherungsschlüssel (age) – Orte der zwei Kopien | |
| Kennwort des Sicherungsschlüssels – Ort | |
| SSH-Schlüssel – auf welchem PC, Ort der Passphrase | |
| SchILD-Schlüssel für echte Daten – Kennung, Ort der Sicherungsdatei | |
| Kennwort des SchILD-Schlüssels – Ort | |
| Admin-Konten (Namen) und wer sie hat | |
| Ordner für Kopien der Sicherung | |
| Zuständig: Server-Updates / Programm-Updates / Überwachung / Sicherung | |
| Umgestellt auf Echtbetrieb am, freigegeben am, von | |

---

## Anhang E – Folgt

Was spätere Versionen bringen bzw. diese Anleitung noch ergänzt:

- **Einrichten ohne Konsole:** Befehl `einrichten` (Name der Schule, Admin) und weitere Wege – Einrichtung im Browser mit einmaligem
  Code, Skript beim Anbieter gleich bei der Bestellung.
- **Verbindungscode** für den Desktop statt des Push-Schlüssels.
- Eine **Signatur** der Pakete zusätzlich zur Prüfsumme (dann ohne die Rückfrage von Windows beim ersten Start).
- **Zweiter Sicherungsort** automatisch (anderes Rechenzentrum).
- **Wiederherstellung auf einem neuen Server** (10.1) und **Archiv-Export** der Jahresakten.
- **Datenschutz-Steckbrief und Vorlagen** (Verzeichnis, DSFA, TOM, Art. 13, AV-Hinweise).
- **Anleitung für Admins** (Einstellungen, Konten, Rechte, Jahresablauf) und Bilder zu den Schritten.
- **Aushang** (Bildschirme im Lehrerzimmer und für Schüler:innen) und **Benachrichtigungen** bei Vertretungen.

Technische Einzelheiten (Aufbau auf dem Server, Dateien, Sicherheit, Prüfwerkzeuge):
[`VertretungApi/Betrieb/linux/LIESMICH.md`](../VertretungApi/Betrieb/linux/LIESMICH.md).
