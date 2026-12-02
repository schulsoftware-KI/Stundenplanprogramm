namespace VertretungApi.Dtos;

// =====================================================================
//  EB-1a (Entscheidungen 365–379, vereinfacht mit 389–396): Seite „Betrieb“ in der App (nur Admin) – Karte „Status“
//  (Version, Betriebsart, Sicherung, Zertifikat, Speicher, Startprüfung) und Karte „Umstellung auf Echtbetrieb“
//  (Checkliste mit 7 Punkten, Freigabe der echten Daten, „Probedaten entfernen“).
//  Ampel: "gruen" (erledigt) · "gelb" (offen) · "rot" (Fehler, nur Statusseite) · "grau" (nur Hinweis).
//  Ohne Namen von Schülern und ohne Geheimnisse: nur Zahlen, Zeitpunkte, Benutzernamen der Admins, Freitexte des Admins.
// =====================================================================

/// <summary>Ein Häkchen eines Punkts mit Bestätigung.</summary>
public sealed record BtHakenDto(string Id, string Text, bool An);

/// <summary>
/// Bestätigung eines Punkts: Häkchen, Freitext (TextTitel = Beschriftung des Felds, null = kein Feld), beim SchILD-Schlüssel die
/// Kennung (MitKennung). Bestaetigt = „bestätigt am … von …“ (null = noch nichts eingetragen).
/// </summary>
public sealed record BtBestaetigungDto(
    IReadOnlyList<BtHakenDto> Haken,
    string? Text,
    string? TextTitel,
    bool TextPflicht,
    string? Kennung,
    bool MitKennung,
    string? Bestaetigt);

/// <summary>
/// Ein Punkt der Checkliste. Art: "knopf" (Probedaten entfernen) | "automatisch" | "bestaetigung". Pflicht = ohne diesen Punkt
/// keine Freigabe (nur „Probedaten entfernt“). Ziel = Sprung in einen anderen Bereich („einstellungen“). KnopfMoeglich = der Knopf
/// „Probedaten entfernen…“ ist jetzt möglich.
/// </summary>
public sealed record BtPunktDto(
    string Id,
    int Nr,
    string Titel,
    string Art,
    string Ampel,
    string Text,
    bool Pflicht,
    IReadOnlyList<string>? Liste,
    BtBestaetigungDto? Bestaetigung,
    string? Ziel,
    bool KnopfMoeglich);

/// <summary>Freigabe der echten Daten: freigegeben (Text „am … von …“, offene Punkte bei der Freigabe) bzw. möglich/Grund.</summary>
public sealed record BtFreigabeDto(
    bool Freigegeben,
    string? Bestaetigt,
    IReadOnlyList<string>? OffenBeiFreigabe,
    bool Moeglich,
    string? Grund);

/// <summary>Karte „Umstellung auf Echtbetrieb“. Offen = Punkte, die nicht grün sind.</summary>
public sealed record BtUmstellungDto(
    string Betrieb,
    string Text,
    BtFreigabeDto Freigabe,
    int Offen,
    IReadOnlyList<BtPunktDto> Punkte);

/// <summary>Eine Zeile der Statusseite.</summary>
public sealed record BtStatusZeileDto(string Id, string Titel, string Ampel, string Text);

public sealed record BtStatusDto(string Betrieb, IReadOnlyList<BtStatusZeileDto> Zeilen);

/// <summary>Antwort von GET api/betrieb/status.</summary>
public sealed record BtUebersichtDto(BtStatusDto Status, BtUmstellungDto Umstellung);

/// <summary>Antwort von POST api/betrieb/umstellung/punkt bzw. …/freigeben: Meldung und neue Übersicht.</summary>
public sealed record BtAntwortDto(string Meldung, BtUebersichtDto Stand);

/// <summary>Zahl der Datensätze eines Bereichs (z. B. „Schüler“, „Protokolle“).</summary>
public sealed record BtBereichDto(string Titel, long Anzahl);

/// <summary>
/// Antwort von POST api/betrieb/probedaten/zaehlen (und Rückfrage von …/entfernen): was „Probedaten entfernen“ jetzt löschen würde.
/// Moeglich/Grund: geht nur im Echtbetrieb ohne echte Daten. Tabellen/Behalten/Probleme: Einordnung aller Tabellen des
/// Datenmodells (jede ist entweder in der Behalten-Liste oder wird geleert; Probleme leer = in Ordnung).
/// </summary>
public sealed record BtProbedatenDto(
    bool Moeglich,
    string? Grund,
    long Gesamt,
    IReadOnlyList<BtBereichDto> Bereiche,
    IReadOnlyList<string> Bleibt,
    string Pruefsumme,
    int Tabellen,
    int Behalten,
    IReadOnlyList<string> Probleme,
    bool Neu = false);

// ---- Eingaben ----

/// <summary>POST api/betrieb/umstellung/punkt: Punkt "sicherungOrga" | "schild" | "unterlagen"; alles leer = zurücknehmen.</summary>
public sealed class BtPunktSetzenDto
{
    public string? Punkt { get; set; }
    public List<string>? Haken { get; set; }
    public string? Text { get; set; }
    public string? Kennung { get; set; }
}

/// <summary>POST api/betrieb/umstellung/freigeben: Passwort; bei offenen Punkten Verantwortung = true.</summary>
public sealed class BtFreigebenDto
{
    public string? Passwort { get; set; }
    public bool Verantwortung { get; set; }
}

/// <summary>POST api/betrieb/probedaten/entfernen: Passwort und Prüfsumme der Zahlen aus „zählen“.</summary>
public sealed class BtEntfernenDto
{
    public string? Passwort { get; set; }
    public string? Pruefsumme { get; set; }
}
