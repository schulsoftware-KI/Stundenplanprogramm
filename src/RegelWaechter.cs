using Google.OrTools.Sat;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Stundenplan_V2
{
    /// <summary>
    /// Harte Solver-Regeln für „14. Lösung verbessern“ – eine Stelle für alle drei
    /// Verfahren: Hill Climbing und Simulated Annealing fragen TauschErlaubt, LNS
    /// bekommt dieselben Regeln über FügeRegelnHinzu ins Teilmodell.
    ///
    /// Vorbild ist StundenplanEngine.PlanenIntern. Abgedeckt sind:
    ///   Tagesregel, Keine 3 in Folge, Fach pro Klasse und Tag, Doppelstunden-
    ///   Minimum/-Maximum (je Klasse und Fach, Minimum auch je UNr), große Pause,
    ///   Verbot später Doppelstunden, Fachraum (FGR), Spät-Früh (-3) und die
    ///   Bereitschaften in der 1. Stunde (Mindestzahl nur mit „hart“, Höchstzahl Vber)
    ///   und Vber in der 1. Stunde nur mit Unterricht in der 2.
    /// „Fächer beliebig oft am Tag“ (PM) sind wie im Solver ausgenommen: ganze
    /// UNrn von Tagesregel und „Keine 3 in Folge“ (PlanValidator.IstBeliebigOft),
    /// einzelne Fächer von „Fach pro Klasse und Tag“ und Doppelstunden-Min/Max.
    ///
    /// DULDUNG: Was der Ausgangsplan an einer Stelle schon verletzt (Fix-Relax,
    /// Handänderung im Plan-Editor), bleibt dort erlaubt, darf aber nicht schlimmer
    /// werden. Überall sonst gilt die Regel streng. Ohne Duldung wäre bei einem
    /// solchen Plan jeder Tausch ungültig und das Teilmodell unlösbar.
    ///
    /// NICHT hier, weil ohne Duldung: Lehrer-/Klassenkollision, Sperren,
    /// Fixierungen, freie Tage/Stunden, Verbot Bad units (siehe PlanVerbesserung).
    /// </summary>
    internal sealed class RegelWaechter
    {
        // Eine (Klasse, Fach)-Gruppe mit allem, was für sie vorberechnet ist.
        private sealed class GruppenInfo
        {
            public GruppenInfo(DoppelGruppen.Gruppe gruppe, List<List<int>> kkkGruppen, int tage)
            {
                Gruppe = gruppe;
                KkkGruppen = kkkGruppen;
                MinDoppel = gruppe.MinDoppel;
                MaxDoppel = gruppe.MaxDoppel;
                VorkommenStart = new int[tage];
                ÜberschussStart = new int[tage];
            }

            public DoppelGruppen.Gruppe Gruppe { get; }
            public List<List<int>> KkkGruppen { get; }

            /// <summary>Fach steht in „Fächer beliebig oft am Tag“.</summary>
            public bool Gelistet;

            // Doppelstunden: Vorgabe, ggf. auf den Stand des Ausgangsplans gedehnt.
            public int MinDoppel;
            public int MaxDoppel;

            // Fach pro Klasse und Tag im Ausgangsplan, je Tag.
            public readonly int[] VorkommenStart;
            public readonly int[] ÜberschussStart;   // Vorkommen - (1 + Doppelstunde), min. 0

            // Slot s: Doppelstunde (s, s+1) trotz Regel erlaubt?
            public readonly HashSet<int> PauseErlaubt = new HashSet<int>();
            public readonly HashSet<int> SpätErlaubt = new HashSet<int>();
        }

        private sealed class RaumInfo
        {
            public string Fachgruppe = "";
            public int[] Bedarf = Array.Empty<int>();          // je Block
            public List<int> Blöcke = new List<int>();         // Blöcke mit Bedarf > 0
            public int[] LimitA = Array.Empty<int>();          // je Slot (mit Duldung)
            public int[] LimitB = Array.Empty<int>();
        }

        private readonly List<UnterrichtsBlock> _blocks;
        private readonly List<ZeitSlot> _slots;
        private readonly int _B, _S;

        private readonly List<string> _tage;
        private readonly int[] _tagVon;                // Slot -> Tag-Index
        private readonly List<int>[] _tagSlots;        // Tag-Index -> Slots
        private readonly bool[] _folgt;                // s und s+1: gleicher Tag, direkt hintereinander
        private readonly bool[] _pause;                // ... und große Pause dazwischen
        private readonly bool[] _spät;                 // ... und verbotene späte Doppelstunde

        private readonly bool[] _frei;                 // Block ganz „beliebig oft am Tag“
        private readonly int[,] _tagLimit;             // Block x Tag (mit Duldung)
        private readonly HashSet<(int b, int s)> _dreiErlaubt = new HashSet<(int b, int s)>();

        // Doppelstunden aus eigenen Stunden je Block (DoppelGruppen.EigenNötig);
        // 0 = keine Vorgabe. Ggf. auf den Stand des Ausgangsplans gesenkt.
        private readonly int[] _eigenMin;

        private readonly List<GruppenInfo> _gruppen = new List<GruppenInfo>();
        private readonly List<int>[] _gruppenVonBlock;
        private readonly List<RaumInfo> _räume = new List<RaumInfo>();

        // Spät-Früh: nur Lehrkräfte mit -3.
        private readonly Dictionary<string, List<int>> _spätFrühBlöcke = new Dictionary<string, List<int>>();
        private readonly List<string>[] _spätFrühVonBlock;
        private readonly HashSet<(string lehrer, int tag)> _spätFrühErlaubt = new HashSet<(string lehrer, int tag)>();
        private readonly int _spätGrenze, _frühGrenze, _schwelle;

        // Bereitschaften in der 1. Stunde; die Grenzen enthalten die Duldung.
        private readonly BereitschaftsPlan _bereitschaft;
        private readonly BereitschaftsPlan.Grenzen _bereitschaftGrenzen;
        private readonly int[,] _start;

        // Vber in der 1. Stunde nur mit Unterricht in der 2.; erlaubt = schon im
        // Ausgangsplan verletzt.
        private readonly VberErsteStunde _vberErste;
        private readonly HashSet<int> _vberErsteErlaubt;

        /// <summary>Regel -> Anzahl der im Ausgangsplan verletzten, geduldeten Stellen.</summary>
        public SortedDictionary<string, int> Geduldet { get; } =
            new SortedDictionary<string, int>(StringComparer.Ordinal);

        /// <summary>Stunden je Block im Ausgangsplan (bei einem Teilplan weniger als Wst).</summary>
        public int[] StundenImStart { get; }

        public RegelWaechter(
            int[,] start,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            StundenplanInput input)
        {
            _blocks = blocks;
            _slots = slots;
            _B = blocks.Count;
            _S = slots.Count;

            // ---- Zeitraster ----
            _tage = slots.Select(z => z.WTag).Distinct().ToList();
            _tagVon = slots.Select(z => _tage.IndexOf(z.WTag)).ToArray();
            _tagSlots = Enumerable.Range(0, _tage.Count)
                .Select(d => Enumerable.Range(0, _S).Where(s => _tagVon[s] == d).ToList())
                .ToArray();
            _folgt = new bool[_S];
            _pause = new bool[_S];
            _spät = new bool[_S];
            for (int s = 0; s < _S - 1; s++)
            {
                _folgt[s] = _tagVon[s] == _tagVon[s + 1] && slots[s].Stunde + 1 == slots[s + 1].Stunde;
                if (!_folgt[s]) continue;
                _pause[s] = input.GrossePausen != null && input.GrossePausen.Any(p =>
                    p.stundeVor == slots[s].Stunde && p.stundeNach == slots[s + 1].Stunde);
                _spät[s] = input.VerbotSpäteDoppel && slots[s].Stunde >= PlanBewertung.ErsteSpaeteStunde;
            }

            StundenImStart = new int[_B];
            for (int b = 0; b < _B; b++)
                for (int s = 0; s < _S; s++)
                    if (start[b, s] == 1) StundenImStart[b]++;

            // ---- Tagesregel und Keine 3 in Folge ----
            _frei = blocks.Select(PlanValidator.IstBeliebigOft).ToArray();
            _tagLimit = new int[_B, _tage.Count];
            for (int b = 0; b < _B; b++)
            {
                int maxD = blocks[b].Teile.Count > 0 ? blocks[b].Teile.Max(t => t.MaxDoppel) : 0;
                int limit = (maxD == 0 && blocks[b].Wst >= 2) ? 1 : 2;
                for (int d = 0; d < _tage.Count; d++)
                {
                    int ist = StundenAmTag(start, b, d);
                    _tagLimit[b, d] = Math.Max(limit, ist);
                    if (!_frei[b] && ist > limit) Dulde("Tagesregel");
                }
                if (_frei[b]) continue;
                for (int s = 0; s < _S - 2; s++)
                    if (IstDreier(start, b, s))
                    {
                        _dreiErlaubt.Add((b, s));
                        Dulde("Keine 3 in Folge");
                    }
            }

            // ---- (Klasse, Fach)-Gruppen ----
            _gruppenVonBlock = Enumerable.Range(0, _B).Select(_ => new List<int>()).ToArray();
            var doppelG = DoppelGruppen.BaueGruppen(blocks);
            _eigenMin = new int[_B];
            for (int b = 0; b < _B; b++)
            {
                if (!doppelG.EigenNötig(b)) continue;
                int eigene = EigeneDoppel(start, b);
                _eigenMin[b] = Math.Min(doppelG.EigenMinimum[b], eigene);
                if (eigene < doppelG.EigenMinimum[b]) Dulde("Doppelstunden-Minimum je UNr");
            }

            foreach (var g in doppelG.Gruppen)
            {
                var info = new GruppenInfo(g, StundenplanEngine.BildeKkkGruppen(blocks, g.Mitglieder), _tage.Count)
                {
                    Gelistet = PlanValidator.BeliebigOftFaecher != null &&
                               PlanValidator.BeliebigOftFaecher.Contains(g.Fach)
                };

                int doppel = 0;
                for (int s = 0; s < _S - 1; s++)
                {
                    // Wie im Solver: von Fixierungen dieser Gruppe gebildete späte
                    // Doppelstunden sind immer erlaubt.
                    if (_spät[s] &&
                        g.Mitglieder.Any(b => slots[s].FixUNrn.Contains(blocks[b].UNr)) &&
                        g.Mitglieder.Any(b => slots[s + 1].FixUNrn.Contains(blocks[b].UNr)))
                        info.SpätErlaubt.Add(s);

                    if (!_folgt[s] || !DoppelGruppen.IstDoppel(g, start, s)) continue;
                    doppel++;
                    if (_pause[s] && !g.DoppelÜberPauseErlaubt)
                    {
                        info.PauseErlaubt.Add(s);
                        Dulde("Große Pause");
                    }
                    if (_spät[s] && info.SpätErlaubt.Add(s)) Dulde("Späte Doppelstunden");
                }

                if (!info.Gelistet)
                {
                    if (doppel < info.MinDoppel || doppel > info.MaxDoppel) Dulde("Doppelstunden-Min/Max");
                    info.MinDoppel = Math.Min(info.MinDoppel, doppel);
                    info.MaxDoppel = Math.Max(info.MaxDoppel, doppel);

                    for (int d = 0; d < _tage.Count; d++)
                    {
                        int vorkommen = Vorkommen(start, info, d);
                        int überschuss = Math.Max(0, vorkommen - 1 - (HatDoppelAmTag(start, g, d) ? 1 : 0));
                        info.VorkommenStart[d] = vorkommen;
                        info.ÜberschussStart[d] = überschuss;
                        if (überschuss > 0) Dulde("Fach pro Klasse und Tag");
                    }
                }

                foreach (int b in g.Mitglieder) _gruppenVonBlock[b].Add(_gruppen.Count);
                _gruppen.Add(info);
            }

            // ---- Fachräume ----
            foreach (var fg in input.Fachraeume ?? new Dictionary<string, int>())
            {
                var raum = new RaumInfo
                {
                    Fachgruppe = fg.Key,
                    Bedarf = blocks.Select(bl => bl.FachraumBedarf(fg.Key)).ToArray(),
                    LimitA = new int[_S],
                    LimitB = new int[_S]
                };
                raum.Blöcke = Enumerable.Range(0, _B).Where(b => raum.Bedarf[b] > 0).ToList();
                if (raum.Blöcke.Count == 0) continue;

                for (int s = 0; s < _S; s++)
                {
                    int a = Raumbedarf(start, raum, s, wocheA: true);
                    int b = Raumbedarf(start, raum, s, wocheA: false);
                    raum.LimitA[s] = Math.Max(fg.Value, a);
                    raum.LimitB[s] = Math.Max(fg.Value, b);
                    if (a > fg.Value || b > fg.Value) Dulde("Fachraum");
                }
                _räume.Add(raum);
            }

            // ---- Spät-Früh (-3) ----
            _spätGrenze = input.SpätGrenzeFolgetag;
            _frühGrenze = input.FrühGrenzeFolgetag;
            _schwelle = input.SchwelleStdTagVortag;
            _spätFrühVonBlock = Enumerable.Range(0, _B).Select(_ => new List<string>()).ToArray();
            foreach (var lehrer in input.LehrerSpätFrühMinus3 ?? new HashSet<string>())
            {
                var seine = Enumerable.Range(0, _B)
                    .Where(b => blocks[b].Teile.Any(t => t.Lehrer == lehrer))
                    .ToList();
                if (seine.Count == 0) continue;
                _spätFrühBlöcke[lehrer] = seine;
                foreach (int b in seine) _spätFrühVonBlock[b].Add(lehrer);
                for (int d = 0; d < _tage.Count - 1; d++)
                    if (VerletztSpätFrüh(start, seine, d))
                    {
                        _spätFrühErlaubt.Add((lehrer, d));
                        Dulde("Spät-Früh (-3)");
                    }
            }

            // ---- Bereitschaften in der 1. Stunde ----
            _bereitschaft = new BereitschaftsPlan(Bereitschaft.Aktuell, blocks, slots);
            _bereitschaftGrenzen = _bereitschaft.BaueGrenzen(start);
            _start = (int[,])start.Clone();   // der Aufrufer tauscht im Original weiter
            foreach (var v in _bereitschaft.Verstöße(start)) Dulde(v.Kategorie);

            // ---- Vber in der 1. Stunde ----
            _vberErste = new VberErsteStunde(blocks, slots);
            _vberErsteErlaubt = _vberErste.VerletzteFälle(start);
            foreach (var v in _vberErste.Verstöße(start)) Dulde(v.Kategorie);
        }

        private void Dulde(string regel) =>
            Geduldet[regel] = (Geduldet.TryGetValue(regel, out int n) ? n : 0) + 1;

        // ---------------------------------------------------------------
        // Prüfung eines Tauschs (Hill Climbing, Simulated Annealing)
        // ---------------------------------------------------------------

        /// <summary>
        /// Hält die Belegung NACH dem Tausch (Block b1: s1 -> s2, Block b2:
        /// s2 -> s1) alle Regeln ein? Geprüft wird nur, was sich geändert haben
        /// kann. Das genügt, weil der Plan davor die Regeln (mit Duldung) einhielt:
        /// der Ausgangsplan tut es nach Konstruktion, und übernommen werden nur
        /// erlaubte Tausche.
        /// </summary>
        public bool TauschErlaubt(int[,] belegung, int b1, int s1, int b2, int s2)
        {
            int d1 = _tagVon[s1], d2 = _tagVon[s2];

            if (!TagesregelOk(belegung, b1, d2) || !TagesregelOk(belegung, b2, d1)) return false;
            if (!DreierOk(belegung, b1, s2) || !DreierOk(belegung, b2, s1)) return false;
            if (!EigeneDoppelOk(belegung, b1) || !EigeneDoppelOk(belegung, b2)) return false;
            if (!RaumOk(belegung, b1, b2, s1) || !RaumOk(belegung, b1, b2, s2)) return false;

            foreach (int g in _gruppenVonBlock[b1])
                if (!GruppeOk(belegung, _gruppen[g], d1, d2)) return false;
            if (b2 != b1)
                foreach (int g in _gruppenVonBlock[b2])
                    if (!GruppeOk(belegung, _gruppen[g], d1, d2)) return false;

            return SpätFrühOk(belegung, b1) && (b2 == b1 || SpätFrühOk(belegung, b2)) &&
                   BereitschaftOk(belegung, b1, s1, b2, s2) &&
                   ((!_vberErste.Berührt(s1) && !_vberErste.Berührt(s2)) ||
                    _vberErste.HältEin(belegung, _vberErsteErlaubt));
        }

        private bool TagesregelOk(int[,] belegung, int b, int d) =>
            _frei[b] || StundenAmTag(belegung, b, d) <= _tagLimit[b, d];

        private bool EigeneDoppelOk(int[,] belegung, int b) =>
            _eigenMin[b] == 0 || EigeneDoppel(belegung, b) >= _eigenMin[b];

        private bool DreierOk(int[,] belegung, int b, int s)
        {
            if (_frei[b]) return true;
            for (int von = Math.Max(0, s - 2); von <= s && von < _S - 2; von++)
                if (IstDreier(belegung, b, von) && !_dreiErlaubt.Contains((b, von))) return false;
            return true;
        }

        private bool RaumOk(int[,] belegung, int b1, int b2, int s)
        {
            foreach (var raum in _räume)
            {
                if (raum.Bedarf[b1] == 0 && raum.Bedarf[b2] == 0) continue;
                if (Raumbedarf(belegung, raum, s, wocheA: true) > raum.LimitA[s]) return false;
                if (Raumbedarf(belegung, raum, s, wocheA: false) > raum.LimitB[s]) return false;
            }
            return true;
        }

        private bool GruppeOk(int[,] belegung, GruppenInfo info, int d1, int d2)
        {
            var g = info.Gruppe;
            int doppel = 0;
            for (int s = 0; s < _S - 1; s++)
            {
                if (!_folgt[s] || !DoppelGruppen.IstDoppel(g, belegung, s)) continue;
                doppel++;
                if (_pause[s] && !g.DoppelÜberPauseErlaubt && !info.PauseErlaubt.Contains(s)) return false;
                if (_spät[s] && !info.SpätErlaubt.Contains(s)) return false;
            }

            if (info.Gelistet) return true;   // „beliebig oft am Tag“
            if (doppel < info.MinDoppel || doppel > info.MaxDoppel) return false;
            return FachAmTagOk(belegung, info, d1) && (d2 == d1 || FachAmTagOk(belegung, info, d2));
        }

        private bool FachAmTagOk(int[,] belegung, GruppenInfo info, int d)
        {
            int vorkommen = Vorkommen(belegung, info, d);
            if (vorkommen <= 1) return true;
            int überschuss = vorkommen - 1 - (HatDoppelAmTag(belegung, info.Gruppe, d) ? 1 : 0);
            if (überschuss <= 0) return true;
            return vorkommen <= info.VorkommenStart[d] && überschuss <= info.ÜberschussStart[d];
        }

        private bool SpätFrühOk(int[,] belegung, int b)
        {
            foreach (var lehrer in _spätFrühVonBlock[b])
                for (int d = 0; d < _tage.Count - 1; d++)
                    if (!_spätFrühErlaubt.Contains((lehrer, d)) &&
                        VerletztSpätFrüh(belegung, _spätFrühBlöcke[lehrer], d)) return false;
            return true;
        }

        private bool BereitschaftOk(int[,] belegung, int b1, int s1, int b2, int s2)
        {
            if (!_bereitschaft.Aktiv) return true;
            if (!_bereitschaft.IstBereitschaft(b1) && !_bereitschaft.IstBereitschaft(b2)) return true;
            if (!_bereitschaft.IstErsteStunde(s1) && !_bereitschaft.IstErsteStunde(s2)) return true;
            return _bereitschaft.HältEin(belegung, _bereitschaftGrenzen);
        }

        // ---------------------------------------------------------------
        // Bausteine auf der Belegung (Zählung wie im Solver)
        // ---------------------------------------------------------------

        private int StundenAmTag(int[,] belegung, int b, int d)
        {
            int n = 0;
            foreach (int s in _tagSlots[d]) n += belegung[b, s];
            return n;
        }

        private int EigeneDoppel(int[,] belegung, int b)
        {
            int n = 0;
            for (int s = 0; s < _S - 1; s++)
                if (_folgt[s] && belegung[b, s] == 1 && belegung[b, s + 1] == 1) n++;
            return n;
        }

        private bool IstDreier(int[,] belegung, int b, int s) =>
            _folgt[s] && _folgt[s + 1] &&
            belegung[b, s] == 1 && belegung[b, s + 1] == 1 && belegung[b, s + 2] == 1;

        // KKK-gleiche Blöcke zählen im selben Slot nur einmal
        // (wie StundenplanEngine.BaueFachKlasseTagVars).
        private int Vorkommen(int[,] belegung, GruppenInfo info, int d)
        {
            int n = 0;
            foreach (var kkk in info.KkkGruppen)
                foreach (int s in _tagSlots[d])
                    foreach (int b in kkk)
                        if (belegung[b, s] == 1) { n++; break; }
            return n;
        }

        private bool HatDoppelAmTag(int[,] belegung, DoppelGruppen.Gruppe g, int d)
        {
            foreach (int s in _tagSlots[d])
                if (_folgt[s] && DoppelGruppen.IstDoppel(g, belegung, s)) return true;
            return false;
        }

        // A-Woche: alle Blöcke außer „B“; B-Woche: alle außer „A“ (RoomConstraint).
        private int Raumbedarf(int[,] belegung, RaumInfo raum, int s, bool wocheA)
        {
            int n = 0;
            string andere = wocheA ? "B" : "A";
            foreach (int b in raum.Blöcke)
                if (belegung[b, s] == 1 && (_blocks[b].WochenGruppe ?? "") != andere)
                    n += raum.Bedarf[b];
            return n;
        }

        // Wie StundenplanEngine.AddHarteSpätFrüh: später Tag d UND (falls Schwelle)
        // mehr als Schwelle Stunden an d UND früher Beginn am Folgetag.
        private bool VerletztSpätFrüh(int[,] belegung, List<int> lehrerBlöcke, int d)
        {
            bool spät = false;
            int stunden = 0;
            foreach (int s in _tagSlots[d])
                foreach (int b in lehrerBlöcke)
                    if (belegung[b, s] == 1)
                    {
                        stunden++;
                        if (_slots[s].Stunde >= _spätGrenze) spät = true;
                    }
            if (!spät || (_schwelle > 0 && stunden <= _schwelle)) return false;

            foreach (int s in _tagSlots[d + 1])
                if (_slots[s].Stunde <= _frühGrenze)
                    foreach (int b in lehrerBlöcke)
                        if (belegung[b, s] == 1) return true;
            return false;
        }

        // ---------------------------------------------------------------
        // Dieselben Regeln fürs LNS-Teilmodell
        // ---------------------------------------------------------------

        /// <summary>
        /// Baut alle Regeln (mit Duldung) ins Teilmodell ein. Regeln, die nur
        /// nicht freigegebene Blöcke betreffen, entfallen: diese liegen fest und
        /// hielten die Regeln schon vorher ein.
        /// </summary>
        public void FügeRegelnHinzu(
            CpModel model, BoolVar[,] x, DoppelGruppen doppelG, HashSet<int> freigegeben,
            StundenplanInput input)
        {
            // Tagesregel und Keine 3 in Folge
            foreach (int b in freigegeben)
            {
                if (_frei[b]) continue;
                for (int d = 0; d < _tage.Count; d++)
                    model.Add(LinearExpr.Sum(_tagSlots[d].Select(s => x[b, s])) <= _tagLimit[b, d]);
                for (int s = 0; s < _S - 2; s++)
                    if (_folgt[s] && _folgt[s + 1] && !_dreiErlaubt.Contains((b, s)))
                        model.Add(x[b, s] + x[b, s + 1] + x[b, s + 2] <= 2);
            }

            // Doppelstunden aus eigenen Stunden
            foreach (int b in freigegeben)
                DoppelGruppen.FordereEigene(model, x, _slots, b, _eigenMin[b]);

            // Regeln je (Klasse, Fach)-Gruppe
            for (int gi = 0; gi < _gruppen.Count; gi++)
            {
                var info = _gruppen[gi];
                if (!info.Gruppe.Mitglieder.Any(freigegeben.Contains)) continue;
                var D = doppelG.Finde(info.Gruppe.Klasse, info.Gruppe.Fach)?.D;
                if (D == null) continue;

                var alle = new List<BoolVar>();
                for (int s = 0; s < _S - 1; s++)
                {
                    if (D[s] is null) continue;
                    alle.Add(D[s]);
                    bool verboten =
                        (_pause[s] && !info.Gruppe.DoppelÜberPauseErlaubt && !info.PauseErlaubt.Contains(s)) ||
                        (_spät[s] && !info.SpätErlaubt.Contains(s));
                    if (verboten) model.Add(D[s] == 0);
                }

                if (info.Gelistet) continue;   // „beliebig oft am Tag“

                if (alle.Count > 0)
                {
                    model.Add(LinearExpr.Sum(alle) >= info.MinDoppel);
                    model.Add(LinearExpr.Sum(alle) <= info.MaxDoppel);
                }

                for (int d = 0; d < _tage.Count; d++)
                {
                    var vorkommen = StundenplanEngine.BaueFachKlasseTagVars(
                        model, x, _blocks, info.Gruppe.Mitglieder, _tagSlots[d], $"lns_fpkt_{gi}_{d}");
                    if (vorkommen.Count == 0) continue;

                    var amTag = _tagSlots[d].Where(s => s < _S - 1 && D[s] is not null).Select(s => D[s]).ToList();
                    var hatDoppel = model.NewBoolVar($"lns_hatDoppel_{gi}_{d}");
                    if (amTag.Count > 0)
                    {
                        foreach (var dv in amTag) model.Add(hatDoppel >= dv);
                        model.Add(hatDoppel <= LinearExpr.Sum(amTag));
                    }
                    else
                        model.Add(hatDoppel == 0);

                    // Normal: Summe <= 1 + Doppelstunde. Geduldet: um den Überschuss
                    // des Ausgangsplans mehr, aber nie mehr Stunden als dort.
                    int geduldet = info.ÜberschussStart[d];
                    model.Add(LinearExpr.Sum(vorkommen) <= hatDoppel + (1 + geduldet));
                    if (geduldet > 0)
                        model.Add(LinearExpr.Sum(vorkommen) <= info.VorkommenStart[d]);
                }
            }

            // Fachräume
            if (_räume.Count > 0)
                RoomConstraint.Add(model, x, _blocks,
                    _räume.ToDictionary(r => r.Fachgruppe, r => input.Fachraeume[r.Fachgruppe]), _S,
                    limitFür: (fachgruppe, s, wocheA) =>
                    {
                        var raum = _räume.First(r => r.Fachgruppe == fachgruppe);
                        return wocheA ? raum.LimitA[s] : raum.LimitB[s];
                    });

            // Spät-Früh (-3)
            if (_spätFrühBlöcke.Count > 0)
                StundenplanEngine.AddHarteSpätFrüh(model, x, _blocks, _slots, _B, _S,
                    new HashSet<string>(_spätFrühBlöcke.Keys),
                    _spätGrenze, _frühGrenze, _schwelle,
                    dulden: (lehrer, tag) => _spätFrühErlaubt.Contains((lehrer, tag)));

            // Bereitschaften in der 1. Stunde
            _bereitschaft.BaueModell(model, x, mindestzahl: true, höchstzahl: true,
                ausgangsplan: _start, mitStrafen: false);

            // Vber in der 1. Stunde nur mit Unterricht in der 2.
            _vberErste.BaueModell(model, x, ausgangsplan: _start);
        }
    }
}
