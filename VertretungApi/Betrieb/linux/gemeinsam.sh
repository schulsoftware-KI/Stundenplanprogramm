# shellcheck shell=bash disable=SC1111
# =====================================================================
#  Vertretung – gemeinsame Teile der Linux-Skripte (Testserver, PB-1b)
#
#  Wird von installieren.sh, aktualisieren.sh und dem Befehl „vertretung“ eingelesen – nicht direkt starten.
#  Hinweis zu shellcheck (PB-E Befund 13): SC1111 ist für die ganze Datei aus – die deutschen Anführungszeichen in den Meldungen
#  sind gewollt. Variablen, die nur die einbindenden Skripte lesen, tragen je eine Direktive gegen SC2034.
#  Prüfen: shellcheck -S warning -x /opt/vertretung/aktuell/betrieb/*.sh /opt/vertretung/aktuell/betrieb/vertretung
#  Aufbau auf dem Server (Entscheidungen 300, 312–317):
#    /opt/vertretung/quelle                Klon des öffentlichen Repos (root; nur VertretungApi, ohne alte Inhalte) –
#                                          nur beim Bezug „Quelle“ (Bau auf dem Server, für Tests)
#    /opt/vertretung/versionen/<zeit>_<c>  Version: app/ (Programm), betrieb/ (Skripte und Units aus demselben Commit),
#                                          COMMIT, MIGRATIONEN, STAND, FERTIG; beim Bezug „Paket“ (PK) zusätzlich VERSION
#                                          (Name des Releases, z. B. v0.9.0) – die letzten 3 Versionen bleiben
#    /opt/vertretung/aktuell               Verweis auf die laufende Version
#    /etc/vertretung/                      appsettings.Production.json, sicherung.conf, sicherung-passphrase, adresse,
#                                          zweig (EB-1b), kanal, paketquelle (PK; root:vertretung, 640), pgpass (vertretung, 600)
#    /var/backups/vertretung               Sicherungen (vertretung, 700) mit den Vermerken .letzte-sicherung,
#                                          .letzte-pruefung, .letzter-volltest (EB-1b; Seite „Betrieb“ der App)
#    /var/lib/vertretung, …-bau            Heimordner von Dienst- und Bau-Benutzer (700)
#    /usr/local/bin/vertretung             Verweis auf aktuell/betrieb/vertretung
#  Bezug (PK, Entscheidung 421): Schulen bekommen fertige Pakete (Release auf GitHub mit SHA256SUMS, gebaut vom Workflow
#  .github/workflows/serverpaket.yml); der Server baut dann nichts. Der Bau aus dem Quellcode bleibt für Tests.
#  Sicherheit (Quelle): root holt den Quelltext; gebaut wird als „vertretung-bau“ in dessen eigenem Ordner; root übernimmt
#  nur das fertige Programm. Skripte und Units, die root ausführt, kommen nie aus dem Ordner des Bau-Benutzers.
#  Sicherheit (Paket): Prüfsumme aus SHA256SUMS desselben Releases; im Archiv nur Dateien und Ordner unter einem Ordner.
# =====================================================================

# Prüfstand im Chat: PRUEF_WURZEL legt alle Pfade unter einen Testordner. Auf dem Server ist es leer.
WURZEL="${PRUEF_WURZEL:-}"

REPO_URL="https://github.com/schulsoftware-KI/Stundenplanprogramm.git"
if [[ -n "$WURZEL" && -n "${PRUEF_REPO:-}" ]]; then REPO_URL="$PRUEF_REPO"; fi

OPT="$WURZEL/opt/vertretung"
QUELLE="$OPT/quelle"
VERSIONEN="$OPT/versionen"
AKTUELL="$OPT/aktuell"
BAU_LOG="$OPT/bau.log"
ETC="$WURZEL/etc/vertretung"
EINSTELLUNGEN="$ETC/appsettings.Production.json"
SICHERUNG_CONF="$ETC/sicherung.conf"
# Die Direktiven gegen SC2034 (hier und unten) stehen bei Variablen, die nur die einbindenden Skripte lesen.
# shellcheck disable=SC2034
PASSPHRASE="$ETC/sicherung-passphrase"
# shellcheck disable=SC2034
PGPASS="$ETC/pgpass"
# shellcheck disable=SC2034
ADRESSDATEI="$ETC/adresse"
SICHERUNGEN="$WURZEL/var/backups/vertretung"
# Letzter Rücksicherungstest – schreibt sicherung.sh --pruefen (Timer und „vertretung pruefen“, PB-E Befund 8)
# shellcheck disable=SC2034
PRUEFVERMERK="$SICHERUNGEN/.letzte-pruefung"
DIENST_HEIM="$WURZEL/var/lib/vertretung"
BAU_HEIM="$WURZEL/var/lib/vertretung-bau"
SYSTEMD_ORDNER="$WURZEL/etc/systemd/system"
BEFEHL="$WURZEL/usr/local/bin/vertretung"
# shellcheck disable=SC2034
CADDYFILE="$WURZEL/etc/caddy/Caddyfile"
SPERRORDNER="$WURZEL/run/lock"
# EB-1b (341, 376): Zweig, dem der Server folgt (Installieren, Aktualisieren) – eine Zeile; fehlt die Datei, gilt master
# (Server 1 und die Vorabversion ändern sich nicht). Die Seite „Betrieb“ der App liest sie ebenfalls.
ZWEIGDATEI="$ETC/zweig"
# PK (421–424): Pakete – Kanal (stabil = nur Releases ohne Bindestrich, vorab = auch Vorab-Releases wie v0.9.0-wb.1) und
# Quelle der Pakete (Standard: Releases des Repos auf GitHub; sonst eine Adresse mit derselben Ordnung <quelle>/<version>/…
# und den Dateien <quelle>/stabil.txt bzw. vorab.txt mit dem Namen des neuesten Pakets).
KANALDATEI="$ETC/kanal"
PAKETQUELLE_DATEI="$ETC/paketquelle"
PAKETQUELLE_STANDARD="https://github.com/schulsoftware-KI/Stundenplanprogramm/releases/download"
PAKET_MUSTER='^v[0-9]{1,4}\.[0-9]{1,4}\.[0-9]{1,4}(-[0-9A-Za-z][0-9A-Za-z.-]{0,40})?$'
# Vermerke der Sicherung (sicherung.sh): Sicherung, Volltest mit dem privaten Schlüssel (liest „vertretung status“)
# shellcheck disable=SC2034
SICHERUNGSVERMERK="$SICHERUNGEN/.letzte-sicherung"
# shellcheck disable=SC2034
VOLLTESTVERMERK="$SICHERUNGEN/.letzter-volltest"

DIENST="vertretung.service"
DIENST_BENUTZER="vertretung"
BAU_BENUTZER="vertretung-bau"
DB_NAME="vertretung"
# shellcheck disable=SC2034
DB_ROLLE="vertretung"
PG_VERSION=17
if [[ -n "$WURZEL" ]]; then PG_VERSION="${PRUEF_PG_VERSION:-17}"; fi   # Prüfstand: PostgreSQL 16 im Chat
API_LOKAL="http://127.0.0.1:5080"
VERSIONEN_BEHALTEN=3
EINHEITEN=(vertretung.service vertretung-sicherung.service vertretung-sicherung.timer
           vertretung-pruefung.service vertretung-pruefung.timer)

# zweig_gueltig NAME → 0 = als Zweig erlaubt (Buchstaben, Ziffern, . _ - /; Regeln von git check-ref-format)
zweig_gueltig() {
    if [[ ! "$1" =~ ^[A-Za-z0-9][A-Za-z0-9._/-]{0,99}$ || "$1" == *..* || "$1" == */ || "$1" == *//* || "$1" == *.lock ]]; then
        return 1
    fi
    if command -v git >/dev/null && ! git check-ref-format --branch "$1" >/dev/null 2>&1; then
        return 1
    fi
    return 0
}

REPO_ZWEIG="master"
if [[ -s "$ZWEIGDATEI" ]]; then
    IFS= read -r REPO_ZWEIG < "$ZWEIGDATEI" || true
    REPO_ZWEIG="${REPO_ZWEIG%"${REPO_ZWEIG##*[![:space:]]}"}"   # Leerzeichen am Ende (CRLF) weg; innen bleiben sie ungültig
    if ! zweig_gueltig "$REPO_ZWEIG"; then
        printf 'FEHLER: In %s steht kein gültiger Zweig („%s“) – erlaubt: Buchstaben, Ziffern, . _ - /\n' "$ZWEIGDATEI" "$REPO_ZWEIG" >&2
        exit 1
    fi
fi

export LC_ALL=C.UTF-8
export DEBIAN_FRONTEND=noninteractive
export NEEDRESTART_SUSPEND=1   # needrestart soll während der Skripte nicht nachfragen

# ---------------------------------------------------------------------
#  Ausgabe und Fragen
# ---------------------------------------------------------------------
if [[ -t 1 ]]; then
    FETT=$'\e[1m'; ROT=$'\e[31m'; GRUEN=$'\e[32m'; GELB=$'\e[33m'; NORMAL=$'\e[0m'
else
    FETT=""; ROT=""; GRUEN=""; GELB=""; NORMAL=""
fi
schritt() { printf '\n%s== %s ==%s\n' "$FETT" "$*" "$NORMAL"; }
info()    { printf '   %s\n' "$*"; }
ok()      { printf '   %s✓%s %s\n' "$GRUEN" "$NORMAL" "$*"; }
warnung() { printf '   %s!%s %s\n' "$GELB" "$NORMAL" "$*" >&2; }
fehler()  { printf '\n%sFEHLER:%s %s\n' "$ROT" "$NORMAL" "$*" >&2; exit 1; }

# frage_jn "Frage" j|n  → 0 = ja. Ohne Eingabe (Enter bzw. keine Eingabe möglich) gilt der Standard.
frage_jn() {
    local antwort standard="${2:-n}" hinweis="j/N"
    [[ "$standard" == j ]] && hinweis="J/n"
    while true; do
        printf '   %s [%s] ' "$1" "$hinweis"
        if ! read -r antwort; then antwort=""; echo; fi
        case "${antwort,,}" in
            "")             [[ "$standard" == j ]]; return ;;
            j|ja|y|yes)     return 0 ;;
            n|nein|no)      return 1 ;;
            *)              echo "   Bitte j oder n eingeben." ;;
        esac
    done
}

# eingabe "Text" "Vorschlag" → Antwort (bzw. Vorschlag bei leerer Eingabe) auf stdout
eingabe() {
    local antwort
    printf '   %s [%s] ' "$1" "$2" >&2
    if ! read -r antwort; then antwort=""; echo >&2; fi
    printf '%s' "${antwort:-$2}"
}

pruefe_root() {
    [[ $EUID -eq 0 ]] || fehler "Bitte als root ausführen (im Browser-Terminal von Hostinger ist man root; sonst mit sudo)."
}

# Ein Vorgang zur Zeit (Installieren, Aktualisieren, Zurück, Neustart, Zurückspielen).
sperren() {
    mkdir -p "$SPERRORDNER"
    exec 8>"$SPERRORDNER/vertretung-betrieb.sperre"
    flock -n 8 || fehler "Es läuft schon ein anderer Vorgang (Installieren, Aktualisieren, Zurückspielen …) – bitte warten und dann noch einmal."
}

# Befehl als anderer Benutzer – ohne die Sperre (fd 8) weiterzugeben, im Ordner ALS_ORDNER (Standard /, damit z. B.
# psql nicht über /root stolpert).
als_benutzer() {
    local wer="$1"; shift
    ( cd "${ALS_ORDNER:-/}" && runuser -u "$wer" -- "$@" 8>&- 9>&- )
}
als_dienst() { als_benutzer "$DIENST_BENUTZER" "$@"; }

# ---------------------------------------------------------------------
#  Zufall, Dateien, JSON
# ---------------------------------------------------------------------

# zufall N → N zufällige Buchstaben und Ziffern (Python „secrets“, keine Sonderzeichen – passt in jede Datei)
zufall() {
    python3 -c 'import secrets,string,sys
a = string.ascii_letters + string.digits
print("".join(secrets.choice(a) for _ in range(int(sys.argv[1]))))' "$1"
}

# Passphrase der Sicherung: 5 Gruppen zu 6 Zeichen mit Bindestrichen (gut abzuschreiben, 34 Zeichen)
passphrase_erzeugen() {
    python3 -c 'import secrets,string
a = string.ascii_letters + string.digits
print("-".join("".join(secrets.choice(a) for _ in range(6)) for _ in range(5)))'
}

# datei_setzen ZIEL RECHTE EIGENTÜMER < Inhalt → 0 = geschrieben (neu oder geändert), 1 = war schon so.
# Immer in „if“ bzw. mit „||“ aufrufen (set -e).
datei_setzen() {
    local ziel="$1" rechte="$2" eigentuemer="$3" tmp
    mkdir -p "$(dirname "$ziel")"
    tmp=$(mktemp "$ziel.XXXXXX")
    cat > "$tmp"
    if [[ -f "$ziel" ]] && cmp -s "$tmp" "$ziel"; then
        rm -f "$tmp"
        chmod "$rechte" "$ziel"; chown "$eigentuemer" "$ziel"
        return 1
    fi
    chmod "$rechte" "$tmp"; chown "$eigentuemer" "$tmp"
    mv -f "$tmp" "$ziel"
    return 0
}

# GEAENDERT sammelt, was ein Lauf verändert hat (Zusammenfassung am Ende).
GEAENDERT=()
geaendert() { GEAENDERT+=("$*"); ok "$*"; }

# json_wert DATEI Abschnitt:Schlüssel → Wert (true/false klein) bzw. Rückgabe 1 (fehlt) / 2 (kein JSON)
json_wert() {
    python3 - "$1" "$2" <<'PY'
import json, sys
try:
    with open(sys.argv[1], encoding="utf-8-sig") as f:
        d = json.load(f)
except Exception:
    sys.exit(2)
for teil in sys.argv[2].split(":"):
    # ASP.NET unterscheidet bei Schlüsseln nicht zwischen groß und klein
    if not isinstance(d, dict):
        sys.exit(1)
    k = next((x for x in d if x.lower() == teil.lower()), None)
    if k is None:
        sys.exit(1)
    d = d[k]
if isinstance(d, bool):
    print("true" if d else "false")
elif isinstance(d, (dict, list)):
    print(json.dumps(d, ensure_ascii=False))
elif d is None:
    print("")
else:
    print(d)
PY
}

# json_setzen DATEI Abschnitt:Schlüssel – setzt den Wert aus der Umgebungsvariable JSON_WERT (nicht in der
# Befehlszeile: kann ein Passwort sein); die übrigen Einträge bleiben. Rückgabe 1 = Datei ist kein reines JSON.
# EB-1b: JSON_TYP=bool schreibt true/false als Wahrheitswert (Betrieb:Probebetrieb), sonst als Text.
json_setzen() {
    local tmp
    tmp=$(mktemp "$1.XXXXXX")
    if ! python3 - "$1" "$tmp" "$2" <<'PY2'
import json, os, sys
quelle, ziel, pfad = sys.argv[1:4]
with open(quelle, encoding="utf-8-sig") as f:
    d = json.load(f)
teile = pfad.split(":")
knoten = d
for teil in teile[:-1]:
    k = next((x for x in knoten if x.lower() == teil.lower()), teil)
    if not isinstance(knoten.get(k), dict):
        knoten[k] = {}
    knoten = knoten[k]
k = next((x for x in knoten if x.lower() == teile[-1].lower()), teile[-1])
wert = os.environ["JSON_WERT"]
if os.environ.get("JSON_TYP") == "bool":
    if wert.lower() not in ("true", "false"):
        sys.exit(1)
    wert = wert.lower() == "true"
knoten[k] = wert
with open(ziel, "w", encoding="utf-8") as f:
    json.dump(d, f, indent=2, ensure_ascii=False)
    f.write("\n")
PY2
    then
        rm -f -- "$tmp"
        return 1
    fi
    chown --reference="$1" "$tmp"; chmod --reference="$1" "$tmp"
    mv -f "$tmp" "$1"
}

# Passwort aus ConnectionStrings:Postgres der Einstellungsdatei (leer, wenn nicht vorhanden)
db_passwort_aus_einstellungen() {
    [[ -f "$EINSTELLUNGEN" ]] || return 0
    local conn
    conn=$(json_wert "$EINSTELLUNGEN" ConnectionStrings:Postgres 2>/dev/null) || return 0
    python3 -c 'import sys
for teil in sys.argv[1].split(";"):
    k, _, v = teil.partition("=")
    if k.strip().lower() in ("password", "pwd"):
        print(v.strip()); break' "$conn"
}

# ---------------------------------------------------------------------
#  Quelle (Klon von root), Commits, Migrationen
# ---------------------------------------------------------------------

quelle_holen() {
    if [[ -d "$QUELLE/.git" ]]; then
        git -C "$QUELLE" fetch --quiet origin "+refs/heads/$REPO_ZWEIG:refs/remotes/origin/$REPO_ZWEIG" \
            || fehler "Das Repo lässt sich nicht abrufen ($REPO_URL) – Internet bzw. GitHub prüfen."
    else
        rm -rf -- "$QUELLE"
        mkdir -p "$OPT"
        git clone --quiet --filter=blob:none --no-checkout --branch "$REPO_ZWEIG" "$REPO_URL" "$QUELLE" \
            || fehler "Das Repo lässt sich nicht klonen ($REPO_URL) – Internet bzw. GitHub prüfen."
        # Nur der Ordner der API (ohne runtimes/ und src/ des Desktops); Dateiinhalte kommen erst beim Auschecken.
        git -C "$QUELLE" sparse-checkout set --cone VertretungApi
    fi
}

# commit_aufloesen [Angabe] → ZIEL_COMMIT (voller Hash). Ohne Angabe: neuester Stand des Zweigs (REPO_ZWEIG, EB-1b).
commit_aufloesen() {
    local angabe="${1:-}" ref
    if [[ -z "$angabe" ]]; then
        ref="origin/$REPO_ZWEIG"
    else
        [[ "$angabe" =~ ^[0-9a-fA-F]{7,40}$ ]] || fehler "„$angabe“ ist kein Commit (7 bis 40 Zeichen 0–9, a–f)."
        ref="$angabe"
    fi
    ZIEL_COMMIT=$(git -C "$QUELLE" rev-parse --verify --quiet "$ref^{commit}") \
        || fehler "Den Commit „$angabe“ gibt es im Repo nicht (bzw. die Angabe ist mehrdeutig)."
    git -C "$QUELLE" merge-base --is-ancestor "$ZIEL_COMMIT" "origin/$REPO_ZWEIG" \
        || fehler "Der Commit ${ZIEL_COMMIT:0:7} liegt nicht in $REPO_ZWEIG – installiert wird nur, was in $REPO_ZWEIG liegt."
    [[ -n "$(git -C "$QUELLE" ls-tree --name-only "$ZIEL_COMMIT" VertretungApi/Betrieb/linux/vertretung.service)" ]] \
        || fehler "Der Stand ${ZIEL_COMMIT:0:7} ist älter als PB-1b (ohne Betrieb/linux) und lässt sich hier nicht installieren."
}

commit_text() {   # Kurzform, Datum, Betreff
    git -C "$QUELLE" log -1 --date=format-local:'%d.%m.%Y %H:%M' --format='%h · %cd · %s' "$1"
}

migrationen_im_commit() {   # sortierte Namen wie in __EFMigrationsHistory (ohne .Designer, ohne Snapshot)
    git -C "$QUELLE" ls-tree --name-only "$1" VertretungApi/Data/Migrations/ \
        | sed -n 's#^VertretungApi/Data/Migrations/\([0-9]\{14\}_[A-Za-z0-9_]*\)\.cs$#\1#p' | LC_ALL=C sort
}

pg_port() {   # Port des Clusters <PG_VERSION>/main (Standard 5432)
    local port
    port=$(pg_lsclusters --no-header 2>/dev/null | awk -v v="$PG_VERSION" '$1 == v && $2 == "main" { print $3 }' || true)
    printf '%s' "${port:-5432}"
}

als_postgres_sql() {   # $1 = Datenbank, weitere Angaben für psql (z. B. -Atc "…"); sonst Befehle auf stdin
    als_benutzer postgres psql -X -q -p "$(pg_port)" -d "$1" -v ON_ERROR_STOP=1 "${@:2}"
}

migrationen_in_db() {
    als_benutzer postgres psql -X -q -At -p "$(pg_port)" -d "$DB_NAME" \
        -c 'SELECT "MigrationId" FROM "__EFMigrationsHistory"' 2>/dev/null | LC_ALL=C sort || true
}

anzahl_konten() {   # Anzahl Zeilen in "Benutzer" (leer, wenn die Tabelle fehlt)
    als_benutzer postgres psql -X -q -At -p "$(pg_port)" -d "$DB_NAME" -c 'SELECT count(*) FROM "Benutzer"' 2>/dev/null || true
}

# ---------------------------------------------------------------------
#  Versionen
# ---------------------------------------------------------------------

version_aktiv() {   # Pfad der laufenden Version bzw. leer
    if [[ -L "$AKTUELL" && -f "$AKTUELL/FERTIG" ]]; then readlink -f "$AKTUELL"; fi
}

versionen_liste() {   # fertige Versionen, älteste zuerst (Name beginnt mit Datum und Uhrzeit)
    [[ -d "$VERSIONEN" ]] || return 0
    local v
    for v in "$VERSIONEN"/20*_*; do
        if [[ -f "$v/FERTIG" ]]; then printf '%s\n' "$(basename "$v")"; fi
    done | LC_ALL=C sort
    return 0
}

version_fuer_commit() {   # fertige Version mit diesem Commit (neueste) bzw. leer
    local v treffer=""
    while IFS= read -r v; do
        if [[ "$(cat "$VERSIONEN/$v/COMMIT" 2>/dev/null)" == "$1" ]]; then treffer="$VERSIONEN/$v"; fi
    done < <(versionen_liste)
    printf '%s' "$treffer"
}

version_text() {   # Name · Stand
    printf '%s · %s' "$(basename "$1")" "$(cat "$1/STAND" 2>/dev/null || echo '?')"
}

# programm_bauen COMMIT → NEUE_VERSION (Pfad). Bricht der Bau ab: Rückgabe 1, die laufende Version bleibt.
programm_bauen() {
    local commit="$1" ziel arbeit ausgabe tmp
    ziel="$VERSIONEN/$(date '+%Y-%m-%d_%H%M%S')_${commit:0:7}"
    arbeit="$BAU_HEIM/arbeit"
    ausgabe="$BAU_HEIM/ausgabe"

    git -C "$QUELLE" -c advice.detachedHead=false checkout --quiet --force --detach "$commit" \
        || { warnung "Der Stand ${commit:0:7} lässt sich nicht auschecken."; return 1; }
    pkill -KILL -u "$BAU_BENUTZER" 2>/dev/null || true
    rm -rf -- "$arbeit" "$ausgabe"
    als_benutzer "$BAU_BENUTZER" mkdir -p "$arbeit" "$ausgabe"
    git -C "$QUELLE" archive "$commit" VertretungApi | als_benutzer "$BAU_BENUTZER" tar -x -C "$arbeit" \
        || { warnung "Der Quelltext lässt sich nicht in den Bauordner kopieren."; return 1; }

    info "Baue ${commit:0:7} als $BAU_BENUTZER (dauert einige Minuten; Protokoll: $BAU_LOG) …"
    if ! als_benutzer "$BAU_BENUTZER" env -i PATH="${WURZEL:+$PATH:}/usr/local/bin:/usr/bin:/bin" HOME="$BAU_HEIM" LANG=C.UTF-8 \
            DOTNET_CLI_HOME="$BAU_HEIM" NUGET_PACKAGES="$BAU_HEIM/nuget" \
            DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 \
            DOTNET_GENERATE_ASPNET_CERTIFICATE=false DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER=1 MSBUILDDISABLENODEREUSE=1 \
            timeout 1800 dotnet publish "$arbeit/VertretungApi/VertretungApi.csproj" -c Release -o "$ausgabe" \
                -p:UseAppHost=false -p:UseSharedCompilation=false --disable-build-servers --nologo -v minimal \
            > "$BAU_LOG" 2>&1; then
        warnung "Der Bau ist fehlgeschlagen – die letzten Zeilen:"
        tail -n 25 "$BAU_LOG" | sed 's/^/      /' >&2
        pkill -KILL -u "$BAU_BENUTZER" 2>/dev/null || true
        return 1
    fi
    # Nach dem Bau läuft nichts mehr als Bau-Benutzer weiter; im Ergebnis nur normale Dateien und Ordner.
    pkill -KILL -u "$BAU_BENUTZER" 2>/dev/null || true
    if [[ -n "$(find "$ausgabe" ! -type f ! -type d -print -quit)" ]]; then
        warnung "Das Ergebnis des Baus enthält Verweise oder besondere Dateien – wird nicht übernommen."
        return 1
    fi
    [[ -f "$ausgabe/VertretungApi.dll" ]] || { warnung "Im Ergebnis fehlt VertretungApi.dll."; return 1; }

    mkdir -p "$ziel/app" "$ziel/betrieb"
    cp -R "$ausgabe/." "$ziel/app/"
    # Skripte und Units aus dem Klon von root – nicht aus dem Bauordner.
    tmp=$(mktemp -d)
    git -C "$QUELLE" archive "$commit" VertretungApi/Betrieb/linux VertretungApi/Betrieb/sicherung.sh | tar -x -C "$tmp"
    cp "$tmp"/VertretungApi/Betrieb/linux/* "$tmp/VertretungApi/Betrieb/sicherung.sh" "$ziel/betrieb/"
    rm -rf -- "$tmp"
    printf '%s\n' "$commit" > "$ziel/COMMIT"
    migrationen_im_commit "$commit" > "$ziel/MIGRATIONEN"
    commit_text "$commit" > "$ziel/STAND"

    chown -R root:"$DIENST_BENUTZER" "$ziel"
    find "$ziel" -type d -exec chmod 750 {} +
    find "$ziel" -type f -exec chmod 640 {} +
    chmod 750 "$ziel"/betrieb/*.sh "$ziel/betrieb/vertretung"
    touch "$ziel/FERTIG"
    rm -rf -- "$arbeit" "$ausgabe"
    # Rückgabe an installieren.sh bzw. aktualisieren.sh (dort gelesen)
    # shellcheck disable=SC2034
    NEUE_VERSION="$ziel"
    ok "Gebaut: $(version_text "$ziel")"
}

versionen_aufraeumen() {   # laufende Version + die zwei neuesten anderen bleiben; unfertige Ordner weg
    local aktiv v behalten=0
    aktiv=$(basename "$(version_aktiv)")
    local -a alle=()
    mapfile -t alle < <(versionen_liste)
    local i
    for (( i=${#alle[@]}-1; i>=0; i-- )); do
        v="${alle[i]}"
        if [[ "$v" == "$aktiv" ]]; then continue; fi
        if (( behalten < VERSIONEN_BEHALTEN - 1 )); then behalten=$((behalten + 1)); continue; fi
        rm -rf -- "${VERSIONEN:?}/$v"
        info "Alte Version $v entfernt."
    done
    for v in "$VERSIONEN"/20*_*; do
        if [[ -d "$v" && ! -f "$v/FERTIG" && "$(basename "$v")" != "$aktiv" ]]; then
            rm -rf -- "$v"
            info "Unfertige Version $(basename "$v") entfernt."
        fi
    done
    return 0
}

# ---------------------------------------------------------------------
#  PK (421–424): Pakete – Release finden, laden, Prüfsumme prüfen, auspacken, als Version übernehmen.
#  installieren.sh hat im Vorlauf (ohne diese Datei) eine eigene, gleich arbeitende Fassung von Laden und Prüfen.
# ---------------------------------------------------------------------

paket_version_gueltig() { [[ "$1" =~ $PAKET_MUSTER ]]; }

kanal_fuer_version() {   # Vorab-Release (mit Bindestrich) → vorab, sonst stabil
    if [[ "$1" == *-* ]]; then printf 'vorab'; else printf 'stabil'; fi
}

kanal_lesen() {   # stabil | vorab (ohne Datei bzw. bei unbekanntem Inhalt: stabil)
    local k=""
    if [[ -s "$KANALDATEI" ]]; then IFS= read -r k < "$KANALDATEI" || true; fi
    k="${k%"${k##*[![:space:]]}"}"
    case "$k" in vorab) printf 'vorab' ;; *) printf 'stabil' ;; esac
}

# paketquelle_gueltig URL → 0 = erlaubt: https://… ohne Leerzeichen und ohne / am Ende (im Prüfstand auch http://127.0.0.1)
paketquelle_gueltig() {
    if [[ -n "$WURZEL" && "$1" =~ ^http://127\.0\.0\.1:[0-9]+(/[A-Za-z0-9._~/-]*[A-Za-z0-9._~-])?$ ]]; then return 0; fi
    [[ "$1" =~ ^https://[A-Za-z0-9.-]+(:[0-9]+)?(/[A-Za-z0-9._~/-]*[A-Za-z0-9._~-])?$ ]]
}

paketquelle_lesen() {
    local q=""
    if [[ -s "$PAKETQUELLE_DATEI" ]]; then IFS= read -r q < "$PAKETQUELLE_DATEI" || true; fi
    q="${q%"${q##*[![:space:]]}"}"
    if [[ -z "$q" ]]; then q="$PAKETQUELLE_STANDARD"; fi
    paketquelle_gueltig "$q" || fehler "In $PAKETQUELLE_DATEI steht keine gültige Adresse („$q“; erlaubt: https://…)."
    printf '%s' "$q"
}

# paketbetrieb → 0 = die laufende Version kam als Paket (Datei VERSION), sonst Bau aus dem Quellcode
paketbetrieb() {
    local a
    a=$(version_aktiv)
    [[ -n "$a" && -s "$a/VERSION" ]]
}

# paket_vergleich A B → -1 | 0 | 1 (Reihenfolge der Versionen nach SemVer: v1.2.0-wb.1 < v1.2.0 < v1.2.1)
paket_vergleich() {
    python3 - "$1" "$2" <<'PY'
import re, sys
def schluessel(t):
    m = re.match(r"^v(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z.-]+))?$", t)
    if not m:
        return ((-1, -1, -1), 0, ())
    kern = tuple(int(x) for x in m.group(1, 2, 3))
    if m.group(4) is None:
        return (kern, 1, ())
    return (kern, 0, tuple((0, int(p), "") if p.isdigit() else (1, 0, p) for p in m.group(4).split(".")))
a, b = schluessel(sys.argv[1]), schluessel(sys.argv[2])
print(-1 if a < b else (1 if a > b else 0))
PY
}

# neueste_paketversion KANAL → Name des neuesten Pakets (stdout); Rückgabe 1 = keins gefunden bzw. Quelle nicht erreichbar.
# GitHub: Liste der Releases (ohne Entwürfe; „stabil“ ohne Vorab-Releases; nur mit dem Archiv als Anhang – ein Release,
# dessen Workflow noch läuft, zählt also noch nicht). Andere Quelle: Datei <quelle>/<kanal>.txt.
neueste_paketversion() {
    local kanal="$1" quelle api v
    quelle=$(paketquelle_lesen)
    if [[ "$quelle" =~ ^https://github\.com/([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+)/releases/download$ ]] \
        || [[ -n "$WURZEL" && -n "${PRUEF_PAKET_API:-}" ]]; then
        api="https://api.github.com/repos/${BASH_REMATCH[1]:-}/${BASH_REMATCH[2]:-}/releases?per_page=100"
        if [[ -n "$WURZEL" && -n "${PRUEF_PAKET_API:-}" ]]; then api="$PRUEF_PAKET_API"; fi
        curl -fsSL -m 30 -H 'Accept: application/vnd.github+json' "$api" 2>/dev/null | python3 -c '
import json, re, sys
kanal = sys.argv[1]
muster = re.compile(r"^v\d{1,4}\.\d{1,4}\.\d{1,4}(-[0-9A-Za-z][0-9A-Za-z.-]{0,40})?$")
def schluessel(t):
    m = re.match(r"^v(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z.-]+))?$", t)
    kern = tuple(int(x) for x in m.group(1, 2, 3))
    if m.group(4) is None:
        return (kern, 1, ())
    return (kern, 0, tuple((0, int(p), "") if p.isdigit() else (1, 0, p) for p in m.group(4).split(".")))
try:
    liste = json.load(sys.stdin)
except Exception:
    sys.exit(1)
gut = []
for r in liste if isinstance(liste, list) else []:
    t = str(r.get("tag_name") or "")
    if r.get("draft") or not muster.match(t):
        continue
    if r.get("prerelease") and kanal != "vorab":
        continue
    namen = {str(a.get("name")) for a in (r.get("assets") or [])}
    if "vertretung-server-%s.tar.gz" % t not in namen or "SHA256SUMS" not in namen:
        continue
    gut.append(t)
if not gut:
    sys.exit(1)
print(max(gut, key=schluessel))' "$kanal"
        return
    fi
    v=$(curl -fsSL -m 30 "$quelle/$kanal.txt" 2>/dev/null) || return 1
    v=$(printf '%s\n' "$v" | head -n 1 | tr -d '\r[:space:]')
    paket_version_gueltig "$v" || return 1
    printf '%s\n' "$v"
}

# paket_pruefsumme ORDNER DATEI → 0 = DATEI passt zu ihrer Zeile in ORDNER/SHA256SUMS
paket_pruefsumme() {
    local soll ist
    soll=$(awk -v f="$2" '$2 == f || $2 == "*" f { print $1; exit }' "$1/SHA256SUMS")
    [[ "$soll" =~ ^[0-9a-f]{64}$ ]] || { warnung "In SHA256SUMS fehlt die Zeile für $2."; return 1; }
    ist=$(sha256sum "$1/$2" | cut -d' ' -f1)
    if [[ "$soll" != "$ist" ]]; then
        warnung "Die Prüfsumme von $2 passt nicht (erwartet ${soll:0:16}…, geladen ${ist:0:16}…) – Datei unvollständig oder verändert."
        return 1
    fi
    ok "Prüfsumme in Ordnung ($2, SHA-256 ${ist:0:16}…)."
}

# PAKET_ORDNER lesen die einbindenden Skripte (aktualisieren.sh) – daher die Direktive gegen SC2034.
# paket_auspacken ARCHIV VERSION ZIELORDNER → PAKET_ORDNER (= ZIELORDNER/VERSION). Im Archiv dürfen nur Dateien und Ordner
# unter „vertretung-server-VERSION/“ liegen (keine Verweise, kein „..“); danach Pflichtdateien und VERSION prüfen.
# shellcheck disable=SC2034
paket_auspacken() {
    local archiv="$1" version="$2" ziel="$3" praefix name zeile tmp f
    praefix="vertretung-server-$version"
    PAKET_ORDNER=""
    while IFS= read -r zeile; do
        case "${zeile:0:1}" in -|d) ;; *) warnung "Das Paket enthält etwas anderes als Dateien und Ordner – wird nicht ausgepackt."; return 1 ;; esac
    done < <(tar -tvzf "$archiv" 2>/dev/null || echo "?")
    while IFS= read -r name; do
        if [[ "$name" != "$praefix" && "$name" != "$praefix/" && "$name" != "$praefix/"* ]] || [[ "/$name/" == */../* ]]; then
            warnung "Das Paket enthält einen unerwarteten Pfad („$name“) – wird nicht ausgepackt."
            return 1
        fi
    done < <(tar -tzf "$archiv" 2>/dev/null || echo "/?")
    mkdir -p "$ziel"
    tmp=$(mktemp -d "$ziel/.auspacken.XXXXXX")
    if ! tar -xzf "$archiv" -C "$tmp" --no-same-owner --no-same-permissions 2>/dev/null; then
        rm -rf -- "$tmp"; warnung "Das Paket lässt sich nicht auspacken."; return 1
    fi
    for f in app/VertretungApi.dll betrieb/installieren.sh betrieb/aktualisieren.sh betrieb/gemeinsam.sh betrieb/vertretung \
             betrieb/sicherung.sh betrieb/vertretung.service betrieb/Caddyfile.vorlage COMMIT MIGRATIONEN STAND VERSION; do
        if [[ ! -f "$tmp/$praefix/$f" ]]; then rm -rf -- "$tmp"; warnung "Im Paket fehlt $f."; return 1; fi
    done
    if [[ "$(head -n 1 "$tmp/$praefix/VERSION")" != "$version" ]]; then
        rm -rf -- "$tmp"; warnung "Das Paket nennt eine andere Version als $version."; return 1
    fi
    if ! grep -Eq '^[0-9a-f]{40}$' "$tmp/$praefix/COMMIT"; then rm -rf -- "$tmp"; warnung "COMMIT im Paket ist ungültig."; return 1; fi
    rm -rf -- "${ziel:?}/$version"
    mv "$tmp/$praefix" "$ziel/$version"
    rm -rf -- "$tmp"
    chown -R root:root "$ziel/$version"
    PAKET_ORDNER="$ziel/$version"
}

# paket_holen VERSION → PAKET_ORDNER (ausgepackt unter /opt/vertretung/einrichtung/VERSION); Rückgabe 1 bei Fehler
paket_holen() {
    local version="$1" quelle datei tmp
    paket_version_gueltig "$version" || { warnung "„$version“ ist kein gültiger Paketname (z. B. v1.2.0 bzw. v1.2.0-wb.1)."; return 1; }
    quelle=$(paketquelle_lesen)
    datei="vertretung-server-$version.tar.gz"
    tmp="$OPT/download"
    rm -rf -- "$tmp"
    install -d -m 700 "$tmp"
    info "Lade $datei ($quelle/$version) …"
    if ! curl -fL# --retry 3 -m 900 -o "$tmp/$datei" "$quelle/$version/$datei" 2>"$tmp/curl.log"; then
        tail -n 2 "$tmp/curl.log" | sed 's/^/      /' >&2
        warnung "Das Paket $version lässt sich nicht laden (gibt es den Release, ist GitHub erreichbar?)."
        return 1
    fi
    if ! curl -fsSL --retry 3 -m 60 -o "$tmp/SHA256SUMS" "$quelle/$version/SHA256SUMS" 2>/dev/null; then
        warnung "Die Prüfsummen (SHA256SUMS) zu $version lassen sich nicht laden."
        return 1
    fi
    paket_pruefsumme "$tmp" "$datei" || return 1
    paket_auspacken "$tmp/$datei" "$version" "$OPT/einrichtung" || return 1
    rm -rf -- "$tmp"
}

version_fuer_paket() {   # fertige Version mit diesem Paketnamen (neueste) bzw. leer
    local v treffer=""
    while IFS= read -r v; do
        if [[ "$(head -n 1 "$VERSIONEN/$v/VERSION" 2>/dev/null)" == "$1" ]]; then treffer="$VERSIONEN/$v"; fi
    done < <(versionen_liste)
    printf '%s' "$treffer"
}

# paket_uebernehmen ORDNER → NEUE_VERSION (Pfad): ausgepacktes Paket als Version unter /opt/vertretung/versionen
paket_uebernehmen() {
    local quelle="$1" commit ziel
    commit=$(head -n 1 "$quelle/COMMIT")
    ziel="$VERSIONEN/$(date '+%Y-%m-%d_%H%M%S')_${commit:0:7}"
    mkdir -p "$ziel"
    cp -R "$quelle/app" "$quelle/betrieb" "$ziel/"
    cp "$quelle/COMMIT" "$quelle/MIGRATIONEN" "$quelle/STAND" "$quelle/VERSION" "$ziel/"
    if [[ -f "$quelle/ZWEIG" ]]; then cp "$quelle/ZWEIG" "$ziel/"; fi
    if [[ -n "$(find "$ziel" ! -type f ! -type d -print -quit)" ]]; then
        rm -rf -- "$ziel"; warnung "Das Paket enthält Verweise oder besondere Dateien – wird nicht übernommen."; return 1
    fi
    chown -R root:"$DIENST_BENUTZER" "$ziel"
    find "$ziel" -type d -exec chmod 750 {} +
    find "$ziel" -type f -exec chmod 640 {} +
    chmod 750 "$ziel"/betrieb/*.sh "$ziel/betrieb/vertretung"
    touch "$ziel/FERTIG"
    # Rückgabe an installieren.sh bzw. aktualisieren.sh (dort gelesen)
    # shellcheck disable=SC2034
    NEUE_VERSION="$ziel"
    ok "Übernommen: $(version_text "$ziel")"
}

# bezug_rechte_nachziehen – EB-E-1: kanal, paketquelle und zweig liest auch die API (Seite „Betrieb“: Zweig), also root:Dienst 640.
# Bei der Erstinstallation entstehen sie in Schritt 2, vor dem Benutzer des Dienstes (chown scheitert dann still); deshalb nach dem
# Anlegen des Benutzers (installieren.sh, jeder Lauf) und vor jedem Update (aktualisieren.sh) nachziehen. 0 = etwas geändert.
bezug_rechte_nachziehen() {
    local f geaendert_hier=1
    id "$DIENST_BENUTZER" >/dev/null 2>&1 || return 1
    for f in "$KANALDATEI" "$PAKETQUELLE_DATEI" "$ZWEIGDATEI"; do
        [[ -f "$f" ]] || continue
        if [[ "$(stat -c '%U:%G %a' "$f")" != "root:$DIENST_BENUTZER 640" ]]; then
            chown root:"$DIENST_BENUTZER" "$f" && chmod 640 "$f" && geaendert_hier=0
        fi
    done
    return "$geaendert_hier"
}

# bezug_dateien_setzen KANAL [QUELLE] [ZWEIG] – kanal, paketquelle (nur wenn nicht Standard) und zweig (für die Seite
# „Betrieb“ der App: Zweig, aus dem das Paket gebaut wurde) in /etc/vertretung
bezug_dateien_setzen() {
    local eig
    eig=$(bezug_eigentuemer)
    if datei_setzen "$KANALDATEI" 640 "$eig" <<<"$1"; then geaendert "Kanal: $1 ($KANALDATEI)"; fi
    if [[ -n "${2:-}" && "$2" != "$PAKETQUELLE_STANDARD" ]]; then
        if datei_setzen "$PAKETQUELLE_DATEI" 640 "$eig" <<<"$2"; then geaendert "Paketquelle: $2"; fi
    fi
    if [[ -n "${3:-}" ]] && zweig_gueltig "$3"; then
        datei_setzen "$ZWEIGDATEI" 640 "$eig" <<<"$3" || true
    fi
}

# bezug_eigentuemer → root:<Dienst>, solange es den Benutzer noch nicht gibt root:root (EB-E-1; bezug_rechte_nachziehen holt es nach)
bezug_eigentuemer() {
    if id "$DIENST_BENUTZER" >/dev/null 2>&1; then printf 'root:%s' "$DIENST_BENUTZER"; else printf 'root:root'; fi
}

# ---------------------------------------------------------------------
#  Dienst
# ---------------------------------------------------------------------

einheiten_einspielen() {   # $1 = betrieb-Ordner einer Version; 0 = etwas geändert
    local e geaendert=1
    for e in "${EINHEITEN[@]}"; do
        if datei_setzen "$SYSTEMD_ORDNER/$e" 644 root:root < "$1/$e"; then geaendert=0; fi
    done
    systemctl daemon-reload
    mkdir -p "$(dirname "$BEFEHL")"
    ln -sfn "$OPT/aktuell/betrieb/vertretung" "$BEFEHL"
    return "$geaendert"
}

# dienst_umstellen VERSION – hält den Dienst an, setzt „aktuell“ und spielt die Units dieser Version ein.
dienst_umstellen() {
    systemctl stop "$DIENST" 2>/dev/null || true
    ln -sfn "$1" "$AKTUELL.neu"
    mv -Tf "$AKTUELL.neu" "$AKTUELL"
    einheiten_einspielen "$1/betrieb" || true
}

journal_seit() {   # $1 = Sekunden seit 1970; Meldungen des Dienstes seitdem (ohne Zeitstempel)
    journalctl -u "$DIENST" --since "@$1" -o cat --no-pager 2>/dev/null || true
}

# Gesund = /api/gesundheit antwortet „ok“. Lokal mit Host „localhost“ (AllowedHosts) und X-Forwarded-Proto https
# (sonst leitet die API wegen ASPNETCORE_HTTPS_PORT auf https um); 127.0.0.1 ist bekannter Proxy.
gesund_lokal() {
    local antwort
    antwort=$(curl -fsS -m 5 -H 'Host: localhost' -H 'X-Forwarded-Proto: https' -H 'X-Forwarded-For: 127.0.0.1' \
        "$API_LOKAL/api/gesundheit" 2>/dev/null) || return 1
    [[ "$antwort" == *'"status":"ok"'* ]]
}
gesund_aussen() {   # $1 = Adresse
    local antwort
    antwort=$(curl -fsS -m 10 "https://$1/api/gesundheit" 2>/dev/null) || return 1
    [[ "$antwort" == *'"status":"ok"'* ]]
}
api_option() {   # $1 = Feld aus GET api/auth/optionen (z. B. probebetrieb) → Wert bzw. leer
    curl -fsS -m 5 -H 'Host: localhost' -H 'X-Forwarded-Proto: https' -H 'X-Forwarded-For: 127.0.0.1' \
        "$API_LOKAL/api/auth/optionen" 2>/dev/null | python3 -c 'import json, sys
try:
    v = json.load(sys.stdin).get(sys.argv[1])
except Exception:
    v = None
print("" if v is None else (str(v).lower() if isinstance(v, bool) else v))' "$1" 2>/dev/null || true
}

# dienst_starten_pruefen → 0 = läuft und antwortet. Wartet bis zu 2 Minuten (Migrationen beim ersten Start).
dienst_starten_pruefen() {
    local seit i neustarts0 neustarts
    seit=$(date +%s)
    systemctl start "$DIENST" || true
    neustarts0=$(systemctl show -p NRestarts --value "$DIENST" 2>/dev/null || echo 0)
    info "Warte auf die API (bis zu 2 Minuten) …"
    for (( i=0; i<60; i++ )); do
        if gesund_lokal; then
            ok "Die API läuft und antwortet (lokal)."
            journal_seit "$seit" | grep -E 'Betrieb: |Zeitzone |neuesten Stand' | sed 's/^/      /' || true
            return 0
        fi
        if journal_seit "$seit" | grep 'VertretungApi startet nicht' >/dev/null; then break; fi
        if [[ -n "$(journalctl -u "$DIENST" --since "@$seit" -p crit -o cat --no-pager 2>/dev/null || true)" ]]; then break; fi
        neustarts=$(systemctl show -p NRestarts --value "$DIENST" 2>/dev/null || echo 0)
        if [[ "$neustarts" =~ ^[0-9]+$ && "$neustarts0" =~ ^[0-9]+$ ]] && (( neustarts > neustarts0 + 1 )); then break; fi
        sleep 2
    done
    warnung "Die API startet nicht bzw. antwortet nicht. Aus dem Log:"
    # Meldungen der Startprüfung (ohne Priorität, „ - …“) und alles ab Priorität „err“ (crit, fail); sonst das Ende
    local auszug
    auszug=$( { journal_seit "$seit" | grep -E 'startet nicht|^ - ' || true
                journalctl -u "$DIENST" --since "@$seit" -p err -o cat --no-pager 2>/dev/null || true; } | tail -n 20 )
    if [[ -z "$auszug" ]]; then auszug=$(journal_seit "$seit" | tail -n 15); fi
    printf '%s\n' "$auszug" | cut -c1-300 | sed 's/^/      /' >&2
    info "Ganzes Log: vertretung log 100"
    return 1
}

# EB-E-2: probebetrieb_verweigert → 0 = Betrieb:Probebetrieb steht auf true, der Dienst läuft nicht, und sein letzter Start
# endete mit Rückgabe 78 und „PROBEBETRIEB VERWEIGERT“ im Log (echte Daten in der Datenbank). Fragt die API nicht ab (sie läuft
# ja nicht). Wartet bis zu 10 s, falls der Dienst gerade erst beendet wird (dienst_starten_pruefen bricht schon bei der
# kritischen Meldung ab).
probebetrieb_verweigert() {
    local i status start seit
    [[ "$(betriebsart_datei)" == true ]] || return 1
    for (( i=0; i<10; i++ )); do
        systemctl is-active --quiet "$DIENST" || break
        sleep 1
    done
    systemctl is-active --quiet "$DIENST" && return 1
    status=$(systemctl show -p ExecMainStatus --value "$DIENST" 2>/dev/null || true)
    [[ "$status" == 78 ]] || return 1
    start=$(systemctl show -p ExecMainStartTimestamp --value "$DIENST" 2>/dev/null || true)
    [[ -n "$start" && "$start" != n/a ]] || return 1
    seit=$(date -d "$start" +%s 2>/dev/null) || return 1
    journal_seit "$seit" | grep 'PROBEBETRIEB VERWEIGERT' >/dev/null
}

# migrationen_pruefen VERSION → 0 = alle Migrationen des Programms sind in der Datenbank
migrationen_pruefen() {
    local fehlen
    fehlen=$(LC_ALL=C comm -23 "$1/MIGRATIONEN" <(migrationen_in_db) | paste -sd ' ' || true)
    if [[ -n "$fehlen" ]]; then
        warnung "In der Datenbank fehlen Migrationen: $fehlen"
        return 1
    fi
    ok "Datenbank: alle $(wc -l < "$1/MIGRATIONEN") Migrationen angewendet."
}

# ---------------------------------------------------------------------
#  Sicherung
# ---------------------------------------------------------------------

sicherungsskript() { printf '%s' "$AKTUELL/betrieb/sicherung.sh"; }

# sicherung_anlegen ZUSATZ → SICHERUNG_DATEI (Pfad); Rückgabe 1 bei Fehler
sicherung_anlegen() {
    SICHERUNG_DATEI=""
    als_dienst env SICHERUNG_CONF="$SICHERUNG_CONF" SICHERUNG_ZUSATZ="$1" "$(sicherungsskript)" 2>&1 | sed 's/^/      /' \
        || return 1
    SICHERUNG_DATEI=$(ls -1t "$SICHERUNGEN"/"$DB_NAME"_*_"$1".dump.gpg 2>/dev/null | head -n 1 || true)
    [[ -n "$SICHERUNG_DATEI" ]]
}

# rueckspielen DATEI – Dienst muss angehalten sein (sicherung.sh prüft offene Verbindungen).
rueckspielen() {
    als_dienst env SICHERUNG_CONF="$SICHERUNG_CONF" "$(sicherungsskript)" --zurueckspielen "$1" 2>&1 | sed 's/^/      /'
}

neueste_sicherung() {   # beide Arten (gpg, EB-1b: age)
    ls -1t "$SICHERUNGEN"/"$DB_NAME"_*.dump.gpg "$SICHERUNGEN"/"$DB_NAME"_*.dump.age 2>/dev/null | head -n 1 || true
}

neueste_age_sicherung() {
    ls -1t "$SICHERUNGEN"/"$DB_NAME"_*.dump.age 2>/dev/null | head -n 1 || true
}

# ---------------------------------------------------------------------
#  EB-1b: Betriebsart, Zahlen der Datenbank, Vermerke, Sicherungsschlüssel (age)
# ---------------------------------------------------------------------

# betriebsart_datei → true | false | leer (Schalter Betrieb:Probebetrieb in der Einstellungsdatei)
betriebsart_datei() {
    json_wert "$EINSTELLUNGEN" Betrieb:Probebetrieb 2>/dev/null || true
}

# probebetrieb_setzen true|false – Schalter in der Einstellungsdatei (Wahrheitswert; Rechte bleiben)
probebetrieb_setzen() {
    JSON_WERT="$1" JSON_TYP=bool json_setzen "$EINSTELLUNGEN" Betrieb:Probebetrieb \
        || fehler "$EINSTELLUNGEN ist kein reines JSON – Betrieb:Probebetrieb lässt sich nicht setzen (von Hand: nano $EINSTELLUNGEN)."
}

# sicherungsordner_eintragen → 0 = Betrieb:Sicherungsordner neu eingetragen, 1 = war schon da, 2 = Datei kein reines JSON
# (die Seite „Betrieb“ der App liest dort die Vermerke; wirkt nach einem Neustart der API)
sicherungsordner_eintragen() {
    local w r=0
    w=$(json_wert "$EINSTELLUNGEN" Betrieb:Sicherungsordner 2>/dev/null) || r=$?
    if (( r == 0 )) && [[ -n "$w" ]]; then return 1; fi
    if (( r == 2 )); then return 2; fi
    JSON_WERT="${SICHERUNGEN#"$WURZEL"}" json_setzen "$EINSTELLUNGEN" Betrieb:Sicherungsordner || return 2
    return 0
}

# Die Werte der drei folgenden Funktionen lesen die einbindenden Skripte (vertretung) – daher je eine Direktive gegen SC2034.
# db_zahlen → Z_SCHUELER_ECHT, Z_SCHUELER_PSEUDO, Z_IMPORTE_ECHT, Z_KONTEN, Z_ADMINS; Rückgabe 1 = nicht lesbar
# shellcheck disable=SC2034
db_zahlen() {
    local zeile
    Z_SCHUELER_ECHT=""; Z_SCHUELER_PSEUDO=""; Z_IMPORTE_ECHT=""; Z_KONTEN=""; Z_ADMINS=""
    zeile=$(als_benutzer postgres psql -X -q -At -F ' ' -p "$(pg_port)" -d "$DB_NAME" -c \
        'SELECT (SELECT count(*) FROM "Schueler" WHERE NOT "IstPseudo"), (SELECT count(*) FROM "Schueler" WHERE "IstPseudo"),
                (SELECT count(*) FROM "SchildImportProtokolle" WHERE NOT "IstPseudo"), (SELECT count(*) FROM "Benutzer"),
                (SELECT count(*) FROM "Benutzer" WHERE "Rolle" = 0)' 2>/dev/null) || return 1
    read -r Z_SCHUELER_ECHT Z_SCHUELER_PSEUDO Z_IMPORTE_ECHT Z_KONTEN Z_ADMINS _ <<<"$zeile" || true
    if [[ "$Z_SCHUELER_ECHT" =~ ^[0-9]+$ && "$Z_IMPORTE_ECHT" =~ ^[0-9]+$ && "$Z_ADMINS" =~ ^[0-9]+$ ]]; then return 0; fi
    return 1
}

# umstellung_lesen → U_FREIGABE (Sekunden seit 1970 bzw. leer), U_FREIGABE_VON, U_ENTFERNT (Sekunden bzw. leer) aus der
# Tabelle Einstellungen (EB-1a: Schlüssel Umstellung.*); Rückgabe 1 = nicht lesbar
# shellcheck disable=SC2034
umstellung_lesen() {
    local zeilen schluessel zeit von sql
    U_FREIGABE=""; U_FREIGABE_VON=""; U_ENTFERNT=""
    sql=$(cat <<'SQL'
SELECT "Schluessel", COALESCE(extract(epoch FROM "GeaendertAm")::bigint::text, ''), COALESCE("GeaendertVon", '')
  FROM "Einstellungen"
 WHERE "Schluessel" IN ('Umstellung.Freigabe', 'Umstellung.ProbedatenEntfernt') AND "Wert" IS NOT NULL
SQL
)
    zeilen=$(als_benutzer postgres psql -X -q -At -F '|' -p "$(pg_port)" -d "$DB_NAME" -c "$sql" 2>/dev/null) || return 1
    while IFS='|' read -r schluessel zeit von; do
        case "$schluessel" in
            Umstellung.Freigabe)            U_FREIGABE="${zeit:-0}"; U_FREIGABE_VON="$von" ;;
            Umstellung.ProbedatenEntfernt)  U_ENTFERNT="${zeit:-0}" ;;
        esac
    done <<<"$zeilen"
    return 0
}

# vermerk_lesen DATEI → V_ZEIT V_ERG V_DATEI V_BYTES V_ART V_KONTEN V_SCHUELER V_STUNDEN (Format: sicherung.sh);
# Rückgabe 1 = fehlt bzw. unlesbar
# shellcheck disable=SC2034
vermerk_lesen() {
    V_ZEIT=""; V_ERG=""; V_DATEI=""; V_BYTES=""; V_ART=""; V_KONTEN=""; V_SCHUELER=""; V_STUNDEN=""
    if [[ ! -s "$1" ]]; then return 1; fi
    read -r V_ZEIT V_ERG V_DATEI V_BYTES V_ART V_KONTEN V_SCHUELER V_STUNDEN _ < "$1" || true
    if [[ "$V_ZEIT" =~ ^[0-9]+$ ]]; then return 0; fi
    return 1
}

# conf_wert NAME → Wert aus sicherung.conf (ohne umschließende Anführungszeichen) bzw. leer
conf_wert() {
    local zeile=""
    if [[ -r "$SICHERUNG_CONF" ]]; then
        zeile=$(grep -E "^$1=" "$SICHERUNG_CONF" 2>/dev/null | tail -n 1 || true)
    fi
    zeile="${zeile#*=}"
    zeile="${zeile#\"}"; zeile="${zeile%\"}"
    printf '%s' "$zeile"
}

# conf_setzen NAME WERT – Zeile NAME="WERT" in sicherung.conf ersetzen bzw. anhängen (Kommentare und Rechte bleiben)
conf_setzen() {
    local tmp
    tmp=$(mktemp "$SICHERUNG_CONF.XXXXXX")
    { grep -vE "^$1=" "$SICHERUNG_CONF" 2>/dev/null || true; printf '%s="%s"\n' "$1" "$2"; } > "$tmp"
    chown --reference="$SICHERUNG_CONF" "$tmp"; chmod --reference="$SICHERUNG_CONF" "$tmp"
    mv -f "$tmp" "$SICHERUNG_CONF"
}

sicherungsart() {   # age, wenn ein öffentlicher Schlüssel eingetragen ist (vertretung sicherungsschluessel), sonst gpg
    if [[ -n "$(conf_wert SICHERUNG_EMPFAENGER)" ]]; then printf 'age'; else printf 'gpg'; fi
}

age_installieren() {   # Paket age (Ubuntu universe, 1.1.x) – für Server, die vor EB-1b eingerichtet wurden
    if command -v age >/dev/null && command -v age-keygen >/dev/null; then return 0; fi
    info "Paket age wird installiert …"
    if apt-get -q -o DPkg::Lock::Timeout=600 update >/dev/null 2>&1 \
        && apt-get -y -q -o DPkg::Lock::Timeout=600 install --no-install-recommends age >/dev/null 2>&1; then
        ok "Paket age installiert ($(age --version 2>/dev/null || echo '?'))."
        return 0
    fi
    fehler "age lässt sich nicht installieren (apt-get install age)."
}

# ---------------------------------------------------------------------
#  Programm als Befehl (admin-anlegen) – mit derselben Umgebung wie der Dienst (Environment= aus der Unit)
# ---------------------------------------------------------------------
programm_ausfuehren() {
    local -a umgebung=() pruef=()
    mapfile -t umgebung < <(sed -n 's/^Environment=//p' "$SYSTEMD_ORDNER/$DIENST")
    (( ${#umgebung[@]} > 0 )) || fehler "In $SYSTEMD_ORDNER/$DIENST fehlen die Zeilen Environment=."
    if [[ -n "$WURZEL" ]]; then pruef=("PRUEF_WURZEL=$WURZEL"); fi
    ALS_ORDNER="$AKTUELL/app" als_dienst env -i PATH="${WURZEL:+$PATH:}/usr/bin:/bin" HOME="$DIENST_HEIM" LANG=C.UTF-8 \
        "${umgebung[@]}" "${pruef[@]}" Logging__Console__FormatterName=simple Logging__LogLevel__Default=Warning \
        dotnet "$AKTUELL/app/VertretungApi.dll" "$@"
}

# geheimnisse_zeigen ADRESSE PUSH PASSPHRASE – leere Werte werden ausgelassen
geheimnisse_zeigen() {
    local linie="--------------------------------------------------------------------------"
    printf '\n%s%s%s\n' "$FETT" "$linie" "$NORMAL"
    if [[ -n "$1" ]]; then printf '  Adresse:  https://%s\n\n' "$1"; fi
    if [[ -n "$2" ]]; then
        printf '  Push-Schlüssel (für den Desktop, „Server verbinden…“ / „Online-Einstellungen…“):\n      %s\n\n' "$2"
    fi
    if [[ -n "$3" ]]; then
        printf '  Passphrase der Sicherung (in den Passwortmanager – ohne sie ist jede Sicherung wertlos):\n      %s\n\n' "$3"
    fi
    printf '  Nicht abfotografieren, nicht in einen Chat kopieren. Danach den Bildschirm mit  clear  leeren.\n'
    printf '  Später noch einmal anzeigen: vertretung schluessel\n'
    printf '%s%s%s\n' "$FETT" "$linie" "$NORMAL"
}
