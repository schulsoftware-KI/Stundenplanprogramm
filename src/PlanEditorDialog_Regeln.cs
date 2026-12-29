// ============================================================================
// Regelprüfung des Plan-Editors (ER, 557–564) – erweitert die partielle Klasse
// PlanEditorDialog.
//
//  Klappmenü „Regeln“ in der Kopfleiste: je harter Solver-Regel ein Häkchen. Was
//  angehakt ist,
//   - färbt die betroffenen Kacheln gelb (mit Tooltip und „!“ in der Ecke),
//   - warnt beim Ziehen, sobald dadurch ein Verstoß neu entsteht oder schlimmer wird,
//   - gilt für den Filter „ohne neue Regelverstöße“ der Vorschlagslisten,
//   - zählt am Knopf mit und steht in der Verstoßliste des Menüs.
//
//  Gerechnet wird immer mit PlanValidator („5. Plan prüfen“); hier wird nur nach
//  Kategorie ausgewählt – es gibt keine zweite Regeldefinition. Solver und „5. Plan
//  prüfen“ beachten die Häkchen nicht. Kollisionen und Sperren sind immer an.
//  Gemerkt wird die Auswahl im Sheet EdCfg (RegelnAus, StdWeich).
// ============================================================================

#nullable disable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Stundenplan_V2
{
    public partial class PlanEditorDialog
    {
        private sealed class EditorRegel
        {
            public string Key;              // Name in EdCfg – nicht ändern
            public string Titel;
            public string Hinweis;          // Tooltip
            public bool Lehrkraft;          // Gruppe „Lehrkräfte“ (sonst „Unterricht“)
            public bool Std;                // Vorgabe aus StD, die ohne Kreuz „hart“ nur weich gilt
            public bool FaerbteBisher;      // Teil der Voreinstellung „Wie bisher“
            public string[] Kategorien;     // Kategorien des PlanValidator
            public Func<string> Grund;      // null = Regel kommt vor, sonst Grund für „grau“
            public CheckBox Haken;
        }

        private readonly List<EditorRegel> _regeln = new();
        private readonly Dictionary<string, EditorRegel> _regelJeKategorie = new();
        private readonly HashSet<string> _regelnAus = new();
        private bool _stdWeich = false;
        private CheckBox _chkStdWeich;
        private bool _regelnWerdenGesetzt = false;

        // Stand des aktuellen Plans, gegen den „neu entstanden“ beurteilt wird:
        // Verstoß (ohne Zahlen) -> wie weit verfehlt.
        private Dictionary<string, int> _verstossVorher = new();

        // StD-Verstöße hängen an Lehrkraft und Tag; hier stehen die Stunden, deren
        // Kacheln gelb werden.
        private Dictionary<(string kategorie, string lehrer, string tag), HashSet<int>> _stdKacheln = new();

        private const int MaxVerstossZeilen = 200;
        private const int MaxWarnZeilen = 6;

        // =====================================================
        // Regelliste und Klappmenü
        // =====================================================

        /// <summary>Einmal im Konstruktor, sobald _bewParam gesetzt ist und bevor EdCfg angewendet wird.</summary>
        private void RichteRegelMenueEin()
        {
            var sd = _bewParam.LehrerStammdaten?.Values.Where(x => x != null).ToList() ?? new List<LehrerStammdaten>();
            string StdGrund(Func<LehrerStammdaten, bool> hart, Func<LehrerStammdaten, bool> wert) =>
                sd.Any(hart) || (_stdWeich && sd.Any(wert)) ? null
                : sd.Any(wert) ? "in StD kein Kreuz „hart“" : "in StD nicht gesetzt";

            void Regel(string key, string titel, bool lehrkraft, bool bisher, string hinweis,
                       Func<string> grund, params string[] kategorien) =>
                _regeln.Add(new EditorRegel
                {
                    Key = key, Titel = titel, Lehrkraft = lehrkraft, FaerbteBisher = bisher,
                    Hinweis = hinweis, Grund = grund, Kategorien = kategorien
                });
            void StdRegel(string key, string titel, string kategorie, string hinweis, Func<string> grund)
            {
                Regel(key, titel, true, false, hinweis, grund, kategorie, "Hinweis: " + kategorie + " (weich)");
                _regeln[_regeln.Count - 1].Std = true;
            }

            Func<string> immer = () => null;

            Regel("Doppelstunden", "Doppelstunden Min/Max", false, true,
                  "UV-Spalte „Dopp.Std.“ je Klasse und Fach, auch über mehrere UNrn.", immer, "Doppelstunden");
            Regel("GrossePause", "Große Pausen", false, true,
                  "Keine Doppelstunde über eine große Pause (PM), außer mit „x“ in UV-Spalte „(E)“.",
                  () => _grossePausen.Count > 0 ? null : "in PM keine Pause", "Pausen-Verletzung");
            Regel("Tagesregel", "Tagesregel", false, true,
                  "Je UNr und Tag eine Stunde bzw. eine Doppelstunde.", immer, "Tagesregel");
            Regel("FachKlasseTag", "Fach pro Klasse und Tag", false, true,
                  "Je Klasse und Fach am Tag eine Stunde oder eine Doppelstunde.", immer,
                  "Fach/Klasse/Tag (Doppel-Regel)", "Fach pro Klasse pro Tag");
            Regel("DreiInFolge", "Keine 3 in Folge", false, true,
                  "Keine drei Stunden derselben UNr hintereinander.", immer, "Keine 3 in Folge");
            Regel("Fachraum", "Fachraum-Limit", false, false,
                  "Je Fachgruppe höchstens so viele Stunden gleichzeitig wie im Blatt FGR.",
                  () => _fachraumLimit.Count > 0 ? null : "Blatt FGR leer", "Fachraum-Limit");
            Regel("SpaeteDoppel", "Verbot später Doppelstunden", false, false,
                  "PM „Verbot später Doppelstunden“; vollständig fixierte Doppelstunden sind ausgenommen.",
                  () => _bewParam.VerbotSpäteDoppel ? null : "in PM aus", PlanValidator.KatSpäteDoppel);

            Regel("Bereitschaft", Bereitschaft.Name, false, false,
                  "PM „Bereitschaften 1. Stunde“ mit „hart“ = ja: so viele UV-/Vber-Stunden liegen mindestens in der 1. Stunde.",
                  () => !Bereitschaft.Aktuell.Aktiv ? "in PM aus" : Bereitschaft.Aktuell.Hart ? null : "in PM nicht hart",
                  Bereitschaft.Name);

            StdRegel("StdFolge", "Std.Folge", "Std.Folge", "Höchstzahl Stunden am Stück (StD).",
                     () => StdGrund(x => x.FolgeHart, x => x.StdFolge.HasValue));
            StdRegel("StdTag", "Std./Tag", "Std./Tag", "Erlaubte Stundenzahl je Unterrichtstag (StD).",
                     () => StdGrund(x => x.StdTagHart, x => x.StdTagMax.HasValue));
            StdRegel("HohlWoche", "Hohlstunden je Woche", "HohlWoche",
                     "Obergrenze aus „HohlStd. soll“ (StD). Vber-Stunden zählen als Hohlstunden, auch am Rand. Färbt keine Kachel, weil keine einzelne Stunde schuld ist.",
                     () => StdGrund(x => x.HohlWocheHart, x => x.HohlStdMax.HasValue));
            Regel("DoppelHohl", "Doppelhohlstunden", true, false, "StD „DoppelHohl hart“: nie genau zwei Hohlstunden in Folge (Vber zählt mit).",
                  () => sd.Any(x => x.DoppelHohlHart) ? null : "in StD nicht gesetzt", "DoppelHohl");
            Regel("DreifachHohl", "Dreifachhohlstunden", true, false, "StD „DreifachHohl hart“: nie drei oder mehr Hohlstunden in Folge (Vber zählt mit).",
                  () => sd.Any(x => x.DreifachHohlHart) ? null : "in StD nicht gesetzt", "DreifachHohl");
            Regel("FreieTage", "Freie Tage", true, false,
                  "StD „Freie Tage“. Färbt keine Kachel, weil keine einzelne Stunde schuld ist.",
                  () => HatFreiVorgabe(_bewParam.ExtraFreieTage, _bewParam.LehrerFreiTageMinus3, _bewParam.LehrerFreiTageMinus2)
                        ? null : "in StD nicht gesetzt",
                  "Freie Tage -3", "Freie Tage -2 (Verbot)", "Hinweis: freie Tage -2 (weich)");
            Regel("FreieStunden", "Freie Stunden (Band)", true, true, "StD „Freie Stunden“.",
                  () => HatFreiVorgabe(_bewParam.ExtraFreieStunden, _bewParam.LehrerFreieStundenMinus3, _bewParam.LehrerFreieStundenMinus2)
                        ? null : "in StD nicht gesetzt",
                  "Freie Stunden -3", "Freie Stunden -2 (Verbot)", "Hinweis: freie Stunden -2 (weich)");
            Regel("SpaetFrueh", "Spät-Früh", true, true, "Später Tag → späterer Beginn am Folgetag (StD, Schwellen in PM).",
                  () => (PlanBewertung.LehrerSpätFrühMinus3?.Count ?? 0) + (PlanBewertung.LehrerSpätFrühMinus2?.Count ?? 0) > 0
                        ? null : "in StD nicht gesetzt", "Spät-Früh");
            Regel("BadUnits", "Verbot Bad units", true, false,
                  "StD „Verbot Bad units“: keine späten päd. Einheiten dieser Lehrkraft; fixierte Stunden sind ausgenommen.",
                  () => sd.Any(x => x.VerbotBadUnits) ? null : "in StD nicht gesetzt", PlanValidator.KatBadUnits);
            Regel("VberHoechstzahl", Bereitschaft.NameHöchstzahl, true, false,
                  "PM „Höchstzahl Vber 1. Stunde je Lehrkraft“: so oft darf eine Lehrkraft pro Woche mit Vber in der 1. Stunde liegen.",
                  () => Bereitschaft.Aktuell.Aktiv && Bereitschaft.Aktuell.HöchstzahlVber.HasValue ? null : "in PM aus",
                  Bereitschaft.NameHöchstzahl);
            Regel("VberErste", VberErsteStunde.Name + " nur vor Unterricht", true, false,
                  "Feste Regel: Vber in der 1. Stunde nur, wenn dieselbe Lehrkraft in der 2. Stunde Unterricht hat. Nicht als Unterricht zählen Vber und die Fächer aus PM „" + VberErsteStunde.PmZeile + "“.",
                  () => _blocks != null && _slots != null && new VberErsteStunde(_blocks, _slots).Aktiv ? null : "keine Vber-Stunden im Plan",
                  VberErsteStunde.Name);

            foreach (var r in _regeln)
                foreach (var k in r.Kategorien)
                    _regelJeKategorie[k] = r;

            var kopf = PnlRegeln.TryFindResource("KlappKopf") as Style;
            void Ueberschrift(Panel ziel, string text) =>
                ziel.Children.Add(new TextBlock { Text = text, Style = kopf });

            Ueberschrift(PnlRegelnUnterricht, "Unterricht");
            Ueberschrift(PnlRegelnLehrkraefte, "Lehrkräfte");
            foreach (var r in _regeln)
            {
                var regel = r;
                regel.Haken = new CheckBox
                {
                    IsChecked = true,
                    Margin = new Thickness(0, 3, 0, 3),
                    ToolTip = regel.Hinweis
                };
                ToolTipService.SetShowOnDisabled(regel.Haken, true);
                RoutedEventHandler geaendert = (s, e) =>
                {
                    if (_regelnWerdenGesetzt) return;
                    if (regel.Haken.IsChecked == true) _regelnAus.Remove(regel.Key);
                    else _regelnAus.Add(regel.Key);
                    RegelauswahlGeaendert();
                };
                regel.Haken.Checked += geaendert;
                regel.Haken.Unchecked += geaendert;
                (regel.Lehrkraft ? PnlRegelnLehrkraefte : PnlRegelnUnterricht).Children.Add(regel.Haken);
            }

            _chkStdWeich = new CheckBox
            {
                Content = "auch ohne Kreuz „hart“ melden",
                Margin = new Thickness(0, 8, 0, 3),
                ToolTip = "Std.Folge, Std./Tag und Hohlstunden je Woche auch bei Lehrkräften melden, bei denen in StD kein Kreuz " +
                          "in der Spalte „… hart“ steht. Der Solver bestraft solche Fälle nur; sie zählen als Hinweis, nicht als Verstoß."
            };
            RoutedEventHandler weichGeaendert = (s, e) =>
            {
                if (_regelnWerdenGesetzt) return;
                _stdWeich = _chkStdWeich.IsChecked == true;
                RegelauswahlGeaendert();
            };
            _chkStdWeich.Checked += weichGeaendert;
            _chkStdWeich.Unchecked += weichGeaendert;
            PnlRegelnLehrkraefte.Children.Add(_chkStdWeich);

            AktualisiereRegelMenue();
        }

        private bool HatFreiVorgabe(Dictionary<string, int> anzahl, HashSet<string> minus3, HashSet<string> minus2)
        {
            if (anzahl == null) return false;
            return anzahl.Any(kv => kv.Value > 0 &&
                ((minus3 != null && minus3.Contains(kv.Key)) ||
                 (minus2 != null && minus2.Contains(kv.Key) && (_bewParam.VerbotMinus2 || _bewParam.MeldeMinus2))));
        }

        /// <summary>Auswahl setzen (EdCfg, „Wie Solver“, „Wie bisher“), ohne je Häkchen neu zu rechnen.</summary>
        private void SetzeRegelauswahl(IEnumerable<string> aus, bool stdWeich)
        {
            _regelnAus.Clear();
            foreach (var key in aus ?? Enumerable.Empty<string>())
                if (_regeln.Any(r => r.Key == key)) _regelnAus.Add(key);
            _stdWeich = stdWeich;

            _regelnWerdenGesetzt = true;
            try
            {
                foreach (var r in _regeln) r.Haken.IsChecked = !_regelnAus.Contains(r.Key);
                _chkStdWeich.IsChecked = stdWeich;
            }
            finally { _regelnWerdenGesetzt = false; }
        }

        private void BtnRegelnSolver_Click(object sender, RoutedEventArgs e)
        {
            SetzeRegelauswahl(null, false);
            RegelauswahlGeaendert();
        }

        private void BtnRegelnBisher_Click(object sender, RoutedEventArgs e)
        {
            SetzeRegelauswahl(_regeln.Where(r => !r.FaerbteBisher).Select(r => r.Key).ToList(), false);
            RegelauswahlGeaendert();
        }

        private void RegelauswahlGeaendert()
        {
            if (!_initialisiert || _belegung == null) { AktualisiereRegelMenue(); return; }
            PruefeUndZeigeWarnungen();      // zuerst rechnen, dann zeichnen
            ZeichneNachFarbwechsel();       // alle Pläne, auch angeheftete und Vergleichsmodus
            if (ChkFilterVerletzungen?.IsChecked == true) ChkFilterVerletzungen_Changed(null, null);
        }

        // Knopf, graue Einträge und – bei offenem Menü – die Verstoßliste.
        private void AktualisiereRegelMenue()
        {
            if (LblRegeln == null) return;

            int aus = 0;
            foreach (var r in _regeln)
            {
                if (r.Haken == null) continue;
                string grund = r.Grund();
                r.Haken.IsEnabled = grund == null;
                r.Haken.Content = grund == null ? r.Titel : r.Titel + "  (" + grund + ")";
                if (grund == null && _regelnAus.Contains(r.Key)) aus++;
            }

            string zusatz = aus > 0 ? " (" + aus + " aus)" : "";
            if (_belegung != null && !_verletzungenGueltig)
            {
                LblRegeln.Text = "Regeln: Prüfung fehlgeschlagen";
                FaerbeRegelKnopf(true, false);
            }
            else
            {
                int n = GruppiereVerletzungen(_aktuelleVerletzungen.Where(v => !IstWeich(v))).Count;
                LblRegeln.Text = "Regeln: " + n + (n == 1 ? " Verstoß" : " Verstöße") + zusatz;
                FaerbeRegelKnopf(n > 0, aus > 0);
            }

            if (PopRegeln?.IsOpen == true) FuelleVerstossliste();
        }

        private void FaerbeRegelKnopf(bool verstoesse, bool abgewaehlt)
        {
            SetzeKlappAktiv(TglRegeln, abgewaehlt);
            if (!verstoesse) return;
            TglRegeln.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xF3, 0x99));   // wie die Kacheln
            TglRegeln.BorderBrush = Brushes.Goldenrod;
        }

        private void PopRegeln_Opened(object sender, EventArgs e)
        {
            Klappmenue_Opened(sender, e);
            FuelleVerstossliste();
        }

        private void FuelleVerstossliste()
        {
            if (PnlVerstoesse == null) return;
            PnlVerstoesse.Children.Clear();

            var hart = GruppiereVerletzungen(_aktuelleVerletzungen.Where(v => !IstWeich(v)));
            var weich = GruppiereVerletzungen(_aktuelleVerletzungen.Where(IstWeich));
            LblVerstoesse.Text = hart.Count == 0 && weich.Count == 0
                ? "Keine Verstöße gegen die angehakten Regeln"
                : "Im Plan: " + hart.Count + (hart.Count == 1 ? " Verstoß" : " Verstöße") +
                  (weich.Count > 0 ? ", " + weich.Count + (weich.Count == 1 ? " Hinweis" : " Hinweise") : "") +
                  " – Klick zeigt den Plan dazu";

            int gezeigt = 0;
            foreach (var (v, weitere) in hart.Concat(weich))
            {
                if (gezeigt++ >= MaxVerstossZeilen) break;
                var verletzung = v;
                var zeile = new TextBlock
                {
                    Text = VerletzungsText(v, weitere),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 4, 2),
                    Cursor = Cursors.Hand,
                    Background = Brushes.Transparent,
                    Foreground = IstWeich(v) ? Brushes.DimGray : Brushes.Black
                };
                zeile.MouseEnter += (s, e) => zeile.TextDecorations = TextDecorations.Underline;
                zeile.MouseLeave += (s, e) => zeile.TextDecorations = null;
                zeile.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    TglRegeln.IsChecked = false;
                    ZeigePlanZuVerstoss(verletzung);
                };
                PnlVerstoesse.Children.Add(zeile);
            }
            int rest = hart.Count + weich.Count - MaxVerstossZeilen;
            if (rest > 0)
                PnlVerstoesse.Children.Add(new TextBlock { Text = "… und " + rest + " weitere", Foreground = Brushes.DimGray });
        }

        // Klick auf einen Listeneintrag: Lehrer- und/oder Klassenplan darauf einstellen.
        private void ZeigePlanZuVerstoss(PlanValidator.Verletzung v)
        {
            var unrn = new HashSet<int>(v.BetroffeneUNrn ?? new List<int>());
            if (v.UNr > 0) unrn.Add(v.UNr);

            IEnumerable<UnterrichtsBlock> bloecke;
            if (unrn.Count > 0)
                bloecke = _blocks.Where(b => unrn.Contains(b.UNr));
            else if (v.Kategorie == "Fachraum-Limit")
            {
                int slot = FindeSlot(v.Tag, v.Stunde);
                bloecke = slot < 0 ? Enumerable.Empty<UnterrichtsBlock>()
                    : Enumerable.Range(0, _blocks.Count)
                        .Where(b => _belegung[b, slot] == 1 && _blocks[b].FachraumBedarf(v.Fach) > 0)
                        .Select(b => _blocks[b]);
            }
            else
                bloecke = _blocks.Where(b => b.Teile.Any(t => t.Fach == v.Fach && t.Klassen.Contains(v.Klasse)));

            // Teile derselben Klasse und desselben Fachs zuerst (Kopplungen haben mehrere).
            var teile = bloecke.SelectMany(b => b.Teile)
                .OrderBy(t => t.Fach == v.Fach && t.Klassen.Contains(v.Klasse) ? 0 : 1).ToList();

            string lehrer = CboLehrer.Items.IndexOf(v.Lehrer) >= 0 ? v.Lehrer
                : teile.Select(t => t.Lehrer).FirstOrDefault(l => l != null && CboLehrer.Items.IndexOf(l) >= 0);
            // Bei reinen Lehrkraft-Regeln (ohne UNr) bleibt der Klassenplan stehen.
            string klasse = new[] { v.Klasse }.Concat(teile.SelectMany(t => t.Klassen))
                    .FirstOrDefault(k => !string.IsNullOrWhiteSpace(k) && CboKlasse.Items.IndexOf(k) >= 0);

            if (lehrer == null && klasse == null)
            {
                SetStatus("Kein Plan dazu in der Auswahl (Diag-Filter aktiv?): " + VerletzungsText(v), true);
                return;
            }
            if (lehrer != null) CboLehrer.SelectedIndex = CboLehrer.Items.IndexOf(lehrer);
            if (klasse != null) CboKlasse.SelectedIndex = CboKlasse.Items.IndexOf(klasse);
            SetStatus(VerletzungsText(v), !IstWeich(v));
        }

        // =====================================================
        // Prüfung mit der gewählten Auswahl
        // =====================================================

        private bool RegelAn(string key) => !_regelnAus.Contains(key);

        /// <summary>
        /// Prüft eine Belegung mit den angehakten Regeln. nurStdLehrer beschränkt die
        /// StD-Vorgaben auf diese Lehrkräfte – für das Ziehen und die Vorschlagslisten,
        /// wo sich nur deren Stunden ändern.
        /// </summary>
        private List<PlanValidator.Verletzung> PrüfeAusgewählteRegeln(int[,] bel, HashSet<string> nurStdLehrer = null)
        {
            var p = _bewParam;
            bool stdNoetig = RegelAn("BadUnits") || _regeln.Any(r =>
                (r.Std || r.Key == "DoppelHohl" || r.Key == "DreifachHohl") && RegelAn(r.Key));

            var alle = PlanValidator.Prüfe(
                bel, _blocks, _slots, _grossePausen,
                meldeLeherMinus2: p.MeldeMinus2,
                extraFreieTage: p.ExtraFreieTage,
                lehrerFreiTageMinus2: p.LehrerFreiTageMinus2,
                lehrerFreiTageMinus3: p.LehrerFreiTageMinus3,
                fachraumLimit: RegelAn("Fachraum") ? _fachraumLimit : null,
                verbotMinus2Lehrer: p.VerbotMinus2,
                extraFreieStunden: p.ExtraFreieStunden,
                freieStundenBereich: p.FreieStundenBereich,
                lehrerFreieStundenMinus2: p.LehrerFreieStundenMinus2,
                lehrerFreieStundenMinus3: p.LehrerFreieStundenMinus3,
                lehrerStammdaten: stdNoetig ? p.LehrerStammdaten : null,
                gruppen: p.KlassenGruppen,
                verbotSpäteDoppel: p.VerbotSpäteDoppel && RegelAn("SpaeteDoppel"),
                nurStdLehrer: nurStdLehrer);

            // Mit PM „Verbot -2“ sperrt der Solver auch die -2-Slots der Lehrkräfte;
            // der PlanValidator meldet nur -3 (wie in der Fix-Relax-Auflistung ergänzt).
            if (p.VerbotMinus2)
                for (int b = 0; b < _blocks.Count; b++)
                    for (int s = 0; s < _slots.Count; s++)
                    {
                        if (bel[b, s] != 1) continue;
                        foreach (var l in _blocks[b].Teile.Select(t => t.Lehrer).Distinct())
                            if (l != null && _slots[s].LehrerWunsch.TryGetValue(l, out int lw) && lw == -2)
                                alle.Add(new PlanValidator.Verletzung(
                                    "Zeitwunsch Lehrer -2 (Verbot)", _slots[s].WTag, _slots[s].Stunde,
                                    _blocks[b].UNr, l, "", "Lehrer " + l + " hat -2 (PM „Verbot -2“)"));
                    }

            return alle.Where(WirdGeprueft).ToList();
        }

        private bool WirdGeprueft(PlanValidator.Verletzung v)
        {
            // Offene Stunden stehen im Parkbereich, das ist kein Regelverstoß.
            if (v.Kategorie == "Wochenstunden") return false;
            // „mehr als 2“ steckt vollständig in „Fach/Klasse/Tag (Doppel-Regel)“.
            if (v.Kategorie == "Fach pro Klasse pro Tag") return false;
            if (!_regelJeKategorie.TryGetValue(v.Kategorie, out var regel)) return true;   // Kollisionen, Sperren
            if (_regelnAus.Contains(regel.Key)) return false;
            return !(regel.Std && IstWeich(v) && !_stdWeich);
        }

        // Weich = der Solver bestraft es nur oder ignoriert es; zählt nicht als Verstoß.
        private static bool IstWeich(PlanValidator.Verletzung v) =>
            v.Kategorie.StartsWith("Hinweis", StringComparison.Ordinal) ||
            (v.Kategorie == "Spät-Früh" && v.Details.Contains("-2 (Wunsch)"));

        // Derselbe Verstoß vor und nach einem Zug: ohne die Zahlen aus dem Text, damit
        // „8 statt 6“ -> „7 statt 6“ nicht als neuer Verstoß gilt.
        private string VerstossSchluessel(PlanValidator.Verletzung v)
        {
            if (!_regelJeKategorie.TryGetValue(v.Kategorie, out var regel))
                return v.Kategorie + "|" + v.UNr + "|" + v.Lehrer + "|" + v.Tag + "|" + v.Stunde + "|" + v.Details;
            if (regel.Lehrkraft && regel.Key != "BadUnits")
                return v.Kategorie + "|" + v.Lehrer + "|" + v.Tag;

            string art = v.Details.Contains("(A-Woche") ? "A" : v.Details.Contains("(B-Woche") ? "B"
                       : v.Details.Contains("eigene Doppelstunde") ? "E" : "";
            return v.Kategorie + "|" + v.UNr + "|" + v.Klasse + "|" + v.Fach + "|" + v.Tag + "|" + v.Stunde + "|" + art;
        }

        // Verstöße der Probe, die es im aktuellen Plan nicht oder weniger stark gibt.
        private List<PlanValidator.Verletzung> NeueVerstoesse(int[,] probe, HashSet<string> bewegteLehrer) =>
            PrüfeAusgewählteRegeln(probe, bewegteLehrer)
                .Where(v => !_verstossVorher.TryGetValue(VerstossSchluessel(v), out int vorher) || v.Maß > vorher)
                .ToList();

        // Nach jeder Prüfung des aktuellen Plans (PruefeUndZeigeWarnungen).
        private void MerkeVerstossStand()
        {
            _verstossVorher = new Dictionary<string, int>();
            _stdKacheln = new Dictionary<(string, string, string), HashSet<int>>();
            foreach (var v in _aktuelleVerletzungen)
            {
                string key = VerstossSchluessel(v);
                if (!_verstossVorher.TryGetValue(key, out int alt) || v.Maß > alt) _verstossVorher[key] = v.Maß;

                if (v.Tag.Length > 0 && _regelJeKategorie.TryGetValue(v.Kategorie, out var regel) &&
                    (regel.Std || regel.Key == "DoppelHohl" || regel.Key == "DreifachHohl"))
                    _stdKacheln[(v.Kategorie, v.Lehrer, v.Tag)] = StdStunden(regel.Key, v.Lehrer, v.Tag);
            }
        }

        // Welche Stunden einer Lehrkraft verursachen den StD-Verstoß an diesem Tag?
        private HashSet<int> StdStunden(string regelKey, string lehrer, string tag)
        {
            var tagesSlots = Enumerable.Range(0, _slots.Count)
                .Where(s => _slots[s].WTag == tag).OrderBy(s => _slots[s].Stunde).ToList();
            var bloecke = Enumerable.Range(0, _blocks.Count)
                .Where(b => _blocks[b].Teile.Any(t => t.Lehrer == lehrer)).ToList();
            var belegt = tagesSlots.Select(s => bloecke.Any(b => _belegung[b, s] == 1)).ToList();

            var stunden = new HashSet<int>();
            void Nimm(int i) => stunden.Add(_slots[tagesSlots[i]].Stunde);

            if (regelKey == "StdTag")
            {
                for (int i = 0; i < belegt.Count; i++) if (belegt[i]) Nimm(i);
            }
            else if (regelKey == "StdFolge")
            {
                int grenze = _bewParam.LehrerStammdaten.TryGetValue(lehrer, out var sd) ? sd?.StdFolge ?? int.MaxValue : int.MaxValue;
                for (int i = 0; i < belegt.Count;)
                {
                    int start = i;
                    while (i < belegt.Count && belegt[i]) i++;
                    if (i - start > grenze)
                        for (int k = start; k < i; k++) Nimm(k);
                    if (i == start) i++;
                }
            }
            else   // DoppelHohl, DreifachHohl: Stunde vor und nach der Folge, dazu ihre Vber-Stunden
            {
                var unterrichtsBloecke = bloecke.Where(b => !Hohlstunden.NurVber(_blocks[b], lehrer)).ToList();
                var unterricht = tagesSlots.Select(s => unterrichtsBloecke.Any(b => _belegung[b, s] == 1)).ToList();
                foreach (var (von, laenge) in Hohlstunden.Folgen(Hohlstunden.JePlatz(belegt, unterricht)))
                {
                    if (regelKey == "DoppelHohl" ? laenge != 2 : laenge < 3) continue;
                    for (int i = Math.Max(0, von - 1); i <= von + laenge && i < belegt.Count; i++)
                        if (belegt[i]) Nimm(i);
                }
            }
            return stunden;
        }

        // Kachel-Zuordnung der mit ER dazugekommenen Regeln. null = hier nicht zuständig
        // (dann gelten die Zweige in ErmittleWarnungen).
        private bool? KachelBetroffen(PlanValidator.Verletzung v, UnterrichtsBlock block, int slotIdx)
        {
            string tag = _slots[slotIdx].WTag;
            int stunde = _slots[slotIdx].Stunde;

            if (_stdKacheln.TryGetValue((v.Kategorie, v.Lehrer, v.Tag), out var stunden))
                return v.Tag == tag && stunden.Contains(stunde) && block.Teile.Any(t => t.Lehrer == v.Lehrer);

            if (v.Kategorie == "Fachraum-Limit")
                return v.Tag == tag && v.Stunde == stunde && block.FachraumBedarf(v.Fach) > 0;

            if (v.Kategorie == PlanValidator.KatSpäteDoppel)
                return v.Tag == tag && (stunde == v.Stunde || stunde == v.Stunde + 1) &&
                       v.BetroffeneUNrn != null && v.BetroffeneUNrn.Contains(block.UNr);

            if (v.Kategorie == PlanValidator.KatBadUnits)
                return stunde >= PlanBewertung.ErsteSpaeteStunde &&
                       v.BetroffeneUNrn != null && v.BetroffeneUNrn.Contains(block.UNr) &&
                       !_slots[slotIdx].FixUNrn.Contains(block.UNr);

            if (v.Kategorie == Bereitschaft.Name || v.Kategorie == Bereitschaft.NameHöchstzahl ||
                v.Kategorie == VberErsteStunde.Name)
                return stunde == Bereitschaft.Stunde && (v.Tag == "" || v.Tag == tag) &&
                       v.BetroffeneUNrn != null && v.BetroffeneUNrn.Contains(block.UNr);

            return null;
        }

        // =====================================================
        // Texte
        // =====================================================

        private string VerletzungsText(PlanValidator.Verletzung v, int weitere = 0)
        {
            bool lehrkraft = _regelJeKategorie.TryGetValue(v.Kategorie, out var regel) && regel.Lehrkraft;
            string wer = lehrkraft && !string.IsNullOrWhiteSpace(v.Lehrer) ? v.Lehrer + " – " : "";
            string ort = v.Tag.Length > 0 && !v.Details.Contains(v.Tag)
                ? " " + v.Tag + (v.Stunde > 0 ? " " + v.Stunde : "") : "";
            return wer + v.Kategorie + ort + ": " + v.Details +
                   (weitere > 0 ? " (+" + weitere + " weitere Klassen/Fächer)" : "");
        }

        // Ein gekoppelter Unterricht verletzt eine Regel oft für mehrere Klassen und
        // Fächer zugleich. In Zähler, Liste und Warnung ist das EIN Verstoß.
        private static List<(PlanValidator.Verletzung v, int weitere)> GruppiereVerletzungen(
            IEnumerable<PlanValidator.Verletzung> liste)
        {
            const string unrMarke = "| UNr: ";
            string Unrn(PlanValidator.Verletzung v)
            {
                if (v.BetroffeneUNrn != null && v.BetroffeneUNrn.Count > 0)
                    return string.Join(",", v.BetroffeneUNrn.OrderBy(u => u));
                int i = v.Details.IndexOf(unrMarke, StringComparison.Ordinal);
                if (i >= 0) return v.Details.Substring(i + unrMarke.Length);
                return v.UNr > 0 ? v.UNr.ToString() : v.Lehrer + "/" + v.Klasse + "/" + v.Fach;
            }

            return liste
                .GroupBy(v => (v.Kategorie, v.Tag, v.Stunde, unrn: Unrn(v)))
                .Select(g => (g.First(), g.Count() - 1))
                .ToList();
        }
    }
}
