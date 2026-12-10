# UV aus SchILD (`UV_aus_SchILD.ps1`)

Erzeugt aus einem SchILD-NRW-3-Export eine **Unterrichtsverteilung als `GPU002.TXT`** (Untis-Format), die der Desktop mit
**Knopf 6 „UV als GPU importieren“** in das Blatt „UV“ einer Plandatei einliest. Gedacht für die **Testschule Echt**
(Server 2): Der Plan bekommt genau die Klassen, Kurse, Fächer und Kürzel der SchILD-Musterdaten, damit die Zuordnung
SchILD ↔ Stundenplan beim Import greift. Vorschlag und Entscheidungen: `claude/UV-aus-SchILD_Vorschlag.md` (380–388).

## Woher die Daten kommen

| UV-Zeile | Quelle | Fach | Klasse(n) | Lehrer | Wst | Schülergruppe |
|---|---|---|---|---|---|---|
| Oberstufenkurs | `Kurse.dat`, Jahrgang EF/Q1/Q2 | „D G1“, „M L2“ (Fach, Kursart, laufende Nummer je Stufe) | Stufe | Kursleiter | Wochenstd. | `DG1_EF_<Kürzel>` |
| Sek-I-Kurs | `Kurse.dat` mit KursBez | Fach | Klasse aus `Kurse.dat` bzw. Klassen der Teilnehmer (Leistungsdaten + Basisdaten) | Kursleiter | Wochenstd. | `<Fach>_<Klassen>_<Kürzel>` |
| Klassenverband | `SchuelerLeistungsdaten.dat` ohne Kurs, je Klasse + Fach + Fachlehrer | Fach | Klasse | Fachlehrer | häufigster Wert > 0, sonst geschätzt | – |

- Kursart → Kennung: LK „L“, GK „G“, ZK „ZK“, VTF „Ver“, PJK „PJ“, sonst „K“.
- Fehlt eine Lehrkraft, steht ein Platzhalter `NN1`, `NN2` … (je Kurs bzw. je Klasse und Fach) – im Bericht genannt.
- **Parallelgruppen Sek I:** Religion/Philosophie (ER, KR, PP …), Wahlpflicht (WP …) und Fremdsprachen mit Ziffer (F7, L7 …)
  bekommen je Jahrgang eine gemeinsame KKK (`07-REL`, `07-WP`, `07-SPR`) – sie dürfen gleichzeitig liegen.
- Doppelstunden und „ZeilenText-2“ wie im Beispiel-Plan: Oberstufe „S2 Block“, ab 2 Wst. genau eine Doppelstunde; Sek I
  „S1 Vorm.“, höchstens eine Doppelstunde.
- **Ohne Wochenstunden** (leer bzw. 0 – in den Musterdaten häufig, in 10A–10D immer) schätzt das Skript: häufigster Wert desselben
  Fachs im selben Jahrgang, sonst desselben Fachs, sonst 2; in der UV steht dann in der Spalte „Text“ „Wst geschaetzt“.
  `-OhneSchaetzung` lässt solche Unterrichte weg.
- **Schienen (Standard):** Oberstufenkurse derselben Stufe und Schiene (Spalte „Schienen“ in `Kurse.dat`) bekommen je
  Wochenstundenzahl eine gemeinsame U-Nr und die KKK `<Stufe>-<Schiene>` – so liegen sie parallel, und die Stufe braucht nur so viele
  Stunden wie ihre Schienen. `-OhneSchienen` schaltet das ab.

## Datenschutz

Die Exporte der Musterdatenbank gelten als echte Daten. Das Skript liest Schülernamen nur im Speicher (Klasse je
Schüler); `GPU002_aus_SchILD.TXT` und `Bericht_UV_aus_SchILD.txt` enthalten **keine** Schülerdaten, nur Klassen, Kurse,
Fächer, Kürzel und Zahlen. Liegt Quelle oder Ziel in OneDrive, bricht es ab.

## Ablauf (Testschule Echt, Ordner z64)

1. Vorlage kopieren (Blätter wie Zeitraster „Lös“, Parameter, Farben kommen mit) – `docs\Beispiel-Stundenplan.xlsx` aus dem
   Repo bzw. `Testdaten\Beispiel-Stundenplan.xlsx` aus dem Testserver-Paket, z. B. aus dem Repo-Ordner:
   `Copy-Item .\docs\Beispiel-Stundenplan.xlsx C:\Vertretung\Testschule_Echt\Gymnasium_Plan.xlsx`
2. UV erzeugen:
   `powershell -ExecutionPolicy Bypass -File .\pruefungen\schild\UV_aus_SchILD.ps1 -Ordner C:\Vertretung\SchILD3-Muster_2026-11-23`
   → Bericht auf dem Bildschirm und in `C:\Vertretung\Testschule_Echt\Bericht_UV_aus_SchILD.txt`.
3. Desktop (z64): Knopf 1 → `C:\Vertretung\Testschule_Echt\Gymnasium_Plan.xlsx` → Knopf 6 → `GPU002_aus_SchILD.TXT`,
   **Überschreiben** = ja, Zeichensatz automatisch.
4. In Excel die Beispieldaten entfernen, die zum alten Plan gehören: in **„Fix UNrn“** und **„Plan“** alles ab Spalte C leeren,
   im Blatt **„ZWL“** die Zeitwünsche der Beispiel-Lehrkräfte (L6, L8, L14, L30, L46, L60) löschen; **„ZWK“** (Zeitfenster der
   Klassen 05A–10D, EF, Q1, Q2) an die Klassen der Musterschule anpassen. Stammdaten (Knopf 21) und Klassengruppen prüfen, dann
   Solverlauf (Knopf 10; notfalls Teilplan).

## Angaben

`-Ordner` (Pflicht) · `-Ziel` (Standard `C:\Vertretung\Testschule_Echt`) · `-Jahr`, `-Abschnitt` (Standard: häufigster in
`Kurse.dat`) · `-OhneSchienen` · `-OhneSchaetzung` · `-ErsteUNr` (Standard 1).
