using Google.OrTools.Sat;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Stundenplan_V2
{
    // =====================================================
    // EINSTELLUNGEN FÜR DIE VERBESSERUNG
    // =====================================================
    public class VerbesserungsOptionen
    {
        // SimulatedAnnealing als Default: HillClimbing bricht auf einem
        // Solver-Output praktisch sofort ab (der Plan ist schon ein lokales
        // Optimum der Ein-Tausch-Nachbarschaft) und meldet "keine Verbesserung".
        public VerbesserungsAlgorithmus Algorithmus { get; set; } = VerbesserungsAlgorithmus.SimulatedAnnealing;
        public VerbesserungsZiel Ziel { get; set; } = VerbesserungsZiel.Gesamt;
        public int ZeitlimitSekunden { get; set; } = 60;

        // Einschränkungen
        public HashSet<string> NurLehrer { get; set; } = new(); // leer = alle
        public HashSet<string> NurKlassen { get; set; } = new(); // leer = alle
        public bool FixUNrnRespektieren { get; set; } = true;

        // Simulated Annealing
        // Temperatur skaliert das DELTA zweier Bewertungen, nicht den absoluten
        // Qualitätswert. Ein einzelner Tausch ändert die Straf­summe typisch um
        // Δ≈2–4 (Hohlstunde=1, Std./Tag & -2-Verstoß=2, Bad-Unit & Fächer-Doppel=4).
        // StartTemperatur≈18 gibt exp(-4/18)≈0,8 anfängliche Annahme einer
        // typischen Verschlechterung — echter Temperaturgradient statt Random
        // Walk (bei T=100 wäre exp(-4/100)=0,96 = "nimm fast alles an").
        public double StartTemperatur { get; set; } = 18.0;
        // Abkühlrate an die Iterationszahl N koppeln: Rate = (T_end/T0)^(1/N),
        // Ziel T_end≈1. Gemessen für dieses Modell (~60 s): N≈285 000 Iterationen
        // → Rate = (1/18)^(1/285000) ≈ 0,99999 (T fällt über den GANZEN Lauf auf
        // ~1 statt schon nach ~9 600 Schritten wie bei 0,9997). Ändert sich das
        // Modell oder Zeitlimit, N neu aus dem Log ("Iterationen: N") ablesen und
        // Rate neu bestimmen.
        public double Abkühlrate { get; set; } = 0.99999;

        // LNS
        public int LnsZeitlimitSekunden { get; set; } = 10;   // je Runde
        // Zahl der Unterrichte, die eine Runde neu legt: Startwert, der Lauf passt
        // ihn an die Rechenzeit an (LNS-3).
        public int LnsNachbarschaftsGröße { get; set; } = 30;
    }

    public enum VerbesserungsAlgorithmus
    {
        HillClimbing,
        SimulatedAnnealing,
        LargeNeighborhoodSearch
    }

    public enum VerbesserungsZiel
    {
        Gesamt,
        Hohlstunden,
        SpäteDoppelstunden,
        SpätePädEinheiten,
        Einzelstunden,
        HauptfachSpät
    }

    // =====================================================
    // ERGEBNIS DER VERBESSERUNG
    // =====================================================
    public class VerbesserungsErgebnis
    {
        public int[,] BesteBelegung { get; set; }
        public int AusgangsQualität { get; set; }
        public int EndQualität { get; set; }
        public int Verbesserung => EndQualität - AusgangsQualität;
        public int Iterationen { get; set; }
        public int AkzeptierteVerbesserungen { get; set; }
        public List<string> Log { get; set; } = new();

        /// <summary>
        /// Streng geltende Regeln, die schon der Ausgangsplan verletzt. Nicht
        /// leer = der Lauf wurde nicht gestartet (jeder Tausch wäre ungültig).
        /// </summary>
        public List<string> StartHindernisse { get; } = new();
    }

    // =====================================================
    // FORTSCHRITT (für das Statusfenster, LNS-1)
    // =====================================================
    public class VerbesserungsFortschritt
    {
        public int StartWert { get; init; }
        public int BesterWert { get; init; }
        public int Iterationen { get; init; }
    }

    // =====================================================
    // HAUPT-KLASSE
    // =====================================================
    public static class PlanVerbesserung
    {
        private static Random _rnd = new Random();

        // Meldet den Stand höchstens alle 500 ms: Simulated Annealing schafft
        // mehrere tausend Versuche je Sekunde, die Oberfläche käme nicht nach.
        private sealed class FortschrittsMelder
        {
            private readonly Action<VerbesserungsFortschritt> _ziel;
            private readonly int _startWert;
            private DateTime _nächste = DateTime.MinValue;

            public FortschrittsMelder(Action<VerbesserungsFortschritt> ziel, int startWert)
            {
                _ziel = ziel;
                _startWert = startWert;
            }

            public void Melde(int besterWert, int iterationen, bool sofort = false)
            {
                if (_ziel == null) return;
                var jetzt = DateTime.Now;
                if (!sofort && jetzt < _nächste) return;
                _nächste = jetzt.AddMilliseconds(500);
                _ziel(new VerbesserungsFortschritt
                {
                    StartWert = _startWert,
                    BesterWert = besterWert,
                    Iterationen = iterationen
                });
            }
        }

        // Darf in einem Hintergrund-Thread laufen: 'log' und 'fortschritt' muss der
        // Aufrufer dann selbst auf den UI-Thread bringen. Bei Abbruch endet der
        // Lauf wie am Zeitlimit, das Ergebnis enthält den besten Plan bis dahin.
        public static VerbesserungsErgebnis Verbessere(
            int[,] ausgangsBelegung,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            StundenplanInput input,
            VerbesserungsOptionen optionen,
            Action<string> log,
            Action<VerbesserungsFortschritt> fortschritt = null,
            System.Threading.CancellationToken abbruch = default)
        {
            var ergebnis = new VerbesserungsErgebnis();
            int B = blocks.Count;
            int S = slots.Count;

            // Ausgangsbelegung kopieren
            var belegung = KopiereBelegung(ausgangsBelegung, B, S);

            // Gesamtqualität = Zielfunktion des Solvers (519, 540, 570): Belohnung freier
            // Tage, Strafe Std.-Folge, „Doppel selber Tag“, fehlende NuHos und die
            // Bereitschaften in der 1. Stunde stehen nicht in der angezeigten Qualität
            // und kommen hier dazu.
            var zusatz = new SolverZielZusatz(blocks, slots, input);
            bool mitZusatz = optionen.Ziel == VerbesserungsZiel.Gesamt && zusatz.Aktiv;
            int Bewerte(int[,] plan) =>
                BerechneZiel(plan, blocks, slots, input, optionen.Ziel) +
                (mitZusatz ? zusatz.Berechne(plan) : 0);

            // Ausgangsqualität berechnen
            ergebnis.AusgangsQualität = Bewerte(belegung);
            ergebnis.BesteBelegung   = KopiereBelegung(belegung, B, S);

            log($"Ausgangsqualität: {ergebnis.AusgangsQualität}");
            log($"Algorithmus: {optionen.Algorithmus}, Ziel: {optionen.Ziel}");
            // Rank und Diag zeigen weniger Posten als das Ziel; beide Werte ins Log.
            bool meldeAngezeigte = optionen.Ziel == VerbesserungsZiel.Gesamt &&
                (mitZusatz || AngezeigteQualität(belegung, blocks, slots, input) != ergebnis.AusgangsQualität);
            if (meldeAngezeigte)
                log("Gesamtqualität wie im Solver: mit −2-Wünschen, Spät-Früh, freien Tagen, Std.-Folge, Fächer-Doppelstunden " +
                    "am selben Tag, NuHo-Strafe und Bereitschaften in der 1. Stunde. Ohne diese Posten, " +
                    $"also wie in Rank und Diag angezeigt: {AngezeigteQualität(belegung, blocks, slots, input)}.");

            // Fehlende NuHos vor und nach dem Lauf, wenn sie zum Ziel gehören.
            bool meldeNuHos = NuHoAnalyse.ImZiel(
                input.NuHoSollwertProZeitslot, input.StrafeZuWenigNuHo, input.LehrerStammdaten);
            int FehlendeNuHos(int[,] plan) => NuHoAnalyse.Berechne(plan, blocks, slots, input.LehrerStammdaten,
                input.NuHoSollwertProZeitslot, input.StrafeZuWenigNuHo).FehlendeGesamt;
            if (meldeNuHos) log($"Fehlende NuHos im Ausgangsplan: {FehlendeNuHos(belegung)}");

            // Bereitschaften in der 1. Stunde vor und nach dem Lauf.
            var bereitschaft = new BereitschaftsPlan(Bereitschaft.Aktuell, blocks, slots);
            if (bereitschaft.Aktiv) log($"Ausgangsplan – {bereitschaft.ErgebnisText(belegung)}");

            // Fix-Slots ermitteln
            var fixSlots = new HashSet<(int b, int s)>();
            if (optionen.FixUNrnRespektieren)
            {
                for (int s = 0; s < S; s++)
                    foreach (var unr in slots[s].FixUNrn)
                        for (int b = 0; b < B; b++)
                            if (blocks[b].UNr == unr)
                                fixSlots.Add((b, s));
            }

            // Erlaubte Blöcke ermitteln
            var erlaubteBlöcke = ErmittleErlaubteBlöcke(blocks, optionen);

            log($"Erlaubte Blöcke: {erlaubteBlöcke.Count} von {B}");

            // Streng geltende Regeln (Kollisionen, Sperren, Fixierungen, freie
            // Tage/Stunden, Verbot Bad units): verletzt sie schon der Ausgangsplan,
            // wäre jeder Tausch ungültig. Dann gar nicht erst rechnen, sondern
            // sagen, woran es liegt.
            PrüfeBelegung(belegung, blocks, slots, input, fixSlots, B, S, ergebnis.StartHindernisse);
            PrüfeWünsche(belegung, blocks, slots, input, B, S, ergebnis.StartHindernisse);
            if (ergebnis.StartHindernisse.Count > 0)
            {
                ergebnis.EndQualität = ergebnis.AusgangsQualität;
                log($"Ausgangsplan verletzt {ergebnis.StartHindernisse.Count} streng geltende Vorgabe(n) – " +
                    "so ist keine Verbesserung möglich, der Lauf startet nicht:");
                foreach (var h in ergebnis.StartHindernisse) log("  ❗ " + h);
                return ergebnis;
            }

            // Übrige harte Regeln wie im Solver; Verstöße des Ausgangsplans werden
            // an ihrer Stelle geduldet, dürfen aber nicht schlimmer werden.
            var wächter = new RegelWaechter(belegung, blocks, slots, input);
            log(wächter.Geduldet.Count == 0
                ? "Harte Regeln wie im Solver: Der Ausgangsplan hält alle ein."
                : "Harte Regeln wie im Solver; im Ausgangsplan schon verletzt und geduldet (darf nicht schlimmer werden): " +
                  string.Join(", ", wächter.Geduldet.Select(kv => $"{kv.Key} {kv.Value}×")) + ".");

            // Harte StD-Regeln: nur die, die der Ausgangsplan bereits erfüllt.
            // Muss VOR den Strategien laufen und die Ausgangsbelegung sehen.
            var aktiveStdRegeln = ErmittleAktiveStdRegeln(belegung, blocks, slots, input, B, S, log);

            var melder = new FortschrittsMelder(fortschritt, ergebnis.AusgangsQualität);
            melder.Melde(ergebnis.AusgangsQualität, 0, sofort: true);

            switch (optionen.Algorithmus)
            {
                case VerbesserungsAlgorithmus.HillClimbing:
                    HillClimbing(belegung, ergebnis, blocks, slots, input, optionen,
                        erlaubteBlöcke, fixSlots, aktiveStdRegeln, wächter, Bewerte, B, S, log, melder, abbruch);
                    break;

                case VerbesserungsAlgorithmus.SimulatedAnnealing:
                    SimulatedAnnealing(belegung, ergebnis, blocks, slots, input, optionen,
                        erlaubteBlöcke, fixSlots, aktiveStdRegeln, wächter, Bewerte, B, S, log, melder, abbruch);
                    break;

                case VerbesserungsAlgorithmus.LargeNeighborhoodSearch:
                    LnsImSolverModell(belegung, ergebnis, blocks, slots, input, optionen,
                        erlaubteBlöcke, fixSlots, aktiveStdRegeln, wächter, Bewerte, B, S, log, melder, abbruch);
                    break;
            }

            if (abbruch.IsCancellationRequested)
                log("Lauf vom Nutzer abgebrochen – der beste bis dahin gefundene Plan bleibt erhalten.");
            log($"Endqualität: {ergebnis.EndQualität} " +
                $"(Verbesserung: {ergebnis.Verbesserung:+0;-0;0})");
            if (meldeAngezeigte)
                log("  in Rank und Diag angezeigt: " +
                    $"{AngezeigteQualität(ergebnis.BesteBelegung, blocks, slots, input)}");
            if (meldeNuHos) log($"Fehlende NuHos im Endplan: {FehlendeNuHos(ergebnis.BesteBelegung)}");
            if (bereitschaft.Aktiv) log($"Endplan – {bereitschaft.ErgebnisText(ergebnis.BesteBelegung)}");
            log($"Iterationen: {ergebnis.Iterationen}, " +
                $"Akzeptierte Verbesserungen: {ergebnis.AkzeptierteVerbesserungen}");

            return ergebnis;
        }

        // =====================================================
        // HILL CLIMBING
        // =====================================================
        private static void HillClimbing(
            int[,] belegung,
            VerbesserungsErgebnis ergebnis,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            StundenplanInput input,
            VerbesserungsOptionen optionen,
            List<int> erlaubteBlöcke,
            HashSet<(int, int)> fixSlots,
            Dictionary<string, LehrerStammdaten> aktiveStdRegeln,
            RegelWaechter wächter,
            Func<int[,], int> bewerte,
            int B, int S,
            Action<string> log,
            FortschrittsMelder melder,
            System.Threading.CancellationToken abbruch)
        {
            var deadline = DateTime.Now.AddSeconds(optionen.ZeitlimitSekunden);
            int bestQuality = ergebnis.AusgangsQualität;
            bool verbesserungGefunden = true;

            while (verbesserungGefunden && DateTime.Now < deadline && !abbruch.IsCancellationRequested)
            {
                verbesserungGefunden = false;
                ergebnis.Iterationen++;
                melder.Melde(bestQuality, ergebnis.Iterationen);

                // Alle möglichen Tausche durchprobieren
                var tausche = ErzeugeTausche(belegung, erlaubteBlöcke, fixSlots, B, S);

                foreach (var (b1, s1, b2, s2) in tausche)
                {
                    if (DateTime.Now >= deadline || abbruch.IsCancellationRequested) break;

                    // Tausch durchführen
                    FühreTauschDurch(belegung, b1, s1, b2, s2);

                    // Prüfen ob gültig und besser
                    if (IstGültig(belegung, blocks, slots, input, fixSlots, aktiveStdRegeln,
                            wächter, b1, s1, b2, s2, B, S))
                    {
                        int newQuality = bewerte(belegung);

                        if (newQuality > bestQuality)
                        {
                            bestQuality = newQuality;
                            ergebnis.BesteBelegung = KopiereBelegung(belegung, B, S);
                            ergebnis.AkzeptierteVerbesserungen++;
                            verbesserungGefunden = true;
                            log($"  Verbesserung gefunden: {newQuality}");
                            break; // Neustart mit verbessertem Plan
                        }
                    }

                    // Tausch rückgängig machen
                    FühreTauschDurch(belegung, b1, s1, b2, s2);
                }
            }

            ergebnis.EndQualität = bestQuality;
        }

        // =====================================================
        // SIMULATED ANNEALING
        // =====================================================
        private static void SimulatedAnnealing(
            int[,] belegung,
            VerbesserungsErgebnis ergebnis,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            StundenplanInput input,
            VerbesserungsOptionen optionen,
            List<int> erlaubteBlöcke,
            HashSet<(int, int)> fixSlots,
            Dictionary<string, LehrerStammdaten> aktiveStdRegeln,
            RegelWaechter wächter,
            Func<int[,], int> bewerte,
            int B, int S,
            Action<string> log,
            FortschrittsMelder melder,
            System.Threading.CancellationToken abbruch)
        {
            var deadline = DateTime.Now.AddSeconds(optionen.ZeitlimitSekunden);
            double temperatur = optionen.StartTemperatur;
            int aktuelleQualität = ergebnis.AusgangsQualität;
            int besteQualität    = aktuelleQualität;

            while (DateTime.Now < deadline && !abbruch.IsCancellationRequested)
            {
                ergebnis.Iterationen++;
                melder.Melde(besteQualität, ergebnis.Iterationen);

                // Zufälligen Tausch wählen
                var tausch = WähleZufälligenTausch(belegung, erlaubteBlöcke, fixSlots, B, S);
                if (tausch == null) break;

                var (b1, s1, b2, s2) = tausch.Value;

                FühreTauschDurch(belegung, b1, s1, b2, s2);

                if (IstGültig(belegung, blocks, slots, input, fixSlots, aktiveStdRegeln,
                        wächter, b1, s1, b2, s2, B, S))
                {
                    int neueQualität = bewerte(belegung);
                    int delta = neueQualität - aktuelleQualität;

                    // Akzeptanzkriterium
                    bool akzeptieren = delta > 0 ||
                        _rnd.NextDouble() < Math.Exp(delta / temperatur);

                    if (akzeptieren)
                    {
                        aktuelleQualität = neueQualität;
                        ergebnis.AkzeptierteVerbesserungen++;

                        if (neueQualität > besteQualität)
                        {
                            besteQualität = neueQualität;
                            ergebnis.BesteBelegung = KopiereBelegung(belegung, B, S);
                            log($"  Neue beste Qualität: {besteQualität} (T={temperatur:F1})");
                        }
                    }
                    else
                    {
                        FühreTauschDurch(belegung, b1, s1, b2, s2);
                    }
                }
                else
                {
                    FühreTauschDurch(belegung, b1, s1, b2, s2);
                }

                temperatur *= optionen.Abkühlrate;
                if (temperatur < 0.01) temperatur = 0.01;
            }

            ergebnis.EndQualität = besteQualität;
        }

        // =====================================================
        // LNS IM MODELL DES HAUPTSOLVERS (LNS-2/3)
        // Der Normalfall. Passt der Ausgangsplan nicht in dieses Modell – offene
        // Stunden aus einem Teilplan, geduldete Verstöße –, rechnet der Lauf wie
        // bisher mit dem eigenen Teilmodell, das beides duldet.
        // =====================================================
        private static void LnsImSolverModell(
            int[,] belegung,
            VerbesserungsErgebnis ergebnis,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            StundenplanInput input,
            VerbesserungsOptionen optionen,
            List<int> erlaubteBlöcke,
            HashSet<(int, int)> fixSlots,
            Dictionary<string, LehrerStammdaten> aktiveStdRegeln,
            RegelWaechter wächter,
            Func<int[,], int> bewerte,
            int B, int S,
            Action<string> log,
            FortschrittsMelder melder,
            System.Threading.CancellationToken abbruch)
        {
            var deadline = DateTime.Now.AddSeconds(optionen.ZeitlimitSekunden);

            // „Fix UNrn respektieren“ aus: Das Modell bekommt die Slots ohne Fixierungen.
            var modellSlots = optionen.FixUNrnRespektieren
                ? slots
                : slots.Select(z => new ZeitSlot
                {
                    WTag = z.WTag,
                    Stunde = z.Stunde,
                    BelegteUNrn = z.BelegteUNrn,
                    LehrerWunsch = z.LehrerWunsch,
                    KlassenWunsch = z.KlassenWunsch,
                    UnterrichtWunsch = z.UnterrichtWunsch
                }).ToList();

            // Ganz fixierte Unterrichte kann keine Runde bewegen.
            var kandidaten = erlaubteBlöcke
                .Where(b => Enumerable.Range(0, S).Any(s => belegung[b, s] == 1 && !fixSlots.Contains((b, s))))
                .ToList();
            ergebnis.EndQualität = ergebnis.AusgangsQualität;
            if (kandidaten.Count == 0)
            {
                log("LNS: Kein Unterricht darf verschoben werden (Filter bzw. Fixierungen) – nichts zu tun.");
                return;
            }

            LnsLauf Starte(bool fixRelax)
            {
                var lauf = new LnsLauf(
                    ergebnis.BesteBelegung, blocks, modellSlots, input, optionen, kandidaten,
                    bewerte,
                    plan => PrüfeBelegung(plan, blocks, slots, input, fixSlots, B, S) &&
                            PrüfeWünsche(plan, blocks, slots, input, B, S),
                    log,
                    (wert, runden) => melder.Melde(wert, runden),
                    deadline, _rnd, abbruch);
                StundenplanEngine.VerbessereMitLns(lauf, blocks, modellSlots, input, fixRelax, _ => { });
                return lauf;
            }

            string grund;
            int offen = Enumerable.Range(0, B).Sum(b => Math.Max(0, blocks[b].Wst - wächter.StundenImStart[b]));
            if (offen > 0)
                grund = $"im Ausgangsplan sind {offen} Stunden offen";
            else
            {
                log("LNS: Modell des Hauptsolvers wird aufgebaut …");
                var lns = Starte(fixRelax: false);
                if (!lns.Gestartet && input.FixRelaxBeiFixInfeasible && fixSlots.Count > 0 &&
                    !abbruch.IsCancellationRequested)
                {
                    log("LNS: neuer Versuch mit Fix-Relax (PM) – von Fixierungen verursachte Verstöße werden geduldet.");
                    lns = Starte(fixRelax: true);
                }

                if (lns.Gestartet)
                {
                    ergebnis.BesteBelegung = lns.BesteBelegung;
                    ergebnis.EndQualität = lns.BesterWert;
                    ergebnis.Iterationen = lns.Runden;
                    ergebnis.AkzeptierteVerbesserungen = lns.Verbesserungen;
                    return;
                }
                grund = lns.Hinderungsgrund;
            }

            if (abbruch.IsCancellationRequested) return;
            log($"⚠ LNS kann das Modell des Hauptsolvers hier nicht benutzen: {grund}. " +
                "Der Lauf rechnet mit dem einfachen Teilmodell weiter; es sucht nur nach besseren Doppelstunden.");
            LnsMitTeilmodell(belegung, ergebnis, blocks, slots, input, optionen,
                erlaubteBlöcke, fixSlots, aktiveStdRegeln, wächter, bewerte, B, S, log, melder, abbruch, deadline);
        }

        // =====================================================
        // LNS MIT EIGENEM TEILMODELL (Rückfall, siehe oben)
        // =====================================================
        private const int TeilmodellGröße = 10;   // Zahl freizugebender Unterrichte

        private static void LnsMitTeilmodell(
            int[,] belegung,
            VerbesserungsErgebnis ergebnis,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            StundenplanInput input,
            VerbesserungsOptionen optionen,
            List<int> erlaubteBlöcke,
            HashSet<(int, int)> fixSlots,
            Dictionary<string, LehrerStammdaten> aktiveStdRegeln,
            RegelWaechter wächter,
            Func<int[,], int> bewerte,
            int B, int S,
            Action<string> log,
            FortschrittsMelder melder,
            System.Threading.CancellationToken abbruch,
            DateTime deadline)
        {
            int besteQualität = ergebnis.AusgangsQualität;
            ergebnis.BesteBelegung = KopiereBelegung(belegung, B, S);

            while (DateTime.Now < deadline && !abbruch.IsCancellationRequested)
            {
                ergebnis.Iterationen++;
                melder.Melde(besteQualität, ergebnis.Iterationen);

                // Zufällige Nachbarschaft wählen: n Blöcke freigeben
                int n = Math.Min(TeilmodellGröße, erlaubteBlöcke.Count);
                var freigegebeneBlöcke = erlaubteBlöcke
                    .OrderBy(_ => _rnd.Next())
                    .Take(n)
                    .ToHashSet();

                // OR-Tools Sub-Solver mit fixierten Blöcken
                var neueBelegung = LnsSubSolver(
                    ergebnis.BesteBelegung,
                    blocks, slots, input,
                    freigegebeneBlöcke, fixSlots,
                    aktiveStdRegeln, wächter,
                    optionen.LnsZeitlimitSekunden,
                    B, S, abbruch);

                if (neueBelegung == null)
                {
                    if (abbruch.IsCancellationRequested) break;
                    log($"  Iteration {ergebnis.Iterationen}: keine Lösung gefunden");
                    continue;
                }

                int neueQualität = bewerte(neueBelegung);

                if (neueQualität > besteQualität)
                {
                    besteQualität = neueQualität;
                    ergebnis.BesteBelegung = neueBelegung;
                    ergebnis.AkzeptierteVerbesserungen++;
                    log($"  Iteration {ergebnis.Iterationen}: Verbesserung auf {besteQualität}");

                    // Aktuelle Belegung auf beste setzen
                    for (int b = 0; b < B; b++)
                        for (int s = 0; s < S; s++)
                            belegung[b, s] = ergebnis.BesteBelegung[b, s];
                }
            }

            ergebnis.EndQualität = besteQualität;
        }

        // =====================================================
        // LNS SUB-SOLVER
        // =====================================================
        private static int[,] LnsSubSolver(
            int[,] ausgangsBelegung,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            StundenplanInput input,
            HashSet<int> freigegebeneBlöcke,
            HashSet<(int, int)> fixSlots,
            Dictionary<string, LehrerStammdaten> aktiveStdRegeln,
            RegelWaechter wächter,
            int zeitlimit,
            int B, int S,
            System.Threading.CancellationToken abbruch)
        {
            var model = new CpModel();

            BoolVar[,] x = new BoolVar[B, S];
            for (int b = 0; b < B; b++)
                for (int s = 0; s < S; s++)
                    x[b, s] = model.NewBoolVar($"x_{b}_{s}");

            // Wochenstunden: so viele wie im Ausgangsplan. Bei einem Vollplan ist
            // das Wst; bei einem Teilplan bleiben offene Stunden offen (mit "== Wst"
            // wäre das Teilmodell dort immer unlösbar).
            for (int b = 0; b < B; b++)
                model.Add(LinearExpr.Sum(
                    Enumerable.Range(0, S).Select(s => x[b, s])) == wächter.StundenImStart[b]);

            // Nicht freigegebene Blöcke fixieren
            for (int b = 0; b < B; b++)
            {
                if (freigegebeneBlöcke.Contains(b)) continue;
                for (int s = 0; s < S; s++)
                    model.Add(x[b, s] == ausgangsBelegung[b, s]);
            }

            // Fix-Slots
            foreach (var (fb, fs) in fixSlots)
                model.Add(x[fb, fs] == 1);

            // Lehrerregel (A/B-Wochen-aware)
            for (int s = 0; s < S; s++)
            {
                var map = new Dictionary<string, List<(int b, string wg)>>();
                for (int b = 0; b < B; b++)
                {
                    string wg = (blocks[b].WochenGruppe ?? "").Trim();
                    foreach (var l in blocks[b].Teile.Select(t => t.Lehrer).Distinct())
                    {
                        if (!map.ContainsKey(l)) map[l] = new List<(int, string)>();
                        map[l].Add((b, wg));
                    }
                }
                foreach (var kv in map)
                    for (int i = 0; i < kv.Value.Count; i++)
                        for (int j = i + 1; j < kv.Value.Count; j++)
                        {
                            var (b1, wg1) = kv.Value[i];
                            var (b2, wg2) = kv.Value[j];
                            if ((wg1 == "A" && wg2 == "B") || (wg1 == "B" && wg2 == "A"))
                                continue;
                            model.Add(x[b1, s] + x[b2, s] <= 1);
                        }
            }

            // Klassenregel (KKK-, A/B- UND Klassengruppen-aware)
            ClassConstraint.Add(model, x, blocks, S, input.KlassenGruppen);

            // Sperrslots (-3 immer, -2 wenn Verbot aktiv)
            TimeConstraint.AddBlockedSlots(model, x, blocks, slots, B, S,
                input.VerbotMinus2Verletzungen);

            // Doppelstunden UNr-übergreifend je (Klasse, Fach) — wie im echten
            // Solver (DoppelGruppen): A/B zweispurig, KKK-parallel als eine Stunde.
            // Wird für die große-Pausen-Regel UND die Zielfunktion (frühe/späte
            // Doppel) gemeinsam genutzt, damit die Verbesserung denselben
            // Doppelstundenbegriff wie der Hauptsolver verwendet.
            var doppelGVerb = DoppelGruppen.Baue(model, x, blocks, slots);

            // Alle übrigen harten Regeln des Solvers – Tagesregel, Keine 3 in Folge,
            // Fach pro Klasse und Tag, Doppelstunden-Min/Max, große Pause, späte
            // Doppelstunden, Fachraum, Spät-Früh (-3) – mit Duldung dessen, was der
            // Ausgangsplan schon verletzt. Dieselben Regeln prüft IstGültig.
            wächter.FügeRegelnHinzu(model, x, doppelGVerb, freigegebeneBlöcke, input);

            // free/freeBand werden in getrennten if-Bloecken angelegt. Damit der
            // Freie-Stunden-Block unten die Additivitaets-Kopplung
            // (free + freeBand <= 1) bilden kann, liegen die Referenzen hier im
            // gemeinsamen Scope (bleiben null, falls keine freien Tage aktiv sind).
            BoolVar[,] free = null;
            List<string> lehrerListeFt = null;
            List<string> tageListeFt = null;

            // Freie Tage (FT) – HART für -3 sowie -2 mit aktivem Verbot
            // (analog PlanenIntern; -2 ohne Verbot bleibt weich über die Zielbewertung).
            if (input.ExtraFreieTage != null && input.ExtraFreieTage.Count > 0)
            {
                lehrerListeFt = blocks.SelectMany(b => b.Teile.Select(t => t.Lehrer))
                    .Distinct().ToList();
                tageListeFt = slots.Select(z => z.WTag).Distinct().ToList();

                free = new BoolVar[lehrerListeFt.Count, tageListeFt.Count];
                for (int l = 0; l < lehrerListeFt.Count; l++)
                    for (int day = 0; day < tageListeFt.Count; day++)
                        free[l, day] = model.NewBoolVar($"lns_free_{l}_{day}");

                for (int l = 0; l < lehrerListeFt.Count; l++)
                {
                    string name = lehrerListeFt[l];
                    if (!input.ExtraFreieTage.TryGetValue(name, out int gewünscht) || gewünscht <= 0)
                        continue;

                    bool hatMinus3 = input.LehrerFreiTageMinus3 != null
                                     && input.LehrerFreiTageMinus3.Contains(name);
                    bool hatMinus2 = input.LehrerFreiTageMinus2 != null
                                     && input.LehrerFreiTageMinus2.Contains(name);

                    if (hatMinus3 || (hatMinus2 && input.VerbotMinus2Verletzungen))
                        model.Add(LinearExpr.Sum(
                            Enumerable.Range(0, tageListeFt.Count).Select(day => free[l, day]))
                            >= gewünscht);
                }

                // Vollständig -3-gesperrte Tage zählen nicht als "frei" (analog PlanenIntern)
                for (int l = 0; l < lehrerListeFt.Count; l++)
                {
                    string lehrer = lehrerListeFt[l];
                    for (int day = 0; day < tageListeFt.Count; day++)
                    {
                        string tag = tageListeFt[day];
                        bool istFixFrei = slots
                            .Where(z => z.WTag == tag)
                            .All(z => z.LehrerWunsch.TryGetValue(lehrer, out int lw) && lw == -3);
                        if (istFixFrei)
                            model.Add(free[l, day] == 0);
                    }
                }

                FreeDayConstraint.Add(model, x, free, blocks, slots,
                    lehrerListeFt, tageListeFt, B);
            }

            // Freie Stunden (Teilband) – HART für -3 sowie -2 mit aktivem Verbot
            // (analog PlanenIntern; -2 ohne Verbot bleibt weich über die Zielbewertung).
            if (input.ExtraFreieStunden != null && input.ExtraFreieStunden.Count > 0 &&
                input.FreieStundenBereich != null)
            {
                var lehrerListeFs = blocks.SelectMany(b => b.Teile.Select(t => t.Lehrer))
                    .Distinct().ToList();
                var tageListeFs = slots.Select(z => z.WTag).Distinct().ToList();

                var freeBand = new BoolVar[lehrerListeFs.Count, tageListeFs.Count];
                for (int l = 0; l < lehrerListeFs.Count; l++)
                    for (int day = 0; day < tageListeFs.Count; day++)
                        freeBand[l, day] = model.NewBoolVar($"lns_freeBand_{l}_{day}");

                for (int l = 0; l < lehrerListeFs.Count; l++)
                {
                    string name = lehrerListeFs[l];
                    if (!input.ExtraFreieStunden.TryGetValue(name, out int gewünscht) || gewünscht <= 0)
                        continue;
                    if (!input.FreieStundenBereich.TryGetValue(name, out var bereich))
                        continue;

                    bool hatMinus3 = input.LehrerFreieStundenMinus3 != null
                                     && input.LehrerFreieStundenMinus3.Contains(name);
                    bool hatMinus2 = input.LehrerFreieStundenMinus2 != null
                                     && input.LehrerFreieStundenMinus2.Contains(name);

                    if (hatMinus3 || (hatMinus2 && input.VerbotMinus2Verletzungen))
                        model.Add(LinearExpr.Sum(
                            Enumerable.Range(0, tageListeFs.Count).Select(day => freeBand[l, day]))
                            >= gewünscht);

                    // ZWL-Additivitaet: beruehrt das Band an einem Tag AUCH NUR
                    // EINE per ZWL (-3) gesperrte Stunde (oder existiert das Band
                    // an dem Tag gar nicht), zaehlt dieser Tag NICHT als frei
                    // gewaehltes Band -> freeBand = 0. Das Band kommt so strikt
                    // zusaetzlich zu den ZWL-Sperren. Frueher stand hier .All
                    // (nur ein KOMPLETT -3-gesperrtes Band schloss den Tag aus);
                    // dadurch rechnete der LNS-Lauf teilgesperrte Tage faelschlich
                    // als Band-Tag an. Jetzt .Any, identisch zu PlanenIntern.
                    for (int day = 0; day < tageListeFs.Count; day++)
                    {
                        string tag = tageListeFs[day];
                        var bandSlots = slots
                            .Where(z => z.WTag == tag && z.Stunde >= bereich.von && z.Stunde <= bereich.bis)
                            .ToList();
                        if (bandSlots.Count == 0)
                        {
                            model.Add(freeBand[l, day] == 0);
                            continue;
                        }
                        bool bandBeruehrtZwlFrei = bandSlots.Any(z =>
                            z.LehrerWunsch.TryGetValue(name, out int lw) && lw == -3);
                        if (bandBeruehrtZwlFrei)
                            model.Add(freeBand[l, day] == 0);
                    }

                    // Additivitaet zu den freien Tagen: ein Tag darf nicht zugleich
                    // als freier Tag UND als freies Band zaehlen, sonst erfuellt der
                    // Solver den Bandwunsch gratis ueber einen ohnehin freien Tag.
                    // Nur moeglich, wenn der FreeDay-Block oben aktiv war und
                    // dieselbe Lehrer-/Tage-Herleitung nutzt (gleiche blocks/slots)
                    // -> Dimensionen deckungsgleich, Index l gilt in beiden Arrays.
                    // Identische Haerte wie PlanenIntern (free[l,day]+freeBand[l,day]<=1).
                    if (free != null &&
                        free.GetLength(0) == lehrerListeFs.Count &&
                        free.GetLength(1) == tageListeFs.Count)
                    {
                        for (int day = 0; day < tageListeFs.Count; day++)
                            model.Add(free[l, day] + freeBand[l, day] <= 1);
                    }
                }

                FreeHourConstraint.Add(model, x, freeBand, blocks, slots,
                    lehrerListeFs, tageListeFs, input.FreieStundenBereich, B);
            }

            // Verbot Bad units – harte Sperre später päd. Einheiten je Lehrer.
            if (input.LehrerStammdaten != null)
            {
                var verbotBadLehrer = new HashSet<string>(input.LehrerStammdaten
                    .Where(kv => kv.Value != null && kv.Value.VerbotBadUnits)
                    .Select(kv => kv.Key));
                if (verbotBadLehrer.Count > 0)
                    PlanBewertung.AddVerbotBadUnits(model, x, blocks, slots, verbotBadLehrer);
            }

            // Zielfunktion – Hohlstunden und Doppelstunden minimieren
            var earlyVars = new List<BoolVar>();
            var lateVars  = new List<BoolVar>();

            // Frühe/späte Doppelstunden aus den (Klasse,Fach)-Gruppen (oben
            // gebaut) — identisch zum Solver-Ziel. Früh/Spät-Grenze wie dort:
            // erste Stunde <= 5 = früh.
            foreach (var g in doppelGVerb.Gruppen)
                for (int s = 0; s < S - 1; s++)
                {
                    if (g.D[s] == null) continue;
                    if (slots[s].Stunde <= 5) earlyVars.Add(g.D[s]);
                    else lateVars.Add(g.D[s]);
                }

            // Harte StD-Regeln (Sheet StD): dieselbe Formulierung wie im echten
            // Solver und im Diagnosemodell. Das Teilmodell hat ein volles
            // x[B,S] mit fixierten nicht freigegebenen Bloecken, die Methode
            // passt also unveraendert.
            if (aktiveStdRegeln != null && aktiveStdRegeln.Count > 0)
                StundenplanEngine.AddHarteStdRegeln(model, x, blocks, slots, B, S, aktiveStdRegeln);

            var qualExpr = LinearExpr.Sum(earlyVars)
                - LinearExpr.Sum(lateVars) * input.GewichtSpäteDoppel;
            model.Maximize(qualExpr);

            var solver = new CpSolver();
            solver.StringParameters =
                $"max_time_in_seconds:{zeitlimit} num_search_workers:4";

            // Abbruch auch mitten in einer Runde: StopSearch wirkt nur auf einen
            // laufenden Solve, deshalb zusätzlich die Prüfung davor.
            using var abbruchReg = abbruch.Register(() =>
            {
                try { solver.StopSearch(); } catch { /* Runde bereits beendet */ }
            });
            if (abbruch.IsCancellationRequested) return null;

            var status = solver.Solve(model);
            if (status != CpSolverStatus.Optimal && status != CpSolverStatus.Feasible)
                return null;

            var result = new int[B, S];
            for (int b = 0; b < B; b++)
                for (int s = 0; s < S; s++)
                    result[b, s] = (int)solver.Value(x[b, s]);

            return result;
        }

        // =====================================================
        // HILFSMETHODEN
        // =====================================================

        private static List<int> ErmittleErlaubteBlöcke(
            List<UnterrichtsBlock> blocks,
            VerbesserungsOptionen optionen)
        {
            var result = new List<int>();
            for (int b = 0; b < blocks.Count; b++)
            {
                var block = blocks[b];

                // Lehrer-Filter
                if (optionen.NurLehrer.Count > 0 &&
                    !block.Teile.Any(t => optionen.NurLehrer.Contains(t.Lehrer)))
                    continue;

                // Klassen-Filter
                if (optionen.NurKlassen.Count > 0 &&
                    !block.Teile.Any(t =>
                        t.Klassen.Any(k => optionen.NurKlassen.Contains(k))))
                    continue;

                result.Add(b);
            }
            return result;
        }

        private static List<(int b1, int s1, int b2, int s2)> ErzeugeTausche(
            int[,] belegung,
            List<int> erlaubteBlöcke,
            HashSet<(int, int)> fixSlots,
            int B, int S)
        {
            var tausche = new List<(int, int, int, int)>();

            foreach (int b1 in erlaubteBlöcke)
            {
                for (int s1 = 0; s1 < S; s1++)
                {
                    if (belegung[b1, s1] != 1) continue;
                    if (fixSlots.Contains((b1, s1))) continue;

                    foreach (int b2 in erlaubteBlöcke)
                    {
                        for (int s2 = s1 + 1; s2 < S; s2++)
                        {
                            if (belegung[b2, s2] != 1) continue;
                            if (fixSlots.Contains((b2, s2))) continue;
                            if (b1 == b2 && s1 == s2) continue;

                            tausche.Add((b1, s1, b2, s2));
                        }
                    }
                }
            }

            // Zufällig mischen für Diversität
            return tausche.OrderBy(_ => _rnd.Next()).ToList();
        }

        private static (int b1, int s1, int b2, int s2)? WähleZufälligenTausch(
            int[,] belegung,
            List<int> erlaubteBlöcke,
            HashSet<(int, int)> fixSlots,
            int B, int S)
        {
            // Alle belegten Slots der erlaubten Blöcke sammeln
            var belegteSlots = new List<(int b, int s)>();
            foreach (int b in erlaubteBlöcke)
                for (int s = 0; s < S; s++)
                    if (belegung[b, s] == 1 && !fixSlots.Contains((b, s)))
                        belegteSlots.Add((b, s));

            if (belegteSlots.Count < 2) return null;

            int idx1 = _rnd.Next(belegteSlots.Count);
            int idx2 = _rnd.Next(belegteSlots.Count - 1);
            if (idx2 >= idx1) idx2++;

            var (b1, s1) = belegteSlots[idx1];
            var (b2, s2) = belegteSlots[idx2];

            return (b1, s1, b2, s2);
        }

        private static void FühreTauschDurch(int[,] belegung, int b1, int s1, int b2, int s2)
        {
            // Echter Slot-Tausch: Block b1 wechselt von s1 nach s2,
            // Block b2 wechselt von s2 nach s1. Selbst-invers, weil
            // zweimaliges Aufrufen den Ursprungszustand wiederherstellt.
            int tmp1 = belegung[b1, s1];
            belegung[b1, s1] = belegung[b1, s2];
            belegung[b1, s2] = tmp1;

            int tmp2 = belegung[b2, s2];
            belegung[b2, s2] = belegung[b2, s1];
            belegung[b2, s1] = tmp2;
        }

        // =====================================================
        // GÜLTIGKEIT EINES TAUSCHS
        // Reihenfolge nach Aufwand: Kollisionen und Sperren verwerfen die meisten
        // Tausche, danach die geduldeten Solver-Regeln (RegelWaechter, nur die
        // betroffenen Stellen), zuletzt die Regeln über die ganze Woche.
        // =====================================================
        private static bool IstGültig(
            int[,] belegung,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            StundenplanInput input,
            HashSet<(int, int)> fixSlots,
            Dictionary<string, LehrerStammdaten> aktiveStdRegeln,
            RegelWaechter wächter,
            int b1, int s1, int b2, int s2,
            int B, int S)
        {
            return PrüfeBelegung(belegung, blocks, slots, input, fixSlots, B, S)
                && wächter.TauschErlaubt(belegung, b1, s1, b2, s2)
                && PrüfeWünsche(belegung, blocks, slots, input, B, S)
                // Harte StD-Regeln (Sheet StD): nur fuer die Lehrer, deren
                // Ausgangsplan sie schon erfuellt hat — siehe ErmittleAktiveStdRegeln.
                && ErfülltHarteStdRegeln(belegung, blocks, slots, aktiveStdRegeln, B, S);
        }

        // STRENG geltende Regeln je Slot: Lehrer-/Klassenkollision, Sperren,
        // Fixierungen. Ohne 'gründe' bricht die Prüfung beim ersten Verstoß ab
        // (Tauschprüfung); mit 'gründe' werden alle gesammelt (Ausgangsplan).
        private static bool PrüfeBelegung(
            int[,] belegung,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            StundenplanInput input,
            HashSet<(int, int)> fixSlots,
            int B, int S,
            List<string> gründe = null)
        {
            bool ok = true;

            // Lehrerregel (A/B-Wochen-aware)
            for (int s = 0; s < S; s++)
            {
                // Lehrer → Liste (Block-Index, Wochengruppe)
                var lehrer = new Dictionary<string, List<(int b, string wg)>>();
                for (int b = 0; b < B; b++)
                {
                    if (belegung[b, s] != 1) continue;
                    string wg = (blocks[b].WochenGruppe ?? "").Trim();
                    foreach (var t in blocks[b].Teile.Select(x => x.Lehrer).Distinct())
                    {
                        if (!lehrer.ContainsKey(t)) lehrer[t] = new List<(int, string)>();
                        lehrer[t].Add((b, wg));
                    }
                }
                foreach (var kv in lehrer.Where(x => x.Value.Count > 1))
                    for (int i = 0; i < kv.Value.Count; i++)
                        for (int j = i + 1; j < kv.Value.Count; j++)
                        {
                            var (b1, wg1) = kv.Value[i];
                            var (b2, wg2) = kv.Value[j];
                            bool ab = (wg1 == "A" && wg2 == "B") || (wg1 == "B" && wg2 == "A");
                            if (ab) continue;
                            if (gründe == null) return false;
                            ok = false;
                            Vermerke(gründe, $"Lehrkraft {kv.Key} doppelt belegt, {Wann(slots[s])}: " +
                                             $"UNr {blocks[b1].UNr} und {blocks[b2].UNr}");
                        }
            }

            // Klassenregel (KKK-, A/B- UND Klassengruppen-aware)
            var gruppenChk = input.KlassenGruppen ?? KlassenGruppen.Leer;
            for (int s = 0; s < S; s++)
            {
                // Baustein → Liste (Block-Index, KKK, Wochengruppe).
                // Ohne definierte Gruppen ist jeder Klassen-Token sein eigener
                // Baustein — dann exakt die fruehere Token-Pruefung.
                var klassen = new Dictionary<string, List<(int b, string kkk, string wg)>>();
                for (int b = 0; b < B; b++)
                {
                    if (belegung[b, s] != 1) continue;
                    string kkk = (blocks[b].KKK ?? "").Trim();
                    string wg  = (blocks[b].WochenGruppe ?? "").Trim();
                    foreach (var k in gruppenChk.AtomeDesBlocks(blocks[b]))
                    {
                        if (!klassen.ContainsKey(k))
                            klassen[k] = new List<(int, string, string)>();
                        klassen[k].Add((b, kkk, wg));
                    }
                }
                foreach (var kv in klassen.Where(x => x.Value.Count > 1))
                {
                    var liste = kv.Value;
                    for (int i = 0; i < liste.Count; i++)
                        for (int j = i + 1; j < liste.Count; j++)
                        {
                            var (b1, k1, wg1) = liste[i];
                            var (b2, k2, wg2) = liste[j];
                            // gleicher Block (mehrere Teile mit derselben Klasse) → OK
                            if (b1 == b2) continue;
                            // gleiches nicht-leeres KKK → OK
                            if (!string.IsNullOrEmpty(k1) && k1 == k2) continue;
                            // A↔B-Woche → OK
                            if ((wg1 == "A" && wg2 == "B") || (wg1 == "B" && wg2 == "A")) continue;
                            if (gründe == null) return false;
                            ok = false;
                            Vermerke(gründe, $"Klasse {kv.Key} doppelt belegt, {Wann(slots[s])}: " +
                                             $"UNr {blocks[b1].UNr} und {blocks[b2].UNr}");
                        }
                }
            }

            // Sperrslots (-3 immer, -2 wenn Verbot aktiv)
            for (int b = 0; b < B; b++)
                for (int s = 0; s < S; s++)
                {
                    if (belegung[b, s] != 1) continue;
                    if (ZeitwunschUnterricht.Gesperrt(slots[s], blocks[b], input.VerbotMinus2Verletzungen))
                    {
                        if (gründe == null) return false;
                        ok = false;
                        Vermerke(gründe, $"UNr {blocks[b].UNr} liegt {Wann(slots[s])}, dort ist sie laut ZWU gesperrt " +
                                         $"({ZeitwunschUnterricht.Wert(slots[s], blocks[b])})");
                    }
                    foreach (var t in blocks[b].Teile)
                    {
                        if (slots[s].LehrerWunsch.TryGetValue(t.Lehrer, out int lw) &&
                            (lw == -3 || (input.VerbotMinus2Verletzungen && lw == -2)))
                        {
                            if (gründe == null) return false;
                            ok = false;
                            Vermerke(gründe, $"UNr {blocks[b].UNr} liegt {Wann(slots[s])}, dort ist {t.Lehrer} laut ZWL gesperrt ({lw})");
                        }
                        foreach (var k in t.Klassen)
                        {
                            // Ausnahmen ZWK: -3-Sperre dieser Klasse ist für die
                            // betreffenden Fächer (block-weit) abgeschaltet.
                            if (AusnahmenZwk.Aktuell.IstIgnoriert(blocks[b], k))
                                continue;
                            if (slots[s].KlassenWunsch.TryGetValue(k, out int kw) && kw == -3)
                            {
                                if (gründe == null) return false;
                                ok = false;
                                Vermerke(gründe, $"UNr {blocks[b].UNr} liegt {Wann(slots[s])}, dort ist Klasse {k} laut ZWK gesperrt");
                            }
                        }
                    }
                }

            // Fix-Slots
            foreach (var (fb, fs) in fixSlots)
                if (belegung[fb, fs] != 1)
                {
                    if (gründe == null) return false;
                    ok = false;
                    Vermerke(gründe, $"UNr {blocks[fb].UNr} ist laut „Fix UNrn“ {Wann(slots[fs])} fixiert, liegt dort im Ausgangsplan aber nicht");
                }

            return ok;
        }

        // STRENG geltende Regeln über die ganze Woche: freie Tage, freie Stunden
        // (Band), Verbot Bad units. 'gründe' wie bei PrüfeBelegung.
        private static bool PrüfeWünsche(
            int[,] belegung,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            StundenplanInput input,
            int B, int S,
            List<string> gründe = null)
        {
            bool ok = true;

            // Der Solver stellt die Forderungen nur an Lehrkräfte, die im Plan
            // vorkommen (lehrerListe in PlanenIntern).
            var lehrerImPlan = new HashSet<string>();
            foreach (var block in blocks)
                foreach (var t in block.Teile)
                    lehrerImPlan.Add(t.Lehrer);

            // Freie Tage (FT): geforderte Anzahl ganz freier Tage je Lehrer.
            // HART für -3 sowie -2 mit aktivem Verbot (analog PlanenIntern).
            // -2 ohne Verbot bleibt weich (über BerechneMinus2Strafe).
            if (input.ExtraFreieTage != null && input.ExtraFreieTage.Count > 0)
            {
                var tageListeFt = slots.Select(z => z.WTag).Distinct().ToList();

                // Belegte (Lehrer, Tag)-Kombinationen einmal sammeln
                var belegtLehrerTag = new HashSet<(string lehrer, string tag)>();
                for (int b = 0; b < B; b++)
                    for (int s = 0; s < S; s++)
                    {
                        if (belegung[b, s] != 1) continue;
                        string tag = slots[s].WTag;
                        foreach (var t in blocks[b].Teile)
                            belegtLehrerTag.Add((t.Lehrer, tag));
                    }

                foreach (var kv in input.ExtraFreieTage)
                {
                    int gefordert = kv.Value;
                    if (gefordert <= 0) continue;
                    string name = kv.Key;
                    if (!lehrerImPlan.Contains(name)) continue;   // unterrichtet hier nicht

                    bool hatMinus3 = input.LehrerFreiTageMinus3 != null
                                     && input.LehrerFreiTageMinus3.Contains(name);
                    bool hatMinus2 = input.LehrerFreiTageMinus2 != null
                                     && input.LehrerFreiTageMinus2.Contains(name);
                    bool hart = hatMinus3 || (hatMinus2 && input.VerbotMinus2Verletzungen);
                    if (!hart) continue;

                    // Ein per ZWL (-3) komplett gesperrter Tag zählt wie im Solver
                    // NICHT als freier Tag (istFixFrei in PlanenIntern).
                    int freieTage = tageListeFt.Count(tag =>
                        !belegtLehrerTag.Contains((name, tag)) &&
                        !slots.Where(z => z.WTag == tag).All(z =>
                            z.LehrerWunsch.TryGetValue(name, out int lw) && lw == -3));
                    if (freieTage < gefordert)
                    {
                        if (gründe == null) return false;
                        ok = false;
                        Vermerke(gründe, $"Freie Tage von {name}: gefordert {gefordert}, vorhanden {freieTage} " +
                                         "(komplett ZWL-gesperrte Tage zählen nicht)");
                    }
                }
            }

            // Freie Stunden (Teilband): HART für -3 sowie -2 mit aktivem Verbot.
            if (input.ExtraFreieStunden != null && input.ExtraFreieStunden.Count > 0 &&
                input.FreieStundenBereich != null)
            {
                var tageListeFs = slots.Select(z => z.WTag).Distinct().ToList();

                foreach (var kv in input.ExtraFreieStunden)
                {
                    int gefordert = kv.Value;
                    if (gefordert <= 0) continue;
                    string name = kv.Key;
                    if (!input.FreieStundenBereich.TryGetValue(name, out var bereich)) continue;
                    if (!lehrerImPlan.Contains(name)) continue;   // unterrichtet hier nicht

                    bool hatMinus3 = input.LehrerFreieStundenMinus3 != null
                                     && input.LehrerFreieStundenMinus3.Contains(name);
                    bool hatMinus2 = input.LehrerFreieStundenMinus2 != null
                                     && input.LehrerFreieStundenMinus2.Contains(name);
                    bool hart = hatMinus3 || (hatMinus2 && input.VerbotMinus2Verletzungen);
                    if (!hart) continue;

                    // FS (465–467): Band-Tage zusaetzlich zu den harten freien Tagen (wie das Modell).
                    int harteFt = FreieStunden.HarteFreieTage(name, input.ExtraFreieTage,
                        input.LehrerFreiTageMinus2, input.LehrerFreiTageMinus3, input.VerbotMinus2Verletzungen);
                    int freieBandTage = FreieStunden.ZaehleFreieBandTageZusaetzlich(
                        name, belegung, blocks, slots, tageListeFs, bereich.von, bereich.bis, harteFt);
                    if (freieBandTage < gefordert)
                    {
                        if (gründe == null) return false;
                        ok = false;
                        Vermerke(gründe, $"Freie Stunden von {name} (Band {FreieStunden.FormatBereich(bereich.von, bereich.bis)}): " +
                                         $"gefordert {gefordert} Tag(e), vorhanden {freieBandTage}");
                    }
                }
            }

            // Verbot Bad units: gesperrte Lehrer dürfen keine späten päd.
            // Einheiten haben (harte Sperre, identische Zählung wie im Solver).
            if (input.LehrerStammdaten != null)
            {
                var verbotBadLehrer = input.LehrerStammdaten
                    .Where(kv => kv.Value != null && kv.Value.VerbotBadUnits)
                    .Select(kv => kv.Key)
                    .ToHashSet();
                if (verbotBadLehrer.Count > 0)
                {
                    var badJeLehrer = PlanBewertung.SpaetePaedEinheitenJeLehrer(belegung, blocks, slots, nurNichtFixiert: true);
                    foreach (var lehrer in verbotBadLehrer)
                        if (badJeLehrer.TryGetValue(lehrer, out int anzahl) && anzahl > 0)
                        {
                            if (gründe == null) return false;
                            ok = false;
                            Vermerke(gründe, $"Verbot Bad units: {lehrer} hat {anzahl} späte päd. Einheit(en)");
                        }
                }
            }

            return ok;
        }

        private static string Wann(ZeitSlot slot) => $"{slot.WTag} {slot.Stunde}. Std.";

        // Jede Meldung nur einmal (ein Block kann mehrere gleiche Teile haben).
        private static void Vermerke(List<string> gründe, string text)
        {
            if (!gründe.Contains(text)) gründe.Add(text);
        }

        // =====================================================
        // HARTE StD-REGELN (Sheet StD, Spalten "... hart")
        //
        // HillClimbing und SimulatedAnnealing gehen nicht ueber CP-SAT, sondern
        // tauschen und fragen IstGültig. Die Regeln muessen hier also auf der
        // Belegung nachgerechnet werden. Die Muster sind BEWUSST 1:1 aus den
        // Modellformulierungen in StundenplanEngine.PlanenIntern uebernommen —
        // insbesondere gilt: "Hohlstunde" ist JEDER freie Slot zwischen der
        // ersten und der letzten Stunde des Tages (vorher/rest im Modell), dazu
        // jede Vber-Stunde, auch am Rand (Hohlstunden.cs). Eine
        // Luecke von zwei Stunden zaehlt zwei Hohlstunden und zusaetzlich eine
        // Doppel-Hohlstunde. (Frueher zaehlte der Solver nur einzelne Luecken;
        // diese Pruefung war dabei stehen geblieben.)
        // Der LNS-Zweig braucht das nicht: sein Teilmodell bekommt die echten
        // Constraints ueber StundenplanEngine.AddHarteStdRegeln.
        // =====================================================

        // Welche harten Regeln gelten fuer diesen Lauf? Nur die, die der
        // AUSGANGSPLAN schon erfuellt. Sonst wuerde IstGültig jeden Zug
        // ablehnen und der Lauf liefe wirkungslos durch — etwa bei einem Plan
        // aus "Gesichert", der vor dem Setzen der Flags entstanden ist, oder
        // nach einer Handaenderung im Planeditor (der die Regeln nicht kennt).
        private static Dictionary<string, LehrerStammdaten> ErmittleAktiveStdRegeln(
            int[,] belegung,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            StundenplanInput input,
            int B, int S,
            Action<string> log)
        {
            var aktiv = new Dictionary<string, LehrerStammdaten>();
            if (input.LehrerStammdaten == null) return aktiv;

            var flags = new (string name, Func<LehrerStammdaten, bool> ist, Action<LehrerStammdaten, bool> setze)[]
            {
                ("Hohlmax Woche hart", x => x.HohlWocheHart,    (x, an) => x.HohlWocheHart = an),
                ("Folge hart",         x => x.FolgeHart,        (x, an) => x.FolgeHart = an),
                ("Std./Tag hart",      x => x.StdTagHart,       (x, an) => x.StdTagHart = an),
                ("DoppelHohl hart",    x => x.DoppelHohlHart,   (x, an) => x.DoppelHohlHart = an),
                ("DreifachHohl hart",  x => x.DreifachHohlHart, (x, an) => x.DreifachHohlHart = an)
            };

            int uebersprungen = 0;
            foreach (var kv in input.LehrerStammdaten)
            {
                var sd = kv.Value;
                if (sd == null || !sd.HatHarteRegel) continue;

                // Jede Regel einzeln: nur die verletzte entfällt für diesen Lauf,
                // die übrigen Regeln derselben Lehrkraft gelten weiter.
                var gilt = sd.Kopie();
                var verletzt = new List<string>();
                foreach (var flag in flags.Where(f => f.ist(sd)))
                {
                    var probe = sd.Kopie();
                    foreach (var f in flags) f.setze(probe, f.name == flag.name);
                    if (ErfülltHarteStdRegeln(belegung, blocks, slots, probe, B, S)) continue;
                    flag.setze(gilt, false);
                    verletzt.Add(flag.name);
                }

                if (verletzt.Count > 0)
                {
                    uebersprungen++;
                    log($"Ausgangsplan verletzt bei {sd.Name} schon: {string.Join(", ", verletzt)} " +
                        "→ für diesen Lauf ignoriert.");
                }
                if (gilt.HatHarteRegel) aktiv[kv.Key] = gilt;
            }

            if (aktiv.Count > 0 || uebersprungen > 0)
                log($"Harte StD-Regeln: werden für {aktiv.Count} Lehrkräfte eingehalten" +
                    (uebersprungen > 0 ? $"; bei {uebersprungen} Lehrkräften entfallen einzelne Regeln (s. o.)." : "."));
            return aktiv;
        }

        private static bool ErfülltHarteStdRegeln(
            int[,] belegung,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            Dictionary<string, LehrerStammdaten> aktiveStdRegeln,
            int B, int S)
        {
            if (aktiveStdRegeln == null || aktiveStdRegeln.Count == 0) return true;
            foreach (var kv in aktiveStdRegeln)
                if (!ErfülltHarteStdRegeln(belegung, blocks, slots, kv.Value, B, S))
                    return false;
            return true;
        }

        // Prueft die harten Regeln EINES Lehrers gegen die Belegung.
        private static bool ErfülltHarteStdRegeln(
            int[,] belegung,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            LehrerStammdaten sd,
            int B, int S)
        {
            if (sd == null || !sd.HatHarteRegel) return true;

            var lehrerBlöcke = Enumerable.Range(0, B)
                .Where(b => blocks[b].Teile.Any(t => t.Lehrer == sd.Name))
                .ToList();
            if (lehrerBlöcke.Count == 0) return true;
            var unterrichtsBlöcke = lehrerBlöcke
                .Where(b => !Hohlstunden.NurVber(blocks[b], sd.Name)).ToList();
            bool hatVber = unterrichtsBlöcke.Count < lehrerBlöcke.Count;

            var tage = slots.Select(s => s.WTag).Distinct().ToList();
            int hohlWoche = 0;

            foreach (var tag in tage)
            {
                var tagesSlots = Enumerable.Range(0, S)
                    .Where(s => slots[s].WTag == tag)
                    .OrderBy(s => slots[s].Stunde)
                    .ToList();
                if (tagesSlots.Count < 2) continue; // wie im Modell

                int n = tagesSlots.Count;
                var u = new bool[n];
                for (int si = 0; si < n; si++)
                {
                    int sIdx = tagesSlots[si];
                    u[si] = lehrerBlöcke.Any(b => belegung[b, sIdx] == 1);
                }

                if (sd.HohlWocheHart || sd.DoppelHohlHart || sd.DreifachHohlHart)
                {
                    var unterricht = !hatVber ? u : tagesSlots
                        .Select(sIdx => unterrichtsBlöcke.Any(b => belegung[b, sIdx] == 1)).ToArray();
                    foreach (var (_, länge) in Hohlstunden.Folgen(Hohlstunden.JePlatz(u, unterricht)))
                    {
                        hohlWoche += länge;
                        if (sd.DoppelHohlHart && länge == 2) return false;
                        if (sd.DreifachHohlHart && länge >= 3) return false;
                    }
                }

                if (sd.StdTagHart)
                {
                    int cnt = u.Count(v => v);
                    if (cnt >= 1 && sd.StdTagMin.HasValue && cnt < sd.StdTagMin.Value) return false;
                    if (sd.StdTagMax.HasValue && cnt > sd.StdTagMax.Value) return false;
                }

                if (sd.FolgeHart && sd.StdFolge.HasValue)
                {
                    int limit = sd.StdFolge.Value;
                    for (int si = 0; si <= n - (limit + 1); si++)
                    {
                        bool alleBelegt = true;
                        for (int k = si; k <= si + limit && alleBelegt; k++)
                            alleBelegt = u[k];
                        if (alleBelegt) return false;
                    }
                }
            }

            if (sd.HohlWocheHart && sd.HohlStdMax.HasValue && hohlWoche > sd.HohlStdMax.Value)
                return false;

            return true;
        }

        // Die Qualität, wie „4. Plan bewerten“, Rank und Diag sie zeigen.
        private static int AngezeigteQualität(
            int[,] belegung,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            StundenplanInput input)
        {
            return PlanBewertung.Berechne(belegung, blocks, slots,
                input.GewichtFrüheDoppel,
                input.GewichtSpäteDoppel,
                input.GewichtSpätePädEinheiten,
                input.StrafeHohlstunde,
                input.StrafeDoppelHohlstunde,
                input.StrafeDreifachHohlstunde,
                input.StrafeEinzelstunde,
                input.StrafeSpäteLkStunden,
                input.StrafeHauptfachSpät,
                input.HauptfachSpätAnteilProzent,
                input.LehrerStammdaten,
                grenzeSpäteLk: input.GrenzeSpäteLk).Quality;
        }

        private static int BerechneZiel(
            int[,] belegung,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            StundenplanInput input,
            VerbesserungsZiel ziel)
        {
            switch (ziel)
            {
                case VerbesserungsZiel.Gesamt:
                    return AngezeigteQualität(belegung, blocks, slots, input)
                        - BerechneMinus2Strafe(belegung, blocks, slots, input)
                        - BerechneSpätFrühHartStrafe(belegung, blocks, slots, input);

                case VerbesserungsZiel.SpäteDoppelstunden:
                    return -PlanBewertung.Berechne(belegung, blocks, slots, 1, 1, 0).Late;

                case VerbesserungsZiel.SpätePädEinheiten:
                    return -PlanBewertung.Berechne(belegung, blocks, slots, 0, 0, 1).BadUnits;

                case VerbesserungsZiel.Hohlstunden:
                    return -BerechnHohlstunden(belegung, blocks, slots);

                case VerbesserungsZiel.Einzelstunden:
                    return -BerechneEinzelstunden(belegung, blocks, slots);

                case VerbesserungsZiel.HauptfachSpät:
                    return -BerechneHauptfachSpät(belegung, blocks, slots,
                        input.HauptfachSpätAnteilProzent);

                default:
                    return PlanBewertung.Berechne(belegung, blocks, slots,
                        input.GewichtFrüheDoppel,
                        input.GewichtSpäteDoppel,
                        input.GewichtSpätePädEinheiten).Quality;
            }
        }

        private static int BerechnHohlstunden(
            int[,] belegung,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots)
        {
            int gesamt = 0;
            int B = blocks.Count;
            int S = slots.Count;

            var alleLehrer = blocks.SelectMany(b => b.Teile.Select(t => t.Lehrer))
                .Distinct().ToList();
            var tage = slots.Select(s => s.WTag).Distinct().ToList();

            foreach (var lehrer in alleLehrer)
            {
                var lehrerBlöcke = Enumerable.Range(0, B)
                    .Where(b => blocks[b].Teile.Any(t => t.Lehrer == lehrer))
                    .ToList();

                var vberBlöcke = lehrerBlöcke
                    .Where(b => Hohlstunden.NurVber(blocks[b], lehrer)).ToHashSet();

                foreach (var tag in tage)
                {
                    var tagesSlots = Enumerable.Range(0, S)
                        .Where(s => slots[s].WTag == tag)
                        .OrderBy(s => slots[s].Stunde)
                        .ToList();

                    var belegt = new HashSet<int>();
                    var unterricht = new HashSet<int>();
                    foreach (var s in tagesSlots)
                        foreach (var b in lehrerBlöcke)
                            if (belegung[b, s] == 1)
                            {
                                belegt.Add(slots[s].Stunde);
                                if (!vberBlöcke.Contains(b)) unterricht.Add(slots[s].Stunde);
                            }

                    gesamt += Hohlstunden.Zähle(belegt, unterricht).gesamt;
                }
            }

            return gesamt;
        }

        private static int BerechneEinzelstunden(
            int[,] belegung,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots)
        {
            int gesamt = 0;
            int B = blocks.Count;
            int S = slots.Count;

            var alleLehrer = blocks.SelectMany(b => b.Teile.Select(t => t.Lehrer))
                .Distinct().ToList();
            var tage = slots.Select(s => s.WTag).Distinct().ToList();

            foreach (var lehrer in alleLehrer)
            {
                var lehrerBlöcke = Enumerable.Range(0, B)
                    .Where(b => blocks[b].Teile.Any(t => t.Lehrer == lehrer))
                    .ToList();

                foreach (var tag in tage)
                {
                    var tagesSlots = Enumerable.Range(0, S)
                        .Where(s => slots[s].WTag == tag).ToList();

                    int anzahl = tagesSlots.Sum(s =>
                        lehrerBlöcke.Any(b => belegung[b, s] == 1) ? 1 : 0);

                    if (anzahl == 1) gesamt++;
                }
            }

            return gesamt;
        }

        private static int BerechneHauptfachSpät(
            int[,] belegung,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            int anteilProzent)
        {
            int gesamt = 0;
            int B = blocks.Count;
            int S = slots.Count;
            var hauptfächer = new HashSet<string> { "D", "E", "M", "F" };

            // Pädagogische Einheiten Typ 2 aufbauen
            var einheiten = new Dictionary<(string klasse, string fach), List<int>>();
            for (int b = 0; b < B; b++)
                foreach (var t in blocks[b].Teile)
                {
                    string fach = t.Fach.Trim();
                    if (!hauptfächer.Contains(fach)) continue;
                    foreach (var klasse in t.Klassen)
                    {
                        var key = (klasse, fach);
                        if (!einheiten.ContainsKey(key)) einheiten[key] = new List<int>();
                        if (!einheiten[key].Contains(b)) einheiten[key].Add(b);
                    }
                }

            foreach (var kv in einheiten)
            {
                var blockIds = kv.Value;
                int gesamtWst = blockIds.Sum(b => blocks[b].Wst);
                if (gesamtWst == 0) continue;

                int erlaubtSpät = (int)Math.Floor(gesamtWst * anteilProzent / 100.0);

                int spätStunden = 0;
                foreach (int b in blockIds)
                    for (int s = 0; s < S; s++)
                        if (belegung[b, s] == 1 && slots[s].Stunde >= 5)
                            spätStunden++;

                int überschuss = Math.Max(0, spätStunden - erlaubtSpät);
                gesamt += überschuss;
            }

            return gesamt;
        }

        // =====================================================
        // -2-STRAFE: Slot-Verletzungen + fehlende freie Tage
        // =====================================================
        // Harte -3-Spät-Früh-Verstöße als sehr hohe Strafe, damit die
        // heuristischen Verbesserer (SA/HillClimbing) nicht in einen Zustand
        // wandern, der die harte Regel verletzt. Der Ausgangsplan kommt vom
        // Solver und ist verstoßfrei; diese Strafe hält ihn so. Der LNS-
        // Teilsolver erzwingt die Regel zusätzlich als echte Constraint.
        // -2 (weich) ist hier NICHT enthalten — das läuft bereits über
        // PlanBewertung.Berechne().Quality (Statik-Strafe).
        private const int SpätFrühHartStrafe = 1_000_000;

        private static int BerechneSpätFrühHartStrafe(
            int[,] belegung,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            StundenplanInput input)
        {
            var hart = input.LehrerSpätFrühMinus3;
            if (hart == null || hart.Count == 0) return 0;

            int B = blocks.Count, S = slots.Count;
            var tage = slots.Select(s => s.WTag).Distinct().ToList();
            if (tage.Count < 2) return 0;

            int spätGrenze = input.SpätGrenzeFolgetag;
            int frühGrenze = input.FrühGrenzeFolgetag;
            int schwelle   = input.SchwelleStdTagVortag;

            int verstöße = 0;
            foreach (var lehrer in hart)
            {
                var lehrerBlöcke = Enumerable.Range(0, B)
                    .Where(b => blocks[b].Teile.Any(t => t.Lehrer == lehrer)).ToList();
                if (lehrerBlöcke.Count == 0) continue;

                for (int d = 0; d < tage.Count - 1; d++)
                {
                    string tagD = tage[d], tagN = tage[d + 1];

                    if (schwelle > 0)
                    {
                        int stdTag = 0;
                        foreach (var b in lehrerBlöcke)
                            for (int s = 0; s < S; s++)
                                if (slots[s].WTag == tagD && belegung[b, s] == 1) stdTag++;
                        if (stdTag <= schwelle) continue;
                    }

                    bool spätTag = false;
                    for (int s = 0; s < S && !spätTag; s++)
                    {
                        if (slots[s].WTag != tagD || slots[s].Stunde < spätGrenze) continue;
                        foreach (var b in lehrerBlöcke)
                            if (belegung[b, s] == 1) { spätTag = true; break; }
                    }
                    if (!spätTag) continue;

                    bool frühStart = false;
                    for (int s = 0; s < S && !frühStart; s++)
                    {
                        if (slots[s].WTag != tagN || slots[s].Stunde > frühGrenze) continue;
                        foreach (var b in lehrerBlöcke)
                            if (belegung[b, s] == 1) { frühStart = true; break; }
                    }
                    if (frühStart) verstöße++;
                }
            }
            return verstöße * SpätFrühHartStrafe;
        }

        private static int BerechneMinus2Strafe(
            int[,] belegung,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            StundenplanInput input)
        {            if (input.StrafeMinus2Verletzungen == 0) return 0;

            int strafe = 0;
            int B = blocks.Count;
            int S = slots.Count;

            // (a) Slot-Verletzungen: belegte Slots mit LehrerWunsch == -2
            for (int b = 0; b < B; b++)
                for (int s = 0; s < S; s++)
                {
                    if (belegung[b, s] != 1) continue;
                    foreach (var t in blocks[b].Teile)
                        if (slots[s].LehrerWunsch.TryGetValue(t.Lehrer, out int lw) && lw == -2)
                        {
                            strafe += input.StrafeMinus2Verletzungen;
                            break; // pro Block×Slot einmal zählen
                        }
                    // Blatt ZWU: eigener Posten, auch neben dem -2 einer Lehrkraft.
                    // Mit „Verbot -2“ ist es eine Sperre und keine Strafe (wie im Modell).
                    if (!input.VerbotMinus2Verletzungen && ZeitwunschUnterricht.Wert(slots[s], blocks[b]) == -2)
                        strafe += input.StrafeMinus2Verletzungen;
                }

            // (b) Fehlende freie Tage für -2-markierte Lehrer
            if (input.LehrerFreiTageMinus2 != null && input.LehrerFreiTageMinus2.Count > 0
                && input.ExtraFreieTage != null)
            {
                var alleLehrern = blocks.SelectMany(b => b.Teile.Select(t => t.Lehrer))
                    .Distinct().ToList();
                var alleTage = slots.Select(s => s.WTag).Distinct().ToList();

                foreach (var lehrer in alleLehrern)
                {
                    if (!input.LehrerFreiTageMinus2.Contains(lehrer)) continue;
                    if (!input.ExtraFreieTage.TryGetValue(lehrer, out int gewünscht) || gewünscht <= 0) continue;

                    var lehrerBlöcke = Enumerable.Range(0, B)
                        .Where(b => blocks[b].Teile.Any(t => t.Lehrer == lehrer)).ToList();

                    int freieTageTatsächlich = 0;
                    foreach (var tag in alleTage)
                    {
                        var tagesSlots = Enumerable.Range(0, S)
                            .Where(s => slots[s].WTag == tag).ToList();
                        bool hatUnterricht = lehrerBlöcke.Any(b =>
                            tagesSlots.Any(s => belegung[b, s] == 1));
                        // Komplett ZWL-gesperrte Tage zählen nicht (wie Solver und Planprüfung).
                        if (!hatUnterricht && !FreieStunden.IstTagGesperrt(lehrer, tag, slots))
                            freieTageTatsächlich++;
                    }

                    int fehlend = Math.Max(0, gewünscht - freieTageTatsächlich);
                    strafe += fehlend * input.StrafeMinus2Verletzungen;
                }
            }

            // (c) Fehlende freie Stunden-Bänder für -2-markierte Lehrer.
            if (input.LehrerFreieStundenMinus2 != null && input.LehrerFreieStundenMinus2.Count > 0
                && input.ExtraFreieStunden != null && input.FreieStundenBereich != null)
            {
                var alleLehrernFs = blocks.SelectMany(b => b.Teile.Select(t => t.Lehrer))
                    .Distinct().ToList();
                var alleTageFs = slots.Select(s => s.WTag).Distinct().ToList();

                foreach (var lehrer in alleLehrernFs)
                {
                    if (!input.LehrerFreieStundenMinus2.Contains(lehrer)) continue;
                    if (!input.ExtraFreieStunden.TryGetValue(lehrer, out int gewünscht) || gewünscht <= 0) continue;
                    if (!input.FreieStundenBereich.TryGetValue(lehrer, out var bereich)) continue;

                    // FS (465–467): Band-Tage zusaetzlich zu den harten freien Tagen (wie das Modell).
                    int harteFt = FreieStunden.HarteFreieTage(lehrer, input.ExtraFreieTage,
                        input.LehrerFreiTageMinus2, input.LehrerFreiTageMinus3, input.VerbotMinus2Verletzungen);
                    int freieBandTage = FreieStunden.ZaehleFreieBandTageZusaetzlich(
                        lehrer, belegung, blocks, slots, alleTageFs, bereich.von, bereich.bis, harteFt);
                    int fehlend = Math.Max(0, gewünscht - freieBandTage);
                    strafe += fehlend * input.StrafeMinus2Verletzungen;
                }
            }

            return strafe;
        }

        private static int[,] KopiereBelegung(int[,] quelle, int B, int S)
        {
            var kopie = new int[B, S];
            for (int b = 0; b < B; b++)
                for (int s = 0; s < S; s++)
                    kopie[b, s] = quelle[b, s];
            return kopie;
        }
    }
}
