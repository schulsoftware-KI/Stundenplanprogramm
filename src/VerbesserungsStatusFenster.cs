using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Stundenplan_V2
{
    /// <summary>
    /// Statusfenster während „14. Lösung verbessern“ (LNS-1): zeigt Start- und
    /// besten Wert, Zeit und Zahl der Versuche und bietet „Abbrechen“. Der Lauf
    /// selbst rechnet in einem Hintergrund-Thread; alle Methoden hier auf dem
    /// UI-Thread aufrufen.
    /// </summary>
    public class VerbesserungsStatusFenster : Window
    {
        private readonly TextBlock _start;
        private readonly TextBlock _bester;
        private readonly TextBlock _zuletzt;
        private readonly TextBlock _versuche;
        private readonly TextBlock _zeit;
        private readonly TextBlock _hinweis;
        private readonly Button _btnAbbrechen;

        private readonly DispatcherTimer _uhr;
        private readonly DateTime _beginn = DateTime.Now;
        private readonly TimeSpan _zeitlimit;

        private int? _besterWert;
        private DateTime? _letzteVerbesserung;
        private bool _abbrechend;
        private bool _laufBeendet;

        /// <summary>Wird einmal ausgelöst, wenn der Nutzer „Abbrechen“ drückt oder das Fenster schließt.</summary>
        public event Action? AbbruchGewuenscht;

        public VerbesserungsStatusFenster(string? excelPfad, string loesung, VerbesserungsOptionen optionen)
        {
            _zeitlimit = TimeSpan.FromSeconds(optionen.ZeitlimitSekunden);

            Title = "Lösung wird verbessert …";
            Width = 460;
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

            Zeile("Ausgangsplan: " + loesung);
            Zeile("Verfahren: " + VerfahrenText(optionen.Algorithmus));
            Zeile("Verbesserungsziel: " + ZielText(optionen.Ziel), 10);

            _start    = Zeile("Startwert: –");
            _bester   = Zeile("Bester Wert: –", 4, fett: true);
            _zuletzt  = Zeile("Letzte Verbesserung: noch keine");
            _versuche = Zeile("Versuche: 0");
            _zeit     = Zeile("", 8);

            _hinweis = Zeile("Beim Abbrechen bleibt der beste bisher gefundene Plan erhalten. " +
                             "Größerer Wert = besser.", 8);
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

            // Eigene Uhr: Eine LNS-Runde meldet sich bis zu 10 s lang nicht, die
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

        public void Aktualisiere(VerbesserungsFortschritt f)
        {
            if (f == null) return;

            _start.Text = "Startwert: " + f.StartWert;
            int plus = f.BesterWert - f.StartWert;
            _bester.Text = "Bester Wert: " + f.BesterWert + (plus > 0 ? $"  (+{plus})" : "");
            _versuche.Text = "Versuche: " + f.Iterationen.ToString("N0");

            if (f.BesterWert > (_besterWert ?? f.StartWert))
                _letzteVerbesserung = DateTime.Now;
            _besterWert = f.BesterWert;
        }

        /// <summary>Sperrt den Knopf und meldet den Abbruchwunsch (nur einmal).</summary>
        public void FordereAbbruchAn()
        {
            if (_abbrechend || _laufBeendet) return;
            _abbrechend = true;
            _btnAbbrechen.IsEnabled = false;
            _hinweis.Text = "Abbruch angefordert – der Lauf wird beendet, der beste bisher gefundene Plan bleibt erhalten …";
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
            var vergangen = DateTime.Now - _beginn;
            _zeit.Text = $"Zeit: {Dauer(vergangen)} von {Dauer(_zeitlimit)}";
            if (_letzteVerbesserung is DateTime zuletzt)
                _zuletzt.Text = "Letzte Verbesserung: vor " + Dauer(DateTime.Now - zuletzt);
            if (vergangen > _zeitlimit && !_abbrechend)
                _hinweis.Text = "Zeitlimit erreicht – die letzte Runde wird noch beendet …";
        }

        private static string Dauer(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            return t.TotalHours >= 1
                ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00} h"
                : $"{t.Minutes}:{t.Seconds:00} min";
        }

        private static string VerfahrenText(VerbesserungsAlgorithmus a) => a switch
        {
            VerbesserungsAlgorithmus.HillClimbing            => "Hill Climbing",
            VerbesserungsAlgorithmus.SimulatedAnnealing      => "Simulated Annealing",
            VerbesserungsAlgorithmus.LargeNeighborhoodSearch => "Large Neighborhood Search (LNS)",
            _ => a.ToString()
        };

        private static string ZielText(VerbesserungsZiel z) => z switch
        {
            VerbesserungsZiel.Gesamt             => "Gesamtqualität",
            VerbesserungsZiel.Hohlstunden        => "Hohlstunden minimieren",
            VerbesserungsZiel.SpäteDoppelstunden => "Späte Doppelstunden reduzieren",
            VerbesserungsZiel.SpätePädEinheiten  => "Späte pädagogische Einheiten reduzieren",
            VerbesserungsZiel.Einzelstunden      => "Einzelstunden reduzieren",
            VerbesserungsZiel.HauptfachSpät      => "Hauptfach (D,E,M,F) nicht zu spät",
            _ => z.ToString()
        };
    }
}
