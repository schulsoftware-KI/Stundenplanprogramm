using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Stundenplan_V2
{
    /// <summary>
    /// Statusfenster während „15. Minimale Änderungen“ (574): zeigt den laufenden
    /// Abschnitt mit seinem Zeitlimit, die Zeiten und die fertigen Lösungen und
    /// bietet „Abbrechen“. Der Lauf selbst rechnet in einem Hintergrund-Thread;
    /// alle Methoden hier auf dem UI-Thread aufrufen.
    /// </summary>
    public class MinimalAenderungStatusFenster : Window
    {
        private const string TitelNormal = "Minimale Änderungen …";

        private readonly TextBlock _abschnitt;
        private readonly TextBlock _zeitAbschnitt;
        private readonly TextBlock _zeitGesamt;
        private readonly TextBlock _wert;
        private readonly TextBlock _fertig;
        private readonly TextBlock _hinweis;
        private readonly Button _btnAbbrechen;

        private readonly DispatcherTimer _uhr;
        private readonly DateTime _beginn = DateTime.Now;
        private DateTime _abschnittSeit = DateTime.Now;

        private bool _abbrechend;
        private bool _laufBeendet;

        /// <summary>Wird einmal ausgelöst, wenn der Nutzer „Abbrechen“ drückt oder das Fenster schließt.</summary>
        public event Action? AbbruchGewuenscht;

        public MinimalAenderungStatusFenster(
            string? excelPfad, string ausgangsplan, int anzahlLoesungen, bool teilplan)
        {
            Title = TitelNormal;
            Width = 500;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.ToolWindow;
            Topmost = true;

            var stapel = new StackPanel { Margin = new Thickness(16) };

            TextBlock Zeile(string text, double unten = 4, bool fett = false)
            {
                var tb = new TextBlock
                {
                    Text = text,
                    TextWrapping = TextWrapping.Wrap,
                    FontWeight = fett ? FontWeights.SemiBold : FontWeights.Normal,
                    Margin = new Thickness(0, 0, 0, unten)
                };
                stapel.Children.Add(tb);
                return tb;
            }

            string dateiName = string.IsNullOrEmpty(excelPfad)
                ? "(keine Datei geladen)"
                : System.IO.Path.GetFileName(excelPfad);
            Zeile("Datei: " + dateiName, 8, fett: true).FontSize = 15;
            Zeile($"Ausgangsplan: {ausgangsplan}, gewünschte Lösungen: {anzahlLoesungen}" +
                  (teilplan ? ", Teilplan zugelassen" : ""), 10);

            _abschnitt     = Zeile("Lauf wird vorbereitet …", 4, fett: true);
            _zeitAbschnitt = Zeile("");
            _zeitGesamt    = Zeile("", 10);
            _wert          = Zeile("Bester Zielwert dieses Abschnitts: –");
            _fertig        = Zeile("Fertige Lösungen: noch keine", 8);

            _hinweis = Zeile(
                "Beim Abbrechen bleiben fertige Lösungen und der beste Plan der laufenden Suche erhalten." +
                (teilplan
                    ? " Solange der Teilplan noch Unterrichte auswählt („unterbringen“), gibt es für diese Lösung noch keinen Plan."
                    : ""), 8);
            _hinweis.Foreground = System.Windows.Media.Brushes.Gray;

            _btnAbbrechen = new Button
            {
                Content = "Abbrechen",
                Width = 120,
                Padding = new Thickness(8, 4, 8, 4),
                HorizontalAlignment = HorizontalAlignment.Right
            };
            _btnAbbrechen.Click += (s, e) => FordereAbbruchAn();
            stapel.Children.Add(_btnAbbrechen);

            Content = stapel;

            // Eigene Uhr: Der Solver meldet sich zwischen zwei Lösungen nicht, die
            // Zeitanzeige soll trotzdem weiterlaufen.
            _uhr = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _uhr.Tick += (s, e) => ZeigeZeit();
            _uhr.Start();
            ZeigeZeit();

            // Das Schließkreuz gilt als „Abbrechen“; zu geht das Fenster erst mit
            // dem Lauf (Beende).
            Closing += (s, e) =>
            {
                if (_laufBeendet) return;
                e.Cancel = true;
                FordereAbbruchAn();
            };
            Closed += (s, e) => _uhr.Stop();
        }

        public void Aktualisiere(SolverFortschritt f)
        {
            if (f == null) return;

            if (_abschnitt.Text != f.Phase)
            {
                _abschnitt.Text = f.Phase;
                _abschnittSeit = DateTime.Now;

                // Die Ursachensuche nennt Dauer und Limit je Test selbst und meldet
                // sich jede Sekunde neu – die eigene Zeile zeigte dort immer 0.
                _zeitAbschnitt.Visibility = f.Phase.StartsWith("Ursachensuche", StringComparison.Ordinal)
                    ? Visibility.Collapsed : Visibility.Visible;
                ZeigeZeit();
            }

            _wert.Text = "Bester Zielwert dieses Abschnitts: " +
                         (f.HatZielwert ? f.BesterZielwert.ToString("0") : "–");
            _fertig.Text = f.Lösungen == null || f.Lösungen.Count == 0
                ? "Fertige Lösungen: noch keine"
                : "Fertige Lösungen: " + string.Join(", ",
                    f.Lösungen.Select(l => $"{l.label} ({l.badUnits} BadUnits)"));
        }

        /// <summary>
        /// Führt eine Rückfrage so aus, dass sie sicher zu sehen ist: Das Fenster
        /// liegt sonst über allen anderen. Der Lauf wartet solange.
        /// </summary>
        public T MitRueckfrage<T>(Func<T> frage)
        {
            string hinweisVorher = _hinweis.Text;
            try
            {
                Topmost = false;
                Activate();
                Title = "Rückfrage – bitte antworten";
                _hinweis.Text = "Rückfrage offen – solange die Antwort aussteht, rechnet das Programm nicht weiter. " +
                                "Falls das Fragefenster nicht zu sehen ist: über die Taskleiste nach vorn holen.";
                return frage();
            }
            finally
            {
                Topmost = true;
                Title = TitelNormal;
                // Während der Frage kann „Abbrechen“ gedrückt worden sein.
                if (!_abbrechend) _hinweis.Text = hinweisVorher;
            }
        }

        /// <summary>Sperrt den Knopf und meldet den Abbruchwunsch (nur einmal).</summary>
        public void FordereAbbruchAn()
        {
            if (_abbrechend || _laufBeendet) return;
            _abbrechend = true;
            _btnAbbrechen.IsEnabled = false;
            _hinweis.Text = "Abbruch angefordert – der laufende Schritt wird beendet, bereits gefundene Pläne bleiben erhalten …";
            AbbruchGewuenscht?.Invoke();
        }

        /// <summary>Schließt das Fenster, wenn der Lauf zu Ende ist.</summary>
        public void Beende()
        {
            _laufBeendet = true;
            _uhr.Stop();
            Close();
        }

        private void ZeigeZeit()
        {
            _zeitAbschnitt.Text = "Dieser Abschnitt läuft seit " + Dauer(DateTime.Now - _abschnittSeit);
            _zeitGesamt.Text = "Gesamt: " + Dauer(DateTime.Now - _beginn);
        }

        private static string Dauer(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            return t.TotalHours >= 1
                ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00} h"
                : $"{t.Minutes}:{t.Seconds:00} min";
        }
    }
}
