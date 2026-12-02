#!/usr/bin/env bash
# shellcheck disable=SC1111
# =====================================================================
#  Verschlüsselte Sicherung der Klassenbuch-Datenbank (PostgreSQL, Linux) – Phase 5.1, ergänzt in PB-1b und EB-1b
#
#  Aufruf:
#    ./sicherung.sh                         neue Sicherung anlegen, alte nach Frist löschen
#    ./sicherung.sh --pruefen [DATEI]       neueste (bzw. die genannte) gpg-Sicherung in eine Testdatenbank
#                                           zurückspielen, Datensätze zählen, Testdatenbank wieder löschen
#    ./sicherung.sh --zurueckspielen DATEI  (PB-1b) die Datenbank durch den Stand einer gpg-Sicherung ersetzen –
#                                           nur bei angehaltener API (Testserver: „vertretung zurueckspielen“)
#    ./sicherung.sh --volltest KLARTEXT NAME
#    ./sicherung.sh --zurueckspielen-klartext KLARTEXT NAME
#                                           (EB-1b) wie --pruefen bzw. --zurueckspielen, aber mit einem Abzug, den root
#                                           schon mit dem privaten Schlüssel entschlüsselt hat („vertretung pruefen|
#                                           zurueckspielen … --schluessel <datei>“); NAME = Name der age-Sicherung.
#                                           Vermerkt .letzter-volltest. KLARTEXT löscht der Aufrufer.
#
#  Zwei Arten (EB-1b, Entscheidungen 179, 370, 397):
#    gpg  pg_dump (Format custom), symmetrisch verschlüsselt mit gpg (AES-256) und der Passphrase auf dem Server –
#         wie bisher; ohne die Passphrase ist sie wertlos (Passphrase getrennt vom Server aufbewahren).
#    age  nur, wenn SICHERUNG_EMPFAENGER gesetzt ist (öffentlicher Schlüssel „age1…“, von „vertretung sicherungsschluessel“):
#         pg_dump in eine private Datei → sofort in die Testdatenbank <db>_pruefung zurückspielen und zählen → erst dann
#         mit age für den öffentlichen Schlüssel verschlüsseln → Klartext mit shred löschen. Danach kann der Server die
#         Sicherung nicht mehr lesen; der private Schlüssel liegt nur offline (mit Kennwort). Scheitert der Test, wird
#         nicht verschlüsselt und „fehler“ vermerkt. Der Klartext liegt nur kurz im Sicherungsordner (700) – auf derselben
#         Platte wie die Datenbank selbst.
#    Rückweg-Sicherungen (397): Sicherungen mit Zusatz (vor-update-…, vor-zurueck-…, vor-rueckspielen, vor-echtbetrieb,
#         vor-probebetrieb) bleiben immer gpg – die Skripte müssen sie ohne den privaten Schlüssel sofort zurückspielen
#         können (gescheitertes Update mit Migration). Mit SICHERUNG_EMPFAENGER werden sie nach SICHERUNG_TAGE_RUECKWEG
#         (Standard 7) Tagen gelöscht, alle übrigen nach SICHERUNG_TAGE (Standard 30).
#
#  Einstellungen: Umgebungsvariablen oder eine Datei sicherung.conf (nicht ins Repo – steht in .gitignore).
#  Gesucht wird (PB-1b) in dieser Reihenfolge: Datei aus SICHERUNG_CONF, sicherung.conf neben diesem Skript,
#  /etc/vertretung/sicherung.conf (Testserver, von Betrieb/linux/installieren.sh angelegt). Beispiel:
#      PGHOST=localhost
#      PGPORT=5432
#      PGUSER=vertretung
#      PGDATABASE=vertretung
#      PGPASSFILE=/etc/vertretung/pgpass
#      SICHERUNG_ORDNER=/var/backups/vertretung
#      SICHERUNG_PASSPHRASE_DATEI=/etc/vertretung/sicherung-passphrase
#      SICHERUNG_TAGE=30
#      SICHERUNG_EMPFAENGER=age1…            (EB-1b; mehrere durch Leerzeichen getrennt; leer = nur gpg)
#      SICHERUNG_TAGE_RUECKWEG=7             (EB-1b; nur mit SICHERUNG_EMPFAENGER; 0 = wie SICHERUNG_TAGE)
#  Das Datenbankpasswort steht in ~/.pgpass bzw. in der Datei aus PGPASSFILE (Rechte 600) oder in PGPASSWORD.
#  Für den Test vor dem Verschlüsseln, --pruefen und --zurueckspielen braucht der Datenbankbenutzer das Recht CREATEDB und
#  muss Eigentümer der Datenbank sein. SICHERUNG_ZUSATZ (Buchstaben, Ziffern, Bindestriche) hängt einen Zusatz an den
#  Dateinamen an, z. B. „vor-update-3c6118d“ (Betrieb/linux/aktualisieren.sh).
#  Ausführen als Eigentümer des Sicherungsordners (Testserver: Benutzer „vertretung“ – „vertretung sicherung“).
#
#  Vermerke im Sicherungsordner (je eine Zeile, Felder durch Leerzeichen; Format: README, Abschnitt „Echtbetrieb und
#  Umstellung“ – liest die Seite „Betrieb“ der App und „vertretung status“):
#    .letzte-sicherung   <Sekunden> <ok|fehler> <Datei> <Bytes> <age|gpg> [<Konten> <Schüler> <Stunden>] – nur Sicherungen
#                        ohne Zusatz (die tägliche und „vertretung sicherung“); Zahlen nur bei age (aus dem Test)
#    .letzte-pruefung    <Sekunden> <ok|fehler> <Datei> – jeder Lauf von --pruefen (PB-E Befund 8)
#    .letzter-volltest   <Sekunden> <ok|fehler> <Datei> – --volltest und --zurueckspielen-klartext (EB-1b)
#  Mit SICHERUNG_EMPFAENGER prüft --pruefen ohne Datei nichts (jede Sicherung wurde vor dem Verschlüsseln getestet; der
#  monatliche Timer meldet „übersprungen“ und vermerkt nichts).
#
#  Zeitplan: auf dem Testserver systemd-Timer (Betrieb/linux/vertretung-sicherung.timer, täglich 01:30;
#  vertretung-pruefung.timer, monatlich --pruefen). Ohne systemd z. B. per crontab des sichernden Benutzers:
#      30 1 * * * /pfad/zu/sicherung.sh >> /var/log/vertretung-sicherung.log 2>&1
#  Rücksicherung im Ernstfall: --zurueckspielen bzw. README, Abschnitt „Sicherung und Rücksicherung“.
# =====================================================================
set -euo pipefail
umask 077

SKRIPTORDNER="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
if [[ -n "${SICHERUNG_CONF:-}" ]]; then
    [[ -r "$SICHERUNG_CONF" ]] || { echo "FEHLER: Einstellungsdatei $SICHERUNG_CONF (SICHERUNG_CONF) ist nicht lesbar." >&2; exit 1; }
    EINSTELLUNGSDATEI="$SICHERUNG_CONF"
elif [[ -f "$SKRIPTORDNER/sicherung.conf" ]]; then
    EINSTELLUNGSDATEI="$SKRIPTORDNER/sicherung.conf"
elif [[ -f /etc/vertretung/sicherung.conf ]]; then
    EINSTELLUNGSDATEI=/etc/vertretung/sicherung.conf
else
    EINSTELLUNGSDATEI=""
fi
if [[ -n "$EINSTELLUNGSDATEI" ]]; then
    set -a
    # Die Datei wechselt je Server (nur Zuweisungen NAME=wert) – shellcheck kann ihr nicht folgen.
    # shellcheck source=/dev/null
    . "$EINSTELLUNGSDATEI"
    set +a
fi

export PGDATABASE="${PGDATABASE:-vertretung}"
ORDNER="${SICHERUNG_ORDNER:-/var/backups/vertretung}"
PASSPHRASE_DATEI="${SICHERUNG_PASSPHRASE_DATEI:-}"
TAGE="${SICHERUNG_TAGE:-30}"
TAGE_RUECKWEG="${SICHERUNG_TAGE_RUECKWEG:-7}"
EMPFAENGER="${SICHERUNG_EMPFAENGER:-}"
ZUSATZ="${SICHERUNG_ZUSATZ:-}"
PRUEFDB="${PGDATABASE}_pruefung"

fehler() { echo "$(date '+%F %T') FEHLER: $*" >&2; exit 1; }
info()   { echo "$(date '+%F %T') $*"; }

# PB-1b: eine Aufräum-Falle für alle Fälle (halbe Sicherung, entpackte Kopie, Testdatenbank, gpg-Ordner).
# EB-1b: dazu der Klartext des age-Wegs (mit shred) und der Vermerk „fehler“, wenn eine Sicherung bzw. ein Volltest scheitert.
AUFRAEUMEN=()
KLARTEXTE=()
DB_LOESCHEN=""
GPG_TMP=""
PRUEFUNG_DATEI=""   # PB-E Befund 8: Sicherung, die --pruefen gerade testet (scheitert der Test, vermerkt die Falle „fehler“)
SICHERUNG_ZIEL=""   # EB-1b: Sicherung, die gerade entsteht (scheitert sie, vermerkt die Falle .letzte-sicherung „fehler“)
SICHERUNG_ART=""
VOLLTEST_NAME=""    # EB-1b: age-Sicherung, deren Klartext gerade zurückgespielt wird (Falle: .letzter-volltest „fehler“)
aufraeumen() {
    local rc=$?
    if [[ -n "$PRUEFUNG_DATEI" && $rc -ne 0 ]]; then pruefung_vermerken fehler "$PRUEFUNG_DATEI"; fi
    if [[ -n "$SICHERUNG_ZIEL" && $rc -ne 0 ]]; then vermerken .letzte-sicherung fehler "$(basename "$SICHERUNG_ZIEL")" 0 "$SICHERUNG_ART"; fi
    if [[ -n "$VOLLTEST_NAME" && $rc -ne 0 ]]; then vermerken .letzter-volltest fehler "$VOLLTEST_NAME"; fi
    if [[ -n "$DB_LOESCHEN" ]]; then dropdb --if-exists "$DB_LOESCHEN" >/dev/null 2>&1 || true; fi
    if [[ -n "$GPG_TMP" ]] && command -v gpgconf >/dev/null; then
        gpgconf --homedir "$GPG_TMP" --kill gpg-agent >/dev/null 2>&1 || true
    fi
    local p
    for p in "${KLARTEXTE[@]}"; do
        if [[ -f "$p" ]]; then shred -u -- "$p" 2>/dev/null || rm -f -- "$p"; fi
    done
    for p in "${AUFRAEUMEN[@]}"; do rm -rf -- "$p"; done
    exit "$rc"
}
trap aufraeumen EXIT

for prog in pg_dump pg_restore psql createdb dropdb gpg flock shred; do
    command -v "$prog" >/dev/null || fehler "$prog fehlt (Pakete postgresql-client, gnupg und util-linux installieren)."
done
[[ "$TAGE" =~ ^[0-9]+$ ]] || fehler "SICHERUNG_TAGE muss eine Zahl sein."
[[ "$TAGE_RUECKWEG" =~ ^[0-9]+$ ]] || fehler "SICHERUNG_TAGE_RUECKWEG muss eine Zahl sein."
# Der Name steht in SQL-Befehlen (Umbenennen beim Zurückspielen) – nur einfache Zeichen.
[[ "$PGDATABASE" =~ ^[A-Za-z0-9_]{1,50}$ ]] || fehler "PGDATABASE darf nur Buchstaben, Ziffern und _ enthalten."
[[ "$ZUSATZ" =~ ^[A-Za-z0-9-]{0,40}$ ]] || fehler "SICHERUNG_ZUSATZ darf nur Buchstaben, Ziffern und Bindestriche enthalten (höchstens 40)."

# EB-1b: öffentliche Schlüssel (age, X25519: „age1“ + 58 Zeichen bech32) – mehrere durch Leerzeichen getrennt
EMPF_ARGS=()
EMPF_LISTE=()
read -r -a EMPF_LISTE <<<"$EMPFAENGER" || true
if (( ${#EMPF_LISTE[@]} > 0 )); then
    for e in "${EMPF_LISTE[@]}"; do
        [[ "$e" =~ ^age1[qpzry9x8gf2tvdw0s3jn54khce6mua7l]{58}$ ]] \
            || fehler "SICHERUNG_EMPFAENGER enthält keinen gültigen öffentlichen Schlüssel von age („${e:0:12}…“) – neu: vertretung sicherungsschluessel."
        EMPF_ARGS+=(-r "$e")
    done
    command -v age >/dev/null || fehler "age fehlt (Paket age installieren: apt-get install age)."
else
    EMPFAENGER=""
fi

# gpg erst, wenn er gebraucht wird (die tägliche age-Sicherung braucht keine Passphrase)
GPG=()
gpg_vorbereiten() {
    if (( ${#GPG[@]} > 0 )); then return 0; fi
    [[ -n "$PASSPHRASE_DATEI" ]] || fehler "SICHERUNG_PASSPHRASE_DATEI ist nicht gesetzt."
    [[ -r "$PASSPHRASE_DATEI" ]] || fehler "Passphrase-Datei $PASSPHRASE_DATEI ist nicht lesbar."
    [[ -s "$PASSPHRASE_DATEI" ]] || fehler "Passphrase-Datei $PASSPHRASE_DATEI ist leer."
    # PB-1b: eigener, leerer gpg-Ordner je Lauf (der Dienstbenutzer braucht kein ~/.gnupg).
    GPG_TMP=$(mktemp -d)
    AUFRAEUMEN+=("$GPG_TMP")
    export GNUPGHOME="$GPG_TMP"
    GPG=(gpg --batch --yes --quiet --pinentry-mode loopback --passphrase-file "$PASSPHRASE_DATEI")
}

# PB-1b: Sicherungsordner gehört dem, der sichert; nie zwei Läufe gleichzeitig (Timer und Update).
mkdir -p "$ORDNER"
[[ -O "$ORDNER" ]] || fehler "Der Ordner $ORDNER gehört nicht $(id -un) – bitte als dessen Eigentümer ausführen (Testserver: „vertretung sicherung“)."
exec 9>>"$ORDNER/.sicherung.sperre"
if ! flock -n 9; then
    info "Eine andere Sicherung bzw. Prüfung läuft gerade – warte (höchstens 30 Minuten) …"
    flock -w 1800 9 || fehler "Die andere Sicherung läuft seit über 30 Minuten – bitte nachsehen."
fi

# Vermerk schreiben: vermerken NAME FELD… → eine Zeile „<Sekunden seit 1970> FELD…“ in $ORDNER/NAME (für die Seite „Betrieb“
# der App und „vertretung status“). Ein Fehler beim Vermerken bricht nichts ab.
vermerken() {
    local datei="$ORDNER/$1" tmp
    shift
    tmp=$(mktemp "$datei.XXXXXX" 2>/dev/null) || return 0
    if printf '%s %s\n' "$(date +%s)" "$*" > "$tmp" && mv -f "$tmp" "$datei"; then
        return 0
    fi
    rm -f -- "$tmp"
    return 0
}

# PB-E Befund 8: letzten Rücksicherungstest vermerken – „<Sekunden> ok|fehler <Dateiname>“ in $ORDNER/.letzte-pruefung
pruefung_vermerken() {   # $1 = ok|fehler, $2 = Sicherung
    vermerken .letzte-pruefung "$1" "$(basename "$2")"
}

entschluesseln() {   # $1 = Sicherung (gpg), $2 = Ziel
    gpg_vorbereiten
    "${GPG[@]}" --decrypt --output "$2" "$1" \
        || fehler "Entschlüsseln fehlgeschlagen – falsche Passphrase oder beschädigte Datei ($1)."
}

neueste_sicherung() {   # neueste gpg-Sicherung (age-Sicherungen kann nur der private Schlüssel öffnen)
    ls -1t "$ORDNER"/"${PGDATABASE}"_*.dump.gpg 2>/dev/null | head -n 1 || true
}

# zaehlen DB – zeigt die Datensätze je Tabelle (stderr) und setzt ZAHL_KONTEN, ZAHL_SCHUELER, ZAHL_STUNDEN (fehlt eine
# Tabelle: 0). Nicht in einer Unter-Shell aufrufen (die Werte gingen verloren).
ZAHL_KONTEN=0; ZAHL_SCHUELER=0; ZAHL_STUNDEN=0
zaehlen() {
    local tabelle anzahl
    ZAHL_KONTEN=0; ZAHL_SCHUELER=0; ZAHL_STUNDEN=0
    for tabelle in Benutzer Schueler Lerngruppen KlassenbuchLektionen Anwesenheiten KlassenbuchEintraege GrundplanVersionen; do
        if anzahl=$(psql --dbname="$1" -Atqc "SELECT count(*) FROM \"$tabelle\"" 2>/dev/null) && [[ "$anzahl" =~ ^[0-9]+$ ]]; then
            printf '  %-22s %s\n' "$tabelle" "$anzahl" >&2
            case "$tabelle" in
                Benutzer)             ZAHL_KONTEN="$anzahl" ;;
                Schueler)             ZAHL_SCHUELER="$anzahl" ;;
                KlassenbuchLektionen) ZAHL_STUNDEN="$anzahl" ;;
            esac
        else
            printf '  %-22s %s\n' "$tabelle" "(Tabelle fehlt)" >&2
        fi
    done
    return 0
}

# einspielen_pruefdb ABZUG – Abzug (pg_dump custom, Klartext) in die Testdatenbank spielen und zählen; ohne Konten: Fehler.
# Die Testdatenbank löscht die Falle am Ende.
einspielen_pruefdb() {
    DB_LOESCHEN="$PRUEFDB"
    dropdb --if-exists "$PRUEFDB" 2>/dev/null || fehler "Die alte Testdatenbank $PRUEFDB lässt sich nicht löschen."
    createdb "$PRUEFDB" || fehler "createdb meldet einen Fehler – hat $PGUSER das Recht CREATEDB?"
    pg_restore --no-owner --no-privileges --exit-on-error --dbname="$PRUEFDB" "$1" \
        || fehler "pg_restore meldet einen Fehler – die Sicherung ist unvollständig oder passt nicht."
    info "Zurückgespielt in $PRUEFDB. Datensätze:"
    zaehlen "$PRUEFDB"
    (( ZAHL_KONTEN > 0 )) || fehler "Die Rücksicherung enthält keine Konten – Sicherung unbrauchbar?"
}

fristen() {   # alte Sicherungen löschen (beide Arten); Rückweg-Sicherungen mit age-Schlüssel früher (397)
    local alt
    if [[ -n "$EMPFAENGER" ]] && (( TAGE_RUECKWEG > 0 )); then
        alt=$(find "$ORDNER" -maxdepth 1 -name "${PGDATABASE}_*_vor-*.dump.gpg" -mtime +"$TAGE_RUECKWEG" -print -delete | wc -l)
        if (( alt > 0 )); then info "$alt Rückweg-Sicherung(en) (gpg) älter als $TAGE_RUECKWEG Tage gelöscht."; fi
    fi
    if (( TAGE > 0 )); then
        alt=$(find "$ORDNER" -maxdepth 1 \( -name "${PGDATABASE}_*.dump.gpg" -o -name "${PGDATABASE}_*.dump.age" \) \
            -mtime +"$TAGE" -print -delete | wc -l)
        if (( alt > 0 )); then info "$alt Sicherung(en) älter als $TAGE Tage gelöscht."; fi
    fi
    return 0
}

sichern_gpg() {
    local ziel teil
    gpg_vorbereiten
    ziel="$ORDNER/${PGDATABASE}_$(date '+%Y-%m-%d_%H%M%S')${ZUSATZ:+_$ZUSATZ}.dump.gpg"
    [[ ! -e "$ziel" ]] || fehler "$ziel gibt es schon – bitte in einer Sekunde noch einmal."
    if [[ -z "$ZUSATZ" ]]; then SICHERUNG_ZIEL="$ziel"; SICHERUNG_ART=gpg; fi
    teil="$ziel.teil"
    AUFRAEUMEN+=("$teil")
    # pipefail: Bricht pg_dump ab, scheitert die ganze Zeile – es bleibt keine halbe Sicherung.
    pg_dump --format=custom --no-owner --no-privileges \
        | "${GPG[@]}" --symmetric --cipher-algo AES256 --output "$teil"
    mv "$teil" "$ziel"
    if [[ -z "$ZUSATZ" ]]; then
        vermerken .letzte-sicherung ok "$(basename "$ziel")" "$(stat -c %s "$ziel")" gpg
        SICHERUNG_ZIEL=""
    fi
    info "Sicherung angelegt: $ziel ($(du -h "$ziel" | cut -f1))"
}

# EB-1b (179, 370): Abzug → Test in der Testdatenbank → age → shred. Scheitert der Test, gibt es keine Sicherung und den
# Vermerk „fehler“ (Falle).
sichern_age() {
    local ziel teil klar
    ziel="$ORDNER/${PGDATABASE}_$(date '+%Y-%m-%d_%H%M%S').dump.age"
    [[ ! -e "$ziel" ]] || fehler "$ziel gibt es schon – bitte in einer Sekunde noch einmal."
    SICHERUNG_ZIEL="$ziel"; SICHERUNG_ART=age
    # Reste eines abgebrochenen Laufs (Absturz, Neustart des Servers) – die Sperre hält, es läuft also kein anderer
    for klar in "$ORDNER"/.klartext.*; do
        if [[ -f "$klar" ]]; then shred -u -- "$klar" 2>/dev/null || rm -f -- "$klar"; fi
    done
    klar=$(mktemp "$ORDNER/.klartext.XXXXXX")
    KLARTEXTE+=("$klar")
    pg_dump --format=custom --no-owner --no-privileges --file="$klar" \
        || fehler "pg_dump meldet einen Fehler – keine Sicherung."
    info "Abzug erstellt ($(du -h "$klar" | cut -f1)) – Test vor dem Verschlüsseln: Rücksicherung in $PRUEFDB"
    einspielen_pruefdb "$klar"
    teil="$ziel.teil"
    AUFRAEUMEN+=("$teil")
    age "${EMPF_ARGS[@]}" -o "$teil" "$klar" || fehler "age meldet einen Fehler – keine Sicherung."
    shred -u -- "$klar" || rm -f -- "$klar"
    mv "$teil" "$ziel"
    vermerken .letzte-sicherung ok "$(basename "$ziel")" "$(stat -c %s "$ziel")" age "$ZAHL_KONTEN" "$ZAHL_SCHUELER" "$ZAHL_STUNDEN"
    SICHERUNG_ZIEL=""
    info "Sicherung angelegt: $ziel ($(du -h "$ziel" | cut -f1); age – vor dem Verschlüsseln geprüft: $ZAHL_KONTEN Konten, $ZAHL_SCHUELER Schüler, $ZAHL_STUNDEN Stunden)"
}

sichern() {
    # Rückweg-Sicherungen (mit Zusatz) bleiben gpg (397); sonst age, wenn ein öffentlicher Schlüssel eingetragen ist.
    if [[ -n "$EMPFAENGER" && -z "$ZUSATZ" ]]; then sichern_age; else sichern_gpg; fi
    fristen
}

pruefen() {
    local datei="${1:-}"
    if [[ -z "$datei" && -n "$EMPFAENGER" ]]; then
        info "Prüfung übersprungen – jede Sicherung wird vor dem Verschlüsseln mit age getestet; der Server kann sie danach nicht"
        info "mehr lesen. Volltest mit dem privaten Schlüssel: vertretung pruefen --schluessel <datei>"
        return 0
    fi
    [[ -n "$datei" ]] || datei=$(neueste_sicherung)
    [[ -n "$datei" ]] || fehler "Keine Sicherung in $ORDNER gefunden."
    [[ -f "$datei" ]] || fehler "Die Sicherung $datei gibt es nicht."
    if [[ "$datei" == *.age ]]; then
        fehler "$(basename "$datei") ist mit age verschlüsselt – lesen kann sie nur der private Schlüssel: vertretung pruefen $(basename "$datei") --schluessel <datei>"
    fi
    info "Prüfe $datei"
    PRUEFUNG_DATEI="$datei"

    local tmp
    tmp=$(mktemp -d)
    AUFRAEUMEN+=("$tmp")
    entschluesseln "$datei" "$tmp/sicherung.dump"
    einspielen_pruefdb "$tmp/sicherung.dump"
    pruefung_vermerken ok "$datei"
    PRUEFUNG_DATEI=""
    info "Rücksicherungstest in Ordnung. Testdatenbank wird gelöscht."
}

# EB-1b: Volltest – root hat die age-Sicherung mit dem privaten Schlüssel entschlüsselt (KLARTEXT); hier wie --pruefen.
volltest() {
    local klar="${1:-}" name="${2:-}"
    [[ -n "$klar" && -n "$name" ]] || fehler "Aufruf: sicherung.sh --volltest KLARTEXT NAME"
    [[ -f "$klar" && -r "$klar" ]] || fehler "Der entschlüsselte Abzug $klar ist nicht lesbar."
    name=$(basename "$name")
    info "Volltest mit dem privaten Schlüssel: $name"
    VOLLTEST_NAME="$name"
    einspielen_pruefdb "$klar"
    vermerken .letzter-volltest ok "$name"
    VOLLTEST_NAME=""
    info "Volltest in Ordnung – die Sicherung lässt sich mit dem privaten Schlüssel vollständig zurückspielen. Testdatenbank wird gelöscht."
}

# PB-1b: Datenbank durch den Stand einer Sicherung ersetzen. Erst in eine neue Datenbank zurückspielen und prüfen,
# dann tauschen (beide Umbenennungen in einem Schritt) – scheitert etwas vorher, bleibt die Datenbank, wie sie war.
# zurueckspielen_abzug ABZUG NAME – ABZUG = Klartext (pg_dump custom); NAME für die Meldungen
zurueckspielen_abzug() {
    local abzug="$1" name="$2"
    local neu="${PGDATABASE}_rueck" alt="${PGDATABASE}_vor_rueck"
    DB_LOESCHEN="$neu"
    dropdb --if-exists "$neu" 2>/dev/null || fehler "Die alte Datenbank $neu lässt sich nicht löschen."
    createdb "$neu" || fehler "createdb meldet einen Fehler – hat $PGUSER das Recht CREATEDB?"
    pg_restore --no-owner --no-privileges --exit-on-error --dbname="$neu" "$abzug" \
        || fehler "pg_restore meldet einen Fehler – die Datenbank $PGDATABASE bleibt unverändert."
    info "Zurückgespielt in $neu. Datensätze:"
    zaehlen "$neu"
    (( ZAHL_KONTEN > 0 )) || fehler "Die Sicherung enthält keine Konten – die Datenbank $PGDATABASE bleibt unverändert."

    local verbunden
    verbunden=$(psql --dbname=postgres -Atqc "SELECT count(*) FROM pg_stat_activity WHERE datname = '$PGDATABASE'") \
        || fehler "Die Verbindungen zu $PGDATABASE lassen sich nicht zählen."
    [[ "$verbunden" == "0" ]] || fehler "Mit $PGDATABASE sind noch $verbunden Verbindung(en) offen – erst die API anhalten (systemctl stop vertretung). Die Datenbank bleibt unverändert."

    dropdb --if-exists "$alt" 2>/dev/null || fehler "Die alte Datenbank $alt lässt sich nicht löschen."
    psql --dbname=postgres -v ON_ERROR_STOP=1 -qc \
        "ALTER DATABASE \"$PGDATABASE\" RENAME TO \"$alt\"; ALTER DATABASE \"$neu\" RENAME TO \"$PGDATABASE\";" \
        || fehler "Tauschen der Datenbanken fehlgeschlagen – $PGDATABASE ist unverändert, der zurückgespielte Stand liegt in $neu."
    DB_LOESCHEN="$alt"   # der ersetzte Stand wird am Ende gelöscht
    info "Datenbank $PGDATABASE ist jetzt auf dem Stand der Sicherung ($name)."
}

zurueckspielen() {
    local datei="${1:-}"
    [[ -n "$datei" ]] || fehler "Welche Sicherung? Aufruf: sicherung.sh --zurueckspielen DATEI"
    [[ -f "$datei" ]] || fehler "Die Sicherung $datei gibt es nicht."
    if [[ "$datei" == *.age ]]; then
        fehler "$(basename "$datei") ist mit age verschlüsselt – zurückspielen nur mit dem privaten Schlüssel: vertretung zurueckspielen $(basename "$datei") --schluessel <datei>"
    fi
    info "Spiele $datei nach $PGDATABASE zurück"
    local tmp
    tmp=$(mktemp -d)
    AUFRAEUMEN+=("$tmp")
    entschluesseln "$datei" "$tmp/sicherung.dump"
    zurueckspielen_abzug "$tmp/sicherung.dump" "$(basename "$datei")"
}

# EB-1b: zurückspielen mit einem Abzug, den root mit dem privaten Schlüssel entschlüsselt hat; zählt auch als Volltest.
zurueckspielen_klartext() {
    local klar="${1:-}" name="${2:-}"
    [[ -n "$klar" && -n "$name" ]] || fehler "Aufruf: sicherung.sh --zurueckspielen-klartext KLARTEXT NAME"
    [[ -f "$klar" && -r "$klar" ]] || fehler "Der entschlüsselte Abzug $klar ist nicht lesbar."
    name=$(basename "$name")
    info "Spiele $name (mit dem privaten Schlüssel entschlüsselt) nach $PGDATABASE zurück"
    zurueckspielen_abzug "$klar" "$name"
    vermerken .letzter-volltest ok "$name"
}

case "${1:-}" in
    "")                        sichern ;;
    --pruefen)                 pruefen "${2:-}" ;;
    --zurueckspielen)          zurueckspielen "${2:-}" ;;
    --volltest)                volltest "${2:-}" "${3:-}" ;;
    --zurueckspielen-klartext) zurueckspielen_klartext "${2:-}" "${3:-}" ;;
    *)                         fehler "Unbekannte Angabe „$1“. Aufruf: sicherung.sh [--pruefen [DATEI] | --zurueckspielen DATEI | --volltest KLARTEXT NAME | --zurueckspielen-klartext KLARTEXT NAME]" ;;
esac
