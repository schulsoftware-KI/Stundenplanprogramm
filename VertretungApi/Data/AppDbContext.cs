using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using VertretungApi.Model;

namespace VertretungApi.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<VertretungsTag> Tage => Set<VertretungsTag>();
    public DbSet<VertretungsEintragDb> Eintraege => Set<VertretungsEintragDb>();
    public DbSet<Benutzer> Benutzer => Set<Benutzer>();
    public DbSet<KontoProtokoll> KontoProtokolle => Set<KontoProtokoll>();   // Phase 2, Schritt 5

    // Klassenbuch (Phase 1A)
    public DbSet<Lerngruppe> Lerngruppen => Set<Lerngruppe>();
    public DbSet<Schueler> Schueler => Set<Schueler>();
    public DbSet<Zugehoerigkeit> Zugehoerigkeiten => Set<Zugehoerigkeit>();
    public DbSet<Lektion> Lektionen => Set<Lektion>();                       // Tabelle KlassenbuchLektionen (Phase 3.1)
    public DbSet<Anwesenheit> Anwesenheiten => Set<Anwesenheit>();           // Phase 3.1
    public DbSet<KlassenbuchProtokoll> KlassenbuchProtokolle => Set<KlassenbuchProtokoll>(); // Phase 3.1
    public DbSet<Entschuldigung> Entschuldigungen => Set<Entschuldigung>();  // Phase 3.2
    public DbSet<UnterrichtEinstellung> UnterrichtEinstellungen => Set<UnterrichtEinstellung>(); // Phase 3.3
    public DbSet<KlassenbuchEintrag> KlassenbuchEintraege => Set<KlassenbuchEintrag>();        // Phase 3.4
    public DbSet<DownloadProtokoll> DownloadProtokolle => Set<DownloadProtokoll>();           // Phase 4.2
    public DbSet<SchildImportProtokoll> SchildImportProtokolle => Set<SchildImportProtokoll>(); // Phase 5.2b
    public DbSet<Lehrkraft> Lehrkraefte => Set<Lehrkraft>();                     // Phase 5.2c
    public DbSet<Einstellung> Einstellungen => Set<Einstellung>();                // P3 (E-1)
    public DbSet<EinstellungsProtokoll> EinstellungsProtokolle => Set<EinstellungsProtokoll>(); // P3 (E-1)
    public DbSet<AnmeldeProtokoll> AnmeldeProtokolle => Set<AnmeldeProtokoll>();  // P6a (228)
    public DbSet<LeseProtokoll> LeseProtokolle => Set<LeseProtokoll>();          // P6b (232), Tabelle seit P6a
    public DbSet<SchuljahrDb> Schuljahre => Set<SchuljahrDb>();                  // P5a (214)
    public DbSet<Meldung> Meldungen => Set<Meldung>();                           // P7a (346–360)
    public DbSet<ElternCode> ElternCodes => Set<ElternCode>();                   // P7b (149–157, 356)
    public DbSet<ElternVerknuepfung> ElternVerknuepfungen => Set<ElternVerknuepfung>(); // P7b

    // Grundplan + Kalender (Phase 2, Schritt 1)
    public DbSet<GrundplanVersion> GrundplanVersionen => Set<GrundplanVersion>();
    public DbSet<GrundplanSlot> GrundplanSlots => Set<GrundplanSlot>();
    public DbSet<KalenderDb> Kalender => Set<KalenderDb>();
    public DbSet<FreieZeitDb> FreieZeiten => Set<FreieZeitDb>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<VertretungsTag>()
            .HasIndex(t => new { t.Schuljahr, t.Datum }).IsUnique();

        b.Entity<VertretungsTag>()
            .HasMany(t => t.Eintraege)
            .WithOne(e => e.Tag!)
            .HasForeignKey(e => e.TagId)
            .OnDelete(DeleteBehavior.Cascade);

        b.Entity<Benutzer>()
            .HasIndex(u => u.Benutzername).IsUnique();

        b.Entity<KontoProtokoll>().HasIndex(p => p.Zeit);
        b.Entity<KontoProtokoll>().HasIndex(p => p.KontoId);

        // --- Klassenbuch ---
        b.Entity<Lerngruppe>().HasIndex(l => new { l.Schuljahr, l.Bezeichnung });

        b.Entity<Zugehoerigkeit>()
            .HasOne(z => z.Schueler!)
            .WithMany(s => s.Zugehoerigkeiten)
            .HasForeignKey(z => z.SchuelerId)
            .OnDelete(DeleteBehavior.Cascade);

        b.Entity<Zugehoerigkeit>()
            .HasOne(z => z.Lerngruppe!)
            .WithMany(l => l.Mitglieder)
            .HasForeignKey(z => z.LerngruppeId)
            .OnDelete(DeleteBehavior.Cascade);

        // Phase 5.2b (Entscheidung 164): nicht mehr eindeutig – mit Gültigkeit von–bis kann ein Schüler
        // im selben Schuljahr mehrmals in derselben Lerngruppe stehen (verschiedene Zeiträume). Der alte
        // eindeutige Index "IX_Zugehoerigkeiten_SchuelerId_LerngruppeId_Schuljahr" wird in SQLite von
        // der Schema-Nachrüstung ersetzt, in PostgreSQL von der Migration „SchildImport“.
        b.Entity<Zugehoerigkeit>()
            .HasIndex(z => new { z.SchuelerId, z.LerngruppeId, z.Schuljahr, z.GueltigVon });

        // Phase 5.2b: Wiedererkennung beim SchILD-Import über die Prüfsummen.
        b.Entity<Schueler>().HasIndex(s => s.ExtId);
        b.Entity<Schueler>().HasIndex(s => s.ExtIdSchild);
        b.Entity<SchildImportProtokoll>().HasIndex(p => p.Zeit);
        // Phase 5.2c (Entscheidung 193): ein Name je Kürzel und Art (Pseudo/echt).
        b.Entity<Lehrkraft>().HasIndex(l => new { l.Kuerzel, l.IstPseudo }).IsUnique();

        // P3 – E-1 Schuleinstellungen (Migration „Einstellungen“): Schlüssel als Primärschlüssel, Protokoll nach Zeit.
        b.Entity<Einstellung>().ToTable("Einstellungen");
        b.Entity<Einstellung>().HasKey(e => e.Schluessel);
        b.Entity<Einstellung>().Property(e => e.Schluessel).HasMaxLength(100);
        b.Entity<EinstellungsProtokoll>().ToTable("EinstellungsProtokolle");
        b.Entity<EinstellungsProtokoll>().HasIndex(p => p.Zeit);

        // P6 – 5.4 (Migration „Datenschutz“, Entscheidung 224): Anmeldeprotokoll (P6a) und Leseprotokoll (P6b).
        // Die Spalten des zweiten Faktors am Benutzer brauchen keine Konfiguration (alle nullable).
        b.Entity<AnmeldeProtokoll>().ToTable("AnmeldeProtokolle");
        b.Entity<AnmeldeProtokoll>().HasIndex(p => p.Zeit);
        b.Entity<AnmeldeProtokoll>().HasIndex(p => p.KontoId);
        b.Entity<LeseProtokoll>().ToTable("LeseProtokolle");
        b.Entity<LeseProtokoll>().HasIndex(p => new { p.Tag, p.KontoId, p.Ansicht, p.SchuelerId, p.Gegenstand });
        b.Entity<LeseProtokoll>().HasIndex(p => p.SchuelerId);
        b.Entity<LeseProtokoll>().HasIndex(p => p.KontoId);

        // P5a – 5.3b (Migration „Schuljahre“, Entscheidung 214): ein Eintrag je Schuljahr. Die Spalte
        // Benutzer.ZustaendigSchuljahr (nullable) braucht keine Konfiguration.
        b.Entity<SchuljahrDb>().ToTable("Schuljahre");
        b.Entity<SchuljahrDb>().HasIndex(s => s.Schuljahr).IsUnique();

        // P7a (Migration „Krankmeldungen“, Entscheidungen 346–360): Fehlmeldungen. Löscht mit dem Schüler; eine gelöschte
        // Entschuldigung lässt die Meldung stehen (Verweis SetNull). Neue Tabelle – in SQLite per Schema-Nachrüstung.
        b.Entity<Meldung>().ToTable("Meldungen");
        b.Entity<Meldung>()
            .HasOne(m => m.Schueler!)
            .WithMany()
            .HasForeignKey(m => m.SchuelerId)
            .OnDelete(DeleteBehavior.Cascade);
        b.Entity<Meldung>()
            .HasOne<Entschuldigung>()
            .WithMany()
            .HasForeignKey(m => m.EntschuldigungId)
            .OnDelete(DeleteBehavior.SetNull);
        b.Entity<Meldung>().HasIndex(m => new { m.SchuelerId, m.VonDatum });
        b.Entity<Meldung>().HasIndex(m => m.BisDatum);
        b.Entity<Meldung>().HasIndex(m => m.ErfasstAm);

        // P7b (Migration „Elternzugang“, Entscheidungen 149–157, 356): Codes und Verknüpfungen löschen mit dem Schüler bzw.
        // dem Elternkonto. Ein Code ist nur als Prüfsumme gespeichert (eindeutig). Die Spalten am Schüler (VolljaehrigAb,
        // ElternNachVolljaehrigkeit, ElternZustimmungAm) brauchen keine Konfiguration. SQLite: Schema-Nachrüstung.
        b.Entity<ElternCode>().ToTable("ElternCodes");
        b.Entity<ElternCode>().Property(c => c.CodeHash).HasMaxLength(64);
        b.Entity<ElternCode>()
            .HasOne(c => c.Schueler!)
            .WithMany()
            .HasForeignKey(c => c.SchuelerId)
            .OnDelete(DeleteBehavior.Cascade);
        b.Entity<ElternCode>().HasIndex(c => c.CodeHash).IsUnique();
        // Verbrauch des Codes gegen gleichzeitiges Einlösen schützen (UPDATE … WHERE EingeloestAm IS NULL) – nur im Modell,
        // keine Spalte und keine Änderung der Datenbank.
        b.Entity<ElternCode>().Property(c => c.EingeloestAm).IsConcurrencyToken();
        b.Entity<ElternCode>().HasIndex(c => c.SchuelerId);
        b.Entity<ElternVerknuepfung>().ToTable("ElternVerknuepfungen");
        b.Entity<ElternVerknuepfung>()
            .HasOne(v => v.ElternKonto!)
            .WithMany()
            .HasForeignKey(v => v.ElternKontoId)
            .OnDelete(DeleteBehavior.Cascade);
        b.Entity<ElternVerknuepfung>()
            .HasOne(v => v.Schueler!)
            .WithMany()
            .HasForeignKey(v => v.SchuelerId)
            .OnDelete(DeleteBehavior.Cascade);
        b.Entity<ElternVerknuepfung>().HasIndex(v => new { v.ElternKontoId, v.SchuelerId }).IsUnique();
        b.Entity<ElternVerknuepfung>().HasIndex(v => v.SchuelerId);

        // Phase 3.1: neue Tabelle. Die alte Phase-1A-Tabelle "Lektionen" (eine Lerngruppe je
        // Lektion, nie benutzt) bleibt in bestehenden Entwicklungs-DBs ungenutzt liegen.
        b.Entity<Lektion>().ToTable("KlassenbuchLektionen");
        b.Entity<Lektion>()
            .HasIndex(x => new { x.Datum, x.Stunde, x.GrundUNr, x.GrundLehrer }).IsUnique();
        b.Entity<Lektion>()
            .HasMany(x => x.Anwesenheiten)
            .WithOne(a => a.Lektion!)
            .HasForeignKey(a => a.LektionId)
            .OnDelete(DeleteBehavior.Cascade);

        b.Entity<Anwesenheit>()
            .HasOne(a => a.Schueler!)
            .WithMany()
            .HasForeignKey(a => a.SchuelerId)
            .OnDelete(DeleteBehavior.Cascade);
        b.Entity<Anwesenheit>().HasIndex(a => new { a.LektionId, a.SchuelerId }).IsUnique();
        b.Entity<Anwesenheit>().HasIndex(a => a.SchuelerId);

        // Phase 3.2: Entschuldigungen (Zeitraum je Schüler). Wird eine gelöscht, setzt der Dienst
        // die abgedeckten Fehlstunden selbst zurück auf „offen" (Verweis zusätzlich SetNull).
        b.Entity<Entschuldigung>()
            .HasOne(e => e.Schueler!)
            .WithMany()
            .HasForeignKey(e => e.SchuelerId)
            .OnDelete(DeleteBehavior.Cascade);
        b.Entity<Entschuldigung>().HasIndex(e => new { e.SchuelerId, e.Von });
        b.Entity<Anwesenheit>()
            .HasOne<Entschuldigung>()
            .WithMany()
            .HasForeignKey(a => a.EntschuldigungId)
            .OnDelete(DeleteBehavior.SetNull);

        b.Entity<KlassenbuchProtokoll>().HasIndex(p => p.LektionId);
        b.Entity<KlassenbuchProtokoll>().HasIndex(p => p.Gruppe);

        // Phase 3.3: Einstellungen je Unterricht (Sichtbarkeit der Hausaufgaben). Neue Tabelle –
        // die Schema-Nachrüstung legt sie samt Index an; Thema/Hausaufgabe sind neue Spalten
        // der Lektion (alle nullable).
        b.Entity<UnterrichtEinstellung>().ToTable("UnterrichtEinstellungen");
        b.Entity<UnterrichtEinstellung>()
            .HasIndex(e => new { e.Schuljahr, e.UNr, e.Lehrer }).IsUnique();

        // Phase 3.4: Klassenbucheinträge. Neue Tabelle samt Indizes per Schema-Nachrüstung;
        // die neue Spalte KlassenbuchProtokolle.EintragId ebenso (ihr Index entsteht nur in
        // neu angelegten Datenbanken – die Nachrüstung legt auf vorhandenen Tabellen keine an).
        b.Entity<KlassenbuchEintrag>().ToTable("KlassenbuchEintraege");
        b.Entity<KlassenbuchEintrag>()
            .HasOne(e => e.Schueler!)
            .WithMany()
            .HasForeignKey(e => e.SchuelerId)
            .OnDelete(DeleteBehavior.Cascade);
        b.Entity<KlassenbuchEintrag>().HasIndex(e => new { e.Datum, e.Stunde, e.GrundUNr, e.GrundLehrer });
        b.Entity<KlassenbuchEintrag>().HasIndex(e => e.SchuelerId);
        b.Entity<KlassenbuchEintrag>().HasIndex(e => new { e.UNr, e.GrundLehrer });
        b.Entity<KlassenbuchProtokoll>().HasIndex(p => p.EintragId);

        // Phase 4.2: Download-Protokoll (neue Tabelle per Schema-Nachrüstung).
        b.Entity<DownloadProtokoll>().ToTable("DownloadProtokolle");
        b.Entity<DownloadProtokoll>().HasIndex(p => p.Zeit);

        // --- Grundplan (versioniert) ---
        b.Entity<GrundplanVersion>()
            .HasIndex(v => new { v.Schuljahr, v.GueltigAb }).IsUnique();

        b.Entity<GrundplanVersion>()
            .HasMany(v => v.Slots)
            .WithOne(s => s.Version!)
            .HasForeignKey(s => s.VersionId)
            .OnDelete(DeleteBehavior.Cascade);

        b.Entity<GrundplanSlot>().HasIndex(s => new { s.VersionId, s.Lehrer });
        b.Entity<GrundplanSlot>().HasIndex(s => new { s.VersionId, s.LerngruppeKey });
        b.Entity<GrundplanSlot>().HasIndex(s => new { s.VersionId, s.WTagIndex, s.Stunde });

        // --- Kalender ---
        b.Entity<KalenderDb>().HasIndex(k => k.Schuljahr).IsUnique();

        b.Entity<KalenderDb>()
            .HasMany(k => k.FreieZeiten)
            .WithOne(f => f.Kalender!)
            .HasForeignKey(f => f.KalenderId)
            .OnDelete(DeleteBehavior.Cascade);

        // Alle DateTime-Werte werden als UTC gespeichert (DateTime.UtcNow). SQLite liefert sie
        // aber ohne Zeitzone zurück (Kind = Unspecified) – im JSON fehlte dann das „Z", und die
        // App zeigte die UTC-Zeit als Ortszeit (eine bzw. zwei Stunden zu früh). Beim Lesen
        // deshalb als UTC kennzeichnen. Betrifft Konten und Kontenprotokoll (Phase 2, Schritt 5);
        // DateTimeOffset/DateOnly sind nicht betroffen. Keine Schemaänderung.
        // Phase 5.1 (PostgreSQL): Npgsql speichert DateTime als „timestamp with time zone“ und
        // nimmt dort nur Werte mit Kind = Utc an. Beim Schreiben (auch bei Vergleichswerten in
        // Abfragen) deshalb ebenfalls als UTC kennzeichnen; Ortszeit wird umgerechnet.
        var alsUtc = new ValueConverter<DateTime, DateTime>(
            v => ZuUtc(v),
            v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
        foreach (var entity in b.Model.GetEntityTypes())
            foreach (var prop in entity.GetProperties())
                if (prop.ClrType == typeof(DateTime) || prop.ClrType == typeof(DateTime?))
                    prop.SetValueConverter(alsUtc);
    }

    private static DateTime ZuUtc(DateTime v) => v.Kind switch
    {
        DateTimeKind.Utc => v,
        DateTimeKind.Local => v.ToUniversalTime(),
        _ => DateTime.SpecifyKind(v, DateTimeKind.Utc)
    };
}
