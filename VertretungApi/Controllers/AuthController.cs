using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VertretungApi.Data;
using VertretungApi.Helpers;
using VertretungApi.Model;
using VertretungApi.Services;
using E = VertretungApi.Services.Anmeldeprotokoll.Ergebnisse;

namespace VertretungApi.Controllers;

// =====================================================================
//  Auth (Phase 1C, erweitert in Phase 2 Schritt 4):
//    GET  api/auth/optionen                – braucht die App eine Anmeldung? (offen); seit P3 auch Name und
//                                            Kurzname der Schule und die Dauer von „Angemeldet bleiben“ (201);
//                                            seit PB-1a „probebetrieb“ (Band in der App, 299), seit LT „lokalerTest“
//    POST api/auth/login                   – Login -> JWT (mit „angemeldet bleiben"); seit P6a bei einem Konto mit
//                                            zweitem Faktor stattdessen { codeNoetig, vorgang } (5 Minuten)
//    POST api/auth/login/code              – P6a: { vorgang, code } -> JWT (Code der App bzw. Wiederherstellungscode)
//    GET  api/auth/me                      – wer bin ich (JWT)
//    POST api/auth/ueberall-abmelden       – eigene Tokens auf allen Geräten ungültig machen
//    POST api/auth/abmelden/{benutzername} – dasselbe für ein anderes Konto (Admin)
//    POST api/auth/passwort                – eigenes Passwort ändern (Schritt 5) -> neues JWT
//    POST api/auth/seed-konten             – Testkonten anlegen (X-Api-Key, nur Entwicklung); seit P7b-1 auch „eltern“
//  P7b-1: optionen meldet „elternZugang“ (Link auf der Anmeldeseite), me für Schülerkonten „schueler“ (Hausaufgaben/Themen
//  sichtbar). Elternkonten entstehen ohne Anmeldung über api/eltern/einrichten (ElternController).
//  P7b-2: „schueler“ meldet dazu volljaehrig, krankmeldung (selbst) und eltern (Zahl der verknüpften Elternkonten); seed-konten
//  legt dazu „sVoll“ an (der erste volljährige Pseudo-Schüler).
//  EB-1a: me meldet für Admin-Konten „betrieb“ (Betriebsart, Freigabe, offene Punkte, Sicherung fehlt – Band der App).
//  Zweiter Faktor einrichten/ausschalten: ZweiterFaktorController (api/auth/zweiter-faktor).
//
//  Schritt 5: Gesperrte Konten können sich nicht anmelden. Konten mit Startpasswort bzw.
//  zurückgesetztem Passwort (MussPasswortAendern) dürfen nach der Anmeldung nur das
//  Passwort ändern (Sperre in Program.cs). Kontenverwaltung: KontenController.
//
//  Jedes Token trägt den Sicherheitsstempel des Kontos; Program.cs vergleicht ihn bei
//  jeder Anfrage mit der Datenbank. Neuer Stempel = alle alten Tokens ungültig.
//
//  P6a (Entscheidungen 225–229), Reihenfolge geändert mit 329 (PB-E Befund 10):
//  - Reihenfolge: Bremse → Adresse (nur Admin-Konten, Zugriff:AdminNurSchule) → Passwort → gesperrt → zweiter Faktor
//    → Token. Von außerhalb des Schulnetzes bekommt ein Admin-Konto immer dieselbe Antwort „nur aus dem Schulnetz“ –
//    das Passwort wird gar nicht erst geprüft. So verrät die Antwort nicht mehr, ob ein Passwort stimmt (bis P6a kam
//    erst das Passwort, und „nur aus dem Schulnetz“ hieß „Passwort richtig“); sie verrät nur, dass es ein Admin-Konto
//    ist. Diese Versuche zählen nicht in der Login-Bremse (es wird kein Passwort geprüft; so kann niemand von außen
//    das Admin-Konto für die Schule bremsen) und stehen als „Adresse nicht erlaubt“ im Anmeldeprotokoll.
//  - Ein gesperrtes Konto erfährt das wie bisher erst nach dem richtigen Passwort – vor der Code-Abfrage.
//  - Falsche Codes zählen in der Bremse (Konto und Adresse) und im Anmeldeprotokoll. Bei einem Konto mit zweitem
//    Faktor setzt erst der richtige Code den Zähler des Kontos zurück.
//  - Anmeldeprotokoll (228): erfolglose Anmeldungen aller Konten, erfolgreiche nur von Admin-Konten und mit
//    Wiederherstellungscode. Nach der Anmeldung nennt die Antwort die erfolglosen Versuche seit der letzten.
// =====================================================================

[ApiController]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IConfiguration _cfg;
    private readonly LoginBremse _bremse;
    private readonly Schuleinstellungen _einst;
    private readonly Anmeldedienst _anmeldung;
    private readonly Zugriffsschutz _zugriff;
    private readonly ILogger<AuthController> _log;
    private readonly Betriebsstatus _betrieb;
    private readonly IHostEnvironment _env;

    // Vergleichs-Hash für unbekannte Benutzernamen: Die Antwort dauert dann genauso lange
    // wie bei einem falschen Passwort, verrät also nicht, ob es das Konto gibt.
    private static readonly string Attrappe = PasswortHasher.Hash(Guid.NewGuid().ToString());

    public AuthController(AppDbContext db, IConfiguration cfg, LoginBremse bremse, Schuleinstellungen einst,
        Anmeldedienst anmeldung, Zugriffsschutz zugriff, ILogger<AuthController> log, Betriebsstatus betrieb,
        IHostEnvironment env)
    {
        _betrieb = betrieb;
        _env = env;
        _db = db;
        _cfg = cfg;
        _bremse = bremse;
        _einst = einst;
        _anmeldung = anmeldung;
        _zugriff = zugriff;
        _log = log;
    }

    public record LoginDto(string Benutzername, string Passwort, bool AngemeldetBleiben = false);

    /// <summary>P6a: zweiter Schritt der Anmeldung – Vorgangsmerker aus dem ersten Schritt und der Code.</summary>
    public record CodeDto(string? Vorgang, string? Code);

    /// <summary>
    /// Ob die Pläne nur mit Anmeldung abrufbar sind (Schalter "Woche:OhneLogin"). P3 (E-1, Entscheidung 201): dazu Name
    /// und Kurzname der Schule und wie lange „Angemeldet bleiben“ gilt (0 = gibt es nicht) – sonst nichts Schulinternes.
    /// </summary>
    [AllowAnonymous]
    [HttpGet("optionen")]
    public async Task<IActionResult> Optionen()
    {
        var w = await _einst.LesenAsync(_db);
        return Ok(new
        {
            anmeldungNoetig = !_cfg.GetValue<bool>("Woche:OhneLogin"),
            schule = new { name = w.SchuleName, kurzname = w.SchuleKurzname, app = w.AppName },
            angemeldetBleibenTage = w.AngemeldetBleibenTage,
            // P4a (221): Testdatum der Entwicklung (Band in der App); im Echtbetrieb immer null.
            testdatum = Testdatum.Wert,
            // PB-1a (299 c): Probebetrieb – Band „Probebetrieb – nur Testdaten“, auch vor der Anmeldung
            probebetrieb = Betrieb.Probebetrieb,
            // LT (437): lokaler Testserver – Band „Lokaler Test – nur Testdaten“ (nur zusammen mit dem Probebetrieb)
            lokalerTest = Betrieb.LokalerTest,
            // P7b-1 (149): Link „Elternzugang einrichten“ auf der Anmeldeseite
            elternZugang = (await _einst.ElternAsync(_db)).An
        });
    }

    [AllowAnonymous]
    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginDto dto)
    {
        var name = (dto.Benutzername ?? "").Trim();
        var klein = name.ToLowerInvariant();
        var adresse = HttpContext.Connection.RemoteIpAddress;

        var warten = _bremse.Gesperrt(name, adresse);
        if (warten is TimeSpan w)
        {
            // P6a (228): auch gebremste Versuche gehören ins Protokoll – beim Konto, wenn es das gibt.
            var konto = klein.Length == 0 ? null
                : await _db.Benutzer.AsNoTracking().FirstOrDefaultAsync(b => b.Benutzername.ToLower() == klein);
            await ProtokollAsync(konto, E.Gebremst);
            return Gebremst(w);
        }

        // Benutzername ohne Groß-/Kleinschreibung („l1" = „L1").
        var u = await _db.Benutzer.FirstOrDefaultAsync(b => b.Benutzername.ToLower() == klein);

        // P6a (229), seit 329 (PB-E Befund 10) VOR dem Passwort: Admin-Konten nur aus dem Schulnetz (wenn eingestellt).
        // Von außen kommt immer diese Antwort – gleich, ob das Passwort stimmt; die Bremse zählt hier nicht (es wird kein
        // Passwort geprüft) und wird auch nicht zurückgesetzt.
        if (u != null && AdresseVerboten(u))
        {
            await ProtokollAsync(u, E.AdresseNichtErlaubt);
            return AdresseNichtErlaubt();
        }

        bool ok = PasswortHasher.Verify(dto.Passwort ?? "", u?.PasswortHash ?? Attrappe) && u != null;
        if (!ok || u == null)
        {
            _bremse.Fehlschlag(name, adresse);
            await ProtokollAsync(u, u == null ? E.UnbekanntesKonto : E.PasswortFalsch);
            return Unauthorized(new { fehler = "Benutzername oder Passwort falsch." });
        }

        // Erst nach richtigem Passwort verraten, dass das Konto gesperrt ist.
        if (u.Gesperrt)
        {
            _bremse.Erfolg(name);
            await ProtokollAsync(u, E.Gesperrt);
            return Gesperrt();
        }

        // P6a (225): mit zweitem Faktor statt des Tokens ein Vorgangsmerker (5 Minuten, an Konto und Stempel gebunden).
        // Der Zähler der Bremse bleibt stehen, bis der richtige Code kommt.
        if (ZweiterFaktor.Aktiv(u))
        {
            var vorgang = ZweiterFaktor.Versiegeln(_anmeldung.JwtKey, ZweiterFaktor.ZweckVorgang,
                string.Join('|', u.Id.ToString(CultureInfo.InvariantCulture), u.SicherheitsStempel, dto.AngemeldetBleiben ? "1" : "0"),
                DateTimeOffset.UtcNow + ZweiterFaktor.VorgangGueltig);
            return Ok(new
            {
                codeNoetig = true,
                vorgang,
                benutzername = u.Benutzername,
                gueltigSekunden = (int)ZweiterFaktor.VorgangGueltig.TotalSeconds
            });
        }

        _bremse.Erfolg(name);
        return Ok(await AbschliessenAsync(u, dto.AngemeldetBleiben, wiederherstellung: false));
    }

    /// <summary>
    /// P6a (225): zweiter Schritt – Code der Authenticator-App (6 Ziffern) bzw. Wiederherstellungscode. Jeder Code gilt
    /// nur einmal. 400 mit neuAnmelden = Vorgang abgelaufen bzw. ersetzt (neu mit Passwort anmelden), 401 = Code falsch.
    /// </summary>
    [AllowAnonymous]
    [HttpPost("login/code")]
    public async Task<IActionResult> LoginCode([FromBody] CodeDto dto)
    {
        var inhalt = ZweiterFaktor.Oeffnen(_anmeldung.JwtKey, ZweiterFaktor.ZweckVorgang, dto?.Vorgang, DateTimeOffset.UtcNow);
        var teile = inhalt?.Split('|');
        Benutzer? u = null;
        if (teile is { Length: 3 } && int.TryParse(teile[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            u = await _db.Benutzer.FindAsync(id);
        if (u == null || teile == null || teile[1] != u.SicherheitsStempel || !ZweiterFaktor.Aktiv(u))
            return BadRequest(new
            {
                fehler = "Die Anmeldung ist abgelaufen. Bitte melde dich noch einmal mit deinem Passwort an.",
                neuAnmelden = true
            });
        bool bleiben = teile[2] == "1";
        var adresse = HttpContext.Connection.RemoteIpAddress;

        var warten = _bremse.Gesperrt(u.Benutzername, adresse);
        if (warten is TimeSpan w)
        {
            await ProtokollAsync(u, E.Gebremst);
            return Gebremst(w);
        }
        if (u.Gesperrt)
        {
            await ProtokollAsync(u, E.Gesperrt);
            return Gesperrt();
        }
        if (AdresseVerboten(u))
        {
            await ProtokollAsync(u, E.AdresseNichtErlaubt);
            return AdresseNichtErlaubt();
        }

        var erg = ZweiterFaktor.Pruefen(u, dto!.Code, DateTimeOffset.UtcNow);
        if (!erg.Ok)
        {
            _bremse.Fehlschlag(u.Benutzername, adresse);
            await ProtokollAsync(u, E.CodeFalsch);
            return Unauthorized(new
            {
                fehler = "Der Code stimmt nicht. Gib den aktuellen Code aus der App ein (er wechselt alle 30 Sekunden) – " +
                         "oder einen deiner Wiederherstellungscodes.",
                feld = "code"
            });
        }

        _bremse.Erfolg(u.Benutzername);
        ZweiterFaktor.Anwenden(u, erg);
        return Ok(await AbschliessenAsync(u, bleiben, erg.Art == CodeArt.Wiederherstellung));
    }

    /// <summary>
    /// Anmeldung abschließen: erfolglose Versuche seit der letzten Anmeldung zählen (Hinweis in der App), letzte
    /// Anmeldung setzen, Admin-Anmeldungen und Anmeldungen mit Wiederherstellungscode protokollieren.
    /// </summary>
    private async Task<object> AbschliessenAsync(Benutzer u, bool bleiben, bool wiederherstellung)
    {
        var (anzahl, zuletzt) = await Anmeldeprotokoll.FehlversucheSeitAsync(_db, u, _log);
        u.LetzteAnmeldung = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        if (u.Rolle == BenutzerRolle.Admin || wiederherstellung)
            await ProtokollAsync(u, wiederherstellung ? E.ErfolgWiederherstellung : E.Erfolg, erfolgreich: true);
        return await _anmeldung.AntwortAsync(u, bleiben,
            new AnmeldeZusatz(anzahl, zuletzt, wiederherstellung ? ZweiterFaktor.RestCodes(u) : null));
    }

    // string? statt string: Leere Eingaben bekommen so unsere verständliche Meldung statt der Standard-Validierung.
    public record PasswortDto(string? AltesPasswort, string? NeuesPasswort, bool AngemeldetBleiben = false);

    /// <summary>
    /// Eigenes Passwort ändern (Phase 2, Schritt 5). Danach sind alle bisherigen Anmeldungen
    /// (andere Geräte) beendet; die Antwort enthält ein neues Token für dieses Gerät.
    /// Falsches bisheriges Passwort -> 400 (nicht 401, damit die App angemeldet bleibt),
    /// zählt aber für die Login-Bremse.
    /// </summary>
    [Authorize]
    [HttpPost("passwort")]
    public async Task<IActionResult> PasswortAendern([FromBody] PasswortDto dto)
    {
        var id = Rollen.BenutzerId(User);
        var u = id == null ? null : await _db.Benutzer.FindAsync(id.Value);
        if (u == null) return Unauthorized();
        var adresse = HttpContext.Connection.RemoteIpAddress;

        var warten = _bremse.Gesperrt(u.Benutzername, adresse);
        if (warten is TimeSpan w) return Gebremst(w);

        var alt = dto.AltesPasswort ?? "";
        if (!PasswortHasher.Verify(alt, u.PasswortHash))
        {
            _bremse.Fehlschlag(u.Benutzername, adresse);
            return BadRequest(new { fehler = "Das bisherige Passwort stimmt nicht.", feld = "alt" });
        }
        _bremse.Erfolg(u.Benutzername);

        var fehler = PasswortRegeln.Pruefen(dto.NeuesPasswort, u.Rolle,
            await KontenService.VerboteneNamenAsync(_db, u), alt);
        if (fehler != null) return BadRequest(new { fehler, feld = "neu" });

        u.PasswortHash = PasswortHasher.Hash(dto.NeuesPasswort!);   // von Pruefen als nicht leer bestätigt
        u.MussPasswortAendern = false;
        u.PasswortGeaendertAm = DateTime.UtcNow;
        u.SicherheitsStempel = NeuerStempel();       // andere Geräte abmelden
        KontenService.Protokoll(_db, u.Benutzername, KontenService.Aktion.PasswortGeaendert, u);
        await _db.SaveChangesAsync();

        return Ok(await _anmeldung.AntwortAsync(u, dto.AngemeldetBleiben));
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<IActionResult> Me() => Ok(new
    {
        benutzername = User.Identity?.Name,
        rolle = User.FindFirst(ClaimTypes.Role)?.Value,
        lehrerKuerzel = Rollen.Kuerzel(User),
        mussPasswortAendern = User.HasClaim(Rollen.PasswortPflichtClaim, "1"),
        faktorEinrichten = User.FindFirst(Rollen.FaktorPflichtClaim)?.Value,   // P6a: „einrichten“ | „neu“ | null
        schueler = await SchuelerSichtAsync(),                                // P7b-1 (361): nur Schülerkonten
        betrieb = await BetriebSichtAsync()                                   // EB-1a: nur Admin (Band der App)
    });

    /// <summary>
    /// EB-1a (367, 390): für das Band der Admins – Betriebsart, echte Daten freigegeben, offene Punkte der Checkliste, Sicherung
    /// fehlt (nur nach der Freigabe); für alle anderen null.
    /// </summary>
    private async Task<object?> BetriebSichtAsync()
    {
        if (!User.IsInRole(Rollen.Admin)) return null;
        return await Umstellung.BandAsync(_db, _einst, _betrieb, _cfg, Betrieb.Produktiv(_env), Request.IsHttps,
            HttpContext.RequestAborted);
    }

    /// <summary>
    /// P7b-1 (361): Was das Schülerkonto sieht (Hausaufgaben, Themen – Schalter für Sek I bzw. Sek II); sonst null.
    /// P7b-2: volljährig (154), Krankmeldung selbst (Schalter der Karte „Schüler“), Zahl der verknüpften Elternkonten und ob die
    /// Schule den Elternzugang anbietet (nur volljährig) – für die Einträge „Krank melden“ und „Meine Eltern …“ im Kontomenü.
    /// </summary>
    private async Task<object?> SchuelerSichtAsync()
    {
        if (!User.IsInRole(Rollen.Schueler) || Rollen.BenutzerId(User) is not int id) return null;
        var sid = await _db.Benutzer.AsNoTracking().Where(b => b.Id == id).Select(b => b.SchuelerId).FirstOrDefaultAsync();
        if (sid is not int schuelerId) return null;
        var s = await _db.Schueler.AsNoTracking().FirstOrDefaultAsync(x => x.Id == schuelerId);
        if (s == null) return null;
        var sicht = await _einst.SchuelerAsync(_db);
        bool sekII = FehlzeitenService.IstOberstufe(s.Stufe);
        bool volljaehrig = ElternService.Volljaehrig(s, KlassenbuchService.Heute());
        int eltern = volljaehrig ? await _db.ElternVerknuepfungen.CountAsync(v => v.SchuelerId == s.Id) : 0;
        // Korrektur K2 (Klicktest): „Meine Eltern …“ auch ohne verknüpftes Konto, solange die Schule den Elternzugang anbietet –
        // sonst könnte ein volljähriges Kind nie zustimmen und die Leitung keinen Code erzeugen (409).
        bool elternzugang = volljaehrig && (await _einst.ElternAsync(_db)).An;
        return new
        {
            hausaufgaben = sicht.Hausaufgaben(sekII), themen = sicht.Themen(sekII),
            volljaehrig, krankmeldung = volljaehrig && sicht.KrankmeldungVolljaehrig && !ElternService.IstAbgang(s), eltern,
            elternzugang,
        };
    }

    /// <summary>Meldet das eigene Konto auf allen Geräten ab (auch auf diesem).</summary>
    [Authorize]
    [HttpPost("ueberall-abmelden")]
    public async Task<IActionResult> UeberallAbmelden()
    {
        var id = Rollen.BenutzerId(User);
        var u = id == null ? null : await _db.Benutzer.FindAsync(id.Value);
        if (u == null) return Unauthorized();
        u.SicherheitsStempel = NeuerStempel();
        await _db.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>Meldet ein anderes Konto auf allen Geräten ab (z. B. verlorenes Handy). Nur Admin.</summary>
    [Authorize(Roles = Rollen.Admin)]
    [HttpPost("abmelden/{benutzername}")]
    public async Task<IActionResult> KontoAbmelden(string benutzername)
    {
        var klein = benutzername.Trim().ToLowerInvariant();
        var u = await _db.Benutzer.FirstOrDefaultAsync(b => b.Benutzername.ToLower() == klein);
        if (u == null) return NotFound(new { fehler = "Konto nicht gefunden." });
        u.SicherheitsStempel = NeuerStempel();
        KontenService.Protokoll(_db, User.Identity?.Name ?? "", KontenService.Aktion.Abgemeldet, u);
        await _db.SaveChangesAsync();
        return Ok(new { u.Benutzername, abgemeldet = true });
    }

    /// <summary>
    /// Legt Standard-Testkonten an (idempotent). Geschützt per X-Api-Key.
    /// Schülerkonten werden mit einem Pseudo-Schüler verknüpft (vorher /api/seed/pseudodaten);
    /// nach erneutem Seeden der Pseudodaten einfach noch einmal aufrufen – die Konten werden
    /// dann neu verknüpft.
    /// </summary>
    // Phase 5.1: nur in der Entwicklung (im Echtbetrieb 404) und nur, solange keine echten
    // Schüler in der Datenbank stehen – Testkonten mit bekannten Passwörtern gehören nie in
    // eine Datenbank mit echten Daten. Das erste Admin-Konto im Echtbetrieb entsteht über
    // den Befehl „admin-anlegen“ (Services/Notfallzugang.cs).
    [NurEntwicklung]
    [DesktopSchnittstelle]   // P6a (229): Adressbeschränkung und Schlüssel vor dem Lesen des Inhalts
    [AllowAnonymous]
    [HttpPost("seed-konten")]
    public async Task<IActionResult> SeedKonten()
    {
        if (!ApiSchluessel.Gueltig(Request, _cfg))      // Phase 5.1: Vergleich in konstanter Zeit
            return Unauthorized(ApiSchluessel.Fehlertext);
        if (await _db.Schueler.AnyAsync(x => !x.IstPseudo))
            return Conflict(new { fehler = "Es sind echte Schülerdaten vorhanden – Testkonten werden nicht angelegt." });

        // Testkonten mit bewusst einfachen Passwörtern (nur Entwicklung, ohne Pflicht zum Ändern).
        var standard = new (string Name, string Pw, BenutzerRolle Rolle, string? Kuerzel, string? Zustaendig)[]
        {
            ("admin", "admin123",  BenutzerRolle.Admin, null, null),
            ("L1",    "lehrer123", BenutzerRolle.Lehrer, "L1", null),
            ("L2",    "lehrer123", BenutzerRolle.Lehrer, "L2", null),
            ("kl05A", "kl123",     BenutzerRolle.Klassenlehrer, "L1", "05A"),
            ("koQ1",  "ko123",     BenutzerRolle.Stufenkoordination, "L2", "Q1"),   // Schritt 5
            ("sek",   "sek123",    BenutzerRolle.Sekretariat, null, null),             // P7a (Schalter Sekretariat.An und Faktor-Pflicht beachten)
        };
        // P7b-1: dazu unten „eltern“ / „eltern123“ (Rolle Eltern, verknüpft mit den Kindern von s05A und sQ1)

        var ergebnis = new List<object>();
        string aktuellesJahr = await _einst.AktuellesSchuljahrAsync(_db);   // P5a (219): Zuständigkeit im aktuellen Schuljahr
        foreach (var k in standard)
        {
            bool zurueck = false;
            string? zustJahr = k.Zustaendig == null ? null : aktuellesJahr;
            var konto = await _db.Benutzer.FirstOrDefaultAsync(b => b.Benutzername == k.Name);
            if (konto == null)
            {
                _db.Benutzer.Add(new Benutzer
                {
                    Benutzername = k.Name,
                    PasswortHash = PasswortHasher.Hash(k.Pw),
                    Rolle = k.Rolle,
                    LehrerKuerzel = k.Kuerzel,
                    Zustaendig = k.Zustaendig,
                    ZustaendigSchuljahr = zustJahr,
                    AngelegtAm = DateTime.UtcNow
                });
            }
            else if (konto.Rolle != k.Rolle || konto.LehrerKuerzel != k.Kuerzel || konto.Zustaendig != k.Zustaendig
                     || konto.ZustaendigSchuljahr != zustJahr)
            {
                // Ältere Testkonten nachtragen bzw. – seit 5.2c-2 – nach einem Test der „Vorschläge aus SchILD“ wieder auf
                // den Standard setzen (Rolle, Kürzel, Zuständigkeit samt Schuljahr seit P5a; das Passwort bleibt).
                konto.Rolle = k.Rolle;
                konto.LehrerKuerzel = k.Kuerzel;
                konto.Zustaendig = k.Zustaendig;
                konto.ZustaendigSchuljahr = zustJahr;
                konto.SicherheitsStempel = NeuerStempel();
                zurueck = true;
            }
            ergebnis.Add(new
            {
                k.Name, rolle = k.Rolle.ToString(), angelegt = konto == null, zustaendig = k.Zustaendig,
                zustaendigSchuljahr = zustJahr, zurueckgesetzt = zurueck
            });
        }

        // Pseudo-Schülerkonten: ein Schüler der Klasse 05A (Sek I) und einer der Q1 (Sek II); P7b-2: „sVoll“ – der erste
        // volljährige Pseudo-Schüler (seed/pseudodaten macht den zweiten jeder Stufe der Sek II volljährig, den ersten nicht).
        var schuelerKonten = new (string Name, string Pw, string Gruppe)[]
        {
            ("s05A", "schueler123", "05A"),
            ("sQ1",  "schueler123", "Q1"),
            ("sVoll", "schueler123", VolljaehrigGruppe),
        };
        foreach (var k in schuelerKonten)
        {
            var s = k.Gruppe == VolljaehrigGruppe ? await FindeVolljaehrigenPseudoSchueler() : await FindePseudoSchueler(k.Gruppe);
            var konto = await _db.Benutzer.FirstOrDefaultAsync(b => b.Benutzername == k.Name);
            if (s == null)
            {
                ergebnis.Add(new
                {
                    k.Name, rolle = "Schueler", angelegt = false,
                    hinweis = $"Kein Pseudo-Schüler für {k.Gruppe} gefunden – zuerst /api/seed/pseudodaten ausführen."
                });
                continue;
            }

            bool neu = konto == null;
            bool neuVerknuepft = false;
            if (konto == null)
            {
                _db.Benutzer.Add(new Benutzer
                {
                    Benutzername = k.Name,
                    PasswortHash = PasswortHasher.Hash(k.Pw),
                    Rolle = BenutzerRolle.Schueler,
                    SchuelerId = s.Id,
                    AngelegtAm = DateTime.UtcNow
                });
            }
            else if (konto.SchuelerId != s.Id)
            {
                konto.SchuelerId = s.Id;
                konto.SicherheitsStempel = NeuerStempel();   // alte Anmeldungen zeigten den alten Schüler
                neuVerknuepft = true;
            }
            ergebnis.Add(new
            {
                k.Name, rolle = "Schueler", angelegt = neu, neuVerknuepft,
                schueler = $"{s.Vorname} {s.Nachname} ({k.Gruppe}, Id {s.Id})"
            });
        }

        await _db.SaveChangesAsync();

        // P7b-1: Testkonto für Eltern („eltern“), verknüpft mit den Kindern von s05A (Sek I) und sQ1 (Sek II). Die Schalter
        // der Karte „Eltern“ bleiben aus (Standard) – zum Ausprobieren in den Einstellungen einschalten.
        var eltern = await _db.Benutzer.FirstOrDefaultAsync(b => b.Benutzername == "eltern");
        bool elternNeu = eltern == null;
        if (eltern == null)
        {
            eltern = new Benutzer
            {
                Benutzername = "eltern", PasswortHash = PasswortHasher.Hash("eltern123"), Rolle = BenutzerRolle.Eltern,
                AngelegtAm = DateTime.UtcNow
            };
            _db.Benutzer.Add(eltern);
            await _db.SaveChangesAsync();
        }
        else if (eltern.Rolle != BenutzerRolle.Eltern)
        {
            eltern.Rolle = BenutzerRolle.Eltern;
            eltern.LehrerKuerzel = null;
            eltern.SchuelerId = null;
            eltern.Zustaendig = null;
            eltern.ZustaendigSchuljahr = null;
            eltern.SicherheitsStempel = NeuerStempel();
        }
        var kinder = new List<string>();
        foreach (var gruppe in new[] { "05A", "Q1" })
        {
            var kind = await FindePseudoSchueler(gruppe);
            if (kind == null) continue;
            if (!await _db.ElternVerknuepfungen.AnyAsync(v => v.ElternKontoId == eltern.Id && v.SchuelerId == kind.Id))
                _db.ElternVerknuepfungen.Add(new ElternVerknuepfung
                {
                    ElternKontoId = eltern.Id, SchuelerId = kind.Id, Seit = DateTime.UtcNow, IstPseudo = true
                });
            kinder.Add($"{kind.Vorname} {kind.Nachname} ({gruppe}, Id {kind.Id})");
        }
        await _db.SaveChangesAsync();
        ergebnis.Add(new { Name = "eltern", rolle = "Eltern", angelegt = elternNeu, kinder });
        return Ok(ergebnis);
    }

    // -----------------------------------------------------------------

    private const string VolljaehrigGruppe = "volljährig";

    /// <summary>P7b-2: erster volljähriger Pseudo-Schüler mit Klasse bzw. Kurs (Testkonto „sVoll“).</summary>
    private async Task<Schueler?> FindeVolljaehrigenPseudoSchueler()
    {
        var heute = KlassenbuchService.Heute();
        return await _db.Schueler
            .Where(s => s.IstPseudo && s.VolljaehrigAb != null && s.VolljaehrigAb <= heute && s.Zugehoerigkeiten.Any())
            .OrderBy(s => s.Id)
            .FirstOrDefaultAsync();
    }

    /// <summary>Erster Pseudo-Schüler einer Klasse (z. B. "05A") bzw. einer Stufe (z. B. "Q1").</summary>
    private async Task<Schueler?> FindePseudoSchueler(string gruppe)
    {
        var inKlasse = await _db.Zugehoerigkeiten
            .Where(z => z.Lerngruppe!.Typ == LerngruppeTyp.Klasse && z.Lerngruppe.Bezeichnung == gruppe
                        && z.Schueler!.IstPseudo)
            .GueltigAm(KlassenbuchService.Heute())           // Phase 5.2b-1: heute in der Klasse
            .OrderBy(z => z.SchuelerId)
            .Select(z => z.Schueler!)
            .FirstOrDefaultAsync();
        if (inKlasse != null) return inKlasse;

        return await _db.Schueler
            .Where(s => s.IstPseudo && s.Stufe == gruppe && s.Zugehoerigkeiten.Any())
            .OrderBy(s => s.Id)
            .FirstOrDefaultAsync();
    }

    // -----------------------------------------------------------------
    //  P6a: Antworten und Protokoll
    // -----------------------------------------------------------------

    private bool AdresseVerboten(Benutzer u)
        => u.Rolle == BenutzerRolle.Admin && _zugriff.AdminNurSchule && !_zugriff.IstSchule(HttpContext.Connection.RemoteIpAddress);

    private Task ProtokollAsync(Benutzer? u, string ergebnis, bool erfolgreich = false)
        => Anmeldeprotokoll.SchreibenAsync(_db, Anmeldeprotokoll.Neu(HttpContext, _zugriff, u, ergebnis, erfolgreich), _log);

    private IActionResult Gebremst(TimeSpan w)
    {
        int sek = Math.Max(1, (int)Math.Ceiling(w.TotalSeconds));
        Response.Headers.RetryAfter = sek.ToString(CultureInfo.InvariantCulture);
        return StatusCode(StatusCodes.Status429TooManyRequests, new
        {
            fehler = $"Zu viele Fehlversuche. Bitte in {WarteText(sek)} erneut versuchen.",
            sekunden = sek
        });
    }

    private IActionResult Gesperrt() => StatusCode(StatusCodes.Status403Forbidden, new
    {
        fehler = "Dieses Konto ist gesperrt. Bitte wende dich an das Sekretariat.",
        gesperrt = true
    });

    private IActionResult AdresseNichtErlaubt() => StatusCode(StatusCodes.Status403Forbidden, new
    {
        fehler = Zugriffsschutz.AdminText,
        adresseNichtErlaubt = true
    });

    private static string NeuerStempel() => KontenService.NeuerStempel();

    private static string WarteText(int sekunden)
        => sekunden < 60 ? $"{sekunden} Sekunden"
         : sekunden < 120 ? "einer Minute"
         : $"{(int)Math.Ceiling(sekunden / 60.0)} Minuten";
}
