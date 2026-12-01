namespace VertretungApi.Dtos;

// =====================================================================
//  P7a – Fehlmeldungen (Krankmeldungen) und Sekretariat (Entscheidungen 346–360).
//  Werte als Text: Quelle Sekretariat | Leitung | Eltern | Schueler · GemeldetVon Eltern | SchuelerSelbst | Schule | Sonstige
//  · Weg Telefonisch | Persoenlich | App · Status neu | gesehen | entschuldigt.
// =====================================================================

/// <summary>Was darf die angemeldete Person bei den Meldungen? (GET api/meldungen/rechte)</summary>
public record MeldungRechteDto(
    bool Sekretariat,                      // Rolle Sekretariat (Startseite „Fehlmeldung“)
    bool Suchen,                           // Schülersuche (Sekretariat, Admin)
    bool Eintragen,                        // Meldungen eintragen (Sekretariat; Klassenleitung, Stufenkoordination für ihre Schüler; Admin)
    bool Liste,                            // Liste „Meldungen“ (Klassenleitung, Stufenkoordination, Admin)
    bool Uebernehmen,                      // „Als Entschuldigung übernehmen…“ (Leitung; Sekretariat nur mit Schalter)
    bool GiltAlsEntschuldigung,            // Sekretariat: Zu einer Meldung entsteht gleich eine Entschuldigung (ganze Tage)
    DateOnly Heute,
    DateOnly? Frueh,                       // frühestes „von“ (Sekretariat: rückwirkend laut Einstellung); null = ohne Grenze
    DateOnly? Spaet,                       // spätestes „bis“ (Sekretariat: im Voraus laut Einstellung); null = ohne Grenze
    int MaxTage,                           // höchstens so viele Tage lang
    int MaxStunde,                         // Stunden je Tag laut Grundplan (Auswahl „ab / bis Stunde“)
    IReadOnlyList<string> Klassen,         // Klassen/Stufen: Sekretariat und Admin alle (Suche), Leitung ihre Zuständigkeit
    int Neu,                               // Liste: noch nicht gesehene Meldungen (Zähler am Reiter)
    bool ElternCodes = false);             // P7b-1 (358): Sekretariat darf Codes für Eltern ausgeben (Schalter)

/// <summary>Neue Meldung (POST api/meldungen). Stunde null = ganzer Tag (ab der 1. bzw. bis zur letzten Stunde).</summary>
public record MeldungNeuDto(
    int SchuelerId,
    DateOnly VonDatum,
    int? VonStunde,
    DateOnly BisDatum,
    int? BisStunde,
    string? GemeldetVon,                   // Eltern | SchuelerSelbst | Schule | Sonstige
    string? Weg);                          // Telefonisch | Persoenlich

/// <summary>Treffer der Schülersuche des Sekretariats – nur Name und Klasse von heute.</summary>
public record MeldungTrefferDto(int Id, string Vorname, string Nachname, string? Klasse);

public record MeldungSucheDto(IReadOnlyList<MeldungTrefferDto> Treffer, bool Mehr);

/// <summary>Eine Meldung in einer Liste. Art nur für Klassenleitung, Stufenkoordination und Admin (348).</summary>
public record MeldungDto(
    int Id,
    int SchuelerId,
    string Vorname,
    string Nachname,
    string? Klasse,
    DateOnly VonDatum,
    int? VonStunde,
    DateOnly BisDatum,
    int? BisStunde,
    string Zeitraum,                       // lesbar, z. B. „Mo 30.11. ab 3. Std.“
    string? Art,                           // „Krankheit“ – nur Leitung/Admin
    string Quelle,
    string GemeldetVon,
    string Weg,
    string Text,                           // „Eltern, telefonisch“ bzw. „nach Hause geschickt“
    string ErfasstVon,
    DateTime ErfasstAm,
    string Status,                         // neu | gesehen | entschuldigt
    int? EntschuldigungId,
    bool EntschuldigungAutomatisch,
    string? KenntnisVon,
    DateTime? KenntnisAm,
    int? Stunden,                          // Stunden laut Plan im Zeitraum (nur in der Liste der Leitung)
    int? Fehlt,                            // davon im Klassenbuch „fehlt“ bzw. „beurlaubt“ erfasst
    int? Anwesend,                         // davon „anwesend“ bzw. „verspätet“ erfasst (abgemeldet, aber da)
    bool DarfZuruecknehmen,
    bool DarfUebernehmen,
    bool DarfGesehen);

/// <summary>
/// Liste „Meldungen“ einer Klasse bzw. Stufe (neu oben). Schueler = wer heute zur Klasse bzw. Stufe gehört (Auswahl für
/// „Meldung eintragen…“).
/// </summary>
public record MeldungListeDto(string Titel, DateOnly Von, DateOnly Bis, IReadOnlyList<MeldungDto> Meldungen, int Neu,
    IReadOnlyList<MeldungTrefferDto> Schueler);

/// <summary>„Heute eingetragen“ (Sekretariat: eigene, Admin: alle).</summary>
public record MeldungHeuteDto(DateOnly Heute, IReadOnlyList<MeldungDto> Meldungen);

/// <summary>Antwort auf das Eintragen.</summary>
public record MeldungAntwortDto(int Id, string Meldung, int Stunden, bool Entschuldigt);

// =====================================================================
//  P7b-2 (153, 350): Krankmeldung in der App – Eltern (api/eltern/kind/{id}/meldungen) bzw. volljährige Schüler
//  (api/meldungen/ich). Ganzer Tag bzw. ab einer Stunde am ersten Tag; ab heute bis „im Voraus“.
// =====================================================================

/// <summary>Neue Krankmeldung in der App.</summary>
public record MeldungAppNeuDto(DateOnly VonDatum, int? VonStunde, DateOnly BisDatum);

/// <summary>Eine Meldung in der Sicht der Eltern bzw. des volljährigen Kindes – ohne Konten der Schule.</summary>
public record MeldungAppDto(
    int Id,
    DateOnly VonDatum,
    int? VonStunde,
    DateOnly BisDatum,
    int? BisStunde,
    string Zeitraum,                       // „Mo 30.11. ab 3. Std.“
    string Weg,                            // „App (Eltern)“, „Sekretariat (Eltern, telefonisch)“, „Schule (nach Hause geschickt)“ …
    bool Eigene,                           // mit diesem Konto gemeldet
    string Stand,                          // eingegangen | gesehen | entschuldigt
    DateTime ErfasstAm,                    // UTC
    bool DarfZuruecknehmen);               // eigene, am selben Tag

/// <summary>Krankmeldung in der App: Grenzen und die Meldungen des Kindes (letzte 30 Tage und künftige).</summary>
public record MeldungAppListeDto(
    DateOnly Heute,
    DateOnly Frueh,                        // frühestes „von“ (heute)
    DateOnly Spaet,                        // spätestes „bis“ (im Voraus laut Einstellung)
    int MaxStunde,
    bool GiltAlsEntschuldigung,
    string Regel,                          // Text über dem Formular
    IReadOnlyList<MeldungAppDto> Meldungen);

