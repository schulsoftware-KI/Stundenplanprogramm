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
    string? Hinweis,                       // warum kein Code möglich ist (ausgeschaltet, Grenze, volljährig …)
    DateOnly? VolljaehrigAb = null,        // P7b-2 (154): nicht für das Sekretariat
    bool Volljaehrig = false,
    bool ElternWeiterSehen = false,        // Zustimmung des volljährigen Kindes
    DateTime? ZustimmungAm = null,         // UTC
    bool AlterUnbekannt = false);          // 351: echter Sek-II-Schüler ohne „volljährig ab“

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

// =====================================================================
//  P7b-2 – Volljährigkeit (154), Einträge zum Kind (362), Krankmeldung (153)
// =====================================================================

/// <summary>„Meine Eltern …“ im Schülerkonto (GET api/eltern/ich).</summary>
public record ElternIchDto(
    bool Volljaehrig,
    DateOnly? VolljaehrigAb,
    bool ElternWeiterSehen,                // Zustimmung: Eltern dürfen nach der Volljährigkeit weiter sehen
    DateTime? ZustimmungAm,                // UTC
    IReadOnlyList<ElternKontoNameDto> Konten,   // verknüpfte Elternkonten (Benutzername, seit)
    bool ElternAn,                         // Elternzugang der Schule an
    bool DarfAendern,                      // nur volljährig
    string Text);

public record ElternKontoNameDto(string Benutzername, DateTime Seit);

/// <summary>Zustimmung ein-/ausschalten (POST api/eltern/ich/zustimmung).</summary>
public record ElternZustimmungDto(bool? An);

/// <summary>Ein Klassenbucheintrag zum Kind für Eltern (GET api/eltern/kind/{id}/eintraege) – ohne Verfasser und Verlauf.</summary>
public record ElternEintragDto(DateOnly Datum, int? Stunde, string? Fach, string Kategorie, string KategorieText, string? Text);

public record ElternEintraegeDto(IReadOnlyList<ElternEintragDto> Eintraege, IReadOnlyList<string> Kategorien, string Text);

// =====================================================================
//  KZ – Elterncodes für eine ganze Klasse bzw. Stufe (Entscheidungen 448–453)
// =====================================================================

/// <summary>
/// Elterncodes für eine Klasse bzw. Stufe (POST api/eltern/sammelcodes): Erzeugen = false nur Vorschau. Nur = Schüler-Ids aus
/// der Vorschau (null = alle, die einen Code bekämen). Gruppe wie in der Übersicht („05A“, „Q1“).
/// </summary>
public record ElternSammelDto(
    string? Gruppe,
    bool OffeneErsetzen = false,           // 449: Kinder mit offenem Code bekommen einen neuen (der alte gilt nicht mehr)
    bool FreienPlatz = false,              // 450: auch Kinder, die schon ein Elternkonto haben (solange ein Platz frei ist)
    IReadOnlyList<int>? Nur = null,
    bool Erzeugen = false);

/// <summary>Ein Kind der Sammelausgabe. Status: code (bekäme einen Code) | uebersprungen | erzeugt (Code steht nur hier).</summary>
public record ElternSammelZeileDto(
    int SchuelerId,
    string Vorname,
    string Nachname,
    string? Klasse,
    int Verknuepft,                        // verknüpfte Elternkonten
    DateOnly? OffenBis,                    // letzter Tag eines offenen Codes (ohne den Code)
    string Status,
    string? Grund,                         // warum übersprungen bzw. „bisheriger Code gilt nicht mehr“
    string? Code = null);                  // nur beim Erzeugen (Status „erzeugt“)

public record ElternSammelErgebnisDto(
    string Gruppe,
    IReadOnlyList<ElternSammelZeileDto> Zeilen,
    int Codes,                             // Vorschau: Kinder, die einen Code bekämen
    int Uebersprungen,
    int Erzeugt,
    int Hoechstens,                        // Einstellung „Elternkonten je Kind“
    int CodeTage,                          // Einstellung „Code gültig“
    DateOnly LetzterTag,                   // letzter gültiger Tag neuer Codes
    string Schule,
    string App,
    string? Meldung);

/// <summary>Eine Klasse bzw. Stufe, für die die angemeldete Person Elterncodes ausgeben darf.</summary>
public record ElternGruppeDto(string Gruppe, string Art, int Schueler, int OhneElternkonto);   // Art: Klasse | Stufe

/// <summary>GET api/eltern/sammelcodes/gruppen.</summary>
public record ElternGruppenDto(IReadOnlyList<ElternGruppeDto> Gruppen, int CodeTage, DateOnly LetzterTag, int Hoechstens);
