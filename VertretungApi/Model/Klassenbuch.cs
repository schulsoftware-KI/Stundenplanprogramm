namespace VertretungApi.Model;

// =====================================================================
//  Klassenbuch-Datenmodell (Phase 1A, erweitert in Phase 3.1).
//  Klasse (Sek I) und Kurs (Sek II) werden EINHEITLICH als "Lerngruppe"
//  modelliert; Schüler ↔ Lerngruppe ist n:m über Zugehoerigkeit.
//
//  Phase 3.1:
//   - Lerngruppe Typ "Gruppe": Teilgruppe der Sek I mit Schülergruppe laut
//     Grundplan (Religion, WP, Differenzierung, AG über Klassen). Die
//     Fachlehrkraft stellt sie selbst aus den Schülern der genannten Klassen
//     zusammen. Bezeichnung = Schülergruppe, z. B. "ER_05A05B05C05D_L88".
//     Gibt es den Datensatz, gilt die Gruppe als „zusammengestellt".
//   - Lektion: eine konkrete Stunde mit Klassenbuch. Identifiziert wie im
//     Wochenplan über (Datum, Stunde, UNr laut Grundplan, Lehrkraft laut
//     Grundplan) – unabhängig von Lerngruppen-Ids, die ein Pseudodaten-Seed
//     neu vergibt. Entsteht erst beim ersten Speichern.
//   - Anwesenheit: nur Abweichungen (fehlt, verspätet, beurlaubt, schulische
//     Veranstaltung). Wer keinen Eintrag hat, war anwesend – sofern die
//     Lektion als „erfasst" vermerkt ist.
//   - KlassenbuchProtokoll: Änderungshistorie (wer, wann, alt → neu).
//
//  Phase 3.2 (Entschuldigungen/Fehlzeiten):
//   - Jede Fehlstunde/Verspätung (Anwesenheit) trägt eine Bewertung
//     (offen/entschuldigt/unentschuldigt) samt Grund-Kategorie.
//   - Entschuldigung: Zeitraum (von–bis) eines Schülers; deckt alle
//     Fehlstunden und Verspätungen darin ab – auch später nachgetragene.
//     „Beurlaubt" und „schulische Veranstaltung" sind keine Fehlzeit (BU,
//     Entscheidung 455, 15.12.2026 – vorher galt „beurlaubt" als entschuldigt).
//
//  Phase 3.3 (Unterrichtsinhalt + Hausaufgaben, Entscheidungen 19–30):
//   - Lektion trägt Thema und Hausaufgabe (mit Fälligkeit). Gespeichert wird
//     im Stundenblatt zusammen mit der Anwesenheit (eine Version).
//   - UnterrichtEinstellung: je Unterricht (Schuljahr, UNr, Lehrkraft laut
//     Plan), ob Schüler die Hausaufgaben sehen (Standard: ja).
//
//  Phase 3.4 (Klassenbucheinträge, Entscheidungen 31–39, Nutzer 04.11.2026):
//   - KlassenbuchEintrag: Klasseneintrag (betrifft die Lerngruppe der Stunde)
//     oder Schülereintrag (je Person ein eigener Datensatz). Gehört zu einer
//     Stunde (Schlüssel wie die Lektion) – Klassenleitung/Stufenkoordination/
//     Admin können Schülereinträge auch ohne Stunde (nur mit Datum) anlegen.
//   - Ändern/Löschen nur Verfasser und Admin; Änderungen in der Historie
//     (KlassenbuchProtokoll mit EintragId). Beim Löschen bleibt nur
//     „… gelöscht (Kategorie, Datum)“ – ohne Text und ohne Schüler.
//
//  Alle Datensätze tragen IstPseudo: in der Entwicklung nur synthetische
//  Daten; echte SchILD-Daten kommen erst im Produktivsystem (Phase 5).
// =====================================================================

/// <summary>Klasse (Sek I), Kurs (Sek II) oder Gruppe (Sek-I-Teilgruppe, Phase 3.1).</summary>
public enum LerngruppeTyp { Klasse, Kurs, Gruppe }

public enum Kursart { Keine, GK, LK, VK, PJK }   // Grund-/Leistungs-/Vertiefungs-/Projektkurs

public class Lerngruppe
{
    public int Id { get; set; }
    public LerngruppeTyp Typ { get; set; }
    public string Bezeichnung { get; set; } = "";   // "05A", "Q1 M LK1" bzw. Schülergruppe
    public string Stufe { get; set; } = "";          // "05".."10", "EF", "Q1", "Q2"
    public string? Fach { get; set; }                // bei Kurs/Gruppe gesetzt
    public Kursart Kursart { get; set; } = Kursart.Keine;
    public string? LehrerKuerzel { get; set; }
    public string Schuljahr { get; set; } = "";
    public bool IstPseudo { get; set; }

    // Phase 3.1 (Gruppe): zuletzt zusammengestellt von/am (UTC).
    public string? BearbeitetVon { get; set; }
    public DateTime? BearbeitetAm { get; set; }

    // Phase 5.2b (Entscheidung 81/164): "SchILD", wenn der SchILD-Import die Lerngruppe angelegt
    // bzw. übernommen hat; leer = selbst angelegt (Seed, Gruppe der Fachlehrkraft).
    public string? Quelle { get; set; }
    // Ab diesem Tag kommt die Liste aus SchILD; eine Gruppe ist ab dann im Gruppeneditor nur lesbar.
    public DateOnly? SchildAb { get; set; }
    // Phase 5.2c (Entscheidung 191; gefüllt ab 5.2c-2): Klassenleitung laut Klassen.dat (Plan-Kürzel,
    // mehrere mit Komma) – nur bei Klassen; Vorschlag für die Zuständigkeit der Konten (74).
    public string? Klassenleitung { get; set; }

    public List<Zugehoerigkeit> Mitglieder { get; set; } = new();
}

public class Schueler
{
    public int Id { get; set; }
    public string Nachname { get; set; } = "";
    public string Vorname { get; set; } = "";
    public string Stufe { get; set; } = "";          // Jahrgang des Schülers
    // Phase 5.2b (Entscheidungen 72/85/164): Prüfsumme (HMAC) aus Nachname + Vorname + Geburtsdatum,
    // gebildet im Desktop mit einem Schlüssel, der nur auf dem Verwaltungsrechner liegt. Keine SchILD-Id.
    public string? ExtId { get; set; }
    public bool IstPseudo { get; set; }

    // Phase 5.2b (Entscheidung 164): Stand laut SchILD-Import. Leer = aktiv (Seed, ältere Daten).
    public string? Status { get; set; }                // aktiv | beurlaubt | extern | abgang
    public DateOnly? AbgangAm { get; set; }
    public string? ExtIdSchild { get; set; }           // HMAC aus der SchILD-ID (falls exportiert)
    public string? ExtIdVornameGeb { get; set; }       // HMAC aus Vorname + Geburtsdatum (für 5.2c)
    public string? ExtIdNachnameGeb { get; set; }      // HMAC aus Nachname + Geburtsdatum (für 5.2c)
    public DateTime? ImportAm { get; set; }            // UTC, letzter SchILD-Import dieses Schülers

    // P7b (Entscheidungen 154, 351; Migration „Elternzugang“): volljährig ab (immer der 1. eines Monats; kommt mit EB-2 aus dem
    // Desktop-Import, bis dahin aus seed/pseudodaten). Ab dann ruht der Elternzugang – außer das Kind erlaubt ihn weiter
    // (ElternNachVolljaehrigkeit, seit ElternZustimmungAm; Schalter im Schülerkonto mit P7b-2).
    public DateOnly? VolljaehrigAb { get; set; }
    public bool ElternNachVolljaehrigkeit { get; set; }
    public DateTime? ElternZustimmungAm { get; set; }  // UTC

    public List<Zugehoerigkeit> Zugehoerigkeiten { get; set; } = new();
}

/// <summary>
/// Verknüpft einen Schüler mit einer Lerngruppe (Klasse/Kurs/Gruppe) im Schuljahr.
/// Phase 5.2b (Entscheidungen 68/79/165): gilt von <see cref="GueltigVon"/> bis <see cref="GueltigBis"/>
/// (jeweils einschließlich; leer = ab Schuljahresbeginn bzw. offen). Ein Schüler kann deshalb im
/// selben Schuljahr mehrmals in derselben Lerngruppe stehen (verschiedene Zeiträume).
/// Abfragen nutzen <c>Services/Gueltigkeit.cs</c> – maßgeblich ist der Tag der Stunde.
/// </summary>
public class Zugehoerigkeit
{
    public int Id { get; set; }
    public int SchuelerId { get; set; }
    public Schueler? Schueler { get; set; }
    public int LerngruppeId { get; set; }
    public Lerngruppe? Lerngruppe { get; set; }
    public string Schuljahr { get; set; } = "";

    public DateOnly? GueltigVon { get; set; }
    public DateOnly? GueltigBis { get; set; }
    /// <summary>Hand (Gruppe der Fachlehrkraft) | Seed | SchILD; leer = ältere Zeile (wie Hand bzw. Seed).</summary>
    public string? Quelle { get; set; }
}

/// <summary>
/// Eine konkrete Stunde mit Klassenbuch (Phase 3.1), Tabelle "KlassenbuchLektionen".
/// Schlüssel: (Datum, Stunde, GrundUNr, GrundLehrer). Die übrigen Felder sind eine
/// Momentaufnahme beim letzten Speichern (Grundlage für spätere Auswertungen).
/// Löst die ungenutzte Phase-1A-Lektion ab (Tabelle "Lektionen", nur eine Lerngruppe).
/// </summary>
public class Lektion
{
    public int Id { get; set; }
    public DateOnly Datum { get; set; }
    public int Stunde { get; set; }
    public int GrundUNr { get; set; }                  // UNr laut Grundplan (Zusatzstunde: aus der Vertretung)
    public string GrundLehrer { get; set; } = "";      // Lehrkraft laut Grundplan, GROSS geschrieben
    public string Schuljahr { get; set; } = "";

    public int UNr { get; set; }                       // gehaltene UNr (bei Verlegung: die verlegte)
    public string Fach { get; set; } = "";
    public string Lehrer { get; set; } = "";           // haltende Lehrkraft
    public string Status { get; set; } = "Normal";     // Normal | Vertreten | VerlegtHin | Betreuung | EVA | …
    public string Lerngruppen { get; set; } = "";      // komma-separiert
    public string Klassen { get; set; } = "";          // komma-separiert (Rohwerte, bei Kursen EF/Q1/Q2)

    public string? ErfasstVon { get; set; }            // erste Erfassung (Benutzername)
    public DateTime? ErfasstAm { get; set; }           // UTC
    public string? GeaendertVon { get; set; }          // letzte Änderung
    public DateTime? GeaendertAm { get; set; }         // UTC
    public int Version { get; set; }                   // erhöht sich bei jedem Speichern (Konflikterkennung)
    public bool IstPseudo { get; set; }

    // Phase 3.3: Unterrichtsinhalt und Hausaufgabe. Schreiben dürfen die haltende und die
    // ursprüngliche Lehrkraft sowie Admin; jede Änderung kommt in die Historie.
    public string? Thema { get; set; }                 // bis 300 Zeichen
    public string? Hausaufgabe { get; set; }           // bis 2000 Zeichen, Zeilenumbrüche erlaubt
    public DateOnly? HausaufgabeFaellig { get; set; }  // gesetzt, sobald eine Hausaufgabe eingetragen ist

    public List<Anwesenheit> Anwesenheiten { get; set; } = new();
}

/// <summary>
/// Einstellungen eines Unterrichts (Phase 3.3), Tabelle "UnterrichtEinstellungen".
/// Unterricht = UNr + Lehrkraft laut Plan im Schuljahr. Ohne Datensatz gelten die Standardwerte.
/// Keine personenbezogenen Schülerdaten – bleibt bei einem neuen Pseudodaten-Seed erhalten.
/// </summary>
public class UnterrichtEinstellung
{
    public int Id { get; set; }
    public string Schuljahr { get; set; } = "";
    public int UNr { get; set; }
    public string Lehrer { get; set; } = "";              // GROSS geschrieben
    public bool HausaufgabenSichtbar { get; set; } = true; // Entscheidung 30: Standard sichtbar
    public string? GeaendertVon { get; set; }
    public DateTime? GeaendertAm { get; set; }            // UTC
}

/// <summary>Status einer Schülerin / eines Schülers in einer Lektion. Anwesend wird nicht gespeichert.</summary>
public enum AnwesenheitStatus { Anwesend = 0, Fehlt = 1, Verspaetet = 2, Beurlaubt = 3, Schulveranstaltung = 4 }

/// <summary>Bewertung einer Fehlstunde bzw. Verspätung (Phase 3.2).</summary>
public enum FehlBewertung { Offen = 0, Entschuldigt = 1, Unentschuldigt = 2 }

/// <summary>
/// Grund einer Entschuldigung – nur als Kategorie, kein Freitext (Phase 3.2). P6b (Entscheidung 236): „ohne Angabe“, wenn
/// der Schalter „Grund der Entschuldigung erfassen“ aus ist bzw. ein Grund mit „Vorhandene Gründe entfernen…“ gelöscht
/// wurde (gespeichert als Zahl – keine Migration).
/// </summary>
public enum FehlGrund { Krankheit = 0, Arzttermin = 1, Familiaer = 2, Sonstiges = 3, OhneAngabe = 4 }

/// <summary>Abweichung von „anwesend" in einer Lektion (Phase 3.1, Bewertung Phase 3.2).</summary>
public class Anwesenheit
{
    public int Id { get; set; }
    public int LektionId { get; set; }
    public Lektion? Lektion { get; set; }
    public int SchuelerId { get; set; }
    public Schueler? Schueler { get; set; }
    public AnwesenheitStatus Status { get; set; }
    public int? Minuten { get; set; }                  // nur bei Verspaetet
    public string? GeaendertVon { get; set; }
    public DateTime GeaendertAm { get; set; } = DateTime.UtcNow;

    // Phase 3.2: Bewertung (gilt nur für Fehlt und Verspaetet; Beurlaubt und Schulveranstaltung sind keine Fehlzeit).
    public FehlBewertung Bewertung { get; set; } = FehlBewertung.Offen;
    public FehlGrund? Grund { get; set; }
    public int? EntschuldigungId { get; set; }         // gesetzt, wenn ein Zeitraum sie abdeckt
    public string? BewertetVon { get; set; }
    public DateTime? BewertetAm { get; set; }          // UTC
    // Von Klassenleitung/Stufenkoordination/Admin bewertet (einzeln oder per Zeitraum):
    // Die Kurslehrkraft (Oberstufe) kann die Bewertung dann nicht mehr ändern.
    public bool Festgelegt { get; set; }
}

/// <summary>
/// Entschuldigung eines Schülers für einen Zeitraum (Phase 3.2). Eingetragen von Klassenleitung
/// bzw. Stufenkoordination oder Admin; deckt alle Fehlstunden und Verspätungen von
/// <see cref="Von"/> bis <see cref="Bis"/> ab.
/// </summary>
public class Entschuldigung
{
    public int Id { get; set; }
    public int SchuelerId { get; set; }
    public Schueler? Schueler { get; set; }
    public DateOnly Von { get; set; }
    public DateOnly Bis { get; set; }
    public FehlGrund Grund { get; set; }
    public string ErfasstVon { get; set; } = "";
    public DateTime ErfasstAm { get; set; } = DateTime.UtcNow;   // UTC
    public bool IstPseudo { get; set; }
}

/// <summary>
/// Änderungshistorie des Klassenbuchs (Phase 3.1): jede Änderung an der Anwesenheit
/// (alt → neu), die erste Erfassung einer Lektion und Änderungen an Gruppenlisten.
/// Keine Änderungsfrist – dafür ist jede Änderung nachvollziehbar.
/// </summary>
public class KlassenbuchProtokoll
{
    public int Id { get; set; }
    public DateTime Zeit { get; set; } = DateTime.UtcNow;   // UTC
    public string Akteur { get; set; } = "";                // Benutzername
    public string Art { get; set; } = "";                   // Anwesenheit | Erfasst | Gruppe | Bewertung | Entschuldigung
                                                            // | Thema | Hausaufgabe | Sichtbarkeit (Phase 3.3)
                                                            // | Eintrag | EintragGeloescht (Phase 3.4)
    public int? LektionId { get; set; }
    public string? Gruppe { get; set; }                     // Schülergruppe bei Art "Gruppe"; "UNr|LEHRER" bei "Sichtbarkeit";
                                                            // Schlüssel der Stunde ("Datum|Stunde|UNr|LEHRER") bei "Eintrag…"
    public int? SchuelerId { get; set; }
    public string? Alt { get; set; }
    public string? Neu { get; set; }
    public bool IstPseudo { get; set; }

    // Phase 3.4: Klassenbucheintrag, zu dem die Zeile gehört (neue Spalte, per Nachrüstung).
    public int? EintragId { get; set; }
}

/// <summary>Klasseneintrag (Lerngruppe der Stunde) oder Schülereintrag (eine Person) – Phase 3.4.</summary>
public enum KbEintragArt { Schueler = 0, Klasse = 1 }

/// <summary>
/// Kategorie eines Klassenbucheintrags (Entscheidung 32). Schülereintrag: Lob, Hinweis, Ermahnung,
/// HausaufgabeVergessen, MaterialVergessen. Klasseneintrag: Vorkommnis, Hinweis, Lob.
/// Formale Ordnungsmaßnahmen (§ 53 SchulG NRW) gehören nicht hierher.
/// </summary>
public enum KbEintragKategorie
{
    Lob = 0, Hinweis = 1, Ermahnung = 2, HausaufgabeVergessen = 3, MaterialVergessen = 4, Vorkommnis = 5
}

/// <summary>
/// Klassenbucheintrag (Phase 3.4), Tabelle "KlassenbuchEintraege". Gehört zu einer Stunde
/// (Datum, Stunde, GrundUNr, GrundLehrer – wie die Lektion, aber ohne Fremdschlüssel: ein Eintrag
/// braucht keine gespeicherte Anwesenheit) oder – nur Schülereinträge von Klassenleitung/
/// Stufenkoordination/Admin – nur zu einem Datum (Stunde = null). Fach/Klassen/Lerngruppen sind
/// eine Momentaufnahme der Stunde (für Rechte und Listen).
/// </summary>
public class KlassenbuchEintrag
{
    public int Id { get; set; }
    public KbEintragArt Art { get; set; }
    public KbEintragKategorie Kategorie { get; set; }
    public string? Text { get; set; }                  // bis 500 Zeichen; Pflicht bei Hinweis, Ermahnung, Vorkommnis
    public int? SchuelerId { get; set; }               // nur Schülereintrag
    public Schueler? Schueler { get; set; }

    public DateOnly Datum { get; set; }
    public int? Stunde { get; set; }                   // null = ohne Stunde
    public int? GrundUNr { get; set; }                 // } Schlüssel der Stunde (wie Lektion)
    public string? GrundLehrer { get; set; }           // }   GROSS geschrieben
    public int? UNr { get; set; }                      // gehaltene UNr (wie Lektion.UNr)
    public string? Lehrer { get; set; }                // haltende Lehrkraft
    public string Fach { get; set; } = "";
    public string Klassen { get; set; } = "";          // komma-separiert (Rohwerte, bei Kursen EF/Q1/Q2)
    public string Lerngruppen { get; set; } = "";      // komma-separiert (Schlüssel aus dem Grundplan)
    public string Schuljahr { get; set; } = "";

    public string VerfasstVon { get; set; } = "";      // Benutzername
    public DateTime VerfasstAm { get; set; } = DateTime.UtcNow;   // UTC
    public string? GeaendertVon { get; set; }
    public DateTime? GeaendertAm { get; set; }         // UTC
    public int Version { get; set; } = 1;              // Konflikterkennung beim Ändern
    public bool IstPseudo { get; set; }
}

/// <summary>
/// Phase 4.2 (Entscheidung 50): Protokoll der Downloads mit Schülerdaten (PDF, später CSV/Archiv).
/// Gespeichert wird nur wer, wann, was und welcher Zeitraum – nie der Inhalt. Tabelle
/// "DownloadProtokolle", aufgeräumt nach „Aufbewahrung der Protokolle“ (Einstellungen, wie das Kontenprotokoll).
/// </summary>
public class DownloadProtokoll
{
    public int Id { get; set; }
    public DateTime Zeit { get; set; } = DateTime.UtcNow;   // UTC
    public string Akteur { get; set; } = "";                // Benutzername
    public string Art { get; set; } = "";                   // KlassenbuchPdf | KursheftPdf (4.3: Csv, Archiv; P4b: SchildRueckweg, …Datei, …Probe)
    public string Was { get; set; } = "";                   // z. B. "Klasse 05A" bzw. "M · Q1 (UNr 20, L1)"
    public DateOnly Von { get; set; }
    public DateOnly Bis { get; set; }
    public bool MitSchuelerEintraegen { get; set; }
}
