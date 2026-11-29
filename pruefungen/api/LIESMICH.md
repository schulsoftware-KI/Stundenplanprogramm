# Prüfungen der API

Zwei PowerShell-Skripte ohne Installation (Windows PowerShell 5.1 und PowerShell 7), nur ASCII:

| Datei | Zweck |
|---|---|
| `TS.ps1` | **Testsammlung, Stufe 1 „Tor“ (TS-1):** startet eine eigene Wegwerf-API, legt einen festen Datenstand an und prüft jeden Aufruf der API mit neun Zugängen gegen `TS_rechte.csv`. |
| `TS_rechte.csv` | die Rechtetabelle: je Zeile ein Aufruf, je Spalte ein Zugang, im Feld das erwartete Ergebnis |
| `TS_daten.json` | fester Datenstand (Kalender, kleiner Grundplan 05A/07A/Q1 mit L1–L4, ein Vertretungstag, Testkonten) |
| `PB-1a.ps1` | Prüfungen ohne Anmeldung (Betriebsart, lesbare 400, Seeds 404); läuft am Ende von `TS.ps1` mit, geht auch allein gegen eine laufende API |

## Aufruf

Terminal 2 im Entwicklungsordner (`z63`), es muss **keine** API laufen:

```powershell
powershell -ExecutionPolicy Bypass -File .\pruefungen\api\TS.ps1
```

Am Ende steht `TS-1: n OK, 0 FEHL (…)` und der Pfad des Berichts. Dauer etwa 2–4 Minuten (davon eine Minute Build).
Rückgabe 0 = alles OK, 1 = mindestens ein FEHL oder Abbruch.

Schalter:

- `-OhneBuild` – den Build aus dem letzten Lauf nehmen (nur, wenn sich am Code nichts geändert hat).
- `-Filter konten` – nur Zeilen, deren „METHODE pfad“ den Text enthält (die Vollständigkeit wird trotzdem geprüft).
- `-Offenlassen` – die Wegwerf-API danach weiterlaufen lassen (zum Nachsehen; die Ausgabe nennt Prozess und Beenden-Befehl,
  der Push-Schlüssel steht dann in `C:\Vertretung\TS\pushkey.txt` und wird beim nächsten Lauf gelöscht).

## Was `TS.ps1` tut

1. Vorbereitung: Tabelle und Datenstand lesen, Port 5081 frei? (Eine alte TS-API aus `api.pid` wird beendet, sonst nichts.)
2. `dotnet publish` (Release) nach `C:\Vertretung\TS\app` – eigener Ordner, eine laufende Debug-API stört nicht.
3. Wegwerf-API starten: Umgebung **Development**, Port **5081**, Datenbank **`C:\Vertretung\TS\ts.db`** (vorher gelöscht),
   Anfragebegrenzung aus, Testdatum aus `TS_daten.json` (`heute`), eigener zufälliger Push-Schlüssel, Log `C:\Vertretung\TS\api.log`.
   Einstellungen aus dem Terminal (`Database__…`, `Zugriff__…`, `Entwicklung__Heute`, `VERTRETUNG_EINSTELLUNGEN` …) gelten für
   die TS-API nicht; das Skript nennt die Namen. Die Entwicklungs-API (5080) und `vertretung.db` bleiben unberührt.
4. Datenstand wie vom Desktop: `api/grundplan/push` (mit Kalender), `api/plan/push` (Vertretungstag), dann `api/seed/pseudodaten`
   und `api/auth/seed-konten`.
5. Anmeldungen der sechs Testkonten (`TS_daten.json`, Abschnitt `zugaenge`).
6. **Vollständigkeit:** `/openapi/v1.json` gegen die Tabelle – ein Aufruf ohne Zeile („neuer Aufruf ohne Rechtezeile“) und eine
   Zeile ohne Aufruf („passt zu keinem Aufruf“) sind FEHL.
7. Tabelle abarbeiten, danach `PB-1a.ps1` gegen die Wegwerf-API; API beenden, Bericht schreiben.

Bericht: `C:\Vertretung\TS\bericht_<Datum_Uhrzeit>.csv` – je Zeile und Zugang Soll, Ist, OK/FEHL; nur bei FEHL die ersten
200 Zeichen der Antwort (Tokens unkenntlich; es sind nur erfundene Daten der Wegwerf-Datenbank).

## Die Tabelle `TS_rechte.csv`

UTF-8 ohne BOM, Trennzeichen `;`, **nur ASCII** (ae/oe/ue). Zeilen mit `#` am Anfang sind Kommentare.

```
methode;pfad;koerper;anonym;desktop;desktop_falsch;admin;lehrer;klassenltg;stufenkoord;schueler_si;schueler_sii;hinweis
```

**Zugänge (Spalten):** `anonym` (ohne alles) · `desktop` (richtiger Push-Schlüssel `X-Api-Key`, ohne Anmeldung) · `desktop_falsch`
(falscher Schlüssel) · `admin` · `lehrer` (L1) · `klassenltg` (kl05A, Kürzel L1, Klassenleitung 05A) · `stufenkoord` (koQ1, Kürzel L2,
Stufe Q1) · `schueler_si` (s05A) · `schueler_sii` (sQ1).

**Werte:**

| Wert | Bedeutung | bestanden bei |
|---|---|---|
| `+` | Tor offen, diese Rolle darf das | jede Antwort außer 401, 403, 429 und 5xx (also 2xx, 400, 404, 409 …) |
| `401` | nicht angemeldet bzw. Schlüssel falsch | genau 401 |
| `403` | Ablehnung durch das **Tor** (`[Authorize]`, Richtlinie `PlanLesen`) bzw. `Forbid()` | genau 403 **ohne** Antworttext |
| `403A` | Ablehnung **in der Aktion** (Objekt- bzw. Rollenprüfung im Code, z. B. „nur Klassenleitung der Klasse“) | genau 403 **mit** Text (`fehler`) |
| `-` | wird für diesen Zugang nicht ausgeführt (der Aufruf änderte sonst Daten) | – |
| Endung `E` | nur Entwicklung (`[NurEntwicklung]`): TS-1 prüft den Wert davor; im Echt- und Probebetrieb gilt 404 | – |

**Körper:** leer = keiner · `kaputt` = unlesbares JSON (`{"ts-pruefung":`) – ein erlaubter Zugang bekommt 400, **bevor** die
Aktion läuft, geändert wird nichts · sonst JSON wörtlich (ohne `;`), z. B. `{}`, wenn die Rechteprüfung in der Aktion vor der
Prüfung der Angaben liegt (dann zeigt die Zeile `403A` statt `+` für Rollen ohne Recht).

**Pfad:** mit Werten aus dem festen Datenstand (05A, L1, UNr 101 = L1/D/05A Montag 1. Stunde, Kurs `DL1_Q1_L2`) bzw. einer nicht
vorhandenen Id `999999` (erlaubter Zugang → 404, nichts geändert). Platzhalter `{heute}` und `{schuljahr}` kommen aus
`TS_daten.json`. Eine Zeile gehört zu dem Aufruf aus `/openapi/v1.json`, dessen Vorlage passt (bei mehreren der genaueste:
`api/konten/rechte` vor `api/konten/{id}`). Ein Aufruf darf mehrere Zeilen haben (z. B. `nicht-erfasst` mit drei Ansichten).

## Pflege (Entscheidung 337)

- **Neuer Aufruf:** Der Lauf meldet „FEHL neuer Aufruf ohne Rechtezeile: POST api/…“. Zeile ergänzen: Sollwerte aus dem
  Tor (Attribute an Controller und Aktion) und den Prüfungen in der Aktion ablesen und mit den Leitentscheidungen abgleichen.
  Schreibende Aufrufe mit `kaputt` bzw. `999999`; Aufrufe, die auch ohne Körper etwas ändern, für Zugänge mit Recht `-`.
- **Neue Rolle** (AU, P7a, P7b): neue Spalte in Kopfzeile und allen Zeilen, `$Zugaenge` in `TS.ps1`, Konto in `TS_daten.json`
  (`zugaenge`) bzw. in `api/auth/seed-konten`.
- **Bewusst geänderte Regel:** Zeile ändern und die Entscheidung im Hinweis nennen.
- **Ein FEHL blockiert den Commit**, bis er geklärt ist (Fehler im Code oder bewusst geänderte Regel). Der TS-Lauf gehört in
  jede Testanleitung (lokal vor dem Commit).

## Grenzen

TS-1 prüft das **Tor** je Rolle und einige Objekt-Rechte mit den festen Objekten (05A, L1). Fremde Klasse/Stufe, eigene Daten
der Schüler, Gründe nur für Berechtigte, Exporte, Sonderzustände (Startpasswort, Faktor-Pflicht, `AdminNurSchule`) und der
lesende Lauf gegen den Testserver folgen mit **TS-2** (`TS_objekte.csv`). Nicht abgedeckt: Aussehen, Handy, PDFs im Detail,
Desktop (WPF), Firefox.
