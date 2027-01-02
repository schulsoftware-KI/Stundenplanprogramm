using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ClosedXML.Excel;

namespace Stundenplan_V2
{
    /// <summary>
    /// Zeitwünsche je Unterrichtsnummer (ZU, 593–597). Quelle: Blatt "ZWU",
    /// aufgebaut wie ZWL und ZWK:
    ///
    ///     569                          UNr (mehrere: "569, 387")
    ///     Stunde | Mo | Di | … | Fr
    ///     1      |    |    |   | -3
    ///     …
    ///     11
    ///     (Leerzeilen, nächster Block)
    ///
    ///   -3 = die UNr liegt dort nie.
    ///   -2 = wie bei Lehrkräften: hart mit PM „Verbot -2“ = ja, sonst kostet
    ///        jede Stunde dort die PM „Strafe -2“.
    ///
    /// Die Wünsche kommen zu ZWL und ZWK dazu: Ein leeres Feld hebt dort keine
    /// Sperre auf, und "Ausnahmen ZWK" hebt keine Sperre aus ZWU auf.
    ///
    /// Gespeichert in ZeitSlot.UnterrichtWunsch. EINZIGE Definition für Solver,
    /// Prüfung, Diagnose, Button 14/15 und Plan-Editor, damit alle dasselbe zählen.
    /// </summary>
    public static class ZeitwunschUnterricht
    {
        public const string Blatt = "ZWU";

        // Kategorien der Planprüfung („5. Plan prüfen“, ChkFix, Plan-Editor).
        public const string Kategorie = "Zeitwunsch Unterricht";
        public const string KategorieVerbot = "Zeitwunsch Unterricht -2 (Verbot)";
        public const string KategorieWeich = "Hinweis: Zeitwunsch Unterricht -2 (weich)";

        /// <summary>Zeitwunsch dieser UNr in diesem Slot, 0 = keiner.</summary>
        public static int Wert(ZeitSlot slot, UnterrichtsBlock block) =>
            slot.UnterrichtWunsch != null &&
            slot.UnterrichtWunsch.TryGetValue(block.UNr, out int wert) ? wert : 0;

        /// <summary>Darf die UNr dort nicht liegen? -3 immer, -2 nur mit „Verbot -2“.</summary>
        public static bool Gesperrt(ZeitSlot slot, UnterrichtsBlock block, bool verbotMinus2)
        {
            int wert = Wert(slot, block);
            return wert == -3 || (verbotMinus2 && wert == -2);
        }

        /// <summary>Anzahl gesperrter Felder aller Unterrichte (für Diagnosetexte).</summary>
        public static int AnzahlSperren(List<UnterrichtsBlock> blocks, List<ZeitSlot> slots, bool verbotMinus2) =>
            blocks.Sum(b => slots.Count(s => Gesperrt(s, b, verbotMinus2)));

        // =================================================================
        // EINLESEN
        // =================================================================

        private static readonly string[] Tage = { "Mo", "Di", "Mi", "Do", "Fr" };
        private const int MaxZeilenJeWarnung = 10;

        /// <summary>
        /// Liest das Blatt in die Slots. Ein Block beginnt dort, wo direkt unter
        /// einer Zelle in Spalte A die Zeile "Stunde" steht; die Zahl der Leerzeilen
        /// dazwischen ist egal. Was nicht lesbar ist, bricht das Einlesen nicht ab,
        /// sondern steht in den Meldungen.
        /// </summary>
        /// <returns>Zeilen fürs Log; leer, wenn das Blatt nichts enthält.</returns>
        internal static List<string> Lies(
            IXLWorksheet sheet,
            List<ZeitSlot> raster,
            ISet<int> aktiveUNrn,
            ISet<int> ignorierteUNrn,
            bool verbotMinus2,
            int strafeMinus2)
        {
            var warnungen = new List<string>();
            var unbekannt = new SortedSet<int>();
            var ignoriert = new SortedSet<int>();
            int ohneWirkung = 0;   // Felder mit -1 oder +1 bis +3

            var slotJe = new Dictionary<(string tag, int stunde), ZeitSlot>();
            foreach (var z in raster) slotJe.TryAdd((z.WTag, z.Stunde), z);

            int letzte = sheet.LastRowUsed()?.RowNumber() ?? 0;
            string SpalteA(int zeile) => zeile <= letzte ? sheet.Cell(zeile, 1).GetString().Trim() : "";
            bool IstKopf(int zeile) => SpalteA(zeile).Equals("Stunde", StringComparison.OrdinalIgnoreCase);

            int r = 1;
            while (r <= letzte)
            {
                string name = SpalteA(r);
                if (name.Length == 0) { r++; continue; }

                if (!IstKopf(r + 1))
                {
                    warnungen.Add(IstKopf(r)
                        ? $"Zeile {r}: Über „Stunde“ fehlt die UNr, der Block wird nicht gelesen."
                        : $"Zeile {r}: „{name}“ wird nicht gelesen, direkt darunter fehlt die Zeile „Stunde | Mo | Di | Mi | Do | Fr“.");
                    // Rest des Blocks überspringen, sonst käme je Stunde eine Meldung.
                    do r++; while (r <= letzte && SpalteA(r).Length > 0 && !IstKopf(r + 1));
                    continue;
                }

                var unrn = LiesUNrn(sheet.Cell(r, 1), r, warnungen);

                // Stundenzeilen: bis zur ersten Zeile ohne Stundenzahl bzw. bis zum
                // nächsten Block (auch der beginnt mit einer Zahl).
                var werte = new List<(string tag, int stunde, int wert)>();
                int q = r + 2;
                for (; q <= letzte && !IstKopf(q + 1); q++)
                {
                    if (!int.TryParse(SpalteA(q), out int stunde)) break;
                    for (int t = 0; t < Tage.Length; t++)
                    {
                        string text = sheet.Cell(q, t + 2).GetString().Trim();
                        if (text.Length == 0) continue;
                        if (!LiesWert(text, out int wert))
                            warnungen.Add($"Zeile {q}, {Tage[t]}: „{text}“ ist kein Zeitwunsch (möglich sind -3 und -2).");
                        else if (wert == -3 || wert == -2)
                            werte.Add((Tage[t], stunde, wert));
                        else if (wert != 0)
                            ohneWirkung++;
                    }
                }
                r = q;
                if (werte.Count == 0) continue;   // leerer Block, z. B. eine Vorlage

                foreach (int unr in unrn)
                {
                    if (!aktiveUNrn.Contains(unr))
                    {
                        (ignorierteUNrn.Contains(unr) ? ignoriert : unbekannt).Add(unr);
                        continue;
                    }
                    foreach (var (tag, stunde, wert) in werte)
                    {
                        if (!slotJe.TryGetValue((tag, stunde), out var slot)) continue;
                        // Steht eine UNr in zwei Blöcken, gilt der strengere Wert.
                        slot.UnterrichtWunsch[unr] =
                            slot.UnterrichtWunsch.TryGetValue(unr, out int alt) ? Math.Min(alt, wert) : wert;
                    }
                }
                foreach (int stunde in werte.Select(w => w.stunde).Distinct()
                             .Where(st => !Tage.Any(t => slotJe.ContainsKey((t, st)))))
                    warnungen.Add($"Stunde {stunde} gibt es im Zeitraster (Blatt „Lös“) nicht.");
            }

            return Meldungen(raster, warnungen, unbekannt, ignoriert, ohneWirkung, verbotMinus2, strafeMinus2);
        }

        // "569" oder "569, 387" (auch mit Semikolon).
        private static List<int> LiesUNrn(IXLCell zelle, int zeile, List<string> warnungen)
        {
            var unrn = new List<int>();

            // Excel macht aus "569,387" ohne Leerzeichen die Kommazahl 569,387.
            // Zurückrechnen geht nicht sicher (569,380 wird zu 569,38).
            if (zelle.DataType == XLDataType.Number)
            {
                double zahl = zelle.GetDouble();
                if (zahl == Math.Floor(zahl) && Math.Abs(zahl) < int.MaxValue) unrn.Add((int)zahl);
                else
                    warnungen.Add($"Zeile {zeile}: Excel hat die UNrn als Kommazahl " +
                                  $"{zahl.ToString(CultureInfo.GetCultureInfo("de-DE"))} gespeichert. Bitte mit Leerzeichen " +
                                  "nach dem Komma („569, 387“) oder mit Semikolon eingeben.");
                return unrn;
            }

            foreach (var teil in zelle.GetString().Split(
                         new[] { ',', ';', ' ', '\u00A0' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (int.TryParse(teil, NumberStyles.None, CultureInfo.InvariantCulture, out int unr)) unrn.Add(unr);
                else warnungen.Add($"Zeile {zeile}: „{teil}“ ist keine UNr.");
            }
            return unrn.Distinct().ToList();
        }

        // Ganze Zahl von -3 bis +3; auch mit typografischem Minus.
        private static bool LiesWert(string text, out int wert)
        {
            string s = text.Replace('\u2212', '-').Replace('\u2013', '-').Replace(" ", "");
            return int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out wert) &&
                   wert >= -3 && wert <= 3;
        }

        private static List<string> Meldungen(
            List<ZeitSlot> raster, List<string> warnungen,
            SortedSet<int> unbekannt, SortedSet<int> ignoriert, int ohneWirkung,
            bool verbotMinus2, int strafeMinus2)
        {
            var zeilen = new List<string>();

            int unterrichte = raster.SelectMany(z => z.UnterrichtWunsch.Keys).Distinct().Count();
            int minus3 = raster.Sum(z => z.UnterrichtWunsch.Values.Count(w => w == -3));
            int minus2 = raster.Sum(z => z.UnterrichtWunsch.Values.Count(w => w == -2));
            if (unterrichte > 0)
                zeilen.Add($"{Blatt}: Zeitwünsche für {unterrichte} Unterricht{(unterrichte == 1 ? "" : "e")} " +
                           $"({minus3} Felder mit -3, {minus2} mit -2)." +
                           (minus2 == 0 ? ""
                               : verbotMinus2 ? " -2 gilt als Sperre (PM „Verbot -2“ = ja)."
                               : strafeMinus2 != 0 ? $" -2 kostet je Stunde {strafeMinus2} (PM „Strafe -2“)."
                               : ""));
            if (minus2 > 0 && !verbotMinus2 && strafeMinus2 == 0)
                zeilen.Add($"⚠ {Blatt}: -2 hat keine Wirkung, weil in PM „Verbot -2“ = nein und „Strafe -2“ = 0 ist.");
            if (unbekannt.Count > 0)
                zeilen.Add($"⚠ {Blatt}: nicht in der UV: UNr {string.Join(", ", unbekannt)}.");
            if (ignoriert.Count > 0)
                zeilen.Add($"{Blatt}: ohne Wirkung, weil in der UV ignoriert oder mit 0 Wst: UNr {string.Join(", ", ignoriert)}.");
            if (ohneWirkung > 0)
                zeilen.Add($"{Blatt}: {ohneWirkung} Feld{(ohneWirkung == 1 ? "" : "er")} mit -1 oder +1 bis +3 ohne Wirkung.");

            var verschieden = warnungen.Distinct().ToList();
            foreach (var w in verschieden.Take(MaxZeilenJeWarnung)) zeilen.Add($"⚠ {Blatt}, {w}");
            if (verschieden.Count > MaxZeilenJeWarnung)
                zeilen.Add($"⚠ {Blatt}: … und {verschieden.Count - MaxZeilenJeWarnung} weitere Hinweise.");
            return zeilen;
        }
    }
}
