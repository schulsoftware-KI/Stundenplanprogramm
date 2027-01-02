using Google.OrTools.Sat;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Stundenplan_V2
{
    // =====================================================================
    // VBER IN DER 1. STUNDE (VH, 582–587)
    // ---------------------------------------------------------------------
    // Eine Lehrkraft darf nur dann mit Vber in der 1. Stunde liegen, wenn sie am
    // selben Tag in der 2. Stunde Unterricht hat. Frei und Vber genügen nicht,
    // ebenso die Fächer aus der PM-Zeile „Fächer, die nicht als Unterricht zählen“
    // (z. B. PSF; auch UV, solange es dort steht). Feste harte Regel, unabhängig von den Bereitschafts-Zeilen in
    // PM. Für UV in der 1. Stunde gilt sie nicht.
    //
    // Die PM-Zeile wirkt NUR hier. Hohlstunden (nur Vber, Hohlstunden.cs),
    // Std.Folge und Std./Tag ändert sie nicht.
    //
    // A-/B-Woche: Der Unterricht muss in jeder Woche liegen, in der die
    // Vber-Stunde liegt.
    //
    // Hier steht die EINZIGE Definition: Solver, Diagnosemodell, „Lösung
    // verbessern“, „5. Plan prüfen“ und Plan-Editor benutzen sie.
    // =====================================================================
    internal sealed class VberErsteStunde
    {
        /// <summary>Name der Regel, zugleich Kategorie in der Planprüfung.</summary>
        public const string Name = "Vber 1. Stunde";

        /// <summary>Beschriftung der PM-Zeile.</summary>
        public const string PmZeile = "Fächer, die nicht als Unterricht zählen";

        /// <summary>Gilt, wenn die Zeile in PM fehlt; Vorschlag in „9. PM-Parameter bearbeiten“.</summary>
        public const string PmStandard = "UV, Vber, PSF, ufrei";

        /// <summary>
        /// Die Fächer aus der PM-Zeile, wie AusnahmenZwk.Aktuell: ExcelLoader setzt
        /// sie bei jedem Laden neu. Vber zählt nie als Unterricht, auch wenn es dort
        /// fehlt. UV zählt als Unterricht, sobald es dort nicht steht.
        /// </summary>
        public static IReadOnlyList<string> KeinUnterricht { get; private set; } = LiesListe(PmStandard);

        /// <summary>wert = Inhalt der PM-Zeile, null = Zeile fehlt (dann gilt PmStandard).</summary>
        public static void SetzeKeinUnterricht(string? wert) => KeinUnterricht = LiesListe(wert ?? PmStandard);

        private static List<string> LiesListe(string wert) =>
            new[] { "Vber" }
                .Concat(wert.Split(',', ';').Select(t => t.Trim()).Where(t => t.Length > 0))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        private const int Erste = 1;
        private const int Zweite = 2;

        // Eine mögliche Vber-Stunde einer Lehrkraft in einer 1. Stunde.
        private sealed class Fall
        {
            public int Block;
            public string Lehrer = "";
            public int Slot;                                     // die 1. Stunde
            public int SlotZwei;                                 // die 2. Stunde, -1 = gibt es nicht
            public string Woche = "";                            // "A", "B" oder "" (jede Woche)
            public List<int> Unterricht = new List<int>();       // Blöcke, die in der 2. Stunde genügen
        }

        private readonly List<UnterrichtsBlock> _blocks;
        private readonly List<ZeitSlot> _slots;
        private readonly List<Fall> _fälle = new List<Fall>();

        /// <summary>false = keine verplante Vber-Zeile oder keine 1. Stunde im Raster.</summary>
        public bool Aktiv => _fälle.Count > 0;

        public VberErsteStunde(List<UnterrichtsBlock> blocks, List<ZeitSlot> slots)
        {
            _blocks = blocks;
            _slots = slots;

            var vber = new List<(int block, string lehrer)>();
            for (int b = 0; b < blocks.Count; b++)
                foreach (var lehrer in blocks[b].Teile.Where(t => Bereitschaft.IstVber(t.Fach))
                             .Select(t => t.Lehrer).Distinct())
                    if (Hohlstunden.NurVber(blocks[b], lehrer)) vber.Add((b, lehrer));
            if (vber.Count == 0) return;

            var ersteStunden = Enumerable.Range(0, slots.Count).Where(s => slots[s].Stunde == Erste)
                .Select(s => (erste: s,
                              zweite: slots.FindIndex(z => z.WTag == slots[s].WTag && z.Stunde == Zweite)))
                .ToList();

            foreach (var gruppe in vber.GroupBy(v => v.lehrer))
            {
                var unterricht = Enumerable.Range(0, blocks.Count)
                    .Where(c => HatUnterricht(blocks[c], gruppe.Key)).ToList();
                bool mitWochen = unterricht.Any(c => Woche(c) != "");
                foreach (var (b, lehrer) in gruppe)
                {
                    var wochen = Woche(b) != "" ? new[] { Woche(b) }
                        : mitWochen ? new[] { "A", "B" } : new[] { "" };
                    foreach (var (erste, zweite) in ersteStunden)
                        foreach (var w in wochen)
                            _fälle.Add(new Fall
                            {
                                Block = b, Lehrer = lehrer, Slot = erste, SlotZwei = zweite, Woche = w,
                                Unterricht = unterricht.Where(c => Woche(c) == "" || Woche(c) == w).ToList()
                            });
                }
            }
        }

        // „A“, „B“ oder "" (jede Woche)
        private string Woche(int block)
        {
            string w = (_blocks[block].WochenGruppe ?? "").Trim();
            return w == "A" || w == "B" ? w : "";
        }

        private static bool HatUnterricht(UnterrichtsBlock block, string lehrer) =>
            block.Teile.Any(t => t.Lehrer == lehrer && IstUnterricht(t.Fach));

        // Wie bei UV und Vber auch mit laufender Nummer: „PSF“ trifft „PSF1“.
        private static bool IstUnterricht(string? fach) =>
            !KeinUnterricht.Any(name => Bereitschaft.IstFachMitNummer(fach, name));

        private bool Fixiert(int block, int slot) =>
            slot >= 0 && _slots[slot].FixUNrn.Contains(_blocks[block].UNr);

        // =================================================================
        // FERTIGER PLAN
        // =================================================================

        private static bool Verletzt(int[,] belegung, Fall f)
        {
            if (belegung[f.Block, f.Slot] != 1) return false;
            if (f.SlotZwei >= 0)
                foreach (int c in f.Unterricht)
                    if (belegung[c, f.SlotZwei] == 1) return false;
            return true;
        }

        /// <summary>Betrifft eine Änderung in diesem Slot die Regel?</summary>
        public bool Berührt(int slot) => Aktiv && _slots[slot].Stunde <= Zweite;

        /// <summary>
        /// „Lösung verbessern“: Was der Ausgangsplan schon verletzt, bleibt dort erlaubt.
        /// </summary>
        public HashSet<int> VerletzteFälle(int[,] ausgangsplan) =>
            Enumerable.Range(0, _fälle.Count).Where(i => Verletzt(ausgangsplan, _fälle[i])).ToHashSet();

        public bool HältEin(int[,] belegung, HashSet<int> erlaubt)
        {
            for (int i = 0; i < _fälle.Count; i++)
                if (Verletzt(belegung, _fälle[i]) && !erlaubt.Contains(i)) return false;
            return true;
        }

        /// <summary>Verstöße für „5. Plan prüfen“ und den Plan-Editor.</summary>
        public List<PlanValidator.Verletzung> Verstöße(int[,] belegung)
        {
            var liste = new List<PlanValidator.Verletzung>();
            foreach (var g in _fälle.Where(f => Verletzt(belegung, f)).GroupBy(f => (f.Block, f.Lehrer, f.Slot)))
            {
                var f = g.First();
                string tag = _slots[f.Slot].WTag;
                // Fehlt der Unterricht nur in einer der beiden Wochen, steht sie dabei.
                string woche = g.Count() == 1 && f.Woche != "" ? $" ({f.Woche}-Woche)" : "";
                liste.Add(new PlanValidator.Verletzung(
                    Name, tag, Erste, _blocks[f.Block].UNr, f.Lehrer, "Vber",
                    $"{tag}: {InZweiterStunde(belegung, f)}{woche}. Vber in der 1. Stunde ist nur erlaubt, " +
                    "wenn die Lehrkraft in der 2. Stunde Unterricht hat.",
                    BetroffeneUNrn: new List<int> { _blocks[f.Block].UNr }));
            }
            return liste;
        }

        private const string ZweiteFrei = "2. Stunde ist frei";

        private string InZweiterStunde(int[,] belegung, Fall f)
        {
            if (f.SlotZwei < 0) return "Es gibt keine 2. Stunde";
            var fächer = Enumerable.Range(0, _blocks.Count)
                .Where(c => belegung[c, f.SlotZwei] == 1 && (f.Woche == "" || Woche(c) == "" || Woche(c) == f.Woche))
                .SelectMany(c => _blocks[c].Teile.Where(t => t.Lehrer == f.Lehrer).Select(t => t.Fach))
                .Distinct().ToList();
            return fächer.Count == 0 ? ZweiteFrei : $"2. Stunde ist {string.Join("/", fächer)}";
        }

        /// <summary>
        /// Checkup FixUNrn: Ist die 2. Stunde nur noch nicht belegt? Dann können nicht
        /// fixierte Unterrichte sie füllen, an den Fixierungen allein liegt es nicht.
        /// </summary>
        public static bool NochFüllbar(PlanValidator.Verletzung v) =>
            v.Kategorie == Name && v.Details.Contains(ZweiteFrei);

        // =================================================================
        // SOLVER-MODELL
        // =================================================================

        /// <summary>Baut die Regel ein: Vber in der 1. Stunde &lt;= Unterricht in der 2. Stunde.</summary>
        /// <param name="entfällt">Einzelprüfung: true = Regel für diesen Lauf weglassen.</param>
        /// <param name="ausgangsplan">„Lösung verbessern“: Was er verletzt, bleibt erlaubt.</param>
        /// <param name="duldung">
        /// Fix-Relax: Hierhin kommen die Variablen „fixierte Vber-Stunde ohne Unterricht
        /// danach“. Schritt 1 der Suche macht ihre Zahl so klein wie möglich. null = streng.
        /// </param>
        /// <param name="gelockert">Fix-Relax: meldet jede Stelle mit einer solchen Variablen.</param>
        public void BaueModell(
            CpModel model, BoolVar[,] x, bool entfällt = false, int[,]? ausgangsplan = null,
            List<BoolVar>? duldung = null, Action<string>? gelockert = null)
        {
            if (entfällt) return;
            for (int i = 0; i < _fälle.Count; i++)
            {
                var f = _fälle[i];
                if (ausgangsplan != null && Verletzt(ausgangsplan, f)) continue;

                var hier = x[f.Block, f.Slot];
                var danach = f.SlotZwei < 0
                    ? new List<BoolVar>()
                    : f.Unterricht.Select(c => x[c, f.SlotZwei]).ToList();

                if (duldung != null && Fixiert(f.Block, f.Slot))
                {
                    if (f.Unterricht.Any(c => Fixiert(c, f.SlotZwei))) continue;   // eingehalten
                    var ohne = model.NewBoolVar($"vberErste_ohne_{i}");
                    model.Add(ohne <= hier);
                    foreach (var c in danach) model.Add(ohne <= 1 - c);
                    if (danach.Count == 0) model.Add(ohne >= hier);
                    else model.Add(ohne >= hier - LinearExpr.Sum(danach));
                    duldung.Add(ohne);
                    gelockert?.Invoke($"{f.Lehrer}, {_slots[f.Slot].WTag}: UNr {_blocks[f.Block].UNr} fixiert" +
                                      (f.Woche == "" ? "" : $" ({f.Woche}-Woche)"));
                }
                else if (danach.Count == 0) model.Add(hier == 0);
                else model.Add(hier <= LinearExpr.Sum(danach));
            }
        }

        // =================================================================
        // VOR DEM LAUF
        // =================================================================

        /// <summary>
        /// Kann dieser Block in dieser 1. Stunde sicher nicht liegen, weil in der
        /// 2. Stunde kein Unterricht der Lehrkraft möglich ist? Vorsichtig: false
        /// heißt nicht, dass es geht.
        /// </summary>
        public bool Unmöglich(int block, int slot, bool mitFixierungen, bool mitSperren, bool verbotMinus2) =>
            _fälle.Any(f => f.Block == block && f.Slot == slot &&
                            !f.Unterricht.Any(c => KannDanach(c, f, mitFixierungen, mitSperren, verbotMinus2)));

        private bool KannDanach(int c, Fall f, bool mitFixierungen, bool mitSperren, bool verbotMinus2)
        {
            if (f.SlotZwei < 0) return false;
            if (mitFixierungen)
            {
                if (Fixiert(c, f.SlotZwei)) return true;
                // Alle Stunden liegen schon anderswo fest.
                if (_slots.Count(z => z.FixUNrn.Contains(_blocks[c].UNr)) >= _blocks[c].Wst) return false;
                // Die Lehrkraft ist dort mit einer anderen UNr fixiert.
                for (int k = 0; k < _blocks.Count; k++)
                    if (k != c && Woche(k) == "" && Fixiert(k, f.SlotZwei) &&
                        _blocks[k].Teile.Any(t => t.Lehrer == f.Lehrer)) return false;
            }
            if (!mitSperren) return true;

            var slot = _slots[f.SlotZwei];
            if (ZeitwunschUnterricht.Gesperrt(slot, _blocks[c], verbotMinus2)) return false;
            foreach (var t in _blocks[c].Teile)
            {
                if (slot.LehrerWunsch.TryGetValue(t.Lehrer, out int lw) &&
                    (lw == -3 || (verbotMinus2 && lw == -2))) return false;
                foreach (var k in t.Klassen)
                    if (!AusnahmenZwk.Aktuell.IstIgnoriert(_blocks[c], k) &&
                        slot.KlassenWunsch.TryGetValue(k, out int kw) && kw == -3) return false;
            }
            return true;
        }

        /// <summary>Logzeilen vor dem Lauf, dazu fixierte Vber-Stunden, die so nicht liegen können.</summary>
        public void MeldeVorgabe(Action<string>? log, bool verbotMinus2)
        {
            if (log == null || !Aktiv) return;
            log("Vber in der 1. Stunde nur, wenn dieselbe Lehrkraft in der 2. Stunde Unterricht hat. " +
                $"Nicht als Unterricht zählen: {string.Join(", ", KeinUnterricht)}.");

            foreach (var f in _fälle.GroupBy(f => (f.Block, f.Lehrer, f.Slot)).Select(g => g.First()))
                if (Fixiert(f.Block, f.Slot) &&
                    Unmöglich(f.Block, f.Slot, mitFixierungen: true, mitSperren: true, verbotMinus2))
                    log($"  ⚠ UNr {_blocks[f.Block].UNr} (Vber, {f.Lehrer}) ist {_slots[f.Slot].WTag} in der 1. Stunde fixiert, " +
                        "in der 2. Stunde ist dort aber kein Unterricht der Lehrkraft möglich (Sperren oder andere Fixierungen).");
        }
    }
}
