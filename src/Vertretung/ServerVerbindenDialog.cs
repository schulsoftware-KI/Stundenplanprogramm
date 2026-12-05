#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Stundenplan_V2.Vertretung
{
    // =====================================================================
    //  ServerVerbindenDialog – PB-2 (Entscheidung 302), EB-2 (401–406):
    //  „Server verbinden…“ (Vertretungseditor, SchILD- und Untis-Fenster).
    //
    //  - Links die Liste frei benannter Verbindungen (höchstens 10) mit Marke der
    //    gemerkten Betriebsart, eine aktiv; „Neu…“, „Umbenennen…“, „Entfernen…“.
    //  - Rechts die gewählte Verbindung: Adresse, Schlüssel verdeckt (leer = der
    //    gespeicherte bleibt), Stand und Datei des Schlüssels, Betriebsart „zuletzt
    //    festgestellt am …“, „Verbindung testen“, „Schlüssel entfernen“, „Diese
    //    Verbindung benutzen“.
    //  - „Verbindung testen“: 1. Lebenszeichen (ohne Schlüssel), 2. Name der
    //    Schule (ohne Schlüssel), 3. Schlüssel über api/schild/status, 4.
    //    Betriebsart – sie wird gemerkt (mit OK gespeichert); ein Wechsel steht als
    //    eigene Zeile da, im Echtbetrieb auch der Stand der Freigabe. Der
    //    Schlüssel geht erst hinaus, wenn 1. geklappt hat. Das Ergebnis wird
    //    geleert, sobald Adresse oder Schlüssel sich ändern (PB-2 Befund c, 406).
    //  - OK speichert nur Gültiges; nur die aktive braucht Adresse und Schlüssel.
    //    Abbrechen speichert nichts – auch keine Schlüssel, keine Umbenennung.
    //  - Schlüssel mit DPAPI je Verbindung (PushSchluessel, push_<kurzform>.dat),
    //    an die Adresse gebunden. Umbenennen nimmt die Datei auf Wunsch mit;
    //    Entfernen fragt, ob auch der Schlüssel gelöscht wird (Standard: nein).
    //  - Quelle der Vertretungen (Vertretungsmodul | Untis) wie bisher.
    //  Programmatisch gebaut (keine XAML-Datei).
    // =====================================================================
    public static class ServerVerbindenDialog
    {
        private static readonly HttpClient TestHttp = OnlineVerbindung.NeuerClient(TimeSpan.FromSeconds(10));

        /// <summary>Ergebnis von „Verbindung testen“.</summary>
        public sealed class TestErgebnis
        {
            /// <summary>0 = in Ordnung, 1 = Hinweis, 2 = Fehler.</summary>
            public int Stufe { get; init; }
            public string Text { get; init; } = "";
            /// <summary>Festgestellte Betriebsart (nur mit gültigem Schlüssel), sonst null.</summary>
            public string? Betriebsart { get; init; }
        }

        /// <summary>Eine Verbindung im Fenster (wird erst mit „OK“ gespeichert).</summary>
        private sealed class Eintrag
        {
            /// <summary>Name in der Datei (null = in diesem Fenster neu angelegt).</summary>
            public string? Ursprung;
            public string Name = "";
            public string Adresse = "";
            /// <summary>Adresse, für die die gemerkte Betriebsart gilt.</summary>
            public string AdresseGemerkt = "";
            public string Betriebsart = "";
            public DateTime? GeprueftAm;
            /// <summary>In diesem Fenster getestet (die nächste Sendung braucht keine eigene Prüfung).</summary>
            public bool Getestet;
            /// <summary>Neu eingegebener Schlüssel (nur im Speicher, nie angezeigt).</summary>
            public string Eingabe = "";
            public bool Entfernen;
            /// <summary>Unter diesem Namen liegt die Schlüsseldatei, die (noch) gilt.</summary>
            public string SchluesselName = "";
            /// <summary>Umbenennen: Schlüsseldatei des Ursprungs mit „OK“ zum neuen Namen umziehen.</summary>
            public bool Mitnehmen;
            public bool ErsetzeZiel;
            public PushSchluessel.Eintrag? Gespeichert;
            public string? LadeFehler;
            public string TestText = "";
            public int TestStufe = -1;

            public bool IstLokal => OnlineSync.IstLokaleAdresse(Adresse);
            public bool DateiDa => PushSchluessel.Vorhanden(SchluesselName);
            public string BetriebsartGueltig => OnlineSync.GleicheAdresse(AdresseGemerkt, Adresse) ? Betriebsart : "";

            public void LadeSchluessel() => Gespeichert = PushSchluessel.Laden(SchluesselName, out LadeFehler);
        }

        /// <summary>In diesem Fenster entfernte Verbindung aus der Datei.</summary>
        private sealed class Entfernt
        {
            public string Name = "";
            public bool SchluesselLoeschen;
        }

        /// <summary>Zeigt das Fenster; true = gespeichert.</summary>
        public static bool Zeigen(Window owner, string ordner)
        {
            var einst = OnlineSync.LadeEinstellungen(ordner);
            var liste = einst.Verbindungen.Select(v => new Eintrag
            {
                Ursprung = v.Name, Name = v.Name, Adresse = v.Adresse, AdresseGemerkt = v.Adresse,
                Betriebsart = v.Betriebsart, GeprueftAm = v.GeprueftAm, SchluesselName = v.Name
            }).ToList();
            if (liste.Count == 0)
                liste.Add(new Eintrag
                {
                    Name = OnlineEinstellungen.Entwicklung, Adresse = OnlineEinstellungen.EntwicklungAdresse,
                    SchluesselName = OnlineEinstellungen.Entwicklung
                });
            foreach (var e in liste)
            {
                if (e.Adresse.Length == 0 && e.Name == OnlineEinstellungen.Entwicklung) e.Adresse = OnlineEinstellungen.EntwicklungAdresse;
                e.LadeSchluessel();
            }
            var entfernt = new List<Entfernt>();
            string aktiv = einst.Eintrag(einst.Verbindung)?.Name ?? liste[0].Name;
            Eintrag sel = liste.FirstOrDefault(x => x.Name == aktiv) ?? liste[0];
            bool laden = false;

            var win = new Window
            {
                Title = "Server verbinden",
                Width = 940,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = owner,
                ResizeMode = ResizeMode.NoResize
            };

            var wurzel = new StackPanel { Margin = new Thickness(14) };
            wurzel.Children.Add(new TextBlock
            {
                Text = "Wohin veröffentlicht der Desktop (Grundplan, Vertretungen, Untis, SchILD-Import und Rückweg)? Eine " +
                       "Verbindung ist aktiv. Namen frei wählbar (z. B. „Entwicklung“, „Testserver“, „Testserver 2“). Die " +
                       "Schlüssel werden verschlüsselt für diesen Windows-Benutzer gespeichert – nicht in vertretung_online.json " +
                       "und nicht in OneDrive. Die Betriebsart (Entwicklung, Probebetrieb, Echtbetrieb) merkt sich der Desktop je " +
                       "Verbindung aus „Verbindung testen“ und prüft sie vor dem Senden.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });

            // ---- links: Liste ----
            var haupt = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            haupt.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
            haupt.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            haupt.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var links = new StackPanel();
            links.Children.Add(new TextBlock { Text = "Verbindungen:", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
            var lb = new ListBox { Height = 270 };
            links.Children.Add(lb);
            var listKnoepfe = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            var btnNeu = new Button { Content = "Neu…", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 0, 6, 0) };
            var btnUmbenennen = new Button { Content = "Umbenennen…", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 0, 6, 0) };
            var btnWeg = new Button { Content = "Entfernen…", Padding = new Thickness(10, 2, 10, 2) };
            listKnoepfe.Children.Add(btnNeu);
            listKnoepfe.Children.Add(btnUmbenennen);
            listKnoepfe.Children.Add(btnWeg);
            links.Children.Add(listKnoepfe);
            Grid.SetColumn(links, 0);
            haupt.Children.Add(links);

            // ---- rechts: gewählte Verbindung ----
            var rahmen = new GroupBox();
            var kopf = new TextBlock { FontWeight = FontWeights.SemiBold };
            rahmen.Header = kopf;
            var grid = new Grid { Margin = new Thickness(6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < 7; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            void Setze(UIElement el, int zeile, int spalte)
            {
                Grid.SetRow(el, zeile);
                Grid.SetColumn(el, spalte);
                grid.Children.Add(el);
            }

            Setze(new TextBlock { Text = "Adresse:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 10, 4) }, 0, 0);
            var txtAdresse = new TextBox { Margin = new Thickness(0, 4, 0, 4) };
            Setze(txtAdresse, 0, 1);
            Setze(new TextBlock { Text = "Schlüssel:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 10, 4) }, 1, 0);
            var pw = new PasswordBox { Margin = new Thickness(0, 4, 0, 0) };
            Setze(pw, 1, 1);
            var txtStand = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
            Setze(txtStand, 2, 1);
            var txtDatei = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0, 0, 0, 4) };
            Setze(txtDatei, 3, 1);
            Setze(new TextBlock { Text = "Betriebsart:", VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 10, 4) }, 4, 0);
            var txtBetrieb = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6) };
            Setze(txtBetrieb, 4, 1);

            var leiste = new WrapPanel { Margin = new Thickness(0, 2, 0, 2) };
            var btnTest = new Button { Content = "Verbindung testen", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 0, 8, 4) };
            var btnSchlWeg = new Button { Content = "Schlüssel entfernen", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 0, 8, 4) };
            var btnBenutzen = new Button { Content = "Diese Verbindung benutzen", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 0, 0, 4) };
            leiste.Children.Add(btnTest);
            leiste.Children.Add(btnSchlWeg);
            leiste.Children.Add(btnBenutzen);
            Setze(leiste, 5, 1);
            var txtTest = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            Setze(txtTest, 6, 1);
            rahmen.Content = grid;
            Grid.SetColumn(rahmen, 2);
            haupt.Children.Add(rahmen);
            wurzel.Children.Add(haupt);

            // U-1b (Entscheidung 120): eine Quelle je Tag – Vertretungsmodul oder Untis (wie bisher).
            var quelle = new GroupBox { Header = "Vertretungen kommen aus", Margin = new Thickness(0, 4, 0, 8) };
            var qPanel = new StackPanel { Margin = new Thickness(6) };
            var rbModul = new RadioButton
            {
                Content = "Vertretungsmodul (Vertretungseditor, „Vertretung erfassen“)", GroupName = "quelle",
                IsChecked = !einst.QuelleIstUntis, Margin = new Thickness(0, 0, 0, 2)
            };
            var rbUntis = new RadioButton
            {
                Content = "Untis (Datei GPU014.TXT, Knopf „Untis-Vertretungen…“)", GroupName = "quelle",
                IsChecked = einst.QuelleIstUntis
            };
            qPanel.Children.Add(rbModul);
            qPanel.Children.Add(rbUntis);
            qPanel.Children.Add(new TextBlock
            {
                Text = "Bei „Untis“ fragt „Online veröffentlichen“ nach, bevor ein Tag aus dem Vertretungsmodul die " +
                       "Untis-Vertretungen in der App ersetzt.",
                Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0)
            });
            quelle.Content = qPanel;
            wurzel.Children.Add(quelle);

            wurzel.Children.Add(OrtZeile("Gespeichert in:", OnlineSync.EinstellungsPfad(ordner), ordner, out _));
            wurzel.Children.Add(OrtZeile("Schlüssel in:", PushSchluessel.Ordner, PushSchluessel.Ordner, out var txtOrtSchluessel));
            // Liegt neben dem Programm noch eine weitere Datei, wird sie NICHT benutzt (wie bisher).
            try
            {
                string neben = Path.Combine(AppContext.BaseDirectory, "vertretung_online.json");
                if (File.Exists(neben) && !string.Equals(Path.GetFullPath(neben), Path.GetFullPath(OnlineSync.EinstellungsPfad(ordner)),
                        StringComparison.OrdinalIgnoreCase))
                    wurzel.Children.Add(new TextBlock
                    {
                        Text = "Hinweis: Neben dem Programm liegt eine weitere vertretung_online.json – sie wird nicht benutzt.",
                        Foreground = Brushes.DarkOrange, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0)
                    });
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException
                                       or UnauthorizedAccessException) { /* nur Hinweis */ }

            var knoepfe = new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            var ok = new Button { Content = "OK", Width = 90, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
            var abbrechen = new Button { Content = "Abbrechen", Width = 90, IsCancel = true };
            knoepfe.Children.Add(ok);
            knoepfe.Children.Add(abbrechen);
            wurzel.Children.Add(knoepfe);
            win.Content = wurzel;

            // =====================================================
            //  Anzeige
            // =====================================================

            void ListeZeigen()
            {
                laden = true;
                try
                {
                    lb.Items.Clear();
                    foreach (var e in liste)
                    {
                        bool istAktiv = e.Name == aktiv;
                        string b = e.BetriebsartGueltig;
                        var zeileKopf = new StackPanel { Orientation = Orientation.Horizontal };
                        zeileKopf.Children.Add(new TextBlock
                        {
                            Text = e.Name, FontWeight = istAktiv ? FontWeights.Bold : FontWeights.Normal,
                            VerticalAlignment = VerticalAlignment.Center
                        });
                        zeileKopf.Children.Add(new Border
                        {
                            Background = OnlineSync.MarkeFarbe(b), CornerRadius = new CornerRadius(2),
                            Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                            Child = new TextBlock
                            {
                                Text = b.Length > 0 ? b : "unbekannt", Foreground = Brushes.White, FontSize = 11,
                                FontWeight = b == OnlineEinstellungen.BetriebEcht ? FontWeights.Bold : FontWeights.Normal
                            }
                        });
                        if (istAktiv)
                            zeileKopf.Children.Add(new TextBlock
                            {
                                Text = "  ● aktiv", FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center
                            });
                        var p = new StackPanel { Margin = new Thickness(2, 2, 2, 4) };
                        p.Children.Add(zeileKopf);
                        p.Children.Add(new TextBlock
                        {
                            Text = e.Adresse.Length > 0 ? e.Adresse : "(keine Adresse)", Foreground = Brushes.DimGray, FontSize = 11,
                            TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 270
                        });
                        lb.Items.Add(new ListBoxItem { Content = p, Tag = e });
                    }
                    lb.SelectedIndex = liste.IndexOf(sel);
                }
                finally { laden = false; }
            }

            void ZeigeStand()
            {
                string text;
                Brush farbe = Brushes.DimGray;
                string adr = sel.Adresse;
                if (sel.Eingabe.Length > 0)
                    text = "neu eingegeben – wird mit „OK“ gespeichert (für diese Adresse)";
                else if (sel.Entfernen)
                {
                    text = sel.IstLokal ? "wird mit „OK“ entfernt – danach gilt der Standard der Entwicklung (lokale Adresse)"
                                        : "wird mit „OK“ entfernt";
                    farbe = Brushes.DarkOrange;
                }
                else if (sel.Gespeichert != null)
                {
                    if (OnlineSync.GleicheAdresse(sel.Gespeichert.Adresse, adr))
                        text = (PushSchluessel.StandText(sel.Gespeichert) ?? "gespeichert") + " – leer lassen, um ihn zu behalten";
                    else
                    {
                        text = $"gespeichert für {sel.Gespeichert.Adresse} – für diese Adresse bitte neu eingeben (bzw. eine " +
                               "Verbindung mit eigenem Namen anlegen)";
                        farbe = Brushes.DarkOrange;
                    }
                }
                else if (sel.LadeFehler != null && sel.DateiDa)
                {
                    text = sel.LadeFehler;
                    farbe = Brushes.DarkOrange;
                }
                else if (sel.IstLokal)
                    text = "Standard der Entwicklung (CHANGE-ME-dev-key, wie in appsettings.json – nur für lokale Adressen)";
                else
                {
                    text = "kein Schlüssel gespeichert – den Push-Schlüssel des Servers einfügen (auf dem Server: „vertretung schluessel“)";
                    farbe = Brushes.DarkOrange;
                }
                txtStand.Text = text;
                txtStand.Foreground = farbe;
                string datei = PushSchluessel.DateiName(sel.Name);
                txtDatei.Text = sel.Mitnehmen && sel.Ursprung != null
                    ? $"Schlüsseldatei: {PushSchluessel.DateiName(sel.Ursprung)} → mit „OK“ umbenannt zu {datei}"
                    : $"Schlüsseldatei: {datei} (gilt für alle Plandatei-Ordner dieses Windows-Benutzers mit einer Verbindung „{sel.Name}“)";
                txtOrtSchluessel.Text = Path.Combine(PushSchluessel.Ordner, datei);
                txtOrtSchluessel.ToolTip = txtOrtSchluessel.Text;
                btnSchlWeg.IsEnabled = !sel.Entfernen && (sel.DateiDa || sel.Eingabe.Length > 0);
            }

            void ZeigeBetriebsart()
            {
                string b = sel.BetriebsartGueltig;
                txtBetrieb.FontWeight = FontWeights.Normal;
                if (b.Length > 0)
                {
                    txtBetrieb.Text = $"{b} – zuletzt {OnlineSync.FestgestelltText(sel.GeprueftAm)}" +
                                      (b == OnlineEinstellungen.BetriebEcht ? " – ECHTBETRIEB: echte Lehrkräfte, Schüler und Eltern" : "");
                    txtBetrieb.Foreground = OnlineSync.MarkeFarbe(b);
                    if (b == OnlineEinstellungen.BetriebEcht) txtBetrieb.FontWeight = FontWeights.Bold;
                }
                else if (sel.Betriebsart.Length > 0)
                {
                    txtBetrieb.Text = $"{sel.Betriebsart} galt für {sel.AdresseGemerkt} – für die neue Adresse „Verbindung testen“";
                    txtBetrieb.Foreground = Brushes.DarkOrange;
                }
                else
                {
                    txtBetrieb.Text = "noch nicht festgestellt – „Verbindung testen“";
                    txtBetrieb.Foreground = Brushes.DarkOrange;
                }
            }

            void ZeigeTest()
            {
                txtTest.Text = sel.TestText;
                txtTest.Foreground = sel.TestStufe switch
                {
                    0 => Brushes.DarkGreen,
                    1 => Brushes.DarkOrange,
                    2 => Brushes.Firebrick,
                    _ => Brushes.DimGray
                };
            }

            void ZeigeEintrag()
            {
                laden = true;
                try
                {
                    kopf.Text = sel.Name + (sel.Name == aktiv ? " – aktiv" : "");
                    txtAdresse.Text = sel.Adresse;
                    pw.Password = sel.Eingabe;
                }
                finally { laden = false; }
                ZeigeStand();
                ZeigeBetriebsart();
                ZeigeTest();
                btnBenutzen.IsEnabled = sel.Name != aktiv;
                btnWeg.IsEnabled = sel.Name != aktiv;
                btnNeu.IsEnabled = liste.Count < OnlineEinstellungen.MaxVerbindungen;
            }

            void TestLeeren()
            {
                sel.TestText = "";
                sel.TestStufe = -1;
                ZeigeTest();
            }

            // =====================================================
            //  Ereignisse
            // =====================================================

            lb.SelectionChanged += (_, __) =>
            {
                if (laden || lb.SelectedItem is not ListBoxItem item || item.Tag is not Eintrag e) return;
                sel = e;
                ZeigeEintrag();
            };
            txtAdresse.TextChanged += (_, __) =>
            {
                if (laden) return;
                sel.Adresse = txtAdresse.Text.Trim();
                TestLeeren();          // PB-2 Befund c (406)
                ZeigeStand();
                ZeigeBetriebsart();
                ListeZeigen();
            };
            pw.PasswordChanged += (_, __) =>
            {
                if (laden) return;
                sel.Eingabe = pw.Password.Trim();
                TestLeeren();          // PB-2 Befund c (406)
                ZeigeStand();
            };
            btnSchlWeg.Click += (_, __) =>
            {
                sel.Entfernen = true;
                sel.Eingabe = "";
                laden = true;
                try { pw.Clear(); } finally { laden = false; }
                TestLeeren();
                ZeigeStand();
            };
            btnBenutzen.Click += (_, __) =>
            {
                aktiv = sel.Name;
                ListeZeigen();
                ZeigeEintrag();
            };
            btnTest.Click += async (_, __) =>
            {
                var e = sel;
                string adr = e.Adresse;
                string? schl = SchluesselFuer(e);
                string? zeichen = schl != null ? ZeichenFehler(schl) : null;
                btnTest.IsEnabled = false;
                e.TestText = "Teste …";
                e.TestStufe = -1;
                ZeigeTest();
                try
                {
                    TestErgebnis erg = zeichen != null ? new TestErgebnis { Stufe = 2, Text = zeichen } : await TestenAsync(adr, schl);
                    if (e.Adresse != adr) return;   // inzwischen geändert – das Ergebnis gilt nicht mehr (406)
                    int stufe = erg.Stufe;
                    string text = erg.Text;
                    if (erg.Betriebsart is string b && b.Length > 0)
                    {
                        string bisher = e.BetriebsartGueltig;
                        if (bisher.Length > 0 && bisher != b)
                        {
                            text += $"\nBetriebsart gewechselt: bisher {bisher}, jetzt {b}.";
                            if (b == OnlineEinstellungen.BetriebEcht) stufe = Math.Max(stufe, 1);
                        }
                        e.Betriebsart = b;
                        e.AdresseGemerkt = adr;
                        e.GeprueftAm = DateTime.Now;
                        e.Getestet = true;
                        text += "\nDie Betriebsart wird mit „OK“ gemerkt.";
                    }
                    e.TestText = text;
                    e.TestStufe = stufe;
                    if (ReferenceEquals(e, sel))
                    {
                        ZeigeTest();
                        ZeigeBetriebsart();
                    }
                    ListeZeigen();
                }
                finally { btnTest.IsEnabled = true; }
            };

            btnNeu.Click += (_, __) =>
            {
                if (liste.Count >= OnlineEinstellungen.MaxVerbindungen)
                {
                    MessageBox.Show(win, $"Höchstens {OnlineEinstellungen.MaxVerbindungen} Verbindungen.", "Neue Verbindung",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                string? name = FrageName(win, "Neue Verbindung", "Name der neuen Verbindung (z. B. „Testserver 2“):", "",
                    n => NamePruefen(n, null, liste, entfernt));
                if (name == null) return;
                var neu = new Eintrag { Name = name, SchluesselName = name };
                neu.LadeSchluessel();
                // Gibt es unter diesem Namen schon einen Schlüssel (anderer Plandatei-Ordner), gilt seine Adresse als Vorschlag.
                if (neu.Gespeichert != null) neu.Adresse = neu.Gespeichert.Adresse;
                liste.Add(neu);
                sel = neu;
                ListeZeigen();
                ZeigeEintrag();
                txtAdresse.Focus();
            };

            btnUmbenennen.Click += (_, __) =>
            {
                var e = sel;
                string? name = FrageName(win, "Verbindung umbenennen", $"Neuer Name für „{e.Name}“:", e.Name,
                    n => NamePruefen(n, e, liste, entfernt));
                if (name == null || name == e.Name) return;
                bool mitnehmen = false, ersetzen = false;
                bool kannMitnehmen = e.Ursprung != null && PushSchluessel.Vorhanden(e.Ursprung)
                                     && PushSchluessel.Kurzform(e.Ursprung) != PushSchluessel.Kurzform(name);
                if (kannMitnehmen)
                {
                    var r = MessageBox.Show(win,
                        $"Den gespeicherten Schlüssel ({PushSchluessel.DateiName(e.Ursprung!)}) mitnehmen?\n\n" +
                        $"Ja = er wird mit „OK“ zu {PushSchluessel.DateiName(name)} (empfohlen). Andere Plandatei-Ordner (z. B. z63), " +
                        $"die eine Verbindung „{e.Ursprung}“ benutzen, finden ihn danach nicht mehr.\n" +
                        $"Nein = er bleibt unter „{e.Ursprung}“; „{name}“ braucht einen eigenen Schlüssel.",
                        "Verbindung umbenennen", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes);
                    if (r == MessageBoxResult.Cancel) return;
                    mitnehmen = r == MessageBoxResult.Yes;
                    if (mitnehmen && PushSchluessel.Vorhanden(name))
                    {
                        var ziel = PushSchluessel.Laden(name, out string? zielFehler);   // „_“ ist hier der Absender des Ereignisses
                        if (MessageBox.Show(win,
                                $"Unter dem Namen „{name}“ liegt schon ein Schlüssel ({PushSchluessel.DateiName(name)}" +
                                (ziel != null ? $", gespeichert für {ziel.Adresse}" : ", nicht lesbar" + (zielFehler != null ? ": " + zielFehler : "")) + "). Er stammt vermutlich " +
                                "aus einem anderen Plandatei-Ordner.\n\nErsetzen?",
                                "Verbindung umbenennen", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                            != MessageBoxResult.Yes)
                            return;
                        ersetzen = true;
                    }
                }
                if (aktiv == e.Name) aktiv = name;
                e.Name = name;
                e.Mitnehmen = mitnehmen;
                e.ErsetzeZiel = ersetzen;
                e.SchluesselName = mitnehmen ? e.Ursprung! : name;
                e.LadeSchluessel();
                ListeZeigen();
                ZeigeEintrag();
            };

            btnWeg.Click += (_, __) =>
            {
                var e = sel;
                if (e.Name == aktiv) return;   // die aktive lässt sich nicht entfernen
                if (MessageBox.Show(win, $"Verbindung „{e.Name}“ ({(e.Adresse.Length > 0 ? e.Adresse : "ohne Adresse")}) entfernen?",
                        "Verbindung entfernen", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                    return;
                if (e.Ursprung != null)
                {
                    bool loeschen = false;
                    if (PushSchluessel.Vorhanden(e.Ursprung))
                        loeschen = MessageBox.Show(win,
                            $"Auch den gespeicherten Schlüssel ({PushSchluessel.DateiName(e.Ursprung)}) löschen?\n\n" +
                            $"Andere Plandatei-Ordner – z. B. z63 – können ihn benutzen, wenn sie eine Verbindung „{e.Ursprung}“ " +
                            "haben. Im Zweifel: Nein.",
                            "Verbindung entfernen", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
                        == MessageBoxResult.Yes;
                    entfernt.Add(new Entfernt { Name = e.Ursprung, SchluesselLoeschen = loeschen });
                }
                int i = liste.IndexOf(e);
                liste.Remove(e);
                sel = liste[Math.Min(i, liste.Count - 1)];
                ListeZeigen();
                ZeigeEintrag();
            };

            ok.Click += (_, __) =>
            {
                string? fehler = Pruefen(liste, aktiv);
                if (fehler != null)
                {
                    MessageBox.Show(win, fehler, "Server verbinden", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                try
                {
                    foreach (var r in entfernt.Where(r => r.SchluesselLoeschen)) PushSchluessel.Entfernen(r.Name);
                    foreach (var e in liste)
                    {
                        if (e.Mitnehmen && e.Ursprung != null) PushSchluessel.Umbenennen(e.Ursprung, e.Name, e.ErsetzeZiel);
                        if (e.Eingabe.Length > 0) PushSchluessel.Speichern(e.Name, e.Adresse, e.Eingabe);
                        else if (e.Entfernen) PushSchluessel.Entfernen(e.Name);
                    }
                    var datei = liste.Select(e => new VerbindungsEintrag
                    {
                        Name = e.Name,
                        Adresse = e.Adresse,
                        Betriebsart = e.BetriebsartGueltig,
                        GeprueftAm = e.BetriebsartGueltig.Length > 0 ? e.GeprueftAm : null
                    }).ToList();
                    OnlineSync.SpeichereVerbindungen(ordner, aktiv, datei,
                        rbUntis.IsChecked == true ? OnlineEinstellungen.QuelleUntis : OnlineEinstellungen.QuelleVertretungsmodul);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                           or System.Security.Cryptography.CryptographicException or ArgumentException)
                {
                    MessageBox.Show(win, "Speichern fehlgeschlagen:\n\n" + ex.Message, "Server verbinden",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                foreach (var e in liste.Where(x => x.Getestet && x.BetriebsartGueltig.Length > 0))
                    OnlineSync.AlsGeprueftMerken(e.Name, e.Adresse);
                win.DialogResult = true;
            };

            ListeZeigen();
            ZeigeEintrag();
            bool gespeichert = win.ShowDialog() == true;
            pw.Clear();
            foreach (var e in liste) e.Eingabe = "";
            return gespeichert;
        }

        // =====================================================
        //  Namen
        // =====================================================

        /// <summary>
        /// Prüft einen neuen Namen: Regeln (1–30 Zeichen …), eindeutig ohne Groß-/Kleinschreibung und nach der Kurzform der
        /// Schlüsseldatei; Namen, die erst mit „OK“ frei werden (entfernt bzw. umbenannt), sind gesperrt. null = in Ordnung.
        /// </summary>
        private static string? NamePruefen(string name, Eintrag? selbst, List<Eintrag> liste, List<Entfernt> entfernt)
        {
            if (OnlineSync.NameFehler(name) is string nf) return nf;
            string k = PushSchluessel.Kurzform(name);
            foreach (var x in liste)
            {
                if (ReferenceEquals(x, selbst)) continue;
                if (string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)) return $"Die Verbindung „{x.Name}“ gibt es schon.";
                if (PushSchluessel.Kurzform(x.Name) == k)
                    return $"„{name}“ ist zu ähnlich wie „{x.Name}“ – beide ergäben die Schlüsseldatei {PushSchluessel.DateiName(name)}.";
            }
            bool frei = entfernt.Any(r => PushSchluessel.Kurzform(r.Name) == k)
                        || liste.Any(x => !ReferenceEquals(x, selbst) && x.Ursprung != null
                                          && PushSchluessel.Kurzform(x.Ursprung) == k);
            if (frei) return $"Der Name „{name}“ wird erst mit „OK“ frei – bitte zuerst speichern, dann neu anlegen bzw. umbenennen.";
            return null;
        }

        /// <summary>Kleines Fenster für einen Namen; null = Abbruch.</summary>
        private static string? FrageName(Window owner, string titel, string text, string vorgabe, Func<string, string?> pruefen)
        {
            var win = new Window
            {
                Title = titel, Width = 440, SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = owner, ResizeMode = ResizeMode.NoResize
            };
            var panel = new StackPanel { Margin = new Thickness(14) };
            panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
            var tb = new TextBox { Text = vorgabe, MaxLength = 30, Margin = new Thickness(0, 0, 0, 4) };
            panel.Children.Add(tb);
            panel.Children.Add(new TextBlock
            {
                Text = "1–30 Zeichen: Buchstaben (auch Umlaute), Ziffern, Leerzeichen, - und _.", Foreground = Brushes.DimGray,
                FontSize = 11, Margin = new Thickness(0, 0, 0, 6)
            });
            var meldung = new TextBlock
            {
                Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed,
                Margin = new Thickness(0, 0, 0, 6)
            };
            panel.Children.Add(meldung);
            var knoepfe = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var ok = new Button { Content = "OK", Width = 90, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
            var abbr = new Button { Content = "Abbrechen", Width = 90, IsCancel = true };
            knoepfe.Children.Add(ok);
            knoepfe.Children.Add(abbr);
            panel.Children.Add(knoepfe);
            win.Content = panel;

            string? ergebnis = null;
            ok.Click += (_, __) =>
            {
                string n = tb.Text.Trim();
                if (n == vorgabe.Trim() && vorgabe.Length > 0) { win.DialogResult = false; return; }
                if (pruefen(n) is string f)
                {
                    meldung.Text = f;
                    meldung.Visibility = Visibility.Visible;
                    return;
                }
                ergebnis = n;
                win.DialogResult = true;
            };
            win.Loaded += (_, __) => { tb.Focus(); tb.SelectAll(); };
            return win.ShowDialog() == true ? ergebnis : null;
        }

        // =====================================================
        //  Prüfen und Schlüssel
        // =====================================================

        /// <summary>Schlüssel, der für Test bzw. Senden an die Adresse des Eintrags gilt – null, wenn keiner da ist.</summary>
        private static string? SchluesselFuer(Eintrag e)
        {
            if (e.Eingabe.Length > 0) return e.Eingabe;
            if (!e.Entfernen && e.Gespeichert != null && OnlineSync.GleicheAdresse(e.Gespeichert.Adresse, e.Adresse))
                return e.Gespeichert.Schluessel;
            // V1 (402): Standard der Entwicklung für lokale Adressen ohne gespeicherten Schlüssel
            if (e.IstLokal && (e.Entfernen || !e.DateiDa))
                return OnlineEinstellungen.EntwicklungSchluessel;
            return null;
        }

        /// <summary>Ein Kopf X-Api-Key verträgt nur sichtbare ASCII-Zeichen ohne Leerzeichen.</summary>
        private static string? ZeichenFehler(string schluessel)
        {
            foreach (char c in schluessel)
                if (c < '!' || c > '~')
                    return "Der Schlüssel enthält Leerzeichen, Zeilenumbrüche oder Sonderzeichen – beim Einfügen etwas mitkopiert? " +
                           "Nur den Schlüssel selbst einfügen.";
            return null;
        }

        /// <summary>Prüfungen vor dem Speichern (PB-2 je Verbindung); nur die aktive braucht Adresse und Schlüssel.</summary>
        private static string? Pruefen(List<Eintrag> liste, string aktiv)
        {
            foreach (var e in liste)
            {
                if (OnlineSync.NameFehler(e.Name) is string nf) return $"{e.Name}: {nf}";
                if (e.Adresse.Length > 0 && OnlineSync.AdresseFehler(e.Adresse) is string af)
                    return $"{e.Name}: {af}";
                if (e.Eingabe.Length > 0 && e.Adresse.Length == 0)
                    return $"{e.Name}: Ein Schlüssel ohne Adresse lässt sich nicht speichern – bitte die Adresse eintragen.";
                if (e.Eingabe.Length > 0 && ZeichenFehler(e.Eingabe) is string zf)
                    return $"{e.Name}: {zf}";
            }
            var za = liste.FirstOrDefault(x => x.Name == aktiv);
            if (za == null) return "Keine Verbindung ist aktiv – bitte eine wählen und „Diese Verbindung benutzen“.";
            if (za.Adresse.Length == 0)
                return $"Für die aktive Verbindung „{za.Name}“ fehlt die Adresse.";
            if (SchluesselFuer(za) == null)
                return za.IstLokal
                    ? $"Für „{za.Name}“ fehlt der Schlüssel für diese Adresse – bitte eingeben oder „Schlüssel entfernen“ (dann gilt " +
                      "bei einer lokalen Adresse der Standard der Entwicklung)."
                    : $"Für „{za.Name}“ fehlt der Schlüssel für diese Adresse. Den Push-Schlüssel des Servers einfügen – auf dem " +
                      "Server zeigt ihn „vertretung schluessel“.";
            return null;
        }

        private static FrameworkElement OrtZeile(string titel, string text, string ordner, out TextBlock textFeld)
        {
            var zeile = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var t = new TextBlock { Text = titel, Width = 95, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(t, Dock.Left);
            var oeffnen = new Button { Content = "Ordner öffnen", Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(8, 0, 0, 0) };
            DockPanel.SetDock(oeffnen, Dock.Right);
            oeffnen.Click += (_, __) =>
            {
                try
                {
                    Directory.CreateDirectory(ordner);
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{ordner}\"") { UseShellExecute = true });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
                                           or ArgumentException or NotSupportedException) { /* Öffnen ist nur Komfort */ }
            };
            zeile.Children.Add(t);
            zeile.Children.Add(oeffnen);
            textFeld = new TextBlock
            {
                Text = text, ToolTip = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
            };
            zeile.Children.Add(textFeld);
            return zeile;
        }

        // =====================================================
        //  Verbindung testen (ohne API-Änderung)
        // =====================================================

        /// <summary>
        /// Prüft Lebenszeichen, Schule, Schlüssel und Betriebsart. Der Schlüssel wird nur gesendet, wenn das Lebenszeichen
        /// geklappt hat, und erscheint in keinem Text. EB-2: keine Erwartung nach dem Namen der Verbindung mehr; die
        /// festgestellte Betriebsart kommt zurück (zum Merken).
        /// </summary>
        public static async Task<TestErgebnis> TestenAsync(string adresse, string? schluessel)
        {
            string adr = (adresse ?? "").Trim();
            if (OnlineSync.AdresseFehler(adr) is string af) return new TestErgebnis { Stufe = 2, Text = af };
            string basis = adr.TrimEnd('/');
            bool lokal = OnlineSync.IstLokaleAdresse(adr);
            var zeilen = new List<string>();
            int stufe = 0;
            TestErgebnis Fehler(string text) => new() { Stufe = 2, Text = text };

            // 1. Lebenszeichen – ohne Schlüssel
            try
            {
                using var antwort = await TestHttp.GetAsync(basis + "/api/gesundheit");
                int code = (int)antwort.StatusCode;
                string text = await antwort.Content.ReadAsStringAsync();
                if (code is >= 300 and < 400)
                    return Fehler($"1. Lebenszeichen: HTTP {code}" +
                                  (antwort.Headers.Location != null ? $" nach {antwort.Headers.Location}" : "") + ".\n" +
                                  OnlineVerbindung.TextWeiterleitung + "\nDer Schlüssel wurde nicht gesendet.");
                if (code == 503 && text.Contains("Datenbank", StringComparison.Ordinal))
                    return Fehler("1. Lebenszeichen: Die API läuft, aber ihre Datenbank ist nicht erreichbar (HTTP 503)." +
                                  (lokal ? " Läuft PostgreSQL bzw. stimmt die Datenbank?" : " Auf dem Server „vertretung status“ aufrufen."));
                if (code != 200 || !LebenszeichenOk(text))
                    return Fehler($"1. Lebenszeichen: An dieser Adresse antwortet keine Vertretungs-API (HTTP {code}). Stimmt die " +
                                  "Adresse (ohne Pfad)?" +
                                  (OnlineVerbindung.StatusErklaerung(code) is string se ? "\n" + se : "") +
                                  "\nDer Schlüssel wurde nicht gesendet.");
                zeilen.Add("1. Lebenszeichen: ok (API und Datenbank erreichbar).");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
            {
                return Fehler($"1. Lebenszeichen: keine Verbindung zu {basis}.\n" + (OnlineVerbindung.Erklaerung(ex) ?? ex.Message) +
                              "\nDer Schlüssel wurde nicht gesendet.");
            }

            // 2. Schule (ohne Schlüssel; Name steht in der App auch vor der Anmeldung)
            string? schule = null;
            string? testdatum = null;
            try
            {
                using var antwort = await TestHttp.GetAsync(basis + "/api/auth/optionen");
                if (antwort.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await antwort.Content.ReadAsStringAsync());
                    var wurzel = doc.RootElement;
                    if (wurzel.ValueKind == JsonValueKind.Object)
                    {
                        if (wurzel.TryGetProperty("schule", out var oSchule) && oSchule.ValueKind == JsonValueKind.Object
                            && oSchule.TryGetProperty("name", out var oName) && oName.ValueKind == JsonValueKind.String)
                            schule = oName.GetString();
                        if (wurzel.TryGetProperty("testdatum", out var oTest) && oTest.ValueKind == JsonValueKind.String)
                            testdatum = oTest.GetString();
                    }
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException
                                       or JsonException) { /* nur Zusatz */ }
            zeilen.Add("2. Schule: " + (string.IsNullOrWhiteSpace(schule) ? "(kein Name eingetragen bzw. nicht abfragbar)" : schule));

            // 3. Schlüssel – erst jetzt
            if (string.IsNullOrEmpty(schluessel))
            {
                zeilen.Add("3. Schlüssel: keiner eingegeben bzw. für diese Adresse gespeichert – nicht geprüft.");
                return Fehler(string.Join("\n", zeilen));
            }
            string betrieb = "";
            try
            {
                using var anfrage = new HttpRequestMessage(HttpMethod.Get, basis + "/api/schild/status?abschnitt=1");
                anfrage.Headers.Add("X-Api-Key", schluessel);
                using var antwort = await TestHttp.SendAsync(anfrage);
                int code = (int)antwort.StatusCode;
                string text = await antwort.Content.ReadAsStringAsync();
                if (code == 401)
                {
                    zeilen.Add("3. Schlüssel: passt nicht zu „Api:PushKey“ dieses Servers (HTTP 401)." +
                               (lokal ? "" : " Auf dem Server zeigt „vertretung schluessel“ den richtigen."));
                    return Fehler(string.Join("\n", zeilen));
                }
                if (code != 200)
                {
                    zeilen.Add($"3. Schlüssel: nicht prüfbar (HTTP {code})." +
                               (code == 404 ? " Die API kennt „api/schild/status“ nicht – Stand vor 5.2b?" : "") +
                               (OnlineVerbindung.FehlerText(text) is string ft ? " " + ft : "") +
                               (OnlineVerbindung.StatusErklaerung(code) is string se ? "\n" + se : ""));
                    return Fehler(string.Join("\n", zeilen));
                }

                string schuljahr = "";
                bool pseudo = false, umstellungOffen = false;
                int offenePunkte = 0;
                try
                {
                    using var doc = JsonDocument.Parse(text);
                    var w = doc.RootElement;
                    if (w.ValueKind == JsonValueKind.Object)
                    {
                        if (w.TryGetProperty("betrieb", out var oBetrieb) && oBetrieb.ValueKind == JsonValueKind.String)
                            betrieb = oBetrieb.GetString() ?? "";
                        if (w.TryGetProperty("schuljahr", out var oSj) && oSj.ValueKind == JsonValueKind.String)
                            schuljahr = oSj.GetString() ?? "";
                        pseudo = w.TryGetProperty("pseudo", out var oPseudo) && oPseudo.ValueKind == JsonValueKind.True;
                        umstellungOffen = w.TryGetProperty("umstellungOffen", out var oOffen) && oOffen.ValueKind == JsonValueKind.True;
                        if (w.TryGetProperty("offenePunkte", out var oPunkte) && oPunkte.ValueKind == JsonValueKind.Number
                            && oPunkte.TryGetInt32(out int n))
                            offenePunkte = n;
                    }
                }
                catch (JsonException) { /* unten „unbekannt“ */ }

                zeilen.Add("3. Schlüssel: gültig.");
                betrieb = OnlineEinstellungen.BetriebsartNorm(betrieb);
                string art = betrieb.Length > 0 ? betrieb : "(unbekannt)";
                zeilen.Add($"4. Betriebsart: {art}" + (pseudo ? " – nimmt nur Pseudodaten" : " – nimmt nur echte Daten") +
                           (schuljahr.Length > 0 ? $" · Schuljahr {schuljahr}" : "") +
                           (testdatum != null ? $" · Testdatum {testdatum}" : ""));
                if (betrieb == OnlineEinstellungen.BetriebProbe)
                    zeilen.Add("   Probebetrieb – nur Testdaten: keine echten Namen oder Vorfälle eintragen.");
                if (betrieb == OnlineEinstellungen.BetriebEcht)
                {
                    zeilen.Add("   ECHTBETRIEB – echte Lehrkräfte, Schüler und Eltern.");
                    zeilen.Add("   Echte Daten freigegeben: " + (umstellungOffen
                        ? $"nein ({OnlineSync.PunkteText(offenePunkte)} der Checkliste offen – in der App: Kontomenü → „Betrieb“)"
                        : "ja"));
                    if (umstellungOffen) stufe = 1;
                }
                if (betrieb == OnlineEinstellungen.BetriebEntwicklung && !lokal)
                {
                    stufe = 1;
                    zeilen.Add("⚠ Diese API im Internet läuft in der Entwicklung (Seeds und Testkonten offen) – auf einem Server " +
                               "gehört „Betrieb:Probebetrieb“ an bzw. der Echtbetrieb.");
                }
                if (betrieb.Length == 0) stufe = Math.Max(stufe, 1);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
            {
                zeilen.Add("3. Schlüssel: keine Antwort.\n" + (OnlineVerbindung.Erklaerung(ex) ?? ex.Message));
                return Fehler(string.Join("\n", zeilen));
            }
            catch (FormatException)
            {
                zeilen.Add("3. Schlüssel: enthält Zeichen, die in einer Anfrage nicht erlaubt sind.");
                return Fehler(string.Join("\n", zeilen));
            }
            return new TestErgebnis { Stufe = stufe, Text = string.Join("\n", zeilen), Betriebsart = betrieb.Length > 0 ? betrieb : null };
        }

        private static bool LebenszeichenOk(string text)
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                return doc.RootElement.ValueKind == JsonValueKind.Object
                       && doc.RootElement.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String
                       && s.GetString() == "ok";
            }
            catch (JsonException) { return false; }
        }
    }
}
