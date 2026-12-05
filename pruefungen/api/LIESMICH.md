# Prüfungen der API

PowerShell-Skripte ohne Installation (Windows PowerShell 5.1 und PowerShell 7), nur ASCII:

| Datei | Zweck |
|---|---|
| `TS.ps1` | **Testsammlung:** startet eine eigene Wegwerf-API, legt einen festen Datenstand an und prüft jeden Aufruf mit allen Zugängen (Stufe 1, `TS_rechte.csv`), dann die Objekt-Rechte (Stufe 2, `TS_objekte.csv`) und Sonderzustände. Mit `-Testserver` lesend gegen den Testserver. |
| `TS_rechte.csv` | Stufe 1 „Tor“: je Zeile ein Aufruf, je Spalte ein Zugang, im Feld das erwartete Ergebnis |
| `TS_objekte.csv` | Stufe 2 „Objekte“: fremde Klasse/Stufe, eigener/fremder Unterricht, nur eigene Daten, Gründe, Export ≤ Ansicht, schreibende Fälle |
| `TS_daten.json` | fester Datenstand (Kalender, kleiner Grundplan 05A/07A/Q1 mit L1–L4, ein Vertretungstag, Testkonten, Objekte, Datenstand TS-2) |
| `PB-1a.ps1` | Prüfungen ohne Anmeldung (Betriebsart, lesbare 400, Seeds 404); läuft im lokalen Lauf mit, geht auch allein gegen eine laufende API |
| `EB-1.ps1` | EB-1a: Prüfungen im **Produktionstest** über die Desktop-Schnittstelle, nur gegen localhost, erfundene Namen – `-Teil probe` (Probebetrieb: legt Probedaten an wie der Desktop – Kalender/Grundplan „TS-Plan“, Pseudo-Import von drei Schülern, leerer Vertretungstag; echte Vorschau → Sperre „Umgebung“), `-Teil vorher` (Echtbetrieb vor der Freigabe: Sperren „Umgebung“ und „Freigabe“ ohne Zeilen, Vertretungen frei) bzw. `-Teil nachher` (nach der Freigabe: Kalender/Grundplan, echte Vorschau ohne Sperre, Import, „volljährig ab“ geändert/erstmals/fehlt). Push-Schlüssel: Wegwerf-Schlüssel aus `-SchluesselDatei` (Standard `C:\Vertretung\eb1_wegwerf.txt`, dieselbe Datei bekommt die API über `$env:Api__PushKey`), sonst verdeckt abgefragt. **EB-1a-N:** mit `-Admin <name>` fragt das Skript Passwort und Code dieses Admins verdeckt ab und prüft zusätzlich Punkt 1 der Checkliste über `api/betrieb/status` und `probedaten/zaehlen` (Knopf nur im Echtbetrieb ohne echte Daten vor der Freigabe – B1, 399; „1 Datensatz“ – B3); ohne `-Admin` entfallen diese Prüfungen. Danach Rücksicherung der Datenbank. |
| `EB-1_zaehlen.sql` | EB-1a: Zahlen vor/nach „Probedaten entfernen“ und nach dem Import (`psql -f`, nur Zahlen, Vornamen der erfundenen Testschüler und Schlüssel der Checkliste). |

## Aufruf

Terminal 2 im Entwicklungsordner (`z63`), es muss **keine** API laufen:

```powershell
powershell -ExecutionPolicy Bypass -File .\pruefungen\api\TS.ps1
```

Am Ende steht `TS: n OK, 0 FEHL (OK/FEHL je Teil: Tor …, PB-1a …, Objekte …, Sonder …, LT …; …)` und der Pfad des Berichts.
Dauer etwa 2–4 Minuten (davon eine Minute Build). Rückgabe 0 = alles OK, 1 = mindestens ein FEHL oder Abbruch.

Schalter:

- `-OhneBuild` – den Build aus dem letzten Lauf nehmen (nur, wenn sich am Code nichts geändert hat).
- `-Filter konten` – nur Zeilen beider Tabellen, deren „METHODE pfad“ den Text enthält (Vollständigkeit, Datenstand und
  Sonderzustände laufen trotzdem).
- `-NurTor` – nur Stufe 1 (wie TS-1), ohne Objekt-Tabelle, Sonderzustände und lokalen Testserver (Schritt 12).
- `-Offenlassen` – die Wegwerf-API danach weiterlaufen lassen (zum Nachsehen; die Ausgabe nennt Prozess und Beenden-Befehl,
  der Push-Schlüssel steht dann in `C:\Vertretung\TS\pushkey.txt` und wird beim nächsten Lauf gelöscht).

## Was `TS.ps1` lokal tut

1. Vorbereitung: Tabellen und Datenstand lesen, Port 5081 frei? (Eine alte TS-API aus `api.pid` wird beendet, sonst nichts.)
2. `dotnet publish` (Release) nach `C:\Vertretung\TS\app` – eigener Ordner, eine laufende Debug-API stört nicht.
3. Wegwerf-API starten: Umgebung **Development**, Port **5081**, Datenbank **`C:\Vertretung\TS\ts.db`** (vorher gelöscht),
   Anfragebegrenzung aus, Testdatum aus `TS_daten.json` (`heute`), eigener zufälliger Push-Schlüssel, Log `C:\Vertretung\TS\api.log`.
   Einstellungen aus dem Terminal (`Database__…`, `Zugriff__…`, `Entwicklung__Heute`, `VERTRETUNG_EINSTELLUNGEN` …) gelten für
   die TS-API nicht; das Skript nennt die Namen. Die Entwicklungs-API (5080) und `vertretung.db` bleiben unberührt.
4. Datenstand wie vom Desktop: `api/grundplan/push` (mit Kalender), `api/plan/push` (Vertretungstag), dann `api/seed/pseudodaten`
   und `api/auth/seed-konten`.
5. Anmeldungen der acht Testkonten (`TS_daten.json`, Abschnitt `zugaenge`); je Zugang Kürzel, Zuständigkeit bzw. Schüler-Id.
   P7a: Danach schaltet der admin das **Sekretariat** ein (`Sekretariat.An` an, `Sekretariat.FaktorPflicht` aus – Standard ist
   aus bzw. an; nur die Wegwerf-Datenbank). P7b-1: ebenso den **Elternzugang** (`Eltern.An`; Plan Sek I und II, Fehlzeiten nur
   Sek I, Hausaufgaben Sek I und II, Themen nur Sek I – so unterscheiden sich Sek I und Sek II; „Sekretariat gibt Codes aus“ bleibt aus).
   P7b-2: dazu Krankmeldung nur Sek I und Einträge zum Kind nur Sek I mit der Kategorie Hinweis.
6. **Vollständigkeit:** `/openapi/v1.json` gegen `TS_rechte.csv` – ein Aufruf ohne Zeile („neuer Aufruf ohne Rechtezeile“) und eine
   Zeile ohne Aufruf (auch in `TS_objekte.csv`, „passt zu keinem Aufruf“) sind FEHL.
7. Tor-Tabelle, 8. `PB-1a.ps1` gegen die Wegwerf-API.
9. **Datenstand TS-2** (Abschnitt `ts2`): der admin legt die Konten **L3**, **L4** (Lehrkräfte) und **s07A** an; mit dem Startpasswort
   von L3 prüft das Skript den Sonderzustand „Startpasswort“, dann bekommen L3 und L4 ein eigenes (zufälliges) Passwort. Dazu drei
   Stundenblätter am Testdatum (wer fehlt, Thema, Hausaufgabe `TS-HA-05A`/`TS-HA-07A`/`TS-HA-Q1`) und eine Entschuldigung.
   P7a: drei **Fehlmeldungen** (heute, ganzer Tag): `sek` für s05A, `admin` für den ersten Schüler der 07A, `koQ1` für sQ1.
   P7b-1: prüft, dass `eltern` genau mit den Kindern von s05A und sQ1 verknüpft ist, und merkt sich die Verknüpfungen.
   P7b-2: Einträge (L1: Hinweis und Lob für das Kind von s05A, Ermahnung für einen anderen, Klasseneintrag; koQ1: Hinweis für das
   Kind von sQ1), eine Fehlmeldung des admin für morgen (`{meldung_kind}`) und die Anmeldung des volljährigen Testkontos **sVoll**
   (`TS_daten.json`, `zugaenge.schueler_voll` – kein Zugang der Tabellen; `seed/pseudodaten` macht den zweiten Schüler jeder Stufe
   der Sek II volljährig, den ersten nicht).
10. Objekt-Tabelle: **zuerst alle lesenden Zeilen, dann die schreibenden** (PUT/POST) in der Reihenfolge der Datei.
    KZ (447, 448): Abschnitt K – Sammelanlage für Klassenleitung/Stufenkoordination (nur Schüler ihrer Klasse bzw. Stufe) und
    Elterncodes für eine ganze Klasse bzw. Stufe (`api/eltern/sammelcodes`: Vorschau, Gründe, 409 ohne Auswahl; zuletzt erzeugt
    die Stufenkoordination Codes für die Q1).
11. **Sonderzustände:** gesperrtes Konto (Klassenleitung bzw. Stufenkoordination sperrt und entsperrt ein Schülerkonto ihrer
    Zuständigkeit; altes Token ungültig, Anmeldung 401 bzw. 403), Faktor-Pflicht für Lehrkräfte (an, prüfen, aus).
    P7a: **Sekretariat** – ausgeschaltet (403 mit Hinweis, Anmeldung bleibt), Faktor-Pflicht (nur Einrichtung), „gilt als
    Entschuldigung“ (Entschuldigung mit Vermerk „aus Meldung“, kein zweites Übernehmen, Rücknahme löscht sie mit, ab einer
    Stunde keine Entschuldigung).
    P7b-1: **Elternzugang** – Code (Form, nicht in „Elternzugang…“ und nicht im Kontenprotokoll), Einrichten ohne Anmeldung
    (falscher Code, Grenze „Konten je Kind“, Benutzername vergeben, Passwort zu kurz, Erfolg mit klein geschriebenem Code mit
    Leerzeichen und o/l statt 0/1, zweites Einlösen), Kind hinzufügen (falsch, Erfolg, zweimal, schon verknüpft, ersetzter Code),
    Passwort zurücksetzen (altes Token und Passwort ungültig, Startpasswort sperrt), Trennen (Konto bleibt), Konto löschen
    (Verknüpfung weg), Schalter (Elternzugang aus/an, Plan Sek I, was Schüler sehen – Eltern nie mehr als das Kind, Codes des
    Sekretariats), Leseprotokoll, zuletzt die **Login-Bremse** für Codes (429; die Anmeldung mit Passwort bleibt frei).
    P7b-2 (vor dem Elternzugang): Krankmeldung der Eltern mit „gilt als Entschuldigung“ (Vermerk, Quelle bei der KL, „abgemeldet“
    im Stundenblatt, Rücknahme nimmt die Entschuldigung mit), Bereich aus; Einträge **sichtbar ab dem Einschalten** (Kategorie und
    Sek aus/an verbergen ältere, Abstimmung allein verschiebt nichts, Klasseneinträge nie); Leseprotokoll; sVoll: selbst krank
    melden (Schalter, minderjährig 403, doppelt 409, fremde Meldung 404, Rücknahme), Zustimmung (ohne kein Code, mit Code und
    Plan, Widerruf → 404 und „ruht“, Kontenprotokoll); Auskunft eines Elternkontos und des Kindes (PDF).
    EB-1a (vor P7b-2): **Seite Betrieb** – Status in der Entwicklung (7 Punkte, 7 Zeilen), „Probedaten zählen“ mit leerer
    Problemliste (jede Tabelle eingeordnet, 3 behalten), Entfernen und Freigeben → 409 (nur Echtbetrieb), Band in
    `api/auth/me` nur für den Admin, SchILD-Status ohne Umstellung, Punkt 1 ohne Knopf (EB-1a-N, Gegenprobe zu B1), Checkliste (Punkt 4 voll/teilweise/zurück mit
    Protokoll, Punkt 5 mit Kennung, Punkt 7 mit Pflichttext), ungültige Eingaben (400 mit `feld`), „volljährig ab“ nur am
    Monatsersten (400). Am Ende ist die Checkliste wieder leer.
    **LT (437, F3) – Testkonten** (zuletzt): Knopf in der Sammelanlage angeboten (`testkonten`), Vorschau (vier neu), Anlegen
    (vier Konten, ein Startpasswort), zweiter Aufruf (alle vorhanden), Zuordnung (`test-lehrkraft` L1, `test-klassenleitung`
    L1/05A, `test-schueler` in der 05A, `test-eltern` mit Kind), Lehrkraft 403, Anmeldung mit dem Startpasswort (Passwort festlegen).
12. **LT (437, 439–441) – lokaler Testserver:** eine zweite Wegwerf-API aus demselben Build wie `Server\starten.ps1` des
    Testserver-Pakets – Umgebung **Production**, Einstellungsdatei `C:\Vertretung\TS\lt\einstellungen.json` (Probebetrieb,
    Kennzeichen `Betrieb:LokalerTest`, SQLite `lt.db`), Port **5082**, nur `localhost`. Zuerst die **Startprüfung**: in der
    Entwicklung, ohne Probebetrieb, mit PostgreSQL, mit `0.0.0.0`, mit einem Rechnernamen, mit `ASPNETCORE_HTTP_PORTS` und mit
    einem Kestrel-Endpunkt im Netz startet die API nicht (Rückgabe 78, Grund im Text). Dann `admin-anlegen` (Startpasswort,
    Hinweis „zweiter Faktor freiwillig“), Start, `optionen` (`probebetrieb`, `lokalerTest`), OpenAPI 404, Anmeldung **ohne
    zweiten Faktor** (Schalter Standard aus, 439), eigenes Passwort, Band in `api/auth/me` (`lokalerTest`), Seite Betrieb (lokaler
    Test, keine Freigabe), Freigeben 409, Probedaten entfernen nicht möglich, Testkonten ohne Grundplan (vier „nicht möglich“),
    Grundplan vom Desktop und Pseudo-SchILD-Import (zwei Schüler der 05A), Testkonten (vier angelegt), `PB-1a.ps1 -Erwartet
    Probebetrieb`, zuletzt Schalter „Zweiter Faktor für Admins Pflicht“ an → `faktorEinrichten`, Seite Betrieb 403.
    Danach beide APIs beenden, Bericht schreiben.

Bericht: `C:\Vertretung\TS\bericht_<Datum_Uhrzeit>.csv` – je Zeile und Zugang Teil, Soll, Ist, OK/FEHL; bei FEHL die ersten
200 Zeichen der Antwort bzw. die abweichende Prüfung (Tokens unkenntlich; nur erfundene Daten).

## Lesender Lauf gegen den Testserver (336)

```powershell
powershell -ExecutionPolicy Bypass -File .\pruefungen\api\TS.ps1 -Testserver <adresse ohne https://>
```

- Bricht ab, wenn der Server **keinen Probebetrieb** meldet (nie gegen einen Echtserver; Ausnahme Server 2: `-Echtbetrieb`, unten). Nur https, höchstens **eine Anfrage je
  Sekunde**, kein admin, **nichts wird geändert** (nur GET bzw. Ablehnungen; die Anmeldungen setzen „letzte Anmeldung“).
- **Fünf Prüfkonten** (vom admin in der App angelegt bzw. – Eltern – über einen Code eingerichtet, Startpasswort vorher im
  Browser geändert):
  `ts-lehrer` = Lehrkraft mit Kürzel K, `ts-klassenltg` = Klassenleitung der Klasse C **mit demselben Kürzel K** (K unterrichtet in C),
  `ts-schueler` = Schüler der Klasse C, `ts-sekretariat` = Rolle Sekretariat (P7a; das Sekretariat muss in den Einstellungen an
  sein, sonst `-OhneSekretariat`). Passwörter fragt das Skript verdeckt ab (`Read-Host -AsSecureString`), nie gespeichert; hat ein
  Konto einen zweiten Faktor (beim Sekretariat Standard), fragt es danach den Code ab. Eine Faktor-Pflicht ohne eingerichteten Faktor
  bricht ab (zuerst im Browser einrichten). P7b-1: `ts-eltern` = Elternkonto, eingerichtet mit einem Code für das Kind von
  `ts-schueler` (Klasse C; „Elternzugang…“ beim Schüler, dann „Elternzugang einrichten“ auf der Anmeldeseite) – der Elternzugang
  muss an sein, sonst `-OhneEltern`; das Kind der fremden Klasse darf nicht verknüpft sein. Andere Namen: `-PruefLehrer`,
  `-PruefKlassenleitung`, `-PruefSchueler`, `-PruefSekretariat`, `-PruefEltern`.
- **Objekte** ermittelt das Skript aus dem Grundplan des Servers (`api/woche/…` der letzten 14 Tage) und zeigt sie vor dem Lauf
  („weiter? (j/n)“, ohne Rückfrage mit `-Ja`): eigener Unterricht = eine zurückliegende Stunde von K in C mit Klassenbuch; eine Stunde
  einer anderen Lehrkraft in C; die fremde Klasse (`-FremdeKlasse`, Standard **06B**, K darf dort nicht unterrichten) mit einer Stunde;
  ein Kurs; ein Schüler der fremden Klasse; das Konto von `ts-schueler`; P7b-1 das erste Kind von `ts-eltern` (`{kind}`) und
  der Schüler der fremden Klasse als `{kind_fremd}`.
- **Tor-Tabelle:** `anonym` und `desktop_falsch` für alle Zeilen (Endung `E` dort **404**); `lehrer`, `klassenltg`, `schueler_si`,
  `sekretariat`, `eltern` als die Prüfkonten nur für **GET**-Zeilen. Erwartet auf dem Testserver: „Sekretariat gibt Codes aus“
  **aus** (Standard), „Themen für Schüler“ **an** (Standard). **Objekt-Tabelle:** nur Zeilen mit `ort` = `beide`, nur diese Zugänge.
  Erlaubte **teure Exporte** (Klassenbuch-PDF, Kursheft, Fehlzeiten-CSV) laufen dort nicht (Download-Protokoll, Last) – nur ihre
  Ablehnungen; die Ausgabe zählt sie als „übersprungen“.
- Bericht `C:\Vertretung\TS\bericht_testserver_<Datum_Uhrzeit>.csv`. Dauer etwa 15 Minuten (mit Sekretariat und Eltern).

### Lokaler Testserver (LT)

```powershell
powershell -ExecutionPolicy Bypass -File .\pruefungen\api\TS.ps1 -Testserver localhost:5080 -PruefLehrer test-lehrkraft -PruefKlassenleitung test-klassenleitung -PruefSchueler test-schueler -PruefEltern test-eltern -OhneSekretariat
```

- Gegen den **lokalen Testserver** dieses Rechners (`Testserver starten.cmd` aus `Stundenplan-Testserver.zip`): Unter
  `localhost` bzw. `127.0.0.1` geht TS über **http** und verlangt das Kennzeichen `lokalerTest` in `api/auth/optionen` (sonst
  Abbruch – z. B. gegen die Entwicklungs-API). `-Echtbetrieb` gibt es dort nicht.
- Prüfkonten: die **Testkonten** (Konten verwalten → Sammelanlage → „Testkonten anlegen“), vorher im Browser je ein eigenes
  Passwort festlegen; Elternzugang in den Einstellungen an (sonst `-OhneEltern`), kein Sekretariat (`-OhneSekretariat`).
  Der Grundplan muss Stunden in den **letzten 14 Tagen** haben (eigener Unterricht von K in C) und K darf in der fremden Klasse
  (`-FremdeKlasse`, Standard 06B) nicht unterrichten.

### Server im Echtbetrieb (TS-E, nur Server 2 mit Musterdaten)

```powershell
powershell -ExecutionPolicy Bypass -File .\pruefungen\api\TS.ps1 -Testserver <adresse ohne https://> -Echtbetrieb
```

- Für einen Testserver im **Echtbetrieb** mit Musterdaten (EB-E, Server 2) – nie gegen den Server einer Schule. Ohne `-Echtbetrieb`
  bleibt der Schutz oben unverändert (Abbruch, wenn kein Probebetrieb).
- Verlangt: **kein** Probebetrieb, **kein** Testdatum, OpenAPI **404** (kein Entwicklungsserver). Vor dem Lauf die **Adresse noch
  einmal eintippen** – auch mit `-Ja` (das überspringt nur „weiter? (j/n)“).
- Sonst wie oben: nur GET bzw. Ablehnungen, eine Anfrage je Sekunde, kein admin, dieselben Tabellen und Prüfkonten (jetzt Personen
  der Musterdaten; Sekretariat und Elternzugang in den Einstellungen an bzw. `-OhneSekretariat`, `-OhneEltern`).
- **Keine Antworttexte:** Antworten des Servers erscheinen weder in der Ausgabe noch im Bericht – nur ihre Länge
  („[Antwort n Zeichen – im Echtbetrieb nicht angezeigt]“), Werte in Inhaltsprüfungen als `[Wert]`. Die Objekte zeigt das Skript wie
  oben nur mit Ids, Kürzeln und Klassen. Ein FEHL klärt man im Browser.
- Bericht `C:\Vertretung\TS\bericht_echtbetrieb_<Datum_Uhrzeit>.csv` (nicht OneDrive, nicht in den Chat – nur die Summenzeile
  „TS Echtbetrieb: n OK, 0 FEHL“).

## Die Tabelle `TS_rechte.csv` (Stufe 1)

UTF-8 ohne BOM, Trennzeichen `;`, **nur ASCII** (ae/oe/ue). Zeilen mit `#` am Anfang sind Kommentare.

```
methode;pfad;koerper;anonym;desktop;desktop_falsch;admin;lehrer;klassenltg;stufenkoord;schueler_si;schueler_sii;sekretariat;eltern;hinweis
```

**Zugänge (Spalten):** `anonym` (ohne alles) · `desktop` (richtiger Push-Schlüssel `X-Api-Key`, ohne Anmeldung) · `desktop_falsch`
(falscher Schlüssel) · `admin` · `lehrer` (L1) · `klassenltg` (kl05A, Kürzel L1, Klassenleitung 05A) · `stufenkoord` (koQ1, Kürzel L2,
Stufe Q1) · `schueler_si` (s05A) · `schueler_sii` (sQ1) · `sekretariat` (sek, P7a: erreicht nur `api/meldungen`, `api/auth` und
`api/gesundheit` – alles andere 403 ohne Text durch die Mittelschicht; Desktop-Schnittstellen bleiben 401) · `eltern` (Konto
`eltern`, P7b-1: verknüpft mit den Kindern von s05A und sQ1; erreicht nur `api/eltern`, `api/auth` und `api/gesundheit`, sonst
ebenso 403 ohne Text; der zweite Faktor ist freiwillig möglich).

**Werte:**

| Wert | Bedeutung | bestanden bei |
|---|---|---|
| `+` | Tor offen, diese Rolle darf das | jede Antwort außer 401, 403, 429 und 5xx (also 2xx, 400, 404, 409 …) |
| `401` | nicht angemeldet bzw. Schlüssel falsch | genau 401 |
| `403` | Ablehnung durch das **Tor** (`[Authorize]`, Richtlinie `PlanLesen`) bzw. `Forbid()` | genau 403 **ohne** Antworttext |
| `403A` | Ablehnung **in der Aktion** (Objekt- bzw. Rollenprüfung im Code, z. B. „nur Klassenleitung der Klasse“) | genau 403 **mit** Text (`fehler`) |
| `-` | wird für diesen Zugang nicht ausgeführt (der Aufruf änderte sonst Daten) | – |
| Endung `E` | nur Entwicklung (`[NurEntwicklung]`): lokal gilt der Wert davor, im Echt- und Probebetrieb 404 | – |

**Körper:** leer = keiner · `kaputt` = unlesbares JSON (`{"ts-pruefung":`) – ein erlaubter Zugang bekommt 400, **bevor** die
Aktion läuft, geändert wird nichts · sonst JSON wörtlich (ohne `;`), z. B. `{}`, wenn die Rechteprüfung in der Aktion vor der
Prüfung der Angaben liegt (dann zeigt die Zeile `403A` statt `+` für Rollen ohne Recht).

**Pfad:** Platzhalter `{heute}`, `{schuljahr}` und die Objekte `{klasse}`, `{lehrer}`, `{unr}`, `{stunde}`, `{datum}`, `{kurs}`
(lokal aus `TS_daten.json`, Abschnitt `objekte`: 05A, L1, UNr 101 = L1/D/05A Montag 1. Stunde, Kurs `DL1_Q1_L2`; gegen den
Testserver dort ermittelt) bzw. eine nicht vorhandene Id `999999` (erlaubter Zugang → 404, nichts geändert). Eine Zeile gehört zu
dem Aufruf aus `/openapi/v1.json`, dessen Vorlage passt (bei mehreren der genaueste: `api/konten/rechte` vor `api/konten/{id}`).

## Die Tabelle `TS_objekte.csv` (Stufe 2)

```
methode;pfad;koerper;admin;lehrer;klassenltg;stufenkoord;schueler_si;schueler_sii;lehrer3;lehrer4;sekretariat;eltern;ort;pruefung;hinweis
```

**Zugänge:** wie oben, dazu `lehrer3` (L3) und `lehrer4` (L4) – am Vertretungstag hat L3 Fortbildung (1./2. Std. 07A, 1. Std. vertritt
L4) und vertritt L1 (Dienstbefreiung, 3. Std. 05A).

**Feld:** `Status [Prüfungen]`, mit Leerzeichen getrennt. Status: `200` (2xx), `400`, `401`, `403` (ohne Text), `403A` (mit Text),
`404`, `409`, `-` (nicht ausführen). Prüfungen im Feld gelten für diesen Zugang, in der Spalte `pruefung` für alle Zugänge der Zeile – nur bei 2xx:

| Prüfung | bestanden, wenn |
|---|---|
| `kein-grund` | die Antwort kein Feld `grund` bzw. `bemerkung` enthält |
| `grund-nur-eigene` | (`plan/lehrer`) jede Stunde mit Grund das eigene Kürzel als `originalLehrer` hat (admin: entfällt) |
| `json:a.b=w` | der Wert an der Stelle `a.b` gleich `w` ist (`null` = leer; bei einer Liste: enthält `w`) |
| `anzahl:liste=n` | die Liste genau `n` Elemente hat (`@` = die Antwort selbst) |
| `alle:liste.feld=w` | die Liste **mindestens ein** Element hat und jedes `feld = w` (bei einer Liste: enthält `w`) |
| `T:text` / `!T:text` | der Text vorkommt / nicht vorkommt (ohne Leerzeichen) |
| `typ:mime` | die Antwort diese Art hat (`application/pdf`, `text/csv`) |
| `csv-wie:pfad` | die CSV genau die Schüler der Ansicht `pfad` enthält (gleicher Zugang; Zeilen ohne Kurs) – „Export ≤ Ansicht“ (46) |

**Platzhalter** zusätzlich: `{klasse_fremd}`, `{stufe}`, Unterrichte `{unr_kl}`/`{lehrer_kl}`/`{stunde_kl}`/`{datum_kl}` (andere
Lehrkraft in der Klasse der KL), `…_fremd` (fremde Klasse), `…_stufe` (Kurs der Stufe); aus dem Lauf `{schueler}` (s05A),
`{schueler2}`, `{schueler_fremd}`, `{schueler_stufe}` (sQ1), `{konto}`, `{konto_fremd}` (s07A), `{konto_stufe}`, `{fz}`, `{fz_fremd}`,
`{fz_stufe}` (Fehlstunden am Testdatum), P7a `{meldung}`, `{meldung_fremd}`, `{meldung_stufe}` (Fehlmeldungen) und `{schueler_q}`
(Vor- und Nachname von s05A für die Suche), P7b-1 `{kind}` (Kind von s05A), `{kind_stufe}` (Kind von sQ1), `{kind_fremd}` (erster
Schüler der 07A, nicht verknüpft), `{verkn}`/`{verkn_stufe}` (Verknüpfungen von `eltern`), `{konto_eltern}`, P7b-2
`{meldung_kind}` (Meldung des admin für das Kind von s05A, morgen); je Zugang `{ich}`
(Kürzel; Sekretariat und Eltern: L1), `{zust}` (Zuständigkeit), `{ich_schueler}`.

**`ort`:** `beide` = auch gegen den Testserver (nur GET, nur Platzhalter, die es dort gibt) · `lokal` = nur Wegwerf-API (feste Texte
und Anzahlen, Stufe, schreibende Zeilen). Schreibende Zeilen laufen nach allen lesenden; sie ändern nur die Wegwerf-Datenbank.

## Pflege (Entscheidung 337)

- **Neuer Aufruf:** Der Lauf meldet „FEHL neuer Aufruf ohne Rechtezeile: POST api/…“. Zeile in `TS_rechte.csv` ergänzen: Sollwerte
  aus dem Tor (Attribute an Controller und Aktion) und den Prüfungen in der Aktion ablesen und mit den Leitentscheidungen abgleichen.
  Schreibende Aufrufe mit `kaputt` bzw. `999999`; Aufrufe, die auch ohne Körper etwas ändern, für Zugänge mit Recht `-`.
  Hat der Aufruf ein Objekt (Klasse, Unterricht, Schüler, Konto), gehört eine Zeile nach `TS_objekte.csv`.
- **Neue Rolle** (AU; Sekretariat seit P7a, Eltern seit P7b-1): neue Spalte in beiden Tabellen, `$Zugaenge` bzw. `$ObjZugaenge` in `TS.ps1`, Konto in
  `TS_daten.json` (`zugaenge`) bzw. in `api/auth/seed-konten`.
- **Bewusst geänderte Regel:** Zeile ändern und die Entscheidung im Hinweis nennen.
- **Ein FEHL blockiert den Commit**, bis er geklärt ist (Fehler im Code oder bewusst geänderte Regel). Der TS-Lauf gehört in
  jede Testanleitung (lokal vor dem Commit; nach dem Update lesend gegen den Testserver).

## Grenzen

Nicht abgedeckt: Aussehen, Handy, PDFs im Detail (nur Art und Recht), Desktop (WPF), Firefox; `AdminNurSchule` (bräuchte einen
zweiten Start der Wegwerf-API, bisher von Hand geprüft: PB-E-Korrektur §5). P7b-2: das tägliche Aufräumen (Codes, Elternkonten
ohne Kind – Zeitstempel der echten Uhr gegen das Testdatum), „Rücknahme nur am selben Tag“ (echte Uhr) und die Sperre der
Sek-II-Schalter im Echtbetrieb (351; die Wegwerf-API hat nur Pseudodaten).
