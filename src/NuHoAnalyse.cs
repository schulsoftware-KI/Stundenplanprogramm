using ClosedXML.Excel;
using Google.OrTools.Sat;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Stundenplan_V2
{
    // =====================================================================
    // NUTZBARE HOHLSTUNDEN (NuHo)
    // ---------------------------------------------------------------------
    // Eine NuHo ist eine Hohlstunde in den Zeitslots (= Stunden) 2..5, in der
    // der Lehrer zur Vertretung eingesetzt werden koennte, OHNE seine
    // Stundenfolgengrenze (StD-Spalte "Std.Folge") zu ueberschreiten.
    //
    // Nur Lehrer mit "Vber Wstd" > 0 (Vertretungsbereitschaft-Wochenstunden,
    // aus Blatt UV — auch aus ignorierten Zeilen) koennen ueberhaupt NuHos haben.
    //
    // Hohlstunde = leerer Slot STRIKT zwischen erster und letzter
    // Unterrichtsstunde des Lehrers an diesem Tag (identische Definition wie in
    // LehrerDiagnose/PlanBewertung).
    //
    // Eine VERPLANTE Vber-Stunde in den Stunden 2..5 ist immer eine NuHo, auch am
    // Rand des Tages und unabhaengig von Std.Folge: Die Bereitschaft ist genau
    // dafuer eingeplant (VH, 579). Fuer UV gilt das nicht.
    //
    // Std.Folge-Pruefung: wuerde man die Luecke h mit einer Vertretung fuellen,
    // entstuende eine Unterrichtsfolge der Laenge  L + 1 + R  (L = unmittelbar
    // darunter, R = unmittelbar darueber liegende zusammenhaengende belegte
    // Stunden). Nur wenn diese Laenge <= Std.Folge ist (oder kein Std.Folge-Wert
    // gesetzt ist), ist die Hohlstunde nutzbar.
    //
    // Zwei Verwendungen, beide mit derselben Zaehlweise:
    //   1. Auswertung eines fertigen Plans (Berechne) am Ende jeder
    //      Planerstellung: Blaetter "NuHo" und "NuHoKP_...", Rank, Log.
    //   2. Zielfunktion der Suche: Sind Sollwert UND Strafe in PM groesser als 0,
    //      kostet jede fehlende NuHo die Strafe - im Solver (Abschnitt
    //      "SOLVER") und bei "Loesung verbessern" (SolverZielZusatz).
    //      Mit Strafe 0 bleibt es bei der reinen Auswertung.
    //
    // Gezaehlt werden ALLE NuHos einer Lehrkraft mit Vber, auch wenn es mehr
    // sind als ihre Vber Wstd.
    // =====================================================================

    /// <summary>NuHo-Ergebnis eines einzelnen Lehrers in einer Loesung.</summary>
    public class NuHoLehrerErgebnis
    {
        public string Lehrer { get; set; } = "";
        public int VberWstd { get; set; }               // Vertretungsbereitschaft (Wstd)
        public int NuHoWstd => Slots.Count;             // Anzahl nutzbarer Hohlstunden
        // Konkrete NuHo-Zeitpunkte (Wochentag, Stunde) — fuer Klassenplan/Editor.
        public List<(string wtag, int stunde)> Slots { get; set; } = new();
    }

    /// <summary>NuHo-Auswertung einer kompletten Loesung.</summary>
    public class NuHoPlanErgebnis
    {
        public string Label { get; set; } = "";
        public List<NuHoLehrerErgebnis> Lehrer { get; set; } = new();

        // Sollwert je Zeitslot (aus PM), gilt fuer jeden Wochentag und die
        // Stunden 2..5 gleichermassen.
        public int SollwertProZeitslot { get; set; }
        // Strafhoehe pro fehlender NuHo (aus PM).
        public int StrafeProFehlende { get; set; }

        // Ist-Anzahl NuHos je (Wochentag, Stunde) — nur Stunden 2..5.
        public Dictionary<(string wtag, int stunde), int> AnzahlProSlot { get; set; } = new();

        // Summe der fehlenden NuHos ueber alle (Wochentag, Stunde 2..5):
        // je Slot  max(0, Soll - Ist)  aufsummiert. == "Anzahl der
        // Unterschreitungen" fuer die Diagnose.
        public int FehlendeGesamt { get; set; }

        // FehlendeGesamt * StrafeProFehlende.
        public int Strafe => FehlendeGesamt * StrafeProFehlende;
    }

    public static class NuHoAnalyse
    {
        // Zeitslots, in denen NuHos gezaehlt werden (Stunden 2..5, inklusive).
        public const int ErsterNuHoSlot = 2;
        public const int LetzterNuHoSlot = 5;

        // -----------------------------------------------------------------
        // Kernberechnung: NuHos aller Lehrer + Unterschreitungen fuer einen
        // fertigen Plan.
        // -----------------------------------------------------------------
        public static NuHoPlanErgebnis Berechne(
            int[,] belegung,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            Dictionary<string, LehrerStammdaten> stammdaten,
            int sollwertProZeitslot,
            int strafeProFehlende,
            string label = "")
        {
            var erg = new NuHoPlanErgebnis
            {
                Label = label,
                SollwertProZeitslot = Math.Max(0, sollwertProZeitslot),
                StrafeProFehlende = Math.Max(0, strafeProFehlende),
            };
            if (belegung == null || blocks == null || slots == null) return erg;

            var tage = slots.Select(s => s.WTag).Distinct().ToList();

            // Welche (Wochentag, Stunde) existieren ueberhaupt als Slot?
            var vorhandeneSlots = new HashSet<(string, int)>(
                slots.Select(s => (s.WTag, s.Stunde)));

            var alleLehrer = blocks
                .SelectMany(b => b.Teile.Select(t => t.Lehrer))
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .Distinct().OrderBy(l => l).ToList();

            foreach (var lehrer in alleLehrer)
            {
                int vber = 0;
                int? stdFolge = null;
                if (stammdaten != null && stammdaten.TryGetValue(lehrer, out var sd) && sd != null)
                {
                    vber = sd.VberWstd;
                    stdFolge = sd.StdFolge;
                }

                var le = new NuHoLehrerErgebnis
                {
                    Lehrer = lehrer,
                    VberWstd = vber,
                };

                // Gate: nur Lehrer mit Vber Wstd > 0 koennen NuHos haben.
                if (vber > 0)
                {
                    var lehrerBloecke = Enumerable.Range(0, blocks.Count)
                        .Where(b => blocks[b].Teile.Any(t => t.Lehrer == lehrer))
                        .ToList();
                    var vberBloecke = lehrerBloecke
                        .Where(b => Hohlstunden.NurVber(blocks[b], lehrer)).ToHashSet();

                    foreach (var tag in tage)
                    {
                        // Belegte Stunden dieses Lehrers an diesem Tag, dazu die
                        // davon mit Unterricht (ohne Vber).
                        long belegt = 0, unterricht = 0;
                        for (int s = 0; s < slots.Count; s++)
                        {
                            if (slots[s].WTag != tag) continue;
                            foreach (var b in lehrerBloecke)
                            {
                                if (belegung[b, s] != 1) continue;
                                belegt |= 1L << slots[s].Stunde;
                                if (!vberBloecke.Contains(b)) unterricht |= 1L << slots[s].Stunde;
                            }
                        }
                        if (belegt == 0) continue;

                        for (int h = ErsterNuHoSlot; h <= LetzterNuHoSlot; h++)
                            if (vorhandeneSlots.Contains((tag, h)) &&
                                IstNuHo(belegt, h, stdFolge, belegt & ~unterricht))
                                le.Slots.Add((tag, h));
                    }
                }

                erg.Lehrer.Add(le);
            }

            // Ist-Anzahl je (Wochentag, Stunde 2..5) und Unterschreitungen.
            foreach (var tag in tage)
            {
                for (int h = ErsterNuHoSlot; h <= LetzterNuHoSlot; h++)
                {
                    if (!vorhandeneSlots.Contains((tag, h))) continue;
                    int ist = erg.Lehrer.Count(l => l.Slots.Contains((tag, h)));
                    erg.AnzahlProSlot[(tag, h)] = ist;
                    // Strafe pro FEHLENDER NuHo: je Slot max(0, Soll - Ist).
                    erg.FehlendeGesamt += Math.Max(0, erg.SollwertProZeitslot - ist);
                }
            }

            return erg;
        }

        // Ist die Stunde h fuer diese Lehrkraft an diesem Tag eine NuHo?
        // belegt: Bit n = sie ist in Stunde n belegt (Unterricht oder Vber).
        // vber:   Bit n = belegt nur durch Vber -> immer eine NuHo. Sonst gilt:
        //   - h ist frei, davor und danach liegt am selben Tag Unterricht,
        //   - die beim Fuellen entstehende Folge L+1+R ist <= Std.Folge (oder es
        //     gibt keine Std.Folge-Vorgabe).
        internal static bool IstNuHo(long belegt, int h, int? stdFolge, long vber = 0)
        {
            if (((vber >> h) & 1L) != 0) return true;

            bool Belegt(int stunde) => stunde >= 0 && ((belegt >> stunde) & 1L) != 0;

            if (Belegt(h)) return false;
            if ((belegt & ((1L << h) - 1)) == 0) return false;   // nichts davor
            if ((belegt >> (h + 1)) == 0) return false;          // nichts danach
            if (!stdFolge.HasValue) return true;

            int links = 0;
            for (int j = h - 1; Belegt(j); j--) links++;
            int rechts = 0;
            for (int j = h + 1; Belegt(j); j++) rechts++;

            return links + 1 + rechts <= stdFolge.Value;
        }

        // =================================================================
        // SOLVER: dieselbe Zaehlung als weicher Teil der Zielfunktion.
        // Je Lehrkraft mit Vber, Tag und Stunde 2..5 eine Variable "ist NuHo",
        // je Zeitslot die Zahl der fehlenden NuHos. Nichts davon ist eine harte
        // Regel, ein Plan wird dadurch nie unloesbar.
        // =================================================================

        // Gehoert die NuHo-Strafe zur Zielfunktion? Gilt gleichermassen fuer
        // Solver und SolverZielZusatz, damit beide dasselbe Ziel verfolgen.
        internal static bool ImZiel(int sollwert, int strafe, Dictionary<string, LehrerStammdaten>? stammdaten) =>
            sollwert > 0 && strafe > 0 && stammdaten != null &&
            stammdaten.Values.Any(s => s != null && s.VberWstd > 0);

        // Variable "Stunde stunden[si] ist fuer diese Lehrkraft eine NuHo".
        // stunden = Stundennummern des Tages, u[k] = Unterricht in stunden[k],
        // vorher[k] = Unterricht vor stunden[k], rest[k] = Unterricht ab stunden[k].
        // Nur nach oben begrenzt: Die Zielfunktion zieht die Variable auf 1, wo
        // eine NuHo fehlt. null = hier kann keine NuHo liegen.
        // unterricht: nur fuer Lehrkraefte mit verplanten Vber-Stunden, sonst null.
        // unterricht[k] = Unterricht ohne Vber in stunden[k]. Eine Vber-Stunde
        // (u = 1, unterricht = 0) ist immer eine NuHo.
        internal static BoolVar? BaueSolverNuHo(
            CpModel model, string name, int si, int[] stunden,
            BoolVar[] u, BoolVar[] vorher, BoolVar[] rest, int? stdFolge,
            BoolVar[]? unterricht = null)
        {
            int h = stunden[si];
            if (h < ErsterNuHoSlot || h > LetzterNuHoSlot) return null;
            bool rand = si < 1 || si + 1 >= stunden.Length;        // Tagesrand
            bool nurVber = rand || (stdFolge.HasValue && stdFolge.Value < 1);
            if (nurVber && unterricht == null) return null;

            var nuHo = model.NewBoolVar(name);
            if (unterricht != null)
            {
                model.Add(nuHo <= 1 - unterricht[si]);
                if (nurVber)
                {
                    model.Add(nuHo <= u[si]);
                    return nuHo;
                }
                model.Add(nuHo <= u[si] + vorher[si]);
                model.Add(nuHo <= u[si] + rest[si + 1]);
            }
            else
            {
                model.Add(nuHo <= 1 - u[si]);
                model.Add(nuHo <= vorher[si]);
                model.Add(nuHo <= rest[si + 1]);
            }

            // L+1+R > Std.Folge heisst: Es gibt Std.Folge+1 aufeinanderfolgende
            // Stunden mit h darin, die bis auf h alle belegt sind. Genau das darf
            // fuer keines dieser Fenster zutreffen. Fehlt eine Stunde im Raster,
            // kann das Fenster nicht voll belegt sein.
            if (stdFolge.HasValue)
            {
                int folge = stdFolge.Value;
                for (int ab = h - folge; ab <= h; ab++)
                {
                    var uebrige = new List<BoolVar>();
                    bool vollstaendig = true;
                    for (int st = ab; st <= ab + folge; st++)
                    {
                        if (st == h) continue;
                        int k = Array.IndexOf(stunden, st);
                        if (k < 0) { vollstaendig = false; break; }
                        uebrige.Add(u[k]);
                    }
                    if (!vollstaendig) continue;
                    if (unterricht != null)   // Vber: die Folge spielt keine Rolle
                        model.Add(nuHo + LinearExpr.Sum(uebrige) <= u[si] - unterricht[si] + folge);
                    else
                        model.Add(nuHo + LinearExpr.Sum(uebrige) <= folge);
                }
            }
            return nuHo;
        }

        // Fehlende NuHos je vorhandenem Zeitslot (Stunden 2..5): max(0, Soll - Ist).
        // nuHosJeSlot: Slot-Index -> Variablen aus BaueSolverNuHo. Die Variablen
        // sind nur nach unten begrenzt, das Maximieren der Zielfunktion drueckt
        // sie auf den richtigen Wert.
        internal static List<IntVar> BaueSolverFehlende(
            CpModel model, List<ZeitSlot> slots, Dictionary<int, List<BoolVar>> nuHosJeSlot, int sollwert)
        {
            var fehlende = new List<IntVar>();
            for (int s = 0; s < slots.Count; s++)
            {
                if (slots[s].Stunde < ErsterNuHoSlot || slots[s].Stunde > LetzterNuHoSlot) continue;
                var fehlt = model.NewIntVar(0, sollwert, $"nuhoFehlt_{s}");
                if (nuHosJeSlot.TryGetValue(s, out var nuHos) && nuHos.Count > 0)
                    model.Add(fehlt + LinearExpr.Sum(nuHos) >= sollwert);
                else
                    model.Add(fehlt == sollwert);
                fehlende.Add(fehlt);
            }
            return fehlende;
        }

        // Logzeilen vor dem Lauf: Was verlangt der Sollwert, und wie viele NuHos
        // fehlen auf jeden Fall? Vorsichtig gerechnet (Untergrenze): je Lehrkraft
        // hoechstens die harte Hohlstundengrenze, je Tag mit Unterricht davor und
        // danach hoechstens die Stunden 2..5.
        internal static void MeldeVorgabe(
            Action<string>? log, List<UnterrichtsBlock> blocks, List<ZeitSlot> slots,
            Dictionary<string, LehrerStammdaten>? stammdaten, int sollwert, int strafe, bool fixRelax)
        {
            if (log == null || sollwert <= 0 || strafe <= 0) return;
            if (!ImZiel(sollwert, strafe, stammdaten))
            {
                log("NuHo-Strafe: In UV hat keine Lehrkraft das Fach „Vber“ – es kann keine NuHos geben, " +
                    "die Strafe bleibt bei der Suche ohne Wirkung.");
                return;
            }

            var nuHoSlots = slots.Where(s => s.Stunde >= ErsterNuHoSlot && s.Stunde <= LetzterNuHoSlot).ToList();
            int maxProTag = nuHoSlots.Count == 0 ? 0 : nuHoSlots.GroupBy(s => s.WTag).Max(g => g.Count());
            int tage = nuHoSlots.Select(s => s.WTag).Distinct().Count();
            int bedarf = nuHoSlots.Count * sollwert;

            int lehrkraefte = 0, moeglich = 0;
            foreach (var kv in stammdaten!)
            {
                if (kv.Value == null || kv.Value.VberWstd <= 0) continue;
                int stunden = blocks.Where(b => b.Teile.Any(t => t.Lehrer == kv.Key)).Sum(b => b.Wst);
                // Eine NuHo braucht am selben Tag Unterricht davor und danach – ausser
                // sie ist selbst eine verplante Vber-Stunde.
                int hoechstens = maxProTag * Math.Min(tage, stunden / 2);
                hoechstens = Math.Min(maxProTag * tage, hoechstens + Hohlstunden.VberStunden(kv.Key, blocks));
                if (kv.Value.HohlWocheHart && kv.Value.HohlStdMax.HasValue)
                    hoechstens = Math.Min(hoechstens, kv.Value.HohlStdMax.Value);
                if (hoechstens <= 0) continue;
                lehrkraefte++;
                moeglich += hoechstens;
            }

            log($"NuHo-Strafe zählt bei der Suche mit: Sollwert {sollwert} in {nuHoSlots.Count} Zeitslots = " +
                $"{bedarf} NuHos, Strafe {strafe} je fehlender NuHo, {lehrkraefte} Lehrkräfte mit Vber kommen in Frage.");
            int fehltSicher = Math.Max(bedarf - moeglich, nuHoSlots.Count * Math.Max(0, sollwert - lehrkraefte));
            if (fehltSicher > 0)
                log($"⚠ NuHo-Sollwert nicht erreichbar: Es fehlen immer mindestens {fehltSicher} NuHos " +
                    $"(höchstens {moeglich} möglich nach Zahl der Lehrkräfte mit Vber, ihren Stunden und der " +
                    "Spalte „Hohlmax Woche hart“ in StD" +
                    (fixRelax ? "; von Fix-Relax geduldete Hohlstunden nicht mitgerechnet" : "") + ").");
        }

        // Bequemer Einzelabruf fuer den Plan-Editor: NuHos genau eines Lehrers.
        public static NuHoLehrerErgebnis BerechneFuerLehrer(
            string lehrer,
            int[,] belegung,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            Dictionary<string, LehrerStammdaten> stammdaten)
        {
            var erg = Berechne(belegung, blocks, slots, stammdaten, 0, 0);
            return erg.Lehrer.FirstOrDefault(l => l.Lehrer == lehrer)
                   ?? new NuHoLehrerErgebnis { Lehrer = lehrer };
        }

        // =================================================================
        // EXTRATABELLE "NuHo": Lehrer x Loesungen (Vber Wstd + NuHo Wstd),
        // darunter je Loesung eine Unterschreitungs-/Strafzeile.
        // Das Blatt wird komplett neu aufgebaut (wie "Rank").
        // =================================================================
        public static void ErzeugeNuHoTabelle(
            string excelPfad,
            List<NuHoPlanErgebnis> ergebnisse)
        {
            using var wb = new XLWorkbook(excelPfad);

            const string sheetName = "NuHo";
            if (wb.Worksheets.Any(ws => ws.Name == sheetName))
                wb.Worksheet(sheetName).Delete();
            var sheet = wb.Worksheets.Add(sheetName);

            sheet.Cell(1, 1).Value = "Lehrer";
            sheet.Cell(2, 1).Value = "Lehrer";
            sheet.Cell(1, 1).Style.Font.Bold = true;
            sheet.Cell(2, 1).Style.Font.Bold = true;

            const int spaltenProLoesung = 2; // Vber Wstd | NuHo Wstd
            int startCol = 2;

            for (int i = 0; i < ergebnisse.Count; i++)
            {
                int col = startCol + i * (spaltenProLoesung + 1);
                sheet.Cell(1, col).Value = ergebnisse[i].Label;
                sheet.Cell(1, col).Style.Font.Bold = true;
                sheet.Cell(1, col).Style.Fill.BackgroundColor = XLColor.LightBlue;
                sheet.Range(1, col, 1, col + spaltenProLoesung - 1).Merge();

                sheet.Cell(2, col).Value = "Vber Wstd";
                sheet.Cell(2, col + 1).Value = "NuHo Wstd";
                for (int c = col; c < col + spaltenProLoesung; c++)
                {
                    sheet.Cell(2, c).Style.Font.Bold = true;
                    sheet.Cell(2, c).Style.Fill.BackgroundColor = XLColor.LightGray;
                }
            }

            // Die "NuHo-Klasse": nur Lehrer mit Vertretungsbereitschaft (Vber > 0)
            // in mindestens einer Loesung. Vereinigung, stabil sortiert.
            var alleLehrer = ergebnisse
                .SelectMany(e => e.Lehrer.Where(l => l.VberWstd > 0).Select(l => l.Lehrer))
                .Distinct().OrderBy(x => x).ToList();

            for (int lIdx = 0; lIdx < alleLehrer.Count; lIdx++)
            {
                string lehrer = alleLehrer[lIdx];
                int zeile = lIdx + 3;
                sheet.Cell(zeile, 1).Value = lehrer;

                for (int i = 0; i < ergebnisse.Count; i++)
                {
                    int col = startCol + i * (spaltenProLoesung + 1);
                    var d = ergebnisse[i].Lehrer.FirstOrDefault(x => x.Lehrer == lehrer);
                    if (d == null) continue;

                    sheet.Cell(zeile, col).Value = d.VberWstd;
                    sheet.Cell(zeile, col + 1).Value = d.NuHoWstd;

                    // Vertretungsbereite Lehrer ohne einzige NuHo hervorheben.
                    if (d.VberWstd > 0 && d.NuHoWstd == 0)
                        sheet.Cell(zeile, col + 1).Style.Fill.BackgroundColor = XLColor.LightPink;
                    else if (d.NuHoWstd > 0)
                        sheet.Cell(zeile, col + 1).Style.Fill.BackgroundColor = XLColor.LightGreen;
                }
            }

            // Summen-/Straf-Block unter den Lehrerzeilen.
            int sumZeile = alleLehrer.Count + 3;
            sheet.Cell(sumZeile, 1).Value = "Summe NuHo Wstd";
            sheet.Cell(sumZeile, 1).Style.Font.Bold = true;
            sheet.Cell(sumZeile + 1, 1).Value = "Sollwert/Zeitslot";
            sheet.Cell(sumZeile + 2, 1).Value = "Fehlende NuHos";
            sheet.Cell(sumZeile + 3, 1).Value = "Strafe zu wenig NuHo";
            for (int r = sumZeile; r <= sumZeile + 3; r++)
                sheet.Cell(r, 1).Style.Font.Bold = true;

            for (int i = 0; i < ergebnisse.Count; i++)
            {
                int col = startCol + i * (spaltenProLoesung + 1);
                var e = ergebnisse[i];

                sheet.Cell(sumZeile, col + 1).Value = e.Lehrer.Sum(l => l.NuHoWstd);
                sheet.Cell(sumZeile, col + 1).Style.Font.Bold = true;

                sheet.Cell(sumZeile + 1, col + 1).Value = e.SollwertProZeitslot;

                sheet.Cell(sumZeile + 2, col + 1).Value = e.FehlendeGesamt;
                if (e.FehlendeGesamt > 0)
                    sheet.Cell(sumZeile + 2, col + 1).Style.Fill.BackgroundColor = XLColor.LightPink;

                sheet.Cell(sumZeile + 3, col + 1).Value = e.Strafe;
                if (e.Strafe > 0)
                    sheet.Cell(sumZeile + 3, col + 1).Style.Fill.BackgroundColor = XLColor.LightPink;
            }

            sheet.Columns().AdjustToContents();
            BlattReihenfolge.Anwenden(wb);
            wb.Save();
        }

        // =================================================================
        // NUHO-KLASSENPLAN: Raster Wochentag x Stunde. In jeder Zelle der
        // Stunden 2..5 stehen die Lehrer, die dort eine NuHo haben (also fuer
        // eine Vertretung verfuegbar waeren), plus die Ist/Soll-Zahl.
        // Ein Blatt je Loesung: "NuHoKP_<label>".
        // =================================================================
        public static void ErzeugeNuHoKlassenplan(
            string excelPfad,
            NuHoPlanErgebnis ergebnis,
            List<ZeitSlot> slots,
            string suffix)
        {
            using var wb = new XLWorkbook(excelPfad);

            string sheetName = BereinigeBlattname("NuHoKP_" + suffix);
            if (wb.Worksheets.Any(ws => ws.Name == sheetName))
                wb.Worksheet(sheetName).Delete();
            var sheet = wb.Worksheets.Add(sheetName);

            var tage = slots.Select(z => z.WTag).Distinct().ToList();
            var stunden = slots.Select(z => z.Stunde).Distinct().OrderBy(x => x).ToList();

            sheet.Column(1).Width = 10;
            for (int i = 0; i < tage.Count; i++)
                sheet.Column(i + 2).Width = 26;

            // Kopf
            sheet.Cell(1, 1).Value = "NuHo " + ergebnis.Label +
                "   (Soll/Zeitslot: " + ergebnis.SollwertProZeitslot + ")";
            sheet.Cell(1, 1).Style.Font.Bold = true;

            int headRow = 2;
            sheet.Cell(headRow, 1).Value = "Stunde";
            sheet.Cell(headRow, 1).Style.Font.Bold = true;
            for (int t = 0; t < tage.Count; t++)
            {
                var c = sheet.Cell(headRow, t + 2);
                c.Value = tage[t];
                c.Style.Font.Bold = true;
                c.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            }

            // NuHo-Zuordnung je (Wochentag, Stunde) einsammeln.
            var proSlot = new Dictionary<(string, int), List<string>>();
            foreach (var le in ergebnis.Lehrer)
                foreach (var (wtag, stunde) in le.Slots)
                {
                    var key = (wtag, stunde);
                    if (!proSlot.ContainsKey(key)) proSlot[key] = new List<string>();
                    proSlot[key].Add(le.Lehrer);
                }

            int row = headRow + 1;
            foreach (var stunde in stunden)
            {
                bool istNuHoStunde = stunde >= ErsterNuHoSlot && stunde <= LetzterNuHoSlot;
                sheet.Row(row).Height = 42;
                sheet.Cell(row, 1).Value = stunde;

                for (int t = 0; t < tage.Count; t++)
                {
                    string tag = tage[t];
                    var cell = sheet.Cell(row, t + 2);
                    cell.Style.Alignment.WrapText = true;
                    cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;

                    if (!istNuHoStunde)
                    {
                        // Stunden ausserhalb 2..5: neutral grau, keine NuHo-Zaehlung.
                        cell.Style.Fill.BackgroundColor = XLColor.WhiteSmoke;
                        continue;
                    }

                    var lehrerHier = proSlot.TryGetValue((tag, stunde), out var liste)
                        ? liste.OrderBy(x => x).ToList()
                        : new List<string>();
                    int ist = lehrerHier.Count;

                    cell.Value = $"{ist}/{ergebnis.SollwertProZeitslot}" +
                                 (lehrerHier.Count > 0 ? "\n" + string.Join(", ", lehrerHier) : "");

                    // Rot, wenn der Sollwert unterschritten ist, sonst gruen.
                    cell.Style.Fill.BackgroundColor =
                        ist < ergebnis.SollwertProZeitslot ? XLColor.LightPink
                        : (ist > 0 ? XLColor.LightGreen : XLColor.White);
                }
                row++;
            }

            var rng = sheet.Range(headRow, 1, row - 1, tage.Count + 1);
            rng.Style.Border.OutsideBorder = XLBorderStyleValues.Thick;
            rng.Style.Border.InsideBorder = XLBorderStyleValues.Thin;

            BlattReihenfolge.Anwenden(wb);
            wb.Save();
        }

        private static string BereinigeBlattname(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Blatt";
            foreach (char c in new[] { '[', ']', ':', '*', '?', '/', '\\' })
                name = name.Replace(c, '_');
            name = name.Trim('\'', ' ');
            if (name.Length > 31) name = name.Substring(0, 31);
            return string.IsNullOrWhiteSpace(name) ? "Blatt" : name;
        }
    }
}
