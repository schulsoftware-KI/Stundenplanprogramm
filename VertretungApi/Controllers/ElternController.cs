using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VertretungApi.Data;
using VertretungApi.Dtos;
using VertretungApi.Helpers;
using VertretungApi.Model;
using VertretungApi.Services;

namespace VertretungApi.Controllers;

// =====================================================================
//  P7b-1 – Elternzugang (Entscheidungen 149–157, 346–363; Vorschlag P7 §5). Alle Aufrufe der Eltern liegen unter
//  api/eltern – die Mittelschicht in Program.cs lässt Elternkonten nur hierhin (und an api/auth, api/gesundheit).
//
//  ohne Anmeldung:
//    POST   api/eltern/einrichten                 Elternkonto mit Code anlegen { code, benutzername, passwort }
//  Eltern:
//    GET    api/eltern/kinder                     verknüpfte Kinder mit freigegebenen Bereichen
//    POST   api/eltern/kinder                     weiteres Kind mit Code verknüpfen { code }
//    GET    api/eltern/kind/{id}/woche?datum=&wochen=   Plan mit Vertretungen (wie das Kind, ohne Gründe)
//    GET    api/eltern/kind/{id}/fehlzeiten?von=&bis=   Fehlzeiten (wie das Kind)
//    GET    api/eltern/kind/{id}/hausaufgaben     Hausaufgaben (wie das Kind; nur mit den Schaltern für Schüler und Eltern)
//    GET    api/eltern/kind/{id}/themen           Themen der letzten vier Wochen (ebenso)
//    GET    api/eltern/kind/{id}/meldungen        P7b-2: Krankmeldungen des Kindes mit Stand und Grenzen (Bereich „Krankmeldung“)
//    POST   api/eltern/kind/{id}/meldungen        P7b-2: Krankmeldung { vonDatum, vonStunde?, bisDatum } (ab heute, im Voraus)
//    DELETE api/eltern/kind/{id}/meldungen/{mid}  P7b-2: eigene Meldung am selben Tag zurücknehmen
//    GET    api/eltern/kind/{id}/eintraege        P7b-2: Einträge zum Kind (Bereich „Einträge“, 362)
//  Schüler (P7b-2, 154):
//    GET    api/eltern/ich                        volljährig? verknüpfte Elternkonten, „Meine Eltern dürfen weiter sehen“
//    POST   api/eltern/ich/zustimmung             { an } – nur volljährig; Kontenprotokoll
//  Klassenleitung/Stufenkoordination des Kindes, Admin (Sekretariat: nur die beiden ersten, mit Schalter):
//    GET    api/eltern/schueler/{id}              „Elternzugang…“: verknüpfte Konten, offener Code, Rechte
//    POST   api/eltern/schueler/{id}/code         neuer Code (nur in der Antwort; ersetzt einen offenen)
//    DELETE api/eltern/verknuepfung/{id}          Verknüpfung trennen
//    POST   api/eltern/verknuepfung/{id}/passwort Passwort des Elternkontos zurücksetzen (Startpasswort)
//  KZ (448–453) – Klassenleitung/Stufenkoordination (nur ihre Klassen bzw. Stufen), Admin, Sekretariat mit Schalter:
//    GET    api/eltern/sammelcodes/gruppen        Klassen bzw. Stufen mit Zahl der Kinder ohne Elternkonto
//    POST   api/eltern/sammelcodes                Vorschau bzw. Erzeugen { gruppe, offeneErsetzen, freienPlatz, nur, erzeugen }
//                                                 – Codes nur in der Antwort des Erzeugens
//
//  Antworten: „Elternzugang anbieten“ aus → 403 mit Text (Eltern; Codes); fremdes oder unbekanntes Kind → 404; Bereich aus →
//  403 mit Text. Leseprotokoll (P6b): Plan, Fehlzeiten, Hausaufgaben und Themen eines Kindes (Rolle Eltern), „Elternzugang…“;
//  P7b-2: Krankmeldungen und Einträge eines Kindes.
// =====================================================================

[ApiController]
[Route("api/eltern")]
public class ElternController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly Schuleinstellungen _einst;
    private readonly Leseprotokoll _lese;
    private readonly LoginBremse _bremse;
    private readonly Anmeldedienst _anmeldung;

    public ElternController(AppDbContext db, Schuleinstellungen einst, Leseprotokoll lese, LoginBremse bremse,
        Anmeldedienst anmeldung)
    {
        _db = db;
        _einst = einst;
        _lese = lese;
        _bremse = bremse;
        _anmeldung = anmeldung;
    }

    private IActionResult Fehler(KbErgebnis e) => StatusCode(e.Status, new { fehler = e.Fehler });

    private IActionResult Antwort(KbErgebnis e) => e.Status == 200 ? Ok(new { meldung = e.Meldung }) : Fehler(e);

    private static DateOnly Heute() => KlassenbuchService.Heute();

    // -----------------------------------------------------------------
    //  Ohne Anmeldung: Konto mit Code einrichten
    // -----------------------------------------------------------------

    [AllowAnonymous]
    [HttpPost("einrichten")]
    public async Task<IActionResult> Einrichten([FromBody] ElternEinrichtenDto dto)
    {
        var adresse = HttpContext.Connection.RemoteIpAddress;
        string schluessel = "adresse:" + (adresse is null ? "?" : Zugriffsschutz.Normal(adresse).ToString());
        if (_bremse.Gesperrt(schluessel, adresse, ElternService.BremsBereich) is TimeSpan w) return Gebremst(w);

        var (e, fehlversuch) = await ElternService.EinrichtenAsync(_db, _einst, _anmeldung.JwtKey, dto);
        if (fehlversuch) _bremse.Fehlschlag(schluessel, adresse, ElternService.BremsBereich);
        else if (e.Ergebnis.Status == 200) _bremse.Erfolg(schluessel, ElternService.BremsBereich);
        return e.Ergebnis.Status == 200
            ? Ok(new { meldung = e.Ergebnis.Meldung, benutzername = e.Benutzername })
            : Fehler(e.Ergebnis);
    }

    // -----------------------------------------------------------------
    //  Eltern
    // -----------------------------------------------------------------

    [Authorize(Roles = Rollen.Eltern)]
    [HttpGet("kinder")]
    public async Task<IActionResult> Kinder()
    {
        if (Rollen.BenutzerId(User) is not int kontoId) return Unauthorized();
        if (!(await _einst.ElternAsync(_db)).An) return StatusCode(403, new { fehler = ElternService.AusText });
        return Ok(await ElternService.KinderAsync(_db, _einst, kontoId));
    }

    [Authorize(Roles = Rollen.Eltern)]
    [HttpPost("kinder")]
    public async Task<IActionResult> KindHinzufuegen([FromBody] ElternCodeEingabeDto dto)
    {
        if (Rollen.BenutzerId(User) is not int kontoId) return Unauthorized();
        string name = User.Identity?.Name ?? "";
        var adresse = HttpContext.Connection.RemoteIpAddress;
        if (_bremse.Gesperrt(name, adresse, ElternService.BremsBereich) is TimeSpan w) return Gebremst(w);
        var (e, fehlversuch) = await ElternService.KindHinzufuegenAsync(_db, _einst, _anmeldung.JwtKey, kontoId, dto.Code);
        if (fehlversuch) _bremse.Fehlschlag(name, adresse, ElternService.BremsBereich);
        else if (e.Status == 200) _bremse.Erfolg(name, ElternService.BremsBereich);
        return Antwort(e);
    }

    [Authorize(Roles = Rollen.Eltern)]
    [HttpGet("kind/{id:int}/woche")]
    public async Task<IActionResult> Woche(int id, [FromQuery] DateOnly? datum, [FromQuery] int wochen = 1)
    {
        var z = await KindAsync(id);
        if (!z.Ok) return Fehler(new KbErgebnis(z.Status, z.Fehler));
        if (!z.Bereiche.Plan) return StatusCode(403, new { fehler = ElternService.BereichText });
        var s = z.Schueler!;
        var plan = await WochenplanService.SchuelerPlanAsync(_db, s, datum ?? Heute(), wochen,
            InhaltLeser.FuerSchueler(z.Bereiche.Themen, z.Bereiche.Hausaufgaben),
            await SchuljahrRechte.GesperrtFuerAsync(_db, false));
        await _lese.AufzeichnenAsync(User, new LeseZugriff(LeseAnsichten.PlanSchueler,
            LeseAnsichten.SchuelerGegenstand(id, null), SchuelerId: id, IstPseudo: s.IstPseudo));
        return Ok(plan);
    }

    [Authorize(Roles = Rollen.Eltern)]
    [HttpGet("kind/{id:int}/fehlzeiten")]
    public async Task<IActionResult> Fehlzeiten(int id, [FromQuery] DateOnly? von, [FromQuery] DateOnly? bis)
    {
        var z = await KindAsync(id);
        if (!z.Ok) return Fehler(new KbErgebnis(z.Status, z.Fehler));
        if (!z.Bereiche.Fehlzeiten) return StatusCode(403, new { fehler = ElternService.BereichText });
        var (v, b) = await FehlzeitenService.ZeitraumAsync(_db, von, bis);
        // P5a (216): Zeiträume eines abgeschlossenen Schuljahres sieht nur die Verwaltung – wie beim Kind selbst.
        var (_, sperre) = await SchuljahrRechte.LesenZeitraumAsync(_db,
            new KbNutzer(User.Identity?.Name ?? "", BenutzerRolle.Eltern, null, Array.Empty<string>()), v, b);
        if (sperre != null) return Fehler(sperre);
        var d = await FehlzeitenService.SchuelerAsync(_db, null, id, v, b, null, null);
        if (d == null) return NotFound(new { fehler = ElternService.KindNichtText });
        await _lese.AufzeichnenAsync(User, new LeseZugriff(LeseAnsichten.FehlzeitenSchueler,
            LeseAnsichten.SchuelerGegenstand(id, d.Klasse), SchuelerId: id));
        return Ok(d);
    }

    [Authorize(Roles = Rollen.Eltern)]
    [HttpGet("kind/{id:int}/hausaufgaben")]
    public async Task<IActionResult> Hausaufgaben(int id)
    {
        var z = await KindAsync(id);
        if (!z.Ok) return Fehler(new KbErgebnis(z.Status, z.Fehler));
        if (!z.Bereiche.Hausaufgaben) return StatusCode(403, new { fehler = ElternService.BereichText });
        var d = await UnterrichtInhaltService.HausaufgabenAsync(_db, z.Schueler!, z.Bereiche.Themen);
        await _lese.AufzeichnenAsync(User, new LeseZugriff(LeseAnsichten.HausaufgabenSchueler,
            LeseAnsichten.SchuelerGegenstand(id, null), SchuelerId: id, IstPseudo: z.Schueler!.IstPseudo));
        return Ok(d);
    }

    [Authorize(Roles = Rollen.Eltern)]
    [HttpGet("kind/{id:int}/themen")]
    public async Task<IActionResult> Themen(int id)
    {
        var z = await KindAsync(id);
        if (!z.Ok) return Fehler(new KbErgebnis(z.Status, z.Fehler));
        if (!z.Bereiche.Themen) return StatusCode(403, new { fehler = ElternService.BereichText });
        var d = await UnterrichtInhaltService.ThemenSchuelerAsync(_db, z.Schueler!);
        await _lese.AufzeichnenAsync(User, new LeseZugriff(LeseAnsichten.ThemenSchueler,
            LeseAnsichten.SchuelerGegenstand(id, null), SchuelerId: id, IstPseudo: z.Schueler!.IstPseudo));
        return Ok(d);
    }

    // ---- P7b-2 (153): Krankmeldung durch Eltern ----

    [Authorize(Roles = Rollen.Eltern)]
    [HttpGet("kind/{id:int}/meldungen")]
    public async Task<IActionResult> Meldungen(int id)
    {
        var z = await KindAsync(id);
        if (!z.Ok) return Fehler(new KbErgebnis(z.Status, z.Fehler));
        if (!z.Bereiche.Krankmeldung) return StatusCode(403, new { fehler = ElternService.BereichText });
        var d = await MeldungService.AppListeAsync(_db, await _einst.ElternAsync(_db), z.Schueler!, Ich, MeldungQuelle.Eltern, true);
        await _lese.AufzeichnenAsync(User, new LeseZugriff(LeseAnsichten.MeldungenKind,
            LeseAnsichten.SchuelerGegenstand(id, null), SchuelerId: id, IstPseudo: z.Schueler!.IstPseudo));
        return Ok(d);
    }

    [Authorize(Roles = Rollen.Eltern)]
    [HttpPost("kind/{id:int}/meldungen")]
    public async Task<IActionResult> Melden(int id, [FromBody] MeldungAppNeuDto? dto)
    {
        var z = await KindAsync(id);
        if (!z.Ok) return Fehler(new KbErgebnis(z.Status, z.Fehler));
        if (!z.Bereiche.Krankmeldung) return StatusCode(403, new { fehler = ElternService.BereichText });
        var (e, antwort) = await MeldungService.EintragenAppAsync(_db, _einst, await _einst.ElternAsync(_db), Ich,
            MeldungQuelle.Eltern, z.Schueler!, dto, true);
        return e.Status == 200 && antwort != null ? Ok(antwort) : Fehler(e);
    }

    [Authorize(Roles = Rollen.Eltern)]
    [HttpDelete("kind/{id:int}/meldungen/{mid:int}")]
    public async Task<IActionResult> MeldungZuruecknehmen(int id, int mid)
    {
        var z = await KindAsync(id);
        if (!z.Ok) return Fehler(new KbErgebnis(z.Status, z.Fehler));
        if (!z.Bereiche.Krankmeldung) return StatusCode(403, new { fehler = ElternService.BereichText });
        return Antwort(await MeldungService.ZuruecknehmenAppAsync(_db, _einst, Ich, MeldungQuelle.Eltern, id, mid));
    }

    // ---- P7b-2 (362): Einträge zum Kind ----

    [Authorize(Roles = Rollen.Eltern)]
    [HttpGet("kind/{id:int}/eintraege")]
    public async Task<IActionResult> Eintraege(int id)
    {
        var z = await KindAsync(id);
        if (!z.Ok) return Fehler(new KbErgebnis(z.Status, z.Fehler));
        if (!z.Bereiche.Eintraege) return StatusCode(403, new { fehler = ElternService.BereichText });
        var d = await ElternService.EintraegeAsync(_db, await _einst.ElternAsync(_db), z.Schueler!, z.SekII);
        await _lese.AufzeichnenAsync(User, new LeseZugriff(LeseAnsichten.EintraegeEltern,
            LeseAnsichten.SchuelerGegenstand(id, null), SchuelerId: id, IstPseudo: z.Schueler!.IstPseudo));
        return Ok(d);
    }

    // ---- P7b-2 (154): Schülerkonto – „Meine Eltern dürfen weiter sehen“ ----

    [Authorize(Roles = Rollen.Schueler)]
    [HttpGet("ich")]
    public async Task<IActionResult> IchLesen()
    {
        if (Rollen.BenutzerId(User) is not int kontoId) return Unauthorized();
        var d = await ElternService.IchAsync(_db, _einst, kontoId);
        return d == null ? NotFound(new { fehler = ElternService.KeinSchuelerText }) : Ok(d);
    }

    [Authorize(Roles = Rollen.Schueler)]
    [HttpPost("ich/zustimmung")]
    public async Task<IActionResult> Zustimmung([FromBody] ElternZustimmungDto? dto)
    {
        if (Rollen.BenutzerId(User) is not int kontoId) return Unauthorized();
        if (dto?.An is not bool an) return BadRequest(new { fehler = "Bitte an oder aus wählen." });
        return Antwort(await ElternService.ZustimmungAsync(_db, kontoId, an));
    }

    private string Ich => User.Identity?.Name ?? "";

    private async Task<ElternService.KindZugriff> KindAsync(int schuelerId)
        => Rollen.BenutzerId(User) is int kontoId
            ? await ElternService.KindAsync(_db, _einst, kontoId, schuelerId)
            : new ElternService.KindZugriff(404, ElternService.KindNichtText, null, false, ElternBereiche.Keine);

    // -----------------------------------------------------------------
    //  Leitung (Klassenleitung, Stufenkoordination, Admin; Sekretariat mit Schalter)
    // -----------------------------------------------------------------

    [Authorize(Roles = Rollen.ElternCodes)]
    [HttpGet("schueler/{id:int}")]
    public async Task<IActionResult> Schueler(int id)
    {
        var u = await NutzerAsync();
        if (u == null) return Unauthorized();
        var e = await ElternService.SchuelerAsync(_db, _einst, u, id);
        if (e.Dto == null) return Fehler(e.Ergebnis);
        await _lese.AufzeichnenAsync(User, new LeseZugriff(LeseAnsichten.Elternzugang,
            LeseAnsichten.SchuelerGegenstand(id, e.Dto.Klasse), SchuelerId: id));
        return Ok(e.Dto);
    }

    [Authorize(Roles = Rollen.ElternCodes)]
    [HttpPost("schueler/{id:int}/code")]
    public async Task<IActionResult> Code(int id)
    {
        var u = await NutzerAsync();
        if (u == null) return Unauthorized();
        var e = await ElternService.CodeErzeugenAsync(_db, _einst, _anmeldung.JwtKey, u, id);
        return e.Dto != null ? Ok(e.Dto) : Fehler(e.Ergebnis);
    }

    // ---- KZ (448–453): Elterncodes für eine ganze Klasse bzw. Stufe ----

    [Authorize(Roles = Rollen.ElternCodes)]
    [HttpGet("sammelcodes/gruppen")]
    public async Task<IActionResult> SammelGruppen()
    {
        var u = await NutzerAsync();
        if (u == null) return Unauthorized();
        var (e, dto) = await ElternService.SammelGruppenAsync(_db, _einst, u);
        return dto != null ? Ok(dto) : Fehler(e);
    }

    [Authorize(Roles = Rollen.ElternCodes)]
    [HttpPost("sammelcodes")]
    public async Task<IActionResult> Sammelcodes([FromBody] ElternSammelDto dto)
    {
        var u = await NutzerAsync();
        if (u == null) return Unauthorized();
        var e = await ElternService.SammelAsync(_db, _einst, _anmeldung.JwtKey, u, dto);
        if (e.Dto == null) return Fehler(e.Ergebnis);
        // Leseprotokoll (P6b): wie „Elternzugang…“, hier für die ganze Klasse bzw. Stufe (Vorschau und Erzeugen)
        await _lese.AufzeichnenAsync(User, new LeseZugriff(LeseAnsichten.Elternzugang,
            LeseAnsichten.GruppenGegenstand(e.Dto.Gruppe), Gruppe: e.Dto.Gruppe));
        return Ok(e.Dto);
    }

    [Authorize(Roles = Rollen.Leitung)]
    [HttpDelete("verknuepfung/{id:int}")]
    public async Task<IActionResult> Trennen(int id)
    {
        var u = await NutzerAsync();
        if (u == null) return Unauthorized();
        return Antwort(await ElternService.TrennenAsync(_db, _einst, u, id));
    }

    [Authorize(Roles = Rollen.Leitung)]
    [HttpPost("verknuepfung/{id:int}/passwort")]
    public async Task<IActionResult> Passwort(int id)
    {
        var u = await NutzerAsync();
        if (u == null) return Unauthorized();
        var (e, dto) = await ElternService.PasswortAsync(_db, _einst, _bremse, u, id);
        return dto != null ? Ok(dto) : Fehler(e);
    }

    // -----------------------------------------------------------------

    /// <summary>Angemeldete Person samt Kürzel und Zuständigkeit (mit Schuljahr, P5a) – aus der Datenbank.</summary>
    private async Task<KbNutzer?> NutzerAsync()
    {
        var id = Rollen.BenutzerId(User);
        if (id == null) return null;
        var b = await _db.Benutzer.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id.Value);
        if (b == null) return null;
        return KlassenbuchService.NutzerAus(b, await _einst.AktuellesSchuljahrAsync(_db));
    }

    private IActionResult Gebremst(TimeSpan w)
    {
        int sek = Math.Max(1, (int)Math.Ceiling(w.TotalSeconds));
        Response.Headers.RetryAfter = sek.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return StatusCode(StatusCodes.Status429TooManyRequests, new
        {
            fehler = sek < 120 ? $"Zu viele falsche Codes. Bitte in {sek} Sekunden erneut versuchen."
                : $"Zu viele falsche Codes. Bitte in {(int)Math.Ceiling(sek / 60.0)} Minuten erneut versuchen.",
            sekunden = sek
        });
    }
}
