using System.Net;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using VertretungApi.Data;
using VertretungApi.Helpers;
using VertretungApi.Services;

// ---------------------------------------------------------------------------
//  Phase 5.1: Befehl statt Serverstart.
//    admin-anlegen [benutzername] – Admin-Konto anlegen bzw. Passwort zurücksetzen
//    (Services/Notfallzugang.cs). Alle übrigen Argumente gehen wie gewohnt an ASP.NET Core.
// ---------------------------------------------------------------------------
string? befehl = null, befehlWert = null;
var hostArgs = args;
if (args.Length > 0 && args[0].Equals(Notfallzugang.Befehl, StringComparison.OrdinalIgnoreCase))
{
    befehl = Notfallzugang.Befehl;
    befehlWert = args.Length > 1 && !args[1].StartsWith('-') ? args[1] : null;
    hostArgs = args.Skip(befehlWert == null ? 1 : 2).ToArray();
}

var builder = WebApplication.CreateBuilder(hostArgs);
bool produktiv = Betrieb.Produktiv(builder.Environment);

// PB-1a (Entscheidung 312): Einstellungsdatei außerhalb des Programmordners (Umgebungsvariable VERTRETUNG_EINSTELLUNGEN,
// Linux: /etc/vertretung/appsettings.Production.json) – zusätzlich nach den appsettings-Dateien, vor Umgebungsvariablen.
// Fehlt sie bzw. ist sie kein gültiges JSON, startet die API nicht (auch nicht admin-anlegen: ohne sie fehlt die Datenbank).
var einstellungsdatei = Betrieb.EinstellungsdateiEinbinden(builder.Configuration, out var dateiFehler);
if (dateiFehler != null)
{
    Betrieb.FehlerAusgeben(new[] { dateiFehler }, produktiv);
    return Betrieb.RueckgabeKonfiguration;   // EB-1a-N (398): 78 – systemd startet nicht neu
}

// PB-1a (Entscheidung 310): Zeitzone des Programms – vor allem anderen, auch für admin-anlegen. Ein unbekannter Name ist
// ein Fehler der Startprüfung (unten); beim Befehl admin-anlegen bleibt dann der Standard Europe/Berlin.
if (Ortszeit.Lesen(builder.Configuration, out var zonenName, out _) is TimeZoneInfo zone)
    Ortszeit.Setzen(zone, zonenName);

// Phase 5.1: Echtbetrieb = jede Umgebung außer Development. Ungeeignete Einstellungen
// (Schlüssel aus dem Repo, Woche:OhneLogin, Standardpasswort der Datenbank …) beenden
// den Start mit einer Meldung, statt unsicher zu laufen. Der Befehl admin-anlegen braucht
// nur die Datenbank und wird deshalb nicht geprüft.
var pruefung = Betrieb.Pruefen(builder.Configuration, produktiv);
if (befehl == null && pruefung.Fehler.Count > 0)
{
    Betrieb.FehlerAusgeben(pruefung.Fehler, produktiv, builder.Configuration);   // PB-E Befund 9: Betriebsart im Text
    return Betrieb.RueckgabeKonfiguration;   // EB-1a-N (398): 78 – ein Neustart ändert an den Einstellungen nichts
}

// PB-1a (Entscheidung 299): Betriebsart „Probebetrieb“ (nur im Echtbetrieb wirksam) – Pseudodaten statt echter Daten.
Betrieb.ProbebetriebFestlegen(builder.Configuration, produktiv);
// LT (437, 440): Kennzeichen „lokaler Test“ (Testserver-Paket für Windows) – nur zusammen mit dem Probebetrieb wirksam.
Betrieb.LokalerTestFestlegen(builder.Configuration, produktiv);
// EB-1a (372): Einstellungsdatei (daneben „zweig“, „adresse“) und Hinweise der Startprüfung für die Seite „Betrieb“ der App.
Betrieb.StartMerken(einstellungsdatei, pruefung.Hinweise);

// P4a (Entscheidung 221): Testdatum „Entwicklung:Heute“ – nur in der Entwicklung (Helpers/Testdatum.cs).
if (!produktiv)
    Testdatum.Setzen(Testdatum.Lesen(builder.Configuration, out _));

// PB-1a (Entscheidung 318): ungültige Eingaben (fehlende Pflichtfelder, unlesbares JSON) → 400 mit deutschem Text in
// „fehler“ und den Feldnamen – ohne die eingegebenen Werte; Warnung im Log (Helpers/UngueltigeEingabe.cs).
builder.Services.AddControllers()
    .ConfigureApiBehaviorOptions(o => o.InvalidModelStateResponseFactory = UngueltigeEingabe.Antwort);
builder.Services.AddOpenApi();   // OpenAPI-Dokument unter /openapi/v1.json (nur Entwicklung)

// P6a (Entscheidung 231): Kestrel ohne „Server“-Kopf; HSTS 365 Tage mit includeSubDomains, ohne preload.
builder.WebHost.ConfigureKestrel(o => o.AddServerHeader = false);
builder.Services.AddHsts(o =>
{
    o.MaxAge = TimeSpan.FromDays(365);
    o.IncludeSubDomains = true;
    o.Preload = false;
});

// P6a (Entscheidungen 229, 230): Schuladressen/Adressbeschränkung und Anfragebegrenzung aus der Einstellungsdatei
// (Abschnitte „Zugriff“ und „Begrenzung“; geprüft von der Startprüfung, wirksam nach einem Neustart).
var zugriff = new Zugriffsschutz(builder.Configuration);
var begrenzung = BegrenzungsWerte.Lesen(builder.Configuration);
builder.Services.AddSingleton(zugriff);
builder.Services.AddBegrenzung(begrenzung);
builder.Services.AddScoped<Anmeldedienst>();   // Token + Antwort der Anmeldung (Auth, zweiter Faktor)

// ---------------------------------------------------------------------------
//  EF Core mit umschaltbarem Provider (SQLite dev / PostgreSQL prod).
//  Gesteuert über Konfiguration:
//    "Database:Provider"            = "Sqlite" | "Postgres"
//    ConnectionStrings:<Provider>   = Verbindungszeichenfolge
// ---------------------------------------------------------------------------
var provider = builder.Configuration["Database:Provider"] ?? "Sqlite";
var conn = builder.Configuration.GetConnectionString(provider);

builder.Services.AddDbContext<AppDbContext>(opt =>
{
    if (provider.Equals("Postgres", StringComparison.OrdinalIgnoreCase))
        opt.UseNpgsql(conn ?? throw new InvalidOperationException(
            "ConnectionStrings:Postgres fehlt."));
    else
        opt.UseSqlite(conn ?? "Data Source=vertretung.db");
});

// CORS: Die PWA kommt vom selben Server und braucht kein CORS (auch der Desktop nicht – er
// ist kein Browser). In der Entwicklung offen wie bisher; im Echtbetrieb nur für die unter
// "Cors:Herkuenfte" eingetragenen Adressen (Standard: keine).
var corsHerkuenfte = builder.Configuration.GetSection("Cors:Herkuenfte").Get<string[]>() ?? Array.Empty<string>();
bool corsAktiv = !produktiv || corsHerkuenfte.Length > 0;
if (corsAktiv)
    builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
    {
        if (produktiv) p.WithOrigins(corsHerkuenfte).AllowAnyHeader().AllowAnyMethod();
        else p.AllowAnyHeader().AllowAnyMethod().AllowAnyOrigin();
    }));

// Phase 5.1: hinter einem Reverse Proxy (nginx, IIS, Caddy …) die echte Absenderadresse und
// das Schema (https) aus X-Forwarded-For/-Proto übernehmen – nur von bekannten Proxys.
// Ohne das sähe die Login-Bremse alle Anfragen mit der Adresse des Proxys.
bool proxyAktiv = builder.Configuration.GetValue("Proxy:Aktiv", false);
if (proxyAktiv)
    builder.Services.Configure<ForwardedHeadersOptions>(o =>
    {
        o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        foreach (var ip in Betrieb.BekannteProxys(builder.Configuration, out _))
        {
            o.KnownProxies.Add(ip);
            if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                o.KnownProxies.Add(ip.MapToIPv6());   // Kestrel meldet IPv4 teils als ::ffff:a.b.c.d
        }
    });

// JWT-Authentifizierung (Phase 1C). Im Echtbetrieb ist Jwt:Key durch die Startprüfung gesetzt.
var jwtKey = builder.Configuration["Jwt:Key"] ?? "dev-geheimschluessel-bitte-aendern-min-32-zeichen!";
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],
            ValidateAudience = true,
            ValidAudience = builder.Configuration["Jwt:Audience"],
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
            ValidateLifetime = true
        };

        // Phase 2, Schritt 4: Token nur gültig, solange das Konto existiert und sein
        // Sicherheitsstempel noch derselbe ist („auf allen Geräten abmelden" ändert ihn).
        // Schritt 5: außerdem nicht gesperrt; „muss Passwort ändern" wird als Claim
        // mitgegeben (Sperre siehe Middleware unten).
        o.Events = new JwtBearerEvents
        {
            OnTokenValidated = async ctx =>
            {
                var principal = ctx.Principal;
                var id = principal == null ? null : Rollen.BenutzerId(principal);
                var stempel = principal?.FindFirst(Rollen.StempelClaim)?.Value;
                if (id == null || string.IsNullOrEmpty(stempel))
                {
                    ctx.Fail("Anmeldung ungültig.");
                    return;
                }
                var db = ctx.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                var aktuell = await db.Benutzer.AsNoTracking()
                    .Where(b => b.Id == id.Value)
                    .Select(b => new
                    {
                        b.SicherheitsStempel, b.Gesperrt, b.MussPasswortAendern, b.Rolle,
                        FaktorAktiv = b.ZweiterFaktorSeit != null && b.ZweiterFaktorGeheimnis != null,
                        KeineCodes = b.ZweiterFaktorCodes == null || b.ZweiterFaktorCodes == ""
                    })
                    .FirstOrDefaultAsync();
                if (aktuell == null || aktuell.SicherheitsStempel != stempel || aktuell.Gesperrt)
                {
                    ctx.Fail("Anmeldung wurde beendet.");
                    return;
                }
                if (principal!.Identity is not ClaimsIdentity ident) return;
                if (aktuell.MussPasswortAendern)
                {
                    ident.AddClaim(new Claim(Rollen.PasswortPflichtClaim, "1"));
                    return;
                }
                // P6a (226): erst Passwort, dann zweiter Faktor – Pflicht ohne Faktor bzw. keine Codes mehr: nur Einrichtung.
                if (!ZweiterFaktor.Moeglich(aktuell.Rolle) || (aktuell.FaktorAktiv && !aktuell.KeineCodes)) return;
                var pflichten = aktuell.FaktorAktiv ? FaktorPflichten.Keine
                    : await ctx.HttpContext.RequestServices.GetRequiredService<Schuleinstellungen>().FaktorPflichtAsync(db);
                var muss = ZweiterFaktor.MussEinrichten(aktuell.Rolle, aktuell.FaktorAktiv, aktuell.KeineCodes, pflichten, produktiv);
                if (muss != null) ident.AddClaim(new Claim(Rollen.FaktorPflichtClaim, muss));
            }
        };
    });

// Zugriff auf Pläne (Phase 2, Schritt 4): nur Personal. Mit "Woche:OhneLogin": true in
// appsettings.json sind Lehrer-/Klassen-/Kurspläne auch ohne Anmeldung abrufbar
// (Änderung erst nach Neustart der API; im Echtbetrieb verweigert die Startprüfung das).
bool planOhneLogin = builder.Configuration.GetValue<bool>("Woche:OhneLogin");
builder.Services.AddAuthorization(o =>
{
    o.AddPolicy(Rollen.PlanLesen, p => p.RequireAssertion(ctx =>
        planOhneLogin || Rollen.IstPersonal(ctx.User)));
});

builder.Services.AddSingleton<LoginBremse>();

// P3 (E-1): Schuleinstellungen aus der Datenbank (mit Zwischenspeicher, wirken ohne Neustart) und das tägliche
// Aufräumen nach Fristen (3 Uhr). Der Lauf beim Start steht in DatenbankStart.
builder.Services.AddSingleton<Schuleinstellungen>();
builder.Services.AddSingleton<Leseprotokoll>();   // P6b (232, 233): Leseprotokoll (Schalter in den Einstellungen)
builder.Services.AddSingleton<RueckwegCodes>();   // P4b (210): Abholcodes für den Rückweg nach SchILD (nur im Speicher)
builder.Services.AddHostedService<Aufraeumdienst>();
// P5c-1 (262): Archive im Hintergrund (Archiv-Export, Jahresarchiv) – höchstens einer, Temp-Datei verschlüsselt, Reste beim Start weg
builder.Services.AddSingleton<ArchivAuftraege>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ArchivAuftraege>());
builder.Services.AddSingleton<Betriebsstatus>();   // EB-1a (372): Statusseite (Vermerke, Zertifikat, Speicher)

var app = builder.Build();

// Datenbank anlegen bzw. auf den Stand des Programms bringen, Protokolle aufräumen
// (Data/DatenbankStart.cs).
if (!DatenbankStart.Ausfuehren(app, produktiv))
    return 1;

// EB-1a (366, 395, 396): Passen Betriebsart und Datenbank zusammen? Probebetrieb mit echten Daten startet nicht (Rückweg nur
// ohne echte Daten); der Probebetrieb nimmt die Freigabe der echten Daten zurück; in der Entwicklung muss jede Tabelle für
// „Probedaten entfernen“ eingeordnet sein (Services/Umstellung.cs). Nicht beim Befehl admin-anlegen (Notfall).
// EB-1a-N (398): „PROBEBETRIEB VERWEIGERT“ endet mit 78 (kein Neustart durch systemd), ein Lesefehler mit 1.
if (befehl == null)
{
    int beimStart = await Umstellung.BeimStartAsync(app, produktiv);
    if (beimStart != 0)
        return beimStart;
}

if (befehl == Notfallzugang.Befehl)
    return await Notfallzugang.AusfuehrenAsync(app.Services, befehlWert);

bool httpsErzwingen = app.Configuration.GetValue("Betrieb:HttpsErzwingen", true);
app.Logger.LogInformation(
    "Betrieb: {Modus} · Datenbank {Provider} · Proxy {Proxy} · HTTPS erzwingen {Https}",
    produktiv ? $"{Betrieb.Art(produktiv)} ({app.Environment.EnvironmentName})" : "Entwicklung",
    provider, proxyAktiv ? "an" : "aus", produktiv && httpsErzwingen ? "an" : "aus");
// PB-1a (299 c, 310, 312): Betriebsart, Zeitzone und Einstellungsdatei sichtbar im Startlog
if (Betrieb.Probebetrieb)
    app.Logger.LogWarning("PROBEBETRIEB: Die API nimmt nur Pseudodaten an (SchILD-Import, Rückweg, Jahreswechsel-Import); " +
                          "sonst gelten alle Regeln des Echtbetriebs. Die App zeigt das Band " +
                          (Betrieb.LokalerTest ? "„Lokaler Test – nur Testdaten“." : "„Probebetrieb – nur Testdaten“."));   // LT-B2
if (Betrieb.LokalerTest)
    app.Logger.LogWarning("LOKALER TEST: nur auf diesem Rechner erreichbar, immer Probebetrieb (keine Umstellung auf den " +
                          "Echtbetrieb); der zweite Faktor für Admins richtet sich nach dem Schalter der Einstellungen (Standard aus).");

// LT (440): Nach dem Start die tatsächlich gebundenen Adressen prüfen – ist eine nicht nur auf diesem Rechner erreichbar (Kestrel,
// Umgebung), endet der lokale Test sofort mit 78. Die Startprüfung fängt die bekannten Wege schon vorher ab.
int lokalRueckgabe = 0;
if (Betrieb.LokalerTest)
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        var fremd = app.Urls.Where(u => !Betrieb.NurDieserRechner(u)).ToList();
        if (fremd.Count == 0) return;
        app.Logger.LogCritical("LOKALER TEST BEENDET: Die API ist auch unter {Adressen} erreichbar – im lokalen Test nur " +
                               "http://localhost bzw. 127.0.0.1.", string.Join(", ", fremd));
        lokalRueckgabe = Betrieb.RueckgabeKonfiguration;
        app.Lifetime.StopApplication();
    });
app.Logger.LogInformation("{Zeitzone}", Ortszeit.StartText());
if (einstellungsdatei != null)
    app.Logger.LogInformation("Einstellungsdatei: {Datei} ({Variable})", einstellungsdatei, Betrieb.EinstellungsdateiVariable);
foreach (var hinweis in pruefung.Hinweise)
    app.Logger.LogWarning("Einstellungen: {Hinweis}", hinweis);
app.Logger.LogInformation(
    "Zugriff: {Anzahl} Schuladresse(n){Liste} · Desktop nur aus dem Schulnetz {Desktop} · Admin nur aus dem Schulnetz {Admin} · " +
    "Begrenzung {Begrenzung}",
    zugriff.Schuladressen.Count, zugriff.HatSchuladressen ? " (" + string.Join(", ", zugriff.Schuladressen) + ")" : "",
    zugriff.DesktopNurSchule ? "an" : "aus", zugriff.AdminNurSchule ? "an" : "aus", begrenzung.Text());
if (Testdatum.Wert != null)
    app.Logger.LogWarning("TESTDATUM: Die API rechnet mit dem {Datum} als heute ({Schluessel}) – nur zum Testen. " +
                          "Zeitstempel der Protokolle bleiben echt.", Testdatum.Text, Testdatum.Schluessel);

// Phase 5.1: zuerst die Angaben des Proxys übernehmen (Absenderadresse, https).
if (proxyAktiv)
    app.UseForwardedHeaders();

// Phase 5.1: Kommt eine Anfrage mit X-Forwarded-For an, die nicht ausgewertet wurde, steht
// die API hinter einem Proxy, der nicht eingetragen ist – dann bremst die Login-Bremse alle
// gemeinsam. Einmal im Log melden (ohne Adressen). Anfragen von localhost (z. B. der
// Cloudflare-Testtunnel) sind ausgenommen; die Login-Bremse zählt sie ohnehin nicht.
int proxyWarnung = 0;
app.Use(async (ctx, next) =>
{
    if (proxyWarnung == 0
        && ctx.Request.Headers.ContainsKey("X-Forwarded-For")
        && ctx.Connection.RemoteIpAddress is IPAddress absender
        && !IPAddress.IsLoopback(absender.IsIPv4MappedToIPv6 ? absender.MapToIPv4() : absender)
        && Interlocked.Exchange(ref proxyWarnung, 1) == 0)
    {
        app.Logger.LogWarning(proxyAktiv
            ? "Anfrage über einen Proxy, der nicht in Proxy:BekannteProxys steht – seine Angaben werden ignoriert. Adresse des Proxys eintragen (README, Produktionsmodus)."
            : "Anfrage über einen Proxy, aber Proxy:Aktiv ist aus – alle Anfragen erscheinen mit der Adresse des Proxys. Proxy:Aktiv und Proxy:BekannteProxys setzen (README, Produktionsmodus).");
    }
    await next();
});

if (!produktiv)
    app.MapOpenApi();

// Phase 5.1: Im Echtbetrieb nur verschlüsselt. HSTS sagt dem Browser „künftig nur https“
// (nicht für localhost); die Umleitung greift, sobald ein https-Port bekannt ist (eigener
// Endpunkt in Kestrel bzw. X-Forwarded-Proto vom Proxy).
if (produktiv && httpsErzwingen)
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

if (corsAktiv)
    app.UseCors();

// Sicherheitsheader (Phase 2, Schritt 4). Die PWA lädt nur eigene Dateien (keine
// fremden Skripte/Schriften); API-Antworten mit Personendaten werden nicht im
// Browser-/Proxy-Cache abgelegt.
// P6a (Entscheidung 231): dazu Permissions-Policy (die App braucht keine Kamera, kein Mikrofon, keinen Standort …),
// Cross-Origin-Opener-/Resource-Policy und X-Permitted-Cross-Domain-Policies. Die CSP bleibt streng – auch der
// QR-Code des zweiten Faktors entsteht in der PWA selbst (SVG ohne Inline-Stile).
const string Berechtigungen =
    "accelerometer=(), camera=(), display-capture=(), geolocation=(), gyroscope=(), hid=(), " +
    "magnetometer=(), microphone=(), midi=(), payment=(), serial=(), usb=(), xr-spatial-tracking=()";
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["Referrer-Policy"] = "no-referrer";
    h["X-Frame-Options"] = "DENY";
    h["Content-Security-Policy"] =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; " +
        "connect-src 'self'; manifest-src 'self'; worker-src 'self'; object-src 'none'; " +
        "base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
    h["Permissions-Policy"] = Berechtigungen;
    h["Cross-Origin-Opener-Policy"] = "same-origin";
    h["Cross-Origin-Resource-Policy"] = "same-origin";
    h["X-Permitted-Cross-Domain-Policies"] = "none";
    if (ctx.Request.Path.StartsWithSegments("/api"))
        h["Cache-Control"] = "no-store";
    await next();
});

// P3 (E-1): Das Manifest der PWA erzeugt die API – Name der App = Kurzname der Schule (Einstellungen).
// Eine alte Datei wwwroot/manifest.webmanifest wird dadurch nicht mehr ausgeliefert.
app.Use(async (ctx, next) =>
{
    if ((HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method))
        && ctx.Request.Path.Equals("/manifest.webmanifest", StringComparison.OrdinalIgnoreCase))
    {
        SchulWerte? werte = null;
        try
        {
            werte = await ctx.RequestServices.GetRequiredService<Schuleinstellungen>()
                .LesenAsync(ctx.RequestServices.GetRequiredService<AppDbContext>(), ctx.RequestAborted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            app.Logger.LogWarning(ex, "Manifest: Einstellungen nicht lesbar – Standardname.");
        }
        ctx.Response.ContentType = "application/manifest+json; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-cache";
        if (HttpMethods.IsGet(ctx.Request.Method))
            await ctx.Response.WriteAsync(PwaManifest.Json(werte), ctx.RequestAborted);
        return;
    }
    await next();
});

// Statische PWA aus wwwroot ausliefern (index.html unter "/").
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseAuthentication();

// P6a (Entscheidung 230): Anfragebegrenzung nur für /api – nach der Anmeldung, damit je Konto gezählt wird.
app.UseRateLimiter();

// P6a (230): Anfragen ohne Anmeldung höchstens 64 KB (Standard) – nicht für die Desktop-Schnittstellen, deren
// Schlüssel [DesktopSchnittstelle] vor dem Lesen des Inhalts prüft.
long ohneAnmeldungMax = begrenzung.OhneAnmeldungMaxBytes;
app.Use(async (ctx, next) =>
{
    if (ohneAnmeldungMax > 0
        && ctx.Request.Path.StartsWithSegments("/api")
        && ctx.User.Identity?.IsAuthenticated != true
        && ctx.GetEndpoint()?.Metadata.GetMetadata<DesktopSchnittstelleAttribute>() == null)
    {
        if (ctx.Request.ContentLength > ohneAnmeldungMax)
        {
            ctx.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            await ctx.Response.WriteAsJsonAsync(new { fehler = "Die Anfrage ist zu groß." });
            return;
        }
        var groesse = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (groesse is { IsReadOnly: false }) groesse.MaxRequestBodySize = ohneAnmeldungMax;
    }
    await next();
});

// P6a (Entscheidung 229): Mit Zugriff:AdminNurSchule nützt ein Admin-Token außerhalb des Schulnetzes nichts.
if (zugriff.AdminNurSchule)
    app.Use(async (ctx, next) =>
    {
        if (ctx.Request.Path.StartsWithSegments("/api")
            && ctx.User.IsInRole(Rollen.Admin)
            && !zugriff.IstSchule(ctx.Connection.RemoteIpAddress))
        {
            ctx.RequestServices.GetRequiredService<BegrenzungsMelder>().Melden("Admin außerhalb des Schulnetzes", Begrenzung.Wer(ctx));
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            await ctx.Response.WriteAsJsonAsync(new { fehler = Zugriffsschutz.AdminText, adresseNichtErlaubt = true });
            return;
        }
        await next();
    });

// Phase 2, Schritt 5: Mit Startpasswort bzw. zurückgesetztem Passwort ist nur das
// Ändern des Passworts erlaubt (plus Anmelden/Abmelden). Alles andere: 403 mit Hinweis.
// P6a (226): danach – bei Pflicht ohne zweiten Faktor bzw. ohne Wiederherstellungscodes – nur dessen Einrichtung.
app.Use(async (ctx, next) =>
{
    if (ctx.User.HasClaim(Rollen.PasswortPflichtClaim, "1")
        && ctx.Request.Path.StartsWithSegments("/api")
        && !Rollen.ErlaubtBeiPasswortPflicht(ctx.Request.Path))
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        await ctx.Response.WriteAsJsonAsync(new
        {
            fehler = "Bitte zuerst ein eigenes Passwort festlegen.",
            passwortAendern = true
        });
        return;
    }
    if (ctx.User.FindFirst(Rollen.FaktorPflichtClaim) is Claim faktor
        && ctx.Request.Path.StartsWithSegments("/api")
        && !Rollen.ErlaubtBeiFaktorPflicht(ctx.Request.Path))
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        await ctx.Response.WriteAsJsonAsync(new
        {
            fehler = faktor.Value == ZweiterFaktor.Neu
                ? "Du hast deinen letzten Wiederherstellungscode benutzt. Bitte richte den zweiten Faktor neu ein."
                : "Für dein Konto ist ein zweiter Faktor vorgeschrieben. Bitte richte ihn zuerst ein.",
            faktorEinrichten = faktor.Value
        });
        return;
    }
    await next();
});

// P7a (Entscheidung 349): Das Sekretariat erreicht nur api/meldungen, api/auth und api/gesundheit (P7b: dazu api/eltern/schueler
// für Codes, nur mit Schalter) – auch Aufrufe, die nur
// „angemeldet“ verlangen ([Authorize] ohne Rolle: eigener Plan, Zeiträume, Vertretungen einer Lehrkraft), sind gesperrt.
// 403 ohne Text wie eine Ablehnung durch das Tor. Desktop-Schnittstellen prüfen ihren Schlüssel selbst (401) und bleiben,
// wie sie sind. Nach der Passwort- und Faktor-Pflicht: Diese gehen vor (die App zeigt dann die passende Seite).
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/api")
        && ctx.User.IsInRole(Rollen.Sekretariat)
        && !Rollen.ErlaubtFuerSekretariat(ctx.Request.Path)
        && ctx.GetEndpoint()?.Metadata.GetMetadata<DesktopSchnittstelleAttribute>() == null)
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    // P7b (155): Eltern erreichen nur api/eltern, api/auth und api/gesundheit – ebenso 403 ohne Text.
    if (ctx.Request.Path.StartsWithSegments("/api")
        && ctx.User.IsInRole(Rollen.Eltern)
        && !Rollen.ErlaubtFuerEltern(ctx.Request.Path)
        && ctx.GetEndpoint()?.Metadata.GetMetadata<DesktopSchnittstelleAttribute>() == null)
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    await next();
});

app.UseAuthorization();

// P6a (230): teure Abrufe (PDF, CSV, Archiv, SchILD-Import, Rückweg) – höchstens 2 gleichzeitig je Konto, 4 insgesamt.
// Nach UseAuthorization: Nur berechtigte Anfragen belegen einen Platz.
app.Use(async (ctx, next) =>
{
    if (ctx.GetEndpoint()?.Metadata.GetMetadata<TeurerAbrufAttribute>() == null)
    {
        await next();
        return;
    }
    var teuer = ctx.RequestServices.GetRequiredService<TeureAbrufe>();
    string wer = ctx.User.Identity?.IsAuthenticated == true && Rollen.BenutzerId(ctx.User) is int kontoId
        ? "konto|" + kontoId
        : "adresse|" + (ctx.Connection.RemoteIpAddress is IPAddress a ? Zugriffsschutz.Normal(a).ToString() : "?");
    using var platz = await teuer.BetretenAsync(wer, ctx.RequestAborted);
    if (platz == null)
    {
        await Begrenzung.AbweisenAsync(ctx, teuer.WartenSekunden, "Teure Abrufe", ctx.RequestAborted);
        return;
    }
    await next();
});

app.MapControllers();

// Phase 5.1: Lebenszeichen für Überwachung/Proxy – ohne Anmeldung, ohne Daten.
app.MapGet("/api/gesundheit", async (AppDbContext db) =>
{
    bool ok;
    try { ok = await db.Database.CanConnectAsync(); }
    catch { ok = false; }
    return ok
        ? Results.Ok(new { status = "ok" })
        : Results.Json(new { status = "Datenbank nicht erreichbar" }, statusCode: StatusCodes.Status503ServiceUnavailable);
}).AllowAnonymous();

app.Run();
return lokalRueckgabe;   // LT (440): 78, wenn der lokale Test an einer fremden Adresse lief; sonst 0
