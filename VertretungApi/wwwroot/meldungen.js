"use strict";
// =====================================================================
//  Stundenplan-PWA – Fehlmeldungen und Sekretariat (P7a, Entscheidungen 346–360)
//
//  - Sekretariat (Rolle „Sekretariat“): eigene Startseite #sekretariat statt des Plans – Schüler suchen (Name, wahlweise
//    Klasse; höchstens 20 Treffer), antippen, Zeitraum (Vorbelegung heute, ganzer Tag; „Nur einzelne Stunden“
//    aufklappbar), „gemeldet von“, „Weg“, „Eintragen“. Darunter „Heute eingetragen“ mit „Zurücknehmen“ (eigene, am selben
//    Tag) und – nur wenn Meldungen des Sekretariats als Entschuldigung gelten – „Als Entschuldigung übernehmen“. Ist das
//    Sekretariat ausgeschaltet, steht nur der Hinweis da. Keine Pläne, kein Klassenbuch.
//  - Klassenleitung, Stufenkoordination, Admin: Klassenbuch → Reiter „Meldungen“ (fehlzeiten.js ruft mlReiter… auf):
//    neue oben, je Meldung „Gesehen“, „Als Entschuldigung übernehmen…“, „Zurücknehmen“, Abgleich mit dem Klassenbuch;
//    „Meldung eintragen…“ (Dialog #mlDialog – dasselbe Formular, Auswahl aus der Klasse) auch im Schülerdetail.
//  - Stundenblatt: „abgemeldet (…)“ und Vorbelegung „fehlt“ – in klassenbuch.js.
//  - KZ (448): Abschnitt „Elternzugang“ unter „Heute eingetragen“ – „Elterncodes für eine Klasse …“ (Dialog in eltern.js),
//    nur mit „Sekretariat gibt Codes aus“ (rechte.elternCodes).
//  - P7b-1 (358): Im Formular des Sekretariats „Code für Eltern…“, wenn der Admin es erlaubt (rechte.elternCodes) – Dialog
//    aus eltern.js.
//
//  Datenschutz: nichts davon im Browser-Speicher; beim Abmelden bzw. Verlassen geleert. Die Art („Krankheit“) zeigt nur
//  die Liste der Leitung (348).
//  Wird nach eintraege.js und VOR hilfe.js/app.js geladen; Einstieg meldungenInit(). Präfix ml…/sk….
// =====================================================================

const ML_VON = [["Eltern", "Eltern"], ["SchuelerSelbst", "Schüler selbst"], ["Schule", "Schule (nach Hause geschickt)"],
  ["Sonstige", "sonstige"]];
const ML_WEG = [["Telefonisch", "telefonisch"], ["Persoenlich", "persönlich"]];

const ml = {
  rechte: null,      // Sekretariat: Antwort api/meldungen/rechte
  ladeNr: 0,
  suchNr: 0,
  suchTimer: null,
  heute: null,       // Antwort api/meldungen/heute
  form: null,        // offenes Formular: { ort: "sek" | "dialog", o, f: Felder }
  sendet: false,
  aktion: false,     // eine Aktion an einer Meldung läuft
  dialogNachher: null,
};

const istSekretariat = () => !!state.anmeldung && state.anmeldung.rolle === "Sekretariat";
const sekretariatOffen = () => !el("sekretariat").hidden;

const mlDatum = (iso) => { const d = ausIso(iso); return `${pad(d.getDate())}.${pad(d.getMonth() + 1)}.${d.getFullYear()}`; };
const mlUhr = (t) => new Date(t).toLocaleTimeString("de-DE", { hour: "2-digit", minute: "2-digit" });
const mlTage = (von, bis) => Math.round((ausIso(bis) - ausIso(von)) / 86400000) + 1;
const mlName = (m) => (m.vorname ? `${m.nachname}, ${m.vorname}` : m.nachname);

// ---------------------------------------------------------------------
//  Sekretariat: Startseite
// ---------------------------------------------------------------------

/** Nach der Anmeldung (app.js, appStarten): Startseite des Sekretariats statt des Plans. */
async function skStarten() {
  skLeeren();
  el("sekretariat").hidden = false;
  el("inhalt").hidden = true;
  el("aktualisieren").hidden = false;
  el("titel").textContent = appName();
  document.title = `Fehlmeldungen – ${appName()}`;
  el("stand").textContent = "";
  el("grundplan").textContent = "";
  window.scrollTo(0, 0);
  await skLaden(true);
}

/** Alles Personenbezogene der Startseite entfernen (Abmelden, andere Seite). */
function skLeeren() {
  ml.ladeNr++;
  ml.suchNr++;
  clearTimeout(ml.suchTimer);
  ml.rechte = null;
  ml.heute = null;
  ml.form = null;
  ml.sendet = false;
  ml.aktion = false;
  el("skSuche").value = "";
  el("skKlasse").replaceChildren(h("option", { value: "" }, "alle Klassen"));
  for (const id of ["skTreffer", "skHeute", "skForm"]) el(id).replaceChildren();
  for (const id of ["skSucheInfo", "skHeuteInfo", "skRegel"]) el(id).textContent = "";
  el("skForm").hidden = true;
  el("skSucheBox").hidden = false;
  el("skAus").hidden = true;
  el("skBereich").hidden = true;
  el("skElternBox").hidden = true;   // KZ
  fehlerIn("skFehler", "");
}

const skAktualisieren = () => skLaden(false);

/** Rechte und „Heute eingetragen“ laden. neu = frisch geöffnet (Formular zurücksetzen, Fokus auf die Suche). */
async function skLaden(neu) {
  const nr = ++ml.ladeNr;
  document.body.classList.add("laedt");
  fehlerIn("skFehler", "");
  try {
    const r = await senden("GET", "api/meldungen/rechte");
    if (nr !== ml.ladeNr) return;
    ml.rechte = r;
    el("skAus").hidden = true;
    el("skBereich").hidden = false;
    skKlassenFuellen();
    skRegelZeigen();
    el("skElternBox").hidden = !r.elternCodes;   // KZ (448): Elterncodes für eine Klasse – nur mit Schalter
    await skHeuteLaden(nr);
    if (neu) setTimeout(() => { try { el("skSuche").focus({ preventScroll: true }); } catch { /* egal */ } }, 0);
  } catch (f) {
    if (nr !== ml.ladeNr) return;
    const t = aktionsFehler(f);
    if (t === null) return;
    if (f instanceof HttpFehler && f.status === 403 && f.text) {
      // Schalter „Sekretariat trägt Fehlmeldungen ein“ aus: nur der Hinweis
      ml.rechte = null;
      ml.form = null;
      el("skBereich").hidden = true;
      el("skAus").textContent = `${f.text} Bitte wende dich an den Admin (Einstellungen → Sekretariat).`;
      el("skAus").hidden = false;
      return;
    }
    fehlerIn("skFehler", t);
  } finally {
    if (nr === ml.ladeNr) document.body.classList.remove("laedt");
  }
}

function skKlassenFuellen() {
  const alt = el("skKlasse").value;
  el("skKlasse").replaceChildren(h("option", { value: "" }, "alle Klassen"),
    ...((ml.rechte && ml.rechte.klassen) || []).map((k) => h("option", { value: k, selected: k === alt }, k)));
}

/** Zeitraum und Entschuldigung laut Einstellungen – kurz über dem Formular. */
function skRegelZeigen() {
  const r = ml.rechte;
  if (!r) { el("skRegel").textContent = ""; return; }
  const zeit = r.frueh === r.spaet ? `nur für heute (${mlDatum(r.heute)})`
    : `vom ${mlDatum(r.frueh)} bis zum ${mlDatum(r.spaet)}`;
  el("skRegel").textContent = `Meldungen ${zeit}. ` + (r.giltAlsEntschuldigung
    ? "Eine Meldung gilt als Entschuldigung (ganze Tage)."
    : "Eine Meldung ist die Benachrichtigung der Schule – entschuldigt wird wie bisher.");
}

// ---- Suche ----

function skSucheStarten(sofort = false) {
  clearTimeout(ml.suchTimer);
  const q = el("skSuche").value.trim();
  if (q.length < 2) {
    ml.suchNr++;
    el("skTreffer").replaceChildren();
    el("skSucheInfo").textContent = q ? "Mindestens 2 Buchstaben." : "";
    return;
  }
  ml.suchTimer = setTimeout(skSuchen, sofort ? 0 : 300);
}

async function skSuchen() {
  const q = el("skSuche").value.trim();
  const k = el("skKlasse").value;
  if (q.length < 2) return;
  const nr = ++ml.suchNr;
  el("skSucheInfo").textContent = "Suche …";
  try {
    const d = await senden("GET", `api/meldungen/suche?q=${encodeURIComponent(q)}` + (k ? `&klasse=${encodeURIComponent(k)}` : ""));
    if (nr !== ml.suchNr) return;
    const liste = d.treffer || [];
    el("skSucheInfo").textContent = liste.length === 0 ? "Niemand gefunden – Schreibweise oder Klasse prüfen."
      : d.mehr ? `Die ersten ${liste.length} Treffer – bitte genauer suchen (z. B. Vor- und Nachname).` : "";
    el("skTreffer").replaceChildren(...liste.map((s) => h("li", null,
      h("button", {
        class: "k-zeile sk-treffer-zeile", type: "button",
        "aria-label": `${s.vorname} ${s.nachname}${s.klasse ? `, ${s.klasse}` : ""} wählen`,
        onclick: () => skWaehlen(s),
      },
      h("span", { class: "k-oben" },
        h("span", { class: "k-name" }, `${s.nachname}, ${s.vorname}`),
        h("span", { class: "k-rechts" }, s.klasse || ""))))));
  } catch (f) {
    if (nr !== ml.suchNr) return;
    const t = aktionsFehler(f);
    if (t === null) return;
    el("skTreffer").replaceChildren();
    el("skSucheInfo").textContent = t;
  }
}

function skWaehlen(s) {
  if (!ml.rechte) return;
  ml.suchNr++;
  el("skSucheBox").hidden = true;
  el("skTreffer").replaceChildren();
  el("skSucheInfo").textContent = "";
  mlFormZeigen(el("skForm"), {
    ort: "sek", schueler: s, rechte: ml.rechte,
    nachher: () => { skZurSuche(true); skHeuteLaden(ml.ladeNr); },
    abbrechen: () => skZurSuche(false),
  });
}

/** Formular schließen, zurück zur Suche (leer = Suchfeld leeren). */
function skZurSuche(leer) {
  ml.form = null;
  el("skForm").replaceChildren();
  el("skForm").hidden = true;
  el("skSucheBox").hidden = false;
  if (leer) {
    el("skSuche").value = "";
    el("skTreffer").replaceChildren();
  } else if (el("skSuche").value.trim().length >= 2) {
    skSucheStarten(true);
  }
  try { el("skSuche").focus({ preventScroll: true }); } catch { /* egal */ }
}

// ---- Heute eingetragen ----

async function skHeuteLaden(nr) {
  try {
    const d = await senden("GET", "api/meldungen/heute");
    if (nr !== ml.ladeNr) return;
    ml.heute = d;
    skHeuteZeigen();
  } catch (f) {
    if (nr !== ml.ladeNr) return;
    const t = aktionsFehler(f);
    if (t !== null) fehlerIn("skFehler", t);
  }
}

function skHeuteZeigen() {
  const liste = (ml.heute && ml.heute.meldungen) || [];
  el("skHeuteInfo").textContent = liste.length ? "" : "Heute noch keine Meldung eingetragen.";
  el("skHeute").replaceChildren(...liste.map((m) => mlZeile(m, { mitUhr: true, nachher: skAktualisieren })));
}

// ---------------------------------------------------------------------
//  Eine Meldung in einer Liste (Sekretariat „Heute“, Reiter „Meldungen“)
// ---------------------------------------------------------------------

/** o: { mitUhr, mitAbgleich, zumSchueler(m), nachher() } */
function mlZeile(m, o) {
  const marke = m.status === "entschuldigt" ? h("span", { class: "marke ml-status ml-s-entschuldigt" }, "entschuldigt")
    : m.status === "neu" && o.mitAbgleich ? h("span", { class: "marke ml-status ml-s-neu" }, "neu") : null;
  const wer = [m.art, m.text].filter(Boolean).join(" · ");
  const unten = [
    h("span", { class: "k-unten ml-zeitraum" }, m.zeitraum),
    h("span", { class: "k-unten" }, wer),
    h("span", { class: "k-unten ml-wer" }, o.mitUhr
      ? `eingetragen ${mlUhr(m.erfasstAm)}` + (m.entschuldigungAutomatisch ? " · als Entschuldigung eingetragen" : "")
      : (m.quelle === "Eltern" ? `über die App (Elternkonto „${m.erfasstVon}“), ${kurzZeit(m.erfasstAm)}`   // P7b-2
        : m.quelle === "Schueler" ? `über die App (selbst), ${kurzZeit(m.erfasstAm)}`
        : `eingetragen von ${m.erfasstVon}, ${kurzZeit(m.erfasstAm)}`) +
        (m.status === "gesehen" && m.kenntnisVon ? ` · gesehen von ${m.kenntnisVon}` : "")),
  ];
  if (o.mitAbgleich && Number.isInteger(m.stunden)) {
    const teile = [`${m.stunden} ${m.stunden === 1 ? "Stunde" : "Stunden"} laut Plan`];
    if (m.fehlt) teile.push(`${m.fehlt} als „fehlt“ erfasst`);
    if (m.anwesend) teile.push(`${m.anwesend} als „anwesend“ erfasst`);
    unten.push(h("span", { class: "k-unten ml-abgleich" + (m.anwesend ? " achtung" : "") }, teile.join(" · ")));
  }
  const kopf = h("span", { class: "k-oben" },
    h("span", { class: "k-name" }, mlName(m), marke ? " " : null, marke),
    h("span", { class: "k-rechts" }, m.klasse || ""));
  const person = o.zumSchueler
    ? h("button", { class: "k-zeile ml-person", type: "button", onclick: () => o.zumSchueler(m) }, kopf, unten)
    : h("div", { class: "k-zeile ml-person nur-lesen" }, kopf, unten);
  const knoepfe = [];
  if (m.darfGesehen)
    knoepfe.push(h("button", { class: "textknopf klein", type: "button", onclick: () => mlAktion("POST", `api/meldungen/${m.id}/gesehen`, o.nachher) },
      "Gesehen"));
  if (m.darfUebernehmen) {
    const zeit = m.vonDatum === m.bisDatum ? mlDatum(m.vonDatum) : `${mlDatum(m.vonDatum)} – ${mlDatum(m.bisDatum)}`;
    knoepfe.push(h("button", {
      class: "textknopf klein", type: "button",
      onclick: (ev) => bestaetigen(ev.currentTarget, `${zeit} entschuldigen? Nochmal tippen`,
        () => mlAktion("POST", `api/meldungen/${m.id}/entschuldigen`, o.nachher)),
    }, "Als Entschuldigung übernehmen…"));
  }
  if (m.darfZuruecknehmen)
    knoepfe.push(h("button", {
      class: "textknopf klein", type: "button",
      onclick: (ev) => bestaetigen(ev.currentTarget, "Wirklich zurücknehmen?", () => mlAktion("DELETE", `api/meldungen/${m.id}`, o.nachher)),
    }, "Zurücknehmen"));
  return h("li", { class: "ml-zeile" + (m.status === "neu" && o.mitAbgleich ? " ml-ist-neu" : "") },
    person, knoepfe.length ? h("div", { class: "knopfreihe klein ml-knoepfe" }, knoepfe) : null);
}

async function mlAktion(methode, url, nachher) {
  if (ml.aktion) return;
  ml.aktion = true;
  try {
    const a = await senden(methode, url);
    toast((a && a.meldung) || "Erledigt.");
  } catch (f) {
    const t = aktionsFehler(f);
    if (t !== null) toast(t);
  } finally {
    ml.aktion = false;
  }
  if (nachher) nachher();
}

// ---------------------------------------------------------------------
//  Formular „Meldung eintragen“ (Sekretariat und Dialog der Leitung)
// ---------------------------------------------------------------------

/**
 * Baut das Formular in ziel. o: { ort: "sek" | "dialog", schueler: { id, vorname, nachname, klasse } (fest) bzw.
 * auswahl: [ … ] (Klasse der Leitung), rechte, nachher(antwort), abbrechen() }.
 */
function mlFormZeigen(ziel, o) {
  const r = o.rechte;
  const p = o.ort === "sek" ? "mlS" : "mlD";
  const heute = r.heute;
  const minV = r.frueh || null;
  const maxV = r.spaet || null;
  const stunden = (erst) => [h("option", { value: "" }, erst),
    ...Array.from({ length: r.maxStunde || 10 }, (_, i) => h("option", { value: String(i + 1) }, `${i + 1}. Stunde`))];
  const f = {};
  const teile = [];

  if (o.schueler) {
    const s = o.schueler;
    teile.push(h("div", { class: "ml-fuer" },
      h("p", { class: "ml-fuer-name" }, h("strong", null, `${s.vorname} ${s.nachname}`), s.klasse ? ` (${s.klasse})` : ""),
      o.ort === "sek" ? h("button", { class: "textknopf klein", type: "button", onclick: () => o.abbrechen() }, "Andere Person") : null,
      // P7b-1 (358): Codes für Eltern durch das Sekretariat – nur mit dem Schalter des Admins
      o.ort === "sek" && r.elternCodes ? h("button", { class: "textknopf klein", type: "button", "aria-haspopup": "dialog",
        onclick: () => etZugangOeffnen(s.id, { sekretariat: true }) }, "Code für Eltern …") : null));
  } else {
    f.schueler = h("select", { id: p + "Schueler", class: "eingabe" }, h("option", { value: "" }, "Bitte wählen"),
      ...(o.auswahl || []).map((s) => h("option", { value: String(s.id) }, `${s.nachname}, ${s.vorname}`)));
    teile.push(h("label", { class: "feld", for: p + "Schueler" }, "Schülerin oder Schüler"), f.schueler);
  }

  f.von = h("input", { id: p + "Von", class: "eingabe", type: "date", value: heute, min: minV, max: maxV });
  f.bis = h("input", { id: p + "Bis", class: "eingabe", type: "date", value: heute, min: minV, max: maxV });
  teile.push(h("div", { class: "fe-daten" },
    h("div", null, h("label", { class: "feld", for: p + "Von" }, "Fehlt ab"), f.von),
    h("div", null, h("label", { class: "feld", for: p + "Bis" }, "bis einschließlich"), f.bis)));

  f.abStunde = h("select", { id: p + "Ab", class: "eingabe" }, stunden("ganzer Tag"));
  f.bisStunde = h("select", { id: p + "BisStd", class: "eingabe" }, stunden("Tagesende"));
  f.stundenBox = h("details", { class: "ml-stunden" },
    h("summary", null, "Nur einzelne Stunden (z. B. nach Hause geschickt)"),
    h("div", { class: "fe-daten" },
      h("div", null, h("label", { class: "feld", for: p + "Ab" }, "am ersten Tag ab"), f.abStunde),
      h("div", null, h("label", { class: "feld", for: p + "BisStd" }, "am letzten Tag bis"), f.bisStunde)));
  teile.push(f.stundenBox);

  f.vonWem = h("select", { id: p + "VonWem", class: "eingabe" }, ML_VON.map(([w, t]) => h("option", { value: w }, t)));
  f.weg = h("select", { id: p + "Weg", class: "eingabe" }, ML_WEG.map(([w, t]) => h("option", { value: w }, t)));
  f.wegBox = h("div", null, h("label", { class: "feld", for: p + "Weg" }, "Wie"), f.weg);
  f.vonWemBox = h("div", null, h("label", { class: "feld", for: p + "VonWem" }, "Gemeldet von"), f.vonWem);
  teile.push(h("div", { class: "fe-daten" }, f.vonWemBox, f.wegBox));
  f.vonWem.addEventListener("change", () => {
    const schule = f.vonWem.value === "Schule";
    f.wegBox.hidden = schule;
    f.vonWemBox.classList.toggle("ganz", schule);   // „Schule (nach Hause geschickt)“ in voller Breite
    // „Wie“ bleibt unverändert (gesendet wird bei „Schule“ immer „persönlich“) – wer zurückwechselt, sieht die alte Wahl.
    if (schule) f.stundenBox.open = true;
  });

  if (o.ort === "dialog")
    teile.push(h("p", { class: "kleingedruckt ohne-einzug" }, "Die Meldung erscheint im Stundenblatt als „abgemeldet“ – " +
      "entschuldigt ist damit noch nichts. Höchstens " + r.maxTage + " Tage."));
  f.fehler = h("p", { class: "fehler klein", role: "alert", hidden: true });
  f.knopf = h("button", { class: "hauptknopf", type: "button", onclick: () => mlSenden() }, "Eintragen");
  teile.push(f.fehler, h("div", { class: "knopfreihe" }, f.knopf,
    h("button", { class: "textknopf", type: "button", onclick: () => o.abbrechen() }, "Abbrechen")));

  ml.form = { ort: o.ort, o, f };
  ml.sendet = false;
  ziel.replaceChildren(...teile);
  // Ein alter Hinweis verschwindet, sobald etwas geändert wird.
  for (const e of [f.schueler, f.von, f.bis, f.abStunde, f.bisStunde, f.vonWem, f.weg])
    if (e) e.addEventListener("change", () => { if (!ml.sendet) fehlerIn2(f.fehler, ""); });
  ziel.hidden = false;
  setTimeout(() => { try { (f.schueler || f.von).focus({ preventScroll: o.ort === "sek" }); } catch { /* egal */ } }, 0);
}

/** Eingaben prüfen (wie der Server) – Text des ersten Fehlers oder "". */
function mlPruefen(e, r) {
  if (!e.schuelerId) return "Bitte die Schülerin bzw. den Schüler wählen.";
  if (!istIso(e.vonDatum)) return "Bitte angeben, ab wann.";
  if (!istIso(e.bisDatum)) return "Bitte angeben, bis wann.";
  if (e.bisDatum < e.vonDatum) return "„Bis“ liegt vor „ab“.";
  if (e.vonDatum === e.bisDatum && e.vonStunde && e.bisStunde && e.bisStunde < e.vonStunde)
    return "Die letzte Stunde liegt vor der ersten.";
  if (mlTage(e.vonDatum, e.bisDatum) > r.maxTage)
    return `Eine Meldung ist höchstens ${r.maxTage} Tage lang – bei längerer Krankheit später eine neue eintragen.`;
  if (r.frueh && e.vonDatum < r.frueh) return `Frühestens ab dem ${mlDatum(r.frueh)}.`;
  if (r.spaet && e.bisDatum > r.spaet) return `Höchstens bis zum ${mlDatum(r.spaet)}.`;
  return "";
}

async function mlSenden() {
  const form = ml.form;
  if (!form || ml.sendet) return;
  const f = form.f;
  const o = form.o;
  const e = {
    schuelerId: o.schueler ? o.schueler.id : Number(f.schueler.value) || 0,
    vonDatum: f.von.value,
    vonStunde: f.abStunde.value ? Number(f.abStunde.value) : null,
    bisDatum: f.bis.value,
    bisStunde: f.bisStunde.value ? Number(f.bisStunde.value) : null,
    gemeldetVon: f.vonWem.value,
    weg: f.vonWem.value === "Schule" ? "Persoenlich" : f.weg.value,
  };
  const fehler = mlPruefen(e, o.rechte);
  if (fehler) { fehlerIn2(f.fehler, fehler); return; }
  fehlerIn2(f.fehler, "");
  ml.sendet = true;
  f.knopf.disabled = true;
  f.knopf.textContent = "Eintragen …";
  try {
    const a = await senden("POST", "api/meldungen", e);
    if (ml.form !== form) return;
    ml.sendet = false;
    toast(a.meldung || "Eingetragen.");
    if (o.nachher) o.nachher(a);
  } catch (x) {
    ml.sendet = false;
    if (ml.form !== form) return;
    f.knopf.disabled = false;
    f.knopf.textContent = "Eintragen";
    const t = aktionsFehler(x);
    if (t !== null) fehlerIn2(f.fehler, t);
  }
}

/** Fehlertext in ein Element (fehlerIn arbeitet mit Ids). */
function fehlerIn2(p, text) {
  p.textContent = text || "";
  p.hidden = !text;
}

// ---------------------------------------------------------------------
//  Leitung: Reiter „Meldungen“ (Klassenbuch) und Dialog „Meldung eintragen…“
// ---------------------------------------------------------------------

/** Antwort api/meldungen/klasse/{k} zeigen (fehlzeiten.js, fzLaden). */
function mlReiterZeigen(d) {
  fz.daten = d;
  const n = d.meldungen.length;
  el("fzMlWann").textContent = `${mlDatum(d.von)} – ${mlDatum(d.bis)}`;   // auch Meldungen im Voraus
  el("fzMlTitel").textContent = `Meldungen · ${d.titel}`;
  el("fzMlInfo").textContent = n === 0 ? "Keine Meldungen in diesem Zeitraum."
    : `${n} ${n === 1 ? "Meldung" : "Meldungen"}` + (d.neu ? ` · ${d.neu} neu` : "") + " – neue oben.";
  el("fzMlNeu").hidden = !(fz.meldRechte && fz.meldRechte.eintragen) || !(d.schueler && d.schueler.length);
  el("fzMlListe").replaceChildren(...d.meldungen.map((m) => mlZeile(m, {
    mitAbgleich: true,
    zumSchueler: (x) => { fz.stapel.push({ art: "schueler", id: x.schuelerId }); fzZeigen(); },
    nachher: () => { fzLaden(); fzMeldRechteLaden(); },
  })));
}

/** Dialog „Meldung eintragen…“: aus dem Reiter (Auswahl der Klasse) bzw. aus dem Schülerdetail (fester Schüler). */
function mlDialogOeffnen(o) {
  if (!fz.meldRechte) return;
  ml.dialogNachher = o.nachher || null;
  el("mlDialogTitel").textContent = "Meldung eintragen";
  mlFormZeigen(el("mlDialogForm"), {
    ort: "dialog", schueler: o.schueler || null, auswahl: o.auswahl || null, rechte: fz.meldRechte,
    nachher: () => { mlDialogZu(); if (ml.dialogNachher) ml.dialogNachher(); },
    abbrechen: () => mlDialogZu(),
  });
  dialogAuf(el("mlDialog"));
}

function mlDialogZu() {
  if (ml.form && ml.form.ort === "dialog") ml.form = null;
  el("mlDialogForm").replaceChildren();
  dialogZu(el("mlDialog"));
}

// ---------------------------------------------------------------------
//  Start
// ---------------------------------------------------------------------

function meldungenInit() {
  el("skSuche").addEventListener("input", () => skSucheStarten());
  el("skElternSammel").addEventListener("click", () => ecOeffnen());   // KZ (448), Dialog in eltern.js
  el("skSuche").addEventListener("keydown", (e) => {
    if (e.key === "Enter") { e.preventDefault(); skSucheStarten(true); }
    else if (e.key === "ArrowDown") {
      const erster = el("skTreffer").querySelector("button");
      if (erster) { e.preventDefault(); erster.focus(); }
    }
  });
  el("skKlasse").addEventListener("change", () => skSucheStarten(true));
  el("fzMlNeu").addEventListener("click", () => {
    const d = fz.daten;
    if (!d || !d.schueler) return;
    mlDialogOeffnen({ auswahl: d.schueler, nachher: () => { fzLaden(); fzMeldRechteLaden(); } });
  });
  el("mlDialog").addEventListener("close", () => { if (ml.form && ml.form.ort === "dialog") ml.form = null; });
  hintergrundSchliesst(el("mlDialog"), mlDialogZu);
}
