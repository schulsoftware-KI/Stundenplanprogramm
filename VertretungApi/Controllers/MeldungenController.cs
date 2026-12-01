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
//  P7a – Fehlmeldungen und Sekretariat (Entscheidungen 346–360; Vorschlag P7 §4.3):
//    GET    api/meldungen/rechte                  was darf ich? (Personal, Sekretariat)
//    GET    api/meldungen/suche?q=&klasse=        Schülersuche: höchstens 20 aktuelle Schüler, q ab 2 Zeichen (Sekretariat, Admin)
//    POST   api/meldungen                         Meldung eintragen { schuelerId, vonDatum, vonStunde?, bisDatum, bisStunde?,
//                                                 gemeldetVon, weg } (Sekretariat; Klassenleitung/Stufenkoordination für ihre
//                                                 Schüler; Admin)
//    GET    api/meldungen/heute                   heute eingetragene Meldungen (Sekretariat: eigene; Admin: alle)
//    DELETE api/meldungen/{id}                    Rücknahme (Sekretariat: eigene vom selben Tag; Leitung: Zuständigkeit; Admin)
//    GET    api/meldungen/klasse/{klasse}?von=&bis=   Liste „Meldungen“ mit Art und Abgleich (Leitung zuständig, Admin)
//    POST   api/meldungen/{id}/gesehen            Kenntnis (Leitung zuständig, Admin)
//    POST   api/meldungen/{id}/entschuldigen      „Als Entschuldigung übernehmen…“ (Leitung zuständig, Admin; Sekretariat nur
//                                                 mit dem Schalter „gilt als Entschuldigung“, eigene vom selben Tag)
//  P7b-2 (Nutzer 01.12.2026) – volljährige Schüler (Schalter „Volljährige melden sich selbst krank“, Karte „Schüler“):
//    GET    api/meldungen/ich                     eigene Meldungen (letzte 30 Tage und künftige) mit Grenzen
//    POST   api/meldungen/ich                     Krankmeldung { vonDatum, vonStunde?, bisDatum } (ab heute, im Voraus)
//    DELETE api/meldungen/ich/{id}                eigene Meldung am selben Tag zurücknehmen
//  Ist „Sekretariat.An“ aus, antwortet jeder Aufruf des Sekretariats mit 403 und Text. Das Sekretariat erreicht außer diesen
//  Aufrufen nur api/auth und api/gesundheit (Mittelschicht in Program.cs). Rechte im Einzelnen: Services/MeldungService.cs.
//  Leseprotokoll (P6b): Suche, Liste einer Klasse, „Heute eingetragen“ (Listenansichten, Gruppe = Klassen).
// =====================================================================

[ApiController]
[Route("api/meldungen")]
public class MeldungenController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly Schuleinstellungen _einst;
    private readonly Leseprotokoll _lese;

    public MeldungenController(AppDbContext db, Schuleinstellungen einst, Leseprotokoll lese)
    {
        _db = db;
        _einst = einst;
        _lese = lese;
    }

    private IActionResult Fehler(KbErgebnis e) => StatusCode(e.Status, new { fehler = e.Fehler });

    private IActionResult Antwort(KbErgebnis e)
        => e.Status == 200 ? Ok(new { meldung = e.Meldung }) : Fehler(e);

    /// <summary>Sekretariat bei ausgeschaltetem Schalter: 403 mit Text – sonst null.</summary>
    private async Task<IActionResult?> AusAsync(KbNutzer u)
        => u.Rolle == BenutzerRolle.Sekretariat && !(await _einst.SekretariatAsync(_db)).An
            ? StatusCode(403, new { fehler = MeldungService.AusText })
            : null;

    [Authorize(Roles = Rollen.Meldungen)]
    [HttpGet("rechte")]
    public async Task<IActionResult> Rechte()
    {
        var u = await NutzerAsync();
        if (u == null) return Unauthorized();
        if (await AusAsync(u) is IActionResult aus) return aus;
        return Ok(await MeldungService.RechteAsync(_db, _einst, u));
    }

    [Authorize(Roles = Rollen.MeldungenSuche)]
    [HttpGet("suche")]
    public async Task<IActionResult> Suche([FromQuery] string? q, [FromQuery] string? klasse)
    {
        var u = await NutzerAsync();
        if (u == null) return Unauthorized();
        if (await AusAsync(u) is IActionResult aus) return aus;
        var text = (q ?? "").Trim();
        if (text.Length < 2) return BadRequest(new { fehler = "Bitte mindestens 2 Buchstaben des Namens eingeben." });
        if (text.Length > 60) return BadRequest(new { fehler = "Der Suchtext ist zu lang." });
        var d = await MeldungService.SucheAsync(_db, _einst, text, klasse);
        string gegenstand = string.IsNullOrWhiteSpace(klasse)
            ? "Schülersuche" : "Schülersuche · " + LeseAnsichten.GruppenGegenstand(klasse);
        await _lese.AufzeichnenAsync(User, new LeseZugriff(LeseAnsichten.MeldungSuche, gegenstand,
            Gruppe: LeseAnsichten.Liste(d.Treffer.Select(t => t.Klasse))));
        return Ok(d);
    }

    [Authorize(Roles = Rollen.MeldungenEintragen)]
    [HttpPost]
    public async Task<IActionResult> Eintragen([FromBody] MeldungNeuDto dto)
    {
        var u = await NutzerAsync();
        if (u == null) return Unauthorized();
        var (e, antwort) = await MeldungService.EintragenAsync(_db, _einst, u, dto);
        return e.Status == 200 && antwort != null ? Ok(antwort) : Fehler(e);
    }

    [Authorize(Roles = Rollen.MeldungenSuche)]
    [HttpGet("heute")]
    public async Task<IActionResult> Heute()
    {
        var u = await NutzerAsync();
        if (u == null) return Unauthorized();
        if (await AusAsync(u) is IActionResult aus) return aus;
        var d = await MeldungService.HeuteAsync(_db, _einst, u);
        await _lese.AufzeichnenAsync(User, new LeseZugriff(LeseAnsichten.MeldungenHeute, "Heute eingetragene Meldungen",
            Gruppe: LeseAnsichten.Liste(MeldungService.Klassen(d.Meldungen))));
        return Ok(d);
    }

    [Authorize(Roles = Rollen.MeldungenEintragen)]
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Zuruecknehmen(int id)
    {
        var u = await NutzerAsync();
        if (u == null) return Unauthorized();
        return Antwort(await MeldungService.ZuruecknehmenAsync(_db, _einst, u, id));
    }

    [Authorize(Roles = Rollen.Leitung)]
    [HttpGet("klasse/{klasse}")]
    public async Task<IActionResult> Klasse(string klasse, [FromQuery] DateOnly? von, [FromQuery] DateOnly? bis)
    {
        var u = await NutzerAsync();
        if (u == null) return Unauthorized();
        var (v, b) = await FehlzeitenService.ZeitraumAsync(_db, von, bis);
        var (uj, sperre) = await SchuljahrRechte.LesenZeitraumAsync(_db, u, v, b);   // P5a (216, 219)
        if (sperre != null) return Fehler(sperre);
        if (!uj.IstAdmin && !(uj.IstKlassenleitungOderKoordination && KlassenbuchService.ZustaendigFuer(uj.Zustaendig, new[] { klasse })))
            return StatusCode(403, new { fehler = SchuljahrRechte.AnderesJahrText(u, new[] { klasse })
                ?? "Diese Liste sehen nur die Klassenleitung bzw. Stufenkoordination und die Verwaltung." });
        var d = await MeldungService.KlasseAsync(_db, klasse, v, b);
        await _lese.AufzeichnenAsync(User, new LeseZugriff(LeseAnsichten.MeldungenKlasse, LeseAnsichten.GruppenGegenstand(klasse),
            Gruppe: LeseAnsichten.Liste(new[] { klasse })));
        return Ok(d);
    }

    [Authorize(Roles = Rollen.Leitung)]
    [HttpPost("{id:int}/gesehen")]
    public async Task<IActionResult> Gesehen(int id)
    {
        var u = await NutzerAsync();
        if (u == null) return Unauthorized();
        return Antwort(await MeldungService.GesehenAsync(_db, u, id));
    }

    [Authorize(Roles = Rollen.MeldungenEintragen)]
    [HttpPost("{id:int}/entschuldigen")]
    public async Task<IActionResult> Entschuldigen(int id)
    {
        var u = await NutzerAsync();
        if (u == null) return Unauthorized();
        return Antwort(await MeldungService.UebernehmenAsync(_db, _einst, u, id));
    }

    // -----------------------------------------------------------------
    //  P7b-2: volljährige Schüler melden sich selbst krank
    // -----------------------------------------------------------------

    [Authorize(Roles = Rollen.Schueler)]
    [HttpGet("ich")]
    public async Task<IActionResult> Ich()
    {
        if (Rollen.BenutzerId(User) is not int kontoId) return Unauthorized();
        var (s, w, fehler) = await ElternService.SelbstAsync(_db, _einst, kontoId);
        if (fehler != null) return Fehler(fehler);
        return Ok(await MeldungService.AppListeAsync(_db, w!, s!, User.Identity?.Name ?? "", MeldungQuelle.Schueler, false));
    }

    [Authorize(Roles = Rollen.Schueler)]
    [HttpPost("ich")]
    public async Task<IActionResult> IchMelden([FromBody] MeldungAppNeuDto? dto)
    {
        if (Rollen.BenutzerId(User) is not int kontoId) return Unauthorized();
        var (s, w, fehler) = await ElternService.SelbstAsync(_db, _einst, kontoId);
        if (fehler != null) return Fehler(fehler);
        var (e, antwort) = await MeldungService.EintragenAppAsync(_db, _einst, w!, User.Identity?.Name ?? "",
            MeldungQuelle.Schueler, s!, dto, false);
        return e.Status == 200 && antwort != null ? Ok(antwort) : Fehler(e);
    }

    [Authorize(Roles = Rollen.Schueler)]
    [HttpDelete("ich/{id:int}")]
    public async Task<IActionResult> IchZuruecknehmen(int id)
    {
        if (Rollen.BenutzerId(User) is not int kontoId) return Unauthorized();
        var (s, _, fehler) = await ElternService.SelbstAsync(_db, _einst, kontoId);
        if (fehler != null) return Fehler(fehler);
        return Antwort(await MeldungService.ZuruecknehmenAppAsync(_db, _einst, User.Identity?.Name ?? "", MeldungQuelle.Schueler,
            s!.Id, id));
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
}
