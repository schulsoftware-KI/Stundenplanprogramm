using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VertretungApi.Data;
using VertretungApi.Dtos;
using VertretungApi.Helpers;
using VertretungApi.Services;

namespace VertretungApi.Controllers;

// =====================================================================
//  EB-1a (Entscheidungen 365–379, vereinfacht mit 389–396): Seite „Betrieb“ der App – nur Admin.
//
//    GET  api/betrieb/status                 – Statusseite und Checkliste der Umstellung (BtUebersichtDto)
//    POST api/betrieb/umstellung/punkt       – { punkt, haken, text, kennung }: Bestätigung setzen bzw. zurücknehmen (alles
//                                              leer); in jeder Betriebsart, protokolliert (Protokoll der Einstellungen)
//    POST api/betrieb/umstellung/freigeben   – { passwort, verantwortung }: echte Daten freigeben – nur im Echtbetrieb, nur nach
//                                              „Probedaten entfernen“; sind Punkte offen, nur mit verantwortung = true (sonst 409
//                                              mit „offen“ und „verantwortungNoetig“). Falsches Passwort → 400 (feld „passwort“),
//                                              zählt in der Login-Bremse (429).
//    POST api/betrieb/probedaten/zaehlen     – was „Probedaten entfernen“ löschen würde (in jeder Betriebsart; nur lesen)
//    POST api/betrieb/probedaten/entfernen   – { passwort, pruefsumme }: nur im Echtbetrieb ohne echte Daten und (EB-1a-N, 399)
//                                              vor der Freigabe; die API zählt neu (abweichend bzw. ohne Prüfsumme → 409 mit den
//                                              Zahlen) und leert in EINER Transaktion.
//  Logik und Texte: Services/Umstellung.cs (Checkliste, Freigabe, Probedaten), Services/Betriebsstatus.cs (Statusseite).
// =====================================================================

[ApiController]
[Route("api/betrieb")]
[Authorize(Roles = Rollen.Admin)]
public class BetriebController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly Schuleinstellungen _einst;
    private readonly Betriebsstatus _status;
    private readonly IConfiguration _cfg;
    private readonly IHostEnvironment _env;
    private readonly LoginBremse _bremse;
    private readonly ArchivAuftraege _auftraege;
    private readonly ILogger<BetriebController> _log;

    public BetriebController(AppDbContext db, Schuleinstellungen einst, Betriebsstatus status, IConfiguration cfg,
        IHostEnvironment env, LoginBremse bremse, ArchivAuftraege auftraege, ILogger<BetriebController> log)
    {
        _db = db;
        _einst = einst;
        _status = status;
        _cfg = cfg;
        _env = env;
        _bremse = bremse;
        _auftraege = auftraege;
        _log = log;
    }

    private bool Produktiv => Betrieb.Produktiv(_env);
    private string Ich => User.Identity?.Name ?? "";
    private int IchId => Rollen.BenutzerId(User) ?? 0;

    private async Task<BtUebersichtDto> UebersichtAsync()
    {
        var umstellung = await Umstellung.StandAsync(_db, _einst, _status, _cfg, Produktiv, Request.IsHttps, HttpContext.RequestAborted);
        var status = await _status.StatusAsync(Produktiv, umstellung.Freigabe.Freigegeben ? umstellung.Freigabe.Bestaetigt : null,
            HttpContext.RequestAborted);
        return new BtUebersichtDto(status, umstellung);
    }

    [HttpGet("status")]
    public async Task<IActionResult> Status() => Ok(await UebersichtAsync());

    [HttpPost("umstellung/punkt")]
    public async Task<IActionResult> Punkt([FromBody] BtPunktSetzenDto dto)
    {
        var e = await Umstellung.PunktSetzenAsync(_db, _einst, dto, Ich, HttpContext.RequestAborted);
        if (e.Status != 200) return StatusCode(e.Status, new { fehler = e.Fehler, feld = e.Feld });
        _log.LogInformation("Betrieb: Checkliste „{Punkt}“ – {Meldung} ({Akteur})", dto.Punkt, e.Meldung, Ich);
        return Ok(new BtAntwortDto(e.Meldung ?? "Gespeichert.", await UebersichtAsync()));
    }

    [HttpPost("umstellung/freigeben")]
    public async Task<IActionResult> Freigeben([FromBody] BtFreigebenDto dto)
    {
        if (!Betrieb.Echtbetrieb(Produktiv))
            return Conflict(new
            {
                fehler = Betrieb.LokalerTest
                    ? "Im lokalen Test gibt es keinen Echtbetrieb – echte Daten freigeben geht nur auf einem Server im Echtbetrieb."
                    : "Echte Daten freigeben geht nur im Echtbetrieb."
            });
        var u = await Umstellung.StandAsync(_db, _einst, _status, _cfg, Produktiv, Request.IsHttps, HttpContext.RequestAborted);
        if (u.Freigabe.Freigegeben)
            return Conflict(new { fehler = $"Die echten Daten sind schon freigegeben {u.Freigabe.Bestaetigt}." });
        if (!u.Freigabe.Moeglich)
            return Conflict(new { fehler = u.Freigabe.Grund ?? "Freigeben ist jetzt nicht möglich." });
        var offen = u.Punkte.Where(p => p.Ampel != "gruen").Select(p => p.Titel).ToList();
        if (offen.Count > 0 && !dto.Verantwortung)
            return Conflict(new
            {
                fehler = offen.Count == 1
                    ? "1 Punkt ist noch offen – zum Freigeben bestätigen, dass die Schule die Verantwortung dafür übernimmt."
                    : $"{offen.Count} Punkte sind noch offen – zum Freigeben bestätigen, dass die Schule die Verantwortung dafür übernimmt.",
                offen,
                verantwortungNoetig = true,
            });

        if (await PasswortFehlerAsync(dto.Passwort) is IActionResult nein) return nein;

        await Umstellung.FreigabeSchreibenAsync(_db, _einst, offen, Ich, HttpContext.RequestAborted);
        // EB-1a-N (B2): „1 Punkt“ bzw. „n Punkte“
        _log.LogWarning("ECHTE DATEN FREIGEGEBEN von {Akteur} – {Anzahl} der Checkliste offen: {Offen}", Ich,
            Umstellung.PunkteText(offen.Count), offen.Count == 0 ? "keine" : string.Join("; ", offen));
        return Ok(new BtAntwortDto(
            offen.Count == 0
                ? "Die echten Daten sind freigegeben – alle Punkte der Checkliste sind erledigt. Jetzt kann der Desktop importieren."
                : $"Die echten Daten sind freigegeben. Offen {(offen.Count == 1 ? "war" : "waren")} {Umstellung.PunkteText(offen.Count)} – " +
                  $"{(offen.Count == 1 ? "er steht" : "sie stehen")} im Protokoll der Einstellungen. Jetzt kann der Desktop importieren.",
            await UebersichtAsync()));
    }

    [HttpPost("probedaten/zaehlen")]
    public async Task<IActionResult> Zaehlen()
        => Ok(await Umstellung.ZaehlenAsync(_db, Produktiv, ct: HttpContext.RequestAborted));

    [TeurerAbruf]            // zählt und löscht viele Zeilen
    [HttpPost("probedaten/entfernen")]
    public async Task<IActionResult> Entfernen([FromBody] BtEntfernenDto dto)
    {
        var plan = Umstellung.Plan(_db);
        var (moeglich, grund) = await Umstellung.EntfernenMoeglichAsync(_db, Produktiv, plan, HttpContext.RequestAborted);
        if (!moeglich) return Conflict(new { fehler = grund });
        if (string.IsNullOrWhiteSpace(dto.Pruefsumme))
            return Conflict(await Umstellung.ZaehlenAsync(_db, Produktiv, ct: HttpContext.RequestAborted));

        if (await PasswortFehlerAsync(dto.Passwort) is IActionResult nein) return nein;

        // Der Server zählt neu – gilt die Rückfrage noch für dieselben Zahlen?
        var zahlen = await Umstellung.ZaehlenAsync(_db, Produktiv, neu: true, ct: HttpContext.RequestAborted);
        if (!string.Equals(dto.Pruefsumme.Trim(), zahlen.Pruefsumme, StringComparison.OrdinalIgnoreCase))
            return Conflict(zahlen);

        if (_auftraege.LoeschenPruefen("", sperren: true) is string belegt) return Conflict(new { fehler = belegt });
        try
        {
            var ich = await _db.Benutzer.FindAsync(IchId);
            if (ich == null) return Unauthorized();
            var (gesamt, text) = await Umstellung.EntfernenAsync(_db, _einst, plan, ich, HttpContext.RequestAborted);
            // EB-1a-N (B3): „1 Datensatz“ bzw. „n Datensätze“
            _log.LogWarning("Betrieb: Probedaten entfernt von {Akteur} – {Gesamt} ({Text}).", Ich, Umstellung.DatensaetzeText(gesamt), text);
            return Ok(new BtAntwortDto($"Probedaten entfernt: {Umstellung.DatensaetzeText(gesamt)} ({text}). Es bleiben die Admin-Konten " +
                                       "und die Einstellungen.", await UebersichtAsync()));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogError(ex, "Betrieb: „Probedaten entfernen“ ist fehlgeschlagen – die Transaktion wurde zurückgesetzt.");
            return StatusCode(500, new
            {
                fehler = "„Probedaten entfernen“ ist fehlgeschlagen – es wurde nichts entfernt (alles in einer Transaktion). " +
                         "Details stehen im Protokoll der API."
            });
        }
        finally
        {
            _auftraege.LoeschenBeenden();
        }
    }

    /// <summary>Passwort des angemeldeten Admins prüfen (Login-Bremse) – null = richtig.</summary>
    private async Task<IActionResult?> PasswortFehlerAsync(string? passwort)
    {
        var ich = await _db.Benutzer.FindAsync(IchId);
        if (ich == null) return Unauthorized();
        IPAddress? adresse = HttpContext.Connection.RemoteIpAddress;
        if (_bremse.Gesperrt(ich.Benutzername, adresse) is TimeSpan warten)
        {
            int sek = Math.Max(1, (int)Math.Ceiling(warten.TotalSeconds));
            Response.Headers.RetryAfter = sek.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                fehler = $"Zu viele Fehlversuche. Bitte in {sek} Sekunden erneut versuchen.",
                sekunden = sek
            });
        }
        if (string.IsNullOrEmpty(passwort) || !PasswortHasher.Verify(passwort, ich.PasswortHash))
        {
            _bremse.Fehlschlag(ich.Benutzername, adresse);
            _log.LogInformation("Betrieb: Passwort falsch ({Akteur}).", Ich);
            return BadRequest(new { fehler = "Das Passwort stimmt nicht.", feld = "passwort" });
        }
        _bremse.Erfolg(ich.Benutzername);
        return null;
    }
}
