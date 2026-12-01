using Microsoft.EntityFrameworkCore;
using VertretungApi.Data;
using VertretungApi.Dtos;
using VertretungApi.Helpers;
using VertretungApi.Model;

namespace VertretungApi.Services;

// =====================================================================
//  P7a – Fehlmeldungen (Krankmeldungen) und Sekretariat (Entscheidungen 346–360; Vorschlag P7 §4).
//
//  Rechte (349):
//    Sekretariat (Schalter „Sekretariat.An“, sonst 403 mit Text): Schüler suchen (nur aktuelle, höchstens 20 Treffer),
//      Meldung eintragen im Zeitraum laut Einstellung (rückwirkend/im Voraus in Schultagen, höchstens 30 Tage lang),
//      „Heute eingetragen“ (eigene), Rücknahme eigener Meldungen am selben Tag, „Als Entschuldigung übernehmen“ nur mit
//      dem Schalter „gilt als Entschuldigung“ (eigene vom selben Tag). Keine Fehlzeiten, Pläne, Klassenbücher, Konten.
//    Klassenleitung/Stufenkoordination (Zuständigkeit im Schuljahr der Meldung, P5a): eintragen, Liste „Meldungen“ mit
//      Art und Abgleich, „gesehen“, „Als Entschuldigung übernehmen…“, Rücknahme jederzeit.
//    Admin: alles. Lehrkräfte: nur „abgemeldet“ im Stundenblatt (ohne Art, 348 – KlassenbuchService).
//  Ein abgeschlossenes Schuljahr ist nur lesbar (215).
//
//  „Heute“ der Meldungen (Zeitraum, Grenzen) ist das Heute der API (Testdatum, 221); „heute eingetragen“ und „am selben
//  Tag“ zählen nach der echten Uhr (wann eingetragen wurde, Zeitzone des Programms) – wie die Protokolle.
//
//  Automatische Entschuldigung (350): Nur bei Meldungen des Sekretariats mit eingeschaltetem „gilt als Entschuldigung“
//  und nur für ganze Tage (Meldung ab Stunde 3 → der erste Tag bleibt offen); die Rücknahme der Meldung löscht sie mit.
//  „Als Entschuldigung übernehmen…“ entschuldigt den ganzen Zeitraum (Tage) – sie bleibt bei der Rücknahme.
//
//  P7b-2 (153, 350; Nutzer 01.12.2026): Krankmeldung in der App – Eltern für ein verknüpftes Kind (ElternController, Bereich
//  „Krankmeldung“ für Sek I bzw. Sek II) und volljährige Schüler für sich selbst (Schalter der Karte „Schüler“). Ab heute
//  (Testdatum) bis „Krankmeldung im Voraus“ Schultage, ganzer Tag bzw. ab einer Stunde am ersten Tag; Quelle Eltern bzw.
//  Schueler, Weg App. „Krankmeldung in der App gilt als Entschuldigung“ wie 350 (nur ganze Tage). Rücknahme nur der eigenen
//  Meldung am selben Tag (echte Uhr); eine automatische Entschuldigung geht mit. Die Liste zeigt alle Meldungen des Kindes
//  (letzte 30 Tage und künftige) mit Weg und Stand – ohne Konten der Schule.
// =====================================================================

public static class MeldungService
{
    public const int MaxTage = 30;
    public const int MaxSuche = 20;
    public const int MaxStundeStandard = 10;
    public const int HoechsteStunde = 20;

    /// <summary>„neu“ zählt nur Meldungen, deren Zeitraum höchstens so viele Tage zurückliegt.</summary>
    public const int NeuTage = 14;

    public const string AusText = "Das Sekretariat ist in den Einstellungen ausgeschaltet.";

    private static readonly string[] Wt = { "So", "Mo", "Di", "Mi", "Do", "Fr", "Sa" };

    // =================================================================
    //  Texte
    // =================================================================

    public static string VonText(MeldungVon v) => v switch
    {
        MeldungVon.Eltern => "Eltern",
        MeldungVon.SchuelerSelbst => "Schüler selbst",
        MeldungVon.Schule => "nach Hause geschickt",
        _ => "sonstige",
    };

    public static string WegText(MeldungWeg w) => w switch
    {
        MeldungWeg.Telefonisch => "telefonisch",
        MeldungWeg.Persoenlich => "persönlich",
        _ => "App",
    };

    public static string QuelleText(MeldungQuelle q) => q switch
    {
        MeldungQuelle.Sekretariat => "Sekretariat",
        MeldungQuelle.Leitung => "Klassenleitung bzw. Verwaltung",
        MeldungQuelle.Eltern => "Eltern (App)",
        _ => "Schüler (App)",
    };

    /// <summary>„Eltern, telefonisch“ bzw. „nach Hause geschickt“.</summary>
    public static string KurzText(MeldungVon v, MeldungWeg w)
        => v == MeldungVon.Schule ? VonText(v) : $"{VonText(v)}, {WegText(w)}";

    /// <summary>Vermerk an einer Entschuldigung, die aus einer Meldung entstanden ist (350).</summary>
    public static string HerkunftText(MeldungVon v, MeldungWeg w, bool automatisch)
        => automatisch ? $"aus Meldung ({KurzText(v, w)})" : $"aus Meldung übernommen ({KurzText(v, w)})";

    /// <summary>Hinweis im Stundenblatt – ohne Art (348).</summary>
    public static string GemeldetText(Meldung m) => $"abgemeldet ({KurzText(m.GemeldetVon, m.Weg)})";

    private static string Tag(DateOnly d) => $"{Wt[(int)d.DayOfWeek]} {d:dd.MM.}";

    private static string D(DateOnly d) => d.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>„Mo 30.11.“, „Mo 30.11. ab 3. Std.“, „Mo 30.11., 2.–4. Std.“, „Mo 30.11. – Mi 02.12. bis 4. Std.“</summary>
    public static string ZeitraumText(DateOnly von, int? vonStd, DateOnly bis, int? bisStd)
    {
        if (bis == von)
        {
            if (vonStd is int v1 && bisStd is int b1) return v1 == b1 ? $"{Tag(von)}, {v1}. Std." : $"{Tag(von)}, {v1}.–{b1}. Std.";
            if (vonStd is int v2) return $"{Tag(von)} ab {v2}. Std.";
            if (bisStd is int b2) return $"{Tag(von)} bis {b2}. Std.";
            return Tag(von);
        }
        return Tag(von) + (vonStd is int v3 ? $" ab {v3}. Std." : "") + " – " + Tag(bis) + (bisStd is int b3 ? $" bis {b3}. Std." : "");
    }

    public static string ZeitraumText(Meldung m) => ZeitraumText(m.VonDatum, m.VonStunde, m.BisDatum, m.BisStunde);

    private static string Stunden(int n) => n == 1 ? "1 Stunde" : $"{n} Stunden";

    // =================================================================
    //  Zeitraum
    // =================================================================

    /// <summary>Betrifft die Meldung diese Stunde?</summary>
    public static bool GiltFuer(Meldung m, DateOnly tag, int stunde)
        => tag >= m.VonDatum && tag <= m.BisDatum
           && (tag > m.VonDatum || m.VonStunde is not int v || stunde >= v)
           && (tag < m.BisDatum || m.BisStunde is not int b || stunde <= b);

    /// <summary>
    /// Ganze Tage einer Meldung (350): ohne den ersten Tag, wenn sie erst mit einer späteren Stunde beginnt, und ohne den
    /// letzten, wenn sie vor der letzten Stunde des Tages endet. null = kein ganzer Tag.
    /// </summary>
    public static (DateOnly Von, DateOnly Bis)? GanzeTage(Meldung m, int maxStunde)
    {
        var von = m.VonStunde is int v && v > 1 ? m.VonDatum.AddDays(1) : m.VonDatum;
        var bis = m.BisStunde is int b && b < maxStunde ? m.BisDatum.AddDays(-1) : m.BisDatum;
        return von <= bis ? (von, bis) : null;
    }

    /// <summary>
    /// Schultage von–bis laut Kalender (Rastertage, nicht ganz frei). Tage ohne Kalender: Montag bis Freitag. Klassenbezogen
    /// freie Tage zählen mit (sie gelten nicht für alle).
    /// </summary>
    internal static async Task<List<DateOnly>> SchultageAsync(AppDbContext db, DateOnly von, DateOnly bis)
    {
        var erg = new List<DateOnly>();
        if (bis < von) return erg;
        var kalender = await db.Kalender.AsNoTracking().Include(k => k.FreieZeiten)
            .Where(k => k.Start <= bis && k.Ende >= von)
            .ToListAsync();
        for (var d = von; d <= bis; d = d.AddDays(1))
        {
            int iso = WochenplanService.IsoTag(d);
            var kal = kalender.Where(k => k.Start <= d && d <= k.Ende).OrderByDescending(k => k.Id).FirstOrDefault();
            if (kal == null)
            {
                if (iso <= 5) erg.Add(d);
                continue;
            }
            if (!WochenplanService.RasterTage(kal).Contains(iso)) continue;
            if (kal.FreieZeiten.Any(f => f.Von <= d && d <= f.Bis && string.IsNullOrWhiteSpace(f.Klassen))) continue;
            erg.Add(d);
        }
        return erg;
    }

    /// <summary>Grenzen des Sekretariats: frühestes „von“ und spätestes „bis“ (Schultage rückwirkend bzw. im Voraus).</summary>
    internal static async Task<(DateOnly Frueh, DateOnly Spaet)> GrenzenAsync(AppDbContext db, SekretariatWerte w, DateOnly heute)
    {
        var frueh = heute;
        if (w.Rueckwirkend > 0)
        {
            var zurueck = await SchultageAsync(db, heute.AddDays(-60), heute.AddDays(-1));
            if (zurueck.Count > 0) frueh = zurueck[Math.Max(0, zurueck.Count - w.Rueckwirkend)];
        }
        var spaet = heute;
        if (w.ImVoraus > 0)
        {
            var vor = await SchultageAsync(db, heute.AddDays(1), heute.AddDays(60));
            if (vor.Count > 0) spaet = vor[Math.Min(vor.Count, w.ImVoraus) - 1];
        }
        return (frueh, spaet);
    }

    /// <summary>Stunden je Tag laut dem heute gültigen Grundplan (Auswahl „ab / bis Stunde“).</summary>
    internal static async Task<int> MaxStundeAsync(AppDbContext db)
    {
        var ver = await KlassenbuchService.AktuelleVersionAsync(db);
        if (ver == null) return MaxStundeStandard;
        int verId = ver.Id;
        var max = await db.GrundplanSlots.AsNoTracking().Where(s => s.VersionId == verId).Select(s => (int?)s.Stunde).MaxAsync();
        return Math.Clamp(max ?? MaxStundeStandard, 1, HoechsteStunde);
    }

    /// <summary>Schuljahr von heute (Kalender), sonst „Aktuelles Schuljahr“ der Einstellungen.</summary>
    private static async Task<string> JahrVonHeuteAsync(AppDbContext db, Schuleinstellungen einst)
        => (await WochenplanService.KalenderAsync(db, KlassenbuchService.Heute()))?.Schuljahr
           ?? await einst.AktuellesSchuljahrAsync(db);

    /// <summary>Aktuelle Schüler: kein Abgang und heute in einer Lerngruppe des Schuljahres von heute.</summary>
    private static IQueryable<Schueler> Aktuelle(AppDbContext db, string sj, DateOnly heute)
        => db.Schueler.AsNoTracking()
            .Where(s => (s.Status == null || s.Status.ToLower() != "abgang")
                        && s.Zugehoerigkeiten.Any(z => z.Schuljahr == sj
                                                       && (z.GueltigVon == null || z.GueltigVon <= heute)
                                                       && (z.GueltigBis == null || z.GueltigBis >= heute)));

    // =================================================================
    //  Stundenblatt (348): „abgemeldet“
    // =================================================================

    /// <summary>Schüler-Id → „abgemeldet (…)“ für Meldungen, die diese Stunde betreffen (die zuletzt eingetragene).</summary>
    public static async Task<Dictionary<int, string>> GemeldetAsync(AppDbContext db, IEnumerable<int> schuelerIds, DateOnly tag, int stunde)
    {
        var ids = schuelerIds.Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<int, string>();
        var liste = await db.Meldungen.AsNoTracking()
            .Where(m => ids.Contains(m.SchuelerId) && m.VonDatum <= tag && m.BisDatum >= tag)
            .ToListAsync();
        return liste
            .Where(m => GiltFuer(m, tag, stunde))
            .GroupBy(m => m.SchuelerId)
            .ToDictionary(g => g.Key, g => GemeldetText(g.OrderByDescending(m => m.ErfasstAm).ThenByDescending(m => m.Id).First()));
    }

    // =================================================================
    //  Stunden laut Plan und Abgleich mit dem Klassenbuch
    // =================================================================

    /// <summary>
    /// Je Meldung die Stunden des Schülers laut Plan (mit Klassenbuch: Unterricht, der stattfindet), die sie betrifft – wie
    /// der Schülerplan (zusammengestellte Sek-I-Gruppen nur für ihre Mitglieder). Eine Stunde je Tag und Stundennummer.
    /// </summary>
    internal static async Task<Dictionary<int, List<(DateOnly Datum, PlanStunde St)>>> PlanStundenAsync(
        AppDbContext db, IReadOnlyList<Meldung> meldungen)
    {
        var erg = new Dictionary<int, List<(DateOnly Datum, PlanStunde St)>>();
        if (meldungen.Count == 0) return erg;
        var von = meldungen.Min(m => m.VonDatum);
        var bis = meldungen.Max(m => m.BisDatum);
        var tage = await WochenplanService.TageAsync(db, von, bis);
        var fertig = await WochenplanService.FertigeGruppenAsync(db);
        var gruppen = new Dictionary<int, SchuelerGruppen>();
        foreach (var sid in meldungen.Select(m => m.SchuelerId).Distinct())
            gruppen[sid] = await Gueltigkeit.SchuelerGruppenAsync(db, sid);

        foreach (var m in meldungen)
        {
            var liste = new List<(DateOnly Datum, PlanStunde St)>();
            var g = gruppen[m.SchuelerId];
            foreach (var t in tage.Where(x => x.Datum >= m.VonDatum && x.Datum <= m.BisDatum))
            {
                var werte = g.Am(t.Datum);
                if (werte.Count == 0) continue;
                var belegt = new HashSet<int>();
                foreach (var st in t.Stunden.OrderBy(x => x.Stunde))
                {
                    if (!WochenplanService.KlassenbuchMoeglich(st.Art, st.Status, st.Quellen)) continue;
                    if (!GiltFuer(m, t.Datum, st.Stunde)) continue;
                    if (!WochenplanService.StundeDesSchuelers(st, werte, t.Schuljahr, fertig)) continue;
                    if (!belegt.Add(st.Stunde)) continue;
                    liste.Add((t.Datum, st));
                }
            }
            erg[m.Id] = liste;
        }
        return erg;
    }

    /// <summary>
    /// Abgleich je Meldung mit den erfassten Stunden: wie oft „fehlt“ bzw. „beurlaubt“ und wie oft „anwesend“ bzw. „verspätet“
    /// (abgemeldet, aber da). Nicht erfasste Stunden zählen nicht.
    /// </summary>
    internal static async Task<Dictionary<int, (int Fehlt, int Anwesend)>> AbgleichAsync(
        AppDbContext db, IReadOnlyList<Meldung> meldungen, Dictionary<int, List<(DateOnly Datum, PlanStunde St)>> stunden)
    {
        var erg = new Dictionary<int, (int Fehlt, int Anwesend)>();
        if (meldungen.Count == 0) return erg;
        var von = meldungen.Min(m => m.VonDatum);
        var bis = meldungen.Max(m => m.BisDatum);
        var sids = meldungen.Select(m => m.SchuelerId).Distinct().ToList();
        var lektionen = await db.Lektionen.AsNoTracking()
            .Where(l => l.Datum >= von && l.Datum <= bis && l.ErfasstAm != null)
            .Select(l => new { l.Id, l.Datum, l.Stunde, l.GrundUNr, l.GrundLehrer })
            .ToListAsync();
        var lektionIds = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var l in lektionen)
            lektionIds[WochenplanService.LektionSchluessel(l.Datum, l.Stunde, l.GrundUNr, l.GrundLehrer)] = l.Id;
        var status = (await db.Anwesenheiten.AsNoTracking()
                .Where(a => sids.Contains(a.SchuelerId) && a.Lektion!.Datum >= von && a.Lektion.Datum <= bis)
                .Select(a => new { a.LektionId, a.SchuelerId, a.Status })
                .ToListAsync())
            .GroupBy(a => (a.LektionId, a.SchuelerId))
            .ToDictionary(x => x.Key, x => x.First().Status);

        foreach (var m in meldungen)
        {
            int fehlt = 0, anwesend = 0;
            foreach (var (datum, st) in stunden.TryGetValue(m.Id, out var l) ? l : new List<(DateOnly Datum, PlanStunde St)>())
            {
                if (!lektionIds.TryGetValue(WochenplanService.LektionSchluessel(datum, st.Stunde, st.GrundUNr, st.GrundLehrer), out var lid))
                    continue;
                if (!status.TryGetValue((lid, m.SchuelerId), out var s)) anwesend++;
                else if (s is AnwesenheitStatus.Fehlt or AnwesenheitStatus.Beurlaubt) fehlt++;
                else if (s == AnwesenheitStatus.Verspaetet) anwesend++;
            }
            erg[m.Id] = (fehlt, anwesend);
        }
        return erg;
    }

    // =================================================================
    //  Rechte
    // =================================================================

    private static bool IstSekretariat(KbNutzer u) => u.Rolle == BenutzerRolle.Sekretariat;

    private static bool IstLeitung(KbNutzer u) => u.IstAdmin || (u.IstKlassenleitungOderKoordination && u.Zustaendig.Count > 0);

    /// <summary>Hat das Sekretariat diese Meldung heute (echte Uhr) selbst eingetragen?</summary>
    private static bool EigeneVonHeute(KbNutzer u, Meldung m)
        => m.Quelle == MeldungQuelle.Sekretariat
           && string.Equals(m.ErfasstVon, u.Name, StringComparison.OrdinalIgnoreCase)
           && Ortszeit.TagAusUtc(m.ErfasstAm) == Ortszeit.Heute;

    /// <summary>Klassenleitung/Stufenkoordination des Schülers im Schuljahr der Meldung (bzw. Admin)?</summary>
    private static async Task<(bool Darf, Schueler? S, string? Klasse)> LeitungFuerAsync(AppDbContext db, KbNutzer u, int schuelerId,
        DateOnly von, IReadOnlyCollection<string> jahre)
    {
        var (s, klasse) = await FehlzeitenService.SchuelerMitKlasseAsync(db, schuelerId, von);
        if (s == null) return (false, null, null);
        return (FehlzeitenService.IstLeitungFuer(u.FuerSchuljahre(jahre), klasse, s.Stufe), s, klasse);
    }

    public static async Task<MeldungRechteDto> RechteAsync(AppDbContext db, Schuleinstellungen einst, KbNutzer u)
    {
        var heute = KlassenbuchService.Heute();
        int maxStunde = await MaxStundeAsync(db);
        if (IstSekretariat(u))
        {
            var w = await einst.SekretariatAsync(db);
            var (frueh, spaet) = await GrenzenAsync(db, w, heute);
            var eltern = await einst.ElternAsync(db);   // P7b-1 (358): Codes für Eltern nur mit Schalter
            return new MeldungRechteDto(true, true, true, false, w.GiltAlsEntschuldigung, w.GiltAlsEntschuldigung, heute,
                frueh, spaet, MaxTage, maxStunde, await FehlzeitenService.AlleKlassenUndStufenAsync(db), 0,
                eltern.An && eltern.CodesSekretariat);
        }
        if (!IstLeitung(u))
            return new MeldungRechteDto(false, false, false, false, false, false, heute, null, null, MaxTage, maxStunde,
                Array.Empty<string>(), 0);

        string sj = await JahrVonHeuteAsync(db, einst);
        var klassen = u.IstAdmin ? await FehlzeitenService.AlleKlassenUndStufenAsync(db) : u.ZustaendigIm(sj).ToList();
        int neu = 0;
        if (u.IstAdmin || klassen.Count > 0)
        {
            var grenze = heute.AddDays(-NeuTage);
            var q = db.Meldungen.AsNoTracking().Where(m => m.KenntnisAm == null && m.EntschuldigungId == null && m.BisDatum >= grenze);
            if (!u.IstAdmin)
            {
                var ids = new HashSet<int>();
                foreach (var k in klassen) ids.UnionWith((await FehlzeitenService.KlassenSchuelerAsync(db, k)).Ids);
                var liste = ids.ToList();
                q = q.Where(m => liste.Contains(m.SchuelerId));
            }
            neu = await q.CountAsync();
        }
        return new MeldungRechteDto(false, u.IstAdmin, true, true, true, false, heute, null, null, MaxTage, maxStunde, klassen, neu);
    }

    // =================================================================
    //  Suche (Sekretariat, Admin)
    // =================================================================

    /// <summary>
    /// Höchstens 20 aktuelle Schüler, deren Vor- bzw. Nachname alle Wörter von <paramref name="q"/> enthält (wie die Suche im
    /// Plan), wahlweise nur einer Klasse bzw. Stufe. Nur Name und Klasse.
    /// </summary>
    public static async Task<MeldungSucheDto> SucheAsync(AppDbContext db, Schuleinstellungen einst, string q, string? klasse)
    {
        var heute = KlassenbuchService.Heute();
        string sj = await JahrVonHeuteAsync(db, einst);
        var query = Aktuelle(db, sj, heute);
        if (!string.IsNullOrWhiteSpace(klasse))
        {
            var (inKlasse, _) = await FehlzeitenService.KlassenSchuelerAsync(db, klasse.Trim(), heute, heute);
            query = query.Where(s => inKlasse.Contains(s.Id));
        }
        var woerter = q.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var wort in woerter.Take(3))
        {
            // SQLite kennt lower() nur für A–Z – wie StammdatenController.SchuelerListe zusätzlich mit großem Anfangsbuchstaben.
            var klein = wort.ToLowerInvariant();
            var gross = char.ToUpperInvariant(wort[0]) + wort[1..];
            query = query.Where(s =>
                s.Nachname.ToLower().Contains(klein) || s.Vorname.ToLower().Contains(klein) ||
                s.Nachname.Contains(gross) || s.Vorname.Contains(gross));
        }
        var treffer = await query
            .OrderBy(s => s.Nachname).ThenBy(s => s.Vorname).ThenBy(s => s.Id)
            .Take(MaxSuche + 1)
            .Select(s => new { s.Id, s.Vorname, s.Nachname, s.Stufe })
            .ToListAsync();
        bool mehr = treffer.Count > MaxSuche;
        if (mehr) treffer = treffer.Take(MaxSuche).ToList();
        var klassen = await KlassenbuchService.KlassenAsync(db, treffer.Select(t => t.Id).ToList(), sj);
        return new MeldungSucheDto(
            treffer.Select(t => new MeldungTrefferDto(t.Id, t.Vorname, t.Nachname, klassen.TryGetValue(t.Id, out var k) ? k : t.Stufe))
                .ToList(),
            mehr);
    }

    // =================================================================
    //  Eintragen
    // =================================================================

    private static bool EnumLesen<T>(string? text, out T wert) where T : struct, Enum
        => Enum.TryParse(text?.Trim(), true, out wert) && Enum.IsDefined(wert) && !int.TryParse(text?.Trim(), out _);

    /// <summary>Meldung eintragen (Sekretariat, Klassenleitung/Stufenkoordination für ihre Schüler, Admin).</summary>
    public static async Task<(KbErgebnis Ergebnis, MeldungAntwortDto? Antwort)> EintragenAsync(
        AppDbContext db, Schuleinstellungen einst, KbNutzer u, MeldungNeuDto dto)
    {
        bool sek = IstSekretariat(u);
        var w = await einst.SekretariatAsync(db);
        if (sek && !w.An) return (new KbErgebnis(403, AusText), null);

        if (dto.VonDatum == default) return (new KbErgebnis(400, "Bitte angeben, ab wann die Schülerin bzw. der Schüler fehlt."), null);
        var von = dto.VonDatum;
        var bis = dto.BisDatum == default ? von : dto.BisDatum;
        if (bis < von) return (new KbErgebnis(400, "„Bis“ liegt vor „von“."), null);
        if (dto.VonStunde is int v0 && (v0 < 1 || v0 > HoechsteStunde))
            return (new KbErgebnis(400, $"Die Stunde muss zwischen 1 und {HoechsteStunde} liegen."), null);
        if (dto.BisStunde is int b0 && (b0 < 1 || b0 > HoechsteStunde))
            return (new KbErgebnis(400, $"Die Stunde muss zwischen 1 und {HoechsteStunde} liegen."), null);
        if (von == bis && dto.VonStunde is int v1 && dto.BisStunde is int b1 && b1 < v1)
            return (new KbErgebnis(400, "Die letzte Stunde liegt vor der ersten."), null);
        if (bis.DayNumber - von.DayNumber + 1 > MaxTage)
            return (new KbErgebnis(400, $"Eine Meldung ist höchstens {MaxTage} Tage lang – bei längerer Krankheit eine neue eintragen."), null);
        if (!EnumLesen(dto.GemeldetVon, out MeldungVon gemeldetVon))
            return (new KbErgebnis(400, "Bitte angeben, wer sich gemeldet hat."), null);
        if (!EnumLesen(dto.Weg, out MeldungWeg weg) || weg == MeldungWeg.App)
            return (new KbErgebnis(400, "Bitte angeben, wie die Meldung kam (telefonisch oder persönlich)."), null);

        var jahre = await SchuljahrRechte.JahreAsync(db, von, bis);
        if (await SchuljahrRechte.SchreibsperreAsync(db, jahre) is KbErgebnis gesperrt) return (gesperrt, null);

        var heute = KlassenbuchService.Heute();
        Schueler? s;
        string? klasse;
        if (sek)
        {
            string sj = await JahrVonHeuteAsync(db, einst);
            s = await Aktuelle(db, sj, heute).FirstOrDefaultAsync(x => x.Id == dto.SchuelerId);
            if (s == null) return (new KbErgebnis(404, "Schüler nicht gefunden."), null);
            klasse = (await FehlzeitenService.SchuelerMitKlasseAsync(db, s.Id, von)).Klasse;
            var (frueh, spaet) = await GrenzenAsync(db, w, heute);
            if (von < frueh || bis > spaet)
                return (new KbErgebnis(400, frueh == spaet
                    ? $"Das Sekretariat trägt Meldungen nur für heute ({D(frueh)}) ein – frühere bzw. spätere Tage stellt der " +
                      "Admin unter Einstellungen → Sekretariat frei."
                    : $"Das Sekretariat trägt Meldungen vom {D(frueh)} bis zum {D(spaet)} ein (Einstellungen → Sekretariat)."), null);
        }
        else
        {
            var (darf, sl, kl) = await LeitungFuerAsync(db, u, dto.SchuelerId, von, jahre);
            if (sl == null) return (new KbErgebnis(404, "Schüler nicht gefunden."), null);
            if (!darf)
                return (new KbErgebnis(403, "Meldungen tragen Klassenleitung bzw. Stufenkoordination nur für ihre eigenen Schüler ein " +
                                            "– sonst das Sekretariat bzw. die Verwaltung."), null);
            s = sl;
            klasse = kl;
        }

        var vorhanden = await db.Meldungen.AsNoTracking()
            .Where(m => m.SchuelerId == s.Id && m.VonDatum <= bis && m.BisDatum >= von)
            .ToListAsync();
        if (vorhanden.Any(m => m.VonDatum == von && m.BisDatum == bis && m.VonStunde == dto.VonStunde && m.BisStunde == dto.BisStunde))
            return (new KbErgebnis(409, $"Für {s.Vorname} {s.Nachname} gibt es diese Meldung schon."), null);

        var neu = new Meldung
        {
            SchuelerId = s.Id, VonDatum = von, VonStunde = dto.VonStunde, BisDatum = bis, BisStunde = dto.BisStunde,
            Art = MeldungArt.Krankheit, Quelle = sek ? MeldungQuelle.Sekretariat : MeldungQuelle.Leitung,
            GemeldetVon = gemeldetVon, Weg = weg, ErfasstVon = u.Name, ErfasstAm = DateTime.UtcNow, IstPseudo = s.IstPseudo,
        };
        // Leitung trägt selbst ein: Sie kennt die Meldung schon.
        if (!sek)
        {
            neu.KenntnisVon = u.Name;
            neu.KenntnisAm = neu.ErfasstAm;
        }
        db.Meldungen.Add(neu);
        await db.SaveChangesAsync();

        int stunden = (await PlanStundenAsync(db, new[] { neu })).TryGetValue(neu.Id, out var st) ? st.Count : 0;
        string text = $"Eingetragen – {s.Vorname} {s.Nachname}" + (klasse != null ? $" ({klasse})" : "") +
                      $", {ZeitraumText(neu)} – betrifft {Stunden(stunden)}.";

        bool entschuldigt = false;
        if (sek && w.GiltAlsEntschuldigung)
        {
            if (GanzeTage(neu, await MaxStundeAsync(db)) is { } ganze)
            {
                var (evon, ebis) = ganze;
                var grund = await einst.GrundErfassenAsync(db) ? FehlGrund.Krankheit : FehlGrund.OhneAngabe;
                var (e, _) = await FehlzeitenService.EntschuldigungAnlegenAsync(db, u.Name, s, evon, ebis, grund,
                    HerkunftText(neu.GemeldetVon, neu.Weg, true));
                neu.EntschuldigungId = e.Id;
                neu.EntschuldigungAutomatisch = true;
                await db.SaveChangesAsync();
                entschuldigt = true;
                text += evon == ebis ? $" Als Entschuldigung eingetragen ({D(evon)})." : $" Als Entschuldigung eingetragen ({D(evon)} – {D(ebis)}).";
            }
            else
            {
                text += " Keine Entschuldigung: Die Meldung umfasst keinen ganzen Tag – das entscheidet die Klassenleitung bzw. " +
                        "Stufenkoordination.";
            }
        }
        if (vorhanden.Count > 0) text += " Hinweis: Für diesen Zeitraum gab es schon eine Meldung.";
        return (new KbErgebnis(200, Meldung: text), new MeldungAntwortDto(neu.Id, text, stunden, entschuldigt));
    }

    // =================================================================
    //  Rücknahme, gesehen, als Entschuldigung übernehmen
    // =================================================================

    /// <summary>Rücknahme = Löschen (354). Eine automatisch entstandene Entschuldigung geht mit (350).</summary>
    public static async Task<KbErgebnis> ZuruecknehmenAsync(AppDbContext db, Schuleinstellungen einst, KbNutzer u, int id)
    {
        bool sek = IstSekretariat(u);
        if (sek && !(await einst.SekretariatAsync(db)).An) return new KbErgebnis(403, AusText);
        var m = await db.Meldungen.FirstOrDefaultAsync(x => x.Id == id);
        if (m == null) return new KbErgebnis(404, "Meldung nicht gefunden.");
        var jahre = await SchuljahrRechte.JahreAsync(db, m.VonDatum, m.BisDatum);
        if (await SchuljahrRechte.SchreibsperreAsync(db, jahre) is KbErgebnis gesperrt) return gesperrt;
        if (sek)
        {
            if (!EigeneVonHeute(u, m))
                return new KbErgebnis(403, "Das Sekretariat nimmt nur eigene Meldungen vom selben Tag zurück – sonst die " +
                                           "Klassenleitung bzw. Stufenkoordination.");
        }
        else if (!(await LeitungFuerAsync(db, u, m.SchuelerId, m.VonDatum, jahre)).Darf)
        {
            return new KbErgebnis(403, "Meldungen nehmen Klassenleitung bzw. Stufenkoordination nur für ihre eigenen Schüler zurück.");
        }

        await using var tx = await db.Database.BeginTransactionAsync();
        bool mitEntschuldigung = false;
        if (m.EntschuldigungAutomatisch && m.EntschuldigungId is int eid)
        {
            var e = await db.Entschuldigungen.FirstOrDefaultAsync(x => x.Id == eid);
            if (e != null)
            {
                await FehlzeitenService.EntschuldigungEntfernenAsync(db, u.Name, e, await einst.GrundErfassenAsync(db),
                    "mit der Meldung zurückgenommen");
                mitEntschuldigung = true;
            }
        }
        db.Meldungen.Remove(m);
        db.KlassenbuchProtokolle.Add(new KlassenbuchProtokoll
        {
            Zeit = DateTime.UtcNow, Akteur = u.Name, Art = "Meldung", SchuelerId = m.SchuelerId, IstPseudo = m.IstPseudo,
            Alt = $"Meldung {ZeitraumText(m)}", Neu = "zurückgenommen",
        });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return new KbErgebnis(200, Meldung: mitEntschuldigung
            ? "Meldung zurückgenommen – die Entschuldigung aus der Meldung ist gelöscht."
            : "Meldung zurückgenommen.");
    }

    /// <summary>„Gesehen“ (Klassenleitung, Stufenkoordination, Admin).</summary>
    public static async Task<KbErgebnis> GesehenAsync(AppDbContext db, KbNutzer u, int id)
    {
        var m = await db.Meldungen.FirstOrDefaultAsync(x => x.Id == id);
        if (m == null) return new KbErgebnis(404, "Meldung nicht gefunden.");
        var jahre = await SchuljahrRechte.JahreAsync(db, m.VonDatum, m.BisDatum);
        if (await SchuljahrRechte.SchreibsperreAsync(db, jahre) is KbErgebnis gesperrt) return gesperrt;
        if (!(await LeitungFuerAsync(db, u, m.SchuelerId, m.VonDatum, jahre)).Darf)
            return new KbErgebnis(403, "Meldungen sehen nur die Klassenleitung bzw. Stufenkoordination und die Verwaltung.");
        if (m.KenntnisAm == null)
        {
            m.KenntnisVon = u.Name;
            m.KenntnisAm = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }
        return new KbErgebnis(200, Meldung: "Als gesehen markiert.");
    }

    /// <summary>„Als Entschuldigung übernehmen…“: Entschuldigung über die Tage der Meldung (Grund Krankheit bzw. „ohne Angabe“).</summary>
    public static async Task<KbErgebnis> UebernehmenAsync(AppDbContext db, Schuleinstellungen einst, KbNutzer u, int id)
    {
        bool sek = IstSekretariat(u);
        if (sek)
        {
            var w = await einst.SekretariatAsync(db);
            if (!w.An) return new KbErgebnis(403, AusText);
            if (!w.GiltAlsEntschuldigung)
                return new KbErgebnis(403, "Als Entschuldigung übernimmt das Sekretariat nur, wenn seine Meldungen als Entschuldigung " +
                                           "gelten (Einstellungen → Sekretariat) – sonst die Klassenleitung bzw. Stufenkoordination.");
        }
        var m = await db.Meldungen.FirstOrDefaultAsync(x => x.Id == id);
        if (m == null) return new KbErgebnis(404, "Meldung nicht gefunden.");
        var jahre = await SchuljahrRechte.JahreAsync(db, m.VonDatum, m.BisDatum);
        if (await SchuljahrRechte.SchreibsperreAsync(db, jahre) is KbErgebnis gesperrt) return gesperrt;
        Schueler? s;
        if (sek)
        {
            if (!EigeneVonHeute(u, m))
                return new KbErgebnis(403, "Das Sekretariat übernimmt nur eigene Meldungen vom selben Tag.");
            s = await db.Schueler.AsNoTracking().FirstOrDefaultAsync(x => x.Id == m.SchuelerId);
        }
        else
        {
            var (darf, sl, _) = await LeitungFuerAsync(db, u, m.SchuelerId, m.VonDatum, jahre);
            if (!darf)
                return new KbErgebnis(403, "Als Entschuldigung übernehmen nur die Klassenleitung bzw. Stufenkoordination und die Verwaltung.");
            s = sl;
        }
        if (s == null) return new KbErgebnis(404, "Schüler nicht gefunden.");
        if (m.EntschuldigungId != null) return new KbErgebnis(409, "Diese Meldung ist schon als Entschuldigung eingetragen.");

        var grund = await einst.GrundErfassenAsync(db) ? FehlGrund.Krankheit : FehlGrund.OhneAngabe;
        var (e, anzahl) = await FehlzeitenService.EntschuldigungAnlegenAsync(db, u.Name, s, m.VonDatum, m.BisDatum, grund,
            HerkunftText(m.GemeldetVon, m.Weg, false));
        m.EntschuldigungId = e.Id;
        m.EntschuldigungAutomatisch = false;
        if (m.KenntnisAm == null && !sek)
        {
            m.KenntnisVon = u.Name;
            m.KenntnisAm = DateTime.UtcNow;
        }
        await db.SaveChangesAsync();
        string zeitraum = m.VonDatum == m.BisDatum ? D(m.VonDatum) : $"{D(m.VonDatum)} – {D(m.BisDatum)}";
        return new KbErgebnis(200, Meldung: $"Als Entschuldigung eingetragen ({zeitraum}) – {Stunden(anzahl)} entschuldigt.");
    }

    // =================================================================
    //  Listen
    // =================================================================

    private static string StatusText(Meldung m)
        => m.EntschuldigungId != null ? "entschuldigt" : m.KenntnisAm != null ? "gesehen" : "neu";

    private static MeldungDto Dto(Meldung m, (string Vorname, string Nachname) name, string? klasse, bool mitArt,
        (int Stunden, int Fehlt, int Anwesend)? abgleich, bool zurueck, bool uebernehmen, bool gesehen)
        => new(m.Id, m.SchuelerId, name.Vorname, name.Nachname, klasse, m.VonDatum, m.VonStunde, m.BisDatum, m.BisStunde,
            ZeitraumText(m), mitArt ? "Krankheit" : null, m.Quelle.ToString(), m.GemeldetVon.ToString(), m.Weg.ToString(),
            KurzText(m.GemeldetVon, m.Weg), m.ErfasstVon, m.ErfasstAm, StatusText(m), m.EntschuldigungId,
            m.EntschuldigungAutomatisch, m.KenntnisVon, m.KenntnisAm, abgleich?.Stunden, abgleich?.Fehlt, abgleich?.Anwesend,
            zurueck, uebernehmen && m.EntschuldigungId == null, gesehen && m.KenntnisAm == null && m.EntschuldigungId == null);

    private static async Task<Dictionary<int, (string Vorname, string Nachname)>> NamenAsync(AppDbContext db, IEnumerable<int> ids)
    {
        var liste = ids.Distinct().ToList();
        if (liste.Count == 0) return new Dictionary<int, (string Vorname, string Nachname)>();
        return (await db.Schueler.AsNoTracking().Where(s => liste.Contains(s.Id))
                .Select(s => new { s.Id, s.Vorname, s.Nachname }).ToListAsync())
            .ToDictionary(s => s.Id, s => (s.Vorname, s.Nachname));
    }

    /// <summary>
    /// Liste „Meldungen“ einer Klasse bzw. Stufe im Zeitraum (Rechte prüft der Controller): wer im Zeitraum zur Klasse gehörte,
    /// mit den Meldungen aus der Zeit der Zugehörigkeit; neu oben, dann die neuesten. Mit Abgleich und den Schülern von heute.
    /// </summary>
    public static async Task<MeldungListeDto> KlasseAsync(AppDbContext db, string klasse, DateOnly von, DateOnly bis)
    {
        string k = klasse.Trim().ToUpperInvariant();
        var (zeiten, istStufe) = await FehlzeitenService.KlassenZeitenAsync(db, k, von, bis);
        var ids = zeiten.Keys.ToList();
        var meldungen = ids.Count == 0 ? new List<Meldung>()
            : (await db.Meldungen.AsNoTracking()
                    .Where(m => ids.Contains(m.SchuelerId) && m.BisDatum >= von && m.VonDatum <= bis)
                    .ToListAsync())
                .Where(m => zeiten[m.SchuelerId].Any(z => (z.Von == null || z.Von <= m.BisDatum) && (z.Bis == null || z.Bis >= m.VonDatum)))
                .ToList();

        var stunden = await PlanStundenAsync(db, meldungen);
        var abgleich = await AbgleichAsync(db, meldungen, stunden);
        var heute = KlassenbuchService.Heute();
        var (heuteIds, _) = await FehlzeitenService.KlassenSchuelerAsync(db, k, heute, heute);
        var namen = await NamenAsync(db, meldungen.Select(m => m.SchuelerId).Concat(heuteIds));

        var liste = meldungen
            .Select(m => Dto(m, namen.TryGetValue(m.SchuelerId, out var n) ? n : ("", $"Schüler {m.SchuelerId}"), k, true,
                (stunden.TryGetValue(m.Id, out var sl) ? sl.Count : 0,
                 abgleich.TryGetValue(m.Id, out var a) ? a.Fehlt : 0, abgleich.TryGetValue(m.Id, out var a2) ? a2.Anwesend : 0),
                true, true, true))
            .OrderBy(d => d.Status == "neu" ? 0 : 1)
            .ThenByDescending(d => d.VonDatum)
            .ThenByDescending(d => d.ErfasstAm)
            .ToList();
        var schueler = heuteIds
            .Where(namen.ContainsKey)
            .Select(i => new MeldungTrefferDto(i, namen[i].Vorname, namen[i].Nachname, k))
            .OrderBy(t => t.Nachname, KlassenbuchService.NamenCmp).ThenBy(t => t.Vorname, KlassenbuchService.NamenCmp).ThenBy(t => t.Id)
            .ToList();
        return new MeldungListeDto(istStufe ? $"Stufe {k}" : $"Klasse {k}", von, bis, liste, liste.Count(d => d.Status == "neu"), schueler);
    }

    /// <summary>„Heute eingetragen“ (echte Uhr): Sekretariat nur eigene, Admin alle. Ohne Abgleich; Art nur für den Admin.</summary>
    public static async Task<MeldungHeuteDto> HeuteAsync(AppDbContext db, Schuleinstellungen einst, KbNutzer u)
    {
        bool sek = IstSekretariat(u);
        var tag = Ortszeit.Heute;
        DateTime ab = Ortszeit.TagesbeginnUtc(tag), bis = Ortszeit.TagesbeginnUtc(tag.AddDays(1));
        var q = db.Meldungen.AsNoTracking().Where(m => m.ErfasstAm >= ab && m.ErfasstAm < bis);
        if (sek)
        {
            string name = u.Name.ToLower();
            q = q.Where(m => m.ErfasstVon.ToLower() == name);
        }
        var meldungen = await q.OrderByDescending(m => m.ErfasstAm).ThenByDescending(m => m.Id).ToListAsync();
        bool uebernehmen = !sek || (await einst.SekretariatAsync(db)).GiltAlsEntschuldigung;
        var namen = await NamenAsync(db, meldungen.Select(m => m.SchuelerId));
        var klassen = await KlassenbuchService.KlassenAsync(db, meldungen.Select(m => m.SchuelerId).Distinct().ToList(),
            await JahrVonHeuteAsync(db, einst));
        return new MeldungHeuteDto(tag, meldungen
            .Select(m => Dto(m, namen.TryGetValue(m.SchuelerId, out var n) ? n : ("", $"Schüler {m.SchuelerId}"),
                klassen.TryGetValue(m.SchuelerId, out var k) ? k : null, !sek, null,
                !sek || EigeneVonHeute(u, m), uebernehmen && (!sek || EigeneVonHeute(u, m)), !sek))
            .ToList());
    }

    /// <summary>Klassen der Schüler einer Liste (Leseprotokoll, Spalte „Gruppe“).</summary>
    public static IEnumerable<string?> Klassen(IEnumerable<MeldungDto> liste) => liste.Select(m => m.Klasse);

    // =================================================================
    //  P7b-2 (153, 350): Krankmeldung in der App (Eltern, volljährige Schüler)
    // =================================================================

    /// <summary>Die Liste der App zeigt Meldungen, die höchstens so viele Tage zurückliegen (und alle künftigen).</summary>
    public const int AppListeTage = 30;

    /// <summary>Grenzen der App: ab heute bis „Krankmeldung im Voraus“ Schultage.</summary>
    internal static Task<(DateOnly Frueh, DateOnly Spaet)> AppGrenzenAsync(AppDbContext db, ElternWerte w, DateOnly heute)
        => GrenzenAsync(db, new SekretariatWerte(true, 0, w.ImVoraus, false), heute);

    /// <summary>Weg einer Meldung in der Sicht der App (ohne Konten der Schule).</summary>
    private static string AppWeg(Meldung m) => m.Quelle switch
    {
        MeldungQuelle.Eltern => "App (Eltern)",
        MeldungQuelle.Schueler => "App (selbst)",
        MeldungQuelle.Sekretariat => $"Sekretariat ({KurzText(m.GemeldetVon, m.Weg)})",
        _ => $"Schule ({KurzText(m.GemeldetVon, m.Weg)})",
    };

    /// <summary>Eigene Meldung dieses Kontos (gleiche Quelle, gleicher Benutzername)?</summary>
    private static bool AppEigene(Meldung m, string konto, MeldungQuelle quelle)
        => m.Quelle == quelle && string.Equals(m.ErfasstVon, konto, StringComparison.OrdinalIgnoreCase);

    /// <summary>Eigene Meldung vom selben Tag (echte Uhr) – darf zurückgenommen werden.</summary>
    private static bool AppZuruecknehmbar(Meldung m, string konto, MeldungQuelle quelle)
        => AppEigene(m, konto, quelle) && Ortszeit.TagAusUtc(m.ErfasstAm) == Ortszeit.Heute;

    /// <summary>
    /// Grenzen und Meldungen eines Kindes für die App (GET api/eltern/kind/{id}/meldungen bzw. api/meldungen/ich). Rechte prüft
    /// der Aufrufer. <paramref name="sie"/>: Texte für Eltern („Sie“), sonst für das Kind („du“).
    /// </summary>
    public static async Task<MeldungAppListeDto> AppListeAsync(AppDbContext db, ElternWerte w, Schueler s, string konto,
        MeldungQuelle quelle, bool sie)
    {
        var heute = KlassenbuchService.Heute();
        var (frueh, spaet) = await AppGrenzenAsync(db, w, heute);
        var grenze = heute.AddDays(-AppListeTage);
        var meldungen = await db.Meldungen.AsNoTracking()
            .Where(m => m.SchuelerId == s.Id && m.BisDatum >= grenze)
            .ToListAsync();
        var liste = meldungen
            .OrderByDescending(m => m.VonDatum).ThenByDescending(m => m.ErfasstAm).ThenByDescending(m => m.Id)
            .Select(m => new MeldungAppDto(m.Id, m.VonDatum, m.VonStunde, m.BisDatum, m.BisStunde, ZeitraumText(m), AppWeg(m),
                AppEigene(m, konto, quelle), StatusText(m) == "neu" ? "eingegangen" : StatusText(m), m.ErfasstAm,
                AppZuruecknehmbar(m, konto, quelle)))
            .ToList();
        string bis = spaet == frueh ? $"nur für heute ({D(frueh)})" : $"vom {D(frueh)} bis zum {D(spaet)}";
        string regel = sie
            ? $"Krankmeldungen sind {bis} möglich. Die Meldung benachrichtigt die Klassenleitung bzw. Stufenkoordination" +
              (w.GiltAlsEntschuldigung
                  ? " und gilt für ganze Tage zugleich als Entschuldigung."
                  : " – die Entschuldigung reichen Sie wie bisher ein.")
            : $"Krankmeldungen sind {bis} möglich. Die Meldung benachrichtigt deine Stufenkoordination bzw. Klassenleitung" +
              (w.GiltAlsEntschuldigung
                  ? " und gilt für ganze Tage zugleich als Entschuldigung."
                  : " – die Entschuldigung reichst du wie bisher ein.");
        return new MeldungAppListeDto(heute, frueh, spaet, await MaxStundeAsync(db), w.GiltAlsEntschuldigung, regel, liste);
    }

    /// <summary>
    /// Krankmeldung in der App eintragen (Rechte und Bereich prüft der Aufrufer). Ab heute bis „im Voraus“, ganzer Tag bzw. ab
    /// einer Stunde am ersten Tag; Quelle Eltern bzw. Schueler, Weg App; „gilt als Entschuldigung“ nur ganze Tage (350).
    /// </summary>
    public static async Task<(KbErgebnis Ergebnis, MeldungAntwortDto? Antwort)> EintragenAppAsync(AppDbContext db,
        Schuleinstellungen einst, ElternWerte w, string konto, MeldungQuelle quelle, Schueler s, MeldungAppNeuDto? dto, bool sie)
    {
        if (dto == null || dto.VonDatum == default)
            return (new KbErgebnis(400, sie ? "Bitte angeben, ab wann Ihr Kind fehlt." : "Bitte angeben, ab wann du fehlst."), null);
        var von = dto.VonDatum;
        var bis = dto.BisDatum == default ? von : dto.BisDatum;
        if (bis < von) return (new KbErgebnis(400, "„Bis“ liegt vor „ab“."), null);
        if (dto.VonStunde is int v0 && (v0 < 1 || v0 > HoechsteStunde))
            return (new KbErgebnis(400, $"Die Stunde muss zwischen 1 und {HoechsteStunde} liegen."), null);
        var heute = KlassenbuchService.Heute();
        var (frueh, spaet) = await AppGrenzenAsync(db, w, heute);
        if (von < frueh) return (new KbErgebnis(400, $"Eine Krankmeldung beginnt frühestens heute ({D(frueh)})."), null);
        if (bis > spaet)
            return (new KbErgebnis(400, spaet == frueh
                ? $"Eine Krankmeldung ist nur für heute ({D(frueh)}) möglich."
                : $"Höchstens bis zum {D(spaet)} – bei längerer Krankheit später eine neue Meldung schicken."), null);
        var jahre = await SchuljahrRechte.JahreAsync(db, von, bis);
        if (await SchuljahrRechte.SchreibsperreAsync(db, jahre) is KbErgebnis gesperrt) return (gesperrt, null);

        var vonStunde = dto.VonStunde is int vs && vs > 1 ? vs : (int?)null;
        var vorhanden = await db.Meldungen.AsNoTracking()
            .Where(m => m.SchuelerId == s.Id && m.VonDatum <= bis && m.BisDatum >= von)
            .ToListAsync();
        if (vorhanden.Any(m => m.VonDatum == von && m.BisDatum == bis && m.VonStunde == vonStunde && m.BisStunde == null))
            return (new KbErgebnis(409, $"Für {s.Vorname} gibt es diese Meldung schon."), null);

        var klasse = (await FehlzeitenService.SchuelerMitKlasseAsync(db, s.Id, von)).Klasse;
        var neu = new Meldung
        {
            SchuelerId = s.Id, VonDatum = von, VonStunde = vonStunde, BisDatum = bis, BisStunde = null,
            Art = MeldungArt.Krankheit, Quelle = quelle,
            GemeldetVon = quelle == MeldungQuelle.Eltern ? MeldungVon.Eltern : MeldungVon.SchuelerSelbst,
            Weg = MeldungWeg.App, ErfasstVon = konto, ErfasstAm = DateTime.UtcNow, IstPseudo = s.IstPseudo,
        };
        db.Meldungen.Add(neu);
        await db.SaveChangesAsync();

        // ZeitraumText endet immer mit einem Punkt („03.12.“ bzw. „Std.“) – kein zweiter (Klicktest P7b-2).
        string text = $"Krankmeldung gesendet – {s.Vorname}" + (klasse != null ? $" ({klasse})" : "") + $", {ZeitraumText(neu)}";
        bool entschuldigt = false;
        if (w.GiltAlsEntschuldigung)
        {
            if (GanzeTage(neu, await MaxStundeAsync(db)) is { } ganze)
            {
                var (evon, ebis) = ganze;
                var grund = await einst.GrundErfassenAsync(db) ? FehlGrund.Krankheit : FehlGrund.OhneAngabe;
                var (e, _) = await FehlzeitenService.EntschuldigungAnlegenAsync(db, konto, s, evon, ebis, grund,
                    HerkunftText(neu.GemeldetVon, neu.Weg, true));
                neu.EntschuldigungId = e.Id;
                neu.EntschuldigungAutomatisch = true;
                await db.SaveChangesAsync();
                entschuldigt = true;
                text += evon == ebis ? $" Sie gilt zugleich als Entschuldigung ({D(evon)})."
                                     : $" Sie gilt zugleich als Entschuldigung ({D(evon)} – {D(ebis)}).";
            }
            else
            {
                text += " Der erste Tag ist kein ganzer Tag – darüber entscheidet die Klassenleitung bzw. Stufenkoordination.";
            }
        }
        if (vorhanden.Count > 0) text += " Für diesen Zeitraum gab es schon eine Meldung.";
        return (new KbErgebnis(200, Meldung: text), new MeldungAntwortDto(neu.Id, text, 0, entschuldigt));
    }

    /// <summary>Rücknahme in der App: nur die eigene Meldung dieses Kindes am selben Tag (echte Uhr); 354, 350.</summary>
    public static async Task<KbErgebnis> ZuruecknehmenAppAsync(AppDbContext db, Schuleinstellungen einst, string konto,
        MeldungQuelle quelle, int schuelerId, int id)
    {
        var m = await db.Meldungen.FirstOrDefaultAsync(x => x.Id == id && x.SchuelerId == schuelerId);
        if (m == null) return new KbErgebnis(404, "Meldung nicht gefunden.");
        if (!AppEigene(m, konto, quelle))
            return new KbErgebnis(403, "Zurücknehmen lässt sich nur eine Meldung, die mit diesem Konto geschickt wurde.");
        if (!AppZuruecknehmbar(m, konto, quelle))
            return new KbErgebnis(403, "Zurücknehmen geht nur am Tag der Meldung – bitte sonst die Schule informieren.");
        var jahre = await SchuljahrRechte.JahreAsync(db, m.VonDatum, m.BisDatum);
        if (await SchuljahrRechte.SchreibsperreAsync(db, jahre) is KbErgebnis gesperrt) return gesperrt;

        await using var tx = await db.Database.BeginTransactionAsync();
        bool mitEntschuldigung = false;
        if (m.EntschuldigungAutomatisch && m.EntschuldigungId is int eid)
        {
            var e = await db.Entschuldigungen.FirstOrDefaultAsync(x => x.Id == eid);
            if (e != null)
            {
                await FehlzeitenService.EntschuldigungEntfernenAsync(db, konto, e, await einst.GrundErfassenAsync(db),
                    "mit der Meldung zurückgenommen");
                mitEntschuldigung = true;
            }
        }
        db.Meldungen.Remove(m);
        db.KlassenbuchProtokolle.Add(new KlassenbuchProtokoll
        {
            Zeit = DateTime.UtcNow, Akteur = konto, Art = "Meldung", SchuelerId = m.SchuelerId, IstPseudo = m.IstPseudo,
            Alt = $"Meldung {ZeitraumText(m)}", Neu = "zurückgenommen",
        });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return new KbErgebnis(200, Meldung: mitEntschuldigung
            ? "Meldung zurückgenommen – die Entschuldigung aus der Meldung ist gelöscht."
            : "Meldung zurückgenommen.");
    }
}
