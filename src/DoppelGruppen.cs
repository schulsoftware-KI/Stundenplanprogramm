using Google.OrTools.Sat;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Stundenplan_V2
{
    // =====================================================================
    // DOPPELSTUNDEN-GRUPPEN  (Klasse + Fach, UNr-übergreifend)
    // ---------------------------------------------------------------------
    // Bisher galt eine Doppelstunde nur innerhalb EINER UNr (d[b,s]: derselbe
    // Block b in zwei benachbarten Slots). Zwei benachbarte Stunden desselben
    // Fachs in derselben Klasse, die aus ZWEI verschiedenen UNrn stammen,
    // wurden nicht als Doppelstunde erkannt.
    //
    // Diese Klasse definiert die Doppelstunde als Eigenschaft der Gruppe
    // (Klasse, Fach) und ist die EINZIGE Quelle dieser Gruppierung. Solver
    // (CP-Variablen) UND belegungsbasierte Auswertung (Bewertung, Validator,
    // Diagnose) leiten sich daraus ab, damit alle exakt dieselbe Regel zählen.
    //
    // KORREKTHEIT gegenüber A/B-Wochen und KKK:
    //  * A/B-Wochen: Ein "A"-Block und ein "B"-Block finden nie in derselben
    //    Woche statt und dürfen daher NIE gemeinsam eine Doppelstunde bilden.
    //    Deshalb wird pro Gruppe in zwei Spuren gerechnet:
    //        Spur A = Mitglieder mit WochenGruppe != "B"  (also "A" oder "")
    //        Spur B = Mitglieder mit WochenGruppe != "A"  (also "B" oder "")
    //    Eine Doppelstunde liegt vor, wenn Spur A ODER Spur B beide Slots
    //    belegt. Ein A-Slot gefolgt von einem B-Slot erfüllt keine der beiden
    //    Spuren -> keine Scheindoppelstunde. Hat die Gruppe keine A/B-Trennung
    //    (Normalfall), sind beide Spuren identisch und liefern genau eine
    //    Doppelstunde (kein Doppelzählen).
    //  * KKK: Belegt "Spur belegt Slot s" wird als OR über die Mitglieder
    //    gebildet. Zwei KKK-parallele Mitglieder im SELBEN Slot zählen damit
    //    als EINE belegte Stunde, nicht als zwei.
    //
    // AGGREGATION der Dopp.Std.-Vorgaben (Vorgabe: größter Spielraum):
    //    MaxDoppel = max über die Mitglieder, mindestens aber so viele, wie die
    //                Mitglieder zusammen an eigenen Doppelstunden brauchen
    //    MinDoppel = min über die Mitglieder   (geringste Zwangsvorgabe)
    //    (E)-Erlaubnis (Doppel über große Pause) = OR über die Mitglieder.
    // Für eine Gruppe aus genau einem Block reproduzieren diese Aggregate
    // exakt das bisherige Pro-Block-Verhalten.
    //
    // MINIMUM JE UNr: Das Gruppen-Minimum allein genügt nicht, wenn sich mehrere
    // UNrn Klasse und Fach teilen. Beispiel: UNr 1 mit 2 Wst „1-1“ und UNr 2 mit
    // 1 Wst „-“ ergeben das Gruppen-Minimum 0 – UNr 1 dürfte zerrissen werden.
    // Deshalb muss zusätzlich JEDE UNr ihr Minimum aus EIGENEN Stunden erfüllen
    // (EigenMinimum, siehe dort).
    // =====================================================================
    public sealed class DoppelGruppen
    {
        public sealed class Gruppe
        {
            public string Klasse;
            public string Fach;

            // Alle beitragenden Block-Indizes (dedupliziert).
            public List<int> Mitglieder = new();

            // Spur A = wg != "B"  (A + jede Woche);  Spur B = wg != "A" (B + jede Woche).
            public List<int> SpurA = new();
            public List<int> SpurB = new();

            // true, sobald irgendein Mitglied echt "A" oder "B" ist -> zwei Spuren nötig.
            public bool HatABTrennung;

            public int MinDoppel;   // min über Mitglieder (geringste Zwangsvorgabe)
            public int MaxDoppel;   // max über Mitglieder, mindestens Summe ihrer eigenen Minima
            public bool DoppelÜberPauseErlaubt; // OR über Mitglieder

            // CP-Doppelstundenvariable je benachbartem Slot-Paar (s, s+1).
            // D[s] != null nur für gültige, gleichtägige, aufeinanderfolgende
            // Paare. D[s] == 1  gdw.  Spur A ODER Spur B beide Slots belegt.
            // Wird nur von Baue() (CP-Pfad) gesetzt; im reinen belegungs-
            // basierten Pfad bleibt D null und man nutzt IstDoppel(...).
            public BoolVar[] D;
        }

        public List<Gruppe> Gruppen { get; } = new();

        // Hinweise, wenn eine MinDoppel-Forderung gekappt wurde, weil die Gruppe
        // physisch keine Doppelstunde bilden kann (s. BaueGruppen). Der Aufrufer
        // kann sie protokollieren; leer = nichts gekappt.
        public List<string> Warnungen { get; } = new();

        /// <summary>
        /// Je Block: so viele Doppelstunden müssen aus EIGENEN Stunden entstehen
        /// (Dopp.Std.-Minimum, höchstens halb so viele wie Wochenstunden).
        /// 0 = keine Vorgabe. Teile, deren Fach in „Fächer beliebig oft am Tag“
        /// steht, fordern nichts.
        /// </summary>
        public int[] EigenMinimum { get; private set; } = Array.Empty<int>();

        // Ist der Block das einzige Mitglied einer Gruppe, deren Min/Max gilt?
        // Dann fordert schon das Gruppen-Minimum seine eigenen Doppelstunden.
        private bool[] _alleinInGruppe = Array.Empty<bool>();

        /// <summary>
        /// Braucht der Block die zusätzliche Regel „eigene Doppelstunden“? Nur,
        /// wenn er sich Klasse und Fach mit anderen UNrn teilt. EINZIGE Definition
        /// für Solver, Prüfung, „Lösung verbessern“ und Ursachensuche.
        /// </summary>
        public bool EigenNötig(int b) => EigenMinimum[b] > 0 && !_alleinInGruppe[b];

        // Schnellzugriff (Klasse, Fach) -> Gruppe.
        private readonly Dictionary<(string klasse, string fach), Gruppe> _map =
            new(new KlasseFachComparer());

        public Gruppe Finde(string klasse, string fach) =>
            _map.TryGetValue((klasse ?? "", fach ?? ""), out var g) ? g : null;

        // -----------------------------------------------------------------
        // Reine Gruppenbildung (ohne CP-Variablen). Basis für BEIDE Pfade.
        // Iteriert exakt wie fachKlasseMap: Block -> Teile -> Klassen.
        // -----------------------------------------------------------------
        public static DoppelGruppen BaueGruppen(List<UnterrichtsBlock> blocks)
        {
            var result = new DoppelGruppen
            {
                EigenMinimum = blocks.Select(EigenesMinimum).ToArray(),
                _alleinInGruppe = new bool[blocks.Count]
            };

            // (Klasse, Fach) -> Menge der Block-Indizes
            var map = new Dictionary<(string, string), HashSet<int>>(new KlasseFachComparer());
            for (int b = 0; b < blocks.Count; b++)
                foreach (var t in blocks[b].Teile)
                    foreach (var k in t.Klassen)
                    {
                        var key = (k ?? "", t.Fach ?? "");
                        if (!map.TryGetValue(key, out var set))
                            map[key] = set = new HashSet<int>();
                        set.Add(b);
                    }

            foreach (var kv in map)
            {
                var mitglieder = kv.Value.OrderBy(b => b).ToList();

                string Wg(int b) => (blocks[b].WochenGruppe ?? "").Trim().ToUpperInvariant();
                // Pro-Block-Kennzahl EXAKT wie im bisherigen Modell:
                //   blocks[b].Teile.Max(t => t.MinDoppel/MaxDoppel)
                int MinB(int b) => blocks[b].Teile.Count > 0 ? blocks[b].Teile.Max(t => t.MinDoppel) : 0;
                int MaxB(int b) => blocks[b].Teile.Count > 0 ? blocks[b].Teile.Max(t => t.MaxDoppel) : 0;

                // Kann diese (Klasse, Fach)-Gruppe physisch überhaupt eine
                // Doppelstunde bilden? Dafür muss ihr Track zwei
                // aufeinanderfolgende Slots belegen können. KKK-parallele
                // Mitglieder (gleiches nicht-leeres KKK, getrimmt/case-insensitiv
                // wie die Klassenregel) belegen denselben Slot und zählen daher
                // nur mit max(Wst); eigenständige Mitglieder (leeres KKK) sind
                // additiv. Reicht die so bestimmte Slot-Kapazität nicht für zwei
                // aufeinanderfolgende Stunden (< 2), ist eine Doppelstunde
                // unmöglich — z. B. eine reine Einzelstunde oder ein KKK-
                // paralleles Band aus lauter Einzelstunden. Dann darf MinDoppel
                // die Gruppe NICHT zu einer nie erfüllbaren Doppelstunde zwingen
                // und wird auf 0 gekappt.
                //
                // WICHTIG — nur SENKEN, nie erhöhen: Der Wert wird ausschließlich
                // von min(Mitglieder) auf 0 reduziert, wenn keine Doppelstunde
                // möglich ist. Gruppen, die eine Doppelstunde bilden KÖNNEN,
                // behalten exakt das bisherige min(Mitglieder) — es wird also
                // keine bislang (durch einen Min-0-Partnerblock) relaxierte
                // Doppelstunde neu scharf geschaltet.
                int kkkKapazitaet;
                {
                    var kkkMax = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    int einzeln = 0;
                    foreach (var b in mitglieder)
                    {
                        string kkk = (blocks[b].KKK ?? "").Trim();
                        int w = blocks[b].Wst;
                        if (kkk.Length > 0)
                            kkkMax[kkk] = Math.Max(kkkMax.TryGetValue(kkk, out var cur) ? cur : 0, w);
                        else
                            einzeln += w;
                    }
                    kkkKapazitaet = einzeln + kkkMax.Values.Sum();
                }
                bool kannDoppel = kkkKapazitaet >= 2;

                int altMin = mitglieder.Min(MinB);
                int minDoppel = kannDoppel ? altMin : 0;
                if (!kannDoppel && altMin > 0)
                    result.Warnungen.Add(
                        $"Fach {kv.Key.Item2} / Klasse {kv.Key.Item1}: Dopp.Std.-Mindestforderung " +
                        $"{altMin} ignoriert – die Gruppe kann physisch keine Doppelstunde bilden " +
                        $"(Slot-Kapazität {kkkKapazitaet}: Einzelstunde bzw. KKK-paralleles Band). " +
                        $"MinDoppel auf 0 gesetzt.");

                var g = new Gruppe
                {
                    Klasse = kv.Key.Item1,
                    Fach = kv.Key.Item2,
                    Mitglieder = mitglieder,
                    SpurA = mitglieder.Where(b => Wg(b) != "B").ToList(),
                    SpurB = mitglieder.Where(b => Wg(b) != "A").ToList(),
                    HatABTrennung = mitglieder.Any(b => Wg(b) == "A" || Wg(b) == "B"),
                    // größter Spielraum: max(Max), bei mehreren UNrn mindestens
                    // die Summe ihrer eigenen Minima (sonst verböte das Maximum,
                    // was das Minimum je UNr verlangt). Min = min(Mitglieder), auf
                    // 0 gekappt, wenn keine Doppelstunde möglich ist (s. o.).
                    MaxDoppel = mitglieder.Count == 1
                        ? mitglieder.Max(MaxB)
                        : Math.Max(mitglieder.Max(MaxB), mitglieder.Sum(b => result.EigenMinimum[b])),
                    MinDoppel = minDoppel,
                    DoppelÜberPauseErlaubt = mitglieder.Any(b => blocks[b].DoppelÜberPauseErlaubt),
                };

                if (mitglieder.Count == 1 && !IstGelistet(g.Fach))
                    result._alleinInGruppe[mitglieder[0]] = true;

                result.Gruppen.Add(g);
                result._map[(g.Klasse, g.Fach)] = g;
            }

            return result;
        }

        // -----------------------------------------------------------------
        // Eigene Doppelstunden einer UNr
        // -----------------------------------------------------------------

        private static bool IstGelistet(string fach) =>
            fach != null && PlanValidator.BeliebigOftFaecher != null &&
            PlanValidator.BeliebigOftFaecher.Contains(fach);

        private static int EigenesMinimum(UnterrichtsBlock block)
        {
            var teile = block.Teile.Where(t => !IstGelistet(t.Fach)).ToList();
            return teile.Count == 0 ? 0 : Math.Min(teile.Max(t => t.MinDoppel), block.Wst / 2);
        }

        // Liegen s und s+1 am selben Tag direkt hintereinander?
        private static bool Folgt(List<ZeitSlot> slots, int s) =>
            s >= 0 && s + 1 < slots.Count &&
            slots[s].WTag == slots[s + 1].WTag &&
            slots[s].Stunde + 1 == slots[s + 1].Stunde;

        /// <summary>
        /// Zählt die Doppelstunden, die ein Unterricht allein bildet.
        /// belegt(s) = liegt er in Slot s?
        /// </summary>
        public static int ZähleEigene(List<ZeitSlot> slots, Func<int, bool> belegt)
        {
            int n = 0;
            for (int s = 0; s < slots.Count - 1; s++)
                if (Folgt(slots, s) && belegt(s) && belegt(s + 1)) n++;
            return n;
        }

        /// <summary>
        /// Solver-Regel: Block b bildet mindestens 'minimum' Doppelstunden aus
        /// eigenen Stunden. Mit 'nurWenn' (Teilplan) nur, wenn die UNr verplant ist.
        /// </summary>
        public static void FordereEigene(
            CpModel model, BoolVar[,] x, List<ZeitSlot> slots,
            int b, int minimum, BoolVar nurWenn = null)
        {
            if (minimum <= 0) return;

            // paar = 1 nur, wenn beide Stunden liegen. Die Gegenrichtung braucht
            // es nicht, weil nur eine Untergrenze gefordert wird.
            var paare = new List<BoolVar>();
            for (int s = 0; s < slots.Count - 1; s++)
            {
                if (!Folgt(slots, s)) continue;
                var paar = model.NewBoolVar($"dEigen_{b}_{s}");
                model.Add(paar <= x[b, s]);
                model.Add(paar <= x[b, s + 1]);
                paare.Add(paar);
            }
            if (paare.Count == 0) return;

            if (nurWenn is null)
                model.Add(LinearExpr.Sum(paare) >= minimum);
            else
                model.Add(LinearExpr.Sum(paare) >= nurWenn * minimum);
        }

        /// <summary>
        /// Fix-Relax: Wie viele der geforderten eigenen Doppelstunden sind mit den
        /// Fixierungen höchstens noch möglich? Gerechnet wird je Tag mit höchstens
        /// zwei Stunden (Tagesregel).
        /// </summary>
        /// <param name="fix">fixierte Slots des Unterrichts</param>
        /// <param name="erlaubt">Slots, in denen eine offene Stunde liegen darf</param>
        /// <param name="paarVerboten">Doppelstunde (s, s+1) verboten (große Pause, spät)?</param>
        public static int ErreichbaresMinimum(
            int gefordert, int wst, List<ZeitSlot> slots,
            HashSet<int> fix, HashSet<int> erlaubt, Func<int, bool> paarVerboten)
        {
            int vorhanden = ZähleEigene(slots, fix.Contains);
            int mitEinerStunde = 0;    // Tage: fixierte Stunde lässt sich ergänzen
            int mitZweiStunden = 0;    // Tage: ganze Doppelstunde passt noch hinein

            foreach (var tag in Enumerable.Range(0, slots.Count).GroupBy(s => slots[s].WTag))
            {
                int fixiert = tag.Count(s => fix.Contains(s));
                bool ergänzbar = false, frei = false;
                foreach (int s in tag)
                {
                    if (!Folgt(slots, s) || paarVerboten(s)) continue;
                    bool links = fix.Contains(s), rechts = fix.Contains(s + 1);
                    if (links && rechts) continue;
                    if (links) ergänzbar |= erlaubt.Contains(s + 1);
                    else if (rechts) ergänzbar |= erlaubt.Contains(s);
                    else frei |= erlaubt.Contains(s) && erlaubt.Contains(s + 1);
                }
                if (fixiert == 1 && ergänzbar) mitEinerStunde++;
                else if (fixiert == 0 && frei) mitZweiStunden++;
            }

            int offen = Math.Max(0, wst - fix.Count);
            int ergänzt = Math.Min(offen, mitEinerStunde);
            int möglich = vorhanden + ergänzt + Math.Min(mitZweiStunden, (offen - ergänzt) / 2);
            return Math.Min(gefordert, möglich);
        }

        // -----------------------------------------------------------------
        // CP-Pfad: baut zusätzlich die Doppelstundenvariablen D[s] pro Gruppe.
        // 'x[b,s]' = Belegungsvariable Block b in Slot s.
        // -----------------------------------------------------------------
        public static DoppelGruppen Baue(
            CpModel model, BoolVar[,] x,
            List<UnterrichtsBlock> blocks, List<ZeitSlot> slots)
        {
            var dg = BaueGruppen(blocks);
            int S = slots.Count;
            int gi = 0;

            foreach (var g in dg.Gruppen)
            {
                gi++;
                g.D = new BoolVar[S];

                // occ[s] = 1 gdw. mind. ein Mitglied der Spur in Slot s liegt (exaktes OR).
                // Rückgabe null, wenn die Spur leer ist (dann occ konstant 0).
                BoolVar BaueOcc(List<int> spur, int s, string name)
                {
                    if (spur.Count == 0) return null;
                    if (spur.Count == 1) return null; // Sonderfall: occ == x[spur[0], s] -> direkt verwenden
                    var occ = model.NewBoolVar(name);
                    foreach (var b in spur) model.Add(occ >= x[b, s]);
                    model.Add(occ <= LinearExpr.Sum(spur.Select(b => x[b, s])));
                    return occ;
                }

                // Liefert den Ausdruck "Spur belegt Slot s" als (BoolVar occ | einzelnes x).
                // occOut ist die Variable, die im AND benutzt wird; leer -> null.
                BoolVar OccVar(List<int> spur, int s, string name)
                {
                    if (spur.Count == 0) return null;
                    if (spur.Count == 1) return x[spur[0], s];
                    return BaueOcc(spur, s, name);
                }

                // "beide Slots belegt" für eine Spur -> BoolVar (null, wenn Spur leer).
                BoolVar BaueBoth(List<int> spur, int s, string name)
                {
                    var o1 = OccVar(spur, s, $"{name}_o{s}");
                    var o2 = OccVar(spur, s + 1, $"{name}_o{s + 1}");
                    if (o1 is null || o2 is null) return null;
                    var both = model.NewBoolVar($"{name}_both{s}");
                    model.Add(o1 == 1).OnlyEnforceIf(both);
                    model.Add(o2 == 1).OnlyEnforceIf(both);
                    model.Add(o1 + o2 - both <= 1);
                    return both;
                }

                for (int s = 0; s < S - 1; s++)
                {
                    if (slots[s].WTag != slots[s + 1].WTag) continue;
                    if (slots[s].Stunde + 1 != slots[s + 1].Stunde) continue;

                    string bas = $"dG_{gi}";
                    if (!g.HatABTrennung)
                    {
                        // Eine Spur genügt (Spur A == Spur B). dG == both der Spur A.
                        var both = BaueBoth(g.SpurA, s, $"{bas}");
                        g.D[s] = both; // kann null sein, wenn Spur leer (dann existiert die Gruppe hier nicht)
                    }
                    else
                    {
                        var aBoth = BaueBoth(g.SpurA, s, $"{bas}_A");
                        var bBoth = BaueBoth(g.SpurB, s, $"{bas}_B");

                        if (aBoth is null && bBoth is null) { g.D[s] = null; continue; }
                        if (aBoth is not null && bBoth is null) { g.D[s] = aBoth; continue; }
                        if (aBoth is null && bBoth is not null) { g.D[s] = bBoth; continue; }

                        // dG = aBoth OR bBoth  (exakt)
                        var dGv = model.NewBoolVar($"{bas}_d{s}");
                        model.Add(dGv >= aBoth);
                        model.Add(dGv >= bBoth);
                        model.Add(dGv <= aBoth + bBoth);
                        g.D[s] = dGv;
                    }
                }
            }

            return dg;
        }

        // -----------------------------------------------------------------
        // Belegungsbasierter Pfad (Bewertung / Validator / Diagnose):
        // Liegt für Gruppe g an der Slot-Grenze (s, s+1) eine Doppelstunde vor?
        // Erwartet, dass (s, s+1) gleichtägig und aufeinanderfolgend ist
        // (Aufrufer prüft das, analog zum bisherigen Code).
        // -----------------------------------------------------------------
        public static bool IstDoppel(Gruppe g, int[,] belegung, int s)
        {
            bool Belegt(List<int> spur, int slot)
            {
                foreach (var b in spur)
                    if (belegung[b, slot] == 1) return true;
                return false;
            }

            bool aBoth = Belegt(g.SpurA, s) && Belegt(g.SpurA, s + 1);
            if (aBoth) return true;
            if (!g.HatABTrennung) return false; // Spur B == Spur A, schon geprüft
            return Belegt(g.SpurB, s) && Belegt(g.SpurB, s + 1);
        }

        // Gruppierung EXAKT wie fachKlasseMap im Solver und wie PlanValidator
        // (8c): (Klasse, Fach) ordinal/case-sensitiv. So bildet DoppelGruppen
        // dieselben Gruppen wie die "Fach pro Klasse pro Tag"-Regel, die das
        // hatDoppel dieser Gruppen konsumiert — kein Casing-Auseinanderlaufen.
        private sealed class KlasseFachComparer : IEqualityComparer<(string klasse, string fach)>
        {
            public bool Equals((string klasse, string fach) a, (string klasse, string fach) b) =>
                string.Equals(a.klasse, b.klasse, StringComparison.Ordinal) &&
                string.Equals(a.fach, b.fach, StringComparison.Ordinal);

            public int GetHashCode((string klasse, string fach) v) =>
                HashCode.Combine(v.klasse ?? "", v.fach ?? "");
        }
    }
}
