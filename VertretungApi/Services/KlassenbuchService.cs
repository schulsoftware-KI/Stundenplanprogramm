using System.Globalization;
using Microsoft.EntityFrameworkCore;
using VertretungApi.Data;
using VertretungApi.Dtos;
using VertretungApi.Model;

namespace VertretungApi.Services;

// =====================================================================
//  Klassenbuch (Phase 3.1): Stundenblatt, Anwesenheit, Änderungshistorie,
//  Gruppenlisten.
//
//  Lektion = effektive Stunde eines Tages (WochenplanService.TagAsync),
//  Schlüssel (Datum, Stunde, GrundUNr, GrundLehrer). Teilnehmer je Quelle:
//    Klasse ohne Schülergruppe -> alle Schüler der Klasse,
//    Klasse mit Schülergruppe  -> Mitglieder der zusammengestellten Gruppe
//                                 (sonst „offen": erst zusammenstellen),
//    Kurs                      -> Mitglieder des Kurses,
//    Sonstige (ohne Klassen)   -> keine Schüler, kein Klassenbuch.
//  Schüler einer Klasse, die an dem Tag klassenbezogen frei hat (z. B.
//  Klassenfahrt), stehen nicht in der Liste.
//
//  Rechte (Entscheidungen 01.11.2026):
//    Lesen und Schreiben: haltende Lehrkraft (auch Vertretung/EVA/Verlegung),
//    ursprüngliche Lehrkraft, Klassenleitung/Stufenkoordination (zuständig
//    für eine Klasse/Stufe der Stunde), Admin. Keine Erfassung für künftige
//    Tage. Keine Änderungsfrist; jede Änderung landet in der Historie.
//    Gruppen zusammenstellen: Lehrkräfte der Gruppe laut Grundplan + Admin;
//    ansehen zusätzlich Klassenleitung/Stufenkoordination der Pool-Klassen.
//
//  Festgelegt (Nachtrag 3.2, Nutzer 02.11.2026): Eine Fehlstunde/Verspätung,
//  die Klassenleitung/Stufenkoordination/Admin EINZELN bewertet haben, kann
//  nur noch von ihnen geändert werden – auch nicht über die Anwesenheit
//  (z. B. auf „anwesend"). Über einen Entschuldigungs-Zeitraum entschuldigte
//  Stunden bleiben für die Lehrkraft änderbar.
//
//  Doppelstunde (Nachtrag 3.1, Nutzer 02.11.2026): Folgt direkt dieselbe
//  Stunde (gleiche UNr + Lehrkraft laut Grundplan), kann die Erfassung der
//  1. Stunde beim Speichern in die 2. übernommen werden – „verspätet" wird
//  dort zu „anwesend"; eine schon erfasste 2. Stunde wird nie überschrieben.
//
//  Phase 3.3 (Thema/Hausaufgabe, Nutzer 03.11.2026): Das Stundenblatt trägt
//  Thema und Hausaufgabe (Services/UnterrichtInhaltService.cs) und speichert
//  sie zusammen mit der Anwesenheit (eine Version). Eine Lektion kann jetzt
//  auch ohne Anwesenheit existieren (nur Thema, z. B. bei offener Gruppe) –
//  „erfasst" heißt deshalb immer ErfasstAm != null. Doppelstunde: das Thema
//  wird mit übernommen, wenn dort noch keins steht; die Hausaufgabe nicht.
//
//  Phase 3.4 (Klassenbucheinträge): eigene Speicherung, eigener Dienst
//  (Services/KlassenbuchEintragService.cs). Die Änderungshistorie der Stunde
//  zeigt auch die Einträge – nur, was die Person lesen darf.
//
//  Phase 5.2b-1 (Entscheidungen 79/81/165): Teilnehmer nach den Zugehörigkeiten, die
//  am Tag der Stunde gelten (Services/Gueltigkeit.cs). Wer eine Anwesenheit hat, bleibt
//  sichtbar („gehört nicht mehr zur Liste“). Kommt die Liste einer Sek-I-Gruppe ab
//  SchildAb aus SchILD, ist sie ab dann im Gruppeneditor nur lesbar; die Liste der
//  Fachlehrkraft bleibt ohne Datum (Entscheidung C) – Entfernen löscht wie bisher.
//
//  P7a (348, 353): Jede Zeile des Stundenblatts trägt „Gemeldet“, wenn eine Fehlmeldung die Stunde betrifft
//  („abgemeldet (Eltern, telefonisch)“ – ohne Art). Die Anwesenheit ändert eine Meldung nie; die App belegt nur vor.
// =====================================================================

/// <summary>
/// Angemeldete Person (aus der Datenbank, nicht nur aus dem Token). P5a (219, 242): <see cref="ZustaendigSchuljahr"/> =
/// Schuljahr, für das die Zuständigkeit gilt (null = ohne Einschränkung, z. B. die Admin-Sicht beim Zählen).
/// </summary>
public sealed record KbNutzer(string Name, BenutzerRolle Rolle, string? Kuerzel, IReadOnlyList<string> Zustaendig,
    string? ZustaendigSchuljahr = null)
{
    public bool IstAdmin => Rolle == BenutzerRolle.Admin;
    public bool IstKlassenleitungOderKoordination =>
        Rolle is BenutzerRolle.Klassenlehrer or BenutzerRolle.Stufenkoordination;

    /// <summary>
    /// P5a (219, 242): dieselbe Person für Daten der Schuljahre <paramref name="jahre"/> – die Zuständigkeit bleibt nur, wenn
    /// alle diese Schuljahre ihr Schuljahr sind; sonst ohne Zuständigkeit (Lehrkraft der Stunde bzw. Admin bleiben).
    /// </summary>
    public KbNutzer FuerSchuljahre(IReadOnlyCollection<string> jahre)
        => Zustaendig.Count == 0 || ZustaendigSchuljahr == null || jahre.Count == 0
           || jahre.All(j => string.Equals(j, ZustaendigSchuljahr, StringComparison.Ordinal))
            ? this
            : this with { Zustaendig = Array.Empty<string>() };

    /// <summary>P5a (219, 242): Zuständigkeit an einem Tag des Schuljahres <paramref name="sj"/> – nur im eigenen Schuljahr.</summary>
    public IReadOnlyList<string> ZustaendigIm(string sj)
        => ZustaendigSchuljahr == null || string.Equals(ZustaendigSchuljahr, sj, StringComparison.Ordinal)
            ? Zustaendig : Array.Empty<string>();
}

/// <summary>Sek-I-Gruppe laut Grundplan (Slots mit dieser Schülergruppe und Klassenangabe).</summary>
public sealed record GrundplanGruppe(
    string Schluessel, string Fach, string Schuljahr, IReadOnlyList<string> Klassen, IReadOnlyList<string> Lehrer);

/// <summary>Ergebnis einer schreibenden Aktion: 200 = gespeichert, sonst HTTP-Status + Text.</summary>
public sealed record KbErgebnis(int Status, string? Fehler = null, bool Konflikt = false, string? Meldung = null)
{
    public static readonly KbErgebnis Ok = new(200);
}

public static class KlassenbuchService
{
    private static readonly StringComparer Cmp = StringComparer.OrdinalIgnoreCase;
    internal static readonly StringComparer NamenCmp = DeutscheSortierung();

    /// <summary>Namen deutsch sortieren (Ö bei O); ohne Sprachdaten auf dem Server ordinal.</summary>
    private static StringComparer DeutscheSortierung()
    {
        try { return StringComparer.Create(CultureInfo.GetCultureInfo("de-DE"), CompareOptions.IgnoreCase); }
        catch (CultureNotFoundException) { return StringComparer.OrdinalIgnoreCase; }
    }

    /// <summary>Höchstens so viele Minuten Verspätung.</summary>
    public const int MaxMinuten = 240;

    internal sealed record Teilnehmer(int Id, string Vorname, string Nachname, string? Klasse, bool IstPseudo);

    /// <summary>„Heute“ der API – seit P4a mit Testdatum (Entwicklung:Heute, Entscheidung 221).</summary>
    public static DateOnly Heute() => Helpers.Testdatum.Heute();

    /// <summary>
    /// Person aus dem Konto. P5a (219): Zuständigkeit ohne Schuljahr (ältere Konten) gilt für das aktuelle Schuljahr.
    /// </summary>
    public static KbNutzer NutzerAus(Benutzer b, string aktuellesSchuljahr)
    {
        var zustaendig = KontenService.Zustaendigkeiten(b.Zustaendig);
        string? sj = zustaendig.Count == 0 ? null
            : string.IsNullOrWhiteSpace(b.ZustaendigSchuljahr) ? aktuellesSchuljahr : b.ZustaendigSchuljahr.Trim();
        return new KbNutzer(
            b.Benutzername, b.Rolle,
            string.IsNullOrWhiteSpace(b.LehrerKuerzel) ? null : b.LehrerKuerzel.Trim(),
            zustaendig, sj);
    }

    // =================================================================
    //  Rechte
    // =================================================================

    public static bool DarfStunde(KbNutzer u, PlanStunde st)
    {
        if (u.IstAdmin) return true;
        if (u.Kuerzel != null &&
            (Gleich(u.Kuerzel, st.Lehrer) || Gleich(u.Kuerzel, st.GrundLehrer) || Gleich(u.Kuerzel, st.OriginalLehrer)))
            return true;
        return u.IstKlassenleitungOderKoordination && ZustaendigFuer(u.Zustaendig, st.Klassen);
    }

    /// <summary>
    /// Zuständigkeit „05A" passt zur Klasse 05A, „Q1" zur Stufe Q1; eine Jahrgangsangabe „05"
    /// (z. B. Erprobungsstufe) passt zu allen Klassen 05….
    /// </summary>
    public static bool ZustaendigFuer(IReadOnlyList<string> zustaendig, IEnumerable<string> klassen)
        => klassen.Any(k => zustaendig.Any(z =>
            Gleich(z, k) ||
            (z.Length == 2 && char.IsDigit(z[0]) && char.IsDigit(z[1]) &&
             k.Trim().StartsWith(z, StringComparison.OrdinalIgnoreCase))));

    public static bool IstGruppenLehrer(KbNutzer u, GrundplanGruppe g)
        => u.IstAdmin || (u.Kuerzel != null && g.Lehrer.Any(l => Gleich(l, u.Kuerzel)));

    public static bool DarfGruppeSehen(KbNutzer u, GrundplanGruppe g)
        => IstGruppenLehrer(u, g) || (u.IstKlassenleitungOderKoordination && ZustaendigFuer(u.Zustaendig, g.Klassen));

    // =================================================================
    //  Stunde
    // =================================================================

    /// <summary>Stunde eines Tages über den Schlüssel der Lektion.</summary>
    public static PlanStunde? FindeStunde(TagKontext tag, int stunde, int grundUNr, string grundLehrer)
    {
        var passend = tag.Stunden
            .Where(x => x.Stunde == stunde && x.GrundUNr == grundUNr && Gleich(x.GrundLehrer, grundLehrer))
            .ToList();
        return passend.FirstOrDefault(x => WochenplanService.KlassenbuchMoeglich(x.Art, x.Status, x.Quellen))
               ?? passend.FirstOrDefault();
    }

    /// <summary>null = die Stunde hat ein Klassenbuch; sonst der Grund, warum nicht.</summary>
    public static string? KeinKlassenbuchGrund(PlanStunde st)
    {
        if (!string.Equals(st.Art, "Unterricht", StringComparison.OrdinalIgnoreCase))
            return "Das ist kein Unterricht – dafür gibt es kein Klassenbuch.";
        switch (st.Status)
        {
            case "Entfall": return "Die Stunde entfällt – dafür gibt es kein Klassenbuch.";
            case "VerlegtWeg": return "Die Stunde wurde verlegt – das Klassenbuch steht bei der neuen Stunde.";
            case "Frei": return "Unterrichtsfrei – dafür gibt es kein Klassenbuch.";
        }
        if (!WochenplanService.KlassenbuchMoeglich(st.Art, st.Status, st.Quellen))
            return "Diese Gruppe hat keine Schülerliste und kein Klassenbuch.";
        return null;
    }

    /// <summary>
    /// Doppelstunde: die direkt folgende Stunde desselben Unterrichts (gleiche UNr und Lehrkraft
    /// laut Grundplan) – nur, wenn sie ein Klassenbuch hat (nicht entfallen, nicht verlegt).
    /// </summary>
    public static PlanStunde? Folgestunde(TagKontext tag, PlanStunde st)
    {
        if (st.GrundUNr <= 0) return null;
        var f = FindeStunde(tag, st.Stunde + 1, st.GrundUNr, st.GrundLehrer);
        return f != null && WochenplanService.KlassenbuchMoeglich(f.Art, f.Status, f.Quellen) ? f : null;
    }

    /// <summary>Stundenblatt: Kopf, Rechte, Erfassungsstand und Teilnehmer mit ihrem Status.</summary>
    public static async Task<KbStundeDto> StundenblattAsync(
        AppDbContext db, KbNutzer u, TagKontext tag, PlanStunde st, string? meldung = null)
    {
        var (liste, offen, hinweise) = await TeilnehmerAsync(db, u, tag, st);
        var lektion = await LektionQuery(db, tag.Datum, st).AsNoTracking()
            .Include(l => l.Anwesenheiten)
            .FirstOrDefaultAsync();
        var eintraege = lektion?.Anwesenheiten.ToDictionary(a => a.SchuelerId) ?? new Dictionary<int, Anwesenheit>();

        // P7a (348, 353): Fehlmeldungen für diese Stunde – „abgemeldet (Eltern, telefonisch)“, ohne Art (Gesundheitsdatum).
        // Die App belegt „fehlt“ vor, solange die Stunde nicht erfasst ist; gespeichert wird erst von der Lehrkraft.
        var gemeldet = await MeldungService.GemeldetAsync(db, liste.Select(t => t.Id).Concat(eintraege.Keys), tag.Datum, st.Stunde);

        var teilnehmer = new List<KbTeilnehmerDto>();
        var inListe = new HashSet<int>();
        foreach (var t in liste)
        {
            inListe.Add(t.Id);
            eintraege.TryGetValue(t.Id, out var a);
            bool fest = a != null && EinzelnFestgelegt(a);
            teilnehmer.Add(new KbTeilnehmerDto(t.Id, t.Vorname, t.Nachname, t.Klasse,
                (a?.Status ?? AnwesenheitStatus.Anwesend).ToString(), a?.Minuten, false,
                a == null ? null : BewertungText(a),
                fest, fest ? a!.BewertetVon : null,
                fest && !FehlzeitenService.IstLeitungFuer(u, t.Klasse, null),
                gemeldet.TryGetValue(t.Id, out var gm) ? gm : null));
        }

        // Einträge von Schülern, die nicht (mehr) zur Liste gehören (z. B. Gruppe geändert):
        // bleiben sichtbar und änderbar.
        var ausserhalb = eintraege.Keys.Where(id => !inListe.Contains(id)).ToList();
        if (ausserhalb.Count > 0)
        {
            var personen = await db.Schueler.AsNoTracking()
                .Where(s => ausserhalb.Contains(s.Id))
                .Select(s => new { s.Id, s.Vorname, s.Nachname, s.Stufe })
                .ToListAsync();
            var klassen = await KlassenAsync(db, ausserhalb, tag.Schuljahr, tag.Datum);
            foreach (var p in personen)
            {
                var a = eintraege[p.Id];
                string? kl = klassen.TryGetValue(p.Id, out var k) ? k : null;
                bool fest = EinzelnFestgelegt(a);
                teilnehmer.Add(new KbTeilnehmerDto(p.Id, p.Vorname, p.Nachname,
                    kl ?? p.Stufe, a.Status.ToString(), a.Minuten, true,
                    BewertungText(a),
                    fest, fest ? a.BewertetVon : null,
                    fest && !FehlzeitenService.IstLeitungFuer(u, kl, p.Stufe),
                    gemeldet.TryGetValue(p.Id, out var gmA) ? gmA : null));
            }
        }

        teilnehmer = teilnehmer
            .OrderBy(t => t.Nachname, NamenCmp).ThenBy(t => t.Vorname, NamenCmp).ThenBy(t => t.Id)
            .ToList();

        // P5a (215): abgeschlossenes Schuljahr – nur lesbar (auch für den Admin, der es als Einziger noch sieht).
        bool abgeschlossen = await SchuljahrRechte.IstAbgeschlossenAsync(db, tag.Schuljahr);
        string? sperre = null;
        if (abgeschlossen)
            sperre = SchuljahrRechte.NurLesenText(tag.Schuljahr);
        else if (tag.Datum > Heute())
            sperre = "Die Anwesenheit kann erst ab dem Tag der Stunde erfasst werden.";
        else if (offen.Count > 0)
            sperre = offen.Count == 1
                ? "Die Gruppe ist noch nicht zusammengestellt."
                : "Die Gruppen sind noch nicht zusammengestellt.";

        bool darfSchreiben = DarfStunde(u, st) && sperre == null;

        // Phase 3.3: Thema und Hausaufgabe (eigene Rechte: unterrichtende Lehrkraft, Admin).
        var inhalt = await UnterrichtInhaltService.InhaltAsync(db, u, tag, st, lektion);
        // P5a (215): nur lesbar – auch der Schalter „Hausaufgaben für Schüler sichtbar“ (Nachtrag P5a-b).
        if (abgeschlossen) inhalt = inhalt with { DarfSchreiben = false, Sperrgrund = sperre, DarfSichtbarkeit = false };

        // Doppelstunde: nur anbieten, wer auch die 2. Stunde schreiben darf.
        KbFolgeDto? folgeDto = null;
        var folge = darfSchreiben || inhalt.DarfSchreiben ? Folgestunde(tag, st) : null;
        if (folge != null && DarfStunde(u, folge))
        {
            var fl = await LektionQuery(db, tag.Datum, folge).AsNoTracking()
                .Select(l => new { l.ErfasstVon, l.ErfasstAm, HatThema = l.Thema != null })
                .FirstOrDefaultAsync();
            // Seit 3.3 kann eine Lektion ohne Anwesenheit existieren (nur Thema): erfasst = ErfasstAm.
            folgeDto = new KbFolgeDto(folge.Stunde, fl?.ErfasstAm != null, fl?.ErfasstVon, fl?.ErfasstAm, fl?.HatThema ?? false);
        }

        return new KbStundeDto(
            tag.Datum, st.Stunde, st.GrundUNr, st.GrundLehrer, st.UNr, st.Fach, st.Lehrer, st.OriginalLehrer,
            st.Raum, st.Status, st.Info, st.Klassen, st.Gruppen,
            darfSchreiben, sperre,
            lektion?.Version ?? 0, lektion?.ErfasstVon, lektion?.ErfasstAm, lektion?.GeaendertVon, lektion?.GeaendertAm,
            teilnehmer, offen, hinweise, folgeDto, inhalt, meldung);
    }

    /// <summary>
    /// Speichert das Stundenblatt: alle Abweichungen der Anwesenheit (wer nicht in <c>Eintraege</c>
    /// steht oder dort „Anwesend" hat, war anwesend) und – Phase 3.3 – Thema/Hausaufgabe.
    /// Die Version muss zum geladenen Stundenblatt passen – sonst hat inzwischen jemand anderes
    /// gespeichert (409, Konflikt).
    /// </summary>
    /// <param name="grundErfassen">P6b (236): Schalter „Grund der Entschuldigung erfassen“ – aus: Stunden, die ein
    /// Entschuldigungs-Zeitraum abdeckt, bekommen „ohne Angabe“ statt des Grundes des Zeitraums.</param>
    public static async Task<KbErgebnis> SpeichernAsync(
        AppDbContext db, KbNutzer u, TagKontext tag, PlanStunde st, KbSpeichernDto dto, bool grundErfassen = true)
    {
        // P5a (215): abgeschlossenes Schuljahr – nur lesbar (die 2. Stunde einer Doppelstunde liegt im selben Schuljahr).
        if (await SchuljahrRechte.SchreibsperreAsync(db, tag.Schuljahr) is KbErgebnis gesperrt) return gesperrt;
        if (tag.Datum > Heute())
            return new KbErgebnis(400, "Das Stundenblatt kann erst ab dem Tag der Stunde ausgefüllt werden.");

        bool mitAnwesenheit = dto.AnwesenheitErfassen;
        if (!mitAnwesenheit && dto.Inhalt == null)
            return new KbErgebnis(400, "Es gibt nichts zu speichern.");

        // Phase 3.3: Thema/Hausaufgabe prüfen (eigene Rechte, Entscheidung 22).
        UnterrichtInhaltService.InhaltNeu? inhalt = null;
        if (dto.Inhalt != null)
        {
            if (!UnterrichtInhaltService.DarfInhalt(u, st))
                return new KbErgebnis(403, "Thema und Hausaufgabe trägt die unterrichtende Lehrkraft ein.");
            var (geprueft, fehler) = await UnterrichtInhaltService.PruefenAsync(db, tag.Datum, st, dto.Inhalt);
            if (fehler != null) return new KbErgebnis(400, fehler);
            inhalt = geprueft;
        }

        var (liste, offen, _) = await TeilnehmerAsync(db, u, tag, st);
        if (mitAnwesenheit && offen.Count > 0)
            return new KbErgebnis(409, "Die Gruppe dieser Stunde ist noch nicht zusammengestellt.");

        // Neue Abweichungen lesen und prüfen.
        Dictionary<int, (AnwesenheitStatus Status, int? Minuten)>? neu = null;
        if (mitAnwesenheit)
        {
            neu = new Dictionary<int, (AnwesenheitStatus Status, int? Minuten)>();
            foreach (var e in dto.Eintraege ?? new List<KbEintragDto>())
            {
                if (!Enum.TryParse(e.Status?.Trim(), true, out AnwesenheitStatus status) || !Enum.IsDefined(status))
                    return new KbErgebnis(400, $"Unbekannter Status „{e.Status}“.");
                if (status == AnwesenheitStatus.Anwesend)
                {
                    neu.Remove(e.SchuelerId);
                    continue;
                }
                int? minuten = null;
                if (status == AnwesenheitStatus.Verspaetet)
                {
                    if (e.Minuten is not int m || m < 1 || m > MaxMinuten)
                        return new KbErgebnis(400, $"Bitte bei „verspätet“ die Minuten angeben (1–{MaxMinuten}).");
                    minuten = m;
                }
                neu[e.SchuelerId] = (status, minuten);
            }
        }

        var (ergebnis, _, _) = await SpeichereLektionAsync(db, u, tag, st, liste, neu, inhalt, dto.Version, null, grundErfassen);
        if (ergebnis.Status != 200 || !dto.FolgestundeUebernehmen) return ergebnis;

        // ---- Doppelstunde: Anwesenheit und Thema in die folgende Stunde übernehmen ----
        var folge = Folgestunde(tag, st);
        if (folge == null || !DarfStunde(u, folge))
            return ergebnis with { Meldung = "Gespeichert. Die folgende Stunde konnte nicht mit übernommen werden." };

        string? hinweis = null;
        var fListe = new List<Teilnehmer>();
        Dictionary<int, (AnwesenheitStatus Status, int? Minuten)>? fNeu = null;
        if (neu != null)
        {
            var (fl, fOffen, _) = await TeilnehmerAsync(db, u, tag, folge);
            fListe = fl;
            if (fOffen.Count > 0)
            {
                hinweis = $"Die Anwesenheit der {folge.Stunde}. Stunde wurde nicht erfasst (Gruppe noch nicht zusammengestellt).";
            }
            else
            {
                // „Verspätet" gilt nur für die 1. Stunde; die übrigen Status werden übernommen.
                var fIds = fListe.Select(t => t.Id).ToHashSet();
                fNeu = neu
                    .Where(kv => kv.Value.Status != AnwesenheitStatus.Verspaetet && fIds.Contains(kv.Key))
                    .ToDictionary(kv => kv.Key, kv => kv.Value);
            }
        }

        // Phase 3.3 (Entscheidung 21): das Thema – nicht die Hausaufgabe – und nur, wenn dort noch keins steht.
        UnterrichtInhaltService.InhaltNeu? fInhalt =
            inhalt?.Thema != null && UnterrichtInhaltService.DarfInhalt(u, folge)
                ? new UnterrichtInhaltService.InhaltNeu(inhalt.Thema, null, null, NurThemaWennLeer: true)
                : null;

        if (fNeu == null && fInhalt == null)
            return ergebnis with { Meldung = hinweis == null ? null : "Gespeichert. " + hinweis };

        // Ohne Versionsprüfung: Eine schon erfasste 2. Stunde bzw. ein vorhandenes Thema wird nie überschrieben.
        var (f, fAnw, fThema) = await SpeichereLektionAsync(
            db, u, tag, folge, fListe, fNeu, fInhalt, null, $"übernommen aus der {st.Stunde}. Stunde", grundErfassen);
        string meldung;
        if (f.Status != 200)
            meldung = $"Gespeichert. Die {folge.Stunde}. Stunde konnte nicht übernommen werden. {f.Fehler}";
        else if (fAnw && fThema)
            meldung = $"Anwesenheit und Thema für die {st.Stunde}. und {folge.Stunde}. Stunde gespeichert.";
        else if (fAnw)
            meldung = $"Anwesenheit für die {st.Stunde}. und {folge.Stunde}. Stunde gespeichert.";
        else if (fThema)
            meldung = $"Gespeichert – das Thema steht jetzt auch in der {folge.Stunde}. Stunde.";
        else
            meldung = $"Gespeichert. Die {folge.Stunde}. Stunde war schon erfasst und wurde nicht überschrieben.";
        if (hinweis != null) meldung += " " + hinweis;
        return ergebnis with { Meldung = meldung };
    }

    /// <summary>
    /// Speichert in einer Lektion (Transaktion, Historie, Versionsprüfung):
    /// <paramref name="neu"/> = Abweichungen der Anwesenheit (null: Anwesenheit bleibt),
    /// <paramref name="inhalt"/> = Thema/Hausaufgabe (null: bleiben).
    /// <paramref name="version"/> null = Übernahme in die 2. Stunde einer Doppelstunde: keine
    /// Versionsprüfung, aber eine schon erfasste Anwesenheit bzw. ein vorhandenes Thema bleibt.
    /// <paramref name="herkunft"/>: Vermerk in der Historie, z. B. „übernommen aus der 3. Stunde".
    /// Liefert außerdem, ob Anwesenheit bzw. Thema/Hausaufgabe tatsächlich geändert wurden.
    /// </summary>
    private static async Task<(KbErgebnis Ergebnis, bool Anwesenheit, bool Inhalt)> SpeichereLektionAsync(
        AppDbContext db, KbNutzer u, TagKontext tag, PlanStunde st, List<Teilnehmer> liste,
        Dictionary<int, (AnwesenheitStatus Status, int? Minuten)>? neu,
        UnterrichtInhaltService.InhaltNeu? inhalt, int? version, string? herkunft, bool grundErfassen)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            var lektion = await LektionQuery(db, tag.Datum, st).Include(l => l.Anwesenheiten).FirstOrDefaultAsync();
            int aktuell = lektion?.Version ?? 0;
            if (version is int erwartet)
            {
                if (erwartet != aktuell)
                {
                    string text = lektion != null && lektion.GeaendertVon != null
                        ? $"Das Stundenblatt wurde inzwischen von {lektion.GeaendertVon} gespeichert. Bitte neu laden."
                        : "Das Stundenblatt hat sich inzwischen geändert. Bitte neu laden.";
                    return (new KbErgebnis(409, text, true), false, false);
                }
            }
            else
            {
                // Doppelstunde: nie überschreiben.
                if (lektion?.ErfasstAm != null) neu = null;
                if (inhalt != null && inhalt.NurThemaWennLeer && !string.IsNullOrWhiteSpace(lektion?.Thema)) inhalt = null;
            }
            if (neu == null && inhalt == null)
            {
                await tx.CommitAsync();
                return (KbErgebnis.Ok, false, false);
            }

            if (neu != null)
            {
                var erlaubt = liste.Select(t => t.Id).ToHashSet();
                if (lektion != null) erlaubt.UnionWith(lektion.Anwesenheiten.Select(a => a.SchuelerId));
                if (neu.Keys.Any(id => !erlaubt.Contains(id)))
                    return (new KbErgebnis(400, "Mindestens eine Schülerin bzw. ein Schüler gehört nicht zu dieser Stunde."), false, false);

                // Nachtrag 3.2: einzeln festgelegte Fehlstunden ändert nur KL/SK/Admin.
                if (lektion != null)
                {
                    foreach (var f in lektion.Anwesenheiten.Where(EinzelnFestgelegt))
                    {
                        var (sNeuF, mNeuF) = neu.TryGetValue(f.SchuelerId, out var nf) ? nf : (AnwesenheitStatus.Anwesend, (int?)null);
                        if (sNeuF == f.Status && mNeuF == f.Minuten) continue;
                        if (await LeitungFuerSchuelerAsync(db, u, f.SchuelerId, liste)) continue;
                        var name = await db.Schueler.AsNoTracking().Where(x => x.Id == f.SchuelerId)
                            .Select(x => x.Vorname + " " + x.Nachname).FirstOrDefaultAsync();
                        return (new KbErgebnis(403,
                            $"Die Fehlstunde von {name ?? "einem Schüler"} wurde von {f.BewertetVon ?? "der Klassenleitung bzw. Stufenkoordination"} " +
                            "festgelegt. Ändern kann sie nur die Klassenleitung bzw. Stufenkoordination."), false, false);
                    }
                }
            }

            var jetzt = DateTime.UtcNow;
            // Ohne Teilnehmerliste (z. B. nur Thema bei offener Gruppe): Pseudodaten-Betrieb erkennen.
            bool pseudo = liste.Any(t => t.IstPseudo)
                          || (liste.Count == 0 && await db.Schueler.AsNoTracking().AnyAsync(s => s.IstPseudo));
            if (lektion == null)
            {
                // Nichts einzutragen (keine Anwesenheit, leeres Thema, keine Hausaufgabe): keine Lektion anlegen.
                if (neu == null && inhalt!.IstLeer)
                {
                    await tx.CommitAsync();
                    return (KbErgebnis.Ok, false, false);
                }
                lektion = new Lektion
                {
                    Datum = tag.Datum,
                    Stunde = st.Stunde,
                    GrundUNr = st.GrundUNr,
                    GrundLehrer = st.GrundLehrer.Trim().ToUpperInvariant(),
                    Schuljahr = tag.Schuljahr,
                    IstPseudo = pseudo
                };
                db.Lektionen.Add(lektion);
                await db.SaveChangesAsync();   // Id für Anwesenheit und Historie
            }

            var historie = new List<KlassenbuchProtokoll>();

            // ---- Anwesenheit ----
            if (neu != null)
            {
                bool ersterfassung = lektion.ErfasstAm == null;
                var alt = lektion.Anwesenheiten.ToDictionary(a => a.SchuelerId);

                // Phase 3.2: Entschuldigungen, die diesen Tag abdecken – neue Fehlstunden und
                // Verspätungen gelten dann gleich als entschuldigt.
                var neuIds = neu.Keys.ToList();
                var abdeckend = neuIds.Count == 0
                    ? new Dictionary<int, Entschuldigung>()
                    : (await db.Entschuldigungen.AsNoTracking()
                            .Where(e => neuIds.Contains(e.SchuelerId) && e.Von <= tag.Datum && e.Bis >= tag.Datum)
                            .ToListAsync())
                        .GroupBy(e => e.SchuelerId)
                        .ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.ErfasstAm).First());
                if (ersterfassung)
                {
                    string text = neu.Count == 0 ? "alle anwesend" : $"erfasst, {neu.Count} Abweichung(en)";
                    historie.Add(Protokoll(u, "Erfasst", lektion, null, null,
                        herkunft == null ? text : $"{herkunft}: {text}"));
                }

                foreach (var id in alt.Keys.Union(neu.Keys).ToList())
                {
                    alt.TryGetValue(id, out var a);
                    var (sAlt, mAlt) = a == null ? (AnwesenheitStatus.Anwesend, (int?)null) : (a.Status, a.Minuten);
                    bool hatNeu = neu.TryGetValue(id, out var n);
                    var (sNeu, mNeu) = hatNeu ? n : (AnwesenheitStatus.Anwesend, (int?)null);
                    if (sAlt == sNeu && mAlt == mNeu) continue;

                    historie.Add(Protokoll(u, "Anwesenheit", lektion, id,
                        ersterfassung ? null : StatusText(sAlt, mAlt), StatusText(sNeu, mNeu)));

                    if (!hatNeu)
                    {
                        if (a != null) db.Anwesenheiten.Remove(a);
                    }
                    else if (a != null)
                    {
                        a.Status = sNeu;
                        a.Minuten = mNeu;
                        a.GeaendertVon = u.Name;
                        a.GeaendertAm = jetzt;
                        if (a.Bewertung == FehlBewertung.Offen && a.EntschuldigungId == null)
                            ZeitraumAnwenden(a, abdeckend, grundErfassen);
                    }
                    else
                    {
                        var neueA = new Anwesenheit
                        {
                            LektionId = lektion.Id,
                            SchuelerId = id,
                            Status = sNeu,
                            Minuten = mNeu,
                            GeaendertVon = u.Name,
                            GeaendertAm = jetzt
                        };
                        ZeitraumAnwenden(neueA, abdeckend, grundErfassen);
                        db.Anwesenheiten.Add(neueA);
                    }
                }

                if (ersterfassung)
                {
                    lektion.ErfasstVon = u.Name;
                    lektion.ErfasstAm = jetzt;
                }
            }
            int nachAnwesenheit = historie.Count;
            bool anwesenheitGeaendert = nachAnwesenheit > 0;

            // ---- Phase 3.3: Thema und Hausaufgabe ----
            if (inhalt != null)
                UnterrichtInhaltService.Anwenden(u, lektion, inhalt, herkunft, historie);
            bool inhaltGeaendert = historie.Count > nachAnwesenheit;

            // Nichts geändert (erneut „Speichern" ohne Änderung): Version bleibt.
            if (historie.Count == 0)
            {
                await tx.CommitAsync();
                return (KbErgebnis.Ok, false, false);
            }

            // Momentaufnahme der Stunde (für spätere Auswertungen).
            lektion.UNr = st.UNr;
            lektion.Fach = st.Fach;
            lektion.Lehrer = st.Lehrer;
            lektion.Status = st.Status;
            lektion.Lerngruppen = string.Join(",", st.Gruppen);
            lektion.Klassen = string.Join(",", st.Klassen);
            lektion.GeaendertVon = u.Name;
            lektion.GeaendertAm = jetzt;
            lektion.Version = aktuell + 1;
            lektion.IstPseudo = lektion.IstPseudo || pseudo;
            foreach (var p in historie) p.IstPseudo = lektion.IstPseudo;

            db.KlassenbuchProtokolle.AddRange(historie);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return (KbErgebnis.Ok, anwesenheitGeaendert, inhaltGeaendert);
        }
        catch (DbUpdateException)
        {
            // Zwei Personen haben dieselbe Lektion gleichzeitig zum ersten Mal gespeichert.
            db.ChangeTracker.Clear();
            return (new KbErgebnis(409, "Das Stundenblatt wurde gerade von jemand anderem gespeichert. Bitte neu laden.", true), false, false);
        }
    }

    /// <summary>
    /// Änderungshistorie einer Lektion, neueste zuerst. Phase 3.4: dazu die Klassenbucheinträge
    /// dieser Stunde – nur die, die die angemeldete Person lesen darf.
    /// </summary>
    public static async Task<List<KbHistorieDto>> HistorieAsync(AppDbContext db, KbNutzer u, TagKontext tag, PlanStunde st)
    {
        var lektion = await LektionQuery(db, tag.Datum, st).AsNoTracking().FirstOrDefaultAsync();
        var eintraege = new List<KlassenbuchProtokoll>();
        if (lektion != null)
        {
            int lektionId = lektion.Id;
            eintraege = await db.KlassenbuchProtokolle.AsNoTracking()
                .Where(p => p.LektionId == lektionId)
                .OrderByDescending(p => p.Zeit).ThenByDescending(p => p.Id)
                .Take(500)
                .ToListAsync();
        }
        eintraege.AddRange(await KlassenbuchEintragService.HistorieDerStundeAsync(db, u, tag, st));
        eintraege = eintraege
            .OrderByDescending(p => p.Zeit).ThenByDescending(p => p.Id)
            .Take(500)
            .ToList();
        if (eintraege.Count == 0) return new List<KbHistorieDto>();
        var ids = eintraege.Where(p => p.SchuelerId != null).Select(p => p.SchuelerId!.Value).Distinct().ToList();
        var namen = await db.Schueler.AsNoTracking()
            .Where(s => ids.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.Vorname + " " + s.Nachname);

        return eintraege.Select(p => new KbHistorieDto(
                p.Zeit, p.Akteur, p.Art,
                p.SchuelerId is int sid ? (namen.TryGetValue(sid, out var n) ? n : $"Schüler {sid}") : null,
                p.Alt, p.Neu))
            .ToList();
    }

    /// <summary>
    /// Von Klassenleitung/Stufenkoordination/Admin einzeln bewertet (nicht über einen Zeitraum):
    /// Die Fach- bzw. Kurslehrkraft kann die Zeile nicht mehr ändern.
    /// </summary>
    public static bool EinzelnFestgelegt(Anwesenheit a)
        => a.Festgelegt && a.EntschuldigungId == null
           && a.Status is AnwesenheitStatus.Fehlt or AnwesenheitStatus.Verspaetet;

    /// <summary>Ist die angemeldete Person Klassenleitung/Stufenkoordination dieses Schülers (oder Admin)?</summary>
    private static async Task<bool> LeitungFuerSchuelerAsync(AppDbContext db, KbNutzer u, int schuelerId, List<Teilnehmer> liste)
    {
        if (u.IstAdmin) return true;
        if (!u.IstKlassenleitungOderKoordination) return false;
        var t = liste.FirstOrDefault(x => x.Id == schuelerId);
        if (t != null && FehlzeitenService.IstLeitungFuer(u, t.Klasse, null)) return true;
        var stufe = await db.Schueler.AsNoTracking().Where(x => x.Id == schuelerId).Select(x => x.Stufe).FirstOrDefaultAsync();
        var klassen = await KlassenAsync(db, new List<int> { schuelerId }, "");
        return FehlzeitenService.IstLeitungFuer(u, klassen.TryGetValue(schuelerId, out var k) ? k : null, stufe);
    }

    /// <summary>Fehlstunde/Verspätung, die ein Entschuldigungs-Zeitraum abdeckt: als entschuldigt markieren.</summary>
    private static void ZeitraumAnwenden(Anwesenheit a, Dictionary<int, Entschuldigung> abdeckend, bool grundErfassen)
    {
        if (a.Status is not (AnwesenheitStatus.Fehlt or AnwesenheitStatus.Verspaetet)) return;
        if (!abdeckend.TryGetValue(a.SchuelerId, out var e)) return;
        a.Bewertung = FehlBewertung.Entschuldigt;
        a.Grund = grundErfassen ? e.Grund : FehlGrund.OhneAngabe;   // P6b (236)
        a.EntschuldigungId = e.Id;
        a.BewertetVon = e.ErfasstVon;
        a.BewertetAm = DateTime.UtcNow;
        a.Festgelegt = true;   // Zeitraum-Entschuldigungen tragen nur KL/SK/Admin ein
    }

    /// <summary>
    /// Bewertung für die Anzeige: Beurlaubt = entschuldigt, schulische Veranstaltung = keine
    /// Fehlzeit (null); sonst die gespeicherte Bewertung (Offen | Entschuldigt | Unentschuldigt).
    /// </summary>
    public static string? BewertungText(Anwesenheit a) => a.Status switch
    {
        AnwesenheitStatus.Beurlaubt => FehlBewertung.Entschuldigt.ToString(),
        AnwesenheitStatus.Fehlt or AnwesenheitStatus.Verspaetet => a.Bewertung.ToString(),
        _ => null
    };

    public static string StatusText(AnwesenheitStatus s, int? minuten) => s switch
    {
        AnwesenheitStatus.Fehlt => "fehlt",
        AnwesenheitStatus.Verspaetet => minuten is int m ? $"verspätet ({m} Min.)" : "verspätet",
        AnwesenheitStatus.Beurlaubt => "beurlaubt",
        AnwesenheitStatus.Schulveranstaltung => "schulische Veranstaltung",
        _ => "anwesend"
    };

    // =================================================================
    //  Teilnehmer
    // =================================================================

    internal static async Task<(List<Teilnehmer> Liste, List<KbOffeneGruppeDto> Offen, List<string> Hinweise)>
        TeilnehmerAsync(AppDbContext db, KbNutzer u, TagKontext tag, PlanStunde st)
    {
        var hinweise = new List<string>();
        var offen = new List<KbOffeneGruppeDto>();
        var lerngruppen = await db.Lerngruppen.AsNoTracking().ToListAsync();

        Lerngruppe? Finde(LerngruppeTyp typ, string key)
            => Bevorzugt(lerngruppen.Where(l => l.Typ == typ && Gleich(l.Bezeichnung, key)), tag.Schuljahr);

        var lgIds = new HashSet<int>();
        var offeneSchluessel = new List<string>();
        foreach (var q in st.Quellen)
        {
            if (q.Typ == "Klasse" && q.Schuelergruppe != null)
            {
                var g = Finde(LerngruppeTyp.Gruppe, q.Schuelergruppe);
                if (g != null) lgIds.Add(g.Id);
                else if (!offeneSchluessel.Contains(q.Schuelergruppe, Cmp)) offeneSchluessel.Add(q.Schuelergruppe);
            }
            else if (q.Typ == "Klasse")
            {
                var k = Finde(LerngruppeTyp.Klasse, q.Key);
                if (k != null) lgIds.Add(k.Id);
            }
            else if (q.Typ == "Kurs")
            {
                var k = Finde(LerngruppeTyp.Kurs, q.Key);
                if (k != null) lgIds.Add(k.Id);
            }
            // Sonstige (ohne Klassenangabe): keine Schüler.
        }

        foreach (var sg in offeneSchluessel)
        {
            var g = await GruppeAusGrundplanAsync(db, sg, tag.VersionId);
            var klassen = g?.Klassen ?? st.Quellen
                .Where(q => Gleich(q.Schuelergruppe, sg)).Select(q => q.Key).Distinct(Cmp).ToList();
            var lehrer = g?.Lehrer ?? new List<string> { st.GrundLehrer };
            offen.Add(new KbOffeneGruppeDto(g?.Schluessel ?? sg, g?.Fach ?? st.Fach, klassen, lehrer,
                g != null && IstGruppenLehrer(u, g)));
        }

        var mitglieder = lgIds.Count == 0
            ? new List<Teilnehmer>()
            : (await db.Zugehoerigkeiten.AsNoTracking()
                    .Where(z => lgIds.Contains(z.LerngruppeId))
                    .GueltigAm(tag.Datum)                       // Phase 5.2b-1: am Tag der Stunde
                    .Select(z => new { z.SchuelerId, z.Schueler!.Vorname, z.Schueler.Nachname, z.Schueler.Stufe, z.Schueler.IstPseudo })
                    .ToListAsync())
                .GroupBy(z => z.SchuelerId)
                .Select(g => g.First())
                .Select(z => new Teilnehmer(z.SchuelerId, z.Vorname, z.Nachname, z.Stufe, z.IstPseudo))
                .ToList();

        // Klasse (Sek I) bzw. Stufe (Sek II) für Anzeige und „klassenbezogen frei".
        var klassenJeSchueler = await KlassenAsync(db, mitglieder.Select(m => m.Id).ToList(), tag.Schuljahr, tag.Datum);
        var frei = tag.FreieKlassen.ToDictionary(f => f.Klasse, f => f.Text, Cmp);
        var ausgelassen = new Dictionary<string, (string Text, int Anzahl)>(Cmp);
        var liste = new List<Teilnehmer>();
        foreach (var m in mitglieder)
        {
            string? klasse = klassenJeSchueler.TryGetValue(m.Id, out var k) ? k : null;
            string anzeige = klasse ?? m.Klasse ?? "";   // m.Klasse enthält hier die Stufe
            string? freiSchluessel = klasse != null && frei.ContainsKey(klasse) ? klasse
                : !string.IsNullOrWhiteSpace(m.Klasse) && frei.ContainsKey(m.Klasse) ? m.Klasse
                : null;
            if (freiSchluessel != null)
            {
                var bisher = ausgelassen.TryGetValue(freiSchluessel, out var x) ? x.Anzahl : 0;
                ausgelassen[freiSchluessel] = (frei[freiSchluessel], bisher + 1);
                continue;
            }
            liste.Add(m with { Klasse = anzeige.Length > 0 ? anzeige : null });
        }

        foreach (var (kl, info) in ausgelassen.OrderBy(a => a.Key, Cmp))
            hinweise.Add($"{kl} hat heute frei ({info.Text}) – {info.Anzahl} Schüler stehen deshalb nicht in der Liste.");
        if (liste.Count == 0 && offen.Count == 0 && ausgelassen.Count == 0)
            hinweise.Add("Zu dieser Stunde sind keine Schülerinnen und Schüler hinterlegt (Klassen- bzw. Kurslisten fehlen).");

        return (liste, offen, hinweise);
    }

    /// <summary>
    /// Klasse (Lerngruppe Typ Klasse) je Schüler, bevorzugt im angegebenen Schuljahr. Seit 5.2b-1: die
    /// Klasse, die am <paramref name="tag"/> gilt (Standard heute); gilt dort keine (z. B. Abgang), die
    /// zuletzt gültige.
    /// </summary>
    internal static async Task<Dictionary<int, string>> KlassenAsync(
        AppDbContext db, List<int> schuelerIds, string schuljahr, DateOnly? tag = null)
    {
        if (schuelerIds.Count == 0) return new Dictionary<int, string>();
        var t = tag ?? Heute();
        var zeilen = await db.Zugehoerigkeiten.AsNoTracking()
            .Where(z => schuelerIds.Contains(z.SchuelerId) && z.Lerngruppe!.Typ == LerngruppeTyp.Klasse)
            .Select(z => new { z.SchuelerId, z.Lerngruppe!.Bezeichnung, z.Lerngruppe.Schuljahr, z.GueltigVon, z.GueltigBis })
            .ToListAsync();
        return zeilen
            .GroupBy(z => z.SchuelerId)
            .ToDictionary(g => g.Key,
                g => g.OrderByDescending(z => z.Schuljahr == schuljahr)
                      .ThenByDescending(z => Gueltigkeit.GiltAm(z.GueltigVon, z.GueltigBis, t))
                      .ThenByDescending(z => z.GueltigBis ?? DateOnly.MaxValue)
                      .ThenByDescending(z => z.GueltigVon ?? DateOnly.MinValue)
                      .First().Bezeichnung);
    }

    // =================================================================
    //  Gruppen (Sek-I-Teilgruppen laut Schülergruppe)
    // =================================================================

    /// <summary>
    /// Gruppe laut Grundplan: alle Unterrichts-Slots mit dieser Schülergruppe und einer Klasse
    /// (Typ Klasse). null = keine Sek-I-Gruppe (z. B. Oberstufenkurs oder unbekannt).
    /// Ohne <paramref name="versionId"/> gilt die heute gültige Grundplan-Version.
    /// </summary>
    public static async Task<GrundplanGruppe?> GruppeAusGrundplanAsync(AppDbContext db, string schluessel, int? versionId = null)
    {
        var ver = versionId is int vid
            ? await db.GrundplanVersionen.AsNoTracking().FirstOrDefaultAsync(v => v.Id == vid)
            : await AktuelleVersionAsync(db);
        if (ver == null) return null;

        string key = schluessel.Trim();
        var slots = (await GruppenSlotsAsync(db, ver.Id))
            .Where(s => Gleich(s.Schuelergruppe, key))
            .ToList();
        return slots.Count == 0 ? null : AusSlots(slots, ver.Schuljahr);
    }

    /// <summary>„Meine Gruppen": Gruppen, die die Lehrkraft unterrichtet (Admin: alle).</summary>
    public static async Task<List<KbGruppeKurzDto>> GruppenListeAsync(AppDbContext db, KbNutzer u)
    {
        var ver = await AktuelleVersionAsync(db);
        if (ver == null) return new List<KbGruppeKurzDto>();
        // P5a (216): Gruppen eines abgeschlossenen Schuljahres sieht nur der Admin.
        if (!u.IstAdmin && await SchuljahrRechte.IstAbgeschlossenAsync(db, ver.Schuljahr)) return new List<KbGruppeKurzDto>();

        var gruppen = (await GruppenSlotsAsync(db, ver.Id))
            .GroupBy(s => s.Schuelergruppe!.Trim(), Cmp)
            .Select(g => AusSlots(g.ToList(), ver.Schuljahr))
            .Where(g => u.IstAdmin || IstGruppenLehrer(u, g))
            .ToList();

        // Phase 5.2b-1: Anzahl der heute gültigen Mitglieder.
        var heute = Heute();
        var fertig = (await db.Lerngruppen.AsNoTracking()
                .Where(l => l.Typ == LerngruppeTyp.Gruppe && l.Schuljahr == ver.Schuljahr)
                .Select(l => new
                {
                    l.Id, l.Bezeichnung, l.BearbeitetVon, l.BearbeitetAm, l.Quelle, l.SchildAb,
                    Anzahl = l.Mitglieder.Count(z => (z.GueltigVon == null || z.GueltigVon <= heute)
                                                    && (z.GueltigBis == null || z.GueltigBis >= heute))
                })
                .ToListAsync())
            .GroupBy(l => l.Bezeichnung, Cmp)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Id).First(), Cmp);   // wie der Gruppeneditor: kleinste Id

        return gruppen
            .Select(g =>
            {
                fertig.TryGetValue(g.Schluessel, out var f);
                // 5.2c-2 (195): „aus SchILD“ statt „zusammengestellt“
                bool schild = f != null && Gueltigkeit.IstSchild(f.Quelle) && f.SchildAb != null;
                return new KbGruppeKurzDto(g.Schluessel, g.Fach, g.Klassen, g.Lehrer,
                    f != null, f?.Anzahl ?? 0, f?.BearbeitetVon, f?.BearbeitetAm,
                    AusSchild: schild && f!.SchildAb <= heute, SchildAb: schild ? f!.SchildAb : null);
            })
            .OrderBy(g => g.Zusammengestellt)          // offene zuerst
            .ThenBy(g => g.Klassen.FirstOrDefault() ?? "", Cmp)
            .ThenBy(g => g.Fach, Cmp)
            .ThenBy(g => g.Schluessel, Cmp)
            .ToList();
    }

    /// <summary>Gruppe mit Pool (alle Schüler der genannten Klassen) und Mitgliedern.</summary>
    public static async Task<KbGruppeDto> GruppeAsync(AppDbContext db, KbNutzer u, GrundplanGruppe g)
    {
        var heute = Heute();
        var lg = await GruppeLerngruppeAsync(db, g, mitMitgliedern: false);
        // Phase 5.2b-1: heute gültige Mitglieder; kommt die Liste aus SchILD, nur lesbar (81).
        var mitglieder = lg == null
            ? new HashSet<int>()
            : (await db.Zugehoerigkeiten.AsNoTracking().Where(z => z.LerngruppeId == lg.Id)
                .GueltigAm(heute)
                .Select(z => z.SchuelerId).ToListAsync()).ToHashSet();

        var pool = await PoolAsync(db, g, mitglieder);
        bool ausSchild = lg != null && Gueltigkeit.ListeAusSchild(lg, heute);
        bool abgeschlossen = await SchuljahrRechte.IstAbgeschlossenAsync(db, g.Schuljahr);   // P5a (215): nur lesbar
        return new KbGruppeDto(
            g.Schluessel, g.Fach, g.Schuljahr, g.Klassen, g.Lehrer,
            lg != null, lg?.BearbeitetVon, lg?.BearbeitetAm,
            IstGruppenLehrer(u, g) && !ausSchild && !abgeschlossen,
            pool.Select(p => new KbPoolDto(p.Id, p.Vorname, p.Nachname, p.Klasse ?? "", mitglieder.Contains(p.Id)))
                .OrderBy(p => p.Klasse, Cmp).ThenBy(p => p.Nachname, NamenCmp).ThenBy(p => p.Vorname, NamenCmp)
                .ThenBy(p => p.Id)
                .ToList(),
            // 5.2c-2 (195): Hinweis „kommt seit … aus SchILD“ im Gruppeneditor
            AusSchild: ausSchild,
            SchildAb: lg != null && Gueltigkeit.IstSchild(lg.Quelle) ? lg.SchildAb : null);
    }

    /// <summary>
    /// Stellt die Gruppe zusammen (bzw. ändert sie): Mitglieder = genau <paramref name="ids"/>.
    /// Erlaubt sind Schüler des Pools und bisherige Mitglieder. Jede Änderung kommt in die Historie.
    /// </summary>
    public static async Task<KbErgebnis> GruppeSpeichernAsync(AppDbContext db, KbNutzer u, GrundplanGruppe g, List<int> ids)
    {
        if (await SchuljahrRechte.SchreibsperreAsync(db, g.Schuljahr) is KbErgebnis gesperrt) return gesperrt;   // P5a (215)
        var heute = Heute();
        var lg = await GruppeLerngruppeAsync(db, g, mitMitgliedern: true);
        // Phase 5.2b-1 (Entscheidung 81): Kommt die Liste aus SchILD, ändert sie nur der Import.
        if (lg != null && Gueltigkeit.ListeAusSchild(lg, heute))
            return new KbErgebnis(400,
                $"Diese Gruppe kommt seit {lg.SchildAb:dd.MM.yyyy} aus SchILD und lässt sich hier nicht ändern.");
        // Bearbeitet werden nur die eigenen Zeilen (nicht aus SchILD), die heute oder später gelten.
        var eigene = lg?.Mitglieder
                         .Where(z => !Gueltigkeit.IstSchild(z.Quelle) && (z.GueltigBis == null || z.GueltigBis >= heute))
                         .ToList()
                     ?? new List<Zugehoerigkeit>();
        var bisher = eigene.Select(z => z.SchuelerId).ToHashSet();
        var pool = await PoolAsync(db, g, bisher);
        var erlaubt = pool.Select(p => p.Id).ToHashSet();
        var neu = ids.Distinct().ToHashSet();
        if (neu.Any(id => !erlaubt.Contains(id)))
            return new KbErgebnis(400, "Mindestens eine Schülerin bzw. ein Schüler gehört zu keiner Klasse dieser Gruppe.");

        var jetzt = DateTime.UtcNow;
        bool pseudo = pool.Any(p => p.IstPseudo);
        var historie = new List<KlassenbuchProtokoll>();
        if (lg == null)
        {
            string ersteKlasse = g.Klassen.FirstOrDefault() ?? "";
            lg = new Lerngruppe
            {
                Typ = LerngruppeTyp.Gruppe,
                Bezeichnung = g.Schluessel,
                Stufe = ersteKlasse.Length >= 2 && char.IsDigit(ersteKlasse[0]) && char.IsDigit(ersteKlasse[1])
                    ? ersteKlasse[..2] : "",
                Fach = g.Fach,
                LehrerKuerzel = g.Lehrer.FirstOrDefault(),
                Schuljahr = g.Schuljahr,
                IstPseudo = pseudo
            };
            db.Lerngruppen.Add(lg);
            historie.Add(GruppenProtokoll(u, g, null, null, $"zusammengestellt ({neu.Count} Schüler)", pseudo));
        }

        foreach (var z in eigene.Where(z => !neu.Contains(z.SchuelerId)).ToList())
        {
            db.Zugehoerigkeiten.Remove(z);
            historie.Add(GruppenProtokoll(u, g, z.SchuelerId, "Mitglied", "entfernt", pseudo));
        }
        // Übernimmt SchILD die Gruppe erst künftig, endet eine neue Zeile am Vortag (81).
        DateOnly? bis = lg.SchildAb is DateOnly ab && Gueltigkeit.IstSchild(lg.Quelle) ? ab.AddDays(-1) : null;
        foreach (var id in neu.Where(id => !bisher.Contains(id)))
        {
            db.Zugehoerigkeiten.Add(new Zugehoerigkeit
            {
                SchuelerId = id, Lerngruppe = lg, Schuljahr = g.Schuljahr,
                GueltigBis = bis, Quelle = Gueltigkeit.QuelleHand
            });
            historie.Add(GruppenProtokoll(u, g, id, null, "aufgenommen", pseudo));
        }

        lg.BearbeitetVon = u.Name;
        lg.BearbeitetAm = jetzt;
        lg.Fach = g.Fach;
        lg.IstPseudo = lg.IstPseudo || pseudo;
        db.KlassenbuchProtokolle.AddRange(historie);
        await db.SaveChangesAsync();
        return KbErgebnis.Ok;
    }

    private static async Task<Lerngruppe?> GruppeLerngruppeAsync(AppDbContext db, GrundplanGruppe g, bool mitMitgliedern)
    {
        IQueryable<Lerngruppe> q = db.Lerngruppen
            .Where(l => l.Typ == LerngruppeTyp.Gruppe && l.Schuljahr == g.Schuljahr);
        if (mitMitgliedern) q = q.Include(l => l.Mitglieder);
        else q = q.AsNoTracking();
        return (await q.ToListAsync())
            .Where(l => Gleich(l.Bezeichnung, g.Schluessel))
            .OrderBy(l => l.Id)
            .FirstOrDefault();
    }

    /// <summary>Pool einer Gruppe: alle Schüler der genannten Klassen (+ bisherige Mitglieder).</summary>
    private static async Task<List<Teilnehmer>> PoolAsync(AppDbContext db, GrundplanGruppe g, ISet<int> mitglieder)
    {
        var klassenLg = (await db.Lerngruppen.AsNoTracking()
                .Where(l => l.Typ == LerngruppeTyp.Klasse)
                .ToListAsync())
            .Where(l => g.Klassen.Contains(l.Bezeichnung, Cmp))
            .GroupBy(l => l.Bezeichnung, Cmp)
            .Select(gr => Bevorzugt(gr, g.Schuljahr)!)
            .ToList();
        var lgIds = klassenLg.Select(l => l.Id).ToList();
        var namen = klassenLg.ToDictionary(l => l.Id, l => l.Bezeichnung);

        var zeilen = lgIds.Count == 0
            ? new List<Teilnehmer>()
            : (await db.Zugehoerigkeiten.AsNoTracking()
                    .Where(z => lgIds.Contains(z.LerngruppeId))
                    .GueltigAm(Heute())                         // Phase 5.2b-1: heute in der Klasse
                    .Select(z => new { z.SchuelerId, z.LerngruppeId, z.Schueler!.Vorname, z.Schueler.Nachname, z.Schueler.IstPseudo })
                    .ToListAsync())
                .GroupBy(z => z.SchuelerId)
                .Select(gr => gr.First())
                .Select(z => new Teilnehmer(z.SchuelerId, z.Vorname, z.Nachname, namen[z.LerngruppeId], z.IstPseudo))
                .ToList();

        // Bisherige Mitglieder, die nicht (mehr) in einer der Klassen sind, bleiben sichtbar.
        var fehlend = mitglieder.Where(id => zeilen.All(z => z.Id != id)).ToList();
        if (fehlend.Count > 0)
        {
            var klassen = await KlassenAsync(db, fehlend, g.Schuljahr);
            var personen = await db.Schueler.AsNoTracking()
                .Where(s => fehlend.Contains(s.Id))
                .Select(s => new { s.Id, s.Vorname, s.Nachname, s.Stufe, s.IstPseudo })
                .ToListAsync();
            zeilen.AddRange(personen.Select(p => new Teilnehmer(p.Id, p.Vorname, p.Nachname,
                klassen.TryGetValue(p.Id, out var k) ? k : p.Stufe, p.IstPseudo)));
        }
        return zeilen;
    }

    /// <summary>Unterrichts-Slots einer Version mit Schülergruppe und Klassenangabe (Sek-I-Gruppen).</summary>
    private static async Task<List<GrundplanSlot>> GruppenSlotsAsync(AppDbContext db, int versionId)
        => (await db.GrundplanSlots.AsNoTracking()
                .Where(s => s.VersionId == versionId && s.Schuelergruppe != null && s.LerngruppeTyp == "Klasse")
                .ToListAsync())
            .Where(s => !string.IsNullOrWhiteSpace(s.Schuelergruppe)
                        && string.Equals(s.Art, "Unterricht", StringComparison.OrdinalIgnoreCase))
            .ToList();

    private static GrundplanGruppe AusSlots(List<GrundplanSlot> slots, string schuljahr) => new(
        slots[0].Schuelergruppe!.Trim(),
        string.Join(", ", slots.Select(s => s.Fach.Trim()).Where(f => f.Length > 0).Distinct(Cmp).OrderBy(f => f, Cmp)),
        schuljahr,
        slots.Select(s => s.Klasse.Trim().ToUpperInvariant()).Where(k => k.Length > 0)
            .Distinct(Cmp).OrderBy(k => k, Cmp).ToList(),
        slots.Select(s => s.Lehrer.Trim()).Where(l => l.Length > 0)
            .Distinct(Cmp).OrderBy(l => l, Cmp).ToList());

    /// <summary>Grundplan-Version, die heute gilt (sonst die erste des Schuljahres bzw. die neueste).</summary>
    internal static async Task<GrundplanVersion?> AktuelleVersionAsync(AppDbContext db)
    {
        var heute = Heute();
        var kal = await db.Kalender.AsNoTracking()
            .Where(k => k.Start <= heute && k.Ende >= heute)
            .OrderByDescending(k => k.Id)
            .FirstOrDefaultAsync();
        if (kal != null)
        {
            var imJahr = await db.GrundplanVersionen.AsNoTracking()
                             .Where(v => v.Schuljahr == kal.Schuljahr && v.GueltigAb <= heute)
                             .OrderByDescending(v => v.GueltigAb).ThenByDescending(v => v.Id)
                             .FirstOrDefaultAsync()
                         ?? await db.GrundplanVersionen.AsNoTracking()
                             .Where(v => v.Schuljahr == kal.Schuljahr)
                             .OrderBy(v => v.GueltigAb).ThenBy(v => v.Id)
                             .FirstOrDefaultAsync();
            if (imJahr != null) return imJahr;
        }
        return await db.GrundplanVersionen.AsNoTracking()
            .OrderByDescending(v => v.GueltigAb).ThenByDescending(v => v.Id)
            .FirstOrDefaultAsync();
    }

    // =================================================================
    //  Hilfen
    // =================================================================

    private static IQueryable<Lektion> LektionQuery(AppDbContext db, DateOnly datum, PlanStunde st)
    {
        string grundLehrer = st.GrundLehrer.Trim().ToUpperInvariant();
        return db.Lektionen.Where(l => l.Datum == datum && l.Stunde == st.Stunde
                                       && l.GrundUNr == st.GrundUNr && l.GrundLehrer == grundLehrer);
    }

    private static KlassenbuchProtokoll Protokoll(
        KbNutzer u, string art, Lektion lektion, int? schuelerId, string? alt, string? neu) => new()
    {
        Zeit = DateTime.UtcNow,
        Akteur = u.Name,
        Art = art,
        LektionId = lektion.Id,
        SchuelerId = schuelerId,
        Alt = alt,
        Neu = neu
    };

    private static KlassenbuchProtokoll GruppenProtokoll(
        KbNutzer u, GrundplanGruppe g, int? schuelerId, string? alt, string? neu, bool pseudo) => new()
    {
        Zeit = DateTime.UtcNow,
        Akteur = u.Name,
        Art = "Gruppe",
        Gruppe = g.Schluessel,
        SchuelerId = schuelerId,
        Alt = alt,
        Neu = neu,
        IstPseudo = pseudo
    };

    private static Lerngruppe? Bevorzugt(IEnumerable<Lerngruppe> kandidaten, string schuljahr)
        => kandidaten
            .OrderByDescending(l => l.Schuljahr == schuljahr)
            .ThenByDescending(l => l.Id)
            .FirstOrDefault();

    internal static bool Gleich(string? a, string? b)
        => a != null && b != null && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}
