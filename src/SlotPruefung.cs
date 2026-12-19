using System;
using System.Collections.Generic;
using System.Linq;

namespace Stundenplan_V2
{
    /// <summary>
    /// Prüfung je UNr: Wie viele Zeitslots sind für die noch offenen (nicht
    /// fixierten) Stunden eines Unterrichts überhaupt erlaubt?
    ///
    /// Gezählt wird ohne Solver und nur mit Regeln, die für diesen Unterricht
    /// unabhängig vom übrigen (nicht fixierten) Plan gelten:
    ///   - ZWK-Sperren (-3) seiner Klassen, mit "Ausnahmen ZWK",
    ///   - ZWL-Sperren seiner Lehrkräfte (-3, bzw. -2 mit "Verbot -2"),
    ///   - Lehrer-/Klassenkollision mit FIXIERTEN Stunden anderer UNrn
    ///     (A/B-Woche, KKK und Klassengruppen wie in den Solver-Regeln).
    /// Das Ergebnis ist deshalb eine Obergrenze: "zu wenige Slots" ist immer
    /// eine echte Ursache für Unlösbarkeit, "genug Slots" noch keine Garantie.
    ///
    /// Dazu dieselbe Rechnung je Lehrkraft (PruefeLehrer): offene Stunden aller
    /// ihrer UNrn zusammen gegen ihre freien Slots.
    /// </summary>
    internal static class SlotPruefung
    {
        internal sealed class Ergebnis
        {
            public Ergebnis(UnterrichtsBlock block, int offeneStunden)
            {
                Block = block;
                OffeneStunden = offeneStunden;
            }

            public UnterrichtsBlock Block { get; }

            /// <summary>Wochenstunden, die nicht durch "Fix UNrn" festliegen.</summary>
            public int OffeneStunden { get; }

            /// <summary>Slot-Indizes, in denen eine offene Stunde liegen darf.</summary>
            public List<int> ErlaubteSlots { get; } = new List<int>();

            /// <summary>Anzahl geprüfter Slots (ohne die eigenen Fix-Slots).</summary>
            public int GeprüfteSlots { get; set; }

            // Wie viele der geprüften Slots fallen je Grund weg? Ein Slot kann
            // mehrere Gründe haben, die Zahlen überschneiden sich also.
            public int GesperrtZwk { get; set; }
            public int GesperrtZwl { get; set; }
            public int BelegtFix { get; set; }

            /// <summary>Klasse bzw. Lehrkraft -> Anzahl gesperrter Slots.</summary>
            public Dictionary<string, int> ZwkJeKlasse { get; } = new Dictionary<string, int>();
            public Dictionary<string, int> ZwlJeLehrer { get; } = new Dictionary<string, int>();

            /// <summary>
            /// Lehrkraft -> Anzahl Slots, die ALLEIN an ihrer ZWL-Sperre
            /// scheitern (sonst kein Hindernis).
            /// </summary>
            public Dictionary<string, int> NurZwlVon { get; } = new Dictionary<string, int>();

            /// <summary>Fixierte UNrn, die mindestens einen Slot belegen.</summary>
            public SortedSet<int> FixGegner { get; } = new SortedSet<int>();

            public bool ZuWenig => ErlaubteSlots.Count < OffeneStunden;
            public bool Knapp => !ZuWenig && ErlaubteSlots.Count <= OffeneStunden + 1;

            /// <summary>
            /// Reichen die Slots schon allein laut ZWK nicht? Dann hilft weder
            /// ein Lehrertausch noch eine geänderte Fixierung.
            /// </summary>
            public bool ZuWenigLautZwk => GeprüfteSlots - GesperrtZwk < OffeneStunden;
        }

        /// <summary>
        /// Prüft alle Unterrichte mit offenen Stunden. Vollständig fixierte
        /// UNrn kommen nicht vor.
        /// </summary>
        internal static List<Ergebnis> Pruefe(
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            KlassenGruppen gruppen,
            bool verbotMinus2Lehrer)
        {
            var ergebnisse = new List<Ergebnis>();
            if (blocks == null || slots == null) return ergebnisse;
            gruppen ??= KlassenGruppen.Leer;

            int B = blocks.Count;
            int S = slots.Count;

            var lehrerVon = blocks
                .Select(bl => new HashSet<string>(bl.Teile.Select(t => t.Lehrer)))
                .ToList();
            var atomeVon = blocks
                .Select(bl => new HashSet<string>(gruppen.AtomeDesBlocks(bl)))
                .ToList();

            // Slot -> Block-Indizes, die dort per "Fix UNrn" liegen.
            var fixBlöckeImSlot = new List<int>[S];
            for (int s = 0; s < S; s++)
            {
                var fixUNrn = new HashSet<int>(slots[s].FixUNrn);
                fixBlöckeImSlot[s] = fixUNrn.Count == 0
                    ? new List<int>()
                    : Enumerable.Range(0, B).Where(b => fixUNrn.Contains(blocks[b].UNr)).ToList();
            }

            for (int b = 0; b < B; b++)
            {
                int fixiert = Enumerable.Range(0, S).Count(s => fixBlöckeImSlot[s].Contains(b));
                int offen = blocks[b].Wst - fixiert;
                if (offen <= 0) continue;

                var erg = new Ergebnis(blocks[b], offen);
                for (int s = 0; s < S; s++)
                {
                    if (fixBlöckeImSlot[s].Contains(b)) continue;   // schon selbst belegt
                    erg.GeprüfteSlots++;

                    // ZWK (nur -3; Ausnahmen gelten für die ganze UNr)
                    var klassen = blocks[b].Teile
                        .SelectMany(t => t.Klassen)
                        .Distinct()
                        .Where(k => slots[s].KlassenWunsch.TryGetValue(k, out int kw) && kw == -3 &&
                                    !AusnahmenZwk.Aktuell.IstIgnoriert(blocks[b], k))
                        .ToList();
                    foreach (var k in klassen) Zähle(erg.ZwkJeKlasse, k);
                    if (klassen.Count > 0) erg.GesperrtZwk++;

                    // ZWL (-3 immer, -2 nur mit "Verbot -2")
                    var lehrer = lehrerVon[b]
                        .Where(l => l != null && slots[s].LehrerWunsch.TryGetValue(l, out int lw) &&
                                    (lw == -3 || (verbotMinus2Lehrer && lw == -2)))
                        .ToList();
                    foreach (var l in lehrer) Zähle(erg.ZwlJeLehrer, l);
                    if (lehrer.Count > 0) erg.GesperrtZwl++;

                    // Fixierte Stunden anderer UNrn
                    var gegner = fixBlöckeImSlot[s]
                        .Where(b2 => Kollidiert(blocks[b], lehrerVon[b], atomeVon[b],
                                                blocks[b2], lehrerVon[b2], atomeVon[b2]))
                        .ToList();
                    foreach (var b2 in gegner) erg.FixGegner.Add(blocks[b2].UNr);
                    if (gegner.Count > 0) erg.BelegtFix++;

                    if (klassen.Count == 0 && gegner.Count == 0)
                    {
                        if (lehrer.Count == 0) erg.ErlaubteSlots.Add(s);
                        else if (lehrer.Count == 1) Zähle(erg.NurZwlVon, lehrer[0]);
                    }
                }
                ergebnisse.Add(erg);
            }

            return ergebnisse;
        }

        internal sealed class LehrerErgebnis
        {
            public LehrerErgebnis(string lehrer, int offeneStunden, List<int> freieSlots, List<int> unrn)
            {
                Lehrer = lehrer;
                OffeneStunden = offeneStunden;
                FreieSlots = freieSlots;
                UNrn = unrn;
            }

            public string Lehrer { get; }
            public int OffeneStunden { get; }
            public List<int> FreieSlots { get; }

            /// <summary>UNrn mit offenen Stunden dieser Lehrkraft.</summary>
            public List<int> UNrn { get; }

            public bool ZuWenig => FreieSlots.Count < OffeneStunden;
            public bool Knapp => FreieSlots.Count == OffeneStunden;
        }

        /// <summary>
        /// Je Lehrkraft: passen alle offenen Stunden zusammen überhaupt in ihre
        /// freien Slots (ZWL, abzüglich eigener fixierter Stunden)? Gerechnet
        /// wird je Woche, weil sich A- und B-Stunden einen Slot teilen dürfen;
        /// geliefert wird die engere Woche. Nur Lehrkräfte, bei denen es nicht
        /// reicht oder genau aufgeht.
        /// </summary>
        internal static List<LehrerErgebnis> PruefeLehrer(
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            bool verbotMinus2Lehrer)
        {
            var ergebnisse = new List<LehrerErgebnis>();
            if (blocks == null || slots == null) return ergebnisse;

            var blöckeVon = new Dictionary<string, List<UnterrichtsBlock>>();
            foreach (var block in blocks)
                foreach (var l in block.Teile.Select(t => t.Lehrer)
                             .Where(l => !string.IsNullOrWhiteSpace(l)).Distinct())
                {
                    if (!blöckeVon.TryGetValue(l, out var liste))
                        blöckeVon[l] = liste = new List<UnterrichtsBlock>();
                    liste.Add(block);
                }

            foreach (var kv in blöckeVon)
            {
                LehrerErgebnis engste = null;
                foreach (string andereWoche in new[] { "B", "A" })   // Woche A, dann Woche B
                {
                    var inDieserWoche = kv.Value
                        .Where(bl => (bl.WochenGruppe ?? "").Trim() != andereWoche)
                        .ToList();

                    int offen = 0;
                    var unrn = new List<int>();
                    foreach (var bl in inDieserWoche)
                    {
                        int rest = bl.Wst - slots.Count(s => s.FixUNrn.Contains(bl.UNr));
                        if (rest <= 0) continue;
                        offen += rest;
                        unrn.Add(bl.UNr);
                    }
                    if (offen == 0) continue;

                    var frei = Enumerable.Range(0, slots.Count)
                        .Where(s => !(slots[s].LehrerWunsch.TryGetValue(kv.Key, out int lw) &&
                                      (lw == -3 || (verbotMinus2Lehrer && lw == -2))) &&
                                    !inDieserWoche.Any(bl => slots[s].FixUNrn.Contains(bl.UNr)))
                        .ToList();

                    if (engste == null || frei.Count - offen < engste.FreieSlots.Count - engste.OffeneStunden)
                        engste = new LehrerErgebnis(kv.Key, offen, frei,
                                                    unrn.Distinct().OrderBy(u => u).ToList());
                }
                if (engste != null && (engste.ZuWenig || engste.Knapp)) ergebnisse.Add(engste);
            }

            return ergebnisse.OrderBy(e => e.Lehrer, StringComparer.Ordinal).ToList();
        }

        // Dürfen zwei Unterrichte NICHT im selben Slot liegen? Gleiche Regeln wie
        // Lehrerregel (StundenplanEngine) und ClassConstraint: A-/B-Woche
        // kollidieren nie; gleiches nicht-leeres KKK hebt nur die Klassen-
        // kollision auf, nicht die Lehrerkollision.
        private static bool Kollidiert(
            UnterrichtsBlock a, HashSet<string> lehrerA, HashSet<string> atomeA,
            UnterrichtsBlock c, HashSet<string> lehrerC, HashSet<string> atomeC)
        {
            string wgA = (a.WochenGruppe ?? "").Trim();
            string wgC = (c.WochenGruppe ?? "").Trim();
            if ((wgA == "A" && wgC == "B") || (wgA == "B" && wgC == "A")) return false;

            if (lehrerA.Overlaps(lehrerC)) return true;

            string kkkA = (a.KKK ?? "").Trim();
            string kkkC = (c.KKK ?? "").Trim();
            if (kkkA.Length > 0 && kkkA == kkkC) return false;
            return atomeA.Overlaps(atomeC);
        }

        private static void Zähle(Dictionary<string, int> zähler, string schlüssel) =>
            zähler[schlüssel] = (zähler.TryGetValue(schlüssel, out int n) ? n : 0) + 1;

        // ---------------------------------------------------------------
        // Texte fürs Log
        // ---------------------------------------------------------------

        /// <summary>"UNr 1 (D, L1/L2/L3 + 4 weitere)"</summary>
        internal static string Bezeichnung(UnterrichtsBlock block)
        {
            string fächer = Kurzliste(block.Teile.Select(t => t.Fach), "/", 3);
            string lehrer = Kurzliste(block.Teile.Select(t => t.Lehrer), "/", 3);
            string inhalt = string.Join(", ", new[] { fächer, lehrer }.Where(t => t.Length > 0));
            return inhalt.Length > 0 ? $"UNr {block.UNr} ({inhalt})" : $"UNr {block.UNr}";
        }

        /// <summary>"Fr 2, Fr 3"</summary>
        internal static string SlotListe(IEnumerable<int> slotIndizes, List<ZeitSlot> slots) =>
            string.Join(", ", slotIndizes.Select(s => $"{slots[s].WTag} {slots[s].Stunde}"));

        /// <summary>"0 erlaubte Slots für 1 offene Stunde"</summary>
        internal static string Anzahltext(Ergebnis e) =>
            $"{e.ErlaubteSlots.Count} erlaubte{(e.ErlaubteSlots.Count == 1 ? "r Slot" : " Slots")} für " +
            $"{e.OffeneStunden} offene Stunde{(e.OffeneStunden == 1 ? "" : "n")}";

        /// <summary>
        /// "Ohne die ZWL-Sperren von L1 wären es 12 Slots." – nur, wenn die
        /// Sperren EINER Lehrkraft allein Slots kosten; sonst leer.
        /// </summary>
        internal static string ZwlHinweis(Ergebnis e)
        {
            if (e.NurZwlVon.Count == 0) return "";
            var engste = e.NurZwlVon
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .First();
            return $"Ohne die ZWL-Sperren von {engste.Key} wären es {e.ErlaubteSlots.Count + engste.Value} Slots.";
        }

        /// <summary>"L1: 3 offene Stunden (UNr 1, 2, 3), aber nur 2 freie Slots (Di 1, Mi 1)"</summary>
        internal static string Lehrertext(LehrerErgebnis e, List<ZeitSlot> slots)
        {
            string wo = e.FreieSlots.Count == 0 ? ""
                : e.FreieSlots.Count <= 8 ? $" ({SlotListe(e.FreieSlots, slots)})"
                : "";
            return $"{e.Lehrer}: {e.OffeneStunden} offene Stunde{(e.OffeneStunden == 1 ? "" : "n")} " +
                   $"(UNr {Kurzliste(e.UNrn.Select(u => u.ToString()), ", ", 8)}), " +
                   $"{(e.ZuWenig ? "aber nur" : "genau")} {e.FreieSlots.Count} freie{(e.FreieSlots.Count == 1 ? "r Slot" : " Slots")}{wo}";
        }

        /// <summary>Aufschlüsselung, warum die übrigen Slots wegfallen.</summary>
        internal static List<string> Gründe(Ergebnis e)
        {
            var teile = new List<string>();
            if (e.GesperrtZwk > 0)
                teile.Add($"ZWK sperrt {e.GesperrtZwk} ({JeName(e.ZwkJeKlasse)})");
            if (e.GesperrtZwl > 0)
                teile.Add($"ZWL sperrt {e.GesperrtZwl} ({JeName(e.ZwlJeLehrer)})");
            if (e.BelegtFix > 0)
                teile.Add($"fixierte Stunden belegen {e.BelegtFix} " +
                          $"(UNr {Kurzliste(e.FixGegner.Select(u => u.ToString()), ", ", 8)})");

            var zeilen = new List<string>();
            if (teile.Count > 0)
                zeilen.Add($"Von {e.GeprüfteSlots} Slots: {string.Join("; ", teile)} – Überschneidungen möglich.");
            if (e.ZuWenigLautZwk)
                zeilen.Add("Schon das Blatt „ZWK“ lässt zu wenige Slots. Abhilfe: Zeitwünsche dort ändern oder im " +
                           "Blatt „Ausnahmen ZWK“ das Fach „" +
                           Kurzliste(e.Block.Teile.Select(t => t.Fach), "“ bzw. „", 3) +
                           "“ mit den betroffenen Klassen eintragen.");
            return zeilen;
        }

        // "05A 23, 05B 12" – die größten Posten zuerst, höchstens sechs.
        private static string JeName(Dictionary<string, int> zähler)
        {
            var sortiert = zähler
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => $"{kv.Key} {kv.Value}");
            return Kurzliste(sortiert, ", ", 6);
        }

        private static string Kurzliste(IEnumerable<string> werte, string trenner, int höchstens)
        {
            var liste = werte
                .Where(w => !string.IsNullOrWhiteSpace(w))
                .Select(w => w.Trim())
                .Distinct()
                .ToList();
            if (liste.Count <= höchstens) return string.Join(trenner, liste);
            return string.Join(trenner, liste.Take(höchstens)) + $" + {liste.Count - höchstens} weitere";
        }
    }
}
