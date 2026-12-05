using System.Data.Common;
using System.Net;
using System.Text;

namespace VertretungApi.Helpers;

// =====================================================================
//  Produktionsmodus (Phase 5.1).
//
//  Produktiv ist jede Umgebung außer "Development" (ASPNETCORE_ENVIRONMENT). Ohne Angabe
//  startet ASP.NET Core als "Production" – der sichere Standard. Visual Studio bzw.
//  `dotnet run` setzen über Properties/launchSettings.json "Development"; das Profil
//  "Produktionstest" startet lokal im Produktionsmodus.
//
//  Vor dem Start prüft Pruefen(), ob die Konfiguration für den Echtbetrieb taugt:
//    Fehler   -> der Server startet nicht (verständliche Meldung auf der Konsole),
//    Hinweise -> stehen beim Start im Log.
//  Schlüssel und Passwörter gehören nie ins (öffentliche) Repo, sondern in Umgebungs-
//  variablen (z. B. Jwt__Key, Api__PushKey, ConnectionStrings__Postgres) oder in die nicht
//  eingecheckte Datei appsettings.Production.json (Vorlage: appsettings.Production.Beispiel.json).
//
//  PB-1a:
//  - Entscheidung 299: Betriebsart „Probebetrieb“ – Schalter Betrieb:Probebetrieb, wirkt nur im Echtbetrieb. Dann
//    erwartet die API Pseudodaten (SchILD-Import, Status für den Desktop, Rückweg, Jahreswechsel-Import) statt echter
//    Daten; alle übrigen Regeln des Echtbetriebs bleiben (Startprüfung, Schlüssel, TOTP-Pflicht für Admins, Seeds,
//    Testkonten und Testdatum gesperrt). Die Frage „Pseudo oder echt?“ beantwortet nur PseudoErwartet().
//  - Entscheidung 310: Betrieb:Zeitzone (Helpers/Ortszeit.cs) – geprüft auch in der Entwicklung.
//  - Entscheidung 312: Ist die Umgebungsvariable VERTRETUNG_EINSTELLUNGEN gesetzt, liest die API diese JSON-Datei
//    zusätzlich – nach appsettings.json und appsettings.<Umgebung>.json, vor Umgebungsvariablen und Befehlszeile
//    (Linux: /etc/vertretung/appsettings.Production.json, bleibt bei jedem Update, wo sie ist).
//
//  EB-1a (372, 389 ff.): Echtbetrieb(), Einstellungsdatei und Hinweise der Startprüfung für die Seite „Betrieb“ der App;
//  Betrieb:Sicherungsordner = Ordner der Sicherungen mit den Vermerk-Dateien (Linux: /var/backups/vertretung).
//  EB-1a-N (398): Rückgabewert 78 (Konfigurationsfehler) beim Abbruch des Starts wegen der Einstellungen bzw. der Betriebsart –
//  systemd startet dann nicht neu (RestartPreventExitStatus=78 in vertretung.service); Datenbankfehler bleiben 1 (Neustart).
//
//  LT (Entscheidungen 437, 439–441): Kennzeichen „lokaler Test“ – Schalter Betrieb:LokalerTest, gesetzt nur vom Startskript des
//  Testserver-Pakets für Windows (Stundenplan-Testserver.zip). Die Startprüfung bricht ab, wenn es zusammen mit der Entwicklung,
//  ohne Probebetrieb (keine Umstellung auf den Echtbetrieb, F4), mit PostgreSQL oder mit einer Adresse außerhalb dieses Rechners
//  steht (urls, http_ports/https_ports, Kestrel:Endpoints) – ein Server kann es also nicht bekommen. Wirkung: Band und Seite
//  „Betrieb“ nennen den lokalen Test; der Schalter „Zweiter Faktor für Admins Pflicht“ gilt wie in der Entwicklung (Standard aus,
//  F2 → 439); Program.cs prüft nach dem Start zusätzlich die tatsächlich gebundenen Adressen.
// =====================================================================

public static class Betrieb
{
    // Werte aus dem Repo bzw. der Vorlage – im Echtbetrieb nie gültig.
    private static readonly string[] Platzhalter =
    {
        "change-me", "bitte-aendern", "bitte aendern", "dev-geheimschluessel", "hier-eigen", "hier eigen"
    };

    public const int MinJwtBytes = 32;
    public const int MinPushKey = 24;

    /// <summary>
    /// EB-1a-N (398): Rückgabe beim Abbruch des Starts wegen der Einstellungen (Einstellungsdatei, Startprüfung) bzw. der
    /// Betriebsart („PROBEBETRIEB VERWEIGERT“) – 78 = EX_CONFIG. Ein Neustart hilft da nicht; vertretung.service hat
    /// RestartPreventExitStatus=78. Fehler der Datenbank (z. B. beim Booten noch nicht bereit) enden weiter mit 1 und werden
    /// von systemd neu versucht.
    /// </summary>
    public const int RueckgabeKonfiguration = 78;

    public sealed record Ergebnis(List<string> Fehler, List<string> Hinweise);

    /// <summary>Echtbetrieb = jede Umgebung außer Development.</summary>
    public static bool Produktiv(IHostEnvironment env) => !env.IsDevelopment();

    // -----------------------------------------------------------------
    //  PB-1a (299): Betriebsart „Probebetrieb“
    // -----------------------------------------------------------------

    public const string ProbebetriebSchluessel = "Betrieb:Probebetrieb";

    /// <summary>Probebetrieb wirksam (nur im Echtbetrieb mit Betrieb:Probebetrieb = true; beim Start gesetzt).</summary>
    public static bool Probebetrieb { get; private set; }

    /// <summary>Beim Start (Program.cs): in der Entwicklung bleibt der Schalter wirkungslos (Hinweis der Startprüfung).</summary>
    public static void ProbebetriebFestlegen(IConfiguration cfg, bool produktiv)
        => Probebetrieb = produktiv && Zugriffsschutz.Schalter(cfg, ProbebetriebSchluessel, out _);

    /// <summary>
    /// Die eine Stelle für „Pseudo oder echt?“ (83, 299): Pseudodaten in der Entwicklung und im Probebetrieb, echte Daten
    /// nur im Echtbetrieb. Genutzt von SchILD-Import, SchILD-Status, Rückweg und den Import-Punkten im Jahresablauf.
    /// </summary>
    public static bool PseudoErwartet(bool produktiv) => !produktiv || Probebetrieb;

    /// <summary>Name der Betriebsart: „Entwicklung“, „Probebetrieb“ oder „Echtbetrieb“ (Startlog, Status für den Desktop).</summary>
    public static string Art(bool produktiv) => !produktiv ? "Entwicklung" : Probebetrieb ? "Probebetrieb" : "Echtbetrieb";

    /// <summary>EB-1a: Echtbetrieb im engeren Sinn – produktiv und nicht im Probebetrieb (hier gehören echte Daten hin).</summary>
    public static bool Echtbetrieb(bool produktiv) => produktiv && !Probebetrieb;

    // -----------------------------------------------------------------
    //  LT (437, 439–441): Kennzeichen „lokaler Test“ (Testserver-Paket für Windows)
    // -----------------------------------------------------------------

    public const string LokalerTestSchluessel = "Betrieb:LokalerTest";

    /// <summary>
    /// Lokaler Test wirksam: im Probebetrieb mit Betrieb:LokalerTest = true (beim Start gesetzt, nach
    /// <see cref="ProbebetriebFestlegen"/>). Ob die übrigen Bedingungen stimmen (SQLite, nur dieser Rechner), prüft
    /// <see cref="Pruefen"/> – mit Fehlern startet die API nicht (außer beim Befehl admin-anlegen, dort nur für Texte).
    /// </summary>
    public static bool LokalerTest { get; private set; }

    /// <summary>Beim Start (Program.cs), nach <see cref="ProbebetriebFestlegen"/>.</summary>
    public static void LokalerTestFestlegen(IConfiguration cfg, bool produktiv)
        => LokalerTest = produktiv && Probebetrieb && Zugriffsschutz.Schalter(cfg, LokalerTestSchluessel, out _);

    /// <summary>LT: Name der Betriebsart für Menschen (Statusseite) – „Probebetrieb – lokaler Test“ bzw. wie <see cref="Art"/>.
    /// Maschinen (Desktop, TS) lesen weiter <see cref="Art"/>.</summary>
    public static string ArtText(bool produktiv) => LokalerTest ? "Probebetrieb – lokaler Test" : Art(produktiv);

    /// <summary>
    /// LT: Ist die Adresse nur auf diesem Rechner erreichbar? Erlaubt sind „localhost“ und Adressen aus 127.0.0.0/8 bzw. ::1
    /// (http oder https, mit Port). Alles andere – auch „*“, „+“, 0.0.0.0, [::] und Rechnernamen (Kestrel bindet sie an alle
    /// Netzwerkkarten) – ist es nicht.
    /// </summary>
    public static bool NurDieserRechner(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        var u = url.Trim();
        int s = u.IndexOf("://", StringComparison.Ordinal);
        if (s <= 0) return false;
        var schema = u[..s];
        if (!schema.Equals("http", StringComparison.OrdinalIgnoreCase) && !schema.Equals("https", StringComparison.OrdinalIgnoreCase))
            return false;
        var rest = u[(s + 3)..];
        string host;
        if (rest.StartsWith('['))
        {
            int e = rest.IndexOf(']');
            if (e < 0) return false;
            host = rest[1..e];
        }
        else
        {
            int e = rest.IndexOfAny(new[] { ':', '/' });
            host = e < 0 ? rest : rest[..e];
        }
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        return IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip);
    }

    /// <summary>LT: Fehler der Startprüfung für das Kennzeichen „lokaler Test“ (leer = in Ordnung).</summary>
    private static void LokalerTestPruefen(IConfiguration cfg, bool produktiv, bool probe, List<string> fehler)
    {
        const string k = LokalerTestSchluessel;
        if (!produktiv)
        {
            fehler.Add($"{k} (lokaler Testserver) gibt es nur im Modus Production mit Probebetrieb – zum Entwickeln das " +
                       "Kennzeichen entfernen.");
            return;
        }
        if (!probe)
            fehler.Add($"Im lokalen Test gibt es keinen Echtbetrieb: {ProbebetriebSchluessel} muss true sein (lokal nie echte " +
                       "Daten). Für echte Daten wird ein Server eingerichtet (docs/Server_einrichten_und_betreiben.md).");
        var provider = cfg["Database:Provider"];
        if (!string.IsNullOrWhiteSpace(provider) && !provider.Trim().Equals("Sqlite", StringComparison.OrdinalIgnoreCase))
            fehler.Add($"Der lokale Test läuft nur mit SQLite (Database:Provider = Sqlite, nicht „{provider.Trim()}“) – ein Server " +
                       $"mit PostgreSQL bekommt das Kennzeichen {k} nicht.");
        foreach (var url in (cfg["urls"] ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (!NurDieserRechner(url))
                fehler.Add($"Die Adresse „{url}“ ist nicht nur auf diesem Rechner erreichbar – im lokalen Test nur " +
                           "http://localhost:<Port> bzw. http://127.0.0.1:<Port>.");
        foreach (var schluessel in new[] { "http_ports", "https_ports" })
            if (!string.IsNullOrWhiteSpace(cfg[schluessel]))
                fehler.Add($"{schluessel.ToUpperInvariant()} (Umgebungsvariable ASPNETCORE_{schluessel.ToUpperInvariant()}) bindet an " +
                           "alle Netzwerkkarten – im lokalen Test nicht erlaubt (Adresse über --urls, z. B. http://localhost:5080).");
        foreach (var ep in cfg.GetSection("Kestrel:Endpoints").GetChildren())
        {
            var url = ep["Url"];
            if (!NurDieserRechner(url))
                fehler.Add($"Kestrel:Endpoints:{ep.Key} („{url}“) ist nicht nur auf diesem Rechner erreichbar – im lokalen Test nicht " +
                           "erlaubt.");
        }
    }

    // -----------------------------------------------------------------
    //  EB-1a (372, 389 ff.): Angaben für die Statusseite und den Umstellungs-Assistenten (Services/Betriebsstatus.cs)
    // -----------------------------------------------------------------

    /// <summary>Ordner der Sicherungen mit den Vermerken .letzte-sicherung, .letzter-volltest, .letzte-pruefung (leer = keiner).</summary>
    public const string SicherungsordnerSchluessel = "Betrieb:Sicherungsordner";

    /// <summary>„HTTPS erzwingen“ (Standard an) – Program.cs und Punkt „HTTPS und Startprüfung“.</summary>
    public const string HttpsErzwingenSchluessel = "Betrieb:HttpsErzwingen";

    /// <summary>Voller Pfad der Einstellungsdatei (VERTRETUNG_EINSTELLUNGEN) bzw. null – daneben liegen auf dem Server
    /// „zweig“ und „adresse“ (/etc/vertretung).</summary>
    public static string? Einstellungsdatei { get; private set; }

    /// <summary>Hinweise der Startprüfung beim letzten Start (Statusseite, Punkt „HTTPS und Startprüfung“).</summary>
    public static IReadOnlyList<string> StartHinweise { get; private set; } = Array.Empty<string>();

    /// <summary>Beim Start (Program.cs): Einstellungsdatei und Hinweise der Startprüfung merken.</summary>
    public static void StartMerken(string? einstellungsdatei, IEnumerable<string> hinweise)
    {
        Einstellungsdatei = einstellungsdatei;
        StartHinweise = hinweise.ToList();
    }

    // -----------------------------------------------------------------
    //  PB-1a (312): Einstellungsdatei außerhalb des Programmordners
    // -----------------------------------------------------------------

    public const string EinstellungsdateiVariable = "VERTRETUNG_EINSTELLUNGEN";

    /// <summary>
    /// Liest die Datei aus VERTRETUNG_EINSTELLUNGEN zusätzlich ein – nach den appsettings-Dateien, vor Umgebungsvariablen
    /// und Befehlszeile (Umgebungsvariablen gehen ihr also weiter vor). Rückgabe: voller Pfad bzw. null (Variable nicht
    /// gesetzt); <paramref name="fehler"/> = Datei fehlt, ist nicht lesbar oder kein gültiges JSON.
    /// </summary>
    public static string? EinstellungsdateiEinbinden(IConfigurationBuilder cfg, out string? fehler)
    {
        fehler = null;
        var roh = Environment.GetEnvironmentVariable(EinstellungsdateiVariable);
        if (string.IsNullOrWhiteSpace(roh)) return null;
        string pfad;
        try
        {
            pfad = Path.GetFullPath(roh.Trim().Trim('"'));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            fehler = $"{EinstellungsdateiVariable} enthält keinen gültigen Dateipfad.";
            return null;
        }
        if (!File.Exists(pfad))
        {
            fehler = $"{EinstellungsdateiVariable} zeigt auf „{pfad}“ – diese Datei gibt es nicht (Pfad prüfen bzw. die " +
                     "Variable entfernen).";
            return null;
        }

        var quelle = new Microsoft.Extensions.Configuration.Json.JsonConfigurationSource
        {
            Path = pfad,
            Optional = false,
            ReloadOnChange = false
        };
        quelle.ResolveFileProvider();
        // Stelle: direkt hinter der letzten JSON-Datei (appsettings.json, appsettings.<Umgebung>.json, ggf. Benutzergeheimnisse) –
        // davor stehen nur die Umgebungsvariablen mit DOTNET_/ASPNETCORE_ für den Host, dahinter die übrigen
        // Umgebungsvariablen und die Befehlszeile.
        var quellen = cfg.Sources;
        int stelle = -1;
        for (int i = 0; i < quellen.Count; i++)
            if (quellen[i] is Microsoft.Extensions.Configuration.Json.JsonConfigurationSource) stelle = i + 1;
        if (stelle < 0)
        {
            stelle = quellen.Count;
            for (int i = quellen.Count - 1; i >= 0; i--)
                if (quellen[i] is Microsoft.Extensions.Configuration.EnvironmentVariables.EnvironmentVariablesConfigurationSource
                    { Prefix: null or "" })
                {
                    stelle = i;
                    break;
                }
        }
        try
        {
            quellen.Insert(stelle, quelle);   // ConfigurationManager liest die Quellen dabei neu
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            quellen.Remove(quelle);
            bool nichtLesbar = ex is UnauthorizedAccessException or IOException
                               || ex.InnerException is UnauthorizedAccessException or IOException;
            fehler = nichtLesbar
                ? $"Die Einstellungsdatei „{pfad}“ ({EinstellungsdateiVariable}) ist nicht lesbar – Rechte prüfen (Linux: " +
                  "Eigentümer ist der Dienstbenutzer, Rechte 600)."
                : $"Die Einstellungsdatei „{pfad}“ ({EinstellungsdateiVariable}) ist kein gültiges JSON – Klammern, Kommas " +
                  "und Anführungszeichen prüfen.";
            return null;
        }
        return pfad;
    }

    public static bool IstPostgres(IConfiguration cfg)
        => string.Equals(cfg["Database:Provider"], "Postgres", StringComparison.OrdinalIgnoreCase);

    /// <summary>Prüft die Konfiguration. Proxy-Angaben immer, alles andere nur im Echtbetrieb.</summary>
    public static Ergebnis Pruefen(IConfiguration cfg, bool produktiv)
    {
        var fehler = new List<string>();
        var hinweise = new List<string>();

        // Proxy-Adressen müssen lesbar sein – sonst würde die Weitergabe der Absenderadresse
        // still nicht greifen (Login-Bremse träfe alle gemeinsam).
        if (cfg.GetValue("Proxy:Aktiv", false))
        {
            var proxys = BekannteProxys(cfg, out var ungueltig);
            foreach (var u in ungueltig)
                fehler.Add($"Proxy:BekannteProxys enthält „{u}“ – das ist keine IP-Adresse.");
            if (proxys.Count == 0 && ungueltig.Count == 0)
                hinweise.Add("Proxy:Aktiv ist an, aber Proxy:BekannteProxys ist leer – nur ein Proxy auf demselben Rechner (localhost) wird anerkannt.");
        }

        // P6a (Entscheidung 229): Schuladressen und Adressbeschränkung – auch in der Entwicklung, ein falscher Wert
        // sperrte sonst still aus (bzw. ließe still alle herein).
        var netze = Zugriffsschutz.Lesen(cfg, out var falscheNetze);
        foreach (var n in falscheNetze)
            fehler.Add($"Zugriff:Schuladressen enthält „{n}“ – das ist keine IP-Adresse bzw. kein Netz " +
                       "(Beispiele: 203.0.113.10, 203.0.113.0/24, 2001:db8:1234::/48).");
        bool desktopNurSchule = Zugriffsschutz.Schalter(cfg, "Zugriff:DesktopNurSchule", out var u1);
        bool adminNurSchule = Zugriffsschutz.Schalter(cfg, "Zugriff:AdminNurSchule", out var u2);
        if (u1) fehler.Add("Zugriff:DesktopNurSchule muss true oder false sein.");
        if (u2) fehler.Add("Zugriff:AdminNurSchule muss true oder false sein.");
        if ((desktopNurSchule || adminNurSchule) && netze.Count == 0 && falscheNetze.Count == 0)
            fehler.Add("Zugriff:DesktopNurSchule bzw. Zugriff:AdminNurSchule ist an, aber Zugriff:Schuladressen ist leer – dann " +
                       "käme niemand mehr herein. Die Adressen der Schule eintragen oder die Beschränkung ausschalten.");
        foreach (var n in netze.Where(x => x.Praefix < (x.Laenge == 32 ? 8 : 16)))
            hinweise.Add($"Zugriff:Schuladressen enthält das sehr große Netz {n} – alle Adressen darin gelten als Schule.");
        if (produktiv && (desktopNurSchule || adminNurSchule) && !cfg.GetValue("Proxy:Aktiv", false))
            hinweise.Add("Zugriff: Eine Adressbeschränkung ist an, aber Proxy:Aktiv ist aus. Läuft die API hinter einem Reverse " +
                         "Proxy, kommen alle Anfragen von dessen Adresse – dann Proxy:Aktiv und Proxy:BekannteProxys setzen.");

        // P6a (Entscheidung 230): Werte der Anfragebegrenzung.
        var begrenzung = VertretungApi.Services.BegrenzungsWerte.Lesen(cfg, fehler);
        if (produktiv && (begrenzung.JeKontoJeMinute == 0 || begrenzung.OhneAnmeldungJeMinute == 0 || begrenzung.DesktopJeMinute == 0))
            hinweise.Add("Begrenzung: Mindestens eine Anfragebegrenzung ist ausgeschaltet (0) – im Echtbetrieb nicht empfohlen.");

        // PB-1a (310): Zeitzone des Programms – auch in der Entwicklung (ein Tippfehler fiele sonst erst auf dem Server auf).
        if (Ortszeit.Lesen(cfg, out _, out var zonenFehler) == null && zonenFehler != null)
            fehler.Add(zonenFehler);

        // PB-1a (299 a): Betriebsart Probebetrieb – nur true/false; in der Entwicklung wirkungslos.
        bool probe = Zugriffsschutz.Schalter(cfg, ProbebetriebSchluessel, out var probeUngueltig);
        if (probeUngueltig)
            fehler.Add($"{ProbebetriebSchluessel} muss true oder false sein.");
        else if (probe && !produktiv)
            hinweise.Add($"{ProbebetriebSchluessel} ist gesetzt, wirkt aber nur im Echtbetrieb – in der Entwicklung nimmt die " +
                         "API ohnehin nur Pseudodaten an.");

        // LT (437, 440): Kennzeichen „lokaler Test“ – nur true/false; gesetzt nur mit Production, Probebetrieb, SQLite und
        // Adressen dieses Rechners (sonst startet die API nicht).
        bool lokal = Zugriffsschutz.Schalter(cfg, LokalerTestSchluessel, out var lokalUngueltig);
        if (lokalUngueltig)
            fehler.Add($"{LokalerTestSchluessel} muss true oder false sein.");
        else if (lokal)
            LokalerTestPruefen(cfg, produktiv, probe && !probeUngueltig, fehler);

        // P4a (Entscheidung 221): Testdatum nur in der Entwicklung – im Echtbetrieb startet der Server damit nicht.
        if (!string.IsNullOrWhiteSpace(cfg[Testdatum.Schluessel]))
        {
            if (produktiv)
                fehler.Add($"{Testdatum.Schluessel} (Testdatum) ist im Echtbetrieb nicht erlaubt – den Eintrag bzw. die " +
                           "Umgebungsvariable Entwicklung__Heute entfernen.");
            else
            {
                Testdatum.Lesen(cfg, out var testFehler);
                if (testFehler != null) fehler.Add(testFehler);
            }
        }

        if (!produktiv) return new Ergebnis(fehler, hinweise);

        // --- Schlüssel ---
        var jwt = cfg["Jwt:Key"];
        if (string.IsNullOrWhiteSpace(jwt))
            fehler.Add("Jwt:Key fehlt (Umgebungsvariable Jwt__Key oder appsettings.Production.json).");
        else if (Encoding.UTF8.GetByteCount(jwt) < MinJwtBytes)
            fehler.Add($"Jwt:Key ist zu kurz (mindestens {MinJwtBytes} Zeichen, empfohlen 64 zufällige Zeichen).");
        else if (IstPlatzhalter(jwt))
            fehler.Add("Jwt:Key ist noch der Wert aus dem Repo bzw. der Vorlage – einen eigenen zufälligen Schlüssel setzen.");

        var push = cfg["Api:PushKey"];
        if (string.IsNullOrWhiteSpace(push))
            fehler.Add("Api:PushKey fehlt (Umgebungsvariable Api__PushKey oder appsettings.Production.json). Ohne ihn könnte jeder Pläne und Stammdaten hochladen.");
        else if (push.Length < MinPushKey)
            fehler.Add($"Api:PushKey ist zu kurz (mindestens {MinPushKey} Zeichen).");
        else if (IstPlatzhalter(push))
            fehler.Add("Api:PushKey ist noch der Wert aus dem Repo bzw. der Vorlage – einen eigenen zufälligen Schlüssel setzen.");

        if (!string.IsNullOrWhiteSpace(jwt) && jwt == push)
            fehler.Add("Jwt:Key und Api:PushKey müssen verschieden sein.");

        // --- Zugang ---
        if (cfg.GetValue<bool>("Woche:OhneLogin"))
            fehler.Add("Woche:OhneLogin ist im Echtbetrieb nicht erlaubt – Pläne nur mit Anmeldung.");

        // --- Datenbank ---
        if (IstPostgres(cfg))
        {
            var conn = cfg.GetConnectionString("Postgres");
            if (string.IsNullOrWhiteSpace(conn))
                fehler.Add("ConnectionStrings:Postgres fehlt (Umgebungsvariable ConnectionStrings__Postgres oder appsettings.Production.json).");
            else
            {
                DbConnectionStringBuilder? teile = new DbConnectionStringBuilder();
                try { teile.ConnectionString = conn; }
                catch (ArgumentException) { fehler.Add("ConnectionStrings:Postgres ist nicht lesbar (Schreibweise prüfen)."); teile = null; }
                if (teile != null)
                {
                    var pw = Wert(teile, "Password") ?? Wert(teile, "Pwd");
                    if (pw != null && (pw == "postgres" || IstPlatzhalter(pw)))
                        fehler.Add("ConnectionStrings:Postgres nutzt noch das Passwort aus dem Repo bzw. der Vorlage – ein eigenes Datenbankpasswort setzen.");
                    if (string.Equals(Wert(teile, "Include Error Detail"), "true", StringComparison.OrdinalIgnoreCase))
                        hinweise.Add("ConnectionStrings:Postgres enthält „Include Error Detail=true“ – dann können Datenbankwerte (Namen) in Fehlermeldungen im Log landen. Im Echtbetrieb entfernen.");
                }
            }
        }
        else if (!lokal)   // LT: Im lokalen Test ist SQLite Pflicht – kein Hinweis
            hinweise.Add("Die Datenbank ist SQLite. Für den Echtbetrieb ist PostgreSQL vorgesehen (Database:Provider = Postgres).");

        var hosts = cfg["AllowedHosts"];
        if (string.IsNullOrWhiteSpace(hosts) || hosts.Trim() == "*")
            hinweise.Add("AllowedHosts ist „*“ – im Echtbetrieb auf die eigene Adresse beschränken (z. B. „klassenbuch.meine-schule.de;localhost“).");

        return new Ergebnis(fehler, hinweise);
    }

    /// <summary>IP-Adressen aus Proxy:BekannteProxys (ungültige Einträge in <paramref name="ungueltig"/>).</summary>
    public static List<IPAddress> BekannteProxys(IConfiguration cfg, out List<string> ungueltig)
    {
        var liste = new List<IPAddress>();
        ungueltig = new List<string>();
        foreach (var eintrag in cfg.GetSection("Proxy:BekannteProxys").Get<string[]>() ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(eintrag)) continue;
            if (IPAddress.TryParse(eintrag.Trim(), out var a)) liste.Add(a);
            else ungueltig.Add(eintrag.Trim());
        }
        return liste;
    }

    /// <summary>Gibt die Fehler der Startprüfung gut lesbar auf der Konsole aus.</summary>
    /// <param name="produktiv">PB-1a: false = Fehler in der Entwicklung (z. B. Zeitzone, Testdatum) – ohne die Hinweise zu Schlüsseln.</param>
    /// <param name="cfg">PB-E Befund 9: Einstellungen, aus denen die Betriebsart für die Überschrift kommt (Probebetrieb bzw.
    /// Echtbetrieb). Null, wenn die Einstellungsdatei selbst fehlt – dann „Echt- bzw. Probebetrieb“.</param>
    public static void FehlerAusgeben(IEnumerable<string> fehler, bool produktiv = true, IConfiguration? cfg = null)
    {
        var e = Console.Error;
        e.WriteLine();
        e.WriteLine("==========================================================================");
        e.WriteLine(produktiv
            ? $" VertretungApi startet nicht: Die Einstellungen taugen nicht für den {ArtFuerStartpruefung(cfg)}."
            : " VertretungApi startet nicht: Die Einstellungen enthalten Fehler.");
        e.WriteLine("==========================================================================");
        foreach (var f in fehler) e.WriteLine(" - " + f);
        e.WriteLine();
        if (cfg != null && Zugriffsschutz.Schalter(cfg, LokalerTestSchluessel, out _))
        {
            // LT: Der lokale Testserver startet nur über „Testserver starten.cmd“ – die Schlüssel erzeugt das Startskript.
            e.WriteLine(" Lokaler Testserver: bitte nur mit „Testserver starten.cmd“ starten (Einstellungen in Server\\daten).");
            e.WriteLine(" Neu beginnen: Testserver beenden, den Ordner Server\\daten löschen und neu starten.");
        }
        else if (produktiv)
        {
            e.WriteLine(" Schlüssel erzeugen (PowerShell):");
            e.WriteLine("   $b = New-Object byte[] 48; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b)");
            e.WriteLine(" Zum Entwickeln stattdessen im Modus Development starten (Visual Studio bzw. dotnet run).");
        }
        e.WriteLine(" Siehe README, Abschnitt „Produktionsmodus (Phase 5.1)“ bzw. „Probebetrieb, Zeitzone, Einstellungsdatei (PB-1a)“.");
        e.WriteLine();
    }

    /// <summary>
    /// PB-E Befund 9: Betriebsart für die Überschrift der Startprüfung. Sie läuft vor <see cref="ProbebetriebFestlegen"/>,
    /// deshalb direkt aus den Einstellungen: „Probebetrieb“, „Echtbetrieb“ bzw. „Echt- bzw. Probebetrieb“, wenn sie nicht
    /// feststeht (Einstellungsdatei fehlt, Betrieb:Probebetrieb ist weder true noch false).
    /// </summary>
    internal static string ArtFuerStartpruefung(IConfiguration? cfg)
    {
        if (cfg == null) return "Echt- bzw. Probebetrieb";
        if (Zugriffsschutz.Schalter(cfg, LokalerTestSchluessel, out _)) return "lokalen Test";   // LT: „… für den lokalen Test“
        bool probe = Zugriffsschutz.Schalter(cfg, ProbebetriebSchluessel, out var ungueltig);
        return ungueltig ? "Echt- bzw. Probebetrieb" : probe ? "Probebetrieb" : "Echtbetrieb";
    }

    private static bool IstPlatzhalter(string wert)
    {
        foreach (var p in Platzhalter)
            if (wert.Contains(p, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static string? Wert(DbConnectionStringBuilder b, string schluessel)
        => b.TryGetValue(schluessel, out var v) ? v?.ToString() : null;
}
