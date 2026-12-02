namespace VertretungApi.Dtos;

// =====================================================================
//  Phase 5.2b-2 (Entscheidung 166): Was der Desktop an POST /api/schild/import schickt.
//
//  Erst als Probelauf (Probelauf = true): Die API rechnet den Abgleich und liefert die
//  Vorschau samt Prüfsumme. Dann als Import (Probelauf = false) mit derselben Nutzlast,
//  der Prüfsumme der Vorschau und den bestätigten Abgängen.
//
//  Nie dabei: Geburtsdatum, SchILD-ID im Klartext, Noten, Kursart des Schülers, Status 1
//  (Warteliste). Schüler werden über HMAC-Prüfsummen erkannt, die nur der Desktop bilden kann
//  (Schlüssel auf dem Verwaltungsrechner). Von den Lehrkräften seit 5.2c-2 nur die Klassenleitung
//  je Klasse (Kürzel) und Kürzel, Nachname und Vorname der Lehrkräfte des Grundplans (191, 193).
// =====================================================================

public class SchildImportDto
{
    /// <summary>true = nur rechnen und die Vorschau liefern (Standard), false = importieren.</summary>
    public bool Probelauf { get; set; } = true;
    /// <summary>Beim Import: Prüfsumme der Vorschau, auf der die Bestätigung beruht.</summary>
    public string? Vorschau { get; set; }
    /// <summary>Beim Import: bestätigte Abgänge – Ids der Schüler aus der Vorschau („Abgang laut SchILD“, „fehlt im Export“).</summary>
    public List<int>? Abgaenge { get; set; }
    /// <summary>Windows-Benutzer des Desktops (nur fürs Importprotokoll).</summary>
    public string? Akteur { get; set; }

    public string Schuljahr { get; set; } = "";
    public int Abschnitt { get; set; }
    /// <summary>„Änderungen gelten ab“ (Entscheidung 79).</summary>
    public DateOnly GiltAb { get; set; }
    /// <summary>Pseudodaten (gültiger Marker im Desktop, Entscheidung 83/90).</summary>
    public bool Pseudo { get; set; }
    /// <summary>Plan-Spalte, mit der der Desktop zugeordnet hat (nur zum Vergleich mit dem Grundplan).</summary>
    public string? Plan { get; set; }
    /// <summary>Alle Plan-Schlüssel, die ab jetzt aus SchILD kommen – auch Gruppen ohne Schüler (Klassen, Kurse, Gruppen).</summary>
    public List<string>? PlanSchluessel { get; set; }
    public List<SchildSchuelerDto>? Schueler { get; set; }

    // ---- Phase 5.2c-1 (Entscheidungen 188–190) ----
    /// <summary>Kennung des HMAC-Schlüssels des Desktops („1A2B-3C4D“) – verrät den Schlüssel nicht (189).</summary>
    public string? Kennung { get; set; }
    /// <summary>Neu-Zuordnung über Name + Klasse nach einem verlorenen Schlüssel (190).</summary>
    public bool Neuzuordnung { get; set; }
    /// <summary>
    /// Gewählte Paare (Datensatz der Datenbank ↔ Schüler des Exports): normal = „dieselbe Person?“ zusammenführen (188),
    /// bei der Neu-Zuordnung = Zuordnung (190). null = Vorauswahl der API (erste Vorschau); beim Import genau die Paare,
    /// die die Vorschau angewendet hat.
    /// </summary>
    public List<SchildPaarDto>? Paare { get; set; }

    // ---- Phase 5.2c-2 (Entscheidungen 191, 193) ----
    /// <summary>
    /// Klassenleitung laut Klassen.dat je Sek-I-Klasse des Plans (Plan-Kürzel, übersetzt über die Kürzeltabelle). null =
    /// keine Angabe – die gespeicherten Klassenleitungen bleiben; Klassen ohne Eintrag bleiben ebenfalls, wie sie sind.
    /// </summary>
    public List<SchildKlassenleitungDto>? Klassenleitungen { get; set; }
    /// <summary>
    /// Namen der Lehrkräfte aus Lehrkraefte.dat – nur Kürzel, Nachname, Vorname und nur Kürzel des Grundplans (193). null
    /// bzw. leer = keine Datei – der Bestand bleibt; sonst wird die Liste dieser Art (Pseudo/echt) ganz ersetzt.
    /// </summary>
    public List<SchildLehrkraftDto>? Lehrkraefte { get; set; }
}

/// <summary>5.2c-2 (191): Klassenleitung einer Klasse laut Klassen.dat (Plan-Kürzel, mehrere mit Komma).</summary>
public class SchildKlassenleitungDto
{
    public string Klasse { get; set; } = "";
    public string Kuerzel { get; set; } = "";
}

/// <summary>5.2c-2 (193): Name einer Lehrkraft laut Lehrkraefte.dat – nur Kürzel (Plan), Nachname, Vorname.</summary>
public class SchildLehrkraftDto
{
    public string Kuerzel { get; set; } = "";
    public string Nachname { get; set; } = "";
    public string Vorname { get; set; } = "";
}

public class SchildPaarDto
{
    /// <summary>Id des Schülers in der Datenbank.</summary>
    public int Id { get; set; }
    /// <summary>Prüfsumme (extId) des Schülers im Export.</summary>
    public string ExtId { get; set; } = "";
}

public class SchildSchuelerDto
{
    /// <summary>HMAC aus Nachname (ohne #Klasse) + Vorname + Geburtsdatum.</summary>
    public string ExtId { get; set; } = "";
    /// <summary>HMAC aus der SchILD-ID (falls exportiert).</summary>
    public string? ExtIdSchild { get; set; }
    public string? ExtIdVornameGeb { get; set; }
    public string? ExtIdNachnameGeb { get; set; }

    public string Nachname { get; set; } = "";
    public string Vorname { get; set; } = "";
    /// <summary>Jahrgang: „05“ … „10“, „EF“, „Q1“, „Q2“.</summary>
    public string Stufe { get; set; } = "";
    /// <summary>Sek I: Plan-Schlüssel der Klasse („05A“); Oberstufe leer.</summary>
    public string? Klasse { get; set; }
    /// <summary>SchILD-Status: 0 Neuaufnahme · 2 aktiv · 3 beurlaubt · 6 extern · 8 Abschluss · 9 Abgang.</summary>
    public int Status { get; set; }
    /// <summary>Nur bei Status 0: Aufnahmedatum.</summary>
    public DateOnly? Aufnahme { get; set; }
    /// <summary>Plan-Schlüssel der zugeordneten Kurse bzw. Sek-I-Gruppen (bei „gemeinsam“ der gemeinsame Plan-Kurs).</summary>
    public List<string>? Kurse { get; set; }

    /// <summary>
    /// EB-1a (154, 351, 373, 392): „volljährig ab“ – nur der Monat (immer der Erste, z. B. 2034-05-01), nie das Geburtsdatum
    /// (72). Rechnet der Desktop ab EB-2 aus dem Geburtsdatum aus. null = keine Angabe (ältere Desktops): Der Wert in der
    /// Datenbank bleibt dann, wie er ist; bei echten Daten gilt das Alter als unbekannt (Elternzugang der Sek II ruht).
    /// Geht in die Prüfsumme der Vorschau ein, nicht in die Prüfsummen der Schüler.
    /// </summary>
    public DateOnly? VolljaehrigAb { get; set; }
}
