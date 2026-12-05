using System.Globalization;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using VertretungApi.Dtos;
using VertretungApi.Helpers;

namespace VertretungApi.Services;

// =====================================================================
//  EB-1a (Entscheidungen 181, 372, 389 ff.): Statusseite für den Admin (Seite „Betrieb“ der App) – knapp, nur lesen.
//
//  Quellen (die API schreibt dort nichts):
//    Version    ../COMMIT und ../STAND neben dem Programmordner (schreibt programm_bauen auf dem Server); lokal „Entwicklungsstand“
//    Zweig      Datei „zweig“ neben der Einstellungsdatei (/etc/vertretung/zweig, EB-1b); fehlt sie auf dem Server: master
//    Sicherung  Vermerk-Dateien im Ordner Betrieb:Sicherungsordner (Linux /var/backups/vertretung), je eine Zeile:
//                 .letzte-sicherung   <Sekunden seit 1970> <ok|fehler> <Datei> <Bytes> <gpg|age> <Konten> <Schüler> <Stunden>
//                 .letzter-volltest   <Sekunden seit 1970> <ok|fehler> <Datei>   (Rücksicherung mit dem privaten Schlüssel, age)
//                 .letzte-pruefung    <Sekunden seit 1970> <ok|fehler> <Datei>   (monatlicher Test, gpg – PB-E Befund 8)
//               Fehlende Felder sind erlaubt (z. B. bei „fehler“).
//    Zertifikat TLS-Verbindung zur eigenen Adresse (Datei „adresse“ neben der Einstellungsdatei), Port 443, 5 s, höchstens alle
//               10 Minuten neu; das Zertifikat wird nur gelesen (auch ein abgelaufenes), gesendet wird nichts.
//    Speicher   Laufwerk des Programms (Linux „/“)
//    Start      Hinweise der Startprüfung (Helpers/Betrieb.cs)
//  Nichts davon ohne Anmeldung – /api/gesundheit bleibt, wie es ist. Kein Abruf nach außen (144) außer zur eigenen Adresse.
// =====================================================================

/// <summary>Ein Vermerk aus dem Sicherungsordner (Zeit in UTC).</summary>
public sealed record BtVermerk(DateTime Zeit, bool Ok, string? Datei, long? Bytes, string? Art, IReadOnlyList<long> Zahlen);

public sealed class Betriebsstatus
{
    public const string VermerkSicherung = ".letzte-sicherung";
    public const string VermerkVolltest = ".letzter-volltest";
    public const string VermerkPruefung = ".letzte-pruefung";

    /// <summary>Die letzte Sicherung darf höchstens so alt sein (täglicher Timer + Spielraum).</summary>
    public const int SicherungMaxStunden = 26;
    /// <summary>Der letzte Rücksicherungstest darf höchstens so alt sein (halbjährlich).</summary>
    public const int VolltestMaxTage = 183;
    /// <summary>Zertifikat: gelb, wenn es in weniger als so vielen Tagen abläuft.</summary>
    public const int ZertifikatWarnTage = 21;

    // Dezimalkomma ohne GetCultureInfo („de-DE“ fehlt bei invarianter Globalisierung auf dem Server).
    private static readonly NumberFormatInfo De = new() { NumberDecimalSeparator = ",", NumberGroupSeparator = "." };

    private readonly IConfiguration _cfg;
    private readonly ILogger<Betriebsstatus> _log;
    private readonly object _sperre = new();
    private (DateTime Geprueft, string Host, DateTime? Bis, string? Fehler)? _zert;

    public Betriebsstatus(IConfiguration cfg, ILogger<Betriebsstatus> log)
    {
        _cfg = cfg;
        _log = log;
    }

    /// <summary>Ordner der Vermerke (Betrieb:Sicherungsordner) bzw. null, wenn nicht eingerichtet.</summary>
    public string? Sicherungsordner
    {
        get
        {
            var o = _cfg[Betrieb.SicherungsordnerSchluessel];
            return string.IsNullOrWhiteSpace(o) ? null : o.Trim();
        }
    }

    // -----------------------------------------------------------------
    //  Vermerke
    // -----------------------------------------------------------------

    /// <summary>Liest einen Vermerk; null = kein Ordner, keine Datei oder nicht lesbar.</summary>
    public BtVermerk? Vermerk(string name)
    {
        var ordner = Sicherungsordner;
        if (ordner == null) return null;
        string pfad;
        try { pfad = Path.Combine(ordner, name); }
        catch (ArgumentException) { return null; }
        try
        {
            if (!File.Exists(pfad)) return null;
            string? zeile;
            using (var r = new StreamReader(pfad))
                zeile = r.ReadLine();
            return VermerkLesen(zeile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning("Betrieb: Der Vermerk {Datei} ist nicht lesbar ({Grund}).", name, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Eine Zeile „Sekunden ok|fehler Datei Bytes Art Zahlen…“ lesen (fehlende Felder erlaubt); null = unlesbar.</summary>
    public static BtVermerk? VermerkLesen(string? zeile)
    {
        if (string.IsNullOrWhiteSpace(zeile)) return null;
        var t = zeile.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (t.Length < 2 || !long.TryParse(t[0], NumberStyles.None, CultureInfo.InvariantCulture, out long sek)) return null;
        DateTime zeit;
        try { zeit = DateTimeOffset.FromUnixTimeSeconds(sek).UtcDateTime; }
        catch (ArgumentOutOfRangeException) { return null; }
        bool ok = string.Equals(t[1], "ok", StringComparison.OrdinalIgnoreCase);
        string? datei = t.Length > 2 ? t[2] : null;
        long? bytes = t.Length > 3 && long.TryParse(t[3], NumberStyles.None, CultureInfo.InvariantCulture, out long b) ? b : null;
        string? art = t.Length > 4 ? t[4].ToLowerInvariant() : null;
        var zahlen = new List<long>();
        for (int i = 5; i < t.Length && i < 8; i++)
            if (long.TryParse(t[i], NumberStyles.None, CultureInfo.InvariantCulture, out long z)) zahlen.Add(z);
        return new BtVermerk(zeit, ok, datei, bytes, art, zahlen);
    }

    /// <summary>
    /// Punkt „Sicherung und Rücksicherungstest“: leer = in Ordnung (letzte Sicherung mit age, ok, höchstens 26 Stunden alt;
    /// Volltest mit dem privaten Schlüssel ok, höchstens 183 Tage alt), sonst die Gründe.
    /// </summary>
    public List<string> SicherungProbleme()
    {
        var p = new List<string>();
        if (Sicherungsordner == null)
        {
            p.Add("Der Ordner der Sicherungen ist nicht eingerichtet (Einstellung Betrieb:Sicherungsordner).");
            return p;
        }
        var jetzt = DateTime.UtcNow;
        var s = Vermerk(VermerkSicherung);
        if (s == null) p.Add("Es ist noch keine Sicherung vermerkt.");
        else
        {
            if (!s.Ok) p.Add($"Die letzte Sicherung ({Zeit(s.Zeit)}) ist fehlgeschlagen.");
            else if (jetzt - s.Zeit > TimeSpan.FromHours(SicherungMaxStunden))
                p.Add($"Die letzte Sicherung ist älter als {SicherungMaxStunden} Stunden ({Zeit(s.Zeit)}).");
            if (s.Ok && s.Art != "age")
                p.Add("Die Sicherung ist nicht mit einem öffentlichen Schlüssel verschlüsselt (age) – auf dem Server einrichten mit " +
                      "„vertretung sicherungsschluessel“.");
        }
        var v = Vermerk(VermerkVolltest);
        if (v == null) p.Add("Ein Volltest mit dem privaten Schlüssel fehlt noch („vertretung pruefen --schluessel …“).");
        else if (!v.Ok) p.Add($"Der letzte Volltest ({Zeit(v.Zeit)}) ist fehlgeschlagen.");
        else if (jetzt - v.Zeit > TimeSpan.FromDays(VolltestMaxTage))
            p.Add($"Der letzte Volltest ist älter als ein halbes Jahr ({Zeit(v.Zeit)}).");
        return p;
    }

    /// <summary>Band „Sicherung fehlt“ nach der Freigabe: keine, fehlgeschlagene oder zu alte letzte Sicherung.</summary>
    public bool SicherungFehlt()
    {
        var s = Vermerk(VermerkSicherung);
        return s == null || !s.Ok || DateTime.UtcNow - s.Zeit > TimeSpan.FromHours(SicherungMaxStunden);
    }

    // -----------------------------------------------------------------
    //  Statusseite
    // -----------------------------------------------------------------

    /// <param name="produktiv">Echt- oder Probebetrieb.</param>
    /// <param name="freigabe">Text „am … von …“ der Freigabe bzw. null (nur im Echtbetrieb wichtig).</param>
    public async Task<BtStatusDto> StatusAsync(bool produktiv, string? freigabe, CancellationToken ct = default)
    {
        bool echt = Betrieb.Echtbetrieb(produktiv);
        var zeilen = new List<BtStatusZeileDto>
        {
            VersionZeile(),
            new("betrieb", "Betriebsart", echt ? (freigabe != null ? "gruen" : "gelb") : "grau",
                Betrieb.ArtText(produktiv) + (Betrieb.LokalerTest ? " (nur auf diesem Rechner, keine Umstellung auf den Echtbetrieb)"
                    : !echt ? ""
                    : freigabe != null ? $" – echte Daten freigegeben {freigabe}" : " – echte Daten noch nicht freigegeben")),
            SicherungZeile(echt),
            TestZeile(echt),
            await ZertifikatZeileAsync(ct),
            SpeicherZeile(),
            StartZeile(produktiv),
        };
        return new BtStatusDto(Betrieb.Art(produktiv), zeilen);
    }

    private static BtStatusZeileDto VersionZeile()
    {
        string? stand = null, commit = null;
        try
        {
            var oben = Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (oben != null)
            {
                stand = ErsteZeile(Path.Combine(oben.FullName, "STAND"));
                commit = ErsteZeile(Path.Combine(oben.FullName, "COMMIT"));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { /* ohne Angabe */ }
        if (stand == null && commit == null)
            return new BtStatusZeileDto("version", "Version", "grau", "Entwicklungsstand (ohne Angabe von Commit und Zweig)");
        string text = stand ?? (commit!.Length > 7 ? commit[..7] : commit);
        return new BtStatusZeileDto("version", "Version", "grau", $"{text} · Zweig {Zweig() ?? "master"}");
    }

    /// <summary>Zweig aus der Datei „zweig“ neben der Einstellungsdatei (null = keine Angabe).</summary>
    public static string? Zweig()
    {
        var z = DateiNebenEinstellungen("zweig");
        if (z == null) return null;
        var t = z.Trim();
        return t.Length > 0 && t.Length <= 100 && t.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '/' or '.') ? t : null;
    }

    private BtStatusZeileDto SicherungZeile(bool echt)
    {
        const string titel = "Letzte Sicherung";
        if (Sicherungsordner == null)
            return new BtStatusZeileDto("sicherung", titel, echt ? "rot" : "grau", "nicht eingerichtet (Einstellung Betrieb:Sicherungsordner)");
        var s = Vermerk(VermerkSicherung);
        if (s == null) return new BtStatusZeileDto("sicherung", titel, echt ? "rot" : "gelb", "noch keine vermerkt");
        var teile = new List<string>();
        if (s.Art != null) teile.Add(s.Art);
        if (s.Bytes is long b) teile.Add(Groesse(b));
        if (s.Zahlen.Count >= 3) teile.Add($"{s.Zahlen[0]} Konten, {s.Zahlen[1]} Schüler, {s.Zahlen[2]} Stunden");
        bool alt = DateTime.UtcNow - s.Zeit > TimeSpan.FromHours(SicherungMaxStunden);
        string text = $"{Zeit(s.Zeit)} – " + (s.Ok ? "in Ordnung" : "FEHLER") + (teile.Count > 0 ? $" ({string.Join(", ", teile)})" : "")
                      + (alt ? $" – älter als {SicherungMaxStunden} Stunden" : "");
        return new BtStatusZeileDto("sicherung", titel, !s.Ok || alt ? "rot" : "gruen", text);
    }

    private BtStatusZeileDto TestZeile(bool echt)
    {
        const string titel = "Letzter Rücksicherungstest";
        if (Sicherungsordner == null) return new BtStatusZeileDto("test", titel, "grau", "nicht eingerichtet");
        var v = Vermerk(VermerkVolltest);
        var p = Vermerk(VermerkPruefung);
        // Der neuere der beiden zählt (age: Volltest mit dem privaten Schlüssel, gpg: monatliche Prüfung).
        bool volltest = v != null && (p == null || v.Zeit >= p.Zeit);
        var x = volltest ? v : p;
        if (x == null) return new BtStatusZeileDto("test", titel, echt ? "gelb" : "grau", "noch keiner vermerkt");
        bool alt = DateTime.UtcNow - x.Zeit > TimeSpan.FromDays(VolltestMaxTage);
        string art = volltest ? "Volltest mit dem privaten Schlüssel" : "Prüfung";
        string text = $"{art} {Zeit(x.Zeit)} – " + (x.Ok ? "in Ordnung" : "FEHLER") + (x.Datei != null ? $" ({x.Datei})" : "")
                      + (alt ? " – älter als ein halbes Jahr" : "");
        return new BtStatusZeileDto("test", titel, !x.Ok ? "rot" : alt ? "gelb" : "gruen", text);
    }

    private async Task<BtStatusZeileDto> ZertifikatZeileAsync(CancellationToken ct)
    {
        const string titel = "Zertifikat";
        var host = Adresse();
        if (host == null) return new BtStatusZeileDto("zertifikat", titel, "grau", "nicht eingerichtet (keine Adresse des Servers)");
        var (bis, fehler) = await ZertifikatAsync(host, ct);
        if (bis is not DateTime b) return new BtStatusZeileDto("zertifikat", titel, "gelb", $"{host}: nicht prüfbar – {fehler}");
        int tage = (int)Math.Floor((b - DateTime.UtcNow).TotalDays);
        string ampel = tage < 0 ? "rot" : tage < ZertifikatWarnTage ? "gelb" : "gruen";
        string text = $"{host}: gültig bis {Ortszeit.AusUtc(b).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)}" +
                      (tage < 0 ? " – ABGELAUFEN" : $" (noch {tage} {(tage == 1 ? "Tag" : "Tage")})");
        return new BtStatusZeileDto("zertifikat", titel, ampel, text);
    }

    /// <summary>Adresse des Servers aus der Datei „adresse“ neben der Einstellungsdatei (nur der Rechnername).</summary>
    public static string? Adresse()
    {
        var a = DateiNebenEinstellungen("adresse")?.Trim();
        if (string.IsNullOrEmpty(a)) return null;
        if (a.Contains("://", StringComparison.Ordinal)) a = a[(a.IndexOf("://", StringComparison.Ordinal) + 3)..];
        a = a.Split('/')[0];
        if (a.StartsWith('[')) return null;          // IPv6 in Klammern – nicht vorgesehen
        if (a.Contains(':')) a = a.Split(':')[0];
        return Uri.CheckHostName(a) == UriHostNameType.Dns ? a : null;
    }

    private async Task<(DateTime? Bis, string? Fehler)> ZertifikatAsync(string host, CancellationToken ct)
    {
        lock (_sperre)
        {
            if (_zert is { } z && z.Host == host && DateTime.UtcNow - z.Geprueft < TimeSpan.FromMinutes(10))
                return (z.Bis, z.Fehler);
        }
        DateTime? bis = null;
        string? fehler = null;
        using var zeit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        zeit.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(host, 443, zeit.Token);
            await using var ssl = new SslStream(tcp.GetStream(), false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host,
                // Nur lesen, wann es abläuft – auch ein abgelaufenes oder fremdes Zertifikat soll hier sichtbar werden.
                RemoteCertificateValidationCallback = (_, _, _, _) => true,
            }, zeit.Token);
            if (ssl.RemoteCertificate is X509Certificate2 x) bis = x.NotAfter.ToUniversalTime();
            else fehler = "kein Zertifikat";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            fehler = "keine Antwort in 5 Sekunden";
        }
        catch (Exception ex) when (ex is SocketException or IOException or AuthenticationException or InvalidOperationException)
        {
            fehler = "keine Verbindung";
            _log.LogInformation("Betrieb: Zertifikat von {Adresse} nicht prüfbar ({Grund}).", host, ex.GetType().Name);
        }
        lock (_sperre) _zert = (DateTime.UtcNow, host, bis, fehler);
        return (bis, fehler);
    }

    private static BtStatusZeileDto SpeicherZeile()
    {
        const string titel = "Freier Speicher";
        try
        {
            var wurzel = Path.GetPathRoot(AppContext.BaseDirectory);
            if (string.IsNullOrEmpty(wurzel)) return new BtStatusZeileDto("speicher", titel, "grau", "nicht feststellbar");
            var d = new DriveInfo(wurzel);
            long frei = d.AvailableFreeSpace, gesamt = d.TotalSize;
            if (gesamt <= 0) return new BtStatusZeileDto("speicher", titel, "grau", "nicht feststellbar");
            double anteil = 100.0 * frei / gesamt;
            string ampel = anteil < 5 ? "rot" : anteil < 15 ? "gelb" : "gruen";
            return new BtStatusZeileDto("speicher", titel, ampel,
                $"{Groesse(frei)} von {Groesse(gesamt)} frei ({anteil.ToString("0", CultureInfo.InvariantCulture)} %)");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new BtStatusZeileDto("speicher", titel, "grau", "nicht feststellbar");
        }
    }

    private static BtStatusZeileDto StartZeile(bool produktiv)
    {
        var h = Betrieb.StartHinweise;
        if (h.Count == 0) return new BtStatusZeileDto("start", "Startprüfung", "gruen", "keine Hinweise beim letzten Start");
        return new BtStatusZeileDto("start", "Startprüfung", produktiv ? "gelb" : "grau",
            $"{h.Count} {(h.Count == 1 ? "Hinweis" : "Hinweise")}: " + string.Join(" · ", h));
    }

    // -----------------------------------------------------------------
    //  Hilfen
    // -----------------------------------------------------------------

    /// <summary>Erste Zeile einer Datei neben der Einstellungsdatei (zweig, adresse) bzw. null.</summary>
    private static string? DateiNebenEinstellungen(string name)
    {
        var datei = Betrieb.Einstellungsdatei;
        if (string.IsNullOrEmpty(datei)) return null;
        try
        {
            var ordner = Path.GetDirectoryName(datei);
            return string.IsNullOrEmpty(ordner) ? null : ErsteZeile(Path.Combine(ordner, name));
        }
        catch (ArgumentException) { return null; }
    }

    private static string? ErsteZeile(string pfad)
    {
        try
        {
            if (!File.Exists(pfad)) return null;
            using var r = new StreamReader(pfad);
            var z = r.ReadLine()?.Trim();
            return string.IsNullOrEmpty(z) ? null : (z.Length > 300 ? z[..300] : z);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>„02.12.2026, 03:15“ in Ortszeit.</summary>
    public static string Zeit(DateTime utc)
        => Ortszeit.AusUtc(utc).ToString("dd.MM.yyyy, HH:mm", CultureInfo.InvariantCulture);

    public static string Groesse(long bytes)
    {
        if (bytes < 1024) return $"{bytes} Byte";
        double kb = bytes / 1024.0;
        if (kb < 1024) return kb.ToString("0", De) + " KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return mb.ToString("0.0", De) + " MB";
        return (mb / 1024.0).ToString("0.0", De) + " GB";
    }
}
