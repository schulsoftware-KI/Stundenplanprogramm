-- EB-1a: Zahlen vor und nach "Probedaten entfernen" bzw. nach dem Import (Produktionstest, nur erfundene Namen).
-- Aufruf: psql.exe -h localhost -U vertretung -d vertretung_wb -f .\pruefungen\api\EB-1_zaehlen.sql
SELECT (SELECT COUNT(*) FROM "Schueler") AS schueler,
       (SELECT COUNT(*) FROM "Benutzer") AS konten,
       (SELECT COUNT(*) FROM "Benutzer" WHERE "Rolle" = 0) AS admins,
       (SELECT COUNT(*) FROM "Benutzer" WHERE "Rolle" = 0 AND "ZweiterFaktorSeit" IS NOT NULL) AS admins_mit_faktor,
       (SELECT COUNT(*) FROM "Lerngruppen") AS lerngruppen,
       (SELECT COUNT(*) FROM "GrundplanVersionen") AS grundplaene,
       (SELECT COUNT(*) FROM "Kalender") AS kalender,
       (SELECT COUNT(*) FROM "Tage") AS vertretungstage,
       (SELECT COUNT(*) FROM "SchildImportProtokolle") AS importe,
       (SELECT COUNT(*) FROM "KontoProtokolle") AS kontoprotokoll,
       (SELECT COUNT(*) FROM "Einstellungen") AS einstellungen,
       (SELECT COUNT(*) FROM "EinstellungsProtokolle") AS einstellungsprotokoll;
SELECT "Id", "Vorname", "Stufe", "VolljaehrigAb", "IstPseudo" FROM "Schueler" ORDER BY "Id";
SELECT "Schluessel", "GeaendertVon" FROM "Einstellungen" WHERE "Schluessel" LIKE 'Umstellung.%' ORDER BY "Schluessel";
