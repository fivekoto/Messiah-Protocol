"use strict";
// The window has no menu. One search at the top leads to everything in the picture, and the long lists slide over it.

const Sheet = {
  open: false,
  from: null, // where the keyboard was, to give it back
  show(name, opts) {
    current = name;
    const box = document.getElementById("sheet"), body = document.getElementById("sheet-body"), same = this.open && body.className === "v-" + name;
    // Every opening gets a place of its own. Pressed twice quickly, or on the way to another list, the older one
    // is still waiting for the guard: it then draws in a place that is no longer on the screen.
    const page = el("div");
    document.getElementById("sheet-title").textContent = name === "search" ? t("search.title", { q: opts?.q || "" }) : t(name === "overview" ? "one.overview" : name === "sites" ? "sites.title" : "nav." + name);
    body.replaceChildren(page);
    body.className = "v-" + name;
    if (!same) body.scrollTop = 0;
    if (!this.open) this.from = document.activeElement;
    this.open = true; Home.shown = false;
    box.classList.add("on"); box.inert = false; document.getElementById("sheet-veil").hidden = false; document.getElementById("view").inert = true;
    if (!same) document.getElementById("sheet-close").focus({ preventScroll: true });
    return views[name](page, opts || {}).catch(fail);
  },
  close() {
    if (!this.open) return;
    this.open = false; Home.shown = windowShown; current = "status";
    const box = document.getElementById("sheet");
    box.classList.remove("on"); box.inert = true; document.getElementById("sheet-veil").hidden = true; document.getElementById("view").inert = false;
    document.getElementById("sheet-body").replaceChildren();
    if (this.from?.isConnected) this.from.focus({ preventScroll: true });
    this.from = null;
    Home.now?.refresh();
  },
};

const Find = {
  items: [], shown: [], at: 0, round: 0,
  // What can always be reached, with the other words people use for it (find.w.* in i18n.js).
  places: [
    ["shield", "things", () => Home.doors.shield()], ["bell", "signals", () => Home.doors.today()], ["sparkle", "ai", () => Home.doors.ai()], ["globe", "companies", () => Home.doors.internet()],
    ["network", "network", () => Home.doors.network()], ["app", "windows", () => Home.doors.windows()], ["history", "month", () => Home.doors.far("month")], ["history", "year", () => Home.doors.far("year")], ["list", "everyone", () => Home.doors.everyone()],
  ],
  more: [["globe", "sites", () => show("sites")], ["key", "secrets", () => Home.doors.thing("secrets")], ["fileText", "personal", () => Home.doors.thing("personal")], ["fileText", "overview", () => show("overview")], ["list", "allSignals", () => { signalOpts = { filter: "all" }; show("signals", signalOpts); }],
    ["list", "programs", () => show("programs")], ["swap", "traffic", () => show("traffic")], ["target", "load", () => show("load")], ["network", "devices", () => show("devices")], ["power", "startup", () => show("startup")]],
  settings: [["bell", "notify"], ["list", "rules"], ["folderLock", "guards"], ["check", "normal"], ["ban", "measures"], ["sparkle", "advisor"], ["shield", "files"], ["download", "update"], ["globe", "language"], ["info", "about"]],
  async gather() {
    const d = Home.doors, out = [], mine = ++this.round;
    if (!d) return;
    const add = (ico, name, kind, go, words, first) => out.push({ ico, name, kind, go, first, text: (name + " " + kind + " " + (words || "")).toLowerCase() });
    for (const [i, k, go] of this.places) add(i, t("find." + k), t("find.k." + k), go, t("find.w." + k), true);
    for (const [i, k, go] of this.more) add(i, t("find." + k), t("find.k." + k), go, t("find.w." + k));
    for (const p of d.programs()) add("terminal", p.label || p.name, t("find.program"), () => d.program(p), p.name + " " + p.image);
    for (const [i, tab] of this.settings) add(i, t("settings." + tab), t("nav.settings"), () => show("settings", { tab }), t("find.w." + tab));
    this.items = out;
    const safe = f => f().catch(e => { if (Check.on) fail(e); });
    await Promise.all([
      safe(async () => { for (const g of await call("guards")) add(g.locked && !guardState(g).paused ? "lock" : g.locked ? "lockOpen" : "folderLock", g.path.split("\\").filter(Boolean).pop() || g.path, guardState(g).text, () => d.folder(g.path), t("find.w.folder") + " " + g.path); }),
      safe(async () => { for (const c of (await d.companies()).companies) if (c.owner) add("globe", c.owner, t("find.company") + " · " + t(c.programs.length === 1 ? "things.who1" : "things.whoN", { n: c.programs.length }), () => d.company(c.owner, c.country), c.sites.join(" ")); }),
      safe(async () => { for (const x of (await call("aiTools", { days: 7 })).tools) add("sparkle", x.name, t("find.tool"), () => d.tool(x.id), x.maker); }),
      safe(async () => { for (const x of (await call("devices")).devices) add("phone", deviceName(x), t("find.device"), () => d.network(x.mac), x.maker || ""); }),
      safe(async () => {
        const w = await d.windowsAll();
        for (const x of w.d.items) add("power", x.name.split("\\").pop(), t("find.start"), () => { d.group(x.group); openStartItem(x, w.d); }, x.command);
        for (const x of w.d.settings) add("sliders", t("startup.g." + x.group) + ": " + x.name, t("find.windowsSetting"), () => { d.group("settings"); openSetting(x); }, x.value);
      }),
      safe(async () => { for (const s of await call("signals", { limit: 40, min: 1 })) add("bell", s.title, t("find.signal") + " · " + when(s.ts), () => openSignal(s.id), s.process); }),
    ]);
    if (mine === this.round && !this.list.hidden) this.fill();
  },
  fill() {
    const typed = this.box.value.trim(), q = typed.toLowerCase(), words = q.split(/\s+/).filter(Boolean);
    let hits = words.length ? this.items.filter(x => words.every(w => x.text.includes(w))) : this.items.filter(x => x.first);
    if (words.length) {
      const rank = x => (x.name.toLowerCase().startsWith(q) ? 0 : x.name.toLowerCase().includes(q) ? 1 : 2) - (x.first ? .5 : 0);
      hits = hits.map((x, i) => [x, rank(x), i]).sort((a, b) => a[1] - b[1] || a[2] - b[2]).map(x => x[0]).slice(0, 9);
    }
    if (q.length > 1) hits.push({ ico: "search", name: t("find.all", { q: typed }), kind: t("find.k.all"), go: () => startSearch(typed) });
    // A question is asked, not searched for: it then comes first.
    if (q.length > 2) { const ask = { ico: "sparkle", name: t("find.ask", { q: typed }), kind: t("find.k.ask"), go: () => openAsk(typed, true) }; /\?$/.test(q) || words.length > 2 || new RegExp("^(" + t("find.askWords") + ")\\s").test(q) ? hits.unshift(ask) : hits.splice(-1, 0, ask); }
    this.shown = hits; this.at = Math.min(this.at, Math.max(0, hits.length - 1));
    this.list.replaceChildren(...[!words.length && el("p", { class: "muted small", text: t("find.where") }), ...hits.map((x, i) => el("button", { role: "option", id: "go" + i, tabindex: "-1", "aria-selected": String(i === this.at), class: i === this.at ? "on" : null, onpointerdown: e => e.preventDefault(), onclick: () => this.go(x) },
      icon(x.ico), el("span", null, el("strong", { text: x.name }), el("span", { class: "muted small", text: x.kind }))))].filter(Boolean));
    this.box.setAttribute("aria-activedescendant", hits.length ? "go" + this.at : "");
    this.list.querySelector(".on")?.scrollIntoView({ block: "nearest" });
  },
  start() { this.at = 0; this.list.hidden = false; this.box.setAttribute("aria-expanded", "true"); const job = this.gather(); this.fill(); return job; },
  stop() { this.round++; this.list.hidden = true; this.box.setAttribute("aria-expanded", "false"); this.box.value = ""; this.box.blur(); },
  go(x) { this.stop(); Sheet.close(); closeDrawer(); Home.doors.from(); x.go(); },
  // Home, bell and settings beside the search; the keys that lead to it.
  begin() {
    const get = id => document.getElementById(id), box = this.box = get("go-q"), bell = get("bell"), gear = get("gear");
    this.list = get("go-list");
    get("go-ico").append(icon("search")); bell.prepend(icon("bell")); get("ask-open").prepend(icon("sparkle")); get("ask-open").addEventListener("click", () => { Sheet.close(); openAsk(); }); gear.prepend(icon("sliders"));
    get("home").addEventListener("click", () => { closeDrawer(); show("status"); Home.doors?.table(); });
    bell.addEventListener("click", () => { Sheet.close(); Home.doors?.today(); });
    gear.addEventListener("click", () => { if (Sheet.open && current === "settings") Sheet.close(); else show("settings"); });
    get("sheet-close").addEventListener("click", () => Sheet.close()); get("sheet-veil").addEventListener("click", () => Sheet.close());
    box.addEventListener("focus", () => this.start());
    box.addEventListener("blur", () => setTimeout(() => { if (document.activeElement !== box) { this.list.hidden = true; box.setAttribute("aria-expanded", "false"); } }, 120));
    box.addEventListener("input", () => { if (this.list.hidden) return this.start(); this.at = 0; this.fill(); });
    box.addEventListener("keydown", e => {
      const n = this.shown.length;
      if ((e.key === "ArrowDown" || e.key === "ArrowUp") && n) { e.preventDefault(); this.at = (this.at + (e.key === "ArrowDown" ? 1 : n - 1)) % n; this.fill(); }
      else if (e.key === "Enter" && this.shown[this.at]) { e.preventDefault(); this.go(this.shown[this.at]); }
      else if (e.key === "Escape") { e.stopPropagation(); this.stop(); }
    });
    window.addEventListener("keydown", e => {
      const typing = /^(INPUT|TEXTAREA|SELECT)$/.test(document.activeElement?.tagName || "");
      if (e.ctrlKey && /^Key[FK]$/.test(e.code) || e.key === "/" && !typing) { e.preventDefault(); e.stopPropagation(); box.focus(); box.select(); }
      else if (e.key === "Escape" && Sheet.open && get("drawer").hidden && !document.querySelector(".modal-scrim") && document.activeElement !== box) { e.stopPropagation(); Sheet.close(); }
    }, true);
  },
};
