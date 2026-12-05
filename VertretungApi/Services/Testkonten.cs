using Microsoft.EntityFrameworkCore;
using VertretungApi.Data;
using VertretungApi.Dtos;
using VertretungApi.Helpers;
using VertretungApi.Model;

namespace VertretungApi.Services;

// =====================================================================
//  LT (Entscheidung 437, F3; Nutzer 05.12.2026): Knopf „Testkonten anlegen“ (Konten verwalten → Sammelanlage) – je ein Konto
//  für eine Lehrkraft, eine Klassenleitung, eine Schülerin bzw. einen Schüler und die Eltern. Nur, solange die API Pseudodaten
//  erwartet (Probebetrieb eines Servers, lokaler Test, Entwicklung) und keine echten Schülerdaten in der Datenbank stehen.
//
//  - Feste Benutzernamen test-lehrkraft, test-klassenleitung, test-schueler, test-eltern. Vorhandene bleiben, wie sie sind
//    („vorhanden“); fehlende kommen beim nächsten Aufruf dazu (wiederholbar). anlegen = false: nur Vorschau.
//  - Klasse C und Kürzel K: aus schon vorhandenen Testkonten (Klassenleitung, Lehrkraft, Schüler), sonst die erste Klasse des
//    gültigen Grundplans mit Pseudo-Schülern und darin die Lehrkraft mit den meisten Stunden. Lehrkraft und Klassenleitung
//    bekommen dasselbe Kürzel K (K unterrichtet in C) – so taugen die Konten auch als Prüfkonten für TS -Testserver.
//  - Kind: ein Pseudo-Schüler, der heute in C ist (kein Abgang, noch ohne Schülerkonto; Minderjährige zuerst). Das Elternkonto
//    wird direkt mit ihm verknüpft (IstPseudo) – ohne Code; sonst entstehen Elternkonten nur über einen Code (P7b-1).
//  - Alle in einem Aufruf neuen Konten bekommen dasselbe Startpasswort (nur in dieser Antwort) und müssen es bei der ersten
//    Anmeldung ändern. Kontenprotokoll „Angelegt“ mit dem Vermerk „Testkonten“.
//  Antwort wie die Sammelanlage (SammelErgebnisDto, Art „Test“) – die App zeigt sie mit Zugangszetteln und CSV.
// =====================================================================

public static class Testkonten
{
    public const string Lehrkraft = "test-lehrkraft";
    public const string Klassenleitung = "test-klassenleitung";
    public const string Schueler = "test-schueler";
    public const string Eltern = "test-eltern";

    private static readonly StringComparer Cmp = StringComparer.OrdinalIgnoreCase;

    /// <summary>Daten = Antwort (200); sonst Status und Fehlertext.</summary>
    public sealed record Ergebnis(int Status, string? Fehler, SammelErgebnisDto? Daten);

    private sealed record PseudoKind(string Klasse, int Id, DateOnly? VolljaehrigAb, string Name);

    public static async Task<Ergebnis> AusfuehrenAsync(AppDbContext db, Schuleinstellungen einst, bool produktiv, string akteur,
        bool anlegen, CancellationToken ct = default)
    {
        if (!Betrieb.PseudoErwartet(produktiv))
            return new Ergebnis(409, "Testkonten gibt es nur im Probebetrieb (Testdaten) – nicht im Echtbetrieb.", null);
        if (await db.Schueler.AnyAsync(x => !x.IstPseudo, ct))
            return new Ergebnis(409, "Es sind echte Schülerdaten vorhanden – Testkonten werden nicht angelegt.", null);

        var klein = new[] { Lehrkraft, Klassenleitung, Schueler, Eltern }.ToList();
        var vorhanden = new Dictionary<string, Benutzer>(StringComparer.Ordinal);
        foreach (var konto in await db.Benutzer.AsNoTracking().Where(x => klein.Contains(x.Benutzername.ToLower())).ToListAsync(ct))
            vorhanden.TryAdd(konto.Benutzername.ToLowerInvariant(), konto);
        Benutzer? Da(string name) => vorhanden.TryGetValue(name, out var gefunden) ? gefunden : null;
        var lk = Da(Lehrkraft);
        var kl = Da(Klassenleitung);
        var sch = Da(Schueler);
        var el = Da(Eltern);

        var heute = KlassenbuchService.Heute();
        string schuljahr = await einst.AktuellesSchuljahrAsync(db, ct);

        // Grundplan: Unterricht der Klassen mit Lehrkraft (gültige Version wie im Klassenbuch)
        var version = await KlassenbuchService.AktuelleVersionAsync(db);
        var stunden = new List<(string Klasse, string Lehrer)>();
        if (version != null)
            stunden = (await db.GrundplanSlots.AsNoTracking()
                    .Where(s => s.VersionId == version.Id && s.LerngruppeTyp == "Klasse")
                    .Select(s => new { s.LerngruppeKey, s.Lehrer, s.Art })
                    .ToListAsync(ct))
                .Where(s => string.Equals(s.Art, "Unterricht", StringComparison.OrdinalIgnoreCase)
                            && !string.IsNullOrWhiteSpace(s.LerngruppeKey) && !string.IsNullOrWhiteSpace(s.Lehrer))
                .Select(s => (s.LerngruppeKey.Trim().ToUpperInvariant(), s.Lehrer.Trim()))
                .ToList();
        var planKlassen = stunden.Select(s => s.Klasse).Distinct(Cmp).OrderBy(k => k, Cmp).ToList();

        // Pseudo-Schüler, die heute in einer Klasse sind (ohne Abgang)
        var inKlassen = await db.Zugehoerigkeiten.AsNoTracking()
            .Where(z => z.Lerngruppe!.Typ == LerngruppeTyp.Klasse && z.Schueler!.IstPseudo)
            .GueltigAm(heute)
            .Select(z => new
            {
                Klasse = z.Lerngruppe!.Bezeichnung, z.SchuelerId, z.Schueler!.Status, z.Schueler.VolljaehrigAb,
                z.Schueler.Vorname, z.Schueler.Nachname
            })
            .ToListAsync(ct);
        var pseudo = inKlassen
            .Where(x => !string.Equals(x.Status?.Trim(), "abgang", StringComparison.OrdinalIgnoreCase))
            .Select(x => new PseudoKind(x.Klasse.Trim().ToUpperInvariant(), x.SchuelerId, x.VolljaehrigAb,
                $"{x.Vorname} {x.Nachname}".Trim()))
            .ToList();
        var pseudoKlassen = pseudo.Select(p => p.Klasse).Distinct(Cmp).OrderBy(k => k, Cmp).ToList();

        // Klasse C: vorhandene Klassenleitung, sonst Klasse des vorhandenen Schülerkontos, sonst erste Klasse mit Plan und Schülern
        string? klasse = kl == null ? null : KontenService.Zustaendigkeiten(kl.Zustaendig).FirstOrDefault();
        if (klasse == null && sch?.SchuelerId is int schonId)
            klasse = pseudo.Where(p => p.Id == schonId).Select(p => p.Klasse).FirstOrDefault();
        klasse ??= planKlassen.FirstOrDefault(k => pseudoKlassen.Contains(k, Cmp))
                   ?? (planKlassen.Count > 0 ? planKlassen[0] : pseudoKlassen.FirstOrDefault());

        // Kürzel K: vorhandene Testkonten, sonst die Lehrkraft mit den meisten Stunden in C (bzw. im ganzen Plan)
        string? kuerzel = !string.IsNullOrWhiteSpace(lk?.LehrerKuerzel) ? lk!.LehrerKuerzel!.Trim()
            : !string.IsNullOrWhiteSpace(kl?.LehrerKuerzel) ? kl!.LehrerKuerzel!.Trim() : null;
        if (kuerzel == null && stunden.Count > 0)
        {
            var inC = klasse == null ? new List<(string Klasse, string Lehrer)>()
                : stunden.Where(s => Cmp.Equals(s.Klasse, klasse)).ToList();
            kuerzel = (inC.Count > 0 ? inC : stunden)
                .GroupBy(s => s.Lehrer, Cmp)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, Cmp)
                .Select(g => g.Key)
                .First();
        }

        // Kind: Schüler des vorhandenen Schülerkontos, sonst ein Pseudo-Schüler in C ohne Konto (Minderjährige zuerst)
        int? kindId = null;
        string? kindName = null, kindKlasse = null;
        if (sch?.SchuelerId is int sid)
        {
            var s = await db.Schueler.AsNoTracking().FirstOrDefaultAsync(x => x.Id == sid, ct);
            if (s != null)
            {
                kindId = s.Id;
                kindName = $"{s.Vorname} {s.Nachname}".Trim();
                kindKlasse = pseudo.Where(p => p.Id == s.Id).Select(p => p.Klasse).FirstOrDefault() ?? s.Stufe;
            }
        }
        else if (sch == null && klasse != null)
        {
            var mitKonto = (await db.Benutzer.AsNoTracking()
                    .Where(b => b.Rolle == BenutzerRolle.Schueler && b.SchuelerId != null)
                    .Select(b => b.SchuelerId!.Value)
                    .ToListAsync(ct))
                .ToHashSet();
            var kandidaten = pseudo
                .Where(p => Cmp.Equals(p.Klasse, klasse) && !mitKonto.Contains(p.Id))
                .OrderBy(p => p.VolljaehrigAb is DateOnly v && heute >= v ? 1 : 0)
                .ThenBy(p => p.Id)
                .ToList();
            if (kandidaten.Count > 0)
            {
                kindId = kandidaten[0].Id;
                kindName = kandidaten[0].Name;
                kindKlasse = kandidaten[0].Klasse;
            }
        }

        const string ohnePlan = "Noch kein Grundplan veröffentlicht – daraus kommt das Kürzel (Desktop: „Grundplan veröffentlichen…“).";
        string ohneKind = pseudo.Count == 0
            ? "Noch keine Pseudo-Schüler – im Desktop den Pseudo-SchILD-Import ausführen (SchILD-Fenster)."
            : klasse == null ? "Keine Klasse mit Pseudo-Schülern gefunden."
            : $"In der Klasse {klasse} gibt es keine Pseudo-Schülerin und keinen Pseudo-Schüler ohne Konto.";

        var zeilen = new List<SammelZeileDto>();
        var neue = new List<(Benutzer Konto, int Zeile)>();

        // 1. Lehrkraft
        if (lk != null)
            zeilen.Add(new SammelZeileDto("lehrkraft", Anzeige("Lehrkraft", lk.LehrerKuerzel), null, lk.Benutzername, "vorhanden",
                null, null));
        else if (kuerzel == null)
            zeilen.Add(new SammelZeileDto("lehrkraft", "Lehrkraft", null, Lehrkraft, "konflikt", ohnePlan, null));
        else
        {
            zeilen.Add(new SammelZeileDto("lehrkraft", Anzeige("Lehrkraft", kuerzel), null, Lehrkraft, "neu", null, null));
            neue.Add((new Benutzer { Benutzername = Lehrkraft, Rolle = BenutzerRolle.Lehrer, LehrerKuerzel = kuerzel },
                zeilen.Count - 1));
        }

        // 2. Klassenleitung (Kürzel K, zuständig für C im aktuellen Schuljahr)
        if (kl != null)
            zeilen.Add(new SammelZeileDto("klassenleitung", Anzeige("Klassenleitung", kl.LehrerKuerzel), kl.Zustaendig, kl.Benutzername,
                "vorhanden", null, null));
        else if (kuerzel == null || klasse == null)
            zeilen.Add(new SammelZeileDto("klassenleitung", "Klassenleitung", klasse, Klassenleitung, "konflikt",
                kuerzel == null ? ohnePlan : "Keine Klasse im Grundplan gefunden.", null));
        else
        {
            zeilen.Add(new SammelZeileDto("klassenleitung", Anzeige("Klassenleitung", kuerzel), klasse, Klassenleitung, "neu", null,
                null));
            neue.Add((new Benutzer
            {
                Benutzername = Klassenleitung, Rolle = BenutzerRolle.Klassenlehrer, LehrerKuerzel = kuerzel,
                Zustaendig = klasse, ZustaendigSchuljahr = schuljahr
            }, zeilen.Count - 1));
        }

        // 3. Schülerin bzw. Schüler
        if (sch != null)
            zeilen.Add(new SammelZeileDto("schueler", kindName ?? "Schülerin bzw. Schüler", kindKlasse, sch.Benutzername, "vorhanden",
                null, null));
        else if (kindId == null)
            zeilen.Add(new SammelZeileDto("schueler", "Schülerin bzw. Schüler", klasse, Schueler, "konflikt", ohneKind, null));
        else
        {
            zeilen.Add(new SammelZeileDto("schueler", kindName ?? "Schülerin bzw. Schüler", kindKlasse, Schueler, "neu", null, null));
            neue.Add((new Benutzer { Benutzername = Schueler, Rolle = BenutzerRolle.Schueler, SchuelerId = kindId },
                zeilen.Count - 1));
        }

        // 4. Eltern (mit dem Kind verknüpft)
        if (el != null)
            zeilen.Add(new SammelZeileDto("eltern", "Eltern", null, el.Benutzername, "vorhanden", null, null));
        else if (kindId == null)
            zeilen.Add(new SammelZeileDto("eltern", "Eltern", null, Eltern, "konflikt",
                "Ohne Kind kein Elternkonto – siehe Schülerkonto.", null));
        else
        {
            zeilen.Add(new SammelZeileDto("eltern", $"Eltern von {kindName}", kindKlasse, Eltern, "neu", null, null));
            neue.Add((new Benutzer { Benutzername = Eltern, Rolle = BenutzerRolle.Eltern }, zeilen.Count - 1));
        }

        int angelegt = 0;
        if (anlegen && neue.Count > 0)
        {
            string pw = PasswortRegeln.StartPasswort();
            var jetzt = DateTime.UtcNow;
            foreach (var (konto, _) in neue)
            {
                konto.PasswortHash = PasswortHasher.Hash(pw);
                konto.MussPasswortAendern = true;
                konto.PasswortGeaendertAm = jetzt;
                konto.AngelegtAm = jetzt;
                db.Benutzer.Add(konto);
            }
            await db.SaveChangesAsync(ct);   // Ids für Verknüpfung und Protokoll
            string vermerk = $"Testkonten ({Betrieb.ArtText(produktiv)}); ";
            foreach (var (konto, zeile) in neue)
            {
                zeilen[zeile] = zeilen[zeile] with { Status = "angelegt", StartPasswort = pw };
                string details = vermerk + KontenService.Zuordnung(konto);
                if (konto.Rolle == BenutzerRolle.Eltern && kindId is int kind)
                {
                    db.ElternVerknuepfungen.Add(new ElternVerknuepfung
                    {
                        ElternKontoId = konto.Id, SchuelerId = kind, Seit = jetzt, IstPseudo = true
                    });
                    details += $", Kind Schüler-Id {kind}";
                }
                KontenService.Protokoll(db, akteur, KontenService.Aktion.Angelegt, konto, details);
            }
            await db.SaveChangesAsync(ct);
            angelegt = neue.Count;
        }

        var hinweise = new List<string>();
        bool mitEltern = zeilen.Any(z => z.Schluessel == "eltern" && z.Status is "neu" or "angelegt" or "vorhanden");
        var eltern = mitEltern ? await einst.ElternAsync(db, ct) : null;
        if (eltern != null && !eltern.An)
            hinweise.Add("Der Elternzugang ist ausgeschaltet – zum Ausprobieren des Elternkontos in den Einstellungen (Karte " +
                         "„Eltern“) den Elternzugang und mindestens einen Bereich (z. B. „Eltern sehen den Plan (Sek I)“) einschalten.");
        else if (eltern != null && !(eltern.PlanSekI || eltern.FehlzeitenSekI || eltern.HausaufgabenSekI || eltern.ThemenSekI))
            hinweise.Add("Für Eltern ist noch kein Bereich der Sek I freigegeben – zum Ausprobieren in den Einstellungen (Karte " +
                         "„Eltern“) z. B. „Eltern sehen den Plan (Sek I)“ einschalten.");   // LT-B3
        if (angelegt > 0)
            hinweise.Add("Alle neuen Testkonten haben dasselbe Startpasswort; bei der ersten Anmeldung legt jedes ein eigenes fest.");

        return new Ergebnis(200, null, new SammelErgebnisDto(
            "Test",
            zeilen,
            Neu: zeilen.Count(z => z.Status == "neu"),
            Vorhanden: zeilen.Count(z => z.Status == "vorhanden"),
            Angelegt: angelegt,
            Konflikte: zeilen.Count(z => z.Status == "konflikt"),
            Grundplan: version?.Bezeichnung,
            Hinweise: hinweise));
    }

    private static string Anzeige(string rolle, string? kuerzel)
        => string.IsNullOrWhiteSpace(kuerzel) ? rolle : $"{rolle} {kuerzel.Trim()}";
}
