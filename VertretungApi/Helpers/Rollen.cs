using System.Security.Claims;

namespace VertretungApi.Helpers;

// =====================================================================
//  Rollen, Claims und Zugriffsrichtlinien (Phase 2, Schritt 4).
//
//  Personal  = Admin, Lehrer, Klassenlehrer, Stufenkoordination.
//  PlanLesen = Wochen-/Tagespläne von Lehrkräften, Klassen und Kursen:
//              nur Personal – außer in appsettings steht "Woche:OhneLogin": true,
//              dann für alle (auch ohne Anmeldung). Schüler sehen nur /api/woche/ich.
//  Kontenverwaltung (Schritt 5): Admin alles; Klassenleitung/Stufenkoordination
//              dürfen Passwörter der Schülerkonten ihrer Klasse/Stufe zurücksetzen.
//  P7a: Sekretariat (Fehlmeldungen) – eigene Rolle außerhalb von Personal, siehe unten.
// =====================================================================

public static class Rollen
{
    public const string Admin = "Admin";
    public const string Schueler = "Schueler";

    /// <summary>Für [Authorize(Roles = Rollen.Personal)].</summary>
    public const string Personal = "Admin,Lehrer,Klassenlehrer,Stufenkoordination";

    /// <summary>Für [Authorize(Roles = Rollen.KontenSehen)]: Kontenliste/Zurücksetzen (Schritt 5).</summary>
    public const string KontenSehen = "Admin,Klassenlehrer,Stufenkoordination";

    // -----------------------------------------------------------------
    //  P7a (Entscheidungen 349, 355): Rolle „Sekretariat“ – gehört NICHT zu Personal (kein Plan, kein Klassenbuch, keine
    //  Konten). Sie erreicht nur api/meldungen, api/auth (Anmeldung, Passwort, zweiter Faktor) und api/gesundheit; alles
    //  andere lehnt die Mittelschicht in Program.cs mit 403 ab (Tor, ohne Text) – auch Aufrufe mit [Authorize] ohne Rolle.
    // -----------------------------------------------------------------
    public const string Sekretariat = "Sekretariat";

    /// <summary>Klassenleitung, Stufenkoordination, Admin (Liste „Meldungen“, „gesehen“).</summary>
    public const string Leitung = "Admin,Klassenlehrer,Stufenkoordination";

    /// <summary>Zweiter Faktor einrichten/ausschalten: Personal und Sekretariat (355).</summary>
    public const string FaktorKonten = Personal + "," + Sekretariat;

    /// <summary>api/meldungen/rechte: Personal und Sekretariat.</summary>
    public const string Meldungen = Personal + "," + Sekretariat;

    /// <summary>Meldung eintragen, zurücknehmen, als Entschuldigung übernehmen: Leitung und Sekretariat (Rechte in der Aktion).</summary>
    public const string MeldungenEintragen = Leitung + "," + Sekretariat;

    /// <summary>Schüler suchen und „Heute eingetragen“: Sekretariat und Admin.</summary>
    public const string MeldungenSuche = Admin + "," + Sekretariat;

    private static readonly string[] SekretariatPfade = { "/api/meldungen", "/api/auth", "/api/gesundheit" };

    /// <summary>P7a: Darf das Sekretariat diesen Pfad überhaupt erreichen? (Mittelschicht in Program.cs)</summary>
    public static bool ErlaubtFuerSekretariat(PathString pfad)
        => SekretariatPfade.Any(p => pfad.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>Name der Richtlinie für Plan-Abfragen (siehe Program.cs).</summary>
    public const string PlanLesen = "PlanLesen";

    /// <summary>Claim mit dem Lehrerkürzel (wie bisher).</summary>
    public const string KuerzelClaim = "lehrerKuerzel";

    /// <summary>Claim mit dem Sicherheitsstempel des Kontos (Widerruf von Tokens).</summary>
    public const string StempelClaim = "stempel";

    /// <summary>
    /// Wird in Program.cs je Anfrage aus der Datenbank gesetzt, solange das Konto ein
    /// Startpasswort bzw. zurückgesetztes Passwort hat. Dann sind nur die Pfade in
    /// <see cref="ErlaubtBeiPasswortPflicht"/> erlaubt.
    /// </summary>
    public const string PasswortPflichtClaim = "passwortAendern";

    private static readonly string[] PflichtPfade =
    {
        "/api/auth/passwort", "/api/auth/me", "/api/auth/optionen", "/api/auth/login",
        "/api/auth/ueberall-abmelden",
    };

    public static bool ErlaubtBeiPasswortPflicht(PathString pfad)
        => PflichtPfade.Any(p => pfad.Equals(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// P6a (226): Wird in Program.cs je Anfrage gesetzt, wenn das Konto erst den zweiten Faktor einrichten muss –
    /// Wert „einrichten“ (Pflicht, noch keiner) bzw. „neu“ (keine Wiederherstellungscodes mehr). Dann sind nur die
    /// Pfade in <see cref="ErlaubtBeiFaktorPflicht"/> erlaubt. Kommt erst nach der Passwort-Pflicht.
    /// </summary>
    public const string FaktorPflichtClaim = "faktorEinrichten";

    private const string FaktorPfad = "/api/auth/zweiter-faktor";

    public static bool ErlaubtBeiFaktorPflicht(PathString pfad)
        => ErlaubtBeiPasswortPflicht(pfad) || pfad.StartsWithSegments(FaktorPfad, StringComparison.OrdinalIgnoreCase);

    private static readonly string[] PersonalListe = Personal.Split(',');

    public static bool IstPersonal(ClaimsPrincipal u) => PersonalListe.Any(u.IsInRole);

    public static string? Kuerzel(ClaimsPrincipal u) => u.FindFirst(KuerzelClaim)?.Value;

    public static int? BenutzerId(ClaimsPrincipal u)
        => int.TryParse(u.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : null;
}
