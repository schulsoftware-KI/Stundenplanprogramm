using Google.OrTools.Sat;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Stundenplan_V2
{
    /// <summary>
    /// Large Neighborhood Search für „14. Lösung verbessern“ im Modell des
    /// Hauptsolvers (LNS-2/3, 518–521). StundenplanEngine.PlanenIntern baut das
    /// Modell einmal – mit allen harten Regeln und der vollen Zielfunktion – und
    /// übergibt es an Rechne. Jede Runde legt den Plan bis auf eine Auswahl von
    /// Unterrichten fest, lässt diese vom Solver neu legen und übernimmt das
    /// Ergebnis, wenn es nicht schlechter ist.
    ///
    /// Gestartet == false nach dem Lauf: Der Ausgangsplan ist in diesem Modell
    /// nicht zulässig (z. B. offene Stunden oder geduldete Verstöße). Der Aufrufer
    /// rechnet dann mit dem eigenen Teilmodell von PlanVerbesserung.
    /// </summary>
    internal sealed class LnsLauf
    {
        // Bei Einzelzielen (z. B. nur Hohlstunden) zählt die Gesamtqualität als
        // zweites: Ein Punkt beim gewählten Ziel wiegt so viel wie diese Zahl an
        // Qualitätspunkten. Ohne das würden gleich gute Pläne die übrigen Ziele
        // über viele Runden hinweg verschlechtern.
        private const int GewichtEinzelziel = 1000;

        private const int KleinsteAuswahl = 5;

        private enum Auswahl { Lehrkraft, Klasse, Tage, Zufall }

        private sealed class AuswahlStand
        {
            public double Größe;
            public int Runden, Verbesserungen;
            public double Sekunden;
        }

        // ---- Vorgaben ----
        private readonly int[,] _start;
        private readonly List<UnterrichtsBlock> _blocks;
        private readonly List<ZeitSlot> _slots;
        private readonly StundenplanInput _input;
        private readonly VerbesserungsOptionen _optionen;
        private readonly Func<int[,], int> _bewerte;
        private readonly Func<int[,], bool> _zulässig;
        private readonly Action<string> _log;
        private readonly Action<int, int> _melde;
        private readonly DateTime _deadline;
        private readonly System.Threading.CancellationToken _abbruch;
        private readonly Random _rnd;
        private readonly int _B, _S;

        // ---- Nachbarschaften ----
        private readonly List<int> _kandidaten;
        private readonly Dictionary<string, List<int>> _vonLehrer = new Dictionary<string, List<int>>();
        private readonly Dictionary<string, List<int>> _vonKlasse = new Dictionary<string, List<int>>();
        private readonly List<int[]> _tagSlots;

        /// <summary>Der Plan, von dem der Lauf ausgeht.</summary>
        public int[,] Ausgangsplan => _start;

        // ---- Ergebnis ----
        public bool Gestartet { get; private set; }
        public string Hinderungsgrund { get; private set; } = "";
        public int[,] BesteBelegung { get; private set; }
        public int BesterWert { get; private set; }
        public int Runden { get; private set; }
        public int Verbesserungen { get; private set; }

        /// <param name="kandidaten">Unterrichte, die der Lauf verschieben darf (Filter, Fixierungen).</param>
        /// <param name="bewerte">Bewertung wie in den anderen Verfahren; danach richtet sich, was als Verbesserung gilt.</param>
        /// <param name="zulässig">Unabhängige Prüfung eines neuen Plans, zusätzlich zum Modell.</param>
        /// <param name="melde">Fortschritt: bester Wert, Runden.</param>
        public LnsLauf(
            int[,] start,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            StundenplanInput input,
            VerbesserungsOptionen optionen,
            List<int> kandidaten,
            Func<int[,], int> bewerte,
            Func<int[,], bool> zulässig,
            Action<string> log,
            Action<int, int> melde,
            DateTime deadline,
            Random rnd,
            System.Threading.CancellationToken abbruch)
        {
            _start = start;
            _blocks = blocks;
            _slots = slots;
            _input = input;
            _optionen = optionen;
            _kandidaten = kandidaten;
            _bewerte = bewerte;
            _zulässig = zulässig;
            _log = log;
            _melde = melde;
            _deadline = deadline;
            _rnd = rnd;
            _abbruch = abbruch;
            _B = blocks.Count;
            _S = slots.Count;
            BesteBelegung = start;

            foreach (int b in kandidaten)
            {
                foreach (var name in blocks[b].Teile.Select(t => t.Lehrer).Distinct())
                    Eintragen(_vonLehrer, name, b);
                foreach (var klasse in blocks[b].Teile.SelectMany(t => t.Klassen).Distinct())
                    Eintragen(_vonKlasse, klasse, b);
            }
            _tagSlots = slots.Select(z => z.WTag).Distinct()
                .Select(tag => Enumerable.Range(0, _S)
                    .Where(s => slots[s].WTag == tag)
                    .OrderBy(s => slots[s].Stunde).ToArray())
                .ToList();
        }

        private static void Eintragen(Dictionary<string, List<int>> map, string schlüssel, int b)
        {
            if (string.IsNullOrEmpty(schlüssel)) return;
            if (!map.TryGetValue(schlüssel, out var liste)) map[schlüssel] = liste = new List<int>();
            liste.Add(b);
        }

        // =====================================================
        // DER LAUF (Aufruf aus PlanenIntern mit dem fertigen Modell)
        // =====================================================
        public void Rechne(
            CpModel model,
            BoolVar[,] x,
            LinearExpr qualität,
            LinearExpr? geduldeteVerstöße,
            List<BoolVar> späteDoppel,
            List<BoolVar> späteEinheiten,
            int worker)
        {
            if (_kandidaten.Count == 0)
            {
                Hinderungsgrund = "kein Unterricht darf verschoben werden";
                return;
            }

            LinearExpr? einzelziel = BaueEinzelziel(model, x, späteDoppel, späteEinheiten);
            LinearExpr ziel = einzelziel is null ? qualität : einzelziel * GewichtEinzelziel + qualität;

            // Domänen der x[b,s]: "fest" heißt untere = obere Grenze = aktueller
            // Plan. So bleibt das Modell über alle Runden dasselbe.
            var variablen = new IntegerVariableProto[_B, _S];
            for (int b = 0; b < _B; b++)
                for (int s = 0; s < _S; s++)
                    variablen[b, s] = model.Model.Variables[x[b, s].Index];

            void Lege(int[,] plan, Func<int, int, bool> frei)
            {
                for (int b = 0; b < _B; b++)
                    for (int s = 0; s < _S; s++)
                    {
                        bool f = frei(b, s);
                        var grenzen = variablen[b, s].Domain;
                        grenzen[0] = f ? 0 : plan[b, s];
                        grenzen[1] = f ? 1 : plan[b, s];
                    }
            }

            // ---- Vorprüfung: Ist der Ausgangsplan in diesem Modell zulässig? ----
            var plan0 = Kopie(_start);
            Lege(plan0, (b, s) => false);
            model.Maximize(ziel);

            var uhr = System.Diagnostics.Stopwatch.StartNew();
            using var ersterSolver = new CpSolver();
            var status = Löse(model, ersterSolver, worker, 60);
            double grundlast = uhr.Elapsed.TotalSeconds;
            if (_abbruch.IsCancellationRequested) { Gestartet = true; BesterWert = _bewerte(_start); return; }
            if (status != CpSolverStatus.Optimal && status != CpSolverStatus.Feasible)
            {
                Hinderungsgrund = status == CpSolverStatus.Infeasible
                    ? "der Ausgangsplan hält nicht alle harten Regeln des Solvers ein oder hat offene Stunden"
                    : $"die Prüfung des Ausgangsplans blieb ohne Ergebnis ({status})";
                return;
            }

            Gestartet = true;
            BesterWert = _bewerte(_start);
            long aktuellerWert = ersterSolver.Value(ziel);
            long besterModellwert = aktuellerWert;
            var aktuell = plan0;
            var lösung = ersterSolver.Response!.Solution.ToArray();

            // Fix-Relax: Es dürfen nicht mehr geduldete Verstöße werden, als der
            // Ausgangsplan hat (wie Schritt 2 des Hauptsolvers).
            if (geduldeteVerstöße is not null)
                model.Add(geduldeteVerstöße <= ersterSolver.Value(geduldeteVerstöße));

            // ---- Selbstprüfung: Rechnen Modell und Bewertung dasselbe? ----
            long modellwert = ersterSolver.Value(einzelziel is null ? qualität : einzelziel);
            _log(modellwert == BesterWert
                ? $"LNS rechnet im Modell des Hauptsolvers (Selbstprüfung ok: beide Werte {BesterWert})."
                : $"⚠ LNS-Selbstprüfung: Das Modell bewertet den Ausgangsplan mit {modellwert}, das Programm mit " +
                  $"{BesterWert}. Gesucht wird nach dem Modell, gespeichert wird nur, was auch im Programm als besser zählt.");
            _log($"  Verschiebbar: {_kandidaten.Count} Unterrichte, Rechenkerne: {worker}, " +
                 $"Grundzeit je Runde: {grundlast:F1} s.");

            // ---- Runden ----
            var stände = new Dictionary<Auswahl, AuswahlStand>();
            foreach (Auswahl a in Enum.GetValues(typeof(Auswahl)))
                stände[a] = new AuswahlStand { Größe = _optionen.LnsNachbarschaftsGröße };
            var reihenfolge = new[] { Auswahl.Lehrkraft, Auswahl.Klasse, Auswahl.Tage, Auswahl.Zufall };
            int gleichGut = 0, amZeitlimit = 0, verworfen = 0;

            while (DateTime.Now < _deadline && !_abbruch.IsCancellationRequested)
            {
                var art = reihenfolge[Runden % reihenfolge.Length];
                var stand = stände[art];
                Runden++;
                _melde(BesterWert, Runden);

                int größe = Math.Max(KleinsteAuswahl, (int)Math.Round(stand.Größe));
                var (frei, nurSlots) = Wähle(art, größe, aktuell);
                int anzahlFrei = frei.Count(f => f);
                if (anzahlFrei == 0) continue;
                bool allesFrei = nurSlots == null && anzahlFrei >= _kandidaten.Count;

                Lege(aktuell, (b, s) => frei[b] && (nurSlots == null || nurSlots[s]));
                SetzeHint(model, lösung);

                int rest = Math.Max(1, (int)Math.Ceiling((_deadline - DateTime.Now).TotalSeconds));
                uhr.Restart();
                using var solver = new CpSolver();
                status = Löse(model, solver, worker, Math.Min(_optionen.LnsZeitlimitSekunden, rest));
                double sekunden = uhr.Elapsed.TotalSeconds;
                stand.Runden++;
                stand.Sekunden += sekunden;

                // Größe der Auswahl anpassen: schnell bewiesen -> mehr freigeben,
                // Zeitlimit erreicht -> weniger.
                bool bewiesen = status == CpSolverStatus.Optimal;
                if (bewiesen && sekunden < grundlast + 1.5)
                    stand.Größe = Math.Min(_kandidaten.Count, stand.Größe * 1.2 + 1);
                else if (!bewiesen && !_abbruch.IsCancellationRequested)
                {
                    amZeitlimit++;
                    stand.Größe = Math.Max(KleinsteAuswahl, stand.Größe * 0.8);
                }

                if (status != CpSolverStatus.Optimal && status != CpSolverStatus.Feasible) continue;

                long wert = solver.Value(ziel);
                if (wert >= aktuellerWert)
                {
                    var neu = Lies(solver, x);
                    if (!_zulässig(neu)) { verworfen++; continue; }
                    if (wert == aktuellerWert && !Gleich(neu, aktuell)) gleichGut++;

                    // Auch gleich gute Pläne werden zum Ausgangspunkt der nächsten
                    // Runde (521): So bleibt die Suche nicht an einem Plan hängen.
                    aktuell = neu;
                    aktuellerWert = wert;
                    lösung = solver.Response!.Solution.ToArray();

                    int angezeigt = _bewerte(neu);
                    if (angezeigt > BesterWert)
                    {
                        BesterWert = angezeigt;
                        besterModellwert = wert;
                        BesteBelegung = neu;
                        Verbesserungen++;
                        stand.Verbesserungen++;
                        _melde(BesterWert, Runden);
                        _log($"  Runde {Runden} ({Name(art)}, {anzahlFrei} Unterrichte): Verbesserung auf {BesterWert}");
                    }
                    else if (angezeigt == BesterWert && wert > besterModellwert)
                    {
                        // Einzelziel gleich, Gesamtqualität besser.
                        besterModellwert = wert;
                        BesteBelegung = neu;
                    }
                }

                if (allesFrei && bewiesen)
                {
                    _log("  Alle verschiebbaren Unterrichte waren freigegeben und das Ergebnis ist bewiesen das beste – Lauf beendet.");
                    break;
                }
            }

            _log($"LNS: {Runden} Runden, {Verbesserungen} Verbesserungen, {gleichGut} gleich gute Pläne übernommen, " +
                 $"{amZeitlimit} Runden am Rundenlimit" + (verworfen > 0 ? $", {verworfen} verworfen (Regelprüfung)" : "") + ".");
            foreach (var art in reihenfolge)
            {
                var st = stände[art];
                if (st.Runden == 0) continue;
                _log($"  Auswahl {Name(art)}: {st.Runden} Runden, {st.Verbesserungen} Verbesserungen, " +
                     $"Ø {st.Sekunden / st.Runden:F1} s, zuletzt {Math.Round(st.Größe)} Unterrichte");
            }
        }

        private CpSolverStatus Löse(CpModel model, CpSolver solver, int worker, int sekunden)
        {
            solver.StringParameters =
                $"max_time_in_seconds:{sekunden} num_search_workers:{worker} random_seed:{_rnd.Next(1, 1_000_000)}";
            // StopSearch wirkt nur auf einen laufenden Solve, deshalb zusätzlich
            // die Prüfung davor.
            using var reg = _abbruch.Register(() =>
            {
                try { solver.StopSearch(); } catch { /* Runde bereits beendet */ }
            });
            return _abbruch.IsCancellationRequested ? CpSolverStatus.Unknown : solver.Solve(model);
        }

        // Vollständiger Startwert: Der Solver kennt den aktuellen Plan sofort und
        // sucht nur noch Besseres.
        private static void SetzeHint(CpModel model, long[] lösung)
        {
            var hint = new PartialVariableAssignment();
            for (int v = 0; v < lösung.Length; v++)
            {
                hint.Vars.Add(v);
                hint.Values.Add(lösung[v]);
            }
            model.Model.SolutionHint = hint;
        }

        // =====================================================
        // AUSWAHL DER UNTERRICHTE (520)
        // frei[b] = Unterricht darf neu gelegt werden; nurSlots != null = nur
        // seine Stunden in diesen Slots, die übrigen bleiben liegen.
        // =====================================================
        private (bool[] frei, bool[]? nurSlots) Wähle(Auswahl art, int größe, int[,] plan)
        {
            var frei = new bool[_B];
            int anzahl = 0;
            bool[]? nurSlots = null;

            void NimmAus(IEnumerable<int> quelle, int bis)
            {
                foreach (int b in quelle.OrderBy(_ => _rnd.Next()).ToList())
                {
                    if (anzahl >= bis) return;
                    if (frei[b]) continue;
                    frei[b] = true;
                    anzahl++;
                }
            }

            switch (art)
            {
                case Auswahl.Lehrkraft when _vonLehrer.Count > 0:
                {
                    // Eine Lehrkraft mit vielen Strafpunkten, dazu Unterrichte ihrer
                    // Klassen und der Kolleginnen und Kollegen dort.
                    var eigene = _vonLehrer[WähleLehrkraft(plan)];
                    NimmAus(eigene, größe);
                    var umfeld = new HashSet<int>();
                    foreach (int e in eigene.Where(i => frei[i]))
                        foreach (var t in _blocks[e].Teile)
                        {
                            if (_vonLehrer.TryGetValue(t.Lehrer ?? "", out var l)) umfeld.UnionWith(l);
                            foreach (var k in t.Klassen)
                                if (_vonKlasse.TryGetValue(k ?? "", out var kl)) umfeld.UnionWith(kl);
                        }
                    NimmAus(umfeld, größe);
                    break;
                }

                case Auswahl.Klasse when _vonKlasse.Count > 0:
                    // Eine Klasse; reicht sie nicht, die nächste dazu.
                    foreach (var k in _vonKlasse.Keys.OrderBy(_ => _rnd.Next()).ToList())
                    {
                        if (anzahl >= größe) break;
                        NimmAus(_vonKlasse[k], größe);
                    }
                    break;

                case Auswahl.Tage when _tagSlots.Count > 0:
                {
                    // Ein oder zwei Tage: Nur die Stunden an diesen Tagen sind frei,
                    // deshalb dürfen es doppelt so viele Unterrichte sein.
                    nurSlots = new bool[_S];
                    foreach (var tag in _tagSlots.OrderBy(_ => _rnd.Next()).Take(_rnd.Next(1, 3)))
                        foreach (int s in tag) nurSlots[s] = true;
                    var slots = nurSlots;
                    NimmAus(_kandidaten.Where(b =>
                        Enumerable.Range(0, _S).Any(s => slots[s] && plan[b, s] == 1)), 2 * größe);
                    break;
                }

                default:
                    NimmAus(_kandidaten, größe);
                    break;
            }
            return (frei, nurSlots);
        }

        // Zufällig, aber gewichtet: Wer mehr zum gewählten Ziel beiträgt, kommt
        // öfter dran. Jede Lehrkraft behält eine kleine Chance.
        private string WähleLehrkraft(int[,] plan)
        {
            var namen = _vonLehrer.Keys.ToList();
            var gewichte = namen.Select(n => Strafpunkte(n, plan) + 0.3).ToList();
            double ziel = _rnd.NextDouble() * gewichte.Sum();
            for (int i = 0; i < namen.Count; i++)
            {
                ziel -= gewichte[i];
                if (ziel <= 0) return namen[i];
            }
            return namen[namen.Count - 1];
        }

        // Grobe Strafpunkte einer Lehrkraft – nur zum Auswählen, nicht zum Bewerten.
        private double Strafpunkte(string name, int[,] plan)
        {
            bool nachZeit = _optionen.Ziel == VerbesserungsZiel.SpäteDoppelstunden ||
                            _optionen.Ziel == VerbesserungsZiel.SpätePädEinheiten ||
                            _optionen.Ziel == VerbesserungsZiel.HauptfachSpät;
            LehrerStammdaten? sd = null;
            _input.LehrerStammdaten?.TryGetValue(name, out sd);

            double punkte = 0;
            foreach (var tag in _tagSlots)
            {
                int stunden = 0, lücke = 0;
                foreach (int s in tag)
                {
                    // Nur die verschiebbaren Unterrichte zu kennen genügt hier.
                    bool belegt = _vonLehrer[name].Any(b => plan[b, s] == 1);
                    if (!belegt) { if (stunden > 0) lücke++; continue; }
                    if (nachZeit)
                    {
                        if (_slots[s].Stunde >= PlanBewertung.ErsteSpaeteStunde) punkte++;
                    }
                    else
                    {
                        punkte += lücke;
                        if (lücke == 2) punkte += _input.StrafeDoppelHohlstunde;
                        if (lücke >= 3) punkte += _input.StrafeDreifachHohlstunde;
                        if (_slots[s].LehrerWunsch != null &&
                            _slots[s].LehrerWunsch.TryGetValue(name, out int lw) && lw == -2)
                            punkte += _input.StrafeMinus2Verletzungen;
                        if (_vonLehrer[name].Any(b => plan[b, s] == 1 &&
                                ZeitwunschUnterricht.Wert(_slots[s], _blocks[b]) == -2))
                            punkte += _input.StrafeMinus2Verletzungen;
                    }
                    lücke = 0;
                    stunden++;
                }
                if (nachZeit || stunden == 0) continue;
                if (stunden == 1) punkte++;
                if (sd != null && ((sd.StdTagMax.HasValue && stunden > sd.StdTagMax.Value) ||
                                   (sd.StdTagMin.HasValue && stunden < sd.StdTagMin.Value)))
                    punkte += _input.StrafeEinzelstunde;
            }
            return punkte;
        }

        // =====================================================
        // ZIELFUNKTION FÜR EINZELZIELE (518)
        // Zählt dasselbe wie PlanVerbesserung.BerechneZiel. null = Gesamtqualität.
        // Die Hilfsvariablen sind nur nach unten begrenzt; das Maximieren drückt
        // sie auf den richtigen Wert.
        // =====================================================
        private LinearExpr? BaueEinzelziel(
            CpModel model, BoolVar[,] x, List<BoolVar> späteDoppel, List<BoolVar> späteEinheiten)
        {
            var strafen = new List<IntVar>();
            switch (_optionen.Ziel)
            {
                case VerbesserungsZiel.SpäteDoppelstunden:
                    strafen.AddRange(späteDoppel);
                    break;

                case VerbesserungsZiel.SpätePädEinheiten:
                    strafen.AddRange(späteEinheiten);
                    break;

                case VerbesserungsZiel.Hohlstunden:
                    foreach (var (u, vber) in BelegtJeLehrerTag(model, x, vberErlaubt: true))
                    {
                        int n = u.Length;
                        // Jede Vber-Stunde ist eine Hohlstunde, auch am Tagesrand.
                        // Liegt sie in einer Lücke, zählt der Platz nur einmal: Dort
                        // ist u = 1, die Lückenformel unten ergibt also 0.
                        strafen.AddRange(vber);
                        if (n < 3) continue;
                        // vor[i] = Unterricht vor Stunde i, nach[i] = Unterricht nach Stunde i
                        var vor = new BoolVar[n];
                        var nach = new BoolVar[n];
                        for (int i = 1; i < n; i++)
                        {
                            vor[i] = model.NewBoolVar("lns_vor");
                            model.Add(vor[i] >= u[i - 1]);
                            if (i > 1) model.Add(vor[i] >= vor[i - 1]);
                        }
                        for (int i = n - 2; i >= 0; i--)
                        {
                            nach[i] = model.NewBoolVar("lns_nach");
                            model.Add(nach[i] >= u[i + 1]);
                            if (i < n - 2) model.Add(nach[i] >= nach[i + 1]);
                        }
                        for (int i = 1; i < n - 1; i++)
                        {
                            var hohl = model.NewBoolVar("lns_hohl");
                            model.Add(hohl >= vor[i] + nach[i] - u[i] - 1);
                            strafen.Add(hohl);
                        }
                    }
                    break;

                case VerbesserungsZiel.Einzelstunden:
                    foreach (var (u, _) in BelegtJeLehrerTag(model, x, vberErlaubt: false))
                    {
                        // Genau eine Stunde am Tag: belegt[i] minus alle anderen = 1.
                        var einzel = model.NewBoolVar("lns_einzel");
                        for (int i = 0; i < u.Length; i++)
                        {
                            var andere = u.Where((_, j) => j != i).ToList();
                            if (andere.Count == 0) model.Add(einzel >= u[i]);
                            else model.Add(einzel >= u[i] - LinearExpr.Sum(andere));
                        }
                        strafen.Add(einzel);
                    }
                    break;

                case VerbesserungsZiel.HauptfachSpät:
                {
                    var hauptfächer = new HashSet<string> { "D", "E", "M", "F" };
                    var einheiten = new Dictionary<(string klasse, string fach), HashSet<int>>();
                    for (int b = 0; b < _B; b++)
                        foreach (var t in _blocks[b].Teile)
                        {
                            string fach = t.Fach.Trim();
                            if (!hauptfächer.Contains(fach)) continue;
                            foreach (var klasse in t.Klassen)
                            {
                                if (!einheiten.TryGetValue((klasse, fach), out var ids))
                                    einheiten[(klasse, fach)] = ids = new HashSet<int>();
                                ids.Add(b);
                            }
                        }
                    foreach (var ids in einheiten.Values)
                    {
                        int wst = ids.Sum(b => _blocks[b].Wst);
                        if (wst == 0) continue;
                        int erlaubt = (int)Math.Floor(wst * _input.HauptfachSpätAnteilProzent / 100.0);
                        var spät = ids.SelectMany(b => Enumerable.Range(0, _S)
                            .Where(s => _slots[s].Stunde >= 5).Select(s => x[b, s])).ToList();
                        if (spät.Count == 0) continue;
                        var über = model.NewIntVar(0, wst, "lns_hfspät");
                        model.Add(über >= LinearExpr.Sum(spät) - erlaubt);
                        strafen.Add(über);
                    }
                    break;
                }

                default:
                    return null;
            }
            return strafen.Count == 0 ? LinearExpr.Constant(0) : LinearExpr.Sum(strafen) * -1;
        }

        // Je Lehrkraft und Tag: belegt[i] = Unterricht oder Vber in der i-ten Stunde.
        // Alle Unterrichte zählen, auch die nicht verschiebbaren. vber (nur mit
        // vberErlaubt) = je Platz „hier liegt nur Vber“, nur nach unten begrenzt.
        private List<(BoolVar[] belegt, List<BoolVar> vber)> BelegtJeLehrerTag(
            CpModel model, BoolVar[,] x, bool vberErlaubt)
        {
            var ergebnis = new List<(BoolVar[] belegt, List<BoolVar> vber)>();
            foreach (var name in _blocks.SelectMany(b => b.Teile.Select(t => t.Lehrer)).Distinct())
            {
                var seine = Enumerable.Range(0, _B)
                    .Where(b => _blocks[b].Teile.Any(t => t.Lehrer == name)).ToList();
                var vberBlöcke = vberErlaubt
                    ? seine.Where(b => Hohlstunden.NurVber(_blocks[b], name)).ToList()
                    : new List<int>();
                var unterricht = seine.Except(vberBlöcke).ToList();

                foreach (var tag in _tagSlots)
                {
                    var vber = new List<BoolVar>();
                    var belegt = tag.Select(s =>
                    {
                        var u = model.NewBoolVar("lns_u");
                        foreach (int b in seine) model.Add(u >= x[b, s]);
                        model.Add(LinearExpr.Sum(seine.Select(b => x[b, s])) >= u);
                        return u;
                    }).ToArray();

                    if (vberBlöcke.Count > 0)
                        foreach (int s in tag)
                        {
                            var v = model.NewBoolVar("lns_vber");
                            foreach (int b in vberBlöcke)
                            {
                                if (unterricht.Count == 0) model.Add(v >= x[b, s]);
                                else model.Add(v >= x[b, s] - LinearExpr.Sum(unterricht.Select(k => x[k, s])));
                            }
                            vber.Add(v);
                        }
                    ergebnis.Add((belegt, vber));
                }
            }
            return ergebnis;
        }

        // =====================================================
        // KLEINE HELFER
        // =====================================================
        private int[,] Lies(CpSolver solver, BoolVar[,] x)
        {
            var plan = new int[_B, _S];
            for (int b = 0; b < _B; b++)
                for (int s = 0; s < _S; s++)
                    plan[b, s] = (int)solver.Value(x[b, s]);
            return plan;
        }

        private int[,] Kopie(int[,] quelle)
        {
            var plan = new int[_B, _S];
            for (int b = 0; b < _B; b++)
                for (int s = 0; s < _S; s++)
                    plan[b, s] = quelle[b, s];
            return plan;
        }

        private bool Gleich(int[,] a, int[,] c)
        {
            for (int b = 0; b < _B; b++)
                for (int s = 0; s < _S; s++)
                    if (a[b, s] != c[b, s]) return false;
            return true;
        }

        private static string Name(Auswahl a) => a switch
        {
            Auswahl.Lehrkraft => "Lehrkraft",
            Auswahl.Klasse    => "Klasse",
            Auswahl.Tage      => "Tage",
            _                 => "zufällig"
        };
    }
}
