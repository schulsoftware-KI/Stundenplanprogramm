"use strict";
// =====================================================================
//  Stundenplan-PWA – Konten (Phase 2, Schritt 5)
//
//  - Passwort ändern (Kontomenü) und Pflicht-Änderung nach Startpasswort:
//    Nach der Anmeldung mit einem Startpasswort bzw. zurückgesetzten Passwort
//    zeigt die App nur „Eigenes Passwort festlegen" (der Server sperrt bis
//    dahin alle übrigen Abfragen).
//  - Kontenverwaltung (Kontomenü „Konten verwalten"):
//      Admin: Konten suchen/filtern, anlegen, bearbeiten, Passwort zurücksetzen,
//             sperren, überall abmelden, löschen; Sammelanlage für Lehrkräfte
//             (aus dem Grundplan) und Schüler (je Klasse/Stufe); Protokoll;
//             Phase 4.3: Reiter „Downloads" (Download-Protokoll, Filter Art/Person).
//             Phase 5.2c-2: Reiter „SchILD" – „Vorschläge" (Klassenleitung laut SchILD → Rolle/
//             Zuständigkeit, nur per Knopf) und „SchILD-Importe" (Importprotokoll, nur lesen); Namen
//             der Lehrkräfte laut SchILD in Liste, Detail und Sammelanlage; Filter „laut SchILD aktiv,
//             gesperrt" (Wiedereintritt) und „Name laut SchILD geändert" mit Vorschlag zum Umbenennen.
//             P3: Liste „SchILD-Importe“ mit den Zahlen zu Klassenleitung und Lehrkräften (Kleinigkeit a);
//             „Konto löschen“ rot, „Protokoll dieses Kontos“ normal statt grau (Kleinigkeit b).
//             P6a: Reiter „Zugriffe“ (Anmeldeprotokoll, zugriffe.js); im Konto der Stand des zweiten Faktors und
//             „Zweiten Faktor zurücksetzen“ (Handy verloren, nicht für das eigene Konto); Filter „Mit zweitem
//             Faktor“ und „Zweiter Faktor fehlt (Pflicht)“. Nach dem Festlegen des eigenen Passworts geht es bei
//             Pflicht zum zweiten Faktor weiter (zweiterfaktor.js).
//             P6b: im Konto „Auskunft (Art. 15) …“ (Dialog in zugriffe.js); Reiter „Zugriffe“ mit „Ansichten“.
//             LT (437, F3): Sammelanlage → „Testkonten anlegen“ (nur im Probebetrieb, laut api/konten/sammel/uebersicht);
//             das Ergebnis erscheint wie bei der Sammelanlage (Art „Test“, Zugangszettel, CSV).
//      Klassenleitung / Stufenkoordination („Schülerpasswörter"): Schülerkonten
//             der eigenen Klasse/Stufe sehen, Passwort zurücksetzen, sperren/entsperren.
//             KZ (447): dazu der Reiter „Sammelanlage“ – fehlende Schülerkonten der eigenen Klasse bzw. Stufe anlegen.
//      KZ (448–452): „Elterncodes für eine Klasse …“ (Dialog in eltern.js) und in der Sammelanlage der Schüler das Häkchen
//             „Elterncodes gleich mit erzeugen“ – danach „Blätter drucken“: je Kind ein A4-Blatt, oben der Schülerzugang,
//             unten der Elterncode. Codes wie Startpasswörter nur im Arbeitsspeicher; Rückfrage, solange nicht gedruckt.
//  - Startpasswörter erscheinen nur einmal: als Zugangszettel zum Drucken bzw.
//    als CSV-Datei. Sie werden nirgends gespeichert und beim Verlassen gelöscht.
//
//  Wird VOR app.js geladen und nutzt deren Hilfen (h, el, state, HttpFehler,
//  authKopf, zugriffsFehler, appStarten, abmelden, …) erst zur Laufzeit.
//  Einstieg: kontenInit() aus start() in app.js.
// =====================================================================

const KONTEN_ROLLEN = ["Admin", "Klassenlehrer", "Stufenkoordination"];

const darfKonten = () => !!state.anmeldung && KONTEN_ROLLEN.includes(state.anmeldung.rolle);
// KZ (447): Reiter für Klassenleitung und Stufenkoordination
const LEITUNG_REITER = ["konten", "sammel"];
const sammelLeer = () => ({ uebersicht: null, vorschau: null, anfrage: null, ergebnis: null, gesichert: false,
  codes: null, codesGedruckt: false });
const darfVerwalten = () => !!state.anmeldung && state.anmeldung.rolle === "Admin";

const verw = {
  reiter: "konten",
  ladeNr: 0,
  suchTimer: null,
  konto: null,            // im Detaildialog gezeigtes Konto
  formModus: "neu",       // "neu" | "bearbeiten"
  formKonto: null,
  formSchueler: null,     // { id, name, klasse }
  formSuchNr: 0,
  formSuchTimer: null,
  protokollKonto: null,   // { id, name }: Protokoll nur dieses Kontos
  downloadTimer: null,    // Phase 4.3: Verzögerung der Personensuche
  sammel: {
    uebersicht: null,
    vorschau: null,       // Antwort der Vorschau
    anfrage: null,        // { art, gruppen, klassenleitungEintragen, eltern }
    ergebnis: null,       // Antwort des Anlegens (enthält Startpasswörter!)
    gesichert: false,     // gedruckt oder gespeichert
    codes: null,          // KZ (452): { codes, reihe, gruende, uebersprungen, fehler, letzterTag } – enthält Elterncodes!
    codesGedruckt: false, // KZ: Blätter mit den Elterncodes gedruckt
  },
  einzelZettel: null,     // Startpasswort-Dialog: Daten für Zettel/Kopie
  schildTeil: "vorschlaege", // Phase 5.2c-2: Reiter „SchILD" – "vorschlaege" | "importe"
  schildVorschlaege: null,   // zuletzt geladene Vorschläge (für „Alle übernehmen")
};

// ---------------------------------------------------------------------
//  Anfragen und Rückmeldungen
// ---------------------------------------------------------------------

/**
 * Schreibende/lesende API-Anfrage mit Anmeldung. Fehler -> HttpFehler (mit .daten).
 * P5c-2: zeitMs = wie lange die App auf die Antwort wartet (Standard 90 s; „Schuljahr löschen“ länger).
 */
async function senden(methode, url, body, zeitMs = 90000) {
  const abbruch = new AbortController();
  const timer = setTimeout(() => abbruch.abort(), zeitMs); // Sammelanlage kann etwas dauern
  let resp;
  try {
    const kopf = { ...authKopf() };
    if (body !== undefined) kopf["Content-Type"] = "application/json";
    resp = await fetch(url, {
      method: methode,
      cache: "no-store",
      signal: abbruch.signal,
      headers: kopf,
      body: body !== undefined ? JSON.stringify(body) : undefined,
    });
  } catch {
    throw new Error("Keine Verbindung zum Schulserver – bitte später erneut versuchen.");
  } finally {
    clearTimeout(timer);
  }
  let daten = null;
  if (resp.status !== 204) {
    try { daten = await resp.json(); } catch { /* kein JSON */ }
  }
  if (resp.ok) return daten;
  const f = new HttpFehler(resp.status, (daten && daten.fehler) || "");
  f.daten = daten;
  f.passwortAendern = !!(daten && daten.passwortAendern);
  throw f;
}

/**
 * Text für einen Fehler. null = schon erledigt (abgelaufene Anmeldung bzw.
 * Passwort muss geändert werden – die App hat die passende Maske gezeigt).
 */
function aktionsFehler(f) {
  if (zugriffsFehler(f)) return null;
  if (f instanceof HttpFehler) {
    if (f.text) return f.text;
    if (f.status === 403) return "Dafür fehlt dir die Berechtigung.";
    if (f.status === 404) return "Nicht gefunden – vielleicht wurde das Konto inzwischen gelöscht.";
    return `Das hat nicht geklappt (Fehler ${f.status}).`;
  }
  return (f && f.message) || "Das hat nicht geklappt.";
}

let toastTimer = null;
function toast(text) {
  const t = el("toast");
  t.textContent = text;
  t.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { t.hidden = true; }, 5000);
}

function dialogAuf(d) {
  if (typeof d.showModal === "function") { if (!d.open) d.showModal(); }
  else d.setAttribute("open", "");
}

function dialogZu(d) {
  if (!d.open) return;
  if (typeof d.close === "function") d.close();
  else { d.removeAttribute("open"); d.dispatchEvent(new Event("close")); }
}

/** Klick auf den abgedunkelten Hintergrund schließt den Dialog. */
function hintergrundSchliesst(d, schliessen) {
  d.addEventListener("click", (e) => {
    if (e.target !== d) return;
    const r = d.getBoundingClientRect();
    if (e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom) schliessen();
  });
}

function fehlerIn(id, text) {
  const p = el(id);
  p.textContent = text || "";
  p.hidden = !text;
}

/** Zweistufige Bestätigung: erster Druck fragt nach, zweiter führt aus. */
function bestaetigen(knopf, frage, aktion) {
  if (knopf.dataset.bestaetigt !== "1") {
    knopf.dataset.bestaetigt = "1";
    knopf.dataset.text = knopf.textContent;
    knopf.textContent = frage;
    knopf.classList.add("warnung");
    return;
  }
  aktion();
}

const datumZeit = (t) => new Date(t).toLocaleString("de-DE",
  { day: "2-digit", month: "2-digit", year: "numeric", hour: "2-digit", minute: "2-digit" });

/** „heute 14:05", „gestern 08:10" oder „31.10.2026". */
function kurzZeit(t) {
  const d = new Date(t);
  const tage = Math.round((new Date(heuteIso()) - new Date(isoAus(d))) / 86400000);
  const uhr = d.toLocaleTimeString("de-DE", { hour: "2-digit", minute: "2-digit" });
  if (tage === 0) return `heute ${uhr}`;
  if (tage === 1) return `gestern ${uhr}`;
  return d.toLocaleDateString("de-DE", { day: "2-digit", month: "2-digit", year: "numeric" });
}

/** „Mia Müller" -> „Müller, Mia". */
function nachnameZuerst(name) {
  if (!name) return "";
  const i = name.lastIndexOf(" ");
  return i < 0 ? name : `${name.slice(i + 1)}, ${name.slice(0, i)}`;
}

// ---------------------------------------------------------------------
//  Passwort ändern / festlegen
// ---------------------------------------------------------------------

let pwMerk = "";        // Startpasswort aus der Anmeldung – nur im Arbeitsspeicher
let pwModus = "pflicht"; // "pflicht" | "dialog"

function pwRegel() {
  const r = state.anmeldung && state.anmeldung.passwortRegel;
  if (r && r.minLaenge) return r;
  return { minLaenge: istSchueler() ? 8 : 10, text: "" };
}

function pwRegelZeigen() {
  const r = pwRegel();
  const n = el("pwNeu").value.length;
  const basis = r.text || `Mindestens ${r.minLaenge} Zeichen.`;
  el("pwRegel").textContent = n > 0 && n < r.minLaenge ? `Noch ${r.minLaenge - n} Zeichen. ${basis}` : basis;
}

function pwSichtbar(zeigen) {
  for (const id of ["pwNeu", "pwWdh"]) el(id).type = zeigen ? "text" : "password";
  el("pwZeigen").textContent = zeigen ? "Verbergen" : "Anzeigen";
  el("pwZeigen").setAttribute("aria-pressed", String(zeigen));
}

function pwFormLeeren() {
  for (const id of ["pwAlt", "pwNeu", "pwWdh"]) el(id).value = "";
  pwSichtbar(false);
  fehlerIn("pwFehler", "");
}

function pwFormVorbereiten(modus) {
  pwModus = modus;
  const pflicht = modus === "pflicht";
  el("pwName").value = state.anmeldung ? state.anmeldung.benutzername : "";
  el("pwAltLabel").textContent = pflicht ? "Startpasswort" : "Bisheriges Passwort";
  const altBekannt = pflicht && !!pwMerk;
  el("pwAltFeld").hidden = altBekannt;
  el("pwAlt").value = altBekannt ? pwMerk : "";
  el("pwAbbrechen").textContent = pflicht ? "Abmelden" : "Abbrechen";
  el("pwSpeichern").textContent = pflicht ? "Passwort festlegen" : "Passwort speichern";
  pwRegelZeigen();
}

function pwFokus() {
  const feld = el("pwAltFeld").hidden ? el("pwNeu") : el("pwAlt");
  setTimeout(() => { try { feld.focus({ preventScroll: true }); } catch { /* egal */ } }, 0);
}

/** Pflicht: Nach Startpasswort nur noch „Eigenes Passwort festlegen". */
function zeigePflicht() {
  sitzungNr++;
  ladenAbbrechen();
  alleDialogeZu();
  verwaltungLeeren();
  klassenbuchLeeren();
  el("klassenbuch").hidden = true;
  fehlzeitenLeeren();
  el("fehlzeiten").hidden = true;
  einstellungenLeeren();             // P3
  el("einstellungen").hidden = true;
  skLeeren();                        // P7a
  el("sekretariat").hidden = true;
  if (state.anmeldung && !state.anmeldung.mussPasswortAendern) {
    state.anmeldung.mussPasswortAendern = true;
    anmeldungSpeichern();
  }
  el("inhalt").hidden = true;
  el("anmeldung").hidden = true;
  el("verwaltung").hidden = true;
  el("faktorPflicht").hidden = true;   // P6a
  el("pflicht").hidden = false;
  el("aktualisieren").hidden = true;
  el("kontoKnopf").hidden = true;
  el("titel").textContent = appName();
  document.title = `Passwort festlegen – ${appName()}`;
  el("stand").textContent = "";
  el("grundplan").textContent = "";
  el("pwHeimat").append(el("pwForm"));
  pwFormLeeren();
  pwFormVorbereiten("pflicht");
  pwFokus();
}

function pwDialogOeffnen() {
  kontoSchliessen();
  el("pwDialogPlatz").append(el("pwForm"));
  pwFormLeeren();
  pwFormVorbereiten("dialog");
  dialogAuf(el("pwDialog"));
  pwFokus();
}

function pwFehlerZeigen(text, feldId) {
  fehlerIn("pwFehler", text);
  if (feldId) {
    const feld = el(feldId);
    feld.focus();
    if (feld.select) feld.select();
  }
}

async function pwSpeichern(e) {
  e.preventDefault();
  const alt = el("pwAlt").value;
  const neu = el("pwNeu").value;
  const wdh = el("pwWdh").value;
  const r = pwRegel();
  if (!alt) {
    el("pwAltFeld").hidden = false;
    return pwFehlerZeigen(pwModus === "pflicht" ? "Bitte das Startpasswort eingeben." : "Bitte das bisherige Passwort eingeben.", "pwAlt");
  }
  if (neu.length < r.minLaenge)
    return pwFehlerZeigen(`Das neue Passwort muss mindestens ${r.minLaenge} Zeichen lang sein.`, "pwNeu");
  if (neu !== wdh)
    return pwFehlerZeigen("Die beiden neuen Passwörter stimmen nicht überein.", "pwWdh");

  const knopf = el("pwSpeichern");
  const knopfText = knopf.textContent;
  knopf.disabled = true;
  knopf.textContent = "Speichern …";
  fehlerIn("pwFehler", "");
  try {
    const d = await senden("POST", "api/auth/passwort", {
      altesPasswort: alt,
      neuesPasswort: neu,
      angemeldetBleiben: !!(state.anmeldung && state.anmeldung.dauerhaft),
    });
    anmeldungUebernehmen(d, !!(state.anmeldung && state.anmeldung.dauerhaft));
    pwMerk = "";
    pwFormLeeren();
    if (pwModus === "pflicht" && d.faktorEinrichten) {
      // P6a (226): erst Passwort, dann zweiter Faktor – das neue Passwort nur im Arbeitsspeicher weiterreichen
      zfPwMerk = neu;
      zeigeFaktorPflicht();
      toast("Dein Passwort ist gespeichert. Jetzt noch der zweite Faktor.");
    } else if (pwModus === "pflicht") {
      appStarten();
      toast("Dein Passwort ist gespeichert.");
    } else {
      dialogZu(el("pwDialog"));
      toast("Passwort geändert. Auf anderen Geräten bist du jetzt abgemeldet.");
    }
  } catch (f) {
    if (f instanceof HttpFehler && f.status === 400) {
      if (f.daten && f.daten.feld === "alt") {
        pwMerk = "";
        el("pwAltFeld").hidden = false;
        pwFehlerZeigen(f.text, "pwAlt");
      } else {
        pwFehlerZeigen(f.text, "pwNeu");
      }
    } else {
      const t = aktionsFehler(f);
      if (t) pwFehlerZeigen(t);
    }
  } finally {
    knopf.disabled = false;
    knopf.textContent = knopfText;
  }
}

// ---------------------------------------------------------------------
//  Kontenverwaltung: Ansicht öffnen / verlassen
// ---------------------------------------------------------------------

function kontoMenueAnpassen() {
  const k = el("kontenKnopf");
  k.hidden = !darfKonten();
  k.textContent = darfVerwalten() ? "Konten verwalten" : "Schülerpasswörter";
}

const verwaltungOffen = () => !el("verwaltung").hidden;

function zeigeVerwaltung() {
  if (!darfKonten()) return;
  kontoSchliessen();
  if (!einstellungenSchliessen()) return;   // P3: Einstellungen mit Ungespeichertem – abgebrochen
  if (!klassenbuchSchliessen()) return; // Klassenbuch offen mit Ungespeichertem: abgebrochen
  fehlzeitenSchliessen();
  ladenAbbrechen();
  const admin = darfVerwalten();
  el("inhalt").hidden = true;
  el("verwaltung").hidden = false;
  el("aktualisieren").hidden = false;

  const zust = (state.anmeldung && state.anmeldung.zustaendig) || "";
  const titel = admin ? "Konten verwalten" : zust ? `Schülerkonten ${zust}` : "Schülerkonten";
  el("titel").textContent = titel;
  document.title = `${titel} – ${appName()}`;
  el("stand").textContent = "";
  el("grundplan").textContent = "";

  // KZ (447): Klassenleitung/Stufenkoordination sehen die Reiter „Konten“ und „Sammelanlage“
  for (const b of document.querySelectorAll("#verwReiter [data-reiter]"))
    b.hidden = !admin && !LEITUNG_REITER.includes(b.dataset.reiter);
  el("verwReiter").hidden = false;
  // KZ (448): Elterncodes für eine ganze Klasse bzw. Stufe – nur, wenn die Schule den Elternzugang anbietet
  el("kElternSammel").hidden = !state.elternZugang;
  el("kElternSammel").textContent = admin ? "Elterncodes für eine Klasse …" : "Elterncodes für die Klasse …";
  // P6a: Filter zum zweiten Faktor nur für den Admin (Klassenleitung sieht nur Schülerkonten)
  for (const o of el("kFilter").querySelectorAll("option[data-admin]")) { o.hidden = !admin; o.disabled = !admin; }
  el("kNeu").hidden = !admin;
  el("kRolle").hidden = !admin;
  el("kSuche").placeholder = admin ? "Suchen: Name, Kürzel, Klasse …" : "Suchen: Name …";
  reiterWaehlen(admin || LEITUNG_REITER.includes(verw.reiter) ? verw.reiter : "konten");
  window.scrollTo(0, 0);
}

/** Zurück zum Plan. Ungesicherte Startpasswörter: vorher nachfragen. */
function zurueckZumPlan() {
  if (!startpasswoerterVerwerfen()) return;
  verwaltungLeeren();
  el("verwaltung").hidden = true;
  el("inhalt").hidden = false;
  render();
  if (state.plan) ladeWoche({ still: true });
  else ladeWoche();
}

/** KZ (452): Elterncodes der Sammelanlage noch nicht gedruckt? */
const sammelCodesOffen = () => {
  const s = verw.sammel;
  return !!(s.codes && s.codes.codes.length && !s.codesGedruckt);
};

/** true = darf verworfen werden. */
function startpasswoerterVerwerfen() {
  const s = verw.sammel;
  if (!s.ergebnis) return true;
  const pw = !s.gesichert && !!s.ergebnis.angelegt;
  const codes = sammelCodesOffen();
  if (!pw && !codes) return true;
  if (!codes)
    return window.confirm("Die Startpasswörter wurden noch nicht gedruckt oder gespeichert. " +
      "Sie sind danach nicht mehr abrufbar (nur durch Zurücksetzen). Trotzdem schließen?");
  return window.confirm("Die Blätter mit den Elterncodes wurden noch nicht gedruckt. Codes und Startpasswörter sind " +
    "danach nicht mehr abrufbar (nur durch neue Codes bzw. Zurücksetzen). Trotzdem schließen?");
}

/** Alles Personenbezogene der Verwaltung aus der Seite entfernen (beim Verlassen/Abmelden). */
function verwaltungLeeren() {
  verw.ladeNr++;
  verw.konto = null;
  verw.formKonto = null;
  verw.formSchueler = null;
  verw.protokollKonto = null;
  verw.einzelZettel = null;
  verw.sammel = sammelLeer();
  for (const id of ["kListe", "pListe", "dListe", "sZeilen", "sErgebnisZeilen", "sGruppen", "druck", "kfTreffer",
    "schListe", "siListe"])
    el(id).replaceChildren();
  zugriffeLeeren();   // P6a
  for (const id of ["kInfo", "pInfo", "dInfo", "spName", "spPasswort", "spFuer", "sErgebnis", "sZusammenfassung",
    "schInfo", "siInfo", "sErgebnisHinweis", "sTestInfo", "sElternInfo"])
    el(id).textContent = "";
  el("sElternInfo").hidden = true;   // KZ
  el("sKombi").hidden = true;
  el("sTestInfo").hidden = true;   // LT
  el("sTest").hidden = true;
  el("schAlle").hidden = true;
  verw.schildVorschlaege = null;
  fehlerIn("schFehler", "");
  clearTimeout(verw.downloadTimer);
  el("dArt").value = "";
  el("dPerson").value = "";
  el("kSuche").value = "";
  el("kRolle").value = "";
  el("kFilter").value = "";
  el("sSchritt1").hidden = false;
  el("sSchritt2").hidden = true;
  el("sSchritt3").hidden = true;
}

function alleDialogeZu() {
  for (const id of ["kDialog", "kfDialog", "spDialog", "pwDialog", "hiDialog", "zfDialog", "auDialog", "mlDialog", "ecDialog"])
    dialogZu(el(id));
  kontoSchliessen();
}

function reiterWaehlen(reiter) {
  verw.reiter = reiter;
  for (const b of document.querySelectorAll("#verwReiter [data-reiter]"))
    b.setAttribute("aria-selected", String(b.dataset.reiter === reiter));
  el("vKonten").hidden = reiter !== "konten";
  el("vSammel").hidden = reiter !== "sammel";
  el("vProtokoll").hidden = reiter !== "protokoll";
  el("vZugriffe").hidden = reiter !== "zugriffe";   // P6a
  el("vDownloads").hidden = reiter !== "downloads";
  el("vSchild").hidden = reiter !== "schild";
  verwaltungAktualisieren();
}

function verwaltungAktualisieren() {
  if (verw.reiter === "konten") kontenLaden();
  else if (verw.reiter === "sammel") sammelStart();
  else if (verw.reiter === "downloads") downloadsLaden();
  else if (verw.reiter === "zugriffe") zugriffeLaden();   // P6a
  else if (verw.reiter === "schild") schildLaden();
  else protokollLaden();
}

// ---------------------------------------------------------------------
//  Kontenliste
// ---------------------------------------------------------------------

async function kontenLaden() {
  const nr = ++verw.ladeNr;
  const p = new URLSearchParams({ limit: "200" });
  const q = el("kSuche").value.trim();
  if (q) p.set("q", q);
  if (el("kRolle").value && darfVerwalten()) p.set("rolle", el("kRolle").value);
  if (el("kFilter").value) p.set("filter", el("kFilter").value);
  el("kInfo").textContent = "Lade …";
  try {
    const d = await senden("GET", "api/konten?" + p.toString());
    if (nr !== verw.ladeNr) return;
    renderKonten(d);
  } catch (f) {
    if (nr !== verw.ladeNr) return;
    const t = aktionsFehler(f);
    if (t !== null) {
      el("kInfo").textContent = t;
      el("kListe").replaceChildren();
    }
  }
}

function renderKonten(d) {
  const liste = d.konten || [];
  let info;
  if (!darfVerwalten() && !(state.anmeldung && state.anmeldung.zustaendig))
    info = "Deinem Konto ist noch keine Klasse bzw. Stufe zugeordnet. Bitte wende dich an die Verwaltung.";
  else if (liste.length === 0)
    info = el("kSuche").value.trim() || el("kFilter").value || el("kRolle").value
      ? "Keine passenden Konten gefunden." : "Noch keine Konten.";
  else if (d.mehr)
    info = `${d.gesamt} Konten – die ersten ${liste.length} werden gezeigt. Bitte genauer suchen.`;
  else
    info = liste.length === 1 ? "1 Konto" : `${liste.length} Konten`;
  el("kInfo").textContent = info;
  el("kListe").replaceChildren(...liste.map(kontoZeile));
}

function kontoTitel(k) {
  // Phase 5.2c-2 (194): Name der Lehrkraft laut SchILD – die API liefert ihn nur dem Admin.
  if (k.rolle !== "Schueler") return k.lehrkraft ? `${k.benutzername} · ${k.lehrkraft}` : k.benutzername;
  return k.schueler ? nachnameZuerst(k.schueler) : `${k.benutzername} (Schüler fehlt)`;
}

function kontoMarken(k) {
  const m = [];
  if (k.ich) m.push({ text: "ich", art: "ich" });
  if (k.gesperrt) m.push({ text: "gesperrt", art: "gesperrt" });
  if (k.mussPasswortAendern) m.push({ text: "Startpasswort", art: "start" });
  if (k.verwaist) m.push({ text: "Schüler fehlt", art: "gesperrt" });
  // Phase 5.2c-2 (197)
  if (k.wiederAktiv) m.push({ text: "laut SchILD aktiv", art: "start" });
  if (k.nameGeaendert) m.push({ text: "Name laut SchILD geändert", art: "start" });
  if (k.faktorFehlt) m.push({ text: "2. Faktor fehlt", art: "start" });   // P6a
  // P5c-1 (N3): Klasse bzw. Stufe gibt es im Schuljahr der Zuständigkeit nicht (z. B. „7D“ statt „07D“)
  if (k.zustaendigUnbekannt && k.zustaendigUnbekannt.length) m.push({ text: "Zuständigkeit prüfen", art: "start" });
  return m;
}

function kontoZeile(k) {
  const schueler = k.rolle === "Schueler";
  const rechts = schueler ? (k.klasse || "")
    : k.lehrerKuerzel && !gleich(k.lehrerKuerzel, k.benutzername) ? k.lehrerKuerzel : "";
  const unten = [];
  if (schueler) unten.push(k.benutzername);
  else if (k.rolle === "Eltern") {   // P7b-1: Elternkonto mit seinen Kindern
    unten.push(k.rollenText);
    unten.push(k.kinder ? `Kinder: ${k.kinder}` : "kein Kind verknüpft");
  } else {
    unten.push(k.rollenText);
    // P5a (219), P5c-1 (N4): Zuständigkeit immer mit Schuljahr – „10B (2026/27)“
    if (k.zustaendig) unten.push(k.zustaendigSchuljahr ? `${k.zustaendig} (${k.zustaendigSchuljahr})` : k.zustaendig);
  }
  unten.push(k.letzteAnmeldung ? `zuletzt ${kurzZeit(k.letzteAnmeldung)}` : "nie angemeldet");
  const marken = kontoMarken(k);
  return h("li", null,
    h("button", { type: "button", class: "k-zeile" + (k.gesperrt ? " gesperrt" : ""), onclick: () => kontoDetail(k) },
      h("span", { class: "k-oben" },
        h("span", { class: "k-name" }, kontoTitel(k)),
        rechts ? h("span", { class: "k-rechts" }, rechts) : null),
      h("span", { class: "k-unten" }, unten.join(" · ")),
      marken.length ? h("span", { class: "k-marken" }, marken.map((m) => h("span", { class: "marke " + m.art }, m.text))) : null));
}

// ---------------------------------------------------------------------
//  Konto: Details und Aktionen
// ---------------------------------------------------------------------

function kontoDetail(k) {
  verw.konto = k;
  const admin = darfVerwalten();
  el("kdName").textContent = kontoTitel(k);

  const zeilen = [["Benutzername", k.benutzername], ["Rolle", k.rollenText]];
  if (k.lehrerKuerzel) zeilen.push(["Kürzel", k.lehrerKuerzel]);
  if (k.lehrkraft) zeilen.push(["Name laut SchILD", k.lehrkraft]);
  if (k.zustaendig) {
    zeilen.push(["Zuständig", k.zustaendig + (k.zustaendigSchuljahr ? ` – Schuljahr ${k.zustaendigSchuljahr}` : "") +
      (k.zustaendigAnderesJahr ? ` (gilt nicht für das aktuelle Schuljahr ${k.aktuellesSchuljahr || ""} – nur für die ` +
        "Daten jenes Jahres)" : "")]);   // P5a (219)
  }
  if (k.rolle === "Schueler") zeilen.push(["Klasse/Stufe", k.verwaist ? "– (Schülerdatensatz fehlt)" : (k.klasse || "–")]);
  if (k.rolle === "Eltern") zeilen.push(["Kinder", k.kinder || "keins verknüpft"]);   // P7b-1
  zeilen.push(["Angelegt", k.angelegtAm ? datumZeit(k.angelegtAm) : "unbekannt"]);
  zeilen.push(["Zuletzt angemeldet", k.letzteAnmeldung ? datumZeit(k.letzteAnmeldung) : "nie"]);
  zeilen.push(["Passwort", k.mussPasswortAendern
    ? "Startpasswort – noch kein eigenes festgelegt"
    : k.passwortGeaendertAm ? `geändert ${datumZeit(k.passwortGeaendertAm)}` : "eigenes Passwort"]);
  if (k.gesperrt) zeilen.push(["Status", "gesperrt – Anmeldung nicht möglich"]);
  if (k.gesperrtDurch) zeilen.push(["Gesperrt durch", k.gesperrtDurch]);
  // P6a (225–227): zweiter Faktor (Personalkonten)
  if (k.rolle !== "Schueler")
    zeilen.push(["Zweiter Faktor", k.zweiterFaktor
      ? `eingerichtet${k.zweiterFaktorSeit ? " " + datumZeit(k.zweiterFaktorSeit) : ""}`
      : k.faktorFehlt ? "fehlt – für diese Rolle Pflicht (wird bei der nächsten Anmeldung eingerichtet)" : "nicht eingerichtet"]);
  el("kdDaten").replaceChildren(...zeilen.flatMap(([a, b]) => [h("dt", null, a), h("dd", null, b)]));

  const aktionen = [];
  const knopf = (text, klasse, onclick) => h("button", { type: "button", class: "menuepunkt" + (klasse ? " " + klasse : ""), onclick }, text);
  // P5c-1 (N3): Zuständigkeit, die es im Schuljahr nicht gibt – von Hand korrigieren
  if (k.zustaendigUnbekannt && k.zustaendigUnbekannt.length) {
    const n = k.zustaendigUnbekannt.length;
    aktionen.push(h("p", { class: "kd-hinweis" }, `${n === 1 ? "Die Klasse bzw. Stufe" : "Die Klassen bzw. Stufen"} ` +
      `${k.zustaendigUnbekannt.join(", ")} gibt es im Schuljahr ${k.zustaendigSchuljahr || k.aktuellesSchuljahr || ""} ` +
      "nicht. Bitte über „Bearbeiten“ korrigieren (z. B. „07D“ statt „7D“ – einstellige Jahrgänge ergänzt die App beim " +
      "Speichern selbst um die führende Null)."));
  }
  // Phase 5.2c-2 (197): Hinweise aus SchILD – nichts geschieht von selbst.
  if (k.wiederAktiv)
    aktionen.push(h("p", { class: "kd-hinweis" }, "Laut SchILD ist die Schülerin bzw. der Schüler (wieder) aktiv – zum " +
      "Beispiel nach einem Wiedereintritt –, das Konto ist aber gesperrt. Passt das, mit „Entsperren“ freigeben."));
  if (k.nameGeaendert) {
    const vorschlag = k.benutzernameVorschlag;
    aktionen.push(h("p", { class: "kd-hinweis" }, `Name laut SchILD geändert – der Benutzername „${k.benutzername}“ passt ` +
      "nicht mehr dazu." + (vorschlag ? ` Vorschlag: „${vorschlag}“. Das Passwort bleibt; den neuen Benutzernamen bitte ` +
      "der Schülerin bzw. dem Schüler mitteilen (bisherige Anmeldungen enden)." : "")));
    if (admin && vorschlag)
      aktionen.push(knopf(`Umbenennen in „${vorschlag}“`, null, (e) =>
        bestaetigen(e.currentTarget, "Wirklich umbenennen? Nochmal tippen", () => kontoUmbenennen(e.currentTarget, k, vorschlag))));
  }
  if (k.ich) {
    aktionen.push(h("p", { class: "kd-hinweis" }, "Dein eigenes Passwort änderst du über „Passwort ändern“ im Kontomenü."));
  } else {
    aktionen.push(knopf("Passwort zurücksetzen", null, (e) =>
      bestaetigen(e.currentTarget, "Neues Startpasswort erzeugen? Nochmal tippen", () =>
        kontoAktion(e.currentTarget, "POST", `api/konten/${k.id}/passwort`, (d) => {
          dialogZu(el("kDialog"));
          startpasswortZeigen(d.konto, d.startPasswort);
          kontenLaden();
        }))));
  }
  // P7b-1 (151, 155): „Elternzugang…“ beim Schülerkonto (Codes, verknüpfte Elternkonten)
  if (state.elternZugang && k.rolle === "Schueler" && k.schuelerId && !k.verwaist)
    aktionen.push(knopf("Elternzugang …", null, () => { dialogZu(el("kDialog")); etZugangOeffnen(k.schuelerId); }));
  // P7b-1: Elternkonten entstehen nur über einen Code – nicht bearbeiten (Kinder: „Elternzugang…“ beim Schüler)
  if (admin && k.rolle !== "Eltern") aktionen.push(knopf("Bearbeiten", null, () => formular("bearbeiten", k)));
  // P6a (227): Handy verloren – zweiten Faktor zurücksetzen (nicht das eigene Konto: dafür ein zweiter Admin bzw. der
  // Notfallzugang auf dem Server)
  if (admin && !k.ich && k.zweiterFaktor) {
    aktionen.push(knopf("Zweiten Faktor zurücksetzen", null, (e) =>
      bestaetigen(e.currentTarget, "Zweiten Faktor wirklich zurücksetzen? Nochmal tippen", () =>
        kontoAktion(e.currentTarget, "POST", `api/konten/${k.id}/zweiter-faktor/zuruecksetzen`, (d) => {
          toast(`Zweiter Faktor von ${d.benutzername} zurückgesetzt – das Konto ist auf allen Geräten abgemeldet.`);
          kontoDetail(d);
          kontenLaden();
        }))));
  }
  if (admin && !k.ich) {
    aktionen.push(knopf("Auf allen Geräten abmelden", null, (e) =>
      bestaetigen(e.currentTarget, "Wirklich überall abmelden? Nochmal tippen", () =>
        kontoAktion(e.currentTarget, "POST", `api/konten/${k.id}/abmelden`, (d) => {
          toast(`${d.benutzername} ist auf allen Geräten abgemeldet.`);
          kontoDetail(d);
        }))));
  }
  // Sperren/Entsperren: Admin; Klassenleitung/Stufenkoordination für ihre Schülerkonten.
  if (!k.ich) {
    if (k.gesperrt) {
      aktionen.push(knopf("Entsperren", null, (e) =>
        kontoAktion(e.currentTarget, "POST", `api/konten/${k.id}/entsperren`, (d) => {
          toast(`${d.benutzername} ist entsperrt.`);
          kontoDetail(d);
          kontenLaden();
        })));
    } else {
      aktionen.push(knopf("Sperren", null, (e) =>
        bestaetigen(e.currentTarget, "Wirklich sperren? Nochmal tippen", () =>
          kontoAktion(e.currentTarget, "POST", `api/konten/${k.id}/sperren`, (d) => {
            toast(`${d.benutzername} ist gesperrt.`);
            kontoDetail(d);
            kontenLaden();
          }))));
    }
  }
  if (admin) {
    if (!k.ich) {
      // P3 (Kleinigkeit b, Entscheidung 199): nicht mehr grau („leise“ sah deaktiviert aus) – Löschen rot.
      aktionen.push(knopf("Konto löschen", "gefahr", (e) =>
        bestaetigen(e.currentTarget, "Endgültig löschen? Nochmal tippen", () =>
          kontoAktion(e.currentTarget, "DELETE", `api/konten/${k.id}`, () => {
            dialogZu(el("kDialog"));
            toast(`Konto ${k.benutzername} gelöscht.`);
            kontenLaden();
          }))));
    }
    aktionen.push(knopf("Protokoll dieses Kontos", null, () => {
      dialogZu(el("kDialog"));
      verw.protokollKonto = { id: k.id, name: k.benutzername };
      reiterWaehlen("protokoll");
    }));
    // P6b (234, 235): Auskunft nach Art. 15 – Schülerkonto: über den Schüler, Personalkonto: kompakt
    if (!(k.rolle === "Schueler" && (k.verwaist || !k.schuelerId)))
      aktionen.push(knopf("Auskunft (Art. 15) …", null, () => auskunftOeffnen({
        url: `api/auskunft/konto/${k.id}`,
        name: k.rolle === "Schueler" ? `${kontoTitel(k)}${k.klasse ? ` (${k.klasse})` : ""} – Schülerkonto ${k.benutzername}`
          : `Konto ${k.benutzername} (${k.rollenText})`,
        schueler: k.rolle === "Schueler",
      })));
  }
  el("kdAktionen").replaceChildren(...aktionen);
  fehlerIn("kdFehler", "");
  dialogAuf(el("kDialog"));
  // Phase 5.2c-2: Vorschlag zum Umbenennen und „gesperrt durch“ liefert nur die Einzelansicht – nachladen.
  if (admin && !k.voll && (k.nameGeaendert || k.gesperrt)) kontoNachladen(k.id);
}

async function kontoNachladen(id) {
  try {
    const d = await senden("GET", `api/konten/${id}`);
    if (!verw.konto || verw.konto.id !== id || !el("kDialog").open) return;
    d.voll = true;
    kontoDetail(d);
  } catch { /* die Liste reicht – Hinweise ohne Vorschlag */ }
}

/** Phase 5.2c-2 (197, Frage D): Benutzername nach dem Namen laut SchILD – über „Bearbeiten“ mit denselben Angaben. */
async function kontoUmbenennen(knopf, k, name) {
  knopf.disabled = true;
  fehlerIn("kdFehler", "");
  try {
    const d = await senden("PUT", `api/konten/${k.id}`, {
      rolle: k.rolle, benutzername: name, lehrerKuerzel: null, schuelerId: k.schuelerId, zustaendig: null,
    });
    toast(`Umbenannt: ${k.benutzername} → ${d.benutzername}. Das Passwort bleibt.`);
    d.voll = true;
    kontoDetail(d);
    kontenLaden();
  } catch (f) {
    const t = aktionsFehler(f);
    if (t) fehlerIn("kdFehler", t);
    knopf.disabled = false;
    if (knopf.dataset.text) {
      knopf.textContent = knopf.dataset.text;
      knopf.classList.remove("warnung");
      knopf.dataset.bestaetigt = "";
    }
  }
}

async function kontoAktion(knopf, methode, url, erfolg) {
  knopf.disabled = true;
  fehlerIn("kdFehler", "");
  try {
    const d = await senden(methode, url);
    erfolg(d);
  } catch (f) {
    const t = aktionsFehler(f);
    if (t) fehlerIn("kdFehler", t);
    if (knopf.dataset.text) {
      knopf.textContent = knopf.dataset.text;
      knopf.classList.remove("warnung");
      knopf.dataset.bestaetigt = "";
    }
  } finally {
    knopf.disabled = false;
  }
}

// ---------------------------------------------------------------------
//  Startpasswort (ein Konto)
// ---------------------------------------------------------------------

function zettelDaten(konto, passwort) {
  return {
    name: konto.rolle === "Schueler" ? (konto.schueler || konto.benutzername) : konto.benutzername,
    gruppe: konto.rolle === "Schueler" ? (konto.klasse || "") : konto.rollenText,
    benutzername: konto.benutzername,
    passwort,
  };
}

function startpasswortZeigen(konto, passwort) {
  const z = zettelDaten(konto, passwort);
  verw.einzelZettel = z;
  el("spFuer").textContent = z.gruppe ? `${z.name} · ${z.gruppe}` : z.name;
  el("spName").textContent = z.benutzername;
  el("spPasswort").textContent = passwort;
  el("spKopieren").textContent = "Kopieren";
  dialogAuf(el("spDialog"));
}

// ---------------------------------------------------------------------
//  Konto anlegen / bearbeiten
// ---------------------------------------------------------------------

async function auswahlListen() {
  // Lehrerkürzel und Klassen/Stufen als Vorschläge (aus dem gültigen Grundplan).
  try {
    if (!state.auswahl) {
      const { daten } = await holen(`api/woche/auswahl?datum=${state.montag || heuteIso()}`);
      state.auswahl = daten;
    }
  } catch { return; }
  const a = state.auswahl;
  if (!a) return;
  el("kfLehrerListe").replaceChildren(...(a.lehrer || []).map((l) => h("option", { value: l })));
  el("kfGruppenListe").replaceChildren(...[...(a.klassen || []), ...(a.stufen || [])].map((g) => h("option", { value: g })));
}

function formular(modus, k) {
  dialogZu(el("kDialog"));
  verw.formModus = modus;
  verw.formKonto = k || null;
  verw.formSchueler = k && k.rolle === "Schueler" && k.schuelerId
    ? { id: k.schuelerId, name: k.schueler || "", klasse: k.klasse || "" } : null;

  const neu = modus === "neu";
  el("kfTitel").textContent = neu ? "Neues Konto" : `Konto ${k.benutzername} bearbeiten`;
  el("kfSpeichern").textContent = neu ? "Anlegen" : "Speichern";
  el("kfNameHinweis").hidden = !neu;
  el("kfName").placeholder = neu ? "automatisch" : "";

  const rolle = el("kfRolle");
  for (const o of rolle.options) {
    o.disabled = !neu && ((o.value === "Schueler") !== (k.rolle === "Schueler"));
  }
  rolle.value = k ? k.rolle : "Lehrer";
  rolle.disabled = !neu && k.ich; // eigene Admin-Rolle nicht entziehen

  el("kfKuerzel").value = (k && k.lehrerKuerzel) || "";
  el("kfZustaendig").value = (k && k.zustaendig) || "";
  // P5a (219): Schuljahr der Zuständigkeit; Haken nur, wenn sie für ein anderes Schuljahr gilt
  el("kfZustNeu").checked = false;
  el("kfZustJahr").textContent = !neu && k.zustaendig && k.zustaendigSchuljahr
    ? `Gilt für das Schuljahr ${k.zustaendigSchuljahr}.` + (k.zustaendigAnderesJahr
      ? ` Eine geänderte Zuständigkeit gilt für das aktuelle Schuljahr ${k.aktuellesSchuljahr || ""}.` : "")
    : "Gilt für das aktuelle Schuljahr.";
  el("kfZustNeuText").textContent = `unverändert für das aktuelle Schuljahr ${(k && k.aktuellesSchuljahr) || ""} übernehmen`;
  el("kfZustNeuBox").hidden = neu || !k.zustaendigAnderesJahr;
  el("kfName").value = k ? k.benutzername : "";
  el("kfSchuelerSuche").value = "";
  el("kfTreffer").replaceChildren();
  el("kfTreffer").hidden = true;
  el("kfSchuelerInfo").textContent = "";
  fehlerIn("kfFehler", "");
  felderAnpassen();
  auswahlListen();
  dialogAuf(el("kfDialog"));
  setTimeout(() => { try { (neu ? rolle : el("kfName")).focus(); } catch { /* egal */ } }, 0);
}

function felderAnpassen() {
  const r = el("kfRolle").value;
  el("kfSchuelerFeld").hidden = r !== "Schueler";
  el("kfKuerzelFeld").hidden = r === "Schueler" || r === "Sekretariat";   // P7a (349): ohne Kürzel und Zuständigkeit
  el("kfNameHinweis").textContent = r === "Sekretariat" ? "Bitte angeben, z. B. sekretariat oder vorname.nachname."
    : "Leer lassen: Kürzel bzw. vorname.nachname.";
  // P7a: Sekretariat ohne Kürzel – der Name ist Pflicht, also kein „automatisch“ als Platzhalter
  if (!el("kfNameHinweis").hidden)   // nur beim Anlegen (formular() setzt das vorher)
    el("kfName").placeholder = r === "Sekretariat" ? "z. B. sekretariat" : "automatisch";
  el("kfZustaendigFeld").hidden = !(r === "Klassenlehrer" || r === "Stufenkoordination");
  el("kfZustJahr").hidden = el("kfZustaendigFeld").hidden;   // P5a
  el("kfZustaendigLabel").textContent = r === "Stufenkoordination" ? "Zuständig für Stufe" : "Zuständig für Klasse";
  el("kfZustaendig").placeholder = r === "Stufenkoordination" ? "z. B. Q1 (mehrere mit Komma)" : "z. B. 05A (mehrere mit Komma)";
  el("kfKuerzel").previousElementSibling.textContent = r === "Admin" ? "Lehrerkürzel (falls Lehrkraft)" : "Lehrerkürzel";
  const g = verw.formSchueler;
  const gew = el("kfSchuelerGewaehlt");
  gew.hidden = !g;
  gew.replaceChildren();
  // Nachtrag 5.2b-1: ohne Klasse kein Text „null".
  if (g) gew.append(h("span", { class: "g-name" }, nachnameZuerst(g.name) || `Schüler ${g.id}`),
    ...(g.klasse ? [h("span", { class: "g-klasse" }, g.klasse)] : []));
}

function formSuche(sofort) {
  clearTimeout(verw.formSuchTimer);
  verw.formSuchNr++;
  const q = el("kfSchuelerSuche").value.trim();
  if (q.length < 2) {
    el("kfTreffer").replaceChildren();
    el("kfTreffer").hidden = true;
    el("kfSchuelerInfo").textContent = q.length ? "Mindestens zwei Buchstaben eingeben." : "";
    return;
  }
  verw.formSuchTimer = setTimeout(async () => {
    const nr = ++verw.formSuchNr;
    el("kfSchuelerInfo").textContent = "Suche …";
    try {
      const liste = await senden("GET", `api/schueler?q=${encodeURIComponent(q)}&limit=11`);
      if (nr !== verw.formSuchNr) return;
      const zeigen = (liste || []).slice(0, 10);
      el("kfSchuelerInfo").textContent = zeigen.length === 0 ? "Niemand gefunden."
        : liste.length > 10 ? "Mehr als 10 Treffer – bitte genauer suchen." : "";
      el("kfTreffer").replaceChildren(...zeigen.map((s) => h("li", null,
        h("button", {
          type: "button", class: "treffer-knopf",
          onclick: () => {
            verw.formSchueler = { id: s.id, name: `${s.vorname} ${s.nachname}`, klasse: s.klasse || s.stufe || "" };
            el("kfSchuelerSuche").value = "";
            el("kfTreffer").replaceChildren();
            el("kfTreffer").hidden = true;
            el("kfSchuelerInfo").textContent = "";
            felderAnpassen();
            el("kfName").focus();
          },
        },
        h("span", { class: "t-name" }, `${s.nachname}, ${s.vorname}`),
        h("span", { class: "t-klasse" }, s.klasse || s.stufe || "")))));
      el("kfTreffer").hidden = zeigen.length === 0;
    } catch (f) {
      if (nr !== verw.formSuchNr) return;
      const t = aktionsFehler(f);
      if (t) el("kfSchuelerInfo").textContent = t;
    }
  }, sofort ? 0 : 250);
}

async function formSpeichern(e) {
  e.preventDefault();
  const rolle = el("kfRolle").value;
  const neu = verw.formModus === "neu";
  if (rolle === "Schueler" && !verw.formSchueler) {
    fehlerIn("kfFehler", "Bitte zuerst die Schülerin bzw. den Schüler suchen und auswählen.");
    el("kfSchuelerSuche").focus();
    return;
  }
  const body = {
    rolle,
    benutzername: el("kfName").value.trim(),
    lehrerKuerzel: rolle === "Schueler" || rolle === "Sekretariat" ? null : el("kfKuerzel").value.trim() || null,
    schuelerId: rolle === "Schueler" ? verw.formSchueler.id : null,
    zustaendig: rolle === "Klassenlehrer" || rolle === "Stufenkoordination" ? el("kfZustaendig").value.trim() : null,
  };
  if (!neu) body.zustaendigAktuellesSchuljahr = !el("kfZustNeuBox").hidden && el("kfZustNeu").checked;   // P5a (219)
  const knopf = el("kfSpeichern");
  knopf.disabled = true;
  fehlerIn("kfFehler", "");
  // P5c-1 (N3): unbekannte Klasse/Stufe → Rückfrage der API, dann mit „trotzdem“ noch einmal
  const speichern = () => (neu ? senden("POST", "api/konten", body) : senden("PUT", `api/konten/${verw.formKonto.id}`, body));
  const eingetippt = (body.zustaendig || "").split(/[,; ]+/).filter((x) => x).map((x) => x.toUpperCase()).join(", ");
  try {
    let d;
    try {
      d = await speichern();
    } catch (f) {
      if (!(f instanceof HttpFehler && f.status === 409 && f.daten && f.daten.rueckfrage)) throw f;
      if (!window.confirm(f.daten.fehler)) {
        fehlerIn("kfFehler", "Nicht gespeichert – bitte die Klasse bzw. Stufe prüfen (z. B. 07D).");
        el("kfZustaendig").focus();
        return;
      }
      body.zustaendigTrotzdem = true;
      d = await speichern();
    }
    const zust = neu ? d.konto.zustaendig : d.zustaendig;
    const angepasst = !!zust && !!eingetippt && zust !== eingetippt ? ` – zuständig für ${zust}` : "";
    if (neu) {
      dialogZu(el("kfDialog"));
      startpasswortZeigen(d.konto, d.startPasswort);
      if (angepasst) toast(`Angelegt${angepasst}.`);
    } else {
      dialogZu(el("kfDialog"));
      if (d.ich && (d.benutzername !== verw.formKonto.benutzername || d.lehrerKuerzel !== verw.formKonto.lehrerKuerzel)) {
        abmelden("Dein Konto wurde geändert. Bitte melde dich neu an.");
        return;
      }
      toast(`Gespeichert${angepasst}.`);
    }
    kontenLaden();
  } catch (f) {
    const t = aktionsFehler(f);
    if (t) {
      fehlerIn("kfFehler", t);
      const feld = f.daten && f.daten.feld;
      const ziel = { benutzername: "kfName", kuerzel: "kfKuerzel", zustaendig: "kfZustaendig", schueler: "kfSchuelerSuche", rolle: "kfRolle" }[feld];
      if (ziel && !el(ziel).closest("[hidden]")) el(ziel).focus();
    }
  } finally {
    knopf.disabled = false;
  }
}

// ---------------------------------------------------------------------
//  Sammelanlage
// ---------------------------------------------------------------------

const sammelArt = () => (document.querySelector('input[name="sArt"]:checked') || {}).value || "Lehrer";

function sammelSchritt(n) {
  el("sSchritt1").hidden = n !== 1;
  el("sSchritt2").hidden = n !== 2;
  el("sSchritt3").hidden = n !== 3;
  testkontenAnpassen();   // LT
}

/** LT (437, F3): Karte „Testkonten anlegen“ nur in Schritt 1 und nur, wenn die API sie anbietet (Probebetrieb). */
function testkontenAnpassen() {
  const u = verw.sammel.uebersicht;
  el("sTest").hidden = el("sSchritt1").hidden || !(u && u.testkonten === true);
}

/** LT (437, F3): Testkonten anlegen – neue Konten wie bei der Sammelanlage zeigen (Schritt 3), sonst nur ein Hinweis. */
async function testkontenAnlegen() {
  const knopf = el("sTestAnlegen");
  knopf.disabled = true;
  fehlerIn("sTestFehler", "");
  el("sTestInfo").hidden = true;
  try {
    const d = await senden("POST", "api/konten/testkonten", { anlegen: true });
    if (d.angelegt > 0) {
      verw.sammel.ergebnis = d;
      verw.sammel.gesichert = false;
      verw.sammel.vorschau = null;
      verw.sammel.codes = null;   // KZ
      renderSammelErgebnis();
      sammelSchritt(3);
      return;
    }
    const teile = d.zeilen.map((z) => z.status === "vorhanden" ? `${z.benutzername}: schon vorhanden`
      : `${z.benutzername}: ${z.hinweis || STATUS_SAMMEL[z.status] || z.status}`);
    el("sTestInfo").textContent = [...teile, ...(d.hinweise || [])].join(" · ");
    el("sTestInfo").hidden = false;
  } catch (f) {
    const t = aktionsFehler(f);
    if (t) fehlerIn("sTestFehler", t);
  } finally {
    knopf.disabled = false;
  }
}

async function sammelStart() {
  const s = verw.sammel;
  if (s.ergebnis) { sammelSchritt(3); return; }
  if (s.vorschau) { sammelSchritt(2); return; }
  sammelSchritt(1);
  fehlerIn("sFehler", "");
  try {
    const d = await senden("GET", "api/konten/sammel/uebersicht");
    s.uebersicht = d;
    renderSammelUebersicht();
    testkontenAnpassen();   // LT
  } catch (f) {
    const t = aktionsFehler(f);
    if (t) fehlerIn("sFehler", t);
  }
}

/**
 * KZ (447, 452): Für Klassenleitung/Stufenkoordination nur Schüler (ohne Wahl „Für wen?“); Häkchen „Elterncodes gleich mit
 * erzeugen“ nur bei Schülern und nur, wenn die Schule den Elternzugang anbietet.
 */
function sammelArtAnpassen() {
  const admin = darfVerwalten();
  document.querySelector("#sSchritt1 .art-wahl").hidden = !admin;
  if (!admin) {
    const r = document.querySelector('input[name="sArt"][value="Schueler"]');
    if (r) r.checked = true;
  }
  const schueler = sammelArt() === "Schueler";
  el("sGruppenBox").hidden = !schueler;
  el("sElternBox").hidden = !schueler || !state.elternZugang;
  sammelLeitungAnpassen();
}

function renderSammelUebersicht() {
  const u = verw.sammel.uebersicht;
  if (!u) return;
  el("sLehrerText").textContent = u.grundplan
    ? `Lehrkräfte aus dem Grundplan (${u.lehrkraefte}, davon ${u.lehrkraefteMitKonto} mit Konto)`
    : "Lehrkräfte (noch kein Grundplan veröffentlicht)";
  // Phase 5.2c-2 (192): Klassenleitung laut SchILD gleich als Rolle eintragen (Standard an)
  el("sLeitungText").textContent = `Klassenleitung laut SchILD gleich eintragen (${u.klassenleitungen || 0} Klassen) – ` +
    "neue Konten bekommen dann die Rolle Klassenleitung und ihre Klasse";
  sammelLeitungAnpassen();
  const gewaehlt = new Set([...document.querySelectorAll("#sGruppen input:checked")].map((i) => i.value));
  const box = el("sGruppen");
  if (u.gruppen.length === 0) {
    box.replaceChildren(h("p", { class: "such-info" }, darfVerwalten() ? "Noch keine Schülerdaten vorhanden."
      : "Für deine Zuständigkeit gibt es in diesem Schuljahr keine Klasse bzw. Stufe mit Schülern."));
  } else {
    const teil = (art, titel) => {
      const liste = u.gruppen.filter((g) => g.art === art);
      if (liste.length === 0) return null;
      return h("div", { class: "gruppen-teil" },
        h("p", { class: "gruppen-titel" }, titel),
        h("div", { class: "gruppen-raster" }, liste.map((g) =>
          h("label", { class: "gruppe-wahl" + (g.mitKonto >= g.schueler ? " fertig" : "") },
            h("input", { type: "checkbox", value: g.gruppe, checked: gewaehlt.has(g.gruppe) }),
            h("span", { class: "g-name" }, g.gruppe),
            h("span", { class: "g-zahl" }, g.mitKonto >= g.schueler ? "alle mit Konto" : `${g.schueler - g.mitKonto} ohne Konto`)))));
    };
    // KZ (K1): ein fehlender Teil (z. B. keine Oberstufe bei einer Klassenleitung) ist null – nicht als Text „null“ einfügen
    box.replaceChildren(...[
      h("div", { class: "knopfreihe klein" },
        h("button", { type: "button", class: "textknopf klein", onclick: () => gruppenAlle(true) }, "Alle ohne Konto"),
        h("button", { type: "button", class: "textknopf klein", onclick: () => gruppenAlle(false) }, "Keine")),
      teil("Klasse", "Klassen"),
      teil("Stufe", "Oberstufe")].filter(Boolean));
  }
  sammelArtAnpassen();   // KZ
}

function sammelLeitungAnpassen() {
  const u = verw.sammel.uebersicht;
  el("sLeitungBox").hidden = sammelArt() !== "Lehrer" || !u || !(u.klassenleitungen > 0);
}

function gruppenAlle(an) {
  for (const i of document.querySelectorAll("#sGruppen input[type=checkbox]"))
    i.checked = an && !i.closest(".gruppe-wahl").classList.contains("fertig");
}

async function sammelVorschau() {
  const art = sammelArt();
  const gruppen = [...document.querySelectorAll("#sGruppen input:checked")].map((i) => i.value);
  if (art === "Schueler" && gruppen.length === 0) {
    fehlerIn("sFehler", "Bitte mindestens eine Klasse oder Stufe auswählen.");
    return;
  }
  const knopf = el("sVorschau");
  knopf.disabled = true;
  fehlerIn("sFehler", "");
  const klassenleitungEintragen = art === "Lehrer" && !el("sLeitungBox").hidden && el("sLeitung").checked;
  const eltern = art === "Schueler" && !el("sElternBox").hidden && el("sEltern").checked;   // KZ (452)
  try {
    const d = await senden("POST", "api/konten/sammel", { art, gruppen, nur: null, anlegen: false, klassenleitungEintragen });
    verw.sammel.vorschau = d;
    verw.sammel.anfrage = { art, gruppen, klassenleitungEintragen, eltern };
    renderSammelVorschau();
    sammelSchritt(2);
    el("sTitel").focus();
  } catch (f) {
    const t = aktionsFehler(f);
    if (t) fehlerIn("sFehler", t);
  } finally {
    knopf.disabled = false;
  }
}

const STATUS_SAMMEL = { neu: "wird angelegt", vorhanden: "hat schon ein Konto", konflikt: "nicht möglich", angelegt: "angelegt" };

function renderSammelVorschau() {
  const d = verw.sammel.vorschau;
  const lehrer = d.art === "Lehrer";
  el("sTitel").textContent = lehrer ? "Vorschau: Lehrkräfte" : `Vorschau: ${verw.sammel.anfrage.gruppen.join(", ")}`;
  const teile = [`${d.neu} neu`, `${d.vorhanden} schon vorhanden`];
  if (d.konflikte) teile.push(`${d.konflikte} nicht möglich`);
  if (verw.sammel.anfrage.eltern) teile.push("danach Elterncodes");   // KZ (452)
  el("sZusammenfassung").textContent = teile.join(" · ") + (d.grundplan ? ` · Grundplan ${d.grundplan}` : "");
  el("sZeilen").replaceChildren(...d.zeilen.map((z) => h("tr", { class: "z-" + z.status },
    h("td", { class: "spalte-wahl" }, z.status === "neu"
      ? h("input", { type: "checkbox", checked: true, value: z.schluessel, "aria-label": `${z.anzeige} anlegen`, onchange: sammelZaehlen })
      : null),
    h("td", null, z.anzeige, z.gruppe && !lehrer ? h("span", { class: "t-klasse" }, " " + z.gruppe) : null,
      z.name ? h("span", { class: "t-klasse" }, " · " + z.name) : null),
    h("td", { class: "mono" }, z.benutzername),
    h("td", null, STATUS_SAMMEL[z.status] || z.status, z.hinweis ? h("span", { class: "z-hinweis" }, z.hinweis) : null))));
  sammelZaehlen();
}

function sammelZaehlen() {
  const n = document.querySelectorAll("#sZeilen input:checked").length;
  const k = el("sAnlegen");
  k.disabled = n === 0;
  k.textContent = n === 1 ? "1 Konto anlegen" : `${n} Konten anlegen`;
}

async function sammelAnlegen() {
  const a = verw.sammel.anfrage;
  const nur = [...document.querySelectorAll("#sZeilen input:checked")].map((i) => i.value);
  if (!a || nur.length === 0) return;
  const knopf = el("sAnlegen");
  knopf.disabled = true;
  knopf.textContent = nur.length > 50 ? `Lege ${nur.length} Konten an … (dauert etwas)` : "Lege an …";
  fehlerIn("sFehler2", "");
  try {
    const d = await senden("POST", "api/konten/sammel",
      { art: a.art, gruppen: a.gruppen, nur, anlegen: true, klassenleitungEintragen: !!a.klassenleitungEintragen });
    verw.sammel.ergebnis = d;
    verw.sammel.gesichert = false;
    verw.sammel.vorschau = null;
    verw.sammel.codes = null;
    verw.sammel.codesGedruckt = false;
    if (a.eltern) {
      // KZ (452): im selben Arbeitsgang die Elterncodes der gewählten Klassen bzw. Stufen (Standard: nur Kinder ohne
      // Elternkonto und ohne offenen Code)
      knopf.textContent = "Erzeuge Elterncodes …";
      verw.sammel.codes = await sammelElterncodes(a.gruppen);
    }
    renderSammelErgebnis();
    sammelSchritt(3);
  } catch (f) {
    const t = aktionsFehler(f);
    if (t) fehlerIn("sFehler2", t);
    sammelZaehlen();
  }
}

function sammelZettel() {
  const d = verw.sammel.ergebnis;
  if (!d) return [];
  const test = d.art === "Test";   // LT: Testkonten – Anzeige ist schon „Lehrkraft L1“, „Eltern von …“
  return d.zeilen.filter((z) => z.status === "angelegt").map((z) => ({
    name: test ? z.anzeige
      : d.art === "Lehrer" ? (z.name ? `${z.anzeige} · ${z.name}` : z.anzeige) : z.anzeige.split(", ").reverse().join(" "),
    gruppe: test ? z.gruppe || ""
      : d.art === "Lehrer" ? (z.hinweis ? z.hinweis.replace(" (laut SchILD)", "") : "Lehrkraft") : z.gruppe || "",
    benutzername: z.benutzername,
    passwort: z.startPasswort,
    id: z.schluessel,   // KZ: Schüler-Id (Kombiblatt)
  }));
}

/**
 * KZ (452): Elterncodes der Klassen bzw. Stufen der Sammelanlage erzeugen (je Gruppe ein Aufruf). Ergebnis:
 * { codes: [Zeilen „erzeugt“ mit letzterTag, schule, app], reihe: [Schüler-Ids in der Reihenfolge der Listen],
 *   gruende: Map(Id → Grund), uebersprungen, fehler: [Texte], letzterTag }.
 */
async function sammelElterncodes(gruppen) {
  const e = { codes: [], reihe: [], gruende: new Map(), uebersprungen: 0, fehler: [], letzterTag: null };
  for (const g of gruppen) {
    try {
      const d = await senden("POST", "api/eltern/sammelcodes", { gruppe: g, erzeugen: true });
      e.letzterTag = d.letzterTag;
      for (const z of d.zeilen) {
        e.reihe.push(String(z.schuelerId));
        if (z.status === "erzeugt")
          e.codes.push({ ...z, letzterTag: d.letzterTag, schule: d.schule, app: d.app });
        else if (z.grund) e.gruende.set(String(z.schuelerId), z.grund);
      }
      e.uebersprungen += d.uebersprungen;
    } catch (f) {
      const t = aktionsFehler(f);
      if (t !== null) e.fehler.push(`${g}: ${t}`);
    }
  }
  return e;
}

function sammelElternText(c) {
  const n = c.codes.length;
  const teile = [n === 0 ? "Keine Elterncodes erzeugt."
    : `${n} ${n === 1 ? "Elterncode" : "Elterncodes"} erzeugt – gültig bis ${kurzDatum(c.letzterTag)}, je nur einmal.`];
  if (c.uebersprungen) teile.push(`${c.uebersprungen} ${c.uebersprungen === 1 ? "Kind bekam" : "Kinder bekamen"} keinen ` +
    "neuen Code (schon ein Elternkonto, offener Code, volljährig …) – siehe „Elterncodes für eine Klasse …“.");
  for (const f of c.fehler) teile.push(f);
  if (n > 0) teile.push("Die Codes erscheinen nur jetzt: bitte die Blätter drucken.");
  return teile.join(" ");
}

function renderSammelErgebnis() {
  const d = verw.sammel.ergebnis;
  const teile = [`${d.angelegt} ${d.angelegt === 1 ? "Konto" : "Konten"} angelegt`];
  if (d.vorhanden) teile.push(`${d.vorhanden} hatten schon ein Konto`);
  if (d.konflikte) teile.push(`${d.konflikte} nicht möglich`);
  el("sErgebnis").textContent = teile.join(" · ") + ".";
  // LT: Hinweise der Testkonten (nicht möglich, Elternzugang aus, gemeinsames Startpasswort) – nur bei Art „Test“
  const extra = d.art !== "Test" ? [] : [
    ...d.zeilen.filter((z) => z.status === "konflikt" && z.hinweis).map((z) => `${z.benutzername}: ${z.hinweis}`),
    ...(d.hinweise || [])];
  el("sErgebnisHinweis").textContent = extra.join(" ");
  el("sErgebnisHinweis").hidden = extra.length === 0;
  // KZ (452): Elterncodes im selben Arbeitsgang
  const c = verw.sammel.codes;
  const mitCode = new Set(c ? c.codes.map((x) => String(x.schuelerId)) : []);
  el("sElternInfo").textContent = c ? sammelElternText(c) : "";
  el("sElternInfo").hidden = !c;
  el("sKombi").hidden = !(c && c.codes.length);
  el("sDrucken").className = c && c.codes.length ? "textknopf" : "hauptknopf";
  el("sErgebnisZeilen").replaceChildren(...d.zeilen.filter((z) => z.status === "angelegt").map((z) =>
    h("tr", null,
      h("td", null, z.anzeige, z.gruppe ? h("span", { class: "t-klasse" }, " " + z.gruppe) : null,
        z.name ? h("span", { class: "t-klasse" }, " · " + z.name) : null,
        mitCode.has(String(z.schluessel)) ? h("span", { class: "t-klasse" }, " · mit Elterncode") : null),
      h("td", { class: "mono" }, z.benutzername),
      h("td", { class: "mono passwort-text" }, z.startPasswort))));
}

function sammelFertig() {
  if (!startpasswoerterVerwerfen()) return;
  verw.sammel = sammelLeer();
  el("sElternInfo").textContent = "";
  el("sElternInfo").hidden = true;
  el("sKombi").hidden = true;
  el("sErgebnisZeilen").replaceChildren();
  el("sZeilen").replaceChildren();
  sammelStart();
}

// ---------------------------------------------------------------------
//  Protokoll
// ---------------------------------------------------------------------

async function protokollLaden() {
  const nr = ++verw.ladeNr;
  const k = verw.protokollKonto;
  el("pInfo").replaceChildren("Lade …");
  try {
    const liste = await senden("GET", `api/konten/protokoll?limit=300${k ? "&konto=" + k.id : ""}`);
    if (nr !== verw.ladeNr) return;
    const info = [];
    info.push(k ? `Nur Konto ${k.name}: ` : "");
    info.push(liste.length === 0 ? "Keine Einträge." : liste.length === 1 ? "1 Eintrag" : `${liste.length} Einträge`);
    el("pInfo").replaceChildren(info.join(""), k ? " " : "", k
      ? h("button", { type: "button", class: "textknopf klein", onclick: () => { verw.protokollKonto = null; protokollLaden(); } }, "Alle zeigen")
      : "");
    el("pListe").replaceChildren(...liste.map((p) => h("li", { class: "p-eintrag" },
      h("span", { class: "p-zeit" }, datumZeit(p.zeit)),
      h("span", { class: "p-text" },
        h("strong", null, p.aktion), " · ", p.konto,
        h("span", { class: "p-wer" }, ` (durch ${p.akteur})`)),
      p.details ? h("span", { class: "p-details" }, p.details) : null)));
  } catch (f) {
    if (nr !== verw.ladeNr) return;
    const t = aktionsFehler(f);
    if (t !== null) { el("pInfo").textContent = t; el("pListe").replaceChildren(); }
  }
}

// ---------------------------------------------------------------------
//  Downloads (Phase 4.3, Entscheidung 65): wer hat wann welche Datei geladen
// ---------------------------------------------------------------------

const DOWNLOAD_ARTEN = {
  KlassenbuchPdf: "Klassenbuch (PDF)",
  KursheftPdf: "Kursheft (PDF)",
  FehlzeitenCsv: "Fehlzeiten (CSV)",
  Archiv: "Jahresarchiv (Zip)",
  ArchivExport: "Archiv-Export eines Schuljahres (Zip)",   // P5c-1
  // P4b (210): Rückweg nach SchILD – abgeholt vom Desktop bzw. gemeldete Datei
  SchildRueckweg: "Rückweg nach SchILD (abgeholt)",
  SchildRueckwegDatei: "Rückweg nach SchILD (Datei)",
  SchildRueckwegProbe: "Rückweg nach SchILD (Probedatei)",
  Auskunft: "Auskunft (Art. 15)",   // P6b (234, 235)
};

const kurzDatum = (iso) => { const [j, m, t] = String(iso).split("-"); return `${t}.${m}.${j}`; };

async function downloadsLaden() {
  const nr = ++verw.ladeNr;
  const art = el("dArt").value;
  const person = el("dPerson").value.trim();
  el("dInfo").replaceChildren("Lade …");
  try {
    let url = "api/berichte/protokoll?limit=500";
    if (art) url += "&art=" + encodeURIComponent(art);
    if (person) url += "&akteur=" + encodeURIComponent(person);
    const liste = await senden("GET", url);
    if (nr !== verw.ladeNr) return;
    const gefiltert = art || person;
    el("dInfo").textContent = liste.length === 0
      ? (gefiltert ? "Keine Downloads zu diesem Filter." : "Noch keine Downloads.")
      : `${liste.length === 1 ? "1 Download" : `${liste.length} Downloads`}${liste.length >= 500 ? " (die neuesten 500)" : ""}`;
    el("dListe").replaceChildren(...liste.map((p) => h("li", { class: "p-eintrag" },
      h("span", { class: "p-zeit" }, datumZeit(p.zeit)),
      h("span", { class: "p-text" },
        h("strong", null, DOWNLOAD_ARTEN[p.art] || p.art), " · ", p.was,
        h("span", { class: "p-wer" }, ` (durch ${p.akteur})`)),
      h("span", { class: "p-details" },
        `Zeitraum ${kurzDatum(p.von)} – ${kurzDatum(p.bis)}` + (p.mitSchuelerEintraegen ? " · mit Schülereinträgen" : "")))));
  } catch (f) {
    if (nr !== verw.ladeNr) return;
    const t = aktionsFehler(f);
    if (t !== null) { el("dInfo").textContent = t; el("dListe").replaceChildren(); }
  }
}

// ---------------------------------------------------------------------
//  Phase 5.2c-2 (Entscheidungen 192, 196): Reiter „SchILD" – Vorschläge aus SchILD und SchILD-Importe (nur Admin)
// ---------------------------------------------------------------------

function schildLaden() {
  const teil = verw.schildTeil;
  for (const b of document.querySelectorAll("#schTeile [data-teil]"))
    b.setAttribute("aria-selected", String(b.dataset.teil === teil));
  el("schVorschlaege").hidden = teil !== "vorschlaege";
  el("schImporte").hidden = teil !== "importe";
  if (teil === "importe") schildImporteLaden();
  else schildVorschlaegeLaden();
}

const SCH_ART = { uebernehmen: "Übernehmen", entfernen: "Zuständigkeit entfernen", hinweis: "Hinweis", keinKonto: "Kein Konto" };

async function schildVorschlaegeLaden() {
  const nr = ++verw.ladeNr;
  el("schInfo").textContent = "Lade …";
  fehlerIn("schFehler", "");
  try {
    const d = await senden("GET", "api/konten/schild-vorschlaege");
    if (nr !== verw.ladeNr) return;
    renderSchildVorschlaege(d);
  } catch (f) {
    if (nr !== verw.ladeNr) return;
    const t = aktionsFehler(f);
    if (t !== null) {
      el("schInfo").textContent = t;
      el("schListe").replaceChildren();
      el("schAlle").hidden = true;
    }
  }
}

function renderSchildVorschlaege(d) {
  const liste = d.vorschlaege || [];
  const anzahl = (art) => liste.filter((v) => v.art === art).length;
  let info;
  if (!d.schuljahr) info = "Noch kein Grundplan veröffentlicht.";
  else if (!d.klassenMitLeitung)
    info = `Schuljahr ${d.schuljahr}: noch keine Klassenleitung aus SchILD – sie kommt mit dem nächsten SchILD-Import vom ` +
      "Verwaltungsrechner (Klassen.dat).";
  else {
    const teile = [];
    if (anzahl("uebernehmen")) teile.push(`${anzahl("uebernehmen")} zum Übernehmen`);
    if (anzahl("entfernen")) teile.push(`${anzahl("entfernen")} zum Entfernen`);
    if (anzahl("hinweis")) teile.push(anzahl("hinweis") === 1 ? "1 Hinweis" : `${anzahl("hinweis")} Hinweise`);
    if (anzahl("keinKonto")) teile.push(`${anzahl("keinKonto")} ohne Konto`);
    info = `Schuljahr ${d.schuljahr}: Klassenleitung laut SchILD für ${d.klassenMitLeitung} von ${d.klassen} Klassen · ` +
      (teile.length ? teile.join(" · ") : "alle Konten passen");
  }
  el("schInfo").textContent = info;
  const alle = el("schAlle");
  const n = anzahl("uebernehmen");
  alle.hidden = n < 2;
  alle.disabled = false;
  alle.textContent = `Alle übernehmen (${n})`;
  verw.schildVorschlaege = liste;
  el("schListe").replaceChildren(...liste.map(vorschlagZeile));
}

function vorschlagZeile(v) {
  const knoepfe = [];
  if (v.art === "uebernehmen")
    knoepfe.push(h("button", { type: "button", class: "hauptknopf klein sch-knopf", onclick: (e) =>
      bestaetigen(e.currentTarget, "Übernehmen? Nochmal tippen", () => vorschlaegeAnwenden(e.currentTarget, [v.schluessel])) },
    "Übernehmen"));
  else if (v.art === "entfernen")
    knoepfe.push(h("button", { type: "button", class: "textknopf sch-knopf", onclick: (e) =>
      bestaetigen(e.currentTarget, "Wirklich entfernen? Nochmal tippen", () => vorschlaegeAnwenden(e.currentTarget, [v.schluessel])) },
    `Zuständigkeit ${v.klasse} entfernen`));
  return h("li", { class: "p-eintrag sch-" + v.art },
    h("span", { class: "p-text" },
      h("strong", null, `${SCH_ART[v.art] || v.art} · ${v.klasse}`),
      v.konto ? ` · Konto ${v.konto}` : ` · ${v.kuerzel}`,
      v.gesperrt ? h("span", { class: "marke gesperrt" }, "gesperrt") : null),
    h("span", { class: "p-details" }, v.text),
    v.aenderung ? h("span", { class: "p-details" }, "Änderung: " + v.aenderung) : null,
    knoepfe.length ? h("span", { class: "knopfreihe klein" }, ...knoepfe) : null);
}

/** „Alle übernehmen": nur die Vorschläge „Übernehmen" (Entfernen bleibt einzeln – z. B. Stellvertretung von Hand). */
function schildAlleUebernehmen() {
  const liste = (verw.schildVorschlaege || []).filter((v) => v.art === "uebernehmen");
  if (liste.length === 0) return;
  const zeilen = liste.slice(0, 30).map((v) => `• ${v.konto}: ${v.aenderung || "Klassenleitung " + v.klasse}`);
  if (liste.length > 30) zeilen.push(`… und ${liste.length - 30} weitere`);
  if (!window.confirm(`Diese ${liste.length} Vorschläge übernehmen? Die Lehrkräfte werden auf ihren Geräten abgemeldet.\n\n` +
    zeilen.join("\n"))) return;
  vorschlaegeAnwenden(el("schAlle"), liste.map((v) => v.schluessel));
}

async function vorschlaegeAnwenden(knopf, schluessel) {
  knopf.disabled = true;
  fehlerIn("schFehler", "");
  try {
    const d = await senden("POST", "api/konten/schild-vorschlaege", { schluessel });
    const teile = [d.angewendet === 1 ? "1 Änderung übernommen" : `${d.angewendet} Änderungen übernommen`];
    if (d.konten && d.konten.length) teile.push(`Konten: ${d.konten.join(", ")}`);
    if (d.nichtMehrAktuell) teile.push(`${d.nichtMehrAktuell} nicht mehr aktuell`);
    toast(teile.join(" · "));
    schildVorschlaegeLaden();
  } catch (f) {
    const t = aktionsFehler(f);
    if (t) fehlerIn("schFehler", t);
    knopf.disabled = false;
    if (knopf.dataset.text) {
      knopf.textContent = knopf.dataset.text;
      knopf.classList.remove("warnung");
      knopf.dataset.bestaetigt = "";
    }
  }
}

async function schildImporteLaden() {
  const nr = ++verw.ladeNr;
  el("siInfo").textContent = "Lade …";
  try {
    const d = await senden("GET", "api/schild/protokolle?limit=200");
    if (nr !== verw.ladeNr) return;
    const liste = d.protokolle || [];
    el("siInfo").textContent = liste.length === 0 ? "Noch kein SchILD-Import."
      : `${d.gesamt} ${d.gesamt === 1 ? "Import" : "Importe"}` + (d.gesamt > liste.length ? ` – die neuesten ${liste.length}` : "");
    el("siListe").replaceChildren(...liste.map(importZeile));
  } catch (f) {
    if (nr !== verw.ladeNr) return;
    const t = aktionsFehler(f);
    if (t !== null) { el("siInfo").textContent = t; el("siListe").replaceChildren(); }
  }
}

function importZeile(p) {
  const zahlen = [`neu ${p.neu}`, `geändert ${p.geaendert}`, `Klassenwechsel ${p.klassenwechsel}`,
    `Kurs-/Gruppenwechsel ${p.kurswechsel}`, `Abgänge ${p.abgaenge}`, `unverändert ${p.unveraendert}`];
  if (p.uebersprungen) zahlen.push(`übersprungen ${p.uebersprungen}`);
  if (p.zusammengefuehrt) zahlen.push(`zusammengeführt ${p.zusammengefuehrt}`);
  if (p.neuZuordnung) zahlen.push(`neu zugeordnet ${p.neuZugeordnet}`);
  const kopf = [`Nr. ${p.id}`, `${p.schuljahr}, Abschnitt ${p.abschnitt}`, `gilt ab ${kurzDatum(p.giltAb)}`,
    p.pseudo ? "Pseudodaten" : "echte Daten"];
  const schluessel = p.kennung
    ? `Schlüssel ${p.kennung}` + (p.neuZuordnung && p.kennungVorher ? ` (bisher ${p.kennungVorher})` : "")
    : "Schlüssel: – (Import vor 5.2c)";
  // P3 (Kleinigkeit a): Klassenleitung und Namen der Lehrkräfte – nur Zahlen; null = keine Angabe bzw. Import vor P3.
  const schild = [];
  if (p.klassenleitungKlassen != null)
    schild.push(`Klassenleitung: ${p.klassenleitungKlassen} ${p.klassenleitungKlassen === 1 ? "Klasse" : "Klassen"} ` +
      `(erstmals ${p.klassenleitungNeu}, geändert ${p.klassenleitungGeaendert})`);
  if (p.lehrkraefte != null)
    schild.push(`Namen der Lehrkräfte: ${p.lehrkraefte} (neu ${p.lehrkraefteNeu}, geändert ${p.lehrkraefteGeaendert}, ` +
      `entfernt ${p.lehrkraefteEntfernt})`);
  return h("li", { class: "p-eintrag" },
    h("span", { class: "p-zeit" }, datumZeit(p.zeit)),
    h("span", { class: "p-text" },
      h("strong", null, kopf.join(" · ")),
      h("span", { class: "p-wer" }, ` (${p.akteur})`),
      p.neuZuordnung ? h("span", { class: "marke start" }, "Neu-Zuordnung") : null),
    h("span", { class: "p-details" }, zahlen.join(" · ")),
    schild.length ? h("span", { class: "p-details" }, schild.join(" · ")) : null,
    h("span", { class: "p-details" }, schluessel));
}

// ---------------------------------------------------------------------
//  Zugangszettel drucken, CSV speichern
// ---------------------------------------------------------------------

/** Ein Zugangszettel (Schüler- bzw. Personalkonto) – KZ: auch für das Kombiblatt. */
function zettelArtikel(z) {
  const adresse = location.origin + location.pathname.replace(/index\.html$/, "");
  return h("article", { class: "zettel" },
    h("p", { class: "z-titel" }, "Zugang zum Stundenplan"),
    h("p", { class: "z-name" }, z.name, z.gruppe ? h("span", { class: "z-gruppe" }, ` · ${z.gruppe}`) : null),
    h("dl", null,
      h("dt", null, "Adresse"), h("dd", null, adresse),
      h("dt", null, "Benutzername"), h("dd", { class: "z-wert" }, z.benutzername),
      h("dt", null, "Startpasswort"), h("dd", { class: "z-wert" }, z.passwort)),
    h("p", { class: "z-hinweis" },
      "Beim ersten Anmelden legst du ein eigenes Passwort fest. Danach diesen Zettel vernichten."));
}

/** KZ (452): Platzhalter auf dem Kombiblatt, wenn eine Hälfte fehlt. */
function zettelLeer(titel, text) {
  return h("article", { class: "zettel z-leer" }, h("p", { class: "z-titel" }, titel), h("p", { class: "z-hinweis" }, text));
}

function zettelDrucken(liste) {
  if (!liste.length) return;
  el("druck").replaceChildren(...liste.map(zettelArtikel));
  document.body.classList.add("druckt");
  window.print();
  // Manche Browser kehren erst nach dem Druckdialog zurück, andere sofort – aufgeräumt wird bei „afterprint".
}

/**
 * KZ (452): je Kind ein A4-Blatt – oben der Schülerzugang (nur neu angelegte Konten), unten der Elterncode (nur Kinder mit
 * neuem Code). Fehlt eine Hälfte, steht dort der Grund. Reihenfolge wie die Listen der Klassen bzw. Stufen.
 */
function kombiDrucken() {
  const s = verw.sammel;
  const c = s.codes;
  if (!c || !c.codes.length) return;
  const schueler = new Map(sammelZettel().map((z) => [String(z.id), z]));
  const eltern = new Map(c.codes.map((x) => [String(x.schuelerId), x]));
  const ids = [...new Set([...c.reihe, ...schueler.keys()])].filter((id) => schueler.has(id) || eltern.has(id));
  el("druck").replaceChildren(...ids.map((id) => {
    const grund = c.gruende.get(id);
    return h("div", { class: "kb-blatt" },
      schueler.has(id) ? zettelArtikel(schueler.get(id))
        : zettelLeer("Zugang zum Stundenplan", "Das Schülerkonto gab es schon – hier steht kein neuer Zugang."),
      eltern.has(id) ? etZettelArtikel(eltern.get(id))
        : zettelLeer("Elternzugang", grund ? `Kein neuer Elterncode: ${grund}.` : "Kein neuer Elterncode."));
  }));
  s.gesichert = true;
  s.codesGedruckt = true;
  document.body.classList.add("druckt");
  window.print();
}

function druckAufraeumen() {
  document.body.classList.remove("druckt");
  el("druck").replaceChildren();
}

function csvSpeichern(liste, dateiname) {
  if (!liste.length) return;
  const zelle = (v) => {
    let s = String(v === null || v === undefined ? "" : v);
    if (/^[=+\-@\t\r]/.test(s)) s = "'" + s; // keine Formeln in Excel
    return /[;"\n\r]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s;
  };
  const zeilen = [["Name", "Klasse/Stufe", "Benutzername", "Startpasswort"],
    ...liste.map((z) => [z.name, z.gruppe, z.benutzername, z.passwort])];
  const text = "﻿" + zeilen.map((r) => r.map(zelle).join(";")).join("\r\n") + "\r\n";
  const url = URL.createObjectURL(new Blob([text], { type: "text/csv;charset=utf-8" }));
  const a = h("a", { href: url, download: dateiname, hidden: true });
  document.body.append(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 15000);
}

// ---------------------------------------------------------------------
//  Bedienung verdrahten (aus start() in app.js)
// ---------------------------------------------------------------------

function kontenInit() {
  // Passwort
  el("pwForm").addEventListener("submit", pwSpeichern);
  el("pwNeu").addEventListener("input", pwRegelZeigen);
  el("pwZeigen").addEventListener("click", () => {
    pwSichtbar(el("pwNeu").type === "password");
    el("pwNeu").focus();
  });
  el("pwAbbrechen").addEventListener("click", () => {
    if (pwModus === "pflicht") { pwMerk = ""; abmelden(); }
    else dialogZu(el("pwDialog"));
  });
  el("pwDialog").addEventListener("close", () => {
    pwFormLeeren();
    el("pwHeimat").append(el("pwForm"));
  });
  hintergrundSchliesst(el("pwDialog"), () => dialogZu(el("pwDialog")));
  el("pwAendernKnopf").addEventListener("click", pwDialogOeffnen);

  // Verwaltung
  el("kontenKnopf").addEventListener("click", zeigeVerwaltung);
  el("verwZurueck").addEventListener("click", zurueckZumPlan);
  for (const b of document.querySelectorAll("#verwReiter [data-reiter]"))
    b.addEventListener("click", () => { if (verw.reiter !== b.dataset.reiter) reiterWaehlen(b.dataset.reiter); });
  el("verwReiter").addEventListener("keydown", (e) => {
    if (e.key !== "ArrowRight" && e.key !== "ArrowLeft") return;
    const liste = ["konten", "sammel", "protokoll", "zugriffe", "downloads", "schild"]
      .filter((r) => darfVerwalten() || LEITUNG_REITER.includes(r));   // KZ (447)
    const i = (liste.indexOf(verw.reiter) + (e.key === "ArrowRight" ? 1 : liste.length - 1)) % liste.length;
    reiterWaehlen(liste[i]);
    document.querySelector(`#verwReiter [data-reiter="${liste[i]}"]`).focus();
  });

  el("kSuche").addEventListener("input", () => {
    clearTimeout(verw.suchTimer);
    verw.suchTimer = setTimeout(kontenLaden, 250);
  });
  el("kSuche").addEventListener("keydown", (e) => { if (e.key === "Enter") { e.preventDefault(); clearTimeout(verw.suchTimer); kontenLaden(); } });
  el("kRolle").addEventListener("change", kontenLaden);
  // Phase 4.3: Downloads filtern
  el("dArt").addEventListener("change", downloadsLaden);
  el("dPerson").addEventListener("input", () => {
    clearTimeout(verw.downloadTimer);
    verw.downloadTimer = setTimeout(downloadsLaden, 250);
  });
  el("dPerson").addEventListener("keydown", (e) => {
    if (e.key === "Enter") { e.preventDefault(); clearTimeout(verw.downloadTimer); downloadsLaden(); }
  });
  el("kFilter").addEventListener("change", kontenLaden);
  el("kNeu").addEventListener("click", () => formular("neu"));
  el("kElternSammel").addEventListener("click", () => ecOeffnen());   // KZ (448), Dialog in eltern.js

  el("kdZu").addEventListener("click", () => dialogZu(el("kDialog")));
  hintergrundSchliesst(el("kDialog"), () => dialogZu(el("kDialog")));

  el("kfForm").addEventListener("submit", formSpeichern);
  el("kfRolle").addEventListener("change", () => { fehlerIn("kfFehler", ""); felderAnpassen(); });
  el("kfAbbrechen").addEventListener("click", () => dialogZu(el("kfDialog")));
  el("kfSchuelerSuche").addEventListener("input", () => formSuche(false));
  el("kfSchuelerSuche").addEventListener("keydown", (e) => {
    if (e.key === "Enter") { e.preventDefault(); formSuche(true); }
    else if (e.key === "ArrowDown") {
      const erster = el("kfTreffer").querySelector("button");
      if (erster) { e.preventDefault(); erster.focus(); }
    }
  });
  el("kfTreffer").addEventListener("keydown", (e) => {
    const knoepfe = [...el("kfTreffer").querySelectorAll("button")];
    const i = knoepfe.indexOf(document.activeElement);
    if (i < 0) return;
    if (e.key === "ArrowDown" && i < knoepfe.length - 1) { e.preventDefault(); knoepfe[i + 1].focus(); }
    else if (e.key === "ArrowUp") { e.preventDefault(); (i > 0 ? knoepfe[i - 1] : el("kfSchuelerSuche")).focus(); }
  });

  // Startpasswort-Dialog
  el("spDrucken").addEventListener("click", () => { if (verw.einzelZettel) zettelDrucken([verw.einzelZettel]); });
  el("spKopieren").addEventListener("click", async () => {
    const z = verw.einzelZettel;
    if (!z) return;
    try {
      await navigator.clipboard.writeText(`Benutzername: ${z.benutzername}\nStartpasswort: ${z.passwort}`);
      el("spKopieren").textContent = "Kopiert";
    } catch {
      el("spKopieren").textContent = "Kopieren nicht möglich";
    }
  });
  const spLeeren = () => {
    verw.einzelZettel = null;
    el("spName").textContent = "";
    el("spPasswort").textContent = "";
    el("spFuer").textContent = "";
  };
  el("spFertig").addEventListener("click", () => { spLeeren(); dialogZu(el("spDialog")); });
  el("spDialog").addEventListener("close", spLeeren); // auch bei Esc

  // Sammelanlage
  for (const r of document.querySelectorAll('input[name="sArt"]'))
    r.addEventListener("change", () => {
      sammelArtAnpassen();   // KZ
      fehlerIn("sFehler", "");
    });
  el("sVorschau").addEventListener("click", sammelVorschau);
  el("sZurueck").addEventListener("click", () => {
    verw.sammel.vorschau = null;
    el("sZeilen").replaceChildren();
    sammelSchritt(1);
    renderSammelUebersicht();
  });
  el("sAnlegen").addEventListener("click", sammelAnlegen);
  el("sDrucken").addEventListener("click", () => {
    const liste = sammelZettel();
    if (!liste.length) return;
    verw.sammel.gesichert = true;
    zettelDrucken(liste);
  });
  el("sCsv").addEventListener("click", () => {
    const liste = sammelZettel();
    if (!liste.length) return;
    verw.sammel.gesichert = true;
    const a = verw.sammel.ergebnis.art;
    const art = a === "Lehrer" ? "Lehrkraefte" : a === "Test" ? "Testkonten" : "Schueler";
    csvSpeichern(liste, `Zugangsdaten_${art}_${heuteIso()}.csv`);
  });
  el("sKombi").addEventListener("click", kombiDrucken);   // KZ (452)
  el("sFertig").addEventListener("click", sammelFertig);
  el("sTestAnlegen").addEventListener("click", testkontenAnlegen);   // LT (437, F3)

  // Phase 5.2c-2: Reiter „SchILD"
  for (const b of document.querySelectorAll("#schTeile [data-teil]"))
    b.addEventListener("click", () => { if (verw.schildTeil !== b.dataset.teil) { verw.schildTeil = b.dataset.teil; schildLaden(); } });
  el("schAlle").addEventListener("click", schildAlleUebernehmen);

  window.addEventListener("afterprint", druckAufraeumen);
  // Seite verlassen mit ungesicherten Startpasswörtern: Browser fragt nach.
  window.addEventListener("beforeunload", (e) => {
    const s = verw.sammel;
    if ((s.ergebnis && s.ergebnis.angelegt && !s.gesichert) || sammelCodesOffen()) { e.preventDefault(); e.returnValue = ""; }
  });
}
