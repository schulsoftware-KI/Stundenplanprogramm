using Google.OrTools.Sat;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Stundenplan_V2
{
    // =====================================================================
    // BEREITSCHAFTEN IN DER 1. STUNDE (BE, 565–571)
    // ---------------------------------------------------------------------
    // Vorgabe aus dem Blatt PM: Wie viele Lehrkräfte sollen je Wochentag in der
    // 1. Stunde mit dem Fach „UV“ (Vertretungsunterricht) oder „Vber“
    // (Vertretungsbereitschaft) eingeplant sein? Welche das sind, wählt der
    // Solver; UV geht vor Vber.
    //
    // Gezählt wird nur, was verplant wird (Zeilen ohne „Ignore (i)“). Eine
    // gekoppelte UNr zählt mit jeder ihrer Lehrkräfte. Gibt es A-/B-Wochen-
    // Zeilen, gilt die Vorgabe in jeder der beiden Wochen.
    //
    // Hier steht die EINZIGE Zählung: Solver, Diagnosemodell, „Lösung
    // verbessern“, „5. Plan prüfen“ und der Plan-Editor benutzen alle
    // BereitschaftsPlan.
    // =====================================================================

    /// <summary>
    /// Die Werte aus PM. Statische "Aktuell"-Instanz wie bei AusnahmenZwk:
    /// ExcelLoader setzt sie bei jedem Laden neu, alle Prüfstellen lesen sie.
    /// </summary>
    public sealed class Bereitschaft
    {
        /// <summary>Name der Vorgabe, zugleich Kategorie in der Planprüfung.</summary>
        public const string Name = "Bereitschaften 1. Stunde";
        public const string NameHöchstzahl = "Höchstzahl Vber 1. Stunde";

        /// <summary>Die Stunde, für die die Vorgabe gilt.</summary>
        public const int Stunde = 1;

        // Gelten, wenn die Zeile in PM fehlt oder leer ist.
        public const int StandardStrafeFehlt = 20;
        public const int StandardStrafeÜber = 2;
        public const int StandardStrafeVber = 1;

        private static readonly string[] Wochentage = { "Mo", "Di", "Mi", "Do", "Fr" };

        /// <summary>Keine Vorgabe: Modell und Prüfungen wie ohne diese Funktion.</summary>
        public static readonly Bereitschaft Aus = new Bereitschaft(null, false, 0, 0, 0, null);

        /// <summary>Aktuell geltende Vorgabe, wird beim Laden der Excel-Datei gesetzt.</summary>
        public static Bereitschaft Aktuell { get; set; } = Aus;

        private readonly int[] _proTag;   // Mo..Fr; 0 = für diesen Tag keine Vorgabe

        /// <summary>true = die Zahl darf nie unterschritten werden.</summary>
        public bool Hart { get; }
        public int StrafeFehlt { get; }
        public int StrafeÜber { get; }
        public int StrafeVber { get; }

        /// <summary>So oft darf eine Lehrkraft pro Woche mit Vber in der 1. Stunde liegen; null = keine Grenze.</summary>
        public int? HöchstzahlVber { get; }

        public Bereitschaft(int[]? proTag, bool hart, int strafeFehlt, int strafeÜber, int strafeVber, int? höchstzahlVber)
        {
            _proTag = new int[Wochentage.Length];
            for (int d = 0; proTag != null && d < _proTag.Length && d < proTag.Length; d++)
                _proTag[d] = Math.Max(0, proTag[d]);
            Hart = hart;
            // Mit „hart“ fehlt nichts, außer wo die Regel nicht hart gelten kann
            // (Teilplan, schon verletzter Ausgangsplan bei „Lösung verbessern“).
            // Dort soll eine Strafe 0 die Vorgabe nicht ganz abschalten.
            StrafeFehlt = hart && strafeFehlt <= 0 ? StandardStrafeFehlt : Math.Max(0, strafeFehlt);
            StrafeÜber = Math.Max(0, strafeÜber);
            StrafeVber = Math.Max(0, strafeVber);
            HöchstzahlVber = höchstzahlVber.HasValue ? Math.Max(0, höchstzahlVber.Value) : (int?)null;
        }

        public bool Aktiv => _proTag.Any(n => n > 0);

        /// <summary>Gewünschte Zahl an diesem Wochentag; 0 = keine Vorgabe.</summary>
        public int Soll(string? wtag)
        {
            string tag = (wtag ?? "").Trim();
            for (int d = 0; d < Wochentage.Length; d++)
                if (tag.StartsWith(Wochentage[d], StringComparison.OrdinalIgnoreCase)) return _proTag[d];
            return 0;
        }

        /// <summary>„3 je Tag“ bzw. „Mo 3, Di 3, Mi 2, Do 3, Fr 3“.</summary>
        public string SollText() =>
            _proTag.Distinct().Count() == 1
                ? $"{_proTag[0]} je Tag"
                : string.Join(", ", Wochentage.Select((tag, d) => $"{tag} {_proTag[d]}"));

        /// <summary>
        /// Liest die PM-Zelle: eine Zahl für alle Tage oder fünf Zahlen für Mo–Fr,
        /// getrennt durch Komma, Semikolon oder Leerzeichen. Leer = keine Vorgabe.
        /// false = nicht lesbar.
        /// </summary>
        public static bool TryLiesAnzahl(string? wert, out int[] proTag)
        {
            proTag = new int[Wochentage.Length];
            var teile = (wert ?? "").Split(new[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (teile.Length == 0) return true;
            if (teile.Length != 1 && teile.Length != proTag.Length) return false;

            var zahlen = new int[teile.Length];
            for (int i = 0; i < teile.Length; i++)
                if (!int.TryParse(teile[i], System.Globalization.NumberStyles.None,
                                  System.Globalization.CultureInfo.InvariantCulture, out zahlen[i]))
                    return false;

            for (int d = 0; d < proTag.Length; d++)
                proTag[d] = zahlen.Length == 1 ? zahlen[0] : zahlen[d];
            return true;
        }

        public static bool IstUv(string? fach) => IstFachMitNummer(fach, "UV");
        public static bool IstVber(string? fach) => IstFachMitNummer(fach, "Vber");

        // „UV“, „UV1“, „Vber12“ – aber nicht „Vberatung“.
        internal static bool IstFachMitNummer(string? fach, string name)
        {
            string f = (fach ?? "").Trim();
            return f.StartsWith(name, StringComparison.OrdinalIgnoreCase) &&
                   f.Skip(name.Length).All(c => c >= '0' && c <= '9');
        }
    }

    /// <summary>
    /// Die Vorgabe angewendet auf einen Unterrichtssatz und ein Zeitraster:
    /// zählen, bestrafen, prüfen, ins Solver-Modell einbauen.
    /// </summary>
    internal sealed class BereitschaftsPlan
    {
        // Eine UNr mit mindestens einer UV- oder Vber-Lehrkraft.
        private sealed class Zeile
        {
            public int Block;
            public string Woche = "";                          // "A", "B" oder "" (jede Woche)
            public int Uv;                                     // Lehrkräfte mit UV
            public int Vber;                                   // Lehrkräfte mit Vber (ohne UV)
            public string[] VberLehrer = Array.Empty<string>();
        }

        /// <summary>Stand eines Tages im fertigen Plan.</summary>
        public sealed class TagesStand
        {
            public string Tag = "";
            public string Woche = "";
            public int Soll;
            public int Uv;
            public int Vber;
            public int Ist => Uv + Vber;
            public int Fehlt => Math.Max(0, Soll - Ist);
        }

        /// <summary>
        /// Was als harte Regel gilt: Mindestzahl je [1. Stunde, Woche] und Höchstzahl
        /// Vber je Lehrkraft und Woche. Fixierungen und – bei „Lösung verbessern“ –
        /// der Ausgangsplan sind darin schon berücksichtigt.
        /// </summary>
        public sealed class Grenzen
        {
            public int[,] Mindestens = new int[0, 0];
            public Dictionary<(string lehrer, int woche), int> Höchstens = new Dictionary<(string lehrer, int woche), int>();
        }

        private readonly Bereitschaft _vorgabe;
        private readonly List<UnterrichtsBlock> _blocks;
        private readonly List<ZeitSlot> _slots;
        private readonly List<Zeile> _zeilen = new List<Zeile>();
        private readonly HashSet<int> _bereitBlöcke = new HashSet<int>();
        private readonly int[] _ersteStunden = Array.Empty<int>();   // Slot-Indizes
        private readonly int[] _soll = Array.Empty<int>();           // je Eintrag in _ersteStunden
        private readonly string[] _wochen = { "" };                  // "" oder A und B
        private readonly Dictionary<string, List<Zeile>> _vonLehrer = new Dictionary<string, List<Zeile>>();

        public bool Aktiv { get; }

        public BereitschaftsPlan(Bereitschaft vorgabe, List<UnterrichtsBlock> blocks, List<ZeitSlot> slots)
        {
            _vorgabe = vorgabe;
            _blocks = blocks;
            _slots = slots;
            Aktiv = vorgabe.Aktiv;
            if (!Aktiv) return;

            _ersteStunden = Enumerable.Range(0, slots.Count)
                .Where(s => slots[s].Stunde == Bereitschaft.Stunde).ToArray();
            _soll = _ersteStunden.Select(s => vorgabe.Soll(slots[s].WTag)).ToArray();

            for (int b = 0; b < blocks.Count; b++)
            {
                var uv = blocks[b].Teile.Where(t => Bereitschaft.IstUv(t.Fach))
                    .Select(t => t.Lehrer).Distinct().ToList();
                var vber = blocks[b].Teile.Where(t => Bereitschaft.IstVber(t.Fach))
                    .Select(t => t.Lehrer).Distinct().Where(l => !uv.Contains(l)).ToArray();
                if (uv.Count + vber.Length == 0) continue;

                var zeile = new Zeile
                {
                    Block = b,
                    Woche = (blocks[b].WochenGruppe ?? "").Trim(),
                    Uv = uv.Count,
                    Vber = vber.Length,
                    VberLehrer = vber
                };
                _zeilen.Add(zeile);
                _bereitBlöcke.Add(b);
                foreach (var lehrer in vber)
                {
                    if (!_vonLehrer.TryGetValue(lehrer, out var liste))
                        _vonLehrer[lehrer] = liste = new List<Zeile>();
                    liste.Add(zeile);
                }
            }
            if (_zeilen.Any(z => z.Woche == "A" || z.Woche == "B")) _wochen = new[] { "A", "B" };
        }

        /// <summary>Enthält dieser Unterricht UV oder Vber?</summary>
        public bool IstBereitschaft(int block) => _bereitBlöcke.Contains(block);

        public bool IstErsteStunde(int slot) => Array.IndexOf(_ersteStunden, slot) >= 0;

        // Zählt die Zeile in dieser Woche? (A-Zeilen nicht in B und umgekehrt)
        private bool InWoche(Zeile z, int w) =>
            _wochen[w] == "" || (z.Woche != "A" && z.Woche != "B") || z.Woche == _wochen[w];

        private string WochenText(int w) => _wochen[w] == "" ? "" : $" ({_wochen[w]}-Woche)";

        // =================================================================
        // ZÄHLEN AM FERTIGEN PLAN
        // =================================================================

        private (int uv, int vber) Zähle(int[,] belegung, int d, int w)
        {
            int uv = 0, vber = 0;
            foreach (var z in _zeilen)
                if (belegung[z.Block, _ersteStunden[d]] == 1 && InWoche(z, w))
                {
                    uv += z.Uv;
                    vber += z.Vber;
                }
            return (uv, vber);
        }

        private int ZähleVber(int[,] belegung, string lehrer, int w)
        {
            int n = 0;
            foreach (var z in _vonLehrer[lehrer])
                if (InWoche(z, w))
                    foreach (int s in _ersteStunden)
                        if (belegung[z.Block, s] == 1) n++;
            return n;
        }

        /// <summary>Stand je Tag (und Woche), nur Tage mit Vorgabe.</summary>
        public List<TagesStand> Stand(int[,] belegung)
        {
            var liste = new List<TagesStand>();
            for (int d = 0; d < _ersteStunden.Length; d++)
                for (int w = 0; w < _wochen.Length; w++)
                {
                    if (_soll[d] == 0) continue;
                    var (uv, vber) = Zähle(belegung, d, w);
                    liste.Add(new TagesStand
                    {
                        Tag = _slots[_ersteStunden[d]].WTag, Woche = _wochen[w],
                        Soll = _soll[d], Uv = uv, Vber = vber
                    });
                }
            return liste;
        }

        /// <summary>
        /// Strafpunkte dieses Plans – dieselbe Rechnung wie BaueModell: je fehlender,
        /// je überzähliger Bereitschaft und je Platz bis zur Zahl, den nicht UV füllt.
        /// </summary>
        public int Strafe(int[,] belegung)
        {
            if (!Aktiv) return 0;
            int strafe = 0;
            for (int d = 0; d < _ersteStunden.Length; d++)
            {
                int soll = _soll[d];
                if (soll == 0) continue;
                for (int w = 0; w < _wochen.Length; w++)
                {
                    var (uv, vber) = Zähle(belegung, d, w);
                    strafe += Math.Max(0, soll - uv - vber) * _vorgabe.StrafeFehlt
                            + Math.Max(0, uv + vber - soll) * _vorgabe.StrafeÜber
                            + Math.Max(0, soll - uv) * _vorgabe.StrafeVber;
                }
            }
            return strafe;
        }

        /// <summary>Eine Zeile fürs Log: „Mo 3 (1 UV, 2 Vber), Di 2 (2 Vber) – FEHLT 1, …“.</summary>
        public string ErgebnisText(int[,] belegung)
        {
            var tage = Stand(belegung).Select(t =>
                $"{t.Tag}{(t.Woche == "" ? "" : " " + t.Woche)} {t.Ist}" +
                (t.Ist == 0 ? "" : " (" + string.Join(", ", new[]
                {
                    t.Uv > 0 ? $"{t.Uv} UV" : "",
                    t.Vber > 0 ? $"{t.Vber} Vber" : ""
                }.Where(x => x != "")) + ")") +
                (t.Fehlt > 0 ? $" – FEHLT {t.Fehlt}" : ""));
            return $"{Bereitschaft.Name}: " + string.Join(", ", tage);
        }

        // =================================================================
        // HARTE REGELN AM FERTIGEN PLAN
        // =================================================================

        // Von dieser Lehrkraft in der 1. Stunde fixierte Vber-Stunden.
        private int FixierteVber(string lehrer, int w) =>
            _vonLehrer[lehrer].Where(z => InWoche(z, w))
                .Sum(z => _ersteStunden.Count(s => _slots[s].FixUNrn.Contains(_blocks[z.Block].UNr)));

        /// <summary>
        /// Grenzen der harten Regeln. ausgangsplan != null („Lösung verbessern“): Was
        /// er schon verletzt, bleibt dort erlaubt, darf aber nicht schlimmer werden.
        /// Mehr fixierte Vber-Stunden als erlaubt werden immer geduldet.
        /// </summary>
        public Grenzen BaueGrenzen(int[,]? ausgangsplan = null)
        {
            var g = new Grenzen { Mindestens = new int[_ersteStunden.Length, _wochen.Length] };
            for (int w = 0; w < _wochen.Length; w++)
            {
                for (int d = 0; d < _ersteStunden.Length; d++)
                {
                    int mindestens = _vorgabe.Hart ? _soll[d] : 0;
                    if (ausgangsplan != null && mindestens > 0)
                    {
                        var (uv, vber) = Zähle(ausgangsplan, d, w);
                        mindestens = Math.Min(mindestens, uv + vber);
                    }
                    g.Mindestens[d, w] = mindestens;
                }
                if (_vorgabe.HöchstzahlVber is not int erlaubt) continue;
                foreach (var lehrer in _vonLehrer.Keys)
                {
                    int höchstens = Math.Max(erlaubt, FixierteVber(lehrer, w));
                    if (ausgangsplan != null)
                        höchstens = Math.Max(höchstens, ZähleVber(ausgangsplan, lehrer, w));
                    g.Höchstens[(lehrer, w)] = höchstens;
                }
            }
            return g;
        }

        /// <summary>Hält der Plan diese Grenzen ein?</summary>
        public bool HältEin(int[,] belegung, Grenzen g)
        {
            for (int d = 0; d < _ersteStunden.Length; d++)
                for (int w = 0; w < _wochen.Length; w++)
                {
                    if (g.Mindestens[d, w] == 0) continue;
                    var (uv, vber) = Zähle(belegung, d, w);
                    if (uv + vber < g.Mindestens[d, w]) return false;
                }
            foreach (var kv in g.Höchstens)
                if (ZähleVber(belegung, kv.Key.lehrer, kv.Key.woche) > kv.Value) return false;
            return true;
        }

        /// <summary>
        /// Verstöße für „5. Plan prüfen“ und den Plan-Editor: zu wenige Bereitschaften
        /// (nur mit „hart“) und zu oft Vber bei einer Lehrkraft (immer).
        /// </summary>
        public List<PlanValidator.Verletzung> Verstöße(int[,] belegung)
        {
            var liste = new List<PlanValidator.Verletzung>();
            if (!Aktiv) return liste;

            if (_vorgabe.Hart)
                for (int d = 0; d < _ersteStunden.Length; d++)
                    for (int w = 0; w < _wochen.Length; w++)
                    {
                        var (uv, vber) = Zähle(belegung, d, w);
                        if (uv + vber >= _soll[d]) continue;
                        int s = _ersteStunden[d], woche = w;
                        liste.Add(new PlanValidator.Verletzung(
                            Bereitschaft.Name, _slots[s].WTag, _slots[s].Stunde, 0, "", "UV/Vber",
                            $"{uv + vber} statt mindestens {_soll[d]}{WochenText(w)}: {uv} UV, {vber} Vber",
                            BetroffeneUNrn: _zeilen
                                .Where(z => belegung[z.Block, s] == 1 && InWoche(z, woche))
                                .Select(z => _blocks[z.Block].UNr).Distinct().ToList(),
                            Maß: _soll[d] - uv - vber));
                    }

            foreach (var kv in BaueGrenzen().Höchstens)
            {
                var (lehrer, w) = kv.Key;
                int ist = ZähleVber(belegung, lehrer, w);
                if (ist <= kv.Value) continue;
                var stunden = _vonLehrer[lehrer].Where(z => InWoche(z, w))
                    .SelectMany(z => _ersteStunden.Where(s => belegung[z.Block, s] == 1)
                        .Select(s => (slot: s, unr: _blocks[z.Block].UNr))).ToList();
                liste.Add(new PlanValidator.Verletzung(
                    Bereitschaft.NameHöchstzahl, "", 0, 0, lehrer, "Vber",
                    $"{ist}-mal, erlaubt {kv.Value}{WochenText(w)}: " +
                    string.Join(", ", stunden.Select(x => x.slot).Distinct().OrderBy(s => s).Select(s => _slots[s].WTag)),
                    BetroffeneUNrn: stunden.Select(x => x.unr).Distinct().ToList(),
                    Maß: ist - kv.Value));
            }
            return liste;
        }

        // =================================================================
        // SOLVER-MODELL
        // =================================================================

        /// <summary>
        /// Baut die harten Regeln ein und gibt die Strafpunkte zurück (null = keine),
        /// die von der Zielfunktion abzuziehen sind.
        /// </summary>
        /// <param name="mindestzahl">Die Zahl aus PM darf nicht unterschritten werden (nur mit „hart“).</param>
        /// <param name="höchstzahl">Die Höchstzahl Vber je Lehrkraft gilt.</param>
        /// <param name="ausgangsplan">„Lösung verbessern“: siehe BaueGrenzen.</param>
        /// <param name="erlaubteFehlende">Fix-Relax: So viele Plätze dürfen insgesamt fehlen, weil Fixierungen sie verhindern.</param>
        /// <param name="mitStrafen">false = nur die harten Regeln (Diagnose, Teilmodell).</param>
        public LinearExpr? BaueModell(
            CpModel model, BoolVar[,] x, bool mindestzahl, bool höchstzahl,
            int[,]? ausgangsplan = null, int erlaubteFehlende = 0, bool mitStrafen = true)
        {
            if (!Aktiv) return null;
            var grenzen = BaueGrenzen(ausgangsplan);

            // Gibt es an einem Tag gar keine Kandidaten, zählt diese feste 0.
            BoolVar? leer = null;
            LinearExpr Summe(int d, int w, Func<Zeile, int> gewicht)
            {
                var terme = _zeilen.Where(z => InWoche(z, w) && gewicht(z) > 0)
                    .Select(z => LinearExpr.Term(x[z.Block, _ersteStunden[d]], gewicht(z))).ToList();
                if (terme.Count == 0)
                {
                    if (leer is null)
                    {
                        leer = model.NewBoolVar("be_leer");
                        model.Add(leer == 0);
                    }
                    terme.Add(LinearExpr.Term(leer, 1));
                }
                return LinearExpr.Sum(terme);
            }

            // Je k = 1..soll eine Variable „weniger als k“; ihre Summe ist genau
            // max(0, soll - Anzahl), auch wenn die Suche vor dem Beweis endet.
            List<BoolVar> Fehlende(LinearExpr anzahl, int soll, string name)
            {
                var vars = new List<BoolVar>();
                for (int k = 1; k <= soll; k++)
                {
                    var weniger = model.NewBoolVar($"{name}_{k}");
                    model.Add(anzahl <= k - 1).OnlyEnforceIf(weniger);
                    model.Add(anzahl >= k).OnlyEnforceIf(weniger.Not());
                    vars.Add(weniger);
                }
                // Folgt schon aus den Zeilen oben, zeigt dem Solver aber direkt, wie
                // viel mindestens fehlt. Ohne sie beweist er das Optimum kaum.
                if (vars.Count > 0) model.Add(anzahl + LinearExpr.Sum(vars) >= soll);
                return vars;
            }

            var strafen = new List<LinearExpr>();
            int konstante = 0;
            var duldbar = new List<BoolVar>();
            bool mitDuldung = mindestzahl && _vorgabe.Hart && ausgangsplan == null && erlaubteFehlende > 0;

            for (int d = 0; d < _ersteStunden.Length; d++)
                for (int w = 0; w < _wochen.Length; w++)
                {
                    int soll = _soll[d];
                    if (soll == 0) continue;
                    var anzahl = Summe(d, w, z => z.Uv + z.Vber);

                    int mindestens = mindestzahl && !mitDuldung ? grenzen.Mindestens[d, w] : 0;
                    if (mindestens > 0) model.Add(anzahl >= mindestens);

                    // Ist die volle Zahl erzwungen, fehlt nie etwas.
                    var fehlt = mindestens >= soll || (!mitStrafen && !mitDuldung)
                        ? new List<BoolVar>()
                        : Fehlende(anzahl, soll, $"be_fehlt_{d}_{w}");
                    if (mitDuldung) duldbar.AddRange(fehlt);
                    if (!mitStrafen) continue;

                    // überzählig = Anzahl - Soll + fehlend
                    if (_vorgabe.StrafeÜber > 0)
                    {
                        strafen.Add(anzahl * _vorgabe.StrafeÜber);
                        konstante -= soll * _vorgabe.StrafeÜber;
                    }
                    int jeFehlende = _vorgabe.StrafeFehlt + _vorgabe.StrafeÜber;
                    if (fehlt.Count > 0 && jeFehlende > 0) strafen.Add(LinearExpr.Sum(fehlt) * jeFehlende);

                    // Plätze bis zur Zahl, die nicht UV füllt
                    if (_vorgabe.StrafeVber > 0)
                        strafen.Add(LinearExpr.Sum(Fehlende(Summe(d, w, z => z.Uv), soll, $"be_ohneUv_{d}_{w}")) *
                                    _vorgabe.StrafeVber);
                }

            if (duldbar.Count > 0) model.Add(LinearExpr.Sum(duldbar) <= erlaubteFehlende);

            if (höchstzahl)
                foreach (var kv in grenzen.Höchstens)
                {
                    var vber = _vonLehrer[kv.Key.lehrer].Where(z => InWoche(z, kv.Key.woche))
                        .SelectMany(z => _ersteStunden.Select(s => x[z.Block, s])).ToList();
                    if (vber.Count > kv.Value) model.Add(LinearExpr.Sum(vber) <= kv.Value);
                }

            return strafen.Count == 0 ? null : LinearExpr.Sum(strafen) + konstante;
        }

        // =================================================================
        // ERREICHBARKEIT: Wie viele Plätze bleiben auf jeden Fall leer?
        // Kleines eigenes Modell nur mit den UV-/Vber-Unterrichten und den ersten
        // Stunden. Es kennt Lehrer- und Klassenkollision, Sperren, Höchstzahl,
        // Fixierungen und Vber-Stunden, nach denen nie Unterricht liegen kann, aber
        // keine Regeln, die am übrigen Plan hängen. Das Ergebnis
        // ist deshalb eine Untergrenze: Weniger fehlt nie, mehr ist möglich.
        // =================================================================
        private int FehltMindestens(
            KlassenGruppen gruppen, bool verbotMinus2,
            bool mitFixierungen = true, bool mitKlassen = true, bool mitSperren = true, bool mitHöchstzahl = true,
            bool mitZweiterStunde = true)
        {
            var vberErste = new VberErsteStunde(_blocks, _slots);
            var tagSlots = _ersteStunden.Select(s => _slots[s]).ToList();
            var auswahl = _zeilen.Select(z => _blocks[z.Block]).ToList();
            int anzahlBereit = auswahl.Count;
            if (mitFixierungen)   // andere in der 1. Stunde fixierte Unterrichte belegen Lehrkraft und Klasse
                for (int b = 0; b < _blocks.Count; b++)
                    if (!_bereitBlöcke.Contains(b) && tagSlots.Any(t => t.FixUNrn.Contains(_blocks[b].UNr)))
                        auswahl.Add(_blocks[b]);

            int n = auswahl.Count, D = tagSlots.Count;
            var model = new CpModel();
            var y = new BoolVar[n, D];
            var fix = new bool[n, D];
            for (int i = 0; i < n; i++)
            {
                int fixHier = 0;
                for (int d = 0; d < D; d++)
                {
                    y[i, d] = model.NewBoolVar($"be_y_{i}_{d}");
                    fix[i, d] = mitFixierungen && tagSlots[d].FixUNrn.Contains(auswahl[i].UNr);
                    if (fix[i, d]) { model.Add(y[i, d] == 1); fixHier++; }
                    else if (i >= anzahlBereit) model.Add(y[i, d] == 0);
                    // Vber braucht danach Unterricht: hier sicher nicht möglich?
                    else if (mitZweiterStunde && vberErste.Unmöglich(
                                 _zeilen[i].Block, _ersteStunden[d], mitFixierungen, mitSperren, verbotMinus2))
                        model.Add(y[i, d] == 0);
                }
                // Anderswo fixierte Stunden stehen für die 1. Stunde nicht mehr zur Verfügung.
                int fixGesamt = mitFixierungen ? _slots.Count(z => z.FixUNrn.Contains(auswahl[i].UNr)) : 0;
                int hierMöglich = Math.Max(fixHier, auswahl[i].Wst - (fixGesamt - fixHier));
                int zeile = i;
                model.Add(LinearExpr.Sum(Enumerable.Range(0, D).Select(d => y[zeile, d])) <= hierMöglich);
            }

            // Lehrerregel wie im Solver (A- und B-Woche kollidieren nie)
            for (int i = 0; i < n; i++)
                for (int j = i + 1; j < n; j++)
                {
                    string wi = (auswahl[i].WochenGruppe ?? "").Trim(), wj = (auswahl[j].WochenGruppe ?? "").Trim();
                    if ((wi == "A" && wj == "B") || (wi == "B" && wj == "A")) continue;
                    if (!auswahl[i].Teile.Any(t => auswahl[j].Teile.Any(u => u.Lehrer == t.Lehrer))) continue;
                    for (int d = 0; d < D; d++)
                        if (!(fix[i, d] && fix[j, d])) model.Add(y[i, d] + y[j, d] <= 1);
                }

            if (mitKlassen) ClassConstraint.Add(model, y, auswahl, D, gruppen, fix);
            if (mitSperren) TimeConstraint.AddBlockedSlots(model, y, auswahl, tagSlots, n, D, verbotMinus2, fix);

            var klein = new BereitschaftsPlan(_vorgabe, auswahl, tagSlots);
            klein.BaueModell(model, y, mindestzahl: false, höchstzahl: mitHöchstzahl, mitStrafen: false);
            var fehlt = klein.BaueFehlende(model, y);
            if (fehlt.Count == 0) return 0;
            model.Minimize(LinearExpr.Sum(fehlt));

            var solver = new CpSolver { StringParameters = "max_time_in_seconds:5 num_search_workers:1" };
            var status = solver.Solve(model);
            if (status == CpSolverStatus.Optimal) return fehlt.Count(v => solver.Value(v) == 1);
            return status == CpSolverStatus.Feasible
                ? Math.Max(0, (int)Math.Ceiling(solver.BestObjectiveBound - 1e-6)) : 0;
        }

        // Für jeden Platz (Tag, Woche, k) „bleibt leer“ – nur für FehltMindestens.
        private List<BoolVar> BaueFehlende(CpModel model, BoolVar[,] x)
        {
            var alle = new List<BoolVar>();
            for (int d = 0; d < _ersteStunden.Length; d++)
                for (int w = 0; w < _wochen.Length; w++)
                {
                    var terme = _zeilen.Where(z => InWoche(z, w))
                        .Select(z => LinearExpr.Term(x[z.Block, _ersteStunden[d]], z.Uv + z.Vber)).ToList();
                    var hier = new List<BoolVar>();
                    for (int k = 1; k <= _soll[d]; k++) hier.Add(model.NewBoolVar($"be_leerPlatz_{d}_{w}_{k}"));
                    if (hier.Count == 0) continue;
                    if (terme.Count == 0)
                        foreach (var v in hier) model.Add(v == 1);
                    else
                        model.Add(LinearExpr.Sum(terme) + LinearExpr.Sum(hier) >= _soll[d]);
                    alle.AddRange(hier);
                }
            return alle;
        }

        /// <summary>
        /// Fix-Relax: Wie viele Plätze bleiben allein wegen der Fixierungen leer?
        /// Genau so viele duldet der Lauf bei „hart“ = ja, nicht mehr.
        /// </summary>
        public int VerlustDurchFixierungen(KlassenGruppen gruppen, bool verbotMinus2)
        {
            if (!Aktiv || _slots.All(z => z.FixUNrn.Count == 0)) return 0;
            int mit = FehltMindestens(gruppen, verbotMinus2);
            return mit == 0 ? 0 : Math.Max(0, mit - FehltMindestens(gruppen, verbotMinus2, mitFixierungen: false));
        }

        /// <summary>Zahl der geforderten Plätze in der Woche (A- und B-Woche getrennt gezählt).</summary>
        public int Plätze => _soll.Sum() * _wochen.Length;

        /// <summary>
        /// Logzeilen vor dem Lauf: Was gilt, und ist es überhaupt erreichbar?
        /// wichtig: für Zeilen, die auch im Meldefenster stehen sollen.
        /// </summary>
        public void MeldeVorgabe(
            Action<string>? log, Action<string> wichtig, KlassenGruppen gruppen,
            bool verbotMinus2, bool fixRelax, bool teilplan)
        {
            if (log == null || !Aktiv) return;

            int uvWst = _zeilen.Where(z => z.Uv > 0).Sum(z => z.Uv * _blocks[z.Block].Wst);
            int vberWst = _zeilen.Where(z => z.Vber > 0).Sum(z => z.Vber * _blocks[z.Block].Wst);
            string regel = !_vorgabe.Hart ? $"Strafe {_vorgabe.StrafeFehlt} je fehlender"
                : teilplan ? $"hart, im Teilplan nur mit Strafe {_vorgabe.StrafeFehlt} je fehlender"
                : "hart";
            log($"{Bereitschaft.Name}: {_vorgabe.SollText()}, {regel}, {_vorgabe.StrafeÜber} je überzähliger, " +
                $"{_vorgabe.StrafeVber} je Platz ohne UV; Vber höchstens " +
                (_vorgabe.HöchstzahlVber is int max ? $"{max}-mal pro Woche je Lehrkraft." : "beliebig oft je Lehrkraft.") +
                $" In der UV: {uvWst} Std. UV, {vberWst} Std. Vber bei {_vonLehrer.Count} Lehrkräften.");

            if (_ersteStunden.Length == 0)
            {
                log($"  ⚠ Das Zeitraster hat keine {Bereitschaft.Stunde}. Stunde – die Vorgabe ist wirkungslos.");
                return;
            }

            int fehlt;
            var gründe = new List<string>();
            bool ohneFixMöglich = false;
            if (_zeilen.Count == 0)
            {
                fehlt = Plätze;
                gründe.Add("In der UV gibt es keine Zeile mit Fach „UV“ oder „Vber“, die verplant wird. " +
                           "Zeilen mit „i“ in „Ignore (i)“ zählen nicht.");
            }
            else
            {
                fehlt = FehltMindestens(gruppen, verbotMinus2);
                if (fehlt == 0) return;

                // Welche Vorgabe kostet Plätze? Jede einmal weglassen.
                string Rest(int n) => n == 0 ? "keiner" : $"nur {n}";
                int ohneKlassen = FehltMindestens(gruppen, verbotMinus2, mitKlassen: false);
                if (ohneKlassen < fehlt)
                    gründe.Add("UV-/Vber-Zeilen mit derselben Klasse können nicht gleichzeitig liegen " +
                               $"(sonst fehlte {Rest(ohneKlassen)}). Abhilfe in der UV: bei diesen Zeilen dasselbe KKK eintragen.");
                int ohneSperren = FehltMindestens(gruppen, verbotMinus2, mitSperren: false);
                if (ohneSperren < fehlt)
                    gründe.Add($"Sperren in ZWL/ZWK/ZWU in der {Bereitschaft.Stunde}. Stunde (ohne sie fehlte {Rest(ohneSperren)}).");
                int ohneZweite = FehltMindestens(gruppen, verbotMinus2, mitZweiterStunde: false);
                if (ohneZweite < fehlt)
                    gründe.Add("Vber in der 1. Stunde braucht Unterricht derselben Lehrkraft in der 2. Stunde, " +
                               $"der bei manchen dort nie möglich ist (ohne diese Regel fehlte {Rest(ohneZweite)}).");
                if (_vorgabe.HöchstzahlVber is int grenze)
                {
                    int ohneGrenze = FehltMindestens(gruppen, verbotMinus2, mitHöchstzahl: false);
                    if (ohneGrenze < fehlt)
                        gründe.Add($"Höchstzahl {grenze} Vber je Lehrkraft (ohne sie fehlte {Rest(ohneGrenze)}). " +
                                   "Es braucht mehr verschiedene Lehrkräfte mit Vber oder eine höhere Zahl in PM.");
                }
                if (_slots.Any(z => z.FixUNrn.Count > 0))
                {
                    int ohneFix = FehltMindestens(gruppen, verbotMinus2, mitFixierungen: false);
                    ohneFixMöglich = ohneFix == 0;
                    if (ohneFix < fehlt) gründe.Add($"Fixierungen (ohne sie fehlte {Rest(ohneFix)}).");
                }
                if (gründe.Count == 0)
                    gründe.Add("Es gibt zu wenige UV- und Vber-Stunden, oder mehrere Vorgaben wirken zusammen.");
            }

            bool unlösbar = _vorgabe.Hart && !teilplan && !(fixRelax && ohneFixMöglich);
            Action<string> melde = unlösbar ? wichtig : log;
            melde($"  {(unlösbar ? "❗" : "⚠")} Nicht erreichbar: Von {Plätze} Plätzen bleiben mindestens {fehlt} leer." +
                  (unlösbar ? " Mit „hart“ = ja ist der Plan so nicht lösbar." : ""));
            foreach (var g in gründe) melde("       " + g);
        }
    }
}
