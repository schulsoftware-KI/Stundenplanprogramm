using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using VertretungApi.Data;
using VertretungApi.Dtos;
using VertretungApi.Helpers;
using VertretungApi.Model;

namespace VertretungApi.Services;

// =====================================================================
//  P7b-1 – Elternzugang: Codes, Elternkonten, Verknüpfungen, Zugriff auf ein Kind
//  (Entscheidungen 149–157, 346–363; Vorschlag P7 §5).
//
//  Code (356): 12 Zeichen Crockford-Base32 (60 Bit), angezeigt als XXXX-XXXX-XXXX; bei der Eingabe zählen O als 0 und I/L
//  als 1, Leerzeichen und Bindestriche fallen weg, Groß-/Kleinschreibung egal. Gespeichert wird nur HMAC-SHA256 mit einem
//  Schlüssel, der aus Jwt:Key abgeleitet ist (wie die Merker des zweiten Faktors) – ein neuer Jwt:Key macht offene Codes
//  ungültig. Ein offener Code je Kind: ein neuer löscht den alten. Jeder Code gilt einmal und bis zum Ende des letzten Tages
//  (Einstellung „Code gültig“, Zeitzone des Programms, echte Uhr).
//
//  Einlösen (151): ohne Anmeldung (Konto anlegen) bzw. als Elternkonto („Kind hinzufügen“). Falscher, abgelaufener oder
//  verbrauchter Code: immer „Code ungültig oder abgelaufen.“ und ein Fehlversuch in der Login-Bremse (Bereich „elterncode“,
//  je Adresse bzw. je Elternkonto; die Sperre je Adresse zählt mit). Erst nach einem gültigen Code kommen Grenze („Konten je
//  Kind“), Benutzername und Passwort zur Sprache. Der Code wird in derselben Transaktion verbraucht, in der Konto und
//  Verknüpfung entstehen; der Verbrauch ist gegen gleichzeitiges Einlösen geschützt (Concurrency-Token auf EingeloestAm,
//  AppDbContext – der Code wird deshalb nur einmal geändert: Zeitpunkt und Konto in einem Schritt).
//
//  Zugriff auf ein Kind (150, 155): jede Abfrage prüft Rolle Eltern (Controller), „Elternzugang anbieten“, die Verknüpfung
//  Konto ↔ Kind, kein Abgang, nicht volljährig ohne Zustimmung (154; die Zustimmung schaltet das Kind mit P7b-2) und den
//  Schalter des Bereichs für Sek I bzw. Sek II. Fremde Kinder sind von nicht vorhandenen nicht zu unterscheiden (404).
//
//  Leitung (155, 358): Klassenleitung bzw. Stufenkoordination des Kindes (Schuljahr von heute) und Admin geben Codes aus,
//  sehen die verknüpften Konten, trennen Verknüpfungen und setzen Passwörter von Elternkonten zurück; das Sekretariat gibt
//  Codes nur mit „Sekretariat gibt Codes aus“ aus (und sieht nur die Zahl der Verknüpfungen). Kontenprotokoll ohne Codes.
//
//  P7b-2 (153, 154, 351, 362; Nutzer 01.12.2026):
//  - Volljährigkeit: Ab „volljährig ab“ ruht der Zugang, außer das Kind schaltet „Meine Eltern dürfen weiter sehen“ ein
//    (api/eltern/ich, nur volljährig, widerrufbar, Kontenprotokoll). Bei echten Sek-II-Schülern ohne „volljährig ab“ ist das
//    Alter unbekannt – der Zugang ruht ebenso (351), die Sek-II-Schalter der Eltern lassen sich dann nicht einschalten.
//  - Einträge zum Kind (362): nur Schülereinträge des Kindes in freigegebenen Kategorien, verfasst nach dem Einschalten,
//    ohne Verfasser und Verlauf; nicht aus abgeschlossenen Schuljahren (wie die Fehlzeiten, 216).
//  - Krankmeldung durch Eltern: Services/MeldungService.cs (EintragenAppAsync usw.).
//  - Ein eingelöster Code bleibt, solange seine Verknüpfung besteht (Auskunft: wer den Zugang ausgegeben hat); abgelaufene
//    Codes und solche ohne Verknüpfung räumt der Aufräumdienst täglich weg (Services/Aufraeumdienst.cs).
//
//  KZ (448–453; Nutzer 05.12.2026): Elterncodes für eine ganze Klasse bzw. Stufe (api/eltern/sammelcodes) – Vorschau mit
//  Grund je übersprungenem Kind (Abgang, volljährig/Alter unbekannt, Grenze, offener Code, schon ein Elternkonto), dann je
//  Kind ein Code wie beim einzelnen Code. Klassenleitung bzw. Stufenkoordination nur für ihre Zuständigkeit (Schuljahr von
//  heute), Admin alle, Sekretariat nur mit „Sekretariat gibt Codes aus“. Kontenprotokoll je Kind („Sammelausgabe …“).
// =====================================================================

public static class ElternService
{
    public const string AusText = "Der Elternzugang ist in den Einstellungen ausgeschaltet.";
    public const string CodeFalschText = "Code ungültig oder abgelaufen.";
    public const string KindNichtText = "Kind nicht gefunden.";
    public const string BereichText = "Diesen Bereich hat die Schule für Eltern nicht freigegeben.";
    public const string VolljaehrigText = "Für dieses Kind ist der Zugang beendet (volljährig).";
    public const string AlterUnbekanntText =
        "Für dieses Kind ist der Zugang zurzeit gesperrt, weil die Schule das Alter noch nicht übernommen hat.";
    public const string AbgangText = "Für dieses Kind ist der Zugang beendet (nicht mehr an der Schule).";
    public const string LeitungText =
        "Den Elternzugang eines Kindes verwalten die Klassenleitung bzw. Stufenkoordination des Kindes und die Verwaltung.";
    public const string SekretariatText = "Codes für Eltern gibt das Sekretariat nur aus, wenn der Admin es eingeschaltet hat.";
    public const string KeinSchuelerText = "Mit diesem Konto ist keine Schülerin bzw. kein Schüler verknüpft.";
    public const string SelbstAusText =
        "Krankmeldungen in der App sind für volljährige Schülerinnen und Schüler nicht eingeschaltet – bitte wie bisher melden.";
    public const string SelbstMinderjaehrigText =
        "Selbst krank melden können sich in der App nur volljährige Schülerinnen und Schüler – sonst melden dich deine Eltern.";

    /// <summary>Bereich der Login-Bremse für Codes (LoginBremse, P6a 230).</summary>
    public const string BremsBereich = "elterncode";

    public const int CodeZeichen = 12;
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";   // Crockford-Base32 (ohne I, L, O, U)

    // =================================================================
    //  Code
    // =================================================================

    /// <summary>Neuer Code „XXXX-XXXX-XXXX“ (60 Bit aus dem Zufallsgenerator des Systems).</summary>
    public static string NeuerCode()
    {
        var sb = new StringBuilder(CodeZeichen + 2);
        for (int i = 0; i < CodeZeichen; i++)
        {
            if (i > 0 && i % 4 == 0) sb.Append('-');
            sb.Append(Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]);
        }
        return sb.ToString();
    }

    /// <summary>Eingabe → 12 Zeichen des Alphabets (O→0, I/L→1, ohne Leerzeichen und Bindestriche) bzw. null.</summary>
    public static string? CodeNormalisieren(string? eingabe)
    {
        if (string.IsNullOrWhiteSpace(eingabe) || eingabe.Length > 40) return null;
        var sb = new StringBuilder(CodeZeichen);
        foreach (var c0 in eingabe.ToUpperInvariant())
        {
            if (c0 is ' ' or '-' or '‐' or '‑' or '–' or ' ') continue;
            char c = c0 switch { 'O' => '0', 'I' => '1', 'L' => '1', _ => c0 };
            if (Alphabet.IndexOf(c) < 0) return null;
            sb.Append(c);
        }
        return sb.Length == CodeZeichen ? sb.ToString() : null;
    }

    /// <summary>Prüfsumme eines normalisierten Codes (hex, 64 Zeichen) – Schlüssel aus Jwt:Key abgeleitet.</summary>
    public static string CodePruefsumme(string jwtKey, string normal)
    {
        var schluessel = HMACSHA256.HashData(Encoding.UTF8.GetBytes(jwtKey), Encoding.UTF8.GetBytes("elterncode|v1"));
        return Convert.ToHexString(HMACSHA256.HashData(schluessel, Encoding.UTF8.GetBytes(normal))).ToLowerInvariant();
    }

    // =================================================================
    //  Kind
    // =================================================================

    public static bool IstAbgang(Schueler s) => string.Equals(s.Status?.Trim(), "abgang", StringComparison.OrdinalIgnoreCase);

    public static bool SekII(Schueler s) => FehlzeitenService.IstOberstufe(s.Stufe);

    /// <summary>154: volljährig laut „volljährig ab“ (unbekannt = nein).</summary>
    public static bool Volljaehrig(Schueler s, DateOnly heute) => s.VolljaehrigAb is DateOnly v && heute >= v;

    /// <summary>351: echter Schüler der Sek II ohne „volljährig ab“ – das Alter ist unbekannt (bis der Import es mitbringt).</summary>
    public static bool AlterUnbekannt(Schueler s) => s.VolljaehrigAb == null && !s.IstPseudo && SekII(s);

    /// <summary>
    /// 154: Ab „volljährig ab“ ruht der Elternzugang – außer das Kind hat zugestimmt („Meine Eltern dürfen weiter sehen“).
    /// P7b-2 (351): ebenso bei unbekanntem Alter in der Sek II.
    /// </summary>
    public static bool Ruht(Schueler s, DateOnly heute)
        => !s.ElternNachVolljaehrigkeit && (Volljaehrig(s, heute) || AlterUnbekannt(s));

    /// <summary>Text, wenn der Zugang ruht (volljährig bzw. Alter unbekannt).</summary>
    public static string RuhtText(Schueler s) => AlterUnbekannt(s) ? AlterUnbekanntText : VolljaehrigText;

    /// <summary>Ergebnis der Prüfung „darf dieses Elternkonto dieses Kind sehen?“.</summary>
    public sealed record KindZugriff(int Status, string? Fehler, Schueler? Schueler, bool SekII, ElternBereiche Bereiche)
    {
        public bool Ok => Status == 200;
    }

    /// <summary>
    /// Prüft Schalter, Verknüpfung, Abgang und Volljährigkeit (nicht den Bereich – den prüft der Aufruf an
    /// <see cref="KindZugriff.Bereiche"/>). Fremdes oder unbekanntes Kind: 404 mit demselben Text.
    /// </summary>
    public static async Task<KindZugriff> KindAsync(AppDbContext db, Schuleinstellungen einst, int kontoId, int schuelerId)
    {
        var w = await einst.ElternAsync(db);
        if (!w.An) return new KindZugriff(403, AusText, null, false, ElternBereiche.Keine);
        bool verknuepft = await db.ElternVerknuepfungen.AsNoTracking()
            .AnyAsync(v => v.ElternKontoId == kontoId && v.SchuelerId == schuelerId);
        var s = verknuepft ? await db.Schueler.AsNoTracking().FirstOrDefaultAsync(x => x.Id == schuelerId) : null;
        if (s == null) return new KindZugriff(404, KindNichtText, null, false, ElternBereiche.Keine);
        if (IstAbgang(s)) return new KindZugriff(404, AbgangText, null, false, ElternBereiche.Keine);
        if (Ruht(s, KlassenbuchService.Heute())) return new KindZugriff(404, RuhtText(s), null, false, ElternBereiche.Keine);
        bool sekII = SekII(s);
        return new KindZugriff(200, null, s, sekII, w.Bereiche(sekII, await einst.SchuelerAsync(db)));
    }

    /// <summary>Verknüpfte Kinder eines Elternkontos (GET api/eltern/kinder). Elternzugang aus: 403 (Controller).</summary>
    public static async Task<ElternKinderDto> KinderAsync(AppDbContext db, Schuleinstellungen einst, int kontoId)
    {
        var w = await einst.ElternAsync(db);
        var sicht = await einst.SchuelerAsync(db);
        var heute = KlassenbuchService.Heute();
        var ids = await db.ElternVerknuepfungen.AsNoTracking()
            .Where(v => v.ElternKontoId == kontoId).OrderBy(v => v.Seit).ThenBy(v => v.Id)
            .Select(v => v.SchuelerId).ToListAsync();
        var liste = new List<ElternKindDto>();
        foreach (var id in ids)
        {
            var (s, klasse) = await FehlzeitenService.SchuelerMitKlasseAsync(db, id);
            if (s == null) continue;
            bool sekII = SekII(s);
            string zugang = IstAbgang(s) ? "abgang" : Ruht(s, heute) ? "volljaehrig" : "ok";
            liste.Add(new ElternKindDto(s.Id, s.Vorname, s.Nachname, klasse ?? s.Stufe, sekII ? "II" : "I", zugang,
                zugang == "abgang" ? AbgangText : zugang == "volljaehrig" ? RuhtText(s) : null,
                zugang == "ok" ? w.Bereiche(sekII, sicht) : ElternBereiche.Keine));
        }
        string? hinweis = liste.Count == 0
            ? "Mit Ihrem Konto ist noch kein Kind verknüpft. Mit einem Code der Schule können Sie ein Kind hinzufügen " +
              "(Kontomenü → „Kind hinzufügen“)."
            : null;
        return new ElternKinderDto(liste, hinweis);
    }

    // =================================================================
    //  Einlösen (ohne Anmeldung bzw. „Kind hinzufügen“)
    // =================================================================

    /// <summary>Gültiger, offener Code samt Kind – sonst null (immer derselbe Text, 400).</summary>
    private static async Task<(ElternCode? Code, Schueler? Kind)> OffenerCodeAsync(AppDbContext db, string jwtKey, string? eingabe)
    {
        var normal = CodeNormalisieren(eingabe);
        if (normal == null) return (null, null);
        var hash = CodePruefsumme(jwtKey, normal);
        var c = await db.ElternCodes.FirstOrDefaultAsync(x => x.CodeHash == hash);
        if (c == null || c.EingeloestAm != null || c.GueltigBis <= DateTime.UtcNow) return (null, null);
        var s = await db.Schueler.AsNoTracking().FirstOrDefaultAsync(x => x.Id == c.SchuelerId);
        if (s == null || IstAbgang(s)) return (null, null);
        return (c, s);
    }

    /// <summary>Grenze „Elternkonten je Kind“ bzw. Volljährigkeit – nach einem gültigen Code (Text für Eltern, „Sie“).</summary>
    private static async Task<KbErgebnis?> KindSperreAsync(AppDbContext db, ElternWerte w, Schueler s)
    {
        if (Ruht(s, KlassenbuchService.Heute())) return new KbErgebnis(409, RuhtText(s));
        int n = await db.ElternVerknuepfungen.CountAsync(v => v.SchuelerId == s.Id);
        if (n >= w.KontenJeKind)
            return new KbErgebnis(409, $"Mit diesem Kind sind schon {n} Elternkonten verknüpft (mehr sind nicht möglich). " +
                                       "Bitte wenden Sie sich an die Klassenleitung.");
        return null;
    }

    private static string KindText(Schueler s, string? klasse) => $"{s.Vorname} ({klasse ?? s.Stufe})";

    public sealed record EinrichtenErgebnis(KbErgebnis Ergebnis, string? Benutzername);

    /// <summary>
    /// Elternkonto mit einem Code anlegen (ohne Anmeldung). Reihenfolge: Schalter → Code → Grenze → Benutzername → Passwort.
    /// <paramref name="fehlversuch"/> wird nur bei einem ungültigen Code gesetzt (Login-Bremse im Controller).
    /// </summary>
    public static async Task<(EinrichtenErgebnis E, bool Fehlversuch)> EinrichtenAsync(
        AppDbContext db, Schuleinstellungen einst, string jwtKey, ElternEinrichtenDto dto)
    {
        var w = await einst.ElternAsync(db);
        if (!w.An) return (new EinrichtenErgebnis(new KbErgebnis(403, AusText), null), false);

        var (code, kind) = await OffenerCodeAsync(db, jwtKey, dto.Code);
        if (code == null || kind == null) return (new EinrichtenErgebnis(new KbErgebnis(400, CodeFalschText), null), true);
        if (await KindSperreAsync(db, w, kind) is KbErgebnis sperre) return (new EinrichtenErgebnis(sperre, null), false);

        var name = (dto.Benutzername ?? "").Trim();
        if (name.Length == 0) return (Fehler(400, "Bitte einen Benutzernamen wählen."), false);
        if (PasswortRegeln.BenutzernameFehler(name) is string nameFehler) return (Fehler(400, nameFehler), false);
        if (await KontenService.NameVergebenAsync(db, name))
            return (Fehler(409, $"Den Benutzernamen „{name}“ gibt es schon. Bitte einen anderen wählen."), false);
        var pwFehler = PasswortRegeln.Pruefen(dto.Passwort, BenutzerRolle.Eltern, new[] { name, kind.Vorname, kind.Nachname });
        if (pwFehler != null) return (Fehler(400, pwFehler), false);

        var (_, klasse) = await FehlzeitenService.SchuelerMitKlasseAsync(db, kind.Id);
        var jetzt = DateTime.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            // 1. Konto (Id für Code und Verknüpfung)
            var u = new Benutzer
            {
                Benutzername = name,
                PasswortHash = PasswortHasher.Hash(dto.Passwort!),   // von Pruefen als nicht leer bestätigt
                Rolle = BenutzerRolle.Eltern,
                AngelegtAm = jetzt,
                PasswortGeaendertAm = jetzt,
                MussPasswortAendern = false,
            };
            db.Benutzer.Add(u);
            await db.SaveChangesAsync();

            // 2. Code verbrauchen, Verknüpfung, Protokoll – in einem Schritt; ein zweites gleichzeitiges Einlösen scheitert
            //    am Concurrency-Token (UPDATE … WHERE EingeloestAm IS NULL) und nimmt mit der Transaktion auch das Konto zurück.
            code.EingeloestAm = jetzt;
            code.EingeloestKontoId = u.Id;
            db.ElternVerknuepfungen.Add(new ElternVerknuepfung
            {
                ElternKontoId = u.Id, SchuelerId = kind.Id, Seit = jetzt, UeberCodeId = code.Id, IstPseudo = kind.IstPseudo
            });
            KontenService.Protokoll(db, name, KontenService.Aktion.Angelegt, u,
                $"Elternkonto über einen Code (Schüler-Id {kind.Id}, {klasse ?? kind.Stufe})");
            KontenService.Protokoll(db, name, KontenService.Aktion.ElternVerknuepft, u, $"Schüler-Id {kind.Id} ({klasse ?? kind.Stufe})");
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            await tx.RollbackAsync();
            return (new EinrichtenErgebnis(new KbErgebnis(400, CodeFalschText), null), false);
        }
        catch (DbUpdateException)
        {
            await tx.RollbackAsync();
            return (Fehler(409, "Das Konto konnte nicht angelegt werden (Benutzername inzwischen vergeben?). Bitte noch einmal versuchen."), false);
        }
        return (new EinrichtenErgebnis(new KbErgebnis(200,
            Meldung: $"Ihr Elternkonto „{name}“ ist eingerichtet und mit {KindText(kind, klasse)} verknüpft."), name), false);

        static EinrichtenErgebnis Fehler(int status, string text) => new(new KbErgebnis(status, text), null);
    }

    /// <summary>Weiteres Kind mit einem Code verknüpfen (Elternkonto). fehlversuch: ungültiger Code (Login-Bremse).</summary>
    public static async Task<(KbErgebnis E, bool Fehlversuch)> KindHinzufuegenAsync(
        AppDbContext db, Schuleinstellungen einst, string jwtKey, int kontoId, string? eingabe)
    {
        var w = await einst.ElternAsync(db);
        if (!w.An) return (new KbErgebnis(403, AusText), false);
        var konto = await db.Benutzer.FirstOrDefaultAsync(b => b.Id == kontoId && b.Rolle == BenutzerRolle.Eltern);
        if (konto == null) return (new KbErgebnis(403, AusText), false);

        var (code, kind) = await OffenerCodeAsync(db, jwtKey, eingabe);
        if (code == null || kind == null) return (new KbErgebnis(400, CodeFalschText), true);
        if (await db.ElternVerknuepfungen.AnyAsync(v => v.ElternKontoId == kontoId && v.SchuelerId == kind.Id))
            return (new KbErgebnis(409, "Dieses Kind ist mit Ihrem Konto schon verknüpft."), false);
        if (await KindSperreAsync(db, w, kind) is KbErgebnis sperre) return (sperre, false);

        var (_, klasse) = await FehlzeitenService.SchuelerMitKlasseAsync(db, kind.Id);
        var jetzt = DateTime.UtcNow;
        try
        {
            // Ein SaveChanges (eine Transaktion): Code verbrauchen (Concurrency-Token), Verknüpfung, Protokoll.
            code.EingeloestAm = jetzt;
            code.EingeloestKontoId = kontoId;
            db.ElternVerknuepfungen.Add(new ElternVerknuepfung
            {
                ElternKontoId = kontoId, SchuelerId = kind.Id, Seit = jetzt, UeberCodeId = code.Id, IstPseudo = kind.IstPseudo
            });
            KontenService.Protokoll(db, konto.Benutzername, KontenService.Aktion.ElternVerknuepft, konto,
                $"Schüler-Id {kind.Id} ({klasse ?? kind.Stufe})");
            await db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            return (new KbErgebnis(400, CodeFalschText), false);
        }
        catch (DbUpdateException)
        {
            return (new KbErgebnis(409, "Dieses Kind ist mit Ihrem Konto schon verknüpft."), false);
        }
        return (new KbErgebnis(200, Meldung: $"{KindText(kind, klasse)} ist jetzt mit Ihrem Konto verknüpft."), false);
    }

    // =================================================================
    //  Leitung: „Elternzugang…“ beim Schüler
    // =================================================================

    private static async Task<string> JahrVonHeuteAsync(AppDbContext db, Schuleinstellungen einst)
        => (await WochenplanService.KalenderAsync(db, KlassenbuchService.Heute()))?.Schuljahr
           ?? await einst.AktuellesSchuljahrAsync(db);

    /// <summary>Darf <paramref name="u"/> den Elternzugang dieses Schülers verwalten? (Admin; Leitung im Schuljahr von heute)</summary>
    private static async Task<(bool Leitung, Schueler? S, string? Klasse)> LeitungAsync(
        AppDbContext db, Schuleinstellungen einst, KbNutzer u, int schuelerId)
    {
        var (s, klasse) = await FehlzeitenService.SchuelerMitKlasseAsync(db, schuelerId);
        if (s == null) return (false, null, null);
        var jahr = await JahrVonHeuteAsync(db, einst);
        return (FehlzeitenService.IstLeitungFuer(u.FuerSchuljahre(new[] { jahr }), klasse, s.Stufe), s, klasse);
    }

    /// <summary>Darf das Sekretariat Codes ausgeben? (Sekretariat an, Elternzugang an, „Sekretariat gibt Codes aus“ an)</summary>
    private static async Task<bool> SekretariatDarfAsync(AppDbContext db, Schuleinstellungen einst)
        => (await einst.SekretariatAsync(db)).An && (await einst.ElternAsync(db)) is { An: true, CodesSekretariat: true };

    public sealed record SchuelerErgebnis(KbErgebnis Ergebnis, ElternSchuelerDto? Dto);

    /// <summary>„Elternzugang…“ (GET api/eltern/schueler/{id}): Zahl, Konten (nicht für das Sekretariat), offener Code, Rechte.</summary>
    public static async Task<SchuelerErgebnis> SchuelerAsync(AppDbContext db, Schuleinstellungen einst, KbNutzer u, int schuelerId)
    {
        bool sekretariat = u.Rolle == BenutzerRolle.Sekretariat;
        if (sekretariat && !await SekretariatDarfAsync(db, einst))
            return new SchuelerErgebnis(new KbErgebnis(403, SekretariatText), null);
        var (leitung, s, klasse) = await LeitungAsync(db, einst, u, schuelerId);
        if (s == null) return new SchuelerErgebnis(new KbErgebnis(404, "Schüler nicht gefunden."), null);
        if (!sekretariat && !leitung) return new SchuelerErgebnis(new KbErgebnis(403, LeitungText), null);

        var w = await einst.ElternAsync(db);
        var konten = await db.ElternVerknuepfungen.AsNoTracking()
            .Where(v => v.SchuelerId == s.Id)
            .OrderBy(v => v.Seit).ThenBy(v => v.Id)
            .Select(v => new ElternKontoKurzDto(v.Id, v.ElternKontoId, v.ElternKonto!.Benutzername, v.Seit, v.ElternKonto.Gesperrt,
                v.ElternKonto.MussPasswortAendern, v.ElternKonto.LetzteAnmeldung))
            .ToListAsync();
        var jetzt = DateTime.UtcNow;
        var offen = await db.ElternCodes.AsNoTracking()
            .Where(c => c.SchuelerId == s.Id && c.EingeloestAm == null && c.GueltigBis > jetzt)
            .OrderByDescending(c => c.ErstelltAm)
            .Select(c => new ElternOffenerCodeDto(c.ErstelltAm, c.ErstelltVon, c.GueltigBis))
            .FirstOrDefaultAsync();
        string? hinweis = CodeSperre(w, s, konten.Count);
        // P7b-2 (154): Volljährigkeit und Zustimmung – nicht für das Sekretariat
        var heute = KlassenbuchService.Heute();
        return new SchuelerErgebnis(KbErgebnis.Ok, new ElternSchuelerDto(
            s.Id, s.Vorname, s.Nachname, klasse ?? s.Stufe, SekII(s) ? "II" : "I", konten.Count, w.KontenJeKind,
            sekretariat ? Array.Empty<ElternKontoKurzDto>() : konten, offen, hinweis == null, leitung && !sekretariat, w.An,
            w.CodeTage, hinweis,
            sekretariat ? null : s.VolljaehrigAb,
            !sekretariat && Volljaehrig(s, heute),
            !sekretariat && s.ElternNachVolljaehrigkeit,
            sekretariat ? null : s.ElternZustimmungAm,
            !sekretariat && AlterUnbekannt(s)));
    }

    /// <summary>Warum kein Code möglich ist – null = möglich.</summary>
    private static string? CodeSperre(ElternWerte w, Schueler s, int verknuepft)
    {
        if (!w.An) return AusText + " Codes gibt es erst, wenn der Admin ihn einschaltet (Einstellungen → Eltern).";
        if (IstAbgang(s)) return "Die Schülerin bzw. der Schüler ist abgegangen – kein neuer Code.";
        if (Ruht(s, KlassenbuchService.Heute()))
            return AlterUnbekannt(s)
                ? "Für die Schülerin bzw. den Schüler fehlt „volljährig ab“ aus der Schülerverwaltung – kein Code für die Sek II."
                : "Die Schülerin bzw. der Schüler ist volljährig und hat dem Elternzugang nicht zugestimmt – kein neuer Code.";
        if (verknuepft >= w.KontenJeKind)
            return $"Es sind schon {verknuepft} von {w.KontenJeKind} Elternkonten verknüpft – für einen neuen Code erst eine " +
                   "Verknüpfung trennen.";
        return null;
    }

    public sealed record CodeErgebnis(KbErgebnis Ergebnis, ElternCodeNeuDto? Dto);

    /// <summary>Neuer Code für ein Kind (POST api/eltern/schueler/{id}/code) – ersetzt einen offenen Code.</summary>
    public static async Task<CodeErgebnis> CodeErzeugenAsync(AppDbContext db, Schuleinstellungen einst, string jwtKey, KbNutzer u,
        int schuelerId)
    {
        bool sekretariat = u.Rolle == BenutzerRolle.Sekretariat;
        if (sekretariat && !await SekretariatDarfAsync(db, einst))
            return new CodeErgebnis(new KbErgebnis(403, SekretariatText), null);
        var (leitung, s, klasse) = await LeitungAsync(db, einst, u, schuelerId);
        if (s == null) return new CodeErgebnis(new KbErgebnis(404, "Schüler nicht gefunden."), null);
        if (!sekretariat && !leitung) return new CodeErgebnis(new KbErgebnis(403, LeitungText), null);

        var w = await einst.ElternAsync(db);
        if (!w.An) return new CodeErgebnis(new KbErgebnis(403, AusText), null);
        int verknuepft = await db.ElternVerknuepfungen.CountAsync(v => v.SchuelerId == s.Id);
        if (CodeSperre(w, s, verknuepft) is string sperre) return new CodeErgebnis(new KbErgebnis(409, sperre), null);

        // Ein offener Code je Kind (356): alte, nicht eingelöste Codes dieses Kindes löschen.
        var alte = await db.ElternCodes.Where(c => c.SchuelerId == s.Id && c.EingeloestAm == null).ToListAsync();
        bool ersetzt = alte.Any(c => c.GueltigBis > DateTime.UtcNow);
        db.ElternCodes.RemoveRange(alte);

        var letzterTag = Ortszeit.Heute.AddDays(w.CodeTage);
        var gueltigBis = Ortszeit.TagesbeginnUtc(letzterTag.AddDays(1));
        string code = NeuerCode();
        db.ElternCodes.Add(new ElternCode
        {
            SchuelerId = s.Id,
            CodeHash = CodePruefsumme(jwtKey, CodeNormalisieren(code)!),
            ErstelltVon = u.Name,
            ErstelltAm = DateTime.UtcNow,
            GueltigBis = gueltigBis,
            IstPseudo = s.IstPseudo,
        });
        db.KontoProtokolle.Add(new KontoProtokoll
        {
            Zeit = DateTime.UtcNow,
            Akteur = string.IsNullOrWhiteSpace(u.Name) ? "System" : u.Name,
            Aktion = KontenService.Aktion.ElternCode,
            KontoId = null,
            Konto = "(Elternzugang)",
            Details = $"Schüler-Id {s.Id} ({klasse ?? s.Stufe}), gültig bis {letzterTag:dd.MM.yyyy}" + (ersetzt ? ", alter Code ungültig" : ""),
        });
        await db.SaveChangesAsync();

        var schule = await einst.LesenAsync(db);
        return new CodeErgebnis(KbErgebnis.Ok, new ElternCodeNeuDto(
            code, gueltigBis, letzterTag, s.Vorname, s.Nachname, klasse ?? s.Stufe, schule.SchuleName, schule.AppName, ersetzt,
            $"Code erzeugt – gültig bis {letzterTag:dd.MM.yyyy}" + (ersetzt ? " (der bisherige Code gilt nicht mehr)." : ".") +
            " Er erscheint nur jetzt: bitte gleich drucken oder kopieren."));
    }

    // =================================================================
    //  KZ (448–453): Elterncodes für eine ganze Klasse bzw. Stufe
    // =================================================================

    /// <summary>Höchstens so viele Kinder je Sammelausgabe (eine Klasse bzw. Stufe).</summary>
    public const int SammelMax = 500;

    public const string SammelLeitungText =
        "Elterncodes für eine ganze Klasse bzw. Stufe geben die Klassenleitung bzw. Stufenkoordination (nur für die eigene " +
        "Klasse bzw. Stufe) und die Verwaltung aus.";

    /// <summary>Letzter gültiger Tag und „gültig bis“ (UTC) eines heute erzeugten Codes – wie beim einzelnen Code.</summary>
    private static (DateOnly LetzterTag, DateTime GueltigBis) Gueltigkeit(ElternWerte w)
    {
        var letzterTag = Ortszeit.Heute.AddDays(w.CodeTage);
        return (letzterTag, Ortszeit.TagesbeginnUtc(letzterTag.AddDays(1)));
    }

    /// <summary>
    /// Darf <paramref name="u"/> Elterncodes für diese Gruppe ausgeben? Admin und Sekretariat (mit Schalter) alle;
    /// Klassenleitung bzw. Stufenkoordination nur Klassen bzw. Stufen ihrer Zuständigkeit im Schuljahr von heute.
    /// Liefert die Person für das Schuljahr von heute (für die Prüfung je Kind) bzw. einen Fehler.
    /// </summary>
    private static async Task<(KbNutzer? U, KbErgebnis? Fehler)> SammelRechtAsync(AppDbContext db, Schuleinstellungen einst,
        KbNutzer u)
    {
        if (u.Rolle == BenutzerRolle.Sekretariat)
        {
            if (!await SekretariatDarfAsync(db, einst)) return (null, new KbErgebnis(403, SekretariatText));
            return (u, null);
        }
        if (!(await einst.ElternAsync(db)).An) return (null, new KbErgebnis(403, AusText));
        if (u.IstAdmin) return (u, null);
        var uj = u.FuerSchuljahre(new[] { await JahrVonHeuteAsync(db, einst) });
        if (!uj.IstKlassenleitungOderKoordination || uj.Zustaendig.Count == 0)
            return (null, new KbErgebnis(403, SammelLeitungText));
        return (uj, null);
    }

    /// <summary>Darf die Person (nach <see cref="SammelRechtAsync"/>) für diese Gruppe Codes ausgeben?</summary>
    private static bool GruppeErlaubt(KbNutzer u, string gruppe)
        => u.IstAdmin || u.Rolle == BenutzerRolle.Sekretariat || KlassenbuchService.ZustaendigFuer(u.Zustaendig, new[] { gruppe });

    /// <summary>GET api/eltern/sammelcodes/gruppen: Klassen bzw. Stufen, für die die Person Elterncodes ausgeben darf.</summary>
    public static async Task<(KbErgebnis E, ElternGruppenDto? Dto)> SammelGruppenAsync(AppDbContext db, Schuleinstellungen einst,
        KbNutzer u)
    {
        var (uj, fehler) = await SammelRechtAsync(db, einst, u);
        if (fehler != null || uj == null) return (fehler ?? new KbErgebnis(403, SammelLeitungText), null);
        var w = await einst.ElternAsync(db);
        var gruppen = (await KontenService.GruppenAsync(db)).Where(g => GruppeErlaubt(uj, g.Gruppe)).ToList();
        var alleIds = gruppen.SelectMany(g => g.Ids).Distinct().ToList();
        var mitEltern = (await db.ElternVerknuepfungen.AsNoTracking()
                .Where(v => alleIds.Contains(v.SchuelerId)).Select(v => v.SchuelerId).ToListAsync())
            .ToHashSet();
        var cmp = StringComparer.Create(System.Globalization.CultureInfo.InvariantCulture, true);
        var liste = gruppen
            .Select(g => new ElternGruppeDto(g.Gruppe, g.Art, g.Ids.Count, g.Ids.Count(id => !mitEltern.Contains(id))))
            .OrderBy(g => g.Gruppe, cmp)
            .ToList();
        var (letzterTag, _) = Gueltigkeit(w);
        return (KbErgebnis.Ok, new ElternGruppenDto(liste, w.CodeTage, letzterTag, w.KontenJeKind));
    }

    /// <summary>Warum ein Kind in der Sammelausgabe keinen Code bekommt – null = bekommt einen.</summary>
    private static string? SammelGrund(ElternWerte w, Schueler s, int verknuepft, DateOnly? offenBis, ElternSammelDto dto,
        DateOnly heute)
    {
        if (IstAbgang(s)) return "abgegangen";
        if (Ruht(s, heute))
            return AlterUnbekannt(s) ? "„volljährig ab“ fehlt (Sek II)" : "volljährig, ohne Zustimmung zum Elternzugang";
        if (verknuepft >= w.KontenJeKind) return $"schon {verknuepft} von {w.KontenJeKind} Elternkonten";
        if (offenBis is DateOnly bis && !dto.OffeneErsetzen) return $"offener Code (gültig bis {bis:dd.MM.yyyy})";
        if (verknuepft > 0 && !dto.FreienPlatz)
            return verknuepft == 1 ? "hat schon ein Elternkonto" : $"hat schon {verknuepft} Elternkonten";
        return null;
    }

    public sealed record SammelErgebnis(KbErgebnis Ergebnis, ElternSammelErgebnisDto? Dto);

    /// <summary>
    /// POST api/eltern/sammelcodes: Vorschau bzw. Erzeugen (448–453). Beim Erzeugen rechnet die API neu und erzeugt nur für
    /// Kinder, die jetzt noch einen Code bekämen (und in <see cref="ElternSammelDto.Nur"/> stehen). Je Kind ein Code wie
    /// beim einzelnen Code (ein offener je Kind, ersetzt einen offenen), Kontenprotokoll je Kind ohne Code. Die Codes
    /// stehen nur in dieser Antwort.
    /// </summary>
    public static async Task<SammelErgebnis> SammelAsync(AppDbContext db, Schuleinstellungen einst, string jwtKey, KbNutzer u,
        ElternSammelDto dto)
    {
        var (uj, fehler) = await SammelRechtAsync(db, einst, u);
        if (fehler != null || uj == null) return new SammelErgebnis(fehler ?? new KbErgebnis(403, SammelLeitungText), null);
        var w = await einst.ElternAsync(db);
        if (!w.An) return new SammelErgebnis(new KbErgebnis(403, AusText), null);

        var gruppe = (dto.Gruppe ?? "").Trim().ToUpperInvariant();
        if (gruppe.Length == 0) return new SammelErgebnis(new KbErgebnis(400, "Bitte eine Klasse oder Stufe wählen."), null);
        if (!GruppeErlaubt(uj, gruppe))
            return new SammelErgebnis(new KbErgebnis(403,
                $"Für {gruppe} bist du nicht zuständig (zuständig: {string.Join(", ", uj.Zustaendig)})."), null);
        var g = (await KontenService.GruppenAsync(db))
            .FirstOrDefault(x => string.Equals(x.Gruppe, gruppe, StringComparison.OrdinalIgnoreCase));
        if (g == null)
            return new SammelErgebnis(new KbErgebnis(404, $"Die Klasse bzw. Stufe „{gruppe}“ gibt es heute nicht (keine Schüler)."), null);
        if (g.Ids.Count > SammelMax)
            return new SammelErgebnis(new KbErgebnis(400, $"Zu viele Schüler auf einmal ({g.Ids.Count}, höchstens {SammelMax})."), null);

        var ids = g.Ids;
        var schueler = await db.Schueler.AsNoTracking().Where(x => ids.Contains(x.Id)).ToListAsync();
        var info = await KontenService.SchuelerInfoAsync(db, ids);
        var verknuepft = (await db.ElternVerknuepfungen.AsNoTracking()
                .Where(v => ids.Contains(v.SchuelerId)).Select(v => v.SchuelerId).ToListAsync())
            .GroupBy(x => x).ToDictionary(x => x.Key, x => x.Count());
        var jetzt = DateTime.UtcNow;
        var offen = (await db.ElternCodes.AsNoTracking()
                .Where(c => ids.Contains(c.SchuelerId) && c.EingeloestAm == null && c.GueltigBis > jetzt)
                .Select(c => new { c.SchuelerId, c.GueltigBis }).ToListAsync())
            .GroupBy(c => c.SchuelerId)
            .ToDictionary(x => x.Key, x => Ortszeit.TagAusUtc(x.Max(c => c.GueltigBis).AddMinutes(-1)));
        var heute = KlassenbuchService.Heute();
        var nur = dto.Nur == null ? null : new HashSet<int>(dto.Nur);
        bool pruefeLeitung = !uj.IstAdmin && uj.Rolle != BenutzerRolle.Sekretariat;
        var cmp = StringComparer.Create(System.Globalization.CultureInfo.InvariantCulture, true);

        var zeilen = new List<ElternSammelZeileDto>();
        var neu = new List<(Schueler S, string? Klasse, int Zeile, bool Ersetzt)>();
        foreach (var s in schueler.OrderBy(x => x.Nachname, cmp).ThenBy(x => x.Vorname, cmp).ThenBy(x => x.Id))
        {
            string? klasse = info.TryGetValue(s.Id, out var si) ? si.Klasse ?? si.Stufe : s.Stufe;
            // Wie beim einzelnen Code: Leitung des Kindes (Klasse bzw. Stufe von heute) – sonst gar nicht in der Liste.
            if (pruefeLeitung && !FehlzeitenService.IstLeitungFuer(uj, info.TryGetValue(s.Id, out var sk) ? sk.Klasse : null, s.Stufe))
                continue;
            int n = verknuepft.TryGetValue(s.Id, out var vz) ? vz : 0;
            DateOnly? offenBis = offen.TryGetValue(s.Id, out var ob) ? ob : null;
            string? grund = SammelGrund(w, s, n, offenBis, dto, heute);
            string status = grund == null ? "code" : "uebersprungen";
            if (grund == null && dto.Erzeugen && nur != null && !nur.Contains(s.Id))
            {
                status = "uebersprungen";
                grund = "nicht ausgewählt";
            }
            zeilen.Add(new ElternSammelZeileDto(s.Id, s.Vorname, s.Nachname, klasse, n, offenBis, status, grund));
            if (status == "code") neu.Add((s, klasse, zeilen.Count - 1, offenBis != null));
        }

        var (letzterTag, gueltigBis) = Gueltigkeit(w);
        var schule = await einst.LesenAsync(db);
        int erzeugt = 0;
        string? meldung = null;
        if (dto.Erzeugen)
        {
            if (neu.Count == 0)
                return new SammelErgebnis(new KbErgebnis(409, "Für kein Kind dieser Auswahl kann jetzt ein Code erzeugt werden " +
                                                              "(siehe Vorschau)."), null);
            // Ein offener Code je Kind (356): alte, nicht eingelöste Codes dieser Kinder löschen.
            var neuIds = neu.Select(x => x.S.Id).ToList();
            db.ElternCodes.RemoveRange(await db.ElternCodes
                .Where(c => neuIds.Contains(c.SchuelerId) && c.EingeloestAm == null).ToListAsync());
            string akteur = string.IsNullOrWhiteSpace(u.Name) ? "System" : u.Name;
            foreach (var (s, klasse, zeile, ersetzt) in neu)
            {
                string code = NeuerCode();
                db.ElternCodes.Add(new ElternCode
                {
                    SchuelerId = s.Id,
                    CodeHash = CodePruefsumme(jwtKey, CodeNormalisieren(code)!),
                    ErstelltVon = u.Name,
                    ErstelltAm = DateTime.UtcNow,
                    GueltigBis = gueltigBis,
                    IstPseudo = s.IstPseudo,
                });
                db.KontoProtokolle.Add(new KontoProtokoll
                {
                    Zeit = DateTime.UtcNow,
                    Akteur = akteur,
                    Aktion = KontenService.Aktion.ElternCode,
                    KontoId = null,
                    Konto = "(Elternzugang)",
                    Details = $"Sammelausgabe {gruppe}; Schüler-Id {s.Id} ({klasse ?? s.Stufe}), gültig bis {letzterTag:dd.MM.yyyy}" +
                              (ersetzt ? ", alter Code ungültig" : ""),
                });
                zeilen[zeile] = zeilen[zeile] with
                {
                    Status = "erzeugt", Code = code, Grund = ersetzt ? "bisheriger Code gilt nicht mehr" : null
                };
            }
            await db.SaveChangesAsync();
            erzeugt = neu.Count;
            meldung = $"{erzeugt} {(erzeugt == 1 ? "Code" : "Codes")} erzeugt – gültig bis {letzterTag:dd.MM.yyyy}. " +
                      "Sie erscheinen nur jetzt: bitte gleich drucken.";
        }

        return new SammelErgebnis(KbErgebnis.Ok, new ElternSammelErgebnisDto(
            g.Gruppe, zeilen,
            Codes: zeilen.Count(z => z.Status is "code" or "erzeugt"),
            Uebersprungen: zeilen.Count(z => z.Status == "uebersprungen"),
            Erzeugt: erzeugt,
            Hoechstens: w.KontenJeKind,
            CodeTage: w.CodeTage,
            LetzterTag: letzterTag,
            Schule: schule.SchuleName,
            App: schule.AppName,
            Meldung: meldung));
    }

    /// <summary>Verknüpfung, die <paramref name="u"/> verwalten darf (Leitung des Kindes, Admin) – sonst Fehler.</summary>
    private static async Task<(ElternVerknuepfung? V, Benutzer? Konto, KbErgebnis? Fehler)> VerknuepfungAsync(
        AppDbContext db, Schuleinstellungen einst, KbNutzer u, int id)
    {
        var v = await db.ElternVerknuepfungen.FirstOrDefaultAsync(x => x.Id == id);
        if (v == null) return (null, null, new KbErgebnis(404, "Diese Verknüpfung gibt es nicht (mehr)."));
        var (leitung, _, _) = await LeitungAsync(db, einst, u, v.SchuelerId);
        if (!leitung) return (null, null, new KbErgebnis(403, LeitungText));
        var konto = await db.Benutzer.FirstOrDefaultAsync(b => b.Id == v.ElternKontoId && b.Rolle == BenutzerRolle.Eltern);
        if (konto == null) return (null, null, new KbErgebnis(404, "Diese Verknüpfung gibt es nicht (mehr)."));
        return (v, konto, null);
    }

    /// <summary>Verknüpfung trennen (DELETE api/eltern/verknuepfung/{id}). Das Elternkonto bleibt (357).</summary>
    public static async Task<KbErgebnis> TrennenAsync(AppDbContext db, Schuleinstellungen einst, KbNutzer u, int id)
    {
        var (v, konto, fehler) = await VerknuepfungAsync(db, einst, u, id);
        if (fehler != null) return fehler;
        db.ElternVerknuepfungen.Remove(v!);
        // P7b-2: Der eingelöste Code gehörte zu dieser Verknüpfung – er wird nicht mehr gebraucht.
        if (v!.UeberCodeId is int codeId)
            db.ElternCodes.RemoveRange(db.ElternCodes.Where(c => c.Id == codeId && c.EingeloestAm != null));
        KontenService.Protokoll(db, u.Name, KontenService.Aktion.ElternGetrennt, konto!, $"Schüler-Id {v!.SchuelerId}");
        await db.SaveChangesAsync();
        return new KbErgebnis(200, Meldung: $"Verknüpfung mit „{konto!.Benutzername}“ getrennt – das Konto sieht dieses Kind nicht mehr.");
    }

    /// <summary>Passwort eines verknüpften Elternkontos zurücksetzen (152, 358) – Startpasswort, nur einmal sichtbar.</summary>
    public static async Task<(KbErgebnis E, ElternStartPasswortDto? Dto)> PasswortAsync(
        AppDbContext db, Schuleinstellungen einst, LoginBremse bremse, KbNutzer u, int id)
    {
        var (_, konto, fehler) = await VerknuepfungAsync(db, einst, u, id);
        if (fehler != null) return (fehler, null);
        var pw = PasswortRegeln.StartPasswort();
        konto!.PasswortHash = PasswortHasher.Hash(pw);
        konto.MussPasswortAendern = true;
        konto.PasswortGeaendertAm = DateTime.UtcNow;
        konto.SicherheitsStempel = KontenService.NeuerStempel();
        bremse.Erfolg(konto.Benutzername);
        KontenService.Protokoll(db, u.Name, KontenService.Aktion.PasswortZurueckgesetzt, konto, "Elternkonto");
        await db.SaveChangesAsync();
        return (KbErgebnis.Ok, new ElternStartPasswortDto(konto.Benutzername, pw,
            $"Neues Startpasswort für „{konto.Benutzername}“ – nur jetzt sichtbar. Beim Anmelden muss ein eigenes Passwort " +
            "festgelegt werden."));
    }

    // =================================================================
    //  P7b-2 (351): Alter unbekannt
    // =================================================================

    /// <summary>Aktuelle echte Schüler der Sek II ohne „volljährig ab“ (kein Abgang) – Sperre der Sek-II-Schalter (351).</summary>
    public static async Task<int> VolljaehrigUnbekanntAsync(AppDbContext db)
    {
        var stufen = await db.Schueler.AsNoTracking()
            .Where(s => !s.IstPseudo && s.VolljaehrigAb == null && (s.Status == null || s.Status.ToLower() != "abgang"))
            .Select(s => s.Stufe)
            .ToListAsync();
        return stufen.Count(FehlzeitenService.IstOberstufe);
    }

    // =================================================================
    //  P7b-2 (154): „Meine Eltern dürfen weiter sehen“ im Schülerkonto
    // =================================================================

    /// <summary>Schülerkonto → Schüler (null: kein Schülerkonto bzw. nicht verknüpft).</summary>
    private static async Task<(Benutzer? Konto, Schueler? S)> SchuelerKontoAsync(AppDbContext db, int kontoId, bool verfolgen)
    {
        var konto = await db.Benutzer.FirstOrDefaultAsync(b => b.Id == kontoId && b.Rolle == BenutzerRolle.Schueler);
        if (konto?.SchuelerId is not int sid) return (konto, null);
        var q = verfolgen ? db.Schueler : db.Schueler.AsNoTracking();
        return (konto, await q.FirstOrDefaultAsync(x => x.Id == sid));
    }

    /// <summary>GET api/eltern/ich: Volljährigkeit, verknüpfte Elternkonten, Zustimmung.</summary>
    public static async Task<ElternIchDto?> IchAsync(AppDbContext db, Schuleinstellungen einst, int kontoId)
    {
        var (_, s) = await SchuelerKontoAsync(db, kontoId, false);
        if (s == null) return null;
        var w = await einst.ElternAsync(db);
        bool voll = Volljaehrig(s, KlassenbuchService.Heute());
        var konten = await db.ElternVerknuepfungen.AsNoTracking()
            .Where(v => v.SchuelerId == s.Id)
            .OrderBy(v => v.Seit).ThenBy(v => v.Id)
            .Select(v => new ElternKontoNameDto(v.ElternKonto!.Benutzername, v.Seit))
            .ToListAsync();
        string text = !voll
            ? "Solange du minderjährig bist, sehen verknüpfte Elternkonten, was die Schule für Eltern freigibt."
            : konten.Count == 0
                ? "Mit deinem Schülerkonto ist kein Elternkonto verknüpft." + (!w.An ? ""
                    : s.ElternNachVolljaehrigkeit
                        ? " Du hast erlaubt, dass deine Eltern sehen, was die Schule für Eltern freigibt – mit einem Code der " +
                          "Klassenleitung bzw. Stufenkoordination können sie ihr Konto einrichten."
                        : " Sollen deine Eltern einen Zugang bekommen, erlaube es hier – erst dann kann die Klassenleitung bzw. " +
                          "Stufenkoordination einen Code für sie erzeugen.")
                : s.ElternNachVolljaehrigkeit
                    ? "Deine Eltern dürfen weiter sehen, was die Schule für Eltern freigibt – du kannst das jederzeit ausschalten."
                    : "Du bist volljährig: Deine Eltern sehen nichts mehr, außer du erlaubst es hier.";
        return new ElternIchDto(voll, s.VolljaehrigAb, s.ElternNachVolljaehrigkeit, s.ElternZustimmungAm, konten, w.An, voll, text);
    }

    /// <summary>
    /// P7b-2: Darf sich dieses Schülerkonto selbst krank melden? (Schalter der Karte „Schüler“, volljährig, kein Abgang) –
    /// sonst 403 mit Text bzw. 404 ohne Schüler.
    /// </summary>
    public static async Task<(Schueler? S, ElternWerte? W, KbErgebnis? Fehler)> SelbstAsync(AppDbContext db,
        Schuleinstellungen einst, int kontoId)
    {
        var (_, s) = await SchuelerKontoAsync(db, kontoId, false);
        if (s == null) return (null, null, new KbErgebnis(404, KeinSchuelerText));
        if (!(await einst.SchuelerAsync(db)).KrankmeldungVolljaehrig) return (null, null, new KbErgebnis(403, SelbstAusText));
        if (IstAbgang(s)) return (null, null, new KbErgebnis(403, "Du bist nicht mehr an der Schule."));
        if (!Volljaehrig(s, KlassenbuchService.Heute())) return (null, null, new KbErgebnis(403, SelbstMinderjaehrigText));
        return (s, await einst.ElternAsync(db), null);
    }

    /// <summary>POST api/eltern/ich/zustimmung { an } – nur volljährig; Kontenprotokoll am Schülerkonto.</summary>
    public static async Task<KbErgebnis> ZustimmungAsync(AppDbContext db, int kontoId, bool an)
    {
        var (konto, s) = await SchuelerKontoAsync(db, kontoId, true);
        if (konto == null || s == null) return new KbErgebnis(404, "Mit diesem Konto ist keine Schülerin bzw. kein Schüler verknüpft.");
        if (!Volljaehrig(s, KlassenbuchService.Heute()))
            return new KbErgebnis(403, "Das kannst du erst ab deiner Volljährigkeit selbst entscheiden.");
        if (s.ElternNachVolljaehrigkeit == an)
            return new KbErgebnis(200, Meldung: an ? "Deine Eltern dürfen schon weiter sehen." : "Deine Eltern sehen schon nichts mehr.");
        s.ElternNachVolljaehrigkeit = an;
        s.ElternZustimmungAm = an ? DateTime.UtcNow : null;
        KontenService.Protokoll(db, konto.Benutzername, KontenService.Aktion.ElternZustimmung, konto,
            an ? "Eltern dürfen weiter sehen: an" : "Eltern dürfen weiter sehen: aus");
        await db.SaveChangesAsync();
        return new KbErgebnis(200, Meldung: an
            ? "Gespeichert – deine Eltern sehen wieder, was die Schule für Eltern freigibt."
            : "Gespeichert – deine Eltern sehen ab jetzt nichts mehr.");
    }

    // =================================================================
    //  P7b-2 (362): Einträge zum Kind
    // =================================================================

    /// <summary>
    /// Schülereinträge des Kindes, die Eltern sehen: Kategorie freigegeben (Sek I bzw. Sek II), verfasst nach dem Einschalten,
    /// nicht aus einem abgeschlossenen Schuljahr. Neueste oben – ohne Verfasser und Verlauf.
    /// </summary>
    public static async Task<ElternEintraegeDto> EintraegeAsync(AppDbContext db, ElternWerte w, Schueler s, bool sekII)
    {
        var sicht = w.Eintraege;
        var kategorien = sicht.Sichtbar(sekII);
        var gesperrt = await SchuljahrRechte.AbgeschlosseneAsync(db);
        var kat = kategorien.ToArray();
        var roh = kat.Length == 0 ? new List<KlassenbuchEintrag>()
            : await db.KlassenbuchEintraege.AsNoTracking()
                .Where(e => e.SchuelerId == s.Id && e.Art == KbEintragArt.Schueler && kat.Contains(e.Kategorie))
                .ToListAsync();
        var liste = roh
            .Where(e => !gesperrt.Contains(e.Schuljahr)
                        && sicht.Ab(sekII, e.Kategorie) is DateTime ab
                        && DateTime.SpecifyKind(e.VerfasstAm, DateTimeKind.Utc) >= ab)
            .OrderByDescending(e => e.Datum).ThenByDescending(e => e.Stunde ?? 0).ThenByDescending(e => e.Id)
            .Select(e => new ElternEintragDto(e.Datum, e.Stunde, string.IsNullOrWhiteSpace(e.Fach) ? null : e.Fach,
                e.Kategorie.ToString(), KlassenbuchEintragService.KategorieText(e.Kategorie), e.Text))
            .ToList();
        string text = "Einträge der Lehrkräfte über Ihr Kind in " + (kategorien.Count == 1 ? "der Kategorie " : "den Kategorien ") +
                      string.Join(", ", kategorien.Select(k => $"„{KlassenbuchEintragService.KategorieText(k)}“")) +
                      " – nur solche, die geschrieben wurden, seit die Schule sie für Eltern freigegeben hat.";
        return new ElternEintraegeDto(liste, kategorien.Select(k => k.ToString()).ToList(), text);
    }
}
