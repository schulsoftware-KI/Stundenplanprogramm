#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Stundenplan_V2.Vertretung
{
    // =====================================================================
    //  VertretungsService – die Fachlogik von M2.
    //
    //  1) BetroffeneInstanzen: Aus einer erfassten Abwesenheit (Lehrer/Klasse/
    //     Raum, von–bis) und dem Grundplan × Kalender die konkreten
    //     Stunden-Instanzen bilden, die zu vertreten/entfallen sind. Bei
    //     gekoppelten Kursen ist nur der Teil der betroffenen Lehrkraft
    //     betroffen – die Parallelkurse laufen weiter. Raum (R3-D): betroffen
    //     sind die Stunden, die laut Raumplan in dem Raum liegen (ohne Raumplan:
    //     Fachraum vor Stammraum laut UV) – „Raumsperre“.
    //
    //  2) Vorschlaege: Für eine Instanz die geeigneten Vertretungslehrkräfte
    //     ranken. VV (436): Auch Lehrkräfte OHNE VBer werden vorgeschlagen; die
    //     frühere Grenze „nur Stunden 2–5“ gilt nicht mehr. VIER Gruppen, in
    //     dieser Reihenfolge:
    //
    //       GRUPPE 0 – "UV": platzierte UV-Stunde (Fach "UV"/"UV1"/…) in genau
    //         diesem Slot. Übernehmen sie die Vertretung, wird ihre UV-Stunde
    //         ersetzt – der Vertretungszähler wird NICHT erhöht.
    //       GRUPPE 1 – "Vber": platzierte Bereitschaftsstunde (Fach "VBer…") in
    //         genau diesem Slot; der Zähler wird erhöht.
    //       GRUPPE 2 – "freigesetzt" (nur mit Tagesplan): die eigene Stunde der
    //         Lehrkraft in diesem Slot fällt aus, ohne dass sie fehlt (Klasse/Kurs
    //         fehlt, Raumsperre, freie Zeit laut Kalender, Stunde weg verlegt,
    //         vertreten mit „nicht verhindert“).
    //       GRUPPE 3 – "Hohlstunde": echte Lücke zwischen der ersten und der
    //         letzten Stunde des Tages, in jeder Stunde. Vertretungsbereite (VBer
    //         in der UV) stehen innerhalb der Gruppe vorn. Eine überschrittene
    //         Std.Folge ist nur ein Hinweis in der Begründung, kein Ausschluss.
    //
    //     Randstunden (vor der ersten bzw. nach der letzten eigenen Stunde) sind
    //     KEINE Vorschläge – dafür gibt es im Vertretungseditor „andere Lehrkraft …“.
    //
    //     Tagesaktuell (mit VorschlagsKontext): Wer in der Stunde laut Tagesplan
    //     schon unterrichtet oder vertritt, und wer fehlt (Abwesenheit „Lehrer“
    //     oder eigene Stunden wegen der Lehrkraft vertreten/entfallen), ist nie
    //     Kandidat. Ohne Kontext gilt nur der Grundplan. Die ausfallende
    //     Lehrkraft selbst ist nie Kandidat. Innerhalb jeder Gruppe: fachnah,
    //     fairer Ausgleich (kleiner Saldo zuerst, V4 283), Name.
    // =====================================================================

    /// <summary>Herkunft eines Vorschlags.</summary>
    public enum VorschlagQuelle { Uv, Vber, Freigesetzt, Hohlstunde }

    /// <summary>
    /// VV (436): tagesaktueller Rahmen für <see cref="VertretungsService.Vorschlaege"/>. Ohne Kontext zählt nur der
    /// Grundplan (wie bis V4b).
    /// </summary>
    public class VorschlagsKontext
    {
        /// <summary>Effektiver Tagesplan des Datums (Buchungen eingerechnet).</summary>
        public Tagesplan? Tag { get; set; }
        /// <summary>Abwesenheiten (gespeicherte und gerade erfasste).</summary>
        public IEnumerable<Abwesenheit>? Abwesenheiten { get; set; }
    }

    /// <summary>
    /// Aktuelle Auswahl, die zwischen „Vertretung erfassen" und dem
    /// Tagesvertretungseditor synchronisiert wird. Nur gesetzte (nicht-null)
    /// Felder werden vom Empfänger übernommen.
    /// </summary>
    public class VertretungsAuswahl
    {
        public DateTime? Datum { get; set; }
        public string? Lehrer { get; set; }
        public string? Klasse { get; set; }
    }

    /// <summary>
    /// Gemeinsame Schnittstelle der beiden Vertretungsfenster für die Kopplung:
    /// Auswahl übernehmen und Daten neu laden. So kann jedes Fenster sein
    /// Partnerfenster direkt ansprechen (gleicher UI-Thread).
    /// </summary>
    public interface IVertretungsFenster
    {
        /// <summary>Übernimmt die Auswahl (Datum/Lehrer/Klasse) vom Partnerfenster.</summary>
        void UebernehmeAuswahl(VertretungsAuswahl auswahl);

        /// <summary>Lädt die Vertretungsdaten neu aus der Datei und zeichnet neu.</summary>
        void NeuLaden();
    }

    /// <summary>Ein gerankter Vertretungsvorschlag für eine Stunde.</summary>
    public class VertreterVorschlag
    {
        public string Lehrer { get; set; } = "";
        public bool Fachnah { get; set; }
        public bool Vertretungsbereit { get; set; }
        public int AktuellerZaehler { get; set; }   // V4 (283): Saldo der Lehrkraft (Summe ihrer Zählwerte, 274)
        /// <summary>VV (436): Das Füllen der Lücke überschreitet die Std.Folge der Lehrkraft (nur Hinweis).</summary>
        public bool StdFolgeUeberschritten { get; set; }

        /// <summary>Herkunft (Gruppe) des Vorschlags.</summary>
        public VorschlagQuelle Quelle { get; set; } = VorschlagQuelle.Hohlstunde;

        /// <summary>Kurzbegründung für die Anzeige.</summary>
        public string Begruendung
        {
            get
            {
                var teile = new List<string>();
                teile.Add(Quelle switch
                {
                    VorschlagQuelle.Uv          => "UV → wird ersetzt, ohne Zähler",
                    VorschlagQuelle.Vber        => "Vber → wird durch Vertretung ersetzt",
                    VorschlagQuelle.Freigesetzt => "freigesetzt",
                    _                           => "Hohlstunde"
                });
                teile.Add(Fachnah ? "fachgerecht" : "fachfremd");
                teile.Add($"Saldo {Zaehlung.WertText(AktuellerZaehler)}");
                if (StdFolgeUeberschritten) teile.Add("Std.Folge überschritten");
                return string.Join(", ", teile);
            }
        }
    }

    public static class VertretungsService
    {
        /// <summary>
        /// Bildet die betroffenen Stunden-Instanzen einer Abwesenheit über ihren
        /// Zeitraum. Am ersten Tag erst ab VonStunde, am letzten Tag bis
        /// BisStunde, an Tagen dazwischen ganztägig. Werte &lt;= 0 bei Von/Bis
        /// Stunde gelten als unbegrenzt.
        /// </summary>
        public static List<StundenInstanz> BetroffeneInstanzen(
            Abwesenheit abw, PlanDaten plan, SchuljahrKalender kal)
        {
            var result = new List<StundenInstanz>();
            if (abw == null) return result;

            // Für jeden Schultag im Zeitraum (Klassenbezug beachtet Klassen-
            // freie Zeiten; bei Lehrer/Raum zählt die ganze Schule).
            string? klasseFilter = abw.Subjekt == AbwesenheitsSubjekt.Klasse ? abw.Name : null;

            foreach (var datum in kal.Schultage(abw.VonDatum, abw.BisDatum, klasseFilter))
            {
                string? wtag = kal.RasterTagFuer(datum);
                if (wtag == null) continue;

                int minSt = (datum.Date == abw.VonDatum.Date && abw.VonStunde > 0)
                    ? abw.VonStunde : int.MinValue;
                int maxSt = (datum.Date == abw.BisDatum.Date && abw.BisStunde > 0)
                    ? abw.BisStunde : int.MaxValue;

                // Alle Slots dieses Wochentags.
                foreach (var kv in plan.Belegung)
                {
                    if (!string.Equals(kv.Key.WTag, wtag, StringComparison.OrdinalIgnoreCase)) continue;
                    int stunde = kv.Key.Stunde;
                    if (stunde < minSt || stunde > maxSt) continue;

                    foreach (int unr in kv.Value)
                    {
                        if (!plan.Unterrichte.TryGetValue(unr, out var teile)) continue;
                        foreach (var teil in teile)
                        {
                            // Pseudofächer (PSF…) müssen nicht vertreten werden.
                            if (teil.IstPseudo) continue;
                            // R3-D: Raum laut Raumplan, sonst Fachraum vor Stammraum (wie die App).
                            string? raum = PlanRaeume.RaumVon(plan, kv.Key.WTag, stunde, unr, teil);
                            if (!Betrifft(abw, teil, raum)) continue;
                            result.Add(new StundenInstanz
                            {
                                Datum = datum,
                                Stunde = stunde,
                                UNr = unr,
                                Lehrer = teil.Lehrer,
                                Fach = teil.Fach,
                                Klassen = new List<string>(teil.Klassen),
                                Raum = raum
                            });
                        }
                    }
                }
            }

            return result
                .OrderBy(i => i.Datum)
                .ThenBy(i => i.Stunde)
                .ThenBy(i => string.Join(",", i.Klassen))
                .ToList();
        }

        private static bool Betrifft(Abwesenheit abw, TeilInfo teil, string? raum)
        {
            switch (abw.Subjekt)
            {
                case AbwesenheitsSubjekt.Lehrer:
                    return string.Equals(teil.Lehrer, abw.Name, StringComparison.OrdinalIgnoreCase);
                case AbwesenheitsSubjekt.Klasse:
                    return teil.Klassen.Contains(abw.Name, StringComparer.OrdinalIgnoreCase);
                case AbwesenheitsSubjekt.Raum:
                    // R3-D: der Raum, in dem die Stunde liegt (bei „A~B“ jeder der Räume).
                    var gesperrt = PlanRaeume.Zerlege(abw.Name);
                    return PlanRaeume.Zerlege(raum).Any(r => gesperrt.Contains(r, StringComparer.OrdinalIgnoreCase));
                default:
                    return false;
            }
        }

        /// <summary>
        /// Gerankte Vertretungsvorschläge für eine Instanz (Gruppen und Reihenfolge: Kopf dieser Datei).
        /// <paramref name="zaehlerProLehrer"/> liefert je Lehrkraft den Saldo (VertretungsZaehler.SaldoProLehrer, 283) für den
        /// fairen Ausgleich (fehlt eine Lehrkraft, gilt 0). Mit <paramref name="kontext"/> (VV, 436) werden Tagesplan und
        /// Abwesenheiten berücksichtigt; ohne nur der Grundplan.
        /// </summary>
        public static List<VertreterVorschlag> Vorschlaege(
            StundenInstanz inst, PlanDaten plan, SchuljahrKalender kal,
            IDictionary<string, int>? zaehlerProLehrer = null, VorschlagsKontext? kontext = null)
        {
            var result = new List<VertreterVorschlag>();
            string? wtag = kal.RasterTagFuer(inst.Datum);
            if (wtag == null) return result;
            int st = inst.Stunde;

            var tp = kontext?.Tag;
            if (tp != null && (!tp.IstSchultag || tp.Datum.Date != inst.Datum.Date)) tp = null;
            var abwesenheiten = kontext?.Abwesenheiten?.ToList() ?? new List<Abwesenheit>();

            int Zaehler(string l)
                => (zaehlerProLehrer != null && zaehlerProLehrer.TryGetValue(l, out int zz)) ? zz : 0;
            bool IstOrig(string l) => Cmp.Equals(l, inst.Lehrer);
            bool IstDieseStunde(TagesZelle c)
                => c.Stunde == st && c.UNr == inst.UNr && Cmp.Equals(c.OriginalLehrer, inst.Lehrer);

            var echtImSlot = plan.LehrerImSlot(wtag, st);
            var vergeben = new HashSet<string>(Cmp);

            VertreterVorschlag Neu(string l, VorschlagQuelle q, bool bereit) => new()
            {
                Lehrer = l, Quelle = q, Fachnah = plan.Fachnah(l, inst.Fach),
                Vertretungsbereit = bereit, AktuellerZaehler = Zaehler(l)
            };

            // Wer kommt überhaupt in Frage (nicht die ausfallende Lehrkraft, nicht belegt, nicht abwesend)?
            bool Frei(string l)
            {
                if (IstOrig(l)) return false;
                if (tp == null) return !echtImSlot.Contains(l);
                if (Belegt(tp, l, st, IstDieseStunde)) return false;
                return !Fehlt(tp, abwesenheiten, l, inst.Datum, st);
            }

            // --- Gruppe 0: platzierte UV-Stunde (ganz oben, ohne Zählererhöhung) ---
            foreach (var l in plan.AlleLehrer)
            {
                if (!plan.HatUvImSlot(l, wtag, st) || !Frei(l)) continue;
                vergeben.Add(l);
                result.Add(Neu(l, VorschlagQuelle.Uv, plan.Vertretungsbereit.Contains(l)));
            }

            // --- Gruppe 1: platzierte Vber-Stunde in genau diesem Slot ---
            foreach (var l in plan.AlleLehrer)
            {
                if (vergeben.Contains(l) || !plan.HatVberImSlot(l, wtag, st) || !Frei(l)) continue;
                vergeben.Add(l);
                result.Add(Neu(l, VorschlagQuelle.Vber, true));
            }

            // --- Gruppe 2: freigesetzt (nur tagesaktuell) ---
            if (tp != null)
            {
                foreach (var l in plan.AlleLehrer)
                {
                    if (vergeben.Contains(l) || !Frei(l)) continue;
                    if (!tp.InStunde(st).Any(c => !IstDieseStunde(c) && Cmp.Equals(c.OriginalLehrer, l)
                                                  && !IstOhneUnterricht(c.Fach) && IstFreigesetzt(c))) continue;
                    vergeben.Add(l);
                    result.Add(Neu(l, VorschlagQuelle.Freigesetzt, plan.Vertretungsbereit.Contains(l)));
                }
            }

            // --- Gruppe 3: echte Lücke im Tag (ohne Grenze 2–5, auch ohne VBer) ---
            foreach (var l in plan.AlleLehrer)
            {
                if (vergeben.Contains(l) || !Frei(l)) continue;
                var stunden = StundenImHaus(plan, tp, l, wtag);
                stunden.Remove(st);
                if (stunden.Count == 0 || st <= stunden.Min || st >= stunden.Max) continue;   // Randstunde → keine Lücke
                var v = Neu(l, VorschlagQuelle.Hohlstunde, plan.Vertretungsbereit.Contains(l));
                if (plan.StdFolge.TryGetValue(l, out var sf) && sf.HasValue)
                {
                    int links = 0; for (int j = st - 1; stunden.Contains(j); j--) links++;
                    int rechts = 0; for (int j = st + 1; stunden.Contains(j); j++) rechts++;
                    v.StdFolgeUeberschritten = links + 1 + rechts > sf.Value;
                }
                result.Add(v);
            }

            return result
                .OrderBy(v => (int)v.Quelle)
                .ThenByDescending(v => v.Quelle == VorschlagQuelle.Hohlstunde && v.Vertretungsbereit)
                .ThenByDescending(v => v.Fachnah)
                .ThenBy(v => v.AktuellerZaehler)
                .ThenBy(v => v.Lehrer, Cmp)
                .ToList();
        }

        // =====================================================================
        //  VV (436): tagesaktuelle Hilfen – auch für „andere Lehrkraft …“
        // =====================================================================

        private static readonly StringComparer Cmp = StringComparer.OrdinalIgnoreCase;

        /// <summary>Pseudofächer, die keinen Unterricht einer Lerngruppe darstellen (UV, VBer, PSF, ufrei, NuHo).</summary>
        public static bool IstOhneUnterricht(string? fach)
        {
            string f = (fach ?? "").Trim();
            return TeilInfo.IstUvFach(f) || TeilInfo.IstVberFach(f) || TeilInfo.IstPseudoFach(f)
                   || Cmp.Equals(f, "ufrei") || f.StartsWith("NuHo", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Pseudofächer, die die Lehrkraft für Vertretungen freigeben (UV, VBer, ufrei, NuHo – nicht PSF).</summary>
        public static bool GibtFrei(string? fach)
            => IstOhneUnterricht(fach) && !TeilInfo.IstPseudoFach(fach);

        /// <summary>Die Lehrkraft, die in der Zelle tatsächlich vor der Klasse steht (EVA ohne Aufsicht: niemand).</summary>
        private static string? Haelt(TagesZelle c)
        {
            if (c.IstFrei || c.FreiLautKalender != null) return null;
            if (c.Status == ZellStatus.EVA && string.IsNullOrWhiteSpace(c.Eintrag?.VertretungsLehrer)) return null;
            return string.IsNullOrWhiteSpace(c.Lehrer) ? null : c.Lehrer;
        }

        /// <summary>Unterrichtet oder vertritt die Lehrkraft in der Stunde laut Tagesplan (UV/VBer/ufrei/NuHo zählen nicht)?</summary>
        public static bool Belegt(Tagesplan tp, string lehrer, int stunde, Func<TagesZelle, bool>? ausser = null)
            => tp.InStunde(stunde).Any(c => (ausser == null || !ausser(c)) && Cmp.Equals(Haelt(c), lehrer)
                                            && !(c.Status == ZellStatus.Normal && GibtFrei(c.Fach)));

        /// <summary>Zelle, mit der die Lehrkraft in der Stunde belegt ist (für die Rückfrage), sonst null.</summary>
        public static TagesZelle? BelegtMit(Tagesplan tp, string lehrer, int stunde, Func<TagesZelle, bool>? ausser = null)
            => tp.InStunde(stunde).FirstOrDefault(c => (ausser == null || !ausser(c)) && Cmp.Equals(Haelt(c), lehrer)
                                                       && !(c.Status == ZellStatus.Normal && GibtFrei(c.Fach)));

        /// <summary>Fällt die eigene Stunde wegen der Lehrkraft aus (Entfall „Lehrkraft fehlt“ bzw. von anderen gehalten)?</summary>
        private static bool FaelltWegenLehrkraftAus(TagesZelle c)
        {
            var e = c.Eintrag;
            if (e == null || c.FreiLautKalender != null) return false;
            switch (c.Status)
            {
                case ZellStatus.Entfall:
                    return e.Anlass == null || e.Anlass == EntfallAnlass.Lehrkraft;
                case ZellStatus.Vertreten:
                case ZellStatus.Betreuung:
                case ZellStatus.EVA:
                case ZellStatus.Zusammenlegung:
                    return e.AnlassAusfall != AusfallAnlass.NichtVerhindert
                           && !Cmp.Equals(e.VertretungsLehrer ?? "", c.OriginalLehrer);
                default:
                    return false;
            }
        }

        /// <summary>Ist die Lehrkraft durch den Ausfall dieser (eigenen) Stunde frei, ohne selbst zu fehlen?</summary>
        private static bool IstFreigesetzt(TagesZelle c)
        {
            if (c.FreiLautKalender != null) return true;
            if (c.Status == ZellStatus.VerlegtWeg) return true;
            var e = c.Eintrag;
            if (e == null) return false;
            if (c.Status == ZellStatus.Entfall)
                return e.Anlass == EntfallAnlass.Klasse || e.Anlass == EntfallAnlass.Raum || e.Anlass == EntfallAnlass.FreieZeit;
            if (c.Status is ZellStatus.Vertreten or ZellStatus.Betreuung or ZellStatus.EVA or ZellStatus.Zusammenlegung)
                return e.AnlassAusfall == AusfallAnlass.NichtVerhindert;
            return false;
        }

        /// <summary>
        /// Fehlt die Lehrkraft in der Stunde? Abwesenheit „Lehrer“, die die Stunde deckt; sonst laut Buchungen: die eigene
        /// Stunde fällt wegen der Lehrkraft aus, die Stunde liegt zwischen zwei solchen Stunden, oder alle eigenen Stunden
        /// des Tages fallen wegen der Lehrkraft aus.
        /// </summary>
        public static bool Fehlt(Tagesplan? tp, IEnumerable<Abwesenheit> abwesenheiten, string lehrer, DateTime datum, int stunde)
            => FehltText(tp, abwesenheiten, lehrer, datum, stunde) != null;

        /// <summary>Wie <see cref="Fehlt"/>, mit kurzem Text (sonst null).</summary>
        public static string? FehltText(Tagesplan? tp, IEnumerable<Abwesenheit> abwesenheiten, string lehrer, DateTime datum, int stunde)
        {
            var a = abwesenheiten.FirstOrDefault(x => x.Subjekt == AbwesenheitsSubjekt.Lehrer
                                                      && Cmp.Equals(x.Name?.Trim() ?? "", lehrer)
                                                      && PlanRaeume.Deckt(x, datum, stunde));
            if (a != null) return $"fehlt (Abwesenheit {a.VonDatum:dd.MM.}–{a.BisDatum:dd.MM.})";
            if (tp == null) return null;

            var eigene = tp.Zellen.Where(c => Cmp.Equals(c.OriginalLehrer, lehrer) && !IstOhneUnterricht(c.Fach)
                                              && c.Status != ZellStatus.VerlegtHin).ToList();
            var aus = eigene.Where(FaelltWegenLehrkraftAus).Select(c => c.Stunde).ToList();
            if (aus.Count == 0) return null;
            if (aus.Contains(stunde) || (aus.Any(s => s < stunde) && aus.Any(s => s > stunde)) || eigene.All(FaelltWegenLehrkraftAus))
                return "fehlt laut Buchungen";
            return null;
        }

        /// <summary>
        /// Stunden des Tages, in denen die Lehrkraft im Haus ist (Unterricht, Vertretung, UV/VBer-Stunde) – mit Tagesplan
        /// tagesaktuell, sonst laut Grundplan.
        /// </summary>
        public static SortedSet<int> StundenImHaus(PlanDaten plan, Tagesplan? tp, string lehrer, string wtag)
        {
            if (tp != null)
                return new SortedSet<int>(tp.Zellen.Where(c => Cmp.Equals(Haelt(c), lehrer)).Select(c => c.Stunde));
            return plan.LehrerStundenAmTag.TryGetValue(lehrer, out var proTag) && proTag.TryGetValue(wtag, out var belegt)
                ? new SortedSet<int>(belegt) : new SortedSet<int>();
        }
    }
}
