using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using VertretungApi.Data;
using VertretungApi.Dtos;
using VertretungApi.Helpers;
using VertretungApi.Model;

namespace VertretungApi.Services;

// =====================================================================
//  EB-1a – Umstellung auf Echtbetrieb (Entscheidungen 365–379, vereinfacht mit 389–396, Nutzer 02.12.2026).
//
//  Grundsatz (389): Die API erzwingt nur, was die Daten technisch schützt bzw. Probe- und Echtdaten trennt. Alles
//  Organisatorische und Rechtliche ist eine Checkliste; die Freigabe der echten Daten dokumentiert, dass die Schule die
//  Verantwortung übernimmt (Protokoll der Einstellungen mit den offenen Punkten).
//
//  Ablauf: Installation im Probebetrieb → auf dem Server „vertretung echtbetrieb“ (EB-1b) → in der App Kontomenü → „Betrieb“:
//    1. „Probedaten entfernen…“ (Pflicht; nur im Echtbetrieb und nur ohne echte Daten)
//    2. Checkliste mit 7 Punkten (§ unten) – nichts davon ist Pflicht außer Punkt 1
//    3. „Echte Daten freigeben…“ mit Passwort; sind Punkte offen, zusätzlich das Häkchen „Ich verantworte die Freigabe“
//  Bis zur Freigabe nimmt die API keinen echten SchILD-Import an (Sperre „Freigabe“ in SchildImportService, schon die Vorschau –
//  ohne Zeilen). Vertretungen, Kalender und Grundplan sind nicht gesperrt (391).
//
//  Zustand ohne Migration (374) als Schlüssel „Umstellung.*“ in der Tabelle Einstellungen (nicht im Katalog, also nicht in der
//  Einstellungsmaske; PUT api/einstellungen lehnt sie ab). Wert = JSON (Häkchen, Text, Kennung bzw. offene Punkte),
//  GeaendertAm/Von = bestätigt am/von. Jede Änderung steht im Protokoll der Einstellungen.
//
//  „Probedaten entfernen“ (368, 394): Behalten-Liste statt Lösch-Liste – es bleiben die Admin-Konten (unverändert, mit Passwort,
//  zweitem Faktor, Kürzel), die Einstellungen und ihr Protokoll. Alle übrigen Tabellen des Datenmodells werden geleert, auch
//  künftige (die Liste kommt aus dem EF-Modell; Reihenfolge nach den Fremdschlüsseln, abhängige zuerst), in EINER Transaktion.
//  Die Einordnung prüft der Start in der Entwicklung (sonst startet die API dort nicht) und der TS-Lauf (396).
//
//  Rückweg (366, 395): Startet die API im Probebetrieb, nimmt sie die Freigabe und den Vermerk „Probedaten entfernt“ zurück
//  (die Bestätigungen bleiben). Enthält die Datenbank echte Schüler bzw. einen echten SchILD-Import, startet sie im
//  Probebetrieb nicht (Rückgabe 78, EB-1a-N 398 – systemd versucht es dann nicht immer wieder).
//
//  EB-1a-N (02.12.2026): „Probedaten entfernen“ geht nur vor der Freigabe (399) – danach können schon echte Konten, Pläne und
//  Vertretungen da sein, auch ohne echten SchILD-Import. Punkt 1 zählt echte Daten im Echtbetrieb immer (B1); Texte mit
//  Einzahl/Mehrzahl (B2, B3).
// =====================================================================

public static class Umstellung
{
    public const string Praefix = "Umstellung.";
    public const string ProbedatenEntfernt = "Umstellung.ProbedatenEntfernt";
    public const string Freigabe = "Umstellung.Freigabe";
    public const string Sicherung = "Umstellung.Sicherung";
    public const string Schild = "Umstellung.SchildSchluessel";
    public const string Unterlagen = "Umstellung.Unterlagen";

    public const int MaxText = 1000;
    public const string KontoAktion = "Probedaten entfernt";

    private static readonly Regex KennungMuster = new(@"^[0-9A-F]{4}-[0-9A-F]{4}$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Titel eines Schlüssels „Umstellung.*“ für das Protokoll der Einstellungen (null = kein solcher Schlüssel).</summary>
    public static string? Titel(string schluessel) => schluessel switch
    {
        ProbedatenEntfernt => "Umstellung: Probedaten entfernt",
        Freigabe => "Umstellung: echte Daten freigegeben",
        Sicherung => "Umstellung: Sicherung – Schlüssel, Kopie, Anbieter",
        Schild => "Umstellung: SchILD-Schlüssel für echte Daten",
        Unterlagen => "Umstellung: Zuständigkeit und Unterlagen",
        _ => null
    };

    // -----------------------------------------------------------------
    //  Punkte mit Bestätigung (393)
    // -----------------------------------------------------------------

    private sealed record HakenDef(string Id, string Kurz, string Text);

    private sealed record BestaetigungDef(string Id, string Schluessel, string Titel, HakenDef[] Haken, string? TextTitel,
        bool TextPflicht, bool MitKennung);

    private static readonly BestaetigungDef DefSicherung = new("sicherungOrga", Sicherung, "Sicherung: Schlüssel, Kopie, Anbieter",
        new[]
        {
            new HakenDef("schluessel", "Schlüssel offline",
                "Der private Sicherungsschlüssel liegt nur offline (mit Kennwort geschützt), nicht auf dem Server."),
            new HakenDef("kopie", "Kopie außerhalb",
                "Eine Kopie der Sicherung liegt außerhalb des Servers (z. B. in der Schule) – sie wird regelmäßig geholt."),
            new HakenDef("anbieter", "Sicherung des Anbieters",
                "Die Sicherung des Anbieters (Snapshots) ist abgeschaltet oder im Löschkonzept berücksichtigt."),
        },
        "Wo liegen Schlüssel und Kopie, wer holt die Kopie? (keine Kennwörter)", false, false);

    private static readonly BestaetigungDef DefSchild = new("schild", Schild, "SchILD-Schlüssel für echte Daten",
        new[]
        {
            new HakenDef("gesichert", "gesichert",
                "Der SchILD-Schlüssel für echte Daten ist im Desktop angelegt, seine Sicherungsdatei liegt getrennt vom " +
                "Verwaltungsrechner (mit Kennwort)."),
        },
        null, false, true);

    private static readonly BestaetigungDef DefUnterlagen = new("unterlagen", Unterlagen, "Zuständigkeit und Unterlagen",
        new[]
        {
            new HakenDef("av", "AV-Vertrag", "Vertrag zur Auftragsverarbeitung mit dem Anbieter des Servers"),
            new HakenDef("vvt", "Verzeichnis", "Eintrag im Verzeichnis der Verarbeitungstätigkeiten"),
            new HakenDef("dsfa", "DSFA", "Datenschutz-Folgenabschätzung (bzw. begründet, warum keine nötig ist)"),
            new HakenDef("tom", "TOM", "Technische und organisatorische Maßnahmen des Anbieters geprüft"),
            new HakenDef("art13", "Art. 13", "Datenschutzhinweise nach Art. 13 DSGVO für Schüler, Eltern und Lehrkräfte"),
            new HakenDef("personalrat", "Personalrat", "Dienstvereinbarung bzw. Beteiligung des Personalrats"),
            new HakenDef("geraete", "Nutzungsordnung",
                "Nutzungsordnung, auch für private Geräte (Genehmigung nach § 2 Abs. 2 VO-DV I)"),
        },
        "Wer betreut den Betrieb? (Updates von Server und Programm, Überwachung, Kontrolle der Sicherung – Schule, Schulträger " +
        "oder Dienstleister mit Namen)", true, false);

    private static readonly BestaetigungDef[] Bestaetigungen = { DefSicherung, DefSchild, DefUnterlagen };

    /// <summary>Gespeicherter Wert eines Schlüssels „Umstellung.*“ (JSON).</summary>
    private sealed class Wert
    {
        public List<string>? Haken { get; set; }
        public string? Text { get; set; }
        public string? Kennung { get; set; }
        public List<string>? Offen { get; set; }      // Freigabe: offene Punkte bei der Freigabe
        public long? Anzahl { get; set; }             // Probedaten entfernt: Datensätze
    }

    private static Wert? Lesen(Einstellung? z)
    {
        if (z?.Wert is not string w || w.Length == 0) return null;
        try { return JsonSerializer.Deserialize<Wert>(w, Json); }
        catch (JsonException) { return new Wert { Text = w }; }
    }

    private static string Schreiben(Wert w) => JsonSerializer.Serialize(w, Json);

    /// <summary>„am 02.12.2026, 18:40 von admin“ bzw. null.</summary>
    private static string? AmVon(Einstellung? z)
        => z?.GeaendertAm is DateTime t
            ? $"am {Betriebsstatus.Zeit(t)}" + (string.IsNullOrWhiteSpace(z.GeaendertVon) ? "" : $" von {z.GeaendertVon}")
            : null;

    // -----------------------------------------------------------------
    //  Lesen
    // -----------------------------------------------------------------

    /// <summary>Sind die echten Daten freigegeben? (Sperre „Freigabe“ im SchILD-Import – ohne Zwischenspeicher.)</summary>
    public static Task<bool> FreigegebenAsync(AppDbContext db, CancellationToken ct = default)
        => db.Einstellungen.AsNoTracking().AnyAsync(e => e.Schluessel == Freigabe && e.Wert != null, ct);

    private static async Task<Dictionary<string, Einstellung>> ZeilenAsync(AppDbContext db, CancellationToken ct)
        => await db.Einstellungen.AsNoTracking()
            .Where(e => e.Schluessel.StartsWith(Praefix))
            .ToDictionaryAsync(e => e.Schluessel, StringComparer.Ordinal, ct);

    /// <summary>Echte Daten in der Datenbank: Schüler ohne Pseudo-Marker bzw. ein echter SchILD-Import.</summary>
    public static async Task<(int Schueler, int Importe)> EchteDatenAsync(AppDbContext db, CancellationToken ct = default)
        => (await db.Schueler.CountAsync(s => !s.IstPseudo, ct),
            await db.SchildImportProtokolle.CountAsync(p => !p.IstPseudo, ct));

    /// <summary>EB-1a-N (B3): „1 Datensatz“ bzw. „n Datensätze“.</summary>
    public static string DatensaetzeText(long n)
        => n == 1 ? "1 Datensatz" : $"{n.ToString(CultureInfo.InvariantCulture)} Datensätze";

    /// <summary>EB-1a-N (B2): „1 Punkt“ bzw. „n Punkte“.</summary>
    public static string PunkteText(int n) => n == 1 ? "1 Punkt" : $"{n} Punkte";

    /// <summary>EB-1a-N (B3): „3 Schüler, 1 echter SchILD-Import“ (Meldungen zu echten Daten).</summary>
    public static string EchteDatenText(int schueler, int importe)
        => $"{schueler} Schüler, " + (importe == 1 ? "1 echter SchILD-Import" : $"{importe} echte SchILD-Importe");

    /// <summary>Karte „Umstellung auf Echtbetrieb“: die 7 Punkte, Freigabe, Zahl der offenen Punkte.</summary>
    /// <param name="https">Die Anfrage kam über HTTPS (nach den Angaben des Proxys).</param>
    public static async Task<BtUmstellungDto> StandAsync(AppDbContext db, Schuleinstellungen einst, Betriebsstatus status,
        IConfiguration cfg, bool produktiv, bool https, CancellationToken ct = default)
    {
        bool echt = Betrieb.Echtbetrieb(produktiv);
        var zeilen = await ZeilenAsync(db, ct);
        var punkte = new List<BtPunktDto>();

        // 1. Probedaten entfernt (Pflicht). EB-1a-N: echte Daten im Echtbetrieb immer zählen (B1 – vorher nur, solange nicht
        // entfernt war; dann blieb der Knopf nach dem ersten Import stehen). Der Knopf folgt EntfernenMoeglichAsync: nur im
        // Echtbetrieb, ohne echte Daten und vor der Freigabe (399).
        zeilen.TryGetValue(ProbedatenEntfernt, out var pd);
        zeilen.TryGetValue(Freigabe, out var fg);
        bool entfernt = pd?.Wert != null;
        bool freigegeben = fg?.Wert != null;
        bool echteDaten = false;
        if (echt)
        {
            var (s, i) = await EchteDatenAsync(db, ct);
            echteDaten = s + i > 0;
        }
        const string nichtsMehr = " – hier wird nichts mehr entfernt.";
        string pdText = entfernt
            ? $"Erledigt {AmVon(pd)}" + (Lesen(pd)?.Anzahl is long n ? $" – {DatensaetzeText(n)} entfernt." : ".") +
              (!echt ? ""
               : echteDaten ? " Inzwischen sind echte Daten da" + nichtsMehr
               : freigegeben ? " Die echten Daten sind freigegeben" + nichtsMehr
               : "")
            : !produktiv ? "Nur im Echtbetrieb (in der Entwicklung gibt es dafür „Seed-Schüler entfernen“ im Desktop)."
            : Betrieb.LokalerTest ? "Nicht im lokalen Test – er läuft immer im Probebetrieb (keine Umstellung auf den Echtbetrieb)."
            : !echt ? "Geht erst nach dem Umstellen auf dem Server („vertretung echtbetrieb“)."
            : echteDaten ? "Es sind schon echte Daten da (Schüler bzw. ein echter SchILD-Import)" + nichtsMehr
            : freigegeben ? "Die echten Daten sind schon freigegeben" + nichtsMehr
            : "Alles aus dem Probebetrieb kommt weg: Schüler, Klassenbuch, Pläne, Vertretungen, Konten (außer Admin) und " +
              "Protokolle. Es bleiben nur die Admin-Konten (mit Passwort und zweitem Faktor) und die Einstellungen. Ohne diesen " +
              "Schritt ist keine Freigabe möglich.";
        punkte.Add(new BtPunktDto("probedaten", 1, "Probedaten entfernt", "knopf", entfernt ? "gruen" : "gelb", pdText, true,
            null, null, null, echt && !echteDaten && !freigegeben));

        // 2. HTTPS und Startprüfung
        bool erzwingen = cfg.GetValue(Betrieb.HttpsErzwingenSchluessel, true);
        var tListe = new List<string>();
        if (!https) tListe.Add("Diese Seite ist nicht über HTTPS aufgerufen.");
        if (!erzwingen) tListe.Add("„HTTPS erzwingen“ ist aus (Einstellung Betrieb:HttpsErzwingen).");
        tListe.AddRange(Betrieb.StartHinweise.Select(h => "Startprüfung: " + h));
        bool tOk = tListe.Count == 0;
        punkte.Add(new BtPunktDto("technik", 2, "HTTPS und Startprüfung", "automatisch", tOk ? "gruen" : "gelb",
            tOk ? "Die App läuft über HTTPS, die Startprüfung hatte keine Hinweise."
                : Betrieb.LokalerTest
                    ? "Im lokalen Test ohne Bedeutung (er läuft bewusst über http) – auf einem Server der Schule zu prüfen:"   // LT-B2
                    : "Bitte prüfen (Einstellungsdatei auf dem Server, danach „vertretung neustart“):",
            false, tOk ? null : tListe, null, null, false));

        // 3. Sicherung und Rücksicherungstest (Vermerke, Betriebsstatus)
        var sListe = status.SicherungProbleme();
        bool sOk = sListe.Count == 0;
        punkte.Add(new BtPunktDto("sicherung", 3, "Sicherung und Rücksicherungstest", "automatisch", sOk ? "gruen" : "gelb",
            sOk ? $"Die letzte Sicherung (öffentlicher Schlüssel) ist höchstens {Betriebsstatus.SicherungMaxStunden} Stunden alt " +
                  "und wurde vor dem Verschlüsseln geprüft; der Volltest mit dem privaten Schlüssel ist höchstens ein halbes Jahr alt."
                : Betrieb.LokalerTest
                    ? "Im lokalen Test nicht eingerichtet – auf einem Server der Schule nötig:"   // LT-B2
                    : "Noch offen (Einzelheiten auf dem Server: „vertretung status“):",
            false, sOk ? null : sListe, null, null, false));

        // 4. Sicherung: Schlüssel, Kopie, Anbieter (Bestätigung)
        punkte.Add(BestaetigungPunkt(DefSicherung, 4, zeilen));

        // 5. SchILD-Schlüssel für echte Daten (Bestätigung)
        punkte.Add(BestaetigungPunkt(DefSchild, 5, zeilen));

        // 6. Fragen an die bzw. den DSB (automatisch, aus den Einstellungen)
        var alle = await einst.ZeilenAsync(db, ct);
        var offenDsb = EinstellungsKatalog.Alle
            .Where(d => d.MitDsb && !(alle.TryGetValue(d.Schluessel, out var z) && z.AbgestimmtAm != null))
            .Select(d => d.Titel).ToList();
        int dsbGesamt = EinstellungsKatalog.Alle.Count(d => d.MitDsb);
        var dListe = offenDsb.Take(12).ToList();
        if (offenDsb.Count > dListe.Count) dListe.Add($"… und {offenDsb.Count - dListe.Count} weitere");
        punkte.Add(new BtPunktDto("dsb", 6, "Fragen an die bzw. den Datenschutzbeauftragten", "automatisch",
            offenDsb.Count == 0 ? "gruen" : "gelb",
            offenDsb.Count == 0
                ? $"Alle {dsbGesamt} Einstellungen mit Datenschutzwirkung sind abgestimmt („abgestimmt am / mit“)."
                : $"{offenDsb.Count} von {dsbGesamt} Einstellungen mit Datenschutzwirkung sind noch nicht abgestimmt – auch die, " +
                  "die auf Standard stehen (Einstellungen → „abgestimmt am / mit“):",
            false, offenDsb.Count == 0 ? null : dListe, null, "einstellungen", false));

        // 7. Zuständigkeit und Unterlagen (Bestätigung)
        punkte.Add(BestaetigungPunkt(DefUnterlagen, 7, zeilen));

        int offen = punkte.Count(p => p.Ampel != "gruen");

        // Freigabe (fg, freigegeben: oben bei Punkt 1)
        BtFreigabeDto freigabe;
        if (freigegeben)
        {
            var w = Lesen(fg);
            freigabe = new BtFreigabeDto(true, AmVon(fg), w?.Offen ?? new List<string>(), false, null);
        }
        else
        {
            string? grund = Betrieb.LokalerTest ? "Nie im lokalen Test – echte Daten nur auf einem Server im Echtbetrieb."
                : !echt ? "Nur im Echtbetrieb."
                : !entfernt ? "Zuerst „Probedaten entfernen“."
                : null;
            freigabe = new BtFreigabeDto(false, null, null, grund == null, grund);
        }

        string text = !produktiv
            ? "Entwicklung – hier gibt es keine Umstellung. Die Liste zeigt, was vor echten Daten zu tun ist; die Bestätigungen " +
              "lassen sich zum Ausprobieren setzen."
            // LT (437, F4): im lokalen Test keine Umstellung – Startprüfung verlangt den Probebetrieb
            : Betrieb.LokalerTest
            ? "Lokaler Test – nur Testdaten, nur auf diesem Rechner. Eine Umstellung auf den Echtbetrieb gibt es hier nicht; echte " +
              "Daten gehören auf einen Server der Schule (Anleitung „Server einrichten und betreiben“). Die Liste zeigt, was dort vor " +
              "echten Daten zu tun ist; die Bestätigungen lassen sich zum Ausprobieren setzen."
            : !echt
            ? "Probebetrieb – nur Testdaten. Umgestellt wird auf dem Server mit „vertretung echtbetrieb“. Die Bestätigungen " +
              "kannst du schon jetzt vorbereiten."
            : freigegeben
            ? $"Echtbetrieb – die echten Daten sind freigegeben {freigabe.Bestaetigt}. Die Punkte bleiben zur Kontrolle; die " +
              "Bestätigungen lassen sich weiter ändern (Protokoll der Einstellungen)."
            : "Echtbetrieb – die echten Daten sind noch nicht freigegeben. Bis dahin nimmt die App keinen SchILD-Import an. " +
              "Pflicht ist nur „Probedaten entfernen“; die übrigen Punkte sind eine Checkliste. Offene Punkte nennt die Freigabe " +
              "im Protokoll – die Verantwortung trägt die Schule.";

        return new BtUmstellungDto(Betrieb.Art(produktiv), text, freigabe, offen, punkte);
    }

    private static BtPunktDto BestaetigungPunkt(BestaetigungDef d, int nr, Dictionary<string, Einstellung> zeilen)
    {
        zeilen.TryGetValue(d.Schluessel, out var z);
        var w = Lesen(z);
        var an = new HashSet<string>(w?.Haken ?? new List<string>(), StringComparer.Ordinal);
        var haken = d.Haken.Select(h => new BtHakenDto(h.Id, h.Text, an.Contains(h.Id))).ToList();
        int zahl = haken.Count(h => h.An);
        bool textDa = !string.IsNullOrWhiteSpace(w?.Text);
        bool gruen = zahl == d.Haken.Length && (!d.TextPflicht || textDa);
        string text;
        if (z == null) text = "Noch nicht bestätigt.";
        else if (gruen) text = $"Bestätigt {AmVon(z)}.";
        else
        {
            var fehlt = new List<string>();
            if (zahl < d.Haken.Length) fehlt.Add($"{zahl} von {d.Haken.Length} Häkchen");
            if (d.TextPflicht && !textDa) fehlt.Add("Zuständigkeit fehlt");
            text = $"Teilweise bestätigt {AmVon(z)} – {string.Join(", ", fehlt)}.";
        }
        return new BtPunktDto(d.Id, nr, d.Titel, "bestaetigung", gruen ? "gruen" : "gelb", text, false, null,
            new BtBestaetigungDto(haken, w?.Text, d.TextTitel, d.TextPflicht, w?.Kennung, d.MitKennung, AmVon(z)),
            null, false);
    }

    /// <summary>Für das Band der Admins (api/auth/me) und den Status des Desktops: Art, Freigabe, offene Punkte, Sicherung.</summary>
    public static async Task<object> BandAsync(AppDbContext db, Schuleinstellungen einst, Betriebsstatus status,
        IConfiguration cfg, bool produktiv, bool https, CancellationToken ct = default)
    {
        var u = await StandAsync(db, einst, status, cfg, produktiv, https, ct);
        bool echt = Betrieb.Echtbetrieb(produktiv);
        return new
        {
            art = Betrieb.Art(produktiv),
            lokalerTest = Betrieb.LokalerTest,   // LT (437)
            freigegeben = u.Freigabe.Freigegeben,
            offen = u.Offen,
            umstellungOffen = echt && !u.Freigabe.Freigegeben,
            sicherungFehlt = echt && u.Freigabe.Freigegeben && status.SicherungFehlt(),
        };
    }

    // -----------------------------------------------------------------
    //  Bestätigen bzw. zurücknehmen (395: jederzeit, in jeder Betriebsart, protokolliert)
    // -----------------------------------------------------------------

    public sealed record Ergebnis(int Status, string? Fehler = null, string? Meldung = null, string? Feld = null);

    public static async Task<Ergebnis> PunktSetzenAsync(AppDbContext db, Schuleinstellungen einst, BtPunktSetzenDto? dto,
        string akteur, CancellationToken ct = default)
    {
        var d = Bestaetigungen.FirstOrDefault(x => string.Equals(x.Id, dto?.Punkt, StringComparison.Ordinal));
        if (dto == null || d == null)
            return new Ergebnis(400, "Diesen Punkt gibt es nicht (erlaubt: sicherungOrga, schild, unterlagen).", Feld: "punkt");

        var gewaehlt = new HashSet<string>(StringComparer.Ordinal);
        foreach (var h in dto.Haken ?? new List<string>())
        {
            if (!d.Haken.Any(x => x.Id == h))
                return new Ergebnis(400, $"Das Häkchen „{Kurz(h ?? "", 40)}“ gibt es bei diesem Punkt nicht.", Feld: "haken");
            gewaehlt.Add(h);
        }
        string? text = TextBereinigen(dto.Text);
        if (text != null && text.Length > MaxText)
            return new Ergebnis(400, $"Der Text ist zu lang (höchstens {MaxText} Zeichen).", Feld: "text");
        if (text != null && d.TextTitel == null) text = null;
        string? kennung = string.IsNullOrWhiteSpace(dto.Kennung) ? null : dto.Kennung.Trim().ToUpperInvariant();
        if (kennung != null && !d.MitKennung)
            return new Ergebnis(400, "Eine Kennung gibt es nur beim SchILD-Schlüssel.", Feld: "kennung");
        if (kennung != null && !KennungMuster.IsMatch(kennung))
            return new Ergebnis(400, "Die Kennung hat die Form „1A2B-3C4D“ (wie im Desktop beim SchILD-Schlüssel angezeigt).",
                Feld: "kennung");

        var neu = new Wert
        {
            Haken = d.Haken.Select(x => x.Id).Where(gewaehlt.Contains).ToList(),
            Text = text,
            Kennung = kennung,
        };
        bool leer = neu.Haken.Count == 0 && neu.Text == null && neu.Kennung == null;

        var z = await db.Einstellungen.FirstOrDefaultAsync(e => e.Schluessel == d.Schluessel, ct);
        string? altText = z == null ? null : KurzText(d, Lesen(z));
        string? neuText = leer ? null : KurzText(d, neu);
        if (altText == neuText) return new Ergebnis(200, Meldung: $"Unverändert: {d.Titel}.");

        var jetzt = DateTime.UtcNow;
        if (leer)
        {
            if (z != null) db.Einstellungen.Remove(z);
        }
        else
        {
            if (z == null)
            {
                z = new Einstellung { Schluessel = d.Schluessel };
                db.Einstellungen.Add(z);
            }
            z.Wert = Schreiben(neu);
            z.GeaendertAm = jetzt;
            z.GeaendertVon = akteur;
            z.AbgestimmtAm = null;
            z.AbgestimmtMit = null;
        }
        db.EinstellungsProtokolle.Add(new EinstellungsProtokoll
        {
            Zeit = jetzt,
            Akteur = akteur,
            Schluessel = d.Schluessel,
            Alt = altText ?? "nicht bestätigt",
            Neu = neuText ?? "zurückgenommen",
        });
        await db.SaveChangesAsync(ct);
        einst.Verwerfen();
        return new Ergebnis(200, Meldung: leer ? $"Zurückgenommen: {d.Titel}." : $"Gespeichert: {d.Titel}.");
    }

    /// <summary>Lesbarer Kurztext fürs Protokoll: „2 von 3: Schlüssel offline, Kopie außerhalb · Text: …“.</summary>
    private static string KurzText(BestaetigungDef d, Wert? w)
    {
        var an = (w?.Haken ?? new List<string>()).ToHashSet(StringComparer.Ordinal);
        var kurz = d.Haken.Where(h => an.Contains(h.Id)).Select(h => h.Kurz).ToList();
        var teile = new List<string> { $"{kurz.Count} von {d.Haken.Length}" + (kurz.Count > 0 ? ": " + string.Join(", ", kurz) : "") };
        if (!string.IsNullOrWhiteSpace(w?.Kennung)) teile.Add($"Kennung {w!.Kennung}");
        if (!string.IsNullOrWhiteSpace(w?.Text)) teile.Add("Text: " + Kurz(w!.Text!.Replace('\n', ' '), 300));
        return string.Join(" · ", teile);
    }

    private static string? TextBereinigen(string? s)
    {
        if (s == null) return null;
        var t = new string(s.Replace("\r\n", "\n").Replace('\r', '\n')
            .Where(c => c == '\n' || !char.IsControl(c)).ToArray()).Trim();
        return t.Length == 0 ? null : t;
    }

    private static string Kurz(string s, int max) => s.Length > max ? s[..max] + " …" : s;

    // -----------------------------------------------------------------
    //  Freigabe der echten Daten (390)
    // -----------------------------------------------------------------

    /// <summary>Schreibt die Freigabe (der Aufrufer hat Betriebsart, Pflichtpunkt, Verantwortung und Passwort geprüft).</summary>
    public static async Task FreigabeSchreibenAsync(AppDbContext db, Schuleinstellungen einst, IReadOnlyList<string> offen,
        string akteur, CancellationToken ct = default)
    {
        var jetzt = DateTime.UtcNow;
        var z = await db.Einstellungen.FirstOrDefaultAsync(e => e.Schluessel == Freigabe, ct);
        if (z == null)
        {
            z = new Einstellung { Schluessel = Freigabe };
            db.Einstellungen.Add(z);
        }
        z.Wert = Schreiben(new Wert { Offen = offen.ToList() });
        z.GeaendertAm = jetzt;
        z.GeaendertVon = akteur;
        db.EinstellungsProtokolle.Add(new EinstellungsProtokoll
        {
            Zeit = jetzt,
            Akteur = akteur,
            Schluessel = Freigabe,
            Alt = "nicht freigegeben",
            Neu = "freigegeben",
            Details = offen.Count == 0
                ? "alle Punkte der Checkliste erledigt"
                : $"offen bei der Freigabe ({offen.Count}), in Verantwortung der Schule: " + string.Join("; ", offen),
        });
        await db.SaveChangesAsync(ct);
        einst.Verwerfen();
    }

    // -----------------------------------------------------------------
    //  Probedaten entfernen (368, 394)
    // -----------------------------------------------------------------

    /// <summary>Behalten-Liste: diese Tabellen bleiben; von „Benutzer“ nur die Admin-Konten.</summary>
    public static readonly IReadOnlyList<string> BehaltenListe = new[] { "Benutzer", "Einstellungen", "EinstellungsProtokolle" };

    /// <summary>Konten: nur die Nicht-Admin-Konten werden gelöscht.</summary>
    public const string KontenTabelle = "Benutzer";

    /// <summary>Eine zu leerende Tabelle: Name, SQL-Name (mit Anführungszeichen), nur Nicht-Admin-Konten.</summary>
    public sealed record Tabelle(string Name, string Sql, bool NurNichtAdmin);

    /// <summary>Reihenfolge des Leerens (abhängige zuerst), behaltene Tabellen, Zahl aller Tabellen, Probleme der Einordnung.</summary>
    public sealed record TabellenPlan(IReadOnlyList<Tabelle> Leeren, IReadOnlyList<string> Behalten, int Gesamt,
        IReadOnlyList<string> Probleme);

    /// <summary>
    /// Ordnet jede Tabelle des Datenmodells ein: Behalten-Liste oder leeren (auch künftige Tabellen – sie stehen in keiner
    /// Liste). Probleme: ein Name der Behalten-Liste fehlt im Modell, eine behaltene Tabelle verweist auf eine geleerte, die
    /// Fremdschlüssel bilden einen Kreis, ein Tabellenname enthält ein Anführungszeichen.
    /// </summary>
    public static TabellenPlan Plan(DbContext db)
    {
        var probleme = new List<string>();
        var typen = db.Model.GetEntityTypes()
            .Where(e => e.GetTableName() != null && e.FindOwnership() == null)
            .ToList();
        var tabellen = new Dictionary<string, string?>(StringComparer.Ordinal);       // Name → Schema
        var abhaengige = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);   // Tabelle → Tabellen, die auf sie verweisen
        foreach (var t in typen)
        {
            var name = t.GetTableName()!;
            tabellen[name] = t.GetSchema();
            if (!abhaengige.ContainsKey(name)) abhaengige[name] = new HashSet<string>(StringComparer.Ordinal);
        }
        var behalten = new HashSet<string>(BehaltenListe, StringComparer.Ordinal);
        foreach (var b in BehaltenListe)
            if (!tabellen.ContainsKey(b)) probleme.Add($"Die Tabelle „{b}“ der Behalten-Liste gibt es im Datenmodell nicht.");
        foreach (var t in typen)
        {
            var von = t.GetTableName()!;
            foreach (var fk in t.GetForeignKeys())
            {
                var auf = fk.PrincipalEntityType.GetTableName();
                if (auf == null || auf == von || !abhaengige.ContainsKey(auf)) continue;
                abhaengige[auf].Add(von);
                if (behalten.Contains(von) && von != KontenTabelle && !behalten.Contains(auf))
                    probleme.Add($"Die behaltene Tabelle „{von}“ verweist auf „{auf}“, die geleert wird.");
                if (von == KontenTabelle && auf != KontenTabelle)
                    probleme.Add($"Die Konten (Tabelle „{KontenTabelle}“) verweisen auf „{auf}“ – die Admin-Konten blieben ohne Ziel.");
            }
        }
        foreach (var tab in tabellen.Keys.Where(k => k.Contains('"') || (tabellen[k]?.Contains('"') ?? false)))
            probleme.Add($"Der Tabellenname „{tab}“ enthält ein Anführungszeichen.");

        var zuLeeren = new HashSet<string>(tabellen.Keys.Where(k => !behalten.Contains(k) || k == KontenTabelle), StringComparer.Ordinal);
        var reihenfolge = new List<string>();
        while (zuLeeren.Count > 0)
        {
            var frei = zuLeeren.Where(k => !abhaengige[k].Any(zuLeeren.Contains)).OrderBy(k => k, StringComparer.Ordinal).ToList();
            if (frei.Count == 0)
            {
                probleme.Add("Die Tabellen „" + string.Join("“, „", zuLeeren.OrderBy(k => k, StringComparer.Ordinal)) +
                             "“ verweisen im Kreis aufeinander – die Reihenfolge des Leerens ist nicht bestimmbar.");
                break;
            }
            reihenfolge.AddRange(frei);
            foreach (var f in frei) zuLeeren.Remove(f);
        }
        var leeren = reihenfolge.Select(k => new Tabelle(k,
            (tabellen[k] is string schema && schema.Length > 0 ? "\"" + schema + "\"." : "") + "\"" + k + "\"",
            k == KontenTabelle)).ToList();
        return new TabellenPlan(leeren, BehaltenListe.Where(tabellen.ContainsKey).ToList(), tabellen.Count, probleme);
    }

    // Lesbare Bereiche je Tabelle (unbekannte, z. B. künftige Tabellen: „weitere Tabelle …“)
    private static readonly (string Bereich, string[] Tabellen)[] Bereiche =
    {
        ("Schüler", new[] { "Schueler" }),
        ("Klassen, Kurse und Gruppen (mit Zugehörigkeiten)", new[] { "Lerngruppen", "Zugehoerigkeiten" }),
        ("Namen der Lehrkräfte", new[] { "Lehrkraefte" }),
        ("Klassenbuch (Stunden, Verlauf, Einstellungen je Unterricht)",
            new[] { "KlassenbuchLektionen", "KlassenbuchProtokolle", "UnterrichtEinstellungen" }),
        ("Fehlzeiten und Entschuldigungen", new[] { "Anwesenheiten", "Entschuldigungen" }),
        ("Einträge", new[] { "KlassenbuchEintraege" }),
        ("Krank- und Fehlmeldungen", new[] { "Meldungen" }),
        ("Elternzugang (Codes, Verknüpfungen)", new[] { "ElternCodes", "ElternVerknuepfungen" }),
        ("Konten (außer Admin)", new[] { "Benutzer" }),
        ("Vertretungen", new[] { "Tage", "Eintraege" }),
        ("Grundpläne und Kalender", new[] { "GrundplanVersionen", "GrundplanSlots", "Kalender", "FreieZeiten" }),
        ("Schuljahre (Abschluss, Archiv)", new[] { "Schuljahre" }),
        ("Protokolle (Konten, Anmeldungen, Ansichten, Downloads, SchILD-Importe)",
            new[] { "KontoProtokolle", "AnmeldeProtokolle", "LeseProtokolle", "DownloadProtokolle", "SchildImportProtokolle" }),
    };

    private static string BereichVon(string tabelle)
    {
        foreach (var (b, t) in Bereiche)
            if (t.Contains(tabelle, StringComparer.Ordinal)) return b;
        return $"weitere Tabelle „{tabelle}“";
    }

    private static int BereichNr(string bereich)
    {
        for (int i = 0; i < Bereiche.Length; i++)
            if (Bereiche[i].Bereich == bereich) return i;
        return Bereiche.Length;
    }

    public static readonly IReadOnlyList<string> Bleibt = new[]
    {
        "Admin-Konten, wie sie sind (Passwort, zweiter Faktor, Kürzel, Zuständigkeit) – Kürzel und Zuständigkeit danach prüfen",
        "Einstellungen der Schule mit „abgestimmt am / mit“ und ihr Protokoll",
        "Bestätigungen dieser Checkliste",
        "Sicherungen des Probebetriebs auf dem Server (bis zu ihrer Frist – damit bleibt der Weg zurück in den Probebetrieb offen)",
    };

    /// <summary>Geht „Probedaten entfernen“ jetzt? (Echtbetrieb, Tabellen eingeordnet, keine echten Daten.)</summary>
    public static async Task<(bool Moeglich, string? Grund)> EntfernenMoeglichAsync(AppDbContext db, bool produktiv,
        TabellenPlan plan, CancellationToken ct = default)
    {
        if (!produktiv)
            return (false, "Nur im Echtbetrieb – in der Entwicklung gibt es dafür „Seed-Schüler entfernen“ im Desktop.");
        if (Betrieb.LokalerTest)   // LT (437, F4)
            return (false, "Im lokalen Test wird hier nichts entfernt – er läuft immer im Probebetrieb (keine Umstellung auf den " +
                           "Echtbetrieb).");
        if (!Betrieb.Echtbetrieb(produktiv))
            return (false, "Im Probebetrieb wird hier nichts entfernt – erst auf dem Server umstellen („vertretung echtbetrieb“).");
        if (plan.Probleme.Count > 0)
            return (false, "Die Tabellen sind nicht vollständig eingeordnet: " + string.Join(" ", plan.Probleme));
        var (s, i) = await EchteDatenAsync(db, ct);
        if (s + i > 0)
            return (false, $"Es sind schon echte Daten vorhanden ({EchteDatenText(s, i)}) – hier wird nichts entfernt.");
        // EB-1a-N (399): nach der Freigabe nicht mehr – auch ohne echten Import können dann echte Konten, Pläne und
        // Vertretungen da sein. Ein Start im Probebetrieb nimmt die Freigabe zurück (395); dann geht es wieder.
        if (await FreigegebenAsync(db, ct))
            return (false, "Die echten Daten sind schon freigegeben – „Probedaten entfernen“ geht nur vorher (sonst könnten " +
                           "echte Konten, Pläne und Vertretungen verloren gehen).");
        return (true, null);
    }

    /// <summary>Zählt je Tabelle, was „Probedaten entfernen“ löschen würde (Konten: nur Nicht-Admin).</summary>
    public static async Task<BtProbedatenDto> ZaehlenAsync(AppDbContext db, bool produktiv, bool neu = false,
        CancellationToken ct = default)
    {
        var plan = Plan(db);
        var je = new List<(string Tabelle, long Anzahl)>();
        foreach (var t in plan.Leeren)
            je.Add((t.Name, await AnzahlAsync(db, t, ct)));
        var (moeglich, grund) = await EntfernenMoeglichAsync(db, produktiv, plan, ct);
        var bereiche = je.Where(x => x.Anzahl > 0)
            .GroupBy(x => BereichVon(x.Tabelle))
            .Select(g => new BtBereichDto(g.Key, g.Sum(x => x.Anzahl)))
            .OrderBy(b => BereichNr(b.Titel)).ThenBy(b => b.Titel, StringComparer.Ordinal)
            .ToList();
        return new BtProbedatenDto(moeglich, grund, je.Sum(x => x.Anzahl), bereiche, Bleibt, Pruefsumme(je),
            plan.Gesamt, plan.Behalten.Count, plan.Probleme, neu);
    }

    private static async Task<long> AnzahlAsync(AppDbContext db, Tabelle t, CancellationToken ct)
    {
        if (t.NurNichtAdmin) return await db.Benutzer.LongCountAsync(b => b.Rolle != BenutzerRolle.Admin, ct);
        string sql = "SELECT COUNT(*) AS \"Value\" FROM " + t.Sql;
        var werte = await db.Database.SqlQueryRaw<long>(sql).ToListAsync(ct);
        return werte.Count > 0 ? werte[0] : 0;
    }

    private static string Pruefsumme(IEnumerable<(string Tabelle, long Anzahl)> je)
    {
        var b = new StringBuilder();
        foreach (var (t, n) in je.OrderBy(x => x.Tabelle, StringComparer.Ordinal))
            b.Append(t).Append('=').Append(n.ToString(CultureInfo.InvariantCulture)).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(b.ToString())))[..16].ToLowerInvariant();
    }

    /// <summary>
    /// Leert alle Tabellen außer der Behalten-Liste (von „Benutzer“ nur die Nicht-Admin-Konten) in EINER Transaktion und
    /// vermerkt das (Kontenprotokoll, Einstellung „Umstellung.ProbedatenEntfernt“, Protokoll der Einstellungen).
    /// Der Aufrufer hat Betriebsart, echte Daten, Passwort und Prüfsumme geprüft.
    /// </summary>
    public static async Task<(long Gesamt, string Text)> EntfernenAsync(AppDbContext db, Schuleinstellungen einst,
        TabellenPlan plan, Benutzer ich, CancellationToken ct = default)
    {
        var je = new List<(string Tabelle, long Anzahl)>();
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            foreach (var t in plan.Leeren)
            {
                long n = t.NurNichtAdmin
                    ? await db.Benutzer.Where(b => b.Rolle != BenutzerRolle.Admin).ExecuteDeleteAsync(ct)
                    : await db.Database.ExecuteSqlRawAsync("DELETE FROM " + t.Sql, ct);
                je.Add((t.Name, n));
            }
            long gesamt = je.Sum(x => x.Anzahl);
            string text = BereicheText(je);
            var jetzt = DateTime.UtcNow;

            KontenService.Protokoll(db, ich.Benutzername, KontoAktion, ich, $"{DatensaetzeText(gesamt)} entfernt ({text})");
            var z = await db.Einstellungen.FirstOrDefaultAsync(e => e.Schluessel == ProbedatenEntfernt, ct);
            string? alt = z?.Wert == null ? null : $"entfernt {AmVon(z)}";
            if (z == null)
            {
                z = new Einstellung { Schluessel = ProbedatenEntfernt };
                db.Einstellungen.Add(z);
            }
            z.Wert = Schreiben(new Wert { Anzahl = gesamt });
            z.GeaendertAm = jetzt;
            z.GeaendertVon = ich.Benutzername;
            db.EinstellungsProtokolle.Add(new EinstellungsProtokoll
            {
                Zeit = jetzt,
                Akteur = ich.Benutzername,
                Schluessel = ProbedatenEntfernt,
                Alt = alt ?? "nicht entfernt",
                Neu = $"{DatensaetzeText(gesamt)} entfernt",
                Details = text.Length > 2000 ? text[..2000] : text,
            });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            einst.Verwerfen();
            return (gesamt, text);
        }
    }

    private static string BereicheText(IEnumerable<(string Tabelle, long Anzahl)> je)
    {
        var teile = je.Where(x => x.Anzahl > 0)
            .GroupBy(x => BereichVon(x.Tabelle))
            .OrderBy(g => BereichNr(g.Key))
            .Select(g => $"{g.Key}: {g.Sum(x => x.Anzahl)}")
            .ToList();
        return teile.Count == 0 ? "nichts zu entfernen" : string.Join("; ", teile);
    }

    // -----------------------------------------------------------------
    //  Beim Start (366, 395, 396)
    // -----------------------------------------------------------------

    /// <summary>
    /// Nach DatenbankStart, nur beim normalen Start (nicht bei admin-anlegen). Rückgabe 0 = weiter; sonst Start abbrechen mit
    /// diesem Rückgabewert (Grund im Log): 78 (Betrieb.RueckgabeKonfiguration, EB-1a-N 398) – Entwicklung: nicht jede Tabelle
    /// eingeordnet; Probebetrieb: echte Daten in der Datenbank („PROBEBETRIEB VERWEIGERT“); 1 – die Prüfung auf echte Daten ist
    /// fehlgeschlagen (Datenbank; systemd versucht es erneut). Im Probebetrieb werden die Freigabe und der Vermerk „Probedaten
    /// entfernt“ zurückgenommen; im Echtbetrieb ohne Freigabe steht ein Hinweis im Log.
    /// </summary>
    public static async Task<int> BeimStartAsync(WebApplication app, bool produktiv)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var log = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Betrieb");

        if (!produktiv)
        {
            var plan = Plan(db);
            if (plan.Probleme.Count > 0)
            {
                foreach (var p in plan.Probleme) log.LogCritical("Probedaten entfernen – Einordnung der Tabellen: {Problem}", p);
                log.LogCritical("Die API startet in der Entwicklung nicht, solange nicht jede Tabelle eingeordnet ist " +
                                "(Services/Umstellung.cs, Behalten-Liste).");
                return Betrieb.RueckgabeKonfiguration;
            }
            log.LogInformation("Probedaten entfernen: {Gesamt} Tabellen eingeordnet – {Behalten} behalten, {Leeren} werden geleert " +
                               "(davon „{Konten}“ nur ohne Admin-Konten).", plan.Gesamt, plan.Behalten.Count, plan.Leeren.Count,
                KontenTabelle);
            return 0;
        }

        try
        {
            if (Betrieb.Probebetrieb)
            {
                var (schueler, importe) = await EchteDatenAsync(db);
                if (schueler + importe > 0)
                {
                    log.LogCritical("PROBEBETRIEB VERWEIGERT: Die Datenbank enthält echte Daten ({Daten}) – im Probebetrieb " +
                                    "dürfen nur Testdaten liegen. Zurück in den Echtbetrieb: in der Einstellungsdatei " +
                                    "Betrieb:Probebetrieb = false (Server: „vertretung echtbetrieb“), dann neu starten.",
                        EchteDatenText(schueler, importe));
                    return Betrieb.RueckgabeKonfiguration;
                }
                var alt = await db.Einstellungen.Where(e => e.Schluessel == Freigabe || e.Schluessel == ProbedatenEntfernt).ToListAsync();
                if (alt.Count > 0)
                {
                    var jetzt = DateTime.UtcNow;
                    foreach (var z in alt)
                    {
                        db.EinstellungsProtokolle.Add(new EinstellungsProtokoll
                        {
                            Zeit = jetzt,
                            Akteur = "System",
                            Schluessel = z.Schluessel,
                            Alt = z.Schluessel == Freigabe ? $"freigegeben {AmVon(z)}" : $"entfernt {AmVon(z)}",
                            Neu = "zurückgenommen",
                            Details = "Start im Probebetrieb",
                        });
                        db.Einstellungen.Remove(z);
                    }
                    await db.SaveChangesAsync();
                    app.Services.GetRequiredService<Schuleinstellungen>().Verwerfen();
                    log.LogWarning("Probebetrieb: Freigabe der echten Daten bzw. Vermerk „Probedaten entfernt“ zurückgenommen " +
                                   "(Protokoll der Einstellungen) – die Bestätigungen der Checkliste bleiben.");
                }
            }
            else if (!await FreigegebenAsync(db))
            {
                log.LogWarning("ECHTBETRIEB: Die echten Daten sind noch nicht freigegeben – bis dahin nimmt die API keinen echten " +
                               "SchILD-Import an. Freigabe in der App: Kontomenü → Betrieb.");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (Betrieb.Probebetrieb)
            {
                log.LogCritical(ex, "Probebetrieb: Die Prüfung auf echte Daten ist fehlgeschlagen – der Server startet nicht.");
                return 1;
            }
            log.LogError(ex, "Betrieb: Der Stand der Umstellung konnte beim Start nicht gelesen werden.");
        }
        return 0;
    }
}
