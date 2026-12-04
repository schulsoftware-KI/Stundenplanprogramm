#!/usr/bin/env bash
# shellcheck disable=SC1111
# =====================================================================
#  Vertretung – Server einrichten (Ubuntu 24.04 LTS, als root) – PB-1b, Entscheidungen 300, 304, 305, 312–317; PK 421–424
#
#  Für Schulen (Anleitung: docs/Server_einrichten_und_betreiben.md) – fertiges Paket aus einem Release, zwei Zeilen:
#      curl -fsSLO https://github.com/schulsoftware-KI/Stundenplanprogramm/releases/latest/download/installieren.sh
#      bash installieren.sh
#  Die Kopie im Release trägt den Namen ihres Pakets (PAKET_VERSION_EINGEBAUT, vom Workflow gesetzt): Das Skript lädt genau
#  dieses Paket, prüft die Prüfsumme (SHA256SUMS des Releases), packt es aus und läuft mit dessen Skripten weiter. Gebaut
#  wird auf dem Server nichts. Vorab-Release (z. B. Server 2): …/releases/download/<version>/installieren.sh. Ohne Stempel
#  (Skript aus dem Repo): bash installieren.sh --version v1.2.0. Andere Quelle der Pakete: --paketquelle https://…
#
#  Für Tests – Bau aus dem Quellcode (wie bis EB-2): das Skript aus dem Repo (raw) laden und
#      bash installieren.sh                          neuester Stand von master
#      bash installieren.sh --zweig weiterbau        anderer Zweig (oder VERTRETUNG_ZWEIG=weiterbau)
#  Der Zweig steht danach in /etc/vertretung/zweig (Updates folgen ihm; wechseln: vertretung zweig <name>).
#
#  Gefragt wird nur, ob der gezeigte Stand installiert wird, die Adresse (Vorschlag mit Enter übernehmen) und – falls ein
#  SSH-Schlüssel hinterlegt ist – ob die SSH-Passwortanmeldung abgeschaltet wird.
#
#  Wiederholbar: Ein zweiter Lauf ergänzt nur, was fehlt – nie neue Schlüssel, nie eine neue Datenbank, kein neues
#  Admin-Konto, kein Update (dafür: vertretung aktualisieren).
#  Weitere Aufrufe (meist über den Befehl „vertretung“):
#      installieren.sh --adresse NAME       andere Adresse (AllowedHosts, Caddyfile, Zertifikat)
#      installieren.sh --ssh-passwort-aus   SSH-Anmeldung nur noch mit Schlüssel
#
#  Schritte: 1 Prüfen · 2 Stand (Paket bzw. Zweig) · 3 Adresse · 4 System (Zeitzone, Updates, Swap, Journal) · 5 Pakete
#  (PostgreSQL 17, Caddy, .NET 10 – beim Paket nur die Laufzeit –, ufw, age …) · 6 Benutzer und Ordner · 7 Programm (Paket
#  übernehmen bzw. bauen) · 8 Datenbank · 9 Einstellungen und Schlüssel · 10 Dienst · 11 Firewall · 12 Caddy (HTTPS) ·
#  13 Sicherung · 14 SSH · 15 Abschluss (Schlüssel einmal, Admin-Konto)
# =====================================================================
set -euo pipefail
umask 022

if [[ ! -f "${BASH_SOURCE[0]:-}" ]]; then
    echo "Bitte das Skript erst herunterladen und dann starten (nicht über eine Pipe) – siehe LIESMICH.md." >&2
    exit 1
fi
SELBST="$(readlink -f "${BASH_SOURCE[0]}")"
HIER="$(dirname "$SELBST")"

# Fingerabdrücke der Paketquellen (geprüft 28.11.2026: postgresql.org/download/linux/ubuntu, cloudsmith.io/~caddy)
PGDG_FP="B97B0AFCAA1A47F044F244A07FCC7D46ACCC4CF8"
CADDY_FP="65760C51EDEA2017CEA2CA15155B6D79CA56EA34"
PGDG_SCHLUESSEL_URL="https://www.postgresql.org/media/keys/ACCC4CF8.asc"
CADDY_SCHLUESSEL_URL="https://dl.cloudsmith.io/public/caddy/stable/gpg.key"

# ---------------------------------------------------------------------
#  Vorlauf: Allein geladen (ohne gemeinsam.sh daneben) holt das Skript ein Paket (PK) bzw. den Stand aus dem Repo, lässt
#  ihn bestätigen und startet sich aus genau diesem Stand neu. Ist schon eine Version installiert, übernimmt deren Skript.
# ---------------------------------------------------------------------
# PK (422): Beim Release setzt der Workflow hier den Namen des Pakets ein (Anhang installieren.sh). Leer = Skript aus dem
# Repo – dann Bau aus dem Quellcode, außer mit --version.
PAKET_VERSION_EINGEBAUT=""
PAKETQUELLE_GITHUB="https://github.com/schulsoftware-KI/Stundenplanprogramm/releases/download"

vorlauf() {
    local wurzel="${PRUEF_WURZEL:-}" aktuell version="$PAKET_VERSION_EINGEBAUT" pquelle="" quelle_modus=0 i j
    aktuell="$wurzel/opt/vertretung/aktuell"
    [[ $EUID -eq 0 ]] || { echo "FEHLER: Bitte als root ausführen." >&2; exit 1; }
    for (( i=1; i<=$#; i++ )); do
        j=$((i + 1))
        case "${!i}" in
            --zweig)        quelle_modus=1 ;;
            --version)      version="${!j:-}"; [[ -n "$version" ]] || { echo "FEHLER: --version braucht einen Namen (z. B. --version v1.2.0)." >&2; exit 1; } ;;
            --paketquelle)  pquelle="${!j:-}"; [[ -n "$pquelle" ]] || { echo "FEHLER: --paketquelle braucht eine Adresse (https://…)." >&2; exit 1; } ;;
        esac
    done
    if [[ -n "${VERTRETUNG_ZWEIG:-}" ]]; then quelle_modus=1; fi

    if [[ -f "$aktuell/FERTIG" && -x "$aktuell/betrieb/installieren.sh" && ! "$aktuell/betrieb/installieren.sh" -ef "$SELBST" ]]; then
        exec "$aktuell/betrieb/installieren.sh" "$@"
    fi
    if (( ! quelle_modus )) && [[ -n "$version" ]]; then
        vorlauf_paket "$version" "${pquelle:-$PAKETQUELLE_GITHUB}" "$@"
    fi
    vorlauf_quelle "$@"
}

# Vorlauf mit Paket (PK): laden, Prüfsumme, Inhalt prüfen, auspacken, bestätigen, mit dessen installieren.sh weiter.
# Gleiche Prüfungen wie paket_holen/paket_auspacken in gemeinsam.sh (dort für Updates) – beide gleich halten.
vorlauf_paket() {
    local version="$1" pquelle="$2" wurzel="${PRUEF_WURZEL:-}" opt datei tmp ziel praefix zeile name f soll ist antwort
    local -a weiter=()
    shift 2
    while (( $# > 0 )); do
        case "$1" in
            --version|--paketquelle) shift; if (( $# > 0 )); then shift; fi ;;
            *) weiter+=("$1"); shift ;;
        esac
    done
    opt="$wurzel/opt/vertretung"
    datei="vertretung-server-$version.tar.gz"
    praefix="vertretung-server-$version"
    if [[ ! "$version" =~ ^v[0-9]{1,4}\.[0-9]{1,4}\.[0-9]{1,4}(-[0-9A-Za-z][0-9A-Za-z.-]{0,40})?$ ]]; then
        echo "FEHLER: „$version“ ist kein gültiger Paketname (z. B. v1.2.0 bzw. v1.2.0-wb.1)." >&2; exit 1
    fi
    if [[ ! "$pquelle" =~ ^https://[A-Za-z0-9.-]+(:[0-9]+)?(/[A-Za-z0-9._~/-]*[A-Za-z0-9._~-])?$ ]] \
        && ! [[ -n "$wurzel" && "$pquelle" =~ ^http://127\.0\.0\.1:[0-9]+(/[A-Za-z0-9._~/-]*[A-Za-z0-9._~-])?$ ]]; then
        echo "FEHLER: „$pquelle“ ist keine gültige Paketquelle (https://… ohne / am Ende)." >&2; exit 1
    fi

    echo
    echo "== Vertretung – Server einrichten (Paket $version) =="
    if ! command -v curl >/dev/null || ! command -v sha256sum >/dev/null || ! command -v tar >/dev/null; then
        echo "   curl wird installiert …"
        DEBIAN_FRONTEND=noninteractive apt-get -q -o DPkg::Lock::Timeout=600 update >/dev/null \
            && DEBIAN_FRONTEND=noninteractive apt-get -y -q -o DPkg::Lock::Timeout=600 install --no-install-recommends curl ca-certificates coreutils tar >/dev/null \
            || { echo "FEHLER: curl lässt sich nicht installieren (apt-get)." >&2; exit 1; }
    fi
    mkdir -p "$opt"
    tmp=$(mktemp -d "$opt/.paket.XXXXXX")
    echo "   Lade $datei …"
    if ! curl -fL# --retry 3 -m 900 -o "$tmp/$datei" "$pquelle/$version/$datei"; then
        rm -rf -- "$tmp"
        echo "FEHLER: Das Paket $version lässt sich nicht laden ($pquelle/$version/) – gibt es den Release, ist das Internet erreichbar?" >&2
        exit 1
    fi
    if ! curl -fsSL --retry 3 -m 60 -o "$tmp/SHA256SUMS" "$pquelle/$version/SHA256SUMS"; then
        rm -rf -- "$tmp"; echo "FEHLER: Die Prüfsummen (SHA256SUMS) zu $version lassen sich nicht laden." >&2; exit 1
    fi
    soll=$(awk -v f="$datei" '$2 == f || $2 == "*" f { print $1; exit }' "$tmp/SHA256SUMS")
    ist=$(sha256sum "$tmp/$datei" | cut -d' ' -f1)
    if [[ ! "$soll" =~ ^[0-9a-f]{64}$ || "$soll" != "$ist" ]]; then
        rm -rf -- "$tmp"
        echo "FEHLER: Die Prüfsumme von $datei passt nicht zu SHA256SUMS – Download unvollständig oder verändert. Nichts installiert." >&2
        exit 1
    fi
    echo "   ✓ Prüfsumme in Ordnung (SHA-256 ${ist:0:16}…)."
    while IFS= read -r zeile; do
        case "${zeile:0:1}" in -|d) ;; *) rm -rf -- "$tmp"; echo "FEHLER: Das Paket enthält etwas anderes als Dateien und Ordner." >&2; exit 1 ;; esac
    done < <(tar -tvzf "$tmp/$datei" 2>/dev/null || echo "?")
    while IFS= read -r name; do
        if [[ "$name" != "$praefix" && "$name" != "$praefix/" && "$name" != "$praefix/"* ]] || [[ "/$name/" == */../* ]]; then
            rm -rf -- "$tmp"; echo "FEHLER: Das Paket enthält einen unerwarteten Pfad („$name“)." >&2; exit 1
        fi
    done < <(tar -tzf "$tmp/$datei" 2>/dev/null || echo "/?")
    mkdir -p "$tmp/x"
    tar -xzf "$tmp/$datei" -C "$tmp/x" --no-same-owner --no-same-permissions \
        || { rm -rf -- "$tmp"; echo "FEHLER: Das Paket lässt sich nicht auspacken." >&2; exit 1; }
    for f in app/VertretungApi.dll betrieb/installieren.sh betrieb/gemeinsam.sh COMMIT STAND VERSION; do
        [[ -f "$tmp/x/$praefix/$f" ]] || { rm -rf -- "$tmp"; echo "FEHLER: Im Paket fehlt $f." >&2; exit 1; }
    done
    if [[ "$(head -n 1 "$tmp/x/$praefix/VERSION")" != "$version" ]]; then
        rm -rf -- "$tmp"; echo "FEHLER: Das Paket nennt eine andere Version als $version." >&2; exit 1
    fi
    ziel="$opt/einrichtung/$version"
    mkdir -p "$opt/einrichtung"
    rm -rf -- "$ziel"
    mv "$tmp/x/$praefix" "$ziel"
    rm -rf -- "$tmp"
    chown -R root:root "$ziel"
    echo "   Paket: $(head -n 1 "$ziel/STAND")"
    printf '   Diesen Stand installieren? [j/N] '
    read -r antwort || antwort=""
    case "${antwort,,}" in
        j|ja|y|yes) ;;
        *) rm -rf -- "$ziel"; echo "   Abgebrochen – nichts installiert."; exit 0 ;;
    esac
    if [[ -n "$wurzel" && "${PRUEF_NUR_VORLAUF:-}" == 1 ]]; then   # Prüfstand: hier anhalten
        printf 'WEITER: %s --aus-paket %s --paketquelle %s %s\n' "$ziel/betrieb/installieren.sh" "$ziel" "$pquelle" "${weiter[*]}"
        exit 0
    fi
    exec bash "$ziel/betrieb/installieren.sh" --aus-paket "$ziel" --paketquelle "$pquelle" "${weiter[@]}"
}

# Vorlauf aus dem Quellcode (Tests): Stand des Zweigs holen, bestätigen lassen, mit den Skripten dieses Commits neu starten.
vorlauf_quelle() {
    local wurzel="${PRUEF_WURZEL:-}" opt quelle repo commit antwort ziel zweig="" i j
    local -a weiter=()
    opt="$wurzel/opt/vertretung"; quelle="$opt/quelle"
    repo="https://github.com/schulsoftware-KI/Stundenplanprogramm.git"
    if [[ -n "$wurzel" && -n "${PRUEF_REPO:-}" ]]; then repo="$PRUEF_REPO"; fi
    # EB-1b: Zweig aus --zweig, VERTRETUNG_ZWEIG bzw. /etc/vertretung/zweig (sonst master)
    for (( i=1; i<=$#; i++ )); do
        if [[ "${!i}" == --zweig ]]; then
            j=$((i + 1))
            zweig="${!j:-}"
            [[ -n "$zweig" ]] || { echo "FEHLER: --zweig braucht einen Namen (z. B. --zweig weiterbau)." >&2; exit 1; }
        fi
    done
    if [[ -z "$zweig" ]]; then zweig="${VERTRETUNG_ZWEIG:-}"; fi
    if [[ -z "$zweig" && -s "$wurzel/etc/vertretung/zweig" ]]; then
        IFS= read -r zweig < "$wurzel/etc/vertretung/zweig" || true
        zweig="${zweig%"${zweig##*[![:space:]]}"}"
    fi
    zweig="${zweig:-master}"
    if [[ ! "$zweig" =~ ^[A-Za-z0-9][A-Za-z0-9._/-]{0,99}$ || "$zweig" == *..* || "$zweig" == *.lock || "$zweig" == */ ]]; then
        echo "FEHLER: „$zweig“ ist kein gültiger Zweig (Buchstaben, Ziffern, . _ - /)." >&2
        exit 1
    fi
    weiter=("$@")
    if [[ " $* " != *" --zweig "* ]]; then weiter+=(--zweig "$zweig"); fi

    echo
    echo "== Vertretung – Server einrichten (Bau aus dem Quellcode, Zweig $zweig) =="
    if ! command -v git >/dev/null; then
        echo "   git wird installiert …"
        DEBIAN_FRONTEND=noninteractive apt-get -q -o DPkg::Lock::Timeout=600 update >/dev/null \
            && DEBIAN_FRONTEND=noninteractive apt-get -y -q -o DPkg::Lock::Timeout=600 install --no-install-recommends git ca-certificates >/dev/null \
            || { echo "FEHLER: git lässt sich nicht installieren (apt-get)." >&2; exit 1; }
    fi
    mkdir -p "$opt"
    if [[ -d "$quelle/.git" ]]; then
        git -C "$quelle" fetch --quiet origin "+refs/heads/$zweig:refs/remotes/origin/$zweig" \
            || { echo "FEHLER: Das Repo bzw. der Zweig $zweig lässt sich nicht abrufen ($repo)." >&2; exit 1; }
    else
        rm -rf -- "$quelle"
        git clone --quiet --filter=blob:none --no-checkout --branch "$zweig" "$repo" "$quelle" \
            || { echo "FEHLER: Das Repo lässt sich nicht klonen ($repo, Zweig $zweig) – Internet, GitHub bzw. Name des Zweigs prüfen." >&2; exit 1; }
        git -C "$quelle" sparse-checkout set --cone VertretungApi
    fi
    commit=$(git -C "$quelle" rev-parse --verify "origin/$zweig^{commit}")
    echo "   Neuester Stand von $zweig:"
    git -C "$quelle" log -1 --date=format-local:'%d.%m.%Y %H:%M' --format='      %h · %cd · %s' "$commit"
    printf '   Diesen Stand installieren? [j/N] '
    read -r antwort || antwort=""
    case "${antwort,,}" in
        j|ja|y|yes) ;;
        *) echo "   Abgebrochen – nichts installiert."; exit 0 ;;
    esac
    if [[ -z "$(git -C "$quelle" ls-tree --name-only "$commit" VertretungApi/Betrieb/linux/gemeinsam.sh)" ]]; then
        echo "FEHLER: Dieser Stand enthält keine Linux-Skripte (VertretungApi/Betrieb/linux)." >&2
        exit 1
    fi
    ziel="$opt/einrichtung/${commit:0:12}"
    rm -rf -- "$ziel"
    mkdir -p "$ziel"
    git -C "$quelle" -c advice.detachedHead=false checkout --quiet --force --detach "$commit"
    git -C "$quelle" archive "$commit" VertretungApi/Betrieb | tar -x -C "$ziel"
    exec bash "$ziel/VertretungApi/Betrieb/linux/installieren.sh" --aus-quelle "$commit" "${weiter[@]}"
}

if [[ ! -f "$HIER/gemeinsam.sh" ]]; then
    vorlauf "$@"
fi
# shellcheck source=gemeinsam.sh
. "$HIER/gemeinsam.sh"
if [[ -n "$WURZEL" ]]; then
    PGDG_FP="${PRUEF_PGDG_FP:-$PGDG_FP}"; CADDY_FP="${PRUEF_CADDY_FP:-$CADDY_FP}"
fi
APT_LOG="$OPT/installieren-apt.log"
CODENAME="noble"
ADRESSE=""
ZEIGT=""        # Ergebnis von adresse_pruefen
DNS_TEXT=""
DB_PASSWORT=""
DB_PORT="5432"
DB_PASSWORT_NEU=0
NEUE_SCHLUESSEL=0
NEUE_PASSPHRASE=0
HTTPS_OK=0
NEUSTART_NOETIG=0   # EB-1b: Einstellungsdatei ergänzt – laufende API einmal neu starten
ZWEIG_ANGABE=""     # EB-1b: --zweig
PAKET_ANGABE=""     # PK: --aus-paket ORDNER (ausgepacktes Paket aus dem Vorlauf)
PAKETQUELLE_ANGABE=""   # PK: --paketquelle URL
BEZUG="quelle"      # PK: paket (fertiges Paket) | quelle (Bau aus dem Quellcode)
PAKET_VERSION=""    # PK: Name des Pakets (z. B. v1.2.0)

aufruf() {
    cat <<'EOF'
Aufruf (als root):
  bash installieren.sh                  einrichten bzw. Fehlendes ergänzen (Kopie aus einem Release: dessen Paket;
                                        Kopie aus dem Repo: Bau aus dem Quellcode von master)
  bash installieren.sh --version V      Paket V installieren (z. B. v1.2.0; nur bei der Erstinstallation)
  bash installieren.sh --paketquelle U  Pakete von U statt von den Releases auf GitHub (U/<version>/…, U/stabil.txt)
  bash installieren.sh --zweig NAME     Bau aus dem Quellcode eines anderen Zweigs als master (Tests; nur bei der Erstinstallation)
  installieren.sh --adresse NAME        andere Adresse (bequemer: vertretung adresse NAME)
  installieren.sh --ssh-passwort-aus    SSH nur noch mit Schlüssel (bequemer: vertretung ssh-passwort-aus)
EOF
}

apt_laufen() {   # apt-get mit Wartezeit auf die Paketsperre; Ausgabe ins Protokoll, bei Fehler die letzten Zeilen
    if ! apt-get -y -q -o DPkg::Lock::Timeout=600 -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold \
            "$@" >> "$APT_LOG" 2>&1; then
        tail -n 20 "$APT_LOG" | sed 's/^/      /' >&2
        fehler "apt-get $1 ist fehlgeschlagen (Protokoll: $APT_LOG)."
    fi
}

# ---------------------------------------------------------------------
#  1 Prüfen
# ---------------------------------------------------------------------
system_pruefen() {
    local name frei ram
    if [[ -z "$WURZEL" ]]; then
        name=$( . /etc/os-release; printf '%s|%s|%s' "${ID:-}" "${VERSION_ID:-}" "${PRETTY_NAME:-?}" )
        if [[ "${name%%|*}" != ubuntu || "$(cut -d'|' -f2 <<<"$name")" != 24.04 ]]; then
            warnung "Geprüft ist das Skript nur für Ubuntu 24.04 LTS (hier: ${name##*|})."
            frage_jn "Trotzdem weiter?" n || exit 1
        fi
        CODENAME=$( . /etc/os-release; printf '%s' "${VERSION_CODENAME:-noble}" )
    fi
    frei=$(df -Pk "${WURZEL:-/}" | awk 'NR == 2 { print int($4 / 1024 / 1024) }')
    ram=$(awk '/^MemTotal:/ { print int($2 / 1024) }' /proc/meminfo)
    info "Ubuntu ($CODENAME) · Speicher $ram MB · frei $frei GB"
    (( frei >= 6 )) || fehler "Zu wenig freier Platz ($frei GB; nötig sind etwa 6 GB für Pakete, Bau und Versionen)."
    if [[ "$BEZUG" == quelle ]]; then
        curl -fsS -m 20 -o /dev/null https://github.com || fehler "Keine Verbindung zu github.com – Internet prüfen."
    fi
    ok "System geprüft."
}

# ---------------------------------------------------------------------
#  3 Adresse (304): Name des VPS bei Hostinger, sonst <ip>.sslip.io, sonst eine eigene Domain
# ---------------------------------------------------------------------
oeffentliche_ipv4() {
    ip -4 -o addr show scope global 2>/dev/null | awk '{ split($4, a, "/"); print a[1] }' \
        | grep -vE '^(10\.|127\.|169\.254\.|172\.(1[6-9]|2[0-9]|3[01])\.|192\.168\.|100\.(6[4-9]|[7-9][0-9]|1[01][0-9]|12[0-7])\.)' \
        | head -n 1 || true
}

adresse_gueltig() {
    [[ ${#1} -le 253 && "$1" =~ ^([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$ ]]
}

# dns_adressen NAME → Zeilen „4 <IPv4>“ bzw. „6 <IPv6>“, wie das öffentliche DNS sie kennt (PB-E Befund 1).
# Nicht über getent: Auf dem VPS steht der eigene Name in /etc/hosts (127.0.1.1 srv….hstgr.cloud) – getent lieferte
# nur diese Adresse, und die Prüfung schlug sslip.io vor, obwohl das DNS stimmt. Gefragt werden deshalb direkt die
# DNS-Server, die der Rechner nach außen nutzt (bei systemd-resolved aus /run/systemd/resolve/resolv.conf) – nie ein
# Resolver auf diesem Rechner (127.0.0.53, dnsmasq …), denn der liest /etc/hosts mit. Antwortet keiner, bleibt getent,
# aber ohne Adressen dieses Rechners (127.*, 0.0.0.0, ::1).
dns_adressen() {
    local antwort
    if antwort=$(python3 - "$1" "$WURZEL" "${PRUEF_DNS_PORT:-}" <<'PY'
import os, secrets, socket, struct, sys

name, wurzel, port_text = sys.argv[1], sys.argv[2], sys.argv[3]
port = int(port_text) if (wurzel and port_text) else 53          # anderer Port nur im Prüfstand
lokal_erlaubt = bool(wurzel) and os.environ.get("PRUEF_DNS_LOKAL") == "1"

def server_lesen(pfad):
    erg = []
    try:
        with open(pfad, encoding="utf-8", errors="replace") as f:
            for zeile in f:
                teile = zeile.split()
                if len(teile) >= 2 and teile[0] == "nameserver":
                    erg.append(teile[1])
    except OSError:
        pass
    return erg

def lokal(adresse):   # Resolver auf diesem Rechner (bzw. unlesbar) → nicht fragen
    a = adresse.split("%", 1)[0]
    try:
        if ":" in a:
            b = socket.inet_pton(socket.AF_INET6, a)
            return b in (bytes(15) + b"\x01", bytes(16)) or (b[:12] == bytes(10) + b"\xff\xff" and b[12] == 127)
        return socket.inet_pton(socket.AF_INET, a)[0] in (0, 127)
    except OSError:
        return True

server = []
for pfad in ("/run/systemd/resolve/resolv.conf", "/etc/resolv.conf"):
    for s in server_lesen(wurzel + pfad):
        if s not in server and (lokal_erlaubt or not lokal(s)):
            server.append(s)

def anfrage(kennung, typ):
    q = b"".join(bytes([len(t)]) + t.encode("ascii") for t in name.rstrip(".").split(".")) + b"\0"
    return struct.pack(">HHHHHH", kennung, 0x0100, 1, 0, 0, 0) + q + struct.pack(">HH", typ, 1)

def name_ueberspringen(d, pos):
    while True:
        laenge = d[pos]
        if laenge == 0:
            return pos + 1
        if laenge & 0xC0 == 0xC0:
            return pos + 2
        pos += 1 + laenge

def auswerten(d, kennung, typ):   # → Liste (auch leer) bzw. None = unbrauchbar, weiter warten
    if len(d) < 12:
        return None
    k, flags, qd, an, _, _ = struct.unpack(">HHHHHH", d[:12])
    if k != kennung or not flags & 0x8000 or flags & 0x0200:
        return None
    if flags & 0x000F == 3:
        return []                     # NXDOMAIN – den Namen gibt es nicht
    if flags & 0x000F != 0:
        return None
    pos = 12
    for _ in range(qd):
        pos = name_ueberspringen(d, pos) + 4
    familie, soll = (socket.AF_INET, 4) if typ == 1 else (socket.AF_INET6, 16)
    erg = []
    for _ in range(an):               # auch über CNAME: der Resolver liefert die ganze Kette
        pos = name_ueberspringen(d, pos)
        rtyp, rklasse, _, laenge = struct.unpack(">HHIH", d[pos:pos + 10])
        pos += 10
        if rtyp == typ and rklasse == 1 and laenge == soll:
            erg.append(socket.inet_ntop(familie, d[pos:pos + laenge]))
        pos += laenge
    return erg

def fragen(server_adresse, typ):
    try:
        ziel = socket.getaddrinfo(server_adresse, port, type=socket.SOCK_DGRAM)[0]
    except (OSError, UnicodeError):
        return None
    for _ in range(2):
        kennung = secrets.randbelow(65535) + 1
        try:
            with socket.socket(ziel[0], socket.SOCK_DGRAM) as s:
                s.settimeout(3)
                s.connect(ziel[4])
                s.send(anfrage(kennung, typ))
                while True:
                    try:
                        erg = auswerten(s.recv(4096), kennung, typ)
                    except (IndexError, struct.error, ValueError):
                        erg = None
                    if erg is not None:
                        return erg
        except OSError:               # Zeitüberschreitung, nicht erreichbar
            continue
    return None

for s in server:
    v4 = fragen(s, 1)
    if v4 is None:
        continue
    for a in sorted(set(v4)):
        print("4", a)
    for a in sorted(set(fragen(s, 28) or [])):
        print("6", a)
    sys.exit(0)
sys.exit(1)
PY
    ); then
        printf '%s\n' "$antwort"
        return 0
    fi
    { getent ahostsv4 "$1" 2>/dev/null | awk '{ print "4 " $1 }' || true
      getent ahostsv6 "$1" 2>/dev/null | awk '{ print "6 " $1 }' || true
    } | grep -vE '^4 (127\.|0\.0\.0\.0$)|^6 (::1$|::$|::ffff:)' | LC_ALL=C sort -u || true
}

# adresse_pruefen NAME → ZEIGT = ok | v6 (eine IPv6-Adresse im DNS gehört nicht zu diesem Server) | nein;
# DNS_TEXT = die Adressen aus dem DNS (für die Meldung)
adresse_pruefen() {
    local ip4 antwort a4 a6 eigene6 x
    ip4=$(oeffentliche_ipv4)
    antwort=$(dns_adressen "$1")
    a4=$(awk '$1 == "4" { print $2 }' <<<"$antwort" | LC_ALL=C sort -u || true)
    a6=$(awk '$1 == "6" { print $2 }' <<<"$antwort" | LC_ALL=C sort -u || true)
    DNS_TEXT=$(printf '%s\n%s\n' "$a4" "$a6" | sed '/^$/d' | paste -sd ' ' || true)
    DNS_TEXT="DNS: ${DNS_TEXT:-keine Adresse}"
    ZEIGT=nein
    if [[ -z "$ip4" ]] || ! grep -xF "$ip4" >/dev/null <<<"$a4"; then return 0; fi
    if [[ -n "$a6" ]]; then
        eigene6=$(ip -6 -o addr show scope global 2>/dev/null | awk '{ split($4, a, "/"); print a[1] }' || true)
        for x in $a6; do
            if ! grep -xF "$x" >/dev/null <<<"$eigene6"; then ZEIGT=v6; return 0; fi
        done
    fi
    ZEIGT=ok
}

# adresse_fragen → ADRESSE
adresse_fragen() {
    local ip4 hn vorschlag="" name versuche=0
    ip4=$(oeffentliche_ipv4)
    if [[ -n "$ip4" ]]; then info "Öffentliche IPv4-Adresse: $ip4"; else warnung "Keine öffentliche IPv4-Adresse gefunden."; fi
    hn=$(hostname -f 2>/dev/null || hostname 2>/dev/null || true)
    hn="${hn,,}"
    ZEIGT=nein; DNS_TEXT=""
    if [[ "$hn" == *.* ]] && adresse_gueltig "$hn"; then adresse_pruefen "$hn"; fi
    if [[ "$ZEIGT" == ok ]]; then
        vorschlag="$hn"
        info "Vorschlag: der Name des Servers bei Hostinger – er zeigt öffentlich auf diese Adresse ($DNS_TEXT)."
    elif [[ -n "$ip4" ]]; then
        vorschlag="${ip4//./-}.sslip.io"
        info "Der Name des Servers (${hn:-?}) zeigt nicht öffentlich hierher${DNS_TEXT:+ ($DNS_TEXT)} – Vorschlag über sslip.io (kostenlos)."
        info "Hinweis: Alle Nutzer von sslip.io teilen sich bei Let's Encrypt eine Mengengrenze – klappt es nicht, später"
        info "„vertretung adresse <name>“ mit einem anderen Namen."
    fi
    info "Eine andere Adresse (z. B. eine eigene Domain) einfach eintippen; Enter übernimmt den Vorschlag."
    while true; do
        versuche=$((versuche + 1))
        (( versuche <= 5 )) || fehler "Keine gültige Adresse angegeben."
        name=$(eingabe "Adresse:" "$vorschlag")
        name="${name,,}"; name="${name%.}"
        if ! adresse_gueltig "$name"; then
            warnung "„$name“ ist kein gültiger Name (Beispiel: srv123456.hstgr.cloud)."
            continue
        fi
        adresse_pruefen "$name"
        case "$ZEIGT" in
            ok) ok "$name zeigt auf diesen Server ($DNS_TEXT)."; break ;;
            v6) warnung "$name hat eine IPv6-Adresse, die nicht zu diesem Server gehört ($DNS_TEXT) – Let's Encrypt prüft dann ggf. dort."
                if frage_jn "Trotzdem nehmen?" n; then break; fi ;;
            *)  warnung "$name zeigt (noch) nicht auf ${ip4:-diesen Server} ($DNS_TEXT)."
                if frage_jn "Trotzdem nehmen (z. B. weil der DNS-Eintrag gerade erst angelegt wurde)?" n; then break; fi ;;
        esac
    done
    ADRESSE="$name"
}

# ---------------------------------------------------------------------
#  4 System
# ---------------------------------------------------------------------
system_einrichten() {
    local erst="$1"
    if [[ "$(timedatectl show -p Timezone --value 2>/dev/null || true)" != "Europe/Berlin" ]]; then
        timedatectl set-timezone Europe/Berlin
        geaendert "Zeitzone des Servers: Europe/Berlin (die API rechnet ohnehin mit Betrieb:Zeitzone)"
    else
        ok "Zeitzone: Europe/Berlin"
    fi
    if (( erst )); then
        info "Updates des Systems (einige Minuten) …"
        apt_laufen update
        apt_laufen upgrade
        ok "System auf dem neuesten Stand."
    fi
    # Swap 2 GB gegen Speichermangel beim Bauen (F8)
    if [[ -n "$(swapon --show --noheadings 2>/dev/null || true)" ]]; then
        ok "Swap: vorhanden"
    else
        if [[ ! -f "$WURZEL/swapfile" ]]; then
            fallocate -l 2G "$WURZEL/swapfile" 2>/dev/null || dd if=/dev/zero of="$WURZEL/swapfile" bs=1M count=2048 status=none
            chmod 600 "$WURZEL/swapfile"
            mkswap "$WURZEL/swapfile" >/dev/null
        fi
        if swapon "$WURZEL/swapfile" 2>/dev/null; then
            if ! grep -qE '^/swapfile[[:space:]]' "$WURZEL/etc/fstab" 2>/dev/null; then
                echo "/swapfile none swap sw 0 0" >> "$WURZEL/etc/fstab"
            fi
            geaendert "Swap 2 GB (/swapfile)"
        else
            warnung "Swap ließ sich nicht einschalten – der Bau kann bei wenig Speicher scheitern."
        fi
    fi
    # Journal: höchstens 30 Tage bzw. 500 MB (317)
    if datei_setzen "$WURZEL/etc/systemd/journald.conf.d/60-vertretung.conf" 644 root:root <<'EOF'
# Vertretung (PB-1b, Entscheidung 317): Journal höchstens 30 Tage bzw. 500 MB.
[Journal]
SystemMaxUse=500M
MaxRetentionSec=30day
EOF
    then
        systemctl restart systemd-journald
        geaendert "Journal: höchstens 30 Tage bzw. 500 MB"
    else
        ok "Journal: 30 Tage / 500 MB"
    fi
}

# ---------------------------------------------------------------------
#  5 Pakete (314): PostgreSQL 17 und Caddy aus den offiziellen Quellen (Schlüssel mit Fingerabdruck geprüft),
#    .NET 10 aus Ubuntu; Sicherheitsupdates automatisch, Neustart bei Bedarf um 04:30 (F7)
# ---------------------------------------------------------------------
fingerabdruck() {
    local g fp
    g=$(mktemp -d)
    fp=$(GNUPGHOME="$g" gpg --batch --show-keys --with-colons "$1" 2>/dev/null | awk -F: '$1 == "fpr" && !x { print $10; x = 1 }' || true)
    rm -rf -- "$g"
    printf '%s' "$fp"
}

quelle_einrichten() {   # NAME SCHLÜSSEL-URL FINGERABDRUCK URI SUITE
    local name="$1" url="$2" fp="$3" uri="$4" suite="$5" schluessel="" k tmp
    for k in "$WURZEL/etc/apt/keyrings/$name.asc" "$WURZEL/etc/apt/keyrings/$name.gpg"; do
        if [[ -s "$k" && "$(fingerabdruck "$k")" == "$fp" ]]; then schluessel="$k"; fi
    done
    if [[ -z "$schluessel" ]]; then
        tmp=$(mktemp)
        curl -fsSL -m 60 "$url" -o "$tmp" || fehler "Der Schlüssel für $name lässt sich nicht laden ($url)."
        [[ "$(fingerabdruck "$tmp")" == "$fp" ]] \
            || fehler "Der Schlüssel von $url hat nicht den erwarteten Fingerabdruck $fp – abgebrochen."
        if head -c 64 "$tmp" | grep 'BEGIN PGP' >/dev/null; then schluessel="$WURZEL/etc/apt/keyrings/$name.asc"
        else schluessel="$WURZEL/etc/apt/keyrings/$name.gpg"; fi
        install -D -m 644 -o root -g root "$tmp" "$schluessel"
        rm -f "$tmp"
        geaendert "Paketquelle $name: Schlüssel geprüft (${fp: -16}) und abgelegt"
    fi
    if datei_setzen "$WURZEL/etc/apt/sources.list.d/$name.sources" 644 root:root <<EOF
Types: deb
URIs: $uri
Suites: $suite
Components: main
Signed-By: ${schluessel#"$WURZEL"}
EOF
    then geaendert "Paketquelle $name eingetragen"; else ok "Paketquelle $name: vorhanden"; fi
}

pakete_einrichten() {
    local laufzeiten
    local -a basis=(ca-certificates curl gnupg python3) dotnet=(aspnetcore-runtime-10.0)
    if [[ "$BEZUG" == quelle ]]; then basis+=(git); dotnet=(dotnet-sdk-10.0 aspnetcore-runtime-10.0); fi
    apt_laufen install --no-install-recommends "${basis[@]}"
    quelle_einrichten postgresql "$PGDG_SCHLUESSEL_URL" "$PGDG_FP" "https://apt.postgresql.org/pub/repos/apt" "$CODENAME-pgdg"
    quelle_einrichten caddy-stable "$CADDY_SCHLUESSEL_URL" "$CADDY_FP" "https://dl.cloudsmith.io/public/caddy/stable/deb/debian" "any-version"
    info "Pakete installieren (einige Minuten) …"
    apt_laufen update
    apt_laufen install --no-install-recommends "postgresql-$PG_VERSION" "postgresql-client-$PG_VERSION" caddy \
        "${dotnet[@]}" ufw unattended-upgrades fontconfig fonts-dejavu-core fonts-liberation2 \
        libicu74 tzdata openssl age
    laufzeiten=$(dotnet --list-runtimes 2>/dev/null || true)
    grep -E '^Microsoft\.AspNetCore\.App 10\.' >/dev/null <<<"$laufzeiten" \
        || fehler "Die ASP.NET-Laufzeit 10 fehlt nach der Installation (dotnet --list-runtimes)."
    ok "Pakete: PostgreSQL $PG_VERSION, Caddy $(caddy version 2>/dev/null | awk '{ print $1 }' || true), ASP.NET $(grep -E '^Microsoft\.AspNetCore\.App 10\.' <<<"$laufzeiten" | tail -n 1 | awk '{ print $2 }')$([[ "$BEZUG" == quelle ]] && printf ', .NET SDK %s' "$(dotnet --version 2>/dev/null || true)"), age $(age --version 2>/dev/null || true)"

    if datei_setzen "$WURZEL/etc/apt/apt.conf.d/52vertretung-unattended-upgrades" 644 root:root <<EOF
// Vertretung (PB-1b, 314, F7): Updates automatisch auch aus den Quellen von PostgreSQL und Caddy
// (zusätzlich zu den Sicherheitsupdates von Ubuntu); Neustart bei Bedarf um 04:30.
Unattended-Upgrade::Origins-Pattern {
        "origin=apt.postgresql.org,archive=$CODENAME-pgdg";
        "origin=cloudsmith/caddy/stable,archive=any-version";
};
Unattended-Upgrade::Automatic-Reboot "true";
Unattended-Upgrade::Automatic-Reboot-Time "04:30";
EOF
    then geaendert "Automatische Updates: Ubuntu-Sicherheit, PostgreSQL, Caddy; Neustart bei Bedarf 04:30"
    else ok "Automatische Updates: eingerichtet"; fi
    if datei_setzen "$WURZEL/etc/apt/apt.conf.d/21vertretung-auto-upgrades" 644 root:root <<'EOF'
// Vertretung (PB-1b): täglich Paketlisten holen und unattended-upgrades laufen lassen.
APT::Periodic::Update-Package-Lists "1";
APT::Periodic::Unattended-Upgrade "1";
EOF
    then geaendert "unattended-upgrades täglich"; fi
}

# ---------------------------------------------------------------------
#  6 Benutzer und Ordner
# ---------------------------------------------------------------------
benutzer_einrichten() {
    local eintrag name heim
    for eintrag in "$DIENST_BENUTZER:$DIENST_HEIM" "$BAU_BENUTZER:$BAU_HEIM"; do
        name="${eintrag%%:*}"; heim="${eintrag#*:}"
        if id "$name" >/dev/null 2>&1; then
            ok "Benutzer $name: vorhanden"
        else
            useradd --system --user-group --no-create-home --home-dir "$heim" --shell /usr/sbin/nologin "$name"
            geaendert "Benutzer $name angelegt (ohne Anmeldung)"
        fi
        mkdir -p "$heim"
        chown "$name:$name" "$heim"
        chmod 700 "$heim"
    done
    install -d -m 755 -o root -g root "$OPT" "$VERSIONEN"
    install -d -m 750 -o root -g "$DIENST_BENUTZER" "$ETC"
    install -d -m 700 -o "$DIENST_BENUTZER" -g "$DIENST_BENUTZER" "$SICHERUNGEN"
    # EB-E-1: kanal/paketquelle/zweig aus Schritt 2 gehören jetzt der Gruppe des Dienstes (die API liest den Zweig)
    if bezug_rechte_nachziehen; then geaendert "Rechte: kanal, paketquelle, zweig (root:$DIENST_BENUTZER, 640)"; fi
}

# ---------------------------------------------------------------------
#  8 Datenbank: Rolle und Datenbank „vertretung“ (Passwort zufällig, nie angezeigt, nie in der Befehlszeile)
# ---------------------------------------------------------------------
rolle_mit_passwort() {   # $1 = CREATE oder ALTER
    als_postgres_sql postgres <<EOF
SET log_min_error_statement TO 'panic';
$1 ROLE $DB_ROLLE LOGIN CREATEDB PASSWORD '$DB_PASSWORT';
EOF
}

datenbank_einrichten() {
    local zustand rolle db
    zustand=$(pg_lsclusters --no-header 2>/dev/null | awk -v v="$PG_VERSION" '$1 == v && $2 == "main" { print $4 }' || true)
    [[ -n "$zustand" ]] || fehler "PostgreSQL $PG_VERSION: Der Cluster „main“ fehlt (pg_lsclusters)."
    if [[ "$zustand" != online ]]; then
        systemctl start "postgresql@$PG_VERSION-main" || fehler "PostgreSQL $PG_VERSION startet nicht (journalctl -u postgresql@$PG_VERSION-main)."
    fi
    DB_PORT=$(pg_port)
    DB_PASSWORT=$(db_passwort_aus_einstellungen)
    rolle=$(als_postgres_sql postgres -Atc "SELECT 1 FROM pg_roles WHERE rolname = '$DB_ROLLE'")
    if [[ -z "$rolle" ]]; then
        if [[ -z "$DB_PASSWORT" ]]; then DB_PASSWORT=$(zufall 32); fi
        rolle_mit_passwort CREATE
        geaendert "Datenbank-Rolle $DB_ROLLE angelegt (Passwort erzeugt, nicht angezeigt)"
    elif [[ -z "$DB_PASSWORT" ]]; then
        warnung "Die Rolle $DB_ROLLE gibt es schon, aber keine Einstellungsdatei mit ihrem Passwort."
        frage_jn "Neues Passwort für $DB_ROLLE setzen (nötig, damit die API sich anmelden kann)?" j || fehler "Abgebrochen."
        DB_PASSWORT=$(zufall 32)
        rolle_mit_passwort ALTER
        DB_PASSWORT_NEU=1
        geaendert "Neues Passwort für die Rolle $DB_ROLLE (nicht angezeigt)"
    else
        als_postgres_sql postgres -c "ALTER ROLE $DB_ROLLE CREATEDB" >/dev/null
        ok "Datenbank-Rolle $DB_ROLLE: vorhanden"
    fi
    db=$(als_postgres_sql postgres -Atc "SELECT 1 FROM pg_database WHERE datname = '$DB_NAME'")
    if [[ -z "$db" ]]; then
        als_postgres_sql postgres -c "CREATE DATABASE $DB_NAME OWNER $DB_ROLLE ENCODING 'UTF8' TEMPLATE template0" >/dev/null
        geaendert "Datenbank $DB_NAME angelegt (PostgreSQL $PG_VERSION, Port $DB_PORT, nur localhost)"
    else
        ok "Datenbank $DB_NAME: vorhanden"
    fi
}

# ---------------------------------------------------------------------
#  9 Einstellungen und Schlüssel (300, 312): alles erzeugt, nichts im Repo
# ---------------------------------------------------------------------
einstellungen_schreiben() {
    local tmp jwt push
    tmp=$(mktemp "$EINSTELLUNGEN.XXXXXX")
    jwt=$(zufall 64); push=$(zufall 48)
    V_DB="Host=localhost;Port=$DB_PORT;Database=$DB_NAME;Username=$DB_ROLLE;Password=$DB_PASSWORT" \
    V_JWT="$jwt" V_PUSH="$push" V_HOSTS="$ADRESSE;localhost" V_SICHERUNGEN="${SICHERUNGEN#"$WURZEL"}" python3 - "$tmp" <<'PY'
import json, os, sys
e = os.environ
d = {
    "Database": {"Provider": "Postgres", "SchemaNachruesten": False},
    "ConnectionStrings": {"Postgres": e["V_DB"]},
    "Api": {"PushKey": e["V_PUSH"]},
    "Jwt": {"Key": e["V_JWT"]},
    "Betrieb": {"HttpsErzwingen": True, "Zeitzone": "Europe/Berlin", "Probebetrieb": True,
                "Sicherungsordner": e["V_SICHERUNGEN"]},
    "Proxy": {"Aktiv": True, "BekannteProxys": ["127.0.0.1", "::1"]},
    "Cors": {"Herkuenfte": []},
    "Zugriff": {"Schuladressen": [], "DesktopNurSchule": False, "AdminNurSchule": False},
    "AllowedHosts": e["V_HOSTS"],
    "Logging": {"LogLevel": {"Default": "Information", "Microsoft.AspNetCore": "Warning",
                             "Microsoft.EntityFrameworkCore": "Warning"}},
}
with open(sys.argv[1], "w", encoding="utf-8") as f:
    json.dump(d, f, indent=2, ensure_ascii=False)
    f.write("\n")
PY
    chown root:"$DIENST_BENUTZER" "$tmp"
    chmod 640 "$tmp"
    mv -f "$tmp" "$EINSTELLUNGEN"
}

einstellungen_einrichten() {
    local r=0
    if [[ -f "$EINSTELLUNGEN" ]]; then
        json_wert "$EINSTELLUNGEN" Api:PushKey >/dev/null 2>&1 || r=$?
        case "$r" in
            0) ok "Einstellungsdatei: vorhanden ($EINSTELLUNGEN)" ;;
            1) warnung "In $EINSTELLUNGEN fehlt Api:PushKey – die API meldet beim Start, was fehlt." ;;
            *) warnung "$EINSTELLUNGEN ist kein reines JSON (Kommentare?) – die API meldet beim Start, was nicht passt." ;;
        esac
        chown root:"$DIENST_BENUTZER" "$EINSTELLUNGEN"
        chmod 640 "$EINSTELLUNGEN"
        # EB-1b: Ordner der Vermerke für die Seite „Betrieb“ der App (fehlt in Dateien von vor EB-1b)
        local so=0
        sicherungsordner_eintragen || so=$?
        case "$so" in
            0) geaendert "Betrieb:Sicherungsordner eingetragen (Seite „Betrieb“ der App)"; NEUSTART_NOETIG=1 ;;
            2) warnung "Betrieb:Sicherungsordner ließ sich nicht eintragen (Datei kein reines JSON?) – die Seite „Betrieb“ zeigt die Sicherung dann nicht." ;;
        esac
        if (( DB_PASSWORT_NEU )); then
            JSON_WERT="Host=localhost;Port=$DB_PORT;Database=$DB_NAME;Username=$DB_ROLLE;Password=$DB_PASSWORT" \
                json_setzen "$EINSTELLUNGEN" ConnectionStrings:Postgres \
                || fehler "$EINSTELLUNGEN ist kein reines JSON – das neue Datenbankpasswort lässt sich nicht eintragen."
            geaendert "Neues Datenbankpasswort in die Einstellungsdatei eingetragen"
        fi
    else
        einstellungen_schreiben
        NEUE_SCHLUESSEL=1
        geaendert "Einstellungsdatei mit neuen Schlüsseln (Jwt:Key 64, Api:PushKey 48 Zeichen), Probebetrieb an"
    fi
    if datei_setzen "$ADRESSDATEI" 640 root:"$DIENST_BENUTZER" <<<"$ADRESSE"; then geaendert "Adresse gespeichert: $ADRESSE"; fi
    if datei_setzen "$PGPASS" 600 "$DIENST_BENUTZER:$DIENST_BENUTZER" <<<"localhost:$DB_PORT:*:$DB_ROLLE:$DB_PASSWORT"; then
        geaendert "Passwortdatei für die Sicherung ($PGPASS)"
    fi
    if [[ -s "$PASSPHRASE" ]]; then
        ok "Passphrase der Sicherung: vorhanden"
    else
        if [[ -n "$(neueste_sicherung)" ]]; then
            warnung "Es gibt Sicherungen, aber keine Passphrase – die alten Sicherungen lassen sich ohne die alte Passphrase nicht mehr öffnen."
        fi
        passphrase_erzeugen | datei_setzen "$PASSPHRASE" 640 root:"$DIENST_BENUTZER" || true
        NEUE_PASSPHRASE=1
        geaendert "Passphrase der Sicherung erzeugt"
    fi
    # EB-1b: Der öffentliche Schlüssel (vertretung sicherungsschluessel), seine Vorgänger (Kommentare „# bis …“) und
    # SICHERUNG_TAGE_RUECKWEG bleiben – sonst fiele die Sicherung nach einem zweiten Lauf still auf gpg zurück.
    local conf behalten=""
    if [[ -f "$SICHERUNG_CONF" ]]; then
        behalten=$(grep -E '^(SICHERUNG_EMPFAENGER|SICHERUNG_TAGE_RUECKWEG)=|^# bis ' "$SICHERUNG_CONF" || true)
    fi
    conf=$(cat <<EOF
# Vertretung – Einstellungen für Betrieb/sicherung.sh (angelegt von installieren.sh, PB-1b)
PGHOST=localhost
PGPORT=$DB_PORT
PGUSER=$DB_ROLLE
PGDATABASE=$DB_NAME
PGPASSFILE=$PGPASS
SICHERUNG_ORDNER=$SICHERUNGEN
SICHERUNG_PASSPHRASE_DATEI=$PASSPHRASE
SICHERUNG_TAGE=30
EOF
)
    if [[ -n "$behalten" ]]; then conf+=$'\n'"$behalten"; fi
    if printf '%s\n' "$conf" | datei_setzen "$SICHERUNG_CONF" 640 root:"$DIENST_BENUTZER"
    then geaendert "Einstellungen der Sicherung ($SICHERUNG_CONF)"; else ok "Einstellungen der Sicherung: vorhanden"; fi
}

# ---------------------------------------------------------------------
#  10 Dienst
# ---------------------------------------------------------------------
dienst_einrichten() {
    local version="$1"
    if [[ "$(version_aktiv)" != "$version" ]]; then
        dienst_umstellen "$version"
        geaendert "Version $(basename "$version") ist die laufende"
    elif einheiten_einspielen "$version/betrieb"; then
        geaendert "systemd-Units erneuert"
    fi
    if ! systemctl is-enabled --quiet "$DIENST" 2>/dev/null; then
        systemctl enable "$DIENST" >/dev/null 2>&1
        geaendert "Dienst startet mit dem Server"
    fi
    if (( NEUSTART_NOETIG )) && systemctl is-active --quiet "$DIENST"; then
        systemctl stop "$DIENST" 2>/dev/null || true
        dienst_starten_pruefen || fehler "Die API startet nach der Ergänzung der Einstellungsdatei nicht (Meldung oben)."
        geaendert "Dienst neu gestartet (Einstellungsdatei ergänzt)"
    elif systemctl is-active --quiet "$DIENST" && gesund_lokal; then
        ok "Dienst läuft und antwortet."
    else
        systemctl stop "$DIENST" 2>/dev/null || true
        dienst_starten_pruefen || fehler "Die API startet nicht (Meldung oben). Nach der Korrektur installieren.sh noch einmal starten."
        geaendert "Dienst gestartet"
    fi
    migrationen_pruefen "$version" || fehler "Die Datenbank ist nicht auf dem Stand des Programms (siehe oben)."
}

# ---------------------------------------------------------------------
#  11 Firewall (ufw; die Firewall im hPanel bleibt aus, F6)
# ---------------------------------------------------------------------
ssh_ports() {
    local p
    p=$(sshd -T 2>/dev/null | awk '$1 == "port" { print $2 }' | LC_ALL=C sort -u || true)
    printf '%s' "${p:-22}"
}

firewall_einrichten() {
    local p vorher nachher
    vorher=$(ufw status verbose 2>/dev/null || true)
    for p in $(ssh_ports); do ufw allow "$p/tcp" comment 'SSH (auch Browser-Terminal von Hostinger)' >/dev/null; done
    ufw allow 80/tcp comment 'HTTP (Zertifikat, Umleitung auf HTTPS)' >/dev/null
    ufw allow 443 comment 'HTTPS (TCP und HTTP/3)' >/dev/null
    ufw default deny incoming >/dev/null
    ufw default allow outgoing >/dev/null
    if ! grep -E '^Status: active' >/dev/null <<<"$vorher"; then
        ufw --force enable >/dev/null
    fi
    nachher=$(ufw status verbose 2>/dev/null || true)
    if [[ "$vorher" != "$nachher" ]]; then
        geaendert "Firewall (ufw): nur SSH ($(ssh_ports | paste -sd ' ')), 80, 443 von außen"
    else
        ok "Firewall (ufw): aktiv – SSH, 80, 443"
    fi
}

# ---------------------------------------------------------------------
#  12 Caddy (HTTPS mit Let's Encrypt, ohne Zugriffsprotokoll)
# ---------------------------------------------------------------------
https_pruefen() {   # $1 = Startzeit für das Log von Caddy
    local i seit="${1:-$(date +%s)}"
    info "Warte auf das Zertifikat für $ADRESSE (bis zu 2 Minuten) …"
    for (( i=0; i<24; i++ )); do
        if gesund_aussen "$ADRESSE"; then
            HTTPS_OK=1
            ok "https://$ADRESSE antwortet – Zertifikat ist da."
            return 0
        fi
        sleep 5
    done
    HTTPS_OK=0
    warnung "https://$ADRESSE antwortet nicht. Aus dem Log von Caddy:"
    journalctl -u caddy --since "@$seit" -o cat --no-pager 2>/dev/null \
        | grep -iE 'error|challenge|rate|too many|unauthorized|timeout|dns|refused' | tail -n 8 | cut -c1-240 | sed 's/^/      /' >&2 || true
    info "Häufige Ursachen: Der Name zeigt nicht hierher (DNS) · Port 80/443 zu (Firewall im hPanel – soll aus sein) ·"
    info "Mengengrenze von Let's Encrypt (bei sslip.io häufig; je Name höchstens 5 neue Zertifikate in 7 Tagen)."
    info "Später erneut versuchen: vertretung adresse <name>   (Log: vertretung log caddy)"
    return 0
}

ports_belegt() {   # andere Programme auf 80/443 (z. B. ein Webserver der Vorlage) verhindern das Zertifikat
    local belegt
    command -v ss >/dev/null || return 0
    belegt=$(ss -Hltnp 2>/dev/null | awk '$4 ~ /:(80|443)$/' | grep -v '"caddy"' || true)
    if [[ -n "$belegt" ]]; then
        warnung "Port 80 bzw. 443 ist von einem anderen Programm belegt – Caddy bekommt dann kein Zertifikat:"
        printf '%s\n' "$belegt" | cut -c1-200 | sed 's/^/      /' >&2
        info "Abhilfe: dieses Programm entfernen bzw. abschalten (z. B. systemctl disable --now apache2) und dann"
        info "bash installieren.sh noch einmal starten."
    fi
    return 0
}

caddy_einrichten() {   # $1 = Version (für die Vorlage)
    local vorlage="$1/betrieb/Caddyfile.vorlage" seit neu
    [[ -f "$vorlage" ]] || fehler "Die Vorlage $vorlage fehlt."
    ports_belegt
    if [[ -f "$CADDYFILE" && ! -f "$CADDYFILE.vor-vertretung" ]] && ! grep 'Vertretung' "$CADDYFILE" >/dev/null; then
        cp -p "$CADDYFILE" "$CADDYFILE.vor-vertretung"
    fi
    seit=$(date +%s)
    neu=$(mktemp "$OPT/Caddyfile.neu.XXXXXX")
    sed "s/@ADRESSE@/$ADRESSE/g" "$vorlage" > "$neu"
    if [[ ! -f "$CADDYFILE" ]] || ! cmp -s "$neu" "$CADDYFILE"; then
        # Korrektur-Commit: erst prüfen, dann tauschen – ein ungültiges Caddyfile ersetzt nie das laufende.
        if ! caddy validate --config "$neu" --adapter caddyfile > "$OPT/caddy-pruefung.log" 2>&1; then
            rm -f -- "$neu"
            tail -n 10 "$OPT/caddy-pruefung.log" | sed 's/^/      /' >&2
            fehler "Das neue Caddyfile ist ungültig – das bisherige bleibt (Protokoll: $OPT/caddy-pruefung.log)."
        fi
        datei_setzen "$CADDYFILE" 644 root:root < "$neu" || true
        rm -f -- "$neu"
        systemctl enable caddy >/dev/null 2>&1 || true
        systemctl reload-or-restart caddy
        geaendert "Caddy für https://$ADRESSE eingerichtet"
    else
        rm -f -- "$neu"
        chmod 644 "$CADDYFILE"; chown root:root "$CADDYFILE"
        systemctl enable caddy >/dev/null 2>&1 || true
        if ! systemctl is-active --quiet caddy; then systemctl start caddy; fi
        ok "Caddy: eingerichtet für $ADRESSE"
    fi
    https_pruefen "$seit"
}

# ---------------------------------------------------------------------
#  13 Sicherung (316): Timer 01:30 täglich, monatlich --pruefen, erste Sicherung sofort
# ---------------------------------------------------------------------
sicherung_einrichten() {
    local t
    for t in vertretung-sicherung.timer vertretung-pruefung.timer; do
        if systemctl is-enabled --quiet "$t" 2>/dev/null && systemctl is-active --quiet "$t"; then
            ok "Timer $t: aktiv"
        else
            systemctl enable --now "$t" >/dev/null 2>&1
            geaendert "Timer $t aktiv"
        fi
    done
    if [[ -n "$(neueste_sicherung)" ]]; then
        ok "Sicherungen vorhanden (neueste: $(basename "$(neueste_sicherung)"))"
    elif systemctl start vertretung-sicherung.service; then
        geaendert "Erste Sicherung: $(basename "$(neueste_sicherung)")"
    else
        warnung "Die erste Sicherung ist fehlgeschlagen – journalctl -u vertretung-sicherung (später: vertretung sicherung)"
    fi
}

# ---------------------------------------------------------------------
#  14 SSH (305, F6): Passwortanmeldung nur nach Rückfrage abschalten – und nur, wenn ein Schlüssel hinterlegt ist
# ---------------------------------------------------------------------
ssh_einrichten() {   # $1 = „befehl“ (vertretung ssh-passwort-aus) oder leer (Einrichtung)
    local datei="$WURZEL/etc/ssh/sshd_config.d/01-vertretung.conf" schluessel="$WURZEL/root/.ssh/authorized_keys"
    if [[ -f "$datei" ]]; then
        ok "SSH: Anmeldung nur mit Schlüssel (Passwortanmeldung ist aus; zurück: $datei löschen, systemctl reload ssh)"
        return 0
    fi
    if [[ ! -s "$schluessel" ]] || ! grep -E '^[^#]*(ssh-|ecdsa-|sk-)' "$schluessel" >/dev/null; then
        if [[ "${1:-}" == befehl ]]; then fehler "In $schluessel ist kein SSH-Schlüssel hinterlegt (hPanel → VPS → SSH-Schlüssel)."; fi
        info "SSH: kein Schlüssel hinterlegt – die Passwortanmeldung bleibt (später: vertretung ssh-passwort-aus)."
        return 0
    fi
    info "In $schluessel stehen diese Schlüssel:"
    ssh-keygen -lf "$schluessel" 2>/dev/null | sed 's/^/      /' || true
    info "Darunter kann der vorübergehende Schlüssel des Browser-Terminals (Webkonsole) von Hostinger sein – Kommentar"
    info "„hostinger-managed-key“. Er bleibt in der Datei stehen und gilt nur bis zu seiner Ablaufzeit (expiry-time); beim"
    info "nächsten Öffnen legt Hostinger einen neuen an. Abschalten nur, wenn du dich mit deinem eigenen Schlüssel schon"
    info "vom PC aus angemeldet hast."
    if ! frage_jn "SSH-Passwortanmeldung abschalten (nur noch Schlüssel; das Browser-Terminal geht weiter)?" n; then
        info "SSH: Passwortanmeldung bleibt (später: vertretung ssh-passwort-aus)."
        return 0
    fi
    datei_setzen "$datei" 644 root:root <<'EOF' || true
# Vertretung (PB-1b, 305): SSH nur mit Schlüssel. Root bleibt mit Schlüssel erlaubt – das Browser-Terminal von
# Hostinger meldet sich mit einem vorübergehenden Schlüssel an. Rückgängig: Datei löschen, systemctl reload ssh.
PasswordAuthentication no
KbdInteractiveAuthentication no
PermitRootLogin prohibit-password
EOF
    if ! sshd -t 2>/dev/null; then
        rm -f "$datei"
        fehler "sshd lehnt die Einstellung ab – nichts geändert."
    fi
    systemctl reload ssh 2>/dev/null || systemctl reload sshd 2>/dev/null || true
    geaendert "SSH: Passwortanmeldung aus, nur noch Schlüssel"
}

# ---------------------------------------------------------------------
#  --adresse NAME
# ---------------------------------------------------------------------
adresse_aendern() {
    local aktiv alt hosts name="${1:-}"
    aktiv=$(version_aktiv)
    [[ -n "$aktiv" ]] || fehler "Hier ist noch nichts eingerichtet – erst installieren.sh."
    alt=$(head -n 1 "$ADRESSDATEI" 2>/dev/null || true)
    [[ -n "$name" ]] || fehler "Aufruf: vertretung adresse <name>   (jetzt: ${alt:-?})"
    name="${name,,}"; name="${name%.}"
    adresse_gueltig "$name" || fehler "„$name“ ist kein gültiger Name (Beispiel: srv123456.hstgr.cloud)."
    schritt "Adresse ändern"
    info "Öffentliche IPv4-Adresse: $(oeffentliche_ipv4)"
    adresse_pruefen "$name"
    case "$ZEIGT" in
        ok) ok "$name zeigt auf diesen Server ($DNS_TEXT)." ;;
        v6) warnung "$name hat eine IPv6-Adresse, die nicht zu diesem Server gehört ($DNS_TEXT)."
            frage_jn "Trotzdem nehmen?" n || return 0 ;;
        *)  warnung "$name zeigt (noch) nicht auf diesen Server ($DNS_TEXT)."
            frage_jn "Trotzdem nehmen?" n || return 0 ;;
    esac
    ADRESSE="$name"
    hosts=$(json_wert "$EINSTELLUNGEN" AllowedHosts 2>/dev/null || true)
    if [[ "$ADRESSE" == "$alt" && "$hosts" == "$ADRESSE;localhost" ]]; then
        # Korrektur-Commit: dieselbe Adresse noch einmal – die API läuft weiter, nur Caddy wird abgeglichen.
        ok "Adresse unverändert ($ADRESSE), AllowedHosts stimmt – die API läuft ohne Neustart weiter."
    else
        JSON_WERT="$ADRESSE;localhost" json_setzen "$EINSTELLUNGEN" AllowedHosts \
            || fehler "$EINSTELLUNGEN ist kein reines JSON – AllowedHosts bitte von Hand auf „$ADRESSE;localhost“ setzen."
        datei_setzen "$ADRESSDATEI" 640 root:"$DIENST_BENUTZER" <<<"$ADRESSE" || true
        ok "AllowedHosts: $ADRESSE;localhost"
        systemctl stop "$DIENST" 2>/dev/null || true
        dienst_starten_pruefen || fehler "Die API startet mit der neuen Adresse nicht (Meldung oben)."
    fi
    caddy_einrichten "$aktiv"
    if (( HTTPS_OK )); then ok "Fertig: https://$ADRESSE"; fi
}

# ---------------------------------------------------------------------
#  EB-1b (341, 376): Zweig – bei der Erstinstallation aus --zweig (Vorlauf), sonst aus /etc/vertretung/zweig
# ---------------------------------------------------------------------
# PK (423): Paket – Kanal (stabil bzw. vorab) und Quelle der Pakete; bei der Erstinstallation aus dem Paketnamen und
# --paketquelle, danach bleiben die Dateien, wie sie sind (ändern: vertretung kanal <name>)
bezug_einrichten() {
    local erst="$1" kanal zweig=""
    if (( erst )); then
        if [[ -s "$KANALDATEI" ]]; then kanal=$(kanal_lesen); else kanal=$(kanal_fuer_version "$PAKET_VERSION"); fi
        if [[ -f "$PAKET_ANGABE/ZWEIG" ]]; then zweig=$(head -n 1 "$PAKET_ANGABE/ZWEIG"); fi
        if [[ -n "$PAKETQUELLE_ANGABE" ]] && ! paketquelle_gueltig "$PAKETQUELLE_ANGABE"; then
            fehler "„$PAKETQUELLE_ANGABE“ ist keine gültige Paketquelle (https://…)."
        fi
        bezug_dateien_setzen "$kanal" "$PAKETQUELLE_ANGABE" "$zweig"
    fi
    ok "Bezug: Pakete, Kanal $(kanal_lesen) (Quelle: $(paketquelle_lesen))"
}

zweig_einrichten() {
    if [[ -n "$ZWEIG_ANGABE" && -s "$ZWEIGDATEI" && "$ZWEIG_ANGABE" != "$REPO_ZWEIG" ]]; then
        fehler "Dieser Server folgt $REPO_ZWEIG – wechseln mit: vertretung zweig $ZWEIG_ANGABE"
    fi
    if [[ -n "$ZWEIG_ANGABE" ]]; then REPO_ZWEIG="$ZWEIG_ANGABE"; fi
    if datei_setzen "$ZWEIGDATEI" 640 "$(bezug_eigentuemer)" <<<"$REPO_ZWEIG"; then
        geaendert "Zweig: $REPO_ZWEIG ($ZWEIGDATEI)"
    else
        ok "Zweig: $REPO_ZWEIG"
    fi
}

# ---------------------------------------------------------------------
#  Einrichten
# ---------------------------------------------------------------------
einrichten() {
    local commit="$1" aktiv erst=0 version push="" pass="" konten
    aktiv=$(version_aktiv)
    if [[ -z "$aktiv" ]]; then
        if [[ -n "$PAKET_ANGABE" ]]; then
            [[ -s "$PAKET_ANGABE/COMMIT" && -s "$PAKET_ANGABE/VERSION" ]] || fehler "$PAKET_ANGABE ist kein ausgepacktes Paket."
            BEZUG=paket
            commit=$(head -n 1 "$PAKET_ANGABE/COMMIT")
            PAKET_VERSION=$(head -n 1 "$PAKET_ANGABE/VERSION")
        else
            [[ -n "$commit" ]] || vorlauf    # holt Paket bzw. Stand, fragt und startet neu (kehrt nicht zurück)
        fi
        erst=1
    else
        commit=$(cat "$aktiv/COMMIT")
        if [[ -s "$aktiv/VERSION" ]]; then BEZUG=paket; PAKET_VERSION=$(head -n 1 "$aktiv/VERSION"); fi
    fi

    schritt "1/15 Prüfen"
    system_pruefen

    schritt "2/15 Stand"
    if (( erst )); then info "Erstinstallation"; else info "Eingerichtet – ein zweiter Lauf ergänzt nur, was fehlt (Update: vertretung aktualisieren)."; fi
    if [[ "$BEZUG" == paket ]]; then
        if [[ -n "$aktiv" ]]; then info "Paket: $(head -n 1 "$aktiv/STAND")"; else info "Paket: $(head -n 1 "$PAKET_ANGABE/STAND")"; fi
        bezug_einrichten "$erst"
    else
        if [[ -n "$aktiv" ]]; then info "Stand: $(head -n 1 "$aktiv/STAND")"; else info "Stand: $(commit_text "$commit")"; fi
        zweig_einrichten
    fi

    schritt "3/15 Adresse"
    if [[ -s "$ADRESSDATEI" ]]; then
        ADRESSE=$(head -n 1 "$ADRESSDATEI")
        ok "Adresse: $ADRESSE (ändern: vertretung adresse <name>)"
    else
        adresse_fragen
    fi

    schritt "4/15 System"
    system_einrichten "$erst"

    schritt "5/15 Pakete"
    pakete_einrichten

    schritt "6/15 Benutzer und Ordner"
    benutzer_einrichten

    schritt "7/15 Programm"
    if [[ "$BEZUG" == paket ]]; then
        version=$(version_fuer_paket "$PAKET_VERSION")
        if [[ -n "$version" ]]; then
            ok "Paket: $(version_text "$version")"
        else
            paket_uebernehmen "$PAKET_ANGABE" || fehler "Das Paket ließ sich nicht übernehmen (Meldung oben)."
            version="$NEUE_VERSION"
            geaendert "Paket $PAKET_VERSION übernommen"
        fi
    else
        version=$(version_fuer_commit "$commit")
        if [[ -n "$version" ]]; then
            ok "Gebaut: $(version_text "$version")"
        else
            programm_bauen "$commit" || fehler "Der Bau ist fehlgeschlagen (Protokoll: $BAU_LOG). Nach einer Korrektur installieren.sh noch einmal starten."
            version="$NEUE_VERSION"
            geaendert "Programm gebaut"
        fi
    fi

    schritt "8/15 Datenbank"
    datenbank_einrichten

    schritt "9/15 Einstellungen und Schlüssel"
    einstellungen_einrichten

    schritt "10/15 Dienst"
    dienst_einrichten "$version"

    schritt "11/15 Firewall"
    firewall_einrichten

    schritt "12/15 Caddy (HTTPS)"
    caddy_einrichten "$version"

    schritt "13/15 Sicherung"
    sicherung_einrichten

    schritt "14/15 SSH"
    ssh_einrichten

    schritt "15/15 Abschluss"
    rm -rf -- "$OPT/einrichtung"
    if (( NEUE_SCHLUESSEL )); then push=$(json_wert "$EINSTELLUNGEN" Api:PushKey); fi
    if (( NEUE_PASSPHRASE )); then pass=$(cat "$PASSPHRASE"); fi
    if [[ -n "$push" || -n "$pass" ]]; then
        info "Diese Werte erscheinen nur jetzt (später: vertretung schluessel):"
        geheimnisse_zeigen "$ADRESSE" "$push" "$pass"
    fi
    konten=$(anzahl_konten)
    if [[ "$konten" == "0" ]]; then
        info "Erstes Admin-Konto (Benutzername admin) – das Startpasswort steht nur hier:"
        programm_ausfuehren admin-anlegen || warnung "admin-anlegen ist fehlgeschlagen – später: vertretung admin-anlegen"
        erst=1
    fi
    echo
    if (( ${#GEAENDERT[@]} == 0 )); then
        ok "Nichts geändert – alles war schon eingerichtet."
    else
        ok "Fertig (${#GEAENDERT[@]} Änderung(en))."
    fi
    if (( HTTPS_OK && erst )); then
        info "Nächste Schritte: Browser → https://$ADRESSE → Band „Probebetrieb – nur Testdaten“ → anmelden als admin"
        info "mit dem Startpasswort → eigenes Passwort → zweiter Faktor (Microsoft Authenticator)."
    elif (( ! HTTPS_OK )); then
        warnung "HTTPS steht noch nicht – siehe oben (vertretung adresse <name>, vertretung log caddy)."
    fi
    info "Befehle: vertretung hilfe · Zustand: vertretung status"
    info "Anleitung: docs/Server_einrichten_und_betreiben.md im Repo (github.com/schulsoftware-KI/Stundenplanprogramm)"
    info "Echtbetrieb später: vertretung sicherungsschluessel, dann vertretung echtbetrieb (Anleitung, Teil 7 und 8)."
}

main() {
    local modus=einrichten commit="" name=""
    while (( $# > 0 )); do
        case "$1" in
            --aus-quelle)       commit="${2:-}"; shift $(( $# > 1 ? 2 : 1 )) ;;
            --zweig)            ZWEIG_ANGABE="${2:-}"; shift $(( $# > 1 ? 2 : 1 ))
                                zweig_gueltig "$ZWEIG_ANGABE" || fehler "„$ZWEIG_ANGABE“ ist kein gültiger Zweig (Buchstaben, Ziffern, . _ - /)." ;;
            --aus-paket)        PAKET_ANGABE="${2:-}"; shift $(( $# > 1 ? 2 : 1 )) ;;
            --paketquelle)      PAKETQUELLE_ANGABE="${2:-}"; shift $(( $# > 1 ? 2 : 1 )) ;;
            --version)          [[ -z "$(version_aktiv)" ]] || fehler "Hier ist schon eine Version installiert – Update: vertretung aktualisieren ${2:-}"
                                fehler "--version gilt nur für das Skript aus dem Repo bzw. aus einem Release (Erstinstallation)." ;;
            --adresse)          modus=adresse; name="${2:-}"; shift $(( $# > 1 ? 2 : 1 )) ;;
            --ssh-passwort-aus) modus=ssh; shift ;;
            -h|--hilfe)         aufruf; return 0 ;;
            *)                  aufruf >&2; fehler "Unbekannte Angabe „$1“." ;;
        esac
    done
    pruefe_root
    sperren
    case "$modus" in
        adresse)    adresse_aendern "$name" ;;
        ssh)        schritt "SSH"; ssh_einrichten befehl ;;
        einrichten) einrichten "$commit" ;;
    esac
}

if [[ "${BASH_SOURCE[0]}" == "$0" ]]; then main "$@"; fi
