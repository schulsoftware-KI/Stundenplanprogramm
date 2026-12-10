# Lokal ausprobieren – Testbetrieb auf dem eigenen Rechner

**Stundenplanprogramm mit Vertretungsmodul und digitalem Klassenbuch** · Version 1.0, Stand Dezember 2026.

Mit dem lokalen Testserver und dem Desktop-Programm können Sie alle Teile des Programms auf **einem Windows-Rechner**
ausprobieren – das Desktop-Programm, die App für Lehrkräfte, Schülerinnen und Schüler sowie Eltern und das digitale Klassenbuch.
Sie brauchen dafür **keinen gemieteten Server, keine Internetadresse und keine Linux-Kenntnisse**. Der Testserver läuft nur,
solange sein Fenster offen ist, und ist nur von diesem Rechner aus erreichbar.

> **Nur erfundene Daten.** Der Testserver läuft immer im Probebetrieb: Er nimmt keine echten SchILD-Daten an, und eine Umstellung
> auf den Echtbetrieb gibt es dort nicht. Tragen Sie auch in Textfelder keine echten Namen oder Vorfälle ein. Für den Einsatz an
> der Schule gibt es die Anleitung [„Server einrichten und betreiben“](Server_einrichten_und_betreiben.md).

---

## Inhalt

- [1 Was Sie brauchen](#1-was-sie-brauchen)
- [2 Herunterladen und entpacken](#2-herunterladen-und-entpacken)
- [3 Testserver starten](#3-testserver-starten)
- [4 Erste Anmeldung in der App](#4-erste-anmeldung-in-der-app)
- [5 Desktop-Programm verbinden](#5-desktop-programm-verbinden)
- [6 Testdaten einspielen](#6-testdaten-einspielen)
- [7 Ausprobieren](#7-ausprobieren)
- [8 Beenden, neu beginnen, entfernen](#8-beenden-neu-beginnen-entfernen)
- [9 Grenzen des Testbetriebs](#9-grenzen-des-testbetriebs)
- [Nur das Desktop-Programm ausprobieren](#nur-das-desktop-programm-ausprobieren)

---

## 1 Was Sie brauchen

- Windows 10 oder 11 (64 Bit), etwa 1 GB freier Platz, Rechte zum Entpacken in einen eigenen Ordner (keine Installation, keine
  Administratorrechte, kein .NET).
- Einen aktuellen Browser (Firefox oder Edge).
- Eine **Authenticator-App** auf dem Handy (z. B. Microsoft Authenticator) **nur**, wenn Sie den zweiten Faktor ausprobieren
  möchten – im lokalen Test ist er freiwillig (Abschnitt 4).
- Etwa eine Stunde für den ersten Durchgang.

## 2 Herunterladen und entpacken

1. **Beide** Dateien herunterladen (immer die neueste Version):
   - [**`Stundenplan-Testserver.zip`**](https://github.com/schulsoftware-KI/Stundenplanprogramm/releases/latest/download/Stundenplan-Testserver.zip) – der lokale Testserver mit dem
     Beispiel-Stundenplan,
   - [**`Stundenplan-Desktop.zip`**](https://github.com/schulsoftware-KI/Stundenplanprogramm/releases/latest/download/Stundenplan-Desktop.zip) – das Desktop-Programm.

   Beide liegen auch auf der [Release-Seite](https://github.com/schulsoftware-KI/Stundenplanprogramm/releases/latest) unter
   „Assets“.
2. Jede Zip-Datei mit Rechtsklick → „Alle extrahieren…“ in einen eigenen Ordner entpacken, z. B. `C:\Stundenplan-Test\Testserver`
   und `C:\Stundenplan-Test\Desktop` (nicht in einen OneDrive-Ordner).
3. In den Ordnern liegen:

   | Ordner/Datei | Inhalt |
   |---|---|
   | `Testserver\Testserver starten.cmd` | startet den Testserver |
   | `Testserver\Admin-Passwort neu.cmd` | neues Startpasswort für das Konto `admin` (falls vergessen) |
   | `Testserver\Server\` | Programmdateien des Testservers (nicht ändern); nach dem ersten Start auch `Server\daten\` |
   | `Testserver\Testdaten\Beispiel-Stundenplan.xlsx` | ein fertiger Stundenplan eines erfundenen Gymnasiums (Kasten unten) |
   | `Desktop\Stundenplan V4.exe` | das Desktop-Programm (die übrigen Dateien im Ordner gehören dazu) |
   | `LIESMICH.txt`, `LICENSE` | in beiden Ordnern: Kurzfassung, Lizenz |

> **Der Beispiel-Stundenplan** ist ein erfundenes, vierzügiges Gymnasium nach der NRW-Stundentafel (G9):
>
> - **Klassen** 05A–10D und die **Oberstufe** EF, Q1, Q2 (Kurse in Schienen, z. B. „D L1“, „M G2“, Spalte „ZeilenText“ = Schiene
>   LK01, GK01 …), **67 Lehrkräfte** mit den Kürzeln **L1 bis L67**, Räume wie R05a (Klassenraum), RBi1 (Biologie), RSh1 (Sporthalle).
> - **Gekoppelte Bänder** in der Sek I: je Jahrgang Religion/Praktische Philosophie, ab Klasse 7 die zweite Fremdsprache (F/L), ab
>   Klasse 9 der Wahlpflichtbereich – jeweils eine U-Nr mit mehreren Zeilen.
> - Ein **fertiger Plan „oT_1“** (Blatt „Lös“); dasselbe steht als U-Nr-Liste im Blatt **„Plan“**.
> - Beispiele für **Fixierungen** (Blatt „Fix UNrn“: Leistungskurs-Schienen der Q1/Q2, Sport der EF, Religionsband der 5) und
>   **Zeitwünsche** (Blatt „ZWL“: z. B. L6 montags frei, L8 donnerstags und freitags frei, L46 nie nachmittags).
>
> Sie können die Datei auch als Vorlage für die eigene Schule nehmen: UV, Stammdaten und Zeitwünsche ersetzen, dann den Plan
> neu berechnen.

Beim ersten Start warnt Windows möglicherweise („Der Computer wurde durch Windows geschützt“), weil die Programme nicht signiert
sind: **„Weitere Informationen“ → „Trotzdem ausführen“** (Schritt für Schritt in [5](#5-desktop-programm-verbinden), Schritt 1).

## 3 Testserver starten

1. Doppelklick auf **`Testserver starten.cmd`**. Ein Fenster öffnet sich.
2. Beim **ersten** Start legt der Testserver seine Daten in `Server\daten\` an und zeigt in einem Kasten:
   - die Adresse **`http://localhost:5080`**,
   - das **Startpasswort** für das Konto `admin` (nur jetzt sichtbar),
   - den **Push-Schlüssel** für das Desktop-Programm (steht zusätzlich in `Server\daten\push-schluessel.txt`).

   Der Browser öffnet die Adresse von selbst, sobald der Testserver bereit ist.
3. Das Fenster **offen lassen**, solange Sie testen. Schließen (oder Strg+C) beendet den Testserver; die Daten bleiben erhalten.
   In dieses Fenster tippen Sie nichts – es zeigt nur, was der Testserver tut. Den grünen Kasten mit Adresse und Push-Schlüssel
   zeigt es bei **jedem** Start oben an; die Meldungen darunter schieben ihn bald aus dem Bild (mit dem Mausrad zurückrollen).

Fragt die Windows-Firewall nach, ob der Zugriff erlaubt werden soll: **„Abbrechen“** genügt – der Testserver ist ohnehin nur von
diesem Rechner aus erreichbar.

- **Startpasswort vergessen:** `Admin-Passwort neu.cmd` doppelklicken – es zeigt ein neues Startpasswort.
- **Port 5080 schon belegt** (Meldung im Fenster): in einer Eingabeaufforderung im Ordner `Testserver` eingeben
  `"Testserver starten.cmd" -Port 5090` – die Adresse ist dann `http://localhost:5090`.

## 4 Erste Anmeldung in der App

1. Browser: **`http://localhost:5080`**. Oben steht das Band **„Lokaler Test – nur Testdaten“**.
2. Anmelden als `admin` mit dem Startpasswort → eigenes Passwort festlegen.
3. **Zweiter Faktor:** Im lokalen Test ist er freiwillig – es geht ohne Handy weiter. Zum Ausprobieren: Kontomenü →
   „Einstellungen“ → Karte „Anmeldung“ → **„Zweiter Faktor für Admins Pflicht“** einschalten. Dann verlangt die App auch für das
   eigene Konto sofort die Einrichtung (QR-Code mit der Authenticator-App scannen, Code eingeben). Auf einem Server der Schule ist
   der zweite Faktor für Admins immer Pflicht.
4. Kontomenü → **„Einstellungen“**: einen erfundenen Schulnamen eintragen. Die übrigen Werte können zunächst bleiben; jede
   Einstellung erklärt sich mit dem Knopf **„?“**.

## 5 Desktop-Programm verbinden

1. **`Desktop\Stundenplan V4.exe`** doppelklicken. Beim ersten Start zeigt Windows meist ein blaues Fenster **„Der Computer wurde
   durch Windows geschützt“** mit nur einem Knopf „Nicht ausführen“ – weil das Programm nicht signiert ist. So geht es weiter:
   1. Im Text des Fensters auf den unterstrichenen Link **„Weitere Informationen“** klicken.
   2. Das Fenster zeigt jetzt den Namen des Programms und „Herausgeber: Unbekannter Herausgeber“, unten rechts erscheint ein
      zweiter Knopf **„Trotzdem ausführen“** → anklicken.

   Die Frage kommt nur beim ersten Start. Gibt es keinen Knopf „Trotzdem ausführen“ (z. B. weil die „Intelligente App-Steuerung“
   von Windows 11 oder eine Vorgabe der Schul-IT unbekannte Programme sperrt), lässt sich das Programm auf diesem Rechner nicht
   starten – dann die IT fragen oder einen anderen Rechner nehmen.

   Wenn das Hauptfenster offen ist: Knopf **„1. Excel-Datei einlesen“** → `Testserver\Testdaten\Beispiel-Stundenplan.xlsx` öffnen.
2. **„22. Vertretung: Schuljahreskalender“**: **„Erster Schultag“** und **„Letzter Schultag“** eintragen (z. B. 02.09.2026 und
   16.07.2027), **„Feiertage + NRW-Ferien importieren“** → **„Speichern und schließen“**. Ohne diesen Kalender öffnet sich der
   Vertretungseditor nicht. Die Ferientermine liest der Knopf aus `Desktop\ferien_nrw.json` (NRW bis 2029/30).
3. **„24. Vertretungseditor“** → **„Server verbinden…“** → **„Neu…“** → Name `Lokal`. Stehen in der Liste schon andere
   Verbindungen (z. B. „Entwicklung“), diese nicht ändern – immer eine eigene anlegen.

   > **Fenster „Schlüssel umziehen“?** Es erscheint nur, wenn im Ordner der Plandatei noch eine `vertretung_online.json` aus
   > einer älteren Version des Programms liegt, in der der Push-Schlüssel lesbar steht (z. B. aus einer Testphase). Antworten Sie
   > **„Ja“**: Das Programm verschiebt den Schlüssel in einen geschützten Speicher Ihres Windows-Benutzers (nur auf diesem Rechner
   > und nur für Sie lesbar) und löscht ihn aus der Datei. Danach meldet es „Umgezogen: …“ → OK, und „Server verbinden…“ öffnet
   > sich. Die alte Verbindung (z. B. „Testserver“) bleibt in der Liste und funktioniert weiter wie bisher; legen Sie trotzdem wie
   > beschrieben die eigene Verbindung `Lokal` an. Bei **„Nein“** öffnet sich „Server verbinden…“ nicht – dann kommen Sie hier
   > nicht weiter. Mit der Plandatei aus `Testserver\Testdaten` erscheint die Frage nicht.

4. **„Adresse:“** `http://localhost:5080` · **„Schlüssel:“** den Push-Schlüssel. Am einfachsten aus seiner Datei:
   1. Im Explorer den Ordner des Testservers öffnen → `Server` → `daten` → **`push-schluessel.txt`** doppelklicken. Die Datei öffnet
      sich im Editor und enthält nur eine Zeile: den Schlüssel.
   2. **Strg+A**, dann **Strg+C** (kopiert den Schlüssel) → Editor schließen, ohne zu speichern.
   3. Im Desktop-Programm das Feld **„Schlüssel:“** zuerst anklicken, dann **Strg+V**.

   Der Schlüssel steht auch im grünen Kasten im Fenster des Testservers (Schritt 3 in Abschnitt 3); dort markieren und kopieren
   geht ebenfalls, ist aber fehleranfälliger. Der Befehl `vertretung schluessel` aus der Server-Anleitung gilt nur für einen
   Linux-Server, nicht für den lokalen Testserver.
5. **„Verbindung testen“** → „1. Lebenszeichen: ok“ … „4. Betriebsart: Probebetrieb“ → **zuerst „Diese Verbindung benutzen“,
   dann OK**. Ist „Diese Verbindung benutzen“ grau, ist die gewählte Verbindung schon die aktive (in der Liste
   „● aktiv“) – dann nur OK. Die Werkzeugleiste zeigt „veröffentlicht nach: Lokal · http://localhost:5080 (Probebetrieb)“ in Violett.

   ![Server verbinden: Verbindung „Lokal“ nach „Verbindung testen“](bilder/lokal-verbindung-testen.png)

6. **„Grundplan veröffentlichen…“** – „gültig ab“ den **ersten Schultag** wählen (sonst gilt der Plan erst ab heute). Damit
   kennt die App den Stundenplan und den Kalender.

## 6 Testdaten einspielen

1. **Schülerinnen, Schüler, Klassen und Kurse.** Dafür ist **kein SchILD** nötig – die Daten sind erfunden.
   **Voraussetzung:** Der Grundplan ist veröffentlicht (Abschnitt 5, Schritt 6).
   1. Im Vertretungseditor **„SchILD-Daten…“** → **„Pseudo-Export erzeugen…“** → Ordner wählen (z. B.
      `C:\Stundenplan-Test\Pseudo`).
   2. **„Prüflauf“**.
   3. Reiter **„Import“** → **„Vorschau berechnen“** → **„Importieren…“**.

   > **Nur, wenn der Grundplan fehlt:** Dann meldet der Reiter „Import“ (spätestens bei „Vorschau berechnen“): „Für das Schuljahr …
   > gibt es in der API keinen Kalender …“, und der Reiter heißt „Import (gesperrt)“. Meldung mit OK schließen, das Fenster
   > „SchILD-Daten“ offen lassen, im Vertretungseditor **„Grundplan veröffentlichen…“** (Abschnitt 5, Schritt 6) → zurück im
   > Reiter „Import“ auf **„Status abfragen“** klicken → noch einmal **„Vorschau berechnen“** → **„Importieren…“**. Export und
   > Prüflauf müssen Sie nicht wiederholen.

2. **Testkonten:** in der App Kontomenü → **„Konten verwalten“** → Reiter **„Sammelanlage“** → **„Testkonten anlegen“**. Die App
   legt vier Konten an – `test-lehrkraft`, `test-klassenleitung` (Klassenleitung einer Klasse, in der diese Lehrkraft
   unterrichtet), `test-schueler` (ein Kind dieser Klasse) und `test-eltern` (mit diesem Kind verknüpft) – und zeigt **ein
   gemeinsames Startpasswort** (Zugangszettel drucken oder als CSV speichern). Jedes Konto legt bei der ersten Anmeldung ein
   eigenes Passwort fest. Fehlt noch der Grundplan oder der Pseudo-Import, sagt die App, welches Konto deshalb noch nicht geht;
   ein späterer Klick legt die fehlenden an.

   ![Testkonten angelegt (die Spalte mit dem Startpasswort ist hier abgeschnitten)](bilder/lokal-testkonten.png)

3. **Elternzugang:** Kontomenü → „Einstellungen“ → Karte „Eltern“ → **„Elternzugang“** einschalten und **mindestens einen
   Bereich**, z. B. **„Eltern sehen den Plan (Sek I)“** – ab Werk ist jeder Bereich aus (sonst sieht `test-eltern` nur einen
   Hinweis).
4. Weitere Konten wie gewohnt über **„Neues Konto“** bzw. die Sammelanlage.

## 7 Ausprobieren

- **Vertretungen:** im Vertretungseditor eine Woche nach heute wählen, eine Stunde anklicken → **„Vertretung durch …“** → eine
  Lehrkraft wählen (ganze Tage: „Lehrer am Bezugstag abwesend“) → **„Online veröffentlichen“** – danach in der App beim Konto der
  Klasse, der Lehrkraft oder der Eltern ansehen. Steht oben ein anderer Plan als **„oT_1“** bzw. **„Plan“** (beide enthalten den
  Beispielplan), diesen wählen und „Aktualisieren“.

  ![Elternansicht: Plan des Kindes mit einer Vertretung am Dienstag](bilder/lokal-elternansicht.png)

- **Klassenbuch:** als `test-lehrkraft` eine Stunde öffnen, Anwesenheit, Thema und Hausaufgabe eintragen; als
  `test-klassenleitung` die Übersicht und die Fehlzeiten ansehen; als `test-eltern` das Kind.
- **Mehrere Rollen gleichzeitig:** für jedes weitere Konto ein **privates Fenster** (Firefox: Strg+Umschalt+P) oder ein anderer
  Browser – sonst meldet die zweite Anmeldung die erste ab.
- **Handyansicht:** im Browser **Strg+Umschalt+M** (Firefox, „Bildschirmgrößen testen“) und ein Handy-Format wählen. Ein echtes Handy
  erreicht den Testserver nicht (Abschnitt 9).
- Hilfe zu jeder Seite: Knopf **„?“**; die [Anleitung für die Vertretungsplanung](Anleitung_Vertretungsplaner.docx) beschreibt den
  Vertretungseditor ausführlich.

## 8 Beenden, neu beginnen, entfernen

- **Beenden:** Fenster des Testservers schließen, Desktop-Programm schließen. Beim nächsten Start sind alle Daten wieder da.
- **Neu beginnen:** Testserver beenden, den Ordner `Server\daten\` löschen, neu starten (neues Startpasswort, neuer Push-Schlüssel –
  im Desktop unter „Server verbinden…“ den Schlüssel der Verbindung `Lokal` ersetzen).
- **Entfernen:** Testserver beenden, den ganzen Ordner `C:\Stundenplan-Test` löschen. Im Desktop-Programm vorher die Verbindung
  `Lokal` unter „Server verbinden…“ entfernen.

## 9 Grenzen des Testbetriebs

- **Nur dieser Rechner:** Handys und andere Rechner erreichen den Testserver nicht (er ist nur unter `localhost` erreichbar,
  ohne HTTPS). Für Tests mit Kolleginnen und Kollegen oder echten Handys braucht es einen Server mit HTTPS – siehe
  [„Server einrichten und betreiben“](Server_einrichten_und_betreiben.md), Teil 2–6 (Probebetrieb).
- **Nur erfundene Daten**, keine Umstellung auf den Echtbetrieb, keine Sicherung, keine Updates – zum Ausprobieren, nicht für den
  Betrieb. Eine neue Version: neuen Ordner entpacken und dort frisch beginnen (oder das neue Paket über den alten Ordner entpacken –
  `Server\daten\` ist nicht im Paket und bleibt erhalten).
- Die Installation der App auf dem Startbildschirm eines Handys braucht HTTPS und ist lokal nicht zu testen.

---

## Nur das Desktop-Programm ausprobieren

Ohne Testserver läuft das Desktop-Programm allein – dafür genügt `Stundenplan-Desktop.zip`: Knopf 1 →
[`Beispiel-Stundenplan.xlsx`](https://github.com/schulsoftware-KI/Stundenplanprogramm/raw/master/docs/Beispiel-Stundenplan.xlsx)
öffnen. Stundenplan-Generator, Vertretungseditor, Vertretungsvorschläge, Zählung, Kalender und Ausdrucke funktionieren auch ohne
Verbindung; nur „Online veröffentlichen“ und der SchILD-Import brauchen einen Server.
