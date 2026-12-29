using Google.OrTools.Sat;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Stundenplan_V2
{
    // =====================================================================
    // WAS IST EINE HOHLSTUNDE? (VH, 577–579)
    // ---------------------------------------------------------------------
    // 1. Jede freie Stunde zwischen der ersten und der letzten belegten Stunde
    //    des Tages.
    // 2. Jede verplante Vber-Stunde (Vertretungsbereitschaft) – auch am Rand des
    //    Tages. Fach „Vber“ mit optionaler Nummer; „UV“ zählt NICHT, das ist
    //    Unterricht.
    //
    // Belegt sind dabei auch Vber-Stunden: Zwischen einer Vber in der 1. und
    // Unterricht in der 3. Stunde ist die 2. Stunde eine Hohlstunde. Doppel- und
    // Dreifachhohlstunden sind Folgen solcher Hohlstunden.
    //
    // Std.Folge und Std./Tag rechnen Vber weiter als belegte Stunde: Wer in der
    // Bereitschaft vertreten muss, unterrichtet. Ignorierte Vber-Zeilen liegen
    // nicht im Plan und zählen nicht.
    //
    // Hier steht die EINZIGE Definition. Solver, Diagnosemodell, Planprüfung,
    // Bewertung, Lehrerdiagnose, „Lösung verbessern“ und Plan-Editor benutzen
    // sie. Ohne verplante Vber-Stunden zählt alles wie vorher.
    // =====================================================================
    internal static class Hohlstunden
    {
        /// <summary>
        /// Hat die Lehrkraft in diesem Block nur Vertretungsbereitschaft? Trägt sie
        /// dort auch ein anderes Fach, ist die Stunde Unterricht.
        /// </summary>
        public static bool NurVber(UnterrichtsBlock block, string lehrer)
        {
            bool vber = false;
            foreach (var t in block.Teile)
            {
                if (t.Lehrer != lehrer) continue;
                if (!Bereitschaft.IstVber(t.Fach)) return false;
                vber = true;
            }
            return vber;
        }

        /// <summary>
        /// Zählt die Hohlstunden eines Tages. belegt = Stunden mit Unterricht oder
        /// Vber, unterricht = nur die mit Unterricht. dreifach = Folgen ab drei Stunden.
        /// </summary>
        public static (int gesamt, int doppel, int dreifach) Zähle(
            HashSet<int> belegt, HashSet<int> unterricht)
        {
            int gesamt = 0, doppel = 0, dreifach = 0, folge = 0;
            if (belegt.Count == 0) return (0, 0, 0);

            int letzte = belegt.Max();
            // Eine Stunde über das Ende hinaus: schließt eine Folge ab, die mit
            // einer Vber am Tagesende aufhört.
            for (int std = belegt.Min(); std <= letzte + 1; std++)
            {
                if (std <= letzte && !unterricht.Contains(std))
                {
                    gesamt++;
                    folge++;
                    continue;
                }
                if (folge >= 3) dreifach++;
                else if (folge == 2) doppel++;
                folge = 0;
            }
            return (gesamt, doppel, dreifach);
        }

        /// <summary>Welche Plätze eines Tages (nach Stunde sortiert) sind Hohlstunden?</summary>
        public static bool[] JePlatz(IReadOnlyList<bool> belegt, IReadOnlyList<bool> unterricht)
        {
            var hohl = new bool[belegt.Count];
            int erste = 0, letzte = belegt.Count - 1;
            while (erste <= letzte && !belegt[erste]) erste++;
            while (letzte >= erste && !belegt[letzte]) letzte--;
            for (int i = erste; i <= letzte; i++) hohl[i] = !unterricht[i];
            return hohl;
        }

        /// <summary>Zusammenhängende Folgen: Anfang und Länge.</summary>
        public static List<(int von, int länge)> Folgen(bool[] hohl)
        {
            var folgen = new List<(int von, int länge)>();
            for (int i = 0; i < hohl.Length; i++)
            {
                if (!hohl[i]) continue;
                int von = i;
                while (i + 1 < hohl.Length && hohl[i + 1]) i++;
                folgen.Add((von, i - von + 1));
            }
            return folgen;
        }

        // =================================================================
        // SOLVER – nur für Lehrkräfte mit verplanten Vber-Stunden. Für alle
        // anderen bleiben die bisherigen Formeln im Modell stehen.
        // =================================================================

        /// <summary>
        /// Variable je Platz: 1 = Unterricht (ohne Vber).
        /// xUnterricht[i] = Blockvariablen des Platzes i ohne die reinen Vber-Blöcke.
        /// </summary>
        public static BoolVar[] BaueUnterricht(CpModel model, string name, IReadOnlyList<List<BoolVar>> xUnterricht)
        {
            var unterricht = new BoolVar[xUnterricht.Count];
            for (int i = 0; i < unterricht.Length; i++)
            {
                unterricht[i] = model.NewBoolVar($"{name}_{i}");
                if (xUnterricht[i].Count == 0)
                {
                    model.Add(unterricht[i] == 0);
                    continue;
                }
                foreach (var bv in xUnterricht[i]) model.Add(unterricht[i] >= bv);
                model.Add(LinearExpr.Sum(xUnterricht[i]) >= unterricht[i]);
            }
            return unterricht;
        }

        /// <summary>
        /// Variable je Platz: 1 = Hohlstunde. u = belegt (Unterricht oder Vber),
        /// vorher[i] = belegt vor i, rest[i] = belegt ab i. Beidseitig festgelegt.
        /// </summary>
        public static BoolVar[] BaueSolver(
            CpModel model, string name, BoolVar[] u, BoolVar[] unterricht, BoolVar[] vorher, BoolVar[] rest)
        {
            int n = u.Length;
            var hohl = new BoolVar[n];
            for (int i = 0; i < n; i++)
            {
                hohl[i] = model.NewBoolVar($"{name}_{i}");
                model.Add(hohl[i] <= 1 - unterricht[i]);
                // belegt, aber kein Unterricht = Vber
                model.Add(hohl[i] >= u[i] - unterricht[i]);
                // frei: davor und danach muss etwas liegen
                if (i == 0 || i == n - 1)
                {
                    model.Add(hohl[i] <= u[i]);
                    continue;
                }
                model.Add(hohl[i] >= vorher[i] + rest[i + 1] - u[i] - 1);
                model.Add(hohl[i] <= u[i] + vorher[i]);
                model.Add(hohl[i] <= u[i] + rest[i + 1]);
            }
            return hohl;
        }

        /// <summary>Variable: Genau die Plätze von und von+1 bilden eine Folge (Doppelhohlstunde).</summary>
        public static BoolVar BaueDoppel(CpModel model, string name, BoolVar[] hohl, int von)
        {
            var doppel = model.NewBoolVar(name);
            model.Add(doppel <= hohl[von]);
            model.Add(doppel <= hohl[von + 1]);
            LinearExpr untergrenze = hohl[von] + hohl[von + 1] - 1;
            if (von > 0)
            {
                model.Add(doppel <= 1 - hohl[von - 1]);
                untergrenze = untergrenze - hohl[von - 1];
            }
            if (von + 2 < hohl.Length)
            {
                model.Add(doppel <= 1 - hohl[von + 2]);
                untergrenze = untergrenze - hohl[von + 2];
            }
            model.Add(doppel >= untergrenze);
            return doppel;
        }

        /// <summary>Variable: Bei von beginnt eine Folge von drei oder mehr Hohlstunden.</summary>
        public static BoolVar BaueDreifach(CpModel model, string name, BoolVar[] hohl, int von)
        {
            var drei = model.NewBoolVar(name);
            LinearExpr untergrenze = hohl[von] + hohl[von + 1] + hohl[von + 2] - 2;
            for (int i = von; i < von + 3; i++) model.Add(drei <= hohl[i]);
            if (von > 0)
            {
                model.Add(drei <= 1 - hohl[von - 1]);
                untergrenze = untergrenze - hohl[von - 1];
            }
            model.Add(drei >= untergrenze);
            return drei;
        }

        // =================================================================
        // Hinweis vor dem Lauf
        // =================================================================

        /// <summary>
        /// Wochenstunden, die eine Lehrkraft sicher mit Vber belegt (nur verplante
        /// Zeilen). A- und B-Woche können in derselben Stunde liegen, dort zählt nur
        /// die größere Summe.
        /// </summary>
        public static int VberStunden(string lehrer, List<UnterrichtsBlock> blocks)
        {
            int jede = 0, a = 0, b = 0;
            foreach (var bl in blocks)
            {
                if (!NurVber(bl, lehrer)) continue;
                string woche = (bl.WochenGruppe ?? "").Trim();
                if (woche == "A") a += bl.Wst;
                else if (woche == "B") b += bl.Wst;
                else jede += bl.Wst;
            }
            return jede + Math.Max(a, b);
        }

        /// <summary>
        /// Logzeilen vor dem Lauf: wie viele Vber-Stunden als Hohlstunden zählen und
        /// bei wem allein sie schon über „Hohlmax Woche hart“ liegen.
        /// </summary>
        public static void MeldeVorgabe(
            Action<string>? log, List<UnterrichtsBlock> blocks, Dictionary<string, LehrerStammdaten>? stammdaten)
        {
            if (log == null) return;
            var mitVber = blocks
                .SelectMany(bl => bl.Teile.Where(t => Bereitschaft.IstVber(t.Fach)).Select(t => t.Lehrer))
                .Where(l => !string.IsNullOrWhiteSpace(l)).Distinct()
                .Select(l => (lehrer: l, stunden: VberStunden(l, blocks)))
                .Where(x => x.stunden > 0).OrderBy(x => x.lehrer).ToList();
            if (mitVber.Count == 0) return;

            log($"Vber zählt als Hohlstunde, auch am Rand des Tages: {mitVber.Sum(x => x.stunden)} Vber-Stunde(n) " +
                $"bei {mitVber.Count} Lehrkraft/Lehrkräften.");

            var zuViele = mitVber
                .Where(x => stammdaten != null && stammdaten.TryGetValue(x.lehrer, out var sd) && sd != null &&
                            sd.HohlWocheHart && sd.HohlStdMax.HasValue && x.stunden > sd.HohlStdMax.Value)
                .Select(x => $"{x.lehrer} ({x.stunden} Vber, höchstens {stammdaten![x.lehrer].HohlStdMax} Hohlstunden)")
                .ToList();
            if (zuViele.Count > 0)
                log("⚠ Schon die Vber-Stunden überschreiten „Hohlmax Woche hart“ (StD), so gibt es keinen vollständigen Plan: " +
                    string.Join(", ", zuViele) + ".");
        }
    }
}
