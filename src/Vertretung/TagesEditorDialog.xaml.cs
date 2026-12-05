#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Stundenplan_V2.Vertretung
{
    /// <summary>
    /// Vertretungseditor (Konzept §15). Zeigt – wie der Plan-Editor – für
    /// Lehrkraft und Klasse die GANZE WOCHE (Tage × Stunden) nebeneinander,
    /// farbcodiert aus <see cref="TagesplanBerechnung"/>. Optional 2 Wochen.
    ///
    /// Bearbeiten: Klick auf eine Stunde öffnet ein Menü (Entfall / Vertretung /
    /// Betreuung / EVA / Verlegung hierher / Zurücksetzen). Eine Klassenstunde
    /// lässt sich per Drag&amp;Drop auf eine freie Stunde ziehen (Verlegung – über
    /// die ganze sichtbare Spanne, also auch über zwei Wochen). Die Plandatei
    /// wird nie verändert; gebucht wird in die Vertretungsdatei.
    /// </summary>
    public partial class TagesEditorDialog : Window, IVertretungsFenster
    {
        /// <summary>Partnerfenster („Vertretung erfassen") für Auswahl-/Daten-Kopplung.</summary>
        public IVertretungsFenster? Partner { get; set; }

        private readonly string _planPfad;
        private readonly Action<string>? _log;
        private readonly string _ordner;

        private string _vertretungsPfad = "";
        private VertretungsDaten _daten = new();
        private PlanDaten? _plan;
        private bool _bereit = false;
        private bool _laedt = false;
        private bool _syncLaeuft = false;
        private bool _dragGemacht = false;

        // Live-Feedback beim Ziehen (wie im Planeditor): die aktuell markierte
        // Zielzelle mit erzwungenem ToolTip; rot = harter Konflikt, orange =
        // weiche Warnung (Regel-Verstoß, aber erlaubt).
        private Border? _dragMarkZelle;
        private string? _letzterDragKey;              // drosselt die Neuberechnung je Zielfeld
        private DragDropEffects _letzterDragEffects = DragDropEffects.None;
        private static readonly SolidColorBrush WeicheWarnungBrush =
            new SolidColorBrush(Color.FromRgb(0xE0, 0xB0, 0x00));

        private enum VerlegStufe { Keiner, Weich, Hart, Unmoeglich }

        // Angezeigte Tage (1 oder 2 Wochen) + Tagesplan-Cache pro Datum.
        private List<DateTime> _tage = new();
        private readonly Dictionary<DateTime, Tagesplan> _tpCache = new();
        private int _maxStunde = 1;

        // Rasterbreite/-höhe einer Zelle (Wochen-Grid etwas kompakter).
        private const double SpaltenBreite = 128;
        private const double ZeilenHoehe = 52;
        private const int MaxVorschlaegeImMenu = 15;

        /// <summary>Nutzlast einer Verlegungs-Drag-Operation.</summary>
        private class VerlegDrag
        {
            public TagesZelle Quelle { get; set; } = new();
            public DateTime QuellDatum { get; set; }
            public string Klasse { get; set; } = "";
        }

        /// <summary>Kandidat für den tagesübergreifenden Verlegungs-Picker.</summary>
        private class PickKandidat
        {
            public string WTag { get; set; } = "";
            public int Stunde { get; set; }
            public string Fach { get; set; } = "";
            public string Lehrer { get; set; } = "";
            public int UNr { get; set; }
            public List<string> Klassen { get; set; } = new();
            public string Anzeige => $"{WTag}  Std {Stunde}  {Fach}  ({Lehrer})";
        }

        public TagesEditorDialog(string planPfad, Action<string>? log = null)
        {
            InitializeComponent();
            _planPfad = planPfad ?? "";
            _log = log;
            _ordner = string.IsNullOrWhiteSpace(_planPfad)
                ? Directory.GetCurrentDirectory()
                : (Path.GetDirectoryName(_planPfad) ?? Directory.GetCurrentDirectory());

            // V4b (288): Gründe der Leiste wie bisher (Lehrkraft fehlt); „Klasse/Kurs fehlt“ hat eigene Gründe im Menü.
            CbGrund.ItemsSource = Zaehlung.LehrerGruende;
            CbGrund.SelectedItem = VertretungsGrund.Krankheit;

            // PB-2 (302): „veröffentlicht nach: …“ – beim Aktivieren neu, falls ein anderes Fenster die Verbindung umgestellt hat.
            ZeigeZiel();
            Activated += (_, __) => ZeigeZiel();

            LadeDaten();
        }

        private void ZeigeZiel() => OnlineSync.ZeigeZiel(TxtZiel, _ordner);

        // =====================================================
        //  Laden
        // =====================================================

        private void LadeDaten()
        {
            // P5b-2 (F1): Arbeitsjahr laut Kalender (Merkdatei), sonst die jüngste Vertretung_*.xlsx
            _vertretungsPfad = VertretungsStore.ArbeitsDatei(_ordner) ?? "";

            if (_vertretungsPfad.Length == 0)
            {
                MessageBox.Show("Keine Vertretungsdatei gefunden. Bitte zuerst über Button 22 " +
                    "einen Schuljahreskalender anlegen und speichern.",
                    "Vertretungseditor", MessageBoxButton.OK, MessageBoxImage.Information);
                TxtInfo.Text = "Keine Vertretungsdatei.";
                return;
            }

            try { _daten = VertretungsStore.Laden(_vertretungsPfad); }
            catch (Exception ex)
            {
                MessageBox.Show("Vertretungsdatei konnte nicht gelesen werden:\n\n" + ex.Message,
                    "Vertretungseditor", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (_daten.Kalender.Start == default || _daten.Kalender.Ende == default)
            {
                MessageBox.Show("Im Schuljahreskalender fehlen erster/letzter Schultag (Button 22).",
                    "Vertretungseditor", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try { _plan = PlanLeser.Lies(_planPfad); }
            catch (Exception ex)
            {
                MessageBox.Show("Plan konnte nicht gelesen werden:\n\n" + ex.Message,
                    "Vertretungseditor", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _maxStunde = _plan.Belegung.Count > 0 ? _plan.Belegung.Keys.Max(k => k.Stunde) : 1;
            LadeRaeume();   // R3-D: Raumplan + Raumverzeichnis der Plan-Spalte

            _laedt = true;
            CbPlan.ItemsSource = _plan.PlanSpalten;
            CbPlan.SelectedItem = _plan.GewaehltePlanSpalte;

            CbLehrer.ItemsSource = _plan.AlleLehrer
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            CbKlasse.ItemsSource = _plan.Unterrichte.Values.SelectMany(t => t).SelectMany(t => t.Klassen)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            if (CbLehrer.Items.Count > 0) CbLehrer.SelectedIndex = 0;
            if (CbKlasse.Items.Count > 0) CbKlasse.SelectedIndex = 0;

            DateTime heute = DateTime.Today;
            DpTag.SelectedDate = (heute >= _daten.Kalender.Start.Date && heute <= _daten.Kalender.Ende.Date)
                ? heute : _daten.Kalender.Start.Date;

            _bereit = true;
            _laedt = false;
            Title = $"Vertretungseditor – {_daten.Schuljahr}";
            Zeichne();
        }

        // =====================================================
        //  Navigation / Auswahl
        // =====================================================

        private void BtnWocheZurueck_Click(object sender, RoutedEventArgs e) => VerschiebeTag(-7);
        private void BtnWocheVor_Click(object sender, RoutedEventArgs e) => VerschiebeTag(+7);

        private void VerschiebeTag(int tage)
        {
            if (DpTag.SelectedDate == null) return;
            DpTag.SelectedDate = DpTag.SelectedDate.Value.AddDays(tage);
        }

        private void BtnLehrerZurueck_Click(object sender, RoutedEventArgs e) => BlaettereCombo(CbLehrer, -1);
        private void BtnLehrerVor_Click(object sender, RoutedEventArgs e) => BlaettereCombo(CbLehrer, +1);
        private void BtnKlasseZurueck_Click(object sender, RoutedEventArgs e) => BlaettereCombo(CbKlasse, -1);
        private void BtnKlasseVor_Click(object sender, RoutedEventArgs e) => BlaettereCombo(CbKlasse, +1);

        private static void BlaettereCombo(ComboBox cb, int richtung)
        {
            int n = cb.Items.Count;
            if (n == 0) return;
            int idx = cb.SelectedIndex;
            if (idx < 0) idx = richtung > 0 ? -1 : 0;
            cb.SelectedIndex = ((idx + richtung) % n + n) % n;
        }

        private void DpTag_Changed(object sender, SelectionChangedEventArgs e)
        {
            ZeigeTagAmOnlineKnopf();   // auch beim Laden und bei Kopplung mit „Vertretung erfassen“
            if (_laedt || _syncLaeuft) return;
            Zeichne(); MeldeAuswahl();
        }

        /// <summary>
        /// R3-D-Nachtrag (Nutzer 15.11.2026): Der Knopf nennt den Tag, den er veröffentlicht – den Tag im Feld
        /// „Woche um“, z. B. „Online veröffentlichen (Di 24.11.)“. Vorher wurde leicht ein anderer Tag der Woche
        /// veröffentlicht als der gerade bearbeitete.
        /// </summary>
        private void ZeigeTagAmOnlineKnopf()
        {
            if (DpTag.SelectedDate is DateTime d)
            {
                BtnOnlinePush.Content = $"Online veröffentlichen ({UntisText.Tag(d)} {d:dd.MM.})";
                BtnOnlinePush.ToolTip = $"Nur den {d:dd.MM.yyyy} (Feld „Woche um“) in der App veröffentlichen – " +
                                        "für mehrere Tage „Zeitraum veröffentlichen…“";
            }
            else
            {
                BtnOnlinePush.Content = "Online veröffentlichen";
                BtnOnlinePush.ToolTip = "Den Tag im Feld „Woche um“ in der App veröffentlichen";
            }
        }
        private void Auswahl_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_laedt || _syncLaeuft) return;
            Zeichne();
            if (ReferenceEquals(sender, CbLehrer)) MeldeAuswahl(nurLehrer: true);
            else if (ReferenceEquals(sender, CbKlasse)) MeldeAuswahl(nurKlasse: true);
            else MeldeAuswahl();
        }
        private void ZweiWochen_Changed(object sender, RoutedEventArgs e) { if (!_laedt) Zeichne(); }

        private void BtnAktualisieren_Click(object sender, RoutedEventArgs e)
        {
            if (_plan != null && CbPlan.SelectedItem is string sp &&
                !string.Equals(sp, _plan.GewaehltePlanSpalte, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    _plan = PlanLeser.Lies(_planPfad, sp);
                    _maxStunde = _plan.Belegung.Count > 0 ? _plan.Belegung.Keys.Max(k => k.Stunde) : 1;
                }
                catch { /* alten Plan behalten */ }
            }
            // R3-D: Räume immer neu lesen (z. B. nach Knopf 25 „Speichern“).
            LadeRaeume();
            Zeichne();
        }

        private void BtnSchliessen_Click(object sender, RoutedEventArgs e) => Close();

        // =====================================================
        //  Online veröffentlichen (M4 – Push an die VertretungApi)
        // =====================================================

        private async void BtnOnlinePush_Click(object sender, RoutedEventArgs e)
        {
            if (!_bereit || _plan == null || DpTag.SelectedDate == null)
            { SetzeInfo("Kein Tag gewählt."); return; }

            // PB-2 (302): aktive Verbindung (Umzug des Schlüssels, „Server verbinden…“, Prüfung der Adresse);
            // EB-2 (403): dazu die kurze Prüfung der Betriebsart (Rückfrage beim Wechsel zum Echtbetrieb).
            var einst = await OnlineSync.VerbindungAsync(this, _ordner);
            ZeigeZiel();
            if (einst == null) return;
            if (DpTag.SelectedDate == null) return;

            DateTime tag = DpTag.SelectedDate.Value.Date;
            var tp = Tagesplan(tag);
            if (!tp.IstSchultag) { SetzeInfo($"{tag:dd.MM.} ist kein Schultag."); return; }

            int anz = tp.Zellen.Count(z => z.IstGeaendert);

            // P3 (Kleinigkeit c, Entscheidung 199): Passt der geladene Plan zum Grundplan, der in der App an diesem Tag gilt?
            bool planOk;
            BtnOnlinePush.IsEnabled = false;
            SetzeInfo("Prüfe den Grundplan in der App …");
            try
            {
                planOk = await GrundplanAbgleich.FragenAsync(this, einst, _daten.Schuljahr ?? "", _plan?.GewaehltePlanSpalte ?? "",
                    CbPlan.SelectedItem as string, tag, tag, "Online veröffentlichen");
            }
            finally { BtnOnlinePush.IsEnabled = true; }
            if (!planOk)
            {
                SetzeInfo("Nicht veröffentlicht (der Plan passt nicht zum Grundplan in der App).");
                return;
            }
            SetzeInfo("");

            // U-1b (Entscheidung 120): Kommen die Vertretungen aus Untis, ersetzt dieser Tag die Untis-Vertretungen.
            if (einst.QuelleIstUntis)
            {
                string? stand = UntisImportProtokoll.TagText(_ordner, tag);
                string frage =
                    "Unter „Server verbinden…“ ist „Untis“ als Quelle der Vertretungen eingestellt.\n\n" +
                    (stand != null ? stand + "\n\n" : "") +
                    $"„Online veröffentlichen“ ersetzt den {tag:dd.MM.yyyy} in der App durch die Buchungen des " +
                    $"Vertretungsmoduls ({anz} Änderung(en)) – die Untis-Vertretungen dieses Tages verschwinden dort.\n\n" +
                    "Trotzdem veröffentlichen?";
                if (MessageBox.Show(this, frage, "Online veröffentlichen", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                        MessageBoxResult.No) != MessageBoxResult.Yes)
                {
                    SetzeInfo("Nicht veröffentlicht (Quelle: Untis).");
                    return;
                }
            }

            var sync = new OnlineSync { BaseUrl = einst.BaseUrl, ApiKey = einst.ApiKey };

            try
            {
                BtnOnlinePush.IsEnabled = false;
                SetzeInfo($"Veröffentliche {tag:dd.MM.yyyy} ({anz} Änderung(en)) …");
                await sync.PushTagAsync(_daten.Schuljahr, tag, tp);
                SetzeInfo($"Online veröffentlicht: {tag:dd.MM.yyyy}, {anz} Änderung(en).");
                _log?.Invoke($"Online: {tag:dd.MM.yyyy} veröffentlicht ({anz} Änderungen) → {OnlineSync.ZielKurz(einst)}.");   // EB-2 (405)
            }
            catch (Exception ex)
            {
                MessageBox.Show("Veröffentlichen fehlgeschlagen:\n\n" + OnlineSync.FehlerText(ex, _ordner),
                    "Online", MessageBoxButton.OK, MessageBoxImage.Warning);
                SetzeInfo("Online-Veröffentlichung fehlgeschlagen.");
            }
            finally { BtnOnlinePush.IsEnabled = true; }
        }

        private void BtnOnlineEinst_Click(object sender, RoutedEventArgs e)
        {
            // PB-2 (302): „Server verbinden…“ statt „Online-Einstellungen…“
            var neu = OnlineSync.ServerVerbinden(this, _ordner);
            ZeigeZiel();
            if (neu != null)
                SetzeInfo($"Verbindung gespeichert: {neu.Verbindung} ({neu.BaseUrl}), Quelle: {neu.Quelle}.");
        }

        // =====================================================
        //  Lehrer am Bezugstag abwesend
        // =====================================================

        private void BtnLehrerAbwesend_Click(object sender, RoutedEventArgs e)
        {
            if (!_bereit || _plan == null || DpTag.SelectedDate == null) return;
            if (CbLehrer.SelectedItem is not string lehrer) return;

            DateTime tag = DpTag.SelectedDate.Value.Date;
            var tp = Tagesplan(tag);
            if (!tp.IstSchultag) { SetzeInfo($"{tag:dd.MM.} ist kein Schultag."); return; }

            var zuEntfall = tp.Zellen
                .Where(z => string.Equals(z.OriginalLehrer, lehrer, StringComparison.OrdinalIgnoreCase))
                .Where(z => z.Status == ZellStatus.Normal)
                .ToList();

            if (zuEntfall.Count == 0) { SetzeInfo($"{lehrer}: keine offenen Stunden am {tag:dd.MM.}."); return; }
            // V4b (295): Stunden, deren Klassen laut Kalender frei sind, werden „Lehrkraft fehlt (0)“ – sie war nicht freigesetzt.
            int nFrei = zuEntfall.Count(z => z.FreiLautKalender != null);

            if (MessageBox.Show(
                    $"{lehrer} am {tag:dd.MM.yyyy}: {zuEntfall.Count} Stunde(n) auf Entfall setzen?",
                    "Lehrer abwesend", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                return;

            // V4 (275): Die Lehrkraft fehlt → Entfall zählt 0.
            foreach (var z in zuEntfall)
                BucheIntern(z, tag, Vertretungsart.Entfall, null, speichern: false, zeichnen: false, anlass: EntfallAnlass.Lehrkraft);

            Speichere();
            Zeichne();
            SetzeInfo($"{zuEntfall.Count} Stunde(n) von {lehrer} am {tag:dd.MM.} auf Entfall gesetzt (Lehrkraft fehlt, Zählung 0)" +
                      (nFrei > 0 ? $", davon {nFrei} mit freier Klasse laut Kalender (die Abwesenheit geht vor)." : "."));
        }

        // =====================================================
        //  Wochentage bestimmen + Tagesplan-Cache
        // =====================================================

        private DateTime MontagVon(DateTime d)
        {
            int diffMo = ((int)d.DayOfWeek + 6) % 7;   // Montag = 0
            return d.Date.AddDays(-diffMo);
        }

        /// <summary>Die Raster-Tage (Mo–Fr …) einer Woche ab <paramref name="montag"/>.</summary>
        private List<DateTime> WochenTageFuer(DateTime montag)
        {
            var result = new List<DateTime>();
            if (_plan == null) return result;
            foreach (var tag in _plan.RasterTage)
            {
                int idx = SchuljahrKalender.WochentagIndex(tag);
                if (idx < 0) continue;
                int offset = (idx + 6) % 7;            // Montag=0 … Sonntag=6
                result.Add(montag.AddDays(offset));
            }
            return result;
        }

        /// <summary>V4b (283, 276): Saldo je Lehrkraft mit den abgeleiteten Entfällen – einmal je Zeichnen.</summary>
        private Dictionary<string, int>? _saldoCache;

        private Dictionary<string, int> Saldo()
            => _saldoCache ??= VertretungsZaehler.SaldoProLehrer(KalenderEntfaelle.MitAbgeleiteten(_daten, _plan));

        private Tagesplan Tagesplan(DateTime datum)
        {
            if (_tpCache.TryGetValue(datum.Date, out var vorhanden)) return vorhanden;
            var tp = TagesplanBerechnung.Berechne(datum, _plan!, _daten.Kalender, _daten.Vertretungen);
            _tpCache[datum.Date] = tp;
            return tp;
        }

        // =====================================================
        //  Zeichnen
        // =====================================================

        private DateTime _montagW1;
        private DateTime _montagW2;
        private bool _zweiWochen;

        private void Zeichne()
        {
            if (!_bereit || _plan == null || DpTag.SelectedDate == null) return;

            _zweiWochen = ChkZweiWochen.IsChecked == true;
            _montagW1 = MontagVon(DpTag.SelectedDate.Value.Date);
            _montagW2 = _montagW1.AddDays(7);

            // zweite Zeile (Woche 2) ein-/ausblenden
            ContW2.Visibility = _zweiWochen ? Visibility.Visible : Visibility.Collapsed;
            RowW2.Height = _zweiWochen ? new GridLength(1, GridUnitType.Star) : new GridLength(0);

            // Cache aller angezeigten Tage füllen
            _tpCache.Clear();
            _saldoCache = null;   // V4b: Saldo mit abgeleiteten Entfällen neu rechnen
            _tage = WochenTageFuer(_montagW1).ToList();
            if (_zweiWochen) _tage.AddRange(WochenTageFuer(_montagW2));
            foreach (var d in _tage) Tagesplan(d);

            if (_tage.Count > 0)
                TxtInfo.Text = $"{_tage.First():dd.MM.} – {_tage.Last():dd.MM.yyyy}";

            // V3: letzter Tag je Dauervertretung für „⟳ bis …“
            _serienEnde = Dauervertretung.SerienEnde(_daten.Vertretungen);

            ZeichneLehrerSeite();
            ZeichneKlasseSeite();
        }

        private void ZeichneLehrerSeite()
        {
            string? lehrer = CbLehrer.SelectedItem as string;
            ZeichneWoche(HostLehrerW1, $"Lehrerplan: {lehrer}  (KW {Kw(_montagW1)})",
                         lehrer, lehrerSicht: true, WochenTageFuer(_montagW1));
            if (_zweiWochen)
                ZeichneWoche(HostLehrerW2, $"Lehrerplan: {lehrer}  (KW {Kw(_montagW2)})",
                             lehrer, lehrerSicht: true, WochenTageFuer(_montagW2));
            else
                HostLehrerW2.Children.Clear();
        }

        private void ZeichneKlasseSeite()
        {
            string? klasse = CbKlasse.SelectedItem as string;
            ZeichneWoche(HostKlasseW1, $"Klassenplan: {klasse}  (KW {Kw(_montagW1)})",
                         klasse, lehrerSicht: false, WochenTageFuer(_montagW1));
            if (_zweiWochen)
                ZeichneWoche(HostKlasseW2, $"Klassenplan: {klasse}  (KW {Kw(_montagW2)})",
                             klasse, lehrerSicht: false, WochenTageFuer(_montagW2));
            else
                HostKlasseW2.Children.Clear();
        }

        private static int Kw(DateTime montag)
            => System.Globalization.ISOWeek.GetWeekOfYear(montag);

        private void ZeichneWoche(StackPanel host, string titel, string? bezug, bool lehrerSicht, List<DateTime> tage)
        {
            host.Children.Clear();
            host.Children.Add(new TextBlock { Text = titel, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 6) });

            if (tage.Count == 0 || bezug == null) return;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });         // Std
            foreach (var _ in tage)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SpaltenBreite) });

            // Kopfzeile
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var eck = KopfZelle("Std", 30);
            Grid.SetRow(eck, 0); Grid.SetColumn(eck, 0); grid.Children.Add(eck);
            for (int c = 0; c < tage.Count; c++)
            {
                var tp = Tagesplan(tage[c]);
                string kopf = $"{tp.WTag} {tage[c]:dd.MM.}";
                var k = KopfZelle(kopf);
                Grid.SetRow(k, 0); Grid.SetColumn(k, c + 1); grid.Children.Add(k);
            }

            // Stundenzeilen
            int row = 1;
            for (int st = 1; st <= Math.Max(1, _maxStunde); st++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var stLabel = new Border
                {
                    BorderBrush = Brushes.Silver,
                    BorderThickness = new Thickness(1),
                    Background = new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3)),
                    MinWidth = 30,
                    Child = new TextBlock
                    {
                        Text = st.ToString(), FontWeight = FontWeights.SemiBold,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                    }
                };
                Grid.SetRow(stLabel, row); Grid.SetColumn(stLabel, 0); grid.Children.Add(stLabel);

                for (int c = 0; c < tage.Count; c++)
                {
                    DateTime datum = tage[c];
                    var tp = Tagesplan(datum);

                    var inhalt = new StackPanel();
                    if (!tp.IstSchultag)
                    {
                        inhalt.Children.Add(new TextBlock { Text = "", Margin = new Thickness(2) });
                    }
                    else
                    {
                        var zellen = (lehrerSicht ? tp.FuerLehrer(bezug) : tp.FuerKlasse(bezug))
                            .Where(z => z.Stunde == st).ToList();
                        foreach (var z in zellen)
                            inhalt.Children.Add(MachZelle(z, datum, lehrerSicht, bezug));
                    }

                    var zelle = new Border
                    {
                        BorderBrush = Brushes.Silver,
                        BorderThickness = new Thickness(1),
                        Background = tp.IstSchultag ? Brushes.White : new SolidColorBrush(Color.FromRgb(0xEE, 0xEE, 0xEE)),
                        MinHeight = ZeilenHoehe,
                        Child = inhalt
                    };

                    // Drop-Ziel für Verlegung (nur Klassenplan, nur Schultage).
                    if (!lehrerSicht && tp.IstSchultag)
                    {
                        int stZiel = st;
                        DateTime zielDatum = datum;
                        string klasseZiel = bezug;
                        zelle.AllowDrop = true;
                        zelle.DragOver += (s, e) => DragUeberZelle((Border)s, e, zielDatum, stZiel, klasseZiel);
                        zelle.DragLeave += (s, e) =>
                        {
                            _letzterDragKey = null;   // Zielfeld verlassen -> neu bewerten
                            if (ReferenceEquals(_dragMarkZelle, s)) EntferneDragMarkierung();
                        };
                        zelle.Drop += (s, e) =>
                        {
                            _letzterDragKey = null;
                            EntferneDragMarkierung();
                            if (e.Data.GetData(typeof(VerlegDrag)) is VerlegDrag d)
                                VerlegeDrop(d, zielDatum, stZiel, klasseZiel);
                        };
                    }

                    Grid.SetRow(zelle, row); Grid.SetColumn(zelle, c + 1); grid.Children.Add(zelle);
                }
                row++;
            }

            host.Children.Add(grid);
        }

        private static Border KopfZelle(string text, double minWidth = 0) => new Border
        {
            BorderBrush = Brushes.Silver,
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8)),
            MinWidth = minWidth,
            Child = new TextBlock
            {
                Text = text, FontWeight = FontWeights.Bold, FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 3, 4, 3)
            }
        };

        private Border MachZelle(TagesZelle z, DateTime datum, bool lehrerSicht, string? bezug)
        {
            var (kopf, zeile2, zeile3) = ZelltextTeile(z, lehrerSicht, bezug);
            // V3: Stunde einer Dauervertretung – „⟳ bis 18.12.“
            string dauer = DauerMarke(z);
            if (dauer.Length > 0) zeile3 = zeile3.Length > 0 ? zeile3 + "  " + dauer : dauer;
            // V4 (278): Entfall mit −1 bzw. Sondergrund sichtbar machen (Einzelheiten im Tooltip).
            string zaehlMarke = ZaehlMarke(z);
            if (zaehlMarke.Length > 0) zeile3 = zeile3.Length > 0 ? zeile3 + "  " + zaehlMarke : zaehlMarke;

            var sp = new StackPanel { Margin = new Thickness(3, 2, 3, 2) };
            var tbKopf = new TextBlock { Text = kopf, FontWeight = FontWeights.Bold, FontSize = 11, TextWrapping = TextWrapping.Wrap };
            if (z.Status == ZellStatus.Entfall) tbKopf.TextDecorations = TextDecorations.Strikethrough;
            // R3-D: Raum rechts oben (geändert orange „→“, gesperrt rot „⚠“).
            var tbRaum = RaumAnzeige(z, datum, out string? raumTip);
            if (tbRaum != null)
            {
                var kopfZeile = new DockPanel();
                DockPanel.SetDock(tbRaum, Dock.Right);
                kopfZeile.Children.Add(tbRaum);
                kopfZeile.Children.Add(tbKopf);
                sp.Children.Add(kopfZeile);
            }
            else sp.Children.Add(tbKopf);
            if (zeile2.Length > 0) sp.Children.Add(new TextBlock { Text = zeile2, FontSize = 11, TextWrapping = TextWrapping.Wrap });
            if (zeile3.Length > 0) sp.Children.Add(new TextBlock { Text = zeile3, FontSize = 10, Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap });

            // V4b (276): freie Stunde laut Kalender – grau, Text gedämpft.
            if (z.FreiLautKalender != null) tbKopf.Foreground = Brushes.DimGray;
            var border = new Border
            {
                Background = z.FreiLautKalender != null ? FreiKalenderBrush : Hintergrund(z.Status),
                BorderBrush = Brushes.Silver,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(1),
                Cursor = Cursors.Hand,
                Child = sp,
                Tag = z
            };
            // R3-D-Nachtrag: Tooltip der ganzen Stunde mit dem Raum (am kleinen Raum-Text allein erschien er nicht).
            // V4 (278): dazu Zählwert, Anlass und ggf. „Sondergrund: Kommentar“ einer Buchung.
            string? zaehlTip = z.FreiLautKalender != null ? FreiTipp(z)
                : z.Eintrag != null && z.Eintrag.Art != Vertretungsart.Verlegung ? Zaehlung.TippText(z.Eintrag) : null;
            string? tip = raumTip != null && zaehlTip != null ? raumTip + "\n" + zaehlTip : raumTip ?? zaehlTip;
            if (tip != null)
            {
                border.ToolTip = tip;
                ToolTipService.SetInitialShowDelay(border, 300);
            }

            // Verlegung per Drag&Drop: im KLASSENPLAN eine verschiebbare Stunde
            // ziehbar machen (über die ganze sichtbare Spanne, auch 2 Wochen).
            if (!lehrerSicht && bezug != null && KannVerlegtWerden(z))
            {
                Point start = default;
                bool armed = false;
                border.PreviewMouseLeftButtonDown += (s, e) => { start = e.GetPosition(null); armed = true; };
                border.MouseMove += (s, e) =>
                {
                    if (!armed || e.LeftButton != MouseButtonState.Pressed) return;
                    var p = e.GetPosition(null);
                    if (Math.Abs(p.X - start.X) > SystemParameters.MinimumHorizontalDragDistance ||
                        Math.Abs(p.Y - start.Y) > SystemParameters.MinimumVerticalDragDistance)
                    {
                        armed = false;
                        _dragGemacht = true;
                        _letzterDragKey = null;   // frische Drag-Operation
                        DragDrop.DoDragDrop(border,
                            new VerlegDrag { Quelle = z, QuellDatum = datum, Klasse = bezug },
                            DragDropEffects.Move);
                        EntferneDragMarkierung();   // Sicherheit: Markierung nach Abbruch weg
                        _letzterDragKey = null;
                    }
                };
            }

            // Klick: Gegenseite synchronisieren, dann Aktionsmenü öffnen.
            border.ContextMenu = BaueZellMenu(z, datum, lehrerSicht, bezug);
            border.MouseLeftButtonUp += (s, e) =>
            {
                if (_dragGemacht) { _dragGemacht = false; return; }

                if (lehrerSicht) SpringeZurKlasse(z);
                else SpringeZumLehrer(z);

                if (border.ContextMenu != null)
                {
                    border.ContextMenu.PlacementTarget = border;
                    border.ContextMenu.IsOpen = true;
                }
            };

            return border;
        }

        private bool KannVerlegtWerden(TagesZelle z)
            => z.Status == ZellStatus.Normal && z.FreiLautKalender == null
               && !string.IsNullOrWhiteSpace(z.OriginalLehrer)
               && _plan != null
               && _plan.Unterrichte.TryGetValue(z.UNr, out var teile)
               && teile.Count == 1;

        // =====================================================
        //  Klick-Synchronisation (nur Gegenseite neu zeichnen)
        // =====================================================

        private void SpringeZurKlasse(TagesZelle z)
        {
            string? kl = z.Klassen.FirstOrDefault(k => !string.IsNullOrWhiteSpace(k));
            if (kl == null) return;
            if (string.Equals(CbKlasse.SelectedItem as string, kl, StringComparison.OrdinalIgnoreCase)) return;

            var treffer = CbKlasse.Items.OfType<string>()
                .FirstOrDefault(x => string.Equals(x, kl, StringComparison.OrdinalIgnoreCase));
            if (treffer == null) return;

            _syncLaeuft = true; CbKlasse.SelectedItem = treffer; _syncLaeuft = false;
            ZeichneKlasseSeite();
        }

        private void SpringeZumLehrer(TagesZelle z)
        {
            string le = !string.IsNullOrWhiteSpace(z.Lehrer) ? z.Lehrer : z.OriginalLehrer;
            if (string.IsNullOrWhiteSpace(le)) return;
            if (string.Equals(CbLehrer.SelectedItem as string, le, StringComparison.OrdinalIgnoreCase)) return;

            var treffer = CbLehrer.Items.OfType<string>()
                .FirstOrDefault(x => string.Equals(x, le, StringComparison.OrdinalIgnoreCase));
            if (treffer == null) return;

            _syncLaeuft = true; CbLehrer.SelectedItem = treffer; _syncLaeuft = false;
            ZeichneLehrerSeite();
        }

        // =====================================================
        //  Aktionsmenü einer Zelle
        // =====================================================

        private ContextMenu? BaueZellMenu(TagesZelle z, DateTime datum, bool lehrerSicht, string? bezug)
        {
            if (string.IsNullOrWhiteSpace(z.OriginalLehrer)) return null;

            var menu = new ContextMenu();

            if (z.Eintrag?.Art == Vertretungsart.Verlegung)
            {
                var miReset = new MenuItem { Header = "Verlegung zurücknehmen" };
                miReset.Click += (_, __) => Entferne(z, datum);
                menu.Items.Add(miReset);
                // R3-D: Raum der hierher verlegten Stunde ändern (die weg verlegte Stunde ist frei).
                var miRaumV = BaueRaumMenu(z, datum);
                if (miRaumV != null) { menu.Items.Add(new Separator()); menu.Items.Add(miRaumV); }
                return menu;
            }

            // Verlegung HIERHER (tagesübergreifend per Picker) auf einem Loch.
            if (!lehrerSicht && bezug != null && z.Status == ZellStatus.Entfall)
            {
                var miVerleg = new MenuItem { Header = "Verlegung hierher … (Picker)" };
                int stZiel = z.Stunde; string klasse = bezug; DateTime zd = datum;
                miVerleg.Click += (_, __) => VerlegeHierher(zd, stZiel, klasse);
                menu.Items.Add(miVerleg);
                menu.Items.Add(new Separator());
            }

            // V4 (275, 278): Entfall nach Anlass – was fehlt, bestimmt die Zählung der Lehrkraft laut Plan.
            var miEntfall = new MenuItem { Header = "Entfall" };
            var miEntfallL = new MenuItem
            {
                Header = "Lehrkraft fehlt (0)",
                ToolTip = "Krankheit, Fortbildung, Begleitung einer Fahrt … – der Entfall zählt 0"
            };
            miEntfallL.Click += (_, __) => Buche(z, datum, Vertretungsart.Entfall, null, EntfallAnlass.Lehrkraft);
            // V4b (288, 291): Untermenü mit den Gründen für Klassen; der Grund kommt aus dem Menü, nicht aus der Leiste.
            var miEntfallK = new MenuItem
            {
                Header = "Klasse/Kurs fehlt (−1)",
                ToolTip = "Die Lehrkraft ist freigesetzt, der Entfall zählt −1 – Grund wählen"
            };
            foreach (var kg in Zaehlung.KlassenGruende)
            {
                var g = kg;
                var miG = new MenuItem { Header = Zaehlung.GrundText(g) };
                miG.Click += (_, __) => Buche(z, datum, Vertretungsart.Entfall, null, EntfallAnlass.Klasse, g);
                miEntfallK.Items.Add(miG);
            }
            miEntfall.Items.Add(miEntfallL);
            miEntfall.Items.Add(miEntfallK);
            menu.Items.Add(miEntfall);

            var miVertr = new MenuItem { Header = "Vertretung durch …" };
            BaueVorschlagMenu(miVertr, z, datum, Vertretungsart.Vertretung);
            menu.Items.Add(miVertr);

            var miBetr = new MenuItem { Header = "Betreuung/Aufsicht durch …" };
            BaueVorschlagMenu(miBetr, z, datum, Vertretungsart.BetreuungAufsicht);
            menu.Items.Add(miBetr);

            var miEva = new MenuItem { Header = "Eigenverantw. Arbeiten (EVA)" };
            miEva.Click += (_, __) => Buche(z, datum, Vertretungsart.EVA, null);
            menu.Items.Add(miEva);

            // V3: Dauervertretung (diese Wochenstunde jede Woche bis …) bzw. ab hier zurücksetzen.
            var miDauer = BaueDauerMenu(z, datum);
            if (miDauer.Count > 0)
            {
                menu.Items.Add(new Separator());
                foreach (var m in miDauer) menu.Items.Add(m);
            }

            // R3-D: Raumvertretung bzw. Raum der Buchung ändern (V4b: nicht bei freien Stunden laut Kalender).
            var miRaum = z.FreiLautKalender == null ? BaueRaumMenu(z, datum) : null;
            if (miRaum != null) { menu.Items.Add(new Separator()); menu.Items.Add(miRaum); }

            // V4b (276, 277): freie Stunde laut Kalender – Zählwert (Sondergrund) festlegen bzw. zurück auf Standard.
            if (z.FreiLautKalender != null)
            {
                menu.Items.Add(new Separator());
                var miZaehlF = new MenuItem
                {
                    Header = "Zählwert festlegen …",
                    ToolTip = "Freie Zeit laut Kalender: eigenen Zählwert (−1/0/+1) mit Kommentar setzen bzw. zurück auf den Wert des Kalendereintrags"
                };
                miZaehlF.Click += (_, __) => ZaehlwertFestlegenFrei(z, datum);
                menu.Items.Add(miZaehlF);
            }
            else if (z.IstGeaendert && z.Eintrag != null)
            {
                menu.Items.Add(new Separator());
                // V4 (277, 278): Zählwert selbst setzen (Sondergrund mit Kommentar) bzw. zurück auf Standard.
                var miZaehl = new MenuItem
                {
                    Header = "Zählwert festlegen …",
                    ToolTip = "Eigenen Zählwert (−1/0/+1) mit Kommentar setzen bzw. zurück auf Standard"
                };
                var eintragZ = z.Eintrag;
                miZaehl.Click += (_, __) => ZaehlwertFestlegen(z, eintragZ, datum);
                menu.Items.Add(miZaehl);
                var miReset = new MenuItem { Header = "Zurücksetzen (Buchung entfernen)" };
                miReset.Click += (_, __) => Entferne(z, datum);
                menu.Items.Add(miReset);
            }

            return menu;
        }

        /// <summary>
        /// VV (436): Untermenü mit den Vorschlägen – erst beim Öffnen berechnet (tagesaktuell, wie „Raum ändern …“).
        /// </summary>
        private void BaueVorschlagMenu(MenuItem parent, TagesZelle z, DateTime datum, Vertretungsart art)
        {
            parent.Items.Add(new MenuItem { Header = "…", IsEnabled = false });   // Platzhalter, damit das Untermenü aufgeht
            bool gefuellt = false;
            parent.SubmenuOpened += (_, e) =>
            {
                if (gefuellt || !ReferenceEquals(e.OriginalSource, parent)) return;
                gefuellt = true;
                parent.Items.Clear();
                FuelleVorschlagMenu(parent, z, datum, art);
            };
        }

        private StundenInstanz InstanzVon(TagesZelle z, DateTime datum) => new()
        {
            Datum = datum, Stunde = z.Stunde, UNr = z.UNr,
            Lehrer = z.OriginalLehrer, Fach = z.Fach, Klassen = new List<string>(z.Klassen)
        };

        private VorschlagsKontext KontextFuer(DateTime datum)
            => new() { Tag = Tagesplan(datum), Abwesenheiten = _daten.Abwesenheiten };

        private void FuelleVorschlagMenu(MenuItem parent, TagesZelle z, DateTime datum, Vertretungsart art)
        {
            if (_plan == null) return;

            var vorschlaege = VertretungsService.Vorschlaege(InstanzVon(z, datum), _plan, _daten.Kalender, Saldo(),
                KontextFuer(datum));

            // VV (436): Plan ohne Bereitschaften – sagen, warum oben keine UV/Vber-Lehrkräfte stehen.
            if (!_plan.KenntBereitschaft)
                parent.Items.Add(new MenuItem
                {
                    Header = "(Im Plan ist niemand als vertretungsbereit (VBer) gekennzeichnet – angeboten werden alle Lehrkräfte mit einer Lücke.)",
                    IsEnabled = false
                });

            if (vorschlaege.Count == 0)
                parent.Items.Add(new MenuItem { Header = "(keine Lehrkraft mit einer Lücke frei)", IsEnabled = false });
            foreach (var v in vorschlaege.Take(MaxVorschlaegeImMenu))
            {
                var mi = new MenuItem { Header = $"{v.Lehrer}  ({v.Begruendung})" };
                string gewaehlt = v.Lehrer;
                mi.Click += (_, __) => Buche(z, datum, art, gewaehlt);
                parent.Items.Add(mi);
            }
            if (vorschlaege.Count > MaxVorschlaegeImMenu)
                parent.Items.Add(new MenuItem
                {
                    Header = $"… {vorschlaege.Count - MaxVorschlaegeImMenu} weitere (über „andere Lehrkraft …“)",
                    IsEnabled = false
                });

            // VV (436): jede Lehrkraft wählbar – Randstunden, belegte oder abwesende mit Rückfrage.
            parent.Items.Add(new Separator());
            var miAndere = new MenuItem { Header = "andere Lehrkraft …" };
            miAndere.Click += (_, __) =>
            {
                string? l = WaehleAndereLehrkraft(z, datum, art);
                if (l != null) Buche(z, datum, art, l);
            };
            parent.Items.Add(miAndere);
        }

        /// <summary>Eintrag der Liste „andere Lehrkraft …“.</summary>
        private sealed class AndereLehrkraft
        {
            public string Lehrer { get; init; } = "";
            public string Zustand { get; init; } = "";
            public string? Warnung { get; init; }     // belegt bzw. fehlt → Rückfrage
            public int Rang { get; init; }
            public string Anzeige { get; init; } = "";
            public override string ToString() => Anzeige;
        }

        /// <summary>
        /// VV (436): Auswahl aller Lehrkräfte mit ihrem Zustand in der Stunde. Belegte oder abwesende Lehrkräfte lassen sich
        /// nach Rückfrage wählen. Liefert das Kürzel oder null (abgebrochen).
        /// </summary>
        private string? WaehleAndereLehrkraft(TagesZelle z, DateTime datum, Vertretungsart art)
        {
            if (_plan == null) return null;
            var tp = Tagesplan(datum);
            string? wtag = _daten.Kalender.RasterTagFuer(datum);
            if (wtag == null) return null;
            var saldo = Saldo();
            bool IstDieseStunde(TagesZelle c)
                => c.Stunde == z.Stunde && c.UNr == z.UNr
                   && string.Equals(c.OriginalLehrer, z.OriginalLehrer, StringComparison.OrdinalIgnoreCase);

            var eintraege = new List<AndereLehrkraft>();
            foreach (var l in _plan.AlleLehrer)
            {
                if (string.Equals(l, z.OriginalLehrer, StringComparison.OrdinalIgnoreCase)) continue;
                string? fehlt = VertretungsService.FehltText(tp, _daten.Abwesenheiten, l, datum, z.Stunde);
                var belegt = fehlt == null ? VertretungsService.BelegtMit(tp, l, z.Stunde, IstDieseStunde) : null;
                string zustand; string? warnung = null; int rang;
                if (fehlt != null) { zustand = fehlt; warnung = $"{l} {fehlt}."; rang = 3; }
                else if (belegt != null)
                {
                    string was = $"{belegt.Fach} {string.Join(", ", belegt.Klassen)}".Trim();
                    bool eigen = string.Equals(belegt.OriginalLehrer, l, StringComparison.OrdinalIgnoreCase)
                                 && belegt.Status == ZellStatus.Normal;
                    zustand = $"belegt: {was}" + (eigen ? "" : $" ({(string.IsNullOrWhiteSpace(belegt.Info) ? "Buchung" : belegt.Info)})");
                    warnung = $"{l} ist in der {z.Stunde}. Stunde schon belegt ({was}).";
                    rang = 2;
                }
                else
                {
                    var stunden = VertretungsService.StundenImHaus(_plan, tp, l, wtag);
                    stunden.Remove(z.Stunde);
                    if (stunden.Count == 0) { zustand = "heute ohne Unterricht"; rang = 1; }
                    else if (z.Stunde < stunden.Min) { zustand = $"Randstunde (Unterricht ab der {stunden.Min}.)"; rang = 1; }
                    else if (z.Stunde > stunden.Max) { zustand = $"Randstunde (Unterricht bis zur {stunden.Max}.)"; rang = 1; }
                    else { zustand = "Lücke"; rang = 0; }
                }
                string fach = _plan.Fachnah(l, z.Fach) ? "fachgerecht" : "fachfremd";
                int sd = saldo.TryGetValue(l, out var w) ? w : 0;
                eintraege.Add(new AndereLehrkraft
                {
                    Lehrer = l, Zustand = zustand, Warnung = warnung, Rang = rang,
                    Anzeige = $"{l}  –  {zustand}  ·  {fach}  ·  Saldo {Zaehlung.WertText(sd)}"
                });
            }
            var sortiert = eintraege.OrderBy(x => x.Rang).ThenBy(x => x.Lehrer, StringComparer.OrdinalIgnoreCase).ToList();

            var win = new Window
            {
                Title = $"{Dauervertretung.ArtText(art)} durch andere Lehrkraft",
                Width = 560, Height = 520,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this, ResizeMode = ResizeMode.CanResizeWithGrip
            };
            var root = new Grid { Margin = new Thickness(12) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var kopf = new TextBlock
            {
                Text = $"{datum:ddd dd.MM.yyyy}, {z.Stunde}. Std  ·  {z.Fach} {string.Join(", ", z.Klassen)}  ·  statt {z.OriginalLehrer}\n" +
                       "Oben stehen Lehrkräfte mit einer Lücke, dann Randstunden; belegte und abwesende nur mit Rückfrage.",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8)
            };
            Grid.SetRow(kopf, 0); root.Children.Add(kopf);

            var suche = new TextBox { Margin = new Thickness(0, 0, 0, 6), ToolTip = "Kürzel suchen" };
            Grid.SetRow(suche, 1); root.Children.Add(suche);

            var liste = new ListBox { Margin = new Thickness(0, 0, 0, 8) };
            void Fuelle()
            {
                string f = suche.Text.Trim();
                liste.Items.Clear();
                foreach (var e in sortiert.Where(x => f.Length == 0 || x.Lehrer.Contains(f, StringComparison.OrdinalIgnoreCase)))
                    liste.Items.Add(new ListBoxItem
                    {
                        Content = e.Anzeige, Tag = e,
                        Foreground = e.Rang >= 2 ? Brushes.DimGray : Brushes.Black
                    });
                if (liste.Items.Count > 0) liste.SelectedIndex = 0;
            }
            suche.TextChanged += (_, __) => Fuelle();
            Grid.SetRow(liste, 2); root.Children.Add(liste);

            var btnZeile = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnOk = new Button { Content = "Eintragen", Width = 110, Margin = new Thickness(0, 0, 6, 0), IsDefault = true };
            var btnAbbr = new Button { Content = "Abbrechen", Width = 110, IsCancel = true };
            btnZeile.Children.Add(btnOk); btnZeile.Children.Add(btnAbbr);
            Grid.SetRow(btnZeile, 3); root.Children.Add(btnZeile);

            string? ergebnis = null;
            void Uebernehmen()
            {
                if (liste.SelectedItem is not ListBoxItem it || it.Tag is not AndereLehrkraft k)
                {
                    MessageBox.Show(win, "Bitte eine Lehrkraft auswählen.", win.Title, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                if (k.Warnung != null && MessageBox.Show(win, k.Warnung + "\n\nTrotzdem eintragen?", win.Title,
                        MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                    return;
                ergebnis = k.Lehrer;
                win.DialogResult = true;
            }
            btnOk.Click += (_, __) => Uebernehmen();
            liste.MouseDoubleClick += (_, __) => Uebernehmen();

            win.Content = root;
            Fuelle();
            win.Loaded += (_, __) => suche.Focus();
            return win.ShowDialog() == true ? ergebnis : null;
        }

        // =====================================================
        //  Buchen / Entfernen
        // =====================================================

        private void Buche(TagesZelle z, DateTime datum, Vertretungsart art, string? vertreter, EntfallAnlass? anlass = null,
            VertretungsGrund? grund = null)
        {
            var (sondergrundWeg, ausfallWeg) = BucheIntern(z, datum, art, vertreter, speichern: true, zeichnen: true,
                anlass: anlass, grundVorgabe: grund);
            // V4 (277): Ein Sondergrund galt der alten Buchung – Hinweis in der Statuszeile.
            // V4b (296): ebenso Anlass/Sondergrund der ausfallenden Lehrkraft, wenn keine andere Lehrkraft mehr hält.
            var teile = new List<string>();
            if (sondergrundWeg) teile.Add("der Sondergrund der bisherigen Buchung entfällt");
            if (ausfallWeg) teile.Add($"Anlass/Sondergrund der ausfallenden Lehrkraft {z.OriginalLehrer} entfallen");
            if (teile.Count > 0)
                SetzeInfo($"{datum:dd.MM.} Std {z.Stunde}: neu gebucht – " + string.Join(", ", teile) + ".");
            else if (art == Vertretungsart.Entfall)
                SetzeInfo($"{datum:dd.MM.} Std {z.Stunde}: Entfall ({Zaehlung.AnlassText(anlass)}" +
                          (grund is VertretungsGrund gr ? ", " + Zaehlung.GrundText(gr) : "") + ", Zählung " +
                          $"{Zaehlung.WertText(Zaehlung.EntfallWert(anlass))} für {z.OriginalLehrer}).");
            else if (Zaehlung.HatAusfall(art, vertreter, z.OriginalLehrer))
                SetzeInfo($"{datum:dd.MM.} Std {z.Stunde}: {Dauervertretung.ArtText(art)} {vertreter} – ausfallende Lehrkraft " +
                          $"{z.OriginalLehrer}: {AusfallJetzt(datum, z)} (ändern: „Zählwert festlegen …“).");
        }

        /// <summary>Text zur ausfallenden Lehrkraft der eben gebuchten Stunde, z. B. „fehlt (0)“.</summary>
        private string AusfallJetzt(DateTime datum, TagesZelle z)
        {
            var e = _daten.Vertretungen.LastOrDefault(v => v.Datum.Date == datum.Date && v.Stunde == z.Stunde && v.UNr == z.UNr &&
                                                           string.Equals(v.OriginalLehrer, z.OriginalLehrer, StringComparison.OrdinalIgnoreCase));
            if (e == null) return "";
            return e.SondergrundAusfall ? $"Sondergrund {Zaehlung.WertText(e.ZaehlwertAusfall)}"
                : $"{Zaehlung.AusfallKurz(e.AnlassAusfall)} ({Zaehlung.WertText(e.ZaehlwertAusfall)})";
        }

        /// <summary>
        /// Bucht eine Stunde. Liefert, ob dabei ein Sondergrund der bisherigen Buchung (V4, 277) bzw. Angaben zur ausfallenden
        /// Lehrkraft (V4b, 296) wegfallen.
        /// </summary>
        private (bool sondergrundWeg, bool ausfallWeg) BucheIntern(TagesZelle z, DateTime datum, Vertretungsart art, string? vertreter,
            bool speichern, bool zeichnen, EntfallAnlass? anlass = null, VertretungsGrund? grundVorgabe = null)
        {
            if (_plan == null) return (false, false);

            bool brauchtVertreter = art == Vertretungsart.Vertretung
                                  || art == Vertretungsart.BetreuungAufsicht
                                  || art == Vertretungsart.Zusammenlegung;
            // V4b (288): Grund aus dem Menü „Klasse/Kurs fehlt“, sonst aus der Leiste.
            var grund = grundVorgabe ?? (CbGrund.SelectedItem is VertretungsGrund g ? g : VertretungsGrund.Sonstiges);
            // V4 (275): Ein Entfall ohne Angabe gilt als „Lehrkraft fehlt“ (0).
            EntfallAnlass? entfallAnlass = art == Vertretungsart.Entfall ? anlass ?? EntfallAnlass.Lehrkraft : null;
            bool sondergrundWeg = z.Eintrag?.Sondergrund == true;

            // Zählwert: normal aus der Art. Vertritt eine Lehrkraft mit einer
            // UV-Stunde in diesem Slot, wird der Zähler NICHT erhöht. V4: Entfall nach Anlass (274/275).
            int zaehlwert = Zaehlung.StandardWert(art, entfallAnlass, brauchtVertreter ? vertreter : null,
                datum, z.Stunde, _daten, _plan);

            // R3-D: Eine schon gebuchte Raumänderung (z. B. Raumvertretung) bleibt bei der neuen Art
            // erhalten – außer bei Entfall.
            string? raumNeu = art != Vertretungsart.Entfall && !string.IsNullOrWhiteSpace(z.Eintrag?.VertretungsRaum)
                ? z.Eintrag!.VertretungsRaum!.Trim() : null;

            var eintrag = new VertretungsEintrag
            {
                Datum = datum.Date, Stunde = z.Stunde, UNr = z.UNr,
                Art = art, Grund = grund,
                OriginalLehrer = z.OriginalLehrer,
                VertretungsLehrer = brauchtVertreter ? vertreter : null,
                Klassen = new List<string>(z.Klassen), Fach = z.Fach,
                Fachgerecht = (art == Vertretungsart.Vertretung && vertreter != null)
                    ? _plan.Fachnah(vertreter, z.Fach) : (bool?)null,
                OriginalRaum = z.GrundRaum,
                VertretungsRaum = raumNeu,
                ZaehlwertSnapshot = zaehlwert,
                Anlass = entfallAnlass
            };

            // V4b (287, 290, 296): ausfallende Lehrkraft – Vorgabe „fehlt (0)“; hält weiter eine andere Lehrkraft, bleiben
            // Anlass und Sondergrund der bisherigen Buchung.
            bool ausfallWeg = Zaehlung.UebernimmAusfall(z.Eintrag, eintrag, AusfallAnlass.Lehrkraft);

            EntferneEintraege(datum, z.Stunde, z.UNr, z.OriginalLehrer);
            _daten.Vertretungen.Add(eintrag);

            if (speichern) Speichere();
            if (zeichnen) Zeichne();
            return (sondergrundWeg, ausfallWeg);
        }

        // =====================================================
        //  V4 (277, 278): Zählwert festlegen
        // =====================================================

        /// <summary>Kurze Marke in der Zelle: „Zählung −1“ bei einem Entfall ≠ 0, „Sondergrund +1“ bei einem Sondergrund.</summary>
        private static string ZaehlMarke(TagesZelle z)
        {
            var e = z.Eintrag;
            // V4b (276): freie Stunde laut Kalender – Wert des Kalendereintrags bzw. Sondergrund.
            if (z.FreiLautKalender != null)
            {
                if (e != null && e.Sondergrund) return "Sondergrund " + Zaehlung.WertText(e.ZaehlwertSnapshot);
                return z.FreiLautKalender.Wert != 0 ? "Zählung " + Zaehlung.WertText(z.FreiLautKalender.Wert) : "";
            }
            if (e == null || e.Art == Vertretungsart.Verlegung) return "";
            var teile = new List<string>();
            if (e.Sondergrund) teile.Add("Sondergrund " + Zaehlung.WertText(e.ZaehlwertSnapshot));
            else if (e.Art == Vertretungsart.Entfall && e.ZaehlwertSnapshot != 0) teile.Add("Zählung " + Zaehlung.WertText(e.ZaehlwertSnapshot));
            // V4b (291): ausfallende Lehrkraft
            if (Zaehlung.HatAusfall(e))
            {
                if (e.SondergrundAusfall) teile.Add("Sondergrund Ausfall " + Zaehlung.WertText(e.ZaehlwertAusfall));
                else if (e.ZaehlwertAusfall != 0) teile.Add("Ausfall " + Zaehlung.WertText(e.ZaehlwertAusfall));
            }
            return string.Join("  ", teile);
        }

        private static readonly SolidColorBrush FreiKalenderBrush = new(Color.FromRgb(0xE0, 0xE0, 0xE0));

        /// <summary>V4b (276): Tooltip einer freien Stunde laut Kalender.</summary>
        private static string FreiTipp(TagesZelle z)
        {
            var f = z.FreiLautKalender!;
            var e = z.Eintrag;
            string t = $"Frei laut Kalender: {f.Bezeichnung}\nZählung: " +
                       Zaehlung.WertText(e != null && e.Sondergrund ? e.ZaehlwertSnapshot : f.Wert) +
                       $" für {z.OriginalLehrer} (Entfall, freie Zeit" + (e != null && e.Sondergrund ? $", Kalender {Zaehlung.WertText(f.Wert)}" : "") + ")";
            if (e != null && e.Sondergrund)
                t += "\nSondergrund: " + (string.IsNullOrWhiteSpace(e.Zaehlkommentar) ? "–" : e.Zaehlkommentar);
            return t + "\nGeht nicht in die App (dort „Frei“ über den Kalender).";
        }

        /// <summary>Fenster „Zählwert festlegen“ für die Buchung einer Stunde; speichert und zeichnet neu.</summary>
        private void ZaehlwertFestlegen(TagesZelle z, VertretungsEintrag e, DateTime datum)
        {
            if (_plan == null) return;
            if (!_daten.Vertretungen.Contains(e)) { SetzeInfo("Die Buchung ist nicht mehr vorhanden – bitte „Aktualisieren“."); return; }
            int std = Zaehlung.StandardWert(e, _daten, _plan);
            string stdText = e.Art == Vertretungsart.Entfall
                ? "Entfall, " + Zaehlung.AnlassText(e.Anlass)
                : Dauervertretung.ArtText(e.Art) + (string.IsNullOrWhiteSpace(e.VertretungsLehrer) ? "" : " " + e.VertretungsLehrer);
            string kopf = $"{UntisText.Tag(datum)} {datum:dd.MM.yyyy}, {z.Stunde}. Std  ·  {z.Fach} {string.Join(", ", z.Klassen)}  ·  " +
                          $"{z.OriginalLehrer}  ·  {Dauervertretung.BuchungText(e)}";
            bool mitAusfall = Zaehlung.HatAusfall(e);   // V4b (291): zweiter Teil „Ausfallende Lehrkraft“
            var erg = ZaehlwertDialog.Zeige(this, kopf, std, stdText, e, mitAusfall);
            if (erg == null) return;

            bool warSondergrund = e.Sondergrund;   // Nachtrag V4b (K3): „zurück auf Standard“ nur, wenn es vorher einer war
            if (erg.Standard) Zaehlung.SetzeStandard(e, _daten, _plan);
            else Zaehlung.SetzeSondergrund(e, erg.Wert, erg.Kommentar);
            string wasAusfall = "";
            if (mitAusfall && erg.Ausfall is ZaehlwertDialog.AusfallErgebnis ea)
            {
                Zaehlung.SetzeAusfall(e, ea.Anlass);
                if (ea.Standard) Zaehlung.SetzeAusfallStandard(e);
                else Zaehlung.SetzeAusfallSondergrund(e, ea.Wert, ea.Kommentar);
                wasAusfall = $"; ausfallende Lehrkraft {e.OriginalLehrer}: " + (e.SondergrundAusfall
                    ? $"Sondergrund {Zaehlung.WertText(e.ZaehlwertAusfall)}"
                    : $"{Zaehlung.AusfallKurz(e.AnlassAusfall)} ({Zaehlung.WertText(e.ZaehlwertAusfall)})");
            }

            bool ok = Speichere();
            Zeichne();
            string was = erg.Standard
                ? (warSondergrund ? "zurück auf " : "") + $"Standard ({Zaehlung.WertText(e.ZaehlwertSnapshot)})"
                : $"Sondergrund {Zaehlung.WertText(e.ZaehlwertSnapshot)}";
            if (ok) SetzeInfo($"{datum:dd.MM.} Std {z.Stunde} ({z.OriginalLehrer}): Zählwert {was} für {Zaehlung.Zaehlperson(e)}{wasAusfall}.");
            _log?.Invoke($"Vertretungseditor: Zählwert {datum:dd.MM.yyyy} Std {z.Stunde} UNr {z.UNr} → {was}{wasAusfall}.");
        }

        /// <summary>
        /// V4b (276, 277): Zählwert einer freien Stunde laut Kalender. Ein eigener Wert wird als Eintrag (Art Entfall,
        /// Anlass FreieZeit, Sondergrund) gespeichert; „Standard“ entfernt ihn – dann gilt wieder der Wert des Kalendereintrags.
        /// </summary>
        private void ZaehlwertFestlegenFrei(TagesZelle z, DateTime datum)
        {
            if (_plan == null || z.FreiLautKalender == null) return;
            var f = z.FreiLautKalender;
            var gespeichert = z.Eintrag != null && _daten.Vertretungen.Contains(z.Eintrag) ? z.Eintrag : null;
            var e = gespeichert ?? KalenderEntfaelle.Eintrag(datum, z.Stunde, z.UNr, z.OriginalLehrer, z.Fach, z.Klassen, f);
            string kopf = $"{UntisText.Tag(datum)} {datum:dd.MM.yyyy}, {z.Stunde}. Std  ·  {z.Fach} {string.Join(", ", z.Klassen)}  ·  " +
                          $"{z.OriginalLehrer}  ·  frei laut Kalender ({f.Bezeichnung})";
            var erg = ZaehlwertDialog.Zeige(this, kopf, f.Wert, "Entfall, freie Zeit laut Kalender", e);
            if (erg == null) return;

            string was;
            if (erg.Standard)
            {
                if (gespeichert == null) { SetzeInfo("Zählwert unverändert (Standard laut Kalender)."); return; }
                _daten.Vertretungen.Remove(gespeichert);
                was = $"zurück auf den Wert des Kalendereintrags ({Zaehlung.WertText(f.Wert)})";
            }
            else
            {
                if (gespeichert == null)
                {
                    e.Bemerkung = f.Bezeichnung.Replace(", nicht mehr im Kalender", "");
                    e.OriginalRaum = z.GrundRaum;
                    _daten.Vertretungen.Add(e);
                }
                Zaehlung.SetzeSondergrund(e, erg.Wert, erg.Kommentar);
                was = $"Sondergrund {Zaehlung.WertText(e.ZaehlwertSnapshot)}";
            }

            bool ok = Speichere();
            Zeichne();
            if (ok) SetzeInfo($"{datum:dd.MM.} Std {z.Stunde} ({z.OriginalLehrer}, frei laut Kalender): Zählwert {was}. Geht nicht in die App.");
            _log?.Invoke($"Vertretungseditor: Zählwert freie Zeit {datum:dd.MM.yyyy} Std {z.Stunde} UNr {z.UNr} → {was}.");
        }

        private void Entferne(TagesZelle z, DateTime datum)
        {
            EntferneEintraege(datum, z.Stunde, z.UNr, z.OriginalLehrer);
            Speichere();
            Zeichne();
            SetzeInfo("Buchung entfernt.");
        }

        // =====================================================
        //  Verlegung per Drag&Drop (über die sichtbare Spanne)
        // =====================================================

        // =====================================================
        //  Drag-Feedback (wie Planeditor: ToolTip + farbige Zielzelle + Status)
        // =====================================================

        private void DragUeberZelle(Border zelle, DragEventArgs e, DateTime zielDatum, int zielStunde, string klasse)
        {
            e.Handled = true;
            if (!e.Data.GetDataPresent(typeof(VerlegDrag)) ||
                e.Data.GetData(typeof(VerlegDrag)) is not VerlegDrag d)
            { e.Effects = DragDropEffects.None; return; }

            // Nur neu bewerten, wenn sich das überfahrene Zielfeld geändert hat
            // (DragOver feuert sonst bei jeder Mausbewegung).
            string key = $"{zielDatum:yyyyMMdd}#{zielStunde}#{klasse}";
            if (key == _letzterDragKey)
            { e.Effects = _letzterDragEffects; return; }
            _letzterDragKey = key;

            var (stufe, text) = BewerteVerlegung(d, zielDatum, zielStunde, klasse);
            switch (stufe)
            {
                case VerlegStufe.Unmoeglich:
                    e.Effects = DragDropEffects.None;
                    MarkiereDragZelle(zelle, text, hart: true);
                    SetzeInfo(text.Replace("\n", "   ·   "));
                    break;
                case VerlegStufe.Hart:
                    e.Effects = DragDropEffects.Move;
                    MarkiereDragZelle(zelle, text, hart: true);
                    SetzeInfo("Konflikt: " + text.Replace("\n", "   ·   ") + "   —   Loslassen: trotzdem verlegen?");
                    break;
                case VerlegStufe.Weich:
                    e.Effects = DragDropEffects.Move;
                    MarkiereDragZelle(zelle, text, hart: false);
                    SetzeInfo("Achtung: " + text.Replace("\n", "   ·   ") + "   —   Loslassen: trotzdem verlegen?");
                    break;
                default:
                    e.Effects = DragDropEffects.Move;
                    EntferneDragMarkierung();
                    SetzeInfo(text);
                    break;
            }
            _letzterDragEffects = e.Effects;
        }

        private void MarkiereDragZelle(Border zelle, string grund, bool hart)
        {
            var farbe = hart ? Brushes.Red : WeicheWarnungBrush;

            if (ReferenceEquals(_dragMarkZelle, zelle))
            {
                zelle.BorderBrush = farbe;
                if (zelle.ToolTip is ToolTip tt0) tt0.Content = grund;
                return;
            }
            EntferneDragMarkierung();

            _dragMarkZelle = zelle;
            zelle.BorderBrush = farbe;
            zelle.BorderThickness = new Thickness(2.5);

            // Während eines aktiven Drag liefert WPF keine Hover-Events, ein per
            // Hover ausgelöster ToolTip erschiene also nie -> erzwungen öffnen.
            zelle.ToolTip = new ToolTip
            {
                Content = grund,
                PlacementTarget = zelle,
                Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
                IsOpen = true
            };
        }

        private void EntferneDragMarkierung()
        {
            if (_dragMarkZelle == null) return;
            _dragMarkZelle.BorderBrush = Brushes.Silver;
            _dragMarkZelle.BorderThickness = new Thickness(1);
            if (_dragMarkZelle.ToolTip is ToolTip tt) tt.IsOpen = false;
            _dragMarkZelle.ToolTip = null;
            _dragMarkZelle = null;
        }

        /// <summary>Bewertung für das Drag-Feedback (inkl. Quelle==Ziel).</summary>
        private (VerlegStufe stufe, string text) BewerteVerlegung(
            VerlegDrag d, DateTime zielDatum, int zielStunde, string klasse)
        {
            var src = d.Quelle;
            if (d.QuellDatum.Date == zielDatum.Date && src.Stunde == zielStunde)
                return (VerlegStufe.Unmoeglich, "Quelle und Ziel sind identisch.");
            return BewerteZiel(src.UNr, src.OriginalLehrer, klasse,
                               d.QuellDatum, src.Stunde, zielDatum, zielStunde);
        }

        /// <summary>
        /// Prüft das Ziel einer Verlegung und stuft es ein – dieselben Regeln wie
        /// im Planeditor, soweit für eine Verlegung sinnvoll:
        ///  Unmöglich  = gekoppelt / kein Schultag,
        ///  Hart       = Klasse oder Lehrkraft im Ziel-Slot schon belegt,
        ///  Weich      = Std.Folge überschritten (zu viele Stunden hintereinander)
        ///               oder ein freier Tag der Lehrkraft ginge verloren,
        ///  Keiner     = unkritisch.
        /// </summary>
        private (VerlegStufe stufe, string text) BewerteZiel(
            int unr, string lehrer, string klasse,
            DateTime quellDatum, int quellStunde, DateTime zielDatum, int zielStunde)
        {
            if (_plan == null) return (VerlegStufe.Unmoeglich, "Kein Plan geladen.");

            if (!(_plan.Unterrichte.TryGetValue(unr, out var teile) && teile.Count == 1))
                return (VerlegStufe.Unmoeglich, "Gekoppelter Kurs – keine Verlegung möglich.");

            var tpZiel = TagesplanBerechnung.Berechne(zielDatum, _plan, _daten.Kalender, _daten.Vertretungen);
            if (!tpZiel.IstSchultag)
                return (VerlegStufe.Unmoeglich, $"{zielDatum:dd.MM.} ist kein Schultag.");

            bool selberTag = quellDatum.Date == zielDatum.Date;

            // --- harte Konflikte ---
            var hart = new List<string>();
            if (tpZiel.Zellen.Any(c => c.Stunde == zielStunde && !c.IstFrei &&
                    c.Klassen.Contains(klasse, StringComparer.OrdinalIgnoreCase)))
                hart.Add($"Klasse {klasse} hat am {zielDatum:dd.MM.} in Std {zielStunde} bereits Unterricht.");
            if (tpZiel.Zellen.Any(c => c.Stunde == zielStunde && !c.IstFrei &&
                    string.Equals(c.Lehrer, lehrer, StringComparison.OrdinalIgnoreCase)))
                hart.Add($"{lehrer} unterrichtet am {zielDatum:dd.MM.} in Std {zielStunde} bereits.");
            if (hart.Count > 0) return (VerlegStufe.Hart, string.Join("\n", hart));

            // --- weiche Warnungen (Planeditor-Regeln) ---
            var weich = new List<string>();

            // Belegte Stunden der Lehrkraft am Zieltag. Liegt die Quelle am selben
            // Tag, wird die Quellstunde entfernt – sie wird ja wegverschoben und
            // darf nicht mehr mitgezählt werden (sonst Phantom-Stunde in Folge).
            var belegt = tpZiel.Zellen
                .Where(c => !c.IstFrei && string.Equals(c.Lehrer, lehrer, StringComparison.OrdinalIgnoreCase))
                .Select(c => c.Stunde).ToHashSet();
            if (selberTag) belegt.Remove(quellStunde);

            // Freier Tag geht nur bei einem Tageswechsel verloren; bei einer
            // Verschiebung innerhalb desselben Tages unterrichtet die Lehrkraft ohnehin.
            if (!selberTag && belegt.Count == 0)
                weich.Add($"{lehrer} hätte am {zielDatum:dd.MM.} sonst keinen Unterricht – ein freier Tag ginge verloren.");

            belegt.Add(zielStunde);
            if (_plan.StdFolge.TryGetValue(lehrer, out var sf) && sf.HasValue)
            {
                int run = 1;
                for (int j = zielStunde - 1; belegt.Contains(j); j--) run++;
                for (int j = zielStunde + 1; belegt.Contains(j); j++) run++;
                if (run > sf.Value)
                    weich.Add($"{lehrer} hätte {run} Stunden hintereinander (Std.Folge erlaubt {sf.Value}).");
            }
            if (weich.Count > 0) return (VerlegStufe.Weich, string.Join("\n", weich));

            return (VerlegStufe.Keiner, $"Verlegen nach {zielDatum:dd.MM.} Std {zielStunde}.");
        }

        private void VerlegeDrop(VerlegDrag d, DateTime zielDatum, int zielStunde, string klasse)
        {
            var src = d.Quelle;
            BucheVerlegung(d.QuellDatum, src.Stunde, src.UNr, src.OriginalLehrer, src.Fach, src.Klassen,
                           zielDatum, zielStunde, klasse);
        }

        /// <summary>
        /// Kernroutine (Drag&Drop UND Picker): legt eine Verlegung von
        /// (quellDatum, quellStunde) nach (zielDatum, zielStunde) an – mit harter
        /// Konfliktprüfung. Beide Hälften teilen eine VerlegungsId.
        /// </summary>
        private void BucheVerlegung(
            DateTime quellDatum, int quellStunde, int unr, string lehrer, string fach, List<string> klassen,
            DateTime zielDatum, int zielStunde, string klasse)
        {
            if (_plan == null) return;

            if (quellDatum.Date == zielDatum.Date && quellStunde == zielStunde)
            { SetzeInfo("Quelle und Ziel sind identisch."); return; }

            // Quelle muss an dem Datum normal stattfinden (strukturell – nicht umgehbar).
            var tpQuell = TagesplanBerechnung.Berechne(quellDatum, _plan, _daten.Kalender, _daten.Vertretungen);
            var quellZelle = tpQuell.Zellen.FirstOrDefault(c =>
                c.Stunde == quellStunde && c.UNr == unr &&
                string.Equals(c.OriginalLehrer, lehrer, StringComparison.OrdinalIgnoreCase));
            if (quellZelle == null || quellZelle.Status != ZellStatus.Normal)
            { SetzeInfo($"Die Quellstunde am {quellDatum:dd.MM.} ist nicht (mehr) frei verschiebbar."); return; }

            // Ziel bewerten (gekoppelt/Schultag = unmöglich; Klasse/Lehrkraft belegt
            // = hart; Std.Folge/freier Tag = weich). Wie im Planeditor sind harte UND
            // weiche Verstöße nach Rückfrage trotzdem möglich; Unmögliches nicht.
            var (stufe, text) = BewerteZiel(unr, lehrer, klasse, quellDatum, quellStunde, zielDatum, zielStunde);
            if (stufe == VerlegStufe.Unmoeglich)
            { SetzeInfo(text.Replace("\n", "   ·   ")); return; }

            if (stufe == VerlegStufe.Hart || stufe == VerlegStufe.Weich)
            {
                string kopf = stufe == VerlegStufe.Hart ? "Konflikt:" : "Hinweis:";
                var frage = $"{kopf}\n\n{text}\n\nVerlegung trotzdem durchführen?";
                var bild = stufe == VerlegStufe.Hart ? MessageBoxImage.Warning : MessageBoxImage.Question;
                if (MessageBox.Show(frage, "Verlegung", MessageBoxButton.OKCancel, bild) != MessageBoxResult.OK)
                { SetzeInfo("Verlegung abgebrochen."); return; }
            }

            var grund = CbGrund.SelectedItem is VertretungsGrund g ? g : VertretungsGrund.Sonstiges;
            string vid = Guid.NewGuid().ToString("N");

            var quell = new VertretungsEintrag
            {
                Datum = quellDatum.Date, Stunde = quellStunde, UNr = unr,
                Art = Vertretungsart.Verlegung, Grund = grund,
                OriginalLehrer = lehrer, Fach = fach, Klassen = new List<string>(klassen),
                VerlegungsId = vid, VerlegtNachDatum = zielDatum.Date, VerlegtNachStunde = zielStunde,
                ZaehlwertSnapshot = 0
            };
            var ziel = new VertretungsEintrag
            {
                Datum = zielDatum.Date, Stunde = zielStunde, UNr = unr,
                Art = Vertretungsart.Verlegung, Grund = grund,
                OriginalLehrer = lehrer, VertretungsLehrer = lehrer,
                Fach = fach, Klassen = new List<string>(klassen),
                VerlegungsId = vid, VerlegtVonDatum = quellDatum.Date, VerlegtVonStunde = quellStunde,
                ZaehlwertSnapshot = 0
            };

            EntferneEintraege(quellDatum, quellStunde, unr, lehrer);
            _daten.Vertretungen.Add(quell);
            _daten.Vertretungen.Add(ziel);

            Speichere();
            Zeichne();
            SetzeInfo($"Verlegt: {fach} ({klasse}) von {quellDatum:dd.MM.} Std {quellStunde} " +
                      $"nach {zielDatum:dd.MM.} Std {zielStunde}.");
        }

        // =====================================================
        //  Verlegung hierher – tagesübergreifender Picker
        // =====================================================

        private void VerlegeHierher(DateTime zielDatum, int zielStunde, string klasse)
        {
            if (_plan == null) return;

            string? zielWTag = _daten.Kalender.RasterTagFuer(zielDatum);
            var kandidaten = new List<PickKandidat>();
            foreach (var kv in _plan.Belegung)
            {
                foreach (int unr in kv.Value)
                {
                    if (!_plan.Unterrichte.TryGetValue(unr, out var teile) || teile.Count != 1) continue;
                    var t = teile[0];
                    if (!t.Klassen.Contains(klasse, StringComparer.OrdinalIgnoreCase)) continue;
                    if (string.Equals(kv.Key.WTag, zielWTag, StringComparison.OrdinalIgnoreCase) &&
                        kv.Key.Stunde == zielStunde) continue;
                    kandidaten.Add(new PickKandidat
                    {
                        WTag = kv.Key.WTag, Stunde = kv.Key.Stunde,
                        Fach = t.Fach, Lehrer = t.Lehrer, UNr = unr, Klassen = new List<string>(t.Klassen)
                    });
                }
            }

            var rang = _plan.RasterTage.Select((w, i) => (w, i))
                .ToDictionary(x => x.w, x => x.i, StringComparer.OrdinalIgnoreCase);
            kandidaten = kandidaten
                .OrderBy(k => rang.TryGetValue(k.WTag, out int r) ? r : 99)
                .ThenBy(k => k.Stunde).ThenBy(k => k.Fach, StringComparer.OrdinalIgnoreCase).ToList();

            if (kandidaten.Count == 0)
            {
                MessageBox.Show($"Für Klasse {klasse} wurden keine verschiebbaren Stunden gefunden.",
                    "Verlegung", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var (gewaehlt, quellDatum) = ZeigeVerlegungPicker(zielDatum, zielStunde, klasse, kandidaten);
            if (gewaehlt == null || quellDatum == null) return;

            string? qWTag = _daten.Kalender.RasterTagFuer(quellDatum.Value);
            if (!string.Equals(qWTag, gewaehlt.WTag, StringComparison.OrdinalIgnoreCase) ||
                !_daten.Kalender.IstSchultag(quellDatum.Value))
            { SetzeInfo($"Quell-Datum passt nicht zum Wochentag {gewaehlt.WTag} oder ist schulfrei."); return; }

            BucheVerlegung(quellDatum.Value, gewaehlt.Stunde, gewaehlt.UNr, gewaehlt.Lehrer,
                           gewaehlt.Fach, gewaehlt.Klassen, zielDatum, zielStunde, klasse);
        }

        private (PickKandidat?, DateTime?) ZeigeVerlegungPicker(
            DateTime zielDatum, int zielStunde, string klasse, List<PickKandidat> kandidaten)
        {
            var win = new Window
            {
                Title = "Verlegung hierher",
                Width = 460, Height = 440,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this, ResizeMode = ResizeMode.CanResizeWithGrip
            };

            var root = new Grid { Margin = new Thickness(12) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var kopf = new TextBlock
            {
                Text = $"Ziel: Klasse {klasse}, {zielDatum:ddd dd.MM.yyyy} Std {zielStunde}\n" +
                       "Welche Stunde der Klasse soll hierher verlegt werden?",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8)
            };
            Grid.SetRow(kopf, 0); root.Children.Add(kopf);

            var liste = new ListBox { Margin = new Thickness(0, 0, 0, 8) };
            foreach (var k in kandidaten) liste.Items.Add(new ListBoxItem { Content = k.Anzeige, Tag = k });
            Grid.SetRow(liste, 1); root.Children.Add(liste);

            var datumZeile = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            datumZeile.Children.Add(new TextBlock { Text = "Quell-Datum:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            var dp = new DatePicker { Width = 150 };
            datumZeile.Children.Add(dp);
            var hinweis = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), Foreground = Brushes.DimGray };
            datumZeile.Children.Add(hinweis);
            Grid.SetRow(datumZeile, 2); root.Children.Add(datumZeile);

            liste.SelectionChanged += (_, __) =>
            {
                if (liste.SelectedItem is ListBoxItem it && it.Tag is PickKandidat k)
                {
                    dp.SelectedDate = NaechsterPassenderSchultag(k.WTag, zielDatum);
                    hinweis.Text = $"(Wochentag {k.WTag})";
                }
            };

            var btnZeile = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnOk = new Button { Content = "Verlegen", Width = 110, Margin = new Thickness(0, 0, 6, 0), IsDefault = true };
            var btnAbbr = new Button { Content = "Abbrechen", Width = 110, IsCancel = true };
            btnZeile.Children.Add(btnOk); btnZeile.Children.Add(btnAbbr);
            Grid.SetRow(btnZeile, 3); root.Children.Add(btnZeile);

            PickKandidat? ergebnisK = null; DateTime? ergebnisD = null;
            btnOk.Click += (_, __) =>
            {
                if (liste.SelectedItem is not ListBoxItem it || it.Tag is not PickKandidat k)
                { MessageBox.Show(win, "Bitte eine Stunde auswählen.", "Verlegung", MessageBoxButton.OK, MessageBoxImage.Information); return; }
                if (dp.SelectedDate == null)
                { MessageBox.Show(win, "Bitte ein Quell-Datum wählen.", "Verlegung", MessageBoxButton.OK, MessageBoxImage.Information); return; }
                ergebnisK = k; ergebnisD = dp.SelectedDate.Value.Date;
                win.DialogResult = true;
            };

            win.Content = root;
            if (liste.Items.Count > 0) liste.SelectedIndex = 0;
            return win.ShowDialog() == true ? (ergebnisK, ergebnisD) : (null, null);
        }

        private DateTime? NaechsterPassenderSchultag(string wtag, DateTime ab)
        {
            int idx = SchuljahrKalender.WochentagIndex(wtag);
            if (idx < 0) return null;
            for (var d = ab.Date; d <= _daten.Kalender.Ende.Date.AddDays(7); d = d.AddDays(1))
                if ((int)d.DayOfWeek == idx && _daten.Kalender.IstSchultag(d))
                    return d;
            return null;
        }

        // =====================================================
        //  Hilfsfunktionen
        // =====================================================

        private void EntferneEintraege(DateTime datum, int stunde, int unr, string orig)
        {
            var ids = _daten.Vertretungen
                .Where(v => v.Datum.Date == datum.Date && v.Stunde == stunde && v.UNr == unr &&
                            string.Equals(v.OriginalLehrer, orig, StringComparison.OrdinalIgnoreCase))
                .Select(v => v.VerlegungsId)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            _daten.Vertretungen.RemoveAll(v =>
                (v.Datum.Date == datum.Date && v.Stunde == stunde && v.UNr == unr &&
                 string.Equals(v.OriginalLehrer, orig, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(v.VerlegungsId) && ids.Contains(v.VerlegungsId)));
        }

        /// <summary>Speichert die Vertretungsdatei; false bei einem Fehler (Meldung wurde gezeigt).</summary>
        private bool Speichere()
        {
            try { VertretungsStore.Speichern(_daten, _vertretungsPfad, _plan); }   // V4b: Plan für das Blatt „Entfälle“
            catch (VertretungsdateiGeaendertException ex)
            {
                // Nachtrag V4b (Befund 1): nichts überschreiben – den Stand der Datei laden, die Änderung ist verworfen.
                NeuLaden();
                MessageBox.Show(ex.Message + "\n\nDer Vertretungseditor zeigt jetzt den Stand der Datei. Bitte die letzte Änderung " +
                    "wiederholen.", "Vertretungseditor", MessageBoxButton.OK, MessageBoxImage.Warning);
                _log?.Invoke("Vertretungseditor: nicht gespeichert – Vertretungsdatei inzwischen geändert, neu geladen.");
                return false;
            }
            catch (Exception ex)
            {
                MessageBox.Show("Fehler beim Speichern:\n\n" + ex.Message +
                    "\n\n(Häufigste Ursache: Datei ist parallel in Excel geöffnet.)",
                    "Vertretungseditor", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            _log?.Invoke($"Vertretungseditor: gespeichert ({Path.GetFileName(_vertretungsPfad)}).");

            // Partnerfenster über die geänderten Daten informieren.
            Partner?.NeuLaden();
            return true;
        }

        private void SetzeInfo(string text) => TxtInfo.Text = text;

        // =====================================================
        //  Kopplung mit dem Partnerfenster (IVertretungsFenster)
        // =====================================================

        /// <summary>
        /// Meldet die aktuelle Auswahl an das Partnerfenster. Es wird nur die
        /// GEÄNDERTE Dimension mitgeschickt (Lehrer ODER Klasse ODER nur Datum),
        /// damit das Erfassen-Fenster weiß, was es anzeigen soll.
        /// </summary>
        private void MeldeAuswahl(bool nurLehrer = false, bool nurKlasse = false)
        {
            if (_laedt || _syncLaeuft || Partner == null) return;
            var a = new VertretungsAuswahl { Datum = DpTag.SelectedDate?.Date };
            if (nurLehrer) a.Lehrer = CbLehrer.SelectedItem as string;
            else if (nurKlasse) a.Klasse = CbKlasse.SelectedItem as string;
            Partner.UebernehmeAuswahl(a);
        }

        /// <summary>Übernimmt eine Auswahl vom Partnerfenster (ohne Rückmeldung).</summary>
        public void UebernehmeAuswahl(VertretungsAuswahl a)
        {
            if (!_bereit || a == null) return;
            bool aenderung = false;
            _syncLaeuft = true;
            try
            {
                if (a.Datum != null && DpTag.SelectedDate?.Date != a.Datum.Value.Date)
                { DpTag.SelectedDate = a.Datum.Value.Date; aenderung = true; }

                if (!string.IsNullOrWhiteSpace(a.Lehrer))
                {
                    var t = CbLehrer.Items.OfType<string>()
                        .FirstOrDefault(x => string.Equals(x, a.Lehrer, StringComparison.OrdinalIgnoreCase));
                    if (t != null && !string.Equals(CbLehrer.SelectedItem as string, t, StringComparison.OrdinalIgnoreCase))
                    { CbLehrer.SelectedItem = t; aenderung = true; }
                }

                if (!string.IsNullOrWhiteSpace(a.Klasse))
                {
                    var t = CbKlasse.Items.OfType<string>()
                        .FirstOrDefault(x => string.Equals(x, a.Klasse, StringComparison.OrdinalIgnoreCase));
                    if (t != null && !string.Equals(CbKlasse.SelectedItem as string, t, StringComparison.OrdinalIgnoreCase))
                    { CbKlasse.SelectedItem = t; aenderung = true; }
                }
            }
            finally { _syncLaeuft = false; }

            if (aenderung) Zeichne();
        }

        /// <summary>Lädt die Vertretungsdaten neu aus der Datei und zeichnet neu.</summary>
        public void NeuLaden()
        {
            if (string.IsNullOrEmpty(_vertretungsPfad)) return;
            try { _daten = VertretungsStore.Laden(_vertretungsPfad); }
            catch { return; }
            _tpCache.Clear();
            _saldoCache = null;
            if (_bereit) Zeichne();
        }

        private static (string kopf, string zeile2, string zeile3) ZelltextTeile(
            TagesZelle z, bool lehrerSicht, string? bezug)
        {
            string klassen = string.Join(", ", z.Klassen);

            if (lehrerSicht)
            {
                bool istOriginal = string.Equals(z.OriginalLehrer, bezug, StringComparison.OrdinalIgnoreCase);
                bool istEffektiv = string.Equals(z.Lehrer, bezug, StringComparison.OrdinalIgnoreCase);

                string anmerkung;
                if (istOriginal && !istEffektiv && z.Status != ZellStatus.Normal)
                    anmerkung = z.Status == ZellStatus.Entfall ? "entfällt"
                              : z.Status == ZellStatus.VerlegtWeg ? z.Info
                              : $"→ {z.Lehrer}  ({z.Info})";
                else if (istEffektiv && !istOriginal)
                    anmerkung = $"für {z.OriginalLehrer}  ({z.Info})";
                else
                    anmerkung = z.Info;

                return (z.Fach, klassen, anmerkung);
            }
            else
            {
                if (z.Status == ZellStatus.Entfall) return (z.Fach, z.OriginalLehrer, "entfällt");
                if (z.Status == ZellStatus.VerlegtWeg) return ("— frei —", "", z.Info);
                return (z.Fach, z.Lehrer, z.Info);
            }
        }

        private static Brush Hintergrund(ZellStatus s) => s switch
        {
            ZellStatus.Vertreten => new SolidColorBrush(Color.FromRgb(0xC8, 0xE6, 0xC9)),
            ZellStatus.Entfall => new SolidColorBrush(Color.FromRgb(0xFF, 0xCD, 0xD2)),
            ZellStatus.VerlegtHin => new SolidColorBrush(Color.FromRgb(0xFF, 0xE0, 0xB2)),
            ZellStatus.VerlegtWeg => new SolidColorBrush(Color.FromRgb(0xFF, 0xF3, 0xE0)),
            ZellStatus.Betreuung => new SolidColorBrush(Color.FromRgb(0xBB, 0xDE, 0xFB)),
            ZellStatus.EVA => new SolidColorBrush(Color.FromRgb(0xBB, 0xDE, 0xFB)),
            ZellStatus.Zusammenlegung => new SolidColorBrush(Color.FromRgb(0xBB, 0xDE, 0xFB)),
            ZellStatus.Raumvertretung => new SolidColorBrush(Color.FromRgb(0xFF, 0xF9, 0xC4)),
            _ => Brushes.White
        };
    }
}
