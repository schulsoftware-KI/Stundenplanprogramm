using Google.OrTools.Sat;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace Stundenplan_V2
{
    public static class StundenplanEngine
    {
        // =====================================================
        // Sammelt Diagnose-Hinweise bei Infeasibility,
        // damit sie in der MessageBox angezeigt werden können.
        // =====================================================
        private static List<string> _infeasibleDetails = new List<string>();

        /// <summary>
        /// True, wenn der letzte Planen()-Lauf ohne Lösung blieb und die
        /// Ursachensuche mit Fix-Relax die störenden Unterrichte benannt hat
        /// (siehe SucheUrsacheMitTeilplan in Planen). Das Hauptfenster bietet dann
        /// die FixUNr-Ursachensuche nicht mehr an: sie rechnet ohne die
        /// Fix-Relax-Duldungen und würde geduldete Verstöße als Ursache melden.
        /// </summary>
        public static bool UrsacheGefunden { get; private set; }

        /// <summary>
        /// True, wenn der letzte Planen()-Lauf ohne Lösung blieb, weil der
        /// Fix-Relax-Lauf ins Zeitlimit lief: Die Lösbarkeit mit Fix-Relax ist
        /// dann offen (auch die strenge, falls schon der Grundlauf ins Zeitlimit lief).
        /// Das Hauptfenster fragt in diesem Fall nicht nach Fixierungen, die
        /// „die Unlösbarkeit verursachen“.
        /// </summary>
        public static bool FixRelaxZeitlimit { get; private set; }

        /// <summary>
        /// True, wenn der letzte Teilplan (Button 10 bzw. 15) mit dem Häkchen
        /// „Fixierte Unterrichte nie weglassen“ ohne Ergebnis blieb, weil schon
        /// die fixierten UNrn nicht zusammen in den Plan passen. Das Hauptfenster
        /// bietet dann die FixUNr-Ursachensuche an.
        /// </summary>
        public static bool TeilplanFixierteUnvereinbar { get; private set; }

        // Ergebnis eines reinen Diagnose-Teilplans (PlanenIntern mit
        // teilplanModus und diesem Objekt): nur Phase A, keine Lösung.
        private sealed class TeilplanUrsache
        {
            /// <summary>Phase A hat eine zulässige Teilverplanung gefunden.</summary>
            public bool Berechnet;

            /// <summary>... und sie ist nachweislich die größtmögliche.</summary>
            public bool Optimal;

            /// <summary>UNrn, die dafür weggelassen werden mussten.</summary>
            public readonly List<int> Weggelassen = new List<int>();

            /// <summary>
            /// Mit „Fixierte Unterrichte nie weglassen“: Schon die fixierten UNrn
            /// passen nicht zusammen (bewiesen). Dann gibt es keinen Teilplan.
            /// </summary>
            public bool FixierteUnvereinbar;
        }

        /// <summary>
        /// True, wenn der letzte Planen()-Lauf (Button 10, Vollplan) ohne Lösung
        /// blieb, der Grundlauf nur ins Zeitlimit lief und der Fix-Relax-Lauf
        /// übersprungen wurde, weil der Checkup FixUNrn keine Duldungen fand (FR-3,
        /// 516). Die Lösbarkeit ist offen; das Hauptfenster fragt dann nicht nach
        /// Fixierungen, die „die Unlösbarkeit verursachen“.
        /// </summary>
        public static bool FixRelaxÜbersprungenZeitlimit { get; private set; }

        // Checkup FixUNrn (FR-3, 517): Was ein Fix-Relax-Lauf dulden würde. Wird
        // von PlanenIntern gefüllt (fixRelax = true und dieses Objekt): Das Modell
        // wird bis vor die Rechnung gebaut, dabei zählt jede Stelle, an der das
        // Fix-Relax-Modell vom strengen abweicht. Summe 0 heißt: Beide Modelle sind
        // gleich (außer den Kappungen des schnellen Solvers), ein Fix-Relax-Lauf
        // rechnete dasselbe wie der Grundlauf.
        private sealed class FixRelaxDuldungen
        {
            /// <summary>Anzahl je Regel (wie im Log des Fix-Relax-Laufs).</summary>
            public readonly Dictionary<string, int> JeRegel = new Dictionary<string, int>();

            /// <summary>Einzelstellen: Regel und Ort (Lehrkraft, Klasse, UNr, Slot).</summary>
            public readonly List<(string regel, string wo)> Stellen = new List<(string regel, string wo)>();

            // FR-4 (526): Diese Regeln nennt der Checkup nicht, weil nicht fixierte
            // Unterrichte die Lücken noch füllen können. Für die Frage, ob ein
            // Fix-Relax-Lauf etwas ändern kann (Summe, 516), zählen sie weiter.
            private static readonly HashSet<string> _nochVermeidbar = new HashSet<string>
            {
                "Hohlmax Woche hart", "Doppelhohlstunde hart",
                "Dreifachhohlstunde hart", "Std./Tag-Minimum hart",
                VberErsteStunde.Name
            };

            /// <summary>Die Stellen, die der Checkup in Log und Blatt nennt.</summary>
            public List<(string regel, string wo)> GemeldeteStellen =>
                Stellen.Where(s => !_nochVermeidbar.Contains(s.regel)).ToList();

            /// <summary>Das Modell wurde vollständig gebaut (sonst keine Aussage).</summary>
            public bool Ermittelt;

            public int Summe => JeRegel.Values.Sum();
        }

        // =====================================================
        // EINZELPRÜFUNG DER URSACHENSUCHE (US, 529–533)
        // Jede Regel, die sich im Solver-Modell einzeln weglassen lässt. Ab
        // LehrerSperren gilt sie je Lehrkraft.
        // =====================================================
        private enum ProbenRegel
        {
            SpäteDoppel, GrossePausen, Doppelstunden, Fachraum, KlassenSperren,
            FachProKlasseTag, DreiInFolge, Tagesregel,
            Bereitschaft, VberHöchstzahl, VberErsteStunde,
            LehrerSperren, UnterrichtSperren, FreieTage, FreieStunden,
            HohlWoche, Folge, StdTag, DoppelHohl, DreifachHohl,
            BadUnits, SpätFrüh
        }

        // Eine Probe: PlanenIntern baut dasselbe Modell wie für den echten Lauf,
        // lässt aber die Regeln hier weg (für alle oder nur für bestimmte
        // Lehrkräfte, bei UnterrichtSperren bestimmte UNrn, siehe UNrName) und
        // prüft nur, ob es dann einen Plan gibt. Weggelassen wird
        // allein die Regel selbst; was Fix-Relax duldet, wird vorher mit allen
        // Vorgaben bestimmt. Eine Probe ist deshalb nie strenger als der echte
        // Lauf: Hilft eine Regel für alle Lehrkräfte zusammen nicht, hilft sie
        // auch bei keiner einzelnen.
        private sealed class EinzelProbe
        {
            private readonly HashSet<ProbenRegel> _ohne;
            private readonly HashSet<string>? _nurLehrer;   // null = für alle

            public EinzelProbe(IEnumerable<ProbenRegel> ohne, IEnumerable<string>? nurLehrer = null)
            {
                _ohne = new HashSet<ProbenRegel>(ohne);
                _nurLehrer = nurLehrer == null ? null : new HashSet<string>(nurLehrer);
            }

            public CpSolverStatus Status { get; set; } = CpSolverStatus.Unknown;

            public bool Entfällt(ProbenRegel regel, string? lehrer = null) =>
                _ohne.Contains(regel) &&
                (_nurLehrer == null || (lehrer != null && _nurLehrer.Contains(lehrer)));
        }

        // So heißt ein Unterricht in der Einzelprüfung (Sperren aus dem Blatt ZWU).
        private static string UNrName(int unr) => $"UNr {unr}";

        // =====================================================
        // Abbruch-Token des laufenden Planen()-Aufrufs.
        //
        // Warum statisch: die Diagnose-Kaskade ruft LöseModellMitFlags an gut
        // einem Dutzend Stellen aus mehreren Hilfsmethoden auf, die das Token
        // bisher nicht kennen. Es durch alle Signaturen zu schleifen wäre ein
        // großer, fehleranfälliger Eingriff; hier genügt ein Lauf-Zustand.
        // Zulässig, weil pro Prozess immer nur EIN Planen()-Lauf aktiv ist —
        // dieselbe Annahme, auf der auch _infeasibleDetails bereits beruht.
        // Wird zu Beginn von Planen() gesetzt und am Ende wieder geleert.
        // =====================================================
        private static System.Threading.CancellationToken _laufAbbruch
            = System.Threading.CancellationToken.None;

        // =====================================================
        // Klassengruppen des laufenden Planen()-Aufrufs.
        //
        // Statisch aus demselben Grund wie _laufAbbruch: die Klassenregel
        // (ClassConstraint.Add) wird aus mehreren tief verschachtelten
        // Hilfsmethoden (LöseModellMitFlags, PlanenIntern) aufgerufen, deren
        // Signaturen das Modell sonst alle mitschleifen muessten. Wird zu
        // Beginn von Planen() gesetzt; pro Prozess ist immer nur EIN Lauf
        // aktiv. Standard = Leer (kein Gruppen-Feature) = bisheriges Verhalten.
        // =====================================================
        private static KlassenGruppen _klassenGruppen = KlassenGruppen.Leer;

        // =====================================================
        // Optionen des schnellen Solvers (OrToolsSolverSchnell).
        //
        // Statisch aus demselben Grund wie _laufAbbruch/_klassenGruppen: die
        // vier Hebel greifen tief in PlanenIntern, dessen ~50-Argument-Signatur
        // sonst noch weiter wachsen müsste. Pro Prozess ist immer nur EIN
        // Planen()-Lauf aktiv. null => Standard-Solver-Verhalten (unverändert).
        //
        // _schnellCapsAus schaltet die harten Kappungen (Hebel 3) für den
        // laufenden Lauf ab – das Sicherheitsnetz, falls die Caps den Grundlauf
        // unlösbar gemacht haben. Wird zu Beginn jedes Laufs zurückgesetzt.
        // =====================================================
        private static SchnellSolverOptionen _schnell = null;
        private static bool _schnellCapsAus = false;

        // Bereitschaften in der 1. Stunde (PM, siehe Bereitschaft.cs). Aus nur für
        // Läufe, die nicht den ganzen Plan legen (Phase 1 der gekoppelten
        // Vorplanung). Jeder Einstiegspunkt setzt den Schalter neu.
        private static bool _bereitschaftAus = false;
        private static Bereitschaft BereitschaftImLauf =>
            _bereitschaftAus ? Bereitschaft.Aus : Bereitschaft.Aktuell;

        // Dieselbe Vorgabe für das Diagnosemodell, falls ein Teil davon hart gilt;
        // sonst null.
        private static Bereitschaft? HarteBereitschaft() =>
            BereitschaftImLauf.Aktiv && (BereitschaftImLauf.Hart || BereitschaftImLauf.HöchstzahlVber.HasValue)
                ? BereitschaftImLauf : null;

        // Fix-Relax: erlaubt den einmaligen Wiederholungslauf mit toleranten
        // Fixierungs-Konflikten, wenn der Grundlauf allein an den FixUNrn
        // scheitert. Wird zu Beginn jedes Planen()-Laufs aus dem Parameter
        // gesetzt; false = altes Verhalten (Abbruch/Diagnose wie bisher).
        private static bool _fixRelaxErlaubt = false;

        // Verhindert, dass die Doppelstunden-Kappungswarnung (DoppelGruppen:
        // MinDoppel auf 0, weil physisch keine Doppelstunde möglich) pro Lauf
        // mehrfach geloggt wird. Wird zu Beginn jedes Planen()-Laufs auf false
        // gesetzt und nach der ersten Ausgabe auf true.
        private static bool _doppelKappungGeloggt = false;

        // "Fächer beliebig oft am Tag": Fächer aus dieser (prozessweiten, vom
        // ExcelLoader gesetzten) Liste sind von der Tagesregel "Fach pro Klasse
        // pro Tag" und von "Keine 3 in Folge" ausgenommen und dürfen mehrfach –
        // auch nicht benachbart oder am Stück – pro
        // Tag liegen. Engine und PlanValidator lesen dieselbe Liste, damit
        // erzeugte Pläne nicht anschließend als Verstoß gemeldet werden.
        private static bool FachBeliebigOft(string fach) =>
            fach != null &&
            PlanValidator.BeliebigOftFaecher != null &&
            PlanValidator.BeliebigOftFaecher.Contains(fach);

        // Ein Block wird nur befreit, wenn er Teile hat und ALLE Teile ein
        // gelistetes Fach tragen (gemischte/gekoppelte Blöcke bleiben regulär).
        // Definition gemeinsam mit der Prüfung: PlanValidator.IstBeliebigOft.
        private static bool BlockBeliebigOft(UnterrichtsBlock block) =>
            PlanValidator.IstBeliebigOft(block);

        /// <summary>
        /// True, sobald der Nutzer den Lauf abgebrochen hat. Wird an allen
        /// Schleifengrenzen und vor jedem Solve-Aufruf geprüft, damit nach
        /// einem Abbruch kein neuer Solver-Lauf mehr gestartet wird.
        /// </summary>
        private static bool AbbruchAngefordert => _laufAbbruch.IsCancellationRequested;

        /// <summary>
        /// Rückfrage „Mehr Laufzeit?“, wenn ein Auslass-Test der Ursachensuche im
        /// Zeitlimit unentschieden endet (551–554). Parameter: Name des Tests und
        /// gerechnete Sekunden. Rückgabe: neues Zeitlimit (0 = Test überspringen)
        /// und ob bei weiteren Tests nicht mehr gefragt werden soll.
        ///
        /// Statisch aus demselben Grund wie _laufAbbruch: Die Auslass-Tests liegen
        /// tief in der Diagnose, und pro Prozess ist immer nur EIN Lauf aktiv. Das
        /// Hauptfenster setzt die Rückfrage vor dem Lauf und löscht sie danach.
        /// null = keine Rückfrage (Verhalten wie früher).
        /// </summary>
        public static Func<string, int, (int sekunden, bool nichtMehrFragen)>? MehrZeitRückfrage { get; set; }

        // Darf im laufenden Lauf nach mehr Zeit gefragt werden? Nur in Läufen, die
        // auch vor der Ursachensuche fragen: Die Phasenläufe der gekoppelten
        // Vorplanung laufen bewusst ohne Rückfragen. Wird zu Beginn jedes Laufs
        // gesetzt und mit „Alle weiteren ohne Rückfrage“ ausgeschaltet.
        private static bool _mehrZeitFragen = false;

        // Kleinstes und größtes Zeitlimit je Auslass-Test in der Rückfrage.
        public const int MehrZeitMinSekunden = 10;
        public const int MehrZeitMaxSekunden = 3600;

        /// <summary>
        /// Hängt einen CpSolver an das Abbruch-Token: bei Cancel wird sofort
        /// StopSearch() gerufen, unabhängig davon, ob CP-SAT gerade einen
        /// Lösungs-Callback feuert. Der zurückgegebene Registrierungs-Handle
        /// MUSS nach dem Solve wieder freigegeben werden (using), sonst hält
        /// das Token Referenzen auf längst beendete Solver.
        ///
        /// Ist das Token bereits abgebrochen, ruft Register() die Aktion sofort
        /// synchron auf; StopSearch() ist vor einem laufenden Solve wirkungslos,
        /// deshalb steht zusätzlich vor jedem Solve eine explizite Prüfung.
        /// </summary>
        private static System.Threading.CancellationTokenRegistration
            HängeAbbruchAn(CpSolver solver, System.Threading.CancellationToken tok)
        {
            if (solver == null || !tok.CanBeCanceled)
                return default;
            return tok.Register(() =>
            {
                // Darf den Abbruch-Pfad unter keinen Umständen sprengen: der
                // Aufruf kommt aus dem UI-Thread, und ob der Solver in genau
                // diesem Moment noch läuft, ist nicht garantiert.
                try { solver.StopSearch(); } catch { /* Lauf bereits beendet */ }
            });
        }

        // =====================================================
        // CPU-KERNE / SOLVER-WORKER
        //
        // CP-SAT sucht mit mehreren parallelen Strategien (num_search_workers).
        // Wir koppeln die Worker-Zahl an die PHYSISCHEN Kerne, nicht an die
        // logischen Prozessoren: Bei Hyperthreading/SMT teilen sich zwei
        // logische Prozessoren eine echte Recheneinheit. Für die rechenlastige
        // Branch-and-Bound-Suche bringt SMT kaum Mehrleistung, erzeugt aber
        // Cache-/Speicherbandbreiten-Druck — mehr Worker als physische Kerne
        // beschleunigen den Lauf also meist nicht und können ihn sogar bremsen.
        //
        // Environment.ProcessorCount liefert nur die LOGISCHEN Prozessoren.
        // Die physische Kernzahl gibt es in .NET nicht plattformneutral; unter
        // Windows liefert sie GetLogicalProcessorInformation (kein NuGet nötig).
        // =====================================================
        private static int SolverWorkerAnzahl()
        {
            int physisch = PhysischeKernAnzahl();
            if (physisch >= 1)
                return physisch;
            // Fallback: Konnte die physische Kernzahl nicht ermittelt werden
            // (Nicht-Windows, gekapselte Umgebung, WinAPI-Fehler), nutzen wir
            // wie bisher die logischen Prozessoren — nie weniger als 1.
            return Math.Max(1, Environment.ProcessorCount);
        }

        // =====================================================
        // Meldet beim Solverstart die physische/logische Kernzahl und wie viele
        // Kerne der Solver tatsächlich als Suchprozesse nutzt.
        // Erscheint in der Ausgabebox (log-Callback).
        // =====================================================
        private static void LogSolverKerne(Action<string> log, int workers)
        {
            int logisch = Environment.ProcessorCount;
            int physisch = PhysischeKernAnzahl();
            string kernInfo = physisch > 0
                ? $"{physisch} physische Kerne ({logisch} logische Prozessoren)"
                : $"{logisch} logische Prozessoren (physische Kernzahl nicht ermittelbar)";
            log?.Invoke($"  Solverstart: {kernInfo}, {workers} genutzt (num_search_workers).");
        }

        // =====================================================
        // PHYSISCHE KERNZAHL (Windows).
        //
        // Zählt über GetLogicalProcessorInformation die Einträge mit
        // Relationship == RelationProcessorCore — das ist exakt die Anzahl
        // physischer Kerne (unabhängig von Hyperthreading). Gibt 0 zurück,
        // wenn die Ermittlung nicht möglich ist; der Aufrufer nutzt dann den
        // logischen Fallback. Wirft nie — ein CPU-Query darf den Lauf nie kippen.
        // =====================================================
        private static int PhysischeKernAnzahl()
        {
            try
            {
                uint länge = 0;
                // 1. Aufruf: nur die benötigte Puffergröße ermitteln. Schlägt
                //    erwartungsgemäß mit ERROR_INSUFFICIENT_BUFFER (122) fehl.
                GetLogicalProcessorInformation(IntPtr.Zero, ref länge);
                if (länge == 0)
                    return 0;

                IntPtr puffer = Marshal.AllocHGlobal((int)länge);
                try
                {
                    if (!GetLogicalProcessorInformation(puffer, ref länge))
                        return 0;

                    int größe = Marshal.SizeOf<SYSTEM_LOGICAL_PROCESSOR_INFORMATION>();
                    int anzahl = (int)(länge / größe);
                    int kerne = 0;
                    IntPtr ptr = puffer;
                    for (int i = 0; i < anzahl; i++)
                    {
                        var info = Marshal.PtrToStructure<SYSTEM_LOGICAL_PROCESSOR_INFORMATION>(ptr);
                        if (info.Relationship == RelationProcessorCore)
                            kerne++;
                        ptr += größe;
                    }
                    return kerne;
                }
                finally
                {
                    Marshal.FreeHGlobal(puffer);
                }
            }
            catch
            {
                // Kein Windows / WinAPI nicht verfügbar / Marshalling-Problem:
                // stumm auf den logischen Fallback zurückfallen.
                return 0;
            }
        }

        private const int RelationProcessorCore = 0;

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetLogicalProcessorInformation(
            IntPtr buffer, ref uint returnLength);

        // Union der SYSTEM_LOGICAL_PROCESSOR_INFORMATION. Für die reine Zählung
        // brauchen wir den Inhalt nicht — nur die korrekte Gesamtgröße (16 Byte),
        // damit die Schrittweite über den Puffer stimmt. Die beiden Reserved-
        // ULONGLONGs sind das größte Member und bestimmen die Union-Größe.
        [StructLayout(LayoutKind.Explicit)]
        private struct PROCESSORINFO_UNION
        {
            [FieldOffset(0)] public byte Flags;        // ProcessorCore.Flags
            [FieldOffset(0)] public uint NodeNumber;   // NumaNode.NodeNumber
            [FieldOffset(0)] public ulong Reserved0;
            [FieldOffset(8)] public ulong Reserved1;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_LOGICAL_PROCESSOR_INFORMATION
        {
            public UIntPtr ProcessorMask;
            public int Relationship;   // LOGICAL_PROCESSOR_RELATIONSHIP
            public PROCESSORINFO_UNION ProcessorInformation;
        }

        // =====================================================
        // Fortschritts-Reporter für die Live-Suchanzeige.
        // Sammelt Phase, besten Zielwert der laufenden Phase, verstrichene
        // Zeit und Anzahl gefundener Lösungen; meldet gedrosselt an die UI.
        // Thread-sicher, da OR-Tools-Callbacks aus Worker-Threads kommen.
        // =====================================================
        internal class FortschrittReporter
        {
            private readonly Action<SolverFortschritt> _sink;
            private readonly System.Diagnostics.Stopwatch _sw = System.Diagnostics.Stopwatch.StartNew();
            private readonly object _lock = new object();
            private DateTime _lastEmit = DateTime.MinValue;

            private string _phase = "Start";
            private int _gefunden = 0;
            private double _bester = 0;
            private int _besterBad = 0;
            private bool _hatZielwert = false;
            private readonly List<(string label, int quality, int badUnits)> _lösungen = new();

            public FortschrittReporter(Action<SolverFortschritt> sink) { _sink = sink; }

            // Aktuelle Phasenzeile – damit ein Zwischenschritt sie danach
            // wiederherstellen kann.
            public string Phase { get { lock (_lock) return _phase; } }

            // Neue Phase: Zielwert der letzten Phase verwerfen.
            public void SetzePhase(string phase)
            {
                lock (_lock) { _phase = phase; _hatZielwert = false; _besterBad = 0; }
                Emit(force: true);
            }

            // „Minimale Änderungen“ (Button 15, 574): Name des laufenden Teillaufs
            // („Lösung 1 von 2“). Gesetzt => PlanenIntern meldet jeden Solverlauf als
            // eigenen Abschnitt mit seinem Zeitlimit. null (Button 10) => die
            // Phasenzeile bleibt, wie der Aufrufer sie gesetzt hat.
            public string? Teillauf { get; set; }

            public void SetzeAbschnitt(string text, int maxSekunden)
            {
                if (Teillauf == null) return;
                SetzePhase($"{Teillauf} – {text} (höchstens {maxSekunden} s)");
            }

            // badUnits: BadUnits der Zwischenlösung, zu der der gemeldete Zielwert z gehört
            // (optional, da nicht jeder Aufrufer sie kennt).
            public void MeldeZielwert(double z, int? badUnits = null)
            {
                lock (_lock)
                {
                    if (!_hatZielwert || z > _bester)
                    {
                        _bester = z;
                        _hatZielwert = true;
                        if (badUnits.HasValue) _besterBad = badUnits.Value;
                    }
                }
                Emit(force: false);
            }

            public void AddGefunden(int n)
            {
                if (n == 0) return;
                lock (_lock) { _gefunden += n; }
                Emit(force: true);
            }

            // Eine fertige Lösung melden (vorläufiges Label, Solver-Zielwert, BadUnits).
            public void MeldeGefundeneLösung(string label, int quality, int badUnits)
            {
                lock (_lock)
                {
                    _lösungen.Add((label, quality, badUnits));
                    _gefunden = _lösungen.Count;
                }
                Emit(force: true);
            }

            private void Emit(bool force)
            {
                if (_sink == null) return;
                var now = DateTime.UtcNow;
                lock (_lock)
                {
                    if (!force && (now - _lastEmit).TotalMilliseconds < 150) return;
                    _lastEmit = now;
                }
                SolverFortschritt f;
                lock (_lock)
                {
                    f = new SolverFortschritt
                    {
                        Phase = _phase,
                        HatZielwert = _hatZielwert,
                        BesterZielwert = _bester,
                        AktuelleBadUnits = _besterBad,
                        Zeit = _sw.Elapsed,
                        GefundeneLösungen = _gefunden,
                        Lösungen = new List<(string, int, int)>(_lösungen)
                    };
                }
                try { _sink(f); } catch { /* UI-Fehler dürfen die Suche nicht stören */ }
            }
        }

        // OR-Tools-Callback: meldet je Zwischenlösung den Zielwert und bricht
        // die Suche ab, sobald das Abbruch-Token gesetzt ist.
        internal class FortschrittCallback : CpSolverSolutionCallback
        {
            private readonly FortschrittReporter _rep;
            private readonly System.Threading.CancellationToken _tok;
            private readonly List<BoolVar> _badVars;

            // Optionale Live-Export-Anbindung: schreibt bei Verbesserung
            // (gedrosselt über _liveState) den aktuellen Zwischenstand als
            // eigene Excel-Datei, damit man während des laufenden Solvers
            // von außen reinschauen kann (siehe LiveExporter.cs).
            private readonly LiveExportState _liveState;
            private readonly BoolVar[,] _x;
            private readonly List<UnterrichtsBlock> _blocks;
            private readonly List<ZeitSlot> _slots;
            private readonly string _labelPrefix;
            private readonly Action<string> _log;

            public FortschrittCallback(FortschrittReporter rep, System.Threading.CancellationToken tok, List<BoolVar> badVars = null,
                LiveExportState liveState = null, BoolVar[,] x = null, List<UnterrichtsBlock> blocks = null,
                List<ZeitSlot> slots = null, string labelPrefix = null, Action<string> log = null)
            {
                _rep = rep;
                _tok = tok;
                _badVars = badVars;
                _liveState = liveState;
                _x = x;
                _blocks = blocks;
                _slots = slots;
                _labelPrefix = labelPrefix;
                _log = log;
            }

            public override void OnSolutionCallback()
            {
                double zielwert = ObjectiveValue();
                int? bad = _badVars != null ? _badVars.Count(v => Value(v) == 1) : (int?)null;
                _rep?.MeldeZielwert(zielwert, bad);

                if (_liveState != null && _x != null && _liveState.SollSchreiben(zielwert))
                {
                    int B = _blocks.Count, S = _slots.Count;
                    var belegung = new int[B, S];
                    for (int b = 0; b < B; b++)
                        for (int s = 0; s < S; s++)
                            belegung[b, s] = (int)Value(_x[b, s]);

                    LiveExporter.SchreibeSnapshot(
                        _liveState, belegung, _blocks, _slots,
                        $"{_labelPrefix}_live", (int)zielwert, bad ?? 0, _log);
                }

                if (_tok.IsCancellationRequested)
                    StopSearch();
            }
        }


        // =====================================================
        // Lebenszeichen für die Ursachensuche.
        //
        // Die Diagnose besteht aus vielen einzelnen Solver-Läufen, von denen
        // jeder bis zu 'maxSekunden' dauern kann. Während eines Laufs meldet
        // CP-SAT hier nichts (keine Zwischenlösungen), also stand die Anzeige
        // bisher still und es sah aus, als hänge das Programm.
        //
        // Dieser Helfer kündigt jeden Schritt VOR dem Solve an und tickt dann
        // im Sekundentakt weiter: Statusfenster (Phasenzeile) jede Sekunde,
        // Meldefenster alle 10 s eine Zeile — häufiger würde das Log fluten.
        // Der Timer läuft auf einem eigenen Thread; alle Meldungen sind in
        // try/catch gekapselt, damit ein Anzeigefehler die Suche nie stört.
        // =====================================================
        private sealed class DiagnoseSchritt : IDisposable
        {
            private readonly Action<string> _log;
            private readonly FortschrittReporter _rep;
            private readonly string _text;
            private readonly int _max;
            private readonly System.Diagnostics.Stopwatch _sw = System.Diagnostics.Stopwatch.StartNew();
            private readonly System.Threading.Timer _timer;
            private int _letzteLogSekunde;

            public DiagnoseSchritt(Action<string> log, FortschrittReporter rep, string text, int maxSekunden)
            {
                _log = log; _rep = rep; _text = text; _max = maxSekunden;

                try { _log?.Invoke($"  [Diagnose] ▶ {text} … (max. {maxSekunden}s)"); } catch { }
                Melde(0);

                _timer = new System.Threading.Timer(_ => Tick(), null, 1000, 1000);
            }

            /// <summary>Laufzeit des Schritts in Sekunden.</summary>
            public double Sekunden => _sw.Elapsed.TotalSeconds;

            private void Melde(int sek)
            {
                try { _rep?.SetzePhase($"Ursachensuche — {_text} … {sek}s von max. {_max}s"); } catch { }
            }

            private void Tick()
            {
                int sek = (int)_sw.Elapsed.TotalSeconds;
                Melde(sek);
                if (sek - _letzteLogSekunde >= 10)
                {
                    _letzteLogSekunde = sek;
                    try { _log?.Invoke($"  [Diagnose]    … läuft noch ({sek}s von max. {_max}s)"); } catch { }
                }
            }

            public void Dispose()
            {
                _timer?.Dispose();
                _sw.Stop();
            }
        }

        // =====================================================
        // Setzt die Lösung eines Solverlaufs als vollständigen Warmstart für den
        // nächsten Lauf desselben Modells. Vorher ALLE Hints löschen: CP-SAT
        // lehnt doppelte Hint-Variablen als ungültiges Modell ab.
        // Rückgabe false = keine Lösung vorhanden, kein Hint gesetzt.
        // =====================================================
        private static bool SetzeLösungAlsHint(CpModel model, CpSolver solver)
        {
            var lösung = solver.Response?.Solution;
            model.ClearHints();
            if (lösung == null || lösung.Count == 0) return false;

            int anzVars = Math.Min(lösung.Count, model.Model.Variables.Count);
            var hint = new PartialVariableAssignment();
            for (int vIdx = 0; vIdx < anzVars; vIdx++)
            {
                hint.Vars.Add(vIdx);
                hint.Values.Add(lösung[vIdx]);
            }
            model.Model.SolutionHint = hint;
            return true;
        }

        // =====================================================
        // Warum ein Teilplan-Lauf ohne Ergebnis blieb (Log und Meldung, Button 10
        // und 15). Ein Teilplan darf Unterrichte weglassen; ohne Ergebnis bleibt er
        // daher fast immer nur, weil die Zeit nicht reichte. Ein Phase-A-Gap hilft
        // dann nicht: Er verkürzt den Beweis, nicht die Suche nach dem ersten Plan.
        // =====================================================
        private static string TeilplanZeitlimitText(int zeitlimitSekunden) =>
            $"Im Zeitlimit ({zeitlimitSekunden} s je Rechenschritt) wurde kein Teilplan gefunden. Das heißt nicht, " +
            "dass der Plan unlösbar ist – bitte das Zeitlimit erhöhen.";

        private const string TeilplanUnlösbarText =
            "Bewiesen unlösbar, auch wenn Unterrichte wegfallen dürfen. Die Ursache liegt dann nicht an einzelnen " +
            "Unterrichten, sondern an den harten Vorgaben (z. B. freie Tage oder freie Stunden im Blatt StD).";

        // Häkchen „Fixierte Unterrichte nie weglassen“: kein Teilplan, weil schon die
        // fixierten Unterrichte nicht zusammenpassen.
        private const string TeilplanFixierteUnvereinbarText =
            "Die fixierten Unterrichte passen nicht zusammen in den Plan – auch dann nicht, wenn alle übrigen " +
            "Unterrichte wegfallen (bewiesen). Weil „Fixierte Unterrichte nie weglassen“ gesetzt ist, gibt es " +
            "keinen Teilplan. Welche Fixierungen sich widersprechen, zeigt die FixUNr-Ursachensuche; ohne das " +
            "Häkchen lässt der Teilplan die störenden fixierten Unterrichte weg.";

        private static void DiagLog(Action<string> log, string text)
        {
            log(text);
            _infeasibleDetails.Add(text);
        }

        // Protokolliert das Ergebnis EINES Solve-Aufrufs.
        //
        // Hintergrund: "max_time_in_seconds" ist für CP-SAT eine Obergrenze,
        // keine Laufzeitvorgabe. Ist das Optimum gefunden UND bewiesen, kehrt
        // Solve() sofort zurück — ein Lauf, der bei Zeitlimit 200 schon nach
        // 10 s fertig ist, ist also der Normalfall und kein Fehler. Ohne diese
        // Zeile war das von außen nicht zu unterscheiden von "Limit wird
        // ignoriert", weil der Status bisher nur im Fehlerfall im Log landete.
        //
        // Zu beachten: das Limit gilt pro Solve-Aufruf, nicht für den ganzen
        // Lauf. Die Engine ruft Solve je Lösung und je Tausch-Kombination
        // erneut auf; die Summe der hier protokollierten Zeiten kann das Limit
        // daher deutlich überschreiten.
        //
        // istFolgelösung: bei der Suche nach weiteren diversen Lösungen (Phase 2)
        // ist "Infeasible" der reguläre Schluss — dort gilt zusätzlich zum Modell
        // die Forderung nach gleicher Qualität UND Mindestabstand zur Vorlösung.
        // Es heißt also "keine weitere Lösung dieser Art", nicht "Plan unlösbar".
        private static void LogSolveErgebnis(
            Action<string> log, string label, CpSolver solver,
            CpSolverStatus status, int zeitlimitSekunden, bool istFolgelösung = false)
        {
            if (log == null) return;

            string deutung = status switch
            {
                CpSolverStatus.Optimal =>
                    "Optimum bewiesen, Suche abgeschlossen — mehr Zeit würde nichts ändern",
                // Auch ein Abbruch durch den Nutzer endet mit Feasible bzw. Unknown.
                CpSolverStatus.Feasible when AbbruchAngefordert =>
                    "abgebrochen, Optimum NICHT bewiesen — mehr Zeit kann die Qualität verbessern",
                CpSolverStatus.Feasible =>
                    "Zeitlimit erreicht, Optimum NICHT bewiesen — mehr Zeit kann die Qualität verbessern",
                CpSolverStatus.Infeasible when istFolgelösung =>
                    "keine weitere Lösung mit gleicher Qualität und dem geforderten " +
                    "Mindestabstand — 'Mindestabstand Lösungen' in PM senken",
                CpSolverStatus.Infeasible =>
                    "bewiesen unlösbar",
                _ when AbbruchAngefordert =>
                    "abgebrochen, bevor eine Lösung gefunden wurde",
                _ =>
                    "Zeitlimit erreicht, ohne eine Lösung zu finden — Zeitlimit erhöhen"
            };

            string werte = "";
            if (status == CpSolverStatus.Optimal || status == CpSolverStatus.Feasible)
            {
                werte = $", Zielwert {solver.ObjectiveValue:F0}";
                // Bei Feasible zeigt der Abstand zur Schranke, wieviel Luft der
                // Solver noch sieht — die eigentliche Entscheidungshilfe für die
                // Frage, ob sich ein höheres Zeitlimit lohnt.
                if (status == CpSolverStatus.Feasible)
                    werte += $" (obere Schranke {solver.BestObjectiveBound:F0})";
            }

            try
            {
                log($"[Solver] {label}: {status} nach {solver.WallTime():F1}s " +
                    $"von max. {zeitlimitSekunden}s{werte} — {deutung}");
            }
            catch { /* Logging darf die Suche nie stören */ }
        }

        // =====================================================
        // Baut die Zähl-Variablen für die "Fach pro Klasse pro Tag max 2"-
        // Regel (verwendet sowohl im echten Solver als auch in der
        // Diagnose-Kopie LöseModellMitFlags — beide müssen exakt dasselbe
        // Verhalten haben).
        //
        // BUGFIX: Blöcke mit gleichem, nicht-leerem KKK dürfen laut
        // Klassenregel-Ausnahme (siehe ClassConstraint.cs) denselben Slot
        // belegen (z. B. Religion/Ethik parallel, oder zwei LRS-Fördergruppen
        // derselben Klasse). Wurden solche KKK-Parallel-Blöcke hier naiv
        // einzeln zu x[b,s] summiert, zählte ein EINZIGER gemeinsamer Slot
        // bereits als 2 Vorkommen an diesem Tag — das verbrauchte die
        // "Doppelstunden"-Ausnahme (1 + hatDoppel), OHNE dass tatsächlich
        // eine echte Doppelstunde vorlag, und erzeugte dadurch fälschlich
        // Infeasibility (z. B. bei zwei fixierten, KKK-gleichen UNrn im
        // selben Slot). Fix: Blöcke mit gleichem KKK werden zu einer Gruppe
        // zusammengefasst; pro Slot zählt die Gruppe nur EINMAL (Boolean-OR
        // über ihre Mitglieder), nicht pro Mitglied.
        // =====================================================
        // Blöcke nach KKK gruppieren — leeres KKK = eigene Einzelgruppe je Block.
        // Gemeinsame Grundlage für BaueFachKlasseTagVars (Solver) und
        // ZähleFixOccFachKlasseTag (Fix-Relax), damit beide exakt dieselben
        // "Vorkommen" zählen.
        internal static List<List<int>> BildeKkkGruppen(
            List<UnterrichtsBlock> blocks, List<int> indizes)
        {
            var kkkGruppen = new List<List<int>>();
            var vergeben = new HashSet<int>();
            foreach (var b in indizes)
            {
                if (vergeben.Contains(b)) continue;
                string kkk = (blocks[b].KKK ?? "").Trim();
                if (string.IsNullOrEmpty(kkk))
                {
                    kkkGruppen.Add(new List<int> { b });
                    vergeben.Add(b);
                }
                else
                {
                    var gruppe = indizes
                        .Where(b2 => !vergeben.Contains(b2) &&
                            string.Equals((blocks[b2].KKK ?? "").Trim(), kkk, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    kkkGruppen.Add(gruppe);
                    foreach (var b2 in gruppe) vergeben.Add(b2);
                }
            }
            return kkkGruppen;
        }

        // Fix-Relax: wie viele der in BaueFachKlasseTagVars gezählten Vorkommen
        // (KKK-Gruppe x Slot) sind an diesem Tag schon allein durch Fixierungen
        // belegt? Gleiche Gruppierung wie dort.
        private static int ZähleFixOccFachKlasseTag(
            List<UnterrichtsBlock> blocks, IEnumerable<int> blockIndizes,
            List<int> daySlots, bool[,] fixSlot)
        {
            int n = 0;
            foreach (var gruppe in BildeKkkGruppen(blocks, blockIndizes.ToList()))
                foreach (var s in daySlots)
                    if (gruppe.Any(b => fixSlot[b, s])) n++;
            return n;
        }

        internal static List<IntVar> BaueFachKlasseTagVars(
            CpModel model, BoolVar[,] x, List<UnterrichtsBlock> blocks,
            IEnumerable<int> blockIndizes, List<int> daySlots, string varPrefix)
        {
            var indizes = blockIndizes.ToList();

            // Blöcke nach KKK gruppieren — leeres KKK = eigene Einzelgruppe je Block.
            var kkkGruppen = BildeKkkGruppen(blocks, indizes);

            var vars = new List<IntVar>();
            int gIdx = 0;
            foreach (var gruppe in kkkGruppen)
            {
                gIdx++;
                foreach (var s in daySlots)
                {
                    if (gruppe.Count == 1)
                    {
                        vars.Add(x[gruppe[0], s]);
                    }
                    else
                    {
                        // Mehrere KKK-gleiche Blöcke: nur EINMAL pro Slot zählen
                        // (occ = 1, sobald irgendeines der Mitglieder aktiv ist).
                        var occ = model.NewBoolVar($"{varPrefix}_kkkocc_{gIdx}_{s}");
                        foreach (var b in gruppe)
                            model.Add(occ >= x[b, s]);
                        vars.Add(occ);
                    }
                }
            }
            return vars;
        }

        // =====================================================
        // Dopp.Std.-Minimum je UNr (aus eigenen Stunden), für Fix-Relax auf das
        // gesenkt, was mit den Fixierungen der UNr noch möglich ist. Ohne
        // Fix-Relax unverändert die Vorgabe aus DoppelGruppen.EigenMinimum.
        //   fixPaare = Doppelstunden, die ihre fixierten Stunden schon bilden
        //   gesenkt  = Minimum wurde durch Fixierungen gesenkt
        // =====================================================
        private static (int[] minimum, int[] fixPaare, bool[] gesenkt) BestimmeEigeneMinima(
            DoppelGruppen doppelG,
            List<UnterrichtsBlock> blocks, List<ZeitSlot> slots,
            bool[,] fixSlot, bool fixRelax,
            List<(int stundeVor, int stundeNach)> grossePausen,
            bool verbotSpäteDoppel, bool verbotMinus2Lehrer)
        {
            var minimum = (int[])doppelG.EigenMinimum.Clone();
            var fixPaare = new int[blocks.Count];
            var gesenkt = new bool[blocks.Count];
            if (!fixRelax) return (minimum, fixPaare, gesenkt);

            // Erlaubte Slots offener Stunden (Sperren, Kollision mit Fixierungen);
            // nur gerechnet, wenn eine UNr teilweise fixiert ist.
            Dictionary<UnterrichtsBlock, HashSet<int>> erlaubteSlots = null;

            for (int b = 0; b < blocks.Count; b++)
            {
                if (minimum[b] <= 0) continue;
                int block = b;
                var fix = new HashSet<int>(
                    Enumerable.Range(0, slots.Count).Where(s => fixSlot[block, s]));
                if (fix.Count == 0) continue;
                fixPaare[b] = DoppelGruppen.ZähleEigene(slots, fix.Contains);

                var erlaubt = new HashSet<int>();
                if (fix.Count < blocks[b].Wst)
                {
                    erlaubteSlots ??= SlotPruefung.Pruefe(blocks, slots, _klassenGruppen, verbotMinus2Lehrer)
                        .ToDictionary(e => e.Block, e => new HashSet<int>(e.ErlaubteSlots));
                    if (erlaubteSlots.TryGetValue(blocks[b], out var offen)) erlaubt = offen;
                }

                bool überPause = doppelG.Gruppen
                    .Where(g => g.Mitglieder.Contains(block))
                    .All(g => g.DoppelÜberPauseErlaubt);
                bool PaarVerboten(int s) =>
                    (!überPause && grossePausen != null && grossePausen.Any(p =>
                        p.stundeVor == slots[s].Stunde && p.stundeNach == slots[s + 1].Stunde)) ||
                    (verbotSpäteDoppel && slots[s].Stunde >= PlanBewertung.ErsteSpaeteStunde);

                int möglich = DoppelGruppen.ErreichbaresMinimum(
                    minimum[b], blocks[b].Wst, slots, fix, erlaubt, PaarVerboten);
                gesenkt[b] = möglich < minimum[b];
                minimum[b] = möglich;
            }
            return (minimum, fixPaare, gesenkt);
        }

        // =====================================================
        // Einheitliche Diagnose-Methode mit Flags für alle harten Constraints.
        // Wird aufgerufen mit unterschiedlichen Flag-Kombinationen,
        // um sequenziell den schuldigen Constraint zu finden.
        // =====================================================
        private static CpSolverStatus LöseModellMitFlags(
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            int B, int S,
            HashSet<string> ignoriereSperrenDieserLehrer,
            bool mitKlassenSperren,
            Dictionary<string, int> fachraumLimit, bool mitRäume,
            Dictionary<string, int> extraFreieTage, bool mitFreeDay,
            List<(int stundeVor, int stundeNach)> grossePausen, bool verbotSpäteDoppel, bool mitDoppelstunden,
            bool mitFachProKlasseProTag,
            bool mitKeine3InFolge = true,
            bool mitTagesregel = true,
            bool verbotMinus2Lehrer = false,
            int timeoutSekunden = 5,
            HashSet<int> ignoriereMinDoppelFürUNr = null,
            bool mitZusammenhangsConstraint = true,
            HashSet<int> doppelstundenAusschlussFürUNr = null,
            HashSet<int> fixUNrAusschluss = null,
            // Nur Lehrer mit mindestens einem harten Flag aus dem Sheet StD;
            // null/leer = Stufe wird nicht geprueft (siehe AddHarteStdRegeln).
            Dictionary<string, LehrerStammdaten> stdRegelnHart = null,
            // Lehrer mit "Verbot Bad units"; null/leer = Sperre nicht im Modell
            // (eigene Diagnose-Stufe).
            HashSet<string> verbotBadUnitsLehrer = null,
            // Freie Stunden (Teilband) — nur HARTE Lehrer/Bänder; null/leer bzw.
            // mitFreeHour=false => Band-Constraint nicht im Modell (eigene Stufe).
            Dictionary<string, int> extraFreieStunden = null,
            bool mitFreeHour = false,
            Dictionary<string, (int von, int bis)> freieStundenBereich = null,
            // Spät-Früh (harte -3-Regel) — eigene Diagnosestufe; null/false =
            // nicht im Modell. spätGrenze/frühGrenze/schwelle wie im echten Solver.
            bool mitSpätFrüh = false,
            HashSet<string> lehrerSpätFrühMinus3Hart = null,
            int spätGrenzeFolgetag = 8,
            int frühGrenzeFolgetag = 1,
            int schwelleStdTagVortag = 0,
            // Bereitschaften in der 1. Stunde (eigene Diagnosestufe); null = nicht
            // im Modell. Eingebaut werden nur die harten Teile.
            Bereitschaft? bereitschaftHart = null,
            // „Vber in der 1. Stunde nur mit Unterricht in der 2.“ (eigene Stufe)
            bool mitVberErsteStunde = false,
            // Sperren je Unterricht (Blatt ZWU); nur der Auslass-Test schaltet sie ab.
            bool mitUnterrichtSperren = true)
        {
            // Abbruch VOR dem Modellbau: die Diagnose-Kaskade ruft diese Methode
            // reihum mit über einem Dutzend Flag-Kombinationen auf. Ohne diese
            // Prüfung liefe nach dem Abbruch die komplette Kaskade weiter, jede
            // Stufe mit eigenem Zeitlimit. "Unknown" ist an allen Aufrufstellen
            // bereits der Fall "keine Aussage möglich" und damit unschädlich.
            if (AbbruchAngefordert) return CpSolverStatus.Unknown;

            var model = new CpModel();
            var x = new BoolVar[B, S];
            for (int b = 0; b < B; b++)
                for (int s = 0; s < S; s++)
                    x[b, s] = model.NewBoolVar($"d_x_{b}_{s}");

            // === BASIS ===
            // Wochenstunden
            for (int b = 0; b < B; b++)
                model.Add(LinearExpr.Sum(Enumerable.Range(0, S).Select(s => x[b, s])) == blocks[b].Wst);

            // Fix-UNr — 'fixUNrAusschluss' erlaubt es der interaktiven
            // Ursachensuche (ErmittleFixUNrVerursacher), einzelne UNrn
            // testweise NICHT zu fixieren, um herauszufinden, ob GENAU diese
            // die Unlösbarkeit verursachen.
            for (int s = 0; s < S; s++)
                foreach (var unr in slots[s].FixUNrn)
                {
                    if (fixUNrAusschluss != null && fixUNrAusschluss.Contains(unr)) continue;
                    for (int b = 0; b < B; b++)
                        if (blocks[b].UNr == unr)
                            model.Add(x[b, s] == 1);
                }

            // Lehrerregel (Wochengruppe-aware)
            for (int s = 0; s < S; s++)
            {
                var lehrerMap = new Dictionary<string, List<(int b, string wg)>>();
                for (int b = 0; b < B; b++)
                {
                    string wg = (blocks[b].WochenGruppe ?? "").Trim();
                    foreach (var l in blocks[b].Teile.Select(t => t.Lehrer).Distinct())
                    {
                        if (!lehrerMap.ContainsKey(l)) lehrerMap[l] = new List<(int, string)>();
                        lehrerMap[l].Add((b, wg));
                    }
                }
                foreach (var kv in lehrerMap)
                {
                    var liste = kv.Value;
                    for (int i = 0; i < liste.Count; i++)
                        for (int j = i + 1; j < liste.Count; j++)
                        {
                            var (b1, wg1) = liste[i];
                            var (b2, wg2) = liste[j];
                            if ((wg1 == "A" && wg2 == "B") || (wg1 == "B" && wg2 == "A"))
                                continue;
                            model.Add(x[b1, s] + x[b2, s] <= 1);
                        }
                }
            }

            // Klassenregel
            ClassConstraint.Add(model, x, blocks, S, _klassenGruppen);

            // Klassen-Sperren
            if (mitKlassenSperren)
            {
                for (int b = 0; b < B; b++)
                    for (int s = 0; s < S; s++)
                        foreach (var t in blocks[b].Teile)
                            foreach (var k in t.Klassen)
                            {
                                // Ausnahmen ZWK: block-weit abgeschaltete -3-Sperre.
                                if (AusnahmenZwk.Aktuell.IstIgnoriert(blocks[b], k))
                                    continue;
                                if (slots[s].KlassenWunsch.TryGetValue(k, out int kw) && kw == -3)
                                    model.Add(x[b, s] == 0);
                            }
            }

            // Sperren je Unterricht (Blatt ZWU)
            if (mitUnterrichtSperren)
                for (int b = 0; b < B; b++)
                    for (int s = 0; s < S; s++)
                        if (ZeitwunschUnterricht.Gesperrt(slots[s], blocks[b], verbotMinus2Lehrer))
                            model.Add(x[b, s] == 0);

            // Lehrer-Sperren (außer für deaktivierte Lehrer)
            for (int b = 0; b < B; b++)
                for (int s = 0; s < S; s++)
                    foreach (var t in blocks[b].Teile)
                        if (!ignoriereSperrenDieserLehrer.Contains(t.Lehrer) &&
                            slots[s].LehrerWunsch.TryGetValue(t.Lehrer, out int lw) &&
                            (lw == -3 || (verbotMinus2Lehrer && lw == -2)))
                            model.Add(x[b, s] == 0);

            // Keine 3 in Folge
            if (mitKeine3InFolge)
                for (int b = 0; b < B; b++)
                {
                    if (BlockBeliebigOft(blocks[b])) continue; // "beliebig oft am Tag"
                    for (int s = 0; s < S - 2; s++)
                        if (slots[s].WTag == slots[s + 1].WTag &&
                            slots[s].WTag == slots[s + 2].WTag &&
                            slots[s].Stunde + 1 == slots[s + 1].Stunde &&
                            slots[s].Stunde + 2 == slots[s + 2].Stunde)
                            model.Add(x[b, s] + x[b, s + 1] + x[b, s + 2] <= 2);
                }

            // Tagestage-Liste (wird auch von 'Fach pro Klasse pro Tag' benötigt)
            var tage = slots.Select(z => z.WTag).Distinct().ToList();

            // Tagesregel
            if (mitTagesregel)
            {
                foreach (var tag in tage)
                {
                    var daySlots = slots
                        .Select((z, i) => new { z, i })
                        .Where(z => z.z.WTag == tag)
                        .ToList();
                    for (int b = 0; b < B; b++)
                    {
                        if (BlockBeliebigOft(blocks[b])) continue; // "beliebig oft am Tag"
                        int maxD = blocks[b].Teile.Max(t => t.MaxDoppel);
                        int limit = (maxD == 0 && blocks[b].Wst >= 2) ? 1 : 2;
                        model.Add(LinearExpr.Sum(daySlots.Select(z => x[b, z.i])) <= limit);
                    }
                }
            }

            // === OPTIONAL: Räume ===
            if (mitRäume && fachraumLimit != null)
                RoomConstraint.Add(model, x, blocks, fachraumLimit, S);

            // === OPTIONAL: Doppelstunden ===  (UNr-übergreifend je (Klasse, Fach))
            // Wie im echten Solver (PlanenIntern): Doppelstunde ist Eigenschaft
            // der (Klasse, Fach)-Gruppe (DoppelGruppen). Die beiden Diagnose-
            // Ausschlussmengen (UNr-basiert) werden auf Gruppenebene gedeutet:
            // eine Gruppe ist betroffen, sobald EIN Mitglied in der Menge liegt.
            DoppelGruppen doppelGDiag = null;
            if (mitDoppelstunden)
            {
                doppelGDiag = DoppelGruppen.Baue(model, x, blocks, slots);

                bool GruppeAusgeschlossen(DoppelGruppen.Gruppe g) =>
                    doppelstundenAusschlussFürUNr != null &&
                    g.Mitglieder.Any(b => doppelstundenAusschlussFürUNr.Contains(blocks[b].UNr));

                int GruppeMinD(DoppelGruppen.Gruppe g) =>
                    (ignoriereMinDoppelFürUNr != null &&
                     g.Mitglieder.Any(b => ignoriereMinDoppelFürUNr.Contains(blocks[b].UNr)))
                        ? 0 : g.MinDoppel;

                // Große Pausen ((E) = OR über Mitglieder)
                if (grossePausen != null && grossePausen.Count > 0)
                    foreach (var g in doppelGDiag.Gruppen)
                    {
                        if (g.DoppelÜberPauseErlaubt) continue;
                        for (int s = 0; s < S - 1; s++)
                        {
                            if (g.D[s] == null) continue;
                            bool istPause = grossePausen.Any(p =>
                                p.stundeVor == slots[s].Stunde && p.stundeNach == slots[s + 1].Stunde);
                            if (istPause) model.Add(g.D[s] == 0);
                        }
                    }

                // MinDoppel / MaxDoppel (aggregiert; Ausschluss = Min UND Max weg)
                foreach (var g in doppelGDiag.Gruppen)
                {
                    if (GruppeAusgeschlossen(g)) continue;
                    if (FachBeliebigOft(g.Fach)) continue; // "beliebig oft am Tag": keine Min/Max

                    int minD = GruppeMinD(g);
                    int maxD = g.MaxDoppel;

                    var dVars = new List<BoolVar>();
                    for (int s = 0; s < S - 1; s++)
                        if (g.D[s] != null) dVars.Add(g.D[s]);
                    if (dVars.Count > 0)
                    {
                        model.Add(LinearExpr.Sum(dVars) >= minD);
                        model.Add(LinearExpr.Sum(dVars) <= maxD);
                    }
                }

                // Minimum je UNr aus eigenen Stunden (wie im echten Solver)
                for (int b = 0; b < B; b++)
                {
                    if (!doppelGDiag.EigenNötig(b)) continue;
                    if (doppelstundenAusschlussFürUNr != null &&
                        doppelstundenAusschlussFürUNr.Contains(blocks[b].UNr)) continue;
                    if (ignoriereMinDoppelFürUNr != null &&
                        ignoriereMinDoppelFürUNr.Contains(blocks[b].UNr)) continue;
                    DoppelGruppen.FordereEigene(model, x, slots, b, doppelGDiag.EigenMinimum[b]);
                }

                // ZUSAMMENHANGS-CONSTRAINT (pro Gruppe): xOcc(Tag) <= 1 + 2*dSum(Tag).
                // x-Zählung KKK-aware über BaueFachKlasseTagVars. A/B-Gruppen werden
                // hier übersprungen (getrennte Wochen würden die x-Summe sonst
                // fälschlich verdoppeln) — Diagnose-Sonderfall; im echten Solver gibt
                // es diesen Constraint ohnehin nicht.
                if (mitZusammenhangsConstraint)
                    foreach (var tag in tage)
                    {
                        var daySlotsD = slots
                            .Select((z, i) => new { z, i })
                            .Where(z => z.z.WTag == tag)
                            .Select(z => z.i)
                            .ToList();
                        var daySlotsDSet = new HashSet<int>(daySlotsD);

                        foreach (var g in doppelGDiag.Gruppen)
                        {
                            if (GruppeAusgeschlossen(g)) continue;
                            if (FachBeliebigOft(g.Fach)) continue; // "beliebig oft am Tag"
                            if (g.MaxDoppel <= 0) continue;       // ohne Doppel-Vorgabe greift limit=1
                            if (g.HatABTrennung) continue;        // A/B: x-Summe nicht eindeutig

                            var xOcc = BaueFachKlasseTagVars(
                                model, x, blocks, g.Mitglieder, daySlotsD,
                                $"diag_zus_{tag}_{g.Klasse}_{g.Fach}");
                            if (xOcc.Count == 0) continue;

                            var dVarsTag = new List<BoolVar>();
                            foreach (var s in daySlotsD)
                                if (s + 1 < S && daySlotsDSet.Contains(s + 1) && g.D[s] is not null)
                                    dVarsTag.Add(g.D[s]);

                            model.Add(LinearExpr.Sum(xOcc) <= 1 + 2 * LinearExpr.Sum(dVarsTag));
                        }
                    }

                // Verbot späte Doppelstunden (Fix-Ausnahme: beide Slots durch
                // Mitglieder fixiert -> bewusst gesetzt, Verbot aus)
                if (verbotSpäteDoppel)
                    foreach (var g in doppelGDiag.Gruppen)
                        for (int s = 0; s < S - 1; s++)
                        {
                            if (g.D[s] == null) continue;
                            if (slots[s].Stunde < PlanBewertung.ErsteSpaeteStunde) continue;
                            bool beideFixiert =
                                g.Mitglieder.Any(b => slots[s    ].FixUNrn.Contains(blocks[b].UNr)) &&
                                g.Mitglieder.Any(b => slots[s + 1].FixUNrn.Contains(blocks[b].UNr));
                            if (beideFixiert) continue;
                            model.Add(g.D[s] == 0);
                        }
            }

            // freeDiag wird im FreeDay-Block belegt und im FreeHour-Block fuer
            // die Additivitaets-Kopplung (free + freeBand <= 1) referenziert.
            // Bleibt null, wenn keine freien Tage im Modell sind -> keine Kopplung.
            BoolVar[,] freeDiag = null;

            // === OPTIONAL: FreeDay ===
            if (mitFreeDay && extraFreieTage != null && extraFreieTage.Count > 0)
            {
                var lehrerListeD = blocks.SelectMany(b => b.Teile).Select(t => t.Lehrer).Distinct().ToList();
                var tageListeD = slots.Select(s => s.WTag).Distinct().ToList();

                var free = new BoolVar[lehrerListeD.Count, tageListeD.Count];
                for (int l = 0; l < lehrerListeD.Count; l++)
                    for (int day = 0; day < tageListeD.Count; day++)
                        free[l, day] = model.NewBoolVar($"d_free_{l}_{day}");
                freeDiag = free;

                for (int l = 0; l < lehrerListeD.Count; l++)
                {
                    string name = lehrerListeD[l];
                    if (!extraFreieTage.ContainsKey(name)) continue;
                    // Mindestens N freie Tage (identisch zu PlanenIntern; die harte
                    // Auswahl der Lehrer erfolgt bereits über extraFreieTageHart).
                    model.Add(LinearExpr.Sum(
                        Enumerable.Range(0, tageListeD.Count).Select(day => free[l, day])
                    ) >= extraFreieTage[name]);
                }

                // Fix-freie Tage: an Tagen, an denen der Lehrer per ZWL an ALLEN
                // Stunden -3-gesperrt ist, zählt der (ohnehin leere) Tag NICHT als
                // gewählter freier Tag -> free=0. Identisch zu PlanenIntern; ZWK
                // bleibt bewusst außen vor.
                for (int l = 0; l < lehrerListeD.Count; l++)
                {
                    string lehrer = lehrerListeD[l];
                    for (int day = 0; day < tageListeD.Count; day++)
                    {
                        string tag = tageListeD[day];
                        bool istFixFrei = slots
                            .Where(s => s.WTag == tag)
                            .All(s => s.LehrerWunsch.TryGetValue(lehrer, out int lw) && lw == -3);
                        if (istFixFrei)
                            model.Add(free[l, day] == 0);
                    }
                }

                FreeDayConstraint.Add(model, x, free, blocks, slots, lehrerListeD, tageListeD, B);
            }

            // === OPTIONAL: FreeHour (Teilband) ===
            if (mitFreeHour && extraFreieStunden != null && extraFreieStunden.Count > 0 &&
                freieStundenBereich != null)
            {
                var lehrerListeH = blocks.SelectMany(b => b.Teile).Select(t => t.Lehrer).Distinct().ToList();
                var tageListeH = slots.Select(s => s.WTag).Distinct().ToList();

                var freeBand = new BoolVar[lehrerListeH.Count, tageListeH.Count];
                for (int l = 0; l < lehrerListeH.Count; l++)
                    for (int day = 0; day < tageListeH.Count; day++)
                        freeBand[l, day] = model.NewBoolVar($"d_freeBand_{l}_{day}");

                for (int l = 0; l < lehrerListeH.Count; l++)
                {
                    string name = lehrerListeH[l];
                    if (!extraFreieStunden.ContainsKey(name)) continue;
                    if (!freieStundenBereich.TryGetValue(name, out var bereich)) continue;

                    // Mindestens N freie Band-Tage (die harte Auswahl der Lehrer
                    // ist bereits über extraFreieStunden/freieStundenBereich erfolgt).
                    model.Add(LinearExpr.Sum(
                        Enumerable.Range(0, tageListeH.Count).Select(day => freeBand[l, day])
                    ) >= extraFreieStunden[name]);

                    // Fix-Sperre / Additivitaet zu ZWL: beruehrt das Band an
                    // diesem Tag AUCH NUR EINE per ZWL (-3) gesperrte Stunde
                    // (oder existiert das Band nicht), zaehlt der Tag NICHT als
                    // frei gewaehltes Band -> freeBand = 0. Identisch zu
                    // PlanenIntern, damit die Diagnose dieselbe Haerte abbildet.
                    for (int day = 0; day < tageListeH.Count; day++)
                    {
                        string tag = tageListeH[day];
                        var bandSlots = slots
                            .Where(s => s.WTag == tag && s.Stunde >= bereich.von && s.Stunde <= bereich.bis)
                            .ToList();
                        if (bandSlots.Count == 0)
                        {
                            model.Add(freeBand[l, day] == 0);
                            continue;
                        }
                        bool bandBeruehrtZwlFrei = bandSlots.Any(s =>
                            s.LehrerWunsch.TryGetValue(name, out int lw) && lw == -3);
                        if (bandBeruehrtZwlFrei)
                            model.Add(freeBand[l, day] == 0);
                    }

                    // Additivitaet zu den freien Tagen: nur wenn der FreeDay-Block
                    // ebenfalls aktiv war (freeDiag belegt) und die Lehrer-/Tage-
                    // Indizes deckungsgleich sind (gleiche Herleitung aus
                    // blocks/slots). Dann darf ein Tag nicht zugleich freier Tag
                    // und freies Band sein -> identische Haerte wie PlanenIntern.
                    if (freeDiag != null &&
                        freeDiag.GetLength(0) == lehrerListeH.Count &&
                        freeDiag.GetLength(1) == tageListeH.Count)
                    {
                        for (int day = 0; day < tageListeH.Count; day++)
                            model.Add(freeDiag[l, day] + freeBand[l, day] <= 1);
                    }
                }

                FreeHourConstraint.Add(model, x, freeBand, blocks, slots, lehrerListeH, tageListeH, freieStundenBereich, B);
            }

            // === OPTIONAL: Spät-Früh (harte -3-Regel) ===
            if (mitSpätFrüh && lehrerSpätFrühMinus3Hart != null && lehrerSpätFrühMinus3Hart.Count > 0)
                AddHarteSpätFrüh(model, x, blocks, slots, B, S,
                    lehrerSpätFrühMinus3Hart, spätGrenzeFolgetag, frühGrenzeFolgetag, schwelleStdTagVortag);

            // === OPTIONAL: Fach pro Klasse pro Tag max 2 ===
            if (mitFachProKlasseProTag)
            {
                var fachKlasseMap = new Dictionary<(string klasse, string fach), HashSet<int>>();
                for (int b = 0; b < B; b++)
                    foreach (var t in blocks[b].Teile)
                        foreach (var k in t.Klassen)
                        {
                            var key = (k, t.Fach);
                            if (!fachKlasseMap.ContainsKey(key)) fachKlasseMap[key] = new HashSet<int>();
                            fachKlasseMap[key].Add(b);
                        }
                foreach (var tag in tage)
                {
                    var daySlots = slots
                        .Select((z, i) => new { z, i })
                        .Where(z => z.z.WTag == tag)
                        .Select(z => z.i)
                        .ToList();
                    var daySlotsSet = new HashSet<int>(daySlots);
                    foreach (var kv in fachKlasseMap)
                    {
                        if (FachBeliebigOft(kv.Key.fach)) continue; // "beliebig oft am Tag"
                        var vars = BaueFachKlasseTagVars(model, x, blocks, kv.Value, daySlots, $"diag_fpkt_{tag}_{kv.Key.klasse}_{kv.Key.fach}");

                        if (doppelGDiag != null)
                        {
                            // Exakt wie im echten Solver: Sum(x) <= 1 + hatDoppel.
                            // hatDoppel jetzt UNr-übergreifend aus der (Klasse,Fach)-
                            // Gruppe (DoppelGruppen), A/B-zweispurig, KKK-parallel als
                            // eine Stunde. Zwei benachbarte Einzelstunden desselben
                            // Fachs aus zwei UNrn bilden damit eine erlaubte Doppelstunde.
                            var ggFK = doppelGDiag.Finde(kv.Key.klasse, kv.Key.fach);
                            var doppelVars = new List<BoolVar>();
                            if (ggFK != null)
                                foreach (var s in daySlots)
                                {
                                    if (s + 1 >= S) continue;
                                    if (!daySlotsSet.Contains(s + 1)) continue;
                                    if (ggFK.D[s] == null) continue;
                                    doppelVars.Add(ggFK.D[s]);
                                }
                            var hatDoppel = model.NewBoolVar("diag_hatDoppel");
                            if (doppelVars.Count > 0)
                            {
                                foreach (var dv in doppelVars)
                                    model.Add(hatDoppel >= dv);
                                model.Add(hatDoppel <= LinearExpr.Sum(doppelVars));
                            }
                            else
                            {
                                model.Add(hatDoppel == 0);
                            }
                            model.Add(LinearExpr.Sum(vars) <= 1 + hatDoppel);
                        }
                        else
                        {
                            // Ohne modellierte Doppelstunden (frühe Diagnose-Stufe): loser <= 2.
                            model.Add(LinearExpr.Sum(vars) <= 2);
                        }
                    }
                }
            }

            // === OPTIONAL: harte StD-Regeln (Hohlstunden/Folge/Einzel) ===
            if (stdRegelnHart != null && stdRegelnHart.Count > 0)
                AddHarteStdRegeln(model, x, blocks, slots, B, S, stdRegelnHart);

            // === OPTIONAL: Verbot Bad units (späte päd. Einheiten je Lehrer) ===
            if (verbotBadUnitsLehrer != null && verbotBadUnitsLehrer.Count > 0)
                PlanBewertung.AddVerbotBadUnits(model, x, blocks, slots, verbotBadUnitsLehrer);

            // === OPTIONAL: Vber in der 1. Stunde nur mit Unterricht in der 2. ===
            if (mitVberErsteStunde)
                new VberErsteStunde(blocks, slots).BaueModell(model, x);

            // === OPTIONAL: Bereitschaften in der 1. Stunde (Mindest- und Höchstzahl) ===
            if (bereitschaftHart != null)
                new BereitschaftsPlan(bereitschaftHart, blocks, slots).BaueModell(
                    model, x, mindestzahl: true, höchstzahl: true, mitStrafen: false);

            var solver = new CpSolver();
            solver.StringParameters = $"max_time_in_seconds:{timeoutSekunden}";

            // Auch die (oft kurzen, aber zahlreichen) Diagnose-Läufe hängen am
            // Abbruch-Token — sonst summieren sich die Einzel-Timeouts nach
            // einem Abbruch zu spürbaren Wartezeiten.
            using var reg = HängeAbbruchAn(solver, _laufAbbruch);
            return solver.Solve(model);
        }

        // Klartext der harten Regeln eines Lehrers fuer die Diagnose-Ausgabe.
        internal static string BeschreibeHarteRegeln(LehrerStammdaten sd)
        {
            var teile = new List<string>();
            if (sd.HohlWocheHart && sd.HohlStdMax.HasValue)
                teile.Add($"max {sd.HohlStdMax.Value} Hohlstunden/Woche");
            if (sd.FolgeHart && sd.StdFolge.HasValue)
                teile.Add($"max {sd.StdFolge.Value} Stunden am Stück");
            if (sd.StdTagHart)
                teile.Add($"Std./Tag {sd.StdTagMin ?? 0}-{sd.StdTagMax ?? 0}");
            if (sd.DoppelHohlHart) teile.Add("keine Doppel-Hohlstunde");
            if (sd.DreifachHohlHart) teile.Add("keine Dreifach-Hohlstunde");
            return $"'{sd.Name}': {string.Join(", ", teile)}";
        }

        // =====================================================
        // Harte StD-Regeln (Sheet StD, Spalten "... hart") in ein Modell
        // einbauen. Wird von zwei Stellen benutzt:
        //   1) LöseModellMitFlags (Diagnose-Stufe 6)
        //   2) PlanVerbesserung.LnsSubSolver — dessen Teilmodell hat ebenfalls
        //      ein volles x[B,S] (nicht freigegebene Bloecke sind dort fixiert),
        //      passt also unveraendert.
        // Deshalb internal statt private: eine Formulierung, zwei Modelle —
        // sonst laufen die Varianten frueher oder spaeter auseinander.
        //
        // Bewusst eigenstaendig statt aus PlanenIntern herausgeloest: dort sind
        // die Variablen mit den weichen Strafvariablen verflochten, hier wird
        // nur der harte Anteil gebraucht. Die u-Variablen (Lehrer hat in Slot
        // Unterricht) und die Muster-Formulierungen sind identisch zu
        // PlanenIntern — bei Aenderungen dort muss das hier mitgezogen werden.
        //
        // 'stdRegelnHart' enthaelt NUR Lehrer mit mindestens einem harten Flag;
        // wer nur Strafen hat, gehoert nicht hinein, sonst meldet die Diagnose
        // False-Positives (gleiches Vorgehen wie bei extraFreieTageHart).
        // =====================================================
        internal static void AddHarteStdRegeln(
            CpModel model, BoolVar[,] x,
            List<UnterrichtsBlock> blocks, List<ZeitSlot> slots, int B, int S,
            Dictionary<string, LehrerStammdaten> stdRegelnHart)
        {
            var tageListe = slots.Select(s => s.WTag).Distinct().ToList();

            int lIdx = 0;
            foreach (var kv in stdRegelnHart)
            {
                string lName = kv.Key;
                var sd = kv.Value;
                if (sd == null || !sd.HatHarteRegel) continue;
                int l = lIdx++;

                var lehrerBlöcke = Enumerable.Range(0, B)
                    .Where(b => blocks[b].Teile.Any(t => t.Lehrer == lName))
                    .ToList();
                if (lehrerBlöcke.Count == 0) continue;
                // Verplante Vber-Stunden zählen als Hohlstunden, auch am Rand des
                // Tages (Hohlstunden.cs). Ohne sie bleibt das Modell wie bisher.
                var unterrichtsBlöcke = lehrerBlöcke
                    .Where(b => !Hohlstunden.NurVber(blocks[b], lName)).ToList();
                bool hatVber = unterrichtsBlöcke.Count < lehrerBlöcke.Count;

                var hohlVarsLehrer = new List<BoolVar>();

                for (int dayIdx = 0; dayIdx < tageListe.Count; dayIdx++)
                {
                    string tag = tageListe[dayIdx];
                    var tagesSlots = Enumerable.Range(0, S)
                        .Where(s => slots[s].WTag == tag)
                        .OrderBy(s => slots[s].Stunde)
                        .ToList();
                    if (tagesSlots.Count < 2) continue;

                    int n = tagesSlots.Count;
                    var u = new BoolVar[n];
                    for (int si = 0; si < n; si++)
                    {
                        int sIdx = tagesSlots[si];
                        u[si] = model.NewBoolVar($"d_u_{l}_{dayIdx}_{si}");
                        var blöckeInSlot = lehrerBlöcke.Select(b => x[b, sIdx]).ToList();
                        if (blöckeInSlot.Count == 0) { model.Add(u[si] == 0); continue; }
                        foreach (var bv in blöckeInSlot)
                            model.Add(u[si] >= bv);
                        model.Add(LinearExpr.Sum(blöckeInSlot) >= u[si]);
                    }

                    // "vorher"/"rest" beschreiben, ob VOR bzw. NACH einem Slot
                    // am selben Tag ueberhaupt noch Unterricht liegt. Beide
                    // werden von der Hohlstunden- und der Dreifach-Regel
                    // gebraucht, daher einmal gemeinsam gebaut.
                    //   rest[si]   = in si oder spaeter ist Unterricht
                    //   vorher[si] = vor si (echt frueher) ist Unterricht
                    bool hohlMitVber = hatVber &&
                        (sd.HohlWocheHart || sd.DoppelHohlHart || sd.DreifachHohlHart);
                    bool brauchtKetten = sd.HohlWocheHart || sd.DreifachHohlHart || hohlMitVber;
                    BoolVar[]? rest = null;
                    BoolVar[]? vorher = null;

                    if (brauchtKetten)
                    {
                        rest = new BoolVar[n];
                        rest[n - 1] = u[n - 1];
                        for (int si = n - 2; si >= 0; si--)
                        {
                            rest[si] = model.NewBoolVar($"d_rest_{l}_{dayIdx}_{si}");
                            model.Add(rest[si] >= u[si]);
                            model.Add(rest[si] >= rest[si + 1]);
                            model.Add(rest[si] <= u[si] + rest[si + 1]);
                        }
                    }

                    if (sd.HohlWocheHart || hohlMitVber)
                    {
                        vorher = new BoolVar[n];
                        vorher[0] = model.NewBoolVar($"d_vorher_{l}_{dayIdx}_0");
                        model.Add(vorher[0] == 0);
                        for (int si = 1; si < n; si++)
                        {
                            vorher[si] = model.NewBoolVar($"d_vorher_{l}_{dayIdx}_{si}");
                            model.Add(vorher[si] >= u[si - 1]);
                            model.Add(vorher[si] >= vorher[si - 1]);
                            model.Add(vorher[si] <= u[si - 1] + vorher[si - 1]);
                        }
                    }

                    if (hohlMitVber)
                    {
                        var unterricht = Hohlstunden.BaueUnterricht(model, $"d_unt_{l}_{dayIdx}",
                            tagesSlots.Select(sIdx => unterrichtsBlöcke.Select(b => x[b, sIdx]).ToList()).ToList());
                        var hohl = Hohlstunden.BaueSolver(
                            model, $"d_hohlV_{l}_{dayIdx}", u, unterricht, vorher!, rest!);
                        if (sd.HohlWocheHart) hohlVarsLehrer.AddRange(hohl);
                        if (sd.DoppelHohlHart)
                            for (int von = 0; von + 1 < n; von++)
                                model.Add(Hohlstunden.BaueDoppel(
                                    model, $"d_doppelhohlV_{l}_{dayIdx}_{von}", hohl, von) == 0);
                        if (sd.DreifachHohlHart)
                            for (int von = 0; von + 2 < n; von++)
                                model.Add(Hohlstunden.BaueDreifach(
                                    model, $"d_dreihohlV_{l}_{dayIdx}_{von}", hohl, von) == 0);
                    }

                    for (int si = 1; si < n - 1 && !hohlMitVber; si++)
                    {
                        if (sd.HohlWocheHart)
                        {
                            // Hohlstunde = frei, und am selben Tag liegt davor
                            // IRGENDWO und danach IRGENDWO Unterricht. Nicht nur
                            // die direkten Nachbarn: sonst zaehlt eine Luecke von
                            // zwei oder drei Stunden am Stueck als null, und
                            // "Hohlmax Woche hart" liefe ins Leere. Diese Definition
                            // ist identisch zu der in PlanBewertung.
                            var hohlVar = model.NewBoolVar($"d_hohl_{l}_{dayIdx}_{si}");
                            model.Add(hohlVar >= vorher![si] + rest![si + 1] - u[si] - 1);
                            model.Add(hohlVar <= 1 - u[si]);
                            model.Add(hohlVar <= vorher![si]);
                            model.Add(hohlVar <= rest![si + 1]);
                            hohlVarsLehrer.Add(hohlVar);
                        }

                        if (sd.DoppelHohlHart && si >= 2)
                        {
                            var doppelVar = model.NewBoolVar($"d_doppelhohl_{l}_{dayIdx}_{si}");
                            model.Add(doppelVar >= u[si - 2] + u[si + 1] - u[si - 1] - u[si] - 1);
                            model.Add(doppelVar == 0);
                        }
                    }

                    if (sd.DreifachHohlHart && !hohlMitVber)
                    {
                        // rest[si] (oben gebaut): ab hier kommt noch Unterricht.
                        // Ohne diese Bedingung waere auch ein frueher Feierabend
                        // eine "Dreifach-Hohlstunde".
                        for (int si = 1; si + 3 < n; si++)
                        {
                            var dreiVar = model.NewBoolVar($"d_dreihohl_{l}_{dayIdx}_{si}");
                            model.Add(dreiVar >= u[si - 1] + rest![si + 3]
                                                 - u[si] - u[si + 1] - u[si + 2] - 1);
                            model.Add(dreiVar == 0);
                        }
                    }

                    if (sd.StdTagHart)
                    {
                        var sumVar = model.NewIntVar(0, n, $"d_sum_{l}_{dayIdx}");
                        model.Add(sumVar == LinearExpr.Sum(u));

                        int mx = sd.StdTagMax ?? n;
                        if (mx < n) model.Add(sumVar <= mx);           // Obergrenze immer

                        int mn = sd.StdTagMin ?? 0;
                        if (mn >= 2)
                        {
                            // Untergrenze nur an Unterrichtstagen: sumVar == 0 ODER sumVar >= mn.
                            var teaches = model.NewBoolVar($"d_stdtag_teaches_{l}_{dayIdx}");
                            model.Add(sumVar >= 1).OnlyEnforceIf(teaches);
                            model.Add(sumVar == 0).OnlyEnforceIf(teaches.Not());
                            model.Add(sumVar >= mn).OnlyEnforceIf(teaches);
                        }
                    }

                    if (sd.FolgeHart && sd.StdFolge.HasValue)
                    {
                        int limit = sd.StdFolge.Value;
                        for (int si = 0; si <= n - (limit + 1); si++)
                            model.Add(LinearExpr.Sum(
                                Enumerable.Range(si, limit + 1).Select(idx => u[idx])) <= limit);
                    }
                }

                if (sd.HohlWocheHart && sd.HohlStdMax.HasValue && hohlVarsLehrer.Count > 0)
                    model.Add(LinearExpr.Sum(hohlVarsLehrer) <= sd.HohlStdMax.Value);
            }
        }

        // =====================================================
        // Harte "Später Tag -> späterer Beginn am Folgetag"-Regel für die
        // gelisteten Lehrer (nur die -3-/harten). Formulierung IDENTISCH zum
        // weichen Zweig in PlanenIntern (gleiche Schwellen, gleiches Std./Tag-
        // Gating), damit Diagnose- und Verbesserungs-Modelle exakt dieselbe
        // Härte abbilden. Baut eigene Hilfs-Booleans auf dem übergebenen x[B,S].
        // =====================================================
        internal static void AddHarteSpätFrüh(
            CpModel model, BoolVar[,] x,
            List<UnterrichtsBlock> blocks, List<ZeitSlot> slots, int B, int S,
            HashSet<string> lehrerHart,
            int spätGrenzeFolgetag, int frühGrenzeFolgetag, int schwelleStdTagVortag,
            // Tagespaare (Lehrkraft, Index des Vortags), an denen die Regel NICHT
            // gilt – genutzt von "14. Lösung verbessern" für Verstöße, die der
            // Ausgangsplan schon hat. null = Regel gilt überall.
            Func<string, int, bool> dulden = null)
        {
            if (lehrerHart == null || lehrerHart.Count == 0) return;

            var tageListe = slots.Select(s => s.WTag).Distinct().ToList();
            if (tageListe.Count < 2) return;

            var lehrerListe = blocks.SelectMany(b => b.Teile)
                .Select(t => t.Lehrer).Distinct().ToList();

            for (int l = 0; l < lehrerListe.Count; l++)
            {
                string name = lehrerListe[l];
                if (!lehrerHart.Contains(name)) continue;

                var lehrerBlöcke = Enumerable.Range(0, B)
                    .Where(b => blocks[b].Teile.Any(t => t.Lehrer == name))
                    .ToList();
                if (lehrerBlöcke.Count == 0) continue;

                for (int d = 0; d < tageListe.Count - 1; d++)
                {
                    if (dulden != null && dulden(name, d)) continue;

                    string tagD = tageListe[d];
                    string tagN = tageListe[d + 1];

                    var spätSlots = Enumerable.Range(0, S)
                        .Where(s => slots[s].WTag == tagD && slots[s].Stunde >= spätGrenzeFolgetag)
                        .ToList();
                    var frühSlots = Enumerable.Range(0, S)
                        .Where(s => slots[s].WTag == tagN && slots[s].Stunde <= frühGrenzeFolgetag)
                        .ToList();
                    if (spätSlots.Count == 0 || frühSlots.Count == 0) continue;

                    var spätLits = lehrerBlöcke
                        .SelectMany(b => spätSlots.Select(s => x[b, s])).ToList();
                    var spätTag = model.NewBoolVar($"dsf_spaet_{l}_{d}");
                    model.Add(LinearExpr.Sum(spätLits) >= 1).OnlyEnforceIf(spätTag);
                    model.Add(LinearExpr.Sum(spätLits) == 0).OnlyEnforceIf(spätTag.Not());

                    var frühLits = lehrerBlöcke
                        .SelectMany(b => frühSlots.Select(s => x[b, s])).ToList();
                    var frühStart = model.NewBoolVar($"dsf_frueh_{l}_{d}");
                    model.Add(LinearExpr.Sum(frühLits) >= 1).OnlyEnforceIf(frühStart);
                    model.Add(LinearExpr.Sum(frühLits) == 0).OnlyEnforceIf(frühStart.Not());

                    var triggerLits = new List<BoolVar> { spätTag };
                    if (schwelleStdTagVortag > 0)
                    {
                        var stdTagLits = lehrerBlöcke
                            .SelectMany(b => Enumerable.Range(0, S)
                                .Where(s => slots[s].WTag == tagD)
                                .Select(s => x[b, s]))
                            .ToList();
                        var stdTagSum = model.NewIntVar(0, stdTagLits.Count, $"dsf_stdtag_{l}_{d}");
                        model.Add(stdTagSum == LinearExpr.Sum(stdTagLits));
                        var vieleStdTag = model.NewBoolVar($"dsf_viele_{l}_{d}");
                        model.Add(stdTagSum >= schwelleStdTagVortag + 1).OnlyEnforceIf(vieleStdTag);
                        model.Add(stdTagSum <= schwelleStdTagVortag).OnlyEnforceIf(vieleStdTag.Not());
                        triggerLits.Add(vieleStdTag);
                    }

                    var alle = new List<BoolVar>(triggerLits) { frühStart };
                    model.Add(LinearExpr.Sum(alle) <= alle.Count - 1);
                }
            }
        }

        // Convenience-Wrapper für Aufrufe ohne neuen Constraints
        private static CpSolverStatus LöseDiagnoseModell(
            List<UnterrichtsBlock> blocks, List<ZeitSlot> slots, int B, int S,
            HashSet<string> ignoriereSperrenDieserLehrer)
        {
            return LöseModellMitFlags(blocks, slots, B, S,
                ignoriereSperrenDieserLehrer,
                mitKlassenSperren: true,
                fachraumLimit: null, mitRäume: false,
                extraFreieTage: null, mitFreeDay: false,
                grossePausen: null, verbotSpäteDoppel: false, mitDoppelstunden: false,
                mitFachProKlasseProTag: false);
        }

        // =====================================================
        // Einzel-Infeasible-Diagnose (nur bei INFEASIBLE der Hauptsuche):
        // Testet für jede einzelne nicht-ignorierte Klasse und für jede
        // Zeilentext2-Gruppe, ob deren Blöcke – zusammen mit den stets
        // mitgeführten FixUNr-Blöcken – schon allein infeasible sind.
        // Verwendet denselben harten Constraint-Satz wie der echte Solver
        // (Endstufe der Sequenzdiagnose). Gibt true zurück, wenn mindestens
        // eine Klasse/Gruppe allein infeasible ist – dann kann die Tauschphase
        // entfallen. Timeouts liefern 'Unknown' (nicht Infeasible) und werden
        // daher konservativ NICHT als Ursache gemeldet.
        // =====================================================
        // =====================================================
        // Automatische Klassen-Grobprüfung bei Unlösbarkeit:
        // Für jede Klasse gegenüberstellen, wie viele Slots ihr Unterricht
        // MINDESTENS braucht und wie viele Slots laut ZWK überhaupt frei sind
        // (KlassenWunsch != -3). Parallelität wird berücksichtigt, damit keine
        // Falschmeldungen entstehen:
        //  - KKK-parallele Blöcke (gleiches nicht-leeres KKK) belegen dieselben
        //    Slots -> je (WochenGruppe,KKK)-Gruppe zählt nur max(Wst).
        //  - A-/B-Wochen-Blöcke teilen sich physische Slots -> benötigt =
        //    (jede Woche) + max(A-Woche, B-Woche).
        // Es ist eine notwendige Bedingung: benötigt > frei => sicher unlösbar.
        // =====================================================
        private static void PruefeKlassenUeberbelegung(
            List<UnterrichtsBlock> blocks, List<ZeitSlot> slots, Action<string> log)
        {
            int S = slots.Count;

            var klassen = new HashSet<string>();
            foreach (var b in blocks)
                foreach (var t in b.Teile)
                    foreach (var k in t.Klassen)
                        if (!string.IsNullOrWhiteSpace(k)) klassen.Add(k);

            bool eineGemeldet = false;

            foreach (var k in klassen.OrderBy(x => x))
            {
                // Freie Slots dieser Klasse (nicht -3 in ZWK).
                int frei = 0;
                for (int s = 0; s < S; s++)
                {
                    if (slots[s].KlassenWunsch != null &&
                        slots[s].KlassenWunsch.TryGetValue(k, out int kw) && kw == -3)
                        continue;
                    frei++;
                }

                // Pflichtstunden bestimmen. Wichtig (ClassConstraint):
                //  - Gleiches nicht-leeres KKK koexistiert IMMER, auch ueber
                //    Wochengruppen hinweg -> je KKK-Gruppe zaehlt nur max(Wst).
                //  - Wochencharakter einer Einheit: nur "A", wenn ALLE Mitglieder
                //    "A" sind; nur "B", wenn alle "B"; sonst "jede Woche" (E).
                //  - Nur echte A-/B-Einheiten koennen sich einen physischen Slot
                //    teilen -> benoetigt = E + max(A, B).
                var klassenBloecke = blocks.Where(blk => blk.Teile.Any(t => t.Klassen.Contains(k))).ToList();

                var kkkGruppen = new Dictionary<string, List<UnterrichtsBlock>>();
                var einzelBloecke = new List<UnterrichtsBlock>();
                foreach (var blk in klassenBloecke)
                {
                    string kkk = (blk.KKK ?? "").Trim();
                    if (kkk.Length > 0)
                    {
                        if (!kkkGruppen.TryGetValue(kkk, out var lst)) { lst = new List<UnterrichtsBlock>(); kkkGruppen[kkk] = lst; }
                        lst.Add(blk);
                    }
                    else einzelBloecke.Add(blk);
                }

                string WocheVon(IEnumerable<UnterrichtsBlock> gruppe)
                {
                    var wgs = gruppe.Select(g =>
                    {
                        string w = (g.WochenGruppe ?? "").Trim().ToUpperInvariant();
                        return (w == "A" || w == "B") ? w : "";
                    }).Distinct().ToList();
                    if (wgs.Count == 1 && wgs[0] == "A") return "A";
                    if (wgs.Count == 1 && wgs[0] == "B") return "B";
                    return "";  // gemischt oder "jede Woche" -> belegt beide Wochen
                }

                // Ausnahmen ZWK: Blöcke, deren -3-Klassensperre für DIESE Klasse
                // block-weit abgeschaltet ist, dürfen auch in sonst gesperrten
                // Slots liegen (identisch zum echten Modell, s. Klassen-Sperren:
                // "if (AusnahmenZwk.Aktuell.IstIgnoriert(...)) continue;"). Sie
                // konkurrieren daher NICHT um die freien (nicht-(-3)) Slots,
                // sondern dürfen alle S Slots nutzen. Deshalb zwei getrennte
                // Bedarfssummen. Ein KKK-Verbund gilt nur dann als befreit, wenn
                // ALLE seine Mitglieder befreit sind (er liegt parallel in einem
                // Slot; ein einziger nicht-befreiter Teil bindet ihn an die
                // freien Slots).
                bool GrpBefreit(IEnumerable<UnterrichtsBlock> grp) =>
                    grp.All(g => AusnahmenZwk.Aktuell.IstIgnoriert(g, k));

                // NUR nicht-befreite Einheiten -> müssen in die freien Slots.
                int e = 0, a = 0, bW = 0;
                // ALLE Einheiten (inkl. befreiter) -> müssen in die Gesamtzahl S.
                int eG = 0, aG = 0, bWG = 0;
                void AddEinheit(string woche, int wst, bool befreit)
                {
                    if (woche == "A") { aG += wst; if (!befreit) a += wst; }
                    else if (woche == "B") { bWG += wst; if (!befreit) bW += wst; }
                    else { eG += wst; if (!befreit) e += wst; }     // jede Woche
                }

                foreach (var grp in kkkGruppen.Values)
                    AddEinheit(WocheVon(grp), grp.Max(g => g.Wst), GrpBefreit(grp));   // KKK-parallel -> max
                foreach (var blk in einzelBloecke)
                    AddEinheit(WocheVon(new[] { blk }), blk.Wst, GrpBefreit(new[] { blk }));

                // Bedarf OHNE die befreiten Blöcke (müssen in die freien Slots):
                int benoetigt = e + Math.Max(a, bW);
                // Gesamtbedarf INKL. befreiter Blöcke (müssen in ALLE S Slots):
                int benoetigtGesamt = eG + Math.Max(aG, bWG);

                // Zwei unabhängige, jeweils notwendige Bedingungen:
                //  (1) benoetigt   > frei : die nicht befreiten Blöcke allein
                //      passen schon nicht in die freien Slots.
                //  (2) benoetigtGesamt > S : selbst unter Nutzung ALLER Slots
                //      (auch der -3-Slots, die nur die befreiten Blöcke nutzen
                //      dürfen) ist es zu viel — dann helfen auch die Ausnahmen
                //      nicht mehr.
                bool ueberFrei   = benoetigt > frei;
                bool ueberGesamt = benoetigtGesamt > S;

                if (ueberFrei || ueberGesamt)
                {
                    if (!eineGemeldet)
                    {
                        log("  [Klassencheck] Klassen mit mehr Pflichtunterricht als freien Slots (laut ZWK, Ausnahmen ZWK berücksichtigt) – das macht den Plan allein schon unlösbar:");
                        eineGemeldet = true;
                    }
                    if (ueberGesamt)
                    {
                        string abInfoG = (aG > 0 || bWG > 0) ? $"  [jede Woche {eG}, A {aG}, B {bWG}]" : "";
                        log($"     • {k}: {benoetigtGesamt} Pflicht-Slots (inkl. Ausnahmen), aber nur {S} Slots insgesamt → {benoetigtGesamt - S} zu viel – auch mit Ausnahmen ZWK unlösbar{abInfoG}");
                    }
                    else
                    {
                        string abInfo = (a > 0 || bW > 0) ? $"  [jede Woche {e}, A {a}, B {bW}]" : "";
                        log($"     • {k}: braucht mind. {benoetigt} freie Slots (ohne die per Ausnahmen ZWK befreiten Blöcke), hat aber nur {frei} freie → {benoetigt - frei} zu viel{abInfo}");
                    }
                }
            }

            if (!eineGemeldet)
                log("  [Klassencheck] Keine Klasse hat mehr Pflichtunterricht als freie Slots (laut ZWK).");
        }

        private static bool DiagnoseEinzelInfeasible(
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            Dictionary<string, int> fachraumLimit,
            Dictionary<string, int> extraFreieTage,
            List<(int stundeVor, int stundeNach)> grossePausen,
            bool verbotSpäteDoppel,
            bool verbotMinus2Lehrer,
            HashSet<string> lehrerFreiTageMinus2,
            HashSet<string> lehrerFreiTageMinus3,
            int zeitlimitSekunden,
            Action<string> log,
            HashSet<string> verbotBadUnitsLehrer = null,
            Dictionary<string, int> extraFreieStunden = null,
            Dictionary<string, (int von, int bis)> freieStundenBereich = null,
            HashSet<string> lehrerFreieStundenMinus2 = null,
            HashSet<string> lehrerFreieStundenMinus3 = null,
            // true, wenn zuvor schon Fix-Relax versucht wurde: die Tests hier
            // rechnen OHNE dessen Duldungen, das muss der Text dazusagen.
            bool nachFixRelax = false)
        {
            int S = slots.Count;

            // Automatische Grobprüfung: hat eine Klasse mehr Pflichtunterricht als
            // freie Slots (laut ZWK)? Läuft immer bei Unlösbarkeit.
            PruefeKlassenUeberbelegung(blocks, slots, log);

            // FixUNr-Blöcke: bleiben bei jedem Test hart im Spiel (mit ihren Fix-Slots).
            var fixUNrn = new HashSet<int>();
            foreach (var s in slots)
                foreach (var unr in s.FixUNrn)
                    fixUNrn.Add(unr);
            var fixBlöcke = blocks.Where(b => fixUNrn.Contains(b.UNr)).ToList();

            // Nur die HART erzwungenen freien Tage berücksichtigen (analog Sequenzdiagnose):
            // -3 immer, -2 nur bei aktivem Verbot. Sonst entstünden False-Positives.
            Dictionary<string, int> extraFreieTageHart = null;
            if (extraFreieTage != null && extraFreieTage.Count > 0)
            {
                extraFreieTageHart = new Dictionary<string, int>();
                foreach (var kv in extraFreieTage)
                {
                    bool hart = (lehrerFreiTageMinus3 != null && lehrerFreiTageMinus3.Contains(kv.Key))
                             || (verbotMinus2Lehrer && lehrerFreiTageMinus2 != null && lehrerFreiTageMinus2.Contains(kv.Key));
                    if (hart) extraFreieTageHart[kv.Key] = kv.Value;
                }
                if (extraFreieTageHart.Count == 0) extraFreieTageHart = null;
            }

            // Analog: nur die HART erzwungenen Bänder (-3, oder -2 mit Verbot).
            Dictionary<string, int> extraFreieStundenHart = null;
            Dictionary<string, (int von, int bis)> freieStundenBereichHart = null;
            if (extraFreieStunden != null && extraFreieStunden.Count > 0 && freieStundenBereich != null)
            {
                extraFreieStundenHart = new Dictionary<string, int>();
                freieStundenBereichHart = new Dictionary<string, (int von, int bis)>();
                foreach (var kv in extraFreieStunden)
                {
                    bool hart = (lehrerFreieStundenMinus3 != null && lehrerFreieStundenMinus3.Contains(kv.Key))
                             || (verbotMinus2Lehrer && lehrerFreieStundenMinus2 != null && lehrerFreieStundenMinus2.Contains(kv.Key));
                    if (hart && freieStundenBereich.TryGetValue(kv.Key, out var b))
                    {
                        extraFreieStundenHart[kv.Key] = kv.Value;
                        freieStundenBereichHart[kv.Key] = b;
                    }
                }
                if (extraFreieStundenHart.Count == 0) { extraFreieStundenHart = null; freieStundenBereichHart = null; }
            }

            int proTestLimit = Math.Max(3, Math.Min(zeitlimitSekunden, 10));

            // Löst die Teilmenge (Kandidat + FixUNr) mit den angegebenen Constraints.
            CpSolverStatus StatusMit(
                List<UnterrichtsBlock> subset,
                bool mitFreeDay, bool mitRäume, bool mitFachProKlasse, bool mitDoppel,
                Dictionary<string, int> freieTageHart,
                bool mitKeine3 = true, bool mitTagesregel = true, bool mitVerbotBad = true,
                bool mitFreeHour = true,
                bool mitLehrerSperren = true, bool mitKlassenSperren = true, bool mitUnterrichtSperren = true)
            {
                if (subset.Count == 0) return CpSolverStatus.Unknown;
                return LöseModellMitFlags(
                    subset, slots, subset.Count, S,
                    mitLehrerSperren
                        ? new HashSet<string>()
                        : new HashSet<string>(subset.SelectMany(b => b.Teile.Select(t => t.Lehrer))),
                    mitKlassenSperren: mitKlassenSperren,
                    fachraumLimit: mitRäume ? fachraumLimit : null,
                    mitRäume: mitRäume && fachraumLimit != null,
                    extraFreieTage: mitFreeDay ? freieTageHart : null,
                    mitFreeDay: mitFreeDay && freieTageHart != null,
                    grossePausen: mitDoppel ? grossePausen : null,
                    verbotSpäteDoppel: mitDoppel && verbotSpäteDoppel,
                    mitDoppelstunden: mitDoppel,
                    mitFachProKlasseProTag: mitFachProKlasse,
                    mitKeine3InFolge: mitKeine3,
                    mitTagesregel: mitTagesregel,
                    verbotMinus2Lehrer: verbotMinus2Lehrer,
                    verbotBadUnitsLehrer: mitVerbotBad ? verbotBadUnitsLehrer : null,
                    extraFreieStunden: mitFreeHour ? extraFreieStundenHart : null,
                    mitFreeHour: mitFreeHour && extraFreieStundenHart != null,
                    freieStundenBereich: mitFreeHour ? freieStundenBereichHart : null,
                    timeoutSekunden: proTestLimit,
                    mitUnterrichtSperren: mitUnterrichtSperren);
            }

            // Nur ein gefundener Plan zählt als "lösbar". Unknown (Zeitlimit oder
            // Abbruch) ist keine Aussage und darf nie als Ursache gelten.
            static bool IstLösbar(CpSolverStatus st) =>
                st == CpSolverStatus.Optimal || st == CpSolverStatus.Feasible;

            CpSolverStatus KandidatStatus(List<UnterrichtsBlock> teilmenge)
            {
                var subset = teilmenge.Concat(fixBlöcke).Distinct().ToList();
                return StatusMit(subset, true, true, true, true, extraFreieTageHart);
            }

            // Für einen bereits als infeasible erkannten Kandidaten: schaltet die
            // harten Constraints einzeln ab und meldet, welcher die Unlösbarkeit
            // auflöst (also (mit-)ursächlich ist). Bei 'freie Tage' zusätzlich den
            // konkreten Lehrer pinpointen.
            void BreakdownUrsache(List<UnterrichtsBlock> teilmenge)
            {
                var subset = teilmenge.Concat(fixBlöcke).Distinct().ToList();
                var ursachen = new List<string>();
                // Tests ohne Ergebnis (Zeitlimit) sind KEINE Ursache, sie werden
                // nur genannt. Nur ein gefundener Plan belegt die Wirkung.
                var unentschieden = new List<string>();

                void Teste(string name, Func<CpSolverStatus> test)
                {
                    if (AbbruchAngefordert) return;
                    var st = test();
                    if (IstLösbar(st)) ursachen.Add(name);
                    else if (st != CpSolverStatus.Infeasible && !AbbruchAngefordert) unentschieden.Add(name);
                }

                // Konflikt mit den FixUNr-Unterrichten? Kandidat OHNE Fix-Blöcke testen.
                if (teilmenge.Count > 0 && fixBlöcke.Count > 0)
                    Teste("Konflikt mit den FixUNr-Unterrichten", () =>
                        StatusMit(teilmenge.Distinct().ToList(), true, true, true, true, extraFreieTageHart));

                // Zeitsperren: je Blatt ein Test, aber nur wenn das Blatt für diese
                // Unterrichte überhaupt etwas sperrt.
                if (subset.Any(b => slots.Any(z => b.Teile.Any(t =>
                        z.LehrerWunsch.TryGetValue(t.Lehrer, out int lw) &&
                        (lw == -3 || (verbotMinus2Lehrer && lw == -2))))))
                    Teste("Sperren der Lehrkräfte (ZWL)", () =>
                        StatusMit(subset, true, true, true, true, extraFreieTageHart, mitLehrerSperren: false));
                if (subset.Any(b => slots.Any(z => b.Teile.Any(t => t.Klassen.Any(k =>
                        !AusnahmenZwk.Aktuell.IstIgnoriert(b, k) &&
                        z.KlassenWunsch.TryGetValue(k, out int kw) && kw == -3)))))
                    Teste("Sperren der Klassen (ZWK)", () =>
                        StatusMit(subset, true, true, true, true, extraFreieTageHart, mitKlassenSperren: false));
                if (subset.Any(b => slots.Any(z => ZeitwunschUnterricht.Gesperrt(z, b, verbotMinus2Lehrer))))
                    Teste("Sperren je Unterricht (ZWU)", () =>
                        StatusMit(subset, true, true, true, true, extraFreieTageHart, mitUnterrichtSperren: false));

                if (extraFreieTageHart != null)
                    Teste("freie Tage", () => StatusMit(subset, false, true, true, true, extraFreieTageHart));
                if (fachraumLimit != null)
                    Teste("Räume (FGR)", () => StatusMit(subset, true, false, true, true, extraFreieTageHart));
                Teste("Fach pro Klasse pro Tag", () => StatusMit(subset, true, true, false, true, extraFreieTageHart));
                Teste("Doppelstunden/große Pausen", () => StatusMit(subset, true, true, true, false, extraFreieTageHart));
                Teste("keine 3 in Folge", () =>
                    StatusMit(subset, true, true, true, true, extraFreieTageHart, mitKeine3: false));
                Teste("Tagesregel", () =>
                    StatusMit(subset, true, true, true, true, extraFreieTageHart, mitTagesregel: false));
                if (verbotBadUnitsLehrer != null && verbotBadUnitsLehrer.Count > 0)
                    Teste("Verbot Bad units", () =>
                        StatusMit(subset, true, true, true, true, extraFreieTageHart, mitVerbotBad: false));
                if (extraFreieStundenHart != null && extraFreieStundenHart.Count > 0)
                    Teste("freies Band", () =>
                        StatusMit(subset, true, true, true, true, extraFreieTageHart, mitFreeHour: false));

                string offen = unentschieden.Count == 0 ? ""
                    : $" Nicht entschieden (Zeitlimit {proTestLimit}s je Test): {string.Join(", ", unentschieden)}.";

                if (AbbruchAngefordert)
                {
                    log(ursachen.Count == 0
                        ? "       Ursache: nicht ermittelt (Abbruch)."
                        : $"       Ursache(n), bis zum Abbruch gefunden: {string.Join(", ", ursachen)}.");
                    return;
                }

                if (ursachen.Count == 0)
                {
                    log(unentschieden.Count == 0
                        ? "       Ursache: kein einzelner Constraint löst es allein auf – " +
                          "echte Kombination mehrerer Constraints oder Wochenstunden/Lehrer-/Klassenregel."
                        : "       Ursache: nicht gefunden – kein einzelner Constraint löst es nachweislich allein auf." + offen);
                    return;
                }

                log($"       Ursache(n): {string.Join(", ", ursachen)}.{offen}");

                // Bei 'freie Tage': welcher Lehrer?
                if (ursachen.Contains("freie Tage") && extraFreieTageHart != null)
                {
                    var lehrerImSubset = new HashSet<string>(
                        subset.SelectMany(b => b.Teile.Select(t => t.Lehrer)));

                    foreach (var kv in extraFreieTageHart)
                    {
                        if (!lehrerImSubset.Contains(kv.Key)) continue;

                        var ohneDenLehrer = extraFreieTageHart
                            .Where(p => p.Key != kv.Key)
                            .ToDictionary(p => p.Key, p => p.Value);
                        var freieTageTest = ohneDenLehrer.Count > 0 ? ohneDenLehrer : null;

                        if (IstLösbar(StatusMit(subset, freieTageTest != null, true, true, true, freieTageTest)))
                            log($"          → freier Tag von Lehrer '{kv.Key}' (gefordert: {kv.Value}) ist (mit-)ursächlich.");
                    }
                }

                // Bei 'freies Band': welcher Lehrer? (leave-one-out wie bei freien Tagen)
                if (ursachen.Contains("freies Band") && extraFreieStundenHart != null &&
                    freieStundenBereichHart != null)
                {
                    var lehrerImSubset = new HashSet<string>(
                        subset.SelectMany(b => b.Teile.Select(t => t.Lehrer)));

                    foreach (var kv in extraFreieStundenHart)
                    {
                        if (!lehrerImSubset.Contains(kv.Key)) continue;

                        var ohneAnz = extraFreieStundenHart.Where(p => p.Key != kv.Key)
                            .ToDictionary(p => p.Key, p => p.Value);
                        var ohneBer = freieStundenBereichHart.Where(p => p.Key != kv.Key)
                            .ToDictionary(p => p.Key, p => p.Value);

                        var st = LöseModellMitFlags(
                            subset, slots, subset.Count, S, new HashSet<string>(),
                            mitKlassenSperren: true,
                            fachraumLimit: fachraumLimit, mitRäume: fachraumLimit != null,
                            extraFreieTage: extraFreieTageHart, mitFreeDay: extraFreieTageHart != null,
                            grossePausen: grossePausen, verbotSpäteDoppel: verbotSpäteDoppel, mitDoppelstunden: true,
                            mitFachProKlasseProTag: true,
                            verbotBadUnitsLehrer: verbotBadUnitsLehrer,
                            extraFreieStunden: ohneAnz.Count > 0 ? ohneAnz : null,
                            mitFreeHour: ohneAnz.Count > 0,
                            freieStundenBereich: ohneBer.Count > 0 ? ohneBer : null,
                            timeoutSekunden: proTestLimit);

                        string bandTxt = freieStundenBereichHart.TryGetValue(kv.Key, out var b3)
                            ? FreieStunden.FormatBereich(b3.von, b3.bis) : "?";
                        if (IstLösbar(st))
                            log($"          → freies Band von Lehrer '{kv.Key}' (Band {bandTxt}, gefordert: {kv.Value} Tag(e)) ist (mit-)ursächlich.");
                    }
                }
            }

            // Gibt true zurück, wenn der Kandidat BEWIESEN infeasible ist.
            // Feasible -> lösbar; Unknown -> Timeout (konservativ nicht als Ursache).
            bool LogUndPrüfe(string art, string name, List<UnterrichtsBlock> teilmenge)
            {
                var status = KandidatStatus(teilmenge);
                string info = $"{art} '{name}' ({teilmenge.Count} Unterrichte + {fixBlöcke.Count} FixUNr)";
                if (status == CpSolverStatus.Infeasible)
                {
                    log($"  ❌ INFEASIBLE allein: {info}");
                    BreakdownUrsache(teilmenge);
                    return true;
                }
                if (IstLösbar(status))
                    log($"  ✓ lösbar: {info}");
                else if (AbbruchAngefordert)
                    log($"  ? nicht geprüft (Abbruch): {info}");
                else
                    log($"  ? unklar (Timeout, {proTestLimit}s): {info}");
                return false;
            }

            // =====================================================
            // Lineare Ursachensuche (Deletion-based) INNERHALB einer bereits als
            // infeasible erkannten Klasse/Gruppe: entfernt probeweise nacheinander
            // einzelne Unterrichte und prüft, ob die Restmenge dadurch feasible
            // wird.
            //   - bleibt weiterhin BEWIESEN infeasible  -> der entfernte Unterricht
            //     war nicht nötig, bleibt draußen.
            //   - wird feasible (oder Timeout/Unknown)  -> er gehört (mutmaßlich)
            //     zur Ursache, wird wieder aufgenommen (bei Unknown konservativ,
            //     um keine falschen Ursachen auszuschließen).
            // Ergebnis: eine minimale Teilmenge, die zusammen mit den FixUNr
            // bereits allein infeasible ist. Aufwand: O(n) Solver-Läufe
            // (n = Anzahl Unterrichte der übergebenen Menge) — für sehr große
            // Gruppen (>~20 Unterrichte) ist das spürbar langsamer als eine
            // binäre (QuickXplain-)Suche, für die üblichen Klassengrößen aber
            // einfach und schnell genug.
            // =====================================================
            // 'ohneErgebnis' = Einzeltests, die am Zeitlimit endeten. Bei Abbruch
            // ist das Ergebnis nicht minimal (der Aufrufer prüft AbbruchAngefordert).
            List<UnterrichtsBlock> EngrenzeUrsacheLinear(List<UnterrichtsBlock> teilmenge, out int ohneErgebnis)
            {
                ohneErgebnis = 0;
                var rest = new List<UnterrichtsBlock>(teilmenge);
                for (int i = rest.Count - 1; i >= 0; i--)
                {
                    if (rest.Count <= 1) break; // mindestens ein Unterricht muss übrig bleiben
                    if (AbbruchAngefordert) break;

                    var probe = new List<UnterrichtsBlock>(rest);
                    var entfernt = probe[i];
                    probe.RemoveAt(i);

                    var status = KandidatStatus(probe);
                    if (status == CpSolverStatus.Infeasible)
                    {
                        // Ohne diesen Unterricht immer noch bewiesen unlösbar
                        // -> er war für die Ursache nicht nötig, dauerhaft entfernen.
                        rest = probe;
                    }
                    else if (!IstLösbar(status)) ohneErgebnis++;
                    // Feasible ODER Unknown (Timeout) -> Unterricht gehört (vermutlich)
                    // zur minimalen Ursache, bleibt in 'rest' enthalten.
                }
                return rest;
            }

            // Führt EngrenzeUrsacheLinear für einen gefundenen Treffer aus und
            // loggt das Ergebnis. Nur sinnvoll, wenn mehr als ein Unterricht
            // beteiligt ist (bei genau einem ist die Menge schon minimal).
            void EngrenzeUndLoggeUrsache(string art, string name, List<UnterrichtsBlock> teilmenge)
            {
                if (teilmenge.Count <= 1 || AbbruchAngefordert) return;

                log($"     Grenze Ursache innerhalb {art} '{name}' ein " +
                    $"({teilmenge.Count} Unterrichte, lineare Suche)...");

                var minimal = EngrenzeUrsacheLinear(teilmenge, out int ohneErgebnis);

                if (AbbruchAngefordert)
                {
                    log($"     → Eingrenzung in {art} '{name}' abgebrochen, kein Ergebnis " +
                        $"(noch {minimal.Count} von {teilmenge.Count} Unterrichten im Verdacht).");
                    return;
                }

                if (minimal.Count < teilmenge.Count)
                {
                    string unrText = string.Join(", ", minimal.Select(b => "UNr " + b.UNr));
                    log($"     → Minimale Ursache in {art} '{name}': {minimal.Count} von " +
                        $"{teilmenge.Count} Unterrichten genügen bereits ({unrText})." +
                        (ohneErgebnis > 0
                            ? $" Vielleicht genügen noch weniger: {ohneErgebnis} Einzeltest(s) ohne Ergebnis (Zeitlimit {proTestLimit}s)."
                            : ""));
                    if (minimal.Count > 1)
                        BreakdownUrsache(minimal);
                }
                else
                {
                    log($"     → Keine Eingrenzung möglich: alle {teilmenge.Count} Unterrichte " +
                        "werden für die Unlösbarkeit benötigt (oder Zeitlimit zu knapp für die Einzeltests).");
                }
            }

            bool gefunden = false;
            int anzKlassenInfeasible = 0;
            int anzGruppenInfeasible = 0;

            // 0) FixUNr-Unterrichte zuerst ALLEIN testen. Sind sie schon für sich
            //    infeasible, ist das die eigentliche Wurzel – die Klassen-Meldungen
            //    wären dann nur Folgeerscheinungen (jeder Test enthält ja die Fix-Blöcke).
            if (fixBlöcke.Count > 0)
            {
                var fixStatus = StatusMit(fixBlöcke, true, true, true, true, extraFreieTageHart);
                if (fixStatus == CpSolverStatus.Infeasible)
                {
                    log(nachFixRelax
                        ? $"  ❗ Die {fixBlöcke.Count} FixUNr-Unterrichte verletzen schon ALLEIN harte Regeln. Fix-Relax duldet " +
                          "solche Verstöße – sie sind deshalb nicht unbedingt die Ursache (dieser Test rechnet ohne Fix-Relax)."
                        : $"  ❗ Die {fixBlöcke.Count} FixUNr-Unterrichte sind bereits ALLEIN infeasible – das ist die eigentliche Ursache.");
                    BreakdownUrsache(new List<UnterrichtsBlock>()); // Ursache der Fix-Blöcke aufschlüsseln
                    log("     (Die folgenden Klassen-/Gruppentests enthalten diese Fix-Blöcke und sind daher ebenfalls infeasible.)");
                    return true;
                }
                log(IstLösbar(fixStatus)
                    ? $"  ✓ FixUNr-Unterrichte allein sind lösbar ({fixBlöcke.Count} Blöcke)."
                    : $"  ? unklar ({(AbbruchAngefordert ? "Abbruch" : $"Timeout, {proTestLimit}s")}): " +
                      $"FixUNr-Unterrichte allein ({fixBlöcke.Count} Blöcke).");
            }

            // 1) Pro nicht-ignorierter Klasse (ignorierte i-Unterrichte sind gar
            //    nicht in 'blocks'). Gekoppelte Blöcke zählen zu jeder ihrer Klassen.
            var klassen = blocks
                .SelectMany(b => b.Teile.SelectMany(t => t.Klassen))
                .Select(k => (k ?? "").Trim())
                .Where(k => k.Length > 0)
                .Distinct()
                .OrderBy(k => k)
                .ToList();

            log($"  Prüfe {klassen.Count} Klassen einzeln (jeweils inkl. {fixBlöcke.Count} FixUNr-Unterrichte)...");
            foreach (var klasse in klassen)
            {
                if (AbbruchAngefordert) break;
                var klassenBlöcke = blocks
                    .Where(b => b.Teile.Any(t => t.Klassen.Contains(klasse)))
                    .ToList();
                if (klassenBlöcke.Count == 0) continue;

                if (LogUndPrüfe("Klasse", klasse, klassenBlöcke))
                {
                    gefunden = true;
                    anzKlassenInfeasible++;
                    EngrenzeUndLoggeUrsache("Klasse", klasse, klassenBlöcke);
                }
            }

            // 2) Pro Zeilentext2-Gruppe (leeres Zeilentext2 wird übersprungen)
            var zt2Gruppen = blocks
                .Where(b => !string.IsNullOrWhiteSpace(b.Zeilentext2))
                .GroupBy(b => b.Zeilentext2.Trim())
                .ToList();

            if (!AbbruchAngefordert)
                log($"  Prüfe {zt2Gruppen.Count} Zeilentext2-Gruppen einzeln...");
            foreach (var g in zt2Gruppen)
            {
                if (AbbruchAngefordert) break;
                if (LogUndPrüfe("Zeilentext2", g.Key, g.ToList()))
                {
                    gefunden = true;
                    anzGruppenInfeasible++;
                    EngrenzeUndLoggeUrsache("Zeilentext2", g.Key, g.ToList());
                }
            }

            log($"  Zusammenfassung{(AbbruchAngefordert ? " (bis zum Abbruch)" : "")}: {anzKlassenInfeasible} von {klassen.Count} Klassen und " +
                $"{anzGruppenInfeasible} von {zt2Gruppen.Count} Zeilentext2-Gruppen sind allein infeasible.");

            return gefunden;
        }

        // =====================================================
        // Ermittelt konkrete UNr-Verletzungen, wenn das Doppelstunden-
        // Constraint (Stufe 4 der Sequenzdiagnose) infeasible wird.
        // Betrachtet werden nur Blöcke mit mindestens einem FixUNr-Slot,
        // da nur bei diesen der Solver keine Ausweichmöglichkeit mehr hat:
        //   1) Fixierte Doppelstunden über dem Dopp.Std.-Maximum
        //   2) Fixierte Doppelstunde liegt über einer großen Pause
        //      (und (E)-Spalte erlaubt das nicht)
        //   3) Block ist vollständig fixiert und erreicht das Dopp.Std.-
        //      Minimum nicht, weil zu wenige der Fix-Slots benachbart sind
        // 'verbotSpäteDoppel' wird hier bewusst NICHT geprüft: der echte
        // Solver exemptiert vollständig fixierte Doppelstunden von diesem
        // Verbot (siehe VERBOT SPÄTE DOPPELSTUNDEN im Hauptmodell), eine
        // Meldung dazu wäre also grundsätzlich ein falsches Positiv.
        // =====================================================
        private static List<string> ErmittleDoppelstundenKonflikte(
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            int S,
            List<(int stundeVor, int stundeNach)> grossePausen)
        {
            var meldungen = new List<string>();
            var gruppen = DoppelGruppen.BaueGruppen(blocks);

            // Ist ein Mitglied der Spur in Slot s per FixUNrn vorgegeben?
            bool SpurFixiert(List<int> spur, int s) =>
                spur.Any(b => slots[s].FixUNrn.Contains(blocks[b].UNr));

            foreach (var g in gruppen.Gruppen.OrderBy(x => x.Klasse).ThenBy(x => x.Fach))
            {
                int minD = g.MinDoppel;
                int maxD = g.MaxDoppel;

                // Fixierte Doppelstunden der Gruppe: benachbarte Paare, in denen
                // EINE Spur (A oder B) beide Slots per FixUNrn belegt hat. A und B
                // werden nie gemischt (getrennte Wochen bilden keine gemeinsame
                // Doppelstunde).
                var fixDoppelPaare = new List<(int s1, int s2)>();
                for (int s = 0; s < S - 1; s++)
                {
                    if (slots[s].WTag != slots[s + 1].WTag) continue;
                    if (slots[s].Stunde + 1 != slots[s + 1].Stunde) continue;
                    bool aFix = SpurFixiert(g.SpurA, s) && SpurFixiert(g.SpurA, s + 1);
                    bool bFix = g.HatABTrennung && SpurFixiert(g.SpurB, s) && SpurFixiert(g.SpurB, s + 1);
                    if (aFix || bFix) fixDoppelPaare.Add((s, s + 1));
                }

                string Ort((int s1, int s2) p) =>
                    $"{slots[p.s1].WTag} Std.{slots[p.s1].Stunde}-{slots[p.s2].Stunde}";
                string Wer = $"Klasse {g.Klasse}/Fach {g.Fach}";
                string UNrListe = string.Join(", ", g.Mitglieder.Select(b => blocks[b].UNr).Distinct());

                // 1) Aggregiertes Dopp.Std.-Maximum durch Fix-Slots überschritten
                if (maxD > 0 && fixDoppelPaare.Count > maxD)
                    meldungen.Add(
                        $"{Wer} (UNr {UNrListe}): {fixDoppelPaare.Count} fixierte Doppelstunde(n), aber Dopp.Std.-Maximum ist {maxD} " +
                        $"({string.Join(", ", fixDoppelPaare.Select(Ort))})");

                // 2) Fixierte Doppelstunde über einer großen Pause (Gruppen-(E) = OR)
                if (!g.DoppelÜberPauseErlaubt && grossePausen != null)
                    foreach (var p in fixDoppelPaare)
                    {
                        bool istPause = grossePausen.Any(gp =>
                            gp.stundeVor == slots[p.s1].Stunde && gp.stundeNach == slots[p.s2].Stunde);
                        if (istPause)
                            meldungen.Add(
                                $"{Wer} (UNr {UNrListe}): fixierte Doppelstunde {Ort(p)} liegt über einer großen Pause " +
                                "— Spalte (E) ist für keine beteiligte UNr gesetzt.");
                    }

                // Hinweis wie bisher: 'verbotSpäteDoppel' wird bewusst NICHT geprüft
                // — der echte Solver exemptiert vollständig fixierte Doppelstunden
                // von diesem Verbot; eine Meldung hier wäre stets ein falsches Positiv.

                // 3) Alle Mitglieder vollständig fixiert, aber aggregiertes
                //    Gruppen-Minimum nicht erreicht (zu wenige der Fix-Slots liegen
                //    benachbart). Nur reine Adjazenz — über große Pausen gesperrte
                //    Paare wurden bereits unter 2) konkret gemeldet.
                bool alleVollFixiert = g.Mitglieder.All(b =>
                {
                    int fix = 0;
                    for (int s = 0; s < S; s++) if (slots[s].FixUNrn.Contains(blocks[b].UNr)) fix++;
                    return fix >= blocks[b].Wst;
                });
                if (minD > 0 && alleVollFixiert && fixDoppelPaare.Count < minD)
                    meldungen.Add(
                        $"{Wer} (UNr {UNrListe}): vollständig fixiert, benötigt mind. {minD} Doppelstunde(n) (Dopp.Std.), " +
                        $"aber nur {fixDoppelPaare.Count} der fixierten Slots liegen benachbart (zu wenige mögliche Doppelstunden-Paare).");
            }

            // 4) UNr teilt sich Klasse und Fach mit anderen, ist vollständig
            //    fixiert und bildet zu wenige EIGENE Doppelstunden.
            for (int b = 0; b < blocks.Count; b++)
            {
                if (!gruppen.EigenNötig(b)) continue;
                int unr = blocks[b].UNr;
                if (slots.Count(z => z.FixUNrn.Contains(unr)) < blocks[b].Wst) continue;
                int eigene = DoppelGruppen.ZähleEigene(slots, s => slots[s].FixUNrn.Contains(unr));
                if (eigene < gruppen.EigenMinimum[b])
                    meldungen.Add(
                        $"UNr {unr} ({BlockText(blocks[b])}): vollständig fixiert, benötigt mind. " +
                        $"{gruppen.EigenMinimum[b]} Doppelstunde(n) aus eigenen Stunden (Dopp.Std.), die Fixierungen bilden aber nur {eigene}.");
            }

            return meldungen;
        }

        // =====================================================
        // Ergänzung zu ErmittleDoppelstundenKonflikte: findet Blöcke, die
        // ein Dopp.Std.-Minimum > 0 haben, aber im GESAMTEN Zeitraster zu
        // wenige zusammenhängende freie Slot-Paare übrig haben — unabhängig
        // von FixUNrn. Ursache sind dann Klassen- bzw. Lehrer-Zeitwunsch-
        // −3-Sperren (Sheets ZWK/ZWL), die so viele Slots blockieren, dass
        // keine ausreichende Anzahl möglicher Doppelstunden-Zeitfenster
        // mehr übrig bleibt. Das greift z. B. bei sehr vielen −3-Sperren,
        // auch wenn gar keine UNr fixiert ist.
        //
        // Einzige Stelle, an der FixUNrn hier doch eine Rolle spielt: bei
        // aktivem 'verbotSpäteDoppel' bleiben späte Paare zählbar, wenn beide
        // Slots für diese UNr fixiert sind — genau wie im echten Modell.
        // =====================================================
        private static List<string> ErmittleDoppelstundenKapazitätsKonflikte(
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            int S,
            HashSet<string> ignoriereLehrerSperren,
            List<(int stundeVor, int stundeNach)> grossePausen,
            bool verbotSpäteDoppel)
        {
            var meldungen = new List<string>();
            var gruppen = DoppelGruppen.BaueGruppen(blocks);

            bool SlotGesperrtFürBlock(int s, UnterrichtsBlock block)
            {
                if (ZeitwunschUnterricht.Gesperrt(slots[s], block, verbotMinus2: false)) return true;
                foreach (var t in block.Teile)
                {
                    foreach (var k in t.Klassen)
                    {
                        // Ausnahmen ZWK: block-weit abgeschaltete -3-Sperre.
                        if (AusnahmenZwk.Aktuell.IstIgnoriert(block, k)) continue;
                        if (slots[s].KlassenWunsch.TryGetValue(k, out int kw) && kw == -3)
                            return true;
                    }
                    if (!ignoriereLehrerSperren.Contains(t.Lehrer) &&
                        slots[s].LehrerWunsch.TryGetValue(t.Lehrer, out int lw) && lw == -3)
                        return true;
                }
                return false;
            }

            // Ist die Spur in Slot s nutzbar (mind. ein Mitglied nicht −3-gesperrt)?
            bool SpurNutzbar(List<int> spur, int s) =>
                spur.Any(b => !SlotGesperrtFürBlock(s, blocks[b]));
            bool SpurFixiert(List<int> spur, int s) =>
                spur.Any(b => slots[s].FixUNrn.Contains(blocks[b].UNr));

            foreach (var g in gruppen.Gruppen.OrderBy(x => x.Klasse).ThenBy(x => x.Fach))
            {
                int minD = g.MinDoppel;
                if (minD <= 0) continue;

                int gültigePaare = 0;
                for (int s = 0; s < S - 1; s++)
                {
                    if (slots[s].WTag != slots[s + 1].WTag) continue;
                    if (slots[s].Stunde + 1 != slots[s + 1].Stunde) continue;

                    // Mögliche Gruppen-Doppelstunde: EINE Spur (A oder B) an beiden
                    // Slots nutzbar. A/B nie gemischt.
                    bool aOk = SpurNutzbar(g.SpurA, s) && SpurNutzbar(g.SpurA, s + 1);
                    bool bOk = g.HatABTrennung && SpurNutzbar(g.SpurB, s) && SpurNutzbar(g.SpurB, s + 1);
                    if (!aOk && !bOk) continue;

                    if (!g.DoppelÜberPauseErlaubt && grossePausen != null &&
                        grossePausen.Any(p => p.stundeVor == slots[s].Stunde && p.stundeNach == slots[s + 1].Stunde))
                        continue;

                    // Verbot später Doppelstunden — Ausnahme wie im Modell: beide
                    // Slots EINER Spur per FixUNrn vorgegeben.
                    if (verbotSpäteDoppel && slots[s].Stunde >= PlanBewertung.ErsteSpaeteStunde)
                    {
                        bool beideFixiert =
                            (SpurFixiert(g.SpurA, s) && SpurFixiert(g.SpurA, s + 1)) ||
                            (g.HatABTrennung && SpurFixiert(g.SpurB, s) && SpurFixiert(g.SpurB, s + 1));
                        if (!beideFixiert) continue;
                    }

                    gültigePaare++;
                }

                if (gültigePaare < minD)
                {
                    string UNrListe = string.Join(", ", g.Mitglieder.Select(b => blocks[b].UNr).Distinct());
                    meldungen.Add(
                        $"Klasse {g.Klasse}/Fach {g.Fach} (UNr {UNrListe}): benötigt mind. {minD} Doppelstunde(n) (Dopp.Std.), aber im gesamten " +
                        $"Zeitraster bleiben nach Abzug aller Klassen-/Lehrer-/Unterrichts-−3-Sperren" +
                        $"{(grossePausen != null && grossePausen.Count > 0 ? ", großer Pausen" : "")}" +
                        $"{(verbotSpäteDoppel ? "/verbotSpäteDoppel" : "")} nur {gültigePaare} mögliche(s) " +
                        $"Doppelstunden-Zeitfenster übrig.");
                }
            }

            // Dasselbe je UNr, wenn sie sich Klasse und Fach mit anderen teilt und
            // ihr Minimum deshalb aus eigenen Stunden erfüllen muss.
            for (int b = 0; b < blocks.Count; b++)
            {
                if (!gruppen.EigenNötig(b)) continue;
                int block = b;
                bool überPause = gruppen.Gruppen
                    .Where(g => g.Mitglieder.Contains(block))
                    .All(g => g.DoppelÜberPauseErlaubt);

                bool PaarErlaubt(int s)
                {
                    if (!überPause && grossePausen != null &&
                        grossePausen.Any(p => p.stundeVor == slots[s].Stunde && p.stundeNach == slots[s + 1].Stunde))
                        return false;
                    return !verbotSpäteDoppel || slots[s].Stunde < PlanBewertung.ErsteSpaeteStunde ||
                           (slots[s].FixUNrn.Contains(blocks[block].UNr) && slots[s + 1].FixUNrn.Contains(blocks[block].UNr));
                }

                int möglich = 0;
                for (int s = 0; s < S - 1; s++)
                    if (slots[s].WTag == slots[s + 1].WTag &&
                        slots[s].Stunde + 1 == slots[s + 1].Stunde &&
                        !SlotGesperrtFürBlock(s, blocks[b]) && !SlotGesperrtFürBlock(s + 1, blocks[b]) &&
                        PaarErlaubt(s))
                        möglich++;

                if (möglich < gruppen.EigenMinimum[b])
                    meldungen.Add(
                        $"UNr {blocks[b].UNr} ({BlockText(blocks[b])}): benötigt mind. {gruppen.EigenMinimum[b]} Doppelstunde(n) aus " +
                        $"eigenen Stunden (Dopp.Std.), es gibt aber nach Abzug der Sperren nur {möglich} mögliche(s) Zeitfenster.");
            }

            return meldungen;
        }

        // Fach und Klassen eines Unterrichts für Meldungen, z. B. „SP, 08A“.
        private static string BlockText(UnterrichtsBlock block) =>
            string.Join("/", block.Teile.Select(t => t.Fach).Distinct()) + ", " +
            string.Join(",", block.Teile.SelectMany(t => t.Klassen).Distinct());

        // =====================================================
        // Prüft die "Zusammenhangs-Regel" (siehe ZUSAMMENHANGS-CONSTRAINT in
        // LöseModellMitFlags): Blöcke mit Dopp.Std.-Maximum > 0 dürfen an
        // einem Tag nur 1 Einzelstunde OHNE zusammenhängende Doppelstunde
        // haben. Für jeden solchen Block wird pro Tag ermittelt, wie viele
        // Slots nach Abzug aller Klassen-/Lehrer-−3-Sperren noch frei sind
        // und ob darunter ein benachbartes (doppelstunden-fähiges) Paar
        // liegt. Tage ohne ein solches Paar tragen dann nur mit maximal 1
        // Stunde zur erreichbaren Wochenstundenzahl bei. Reicht die Summe
        // über alle Tage nicht an block.Wst heran, wird das gemeldet.
        // Reine Kapazitätsrechnung (kein echter Solve) — kann daher auch
        // false positives im Zusammenspiel mit anderen Blöcken übersehen,
        // liefert aber einen schnellen, konkreten Anhaltspunkt.
        // =====================================================
        private static List<string> ErmittleZusammenhangsKonflikte(
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            int S,
            HashSet<string> ignoriereLehrerSperren)
        {
            var meldungen = new List<string>();
            var gruppen = DoppelGruppen.BaueGruppen(blocks);

            bool SlotGesperrtFürBlock(int s, UnterrichtsBlock block)
            {
                if (ZeitwunschUnterricht.Gesperrt(slots[s], block, verbotMinus2: false)) return true;
                foreach (var t in block.Teile)
                {
                    foreach (var k in t.Klassen)
                    {
                        // Ausnahmen ZWK: block-weit abgeschaltete -3-Sperre.
                        if (AusnahmenZwk.Aktuell.IstIgnoriert(block, k)) continue;
                        if (slots[s].KlassenWunsch.TryGetValue(k, out int kw) && kw == -3)
                            return true;
                    }
                    if (!ignoriereLehrerSperren.Contains(t.Lehrer) &&
                        slots[s].LehrerWunsch.TryGetValue(t.Lehrer, out int lw) && lw == -3)
                        return true;
                }
                return false;
            }

            var tage = slots.Select(z => z.WTag).Distinct().ToList();

            foreach (var g in gruppen.Gruppen.OrderBy(x => x.Klasse).ThenBy(x => x.Fach))
            {
                if (g.MaxDoppel <= 0) continue;   // Regel greift nur bei Doppel-Erlaubnis
                if (g.HatABTrennung) continue;    // A/B: der Modell-Constraint überspringt sie ebenfalls

                // Benötigte Wochenstunden der Gruppe (Summe der Mitglieder; für die
                // hier relevanten Nicht-A/B-Gruppen die tatsächliche Stundenzahl
                // dieses Fachs in der Klasse). Reine Kapazitätsrechnung.
                int benötigt = g.Mitglieder.Sum(b => blocks[b].Wst);

                // Slot für die Gruppe nutzbar, wenn mind. ein Mitglied nicht −3-gesperrt.
                bool SlotNutzbar(int s) => g.Mitglieder.Any(b => !SlotGesperrtFürBlock(s, blocks[b]));

                int kapazität = 0;
                foreach (var tag in tage)
                {
                    var freieSlotsTag = slots
                        .Select((z, i) => new { z, i })
                        .Where(z => z.z.WTag == tag && SlotNutzbar(z.i))
                        .Select(z => z.i)
                        .OrderBy(i => i)
                        .ToList();
                    if (freieSlotsTag.Count == 0) continue;

                    bool hatBenachbartesPaar = false;
                    for (int idx = 0; idx < freieSlotsTag.Count - 1; idx++)
                    {
                        int s1 = freieSlotsTag[idx], s2 = freieSlotsTag[idx + 1];
                        if (slots[s1].Stunde + 1 == slots[s2].Stunde)
                        {
                            hatBenachbartesPaar = true;
                            break;
                        }
                    }

                    kapazität += hatBenachbartesPaar ? freieSlotsTag.Count : Math.Min(freieSlotsTag.Count, 1);
                }

                if (kapazität < benötigt)
                {
                    string UNrListe = string.Join(", ", g.Mitglieder.Select(b => blocks[b].UNr).Distinct());
                    meldungen.Add(
                        $"Klasse {g.Klasse}/Fach {g.Fach} (UNr {UNrListe}): benötigt {benötigt} Wst, aber unter der Zusammenhangs-Regel " +
                        $"(max. 1 Einzelstunde pro Tag ohne zusammenhängende Doppelstunde) bleiben wegen der " +
                        $"Klassen-/Lehrer-−3-Sperren rechnerisch nur {kapazität} Stunde(n)/Woche erreichbar.");
                }
            }

            return meldungen;
        }


        // =====================================================
        // Letzter Diagnose-Schritt für Stufe 4, falls weder die FixUNr- noch
        // die Kapazitäts-Prüfung eine Einzelursache findet: dann liegt es
        // vermutlich daran, dass mehrere Blöcke GEMEINSAM um dieselben
        // wenigen freien Doppelstunden-Zeitfenster konkurrieren (jeder für
        // sich hätte genug Platz, aber nicht alle gleichzeitig).
        //
        // Vorgehen (Bisektion): Zuerst wird für ALLE UNrn mit Dopp.Std.-
        // Minimum > 0 das Minimum testweise ignoriert. Wird das Modell dann
        // feasible, werden die UNrn nacheinander wieder "scharf geschaltet"
        // (ihr Minimum wieder erzwungen) und jeweils neu gelöst. Kippt eine
        // Reaktivierung die Lösbarkeit, bleibt diese UNr (mit-)ursächlich
        // und wird gemeldet. Das Ergebnis ist keine global minimale, aber
        // eine praktisch nützliche unlösbare Kombination.
        //
        // Wegen der vielen Solver-Aufrufe nur mit kurzem Timeout je Test und
        // nur bis zu einer Obergrenze an Kandidaten (sonst zu langsam) –
        // bei Überschreitung wird nur die Kandidatenliste ohne Bisektion
        // gemeldet.
        // =====================================================
        private static List<string> ErmittleDoppelstundenKombinationskonflikt(
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            int B, int S,
            HashSet<string> ignoriereLehrerSperren,
            Dictionary<string, int> fachraumLimit,
            List<(int stundeVor, int stundeNach)> grossePausen,
            bool verbotSpäteDoppel)
        {
            var meldungen = new List<string>();
            const int proTestTimeout = 5;
            const int maxKandidaten = 30;

            var gruppen = DoppelGruppen.BaueGruppen(blocks);
            string GName(DoppelGruppen.Gruppe g) => $"{g.Klasse}/{g.Fach}";
            HashSet<int> UnrMengeVon(IEnumerable<DoppelGruppen.Gruppe> gs) =>
                new HashSet<int>(gs.SelectMany(g => g.Mitglieder.Select(b => blocks[b].UNr)));

            // LöseModellMitFlags deutet die UNr-Ausschlussmengen auf Gruppenebene
            // (Gruppe betroffen, sobald ein Mitglied enthalten ist). Teilen sich
            // zwei Gruppen eine UNr (Block mit mehreren Klassen/Fächern), schließt
            // der Ausschluss der einen die andere mit ein — die Bisektion ist dann
            // entsprechend gröber. Für den Diagnose-Hinweis genügt das.

            // Auch Gruppen mit Minimum 0, wenn eine ihrer UNrn eigene Doppelstunden
            // braucht (EigenMinimum).
            var problemGruppen = gruppen.Gruppen
                .Where(g => g.MinDoppel > 0 || g.Mitglieder.Any(b => gruppen.EigenNötig(b)))
                .ToList();
            if (problemGruppen.Count == 0)
                return meldungen;

            bool IstFeasibleMinIgnoriert(IEnumerable<DoppelGruppen.Gruppe> ignorierteGruppen)
            {
                var status = LöseModellMitFlags(blocks, slots, B, S, ignoriereLehrerSperren,
                    mitKlassenSperren: true,
                    fachraumLimit: fachraumLimit, mitRäume: true,
                    extraFreieTage: null, mitFreeDay: false,
                    grossePausen: grossePausen, verbotSpäteDoppel: verbotSpäteDoppel, mitDoppelstunden: true,
                    mitFachProKlasseProTag: true,
                    timeoutSekunden: proTestTimeout,
                    ignoriereMinDoppelFürUNr: UnrMengeVon(ignorierteGruppen));
                return status == CpSolverStatus.Optimal || status == CpSolverStatus.Feasible;
            }

            // Baseline: wird es feasible, wenn ALLE Gruppen-Minima ignoriert werden?
            if (!IstFeasibleMinIgnoriert(problemGruppen))
            {
                // Zweite, stärkere Stufe: Gruppen komplett aus der Doppelstunden-
                // Zählung ausschließen (Min UND Max UND Zusammenhang). Kandidaten:
                // Gruppen mit irgendeiner Dopp.Std.-Vorgabe (Min>0 ODER Max>0).
                var problemGruppen2 = gruppen.Gruppen
                    .Where(g => g.MinDoppel > 0 || g.MaxDoppel > 0)
                    .ToList();

                bool IstFeasibleVollAusschluss(IEnumerable<DoppelGruppen.Gruppe> ausgeschlossen)
                {
                    var status = LöseModellMitFlags(blocks, slots, B, S, ignoriereLehrerSperren,
                        mitKlassenSperren: true,
                        fachraumLimit: fachraumLimit, mitRäume: true,
                        extraFreieTage: null, mitFreeDay: false,
                        grossePausen: grossePausen, verbotSpäteDoppel: verbotSpäteDoppel, mitDoppelstunden: true,
                        mitFachProKlasseProTag: true,
                        timeoutSekunden: proTestTimeout,
                        doppelstundenAusschlussFürUNr: UnrMengeVon(ausgeschlossen));
                    return status == CpSolverStatus.Optimal || status == CpSolverStatus.Feasible;
                }

                if (problemGruppen2.Count == 0 || !IstFeasibleVollAusschluss(problemGruppen2))
                {
                    // Auch das hilft nicht — liegt außerhalb der Doppelstunden-Mechanik.
                    return meldungen;
                }

                if (problemGruppen2.Count > maxKandidaten)
                {
                    meldungen.Add(
                        $"Werden ALLE {problemGruppen2.Count} (Klasse/Fach)-Gruppen mit Dopp.Std.-Vorgabe (Min oder Max) " +
                        "vollständig aus der Doppelstunden-Zählung ausgeschlossen, wird das Modell lösbar — die Ursache " +
                        "liegt also im Zusammenspiel mehrerer dieser Gruppen (Minimum, Maximum oder Zusammenhangs-Regel " +
                        $"gemeinsam mit FixUNr-Slots). Zu viele Kandidaten ({problemGruppen2.Count} > {maxKandidaten}) " +
                        $"für eine automatische Eingrenzung; betroffene Gruppen: {string.Join(", ", problemGruppen2.Select(GName))}.");
                    return meldungen;
                }

                // Greedy Vorwärtssuche mit vollständigem Ausschluss.
                var ausgeschlossen2 = new List<DoppelGruppen.Gruppe>(problemGruppen2);
                var schuldige2 = new List<DoppelGruppen.Gruppe>();
                foreach (var g in problemGruppen2)
                {
                    ausgeschlossen2.Remove(g);
                    if (!IstFeasibleVollAusschluss(ausgeschlossen2))
                    {
                        ausgeschlossen2.Add(g);
                        schuldige2.Add(g);
                    }
                }

                if (schuldige2.Count > 0)
                    meldungen.Add(
                        "Diese (Klasse/Fach)-Gruppen sind (in Kombination) für die Infeasibility verantwortlich — betroffen " +
                        "ist nicht nur das Dopp.Std.-Minimum, sondern auch Maximum bzw. die Zusammenhangs-Regel " +
                        "(zwei Einzelstunden ohne echte Doppelstunde am selben Tag), meist im Zusammenspiel mit " +
                        "FixUNr-Slots dieser Gruppen: " +
                        string.Join(", ", schuldige2.Select(GName)) + ".");

                return meldungen;
            }

            if (problemGruppen.Count > maxKandidaten)
            {
                meldungen.Add(
                    $"Wird das Dopp.Std.-Minimum für ALLE {problemGruppen.Count} (Klasse/Fach)-Gruppen mit Doppelstunden-" +
                    "Vorgabe ignoriert, wird das Modell lösbar — die Ursache liegt also in der Kombination mehrerer dieser " +
                    $"Gruppen. Zu viele Kandidaten ({problemGruppen.Count} > {maxKandidaten}) für eine automatische " +
                    $"Eingrenzung; betroffene Gruppen: {string.Join(", ", problemGruppen.Select(GName))}.");
                return meldungen;
            }

            // Greedy Vorwärtssuche: Gruppen nacheinander wieder scharf schalten.
            var ignoriert = new List<DoppelGruppen.Gruppe>(problemGruppen);
            var schuldige = new List<DoppelGruppen.Gruppe>();
            foreach (var g in problemGruppen)
            {
                ignoriert.Remove(g);
                if (!IstFeasibleMinIgnoriert(ignoriert))
                {
                    ignoriert.Add(g); // bleibt ignoriert, sonst bricht der weitere Test
                    schuldige.Add(g);
                }
            }

            if (schuldige.Count > 0)
                meldungen.Add(
                    "Diese (Klasse/Fach)-Gruppen benötigen zusammen mehr Doppelstunden-Zeitfenster, als bei den aktuellen " +
                    "Zeitwunsch-Sperren/Räumen gemeinsam verfügbar sind (Modell wird erst lösbar, wenn deren Dopp.Std.-" +
                    "Minimum reduziert oder deren Zeitwunsch-Sperren gelockert werden): " +
                    string.Join(", ", schuldige.Select(GName)) + ".");

            return meldungen;
        }

        // =====================================================
        // INTERAKTIVE FIXUNR-URSACHENSUCHE
        // Wird NUR auf ausdrücklichen Wunsch des Nutzers aufgerufen (nach
        // einer Infeasible-Meldung, über eine Abfrage im Hauptfenster) — nie
        // automatisch, da potenziell viele zusätzliche Solver-Läufe nötig
        // sind. Testet zunächst, ob das Modell OHNE JEDE Fixierung lösbar
        // wird; ist das der Fall, wird per Vorwärts-Bisektion eingegrenzt,
        // welche einzelnen fixierten UNrn (einzeln oder in Kombination)
        // dafür verantwortlich sind. Nutzt dieselben Solver-Einstellungen
        // (Räume, Klassen-Sperren, Doppelstunden, große Pausen, verbot
        // späte Doppel, Fach pro Klasse pro Tag) wie der reguläre Lauf,
        // damit das Ergebnis zum tatsächlichen Solver-Verhalten passt.
        // 'log' bekommt Zwischenstände (wie viele Kandidaten noch zu testen
        // sind), 'ct' erlaubt Abbruch durch den Nutzer.
        // =====================================================
        public static List<string> ErmittleFixUNrVerursacher(
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            int B, int S,
            HashSet<string> ignoriereLehrerSperren,
            Dictionary<string, int> fachraumLimit,
            List<(int stundeVor, int stundeNach)> grossePausen,
            bool verbotSpäteDoppel,
            Action<string> log,
            System.Threading.CancellationToken ct = default)
        {
            // Eigener Einstiegspunkt in die Engine: Lauf-Token hier setzen,
            // damit (a) LöseModellMitFlags den Abbruch beachtet — bisher wurde
            // nur ZWISCHEN den Einzeltests geprüft, jeder mit 8 s Zeitlimit —
            // und (b) kein altes, längst abgebrochenes Token aus einem
            // vorherigen Planen()-Lauf hängen bleibt.
            _laufAbbruch = ct;

            var meldungen = new List<string>();
            const int proTestTimeout = 8;
            const int maxKandidaten = 40;

            var fixierteUNrn = slots.SelectMany(s => s.FixUNrn).Distinct().OrderBy(u => u).ToList();
            if (fixierteUNrn.Count == 0)
            {
                meldungen.Add("Es sind keine UNrn fixiert (Sheet 'Fix UNrn' leer) — die Unlösbarkeit liegt nicht an Fixierungen.");
                return meldungen;
            }

            bool Feasible(HashSet<int> ausgeschlossen)
            {
                ct.ThrowIfCancellationRequested();
                var status = LöseModellMitFlags(blocks, slots, B, S, ignoriereLehrerSperren,
                    mitKlassenSperren: true,
                    fachraumLimit: fachraumLimit, mitRäume: true,
                    extraFreieTage: null, mitFreeDay: false,
                    grossePausen: grossePausen, verbotSpäteDoppel: verbotSpäteDoppel, mitDoppelstunden: true,
                    mitFachProKlasseProTag: true,
                    timeoutSekunden: proTestTimeout,
                    fixUNrAusschluss: ausgeschlossen);
                return status == CpSolverStatus.Optimal || status == CpSolverStatus.Feasible;
            }

            log?.Invoke($"Teste, ob das Modell ohne jegliche Fixierung ({fixierteUNrn.Count} fixierte UNr(n)) lösbar wird...");
            var alle = new HashSet<int>(fixierteUNrn);
            if (!Feasible(alle))
            {
                meldungen.Add(
                    "Auch ohne JEDE Fixierung bleibt das Modell unlösbar — die Ursache liegt nicht (nur) an den " +
                    "FixUNrn, sondern an anderen Daten (z. B. Wochenstunden-Summen, Zeitwunsch-Sperren, " +
                    "Raumkapazität, Doppelstunden-Vorgaben).");
                return meldungen;
            }

            if (fixierteUNrn.Count > maxKandidaten)
            {
                meldungen.Add(
                    $"Ohne jegliche Fixierung ist das Modell lösbar — die Ursache liegt also bei den Fixierungen. " +
                    $"Zu viele fixierte UNrn ({fixierteUNrn.Count} > {maxKandidaten}) für eine automatische " +
                    $"Eingrenzung per Einzeltest; betroffene UNrn: {string.Join(", ", fixierteUNrn)}.");
                return meldungen;
            }

            log?.Invoke("Ohne Fixierung lösbar — grenze jetzt per Einzeltest ein, welche UNr(n) verantwortlich sind...");
            var ausgeschlossen2 = new HashSet<int>(fixierteUNrn);
            var schuldige2 = new List<int>();
            int i = 0;
            foreach (var unr in fixierteUNrn)
            {
                i++;
                log?.Invoke($"  Teste {i}/{fixierteUNrn.Count}: UNr {unr} wieder fixieren...");
                ausgeschlossen2.Remove(unr);
                if (!Feasible(ausgeschlossen2))
                {
                    ausgeschlossen2.Add(unr); // bleibt ausgeschlossen, sonst bricht der weitere Test
                    schuldige2.Add(unr);
                }
            }

            if (schuldige2.Count > 0)
                meldungen.Add(
                    "Diese fixierten UNrn verursachen (einzeln oder in Kombination) die Unlösbarkeit — wird ihre " +
                    "Fixierung entfernt oder ihr fixierter Zeitslot geändert, sollte eine Lösung möglich sein: " +
                    string.Join(", ", schuldige2.Select(u => "UNr " + u)) + ".");
            else
                meldungen.Add(
                    "Ohne Fixierung insgesamt lösbar, aber keine einzelne UNr konnte isoliert als Verursacher " +
                    "identifiziert werden (vermutlich Zusammenspiel vieler Fixierungen gemeinsam).");

            return meldungen;
        }


        // =====================================================
        // Ermittelt konkrete UNr-Verletzungen, wenn das Basis-Modell
        // (Stufe 1 der Sequenzdiagnose) infeasible wird und dabei die
        // Tagesregel (max. Stunden desselben Blocks pro Tag) bzw. das
        // eng verwandte "Keine 3 in Folge"-Verbot die Ursache ist.
        // Betrachtet werden nur Blöcke mit FixUNr-Slots, da nur bei
        // diesen der Solver keine Ausweichmöglichkeit mehr hat.
        // Limit pro Tag: 1 Stunde ohne Dopp.Std.-Vorgabe bei Wst>=2,
        // sonst 2 Stunden (siehe Tagesregel in LöseModellMitFlags).
        // =====================================================
        private static List<string> ErmittleTagesregelKonflikte(
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            int S)
        {
            var meldungen = new List<string>();

            var fixSlotsProBlock = new Dictionary<int, List<int>>();
            for (int s = 0; s < S; s++)
                foreach (var unr in slots[s].FixUNrn)
                {
                    int bIdx = blocks.FindIndex(b => b.UNr == unr);
                    if (bIdx < 0) continue;
                    if (!fixSlotsProBlock.TryGetValue(bIdx, out var liste))
                        fixSlotsProBlock[bIdx] = liste = new List<int>();
                    liste.Add(s);
                }

            foreach (var kv in fixSlotsProBlock.OrderBy(kv => blocks[kv.Key].UNr))
            {
                var block = blocks[kv.Key];
                // "Fächer beliebig oft am Tag": von beiden Regeln ausgenommen,
                // hier also nie ein Verstoß.
                if (BlockBeliebigOft(block)) continue;
                var fixSlots = kv.Value.OrderBy(s => s).ToList();
                int maxD = block.Teile.Count > 0 ? block.Teile.Max(t => t.MaxDoppel) : 0;
                int limit = (maxD == 0 && block.Wst >= 2) ? 1 : 2;

                // Tagesregel: zu viele Fix-Slots desselben Blocks am selben Tag
                foreach (var g in fixSlots.GroupBy(s => slots[s].WTag))
                {
                    if (g.Count() <= limit) continue;
                    string stunden = string.Join(", ", g.OrderBy(s => slots[s].Stunde).Select(s => "Std." + slots[s].Stunde));
                    meldungen.Add(
                        $"UNr {block.UNr}: {g.Count()} fixierte Stunden an {g.Key} ({stunden}), erlaubt sind max. {limit} pro Tag " +
                        (limit == 1
                            ? "(Tagesregel: keine Doppelstunden-Vorgabe in Dopp.Std. gesetzt, obwohl Wst ≥ 2)."
                            : "(Tagesregel)."));
                }

                // Eng verwandt: "Keine 3 in Folge" bei 3 direkt aufeinanderfolgenden Fix-Slots
                for (int i = 0; i < fixSlots.Count - 2; i++)
                {
                    int s0 = fixSlots[i], s1v = fixSlots[i + 1], s2v = fixSlots[i + 2];
                    if (slots[s0].WTag == slots[s1v].WTag && slots[s0].WTag == slots[s2v].WTag &&
                        slots[s0].Stunde + 1 == slots[s1v].Stunde && slots[s0].Stunde + 2 == slots[s2v].Stunde)
                        meldungen.Add(
                            $"UNr {block.UNr}: 3 fixierte Stunden in Folge an {slots[s0].WTag} " +
                            $"(Std.{slots[s0].Stunde}-{slots[s2v].Stunde}) — 'Keine 3 in Folge' verletzt.");
                }
            }

            return meldungen;
        }

        // =====================================================
        // Sequenzielle Diagnose: fügt Constraints schrittweise hinzu,
        // bis das Modell infeasible wird — und identifiziert damit
        // den schuldigen Constraint-Block.
        // Lehrer-Sperren werden für die in `ignoriereLehrerSperren`
        // gelisteten Lehrer deaktiviert.
        // =====================================================
        private static void MacheSequenzielleDiagnose(
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            int B, int S,
            HashSet<string> ignoriereLehrerSperren,
            int anzahlKlassenSperren,
            Dictionary<string, int> fachraumLimit,
            Dictionary<string, int> extraFreieTage,
            List<(int stundeVor, int stundeNach)> grossePausen,
            bool verbotSpäteDoppel,
            Action<string> log,
            HashSet<string> lehrerFreiTageMinus3 = null,
            bool verbotMinus2Lehrer = false,
            HashSet<string> lehrerFreiTageMinus2 = null,
            Dictionary<string, LehrerStammdaten> lehrerStammdaten = null,
            int diagTimeoutSekunden = 5,
            FortschrittReporter reporter = null,
            // Freie Stunden (Teilband) — für die Band-Diagnosestufe.
            Dictionary<string, int> extraFreieStunden = null,
            Dictionary<string, (int von, int bis)> freieStundenBereich = null,
            HashSet<string> lehrerFreieStundenMinus2 = null,
            HashSet<string> lehrerFreieStundenMinus3 = null,
            // Spät-Früh (harte -3-Regel) — eigene Diagnosestufe, lehrerspezifisch.
            HashSet<string> lehrerSpätFrühMinus3 = null,
            int spätGrenzeFolgetag = 8,
            int frühGrenzeFolgetag = 1,
            int schwelleStdTagVortag = 0)
        {
            bool IstOK(CpSolverStatus st) => st == CpSolverStatus.Optimal || st == CpSolverStatus.Feasible;

            // Zeitlimits: die frühen Stufen sind kleine Modelle, die späten
            // (Doppelstunden + FreeDay + StD-Regeln) sind das schwerste, was
            // die Diagnose rechnet. Mit dem früheren Festwert von 5 s lief
            // gerade die letzte Stufe regelmäßig ins Timeout — und wurde durch
            // IstOK() als "bewiesen unlösbar" gewertet.
            int tStufe = Math.Max(5, diagTimeoutSekunden);
            int tVoll = tStufe * 2;   // vollständiges Modell (Auslass-Tests, Stufe 6)

            // Ein Timeout ist KEIN Schuldbeweis. 'Unknown' heißt nur: in der
            // gegebenen Zeit nicht entschieden. Solche Stufen werden als
            // "unklar" protokolliert und die Kaskade läuft weiter, statt die
            // Stufe als Ursache zu melden und abzubrechen.
            bool IstBewiesenSchuldig(CpSolverStatus st) => st == CpSolverStatus.Infeasible;

            // Merker: lief mindestens eine Stufe ins Zeitlimit? Dann darf am
            // Ende NICHT "alles feasible" gemeldet werden.
            bool gabUnentschieden = false;

            // Wie viele Stufen laufen überhaupt? Hängt davon ab, welche
            // Einstellungen aktiv sind — wird für die Anzeige "Stufe 4 von 8"
            // gebraucht, damit man den Fortschritt einschätzen kann.
            // (Zuweisung weiter unten, sobald stdRegelnHart feststeht.)
            int stufenGesamt = 6;
            int stufeNr = 0;
            double letzteDauer = 0;

            // Führt einen Diagnose-Solve mit Lebenszeichen aus.
            CpSolverStatus Schritt(string anzeige, int maxSek, Func<CpSolverStatus> solve)
            {
                using var h = new DiagnoseSchritt(log, reporter, anzeige, maxSek);
                var st = solve();
                letzteDauer = h.Sekunden;
                return st;
            }

            string StufenName(string name) => $"Stufe {++stufeNr} von {stufenGesamt}: {name}";

            string StatusTxt(CpSolverStatus st) => st switch
            {
                CpSolverStatus.Optimal => "Optimal",
                CpSolverStatus.Feasible => "Feasible",
                CpSolverStatus.Infeasible => "Infeasible (bewiesen)",
                CpSolverStatus.Unknown => "Unknown (Zeitlimit)",
                _ => st.ToString()
            };

            // Meldet das Ergebnis einer Stufe einheitlich und sagt, ob die
            // Kaskade hier abbrechen darf (nur bei bewiesener Infeasibilität).
            //   true  = Stufe ist die (erste) bewiesene Ursache → Details ausgeben
            //   false = feasible oder unentschieden → weiterlaufen
            bool StufeIstUrsache(CpSolverStatus st, string name, int timeout = 0)
            {
                int t = timeout > 0 ? timeout : tStufe;
                if (IstOK(st))
                {
                    DiagLog(log, $"  [Diagnose] ✓ {name} feasible — nach {letzteDauer:F1}s. [{StatusTxt(st)}]");
                    return false;
                }
                if (!IstBewiesenSchuldig(st))
                {
                    gabUnentschieden = true;
                    DiagLog(log, $"  [Diagnose] ? {name}: unentschieden nach {letzteDauer:F1}s (Limit {t}s) — " +
                                 $"keine Aussage, Kaskade läuft weiter. [{StatusTxt(st)}]");
                    return false;
                }
                DiagLog(log, $"  [Diagnose] ❌ {name}: hier kippt das Modell — nach {letzteDauer:F1}s. [{StatusTxt(st)}]");
                return true;
            }

            // Ergebniszeile eines Einzeltests je Lehrkraft (556). Nur ins Log, nicht
            // in die Meldung „Keine Lösung gefunden“: Es können über 100 Zeilen sein.
            void EinzelErgebnis(string wer, CpSolverStatus st, int limit, List<string> offen)
            {
                if (IstOK(st))
                    log?.Invoke($"  [Diagnose]    → {wer}: erfüllbar (nach {letzteDauer:F1}s).");
                else if (IstBewiesenSchuldig(st))
                    log?.Invoke($"  [Diagnose]    → {wer}: schon allein nicht erfüllbar (nach {letzteDauer:F1}s).");
                else if (AbbruchAngefordert)
                    log?.Invoke($"  [Diagnose]    → {wer}: abgebrochen.");
                else
                {
                    offen.Add(wer);
                    log?.Invoke($"  [Diagnose]    → {wer}: unentschieden nach {letzteDauer:F1}s (Limit {limit}s).");
                }
            }

            // Zusammenfassung der Einzeltests je Lehrkraft (556). Ein Zeitlimit oder
            // ein Abbruch ist kein Beweis, dass eine Lehrkraft nicht die Ursache ist:
            // 'wennAlleErfüllbar' erscheint nur, wenn jeder Test entschieden ist.
            void EinzelZusammenfassung(string titel, List<string> schuldige, List<string> offen,
                int limit, string wennAlleErfüllbar)
            {
                if (schuldige.Count > 0)
                {
                    DiagLog(log, $"  [Diagnose]    {titel}:");
                    foreach (var z in schuldige)
                        DiagLog(log, "  [Diagnose]      • " + z);
                }
                else if (AbbruchAngefordert)
                    DiagLog(log, "  [Diagnose]    Bis zum Abbruch keine Lehrkraft gefunden, die für sich allein unerfüllbar ist.");
                else if (offen.Count > 0)
                    DiagLog(log, "  [Diagnose]    Keine Lehrkraft gefunden, die nachweislich für sich allein unerfüllbar ist.");
                else
                    DiagLog(log, "  [Diagnose]    " + wennAlleErfüllbar);

                if (offen.Count > 0)
                    DiagLog(log, $"  [Diagnose]    Unentschieden (Limit {limit}s, könnten trotzdem Ursache sein): " +
                                 string.Join(", ", offen));
                if (AbbruchAngefordert)
                    DiagLog(log, "  [Diagnose]    Einzeltests abgebrochen – nicht alle Lehrkräfte geprüft.");
            }

            // Für die Stufe 6 nur Lehrer einbeziehen, deren StD-Regeln im echten
            // Solver auch HART erzwungen werden. Wer dort nur über die Strafe
            // läuft, gehört nicht ins Diagnose-Modell — sonst False-Positives,
            // genau wie bei extraFreieTageHart oben.
            Dictionary<string, LehrerStammdaten> stdRegelnHart = null;
            if (lehrerStammdaten != null)
            {
                stdRegelnHart = lehrerStammdaten
                    .Where(kv => kv.Value != null && kv.Value.HatHarteRegel)
                    .ToDictionary(kv => kv.Key, kv => kv.Value);
                if (stdRegelnHart.Count == 0) stdRegelnHart = null;
            }

            // Lehrer mit "Verbot Bad units" (eigene Diagnose-Stufe).
            HashSet<string> verbotBadUnitsLehrer = null;
            if (lehrerStammdaten != null)
            {
                verbotBadUnitsLehrer = new HashSet<string>(lehrerStammdaten
                    .Where(kv => kv.Value != null && kv.Value.VerbotBadUnits)
                    .Select(kv => kv.Key));
                if (verbotBadUnitsLehrer.Count == 0) verbotBadUnitsLehrer = null;
            }

            // Für die Stufe 5 (FreeDay) nur Lehrer einbeziehen, für die das
            // FreeDay-Constraint im echten Solver auch HART erzwungen wird.
            // Lehrer mit -2 (nur Strafe, kein Verbot) werden im Diagnose-Modell
            // ausgelassen, damit keine False-Positives entstehen.
            Dictionary<string, int> extraFreieTageHart = null;
            if (extraFreieTage != null && extraFreieTage.Count > 0)
            {
                extraFreieTageHart = new Dictionary<string, int>();
                foreach (var kv in extraFreieTage)
                {
                    bool istHart = (lehrerFreiTageMinus3 != null && lehrerFreiTageMinus3.Contains(kv.Key))
                                || (verbotMinus2Lehrer && lehrerFreiTageMinus2 != null && lehrerFreiTageMinus2.Contains(kv.Key));
                    if (istHart)
                        extraFreieTageHart[kv.Key] = kv.Value;
                }
                if (extraFreieTageHart.Count == 0) extraFreieTageHart = null;
            }

            // Für die Band-Stufe nur Lehrer/Bänder, die im echten Solver HART
            // erzwungen werden (-3, oder -2 mit aktivem Verbot). -2-ohne-Verbot
            // (nur Strafe) bleibt draußen — sonst False-Positives.
            Dictionary<string, int> extraFreieStundenHart = null;
            Dictionary<string, (int von, int bis)> freieStundenBereichHart = null;
            if (extraFreieStunden != null && extraFreieStunden.Count > 0 && freieStundenBereich != null)
            {
                extraFreieStundenHart = new Dictionary<string, int>();
                freieStundenBereichHart = new Dictionary<string, (int von, int bis)>();
                foreach (var kv in extraFreieStunden)
                {
                    bool istHart = (lehrerFreieStundenMinus3 != null && lehrerFreieStundenMinus3.Contains(kv.Key))
                                || (verbotMinus2Lehrer && lehrerFreieStundenMinus2 != null && lehrerFreieStundenMinus2.Contains(kv.Key));
                    if (istHart && freieStundenBereich.TryGetValue(kv.Key, out var b))
                    {
                        extraFreieStundenHart[kv.Key] = kv.Value;
                        freieStundenBereichHart[kv.Key] = b;
                    }
                }
                if (extraFreieStundenHart.Count == 0) { extraFreieStundenHart = null; freieStundenBereichHart = null; }
            }

            // Spät-Früh: nur die -3-Lehrer sind hart (einzige Quelle für
            // Infeasibilität dieser Regel). Leere Menge => Stufe entfällt.
            HashSet<string> spätFrühHart = null;
            if (lehrerSpätFrühMinus3 != null && lehrerSpätFrühMinus3.Count > 0)
                spätFrühHart = new HashSet<string>(lehrerSpätFrühMinus3);

            // Bereitschaften in der 1. Stunde: nur, wenn etwas davon hart gilt.
            var bereitschaftHart = HarteBereitschaft();
            // Vber in der 1. Stunde: feste Regel, sobald Vber-Zeilen verplant werden.
            bool vberErsteStunde = VberErsteStundeGilt(blocks, slots);

            // Jetzt steht fest, welche Stufen überhaupt laufen.
            stufenGesamt = 6
                + ((grossePausen != null && grossePausen.Count > 0) ? 1 : 0)
                + (verbotSpäteDoppel ? 1 : 0)
                + ((stdRegelnHart != null && stdRegelnHart.Count > 0) ? 1 : 0)
                + (extraFreieStundenHart != null ? 1 : 0)
                + (spätFrühHart != null ? 1 : 0)
                + (vberErsteStunde ? 1 : 0)
                + (bereitschaftHart != null ? 1 : 0)
                + (verbotBadUnitsLehrer != null ? 1 : 0);

            // ============================================================
            // AUSLASS-TEST ("leave one out")
            //
            // Die Kaskade unten ist KUMULATIV: sie fügt Constraint-Familien der
            // Reihe nach hinzu und meldet die erste, bei der das Modell kippt.
            // Das ist irreführend, sobald erst das ZUSAMMENSPIEL zweier
            // Familien blockiert — dann bekommt immer die zuletzt hinzugefügte
            // die Schuld, obwohl das Lockern der früheren genauso hilft.
            // Klassischer Fall: 'Verbot später Doppelstunden' (Stufe 4d) und
            // harte StD-Regeln (Stufe 6) sind einzeln erfüllbar, zusammen nicht
            // → gemeldet wurde bisher pauschal "StD ist schuld".
            //
            // Deshalb wird nach dem ersten Kippen zusätzlich das VOLLSTÄNDIGE
            // Modell gerechnet, jeweils mit genau EINER Familie abgeschaltet.
            // Jede Familie, deren Wegnahme das Modell lösbar macht, ist ein
            // echter Stellhebel und wird genannt — nicht nur die letzte.
            // Neuer Modellcode ist dafür nicht nötig: LöseModellMitFlags hat
            // für jede Familie bereits einen Schalter.
            // ============================================================

            // Zeitlimit des laufenden Auslass-Tests. Normal tVoll, nach der
            // Rückfrage „Mehr Laufzeit?“ für diesen einen Test höher (552).
            int tAuslass = tVoll;

            CpSolverStatus VollesModell(
                bool mitKlassenSperren = true,
                bool mitRäume = true,
                bool mitFachProKlasseProTag = true,
                bool mitDoppelstunden = true,
                bool mitZusammenhang = true,
                bool mitGrossePausen = true,
                bool mitSpäteDoppelVerbot = true,
                bool mitFreeDayHart = true,
                bool mitStdHart = true,
                bool mitKeine3InFolge = true,
                bool mitVerbotBadUnits = true,
                bool mitFreeHourHart = true,
                bool mitSpätFrüh = true,
                bool mitBereitschaft = true,
                bool mitVberErste = true,
                bool mitUnterrichtSperren = true)
                => LöseModellMitFlags(blocks, slots, B, S, ignoriereLehrerSperren,
                    mitKlassenSperren: mitKlassenSperren,
                    fachraumLimit: fachraumLimit, mitRäume: mitRäume,
                    extraFreieTage: mitFreeDayHart ? extraFreieTageHart : null,
                    mitFreeDay: mitFreeDayHart && extraFreieTageHart != null,
                    grossePausen: mitGrossePausen ? grossePausen : null,
                    verbotSpäteDoppel: mitSpäteDoppelVerbot && verbotSpäteDoppel,
                    mitDoppelstunden: mitDoppelstunden,
                    mitFachProKlasseProTag: mitFachProKlasseProTag,
                    mitKeine3InFolge: mitKeine3InFolge,
                    mitZusammenhangsConstraint: mitZusammenhang,
                    stdRegelnHart: mitStdHart ? stdRegelnHart : null,
                    verbotBadUnitsLehrer: mitVerbotBadUnits ? verbotBadUnitsLehrer : null,
                    extraFreieStunden: mitFreeHourHart ? extraFreieStundenHart : null,
                    mitFreeHour: mitFreeHourHart && extraFreieStundenHart != null,
                    freieStundenBereich: mitFreeHourHart ? freieStundenBereichHart : null,
                    mitSpätFrüh: mitSpätFrüh && spätFrühHart != null,
                    lehrerSpätFrühMinus3Hart: mitSpätFrüh ? spätFrühHart : null,
                    spätGrenzeFolgetag: spätGrenzeFolgetag,
                    frühGrenzeFolgetag: frühGrenzeFolgetag,
                    schwelleStdTagVortag: schwelleStdTagVortag,
                    bereitschaftHart: mitBereitschaft ? bereitschaftHart : null,
                    mitVberErsteStunde: mitVberErste && vberErsteStunde,
                    mitUnterrichtSperren: mitUnterrichtSperren,
                    timeoutSekunden: tAuslass);

            // Kandidat für den Auslass-Test. 'Rang' sortiert die Ausgabe nach
            // Aufwand für den Anwender: ein einzelner Schalter in Tabelle PM
            // steht vor Datenpflege über viele Lehrer oder Unterrichte.
            var stellhebel = new List<(int Rang, string Name, string Wo, Func<CpSolverStatus> Test)>();

            if (verbotSpäteDoppel)
                stellhebel.Add((1, "Verbot später Doppelstunden",
                    "Schalter in Tabelle PM",
                    () => VollesModell(mitSpäteDoppelVerbot: false)));

            if (grossePausen != null && grossePausen.Count > 0)
                stellhebel.Add((2, "Große Pausen (keine Doppelstunde über die Pause)",
                    "Tabelle PM; Ausnahme je Unterricht über Spalte (E)",
                    () => VollesModell(mitGrossePausen: false)));

            if (bereitschaftHart != null)
                stellhebel.Add((2, "Bereitschaften in der 1. Stunde (Mindestzahl bzw. Höchstzahl Vber)",
                    "Tabelle PM",
                    () => VollesModell(mitBereitschaft: false)));

            if (extraFreieTageHart != null)
                stellhebel.Add((3, $"Harte freie Tage ({extraFreieTageHart.Count} Lehrer)",
                    "Spalte FT (-3, bzw. -2 wenn hart geschaltet)",
                    () => VollesModell(mitFreeDayHart: false)));

            if (extraFreieStundenHart != null)
                stellhebel.Add((3, $"Harte freie Stunden / Band ({extraFreieStundenHart.Count} Lehrer)",
                    "Sheet StD, Spalten 'Freie Stunden' / 'Tage freie Stunden' / 'Gewicht freie Stunden' (-3, bzw. -2 wenn hart)",
                    () => VollesModell(mitFreeHourHart: false)));

            if (stdRegelnHart != null)
                stellhebel.Add((4, $"Harte StD-Regeln ({stdRegelnHart.Count} Lehrer)",
                    "Sheet StD, Spalten 'Hohlmax Woche hart' bis 'DreifachHohl hart'",
                    () => VollesModell(mitStdHart: false)));

            if (verbotBadUnitsLehrer != null)
                stellhebel.Add((4, $"Verbot Bad units ({verbotBadUnitsLehrer.Count} Lehrer)",
                    "Sheet StD, Spalte 'Verbot Bad units'",
                    () => VollesModell(mitVerbotBadUnits: false)));

            if (spätFrühHart != null)
                stellhebel.Add((4, $"Harte Spät-Früh-Regel ({spätFrühHart.Count} Lehrer)",
                    "Sheet StD, Spalte 'Gewicht Spät-Früh' (-3); Schwellen in Tabelle PM",
                    () => VollesModell(mitSpätFrüh: false)));

            stellhebel.Add((5, "Zusammenhangs-Regel (max. 1 Einzelstunde/Tag)",
                "greift nur für Unterrichte mit Dopp.Std.-Maximum > 0",
                () => VollesModell(mitZusammenhang: false)));

            stellhebel.Add((6, "Doppelstunden-Mechanik insgesamt",
                "Spalte 'Dopp.Std.' — schaltet Min/Max, Zusammenhang, Pausen- und Spät-Regel gemeinsam ab",
                () => VollesModell(mitDoppelstunden: false)));

            if (fachraumLimit != null && fachraumLimit.Count > 0)
                stellhebel.Add((7, "Fachraum-Limits",
                    "Spalte 'Fachraum' in der U-Verteilung + Limits",
                    () => VollesModell(mitRäume: false)));

            if (anzahlKlassenSperren > 0)
                stellhebel.Add((8, $"Klassen-Zeitwunsch-Sperren ({anzahlKlassenSperren})",
                    "Sheet ZWK, Wert -3",
                    () => VollesModell(mitKlassenSperren: false)));

            int anzahlUnterrichtSperren = ZeitwunschUnterricht.AnzahlSperren(blocks, slots, verbotMinus2: false);
            if (anzahlUnterrichtSperren > 0)
                stellhebel.Add((8, $"Sperren je Unterricht ({anzahlUnterrichtSperren})",
                    "Sheet ZWU, Wert -3",
                    () => VollesModell(mitUnterrichtSperren: false)));

            if (vberErsteStunde)
                stellhebel.Add((9, "Vber in der 1. Stunde nur mit Unterricht in der 2. Stunde",
                    "fest verdrahtete Regel; in ZWL/Fix UNrn prüfen, ob die 2. Stunde frei für Unterricht ist",
                    () => VollesModell(mitVberErste: false)));

            stellhebel.Add((9, "Fach pro Klasse pro Tag (max. 2)",
                "fest verdrahtete Regel",
                () => VollesModell(mitFachProKlasseProTag: false)));

            stellhebel.Add((10, "Keine 3 Stunden desselben Unterrichts hintereinander",
                "fest verdrahtete Regel",
                () => VollesModell(mitKeine3InFolge: false)));

            // Fragt nach mehr Zeit für einen unentschiedenen Auslass-Test.
            // Rückgabe: neues Zeitlimit in Sekunden, 0 = Test bleibt unentschieden.
            int FrageMehrZeit(string test, int bisherSekunden)
            {
                var frage = MehrZeitRückfrage;
                if (!_mehrZeitFragen || frage == null || AbbruchAngefordert) return 0;
                try
                {
                    var (sekunden, nichtMehrFragen) = frage(test, bisherSekunden);
                    if (nichtMehrFragen)
                    {
                        _mehrZeitFragen = false;
                        DiagLog(log, "  [Diagnose]    Weitere Auslass-Tests ohne Rückfrage.");
                    }
                    return sekunden <= 0
                        ? 0
                        : Math.Clamp(sekunden, MehrZeitMinSekunden, MehrZeitMaxSekunden);
                }
                catch (Exception ex)
                {
                    DiagLog(log, $"  [Diagnose]    Rückfrage nach mehr Laufzeit fehlgeschlagen: {ex.Message}");
                    return 0;
                }
            }

            // Wird nach der ersten bewiesen infeasiblen Stufe aufgerufen.
            void MeldeStellhebel(string kippstufe)
            {
                if (AbbruchAngefordert)
                {
                    DiagLog(log, "  [Diagnose] Auslass-Test übersprungen (Abbruch).");
                    return;
                }

                DiagLog(log, "  [Diagnose] ──────────────────────────────────────────────");
                DiagLog(log, $"  [Diagnose] Auslass-Test: '{kippstufe}' ist die erste Stufe, die kippt — " +
                             "das heißt aber NICHT, dass sie allein schuld ist.");
                DiagLog(log, $"  [Diagnose] Rechne das vollständige Modell {stellhebel.Count}× mit je einer " +
                             $"abgeschalteten Einstellung (je max. {tVoll}s" +
                             (_mehrZeitFragen && MehrZeitRückfrage != null
                                 ? ", mehr Zeit auf Rückfrage"
                                 : "") + ")...");

                var wirksam = new List<(int Rang, string Name, string Wo)>();
                var unklar = new List<(string Name, int Sekunden)>();

                int i = 0;
                foreach (var h in stellhebel.OrderBy(h => h.Rang))
                {
                    if (AbbruchAngefordert)
                    {
                        DiagLog(log, "  [Diagnose] Auslass-Test abgebrochen.");
                        return;
                    }

                    i++;
                    int tTest = tVoll;
                    var st = Schritt($"Auslass-Test {i} von {stellhebel.Count}: ohne {h.Name}", tTest, h.Test);

                    // Im Zeitlimit unentschieden: auf Wunsch denselben Test mit mehr
                    // Zeit von vorn rechnen, bis er entschieden ist oder der Nutzer
                    // ihn überspringt (551, 552).
                    while (st == CpSolverStatus.Unknown && !AbbruchAngefordert)
                    {
                        int mehr = FrageMehrZeit(
                            $"Auslass-Test {i} von {stellhebel.Count}: ohne {h.Name}", tTest);
                        if (mehr <= 0) break;

                        DiagLog(log, $"  [Diagnose]    unentschieden nach {letzteDauer:F1}s — " +
                                     $"neuer Versuch mit max. {mehr}s.");
                        tTest = mehr;
                        tAuslass = mehr;
                        try
                        {
                            st = Schritt($"Auslass-Test {i} von {stellhebel.Count} (erneut): ohne {h.Name}",
                                tTest, h.Test);
                        }
                        finally
                        {
                            tAuslass = tVoll;   // gilt nur für diesen Test
                        }
                    }

                    if (IstOK(st))
                    {
                        wirksam.Add((h.Rang, h.Name, h.Wo));
                        DiagLog(log, $"  [Diagnose]    → ohne '{h.Name}' lösbar (nach {letzteDauer:F1}s) — Stellhebel.");
                    }
                    else if (!IstBewiesenSchuldig(st))
                    {
                        unklar.Add((h.Name, tTest));
                        DiagLog(log, $"  [Diagnose]    → ohne '{h.Name}': unentschieden nach {letzteDauer:F1}s.");
                    }
                    else
                    {
                        DiagLog(log, $"  [Diagnose]    → ohne '{h.Name}' weiterhin unlösbar (nach {letzteDauer:F1}s).");
                    }
                }

                if (wirksam.Count > 0)
                {
                    DiagLog(log, "  [Diagnose] ✔ Der Plan wird lösbar, sobald EINE dieser Einstellungen " +
                                 "gelockert wird (aufsteigend nach Aufwand):");
                    foreach (var w in wirksam.OrderBy(w => w.Rang))
                        DiagLog(log, $"  [Diagnose]      • {w.Name}  —  {w.Wo}");

                    if (wirksam.Count > 1)
                        DiagLog(log, "  [Diagnose]    Es genügt EINE davon; die oberste ist in der Regel " +
                                     "die mit dem geringsten Pflegeaufwand.");
                }
                else if (unklar.Count > 0)
                {
                    // Ein Zeitlimit beweist nichts: Die unentschiedenen Einstellungen
                    // könnten jede für sich genügen (555).
                    DiagLog(log, "  [Diagnose] ? Keine einzelne Einstellung gefunden, die genügt — " +
                                 "aber nicht alle Tests sind entschieden.");
                }
                else
                {
                    DiagLog(log, "  [Diagnose] ✘ Keine einzelne Einstellung genügt — es blockiert das " +
                                 "Zusammenspiel mehrerer. Mindestens zwei müssen gelockert werden.");
                }

                if (unklar.Count > 0)
                    DiagLog(log, (wirksam.Count > 0
                                     ? "  [Diagnose]    Unentschieden (könnte zusätzlich helfen): "
                                     : "  [Diagnose]    Unentschieden (könnte allein genügen): ") +
                                 string.Join(", ", unklar.Select(u => $"{u.Name} (Limit {u.Sekunden}s)")));

                DiagLog(log, "  [Diagnose] ──────────────────────────────────────────────");
            }

            // Stufe 1: Basis
            var s1 = Schritt(StufenName("Basis-Modell"), tStufe, () =>
                LöseModellMitFlags(blocks, slots, B, S, ignoriereLehrerSperren,
                mitKlassenSperren: true,
                fachraumLimit: null, mitRäume: false,
                extraFreieTage: null, mitFreeDay: false,
                grossePausen: null, verbotSpäteDoppel: false, mitDoppelstunden: false,
                mitFachProKlasseProTag: false,
                timeoutSekunden: tStufe));
            if (StufeIstUrsache(s1, "Basis-Modell"))
            {
                if (anzahlKlassenSperren > 0 || anzahlUnterrichtSperren > 0)
                    DiagLog(log, $"  [Diagnose]    → {anzahlKlassenSperren} Klassen-Sperren" +
                                 (anzahlUnterrichtSperren > 0 ? $", {anzahlUnterrichtSperren} Sperren je Unterricht (ZWU)" : "") +
                                 " oder Tagesregel/Lehrerregel im Fix-UNr-Setup blockieren.");
                else
                    DiagLog(log, "  [Diagnose]    → Tagesregel, Lehrerregel oder Klassenregel werden durch FixUNrn verletzt.");

                var tagesregelKonflikte = ErmittleTagesregelKonflikte(blocks, slots, S);
                if (tagesregelKonflikte.Count > 0)
                {
                    DiagLog(log, "  [Diagnose]    Konkrete Tagesregel-Verletzungen aus FixUNrn:");
                    foreach (var m in tagesregelKonflikte)
                        DiagLog(log, $"  [Diagnose]      • {m}");
                }
                MeldeStellhebel("Basis-Modell");
                return;
            }

            // Stufe 2: + Räume
            var s2 = Schritt(StufenName("Räume/Fachraum-Limits"), tStufe, () =>
                LöseModellMitFlags(blocks, slots, B, S, ignoriereLehrerSperren,
                mitKlassenSperren: true,
                fachraumLimit: fachraumLimit, mitRäume: true,
                extraFreieTage: null, mitFreeDay: false,
                grossePausen: null, verbotSpäteDoppel: false, mitDoppelstunden: false,
                mitFachProKlasseProTag: false,
                timeoutSekunden: tStufe));
            if (StufeIstUrsache(s2, "Räume-Constraint"))
            {
                DiagLog(log, "  [Diagnose]    → Räume/Fachraum-Limits blockieren die Lösung.");
                DiagLog(log, "  [Diagnose]    Prüfen: Spalte 'Fachraum' in der U-Verteilung + Fachraum-Limits.");
                MeldeStellhebel("Räume-Constraint");
                return;
            }

            // Stufe 3: + Fach pro Klasse pro Tag max 2
            var s3 = Schritt(StufenName("Fach pro Klasse pro Tag"), tStufe, () =>
                LöseModellMitFlags(blocks, slots, B, S, ignoriereLehrerSperren,
                mitKlassenSperren: true,
                fachraumLimit: fachraumLimit, mitRäume: true,
                extraFreieTage: null, mitFreeDay: false,
                grossePausen: null, verbotSpäteDoppel: false, mitDoppelstunden: false,
                mitFachProKlasseProTag: true,
                timeoutSekunden: tStufe));
            if (StufeIstUrsache(s3, "'Fach pro Klasse pro Tag max 2'"))
            {
                DiagLog(log, "  [Diagnose]    → Eine Klasse hat dasselbe Fach > 2× pro Tag fixiert.");
                DiagLog(log, "  [Diagnose]    Konkrete Verletzungen aus FixUNrn:");

                var fachKlasseTagDetail = new Dictionary<(string klasse, string fach, string tag), HashSet<(int unr, int stunde)>>();
                foreach (var slotF in slots)
                    foreach (var unr in slotF.FixUNrn)
                    {
                        var block = blocks.FirstOrDefault(b => b.UNr == unr);
                        if (block == null) continue;
                        foreach (var t in block.Teile)
                            foreach (var k in t.Klassen)
                            {
                                var key = (k, t.Fach, slotF.WTag);
                                if (!fachKlasseTagDetail.ContainsKey(key))
                                    fachKlasseTagDetail[key] = new HashSet<(int, int)>();
                                fachKlasseTagDetail[key].Add((unr, slotF.Stunde));
                            }
                    }

                bool warenVerletzungen = false;
                foreach (var kv in fachKlasseTagDetail.OrderByDescending(kv => kv.Value.Count))
                {
                    if (kv.Value.Count > 2)
                    {
                        warenVerletzungen = true;
                        var (klasse, fach, tag) = kv.Key;
                        var stundenTxt = string.Join(", ", kv.Value.OrderBy(x => x.stunde)
                            .Select(x => $"Std.{x.stunde}(UNr{x.unr})"));
                        DiagLog(log, $"  [Diagnose]      • Klasse {klasse}, Fach '{fach}', {tag}: {kv.Value.Count}× → {stundenTxt}");
                    }
                }

                if (!warenVerletzungen)
                {
                    DiagLog(log, "  [Diagnose]      Keine direkten Verletzungen in FixUNrn gefunden.");
                    DiagLog(log, "  [Diagnose]      Der Solver wird vermutlich durch Wst-Verteilung zur Verletzung gezwungen.");
                }
                MeldeStellhebel("Fach pro Klasse pro Tag");
                return;
            }

            // Stufe 4: + Doppelstunden — aufgeteilt in Sub-Stufen, damit bei
            // Infeasibility klar wird, WELCHER Teil-Mechanismus schuld ist:
            // 4a) nur die reinen Dopp.Std.-Grenzen (Min/Max je Block)
            // 4b) + Zusammenhangs-Regel (max. 1 Einzelstunde/Tag ohne Doppelstunde)
            // 4c) + große Pausen
            // 4d) + verbotSpäteDoppel  (= vollständige Stufe 4)
            var s4a = Schritt(StufenName("Dopp.Std.-Grenzen (Min/Max)"), tStufe, () =>
                LöseModellMitFlags(blocks, slots, B, S, ignoriereLehrerSperren,
                mitKlassenSperren: true,
                fachraumLimit: fachraumLimit, mitRäume: true,
                extraFreieTage: null, mitFreeDay: false,
                grossePausen: null, verbotSpäteDoppel: false, mitDoppelstunden: true,
                mitFachProKlasseProTag: true,
                mitZusammenhangsConstraint: false,
                timeoutSekunden: tStufe));
            if (StufeIstUrsache(s4a, "Reine Dopp.Std.-Grenzen (Min/Max je Block)"))
            {
                DiagLog(log, "  [Diagnose]    → Konflikt zwischen MinDoppel/MaxDoppel und FixUNr-Slots bzw. Zeitwunsch-Sperren.");
                DiagLog(log, "  [Diagnose]    Prüfen: 'Dopp.Std.'-Spalte vs. tatsächliche Verteilung.");

                DiagLog(log, "  [Diagnose]    Konkrete Verletzungen aus FixUNrn:");
                var doppelKonflikte = ErmittleDoppelstundenKonflikte(blocks, slots, S, grossePausen);
                if (doppelKonflikte.Count > 0)
                    foreach (var m in doppelKonflikte)
                        DiagLog(log, $"  [Diagnose]      • {m}");
                else
                    DiagLog(log, "  [Diagnose]      Keine direkten Verletzungen in FixUNrn gefunden.");

                var kapazitätsKonflikte = ErmittleDoppelstundenKapazitätsKonflikte(
                    blocks, slots, S, ignoriereLehrerSperren, grossePausen, verbotSpäteDoppel);
                if (kapazitätsKonflikte.Count > 0)
                {
                    DiagLog(log, "  [Diagnose]    Blöcke, denen durch Zeitwunsch-−3-Sperren (ZWK/ZWL/ZWU) zu wenige mögliche Doppelstunden-Zeitfenster bleiben:");
                    foreach (var m in kapazitätsKonflikte)
                        DiagLog(log, $"  [Diagnose]      • {m}");
                }

                if (doppelKonflikte.Count == 0 && kapazitätsKonflikte.Count == 0)
                {
                    DiagLog(log, "  [Diagnose]      Keine direkte Einzelursache gefunden — teste Kombinationen mehrerer Blöcke (kann etwas dauern)...");
                    var kombiKonflikte = ErmittleDoppelstundenKombinationskonflikt(
                        blocks, slots, B, S, ignoriereLehrerSperren, fachraumLimit, grossePausen, verbotSpäteDoppel);
                    if (kombiKonflikte.Count > 0)
                        foreach (var m in kombiKonflikte)
                            DiagLog(log, $"  [Diagnose]      • {m}");
                    else
                        DiagLog(log, "  [Diagnose]      Auch keine Kombinationsursache gefunden — vermutlich Zusammenspiel mit Räumen/Klassen-Sperren jenseits der Doppelstunden selbst.");
                }
                MeldeStellhebel("Dopp.Std.-Grenzen");
                return;
            }

            var s4b = Schritt(StufenName("Zusammenhangs-Regel"), tStufe, () =>
                LöseModellMitFlags(blocks, slots, B, S, ignoriereLehrerSperren,
                mitKlassenSperren: true,
                fachraumLimit: fachraumLimit, mitRäume: true,
                extraFreieTage: null, mitFreeDay: false,
                grossePausen: null, verbotSpäteDoppel: false, mitDoppelstunden: true,
                mitFachProKlasseProTag: true,
                mitZusammenhangsConstraint: true,
                timeoutSekunden: tStufe));
            if (StufeIstUrsache(s4b, "Zusammenhangs-Regel"))
            {
                DiagLog(log, "  [Diagnose]    → Blöcke mit Dopp.Std.-Maximum > 0 dürfen an einem Tag nur 1 Einzelstunde OHNE zusammenhängende Doppelstunde haben.");
                DiagLog(log, "  [Diagnose]    Das kollidiert vermutlich mit Zeitwunsch-Sperren (ZWK/ZWL/ZWU), die an vielen Tagen nur noch einzelne, nicht benachbarte Slots übrig lassen.");
                var zusKonflikte = ErmittleZusammenhangsKonflikte(blocks, slots, S, ignoriereLehrerSperren);
                if (zusKonflikte.Count > 0)
                    foreach (var m in zusKonflikte)
                        DiagLog(log, $"  [Diagnose]      • {m}");
                else
                    DiagLog(log, "  [Diagnose]      Keine einzelne UNr eindeutig identifizierbar — vermutlich Kombination mehrerer Blöcke, die sich gegenseitig die Doppelstunden-Zeitfenster wegnehmen.");
                MeldeStellhebel("Zusammenhangs-Regel");
                return;
            }

            if (grossePausen != null && grossePausen.Count > 0)
            {
                var s4c = Schritt(StufenName("Große Pausen"), tStufe, () =>
                    LöseModellMitFlags(blocks, slots, B, S, ignoriereLehrerSperren,
                    mitKlassenSperren: true,
                    fachraumLimit: fachraumLimit, mitRäume: true,
                    extraFreieTage: null, mitFreeDay: false,
                    grossePausen: grossePausen, verbotSpäteDoppel: false, mitDoppelstunden: true,
                    mitFachProKlasseProTag: true,
                    mitZusammenhangsConstraint: true,
                    timeoutSekunden: tStufe));
                if (StufeIstUrsache(s4c, "Große Pausen"))
                {
                    DiagLog(log, "  [Diagnose]    → Große Pausen verbieten Doppelstunden über die Pause (außer Spalte (E) gesetzt) und lassen zusammen mit den Zeitwunsch-Sperren zu wenig Zeitfenster übrig.");
                    var pauseKonflikte = ErmittleDoppelstundenKonflikte(blocks, slots, S, grossePausen);
                    if (pauseKonflikte.Count > 0)
                        foreach (var m in pauseKonflikte)
                            DiagLog(log, $"  [Diagnose]      • {m}");
                    else
                        DiagLog(log, "  [Diagnose]      Keine einzelne UNr eindeutig identifizierbar — vermutlich Kombination mehrerer Blöcke.");
                    MeldeStellhebel("Große Pausen");
                    return;
                }
            }

            // Stufe 4d: + Verbot später Doppelstunden (nur wenn eingeschaltet)
            if (verbotSpäteDoppel)
            {
                var s4 = Schritt(StufenName("Verbot später Doppelstunden"), tStufe, () =>
                    LöseModellMitFlags(blocks, slots, B, S, ignoriereLehrerSperren,
                    mitKlassenSperren: true,
                    fachraumLimit: fachraumLimit, mitRäume: true,
                    extraFreieTage: null, mitFreeDay: false,
                    grossePausen: grossePausen, verbotSpäteDoppel: true, mitDoppelstunden: true,
                    mitFachProKlasseProTag: true,
                    mitZusammenhangsConstraint: true,
                    timeoutSekunden: tStufe));
                if (StufeIstUrsache(s4, "Verbot später Doppelstunden"))
                {
                    DiagLog(log, "  [Diagnose]    → Das Verbot später Doppelstunden (ab Stunde 6) lässt zusammen mit den übrigen Sperren zu wenig Zeitfenster übrig (vollständig fixierte Doppelstunden sind davon ausgenommen).");
                    DiagLog(log, "  [Diagnose]    Prüfen: Schalter 'Verbot späte Doppelstunden' in Tabelle PM.");
                    MeldeStellhebel("Verbot später Doppelstunden");
                    return;
                }
            }

            // Stufe 5: + FreeDay (nur mit HART konfigurierten freien Tagen)
            var s5 = Schritt(StufenName("Harte freie Tage (FreeDay)"), tStufe, () =>
                LöseModellMitFlags(blocks, slots, B, S, ignoriereLehrerSperren,
                mitKlassenSperren: true,
                fachraumLimit: fachraumLimit, mitRäume: true,
                extraFreieTage: extraFreieTageHart, mitFreeDay: extraFreieTageHart != null,
                grossePausen: grossePausen, verbotSpäteDoppel: verbotSpäteDoppel, mitDoppelstunden: true,
                mitFachProKlasseProTag: true,
                timeoutSekunden: tStufe));
            if (StufeIstUrsache(s5, "FreeDay-Constraint (harte freie Tage)"))
            {
                DiagLog(log, "  [Diagnose]    → 'extraFreieTage' (-3) für mind. einen Lehrer ist nicht erfüllbar.");
                DiagLog(log, "  [Diagnose]    Prüfen: Spalte FT in der Exceldatei (Wert -3 = harte Sperre).");
                if (extraFreieTage != null && extraFreieTageHart != null &&
                    extraFreieTage.Count > extraFreieTageHart.Count)
                    DiagLog(log, $"  [Diagnose]    Hinweis: {extraFreieTage.Count - extraFreieTageHart.Count} Lehrer " +
                                  "mit -2 (Strafe) wurden bewusst aus dem Test ausgelassen.");

                // Schuldigen suchen: jeden hart geforderten Lehrer EINZELN testen.
                if (extraFreieTageHart != null)
                {
                    var schuldigeFt = new List<string>();
                    var offen = new List<string>();
                    int ftNr = 0;
                    foreach (var kv in extraFreieTageHart)
                    {
                        if (AbbruchAngefordert) break;
                        ftNr++;
                        var einzeln = new Dictionary<string, int> { [kv.Key] = kv.Value };
                        var sx = Schritt($"Freie Tage einzeln {ftNr} von {extraFreieTageHart.Count}: {kv.Key}", tStufe, () =>
                            LöseModellMitFlags(blocks, slots, B, S, ignoriereLehrerSperren,
                            mitKlassenSperren: true,
                            fachraumLimit: fachraumLimit, mitRäume: true,
                            extraFreieTage: einzeln, mitFreeDay: true,
                            grossePausen: grossePausen, verbotSpäteDoppel: verbotSpäteDoppel, mitDoppelstunden: true,
                            mitFachProKlasseProTag: true,
                            timeoutSekunden: tStufe));
                        if (sx == CpSolverStatus.Infeasible)
                            schuldigeFt.Add($"{kv.Key} ({kv.Value} freie(r) Tag(e))");
                        EinzelErgebnis(kv.Key, sx, tStufe, offen);
                    }

                    EinzelZusammenfassung("Schon allein nicht erfüllbar (freie Tage)", schuldigeFt, offen, tStufe,
                        "Kein Lehrer ist für sich allein unerfüllbar — erst die " +
                        "Kombination mehrerer freier Tage blockiert.");
                }

                MeldeStellhebel("FreeDay-Constraint");
                return;
            }

            // Stufe 6: + harte StD-Regeln (nur Lehrer mit "hart"-Flag)
            if (stdRegelnHart != null && stdRegelnHart.Count > 0)
            {
                var s6 = Schritt(StufenName("Harte StD-Regeln"), tVoll, () =>
                    LöseModellMitFlags(blocks, slots, B, S, ignoriereLehrerSperren,
                    mitKlassenSperren: true,
                    fachraumLimit: fachraumLimit, mitRäume: true,
                    extraFreieTage: extraFreieTageHart, mitFreeDay: extraFreieTageHart != null,
                    grossePausen: grossePausen, verbotSpäteDoppel: verbotSpäteDoppel, mitDoppelstunden: true,
                    mitFachProKlasseProTag: true,
                    stdRegelnHart: stdRegelnHart,
                    timeoutSekunden: tVoll));
                if (StufeIstUrsache(s6, "Harte StD-Regeln", tVoll))
                {
                    DiagLog(log, $"  [Diagnose]    → {stdRegelnHart.Count} Lehrer haben im Sheet StD mindestens " +
                                  "ein 'hart'-Flag (HohlWoche/Folge/Einzel/DoppelHohl/DreifachHohl).");
                    DiagLog(log, "  [Diagnose]    ACHTUNG: StD ist die LETZTE Stufe der Kaskade. Dass es hier kippt, " +
                                 "heißt nur, dass StD den Ausschlag gibt — nicht, dass StD allein schuld ist. " +
                                 "Der Auslass-Test unten sagt, welche Einstellungen genauso wirken.");

                    // Schuldigen suchen: jeden betroffenen Lehrer EINZELN testen.
                    // Nur Lehrer mit Flag kommen in Frage, das sind wenige Solves.
                    var schuldige = new List<string>();
                    var offen = new List<string>();
                    int lehrerNr = 0;
                    foreach (var kv in stdRegelnHart)
                    {
                        if (AbbruchAngefordert) break;
                        lehrerNr++;
                        var einzeln = new Dictionary<string, LehrerStammdaten> { [kv.Key] = kv.Value };
                        var sx = Schritt($"StD einzeln {lehrerNr} von {stdRegelnHart.Count}: {kv.Key}", tVoll, () =>
                            LöseModellMitFlags(blocks, slots, B, S, ignoriereLehrerSperren,
                            mitKlassenSperren: true,
                            fachraumLimit: fachraumLimit, mitRäume: true,
                            extraFreieTage: extraFreieTageHart, mitFreeDay: extraFreieTageHart != null,
                            grossePausen: grossePausen, verbotSpäteDoppel: verbotSpäteDoppel, mitDoppelstunden: true,
                            mitFachProKlasseProTag: true,
                            stdRegelnHart: einzeln,
                            timeoutSekunden: tVoll));
                        // Timeout liefert 'Unknown' -> nicht als Ursache melden, aber als unentschieden.
                        if (sx == CpSolverStatus.Infeasible)
                            schuldige.Add(BeschreibeHarteRegeln(kv.Value));
                        EinzelErgebnis(kv.Key, sx, tVoll, offen);
                    }

                    EinzelZusammenfassung("Schon allein nicht erfüllbar", schuldige, offen, tVoll,
                        "Kein Lehrer ist für sich allein unerfüllbar — erst die " +
                        "Kombination mehrerer harter Regeln blockiert.");
                    DiagLog(log, "  [Diagnose]    Prüfen: Spalten 'Hohlmax Woche hart' bis 'DreifachHohl hart' im Sheet StD.");
                    MeldeStellhebel("Harte StD-Regeln");
                    return;
                }
            }

            // Stufe: + Verbot Bad units (Lehrer mit Spalte "Verbot Bad units")
            if (verbotBadUnitsLehrer != null && verbotBadUnitsLehrer.Count > 0)
            {
                var sBad = Schritt(StufenName("Verbot Bad units"), tVoll, () =>
                    LöseModellMitFlags(blocks, slots, B, S, ignoriereLehrerSperren,
                    mitKlassenSperren: true,
                    fachraumLimit: fachraumLimit, mitRäume: true,
                    extraFreieTage: extraFreieTageHart, mitFreeDay: extraFreieTageHart != null,
                    grossePausen: grossePausen, verbotSpäteDoppel: verbotSpäteDoppel, mitDoppelstunden: true,
                    mitFachProKlasseProTag: true,
                    stdRegelnHart: stdRegelnHart,
                    verbotBadUnitsLehrer: verbotBadUnitsLehrer,
                    timeoutSekunden: tVoll));
                if (StufeIstUrsache(sBad, "Verbot Bad units", tVoll))
                {
                    DiagLog(log, $"  [Diagnose]    → 'Verbot Bad units' für {verbotBadUnitsLehrer.Count} Lehrer " +
                                  "ist nicht erfüllbar: mind. ein gesperrter Lehrer käme um eine späte päd. " +
                                  "Einheit nicht herum.");

                    // Schuldigen suchen: jeden gesperrten Lehrer EINZELN testen.
                    var schuldige = new List<string>();
                    var offen = new List<string>();
                    int lehrerNr = 0;
                    foreach (var lehrer in verbotBadUnitsLehrer)
                    {
                        if (AbbruchAngefordert) break;
                        lehrerNr++;
                        var einzeln = new HashSet<string> { lehrer };
                        var sx = Schritt($"Verbot Bad units einzeln {lehrerNr} von {verbotBadUnitsLehrer.Count}: {lehrer}", tVoll, () =>
                            LöseModellMitFlags(blocks, slots, B, S, ignoriereLehrerSperren,
                            mitKlassenSperren: true,
                            fachraumLimit: fachraumLimit, mitRäume: true,
                            extraFreieTage: extraFreieTageHart, mitFreeDay: extraFreieTageHart != null,
                            grossePausen: grossePausen, verbotSpäteDoppel: verbotSpäteDoppel, mitDoppelstunden: true,
                            mitFachProKlasseProTag: true,
                            stdRegelnHart: stdRegelnHart,
                            verbotBadUnitsLehrer: einzeln,
                            timeoutSekunden: tVoll));
                        if (sx == CpSolverStatus.Infeasible)
                            schuldige.Add(lehrer);
                        EinzelErgebnis(lehrer, sx, tVoll, offen);
                    }

                    EinzelZusammenfassung("Schon allein nicht erfüllbar (Verbot Bad units)", schuldige, offen, tVoll,
                        "Kein gesperrter Lehrer ist für sich allein unerfüllbar — " +
                        "erst die Kombination mit anderen Vorgaben blockiert.");
                    DiagLog(log, "  [Diagnose]    Prüfen: Spalte 'Verbot Bad units' im Sheet StD.");
                    MeldeStellhebel("Verbot Bad units");
                    return;
                }
            }

            // Stufe: + harte freie Stunden / Band (Lehrer mit -3 bzw. -2+Verbot)
            if (extraFreieStundenHart != null && extraFreieStundenHart.Count > 0)
            {
                var sBand = Schritt(StufenName("Harte freie Stunden (Band)"), tVoll, () =>
                    LöseModellMitFlags(blocks, slots, B, S, ignoriereLehrerSperren,
                    mitKlassenSperren: true,
                    fachraumLimit: fachraumLimit, mitRäume: true,
                    extraFreieTage: extraFreieTageHart, mitFreeDay: extraFreieTageHart != null,
                    grossePausen: grossePausen, verbotSpäteDoppel: verbotSpäteDoppel, mitDoppelstunden: true,
                    mitFachProKlasseProTag: true,
                    stdRegelnHart: stdRegelnHart,
                    verbotBadUnitsLehrer: verbotBadUnitsLehrer,
                    extraFreieStunden: extraFreieStundenHart, mitFreeHour: true,
                    freieStundenBereich: freieStundenBereichHart,
                    timeoutSekunden: tVoll));
                if (StufeIstUrsache(sBand, "Harte freie Stunden (Band)", tVoll))
                {
                    DiagLog(log, $"  [Diagnose]    → Ein hartes freies Band (-3 bzw. -2 mit Verbot) für mind. " +
                                  "einen Lehrer ist nicht erfüllbar.");

                    // Schuldigen suchen: jeden gesperrten Lehrer EINZELN testen.
                    var schuldige = new List<string>();
                    var offen = new List<string>();
                    int lehrerNr = 0;
                    foreach (var kv in extraFreieStundenHart)
                    {
                        if (AbbruchAngefordert) break;
                        lehrerNr++;
                        var einzelnAnz = new Dictionary<string, int> { [kv.Key] = kv.Value };
                        var einzelnBer = new Dictionary<string, (int von, int bis)>();
                        if (freieStundenBereichHart != null && freieStundenBereichHart.TryGetValue(kv.Key, out var ber))
                            einzelnBer[kv.Key] = ber;
                        string bandTxt = einzelnBer.TryGetValue(kv.Key, out var b2)
                            ? FreieStunden.FormatBereich(b2.von, b2.bis) : "?";

                        var sx = Schritt($"Band einzeln {lehrerNr} von {extraFreieStundenHart.Count}: {kv.Key}", tVoll, () =>
                            LöseModellMitFlags(blocks, slots, B, S, ignoriereLehrerSperren,
                            mitKlassenSperren: true,
                            fachraumLimit: fachraumLimit, mitRäume: true,
                            extraFreieTage: extraFreieTageHart, mitFreeDay: extraFreieTageHart != null,
                            grossePausen: grossePausen, verbotSpäteDoppel: verbotSpäteDoppel, mitDoppelstunden: true,
                            mitFachProKlasseProTag: true,
                            stdRegelnHart: stdRegelnHart,
                            verbotBadUnitsLehrer: verbotBadUnitsLehrer,
                            extraFreieStunden: einzelnAnz, mitFreeHour: true,
                            freieStundenBereich: einzelnBer,
                            timeoutSekunden: tVoll));
                        if (sx == CpSolverStatus.Infeasible)
                            schuldige.Add($"{kv.Key} (Band {bandTxt}, {kv.Value} Tag(e))");
                        EinzelErgebnis(kv.Key, sx, tVoll, offen);
                    }

                    EinzelZusammenfassung("Schon allein nicht erfüllbar (freies Band)", schuldige, offen, tVoll,
                        "Kein Lehrer ist für sich allein unerfüllbar — erst die " +
                        "Kombination mit anderen Vorgaben blockiert.");
                    DiagLog(log, "  [Diagnose]    Prüfen: Spalten 'Freie Stunden' / 'Tage freie Stunden' / " +
                                 "'Gewicht freie Stunden' im Sheet StD.");
                    MeldeStellhebel("Harte freie Stunden (Band)");
                    return;
                }
            }

            // Stufe: + harte Spät-Früh-Regel (-3-Lehrer). Lehrerspezifische
            // Ursachensuche: erst die Familie testen, dann jeden -3-Lehrer
            // einzeln (leave-one-in), um die konkreten Schuldigen zu benennen.
            if (spätFrühHart != null && spätFrühHart.Count > 0)
            {
                var sSf = Schritt(StufenName("Harte Spät-Früh-Regel"), tVoll, () =>
                    LöseModellMitFlags(blocks, slots, B, S, ignoriereLehrerSperren,
                    mitKlassenSperren: true,
                    fachraumLimit: fachraumLimit, mitRäume: true,
                    extraFreieTage: extraFreieTageHart, mitFreeDay: extraFreieTageHart != null,
                    grossePausen: grossePausen, verbotSpäteDoppel: verbotSpäteDoppel, mitDoppelstunden: true,
                    mitFachProKlasseProTag: true,
                    stdRegelnHart: stdRegelnHart,
                    verbotBadUnitsLehrer: verbotBadUnitsLehrer,
                    extraFreieStunden: extraFreieStundenHart, mitFreeHour: extraFreieStundenHart != null,
                    freieStundenBereich: freieStundenBereichHart,
                    mitSpätFrüh: true, lehrerSpätFrühMinus3Hart: spätFrühHart,
                    spätGrenzeFolgetag: spätGrenzeFolgetag,
                    frühGrenzeFolgetag: frühGrenzeFolgetag,
                    schwelleStdTagVortag: schwelleStdTagVortag,
                    timeoutSekunden: tVoll));
                if (StufeIstUrsache(sSf, "Harte Spät-Früh-Regel", tVoll))
                {
                    DiagLog(log, "  [Diagnose]    → Die harte Regel 'später Tag ⇒ späterer Beginn am " +
                                 "Folgetag' (-3) ist für mind. einen Lehrer nicht erfüllbar.");

                    var schuldige = new List<string>();
                    var offen = new List<string>();
                    int lehrerNr = 0;
                    foreach (var lehrer in spätFrühHart)
                    {
                        if (AbbruchAngefordert) break;
                        lehrerNr++;
                        var einzeln = new HashSet<string> { lehrer };
                        var sx = Schritt($"Spät-Früh einzeln {lehrerNr} von {spätFrühHart.Count}: {lehrer}", tVoll, () =>
                            LöseModellMitFlags(blocks, slots, B, S, ignoriereLehrerSperren,
                            mitKlassenSperren: true,
                            fachraumLimit: fachraumLimit, mitRäume: true,
                            extraFreieTage: extraFreieTageHart, mitFreeDay: extraFreieTageHart != null,
                            grossePausen: grossePausen, verbotSpäteDoppel: verbotSpäteDoppel, mitDoppelstunden: true,
                            mitFachProKlasseProTag: true,
                            stdRegelnHart: stdRegelnHart,
                            verbotBadUnitsLehrer: verbotBadUnitsLehrer,
                            extraFreieStunden: extraFreieStundenHart, mitFreeHour: extraFreieStundenHart != null,
                            freieStundenBereich: freieStundenBereichHart,
                            mitSpätFrüh: true, lehrerSpätFrühMinus3Hart: einzeln,
                            spätGrenzeFolgetag: spätGrenzeFolgetag,
                            frühGrenzeFolgetag: frühGrenzeFolgetag,
                            schwelleStdTagVortag: schwelleStdTagVortag,
                            timeoutSekunden: tVoll));
                        if (sx == CpSolverStatus.Infeasible)
                            schuldige.Add(lehrer);
                        EinzelErgebnis(lehrer, sx, tVoll, offen);
                    }

                    EinzelZusammenfassung("Schon allein nicht erfüllbar (Spät-Früh, -3)", schuldige, offen, tVoll,
                        "Kein Lehrer ist für sich allein unerfüllbar — erst die " +
                        "Kombination mit anderen Vorgaben blockiert.");
                    DiagLog(log, "  [Diagnose]    Prüfen: Spalte 'Gewicht Spät-Früh' (-3) im Sheet StD sowie " +
                                 "'Spätgrenze/Frühgrenze/Schwelle Std./Tag Vortag' in Tabelle PM.");
                    MeldeStellhebel("Harte Spät-Früh-Regel");
                    return;
                }
            }

            // Vorletzte Stufe: + Vber in der 1. Stunde nur mit Unterricht in der 2.
            if (vberErsteStunde)
            {
                var sVe = Schritt(StufenName(VberErsteStunde.Name), tVoll, () => VollesModell(mitBereitschaft: false));
                if (StufeIstUrsache(sVe, VberErsteStunde.Name, tVoll))
                {
                    DiagLog(log, "  [Diagnose]    → Eine Vber-Stunde muss in die 1. Stunde, aber die Lehrkraft kann danach " +
                                 "in der 2. Stunde keinen Unterricht haben " +
                                 $"(es genügen nicht: {string.Join(", ", VberErsteStunde.KeinUnterricht)}).");
                    DiagLog(log, "  [Diagnose]    Prüfen: in der 1. Stunde fixierte Vber-Zeilen (Fix UNrn) und Sperren in ZWL/ZWK/ZWU, " +
                                 "die nur noch Randstunden übrig lassen.");
                    MeldeStellhebel(VberErsteStunde.Name);
                    return;
                }
            }

            // Letzte Stufe: + Bereitschaften in der 1. Stunde = volles Modell.
            if (bereitschaftHart != null)
            {
                var sBe = Schritt(StufenName(Bereitschaft.Name), tVoll, () => VollesModell());
                if (StufeIstUrsache(sBe, Bereitschaft.Name, tVoll))
                {
                    DiagLog(log, "  [Diagnose]    → Die Bereitschaften in der 1. Stunde sind zusammen mit den übrigen Vorgaben nicht erfüllbar.");
                    DiagLog(log, "  [Diagnose]    Prüfen in Tabelle PM: Zahl senken, „Bereitschaften 1. Stunde hart“ = nein oder " +
                                 "„Höchstzahl Vber 1. Stunde je Lehrkraft“ erhöhen. In der UV: mehr Zeilen UV/Vber.");
                    MeldeStellhebel(Bereitschaft.Name);
                    return;
                }
            }

            if (gabUnentschieden)
            {
                DiagLog(log, "  [Diagnose] ⚠ Keine Stufe konnte als bewiesen unlösbar nachgewiesen werden, " +
                             "aber mindestens eine lief ins Zeitlimit.");
                DiagLog(log, $"  [Diagnose]    → Die Diagnose ist unvollständig. Zeitlimit in Tabelle PM erhöhen " +
                             $"(die Diagnose rechnet mit {tStufe}s je Stufe, {tVoll}s im vollen Modell) und erneut laufen lassen.");
            }
            else
            {
                DiagLog(log, "  [Diagnose] ✓ Mit allen geprüften Constraints feasible.");
                DiagLog(log, "  [Diagnose] ⚠ Das vollständige Diagnose-Modell ist feasible, der echte Solver aber nicht.");
                DiagLog(log, "  [Diagnose]    → Möglicherweise eine Constraint, die hier nicht abgebildet ist");
                DiagLog(log, "  [Diagnose]      (z.B. 'Späte Pädagogische Einheiten' als harte Constraint),");
                DiagLog(log, "  [Diagnose]      ein Solver-Timeout oder ein subtiler Tausch-/LTKZ-Effekt.");
            }
        }

        // =====================================================
        // DATENMODELL FÜR TAUSCHE
        //
        // TauschRolle: Ein Buchstabe innerhalb einer Gruppe,
        //   z.B. "5a" → Lehrer Win, Blöcke [825, 1007]
        //
        // TauschGruppe: Alle Rollen mit gleicher Zahl,
        //   z.B. Gruppe "5" → Rollen 5a, 5b, 5c, 5d, 5e
        //
        // TauschPaar: Ein konkreter Einzeltausch zweier Rollen
        //   innerhalb einer Gruppe, z.B. 5a↔5b (Win↔VB)
        //
        // Eine Tausch-Kombination = Liste von TauschPaaren,
        //   wobei jede Rolle höchstens einmal vorkommt.
        //   Beispiel: [5a↔5b, 1a↔1b] = zwei gleichzeitige Tausche
        // =====================================================

        class TauschRolle
        {
            public string Zahl;
            public string Buchstabe;
            public string Lehrer;
            public List<int> Blocks = new(); // Block-Indizes
        }

        class TauschGruppe
        {
            public string Zahl;
            public List<TauschRolle> Rollen = new();
        }

        // Ein konkreter Tausch: RolleA↔RolleB innerhalb einer Gruppe
        class TauschPaar
        {
            public TauschRolle RolleA;
            public TauschRolle RolleB;
            public string Label => $"{RolleA.Zahl}{RolleA.Buchstabe}↔{RolleB.Buchstabe}";
        }

        // =====================================================
        // ÖFFENTLICHE EINSTIEGSMETHODE
        // Gibt zurück: 2 beste ohne Tausch + 2 beste mit Tausch
        // =====================================================
        public static List<(int quality, int badUnits, int[,] belegung, string label, List<UnterrichtsBlock> blocks)> Planen(
            string excelPfad,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            Dictionary<string, int> fachraumLimit,
            Dictionary<string, int> extraFreieTage,
            int zeitlimitSekunden,
            int anzahlLösungenOhne,
            int anzahlLösungenMit,
            HashSet<string> nichtFreieTage,
            int gewichtFrüh,
            int gewichtSpät,
            int gewichtPäd,
            int gewichtFrei,
            int strafeHohl,
            int strafeDoppelHohl,
            int strafeDreifachHohl,
            int strafeStdFolge,
            int strafeEinzel,
            int strafeSpäteLk,
            int grenzeSpäteLk,
            Dictionary<string, LehrerStammdaten> lehrerStammdaten,
            List<(int stundeVor, int stundeNach)> grossePausen,
            bool verbotSpäteDoppel,
            int hauptfachSpätAnteilProzent,
            int strafeHauptfachSpät,
            bool verbotMinus2Lehrer,
            int strafeMinus2Lehrer,
            HashSet<string> lehrerFreiTageMinus2,
            HashSet<string> lehrerFreiTageMinus3,
            Action<string> log,
            out string debug,
            Action<SolverFortschritt> fortschritt = null,
            System.Threading.CancellationToken abbruch = default,
            int mindestAbstandBloecke = 5,
            Func<bool> darfDiagnose = null,
            // Freie Stunden (Teilband) — optional, damit bestehende Aufrufer
            // unveraendert bleiben. MainWindow uebergibt sie benannt.
            Dictionary<string, int> extraFreieStunden = null,
            Dictionary<string, (int von, int bis)> freieStundenBereich = null,
            HashSet<string> lehrerFreieStundenMinus2 = null,
            HashSet<string> lehrerFreieStundenMinus3 = null,
            // "Fächer-Doppelstd. nicht am selben Tag" (weiche Regel, pro Klasse) —
            // optional, damit bestehende Aufrufer unveraendert bleiben.
            HashSet<string> doppelSelberTagFaecher = null,
            int strafeDoppelSelberTag = 5,
            // "Später Tag -> späterer Beginn am Folgetag" (pro Lehrer opt-in) —
            // optional, damit bestehende Aufrufer unveraendert bleiben.
            int spätGrenzeFolgetag = 8,
            int frühGrenzeFolgetag = 1,
            int strafeSpätFrüh = 0,
            int schwelleStdTagVortag = 0,
            HashSet<string> lehrerSpätFrühMinus2 = null,
            HashSet<string> lehrerSpätFrühMinus3 = null,
            // Klassengruppen (Untis-Konzept). null => Leer = kein Feature.
            KlassenGruppen klassenGruppen = null,
            // Schneller Solver. null => Standard-Solver-Verhalten (unverändert).
            SchnellSolverOptionen schnell = null,
            // Fix-Relax: sind die FixUNrn allein schon unlösbar, wird der
            // Grundlauf EINMAL mit toleranten Fixierungs-Konflikten wiederholt
            // (Fixierungen bleiben hart, nur die von ihnen verursachten harten
            // Verstöße werden geduldet). false = altes Verhalten.
            bool fixRelaxBeiFixInfeasible = false,
            // Teilplan-Modus: bewusst gestarteter Sonderlauf, der möglichst
            // viele Unterrichte fehlerfrei verplant und den Rest fallenlässt.
            bool teilplanModus = false,
            // Absoluter Wochenstunden-Gap für Phase A (0 = exakt).
            int teilplanGapWst = 0,
            // Häkchen „Fixierte Unterrichte nie weglassen“: Teilplan und Teilplan
            // der Ursachensuche müssen alle fixierten UNrn verplanen. false = wie bisher.
            bool teilplanFixierteBehalten = false,
            // NuHo-Strafe in der Suche (PM „NuHo-Sollwert pro Zeitslot“ und „Strafe
            // zu wenig NuHo“): wirkt nur, wenn beide größer als 0 sind.
            int nuHoSollwert = 0,
            int strafeNuHo = 0,
            // Lauf nur über einen Teil der Unterrichte: ohne die Vorgabe
            // „Bereitschaften 1. Stunde“ aus PM.
            bool ohneBereitschaft = false)
        {
            _bereitschaftAus = ohneBereitschaft;

            // Diagnose-Buffer für aktuellen Lauf zurücksetzen
            _infeasibleDetails.Clear();
            UrsacheGefunden = false;
            FixRelaxZeitlimit = false;
            FixRelaxÜbersprungenZeitlimit = false;
            TeilplanFixierteUnvereinbar = false;
            _doppelKappungGeloggt = false;

            // Schnellmodus für diesen Lauf hinterlegen (PlanenIntern liest den
            // statischen Stand). null => wie bisher.
            _schnell = schnell;
            _schnellCapsAus = false;
            if (_schnell != null)
                log?.Invoke(
                    $"Schneller Solver aktiv: Gap {_schnell.RelativeGapLimit:P0}, " +
                    $"Phase-2-Gap {_schnell.Phase2RelativeGapLimit:P0}, " +
                    $"Greedy-Hint {(_schnell.GreedyStartHint ? "an" : "aus")}, " +
                    $"harte Kappungen {(_schnell.HatCaps ? "gesetzt" : "keine")}.");

            // Klassengruppen für diesen Lauf hinterlegen (wird von der
            // Klassenregel ClassConstraint.Add gelesen). Leer = wie bisher.
            _klassenGruppen = klassenGruppen ?? KlassenGruppen.Leer;

            // Fix-Relax-Option für diesen Lauf hinterlegen. false = unverändert.
            _fixRelaxErlaubt = fixRelaxBeiFixInfeasible;

            extraFreieStunden ??= new Dictionary<string, int>();
            freieStundenBereich ??= new Dictionary<string, (int von, int bis)>();
            lehrerFreieStundenMinus2 ??= new HashSet<string>();
            lehrerFreieStundenMinus3 ??= new HashSet<string>();
            doppelSelberTagFaecher ??= new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
            lehrerSpätFrühMinus2 ??= new HashSet<string>();
            lehrerSpätFrühMinus3 ??= new HashSet<string>();

            // Abbruch-Token für diesen Lauf hinterlegen, damit auch die
            // Diagnose-Hilfsmethoden (LöseModellMitFlags & Co.) darauf
            // reagieren können. Wird am Ende von Planen() wieder geleert;
            // bleibt es nach einer Ausnahme stehen, ist das folgenlos, weil
            // der nächste Lauf es hier ohnehin überschreibt.
            _laufAbbruch = abbruch;

            // Rückfrage „Mehr Laufzeit?“ nur in Läufen mit Rückfragen (siehe dort).
            _mehrZeitFragen = darfDiagnose != null;

            // Ein "Block-Umzug" ändert i.d.R. 2 Zellen (alter Slot 0, neuer Slot 1),
            // daher Umrechnung Blöcke -> Bits für die Hamming-Abstands-Constraints.
            int mindestAbstandBits = Math.Max(1, mindestAbstandBloecke * 2);

            var reporter = fortschritt != null ? new FortschrittReporter(fortschritt) : null;

            // Memoisierte Rückfrage: Der Nutzer soll bei Unlösbarkeit nur EINMAL
            // gefragt werden, obwohl es zwei Diagnose-Wege gibt (die stufenweise
            // Diagnose in PlanenIntern und DiagnoseEinzelInfeasible). Der erste
            // Aufruf ruft darfDiagnose auf und merkt sich die Antwort; alle
            // weiteren liefern denselben Wert ohne erneuten Dialog.
            bool? diagnoseErlaubtCache = null;
            Func<bool> diagnoseGate = darfDiagnose == null ? null : () =>
            {
                if (diagnoseErlaubtCache == null)
                    diagnoseErlaubtCache = darfDiagnose();
                return diagnoseErlaubtCache.Value;
            };

            Hohlstunden.MeldeVorgabe(log, blocks, lehrerStammdaten);
            if (VberErsteStundeGilt(blocks, slots))
                new VberErsteStunde(blocks, slots).MeldeVorgabe(log, verbotMinus2Lehrer);
            NuHoAnalyse.MeldeVorgabe(log, blocks, slots, lehrerStammdaten, nuHoSollwert, strafeNuHo, _fixRelaxErlaubt);
            MeldeBereitschaft(blocks, slots, verbotMinus2Lehrer, _fixRelaxErlaubt, teilplanModus, log);

            // Live-Export: schreibt während des Laufs periodisch den aktuell
            // besten Zwischenstand in eine eigene, nummerierte Excel-Datei im
            // "_live"-Unterordner neben der Zieldatei (siehe LiveExporter.cs).
            // Einmal pro Gesamtlauf angelegt, damit die Nummerierung über alle
            // Phasen hinweg fortläuft.
            var liveState = new LiveExportState(excelPfad, log);

            // Fix-Relax kommt in Frage, wenn die Option an ist UND es überhaupt
            // Fixierungen gibt.
            bool fixRelaxKandidat = _fixRelaxErlaubt &&
                slots.Any(s => s.FixUNrn != null && s.FixUNrn.Count > 0);

            // --------------------------------------------------
            // Checkup FixUNrn: vorab alle Konflikte in den
            // FixUNrn prüfen und in Excel-Sheet schreiben.
            // FR-3 (517): mit allen Vorgaben wie „5. Plan prüfen“ (StD-Regeln,
            // freie Tage/Stunden, Fachräume). Dazu bei „Fix-Relax = ja“, was der
            // Fix-Relax-Lauf dulden würde – ermittelt mit demselben Modell
            // (PlanenIntern bis vor die Rechnung). Diese Zählung entscheidet, ob ein
            // Fix-Relax-Lauf etwas ändern kann (516).
            // --------------------------------------------------
            FixRelaxDuldungen? fixDuldungen = null;
            if (fixRelaxKandidat && !abbruch.IsCancellationRequested)
            {
                try
                {
                    var duldErg = new FixRelaxDuldungen();
                    PlanenIntern(
                        excelPfad, blocks, slots, fachraumLimit, extraFreieTage,
                        zeile => { }, maxLösungen: 1, tauschKey: null,
                        bewiesenInfeasible: out _,
                        zeitlimitSekunden: zeitlimitSekunden,
                        nichtFreieTage: nichtFreieTage,
                        mindestAbstandBloecke: mindestAbstandBloecke,
                        gewichtFrüh: gewichtFrüh, gewichtSpät: gewichtSpät,
                        gewichtPäd: gewichtPäd, gewichtFrei: gewichtFrei,
                        strafeHohl: strafeHohl, strafeDoppelHohl: strafeDoppelHohl,
                        strafeDreifachHohl: strafeDreifachHohl, strafeStdFolge: strafeStdFolge,
                        strafeEinzel: strafeEinzel, strafeSpäteLk: strafeSpäteLk, grenzeSpäteLk: grenzeSpäteLk,
                        lehrerStammdaten: lehrerStammdaten,
                        grossePausen: grossePausen,
                        verbotSpäteDoppel: verbotSpäteDoppel,
                        hauptfachSpätAnteilProzent: hauptfachSpätAnteilProzent,
                        strafeHauptfachSpät: strafeHauptfachSpät,
                        verbotMinus2Lehrer: verbotMinus2Lehrer,
                        strafeMinus2Lehrer: strafeMinus2Lehrer,
                        lehrerFreiTageMinus2: lehrerFreiTageMinus2,
                        lehrerFreiTageMinus3: lehrerFreiTageMinus3,
                        extraFreieStunden: extraFreieStunden,
                        freieStundenBereich: freieStundenBereich,
                        lehrerFreieStundenMinus2: lehrerFreieStundenMinus2,
                        lehrerFreieStundenMinus3: lehrerFreieStundenMinus3,
                        doppelSelberTagFaecher: doppelSelberTagFaecher,
                        strafeDoppelSelberTag: strafeDoppelSelberTag,
                        spätGrenzeFolgetag: spätGrenzeFolgetag,
                        frühGrenzeFolgetag: frühGrenzeFolgetag,
                        strafeSpätFrüh: strafeSpätFrüh,
                        schwelleStdTagVortag: schwelleStdTagVortag,
                        lehrerSpätFrühMinus2: lehrerSpätFrühMinus2,
                        lehrerSpätFrühMinus3: lehrerSpätFrühMinus3,
                        abbruch: abbruch,
                        fixRelax: true,
                        duldungenZählen: duldErg);
                    if (duldErg.Ermittelt) fixDuldungen = duldErg;
                    else log("Checkup FixUNrn: Duldungen des Fix-Relax-Laufs nicht ermittelt – Fix-Relax läuft bei Bedarf wie bisher.");
                }
                catch (Exception ex)
                {
                    log($"Checkup FixUNrn: Duldungen des Fix-Relax-Laufs nicht ermittelt ({ex.Message}) – " +
                        "Fix-Relax läuft bei Bedarf wie bisher.");
                }
            }

            try
            {
                var fixVerletzungen = PlanValidator.PrüfeFixUNrn(blocks, slots, grossePausen,
                    extraFreieTage: extraFreieTage,
                    lehrerFreiTageMinus2: lehrerFreiTageMinus2,
                    lehrerFreiTageMinus3: lehrerFreiTageMinus3,
                    fachraumLimit: fachraumLimit,
                    verbotMinus2Lehrer: verbotMinus2Lehrer,
                    extraFreieStunden: extraFreieStunden,
                    freieStundenBereich: freieStundenBereich,
                    lehrerFreieStundenMinus2: lehrerFreieStundenMinus2,
                    lehrerFreieStundenMinus3: lehrerFreieStundenMinus3,
                    lehrerStammdaten: lehrerStammdaten,
                    gruppen: _klassenGruppen);
                var blattZeilen = new List<PlanValidator.Verletzung>(fixVerletzungen);
                if (fixDuldungen != null)
                    foreach (var (regel, wo) in fixDuldungen.GemeldeteStellen)
                        blattZeilen.Add(new PlanValidator.Verletzung(
                            "Fix-Relax-Duldung", "", 0, 0, "", "",
                            $"Fix-Relax würde dulden: {regel}" + (string.IsNullOrEmpty(wo) ? "" : $" – {wo}")));
                PlanValidator.SchreibeTabelle(excelPfad, blattZeilen, "ChkFix");
                log($"Checkup FixUNrn: {fixVerletzungen.Count} Verletzungen → Sheet 'Checkup FixUNrn'");
                if (fixVerletzungen.Count > 0)
                {
                    var topGruppen = fixVerletzungen
                        .GroupBy(v => v.Kategorie)
                        .OrderByDescending(g => g.Count())
                        .Take(5);
                    foreach (var g in topGruppen)
                        log($"  ⚠ {g.Key}: {g.Count()}");
                }
            }
            catch (Exception ex)
            {
                log($"Checkup FixUNrn fehlgeschlagen: {ex.Message}");
            }

            if (fixDuldungen != null)
            {
                if (fixDuldungen.Summe == 0)
                    log("Checkup FixUNrn (Fix-Relax): keine Duldungen – die Fixierungen erzwingen keinen Regelverstoß." +
                        (teilplanModus
                            ? ""
                            : " Ein Lauf mit toleranten Fixierungen rechnete dasselbe wie der Grundlauf und entfällt." +
                              (_schnell != null && _schnell.HatCaps && !_schnellCapsAus
                                  ? " (Ausnahme schneller Solver mit Kappungen: Nach einem Zeitlimit läuft er weiter, " +
                                    "weil er ohne Kappungen rechnet.)"
                                  : "")));
                else
                {
                    var gemeldet = fixDuldungen.GemeldeteStellen;
                    if (gemeldet.Count == 0)
                        log("Checkup FixUNrn (Fix-Relax): keine Regelverstöße zwischen Fixierungen gefunden.");
                    else
                        log($"Checkup FixUNrn (Fix-Relax): {gemeldet.Count} Duldung(en) möglich – " +
                            string.Join(", ", gemeldet.GroupBy(d => d.regel).Select(g => $"{g.Key} {g.Count()}×")) +
                            " → Sheet 'Checkup FixUNrn'.");
                    const int maxStellen = 8;
                    foreach (var (regel, wo) in gemeldet.Take(maxStellen))
                        log($"  ⚠ {regel}" + (string.IsNullOrEmpty(wo) ? "" : $": {wo}"));
                    if (gemeldet.Count > maxStellen)
                        log($"  … und {gemeldet.Count - maxStellen} weitere (Sheet 'Checkup FixUNrn').");
                }
            }

            // Fix-Relax-Lauf nach gescheitertem Grundlauf (Button 10, Vollplan)
            // überflüssig? Nur, wenn der Checkup sicher keine Duldung fand.
            bool fixRelaxOhneWirkung = fixRelaxKandidat && fixDuldungen != null && fixDuldungen.Summe == 0;

            // --------------------------------------------------
            // Prüfung je UNr: gibt es für jeden Unterricht überhaupt genügend
            // erlaubte Slots (ZWK, ZWL, fixierte Stunden)? Nur eine Meldung,
            // der Lauf startet trotzdem.
            // --------------------------------------------------
            try
            {
                MeldeErlaubteSlots(blocks, slots, verbotMinus2Lehrer, log,
                    HarteFreieTage(extraFreieTage, lehrerFreiTageMinus3, lehrerFreiTageMinus2, verbotMinus2Lehrer));
            }
            catch (Exception ex)
            {
                log($"Prüfung der erlaubten Slots je UNr fehlgeschlagen: {ex.Message}");
            }

            // --------------------------------------------------
            // TEILPLAN-MODUS (bewusst gestarteter Sonderlauf):
            // Verplant möglichst viele Unterrichte (nach Wochenstunden
            // gewichtet) fehlerfrei; nicht unterzubringende UNr werden
            // fallengelassen und erscheinen im Editor als offen.
            // Kein Tausch, keine Diagnosekaskade.
            // Bei „Fix-Relax = ja“ gelten dieselben Duldungen wie bei Button 15:
            // fixierte Unterrichte fallen nicht schon deshalb weg, weil sie sich
            // gegenseitig widersprechen.
            // --------------------------------------------------
            // Ursachensuche mit Teilplan (nach gescheitertem Fix-Relax und – nach
            // Rückfrage – nach einem Teilplan mit offenen Unterrichten). Die
            // Variablen stehen vor dem Teilplan-Block, weil auch er die Suche
            // benutzt (AnalysiereTeilplanUrsache, weiter unten).
            bool ursacheLautZwk = false;   // ZWK/ZWU: Lehrertausch hilft nicht
            var ursacheZeilen = new List<string>();
            // Fix-Relax im Teilplan der Ursachensuche: nach gescheitertem Fix-Relax
            // immer; nach einem Teilplan-Lauf so wie dieser (PM „Fix-Relax“).
            bool teilUrsacheFixRelax = true;

            if (teilplanModus)
            {
                log("Teilplan-Modus: maximale fehlerfreie Teilverplanung (nach Wochenstunden)...");
                if (fixRelaxKandidat)
                    log("Teilplan-Modus: Fix-Relax aktiv – Verstöße, die allein durch Fixierungen entstehen, " +
                        "werden geduldet.");
                if (teilplanFixierteBehalten && slots.Any(s => s.FixUNrn != null && s.FixUNrn.Count > 0))
                    log("Teilplan-Modus: „Fixierte Unterrichte nie weglassen“ – alle fixierten Unterrichte müssen " +
                        "verplant werden; wegfallen dürfen nur nicht fixierte.");
                reporter?.SetzePhase("Teilplan: max. Unterrichte");

                var teilErgebnisInfo = new TeilplanUrsache();
                var teilLösungen = PlanenIntern(
                    excelPfad, blocks, slots, fachraumLimit, extraFreieTage,
                    log, maxLösungen: anzahlLösungenOhne, tauschKey: null,
                    bewiesenInfeasible: out bool teilplanUnlösbar,
                    zeitlimitSekunden: zeitlimitSekunden,
                    nichtFreieTage: nichtFreieTage,
                    mindestAbstandBloecke: mindestAbstandBloecke,
                    gewichtFrüh: gewichtFrüh, gewichtSpät: gewichtSpät,
                    gewichtPäd: gewichtPäd, gewichtFrei: gewichtFrei,
                    strafeHohl: strafeHohl, strafeDoppelHohl: strafeDoppelHohl,
                    strafeDreifachHohl: strafeDreifachHohl, strafeStdFolge: strafeStdFolge,
                    strafeEinzel: strafeEinzel, strafeSpäteLk: strafeSpäteLk, grenzeSpäteLk: grenzeSpäteLk,
                    lehrerStammdaten: lehrerStammdaten,
                    grossePausen: grossePausen,
                    verbotSpäteDoppel: verbotSpäteDoppel,
                    hauptfachSpätAnteilProzent: hauptfachSpätAnteilProzent,
                    strafeHauptfachSpät: strafeHauptfachSpät,
                    verbotMinus2Lehrer: verbotMinus2Lehrer,
                    strafeMinus2Lehrer: strafeMinus2Lehrer,
                    lehrerFreiTageMinus2: lehrerFreiTageMinus2,
                    lehrerFreiTageMinus3: lehrerFreiTageMinus3,
                    extraFreieStunden: extraFreieStunden,
                    freieStundenBereich: freieStundenBereich,
                    lehrerFreieStundenMinus2: lehrerFreieStundenMinus2,
                    lehrerFreieStundenMinus3: lehrerFreieStundenMinus3,
                    doppelSelberTagFaecher: doppelSelberTagFaecher,
                    strafeDoppelSelberTag: strafeDoppelSelberTag,
                    spätGrenzeFolgetag: spätGrenzeFolgetag,
                    frühGrenzeFolgetag: frühGrenzeFolgetag,
                    strafeSpätFrüh: strafeSpätFrüh,
                    nuHoSollwert: nuHoSollwert, strafeNuHo: strafeNuHo,
                    schwelleStdTagVortag: schwelleStdTagVortag,
                    lehrerSpätFrühMinus2: lehrerSpätFrühMinus2,
                    lehrerSpätFrühMinus3: lehrerSpätFrühMinus3,
                    reporter: reporter, abbruch: abbruch, liveState: liveState,
                    darfDiagnose: diagnoseGate,
                    fixRelax: fixRelaxKandidat,
                    teilplanModus: true,
                    teilplanGapWst: teilplanGapWst,
                    fixierteBehalten: teilplanFixierteBehalten,
                    teilplanErgebnis: teilErgebnisInfo);
                if (teilErgebnisInfo.FixierteUnvereinbar) TeilplanFixierteUnvereinbar = true;

                if (fixRelaxKandidat && teilLösungen.Count > 0)
                    MeldeGeduldeteVerstöße("Teil_1", teilLösungen[0].belegung, blocks, slots, log,
                        grossePausen, fachraumLimit, lehrerStammdaten, verbotMinus2Lehrer,
                        extraFreieTage, lehrerFreiTageMinus2, lehrerFreiTageMinus3,
                        extraFreieStunden, freieStundenBereich,
                        lehrerFreieStundenMinus2, lehrerFreieStundenMinus3, _klassenGruppen);

                // Offene Unterrichte: nach Rückfrage dieselbe Ursachensuche wie nach
                // einem unlösbaren Vollplan – mit genau den hier offenen UNrn, ohne den
                // Teilplan noch einmal zu rechnen.
                if (teilLösungen.Count > 0 && teilErgebnisInfo.Berechnet &&
                    teilErgebnisInfo.Weggelassen.Count > 0 &&
                    !abbruch.IsCancellationRequested && diagnoseGate != null)
                {
                    if (diagnoseGate())
                    {
                        teilUrsacheFixRelax = fixRelaxKandidat;
                        AnalysiereTeilplanUrsache(teilErgebnisInfo);
                        PrüfeVorgabenEinzeln();
                    }
                    else
                        log("  [Diagnose] Ursachensuche für die offenen Unterrichte vom Nutzer übersprungen.");
                }

                var teilErgebnis = new List<(int quality, int badUnits, int[,] belegung, string label, List<UnterrichtsBlock> blocks)>();
                for (int i = 0; i < teilLösungen.Count; i++)
                {
                    var l = teilLösungen[i];
                    teilErgebnis.Add((l.quality, l.badUnits, l.belegung, $"Teil_{i + 1}", blocks));
                }

                debug = teilErgebnis.Count > 0
                    ? $"Teilplan-Modus: {teilErgebnis.Count} Teillösung(en) erzeugt."
                    : abbruch.IsCancellationRequested
                        ? "Der Lauf wurde abgebrochen, bevor ein Teilplan gefunden war."
                    : TeilplanFixierteUnvereinbar
                        ? TeilplanFixierteUnvereinbarText
                    : teilplanUnlösbar
                        ? TeilplanUnlösbarText
                        : TeilplanZeitlimitText(zeitlimitSekunden);

                _laufAbbruch = System.Threading.CancellationToken.None;
                _schnell = null;
                _schnellCapsAus = false;
                return teilErgebnis;
            }

            // --------------------------------------------------
            // Tauschgruppen aufbauen
            // --------------------------------------------------
            var tauschGruppen = BaueTauschGruppen(blocks, log);

            log($"Tauschgruppen gefunden: {tauschGruppen.Count}");
            foreach (var g in tauschGruppen)
                log($"  Gruppe {g.Zahl}: {string.Join(", ", g.Rollen.Select(r => $"{r.Buchstabe}={r.Lehrer}({r.Blocks.Count} Blöcke)"))}");

            // Alle erlaubten Einzelpaare erzeugen (je 2 Rollen einer Gruppe)
            var alleEinzelPaare = BaueAlleEinzelPaare(tauschGruppen);
            log($"Erlaubte Einzeltausch-Paare: {alleEinzelPaare.Count}");

            // --------------------------------------------------
            // PHASE 1: Ohne Tausch – 2 beste Lösungen
            // --------------------------------------------------
            log("Phase 1: Ohne Tausch...");
            reporter?.SetzePhase("Phase 1: ohne Tausch");

            // Wird nach Phase 1 ohnehin Fix-Relax versucht (Option an UND
            // Fixierungen vorhanden), dann die Ursachensuche im ERSTEN
            // Phase-1-Lauf zurückstellen: erst Fix-Relax, der "Ursache
            // suchen?"-Dialog und die (u. U. minutenlange) Diagnose erst dann,
            // wenn auch Fix-Relax keine Lösung bringt. Dasselbe gilt für harte
            // Kappungen des schnellen Solvers: erst der Lauf ohne Kappungen.
            bool kappungenAktiv = _schnell != null && _schnell.HatCaps && !_schnellCapsAus;

            var ohneBlöcke = blocks; // Original-Blöcke
            var ohneLösungen = PlanenIntern(
                excelPfad, blocks, slots, fachraumLimit, extraFreieTage,
                log, maxLösungen: anzahlLösungenOhne, tauschKey: null,
                bewiesenInfeasible: out bool phase1Infeasible,
                zeitlimitSekunden: zeitlimitSekunden,
                nichtFreieTage: nichtFreieTage,
                mindestAbstandBloecke: mindestAbstandBloecke,
                gewichtFrüh: gewichtFrüh, gewichtSpät: gewichtSpät,
                gewichtPäd: gewichtPäd, gewichtFrei: gewichtFrei,
                strafeHohl: strafeHohl, strafeDoppelHohl: strafeDoppelHohl,
                strafeDreifachHohl: strafeDreifachHohl, strafeStdFolge: strafeStdFolge,
                strafeEinzel: strafeEinzel, strafeSpäteLk: strafeSpäteLk, grenzeSpäteLk: grenzeSpäteLk,
                lehrerStammdaten: lehrerStammdaten,
                grossePausen: grossePausen,
                verbotSpäteDoppel: verbotSpäteDoppel,
                hauptfachSpätAnteilProzent: hauptfachSpätAnteilProzent,
                strafeHauptfachSpät: strafeHauptfachSpät,
                verbotMinus2Lehrer: verbotMinus2Lehrer,
                strafeMinus2Lehrer: strafeMinus2Lehrer,
                lehrerFreiTageMinus2: lehrerFreiTageMinus2,
                lehrerFreiTageMinus3: lehrerFreiTageMinus3,
                extraFreieStunden: extraFreieStunden,
                freieStundenBereich: freieStundenBereich,
                lehrerFreieStundenMinus2: lehrerFreieStundenMinus2,
                lehrerFreieStundenMinus3: lehrerFreieStundenMinus3,
                doppelSelberTagFaecher: doppelSelberTagFaecher,
                strafeDoppelSelberTag: strafeDoppelSelberTag,
                spätGrenzeFolgetag: spätGrenzeFolgetag,
                frühGrenzeFolgetag: frühGrenzeFolgetag,
                strafeSpätFrüh: strafeSpätFrüh,
                nuHoSollwert: nuHoSollwert, strafeNuHo: strafeNuHo,
                schwelleStdTagVortag: schwelleStdTagVortag,
                lehrerSpätFrühMinus2: lehrerSpätFrühMinus2,
                lehrerSpätFrühMinus3: lehrerSpätFrühMinus3,
                reporter: reporter, abbruch: abbruch, liveState: liveState,
                darfDiagnose: diagnoseGate,
                // Fix-Relax-Lauf entfällt (Checkup ohne Duldungen, 516): Dann gleich
                // hier die Ursachensuche mit Teilplan wie nach einem gescheiterten
                // Fix-Relax-Lauf – die Modelle sind gleich.
                ursachensucheUnterdruecken: (fixRelaxKandidat && !fixRelaxOhneWirkung) || kappungenAktiv,
                ursacheVorab: fixRelaxOhneWirkung ? SucheUrsacheMitTeilplan : null);
            if (reporter != null)
                foreach (var l in ohneLösungen)
                    reporter.MeldeGefundeneLösung(l.label, l.quality, l.badUnits);

            log($"  Ohne Tausch: {ohneLösungen.Count} Lösungen" +
                (ohneLösungen.Count > 0
                    ? $", beste Qualität: {ohneLösungen[0].quality}"
                    : " – KEINE LÖSUNG OHNE TAUSCH, starte trotzdem Phase 2..."));

            // Schneller Solver – Sicherheitsnetz für Hebel 3 (harte Kappungen):
            // Hat der Grundlauf durch die Caps KEINE Lösung und ist er BEWIESEN
            // unlösbar, wird EINMAL ohne Kappungen wiederholt. _schnellCapsAus
            // bleibt danach true, damit auch die Tauschphase kappungsfrei läuft
            // (wenn die Caps schon den Grundplan sprengen, blockieren sie den
            // Tausch ebenso).
            if (_schnell != null && _schnell.HatCaps && !_schnellCapsAus
                && ohneLösungen.Count == 0 && phase1Infeasible)
            {
                log("Schneller Solver: Grundlauf mit harten Kappungen unlösbar – " +
                    "wiederhole EINMAL ohne Kappungen.");
                _schnellCapsAus = true;
                reporter?.SetzePhase("Phase 1: ohne Tausch (ohne Kappungen)");
                ohneLösungen = PlanenIntern(
                    excelPfad, blocks, slots, fachraumLimit, extraFreieTage,
                    log, maxLösungen: anzahlLösungenOhne, tauschKey: null,
                    bewiesenInfeasible: out phase1Infeasible,
                    zeitlimitSekunden: zeitlimitSekunden,
                    nichtFreieTage: nichtFreieTage,
                    mindestAbstandBloecke: mindestAbstandBloecke,
                    gewichtFrüh: gewichtFrüh, gewichtSpät: gewichtSpät,
                    gewichtPäd: gewichtPäd, gewichtFrei: gewichtFrei,
                    strafeHohl: strafeHohl, strafeDoppelHohl: strafeDoppelHohl,
                    strafeDreifachHohl: strafeDreifachHohl, strafeStdFolge: strafeStdFolge,
                    strafeEinzel: strafeEinzel, strafeSpäteLk: strafeSpäteLk, grenzeSpäteLk: grenzeSpäteLk,
                    lehrerStammdaten: lehrerStammdaten,
                    grossePausen: grossePausen,
                    verbotSpäteDoppel: verbotSpäteDoppel,
                    hauptfachSpätAnteilProzent: hauptfachSpätAnteilProzent,
                    strafeHauptfachSpät: strafeHauptfachSpät,
                    verbotMinus2Lehrer: verbotMinus2Lehrer,
                    strafeMinus2Lehrer: strafeMinus2Lehrer,
                    lehrerFreiTageMinus2: lehrerFreiTageMinus2,
                    lehrerFreiTageMinus3: lehrerFreiTageMinus3,
                    extraFreieStunden: extraFreieStunden,
                    freieStundenBereich: freieStundenBereich,
                    lehrerFreieStundenMinus2: lehrerFreieStundenMinus2,
                    lehrerFreieStundenMinus3: lehrerFreieStundenMinus3,
                    doppelSelberTagFaecher: doppelSelberTagFaecher,
                    strafeDoppelSelberTag: strafeDoppelSelberTag,
                    spätGrenzeFolgetag: spätGrenzeFolgetag,
                    frühGrenzeFolgetag: frühGrenzeFolgetag,
                    strafeSpätFrüh: strafeSpätFrüh,
                    nuHoSollwert: nuHoSollwert, strafeNuHo: strafeNuHo,
                    schwelleStdTagVortag: schwelleStdTagVortag,
                    lehrerSpätFrühMinus2: lehrerSpätFrühMinus2,
                    lehrerSpätFrühMinus3: lehrerSpätFrühMinus3,
                    reporter: reporter, abbruch: abbruch, liveState: liveState,
                    darfDiagnose: diagnoseGate,
                    ursachensucheUnterdruecken: fixRelaxKandidat && !fixRelaxOhneWirkung,
                    ursacheVorab: fixRelaxOhneWirkung ? SucheUrsacheMitTeilplan : null);
                if (reporter != null)
                    foreach (var l in ohneLösungen)
                        reporter.MeldeGefundeneLösung(l.label, l.quality, l.badUnits);
                log($"  Ohne Tausch (ohne Kappungen): {ohneLösungen.Count} Lösungen" +
                    (ohneLösungen.Count > 0 ? $", beste Qualität: {ohneLösungen[0].quality}" : ""));
            }

            // --------------------------------------------------
            // FIX-RELAX: FixUNrn allein infeasible?
            // Bringt der Grundlauf keine Lösung (bewiesen unlösbar ODER nur
            // Zeitlimit), existieren Fixierungen und ist die Option gesetzt,
            // wird EINMAL erneut gelöst — die
            // Fixierungen bleiben hart, aber JEDER harte Verstoß, der
            // ausschließlich von fixierten Stunden gebildet wird, wird
            // toleriert (Details: Kopf von PlanenIntern, Parameter fixRelax).
            // Sobald eine nicht fixierte Stunde beteiligt wäre, bleibt die
            // Regel hart -> es entstehen keine WEITEREN harten Fehler. Kommt eine Lösung
            // zustande, wird sie verwendet und die Einzel-Diagnose entfällt (da
            // ohneLösungen dann nicht mehr leer ist). Phase 2 (Tausch) rechnet
            // danach in jedem Fall mit Fix-Relax weiter.
            // Nach einem bloßen Zeitlimit ist offen, ob der Plan auch streng
            // ginge. Fix-Relax schadet dann nicht: Hält ein Plan alle harten
            // Regeln ein, entstehen aus den Fixierungen keine Verstöße, und die
            // übrigen (Hohlstunden, zu kurze Tage) werden zuerst minimiert.
            // FR-3 (516): Fand der Checkup FixUNrn keine Duldung, ist das
            // Fix-Relax-Modell gleich dem strengen – der Lauf entfällt, nach einem
            // Zeitlimit ebenso wie nach bewiesener Unlösbarkeit. Ausnahme: Der
            // Grundlauf rechnete noch mit Kappungen des schnellen Solvers (der
            // Fix-Relax-Lauf rechnet ohne sie).
            // --------------------------------------------------
            bool fixRelaxVerwendet = false;   // Grundplan stammt aus Fix-Relax
            bool fixRelaxVersucht = false;    // Fix-Relax-Lauf hat stattgefunden
            bool grundlaufOffen = false;      // ... nach Zeitlimit im Grundlauf (nicht bewiesen unlösbar)
            bool fixierungenVorhanden =
                slots.Any(s => s.FixUNrn != null && s.FixUNrn.Count > 0);

            // --------------------------------------------------
            // URSACHENSUCHE NACH GESCHEITERTEM FIX-RELAX
            //
            // Die Stufen-Diagnose (LöseModellMitFlags) kennt die Fix-Relax-
            // Duldungen nicht und kippt deshalb schon an Verstößen, die
            // Fix-Relax längst erlaubt. Stattdessen: Teilplan MIT Fix-Relax.
            // Er verplant möglichst viele Wochenstunden; was übrig bleibt, sind
            // die Unterrichte, ohne die der Plan lösbar wäre. Fixierte UNrn
            // fallen nur weg, wenn es gar nicht anders geht (Gewichtung in
            // Phase A von PlanenIntern).
            // --------------------------------------------------
            TeilplanUrsache RechneTeilplanUrsache(
                List<UnterrichtsBlock> teilBlöcke,
                Dictionary<string, LehrerStammdaten> stammdaten,
                Dictionary<string, int> freieTage,
                Dictionary<string, int> freieStunden,
                HashSet<string> spätFrühHart,
                int sekunden)
            {
                var erg = new TeilplanUrsache();
                PlanenIntern(
                    excelPfad, teilBlöcke, slots, fachraumLimit, freieTage,
                    zeile => { }, maxLösungen: 1, tauschKey: null,
                    bewiesenInfeasible: out _,
                    zeitlimitSekunden: sekunden,
                    nichtFreieTage: nichtFreieTage,
                    mindestAbstandBloecke: mindestAbstandBloecke,
                    gewichtFrüh: gewichtFrüh, gewichtSpät: gewichtSpät,
                    gewichtPäd: gewichtPäd, gewichtFrei: gewichtFrei,
                    strafeHohl: strafeHohl, strafeDoppelHohl: strafeDoppelHohl,
                    strafeDreifachHohl: strafeDreifachHohl, strafeStdFolge: strafeStdFolge,
                    strafeEinzel: strafeEinzel, strafeSpäteLk: strafeSpäteLk, grenzeSpäteLk: grenzeSpäteLk,
                    lehrerStammdaten: stammdaten,
                    grossePausen: grossePausen,
                    verbotSpäteDoppel: verbotSpäteDoppel,
                    hauptfachSpätAnteilProzent: hauptfachSpätAnteilProzent,
                    strafeHauptfachSpät: strafeHauptfachSpät,
                    verbotMinus2Lehrer: verbotMinus2Lehrer,
                    strafeMinus2Lehrer: strafeMinus2Lehrer,
                    lehrerFreiTageMinus2: lehrerFreiTageMinus2,
                    lehrerFreiTageMinus3: lehrerFreiTageMinus3,
                    extraFreieStunden: freieStunden,
                    freieStundenBereich: freieStundenBereich,
                    lehrerFreieStundenMinus2: lehrerFreieStundenMinus2,
                    lehrerFreieStundenMinus3: lehrerFreieStundenMinus3,
                    doppelSelberTagFaecher: doppelSelberTagFaecher,
                    strafeDoppelSelberTag: strafeDoppelSelberTag,
                    spätGrenzeFolgetag: spätGrenzeFolgetag,
                    frühGrenzeFolgetag: frühGrenzeFolgetag,
                    strafeSpätFrüh: strafeSpätFrüh,
                    schwelleStdTagVortag: schwelleStdTagVortag,
                    lehrerSpätFrühMinus2: lehrerSpätFrühMinus2,
                    lehrerSpätFrühMinus3: spätFrühHart,
                    abbruch: abbruch,
                    fixRelax: teilUrsacheFixRelax,
                    teilplanModus: true,
                    fixierteBehalten: teilplanFixierteBehalten,
                    teilplanUrsache: erg);
                return erg;
            }

            // Harte Vorgaben einer Lehrkraft aus dem Blatt StD, mit den
            // Spaltennamen des Blatts.
            List<string> HarteStdVorgaben(string lehrer)
            {
                var namen = new List<string>();
                if (lehrerStammdaten != null && lehrerStammdaten.TryGetValue(lehrer, out var sd) && sd != null)
                {
                    if (sd.HohlWocheHart) namen.Add("Hohlmax Woche hart");
                    if (sd.FolgeHart) namen.Add("Folge hart");
                    if (sd.StdTagHart) namen.Add("Std./Tag hart");
                    if (sd.DoppelHohlHart) namen.Add("DoppelHohl hart");
                    if (sd.DreifachHohlHart) namen.Add("DreifachHohl hart");
                    if (sd.VerbotBadUnits) namen.Add("Verbot Bad units");
                }
                if (extraFreieTage != null && extraFreieTage.ContainsKey(lehrer) &&
                    ((lehrerFreiTageMinus3 != null && lehrerFreiTageMinus3.Contains(lehrer)) ||
                     (verbotMinus2Lehrer && lehrerFreiTageMinus2 != null && lehrerFreiTageMinus2.Contains(lehrer))))
                    namen.Add("Freie Tage");
                if (extraFreieStunden.ContainsKey(lehrer) &&
                    (lehrerFreieStundenMinus3.Contains(lehrer) ||
                     (verbotMinus2Lehrer && lehrerFreieStundenMinus2.Contains(lehrer))))
                    namen.Add("Freie Stunden");
                if (lehrerSpätFrühMinus3.Contains(lehrer)) namen.Add("Gewicht Spät-Früh");
                return namen;
            }

            // Zusatz zum Gegenprobe-Hinweis: Liegen die nötigen Vorgaben in den
            // fünf StD-Spalten "... hart", hilft auch der PM-Schalter "Harte
            // StD-Regeln" = nein (schaltet sie für alle Lehrkräfte ab).
            // alleNötig = false: eine der Vorgaben genügt allein; true: alle zugleich.
            string ZusatzHarteStdRegeln(List<string> namen, bool alleNötig)
            {
                var fünf = new[] { "Hohlmax Woche hart", "Folge hart", "Std./Tag hart",
                                   "DoppelHohl hart", "DreifachHohl hart" };
                bool passt = namen.Count > 0 &&
                             (alleNötig ? namen.All(v => fünf.Contains(v)) : namen.Any(v => fünf.Contains(v)));
                return passt ? " (oder in PM „Harte StD-Regeln“ = nein für alle Lehrkräfte)" : "";
            }

            // Passt alles zusammen, wenn bei 'lehrer' die Vorgaben 'ohne' entfallen?
            // null = im Zeitlimit nicht entschieden.
            bool? LösbarOhneVorgaben(
                List<UnterrichtsBlock> teilBlöcke, string lehrer, List<string> ohne, int sekunden)
            {
                var stammdaten = lehrerStammdaten;
                if (lehrerStammdaten != null && lehrerStammdaten.TryGetValue(lehrer, out var sd) && sd != null)
                {
                    var kopie = sd.Kopie();
                    if (ohne.Contains("Hohlmax Woche hart")) kopie.HohlWocheHart = false;
                    if (ohne.Contains("Folge hart")) kopie.FolgeHart = false;
                    if (ohne.Contains("Std./Tag hart")) kopie.StdTagHart = false;
                    if (ohne.Contains("DoppelHohl hart")) kopie.DoppelHohlHart = false;
                    if (ohne.Contains("DreifachHohl hart")) kopie.DreifachHohlHart = false;
                    if (ohne.Contains("Verbot Bad units")) kopie.VerbotBadUnits = false;
                    stammdaten = new Dictionary<string, LehrerStammdaten>(lehrerStammdaten) { [lehrer] = kopie };
                }

                var freieTage = extraFreieTage;
                if (ohne.Contains("Freie Tage"))
                {
                    freieTage = new Dictionary<string, int>(extraFreieTage);
                    freieTage.Remove(lehrer);
                }
                var freieStunden = extraFreieStunden;
                if (ohne.Contains("Freie Stunden"))
                {
                    freieStunden = new Dictionary<string, int>(extraFreieStunden);
                    freieStunden.Remove(lehrer);
                }
                var spätFrühHart = lehrerSpätFrühMinus3;
                if (ohne.Contains("Gewicht Spät-Früh"))
                {
                    spätFrühHart = new HashSet<string>(lehrerSpätFrühMinus3);
                    spätFrühHart.Remove(lehrer);
                }

                var probe = RechneTeilplanUrsache(
                    teilBlöcke, stammdaten, freieTage, freieStunden, spätFrühHart, sekunden);
                // Mit „Fixierte Unterrichte nie weglassen“ kann auch die Probe
                // bewiesen unlösbar sein – dann hilft das Weglassen der Vorgaben nicht.
                if (!probe.Berechnet) return probe.FixierteUnvereinbar ? false : (bool?)null;
                if (probe.Weggelassen.Count == 0) return true;
                return probe.Optimal ? false : (bool?)null;
            }

            // Rückgabe true = Ursache benannt (oder Abbruch), keine weitere
            // Diagnose nötig; false = kein Ergebnis, Stufen-Diagnose übernimmt.
            bool SucheUrsacheMitTeilplan()
            {
                bool unterrichteBenannt = AnalysiereTeilplanUrsache(null);
                bool vorgabeGefunden = PrüfeVorgabenEinzeln();
                if (unterrichteBenannt || vorgabeGefunden || abbruch.IsCancellationRequested) return true;

                DiagLog(log, "  [Diagnose] Weiter mit der Stufen-Diagnose – sie rechnet ohne die Fix-Relax-Duldungen " +
                             "und kann deshalb auch Verstöße nennen, die Fix-Relax erlaubt.");
                return false;
            }

            // =====================================================
            // EINZELPRÜFUNG (US, 529–533): jede Vorgabe einzeln weglassen
            //
            // Gleiches Modell wie im echten Lauf (samt Fix-Relax), alle Unterrichte
            // müssen verplant werden. Reihenfolge: 1) jede Regel für alle,
            // 2) lehrkraftbezogene Regeln je Lehrkraft – nur, wo die Regel insgesamt
            // hilft oder das offen blieb, 3) hilft nichts allein: je Lehrkraft alle
            // ihre Vorgaben zugleich. Rückgabe true = mindestens ein Treffer.
            // =====================================================
            bool PrüfeVorgabenEinzeln()
            {
                if (abbruch.IsCancellationRequested) return false;
                int tProbe = Math.Clamp(zeitlimitSekunden / 4, 5, 60);
                var treffer = new List<string>();        // Zeilen der Zusammenfassung
                var offen = new List<string>();          // nicht entschiedene Proben

                void Zeile(string text) => DiagLog(log, "  [Diagnose] " + text);
                bool Lösbar(CpSolverStatus st) => st == CpSolverStatus.Optimal || st == CpSolverStatus.Feasible;

                try
                {
                    Zeile("=== Einzelprüfung: Welche Vorgabe macht den Plan lösbar, wenn man sie weglässt? ===");

                    // Unterrichte mit zu wenigen Slots passen nie, egal welche andere
                    // Vorgabe entfällt. Mit ihnen wäre jede Probe unlösbar.
                    var ohneSlots = new HashSet<int>(SlotPruefung
                        .Pruefe(blocks, slots, _klassenGruppen, verbotMinus2Lehrer)
                        .Where(e => e.ZuWenig).Select(e => e.Block.UNr));
                    var probenBlöcke = blocks.Where(bl => !ohneSlots.Contains(bl.UNr)).ToList();
                    if (ohneSlots.Count > 0)
                        Zeile($"Ohne {string.Join(", ", ohneSlots.OrderBy(u => u).Select(u => $"UNr {u}"))}: " +
                              "zu wenige mögliche Slots (siehe oben), passt nie in den Plan.");

                    CpSolverStatus Probe(string text, IEnumerable<ProbenRegel> ohne, IEnumerable<string>? nurLehrer = null)
                    {
                        var ep = new EinzelProbe(ohne, nurLehrer);
                        using (var schritt = new DiagnoseSchritt(null, reporter, "Einzelprüfung: " + text, tProbe))
                        {
                            PlanenIntern(
                                excelPfad, probenBlöcke, slots, fachraumLimit, extraFreieTage,
                                zeile => { }, maxLösungen: 1, tauschKey: null,
                                bewiesenInfeasible: out _,
                                zeitlimitSekunden: tProbe,
                                nichtFreieTage: nichtFreieTage,
                                strafeHohl: 0, strafeDoppelHohl: 0, strafeDreifachHohl: 0,
                                strafeStdFolge: 0, strafeEinzel: 0, strafeSpäteLk: 0,
                                lehrerStammdaten: lehrerStammdaten,
                                grossePausen: grossePausen,
                                verbotSpäteDoppel: verbotSpäteDoppel,
                                strafeHauptfachSpät: 0,
                                verbotMinus2Lehrer: verbotMinus2Lehrer,
                                strafeMinus2Lehrer: 0,
                                lehrerFreiTageMinus2: lehrerFreiTageMinus2,
                                lehrerFreiTageMinus3: lehrerFreiTageMinus3,
                                extraFreieStunden: extraFreieStunden,
                                freieStundenBereich: freieStundenBereich,
                                lehrerFreieStundenMinus2: lehrerFreieStundenMinus2,
                                lehrerFreieStundenMinus3: lehrerFreieStundenMinus3,
                                strafeDoppelSelberTag: 0,
                                spätGrenzeFolgetag: spätGrenzeFolgetag,
                                frühGrenzeFolgetag: frühGrenzeFolgetag,
                                strafeSpätFrüh: 0,
                                schwelleStdTagVortag: schwelleStdTagVortag,
                                lehrerSpätFrühMinus3: lehrerSpätFrühMinus3,
                                abbruch: abbruch,
                                fixRelax: teilUrsacheFixRelax,
                                einzelProbe: ep);

                            if (abbruch.IsCancellationRequested && !Lösbar(ep.Status) &&
                                ep.Status != CpSolverStatus.Infeasible)
                                return CpSolverStatus.Unknown;   // abgebrochen: keine Aussage, keine Zeile

                            Zeile($"  {(Lösbar(ep.Status) ? "✔" : ep.Status == CpSolverStatus.Infeasible ? "–" : "?")} {text}: " +
                                  (Lösbar(ep.Status) ? "LÖSBAR"
                                   : ep.Status == CpSolverStatus.Infeasible ? "weiterhin unlösbar"
                                   : ep.Status == CpSolverStatus.ModelInvalid ? "Fehler im Modell, keine Aussage"
                                   : $"in {tProbe}s nicht entschieden") +
                                  $" ({schritt.Sekunden:F1}s)");
                            if (!Lösbar(ep.Status) && ep.Status != CpSolverStatus.Infeasible) offen.Add(text);
                        }
                        return ep.Status;
                    }

                    // ---- Grundprobe: alle Vorgaben, alle Unterrichte ----
                    var grund = Probe("mit allen Vorgaben", Array.Empty<ProbenRegel>());
                    if (Lösbar(grund))
                    {
                        if (ohneSlots.Count == 0)
                        {
                            Zeile("Mit allen Vorgaben gibt es einen Plan – der Lauf hat ihn nur nicht rechtzeitig gefunden. " +
                                  "Bitte „Zeitlimit Sekunden“ (Tabelle PM) erhöhen.");
                            return false;
                        }
                        UrsacheGefunden = true;
                        string nur = $"Einzelprüfung: Ohne {string.Join(", ", ohneSlots.OrderBy(u => u).Select(u => $"UNr {u}"))} " +
                                     "ist der Plan mit allen Vorgaben lösbar – es liegt nur an deren Slots.";
                        Zeile(nur);
                        ursacheZeilen.Add(nur);
                        return true;
                    }
                    offen.Clear();   // die Grundprobe ist kein Stellhebel

                    // ---- Wer hat welche Vorgabe? ----
                    var lehrerAlle = probenBlöcke.SelectMany(bl => bl.Teile).Select(t => t.Lehrer)
                        .Where(l => !string.IsNullOrWhiteSpace(l)).Distinct().ToList();
                    var spielraumJe = new Dictionary<string, int>();
                    foreach (var l in SlotPruefung.PruefeLehrer(probenBlöcke, slots, verbotMinus2Lehrer, _klassenGruppen,
                                 HarteFreieTage(extraFreieTage, lehrerFreiTageMinus3, lehrerFreiTageMinus2, verbotMinus2Lehrer),
                                 alle: true))
                        spielraumJe[l.Lehrer] = l.Spielraum;
                    // Wenig Spielraum zuerst: Dort liegt die Ursache am ehesten, und
                    // nach „Abbrechen“ sind die wichtigen Lehrkräfte schon geprüft.
                    lehrerAlle = lehrerAlle
                        .OrderBy(l => spielraumJe.TryGetValue(l, out int sp) ? sp : int.MaxValue)
                        .ThenBy(l => l, StringComparer.Ordinal).ToList();

                    bool HatVorgabe(ProbenRegel regel, string lehrer)
                    {
                        LehrerStammdaten? sd = null;
                        lehrerStammdaten?.TryGetValue(lehrer, out sd);
                        switch (regel)
                        {
                            case ProbenRegel.LehrerSperren:
                                return slots.Any(z => z.LehrerWunsch.TryGetValue(lehrer, out int lw) &&
                                                      (lw == -3 || (verbotMinus2Lehrer && lw == -2)));
                            case ProbenRegel.FreieTage:    return HarteStdVorgaben(lehrer).Contains("Freie Tage");
                            case ProbenRegel.FreieStunden: return HarteStdVorgaben(lehrer).Contains("Freie Stunden");
                            case ProbenRegel.SpätFrüh:     return HarteStdVorgaben(lehrer).Contains("Gewicht Spät-Früh");
                            case ProbenRegel.HohlWoche:    return sd?.HohlWocheHart ?? false;
                            case ProbenRegel.Folge:        return sd?.FolgeHart ?? false;
                            case ProbenRegel.StdTag:       return sd?.StdTagHart ?? false;
                            case ProbenRegel.DoppelHohl:   return sd?.DoppelHohlHart ?? false;
                            case ProbenRegel.DreifachHohl: return sd?.DreifachHohlHart ?? false;
                            case ProbenRegel.BadUnits:     return sd?.VerbotBadUnits ?? false;
                            default: return false;
                        }
                    }

                    // ---- 1) Allgemeine Regeln ----
                    var allgemein = new List<(ProbenRegel regel, string name, string wo, bool aktiv)>
                    {
                        (ProbenRegel.SpäteDoppel, "Verbot später Doppelstunden", "Tabelle PM", verbotSpäteDoppel),
                        (ProbenRegel.Bereitschaft, "Mindestzahl Bereitschaften in der 1. Stunde",
                            "Tabelle PM, „Bereitschaften 1. Stunde“ bzw. „… hart“",
                            BereitschaftImLauf.Aktiv && BereitschaftImLauf.Hart),
                        (ProbenRegel.VberHöchstzahl, "Höchstzahl Vber in der 1. Stunde je Lehrkraft", "Tabelle PM",
                            BereitschaftImLauf.Aktiv && BereitschaftImLauf.HöchstzahlVber.HasValue),
                        (ProbenRegel.VberErsteStunde, "Vber in der 1. Stunde nur mit Unterricht in der 2. Stunde",
                            "feste Regel", VberErsteStundeGilt(blocks, slots)),
                        (ProbenRegel.GrossePausen, "Große Pausen (keine Doppelstunde über die Pause)",
                            "Tabelle PM; Ausnahme je Unterricht: Spalte (E) in der UV", grossePausen != null && grossePausen.Count > 0),
                        (ProbenRegel.Doppelstunden, "Doppelstunden-Vorgaben", "Spalte „Dopp.Std.“ in der UV", true),
                        (ProbenRegel.Fachraum, "Fachraum-Limits", "Blatt FGR", fachraumLimit != null && fachraumLimit.Count > 0),
                        (ProbenRegel.KlassenSperren, "Klassensperren", "Blatt ZWK (-3)",
                            slots.Any(z => z.KlassenWunsch.Values.Any(w => w == -3))),
                        (ProbenRegel.FachProKlasseTag, "Fach pro Klasse und Tag (1 Stunde oder 1 Doppelstunde)",
                            "feste Regel; Ausnahme: PM „Fächer beliebig oft am Tag“", true),
                        (ProbenRegel.Tagesregel, "Tagesregel (höchstens 1 bzw. 2 Stunden je Unterricht und Tag)",
                            "feste Regel; Ausnahme: PM „Fächer beliebig oft am Tag“", true),
                        (ProbenRegel.DreiInFolge, "Keine 3 Stunden in Folge",
                            "feste Regel; Ausnahme: PM „Fächer beliebig oft am Tag“", true),
                    };
                    var stdRegeln = new[] { ProbenRegel.HohlWoche, ProbenRegel.Folge, ProbenRegel.StdTag,
                                            ProbenRegel.DoppelHohl, ProbenRegel.DreifachHohl };
                    var spalte = new Dictionary<ProbenRegel, string>
                    {
                        [ProbenRegel.HohlWoche] = "Hohlmax Woche hart", [ProbenRegel.Folge] = "Folge hart",
                        [ProbenRegel.StdTag] = "Std./Tag hart", [ProbenRegel.DoppelHohl] = "DoppelHohl hart",
                        [ProbenRegel.DreifachHohl] = "DreifachHohl hart"
                    };
                    var jeLehrkraft = new List<(string name, string wo, ProbenRegel[] regeln)>
                    {
                        ("Freie Tage", "Blatt StD, „Freie Tage“", new[] { ProbenRegel.FreieTage }),
                        ("Freie Stunden (Band)", "Blatt StD, „Freie Stunden“", new[] { ProbenRegel.FreieStunden }),
                        ("Harte StD-Regeln", "Blatt StD, Spalten „… hart“", stdRegeln),
                        ("Lehrersperren", "Blatt ZWL", new[] { ProbenRegel.LehrerSperren }),
                        ("Verbot Bad units", "Blatt StD, „Verbot Bad units“", new[] { ProbenRegel.BadUnits }),
                        ("Spät-Früh", "Blatt StD, „Gewicht Spät-Früh“ (-3)", new[] { ProbenRegel.SpätFrüh }),
                    };
                    var gruppen = jeLehrkraft
                        .Select(g => (g.name, g.wo, g.regeln,
                                      lehrer: lehrerAlle.Where(l => g.regeln.Any(r => HatVorgabe(r, l))).ToList()))
                        .Where(g => g.lehrer.Count > 0)
                        .ToList();

                    var zwuUNrn = probenBlöcke
                        .Where(bl => slots.Any(z => ZeitwunschUnterricht.Gesperrt(z, bl, verbotMinus2Lehrer)))
                        .Select(bl => bl.UNr).OrderBy(u => u).ToList();

                    int anzahlAllgemein = allgemein.Count(a => a.aktiv) + (zwuUNrn.Count > 0 ? 1 : 0);
                    Zeile($"{anzahlAllgemein + gruppen.Count} Regeln einzeln weglassen, je höchstens {tProbe}s " +
                          "(ein Viertel des Zeitlimits aus PM, 5 bis 60 s). „Abbrechen“ behält die bisherigen Ergebnisse.");

                    foreach (var a in allgemein.Where(a => a.aktiv))
                    {
                        if (abbruch.IsCancellationRequested) break;
                        if (Lösbar(Probe($"ohne {a.name}", new[] { a.regel })))
                            treffer.Add($"• {a.name} – {a.wo}");
                    }

                    // Sperren je Unterricht (Blatt ZWU): erst alle zusammen, dann je UNr.
                    if (zwuUNrn.Count > 0 && !abbruch.IsCancellationRequested &&
                        Lösbar(Probe("ohne Sperren je Unterricht " +
                                     (zwuUNrn.Count == 1 ? $"bei {UNrName(zwuUNrn[0])}" : $"bei allen {zwuUNrn.Count} UNrn"),
                                     new[] { ProbenRegel.UnterrichtSperren })))
                    {
                        const int maxZwuProben = 15;
                        var allein = new List<string>();
                        bool alleEntschieden = zwuUNrn.Count <= maxZwuProben;
                        if (zwuUNrn.Count == 1)
                            allein.Add(UNrName(zwuUNrn[0]));
                        else
                            foreach (int unr in zwuUNrn.Take(maxZwuProben))
                            {
                                if (abbruch.IsCancellationRequested) { alleEntschieden = false; break; }
                                var st = Probe($"{UNrName(unr)} ohne eigene Sperren",
                                               new[] { ProbenRegel.UnterrichtSperren }, new[] { UNrName(unr) });
                                if (Lösbar(st)) allein.Add(UNrName(unr));
                                else if (st != CpSolverStatus.Infeasible) alleEntschieden = false;
                            }
                        treffer.Add(allein.Count > 0
                            ? $"• Sperren je Unterricht bei {string.Join(" oder bei ", allein)} – Blatt ZWU"
                            : "• Sperren je Unterricht bei mehreren UNrn zugleich – Blatt ZWU" +
                              (alleEntschieden ? " (eine einzelne genügt nicht)" : " (einzelne UNrn nicht alle entschieden)"));
                    }

                    var gruppenStatus = new List<(int nr, CpSolverStatus status)>();
                    for (int g = 0; g < gruppen.Count && !abbruch.IsCancellationRequested; g++)
                    {
                        string wer = gruppen[g].lehrer.Count == 1
                            ? $"bei {gruppen[g].lehrer[0]}" : $"bei allen {gruppen[g].lehrer.Count} Lehrkräften";
                        gruppenStatus.Add((g, Probe($"ohne {gruppen[g].name} {wer}", gruppen[g].regeln)));
                    }

                    // ---- 2) Je Lehrkraft: zuerst, wo die Regel insgesamt hilft ----
                    var zuPrüfen = gruppenStatus
                        .Where(z => z.status != CpSolverStatus.Infeasible)
                        .OrderBy(z => Lösbar(z.status) ? 0 : 1)
                        .ToList();
                    int anzahlLehrerProben = zuPrüfen.Sum(z => gruppen[z.nr].lehrer.Count > 1 ? gruppen[z.nr].lehrer.Count : 0);
                    if (anzahlLehrerProben > 0 && !abbruch.IsCancellationRequested)
                        Zeile($"{anzahlLehrerProben} Proben je Lehrkraft (Lehrkräfte mit wenig Spielraum zuerst). Regeln, die " +
                              "auch für alle zusammen nicht helfen, können bei keiner einzelnen Lehrkraft der Grund sein.");

                    foreach (var (nr, status) in zuPrüfen)
                    {
                        if (abbruch.IsCancellationRequested) break;
                        var g = gruppen[nr];
                        var gefunden = new List<string>();
                        bool alleEntschieden = true;

                        foreach (var lehrer in g.lehrer)
                        {
                            if (abbruch.IsCancellationRequested) { alleEntschieden = false; break; }
                            // Bei nur einer Lehrkraft war das schon die Probe für alle.
                            var st = g.lehrer.Count == 1 ? status
                                : Probe($"{lehrer} ohne {g.name}", g.regeln, new[] { lehrer });
                            if (st == CpSolverStatus.Infeasible) continue;
                            if (!Lösbar(st)) { alleEntschieden = false; continue; }

                            var eigene = g.regeln.Where(r => HatVorgabe(r, lehrer)).ToList();
                            if (g.regeln.Length == 1) { gefunden.Add(lehrer); continue; }

                            // Harte StD-Regeln: Welche Spalte genügt allein?
                            if (eigene.Count == 1) { gefunden.Add($"{lehrer} („{spalte[eigene[0]]}“)"); continue; }
                            var spalten = new List<string>();
                            foreach (var r in eigene)
                            {
                                if (abbruch.IsCancellationRequested) break;
                                if (Lösbar(Probe($"{lehrer} ohne „{spalte[r]}“", new[] { r }, new[] { lehrer })))
                                    spalten.Add($"„{spalte[r]}“");
                            }
                            gefunden.Add(spalten.Count > 0
                                ? $"{lehrer} ({string.Join(" oder ", spalten)})"
                                : $"{lehrer} (mehrere zugleich: {string.Join(", ", eigene.Select(r => $"„{spalte[r]}“"))})");
                        }

                        if (gefunden.Count > 0)
                            treffer.Add($"• {g.name} bei {string.Join(" oder bei ", gefunden)} – {g.wo}");
                        else if (Lösbar(status))
                            treffer.Add($"• {g.name} bei mehreren Lehrkräften zugleich – {g.wo}" +
                                        (alleEntschieden ? " (eine einzelne genügt nicht)" : " (einzelne Lehrkräfte nicht alle entschieden)"));
                    }

                    // ---- 3) Nichts hilft allein: je Lehrkraft alle Vorgaben zugleich ----
                    if (treffer.Count == 0 && !abbruch.IsCancellationRequested)
                    {
                        var mehrfach = lehrerAlle.Where(l => gruppen.Count(g => g.lehrer.Contains(l)) >= 2).ToList();
                        var alleRegeln = gruppen.SelectMany(g => g.regeln).Distinct().ToList();
                        if (mehrfach.Count > 0)
                        {
                            Zeile("Keine Vorgabe hilft allein. Jetzt je Lehrkraft alle ihre Vorgaben zugleich " +
                                  "(freie Tage, StD-Regeln, Sperren …).");
                            var zusammen = Probe($"ohne alle Vorgaben bei allen {mehrfach.Count} Lehrkräften mit mehreren Vorgaben",
                                                 alleRegeln, mehrfach);
                            if (zusammen != CpSolverStatus.Infeasible)
                            {
                                var gefunden = new List<string>();
                                foreach (var lehrer in mehrfach)
                                {
                                    if (abbruch.IsCancellationRequested) break;
                                    var st = mehrfach.Count == 1 ? zusammen
                                        : Probe($"{lehrer} ohne alle eigenen Vorgaben", alleRegeln, new[] { lehrer });
                                    if (Lösbar(st))
                                        gefunden.Add($"{lehrer} ({string.Join(" + ", gruppen.Where(g => g.lehrer.Contains(lehrer)).Select(g => g.name))})");
                                }
                                if (gefunden.Count > 0)
                                    treffer.Add($"• mehrere Vorgaben zugleich bei {string.Join(" oder bei ", gefunden)}");
                                else if (Lösbar(zusammen))
                                    treffer.Add("• mehrere Vorgaben bei mehreren Lehrkräften zugleich (Blätter StD und ZWL)");
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Zeile($"Einzelprüfung mit Fehler beendet: {ex.Message}");
                }

                // ---- Zusammenfassung (auch nach Abbruch oder Fehler) ----
                if (abbruch.IsCancellationRequested) Zeile("Einzelprüfung abgebrochen – es zählen die Proben bis hier.");
                if (treffer.Count > 0)
                {
                    UrsacheGefunden = true;
                    string kopf = "❗ Einzelprüfung: Der Plan wird lösbar, sobald EINE dieser Vorgaben entfällt:";
                    Zeile(kopf);
                    ursacheZeilen.Add(kopf);
                    foreach (var t in treffer) { Zeile("  " + t); ursacheZeilen.Add("  " + t); }
                }
                else if (!abbruch.IsCancellationRequested)
                {
                    string keine = offen.Count == 0
                        ? "Einzelprüfung: Keine Vorgabe genügt allein. Mehrere Vorgaben (auch Fixierungen) wirken zusammen."
                        : "Einzelprüfung: Keine Vorgabe gefunden, die allein genügt.";
                    Zeile(keine);
                    if (UrsacheGefunden) ursacheZeilen.Add(keine);
                }
                if (offen.Count > 0)
                    Zeile($"{offen.Count} Probe(n) in {tProbe}s nicht entschieden (Zeilen mit „?“). Genauer mit höherem " +
                          "„Zeitlimit Sekunden“ (Tabelle PM).");
                reporter?.SetzePhase("Ursachensuche beendet — Ergebnis im Meldefenster.");
                return treffer.Count > 0;
            }

            // vorgabe == null: den Teilplan hier rechnen (nach gescheitertem
            // Fix-Relax). vorgabe != null: Ergebnis eines schon gerechneten
            // Teilplans (Button 10, Teilplan) – er wird nicht noch einmal gerechnet,
            // die Meldung nennt genau die dort offenen UNrn.
            bool AnalysiereTeilplanUrsache(TeilplanUrsache vorgabe)
            {
                void Melde(string text)
                {
                    DiagLog(log, "  [Diagnose] " + text);
                    ursacheZeilen.Add(text);
                }

                int tTeil = Math.Clamp(zeitlimitSekunden, 10, 120);
                int tProbe = Math.Clamp(zeitlimitSekunden / 2, 5, 20);
                const int maxProbeUNrn = 5;
                const int maxNachbarn = 5;       // Lehrkräfte derselben Klassen je UNr
                const int maxAlternativen = 3;   // Unterrichte, die statt dessen offen bleiben könnten
                const double maxProbeSekunden = 180;

                // Gegenprobe einer Lehrkraft: Passt alles zusammen, wenn ihre harten
                // StD-Vorgaben entfallen? true = ja (gemeldet), false = nein bzw.
                // keine harten Vorgaben, null = nicht entschieden (Zeit, Abbruch).
                bool? ProbeLehrkraft(int probeUNr, List<UnterrichtsBlock> probeBlöcke, string lehrer,
                                     string zusatz, System.Diagnostics.Stopwatch probeUhr)
                {
                    if (abbruch.IsCancellationRequested || probeUhr.Elapsed.TotalSeconds > maxProbeSekunden)
                        return null;
                    var vorgaben = HarteStdVorgaben(lehrer);
                    if (vorgaben.Count == 0) return false;

                    bool? ohneAlle;
                    using (new DiagnoseSchritt(null, reporter,
                               $"Gegenprobe UNr {probeUNr}: ohne harte StD-Vorgaben von {lehrer}", tProbe))
                        ohneAlle = LösbarOhneVorgaben(probeBlöcke, lehrer, vorgaben, tProbe);
                    if (ohneAlle != true) return ohneAlle;

                    // Welche Vorgabe genügt für sich allein?
                    var einzeln = new List<string>();
                    if (vorgaben.Count == 1)
                        einzeln.Add(vorgaben[0]);
                    else
                        foreach (var vorgabe1 in vorgaben)
                        {
                            if (abbruch.IsCancellationRequested || probeUhr.Elapsed.TotalSeconds > maxProbeSekunden) break;
                            using (new DiagnoseSchritt(null, reporter,
                                       $"Gegenprobe UNr {probeUNr}: {lehrer} ohne „{vorgabe1}“", tProbe))
                                if (LösbarOhneVorgaben(probeBlöcke, lehrer, new List<string> { vorgabe1 }, tProbe) == true)
                                    einzeln.Add(vorgabe1);
                        }

                    Melde(einzeln.Count > 0
                        ? $"   → verplanbar, wenn bei {lehrer}{zusatz} im Blatt StD „{string.Join("“ oder „", einzeln)}“ entfällt" +
                          ZusatzHarteStdRegeln(einzeln, alleNötig: false) + "."
                        : $"   → verplanbar, wenn bei {lehrer}{zusatz} im Blatt StD mehrere harte Vorgaben zugleich entfallen " +
                          $"({string.Join(", ", vorgaben)})" + ZusatzHarteStdRegeln(vorgaben, alleNötig: true) + ".");
                    return true;
                }

                // Lehrkräfte der übrigen Unterrichte in denselben Klassen (ohne die
                // eigenen der UNr), nur mit harten StD-Vorgaben, kleinster Spielraum
                // zuerst. Liefert je Lehrkraft die gemeinsamen Klassen.
                List<(string lehrer, string klassen)> NachbarLehrkräfte(
                    UnterrichtsBlock nBlock, List<UnterrichtsBlock> nBlöcke, ICollection<string> eigene,
                    Dictionary<string, int> spielraum)
                {
                    var atome = new HashSet<string>(_klassenGruppen.AtomeDesBlocks(nBlock));
                    var klassenJeLehrer = new Dictionary<string, SortedSet<string>>();
                    foreach (var bl in nBlöcke)
                    {
                        if (bl.UNr == nBlock.UNr) continue;
                        var gemeinsam = _klassenGruppen.AtomeDesBlocks(bl).Where(atome.Contains).ToList();
                        if (gemeinsam.Count == 0) continue;
                        foreach (var t in bl.Teile)
                        {
                            if (string.IsNullOrWhiteSpace(t.Lehrer) || eigene.Contains(t.Lehrer)) continue;
                            if (!klassenJeLehrer.TryGetValue(t.Lehrer, out var menge))
                                klassenJeLehrer[t.Lehrer] = menge = new SortedSet<string>(StringComparer.Ordinal);
                            foreach (var a in gemeinsam) menge.Add(a);
                        }
                    }
                    return klassenJeLehrer
                        .Where(kv => HarteStdVorgaben(kv.Key).Count > 0)
                        .OrderBy(kv => spielraum.TryGetValue(kv.Key, out int sp) ? sp : int.MaxValue)
                        .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                        .Take(maxNachbarn)
                        .Select(kv => (kv.Key, string.Join(", ", kv.Value)))
                        .ToList();
                }

                // Gleich gut: Kann statt der offenen UNr auch ein nicht fixierter
                // Unterricht der gefundenen Lehrkraft in denselben Klassen offen
                // bleiben? Bei bewiesenem Optimum nur gleich viele Wochenstunden,
                // sonst höchstens so viele.
                void MeldeAlternativen(UnterrichtsBlock aBlock, List<UnterrichtsBlock> aBlöcke, string lehrer,
                                       bool nurGleichViele, System.Diagnostics.Stopwatch aUhr)
                {
                    var atome = new HashSet<string>(_klassenGruppen.AtomeDesBlocks(aBlock));
                    var kandidaten = aBlöcke
                        .Where(bl => bl.UNr != aBlock.UNr &&
                                     bl.Teile.Any(t => t.Lehrer == lehrer) &&
                                     (nurGleichViele ? bl.Wst == aBlock.Wst : bl.Wst <= aBlock.Wst) &&
                                     _klassenGruppen.AtomeDesBlocks(bl).Any(atome.Contains) &&
                                     !slots.Any(s => s.FixUNrn != null && s.FixUNrn.Contains(bl.UNr)))
                        .OrderByDescending(bl => bl.Wst).ThenBy(bl => bl.UNr)
                        .Take(maxAlternativen)
                        .ToList();
                    var geht = new List<string>();
                    foreach (var kand in kandidaten)
                    {
                        if (abbruch.IsCancellationRequested || aUhr.Elapsed.TotalSeconds > maxProbeSekunden) break;
                        var ohneKand = aBlöcke.Where(bl => bl.UNr != kand.UNr).ToList();
                        TeilplanUrsache probe;
                        using (new DiagnoseSchritt(null, reporter,
                                   $"Gegenprobe: UNr {aBlock.UNr} verplant, dafür UNr {kand.UNr} offen", tProbe))
                            probe = RechneTeilplanUrsache(ohneKand, lehrerStammdaten, extraFreieTage,
                                                          extraFreieStunden, lehrerSpätFrühMinus3, tProbe);
                        if (probe.Berechnet && probe.Weggelassen.Count == 0)
                            geht.Add(SlotPruefung.Bezeichnung(kand));
                    }
                    if (geht.Count > 0)
                        Melde($"   → Gleich gut: Statt UNr {aBlock.UNr} kann auch {string.Join(" oder ", geht)} " +
                              $"offen bleiben – dann passt UNr {aBlock.UNr}.");
                }

                DiagLog(log, vorgabe == null
                    ? "  [Diagnose] === Ursachensuche mit Fix-Relax: Welche Unterrichte passen nicht in den Plan? ==="
                    : "  [Diagnose] === Ursachensuche: Warum bleiben diese Unterrichte im Teilplan offen? ===");
                try
                {
                    TeilplanUrsache basis = vorgabe;
                    if (basis == null)
                    {
                        using (new DiagnoseSchritt(log, reporter,
                                   "Teilplan: möglichst viele Unterrichte verplanen", tTeil))
                            basis = RechneTeilplanUrsache(blocks, lehrerStammdaten, extraFreieTage,
                                                          extraFreieStunden, lehrerSpätFrühMinus3, tTeil);
                    }
                    else
                        reporter?.SetzePhase("Ursachensuche – offene Unterrichte des Teilplans");

                    if (abbruch.IsCancellationRequested)
                    {
                        DiagLog(log, "  [Diagnose] Ursachensuche abgebrochen.");
                        return true;
                    }
                    if (basis.FixierteUnvereinbar)
                    {
                        DiagLog(log, "  [Diagnose] Schon die fixierten Unterrichte passen nicht zusammen in den Plan (bewiesen; " +
                                     "„Fixierte Unterrichte nie weglassen“ ist gesetzt). Welche Fixierungen sich " +
                                     "widersprechen, zeigt danach die FixUNr-Ursachensuche.");
                        return false;
                    }
                    if (!basis.Berechnet || basis.Weggelassen.Count == 0)
                    {
                        DiagLog(log, "  [Diagnose] Der Teilplan brachte kein Ergebnis.");
                        return false;
                    }

                    UrsacheGefunden = true;
                    var weggelassen = new HashSet<int>(basis.Weggelassen);
                    int anzahlUNrn = blocks.Select(bl => bl.UNr).Distinct().Count();

                    Melde($"❗ Lösbar ohne: {string.Join(", ", basis.Weggelassen.Select(u => $"UNr {u}"))} – " +
                          $"die übrigen {anzahlUNrn - weggelassen.Count} UNrn passen zusammen.");
                    int tGerechnet = vorgabe == null ? tTeil : zeitlimitSekunden;
                    Melde(basis.Optimal
                        ? "   Mit weniger weggelassenen Stunden geht es nicht; andere gleich große Auswahlen sind möglich."
                        : $"   Zeitlimit ({tGerechnet}s) erreicht: Vielleicht müssten weniger UNrn weg. Genauer mit höherem Zeitlimit (Tabelle PM).");

                    var slotErgebnisse = SlotPruefung
                        .Pruefe(blocks, slots, _klassenGruppen, verbotMinus2Lehrer)
                        .Where(e => weggelassen.Contains(e.Block.UNr))
                        .GroupBy(e => e.Block.UNr)
                        .ToDictionary(g => g.Key, g => g.First());

                    // Spielraum je Lehrkraft (mögliche Slots minus offene Stunden) und
                    // Klassen ohne Spielraum – Grundlage für Engpass, Reihenfolge der
                    // Nachbar-Lehrkräfte und Hinweise.
                    var harteFreieTageDiag = HarteFreieTage(extraFreieTage, lehrerFreiTageMinus3,
                                                            lehrerFreiTageMinus2, verbotMinus2Lehrer);
                    var alleLehrer = SlotPruefung.PruefeLehrer(blocks, slots, verbotMinus2Lehrer,
                        _klassenGruppen, harteFreieTageDiag, alle: true);
                    var engeLehrer = alleLehrer.Where(l => l.ZuWenig).ToList();
                    var spielraum = alleLehrer.ToDictionary(l => l.Lehrer, l => l.Spielraum);
                    var engeKlassen = SlotPruefung.PruefeKlassen(blocks, slots, _klassenGruppen, verbotMinus2Lehrer);

                    var uhr = System.Diagnostics.Stopwatch.StartNew();
                    int geprobt = 0;
                    foreach (int unr in basis.Weggelassen)
                    {
                        if (abbruch.IsCancellationRequested) break;
                        var block = blocks.First(bl => bl.UNr == unr);
                        string name = SlotPruefung.Bezeichnung(block);

                        if (!slotErgebnisse.TryGetValue(unr, out var slotErg))
                        {
                            Melde($"• {name}: vollständig fixiert – schon die Fixierung passt nicht zum übrigen Plan.");
                            continue;
                        }

                        if (slotErg.ZuWenigLautZwkUndZwu) ursacheLautZwk = true;
                        if (slotErg.ZuWenig)
                        {
                            Melde($"• {name}: {SlotPruefung.Anzahltext(slotErg)}.");
                            foreach (var grund in SlotPruefung.Gründe(slotErg)) Melde("   " + grund);
                            string zwlAllein = SlotPruefung.ZwlHinweis(slotErg);
                            if (zwlAllein.Length > 0) Melde("   " + zwlAllein);
                            continue;
                        }

                        Melde(slotErg.ErlaubteSlots.Count <= 8
                            ? $"• {name}: möglich nur {SlotPruefung.SlotListe(slotErg.ErlaubteSlots, slots)}."
                            : $"• {name}: {SlotPruefung.Anzahltext(slotErg)}, aber keiner passt zum übrigen Plan.");
                        string zwlHinweis = SlotPruefung.ZwlHinweis(slotErg);
                        if (slotErg.Knapp && zwlHinweis.Length > 0) Melde("   " + zwlHinweis);

                        // Hat eine der Lehrkräfte bzw. eine der Klassen insgesamt zu
                        // wenige Slots, steht der Grund fest – keine Gegenprobe nötig.
                        var enge = engeLehrer.Where(l => l.UNrn.Contains(unr)).ToList();
                        var atomeBlock = new HashSet<string>(_klassenGruppen.AtomeDesBlocks(block));
                        var engeK = engeKlassen.Where(k => k.ZuWenig && atomeBlock.Contains(k.Klasse)).ToList();
                        if (enge.Count > 0 || engeK.Count > 0)
                        {
                            foreach (var l in enge)
                                Melde($"   → Engpass {SlotPruefung.Lehrertext(l, slots)}.");
                            foreach (var k in engeK)
                                Melde($"   → Engpass {SlotPruefung.Klassentext(k)}.");
                            continue;
                        }

                        // Klassen ohne Spielraum: Jede Stunde dort ist schon verplant
                        // (offene Stunden = mögliche Slots).
                        var ohneSpielraum = engeKlassen
                            .Where(k => !k.ZuWenig && atomeBlock.Contains(k.Klasse))
                            .Select(k => k.Klasse)
                            .ToList();
                        if (ohneSpielraum.Count > 0)
                            Melde($"   Kein Spielraum in {string.Join(", ", ohneSpielraum)}: dort sind genau so viele " +
                                  "Stunden offen, wie Slots möglich sind.");

                        // Gegenprobe: an welcher Lehrkraft (Blatt StD) liegt es?
                        // Die anderen weggelassenen UNrn bleiben dabei draußen.
                        if (geprobt >= maxProbeUNrn || uhr.Elapsed.TotalSeconds > maxProbeSekunden)
                        {
                            Melde("   (Gegenprobe je Lehrkraft ausgelassen – zu viele Unterrichte bzw. Zeitgrenze.)");
                            continue;
                        }
                        geprobt++;
                        var teilBlöcke = blocks
                            .Where(bl => bl.UNr == unr || !weggelassen.Contains(bl.UNr))
                            .ToList();

                        bool lehrkraftGefunden = false, vollständig = true;
                        var eigene = block.Teile.Select(t => t.Lehrer)
                            .Where(l => !string.IsNullOrWhiteSpace(l)).Distinct().ToList();
                        foreach (var lehrer in eigene)
                        {
                            var probe = ProbeLehrkraft(unr, teilBlöcke, lehrer, "", uhr);
                            if (probe == null) vollständig = false;
                            else if (probe == true) lehrkraftGefunden = true;
                        }

                        // Liegt es nicht an den eigenen Lehrkräften: dieselbe Probe für
                        // Lehrkräfte, die in denselben Klassen unterrichten. Sie können
                        // den Unterricht verdrängen, ohne ihn selbst zu geben.
                        int nachbarnGeprüft = 0;
                        string nachbarGefunden = null;
                        if (!lehrkraftGefunden && !abbruch.IsCancellationRequested)
                        {
                            foreach (var (lehrer, klassen) in NachbarLehrkräfte(block, teilBlöcke, eigene, spielraum))
                            {
                                var probe = ProbeLehrkraft(unr, teilBlöcke, lehrer, $" (unterrichtet auch {klassen})", uhr);
                                if (probe == null) { vollständig = false; continue; }
                                nachbarnGeprüft++;
                                if (probe != true) continue;
                                lehrkraftGefunden = true;
                                if (nachbarGefunden == null)
                                {
                                    nachbarGefunden = lehrer;
                                    var lErg = alleLehrer.FirstOrDefault(l => l.Lehrer == lehrer);
                                    if (lErg != null && (lErg.Knapp || lErg.ZuWenig))
                                        Melde($"     Kein Spielraum bei {SlotPruefung.Lehrertext(lErg, slots)}.");
                                }
                            }
                            if (nachbarGefunden != null)
                                MeldeAlternativen(block, teilBlöcke, nachbarGefunden, basis.Optimal, uhr);
                        }

                        if (!lehrkraftGefunden)
                            Melde(vollständig
                                ? "   → An den harten StD-Vorgaben einer einzelnen Lehrkraft liegt es nicht" +
                                  (nachbarnGeprüft > 0
                                      ? $" (geprüft: die eigenen Lehrkräfte und {nachbarnGeprüft} weitere derselben Klassen)"
                                      : "") +
                                  " – Sperren (ZWL/ZWK/ZWU), Fixierungen oder mehrere Vorgaben wirken zusammen."
                                : "   → Gegenprobe je Lehrkraft nicht vollständig (Abbruch bzw. Zeitlimit).");
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    DiagLog(log, $"  [Diagnose] Ursachensuche mit Teilplan fehlgeschlagen: {ex.Message}");
                    return UrsacheGefunden;
                }
                finally
                {
                    reporter?.SetzePhase(abbruch.IsCancellationRequested
                        ? "Ursachensuche abgebrochen."
                        : "Ursachensuche beendet — Ergebnis im Meldefenster.");
                }
            }

            bool kappungenImGrundlauf = _schnell != null && _schnell.HatCaps && !_schnellCapsAus;
            if (fixRelaxOhneWirkung && !kappungenImGrundlauf && ohneLösungen.Count == 0
                && !abbruch.IsCancellationRequested)
            {
                grundlaufOffen = !phase1Infeasible;
                if (grundlaufOffen)
                {
                    FixRelaxÜbersprungenZeitlimit = true;
                    log("Fix-Relax übersprungen: Der Grundlauf ist ins Zeitlimit gelaufen, ohne einen Plan zu finden; ob der " +
                        "Plan lösbar ist, bleibt offen. Der Checkup FixUNrn fand keine Duldungen – ein Lauf mit toleranten " +
                        "Fixierungen rechnete dasselbe. Bitte „Zeitlimit Sekunden“ (Tabelle PM) erhöhen.");
                }
                else
                    log("Fix-Relax übersprungen: Der Grundlauf ist bewiesen unlösbar, und der Checkup FixUNrn fand keine " +
                        "Duldungen – mit toleranten Fixierungen wäre der Plan genauso unlösbar. Die Fixierungen verletzen " +
                        "selbst keine Regel, können aber zusammen mit den übrigen Vorgaben zu eng sein. " +
                        (UrsacheGefunden ? "Ursache: siehe oben („Lösbar ohne …“ bzw. „Einzelprüfung“)."
                                         : "Weiter mit der Diagnose."));
            }
            else if (_fixRelaxErlaubt && ohneLösungen.Count == 0
                && fixierungenVorhanden && !abbruch.IsCancellationRequested)
            {
                grundlaufOffen = !phase1Infeasible;
                log((grundlaufOffen
                        ? "Fix-Relax: Der Grundlauf ist ins Zeitlimit gelaufen, ohne einen Plan zu finden; ob der Plan " +
                          "streng lösbar ist, bleibt offen. Fixierungen sind vorhanden – "
                        : "Fix-Relax: Grundlauf bewiesen unlösbar und Fixierungen vorhanden – ") +
                    "wiederhole EINMAL mit toleranten Fixierungs-Konflikten " +
                    "(alle übrigen Regeln bleiben hart).");
                reporter?.SetzePhase("Phase 1: ohne Tausch (Fix-Relax)");
                fixRelaxVersucht = true;

                ohneLösungen = PlanenIntern(
                    excelPfad, blocks, slots, fachraumLimit, extraFreieTage,
                    log, maxLösungen: anzahlLösungenOhne, tauschKey: null,
                    bewiesenInfeasible: out bool fixRelaxUnlösbar,
                    zeitlimitSekunden: zeitlimitSekunden,
                    nichtFreieTage: nichtFreieTage,
                    mindestAbstandBloecke: mindestAbstandBloecke,
                    gewichtFrüh: gewichtFrüh, gewichtSpät: gewichtSpät,
                    gewichtPäd: gewichtPäd, gewichtFrei: gewichtFrei,
                    strafeHohl: strafeHohl, strafeDoppelHohl: strafeDoppelHohl,
                    strafeDreifachHohl: strafeDreifachHohl, strafeStdFolge: strafeStdFolge,
                    strafeEinzel: strafeEinzel, strafeSpäteLk: strafeSpäteLk, grenzeSpäteLk: grenzeSpäteLk,
                    lehrerStammdaten: lehrerStammdaten,
                    grossePausen: grossePausen,
                    verbotSpäteDoppel: verbotSpäteDoppel,
                    hauptfachSpätAnteilProzent: hauptfachSpätAnteilProzent,
                    strafeHauptfachSpät: strafeHauptfachSpät,
                    verbotMinus2Lehrer: verbotMinus2Lehrer,
                    strafeMinus2Lehrer: strafeMinus2Lehrer,
                    lehrerFreiTageMinus2: lehrerFreiTageMinus2,
                    lehrerFreiTageMinus3: lehrerFreiTageMinus3,
                    extraFreieStunden: extraFreieStunden,
                    freieStundenBereich: freieStundenBereich,
                    lehrerFreieStundenMinus2: lehrerFreieStundenMinus2,
                    lehrerFreieStundenMinus3: lehrerFreieStundenMinus3,
                    doppelSelberTagFaecher: doppelSelberTagFaecher,
                    strafeDoppelSelberTag: strafeDoppelSelberTag,
                    spätGrenzeFolgetag: spätGrenzeFolgetag,
                    frühGrenzeFolgetag: frühGrenzeFolgetag,
                    strafeSpätFrüh: strafeSpätFrüh,
                    nuHoSollwert: nuHoSollwert, strafeNuHo: strafeNuHo,
                    schwelleStdTagVortag: schwelleStdTagVortag,
                    lehrerSpätFrühMinus2: lehrerSpätFrühMinus2,
                    lehrerSpätFrühMinus3: lehrerSpätFrühMinus3,
                    reporter: reporter, abbruch: abbruch, liveState: liveState,
                    darfDiagnose: diagnoseGate,
                    fixRelax: true,
                    ursacheVorab: SucheUrsacheMitTeilplan);

                if (ohneLösungen.Count > 0)
                {
                    fixRelaxVerwendet = true;

                    // Welche harten Verstöße stehen wirklich im Plan? Geprüft wird
                    // die fertige Lösung, nicht nur die Fixierungen.
                    log("Fix-Relax: Lösung gefunden." + (grundlaufOffen
                        ? " Ob es auch ganz ohne geduldete Verstöße ginge, ist nicht geklärt (Zeitlimit im Grundlauf); " +
                          "genauer mit höherem „Zeitlimit Sekunden“ (Tabelle PM)."
                        : ""));
                    MeldeGeduldeteVerstöße("die beste Lösung", ohneLösungen[0].belegung, blocks, slots, log,
                        grossePausen, fachraumLimit, lehrerStammdaten, verbotMinus2Lehrer,
                        extraFreieTage, lehrerFreiTageMinus2, lehrerFreiTageMinus3,
                        extraFreieStunden, freieStundenBereich,
                        lehrerFreieStundenMinus2, lehrerFreieStundenMinus3, _klassenGruppen);

                    if (reporter != null)
                        foreach (var l in ohneLösungen)
                            reporter.MeldeGefundeneLösung(l.label, l.quality, l.badUnits);
                }
                else if (abbruch.IsCancellationRequested)
                {
                    log("Fix-Relax: Lauf abgebrochen – keine Aussage zur Lösbarkeit.");
                }
                else if (!fixRelaxUnlösbar)
                {
                    // Nur das Zeitlimit: Die Lösbarkeit MIT Fix-Relax ist offen.
                    // phase1Infeasible gilt höchstens für den strengen Grundlauf
                    // und würde sonst eine Unlösbar-Diagnose auslösen.
                    FixRelaxZeitlimit = true;
                    phase1Infeasible = false;
                    log("Fix-Relax: Das Zeitlimit ist abgelaufen, bevor eine Lösung gefunden oder die Unlösbarkeit " +
                        "bewiesen war. " +
                        (grundlaufOffen
                            ? "Auch der strenge Grundlauf lief ins Zeitlimit; ob der Plan lösbar ist, ist offen. "
                            : "Streng gerechnet ist der Plan unlösbar, mit Fix-Relax ist das offen. ") +
                        "Bitte „Zeitlimit Sekunden“ (Tabelle PM) erhöhen.");
                }
                else
                {
                    // Kein Erfolg: ohneLösungen bleibt leer -> die normale
                    // Diagnose unten läuft weiter. Ist der Plan schon mit
                    // Duldungen bewiesen unlösbar, ist er es streng erst recht –
                    // auch wenn der Grundlauf nur ins Zeitlimit lief.
                    phase1Infeasible = true;
                    log("Fix-Relax: auch mit toleranten Fixierungs-Konflikten keine Lösung – " +
                        "die Ursache liegt (auch) außerhalb der Fixierungen. " +
                        (UrsacheGefunden ? "Ursache: siehe oben („Lösbar ohne …“ bzw. „Einzelprüfung“)."
                                         : "Weiter mit der Diagnose."));
                }
            }

            // --------------------------------------------------
            // DIAGNOSE bei INFEASIBLE: welche einzelne Klasse / Zeilentext2-
            // Gruppe verursacht (zusammen mit den FixUNr) schon allein die
            // Unlösbarkeit? Dann sind Tauschversuche zwecklos → Phase 2 entfällt.
            // --------------------------------------------------
            // Keine Lösung, aber NICHT bewiesen unlösbar (Zeitlimit/Unknown):
            // dann KEINE Infeasibilitäts-Diagnose und kein "unlösbar"-Dialog –
            // der Plan könnte mit mehr Zeit lösbar sein.
            if (ohneLösungen.Count == 0 && !phase1Infeasible && !FixRelaxZeitlimit && !FixRelaxÜbersprungenZeitlimit)
                log("Phase 1 ohne Lösung, aber nicht bewiesen unlösbar (Zeitlimit?) – " +
                    "überspringe Infeasibilitäts-Diagnose; ggf. Zeitlimit (Tabelle PM) erhöhen.");

            bool einzelInfeasible = false;
            if (ohneLösungen.Count == 0 && phase1Infeasible)
            {
                // Dieselbe Rückfrage wie in PlanenIntern. Hat der Nutzer die
                // Ursachensuche dort bereits verneint, liefert das Gate (memoisiert)
                // ohne erneuten Dialog false und diese Diagnose entfällt ebenfalls.
                if (abbruch.IsCancellationRequested)
                {
                    log("Diagnose: Einzel-Infeasibilitätsprüfung übersprungen (Abbruch).");
                }
                else if (diagnoseGate != null && !diagnoseGate())
                {
                    log("Diagnose: Einzel-Infeasibilitätsprüfung übersprungen (Nutzerwunsch).");
                }
                else if (UrsacheGefunden)
                {
                    // Die Klassen-/Gruppentests rechnen ohne Fix-Relax-Duldungen
                    // und brächten hier nur Scheinursachen. Ein Lehrertausch
                    // (Phase 2) lohnt sich nur, wenn es nicht an ZWK oder ZWU liegt.
                    einzelInfeasible = ursacheLautZwk;
                    if (alleEinzelPaare.Count > 0 && anzahlLösungenMit > 0)
                        log(ursacheLautZwk
                            ? "→ Mindestens ein Unterricht hat schon laut ZWK/ZWU zu wenige Slots, ein Lehrertausch hilft dort nicht. " +
                              "Tauschversuche werden übersprungen."
                            : fixRelaxVersucht
                                ? "→ Phase 2 (Tausch) läuft im Fix-Relax-Modus weiter, weil ein Lehrertausch helfen kann."
                                : "→ Phase 2 (Tausch) läuft weiter, weil ein Lehrertausch helfen kann.");
                }
                else
                {
                    log("Diagnose: prüfe einzelne Klassen / Zeilentext2-Gruppen auf Einzel-Infeasibilität...");
                    einzelInfeasible = DiagnoseEinzelInfeasible(
                        blocks, slots, fachraumLimit, extraFreieTage, grossePausen,
                        verbotSpäteDoppel, verbotMinus2Lehrer,
                        lehrerFreiTageMinus2, lehrerFreiTageMinus3,
                        zeitlimitSekunden, log,
                        verbotBadUnitsLehrer: lehrerStammdaten == null ? null
                            : new HashSet<string>(lehrerStammdaten
                                .Where(kv => kv.Value != null && kv.Value.VerbotBadUnits)
                                .Select(kv => kv.Key)),
                        extraFreieStunden: extraFreieStunden,
                        freieStundenBereich: freieStundenBereich,
                        lehrerFreieStundenMinus2: lehrerFreieStundenMinus2,
                        lehrerFreieStundenMinus3: lehrerFreieStundenMinus3,
                        nachFixRelax: _fixRelaxErlaubt && fixierungenVorhanden);

                    if (einzelInfeasible)
                        log("→ Mindestens eine Klasse/Zeilentext2-Gruppe ist allein infeasible. Tauschversuche werden übersprungen.");
                    else
                        log("→ Keine einzelne Klasse/Gruppe allein infeasible – die Ursache liegt in der Kombination. Phase 2 läuft wie gewohnt.");
                }
            }

            // --------------------------------------------------
            // PHASE 2: Die 5 aussichtsreichsten Tausch-Kombinationen
            // --------------------------------------------------

            // kombiKey → Paare dieser Kombination (für Export)
            var tauschKeyZuPaaren = new Dictionary<string, List<TauschPaar>>();

            var mitTauschLösungen = new List<(int quality, int badUnits, int[,] belegung, string tauschLabel, List<UnterrichtsBlock> blocks)>();
            var mitTauschDiagnose = new List<string>(); // für Export

            if (abbruch.IsCancellationRequested)
            {
                log("Abbruch angefordert – Phase 2 (Tauschvarianten) entfällt.");
                mitTauschDiagnose.Add("Phase 2 wegen Abbruch nicht durchgeführt.");
            }
            else if (alleEinzelPaare.Count > 0 && anzahlLösungenMit > 0 && !einzelInfeasible)
            {
                if (fixRelaxVerwendet)
                    log("Fix-Relax-Grundplan aktiv – Phase 2 läuft ebenfalls im Fix-Relax-Modus " +
                        "(Fixierungen bleiben hart, ihre Konflikte werden geduldet). Ein Tausch kann " +
                        "eine fixierungsbedingte Kollision auch auflösen, sodass Varianten sauberer " +
                        "als der Grundplan sein können.");
                else if (fixRelaxVersucht && !UrsacheGefunden)
                    log("Phase 2 (Tausch) läuft im Fix-Relax-Modus – streng gerechnet blieben die " +
                        "Konflikte zwischen den Fixierungen im Weg.");
                log("Bestimme aussichtsreichste Tausch-Kombinationen...");

                var top5Kombinationen = BestimmeAussichtsreichsteTausche(
                    alleEinzelPaare, blocks, slots, topN: 5, log);

                // Alle Einzelpaare die noch nicht in Top-5 sind, hinten anhängen
                // → so sieht man jeden möglichen Einzeltausch im Log
                var bereitsGetestet = new HashSet<string>(top5Kombinationen.Select(KombiKey));
                var zusätzlicheEinzelpaare = alleEinzelPaare
                    .Select(p => new List<TauschPaar> { p })
                    .Where(k => !bereitsGetestet.Contains(KombiKey(k)))
                    .ToList();

                log($"  Zusätzliche Einzelpaare (nicht in Top-5):");
                foreach (var k in zusätzlicheEinzelpaare)
                    log($"    [{KombiKey(k)}]");

                var alleZuTesten = top5Kombinationen.Concat(zusätzlicheEinzelpaare).ToList();

                log($"  Teste {top5Kombinationen.Count} Top-Kombinationen + {zusätzlicheEinzelpaare.Count} weitere Einzelpaare...");

                for (int versuch = 0; versuch < alleZuTesten.Count; versuch++)
                {
                    if (abbruch.IsCancellationRequested)
                    {
                        log("Abbruch angefordert – Phase 2 wird beendet.");
                        break;
                    }
                    var paare = alleZuTesten[versuch];
                    string tauschKey = KombiKey(paare);

                    tauschKeyZuPaaren[tauschKey] = paare;

                    string art = versuch < top5Kombinationen.Count ? "Top-Kombination" : "Einzelpaar";
                    log($"Phase 2 Versuch {versuch + 1}/{alleZuTesten.Count} ({art}): Tausche [{tauschKey}]...");
                    reporter?.SetzePhase($"Phase 2 {versuch + 1}/{alleZuTesten.Count}: Tausch [{tauschKey}]");

                    var (getauschteBlöcke, getauschteSlots, getauschteFreieTage) = WendeTauschAn(blocks, slots, extraFreieTage, paare);

                    // Versuche mit verschiedenen Seeds falls Infeasible
                    var lösungen = new List<(int quality, int badUnits, int[,] belegung, string label)>();
                    int[] seeds = { 1, 42, 123, 7, 999 };
                    foreach (int seed in seeds)
                    {
                        // Bis zu 5 volle Solve-Läufe hintereinander: der Abbruch
                        // muss auch INNERHALB eines Tauschversuchs greifen, nicht
                        // erst beim nächsten Schleifendurchlauf oben.
                        if (abbruch.IsCancellationRequested)
                        {
                            log("  Abbruch angefordert – keine weiteren Seeds.");
                            break;
                        }

                        lösungen = PlanenIntern(
                            excelPfad, getauschteBlöcke, getauschteSlots, fachraumLimit, getauschteFreieTage,
                            log, maxLösungen: 1, tauschKey: tauschKey,
                            bewiesenInfeasible: out _,
                            zeitlimitSekunden: zeitlimitSekunden,
                            nichtFreieTage: nichtFreieTage,
                            randomSeed: seed,
                            mindestAbstandBloecke: mindestAbstandBloecke,
                            gewichtFrüh: gewichtFrüh, gewichtSpät: gewichtSpät,
                            gewichtPäd: gewichtPäd, gewichtFrei: gewichtFrei,
                            strafeHohl: strafeHohl, strafeDoppelHohl: strafeDoppelHohl,
                            strafeDreifachHohl: strafeDreifachHohl, strafeStdFolge: strafeStdFolge,
                            strafeEinzel: strafeEinzel, strafeSpäteLk: strafeSpäteLk, grenzeSpäteLk: grenzeSpäteLk,
                            lehrerStammdaten: lehrerStammdaten,
                            grossePausen: grossePausen,
                            verbotSpäteDoppel: verbotSpäteDoppel,
                            hauptfachSpätAnteilProzent: hauptfachSpätAnteilProzent,
                            strafeHauptfachSpät: strafeHauptfachSpät,
                            verbotMinus2Lehrer: verbotMinus2Lehrer,
                            strafeMinus2Lehrer: strafeMinus2Lehrer,
                            lehrerFreiTageMinus2: lehrerFreiTageMinus2,
                            lehrerFreiTageMinus3: lehrerFreiTageMinus3,
                            extraFreieStunden: extraFreieStunden,
                            freieStundenBereich: freieStundenBereich,
                            lehrerFreieStundenMinus2: lehrerFreieStundenMinus2,
                            lehrerFreieStundenMinus3: lehrerFreieStundenMinus3,
                            doppelSelberTagFaecher: doppelSelberTagFaecher,
                            strafeDoppelSelberTag: strafeDoppelSelberTag,
                            spätGrenzeFolgetag: spätGrenzeFolgetag,
                            frühGrenzeFolgetag: frühGrenzeFolgetag,
                            strafeSpätFrüh: strafeSpätFrüh,
                            nuHoSollwert: nuHoSollwert, strafeNuHo: strafeNuHo,
                            schwelleStdTagVortag: schwelleStdTagVortag,
                            lehrerSpätFrühMinus2: lehrerSpätFrühMinus2,
                            lehrerSpätFrühMinus3: lehrerSpätFrühMinus3,
                            reporter: reporter, abbruch: abbruch, liveState: liveState,
                            // Auch nach einem Fix-Relax-Lauf ohne Lösung (Zeitlimit
                            // oder unlösbar): streng gerechnet wäre jeder Tausch an
                            // den geduldeten Fixierungs-Konflikten unlösbar.
                            fixRelax: fixRelaxVersucht);
                        if (lösungen.Count > 0)
                        {
                            log($"  Lösung gefunden mit Seed {seed}.");
                            break;
                        }
                        log($"  Seed {seed}: keine Lösung, versuche nächsten...");
                    }
                    if (reporter != null)
                        foreach (var l in lösungen)
                            reporter.MeldeGefundeneLösung(l.label, l.quality, l.badUnits);

                    if (lösungen.Count == 0)
                    {
                        string msg = $"Versuch {versuch + 1} [{tauschKey}]: KEINE LÖSUNG (Infeasible)";
                        log($"  {msg}");
                        mitTauschDiagnose.Add(msg);
                    }
                    else
                    {
                        string msg = $"Versuch {versuch + 1} [{tauschKey}]: {lösungen.Count} Lösungen, Qualitäten: {string.Join(", ", lösungen.Select(l => l.quality))}";
                        log($"  {msg}");
                        mitTauschDiagnose.Add(msg);
                    }

                    foreach (var l in lösungen)
                        mitTauschLösungen.Add((l.quality, l.badUnits, l.belegung, l.label, getauschteBlöcke));
                }
            }
            else
            {
                // Den wirklichen Grund nennen: Gefundene Tauschpaare allein genügen
                // nicht, die Phase kann auch ausgeschaltet oder zwecklos sein.
                string grund =
                    alleEinzelPaare.Count == 0
                        ? "Keine Tauschpaare vorhanden"
                    : anzahlLösungenMit <= 0
                        ? "Tausch-Phase ausgeschaltet („Anzahl der Lösungen mit Tausch“ ist 0)"
                        : "Ein Lehrertausch kann die Ursache der Unlösbarkeit nicht beheben";
                log($"{grund} – überspringe Phase 2.");
                mitTauschDiagnose.Add($"{grund}.");
            }

            // --------------------------------------------------
            // Ergebnisse zusammenstellen
            // --------------------------------------------------
            var ergebnis = new List<(int quality, int badUnits, int[,] belegung, string label, List<UnterrichtsBlock> blocks)>();

            // --------------------------------------------------
            // Hilfsfunktionen für strukturell diverse Top-N-Auswahl
            // (gleicher Mindestabstand wie im Solver, hier als Nachfilter
            // für die finale Auswahl über mehrere Solverläufe hinweg)
            // --------------------------------------------------
            int HammingAbstand(int[,] a, int[,] b)
            {
                int diff = 0;
                int rows = a.GetLength(0), cols = a.GetLength(1);
                for (int i = 0; i < rows; i++)
                    for (int j = 0; j < cols; j++)
                        if (a[i, j] != b[i, j]) diff++;
                return diff;
            }

            List<T> WähleDiverseTopN<T>(
                List<T> kandidatenNachQualitätSortiert,
                int n,
                Func<T, int[,]> belegungSelector,
                string kontext)
            {
                var gewählt = new List<T>();
                var übrig = new List<T>(kandidatenNachQualitätSortiert);

                while (gewählt.Count < n && übrig.Count > 0)
                {
                    var kandidat = übrig.FirstOrDefault(c =>
                        gewählt.All(g => HammingAbstand(belegungSelector(g), belegungSelector(c)) >= mindestAbstandBits));

                    if (kandidat == null)
                    {
                        // Kein struktureller diverser Kandidat mehr übrig →
                        // trotzdem die nächstbeste Lösung nehmen, damit die
                        // gewünschte Anzahl möglichst erreicht wird.
                        kandidat = übrig.First();
                        log($"  [{kontext}] Kein Kandidat mit Mindestabstand {mindestAbstandBloecke} Blöcken mehr verfügbar – nehme nächstbeste Lösung trotzdem.");
                    }

                    gewählt.Add(kandidat);
                    übrig.Remove(kandidat);
                }

                return gewählt;
            }

            // beste OhneTausch-Lösungen → nach Qualität sortieren, dann
            // diversitätsbewusst die N besten (strukturell unterschiedlichen) auswählen
            var ohneNachQualität = ohneLösungen
                .OrderByDescending(l => l.quality)
                .ToList();
            var ohneSortiert = WähleDiverseTopN(ohneNachQualität, anzahlLösungenOhne, l => l.belegung, "OhneTausch");

            for (int i = 0; i < ohneSortiert.Count; i++)
            {
                var l = ohneSortiert[i];
                string neuesLabel = $"oT_{i + 1}";
                ergebnis.Add((l.quality, l.badUnits, l.belegung, neuesLabel, blocks));
            }

            // Nach Belegung deduplizieren (identische Stundenpläne aus verschiedenen
            // Kombinationen zusammenfassen, jeweils die beste Qualität behalten),
            // dann die N besten insgesamt nehmen.
            string BelegungSig(int[,] bel)
            {
                var sb = new System.Text.StringBuilder();
                int rows = bel.GetLength(0), cols = bel.GetLength(1);
                for (int i = 0; i < rows; i++)
                    for (int j = 0; j < cols; j++)
                        if (bel[i, j] == 1) { sb.Append(i); sb.Append(':'); sb.Append(j); sb.Append(';'); }
                return sb.ToString();
            }

            var mitTauschDedupliziert = mitTauschLösungen
                .GroupBy(l => BelegungSig(l.belegung))
                .Select(g => g.OrderByDescending(l => l.quality).First())
                .OrderByDescending(l => l.quality)
                .ToList();
            var topNMitTausch = WähleDiverseTopN(mitTauschDedupliziert, anzahlLösungenMit, l => l.belegung, "MitTausch");

            // Labels neu vergeben: Tausch-Key behalten, Nummer nach Qualitätsrang
            var tauschNummern = new Dictionary<string, int>(); // tauschKey → nächste Nummer
            foreach (var l in topNMitTausch)
            {
                string key = ExtrahiereTauschKey(l.tauschLabel);
                if (!tauschNummern.ContainsKey(key)) tauschNummern[key] = 1;
                string neuesLabel = $"T_{key}_{tauschNummern[key]++}";
                ergebnis.Add((l.quality, l.badUnits, l.belegung, neuesLabel, l.blocks));
            }

            // --------------------------------------------------
            // Tauschliste exportieren
            // --------------------------------------------------
            {
                // Für jede Top-Lösung die getauschten Paare nachschlagen
                var topFürExport = new List<(string label, List<TauschPaar> paare)>();

                foreach (var l in topNMitTausch)
                {
                    string key = ExtrahiereTauschKey(l.tauschLabel);
                    var paare = tauschKeyZuPaaren.TryGetValue(key, out var p) ? p : new List<TauschPaar>();
                    topFürExport.Add((l.tauschLabel, paare));
                }

                ExportiereTauschListe(
                    excelPfad,
                    blocks,
                    tauschGruppen,
                    topFürExport,
                    mitTauschDiagnose);
            }

            // Diagnose-Hinweise an debug anhängen, wenn keine Lösung gefunden wurde
            if (ergebnis.Count == 0 && FixRelaxZeitlimit)
            {
                // Nicht die Zeilen des strengen Grundlaufs zeigen: Sie nennen
                // Konflikte, die Fix-Relax duldet.
                debug = (grundlaufOffen
                            ? "Der Lauf ohne Fix-Relax und der Lauf mit Fix-Relax sind beide ins Zeitlimit gelaufen; " +
                              "ob es eine Lösung gibt, ist offen.\n\n"
                            : "Ohne Fix-Relax ist der Plan bewiesen unlösbar. Der Lauf mit Fix-Relax ist nur ins " +
                              "Zeitlimit gelaufen; ob es damit eine Lösung gibt, ist offen.\n\n") +
                        "Bitte „Zeitlimit Sekunden“ in der Tabelle PM erhöhen und neu starten.";
            }
            else if (ergebnis.Count == 0 && FixRelaxÜbersprungenZeitlimit)
            {
                debug = "Der Lauf ist ins Zeitlimit gelaufen, ohne einen Plan zu finden; ob es eine Lösung gibt, ist offen.\n\n" +
                        "Ein Lauf mit Fix-Relax wurde übersprungen: Der Checkup FixUNrn fand keine Duldungen, er hätte " +
                        "dasselbe gerechnet.\n\n" +
                        "Bitte „Zeitlimit Sekunden“ in der Tabelle PM erhöhen und neu starten.";
            }
            else if (ergebnis.Count == 0 && UrsacheGefunden)
            {
                // Ursache benannt: nur diese Zeilen zeigen, der Rest steht im Log.
                debug = "Ursache:\n\n" + string.Join("\n", ursacheZeilen) +
                        "\n\nEinzelheiten stehen im Meldefenster.";
            }
            else if (ergebnis.Count == 0 && _infeasibleDetails.Count > 0)
            {
                debug = "Solver fand keine Lösung. Diagnose:\n\n" +
                        string.Join("\n", _infeasibleDetails);
            }
            else
            {
                debug = $"{ohneLösungen.Count} Lösungen ohne Tausch, {topNMitTausch.Count} beste mit Tausch.";
            }

            // Lauf-Token wieder freigeben, damit ein späterer Aufruf einer
            // Diagnose-Hilfsmethode außerhalb eines Laufs nicht auf ein altes,
            // bereits abgebrochenes Token trifft und sofort aussteigt.
            _laufAbbruch = System.Threading.CancellationToken.None;

            // Schnellmodus wieder abschalten, damit ein späterer Standard-Lauf
            // nicht versehentlich die Hebel erbt.
            _schnell = null;
            _schnellCapsAus = false;

            return ergebnis;
        }

        // =====================================================
        // FIX-RELAX: WELCHE HARTEN VERSTÖSSE STEHEN WIRKLICH IM PLAN?
        // Prüft die fertige Belegung mit derselben Prüfung wie „Plan prüfen“
        // (inkl. StD-Regeln, freie Tage/Stunden, Fachräume). Der Solver lässt nur
        // Verstöße zu, die Fix-Relax duldet; was hier steht, ist also geduldet.
        // Fehler hier dürfen den Lauf nie kippen.
        // =====================================================
        private static void MeldeGeduldeteVerstöße(
            string welcherPlan, int[,] belegung,
            List<UnterrichtsBlock> blocks, List<ZeitSlot> slots, Action<string> log,
            List<(int stundeVor, int stundeNach)> grossePausen,
            Dictionary<string, int> fachraumLimit,
            Dictionary<string, LehrerStammdaten> lehrerStammdaten,
            bool verbotMinus2Lehrer,
            Dictionary<string, int> extraFreieTage,
            HashSet<string> lehrerFreiTageMinus2,
            HashSet<string> lehrerFreiTageMinus3,
            Dictionary<string, int> extraFreieStunden,
            Dictionary<string, (int von, int bis)> freieStundenBereich,
            HashSet<string> lehrerFreieStundenMinus2,
            HashSet<string> lehrerFreieStundenMinus3,
            KlassenGruppen klassenGruppen)
        {
            const int maxBeispiele = 8;
            try
            {
                int B = blocks.Count, S = slots.Count;

                // Nicht (vollständig) verplante Unterrichte eines Teilplans sind
                // kein Regelverstoß.
                var offeneUNrn = new HashSet<int>();
                for (int b = 0; b < B; b++)
                {
                    int ist = 0;
                    for (int s = 0; s < S; s++) if (belegung[b, s] == 1) ist++;
                    if (ist < blocks[b].Wst) offeneUNrn.Add(blocks[b].UNr);
                }

                var harte = PlanValidator.Prüfe(
                        belegung, blocks, slots, grossePausen,
                        meldeLeherMinus2: false,
                        extraFreieTage: extraFreieTage,
                        lehrerFreiTageMinus2: lehrerFreiTageMinus2,
                        lehrerFreiTageMinus3: lehrerFreiTageMinus3,
                        fachraumLimit: fachraumLimit,
                        verbotMinus2Lehrer: verbotMinus2Lehrer,
                        extraFreieStunden: extraFreieStunden,
                        freieStundenBereich: freieStundenBereich,
                        lehrerFreieStundenMinus2: lehrerFreieStundenMinus2,
                        lehrerFreieStundenMinus3: lehrerFreieStundenMinus3,
                        lehrerStammdaten: lehrerStammdaten,
                        gruppen: klassenGruppen)
                    .Where(v => !v.Kategorie.StartsWith("Hinweis", StringComparison.OrdinalIgnoreCase))
                    .Where(v => !(v.Kategorie == "Wochenstunden" && offeneUNrn.Contains(v.UNr)))
                    // „Spät-Früh“ meldet die Prüfung auch für den weichen -2-Wunsch.
                    .Where(v => !(v.Kategorie == "Spät-Früh" && v.Details.Contains("-2 (Wunsch)")))
                    // Im Teilplan gilt die Mindestzahl nur als Strafe; was fehlt, steht
                    // in der Zeile „Bereitschaften 1. Stunde“ und hängt nicht an Fixierungen.
                    .Where(v => !(v.Kategorie == Bereitschaft.Name &&
                                  (welcherPlan.StartsWith("Teil", StringComparison.Ordinal) ||
                                   welcherPlan.StartsWith("NKT", StringComparison.Ordinal))))
                    .ToList();

                // Die Prüfung meldet nur -3-Sperren; mit „Verbot -2“ sind auch die
                // -2-Slots hart und kommen hier nur durch Fixierungen vor.
                if (verbotMinus2Lehrer)
                    for (int b = 0; b < B; b++)
                        for (int s = 0; s < S; s++)
                        {
                            if (belegung[b, s] != 1) continue;
                            foreach (var name in blocks[b].Teile.Select(t => t.Lehrer).Distinct())
                                if (slots[s].LehrerWunsch.TryGetValue(name, out int lw) && lw == -2)
                                    harte.Add(new PlanValidator.Verletzung(
                                        "Zeitwunsch Lehrer -2 (Verbot)", slots[s].WTag, slots[s].Stunde,
                                        blocks[b].UNr, name, "", $"Lehrer {name} hat -2 (Verbot)"));
                        }

                if (harte.Count == 0)
                {
                    log($"Fix-Relax: {welcherPlan} enthält keine harten Verstöße.");
                    return;
                }

                string Kurz(PlanValidator.Verletzung v)
                {
                    string wer = v.UNr > 0 ? $"UNr {v.UNr}"
                        : v.BetroffeneUNrn != null && v.BetroffeneUNrn.Count > 0
                            ? "UNr " + string.Join("/", v.BetroffeneUNrn)
                            : !string.IsNullOrWhiteSpace(v.Lehrer) ? v.Lehrer : v.Klasse;
                    string wann = string.IsNullOrEmpty(v.Tag) ? ""
                        : v.Stunde > 0 ? $" {v.Tag} {v.Stunde}" : $" {v.Tag}";
                    return (wer + wann).Trim();
                }

                log($"Fix-Relax: {welcherPlan} enthält {harte.Count} harte Verstöße. " +
                    "Sie hängen an Fixierungen und werden BEWUSST geduldet:");
                foreach (var g in harte.GroupBy(v => v.Kategorie).OrderByDescending(g => g.Count()))
                {
                    var namen = g.Select(Kurz).Where(n => n.Length > 0).Distinct().ToList();
                    string beispiele = string.Join(", ", namen.Take(maxBeispiele)) +
                                       (namen.Count > maxBeispiele ? ", …" : "");
                    log($"  ⚠ geduldet – {g.Key}: {g.Count()}" + (beispiele.Length > 0 ? $" ({beispiele})" : ""));
                }
                log("  Alle übrigen harten Regeln sind eingehalten. Einzelheiten: „5. Plan prüfen“.");
            }
            catch (Exception ex)
            {
                log($"Fix-Relax: Auflistung der geduldeten Verstöße fehlgeschlagen: {ex.Message}");
            }
        }

        // =====================================================
        // PRÜFUNG JE UNr: erlaubte Slots (siehe SlotPruefung)
        // "Zu wenige" kommt zusätzlich in _infeasibleDetails, damit es auch in
        // der MessageBox steht, falls der Lauf ohne Lösung bleibt.
        // =====================================================
        private static void MeldeErlaubteSlots(
            List<UnterrichtsBlock> blocks, List<ZeitSlot> slots,
            bool verbotMinus2Lehrer, Action<string> log,
            Dictionary<string, int> harteFreieTage = null)
        {
            const int maxKnapp = 15;

            var ergebnisse = SlotPruefung.Pruefe(blocks, slots, _klassenGruppen, verbotMinus2Lehrer);
            var zuWenig = ergebnisse.Where(e => e.ZuWenig).OrderBy(e => e.Block.UNr).ToList();
            var knapp = ergebnisse.Where(e => e.Knapp).OrderBy(e => e.Block.UNr).ToList();

            log($"Prüfung erlaubte Slots je UNr: {zuWenig.Count} UNr(n) mit zu wenigen Slots, {knapp.Count} knapp.");

            foreach (var e in zuWenig)
            {
                DiagLog(log, $"  ❗ {SlotPruefung.Bezeichnung(e.Block)}: {SlotPruefung.Anzahltext(e)} – so nicht verplanbar.");
                foreach (var grund in SlotPruefung.Gründe(e))
                    DiagLog(log, "       " + grund);
                string zwl = SlotPruefung.ZwlHinweis(e);
                if (zwl.Length > 0) DiagLog(log, "       " + zwl);
            }

            foreach (var e in knapp.Take(maxKnapp))
                log($"  ⚠ {SlotPruefung.Bezeichnung(e.Block)}: {SlotPruefung.Anzahltext(e)} – " +
                    $"nur {SlotPruefung.SlotListe(e.ErlaubteSlots, slots)} möglich. {SlotPruefung.ZwlHinweis(e)}".TrimEnd());
            if (knapp.Count > maxKnapp)
                log($"  ⚠ … und {knapp.Count - maxKnapp} weitere UNrn mit knappen Slots.");

            // Dieselbe Frage je Lehrkraft: reichen ihre möglichen Slots für alle
            // ihre offenen Stunden zusammen? Möglich ist ein Slot nur, wenn einer
            // ihrer offenen Unterrichte dort liegen darf (ZWL, ZWK der Klassen,
            // Fixierungen); harte freie Tage sind abgezogen.
            var lehrer = SlotPruefung.PruefeLehrer(blocks, slots, verbotMinus2Lehrer, _klassenGruppen, harteFreieTage);
            log($"Prüfung freie Slots je Lehrkraft: {lehrer.Count(l => l.ZuWenig)} mit zu wenigen Slots, " +
                $"{lehrer.Count(l => l.Knapp)} genau ausreichend.");
            foreach (var l in lehrer.Where(l => l.ZuWenig))
                DiagLog(log, $"  ❗ {SlotPruefung.Lehrertext(l, slots)} – so nicht verplanbar " +
                             "(Blätter ZWL/ZWK/ZWU, StD „Freie Tage“ bzw. Fixierungen prüfen).");
            foreach (var l in lehrer.Where(l => l.Knapp).Take(maxKnapp))
                log($"  ⚠ {SlotPruefung.Lehrertext(l, slots)}.");
            if (lehrer.Count(l => l.Knapp) > maxKnapp)
                log($"  ⚠ … und {lehrer.Count(l => l.Knapp) - maxKnapp} weitere Lehrkräfte ohne Spielraum.");

            // Dieselbe Frage je Klasse (bzw. Klassengruppen-Baustein).
            var klassen = SlotPruefung.PruefeKlassen(blocks, slots, _klassenGruppen, verbotMinus2Lehrer);
            log($"Prüfung freie Slots je Klasse: {klassen.Count(k => k.ZuWenig)} mit zu wenigen Slots, " +
                $"{klassen.Count(k => k.Knapp)} genau ausreichend.");
            foreach (var k in klassen.Where(k => k.ZuWenig))
                DiagLog(log, $"  ❗ {SlotPruefung.Klassentext(k)} – so nicht verplanbar (Blätter ZWK/ZWU bzw. Fixierungen prüfen).");
            foreach (var k in klassen.Where(k => k.Knapp).Take(maxKnapp))
                log($"  ⚠ {SlotPruefung.Klassentext(k)}.");
            if (klassen.Count(k => k.Knapp) > maxKnapp)
                log($"  ⚠ … und {klassen.Count(k => k.Knapp) - maxKnapp} weitere Klassen ohne Spielraum.");
        }

        // „Vber in der 1. Stunde nur mit Unterricht in der 2.“ (VberErsteStunde.cs).
        // Nicht in Phase 1 der gekoppelten Vorplanung: Dort fehlt der übrige Unterricht.
        private static bool VberErsteStundeGilt(List<UnterrichtsBlock> blocks, List<ZeitSlot> slots) =>
            !_bereitschaftAus && new VberErsteStunde(blocks, slots).Aktiv;

        // Bereitschaften in der 1. Stunde: Vorgabe und Erreichbarkeit vor dem Lauf.
        // Fehler hier dürfen den Lauf nie verhindern.
        private static void MeldeBereitschaft(
            List<UnterrichtsBlock> blocks, List<ZeitSlot> slots,
            bool verbotMinus2Lehrer, bool fixRelax, bool teilplan, Action<string>? log)
        {
            if (log == null || !BereitschaftImLauf.Aktiv) return;
            try
            {
                new BereitschaftsPlan(BereitschaftImLauf, blocks, slots).MeldeVorgabe(
                    log, zeile => DiagLog(log, zeile), _klassenGruppen, verbotMinus2Lehrer, fixRelax, teilplan);
            }
            catch (Exception ex)
            {
                log($"Prüfung der Bereitschaften in der 1. Stunde fehlgeschlagen: {ex.Message}");
            }
        }

        // Harte Forderung „Freie Tage“ je Lehrkraft, genau wie im Solver
        // (PlanenIntern, FREIE TAGE): −3 immer, −2 nur mit „Verbot −2“.
        private static Dictionary<string, int> HarteFreieTage(
            Dictionary<string, int> extraFreieTage,
            HashSet<string> lehrerFreiTageMinus3,
            HashSet<string> lehrerFreiTageMinus2,
            bool verbotMinus2Lehrer)
        {
            var erg = new Dictionary<string, int>();
            if (extraFreieTage == null) return erg;
            foreach (var kv in extraFreieTage)
            {
                bool hart = (lehrerFreiTageMinus3 != null && lehrerFreiTageMinus3.Contains(kv.Key)) ||
                            (verbotMinus2Lehrer && lehrerFreiTageMinus2 != null && lehrerFreiTageMinus2.Contains(kv.Key));
                if (hart && kv.Value > 0) erg[kv.Key] = kv.Value;
            }
            return erg;
        }

        // =====================================================
        // INTERNER SOLVER
        // tauschKey = null → kein Tausch; sonst: Key der getauschten Kombination
        // =====================================================
        private static List<(int quality, int badUnits, int[,] belegung, string label)> PlanenIntern(
            string excelPfad,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            Dictionary<string, int> fachraumLimit,
            Dictionary<string, int> extraFreieTage,
            Action<string> log,
            int maxLösungen,
            string tauschKey,
            out bool bewiesenInfeasible,
            int zeitlimitSekunden = 10,
            HashSet<string> nichtFreieTage = null,
            int randomSeed = 1,
            int mindestAbstandBloecke = 5,
            int gewichtFrüh = 1,
            int gewichtSpät = 5,
            int gewichtPäd = 5,
            int gewichtFrei = 2,
            int strafeHohl = 1,
            int strafeDoppelHohl = 5,
            int strafeDreifachHohl = 5,
            int strafeStdFolge = 5,
            int strafeEinzel = 0,
            int strafeSpäteLk = 0,
            int grenzeSpäteLk = 2,
            Dictionary<string, LehrerStammdaten> lehrerStammdaten = null,
            List<(int stundeVor, int stundeNach)> grossePausen = null,
            bool verbotSpäteDoppel = false,
            int hauptfachSpätAnteilProzent = 50,
            int strafeHauptfachSpät = 0,
            bool verbotMinus2Lehrer = false,
            int strafeMinus2Lehrer = 0,
            HashSet<string> lehrerFreiTageMinus2 = null,
            HashSet<string> lehrerFreiTageMinus3 = null,
            // Freie Stunden (Teilband) — analog zu den freien Tagen.
            Dictionary<string, int> extraFreieStunden = null,
            Dictionary<string, (int von, int bis)> freieStundenBereich = null,
            HashSet<string> lehrerFreieStundenMinus2 = null,
            HashSet<string> lehrerFreieStundenMinus3 = null,
            // "Fächer-Doppelstd. nicht am selben Tag" (weiche Regel, pro Klasse):
            // pro Klasse und Tag höchstens ein gelistetes Fach als Doppelstunde;
            // jedes weitere kostet strafeDoppelSelberTag Punkte.
            HashSet<string> doppelSelberTagFaecher = null,
            int strafeDoppelSelberTag = 5,
            // "Später Tag -> späterer Beginn am Folgetag" (pro Lehrer opt-in):
            //   -3 (lehrerSpätFrühMinus3) => harte Implikation
            //   -2 (lehrerSpätFrühMinus2) => Strafe (strafeSpätFrüh)
            // Schwellen global (spätGrenzeFolgetag / frühGrenzeFolgetag).
            int spätGrenzeFolgetag = 8,
            int frühGrenzeFolgetag = 1,
            int strafeSpätFrüh = 0,
            int schwelleStdTagVortag = 0,
            HashSet<string> lehrerSpätFrühMinus2 = null,
            HashSet<string> lehrerSpätFrühMinus3 = null,
            // Stabilitätsmodus (Button 15 "Minimale Änderungen"):
            // ausgangsplan  = blockIdx → slotIdx der Referenzlösung
            // stabilitaetsGewicht > 0 aktiviert Belohnung für beibehaltene Slots
            Dictionary<int, int> ausgangsplan = null,
            int stabilitaetsGewicht = 0,
            FortschrittReporter reporter = null,
            System.Threading.CancellationToken abbruch = default,
            LiveExportState liveState = null,
            Func<bool> darfDiagnose = null,
            // Fix-Relax: Fixierungen bleiben hart, aber JEDE harte Regel wird
            // dort gelockert, wo der Verstoß ausschließlich von fixierten
            // Stunden gebildet wird:
            //   Lehrer-/Klassen-/Raum-Kollision zwischen Fixierungen,
            //   gesperrte Slots (-3 / -2 mit Verbot), überzählige Fixslots,
            //   Doppelstd. über große Pause, 3 in Folge, Tagesregel,
            //   Fach pro Klasse pro Tag, Doppelstd.-Maximum, freie Tage und
            //   freie Stunden (Band), Spät-Früh (-3), harte StD-Regeln
            //   (Hohlmax Woche, Doppel-/Dreifachhohl, Std./Tag, Std.Folge).
            // (Verbot später Doppelstd. und Verbot Bad units nehmen fixierte
            // Stunden ohnehin immer aus.) Ist eine nicht fixierte Stunde
            // beteiligt, bleibt die Regel hart. Ausnahme Doppel-/Dreifachhohl und
            // Hohlmax Woche: Eine Lücke zwischen zwei fixierten Stunden des Tages
            // wird auch dann geduldet, wenn nicht fixierte Stunden sie verkleinern.
            // Ob eine solche Lücke oder ein zu kurzer Tag wirklich nötig ist,
            // zeigt erst die Rechnung. Deshalb sucht Fix-Relax in zwei Schritten:
            // erst die kleinstmögliche Zahl dieser Verstöße, dann – mit dieser
            // Zahl als harter Grenze – dieselbe Optimierung wie ohne Fix-Relax.
            // false = unverändertes Verhalten.
            bool fixRelax = false,
            // Ursachensuche vorerst zurückstellen: bei Infeasible NUR die Basis-
            // und die erweiterte FixUNr-Prüfung ausgeben und dann sofort
            // zurückkehren — OHNE den "Ursache suchen?"-Dialog und ohne die
            // (u. U. minutenlange) Diagnose-Kaskade. Wird von Planen() für den
            // ERSTEN Phase-1-Lauf gesetzt, wenn danach ohnehin Fix-Relax
            // versucht wird: erst Fix-Relax, die Ursachensuche erst, falls auch
            // Fix-Relax keine Lösung bringt. Ebenso beim schnellen Solver vor dem
            // Lauf ohne Kappungen. false = unverändertes Verhalten.
            bool ursachensucheUnterdruecken = false,
            // Teilplan-Modus: pro UNr eine platziert-Variable; nicht
            // platzierbare UNr werden komplett fallengelassen (alle x=0).
            bool teilplanModus = false,
            // Absoluter Wochenstunden-Gap für Phase A (0 = exakt).
            int teilplanGapWst = 0,
            // Reiner Diagnose-Teilplan (nur mit teilplanModus): nach Phase A
            // stehen die weggelassenen UNrn in diesem Objekt, und die Methode
            // kehrt ohne Lösung zurück. null = normales Verhalten.
            TeilplanUrsache teilplanUrsache = null,
            // Häkchen „Fixierte Unterrichte nie weglassen“ (nur mit teilplanModus):
            // jede fixierte UNr muss verplant sein (platziert = 1). false = wie bisher.
            bool fixierteBehalten = false,
            // Normaler Teilplan (nur mit teilplanModus): nach Phase A stehen hier
            // die weggelassenen UNrn und ob das bewiesen das Beste ist; der Lauf
            // geht danach normal weiter (Phase B). null = nichts zurückmelden.
            TeilplanUrsache? teilplanErgebnis = null,
            // Vorgeschaltete Ursachensuche bei Unlösbarkeit (nach der Rückfrage,
            // vor der Stufen-Diagnose). Liefert sie true, ist die Ursache
            // benannt und die Stufen-Diagnose entfällt. null = wie bisher.
            Func<bool> ursacheVorab = null,
            // Vorabprüfung (Button 15): gesetzt => KEIN Optimierungslauf, sondern
            // nur prüfen, ob der Ausgangsplan im fertigen Modell zulässig ist;
            // das Ergebnis landet in diesem Objekt. null = normales Verhalten.
            StartplanPruefErgebnis startplanPrüfung = null,
            // Checkup FixUNrn (FR-3, 517): gesetzt (mit fixRelax = true) => KEIN
            // Lauf. Das Modell wird bis vor die Rechnung gebaut; jede Stelle, an der
            // das Fix-Relax-Modell vom strengen abweicht, landet in diesem Objekt.
            // null = normales Verhalten.
            FixRelaxDuldungen? duldungenZählen = null,
            // Einzelprüfung der Ursachensuche (US): gesetzt => KEIN Optimierungslauf.
            // Das Modell entsteht ohne die dort genannten Regeln, geprüft wird nur
            // die Lösbarkeit; das Ergebnis steht in Status. null = normales Verhalten.
            EinzelProbe? einzelProbe = null,
            // „Lösung verbessern“ mit LNS (LNS-2/3): gesetzt => KEIN Optimierungslauf
            // hier. Das fertige Modell geht an dieses Objekt, das darin Runde für
            // Runde Teile des Plans neu legt. null = normales Verhalten.
            LnsLauf? lnsLauf = null,
            // NuHo-Strafe (weich): je Zeitslot (Stunden 2–5) kostet jede NuHo, die
            // am Sollwert fehlt, strafeNuHo Punkte. Nur an die Läufe übergeben, die
            // Qualität optimieren; Ursachensuche, Vorabprüfung und Zählung der
            // Duldungen brauchen sie nicht. 0 = nicht im Modell.
            int nuHoSollwert = 0,
            int strafeNuHo = 0)
        {
            // Standard: nicht bewiesen unlösbar. Wird nur im Infeasible-Zweig auf
            // true gesetzt (Timeout/Unknown bleibt false).
            bewiesenInfeasible = false;

            // Einzelprüfung: Wird diese Regel (ggf. bei dieser Lehrkraft) weggelassen?
            bool Entfällt(ProbenRegel regel, string? lehrer = null) =>
                einzelProbe != null && einzelProbe.Entfällt(regel, lehrer);

            var model = new CpModel();
            int B = blocks.Count;
            int S = slots.Count;

            // =====================================================
            // FIX-RELAX-INFOS: fixSlot[b,s] / fixSlotAnzahl[b]
            // fixSlot[b,s] == true  <=>  Block b ist per FixUNrn in Slot s
            // vorgegeben. Wird auch im Normalmodus gebaut (billig) und dort nur
            // zum Setzen der Fix-Constraints benutzt; die Relax-Zweige unten
            // greifen ausschließlich, wenn fixRelax == true.
            // Steht bewusst VOR den freien Tagen/Stunden, weil auch deren
            // Lockerung die Fixierungen kennen muss.
            //
            // GRUNDSATZ FIX-RELAX: Jede harte Regel wird nur dort gelockert,
            // wo der Verstoß AUSSCHLIESSLICH von fixierten Stunden gebildet
            // wird. Sobald eine nicht fixierte Stunde beteiligt wäre, bleibt
            // die Regel hart. Es entstehen also keine zusätzlichen Fehler.
            // =====================================================
            bool[,] fixSlot = new bool[B, S];
            for (int s = 0; s < S; s++)
                foreach (var unr in slots[s].FixUNrn)
                    for (int b = 0; b < B; b++)
                        if (blocks[b].UNr == unr)
                            fixSlot[b, s] = true;

            int[] fixSlotAnzahl = new int[B];
            for (int b = 0; b < B; b++)
                for (int s = 0; s < S; s++)
                    if (fixSlot[b, s]) fixSlotAnzahl[b]++;

            // Lehrer -> Slots, in denen er eine FIXIERTE Stunde hat.
            var lehrerFixSlots = new Dictionary<string, HashSet<int>>();
            for (int b = 0; b < B; b++)
                for (int s = 0; s < S; s++)
                {
                    if (!fixSlot[b, s]) continue;
                    foreach (var lName in blocks[b].Teile.Select(t => t.Lehrer).Distinct())
                    {
                        if (!lehrerFixSlots.TryGetValue(lName, out var set))
                            lehrerFixSlots[lName] = set = new HashSet<int>();
                        set.Add(s);
                    }
                }
            bool LehrerFix(string lName, int s) =>
                fixRelax && lehrerFixSlots.TryGetValue(lName, out var lfSet) && lfSet.Contains(s);

            // Zählt die Fix-Relax-Lockerungen je Regel (Log-Zeile am Ende) und merkt
            // sich die Stelle für den Checkup FixUNrn (FR-3). Seit FR-3 zählen auch
            // Kollisionen, Sperren, Fachräume, Pausen, Wochenstunden, 3 in Folge und
            // vollständig fixierte Doppelstunden-Gruppen mit.
            var fixRelaxLockerungen = new Dictionary<string, int>();
            var fixRelaxStellen = new List<(string regel, string wo)>();
            void Gelockert(string regel, string wo = "")
            {
                fixRelaxLockerungen[regel] =
                    (fixRelaxLockerungen.TryGetValue(regel, out int glAnz) ? glAnz : 0) + 1;
                fixRelaxStellen.Add((regel, wo));
            }
            string SlotText(int s) => $"{slots[s].WTag} {slots[s].Stunde}";

            // Senkt einen harten Mindestwert nur um den Teil, den die
            // Fixierungen unerreichbar machen:
            //   maxOhneFix = höchstens erreichbar, wenn es keine Fixierungen gäbe
            //   maxMitFix  = höchstens erreichbar mit den Fixierungen
            // Ist die Forderung schon ohne Fixierungen unerfüllbar, bleibt dieser
            // (nicht fixierungsbedingte) Teil bestehen.
            int RelaxZiel(int wunsch, int maxOhneFix, int maxMitFix)
            {
                if (wunsch <= maxMitFix) return wunsch;
                int verlust = Math.Max(0, maxOhneFix - maxMitFix);
                return Math.Max(maxMitFix, wunsch - verlust);
            }

            // =====================================================
            // FREIE TAGE
            // =====================================================
            var lehrerListe = blocks
                .SelectMany(b => b.Teile)
                .Select(t => t.Lehrer)
                .Distinct()
                .ToList();

            var tageListe = slots
                .Select(s => s.WTag)
                .Distinct()
                .ToList();

            BoolVar[,] free = new BoolVar[lehrerListe.Count, tageListe.Count];

            for (int l = 0; l < lehrerListe.Count; l++)
                for (int day = 0; day < tageListe.Count; day++)
                    free[l, day] = model.NewBoolVar($"free_{l}_{day}");

            // Tag komplett per ZWL (-3) gesperrt -> zählt nie als freier Tag (s. u.).
            bool IstFixFreiTag(string lName, string tag) => slots
                .Where(s => s.WTag == tag)
                .All(s => s.LehrerWunsch.TryGetValue(lName, out int lw) && lw == -3);
            // Liegt eine fixierte Stunde des Lehrers an diesem Tag?
            bool HatFixAmTag(string lName, string tag) =>
                Enumerable.Range(0, S).Any(s => slots[s].WTag == tag && LehrerFix(lName, s));

            // Harte Freie-Tage-Forderung je Lehrer: Original und (ggf.
            // fixierungsbedingt gesenktes) tatsächliches Ziel. Wird unten von den
            // freien Stunden (Band) für die Kopplung free + freeBand <= 1 gebraucht.
            var freiTageWunschHart = new Dictionary<string, int>();
            var freiTageZielHart = new Dictionary<string, int>();

            for (int l = 0; l < lehrerListe.Count; l++)
            {
                string name = lehrerListe[l];
                if (!extraFreieTage.ContainsKey(name)) continue;

                int gewünschteFreieTage = extraFreieTage[name];
                bool hatMinus3 = lehrerFreiTageMinus3 != null && lehrerFreiTageMinus3.Contains(name);
                bool hatMinus2 = lehrerFreiTageMinus2 != null && lehrerFreiTageMinus2.Contains(name);

                // Logik der freien Tage (Spalte C in ZWL):
                //   -3                         -> zwingend (hart, >= N)
                //   -2 und Verbot-2 (PM=ja)    -> zwingend (hart, >= N)
                //   -2 ohne Verbot-2 (PM=nein) -> nur Strafe (soft, Penalty unten)
                //   unmarkiert                 -> kommt gar nicht in extraFreieTage (ignoriert)
                if (hatMinus3 || (hatMinus2 && verbotMinus2Lehrer))
                {
                    // Fix-Relax: Tage mit fixierter Stunde können nicht frei
                    // sein. Fehlen dadurch freie Tage, wird die Forderung genau
                    // um diese fixierungsbedingten Tage gesenkt.
                    int ziel = gewünschteFreieTage;
                    if (fixRelax)
                    {
                        int ohneFix = tageListe.Count(tag => !IstFixFreiTag(name, tag));
                        int mitFix  = tageListe.Count(tag => !IstFixFreiTag(name, tag) && !HatFixAmTag(name, tag));
                        ziel = RelaxZiel(gewünschteFreieTage, ohneFix, mitFix);
                        if (ziel < gewünschteFreieTage)
                        {
                            Gelockert("freie Tage", $"{name}: {gewünschteFreieTage} → {ziel}");
                            log?.Invoke($"  Fix-Relax: {name} – freie Tage {gewünschteFreieTage} → {ziel} " +
                                        "(fixierte Stunden belegen die übrigen Tage).");
                        }
                    }
                    freiTageWunschHart[name] = gewünschteFreieTage;
                    freiTageZielHart[name] = ziel;

                    if (!Entfällt(ProbenRegel.FreieTage, name))
                        model.Add(LinearExpr.Sum(
                            Enumerable.Range(0, tageListe.Count).Select(day => free[l, day])
                        ) >= ziel);
                }
                // Soft (hatMinus2 && !verbotMinus2Lehrer): Penalty-Vars werden weiter unten erzeugt
            }

            for (int l = 0; l < lehrerListe.Count; l++)
            {
                string lehrer = lehrerListe[l];
                for (int day = 0; day < tageListe.Count; day++)
                {
                    string tag = tageListe[day];
                    bool istFixFrei = slots
                        .Where(s => s.WTag == tag)
                        .All(s => s.LehrerWunsch.TryGetValue(lehrer, out int lw) && lw == -3);

                    if (istFixFrei && !Entfällt(ProbenRegel.LehrerSperren, lehrer))
                        model.Add(free[l, day] == 0);
                }
            }

            // =====================================================
            // FREIE STUNDEN (Teilband) — parallel zu den freien Tagen
            // freeBand[l,day] = 1  ->  Lehrer hat an diesem Tag im Band
            // [von..bis] keinen Unterricht (Verknuepfung via FreeHourConstraint).
            // =====================================================
            BoolVar[,] freeBand = new BoolVar[lehrerListe.Count, tageListe.Count];
            for (int l = 0; l < lehrerListe.Count; l++)
                for (int day = 0; day < tageListe.Count; day++)
                    freeBand[l, day] = model.NewBoolVar($"freeBand_{l}_{day}");

            if (extraFreieStunden != null && extraFreieStunden.Count > 0 &&
                freieStundenBereich != null)
            {
                for (int l = 0; l < lehrerListe.Count; l++)
                {
                    string name = lehrerListe[l];
                    if (!extraFreieStunden.ContainsKey(name)) continue;
                    if (!freieStundenBereich.TryGetValue(name, out var bereich)) continue;

                    int gewünschteBandTage = extraFreieStunden[name];
                    bool hatMinus3 = lehrerFreieStundenMinus3 != null && lehrerFreieStundenMinus3.Contains(name);
                    bool hatMinus2 = lehrerFreieStundenMinus2 != null && lehrerFreieStundenMinus2.Contains(name);

                    // -3 bzw. -2 mit Verbot -> hart (>= N); -2 ohne Verbot -> Strafe (unten).
                    if (hatMinus3 || (hatMinus2 && verbotMinus2Lehrer))
                    {
                        // Fix-Relax: ein Band-Tag ist unmöglich, wenn im Band eine
                        // fixierte Stunde des Lehrers liegt. Die Forderung wird nur
                        // um diesen fixierungsbedingten Verlust gesenkt – inkl. der
                        // Kopplung an die freien Tage (ein Tag ist nie beides).
                        int ziel = gewünschteBandTage;
                        if (fixRelax)
                        {
                            bool BandExistiertUndFrei(string tag)
                            {
                                var bs = slots.Where(s => s.WTag == tag &&
                                    s.Stunde >= bereich.von && s.Stunde <= bereich.bis).ToList();
                                return bs.Count > 0 && !bs.Any(s =>
                                    s.LehrerWunsch.TryGetValue(name, out int lw) && lw == -3);
                            }
                            bool BandOhneFix(string tag) =>
                                !Enumerable.Range(0, S).Any(s => slots[s].WTag == tag &&
                                    slots[s].Stunde >= bereich.von && slots[s].Stunde <= bereich.bis &&
                                    LehrerFix(name, s));

                            int MaxBand(bool beachteFix, int freiTageZiel)
                            {
                                var aBand = tageListe.Where(tag => BandExistiertUndFrei(tag) &&
                                    (!beachteFix || BandOhneFix(tag))).ToList();
                                var aFrei = tageListe.Where(tag => !IstFixFreiTag(name, tag) &&
                                    (!beachteFix || !HatFixAmTag(name, tag))).ToList();
                                int nurFrei = aFrei.Count(tag => !aBand.Contains(tag));
                                return aBand.Count - Math.Max(0, freiTageZiel - nurFrei);
                            }

                            int ohneFix = MaxBand(false,
                                freiTageWunschHart.TryGetValue(name, out int fw) ? fw : 0);
                            int mitFix = MaxBand(true,
                                freiTageZielHart.TryGetValue(name, out int fz) ? fz : 0);
                            ziel = RelaxZiel(gewünschteBandTage, ohneFix, mitFix);
                            if (ziel < gewünschteBandTage)
                            {
                                Gelockert("freie Stunden (Band)", $"{name}: {gewünschteBandTage} → {ziel} Tag(e)");
                                log?.Invoke($"  Fix-Relax: {name} – freie Band-Tage {gewünschteBandTage} → {ziel} " +
                                            "(fixierte Stunden liegen im Band).");
                            }
                        }

                        if (!Entfällt(ProbenRegel.FreieStunden, name))
                            model.Add(LinearExpr.Sum(
                                Enumerable.Range(0, tageListe.Count).Select(day => freeBand[l, day])
                            ) >= ziel);
                    }

                    // Fix-Sperre / Additivitaet zu ZWL: beruehrt das Band an
                    // diesem Tag AUCH NUR EINE per ZWL (-3) gesperrte Stunde
                    // (oder existiert das Band an dem Tag nicht), zaehlt dieser
                    // Tag NICHT als frei gewaehltes Band -> freeBand = 0. Damit
                    // ist das gewuenschte Band strikt zusaetzlich zu den freien
                    // Stunden aus der ZWL (frueher: nur wenn das GESAMTE Band -3).
                    for (int day = 0; day < tageListe.Count; day++)
                    {
                        string tag = tageListe[day];
                        var bandSlots = slots
                            .Where(s => s.WTag == tag && s.Stunde >= bereich.von && s.Stunde <= bereich.bis)
                            .ToList();
                        if (bandSlots.Count == 0)
                        {
                            // Band existiert an diesem Tag nicht -> nie als frei zaehlen.
                            model.Add(freeBand[l, day] == 0);
                            continue;
                        }
                        bool bandBeruehrtZwlFrei = bandSlots.Any(s =>
                            s.LehrerWunsch.TryGetValue(name, out int lw) && lw == -3);
                        if (bandBeruehrtZwlFrei && !Entfällt(ProbenRegel.LehrerSperren, name))
                            model.Add(freeBand[l, day] == 0);
                    }

                    // Additivitaet zu den freien Tagen: ein Tag darf nicht
                    // gleichzeitig als freier Tag UND als freies Band zaehlen.
                    // Ohne diese Kopplung legt der Solver das Band gratis auf
                    // einen ohnehin freien Tag; der Bandwunsch bringt dann keine
                    // zusaetzliche Entlastung. Hart, damit das Band echt on top
                    // der freien Tage aus StD kommt.
                    for (int day = 0; day < tageListe.Count; day++)
                        model.Add(free[l, day] + freeBand[l, day] <= 1);
                }
            }

            // =====================================================
            // ENTSCHEIDUNGSVARIABLEN
            // =====================================================
            BoolVar[,] x = new BoolVar[B, S];
            for (int b = 0; b < B; b++)
                for (int s = 0; s < S; s++)
                    x[b, s] = model.NewBoolVar($"x_b{b}_s{s}");

            // (fixSlot / fixSlotAnzahl werden bereits am Anfang gebaut.)

            // =====================================================
            // TEILPLAN-MODUS: pro UNr eine platziert-Variable.
            // platziert[unr]=0 => die ganze UNr wird fallengelassen (alle x=0).
            // Bleibt teilplanModus=false, ist platziert null und alle
            // Constraints verhalten sich exakt wie bisher.
            // =====================================================
            Dictionary<int, BoolVar> platziert = null;
            HashSet<int> teilplanFixUNr = null;
            if (teilplanModus)
            {
                platziert = new Dictionary<int, BoolVar>();
                foreach (var unr in blocks.Select(bl => bl.UNr).Distinct())
                    platziert[unr] = model.NewBoolVar($"platz_unr_{unr}");

                teilplanFixUNr = new HashSet<int>();
                for (int s = 0; s < S; s++)
                    foreach (var unr in slots[s].FixUNrn)
                        teilplanFixUNr.Add(unr);

                // Häkchen „Fixierte Unterrichte nie weglassen“: fixierte UNrn
                // dürfen nicht wegfallen. Passen sie nicht zusammen, ist schon
                // Schritt 1 von Phase A unlösbar (siehe dort).
                if (fixierteBehalten)
                    foreach (var unr in teilplanFixUNr)
                        if (platziert.TryGetValue(unr, out var pFix))
                            model.Add(pFix == 1);
            }

            // fixSlot nur weiterreichen, wenn Relax aktiv ist -> Normalmodus
            // ruft die Constraint-Helfer bitgleich zu früher auf.
            bool[,] fixSlotRelax = fixRelax ? fixSlot : null;

            // =====================================================
            // WOCHENSTUNDEN
            // Fix-Relax: ist ein Block ÜBER-fixiert (mehr Fixslots als Wst),
            // wird das Ziel auf die Fixslot-Zahl angehoben, damit ALLE
            // Fixierungen Platz haben. Sonst == Wst wie bisher.
            // =====================================================
            for (int b = 0; b < B; b++)
            {
                int target = blocks[b].Wst;
                if (fixRelax && fixSlotAnzahl[b] > target)
                {
                    target = fixSlotAnzahl[b];
                    Gelockert("Wochenstunden", $"UNr {blocks[b].UNr}: {fixSlotAnzahl[b]} fixiert, {blocks[b].Wst} Wst");
                }
                var summe = LinearExpr.Sum(Enumerable.Range(0, S).Select(s => x[b, s]));
                if (teilplanModus)
                    // Ganze UNr platziert (== Wst) ODER komplett fallengelassen (== 0).
                    model.Add(summe == platziert[blocks[b].UNr] * target);
                else
                    model.Add(summe == target);
            }

            // =====================================================
            // FIX-UNR
            // =====================================================
            // Vorabprüfung des Startplans: Fixierungen NICHT hart setzen, sondern
            // später als Annahmen vorlegen — nur so können sie im Konflikt-Kern
            // auftauchen (siehe Prüfblock vor der Zielfunktion).
            var fixAnnahmen = new List<(int b, int s)>();
            for (int b = 0; b < B; b++)
                for (int s = 0; s < S; s++)
                    if (fixSlot[b, s])
                    {
                        if (teilplanModus)
                            // Fix bleibt gesetzt, WENN die UNr platziert wird;
                            // sonst fällt sie ganz weg (=> 0). Phase A bringt
                            // deshalb zuerst die fixierten UNr unter.
                            model.Add(x[b, s] == platziert[blocks[b].UNr]);
                        else if (startplanPrüfung != null)
                            fixAnnahmen.Add((b, s));
                        else
                            model.Add(x[b, s] == 1);
                    }

            // =====================================================
            // LEHRERREGEL (Wochengruppe-aware)
            // Pro Slot jeder Lehrer max 1× — außer Blöcke haben
            // unterschiedliche Wochengruppe ("A" vs "B").
            // =====================================================
            for (int s = 0; s < S; s++)
            {
                // Lehrer → Liste (Block-Index, Wochengruppe)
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
                {
                    var liste = kv.Value;
                    for (int i = 0; i < liste.Count; i++)
                        for (int j = i + 1; j < liste.Count; j++)
                        {
                            var (b1, wg1) = liste[i];
                            var (b2, wg2) = liste[j];
                            // A↔B → kollidieren nie, kein Constraint
                            if ((wg1 == "A" && wg2 == "B") || (wg1 == "B" && wg2 == "A"))
                                continue;
                            // Fix-Relax: sind beide Blöcke in diesem Slot
                            // fixiert, ist die Lehrer-Kollision fixierungsbedingt
                            // -> tolerieren.
                            if (fixRelax && fixSlot[b1, s] && fixSlot[b2, s])
                            {
                                Gelockert("Lehrer-Kollision",
                                    $"{kv.Key}, {SlotText(s)}: UNr {blocks[b1].UNr}/{blocks[b2].UNr}");
                                continue;
                            }
                            model.Add(x[b1, s] + x[b2, s] <= 1);
                        }
                }
            }

            // =====================================================
            // KLASSENREGEL
            // =====================================================
            ClassConstraint.Add(model, x, blocks, S, _klassenGruppen, fixSlotRelax);

            // =====================================================
            // FACHRAUMLIMIT
            // =====================================================
            if (!Entfällt(ProbenRegel.Fachraum))
                RoomConstraint.Add(model, x, blocks, fachraumLimit, S, fixSlotRelax,
                    fixKannWegfallen: teilplanModus && !fixierteBehalten);

            // =====================================================
            // SPERRSLOTS (-3)
            // =====================================================
            TimeConstraint.AddBlockedSlots(model, x, blocks, slots, B, S, verbotMinus2Lehrer, fixSlotRelax,
                lehrerSperreEntfällt: lehrer => Entfällt(ProbenRegel.LehrerSperren, lehrer),
                klassenSperrenEntfallen: Entfällt(ProbenRegel.KlassenSperren),
                unterrichtSperreEntfällt: unr => Entfällt(ProbenRegel.UnterrichtSperren, UNrName(unr)));

            // Fix-Relax (FR-3): Was die drei Helfer oben dulden, nur zählen – mit
            // denselben Bedingungen wie dort. Ohne Fixierungskonflikt bleibt alles 0.
            if (fixRelax)
                ZähleHelferDuldungen();

            void ZähleHelferDuldungen()
            {
                for (int s = 0; s < S; s++)
                {
                    var fixInSlot = Enumerable.Range(0, B).Where(b => fixSlot[b, s]).ToList();
                    if (fixInSlot.Count == 0) continue;

                    // Klassenkollision zwischen zwei Fixierungen (ClassConstraint, Ausnahme c)
                    for (int i = 0; i < fixInSlot.Count; i++)
                        for (int j = i + 1; j < fixInSlot.Count; j++)
                        {
                            int b1 = fixInSlot[i], b2 = fixInSlot[j];
                            string kkk1 = (blocks[b1].KKK ?? "").Trim(), kkk2 = (blocks[b2].KKK ?? "").Trim();
                            if (!string.IsNullOrEmpty(kkk1) && kkk1 == kkk2) continue;
                            string wg1 = (blocks[b1].WochenGruppe ?? "").Trim(), wg2 = (blocks[b2].WochenGruppe ?? "").Trim();
                            if ((wg1 == "A" && wg2 == "B") || (wg1 == "B" && wg2 == "A")) continue;
                            var gemeinsam = _klassenGruppen.AtomeDesBlocks(blocks[b1])
                                .Intersect(_klassenGruppen.AtomeDesBlocks(blocks[b2])).ToList();
                            if (gemeinsam.Count == 0) continue;
                            Gelockert("Klassen-Kollision",
                                $"{string.Join("/", gemeinsam)}, {SlotText(s)}: UNr {blocks[b1].UNr}/{blocks[b2].UNr}");
                        }

                    // Sperre (TimeConstraint): fixierte Stunde in einem gesperrten Slot
                    foreach (int b in fixInSlot)
                    {
                        var gesperrt = new List<string>();
                        if (ZeitwunschUnterricht.Gesperrt(slots[s], blocks[b], verbotMinus2Lehrer))
                            gesperrt.Add($"ZWU ({ZeitwunschUnterricht.Wert(slots[s], blocks[b])})");
                        foreach (var t in blocks[b].Teile)
                        {
                            if (slots[s].LehrerWunsch.TryGetValue(t.Lehrer, out int lw) &&
                                (lw == -3 || (verbotMinus2Lehrer && lw == -2)))
                                gesperrt.Add($"{t.Lehrer} ({lw})");
                            foreach (var k in t.Klassen)
                            {
                                if (AusnahmenZwk.Aktuell.IstIgnoriert(blocks[b], k)) continue;
                                if (slots[s].KlassenWunsch.TryGetValue(k, out int kw) && kw == -3)
                                    gesperrt.Add($"{k} (-3)");
                            }
                        }
                        if (gesperrt.Count > 0)
                            Gelockert("Sperre ZWL/ZWK/ZWU",
                                $"UNr {blocks[b].UNr}, {SlotText(s)}: {string.Join(", ", gesperrt.Distinct())}");
                    }

                    // Fachraum (RoomConstraint): fixierter Bedarf allein über dem Limit,
                    // je Wochenzweig wie dort (A = alle außer B-Woche, B = alle außer
                    // A-Woche). Ohne A/B-Unterricht sind beide Zweige gleich: einmal zählen.
                    if (fachraumLimit != null)
                        foreach (var fg in fachraumLimit)
                        {
                            var mitBedarf = fixInSlot.Where(b => blocks[b].FachraumBedarf(fg.Key) > 0).ToList();
                            if (mitBedarf.Count == 0) continue;
                            bool mitAB = mitBedarf.Any(b => (blocks[b].WochenGruppe ?? "") is "A" or "B");
                            foreach (var (woche, ohne) in mitAB ? new[] { ("A", "B"), ("B", "A") } : new[] { ("", "") })
                            {
                                int fixBedarf = mitBedarf
                                    .Where(b => ohne == "" || (blocks[b].WochenGruppe ?? "") != ohne)
                                    .Sum(b => blocks[b].FachraumBedarf(fg.Key));
                                if (fixBedarf > fg.Value)
                                    Gelockert("Fachraum",
                                        $"{fg.Key}, {SlotText(s)}" + (woche == "" ? "" : $" (Woche {woche})") +
                                        $": {fixBedarf} fixiert, Limit {fg.Value}");
                            }
                        }
                }
            }

            // =====================================================
            // FREIE TAGE CONSTRAINT
            // =====================================================
            FreeDayConstraint.Add(model, x, free, blocks, slots, lehrerListe, tageListe, B);
            FreeHourConstraint.Add(model, x, freeBand, blocks, slots, lehrerListe, tageListe, freieStundenBereich, B);

            // =====================================================
            // DOPPELSTUNDENVARIABLEN  (UNr-übergreifend je (Klasse, Fach))
            // Doppelstunde ist jetzt Eigenschaft der (Klasse, Fach)-Gruppe,
            // nicht mehr einer einzelnen UNr. A/B-Wochen sind zweispurig
            // getrennt (A+B bilden nie gemeinsam eine Doppelstunde), KKK-
            // parallele Blöcke im selben Slot zählen als eine Stunde. Siehe
            // DoppelGruppen.cs. g.D[s] ersetzt das frühere d[b,s].
            // =====================================================
            var doppelG = DoppelGruppen.Baue(model, x, blocks, slots);

            // Physisch unmögliche Doppelstunden-Mindestforderungen wurden in
            // DoppelGruppen auf 0 gekappt (Einzelstunde / KKK-paralleles Band).
            // Einmal pro Lauf und nur im echten Grundmodell (tauschKey == null)
            // ausgeben, damit der Nutzer eine solche Datenlage bemerkt.
            if (tauschKey == null && duldungenZählen == null && einzelProbe == null && !_doppelKappungGeloggt && doppelG.Warnungen.Count > 0)
            {
                _doppelKappungGeloggt = true;
                foreach (var w in doppelG.Warnungen)
                    log?.Invoke($"  ⚠ Doppelstunden-Kappung: {w}");
            }

            // =====================================================
            // GROSSE PAUSEN: Doppelstunden nicht über Pause
            // Für Blöcke ohne (E): d[b,s] = 0 wenn s→s+1 eine große Pause überschreitet
            // =====================================================
            if (grossePausen != null && grossePausen.Count > 0 && !Entfällt(ProbenRegel.GrossePausen))
            {
                foreach (var g in doppelG.Gruppen)
                {
                    if (g.DoppelÜberPauseErlaubt) continue; // (E) = OR über die Mitglieder

                    for (int s = 0; s < S - 1; s++)
                    {
                        if (g.D[s] == null) continue;

                        int stundeVon = slots[s].Stunde;
                        int stundeNach = slots[s + 1].Stunde;

                        bool istPause = grossePausen.Any(p =>
                            p.stundeVor == stundeVon && p.stundeNach == stundeNach);
                        if (!istPause) continue;

                        // Fix-Relax: Doppelstunde über der Pause ist fixierungs-
                        // bedingt -> dulden, wenn Mitglieder derselben Woche Slot s
                        // UND Slot s+1 per FixUNrn belegen. A-Woche in s und B-Woche
                        // in s+1 bilden keine Doppelstunde.
                        if (fixRelax &&
                            ((g.SpurA.Any(b => fixSlot[b, s]) && g.SpurA.Any(b => fixSlot[b, s + 1])) ||
                             (g.HatABTrennung &&
                              g.SpurB.Any(b => fixSlot[b, s]) && g.SpurB.Any(b => fixSlot[b, s + 1]))))
                        {
                            Gelockert("Doppelstunde über große Pause",
                                $"{g.Klasse} {g.Fach}, {SlotText(s)}/{slots[s + 1].Stunde}");
                            continue;
                        }

                        model.Add(g.D[s] == 0);
                    }
                }
            }

            // Dopp.Std.-Minimum je UNr (aus eigenen Stunden). Fix-Relax senkt es
            // nur so weit, wie die Fixierungen der UNr es unerreichbar machen.
            var (eigenMin, eigenFixPaare, eigenGesenkt) = BestimmeEigeneMinima(
                doppelG, blocks, slots, fixSlot, fixRelax, grossePausen, verbotSpäteDoppel, verbotMinus2Lehrer);
            for (int b = 0; b < B; b++)
                if (eigenGesenkt[b])
                    Gelockert("Doppelstunden-Minimum",
                        $"UNr {blocks[b].UNr}: {doppelG.EigenMinimum[b]} → {eigenMin[b]}");

            foreach (var g in doppelG.Gruppen)
            {
                // "Fächer beliebig oft am Tag": auch die Doppelstunden-Min/Max-
                // Vorgaben dieser Fächer werden NICHT erzwungen.
                if (FachBeliebigOft(g.Fach)) continue;
                if (Entfällt(ProbenRegel.Doppelstunden)) continue;

                // Fix-Relax: sind ALLE Mitglieder vollständig (oder über-)
                // fixiert, ist die Doppelstunden-Struktur der Gruppe allein
                // durch die Fixierung bestimmt -> Min/Max überspringen.
                if (fixRelax && g.Mitglieder.All(b => fixSlotAnzahl[b] >= blocks[b].Wst))
                {
                    // Zählen nur, wenn die fixierten Stunden Min oder Max verletzen –
                    // sonst ist das Überspringen ohne Wirkung (D[s] folgt aus x).
                    int fixPaareVoll = 0, dAnz = 0;
                    for (int s = 0; s < S - 1; s++)
                    {
                        if (g.D[s] is null) continue;
                        dAnz++;
                        bool aFix = g.SpurA.Any(b => fixSlot[b, s]) && g.SpurA.Any(b => fixSlot[b, s + 1]);
                        bool bFix = g.HatABTrennung &&
                                    g.SpurB.Any(b => fixSlot[b, s]) && g.SpurB.Any(b => fixSlot[b, s + 1]);
                        if (aFix || bFix) fixPaareVoll++;
                    }
                    if (dAnz > 0 && (fixPaareVoll < g.MinDoppel || fixPaareVoll > g.MaxDoppel))
                        Gelockert("Doppelstunden (vollständig fixiert)",
                            $"{g.Klasse} {g.Fach}: {fixPaareVoll} Doppelstunde(n), erlaubt {g.MinDoppel}–{g.MaxDoppel}");
                    continue;
                }

                // Aggregierte Vorgaben: Min = min, Max = max bzw. Summe der
                // eigenen Minima (siehe DoppelGruppen).
                int minD = g.MinDoppel;
                int maxD = g.MaxDoppel;

                // Fix-Relax: verhindern die Fixierungen einer UNr deren eigene
                // Doppelstunde, kann auch die Gruppe nicht mehr verlangen.
                if (fixRelax && g.Mitglieder.Any(b => eigenGesenkt[b]))
                    minD = Math.Min(minD, g.Mitglieder.Sum(b => eigenMin[b]));

                // Fix-Relax: bilden fixierte Stunden allein schon mehr
                // Doppelstunden als erlaubt, wird das Maximum genau auf diese
                // Zahl angehoben – dazu kommen nur die Doppelstunden, die andere
                // UNrn der Gruppe für ihr eigenes Minimum noch brauchen. Weitere
                // (nicht fixierte) Doppelstunden bleiben verboten.
                if (fixRelax)
                {
                    int fixPaare = 0;
                    for (int s = 0; s < S - 1; s++)
                    {
                        if (g.D[s] is null) continue;
                        bool aFix = g.SpurA.Any(b => fixSlot[b, s]) && g.SpurA.Any(b => fixSlot[b, s + 1]);
                        bool bFix = g.HatABTrennung &&
                                    g.SpurB.Any(b => fixSlot[b, s]) && g.SpurB.Any(b => fixSlot[b, s + 1]);
                        if (aFix || bFix) fixPaare++;
                    }
                    int bedarf = fixPaare +
                        g.Mitglieder.Sum(b => Math.Max(0, eigenMin[b] - eigenFixPaare[b]));
                    if (bedarf > maxD)
                    {
                        Gelockert("Doppelstunden-Maximum", $"{g.Klasse} {g.Fach}: {bedarf} statt höchstens {maxD}");
                        maxD = bedarf;
                    }
                }

                var dVars = new List<BoolVar>();
                for (int s = 0; s < S - 1; s++)
                    if (g.D[s] != null) dVars.Add(g.D[s]);
                if (dVars.Count == 0) continue;

                if (teilplanModus && minD > 0)
                {
                    // Untergrenze nur, wenn mind. ein Mitglied der Gruppe platziert
                    // ist; ist die ganze Gruppe fallengelassen, darf minD nicht
                    // erzwungen werden. gruppePlatziert = OR der platziert-Flags.
                    var platzFlags = g.Mitglieder
                        .Select(b => platziert[blocks[b].UNr])
                        .Distinct()
                        .ToList();
                    if (platzFlags.Count == 1)
                    {
                        model.Add(LinearExpr.Sum(dVars) >= minD)
                             .OnlyEnforceIf(platzFlags[0]);
                    }
                    else
                    {
                        var gruppePlatziert = model.NewBoolVar($"grpplatz_{g.Klasse}_{g.Fach}");
                        foreach (var p in platzFlags) model.Add(gruppePlatziert >= p);
                        model.Add(gruppePlatziert <= LinearExpr.Sum(platzFlags));
                        model.Add(LinearExpr.Sum(dVars) >= minD)
                             .OnlyEnforceIf(gruppePlatziert);
                    }
                }
                else
                    model.Add(LinearExpr.Sum(dVars) >= minD);

                model.Add(LinearExpr.Sum(dVars) <= maxD);
            }

            // Teilen sich mehrere UNrn Klasse und Fach, muss jede ihr Minimum aus
            // EIGENEN Stunden erfüllen. Im Teilplan nur, wenn sie verplant ist.
            for (int b = 0; b < B; b++)
                if (doppelG.EigenNötig(b) && !Entfällt(ProbenRegel.Doppelstunden))
                    DoppelGruppen.FordereEigene(model, x, slots, b, eigenMin[b],
                        teilplanModus ? platziert[blocks[b].UNr] : null);

            // =====================================================
            // VERBOT SPÄTE DOPPELSTUNDEN
            // Falls aktiviert: keine Doppelstunden ab Stunde 6/7
            // Stunde 5/6 bleibt weiterhin erlaubt
            // =====================================================
            if (verbotSpäteDoppel && !Entfällt(ProbenRegel.SpäteDoppel))
            {
                foreach (var g in doppelG.Gruppen)
                {
                    for (int s = 0; s < S - 1; s++)
                    {
                        if (g.D[s] == null) continue;
                        if (slots[s].Stunde < PlanBewertung.ErsteSpaeteStunde) continue;

                        // Ausnahme (pragmatisch): beide Slots per FixUNrn durch
                        // Mitglieder dieser Gruppe belegt -> vom Anwender bewusst
                        // gesetzte (ggf. UNr-übergreifende) Doppelstunde, Verbot aus.
                        bool beideFixiert =
                            g.Mitglieder.Any(b => slots[s    ].FixUNrn.Contains(blocks[b].UNr)) &&
                            g.Mitglieder.Any(b => slots[s + 1].FixUNrn.Contains(blocks[b].UNr));
                        if (beideFixiert) continue;

                        model.Add(g.D[s] == 0);
                    }
                }
            }

            // =====================================================
            // KEINE 3 STUNDEN HINTEREINANDER
            // ("Fächer beliebig oft am Tag" sind ausgenommen; die Regel zur
            // großen Pause oben gilt für sie weiter, außer mit "(E)")
            // =====================================================
            for (int b = 0; b < B; b++)
            {
                if (BlockBeliebigOft(blocks[b]) || Entfällt(ProbenRegel.DreiInFolge)) continue;
                for (int s = 0; s < S - 2; s++)
                    if (slots[s].WTag == slots[s + 1].WTag &&
                        slots[s].WTag == slots[s + 2].WTag &&
                        slots[s].Stunde + 1 == slots[s + 1].Stunde &&
                        slots[s].Stunde + 2 == slots[s + 2].Stunde)
                    {
                        // Fix-Relax: sind alle drei Slots für diesen Block
                        // fixiert, ist der Dreierblock fixierungsbedingt -> dulden.
                        if (fixRelax && fixSlot[b, s] && fixSlot[b, s + 1] && fixSlot[b, s + 2])
                        {
                            Gelockert("3 in Folge", $"UNr {blocks[b].UNr}, {SlotText(s)}–{slots[s + 2].Stunde}");
                            continue;
                        }
                        model.Add(x[b, s] + x[b, s + 1] + x[b, s + 2] <= 2);
                    }
            }

            // =====================================================
            // SPÄTE PÄDAGOGISCHE EINHEITEN
            // =====================================================
            var badEinheiten = PlanBewertung.SolverSpaetePaedEinheiten(model, x, blocks, slots);

            // Harte Sperre "Verbot Bad units": für Lehrer mit gesetztem Flag im
            // Sheet StD dürfen keine späten päd. Einheiten entstehen. Die Menge
            // stammt aus den ohnehin durchgereichten Stammdaten.
            var verbotBadUnitsLehrer = lehrerStammdaten == null
                ? new HashSet<string>()
                : new HashSet<string>(lehrerStammdaten
                    .Where(kv => kv.Value != null && kv.Value.VerbotBadUnits &&
                                 !Entfällt(ProbenRegel.BadUnits, kv.Key))
                    .Select(kv => kv.Key));
            if (verbotBadUnitsLehrer.Count > 0)
                PlanBewertung.AddVerbotBadUnits(model, x, blocks, slots, verbotBadUnitsLehrer);

            // =====================================================
            // TAGESREGEL (max 2 Stunden pro Block pro Tag)
            // =====================================================
            // TAGESREGEL
            // - maxD=0 und Wst>=2: max 1 Stunde pro Tag (Einzelstunden an verschiedenen Tagen)
            // - sonst: max 2 Stunden pro Tag
            // =====================================================
            var tage = slots.Select(z => z.WTag).Distinct();

            foreach (var tag in tage)
            {
                var daySlots = slots
                    .Select((z, i) => new { z, i })
                    .Where(z => z.z.WTag == tag)
                    .OrderBy(z => z.z.Stunde)
                    .ToList();

                for (int b = 0; b < B; b++)
                {
                    if (BlockBeliebigOft(blocks[b])) continue; // "beliebig oft am Tag"
                    if (Entfällt(ProbenRegel.Tagesregel)) continue;
                    int maxD = blocks[b].Teile.Max(t => t.MaxDoppel);
                    // "höchstens 1 am Tag" folgt aus der Spalte Dopp.Std. und
                    // entfällt in der Einzelprüfung zusammen mit ihr.
                    int limit = (maxD == 0 && blocks[b].Wst >= 2 && !Entfällt(ProbenRegel.Doppelstunden)) ? 1 : 2;
                    // Fix-Relax: mehr fixierte Stunden des Blocks am Tag als
                    // erlaubt -> genau diese dulden, aber keine weitere.
                    if (fixRelax)
                    {
                        int fixAmTag = daySlots.Count(z => fixSlot[b, z.i]);
                        if (fixAmTag > limit)
                        {
                            Gelockert("Tagesregel", $"UNr {blocks[b].UNr}, {tag}: {fixAmTag} fixiert, höchstens {limit}");
                            limit = fixAmTag;
                        }
                    }
                    model.Add(LinearExpr.Sum(daySlots.Select(z => x[b, z.i])) <= limit);
                }
            }

            // =====================================================
            // FACH PRO KLASSE PRO TAG MAX 2 (nur wenn Doppelstunde)
            // Sonst max 1 Vorkommen pro Tag.
            // Modellierung: Sum(x) <= 1 + hatDoppel
            //   wobei hatDoppel = 1 gdw. an dem Tag mind. eine Doppelstunde
            //   eines Blocks mit (klasse,fach) existiert (d[b, s] = 1).
            // =====================================================
            var fachKlasseMap = new Dictionary<(string klasse, string fach), HashSet<int>>();

            for (int b = 0; b < B; b++)
                foreach (var t in blocks[b].Teile)
                    foreach (var k in t.Klassen)
                    {
                        var key = (k, t.Fach);
                        if (!fachKlasseMap.ContainsKey(key)) fachKlasseMap[key] = new HashSet<int>();
                        fachKlasseMap[key].Add(b); // HashSet verhindert Duplikate
                    }

            foreach (var tag in tage)
            {
                var daySlots = slots
                    .Select((z, i) => new { z, i })
                    .Where(z => z.z.WTag == tag)
                    .Select(z => z.i)
                    .ToList();
                var daySlotsSet = new HashSet<int>(daySlots);

                foreach (var kv in fachKlasseMap)
                {
                    if (FachBeliebigOft(kv.Key.fach)) continue; // "beliebig oft am Tag"
                    if (Entfällt(ProbenRegel.FachProKlasseTag)) continue;
                    var vars = BaueFachKlasseTagVars(model, x, blocks, kv.Value, daySlots, $"fpkt_{tag}_{kv.Key.klasse}_{kv.Key.fach}");

                    // Doppelstunden dieser (klasse,fach) an diesem Tag: jetzt
                    // UNr-übergreifend aus der Gruppe. Genau hier entsteht die
                    // gewünschte Konsistenz zur "gleiche Fächer nicht mehrmals am
                    // Tag"-Logik: zwei benachbarte Einzelstunden desselben Fachs
                    // aus zwei UNrn werden als erlaubte Doppelstunde erkannt.
                    var gFpkt = doppelG.Finde(kv.Key.klasse, kv.Key.fach);
                    var doppelVars = new List<BoolVar>();
                    if (gFpkt != null)
                        foreach (var s in daySlots)
                        {
                            if (s + 1 >= S) continue;
                            if (!daySlotsSet.Contains(s + 1)) continue;
                            if (gFpkt.D[s] == null) continue;
                            doppelVars.Add(gFpkt.D[s]);
                        }

                    // hatDoppel = OR(doppelVars)
                    var hatDoppel = model.NewBoolVar($"hatDoppel_{kv.Key.klasse}_{kv.Key.fach}_{tag}");
                    if (doppelVars.Count > 0)
                    {
                        // hatDoppel >= jede einzelne doppelVar  → wenn irgendeine 1, dann hatDoppel 1
                        foreach (var dv in doppelVars)
                            model.Add(hatDoppel >= dv);
                        // hatDoppel <= Sum(doppelVars)  → wenn alle 0, dann hatDoppel 0
                        model.Add(hatDoppel <= LinearExpr.Sum(doppelVars));
                    }
                    else
                    {
                        model.Add(hatDoppel == 0);
                    }

                    // Fix-Relax: liegen schon fixierte Stunden dieses Fachs in
                    // der Klasse >= 2-mal am Tag, werden genau diese geduldet
                    // (Sum(x) <= Fix-Anzahl) – eine zusätzliche, nicht fixierte
                    // Stunde desselben Fachs bleibt verboten.
                    int fixOcc = fixRelax
                        ? ZähleFixOccFachKlasseTag(blocks, kv.Value, daySlots, fixSlot)
                        : 0;
                    if (fixOcc >= 2)
                    {
                        model.Add(LinearExpr.Sum(vars) <= fixOcc);

                        // Nur als Lockerung zählen, wenn die fixierten Stunden
                        // nicht ohnehin eine erlaubte Doppelstunde bilden.
                        bool fixDoppel = gFpkt != null && daySlots.Any(s =>
                            s + 1 < S && daySlotsSet.Contains(s + 1) && gFpkt.D[s] is not null &&
                            ((gFpkt.SpurA.Any(b => fixSlot[b, s]) && gFpkt.SpurA.Any(b => fixSlot[b, s + 1])) ||
                             (gFpkt.HatABTrennung &&
                              gFpkt.SpurB.Any(b => fixSlot[b, s]) && gFpkt.SpurB.Any(b => fixSlot[b, s + 1]))));
                        if (fixOcc > 2 || !fixDoppel)
                            Gelockert("Fach pro Klasse pro Tag", $"{kv.Key.klasse} {kv.Key.fach}, {tag}: {fixOcc}×");
                    }
                    else
                    {
                        // Sum(x) <= 1 + hatDoppel
                        model.Add(LinearExpr.Sum(vars) <= 1 + hatDoppel);
                    }
                }
            }

            // =====================================================
            // FÄCHER-DOPPELSTD. NICHT AM SELBEN TAG (weich, pro Klasse)
            // PM-Zeile "Fächer-Doppelstd. nicht am selben Tag" (Spalte B:
            // z.B. "Sp, Ku"). Pro Klasse und Tag soll höchstens EINES der
            // gelisteten Fächer eine Doppelstunde haben. Jedes weitere gelistete
            // Fach mit Doppelstunde am selben Tag (derselben Klasse) wird bestraft.
            //
            // Modellierung: pro (Klasse, gelistetes Fach, Tag) ein hatDoppel-OR
            // (analog oben). Pro (Klasse, Tag) erzeugen wir dann Überschuss-Bools
            //   v_i (i = 2 .. #Gruppe), erzwungen auf 1, sobald mind. i der
            //   gelisteten Fächer an dem Tag eine Doppelstunde haben:
            //       Sum(hatDoppelGruppe) - (i-1) <= |Gruppe| * v_i
            // Die Summe der v_i über eine (Klasse,Tag) ist damit im Optimum genau
            // max(0, Anzahl-1) — also die Zahl der "zu viel" gelegten Doppelstunden.
            // Diese Bools werden im Ziel mit strafeDoppelSelberTag bestraft.
            // =====================================================
            var doppelSelberTagVars = new List<BoolVar>();
            var dstFaecher = doppelSelberTagFaecher
                ?? new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);

            if (dstFaecher.Count > 0 && strafeDoppelSelberTag != 0)
            {
                var klassenListe = fachKlasseMap.Keys
                    .Select(k => k.klasse)
                    .Distinct()
                    .ToList();

                foreach (var tag in tage)
                {
                    var daySlots = slots
                        .Select((z, i) => new { z, i })
                        .Where(z => z.z.WTag == tag)
                        .Select(z => z.i)
                        .ToList();
                    var daySlotsSet = new HashSet<int>(daySlots);

                    foreach (var klasse in klassenListe)
                    {
                        // Pro gelistetem Fach dieser Klasse: hatDoppel = OR der d[b,s]
                        // an diesem Tag (nur Fächer, die es in der Klasse gibt).
                        var hatDoppelGruppe = new List<BoolVar>();

                        foreach (var fach in dstFaecher)
                        {
                            if (!fachKlasseMap.TryGetValue((klasse, fach), out var bloeckeDesFachs))
                                continue;

                            var gDst = doppelG.Finde(klasse, fach);
                            var doppelVars = new List<BoolVar>();
                            if (gDst != null)
                                foreach (var s in daySlots)
                                {
                                    if (s + 1 >= S) continue;
                                    if (!daySlotsSet.Contains(s + 1)) continue;
                                    if (gDst.D[s] == null) continue;
                                    doppelVars.Add(gDst.D[s]);
                                }

                            if (doppelVars.Count == 0) continue; // Fach an dem Tag gar nicht als Doppel möglich

                            var hatDoppel = model.NewBoolVar($"dst_hat_{klasse}_{fach}_{tag}");
                            foreach (var dv in doppelVars)
                                model.Add(hatDoppel >= dv);
                            model.Add(hatDoppel <= LinearExpr.Sum(doppelVars));
                            hatDoppelGruppe.Add(hatDoppel);
                        }

                        // Erst ab zwei möglichen gelisteten Fächern kann überhaupt
                        // ein Konflikt am selben Tag entstehen.
                        if (hatDoppelGruppe.Count < 2) continue;

                        int g = hatDoppelGruppe.Count;
                        var summe = LinearExpr.Sum(hatDoppelGruppe);
                        for (int i = 2; i <= g; i++)
                        {
                            var vi = model.NewBoolVar($"dst_ueber_{klasse}_{tag}_{i}");
                            // Sum - (i-1) <= g * vi  → Sum >= i erzwingt vi = 1;
                            // andernfalls bleibt vi frei und wird im Ziel auf 0 gedrückt.
                            model.Add(summe - (i - 1) <= g * vi);
                            doppelSelberTagVars.Add(vi);
                        }
                    }
                }
            }

            // =====================================================
            // VBER IN DER 1. STUNDE nur mit Unterricht derselben Lehrkraft in der
            // 2. Stunde (VberErsteStunde.cs, immer hart). Fix-Relax duldet fixierte
            // Vber-Stunden ohne Unterricht danach, soweit nötig (Schritt 1);
            // „Lösung verbessern“ duldet den Stand des Ausgangsplans.
            // =====================================================
            var duldVberErsteVars = new List<BoolVar>();
            if (VberErsteStundeGilt(blocks, slots))
                new VberErsteStunde(blocks, slots).BaueModell(model, x,
                    entfällt: Entfällt(ProbenRegel.VberErsteStunde),
                    ausgangsplan: lnsLauf?.Ausgangsplan,
                    duldung: fixRelax ? duldVberErsteVars : null,
                    gelockert: wo => Gelockert(VberErsteStunde.Name, wo));

            // =====================================================
            // BEREITSCHAFTEN IN DER 1. STUNDE (PM, siehe Bereitschaft.cs)
            // Mindestzahl hart nur mit „hart“ = ja. Im Teilplan bleibt es bei der
            // Strafe: Fällt eine UV-/Vber-Zeile weg, wäre er sonst unlösbar. Die
            // Höchstzahl Vber je Lehrkraft gilt immer.
            // Fix-Relax duldet so viele leere Plätze, wie allein die Fixierungen
            // verursachen. „Lösung verbessern“ duldet den Stand des Ausgangsplans.
            // =====================================================
            var bereitschaftPlan = new BereitschaftsPlan(BereitschaftImLauf, blocks, slots);
            LinearExpr? bereitschaftStrafe = null;
            if (bereitschaftPlan.Aktiv)
            {
                bool mindestzahl = BereitschaftImLauf.Hart && !teilplanModus && !Entfällt(ProbenRegel.Bereitschaft);
                int geduldetFehlend = mindestzahl && fixRelax && lnsLauf == null
                    ? bereitschaftPlan.VerlustDurchFixierungen(_klassenGruppen, verbotMinus2Lehrer) : 0;
                if (geduldetFehlend > 0)
                    Gelockert(Bereitschaft.Name,
                        $"{geduldetFehlend} von {bereitschaftPlan.Plätze} Plätzen durch Fixierungen nicht zu füllen");
                bereitschaftStrafe = bereitschaftPlan.BaueModell(model, x,
                    mindestzahl: mindestzahl,
                    höchstzahl: !Entfällt(ProbenRegel.VberHöchstzahl),
                    ausgangsplan: lnsLauf?.Ausgangsplan,
                    erlaubteFehlende: geduldetFehlend);
            }

            // =====================================================
            // ZIELFUNKTION
            // =====================================================
            var earlyVars = new List<BoolVar>();
            var lateVars = new List<BoolVar>();

            foreach (var g in doppelG.Gruppen)
                for (int s = 0; s < S - 1; s++)
                {
                    if (g.D[s] == null) continue;
                    if (slots[s].Stunde <= 5) earlyVars.Add(g.D[s]);
                    else lateVars.Add(g.D[s]);
                }

            var freeRewardVars = new List<BoolVar>();
            var ausgeschlossen = nichtFreieTage ?? new HashSet<string>();
            for (int l = 0; l < lehrerListe.Count; l++)
                for (int day = 0; day < tageListe.Count; day++)
                    if (!ausgeschlossen.Contains(tageListe[day]))
                        freeRewardVars.Add(free[l, day]);

            // Freie Stunden (Teilband) mit derselben Gewichtung (gewichtFrei)
            // belohnen — aber nur fuer Lehrer, die tatsaechlich ein Band
            // gewuenscht haben (sonst waeren die Variablen bedeutungslos).
            if (extraFreieStunden != null && extraFreieStunden.Count > 0)
                for (int l = 0; l < lehrerListe.Count; l++)
                {
                    if (!extraFreieStunden.ContainsKey(lehrerListe[l])) continue;
                    for (int day = 0; day < tageListe.Count; day++)
                        if (!ausgeschlossen.Contains(tageListe[day]))
                            freeRewardVars.Add(freeBand[l, day]);
                }

            // =====================================================
            // HOHLSTUNDEN-VARIABLEN
            // Verplante Vber-Stunden zählen als Hohlstunden, auch am Rand des Tages
            // (Hohlstunden.cs, VH 577–579).
            // Für jeden Lehrer, jeden Tag: Hohlstunden = Slots ohne Unterricht
            // zwischen erstem und letztem Unterrichtsslot des Tages
            // =====================================================
            var hohlVars = new List<BoolVar>();
            var doppelHohlVars = new List<BoolVar>();
            var dreifachHohlVars = new List<BoolVar>();
            var stdFolgeVars = new List<BoolVar>();
            var einzelVars = new List<BoolVar>();

            // Fix-Relax: geduldete Verstöße, die sich vielleicht durch geschicktes
            // Legen der nicht fixierten Stunden vermeiden lassen. Sie werden hier
            // gesammelt; Schritt 1 vor der eigentlichen Suche bestimmt, wie viele
            // davon mindestens nötig sind, mehr sind danach verboten.
            var duldDoppelHohlVars = new List<BoolVar>();
            var duldDreifachHohlVars = new List<BoolVar>();
            var duldStdTagVars = new List<BoolVar>();
            var duldHohlWocheVars = new List<IntVar>();

            lehrerStammdaten = lehrerStammdaten ?? new Dictionary<string, LehrerStammdaten>();

            // Nur berechnen wenn mindestens ein Strafwert != 0 ODER irgendein
            // Lehrer eine HARTE Regel hat (Sheet StD, Spalten "... hart").
            // Ohne den zweiten Teil wuerde ein Strafgewicht 0 in PM die harten
            // Regeln stillschweigend mit abschalten — die Flags saehen dann
            // aus, als wuerden sie einfach nicht wirken.
            bool harteRegelnVorhanden = lehrerStammdaten.Values.Any(s => s != null && s.HatHarteRegel);
            bool hohlstundenAktiv = strafeHohl != 0 || strafeDoppelHohl != 0 ||
                                    strafeDreifachHohl != 0 || strafeStdFolge != 0 ||
                                    strafeEinzel != 0 || harteRegelnVorhanden;

            // NuHo-Strafe: fehlende nutzbare Hohlstunden der Lehrkräfte mit Vber.
            // Zählung und Formel stehen in NuHoAnalyse (eine Definition für
            // Auswertung und Suche). Slot-Index -> „ist NuHo“-Variablen.
            bool nuHoImZiel = NuHoAnalyse.ImZiel(nuHoSollwert, strafeNuHo, lehrerStammdaten);
            var nuHosJeSlot = new Dictionary<int, List<BoolVar>>();

            if (hohlstundenAktiv || nuHoImZiel)
            {
                for (int l = 0; l < lehrerListe.Count; l++)
                {
                    string lName = lehrerListe[l];
                    lehrerStammdaten.TryGetValue(lName, out var sd);
                    int? maxFolge = sd?.StdFolge;
                    // Wochen-Freibetrag fuer Hohlstunden (StD: HohlStdMax). Kein Limit -> 0.
                    int hohlFreibetrag = sd?.HohlStdMax ?? 0;

                    // Harte Regeln dieses Lehrers. Sie muessen unabhaengig von
                    // den Strafgewichten gebaut werden: die Variablen entstehen
                    // sonst nur, wenn die zugehoerige Strafe != 0 ist.
                    // Der Loader hat bereits sichergestellt, dass hohlHart nur
                    // gesetzt ist, wenn HohlStdMax auch einen Wert hat, und
                    // folgeHart nur bei vorhandener Std.Folge.
                    bool hohlHart     = (sd?.HohlWocheHart ?? false) && !Entfällt(ProbenRegel.HohlWoche, lName);
                    bool folgeHart    = (sd?.FolgeHart ?? false) && !Entfällt(ProbenRegel.Folge, lName);
                    bool stdTagHart   = (sd?.StdTagHart ?? false) && !Entfällt(ProbenRegel.StdTag, lName);
                    int? stdTagMin    = sd?.StdTagMin;
                    int? stdTagMax    = sd?.StdTagMax;
                    bool hatStdTagBereich = stdTagMax.HasValue;
                    bool doppelHart   = (sd?.DoppelHohlHart ?? false) && !Entfällt(ProbenRegel.DoppelHohl, lName);
                    bool dreifachHart = (sd?.DreifachHohlHart ?? false) && !Entfällt(ProbenRegel.DreifachHohl, lName);
                    bool nuHoLehrer   = nuHoImZiel && (sd?.VberWstd ?? 0) > 0;
                    // Sammelt ALLE einzelnen Hohlstunden-Variablen dieses Lehrers (ueber alle Tage),
                    // um spaeter die Wochensumme zu bilden und nur den Ueberschuss zu bestrafen.
                    var hohlVarsLehrer = new List<BoolVar>();
                    // Fix-Relax: Hohlstunden, die zwischen zwei FIXIERTEN Stunden
                    // desselben Tages liegen (fixierte Stunde davor UND danach).
                    // Nur relevant für "Hohlmax Woche hart".
                    var hohlVarsLehrerFixBegrenzt = new List<BoolVar>();

                    // Blöcke dieses Lehrers
                    var lehrerBlöcke = Enumerable.Range(0, B)
                        .Where(b => blocks[b].Teile.Any(t => t.Lehrer == lName))
                        .ToList();
                    if (lehrerBlöcke.Count == 0) continue;
                    // Nur Lehrkräfte mit verplanten Vber-Stunden bekommen die
                    // Formeln aus Hohlstunden.cs; für alle anderen bleibt das
                    // Modell, wie es war.
                    var unterrichtsBlöcke = lehrerBlöcke
                        .Where(b => !Hohlstunden.NurVber(blocks[b], lName)).ToList();
                    bool hatVber = unterrichtsBlöcke.Count < lehrerBlöcke.Count;

                    for (int dayIdx = 0; dayIdx < tageListe.Count; dayIdx++)
                    {
                        string tag = tageListe[dayIdx];

                        var tagesSlots = Enumerable.Range(0, S)
                            .Where(s => slots[s].WTag == tag)
                            .OrderBy(s => slots[s].Stunde)
                            .ToList();

                        if (tagesSlots.Count < 2) continue;

                        // Für jeden Slot: ist der Lehrer belegt (Unterricht oder Vber)?
                        // u[si] = 1 gdw. mindestens ein Block des Lehrers in diesem Slot
                        // Lineare Formulierung ohne AddMaxEquality:
                        // u[si] >= x[b,sIdx] für jeden Block b  (u=1 wenn irgendein Block belegt)
                        // u[si] <= Sum(x[b,sIdx])                (u=0 wenn kein Block belegt)
                        var u = new BoolVar[tagesSlots.Count];
                        for (int si = 0; si < tagesSlots.Count; si++)
                        {
                            int sIdx = tagesSlots[si];
                            u[si] = model.NewBoolVar($"u_{l}_{dayIdx}_{si}");

                            var blöckeInSlot = lehrerBlöcke.Select(b => x[b, sIdx]).ToList();
                            if (blöckeInSlot.Count == 0)
                            {
                                model.Add(u[si] == 0);
                                continue;
                            }
                            // u >= jeder einzelne Block
                            foreach (var bv in blöckeInSlot)
                                model.Add(u[si] >= bv);
                            // u <= Summe aller Blöcke
                            model.Add(LinearExpr.Sum(blöckeInSlot) >= u[si]);
                        }

                        int n = tagesSlots.Count;

                        // Fix-Relax: fu[si] = Lehrer hat in diesem Slot eine
                        // FIXIERTE Stunde (ohne Fix-Relax immer false).
                        var fu = new bool[n];
                        for (int si = 0; si < n; si++)
                            fu[si] = LehrerFix(lName, tagesSlots[si]);
                        int fixAnzahlTag = fu.Count(f => f);
                        bool FixVor(int si)  { for (int k = 0; k < si; k++) if (fu[k]) return true; return false; }
                        bool FixAb(int si)   { for (int k = si; k < n; k++) if (fu[k]) return true; return false; }

                        bool brauchtHohl = strafeHohl != 0 || hohlHart;
                        bool brauchtDrei = strafeDreifachHohl != 0 || dreifachHart;
                        bool brauchtDoppel = strafeDoppelHohl != 0 || doppelHart;
                        bool hohlMitVber = hatVber && (brauchtHohl || brauchtDoppel || brauchtDrei);

                        // "rest[si]"   = ab Index si hat der Lehrer an diesem Tag
                        //                noch Unterricht.
                        // "vorher[si]" = vor Index si (echt frueher) hatte er
                        //                schon Unterricht.
                        // Beide werden von der Hohlstunden-, der Dreifach-Regel
                        // und den NuHos gebraucht, deshalb hier einmal gemeinsam.
                        BoolVar[]? rest = null;
                        if (brauchtHohl || brauchtDrei || nuHoLehrer || hohlMitVber)
                        {
                            rest = new BoolVar[n];
                            rest[n - 1] = u[n - 1];
                            for (int si = n - 2; si >= 0; si--)
                            {
                                rest[si] = model.NewBoolVar($"rest_{l}_{dayIdx}_{si}");
                                model.Add(rest[si] >= u[si]);
                                model.Add(rest[si] >= rest[si + 1]);
                                model.Add(rest[si] <= u[si] + rest[si + 1]);
                            }
                        }

                        BoolVar[]? vorher = null;
                        if (brauchtHohl || nuHoLehrer || hohlMitVber)
                        {
                            vorher = new BoolVar[n];
                            vorher[0] = model.NewBoolVar($"vorher_{l}_{dayIdx}_0");
                            model.Add(vorher[0] == 0);
                            for (int si = 1; si < n; si++)
                            {
                                vorher[si] = model.NewBoolVar($"vorher_{l}_{dayIdx}_{si}");
                                model.Add(vorher[si] >= u[si - 1]);
                                model.Add(vorher[si] >= vorher[si - 1]);
                                model.Add(vorher[si] <= u[si - 1] + vorher[si - 1]);
                            }
                        }

                        // Lehrkraft mit verplanten Vber-Stunden: jede Vber-Stunde ist
                        // eine Hohlstunde, Doppel- und Dreifachhohlstunden sind Folgen
                        // davon. Harte Regeln, Strafen und Fix-Relax wie unten.
                        BoolVar[]? unterricht = null;
                        if (hatVber && (hohlMitVber || nuHoLehrer))
                            unterricht = Hohlstunden.BaueUnterricht(model, $"unt_{l}_{dayIdx}",
                                tagesSlots.Select(sIdx => unterrichtsBlöcke.Select(b => x[b, sIdx]).ToList()).ToList());
                        if (hohlMitVber)
                        {
                            var hohl = Hohlstunden.BaueSolver(
                                model, $"hohlV_{l}_{dayIdx}", u, unterricht!, vorher!, rest!);

                            // Fix-Relax: Diese Hohlstunde erzwingen die Fixierungen –
                            // eine fixierte Vber-Stunde oder eine freie Stunde
                            // zwischen fixierten.
                            bool FixHohl(int si) => fu[si]
                                ? !unterrichtsBlöcke.Any(b => fixSlot[b, tagesSlots[si]])
                                : FixVor(si) && FixAb(si + 1);

                            if (brauchtHohl)
                                for (int si = 0; si < n; si++)
                                {
                                    hohlVarsLehrer.Add(hohl[si]);
                                    if (hohlHart && FixHohl(si)) hohlVarsLehrerFixBegrenzt.Add(hohl[si]);
                                }

                            if (brauchtDoppel)
                                for (int si = 0; si + 1 < n; si++)
                                {
                                    var doppelVar = Hohlstunden.BaueDoppel(
                                        model, $"doppelhohlV_{l}_{dayIdx}_{si}", hohl, si);
                                    if (doppelHart && FixHohl(si) && FixHohl(si + 1))
                                    {
                                        Gelockert("Doppelhohlstunde hart",
                                            $"{lName}, {tag} Std. {slots[tagesSlots[si]].Stunde}–{slots[tagesSlots[si + 1]].Stunde} (durch Fixierungen)");
                                        duldDoppelHohlVars.Add(doppelVar);
                                    }
                                    else if (doppelHart) model.Add(doppelVar == 0);
                                    else doppelHohlVars.Add(doppelVar);
                                }

                            if (brauchtDrei)
                                for (int si = 0; si + 2 < n; si++)
                                {
                                    var dreiVar = Hohlstunden.BaueDreifach(
                                        model, $"dreihohlV_{l}_{dayIdx}_{si}", hohl, si);
                                    if (dreifachHart && FixHohl(si) && FixHohl(si + 1) && FixHohl(si + 2))
                                    {
                                        Gelockert("Dreifachhohlstunde hart",
                                            $"{lName}, {tag} ab Std. {slots[tagesSlots[si]].Stunde} (durch Fixierungen)");
                                        duldDreifachHohlVars.Add(dreiVar);
                                    }
                                    else if (dreifachHart) model.Add(dreiVar == 0);
                                    else dreifachHohlVars.Add(dreiVar);
                                }
                        }

                        // Ohne Vber-Stunden:
                        // Hohlstunde: si ist frei, und am selben Tag liegt davor
                        // IRGENDWO und danach IRGENDWO Unterricht.
                        //
                        // Frueher stand hier "u[si-1]=1 AND u[si]=0 AND u[si+1]=1",
                        // also nur die DIREKTEN Nachbarn. Damit zaehlte eine
                        // Luecke von zwei oder drei Stunden am Stueck als NULL
                        // Hohlstunden (bei si ist der rechte Nachbar leer, bei
                        // si+1 der linke). Folgen: "Hohlmax Woche hart" lief ins Leere
                        // — Sum(hohlVars) <= Max war mit 0 trivial erfuellt, der
                        // Solver meldete korrekt nichts — und "Strafe
                        // Hohlstunden" bestrafte nur isolierte Einzelluecken,
                        // waehrend PlanBewertung alle Lueckenstunden auswies. Die
                        // Zielfunktion optimierte also etwas anderes als die
                        // Bewertung anzeigte. Diese Formulierung ist identisch zu
                        // der in PlanBewertung (jede freie Stunde zwischen erster
                        // und letzter Stunde des Tages).
                        //
                        // Doppel- und Dreifachstrafe bleiben eigene Muster und
                        // kommen hinzu — genau wie PlanBewertung beides
                        // nebeneinander zaehlt (Zweierluecke = 2 Hohlstunden +
                        // 1 Doppelhohlstunde).
                        for (int si = 1; si < n - 1 && !hohlMitVber; si++)
                        {
                            // Bei hohlHart muessen die Variablen auch dann
                            // entstehen, wenn strafeHohl 0 ist — die Wochensumme
                            // unten baut auf ihnen auf.
                            if (brauchtHohl)
                            {
                                var hohlVar = model.NewBoolVar($"hohl_{l}_{dayIdx}_{si}");
                                model.Add(hohlVar >= vorher![si] + rest![si + 1] - u[si] - 1);
                                model.Add(hohlVar <= 1 - u[si]);
                                model.Add(hohlVar <= vorher![si]);
                                model.Add(hohlVar <= rest![si + 1]);
                                hohlVarsLehrer.Add(hohlVar); // pro Lehrer sammeln (Freibetrag s.u.)
                                if (hohlHart && !fu[si] && FixVor(si) && FixAb(si + 1))
                                    hohlVarsLehrerFixBegrenzt.Add(hohlVar);
                            }

                            // Doppelhohlstunde: si-1 und si beide leer, si-2 und si+1 belegt
                            if ((strafeDoppelHohl != 0 || doppelHart) && si >= 2)
                            {
                                var doppelVar = model.NewBoolVar($"doppelhohl_{l}_{dayIdx}_{si}");
                                model.Add(doppelVar >= u[si - 2] + u[si + 1] - u[si - 1] - u[si] - 1);
                                model.Add(doppelVar <= 1 - u[si - 1]);
                                model.Add(doppelVar <= 1 - u[si]);
                                model.Add(doppelVar <= u[si - 2]);
                                model.Add(doppelVar <= u[si + 1]);

                                // HART: das Muster verbieten. Ueber die
                                // >=-Zeile oben wird daraus
                                // u[si-2]+u[si+1]-u[si-1]-u[si] <= 1 — genau die
                                // Doppelhohlstunde. Dann ist die Strafvariable
                                // ohnehin immer 0, also gar nicht erst ins
                                // Objective haengen.
                                // Fix-Relax: Die Lücke liegt zwischen zwei fixierten
                                // Stunden des Tages -> dulden, soweit nötig (Schritt 1).
                                // Die Ränder dürfen auch nicht fixierte Stunden sein:
                                // Sie können die fixierte Lücke nur verkleinern.
                                if (doppelHart && !fu[si - 1] && !fu[si] && FixVor(si - 1) && FixAb(si + 1))
                                {
                                    Gelockert("Doppelhohlstunde hart",
                                        $"{lName}, {tag} Std. {slots[tagesSlots[si - 1]].Stunde}–{slots[tagesSlots[si]].Stunde} (zwischen Fixierungen)");
                                    duldDoppelHohlVars.Add(doppelVar);
                                }
                                else if (doppelHart) model.Add(doppelVar == 0);
                                else doppelHohlVars.Add(doppelVar);
                            }
                        }

                        // Nutzbare Hohlstunden (NuHo) der Lehrkräfte mit Vber
                        if (nuHoLehrer)
                        {
                            var nuHoStunden = tagesSlots.Select(ts => slots[ts].Stunde).ToArray();
                            // Vber-Stunden zählen auch am Rand des Tages.
                            for (int si = hatVber ? 0 : 1; si < (hatVber ? n : n - 1); si++)
                            {
                                var nuHoVar = NuHoAnalyse.BaueSolverNuHo(
                                    model, $"nuho_{l}_{dayIdx}_{si}", si, nuHoStunden, u, vorher!, rest!, maxFolge,
                                    unterricht);
                                if (nuHoVar is null) continue;
                                if (!nuHosJeSlot.TryGetValue(tagesSlots[si], out var nuHosHier))
                                    nuHosJeSlot[tagesSlots[si]] = nuHosHier = new List<BoolVar>();
                                nuHosHier.Add(nuHoVar);
                            }
                        }

                        // Dreifachhohlstunde-oder-mehr:
                        // dreiVar=1 gdw. eine Hohlfolge der Länge ≥3 BEGINNT bei si
                        //                d.h. u[si-1]=1 UND u[si]=u[si+1]=u[si+2]=0
                        // So werden auch 4-, 5-, 6-fach-Folgen als 1 Dreifach gezählt
                        // (sonst Bug: 4+ fach Hohlfolge feuert KEINE Strafe!).
                        // Pro Hohlfolge der Länge ≥3 wird genau eine dreiVar aktiv.
                        if (brauchtDrei && !hohlMitVber)
                        {
                            // "rest[si]" wird oben gemeinsam mit "vorher[si]"
                            // gebaut. Es wird hier gebraucht, weil eine
                            // Hohlstunde eine Luecke ZWISCHEN zwei Stunden ist.
                            // Die alte Formulierung verlangte nur eine belegte
                            // Stunde VOR der Luecke und feuerte damit auch, wenn
                            // der Tag des Lehrers einfach drei Stunden vor
                            // Schluss endete — das ist kein Loch, sondern
                            // Feierabend. Als Strafe fiel das nie auf, als hartes
                            // Constraint verbietet es dem Lehrer den frueheren
                            // Feierabend.
                            for (int si = 1; si + 2 < n; si++)
                            {
                                // Nach der Luecke muss noch Unterricht kommen.
                                // Liegt si+2 am Tagesende, gibt es kein "danach"
                                // mehr -> kein Loch, kein Constraint.
                                if (si + 3 >= n) break;

                                var dreiVar = model.NewBoolVar($"dreihohl_{l}_{dayIdx}_{si}");
                                model.Add(dreiVar >= u[si - 1] + rest![si + 3]
                                                     - u[si] - u[si + 1] - u[si + 2] - 1);
                                model.Add(dreiVar <= u[si - 1]);
                                model.Add(dreiVar <= rest![si + 3]);
                                model.Add(dreiVar <= 1 - u[si]);
                                model.Add(dreiVar <= 1 - u[si + 1]);
                                model.Add(dreiVar <= 1 - u[si + 2]);

                                // HART: keine Hohlfolge der Laenge >= 3 (die
                                // Formulierung faengt auch 4er, 5er ... ab).
                                // Fix-Relax: Die Lücke liegt zwischen zwei fixierten
                                // Stunden des Tages (fixiert irgendwo davor UND
                                // irgendwo danach) -> dulden, soweit nötig. Vorher
                                // musste die Stunde DIREKT davor fixiert sein; eine
                                // freie Stunde, die die Lücke vorn verkürzt, war
                                // dadurch verboten (hinten war sie erlaubt).
                                if (dreifachHart && !fu[si] && !fu[si + 1] && !fu[si + 2] && FixVor(si) && FixAb(si + 3))
                                {
                                    Gelockert("Dreifachhohlstunde hart",
                                        $"{lName}, {tag} ab Std. {slots[tagesSlots[si]].Stunde} (zwischen Fixierungen)");
                                    duldDreifachHohlVars.Add(dreiVar);
                                }
                                else if (dreifachHart) model.Add(dreiVar == 0);
                                else dreifachHohlVars.Add(dreiVar);
                            }
                        }

                        // Std./Tag: erlaubter Bereich Unterrichtsstunden pro Tag.
                        // Weiche Strafe (B) bestraft JEDEN Unterrichtstag ausserhalb
                        // [min,max]; "Std./Tag hart" macht daraus ein Constraint.
                        // Ohne Bereich (kein Wert in "Std./Tag") passiert nichts.
                        if ((strafeEinzel != 0 || stdTagHart) && hatStdTagBereich)
                        {
                            int mn = stdTagMin ?? 0;
                            int mx = stdTagMax ?? n;

                            // Fix-Relax (nur harte Regel): mehr fixierte Stunden am
                            // Tag als erlaubt -> Obergrenze auf genau diese Zahl.
                            if (stdTagHart && fixRelax && fixAnzahlTag > mx)
                            {
                                Gelockert("Std./Tag-Maximum hart", $"{lName}, {tag}: {fixAnzahlTag} fixiert, höchstens {mx}");
                                mx = fixAnzahlTag;
                            }

                            var sumVar = model.NewIntVar(0, n, $"stdtag_sum_{l}_{dayIdx}");
                            model.Add(sumVar == LinearExpr.Sum(u));

                            // Ueberschreitung: mehr als mx Stunden am Tag.
                            if (mx < n)
                            {
                                var ueber = model.NewBoolVar($"stdtag_ueber_{l}_{dayIdx}");
                                model.Add(sumVar >= mx + 1).OnlyEnforceIf(ueber);
                                model.Add(sumVar <= mx).OnlyEnforceIf(ueber.Not());
                                if (stdTagHart) model.Add(ueber == 0);
                                else            einzelVars.Add(ueber);
                            }

                            // Unterschreitung: unterrichtet, aber weniger als mn Stunden
                            // (nur moeglich bei mn >= 2). Freie Tage zaehlen nicht.
                            if (mn >= 2)
                            {
                                var teaches  = model.NewBoolVar($"stdtag_teaches_{l}_{dayIdx}");
                                model.Add(sumVar >= 1).OnlyEnforceIf(teaches);
                                model.Add(sumVar == 0).OnlyEnforceIf(teaches.Not());

                                var belowMin = model.NewBoolVar($"stdtag_below_{l}_{dayIdx}");
                                model.Add(sumVar <= mn - 1).OnlyEnforceIf(belowMin);
                                model.Add(sumVar >= mn).OnlyEnforceIf(belowMin.Not());

                                // unter = teaches AND belowMin (lineare UND-Reifizierung)
                                var unter = model.NewBoolVar($"stdtag_unter_{l}_{dayIdx}");
                                model.Add(unter <= teaches);
                                model.Add(unter <= belowMin);
                                model.Add(unter >= teaches + belowMin - 1);

                                if (stdTagHart && fixRelax && fixAnzahlTag > 0 && fixAnzahlTag < mn)
                                {
                                    // Fix-Relax: ein Tag, an dem der Lehrer NUR fixierte
                                    // Stunden hat (zu wenige), wird geduldet, soweit
                                    // nötig (Schritt 1). Kommt eine nicht fixierte
                                    // Stunde dazu, gilt das Minimum wieder.
                                    duldStdTagVars.Add(unter);
                                    var nfLits = lehrerBlöcke
                                        .SelectMany(b => tagesSlots.Where(s => !fixSlot[b, s]).Select(s => x[b, s]))
                                        .ToList();
                                    if (nfLits.Count > 0)
                                    {
                                        var nfAny = model.NewBoolVar($"stdtag_nf_{l}_{dayIdx}");
                                        foreach (var lit in nfLits) model.Add(nfAny >= lit);
                                        model.Add(nfAny <= LinearExpr.Sum(nfLits));
                                        model.Add(unter == 0).OnlyEnforceIf(nfAny);
                                    }
                                    Gelockert("Std./Tag-Minimum hart", $"{lName}, {tag}: {fixAnzahlTag} fixiert, mindestens {mn}");
                                }
                                else if (stdTagHart) model.Add(unter == 0);
                                else            einzelVars.Add(unter);
                            }
                        }

                        // Stundenfolge: längste aufeinanderfolgende Unterrichtssequenz
                        // überschreitet maxFolge → Strafe
                        if ((strafeStdFolge != 0 || folgeHart) && maxFolge.HasValue)
                        {
                            int limit = maxFolge.Value;

                            // Für jedes Fenster der Länge (limit+1):
                            // wenn alle u[si..si+limit] = 1 → Überschreitung
                            for (int si = 0; si <= n - (limit + 1); si++)
                            {
                                var fensterVars = Enumerable.Range(si, limit + 1)
                                    .Select(idx => u[idx])
                                    .ToList();

                                // HART: im Fenster der Laenge limit+1 darf nie
                                // alles belegt sein. Ohne Straf-/Hilfsvariable,
                                // das ist direkt die Aussage der Regel.
                                if (folgeHart)
                                {
                                    // Fix-Relax: alle Slots des Fensters fixiert ->
                                    // die zu lange Folge ist fixierungsbedingt, dulden.
                                    if (Enumerable.Range(si, limit + 1).All(idx => fu[idx]))
                                        Gelockert("Std.Folge hart", $"{lName}, {tag} ab Std. {slots[tagesSlots[si]].Stunde}");
                                    else
                                        model.Add(LinearExpr.Sum(fensterVars) <= limit);
                                    continue;
                                }

                                var folgeVar = model.NewBoolVar(
                                    $"folge_{l}_{dayIdx}_{si}");

                                // folgeVar <= u[si+k] für alle k im Fenster
                                foreach (var uv in fensterVars)
                                    model.Add(folgeVar <= uv);

                                // folgeVar >= Sum(u im Fenster) - limit
                                model.Add(folgeVar >=
                                    LinearExpr.Sum(fensterVars) - limit);

                                stdFolgeVars.Add(folgeVar);
                            }
                        }
                    } // Ende Tagesschleife

                    // ===== Wochen-Freibetrag fuer Hohlstunden (StD: HohlStdMax) =====
                    // Es wird nur der Ueberschuss ueber dem Freibetrag bestraft.
                    // Pro moeglicher Hohlstunde oberhalb des Limits eine Strafvariable,
                    // die genau dann 1 ist, wenn die Wochensumme >= (Freibetrag + k).
                    // HART (StD: "Hohlmax Woche hart"): aus dem Freibetrag wird eine
                    // echte Obergrenze. hohlFreibetrag ist hier garantiert der
                    // eingetragene HohlStdMax — der Loader laesst das Flag nur
                    // mit vorhandenem Wert durch, "0-0" ist also der bewusste
                    // Fall "gar keine Hohlstunde".
                    // Der Min-Wert bleibt wie bisher ohne Wirkung im Modell und
                    // wird nur von LehrerDiagnose ausgewertet.
                    if (hohlHart && hohlVarsLehrer.Count > 0)
                    {
                        // FR-3: Können die Lücken zwischen fixierten Stunden das
                        // Maximum gar nicht überschreiten (höchstens so viele, wie
                        // erlaubt), gilt die Regel unverändert – fbUeber unten
                        // könnte nie 1 werden. Dann ist es auch keine Duldung.
                        if (hohlVarsLehrerFixBegrenzt.Count <= hohlFreibetrag)
                        {
                            model.Add(LinearExpr.Sum(hohlVarsLehrer) <= hohlFreibetrag);
                        }
                        else
                        {
                            // Fix-Relax: Hohlstunden ZWISCHEN fixierten Stunden
                            // (fb) dürfen das Wochenmaximum überschreiten. Dann
                            // ist aber keine einzige weitere Hohlstunde erlaubt:
                            //   fb <= Max  -> Summe <= Max   (Regel normal)
                            //   fb >  Max  -> Summe <= fb    (nur fixierte Lücken)
                            var fb = model.NewIntVar(0, hohlVarsLehrerFixBegrenzt.Count, $"hohlFix_{l}");
                            model.Add(fb == LinearExpr.Sum(hohlVarsLehrerFixBegrenzt));
                            var fbUeber = model.NewBoolVar($"hohlFixUeber_{l}");
                            model.Add(fb >= hohlFreibetrag + 1).OnlyEnforceIf(fbUeber);
                            model.Add(fb <= hohlFreibetrag).OnlyEnforceIf(fbUeber.Not());
                            model.Add(LinearExpr.Sum(hohlVarsLehrer) <= hohlFreibetrag).OnlyEnforceIf(fbUeber.Not());
                            model.Add(LinearExpr.Sum(hohlVarsLehrer) <= fb).OnlyEnforceIf(fbUeber);
                            // Jede geduldete Hohlstunde über dem Maximum zählt.
                            var hohlÜberschuss = model.NewIntVar(0, hohlVarsLehrer.Count, $"hohlFixMehr_{l}");
                            model.Add(hohlÜberschuss >= LinearExpr.Sum(hohlVarsLehrer) - hohlFreibetrag);
                            duldHohlWocheVars.Add(hohlÜberschuss);
                            Gelockert("Hohlmax Woche hart",
                                $"{lName}: bis {hohlVarsLehrerFixBegrenzt.Count} Hohlstunden zwischen Fixierungen, höchstens {hohlFreibetrag}");
                        }
                    }

                    // Strafstufen nur, wenn die Regel NICHT hart ist: oberhalb
                    // der harten Schranke kann die Summe ohnehin nie liegen,
                    // die Variablen waeren konstant 0.
                    if (strafeHohl != 0 && !hohlHart && hohlVarsLehrer.Count > 0)
                    {
                        if (hohlFreibetrag <= 0)
                        {
                            // Kein Freibetrag -> jede Hohlstunde zaehlt (wie bisher)
                            hohlVars.AddRange(hohlVarsLehrer);
                        }
                        else
                        {
                            int maxHohl = hohlVarsLehrer.Count;
                            var wochenSumme = model.NewIntVar(0, maxHohl, $"hohlWoche_{l}");
                            model.Add(wochenSumme == LinearExpr.Sum(hohlVarsLehrer));

                            // Fuer jede Stufe k oberhalb des Freibetrags: ueberVar=1 gdw. Summe >= Freibetrag+k
                            for (int k = 1; k <= maxHohl - hohlFreibetrag; k++)
                            {
                                var überVar = model.NewBoolVar($"hohlUeber_{l}_k{k}");
                                model.Add(wochenSumme >= hohlFreibetrag + k).OnlyEnforceIf(überVar);
                                model.Add(wochenSumme < hohlFreibetrag + k).OnlyEnforceIf(überVar.Not());
                                hohlVars.Add(überVar); // wird im Objective mit strafeHohl bestraft
                            }
                        }
                    }
                }
            }

            // =====================================================
            // SPÄTE LK-STUNDEN  (pro TAG, nicht pro Block!)
            // Pro Tag dürfen über ALLE LK-Blöcke zusammen max
            // 'grenzeSpäteLk' Stunden nach Stunde 5 liegen (aus PM,
            // Default 2). Jede weitere späte LK-Stunde an diesem Tag
            // wird bestraft. LK-Erkennung einheitlich über
            // PlanBewertung.IstLkBlock (Zeilentext "LK" ODER Fach L1/L2),
            // damit Solver und Bewertung exakt denselben Fall zählen.
            // =====================================================
            var späteLkVars = new List<BoolVar>();
            if (strafeSpäteLk != 0)
            {
                var lkBlöcke = Enumerable.Range(0, B)
                    .Where(b => PlanBewertung.IstLkBlock(blocks[b]))
                    .ToList();

                if (lkBlöcke.Count > 0)
                {
                    foreach (var tag in tageListe)
                    {
                        // Späte Slots dieses Tages (nach Stunde 5)
                        var spätSlots = Enumerable.Range(0, S)
                            .Where(s => slots[s].WTag == tag && slots[s].Stunde >= PlanBewertung.ErsteSpaeteStunde)
                            .ToList();
                        if (spätSlots.Count == 0) continue;

                        // Obergrenze: jeder LK-Block kann höchstens
                        // min(Wst, #späteSlots) späte Stunden beitragen
                        int maxSpät = lkBlöcke.Sum(b =>
                            Math.Min(blocks[b].Wst, spätSlots.Count));
                        if (maxSpät <= grenzeSpäteLk) continue; // kann nie > Grenze werden

                        // Summe ALLER späten LK-Stunden an diesem Tag
                        var spätSum = model.NewIntVar(0, maxSpät, $"lkspät_{tag}");
                        model.Add(spätSum == LinearExpr.Sum(
                            lkBlöcke.SelectMany(b => spätSlots.Select(s => x[b, s]))));

                        // Jede Stunde über der Grenze → eine Strafe-Variable
                        for (int k = grenzeSpäteLk + 1; k <= maxSpät; k++)
                        {
                            var strafVar = model.NewBoolVar($"lkstraf_{tag}_k{k}");
                            model.Add(spätSum >= k).OnlyEnforceIf(strafVar);
                            model.Add(spätSum < k).OnlyEnforceIf(strafVar.Not());
                            späteLkVars.Add(strafVar);
                        }
                    }
                }
            }

            // =====================================================
            // HAUPTFACH-STRAFE (D,E,M,F nicht zu oft nach Stunde 4)
            // Päd. Einheit Typ 2: gleiche Klasse + gleiches Fach
            // =====================================================
            var hauptfachSpätVars = new List<BoolVar>();
            var hauptfächer = new HashSet<string> { "D", "E", "M", "F" };

            if (strafeHauptfachSpät != 0)
            {
                var einheiten = new Dictionary<(string klasse, string fach), List<int>>();

                for (int b = 0; b < B; b++)
                {
                    foreach (var t in blocks[b].Teile)
                    {
                        string fachTrim = t.Fach.Trim();
                        if (!hauptfächer.Contains(fachTrim)) continue;

                        foreach (var klasse in t.Klassen)
                        {
                            var key = (klasse, fachTrim);
                            if (!einheiten.ContainsKey(key))
                                einheiten[key] = new List<int>();
                            if (!einheiten[key].Contains(b))
                                einheiten[key].Add(b);
                        }
                    }
                }

                foreach (var kv in einheiten)
                {
                    var blockIds = kv.Value;
                    string keyStr = $"{kv.Key.klasse}_{kv.Key.fach}";

                    int gesamtWst = blockIds.Sum(b => blocks[b].Wst);
                    if (gesamtWst == 0) continue;

                    int erlaubtSpät = (int)Math.Floor(
                        gesamtWst * hauptfachSpätAnteilProzent / 100.0);

                    var spätSlots = Enumerable.Range(0, S)
                        .Where(s => slots[s].Stunde >= 5)
                        .ToList();

                    if (spätSlots.Count == 0) continue;

                    var spätSumVars = blockIds
                        .SelectMany(b => spätSlots.Select(s => (IntVar)x[b, s]))
                        .ToList();

                    var spätSum = model.NewIntVar(0, gesamtWst, $"hfspät_{keyStr}");
                    model.Add(spätSum == LinearExpr.Sum(spätSumVars));

                    int maxMöglich = Math.Min(gesamtWst, spätSlots.Count);
                    for (int k = erlaubtSpät + 1; k <= maxMöglich; k++)
                    {
                        var strafVar = model.NewBoolVar($"hfstraf_{keyStr}_k{k}");
                        model.Add(spätSum >= k).OnlyEnforceIf(strafVar);
                        model.Add(spätSum < k).OnlyEnforceIf(strafVar.Not());
                        hauptfachSpätVars.Add(strafVar);
                    }
                }
            }

            // =====================================================
            // SPÄTER TAG -> SPÄTERER BEGINN AM FOLGETAG  (pro Lehrer)
            // Hat ein opt-in-Lehrer an Tag d eine Stunde >= spätGrenzeFolgetag,
            // soll er an Tag d+1 nicht vor frühGrenzeFolgetag beginnen.
            //   -3 (lehrerSpätFrühMinus3): harte Implikation spätTag => !frühStart
            //   -2 (lehrerSpätFrühMinus2): Strafe (strafeSpätFrüh) je Verstoß
            // Tagespaare NUR innerhalb tageListe (über das Wochenende, also vom
            // letzten zum ersten Wochentag, wird NICHT verknüpft). Reifizierung
            // der Tages-Booleans analog späteLkVars; die "und"-Verknüpfung für
            // den weichen Fall wird linear ausgedrückt (keine AddBoolAnd-API
            // nötig), passend zum übrigen Modellstil.
            // =====================================================
            var spätFrühVars = new List<BoolVar>();
            {
                var sfMinus3 = lehrerSpätFrühMinus3 ?? new HashSet<string>();
                var sfMinus2 = lehrerSpätFrühMinus2 ?? new HashSet<string>();
                bool habeMinus3 = sfMinus3.Count > 0;
                bool habeMinus2 = sfMinus2.Count > 0 && strafeSpätFrüh != 0;

                // Unbedingte Diagnose: zeigt, was tatsächlich bei PlanenIntern
                // ankommt (auch bei leerer Menge -> dann kommt die Regel gar
                // nicht erst an, Ursache liegt vor dem Solver).
                log?.Invoke($"  [Spät-Früh] eingehend: -3={sfMinus3.Count}" +
                            (sfMinus3.Count > 0 ? $" ({string.Join(", ", sfMinus3)})" : "") +
                            $", -2={sfMinus2.Count}, Strafe={strafeSpätFrüh}. " +
                            $"Schwellen: Vortag spät ab {spätGrenzeFolgetag}, " +
                            $"Folgetag früh bis {frühGrenzeFolgetag}, Std./Tag-Vortag > {schwelleStdTagVortag}.");

                if ((habeMinus3 || habeMinus2) && tageListe.Count >= 2)
                {
                    for (int l = 0; l < lehrerListe.Count; l++)
                    {
                        string name = lehrerListe[l];
                        bool ist3 = sfMinus3.Contains(name);
                        if (ist3 && Entfällt(ProbenRegel.SpätFrüh, name)) continue;
                        bool ist2 = sfMinus2.Contains(name);
                        // -3 hat Vorrang, falls (versehentlich) beide gesetzt sind.
                        if (ist3) ist2 = false;
                        if (!ist3 && !ist2) continue;
                        if (ist2 && strafeSpätFrüh == 0) continue; // reine -2-Strafe wirkungslos

                        // Blöcke dieses Lehrers (einmal ermittelt)
                        var lehrerBlöcke = Enumerable.Range(0, B)
                            .Where(b => blocks[b].Teile.Any(t => t.Lehrer == name))
                            .ToList();
                        if (lehrerBlöcke.Count == 0)
                        {
                            if (ist3) log?.Invoke($"  [Spät-Früh] {name}: KEINE Blöcke gefunden (Regel wirkungslos).");
                            continue;
                        }

                        int sfConstraintsFuerLehrer = 0;   // Diagnose: erzeugte Tagespaar-Constraints
                        for (int tp = 0; tp < tageListe.Count - 1; tp++)
                        {
                            string tagD = tageListe[tp];
                            string tagN = tageListe[tp + 1];

                            var spätSlots = Enumerable.Range(0, S)
                                .Where(s => slots[s].WTag == tagD &&
                                            slots[s].Stunde >= spätGrenzeFolgetag)
                                .ToList();
                            var frühSlots = Enumerable.Range(0, S)
                                .Where(s => slots[s].WTag == tagN &&
                                            slots[s].Stunde <= frühGrenzeFolgetag)
                                .ToList();
                            if (spätSlots.Count == 0 || frühSlots.Count == 0) continue;

                            // spätTag: Lehrer hat >= 1 späte Stunde an Tag tp
                            var spätLits = lehrerBlöcke
                                .SelectMany(b => spätSlots.Select(s => x[b, s]))
                                .ToList();
                            var spätTag = model.NewBoolVar($"sf_spaet_{l}_{tp}");
                            model.Add(LinearExpr.Sum(spätLits) >= 1).OnlyEnforceIf(spätTag);
                            model.Add(LinearExpr.Sum(spätLits) == 0).OnlyEnforceIf(spätTag.Not());

                            // frühStart: Lehrer hat >= 1 frühe Stunde an Tag tp+1
                            var frühLits = lehrerBlöcke
                                .SelectMany(b => frühSlots.Select(s => x[b, s]))
                                .ToList();
                            var frühStart = model.NewBoolVar($"sf_frueh_{l}_{tp}");
                            model.Add(LinearExpr.Sum(frühLits) >= 1).OnlyEnforceIf(frühStart);
                            model.Add(LinearExpr.Sum(frühLits) == 0).OnlyEnforceIf(frühStart.Not());

                            // Optionales Gating: Regel gilt nur, wenn der Lehrer am
                            // Vortag tp MEHR als schwelleStdTagVortag Stunden hat.
                            // Bei Schwelle <= 0 entfällt das Gate (Auslöser bleibt
                            // allein spätTag), sonst wird vieleStdTag Teil der UND-
                            // Verknüpfung. Die Trigger-Literale werden gesammelt.
                            var triggerLits = new List<BoolVar> { spätTag };
                            if (schwelleStdTagVortag > 0)
                            {
                                var stdTagLits = lehrerBlöcke
                                    .SelectMany(b => Enumerable.Range(0, S)
                                        .Where(s => slots[s].WTag == tagD)
                                        .Select(s => x[b, s]))
                                    .ToList();
                                // Höchstmögliche Stundenzahl am Tag begrenzt die Var.
                                int maxStd = stdTagLits.Count;
                                var stdTagSum = model.NewIntVar(0, maxStd, $"sf_stdtag_{l}_{tp}");
                                model.Add(stdTagSum == LinearExpr.Sum(stdTagLits));
                                var vieleStdTag = model.NewBoolVar($"sf_viele_{l}_{tp}");
                                model.Add(stdTagSum >= schwelleStdTagVortag + 1).OnlyEnforceIf(vieleStdTag);
                                model.Add(stdTagSum <= schwelleStdTagVortag).OnlyEnforceIf(vieleStdTag.Not());
                                triggerLits.Add(vieleStdTag);
                            }

                            if (ist3 && fixRelax &&
                                spätSlots.Any(s => LehrerFix(name, s)) &&
                                frühSlots.Any(s => LehrerFix(name, s)) &&
                                (schwelleStdTagVortag <= 0 ||
                                 Enumerable.Range(0, S).Count(s => slots[s].WTag == tagD && LehrerFix(name, s))
                                     > schwelleStdTagVortag))
                            {
                                // Fix-Relax: später Vortag UND früher Beginn sind
                                // beide schon durch fixierte Stunden erzwungen ->
                                // dieser Verstoß ist fixierungsbedingt, dulden.
                                Gelockert("Spät-Früh hart", $"{name}: {tagD} → {tagN}");
                            }
                            else if (ist3)
                            {
                                // Hart: nicht (alle Trigger UND frühStart) zugleich.
                                // Summe(Trigger + frühStart) <= (#Trigger+1) - 1.
                                var alle = new List<BoolVar>(triggerLits) { frühStart };
                                model.Add(LinearExpr.Sum(alle) <= alle.Count - 1);
                                sfConstraintsFuerLehrer++;
                            }
                            else // ist2 (mit strafeSpätFrüh != 0)
                            {
                                // verstoß = (alle Trigger) UND frühStart (lineare AND-Reifizierung)
                                var alle = new List<BoolVar>(triggerLits) { frühStart };
                                var verstoß = model.NewBoolVar($"sf_verstoss_{l}_{tp}");
                                foreach (var lit in alle)
                                    model.Add((IntVar)verstoß <= (IntVar)lit);
                                model.Add(LinearExpr.Sum(alle) - (alle.Count - 1) <= (IntVar)verstoß);
                                spätFrühVars.Add(verstoß);
                                sfConstraintsFuerLehrer++;
                            }
                        }

                        if (ist3)
                            log?.Invoke($"  [Spät-Früh] {name}: {sfConstraintsFuerLehrer} harte " +
                                        "Tagespaar-Constraint(s) erzeugt" +
                                        (sfConstraintsFuerLehrer == 0
                                            ? " — Regel greift NICHT (keine späte Vortag- + frühe Folgetag-Kombination im Raster/Gating)."
                                            : "."));
                    }
                }
            }

            // =====================================================
            // -2-LEHRER-WUNSCH: weiche Strafe / hartes Verbot
            // (a) Zeitslots mit LehrerWunsch == -2, dazu UnterrichtWunsch == -2 (Blatt ZWU)
            // (b) Fehlende freie Tage für Lehrer mit FreiTag-Minus2-Markierung
            // =====================================================
            var minus2LehrerVars = new List<BoolVar>();

            if (strafeMinus2Lehrer != 0 || verbotMinus2Lehrer)
            {
                // (a) Slot-basierte -2-Wünsche
                if (!verbotMinus2Lehrer && strafeMinus2Lehrer != 0)
                {
                    for (int b = 0; b < B; b++)
                        for (int s = 0; s < S; s++)
                            foreach (var t in blocks[b].Teile)
                                if (slots[s].LehrerWunsch.TryGetValue(t.Lehrer, out int lw) && lw == -2)
                                {
                                    var v = model.NewBoolVar($"m2_{b}_{s}_{t.Lehrer}");
                                    model.Add(x[b, s] == 1).OnlyEnforceIf(v);
                                    model.Add(x[b, s] == 0).OnlyEnforceIf(v.Not());
                                    minus2LehrerVars.Add(v);
                                    break;
                                }

                    // Blatt ZWU: eigener Posten, auch neben dem -2 einer Lehrkraft
                    // (ebenso gezählt in PlanVerbesserung.BerechneMinus2Strafe).
                    for (int b = 0; b < B; b++)
                        for (int s = 0; s < S; s++)
                            if (ZeitwunschUnterricht.Wert(slots[s], blocks[b]) == -2)
                                minus2LehrerVars.Add(x[b, s]);
                }
                else if (verbotMinus2Lehrer)
                {
                    // Harte Sperre für -2-Slots (wird über TimeConstraint gemacht – hier nur Vollständigkeit)
                }

                // (b) Fehlende freie Tage (nur Soft-Fall; Hard-Fall ist bereits oben als >= N eingebaut)
                if (!verbotMinus2Lehrer && strafeMinus2Lehrer != 0 && lehrerFreiTageMinus2 != null)
                {
                    for (int l = 0; l < lehrerListe.Count; l++)
                    {
                        string name = lehrerListe[l];
                        if (!lehrerFreiTageMinus2.Contains(name)) continue;
                        if (!extraFreieTage.TryGetValue(name, out int n) || n <= 0) continue;

                        var freeSumVar = model.NewIntVar(0, tageListe.Count, $"freeSum_{l}");
                        model.Add(freeSumVar == LinearExpr.Sum(
                            Enumerable.Range(0, tageListe.Count).Select(day => (IntVar)free[l, day])));

                        for (int k = 1; k <= n; k++)
                        {
                            var missVar = model.NewBoolVar($"missFrei_{l}_k{k}");
                            model.Add(freeSumVar < k).OnlyEnforceIf(missVar);
                            model.Add(freeSumVar >= k).OnlyEnforceIf(missVar.Not());
                            minus2LehrerVars.Add(missVar);
                        }
                    }
                }

                // (c) Fehlende freie Stunden (Band) — nur Soft-Fall; der
                // Hard-Fall (-3 / -2 mit Verbot) ist oben bereits als >= N
                // eingebaut. Nutzt dieselbe Strafe strafeMinus2Lehrer.
                if (!verbotMinus2Lehrer && strafeMinus2Lehrer != 0 &&
                    lehrerFreieStundenMinus2 != null && extraFreieStunden != null)
                {
                    for (int l = 0; l < lehrerListe.Count; l++)
                    {
                        string name = lehrerListe[l];
                        if (!lehrerFreieStundenMinus2.Contains(name)) continue;
                        if (!extraFreieStunden.TryGetValue(name, out int n) || n <= 0) continue;

                        var bandSumVar = model.NewIntVar(0, tageListe.Count, $"bandSum_{l}");
                        model.Add(bandSumVar == LinearExpr.Sum(
                            Enumerable.Range(0, tageListe.Count).Select(day => (IntVar)freeBand[l, day])));

                        for (int k = 1; k <= n; k++)
                        {
                            var missVar = model.NewBoolVar($"missBand_{l}_k{k}");
                            model.Add(bandSumVar < k).OnlyEnforceIf(missVar);
                            model.Add(bandSumVar >= k).OnlyEnforceIf(missVar.Not());
                            minus2LehrerVars.Add(missVar);
                        }
                    }
                }
            }

            var nuHoFehltVars = nuHoImZiel
                ? NuHoAnalyse.BaueSolverFehlende(model, slots, nuHosJeSlot, nuHoSollwert)
                : new List<IntVar>();

            var qualityExpr = ObjectiveBuilder.Build(
                model, earlyVars, lateVars, badEinheiten, freeRewardVars,
                hohlVars, doppelHohlVars, dreifachHohlVars, einzelVars, stdFolgeVars,
                späteLkVars, hauptfachSpätVars, minus2LehrerVars,
                gewichtFrüh, gewichtSpät, gewichtPäd, gewichtFrei,
                strafeHohl, strafeDoppelHohl, strafeDreifachHohl, strafeEinzel,
                strafeStdFolge, strafeSpäteLk, strafeHauptfachSpät, strafeMinus2Lehrer,
                doppelSelberTagVars: doppelSelberTagVars,
                strafeDoppelSelberTag: strafeDoppelSelberTag,
                spätFrühVars: spätFrühVars,
                strafeSpätFrüh: strafeSpätFrüh,
                nuHoFehltVars: nuHoFehltVars,
                strafeNuHo: strafeNuHo,
                bereitschaftStrafe: bereitschaftStrafe);

            // Fix-Relax: Summe der geduldeten Verstöße, die sich vielleicht
            // vermeiden lassen (für Schritt 1, siehe SOLVER). Die Zielfunktion
            // selbst bleibt dieselbe wie ohne Fix-Relax. null = nichts dergleichen
            // im Modell (ohne Fix-Relax sind alle Listen leer).
            LinearExpr duldSumme = null;
            {
                var duldAlle = new List<IntVar>();
                duldAlle.AddRange(duldDoppelHohlVars);
                duldAlle.AddRange(duldDreifachHohlVars);
                duldAlle.AddRange(duldStdTagVars);
                duldAlle.AddRange(duldHohlWocheVars);
                duldAlle.AddRange(duldVberErsteVars);
                if (duldAlle.Count > 0) duldSumme = LinearExpr.Sum(duldAlle);
            }

            // =====================================================
            // SCHNELLER SOLVER – Hebel 3: HARTE KAPPUNGEN
            // Kappt die teuersten Straf-Terme als Gesamtsumme hart ab. Das
            // schneidet die schlechteste Region per Propagation weg, statt sie
            // nur zu bestrafen – genau der beobachtete Effekt "harte Constraints
            // finden schneller eine Lösung". Nur im Schnellmodus und nur, solange
            // der Caps-Fallback (siehe Planen) sie nicht deaktiviert hat.
            // =====================================================
            // Im Fix-Relax-Lauf bleiben die Kappungen aus: sie zählen auch
            // fixierungsbedingte Strafen mit und könnten den geduldeten Plan
            // sonst wieder unlösbar machen.
            if (_schnell != null && !_schnellCapsAus && _schnell.HatCaps && !fixRelax && einzelProbe == null)
            {
                void Cap(List<BoolVar> vars, int? max, string name)
                {
                    if (max is int m && vars != null && vars.Count > 0)
                    {
                        model.Add(LinearExpr.Sum(vars) <= m);
                        log?.Invoke($"  Schneller Solver: harte Kappung {name} <= {m} " +
                                    $"({vars.Count} Variablen).");
                    }
                }
                Cap(hohlVars,           _schnell.MaxHohlstundenGesamt,    "Hohlstunden");
                Cap(doppelHohlVars,     _schnell.MaxDoppelHohlGesamt,     "Doppel-Hohlstunden");
                Cap(dreifachHohlVars,   _schnell.MaxDreifachHohlGesamt,   "Dreifach-Hohlstunden");
                Cap(stdFolgeVars,       _schnell.MaxStdFolgeGesamt,       "Stundenfolge");
                Cap(späteLkVars,        _schnell.MaxSpäteLkGesamt,        "späte LK-Stunden");
                Cap(hauptfachSpätVars,  _schnell.MaxHauptfachSpätGesamt,  "Hauptfach spät");
                Cap(spätFrühVars,       _schnell.MaxSpätFrühGesamt,       "spät->früh");
                Cap(doppelSelberTagVars,_schnell.MaxDoppelSelberTagGesamt,"Doppel selber Tag");
                Cap(badEinheiten,       _schnell.MaxBadUnitsGesamt,       "Bad Units (späte päd. Einheiten)");
            }

            // Checkup FixUNrn (FR-3): Modell ist gebaut, alle Fix-Relax-Stellen sind
            // gezählt – hier endet der Bau, gerechnet wird nicht.
            if (duldungenZählen != null)
            {
                foreach (var kv in fixRelaxLockerungen) duldungenZählen.JeRegel[kv.Key] = kv.Value;
                duldungenZählen.Stellen.AddRange(fixRelaxStellen);
                duldungenZählen.Ermittelt = fixRelax;
                return new List<(int quality, int badUnits, int[,] belegung, string label)>();
            }

            // Einzelprüfung der Ursachensuche: nur die Lösbarkeit, ohne Zielfunktion –
            // der Solver hört beim ersten Plan bzw. beim Beweis auf.
            if (einzelProbe != null)
            {
                if (!abbruch.IsCancellationRequested)
                {
                    var probeSolver = new CpSolver();
                    probeSolver.StringParameters =
                        $"max_time_in_seconds:{zeitlimitSekunden} num_search_workers:{SolverWorkerAnzahl()} random_seed:{randomSeed}";
                    using var regProbe = HängeAbbruchAn(probeSolver, abbruch);
                    einzelProbe.Status = probeSolver.Solve(model);
                }
                return new List<(int quality, int badUnits, int[,] belegung, string label)>();
            }

            // „Lösung verbessern“ mit LNS: rechnet mit dem fertigen Modell weiter.
            if (lnsLauf != null)
            {
                lnsLauf.Rechne(model, x, qualityExpr, duldSumme, lateVars, badEinheiten, SolverWorkerAnzahl());
                return new List<(int quality, int badUnits, int[,] belegung, string label)>();
            }

            if (fixRelax)
                log?.Invoke(fixRelaxLockerungen.Count == 0
                    ? "  Fix-Relax: Die Fixierungen erzwingen keinen Regelverstoß – nichts gelockert."
                    : "  Fix-Relax: gelockert (nur rein fixierungsbedingte Fälle): " +
                      string.Join(", ", fixRelaxLockerungen.Select(kv => $"{kv.Key} {kv.Value}×")) + ".");
            if (duldSumme is not null)
                log?.Invoke("  Fix-Relax: Harte Hohlstunden-Regeln und das Std./Tag-Minimum werden zwischen fixierten " +
                            "Stunden nur so weit gelockert, wie es nötig ist" +
                            (duldVberErsteVars.Count > 0 ? ", ebenso „Vber 1. Stunde nur vor Unterricht“ bei fixierten Vber-Stunden" : "") +
                            " (wird zuerst berechnet).");

            // Stabilitätsmodus: Für jeden Block, der im Ausgangsplan einen
            // bekannten Slot hat, wird das Beibehalten dieses Slots belohnt
            // (x[b,s] == 1 → +stabilitaetsGewicht). Fix-UNrn-Blöcke werden
            // ausgelassen (sie sind ohnehin fixiert und brauchen keinen Bonus).
            // Zusätzlich erhält der Solver den Ausgangsplan als Hint-Wert, damit
            // er die Suche nahe am Ziel beginnt und schneller gute Lösungen findet.
            if (ausgangsplan != null && ausgangsplan.Count > 0 && stabilitaetsGewicht > 0)
            {
                var stabVars = new List<BoolVar>();
                foreach (var kvp in ausgangsplan)
                {
                    // Compound-Key: Key = bIdx * S + sIdx
                    int bIdx = kvp.Key / S;
                    int sIdx = kvp.Key % S;
                    if (bIdx < 0 || bIdx >= B || sIdx < 0 || sIdx >= S) continue;
                    // Nicht für fixierte Blöcke — die werden sowieso erzwungen
                    bool istFixiert = slots[sIdx].FixUNrn.Contains(blocks[bIdx].UNr);
                    if (istFixiert) continue;
                    stabVars.Add(x[bIdx, sIdx]);
                }
                if (stabVars.Count > 0)
                {
                    qualityExpr = qualityExpr +
                        LinearExpr.Sum(stabVars) * stabilitaetsGewicht;
                    log?.Invoke($"  Stabilitätsmodus: {stabVars.Count} belegbare Ausgangsslots belohnt " +
                                $"(Gewicht {stabilitaetsGewicht}).");
                }
            }
            // =====================================================
            // TEILPLAN-MODUS – PHASE A: maximiere platzierte Wochenstunden.
            // Zwei Schritte: Schritt 1 bringt NUR die Fix-UNr unter (ohne Gap) und
            // hält das Ergebnis fest; eine Fix-UNr fällt also nur weg, wenn es
            // nicht anders geht – oder wenn das Zeitlimit den Beweis verhindert,
            // und das steht dann im Log. Schritt 2 ergänzt die übrigen UNr nach
            // Wochenstunden. Ergebnis wird fixiert; Phase B (der reguläre
            // Qualitäts-Solve unten) ordnet nur die platzierten UNr an.
            //
            // Mit Ausgangsplan (Button 15 "Minimale Änderungen" mit Teilplan):
            // Phase A startet vom Ausgangsplan (statt Greedy) und behält bei
            // gleicher Stundenzahl lieber die UNr, die im Ausgangsplan verplant
            // sind. Phase B startet mit der Phase-A-Lösung und optimiert
            // Qualität + Stabilität.
            // =====================================================
            if (teilplanModus)
            {
                var wstProUNr = blocks
                    .GroupBy(bl => bl.UNr)
                    .ToDictionary(g => g.Key, g => g.Max(bl => bl.Wst));

                // Startplan-Infos (nur im Stabilitätsmodus): Stunden je Block im
                // Ausgangsplan und die UNr, die dort mindestens teilweise liegen.
                bool teilplanMitStartplan = ausgangsplan != null && ausgangsplan.Count > 0;
                var teilplanStartStunden = new int[B];
                var teilplanUNrImStart = new HashSet<int>();
                if (teilplanMitStartplan)
                {
                    foreach (var startKey in ausgangsplan.Keys)
                    {
                        int tb = startKey / S;
                        int ts = startKey % S;
                        if (tb < 0 || tb >= B || ts < 0 || ts >= S) continue;
                        teilplanStartStunden[tb]++;
                        teilplanUNrImStart.Add(blocks[tb].UNr);
                    }
                }

                // Zielfunktion lexikografisch:
                //   1. Fix-UNr halten (Fix-Gewicht > alle übrigen zusammen),
                //   2. platzierte Wochenstunden,
                //   3. nur mit Ausgangsplan: UNr behalten, die dort verplant sind
                //      (Gleichstandsregel: bei gleicher Stundenzahl fallen lieber
                //      Unterrichte weg, die schon im Ausgangsplan offen waren).
                // Ohne Ausgangsplan ist tieMult = 1 und Stufe 3 entfällt – die
                // Koeffizienten sind dann exakt dieselben wie bisher.
                long tieMult = teilplanMitStartplan ? platziert.Count + 1 : 1;
                long TeilplanKoeffizient(int unr) =>
                    (long)wstProUNr[unr] * tieMult + (teilplanUNrImStart.Contains(unr) ? 1 : 0);

                long summeNormal = platziert.Keys
                    .Where(u => !teilplanFixUNr.Contains(u))
                    .Sum(u => TeilplanKoeffizient(u));
                // Fix-Gewicht > Summe aller normalen Koeffizienten => Halten EINER
                // Fix-UNr wiegt schwerer als alle normalen UNr zusammen.
                long fixGewicht = summeNormal + 1;

                var platzTerme = new List<LinearExpr>();
                foreach (var kv in platziert)
                {
                    long coef = TeilplanKoeffizient(kv.Key);
                    if (teilplanFixUNr.Contains(kv.Key)) coef *= fixGewicht;
                    platzTerme.Add(kv.Value * coef);
                }
                model.Maximize(LinearExpr.Sum(platzTerme));

                // -------------------------------------------------
                // WARMSTART-HINT MIT AUSGANGSPLAN: der Ausgangsplan selbst.
                // UNr, die dort vollständig liegen: Slots + platziert = 1;
                // UNr ganz ohne Stunden: platziert = 0; teilweise verplante
                // UNr bekommen keinen Hint (der Solver entscheidet frei).
                // Jede Variable wird höchstens EINMAL gehintet (CP-SAT lehnt
                // doppelte Hint-Variablen als ungültiges Modell ab).
                // -------------------------------------------------
                if (teilplanMitStartplan)
                {
                    try
                    {
                        var teilplanBlöcke = new Dictionary<int, List<int>>();
                        for (int tb = 0; tb < B; tb++)
                        {
                            if (!teilplanBlöcke.TryGetValue(blocks[tb].UNr, out var tbListe))
                                teilplanBlöcke[blocks[tb].UNr] = tbListe = new List<int>();
                            tbListe.Add(tb);
                        }
                        int TeilplanZielWst(int tb) =>
                            (fixRelax && fixSlotAnzahl[tb] > blocks[tb].Wst) ? fixSlotAnzahl[tb] : blocks[tb].Wst;

                        var vollUNr = new HashSet<int>();
                        int anzLeer = 0;
                        foreach (var kv in platziert)
                        {
                            var tbListe = teilplanBlöcke[kv.Key];
                            if (tbListe.All(tb => teilplanStartStunden[tb] == TeilplanZielWst(tb)))
                            {
                                model.AddHint(kv.Value, 1);
                                vollUNr.Add(kv.Key);
                            }
                            else if (tbListe.All(tb => teilplanStartStunden[tb] == 0))
                            {
                                model.AddHint(kv.Value, 0);
                                anzLeer++;
                            }
                        }
                        foreach (var startKey in ausgangsplan.Keys)
                        {
                            int tb = startKey / S;
                            int ts = startKey % S;
                            if (tb < 0 || tb >= B || ts < 0 || ts >= S) continue;
                            if (vollUNr.Contains(blocks[tb].UNr))
                                model.AddHint(x[tb, ts], 1);
                        }
                        int anzTeilweise = platziert.Count - vollUNr.Count - anzLeer;
                        log?.Invoke($"  Teilplan: Warmstart aus dem Ausgangsplan ({vollUNr.Count} UNr vollständig, " +
                                    $"{anzLeer} ohne Stunden" +
                                    (anzTeilweise > 0 ? $", {anzTeilweise} teilweise – frei" : "") + ").");
                    }
                    catch (Exception ex)
                    {
                        model.ClearHints();
                        log?.Invoke($"  Teilplan: Warmstart aus dem Ausgangsplan übersprungen ({ex.Message}).");
                    }
                }

                // -------------------------------------------------
                // WARMSTART-HINT: Greedy-Vollplatzierung als Startlösung.
                // Gibt CP-SAT sofort eine gültige Teilverplanung (Greedy
                // achtet auf Lehrer-/Klassenkollision) und für jede UNr eine
                // platziert-Vermutung. Hints sind unverbindlich – Fehler hier
                // dürfen den Lauf nie kippen (analog zum Greedy-Hint unten).
                // Nur ohne Ausgangsplan (sonst Warmstart oben).
                // -------------------------------------------------
                if (!teilplanMitStartplan)
                {
                    try
                    {
                        var greedyA = BaueGreedyHint(blocks, slots, B, S);
                        var greedyProBlock = new int[B];
                        foreach (var (bIdx, sIdx) in greedyA)
                        {
                            model.AddHint(x[bIdx, sIdx], 1);
                            greedyProBlock[bIdx]++;
                        }

                        // UNr -> Blockindizes, um "Greedy hat die UNr komplett
                        // untergebracht" zu prüfen.
                        var bloeckeProUNr = new Dictionary<int, List<int>>();
                        for (int b = 0; b < B; b++)
                        {
                            if (!bloeckeProUNr.TryGetValue(blocks[b].UNr, out var lst))
                                bloeckeProUNr[blocks[b].UNr] = lst = new List<int>();
                            lst.Add(b);
                        }
                        foreach (var kv in platziert)
                        {
                            bool voll = bloeckeProUNr[kv.Key].All(b => greedyProBlock[b] >= blocks[b].Wst);
                            model.AddHint(kv.Value, voll ? 1 : 0);
                        }
                        log?.Invoke($"  Teilplan: Warmstart-Hint gesetzt ({greedyA.Count} Stunden greedy vorplatziert).");
                    }
                    catch (Exception ex)
                    {
                        log?.Invoke($"  Teilplan: Warmstart-Hint übersprungen ({ex.Message}).");
                    }
                }

                // Abbruch während des Modellaufbaus: StopSearch() greift nur in einen
                // laufenden Solve, der erste Schritt liefe sonst sein volles Zeitlimit.
                if (abbruch.IsCancellationRequested)
                {
                    log?.Invoke("  Teilplan: Lauf abgebrochen – kein Teilplan.");
                    return new List<(int quality, int badUnits, int[,] belegung, string label)>();
                }

                int workerTeil = SolverWorkerAnzahl();
                LogSolverKerne(log, workerTeil);

                // -------------------------------------------------
                // SCHRITT 1: NUR DIE FIXIERTEN UNr
                // Das Gewicht oben gibt ihnen zwar Vorrang, das gilt aber nur bei
                // bewiesenem Optimum: Im Zeitlimit oder mit Phase-A-Gap könnte
                // sonst eine Fix-UNr fehlen, die noch hineingepasst hätte. Die
                // Teilfrage ist klein und meist schnell entschieden. Das Ergebnis
                // wird als Untergrenze gesetzt (nicht je UNr): Muss etwas
                // wegfallen, darf Schritt 2 unter gleich guten Auswahlen wählen.
                // Der reine Diagnose-Teilplan (teilplanUrsache) rechnet wie bisher
                // in einem Schritt, damit seine angezeigten Zeiten stimmen.
                // -------------------------------------------------
                var fixUNrn = platziert.Keys.Where(u => teilplanFixUNr.Contains(u)).ToList();
                bool fixZuerst = fixUNrn.Count > 0 && teilplanUrsache == null;
                bool fixBewiesen = false;   // mehr fixierte Stunden sind nachweislich nicht unterzubringen
                bool nurFixierte = false;   // es gibt keine anderen UNr -> Schritt 2 entfällt
                var solverFix = new CpSolver();
                var statusFix = CpSolverStatus.Unknown;
                if (fixZuerst)
                {
                    string phaseVorher = reporter?.Phase;
                    reporter?.SetzePhase($"{phaseVorher} – zuerst die fixierten");

                    var fixZiel = LinearExpr.Sum(fixUNrn.Select(u => platziert[u] * TeilplanKoeffizient(u)));
                    model.Maximize(fixZiel);
                    solverFix.StringParameters =
                        $"max_time_in_seconds:{zeitlimitSekunden} num_search_workers:{workerTeil} random_seed:{randomSeed} log_search_progress:true";
                    reporter?.SetzeAbschnitt("Teilplan, Schritt 1: fixierte Unterrichte unterbringen", zeitlimitSekunden);
                    using (var regFix = HängeAbbruchAn(solverFix, abbruch))
                        statusFix = solverFix.Solve(model);
                    LogSolveErgebnis(log, fixierteBehalten
                            ? "Teilplan-A Schritt 1 (fixierte Unterrichte, alle müssen bleiben)"
                            : "Teilplan-A Schritt 1 (nur fixierte Unterrichte)",
                        solverFix, statusFix, zeitlimitSekunden);
                    if (phaseVorher != null) reporter?.SetzePhase(phaseVorher);

                    if (abbruch.IsCancellationRequested)
                    {
                        log?.Invoke("  Teilplan: Lauf abgebrochen – kein Teilplan.");
                        return new List<(int quality, int badUnits, int[,] belegung, string label)>();
                    }

                    // Häkchen „Fixierte Unterrichte nie weglassen“: Passen die
                    // fixierten schon nicht zusammen (bewiesen), gibt es keinen
                    // Teilplan – Schritt 2 könnte daran nichts ändern.
                    if (fixierteBehalten && statusFix == CpSolverStatus.Infeasible)
                    {
                        bewiesenInfeasible = true;
                        if (teilplanErgebnis != null) teilplanErgebnis.FixierteUnvereinbar = true;
                        log?.Invoke("  Teilplan: " + TeilplanFixierteUnvereinbarText);
                        return new List<(int quality, int badUnits, int[,] belegung, string label)>();
                    }

                    bool fixGefunden = statusFix == CpSolverStatus.Optimal || statusFix == CpSolverStatus.Feasible;
                    fixBewiesen = statusFix == CpSolverStatus.Optimal;
                    if (fixGefunden)
                    {
                        var gehalten = fixUNrn.Where(u => solverFix.Value(platziert[u]) == 1).ToList();
                        long fixErreicht = gehalten.Sum(u => TeilplanKoeffizient(u));
                        model.Add(fixZiel >= fixErreicht);
                        log?.Invoke(gehalten.Count == fixUNrn.Count
                            ? $"  Teilplan: Alle {fixUNrn.Count} fixierten UNr passen zusammen – keine davon fällt weg."
                            : $"  Teilplan: {gehalten.Count} von {fixUNrn.Count} fixierten UNr untergebracht " +
                              $"({gehalten.Sum(u => wstProUNr[u])} von {fixUNrn.Sum(u => wstProUNr[u])} Wochenstunden) – " +
                              (fixBewiesen ? "mehr geht nachweislich nicht." : "ob mehr geht, ist offen (Zeitlimit)."));

                        // Vollständiger, zulässiger Warmstart für Schritt 2.
                        try
                        {
                            SetzeLösungAlsHint(model, solverFix);
                        }
                        catch (Exception ex)
                        {
                            model.ClearHints();
                            log?.Invoke($"  Teilplan: Warmstart für Schritt 2 übersprungen ({ex.Message}).");
                        }
                    }

                    // Schritt 2: Steht der Anteil der Fix-UNr fest, zählen nur noch
                    // die übrigen. Sonst weiter mit dem gemeinsamen Ziel, damit
                    // noch Fix-UNr dazukommen können.
                    var freieTerme = platziert.Keys
                        .Where(u => !teilplanFixUNr.Contains(u))
                        .Select(u => platziert[u] * TeilplanKoeffizient(u))
                        .ToList();
                    if (!fixBewiesen)
                        model.Maximize(LinearExpr.Sum(platzTerme));
                    else if (freieTerme.Count > 0)
                        model.Maximize(LinearExpr.Sum(freieTerme));
                    else
                        nurFixierte = true;
                }

                var solverA = new CpSolver();
                string paramsA =
                    $"max_time_in_seconds:{zeitlimitSekunden} num_search_workers:{workerTeil} random_seed:{randomSeed} log_search_progress:true";
                if (nurFixierte)
                {
                    log?.Invoke("  Teilplan: Alle UNr sind fixiert – Schritt 2 (übrige Unterrichte) entfällt.");
                }
                else if (teilplanGapWst > 0)
                {
                    // Absoluter Gap auf die (in Wochenstunden gemessene)
                    // Platzierungs-Zielfunktion: der Solver hört auf, sobald die
                    // aktuelle Platzierung höchstens teilplanGapWst Wochenstunden
                    // unter dem Optimum liegt. Fix-UNr sind nicht betroffen: Schritt 1
                    // rechnet ohne Gap, sein Ergebnis ist Untergrenze. Mit Ausgangsplan
                    // sind die Wochenstunden mit tieMult skaliert (Gleichstands-
                    // regel), daher den Gap ebenso skalieren.
                    paramsA += $" absolute_gap_limit:{teilplanGapWst * tieMult}";
                    log?.Invoke($"  Teilplan: Phase-A-Gap = {teilplanGapWst} Wochenstunden " +
                                $"(schneller; es können bis zu {teilplanGapWst} Std zusätzlich fallen).");
                }
                else
                {
                    log?.Invoke("  Teilplan: Phase-A-Gap = 0 (exakt, voller Optimalitätsbeweis).");
                }
                solverA.StringParameters = paramsA;
                using (var regA = HängeAbbruchAn(solverA, abbruch))
                {
                    var statusA = statusFix;
                    if (!nurFixierte)
                    {
                        reporter?.SetzeAbschnitt("Teilplan: möglichst viele Unterrichte unterbringen", zeitlimitSekunden);
                        statusA = solverA.Solve(model);
                        LogSolveErgebnis(log, !fixZuerst ? "Teilplan-A"
                                : fixBewiesen ? "Teilplan-A Schritt 2 (übrige Unterrichte)"
                                : "Teilplan-A Schritt 2 (alle Unterrichte)",
                            solverA, statusA, zeitlimitSekunden);

                        // Das gemeinsame Ziel exakt gelöst: Dann ist auch der Anteil
                        // der Fix-UNr bewiesen, selbst wenn Schritt 1 ins Zeitlimit lief.
                        if (statusA == CpSolverStatus.Optimal && teilplanGapWst <= 0)
                            fixBewiesen = true;
                    }

                    // Aus welchem Lauf stammt die Entscheidung? Bringt Schritt 2 trotz
                    // Warmstart nichts, gilt das Ergebnis von Schritt 1.
                    var solverErgebnis = nurFixierte ? solverFix : solverA;
                    if (!nurFixierte && !abbruch.IsCancellationRequested &&
                        statusA != CpSolverStatus.Optimal && statusA != CpSolverStatus.Feasible &&
                        (statusFix == CpSolverStatus.Optimal || statusFix == CpSolverStatus.Feasible))
                    {
                        log?.Invoke("  Teilplan: Schritt 2 brachte kein Ergebnis – es bleibt bei der Auswahl aus Schritt 1.");
                        solverErgebnis = solverFix;
                        statusA = CpSolverStatus.Feasible;
                    }

                    if (abbruch.IsCancellationRequested ||
                        (statusA != CpSolverStatus.Optimal && statusA != CpSolverStatus.Feasible))
                    {
                        // Grund festhalten: Nur „bewiesen unlösbar“ ist eine Aussage über
                        // den Plan; sonst lag es am Abbruch oder am Zeitlimit.
                        bewiesenInfeasible = !abbruch.IsCancellationRequested &&
                                             statusA == CpSolverStatus.Infeasible;
                        // Mit dem Häkchen „Fixierte Unterrichte nie weglassen“
                        // liegt es an den fixierten (ohne sie ginge immer ein Teilplan).
                        bool fixierteUnvereinbar = bewiesenInfeasible && fixierteBehalten &&
                                                   teilplanFixUNr.Count > 0;
                        if (fixierteUnvereinbar)
                        {
                            if (teilplanUrsache != null) teilplanUrsache.FixierteUnvereinbar = true;
                            if (teilplanErgebnis != null) teilplanErgebnis.FixierteUnvereinbar = true;
                        }
                        log?.Invoke("  Teilplan: " +
                            (abbruch.IsCancellationRequested ? "Lauf abgebrochen – kein Teilplan."
                             : fixierteUnvereinbar ? TeilplanFixierteUnvereinbarText
                             : bewiesenInfeasible ? TeilplanUnlösbarText
                             : TeilplanZeitlimitText(zeitlimitSekunden)));
                        return new List<(int quality, int badUnits, int[,] belegung, string label)>();
                    }

                    var gedroppt = new List<int>();
                    foreach (var kv in platziert)
                    {
                        int wert = (int)solverErgebnis.Value(kv.Value);
                        model.Add(kv.Value == wert);   // Entscheidung für Phase B fixieren
                        if (wert == 0) gedroppt.Add(kv.Key);
                    }

                    // Reiner Diagnose-Teilplan: hier ist die Frage beantwortet.
                    if (teilplanUrsache != null)
                    {
                        teilplanUrsache.Berechnet = true;
                        teilplanUrsache.Optimal = statusA == CpSolverStatus.Optimal;
                        teilplanUrsache.Weggelassen.AddRange(gedroppt.OrderBy(u => u));
                        return new List<(int quality, int badUnits, int[,] belegung, string label)>();
                    }

                    // Normaler Teilplan: Ergebnis von Phase A für die Ursachensuche
                    // nach dem Lauf festhalten (Button 10, nach Rückfrage).
                    if (teilplanErgebnis != null)
                    {
                        teilplanErgebnis.Berechnet = true;
                        teilplanErgebnis.Optimal = statusA == CpSolverStatus.Optimal && teilplanGapWst <= 0;
                        teilplanErgebnis.Weggelassen.AddRange(gedroppt.OrderBy(u => u));
                    }

                    int platzWst = platziert.Keys.Where(u => !gedroppt.Contains(u)).Sum(u => wstProUNr[u]);
                    int gesamtWst = platziert.Keys.Sum(u => wstProUNr[u]);
                    log?.Invoke($"  Teilplan: {platziert.Count - gedroppt.Count}/{platziert.Count} UNr platziert " +
                                $"({platzWst}/{gesamtWst} Wochenstunden).");

                    if (gedroppt.Count == 0)
                        log?.Invoke(fixRelax
                            ? "  Teilplan: alle UNr verplant – kein Unterricht fallengelassen. " +
                              "Welche Verstöße Fix-Relax dabei duldet, steht weiter unten."
                            : "  Teilplan: alle UNr fehlerfrei verplanbar – kein Unterricht fallengelassen.");
                    else
                    {
                        log?.Invoke($"  Teilplan: {gedroppt.Count} UNr NICHT verplant (im Editor als offen ladbar):");
                        if (teilplanMitStartplan)
                        {
                            int warImStart = gedroppt.Count(u => teilplanUNrImStart.Contains(u));
                            if (warImStart > 0)
                                log?.Invoke($"  Teilplan: davon {warImStart} im Ausgangsplan verplant (fallen jetzt neu weg).");
                        }
                        var fixGedroppt = gedroppt.Where(u => teilplanFixUNr.Contains(u)).ToList();
                        if (fixGedroppt.Count > 0)
                            log?.Invoke($"  Teilplan: ⚠ davon {fixGedroppt.Count} fixiert " +
                                        $"({fixGedroppt.Sum(u => wstProUNr[u])} Std). " +
                                        (fixBewiesen
                                            ? "Das ist nachweislich nötig: Mit weniger weggelassenen fixierten Stunden gibt es keinen Teilplan."
                                            : "NICHT bewiesen (Zeitlimit): Vielleicht hätten sie noch hineingepasst – " +
                                              "„Zeitlimit Sekunden“ (Tabelle PM) erhöhen."));
                        foreach (var unr in gedroppt.OrderBy(u => u))
                        {
                            int bIdx2 = blocks.FindIndex(bb => bb.UNr == unr);
                            var bl2 = blocks[bIdx2];
                            string fix = !teilplanFixUNr.Contains(unr) ? ""
                                : fixSlotAnzahl[bIdx2] >= bl2.Wst ? " [FIXIERT]"
                                : $" [FIXIERT: {fixSlotAnzahl[bIdx2]} von {bl2.Wst} Std]";
                            string warVerplant = teilplanMitStartplan && teilplanUNrImStart.Contains(unr)
                                ? " [war im Ausgangsplan verplant]" : "";
                            string fach = string.Join("/", bl2.Teile.Select(t => t.Fach).Distinct());
                            string kl = string.Join("/", bl2.Teile.SelectMany(t => t.Klassen).Distinct());
                            log?.Invoke($"    • UNr {unr}: {fach} {kl} ({wstProUNr[unr]} Std){fix}{warVerplant}");
                        }
                    }

                    // Mit Ausgangsplan oder nach Schritt 1: Phase B (Qualität, ggf.
                    // Stabilität) startet mit der Phase-A-Lösung als vollständigem,
                    // zulässigem Warmstart – so liefert sie auch bei knappem
                    // Zeitlimit sicher eine Lösung. Sonst bleibt es beim Greedy-Hint.
                    if (teilplanMitStartplan || fixZuerst)
                    {
                        try
                        {
                            if (SetzeLösungAlsHint(model, solverErgebnis))
                                log?.Invoke("  Teilplan: Phase B startet mit der Phase-A-Lösung (vollständiger Warmstart).");
                        }
                        catch (Exception ex)
                        {
                            model.ClearHints();
                            log?.Invoke($"  Teilplan: Warmstart für Phase B übersprungen ({ex.Message}).");
                        }
                    }
                }
            }

            // =====================================================
            // VORABPRÜFUNG DES STARTPLANS (nur wenn startplanPrüfung != null)
            // Der Ausgangsplan wird dem fertigen Modell (alle harten Regeln inkl.
            // Fix-Relax-Duldungen) als ANNAHMEN vorgelegt: x[b,s] = Startplan.
            //   lösbar   -> der Startplan ist zulässig
            //   unlösbar -> CP-SAT nennt eine Teilmenge der Annahmen, die schon
            //               allein unlösbar ist (Kern). Sie wird per Weglass-Test
            //               verkleinert, damit nur die beteiligten Stunden bleiben.
            // Es wird nichts optimiert und keine Lösung zurückgegeben.
            // =====================================================
            if (startplanPrüfung != null)
            {
                startplanPrüfung.Geprüft = true;

                // Annahmen: (1) jede Zelle des Startplans (x = 1 bzw. x = 0),
                // (2) jede Fixierung (x = 1). Liegt eine fixierte Stunde im
                // Startplan, ist es dasselbe Literal (wird als "fix" markiert);
                // fehlt sie im Startplan, widersprechen sich beide Annahmen.
                // Unterrichte mit UNVERPLANTEN Stunden (weniger Stunden im Startplan
                // als gefordert, z. B. geparkt, Teilplan oder neu in der UV): nur
                // die vorhandenen Stunden festlegen, die übrigen Slots offen lassen
                // – die fehlenden Stunden platziert der Solver ohnehin frei. Sonst
                // meldete die Prüfung hier einen Schein-Konflikt.
                var litNachIndex = new Dictionary<int, (ILiteral lit, int b, int s, bool belegt, bool fix)>();
                for (int b = 0; b < B; b++)
                {
                    int imStartplan = 0;
                    for (int s = 0; s < S; s++)
                        if (ausgangsplan != null && ausgangsplan.ContainsKey(b * S + s)) imStartplan++;
                    int sollWst = (fixRelax && fixSlotAnzahl[b] > blocks[b].Wst) ? fixSlotAnzahl[b] : blocks[b].Wst;
                    bool unvollständig = imStartplan < sollWst;
                    if (unvollständig)
                        startplanPrüfung.Unverplant.Add((b, sollWst - imStartplan));

                    for (int s = 0; s < S; s++)
                    {
                        bool belegt = ausgangsplan != null && ausgangsplan.ContainsKey(b * S + s);
                        if (!belegt && unvollständig) continue;   // offen lassen
                        ILiteral lit = belegt ? x[b, s] : x[b, s].Not();
                        litNachIndex[lit.GetIndex()] = (lit, b, s, belegt, false);
                    }
                }
                foreach (var (fbIdx, fsIdx) in fixAnnahmen)
                {
                    ILiteral fixLit = x[fbIdx, fsIdx];
                    litNachIndex[fixLit.GetIndex()] = (fixLit, fbIdx, fsIdx, true, true);
                }

                // Ein Worker: Annahmen-Kerne werden so verlässlich geliefert, und
                // bei (fast) vollständig festgelegtem x ist das reine Propagation.
                var prüfSolver = new CpSolver();
                CpSolverStatus PrüfeMit(List<int> indizes, int sekunden, bool presolve = true)
                {
                    // Nach „Abbrechen“ keinen weiteren Lauf starten. Unknown heißt an
                    // allen Aufrufstellen „keine Aussage“.
                    if (abbruch.IsCancellationRequested) return CpSolverStatus.Unknown;
                    model.ClearAssumptions();
                    model.AddAssumptions(indizes.Select(i => litNachIndex[i].lit));
                    prüfSolver.StringParameters = $"max_time_in_seconds:{sekunden} num_search_workers:1" +
                                                  (presolve ? "" : " cp_model_presolve:false");
                    using var regPrüf = HängeAbbruchAn(prüfSolver, abbruch);
                    return prüfSolver.Solve(model);
                }
                List<int> KernAusLetztemSolve(List<int> annahmen)
                {
                    var erlaubt = new HashSet<int>(annahmen);
                    return prüfSolver.SufficientAssumptionsForInfeasibility()
                        .Where(erlaubt.Contains).Distinct().ToList();
                }

                var uhrSuche = System.Diagnostics.Stopwatch.StartNew();
                const int maxKonflikte = 100;
                const double maxSekundenSuche = 120;      // Konflikte sammeln
                const double maxSekundenEingrenzen = 120; // danach eingrenzen

                // Eingrenzen GEGEN einen lösbaren Hintergrund (der Rest des
                // Startplans, der nach dem Sammeln übrig und zulässig ist): jede
                // Stelle des Konflikts probeweise weglassen; bleibt es unlösbar,
                // gehört sie nicht dazu. Weil fast alles festliegt, ist jeder
                // Versuch reine Propagation und damit schnell.
                List<int> MinimiereMitHintergrund(List<int> kern, List<int> hintergrund,
                    System.Diagnostics.Stopwatch uhr, out bool minimal)
                {
                    minimal = true;
                    var k = kern.ToList();
                    foreach (var kandidat in kern)
                    {
                        if (k.Count <= 1) break;
                        if (abbruch.IsCancellationRequested ||
                            uhr.Elapsed.TotalSeconds > maxSekundenEingrenzen) { minimal = false; break; }
                        var probe = new List<int>(hintergrund);
                        probe.AddRange(k.Where(i => i != kandidat));
                        if (PrüfeMit(probe, 3) == CpSolverStatus.Infeasible)
                            k.Remove(kandidat);
                    }
                    return k;
                }

                // Rückfall, wenn der Rest NICHT nachweislich lösbar ist: Weglass-
                // Test nur innerhalb des Kerns (langsamer, daher begrenzt).
                List<int> MinimiereOhneHintergrund(List<int> kern,
                    System.Diagnostics.Stopwatch uhr, out bool minimal)
                {
                    minimal = true;
                    if (kern.Count <= 4) return kern;
                    if (kern.Count > 400) { minimal = false; return kern; }
                    int versuche = 0;
                    foreach (var kandidat in kern.ToList())
                    {
                        if (!kern.Contains(kandidat)) continue;
                        if (kern.Count <= 1) break;
                        if (versuche >= 20 || abbruch.IsCancellationRequested ||
                            uhr.Elapsed.TotalSeconds > maxSekundenEingrenzen)
                        { minimal = false; break; }
                        versuche++;
                        var probe = kern.Where(i => i != kandidat).ToList();
                        if (PrüfeMit(probe, 3) == CpSolverStatus.Infeasible)
                        {
                            var neu = KernAusLetztemSolve(probe);
                            kern = neu.Count > 0 && neu.Count < probe.Count ? neu : probe;
                        }
                    }
                    return kern;
                }

                var aktiv = new HashSet<int>(litNachIndex.Keys);
                reporter?.SetzePhase("Vorabprüfung des Ausgangsplans: Hält er alle harten Regeln ein? (höchstens 30 s)");
                var stPrüf = PrüfeMit(aktiv.ToList(), 30);

                if (stPrüf == CpSolverStatus.Optimal || stPrüf == CpSolverStatus.Feasible)
                {
                    startplanPrüfung.Zulässig = true;
                }
                else if (stPrüf != CpSolverStatus.Infeasible)
                {
                    startplanPrüfung.Unklar = true;
                    startplanPrüfung.VomNutzerAbgebrochen = abbruch.IsCancellationRequested;
                }
                else
                {
                    // PHASE 1 – ALLE Konflikte sammeln (schnell, ohne Eingrenzen):
                    // Kern finden, dann die Startplan-Annahmen der beteiligten
                    // Blöcke freigeben (die Fixierungen bleiben) und weiterprüfen.
                    // So zeigen sich auch Folgekonflikte einer Fixierung.
                    var kerne = new List<List<int>>();
                    bool restLösbar = false;
                    while (true)
                    {
                        reporter?.SetzePhase("Vorabprüfung des Ausgangsplans: Konflikte sammeln – " +
                                             $"bisher {kerne.Count} (höchstens rund {(int)maxSekundenSuche} s)");
                        var liste = aktiv.ToList();
                        var kern = KernAusLetztemSolve(liste);

                        // Leerer Kern: oft erkennt der Presolve die Unlösbarkeit und
                        // liefert dann keinen. Ohne Presolve noch einmal versuchen.
                        if (kern.Count == 0 && PrüfeMit(liste, 30, presolve: false) == CpSolverStatus.Infeasible)
                            kern = KernAusLetztemSolve(liste);

                        // Abbruch durch den Nutzer: kein Ergebnis dieses Durchgangs,
                        // die schon gefundenen Konflikte bleiben erhalten.
                        if (kern.Count == 0 && abbruch.IsCancellationRequested) break;

                        if (kern.Count == 0)
                        {
                            if (kerne.Count == 0)
                                // Ist das Modell schon ganz ohne Startplan und ohne
                                // Fixierungen unlösbar? (Dann liegt es nicht am Startplan.)
                                startplanPrüfung.ModellOhneAnnahmenUnlösbar =
                                    PrüfeMit(new List<int>(), 20) == CpSolverStatus.Infeasible;
                            else
                                startplanPrüfung.WeitereNichtBenannt = true;
                            break;
                        }
                        kerne.Add(kern);

                        // Freigeben: Startplan-Annahmen der beteiligten Blöcke.
                        // Besteht der Kern NUR aus Fixierungen, diese ebenfalls
                        // (sonst käme die Suche nicht weiter).
                        var kernBlöcke = new HashSet<int>(kern.Select(i => litNachIndex[i].b));
                        bool nurFix = kern.All(i => litNachIndex[i].fix);
                        aktiv.RemoveWhere(i => kernBlöcke.Contains(litNachIndex[i].b) &&
                                               (nurFix || !litNachIndex[i].fix));

                        if (kerne.Count >= maxKonflikte || uhrSuche.Elapsed.TotalSeconds > maxSekundenSuche)
                        {
                            startplanPrüfung.Abgebrochen = true;
                            break;
                        }

                        var stWeiter = PrüfeMit(aktiv.ToList(), 15);
                        if (stWeiter == CpSolverStatus.Optimal || stWeiter == CpSolverStatus.Feasible)
                        {
                            restLösbar = true;                    // alle Konflikte gefunden
                            break;
                        }
                        if (abbruch.IsCancellationRequested) break;
                        if (stWeiter != CpSolverStatus.Infeasible)
                        {
                            startplanPrüfung.WeitereUnklar = true; // Zeitlimit
                            break;
                        }
                    }
                    startplanPrüfung.VomNutzerAbgebrochen = !restLösbar && abbruch.IsCancellationRequested;

                    // PHASE 2 – jeden Konflikt eingrenzen.
                    var hintergrund = aktiv.ToList();
                    var uhrEingrenzen = System.Diagnostics.Stopwatch.StartNew();
                    if (kerne.Any(k => k.Count > 1))
                        reporter?.SetzePhase($"Vorabprüfung des Ausgangsplans: {kerne.Count} Konflikt(e) eingrenzen " +
                                             $"(höchstens rund {(int)maxSekundenEingrenzen} s)");
                    foreach (var kernRoh in kerne)
                    {
                        bool minimal = true;
                        var kern = kernRoh.Count <= 1 ? kernRoh
                            : restLösbar ? MinimiereMitHintergrund(kernRoh, hintergrund, uhrEingrenzen, out minimal)
                                         : MinimiereOhneHintergrund(kernRoh, uhrEingrenzen, out minimal);

                        var konflikt = new StartplanPruefErgebnis.Konflikt { Minimal = minimal };
                        foreach (var i in kern)
                        {
                            var info = litNachIndex[i];
                            if (info.fix)
                                konflikt.FixKern.Add((info.b, info.s,
                                    ausgangsplan != null && ausgangsplan.ContainsKey(info.b * S + info.s)));
                            else
                                konflikt.Kern.Add((info.b, info.s, info.belegt));
                        }
                        startplanPrüfung.Konflikte.Add(konflikt);
                    }
                }

                model.ClearAssumptions();
                return new List<(int quality, int badUnits, int[,] belegung, string label)>();
            }

            model.Maximize(qualityExpr);

            // Ausgangsplan-Hints: Nur die BELEGTEN Slots bekommen einen Hint=1.
            // Unbelegte Slots erhalten KEINEN expliziten Hint (OR-Tools nimmt für
            // BoolVars ohne Hint intern 0 an). Das vermeidet widersprüchliche Hints
            // bei Blöcken mit Wst>1, bei denen mehrere Slots gleichzeitig =1 sein
            // müssen — früheres Setzen aller anderen auf 0 überschrieb die 1-Hints
            // der weiteren belegten Slots und erzeugte inkonsistente Startwerte.
            // Im Teilplan-Modus setzt bereits Phase A die Hints (mit Ausgangsplan:
            // Phase-A-Lösung als Warmstart) – hier nicht noch einmal, sonst
            // enthielte das Modell doppelte Hint-Variablen (ungültig für CP-SAT).
            if (ausgangsplan != null && !teilplanModus)
            {
                foreach (var kvp in ausgangsplan)
                {
                    int bIdx = kvp.Key / S;
                    int sIdx = kvp.Key % S;
                    if (bIdx < 0 || bIdx >= B || sIdx < 0 || sIdx >= S) continue;
                    model.AddHint(x[bIdx, sIdx], 1);
                }
            }

            // =====================================================
            // SCHNELLER SOLVER – Hebel 4: GREEDY-START-HINT
            // Nur wenn KEIN Ausgangsplan-Hint vorliegt (also beim ersten Plan).
            // Hints sind unverbindlich: eine partielle/nicht perfekte Zuordnung
            // ist unkritisch, sie gibt CP-SAT nur einen warmen Start und damit
            // früh eine gute Schranke. Fehler hier dürfen den Lauf nie kippen.
            // =====================================================
            if (_schnell != null && _schnell.GreedyStartHint
                && (ausgangsplan == null || ausgangsplan.Count == 0))
            {
                try
                {
                    var greedy = BaueGreedyHint(blocks, slots, B, S);
                    foreach (var (bIdx, sIdx) in greedy)
                        model.AddHint(x[bIdx, sIdx], 1);
                    if (greedy.Count > 0)
                        log?.Invoke($"  Schneller Solver: Greedy-Hint für {greedy.Count} Stunden gesetzt.");
                }
                catch (Exception ex)
                {
                    log?.Invoke($"  Schneller Solver: Greedy-Hint übersprungen ({ex.Message}).");
                }
            }

            // =====================================================
            // SOLVER
            // =====================================================
            var solver = new CpSolver();
            // Hebel 1: Gap-Limit – Optimalitätsbeweis abbrechen, sobald die
            // Lücke klein genug ist. InvariantCulture erzwingt den Dezimalpunkt,
            // den CP-SAT beim Parsen erwartet (nicht das deutsche Komma).
            int workerHaupt = SolverWorkerAnzahl();
            string schnellParams =
                $"max_time_in_seconds:{zeitlimitSekunden} num_search_workers:{workerHaupt} random_seed:{randomSeed} log_search_progress:true";
            if (_schnell != null)
                schnellParams += " relative_gap_limit:" +
                    _schnell.RelativeGapLimit.ToString(System.Globalization.CultureInfo.InvariantCulture);
            solver.StringParameters = schnellParams;
            LogSolverKerne(log, workerHaupt);

            // Harter Abbruch-Hebel: StopSearch() wird direkt beim Cancel
            // ausgelöst und nicht erst, wenn CP-SAT die nächste Zwischenlösung
            // meldet. Ohne das wirkte ein Abbruch in der Beweisphase (keine
            // neuen Lösungen mehr) oder bei einem Infeasible-Lauf erst nach
            // Ablauf von max_time_in_seconds — bei Zeitlimit 200 also bis zu
            // 200 s später. Der Callback-Hebel in FortschrittCallback bleibt
            // als zweite Sicherung bestehen.
            using var abbruchReg = HängeAbbruchAn(solver, abbruch);

            var lösungen = new List<(int quality, int badUnits, int[,] belegung, string label)>();

            string labelPrefix = tauschKey == null
                ? "oT"
                : "T_" + tauschKey;

            // Fortschritts-/Abbruch-Callback (nur wenn ein Reporter vorliegt).
            // liveState ist optional unabhängig vom reporter: der Callback
            // wird auch gebraucht, wenn nur Live-Export, aber keine
            // UI-Fortschrittsanzeige gewünscht ist.
            var progressCb = (reporter != null || liveState != null)
                ? new FortschrittCallback(reporter, abbruch, badEinheiten,
                    liveState: liveState, x: x, blocks: blocks, slots: slots,
                    labelPrefix: labelPrefix, log: log)
                : null;

            // Nach einem Abbruch gar nicht erst starten: StopSearch() greift nur
            // in einen LAUFENDEN Solve; ein danach gestarteter Lauf würde sein
            // volles Zeitlimit ausschöpfen.
            if (abbruch.IsCancellationRequested)
            {
                log?.Invoke($"  {labelPrefix}: Abbruch angefordert – Solve wird nicht mehr gestartet.");
                return lösungen;
            }

            // =====================================================
            // FIX-RELAX, SCHRITT 1: Wie viele geduldete Verstöße sind nötig?
            // Ob eine Lücke zwischen fixierten Stunden (oder ein zu kurzer Tag)
            // gefüllt werden kann, hängt am ganzen Plan. Deshalb wird zuerst nur
            // die Zahl dieser Verstöße minimiert und danach als harte Grenze
            // gesetzt. Schritt 2 ist die normale Suche mit derselben Zielfunktion
            // wie ohne Fix-Relax; sie startet mit der Lösung aus Schritt 1 und
            // hat deshalb von Anfang an einen gültigen Plan.
            // Schritt 1 läuft ohne Gap-Limit: Die Grenze soll genau sein.
            // Findet er keinen Plan, gilt sein Status (unlösbar bzw. Zeitlimit)
            // für den ganzen Lauf – Schritt 2 hat dasselbe Modell.
            // =====================================================
            var status = CpSolverStatus.Unknown;
            bool planAusSchritt1 = false;
            bool schritt2 = true;
            var solverDuld = new CpSolver();
            using var abbruchRegDuld = HängeAbbruchAn(solverDuld, abbruch);

            if (duldSumme is not null)
            {
                string phaseVorher = reporter?.Phase;
                reporter?.SetzePhase($"{phaseVorher} – Schritt 1 von 2: geduldete Verstöße minimieren");

                solverDuld.StringParameters =
                    $"max_time_in_seconds:{zeitlimitSekunden} num_search_workers:{workerHaupt} random_seed:{randomSeed} log_search_progress:true";
                model.Minimize(duldSumme);
                reporter?.SetzeAbschnitt("Fix-Relax: geduldete Verstöße minimieren", zeitlimitSekunden);
                status = solverDuld.Solve(model);
                model.Maximize(qualityExpr);

                planAusSchritt1 = status == CpSolverStatus.Optimal || status == CpSolverStatus.Feasible;
                if (planAusSchritt1)
                {
                    long nötig = solverDuld.Value(duldSumme);
                    model.Add(duldSumme <= nötig);

                    int Anzahl(List<BoolVar> vars) => vars.Count(v => solverDuld.Value(v) == 1);
                    string aufteilung = nötig == 0 ? "" :
                        $" (DoppelHohl {Anzahl(duldDoppelHohlVars)}, DreifachHohl {Anzahl(duldDreifachHohlVars)}, " +
                        $"Hohlstunden über dem Wochenmaximum {duldHohlWocheVars.Sum(v => solverDuld.Value(v))}, " +
                        $"zu kurze Tage {Anzahl(duldStdTagVars)}" +
                        (duldVberErsteVars.Count > 0
                            ? $", Vber 1. Stunde ohne Unterricht danach {Anzahl(duldVberErsteVars)}" : "") + ")";
                    log?.Invoke($"[Solver] {labelPrefix} Fix-Relax Schritt 1: {status} nach {solverDuld.WallTime():F1}s " +
                                $"von max. {zeitlimitSekunden}s — " +
                                (status == CpSolverStatus.Optimal
                                    ? (nötig == 0
                                        ? "alle Regeln, die Fix-Relax hier dulden könnte, sind einhaltbar."
                                        : $"unvermeidbare Verstöße: {nötig}{aufteilung}; mehr werden nicht geduldet.")
                                    : $"nötige Verstöße: höchstens {nötig}{aufteilung}, mindestens " +
                                      $"{Math.Max(0, solverDuld.BestObjectiveBound):F0}. Das Minimum ist nicht bewiesen – mit höherem " +
                                      "Zeitlimit (Tabelle PM) ginge es vielleicht mit weniger."));

                    try
                    {
                        SetzeLösungAlsHint(model, solverDuld);
                    }
                    catch (Exception ex)
                    {
                        // Ohne Warmstart geht es auch, nur langsamer.
                        model.ClearHints();
                        log?.Invoke($"  Fix-Relax: Warmstart für Schritt 2 übersprungen ({ex.Message}).");
                    }
                    schritt2 = !abbruch.IsCancellationRequested;
                }
                else
                {
                    LogSolveErgebnis(log, labelPrefix + " Fix-Relax Schritt 1", solverDuld, status, zeitlimitSekunden);
                    schritt2 = false;
                }

                if (phaseVorher != null) reporter?.SetzePhase(phaseVorher);
            }

            // Phase 1: Beste Lösung
            if (schritt2)
            {
                reporter?.SetzeAbschnitt("Plan nahe am Ausgangsplan suchen", zeitlimitSekunden);
                status = progressCb != null ? solver.Solve(model, progressCb) : solver.Solve(model);
                LogSolveErgebnis(log, labelPrefix + "_1", solver, status, zeitlimitSekunden);
            }

            // Schritt 2 entfiel (Abbruch) oder brachte trotz Warmstart nichts:
            // Der Plan aus Schritt 1 hält alle Regeln ein und bleibt erhalten.
            if (planAusSchritt1 &&
                (!schritt2 || (status != CpSolverStatus.Optimal && status != CpSolverStatus.Feasible)))
            {
                log?.Invoke($"  {labelPrefix}: Es bleibt beim Plan aus Schritt 1 " +
                            "(alle Regeln eingehalten, Qualität nicht optimiert).");
                solver = solverDuld;
                status = CpSolverStatus.Feasible;
            }

            if (status != CpSolverStatus.Optimal && status != CpSolverStatus.Feasible)
            {
                string laufKontext = tauschKey == null ? "OhneTausch" : $"Tausch [{tauschKey}]";

                // Abgebrochener Lauf: CP-SAT meldet nach StopSearch() ohne
                // gefundene Lösung ebenfalls "Unknown". Das ist hier aber kein
                // abgelaufenes Zeitlimit, und vor allem darf jetzt NICHT die
                // Diagnose-Kaskade anlaufen — die ist genau das, was den
                // Abbruch bisher zusätzlich in die Länge gezogen hat.
                if (abbruch.IsCancellationRequested)
                {
                    log?.Invoke($"  {labelPrefix}: Abbruch – keine Lösung, Ursachensuche wird übersprungen ({laufKontext}).");
                    return lösungen;
                }

                if (status == CpSolverStatus.Unknown)
                {
                    DiagLog(log, $"  [Diagnose] Zeitlimit abgelaufen – Lösbarkeit unbekannt ({laufKontext})");
                    DiagLog(log, $"  [Diagnose] Status: {status}");
                    DiagLog(log, $"  [Diagnose] Keine Aussage möglich. Zeitlimit in Tabelle PM erhöhen.");
                    return lösungen;
                }

                // Ab hier: status == Infeasible → bewiesen unlösbar
                bewiesenInfeasible = true;
                DiagLog(log, $"  [Diagnose] BEWIESEN unlösbar – keine Lösung existiert ({laufKontext})");
                DiagLog(log, $"  [Diagnose] Status: {status}");
                DiagLog(log, $"  [Diagnose] Blöcke: {B}, Slots: {S}");
                DiagLog(log, $"  [Diagnose] Lehrer: {lehrerListe.Count}, Gesamt-Wst: {blocks.Sum(b => b.Wst)}");

                // Fix-Slot Lehrer-Doppelbelegungen (A/B-Wochen-aware)
                var fixKonflikte = new List<string>();
                foreach (var slot in slots.Where(s => s.FixUNrn.Count > 1))
                {
                    var lehrerMitWg = new Dictionary<string, string>(); // lehrer → WochenGruppe
                    foreach (var unr in slot.FixUNrn)
                    {
                        var block = blocks.FirstOrDefault(b => b.UNr == unr);
                        if (block == null) continue;
                        string wg = (block.WochenGruppe ?? "").Trim();
                        foreach (var t in block.Teile)
                        {
                            if (lehrerMitWg.TryGetValue(t.Lehrer, out string vorhandenesWg))
                            {
                                // Kein Konflikt wenn A-Woche gegen B-Woche
                                if ((vorhandenesWg == "A" && wg == "B") || (vorhandenesWg == "B" && wg == "A"))
                                    continue;
                                fixKonflikte.Add($"{slot.WTag} Std.{slot.Stunde}: Lehrer {t.Lehrer} doppelt fixiert");
                            }
                            else
                            {
                                lehrerMitWg[t.Lehrer] = wg;
                            }
                        }
                    }
                }
                foreach (var k in fixKonflikte)
                    DiagLog(log, $"  [Diagnose] Fix-Lehrer-Konflikt: {k}");

                // Klassen mit zu wenigen Slots – dieselbe Prüfung wie vor dem Lauf
                // (KKK, A/B-Woche und Fixierungen berücksichtigt). Die bloße Summe
                // der Wst meldete gleichzeitig liegende Unterrichte (gleiches KKK,
                // z. B. alle Vber-Zeilen) zu Unrecht (591).
                foreach (var k in SlotPruefung.PruefeKlassen(blocks, slots, _klassenGruppen, verbotMinus2Lehrer)
                             .Where(k => k.ZuWenig))
                    DiagLog(log, $"  [Diagnose] ⚠️ {SlotPruefung.Klassentext(k)}");

                // Lehrkräfte mit zu wenig freien Slots (ALLE, nicht nur die mit den
                // meisten Stunden; A/B-Woche und Fixierungen berücksichtigt).
                foreach (var l in SlotPruefung.PruefeLehrer(blocks, slots, verbotMinus2Lehrer, _klassenGruppen,
                             HarteFreieTage(extraFreieTage, lehrerFreiTageMinus3, lehrerFreiTageMinus2, verbotMinus2Lehrer))
                             .Where(l => l.ZuWenig))
                    DiagLog(log, $"  [Diagnose] ⚠️ Lehrer {SlotPruefung.Lehrertext(l, slots)}");

                // Gruppen mit unmöglichen Doppelstunden (UNr-übergreifend je
                // Klasse/Fach): weniger mögliche Doppelslot-Positionen als das
                // aggregierte Dopp.Std.-Minimum der Gruppe.
                foreach (var g in doppelG.Gruppen)
                {
                    int minD = g.MinDoppel;
                    if (minD == 0) continue;
                    var dVarsB = new List<BoolVar>();
                    for (int s = 0; s < S - 1; s++)
                        if (g.D[s] != null) dVarsB.Add(g.D[s]);
                    if (dVarsB.Count < minD)
                        DiagLog(log, $"  [Diagnose] Klasse {g.Klasse}/Fach {g.Fach}: minD={minD} aber nur {dVarsB.Count} mögliche Doppelslots");
                }

                // =====================================================
                // ERWEITERTE FIXUNR-DIAGNOSE (KKK-aware)
                // =====================================================
                DiagLog(log, "  [Diagnose] === Erweiterte FixUNrn-Prüfung ===");

                // 1) Klassen-Doppelbelegung in Fix-Slots (KKK- und A/B-Wochen-aware)
                foreach (var slot in slots.Where(s => s.FixUNrn.Count > 1))
                {
                    // HashSet statt List → keine Mehrfacheinträge bei Blöcken mit mehreren Teilen
                    var klassenImSlot = new Dictionary<string, HashSet<(int unr, string kkk, string wg)>>();
                    foreach (var unr in slot.FixUNrn)
                    {
                        var block = blocks.FirstOrDefault(b => b.UNr == unr);
                        if (block == null) continue;
                        string kkk = (block.KKK ?? "").Trim();
                        string wg  = (block.WochenGruppe ?? "").Trim();
                        // Pro Block eindeutige Klassen (alle Teile zusammen, dedupliziert)
                        foreach (var k in block.Teile.SelectMany(t => t.Klassen).Distinct())
                        {
                            if (!klassenImSlot.ContainsKey(k))
                                klassenImSlot[k] = new HashSet<(int, string, string)>();
                            klassenImSlot[k].Add((unr, kkk, wg));
                        }
                    }
                    foreach (var kv in klassenImSlot.Where(kv => kv.Value.Count > 1))
                    {
                        // A-Woche vs B-Woche: kein Konflikt
                        var wgGruppen = kv.Value.Select(x => x.wg).Distinct().ToList();
                        bool nurABWochen = wgGruppen.Count == 2 &&
                                          ((wgGruppen[0] == "A" && wgGruppen[1] == "B") ||
                                           (wgGruppen[0] == "B" && wgGruppen[1] == "A"));
                        if (nurABWochen) continue;

                        // Konflikt nur wenn unterschiedliche oder leere KKK
                        // (case-insensitiv, s. ClassConstraint.cs)
                        var gruppen = kv.Value.GroupBy(x => x.kkk, System.StringComparer.OrdinalIgnoreCase).ToList();
                        bool konflikt = kv.Value.Any(x => string.IsNullOrEmpty(x.kkk)) || gruppen.Count > 1;
                        if (konflikt)
                        {
                            var unrTxt = string.Join(",", kv.Value.Select(x =>
                                $"{x.unr}(KKK={(string.IsNullOrEmpty(x.kkk) ? "-" : x.kkk)}" +
                                $"{(string.IsNullOrEmpty(x.wg) ? "" : "/" + x.wg)})"));
                            DiagLog(log, $"  [Diagnose] Fix-Klassen-Konflikt: {slot.WTag} Std.{slot.Stunde}: Klasse {kv.Key} → {unrTxt}");
                        }
                    }
                }

                // 1b) Fachraum-Gruppen-Konflikt in Fix-Slots (A/B-Wochen-aware,
                // exakt dieselbe Zählung wie im Solver-Modell RoomConstraint.cs:
                // A-Woche-Blöcke + Blöcke ohne Wochengruppe zählen zur A-Summe,
                // B-Woche-Blöcke + Blöcke ohne Wochengruppe zur B-Summe. Anders
                // als bei der Klassenregel gibt es hier KEINE KKK-Ausnahme —
                // ein Fachraum-Limit gilt unabhängig vom KKK, da es um die
                // physische Raumkapazität geht, nicht um Klassenkonflikte.
                if (fachraumLimit != null && fachraumLimit.Count > 0)
                {
                    foreach (var slot in slots.Where(s => s.FixUNrn.Count > 1))
                    {
                        foreach (var fg in fachraumLimit)
                        {
                            var beteiligte = slot.FixUNrn
                                .Select(unr => blocks.FirstOrDefault(b => b.UNr == unr))
                                .Where(b => b != null && b.FachraumBedarf(fg.Key) > 0)
                                .ToList();
                            if (beteiligte.Count == 0) continue;

                            var beteiligteA = beteiligte.Where(b => (b.WochenGruppe ?? "").Trim() != "B").ToList();
                            var beteiligteB = beteiligte.Where(b => (b.WochenGruppe ?? "").Trim() != "A").ToList();

                            // Summierter Raumbedarf (je Teil einzeln), nicht Blockanzahl.
                            int bedarfA = beteiligteA.Sum(b => b.FachraumBedarf(fg.Key));
                            int bedarfB = beteiligteB.Sum(b => b.FachraumBedarf(fg.Key));

                            if (bedarfA > fg.Value)
                                DiagLog(log,
                                    $"  [Diagnose] Fix-Fachraum-Konflikt: {slot.WTag} Std.{slot.Stunde}: " +
                                    $"{bedarfA} Fachraum-Belegungen der Fachgruppe '{fg.Key}' gleichzeitig " +
                                    $"(A-Woche, max {fg.Value}) → {string.Join(", ", beteiligteA.Select(b => $"UNr{b.UNr}"))}");
                            if (bedarfB > fg.Value)
                                DiagLog(log,
                                    $"  [Diagnose] Fix-Fachraum-Konflikt: {slot.WTag} Std.{slot.Stunde}: " +
                                    $"{bedarfB} Fachraum-Belegungen der Fachgruppe '{fg.Key}' gleichzeitig " +
                                    $"(B-Woche, max {fg.Value}) → {string.Join(", ", beteiligteB.Select(b => $"UNr{b.UNr}"))}");
                        }
                    }
                }

                // 2) FixUNr vs. -3 Sperre (Lehrer oder Klasse)
                foreach (var slot in slots.Where(s => s.FixUNrn.Count > 0))
                {
                    foreach (var unr in slot.FixUNrn)
                    {
                        var block = blocks.FirstOrDefault(b => b.UNr == unr);
                        if (block == null) continue;
                        if (ZeitwunschUnterricht.Gesperrt(slot, block, verbotMinus2Lehrer))
                            DiagLog(log, $"  [Diagnose] FixUNr {unr} ({slot.WTag} Std.{slot.Stunde}): die UNr selbst ist dort gesperrt " +
                                         $"({ZeitwunschUnterricht.Wert(slot, block)} im Blatt ZWU)!");
                        foreach (var t in block.Teile)
                        {
                            if (slot.LehrerWunsch.TryGetValue(t.Lehrer, out int lw) && lw == -3)
                                DiagLog(log, $"  [Diagnose] FixUNr {unr} ({slot.WTag} Std.{slot.Stunde}): Lehrer {t.Lehrer} hat -3 Sperre!");
                            foreach (var k in t.Klassen)
                            {
                                // Ausnahmen ZWK: block-weit abgeschaltete -3-Sperre
                                // -> kein Fix-vs-Sperre-Konflikt.
                                if (AusnahmenZwk.Aktuell.IstIgnoriert(block, k)) continue;
                                if (slot.KlassenWunsch.TryGetValue(k, out int kw) && kw == -3)
                                    DiagLog(log, $"  [Diagnose] FixUNr {unr} ({slot.WTag} Std.{slot.Stunde}): Klasse {k} hat -3 Sperre!");
                            }
                        }
                    }
                }

                // 3) FixUNr-Anzahl gegen Wochenstunden
                var fixCount = new Dictionary<int, List<string>>();
                foreach (var slot in slots)
                    foreach (var unr in slot.FixUNrn)
                    {
                        if (!fixCount.ContainsKey(unr)) fixCount[unr] = new List<string>();
                        fixCount[unr].Add($"{slot.WTag} Std.{slot.Stunde}");
                    }
                foreach (var kv in fixCount)
                {
                    var block = blocks.FirstOrDefault(b => b.UNr == kv.Key);
                    if (block == null)
                    {
                        DiagLog(log, $"  [Diagnose] FixUNr {kv.Key}: kein passender Block (ignoriert oder fehlt in U-Verteilung)");
                        continue;
                    }
                    if (kv.Value.Count > block.Wst)
                        DiagLog(log, $"  [Diagnose] FixUNr {kv.Key}: {kv.Value.Count}× fixiert ({string.Join(", ", kv.Value)}) aber Wst={block.Wst}");
                }

                // 4) Tagesregel-Verletzung in FixUNrn
                foreach (var unr in fixCount.Keys)
                {
                    var block = blocks.FirstOrDefault(b => b.UNr == unr);
                    if (block == null) continue;
                    if (BlockBeliebigOft(block)) continue; // "beliebig oft am Tag"
                    int maxD = block.Teile.Max(t => t.MaxDoppel);
                    int tagesLimit = (maxD == 0 && block.Wst >= 2) ? 1 : 2;

                    var tagesAnzahl = new Dictionary<string, int>();
                    foreach (var slot in slots)
                        if (slot.FixUNrn.Contains(unr))
                        {
                            if (!tagesAnzahl.ContainsKey(slot.WTag)) tagesAnzahl[slot.WTag] = 0;
                            tagesAnzahl[slot.WTag]++;
                        }
                    foreach (var kv in tagesAnzahl.Where(kv => kv.Value > tagesLimit))
                        DiagLog(log, $"  [Diagnose] FixUNr {unr}: {kv.Value}× am {kv.Key} fixiert, Tagesregel max {tagesLimit}");
                }

                DiagLog(log, "  [Diagnose] === Ende erweiterte Prüfung ===");

                // Ursachensuche zurückgestellt: Der Aufrufer (Planen) rechnet
                // gleich noch einmal (ohne Kappungen bzw. mit Fix-Relax). Weder Dialog noch Diagnose-Kaskade hier —
                // bewiesenInfeasible ist bereits true, ohneLösungen bleibt leer,
                // sodass Fix-Relax anläuft. Scheitert Fix-Relax, wird die
                // Ursachensuche dort (fixRelax-Lauf ohne dieses Flag) bzw. in
                // Planen nachgeholt.
                if (ursachensucheUnterdruecken)
                {
                    DiagLog(log, "  [Diagnose] Ursachensuche vorerst zurückgestellt – " +
                                 "es folgt zuerst ein weiterer Lauf (ohne Kappungen bzw. mit Fix-Relax).");
                    return lösungen;
                }

                // =====================================================
                // DIAGNOSE-SOLVER: Lösung ohne Lehrer-Zeitwünsche möglich?
                // Modell enthält ALLE harten Constraints außer Lehrer-Sperren
                // (Wst, Fix-UNr, Lehrerregel, Klassenregel, Klassen-Sperren,
                //  Tagesregel, keine 3 in Folge).
                // RoomConstraint, FreeDay und Doppelstunden bleiben außen vor,
                // damit der Test schnell bleibt.
                // =====================================================
                if (tauschKey == null)
                {
                    // Vor der (u. U. langwierigen) Ursachensuche den Aufrufer
                    // fragen. Der Callback läuft synchron; die UI-Seite zeigt
                    // dafür einen Ja/Nein-Dialog im UI-Thread. Antwortet er mit
                    // false, wird die komplette Diagnose übersprungen.
                    if (darfDiagnose != null && !darfDiagnose())
                    {
                        DiagLog(log, "  [Diagnose] === Ursachensuche vom Nutzer übersprungen. ===");
                        return lösungen;
                    }

                    // Nach gescheitertem Fix-Relax zuerst die Teilplan-Suche:
                    // sie kennt die Fix-Relax-Duldungen, die Stufen-Diagnose
                    // darunter nicht (sie würde an geduldeten Verstößen kippen).
                    if (ursacheVorab != null && ursacheVorab())
                        return lösungen;

                    // Harte StD-Regeln fuer die Diagnosemodelle: nur Lehrer, bei
                    // denen die Regel im echten Modell auch hart ist.
                    Dictionary<string, LehrerStammdaten> stdRegelnHartDiag = null;
                    if (lehrerStammdaten != null)
                    {
                        stdRegelnHartDiag = lehrerStammdaten
                            .Where(kv => kv.Value != null && kv.Value.HatHarteRegel)
                            .ToDictionary(kv => kv.Key, kv => kv.Value);
                        if (stdRegelnHartDiag.Count == 0) stdRegelnHartDiag = null;
                    }

                    // Vorab: Wie viele -3 Lehrer-Sperren existieren überhaupt?
                    int anzahlLehrerSperren = 0;
                    foreach (var slot in slots)
                        foreach (var lw in slot.LehrerWunsch)
                            if (lw.Value == -3) anzahlLehrerSperren++;

                    int anzahlKlassenSperren = 0;
                    foreach (var slot in slots)
                        foreach (var kw in slot.KlassenWunsch)
                            if (kw.Value == -3) anzahlKlassenSperren++;

                    DiagLog(log, $"  [Diagnose] Existierende -3 Sperren: {anzahlLehrerSperren} Lehrer, {anzahlKlassenSperren} Klassen, " +
                                 $"{ZeitwunschUnterricht.AnzahlSperren(blocks, slots, verbotMinus2: false)} Unterrichte (ZWU)");

                    // Zeitlimit der Diagnose-Solves. Früher fest 5 s — für ein
                    // reales Schuljahr reicht das bei den späten Stufen oft
                    // nicht, und ein Timeout wurde dort als "bewiesen unlösbar"
                    // gewertet. Jetzt an das PM-Zeitlimit gekoppelt, aber nach
                    // oben gedeckelt, damit die Diagnose nicht selbst zur
                    // Hängepartie wird.
                    int diagTimeout = Math.Clamp(zeitlimitSekunden / 4, 5, 60);
                    DiagLog(log, $"  [Diagnose] Zeitlimit je Diagnose-Stufe: {diagTimeout}s " +
                                 $"(volles Modell {diagTimeout * 2}s), abgeleitet aus PM-Zeitlimit {zeitlimitSekunden}s.");
                    DiagLog(log, "  [Diagnose] Die Ursachensuche besteht aus vielen einzelnen Solver-Läufen und " +
                                 "kann mehrere Minuten dauern. Fortschritt siehe Statusfenster; " +
                                 "Abbrechen ist jederzeit möglich.");
                    reporter?.SetzePhase("Ursachensuche startet …");

                    try
                    {
                        if (anzahlLehrerSperren == 0)
                        {
                            DiagLog(log, "  [Diagnose] === Lehrer-Sperren sind NICHT das Problem (keine vorhanden) ===");
                            DiagLog(log, "  [Diagnose] === Sequenzieller Constraint-Test: füge schrittweise hinzu ===");

                            MacheSequenzielleDiagnose(blocks, slots, B, S,
                                new HashSet<string>(),
                                anzahlKlassenSperren,
                                fachraumLimit, extraFreieTage, grossePausen, verbotSpäteDoppel,
                                log,
                                lehrerFreiTageMinus3, verbotMinus2Lehrer, lehrerFreiTageMinus2,
                                lehrerStammdaten,
                                diagTimeoutSekunden: diagTimeout,
                                reporter: reporter,
                                extraFreieStunden: extraFreieStunden,
                                freieStundenBereich: freieStundenBereich,
                                lehrerFreieStundenMinus2: lehrerFreieStundenMinus2,
                                lehrerFreieStundenMinus3: lehrerFreieStundenMinus3,
                                lehrerSpätFrühMinus3: lehrerSpätFrühMinus3,
                                spätGrenzeFolgetag: spätGrenzeFolgetag,
                                frühGrenzeFolgetag: frühGrenzeFolgetag,
                                schwelleStdTagVortag: schwelleStdTagVortag);
                        }
                        else
                        {
                            // Lehrer-Sperren existieren → mit VOLLEM Modell suchen
                            DiagLog(log, "  [Diagnose] === Test: Lösung OHNE Lehrer-Zeitwünsche möglich? ===");

                            // Helper für vollständiges Modell
                            // WICHTIG: stdRegelnHart gehoert hier hinein. Ohne
                            // sie faellt der Test "alle Lehrer-Sperren
                            // deaktiviert" feasible aus, sobald die harten
                            // StD-Regeln die einzige Ursache sind — und die
                            // Diagnose meldet dann die Sperren als Schuldige
                            // und kommt nie bis zur Stufe 6.
                            // Zeitlimit auch hier aus dem PM-Zeitlimit ableiten
                            // statt der früheren 5s-Voreinstellung. In den
                            // Greedy-/Schrumpf-Schleifen weiter unten wird
                            // bewusst knapper gerechnet, weil dort viele Solves
                            // hintereinander laufen.
                            int tLoop = Math.Min(diagTimeout, 15);
                            CpSolverStatus LöseVoll(HashSet<string> ignorierte, int timeout = 0)
                                => LöseModellMitFlags(blocks, slots, B, S, ignorierte,
                                    mitKlassenSperren: true,
                                    fachraumLimit: fachraumLimit, mitRäume: true,
                                    extraFreieTage: extraFreieTage, mitFreeDay: true,
                                    grossePausen: grossePausen, verbotSpäteDoppel: verbotSpäteDoppel,
                                    mitDoppelstunden: true,
                                    mitFachProKlasseProTag: true,
                                    stdRegelnHart: stdRegelnHartDiag,
                                    bereitschaftHart: HarteBereitschaft(),
                                    mitVberErsteStunde: VberErsteStundeGilt(blocks, slots),
                                    timeoutSekunden: timeout > 0 ? timeout : diagTimeout);

                            // Alle Lehrer mit Sperren sammeln
                            var alleLehrerMitSperren = new HashSet<string>();
                            foreach (var slotL in slots)
                                foreach (var lw in slotL.LehrerWunsch)
                                    if (lw.Value == -3) alleLehrerMitSperren.Add(lw.Key);

                            // Test: alle Lehrer-Sperren deaktiviert
                            CpSolverStatus LöseVollAnzeige(string was, HashSet<string> ign, int timeout)
                            {
                                using var h = new DiagnoseSchritt(log, reporter, was, timeout);
                                return LöseVoll(ign, timeout);
                            }

                            var diagStatus = LöseVollAnzeige(
                                "Test: alle Lehrer-Zeitwünsche deaktiviert",
                                alleLehrerMitSperren, diagTimeout * 2);

                            if (diagStatus == CpSolverStatus.Optimal || diagStatus == CpSolverStatus.Feasible)
                            {
                                DiagLog(log, "  [Diagnose] ✅ OHNE Lehrer-Zeitwünsche WÄRE eine Lösung möglich!");
                                DiagLog(log, "  [Diagnose]    → Die -3 Sperren der Lehrer blockieren die Lösung.");

                                var lehrerEng = blocks
                                    .SelectMany(b => b.Teile.Select(t => t.Lehrer).Distinct()
                                                            .Select(l => (Lehrer: l, b.Wst)))
                                    .GroupBy(x => x.Lehrer)
                                    .Select(g => {
                                        int wst = g.Sum(x => x.Wst);
                                        int sperren = slots.Count(s => s.LehrerWunsch.TryGetValue(g.Key, out int w) && w == -3);
                                        return (lehrer: g.Key, wst, sperren, freie: S - sperren, verhältnis: wst / (double)System.Math.Max(1, S - sperren));
                                    })
                                    .Where(x => x.sperren > 0)
                                    .OrderByDescending(x => x.verhältnis)
                                    .ToList();

                                DiagLog(log, $"  [Diagnose]    Lehrer mit knappen Verhältnissen (Top 5 von {lehrerEng.Count}):");
                                foreach (var l in lehrerEng.Take(5))
                                    DiagLog(log, $"  [Diagnose]      {l.lehrer}: {l.wst} Wst / {l.freie} freie Slots ({l.sperren} gesperrt)");

                                DiagLog(log, "  [Diagnose] === Konkret: welche Lehrer-Sperren blockieren? (volles Modell) ===");

                                // Phase 1: Greedy aufbauen mit vollem Modell
                                // (sammelt eine ausreichende Menge)
                                var deaktivierte = new HashSet<string>();
                                bool gefunden = false;

                                int greedyNr = 0;
                                foreach (var l in lehrerEng)
                                {
                                    if (AbbruchAngefordert) break;
                                    greedyNr++;
                                    deaktivierte.Add(l.lehrer);
                                    var testStatus = LöseVollAnzeige(
                                        $"Sperren aufbauen {greedyNr} von {lehrerEng.Count}: + {l.lehrer}",
                                        deaktivierte, tLoop);

                                    if (testStatus == CpSolverStatus.Optimal || testStatus == CpSolverStatus.Feasible)
                                    {
                                        gefunden = true;
                                        break;
                                    }
                                }

                                if (gefunden)
                                {
                                    // Phase 2: Schrumpfen — versuche jeden Lehrer einzeln zu entfernen,
                                    // ob die Gruppe ohne ihn auch noch reicht. So filtert man "unnötige" raus.
                                    var minimal = new HashSet<string>(deaktivierte);
                                    int schrumpfNr = 0;
                                    foreach (var name in deaktivierte.ToList())
                                    {
                                        if (AbbruchAngefordert) break;
                                        schrumpfNr++;
                                        minimal.Remove(name);
                                        var testStatus = LöseVollAnzeige(
                                            $"Menge verkleinern {schrumpfNr} von {deaktivierte.Count}: ohne {name}",
                                            minimal, tLoop);
                                        if (!(testStatus == CpSolverStatus.Optimal || testStatus == CpSolverStatus.Feasible))
                                            minimal.Add(name); // doch nötig
                                    }

                                    DiagLog(log, $"  [Diagnose] ✅ Sperren dieser {minimal.Count} Lehrer müssen gelockert werden:");
                                    foreach (var name in minimal.OrderBy(n => n))
                                        DiagLog(log, $"  [Diagnose]      → {name}");
                                    DiagLog(log, "  [Diagnose]    Tipp: Sperren dieser Lehrer prüfen/lockern (-3 → -1 oder -2).");
                                }
                                else
                                {
                                    DiagLog(log, "  [Diagnose] ⚠ Auch das Deaktivieren ALLER Lehrer-Sperren reicht nicht (greedy).");
                                }
                            }
                            else
                            {
                                if (diagStatus == CpSolverStatus.Infeasible)
                                {
                                    DiagLog(log, "  [Diagnose] ❌ Auch OHNE Lehrer-Zeitwünsche keine Lösung im vollen Modell (bewiesen).");
                                    DiagLog(log, "  [Diagnose]    → Der Konflikt liegt NICHT (nur) an Lehrer-Sperren.");
                                }
                                else
                                {
                                    DiagLog(log, $"  [Diagnose] ? Ohne Lehrer-Zeitwünsche in {diagTimeout * 2}s nicht entschieden — " +
                                                 "es ist offen, ob die Sperren die Ursache sind.");
                                    DiagLog(log, "  [Diagnose]    → Die folgende Kaskade läuft trotzdem, ihre Aussagen sind aber " +
                                                 "unter diesem Vorbehalt zu lesen. Ggf. Zeitlimit in Tabelle PM erhöhen.");
                                }
                                DiagLog(log, "  [Diagnose] === Sequenzieller Constraint-Test (mit deaktivierten Lehrer-Sperren) ===");

                                MacheSequenzielleDiagnose(blocks, slots, B, S,
                                    alleLehrerMitSperren,
                                    anzahlKlassenSperren,
                                    fachraumLimit, extraFreieTage, grossePausen, verbotSpäteDoppel,
                                    log,
                                    lehrerFreiTageMinus3, verbotMinus2Lehrer, lehrerFreiTageMinus2,
                                    lehrerStammdaten,
                                    diagTimeoutSekunden: diagTimeout,
                                    reporter: reporter,
                                    extraFreieStunden: extraFreieStunden,
                                    freieStundenBereich: freieStundenBereich,
                                    lehrerFreieStundenMinus2: lehrerFreieStundenMinus2,
                                    lehrerFreieStundenMinus3: lehrerFreieStundenMinus3,
                                    lehrerSpätFrühMinus3: lehrerSpätFrühMinus3,
                                    spätGrenzeFolgetag: spätGrenzeFolgetag,
                                    frühGrenzeFolgetag: frühGrenzeFolgetag,
                                    schwelleStdTagVortag: schwelleStdTagVortag);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        DiagLog(log, $"  [Diagnose] Diagnose-Solver Fehler: {ex.Message}");
                    }
                    finally
                    {
                        // Phasenzeile nicht auf dem letzten Diagnose-Schritt
                        // stehen lassen — sonst sieht es aus, als liefe die
                        // Ursachensuche noch.
                        reporter?.SetzePhase(AbbruchAngefordert
                            ? "Ursachensuche abgebrochen."
                            : "Ursachensuche beendet — Ergebnis im Meldefenster.");
                    }
                }

                return lösungen;
            }

            // Die Zahl fehlender NuHos ist im Modell nur nach unten begrenzt. Endet
            // die Suche vor dem Beweis, kann sie im letzten Plan noch zu hoch stehen;
            // die Qualität wäre dann schlechter angegeben, als der Plan ist. Deshalb
            // am fertigen Plan nachzählen.
            int NuHoKorrektur(int[,] plan)
            {
                if (nuHoFehltVars.Count == 0) return 0;
                long imModell = nuHoFehltVars.Sum(v => solver.Value(v));
                int gezählt = NuHoAnalyse.Berechne(plan, blocks, slots, lehrerStammdaten,
                    nuHoSollwert, strafeNuHo).FehlendeGesamt;
                return (int)(imModell - gezählt) * strafeNuHo;
            }

            var bestBelegung = ExtrahiereBelegung(solver, x, B, S);
            int bestQuality = (int)solver.Value(qualityExpr) + NuHoKorrektur(bestBelegung);
            int bestBad = badEinheiten.Count(v => solver.Value(v) == 1);

            lösungen.Add((bestQuality, bestBad, bestBelegung, labelPrefix + "_1"));
            if (bereitschaftPlan.Aktiv)
                log?.Invoke($"  {labelPrefix}_1 – {bereitschaftPlan.ErgebnisText(bestBelegung)}");

            // Ein "Block-Umzug" ändert i.d.R. 2 Zellen (alter Slot 0, neuer Slot 1),
            // daher Umrechnung Blöcke -> Bits für die Hamming-Abstands-Constraint.
            int mindestAbstandBitsIntern = Math.Max(1, mindestAbstandBloecke * 2);

            // Schneller Solver – Hebel 2: Folgelösungen (Diversität) müssen NICHT
            // beweisbar optimal sein. Ab hier lockerere Gap-Schranke, damit jede
            // Runde deutlich schneller ist. Phase 1 (die eigentliche Bestlösung)
            // behält die schärfere Gap-Schranke von oben.
            if (_schnell != null && maxLösungen > 1)
            {
                solver.StringParameters =
                    $"max_time_in_seconds:{zeitlimitSekunden} num_search_workers:{workerHaupt} random_seed:{randomSeed} log_search_progress:true" +
                    " relative_gap_limit:" +
                    _schnell.Phase2RelativeGapLimit.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            // Phase 2: Weitere diverse Lösungen
            // Statt nur die exakte Vorgänger-Belegung zu verbieten (das führt zu
            // fast identischen Lösungen, da der Solver nur minimal etwas ändert),
            // wird ein Mindest-Hamming-Abstand zur direkt vorherigen Lösung erzwungen:
            // mind. "mindestAbstandBloecke" Blöcke müssen sich anders platzieren.
            for (int k = 1; k < maxLösungen; k++)
            {
                // Jede Runde ist ein eigener Solve mit vollem Zeitlimit — ohne
                // diese Prüfung startet nach dem gestoppten Lauf sofort der
                // nächste, und der Abbruch bliebe wirkungslos.
                if (abbruch.IsCancellationRequested)
                {
                    log?.Invoke($"  {labelPrefix}: Abbruch – keine weiteren Lösungen mehr gesucht " +
                                $"({lösungen.Count} bereits gefunden, bleiben erhalten).");
                    break;
                }

                model.Add(qualityExpr <= bestQuality);

                var belegteVars = new List<BoolVar>(); // Zellen, die in der Vorlösung =1 waren
                var freieVars = new List<BoolVar>();   // Zellen, die in der Vorlösung =0 waren
                int anzahlBelegt = 0;
                for (int b = 0; b < B; b++)
                    for (int s = 0; s < S; s++)
                    {
                        if (bestBelegung[b, s] == 1) { belegteVars.Add(x[b, s]); anzahlBelegt++; }
                        else freieVars.Add(x[b, s]);
                    }

                // Hamming-Abstand = (anzahlBelegt - weiterhin belegte) + neu belegte
                //                  = anzahlBelegt - sum(belegteVars) + sum(freieVars)
                // umgeformt, damit nur LinearExpr-Operationen nötig sind, die im
                // Projekt bereits verwendet werden. LinearExpr.Sum() auf leerer
                // Liste vermeiden (analog ObjectiveBuilder.cs).
                LinearExpr freieSumme = freieVars.Count > 0 ? LinearExpr.Sum(freieVars) : LinearExpr.Constant(0);
                LinearExpr belegteSumme = belegteVars.Count > 0 ? LinearExpr.Sum(belegteVars) : LinearExpr.Constant(0);
                model.Add(freieSumme - belegteSumme >= mindestAbstandBitsIntern - anzahlBelegt);

                status = progressCb != null ? solver.Solve(model, progressCb) : solver.Solve(model);
                LogSolveErgebnis(log, labelPrefix + "_" + (k + 1), solver, status, zeitlimitSekunden,
                                 istFolgelösung: true);

                if (status != CpSolverStatus.Optimal && status != CpSolverStatus.Feasible)
                    break;

                var belegung = ExtrahiereBelegung(solver, x, B, S);
                int quality = (int)solver.Value(qualityExpr) + NuHoKorrektur(belegung);
                int badCount = badEinheiten.Count(v => solver.Value(v) == 1);

                lösungen.Add((quality, badCount, belegung, labelPrefix + "_" + (k + 1)));
                if (bereitschaftPlan.Aktiv)
                    log?.Invoke($"  {labelPrefix}_{k + 1} – {bereitschaftPlan.ErgebnisText(belegung)}");
                bestBelegung = belegung;
            }

            return lösungen;
        }

        // =====================================================
        // =====================================================
        // HILFSMETHODE: Kombinations-Key aus Paarliste
        // =====================================================
        private static string KombiKey(List<TauschPaar> paare)
            => string.Join("+", paare.Select(p => p.Label).OrderBy(l => l));

        // =====================================================
        // TAUSCHGRUPPEN AUFBAUEN
        // Liest alle LTKZ, gruppiert nach Zahl.
        // Pro Gruppe können beliebig viele Buchstaben existieren.
        // =====================================================
        private static List<TauschGruppe> BaueTauschGruppen(
            List<UnterrichtsBlock> blocks,
            Action<string> log = null)
        {
            // (Zahl, Buchstabe) → (Lehrer, BlockIndex-Set)
            var dict = new Dictionary<(string zahl, string buch), (string lehrer, HashSet<int> blockIds)>();

            for (int b = 0; b < blocks.Count; b++)
            {
                foreach (var t in blocks[b].Teile)
                {
                    if (string.IsNullOrWhiteSpace(t.Ltkz)) continue;

                    string ltkz = t.Ltkz.Trim();
                    string zahl = new string(ltkz.TakeWhile(char.IsDigit).ToArray());
                    string buch = ltkz.Substring(zahl.Length).Trim().ToLower();

                    if (string.IsNullOrEmpty(zahl) || string.IsNullOrEmpty(buch)) continue;

                    var key = (zahl, buch);
                    if (!dict.ContainsKey(key))
                        dict[key] = (t.Lehrer, new HashSet<int>());

                    var entry = dict[key];
                    entry.blockIds.Add(b);
                    dict[key] = (t.Lehrer, entry.blockIds); // Lehrer aktualisieren
                }
            }

            log?.Invoke($"  LTKZ-Einträge: {dict.Count}");
            foreach (var kv in dict.OrderBy(x => x.Key.zahl).ThenBy(x => x.Key.buch))
                log?.Invoke($"    {kv.Key.zahl}{kv.Key.buch}: Lehrer={kv.Value.lehrer}, Blöcke=[{string.Join(",", kv.Value.blockIds)}]");

            // Gruppiere nach Zahl
            var result = new List<TauschGruppe>();
            foreach (var gruppe in dict.GroupBy(kv => kv.Key.zahl))
            {
                var einträge = gruppe.ToList();
                if (einträge.Count < 2)
                {
                    log?.Invoke($"  Gruppe {gruppe.Key}: nur 1 Buchstabe → übersprungen");
                    continue;
                }

                var tg = new TauschGruppe { Zahl = gruppe.Key };
                foreach (var e in einträge)
                {
                    tg.Rollen.Add(new TauschRolle
                    {
                        Zahl = gruppe.Key,
                        Buchstabe = e.Key.buch,
                        Lehrer = e.Value.lehrer,
                        Blocks = e.Value.blockIds.ToList()
                    });
                }

                result.Add(tg);
                log?.Invoke($"  Gruppe {gruppe.Key}: {tg.Rollen.Count} Rollen → " +
                    string.Join(", ", tg.Rollen.Select(r => $"{r.Buchstabe}={r.Lehrer}")));
            }

            return result;
        }

        // =====================================================
        // ALLE ERLAUBTEN EINZELPAARE ERZEUGEN
        // Aus jeder Gruppe: alle Kombinationen von 2 Rollen.
        // =====================================================
        private static List<TauschPaar> BaueAlleEinzelPaare(List<TauschGruppe> gruppen)
        {
            var result = new List<TauschPaar>();
            foreach (var g in gruppen)
            {
                var rollen = g.Rollen;
                for (int i = 0; i < rollen.Count; i++)
                    for (int j = i + 1; j < rollen.Count; j++)
                    {
                        // Lehrer müssen verschieden sein
                        if (rollen[i].Lehrer == rollen[j].Lehrer) continue;
                        result.Add(new TauschPaar
                        {
                            RolleA = rollen[i],
                            RolleB = rollen[j]
                        });
                    }
            }
            return result;
        }

        // =====================================================
        // AUSSICHTSREICHSTE KOMBINATIONEN (konfliktbasiert)
        //
        // Eine Kombination = Menge von Paaren, wobei jede Rolle
        // höchstens einmal vorkommt (kein Widerspruch).
        // Score = aufgelöste Konflikte - neue Konflikte.
        // =====================================================
        private static HashSet<string> LehrerVonBlock(UnterrichtsBlock b)
            => new HashSet<string>(b.Teile.Select(t => t.Lehrer));

        private static int ZähleKonflikte(List<UnterrichtsBlock> bl)
        {
            int count = 0;
            for (int i = 0; i < bl.Count; i++)
            {
                var la = LehrerVonBlock(bl[i]);
                for (int j = i + 1; j < bl.Count; j++)
                    if (la.Overlaps(LehrerVonBlock(bl[j])))
                        count++;
            }
            return count;
        }

        // Prüft ob eine Menge von Paaren widerspruchsfrei ist:
        // Jede Rolle darf höchstens einmal vorkommen.
        private static bool IstKonsistente_Kombination(List<TauschPaar> paare)
        {
            var gesehen = new HashSet<string>();
            foreach (var p in paare)
            {
                string idA = p.RolleA.Zahl + p.RolleA.Buchstabe;
                string idB = p.RolleB.Zahl + p.RolleB.Buchstabe;
                if (!gesehen.Add(idA)) return false;
                if (!gesehen.Add(idB)) return false;
            }
            return true;
        }

        // Prüft ob nach einem Tausch ein Lehrer in so vielen Blöcken vorkommt,
        // dass seine Wochenstunden nicht mehr in den verfügbaren Slots untergebracht
        // werden können (Fix-Slot-Konflikte + strukturelle Unmöglichkeiten).
        private static bool HatFixSlotKonflikt(List<UnterrichtsBlock> b, List<ZeitSlot> s)
            => HatFixSlotKonfliktMitGrund(b, s, out _);

        private static bool HatFixSlotKonfliktMitGrund(
            List<UnterrichtsBlock> getauschteBlöcke,
            List<ZeitSlot> slots,
            out string grund)
        {
            grund = null;
            var blockByUnr = getauschteBlöcke.ToDictionary(b => b.UNr);

            // Kurzbeschreibung einer UNr für aussagekräftige Meldungen.
            string Beschr(UnterrichtsBlock b)
            {
                string faecher = string.Join("/", b.Teile.Select(t => t.Fach)
                    .Where(f => !string.IsNullOrWhiteSpace(f)).Distinct());
                string klassen = string.Join(",", b.Teile.SelectMany(t => t.Klassen).Distinct());
                if (faecher.Length == 0) faecher = "?";
                if (klassen.Length == 0) klassen = "?";
                return $"Fach {faecher}, Kl {klassen}";
            }

            // (1) Fix-Slot-Konflikte prüfen
            foreach (var slot in slots)
            {
                if (slot.FixUNrn.Count == 0) continue;

                // (1a) Lehrer hat Sperre auf diesem Fix-Slot
                foreach (var unr in slot.FixUNrn)
                {
                    if (!blockByUnr.TryGetValue(unr, out var block)) continue;
                    foreach (var t in block.Teile)
                    {
                        if (slot.LehrerWunsch.TryGetValue(t.Lehrer, out int lw) && lw == -3)
                        {
                            grund = $"Lehrer {t.Lehrer} ist in Fix-Slot {slot.WTag} Std.{slot.Stunde} gesperrt (-3) — " +
                                    $"UNr {unr} ({Beschr(block)})";
                            return true;
                        }
                    }
                }

                // (1b) Zwei Fix-Blöcke mit gleichem Lehrer im selben Slot.
                // A/B-Wochen-bewusst: ein Paar A↔B kollidiert NICHT (Lehrer
                // unterrichtet den einen in A-, den anderen in B-Wochen).
                if (slot.FixUNrn.Count < 2) continue;
                var lehrerImSlot = new Dictionary<string, List<(int unr, string wg)>>();
                foreach (var unr in slot.FixUNrn)
                {
                    if (!blockByUnr.TryGetValue(unr, out var block)) continue;
                    string wg = (block.WochenGruppe ?? "").Trim();
                    foreach (var t in block.Teile)
                    {
                        if (string.IsNullOrWhiteSpace(t.Lehrer)) continue;

                        if (lehrerImSlot.TryGetValue(t.Lehrer, out var vorhandene))
                        {
                            foreach (var (unr1, wg1) in vorhandene)
                            {
                                if (unr1 == unr) continue; // gleicher Block
                                bool abGetrennt = (wg1 == "A" && wg == "B") || (wg1 == "B" && wg == "A");
                                if (abGetrennt) continue;   // A/B kollidiert nie

                                var b1 = blockByUnr[unr1];
                                grund = $"Fix-Slot-Konflikt: Lehrer {t.Lehrer} müsste nach dem Tausch die fixierten " +
                                        $"UNr {unr1} ({Beschr(b1)}) und UNr {unr} ({Beschr(block)}) " +
                                        $"gleichzeitig in {slot.WTag} Std.{slot.Stunde} unterrichten";
                                return true;
                            }
                            if (!vorhandene.Any(x => x.unr == unr))
                                vorhandene.Add((unr, wg));
                        }
                        else
                        {
                            lehrerImSlot[t.Lehrer] = new List<(int, string)> { (unr, wg) };
                        }
                    }
                }
            }

            // (2) Wochenstunden > verfügbare Slots
            var lehrerBlöcke = new Dictionary<string, List<UnterrichtsBlock>>();
            foreach (var b in getauschteBlöcke)
                foreach (var t in b.Teile)
                {
                    if (!lehrerBlöcke.ContainsKey(t.Lehrer))
                        lehrerBlöcke[t.Lehrer] = new List<UnterrichtsBlock>();
                    lehrerBlöcke[t.Lehrer].Add(b);
                }

            int totalSlots = slots.Count;

            foreach (var kv in lehrerBlöcke)
            {
                int totalWst = kv.Value.Sum(b => b.Wst);
                int gesperrteSlots = slots.Count(s =>
                    s.LehrerWunsch.TryGetValue(kv.Key, out int w) && w == -3);
                int verfügbar = totalSlots - gesperrteSlots;

                if (totalWst > verfügbar)
                {
                    grund = $"Wst-Überlauf: Lehrer {kv.Key} hat nach dem Tausch {totalWst} Wochenstunden, " +
                            $"aber nur {verfügbar} freie Slots (von {totalSlots}, davon {gesperrteSlots} durch -3 gesperrt)";
                    return true;
                }
            }

            // (3) Lehrer-Duplikat im selben Block
            foreach (var b in getauschteBlöcke)
            {
                var lehrerImBlock = b.Teile.Select(t => t.Lehrer).ToList();
                if (lehrerImBlock.Count != lehrerImBlock.Distinct().Count())
                {
                    var dupl = lehrerImBlock.GroupBy(x => x).Where(g => g.Count() > 1).Select(g => g.Key).First();
                    grund = $"Lehrer-Duplikat: {dupl} zweimal in UNr {b.UNr} ({Beschr(b)})";
                    return true;
                }
            }

            return false;
        }

        private static List<List<TauschPaar>> BestimmeAussichtsreichsteTausche(
            List<TauschPaar> alleEinzelPaare,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            int topN,
            Action<string> log)
        {
            int basisKonflikte = ZähleKonflikte(blocks);
            log($"  Basis-Konflikte (ohne Tausch): {basisKonflikte}");

            int N = alleEinzelPaare.Count;
            log($"  Erlaubte Einzelpaare: {N} → auswerte alle Kombinationen...");

            var kandidaten = new List<(int nettoGewinn, string key, List<TauschPaar> paare)>();

            // Alle nicht-leeren Teilmengen von Paaren, die konsistent sind
            // Bei N ≤ 20: Bitmask; sonst nur Einzel- und Zweier
            IEnumerable<List<TauschPaar>> KombinationenErzeugen()
            {
                if (N <= 20)
                {
                    for (int mask = 1; mask < (1 << N); mask++)
                    {
                        var kombi = new List<TauschPaar>();
                        for (int i = 0; i < N; i++)
                            if ((mask & (1 << i)) != 0)
                                kombi.Add(alleEinzelPaare[i]);

                        if (IstKonsistente_Kombination(kombi))
                            yield return kombi;
                    }
                }
                else
                {
                    for (int i = 0; i < N; i++)
                    {
                        yield return new List<TauschPaar> { alleEinzelPaare[i] };
                        for (int j = i + 1; j < N; j++)
                        {
                            var kombi = new List<TauschPaar> { alleEinzelPaare[i], alleEinzelPaare[j] };
                            if (IstKonsistente_Kombination(kombi))
                                yield return kombi;
                        }
                    }
                }
            }

            foreach (var kombi in KombinationenErzeugen())
            {
                string key = KombiKey(kombi);
                var (getauscht, getauschteSlots, _) = WendeTauschAn(blocks, slots, new Dictionary<string, int>(), kombi);

                // Kombination überspringen wenn Fix-Slot-Konflikt entsteht
                string filterGrund = null;
                if (HatFixSlotKonfliktMitGrund(getauscht, slots, out filterGrund))
                {
                    // Einzelpaare immer loggen damit man sieht warum sie gefiltert wurden
                    if (kombi.Count == 1)
                        log($"    [{key}] gefiltert: {filterGrund}");
                    continue;
                }

                int neueKonflikte = ZähleKonflikte(getauscht);
                int nettoGewinn = basisKonflikte - neueKonflikte;
                kandidaten.Add((nettoGewinn, key, kombi));
            }

            log($"  {kandidaten.Count} konsistente Kombinationen ohne Fix-Slot-Konflikt ausgewertet.");

            // Alle Einzelpaare explizit ausgeben (damit man sieht was jeder Tausch bringt)
            log($"  Einzelpaar-Scores:");
            foreach (var (g, k, paare) in kandidaten
                .Where(x => x.paare.Count == 1)
                .OrderByDescending(x => x.nettoGewinn))
                log($"    [{k}]: Konfliktreduktion {g:+0;-0;0}");

            // Beste 10 Kombinationen gesamt
            log($"  Beste Kombinationen gesamt:");
            foreach (var (g, k, _) in kandidaten
                .OrderByDescending(x => x.nettoGewinn)
                .Take(10))
                log($"    [{k}]: Konfliktreduktion {g:+0;-0;0}");

            var gesehen = new HashSet<string>();
            var result = new List<List<TauschPaar>>();

            // Immer Top-N zurückgeben, auch wenn nettoGewinn <= 0.
            // Ein Tausch kann trotzdem eine bessere Lösung ergeben,
            // weil der Solver durch andere Lehrer-Zuordnungen
            // andere Zeitslots findet.
            foreach (var (gewinn, key, kombi) in kandidaten
                .OrderByDescending(k => k.nettoGewinn)
                .ThenBy(k => k.paare.Count))
            {
                if (gesehen.Contains(key)) continue;
                gesehen.Add(key);

                log($"  → Kandidat {result.Count + 1}: [{key}] Konfliktreduktion {gewinn:+0;-0;0}");

                result.Add(kombi);
                if (result.Count >= topN) break;
            }

            if (result.Count == 0)
                log("  Keine konsistenten Kombinationen gefunden.");

            return result;
        }

        // =====================================================
        // TAUSCH ANWENDEN (paarbasiert)
        // Gibt geklonte Blöcke UND geklonte Slots zurück,
        // in denen auch die LehrerWunsch-Einträge getauscht sind.
        // =====================================================
        private static (List<UnterrichtsBlock> blocks, List<ZeitSlot> slots, Dictionary<string, int> extraFreieTage) WendeTauschAn(
            List<UnterrichtsBlock> original,
            List<ZeitSlot> originalSlots,
            Dictionary<string, int> originalExtraFreieTage,
            List<TauschPaar> paare)
        {
            // Tausch-Map: original → neu (bidirektional)
            var tauschMap = new Dictionary<string, string>();
            foreach (var paar in paare)
            {
                tauschMap[paar.RolleA.Lehrer] = paar.RolleB.Lehrer;
                tauschMap[paar.RolleB.Lehrer] = paar.RolleA.Lehrer;
            }

            // Blöcke klonen und Lehrer tauschen
            var kopie = original.Select(b => new UnterrichtsBlock
            {
                UNr = b.UNr,
                Wst = b.Wst,
                Zeilentext = b.Zeilentext,
                Zeilentext2 = b.Zeilentext2,
                WochenDoppelstunden = b.WochenDoppelstunden,
                DoppelÜberPauseErlaubt = b.DoppelÜberPauseErlaubt,
                KKK = b.KKK,
                WochenGruppe = b.WochenGruppe,
                TagesDoppelstunden = new Dictionary<string, int>(b.TagesDoppelstunden),
                Teile = b.Teile.Select(t => new TeilUnterricht
                {
                    UNr = t.UNr,
                    Lehrer = t.Lehrer,
                    Fach = t.Fach,
                    Klassen = new List<string>(t.Klassen),
                    MinDoppel = t.MinDoppel,
                    MaxDoppel = t.MaxDoppel,
                    FachGruppe = t.FachGruppe,
                    AktuelleDoppelstunden = t.AktuelleDoppelstunden,
                    Ltkz = t.Ltkz,
                    DoppelÜberPauseErlaubt = t.DoppelÜberPauseErlaubt
                }).ToList()
            }).ToList();

            foreach (var paar in paare)
            {
                foreach (int idx in paar.RolleA.Blocks)
                    foreach (var t in kopie[idx].Teile)
                        if (t.Lehrer == paar.RolleA.Lehrer)
                            t.Lehrer = paar.RolleB.Lehrer;

                foreach (int idx in paar.RolleB.Blocks)
                    foreach (var t in kopie[idx].Teile)
                        if (t.Lehrer == paar.RolleB.Lehrer)
                            t.Lehrer = paar.RolleA.Lehrer;
            }

            // Slots klonen: LehrerWunsch NICHT tauschen!
            // Die Zeitwünsche/Sperren gehören zum Lehrer als Person,
            // nicht zu den Blöcken. Win's Mittwochsperre bleibt bei Win,
            // egal welche Blöcke Win nach dem Tausch unterrichtet.
            var slots = originalSlots.Select(s => new ZeitSlot
            {
                WTag = s.WTag,
                Stunde = s.Stunde,
                BelegteUNrn = new List<int>(s.BelegteUNrn),
                FixUNrn = new List<int>(s.FixUNrn),
                LehrerWunsch = new Dictionary<string, int>(s.LehrerWunsch),
                KlassenWunsch = new Dictionary<string, int>(s.KlassenWunsch),
                UnterrichtWunsch = new Dictionary<int, int>(s.UnterrichtWunsch),
            }).ToList();

            // ExtraFreieTage: nicht tauschen - gehören zum Lehrer als Person
            var extraFreieTage = new Dictionary<string, int>(originalExtraFreieTage);

            return (kopie, slots, extraFreieTage);
        }

        // =====================================================
        // TAUSCHLISTE EXPORTIEREN (paarbasiert)
        // =====================================================
        private static string ExtrahiereTauschKey(string label)
        {
            if (!label.StartsWith("T_")) return "";
            string ohnePrefix = label.Substring("T_".Length);
            int letzterUnterstrich = ohnePrefix.LastIndexOf('_');
            return letzterUnterstrich > 0
                ? ohnePrefix.Substring(0, letzterUnterstrich)
                : ohnePrefix;
        }

        private static void ExportiereTauschListe(
            string excelPfad,
            List<UnterrichtsBlock> blocks,
            List<TauschGruppe> alleGruppen,
            List<(string label, List<TauschPaar> paare)> topMitTausch,
            List<string> diagnose)
        {
            using var wb = new ClosedXML.Excel.XLWorkbook(excelPfad);

            if (wb.Worksheets.Any(ws => ws.Name == "Tausch"))
                wb.Worksheet("Tausch").Delete();

            var sheet = wb.Worksheets.Add("Tausch");

            int fixCols = 7; // Gruppe, RolleA, LehrerA, RolleB, LehrerB, UNr(A), UNr(B)

            // Header Fixspalten
            sheet.Cell(1, 1).Value = "Gruppe";
            sheet.Cell(1, 2).Value = "Rolle A";
            sheet.Cell(1, 3).Value = "Lehrer A";
            sheet.Cell(1, 4).Value = "Rolle B";
            sheet.Cell(1, 5).Value = "Lehrer B";
            sheet.Cell(1, 6).Value = "UNr (A)";
            sheet.Cell(1, 7).Value = "UNr (B)";

            // Dynamische Spalten für jede Tausch-Lösung
            for (int i = 0; i < topMitTausch.Count; i++)
                sheet.Cell(1, fixCols + 1 + i).Value =
                    string.IsNullOrEmpty(topMitTausch[i].label)
                    ? $"Tausch-Lösung {i + 1}"
                    : topMitTausch[i].label;

            int totalCols = fixCols + topMitTausch.Count;
            sheet.Row(1).Style.Font.Bold = true;
            sheet.Row(1).Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.LightGray;

            // Für jede Tausch-Lösung: welche Paar-Labels sind getauscht?
            var inLösung = topMitTausch
                .Select(l => new HashSet<string>(l.paare.Select(p => p.Label)))
                .ToList();

            var alleEinzelPaare = BaueAlleEinzelPaare(alleGruppen);

            int row = 2;
            foreach (var paar in alleEinzelPaare)
            {
                sheet.Cell(row, 1).Value = paar.RolleA.Zahl;
                sheet.Cell(row, 2).Value = paar.RolleA.Buchstabe;
                sheet.Cell(row, 3).Value = paar.RolleA.Lehrer;
                sheet.Cell(row, 4).Value = paar.RolleB.Buchstabe;
                sheet.Cell(row, 5).Value = paar.RolleB.Lehrer;
                sheet.Cell(row, 6).Value = string.Join(", ", paar.RolleA.Blocks.Select(i => blocks[i].UNr));
                sheet.Cell(row, 7).Value = string.Join(", ", paar.RolleB.Blocks.Select(i => blocks[i].UNr));

                for (int i = 0; i < inLösung.Count; i++)
                {
                    bool getauscht = inLösung[i].Contains(paar.Label);
                    var cell = sheet.Cell(row, fixCols + 1 + i);
                    cell.Value = getauscht ? "✓ getauscht" : "–";
                    if (getauscht)
                        cell.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.LightGreen;
                }

                row++;
            }

            // Diagnose-Block
            row += 2;
            sheet.Cell(row, 1).Value = "=== DIAGNOSE TAUSCH-PHASE ===";
            sheet.Cell(row, 1).Style.Font.Bold = true;
            sheet.Cell(row, 1).Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.LightBlue;
            sheet.Range(row, 1, row, Math.Max(totalCols, 9)).Merge();
            row++;

            foreach (var msg in diagnose)
            {
                sheet.Cell(row, 1).Value = msg;
                sheet.Range(row, 1, row, Math.Max(totalCols, 9)).Merge();
                if (msg.Contains("Lösungen,"))
                    sheet.Cell(row, 1).Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.LightGreen;
                else if (msg.Contains("KEINE LÖSUNG"))
                    sheet.Cell(row, 1).Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.LightPink;
                row++;
            }

            sheet.Columns().AdjustToContents();
            wb.Save();
        }

        // =====================================================
        // GREEDY-START-HINT (schneller Solver, Hebel 4)
        // Baut eine einfache, kollisionsfreie Startbelegung als UNVERBINDLICHEN
        // Hint: fixierte UNr zuerst, dann übrige Blöcke (stundenreichste zuerst)
        // in Slots, in denen weder ein beteiligter Lehrer noch eine beteiligte
        // Klasse schon belegt ist. Keine Doppelstunden-/Wunsch-/Fachraumlogik –
        // das muss der Hint nicht können, er soll CP-SAT nur warm starten. Kann
        // teilweise/leer bleiben; CP-SAT verwendet, was konsistent ist.
        // =====================================================
        private static List<(int b, int s)> BaueGreedyHint(
            List<UnterrichtsBlock> blocks, List<ZeitSlot> slots, int B, int S)
        {
            var hint = new List<(int b, int s)>();

            var lehrerBelegt = new HashSet<string>[S];
            var klasseBelegt = new HashSet<string>[S];
            for (int s = 0; s < S; s++)
            {
                lehrerBelegt[s] = new HashSet<string>();
                klasseBelegt[s] = new HashSet<string>();
            }

            List<string> LehrerVon(UnterrichtsBlock bl) => bl.Teile
                .Select(t => t.Lehrer)
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .Distinct().ToList();
            List<string> KlassenVon(UnterrichtsBlock bl) => bl.Teile
                .SelectMany(t => t.Klassen)
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Distinct().ToList();

            var restWst = new int[B];
            for (int b = 0; b < B; b++) restWst[b] = blocks[b].Wst;

            // 1) Fixierte UNr zuerst (sind ohnehin hart erzwungen). Distinct:
            // steht eine UNr versehentlich doppelt im selben Fix-Slot, entstünde
            // sonst ein doppelter Hint (für CP-SAT ein ungültiges Modell).
            for (int s = 0; s < S; s++)
                foreach (var unr in slots[s].FixUNrn.Distinct())
                    for (int b = 0; b < B; b++)
                        if (blocks[b].UNr == unr && restWst[b] > 0)
                        {
                            hint.Add((b, s));
                            foreach (var l in LehrerVon(blocks[b])) lehrerBelegt[s].Add(l);
                            foreach (var k in KlassenVon(blocks[b])) klasseBelegt[s].Add(k);
                            restWst[b]--;
                        }

            // 2) Übrige Blöcke greedy – stundenreichste zuerst (schwerer unterzubringen).
            foreach (int b in Enumerable.Range(0, B).OrderByDescending(i => restWst[i]))
            {
                if (restWst[b] <= 0) continue;
                var lehrer = LehrerVon(blocks[b]);
                var klassen = KlassenVon(blocks[b]);

                for (int s = 0; s < S && restWst[b] > 0; s++)
                {
                    if (lehrer.Any(l => lehrerBelegt[s].Contains(l))) continue;
                    if (klassen.Any(k => klasseBelegt[s].Contains(k))) continue;

                    hint.Add((b, s));
                    foreach (var l in lehrer) lehrerBelegt[s].Add(l);
                    foreach (var k in klassen) klasseBelegt[s].Add(k);
                    restWst[b]--;
                }
            }

            return hint;
        }

        private static int[,] ExtrahiereBelegung(CpSolver solver, BoolVar[,] x, int B, int S)
        {
            var belegung = new int[B, S];
            for (int b = 0; b < B; b++)
                for (int s = 0; s < S; s++)
                    belegung[b, s] = (int)solver.Value(x[b, s]);
            return belegung;
        }

        private static bool IstGleichePaedagogischeEinheit(UnterrichtsBlock a, UnterrichtsBlock b)
        {
            foreach (var t1 in a.Teile)
                foreach (var t2 in b.Teile)
                    if (t1.Fach == t2.Fach && t1.Klassen.Intersect(t2.Klassen).Any())
                        return true;
            return false;
        }

        // =====================================================
        // VORABPRÜFUNG DES STARTPLANS (Button 15)
        // Ergebnis der Prüfung "Ist der Ausgangsplan im Solver-Modell zulässig?".
        // Wird von PlanenIntern (Parameter startplanPrüfung) befüllt.
        // =====================================================
        internal sealed class StartplanPruefErgebnis
        {
            public bool Geprüft;
            public bool Zulässig;
            public bool Unklar;                     // Zeitlimit ohne Aussage
            public bool ModellOhneAnnahmenUnlösbar; // unlösbar ganz ohne Startplan/Fixierungen
            public bool Abgebrochen;                // Grenze (Anzahl/Zeit) erreicht
            public bool WeitereUnklar;              // Weiterprüfen lief ins Zeitlimit
            public bool WeitereNichtBenannt;        // weiterer Konflikt ohne benannte Stunden
            public bool VomNutzerAbgebrochen;       // „Abbrechen“ im Statusfenster

            // 576: Warum steht nicht für alle Regelverstöße fest, ob sie den Startplan
            // blockieren? null = die Prüfung ist vollständig durchgelaufen.
            public string? GrundUnvollständig =>
                VomNutzerAbgebrochen ? "vom Nutzer abgebrochen" :
                Unklar               ? "Zeitlimit der Prüfung erreicht, bevor ein Konflikt feststand" :
                Abgebrochen          ? "Grenze von 100 Konflikten bzw. 2 Minuten erreicht" :
                WeitereUnklar        ? "Zeitlimit bei der Suche nach weiteren Konflikten erreicht" :
                WeitereNichtBenannt  ? "es gibt einen weiteren Konflikt, dessen Stunden der Solver nicht nennen konnte" :
                null;

            public sealed class Konflikt
            {
                public bool Minimal;
                // Zellen des Startplans, die zum Konflikt gehören:
                //   belegt = true  -> Stunde liegt im Startplan in Slot s
                //   belegt = false -> Startplan lässt Slot s für diesen Block frei
                public List<(int b, int s, bool belegt)> Kern = new();
                // Fixierungen, die zum Konflikt gehören (imStartplan = die
                // fixierte Stunde liegt auch im Startplan dort).
                public List<(int b, int s, bool imStartplan)> FixKern = new();
            }

            public List<Konflikt> Konflikte = new();

            // Unterrichte mit unverplanten Stunden (b, Anzahl fehlender Stunden).
            // Kein Konflikt: der Solver platziert diese Stunden frei.
            public List<(int b, int fehlend)> Unverplant = new();
        }

        // Schreibt das Ergebnis der Vorabprüfung ins Log und ins Sheet "ChkStart".
        // regelVerstöße = PlanValidator.Prüfe(Startplan) — liefert die Regel-
        // namen; die Solver-Konflikte sagen, welche davon den Plan blockieren.
        private static void BerichteStartplanPrüfung(
            string excelPfad,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            StartplanPruefErgebnis erg,
            List<PlanValidator.Verletzung> regelVerstöße,
            bool fixRelaxAktiv,
            Action<string> log,
            // für die Ursachen-Erklärung je Konflikt
            int[,] startBelegung = null,
            Dictionary<string, int> fachraumLimit = null,
            bool verbotMinus2Lehrer = false,
            Dictionary<string, LehrerStammdaten> lehrerStammdaten = null,
            KlassenGruppen klassenGruppen = null)
        {
            string Wo(int s) => $"{slots[s].WTag} Std.{slots[s].Stunde}";
            string Fächer(UnterrichtsBlock bl) => string.Join("/", bl.Teile.Select(t => t.Fach).Distinct());
            string Lehrer(UnterrichtsBlock bl) => string.Join("/", bl.Teile.Select(t => t.Lehrer).Distinct());
            string Klassen(UnterrichtsBlock bl) => string.Join(",", bl.Teile.SelectMany(t => t.Klassen).Distinct());
            string Bez(int b) => $"UNr {blocks[b].UNr} ({Fächer(blocks[b])}, {Lehrer(blocks[b])}, {Klassen(blocks[b])})";
            bool IstFix(int b, int s) => slots[s].FixUNrn.Contains(blocks[b].UNr);
            bool UNrFixIn(int unr, int s) => s >= 0 && s < slots.Count && slots[s].FixUNrn.Contains(unr);

            var tabelle = new List<PlanValidator.Verletzung>();
            var kernUNrn = new HashSet<int>();
            var kernNamen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // Lehrer + Klassen
            void MerkeKern(int b)
            {
                kernUNrn.Add(blocks[b].UNr);
                foreach (var tl in blocks[b].Teile)
                {
                    if (!string.IsNullOrWhiteSpace(tl.Lehrer)) kernNamen.Add(tl.Lehrer.Trim());
                    foreach (var k in tl.Klassen)
                        if (!string.IsNullOrWhiteSpace(k)) kernNamen.Add(k.Trim());
                }
            }
            foreach (var kf in erg.Konflikte)
            {
                foreach (var k in kf.Kern) MerkeKern(k.b);
                foreach (var k in kf.FixKern) MerkeKern(k.b);
            }
            bool kernBekannt = erg.Konflikte.Count > 0;

            // -----------------------------------------------------------------
            // URSACHEN eines Konflikts: prüft die beteiligten Stunden direkt gegen
            // die häufigsten harten Regeln (Sperren, Kollisionen, Fachraum,
            // Tagesregel) im Startplan und ergänzt passende Einträge der
            // Planprüfung. Fixierungsbedingte, von Fix-Relax geduldete Fälle
            // werden dabei ausgelassen.
            // -----------------------------------------------------------------
            List<string> Ursachen(StartplanPruefErgebnis.Konflikt kf)
            {
                var gründe = new List<string>();
                void Grund(string g) { if (!gründe.Contains(g)) gründe.Add(g); }

                int nB = blocks.Count, nS = slots.Count;
                var gr = klassenGruppen ?? KlassenGruppen.Leer;
                bool Belegt(int b, int s) => startBelegung != null && startBelegung[b, s] == 1;

                var stellen = kf.Kern.Where(k => k.belegt).Select(k => (b: k.b, s: k.s))
                    .Concat(kf.FixKern.Select(k => (b: k.b, s: k.s)))
                    .Distinct().ToList();

                foreach (var (b, s) in stellen)
                {
                    var bl = blocks[b];
                    bool fixHier = IstFix(b, s);

                    // 1) Sperren (-3, bzw. -2 bei "Verbot -2")
                    if (!(fixRelaxAktiv && fixHier) &&
                        ZeitwunschUnterricht.Gesperrt(slots[s], bl, verbotMinus2Lehrer))
                        Grund($"UNr {bl.UNr} ist in {Wo(s)} gesperrt ({ZeitwunschUnterricht.Wert(slots[s], bl)} in ZWU" +
                              (ZeitwunschUnterricht.Wert(slots[s], bl) == -2 ? ", „Verbot −2“ aktiv" : "") + ").");
                    if (!(fixRelaxAktiv && fixHier))
                        foreach (var tl in bl.Teile)
                        {
                            if (slots[s].LehrerWunsch.TryGetValue(tl.Lehrer, out int lw) &&
                                (lw == -3 || (verbotMinus2Lehrer && lw == -2)))
                                Grund($"Lehrer {tl.Lehrer} ist in {Wo(s)} gesperrt ({lw} in ZWL" +
                                      (lw == -2 ? ", „Verbot −2“ aktiv" : "") + $") – UNr {bl.UNr} darf dort nicht liegen.");
                            foreach (var k in tl.Klassen)
                            {
                                if (AusnahmenZwk.Aktuell.IstIgnoriert(bl, k)) continue;
                                if (slots[s].KlassenWunsch.TryGetValue(k, out int kw) && kw == -3)
                                    Grund($"Klasse {k} ist in {Wo(s)} gesperrt (−3 in ZWK) – UNr {bl.UNr} darf dort nicht liegen.");
                            }
                        }

                    if (startBelegung == null) continue;

                    // 2) Kollisionen mit anderen Stunden des Startplans im selben Slot
                    string wg1 = (bl.WochenGruppe ?? "").Trim();
                    string kkk1 = (bl.KKK ?? "").Trim();
                    var atome1 = new HashSet<string>(gr.AtomeDesBlocks(bl));
                    var lehrer1 = new HashSet<string>(bl.Teile.Select(t => t.Lehrer));
                    for (int b2 = 0; b2 < nB; b2++)
                    {
                        if (b2 == b || !Belegt(b2, s)) continue;
                        var bl2 = blocks[b2];
                        string wg2 = (bl2.WochenGruppe ?? "").Trim();
                        if ((wg1 == "A" && wg2 == "B") || (wg1 == "B" && wg2 == "A")) continue;
                        if (fixRelaxAktiv && fixHier && IstFix(b2, s)) continue;   // geduldet

                        foreach (var l in bl2.Teile.Select(t => t.Lehrer).Where(lehrer1.Contains).Distinct())
                            Grund($"Lehrer {l} hat in {Wo(s)} zwei Stunden: UNr {bl.UNr} und UNr {bl2.UNr}.");

                        string kkk2 = (bl2.KKK ?? "").Trim();
                        bool kkkGleich = kkk1.Length > 0 && kkk1 == kkk2;
                        if (!kkkGleich && gr.AtomeDesBlocks(bl2).Any(atome1.Contains))
                        {
                            string kTxt = string.Join(",", bl.Teile.SelectMany(t => t.Klassen)
                                .Intersect(bl2.Teile.SelectMany(t => t.Klassen)).Distinct());
                            if (kTxt.Length == 0) kTxt = "(gemeinsame Klassengruppe)";
                            Grund($"Klasse {kTxt} hat in {Wo(s)} zwei Stunden: UNr {bl.UNr} und UNr {bl2.UNr}.");
                        }
                    }

                    // 3) Fachraum-Limit (A/B-Woche getrennt, wie RoomConstraint)
                    if (fachraumLimit != null)
                        foreach (var fg in fachraumLimit)
                        {
                            if (bl.FachraumBedarf(fg.Key) <= 0) continue;
                            foreach (string woche in new[] { "A", "B" })
                            {
                                int nFix = 0, nFrei = 0;
                                var beteiligt = new List<int>();
                                for (int b2 = 0; b2 < nB; b2++)
                                {
                                    if (!Belegt(b2, s)) continue;
                                    int bed = blocks[b2].FachraumBedarf(fg.Key);
                                    if (bed <= 0) continue;
                                    string wg = (blocks[b2].WochenGruppe ?? "").Trim();
                                    if (woche == "A" && wg == "B") continue;
                                    if (woche == "B" && wg == "A") continue;
                                    if (fixRelaxAktiv && IstFix(b2, s)) nFix += bed; else nFrei += bed;
                                    beteiligt.Add(blocks[b2].UNr);
                                }
                                bool verletzt = fixRelaxAktiv
                                    ? nFrei > 0 && nFrei > Math.Max(0, fg.Value - nFix)
                                    : nFix + nFrei > fg.Value;
                                if (verletzt)
                                    Grund($"Fachraum „{fg.Key}“ in {Wo(s)}: {nFix + nFrei} Belegungen, erlaubt {fg.Value} " +
                                          $"(UNr {string.Join(", ", beteiligt.Distinct())}).");
                            }
                        }
                }

                // 4) Tagesregel (Stunden desselben Unterrichts je Tag)
                if (startBelegung != null)
                    foreach (var b in stellen.Select(st => st.b).Distinct())
                    {
                        if (BlockBeliebigOft(blocks[b]) || blocks[b].Teile.Count == 0) continue;
                        int maxD = blocks[b].Teile.Max(t => t.MaxDoppel);
                        int limit = (maxD == 0 && blocks[b].Wst >= 2) ? 1 : 2;
                        foreach (var tag in stellen.Where(st => st.b == b).Select(st => slots[st.s].WTag).Distinct())
                        {
                            var amTag = Enumerable.Range(0, nS).Where(s => slots[s].WTag == tag && Belegt(b, s)).ToList();
                            int fixAnz = amTag.Count(s => IstFix(b, s));
                            int erlaubt = fixRelaxAktiv ? Math.Max(limit, fixAnz) : limit;
                            if (amTag.Count > erlaubt)
                                Grund($"UNr {blocks[b].UNr} hat am {tag} {amTag.Count} Stunden, erlaubt {erlaubt} (Tagesregel).");
                        }
                    }

                // 5) Passende Einträge der Planprüfung (ohne geduldete/unverplante)
                var unrs = new HashSet<int>(stellen.Select(st => blocks[st.b].UNr));
                unrs.UnionWith(kf.Kern.Select(k => blocks[k.b].UNr));
                var namen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var b in kf.Kern.Select(k => k.b).Concat(kf.FixKern.Select(k => k.b)).Distinct())
                    foreach (var tl in blocks[b].Teile)
                    {
                        if (!string.IsNullOrWhiteSpace(tl.Lehrer)) namen.Add(tl.Lehrer.Trim());
                        foreach (var k in tl.Klassen) if (!string.IsNullOrWhiteSpace(k)) namen.Add(k.Trim());
                    }
                var stellenSlots = new HashSet<(string, int)>(stellen.Select(st => (slots[st.s].WTag, slots[st.s].Stunde)));
                var stellenTage = new HashSet<string>(stellen.Select(st => slots[st.s].WTag));
                var unverplanteUNrn = new HashSet<int>(erg.Unverplant.Select(u => blocks[u.b].UNr));

                bool NamenTreffer(PlanValidator.Verletzung v) =>
                    (!string.IsNullOrWhiteSpace(v.Klasse) && namen.Contains(v.Klasse.Trim())) ||
                    (!string.IsNullOrWhiteSpace(v.Lehrer) &&
                     v.Lehrer.Split(new[] { ',', '|', '/' }, StringSplitOptions.RemoveEmptyEntries)
                             .Any(n => namen.Contains(n.Trim())));
                bool UNrTreffer(PlanValidator.Verletzung v) =>
                    (v.UNr > 0 && unrs.Contains(v.UNr)) ||
                    (v.BetroffeneUNrn != null && v.BetroffeneUNrn.Any(unrs.Contains));

                int ausPrüfung = 0;
                foreach (var v in regelVerstöße ?? new List<PlanValidator.Verletzung>())
                {
                    if (ausPrüfung >= 8) break;
                    if (v.Kategorie.StartsWith("Hinweis", StringComparison.OrdinalIgnoreCase)) continue;
                    if (FixBedingt(v)) continue;
                    if (v.Kategorie == "Wochenstunden" && unverplanteUNrn.Contains(v.UNr)) continue;

                    bool passt;
                    if (!string.IsNullOrEmpty(v.Tag) && v.Stunde > 0)
                        passt = stellenSlots.Contains((v.Tag, v.Stunde)) &&
                                (UNrTreffer(v) || NamenTreffer(v) ||
                                 (v.Kategorie == "Fachraum-Limit" &&
                                  stellen.Any(st => blocks[st.b].FachraumBedarf(v.Fach) > 0)));
                    else if (!string.IsNullOrEmpty(v.Tag))
                        passt = stellenTage.Contains(v.Tag) && (UNrTreffer(v) || NamenTreffer(v));
                    else
                        passt = UNrTreffer(v) || NamenTreffer(v);

                    if (passt)
                    {
                        string ort = string.IsNullOrEmpty(v.Tag) ? "" : (v.Stunde > 0 ? $"{v.Tag} Std.{v.Stunde}: " : $"{v.Tag}: ");
                        Grund($"laut Planprüfung [{v.Kategorie}] {ort}{v.Details}");
                        ausPrüfung++;
                    }
                }

                // 6) Nichts gefunden: Zusammenspiel; harte StD-Regeln nennen
                if (gründe.Count == 0)
                {
                    var hartLehrer = new List<string>();
                    if (lehrerStammdaten != null)
                        foreach (var l in kf.Kern.Select(k => k.b).Concat(kf.FixKern.Select(k => k.b))
                                     .SelectMany(b => blocks[b].Teile.Select(t => t.Lehrer))
                                     .Where(l => !string.IsNullOrWhiteSpace(l)).Distinct())
                            if (lehrerStammdaten.TryGetValue(l, out var sd) && sd != null && sd.HatHarteRegel)
                                hartLehrer.Add(BeschreibeHarteRegeln(sd));
                    Grund("Keine einzelne Regel direkt erkennbar – vermutlich das Zusammenspiel mehrerer harter Regeln " +
                          "(z. B. Std./Tag, Hohlstunden, freie Tage, Spät-Früh, Doppelstunden-Vorgaben)." +
                          (hartLehrer.Count > 0 ? " Beteiligte Lehrer mit harten StD-Regeln: " + string.Join("; ", hartLehrer) + "." : ""));
                }
                return gründe;
            }

            log?.Invoke("=== Vorabprüfung Startplan (harte Regeln des Solver-Modells" +
                        (fixRelaxAktiv ? ", inkl. Fix-Relax-Duldungen" : ", Fix-Relax aus") + ") ===");

            if (erg.Unklar)
            {
                log?.Invoke($"  ? Prüfung ohne Ergebnis ({erg.GrundUnvollständig}).");
            }
            else if (erg.Zulässig)
            {
                log?.Invoke("  ✓ Der Startplan erfüllt alle harten Regeln des Modells" +
                            (erg.Unverplant.Count > 0 ? " (die unverplanten Stunden lassen sich unterbringen)" : "") +
                            ". Findet „Minimale Änderungen“ trotzdem keine Lösung, reicht das Zeitlimit nicht – " +
                            "Zeitlimit im Dialog erhöhen.");
            }
            else
            {
                log?.Invoke("  ✗ Der Startplan verletzt harte Regeln, die " +
                            (fixRelaxAktiv ? "auch Fix-Relax nicht duldet" : "der Solver nicht duldet (Fix-Relax ist aus)") +
                            ". Der Solver kann ihn deshalb nicht übernehmen.");

                if (!kernBekannt)
                {
                    if (erg.VomNutzerAbgebrochen)
                        log?.Invoke("    (Prüfung vom Nutzer abgebrochen, bevor ein Konflikt benannt war.)");
                    else if (erg.ModellOhneAnnahmenUnlösbar)
                        log?.Invoke("    Das Modell ist schon OHNE Startplan und OHNE Fixierungen unlösbar – die Ursache " +
                                    "liegt in den Daten/Regeln (z. B. StD, freie Tage, Doppelstunden-Vorgaben), nicht im Startplan.");
                    else
                        log?.Invoke("    (Der Solver hat keine einzelnen Stunden benannt. Unten sind die Regelverstöße des " +
                                    "Startplans aufgeführt; fixierungsbedingte, die Fix-Relax duldet, sind gekennzeichnet.)");
                }
                else
                {
                    string vollständigTxt =
                        erg.VomNutzerAbgebrochen ? " – Suche vom Nutzer abgebrochen, es kann weitere geben" :
                        erg.Abgebrochen ? " – Suche an der Grenze (100 Konflikte / 2 min) beendet, es kann weitere geben" :
                        erg.WeitereUnklar ? " – danach Zeitlimit, es kann weitere geben" :
                        erg.WeitereNichtBenannt ? " – danach ein weiterer Konflikt ohne benannte Stunden (siehe Regelverstöße)" :
                        " – das sind ALLE Konflikte";
                    log?.Invoke($"  {erg.Konflikte.Count} Konflikt(e) im Startplan{vollständigTxt}:");

                    int nr = 0;
                    foreach (var kf in erg.Konflikte)
                    {
                        nr++;
                        string kat = $"Startplan-Konflikt {nr}";
                        log?.Invoke($"  Konflikt {nr} ({kf.Kern.Count + kf.FixKern.Count} Stelle(n)" +
                                    $"{(kf.Minimal ? "" : ", nicht vollständig eingegrenzt")}):");

                        foreach (var (b, s, imStartplan) in kf.FixKern.OrderBy(k => k.s).ThenBy(k => blocks[k.b].UNr))
                        {
                            string zusatz = imStartplan ? "" : " – liegt im Startplan aber NICHT dort (Widerspruch zur Fixierung)";
                            log?.Invoke($"    • {Bez(b)} ist in {Wo(s)} fixiert{zusatz}");
                            tabelle.Add(new PlanValidator.Verletzung(
                                kat, slots[s].WTag, slots[s].Stunde, blocks[b].UNr,
                                Lehrer(blocks[b]) + " | " + Klassen(blocks[b]), Fächer(blocks[b]),
                                "Fixierung gehört zum Konflikt" + zusatz + ".",
                                ZeilenText: blocks[b].Zeilentext));
                        }

                        foreach (var (b, s, _) in kf.Kern.Where(k => k.belegt)
                                     .OrderBy(k => k.s).ThenBy(k => blocks[k.b].UNr))
                        {
                            string fixTxt = IstFix(b, s) ? " [fixiert]" : "";
                            log?.Invoke($"    • {Bez(b)} liegt in {Wo(s)}{fixTxt}");
                            tabelle.Add(new PlanValidator.Verletzung(
                                kat, slots[s].WTag, slots[s].Stunde, blocks[b].UNr,
                                Lehrer(blocks[b]) + " | " + Klassen(blocks[b]), Fächer(blocks[b]),
                                "Liegt im Startplan hier" + fixTxt + " und gehört zum Konflikt.",
                                ZeilenText: blocks[b].Zeilentext));
                        }

                        foreach (var grp in kf.Kern.Where(k => !k.belegt).GroupBy(k => k.b))
                        {
                            string slotsTxt = string.Join(", ", grp.OrderBy(k => k.s).Select(k => Wo(k.s)));
                            log?.Invoke($"    • {Bez(grp.Key)}: Startplan lässt frei: {slotsTxt} " +
                                        "– laut Modell fehlt dem Unterricht hier eine Stunde bzw. sie liegt falsch verteilt.");
                            tabelle.Add(new PlanValidator.Verletzung(
                                kat, "", 0, blocks[grp.Key].UNr,
                                Lehrer(blocks[grp.Key]) + " | " + Klassen(blocks[grp.Key]), Fächer(blocks[grp.Key]),
                                "Startplan lässt frei: " + slotsTxt + " – Stunde fehlt bzw. falsch verteilt.",
                                ZeilenText: blocks[grp.Key].Zeilentext));
                        }

                        var gründe = Ursachen(kf);
                        log?.Invoke(gründe.Count == 1 ? "    Ursache:" : "    Ursachen:");
                        foreach (var g in gründe)
                        {
                            log?.Invoke($"      → {g}");
                            tabelle.Add(new PlanValidator.Verletzung(kat, "", 0, 0, "", "", "Ursache: " + g));
                        }

                        bool nurFixiert = kf.Kern.All(k => k.belegt && IstFix(k.b, k.s)) &&
                                          kf.FixKern.All(k => k.imStartplan);
                        if (fixRelaxAktiv && nurFixiert)
                            log?.Invoke("    ⚠ An diesem Konflikt sind NUR fixierte Stunden beteiligt. Das müsste Fix-Relax " +
                                        "dulden – bitte diesen Auszug melden (mögliche Lücke in Fix-Relax).");
                    }

                    log?.Invoke("  Hinweis: Hängen Konflikte an einer Fixierung (z. B. „ist fixiert – liegt im Startplan " +
                                "aber NICHT dort“), sind die folgenden oft Folgekonflikte: Was dort im Startplan liegt, " +
                                "muss dann ebenfalls weichen.");
                }
            }

            // Unverplante Stunden: Hinweis (kein Konflikt).
            var unverplantUNrn = new HashSet<int>(erg.Unverplant.Select(u => blocks[u.b].UNr));
            if (erg.Unverplant.Count > 0)
            {
                int summe = erg.Unverplant.Sum(u => u.fehlend);
                log?.Invoke($"  Hinweis: {erg.Unverplant.Count} Unterricht(e) mit zusammen {summe} unverplanten " +
                            "Stunde(n) im Startplan – kein Konflikt, der Solver platziert sie frei:");
                int gezeigtU = 0;
                foreach (var (b, fehlend) in erg.Unverplant.OrderBy(u => blocks[u.b].UNr))
                {
                    if (gezeigtU++ < 40)
                        log?.Invoke($"    • {Bez(b)}: {fehlend} Stunde(n) unverplant");
                    tabelle.Add(new PlanValidator.Verletzung(
                        "Unverplant", "", 0, blocks[b].UNr,
                        Lehrer(blocks[b]) + " | " + Klassen(blocks[b]), Fächer(blocks[b]),
                        $"{fehlend} Stunde(n) unverplant – wird vom Solver frei platziert (kein Konflikt).",
                        ZeilenText: blocks[b].Zeilentext));
                }
                if (gezeigtU > 40)
                    log?.Invoke($"    … {gezeigtU - 40} weitere, siehe Sheet 'ChkStart'.");
            }

            // Beteiligte UNrn eines Regelverstoßes. Reihenfolge: BetroffeneUNrn,
            // UNr, "UNr: a, b" im Detailtext (z. B. Fach/Klasse/Tag-Doppel-Regel),
            // sonst alle Unterrichte mit diesem Fach in dieser Klasse (Fach pro
            // Klasse pro Tag). null = nicht ermittelbar.
            HashSet<int> BeteiligteUNrn(PlanValidator.Verletzung v)
            {
                if (v.BetroffeneUNrn != null && v.BetroffeneUNrn.Count > 0) return new HashSet<int>(v.BetroffeneUNrn);
                if (v.UNr > 0) return new HashSet<int> { v.UNr };
                var m = System.Text.RegularExpressions.Regex.Match(v.Details ?? "", @"UNr:\s*([0-9][0-9,\s]*)");
                if (m.Success)
                {
                    var aus = new HashSet<int>(m.Groups[1].Value
                        .Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(z => int.TryParse(z, out int n) ? n : 0).Where(n => n > 0));
                    if (aus.Count > 0) return aus;
                }
                if (!string.IsNullOrWhiteSpace(v.Klasse) && !string.IsNullOrWhiteSpace(v.Fach))
                {
                    var aus = new HashSet<int>(blocks
                        .Where(bl => bl.Teile.Any(tl => tl.Fach == v.Fach && tl.Klassen.Contains(v.Klasse)))
                        .Select(bl => bl.UNr));
                    if (aus.Count > 0) return aus;
                }
                return null;
            }

            // Ist ein Regelverstoß rein fixierungsbedingt (alle beteiligten
            // Stunden in diesem Slot fixiert)? Dann duldet ihn Fix-Relax.
            bool FixBedingt(PlanValidator.Verletzung v)
            {
                if (!fixRelaxAktiv) return false;
                // Beide Verbote meldet die Prüfung nur, wenn mindestens eine nicht
                // fixierte Stunde beteiligt ist – also nie fixierungsbedingt.
                if (v.Kategorie == PlanValidator.KatSpäteDoppel ||
                    v.Kategorie == PlanValidator.KatBadUnits) return false;
                // Höchstzahl Vber ebenso; bei der Mindestzahl fehlen Stunden, dafür
                // ist keine der vorhandenen fixierten der Grund.
                if (v.Kategorie == Bereitschaft.Name ||
                    v.Kategorie == Bereitschaft.NameHöchstzahl) return false;
                if (v.Kategorie == "DoppelHohl" || v.Kategorie == "DreifachHohl") return LückeFixBedingt(v);
                // Wochen- bzw. Tagesregeln ohne Slot (Doppelstunden, Hohlstunden,
                // Std./Tag …): eigene Prüfung über die Stunden der betroffenen UNrn.
                if (string.IsNullOrEmpty(v.Tag) || v.Stunde <= 0) return WochenregelFixBedingt(v);
                int s = slots.FindIndex(z => z.WTag == v.Tag && z.Stunde == v.Stunde);
                if (s < 0) return false;
                var unrs = BeteiligteUNrn(v)?.ToList();
                if (unrs == null) return false;

                switch (v.Kategorie)
                {
                    case "Keine 3 in Folge":
                        return s + 2 < slots.Count &&
                               slots[s + 1].WTag == v.Tag && slots[s + 2].WTag == v.Tag &&
                               unrs.All(u => UNrFixIn(u, s) && UNrFixIn(u, s + 1) && UNrFixIn(u, s + 2));
                    case "Pausen-Verletzung":
                        return s + 1 < slots.Count &&
                               unrs.All(u => UNrFixIn(u, s) || UNrFixIn(u, s + 1)) &&
                               unrs.Any(u => UNrFixIn(u, s)) && unrs.Any(u => UNrFixIn(u, s + 1));
                    default:
                        return unrs.All(u => UNrFixIn(u, s));
                }
            }

            // Doppel-/Dreifachhohlstunde: geduldet, wenn JEDE solche Lücke der
            // Lehrkraft an dem Tag zwischen zwei fixierten Stunden liegt (wie im
            // Solver-Modell; die Ränder dürfen nicht fixiert sein).
            bool LückeFixBedingt(PlanValidator.Verletzung v)
            {
                if (startBelegung == null || string.IsNullOrEmpty(v.Tag)) return false;
                var tagesSlots = Enumerable.Range(0, slots.Count)
                    .Where(s => slots[s].WTag == v.Tag).OrderBy(s => slots[s].Stunde).ToList();
                var lehrerIdx = Enumerable.Range(0, blocks.Count)
                    .Where(b => blocks[b].Teile.Any(tl => tl.Lehrer == v.Lehrer)).ToList();
                var unterrichtIdx = lehrerIdx.Where(b => !Hohlstunden.NurVber(blocks[b], v.Lehrer)).ToList();
                var belegt = tagesSlots.Select(s => lehrerIdx.Any(b => startBelegung[b, s] == 1)).ToList();
                var unterricht = tagesSlots.Select(s => unterrichtIdx.Any(b => startBelegung[b, s] == 1)).ToList();
                var fixiert = tagesSlots.Select(s => lehrerIdx.Any(b => IstFix(b, s))).ToList();

                // Erzwingen die Fixierungen diese Hohlstunde? Eine Vber-Stunde muss
                // selbst fixiert sein, eine freie zwischen fixierten liegen.
                bool FixHohl(int i) => belegt[i]
                    ? fixiert[i]
                    : fixiert.Take(i).Any(f => f) && fixiert.Skip(i + 1).Any(f => f);

                bool gefunden = false;
                foreach (var (von, länge) in Hohlstunden.Folgen(Hohlstunden.JePlatz(belegt, unterricht)))
                {
                    if (v.Kategorie == "DoppelHohl" ? länge != 2 : länge < 3) continue;
                    if (!Enumerable.Range(von, länge).All(FixHohl)) return false;
                    gefunden = true;
                }
                return gefunden;
            }

            // Regel ohne Slot (Woche oder ganzer Tag): fixierungsbedingt, wenn
            //  (a) ALLE Stunden der betroffenen UNrn im Startplan (bei Tagesregeln:
            //      an diesem Tag) fixiert sind – dann bestimmen allein die
            //      Fixierungen die Lage, wie im Solver (Min/Max entfällt bzw.
            //      Grenze wird auf die fixierte Zahl angehoben), oder
            //  (b) bei „Doppelstunden“: JEDE Doppelstunde der Gruppe besteht aus
            //      zwei fixierten Stunden (Solver hebt maxD auf diese Zahl an).
            // Ohne Startplan-Belegung oder ohne UNrn: nicht beurteilbar -> false.
            bool WochenregelFixBedingt(PlanValidator.Verletzung v)
            {
                if (startBelegung == null) return false;
                var unrs = BeteiligteUNrn(v);
                if (unrs == null) return false;

                var bIdx = Enumerable.Range(0, blocks.Count).Where(b => unrs.Contains(blocks[b].UNr)).ToList();
                if (bIdx.Count == 0) return false;
                bool AmTag(int s) => string.IsNullOrEmpty(v.Tag) || slots[s].WTag == v.Tag;

                // (a) alle belegten Stunden fixiert?
                int belegt = 0;
                bool alleFix = true;
                foreach (int b in bIdx)
                    for (int s = 0; s < slots.Count; s++)
                    {
                        if (startBelegung[b, s] != 1 || !AmTag(s)) continue;
                        belegt++;
                        if (!IstFix(b, s)) { alleFix = false; break; }
                    }
                if (belegt > 0 && alleFix) return true;

                // (b) Doppelstunden: jedes Paar benachbarter Stunden der Gruppe am
                // selben Tag muss auf beiden Seiten fixiert sein.
                if (v.Kategorie == "Doppelstunden")
                {
                    int paare = 0;
                    for (int s = 0; s + 1 < slots.Count; s++)
                    {
                        if (slots[s].WTag != slots[s + 1].WTag || !AmTag(s)) continue;
                        var links = bIdx.Where(b => startBelegung[b, s] == 1).ToList();
                        var rechts = bIdx.Where(b => startBelegung[b, s + 1] == 1).ToList();
                        if (links.Count == 0 || rechts.Count == 0) continue;
                        paare++;
                        bool fixLinks = links.Any(b => IstFix(b, s));
                        bool fixRechts = rechts.Any(b => IstFix(b, s + 1));
                        if (!fixLinks || !fixRechts) return false;
                    }
                    return paare > 0;
                }
                return false;
            }

            // Betrifft ein Regelverstoß Stunden aus einem der Konflikte?
            bool BetrifftKern(PlanValidator.Verletzung v)
            {
                var beteiligt = BeteiligteUNrn(v);
                if (beteiligt != null) return beteiligt.Any(kernUNrn.Contains);
                if (v.UNr > 0 && kernUNrn.Contains(v.UNr)) return true;
                if (v.BetroffeneUNrn != null && v.BetroffeneUNrn.Any(kernUNrn.Contains)) return true;
                if (!string.IsNullOrWhiteSpace(v.Klasse) && kernNamen.Contains(v.Klasse.Trim())) return true;
                if (v.UNr == 0 && v.BetroffeneUNrn == null && !string.IsNullOrWhiteSpace(v.Lehrer))
                    return v.Lehrer.Split(new[] { ',', '|', '/' }, StringSplitOptions.RemoveEmptyEntries)
                                   .Any(n => kernNamen.Contains(n.Trim()));
                return false;
            }

            // Urteil je Regelverstoß; Rang 0 = zuerst anzeigen.
            (string urteil, bool rot, int rang) Urteil(PlanValidator.Verletzung v)
            {
                if (v.Kategorie == "Wochenstunden" && v.UNr > 0 && unverplantUNrn.Contains(v.UNr))
                    return ("unverplant – wird vom Solver frei platziert", false, 2);
                if (erg.Zulässig) return ("geduldet", false, 3);
                bool fix = FixBedingt(v);
                if (kernBekannt)
                {
                    bool imKern = BetrifftKern(v);
                    if (fix && imKern) return ("fixierungsbedingt – von Fix-Relax geduldet; die UNr gehört zwar zu " +
                                               "einem Konflikt, dessen Ursache ist aber eine andere Regel", false, 2);
                    if (fix)           return ("fixierungsbedingt – von Fix-Relax geduldet", false, 2);
                    if (imKern)        return ("BLOCKIERT", true, 0);
                    // 576: „Nicht ausschlaggebend“ steht nur fest, wenn alle Konflikte
                    // gefunden sind.
                    if (erg.GrundUnvollständig != null)
                        return ("nicht geprüft – kann ebenfalls blockieren", false, 1);
                    return ("nicht ausschlaggebend", false, 3);
                }
                if (fix) return ("fixierungsbedingt – von Fix-Relax geduldet", false, 2);
                if (erg.Unklar || erg.VomNutzerAbgebrochen)
                    return ("nicht geprüft – kann blockieren", false, 1);
                return ("vermutlich blockierend – Solver hat keine Stunden benannt", true, 1);
            }

            var harte = (regelVerstöße ?? new List<PlanValidator.Verletzung>())
                .Where(v => !v.Kategorie.StartsWith("Hinweis", StringComparison.OrdinalIgnoreCase))
                .Select(v => (v, u: Urteil(v)))
                .OrderBy(z => z.u.rang)
                .ToList();

            if (harte.Count == 0)
            {
                log?.Invoke("  Planprüfung: keine Regelverstöße im Startplan gefunden.");
            }
            else
            {
                int geduldet = harte.Count(z => z.u.rang == 2 && z.u.urteil.StartsWith("fixierungsbedingt"));
                int unverplant = harte.Count(z => z.u.urteil.StartsWith("unverplant"));
                int nichtGeprüft = harte.Count(z => z.u.urteil.StartsWith("nicht geprüft"));
                var teile = new List<string>();
                if (nichtGeprüft > 0) teile.Add($"{nichtGeprüft} nicht geprüft (Prüfung endete vorzeitig)");
                if (geduldet > 0) teile.Add($"{geduldet} fixierungsbedingt (von Fix-Relax geduldet)");
                if (unverplant > 0) teile.Add($"{unverplant} wegen unverplanter Stunden (kein Konflikt)");
                log?.Invoke($"  Planprüfung: {harte.Count} Regelverstoß/-verstöße im Startplan" +
                            (teile.Count > 0 ? ", davon " + string.Join(", ", teile) : "") + ":");
                int gezeigt = 0;
                foreach (var (v, u) in harte)
                {
                    string ort = string.IsNullOrEmpty(v.Tag) ? "" :
                        (v.Stunde > 0 ? $"{v.Tag} Std.{v.Stunde}: " : $"{v.Tag}: ");
                    string wer = v.UNr > 0 ? $"UNr {v.UNr} " : (string.IsNullOrWhiteSpace(v.Lehrer) ? "" : v.Lehrer + " ");
                    if (gezeigt < 40)
                        log?.Invoke($"    {(u.rot ? "⛔" : "·")} [{v.Kategorie}] {ort}{wer}– {v.Details}  ({u.urteil})");
                    gezeigt++;
                    tabelle.Add(v with { Details = $"[{u.urteil}] {v.Details}" });
                }
                if (gezeigt > 40)
                    log?.Invoke($"    … {gezeigt - 40} weitere, siehe Sheet 'ChkStart'.");
            }

            // 576: Endete die Prüfung vorzeitig, steht das als erste Zeile im Blatt.
            if (erg.GrundUnvollständig != null)
                tabelle.Insert(0, new PlanValidator.Verletzung(
                    "Prüfung unvollständig", "", 0, 0, "", "",
                    $"Grund: {erg.GrundUnvollständig}. " +
                    (kernBekannt
                        ? "Es kann weitere Konflikte geben. „Nicht geprüft“ heißt: Ob dieser Regelverstoß den Startplan blockiert, ist offen."
                        : "Ob die aufgeführten Regelverstöße den Startplan blockieren, ist offen.")));

            try
            {
                PlanValidator.SchreibeTabelle(excelPfad, tabelle, "ChkStart");
                log?.Invoke("  Ergebnis der Vorabprüfung auch im Sheet 'ChkStart'.");
            }
            catch (Exception ex)
            {
                log?.Invoke($"  Sheet 'ChkStart' konnte nicht geschrieben werden: {ex.Message}");
            }
            log?.Invoke("=== Ende Vorabprüfung ===");
        }

        // =====================================================
        // ÖFFENTLICHE METHODE: MINIMALE ÄNDERUNGEN (Button 15)
        // Führt einen Solver-Lauf mit Stabilitätsbelohnung durch.
        // Der Ausgangsplan (als int[,] belegung) gibt vor, welche
        // Block-Slot-Belegungen beibehalten werden sollen. Das
        // stabilitaetsGewicht steuert, wie stark der Solver am
        // Ausgangsplan "klebt" gegenüber reiner Qualitätsoptimierung.
        // Entplante Blöcke (belegung[b,*] == 0 überall) erhalten
        // keinen Stabilitäts-Anker – der Solver platziert sie frei.
        // =====================================================
        public static List<(int quality, int badUnits, int[,] belegung, string label, List<UnterrichtsBlock> blocks)>
            PlanenMitStabilitaet(
            string excelPfad,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            Dictionary<string, int> fachraumLimit,
            Dictionary<string, int> extraFreieTage,
            int[,] ausgangsplanBelegung,
            int stabilitaetsGewicht,
            int anzahlLoesungen,
            int zeitlimitSekunden,
            HashSet<string> nichtFreieTage,
            int gewichtFrüh,
            int gewichtSpät,
            int gewichtPäd,
            int gewichtFrei,
            int strafeHohl,
            int strafeDoppelHohl,
            int strafeDreifachHohl,
            int strafeStdFolge,
            int strafeEinzel,
            int strafeSpäteLk,
            int grenzeSpäteLk,
            Dictionary<string, LehrerStammdaten> lehrerStammdaten,
            List<(int stundeVor, int stundeNach)> grossePausen,
            bool verbotSpäteDoppel,
            int hauptfachSpätAnteilProzent,
            int strafeHauptfachSpät,
            bool verbotMinus2Lehrer,
            int strafeMinus2Lehrer,
            HashSet<string> lehrerFreiTageMinus2,
            HashSet<string> lehrerFreiTageMinus3,
            Action<string> log,
            out string debug,
            // Freie Stunden (Teilband) — optional, damit bestehende Aufrufer
            // unveraendert bleiben.
            Dictionary<string, int> extraFreieStunden = null,
            Dictionary<string, (int von, int bis)> freieStundenBereich = null,
            HashSet<string> lehrerFreieStundenMinus2 = null,
            HashSet<string> lehrerFreieStundenMinus3 = null,
            // "Fächer-Doppelstd. nicht am selben Tag" — auch im Stabilitätsmodus,
            // damit der Nah-Klon dieselbe weiche Regel berücksichtigt.
            HashSet<string> doppelSelberTagFaecher = null,
            int strafeDoppelSelberTag = 5,
            // "Später Tag -> späterer Beginn am Folgetag" — auch im
            // Stabilitätsmodus, damit der Nah-Klon die Regel berücksichtigt.
            int spätGrenzeFolgetag = 8,
            int frühGrenzeFolgetag = 1,
            int strafeSpätFrüh = 0,
            int schwelleStdTagVortag = 0,
            HashSet<string> lehrerSpätFrühMinus2 = null,
            HashSet<string> lehrerSpätFrühMinus3 = null,
            // Klassengruppen (Untis-Konzept). null => Leer = kein Feature.
            KlassenGruppen klassenGruppen = null,
            // Fix-Relax (PM-Option): gesetzt => jeder Nah-Klon wird DIREKT
            // tolerant gelöst. Fixierungen bleiben hart, nur die von IHNEN
            // verursachten harten Verstöße werden geduldet (wie in Planen()).
            // false = unverändertes Verhalten.
            bool fixRelaxBeiFixInfeasible = false,
            // Teilplan: nicht fehlerfrei verplanbare Unterrichte werden
            // fallengelassen (wie Teilplan bei Knopf 10), statt dass der Lauf
            // ohne Lösung endet. Phase A startet vom Ausgangsplan und behält
            // bei Gleichstand dessen verplante UNr. false = unverändert.
            bool teilplanModus = false,
            // Absoluter Wochenstunden-Gap für Phase A (0 = exakt).
            int teilplanGapWst = 0,
            // Rückfrage vor der (u. U. langen) Ursachensuche bei Unlösbarkeit;
            // Parameter: mögliche Höchstdauer der Suche in Sekunden (575).
            // Wird höchstens EINMAL gestellt. null = Ursachensuche ohne Rückfrage
            // (bisheriges Verhalten).
            Func<int, bool>? darfDiagnose = null,
            // Häkchen „Fixierte Unterrichte nie weglassen“ (nur mit Teilplan).
            bool teilplanFixierteBehalten = false,
            // NuHo-Strafe in der Suche, wie in Planen().
            int nuHoSollwert = 0,
            int strafeNuHo = 0,
            // Statusfenster und „Abbrechen“ (574), wie in Planen(). Nach einem
            // Abbruch kommen die fertigen Lösungen und der beste Plan der gerade
            // laufenden Suche zurück.
            Action<SolverFortschritt>? fortschritt = null,
            System.Threading.CancellationToken abbruch = default)
        {
            debug = "";
            _infeasibleDetails.Clear();
            TeilplanFixierteUnvereinbar = false;

            // Klassengruppen für diesen Lauf hinterlegen (PlanenIntern liest den
            // statischen Stand). Leer = wie bisher.
            _klassenGruppen = klassenGruppen ?? KlassenGruppen.Leer;

            // Stabilitätsmodus nutzt den schnellen Solver NICHT (eigenes Feature).
            _bereitschaftAus = false;
            _schnell = null;
            _schnellCapsAus = false;

            // Abbruch-Token für die Diagnose-Hilfsmethoden hinterlegen (wie in
            // Planen()); am Ende wieder geleert.
            _laufAbbruch = abbruch;
            var reporter = fortschritt != null ? new FortschrittReporter(fortschritt) : null;
            reporter?.SetzePhase("Lauf wird vorbereitet …");

            // Rückfrage „Mehr Laufzeit?“ wie in Planen().
            _mehrZeitFragen = darfDiagnose != null;

            int B = blocks.Count;
            int S = slots.Count;

            // Fix-Relax nur, wenn die Option gesetzt ist UND es überhaupt
            // Fixierungen gibt (sonst wäre der Relax-Modus ohnehin wirkungslos).
            bool fixRelaxAktiv = fixRelaxBeiFixInfeasible &&
                slots.Any(sl => sl.FixUNrn != null && sl.FixUNrn.Count > 0);
            if (fixRelaxAktiv)
                log?.Invoke("Stabilitätsmodus: Fix-Relax aktiv – Fixierungen bleiben hart, " +
                            "die von ihnen verursachten harten Verstöße werden geduldet.");

            // Ausgangsplan als blockIdx → slotIdx konvertieren.
            // Hat ein Block mehrere Stunden (Wst > 1), wird jede einzeln
            // eingetragen – x[b,s] wird pro Slot belohnt, nicht pro Block.
            var ausgangsplanDict = new Dictionary<int, int>();
            for (int b = 0; b < B && b < ausgangsplanBelegung.GetLength(0); b++)
                for (int s = 0; s < S && s < ausgangsplanBelegung.GetLength(1); s++)
                    if (ausgangsplanBelegung[b, s] == 1)
                        ausgangsplanDict[b * S + s] = s; // Schlüssel eindeutig per (b,s)-Paar

            // Flache Dictionary für PlanenIntern: pro (blockIdx, slotIdx)-Paar
            // einen eigenen Eintrag – PlanenIntern erwartet blockIdx*S+slotIdx
            // als Schlüssel NICHT, sondern blockIdx → slotIdx für EINE Stunde.
            // Wir übergeben stattdessen eine Liste aller (b,s)-Paare als
            // Dictionary<int,int> wobei Key = b*S+s und Value = s; PlanenIntern
            // iteriert darüber und wertet kvp.Key/S als blockIdx, kvp.Key%S als slotIdx.
            // → Eigenes Dictionary-Format: Key = blockIdx, Value = slotIdx für JEDEN Slot.
            // Da ein Block mehrere Slots haben kann, verwenden wir b*S+s als Key.
            // PlanenIntern muss dies auflösen. Wir passen die Auflösung deshalb an:
            // Tatsächlich wird in PlanenIntern über ausgangsplan.Keys iteriert und
            // kvp.Key als blockIdx, kvp.Value als slotIdx verwendet. Für Wst>1-Blöcke
            // brauchen wir MEHRERE Einträge → wir nutzen einen getrennten Dictionary-Typ.
            // LÖSUNG: Wir übergeben ausgangsplan als Dictionary<int,int> mit
            // Key = b*1000+s (Compound-Key) und lösen das in PlanenIntern auf.
            // Einfacher: PlanenIntern bekommt die Pairs direkt als List<(int b, int s)>.
            // Da das eine breaking change wäre, verwenden wir stattdessen
            // Dictionary<int,int> mit Key=b (überschreibt auf letztem s bei Wst>1)
            // und verarbeiten jeden belegten (b,s)-Slot einzeln durch den neuen
            // erweiterten Mechanismus: ausgangsplan speichert alle belegten Slots.

            // KORREKTUR: Das richtige Dictionary für PlanenIntern ist blockIdx→slotIdx
            // und belohnt x[blockIdx, slotIdx]. Bei Wst>1 hat der Block mehrere Slots,
            // also mehrere Einträge – mit unterschiedlichen Keys. Wir nutzen
            // Dictionary<int,int> mit einem Compound-Key (b * S + s) und passen
            // die Schleife in PlanenIntern entsprechend an (Key/S = b, Key%S = s).
            var ausgangsCompound = new Dictionary<int, int>();
            for (int b = 0; b < B && b < ausgangsplanBelegung.GetLength(0); b++)
                for (int s = 0; s < S && s < ausgangsplanBelegung.GetLength(1); s++)
                    if (ausgangsplanBelegung[b, s] == 1)
                        ausgangsCompound[b * S + s] = s; // Value wird in PlanenIntern nicht gebraucht

            // =====================================================
            // STARTPLAN AN DIE FIXIERUNGEN ANPASSEN
            // Liegt eine fixierte Stunde im Startplan nicht an ihrem fixierten
            // Slot, wird sie in dieser (internen) Kopie dorthin gelegt. Damit die
            // Wochenstundenzahl stimmt, fällt dafür eine NICHT fixierte Stunde
            // desselben Unterrichts weg (bevorzugt am selben Tag, sonst die
            // zeitlich nächste). So bekommt der Solver einen Startwert, der zu
            // den Fixierungen passt, und muss nur noch die dadurch entstehenden
            // Kollisionen auflösen. Gespeicherte Lösung und "Fix UNrn" bleiben
            // unverändert; die Abweichungsliste vergleicht weiter mit dem
            // ursprünglichen Startplan.
            // =====================================================
            {
                int angepasst = 0;
                for (int b = 0; b < B; b++)
                {
                    var fixSlotsB = Enumerable.Range(0, S)
                        .Where(s => slots[s].FixUNrn.Contains(blocks[b].UNr)).ToList();
                    if (fixSlotsB.Count == 0) continue;

                    var startSlotsB = Enumerable.Range(0, S)
                        .Where(s => ausgangsCompound.ContainsKey(b * S + s)).ToList();
                    var fehlend = fixSlotsB.Where(s => !startSlotsB.Contains(s)).ToList();
                    if (fehlend.Count == 0) continue;

                    int zielWst = Math.Max(blocks[b].Wst, fixSlotsB.Count);
                    foreach (var sFix in fehlend)
                    {
                        ausgangsCompound[b * S + sFix] = sFix;
                        startSlotsB.Add(sFix);

                        string von = "";
                        if (startSlotsB.Count > zielWst)
                        {
                            var kandidaten = startSlotsB.Where(s => !fixSlotsB.Contains(s)).ToList();
                            if (kandidaten.Count > 0)
                            {
                                int weg = kandidaten
                                    .OrderBy(s => slots[s].WTag == slots[sFix].WTag ? 0 : 1)
                                    .ThenBy(s => Math.Abs(s - sFix))
                                    .First();
                                ausgangsCompound.Remove(b * S + weg);
                                startSlotsB.Remove(weg);
                                von = $"{slots[weg].WTag} Std.{slots[weg].Stunde} → ";
                            }
                        }
                        angepasst++;
                        log?.Invoke($"  Startplan angepasst: UNr {blocks[b].UNr} {von}" +
                                    $"{slots[sFix].WTag} Std.{slots[sFix].Stunde} (fixiert)" +
                                    (von.Length == 0 ? " – fehlte im Startplan" : ""));
                    }
                }
                if (angepasst > 0)
                    log?.Invoke($"Stabilitätsmodus: Startplan an {angepasst} Fixierung(en) angepasst " +
                                "(nur intern für diesen Lauf; die gespeicherte Lösung bleibt unverändert).");
            }

            log?.Invoke($"Stabilitätsmodus: {ausgangsCompound.Count} belegte Ausgangsslots als Referenz, " +
                        $"Gewicht {stabilitaetsGewicht}.");
            Hohlstunden.MeldeVorgabe(log, blocks, lehrerStammdaten);
            if (VberErsteStundeGilt(blocks, slots))
                new VberErsteStunde(blocks, slots).MeldeVorgabe(log, verbotMinus2Lehrer);
            NuHoAnalyse.MeldeVorgabe(log, blocks, slots, lehrerStammdaten, nuHoSollwert, strafeNuHo,
                fixRelaxBeiFixInfeasible);
            MeldeBereitschaft(blocks, slots, verbotMinus2Lehrer, fixRelaxAktiv, teilplanModus, log);

            // Unterrichte mit unverplanten Stunden im (angepassten) Startplan,
            // z. B. aus einem Teilplan oder neu in der UV. Ohne Teilplan müssen
            // sie alle verplant werden; für Hinweise, falls der Lauf scheitert.
            var unverplantUNr = new HashSet<int>();
            {
                var stundenJeBlock = new int[B];
                foreach (var startKey in ausgangsCompound.Keys)
                    stundenJeBlock[startKey / S]++;
                for (int b = 0; b < B; b++)
                    if (stundenJeBlock[b] < blocks[b].Wst) unverplantUNr.Add(blocks[b].UNr);
            }

            if (teilplanModus && teilplanFixierteBehalten)
                log?.Invoke("Stabilitätsmodus mit TEILPLAN: „Fixierte Unterrichte nie weglassen“ – alle fixierten " +
                            "Unterrichte müssen verplant werden.");
            if (teilplanModus)
                log?.Invoke("Stabilitätsmodus mit TEILPLAN: nicht fehlerfrei verplanbare Unterrichte werden " +
                            "fallengelassen (Lösungen NKT_…, offene Stunden im Plan-Editor). " +
                            (teilplanGapWst > 0
                                ? $"Phase-A-Gap K = {teilplanGapWst} Std."
                                : "Phase-A-Gap K = 0 (exakt).") +
                            (unverplantUNr.Count > 0
                                ? $" Im Ausgangsplan sind {unverplantUNr.Count} Unterricht(e) nicht vollständig verplant."
                                : ""));
            else if (unverplantUNr.Count > 0)
                log?.Invoke($"Stabilitätsmodus: Im Ausgangsplan sind {unverplantUNr.Count} Unterricht(e) nicht " +
                            "vollständig verplant – ohne Teilplan müssen alle verplant werden.");

            // Rückfrage vor der Ursachensuche höchstens EINMAL stellen (jeder
            // Nah-Klon nutzt dasselbe Modell und käme zum selben Ergebnis).
            bool? diagnoseErlaubt = null;
            Func<bool> diagnoseGate = darfDiagnose == null ? null : () =>
            {
                if (diagnoseErlaubt == null)
                    diagnoseErlaubt = darfDiagnose(UrsachensucheHöchstdauer(
                        slots, zeitlimitSekunden, lehrerStammdaten,
                        extraFreieTage, lehrerFreiTageMinus2, lehrerFreiTageMinus3,
                        extraFreieStunden, lehrerFreieStundenMinus2, lehrerFreieStundenMinus3,
                        lehrerSpätFrühMinus3, verbotMinus2Lehrer));
                return diagnoseErlaubt.Value;
            };

            // =====================================================
            // VORABPRÜFUNG: Ist der Startplan im Solver-Modell zulässig?
            // Gleiches Modell wie die Nah-Klone unten (inkl. Fix-Relax). Ist er
            // es nicht, werden die blockierenden Stunden und Regeln ins Log und
            // ins Sheet "ChkStart" geschrieben. Der Solverlauf startet danach
            // trotzdem (Fehler hier dürfen ihn nie verhindern).
            // =====================================================
            try
            {
                var prüfErg = new StartplanPruefErgebnis();
                PlanenIntern(
                    excelPfad, blocks, slots, fachraumLimit, extraFreieTage,
                    log, maxLösungen: 1, tauschKey: null,
                    bewiesenInfeasible: out _,
                    zeitlimitSekunden: zeitlimitSekunden,
                    nichtFreieTage: nichtFreieTage,
                    gewichtFrüh: gewichtFrüh, gewichtSpät: gewichtSpät,
                    gewichtPäd: gewichtPäd, gewichtFrei: gewichtFrei,
                    strafeHohl: strafeHohl, strafeDoppelHohl: strafeDoppelHohl,
                    strafeDreifachHohl: strafeDreifachHohl, strafeStdFolge: strafeStdFolge,
                    strafeEinzel: strafeEinzel, strafeSpäteLk: strafeSpäteLk, grenzeSpäteLk: grenzeSpäteLk,
                    lehrerStammdaten: lehrerStammdaten,
                    grossePausen: grossePausen,
                    verbotSpäteDoppel: verbotSpäteDoppel,
                    hauptfachSpätAnteilProzent: hauptfachSpätAnteilProzent,
                    strafeHauptfachSpät: strafeHauptfachSpät,
                    verbotMinus2Lehrer: verbotMinus2Lehrer,
                    strafeMinus2Lehrer: strafeMinus2Lehrer,
                    lehrerFreiTageMinus2: lehrerFreiTageMinus2,
                    lehrerFreiTageMinus3: lehrerFreiTageMinus3,
                    extraFreieStunden: extraFreieStunden,
                    freieStundenBereich: freieStundenBereich,
                    lehrerFreieStundenMinus2: lehrerFreieStundenMinus2,
                    lehrerFreieStundenMinus3: lehrerFreieStundenMinus3,
                    doppelSelberTagFaecher: doppelSelberTagFaecher,
                    strafeDoppelSelberTag: strafeDoppelSelberTag,
                    spätGrenzeFolgetag: spätGrenzeFolgetag,
                    frühGrenzeFolgetag: frühGrenzeFolgetag,
                    strafeSpätFrüh: strafeSpätFrüh,
                    schwelleStdTagVortag: schwelleStdTagVortag,
                    lehrerSpätFrühMinus2: lehrerSpätFrühMinus2,
                    lehrerSpätFrühMinus3: lehrerSpätFrühMinus3,
                    ausgangsplan: ausgangsCompound,
                    stabilitaetsGewicht: 0,
                    reporter: reporter, abbruch: abbruch,
                    fixRelax: fixRelaxAktiv,
                    startplanPrüfung: prüfErg);

                // Startplan als Belegung [B,S] für die Regelprüfung (Regelnamen).
                var startBelegung = new int[B, S];
                foreach (var key in ausgangsCompound.Keys)
                    startBelegung[key / S, key % S] = 1;
                var regelVerstöße = PlanValidator.Prüfe(
                    startBelegung, blocks, slots, grossePausen,
                    meldeLeherMinus2: false,
                    extraFreieTage: extraFreieTage,
                    lehrerFreiTageMinus2: lehrerFreiTageMinus2,
                    lehrerFreiTageMinus3: lehrerFreiTageMinus3,
                    fachraumLimit: fachraumLimit,
                    verbotMinus2Lehrer: verbotMinus2Lehrer,
                    extraFreieStunden: extraFreieStunden,
                    freieStundenBereich: freieStundenBereich,
                    lehrerFreieStundenMinus2: lehrerFreieStundenMinus2,
                    lehrerFreieStundenMinus3: lehrerFreieStundenMinus3,
                    lehrerStammdaten: lehrerStammdaten,
                    gruppen: klassenGruppen,
                    verbotSpäteDoppel: verbotSpäteDoppel);

                BerichteStartplanPrüfung(excelPfad, blocks, slots, prüfErg, regelVerstöße, fixRelaxAktiv, log,
                    startBelegung: startBelegung,
                    fachraumLimit: fachraumLimit,
                    verbotMinus2Lehrer: verbotMinus2Lehrer,
                    lehrerStammdaten: lehrerStammdaten,
                    klassenGruppen: klassenGruppen);
            }
            catch (Exception ex)
            {
                log?.Invoke($"Vorabprüfung des Startplans fehlgeschlagen: {ex.Message}");
            }

            var ergebnisse = new List<(int quality, int badUnits, int[,] belegung, string label, List<UnterrichtsBlock> blocks)>();

            // NK = Nah-Klon, NKT = Nah-Klon mit Teilplan (eigene Labels, damit
            // ein Teilplan-Lauf keine vollständigen NK-Lösungen überschreibt).
            string labelPrefix = teilplanModus ? "NKT" : "NK";
            bool nachweislichUnlösbar = false;

            for (int i = 0; i < anzahlLoesungen; i++)
            {
                if (abbruch.IsCancellationRequested) break;
                if (reporter != null)
                {
                    reporter.Teillauf = $"Lösung {i + 1} von {anzahlLoesungen}";
                    reporter.SetzePhase($"{reporter.Teillauf} – Modell wird aufgebaut …");
                }

                TeilplanUrsache? teilInfo = teilplanModus ? new TeilplanUrsache() : null;
                var intern = PlanenIntern(
                    excelPfad, blocks, slots, fachraumLimit, extraFreieTage,
                    log, maxLösungen: 1, tauschKey: null,
                    bewiesenInfeasible: out bool unlösbarDieserLauf,
                    zeitlimitSekunden: zeitlimitSekunden,
                    nichtFreieTage: nichtFreieTage,
                    randomSeed: i + 1,
                    gewichtFrüh: gewichtFrüh, gewichtSpät: gewichtSpät,
                    gewichtPäd: gewichtPäd, gewichtFrei: gewichtFrei,
                    strafeHohl: strafeHohl, strafeDoppelHohl: strafeDoppelHohl,
                    strafeDreifachHohl: strafeDreifachHohl, strafeStdFolge: strafeStdFolge,
                    strafeEinzel: strafeEinzel, strafeSpäteLk: strafeSpäteLk, grenzeSpäteLk: grenzeSpäteLk,
                    lehrerStammdaten: lehrerStammdaten,
                    grossePausen: grossePausen,
                    verbotSpäteDoppel: verbotSpäteDoppel,
                    hauptfachSpätAnteilProzent: hauptfachSpätAnteilProzent,
                    strafeHauptfachSpät: strafeHauptfachSpät,
                    verbotMinus2Lehrer: verbotMinus2Lehrer,
                    strafeMinus2Lehrer: strafeMinus2Lehrer,
                    lehrerFreiTageMinus2: lehrerFreiTageMinus2,
                    lehrerFreiTageMinus3: lehrerFreiTageMinus3,
                    extraFreieStunden: extraFreieStunden,
                    freieStundenBereich: freieStundenBereich,
                    lehrerFreieStundenMinus2: lehrerFreieStundenMinus2,
                    lehrerFreieStundenMinus3: lehrerFreieStundenMinus3,
                    doppelSelberTagFaecher: doppelSelberTagFaecher,
                    strafeDoppelSelberTag: strafeDoppelSelberTag,
                    spätGrenzeFolgetag: spätGrenzeFolgetag,
                    frühGrenzeFolgetag: frühGrenzeFolgetag,
                    strafeSpätFrüh: strafeSpätFrüh,
                    nuHoSollwert: nuHoSollwert, strafeNuHo: strafeNuHo,
                    schwelleStdTagVortag: schwelleStdTagVortag,
                    lehrerSpätFrühMinus2: lehrerSpätFrühMinus2,
                    lehrerSpätFrühMinus3: lehrerSpätFrühMinus3,
                    ausgangsplan: ausgangsCompound,
                    stabilitaetsGewicht: stabilitaetsGewicht,
                    reporter: reporter, abbruch: abbruch,
                    fixRelax: fixRelaxAktiv,
                    darfDiagnose: diagnoseGate,
                    teilplanModus: teilplanModus,
                    teilplanGapWst: teilplanGapWst,
                    fixierteBehalten: teilplanModus && teilplanFixierteBehalten,
                    teilplanErgebnis: teilInfo);
                if (teilInfo != null && teilInfo.FixierteUnvereinbar) TeilplanFixierteUnvereinbar = true;

                foreach (var sol in intern)
                {
                    string label = $"{labelPrefix}_{i + 1}";
                    ergebnisse.Add((sol.quality, sol.badUnits, sol.belegung, label, blocks));
                    log?.Invoke($"  [{label}] Qualität: {sol.quality}, BadUnits: {sol.badUnits}");
                    reporter?.MeldeGefundeneLösung(label, sol.quality, sol.badUnits);
                }

                // Nachweislich unlösbar: Die weiteren Nah-Klone rechnen dasselbe
                // Modell (nur anderer Zufallsstart) – sie wären ebenso unlösbar
                // und würden die Ursachensuche nur wiederholen.
                if (intern.Count == 0 && unlösbarDieserLauf)
                {
                    nachweislichUnlösbar = true;
                    if (i + 1 < anzahlLoesungen)
                        log?.Invoke("Stabilitätsmodus: Modell nachweislich unlösbar – weitere Nah-Klone werden nicht gerechnet.");
                    break;
                }
            }

            // Fix-Relax: geduldete Verstöße der ersten Lösung auflisten
            // (gleiche Ausgabe wie in Planen()).
            if (fixRelaxAktiv && ergebnisse.Count > 0)
                MeldeGeduldeteVerstöße(ergebnisse[0].label, ergebnisse[0].belegung, blocks, slots,
                    log ?? (_ => { }),
                    grossePausen, fachraumLimit, lehrerStammdaten, verbotMinus2Lehrer,
                    extraFreieTage, lehrerFreiTageMinus2, lehrerFreiTageMinus3,
                    extraFreieStunden, freieStundenBereich,
                    lehrerFreieStundenMinus2, lehrerFreieStundenMinus3, klassenGruppen);

            if (abbruch.IsCancellationRequested)
                log?.Invoke(ergebnisse.Count > 0
                    ? $"Lauf abgebrochen – {ergebnisse.Count} Lösung(en) bis dahin gefunden."
                    : "Lauf abgebrochen – bis dahin kein Plan gefunden.");

            if (ergebnisse.Count == 0)
            {
                // „Bewiesen unlösbar“ bleibt auch dann richtig, wenn erst die
                // Ursachensuche abgebrochen wurde.
                if (abbruch.IsCancellationRequested && !nachweislichUnlösbar)
                    debug = "Der Lauf wurde abgebrochen, bevor ein Plan gefunden war.";
                else if (teilplanModus)
                    debug = TeilplanFixierteUnvereinbar ? TeilplanFixierteUnvereinbarText
                          : nachweislichUnlösbar ? TeilplanUnlösbarText
                          : TeilplanZeitlimitText(zeitlimitSekunden);
                else if (nachweislichUnlösbar && unverplantUNr.Count > 0)
                    debug = "Mit den aktuellen Vorgaben unlösbar – ein höheres Zeitlimit hilft hier nicht.\n\n" +
                            $"Der Ausgangsplan enthält {unverplantUNr.Count} Unterricht(e) mit unverplanten Stunden " +
                            "(z. B. aus einem Teilplan), die ohne Teilplan alle verplant werden müssen. " +
                            "Mit „Teilplan zulassen“ bleiben nicht verplanbare Unterrichte offen, statt dass der Lauf scheitert.\n\n" +
                            "Details: Log und Sheet 'ChkStart'.";
                else if (nachweislichUnlösbar)
                    debug = "Mit den aktuellen Vorgaben unlösbar – ein höheres Zeitlimit hilft hier nicht.\n\n" +
                            "Mit „Teilplan zulassen“ bleiben nicht verplanbare Unterrichte offen, statt dass der Lauf scheitert.\n\n" +
                            "Details: Log und Sheet 'ChkStart'.";
                else
                    debug = "Kein Ergebnis gefunden. Zeitlimit erhöhen oder Stabilitätsgewicht senken.";
            }

            _laufAbbruch = System.Threading.CancellationToken.None;
            return ergebnisse;
        }

        // =====================================================
        // MÖGLICHE HÖCHSTDAUER DER URSACHENSUCHE (575), in Sekunden
        // Für die Rückfrage von Button 15. Rechnet mit denselben Zeitlimits wie die
        // Suche selbst (Ende von PlanenIntern, MacheSequenzielleDiagnose), als liefe
        // jeder Test bis zu seinem Limit:
        //   - Test ohne Lehrer-Sperren; danach ENTWEDER Lehrkräfte mit Sperren
        //     eingrenzen (aufbauen und verkleinern) ODER die Stufen-Diagnose
        //   - Stufen-Diagnose: alle Stufen, einmal Einzeltests (die längste Reihe,
        //     denn nur eine Stufe kippt), alle Auslass-Tests
        // Nicht enthalten: Modellaufbau und Zeit, die der Nutzer bei „Mehr
        // Laufzeit?“ dazugibt.
        // =====================================================
        private static int UrsachensucheHöchstdauer(
            List<ZeitSlot> slots,
            int zeitlimitSekunden,
            Dictionary<string, LehrerStammdaten>? lehrerStammdaten,
            Dictionary<string, int>? extraFreieTage,
            HashSet<string>? lehrerFreiTageMinus2,
            HashSet<string>? lehrerFreiTageMinus3,
            Dictionary<string, int>? extraFreieStunden,
            HashSet<string>? lehrerFreieStundenMinus2,
            HashSet<string>? lehrerFreieStundenMinus3,
            HashSet<string>? lehrerSpätFrühMinus3,
            bool verbotMinus2Lehrer)
        {
            const int frühereStufen = 8;    // Basis bis harte freie Tage, je tStufe
            const int spätereStufen = 6;    // StD, Bad units, Band, Spät-Früh, Vber 1. Stunde, Bereitschaften, je tVoll
            const int auslassTests = 16;    // so viele kennt MacheSequenzielleDiagnose höchstens
            const int kombinationssuche = 160; // Doppelstunden-Gruppen: höchstens 32 Tests zu 5 s

            int tStufe = Math.Clamp(zeitlimitSekunden / 4, 5, 60);
            int tVoll = tStufe * 2;

            int Harte(Dictionary<string, int>? vorgaben, HashSet<string>? minus3, HashSet<string>? minus2) =>
                vorgaben == null ? 0 : vorgaben.Keys.Count(l =>
                    (minus3 != null && minus3.Contains(l)) ||
                    (verbotMinus2Lehrer && minus2 != null && minus2.Contains(l)));

            int mitStd = lehrerStammdaten?.Values.Count(v => v != null && v.HatHarteRegel) ?? 0;
            int mitBadUnits = lehrerStammdaten?.Values.Count(v => v != null && v.VerbotBadUnits) ?? 0;
            int mitFreienTagen = Harte(extraFreieTage, lehrerFreiTageMinus3, lehrerFreiTageMinus2);
            int mitBand = Harte(extraFreieStunden, lehrerFreieStundenMinus3, lehrerFreieStundenMinus2);
            int mitSpätFrüh = lehrerSpätFrühMinus3?.Count ?? 0;

            int einzeltests = Math.Max(
                Math.Max(mitFreienTagen * tStufe, kombinationssuche),
                Math.Max(Math.Max(mitStd, mitBadUnits), Math.Max(mitBand, mitSpätFrüh)) * tVoll);
            int stufenDiagnose = frühereStufen * tStufe + (spätereStufen + auslassTests) * tVoll + einzeltests;

            int mitSperren = slots.SelectMany(s => s.LehrerWunsch)
                .Where(w => w.Value == -3).Select(w => w.Key).Distinct().Count();
            return mitSperren == 0
                ? stufenDiagnose
                : tVoll + Math.Max(stufenDiagnose, 2 * mitSperren * Math.Min(tStufe, 15));
        }

        // =====================================================
        // LÖSUNG VERBESSERN MIT LNS (Button 14, LNS-2/3)
        // Baut dasselbe Modell wie Button 10 – alle harten Regeln, volle
        // Zielfunktion, ohne Kappungen des schnellen Solvers – und lässt 'lauf'
        // darin suchen. Ergebnis und Hinderungsgrund stehen danach in 'lauf'.
        // slots: für „Fix UNrn nicht respektieren“ ohne Fixierungen übergeben.
        // =====================================================
        internal static void VerbessereMitLns(
            LnsLauf lauf,
            List<UnterrichtsBlock> blocks,
            List<ZeitSlot> slots,
            StundenplanInput input,
            bool fixRelax,
            Action<string> log)
        {
            // Statischen Laufzustand setzen wie im Stabilitätsmodus: eigene
            // Klassengruppen, kein schneller Solver, kein altes Abbruch-Token.
            _klassenGruppen = input.KlassenGruppen ?? KlassenGruppen.Leer;
            _bereitschaftAus = false;
            _schnell = null;
            _schnellCapsAus = false;
            _laufAbbruch = System.Threading.CancellationToken.None;

            PlanenIntern(
                input.ExcelPfad, blocks, slots, input.Fachraeume, input.ExtraFreieTage,
                log, maxLösungen: 1, tauschKey: null,
                bewiesenInfeasible: out _,
                nichtFreieTage: input.NichtFreieTage,
                gewichtFrüh: input.GewichtFrüheDoppel, gewichtSpät: input.GewichtSpäteDoppel,
                gewichtPäd: input.GewichtSpätePädEinheiten, gewichtFrei: input.GewichtFreieTage,
                strafeHohl: input.StrafeHohlstunde, strafeDoppelHohl: input.StrafeDoppelHohlstunde,
                strafeDreifachHohl: input.StrafeDreifachHohlstunde, strafeStdFolge: input.StrafeStdFolge,
                strafeEinzel: input.StrafeEinzelstunde,
                strafeSpäteLk: input.StrafeSpäteLkStunden, grenzeSpäteLk: input.GrenzeSpäteLk,
                lehrerStammdaten: input.LehrerStammdaten,
                grossePausen: input.GrossePausen,
                verbotSpäteDoppel: input.VerbotSpäteDoppel,
                hauptfachSpätAnteilProzent: input.HauptfachSpätAnteilProzent,
                strafeHauptfachSpät: input.StrafeHauptfachSpät,
                verbotMinus2Lehrer: input.VerbotMinus2Verletzungen,
                strafeMinus2Lehrer: input.StrafeMinus2Verletzungen,
                lehrerFreiTageMinus2: input.LehrerFreiTageMinus2,
                lehrerFreiTageMinus3: input.LehrerFreiTageMinus3,
                extraFreieStunden: input.ExtraFreieStunden,
                freieStundenBereich: input.FreieStundenBereich,
                lehrerFreieStundenMinus2: input.LehrerFreieStundenMinus2,
                lehrerFreieStundenMinus3: input.LehrerFreieStundenMinus3,
                doppelSelberTagFaecher: input.DoppelSelberTagFaecher,
                strafeDoppelSelberTag: input.StrafeDoppelSelberTag,
                spätGrenzeFolgetag: input.SpätGrenzeFolgetag,
                frühGrenzeFolgetag: input.FrühGrenzeFolgetag,
                strafeSpätFrüh: input.StrafeSpätFrüh,
                nuHoSollwert: input.NuHoSollwertProZeitslot, strafeNuHo: input.StrafeZuWenigNuHo,
                schwelleStdTagVortag: input.SchwelleStdTagVortag,
                lehrerSpätFrühMinus2: input.LehrerSpätFrühMinus2,
                lehrerSpätFrühMinus3: input.LehrerSpätFrühMinus3,
                fixRelax: fixRelax,
                lnsLauf: lauf);
        }
    }
}