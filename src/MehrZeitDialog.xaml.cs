using System;
using System.Windows;

namespace Stundenplan_V2
{
    /// <summary>
    /// Rückfrage der Ursachensuche: Ein Auslass-Test ist im Zeitlimit
    /// unentschieden geblieben. Der Nutzer gibt eine neue Laufzeit für diesen
    /// Test ein, überspringt ihn oder schaltet weitere Rückfragen ab (551–554).
    /// Schließen über [X] oder Esc zählt als „Überspringen“.
    /// </summary>
    public partial class MehrZeitDialog : Window
    {
        /// <summary>Neue Laufzeit in Sekunden; 0 = Test überspringen.</summary>
        private int _sekunden;

        /// <summary>Bei weiteren Tests nicht mehr fragen.</summary>
        private bool _nichtMehrFragen;

        private MehrZeitDialog(string test, int bisherSekunden, bool abbrechbar)
        {
            InitializeComponent();

            LblTest.Text = test;
            LblStand.Text = $"Nach {bisherSekunden} s ist nicht entschieden, ob der Plan ohne diese " +
                            "Vorgabe lösbar ist. Soll der Test mehr Laufzeit bekommen?";
            LblBereich.Text = $"{StundenplanEngine.MehrZeitMinSekunden} bis {StundenplanEngine.MehrZeitMaxSekunden}";
            LblHinweis.Text =
                "Der Test beginnt mit der neuen Laufzeit von vorn. Sie gilt nur für diesen Test. " +
                "Überspringen: Der Test bleibt unentschieden, die Suche geht mit dem nächsten weiter." +
                (abbrechbar
                    ? "\nDie Rechnung lässt sich im Suchfenster jederzeit über „Abbrechen“ beenden."
                    : "\nDas Programm reagiert während der Rechnung nicht, der Test lässt sich hier nicht vorzeitig abbrechen.");

            // Vorgabe: doppelte bisherige Zeit.
            int vorgabe = (int)Math.Min((long)bisherSekunden * 2, StundenplanEngine.MehrZeitMaxSekunden);
            TxtSekunden.Text = Math.Max(vorgabe, StundenplanEngine.MehrZeitMinSekunden).ToString();

            Loaded += (s, e) =>
            {
                TxtSekunden.Focus();
                TxtSekunden.SelectAll();
            };
        }

        /// <summary>
        /// Zeigt die Rückfrage und liefert die Antwort im Format von
        /// StundenplanEngine.MehrZeitRückfrage. Auf dem UI-Thread aufrufen.
        /// </summary>
        public static (int sekunden, bool nichtMehrFragen) Frage(
            Window besitzer, string test, int bisherSekunden, bool abbrechbar)
        {
            var dialog = new MehrZeitDialog(test, bisherSekunden, abbrechbar) { Owner = besitzer };
            dialog.ShowDialog();
            return (dialog._sekunden, dialog._nichtMehrFragen);
        }

        private void BtnWeiterrechnen_Click(object sender, RoutedEventArgs e)
        {
            if (!int.TryParse(TxtSekunden.Text.Trim(), out int sekunden) ||
                sekunden < StundenplanEngine.MehrZeitMinSekunden ||
                sekunden > StundenplanEngine.MehrZeitMaxSekunden)
            {
                LblFehler.Text = $"Bitte eine ganze Zahl von {StundenplanEngine.MehrZeitMinSekunden} " +
                                 $"bis {StundenplanEngine.MehrZeitMaxSekunden} eingeben.";
                LblFehler.Visibility = Visibility.Visible;
                TxtSekunden.Focus();
                TxtSekunden.SelectAll();
                return;
            }

            _sekunden = sekunden;
            DialogResult = true;
        }

        private void BtnOhneRueckfrage_Click(object sender, RoutedEventArgs e)
        {
            _nichtMehrFragen = true;
            DialogResult = true;
        }
    }
}
