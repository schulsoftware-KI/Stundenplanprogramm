using Google.OrTools.Sat;
using System.Collections.Generic;
using System.Linq;

namespace Stundenplan_V2
{
    public static class RoomConstraint
    {
        // =====================================================
        // FACHRAUM-LIMIT (Wochengruppe-aware)
        // Pro Slot maximal `limit` Blöcke einer FachGruppe.
        // Aber: A-Woche- und B-Woche-Blöcke kollidieren nicht,
        // d.h. sie können denselben Raum nutzen. Implementiert über
        // zwei separate Constraints (A-Woche+keine, B-Woche+keine).
        // =====================================================
        public static void Add(
            CpModel model,
            BoolVar[,] x,
            List<UnterrichtsBlock> blocks,
            Dictionary<string, int> fachraumLimit,
            int S,
            // Fix-Relax (optional): fixSlot[b,s] == true, wenn Block b per
            // FixUNrn in Slot s vorgegeben ist. null => Standardverhalten
            // (unveraendert). Ist gesetzt, wird der von den Fixierungen
            // belegte Raumbedarf als KONSTANTE behandelt und vom Limit
            // abgezogen; nur die freien Bloecke werden noch gebunden
            // (Rest-Kapazitaet, min. 0). So wird eine von Fixierungen
            // verursachte Raumueberbelegung toleriert, ohne dass ein
            // freier Block zusaetzlich denselben Raum belegt.
            bool[,] fixSlot = null,
            // Teilplan mit Fix-Relax: true => eine fixierte UNr kann wegfallen.
            // Dann zählt ihr Raumbedarf nur, wenn sie wirklich verplant ist;
            // fällt sie weg, dürfen andere Blöcke den Raum benutzen.
            bool fixKannWegfallen = false,
            // Abweichendes Limit je (Fachgruppe, Slot, Woche A?) – genutzt von
            // "14. Loesung verbessern", das eine Ueberbelegung des Ausgangsplans
            // an genau dieser Stelle duldet. null => fachraumLimit (unveraendert).
            System.Func<string, int, bool, int> limitFür = null)
        {
            for (int s = 0; s < S; s++)
            {
                foreach (var fg in fachraumLimit)
                {
                    // bedarf = Anzahl Teile dieser Fachgruppe im Block (>=1).
                    // Der Block geht mit GEWICHT bedarf in die Summe ein, damit
                    // z.B. zwei Sportunterrichte unter einer UNr zwei Raeume
                    // belegen (siehe UnterrichtsBlock.FachraumBedarf).
                    var fgBlocks = blocks
                        .Select((b, i) => new { b, i, bedarf = b.FachraumBedarf(fg.Key) })
                        .Where(xb => xb.bedarf > 0)
                        .ToList();

                    // Fix-Relax: fixierten Bedarf (Konstante) je Wochenzweig
                    // abziehen. Ohne fixSlot ist fixSlot[..] nie gesetzt, also
                    // fixConst = 0 und freie Terme = alle Terme -> bitgleich zu
                    // frueher.
                    bool IstFix(int i) => fixSlot != null && fixSlot[i, s];

                    // Nur mit fixKannWegfallen: Fixierte und freie Blöcke teilen
                    // sich das Limit nach ihrer tatsächlichen Belegung. Passen
                    // schon die Fixierungen allein nicht hinein, gilt: Entweder
                    // bleibt alles im Limit (weil genug Fixierungen wegfallen),
                    // oder es kommt kein freier Block dazu.
                    void BindeMitWegfall(List<(int i, int bedarf)> gruppe, int limit, int fixBedarf, string woche)
                    {
                        var frei = gruppe.Where(g => !IstFix(g.i))
                            .Select(g => LinearExpr.Term(x[g.i, s], g.bedarf)).ToList();
                        if (frei.Count == 0) return;
                        var alle = gruppe.Select(g => LinearExpr.Term(x[g.i, s], g.bedarf)).ToList();

                        if (fixBedarf <= limit)
                        {
                            model.Add(LinearExpr.Sum(alle) <= limit);
                            return;
                        }
                        var ueberbelegt = model.NewBoolVar($"raum_ueber_{fg.Key}_{s}_{woche}");
                        model.Add(LinearExpr.Sum(alle) <= limit).OnlyEnforceIf(ueberbelegt.Not());
                        model.Add(LinearExpr.Sum(frei) == 0).OnlyEnforceIf(ueberbelegt);
                    }

                    // A-Woche-Constraint: A-Wochen-Blöcke + Blöcke ohne Wochengruppe
                    var aBlocks = fgBlocks.Where(xb => (xb.b.WochenGruppe ?? "") != "B").ToList();
                    int aFixConst = aBlocks.Where(xb => IstFix(xb.i)).Sum(xb => xb.bedarf);
                    var aTerms = aBlocks
                        .Where(xb => !IstFix(xb.i))
                        .Select(xb => LinearExpr.Term(x[xb.i, s], xb.bedarf))
                        .ToList();
                    int aLimit = limitFür != null ? limitFür(fg.Key, s, true) : fg.Value;
                    if (fixKannWegfallen && aFixConst > 0)
                        BindeMitWegfall(aBlocks.Select(xb => (xb.i, xb.bedarf)).ToList(), aLimit, aFixConst, "A");
                    else if (aTerms.Count > 0)
                        model.Add(LinearExpr.Sum(aTerms) <= System.Math.Max(0, aLimit - aFixConst));

                    // B-Woche-Constraint: B-Wochen-Blöcke + Blöcke ohne Wochengruppe
                    var bBlocks = fgBlocks.Where(xb => (xb.b.WochenGruppe ?? "") != "A").ToList();
                    int bFixConst = bBlocks.Where(xb => IstFix(xb.i)).Sum(xb => xb.bedarf);
                    var bTerms = bBlocks
                        .Where(xb => !IstFix(xb.i))
                        .Select(xb => LinearExpr.Term(x[xb.i, s], xb.bedarf))
                        .ToList();
                    int bLimit = limitFür != null ? limitFür(fg.Key, s, false) : fg.Value;
                    if (fixKannWegfallen && bFixConst > 0)
                        BindeMitWegfall(bBlocks.Select(xb => (xb.i, xb.bedarf)).ToList(), bLimit, bFixConst, "B");
                    else if (bTerms.Count > 0)
                        model.Add(LinearExpr.Sum(bTerms) <= System.Math.Max(0, bLimit - bFixConst));
                }
            }
        }
    }
}