using System;
using System.Collections.Generic;
using System.Linq;

namespace Stundenplan_V2
{
    /// <summary>
    /// Die drei Posten der Solver-Zielfunktion, die in PlanBewertung (angezeigte
    /// Qualität) fehlen: Belohnung freier Tage/Bänder, Strafe Std.-Folge und
    /// „Fächer-Doppelstd. nicht am selben Tag“ (LNS-2, 519). „Lösung verbessern“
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
            public List<int> Blöcke = new List<int>();
            public int[] Slots = Array.Empty<int>();      // nach Stunde sortiert
            public bool FreierTagZählt;                   // Tag nicht komplett per ZWL (-3) gesperrt
            public int[] BandSlots = Array.Empty<int>();  // leer = kein zählbares Band an dem Tag
            public bool TagBelohnt;                       // nicht in „NichtFreieTage“
            public int FolgeLimit;                        // 0 = keine Strafe für diese Lehrkraft
        }

        private readonly List<LehrerTag> _lehrerTage = new List<LehrerTag>();
        private readonly int _gewichtFrei, _strafeFolge, _strafeDoppel;

        // „Fächer-Doppelstd. nicht am selben Tag“: je Klasse die Gruppen der
        // gelisteten Fächer, dazu je Tag die möglichen Doppelstunden-Anfänge.
        private readonly List<List<DoppelGruppen.Gruppe>> _doppelKlassen = new List<List<DoppelGruppen.Gruppe>>();
        private readonly List<int[]> _doppelTage = new List<int[]>();

        /// <summary>false = keiner der drei Posten ist in PM/StD aktiv.</summary>
        public bool Aktiv { get; }

        public SolverZielZusatz(List<UnterrichtsBlock> blocks, List<ZeitSlot> slots, StundenplanInput input)
        {
            _gewichtFrei = Math.Max(0, input.GewichtFreieTage);
            _strafeFolge = input.StrafeStdFolge;
            _strafeDoppel = input.StrafeDoppelSelberTag;

            int B = blocks.Count, S = slots.Count;
            var tage = slots.Select(z => z.WTag).Distinct().ToList();
            var tagSlots = tage.Select(tag => Enumerable.Range(0, S)
                .Where(s => slots[s].WTag == tag)
                .OrderBy(s => slots[s].Stunde).ToArray()).ToList();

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
                        Blöcke = kv.Value,
                        Slots = tagSlots[d],
                        FreierTagZählt = !tagSlots[d].All(Gesperrt),
                        BandSlots = band,
                        TagBelohnt = _gewichtFrei != 0 &&
                                     (input.NichtFreieTage == null || !input.NichtFreieTage.Contains(tage[d])),
                        FolgeLimit = limit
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

            Aktiv = _gewichtFrei != 0 || _lehrerTage.Any(t => t.FolgeLimit > 0) || _doppelKlassen.Count > 0;
        }

        /// <summary>Summe der drei Posten: Belohnungen minus Strafen.</summary>
        public int Berechne(int[,] belegung)
        {
            if (!Aktiv) return 0;
            int wert = 0;

            foreach (var t in _lehrerTage)
            {
                if (!t.TagBelohnt && t.FolgeLimit == 0) continue;

                bool tagFrei = true, bandFrei = t.BandSlots.Length > 0;
                int folge = 0;
                foreach (int s in t.Slots)
                {
                    bool belegt = false;
                    foreach (int b in t.Blöcke)
                        if (belegung[b, s] == 1) { belegt = true; break; }

                    if (!belegt) { folge = 0; continue; }
                    tagFrei = false;
                    if (bandFrei && Array.IndexOf(t.BandSlots, s) >= 0) bandFrei = false;

                    // Der Solver zählt jedes Fenster aus Limit+1 belegten Stunden,
                    // eine um zwei Stunden zu lange Folge also zweimal.
                    folge++;
                    if (t.FolgeLimit > 0 && folge > t.FolgeLimit) wert -= _strafeFolge;
                }

                // Ein Tag zählt höchstens einmal: als freier Tag oder als freies Band.
                if (t.TagBelohnt && ((tagFrei && t.FreierTagZählt) || bandFrei)) wert += _gewichtFrei;
            }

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
