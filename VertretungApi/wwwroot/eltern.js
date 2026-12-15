"use strict";
// =====================================================================
//  Stundenplan-PWA – Elternzugang (P7b-1, Entscheidungen 149–157, 346–363)
//
//  - Anmeldeseite: „Elternzugang einrichten“ (nur, wenn die Schule ihn anbietet – api/auth/optionen „elternZugang“):
//    Code, Benutzername, Passwort → api/eltern/einrichten, danach gleich angemeldet.
//  - Eltern (Rolle „Eltern“): Kopf #etKopf mit Kinder-Umschalter (ein Kind: nur der Name) und Reitern nur für die
//    freigegebenen Bereiche: „Plan“ (der Plan der App, #inhalt, Ansicht „kind“), „Fehlzeiten“, „Hausaufgaben“,
//    „Themen“ (#eltern). Ist der Elternzugang ausgeschaltet, steht nur der Hinweis da. Kontomenü „Kind hinzufügen“.
//  - Klassenleitung, Stufenkoordination, Admin (und das Sekretariat mit Schalter): Dialog „Elternzugang…“ beim Schüler
//    (Klassenbuch → Schülerdetail, Konten → Schülerkonto, Sekretariat → gefundener Schüler): verknüpfte Konten
//    (Passwort zurücksetzen, trennen), offener Code, „Code für Eltern erzeugen“ mit Zettel zum Drucken bzw. Kopieren.
//    Der Code steht nur in der Antwort beim Erzeugen – die App behält ihn nur, solange der Dialog offen ist.
//
//  P7b-2 (153, 154, 362; Nutzer 01.12.2026):
//  - Eltern: Reiter „Einträge“ (Einträge zum Kind, api/eltern/kind/{id}/eintraege) und „Krank melden“ (Formular und die
//    Meldungen des Kindes mit Stand, api/eltern/kind/{id}/meldungen; eigene am selben Tag zurücknehmen).
//  - Schülerkonto (volljährig): Kontomenü „Krank melden“ (#krank, api/meldungen/ich – nur mit dem Schalter der Schule) und
//    „Meine Eltern …“ (Dialog #elIchDialog, api/eltern/ich: „Meine Eltern dürfen weiter sehen“).
//  - „Elternzugang…“ der Leitung zeigt „volljährig ab“ und die Zustimmung.
//  Formular und Liste der Krankmeldung baut kmZeigen (Präfix km…) für beide.
//
//  KZ (448–453; Nutzer 05.12.2026): Dialog „Elterncodes für eine Klasse …“ (#ecDialog, Präfix ec…) – Klassenleitung bzw.
//  Stufenkoordination (Konten → „Elterncodes für die Klasse …“), Admin (Konten) und Sekretariat mit Schalter (Startseite):
//  Klasse bzw. Stufe wählen, Häkchen „offene Codes ersetzen“ und „auch Kinder mit freiem Platz“, Vorschau mit Grund je
//  übersprungenem Kind, „Codes erzeugen“ (Nochmal tippen), dann die Zettel – vier je A4-Seite (Druck, „Als PDF speichern“).
//  Die Codes stehen nur in der Antwort und bleiben nur, solange der Dialog offen ist; Rückfrage beim Schließen vor dem Druck.
//
//  Anrede für Eltern „Sie“ (352). Datenschutz: Bereiche der Eltern nicht im Browser-Speicher (nur der Plan wie beim
//  Kind, offline lesbar); beim Abmelden geleert. Gemerkt wird nur, welches Kind zuletzt gewählt war (je Konto).
//  Wird nach meldungen.js und VOR einstellungen.js/hilfe.js/app.js geladen; Einstieg elternInit(). Präfix et….
// =====================================================================

const ET_REITER = [["plan", "Plan"], ["fehlzeiten", "Fehlzeiten"], ["hausaufgaben", "Hausaufgaben"], ["themen", "Themen"],
  ["eintraege", "Einträge"], ["krankmeldung", "Krank melden"]];   // P7b-2

const et = {
  kinder: null,       // Antwort api/eltern/kinder
  kindId: null,
  reiter: null,       // plan | fehlzeiten | hausaufgaben | themen | eintraege | krankmeldung
  ladeNr: 0,
  daten: null,        // Antwort des Bereichs
  sendet: false,
  zugang: null,       // Dialog „Elternzugang…“: { id, sekretariat, d, code, passwort }
  zugangNr: 0,
};

const istEltern = () => !!state.anmeldung && state.anmeldung.rolle === "Eltern";
const elternOffen = () => !el("eltern").hidden;
const etKind = () => ((et.kinder && et.kinder.kinder) || []).find((k) => k.id === et.kindId) || null;
const etDatum = (iso) => { const d = ausIso(iso); return `${pad(d.getDate())}.${pad(d.getMonth() + 1)}.${d.getFullYear()}`; };
const etTag = (iso) => { const d = ausIso(iso); return `${WOCHENTAGE[d.getDay()].slice(0, 2)} ${pad(d.getDate())}.${pad(d.getMonth() + 1)}.`; };
const etKindText = (k) => (k ? `${k.vorname} ${k.nachname}` + (k.klasse ? ` (${k.klasse})` : "") : "");

// ---------------------------------------------------------------------
//  Eltern: Start, Kinder, Reiter
// ---------------------------------------------------------------------

/** Nach der Anmeldung (app.js, appStarten): Elternsicht statt der Auswahl des Plans. */
async function etStarten() {
  etLeeren();
  state.werte = leereWerte();
  state.modus = "kind";
  state.montag = startMontag();
  state.springeZuHeute = true;
  state.nurAenderungen = false;
  el("inhalt").hidden = true;
  el("eltern").hidden = false;
  el("aktualisieren").hidden = false;
  el("titel").textContent = appName();
  document.title = appName();
  el("stand").textContent = "";
  el("grundplan").textContent = "";
  window.scrollTo(0, 0);
  await etKinderLaden();
}

/** Alles Personenbezogene der Elternsicht entfernen (Abmelden, Neustart). */
function etLeeren() {
  et.ladeNr++;
  et.kinder = null;
  et.kindId = null;
  et.reiter = null;
  et.daten = null;
  el("etKopf").hidden = true;
  el("eltern").hidden = true;
  el("etKind").replaceChildren();
  el("etKindName").textContent = "";
  el("etReiter").replaceChildren();
  el("etBereich").replaceChildren();
  el("etInfo").textContent = "";
  el("etHinweis").replaceChildren();
  el("etHinweis").hidden = true;
  fehlerIn("etFehler", "");
  dialogZu(el("etKindDialog"));
}

const etAktualisieren = () => etKinderLaden();

const etGemerkt = () => nutzerAblage().lesen(praefix() + "eltern-kind", null);

async function etKinderLaden() {
  const nr = ++et.ladeNr;
  document.body.classList.add("laedt");
  fehlerIn("etFehler", "");
  try {
    const d = await senden("GET", "api/eltern/kinder");
    if (nr !== et.ladeNr) return;
    et.kinder = d;
    const liste = d.kinder || [];
    if (!liste.some((k) => k.id === et.kindId)) {
      const g = etGemerkt();
      et.kindId = liste.some((k) => k.id === g) ? g : (liste[0] ? liste[0].id : null);
    }
    etKopfZeigen();
    etBereichWaehlen();
  } catch (f) {
    if (nr !== et.ladeNr) return;
    const t = aktionsFehler(f);
    if (t === null) return;
    et.kinder = null;
    if (f instanceof HttpFehler && f.status === 403 && f.text) {
      // „Elternzugang anbieten“ aus: nur der Hinweis
      etNurHinweis(`${f.text} Bitte wenden Sie sich an die Schule.`);
      return;
    }
    el("etKopf").hidden = true;
    etZeigeBereichSeite();
    fehlerIn("etFehler", t);
  } finally {
    if (nr === et.ladeNr) document.body.classList.remove("laedt");
  }
}

function etZeigeBereichSeite() {
  ladenAbbrechen();
  el("inhalt").hidden = true;
  el("eltern").hidden = false;
  el("titel").textContent = appName();
  document.title = appName();
  el("stand").textContent = "";
  el("grundplan").textContent = "";
}

function etNurHinweis(text, mitKnopf = false) {
  etZeigeBereichSeite();
  el("etBereich").replaceChildren();
  el("etInfo").textContent = "";
  // LT-B5: ohne Knopf kein zweites Argument – replaceChildren(…, null) schreibt sonst „null“ als Text
  el("etHinweis").replaceChildren(...[h("p", null, text),
    mitKnopf ? h("button", { class: "hauptknopf klein", type: "button", onclick: etKindDialogOeffnen }, "Kind hinzufügen") : null]
    .filter(Boolean));
  el("etHinweis").hidden = false;
}

/** Kinder-Umschalter (ab zwei Kindern) bzw. Name und die Reiter der freigegebenen Bereiche. */
function etKopfZeigen() {
  const liste = (et.kinder && et.kinder.kinder) || [];
  el("etKopf").hidden = liste.length === 0;
  const sel = el("etKind");
  sel.replaceChildren(...liste.map((k) => h("option", { value: String(k.id), selected: k.id === et.kindId }, etKindText(k))));
  sel.hidden = liste.length < 2;
  const k = etKind();
  el("etKindName").textContent = k ? etKindText(k) : "";
  el("etKindName").hidden = liste.length !== 1;
  const reiter = etReiterDes(k);
  el("etReiter").hidden = reiter.length < 1;
  el("etReiter").replaceChildren(...reiter.map(([id, text]) => h("button", {
    type: "button", role: "tab", "aria-selected": String(id === et.reiter), "data-reiter": id,
    onclick: () => { if (et.reiter !== id) { et.reiter = id; etReiterMarkieren(); etBereichZeigen(); } },
  }, text)));
}

const etReiterDes = (k) => (k && k.zugang === "ok" ? ET_REITER.filter(([id]) => k.bereiche && k.bereiche[id]) : []);

function etReiterMarkieren() {
  for (const b of el("etReiter").querySelectorAll("button[data-reiter]"))
    b.setAttribute("aria-selected", String(b.dataset.reiter === et.reiter));
}

/** Reiter festlegen (bisheriger, wenn freigegeben, sonst der erste) und zeigen. */
function etBereichWaehlen() {
  const liste = (et.kinder && et.kinder.kinder) || [];
  if (!liste.length) {
    etNurHinweis((et.kinder && et.kinder.hinweis) || "Mit Ihrem Konto ist noch kein Kind verknüpft.", true);
    return;
  }
  const k = etKind();
  const reiter = etReiterDes(k);
  if (!reiter.length) {
    et.reiter = null;
    etNurHinweis(k && k.hinweis ? k.hinweis
      : `Für ${k ? k.vorname : "dieses Kind"} hat die Schule noch keinen Bereich für Eltern freigegeben.`);
    return;
  }
  if (!reiter.some(([id]) => id === et.reiter)) et.reiter = reiter[0][0];
  etReiterMarkieren();
  etBereichZeigen();
}

function etBereichZeigen() {
  el("etHinweis").hidden = true;
  fehlerIn("etFehler", "");
  if (et.reiter === "plan") { etPlanZeigen(); return; }
  etBereichLaden();
}

/** Plan des Kindes: der Plan der App (#inhalt) mit der Ansicht „kind“. */
function etPlanZeigen() {
  et.ladeNr++;
  el("eltern").hidden = true;
  el("etBereich").replaceChildren();
  el("inhalt").hidden = false;
  state.modus = "kind";
  if (state.werte.kind !== String(et.kindId)) {
    state.werte.kind = String(et.kindId);
    verwerfeAntwort();
  }
  state.fehler = null;
  render();
  ladeWoche();
}

/** hinweis (P7b-2): Text nach dem Senden bzw. Zurücknehmen einer Krankmeldung – steht über dem Formular. */
async function etBereichLaden(hinweis = "") {
  const k = etKind();
  if (!k) return;
  const reiter = et.reiter;
  const nr = ++et.ladeNr;
  etZeigeBereichSeite();
  if (!hinweis) el("etBereich").replaceChildren();
  el("etInfo").textContent = "Wird geladen …";
  document.body.classList.add("laedt");
  try {
    const d = await senden("GET", `api/eltern/kind/${k.id}/${reiter === "krankmeldung" ? "meldungen" : reiter}`);
    if (nr !== et.ladeNr) return;
    et.daten = d;
    el("etInfo").textContent = "";
    el("titel").textContent = `${ET_REITER.find(([id]) => id === reiter)[1]} · ${k.vorname}`;
    document.title = `${el("titel").textContent} – ${appName()}`;
    if (reiter === "fehlzeiten") etFehlzeitenZeigen(d);
    else if (reiter === "hausaufgaben") etHausaufgabenZeigen(d);
    else if (reiter === "eintraege") etEintraegeZeigen(d);          // P7b-2
    else if (reiter === "krankmeldung") etKrankZeigen(d, k, hinweis);   // P7b-2
    else etThemenZeigen(d);
  } catch (f) {
    if (nr !== et.ladeNr) return;
    const t = aktionsFehler(f);
    if (t === null) return;
    el("etInfo").textContent = "";
    // Bereich inzwischen ausgeschaltet bzw. Kind nicht mehr verknüpft: Kinder neu laden
    if (f instanceof HttpFehler && (f.status === 403 || f.status === 404)) { toast(t); etKinderLaden(); return; }
    fehlerIn("etFehler", t);
  } finally {
    if (nr === et.ladeNr) document.body.classList.remove("laedt");
  }
}

// ---- Darstellung der Bereiche ----

const ET_STATUS = { Fehlt: "fehlt", Verspaetet: "verspätet", Beurlaubt: "beurlaubt", Schulveranstaltung: "schulische Veranstaltung" };
const ET_BEWERTUNG = { Offen: "offen", Entschuldigt: "entschuldigt", Unentschuldigt: "unentschuldigt" };

function etFehlzeitenZeigen(d) {
  const s = d.summe || {};
  const karte = (zahl, titel) => h("div", { class: "fz-karte" }, h("span", { class: "fz-zahl" }, String(zahl)),
    h("span", { class: "fz-was" }, titel));
  const eintraege = [...(d.eintraege || [])].sort((a, b) => (a.datum < b.datum ? 1 : a.datum > b.datum ? -1 : a.stunde - b.stunde));
  const teile = [
    h("p", { class: "kleingedruckt ohne-einzug" }, `Zeitraum ${etDatum(d.von)} – ${etDatum(d.bis)}`),
    h("div", { class: "fz-summe et-karten" },
      karte(s.fehlstunden || 0, "Fehlstunden"),
      karte(s.entschuldigt || 0, "entschuldigt"),
      karte(s.offen || 0, "offen"),
      karte(s.unentschuldigt || 0, "unentschuldigt"),
      karte(s.verspaetungen || 0, "Verspätungen"),
      s.beurlaubungen > 0 ? karte(s.beurlaubungen, "beurlaubt (keine Fehlzeit)") : null),   // BU (456)
  ];
  if (eintraege.length) {
    teile.push(h("h2", { class: "fz-titel" }, "Einzelne Stunden"),
      h("ul", { class: "k-liste et-liste" }, eintraege.map((e) => h("li", null, h("div", { class: "k-zeile nur-lesen" },
        h("span", { class: "k-oben" },
          h("span", { class: "k-name" }, `${etTag(e.datum)} · ${e.stunde}. Std. · ${e.fach}`),
          h("span", { class: "k-rechts" }, ET_STATUS[e.status] || e.status)),
        h("span", { class: "k-unten" }, [
          e.minuten ? `${e.minuten} Min.` : null,
          e.bewertung ? (ET_BEWERTUNG[e.bewertung] || e.bewertung)
            : e.status === "Beurlaubt" || e.status === "Schulveranstaltung" ? "keine Fehlzeit" : null,   // BU (455)
          e.grund ? (FZ_GRUND[e.grund] || e.grund) : null,
        ].filter(Boolean).join(" · ")))))));
  } else {
    teile.push(h("p", { class: "such-info" }, "Keine Fehlstunden und Verspätungen in diesem Zeitraum."));
  }
  if ((d.entschuldigungen || []).length) {
    teile.push(h("h2", { class: "fz-titel" }, "Entschuldigungen"),
      h("ul", { class: "k-liste et-liste" }, d.entschuldigungen.map((x) => h("li", null, h("div", { class: "k-zeile nur-lesen" },
        h("span", { class: "k-oben" },
          h("span", { class: "k-name" }, x.von === x.bis ? etDatum(x.von) : `${etDatum(x.von)} – ${etDatum(x.bis)}`),
          h("span", { class: "k-rechts" }, x.grund ? (FZ_GRUND[x.grund] || x.grund) : "")),
        h("span", { class: "k-unten" }, `${x.stunden} ${x.stunden === 1 ? "Stunde" : "Stunden"}`))))));
  }
  teile.push(h("p", { class: "kleingedruckt ohne-einzug" }, "„offen“ heißt: Die Schule hat noch nicht entschieden, ob die " +
    "Stunde entschuldigt ist. Bei Fragen wenden Sie sich bitte an die Klassenleitung bzw. Stufenkoordination."));
  el("etBereich").replaceChildren(...teile);
}

function etHausaufgabenZeigen(d) {
  const liste = d.aufgaben || [];
  if (!liste.length) {
    el("etBereich").replaceChildren(h("p", { class: "such-info" }, "Gerade ist nichts auf."));
    return;
  }
  el("etBereich").replaceChildren(h("ul", { class: "ha-liste et-ha" }, liste.map((a) => h("li", { class: "ha-eintrag" },
    h("div", { class: "ha-text" },
      h("p", { class: "ha-kopf" }, h("strong", null, a.fach), ` · ${a.lehrer} · fällig ${etTag(a.faellig)}`,
        h("span", { class: "et-aus" }, ` (aus der Stunde am ${etTag(a.datum)})`)),
      h("p", { class: "ha-auftrag" }, kbTextMitLinks(a.hausaufgabe)),
      a.thema ? h("p", { class: "ha-thema" }, "Thema: ", kbTextMitLinks(a.thema)) : null)))));
}

/** Themen nach Tagen – auch für das Schülerkonto (hausaufgaben.js, thRender). */
function etThemenListe(d) {
  const liste = d.themen || [];
  if (!liste.length) return [h("p", { class: "such-info" }, "In den letzten vier Wochen ist kein Thema eingetragen.")];
  const tage = [];
  for (const t of liste) {
    if (!tage.length || tage[tage.length - 1].datum !== t.datum) tage.push({ datum: t.datum, themen: [] });
    tage[tage.length - 1].themen.push(t);
  }
  return tage.map((g) => h("section", { class: "th-tag" },
    h("h2", { class: "ha-titel" }, tagLang(g.datum)),
    h("ul", { class: "th-themen" }, g.themen.map((t) => h("li", null,
      h("span", { class: "th-stunde" }, `${t.stunde}. Std. · ${t.fach}${t.lehrer ? ` (${t.lehrer})` : ""}`),
      h("span", { class: "th-text" }, kbTextMitLinks(t.thema)))))));
}

function etThemenZeigen(d) {
  el("etBereich").replaceChildren(...etThemenListe(d));
}

/** P7b-2 (362): Einträge zum Kind – ohne Verfasser, neueste oben. */
function etEintraegeZeigen(d) {
  const liste = d.eintraege || [];
  el("etBereich").replaceChildren(
    h("p", { class: "kleingedruckt ohne-einzug" }, d.text || ""),
    liste.length
      ? h("ul", { class: "k-liste et-liste et-eintraege" }, liste.map((e) => h("li", null, h("div", { class: "k-zeile nur-lesen" },
          h("span", { class: "k-oben" },
            h("span", { class: "k-name" }, [etTag(e.datum), e.stunde ? `${e.stunde}. Std.` : null, e.fach].filter(Boolean).join(" · ")),
            h("span", { class: "k-rechts" }, keMarke(e.kategorie))),
          e.text ? h("span", { class: "k-unten et-text" }, e.text) : null))))
      : h("p", { class: "such-info" }, "Keine Einträge."));
}

/** P7b-2 (153): Krankmeldung für das gewählte Kind. */
function etKrankZeigen(d, k, hinweis) {
  kmZeigen(el("etBereich"), d, {
    p: "etKm", sie: true, hinweis,
    url: `api/eltern/kind/${k.id}/meldungen`,
    loeschUrl: (id) => `api/eltern/kind/${k.id}/meldungen/${id}`,
    neuLaden: (text) => { if (et.reiter === "krankmeldung" && etKind() && etKind().id === k.id) etBereichLaden(text); },
  });
}

// ---------------------------------------------------------------------
//  P7b-2 (153, 350): Krankmeldung in der App – Formular und Liste (Eltern und volljährige Schüler)
// ---------------------------------------------------------------------

const KM_STAND = { eingegangen: "eingegangen", gesehen: "gesehen", entschuldigt: "als Entschuldigung eingetragen" };

/**
 * Formular und Meldungen in box. d: Antwort (heute, frueh, spaet, maxStunde, regel, meldungen).
 * o: { p: Präfix der Ids, sie: Anrede „Sie“ (Eltern), hinweis: Text oben, url: Senden (POST), loeschUrl(id), neuLaden(text) }.
 */
function kmZeigen(box, d, o) {
  const p = o.p;
  const stunden = [h("option", { value: "" }, "ganzer Tag"),
    ...Array.from({ length: Math.max(0, (d.maxStunde || 10) - 1) }, (_, i) => h("option", { value: String(i + 2) }, `ab ${i + 2}. Stunde`))];
  const von = h("input", { id: p + "Von", class: "eingabe", type: "date", value: d.frueh, min: d.frueh, max: d.spaet });
  const bis = h("input", { id: p + "Bis", class: "eingabe", type: "date", value: d.frueh, min: d.frueh, max: d.spaet });
  const ab = h("select", { id: p + "Ab", class: "eingabe" }, stunden);
  const fehler = h("p", { class: "fehler klein", role: "alert", hidden: true });
  const knopf = h("button", { class: "hauptknopf", type: "submit" }, "Krankmeldung senden");
  let sendet = false;

  async function absenden(ev) {
    ev.preventDefault();
    if (sendet) return;
    const e = { vonDatum: von.value, vonStunde: ab.value ? Number(ab.value) : null, bisDatum: bis.value || von.value };
    const t = !istIso(e.vonDatum) ? (o.sie ? "Bitte angeben, ab wann Ihr Kind fehlt." : "Bitte angeben, ab wann du fehlst.")
      : e.vonDatum < d.frueh ? `Frühestens ab heute (${etDatum(d.frueh)}).`
      : !istIso(e.bisDatum) ? "Bitte angeben, bis wann."
      : e.bisDatum < e.vonDatum ? "„Bis“ liegt vor „ab“."
      : e.bisDatum > d.spaet ? `Höchstens bis zum ${etDatum(d.spaet)}.` : "";
    fehlerIn2(fehler, t);
    if (t) return;
    sendet = true;
    knopf.disabled = true;
    knopf.textContent = "Wird gesendet …";
    try {
      const a = await senden("POST", o.url, e);
      o.neuLaden(a.meldung || "Krankmeldung gesendet.");
    } catch (f) {
      const m = aktionsFehler(f);
      if (m !== null) fehlerIn2(fehler, m);
    } finally {
      sendet = false;
      knopf.disabled = false;
      knopf.textContent = "Krankmeldung senden";
    }
  }

  async function zuruecknehmen(m) {
    try {
      const a = await senden("DELETE", o.loeschUrl(m.id));
      o.neuLaden(a.meldung || "Meldung zurückgenommen.");
    } catch (f) {
      const t = aktionsFehler(f);
      if (t !== null) { toast(t); o.neuLaden(""); }
    }
  }

  for (const x of [von, bis, ab]) x.addEventListener("change", () => { if (!sendet) fehlerIn2(fehler, ""); });
  von.addEventListener("change", () => { if (istIso(von.value) && (!istIso(bis.value) || bis.value < von.value)) bis.value = von.value; });

  const liste = d.meldungen || [];
  const teile = [
    o.hinweis ? h("p", { class: "karte km-hinweis", role: "status" }, o.hinweis) : null,
    h("p", { class: "kleingedruckt ohne-einzug" }, d.regel || ""),
    h("form", { class: "ml-form km-form karte", novalidate: true, onsubmit: absenden },
      h("div", { class: "fe-daten" },
        h("div", null, h("label", { class: "feld", for: p + "Von" }, o.sie ? "Fehlt ab" : "Ich fehle ab"), von),
        h("div", null, h("label", { class: "feld", for: p + "Bis" }, "bis einschließlich"), bis)),
      h("label", { class: "feld", for: p + "Ab" }, "Am ersten Tag"), ab,
      fehler,
      h("div", { class: "knopfreihe" }, knopf)),
    h("h2", { class: "fz-titel" }, "Meldungen der letzten 30 Tage"),
    liste.length
      ? h("ul", { class: "k-liste et-liste km-liste" }, liste.map((m) => h("li", { class: "ml-zeile" },
          h("div", { class: "k-zeile nur-lesen" },
            h("span", { class: "k-oben" },
              h("span", { class: "k-name" }, m.zeitraum),
              h("span", { class: "k-rechts" }, h("span", {
                class: "marke ml-status" + (m.stand === "entschuldigt" ? " ml-s-entschuldigt" : ""),
              }, KM_STAND[m.stand] || m.stand))),
            h("span", { class: "k-unten" }, [m.weg, m.eigene ? (o.sie ? "von Ihnen" : "von dir") : null,
              `gesendet ${kurzZeit(m.erfasstAm)}`].filter(Boolean).join(" · "))),
          m.darfZuruecknehmen ? h("div", { class: "knopfreihe klein ml-knoepfe" },
            h("button", { class: "textknopf klein gefahr", type: "button",
              onclick: (ev) => bestaetigen(ev.currentTarget, "Wirklich zurücknehmen? Nochmal tippen", () => zuruecknehmen(m)) },
            "Zurücknehmen")) : null)))
      : h("p", { class: "such-info" }, "In den letzten 30 Tagen gibt es keine Meldung."),
  ];
  box.replaceChildren(...teile.filter(Boolean));
}

// ---------------------------------------------------------------------
//  P7b-2: Schülerkonto (volljährig) – „Krank melden“ (#krank) und „Meine Eltern …“
// ---------------------------------------------------------------------

const kr = { ladeNr: 0, ich: null };
const krankOffen = () => !el("krank").hidden;

function krankOeffnen() {
  kontoSchliessen();
  if (!istSchueler()) return;
  hausaufgabenSchliessen();
  fehlzeitenSchliessen();
  ladenAbbrechen();
  el("inhalt").hidden = true;
  el("krank").hidden = false;
  el("aktualisieren").hidden = false;
  el("titel").textContent = "Krank melden";
  document.title = `Krank melden – ${appName()}`;
  el("stand").textContent = "";
  el("grundplan").textContent = "";
  window.scrollTo(0, 0);
  krLaden();
}

function krLeeren() {
  kr.ladeNr++;
  dialogZu(el("elIchDialog"));
  el("krBereich").replaceChildren();
  el("krInfo").textContent = "";
  fehlerIn("krFehler", "");
}

function krankVerlassen() {
  krLeeren();
  el("krank").hidden = true;
  el("inhalt").hidden = false;
  haLeisteRendern();
  render();
  if (state.plan) ladeWoche({ still: true });
  else ladeWoche();
}

/** Eigene Krankmeldungen – nicht im Browser-Speicher. */
async function krLaden(hinweis = "") {
  const nr = ++kr.ladeNr;
  fehlerIn("krFehler", "");
  el("krInfo").textContent = "Wird geladen …";
  document.body.classList.add("laedt");
  try {
    const d = await senden("GET", "api/meldungen/ich");
    if (nr !== kr.ladeNr) return;
    el("krInfo").textContent = "";
    kmZeigen(el("krBereich"), d, {
      p: "krKm", sie: false, hinweis,
      url: "api/meldungen/ich",
      loeschUrl: (id) => `api/meldungen/ich/${id}`,
      neuLaden: (text) => { if (krankOffen()) krLaden(text); },
    });
  } catch (f) {
    if (nr !== kr.ladeNr) return;
    const t = aktionsFehler(f);
    if (t === null) return;
    el("krInfo").textContent = "";
    el("krBereich").replaceChildren();
    fehlerIn("krFehler", t);
  } finally {
    if (nr === kr.ladeNr) document.body.classList.remove("laedt");
  }
}

async function elIchOeffnen() {
  kontoSchliessen();
  kr.ich = null;
  el("elIchText").textContent = "Wird geladen …";
  el("elIchKonten").replaceChildren();
  el("elIchSchalterBox").hidden = true;
  el("elIchSpeichern").hidden = true;
  fehlerIn("elIchFehler", "");
  dialogAuf(el("elIchDialog"));
  try {
    const d = await senden("GET", "api/eltern/ich");
    kr.ich = d;
    el("elIchText").textContent = d.text || "";
    el("elIchKonten").replaceChildren(...(d.konten || []).map((k) => h("li", null, h("div", { class: "k-zeile nur-lesen" },
      h("span", { class: "k-oben" }, h("span", { class: "k-name" }, k.benutzername)),
      h("span", { class: "k-unten" }, `Elternkonto, verknüpft seit ${kurzZeit(k.seit)}`)))));
    el("elIchSchalter").checked = !!d.elternWeiterSehen;
    el("elIchSchalterBox").hidden = !d.darfAendern || (!(d.konten || []).length && !d.elternAn);
    el("elIchSpeichern").hidden = el("elIchSchalterBox").hidden;
    if (!d.elternAn && d.darfAendern)
      el("elIchText").textContent += " Den Elternzugang hat die Schule zurzeit ausgeschaltet.";
  } catch (f) {
    const t = aktionsFehler(f);
    if (t === null) { dialogZu(el("elIchDialog")); return; }
    el("elIchText").textContent = "";
    fehlerIn("elIchFehler", t);
  }
}

async function elIchSpeichern() {
  if (!kr.ich) return;
  const an = el("elIchSchalter").checked;
  el("elIchSpeichern").disabled = true;
  try {
    const a = await senden("POST", "api/eltern/ich/zustimmung", { an });
    dialogZu(el("elIchDialog"));
    toast(a.meldung || "Gespeichert.");
  } catch (f) {
    const t = aktionsFehler(f);
    if (t !== null) fehlerIn("elIchFehler", t);
  } finally {
    el("elIchSpeichern").disabled = false;
  }
}

// ---------------------------------------------------------------------
//  Eltern: Kind hinzufügen (Kontomenü)
// ---------------------------------------------------------------------

function etMenueAnpassen() {
  el("etKindKnopf").hidden = !istEltern();
  // P7b-2: Schülerkonto – „Krank melden“ (volljährig, Schalter der Schule) und „Meine Eltern …“ (volljährig, verknüpft
  // oder Elternzugang angeboten – K2: zustimmen geht auch vor dem ersten Code)
  const s = istSchueler() ? state.schuelerSicht : null;
  el("krKnopf").hidden = !(s && s.krankmeldung);
  el("elIchKnopf").hidden = !(s && s.volljaehrig && (s.eltern > 0 || s.elternzugang));
}

function etKindDialogOeffnen() {
  kontoSchliessen();
  el("etKindCode").value = "";
  fehlerIn("etKindFehler", "");
  el("etKindSenden").disabled = false;
  dialogAuf(el("etKindDialog"));
  setTimeout(() => { try { el("etKindCode").focus(); } catch { /* egal */ } }, 0);
}

async function etKindSenden(e) {
  if (e) e.preventDefault();
  if (et.sendet) return;
  const code = el("etKindCode").value.trim();
  if (!code) { fehlerIn("etKindFehler", "Bitte den Code eingeben."); return; }
  et.sendet = true;
  el("etKindSenden").disabled = true;
  fehlerIn("etKindFehler", "");
  try {
    const a = await senden("POST", "api/eltern/kinder", { code });
    dialogZu(el("etKindDialog"));
    toast((a && a.meldung) || "Kind hinzugefügt.");
    et.kindId = null;
    await etKinderLaden();
    const liste = (et.kinder && et.kinder.kinder) || [];
    if (liste.length) etKindWechseln(liste[liste.length - 1].id);
  } catch (f) {
    const t = aktionsFehler(f);
    if (t !== null) fehlerIn("etKindFehler", t);
  } finally {
    et.sendet = false;
    el("etKindSenden").disabled = false;
  }
}

function etKindWechseln(id) {
  if (!Number.isInteger(id) || id === et.kindId) return;
  et.kindId = id;
  nutzerAblage().schreiben(praefix() + "eltern-kind", id);
  state.werte.kind = "";
  verwerfeAntwort();
  etKopfZeigen();
  etBereichWaehlen();
}

// ---------------------------------------------------------------------
//  Anmeldeseite: Elternzugang einrichten (ohne Anmeldung)
// ---------------------------------------------------------------------

function etEinrichtenLinkAnpassen() {
  el("etEinrichtenLink").hidden = !state.elternZugang;
}

function etEinrichtenZeigen() {
  codeBeenden();
  el("anmeldeForm").hidden = true;
  el("etEinrichtenForm").hidden = false;
  el("etEProbe").hidden = !state.probebetrieb;
  for (const id of ["etECode", "etEName", "etEPasswort", "etEPasswort2"]) el(id).value = "";
  fehlerIn("etEFehler", "");
  setTimeout(() => { try { el("etECode").focus({ preventScroll: true }); } catch { /* egal */ } }, 0);
}

function etEinrichtenSchliessen() {
  el("etEinrichtenForm").hidden = true;
  for (const id of ["etECode", "etEPasswort", "etEPasswort2"]) el(id).value = "";
  el("etEPasswort").type = "password";
  el("etEZeigen").textContent = "Anzeigen";
  el("etEZeigen").setAttribute("aria-pressed", "false");
  fehlerIn("etEFehler", "");
}

/** Eingaben vor dem Senden prüfen (wie der Server, soweit ohne ihn möglich) – Text des ersten Fehlers oder "". */
function etEinrichtenPruefen(code, name, pw, pw2) {
  const roh = code.toUpperCase().replace(/[\s\-‐‑–]/g, "");
  if (!roh) return "Bitte den Code eingeben.";
  if (roh.length !== 12) return "Der Code hat 12 Zeichen (XXXX-XXXX-XXXX).";
  if (!name) return "Bitte einen Benutzernamen wählen.";
  if (name.length < 2 || name.length > 40 || !/^[A-Za-z0-9._-]+$/.test(name))
    return "Im Benutzernamen sind nur Buchstaben a–z, Ziffern und . - _ erlaubt (2 bis 40 Zeichen).";
  if (pw.length < 10) return "Das Passwort muss mindestens 10 Zeichen lang sein.";
  if (pw !== pw2) return "Die beiden Passwörter sind verschieden.";
  return "";
}

async function etEinrichtenSenden(e) {
  if (e) e.preventDefault();
  if (et.sendet) return;
  const code = el("etECode").value.trim();
  const benutzername = el("etEName").value.trim();
  const passwort = el("etEPasswort").value;
  const fehler = etEinrichtenPruefen(code, benutzername, passwort, el("etEPasswort2").value);
  if (fehler) { fehlerIn("etEFehler", fehler); return; }
  et.sendet = true;
  const knopf = el("etESenden");
  knopf.disabled = true;
  knopf.textContent = "Wird eingerichtet …";
  fehlerIn("etEFehler", "");
  try {
    const resp = await fetch("api/eltern/einrichten", {
      method: "POST", cache: "no-store", headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ code, benutzername, passwort }),
    });
    let d = null;
    try { d = await resp.json(); } catch { /* kein JSON */ }
    if (!resp.ok) {
      fehlerIn("etEFehler", (d && d.fehler) || `Das hat nicht geklappt (Fehler ${resp.status}).`);
      return;
    }
    // Gleich anmelden (ein neues Elternkonto hat keinen zweiten Faktor)
    const login = await fetch("api/auth/login", {
      method: "POST", cache: "no-store", headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ benutzername, passwort, angemeldetBleiben: false }),
    });
    let a = null;
    try { a = await login.json(); } catch { /* kein JSON */ }
    etEinrichtenSchliessen();
    if (!login.ok || !a || !a.token) {
      el("anmeldeForm").hidden = false;
      el("benutzer").value = benutzername;
      zeigeAnmeldeForm(((d && d.meldung) || "Ihr Elternkonto ist eingerichtet.") + " Bitte melden Sie sich an.");
      return;
    }
    toast((d && d.meldung) || "Ihr Elternkonto ist eingerichtet.");
    anmeldungFertig(a, false, passwort);
  } catch {
    fehlerIn("etEFehler", "Keine Verbindung zum Schulserver. Bitte die Internetverbindung prüfen und erneut versuchen.");
  } finally {
    et.sendet = false;
    knopf.disabled = false;
    knopf.textContent = "Konto einrichten";
  }
}

// ---------------------------------------------------------------------
//  Leitung (und Sekretariat mit Schalter): Dialog „Elternzugang…“ beim Schüler
// ---------------------------------------------------------------------

/** o: { sekretariat } – Sekretariat sieht nur die Zahl der verknüpften Konten. */
async function etZugangOeffnen(schuelerId, o = {}) {
  et.zugang = { id: schuelerId, sekretariat: !!o.sekretariat, d: null, code: null, passwort: null };
  el("etDialogWer").textContent = "Wird geladen …";
  el("etDialogInhalt").replaceChildren();
  fehlerIn("etDialogFehler", "");
  dialogAuf(el("etDialog"));
  await etZugangLaden();
}

async function etZugangLaden() {
  const z = et.zugang;
  if (!z) return;
  const nr = ++et.zugangNr;
  try {
    const d = await senden("GET", `api/eltern/schueler/${z.id}`);
    if (nr !== et.zugangNr || et.zugang !== z) return;
    z.d = d;
    etZugangZeigen();
  } catch (f) {
    if (nr !== et.zugangNr || et.zugang !== z) return;
    const t = aktionsFehler(f);
    if (t === null) { dialogZu(el("etDialog")); return; }
    el("etDialogWer").textContent = "";
    fehlerIn("etDialogFehler", t);
  }
}

function etZugangZeigen() {
  const z = et.zugang;
  const d = z && z.d;
  if (!d) return;
  el("etDialogWer").textContent = `${d.vorname} ${d.nachname}` + (d.klasse ? ` (${d.klasse})` : "") + ` · Sek ${d.sek}`;
  const teile = [];
  teile.push(h("p", { class: "et-zahl" }, `${d.verknuepft} von ${d.hoechstens} Elternkonten verknüpft`));
  // P7b-2 (154, 351): Volljährigkeit und Zustimmung (nicht fürs Sekretariat)
  if (d.alterUnbekannt)
    teile.push(h("p", { class: "kleingedruckt ohne-einzug" }, "„Volljährig ab“ fehlt aus der Schülerverwaltung – der " +
      "Elternzugang ruht, bis ein Import das Feld mitbringt."));
  else if (d.volljaehrigAb)
    teile.push(h("p", { class: "kleingedruckt ohne-einzug" }, d.volljaehrig
      ? `Volljährig seit ${etDatum(d.volljaehrigAb)} – ` + (d.elternWeiterSehen
        ? `die Schülerin bzw. der Schüler erlaubt den Eltern weiter Einsicht (seit ${kurzZeit(d.zustimmungAm)}).`
        : "der Elternzugang ruht. Neue Codes erst nach Zustimmung im Schülerkonto (Kontomenü → „Meine Eltern …“).")
      : `Volljährig ab ${etDatum(d.volljaehrigAb)} – dann ruht der Elternzugang, außer die Schülerin bzw. der Schüler ` +
        "erlaubt ihn im Schülerkonto weiter."));

  // Verknüpfte Konten (nicht fürs Sekretariat)
  if (d.konten && d.konten.length) {
    teile.push(h("ul", { class: "k-liste et-konten" }, d.konten.map((k) => {
      const unten = [`seit ${kurzZeit(k.seit)}`, k.letzteAnmeldung ? `zuletzt ${kurzZeit(k.letzteAnmeldung)}` : "nie angemeldet"];
      if (k.mussPasswortAendern) unten.push("Startpasswort");
      if (k.gesperrt) unten.push("gesperrt");
      const knoepfe = d.darfVerwalten ? [
        h("button", { class: "textknopf klein", type: "button",
          onclick: (ev) => bestaetigen(ev.currentTarget, "Neues Startpasswort? Nochmal tippen",
            () => etZugangAktion("POST", `api/eltern/verknuepfung/${k.verknuepfungId}/passwort`, (a) => {
              z.passwort = { benutzername: a.benutzername, passwort: a.passwort, meldung: a.meldung };
            })) }, "Passwort zurücksetzen"),
        h("button", { class: "textknopf klein gefahr", type: "button",
          onclick: (ev) => bestaetigen(ev.currentTarget, "Wirklich trennen? Nochmal tippen",
            () => etZugangAktion("DELETE", `api/eltern/verknuepfung/${k.verknuepfungId}`, (a) => toast(a.meldung || "Getrennt."))) },
        "Trennen"),
      ] : [];
      return h("li", { class: "ml-zeile" },
        h("div", { class: "k-zeile nur-lesen" },
          h("span", { class: "k-oben" }, h("span", { class: "k-name" }, k.benutzername)),
          h("span", { class: "k-unten" }, unten.join(" · "))),
        knoepfe.length ? h("div", { class: "knopfreihe klein ml-knoepfe" }, knoepfe) : null);
    })));
  }

  // Neues Startpasswort – nur jetzt sichtbar
  if (z.passwort) {
    teile.push(h("div", { class: "karte et-zettel-vorschau", role: "status" },
      h("p", null, z.passwort.meldung),
      h("dl", { class: "kd-daten" },
        h("dt", null, "Benutzername"), h("dd", { class: "et-wert" }, z.passwort.benutzername),
        h("dt", null, "Startpasswort"), h("dd", { class: "et-wert" }, z.passwort.passwort)),
      h("div", { class: "knopfreihe klein" },
        h("button", { class: "textknopf klein", type: "button", onclick: () => etKopieren(
          `Benutzername: ${z.passwort.benutzername}\nStartpasswort: ${z.passwort.passwort}`) }, "Kopieren"))));
  }

  // Offener Code (ohne den Code selbst)
  if (d.offenerCode && !z.code)
    teile.push(h("p", { class: "kleingedruckt ohne-einzug" },
      `Offener Code von ${d.offenerCode.erstelltVon}, ${kurzZeit(d.offenerCode.erstelltAm)} – gültig bis ` +
      `${etDatum(etLetzterTag(d.offenerCode.gueltigBis))}. Ein neuer Code macht ihn ungültig.`));

  // Neuer Code – Zettel
  if (z.code) teile.push(etZettelVorschau(z.code));

  if (d.hinweis) teile.push(h("p", { class: "kd-hinweis" }, d.hinweis));
  if (d.darfCode)
    teile.push(h("button", { class: z.code ? "textknopf" : "hauptknopf", type: "button",
      onclick: (ev) => (d.offenerCode || z.code)
        ? bestaetigen(ev.currentTarget, "Neuer Code – der bisherige gilt dann nicht mehr. Nochmal tippen", etCodeErzeugen)
        : etCodeErzeugen(),
    }, d.offenerCode || z.code ? "Neuen Code erzeugen …" : "Code für Eltern erzeugen"));
  teile.push(h("p", { class: "kleingedruckt ohne-einzug" }, "Den Code nur an Sorgeberechtigte geben. Er gilt " +
    `${d.codeTage} ${d.codeTage === 1 ? "Tag" : "Tage"} und nur einmal. Eltern richten damit auf der Anmeldeseite unter ` +
    "„Elternzugang einrichten“ ihr Konto ein (bzw. fügen das Kind im Kontomenü hinzu)."));
  el("etDialogInhalt").replaceChildren(...teile);
}

/** Letzter gültiger Tag aus „gültig bis“ (UTC, Beginn des Folgetages): der Tag davor in der Ortszeit des Geräts. */
function etLetzterTag(gueltigBis) {
  const d = new Date(new Date(gueltigBis).getTime() - 60 * 1000);
  return isoAus(d);
}

async function etZugangAktion(methode, url, danach) {
  fehlerIn("etDialogFehler", "");
  try {
    const a = await senden(methode, url);
    if (danach) danach(a || {});
  } catch (f) {
    const t = aktionsFehler(f);
    if (t === null) { dialogZu(el("etDialog")); return; }
    fehlerIn("etDialogFehler", t);
  }
  await etZugangLaden();
}

async function etCodeErzeugen() {
  const z = et.zugang;
  if (!z) return;
  fehlerIn("etDialogFehler", "");
  try {
    const c = await senden("POST", `api/eltern/schueler/${z.id}/code`);
    if (et.zugang !== z) return;
    z.code = c;
    z.passwort = null;
    // Die Meldung steht im Dialog über dem Code (ein Toast läge hinter dem Dialog).
  } catch (f) {
    const t = aktionsFehler(f);
    if (t === null) { dialogZu(el("etDialog")); return; }
    fehlerIn("etDialogFehler", t);
  }
  await etZugangLaden();
}

const etAdresse = () => location.origin + location.pathname.replace(/index\.html$/, "");

function etZettelText(c) {
  return [
    c.schule || c.app,
    `Elternzugang für ${c.vorname} ${c.nachname}${c.klasse ? ` (${c.klasse})` : ""}`,
    `Code: ${c.code}`,
    `gültig bis ${etDatum(c.letzterTag)} – nur einmal`,
    `Adresse: ${etAdresse()}`,
    "So geht es: Adresse öffnen → „Elternzugang einrichten“ → Code, Benutzername und Passwort eingeben. Ist schon ein " +
      "Elternkonto da: anmelden → Kontomenü → „Kind hinzufügen“.",
  ].join("\n");
}

function etZettelVorschau(c) {
  return h("div", { class: "karte et-zettel-vorschau", role: "status" },
    h("p", null, c.meldung || "Code erzeugt."),
    h("p", { class: "et-code-gross", "aria-label": `Code ${c.code.split("").join(" ")}` }, c.code),
    h("p", { class: "kleingedruckt ohne-einzug" }, `gültig bis ${etDatum(c.letzterTag)} · nur einmal`),
    h("div", { class: "knopfreihe klein" },
      h("button", { class: "hauptknopf klein", type: "button", onclick: () => etZettelDrucken(c) }, "Zettel drucken"),
      h("button", { class: "textknopf klein", type: "button", onclick: () => etKopieren(etZettelText(c)) }, "Als Text kopieren")));
}

/** Ein Zettel für Eltern (c: code, vorname, nachname, klasse, letzterTag, schule, app) – KZ: auch für Sammel- und Kombiblatt. */
function etZettelArtikel(c) {
  return h("article", { class: "zettel" },
    h("p", { class: "z-titel" }, `Elternzugang · ${c.schule || c.app}`),
    h("p", { class: "z-name" }, `${c.vorname} ${c.nachname}`, c.klasse ? h("span", { class: "z-gruppe" }, ` · ${c.klasse}`) : null),
    h("dl", null,
      h("dt", null, "Adresse"), h("dd", null, etAdresse()),
      h("dt", null, "Code"), h("dd", { class: "z-wert" }, c.code),
      h("dt", null, "Gültig bis"), h("dd", null, `${etDatum(c.letzterTag)} (nur einmal)`)),
    h("p", { class: "z-hinweis" }, "So geht es: Adresse öffnen → „Elternzugang einrichten“ → Code, einen selbst gewählten " +
      "Benutzernamen und ein Passwort eingeben. Haben Sie schon ein Elternkonto (z. B. für ein Geschwisterkind): anmelden → " +
      "Kontomenü → „Kind hinzufügen“. Diesen Zettel danach vernichten."));
}

/** Zettel für Eltern drucken – wie die Zugangszettel der Konten (#druck, konten.js räumt bei „afterprint“ auf). */
function etZettelDrucken(c) {
  el("druck").replaceChildren(etZettelArtikel(c));
  document.body.classList.add("druckt");
  window.print();
}

async function etKopieren(text) {
  try {
    await navigator.clipboard.writeText(text);
    toast("Kopiert.");
  } catch {
    toast("Kopieren ging nicht – bitte von Hand abschreiben.");
  }
}

function etDialogZu() {
  et.zugangNr++;
  et.zugang = null;   // Code und Startpasswort aus dem Arbeitsspeicher
  el("etDialogInhalt").replaceChildren();
  el("etDialogWer").textContent = "";
  dialogZu(el("etDialog"));
}

// ---------------------------------------------------------------------
//  KZ (448–453): Elterncodes für eine ganze Klasse bzw. Stufe
// ---------------------------------------------------------------------

const ec = {
  gruppen: null,      // Antwort api/eltern/sammelcodes/gruppen
  gruppe: "",
  ersetzen: false,    // 449: offene Codes ersetzen
  frei: false,        // 450: auch Kinder mit freiem Platz
  vorschau: null,     // Antwort der Vorschau
  ergebnis: null,     // Antwort des Erzeugens (enthält die Codes!)
  gedruckt: false,
  nr: 0,
  sendet: false,
};

const ecCodesOffen = () => !!(ec.ergebnis && ec.ergebnis.erzeugt > 0 && !ec.gedruckt);

function ecLeeren() {
  ec.nr++;
  Object.assign(ec, { gruppen: null, gruppe: "", ersetzen: false, frei: false, vorschau: null, ergebnis: null, gedruckt: false,
    sendet: false });
  el("ecInhalt").replaceChildren();
  fehlerIn("ecFehler", "");
}

/** Dialog öffnen; gruppe = vorgewählte Klasse bzw. Stufe (sonst die erste bzw. einzige). */
async function ecOeffnen(gruppe = "") {
  ecLeeren();
  el("ecTitel").textContent = "Elterncodes für eine Klasse";
  el("ecInhalt").replaceChildren(h("p", { class: "such-info" }, "Wird geladen …"));
  dialogAuf(el("ecDialog"));
  const nr = ec.nr;
  try {
    const d = await senden("GET", "api/eltern/sammelcodes/gruppen");
    if (nr !== ec.nr) return;
    ec.gruppen = d;
    const liste = d.gruppen || [];
    ec.gruppe = liste.some((g) => g.gruppe === gruppe) ? gruppe : liste.length ? liste[0].gruppe : "";
    ecZeigen();
    if (ec.gruppe) await ecVorschau();
  } catch (f) {
    if (nr !== ec.nr) return;
    const t = aktionsFehler(f);
    if (t === null) { ecSchliessen(true); return; }
    el("ecInhalt").replaceChildren();
    fehlerIn("ecFehler", t);
  }
}

async function ecVorschau() {
  if (!ec.gruppe) return;
  const nr = ++ec.nr;
  ec.vorschau = null;
  fehlerIn("ecFehler", "");
  ecZeigen(true);
  try {
    const d = await senden("POST", "api/eltern/sammelcodes",
      { gruppe: ec.gruppe, offeneErsetzen: ec.ersetzen, freienPlatz: ec.frei, nur: null, erzeugen: false });
    if (nr !== ec.nr) return;
    ec.vorschau = d;
    ecZeigen();
  } catch (f) {
    if (nr !== ec.nr) return;
    const t = aktionsFehler(f);
    if (t === null) { ecSchliessen(true); return; }
    ecZeigen();
    fehlerIn("ecFehler", t);
  }
}

const EC_ZEIT = (iso) => (iso ? etDatum(iso) : "");

function ecZeigen(laedt = false) {
  const d = ec.gruppen;
  if (!d) return;
  if (ec.ergebnis) { ecErgebnisZeigen(); return; }
  const admin = !!state.anmeldung && state.anmeldung.rolle === "Admin";
  const liste = d.gruppen || [];
  const teile = [];
  if (!liste.length) {
    teile.push(h("p", { class: "kd-hinweis" }, "Es gibt keine Klasse bzw. Stufe, für die du Elterncodes ausgeben kannst."));
    el("ecInhalt").replaceChildren(...teile);
    return;
  }
  const wahl = h("select", { id: "ecGruppe", class: "eingabe", disabled: ec.sendet,
    onchange: (e) => { ec.gruppe = e.target.value; ecVorschau(); } },
  liste.map((g) => h("option", { value: g.gruppe, selected: g.gruppe === ec.gruppe },
    `${g.gruppe} – ${g.ohneElternkonto} von ${g.schueler} ohne Elternkonto`)));
  teile.push(h("label", { class: "feld", for: "ecGruppe" }, "Klasse bzw. Stufe"), wahl);
  const haken = (id, an, text, setzen) => h("label", { class: "schalter gross" },
    h("input", { type: "checkbox", id, checked: an, disabled: ec.sendet, onchange: (e) => { setzen(e.target.checked); ecVorschau(); } }),
    h("span", null, text));
  teile.push(
    haken("ecErsetzen", ec.ersetzen, "Offene Codes ersetzen (der bisherige Code gilt dann nicht mehr)", (v) => { ec.ersetzen = v; }),
    haken("ecFrei", ec.frei, `Auch Kinder, die schon ein Elternkonto haben (z. B. für den zweiten Elternteil; höchstens ` +
      `${d.hoechstens} je Kind)`, (v) => { ec.frei = v; }));
  teile.push(h("p", { class: "kleingedruckt ohne-einzug" },
    `Neue Codes gelten bis ${EC_ZEIT(d.letzterTag)} (${d.codeTage} ${d.codeTage === 1 ? "Tag" : "Tage"}) und je nur einmal. ` +
    (admin ? "Ändern: Einstellungen → Eltern („Code gültig“)."
      : "Längere Gültigkeit (z. B. für einen Elternabend) stellt der Admin unter Einstellungen → Eltern ein.")));

  const v = ec.vorschau;
  if (laedt || !v) {
    teile.push(h("p", { class: "such-info", role: "status" }, laedt ? "Vorschau wird berechnet …" : ""));
    el("ecInhalt").replaceChildren(...teile);
    return;
  }
  // Zahl je Grund
  const gruende = new Map();
  for (const z of v.zeilen) if (z.status === "uebersprungen") gruende.set(z.grund, (gruende.get(z.grund) || 0) + 1);
  teile.push(h("p", { class: "sammel-info", role: "status" },
    `${v.codes} ${v.codes === 1 ? "Kind bekommt" : "Kinder bekommen"} einen Code` +
    (v.uebersprungen ? ` · ${v.uebersprungen} übersprungen` : "")));
  if (gruende.size)
    teile.push(h("ul", { class: "ec-gruende kleingedruckt ohne-einzug" },
      [...gruende].map(([g, n]) => h("li", null, `${n} × ${g}`))));
  teile.push(h("div", { class: "tabelle-huelle" }, h("table", { class: "tabelle ec-tabelle" },
    h("thead", null, h("tr", null,
      h("th", { scope: "col", class: "spalte-wahl" }, h("span", { class: "vh" }, "Code erzeugen")),
      h("th", { scope: "col" }, "Name"),
      h("th", { scope: "col" }, "Status"))),
    h("tbody", { id: "ecZeilen" }, v.zeilen.map((z) => h("tr", { class: z.status === "code" ? "z-neu" : "z-vorhanden" },
      h("td", { class: "spalte-wahl" }, z.status === "code"
        ? h("input", { type: "checkbox", checked: true, value: String(z.schuelerId), disabled: ec.sendet,
          "aria-label": `Code für die Eltern von ${z.vorname} ${z.nachname}`, onchange: ecZaehlen })
        : null),
      h("td", null, `${z.nachname}, ${z.vorname}`, z.klasse ? h("span", { class: "t-klasse" }, " " + z.klasse) : null,
        h("span", { class: "ec-unter" }, `Elternkonten: ${z.verknuepft} von ${v.hoechstens}`)),
      h("td", null, z.status === "code"
        ? (z.offenBis ? `neuer Code (offener bis ${EC_ZEIT(z.offenBis)} wird ungültig)` : "bekommt einen Code")
        : z.grund || "übersprungen")))))));
  const knopf = h("button", { id: "ecErzeugen", class: "hauptknopf", type: "button", disabled: ec.sendet,
    onclick: (ev) => bestaetigen(ev.currentTarget, `${ecGewaehlt().length} Codes erzeugen? Nochmal tippen`, ecErzeugen) }, "");
  teile.push(h("div", { class: "knopfreihe" }, knopf));
  teile.push(h("p", { class: "kleingedruckt ohne-einzug" }, "Codes nur an Sorgeberechtigte geben. Sie erscheinen nur nach " +
    "dem Erzeugen – dann gleich die Zettel drucken (vier je A4-Seite; „Als PDF speichern“ im Druckdialog geht auch)."));
  el("ecInhalt").replaceChildren(...teile);
  ecZaehlen();
}

const ecGewaehlt = () => [...document.querySelectorAll("#ecZeilen input:checked")].map((i) => Number(i.value));

function ecZaehlen() {
  const k = el("ecErzeugen");
  if (!k) return;
  const n = ecGewaehlt().length;
  k.disabled = n === 0 || ec.sendet;
  if (k.dataset.bestaetigt === "1") { delete k.dataset.bestaetigt; k.classList.remove("warnung"); }   // Auswahl geändert: neu fragen
  k.textContent = n === 1 ? "1 Code erzeugen" : `${n} Codes erzeugen`;
}

async function ecErzeugen() {
  const nur = ecGewaehlt();
  if (!nur.length || ec.sendet) return;
  ec.sendet = true;
  const nr = ++ec.nr;
  fehlerIn("ecFehler", "");
  const k = el("ecErzeugen");
  if (k) { k.disabled = true; k.textContent = "Erzeuge Codes …"; }
  try {
    const d = await senden("POST", "api/eltern/sammelcodes",
      { gruppe: ec.gruppe, offeneErsetzen: ec.ersetzen, freienPlatz: ec.frei, nur, erzeugen: true });
    if (nr !== ec.nr) return;
    ec.ergebnis = d;
    ec.gedruckt = false;
    ec.vorschau = null;
    ec.sendet = false;
    ecZeigen();
  } catch (f) {
    if (nr !== ec.nr) return;
    ec.sendet = false;
    const t = aktionsFehler(f);
    if (t === null) { ecSchliessen(true); return; }
    fehlerIn("ecFehler", t);
    await ecVorschau();   // Stand neu rechnen (z. B. inzwischen ein Code erzeugt)
  }
}

function ecErgebnisZeigen() {
  const d = ec.ergebnis;
  const codes = d.zeilen.filter((z) => z.status === "erzeugt");
  el("ecTitel").textContent = `Elterncodes ${d.gruppe}`;
  const teile = [
    h("p", { class: "hinweis", role: "status" }, d.meldung || `${codes.length} Codes erzeugt.`),
    h("div", { class: "knopfreihe" },
      h("button", { class: "hauptknopf", type: "button", onclick: ecDrucken },
        codes.length === 1 ? "Zettel drucken (1)" : `Zettel drucken (${codes.length})`)),
    h("p", { class: "kleingedruckt ohne-einzug" }, ec.gedruckt
      ? "Gedruckt. Die Codes verschwinden, sobald du den Dialog schließt."
      : "Die Codes stehen nur hier – bitte vor dem Schließen drucken. Vier Zettel je A4-Seite, an den Linien ausschneiden."),
    h("ul", { class: "k-liste ec-liste" }, codes.map((z) => h("li", { class: "k-zeile nur-lesen" },
      h("span", { class: "k-oben" }, h("span", { class: "k-name" }, `${z.nachname}, ${z.vorname}`),
        z.klasse ? h("span", { class: "t-klasse" }, " " + z.klasse) : null),
      h("span", { class: "k-unten" }, z.grund ? z.grund : "neuer Code")))),
  ];
  if (d.uebersprungen)
    teile.push(h("p", { class: "kleingedruckt ohne-einzug" },
      `${d.uebersprungen} ${d.uebersprungen === 1 ? "Kind bekam" : "Kinder bekamen"} keinen Code (siehe Vorschau).`));
  el("ecInhalt").replaceChildren(...teile);
}

/** Vier Zettel je A4-Seite (KZ 451) – #druck, aufgeräumt bei „afterprint“ (konten.js). */
function ecDrucken() {
  const d = ec.ergebnis;
  if (!d) return;
  const zettel = d.zeilen.filter((z) => z.status === "erzeugt")
    .map((z) => etZettelArtikel({ ...z, letzterTag: d.letzterTag, schule: d.schule, app: d.app }));
  if (!zettel.length) return;
  const seiten = [];
  for (let i = 0; i < zettel.length; i += 4) seiten.push(h("div", { class: "ec-seite" }, zettel.slice(i, i + 4)));
  el("druck").replaceChildren(...seiten);
  ec.gedruckt = true;
  document.body.classList.add("druckt");
  window.print();
  ecErgebnisZeigen();
}

/** Schließen – mit Rückfrage, solange erzeugte Codes nicht gedruckt sind (ohne = nach Abmeldung bzw. Fehler). */
function ecSchliessen(ohneRueckfrage = false) {
  if (!ohneRueckfrage && ecCodesOffen() && !window.confirm("Die Codes wurden noch nicht gedruckt. Sie sind danach nicht " +
    "mehr abrufbar (nur durch neue Codes). Trotzdem schließen?")) return;
  ecLeeren();
  dialogZu(el("ecDialog"));
}

// ---------------------------------------------------------------------
//  Start
// ---------------------------------------------------------------------

function elternInit() {
  el("etKind").addEventListener("change", (e) => etKindWechseln(Number(e.target.value)));
  el("etKindKnopf").addEventListener("click", etKindDialogOeffnen);
  el("etKindForm").addEventListener("submit", etKindSenden);
  el("etKindAbbrechen").addEventListener("click", () => dialogZu(el("etKindDialog")));
  hintergrundSchliesst(el("etKindDialog"), () => dialogZu(el("etKindDialog")));
  el("etEinrichtenLink").addEventListener("click", etEinrichtenZeigen);
  el("etEinrichtenForm").addEventListener("submit", etEinrichtenSenden);
  el("etEZurueck").addEventListener("click", () => {
    etEinrichtenSchliessen();
    el("anmeldeForm").hidden = false;
    zeigeAnmeldeForm("");
  });
  el("etEZeigen").addEventListener("click", () => {
    const f = el("etEPasswort");
    const zeigen = f.type === "password";
    f.type = zeigen ? "text" : "password";
    el("etEZeigen").textContent = zeigen ? "Verbergen" : "Anzeigen";
    el("etEZeigen").setAttribute("aria-pressed", String(zeigen));
    f.focus();
  });
  // P7b-2: Schülerkonto – Krank melden, Meine Eltern
  el("krKnopf").addEventListener("click", krankOeffnen);
  el("krZurueck").addEventListener("click", krankVerlassen);
  el("elIchKnopf").addEventListener("click", elIchOeffnen);
  el("elIchSpeichern").addEventListener("click", elIchSpeichern);
  el("elIchZu").addEventListener("click", () => dialogZu(el("elIchDialog")));
  el("elIchDialog").addEventListener("close", () => { kr.ich = null; el("elIchKonten").replaceChildren(); });
  hintergrundSchliesst(el("elIchDialog"), () => dialogZu(el("elIchDialog")));
  el("etDialogZu").addEventListener("click", etDialogZu);
  // KZ (448–453): Elterncodes für eine ganze Klasse bzw. Stufe
  el("ecZu").addEventListener("click", () => ecSchliessen());
  el("ecDialog").addEventListener("cancel", (e) => { e.preventDefault(); ecSchliessen(); });   // Esc
  el("ecDialog").addEventListener("close", ecLeeren);   // auch beim Abmelden (alleDialogeZu)
  hintergrundSchliesst(el("ecDialog"), () => ecSchliessen());
  window.addEventListener("beforeunload", (e) => { if (ecCodesOffen()) { e.preventDefault(); e.returnValue = ""; } });
  el("etDialog").addEventListener("close", () => { et.zugang = null; el("etDialogInhalt").replaceChildren(); });
  hintergrundSchliesst(el("etDialog"), etDialogZu);
}
