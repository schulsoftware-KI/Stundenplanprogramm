namespace VertretungApi.Model;

// =====================================================================
//  P7b – Elternzugang (Entscheidungen 149–157, 253–255, 346–363; Migration „Elternzugang“).
//
//  Eltern bekommen ein eigenes Konto (Rolle „Eltern“) nur über einen Code: Klassenleitung, Stufenkoordination bzw. Admin
//  (und das Sekretariat, wenn der Schalter es erlaubt) erzeugen beim Kind einen Code (Zettel), die Eltern richten damit
//  auf der Anmeldeseite ihr Konto ein bzw. verknüpfen ein weiteres Kind. Der Code steht nur in der Antwort beim Erzeugen –
//  gespeichert wird eine Prüfsumme (HMAC mit dem Schlüssel des Servers, 356). Ein offener Code je Kind; ein neuer ersetzt
//  den alten. Was Eltern sehen, schaltet der Admin je Bereich und Sek I/Sek II (Gruppe „Eltern“ der Einstellungen).
//  Volljährigkeit (154): ab „VolljaehrigAb“ ruht die Verknüpfung, außer das Kind erlaubt es (P7b-2: Schalter im
//  Schülerkonto). Löscht mit dem Schüler bzw. mit dem Elternkonto (Fremdschlüssel).
// =====================================================================

/// <summary>Code für den Elternzugang eines Kindes – Tabelle „ElternCodes“.</summary>
public class ElternCode
{
    public int Id { get; set; }
    public int SchuelerId { get; set; }
    public Schueler? Schueler { get; set; }

    /// <summary>HMAC-SHA256 (hex, 64 Zeichen) des Codes ohne Bindestriche – nie der Code selbst.</summary>
    public string CodeHash { get; set; } = "";

    public string ErstelltVon { get; set; } = "";     // Benutzername
    public DateTime ErstelltAm { get; set; } = DateTime.UtcNow;   // UTC
    public DateTime GueltigBis { get; set; }           // UTC (Beginn des Tages nach dem letzten gültigen Tag)

    public DateTime? EingeloestAm { get; set; }        // UTC; gesetzt = verbraucht
    public int? EingeloestKontoId { get; set; }        // Elternkonto (ohne Fremdschlüssel – nur zur Auskunft)

    public bool IstPseudo { get; set; }
}

/// <summary>Elternkonto ↔ Kind – Tabelle „ElternVerknuepfungen“ (eindeutig je Konto und Kind).</summary>
public class ElternVerknuepfung
{
    public int Id { get; set; }
    public int ElternKontoId { get; set; }
    public Benutzer? ElternKonto { get; set; }
    public int SchuelerId { get; set; }
    public Schueler? Schueler { get; set; }

    public DateTime Seit { get; set; } = DateTime.UtcNow;   // UTC
    public int? UeberCodeId { get; set; }                   // Code, mit dem verknüpft wurde (ohne Fremdschlüssel)

    public bool IstPseudo { get; set; }
}
