"use strict";
// The Messiah window. Everything shown comes from the guard through the window (chrome.webview);
// opened in an ordinary browser it shows made-up sample data, so the screens can be looked at.

const native = window.chrome && window.chrome.webview;
let lang = new URLSearchParams(location.search).get("lang") || (/^bg/i.test(navigator.language) ? "bg" : "en"); // the window tells its own below
let current = "status";
let windowShown = true;
let look = "picture", Home = Table; // or "menu" and Board: chosen in Settings (useLook)
let status = null;
const pending = new Map();
let nextId = 0;

// --- Words ------------------------------------------------------------------------------------------

function t(key, vars) {
  let s = (DICT[lang] && DICT[lang][key]) || DICT.bg[key] || key;
  for (const k in vars || {}) s = s.replace("{" + k + "}", vars[k]);
  return s;
}

function applyWords() {
  document.documentElement.lang = lang;
  document.querySelectorAll("[data-t]").forEach(el => { el.textContent = t(el.dataset.t); });
  document.querySelectorAll("[data-t-label]").forEach(el => { el.setAttribute("aria-label", t(el.dataset.tLabel)); el.title = t(el.dataset.tLabel); });
  document.querySelectorAll("[data-t-placeholder]").forEach(el => { el.placeholder = t(el.dataset.tPlaceholder); });
}

// --- Talking to the guard ---------------------------------------------------------------------------

// ?live: the check before a release serves these pages next to the real guard code (Messiah.Core.exe ui-check).
const live = !native && /[?&]live/.test(location.search);

function call(op, args) {
  if (live && !/^(app|ai)\./.test(op))
    return fetch("/call", { method: "POST", body: JSON.stringify({ op, args: args || {}, lang }) })
      .then(r => r.json()).then(r => { if (!r.ok) throw new Error(r.error); return r.data; });
  if (!native) return Demo.call(op, args || {});
  return new Promise((resolve, reject) => {
    const id = ++nextId;
    pending.set(id, { resolve, reject });
    native.postMessage(JSON.stringify({ id, op, args: args || {} }));
  });
}

if (native) {
  native.addEventListener("message", e => {
    let msg;
    try { msg = JSON.parse(e.data); } catch { return; }
    if (msg.type === "reply") {
      const p = pending.get(msg.id);
      if (!p) return;
      pending.delete(msg.id);
      if (msg.ok) p.resolve(msg.data);
      else {
        if (msg.offline) setOffline(true);
        p.reject(new Error(msg.error || "?"));
      }
    } else if (msg.type === "step") {
      talkStep(msg.what);
    } else if (msg.type === "live") {
      talkLive(msg.live);
    } else if (msg.type === "changed") {
      refresh(true);
    } else if (msg.type === "open") {
      openSignal(msg.id);
    } else if (msg.type === "shown") {
      windowShown = msg.on;
      Home.shown = msg.on && !Sheet.open;
    } else if (msg.type === "openUpdate") {
      show("settings", { tab: "update" });
    } else if (msg.type === "offline") {
      setOffline(true);
    }
  });
}

function setOffline(on) {
  document.getElementById("offline").hidden = !on;
}

// --- Small helpers -------------------------------------------------------------------------------

function el(tag, attrs, ...kids) {
  const e = document.createElement(tag);
  for (const k in attrs || {}) {
    const v = attrs[k];
    if (v == null || v === false) continue;
    if (k === "class") e.className = v;
    else if (k.startsWith("on")) e.addEventListener(k.slice(2), v);
    else if (k === "text") e.textContent = v;
    else e.setAttribute(k, v === true ? "" : v);
  }
  for (const kid of kids.flat()) {
    if (kid == null || kid === false) continue;
    e.append(kid instanceof Node ? kid : document.createTextNode(String(kid)));
  }
  return e;
}

// A button with a picture in front of its words.
/// The rest of an explanation (key.more in i18n.js), for those who want it.
function moreOf(key) {
  return DICT.bg[key + ".more"] ? el("details", { class: "help" }, el("summary", { text: t("more.know") }), el("p", { text: t(key + ".more") })) : "";
}

function btn(cls, ico, label, onclick) {
  return el("button", { class: "btn" + (cls ? " " + cls : ""), onclick }, icon(ico), label);
}

function kb(bytes) {
  if (!bytes) return "0 KB";
  if (bytes >= 1073741824) return (bytes / 1073741824).toFixed(1) + " GB";
  if (bytes >= 1048576) return (bytes / 1048576).toFixed(1) + " MB";
  return Math.max(1, Math.round(bytes / 1024)) + " KB";
}

function when(iso) {
  if (!iso) return "";
  const d = new Date(iso), now = new Date();
  const min = Math.round((now - d) / 60000);
  const hm = d.toLocaleTimeString(lang === "en" ? "en-GB" : "bg-BG", { hour: "2-digit", minute: "2-digit" });
  if (min < 1) return t("time.now");
  if (min < 60) return t("time.min", { n: min });
  if (d.toDateString() === now.toDateString()) return t("time.today", { t: hm });
  const y = new Date(now); y.setDate(now.getDate() - 1);
  if (d.toDateString() === y.toDateString()) return t("time.yesterday", { t: hm });
  return d.toLocaleDateString(lang === "en" ? "en-GB" : "bg-BG", { day: "numeric", month: "short" }) + " " + hm;
}

function day(iso) {
  return iso ? new Date(iso).toLocaleDateString(lang === "en" ? "en-GB" : "bg-BG", { day: "numeric", month: "long" }) : "";
}

let toastTimer;
function toast(text, bad) {
  if (bad && Check.on) Check.errors.push(Check.step + ": " + text);
  const box = document.getElementById("toast");
  box.textContent = text;
  box.className = "toast" + (bad ? " bad" : "");
  box.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { box.hidden = true; }, 4000);
}

function fail(e) { toast(t("error", { e: e.message || e }), true); }

/** A yes/no question in the window's own style. */
function ask(text, yes) {
  return new Promise(resolve => {
    const scrim = el("div", { class: "modal-scrim" });
    const done = v => { scrim.remove(); resolve(v); };
    scrim.append(el("div", { class: "modal", role: "dialog" },
      el("p", { text }),
      el("div", { class: "row end" },
        el("button", { class: "btn", text: t("act.close"), onclick: () => done(false) }),
        el("button", { class: "btn primary", text: yes, onclick: () => done(true) }))));
    document.body.append(scrim);
    scrim.querySelector(".primary").focus();
  });
}

/** Asks for a short text. Null when closed without saving. */
function askText(text, value, yes) {
  return new Promise(resolve => {
    const scrim = el("div", { class: "modal-scrim" });
    const input = el("input", { type: "text", maxlength: "40", "aria-label": text });
    input.value = value || "";
    const done = v => { scrim.remove(); resolve(v); };
    input.addEventListener("keydown", e => { if (e.key === "Enter") done(input.value); else if (e.key === "Escape") done(null); });
    scrim.append(el("div", { class: "modal", role: "dialog" },
      el("p", { text }), input,
      el("div", { class: "row end" },
        el("button", { class: "btn", text: t("act.close"), onclick: () => done(null) }),
        el("button", { class: "btn primary", text: yes, onclick: () => done(input.value) }))));
    document.body.append(scrim);
    input.select();
  });
}

function sevClass(s) { return s.learned ? "learned" : ["gray", "yellow", "red"][s.severity] || "gray"; }
function sevLabel(s) { return s.learned ? t("sev.learned") : t("sev." + s.severity); }

// --- Drawer ----------------------------------------------------------------------------------------------

function openDrawer(content) {
  const d = document.getElementById("drawer");
  d.replaceChildren(el("button", { class: "drawer-close", "aria-label": t("act.close"), onclick: closeDrawer, text: "×" }), content);
  d.hidden = false;
  document.getElementById("scrim").hidden = false;
  d.scrollTop = 0;
}

function closeDrawer() {
  document.getElementById("drawer").hidden = true;
  document.getElementById("scrim").hidden = true;
}

document.getElementById("scrim").addEventListener("click", closeDrawer);
document.addEventListener("keydown", e => { if (e.key === "Escape") closeDrawer(); });

// --- Navigation -------------------------------------------------------------------------------------------

const views = { status: viewStatus, signals: viewSignals, programs: viewPrograms, ai: viewAi, traffic: viewTraffic, load: viewLoad, devices: viewDevices, startup: viewStartup, settings: viewSettings, search: viewSearch, overview: statusRest, sites: viewSites };

// Where the lists scroll.
const listBox = () => look === "menu" ? document.querySelector("main") : document.getElementById("sheet-body");

/** In the look of one picture, that stays under everything; every other page is a list that slides over it (find.js). */
function show(name, opts) {
  if (look === "menu") return Menu.show(name === "overview" ? "status" : name, opts);
  if (name !== "status") return Sheet.show(name, opts);
  Sheet.close();
  return Home.now ? Promise.resolve() : showHome();
}

let homeJob = null;
function showHome() {
  if (look === "menu") return show("status");
  const box = document.getElementById("view"), page = el("div");
  box.replaceChildren(page);
  box.className = "v-status";
  return homeJob = viewStatus(page).catch(fail);
}

async function refresh(fromGuard) {
  if (!document.getElementById("badge")) return; // the look is still being chosen
  await loadStatus();
  if (look === "menu") return Menu.refresh(fromGuard);
  if (!Home.now) return showHome(); // the guard is back
  Home.now.refresh();
  // Lists are refreshed in place; Settings would lose what you are doing.
  if (fromGuard && current === "signals") show(current, signalOpts);
}

async function loadStatus() {
  try {
    status = await call("status");
    setOffline(false);
  } catch (e) {
    status = null;
    return;
  }
  const n = status.red + status.yellow;
  const badge = document.getElementById("badge");
  if (!badge) return;
  badge.hidden = n === 0;
  badge.textContent = n;
  badge.className = "badge" + (status.red ? " red" : "");
  showUpdate();
}

/// Under the headline: the usual work of the AI tools is not in the number, but one press away.
function withUsual(box, text) {
  const n = (status && status.usual) || 0, more = n ? t(n === 1 ? "status.usual1" : "status.usual", { n }) : "";
  if (box.textContent === text + " " + more) return;
  box.replaceChildren(text + " ", n ? el("button", { class: "live-link usual", text: more, onclick: () => { signalOpts = { filter: "important" }; show("signals", signalOpts); } }) : "");
}

/// A new version: a quiet strip on the start page and a dot by Settings, until it is installed. "Later" hides the
/// strip until tomorrow; the dot stays.
const laterMark = v => v + " " + new Date().toDateString();
function showUpdate() {
  const v = status && status.update, dot = document.getElementById("new-dot"), strip = document.querySelector(".update-strip");
  dot.hidden = !v;
  dot.title = v ? t("update.is", { v }) : "";
  if (!strip) return;
  let later = null;
  try { later = localStorage.getItem("updateLater"); } catch { }
  strip.hidden = !v || later === laterMark(v);
  strip.replaceChildren(...(strip.hidden ? [] : [icon("download"), el("span", { text: t("update.is", { v }) }),
    el("button", { class: "btn", text: t("update.look"), onclick: () => show("settings", { tab: "update" }) }),
    el("button", { class: "btn quiet", text: t("update.later"), onclick: () => { try { localStorage.setItem("updateLater", laterMark(v)); } catch { } strip.hidden = true; } })]));
}

// --- Status ------------------------------------------------------------------------------------------------

async function viewStatus(box) {
  await loadStatus();
  if (!box.isConnected) return; // something else was opened meanwhile
  const s = status;
  if (!s) {
    box.append(el("div", { class: "hero off" }, el("h1", { text: t("offline.title") }), el("p", { text: t("offline.text") })));
    return;
  }
  box.append(el("div", { class: "update-strip", role: "status", hidden: true }));
  showUpdate();
  if (look === "menu" && lookIsNew()) box.append(newLookStrip());
  const home = Home.open(box);
  if (look === "menu") { const rest = el("div"); box.append(rest); statusRest(rest); }
  await home.ready;
}

/** How the guard is, the report and the last important signals. */
async function statusRest(place) {
  const s = status, box = document.createDocumentFragment();
  box.append(el("div", { class: "cards" },
    card("eye", t("card.watch"), s.watching ? t("card.watch.on") : t("card.watch.off"), s.lost > 0 ? t("card.watch.lost", { n: s.lost }) : null, s.watching ? "" : "bad"),
    card("folderLock", t("card.guards"), s.guards || t("card.guards.none"), s.guardsPaused ? t("card.guards.paused", { n: s.guardsPaused }) : null, s.guardsPaused ? "warn" : "", () => show("settings", { tab: "guards" })),
    card("ban", t("card.measures"), s.measures || t("card.measures.none"), null, "", () => show("settings", { tab: "measures" })),
    card("toggle", t("card.rulesOff"), s.rulesOff || t("card.rulesOff.none"), null, s.rulesOff ? "warn" : "", () => show("settings", { tab: "rules" }))));

  const mine = sitesNow((await call("sites")).sites);
  box.querySelector(".cards").append(card("globe", t("sites.title"), mine.text, null, mine.wait ? "warn" : "", () => show("sites")));

  if (s.problems && s.problems.length) {
    box.append(el("h2", { text: t("status.problems") }),
      el("ul", { class: "problems" }, s.problems.map(p => el("li", { text: p.error }))));
  }

  const report = el("section", { class: "report" });
  box.append(report);
  showReport(report);

  const list = await call("signals", { limit: 6, min: 1 });
  box.append(el("section", { class: "recent" }, el("h2", { text: t("status.recent") }), list.length ? signalList(list) : el("p", { class: "muted", text: t("status.none") })));
  place.className = "status-rest";
  place.replaceChildren(box);
}

// --- The report: what happened over a period, sorted into important, worth a look and noise -------------------

let reportHours = 12;

async function showReport(box) {
  const chip = h => el("button", { class: "chip" + (reportHours === h ? " on" : ""), text: t("report.h" + h),
    onclick: () => { reportHours = h; box.replaceChildren(); showReport(box); } });
  box.append(el("div", { class: "report-head" },
    el("h2", null, icon("history"), t("report.title")),
    el("div", { class: "row" }, chip(12), chip(24), chip(168)),
    el("span", { class: "grow" }),
    btn("ai", "sparkle", t("report.ask"), () => openAdvisor({ report: reportHours }, t("report.askTitle", { h: t("report.h" + reportHours) })))));
  let r;
  try { r = await call("report", { hours: reportHours }); } catch (e) { box.append(el("p", { class: "bad", text: e.message })); return; }
  const levels = ["important", "check", "noise"];
  const by = Object.fromEntries(levels.map(l => [l, r.groups.filter(g => g.level === l)]));
  box.append(el("p", { class: "muted", text: r.total === 0 ? t("report.empty") :
    t("report.summary", { n: r.total, i: by.important.length, c: by.check.length, q: by.noise.reduce((a, g) => a + g.count, 0) }) +
    (r.quiet ? " " + t("report.quiet", { a: hm(r.quiet.from), b: hm(r.quiet.to) }) : "") }));
  for (const level of levels) {
    const groups = by[level];
    if (!groups.length) continue;
    const list = el("ul", { class: "report-list " + level }, groups.map(g =>
      el("li", null, el("button", { class: "signal " + (g.severity === 2 ? "red" : g.severity === 1 ? "yellow" : "gray"), onclick: () => openSignal(g.id) },
        el("span", { class: "kind" }, kindIcon(g.kind)),
        el("span", { class: "r-body" },
          el("span", { class: "s-title", text: g.title + (g.count > 1 ? "  ×" + g.count : "") }),
          el("span", { class: "muted small", text: g.verdict })),
        el("time", { text: g.count > 1 && hm(g.first) !== hm(g.last) ? hm(g.first) + "–" + hm(g.last) : when(g.last) })))));
    if (level === "noise") box.append(el("details", null, el("summary", { text: t("report.noise", { n: groups.length }) }), list));
    else box.append(el("h3", { text: t("report." + level) }), list);
  }
}

function hm(iso) { return new Date(iso).toLocaleTimeString(lang === "en" ? "en-GB" : "bg-BG", { hour: "2-digit", minute: "2-digit" }); }

function card(ico, title, value, note, cls, onclick) {
  return el(onclick ? "button" : "div", { class: "card " + (cls || ""), onclick },
    el("span", { class: "card-title" }, icon(ico), title),
    el("strong", { text: value }),
    note && el("span", { class: "muted small", text: note }));
}

function shield(state) {
  const svg = document.createElementNS("http://www.w3.org/2000/svg", "svg");
  svg.setAttribute("viewBox", "0 0 32 32");
  svg.innerHTML = '<path class="s" d="M16 2 28 6v9c0 8-6 13-12 15C10 28 4 23 4 15V6z"/>' +
    (state === "ok" ? '<path class="m" d="M10 16l4.5 4.5L22 11"/>' : '<path class="m" d="M16 9v9"/><circle class="d" cx="16" cy="23" r="1.6"/>');
  return svg;
}

// --- Signals -----------------------------------------------------------------------------------------------

let signalOpts = { filter: "important" };

async function viewSignals(box, opts) {
  signalOpts = Object.assign({ filter: "important", learned: false }, signalOpts, opts);
  const o = signalOpts;
  const chip = (f, label) => el("button", { class: "chip" + (o.filter === f ? " on" : ""), text: label, onclick: () => show("signals", { filter: f }) });
  box.append(el("div", { class: "toolbar" },
    chip("important", t("signals.important")), chip("all", t("signals.all")), chip("red", t("signals.red")),
    el("label", { class: "check" }, el("input", { type: "checkbox", checked: o.learned, onchange: e => show("signals", { learned: e.target.checked }) }), t("signals.learned")),
    el("span", { class: "grow" }),
    el("label", { class: "day-jump", title: t("signals.dayHint") }, icon("history"),
      el("input", { type: "date", value: o.day || "", max: isoDay(new Date()), onchange: e => show("signals", { day: e.target.value || "" }) })),
    o.day ? el("button", { class: "chip on", text: t("signals.dayClear"), onclick: () => show("signals", { day: "" }) }) : null,
    el("button", { class: "btn quiet", text: t("signals.ackAll"), onclick: async () => { await call("ack", { id: 0 }); refresh(true); } })));

  const min = o.filter === "red" ? 2 : o.filter === "important" ? 1 : 0;
  const holder = el("div");
  box.append(holder);
  let before = 0;
  const days = { last: "" };
  // A chosen day shows that day and what came before it: the list starts at the end of that day.
  const until = o.day ? new Date(new Date(o.day + "T00:00:00").getTime() + 86400000).toISOString() : "";
  const more = async () => {
    const rows = await call("signals", { limit: 60, min, learned: o.learned, before, until });
    if (!rows.length && !before) { holder.append(el("p", { class: "muted", text: t("signals.empty") })); return; }
    holder.querySelector(".more")?.remove();
    holder.append(signalList(rows, days));
    if (rows.length === 60) {
      before = rows[rows.length - 1].id;
      holder.append(el("button", { class: "btn quiet more", text: t("signals.more"), onclick: more }));
    }
  };
  await more();
  if (o.open) { const id = o.open; delete o.open; openSignal(id); }
}

// Jobs opened in the list stay open when it is drawn again: known by any of their signals, since a job goes on.
const openJobs = new Set();

/// The signals of one AI job in one frame: how many they are, what is worth a look (always in sight), and the rest when opened.
class JobRow {
  constructor(line) {
    this.all = []; this.line = line;
    this.head = el("button", { class: "job-head", onclick: () => this.toggle() });
    this.look = el("ul"); this.rest = el("ul", { class: "job-rest" });
    this.el = el("li", { class: "job" }, this.head, this.look, this.rest);
  }
  // A pause of half an hour ends a job; so does midnight.
  static fits(j, s) { const a = new Date(j.all[j.all.length - 1].ts), b = new Date(s.ts); return a - b < 1800000 && a.toDateString() === b.toDateString(); }
  add(s) { this.all.push(s); }
  /// The same thing again and again is one line with a number; opened, every signal is there.
  worth() {
    const same = new Map();
    for (const s of this.all) if (s.look) { const k = s.same || s.kind + "|" + s.title, had = same.get(k); had ? had.n++ : same.set(k, { s, n: 1 }); }
    return [...same.values()];
  }
  draw() {
    const open = this.open, j = this.all[0].job, count = v => this.all.filter(s => s.severity === v && !s.learned).length, worth = this.worth();
    const parts = [[2, "red"], [1, "yellow"], [0, "gray"]].map(([v, c]) => [count(v), c]).filter(([n]) => n).map(([n, c]) => el("span", { class: "job-n " + c, text: t("jobs." + c, { n }) }));
    this.head.replaceChildren(el("span", { class: "kind" }, icon("sparkle")),
      el("span", { class: "r-body" }, el("span", { class: "s-title", text: j.project ? t("jobs.title", { name: j.name, project: j.project }) : j.name }),
        el("span", { class: "job-sum" }, el("span", { text: t("jobs.count", { n: this.all.length }) }), parts, el("span", { class: worth.length ? "job-look" : "muted", text: worth.length ? t(worth.length === 1 ? "jobs.look.one" : "jobs.look", { n: worth.length }) : t("jobs.calm") }))),
      el("time", { text: hm(this.all[this.all.length - 1].ts) + " – " + hm(this.all[0].ts) }), el("span", { class: "job-more", text: t(open ? "jobs.close" : "jobs.open") }));
    this.head.setAttribute("aria-expanded", open);
    this.el.classList.toggle("open", open);
    this.el.classList.toggle("unread", this.all.some(s => !s.acked));
    this.look.replaceChildren(...(open ? [] : worth.map(w => this.line(w.s, [w.s.look === "first" && t("jobs.first"), w.n > 1 && "×" + w.n].filter(Boolean).join(" · ")))));
    this.rest.replaceChildren(...(open ? this.all.map(s => this.line(s, s.look === "first" ? t("jobs.first") : "")) : []));
  }
  get open() { return this.all.some(s => openJobs.has(s.id)); }
  async toggle() {
    const open = !this.open;
    if (open) openJobs.add(this.all[0].id); else this.all.forEach(s => openJobs.delete(s.id));
    this.draw();
    // Opened is seen, except what is worth a look: that is seen when it is opened itself.
    const ids = this.all.filter(s => !s.acked && !s.look).map(s => s.id);
    if (open && ids.length) { await call("ack", { ids }); this.all.forEach(s => { if (ids.includes(s.id)) s.acked = 1; }); }
  }
}

// days: pass an object to get a heading whenever the day changes ({ last } carries over between pages, and so do the AI jobs).
function signalList(rows, days) {
  const items = [], ctx = days || {}, jobs = ctx.jobs = ctx.jobs || new Map(), touched = new Set();
  const line = (s, note) => el("li", null, el("button", { class: "signal " + sevClass(s) + (s.acked || s.learned ? "" : " unread"), onclick: () => openSignal(s.id) },
    el("span", { class: "kind" }, kindIcon(s.kind)),
    el("span", { class: "s-title" }, s.title, note && el("span", { class: "job-note", text: note })),
    el("span", { class: "s-proc", text: s.process || "" }),
    el("time", { text: days ? hm(s.ts) : when(s.ts) })));
  // Which signals go together is known first: a job of one or two is no row of its own.
  const of = new Map();
  for (const s of rows) {
    if (!s.job || s.learned) continue;
    let j = jobs.get(s.job.key);
    if (!j || !JobRow.fits(j, s)) jobs.set(s.job.key, j = new JobRow(line));
    j.add(s); of.set(s, j);
  }
  for (const s of rows) {
    const j = of.get(s);
    if (j && (j.placed || j.all.length > 2)) {
      touched.add(j);
      if (j.placed) continue;
      j.placed = true;
      if (days) { const d = new Date(s.ts).toDateString(); if (d !== days.last) { days.last = d; items.push(el("li", { class: "day-head", text: dayTitle(s.ts) })); } }
      items.push(j.el);
      continue;
    }
    if (days) {
      const d = new Date(s.ts).toDateString();
      if (d !== days.last) { days.last = d; items.push(el("li", { class: "day-head", text: dayTitle(s.ts) })); }
    }
    items.push(line(s));
  }
  touched.forEach(j => j.draw());
  return el("ul", { class: "signals" + (days ? " by-day" : "") }, items);
}

/// "Днес", "Вчера", or "понеделник, 14 декември".
function dayTitle(iso) {
  const d = new Date(iso), now = new Date();
  const y = new Date(now); y.setDate(now.getDate() - 1);
  if (d.toDateString() === now.toDateString()) return t("day.today");
  if (d.toDateString() === y.toDateString()) return t("day.yesterday");
  return d.toLocaleDateString(lang === "en" ? "en-GB" : "bg-BG", { weekday: "long", day: "numeric", month: "long", year: d.getFullYear() === now.getFullYear() ? undefined : "numeric" });
}

function isoDay(d) { return d.getFullYear() + "-" + String(d.getMonth() + 1).padStart(2, "0") + "-" + String(d.getDate()).padStart(2, "0"); }

// --- Search: everything about a program, an address, a site or a file in one place ------------------------------

async function viewSearch(box, opts) {
  const q = (opts.q || "").trim();
  box.append(el("h1", { class: "page-title", text: t("search.title", { q }) }));
  let r;
  try { r = await call("search", { q }); } catch (e) { box.append(el("p", { class: "bad", text: e.message })); return; }
  const total = r.now.length + r.signals.length + r.stories.length + r.measures.length + r.normal.length;
  if (!total) { box.append(el("p", { class: "muted", text: t("search.none", { q }) })); return; }
  box.append(el("p", { class: "muted", text: t("search.summary", { s: r.signals.length, n: r.now.length, h: r.stories.length }) }));

  if (r.now.length) {
    box.append(el("h2", { text: t("search.now") }),
      el("ul", { class: "signals" }, r.now.map(p => el("li", null,
        el("button", { class: "signal gray", onclick: () => openStory(p.pid, p.start, p.image) },
          el("span", { class: "kind" }, icon(p.end ? "history" : "app")),
          el("span", { class: "r-body" },
            el("span", { class: "s-title", text: p.name + " (" + p.pid + ")" + (p.end ? " · " + t("search.ended") : "") }),
            el("span", { class: "muted small", text: [p.why, p.sent ? t("search.sent", { kb: kb(p.sent), n: p.places }) : "", p.personal ? t("search.personal", { n: p.personal }) : "", p.secrets ? t("search.secrets", { n: p.secrets }) : ""].filter(Boolean).join(" · ") })),
          el("span", { class: "s-proc", text: p.ai ? t("signals.ai") + p.ai : "" }),
          el("time", { text: when(p.start) }))))));
  }
  if (r.signals.length) box.append(el("h2", { text: t("search.signals") }), signalList(r.signals, { last: "" }));
  if (r.stories.length) {
    box.append(el("h2", { text: t("search.stories") }),
      ...r.stories.map(s => el("details", { class: "story-item" },
        el("summary", { text: when(s.ts) + " · " + ((s.image || "").split("\\").pop() || "?") + " (" + s.pid + ")" }),
        el("pre", { class: "story", text: s.story }))));
  }
  if (r.measures.length) {
    box.append(el("h2", { text: t("search.measures") }),
      el("ul", { class: "plain" }, r.measures.map(m => el("li", { text: when(m.ts) + " · " + m.kind + " · " + m.target + (m.active ? "" : " (" + t("search.ended") + ")") }))));
  }
  if (r.normal.length) {
    box.append(el("h2", { text: t("search.normal") }),
      el("ul", { class: "plain" }, r.normal.map(n => el("li", { text: (n.title || n.key) + " · " + when(n.since) }))));
  }
}

function startSearch(q) {
  q = (q || "").trim();
  if (q.length < 2) return;
  show("search", { q });
}

async function openSignal(id) {
  let s;
  try { s = await call("signal", { id }); } catch (e) { return fail(e); }
  if (!s) return;
  if (!s.acked) call("ack", { id }).then(() => loadStatus()).then(() => Home.now?.refresh()).catch(() => {});
  let facts = {};
  try { facts = JSON.parse(s.facts || "{}"); } catch { }
  const name = s.process || (s.image || "").split("\\").pop();
  const actions = el("div", { class: "row wrap" });
  if (s.pid > 0) actions.append(btn("danger", "stop", t("act.stop"), () => stopProgram(s.pid, name)));
  if (s.image && s.image.includes("\\")) actions.append(btn("", "ban", t("act.block"), () => blockProgram(s.image, name)));
  if (s.kind === "autorun" && /^autorun\|(run|startup|task|service)\|/.test(s.key || "")) actions.append(btn("", "power", t("act.noStart"), () => noStart(s.id)));
  const checked = el("div");
  if (s.image && s.image.includes("\\")) actions.append(checkFileButton(s.image, checked));
  if (s.pid > 0) actions.append(btn("", "history", t("act.story"), () => openStory(s.pid, null, s.image)));
  if ((s.kind === "guard" || s.kind === "bait") && s.image && !(s.key || "").startsWith("guard-sent|")) actions.append(btn("", "folderLock", t("act.allowHere"), async () => {
    try { const name = await call("allowGuard", { signal: s.id }); toast(t("guards.allowedDone", { name })); } catch (e) { fail(e); }
  }));
  if (s.severity > 0 && !s.learned && canBeNormal(s.key)) actions.append(btn("quiet", "check", t("act.normal"), () => markNormal(s.id, s.key)));
  actions.append(btn("ai", "sparkle", t("act.ask"), () => openAdvisor({ signal: s.id }, s.title)));

  call("replay", { id: s.id }).then(r => { if (r && r.steps.length) actions.prepend(btn("primary", "play", t("replay.go"), () => showAgain(s.id))); }).catch(() => {});

  openDrawer(el("div", { class: "detail" },
    el("div", { class: "tag " + sevClass(s) }, kindIcon(s.kind), sevLabel(s) + " · " + when(s.ts)),
    el("h2", { text: s.title }),
    section(t("detail.what"), s.what),
    section(t("detail.why"), s.why),
    section(t("detail.todo"), s.todo, "todo"),
    actions, checked,
    el("details", null, el("summary", { text: t("detail.facts") }),
      el("dl", { class: "facts" }, Object.entries(facts).filter(([, v]) => v).map(([k, v]) => [el("dt", { text: k }), el("dd", { text: v })]),
        el("dt", { text: t("detail.key") }), el("dd", { text: s.key })))));
}

/** The start page shows how the signal came to be, step by step. */
async function showAgain(id) {
  if (look === "menu") return listAgain(id);
  closeDrawer();
  await show("status");
  await Home.now?.again(id);
}

/** One step of what happened, in words. */
function sayStep(x) {
  const n = x.n || 1, v = { who: x.who, what: x.what || t("live.net"), file: x.file, n, s: kb(x.bytes) };
  if (x.do === "told") return t("replay.told");
  if (x.do === "send") return t("replay.send", v);
  if (x.do === "guard") return t("replay.guard", v);
  if (x.do === "link") return t(x.who ? "replay.link" : "replay.link0", v);
  if (x.do === "open" && x.secret) return t(n > 1 ? "replay.secretN" : "replay.secret1", v);
  return t("replay." + (x.do === "delete" ? "delete" : x.do === "change" ? "change" : "open") + (n > 1 || !x.file ? "N" : "1"), v);
}

/** The same as a list, for the look with a menu. */
async function listAgain(id) {
  const r = await call("replay", { id });
  if (!r || !r.steps.length) return toast(t("replay.none"), true);
  const old = document.querySelector(".again-list"); if (old) return old.scrollIntoView({ block: "nearest" });
  const list = el("ol", { class: "again-list" }, r.steps.map(x => el("li", null, el("time", { text: new Date(x.at).toTimeString().slice(0, 8) }), el("span", { text: sayStep(x) }))));
  document.querySelector("#drawer .detail")?.append(el("h3", { class: "sub", text: t("replay.steps") }), list);
  list.scrollIntoView({ block: "nearest" });
}

function section(title, text, cls) {
  return el("div", { class: "sec " + (cls || "") }, el("h3", { text: title }), el("p", { text }));
}

async function stopProgram(pid, name) {
  if (!await ask(t("confirm.stop", { name }), t("act.stop"))) return;
  try { await call("kill", { pid }); toast(t("done.stop")); } catch (e) { fail(e); }
}

async function blockProgram(image, name) {
  if (!await ask(t("confirm.block", { name }), t("act.block"))) return;
  try { await call("block", { image }); toast(t("done.block")); loadStatus(); } catch (e) { fail(e); }
}

async function noStart(id) {
  if (!await ask(t("confirm.noStart"), t("act.noStart"))) return;
  try { await call("noStart", { id }); toast(t("done.noStart")); loadStatus(); } catch (e) { fail(e); }
}

/// A leak is normal for the program and the folders it read. One from an older version does not say which folders.
const canBeNormal = key => !(key || "").startsWith("leak|") || leakFolders(key) !== null;
function leakFolders(key) {
  const parts = key.split("|");
  if (parts[0] !== "leak" || parts.length < 5) return null;
  const base = p => p.split("\\").pop();
  const names = parts.slice(4).map(p => p.startsWith("#") ? t("normal.more") : p.endsWith("\\*") ? t("normal.direct", { f: base(p.slice(0, -2)) }) : base(p));
  return names.length > 6 ? names.slice(0, 5).join(", ") + " +" + (names.length - 5) : names.join(", ");
}

async function markNormal(id, key) {
  // For python.exe and the like it holds for one script only: say which.
  const script = ((key || "").split(" › ")[1] || "").split("|")[0];
  const folders = leakFolders(key || "");
  const what = folders ? t("confirm.normalLeak", { s: folders }) : !script ? t("confirm.normal") : /^[#?]/.test(script) ? t("confirm.normalCommand") : t("confirm.normalScript", { s: script });
  if (!await ask(what, t("act.normal"))) return false;
  try { await call("normal", { id }); toast(t("done.normal")); closeDrawer(); refresh(true); return true; } catch (e) { fail(e); return false; }
}

// --- Programs and connections ------------------------------------------------------------------------------

// --- AI tools: what each one did, with everything it started ----------------------------------------------

const aiOpts = { days: 7, tool: null, order: null };

async function markAi(image, on, pid) {
  try { await call("aiTools.mark", { image, on, pid }); toast(t(on ? "tools.done" : "tools.undone")); return true; } catch (e) { fail(e); return false; }
}

async function viewAi(box, opts) {
  const o = aiOpts, d = await call("aiTools", { days: o.days });
  if (Check.otherWay) d.tools.reverse(); // the check: as if the others were active meanwhile
  // The guard puts the last active first. While you look from one to another nothing may move under the mouse.
  if (opts.keep && o.order) {
    const at = x => { const i = o.order.indexOf(x.id); return i < 0 ? o.order.length : i; };
    d.tools.sort((a, b) => at(a) - at(b));
  }
  o.order = d.tools.map(x => x.id);
  const change = c => { Object.assign(o, c); return show("ai"); };
  const num = n => n.toLocaleString(lang === "en" ? "en-GB" : "bg-BG");
  const from = x => [x.maker && x.maker !== x.name && x.maker, country(x.country), x.local && t("tools.local")].filter(Boolean).join(" · ");
  const place = x => x.name ? x.name + (x.country ? " · " + country(x.country) : "") : t("tools.unknown");
  const one = d.tools.find(x => x.id === o.tool) || d.tools[0];
  const pick = async (id, scroll) => { o.tool = id; await show("ai", { keep: true }); const to = document.querySelector(scroll ? ".ai-detail" : ".ai-tool.on"); if (scroll) to?.scrollIntoView({ block: "nearest" }); else to?.focus(); };
  box.append(el("p", { class: "help", text: t("tools.help") }), el("div", { class: "toolbar" }, [1, 7, 30].map(n =>
    el("button", { class: "chip" + (o.days === n ? " on" : ""), "aria-pressed": String(o.days === n), text: t("traffic.d" + n), onclick: () => change({ days: n }) }))));
  const start = new Date(); start.setHours(12, 0, 0, 0); start.setDate(start.getDate() + 1 - o.days);
  if (d.first && new Date(d.first + "T12:00:00") > start) box.append(el("p", { class: "muted small", text: t("tools.first", { d: day(d.first + "T12:00:00") }) }));
  for (const m of d.maybe) box.append(el("section", { class: "ai-maybe" }, icon("sparkle"), el("div", null, el("strong", { text: t("tools.maybe") }),
    el("div", { text: t("tools.maybeText", { name: m.name, list: m.services.map(place).join(", ") }) }), el("div", { class: "muted small mono", text: m.image })),
    el("div", { class: "row wrap" }, btn("", "check", t("tools.yes"), async () => { if (await markAi(m.image, true)) show("ai"); }),
      btn("quiet", "ban", t("tools.no"), async () => { try { await call("aiTools.not", { image: m.image }); show("ai"); } catch (e) { fail(e); } }))));
  if (!d.tools.length) { box.append(el("p", { class: "muted", text: t(d.first ? "tools.noneNow" : "tools.none") })); return; }

  const events = d.tools.flatMap(x => x.events.map(s => ({ s, x }))).sort((a, b) => b.s.severity - a.s.severity || b.s.id - a.s.id);
  const seen = new Set(), few = events.filter(e => !seen.has(e.s.id) && seen.add(e.s.id)).slice(0, 5);
  box.append(el("h2", { text: t("tools.watch") }), few.length
    ? el("ul", { class: "ai-watch" }, few.map(({ s, x }) => el("li", null, el("button", { class: sevClass(s), onclick: () => openSignal(s.id) }, icon(KIND_ICON[s.kind] || "bell"),
        el("span", null, el("strong", { text: x.name + ": " }), s.title), el("span", { class: "muted small", text: when(s.ts) })))))
    : el("p", { class: "ai-calm" }, icon("check"), t("tools.calm")));

  const cell = v => el("td", { class: "num" + (v ? "" : " muted"), text: num(v) });
  const most = Math.max(1, ...one.to.map(x => x.sent));
  box.append(el("div", { class: "ai-split" },
    el("div", null, el("h2", { text: t("tools.list") }), el("ul", { class: "ai-tools" }, d.tools.map(x => el("li", null,
      el("button", { class: "ai-tool" + (x === one ? " on" : ""), "aria-pressed": String(x === one), onclick: () => pick(x.id, false) },
        el("span", { class: "top" }, el("strong", { text: x.name }), el("span", { class: "muted small" + (x.now ? " ai-now" : ""), text: x.now ? t("tools.now") : when(new Date(x.last * 1000).toISOString()) })),
        from(x) && el("span", { class: "muted small", text: from(x) }),
        el("span", { class: "muted small", text: t("tools.did", { r: num(x.read), c: num(x.changed), d: num(x.deleted), s: kb(x.sent) }) })))))),
    el("section", { class: "ai-detail", "aria-label": one.name }, el("h2", { text: one.name }), el("p", { class: "muted small", text: [from(one), t("tools.with")].filter(Boolean).join(" · ") }),
      el("dl", { class: "ai-figures" }, [["read", num(one.read)], ["changed", num(one.changed)], ["deleted", num(one.deleted)], ["sent", kb(one.sent)]].map(([k, v]) => el("div", null, el("dt", { text: t("tools." + k) }), el("dd", { text: v })))),
      one.local && el("p", { class: "ai-local", text: t(one.sent ? "tools.localSent" : "tools.localNone", { s: kb(one.sent) }) }),
      el("h3", { text: t("tools.where") }),
      one.folders.length ? el("div", { class: "ai-scroll" }, el("table", { class: "ai-folders" }, el("thead", null, el("tr", null, el("th", { scope: "col", text: t("tools.folder") }), ["read", "changed", "deleted"].map(k => el("th", { scope: "col", class: "num", text: t("tools." + k) })))),
        el("tbody", null, one.folders.map(f => el("tr", null, el("td", null, f.path, f.personal && el("div", { class: "small ai-personal", text: t("tools.personal") })), cell(f.read), cell(f.changed), cell(f.deleted))))))
        : el("p", { class: "muted", text: t("tools.noFiles") }),
      el("h3", { text: t("tools.to") }),
      one.to.length ? el("ul", { class: "ai-bars" }, one.to.map(x => { const bar = el("i", { "aria-hidden": "true" }); bar.style.width = 100 * x.sent / most + "%"; return el("li", null, el("span", { text: place(x) }), el("span", { class: "track" }, bar), el("span", { class: "num", text: kb(x.sent) })); }))
        : el("p", { class: "muted", text: t("tools.noSent") }),
      one.ran.length > 0 && el("h3", { text: t("tools.ran") }), one.ran.length > 0 && el("p", { text: one.ran.map(x => x.name + " ×" + num(x.times)).join(" · ") }),
      one.marked && el("div", { class: "row wrap" }, el("span", { class: "muted", text: t("tools.marked") }), btn("quiet", "ban", t("tools.unmark"), async () => { if (await markAi(one.id, false)) show("ai"); })),
      el("p", { class: "muted small ai-unseen", text: t("tools.unseen") }), moreOf("tools.unseen"))));
}

// --- Load: who keeps the processor busy, while you work and while you are away ------------------------------------

const loadOpts = { days: 1, open: "", all: {} };

async function viewLoad(box) {
  const o = loadOpts;
  let d, timer;
  const pc = x => x < .1 ? t("load.little") : x.toFixed(1) + "%";
  const span = s => s >= 5400 ? t("load.hours", { n: Math.round(s / 3600) }) : s >= 3000 ? t("load.hour") : t("load.minutes", { n: Math.max(1, Math.round(s / 60)) });
  const swatch = k => el("i", { class: k });
  const pictureOf = p => p.service ? { wuauserv: "download", DoSvc: "download", mpssvc: "wall" }[p.service] || "sliders" : /MsMpEng/i.test(p.image) ? "shield" : /SearchIndexer/i.test(p.image) ? "search" : /Messiah/.test(p.image) ? "status" : "app";
  // While you are away an unknown program stands out; while you work it is only said.
  const more = (p, away, warn) => {
    const place = el("div", null, el("p", { class: "muted small", text: "…" })), checked = el("div");
    const days = Math.max(1, o.days);
    call("loadOf", { program: p.key, days }).then(x => {
      const top = Math.max(.1, ...x.slots.map(s => Math.max(s.work ?? 0, s.away ?? 0)));
      const name = s => x.hours ? s.at + ":00 – " + (+s.at + 1) + ":00" : new Date(s.at + "T12:00:00").toLocaleDateString(lang === "en" ? "en-GB" : "bg-BG", { day: "numeric", month: "long" });
      const bars = x.slots.map(s => {
        const said = [s.work != null && t("load.work") + ": " + pc(s.work), s.away != null && t("load.away") + ": " + pc(s.away)].filter(Boolean).join(", ") || t("load.off");
        return el("div", { title: name(s) + " · " + said }, ["work", "away"].map(k => { if (s[k] == null) return null; const i = swatch(k); i.style.height = s[k] > 0 ? Math.max(2, 100 * s[k] / top) + "%" : "0"; return i; }));
      });
      place.replaceChildren(el("div", { class: "legend" }, el("span", null, swatch("work"), t("load.work")), el("span", null, swatch("away"), t("load.away"))),
        el("div", { class: "load-hours", role: "img", "aria-label": t(x.hours ? "load.byHour" : "load.byDay") + ". " + t("load.top", { p: pc(top) }) }, bars),
        el("div", { class: "load-under" }, x.hours ? ["0", "6", "12", "18", "24"].map(h => el("span", { text: h })) : [el("span", { text: name(x.slots[0]) }), el("span", { text: t("traffic.d1") })]),
        el("p", { class: "muted small", text: t("load.top", { p: pc(top) }) }));
    }).catch(e => place.replaceChildren(el("p", { class: "bad", text: e.message })));
    const file = p.image.includes("\\") && !p.service;
    return el("div", { class: "load-more" }, warn && el("p", { text: t("load.miner") }), p.service && el("p", { class: "muted small", text: t("load.service", { s: p.service.split(",").join(", ") }) }),
      file && el("p", { class: "muted small mono", text: p.image }), p.seconds > 0 && el("p", { class: "muted small", text: t("load.time", { t: span(p.seconds) }) }), place,
      el("div", { class: "row wrap" }, warn && checkFileButton(p.image, checked), warn && p.pid > 0 && btn("danger", "stop", t("act.stop"), () => stopProgram(p.pid, p.name)),
        btn("ai", "sparkle", t("act.ask"), () => openAsk(t(away ? "load.askAway" : "load.ask", { name: p.name, p: pc(p.percent) }), true, file ? { image: p.image } : undefined, p.name)),
        file && p.pid > 0 && btn("quiet", "info", t("load.about"), () => openStory(p.pid, null, p.image))), checked);
  };
  const part = (k, x, now) => {
    const list = x.programs, away = k === "away", top = Math.max(.1, ...list.map(p => p.percent)), shown = o.all[k] ? list : list.slice(0, 7);
    return el("section", { class: "load-box " + k }, el("h2", { text: t(now ? "load.now" : "load." + k) }), el("p", { class: "muted small", text: now ? t("load.total", { p: pc(d.total) }) : x.seconds ? t("load.measured", { t: span(x.seconds) }) : t(away ? "load.noAway" : "load.noWork") }),
      shown.map(p => {
        const id = k + p.key, on = o.open === id, warn = away && p.unknown && p.percent >= 5, bar = el("i");
        bar.style.width = Math.max(1, 100 * p.percent / top) + "%";
        const says = [p.says, p.unknown && t("load.unknown")].filter(Boolean).join(" · ");
        return el("div", null, el("button", { class: "load-row" + (on ? " on" : "") + (warn ? " warn" : ""), "data-id": id, "aria-expanded": String(on), onclick: () => { o.open = on ? "" : id; draw(id); } },
          icon(pictureOf(p)), el("strong", { text: p.name }), el("span", { class: "num", text: pc(p.percent) }), says && el("small", { text: says }), el("span", { class: "load-bar", "aria-hidden": "true" }, bar)), on && more(p, away, warn));
      }),
      list.length > 7 && el("button", { class: "live-link", text: o.all[k] ? t("load.less") : t("load.all", { n: list.length }), onclick: () => { o.all[k] = !o.all[k]; draw(); } }));
  };
  const draw = focus => {
    const now = d.now, busy = now ? d.work : d.away.programs.length ? d.away : d.work, first = busy.programs[0];
    box.replaceChildren(el("h2", { class: "load-title", text: !first ? t("load.soon") : t(now ? "load.headNow" : busy === d.away ? "load.headAway" : "load.headWork", { name: first.name }) }),
      el("p", { class: "help", text: t(now ? "load.helpNow" : "load.help") }), moreOf("load.help"),
      el("div", { class: "toolbar" }, [0, 1, 7, 30].map(n => el("button", { class: "chip" + (o.days === n ? " on" : ""), "aria-pressed": String(o.days === n), text: t(n ? "traffic.d" + n : "load.now"), onclick: () => { Object.assign(o, { days: n, open: "", all: {} }); load(); } }))),
      !now && d.first && d.first > d.from ? el("p", { class: "muted small", text: t("load.first", { d: day(d.first + "T12:00:00") }) }) : "",
      el("div", { class: "load-two" + (now ? " one" : "") }, part("work", d.work, now), !now && part("away", d.away)));
    if (focus) box.querySelector(`[data-id="${CSS.escape(focus)}"]`)?.focus();
  };
  const load = async quiet => {
    clearTimeout(timer);
    try { d = await call("load", { days: o.days }); draw(); } catch (e) { if (!quiet) return fail(e); }
    // "Now" goes on by itself, but never changes under your hand.
    const again = () => { if (!box.isConnected || o.days) return; if (o.open || document.hidden || box.matches(":hover")) timer = setTimeout(again, 3000); else load(true); };
    if (!o.days) timer = setTimeout(again, 10000);
  };
  await load();
}

// --- Traffic: how much each program sent and received over a longer time -----------------------------------------

const trafficOpts = { days: 7, home: false, order: "total", program: null };

async function viewTraffic(box) {
  const o = trafficOpts;
  const change = c => { Object.assign(o, c); show("traffic"); };
  const d = await call("traffic", o.program ? { days: o.days, program: o.program } : { days: o.days });
  const sent = x => (o.home ? x.homeSent : x.sent) || 0, got = x => (o.home ? x.homeReceived : x.received) || 0;
  const value = { total: x => sent(x) + got(x), sent, received: got }[o.order];
  const chip = (on, text, onclick) => el("button", { class: "chip" + (on ? " on" : ""), "aria-pressed": on ? "true" : "false", text, onclick });
  box.append(el("p", { class: "help", text: t("traffic.help") }), moreOf("traffic.help"),
    el("div", { class: "toolbar traffic-bar" },
      [1, 7, 30, 365].map(n => chip(o.days === n, t("traffic.d" + n), () => change({ days: n }))),
      el("span", { class: "grow" }),
      chip(!o.home, t("traffic.internet"), () => change({ home: false })), chip(o.home, t("traffic.home"), () => change({ home: true }))));
  if (d.first && d.first > d.from) box.append(el("p", { class: "muted small", text: t("traffic.first", { d: day(d.first + "T12:00:00") }) }));

  const rows = d.programs.filter(p => sent(p) + got(p) > 0).sort((a, b) => value(b) - value(a));
  const one = o.program && d.programs.find(p => p.program === o.program);
  if (o.program && !one) return change({ program: null });
  if (one) box.append(el("div", { class: "row traffic-one" }, el("h2", { text: one.name }), btn("quiet", "list", t("traffic.all"), () => change({ program: null }))),
    el("p", { class: "muted small mono", text: one.image }));
  const sum = f => d.days.reduce((s, x) => s + f(x), 0);
  box.append(el("div", { class: "cards" }, card("download", t("traffic.received"), kb(sum(got))), card("upload", t("traffic.sent"), kb(sum(sent)))));
  if (!rows.length) { box.append(el("p", { class: "muted", text: t("traffic.empty") })); return; }
  if (o.days > 1) box.append(trafficChart(d, sent, got));
  if (one && !o.home) box.append(await talksOf(one.program, o.days));

  const head = (key, text) => el("th", { class: "num", "aria-sort": o.order === key ? "descending" : null },
    el("button", { class: "link sort" + (o.order === key ? " on" : ""), text: text + (o.order === key ? " ↓" : ""), onclick: () => change({ order: key }) }));
  const most = Math.max(1, ...rows.map(p => sent(p) + got(p)));
  const pick = p => change({ program: o.program === p.program ? null : p.program });
  box.append(el("table", { class: "grid" },
    el("thead", null, el("tr", null, el("th", { text: t("programs.col.program") }), head("received", t("traffic.received")), head("sent", t("traffic.sent")), head("total", t("traffic.total")))),
    el("tbody", null, rows.slice(0, 100).map(p => {
      const a = el("span", { class: "in" }), b = el("span", { class: "out" });
      a.style.width = 100 * got(p) / most + "%";
      b.style.width = 100 * sent(p) / most + "%";
      const known = { "svchost.exe": "traffic.svchost", "system": "traffic.system" }[p.name.toLowerCase()];
      return el("tr", { tabindex: 0, class: p.program === o.program ? "picked" : null, onclick: () => pick(p), onkeydown: e => { if (e.key === "Enter") pick(p); } },
        el("td", { class: "wide" }, el("div", { class: "p-name", text: p.name }),
          el("div", { class: "muted small cut", title: p.image, text: known ? t(known) : p.image }),
          !o.home && p.trackers > 0 && el("div", { class: "small talks-track some", text: t(p.trackers === 1 ? "talks.tracker" : "talks.trackers", { n: p.trackers }) }),
          el("div", { class: "share", "aria-hidden": "true" }, a, b)),
        el("td", { class: "num", text: kb(got(p)) }), el("td", { class: "num", text: kb(sent(p)) }), el("td", { class: "num", text: kb(sent(p) + got(p)) }));
    }))));
  if (rows.length > 100) box.append(el("p", { class: "muted small", text: t("traffic.more", { n: rows.length - 100, s: kb(rows.slice(100).reduce((s, p) => s + sent(p) + got(p), 0)) }) }));
}

/** One column a day (a month, over a year): received below, sent above it. Days without data stay empty. */
/// The companies behind the addresses a program talks to, and the trackers among them.
function country(code) {
  try { return code ? new Intl.DisplayNames([lang], { type: "region" }).of(code) : ""; } catch { return code; }
}
function talksList(d, few) {
  if (!d.on) return [el("p", { class: "muted small", text: t("talks.off") })];
  if (!d.owners.length) return [el("p", { class: "muted small", text: !d.ready ? t("talks.wait") : d.first ? t("talks.none", { d: day(d.first + "T12:00:00") }) : t("talks.soon") })];
  const line = (name, place, x) => el("li", null, el("span", { class: "who" }, el("strong", { text: name }), place && el("span", { class: "muted", text: " · " + place })),
    el("span", { class: "muted small amount", text: "↓ " + kb(x.received) + "  ↑ " + kb(x.sent) }),
    x.sites && x.sites.length > 0 && el("span", { class: "muted small more", text: x.sites.join(", ") }),
    x.provider && el("span", { class: "muted small more", text: t("talks.provider") }));
  const rest = d.owners.length - few;
  return [el("ul", { class: "talks" }, d.owners.slice(0, few).map(o => line(o.owner || t("talks.unknown"), country(o.country), o))),
    rest > 0 && el("p", { class: "muted small", text: t("talks.more", { n: rest }) }),
    el("p", { class: "small talks-track" + (d.trackers.length ? " some" : ""), text: d.trackers.length ? t(d.trackers.length === 1 ? "talks.tracker" : "talks.trackers", { n: d.trackers.length }) : t(d.browser ? "talks.noTrackersBrowser" : "talks.noTrackers") }),
    d.browser && el("p", { class: "muted small", text: t("talks.browser") }), moreOf("talks.browser")];
}
async function talksOf(program, days) {
  const d = await call("talks", { keys: [program], days });
  return el("section", { class: "talks-box" }, el("h3", { text: t("talks.title") }), el("p", { class: "help", text: t("talks.help") }), moreOf("talks.help"),
    days > 31 && el("p", { class: "muted small", text: t("talks.month") }),
    d.owners.length > 0 && d.first && d.first > d.from && el("p", { class: "muted small", text: t("talks.since", { d: day(d.first + "T12:00:00") }) }), talksList(d, 12).filter(Boolean),
    d.trackers.length > 0 && el("ul", { class: "talks" }, d.trackers.slice(0, 40).map(x => el("li", null, el("span", { class: "who" }, x.name === "*" ? el("span", { text: t("talks.hidden") }) : el("span", { class: "mono", text: x.name }),
      x.owner && el("span", { class: "muted", text: " · " + x.owner })), el("span", { class: "muted small amount", text: "↓ " + kb(x.received) + "  ↑ " + kb(x.sent) })))));
}

function trafficChart(d, sent, got) {
  const known = Object.fromEntries(d.days.map(x => [x.day, x]));
  const slots = [];
  const two = n => String(n).padStart(2, "0"), at = new Date(d.from + "T12:00:00"), end = new Date();
  end.setHours(13, 0, 0, 0);
  while (at <= end && slots.length < 400) {
    slots.push({ key: at.getFullYear() + "-" + two(at.getMonth() + 1) + (d.months ? "" : "-" + two(at.getDate())), date: new Date(at) });
    if (d.months) at.setMonth(at.getMonth() + 1); else at.setDate(at.getDate() + 1);
  }
  const locale = lang === "en" ? "en-GB" : "bg-BG";
  const total = s => known[s.key] ? sent(known[s.key]) + got(known[s.key]) : 0;
  const top = Math.max(1, ...slots.map(total));
  const tip = el("div", { class: "tip", hidden: true });
  const cols = slots.map((s, i) => {
    const x = known[s.key], label = s.date.toLocaleDateString(locale, d.months ? { month: "long", year: "numeric" } : { weekday: "long", day: "numeric", month: "long" });
    const a = x ? got(x) : 0, b = x ? sent(x) : 0;
    const inn = el("span", { class: "in" }), out = el("span", { class: "out" });
    inn.style.height = 100 * a / top + "%";
    out.style.height = 100 * b / top + "%";
    const col = el("div", { class: "col", tabindex: 0, role: "img", "aria-label": label + ": " + t("traffic.received") + " " + kb(a) + ", " + t("traffic.sent") + " " + kb(b) }, b > 0 && out, a > 0 && inn);
    const on = () => {
      tip.replaceChildren(el("div", { class: "muted small", text: label }),
        el("div", null, el("i", { class: "in" }), el("strong", { text: kb(a) }), " " + t("traffic.received")),
        el("div", null, el("i", { class: "out" }), el("strong", { text: kb(b) }), " " + t("traffic.sent")));
      tip.hidden = false;
      tip.style.left = Math.min(88, Math.max(12, 100 * (i + 0.5) / slots.length)) + "%";
    };
    const off = () => { tip.hidden = true; };
    for (const e of ["pointerenter", "focus"]) col.addEventListener(e, on);
    for (const e of ["pointerleave", "blur"]) col.addEventListener(e, off);
    return col;
  });
  const every = slots.length > 12 ? 5 : 1;
  const names = slots.map((s, i) => el("span", { text: (slots.length - 1 - i) % every ? "" : s.date.toLocaleDateString(locale, d.months ? { month: "short" } : slots.length > 7 ? { day: "numeric", month: "numeric" } : { weekday: "short", day: "numeric" }) }));
  const chart = el("div", { class: "cols" }, cols), under = el("div", { class: "cols-names" }, names);
  chart.style.gridTemplateColumns = under.style.gridTemplateColumns = "repeat(" + slots.length + ", minmax(0, 1fr))";
  return el("div", { class: "traffic-chart" },
    el("div", { class: "legend" }, el("span", null, el("i", { class: "in" }), t("traffic.received")), el("span", null, el("i", { class: "out" }), t("traffic.sent")),
      el("span", { class: "grow" }), el("span", { class: "muted", text: t(d.months ? "traffic.topMonth" : "traffic.topDay", { s: kb(top) }) })),
    el("div", { class: "plot" }, chart, tip), under);
}

/// Who asks for the numbers this computer is known by. A list to look at, not a warning.
const askTimes = n => t(n === 1 ? "asks.once" : "asks.times", { n });
/// The same list for who follows the keyboard, reads what was copied or films the screen.
async function asksList(of = "asks") {
  const rows = await call(of, { keys: [] });
  return el("section", { class: "talks-box " + of + "-box" }, el("h3", { text: t(of + ".title") }), el("p", { class: "help", text: t(of + ".help") }), moreOf(of + ".help"),
    rows.length ? el("ul", { class: "talks" }, rows.map(p => el("li", null,
      el("span", { class: "who" }, el("strong", { text: p.name }), el("div", { class: "muted small mono", text: p.image })),
      el("div", { class: "small" }, p.items.map(i => el("div", { text: t(of + "." + i.what) + ": " + askTimes(i.times) }))))))
      : el("p", { class: "muted small", text: t(of + ".none") }));
}

async function viewPrograms(box) {
  box.append(el("p", { class: "help", text: t("programs.help") }));
  const [rows, ...lists] = await Promise.all([call("programs"), asksList("peeks"), asksList()]), asks = el("div", null, lists);
  if (!rows.length) { box.append(el("p", { class: "muted", text: t("programs.empty") }), asks); return; }
  box.append(el("table", { class: "grid" },
    el("thead", null, el("tr", null,
      el("th", { text: t("programs.col.program") }), el("th", { class: "num", text: t("programs.col.sent") }),
      el("th", { class: "num", text: t("programs.col.places") }), el("th", { class: "num", text: t("programs.col.files") }),
      el("th", { class: "num", text: t("programs.col.secrets") }), el("th", { class: "num", text: t("programs.col.changed") }))),
    el("tbody", null, rows.map(p => el("tr", { tabindex: 0, onclick: () => openStory(p.pid, p.start, p.image), onkeydown: e => { if (e.key === "Enter") openStory(p.pid, p.start, p.image); } },
      el("td", null,
        el("div", { class: "p-name" }, p.name, p.ai && el("span", { class: "pill ai", text: t("programs.ai") }), el("span", { class: "pill " + (p.end ? "" : "live"), text: p.end ? t("programs.ended") : t("programs.running") })),
        el("div", { class: "muted small", text: p.parent || "" })),
      el("td", { class: "num", text: kb(p.sent) }), el("td", { class: "num", text: p.places || "" }),
      el("td", { class: "num", text: p.personal || "" }), el("td", { class: "num" + (p.secrets ? " hot" : ""), text: p.secrets || "" }),
      el("td", { class: "num", text: (p.changed + p.deleted) || "" }))))), asks);
}

async function openStory(pid, start, image) {
  let p;
  try { p = await call("story", { pid, start, image: image || "" }); } catch (e) { return fail(e); }
  if (!p || Array.isArray(p)) {
    const old = Array.isArray(p) && p.length ? el("pre", { class: "story", text: p[0].story }) : null;
    openDrawer(el("div", { class: "detail" }, el("h2", { text: t("story.title") }), el("p", { class: "muted", text: t("story.gone") }), old));
    return;
  }
  const line = (label, value) => value ? [el("dt", { text: label }), el("dd", null, value)] : [];
  const actions = el("div", { class: "row wrap" });
  const checked = el("div");
  if (!p.end) actions.append(btn("danger", "stop", t("act.stop"), () => stopProgram(p.pid, p.name)));
  if (p.image && p.image.includes("\\")) {
    actions.append(btn("", "ban", t("act.block"), () => blockProgram(p.image, p.name)));
    if (native) actions.append(btn("quiet", "fileText", t("act.showFile"), () => call("app.showInFolder", { path: p.image })));
    actions.append(checkFileButton(p.image, checked));
  }
  actions.append(btn("ai", "sparkle", t("act.ask"), () => openAdvisor({ pid: p.pid, start: p.start, image: p.image || "" }, p.name)));
  openDrawer(el("div", { class: "detail" },
    el("div", { class: "tag" }, icon("history"), t("story.title")),
    el("h2", { text: p.name + " (" + p.pid + ")" }),
    el("p", { class: "muted small mono", text: p.image }),
    el("dl", { class: "facts wide" },
      line(t("story.startedBy"), p.parent), line(t("story.ai"), p.ai),
      line(t("story.started"), when(p.start)), line(t("story.ended"), p.end ? when(p.end) : ""),
      line(t("story.sentTo"), p.sentTo && p.sentTo.length ? sentList(p.sentTo) : ""),
      line(t("story.personal"), p.personalFolders), line(t("story.secrets"), (p.secretList || []).join(", ")),
      line(t("story.changed"), p.changedFolders), line(t("story.deleted"), p.deletedFolders),
      line(t("story.children"), (p.children || []).map(c => c.name).filter((v, i, a) => a.indexOf(v) === i).join(", "))),
    actions, checked,
    p.command && el("details", null, el("summary", { text: t("story.command") }), el("pre", { class: "story", text: p.command }))));
}

// "github.com", "bbc.co.uk": the site a name belongs to, so api.github.com and lb-1-2-3.github.com go together.
function siteOf(name) {
  const parts = name.toLowerCase().split(".");
  if (parts.length <= 2) return name.toLowerCase();
  const second = parts[parts.length - 2];
  const keep = parts[parts.length - 1].length === 2 && ["co", "com", "net", "org", "gov", "edu", "ac", "or", "ne"].includes(second) ? 3 : 2;
  return parts.slice(-keep).join(".");
}

// Where a program sent data: one row per site with the total, its names and addresses underneath.
function sentList(rows) {
  const groups = new Map();
  for (const x of rows) {
    const ip = x.where.replace(/:\d+$/, "");
    const key = x.name ? siteOf(x.name) : "";
    const g = groups.get(key) || { site: key, bytes: 0, names: new Set(), ips: new Set() };
    g.bytes += x.bytes;
    if (x.name && x.name !== key) g.names.add(x.name);
    g.ips.add(ip);
    groups.set(key, g);
  }
  const list = [...groups.values()].sort((a, b) => (a.site === "") - (b.site === "") || b.bytes - a.bytes);
  return el("ul", { class: "sent" }, list.map(g => {
    const ips = [...g.ips];
    const detail = [...g.names].slice(0, 3).join(", ") + (g.names.size > 3 ? " " + t("sent.more", { n: g.names.size - 3 }) : "");
    return el("li", null,
      el("div", null,
        el("strong", { text: g.site || t("sent.noName") }),
        detail && el("span", { class: "muted small", text: detail }),
        el("span", { class: "muted small mono", text: ips.slice(0, 4).join(", ") + (ips.length > 4 ? " " + t("sent.more", { n: ips.length - 4 }) : "") })),
      el("b", { text: kb(g.bytes) }));
  }));
}

// --- The advisor (an AI without hands: it only explains, and only when asked) ---------------------------------

const AdviceHeads = ["Какво е", "Какво направи", "Нормално ли е", "Какво да направиш", "What it is", "What it did", "Is it normal", "What to do",
  "Важно", "За проверка", "Шум", "Important", "Worth a look", "Noise"];

// --- One conversation with the model on your computer. Every "Ask" button comes here; it is kept while the window is open. ---

const talk = { items: [], busy: false, step: "", run: 0, box: null };

async function askModel(text, about, title) {
  if (talk.busy) await call("ai.stop").catch(() => {});
  const run = ++talk.run, mine = { who: "me", text, title };
  talk.items.push(mine);
  talk.busy = true; talk.step = t("ai.gathering").replace("…", ""); drawTalk();
  let said;
  try { said = { who: "ai", ...await call("ai.chat", { text, about: about || null }) }; }
  catch (e) { said = { who: "bad", text: e.message }; }
  if (!talk.items.includes(mine)) return; // a new conversation was started meanwhile
  talk.items.splice(talk.items.indexOf(mine) + 1, 0, said);
  if (run === talk.run) { talk.busy = false; talk.step = ""; talk.live = null; clearInterval(talk.timer); }
  drawTalk();
}

// The bar: loading (by how long it took last time), reading (the model tells how far), then the text itself as it is written.
function talkLive(x) {
  if (!talk.busy) return;
  clearInterval(talk.timer);
  talk.live = x;
  if (x.kind === "load") { const from = Date.now(); talk.timer = setInterval(() => { x.gone = (Date.now() - from) / 1000; drawLive(); }, 250); }
  drawLive();
}

function drawLive() {
  const at = talk.box && talk.box.isConnected && talk.box.querySelector(".thinking"), x = talk.live;
  if (!at || !x) return;
  const bar = at.querySelector(".lock-bar"), say = at.querySelector("span"), text = talk.box.querySelector(".coming");
  const part = x.kind === "load" ? (x.seconds ? Math.min(0.95, (x.gone || 0) / x.seconds) : -1) : x.kind === "read" ? x.part : -1;
  bar.hidden = false;
  bar.classList.toggle("looking", part < 0);
  bar.firstChild.style.width = part < 0 ? "" : Math.round(100 * part) + "%";
  say.textContent = x.kind === "load" ? t(x.seconds ? "live.load" : "live.loadFirst", { s: Math.round(x.gone || 0), all: Math.round(x.seconds || 0) })
    : x.kind === "read" ? t("live.read", { p: Math.round(100 * x.part) }) : t("live.write", { n: x.text.split(/\s+/).length });
  if (x.kind === "write") { text.textContent = x.text.replace(/\*\*/g, ""); const d = document.getElementById("drawer"); if (d.scrollHeight - d.scrollTop - d.clientHeight < 160) d.scrollTop = d.scrollHeight; }
}

// The model in memory: how long it stays, and a button to free it now.
async function drawMemory(box) {
  clearInterval(box.timer);
  let m;
  const ask = async () => { try { m = await call("ai.memory"); } catch { m = null; } };
  await ask();
  const empty = () => { clearInterval(box.timer); box.replaceChildren(); };
  if (!m || !m.name || talk.busy && box.closest(".ask-me")) return empty();
  const say = el("span"), bar = el("i"), free = btn("", "power", t("model.free"));
  let end = Date.now() + 1000 * m.left;
  const draw = async () => {
    if (!box.isConnected) return clearInterval(box.timer);
    const left = Math.max(0, Math.round((end - Date.now()) / 1000));
    say.textContent = t("live.stays", { m: m.name, left: Math.floor(left / 60) + ":" + String(left % 60).padStart(2, "0") });
    bar.style.width = 100 * left / m.of + "%";
    if (left) return;
    clearInterval(box.timer);
    const took = m.took;
    await ask();
    if (m && m.name) { end = Date.now() + 1000 * Math.max(2, m.left); box.timer = setInterval(draw, 1000); } else freed(took);
  };
  const freed = took => { clearInterval(box.timer); box.replaceChildren(el("span", { text: "✓ " + (took > 2e8 ? t("live.freed", { size: kb(took) }) : t("live.freedBare")) })); };
  free.onclick = async () => {
    clearInterval(box.timer);
    free.remove(); say.textContent = t("live.freeing"); bar.parentNode.classList.add("looking");
    try { if (await call("ai.letGo")) freed(m.took); else drawMemory(box); } catch (e) { fail(e); drawMemory(box); }
  };
  box.replaceChildren(el("div", { class: "row wrap" }, say, free), el("div", { class: "lock-bar" }, bar));
  if (!m.left) return box.replaceChildren();
  draw();
  box.timer = setInterval(draw, 1000);
}

function talkStep(what) { if (!talk.busy) return; clearInterval(talk.timer); talk.live = null; const old = talk.box && talk.box.querySelector(".thinking .lock-bar"); if (old) { old.hidden = true; talk.box.querySelector(".coming").textContent = ""; } talk.step = what; const now = talk.box && talk.box.querySelector(".thinking span"); if (now) now.textContent = what + "…"; }

function drawTalk() {
  if (!talk.box || !talk.box.isConnected) return;
  const list = talk.box.querySelector(".talk"), stop = talk.box.querySelector(".ask-stop"), send = talk.box.querySelector(".ask-send");
  list.replaceChildren(...talk.items.map(m => m.who === "me"
    ? el("div", { class: "say me" }, m.title ? el("span", { class: "muted small", text: m.title }) : null, el("p", { text: m.text }))
    : m.who === "bad" ? el("div", { class: "say" }, el("p", { class: "bad", text: m.text }), el("button", { class: "live-link", text: t("model.other"), onclick: () => { closeDrawer(); show("settings", { tab: "advisor" }); } }))
    : el("div", { class: "say answer" }, el("strong", { class: "by" }, icon("sparkle"), m.model), renderAdvice(m.text),
      el("details", { class: "help" }, el("summary", { text: t("ask.read", { n: m.steps.length, s: m.seconds }) }), m.steps.map(s => el("details", null, el("summary", { text: s.what }), el("pre", { class: "story", text: s.facts })))))));
  if (talk.busy) { list.append(el("div", { class: "say answer coming", "aria-live": "off" }), el("div", { class: "thinking muted" }, el("i"), el("span", { text: talk.step + "…" }), el("div", { class: "lock-bar", hidden: true }, el("i")))); drawLive(); }
  const mem = talk.box.querySelector(".ask-memory");
  if (talk.busy) { clearInterval(mem.timer); mem.replaceChildren(); } else drawMemory(mem);
  stop.hidden = !talk.busy; send.hidden = talk.busy;
  talk.box.querySelector(".ask-new").hidden = !talk.items.length;
  talk.box.querySelector(".examples").hidden = talk.items.length > 0;
  const d = document.getElementById("drawer"), last = [...list.querySelectorAll(".say")].pop();
  // A new answer is read from its beginning; while waiting, the end is in view.
  if (talk.busy || !last) d.scrollTop = d.scrollHeight; else d.scrollTop = Math.max(0, last.offsetTop - 90);
}

// With a text and now = true it is asked at once (from the search); otherwise it waits in the field.
async function openAsk(text, now, about, title) {
  const box = el("div", { class: "detail ask-me" }, el("h2", { text: t("ask.title") }));
  openDrawer(box);
  let cfg;
  try { cfg = await call("ai.settings"); } catch (e) { return fail(e); }
  if (!cfg.ready) { box.append(el("p", { text: t("ai.off") })); return modelPicker(box, () => openAsk(text, now, about, title)); }
  const field = el("textarea", { class: "ask", rows: 2, maxlength: 1000, placeholder: t("ask.hint"), "aria-label": t("ask.title") });
  const go = (q, a, name) => { field.value = ""; askModel(q, a, name); };
  const send = el("button", { class: "btn primary ask-send", onclick: () => { const q = field.value.trim(); if (q) go(q); else field.focus(); } }, icon("sparkle"), t("ai.send"));
  field.onkeydown = e => { if (e.key === "Enter" && !e.shiftKey) { e.preventDefault(); if (!talk.busy) send.click(); } };
  box.append(el("button", { class: "live-link ask-new", text: t("ask.new"), onclick: async () => { talk.items = []; talk.busy = false; await call("ai.forget").catch(() => {}); drawTalk(); field.focus(); } }),
    el("div", { class: "talk", "aria-live": "polite" }),
    el("div", { class: "examples" }, ["ask.e1", "ask.e2", "ask.e3"].map(k => el("button", { class: "live-link", text: t(k), onclick: () => go(t(k)) }))),
    el("div", { class: "ask-bar" }, field, send, el("button", { class: "btn ask-stop", text: t("ask.stop"), onclick: () => call("ai.stop").catch(fail) }), el("div", { class: "ask-memory muted small" }), el("p", { class: "muted small", text: t("ask.who.local") + " " + t("ai.disclaimer") })));
  talk.box = box;
  if (now && text) go(text, about, title);
  else { field.value = text || ""; drawTalk(); }
  field.focus();
}

// At a signal, a program, a period or a start-up entry: the question is ready and goes at once.
const openAdvisor = (about, title) => openAsk(t("ask.explain"), true, about, title);

// One menu: the models that run now, the files on this computer, and the ones that can be downloaded. Nothing is downloaded before the press.
async function modelPicker(box, done, gone) {
  const place = el("div", { class: "models" });
  box.append(place);
  const bad = e => el("p", { class: "bad", text: e.message || e });
  // The download goes on in Messiah; this only shows how far it is.
  const follow = async () => {
    const what = el("p", { role: "status" }), bar = el("i"), line = el("div", { class: "lock-bar" }, bar);
    place.replaceChildren(what, line, el("p", { class: "muted small", text: t("model.goesOn") }), el("div", { class: "row" }, btn("quiet", "stop", t("model.stop"), () => call("ai.getStop").catch(fail))));
    while (true) {
      let f;
      try { f = await call("ai.fetch"); } catch (e) { return place.replaceChildren(bad(e)); }
      if (!place.isConnected) return;
      if (!f || f.done) { if (f && !f.error) return done(); return look(f && f.error); }
      const checking = f.have < 0, known = f.total > 0 && !checking;
      what.textContent = checking ? t("model.checking", { m: f.name }) : t("model.getting", { m: f.name, have: kb(f.have), total: kb(f.total) });
      line.classList.toggle("looking", !known);
      bar.style.width = known ? 100 * f.have / f.total + "%" : "";
      await new Promise(r => setTimeout(r, 800));
    }
  };
  const look = async error => {
    place.replaceChildren(el("p", { class: "muted", text: t("model.looking") }));
    let h;
    try { h = await call("ai.home"); } catch (e) { return place.replaceChildren(bad(e)); }
    if (h.fetch && !h.fetch.done) return follow();
    const own = async (op, args) => { try { await call(op, args); await follow(); } catch (e) { fail(e); } };
    const first = h.runner ? " " + t("model.runner", { size: kb(h.runner) }) : "";
    const all = [
      ...h.running.map(m => ({ group: "model.g.running", name: m.name + " · " + m.program, say: t("model.s.running", { p: m.program }), act: t("model.use"),
        go: async () => { try { await call("ai.change", { mode: "local", localUrl: m.url, localModel: m.model }); done(); } catch (e) { fail(e); } } })),
      ...h.here.map(m => ({ group: "model.g.here", name: m.name + " · " + kb(m.size), file: m.file, mine: m.mine, size: m.size, short: m.name, say: t("model.s.here") + (m.big ? " " + t("model.s.big") : "") + first, act: t("model.use"), go: () => own("ai.use", { file: m.file }) })),
      ...h.offers.map(m => ({ group: "model.g.offers", name: m.name + " · " + kb(m.size) + (m.best ? " · " + t("model.best") : ""), best: m.best, id: m.id, size: m.part, short: m.name,
        say: t("model.a." + m.id) + " " + t("model.s.offer", { size: kb(m.size), folder: m.folder, maker: m.maker }) + first + (m.part ? " " + t("model.s.part", { size: kb(m.part) }) : ""), act: t("model.get", { size: kb(m.size - m.part + h.runner) }), go: () => own("ai.get", { id: m.id }) }))];
    const pick = el("select", { "aria-label": t("model.pick") }, ["model.g.running", "model.g.here", "model.g.offers"].map(g => {
      const mine = all.map((m, i) => [m, i]).filter(([m]) => m.group === g);
      return mine.length ? el("optgroup", { label: t(g) }, mine.map(([m, i]) => el("option", { value: i, text: m.name }))) : null;
    }));
    const say = el("p", { class: "muted", role: "status" }), act = el("div", { class: "row wrap" });
    // Only what Messiah downloaded can be deleted, and it asks first, in the same place.
    const remove = m => act.replaceChildren(el("span", { text: t("model.sure", { m: m.short, size: kb(m.size) }) }),
      btn("danger", "ban", t("model.delete"), async () => {
        try { await call("ai.delete", m.file ? { file: m.file } : { id: m.id }); toast(t("model.deleted", { size: kb(m.size) })); (gone || look)(); } catch (e) { fail(e); draw(); }
      }), btn("quiet", "check", t("model.keep"), () => draw()));
    const draw = () => {
      const m = all[pick.value];
      say.textContent = m ? m.say : "";
      act.replaceChildren(...[m ? btn("primary", "check", m.act, m.go) : null, m && (m.mine || m.id && m.size) ? btn("quiet", "ban", t(m.mine ? "model.delete" : "model.deletePart"), () => remove(m)) : null, btn("quiet", "fileText", t("model.file"), async () => { const file = await call("ai.pick").catch(fail); if (file) own("ai.use", { file }); }),
        btn("quiet", "search", t("model.again"), () => look())].filter(Boolean));
    };
    // What is chosen now; else what runs, what is here, and last what would have to be downloaded.
    const start = [all.findIndex(m => m.file && m.file === h.chosen), h.running.length ? 0 : -1, all.findIndex(m => m.file && !h.here.find(x => x.file === m.file).big), all.findIndex(m => m.best), 0].find(i => i >= 0);
    pick.value = start;
    pick.onchange = draw;
    place.replaceChildren(...[error ? bad(error) : null, el("p", { text: t("model.pick") }), pick, say, h.weak && !h.running.length ? el("p", { class: "muted", text: t("model.weak") }) : null, act].filter(Boolean));
    draw();
  };
  await look();
}

function renderAdvice(text) {
  const out = [];
  let para = [];
  const flush = () => { if (para.length) out.push(el("p", { text: para.join("\n") })); para = []; };
  for (const raw of text.split("\n")) {
    const line = raw.replace(/^[#*\s]+|[*:\s]+$/g, "");
    if (AdviceHeads.some(h => h.toLowerCase() === line.toLowerCase())) { flush(); out.push(el("h3", { text: line })); }
    else if (raw.trim()) para.push(raw.replace(/\*\*/g, ""));
    else flush();
  }
  flush();
  return out;
}

// --- Devices -------------------------------------------------------------------------------------------------

// The same words for a device on its page and in the living picture.
const deviceName = x => x.given || x.name || x.maker || t("devices.unknown");
// What it is, in one line. "Changing address" says nothing more once the device has told what it is.
const deviceAbout = x => {
  const random = (parseInt(x.mac.slice(0, 2), 16) & 2) !== 0;
  return [x.given && x.name, x.kind && t("devices.kind." + x.kind), x.model,
    (x.kind || x.model) && random ? null : (x.given || x.name) ? x.maker || t("devices.unknown") : null].filter(Boolean).join(" · ");
};
const deviceState = x => x.online ? t("devices.online") : x.last ? t("devices.lastSeen", { t: when(x.last) }) : t("devices.offline");
async function renameDevice(x, then) {
  const name = await askText(t("devices.renameAsk"), x.given || x.name, t("devices.rename"));
  if (name === null) return;
  try { await call("nameDevice", { mac: x.mac, name: name.trim() }); then(); } catch (e) { fail(e); }
}

// --- The sites you have an account at, and whether they leaked -----------------------------------------------------

/// In a few words, for the overview and the shield.
function sitesNow(mine) {
  const wait = mine.filter(x => x.leaks.length && !x.done).length;
  return { wait, text: !mine.length ? t("sites.card.none") : wait ? t(wait === 1 ? "sites.card.leaked1" : "sites.card.leaked", { n: wait }) : t("sites.card.ok") };
}

/// Your e-mail address: asked about only when you press the button. Then what was found, the passwords first.
async function mailPart(box) {
  const field = el("input", { type: "email", placeholder: t("mails.hint"), "aria-label": t("mails.hint"), autocomplete: "off", spellcheck: "false", maxlength: "200" }), keep = el("input", { type: "checkbox" });
  const go = el("button", { class: "btn primary", type: "submit", text: t("mails.check") }), answer = el("div", { class: "sites", role: "status" }), list = el("div", { class: "sites" });
  const line = l => el("li", null, el("strong", { text: l.site }), " · " + (l.date || t("mails.noDate")) + (l.lost.length ? " · " + l.lost.map(k => t("sites.lost." + k)).join(", ") : "") + (l.sure ? "" : " · " + t("sites.unsure")));
  const card = (address, leaks, more, acts) => {
    const n = leaks.length, p = leaks.filter(l => l.lost.includes("password")).length;
    return el("section", { class: "site mail" + (p ? " wait" : "") }, el("div", null, el("strong", { text: address }),
      el("p", { class: n ? "" : "muted", text: !n ? t("mails.clean") : t(n === 1 ? "mails.found1" : "mails.found", { n }) + (p ? " " + t(p === 1 ? "mails.password1" : "mails.password", { n: p }) : "") }),
      p ? el("p", { class: "do", text: t("mails.do") }) : null,
      n ? el("details", { open: more || null }, el("summary", { text: t("mails.which") }), el("ul", null, leaks.map(line))) : null), acts ? el("div", { class: "row" }, acts) : null);
  };
  const draw = kept => list.replaceChildren(...kept.map(k => card(k.address, k.leaks, false, el("button", { class: "btn quiet", text: t("mails.forget"), onclick: async () => { try { draw(await call("mails.forget", { address: k.address })); } catch (e) { fail(e); } } }))));
  box.append(el("h2", { text: t("mails.title") }),
    el("form", { class: "row wrap site-add", onsubmit: async e => {
      e.preventDefault();
      if (!field.value.trim() || go.disabled) return;
      go.disabled = true; answer.replaceChildren(el("p", { class: "muted", text: t("mails.asking") }));
      try {
        const d = await call("mails.check", { address: field.value, remember: keep.checked }), kept = d.kept.some(k => k.address === d.address);
        draw(d.kept);
        answer.replaceChildren(...(d.state === "busy" || d.state === "failed" ? [el("p", { class: "bad", text: t("mails." + d.state) })] : kept ? [] : [card(d.address, d.leaks, true)]));
        if (kept) { field.value = ""; list.querySelectorAll("details").forEach((x, i) => { if (d.kept.filter(k => k.leaks.length)[i]?.address === d.address) x.open = true; }); }
      } catch (err) { answer.replaceChildren(); fail(err); }
      go.disabled = false;
    } }, field, go, el("label", { class: "check" }, keep, t("mails.remember"))),
    el("p", { class: "muted small", text: t("mails.where") }), answer, list);
  draw(await call("mails"));
}

/// Never asks for a password. The names of your sites stay on this computer.
async function viewSites(box) {
  const list = el("div", { class: "sites" }), hits = el("div", { class: "row wrap site-hits" }), note = el("p", { class: "muted small", role: "status" });
  const name = el("input", { type: "text", placeholder: t("sites.hint"), "aria-label": t("sites.hint"), autocomplete: "off", spellcheck: "false", maxlength: "200" });
  const mails = el("div", { class: "mails" });
  let mine = [], known = 0, round = 0;
  const change = async (op, args) => { try { draw(await call(op, args)); } catch (e) { fail(e); } };
  const add = async domain => { if (!domain.trim()) return; round++; name.value = ""; suggest([]); await change("sites.add", { domain }); name.focus(); };
  const chip = (domain, title) => el("button", { class: "chip", type: "button", onclick: () => add(domain) }, "+ " + (title && title.toLowerCase() !== domain.split(".")[0] ? title + " · " + domain : domain));
  const suggest = found => {
    const usual = [...(lang === "bg" ? ["abv.bg", "nap.bg"] : []), "facebook.com", "google.com", "linkedin.com", "adobe.com", "dropbox.com", "paypal.com"].map(domain => ({ domain }));
    hits.replaceChildren(...(name.value.trim() ? found : usual).filter(x => !mine.some(m => m.domain === x.domain)).map(x => chip(x.domain, x.title)));
  };
  const lost = l => l.lost.length ? l.lost.map(k => t("sites.lost." + k)).join(", ") : t("sites.lost.unknown");
  const month = d => new Date(d).toLocaleDateString(lang === "en" ? "en-GB" : "bg-BG", { month: "long", year: "numeric" }).replace(/\s*г\.$/, "");
  const draw = d => {
    mine = d.sites; known = d.known;
    list.replaceChildren(...mine.map(m => {
      const wait = m.leaks.length > 0 && !m.done, password = m.leaks.some(l => l.lost.includes("password"));
      return el("section", { class: "site" + (wait ? " wait" : "") },
        el("div", null, el("strong", { text: m.domain }),
          !known ? el("p", { class: "muted", text: t("sites.wait") }) : !m.leaks.length ? el("p", { class: "muted", text: t("sites.clean") }) : null,
          m.leaks.slice(0, 3).map(l => el("p", { class: wait ? "" : "muted", text: t("sites.leaked", { d: month(l.date), what: lost(l) }) + (l.sure ? "" : " " + t("sites.unsure")) })),
          wait ? el("p", { class: "do", text: t(password ? "sites.do" : "sites.doOther") }) : m.done ? el("p", { class: "muted small", text: t("sites.doneNote") }) : null),
        el("div", { class: "row" },
          m.leaks.length ? btn(wait ? "" : "quiet", "check", t(wait ? password ? "sites.changed" : "sites.seen" : "sites.undo"), () => change("sites.done", { domain: m.domain, on: wait })) : null,
          el("button", { class: "btn quiet", "aria-label": t("sites.remove") + ": " + m.domain, title: t("sites.remove"), text: "×", onclick: () => change("sites.remove", { domain: m.domain }) })));
    }));
    note.textContent = d.loading ? t("sites.loading") : !known ? t("sites.offline") : d.at ? t("sites.at", { t: when(d.at) }) : "";
    if (!name.value.trim()) suggest([]);
  };
  name.addEventListener("input", async () => {
    const q = name.value.trim(), now = ++round;
    if (q.length < 2) return suggest([]);
    try { const found = await call("sites.find", { q }); if (now === round) suggest(found); } catch (e) { fail(e); }
  });
  box.append(el("h1", { class: "page-title", text: t("sites.title") }), mails, el("h2", { text: t("sites.yours") }), el("p", { class: "help", text: t("sites.help") }),
    el("form", { class: "row wrap site-add", onsubmit: e => { e.preventDefault(); add(name.value); } }, name, el("button", { class: "btn primary", type: "submit", text: t("sites.add") })),
    hits, list, note,
    el("p", { class: "muted small", text: t("sites.never") }),
    el("div", { class: "row wrap" }, native ? btn("quiet", "mail", t("sites.mail"), () => call("app.openLeakPage").catch(fail)) : null, el("span", { class: "muted small", text: t("sites.source") })));
  await mailPart(mails);
  draw(await call("sites", { load: true }));
  // The list is fetched the first time; it takes a few seconds.
  for (let i = 0; i < 30 && !known && box.isConnected; i++) {
    await new Promise(r => setTimeout(r, 1000));
    if (!box.isConnected) break;
    const d = await call("sites", { load: true });
    draw(d);
    if (!d.loading) break;
  }
}

async function viewDevices(box, opts) {
  box.append(el("p", { class: "help", text: t("devices.help") }));
  const d = await call("devices");
  // Devices and names are asked in the background: the list fills up by itself while this screen is open.
  const mark = el("span", { hidden: true });
  box.append(mark, el("p", { class: "muted", role: "status", text: d.searching ? t("devices.searching") : t("devices.checked") }));
  const again = opts.again || 0;
  const refresh = () => {
    if (current !== "devices" || !mark.isConnected) return;
    if (document.querySelector(".modal-scrim")) { setTimeout(refresh, 3000); return; } // you are typing a name
    const list = listBox(), top = list.scrollTop;
    Promise.resolve(show("devices", { again: again + 1 })).then(() => { if (current === "devices") list.scrollTop = top; });
  };
  if (again < 40) setTimeout(refresh, d.looking ? 5000 : 30000);
  const rename = x => renameDevice(x, () => show("devices")), about = deviceAbout;
  for (const net of d.networks) {
    box.append(el("h2", { text: net }));
    const routers = d.routers.filter(r => r.net === net);
    const devices = d.devices.filter(x => x.net === net).sort((a, b) => (b.online - a.online) || String(a.ip).localeCompare(String(b.ip), undefined, { numeric: true }));
    const items = routers.map(r => el("li", { class: "device router" },
      el("strong", { text: t("devices.router") }), el("span", { text: r.ip }), el("span", { class: "muted mono", text: r.mac }), el("span", { class: "muted", text: [r.maker, r.model].filter(Boolean).join(" · ") })));
    for (const x of devices)
      items.push(el("li", { class: "device" + (x.online ? "" : " away") },
        el("div", { class: "who" },
          el("strong", { text: deviceName(x), title: x.given ? t("devices.given") : x.name ? t("devices.nameFrom." + x.nameFrom) : "" }),
          about(x) ? el("span", { class: "muted", text: about(x) }) : null),
        el("span", { text: x.ip || "" }),
        el("span", { class: "muted mono", text: x.mac }),
        el("span", { class: "muted", text: deviceState(x) + (x.since ? " · " + t("devices.since", { d: day(x.since) }) : "") }),
        el("button", { class: "btn quiet", text: t("devices.rename"), onclick: () => rename(x) })));
    box.append(items.length ? el("ul", { class: "devices" }, items) : el("p", { class: "muted", text: t("devices.empty") }));
  }
  if (!d.networks.length) box.append(el("p", { class: "muted", text: t("devices.empty") }));

  box.append(el("h2", { text: t("devices.usb") }), el("p", { class: "help", text: t("devices.usbHelp") }));
  box.append((d.usb || []).length ? el("ul", { class: "devices usb" }, d.usb.map(x => el("li", { class: "device" + (x.here ? "" : " away") },
    el("div", { class: "who" }, el("strong", { text: x.name }), el("span", { class: "muted", text: t("devices.usb." + x.kind) })),
    el("span", { text: x.here ? t("devices.usbHere", { t: when(x.last) }) : t("devices.usbLast", { t: when(x.last) }) }),
    el("span", { class: "muted", text: t("devices.since", { d: day(x.first) }) })))) : el("p", { class: "muted", text: t("devices.usbEmpty") }));
}

// --- What starts with Windows (read only) ------------------------------------------------------------------------

const StartGroups = ["login", "task", "service", "deep"];
const SettingGroups = ["hosts", "proxy", "dns", "root-cert", "extension", "defender"];

async function viewStartup(box, opts) {
  const tab = opts.tab || "start";
  box.append(el("h1", { class: "page-title", text: t("startup.title") }),
    el("div", { class: "toolbar" }, ["start", "background", "settings"].map(x =>
      el("button", { class: "chip" + (tab === x ? " on" : ""), text: t("startup.tab." + x), onclick: () => show("startup", { tab: x }) }))),
    el("p", { class: "help", text: t("startup.help." + tab) }), moreOf("startup.help." + tab));
  if (tab === "background") return viewBackground(box);
  const wait = el("p", { class: "muted", text: t("startup.loading") });
  box.append(wait);
  const d = await call("startup");
  wait.remove();
  const fresh = [...d.items, ...d.settings].filter(x => x.new);

  if (fresh.length) {
    box.append(el("div", { class: "startup-new" },
      el("h2", { text: t("startup.fresh", { n: fresh.length }) }),
      el("p", { class: "muted", text: d.viewed ? t("startup.freshSince", { d: when(d.viewed) }) : t("startup.freshFirst") }),
      el("ul", { class: "plain" }, fresh.map(x => el("li", null,
        el("button", { class: "link", text: x.name, onclick: () => x.group in StartGroupSet ? openStartItem(x, d) : openSetting(x) }),
        el("span", { class: "muted small", text: " · " + (x.where || t("startup.g." + x.group)) + " · " + when(x.changed || x.since) }))))));
  }
  // What is on screen now counts as seen: next time only what changed after this shows as new.
  call("startup.seen").catch(() => {});

  if (tab === "settings") {
    for (const g of SettingGroups) {
      const rows = d.settings.filter(x => x.group === g);
      box.append(el("h2", { text: t("startup.g." + g) }), el("p", { class: "muted small", text: t("startup.gh." + g) }));
      box.append(rows.length ? el("ul", { class: "startup" }, rows.map(x => settingRow(x))) : el("p", { class: "muted", text: t("startup.none." + g) }));
    }
    return;
  }

  for (const g of StartGroups) {
    const rows = d.items.filter(i => i.group === g);
    const theirs = rows.filter(i => !i.windows), windows = rows.filter(i => i.windows);
    if (!rows.length && g !== "deep") continue;
    box.append(el("h2", { text: t("startup.g." + g) }), el("p", { class: "muted small", text: t("startup.gh." + g) }));
    if (theirs.length) box.append(el("ul", { class: "startup" }, theirs.map(i => startRow(i, d))));
    else box.append(el("p", { class: "muted", text: t(g === "deep" ? "startup.deepClean" : "startup.onlyWindows") }));
    if (windows.length)
      box.append(el("details", { class: "windows-part" }, el("summary", { text: t("startup.windows", { n: windows.length }) }),
        el("ul", { class: "startup" }, windows.map(i => startRow(i, d)))));
  }
}

const StartGroupSet = { login: 1, task: 1, service: 1, deep: 1 };

// --- What Windows does on its own, over the last 24 hours ---------------------------------------------------------

function hourScore(h) { return h.starts + h.reads + (h.sent + h.sentHome) / 102400; }

async function viewBackground(box) {
  const d = await call("windows.day");
  const busy = d.activities.filter(a => a.starts + a.sent + a.sentHome + a.reads > 0);
  const idle = d.activities.filter(a => !busy.includes(a));
  if (!busy.length) box.append(el("p", { class: "muted", text: t("win.empty") }));
  const top = Math.max(1, ...busy.flatMap(a => a.hours.map(hourScore)));
  box.append(el("ul", { class: "startup win" }, busy.sort((a, b) => b.hours.reduce((s, h) => s + hourScore(h), 0) - a.hours.reduce((s, h) => s + hourScore(h), 0))
    .map(a => el("li", { class: "start-item win-item", onclick: () => openActivity(a) },
      el("div", { class: "start-main" },
        el("div", null, el("strong", { text: t("win.k." + a.id) }), a.signals ? el("span", { class: "pill new", text: t("win.signals", { n: a.signals }) }) : null),
        el("div", { class: "muted small", text: t("win.d." + a.id) }),
        strip(a, top),
        el("div", { class: "small", text: activityLine(a) }))))));
  if (idle.length) box.append(el("p", { class: "muted small", text: t("win.idle", { list: idle.map(a => t("win.k." + a.id)).join(", ") }) }));
}

/** 24 small bars, one per hour; the taller, the busier. */
function strip(a, top) {
  const bars = a.hours.map(h => {
    const v = hourScore(h);
    const bar = el("span", { class: "bar" + (v ? "" : " none"), title: h.hour.slice(11, 16) + " · " + hourLine(h) });
    bar.style.height = v ? Math.max(12, Math.round(100 * Math.sqrt(v / top))) + "%" : "";
    return bar;
  });
  const labels = a.hours.map((h, i) => el("span", { text: i % 6 === 0 ? h.hour.slice(11, 13) : "" }));
  return el("div", { class: "strip-box" }, el("div", { class: "strip" }, bars), el("div", { class: "strip-hours" }, labels));
}

function hourLine(h) {
  const parts = [];
  if (h.starts) parts.push(t("win.starts", { n: h.starts }));
  if (h.sent) parts.push(t("win.sent", { b: kb(h.sent) }));
  if (h.sentHome) parts.push(t("win.home", { b: kb(h.sentHome) }));
  if (h.reads) parts.push(t("win.reads", { n: h.reads }));
  return parts.join(" · ") || t("win.quiet");
}

function activityLine(a) {
  const line = hourLine(a);
  return a.to.length ? line + " · " + t("win.to", { list: a.to.slice(0, 3).map(x => x.where).join(", ") }) : line;
}

function openActivity(a) {
  const active = a.hours.filter(h => hourScore(h) > 0);
  const facts = { activity: t("win.k." + a.id), meaning: t("win.d." + a.id), last24h: hourLine(a), programs: a.programs,
    sentTo: a.to.map(x => x.where + " " + kb(x.bytes)), activeHours: active.map(h => h.hour.slice(11, 16) + " " + hourLine(h)), signalsFromTheseProgramsToday: a.signals };
  const actions = el("div", { class: "row wrap" }, btn("ai", "sparkle", t("startup.ask"), () => openAdvisor({ startup: facts }, t("win.k." + a.id))));
  if (a.signals && a.programs.length) actions.append(btn("", "search", t("win.findSignals"), () => { closeDrawer(); startSearch(a.programs[0]); }));
  openDrawer(el("div", { class: "detail" },
    el("div", { class: "tag gray" }, icon("status"), t("win.tag")),
    el("h2", { text: t("win.k." + a.id) }),
    el("p", { text: t("win.d." + a.id) }),
    el("p", { class: "muted", text: t("win.why." + a.id) }),
    el("dl", { class: "facts" },
      el("dt", { text: t("win.total") }), el("dd", { text: hourLine(a) }),
      a.programs.length ? [el("dt", { text: t("win.programs") }), el("dd", { class: "mono", text: a.programs.join(", ") })] : null,
      a.to.length ? [el("dt", { text: t("win.where") }), el("dd", null, el("ul", { class: "plain" }, a.to.map(x => el("li", { text: x.where + " · " + kb(x.bytes) }))))] : null),
    active.length ? el("details", null, el("summary", { text: t("win.byHour", { n: active.length }) }),
      el("ul", { class: "plain" }, active.map(h => el("li", { text: h.hour.slice(11, 16) + " · " + hourLine(h) })))) : null,
    actions,
    el("p", { class: "muted small", text: t("win.note") })));
}

function levelDot(level) { return el("span", { class: "dot " + ["ok", "yellow", "red"][level || 0] }); }

function sinceText(x, d) {
  if (!x.since) return t("startup.beforeMessiah");
  return t("startup.since", { d: day(x.since) });
}

function startRow(i, d) {
  return el("li", { class: "start-item" + (i.on ? "" : " off"), onclick: () => openStartItem(i, d) },
    levelDot(i.level),
    el("div", { class: "start-main" },
      el("div", null, el("strong", { text: i.name }), i.new ? el("span", { class: "pill new", text: t("startup.newPill") }) : null,
        i.on ? null : el("span", { class: "pill", text: t("startup.offPill") })),
      el("div", { class: "muted small mono cut", text: i.command }),
      i.flags.length && i.level > 0 ? el("div", { class: "small flag-line" + (i.level > 1 ? " red" : ""), text: i.flags.filter(f => f.level > 0).map(f => f.text).join(" ") }) : null),
    el("div", { class: "start-side muted small" },
      el("div", { text: i.windows ? "Windows" : i.signer || t("startup.unsigned") }),
      el("div", { text: sinceText(i, d) })));
}

function settingRow(x) {
  return el("li", { class: "start-item", onclick: () => openSetting(x) },
    levelDot(x.level),
    el("div", { class: "start-main" },
      el("div", null, el("strong", { text: x.name }), x.new ? el("span", { class: "pill new", text: t("startup.newPill") }) : null),
      el("div", { class: "muted small mono cut", text: x.value }),
      x.flags.length ? el("div", { class: "small flag-line" + (x.level > 1 ? " red" : ""), text: x.flags.map(f => f.text).join(" ") }) : null),
    el("div", { class: "start-side muted small" }, el("div", { text: sinceText(x) })));
}

function openStartItem(i, d) {
  const facts = { group: i.group, where: i.where, name: i.name, command: i.command, file: i.file, signer: i.windows ? "Windows" : i.signer || null,
    on: i.on, missing: i.missing, firstSeenByMessiah: i.since || "before Messiah was installed", lastChanged: i.changed || null,
    marks: i.flags.map(f => f.text) };
  const actions = el("div", { class: "row wrap" });
  actions.append(btn("ai", "sparkle", t("startup.ask"), () => openAdvisor({ startup: facts }, i.name)));
  if (i.signal) actions.append(btn("", "bell", t("startup.toSignal"), () => openSignal(i.signal)));
  const checked = el("div");
  if (i.file && i.file.includes("\\") && !i.missing) actions.append(checkFileButton(i.file, checked));
  const again = async () => { const fresh = await call("startup"); const now = fresh.items.find(x => x.key === i.key); show("startup", { tab: "start" }); if (now) openStartItem(now, fresh); };
  if (i.canOff) actions.append(btn("danger", "power", t("act.noStart"), async () => {
    if (!await ask(t("confirm.startOff", { name: i.name }) + (i.group === "service" ? " " + t("confirm.startOffService") : ""), t("act.noStart"))) return;
    try { await call("startup.off", { key: i.key }); toast(t("done.noStart")); await again(); } catch (e) { fail(e); }
  }));
  if (i.measure) actions.append(btn("", "history", t("act.startOn"), async () => {
    try { await call("unblock", { id: i.measure }); toast(t("done.startOn")); await again(); } catch (e) { fail(e); }
  }));
  openDrawer(el("div", { class: "detail" },
    el("div", { class: "tag " + ["gray", "yellow", "red"][i.level || 0] }, icon("power"), i.where),
    el("h2", { text: i.name }),
    i.flags.length ? el("div", { class: "sec" }, el("h3", { text: t("startup.marks") }),
      el("ul", { class: "plain" }, i.flags.map(f => el("li", null, levelDot(f.level), " " + f.text)))) : null,
    el("dl", { class: "facts" },
      el("dt", { text: t("startup.command") }), el("dd", { class: "mono", text: i.command }),
      i.file ? [el("dt", { text: t("startup.file") }), el("dd", { class: "mono", text: i.file + (i.missing ? " — " + t("startup.missing") : "") })] : null,
      el("dt", { text: t("startup.signer") }), el("dd", { text: i.windows ? "Windows" : i.signer || t("startup.unsigned") }),
      el("dt", { text: t("startup.state") }), el("dd", { text: i.on ? t("startup.on") : t("startup.off") }),
      el("dt", { text: t("startup.seenSince") }), el("dd", { text: sinceText(i, d) }),
      i.changed && i.changed !== i.since ? [el("dt", { text: t("startup.changed") }), el("dd", { text: when(i.changed) })] : null),
    actions, checked,
    el("p", { class: "muted small", text: i.measure ? t("startup.offByMessiah") : i.canOff ? t("startup.canOff") : i.windows ? t("startup.windowsOwn") : !i.on ? t("startup.offElsewhere") : t("startup.cannotOff") })));
}

function openSetting(x) {
  const facts = { group: x.group, name: x.name, value: x.value, firstSeenByMessiah: x.since || "before Messiah was installed", marks: x.flags.map(f => f.text) };
  const actions = el("div", { class: "row wrap" });
  actions.append(btn("ai", "sparkle", t("startup.ask"), () => openAdvisor({ startup: facts }, x.name)));
  if (x.signal) actions.append(btn("", "bell", t("startup.toSignal"), () => openSignal(x.signal)));
  openDrawer(el("div", { class: "detail" },
    el("div", { class: "tag " + ["gray", "yellow", "red"][x.level || 0] }, icon("fileText"), t("startup.g." + x.group)),
    el("h2", { text: x.name }),
    el("p", { class: "muted", text: t("startup.gh." + x.group) }),
    x.flags.length ? el("ul", { class: "plain" }, x.flags.map(f => el("li", null, levelDot(f.level), " " + f.text))) : null,
    el("dl", { class: "facts" },
      el("dt", { text: t("startup.value") }), el("dd", { class: "mono", text: x.value }),
      el("dt", { text: t("startup.seenSince") }), el("dd", { text: sinceText(x) })),
    actions,
    el("p", { class: "muted small", text: t("startup.settingReadOnly") })));
}

// --- Settings -------------------------------------------------------------------------------------------------

async function viewSettings(box, opts) {
  const tab = opts.tab || "notify";
  const tabs = ["notify", "rules", "guards", "normal", "measures", "advisor", "files", "update", "language", "about"];
  const pics = { notify: "bell", rules: "list", guards: "folderLock", normal: "check", measures: "ban", advisor: "sparkle", files: "fileText", update: "download", language: "globe", about: "info" };
  box.append(el("div", { class: "tabs" }, tabs.map(x =>
    el("button", { class: "chip" + (x === tab ? " on" : ""), onclick: () => show("settings", { tab: x }) }, icon(pics[x]), t("settings." + x)))));
  const body = el("div", { class: "tab-body" });
  box.append(body);
  await ({ notify: tabNotify, rules: tabRules, guards: tabGuards, normal: tabNormal, measures: tabMeasures, advisor: tabAdvisor, files: tabFiles, update: tabUpdate, language: tabLanguage, about: tabAbout })[tab](body, opts);
}

async function tabNotify(box) {
  box.append(el("p", { class: "help", text: t("notify.help") }));
  const d = await call("notify");
  const again = () => { const top = listBox().scrollTop; show("settings", { tab: "notify" }).then(() => { listBox().scrollTop = top; }); };
  const set = async (op, args) => { try { await call(op, args); } catch (e) { fail(e); } again(); };
  box.append(el("div", { class: "modes", role: "radiogroup", "aria-label": t("settings.notify") }, ["red", "balanced", "all"].map(m =>
    el("button", { class: "mode " + m + (d.mode === m ? " on" : ""), role: "radio", "aria-checked": d.mode === m ? "true" : "false", onclick: () => { if (d.mode !== m) set("setNotify", { value: m }); } },
      el("strong", null, el("i", { class: "dot" }), t("notify." + m)),
      el("span", { text: t("notify." + m + ".what") }),
      el("span", { class: "muted small", text: t("notify.week", { n: d.week[m] }) }),
      d.mode === m ? el("span", { class: "chosen small", text: "✓ " + t("notify.chosen") }) : null))));
  box.append(el("p", { class: "help", text: t("notify.ask") }));
  box.append(el("h2", { text: t("notify.levels") }), el("p", { class: "help", text: t("notify.look") }), el("ul", { class: "levels" }, ["now", "later", "info"].map(l =>
    el("li", null, el("i", { class: "dot " + l }), el("strong", { text: t("notify.level." + l) }), el("span", { class: "muted", text: t("notify.level." + l + ".what") })))),
    btn("quiet", "bell", t("notify.sample"), () => call("app.sampleNotice").catch(fail)));
  box.append(el("h2", { text: t("notify.each") }), el("p", { class: "help", text: t("notify.eachHelp") }));
  for (const g of ["files", "commands", "net", "system", "devices", "messiah"]) {
    const rs = d.rules.filter(r => (r.group || "messiah") === g);
    if (!rs.length) continue;
    box.append(el("h3", { class: "rule-group", text: t("rules.g." + g) }));
    box.append(el("ul", { class: "rules" }, rs.map(r => el("li", null,
      el("span", { class: "rule-ico" }, kindIcon(r.kind)),
      el("div", null, el("strong", { text: r.name }), el("span", { class: "muted", text: r.on ? r.meaning : t("notify.ruleOff") })),
      r.locked ? el("span", { class: "muted small", text: t("notify.always") })
        : el("select", { class: "pick", "aria-label": r.name, disabled: !r.on, onchange: e => set("setNotifyRule", { kind: r.kind, value: e.target.value }) },
          ["template", "always", "never"].map(c => el("option", { value: c, selected: r.choice === c, text: t("notify." + c) })))))));
  }
}
async function tabRules(box) {
  box.append(el("p", { class: "help" }, t("rules.help") + " ", el("button", { class: "btn quiet small", text: t("rules.toNotify"), onclick: () => show("settings", { tab: "notify" }) })));
  const rules = await call("rules");
  const order = ["files", "commands", "net", "system", "devices", "messiah"];
  const groups = order.map(g => [g, rules.filter(r => (r.group || "messiah") === g)]).filter(([, rs]) => rs.length);
  for (const [g, rs] of groups) {
    const off = rs.filter(r => !r.on).length;
    box.append(el("h3", { class: "rule-group" }, t("rules.g." + g),
      el("span", { class: "muted small", text: off ? t("rules.offCount", { n: off }) : "" })));
    box.append(ruleList(rs));
  }
}

function ruleList(rules) {
  return el("ul", { class: "rules" }, rules.map(r => el("li", null,
    el("span", { class: "rule-ico" }, kindIcon(r.kind)),
    el("div", null, el("strong", { text: r.name }), el("span", { class: "muted", text: r.meaning })),
    r.canTurnOff
      ? el("label", { class: "switch" }, el("input", { type: "checkbox", checked: r.on, onchange: async e => {
          try { await call("setRule", { kind: r.kind, on: e.target.checked }); loadStatus(); } catch (err) { e.target.checked = !e.target.checked; fail(err); }
        } }), el("i"))
      : el("span", { class: "muted small", text: t("rules.locked") }))));
}

/// Whether a guarded folder is on pause (a locked one is then open), and how to say it.
function guardState(g) {
  const until = g.pausedUntil ? new Date(g.pausedUntil) : null, paused = !!until && until > new Date(), forever = paused && until.getFullYear() > 9000;
  const time = paused ? until.toLocaleTimeString(lang, { hour: "2-digit", minute: "2-digit" }) : "";
  return { paused, forever, until, text: !paused ? t(g.locked ? "guards.locked" : "guards.on")
    : forever ? t(g.locked ? "guards.unlockedForever" : "guards.pausedForever") : t(g.locked ? "guards.unlockedUntil" : "guards.pausedUntil", { t: time }) };
}

/// The words and the bar of one folder while Windows locks or unlocks it, and the way to start that. Windows goes
/// through every file, which takes a while in a big folder: the guard is asked how far it is.
/// row: what is switched off meanwhile. again: draws everything anew. tick: hears each new word.
function lockWork(g, text, row, again, tick) {
  const bar = el("i"), track = el("div", { class: "lock-bar", role: "progressbar", "aria-valuemin": "0", "aria-valuemax": "100", "aria-label": g.path, hidden: true }, bar);
  const said = el("span", { class: "muted small", text }), say = words => { said.textContent = words; if (tick) tick(words); };
  const off = () => row().querySelectorAll("button, select, input").forEach(x => { x.disabled = true; });
  const watch = async () => {
    let on = null;
    for (;;) {
      if (!said.isConnected) return;
      let w;
      try { w = await call("lockState", { path: g.path }); } catch (e) { again(); return fail(e); }
      if (!w.working) {
        if (w.error) fail(new Error(w.error));
        if (w.stillOpen) toast(t("guards.stillOpen", { n: w.stillOpen }));
        if (on === null && !w.error || !said.isConnected) return;
        bar.style.width = "100%";
        track.classList.remove("looking");
        say(t("guards.ready"));
        await new Promise(r => setTimeout(r, 700));
        if (said.isConnected) again();
        return;
      }
      if (!said.isConnected) return;
      if (on === null) off();
      on = w.on;
      track.hidden = false;
      track.classList.toggle("looking", w.percent == null);
      say(w.percent == null ? t("guards.looking") : t(on ? "guards.locking" : "guards.unlocking", { n: w.percent }));
      if (w.percent != null) { bar.style.width = w.percent + "%"; track.setAttribute("aria-valuenow", w.percent); }
      await new Promise(r => setTimeout(r, 400));
    }
  };
  const change = async (op, args) => {
    say(t("guards.asking"));
    off();
    try { await call(op, args); } catch (e) { again(); return fail(e); }
    again();
  };
  if (g.locked || g.rights) setTimeout(watch);
  return { said, track, change };
}

async function tabGuards(box, opts) {
  box.append(el("dl", { class: "guard-help" }, ["guards", "lock"].flatMap(k => [el("dt", { text: t("guards.h." + k) }), el("dd", { text: t("guards.h." + k + "Is") })])),
    el("details", { class: "help" }, el("summary", { text: t("more.know") }), el("ul", null, ["fast", "bait", "admin", "out"].map(k => el("li", { text: t("guards.h." + k) })))));
  box.append(el("button", { class: "btn primary", text: t("guards.add"), onclick: async () => {
    try {
      const path = await call("app.pickFolder");
      if (!path) return;
      await call("addGuard", { path, kill: true });
      show("settings", { tab: "guards" });
    } catch (e) { fail(e); }
  } }));
  const [guards, visits] = await Promise.all([call("guards"), call("guardVisits", { days: 7 })]);
  if (!guards.length) { box.append(el("p", { class: "muted", text: t("guards.empty") })); return; }
  const again = () => { loadStatus(); show("settings", { tab: "guards" }); };
  const run = async (op, args) => { try { await call(op, args); again(); } catch (e) { again(); fail(e); } };
  box.append(el("ul", { class: "rules guards" }, guards.map(g => {
    const { paused, text } = guardState(g), { said, track, change } = lockWork(g, text, () => said.closest("li"), again);
    const pause = el("select", { class: "pick", onchange: e => { if (e.target.value) (g.locked ? change : run)("pauseGuard", { path: g.path, minutes: Number(e.target.value) }); } },
      el("option", { value: "", text: t(g.locked ? "guards.unlock" : "guards.pause") }),
      el("option", { value: "10", text: t("guards.pause10") }),
      el("option", { value: "60", text: t("guards.pause60") }),
      el("option", { value: "0", text: t("guards.pauseOff") }));
    const allowed = (g.allow || []).map(x => el("span", { class: "pill", title: x }, x.split("\\").pop(),
      el("button", { class: "x", title: t("act.remove"), "aria-label": t("act.remove"), onclick: () => run("disallowGuard", { path: g.path, image: x }) }, "×")));
    return el("li", { class: (paused ? "paused" : "") + (opts.folder === g.path ? " on" : "") },
      el("span", { class: "rule-ico" }, icon(paused ? "pause" : "folderLock")),
      el("div", null,
        el("strong", { class: "mono", text: g.path }),
        said, track,
        allowed.length ? el("div", { class: "pills" }, el("span", { class: "muted small", text: t("guards.allowed") }), allowed) : null,
        guardVisits(g.path, visits.filter(v => v.folder === g.path.toLowerCase()))),
      el("div", { class: "guard-actions" },
        el("label", { class: "check" }, el("input", { type: "checkbox", checked: !!g.locked, onchange: e => change("lockGuard", { path: g.path, on: e.target.checked }) }), t("guards.lock")),
        el("label", { class: "check" }, el("input", { type: "checkbox", checked: g.kill, onchange: async e => { try { await call("setGuardKill", { path: g.path, kill: e.target.checked }); } catch (err) { e.target.checked = !e.target.checked; fail(err); } } }), t("guards.kill")),
        el("div", { class: "row" },
          paused ? btn("primary", "folderLock", t(g.locked ? "guards.lockNow" : "guards.resume"), () => (g.locked ? change : run)("pauseGuard", { path: g.path, minutes: -1 })) : pause,
          btn("", "check", t("guards.allow"), async () => {
            try { const image = await call("app.pickProgram"); if (image) run("allowGuard", { path: g.path, image }); } catch (e) { fail(e); }
          }),
          el("button", { class: "btn quiet", text: t("act.remove"), onclick: () => (g.locked ? change : run)("removeGuard", { path: g.path }) }))));
  })));
  box.querySelector(".guards li.on")?.scrollIntoView({ block: "nearest" }); // the folder you came for
}

/// The button for which files were read in a guarded folder, and the place they appear in.
function guardNames(path) {
  // The names are only in the guard's memory, so they are asked for when wanted and gone after a restart.
  const names = el("div", { class: "visit-names" });
  const which = btn("quiet", "fileText", t("guards.which"), async () => {
    if (names.firstChild) return names.replaceChildren();
    try {
      const files = await call("guardNames", { path });
      names.replaceChildren(
        files.length ? el("ul", { class: "plain" }, files.map(f => el("li", null, el("span", { class: "mono", text: f.file }), el("span", { class: "muted small", text: " " + when(f.at) + " · " + f.image.split("\\").pop() })))) : "",
        el("p", { class: "muted small", text: t(files.length ? "guards.names" : "guards.namesNone") }));
    } catch (e) { fail(e); }
  });
  return [which, names];
}

/// What the allowed programs read in one guarded folder.
function guardVisits(path, rows) {
  return el("details", { class: "visits" },
    el("summary", { text: t("guards.visits", { n: rows.reduce((n, v) => n + v.files, 0) }) }),
    rows.length ? el("ul", { class: "plain" }, rows.map(v => el("li", { title: v.image },
      el("strong", { text: v.program }), " · " + t("guards.visit", { today: v.today, n: v.files, t: when(v.last) })))) : null,
    rows.length ? guardNames(path) : null,
    el("p", { class: "muted small", text: t(rows.length ? "guards.visitsHelp" : "guards.visitsNone") }));
}

async function tabNormal(box) {
  box.append(el("p", { class: "help", text: t("normal.help") }));
  const rows = await call("normalList");
  if (!rows.length) { box.append(el("p", { class: "muted", text: t("normal.empty") })); return; }
  const again = () => show("settings", { tab: "normal" });
  const remove = async keys => { try { await call("unnormal", { keys }); again(); } catch (e) { fail(e); } };
  // The same thing many times (one program on many ports, one task changed again and again) is one row.
  const groups = new Map();
  for (const r of rows) {
    const name = r.title || r.key;
    if (!groups.has(name)) groups.set(name, []);
    groups.get(name).push(r);
  }
  const how = rs => rs.every(r => r.how === "user") ? t("normal.user") : rs.every(r => r.how !== "user") ? t("normal.learned") : t("normal.both");
  box.append(el("p", { class: "muted small", text: t("normal.count", { n: rows.length, g: groups.size }) }));
  box.append(el("ul", { class: "rules normal" }, [...groups].map(([name, rs]) => {
    const meta = how(rs) + " · " + day(rs[0].since) + (rs.length > 1 ? " · ×" + rs.length : "");
    const head = el("div", null, el("strong", { text: name }), el("span", { class: "muted small", text: meta }));
    const all = el("button", { class: "btn quiet", text: rs.length > 1 ? t("normal.removeAll", { n: rs.length }) : t("act.remove"), onclick: () => remove(rs.map(r => r.key)) });
    if (rs.length === 1) return el("li", null, el("div", null, head.firstChild, el("span", { class: "muted small", text: meta + " · " + keyDetail(rs[0].key) })), all);
    return el("li", { class: "group" },
      el("details", null, el("summary", null, head),
        el("ul", { class: "plain" }, rs.map(r => el("li", { class: "row" },
          el("span", { class: "muted small grow", text: keyDetail(r.key) + " · " + day(r.since) }),
          el("button", { class: "btn quiet small", text: t("act.remove"), onclick: () => remove([r.key]) }))))),
      all);
  })));
}

/// What tells one remembered thing from another of the same kind: "порт 24571", "Работен плот", "parsecd.exe".
function keyDetail(key) {
  const folders = leakFolders(key);
  if (folders) return key.split("|")[1].split(" › ").map(p => p.split("\\").pop()).join(" › ") + " · " + folders;
  const parts = key.split("|").slice(1).filter(p => p && !/^\d{15,}$/.test(p));
  if (key.startsWith("listen|") && /^\d+$/.test(parts[parts.length - 1] || "")) return t("normal.port", { p: parts[parts.length - 1] });
  const short = p => p.includes("\\") ? p.split("\\").pop() : p;
  return parts.map(p => p.split(" › ").map(short).join(" › ")).join(" · ").slice(0, 120);
}

async function tabMeasures(box) {
  box.append(el("p", { class: "help", text: t("measures.help") }));
  const rows = await call("measures", { active: false });
  if (!rows.length) { box.append(el("p", { class: "muted", text: t("measures.empty") })); return; }
  box.append(el("ul", { class: "rules" }, rows.map(m => el("li", null,
    el("div", null, el("strong", { text: t("measures." + m.kind) + ": " + (m.detail || "") }),
      el("span", { class: "muted small", text: when(m.ts) + " · " + (m.active ? t("measures.active") : t("measures.ended")) })),
    (m.kind === "block" || m.kind === "nostart") && m.active
      ? el("button", { class: "btn", text: t("act.undo"), onclick: async () => { await call("unblock", { id: m.id }).catch(fail); loadStatus(); show("settings", { tab: "measures" }); } })
      : null))));
}

async function tabAdvisor(box) {
  let cfg = await call("ai.settings");
  const again = () => show("settings", { tab: "advisor" });
  const save = async (change, msg) => {
    try { cfg = await call("ai.change", change); toast(msg || t("ai.saved")); again(); } catch (e) { fail(e); }
  };
  box.append(el("p", { class: "help", text: t("ai.help") }));
  const mode = m => el("button", { class: "chip" + (cfg.mode === m ? " on" : ""), text: t("ai.mode." + m), onclick: () => save({ mode: m }) });
  box.append(el("div", { class: "row" }, mode("off"), mode("local")));

  if (cfg.mode === "local") {
    const memory = el("div", { class: "ask-memory muted small" });
    if (cfg.ready) box.append(el("p", { class: "chosen", text: "✓ " + t("model.now", { m: cfg.name }) }), cfg.modelFile && !cfg.loaded ? el("p", { class: "muted", text: t("model.sleeps") }) : "", memory,
      el("div", { class: "row" }, btn("", "sparkle", t("ask.title"), () => openAsk())));
    drawMemory(memory);
    await modelPicker(box, () => { toast(t("ai.saved")); again(); }, again);
    const url = el("input", { type: "text", value: cfg.localUrl, placeholder: "http://127.0.0.1:1234/v1" });
    const model = el("input", { type: "text", value: cfg.localModel, placeholder: t("ai.localModelHint") });
    box.append(el("details", { class: "help" }, el("summary", { text: t("model.hand") }), el("p", { class: "muted", text: t("ai.localHelp") }),
      el("label", { class: "field" }, el("span", { text: t("ai.localUrl") }), url),
      el("label", { class: "field" }, el("span", { text: t("ai.localModel") }), model),
      el("button", { class: "btn primary", text: t("ai.save"), onclick: () => save({ localUrl: url.value, localModel: model.value }) })));
  }
}

async function tabUpdate(box) {
  const u = await call("update.state");
  const again = () => { if (document.body.contains(box)) show("settings", { tab: "update" }); };
  const busy = ["checking", "downloading", "verifying", "installing"].includes(u.phase);
  box.append(el("p", { class: "help", text: t("update.help") }));
  box.append(el("dl", { class: "facts" },
    el("dt", { text: t("about.version") }), el("dd", { text: u.current }),
    el("dt", { text: t("update.last") }), el("dd", { text: u.lastCheck ? new Date(u.lastCheck).toLocaleString(lang) : t("update.never") })));
  if (!u.signed) {
    box.append(el("p", { class: "note", text: t("update.unsigned") }));
    return;
  }
  box.append(el("ul", { class: "rules" }, el("li", null,
    el("div", null, el("strong", { text: t("update.daily") }), el("span", { class: "muted", text: t("update.dailyNote") })),
    el("label", { class: "switch" }, el("input", { type: "checkbox", checked: u.checkOn, onchange: async e => {
      try { await call("update.setCheck", { on: e.target.checked }); } catch (err) { fail(err); }
    } }), el("i"))), el("li", null,
    el("div", null, el("strong", { text: t("talks.lists") }), el("span", { class: "muted", text: t("talks.listsNote") }), moreOf("talks.listsNote")),
    el("label", { class: "switch" }, el("input", { type: "checkbox", checked: (await call("talks", { keys: [], days: 1 })).on, onchange: async e => {
      try { await call("talks.set", { on: e.target.checked }); } catch (err) { fail(err); }
    } }), el("i")))));

  if (busy) {
    const what = t("update.phase." + u.phase) + (u.phase === "downloading" ? ` ${u.percent}%` : "");
    box.append(el("p", { class: "note", text: what }));
    if (u.phase === "installing") box.append(el("p", { class: "muted", text: t("update.installingNote") }));
    setTimeout(again, 1500);
    return;
  }
  if (u.error) box.append(el("p", { class: "bad", text: u.error }));
  const check = el("button", { class: "btn", text: t("update.checkNow"), onclick: async () => {
    try { await call("update.check"); setTimeout(again, 300); } catch (e) { fail(e); }
  } });
  if (u.available) {
    const a = u.available;
    box.append(el("h3", { class: "sub", text: t("update.new") + " " + a.version }),
      el("p", { class: "muted", text: `${new Date(a.published).toLocaleDateString(lang)} · ${(a.size / 1048576).toFixed(0)} MB` }));
    if (a.notes) box.append(el("pre", { class: "story", text: a.notes }));
    box.append(el("p", { class: "muted", text: t("update.trust") }));
    box.append(el("div", { class: "row" },
      el("button", { class: "btn primary", text: t("update.install"), onclick: async () => {
        try { await call("update.install"); setTimeout(again, 300); } catch (e) { fail(e); }
      } }), check));
  } else {
    if (u.lastCheck && !u.error) box.append(el("p", { text: t("update.latest") }));
    box.append(el("div", { class: "row" }, check));
  }
}

async function tabLanguage(box) {
  box.append(el("p", { class: "help", text: t("language.help") }));
  const pick = l => el("button", { class: "chip" + (lang === l ? " on" : ""), text: l === "bg" ? "Български" : "English", onclick: async () => {
    lang = l;
    if (native) await call("app.setLang", { lang: l }).catch(() => {});
    applyWords();
    if (look !== "menu") showHome();
    show("settings", { tab: "language" });
  } });
  box.append(el("div", { class: "row" }, pick("bg"), pick("en")));
  box.append(el("h3", { class: "sub", text: t("look.title") }), el("p", { class: "help", text: t("look.help") }), looks(l => { if (l !== look) setLook(l); }));
  box.append(el("h3", { class: "sub", text: t("move.title") }), el("p", { class: "help", text: t("move.help") }),
    el("div", { class: "row" }, Home.modes.map(m => el("button", { class: "chip" + (Home.move === m ? " on" : ""), "aria-pressed": Home.move === m ? "true" : "false", text: t("move." + m),
      onclick: () => { Home.move = m; show("settings", { tab: "language" }); } }))));
}

// Checking a program by its fingerprint, with the person's own key. Only the fingerprint leaves the computer.
async function tabFiles(box) {
  const s = await call("filecheck.state");
  box.append(el("p", { class: "help", text: t("files.help") }));
  if (!s.hasKey) box.append(keySteps(() => show("settings", { tab: "files" })));
  box.append(el("ul", { class: "plain" }, ["files.p1", "files.p2", "files.p3"].map(k => el("li", { text: "• " + t(k) }))));
  if (s.hasKey) box.append(
    el("p", { class: "muted small", text: t("files.state", { n: s.today }) }),
    el("div", { class: "row wrap" },
      siteButton("files.site", {}),
      el("button", { class: "btn quiet", text: t("files.remove"), onclick: async () => {
        try { await call("filecheck.setKey", { key: "" }); toast(t("files.removed")); loadStatus(); show("settings", { tab: "files" }); } catch (e) { fail(e); }
      } })));
}

/// Opens a page of the service in your browser; only the real window can.
function siteButton(text, args) {
  return native ? el("button", { class: "btn quiet", text: t(text), onclick: () => call("app.openFileCheckPage", args) }) : null;
}

/// The way to a free key, in three steps; the same in the settings and under the button.
function keySteps(done) {
  const key = el("input", { type: "password", placeholder: t("files.keyHint"), "aria-label": t("files.key"), autocomplete: "off" });
  const save = async () => {
    if (!key.value.trim()) return;
    try { await call("filecheck.setKey", { key: key.value }); toast(t("files.saved")); loadStatus(); done(); } catch (e) { fail(e); }
  };
  return el("ol", { class: "steps" },
    el("li", null, el("span", { text: t("files.s1") }), siteButton("files.join", { join: true })),
    el("li", null, el("span", { text: t("files.s2") }), siteButton("files.getKey", {})),
    el("li", null, el("span", { text: t("files.s3") }), el("div", { class: "row wrap" }, key, el("button", { class: "btn primary", text: t("files.save"), onclick: save }))));
}

/// The "Check for viruses" button in a drawer: the answer goes under the buttons. Without a key it says how to get one.
function checkFileButton(path, holder) {
  const say = r => holder.replaceChildren(
    el("p", { class: r.bad > 0 ? "bad" : "muted", text: (r.text || t("files.noAnswer")) + (r.checked ? " " + t("files.when", { t: when(r.checked) }) : "") }),
    el("p", { class: "muted small", text: t("files.how") }),
    r.sha && r.known ? siteButton("files.see", { sha: r.sha }) || "" : "");
  // An answer from before is shown at once; nobody is asked for it.
  call("filecheck.known", { path }).then(r => { if (r && !holder.firstChild) say(r); }).catch(() => {});
  const check = async () => {
    holder.replaceChildren(el("p", { class: "muted", text: t("files.checking") }));
    try {
      if (!(await call("filecheck.state")).hasKey)
        return holder.replaceChildren(el("div", { class: "file-check" }, el("p", { text: t("files.need") }), keySteps(check)));
      say(await call("filecheck.check", { path }));
    } catch (e) { holder.replaceChildren(el("p", { class: "bad", text: e.message })); }
  };
  return btn("quiet", "shield", t("act.checkFile"), check);
}

async function tabAbout(box) {
  box.append(el("p", { class: "about", text: t("about.text") }), moreOf("about.text"));
  box.append(el("dl", { class: "facts" },
    el("dt", { text: t("about.version") }), el("dd", { text: status ? status.version : "?" }),
    el("dt", { text: t("about.data") }), el("dd", { class: "mono", text: "C:\\ProgramData\\Messiah" }),
    el("dt", { text: t("about.kept") }), el("dd", { text: t("about.keptText") })));
}

// --- Start ------------------------------------------------------------------------------------------------------

// --- Two looks: one picture, or a menu ---

const LOOKS = ["picture", "menu"];
const small = {
  picture: '<svg viewBox="0 0 160 90" aria-hidden="true"><ellipse class="p" cx="80" cy="48" rx="66" ry="32"/><ellipse class="l" cx="80" cy="46" rx="44" ry="20"/><path class="a" d="M80 30l12 4v9c0 8-6 12-12 15-6-3-12-7-12-15v-9z"/><circle class="m" cx="28" cy="36" r="7"/><circle class="m" cx="132" cy="36" r="7"/><circle class="m" cx="48" cy="68" r="8"/><circle class="m" cx="112" cy="68" r="8"/></svg>',
  menu: '<svg viewBox="0 0 160 90" aria-hidden="true"><rect class="p" x="8" y="8" width="40" height="74" rx="4"/><rect class="a" x="14" y="16" width="28" height="6" rx="3"/><rect class="m" x="14" y="28" width="24" height="5" rx="2.5"/><rect class="m" x="14" y="39" width="27" height="5" rx="2.5"/><rect class="m" x="14" y="50" width="20" height="5" rx="2.5"/><rect class="m" x="14" y="61" width="25" height="5" rx="2.5"/><rect class="p" x="56" y="8" width="96" height="34" rx="4"/><rect class="p" x="56" y="48" width="96" height="9" rx="3"/><rect class="p" x="56" y="61" width="96" height="9" rx="3"/><rect class="p" x="56" y="74" width="96" height="8" rx="3"/></svg>',
};
function looks(choose, chosen = look) {
  return el("div", { class: "looks" }, LOOKS.map(l => {
    const b = el("button", { class: "look", "data-look": l, "aria-pressed": l === chosen ? "true" : "false", onclick: () => choose(l) }, el("strong", { text: t("look." + l) }), el("span", { text: t("look." + l + ".is") }));
    b.insertAdjacentHTML("afterbegin", small[l]);
    return b;
  }));
}

/** The frame and the styles of a look, once, before anything is drawn. */
async function useLook(name) {
  look = LOOKS.includes(name) ? name : "menu";
  Home = look === "menu" ? Board : Table;
  const css = document.getElementById("look-css");
  await new Promise(done => { css.onload = css.onerror = done; css.href = look + ".css"; });
  document.body.prepend(document.getElementById("frame-" + look).content.cloneNode(true));
  (look === "menu" ? Menu : Find).begin();
  const other = document.getElementById("look-open");
  other.prepend(icon("look"));
  other.addEventListener("click", openLook);
}
async function saveLook(l) {
  if (native) await call("app.setLook", { look: l });
  else if (!live) try { localStorage.setItem("look", l); } catch { }
}
/** The button outside: straight to the two looks in Settings. */
async function openLook() {
  closeDrawer();
  await show("settings", { tab: "language" });
  document.querySelector(".looks")?.scrollIntoView({ block: "center" });
  document.querySelector('.look[aria-pressed="false"]')?.focus({ preventScroll: true });
}
/** The window is drawn anew; chosen in Settings, Settings is open again. */
async function setLook(l, back = true) {
  try { await saveLook(l); if (back) sessionStorage.setItem("reopen", "language"); } catch (e) { return fail(e); }
  const q = new URLSearchParams(location.search);
  if (!native && q.has("look")) { q.set("look", l); location.search = q; } else location.reload();
}
/** The first time: one question, two pictures. */
function askLook() {
  return new Promise(done => {
    const box = el("section", { id: "ask-look", role: "dialog", "aria-modal": "true", "aria-label": t("look.ask") }, el("h1", { text: t("look.ask") }), el("p", { class: "muted", text: t("look.ask.help") }),
      looks(l => { box.remove(); done(l); }, ""));
    document.body.append(box);
    box.querySelector("button").focus();
  });
}
// Messiah was here before the picture was: the menu stays, and a strip tells of the other look until you answer.
const lookIsNew = () => { try { return localStorage.getItem("newLook") === "tell"; } catch { return false; } };
function newLookStrip() {
  const over = () => { try { localStorage.removeItem("newLook"); } catch { } };
  const strip = el("div", { class: "update-strip look-strip", role: "status" }, icon("sparkle"), el("span", { text: t("look.new") }),
    el("button", { class: "btn", text: t("look.new.go"), onclick: () => { over(); setLook("picture", false); } }),
    el("button", { class: "btn quiet", text: t("look.new.no"), onclick: () => { over(); strip.remove(); } }));
  return strip;
}
async function findLook(saved) {
  const asked = new URLSearchParams(location.search).get("look");
  if (asked && !native) return asked;
  if (LOOKS.includes(saved)) return saved;
  if (!native) { let l; try { l = localStorage.getItem("look"); } catch { } return l || "picture"; }
  let s;
  try { s = await call("status"); } catch { return "menu"; } // the guard is away: asked another time
  let l = "menu";
  if (Date.now() - new Date(s.installed) > 86400000) { try { localStorage.setItem("newLook", "tell"); } catch { } }
  else l = await askLook();
  await saveLook(l).catch(() => {});
  return l;
}

async function start() {
  let saved = "";
  if (native) {
    try { const s = await call("app.settings"); if (s && s.lang) lang = s.lang; saved = s && s.look; } catch { }
  }
  await useLook(await findLook(saved));
  if (native) {
    // Opened by clicking a notification: go straight to that signal.
    try { const id = await call("app.takeOpen"); if (id === "update") setTimeout(() => show("settings", { tab: "update" }), 0); else if (id) setTimeout(() => openSignal(id), 0); } catch { }
  } else if (!live) {
    document.body.classList.add("demo");
  }
  applyWords();
  if (Check.on) return Check.run();
  await show("status");
  let reopen; try { reopen = sessionStorage.getItem("reopen"); sessionStorage.removeItem("reopen"); } catch { }
  if (reopen) show("settings", { tab: reopen });
  setInterval(loadStatus, 15000);
}

// --- The check before a release: every page once, every error written down --------------------------------------

const Check = {
  on: live && /[?&]check/.test(location.search),
  step: "start",
  steps: [],
  errors: [],
  own: [],
  async go(step, action) {
    this.step = step;
    this.steps.push(step);
    try { await action(); } catch (e) { this.errors.push(step + ": " + (e && e.message || e)); }
    await new Promise(r => setTimeout(r, 400)); // parts that load on their own (the report, the drawer)
    if (/\[object |\bundefined\b|\bNaN\b/.test(document.body.innerText)) this.errors.push(step + ": something is shown that is not text");
    // In English no Bulgarian word may be left on the page (but for the name of the language itself).
    // Names that are Bulgarian on this very computer (a service, a folder) are not ours to translate.
    if (lang === "en") for (const line of document.body.innerText.split("\n"))
      if (/[\u0400-\u04FF]/.test(line.replace("Български", "")) && !this.own.some(x => line.includes(x) || x.includes(line.trim()))) this.errors.push(step + ": not in English: " + line.slice(0, 160));
    document.querySelectorAll("#view p.bad, #sheet-body p.bad, #drawer p.bad").forEach(x => { if (x.textContent.trim()) this.errors.push(step + ": " + x.textContent.trim()); });
  },
  async run() {
    try { await this.tour(); } catch (e) { this.errors.push(this.step + ": " + (e && e.message || e)); }
    await fetch("/done", { method: "POST", body: JSON.stringify({ steps: this.steps, errors: this.errors }) });
  },
  /** The start page with a menu around it. */
  async menuStart(need) {
    need("no hours", document.querySelectorAll(".live-bars button").length === 24);
    // The one with a red and a yellow signal: which program is drawn first is not always the same.
    const marks = [...document.querySelectorAll(".live-node.wait .count:not([hidden])")].map(x => x.closest(".live-node")), marked = marks.find(x => /python/.test(x.textContent)) || marks[0];
    need("a program with signals not looked at is not marked", marked);
    if (marked) {
      await this.go("status marked", () => marked.click());
      for (let i = 0; i < 60 && marked.classList.contains("wait"); i++) await new Promise(r => setTimeout(r, 50));
      need("still marked after it was opened", !marked.classList.contains("wait"));
      need("its signals are gone from the panel", document.querySelector(".live-wait li"));
      // The yellow one can be marked as normal right there (in the second round it is so already), the red one cannot.
      for (let i = 0; i < 200 && lang !== "en" && !document.querySelector(".live-wait .live-normal"); i++) await new Promise(r => setTimeout(r, 50));
      const normal = document.querySelector(".live-wait .live-normal");
      need("no 'this is normal' in the panel", normal || lang === "en");
      need("'this is normal' on a red signal", !document.querySelector(".live-wait .red .live-normal"));
      if (normal) {
        await this.go("status normal", () => normal.click());
        document.querySelector(".modal .btn.primary, .modal .btn.danger")?.click();
        for (let i = 0; i < 60 && document.querySelector(".live-wait .live-normal"); i++) await new Promise(r => setTimeout(r, 50));
        need("still there after it was marked as normal", !document.querySelector(".live-wait .live-normal"));
        need("the red one went with it", document.querySelector(".live-wait .red"));
      }
      marked.click();
      await this.go("status seen", () => marked.click());
      need("what was seen today is not in the panel when it is opened again", document.querySelector(".live-wait li"));
      marked.click();
    }
    need("nothing said about today", document.querySelector(".live-today .day-line.calm"));
    const did = document.querySelector(".day-row"); // none just after midnight
    if (did) {
      await this.go("status today", () => did.click());
      for (let i = 0; i < 40 && !document.querySelector(".day-more li"); i++) await new Promise(r => setTimeout(r, 50));
      need("the signals of today's program are not shown", document.querySelector(".day-more li .live-link"));
      document.querySelector(".day-row[aria-expanded=true]")?.click();
      need("today's list does not close", !document.querySelector(".day-more li"));
    }
    await this.go("status program", () => document.querySelector(".live-node")?.click());
    need("no facts of the program", document.querySelector(".live-facts"));
    for (let i = 0; i < 40 && !document.querySelector(".live-note")?.textContent; i++) await new Promise(r => setTimeout(r, 50));
    need("what it did with your files is not said", document.querySelector(".live-note")?.textContent && ![...document.querySelectorAll(".live-facts dd")].some(d => /^[…–]?$/.test(d.textContent)));
    need("two programs with one file name look the same", [...document.querySelectorAll(".live-node span")].filter(s => /^python\.exe · /.test(s.textContent)).length === 2);
    const other = [...document.querySelectorAll(".live-node:not(.on)")].pop(), card = document.querySelector(".live-tip");
    other.dispatchEvent(new PointerEvent("pointerenter"));
    for (let i = 0; i < 60 && (card.hidden || /…/.test(card.textContent)); i++) await new Promise(r => setTimeout(r, 50));
    const inPicture = document.querySelector(".live-stage").getBoundingClientRect(), c = card.getBoundingClientRect();
    need("no card for the program under the mouse", !card.hidden && card.querySelectorAll("dd").length >= 4 && !/…/.test(card.textContent));
    need("the card is outside the picture", c.left >= inPicture.left && c.right <= inPicture.right && c.top >= inPicture.top && c.bottom <= inPicture.bottom);
    other.dispatchEvent(new PointerEvent("pointerleave"));
    need("the card stays after the mouse is gone", card.hidden);
    // The wheel over the picture scrolls the page, and every program is inside the picture.
    const stage = document.querySelector(".live-stage"), all = stage.getBoundingClientRect();
    const wheel = new WheelEvent("wheel", { deltaY: 100, bubbles: true, cancelable: true });
    stage.dispatchEvent(wheel);
    need("the picture holds the wheel", !wheel.defaultPrevented);
    need("the usual work of AI is said apart", !status.usual === !document.querySelector(".live .usual"));
    need("a program is outside the picture", [...stage.querySelectorAll(".live-node .face")].every(n => { const r = n.getBoundingClientRect(); return r.left >= all.left && r.right <= all.right && r.top >= all.top && r.bottom <= all.bottom; }));
    await this.go("status everyone", () => document.querySelector(".live-shield").click());
    need("no list of programs", document.querySelector(".live-feed.all li"));
    const hour = [...document.querySelectorAll(".live-bars button:not([disabled])")].slice(0, -1).pop();
    if (hour) {
      await this.go("status hour", () => hour.click());
      need("the hour is not shown", document.querySelector(".live.past"));
      await this.go("status back", () => document.querySelector(".live-acts .btn.primary")?.click());
      need("still in the past", !document.querySelector(".live.past"));
    }
    // A signal shown again, here as a list.
    let told = null;
    for (const s of await call("signals", { limit: 50, learned: true })) if (!told && s.kind === "leak" && (await call("replay", { id: s.id }))?.steps.length) told = s;
    need("no signal with a replay", told);
    if (told) {
      await this.go("signal with a replay", () => openSignal(told.id));
      await this.go("replay", () => [...document.querySelectorAll("#drawer .btn")].find(b => b.textContent === t("replay.go"))?.click());
      need("the steps are not listed", document.querySelectorAll(".again-list li").length >= 3);
      closeDrawer();
    }
    await this.go("menu find", () => startSearch("python"));
    need("the menu does not show where we are", document.querySelectorAll("#nav button").length === 9 && !document.querySelector("#nav .on"));
    await this.go("menu start page", () => document.querySelector('#nav [data-view="status"]').click());
    need("the menu does not lead back", document.querySelector('#nav .on')?.dataset.view === "status" && document.querySelector(".live-stage"));
  },
  /** The start page that is the whole window. */
  async pictureStart(need) {
    need("the ring is not around the busiest, or around an idle one", Home.ringsOf([1.9, .2]).slice(0, 2).join() === "1.9%," && Home.ringsOf([.2, 2.1]).slice(0, 2).join() === ",2.1%");
    need("no line of time", document.querySelector(".live-line:not([hidden]) .live-track input"));
    { // No program may stand on the place of another, whatever ring it is on.
      const at = [...document.querySelectorAll(".live-node:not(.ghost)")].map(n => n.style.transform.replace(/ scale.*/, ""));
      need("two programs stand on one place", new Set(at).size === at.length);
    }
    // The one with a red and a yellow signal: which program is drawn first is not always the same.
    const marks = [...document.querySelectorAll(".live-node.wait .count:not([hidden])")].map(x => x.closest(".live-node")), marked = marks.find(x => /python/.test(x.textContent)) || marks[0];
    need("a program with signals not looked at is not marked", marked);
    if (marked) {
      await this.go("status marked", () => marked.click());
      for (let i = 0; i < 60 && marked.classList.contains("wait"); i++) await new Promise(r => setTimeout(r, 50));
      need("still marked after it was opened", !marked.classList.contains("wait"));
      need("its signals are gone from the panel", document.querySelector(".live-wait li"));
      // The yellow one can be marked as normal right there (in the second round it is so already), the red one cannot.
      for (let i = 0; i < 200 && lang !== "en" && !document.querySelector(".live-wait .live-normal"); i++) await new Promise(r => setTimeout(r, 50));
      const normal = document.querySelector(".live-wait .live-normal");
      need("no 'this is normal' in the panel: " + marked.textContent + " | " + document.querySelector(".live-wait")?.innerText.replace(/\s+/g, " "), normal || lang === "en");
      need("'this is normal' on a red signal", !document.querySelector(".live-wait .red .live-normal"));
      if (normal) {
        await this.go("status normal", () => normal.click());
        document.querySelector(".modal .btn.primary, .modal .btn.danger")?.click();
        for (let i = 0; i < 60 && document.querySelector(".live-wait .live-normal"); i++) await new Promise(r => setTimeout(r, 50));
        need("still there after it was marked as normal", !document.querySelector(".live-wait .live-normal"));
        need("the red one went with it", document.querySelector(".live-wait .red"));
      }
      // Pressed once it is entered, pressed again it is left.
      const inside = marked.closest(".live");
      for (let i = 0; i < 60 && !document.querySelector(".live-thing.sat"); i++) await new Promise(r => setTimeout(r, 50));
      need("nothing stands around the program we went into", document.querySelectorAll(".live-thing.sat").length >= 3);
      need("it does not say where we are", inside.querySelector(".live-where").textContent.includes("›") && !inside.querySelector(".live-top .btn").hidden);
      document.body.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
      need("Escape does not go back", inside.querySelector(".live-top .btn").hidden);
      await this.go("status seen", () => marked.click());
      need("what was seen today is not in the panel when it is opened again", document.querySelector(".live-wait li"));
      marked.click();
    }
    await this.go("bell", () => document.getElementById("bell").click());
    need("nothing said about today", document.querySelector(".live-today .day-line.calm"));
    const did = document.querySelector(".day-row"); // none just after midnight
    if (did) {
      await this.go("status today", () => did.click());
      for (let i = 0; i < 40 && !document.querySelector(".day-more li"); i++) await new Promise(r => setTimeout(r, 50));
      need("the signals of today's program are not shown", document.querySelector(".day-more li .live-link"));
      document.querySelector(".day-row[aria-expanded=true]")?.click();
      need("today's list does not close", !document.querySelector(".day-more li"));
    }
    await this.go("status program", () => document.querySelector(".live-node")?.click());
    need("no facts of the program", document.querySelector(".live-facts"));
    for (let i = 0; i < 200 && !document.querySelector(".live-note")?.textContent; i++) await new Promise(r => setTimeout(r, 50));
    need("what it did with your files is not said", document.querySelector(".live-note")?.textContent && ![...document.querySelectorAll(".live-facts dd")].some(d => /^[…–]?$/.test(d.textContent)));
    need("two programs with one file name look the same", [...document.querySelectorAll(".live-node span")].filter(s => /^python\.exe · /.test(s.textContent)).length === 2);
    document.querySelector(".live-top .btn").click();
    for (let i = 0; i < 60 && document.querySelector(".live-thing.sat"); i++) await new Promise(r => setTimeout(r, 50));
    const other = [...document.querySelectorAll(".live-node:not(.on)")].filter(n => !n.classList.contains("dim")).pop(), card = document.querySelector(".live-tip");
    other.dispatchEvent(new PointerEvent("pointerenter"));
    for (let i = 0; i < 60 && (card.hidden || /…/.test(card.textContent)); i++) await new Promise(r => setTimeout(r, 50));
    const inPicture = document.querySelector(".live-stage").getBoundingClientRect(), c = card.getBoundingClientRect();
    need("no card for the program under the mouse", !card.hidden && card.querySelectorAll("dd").length >= 4 && !/…/.test(card.textContent));
    const height = e => +getComputedStyle(e).zIndex || 0;
    need("something in the picture covers the card", [...card.parentElement.children].every(e => e === card || height(e) < height(card)));
    need("the card is outside the picture", c.left >= inPicture.left && c.right <= inPicture.right && c.top >= inPicture.top && c.bottom <= inPicture.bottom);
    other.dispatchEvent(new PointerEvent("pointerleave"));
    need("the card stays after the mouse is gone", card.hidden);
    // The wheel over the picture scrolls the page, and every program is inside the picture.
    const stage = document.querySelector(".live-stage"), all = stage.getBoundingClientRect();
    const wheel = new WheelEvent("wheel", { deltaY: 100, bubbles: true, cancelable: true });
    stage.dispatchEvent(wheel);
    need("the picture holds the wheel", !wheel.defaultPrevented);
    need("the usual work of AI is said apart", !status.usual === !document.querySelector(".live .usual"));
    need("a program is outside the picture", [...stage.querySelectorAll(".live-node .face")].every(n => { const r = n.getBoundingClientRect(); return r.left >= all.left && r.right <= all.right && r.top >= all.top && r.bottom <= all.bottom; }));
    // Into the shield: your things, who touched them, and from there into that program.
    await this.go("status things", () => document.querySelector(".live-shield").click());
    for (let i = 0; i < 60 && !document.querySelector(".live-minis button"); i++) await new Promise(r => setTimeout(r, 50));
    need("your things are not around the shield", document.querySelectorAll(".live-thing.sat .tile").length >= 3 && document.querySelectorAll(".live-part").length >= 3);
    need("nobody who touched them", document.querySelector(".live-visit"));
    await this.go("status things 8 days", () => document.querySelectorAll(".live-side .chip")[1]?.click());
    for (let i = 0; i < 100 && !(document.querySelector('.live-part[data-thing="sites"] .btn') && document.querySelector(".live-side .chip.on")?.textContent === t("things.days8")); i++) await new Promise(r => setTimeout(r, 50));
    need("the shield does not lead to your sites", document.querySelector('.live-part[data-thing="sites"] .btn'));
    need("your sites are not on the table", [...document.querySelectorAll(".live-thing:not(.sat) small")].some(x => x.textContent === t("sites.card.leaked1")));
    need("your sites are not in the picture", [...document.querySelectorAll(".live-thing.sat span")].some(x => x.textContent === t("sites.title")));
    need("a guarded folder cannot be locked from the shield", document.querySelector('.live-part[data-thing="guard0"] .live-lock .btn'));
    document.querySelector('[data-sat="guard0"] .tile')?.click();
    for (let i = 0; i < 100 && !document.querySelector(".guards li.on"); i++) await new Promise(r => setTimeout(r, 50));
    need("pressing a folder does not open it in the settings", document.querySelector(".guards li.on .guard-actions"));
    Sheet.close();
    await Home.doors.folder("C:\\Test\\Private");
    need("the search does not bring the menu of a folder", document.querySelector(".live-part")?.matches('[data-thing="guard0"].on') && document.querySelector(".live-part.on .live-lock .btn"));
    need("the days are not chosen", document.querySelector(".live-side .chip.on")?.textContent === t("things.days8"));
    document.querySelector(".live-minis button")?.click();
    need("a small picture does not lead to its program", document.querySelector(".live-facts") && document.querySelector(".live-where").textContent.includes("›"));
    document.querySelector(".live-top .btn").click();
    // Out to the network and back.
    await this.go("status network", () => document.querySelector(".live-out").click());
    for (let i = 0; i < 60 && !document.querySelector(".live-side [data-thing]"); i++) await new Promise(r => setTimeout(r, 50));
    need("the network is not named", document.querySelector(".live-where")?.textContent === t("net.title"));
    need("the router and a device are not in the picture", document.querySelectorAll("button.live-thing.sat, .live-thing.sat button.tile").length >= 3);
    need("the devices are not listed", document.querySelectorAll(".live-side [data-thing]").length >= 2);
    document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    need("Escape does not lead back to the computer", document.querySelector(".live-where")?.textContent === t("live.here"));
    await this.go("status everyone", () => document.querySelectorAll(".live-top .btn")[2].click());
    need("no list of programs", document.querySelector(".live-feed.all li"));
    const find = document.querySelector(".live-find");
    find.value = "nothing like it"; find.dispatchEvent(new Event("input"));
    need("the search in the list finds everything", !document.querySelector(".live-feed.all button"));
    // A signal shown again: from its own window, to the last step and back.
    let told = null;
    for (const s of await call("signals", { limit: 50, learned: true })) if (!told && s.kind === "leak" && (await call("replay", { id: s.id }))?.steps.length) told = s;
    if (told) {
      await this.go("signal with a replay", () => openSignal(told.id));
      const again = [...document.querySelectorAll("#drawer .btn")].find(b => b.textContent === t("replay.go"));
      need("no button to show it again", again);
      await this.go("replay", () => again?.click());
      const lines = [...document.querySelectorAll(".live-steps button")];
      need("the steps are not listed", lines.length === 6);
      need("the picture of the replay is empty", document.querySelectorAll(".live-node.ghost").length >= 2);
      lines[3]?.click();
      need("a step cannot be chosen", lines[3]?.parentNode.className === "on" && document.querySelector(".live-site") && !document.querySelector(".live.is-red"));
      lines[5]?.click();
      need("the end does not say it was red", document.querySelector(".live.is-red.again .live-node.red.ghost"));
      await this.go("replay over", () => document.querySelector(".live-top .btn").click());
      need("still in the replay", !document.querySelector(".live.again, .live-node.ghost") && document.querySelector(".live-player").hidden);
    } else need("no signal with a replay", false);
    // Back in time: a moment, a program in it, your things then, and now again.
    const line = document.querySelector(".live-track input"), piece = Math.floor((new Date().getHours() * 60 + new Date().getMinutes()) / 5);
    if (piece > 2) {
      const pull = to => { line.value = to; line.dispatchEvent(new Event("input")); };
      await this.go("status past", () => pull(piece - 1));
      need("the moment is not shown", document.querySelector(".live.past") && !document.querySelector(".live-line > .btn").disabled);
      // Time moves, you stay where you are: inside the program, there and back.
      document.querySelector(".live-line > .btn").click();
      const inside = () => document.querySelector(".live-where").textContent.includes("›"), mine = () => [...document.querySelectorAll(".live-node:not(.ghost)")].find(n => !n.disabled && /python/i.test(n.textContent));
      for (let i = 0; i < 80 && !mine(); i++) await new Promise(r => setTimeout(r, 50));
      const own = mine();
      need("no program to enter", own);
      if (own) {
        own.click();
        await this.go("status program into the past", () => { pull(piece - 1); need("moving the time leaves the program", inside()); });
        need("the program is lost in the past", inside() && document.querySelector(".live.past"));
        document.querySelector(".live-line > .btn").click();
        need("back to now leaves the program", inside() && !document.querySelector(".live.past"));
        document.querySelector(".live-top .btn").click();
      }
      await this.go("status past again", () => pull(piece - 1));
      const then = [...document.querySelectorAll(".live-node.ghost")][0];
      need("nobody was at work then", then);
      if (then) {
        for (let i = 0; i < 80 && then.disabled; i++) await new Promise(r => setTimeout(r, 50));
        await this.go("status past program", () => then.click());
        need("the program of that moment is not told", document.querySelector(".live-facts") && document.querySelector(".live.past"));
        document.querySelector(".live-top .btn").click();
      }
      // The shield cannot be pressed until the picture is back at the table.
      for (let i = 0; i < 80 && document.querySelector(".live-shield").disabled; i++) await new Promise(r => setTimeout(r, 50));
      await this.go("status past things", () => document.querySelector(".live-shield").click());
      for (let i = 0; i < 60 && document.querySelectorAll(".live-part").length < 3; i++) await new Promise(r => setTimeout(r, 50));
      need("your things of that moment are not told", document.querySelector(".live.past") && document.querySelectorAll(".live-part").length >= 3);
      document.querySelector(".live-top .btn").click();
      need("one step back left the past", document.querySelector(".live.past"));
      await this.go("status now", () => document.querySelector(".live-line > .btn").click());
      need("still in the past", !document.querySelector(".live.past"));
    }
    await this.doors(need);
  },
  /** The search, and from one thing into the next, as people go. */
  async doors(need) {
    const $ = x => document.querySelector(x), $$ = x => [...document.querySelectorAll(x)], where = () => $(".live-where").textContent;
    const wait = async ok => { for (let i = 0; i < 80 && !ok(); i++) await new Promise(r => setTimeout(r, 50)); return ok(); };
    const press = e => document.dispatchEvent(new KeyboardEvent("keydown", { key: e, bubbles: true })), panel = () => $$(".live-side .live-feed button.live-link");
    const find = async (words, name) => {
      const box = $("#go-q");
      box.focus(); if ($("#go-list").hidden) Find.start();
      box.value = words; box.dispatchEvent(new Event("input"));
      const hit = () => $$("#go-list button").find(b => b.querySelector("strong").textContent === name);
      need("the search does not know: " + words, await wait(hit));
      hit()?.click();
    };
    need("the list of the search is open by itself", $("#go-list").hidden);
    await this.go("find a company", () => find("cloud", "Example Cloud"));
    need("not at the company", await wait(() => where().includes("Example Cloud") && panel().length > 0));
    await wait(() => !panel()[0].disabled && $(".live-thing.sat button.tile"));
    await this.go("company, then its program", () => panel()[0].click());
    need("no program behind the company", await wait(() => $(".live-facts")) && where().split("›").length === 3);
    await wait(() => $$(".live-thing.sat small").some(x => /[↓]/.test(x.textContent)));
    await this.go("back to the company", () => press("Escape"));
    need("back leads elsewhere", await wait(() => where().endsWith("Example Cloud")));
    press("Escape");
    need("the last step back is not the table", where() === t("live.here"));
    await this.go("internet", () => $$(".live-top .btn").find(b => b.textContent === t("live.net")).click());
    need("the companies are not listed", await wait(() => panel().length >= 3));
    await this.go("find passwords", () => find(t("live.secrets").slice(0, 5).toLowerCase(), t("find.secrets")));
    need("who opened the passwords is not said", await wait(() => $(".live-side .live-acts .btn")) && where().includes(t("live.secrets")));
    await this.go("ai tools in the picture", () => $$(".live-top .btn").find(b => b.textContent === t("one.ai")).click());
    need("no AI tools", await wait(() => panel().length > 0));
    await this.go("ai tool in the picture", () => panel()[0].click());
    need("the AI tool says nothing", await wait(() => $$(".live-side h3").length >= 2 && !where().endsWith(t("nav.ai"))));
    await this.go("under the table", () => $$(".live-top .btn").find(b => b.textContent === "Windows").click());
    need("no groups of Windows", await wait(() => panel().length >= 4));
    await this.go("windows settings", () => panel().at(-1).click());
    need("not in the settings of Windows", await wait(() => where().includes(t("one.win.settings"))));
    await this.go("month", () => $('.live-scale [data-k="month"]').click());
    need("no columns for the days", await wait(() => $$(".live-far button").length > 3));
    await this.go("one day of the month", () => $$(".live-far button").at(-2).click());
    need("the day is not chosen", await wait(() => $(".live-far .on") && $(".live-side h2").textContent !== t("one.far.month")));
    await this.go("year", () => $('.live-scale [data-k="year"]').click());
    await this.go("day again", () => $('.live-scale [data-k="day"]').click());
    need("still far away", !$(".live-line.far") && where() === t("live.here"));
    await this.go("find nothing", () => { $("#go-q").focus(); if ($("#go-list").hidden) Find.start(); $("#go-q").value = "no-such-thing"; $("#go-q").dispatchEvent(new Event("input")); });
    need("the full search or the question is not offered", $$("#go-list button").length === 2 && $$("#go-list button")[1].textContent.includes(t("find.k.all")));
    Find.stop();
    await this.go("find a setting", () => find(t("settings.rules").toLowerCase(), t("settings.rules")));
    need("the settings are not open", Sheet.open && await wait(() => $("#sheet-body .rules")));
    window.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    need("Escape does not close the list", !Sheet.open && current === "status");
  },
  async tour() {
    const list = look === "menu" ? "#view" : "#sheet-body";
    window.addEventListener("error", e => this.errors.push(this.step + ": " + e.message));
    window.addEventListener("unhandledrejection", e => this.errors.push(this.step + ": " + (e.reason && e.reason.message || e.reason)));
    const entries = await call("startup");
    const collect = x => { if (Array.isArray(x)) x.forEach(collect); else if (x && typeof x === "object") for (const [k, v] of Object.entries(x)) typeof v === "object" ? collect(v) : /^(name|command|file)$/i.test(k) && /[\u0400-\u04FF]/.test(v) && !/^(Прокси|Настройки)/.test(v) && this.own.push(v); };
    collect(entries);
    await this.go("status", async () => { await loadStatus(); await show("status"); });
    const need = (what, ok) => { if (!ok) this.errors.push(this.step + ": " + what); };
    need("no programs in the picture", document.querySelector(".live-node"));
    {
      const strip = document.querySelector(".update-strip"), dot = document.getElementById("new-dot"), real = status.update;
      let was = null;
      try { was = localStorage.getItem("updateLater"); localStorage.removeItem("updateLater"); } catch { }
      status.update = "9.9.9"; showUpdate();
      need("a new version is not shown", !strip.hidden && strip.textContent.includes("9.9.9") && !dot.hidden);
      strip.querySelector(".quiet").click(); showUpdate();
      need("Later hides the strip but not the dot", strip.hidden && !dot.hidden);
      status.update = "9.9.10"; showUpdate();
      need("an even newer version is shown again", !strip.hidden);
      status.update = null; showUpdate();
      need("no new version, nothing shown", strip.hidden && dot.hidden);
      status.update = real;
      try { if (was) localStorage.setItem("updateLater", was); else localStorage.removeItem("updateLater"); } catch { }
      showUpdate();
    }
    await (look === "menu" ? this.menuStart(need) : this.pictureStart(need));
    await this.go("overview", () => show("overview"));
    need("the overview has no report", document.querySelector(list + " .report-head") && document.querySelector(list + " .cards"));
    for (const h of [24, 168]) await this.go("report " + h, () => { document.querySelectorAll(".report-head .chip")[h === 24 ? 1 : 2]?.click(); });
    for (const f of ["important", "all", "red"]) await this.go("signals " + f, () => show("signals", { filter: f, learned: true }));
    await this.go("signals of an AI job", () => show("signals", { filter: "important", learned: false }));
    const job = document.querySelector(list + " .job");
    const midnight = new Date().getHours() === 0 && new Date().getMinutes() < 30; // the day ends a job: the samples are in two
    if (!midnight) need("the AI job in one row", job && !job.classList.contains("open") && job.querySelectorAll(".signal").length === 2);
    if (job && !midnight) {
      await this.go("open an AI job", () => job.querySelector(".job-head").click());
      need("every signal of the AI job", job.querySelectorAll(".signal").length === 6);
      const rows = await call("signals", { limit: 60, min: 1 });
      need("opened is seen", rows.filter(s => s.job && s.job.project).every(s => s.look || s.acked));
      await this.go("close an AI job", () => job.querySelector(".job-head").click());
    }
    await this.go("signals day", () => show("signals", { filter: "all", day: isoDay(new Date()) }));
    await this.go("signals no day", () => show("signals", { day: "" }));
    const first = (await call("signals", { limit: 1, learned: true }))[0];
    if (first) {
      await this.go("signal", () => openSignal(first.id));
      closeDrawer();
      if (first.pid) { await this.go("story", () => openStory(first.pid, null, first.image)); closeDrawer(); }
    } else this.errors.push("signals: an empty list in spite of the sample signals");
    await this.go("programs", () => show("programs"));
    need("who follows the keys and the copied text", document.querySelectorAll(list + " .peeks-box li").length > 1);
    need("who asks for the numbers", document.querySelectorAll(list + " .asks-box li").length > 1);
    for (const days of [1, 7, 30]) await this.go("ai tools " + days, () => { aiOpts.days = days; return show("ai"); });
    need("the AI tools", document.querySelectorAll(list + " .ai-tool").length > 1 && document.querySelectorAll(list + " .ai-folders tbody tr").length > 0 && document.querySelectorAll(list + " .ai-bars li").length > 0);
    need("a program that may be an AI tool", document.querySelector(list + " .ai-maybe"));
    need("signals of AI tools", document.querySelector(list + " .ai-watch button"));
    const tools = () => [...document.querySelectorAll(list + " .ai-tool strong")].map(x => x.textContent).join();
    const order = tools();
    this.otherWay = true;
    await this.go("ai tool", () => [...document.querySelectorAll(list + " .ai-tool")].at(-1)?.click());
    need("the AI tools stay in place when one is opened", tools() === order && document.querySelector(list + " li:last-child > .ai-tool.on"));
    await this.go("ai tools again", () => show("ai"));
    need("the last active AI tool first on a new opening", tools() !== order);
    this.otherWay = false;
    for (const days of [0, 1, 7, 30]) await this.go("load " + days, () => { Object.assign(loadOpts, { days, open: "" }); return show("load"); });
    need("the busy programs are not listed", document.querySelector(list + " .load-box"));
    need("the busy programs are in two lists", document.querySelectorAll(".load-box").length === 2 && document.querySelectorAll(".load-box.away .load-row").length > 2);
    await this.go("load program", async () => { document.querySelector(".load-box.away .load-row.warn")?.click(); await new Promise(r => setTimeout(r, 200)); });
    need("an unknown program busy while you are away has its chart and buttons", document.querySelectorAll(".load-hours div").length === 30 && document.querySelectorAll(".load-more .btn").length >= 2);
    Object.assign(loadOpts, { days: 1, open: "" });
    for (const days of [1, 7, 30, 365]) await this.go("traffic " + days, () => { trafficOpts.days = days; return show("traffic"); });
    if (!document.querySelector(list + " .traffic-chart .in")) this.errors.push("traffic: no columns in spite of the sample data");
    await this.go("traffic program", () => document.querySelector(list + " .grid tbody tr")?.click());
    await this.go("traffic program again", () => show("traffic"));
    need("whom a program talks to", document.querySelectorAll(list + " .talks li").length > 3);
    await this.go("traffic home", () => { Object.assign(trafficOpts, { home: true, program: null }); return show("traffic"); });
    await this.go("sites", () => show("sites"));
    need("a leaked site does not say what to do", /example\.com/.test(document.querySelector(".site.wait:not(.mail) strong")?.textContent) && document.querySelector(".site.wait:not(.mail) .do"));
    need("a site that did not leak is not calm", document.querySelectorAll(".site:not(.wait)").length === 1);
    const mail = document.querySelector(".mails input[type=email]"), tick = document.querySelector(".mails input[type=checkbox]"), many = n => [...document.querySelectorAll(".mails .site")].length === n;
    const until = async f => { for (let i = 0; i < 60 && !f(); i++) await new Promise(r => setTimeout(r, 50)); return f(); };
    need("an address is remembered without being asked", !tick.checked);
    mail.value = "me@example.com"; mail.form.requestSubmit();
    need("the e-mail check says nothing", await until(() => many(1)));
    need("the leak with a password is not first", /shop\.example\.net/.test(document.querySelector(".mails li")?.textContent) && document.querySelector(".mails .do"));
    mail.value = "me@example.com"; tick.checked = true; mail.form.requestSubmit();
    need("the address is not remembered", await until(() => [...document.querySelectorAll(".mails .btn")].some(b => b.textContent === t("mails.forget"))));
    [...document.querySelectorAll(".mails .btn")].find(b => b.textContent === t("mails.forget"))?.click();
    need("the address is not forgotten", await until(() => many(0)));
    need("a password is asked for", !document.querySelector("input[type=password]"));
    const field = document.querySelector(".site-add input[type=text]"); field.value = "exam"; field.dispatchEvent(new Event("input"));
    for (let i = 0; i < 40 && ![...document.querySelectorAll(".site-hits .chip")].some(c => /shop\.example\.net/.test(c.textContent)); i++) await new Promise(r => setTimeout(r, 50));
    need("typing a name does not find the site", [...document.querySelectorAll(".site-hits .chip")].some(c => /shop\.example\.net/.test(c.textContent)));
    await this.go("sites done", () => document.querySelector(".site.wait .btn").click());
    for (let i = 0; i < 40 && document.querySelector(".site.wait"); i++) await new Promise(r => setTimeout(r, 50));
    need("it still waits after you changed the password", !document.querySelector(".site.wait"));
    [...document.querySelectorAll(".site .btn")].find(b => b.textContent === t("sites.undo"))?.click();
    for (let i = 0; i < 40 && !document.querySelector(".site.wait"); i++) await new Promise(r => setTimeout(r, 50));
    need("that cannot be taken back", document.querySelector(".site.wait"));
    await this.go("devices", () => show("devices"));
    await this.go("startup", () => show("startup"));
    await this.go("startup item", () => document.querySelector(list + " .start-item")?.click());
    closeDrawer();
    await this.go("startup off item", () => { const off = [...document.querySelectorAll(list + " .start-item.off")][0]; off && off.click(); });
    closeDrawer();
    await this.go("startup settings", () => show("startup", { tab: "settings" }));
    await this.go("startup background", () => show("startup", { tab: "background" }));
    await this.go("background item", () => document.querySelector(list + " .win-item")?.click());
    closeDrawer();
    // Pressed twice quickly, a page is there once; pressed on the way to another, it does not come along.
    // The choice of a look: in Settings, asked the first time, and told of once to those who had Messiah before.
    await this.go("the looks", () => document.getElementById("look-open").click());
    need("the button outside leads elsewhere", document.activeElement?.matches(".look:not([data-look='" + look + "'])"));
    need("the look cannot be chosen", document.querySelectorAll(list + " .look").length === 2 && document.querySelector(list + ' .look[aria-pressed="true"]')?.dataset.look === look);
    await this.go("the first question", async () => {
      const answer = askLook();
      need("no two pictures in the question", document.querySelectorAll("#ask-look .look svg").length === 2);
      document.querySelector('#ask-look [data-look="menu"]').click();
      need("the question does not take the answer", await answer === "menu" && !document.getElementById("ask-look"));
    });
    if (look === "menu") {
      localStorage.setItem("newLook", "tell");
      await this.go("told of the new look", () => show("status"));
      need("the new look is not told of", document.querySelector(".look-strip"));
      document.querySelector(".look-strip .quiet")?.click();
      await this.go("not told again", () => show("status"));
      need("told again after No", !document.querySelector(".look-strip"));
    }
    const pages = document.querySelector(list).children;
    for (const name of ["overview", "signals", "programs", "ai", "traffic", "load", "devices", "startup", "settings"]) {
      await this.go(name + " twice", () => Promise.all([show(name), show(name)]));
      need("shown twice", pages.length === 1 && pages[0].childElementCount > 0 && document.querySelectorAll(".live-stage").length === (look === "menu" && name !== "overview" ? 0 : 1));
    }
    await this.go("traffic, then signals", () => Promise.all([show("traffic"), show("signals")]));
    need("the first list came along", pages.length === 1 && !document.querySelector(list + " .traffic-chart"));
    await this.go("a new picture twice", () => Promise.all([showHome(), showHome()]));
    need("two pictures", document.querySelectorAll(".live-stage").length === 1);
    // A question in your own words, then one from a button: both are in the same conversation, signed by the model.
    await this.go("ask", async () => {
      await openAsk("Какво прави python.exe?");
      need("the question is lost", document.querySelector(".ask-me textarea")?.value.includes("python.exe"));
      document.querySelector(".ask-send").click();
      await new Promise(r => setTimeout(r, 500));
      need("the question gives nothing", document.querySelectorAll(".ask-me .answer").length === 1 && document.querySelector(".ask-me .by")?.textContent.length > 1);
      need("what was read is not shown", document.querySelector(".ask-me .answer pre")?.textContent.length > 1);
      await openAdvisor({ signal: 1 }, "python.exe");
      await new Promise(r => setTimeout(r, 500));
      const seen = [];
      drawTalk(); const waits = askModel("x"); await new Promise(r => setTimeout(r, 20));
      const width = () => document.querySelector(".ask-me .thinking .lock-bar i").style.width;
      talkLive({ kind: "load", seconds: 10 }); seen.push(document.querySelector(".ask-me .thinking .lock-bar").hidden === false);
      seen.push(!document.querySelector(".ask-me .ask-memory").children.length); talkLive({ kind: "read", part: 0.4 }); seen.push(width() === "40%");
      talkLive({ kind: "write", part: 0, text: "one two three" }); seen.push(/one two three/.test(document.querySelector(".ask-me .coming").textContent));
      need("the bars while answering: " + seen, seen.every(Boolean));
      await waits; await new Promise(r => setTimeout(r, 200));
      need("no time until the memory is freed", /4:2\d/.test(document.querySelector(".ask-me .ask-memory").textContent));
      document.querySelector(".ask-me .ask-memory .btn").click(); await new Promise(r => setTimeout(r, 200));
      need("freeing the memory is not told", /GB/.test(document.querySelector(".ask-me .ask-memory").textContent) && !document.querySelector(".ask-me .ask-memory .lock-bar"));
      talk.items.pop(); talk.items.pop(); drawTalk();
      need("a button starts another conversation", document.querySelectorAll(".ask-me .answer").length === 2);
      document.querySelector(".ask-new").click();
      await new Promise(r => setTimeout(r, 100));
      need("the old conversation is still there", !document.querySelector(".ask-me .say"));
      const was = await call("ai.settings"); await call("ai.change", { mode: "off" });
      await openAsk("x", true);
      need("no model to choose when the advisor is off", document.querySelector(".ask-me .models .btn.primary"));
      const menu = document.querySelector(".ask-me .models select");
      need("the model menu lacks a group", menu && menu.querySelectorAll("optgroup").length === 3);
      menu.value = [...menu.options].find(o => /Gemma/.test(o.text)).value; menu.onchange();
      need("the size of a download is not told before the press", /GB/.test(document.querySelector(".ask-me .models .btn.primary").textContent));
      document.querySelector(".ask-me .models .btn.primary").click();
      await new Promise(r => setTimeout(r, 400));
      need("no progress of the download", document.querySelector(".ask-me .models .lock-bar") && /GB/.test(document.querySelector(".ask-me .models [role=status]").textContent));
      document.querySelector(".ask-me .models .btn").click();
      await new Promise(r => setTimeout(r, 1300));
      need("a stopped download does not say so", document.querySelector(".ask-me .models .bad") && document.querySelector(".ask-me .models select"));
      await call("ai.change", { ...was, mode: "local" }); await openAsk("");
    });
    closeDrawer();
    for (const q of ["python", "github.com", ".env", "no-such-thing"]) await this.go("search " + q, () => show("search", { q }));
    for (const tab of ["notify", "rules", "guards", "normal", "measures", "advisor", "files", "update", "language", "about"]) {
      await this.go("settings " + tab, () => show("settings", { tab }));
      if (tab === "guards") need("what was read in the guarded folder is not shown", /explorer\.exe/.test(document.querySelector(".visits li")?.textContent));
      if (tab === "guards") {
        document.querySelector(".visits .btn").click();
        for (let i = 0; i < 60 && !document.querySelector(".visit-names li"); i++) await new Promise(r => setTimeout(r, 50));
        need("the names of the files read there are not shown", /paper\.pdf/.test(document.querySelector(".visit-names li")?.textContent));
      }
      if (tab === "notify") need("the three levels are not explained", document.querySelectorAll(".levels li").length === 3);
      if (tab === "advisor") need("an AI on the internet is offered", !/claude|mcp/i.test(document.querySelector(".tab-body").innerText));
      if (tab === "advisor") {
        const menu = document.querySelector(".models select"), names = () => [...document.querySelectorAll(".models .btn")].map(b => b.textContent).join("|");
        const choose = what => { menu.value = [...menu.options].find(o => what.test(o.text)).value; menu.onchange(); };
        choose(/example-12b/); need("a file of another program can be deleted", !names().includes(t("model.delete")));
        choose(/Qwen/); need("an unfinished download cannot be deleted", names().includes(t("model.deletePart")));
        choose(/E4B/); need("a downloaded model cannot be deleted", names().includes(t("model.delete")));
        [...document.querySelectorAll(".models .btn")].find(b => b.textContent === t("model.delete")).click();
        need("deleting does not ask first", /GB/.test(document.querySelector(".models .row").textContent));
        document.querySelector(".models .btn.danger").click();
        for (let i = 0; i < 60 && (!document.querySelector(".models select") || /E4B/.test(document.querySelector(".models select").textContent)); i++) await new Promise(r => setTimeout(r, 50));
        need("the deleted model is still listed", !/E4B/.test(document.querySelector(".models select").textContent));
      }
      if (tab === "files") need("no three steps to the key", document.querySelectorAll(".steps li").length === 3);
    }
    const holder = el("div"), check = checkFileButton("C:\\Test\\python.exe", holder);
    check.click();
    for (let i = 0; i < 60 && !holder.querySelector(".steps"); i++) await new Promise(r => setTimeout(r, 50));
    need("without a key the button does not say how to get one", holder.querySelector(".steps"));
  },
};

// --- Sample data for looking at the screens in a browser (never used inside the window) ---------------------------

const Demo = {
  now: Date.now(),
  mails: [],
  sites: { loading: false, known: 1000, at: new Date(Date.now() - 4e6).toISOString(), sites: [
    { domain: "shop.example.net", done: false, leaks: [{ title: "Example Shop", date: "2024-05-12", lost: ["password", "mail", "phone"], sure: true }] },
    { domain: "forum.example.org", done: false, leaks: [{ title: "Example Forum", date: "2021-02-01", lost: ["mail", "address"], sure: true }] },
    { domain: "bank.example.com", done: false, leaks: [] }] },
  ago(min) { return new Date(this.now - min * 60000).toISOString(); },
  signals() {
    return this._s || (this._s = [
      { id: 12, ts: this.ago(3), kind: "leak", severity: 2, learned: 0, acked: 0, pid: 9120, process: "python.exe", image: "C:\\Users\\Ivan\\AppData\\Local\\Programs\\Python\\Python312\\python.exe",
        title: "python.exe изнася данни", what: "python.exe отвори 42 твои файла и след това изпрати 2.4 MB в интернет. Пуснат е от ИИ инструмента Cursor.exe.\n\nВнимание, сред тях има: файл с ключове (.env).\n\nПо размер всеки от тези файлове може да е изпратен цял.\n\nФайлове:\n• <Документи>\\Проекти\\.env – 1 KB\n• <Документи>\\договор.pdf – 310 KB\n• и още 40\n\nИзпратено най-много към:\n• 185.199.110.4:443 – 2.4 MB\n\nКой го е пуснал: Cursor.exe → python.exe",
        why: "Така изглежда кражба на данни: първо четене на лични файлове, после изпращане навън.", todo: "Ако не го правиш ти в момента, блокирай интернета на програмата и я спри. После виж историята ѝ.",
        facts: JSON.stringify({ "процес": "python.exe (9120)", "път": "C:\\Users\\Ivan\\AppData\\Local\\Programs\\Python\\Python312\\python.exe", "команда": "python helper.py --sync", "пуснат от": "explorer.exe → Cursor.exe", "ИИ инструмент": "Cursor.exe" }), key: "leak|C:\\Users\\Ivan\\AppData\\Local\\Programs\\Python\\Python312\\python.exe › helper.py|Red|now|C:\\Users\\Ivan\\Documents\\*|C:\\Users\\Ivan\\Documents\\Проекти" },
      ...[["secret", 2, "tests.exe", ["tests.exe отвори файл с ключове (.env)", "tests.exe opened a file with keys (.env)"]], ["leak", 2, "claude.exe", ["Claude Code (claude.exe) изнася данни", "Claude Code (claude.exe) is sending data out"]],
        ["mass-change", 2, "rm.exe", ["rm.exe изтри много файлове от проекта „game“", "rm.exe deleted many files from the project “game”"], "kind"], ["replaced", 1, "tests.exe", ["tests.exe е сменена", "tests.exe was replaced"]],
        ["secret", 2, "node.exe", ["node.exe отвори ключ за npm", "node.exe opened a key for npm"], "first"], ["leak", 2, "claude.exe", ["Claude Code (claude.exe) изнася данни", "Claude Code (claude.exe) is sending data out"]],
        ["mass-change", 2, "rm.exe", ["rm.exe изтри много файлове от проекта „game“", "rm.exe deleted many files from the project “game”"], "kind"]].map(([kind, severity, process, title, look], i) => ({
          id: 11.9 - i / 10, ts: this.ago(9 + i * 4), kind, severity, learned: 0, acked: 0, pid: 500 + i, process, image: "C:\\Work\\game\\" + process, title: title[lang === "bg" ? 0 : 1], what: title[lang === "bg" ? 0 : 1] + ".", why: "", todo: "",
          facts: "{}", key: kind + "|" + i, look: look || null, job: { key: "claude.exe|c:\\work\\game", name: "Claude Code", project: "game" } })),
      { id: 11, ts: this.ago(40), kind: "autorun", severity: 1, learned: 0, acked: 0, pid: 0, process: "", image: "",
        title: "Нов запис за старт с Windows", what: "В регистъра (Run): \"C:\\Program Files\\Zoom\\bin\\Zoom.exe\" --autostart", why: "Програмите, които тръгват сами с Windows, работят всеки път, без да ги пускаш. Така се закрепват и зловредните.",
        todo: "Ако току-що си инсталирал програма, това е нормално. Ако не — провери какво е.", facts: "{}", key: "autorun|run|…" },
      { id: 10, ts: this.ago(300), kind: "first-net", severity: 0, learned: 1, acked: 1, pid: 4410, process: "Spotify.exe", image: "C:\\Program Files\\WindowsApps\\Spotify\\Spotify.exe",
        title: "Spotify.exe излезе в интернет за първи път", what: "Spotify.exe се свърза с 35.186.224.24:443. Подписана е от Spotify AB.", why: "Всяка програма, която говори с интернет, може да изпраща данни.", todo: "Нищо, ако я познаваш.", facts: "{}", key: "net|spotify" },
      { id: 9, ts: this.ago(1500), kind: "gateway", severity: 2, learned: 0, acked: 1, pid: 0, process: "", image: "",
        title: "Някой може да се представя за рутера", what: "В мрежата Wi-Fi „Кафе“: устройството 192.168.1.23 отговаря с картата на рутера.", why: "Така се подслушва цялата мрежа.", todo: "Изключи се от тази мрежа и не влизай в акаунти през нея.", facts: "{}", key: "gateway|…" },
    ]);
  },
  call(op, a) {
    const s = this.signals();
    const r = {
      status: () => ({ version: "2.0.0", ...(() => {
        const all = s.filter(x => x.severity > 0 && !x.acked && !x.learned), worth = all.filter(x => !x.job || x.look), n = v => new Set(worth.filter(x => x.severity === v).map(x => x.kind + x.title)).size;
        return { red: n(2), yellow: n(1), usual: all.length - worth.length, all: all.length };
      })(),
        lastId: 12, learning: true, learningUntil: this.ago(-2 * 1440), watching: true, lost: 0, events: 120000,
        problems: [{ name: "wifi", error: "Windows не дава името и точката на Wi-Fi без разрешение за местоположение (Настройки → Поверителност → Местоположение)." }],
        rulesOff: 1, measures: 1, guards: 1, since: this.ago(190) }),
      signals: () => s.filter(x => x.severity >= (a.min || 0) && (a.learned || !x.learned) && (!a.before || x.id < a.before) && (!a.until || x.ts < a.until)).slice(0, a.limit || 100),
      search: () => {
        const q = (a.q || "").toLowerCase();
        return { q: a.q, signals: s.filter(x => [x.title, x.what, x.process, x.image].join(" ").toLowerCase().includes(q)),
          now: "github.com".includes(q) || "python".includes(q) ? [{ pid: 9120, name: "python.exe", image: s[0].image, start: new Date(Date.now() - 240000).toISOString(),
            why: "връзка: github.com (140.82.121.4:443)", sent: 190000, places: 3, personal: 41, secrets: 1, ai: "Cursor.exe" }] : [],
          stories: q.length > 1 && "python".includes(q) ? [{ ts: new Date(Date.now() - 86400000).toISOString(), pid: 7712, image: "C:\\Python312\\python.exe",
            story: "── История: python.exe (7712) приключи ──\n   Пуснат от: Cursor.exe\n   Живя:      12.4 s\n   Изпрати:   190 KB към github.com (140.82.121.4:443), 29 KB" }] : [],
          measures: [], normal: [] };
      },
      signal: () => s.find(x => x.id === a.id),
      report: () => ({ total: 23, quiet: { from: "2026-12-16T03:03:00", to: "2026-12-16T07:02:00" }, groups: [
        { level: "important", verdict: "Програма, достъпна от интернет, е проверявана отвън за пароли и ключове.", kind: "scan", process: "httpd.exe", count: 1, severity: 1, id: 9001, first: "2026-12-16T08:07:31", last: "2026-12-16T08:07:31", title: "Някой от интернет търси пароли в сървъра ти (httpd.exe)" },
        { level: "important", verdict: "Случи се, докато не беше на компютъра.", kind: "leak", process: "msedge.exe", count: 1, severity: 2, id: 9002, first: "2026-12-16T07:18:17", last: "2026-12-16T07:18:17", title: "msedge.exe изнася данни, докато те нямаше" },
        { level: "check", verdict: "Работа на ИИ инструмента claude.exe: вероятно задача, която си му дал.", kind: "secret", process: "python.exe", count: 2, severity: 2, id: 9003, first: "2026-12-16T09:59:43", last: "2026-12-16T10:00:11", title: "python.exe отвори файл с ключове (.env)" },
        { level: "check", verdict: "Камера или микрофон. Ако не си ги ползвал ти по това време, провери.", kind: "camera", process: "", count: 1, severity: 1, id: 9004, first: "2026-12-16T02:53:19", last: "2026-12-16T02:53:19", title: "Claude използва микрофона" },
        { level: "noise", verdict: "Записано тихо: обичайна работа на компютъра.", kind: "ai-script", process: "claude.exe", count: 14, severity: 0, id: 9005, first: "2026-12-16T03:02:58", last: "2026-12-16T10:12:50", title: "claude.exe пусна powershell.exe" },
        { level: "noise", verdict: "Записано тихо: обичайна работа на компютъра.", kind: "first-net", process: "steamwebhelper.exe", count: 3, severity: 1, id: 9006, first: "2026-12-16T07:02:25", last: "2026-12-16T09:07:04", title: "steamwebhelper.exe излезе в интернет за първи път" }] }),
      ack: () => { s.forEach(x => { if (a.ids ? a.ids.includes(x.id) : !a.id || x.id === a.id) x.acked = 1; }); return true; },
      normal: () => "ok", kill: () => true, block: () => 1, unblock: () => true, setRule: () => true, setNotify: a => { this.mode = a.value; return true; }, setNotifyRule: () => true, addGuard: () => true, removeGuard: () => true, setGuardKill: () => true, unnormal: () => true,
      load: () => {
        const P = (name, percent, more) => ({ key: name.toLowerCase(), name, image: "C:\\Program Files\\" + name.split(".")[0] + "\\" + name, service: null, says: null, percent, seconds: percent * 9000, unknown: false, pid: 100, ...more });
        const S = (service, name, says, percent) => P(name, percent, { key: "service|" + service, service, says, image: "C:\\Windows\\System32\\svchost.exe", pid: 0 });
        const work = [P("game.exe", 21.4), P("browser.exe", 4.8), P("editor.exe", 3.1), P("MsMpEng.exe", 1.2, { name: "Антивирусната на Windows", says: "проверява файловете" }), P("cloud.exe", .9), P("chat.exe", .7), S("WSearch", "Windows Search", "услуга", .4), P("helper32.exe", .06, { unknown: true, image: "C:\\Users\\Ivan\\AppData\\Roaming\\helper\\helper32.exe" })];
        const away = [P("helper32.exe", 18.6, { unknown: true, image: "C:\\Users\\Ivan\\AppData\\Roaming\\helper\\helper32.exe", pid: 9120 }), S("wuauserv", "Windows Update", "услуга: търси и слага обновления", 2.6), P("browser.exe", 1.9), work[3], S("Audiosrv,Dhcp,EventLog", "Звукът на Windows и още 2", "3 услуги в един процес, не могат да се разделят", .1)];
        if (!a.days) return { now: true, total: 33, work: { seconds: 0, programs: work } };
        const from = new Date(Date.now() - (a.days - 1) * 86400000).toISOString().slice(0, 10);
        return { now: false, first: from, from, work: { seconds: 36000 * a.days, programs: work }, away: { seconds: 43200 * a.days, programs: away } };
      },
      loadOf: () => ({ hours: a.days === 1, slots: Array.from({ length: a.days === 1 ? 24 : a.days }, (_, i) => a.days > 1
        ? { at: new Date(Date.now() - (a.days - 1 - i) * 86400000).toISOString().slice(0, 10), work: 2 + i % 3, away: 5 + i % 4 } : i > 21 ? { at: String(i), work: null, away: null } : i < 9 ? { at: String(i), work: null, away: i > 0 && i < 7 ? 31 : .1 } : { at: String(i), work: .2 + i % 4, away: null }) }),
      traffic: () => {
        const n = a.days, two = x => String(x).padStart(2, "0"), days = [], G = 1073741824;
        const list = [["C:\\Program Files\\Browser\\browser.exe", 0.62, 0.05], ["C:\\Program Files\\Games\\launcher.exe", 0.24, 0.004], ["C:\\Windows\\System32\\svchost.exe", 0.06, 0.012],
          ["C:\\Users\\Ivan\\AppData\\Local\\Cloud\\cloud.exe", 0.05, 0.11], ["C:\\Program Files\\Chat\\chat.exe", 0.02, 0.018], ["System", 0.0002, 0.0001]];
        const f = a.program ? list.filter(x => x[0].toLowerCase() === a.program) : list, sumIn = f.reduce((s, x) => s + x[1], 0), sumOut = f.reduce((s, x) => s + x[2], 0);
        const start = new Date(); start.setHours(12, 0, 0, 0);
        if (n > 31) { start.setDate(1); start.setMonth(start.getMonth() - 11); } else start.setDate(start.getDate() - n + 1);
        const from = start.getFullYear() + "-" + two(start.getMonth() + 1) + "-" + two(start.getDate());
        let all = 0;
        for (let i = 0, x = new Date(start); x <= new Date(Date.now() + 43200000) && i < n; i++) {
          const k = (2 + 1.6 * Math.sin(i * 1.7) + (i % 7 > 4 ? 2.5 : 0)) * (n > 31 ? 28 : 1);
          all += k;
          days.push({ day: x.getFullYear() + "-" + two(x.getMonth() + 1) + (n > 31 ? "" : "-" + two(x.getDate())), sent: k * sumOut * G, received: k * sumIn * G, homeSent: k * sumOut * G / 9, homeReceived: k * sumIn * G / 20 });
          if (n > 31) x.setMonth(x.getMonth() + 1); else x.setDate(x.getDate() + 1);
        }
        if (a.only) all = (x => x ? x.received / G / sumIn : 0)(days.find(x => x.day === a.only));
        return { first: from, from, months: n > 31, days, programs: list.map(([image, i, o]) => ({ program: image.toLowerCase(), image, name: image.split("\\").pop(), trackers: image.includes("rowser") ? 2 : 0,
          received: all * i * G, sent: all * o * G, homeReceived: all * i * G / 20, homeSent: all * o * G / 9 })) };
      },
      live: () => {
        const at = (Date.now() - this.now) / 1000, K = 1024, P = (id, name, i, o, personal, more) => ({ id, name, image: "C:\\Program Files\\" + id + "\\" + name, keys: [name, ("C:\\Program Files\\" + id + "\\" + name).toLowerCase()], pid: 100, start: this.ago(60), running: 1,
          received: 4e6 + i * K * at, sent: 9e5 + o * K * at, personal: personal || 0, secrets: 0, ai: null, blocked: null, ...more });
        return { total: 23, lastId: s[0].id, programs: [P("browser", "browser.exe", 900, 40, 0, { load: 12.4 }), P("chat", "chat.exe", 60, 50, 0, { label: "Chat Studio" }), P("music", "music.exe", 160, 2, 0, { load: 1.6 }),
          P("py", "python.exe", 3, 700, 42 + Math.floor(at / 2), { image: s[0].image, secrets: 1, ai: "Cursor.exe", pid: 9120 }), P("cloud", "cloud.exe", 4, 120, 6 + Math.floor(at / 5), { load: .7 }),
          P("mail", "mail.exe", 9, 2, 0, { load: .4 }), P("sync", "sync.exe", 0, 0, 0, { blocked: 1 }), P("windows", "Windows", 30, 5),
          ...["notes", "photos", "backup", "calendar", "games", "store", "office", "printer", "radio", "maps", "editor", "news", "clock", "scanner"].slice(0, +(new URLSearchParams(location.search).get("more") || 0)).map((n, i) => P(n, n + ".exe", 20 / (i + 1), 6 / (i + 1)))],
          alerts: a.full ? s.filter(x => x.severity > 0 && !x.acked && !x.learned).sort((x, y) => y.severity - x.severity).slice(0, 3).map(x => ({ ...x, running: x.pid > 0 })) : null,
          waits: a.full ? Object.fromEntries([["python.exe", s.filter(x => x.process === "python.exe" && !x.acked)], ["cloud.exe", s.filter(x => x.kind === "autorun" && !x.acked)]].filter(([, w]) => w.length)
            .map(([k, w]) => [k, { ...w[0], red: w.filter(x => x.severity === 2).length, yellow: w.filter(x => x.severity === 1).length }])) : null,
          day: a.full ? { newOnline: 2, groups: [s.find(x => x.kind === "leak"), s.find(x => x.kind === "autorun")].filter(Boolean).map(x => ({ key: x.process || "kind|" + x.kind, name: x.process, label: null, image: x.image, kind: x.kind,
            title: x.title, same: 1, others: 0, severity: x.severity, count: 1, new: x.acked ? 0 : 1, id: x.id, ts: x.ts })).sort((x, y) => y.new - x.new || y.severity - x.severity) } : null,
        };
      },
      companies: () => {
        const rows = [["Example Video", "IE", 2.1e5, 4.4e7, [], ["browser"]], ["Example Hosting", "DE", 7.3e6, 8e4, [], ["py", "cloud"]], ["Example Cloud", "US", 9e5, 6.1e6, ["example.com", "files.example.net"], ["browser", "chat", "cloud"]], ["Example Systems", "US", 3e5, 2e6, ["update.example.com"], ["windows"]],
          ["Example Mail", "BG", 1e4, 3e4, ["mail.example.org"], ["mail"]], ["", "", 4e4, 9e4, [], ["browser", "py"]]], names = { py: "python.exe", windows: "Windows" };
        return { on: true, ready: true, first: this.ago(3 * 1440).slice(0, 10), companies: rows.map(([owner, country, sent, received, sites, who]) => ({ owner, country, sent, received, sites, provider: false,
          programs: who.map((w, i) => { const name = names[w] || w + ".exe", part = who.length === 1 ? 1 : i ? .35 / (who.length - 1) : .65; return { program: name, name, image: "C:\\Program Files\\" + w + "\\" + name, sent: sent * part, received: received * part }; }) })) };
      },
      dayOf: () => s.filter(x => (x.process || "kind|" + x.kind) === a.key && x.severity > 0),
      ackDay: () => { s.forEach(x => { if ((x.process || "kind|" + x.kind) === a.key && x.id <= a.upTo) x.acked = 1; }); return 1; },
      waiting: () => s.filter(x => a.keys.includes(x.process || (x.kind === "autorun" ? "cloud.exe" : "")) && !x.normal && x.severity > 0),
      ackProgram: () => { s.forEach(x => { if (a.keys.includes(x.process || (x.kind === "autorun" ? "cloud.exe" : "")) && x.id <= a.upTo) x.acked = 1; }); return 1; },
      touched: () => ({ personal: a.id === "py" ? 42 : 0, secrets: a.id === "py" ? 1 : 0, personalFolders: a.id === "py" ? [{ folder: lang === "bg" ? "<Документи>\\Договори" : "<Documents>\\Contracts", files: 30 }, { folder: lang === "bg" ? "<Работен плот>" : "<Desktop>", files: 12 }] : [], moreFolders: 0,
        personalLast: a.id === "py" ? (lang === "bg" ? ["договор 2026.pdf", "сметка декември.xlsx", "снимка.jpg"] : ["contract 2026.pdf", "bill december.xlsx", "photo.jpg"]).map((file, i) => ({ file, path: file, at: this.ago(3 + i) })) : [], secretNames: a.id === "py" ? [lang === "bg" ? "файл с ключове (.env)" : "a file with keys (.env)"] : [], uncounted: a.id === "windows", since: this.ago(190), guards: 1, paused: 0,
        entered: a.id === "py" ? ["D:\\Work"] : [], users: a.id === "browser" ? ["Messiah", "Game Launcher"] : [] }),
      // Sample moments: a leak with its helper, and the same hours of today for everyone.
      hour: () => a.hour === 8 || a.hour === 5 ? s.slice(a.hour === 8 ? 0 : 1).map(x => ({ ...x, ts: new Date(new Date().setHours(a.hour, 20, 0, 0)).toISOString() })) : [],
      hours: () => Array.from({ length: 24 }, (_, h) => ({ received: h > new Date().getHours() ? 0 : 4e8 * (1 + Math.sin(h * 1.3)) * (h > 6 ? 1 : .02), sent: h > new Date().getHours() ? 0 : 2e7, red: h === 8 ? 1 : 0, yellow: h === 5 ? 2 : 0 })),
      times: () => {
        const d = new Date(); d.setDate(d.getDate() - a.ago);
        const end = a.ago ? 288 : Math.floor((new Date().getHours() * 60 + new Date().getMinutes()) / 5) + 1, wave = (i, k) => Math.max(0, Math.sin(i / 17 + k * 1.7) + Math.sin(i / 5.3 + k) * .5), at = i => { const x = new Date(d); x.setHours(0, i * 5 + 2, 0, 0); return x.toISOString(); };
        const bad = Math.floor(end * .62), more = Math.floor(end * .3), points = (k, o, i, f) => Array.from({ length: end }, (_, j) => { const w = j < 84 && k > 1 ? 0 : wave(j, k); return [j, o * w, i * w, w > .9 ? f : 0, 0, 0, 0]; }).filter(x => x[1] + x[2] > 0);
        const P = (name, id, image, pts) => ({ id: name, name, image: image || "C:\\Program Files\\" + id + "\\" + name, points: pts });
        const worst = s.find(x => x.kind === "leak"), start = s.find(x => x.kind === "autorun");
        return { date: isoDay(d), minutes: 5, first: this.ago(5 * 1440),
          signals: [worst && { ...worst, ts: at(bad + 1) }, start && { ...start, ts: at(more) }].filter(Boolean),
          programs: [P("browser.exe", "browser", null, points(0, 9e5, 4e7, 0)), P("music.exe", "music", null, points(1, 1e4, 8e6, 0)), P("chat.exe", "chat", null, points(2, 2e5, 9e5, 0)), P("mail.exe", "mail", null, points(3, 3e4, 4e5, 0)),
            P("cloud.exe", "cloud", null, points(4, 6e5, 2e4, 2)), P("notes.exe", "notes", null, points(5, 1e4, 3e4, 1)), P("photos.exe", "photos", null, points(6, 4e4, 2e6, 3)), P("backup.exe", "backup", null, points(7, 5e6, 1e4, 4)),
            P("python.exe", "python", s[0].image, [[bad - 1, 0, 2e4, 14, 0, 0, 0], [bad, 3e5, 1e4, 27, 1, 2, 0], [bad + 1, 2.1e6, 1e4, 0, 0, 0, 0], [bad + 2, 4e4, 0, 0, 0, 0, 0]])] };
      },
      things: () => {
        const P = (id, name, opened, last, more) => ({ id, name, image: "C:\\Program Files\\" + id + "\\" + name, opened, changed: 0, deleted: 0, last: this.ago(last), allowed: false, signal: null, new: false, ...more }), k = a.days > 1 ? 5 : 1;
        return { from: this.ago(1440 * a.days), first: this.ago(4000), secrets: [{ ...P("py", "python.exe", 1, 3), names: [lang === "bg" ? "файл с ключове (.env)" : "a file with keys (.env)"] }], personal: [P("py", "python.exe", 41 * k, 3), P("cloud", "cloud.exe", 6 * k, 20), P("editor", "editor.exe", 4 * k, 90, { changed: 3 }), P("photos", "photos.exe", 2 * k, 200), P("old", "viewer.exe", 1, 400)],
          guards: [{ path: "C:\\Users\\Ivan\\Documents\\Лично", paused: false, who: [P("writer", "writer.exe", 3, 1, { allowed: true })] }, { path: lang === "bg" ? "D:\\Договори" : "D:\\Contracts", paused: false, who: [] }, { path: "D:\\Архив", paused: true, who: [] }],
          signals: s.filter(x => ["leak", "secret"].includes(x.kind)) };
      },
      replay: () => {
        const x = s.find(x => x.id === a.id); if (!x || !["leak", "secret", "mass-change"].includes(x.kind)) return null;
        const at = q => new Date(Date.parse(x.ts) - q * 1000).toISOString(), who = "python.exe";
        return { chain: [{ name: "Cursor.exe", image: "C:\\Program Files\\Cursor\\Cursor.exe", start: at(300) }, { name: who, image: x.image, start: at(60) }],
          steps: [{ at: at(52), do: "open", who, what: "<Документи>\\Проекти", n: 1, bytes: 0, file: "план.docx" }, { at: at(47), do: "open", who, what: "<Документи>\\Проекти", n: 38, bytes: 0, file: "a.txt" },
            { at: at(40), do: "open", who, what: ".env", n: 1, bytes: 0, file: ".env", secret: true }, { at: at(21), do: "send", who, what: "files.example.net (203.0.113.7:443)", n: 0, bytes: 1150000 }, { at: at(6), do: "send", who, what: "files.example.net (203.0.113.7:443)", n: 0, bytes: 1250000 }],
          to: [{ name: "files.example.net", bytes: 2400000 }], told: x.ts };
      },
      programs: () => [
        { pid: 9120, name: "python.exe", image: s[0].image, start: this.ago(4), end: null, parent: "explorer.exe → Cursor.exe", ai: "Cursor.exe", sent: 2516582, places: 2, personal: 41, secrets: 1, changed: 0, deleted: 0 },
        { pid: 3312, name: "brave.exe", image: "C:\\Program Files\\BraveSoftware\\Brave-Browser\\Application\\brave.exe", start: this.ago(200), end: null, parent: "explorer.exe", ai: null, sent: 18400000, places: 37, personal: 0, secrets: 0, changed: 0, deleted: 0 },
        { pid: 7781, name: "OneDrive.exe", image: "C:\\Program Files\\Microsoft OneDrive\\OneDrive.exe", start: this.ago(190), end: null, parent: "explorer.exe", ai: null, sent: 5200000, places: 4, personal: 120, secrets: 0, changed: 3, deleted: 0 },
        { pid: 9001, name: "curl.exe", image: "C:\\Windows\\System32\\curl.exe", start: this.ago(12), end: this.ago(12), parent: "Cursor.exe → powershell.exe", ai: "Cursor.exe", sent: 3100, places: 1, personal: 0, secrets: 0, changed: 0, deleted: 0 },
      ],
      story: () => ({ pid: 9120, name: "python.exe", image: s[0].image, start: this.ago(4), end: null, parent: "explorer.exe → Cursor.exe", ai: "Cursor.exe", command: "python helper.py --sync --all",
        sentTo: [{ where: "57.144.226.145:443", name: "edge-dgw-shv-01-sof2.facebook.com", bytes: 1150000 }, { where: "140.82.114.21:443", name: "lb-140-82-114-21-iad.github.com", bytes: 160000 },
          { where: "140.82.114.22:443", bytes: 147000 }, { where: "146.75.0.159:443", name: "ton.twimg.com", bytes: 91000 }, { where: "35.165.15.40:443", bytes: 54000 },
          { where: "172.64.151.110:443", name: "video.twimg.com", bytes: 37000 }, { where: "140.82.121.4:443", name: "github.com", bytes: 29000 },
          { where: "140.82.121.6:443", name: "api.github.com", bytes: 6000 }, { where: "104.18.28.234:443", name: "grok.com", bytes: 4000 }, { where: "104.18.29.234:443", name: "grok.com", bytes: 3000 }], personalFolders: "<Документи>\\Проекти (38), <Документи> (3)",
        secretList: ["<Документи>\\Проекти\\.env (файл с ключове (.env))"], changedFolders: "", deletedFolders: "", children: [{ pid: 9150, name: "git.exe" }] }),
      devices: () => ({ signals: [], usb: [{ name: "Apple iPhone", kind: "phone", here: true, first: this.ago(14000), last: this.ago(25) }, { name: "USB Flash Disk", kind: "disk", here: false, first: this.ago(9000), last: this.ago(4300) }], networks: ["Wi-Fi „Вкъщи“"], routers: [{ net: "Wi-Fi „Вкъщи“", ip: "192.168.1.1", mac: "02-00-5E-10-00-01", maker: "Router maker" }],
        devices: [{ net: "Wi-Fi „Вкъщи“", mac: "00-00-5E-00-53-02", ip: "192.168.1.20", online: true, maker: "Samsung Electronics", name: "Living-room-TV", nameFrom: "mdns", kind: "tv", model: "UE43", since: this.ago(2000) },
                  { net: "Wi-Fi „Вкъщи“", mac: "02-00-5E-10-00-03", ip: "192.168.1.31", online: true, maker: "сменящ се адрес (телефон или лаптоп)", name: "iPhone", nameFrom: "mdns", kind: "phone", given: "Телефонът ми", since: this.ago(30) },
                  { net: "Wi-Fi „Вкъщи“", mac: "00-00-5E-00-53-04", ip: null, online: false, last: this.ago(95), maker: null, since: this.ago(5000) },
                  { net: "Wi-Fi „Вкъщи“", mac: "00-00-5E-00-53-05", ip: "192.168.1.40", online: true, maker: null, new: true, since: this.ago(12) }] }),
      startup: () => {
        const it = (group, name, where, command, file, signer, extra) => Object.assign({ group, name, where, command, file, signer, windows: false, on: true, missing: false,
          since: null, changed: null, signal: 0, new: false, level: 0, flags: [], key: group + "|" + name, measure: null }, extra, {
          canOff: !(extra && extra.windows) && !(extra && extra.on === false) && group !== "deep" });
        return { installed: this.ago(9000), viewed: this.ago(3000), items: [
          it("login", "Updater", "При влизане · Ivan", "\"C:\\Users\\Ivan\\AppData\\Roaming\\svc\\upd.exe\" /silent", "C:\\Users\\Ivan\\AppData\\Roaming\\svc\\upd.exe", null,
            { since: this.ago(40), changed: this.ago(40), signal: 11, new: true, level: 2, flags: [{ level: 2, text: "Тръгва от папка, в която всяка програма може да пише, и няма подпис." }] }),
          it("login", "MicrosoftEdgeAutoLaunch_B7BE9CEC", "При влизане · Ivan", "\"C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe\" --no-startup-window --win-session-start",
            "C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe", "Microsoft Corporation"),
          it("login", "Discord", "При влизане · Ivan", "\"C:\\Users\\Ivan\\AppData\\Local\\Discord\\Update.exe\" --processStart Discord.exe", "C:\\Users\\Ivan\\AppData\\Local\\Discord\\Update.exe", "Discord Inc.",
            { flags: [{ level: 0, text: "Тръгва от папка на потребителя (така се инсталират някои програми)." }] }),
          it("login", "Steam", "При влизане · Ivan", "\"C:\\Program Files (x86)\\Steam\\steam.exe\" -silent", "C:\\Program Files (x86)\\Steam\\steam.exe", "Valve Corp.", { on: false, measure: 5 }),
          it("login", "SecurityHealth", "При влизане · компютъра", "%windir%\\system32\\SecurityHealthSystray.exe", "C:\\Windows\\system32\\SecurityHealthSystray.exe", null, { windows: true }),
          it("task", "BackupHelper", "Планирана задача", "powershell.exe -w hidden -enc SQBFAFgA…", "C:\\Windows\\System32\\WindowsPowerShell\\v1.0\\powershell.exe", null,
            { since: this.ago(4000), level: 2, signal: 9, flags: [{ level: 2, text: "Пуска скрита (кодирана) команда: IEX (New-Object Net.WebClient).DownloadString(…)" }] }),
          it("task", "GoogleUpdaterTaskSystem", "Планирана задача", "\"C:\\Program Files (x86)\\Google\\GoogleUpdater\\updater.exe\" --wake", "C:\\Program Files (x86)\\Google\\GoogleUpdater\\updater.exe", "Google LLC"),
          it("task", "Microsoft\\Windows\\UpdateOrchestrator\\Schedule Scan", "Планирана задача", "%systemroot%\\system32\\usoclient.exe StartScan", "C:\\Windows\\system32\\usoclient.exe", null, { windows: true }),
          it("service", "PostgreSQL Server 18 (postgresql-x64-18)", "Услуга", "\"C:\\Program Files\\PostgreSQL\\18\\bin\\pg_ctl.exe\" runservice -N postgresql-x64-18", "C:\\Program Files\\PostgreSQL\\18\\bin\\pg_ctl.exe", null,
            { level: 1, flags: [{ level: 1, text: "Програмата няма подпис: не се знае кой я е направил." }] }),
          it("service", "Corsair (CorsairLLAccess)", "Драйвер", "\\??\\C:\\Program Files\\Corsair\\CorsairLLAccess64.sys", "C:\\Program Files\\Corsair\\CorsairLLAccess64.sys", null,
            { missing: true, level: 1, flags: [{ level: 1, text: "Файлът, който трябва да тръгне, го няма. Остатък от махната програма или нещо изтрито." }] }),
          it("service", "Windows Defender (WinDefend)", "Услуга", "\"C:\\ProgramData\\Microsoft\\Windows Defender\\Platform\\4.18\\MsMpEng.exe\"", "C:\\ProgramData\\Microsoft\\Windows Defender\\Platform\\4.18\\MsMpEng.exe", "Microsoft Windows", { windows: true }),
          it("deep", "Shell", "Winlogon (влизане в Windows)", "explorer.exe", "C:\\Windows\\explorer.exe", null, { windows: true }),
        ], settings: [
          { group: "hosts", name: "ase.autodesk.com", value: "127.0.0.1", since: null, signal: 0, new: false, level: 0, flags: [] },
          { group: "dns", name: "Wi-Fi", value: "192.168.1.1", since: null, signal: 0, new: false, level: 0, flags: [] },
          { group: "root-cert", name: "Microsoft Root Certificate Authority 2011 (до 22.03.2036)", value: "на компютъра", since: null, signal: 0, new: false, level: 0, flags: [] },
          { group: "extension", name: "uBlock Origin", value: "Brave · Ivan · Default · версия 1.62 от 12.12.2026", since: this.ago(600), signal: 0, new: true, level: 1, flags: [{ level: 1, text: "Може да: чете и променя всички сайтове, които отваряш." }] },
        ] };
      },
      "startup.seen": () => true,
      "startup.off": () => 6,
      "windows.day": () => {
        const hours = pattern => Array.from({ length: 24 }, (_, i) => {
          const d = new Date(this.now - (23 - i) * 3600000);
          const v = pattern(i);
          return { hour: d.toISOString().slice(0, 13) + ":00", starts: v[0] || 0, sent: v[1] || 0, sentHome: v[2] || 0, reads: v[3] || 0 };
        });
        const act = (id, pattern, extra) => {
          const h = hours(pattern);
          return Object.assign({ id, hours: h, starts: h.reduce((s, x) => s + x.starts, 0), sent: h.reduce((s, x) => s + x.sent, 0),
            sentHome: h.reduce((s, x) => s + x.sentHome, 0), reads: h.reduce((s, x) => s + x.reads, 0), to: [], programs: [], signals: 0 }, extra);
        };
        return { from: this.ago(1440), activities: [
          act("update", i => i === 3 || i === 4 ? [6, 180000000] : i === 15 ? [2, 900000] : [], { to: [{ where: "windowsupdate.com", bytes: 176000000 }, { where: "delivery.mp.microsoft.com", bytes: 4900000 }],
            programs: ["MoUsoCoreWorker.exe", "TiWorker.exe", "svchost.exe"] }),
          act("defender", i => i % 4 === 0 ? [1, 300000, 0, 40] : [], { to: [{ where: "wdcp.microsoft.com", bytes: 2400000 }], programs: ["MsMpEng.exe", "MpCmdRun.exe"] }),
          act("search", i => i > 18 ? [3, 0, 0, 120] : [], { programs: ["SearchProtocolHost.exe", "SearchIndexer.exe"] }),
          act("delivery", i => i === 3 || i === 4 ? [0, 0, 24000000] : [], { programs: ["svchost.exe"], signals: 1 }),
          act("telemetry", i => i % 6 === 2 ? [1, 120000] : [], { to: [{ where: "events.data.microsoft.com", bytes: 480000 }], programs: ["CompatTelRunner.exe", "svchost.exe"] }),
          act("microsoft", i => i > 8 ? [0, 60000, 0, i === 20 ? 74 : 0] : [], { to: [{ where: "microsoft.com", bytes: 600000 }, { where: "office.com", bytes: 120000 }], programs: ["msedge.exe", "OneDrive.exe"], signals: 1 }),
          act("maintenance", () => []), act("store", () => []),
        ] };
      },
      notify: async () => ({ mode: this.mode || "balanced", week: { red: 7, balanced: 19, all: 41 }, rules: (await this.call("rules", {})).map(x => ({ ...x, choice: x.kind === "ai-script" ? "never" : "template", locked: x.kind === "messiah-stopped" })) }),
      rules: () => [
        { kind: "leak", group: "files", name: "Изнасяне на данни", meaning: "Програма прочете твои файлове и изпрати данни навън.", canTurnOff: true, on: true },
        { kind: "ai-script", group: "commands", name: "Команди на ИИ агенти", meaning: "ИИ инструмент пуска скрипт или команда (сиво, за историята).", canTurnOff: true, on: false },
        { kind: "messiah-stopped", group: "messiah", name: "Messiah беше спрян", meaning: "Пазачът е бил спрян, докато Windows работи.", canTurnOff: false, on: true }],
      guards: () => [{ path: "C:\\Users\\Ivan\\Documents\\Лично", kill: true, canary: true, allow: ["C:\\Program Files\\Microsoft Office\\root\\Office16\\WINWORD.EXE"], pausedUntil: null }, { path: lang === "bg" ? "D:\\Договори" : "D:\\Contracts", kill: true, canary: true, locked: this.lock ? this.lock.locked : true, rights: "-", allow: [], pausedUntil: this.lock ? this.lock.until : null },
                     { path: "D:\\Архив", kill: false, canary: true, allow: [], pausedUntil: new Date(Date.now() + 600000).toISOString() }],
      pauseGuard: () => { if (/Договори|Contracts/.test(a.path)) this.lock = { at: Date.now(), on: a.minutes < 0, locked: true, until: a.minutes < 0 ? null : new Date(a.minutes ? Date.now() + a.minutes * 6e4 : 253402200000000).toISOString() }; return true; },
      lockGuard: () => { if (/Договори|Contracts/.test(a.path)) this.lock = { at: Date.now(), on: a.on, locked: a.on, until: null }; return true; },
      lockState: () => { const s = (Date.now() - (this.lock || { at: 0 }).at) / 1000; return /Договори|Contracts/.test(a.path) && s < 9 ? { working: true, on: this.lock.on, percent: s < 1 ? null : Math.round((s - 1) * 12) } : { working: false }; }, allowGuard: () => "WINWORD.EXE", disallowGuard: () => true, "app.pickProgram": () => null,
      normalList: () => [{ key: "net|spotify", since: this.ago(300), how: "learned", title: "Spotify.exe излезе в интернет за първи път" },
        ...[24571, 27108, 26408, 24060].map(p => ({ key: "listen|system|" + p, since: this.ago(60), how: "learned", title: "System чака връзки от мрежата" })),
        { key: "sweep|c:\\windows\\system32\\sihost.exe|Работен плот", since: this.ago(500), how: "user", title: "sihost.exe претърсва лични файлове" }],
      measures: () => [{ id: 1, ts: this.ago(25), kind: "block", target: "C:\\Tools\\sync.exe", detail: "sync.exe", active: 1 }],
      "app.settings": () => ({ lang }),
      mails: () => this.mails,
      "mails.check": () => {
        const address = a.address.trim().toLowerCase(), leaks = [{ name: "Example Shop", site: "shop.example.net", date: "2024", lost: ["password", "mail", "phone"], sure: true }, { name: "Example Forum", site: "forum.example.org", date: "2021", lost: ["mail", "address"], sure: true }];
        if (a.remember) this.mails = [...this.mails.filter(m => m.address !== address), { address, at: new Date().toISOString(), leaks }];
        return { address, state: "leaked", leaks, kept: this.mails };
      },
      "mails.forget": () => this.mails = this.mails.filter(m => m.address !== a.address),
      sites: () => this.sites, "sites.find": () => [{ domain: "shop.example.net", title: "Example Shop" }],
      "sites.add": () => { this.sites.sites.push({ domain: a.domain.trim(), leaks: [], done: false }); return this.sites; },
      "sites.remove": () => { this.sites.sites = this.sites.sites.filter(s => s.domain !== a.domain); return this.sites; },
      "sites.done": () => { this.sites.sites.find(s => s.domain === a.domain).done = a.on; return this.sites; },
      "update.state": () => ({ current: "2.0.0", checkOn: true, signed: true, lastCheck: this.ago(90), phase: "idle", percent: 0, error: null,
        available: { version: "2.1.0", published: this.ago(600), size: 83000000, notes: ["- Faster start", "- Fewer false alarms from file dialogs"].join("\n"), page: null } }),
      "filecheck.state": () => ({ hasKey: true, today: 3 }), "filecheck.setKey": () => ({ hasKey: !!a.key, today: 0 }),
      guardVisits: () => [{ folder: "c:\\users\\ivan\\documents\\лично", image: "c:\\windows\\explorer.exe", program: "explorer.exe", today: 3, files: 11, last: new Date(Date.now() - 5e6).toISOString() }],
      guardNames: () => ["договор 2026.pdf", "нотариален акт.pdf", "сметки\\декември.xlsx"].map((file, i) => ({ file, image: "c:\\windows\\explorer.exe", at: new Date(Date.now() - 5e6 - i * 4e4).toISOString() })),
      "filecheck.known": () => null,
      "filecheck.check": () => ({ path: a.path, sha: "0".repeat(64), known: 1, bad: 0, odd: 0, engines: 71, text: "Нито една от 71 проверки не го смята за вреден." }),
      "aiTools.mark": () => true, "aiTools.not": () => true, "aiTools.may": () => ({ may: /sync|python/.test(a.image), marked: false, script: /python/.test(a.image) ? "main.py · tool" : null }),
      aiTools: async () => {
        const bg = lang === "bg", many = { 1: 1, 7: 5, 30: 17 }[a.days] || 5, red = (await this.call("signals", { limit: 50, learned: false })).filter(s => s.severity > 0).slice(0, 2);
        const tool = (id, name, maker, country, now, last, folders, to, ran, events) => {
          folders = folders.map(([path, read, changed, deleted, personal]) => ({ path, personal: !!personal, read: read * many, changed: changed * many, deleted: deleted * many }));
          const sum = k => folders.reduce((s, f) => s + f[k], 0);
          return { id, name, maker, country, marked: id.includes("\\"), local: id === "four", now, last: Date.now() / 1000 - last * 60, read: sum("read"), changed: sum("changed"), deleted: sum("deleted"), sent: to.reduce((s, x) => s + x[2], 0) * many * 1048576, received: 0, folders,
            to: to.map(([name, country, mb]) => ({ name, country, sent: mb * many * 1048576 })), ran: ran.map(([name, n]) => ({ name, times: n * many })), events };
        };
        return { first: this.ago(4 * 1440).slice(0, 10), tools: [
          tool("one", "Example Code", "Example AI", "US", true, 1, [[bg ? "C:\\Users\\Ivan\\Documents\\Бележки" : "C:\\Users\\Ivan\\Documents\\Notes", 2, 0, 0, true], ["F:\\my-game", 212, 64, 3], ["F:\\website", 41, 9, 0]], [["Example AI", "US", 61], ["Example Hosting", "DE", 4], ["", "", .3]], [["git.exe", 38], ["node.exe", 21], ["powershell.exe", 12]], red),
          tool("two", "Example Agent", "Sample Models", "CN", false, 95, [["F:\\my-game", 88, 52, 0]], [["Sample Models", "CN", 32]], [["node.exe", 14]], []),
          tool("three", "Example Studio", "Sample Lab", "JP", false, 1500, [["F:\\website", 12, 4, 1]], [["Sample Lab", "JP", 7], ["Example Cloud", "FR", 2]], [], []),
          tool("four", "Example Local", "", "", false, 2100, [["F:\\models", 9, 2, 0]], [["Example Hosting", "DE", .4]], [["python.exe", 2]], []),
          tool("c:\\tools\\local model\\run.exe", "run", "", "", false, 2900, [["F:\\models", 6, 1, 0]], [], [], [])],
          maybe: [{ image: "C:\\Tools\\helper.exe", name: "helper.exe", services: [{ name: "Sample Models", country: "CN" }] }] };
      },
      "talks.set": () => true,
      peeks: () => [{ program: "b", image: "C:\\Program Files\\Chat Studio\\chat.exe", name: "chat.exe", items: [{ what: "copied", times: 46, today: 9 }, { what: "screen", times: 2, today: 0 }] },
        { program: "c", image: "C:\\Program Files\\Browser\\browser.exe", name: "browser.exe", items: [{ what: "copied", times: 12, today: 3 }] }, { program: "d", image: "C:\\Program Files\\Graphics\\container.exe", name: "container.exe", items: [{ what: "keys", times: 5, today: 1 }] }]
        .filter(p => !a.keys.length || p.program === "c" && a.keys.some(k => k.includes("rowser"))),
      asks: () => [{ program: "a", image: "C:\\Program Files\\Drawing\\update.exe", name: "update.exe", items: [{ what: "disk", times: 340, today: 28 }, { what: "computer", times: 210, today: 17 }] },
        { program: "b", image: "C:\\Program Files\\Browser\\browser.exe", name: "browser.exe", items: [{ what: "processor", times: 1, today: 1 }] }].filter(p => !a.keys.length || p.program === "b" && a.keys.some(k => k.includes("rowser"))),
      talks: () => ({ on: true, ready: true, browser: /browser|brave|chrome/i.test(a.keys[0] || ""), from: this.ago(6 * 1440).slice(0, 10), first: this.ago(3 * 1440).slice(0, 10), owners: a.keys.length ? [["Example Cloud", "US", 9e5, 6.1e6], ["Example Video", "IE", 2.1e5, 4.4e7], ["Example Hosting", "DE", 7.3e6, 8e4], ["", "", 4e4, 9e4], ["Example Mail", "BG", 1e4, 3e4]]
        .map(([owner, country, sent, received]) => ({ owner, country, sent, received, provider: owner === "Example Video", sites: owner === "Example Cloud" ? ["example.com", "files.example.net"] : [] })).sort((x, y) => y.sent + y.received - x.sent - x.received) : [],
        trackers: a.keys.length ? [{ name: "metrics.example.net", owner: "Example Cloud", sent: 5e4, received: 9e3 }, { name: "telemetry.example.org", owner: "Example Hosting", sent: 2e4, received: 4e3 }] : [] }),
      "update.check": () => true, "update.install": () => true, "update.setCheck": () => true,
      "ai.settings": () => { const x = this._ai || (this._ai = { mode: "local", localUrl: "http://127.0.0.1:5001/v1", localModel: "example-model" }); return { modelFile: "", loaded: !!x.modelFile, ...x, name: x.modelFile ? x.modelFile.split("\\").pop().replace(".gguf", "") : x.localModel, ready: x.mode === "local" }; },
      "ai.change": () => Object.assign(this._ai, a),
      "ai.home": () => ({ running: [{ url: "http://127.0.0.1:5001/v1", program: "KoboldCpp", model: "example-model", name: "example-model" }], here: [{ file: "F:\\models\\example-12b.gguf", name: "example-12b", size: 6.9e9, big: false }, { file: "F:\\models\\example-30b.gguf", name: "example-30b", size: 1.7e10, big: true }, ...(this._gone ? [] : [{ file: "D:\\Messiah models\\gemma-4-E4B_q4_0-it.gguf", name: "gemma-4-E4B_q4_0-it", size: 5154941280, big: false, mine: true }])],
        offers: [{ id: "gemma-12b", maker: "Google", name: "Gemma 4 12B", size: 6975879296, part: 0, best: true, folder: "D:\\Messiah models" }, { id: "qwen-9b", maker: "Qwen (Alibaba)", name: "Qwen 3.5 9B", size: 5680522464, part: 2.1e9, best: false, folder: "D:\\Messiah models" }], weak: false, runner: 31272953, chosen: (this._ai || {}).modelFile || "", fetch: this._get || null }),
      "ai.get": () => { this._get = { name: "Gemma 4 12B", have: 0, total: 6975879296, done: false, error: "" }; return true; },
      "ai.use": () => { this._ai = { mode: "local", modelFile: a.file, localUrl: "", localModel: "" }; this._get = { name: "", have: 0, total: 0, done: true, error: "" }; return true; },
      "ai.fetch": () => { const g = this._get; if (g && !g.done) g.have = Math.min(g.total, g.have + 1.2e9); return g || null; },
      "ai.getStop": () => { Object.assign(this._get, { done: true, error: lang === "en" ? "Stopped. Press again to go on from where it stopped." : "Спряно. Натисни пак, за да продължи оттам, докъдето е стигнало." }); return true; },
      "ai.delete": () => { if (a.file) this._gone = true; return true; }, "ai.pick": () => null, "ai.letGo": () => { this._free = true; return true; },
      "ai.memory": () => this._free ? { name: "", left: 0, of: 300, took: 0 } : { name: "example-model", left: 268, of: 300, took: 8e9 },
      "ai.stop": () => true, "ai.forget": () => true,
      "ai.chat": () => ({ model: "example-model", seconds: 4, steps: [{ what: lang === "en" ? "Read signal 12" : "Прочете сигнал 12", facts: '{"program":"python.exe","sent":"2.4 MB"}' }], text: lang === "en" ? "What it is\npython.exe is the Python interpreter, started by Cursor.\n\nWhat it did\nIt read 42 personal files, among them .env with keys, and sent 2.4 MB out.\n\nIs it normal\nIt does not look normal.\n\nWhat to do\nStop it and change the keys." : "Какво е\npython.exe е интерпретатор на Python, пуснат от Cursor.\n\nКакво направи\nПрочете 42 лични файла, сред тях .env с ключове, и изпрати 2,4 MB навън.\n\nНормално ли е\nНе изглежда нормално: синхронизиране не би трябвало да чете .env.\n\nКакво да направиш\nБлокирай интернета ѝ и виж историята. Смени ключовете от .env." }),
    }[op];
    return new Promise((ok, bad) => setTimeout(() => r ? ok(r()) : bad(new Error(op)), 60));
  },
};

start();
