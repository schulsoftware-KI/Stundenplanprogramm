#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Stundenplan_V2.Vertretung
{
    // =====================================================================
    //  OnlineSync_Verbindung – PB-2 (Entscheidung 302), EB-2 (401–405):
    //  frei benannte Verbindungen, eine davon aktiv.
    //
    //  vertretung_online.json (neben der Plandatei, oft OneDrive) enthält nur
    //  Namen, Adressen, die gemerkte Betriebsart, die Auswahl und die Quelle –
    //  nie einen Schlüssel. Format 3 (EB-2):
    //    { "Format": 3, "Aktiv": "Testserver 2",
    //      "Verbindungen": [ { "Name": "Entwicklung", "Adresse": "http://localhost:5080",
    //                          "Betriebsart": "Entwicklung", "GeprueftAm": "2026-12-03T18:02" }, … ],
    //      "BaseUrl": "<Adresse der aktiven Verbindung>", "Quelle": "Vertretungsmodul" }
    //  Gelesen werden auch Format 2 (PB-2: „Verbindungen“ als Wörterbuch
    //  Entwicklung/Testserver) und die alte Form (bis PB-1b: BaseUrl + ApiKey,
    //  Umzug des Schlüssels nach Rückfrage). Geschrieben wird immer Format 3.
    //  Ältere Desktops (Format 2) lesen Format 3 als „nicht lesbar“ und senden
    //  nichts. „BaseUrl“ bleibt für noch ältere Stände lesbar.
    //
    //  Der Schlüssel liegt je Verbindung mit DPAPI im Benutzerprofil
    //  (PushSchluessel, push_<kurzform>.dat) und ist an die Adresse gebunden (V2).
    //
    //  EB-2 (403): Die Betriebsart (Entwicklung, Probebetrieb, Echtbetrieb)
    //  wird je Verbindung gemerkt – aus „Verbindung testen“, jedem SchILD-Status
    //  und einer kurzen Prüfung vor dem Senden (höchstens alle 10 Minuten je
    //  Verbindung, GET api/schild/status, 5 s; scheitert sie, wird ohne Prüfung
    //  gesendet). Wechsel zum Echtbetrieb → einmalige Rückfrage.
    // =====================================================================

    /// <summary>EB-2: vertretung_online.json Format 3 (so wird geschrieben – nie ein Schlüssel).</summary>
    internal sealed class OnlineDateiV3
    {
        public int Format { get; set; } = OnlineSync.DateiFormat;
        public string Aktiv { get; set; } = "";
        public List<OnlineDateiVerbindung> Verbindungen { get; set; } = new();
        public string BaseUrl { get; set; } = "";
        public string Quelle { get; set; } = OnlineEinstellungen.QuelleVertretungsmodul;
    }

    internal sealed class OnlineDateiVerbindung
    {
        public string Name { get; set; } = "";
        public string Adresse { get; set; } = "";
        public string Betriebsart { get; set; } = "";
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? GeprueftAm { get; set; }
    }

    /// <summary>EB-2 (403): Ergebnis einer Prüfung der Betriebsart (bisher gemerkt → jetzt festgestellt).</summary>
    public sealed class BetriebsartStand
    {
        public string Bisher { get; init; } = "";
        public string Jetzt { get; init; } = "";
        /// <summary>Nur im Echtbetrieb: echte Daten noch nicht freigegeben (api/schild/status „umstellungOffen“).</summary>
        public bool UmstellungOffen { get; init; }
        public int OffenePunkte { get; init; }
        public bool Gewechselt => Bisher != Jetzt;
        public bool ZumEchtbetrieb => Jetzt == OnlineEinstellungen.BetriebEcht && Bisher != OnlineEinstellungen.BetriebEcht;
        public bool VomEchtbetrieb => Bisher == OnlineEinstellungen.BetriebEcht && Jetzt != OnlineEinstellungen.BetriebEcht;
    }

    public partial class OnlineSync
    {
        /// <summary>EB-2 (401): Format 3 (Liste); Format 2 und die alte Form werden weiter gelesen.</summary>
        public const int DateiFormat = 3;
        /// <summary>EB-2: Sicherung des Stands vor dem ersten Schreiben von Format 3 (Rückweg für ältere Desktops).</summary>
        public const string SicherungVorEb2 = "vertretung_online_vor_EB-2.json";
        /// <summary>EB-2 (403): Prüfung vor dem Senden höchstens so oft je Verbindung.</summary>
        public static readonly TimeSpan PruefAbstand = TimeSpan.FromMinutes(10);
        /// <summary>EB-2: Die Zeit „festgestellt am“ wird ohne Wechsel höchstens einmal am Tag neu geschrieben (OneDrive).</summary>
        private static readonly TimeSpan MerkAbstand = TimeSpan.FromHours(24);

        private static readonly JsonSerializerOptions DateiSchreiben = new() { WriteIndented = true };
        private static readonly HttpClient PruefHttp = OnlineVerbindung.NeuerClient(TimeSpan.FromSeconds(5));

        /// <summary>F1: „Nein“ beim Umzug gilt bis zum nächsten Programmstart (dann wird wieder gefragt).</summary>
        private static bool _umzugAbgelehnt;

        /// <summary>EB-2 (403): letzte Prüfung je Verbindung (Name|Adresse) – nur im Speicher.</summary>
        private static readonly Dictionary<string, DateTime> _geprueft = new(StringComparer.Ordinal);

        // =====================================================
        //  Lesen
        // =====================================================

        /// <summary>Was in vertretung_online.json steht (alle Formen).</summary>
        private sealed class Gelesen
        {
            public int Format;
            public string? Aktiv;
            /// <summary>true = Format 2 oder 3 (Verbindungen stehen in der Datei).</summary>
            public bool HatListe;
            public List<VerbindungsEintrag> Liste = new();
            public string BaseUrl = "";
            public string? ApiKey;
            public string? Quelle;
        }

        /// <summary>Feld eines JSON-Objekts ohne Groß-/Kleinschreibung.</summary>
        private static JsonNode? Feld(JsonObject o, string name) =>
            o.FirstOrDefault(kv => string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

        private static string? Text(JsonNode? n) =>
            n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

        private static int Zahl(JsonNode? n)
        {
            if (n is not JsonValue v) return 0;
            if (v.TryGetValue<int>(out int i)) return i;
            return v.TryGetValue<string>(out var s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out i) ? i : 0;
        }

        /// <summary>Liest die Datei; null, wenn es sie nicht gibt oder sie nicht lesbar ist (dann fehler).</summary>
        private static Gelesen? LiesDatei(string ordner, out string? fehler)
        {
            fehler = null;
            try
            {
                var pfad = EinstellungsPfad(ordner);
                if (!File.Exists(pfad)) return null;
                return LiesText(File.ReadAllText(pfad), out fehler);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                                       or ArgumentException)
            {
                fehler = ex.Message;
                return null;
            }
        }

        /// <summary>Wertet den Inhalt aus (Format 3, Format 2, alte Form). null + fehler = kein lesbares JSON-Objekt.</summary>
        private static Gelesen? LiesText(string json, out string? fehler)
        {
            fehler = null;
            JsonObject? o;
            try { o = JsonNode.Parse(json) as JsonObject; }
            catch (JsonException ex) { fehler = ex.Message; return null; }
            if (o == null) { fehler = "kein JSON-Objekt"; return null; }

            var g = new Gelesen
            {
                Format = Zahl(Feld(o, "Format")),
                Aktiv = Text(Feld(o, "Aktiv"))?.Trim(),
                BaseUrl = (Text(Feld(o, "BaseUrl")) ?? "").Trim(),
                ApiKey = Text(Feld(o, "ApiKey")),
                Quelle = Text(Feld(o, "Quelle"))
            };
            var vb = Feld(o, "Verbindungen");
            if (g.Format >= 3 && vb is JsonArray liste)
            {
                // Format 3: Liste. Ungültige Einträge und doppelte Kurzformen werden übergangen (die erste gilt).
                g.HatListe = true;
                var kurz = new HashSet<string>(StringComparer.Ordinal);
                foreach (var el in liste.OfType<JsonObject>())
                {
                    string name = (Text(Feld(el, "Name")) ?? "").Trim();
                    if (NameFehler(name) != null || !kurz.Add(PushSchluessel.Kurzform(name))) continue;
                    if (g.Liste.Count >= OnlineEinstellungen.MaxVerbindungen) break;
                    DateTime? am = null;
                    if (DateTime.TryParse(Text(Feld(el, "GeprueftAm")), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                        am = d;
                    g.Liste.Add(new VerbindungsEintrag
                    {
                        Name = name,
                        Adresse = (Text(Feld(el, "Adresse")) ?? "").Trim(),
                        Betriebsart = OnlineEinstellungen.BetriebsartNorm(Text(Feld(el, "Betriebsart"))),
                        GeprueftAm = am
                    });
                }
            }
            else if (g.Format == 2 && vb is JsonObject wb)
            {
                // Format 2 (PB-2): Wörterbuch Name → Adresse; Reihenfolge Entwicklung, Testserver; Betriebsart unbekannt.
                g.HatListe = true;
                string Adresse(string name) => (Text(Feld(wb, name)) ?? "").Trim();
                g.Liste.Add(new VerbindungsEintrag { Name = OnlineEinstellungen.Entwicklung, Adresse = Adresse(OnlineEinstellungen.Entwicklung) });
                g.Liste.Add(new VerbindungsEintrag { Name = OnlineEinstellungen.Testserver, Adresse = Adresse(OnlineEinstellungen.Testserver) });
            }
            else if (g.Format >= 2 && vb != null)
            {
                fehler = $"„Verbindungen“ passt nicht zu Format {g.Format}";
                return null;
            }
            return g;
        }

        /// <summary>true, wenn in vertretung_online.json noch ein Schlüssel steht (alte Form).</summary>
        public static bool DateiHatSchluessel(string ordner) =>
            LiesDatei(ordner, out _) is Gelesen d && !string.IsNullOrWhiteSpace(d.ApiKey);

        /// <summary>
        /// Adresse, Schlüssel und Quelle der aktiven Verbindung (wirft nie). Den Schlüssel liefert PushSchluessel – bzw.
        /// bei der alten Form noch die Datei (bis zum Umzug). Ist etwas nicht in Ordnung, steht der Grund in Problem.
        /// </summary>
        public static OnlineEinstellungen LadeEinstellungen(string ordner)
        {
            var d = LiesDatei(ordner, out string? lesefehler) ?? new Gelesen();
            var e = new OnlineEinstellungen
            {
                Quelle = string.IsNullOrWhiteSpace(d.Quelle) ? OnlineEinstellungen.QuelleVertretungsmodul : d.Quelle.Trim()
            };

            if (d.HatListe)
            {
                e.Verbindungen = d.Liste;
                // Format 2: „Aktiv“ nur Entwicklung/Testserver; Format 3: Name der Liste (fehlt er, bleibt die Adresse leer).
                var aktiv = e.Eintrag(d.Aktiv);
                e.Verbindung = aktiv?.Name
                               ?? (d.Format >= 3 && !string.IsNullOrWhiteSpace(d.Aktiv) ? d.Aktiv!.Trim()
                                   : d.Liste.FirstOrDefault()?.Name ?? OnlineEinstellungen.Entwicklung);
            }
            else
            {
                // Alte Form (bis PB-1b): eine Adresse. localhost → „Entwicklung“, sonst „Testserver“.
                string basis = d.BaseUrl;
                bool lokal = basis.Length == 0 || IstLokaleAdresse(basis);
                string test = lokal ? "" : basis;
                // Rückweg (alte Datei nach PB-2): die Testserver-Adresse steht noch beim gespeicherten Schlüssel.
                if (test.Length == 0 && PushSchluessel.Laden(OnlineEinstellungen.Testserver, out _) is PushSchluessel.Eintrag t)
                    test = t.Adresse;
                e.Verbindungen = new List<VerbindungsEintrag>
                {
                    new() { Name = OnlineEinstellungen.Entwicklung, Adresse = lokal ? basis : "" },
                    new() { Name = OnlineEinstellungen.Testserver, Adresse = test }
                };
                e.Verbindung = lokal ? OnlineEinstellungen.Entwicklung : OnlineEinstellungen.Testserver;
            }
            e.BaseUrl = e.Aktiver?.Adresse ?? "";

            string? problem = null;
            if (!string.IsNullOrWhiteSpace(d.ApiKey))
            {
                e.ApiKey = d.ApiKey.Trim();
                e.SchluesselInDatei = true;
                e.SchluesselHerkunft = "steht noch in vertretung_online.json (nicht umgezogen)";
            }
            else
                problem = SchluesselHolen(e);

            if (e.BaseUrl.Length == 0)
                e.Problem = lesefehler != null
                    ? "vertretung_online.json ist nicht lesbar (" + lesefehler + ") – unter „Server verbinden…“ neu eintragen."
                    : $"Für die Verbindung „{e.Verbindung}“ ist keine Adresse eingetragen („Server verbinden…“).";
            else
                e.Problem = AdresseFehler(e.BaseUrl) ?? problem;
            return e;
        }

        /// <summary>Setzt ApiKey der aktiven Verbindung aus dem DPAPI-Speicher; liefert ggf. das Problem.</summary>
        private static string? SchluesselHolen(OnlineEinstellungen e)
        {
            var g = PushSchluessel.Laden(e.Verbindung, out string? fehler);
            if (g != null)
            {
                if (GleicheAdresse(g.Adresse, e.BaseUrl) || e.BaseUrl.Length == 0)
                {
                    if (e.BaseUrl.Length > 0) e.ApiKey = g.Schluessel;
                    e.SchluesselHerkunft = PushSchluessel.StandText(g) ?? "gespeichert";
                    return null;
                }
                e.SchluesselHerkunft = "gehört zu einer anderen Adresse";
                return $"Der gespeicherte Schlüssel der Verbindung „{e.Verbindung}“ ({PushSchluessel.DateiName(e.Verbindung)}) gehört " +
                       $"zur Adresse {g.Adresse}, eingestellt ist {e.BaseUrl}. Er wird deshalb nicht gesendet – unter „Server " +
                       "verbinden…“ den Schlüssel für die eingestellte Adresse eingeben (oder eine Verbindung mit eigenem Namen anlegen).";
            }
            // V1 (EB-2, 402): Standard der Entwicklung für jede lokale Adresse ohne gespeicherten Schlüssel.
            if (e.IstLokal && !PushSchluessel.Vorhanden(e.Verbindung))
            {
                e.ApiKey = OnlineEinstellungen.EntwicklungSchluessel;
                e.SchluesselHerkunft = "Standard der Entwicklung";
                return null;
            }
            e.SchluesselHerkunft = "fehlt";
            return (fehler ?? $"Für „{e.Verbindung}“ ist kein Schlüssel gespeichert.") +
                   (e.IstLokal ? "" : " Auf dem Server zeigt „vertretung schluessel“ den Push-Schlüssel.");
        }

        // =====================================================
        //  Namen (EB-2, 401)
        // =====================================================

        /// <summary>Prüft einen Namen (1–30 Zeichen: Buchstaben, Ziffern, Leerzeichen, - und _). null = in Ordnung.</summary>
        public static string? NameFehler(string? name)
        {
            string n = (name ?? "").Trim();
            if (n.Length == 0) return "Bitte einen Namen eingeben.";
            if (n.Length > 30) return "Der Name darf höchstens 30 Zeichen haben.";
            foreach (char c in n)
                if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or ' ' or '-' or '_'
                      or 'ä' or 'ö' or 'ü' or 'Ä' or 'Ö' or 'Ü' or 'ß'))
                    return $"„{c}“ ist im Namen nicht erlaubt – nur Buchstaben, Ziffern, Leerzeichen, - und _.";
            if (PushSchluessel.Kurzform(n).Length == 0) return "Der Name braucht mindestens einen Buchstaben oder eine Ziffer.";
            return null;
        }

        // =====================================================
        //  Adressen
        // =====================================================

        public static bool IstLokaleAdresse(string adresse) =>
            Uri.TryCreate((adresse ?? "").Trim(), UriKind.Absolute, out var u) && OnlineVerbindung.IstLokal(u);

        /// <summary>
        /// Prüft eine Server-Adresse: gültig, http(s), ohne Pfad; http:// nur für diesen Rechner (V3). null = in Ordnung.
        /// </summary>
        public static string? AdresseFehler(string? adresse)
        {
            string a = (adresse ?? "").Trim();
            if (a.Length == 0) return "Keine Server-Adresse eingetragen.";
            if (!Uri.TryCreate(a, UriKind.Absolute, out var u)
                || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) || string.IsNullOrEmpty(u.Host))
                return $"„{a}“ ist keine gültige Server-Adresse (Beispiel: https://probe.example.de bzw. http://localhost:5080).";
            if (u.UserInfo.Length > 0 || (u.AbsolutePath.Length > 0 && u.AbsolutePath != "/") || u.Query.Length > 0
                || u.Fragment.Length > 0)
                return $"Nur die Adresse ohne Pfad eintragen (z. B. {u.GetLeftPart(UriPartial.Authority)}) – „{a}“ enthält mehr.";
            if (u.Scheme == Uri.UriSchemeHttp && !OnlineVerbindung.IstLokal(u))
                return $"„{a}“ beginnt mit http:// – " + OnlineVerbindung.TextNurHttps;
            return null;
        }

        /// <summary>Gleiche Adresse (Schema, Rechner, Port; ohne Groß-/Kleinschreibung und Schrägstrich am Ende)?</summary>
        public static bool GleicheAdresse(string? a, string? b) => NormAdresse(a) == NormAdresse(b);

        private static string NormAdresse(string? x)
        {
            string t = (x ?? "").Trim();
            return Uri.TryCreate(t, UriKind.Absolute, out var u) ? u.GetLeftPart(UriPartial.Authority).ToLowerInvariant()
                                                                  : t.TrimEnd('/').ToLowerInvariant();
        }

        // =====================================================
        //  Schreiben
        // =====================================================

        /// <summary>
        /// Schreibt die Datei über eine Zwischendatei (schlägt etwas fehl, bleibt die alte Datei). EB-2: Vor dem ersten
        /// Schreiben von Format 3 wird der bisherige Stand als vertretung_online_vor_EB-2.json gesichert (einmal).
        /// </summary>
        private static void SchreibeText(string ordner, string json)
        {
            string pfad = EinstellungsPfad(ordner);
            try
            {
                string sicherung = Path.Combine(ordner, SicherungVorEb2);
                if (File.Exists(pfad) && !File.Exists(sicherung)
                    && LiesText(File.ReadAllText(pfad), out _) is Gelesen alt && alt.Format < DateiFormat
                    && string.IsNullOrWhiteSpace(alt.ApiKey))
                    File.Copy(pfad, sicherung);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Sicherung ist nur Komfort */ }
            string neu = pfad + ".neu";
            File.WriteAllText(neu, json);
            File.Move(neu, pfad, overwrite: true);
        }

        private static string AmText(DateTime? am) =>
            am?.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture) ?? "";

        /// <summary>Format 3 aus Liste, Auswahl und Quelle (nie ein Schlüssel).</summary>
        private static string Format3(string aktiv, IEnumerable<VerbindungsEintrag> liste, string quelle)
        {
            var l = liste.ToList();
            var a = l.FirstOrDefault(v => string.Equals(v.Name, aktiv, StringComparison.OrdinalIgnoreCase));
            var d = new OnlineDateiV3
            {
                Aktiv = a?.Name ?? aktiv,
                Verbindungen = l.Select(v => new OnlineDateiVerbindung
                {
                    Name = v.Name.Trim(),
                    Adresse = (v.Adresse ?? "").Trim(),
                    Betriebsart = OnlineEinstellungen.BetriebsartNorm(v.Betriebsart),
                    GeprueftAm = v.GeprueftAm == null ? null : AmText(v.GeprueftAm)
                }).ToList(),
                BaseUrl = (a?.Adresse ?? "").Trim(),
                Quelle = string.IsNullOrWhiteSpace(quelle) ? OnlineEinstellungen.QuelleVertretungsmodul : quelle
            };
            return JsonSerializer.Serialize(d, DateiSchreiben);
        }

        /// <summary>EB-2: speichert Verbindungen, Auswahl und Quelle (Format 3, nie ein Schlüssel).</summary>
        public static void SpeichereVerbindungen(string ordner, string aktiv, IEnumerable<VerbindungsEintrag> liste, string quelle)
        {
            if (DateiHatSchluessel(ordner))
                throw new InvalidOperationException("In vertretung_online.json steht noch ein Schlüssel – zuerst umziehen.");
            var l = liste.ToList();
            foreach (var v in l)
                if (NameFehler(v.Name) is string nf) throw new ArgumentException($"Verbindung „{v.Name}“: {nf}");
            if (l.Select(v => PushSchluessel.Kurzform(v.Name)).Distinct(StringComparer.Ordinal).Count() != l.Count)
                throw new ArgumentException("Zwei Verbindungen haben zu ähnliche Namen.");
            if (l.Count > OnlineEinstellungen.MaxVerbindungen)
                throw new ArgumentException($"Höchstens {OnlineEinstellungen.MaxVerbindungen} Verbindungen.");
            SchreibeText(ordner, Format3(aktiv, l, quelle));
        }

        /// <summary>Ändert nur die Quelle – alles andere in der Datei bleibt, wie es ist (auch Format 2 und die alte Form).</summary>
        public static void SpeichereQuelle(string ordner, string quelle)
        {
            string pfad = EinstellungsPfad(ordner);
            if (!File.Exists(pfad))
            {
                var start = new List<VerbindungsEintrag>
                {
                    new() { Name = OnlineEinstellungen.Entwicklung, Adresse = OnlineEinstellungen.EntwicklungAdresse }
                };
                SchreibeText(ordner, Format3(OnlineEinstellungen.Entwicklung, start, quelle));
                return;
            }
            var knoten = JsonNode.Parse(File.ReadAllText(pfad));
            var obj = knoten as JsonObject ?? throw new IOException("vertretung_online.json ist nicht lesbar (kein JSON-Objekt).");
            // gleich geschriebene Schlüssel („quelle“) ersetzen statt verdoppeln
            foreach (var name in obj.Select(kv => kv.Key)
                         .Where(k => string.Equals(k, "Quelle", StringComparison.OrdinalIgnoreCase)).ToList())
                obj.Remove(name);
            obj["Quelle"] = quelle;
            string neu = pfad + ".neu";
            File.WriteAllText(neu, obj.ToJsonString(DateiSchreiben));
            File.Move(neu, pfad, overwrite: true);
        }

        // =====================================================
        //  Umzug des Schlüssels aus der Datei (302, F1)
        // =====================================================

        /// <summary>
        /// Steht ein Schlüssel in vertretung_online.json: Rückfrage, dann in den DPAPI-Speicher der passenden Verbindung
        /// und aus der Datei löschen. true = kein Schlüssel (mehr) in der Datei.
        /// </summary>
        public static bool SchluesselUmziehen(Window owner, string ordner, string neinText)
        {
            var d = LiesDatei(ordner, out _);
            if (d == null || string.IsNullOrWhiteSpace(d.ApiKey)) return true;

            var e = LadeEinstellungen(ordner);
            string ziel = e.Verbindung;
            string adresse = e.BaseUrl;
            if (adresse.Length == 0 && ziel == OnlineEinstellungen.Entwicklung)
            {
                adresse = OnlineEinstellungen.EntwicklungAdresse;
                if (e.Aktiver is VerbindungsEintrag ent) ent.Adresse = adresse;
            }
            var vorhanden = PushSchluessel.Laden(ziel, out _);
            string pfad = EinstellungsPfad(ordner);
            string frage =
                "In der Datei\n" + pfad + "\nsteht der Push-Schlüssel noch lesbar. Die Datei liegt neben der Plandatei – oft in " +
                "OneDrive.\n\n" +
                $"Ja = in den geschützten Speicher dieses Windows-Benutzers umziehen (Verbindung „{ziel}“, Adresse {adresse}) und " +
                "aus der Datei löschen (empfohlen)." +
                (vorhanden != null ? $" Der dort gespeicherte Schlüssel von „{ziel}“ ({PushSchluessel.StandText(vorhanden)}) wird ersetzt." : "") +
                "\n\nNein = " + neinText;
            if (MessageBox.Show(owner, frage, "Schlüssel umziehen", MessageBoxButton.YesNo, MessageBoxImage.Question,
                    MessageBoxResult.Yes) != MessageBoxResult.Yes)
                return false;

            try
            {
                PushSchluessel.Speichern(ziel, adresse, d.ApiKey.Trim());
                // Die Datei enthält noch den Schlüssel – ohne Sicherung direkt als Format 3 schreiben.
                string json = Format3(ziel, e.Verbindungen, e.Quelle);
                string neu = pfad + ".neu";
                File.WriteAllText(neu, json);
                File.Move(neu, pfad, overwrite: true);
                if (DateiHatSchluessel(ordner))
                    throw new IOException("Der Schlüssel steht nach dem Speichern immer noch in der Datei.");
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner, "Der Umzug ist fehlgeschlagen – vertretung_online.json bleibt, wie sie war.\n\n" + ex.Message,
                    "Schlüssel umziehen", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            _umzugAbgelehnt = false;
            MessageBox.Show(owner, $"Umgezogen: Der Schlüssel der Verbindung „{ziel}“ liegt jetzt verschlüsselt unter\n" +
                                   PushSchluessel.Pfad(ziel) + "\n\nIn vertretung_online.json steht er nicht mehr.",
                "Schlüssel umziehen", MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }

        // =====================================================
        //  Eine Stelle für alle, die senden (302, EB-2 403)
        // =====================================================

        /// <summary>
        /// Adresse + Schlüssel der aktiven Verbindung für einen Vorgang mit Fenster: bietet einmal je Programmstart den
        /// Umzug an, öffnet „Server verbinden…“, wenn etwas fehlt. null = abgebrochen (nichts senden). Ohne Prüfung der
        /// Betriebsart – Sender nehmen VerbindungAsync.
        /// </summary>
        private static OnlineEinstellungen? Verbindung(Window owner, string ordner)
        {
            if (!_umzugAbgelehnt && DateiHatSchluessel(ordner)
                && !SchluesselUmziehen(owner, ordner, "vorerst nichts ändern – der Schlüssel aus der Datei gilt weiter; gefragt " +
                                                      "wird beim nächsten Programmstart wieder."))
                _umzugAbgelehnt = true;

            var e = LadeEinstellungen(ordner);
            if (e.BaseUrl.Length == 0)
            {
                var neu = ServerVerbinden(owner, ordner);
                if (neu == null) return null;
                e = neu;
            }
            if (e.Problem != null)
            {
                if (MessageBox.Show(owner, e.Problem + "\n\n„Server verbinden…“ jetzt öffnen?", "Server verbinden",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes) != MessageBoxResult.Yes)
                    return null;
                var neu = ServerVerbinden(owner, ordner);
                if (neu == null || neu.Problem != null) return null;
                e = neu;
            }
            return e;
        }

        /// <summary>
        /// EB-2 (403): die eine Stelle aller Sender mit Fenster – wie bisher (Umzug, „Server verbinden…“, Prüfung der Adresse)
        /// und dazu die kurze Prüfung der Betriebsart (höchstens alle 10 Minuten je Verbindung). Wechsel zum Echtbetrieb →
        /// einmalige Rückfrage; vom Echtbetrieb weg → Hinweis. null = abgebrochen (nichts senden).
        /// </summary>
        public static async Task<OnlineEinstellungen?> VerbindungAsync(Window owner, string ordner)
        {
            var e = Verbindung(owner, ordner);
            if (e == null) return null;
            var w = await BetriebsartPruefenAsync(ordner, e);
            if (w == null || !w.Gewechselt) return e;
            if (w.ZumEchtbetrieb)
            {
                string frage =
                    $"Die Verbindung „{e.Verbindung}“ ({e.BaseUrl}) zeigt jetzt auf einen Server im ECHTBETRIEB " +
                    $"(bisher {BisherText(w.Bisher)}).\n\n" +
                    "Dort landen Vertretungen, Grundplan und SchILD-Daten bei echten Lehrkräften, Schülern und Eltern." +
                    (w.UmstellungOffen ? $"\n\nEchte Daten sind dort noch nicht freigegeben ({PunkteText(w.OffenePunkte)} offen)." : "") +
                    "\n\nWeiter senden?";
                if (MessageBox.Show(owner, frage, "Echtbetrieb", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                        MessageBoxResult.Yes) != MessageBoxResult.Yes)
                    return null;
            }
            else if (w.VomEchtbetrieb)
                MessageBox.Show(owner, $"Die Verbindung „{e.Verbindung}“ ({e.BaseUrl}) zeigt nicht mehr auf einen Server im " +
                                       $"Echtbetrieb, sondern {ImText(w.Jetzt)}. Es wird weiter gesendet.",
                    "Betriebsart geändert", MessageBoxButton.OK, MessageBoxImage.Information);
            return e;
        }

        /// <summary>
        /// Öffnet „Server verbinden…“. Steht noch ein Schlüssel in der Datei, muss er vorher umziehen. Liefert die neuen
        /// Einstellungen bzw. null (abgebrochen).
        /// </summary>
        public static OnlineEinstellungen? ServerVerbinden(Window owner, string ordner)
        {
            if (DateiHatSchluessel(ordner)
                && !SchluesselUmziehen(owner, ordner, "„Server verbinden…“ wird nicht geöffnet – es speichert keine Schlüssel mehr " +
                                                      "in der Datei. Bis zum Umzug gilt der Schlüssel aus der Datei unverändert."))
                return null;
            return ServerVerbindenDialog.Zeigen(owner, ordner) ? LadeEinstellungen(ordner) : null;
        }

        // =====================================================
        //  Betriebsart merken und prüfen (EB-2, 403)
        // =====================================================

        private static string PruefSchluessel(string name, string adresse) => name.Trim().ToLowerInvariant() + "|" + NormAdresse(adresse);

        /// <summary>Nach „Verbindung testen“ + OK: die nächste Sendung braucht keine eigene Prüfung.</summary>
        public static void AlsGeprueftMerken(string name, string adresse)
        {
            lock (_geprueft) _geprueft[PruefSchluessel(name, adresse)] = DateTime.UtcNow;
        }

        /// <summary>„Entwicklung“ → „in der Entwicklung“ usw.</summary>
        public static string ImText(string betriebsart) => betriebsart switch
        {
            OnlineEinstellungen.BetriebEntwicklung => "in der Entwicklung",
            OnlineEinstellungen.BetriebProbe => "im Probebetrieb",
            OnlineEinstellungen.BetriebEcht => "im Echtbetrieb",
            _ => "in unbekannter Betriebsart"
        };

        private static string BisherText(string betriebsart) =>
            string.IsNullOrEmpty(betriebsart) ? "noch nicht festgestellt" : betriebsart;

        /// <summary>„1 Punkt“ / „n Punkte“.</summary>
        public static string PunkteText(int n) => n == 1 ? "1 Punkt" : $"{n} Punkte";

        /// <summary>
        /// Merkt die festgestellte Betriebsart bei der Verbindung (Name + gleiche Adresse) in vertretung_online.json und in
        /// e. Geschrieben wird bei einem Wechsel bzw., ohne Wechsel, höchstens einmal am Tag (Zeit „festgestellt am“). Die
        /// alte Form mit Schlüssel in der Datei wird nicht umgeschrieben. Wirft nie; liefert bisher → jetzt.
        /// </summary>
        public static BetriebsartStand? BetriebsartMerken(string ordner, OnlineEinstellungen e, string? betrieb,
            bool umstellungOffen = false, int offenePunkte = 0)
        {
            string jetzt = OnlineEinstellungen.BetriebsartNorm(betrieb);
            if (jetzt.Length == 0 || e.BaseUrl.Length == 0) return null;
            lock (_geprueft) _geprueft[PruefSchluessel(e.Verbindung, e.BaseUrl)] = DateTime.UtcNow;
            var eintrag = e.Aktiver;
            if (eintrag == null || !GleicheAdresse(eintrag.Adresse, e.BaseUrl)) return null;
            var stand = new BetriebsartStand
            {
                Bisher = eintrag.Betriebsart, Jetzt = jetzt, UmstellungOffen = umstellungOffen, OffenePunkte = offenePunkte
            };
            bool schreiben = stand.Gewechselt || eintrag.GeprueftAm == null || DateTime.Now - eintrag.GeprueftAm.Value > MerkAbstand;
            eintrag.Betriebsart = jetzt;
            eintrag.GeprueftAm = DateTime.Now;
            if (!schreiben || e.SchluesselInDatei) return stand;
            try
            {
                // Frisch lesen (ein anderes Fenster kann die Datei geändert haben) und nur diese Verbindung ändern.
                var d = LiesDatei(ordner, out _);
                if (d == null || !d.HatListe || !string.IsNullOrWhiteSpace(d.ApiKey)) return stand;
                var v = d.Liste.FirstOrDefault(x => string.Equals(x.Name, e.Verbindung, StringComparison.OrdinalIgnoreCase));
                if (v == null || !GleicheAdresse(v.Adresse, e.BaseUrl)) return stand;
                v.Betriebsart = jetzt;
                v.GeprueftAm = eintrag.GeprueftAm;
                string aktiv = d.Liste.FirstOrDefault(x => string.Equals(x.Name, d.Aktiv, StringComparison.OrdinalIgnoreCase))?.Name
                               ?? (d.Format >= 3 && !string.IsNullOrWhiteSpace(d.Aktiv) ? d.Aktiv!
                                   : d.Liste.FirstOrDefault()?.Name ?? OnlineEinstellungen.Entwicklung);
                SchreibeText(ordner, Format3(aktiv, d.Liste, string.IsNullOrWhiteSpace(d.Quelle)
                    ? OnlineEinstellungen.QuelleVertretungsmodul : d.Quelle.Trim()));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                /* Merken ist Komfort – die Anzeige gilt bis zum nächsten Lesen */
            }
            return stand;
        }

        /// <summary>
        /// EB-2 (403): kurze Prüfung vor dem Senden – höchstens alle 10 Minuten je Verbindung, GET api/schild/status mit
        /// demselben Schlüssel an dieselbe Adresse, 5 s. null = nicht geprüft (zu früh, Problem, keine Antwort) – dann wird
        /// ohne Prüfung gesendet; die Sendung meldet einen Fehler selbst.
        /// </summary>
        public static async Task<BetriebsartStand?> BetriebsartPruefenAsync(string ordner, OnlineEinstellungen e)
        {
            if (e.BaseUrl.Length == 0 || e.Problem != null || string.IsNullOrEmpty(e.ApiKey)) return null;
            string k = PruefSchluessel(e.Verbindung, e.BaseUrl);
            lock (_geprueft)
            {
                if (_geprueft.TryGetValue(k, out var t) && DateTime.UtcNow - t < PruefAbstand) return null;
                _geprueft[k] = DateTime.UtcNow;   // auch ein Fehlschlag zählt – sonst wartet jede Sendung 5 s
            }
            var st = await StatusAbfragenAsync(e.BaseUrl, e.ApiKey);
            if (st == null) return null;
            return BetriebsartMerken(ordner, e, st.Value.Betrieb, st.Value.UmstellungOffen, st.Value.OffenePunkte);
        }

        /// <summary>GET api/schild/status (5 s): Betriebsart und Stand der Freigabe; null bei jedem Fehler.</summary>
        private static async Task<(string Betrieb, bool UmstellungOffen, int OffenePunkte)?> StatusAbfragenAsync(string adresse,
            string schluessel)
        {
            string url = adresse.Trim().TrimEnd('/') + "/api/schild/status?abschnitt=1";
            if (OnlineVerbindung.ZielFehler(url) != null) return null;   // V3: kein Schlüssel über http nach außen
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Add("X-Api-Key", schluessel);
                using var resp = await PruefHttp.SendAsync(req, cts.Token);
                if ((int)resp.StatusCode != 200) return null;
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                var w = doc.RootElement;
                if (w.ValueKind != JsonValueKind.Object || !w.TryGetProperty("betrieb", out var b) || b.ValueKind != JsonValueKind.String)
                    return null;
                bool offen = w.TryGetProperty("umstellungOffen", out var u) && u.ValueKind == JsonValueKind.True;
                int punkte = w.TryGetProperty("offenePunkte", out var p) && p.ValueKind == JsonValueKind.Number
                             && p.TryGetInt32(out int pn) ? pn : 0;
                return (b.GetString() ?? "", offen, punkte);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException
                                       or JsonException or FormatException or InvalidOperationException)
            {
                return null;
            }
        }

        // =====================================================
        //  Texte und Anzeige „veröffentlicht nach: …“
        // =====================================================

        /// <summary>„Verbindung „Testserver“ (https://…) – ändern unter „Server verbinden…“.“</summary>
        public static string OrtText(OnlineEinstellungen e) =>
            $"Verbindung „{e.Verbindung}“ ({(e.BaseUrl.Length > 0 ? e.BaseUrl : "ohne Adresse")}) – ändern unter „Server verbinden…“.";

        public static string OrtText(string ordner) => OrtText(LadeEinstellungen(ordner));

        /// <summary>EB-2 (405): Zeile für Bestätigungen – „Ziel: Testserver 2 · https://… (Echtbetrieb)“, im Echtbetrieb mit ⚠.</summary>
        public static string ZielText(OnlineEinstellungen e) =>
            (e.IstEchtbetrieb ? "⚠ " : "") + $"Ziel: {e.Verbindung} · {e.BaseUrl} ({OnlineEinstellungen.BetriebsartText(e.Betriebsart)})";

        /// <summary>EB-2 (405): kurz fürs Protokoll – „Testserver 2, Echtbetrieb“.</summary>
        public static string ZielKurz(OnlineEinstellungen e) =>
            $"{e.Verbindung}, {OnlineEinstellungen.BetriebsartText(e.Betriebsart)}";

        /// <summary>Text bei 401 (der Schlüssel selbst erscheint nie).</summary>
        public static string SchluesselFalschText(OnlineEinstellungen e) =>
            $"Der Schlüssel der Verbindung „{e.Verbindung}“ passt nicht zu „Api:PushKey“ dieses Servers." +
            (e.IstLokal ? "" : " Auf dem Server zeigt „vertretung schluessel“ den richtigen.") +
            "\n" + OrtText(e);

        private static readonly Brush Violett = Gefroren(Color.FromRgb(0x6A, 0x1B, 0x9A));
        /// <summary>EB-2 (404): Echtbetrieb – weiß auf Dunkelrot.</summary>
        public static readonly Brush Dunkelrot = Gefroren(Color.FromRgb(0x9B, 0x00, 0x00));

        private static Brush Gefroren(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        /// <summary>EB-2 (404): Farbe der Marke einer Betriebsart (Liste in „Server verbinden…“).</summary>
        public static Brush MarkeFarbe(string betriebsart) => betriebsart switch
        {
            OnlineEinstellungen.BetriebEcht => Dunkelrot,
            OnlineEinstellungen.BetriebProbe => Violett,
            OnlineEinstellungen.BetriebEntwicklung => Brushes.DimGray,
            _ => Brushes.DarkOrange
        };

        /// <summary>„festgestellt am 03.12.2026 18:02“ bzw. „noch nicht festgestellt“.</summary>
        public static string FestgestelltText(DateTime? am) =>
            am == null ? "noch nicht festgestellt"
                       : "festgestellt am " + am.Value.ToString("dd.MM.yyyy HH:mm", CultureInfo.GetCultureInfo("de-DE"));

        /// <summary>
        /// Anzeige „veröffentlicht nach: …“ (Vertretungseditor, SchILD- und Untis-Fenster) – EB-2 (404) nach der gemerkten
        /// Betriebsart: Entwicklung grau, Probebetrieb violett, Echtbetrieb weiß auf Dunkelrot, unbekannt orange; ein Problem
        /// geht vor (orange ⚠). Ohne Netz.
        /// </summary>
        public static void ZeigeZiel(TextBlock tb, string ordner)
        {
            var e = LadeEinstellungen(ordner);
            tb.Background = Brushes.Transparent;
            tb.Padding = new Thickness(0);
            tb.FontWeight = FontWeights.Normal;
            if (e.BaseUrl.Length == 0)
            {
                tb.Text = "veröffentlicht nach: – (keine Adresse, „Server verbinden…“)";
                tb.Foreground = Brushes.DarkOrange;
                tb.ToolTip = e.Problem;
                return;
            }
            string ziel = $"veröffentlicht nach: {e.Verbindung} · {e.BaseUrl}";
            string schluessel = $"Schlüssel: {e.SchluesselHerkunft}. Betriebsart {FestgestelltText(e.Aktiver?.GeprueftAm)}. " +
                                "Ändern unter „Server verbinden…“.";
            if (e.Problem != null)
            {
                tb.Text = ziel + "  ⚠" + (e.SchluesselInDatei ? " (Schlüssel noch in der Datei)" : "");
                tb.Foreground = Brushes.DarkOrange;
                tb.ToolTip = e.Problem;
                return;
            }
            string datei = e.SchluesselInDatei ? " (Schlüssel noch in der Datei)" : "";
            switch (e.Betriebsart)
            {
                case OnlineEinstellungen.BetriebEcht:
                    tb.Text = "ECHTBETRIEB – " + ziel + datei;
                    tb.Foreground = Brushes.White;
                    tb.Background = Dunkelrot;
                    tb.Padding = new Thickness(6, 1, 6, 1);
                    tb.FontWeight = FontWeights.Bold;
                    break;
                case OnlineEinstellungen.BetriebProbe:
                    tb.Text = ziel + " (Probebetrieb)" + datei;
                    tb.Foreground = Violett;
                    tb.FontWeight = FontWeights.SemiBold;
                    break;
                case OnlineEinstellungen.BetriebEntwicklung:
                    tb.Text = ziel + datei;
                    tb.Foreground = Brushes.DimGray;
                    break;
                default:
                    tb.Text = ziel + " (Betriebsart noch nicht festgestellt – „Verbindung testen“)" + datei;
                    tb.Foreground = Brushes.DarkOrange;
                    break;
            }
            tb.ToolTip = schluessel;
        }
    }
}
