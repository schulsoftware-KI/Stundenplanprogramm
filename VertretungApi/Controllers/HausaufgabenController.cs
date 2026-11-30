using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VertretungApi.Data;
using VertretungApi.Helpers;
using VertretungApi.Model;
using VertretungApi.Services;

namespace VertretungApi.Controllers;

/// <summary>
/// Hausaufgaben für Schüler (Phase 3.3, „Was ist auf?"):
///   GET api/hausaufgaben/ich     eigene Hausaufgaben nach Fälligkeit (Schülerkonto)
/// Die Zuordnung kommt aus dem Konto, nie aus der Adresse. Ausgeblendete Unterrichte fehlen.
/// Abhaken („erledigt") speichert nur die App auf dem eigenen Gerät (Entscheidung 26).
/// P7b-1 (361): nur, wenn „Hausaufgaben für Schüler“ (Sek I bzw. Sek II) an ist – sonst 403 mit Text; das Thema der Stunde
/// nur mit „Themen für Schüler“. Themen der eigenen Stunden: ThemenController (api/themen/ich).
/// </summary>
[ApiController]
[Route("api/hausaufgaben")]
[Authorize(Roles = Rollen.Schueler)]
public class HausaufgabenController : ControllerBase
{
    public const string AusText = "Hausaufgaben sind in der App ausgeschaltet.";

    private readonly AppDbContext _db;
    private readonly Schuleinstellungen _einst;

    public HausaufgabenController(AppDbContext db, Schuleinstellungen einst)
    {
        _db = db;
        _einst = einst;
    }

    [HttpGet("ich")]
    public async Task<IActionResult> Ich()
    {
        var s = await EigenerSchuelerAsync(_db, User);
        if (s == null) return NotFound(new { fehler = "Diesem Konto ist kein Schüler zugeordnet." });
        var sicht = await _einst.SchuelerAsync(_db);
        bool sekII = FehlzeitenService.IstOberstufe(s.Stufe);
        if (!sicht.Hausaufgaben(sekII)) return StatusCode(StatusCodes.Status403Forbidden, new { fehler = AusText });
        return Ok(await UnterrichtInhaltService.HausaufgabenAsync(_db, s, sicht.Themen(sekII)));
    }

    /// <summary>Schüler des angemeldeten Schülerkontos (aus dem Konto, nie aus der Adresse) – null, wenn keiner.</summary>
    internal static async Task<Schueler?> EigenerSchuelerAsync(AppDbContext db, System.Security.Claims.ClaimsPrincipal user)
    {
        var id = Rollen.BenutzerId(user);
        var konto = id == null ? null : await db.Benutzer.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id.Value);
        return konto?.SchuelerId is int sid ? await db.Schueler.AsNoTracking().FirstOrDefaultAsync(x => x.Id == sid) : null;
    }
}

/// <summary>
/// P7b-1 (361): Themen der eigenen Stunden (Schülerkonto):
///   GET api/themen/ich     letzte vier Wochen, neueste zuerst – nur mit „Themen für Schüler“ (Sek I bzw. Sek II), sonst 403
///                          mit Text. Eltern: api/eltern/kind/{id}/themen.
/// </summary>
[ApiController]
[Route("api/themen")]
[Authorize(Roles = Rollen.Schueler)]
public class ThemenController : ControllerBase
{
    public const string AusText = "Themen sind in der App ausgeschaltet.";

    private readonly AppDbContext _db;
    private readonly Schuleinstellungen _einst;

    public ThemenController(AppDbContext db, Schuleinstellungen einst)
    {
        _db = db;
        _einst = einst;
    }

    [HttpGet("ich")]
    public async Task<IActionResult> Ich()
    {
        var s = await HausaufgabenController.EigenerSchuelerAsync(_db, User);
        if (s == null) return NotFound(new { fehler = "Diesem Konto ist kein Schüler zugeordnet." });
        var sicht = await _einst.SchuelerAsync(_db);
        if (!sicht.Themen(FehlzeitenService.IstOberstufe(s.Stufe)))
            return StatusCode(StatusCodes.Status403Forbidden, new { fehler = AusText });
        return Ok(await UnterrichtInhaltService.ThemenSchuelerAsync(_db, s));
    }
}
