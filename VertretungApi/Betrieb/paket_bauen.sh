#!/usr/bin/env bash
# shellcheck disable=SC1111
# =====================================================================
#  Vertretung – Serverpaket zusammenstellen (PK, Entscheidungen 421–422)
#
#  Läuft im Workflow .github/workflows/serverpaket.yml nach „dotnet publish“ (bei jedem Push zur Probe, bei einem Tag v… für
#  den Release); lässt sich auch lokal unter Linux starten. Erzeugt im Ausgabeordner:
#    vertretung-server-<version>.tar.gz   Ordner vertretung-server-<version>/ mit
#                                         app/        Ergebnis von dotnet publish (wie programm_bauen auf dem Server)
#                                         betrieb/    VertretungApi/Betrieb/linux/* und sicherung.sh (Skripte und Units)
#                                         COMMIT, MIGRATIONEN, STAND, VERSION, ZWEIG
#    installieren.sh                      Kopie mit eingesetztem Paketnamen (PAKET_VERSION_EINGEBAUT) – lädt genau dieses Paket
#    SHA256SUMS                           Prüfsummen beider Dateien (installieren.sh prüft das Archiv damit)
#
#  Aufruf: paket_bauen.sh --app ORDNER --version vX.Y.Z[-vorab] --ausgabe ORDNER
#  Commit und Zweig kommen aus git (im Workflow: Checkout mit fetch-depth 0); für Tests: PAKET_COMMIT, PAKET_ZWEIG.
#  Das Archiv ist reproduzierbar: Eigentümer 0:0, feste Rechte, sortiert, Zeit = Zeit des Commits.
# =====================================================================
set -euo pipefail
umask 022
export LC_ALL=C.UTF-8

fehler() { printf 'FEHLER: %s\n' "$*" >&2; exit 1; }

APP="" VERSION="" AUSGABE=""
while (( $# > 0 )); do
    case "$1" in
        --app)      APP="${2:-}"; shift 2 ;;
        --version)  VERSION="${2:-}"; shift 2 ;;
        --ausgabe)  AUSGABE="${2:-}"; shift 2 ;;
        *)          fehler "Unbekannte Angabe „$1“ (Aufruf: paket_bauen.sh --app ORDNER --version vX.Y.Z --ausgabe ORDNER)." ;;
    esac
done
[[ -n "$APP" && -n "$VERSION" && -n "$AUSGABE" ]] || fehler "Aufruf: paket_bauen.sh --app ORDNER --version vX.Y.Z --ausgabe ORDNER"
# Gleiches Muster wie PAKET_MUSTER in linux/gemeinsam.sh und im Vorlauf von installieren.sh
[[ "$VERSION" =~ ^v[0-9]{1,4}\.[0-9]{1,4}\.[0-9]{1,4}(-[0-9A-Za-z][0-9A-Za-z.-]{0,40})?$ ]] \
    || fehler "„$VERSION“ ist kein gültiger Paketname (z. B. v1.2.0 bzw. v1.2.0-wb.1)."
[[ -f "$APP/VertretungApi.dll" ]] || fehler "In $APP fehlt VertretungApi.dll (zuerst dotnet publish)."
if [[ -n "$(find "$APP" ! -type f ! -type d -print -quit)" ]]; then fehler "$APP enthält Verweise oder besondere Dateien."; fi

HIER="$(cd "$(dirname "$(readlink -f "${BASH_SOURCE[0]}")")" && pwd)"   # VertretungApi/Betrieb
API="$(dirname "$HIER")"                                                   # VertretungApi
REPO="$(dirname "$API")"

COMMIT="${PAKET_COMMIT:-$(git -C "$REPO" rev-parse HEAD)}"
[[ "$COMMIT" =~ ^[0-9a-f]{40}$ ]] || fehler "Commit „$COMMIT“ ist ungültig."
if [[ -n "${PAKET_ZWEIG:-}" ]]; then
    ZWEIG="$PAKET_ZWEIG"
else
    # Zweig, der den Commit enthält (master vor weiterbau vor anderen) – nur zur Anzeige auf der Seite „Betrieb“ der App
    mapfile -t zweige < <(git -C "$REPO" branch -r --contains "$COMMIT" 2>/dev/null | sed -e 's#^[ *]*origin/##' -e '/->/d' || true)
    ZWEIG="unbekannt"
    for z in master weiterbau "${zweige[@]}"; do
        for y in "${zweige[@]}"; do
            if [[ "$y" == "$z" ]]; then ZWEIG="$z"; break 2; fi
        done
    done
fi
[[ "$ZWEIG" =~ ^[A-Za-z0-9][A-Za-z0-9._/-]{0,99}$ && "$ZWEIG" != *..* ]] || ZWEIG="unbekannt"
if [[ -n "${PAKET_ZEIT:-}" ]]; then
    ZEIT="$PAKET_ZEIT"
else
    ZEIT=$(git -C "$REPO" log -1 --format=%ct "$COMMIT")
fi
[[ "$ZEIT" =~ ^[0-9]+$ ]] || fehler "Zeit des Commits unbekannt."

NAME="vertretung-server-$VERSION"
ARBEIT=$(mktemp -d)
trap 'rm -rf -- "$ARBEIT"' EXIT
P="$ARBEIT/$NAME"
mkdir -p "$P/app" "$P/betrieb" "$AUSGABE"

cp -R "$APP/." "$P/app/"
cp "$HIER"/linux/* "$HIER/sicherung.sh" "$P/betrieb/"
printf '%s\n' "$COMMIT" > "$P/COMMIT"
printf '%s\n' "$VERSION" > "$P/VERSION"
printf '%s\n' "$ZWEIG" > "$P/ZWEIG"
# Migrationen: Namen wie in __EFMigrationsHistory (ohne .Designer, ohne Snapshot) – wie migrationen_im_commit
find "$API/Data/Migrations" -maxdepth 1 -type f -name '*.cs' -printf '%f\n' \
    | sed -n 's#^\([0-9]\{14\}_[A-Za-z0-9_]*\)\.cs$#\1#p' | LC_ALL=C sort > "$P/MIGRATIONEN"
[[ -s "$P/MIGRATIONEN" ]] || fehler "Keine Migrationen gefunden ($API/Data/Migrations)."
printf '%s · %s · %s\n' "$VERSION" "${COMMIT:0:7}" "$(TZ=Europe/Berlin date -d "@$ZEIT" '+%d.%m.%Y %H:%M')" > "$P/STAND"

find "$P" -type d -exec chmod 755 {} +
find "$P" -type f -exec chmod 644 {} +
chmod 755 "$P"/betrieb/*.sh "$P/betrieb/vertretung"

ARCHIV="$NAME.tar.gz"
tar --sort=name --owner=0 --group=0 --numeric-owner --mtime="@$ZEIT" --format=gnu \
    -C "$ARBEIT" -cf - "$NAME" | gzip -n -9 > "$AUSGABE/$ARCHIV"

# installieren.sh mit Paketnamen (genau eine Zeile)
n=$(grep -c '^PAKET_VERSION_EINGEBAUT=""$' "$HIER/linux/installieren.sh" || true)
[[ "$n" == 1 ]] || fehler "In installieren.sh steht die Zeile PAKET_VERSION_EINGEBAUT=\"\" nicht genau einmal ($n)."
sed "s/^PAKET_VERSION_EINGEBAUT=\"\"\$/PAKET_VERSION_EINGEBAUT=\"$VERSION\"/" "$HIER/linux/installieren.sh" > "$AUSGABE/installieren.sh"
grep -q "^PAKET_VERSION_EINGEBAUT=\"$VERSION\"\$" "$AUSGABE/installieren.sh" || fehler "Paketname ließ sich nicht einsetzen."
chmod 755 "$AUSGABE/installieren.sh"

( cd "$AUSGABE" && sha256sum "$ARCHIV" installieren.sh > SHA256SUMS )

# Selbstprüfung: Inhalt wie ihn installieren.sh erwartet (Listen erst in Dateien – grep -q am Ende einer Pipe bräche tar ab)
tar -tzf "$AUSGABE/$ARCHIV" > "$ARBEIT/liste"
tar -tvzf "$AUSGABE/$ARCHIV" > "$ARBEIT/liste_lang"
for f in app/VertretungApi.dll betrieb/installieren.sh betrieb/gemeinsam.sh betrieb/aktualisieren.sh betrieb/vertretung \
         betrieb/sicherung.sh betrieb/vertretung.service betrieb/Caddyfile.vorlage COMMIT MIGRATIONEN STAND VERSION ZWEIG; do
    grep -qx "$NAME/$f" "$ARBEIT/liste" || fehler "Selbstprüfung: $f fehlt im Archiv."
done
if grep -qv '^[-d]' "$ARBEIT/liste_lang"; then fehler "Selbstprüfung: Archiv enthält mehr als Dateien und Ordner."; fi
if grep -qv "^$NAME\(/\|\$\)" "$ARBEIT/liste"; then fehler "Selbstprüfung: Archiv enthält Pfade außerhalb von $NAME/."; fi

printf 'Paket %s (%s, Zweig %s, %s Migrationen):\n' "$VERSION" "${COMMIT:0:7}" "$ZWEIG" "$(wc -l < "$P/MIGRATIONEN")"
( cd "$AUSGABE" && ls -l "$ARCHIV" installieren.sh SHA256SUMS && cat SHA256SUMS )
