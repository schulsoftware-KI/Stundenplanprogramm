using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using ClosedXML.Excel;

namespace Stundenplan_V2
{
    /// <summary>
    /// Liest die komplette Tabelle "PM" (Spalte A = Parameter-Beschriftung,
    /// Spalte B = Wert) ein und macht Spalte B direkt in einer Tabelle
    /// bearbeitbar. "Speichern und schließen" schreibt alle Werte zurück in die
    /// Excel-Datei, stößt danach — wie jeder andere Schreibvorgang im Programm —
    /// über den übergebenen Callback ein automatisches Neuladen der Excel-Daten
    /// an, damit z.B. die Solver-Parameter sofort aktuell sind, und schließt
    /// das Fenster.
    ///
    /// Bewusst KEIN "Schließen"-Button: Änderungen werden nie verworfen, der
    /// einzige reguläre Weg aus dem Dialog ist das Speichern. Das X in der
    /// Titelleiste bleibt als Notausgang erhalten. Im Fehlerfall (Sheet "PM"
    /// fehlt, Datei durch Excel gesperrt) bleibt das Fenster offen, damit die
    /// Eingaben nicht verlorengehen.
    /// </summary>
    public partial class PMParameterDialog : Window
    {
        public class PMZeile : INotifyPropertyChanged
        {
            public int ExcelZeile { get; set; }
            // Zeile gibt es in der Datei noch nicht; sie entsteht erst beim Speichern.
            public bool Neu { get; set; }
            public string Beschriftung { get; set; } = "";

            private string _wert = "";
            public string Wert
            {
                get => _wert;
                set
                {
                    if (_wert == value) return;
                    _wert = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Wert)));
                }
            }

            // Spalte C: reine Bemerkung/Dokumentation. Wird beim Einlesen der
            // Excel-Datei nicht ausgewertet, hier nur zur Bearbeitung gehalten.
            private string _bemerkung = "";
            public string Bemerkung
            {
                get => _bemerkung;
                set
                {
                    if (_bemerkung == value) return;
                    _bemerkung = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Bemerkung)));
                }
            }

            public event PropertyChangedEventHandler PropertyChanged;
        }

        private readonly string _excelPfad;
        private readonly Action _nachSpeichernReload;
        public ObservableCollection<PMZeile> Zeilen { get; } = new();

        public PMParameterDialog(string excelPfad, Action nachSpeichernReload)
        {
            InitializeComponent();
            _excelPfad = excelPfad;
            _nachSpeichernReload = nachSpeichernReload;

            LadeZeilen();
            DgParameter.ItemsSource = Zeilen;
        }

        private void LadeZeilen()
        {
            Zeilen.Clear();
            try
            {
                using var wb = new XLWorkbook(_excelPfad);
                if (!wb.Worksheets.TryGetWorksheet("PM", out var sheet))
                {
                    MessageBox.Show("Tabelle 'PM' wurde in der Excel-Datei nicht gefunden.",
                        "Hinweis", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                foreach (var row in sheet.RangeUsed()?.RowsUsed() ?? System.Linq.Enumerable.Empty<IXLRangeRow>())
                {
                    string beschriftung = row.Cell(1).GetString().Trim();
                    if (beschriftung.Length == 0) continue; // Zeilen ohne Beschriftung überspringen

                    Zeilen.Add(new PMZeile
                    {
                        ExcelZeile = row.RowNumber(),
                        Beschriftung = beschriftung,
                        Wert = row.Cell(2).GetString().Trim(),
                        Bemerkung = row.Cell(3).GetString().Trim()
                    });
                }

                int letzteZeile = ErgänzeBereitschaft(sheet.LastRowUsed()?.RowNumber() ?? 0);
                ErgänzeKeinUnterricht(letzteZeile);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Konnte 'PM' nicht lesen: " + ex.Message,
                    "Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // Ältere Dateien kennen die Zeilen für die Bereitschaften in der 1. Stunde
        // nicht. Sie erscheinen hier am Ende und kommen mit „Speichern“ in die Datei.
        // Ohne Zahl in der ersten Zeile bleibt die Vorgabe aus.
        // Rückgabe: die letzte belegte Zeile danach.
        private int ErgänzeBereitschaft(int letzteZeile)
        {
            foreach (var z in Zeilen)
                if (z.Beschriftung.IndexOf("bereitschaft", StringComparison.OrdinalIgnoreCase) >= 0) return letzteZeile;

            var neu = new (string beschriftung, string wert, string bemerkung)[]
            {
                ("Bereitschaften 1. Stunde", "",
                 "so viele Lehrkräfte mit UV oder Vber je Tag in der 1. Stunde: eine Zahl (3) oder Mo–Fr (3,3,2,3,3); leer = aus"),
                ("Bereitschaften 1. Stunde hart", "nein", "ja = die Zahl darf nie unterschritten werden"),
                ("Strafe fehlende Bereitschaft", Bereitschaft.StandardStrafeFehlt.ToString(), "je fehlender, nur bei hart = nein"),
                ("Strafe überzählige Bereitschaft", Bereitschaft.StandardStrafeÜber.ToString(), "je Bereitschaft über der Zahl"),
                ("Strafe Vber statt UV", Bereitschaft.StandardStrafeVber.ToString(), "je Platz bis zur Zahl, den nicht UV füllt (bevorzugt UV)"),
                ("Höchstzahl Vber 1. Stunde je Lehrkraft", "1", "pro Woche; leer = keine Grenze"),
            };
            int zeile = letzteZeile + 1;   // eine Leerzeile Abstand
            foreach (var (beschriftung, wert, bemerkung) in neu)
                Zeilen.Add(new PMZeile
                {
                    ExcelZeile = ++zeile, Neu = true,
                    Beschriftung = beschriftung, Wert = wert, Bemerkung = bemerkung
                });
            return zeile;
        }

        // Ebenso die Zeile „Fächer, die nicht als Unterricht zählen“, vorbelegt mit
        // dem, was ohne die Zeile gilt.
        private void ErgänzeKeinUnterricht(int letzteZeile)
        {
            foreach (var z in Zeilen)
                if (z.Beschriftung.IndexOf("als unterricht", StringComparison.OrdinalIgnoreCase) >= 0) return;

            Zeilen.Add(new PMZeile
            {
                ExcelZeile = letzteZeile + 1, Neu = true,
                Beschriftung = VberErsteStunde.PmZeile, Wert = VberErsteStunde.PmStandard,
                Bemerkung = "Vber in der 1. Stunde ist nur erlaubt, wenn die Lehrkraft in der 2. Stunde Unterricht hat; diese Fächer " +
                            "genügen dafür nicht. Mit Komma trennen, PSF gilt auch für PSF1, PSF2 …; ohne UV in der Liste zählt UV als Unterricht; Vber gilt immer"
            });
        }

        private void BtnSpeichern_Click(object sender, RoutedEventArgs e)
        {
            // Läuft noch eine Zellbearbeitung, steht der zuletzt getippte Wert
            // dank UpdateSourceTrigger=PropertyChanged zwar schon im PMZeile-
            // Objekt; da das Fenster gleich zugeht, wird die Bearbeitung hier
            // trotzdem sauber abgeschlossen, statt sich darauf zu verlassen.
            DgParameter.CommitEdit(DataGridEditingUnit.Row, true);

            // Validierung: NUR "Anzahl Lösungen ohne Tausch" muss eine ganze Zahl
            // > 0 sein. Steht dort etwas anderes (0, leer, nicht-numerisch), wird
            // eine gefundene Lösung sonst verworfen und fälschlich "keine Lösung
            // gefunden" gemeldet. "Anzahl Lösungen mit Tausch" darf dagegen 0 sein
            // (= Phase 2 / Tauschsuche bewusst überspringen) und wird hier nicht
            // geprüft. Warnung anzeigen und Speichern abbrechen.
            var ungültigeAnzahl = new System.Collections.Generic.List<string>();
            foreach (var z in Zeilen)
            {
                // Genau die Zeile treffen, die der ExcelLoader als "Anzahl
                // Lösungen ohne Tausch" liest (dort: label.Contains("ohne tausch")).
                string b = (z.Beschriftung ?? "").ToLower();
                bool istAnzahlOhneTausch = b.Contains("ohne tausch");
                if (!istAnzahlOhneTausch) continue;

                if (!int.TryParse((z.Wert ?? "").Trim(), out int v) || v <= 0)
                    ungültigeAnzahl.Add(z.Beschriftung);
            }
            if (ungültigeAnzahl.Count > 0)
            {
                MessageBox.Show(
                    "Anzahl Lösungen ohne Tausch muss eine ganze Zahl größer als 0 sein.\n\n" +
                    "Bitte korrigieren:\n• " + string.Join("\n• ", ungültigeAnzahl),
                    "Ungültiger Wert", MessageBoxButton.OK, MessageBoxImage.Warning);
                return; // Fenster offen lassen, nicht speichern
            }

            try
            {
                using var wb = new XLWorkbook(_excelPfad);
                if (!wb.Worksheets.TryGetWorksheet("PM", out var sheet))
                {
                    MessageBox.Show("Tabelle 'PM' wurde in der Excel-Datei nicht gefunden.",
                        "Hinweis", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                foreach (var z in Zeilen)
                {
                    if (z.Neu) sheet.Cell(z.ExcelZeile, 1).Value = z.Beschriftung;
                    sheet.Cell(z.ExcelZeile, 2).Value = z.Wert;
                    sheet.Cell(z.ExcelZeile, 3).Value = z.Bemerkung;
                }

                wb.Save();
            }
            catch (Exception ex)
            {
                // Fenster bewusst offen lassen: die Eingaben sind noch nicht in
                // der Datei und wären beim Schließen verloren.
                MessageBox.Show("Fehler beim Speichern: " + ex.Message,
                    "Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            // Wie bei jedem anderen Schreibvorgang: Excel-Daten sofort neu
            // einlesen, damit z.B. der nächste Solverlauf die neuen
            // Parameterwerte auch tatsächlich verwendet. Die Erfolgsmeldung
            // schreibt der Aufrufer (MainWindow) ins Log-Fenster — eine
            // MessageBox wäre hier nur ein zusätzlicher Klick.
            _nachSpeichernReload?.Invoke();

            Close();
        }
    }
}
