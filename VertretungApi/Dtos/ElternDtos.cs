using VertretungApi.Services;

namespace VertretungApi.Dtos;

// =====================================================================
//  P7b-1 – Elternzugang (Entscheidungen 149–157, 346–363; Vorschlag P7 §5).
//  Zugang eines Kindes für Eltern: ok | volljaehrig (ruht, 154) | abgang. Sek: „I“ bzw. „II“.
// =====================================================================

/// <summary>Elternkonto einrichten (ohne Anmeldung, POST api/eltern/einrichten). Texte nullbar: eigene Meldungen statt 400 der Bindung.</summary>
public record ElternEinrichtenDto(string? Code, string? Benutzername, string? Passwort);

/// <summary>Weiteres Kind mit einem Code verknüpfen (POST api/eltern/kinder).</summary>
public record ElternCodeEingabeDto(string? Code);

/// <summary>Ein verknüpftes Kind in der Sicht der Eltern (GET api/eltern/kinder).</summary>
public record ElternKindDto(
    int Id,
    string Vorname,
    string Nachname,
    string? Klasse,                        // Klasse (Sek I) bzw. Stufe (Sek II) von heute
    string Sek,                            // I | II
    string Zugang,                         // ok | volljaehrig | abgang
    string? Hinweis,                       // Text, wenn der Zugang ruht bzw. endet
    ElternBereiche Bereiche);              // was Eltern zu diesem Kind sehen (alle aus, wenn Zugang ≠ ok)

public record ElternKinderDto(IReadOnlyList<ElternKindDto> Kinder, string? Hinweis);

/// <summary>Verknüpftes Elternkonto in „Elternzugang…“ beim Schüler (Leitung, Admin; nicht das Sekretariat).</summary>
public record ElternKontoKurzDto(
    int VerknuepfungId,
    int KontoId,
    string Benutzername,
    DateTime Seit,                         // UTC
    bool Gesperrt,
    bool MussPasswortAendern,
    DateTime? LetzteAnmeldung);            // UTC

/// <summary>Offener Code eines Kindes – ohne den Code selbst (der steht nur in der Antwort beim Erzeugen).</summary>
public record ElternOffenerCodeDto(DateTime ErstelltAm, string ErstelltVon, DateTime GueltigBis);

/// <summary>„Elternzugang…“ beim Schüler (GET api/eltern/schueler/{id}).</summary>
public record ElternSchuelerDto(
    int SchuelerId,
    string Vorname,
    string Nachname,
    string? Klasse,
    string Sek,
    int Verknuepft,                        // verknüpfte Elternkonten
    int Hoechstens,                        // Einstellung „Elternkonten je Kind“
    IReadOnlyList<ElternKontoKurzDto> Konten,   // leer für das Sekretariat (nur die Zahl)
    ElternOffenerCodeDto? OffenerCode,
    bool DarfCode,                         // „Code für Eltern erzeugen“ möglich (Rechte, Elternzugang an, Grenze nicht erreicht)
    bool DarfVerwalten,                    // trennen, Passwort zurücksetzen (Leitung des Kindes, Admin)
    bool ElternAn,
    int CodeTage,
    string? Hinweis);                      // warum kein Code möglich ist (ausgeschaltet, Grenze, volljährig …)

/// <summary>Neuer Code (POST api/eltern/schueler/{id}/code) – nur in dieser Antwort; für den Zettel.</summary>
public record ElternCodeNeuDto(
    string Code,                           // XXXX-XXXX-XXXX
    DateTime GueltigBis,                   // UTC: Beginn des Tages nach dem letzten gültigen Tag
    DateOnly LetzterTag,                   // letzter Tag, an dem der Code gilt (Zeitzone des Programms)
    string Vorname,
    string Nachname,
    string? Klasse,
    string Schule,                         // Name der Schule (Einstellungen) bzw. leer
    string App,                            // Name der App
    bool Ersetzt,                          // ein offener Code wurde ungültig
    string Meldung);

/// <summary>Neues Startpasswort eines Elternkontos (POST api/eltern/verknuepfung/{id}/passwort) – nur einmal sichtbar.</summary>
public record ElternStartPasswortDto(string Benutzername, string Passwort, string Meldung);
