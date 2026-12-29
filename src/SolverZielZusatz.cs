using System;
using System.Collections.Generic;
using System.Linq;

namespace Stundenplan_V2
{
    /// <summary>
    /// Die fünf Posten der Solver-Zielfunktion, die in PlanBewertung (angezeigte
    /// Qualität) fehlen: Belohnung freier Tage/Bänder, Strafe Std.-Folge,
    /// „Fächer-Doppelstd. nicht am selben Tag“ (LNS-2, 519), die Strafe für
    /// fehlende NuHos (NH, 540) und die Bereitschaften in der 1. Stunde (BE, 570).
    /// „Lösung verbessern“
    /// rechnet sie zur Gesamtqualität dazu und verfolgt damit dasselbe Ziel wie
    /// Button 10. Zählweise wie in StundenplanEngine.PlanenIntern.
    ///
    /// Die Listen entstehen einmal im Konstruktor: Simulated Annealing ruft
    /// Berechne mehrere tausend Mal je Sekunde auf.
    /// </summary>
    internal sealed class SolverZielZusatz
    {
        private sealed class LehrerTag
        {
            public List<int> Blöcke = new List<int>();    // zuerst Unterricht, dann reine Vber
            public int AbVber;                            // ab diesem Platz in Blöcke: nur Vber
            public int[] Slots = Array.Empty<int>();      // nach Stunde sortiert
            public bool FreierTagZählt;                   // Tag nicht komplett per ZWL (-3) gesperrt
            public int[] BandSlots = Array.Empty<int>();  // leer = kein zählbares Band an dem Tag
            public bool TagBelohnt;                       // nicht in „NichtFreieTage“
            public int FolgeLimit;                        // 0 = keine Strafe für diese Lehrkraft
            public int Tag;                               // Index des Wochentags
            public int[] NuHoStunden = Array.Empty<int>(); // Stunden 2–5; leer = Lehrkraft ohne Vber
            public int? StdFolge;                         // Grenze für die NuHo-Zählung
        }

        private readonly List<LehrerTag> _lehrerTage = new List<LehrerTag>();
        private readonly int _gewichtFrei, _strafeFolge, _strafeDoppel;
        private readonly List<ZeitSlot> _slots;

        // NuHos: Sollwert je Zeitslot, Strafe je fehlender NuHo und die
        // vorhandenen Zeitslots als Platz in einem Zählfeld (Tag × Stunden 2–5).
        private const int NuHoBreite = NuHoAnalyse.LetzterNuHoSlot - NuHoAnalyse.ErsterNuHoSlot + 1;
        private readonly int _nuHoSoll, _strafeNuHo, _anzahlTage;
        private readonly int[] _nuHoPlätze = Array.Empty<int>();

        // „Fächer-Doppelstd. nicht am selben Tag“: je Klasse die Gruppen der
        // gelisteten Fächer, dazu je Tag die möglichen Doppelstunden-Anfänge.
        private readonly List<List<DoppelGruppen.Gruppe>> _doppelKlassen = new List<List<DoppelGruppen.Gruppe>>();
        private readonly List<int[]> _doppelTage = new List<int[]>();

        // Bereitschaften in der 1. Stunde (PM); zählt selbst, siehe Bereitschaft.cs.
        private readonly BereitschaftsPlan _bereitschaft;

        /// <summary>false = keiner der fünf Posten ist in PM/StD aktiv.</summary>
        public bool Aktiv { get; }

        public SolverZielZusatz(List<UnterrichtsBlock> blocks, List<ZeitSlot> slots, StundenplanInput input)
        {
            _gewichtFrei = Math.Max(0, input.GewichtFreieTage);
            _strafeFolge = input.StrafeStdFolge;
            _strafeDoppel = input.StrafeDoppelSelberTag;
            _slots = slots;
            _nuHoSoll = input.NuHoSollwertProZeitslot;
            _strafeNuHo = input.StrafeZuWenigNuHo;
            bool nuHoImZiel = NuHoAnalyse.ImZiel(_nuHoSoll, _strafeNuHo, input.LehrerStammdaten);

            int B = blocks.Count, S = slots.Count;
            var tage = slots.Select(z => z.WTag).Distinct().ToList();
            var tagSlots = tage.Select(tag => Enumerable.Range(0, S)
                .Where(s => slots[s].WTag == tag)
                .OrderBy(s => slots[s].Stunde).ToArray()).ToList();

            _anzahlTage = tage.Count;
            var nuHoStundenJeTag = tagSlots.Select(t => t.Select(s => slots[s].Stunde)
                .Where(h => h >= NuHoAnalyse.ErsterNuHoSlot && h <= NuHoAnalyse.LetzterNuHoSlot)
                .Distinct().ToArray()).ToList();
            if (nuHoImZiel)
                _nuHoPlätze = nuHoStundenJeTag
                    .SelectMany((stunden, d) => stunden.Select(h => NuHoPlatz(d, h))).ToArray();

            var lehrerBlöcke = new Dictionary<string, List<int>>();
            for (int b = 0; b < B; b++)
                foreach (var name in blocks[b].Teile.Select(t => t.Lehrer).Distinct())
                {
                    if (!lehrerBlöcke.TryGetValue(name, out var liste))
                        lehrerBlöcke[name] = liste = new List<int>();
                    liste.Add(b);
                }

            foreach (var kv in lehrerBlöcke)
            {
                string name = kv.Key;
                bool Gesperrt(int s) =>
                    slots[s].LehrerWunsch != null &&
                    slots[s].LehrerWunsch.TryGetValue(name, out int lw) && lw == -3;

                // Vber-Stunden sind immer NuHos (Hohlstunden.cs): Unterricht nach vorn,
                // damit in Berechne der erste Treffer sagt, was in der Stunde liegt.
                var seine = kv.Value.OrderBy(b => Hohlstunden.NurVber(blocks[b], name) ? 1 : 0).ToList();
                int abVber = seine.Count(b => !Hohlstunden.NurVber(blocks[b], name));

                LehrerStammdaten? sd = null;
                input.LehrerStammdaten?.TryGetValue(name, out sd);
                // Eine harte Folge-Regel bestraft der Solver nicht zusätzlich.
                int limit = _strafeFolge != 0 && sd != null && !sd.FolgeHart && sd.StdFolge.HasValue
                    ? sd.StdFolge.Value : 0;

                int von = 0, bis = -1;
                if (input.ExtraFreieStunden != null && input.ExtraFreieStunden.ContainsKey(name) &&
                    input.FreieStundenBereich != null && input.FreieStundenBereich.TryGetValue(name, out var bereich))
                {
                    von = bereich.von;
                    bis = bereich.bis;
                }

                for (int d = 0; d < tage.Count; d++)
                {
                    var band = tagSlots[d].Where(s => slots[s].Stunde >= von && slots[s].Stunde <= bis).ToArray();
                    // Berührt das Band eine ZWL-Sperre, zählt der Tag nicht (wie im Solver).
                    if (band.Any(Gesperrt)) band = Array.Empty<int>();

                    _lehrerTage.Add(new LehrerTag
                    {
                        Blöcke = seine,
                        AbVber = abVber,
                        Slots = tagSlots[d],
                        FreierTagZählt = !tagSlots[d].All(Gesperrt),
                        BandSlots = band,
                        TagBelohnt = _gewichtFrei != 0 &&
                                     (input.NichtFreieTage == null || !input.NichtFreieTage.Contains(tage[d])),
                        FolgeLimit = limit,
                        Tag = d,
                        NuHoStunden = nuHoImZiel && sd != null && sd.VberWstd > 0
                            ? nuHoStundenJeTag[d] : Array.Empty<int>(),
                        StdFolge = sd?.StdFolge
                    });
                }
            }

            var gelistet = input.DoppelSelberTagFaecher;
            if (_strafeDoppel != 0 && gelistet != null && gelistet.Count > 0)
            {
                _doppelKlassen = DoppelGruppen.BaueGruppen(blocks).Gruppen
                    // Schreibweise exakt wie in der PM-Liste, so sucht auch der Solver.
                    .Where(g => gelistet.Any(f => string.Equals(f, g.Fach, StringComparison.Ordinal)))
                    .GroupBy(g => g.Klasse)
                    .Select(g => g.ToList())
                    .Where(g => g.Count >= 2)
                    .ToList();
                _doppelTage = tagSlots
                    .Select(t => t.Where(s => s + 1 < S &&
                                              slots[s + 1].WTag == slots[s].WTag &&
                                              slots[s].Stunde + 1 == slots[s + 1].Stunde).ToArray())
                    .ToList();
            }

            _bereitschaft = new BereitschaftsPlan(Bereitschaft.Aktuell, blocks, slots);

            Aktiv = _gewichtFrei != 0 || _lehrerTage.Any(t => t.FolgeLimit > 0) || _doppelKlassen.Count > 0 ||
                    nuHoImZiel || _bereitschaft.Aktiv;
        }

        private static int NuHoPlatz(int tag, int stunde) =>
            tag * NuHoBreite + stunde - NuHoAnalyse.ErsterNuHoSlot;

        /// <summary>Summe der fünf Posten: Belohnungen minus Strafen.</summary>
        public int Berechne(int[,] belegung)
        {
            if (!Aktiv) return 0;
            int wert = -_bereitschaft.Strafe(belegung);

            bool nuHoImZiel = _nuHoPlätze.Length > 0;
            var nuHos = nuHoImZiel ? new int[_anzahlTage * NuHoBreite] : Array.Empty<int>();

            foreach (var t in _lehrerTage)
            {
                if (!t.TagBelohnt && t.FolgeLimit == 0 && t.NuHoStunden.Length == 0) continue;

                bool tagFrei = true, bandFrei = t.BandSlots.Length > 0;
                int folge = 0;
                long belegteStunden = 0;   // Bit n = Unterricht oder Vber in Stunde n
                long vberStunden = 0;      // Bit n = in Stunde n nur Vber
                foreach (int s in t.Slots)
                {
                    int treffer = 0;
                    while (treffer < t.Blöcke.Count && belegung[t.Blöcke[treffer], s] != 1) treffer++;

                    if (treffer == t.Blöcke.Count) { folge = 0; continue; }
                    tagFrei = false;
                    belegteStunden |= 1L << _slots[s].Stunde;
                    if (treffer >= t.AbVber) vberStunden |= 1L << _slots[s].Stunde;
                    if (bandFrei && Array.IndexOf(t.BandSlots, s) >= 0) bandFrei = false;

                    // Der Solver zählt jedes Fenster aus Limit+1 belegten Stunden,
                    // eine um zwei Stunden zu lange Folge also zweimal.
                    folge++;
                    if (t.FolgeLimit > 0 && folge > t.FolgeLimit) wert -= _strafeFolge;
                }

                // Ein Tag zählt höchstens einmal: als freier Tag oder als freies Band.
                if (t.TagBelohnt && ((tagFrei && t.FreierTagZählt) || bandFrei)) wert += _gewichtFrei;

                foreach (int h in t.NuHoStunden)
                    if (NuHoAnalyse.IstNuHo(belegteStunden, h, t.StdFolge, vberStunden)) nuHos[NuHoPlatz(t.Tag, h)]++;
            }

            foreach (int platz in _nuHoPlätze)
                if (nuHos[platz] < _nuHoSoll) wert -= (_nuHoSoll - nuHos[platz]) * _strafeNuHo;

            foreach (var klasse in _doppelKlassen)
                foreach (var anfänge in _doppelTage)
                {
                    int mitDoppel = 0;
                    foreach (var g in klasse)
                        foreach (int s in anfänge)
                            if (DoppelGruppen.IstDoppel(g, belegung, s)) { mitDoppel++; break; }
                    if (mitDoppel > 1) wert -= (mitDoppel - 1) * _strafeDoppel;
                }

            return wert;
        }
    }
}
