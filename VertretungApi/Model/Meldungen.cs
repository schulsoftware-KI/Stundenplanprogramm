namespace VertretungApi.Model;

// =====================================================================
//  P7a – Krankmeldung und Sekretariat (Entscheidungen 346–360, Migration „Krankmeldungen“).
//
//  Eine Meldung sagt: Diese Schülerin bzw. dieser Schüler fehlt ab Tag/Stunde bis Tag/Stunde – gemeldet von den Eltern,
//  dem Schüler selbst bzw. der Schule („nach Hause geschickt“), telefonisch oder persönlich (P7b: App). Eingetragen vom
//  Sekretariat bzw. von Klassenleitung, Stufenkoordination oder Admin (P7b: Eltern, volljährige Schüler).
//  Kein Freitext, keine Diagnose (153); die Art ist fest „Krankheit“ und nur für Klassenleitung, Stufenkoordination und
//  Admin sichtbar (348). Eine Meldung schreibt nie selbst in die Anwesenheit (353) – das Stundenblatt belegt „fehlt“ nur vor.
//  Rücknahme = Löschen (354, eine Zeile „Meldung zurückgenommen“ im Änderungsverlauf). Fristen: wie die Fehlzeiten
//  (157) – mit dem Schuljahr bzw. mit dem Schülerdatensatz gelöscht.
// =====================================================================

/// <summary>Art der Meldung – fest „Krankheit“ (153). Als Zahl gespeichert.</summary>
public enum MeldungArt { Krankheit = 0 }

/// <summary>Wer die Meldung eingetragen hat (Rolle, nicht das Konto).</summary>
public enum MeldungQuelle { Sekretariat = 0, Leitung = 1, Eltern = 2, Schueler = 3 }

/// <summary>Wer sich gemeldet hat.</summary>
public enum MeldungVon { Eltern = 0, SchuelerSelbst = 1, Schule = 2, Sonstige = 3 }

/// <summary>Auf welchem Weg die Meldung kam.</summary>
public enum MeldungWeg { Telefonisch = 0, Persoenlich = 1, App = 2 }

/// <summary>Fehlmeldung (Krankmeldung) eines Schülers für einen Zeitraum – Tabelle „Meldungen“.</summary>
public class Meldung
{
    public int Id { get; set; }
    public int SchuelerId { get; set; }
    public Schueler? Schueler { get; set; }

    public DateOnly VonDatum { get; set; }
    public int? VonStunde { get; set; }                // null = ab der 1. Stunde (ganzer Tag)
    public DateOnly BisDatum { get; set; }
    public int? BisStunde { get; set; }                // null = bis Tagesende

    public MeldungArt Art { get; set; } = MeldungArt.Krankheit;
    public MeldungQuelle Quelle { get; set; }
    public MeldungVon GemeldetVon { get; set; }
    public MeldungWeg Weg { get; set; }

    public string ErfasstVon { get; set; } = "";      // Benutzername
    public DateTime ErfasstAm { get; set; } = DateTime.UtcNow;   // UTC

    // Entschuldigung, die aus der Meldung entstanden ist: automatisch (Schalter „gilt als Entschuldigung“, nur ganze Tage,
    // 350) oder von Hand („Als Entschuldigung übernehmen…“). Die Rücknahme löscht nur eine automatische mit.
    public int? EntschuldigungId { get; set; }
    public bool EntschuldigungAutomatisch { get; set; }

    // „gesehen“ durch Klassenleitung bzw. Stufenkoordination (Liste „Meldungen“: neu/gesehen)
    public string? KenntnisVon { get; set; }
    public DateTime? KenntnisAm { get; set; }          // UTC

    public bool IstPseudo { get; set; }
}
