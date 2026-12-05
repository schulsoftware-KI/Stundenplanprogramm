"use strict";
// =====================================================================
//  Stundenplan-PWA – Seite „Betrieb“ (EB-1a; Entscheidungen 367, 368, 372, vereinfacht mit 389–396)
//
//  Kontomenü „Betrieb“ (nur Admin), zwei Karten aus GET api/betrieb/status:
//  - „Status“: Version und Zweig, Betriebsart, letzte Sicherung, letzter Rücksicherungstest, Zertifikat, freier Speicher,
//    Startprüfung – je eine Zeile mit Ampel (grün in Ordnung, gelb prüfen, rot Fehler, grau nur Hinweis). Nur lesen.
//  - „Umstellung auf Echtbetrieb“: Checkliste mit 7 Punkten. Punkt 1 „Probedaten entfernt“ ist Pflicht (Knopf
//    „Probedaten entfernen…“ → btPdDialog: Zahlen der API, Passwort). Die Punkte 4, 5 und 7 bestätigt der Admin
//    (btPkDialog: Häkchen, Freitext, beim SchILD-Schlüssel die Kennung; alles leer = zurücknehmen). Unten „Echte Daten
//    freigeben…“ (btFgDialog): sind Punkte offen, mit dem Häkchen „verantworte ich“ – die offenen Punkte stehen dann im
//    Protokoll der Einstellungen. Erst danach nimmt die App echte SchILD-Daten an.
//  Band für Admins (betriebBand, unter dem Kopf): im Echtbetrieb „echte Daten noch nicht freigegeben (n Punkte offen)“, nach der
//  Freigabe nur „Sicherung fehlt“ – aus api/auth/me („betrieb“), nach der Anmeldung, beim Laden der Seite und nach jeder Aktion.
//
//  Wird nach archiv.js und VOR hilfe.js/app.js geladen und nutzt deren Hilfen (h, el, state, senden, aktionsFehler, appName,
//  dialogAuf, dialogZu, fehlerIn, hintergrundSchliesst, …) erst zur Laufzeit. Einstieg betriebInit() aus start() in app.js.
//  jahresablaufZu() schließt auch diese Seite (alle Bereiche schließen beim Öffnen den Jahresablauf über die Einstellungen).
//  Alle Namen mit Präfix „bt…“ bzw. „betrieb…“.
// =====================================================================

const bt = {
  ladeNr: 0,
  daten: null,            // Antwort von GET api/betrieb/status
  bandNr: 0,
};

// Probedaten entfernen
const btPd = { nr: 0, r: null, laeuft: false };
// Punkt bestätigen
const btPk = { punkt: null, laeuft: false };
// Freigabe
const btFg = { laeuft: false, offen: [] };

const BT_PUNKT_AMPEL = { gruen: "erledigt", gelb: "offen", rot: "Fehler", grau: "Hinweis" };
const BT_STATUS_AMPEL = { gruen: "in Ordnung", gelb: "prüfen", rot: "Fehler", grau: "Hinweis" };

const btDarf = () => !!state.anmeldung && state.anmeldung.rolle === "Admin";
const betriebOffen = () => !el("betrieb").hidden;

function betriebMenueAnpassen() {
  el("btKnopf").hidden = !btDarf();
}

/** Alles aus der Ansicht entfernen (Verlassen, Abmelden). */
function betriebLeeren() {
  bt.ladeNr++;
  bt.daten = null;
  if (el("btPdDialog").open) btPdZu();
  if (el("btPkDialog").open) btPkZu();
  if (el("btFgDialog").open) btFgZu();
  btMeldungZu();
  el("btKarten").replaceChildren();
  el("btInfo").textContent = "";
}

/** Seite schließen, wenn sie offen ist (es gibt nichts zu speichern). */
function betriebZu() {
  if (!betriebOffen()) return;
  betriebLeeren();
  el("betrieb").hidden = true;
  btBandKnopfAnpassen();
}

function betriebOeffnen() {
  if (!btDarf()) return;
  kontoSchliessen();
  if (!einstellungenSchliessen()) return;   // schließt auch Jahresablauf und diese Seite
  if (verwaltungOffen()) {
    if (!startpasswoerterVerwerfen()) return;
    verwaltungLeeren();
    el("verwaltung").hidden = true;
  }
  if (!klassenbuchSchliessen()) return;
  fehlzeitenSchliessen();
  hausaufgabenSchliessen();
  ladenAbbrechen();
  el("inhalt").hidden = true;
  el("betrieb").hidden = false;
  btBandKnopfAnpassen();
  el("aktualisieren").hidden = false;
  el("titel").textContent = "Betrieb";
  document.title = `Betrieb – ${appName()}`;
  el("stand").textContent = "";
  el("grundplan").textContent = "";
  window.scrollTo(0, 0);
  btLaden();
}

/** „Zum Plan“. */
function betriebVerlassen() {
  betriebZu();
  el("inhalt").hidden = false;
  render();
  if (state.plan) ladeWoche({ still: true });
  else ladeWoche();
}

// ---------------------------------------------------------------------
//  Laden und Darstellen
// ---------------------------------------------------------------------

async function btLaden() {
  const nr = ++bt.ladeNr;
  el("btInfo").textContent = "Lade …";
  try {
    const d = await senden("GET", "api/betrieb/status");
    if (nr !== bt.ladeNr) return;
    el("btInfo").textContent = "";
    btRender(d);
    btBandLaden();
  } catch (f) {
    if (nr !== bt.ladeNr) return;
    const t = aktionsFehler(f);
    if (t !== null) el("btInfo").textContent = t;
  }
}

function btRender(d) {
  bt.daten = d;
  // LT-B2: im lokalen Test keine Server-Befehle und keine Freigabe nennen
  const ein = el("btEinleitung");
  if (ein) ein.textContent = state.lokalerTest
    ? "Wie es dem Testserver geht. Im lokalen Test gibt es keine Umstellung auf echte Daten; die Checkliste zeigt, was auf " +
      "einem Server der Schule vor echten Daten zu tun ist."
    : "Wie es dem Server geht und was vor echten Daten zu tun ist. Umgeschaltet wird auf dem Server; hier entfernst du die " +
      "Probedaten, hakst die Checkliste ab und gibst die echten Daten frei.";
  el("btKarten").replaceChildren(btStatusKarte(d.status || {}), btUmstellungKarte(d.umstellung || {}));
}

/** Ampel als Punkt und Wort – nie nur über die Farbe (Klassen wie im Jahresablauf). */
function btAmpel(ampel, woerter, text) {
  const a = woerter[ampel] ? ampel : "grau";
  return h("span", { class: `ja-ampel a-${a}` }, h("span", { class: "ja-punktfarbe", "aria-hidden": "true" }),
    text || woerter[a]);
}

function btStatusKarte(s) {
  const zeilen = s.zeilen || [];
  const gesamt = zeilen.some((z) => z.ampel === "rot") ? "rot" : zeilen.some((z) => z.ampel === "gelb") ? "gelb" : "gruen";
  return h("section", { class: `karte ja-karte a-${gesamt}`, "aria-labelledby": "btT_status" },
    h("div", { class: "ja-kartenkopf" },
      h("h2", { class: "karte-titel", id: "btT_status" }, "Status"),
      btAmpel(gesamt, BT_STATUS_AMPEL, gesamt === "gruen" ? "alles in Ordnung" : null)),
    h("p", { class: "ja-text" }, state.lokalerTest
      ? `Betriebsart: ${s.betrieb || "?"} (lokaler Test). Sicherung und Zertifikat gibt es nur auf einem Server der Schule.`   // LT-B2
      : `Betriebsart: ${s.betrieb || "?"}. Die Angaben kommen vom Server (Vermerke der Sicherung, ` +
        "Zertifikat, Speicher) – mehr dort mit „vertretung status“."),
    h("ul", { class: "ja-punkte bt-status" }, zeilen.map((z) => h("li", { class: `ja-punkt a-${BT_STATUS_AMPEL[z.ampel] ? z.ampel : "grau"}` },
      h("div", { class: "ja-punkt-kopf" }, h("strong", { class: "ja-punkt-titel" }, z.titel), btAmpel(z.ampel, BT_STATUS_AMPEL)),
      h("p", { class: "ja-punkt-text" }, z.text)))));
}

function btUmstellungKarte(u) {
  const punkte = u.punkte || [];
  const fg = u.freigabe || {};
  const echt = u.betrieb === "Echtbetrieb";
  const ampel = !echt ? "grau" : fg.freigegeben ? (u.offen > 0 ? "gelb" : "gruen") : "gelb";
  const marke = !echt ? btAmpel("grau", BT_PUNKT_AMPEL, u.betrieb)
    : fg.freigegeben ? btAmpel(ampel, BT_PUNKT_AMPEL, "freigegeben")
      : btAmpel("gelb", BT_PUNKT_AMPEL, `${u.offen} ${u.offen === 1 ? "Punkt" : "Punkte"} offen`);
  const unten = [];
  if (fg.freigegeben) {
    unten.push(h("p", { class: "bt-freigabe" }, h("strong", null, "Echte Daten freigegeben "), fg.bestaetigt || ""));
    if (fg.offenBeiFreigabe && fg.offenBeiFreigabe.length)
      unten.push(h("p", { class: "ja-punkt-text" }, "Offen bei der Freigabe (in Verantwortung der Schule): " +
        fg.offenBeiFreigabe.join("; ")));
  } else if (echt) {
    unten.push(h("div", { class: "ja-aktionen bt-freigeben" },
      h("button", {
        type: "button", class: "hauptknopf ja-aktion", "aria-haspopup": "dialog", disabled: !fg.moeglich,
        onclick: () => btFgOeffnen(),
      }, "Echte Daten freigeben…"),
      fg.moeglich ? null : h("p", { class: "ja-punkt-text" }, fg.grund || "")));
  }
  return h("section", { class: `karte ja-karte a-${ampel}`, "aria-labelledby": "btT_umstellung" },
    h("div", { class: "ja-kartenkopf" },
      h("h2", { class: "karte-titel", id: "btT_umstellung" }, "Umstellung auf Echtbetrieb"),
      marke),
    h("p", { class: "ja-text" }, u.text || ""),
    punkte.length ? h("ol", { class: "ja-punkte" }, punkte.map(btPunkt)) : null,
    unten);
}

function btPunkt(p) {
  const liste = p.liste && p.liste.length ? h("ul", { class: "ja-liste" }, p.liste.map((x) => h("li", null, x))) : null;
  const knoepfe = [];
  if (p.id === "probedaten" && p.knopfMoeglich)
    knoepfe.push(h("button", {
      type: "button", class: "hauptknopf klein ja-aktion gefahr", "aria-haspopup": "dialog", onclick: () => btPdOeffnen(),
    }, "Probedaten entfernen…"));
  if (p.art === "bestaetigung" && p.bestaetigung)
    knoepfe.push(h("button", {
      type: "button", class: "hauptknopf klein ja-aktion", "aria-haspopup": "dialog", onclick: () => btPkOeffnen(p),
    }, p.bestaetigung.bestaetigt ? "Ändern…" : "Bestätigen…"));
  const ziele = p.ziel === "einstellungen"
    ? h("div", { class: "ja-ziele" }, h("button", {
      type: "button", class: "textknopf klein ja-ziel", onclick: () => einstellungenOeffnen(),
    }, "Zu den Einstellungen →"))
    : null;
  return h("li", { class: `ja-punkt a-${BT_PUNKT_AMPEL[p.ampel] ? p.ampel : "grau"}` },
    h("div", { class: "ja-punkt-kopf" },
      h("strong", { class: "ja-punkt-titel" }, `${p.nr}. ${p.titel}` + (p.pflicht ? " (Pflicht)" : "")),
      btAmpel(p.ampel, BT_PUNKT_AMPEL)),
    h("p", { class: "ja-punkt-text" }, p.text),
    liste,
    btHakenAnzeige(p),
    ziele,
    knoepfe.length ? h("div", { class: "ja-aktionen" }, knoepfe) : null);
}

/** Bei bestätigten Punkten: welche Häkchen gesetzt sind, Kennung und Text (nur lesen). */
function btHakenAnzeige(p) {
  const b = p.bestaetigung;
  if (!b || !b.bestaetigt) return null;
  const zeilen = (b.haken || []).map((x) => h("li", { class: x.an ? "bt-an" : "bt-aus" }, (x.an ? "✓ " : "– ") + x.text));
  if (b.kennung) zeilen.push(h("li", { class: "bt-an" }, `Kennung ${b.kennung}`));
  if (b.text) zeilen.push(h("li", { class: "bt-text" }, b.text));
  return zeilen.length ? h("ul", { class: "ja-liste bt-haken-liste" }, zeilen) : null;
}

// ---------------------------------------------------------------------
//  Meldungskasten oben (wie im Jahresablauf)
// ---------------------------------------------------------------------

function btMeldung(text, art = "ok") {
  const box = el("btMeldung");
  el("btMeldungText").textContent = text || "";
  box.className = `ja-meldung ${art === "hinweis" ? "a-gelb" : "a-gruen"}`;
  box.hidden = !text;
  if (text && betriebOffen()) {
    try { box.scrollIntoView({ block: "nearest", behavior: "smooth" }); } catch { /* egal */ }
  }
}

function btMeldungZu() {
  el("btMeldung").hidden = true;
  el("btMeldungText").textContent = "";
}

/** Nach einer erfolgreichen Aktion: Meldung oben und neue Übersicht (auch wenn der Dialog inzwischen zu ist). */
function btNachAktion(r, ersatz) {
  btBandLaden();
  if (!betriebOffen()) return;
  btMeldung((r && r.meldung) || ersatz || "Erledigt.");
  try {
    if (r && r.stand) btRender(r.stand);
    else btLaden();
  } catch (f) {
    console.error(f);
    btLaden();
  }
}

// ---------------------------------------------------------------------
//  Band für Admins (Echtbetrieb: nicht freigegeben bzw. Sicherung fehlt)
// ---------------------------------------------------------------------

/** Nach der Anmeldung (appStarten) bzw. nach einer Aktion: Stand aus api/auth/me – still. */
async function btBandLaden() {
  const nr = ++bt.bandNr;
  if (!btDarf()) { btBandZeigen(null); return; }
  try {
    const { daten } = await holen("api/auth/me", { merken: false });
    if (nr !== bt.bandNr || !btDarf()) return;
    btBandZeigen(daten && daten.betrieb ? daten.betrieb : null);
  } catch { /* still – das Band bleibt, wie es ist */ }
}

function btBandZeigen(b) {
  let text = "";
  if (b && b.umstellungOffen)
    text = `Echtbetrieb – echte Daten noch nicht freigegeben (${b.offen} ${b.offen === 1 ? "Punkt" : "Punkte"} der Checkliste offen).`;
  else if (b && b.sicherungFehlt === true)
    text = "Echtbetrieb – die letzte Sicherung fehlt bzw. ist älter als 26 Stunden. Bitte prüfen.";
  el("betriebBandText").textContent = text;
  el("betriebBand").hidden = !text;
  btBandKnopfAnpassen();
}

/** „Betrieb öffnen“ im Band nur außerhalb der Seite „Betrieb“. */
function btBandKnopfAnpassen() {
  el("betriebBandKnopf").hidden = betriebOffen();
}

function btBandAusblenden() {
  bt.bandNr++;
  el("betriebBand").hidden = true;
  el("betriebBandText").textContent = "";
}

// ---------------------------------------------------------------------
//  Probedaten entfernen (btPdDialog)
// ---------------------------------------------------------------------

async function btPdOeffnen() {
  if (!btDarf() || btPd.laeuft) return;
  btMeldungZu();
  const nr = ++btPd.nr;
  el("btInfo").textContent = "Zähle, was entfernt würde …";
  try {
    const d = await senden("POST", "api/betrieb/probedaten/zaehlen");
    if (nr !== btPd.nr) return;
    el("btInfo").textContent = "";
    if (!d.moeglich) { btMeldung(d.grund || "„Probedaten entfernen“ geht jetzt nicht.", "hinweis"); return; }
    btPdZeigen(d);
    el("btPdPasswort").value = "";
    btPdPruefen();
    dialogAuf(el("btPdDialog"));
    setTimeout(() => { try { el("btPdPasswort").focus(); } catch { /* egal */ } }, 0);
  } catch (f) {
    if (nr !== btPd.nr) return;
    el("btInfo").textContent = "";
    const t = aktionsFehler(f);
    if (t !== null) btMeldung(t, "hinweis");
  }
}

/** Zahlen r (BtProbedatenDto) im Dialog zeigen – auch nach „andere Zahlen“ (r.neu). */
function btPdZeigen(r) {
  btPd.r = r;
  el("btPdNeu").textContent = r.neu ? "Inzwischen sind es andere Zahlen – bitte noch einmal prüfen." : "";
  el("btPdNeu").hidden = !r.neu;
  const bereiche = r.bereiche || [];
  el("btPdZahlen").replaceChildren(...(bereiche.length
    ? bereiche.map((b) => h("li", null, `${b.titel}: ${b.anzahl}`))
    : [h("li", null, "Nichts – die Datenbank enthält nur Admin-Konten und Einstellungen. Entfernen setzt nur den Vermerk.")]));
  el("btPdGesamt").textContent = `Zusammen ${r.gesamt} ${r.gesamt === 1 ? "Datensatz" : "Datensätze"}.`;
  el("btPdBleibt").replaceChildren(...(r.bleibt || []).map((t) => h("li", null, t)));
  el("btPdStand").textContent = "";
  fehlerIn("btPdFehler", "");
}

function btPdPruefen() {
  el("btPdOk").disabled = btPd.laeuft || !btPd.r || el("btPdPasswort").value.length === 0;
  el("btPdAbbrechen").disabled = btPd.laeuft;
}

function btPdZu() {
  btPd.nr++;
  el("btPdPasswort").value = "";
  dialogZu(el("btPdDialog"));
}

async function btPdEntfernen() {
  const r = btPd.r;
  const pw = el("btPdPasswort").value;
  if (!r || !pw || btPd.laeuft) return;
  btPd.laeuft = true;
  btPdPruefen();
  fehlerIn("btPdFehler", "");
  el("btPdNeu").hidden = true;
  el("btPdStand").textContent = "Wird entfernt … bitte warten.";
  const nr = btPd.nr;
  let d;
  try {
    d = await senden("POST", "api/betrieb/probedaten/entfernen", { passwort: pw, pruefsumme: r.pruefsumme }, 300000);
  } catch (f) {
    btPd.laeuft = false;
    el("btPdPasswort").value = "";
    const offen = nr === btPd.nr && el("btPdDialog").open;
    const status = f instanceof HttpFehler ? f.status : 0;
    if (status === 409 && f.daten && f.daten.pruefsumme) {
      if (offen) { btPdZeigen(f.daten); btPdPruefen(); el("btPdPasswort").focus(); }
      return;
    }
    if (offen && (status === 400 || status === 409 || status === 429 || status === 500)) {
      el("btPdStand").textContent = "";
      const t = aktionsFehler(f);
      if (t !== null) fehlerIn("btPdFehler", t);
      btPdPruefen();
      try { el("btPdPasswort").focus(); } catch { /* egal */ }
      return;
    }
    if (offen) btPdZu();
    const t = aktionsFehler(f);
    if (t !== null && betriebOffen()) btMeldung(`${t} Ob entfernt wurde, zeigt Punkt 1 (wird neu geladen).`, "hinweis");
    if (betriebOffen()) btLaden();
    return;
  }
  btPd.laeuft = false;
  el("btPdPasswort").value = "";
  if (el("btPdDialog").open) btPdZu();
  btNachAktion(d, "Probedaten entfernt.");
}

// ---------------------------------------------------------------------
//  Punkt bestätigen (btPkDialog)
// ---------------------------------------------------------------------

function btPkOeffnen(p) {
  if (!btDarf() || btPk.laeuft || !p.bestaetigung) return;
  btMeldungZu();
  btPk.punkt = p;
  const b = p.bestaetigung;
  el("btPkTitel").textContent = `${p.nr}. ${p.titel}`;
  el("btPkHaken").replaceChildren(...(b.haken || []).map((x) => h("label", { class: "schalter gross bt-haken" },
    h("input", { type: "checkbox", "data-haken": x.id, checked: x.an }),
    h("span", null, x.text))));
  el("btPkKennungBox").hidden = !b.mitKennung;
  el("btPkKennung").value = b.kennung || "";
  el("btPkTextBox").hidden = !b.textTitel;
  el("btPkTextTitel").textContent = (b.textTitel || "") + (b.textPflicht ? "" : " (freiwillig)");
  el("btPkText").value = b.text || "";
  fehlerIn("btPkFehler", "");
  btPkPruefen();
  dialogAuf(el("btPkDialog"));
}

function btPkPruefen() {
  el("btPkOk").disabled = btPk.laeuft;
  el("btPkAbbrechen").disabled = btPk.laeuft;
}

function btPkZu() {
  btPk.punkt = null;
  dialogZu(el("btPkDialog"));
}

async function btPkSpeichern() {
  const p = btPk.punkt;
  if (!p || btPk.laeuft) return;
  const haken = [...el("btPkHaken").querySelectorAll("input[type=checkbox]")]
    .filter((c) => c.checked).map((c) => c.getAttribute("data-haken"));
  const body = {
    punkt: p.id,
    haken,
    text: el("btPkTextBox").hidden ? null : el("btPkText").value,
    kennung: el("btPkKennungBox").hidden ? null : el("btPkKennung").value,
  };
  btPk.laeuft = true;
  btPkPruefen();
  fehlerIn("btPkFehler", "");
  let d;
  try {
    d = await senden("POST", "api/betrieb/umstellung/punkt", body);
  } catch (f) {
    btPk.laeuft = false;
    btPkPruefen();
    const t = aktionsFehler(f);
    if (t !== null) fehlerIn("btPkFehler", t);
    return;
  }
  btPk.laeuft = false;
  if (el("btPkDialog").open) btPkZu();
  btNachAktion(d, "Gespeichert.");
}

// ---------------------------------------------------------------------
//  Echte Daten freigeben (btFgDialog)
// ---------------------------------------------------------------------

function btFgOeffnen() {
  const u = bt.daten && bt.daten.umstellung;
  if (!btDarf() || btFg.laeuft || !u) return;
  btMeldungZu();
  btFgZeigen((u.punkte || []).filter((p) => p.ampel !== "gruen").map((p) => p.titel));
  el("btFgPasswort").value = "";
  el("btFgVerantwortung").checked = false;
  btFgPruefen();
  dialogAuf(el("btFgDialog"));
  setTimeout(() => { try { el(btFg.offen.length ? "btFgVerantwortung" : "btFgPasswort").focus(); } catch { /* egal */ } }, 0);
}

function btFgZeigen(offen) {
  btFg.offen = offen || [];
  el("btFgOffenBox").hidden = btFg.offen.length === 0;
  el("btFgAlles").hidden = btFg.offen.length > 0;
  el("btFgOffenTitel").textContent = `Noch offen (${btFg.offen.length})`;
  el("btFgOffen").replaceChildren(...btFg.offen.map((t) => h("li", null, t)));
  el("btFgStand").textContent = "";
  fehlerIn("btFgFehler", "");
}

function btFgPruefen() {
  const ok = el("btFgPasswort").value.length > 0 && (btFg.offen.length === 0 || el("btFgVerantwortung").checked);
  el("btFgOk").disabled = btFg.laeuft || !ok;
  el("btFgAbbrechen").disabled = btFg.laeuft;
}

function btFgZu() {
  el("btFgPasswort").value = "";
  dialogZu(el("btFgDialog"));
}

async function btFgFreigeben() {
  const pw = el("btFgPasswort").value;
  if (!pw || btFg.laeuft) return;
  btFg.laeuft = true;
  btFgPruefen();
  fehlerIn("btFgFehler", "");
  el("btFgStand").textContent = "Wird freigegeben …";
  let d;
  try {
    d = await senden("POST", "api/betrieb/umstellung/freigeben",
      { passwort: pw, verantwortung: el("btFgVerantwortung").checked });
  } catch (f) {
    btFg.laeuft = false;
    el("btFgPasswort").value = "";
    el("btFgStand").textContent = "";
    // Inzwischen andere offene Punkte: neu zeigen, das Häkchen muss neu gesetzt werden.
    if (f instanceof HttpFehler && f.status === 409 && f.daten && f.daten.verantwortungNoetig) {
      btFgZeigen(f.daten.offen || []);
      el("btFgVerantwortung").checked = false;
    }
    const t = aktionsFehler(f);
    if (t !== null) fehlerIn("btFgFehler", t);
    btFgPruefen();
    return;
  }
  btFg.laeuft = false;
  el("btFgPasswort").value = "";
  if (el("btFgDialog").open) btFgZu();
  btNachAktion(d, "Die echten Daten sind freigegeben.");
}

// ---------------------------------------------------------------------
//  Start
// ---------------------------------------------------------------------

function betriebInit() {
  el("btKnopf").addEventListener("click", betriebOeffnen);
  el("btZurueck").addEventListener("click", betriebVerlassen);
  el("btMeldungZu").addEventListener("click", btMeldungZu);
  el("betriebBandKnopf").addEventListener("click", betriebOeffnen);

  el("btPdPasswort").addEventListener("input", btPdPruefen);
  el("btPdOk").addEventListener("click", btPdEntfernen);
  el("btPdAbbrechen").addEventListener("click", () => { if (!btPd.laeuft) btPdZu(); });
  el("btPdDialog").addEventListener("cancel", (e) => { if (btPd.laeuft) e.preventDefault(); });
  el("btPdDialog").addEventListener("close", () => { btPd.nr++; btPd.r = null; el("btPdPasswort").value = ""; });
  hintergrundSchliesst(el("btPdDialog"), () => { if (!btPd.laeuft) btPdZu(); });

  el("btPkOk").addEventListener("click", btPkSpeichern);
  el("btPkAbbrechen").addEventListener("click", () => { if (!btPk.laeuft) btPkZu(); });
  el("btPkDialog").addEventListener("cancel", (e) => { if (btPk.laeuft) e.preventDefault(); });
  el("btPkDialog").addEventListener("close", () => { btPk.punkt = null; });
  hintergrundSchliesst(el("btPkDialog"), () => { if (!btPk.laeuft) btPkZu(); });

  el("btFgPasswort").addEventListener("input", btFgPruefen);
  el("btFgVerantwortung").addEventListener("change", btFgPruefen);
  el("btFgOk").addEventListener("click", btFgFreigeben);
  el("btFgAbbrechen").addEventListener("click", () => { if (!btFg.laeuft) btFgZu(); });
  el("btFgDialog").addEventListener("cancel", (e) => { if (btFg.laeuft) e.preventDefault(); });
  el("btFgDialog").addEventListener("close", () => { el("btFgPasswort").value = ""; });
  hintergrundSchliesst(el("btFgDialog"), () => { if (!btFg.laeuft) btFgZu(); });
}
