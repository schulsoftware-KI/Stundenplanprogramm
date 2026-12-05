using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VertretungApi.Data;
using VertretungApi.Dtos;
using VertretungApi.Helpers;
using VertretungApi.Model;
using VertretungApi.Services;

namespace VertretungApi.Controllers;

/// <summary>
/// Grundplan-Endpunkte (Phase 2, Schritt 1):
///   POST api/grundplan/push      – Desktop lädt Grundplan-Version + Kalender hoch (X-Api-Key).
///   GET  api/grundplan/versionen – vorhandene Versionen (Kontrolle).
///   GET  api/grundplan/kalender  – Schuljahreskalender samt freien Zeiten.
///   GET  api/grundplan/slots     – Slots einer Version, filterbar (Kontrolle; Wochen-Endpunkte folgen in Schritt 2).
///   GET  api/grundplan/veroeffentlicht?schuljahr= – P3: Plan-Spalten und „gilt ab“ der Versionen (X-Api-Key, Desktop).
///
/// Versionierung: (Schuljahr, GueltigAb) ist eindeutig. Gleicher Schlüssel = Version wird ersetzt,
/// anderes GueltigAb = neue Version. Der Kalender wird je Schuljahr ersetzt.
/// Die GET-Abfragen folgen der Richtlinie PlanLesen (Phase 2, Schritt 4: nur Personal,
/// mit "Woche:OhneLogin": true für alle).
/// </summary>
[ApiController]
[Route("api/grundplan")]
public class GrundplanController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IConfiguration _cfg;

    public GrundplanController(AppDbContext db, IConfiguration cfg)
    {
        _db = db;
        _cfg = cfg;
    }

    [DesktopSchnittstelle]   // P6a (229)
    [HttpPost("push")]
    public async Task<IActionResult> Push([FromBody] GrundplanPushDto dto)
    {
        if (!ApiSchluessel.Gueltig(Request, _cfg))      // Phase 5.1: Vergleich in konstanter Zeit
            return Unauthorized(ApiSchluessel.Fehlertext);

        if (string.IsNullOrWhiteSpace(dto.Schuljahr)) return BadRequest("Schuljahr fehlt.");
        if (dto.GueltigAb == default) return BadRequest("GueltigAb fehlt.");
        if (dto.Slots == null || dto.Slots.Count == 0) return BadRequest("Keine Slots übermittelt.");
        // P5a (242): Grundpläne (und Kalender) eines abgeschlossenen Schuljahres nimmt die API nicht mehr an.
        if (await SchuljahrRechte.DesktopSperreAsync(_db, new[] { dto.Schuljahr }) is string gesperrt)
            return Conflict(new { fehler = gesperrt });

        await using var tx = await _db.Database.BeginTransactionAsync();

        // --- Version: gleiche (Schuljahr, GueltigAb) ersetzen, sonst neu ---
        var vorhanden = await _db.GrundplanVersionen
            .FirstOrDefaultAsync(v => v.Schuljahr == dto.Schuljahr && v.GueltigAb == dto.GueltigAb);
        bool ersetzt = vorhanden != null;
        if (vorhanden != null)
        {
            _db.GrundplanVersionen.Remove(vorhanden);      // Slots fallen per Cascade mit
            await _db.SaveChangesAsync();
        }

        var version = new GrundplanVersion
        {
            Schuljahr = dto.Schuljahr,
            GueltigAb = dto.GueltigAb,
            Bezeichnung = dto.Bezeichnung ?? "",
            Erstellt = DateTimeOffset.UtcNow
        };
        foreach (var s in dto.Slots)
        {
            version.Slots.Add(new GrundplanSlot
            {
                WTag = s.WTag ?? "",
                WTagIndex = s.WTagIndex,
                Stunde = s.Stunde,
                UNr = s.UNr,
                Lehrer = s.Lehrer ?? "",
                Fach = s.Fach ?? "",
                Fachraum = s.Fachraum,
                Stammraum = s.Stammraum,
                Raum = string.IsNullOrWhiteSpace(s.Raum) ? null : s.Raum.Trim(),
                LerngruppeTyp = string.IsNullOrWhiteSpace(s.LerngruppeTyp) ? "Klasse" : s.LerngruppeTyp,
                LerngruppeKey = s.LerngruppeKey ?? "",
                Klasse = s.Klasse ?? "",
                Schuelergruppe = s.Schuelergruppe,
                Art = string.IsNullOrWhiteSpace(s.Art) ? "Unterricht" : s.Art
            });
        }
        _db.GrundplanVersionen.Add(version);

        // --- Kalender: je Schuljahr ersetzen ---
        bool kalenderErsetzt = false;
        if (dto.Kalender != null)
        {
            var altKal = await _db.Kalender.FirstOrDefaultAsync(k => k.Schuljahr == dto.Schuljahr);
            if (altKal != null)
            {
                _db.Kalender.Remove(altKal);               // freie Zeiten per Cascade
                await _db.SaveChangesAsync();
                kalenderErsetzt = true;
            }

            var kal = new KalenderDb
            {
                Schuljahr = dto.Schuljahr,
                Start = dto.Kalender.Start,
                Ende = dto.Kalender.Ende,
                RasterTage = string.Join(",", dto.Kalender.RasterTage ?? new()),
                Aktualisiert = DateTimeOffset.UtcNow
            };
            foreach (var f in dto.Kalender.FreieZeiten ?? new())
            {
                kal.FreieZeiten.Add(new FreieZeitDb
                {
                    Typ = f.Typ ?? "",
                    Von = f.Von,
                    Bis = f.Bis,
                    Bezeichnung = f.Bezeichnung ?? "",
                    Klassen = f.Klassen ?? ""
                });
            }
            _db.Kalender.Add(kal);
        }

        await _db.SaveChangesAsync();
        await tx.CommitAsync();

        return Ok(new
        {
            version.Id,
            version.Schuljahr,
            version.GueltigAb,
            version.Bezeichnung,
            Slots = version.Slots.Count,
            VersionErsetzt = ersetzt,
            KalenderUebertragen = dto.Kalender != null,
            KalenderErsetzt = kalenderErsetzt
        });
    }

    /// <summary>
    /// P3 (Kleinigkeit c, Entscheidung 199): veröffentlichte Grundplan-Versionen eines Schuljahres (Plan-Spalte und
    /// „gilt ab“) für den Desktop – mit dem X-Api-Key, ohne Personendaten. Der Vertretungseditor warnt damit, wenn der
    /// gewählte Plan nicht zum veröffentlichten Grundplan passt.
    /// </summary>
    [DesktopSchnittstelle]   // P6a (229)
    [HttpGet("veroeffentlicht")]
    public async Task<IActionResult> Veroeffentlicht([FromQuery] string? schuljahr)
    {
        if (!ApiSchluessel.Gueltig(Request, _cfg))
            return Unauthorized(ApiSchluessel.Fehlertext);
        if (string.IsNullOrWhiteSpace(schuljahr)) return BadRequest("Schuljahr fehlt.");
        string sj = schuljahr.Trim();
        var liste = await _db.GrundplanVersionen.AsNoTracking()
            .Where(v => v.Schuljahr == sj)
            .OrderBy(v => v.GueltigAb).ThenBy(v => v.Id)
            .Select(v => new { bezeichnung = v.Bezeichnung, gueltigAb = v.GueltigAb })
            .ToListAsync();
        return Ok(new { schuljahr = sj, versionen = liste });
    }

    [Authorize(Policy = Rollen.PlanLesen)]
    [HttpGet("versionen")]
    public async Task<IActionResult> Versionen([FromQuery] string? schuljahr)
    {
        var q = _db.GrundplanVersionen.AsQueryable();
        if (!string.IsNullOrWhiteSpace(schuljahr)) q = q.Where(v => v.Schuljahr == schuljahr);

        var liste = await q
            .OrderByDescending(v => v.GueltigAb).ThenByDescending(v => v.Id)
            .Select(v => new { v.Id, v.Schuljahr, v.GueltigAb, v.Bezeichnung, Slots = v.Slots.Count })
            .ToListAsync();
        return Ok(liste);
    }

    [Authorize(Policy = Rollen.PlanLesen)]
    [HttpGet("kalender")]
    public async Task<IActionResult> KalenderAbfrage([FromQuery] string? schuljahr)
    {
        var q = _db.Kalender.Include(k => k.FreieZeiten).AsQueryable();
        var kal = string.IsNullOrWhiteSpace(schuljahr)
            ? await q.OrderByDescending(k => k.Id).FirstOrDefaultAsync()
            : await q.FirstOrDefaultAsync(k => k.Schuljahr == schuljahr);
        if (kal == null) return NotFound();

        return Ok(new
        {
            kal.Schuljahr,
            kal.Start,
            kal.Ende,
            RasterTage = kal.RasterTage.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            FreieZeiten = kal.FreieZeiten.OrderBy(f => f.Von).Select(f => new
            {
                f.Typ, f.Von, f.Bis, f.Bezeichnung,
                Klassen = f.Klassen.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            })
        });
    }

    /// <summary>Kontrollabfrage: Slots einer Version (Standard: neueste), optional nach Lehrer/Lerngruppe/Tag gefiltert.</summary>
    [Authorize(Policy = Rollen.PlanLesen)]
    [HttpGet("slots")]
    public async Task<IActionResult> Slots(
        [FromQuery] int? versionId, [FromQuery] string? lehrer,
        [FromQuery] string? gruppe, [FromQuery] int? wtag, [FromQuery] int limit = 500)
    {
        int vid = versionId ?? await _db.GrundplanVersionen
            .OrderByDescending(v => v.GueltigAb).ThenByDescending(v => v.Id)
            .Select(v => v.Id).FirstOrDefaultAsync();
        if (vid == 0) return NotFound("Keine Grundplan-Version vorhanden.");

        var q = _db.GrundplanSlots.Where(s => s.VersionId == vid);
        if (!string.IsNullOrWhiteSpace(lehrer)) q = q.Where(s => s.Lehrer == lehrer);
        if (!string.IsNullOrWhiteSpace(gruppe)) q = q.Where(s => s.LerngruppeKey == gruppe || s.Klasse == gruppe);
        if (wtag.HasValue) q = q.Where(s => s.WTagIndex == wtag.Value);

        var liste = await q
            .OrderBy(s => s.WTagIndex).ThenBy(s => s.Stunde).ThenBy(s => s.UNr)
            .Take(Math.Clamp(limit, 1, 5000))
            .Select(s => new
            {
                s.WTag, s.Stunde, s.UNr, s.Lehrer, s.Fach, s.Fachraum, s.Stammraum, s.Raum,
                s.LerngruppeTyp, s.LerngruppeKey, s.Klasse, s.Art
            })
            .ToListAsync();
        return Ok(liste);
    }
}
