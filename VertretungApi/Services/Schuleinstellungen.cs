using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using VertretungApi.Data;
using VertretungApi.Model;

namespace VertretungApi.Services;

// =====================================================================
//  P3 – E-1 Schuleinstellungen in der App (Entscheidungen 138–141, 199–203).
//
//  Katalog: welche Schulwerte es gibt (Gruppe, Typ, Hilfetext, Standard, Frage an den DSB).
//  Schuleinstellungen (Singleton): liest die Tabelle „Einstellungen“ mit Zwischenspeicher und
//  löst die Werte auf (SchulWerte). Eine Änderung in der App verwirft den Zwischenspeicher – sie
//  wirkt also sofort, ohne Neustart (139).
//
//  Reihenfolge je Schlüssel: Zeile in der Datenbank (Wert null = Standard) → nur wenn die Zeile fehlt:
//  Wert aus appsettings (Startwert, z. B. „Klassenbuch:ErfassungAb“) → Standard. Beim ersten Start mit
//  E-1 legt Uebernehmen() die Zeilen an und übernimmt dabei die Dateiwerte (140); danach gelten nur
//  noch die Zeilen, Dateiwerte dieser Schlüssel werden ignoriert (Hinweis im Log, wenn sie abweichen).
//
//  Standardwerte ohne schulspezifische Konstanten (138): Schuljahr nach dem Datum (ab 1. August das
//  neue), „Erfassung ab“ = erster Schultag laut Kalender, „Thema ab“ = „Erfassung ab“, 2. Halbjahr =
//  1. Februar (wie bisher in FehlzeitenService.HalbjahrAb).
//
//  P4a (5.3a, Entscheidungen 208, 209): zwei neue Fristen in der Karte „Datenschutz“ – Abwesenheitsgründe der
//  Vertretungen und Konten abgegangener Schüler (Standard 0 = nichts wird gelöscht, 70). Die Protokolle der
//  SchILD-Importe fallen jetzt unter „Aufbewahrung der Protokolle“ (202). Die neuen Zeilen legt Uebernehmen()
//  beim ersten Start mit P4a an („2 neue Einstellung(en) angelegt“, alle mit Standard).
//
//  P6a (Entscheidungen 226, 228): drei Schalter in der Karte „Anmeldung“ – Pflicht zum zweiten Faktor für Admins (nur
//  Entwicklung; im Echtbetrieb immer an), für Klassenleitung/Stufenkoordination und für alle Lehrkräfte (Standard aus).
//  „Aufbewahrung der Protokolle“ gilt jetzt auch für das Anmeldeprotokoll. Gelesen werden die Schalter bei jeder
//  Anfrage aus dem Zwischenspeicher (FaktorPflichtAsync) – ohne Kalenderabfrage.
//
//  P6b (Entscheidungen 233, 236): zwei Schalter in der Karte „Datenschutz“ – „Leseprotokoll“ (Standard aus, 70) und
//  „Grund der Entschuldigung erfassen“ (Standard an = wie bisher). Das Leseprotokoll fragt ihn bei jeder Ansicht aus dem
//  Zwischenspeicher ab (LeseprotokollAn) – ohne Kalender. „Aufbewahrung der Protokolle“ gilt auch für das Leseprotokoll.
//
//  P5c-2 (Entscheidung 266): Frist „Klassenbuchdaten ganzer Schuljahre behalten … Jahre nach dem Ende des Schuljahres“
//  (Karte „Datenschutz“, Standard 0 = nicht löschen, 1–15). Sie löscht nie selbst (241) – sie gibt nur im Jahresablauf den
//  Knopf „Schuljahr … löschen…“ frei (Services/JahresablaufLoeschen.cs). Deshalb ist sie keine „Loescht“-Frist: keine
//  Rückfrage mit Zahl beim Verkürzen, kein Aufräumen nach dem Speichern; die Antwort nennt, ab wann welches Jahr löschbar ist.
//
//  P7a (Entscheidungen 254, 350, 355): Karte „Sekretariat“ – Fehlmeldungen durch das Sekretariat an/aus (Standard aus, 70),
//  Grenzen rückwirkend/im Voraus in Schultagen (0 bzw. 5), „gilt als Entschuldigung“ (aus) und Pflicht zum zweiten Faktor
//  (an). Gelesen über SekretariatAsync bzw. FaktorPflichtAus – nur aus dem Zwischenspeicher. Die Zeilen legt Uebernehmen()
//  beim ersten Start mit P7a an („5 neue Einstellung(en) angelegt“).
//
//  P7b-1 (Entscheidungen 150, 151, 358, 361): Karte „Schüler“ – Hausaufgaben und Themen für Schülerinnen und Schüler je
//  Sek I/Sek II (Standard an = wie bisher, 24, 30, 70; Nutzer 30.11.2026 auch für die Themen). Karte „Eltern“ – Elternzugang
//  an/aus (aus), was Eltern sehen je Bereich und Sek I/Sek II (aus; Hausaufgaben und Themen nur, wenn auch der Schalter für
//  Schüler an ist), Konten je Kind (2), Gültigkeit der Codes (14 Tage), Codes durch das Sekretariat (aus). Gelesen über
//  SchuelerAsync bzw. ElternAsync – nur aus dem Zwischenspeicher („16 neue Einstellung(en) angelegt“).
//
//  P7b-2 (153, 350, 362, 363; Nutzer 01.12.2026): Karte „Eltern“ – Einträge zum Kind je Sek I/Sek II und je Kategorie
//  (sichtbar nur, was nach dem Einschalten verfasst wurde: „geändert am“ der Zeile, MerktEinschalten), Krankmeldung je Sek I/
//  Sek II, „gilt als Entschuldigung“, „im Voraus“; Karte „Schüler“ – Volljährige melden sich selbst krank. Im Echtbetrieb
//  lassen sich die Sek-II-Schalter der Eltern erst einschalten, wenn alle aktuellen Sek-II-Schüler „volljährig ab“ haben
//  (351, EinstellungenController). „12 Einstellung(en) angelegt“.
// =====================================================================

public enum EinstellungsTyp { Text, Schuljahr, Datum, Zahl, Schalter }

public sealed record EinstellungsGruppe(string Id, string Titel, string Text);

/// <summary>Beschreibung einer Einstellung.</summary>
/// <param name="DateiSchluessel">Schlüssel in appsettings, aus dem der Startwert übernommen wird (140).</param>
/// <param name="StandardWert">Standard für Text/Zahl/Schalter (null: berechnet bzw. leer).</param>
/// <param name="DsbFrage">gesetzt = Datenschutzwirkung: Frage an den DSB und „abgestimmt am / mit“ (141).</param>
/// <param name="NullText">Text für den Wert 0 bei Zahlen (z. B. „aus“).</param>
/// <param name="Loescht">Eine kürzere Frist löscht Datensätze – vorher zählen und nachfragen (141).</param>
public sealed record EinstellungsDef(
    string Schluessel, string Gruppe, string Titel, EinstellungsTyp Typ, string Hilfe, string StandardText,
    string? DateiSchluessel = null, string? StandardWert = null, string? DsbFrage = null,
    int Min = 0, int Max = 0, int MaxLaenge = 0, string? Einheit = null, string? NullText = null, bool Loescht = false)
{
    public bool MitDsb => DsbFrage != null;
}

public static class EinstellungsKatalog
{
    public const string SchuleName = "Schule.Name";
    public const string SchuleKurzname = "Schule.Kurzname";
    public const string Schuljahr = "Schuljahr.Aktuell";
    public const string ErfassungAb = "Schuljahr.ErfassungAb";
    public const string ThemaAb = "Schuljahr.ThemaAb";
    public const string HalbjahrAb = "Schuljahr.HalbjahrAb";
    public const string EintraegeLoeschen = "Datenschutz.EintraegeLoeschenNachTagen";
    public const string GruendeLoeschen = "Datenschutz.GruendeLoeschenNachTagen";             // P4a (208)
    public const string AbgangKontenLoeschen = "Datenschutz.AbgangKontenLoeschenNachTagen";   // P4a (208)
    public const string SchuljahrBehalten = "Datenschutz.SchuljahrBehaltenJahre";            // P5c-2 (266)
    public const string ProtokollTage = "Datenschutz.ProtokollTage";
    public const string BerichteNurAdmin = "Datenschutz.BerichteNurAdmin";
    public const string Leseprotokoll = "Datenschutz.Leseprotokoll";                     // P6b (233)
    public const string GrundErfassen = "Datenschutz.GrundErfassen";                     // P6b (236)
    public const string SitzungStunden = "Anmeldung.SitzungStunden";
    public const string AngemeldetBleibenTage = "Anmeldung.AngemeldetBleibenTage";
    public const string FaktorPflichtAdmin = "Anmeldung.FaktorPflichtAdmin";             // P6a (226)
    public const string FaktorPflichtLeitung = "Anmeldung.FaktorPflichtLeitung";         // P6a (226)
    public const string FaktorPflichtLehrkraefte = "Anmeldung.FaktorPflichtLehrkraefte"; // P6a (226)
    public const string SekretariatAn = "Sekretariat.An";                                // P7a (254)
    public const string SekretariatRueckwirkend = "Sekretariat.Rueckwirkend";            // P7a
    public const string SekretariatImVoraus = "Sekretariat.ImVoraus";                    // P7a
    public const string SekretariatEntschuldigung = "Sekretariat.GiltAlsEntschuldigung"; // P7a (350)
    public const string SekretariatFaktorPflicht = "Sekretariat.FaktorPflicht";          // P7a (355)
    public const string SchuelerHausaufgabenSekI = "Schueler.HausaufgabenSekI";          // P7b-1 (361)
    public const string SchuelerHausaufgabenSekII = "Schueler.HausaufgabenSekII";        // P7b-1 (361)
    public const string SchuelerThemenSekI = "Schueler.ThemenSekI";                      // P7b-1 (361)
    public const string SchuelerThemenSekII = "Schueler.ThemenSekII";                    // P7b-1 (361)
    public const string ElternAn = "Eltern.An";                                          // P7b-1 (149, 254)
    public const string ElternPlanSekI = "Eltern.PlanSekI";                              // P7b-1 (150)
    public const string ElternPlanSekII = "Eltern.PlanSekII";
    public const string ElternFehlzeitenSekI = "Eltern.FehlzeitenSekI";
    public const string ElternFehlzeitenSekII = "Eltern.FehlzeitenSekII";
    public const string ElternHausaufgabenSekI = "Eltern.HausaufgabenSekI";
    public const string ElternHausaufgabenSekII = "Eltern.HausaufgabenSekII";
    public const string ElternThemenSekI = "Eltern.ThemenSekI";                          // P7b-1 (361)
    public const string ElternThemenSekII = "Eltern.ThemenSekII";
    public const string ElternKontenJeKind = "Eltern.KontenJeKind";                      // P7b-1 (151)
    public const string ElternCodeTage = "Eltern.CodeTage";                              // P7b-1 (151)
    public const string ElternCodesSekretariat = "Eltern.CodesSekretariat";              // P7b-1 (358)
    public const string ElternEintraegeSekI = "Eltern.EintraegeSekI";                    // P7b-2 (362)
    public const string ElternEintraegeSekII = "Eltern.EintraegeSekII";
    public const string ElternEintragLob = "Eltern.Eintrag.Lob";                         // P7b-2 (362, je Kategorie)
    public const string ElternEintragHinweis = "Eltern.Eintrag.Hinweis";
    public const string ElternEintragErmahnung = "Eltern.Eintrag.Ermahnung";
    public const string ElternEintragHausaufgabe = "Eltern.Eintrag.HausaufgabeVergessen";
    public const string ElternEintragMaterial = "Eltern.Eintrag.MaterialVergessen";
    public const string ElternKrankmeldungSekI = "Eltern.KrankmeldungSekI";              // P7b-2 (153)
    public const string ElternKrankmeldungSekII = "Eltern.KrankmeldungSekII";
    public const string ElternEntschuldigung = "Eltern.GiltAlsEntschuldigung";           // P7b-2 (350)
    public const string ElternImVoraus = "Eltern.ImVoraus";                              // P7b-2 (153)
    public const string SchuelerKrankmeldung = "Schueler.KrankmeldungVolljaehrig";       // P7b-2 (Nutzer 01.12.2026)

    /// <summary>
    /// P7b-2 (362): Kategorien der Schülereinträge, die der Admin für Eltern freigeben kann (Vorkommnis gibt es nur als
    /// Klasseneintrag – Eltern sehen nie Klasseneinträge).
    /// </summary>
    public static readonly IReadOnlyList<(KbEintragKategorie Kategorie, string Schluessel)> ElternEintragKategorien = new[]
    {
        (KbEintragKategorie.Lob, ElternEintragLob),
        (KbEintragKategorie.Hinweis, ElternEintragHinweis),
        (KbEintragKategorie.Ermahnung, ElternEintragErmahnung),
        (KbEintragKategorie.HausaufgabeVergessen, ElternEintragHausaufgabe),
        (KbEintragKategorie.MaterialVergessen, ElternEintragMaterial),
    };

    /// <summary>
    /// P7b-2 (362): Bei diesen Schaltern ist „geändert am“ der Zeitpunkt des Einschaltens – Eltern sehen nur Einträge, die danach
    /// verfasst wurden. Eine Änderung nur der DSB-Angaben verschiebt ihn nicht (EinstellungenController).
    /// </summary>
    public static bool MerktEinschalten(string schluessel)
        => schluessel is ElternEintraegeSekI or ElternEintraegeSekII
           || ElternEintragKategorien.Any(k => k.Schluessel == schluessel);

    /// <summary>P7b-2 (351): Schalter der Eltern für Sek II – im Echtbetrieb erst, wenn „volljährig ab“ für alle bekannt ist.</summary>
    public static bool ElternSekII(string schluessel)
        => schluessel is ElternPlanSekII or ElternFehlzeitenSekII or ElternHausaufgabenSekII or ElternThemenSekII
            or ElternEintraegeSekII or ElternKrankmeldungSekII;

    public const int MaxAbgestimmtMit = 120;

    public static readonly IReadOnlyList<EinstellungsGruppe> Gruppen = new[]
    {
        new EinstellungsGruppe("schule", "Schule",
            "Name und Kurzname der Schule. Beide sind auch vor der Anmeldung sichtbar (Anmeldeseite, Name der App)."),
        new EinstellungsGruppe("schuljahr", "Schuljahr",
            "Gelten für das ganze Schuljahr. Daten müssen im Schuljahr laut Kalender liegen (der Kalender kommt mit " +
            "„Grundplan veröffentlichen…“ aus dem Desktop)."),
        new EinstellungsGruppe("datenschutz", "Datenschutz",
            "Vor dem Echtbetrieb mit der bzw. dem Datenschutzbeauftragten abstimmen und „abgestimmt am / mit“ eintragen. " +
            "Eine kürzere Frist löscht ältere Daten sofort – vorher steht da, wie viele."),
        new EinstellungsGruppe("anmeldung", "Anmeldung",
            "Dauer und „Angemeldet bleiben“ gelten für neue Anmeldungen; bestehende laufen bis zu ihrem Ende. Die Pflicht " +
            "zum zweiten Faktor gilt ab dem nächsten Abruf. Vor dem Echtbetrieb mit der bzw. dem Datenschutzbeauftragten " +
            "abstimmen."),
        // P7a (254): Fehlmeldungen durch das Sekretariat
        new EinstellungsGruppe("sekretariat", "Sekretariat",
            "Konten mit der Rolle „Sekretariat“ tragen telefonische bzw. persönliche Fehlmeldungen ein („fehlt ab … bis …“). " +
            "Sie sehen nur die Schülersuche (Name, Klasse) und ihre eigenen Meldungen von heute – keine Fehlzeiten, Pläne oder " +
            "Klassenbücher. Die Meldung erscheint bei der Klassenleitung bzw. Stufenkoordination (Klassenbuch → „Meldungen“) und " +
            "im Stundenblatt als „abgemeldet“. Konten legt der Admin an (Konten verwalten → „Neues Konto“, Rolle Sekretariat). " +
            "Vor dem Echtbetrieb mit der bzw. dem Datenschutzbeauftragten abstimmen."),
        // P7b-1 (361): was Schülerinnen und Schüler in der App sehen
        new EinstellungsGruppe("schueler", "Schüler",
            "Was Schülerinnen und Schüler in der App sehen – getrennt für Sek I (Klassen 5–10) und Sek II (EF, Q1, Q2). Ihren " +
            "Plan und ihre Fehlzeiten sehen sie immer. Hausaufgaben erscheinen nur, wenn außerdem die Lehrkraft sie für den " +
            "Unterricht sichtbar geschaltet hat. Ausschalten wirkt sofort (auch auf die Hausaufgaben- und Themenliste der Eltern). " +
            "Volljährige können sich selbst krank melden, wenn der Schalter dafür an ist; ab der Volljährigkeit entscheiden sie im " +
            "Kontomenü, ob ihre Eltern weiter sehen dürfen."),
        // P7b-1 (149–157, 254): Elternzugang
        new EinstellungsGruppe("eltern", "Eltern",
            "Eltern richten ihr Konto selbst mit einem Code ein, den die Klassenleitung bzw. Stufenkoordination (oder der Admin) " +
            "beim Kind ausgibt (Klassenbuch → Klassen → Schüler → „Elternzugang…“). Es werden keine Elterndaten aus SchILD " +
            "übernommen. Eltern sehen nur ihre verknüpften Kinder und nur die Bereiche, die hier für Sek I bzw. Sek II an sind – " +
            "Hausaufgaben und Themen nur, wenn das Kind sie selbst sieht (Karte „Schüler“). Krankmeldungen der Eltern erscheinen " +
            "bei der Klassenleitung bzw. Stufenkoordination unter „Meldungen“. Ab „volljährig ab“ ruht der Zugang, außer das Kind " +
            "erlaubt ihn weiter. Vor dem Echtbetrieb mit der bzw. dem Datenschutzbeauftragten abstimmen (auch " +
            "Datenschutzhinweise für Eltern, private Geräte)."),
    };

    public static readonly IReadOnlyList<EinstellungsDef> Alle = new[]
    {
        new EinstellungsDef(SchuleName, "schule", "Name der Schule", EinstellungsTyp.Text,
            "Steht auf der Anmeldeseite und im Kopf der PDFs (Klassenbuch, Kursheft).",
            "leer", MaxLaenge: 120),
        new EinstellungsDef(SchuleKurzname, "schule", "Kurzname (Name der App)", EinstellungsTyp.Text,
            "Name der App im Fenstertitel und auf dem Startbildschirm des Handys – am besten höchstens 12 Zeichen " +
            "(z. B. „GSG“). Eine schon installierte App behält ihren Namen meist, bis sie neu installiert wird.",
            "„Stundenplan“", MaxLaenge: 30),

        new EinstellungsDef(Schuljahr, "schuljahr", "Aktuelles Schuljahr", EinstellungsTyp.Schuljahr,
            "Mit diesem Schuljahr rechnen der SchILD-Import und später der Halbjahres- und Schuljahreswechsel. " +
            "Schreibweise „2026/27“.",
            "nach dem Datum (ab 1. August das neue Schuljahr)", DateiSchluessel: "DefaultSchuljahr"),
        new EinstellungsDef(ErfassungAb, "schuljahr", "Anwesenheit erfasst ab", EinstellungsTyp.Datum,
            "Ab diesem Tag zählen Stunden ohne Anwesenheit als „nicht erfasst“ (Klassenbuch → „Nicht erfasst“, " +
            "Übersicht, PDF, CSV).",
            "erster Schultag laut Kalender", DateiSchluessel: "Klassenbuch:ErfassungAb"),
        new EinstellungsDef(ThemaAb, "schuljahr", "Thema erfasst ab", EinstellungsTyp.Datum,
            "Ab diesem Tag zählen erfasste Stunden ohne Thema als offen („Thema fehlt“). Nicht vor „Anwesenheit " +
            "erfasst ab“.",
            "wie „Anwesenheit erfasst ab“", DateiSchluessel: "Klassenbuch:ThemaAb"),
        new EinstellungsDef(HalbjahrAb, "schuljahr", "2. Halbjahr ab", EinstellungsTyp.Datum,
            "Erster Tag des 2. Halbjahres – für die Zeiträume „1. Halbjahr“ und „2. Halbjahr“ der Fehlzeiten und " +
            "den Stichtag des SchILD-Imports im 2. Abschnitt.",
            "1. Februar", DateiSchluessel: "Klassenbuch:HalbjahrAb"),

        new EinstellungsDef(EintraegeLoeschen, "datenschutz", "Löschfrist der Klassenbucheinträge", EinstellungsTyp.Zahl,
            "Schüler- und Klasseneinträge werden samt ihrem Verlauf gelöscht, wenn ihr Datum länger als so viele " +
            "Tage zurückliegt. 0 = nicht löschen.",
            "0 (aus)", DateiSchluessel: "Klassenbuch:EintraegeLoeschenNachTagen", StandardWert: "0",
            DsbFrage: "Wie lange werden Klassenbucheinträge aufbewahrt (Löschkonzept, VO-DV I)?",
            Min: 0, Max: 3650, Einheit: "Tage", NullText: "aus", Loescht: true),
        // P4a (Entscheidung 208): Gründe der Vertretungen (Lehrkräfte, VO-DV II) und Konten abgegangener Schüler
        new EinstellungsDef(GruendeLoeschen, "datenschutz", "Abwesenheitsgründe der Vertretungen löschen nach",
            EinstellungsTyp.Zahl,
            "Grund und Bemerkung zur Abwesenheit der Lehrkräfte (z. B. „krank“, „Fortbildung“) in veröffentlichten " +
            "Vertretungen werden gelöscht, wenn der Tag länger als so viele Tage zurückliegt. Die Vertretung selbst " +
            "bleibt. Die Vertretungsdatei im Desktop behält ihre Gründe – wird ein alter Tag neu veröffentlicht, stehen " +
            "sie wieder in der App. 0 = nicht löschen.",
            "0 (aus)", StandardWert: "0",
            DsbFrage: "Wie lange dürfen die Gründe für die Abwesenheit von Lehrkräften in den Vertretungen gespeichert " +
                      "bleiben (VO-DV II)?",
            Min: 0, Max: 3650, Einheit: "Tage", NullText: "aus", Loescht: true),
        new EinstellungsDef(AbgangKontenLoeschen, "datenschutz", "Konten abgegangener Schüler löschen nach",
            EinstellungsTyp.Zahl,
            "Das gesperrte Konto einer Schülerin bzw. eines Schülers mit Abgang laut SchILD wird gelöscht, wenn der " +
            "Abgang länger als so viele Tage zurückliegt. Der Schülerdatensatz und die Klassenbuchdaten bleiben. Ein " +
            "wieder entsperrtes Konto bleibt. Ebenso Elternkonten ohne Kind an der Schule (kein Kind verknüpft bzw. alle " +
            "abgegangen), wenn Abgang, Verknüpfung, Anlegen und letzte Anmeldung alle länger zurückliegen. 0 = nicht löschen.",
            "0 (aus)", StandardWert: "0",
            DsbFrage: "Wie lange bleiben die Konten abgegangener Schülerinnen und Schüler bestehen?",
            Min: 0, Max: 3650, Einheit: "Tage", NullText: "aus", Loescht: true),
        // P5c-2 (Entscheidung 266): löscht nie selbst – gibt nur den Knopf im Jahresablauf frei (daher nicht „Loescht“)
        new EinstellungsDef(SchuljahrBehalten, "datenschutz", "Klassenbuchdaten ganzer Schuljahre behalten",
            EinstellungsTyp.Zahl,
            "So viele Jahre nach dem Ende eines abgeschlossenen Schuljahres (laut Kalender) bietet der Jahresablauf an, das " +
            "ganze Schuljahr aus der Datenbank zu löschen: Klassenbuch, Fehlzeiten, Entschuldigungen, Einträge, Klassen und " +
            "Kurse, Vertretungen, Grundpläne und Kalender, dazu Schülerinnen und Schüler ohne Daten in einem anderen " +
            "Schuljahr samt Konto. Gelöscht wird nie von selbst – nur per Knopf (Jahresablauf → „Archiv und Fristen“), nach " +
            "einem bestätigten Archiv-Export, mit Rückfrage und Passwort. Beispiel 1 Jahr: 2026/27 (Ende 31.07.2027) ab dem " +
            "01.08.2028. 0 = nicht löschen.",
            "0 (aus)", StandardWert: "0",
            DsbFrage: "Wie lange bleiben die Klassenbuchdaten eines abgeschlossenen Schuljahres in der Datenbank (Löschkonzept, " +
                      "VO-DV I) – und wie lange wird der Archiv-Export aufbewahrt?",
            Min: 0, Max: 15, Einheit: "Jahre", NullText: "aus"),
        new EinstellungsDef(ProtokollTage, "datenschutz", "Aufbewahrung der Protokolle", EinstellungsTyp.Zahl,
            "So lange bleiben das Kontenprotokoll, das Anmeldeprotokoll, das Leseprotokoll, das Download-Protokoll, das " +
            "Protokoll dieser Einstellungen und die Protokolle der SchILD-Importe; ältere Einträge werden gelöscht. Vom SchILD-Import bleibt je Schuljahr und " +
            "Abschnitt der letzte (der nächste Import braucht Stichtag und Schlüsselkennung). 0 = nicht löschen (nicht " +
            "empfohlen).",
            "365 Tage", DateiSchluessel: "Konten:ProtokollTage", StandardWert: "365",
            DsbFrage: "Wie lange werden die Protokolle der Konten, Anmeldungen, Ansichten (Leseprotokoll), Downloads, " +
                      "Einstellungen und SchILD-Importe aufbewahrt?",
            Min: 0, Max: 3650, Einheit: "Tage", NullText: "nicht löschen", Loescht: true),
        new EinstellungsDef(BerichteNurAdmin, "datenschutz", "Downloads nur für die Verwaltung", EinstellungsTyp.Schalter,
            "An: PDFs und CSV-Dateien mit Schülerdaten (Klassenbuch, Kursheft, Fehlzeiten, Jahresarchiv) lädt nur die " +
            "Verwaltung herunter. Aus: auch Klassenleitung, Stufenkoordination und Lehrkräfte für ihre Klassen und Kurse.",
            "aus", DateiSchluessel: "Berichte:NurAdmin", StandardWert: "false",
            DsbFrage: "Dürfen Lehrkräfte Dateien mit Schülerdaten herunterladen – auch auf private Geräte?"),
        // P6b (Entscheidung 233): Leseprotokoll – Standard aus (70)
        new EinstellungsDef(Leseprotokoll, "datenschutz", "Leseprotokoll", EinstellungsTyp.Schalter,
            "An: Die App zeichnet auf, wer wann welche Schülerdaten angesehen hat (Fehlzeiten, Stundenblatt, Einträge, " +
            "Schülerplan, Gruppenlisten) und wer die Abwesenheitsgründe der Lehrkräfte bzw. „Nicht erfasst“ anderer " +
            "Lehrkräfte geöffnet hat – je Tag, Konto, Ansicht und Gegenstand ein Eintrag mit Anzahl und Uhrzeit, ohne " +
            "Inhalte. Eigene Daten, Pläne von Klassen und Lehrkräften, Hausaufgaben und Themen nicht. Einsicht: Konten " +
            "verwalten → „Zugriffe“ → „Ansichten“ (nur Admin). Das Protokoll lässt erkennen, wann welche Lehrkraft was " +
            "angesehen hat – vorher mit dem Personalrat klären (Dienstvereinbarung).",
            "aus", StandardWert: "false",
            DsbFrage: "Soll ein Leseprotokoll geführt werden (wer hat wann welche Schülerdaten angesehen)? Es zeigt auch, " +
                      "wann welche Lehrkraft gearbeitet hat – auch Frage an den Personalrat (Dienstvereinbarung)."),
        // P6b (Entscheidung 236): Grund der Entschuldigung – Standard an (wie bisher)
        new EinstellungsDef(GrundErfassen, "datenschutz", "Grund der Entschuldigung erfassen", EinstellungsTyp.Schalter,
            "An: Beim Entschuldigen wählt man einen Grund (Krankheit, Arzttermin, familiär, sonstiges). Aus: keine Auswahl " +
            "mehr – gespeichert wird „ohne Angabe“. Schon gespeicherte Gründe bleiben, bis du sie mit „Vorhandene Gründe " +
            "entfernen…“ löschst (erscheint, wenn der Schalter aus ist). Krankheit und Arzttermin sind Gesundheitsdaten " +
            "(Art. 9 DSGVO).",
            "an", StandardWert: "true",
            DsbFrage: "Darf beim Entschuldigen der Grund gespeichert werden – Krankheit und Arzttermin sind " +
                      "Gesundheitsdaten (Art. 9 DSGVO)?"),

        new EinstellungsDef(SitzungStunden, "anmeldung", "Dauer einer Anmeldung", EinstellungsTyp.Zahl,
            "So lange gilt eine Anmeldung ohne „Angemeldet bleiben“ höchstens; sie endet auch, wenn der Browser " +
            "geschlossen wird.",
            "12 Stunden", DateiSchluessel: "Jwt:StundenGueltig", StandardWert: "12",
            DsbFrage: "Wie lange darf eine Anmeldung ohne „Angemeldet bleiben“ gelten?",
            Min: 1, Max: 24, Einheit: "Stunden"),
        new EinstellungsDef(AngemeldetBleibenTage, "anmeldung", "„Angemeldet bleiben“", EinstellungsTyp.Zahl,
            "So lange bleibt angemeldet, wer „Angemeldet bleiben“ wählt (nur auf eigenen Geräten). 0 = die Anmeldeseite " +
            "bietet „Angemeldet bleiben“ nicht an.",
            "30 Tage", DateiSchluessel: "Jwt:TageAngemeldetBleiben", StandardWert: "30",
            DsbFrage: "Ist „Angemeldet bleiben“ auf eigenen Geräten erlaubt – und wie lange?",
            Min: 0, Max: 90, Einheit: "Tage", NullText: "aus"),

        // P6a (Entscheidung 226): Pflicht zum zweiten Faktor. Freiwillig geht er für jedes Personalkonto (Kontomenü).
        // LT (439): wirkt auch im lokalen Test (Testserver-Paket für Windows) – dort ohne Handy ausprobieren
        new EinstellungsDef(FaktorPflichtAdmin, "anmeldung", "Zweiter Faktor für Admins Pflicht", EinstellungsTyp.Schalter,
            "Nur für die Entwicklung und den lokalen Test (damit es ohne Handy geht): Auf einem Server (Probe- und " +
            "Echtbetrieb) ist der zweite Faktor für Admin-Konten immer Pflicht – unabhängig von diesem Schalter. An: Ein " +
            "Admin-Konto ohne zweiten Faktor kann nach dem Passwort nur noch den zweiten Faktor einrichten – auch das eigene, " +
            "gleich beim nächsten Abruf.",
            "aus (auf einem Server immer an)", StandardWert: "false"),
        new EinstellungsDef(FaktorPflichtLeitung, "anmeldung", "Zweiter Faktor Pflicht für Klassenleitung und Stufenkoordination",
            EinstellungsTyp.Schalter,
            "An: Konten der Klassenleitung und Stufenkoordination ohne zweiten Faktor können nach dem Passwort nur noch den " +
            "zweiten Faktor einrichten (ab dem nächsten Abruf). Dafür braucht es eine Authenticator-App – meist auf dem " +
            "privaten Handy.",
            "aus", StandardWert: "false",
            DsbFrage: "Müssen Klassenleitung und Stufenkoordination einen zweiten Faktor nutzen – meist mit dem privaten " +
                      "Handy (auch Frage an den Personalrat)?"),
        new EinstellungsDef(FaktorPflichtLehrkraefte, "anmeldung", "Zweiter Faktor Pflicht für alle Lehrkräfte",
            EinstellungsTyp.Schalter,
            "An: alle Konten der Lehrkräfte (auch Klassenleitung und Stufenkoordination) ohne zweiten Faktor können nach dem " +
            "Passwort nur noch den zweiten Faktor einrichten (ab dem nächsten Abruf). Schülerkonten bekommen keinen zweiten " +
            "Faktor.",
            "aus", StandardWert: "false",
            DsbFrage: "Müssen alle Lehrkräfte einen zweiten Faktor nutzen – meist mit dem privaten Handy (auch Frage an den " +
                      "Personalrat)?"),

        // P7a (Entscheidungen 254, 350, 355): Sekretariat
        new EinstellungsDef(SekretariatAn, "sekretariat", "Sekretariat trägt Fehlmeldungen ein", EinstellungsTyp.Schalter,
            "An: Konten mit der Rolle „Sekretariat“ können Schüler suchen und Fehlmeldungen eintragen. Aus: Die Konten bleiben " +
            "und können sich anmelden, sehen aber nur den Hinweis, dass das Sekretariat ausgeschaltet ist. Klassenleitung, " +
            "Stufenkoordination und Admin tragen Meldungen unabhängig davon ein.",
            "aus", StandardWert: "false",
            DsbFrage: "Darf das Sekretariat Fehlmeldungen (Krankmeldungen der Eltern am Telefon) digital eintragen – mit der " +
                      "Schülersuche über alle Klassen?"),
        new EinstellungsDef(SekretariatRueckwirkend, "sekretariat", "Rückwirkend höchstens", EinstellungsTyp.Zahl,
            "So viele Schultage vor heute darf eine Meldung des Sekretariats beginnen (Wochenenden, Ferien und freie Tage laut " +
            "Kalender zählen nicht). 0 = frühestens heute. Ältere Fehlzeiten entschuldigt die Klassenleitung bzw. " +
            "Stufenkoordination wie bisher.",
            "0 (nur ab heute)", StandardWert: "0",
            Min: 0, Max: 10, Einheit: "Schultage", NullText: "nur ab heute"),
        new EinstellungsDef(SekretariatImVoraus, "sekretariat", "Im Voraus höchstens", EinstellungsTyp.Zahl,
            "So viele Schultage nach heute darf eine Meldung des Sekretariats höchstens reichen. 0 = nur bis heute. Eine " +
            "Meldung ist außerdem höchstens 30 Tage lang.",
            "5 Schultage", StandardWert: "5",
            Min: 0, Max: 20, Einheit: "Schultage", NullText: "nur bis heute"),
        new EinstellungsDef(SekretariatEntschuldigung, "sekretariat", "Meldung des Sekretariats gilt als Entschuldigung",
            EinstellungsTyp.Schalter,
            "An: Zu jeder Meldung des Sekretariats entsteht gleich eine Entschuldigung (Grund Krankheit bzw. „ohne Angabe“) – " +
            "nur für ganze Tage: Beginnt die Meldung erst mit einer späteren Stunde (z. B. „nach Hause geschickt“), bleibt der " +
            "erste Tag offen. Nimmt das Sekretariat die Meldung zurück, verschwindet auch diese Entschuldigung. Aus: Die " +
            "Meldung ist nur die Benachrichtigung der Schule; entschuldigt wird wie bisher (Klassenleitung bzw. " +
            "Stufenkoordination, auch mit „Als Entschuldigung übernehmen…“ in der Liste „Meldungen“).",
            "aus", StandardWert: "false",
            DsbFrage: "Reicht der Anruf der Eltern im Sekretariat als Entschuldigung (§ 43 Abs. 2 SchulG NRW: Mitteilung des " +
                      "Grundes) – oder bleibt es bei der schriftlichen Entschuldigung?"),
        new EinstellungsDef(SekretariatFaktorPflicht, "sekretariat", "Zweiter Faktor für das Sekretariat Pflicht",
            EinstellungsTyp.Schalter,
            "An: Konten des Sekretariats ohne zweiten Faktor können nach dem Passwort nur noch den zweiten Faktor einrichten " +
            "(ab dem nächsten Abruf). Empfohlen, weil die Schülersuche alle Schülerinnen und Schüler der Schule findet.",
            "an", StandardWert: "true"),

        // P7b-1 (361; Standard an = wie bisher, Entscheidungen 24, 30, 70): Schüler
        new EinstellungsDef(SchuelerHausaufgabenSekI, "schueler", "Hausaufgaben für Schüler (Sek I)", EinstellungsTyp.Schalter,
            "An: Schülerinnen und Schüler der Klassen 5–10 sehen die Hausaufgaben ihrer Stunden (Plan, Liste „Hausaufgaben“) – " +
            "soweit die Lehrkraft sie für den Unterricht sichtbar geschaltet hat. Aus: keine Hausaufgaben in der App.",
            "an", StandardWert: "true",
            DsbFrage: "Dürfen Schülerinnen und Schüler der Sek I die Hausaufgaben in der App sehen?"),
        new EinstellungsDef(SchuelerHausaufgabenSekII, "schueler", "Hausaufgaben für Schüler (Sek II)", EinstellungsTyp.Schalter,
            "Wie oben, für EF, Q1 und Q2.",
            "an", StandardWert: "true",
            DsbFrage: "Dürfen Schülerinnen und Schüler der Sek II die Hausaufgaben in der App sehen?"),
        new EinstellungsDef(SchuelerThemenSekI, "schueler", "Themen für Schüler (Sek I)", EinstellungsTyp.Schalter,
            "An: Schülerinnen und Schüler der Klassen 5–10 sehen das Thema ihrer Stunden (Plan, Hausaufgaben, Reiter " +
            "„Themen“ mit den letzten vier Wochen). Aus: keine Themen in der App.",
            "an", StandardWert: "true",
            DsbFrage: "Dürfen Schülerinnen und Schüler der Sek I die Themen der Stunden sehen (auch Frage an die Personalvertretung: " +
                      "Themen zeigen die Arbeit der Lehrkräfte)?"),
        new EinstellungsDef(SchuelerThemenSekII, "schueler", "Themen für Schüler (Sek II)", EinstellungsTyp.Schalter,
            "Wie oben, für EF, Q1 und Q2.",
            "an", StandardWert: "true",
            DsbFrage: "Dürfen Schülerinnen und Schüler der Sek II die Themen der Stunden sehen (auch Frage an die Personalvertretung)?"),
        // P7b-2 (Nutzer 01.12.2026): Volljährige melden sich selbst krank – unabhängig vom Elternzugang
        new EinstellungsDef(SchuelerKrankmeldung, "schueler", "Volljährige melden sich selbst krank", EinstellungsTyp.Schalter,
            "An: Volljährige Schülerinnen und Schüler (Sek I und Sek II, nach „volljährig ab“ aus der Schülerverwaltung) melden sich " +
            "in der App selbst krank (Kontomenü → „Krank melden“) – ab heute, höchstens so weit im Voraus wie die Eltern (Karte " +
            "„Eltern“). Die Meldung erscheint bei der Klassenleitung bzw. Stufenkoordination unter „Meldungen“. Ob sie als " +
            "Entschuldigung gilt, regelt „Krankmeldung in der App gilt als Entschuldigung“ (Karte „Eltern“).",
            "aus", StandardWert: "false",
            DsbFrage: "Dürfen volljährige Schülerinnen und Schüler sich in der App selbst krank melden (Benachrichtigung der " +
                      "Schule nach § 43 Abs. 2 SchulG NRW)?"),

        // P7b-1 (149–157, 254, 358, 361): Eltern
        new EinstellungsDef(ElternAn, "eltern", "Elternzugang anbieten", EinstellungsTyp.Schalter,
            "An: Auf der Anmeldeseite steht „Elternzugang einrichten“; Klassenleitung, Stufenkoordination und Admin können beim " +
            "Kind Codes für Eltern ausgeben. Aus: keine neuen Elternkonten; vorhandene Elternkonten können sich anmelden, sehen " +
            "aber nur den Hinweis, dass der Elternzugang ausgeschaltet ist.",
            "aus", StandardWert: "false",
            DsbFrage: "Bietet die Schule einen Elternzugang an (Datenschutzhinweise nach Art. 13 für Eltern, Nutzung auf privaten " +
                      "Geräten)?"),
        new EinstellungsDef(ElternPlanSekI, "eltern", "Eltern sehen den Plan (Sek I)", EinstellungsTyp.Schalter,
            "Plan und Vertretungen des Kindes (Klassen 5–10) mit Klausuren – wie das Kind ihn sieht, ohne Abwesenheitsgründe " +
            "der Lehrkräfte.",
            "aus", StandardWert: "false",
            DsbFrage: "Dürfen Eltern von Kindern der Sek I den Plan mit Vertretungen sehen?"),
        new EinstellungsDef(ElternPlanSekII, "eltern", "Eltern sehen den Plan (Sek II)", EinstellungsTyp.Schalter,
            "Wie oben, für Kinder in EF, Q1 und Q2.",
            "aus", StandardWert: "false",
            DsbFrage: "Dürfen Eltern von Kindern der Sek II den Plan mit Vertretungen sehen?"),
        new EinstellungsDef(ElternFehlzeitenSekI, "eltern", "Eltern sehen die Fehlzeiten (Sek I)", EinstellungsTyp.Schalter,
            "Fehlstunden und Verspätungen des Kindes (Klassen 5–10) mit Stand entschuldigt/offen/unentschuldigt – wie das Kind " +
            "sie sieht.",
            "aus", StandardWert: "false",
            DsbFrage: "Dürfen Eltern von Kindern der Sek I die Fehlzeiten sehen?"),
        new EinstellungsDef(ElternFehlzeitenSekII, "eltern", "Eltern sehen die Fehlzeiten (Sek II)", EinstellungsTyp.Schalter,
            "Wie oben, für Kinder in EF, Q1 und Q2.",
            "aus", StandardWert: "false",
            DsbFrage: "Dürfen Eltern von Kindern der Sek II die Fehlzeiten sehen?"),
        new EinstellungsDef(ElternHausaufgabenSekI, "eltern", "Eltern sehen die Hausaufgaben (Sek I)", EinstellungsTyp.Schalter,
            "Hausaufgaben des Kindes (Klassen 5–10) – nur, wenn auch „Hausaufgaben für Schüler (Sek I)“ an ist und die Lehrkraft " +
            "sie für den Unterricht sichtbar geschaltet hat.",
            "aus", StandardWert: "false",
            DsbFrage: "Dürfen Eltern von Kindern der Sek I die Hausaufgaben sehen?"),
        new EinstellungsDef(ElternHausaufgabenSekII, "eltern", "Eltern sehen die Hausaufgaben (Sek II)", EinstellungsTyp.Schalter,
            "Wie oben, für Kinder in EF, Q1 und Q2.",
            "aus", StandardWert: "false",
            DsbFrage: "Dürfen Eltern von Kindern der Sek II die Hausaufgaben sehen?"),
        new EinstellungsDef(ElternThemenSekI, "eltern", "Eltern sehen die Themen (Sek I)", EinstellungsTyp.Schalter,
            "Themen der Stunden des Kindes (Klassen 5–10), letzte vier Wochen – nur, wenn auch „Themen für Schüler (Sek I)“ an ist.",
            "aus", StandardWert: "false",
            DsbFrage: "Dürfen Eltern von Kindern der Sek I die Themen der Stunden sehen (auch Frage an die Personalvertretung)?"),
        new EinstellungsDef(ElternThemenSekII, "eltern", "Eltern sehen die Themen (Sek II)", EinstellungsTyp.Schalter,
            "Wie oben, für Kinder in EF, Q1 und Q2.",
            "aus", StandardWert: "false",
            DsbFrage: "Dürfen Eltern von Kindern der Sek II die Themen der Stunden sehen (auch Frage an die Personalvertretung)?"),
        // P7b-2 (362, 363): Klassenbucheinträge zum Kind – Ausnahme zu 150; sichtbar erst ab dem Einschalten
        new EinstellungsDef(ElternEintraegeSekI, "eltern", "Eltern sehen Einträge zum Kind (Sek I)", EinstellungsTyp.Schalter,
            "Klassenbucheinträge über das Kind (Klassen 5–10) mit Datum, Stunde, Fach, Kategorie und Text – ohne Verfasserin bzw. " +
            "Verfasser und ohne Änderungsverlauf. Nur die Kategorien, die unten an sind, und nur Einträge, die nach dem " +
            "Einschalten geschrieben wurden (ältere bleiben verborgen). Klasseneinträge und Einträge über andere Kinder sehen " +
            "Eltern nie. Lehrkräfte sehen im Eintragsformular „Für die Eltern sichtbar“. Ausschalten wirkt sofort.",
            "aus", StandardWert: "false",
            DsbFrage: "Dürfen Eltern von Kindern der Sek I Klassenbucheinträge über ihr Kind sehen (auch Frage an die " +
                      "Personalvertretung)?"),
        new EinstellungsDef(ElternEintraegeSekII, "eltern", "Eltern sehen Einträge zum Kind (Sek II)", EinstellungsTyp.Schalter,
            "Wie oben, für Kinder in EF, Q1 und Q2.",
            "aus", StandardWert: "false",
            DsbFrage: "Dürfen Eltern von Kindern der Sek II Klassenbucheinträge über ihr Kind sehen (auch Frage an die " +
                      "Personalvertretung)?"),
        new EinstellungsDef(ElternEintragLob, "eltern", "Einträge für Eltern: „Lob“", EinstellungsTyp.Schalter,
            "Eltern sehen Einträge dieser Kategorie (wenn „Einträge zum Kind“ für Sek I bzw. Sek II an ist) – ab dem Einschalten " +
            "dieses Schalters; ältere Einträge dieser Kategorie bleiben verborgen.",
            "aus", StandardWert: "false",
            DsbFrage: "Dürfen Eltern Einträge der Kategorie „Lob“ sehen?"),
        new EinstellungsDef(ElternEintragHinweis, "eltern", "Einträge für Eltern: „Hinweis“", EinstellungsTyp.Schalter,
            "Wie oben, Kategorie „Hinweis“.",
            "aus", StandardWert: "false",
            DsbFrage: "Dürfen Eltern Einträge der Kategorie „Hinweis“ sehen?"),
        new EinstellungsDef(ElternEintragErmahnung, "eltern", "Einträge für Eltern: „Ermahnung“", EinstellungsTyp.Schalter,
            "Wie oben, Kategorie „Ermahnung“.",
            "aus", StandardWert: "false",
            DsbFrage: "Dürfen Eltern Einträge der Kategorie „Ermahnung“ sehen?"),
        new EinstellungsDef(ElternEintragHausaufgabe, "eltern", "Einträge für Eltern: „Hausaufgabe vergessen“",
            EinstellungsTyp.Schalter,
            "Wie oben, Kategorie „Hausaufgabe vergessen“.",
            "aus", StandardWert: "false",
            DsbFrage: "Dürfen Eltern Einträge der Kategorie „Hausaufgabe vergessen“ sehen?"),
        new EinstellungsDef(ElternEintragMaterial, "eltern", "Einträge für Eltern: „Material vergessen“", EinstellungsTyp.Schalter,
            "Wie oben, Kategorie „Material vergessen“.",
            "aus", StandardWert: "false",
            DsbFrage: "Dürfen Eltern Einträge der Kategorie „Material vergessen“ sehen?"),
        // P7b-2 (153, 350): Krankmeldung durch Eltern
        new EinstellungsDef(ElternKrankmeldungSekI, "eltern", "Eltern melden ihr Kind krank (Sek I)", EinstellungsTyp.Schalter,
            "An: Eltern von Kindern der Klassen 5–10 melden ihr Kind in der App krank (ab heute, ganzer Tag bzw. ab einer " +
            "Stunde, höchstens „Krankmeldung im Voraus“). Die Meldung erscheint bei der Klassenleitung bzw. Stufenkoordination " +
            "(Klassenbuch → „Meldungen“) und im Stundenblatt als „abgemeldet“ – wie eine Meldung des Sekretariats. Eltern sehen " +
            "dazu die Meldungen ihres Kindes mit Stand. Zurücknehmen können sie eigene Meldungen am selben Tag.",
            "aus", StandardWert: "false",
            DsbFrage: "Gilt die Krankmeldung in der App als Benachrichtigung der Schule (§ 43 Abs. 2 SchulG NRW) – auch von " +
                      "privaten Geräten?"),
        new EinstellungsDef(ElternKrankmeldungSekII, "eltern", "Eltern melden ihr Kind krank (Sek II)", EinstellungsTyp.Schalter,
            "Wie oben, für Kinder in EF, Q1 und Q2 (nach der Volljährigkeit nur, wenn das Kind es erlaubt).",
            "aus", StandardWert: "false",
            DsbFrage: "Gilt die Krankmeldung in der App für Kinder der Sek II als Benachrichtigung der Schule?"),
        new EinstellungsDef(ElternEntschuldigung, "eltern", "Krankmeldung in der App gilt als Entschuldigung",
            EinstellungsTyp.Schalter,
            "An: Zu jeder Krankmeldung in der App (Eltern bzw. volljährige Schülerinnen und Schüler, Karte „Schüler“) entsteht " +
            "gleich eine Entschuldigung (Grund Krankheit bzw. „ohne Angabe“) – nur für ganze Tage: Beginnt die Meldung erst mit " +
            "einer späteren Stunde, bleibt der erste Tag offen. Wird die Meldung zurückgenommen, verschwindet auch diese " +
            "Entschuldigung. Aus: Die Meldung ist nur die Benachrichtigung der Schule; entschuldigt wird wie bisher.",
            "aus", StandardWert: "false",
            DsbFrage: "Gilt die Krankmeldung in der App als schriftliche Mitteilung des Grundes (§ 43 Abs. 2 SchulG NRW)?"),
        new EinstellungsDef(ElternImVoraus, "eltern", "Krankmeldung im Voraus höchstens", EinstellungsTyp.Zahl,
            "So viele Schultage nach heute darf eine Krankmeldung in der App (Eltern bzw. volljährige Schüler) höchstens reichen " +
            "(Wochenenden, Ferien und freie Tage laut Kalender zählen nicht). Sie beginnt frühestens heute. 0 = nur heute.",
            "5 Schultage", StandardWert: "5",
            Min: 0, Max: 20, Einheit: "Schultage", NullText: "nur heute"),
        new EinstellungsDef(ElternKontenJeKind, "eltern", "Elternkonten je Kind höchstens", EinstellungsTyp.Zahl,
            "So viele Elternkonten lassen sich mit einem Kind verknüpfen (z. B. je ein Konto für beide Sorgeberechtigten). Ist die " +
            "Zahl erreicht, gibt es keinen neuen Code, bis eine Verknüpfung getrennt ist.",
            "2", StandardWert: "2",
            Min: 1, Max: 4, Einheit: "Konten"),
        new EinstellungsDef(ElternCodeTage, "eltern", "Code gültig", EinstellungsTyp.Zahl,
            "So viele Tage gilt ein Code nach dem Erzeugen. Jeder Code gilt nur einmal; ein neuer Code für dasselbe Kind macht " +
            "den alten ungültig.",
            "14 Tage", StandardWert: "14",
            Min: 1, Max: 60, Einheit: "Tage"),
        new EinstellungsDef(ElternCodesSekretariat, "eltern", "Sekretariat gibt Codes aus", EinstellungsTyp.Schalter,
            "An: Konten des Sekretariats können bei einer gefundenen Schülerin bzw. einem gefundenen Schüler auch einen Code für " +
            "Eltern erzeugen (nur bei eingeschaltetem Sekretariat). Aus: nur Klassenleitung, Stufenkoordination und Admin.",
            "aus", StandardWert: "false",
            DsbFrage: "Wer gibt die Zugangszettel aus – nur an Sorgeberechtigte (Klassenleitung, Sekretariat)?"),
    };

    private static readonly Dictionary<string, EinstellungsDef> NachSchluessel =
        Alle.ToDictionary(d => d.Schluessel, StringComparer.Ordinal);

    public static EinstellungsDef? Finde(string? schluessel)
        => schluessel != null && NachSchluessel.TryGetValue(schluessel, out var d) ? d : null;

    private static readonly Regex SchuljahrMuster = new(@"^(\d{4})\s*/\s*(\d{2}|\d{4})$", RegexOptions.Compiled);
    private static readonly Regex Leerraum = new(@"\s+", RegexOptions.Compiled);

    /// <summary>
    /// Prüft und vereinheitlicht eine Eingabe. Leer = Standard (null). fehler = verständlicher Grund, sonst null.
    /// </summary>
    public static string? Normalisieren(EinstellungsDef d, string? eingabe, out string? fehler)
    {
        fehler = null;
        var s = (eingabe ?? "").Trim();
        if (s.Length == 0) return null;
        switch (d.Typ)
        {
            case EinstellungsTyp.Text:
                if (s.Any(char.IsControl)) { fehler = "Bitte ohne Zeilenumbrüche und Steuerzeichen."; return null; }
                s = Leerraum.Replace(s, " ");
                if (d.MaxLaenge > 0 && s.Length > d.MaxLaenge) { fehler = $"Höchstens {d.MaxLaenge} Zeichen."; return null; }
                return s;

            case EinstellungsTyp.Schuljahr:
            {
                var m = SchuljahrMuster.Match(s);
                if (!m.Success) { fehler = "Bitte so schreiben: 2026/27."; return null; }
                int a = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                int b = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                bool passt = m.Groups[2].Value.Length == 2 ? b == (a + 1) % 100 : b == a + 1;
                if (!passt || a < 2000 || a > 2099) { fehler = "Das Schuljahr passt nicht (z. B. 2026/27)."; return null; }
                return $"{a}/{(a + 1) % 100:00}";
            }

            case EinstellungsTyp.Datum:
            {
                if (!DateOnly.TryParseExact(s, new[] { "yyyy-MM-dd", "dd.MM.yyyy", "d.M.yyyy" }, CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var t) || t.Year < 2000 || t.Year > 2099)
                { fehler = "Bitte ein Datum wählen."; return null; }
                return t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }

            case EinstellungsTyp.Zahl:
            {
                if (!int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var z))
                { fehler = "Bitte eine ganze Zahl eintragen."; return null; }
                if (z < d.Min || z > d.Max) { fehler = $"Erlaubt sind {d.Min} bis {d.Max}{(d.Einheit != null ? " " + d.Einheit : "")}."; return null; }
                return z.ToString(CultureInfo.InvariantCulture);
            }

            case EinstellungsTyp.Schalter:
            {
                var k = s.ToLowerInvariant();
                if (k is "true" or "ja" or "an" or "1") return "true";
                if (k is "false" or "nein" or "aus" or "0") return "false";
                fehler = "Bitte an oder aus wählen.";
                return null;
            }
        }
        fehler = "Unbekannter Typ.";
        return null;
    }

    /// <summary>Lesbarer Wert für Anzeige und Protokoll (null = „Standard (…)“).</summary>
    public static string Text(EinstellungsDef d, string? wert)
    {
        if (wert == null) return $"Standard ({d.StandardText})";
        switch (d.Typ)
        {
            case EinstellungsTyp.Datum:
                return DateOnly.TryParseExact(wert, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
                    ? t.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : wert;
            case EinstellungsTyp.Zahl:
                if (wert == "0" && d.NullText != null) return $"0 ({d.NullText})";
                return d.Einheit != null ? $"{wert} {(wert == "1" ? Einzahl(d.Einheit) : d.Einheit)}" : wert;
            case EinstellungsTyp.Schalter:
                return wert == "true" ? "an" : "aus";
            case EinstellungsTyp.Text:
                return $"„{wert}“";
            default:
                return wert;
        }
    }

    /// <summary>P5c-2: „1 Jahr“ statt „1 Jahre“ (auch „1 Tag“, „1 Stunde“; P7a: „1 Schultag“).</summary>
    public static string Einzahl(string einheit) => einheit switch
    {
        "Tage" => "Tag",
        "Schultage" => "Schultag",
        "Stunden" => "Stunde",
        "Jahre" => "Jahr",
        "Konten" => "Konto",   // P7b-1
        _ => einheit,
    };

    /// <summary>Schuljahr zu einem Tag: ab 1. August das neue (z. B. 15.09.2026 → „2026/27“, 15.03.2027 → „2026/27“).</summary>
    public static string SchuljahrVon(DateOnly d)
    {
        int a = d.Month >= 8 ? d.Year : d.Year - 1;
        return $"{a}/{(a + 1) % 100:00}";
    }

    internal static DateOnly? AlsDatum(string? roh)
        => DateOnly.TryParseExact(roh, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

    internal static int AlsZahl(string? roh, int standard)
        => int.TryParse(roh, NumberStyles.Integer, CultureInfo.InvariantCulture, out var z) ? z : standard;

    internal static bool AlsSchalter(string? roh, bool standard)
        => roh == "true" ? true : roh == "false" ? false : standard;

    internal static int StandardZahl(string schluessel) => AlsZahl(Finde(schluessel)?.StandardWert, 0);
}

/// <summary>P7a (254): Einstellungen des Sekretariats (An, Grenzen in Schultagen, „gilt als Entschuldigung“).</summary>
public sealed record SekretariatWerte(bool An, int Rueckwirkend, int ImVoraus, bool GiltAlsEntschuldigung);

/// <summary>P7b-1 (361): Was Schülerinnen und Schüler sehen – je Sek I/Sek II. P7b-2: Krankmeldung durch Volljährige.</summary>
public sealed record SchuelerSicht(bool HausaufgabenSekI, bool HausaufgabenSekII, bool ThemenSekI, bool ThemenSekII,
    bool KrankmeldungVolljaehrig = false)
{
    public bool Hausaufgaben(bool sekII) => sekII ? HausaufgabenSekII : HausaufgabenSekI;
    public bool Themen(bool sekII) => sekII ? ThemenSekII : ThemenSekI;
}

/// <summary>Bereiche, die Eltern zu einem Kind sehen (P7b-1; P7b-2: Einträge zum Kind, Krankmeldung).</summary>
public sealed record ElternBereiche(bool Plan, bool Fehlzeiten, bool Hausaufgaben, bool Themen, bool Eintraege = false,
    bool Krankmeldung = false)
{
    public static readonly ElternBereiche Keine = new(false, false, false, false);
}

/// <summary>
/// P7b-2 (362): Welche Einträge zum Kind Eltern sehen – Zeitpunkt des Einschaltens je Sek I/Sek II und je Kategorie (UTC; null
/// = aus). Sichtbar ist ein Schülereintrag, wenn er nach beiden Zeitpunkten verfasst wurde.
/// </summary>
public sealed record ElternEintragSicht(DateTime? SekIAb, DateTime? SekIIAb, IReadOnlyDictionary<KbEintragKategorie, DateTime> Kategorien)
{
    public static readonly ElternEintragSicht Keine = new(null, null, new Dictionary<KbEintragKategorie, DateTime>());

    /// <summary>Ab wann Einträge dieser Kategorie für Eltern sichtbar sind (verfasst ab …) – null = nicht sichtbar.</summary>
    public DateTime? Ab(bool sekII, KbEintragKategorie k)
    {
        var s = sekII ? SekIIAb : SekIAb;
        if (s is not DateTime sek || !Kategorien.TryGetValue(k, out var kat)) return null;
        return sek > kat ? sek : kat;
    }

    /// <summary>Kategorien, die Eltern eines Kindes der Sek I bzw. Sek II sehen (Hinweis „Für die Eltern sichtbar“, 363).</summary>
    public IReadOnlyList<KbEintragKategorie> Sichtbar(bool sekII)
        => (sekII ? SekIIAb : SekIAb) == null ? Array.Empty<KbEintragKategorie>() : Kategorien.Keys.OrderBy(k => k).ToList();
}

/// <summary>P7b-1 (149–157, 254, 358, 361), P7b-2 (153, 350, 362): Einstellungen des Elternzugangs.</summary>
public sealed record ElternWerte(
    bool An, bool PlanSekI, bool PlanSekII, bool FehlzeitenSekI, bool FehlzeitenSekII, bool HausaufgabenSekI,
    bool HausaufgabenSekII, bool ThemenSekI, bool ThemenSekII, int KontenJeKind, int CodeTage, bool CodesSekretariat,
    ElternEintragSicht? EintragSicht = null, bool KrankmeldungSekI = false, bool KrankmeldungSekII = false,
    bool GiltAlsEntschuldigung = false, int ImVoraus = 5)
{
    public ElternEintragSicht Eintraege => EintragSicht ?? ElternEintragSicht.Keine;

    /// <summary>Was Eltern eines Kindes der Sek I bzw. Sek II sehen – Hausaufgaben und Themen höchstens, was das Kind sieht (150).</summary>
    public ElternBereiche Bereiche(bool sekII, SchuelerSicht kind) => !An ? ElternBereiche.Keine : new ElternBereiche(
        sekII ? PlanSekII : PlanSekI,
        sekII ? FehlzeitenSekII : FehlzeitenSekI,
        (sekII ? HausaufgabenSekII : HausaufgabenSekI) && kind.Hausaufgaben(sekII),
        (sekII ? ThemenSekII : ThemenSekI) && kind.Themen(sekII),
        Eintraege.Sichtbar(sekII).Count > 0,
        sekII ? KrankmeldungSekII : KrankmeldungSekI);
}

/// <summary>Aufgelöste Schulwerte – so, wie sie gerade gelten.</summary>
public sealed record SchulWerte(
    string SchuleName,
    string SchuleKurzname,
    string Schuljahr,
    DateOnly ErfassungAb,
    bool ErfassungAbAusKalender,   // Standard: erster Schultag laut Kalender (false: Einstellung bzw. heute)
    DateOnly ThemaAb,
    DateOnly? HalbjahrAb,          // Einstellung; null = Regel „1. Februar“ (FehlzeitenService.HalbjahrAb)
    int EintraegeLoeschenNachTagen,
    int ProtokollTage,
    bool BerichteNurAdmin,
    int SitzungStunden,
    int AngemeldetBleibenTage,
    int GruendeLoeschenNachTagen = 0,       // P4a (208): 0 = nicht löschen
    int AbgangKontenLoeschenNachTagen = 0,  // P4a (208): 0 = nicht löschen
    bool Leseprotokoll = false,             // P6b (233): Standard aus
    bool GrundErfassen = true,              // P6b (236): Standard an
    int SchuljahrBehaltenJahre = 0)         // P5c-2 (266): 0 = ganze Schuljahre nicht löschen
{
    public const string StandardAppName = "Stundenplan";

    /// <summary>Name der App (Titel, Manifest): Kurzname, sonst „Stundenplan“.</summary>
    public string AppName => string.IsNullOrWhiteSpace(SchuleKurzname) ? StandardAppName : SchuleKurzname;
}

/// <summary>Liest die Schuleinstellungen mit Zwischenspeicher (Singleton, Program.cs).</summary>
public sealed class Schuleinstellungen
{
    private readonly IConfiguration _cfg;
    private readonly ILogger<Schuleinstellungen> _log;
    private readonly object _sperre = new();
    private IReadOnlyDictionary<string, Einstellung>? _zeilen;
    private int _stand;                      // steigt mit jeder Änderung (verhindert, dass ein alter Lesevorgang überschreibt)
    private DateTime _letzteWarnung = DateTime.MinValue;

    public Schuleinstellungen(IConfiguration cfg, ILogger<Schuleinstellungen> log)
    {
        _cfg = cfg;
        _log = log;
    }

    /// <summary>Nach einer Änderung: beim nächsten Lesen neu aus der Datenbank.</summary>
    public void Verwerfen()
    {
        lock (_sperre)
        {
            _zeilen = null;
            _stand++;
        }
    }

    public async Task<IReadOnlyDictionary<string, Einstellung>> ZeilenAsync(AppDbContext db, CancellationToken ct = default)
    {
        int stand;
        lock (_sperre)
        {
            if (_zeilen != null) return _zeilen;
            stand = _stand;
        }
        try
        {
            var liste = await db.Einstellungen.AsNoTracking().ToListAsync(ct);
            return Merken(liste, stand);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Fehlschlag(ex);
        }
    }

    public IReadOnlyDictionary<string, Einstellung> Zeilen(AppDbContext db)
    {
        int stand;
        lock (_sperre)
        {
            if (_zeilen != null) return _zeilen;
            stand = _stand;
        }
        try
        {
            return Merken(db.Einstellungen.AsNoTracking().ToList(), stand);
        }
        catch (Exception ex)
        {
            return Fehlschlag(ex);
        }
    }

    private IReadOnlyDictionary<string, Einstellung> Merken(List<Einstellung> liste, int stand)
    {
        var d = liste.ToDictionary(e => e.Schluessel, StringComparer.Ordinal);
        lock (_sperre)
        {
            if (_stand == stand) _zeilen = d;
        }
        return d;
    }

    /// <summary>Tabelle nicht lesbar (z. B. fehlende Migration): Dateiwerte bzw. Standard, Warnung höchstens alle 5 Minuten.</summary>
    private IReadOnlyDictionary<string, Einstellung> Fehlschlag(Exception ex)
    {
        bool melden;
        lock (_sperre)
        {
            melden = DateTime.UtcNow - _letzteWarnung > TimeSpan.FromMinutes(5);
            if (melden) _letzteWarnung = DateTime.UtcNow;
        }
        if (melden)
            _log.LogWarning(ex, "Die Schuleinstellungen konnten nicht gelesen werden – es gelten die Werte aus appsettings bzw. der Standard.");
        return new Dictionary<string, Einstellung>(StringComparer.Ordinal);
    }

    /// <summary>Roher Wert eines Schlüssels: Zeile (null = Standard) bzw. – nur ohne Zeile – der Dateiwert.</summary>
    public string? Roh(IReadOnlyDictionary<string, Einstellung> zeilen, string schluessel)
    {
        if (zeilen.TryGetValue(schluessel, out var z)) return z.Wert;
        var d = EinstellungsKatalog.Finde(schluessel);
        if (d?.DateiSchluessel == null) return null;
        return EinstellungsKatalog.Normalisieren(d, _cfg[d.DateiSchluessel], out _);
    }

    /// <summary>P6a (226): die Schalter der Pflicht zum zweiten Faktor – nur aus dem Zwischenspeicher, ohne Kalender.</summary>
    public async Task<FaktorPflichten> FaktorPflichtAsync(AppDbContext db, CancellationToken ct = default)
        => FaktorPflichtAus(await ZeilenAsync(db, ct));

    /// <summary>P6b (233): Leseprotokoll an? Nur aus dem Zwischenspeicher, ohne Kalender (bei jeder Ansicht).</summary>
    public async Task<bool> LeseprotokollAnAsync(AppDbContext db, CancellationToken ct = default)
        => EinstellungsKatalog.AlsSchalter(Roh(await ZeilenAsync(db, ct), EinstellungsKatalog.Leseprotokoll), false);

    /// <summary>P6b (236): Grund der Entschuldigung erfassen? Nur aus dem Zwischenspeicher, ohne Kalender.</summary>
    public async Task<bool> GrundErfassenAsync(AppDbContext db, CancellationToken ct = default)
        => EinstellungsKatalog.AlsSchalter(Roh(await ZeilenAsync(db, ct), EinstellungsKatalog.GrundErfassen), true);

    /// <summary>
    /// P5a (219): „Aktuelles Schuljahr“ (Einstellung bzw. nach dem Datum) – nur aus dem Zwischenspeicher, ohne Kalender (bei jeder
    /// Anfrage, die eine Zuständigkeit prüft).
    /// </summary>
    public async Task<string> AktuellesSchuljahrAsync(AppDbContext db, CancellationToken ct = default)
        => Roh(await ZeilenAsync(db, ct), EinstellungsKatalog.Schuljahr) ?? EinstellungsKatalog.SchuljahrVon(KlassenbuchService.Heute());

    public FaktorPflichten FaktorPflichtAus(IReadOnlyDictionary<string, Einstellung> zeilen)
        => new(EinstellungsKatalog.AlsSchalter(Roh(zeilen, EinstellungsKatalog.FaktorPflichtAdmin), false),
               EinstellungsKatalog.AlsSchalter(Roh(zeilen, EinstellungsKatalog.FaktorPflichtLeitung), false),
               EinstellungsKatalog.AlsSchalter(Roh(zeilen, EinstellungsKatalog.FaktorPflichtLehrkraefte), false),
               EinstellungsKatalog.AlsSchalter(Roh(zeilen, EinstellungsKatalog.SekretariatFaktorPflicht), true));   // P7a (355)

    /// <summary>P7a (254): Schalter und Grenzen des Sekretariats – nur aus dem Zwischenspeicher, ohne Kalender.</summary>
    public async Task<SekretariatWerte> SekretariatAsync(AppDbContext db, CancellationToken ct = default)
    {
        var z = await ZeilenAsync(db, ct);
        int Z(string k) => EinstellungsKatalog.AlsZahl(Roh(z, k), EinstellungsKatalog.StandardZahl(k));
        return new SekretariatWerte(
            EinstellungsKatalog.AlsSchalter(Roh(z, EinstellungsKatalog.SekretariatAn), false),
            Z(EinstellungsKatalog.SekretariatRueckwirkend),
            Z(EinstellungsKatalog.SekretariatImVoraus),
            EinstellungsKatalog.AlsSchalter(Roh(z, EinstellungsKatalog.SekretariatEntschuldigung), false));
    }

    /// <summary>P7b-1 (361): Was Schüler sehen (Hausaufgaben, Themen je Sek I/II) – nur aus dem Zwischenspeicher.</summary>
    public async Task<SchuelerSicht> SchuelerAsync(AppDbContext db, CancellationToken ct = default)
    {
        var z = await ZeilenAsync(db, ct);
        bool S(string k) => EinstellungsKatalog.AlsSchalter(Roh(z, k), true);
        return new SchuelerSicht(S(EinstellungsKatalog.SchuelerHausaufgabenSekI), S(EinstellungsKatalog.SchuelerHausaufgabenSekII),
            S(EinstellungsKatalog.SchuelerThemenSekI), S(EinstellungsKatalog.SchuelerThemenSekII),
            EinstellungsKatalog.AlsSchalter(Roh(z, EinstellungsKatalog.SchuelerKrankmeldung), false));   // P7b-2 (Standard aus)
    }

    /// <summary>P7b-1 (149–157, 254): Einstellungen des Elternzugangs – nur aus dem Zwischenspeicher.</summary>
    public async Task<ElternWerte> ElternAsync(AppDbContext db, CancellationToken ct = default)
    {
        var z = await ZeilenAsync(db, ct);
        bool S(string k) => EinstellungsKatalog.AlsSchalter(Roh(z, k), false);
        int Z(string k) => EinstellungsKatalog.AlsZahl(Roh(z, k), EinstellungsKatalog.StandardZahl(k));
        return new ElternWerte(
            S(EinstellungsKatalog.ElternAn),
            S(EinstellungsKatalog.ElternPlanSekI), S(EinstellungsKatalog.ElternPlanSekII),
            S(EinstellungsKatalog.ElternFehlzeitenSekI), S(EinstellungsKatalog.ElternFehlzeitenSekII),
            S(EinstellungsKatalog.ElternHausaufgabenSekI), S(EinstellungsKatalog.ElternHausaufgabenSekII),
            S(EinstellungsKatalog.ElternThemenSekI), S(EinstellungsKatalog.ElternThemenSekII),
            Math.Clamp(Z(EinstellungsKatalog.ElternKontenJeKind), 1, 4),
            Math.Clamp(Z(EinstellungsKatalog.ElternCodeTage), 1, 60),
            S(EinstellungsKatalog.ElternCodesSekretariat),
            new ElternEintragSicht(Ab(EinstellungsKatalog.ElternEintraegeSekI), Ab(EinstellungsKatalog.ElternEintraegeSekII),
                EinstellungsKatalog.ElternEintragKategorien
                    .Select(k => (k.Kategorie, Ab: Ab(k.Schluessel)))
                    .Where(k => k.Ab != null)
                    .ToDictionary(k => k.Kategorie, k => k.Ab!.Value)),
            S(EinstellungsKatalog.ElternKrankmeldungSekI), S(EinstellungsKatalog.ElternKrankmeldungSekII),
            S(EinstellungsKatalog.ElternEntschuldigung),
            Math.Clamp(Z(EinstellungsKatalog.ElternImVoraus), 0, 20));

        // P7b-2 (362): eingeschaltet seit (UTC, „geändert am“ der Zeile) – an, aber ohne Zeitpunkt zählt als aus
        DateTime? Ab(string k) => S(k) && z.TryGetValue(k, out var zeile) && zeile.GeaendertAm is DateTime t
            ? DateTime.SpecifyKind(t, DateTimeKind.Utc) : null;
    }

    public async Task<SchulWerte> LesenAsync(AppDbContext db, CancellationToken ct = default)
    {
        var zeilen = await ZeilenAsync(db, ct);
        var (sj, brauchtKalender) = Vorab(zeilen);
        DateOnly? start = null;
        if (brauchtKalender)
        {
            try
            {
                start = await db.Kalender.AsNoTracking().Where(k => k.Schuljahr == sj)
                    .Select(k => (DateOnly?)k.Start).FirstOrDefaultAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogDebug(ex, "Kalender nicht lesbar."); }
        }
        return Bauen(zeilen, sj, start);
    }

    public SchulWerte Lesen(AppDbContext db)
    {
        var zeilen = Zeilen(db);
        var (sj, brauchtKalender) = Vorab(zeilen);
        DateOnly? start = null;
        if (brauchtKalender)
        {
            try
            {
                start = db.Kalender.AsNoTracking().Where(k => k.Schuljahr == sj)
                    .Select(k => (DateOnly?)k.Start).FirstOrDefault();
            }
            catch (Exception ex) { _log.LogDebug(ex, "Kalender nicht lesbar."); }
        }
        return Bauen(zeilen, sj, start);
    }

    private (string Schuljahr, bool BrauchtKalender) Vorab(IReadOnlyDictionary<string, Einstellung> zeilen)
    {
        string sj = Roh(zeilen, EinstellungsKatalog.Schuljahr) ?? EinstellungsKatalog.SchuljahrVon(KlassenbuchService.Heute());
        bool brauchtKalender = EinstellungsKatalog.AlsDatum(Roh(zeilen, EinstellungsKatalog.ErfassungAb)) == null;
        return (sj, brauchtKalender);
    }

    /// <summary>Löst alle Werte auf. kalenderStart: erster Schultag des Schuljahres (nur nötig ohne „Erfassung ab“).</summary>
    public SchulWerte Bauen(IReadOnlyDictionary<string, Einstellung> zeilen, string schuljahr, DateOnly? kalenderStart)
    {
        string? R(string k) => Roh(zeilen, k);
        var erfassung = EinstellungsKatalog.AlsDatum(R(EinstellungsKatalog.ErfassungAb));
        bool ausKalender = erfassung == null && kalenderStart != null;
        var erfassungAb = erfassung ?? kalenderStart ?? KlassenbuchService.Heute();
        var themaAb = EinstellungsKatalog.AlsDatum(R(EinstellungsKatalog.ThemaAb)) ?? erfassungAb;
        int Z(string k) => EinstellungsKatalog.AlsZahl(R(k), EinstellungsKatalog.StandardZahl(k));
        return new SchulWerte(
            SchuleName: R(EinstellungsKatalog.SchuleName) ?? "",
            SchuleKurzname: R(EinstellungsKatalog.SchuleKurzname) ?? "",
            Schuljahr: schuljahr,
            ErfassungAb: erfassungAb,
            ErfassungAbAusKalender: ausKalender,
            ThemaAb: themaAb,
            HalbjahrAb: EinstellungsKatalog.AlsDatum(R(EinstellungsKatalog.HalbjahrAb)),
            EintraegeLoeschenNachTagen: Z(EinstellungsKatalog.EintraegeLoeschen),
            ProtokollTage: Z(EinstellungsKatalog.ProtokollTage),
            BerichteNurAdmin: EinstellungsKatalog.AlsSchalter(R(EinstellungsKatalog.BerichteNurAdmin), false),
            SitzungStunden: Z(EinstellungsKatalog.SitzungStunden),
            AngemeldetBleibenTage: Z(EinstellungsKatalog.AngemeldetBleibenTage),
            GruendeLoeschenNachTagen: Z(EinstellungsKatalog.GruendeLoeschen),
            AbgangKontenLoeschenNachTagen: Z(EinstellungsKatalog.AbgangKontenLoeschen),
            Leseprotokoll: EinstellungsKatalog.AlsSchalter(R(EinstellungsKatalog.Leseprotokoll), false),
            GrundErfassen: EinstellungsKatalog.AlsSchalter(R(EinstellungsKatalog.GrundErfassen), true),
            SchuljahrBehaltenJahre: Z(EinstellungsKatalog.SchuljahrBehalten));
    }

    // -----------------------------------------------------------------
    //  Übernahme beim Start (Entscheidung 140)
    // -----------------------------------------------------------------

    public const string UebernahmeAkteur = "Übernahme (appsettings)";

    /// <summary>
    /// Legt fehlende Zeilen an – mit dem Wert aus appsettings, sonst Standard – und protokolliert die übernommenen
    /// Werte. Weicht bei vorhandenen Zeilen ein Dateiwert ab, steht ein Hinweis im Log (der Dateiwert gilt nicht).
    /// </summary>
    public static void Uebernehmen(AppDbContext db, IConfiguration cfg, ILogger log)
    {
        var vorhanden = db.Einstellungen.AsNoTracking().ToDictionary(e => e.Schluessel, StringComparer.Ordinal);
        var jetzt = DateTime.UtcNow;
        var uebernommen = new List<string>();
        int neu = 0;

        foreach (var d in EinstellungsKatalog.Alle)
        {
            string? dateiWert = null;
            if (d.DateiSchluessel != null && !string.IsNullOrWhiteSpace(cfg[d.DateiSchluessel]))
            {
                dateiWert = EinstellungsKatalog.Normalisieren(d, cfg[d.DateiSchluessel], out var fehler);
                if (fehler != null)
                    log.LogWarning("Einstellungen: „{Datei}“ in appsettings ist ungültig ({Fehler}) – es gilt der Standard.",
                        d.DateiSchluessel, fehler);
            }

            if (vorhanden.TryGetValue(d.Schluessel, out var zeile))
            {
                if (dateiWert != null && dateiWert != zeile.Wert)
                    log.LogInformation("Einstellungen: „{Datei}“ steht in appsettings ({DateiWert}) – es gilt der Wert aus der App " +
                        "(Kontomenü → Einstellungen): {Wert}.", d.DateiSchluessel, EinstellungsKatalog.Text(d, dateiWert),
                        EinstellungsKatalog.Text(d, zeile.Wert));
                continue;
            }

            db.Einstellungen.Add(new Einstellung
            {
                Schluessel = d.Schluessel,
                Wert = dateiWert,
                GeaendertAm = dateiWert != null ? jetzt : null,
                GeaendertVon = dateiWert != null ? UebernahmeAkteur : null,
            });
            neu++;
            if (dateiWert != null) uebernommen.Add($"{d.Titel}: {EinstellungsKatalog.Text(d, dateiWert)}");
        }

        if (neu == 0) return;
        db.EinstellungsProtokolle.Add(new EinstellungsProtokoll
        {
            Zeit = jetzt,
            Akteur = "System",
            Schluessel = "*",
            Neu = vorhanden.Count == 0 ? "Startwerte angelegt" : $"{neu} neue Einstellung(en) angelegt",
            Details = uebernommen.Count > 0 ? "aus appsettings übernommen: " + string.Join("; ", uebernommen) : "alle mit Standard",
        });
        db.SaveChanges();
        log.LogInformation("Einstellungen: {Anzahl} Einstellung(en) angelegt, {Uebernommen} Wert(e) aus appsettings übernommen. " +
            "Ab jetzt gelten die Werte in der App (Kontomenü → Einstellungen).", neu, uebernommen.Count);
    }
}
