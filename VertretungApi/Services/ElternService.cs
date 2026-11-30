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
// =====================================================================

public static class ElternService
{
    public const string AusText = "Der Elternzugang ist in den Einstellungen ausgeschaltet.";
    public const string CodeFalschText = "Code ungültig oder abgelaufen.";
    public const string KindNichtText = "Kind nicht gefunden.";
    public const string BereichText = "Diesen Bereich hat die Schule für Eltern nicht freigegeben.";
    public const string VolljaehrigText = "Für dieses Kind ist der Zugang beendet (volljährig).";
    public const string AbgangText = "Für dieses Kind ist der Zugang beendet (nicht mehr an der Schule).";
    public const string LeitungText =
        "Den Elternzugang eines Kindes verwalten die Klassenleitung bzw. Stufenkoordination des Kindes und die Verwaltung.";
    public const string SekretariatText = "Codes für Eltern gibt das Sekretariat nur aus, wenn der Admin es eingeschaltet hat.";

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

    /// <summary>154: Ab „volljährig ab“ ruht der Elternzugang – außer das Kind hat zugestimmt (Schalter mit P7b-2).</summary>
    public static bool Ruht(Schueler s, DateOnly heute)
        => s.VolljaehrigAb is DateOnly v && heute >= v && !s.ElternNachVolljaehrigkeit;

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
        if (Ruht(s, KlassenbuchService.Heute())) return new KindZugriff(404, VolljaehrigText, null, false, ElternBereiche.Keine);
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
                zugang == "abgang" ? AbgangText : zugang == "volljaehrig" ? VolljaehrigText : null,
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
        if (Ruht(s, KlassenbuchService.Heute())) return new KbErgebnis(409, VolljaehrigText);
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
        return new SchuelerErgebnis(KbErgebnis.Ok, new ElternSchuelerDto(
            s.Id, s.Vorname, s.Nachname, klasse ?? s.Stufe, SekII(s) ? "II" : "I", konten.Count, w.KontenJeKind,
            sekretariat ? Array.Empty<ElternKontoKurzDto>() : konten, offen, hinweis == null, leitung && !sekretariat, w.An,
            w.CodeTage, hinweis));
    }

    /// <summary>Warum kein Code möglich ist – null = möglich.</summary>
    private static string? CodeSperre(ElternWerte w, Schueler s, int verknuepft)
    {
        if (!w.An) return AusText + " Codes gibt es erst, wenn der Admin ihn einschaltet (Einstellungen → Eltern).";
        if (IstAbgang(s)) return "Die Schülerin bzw. der Schüler ist abgegangen – kein neuer Code.";
        if (Ruht(s, KlassenbuchService.Heute())) return "Die Schülerin bzw. der Schüler ist volljährig – kein neuer Code.";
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
}
