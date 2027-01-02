// The living start page: a table with the shield and your things in the middle, the busiest programs around them and
// the internet beyond its edge. Press a program and you go into it; a signal can be shown again step by step.
// Movement always means something: a dot is traffic, a colour is danger, a wave is something that happened.
// Nothing runs while the page is not shown, and it draws less when you work in another program.
"use strict";

/// Which files of yours a program opened: how many, in which folders, and the last ones by name.
const personalWords = d => [el("div", { text: t("live.files.n", { n: d.personal }) }),
  el("ul", { class: "live-files" }, d.personalFolders.map(f => el("li", { text: f.folder + " · " + f.files })), d.moreFolders > 0 && el("li", { text: t("live.files.folders", { n: d.moreFolders }) })),
  d.personalLast.length > 0 && el("div", { class: "muted small", text: t("live.files.last") }),
  d.personalLast.length > 0 && el("ul", { class: "live-files" }, d.personalLast.map(f => el("li", { title: f.path }, el("span", { text: f.file }), el("span", { class: "muted", text: " · " + when(f.at) }))))].filter(Boolean);
/// Which passwords and keys a program opened, by name: the first ones, and how many more.
const secretWords = (did, most = 2) => did.secretNames.slice(0, most).join(", ") + (did.secrets > most ? " " + t("live.secrets.more", { n: did.secrets - most }) : "");

const Table = {
  now: null, // the page on the screen, if any

  // --- How much it moves ---
  modes: ["full", "less", "none"],
  get move() {
    let m; try { m = localStorage.getItem("move"); } catch { }
    return this.modes.includes(m) ? m : matchMedia("(prefers-reduced-motion: reduce)").matches ? "none" : "full";
  },
  set move(m) { try { localStorage.setItem("move", m); } catch { } },
  shown: true, // false while the window is minimized

  icons: new Map(),
  icon(path) {
    if (!native || !path) return Promise.resolve(null);
    if (!this.icons.has(path)) this.icons.set(path, call("app.icon", { path }).catch(() => null));
    return this.icons.get(path);
  },

  // The main colour of an icon, for the ball it lies on.
  tints: new Map(),
  tint(path, src) {
    if (!this.tints.has(path)) this.tints.set(path, new Promise(done => {
      const img = new Image();
      img.onerror = () => done(null);
      img.onload = () => {
        try {
          const c = document.createElement("canvas"), g = c.getContext("2d", { willReadFrequently: true });
          c.width = c.height = 16; g.drawImage(img, 0, 0, 16, 16);
          const d = g.getImageData(0, 0, 16, 16).data, sum = [0, 0, 0];
          let all = 0;
          for (let i = 0; i < d.length; i += 4) {
            const w = (Math.max(d[i], d[i + 1], d[i + 2]) - Math.min(d[i], d[i + 1], d[i + 2])) / 255 * d[i + 3] / 255;
            all += w; for (let k = 0; k < 3; k++) sum[k] += d[i + k] * w;
          }
          done(all > 6 ? `rgb(${sum.map(x => Math.round(x / all)).join(", ")})` : null);
        } catch { done(null); }
      };
      img.src = src;
    }));
    return this.tints.get(path);
  },

  // The shield with a thickness; its mark follows the state of the page.
  solid() {
    const svg = document.createElementNS("http://www.w3.org/2000/svg", "svg"), body = "M16 1.5 29 6v10c0 8.600-6.400 14-13 16.300C9.400 30 3 24.600 3 16V6z";
    svg.setAttribute("viewBox", "0 0 32 34"); svg.setAttribute("aria-hidden", "true");
    svg.innerHTML = `<g transform="translate(0 1.600)"><path class="s" d="${body}"/><path class="back" d="${body}"/></g><path class="s" d="${body}"/><path class="h" d="M16 1.500 3 6v10c0 8.600 6.400 14 13 16.300z"/><path class="m ok" d="M10.200 16.700l4.300 4.300 7.500-8.700"/><path class="m x" d="M16 10v8.500M16 23.500v.01"/>`;
    return svg;
  },

  open(box) {
    let move = this.move;
    const canvas = el("canvas", { "aria-hidden": "true" }), cx = canvas.getContext("2d");
    const face = Home.solid(), centre = el("button", { class: "live-shield", "aria-label": t("things.open"), onclick: () => { if (moved) return; if (show2) endShow(); else if (inShield) leaveLayer(); else intoShield(); } }, face);
    const key = (cls, text) => el("div", null, el("i", { class: cls }), text);
    const back = btn("small", "back", t("live.toTable"), () => leaveLayer()), where = el("div", { class: "live-where" });
    const reset = btn("small quiet", "history", t("live.reset"), () => { turned = Math.round(turned / 360) * 360; tilt = 0; });
    const list = btn("small", "list", t("live.list"), () => everyone()), away2 = btn("small live-out", "network", t("net.out"), () => intoNetwork()), ai2 = btn("small", "sparkle", t("one.ai"), () => openAi()), net3 = btn("small", "globe", t("live.net"), () => openInternet()), win2 = btn("small", "app", "Windows", () => openWindows()), cpu2 = btn("small", "target", t("nav.load"), () => show("load"));
    const top = el("div", { class: "live-top" }, back, where, el("span", { class: "gap" }), reset, list, ai2, net3, away2, win2, cpu2);
    const player = el("div", { class: "live-player", hidden: "" });
    const legend = el("div", { class: "live-key" }, key("files", t("live.key.files")), key("in", t("live.key.in")), key("out", t("live.key.out")), key("load", t("live.key.load")), key("hot", t("live.key.hot")));
    // The day as a line under the picture: pull it back and the picture shows that moment.
    const track = el("canvas", { "aria-hidden": "true" }), slide = el("input", { type: "range", min: 0, max: 288, step: 1, value: 288, "aria-label": t("line.label") });
    const run = el("button", { class: "live-play", "aria-label": t("line.play") }, icon("play")), dayBack = btn("small quiet", "back", "", () => otherDay(1)), dayOn = btn("small quiet", "back", "", () => otherDay(-1)), dayName = el("strong"), clock3 = el("strong", { class: "live-clock" }), nowBtn = btn("small", "history", t("line.now"), () => now(true));
    dayBack.setAttribute("aria-label", t("line.before")); dayOn.setAttribute("aria-label", t("line.after")); dayOn.classList.add("turn");
    const line = el("div", { class: "live-line" }, run, el("div", { class: "live-days" }, dayBack, dayName, dayOn), el("div", { class: "live-track" }, track, slide), clock3, nowBtn);
    const stage = el("div", { class: "live-stage" }, canvas, centre, legend, top, player, line);
    const side = el("aside", { class: "live-side" });
    const title = el("h1", { "aria-live": "polite" }), sub = el("p", { class: "muted" }), learn = el("p", { class: "muted small" });
    const today = el("div", { class: "live-today" });
    const head = el("div", { class: "live-head" }, title, sub, learn), keepHead = () => { if (!head.style.minHeight) head.style.minHeight = head.offsetHeight + "px"; }; // the picture must not jump
    const root = el("div", { class: "live move-" + move },
      head,
      el("div", { class: "live-main" }, stage, side));
    box.append(root);

    let W = 0, H = 0, time = 0, dpr = 1, below = 74;
    const ink = {}, space = makeSpace(cx, ink);
    let nodes = [], waves = [], hover = null, chosen = null, panel = "feed", past = null, show2 = null, alerts = [], waits = {}, dayData = null, total = 0, others = [], lastId = 0, feed = [], hushed = 0;
    let state = "ok", polls = 0, polledAt = 0, closed = false;
    // The camera: turned by hand, and a little by the mouse. inn: 0 at the table, 1 inside the program in the middle.
    let turned = 0, tilt = 0, lean = .7, look = { x: 0, y: 0 }, cam = { yaw: 0, pitch: .7 }, grab = null, moved = false, hero = null, inn = 0;
    // The shield can be entered too: your things stand around it, with those who touched them.
    const core = { id: "shield", x: 0, y: 0, h: 62 };
    // And the other way: the whole table becomes one computer among the devices of its network.
    let outside = false, out = 0, net2 = null, netRev = 0, netShown = "", netAsked = 0;
    let inShield = false, things2 = null, web2 = null, thingsDays = 1, thingsRev = 0;

    // --- The picture ---
    const colours = () => { const s = getComputedStyle(document.documentElement); for (const n of ["in", "out", "red", "yellow", "green", "line", "muted", "accent", "panel", "lamp", "under", "drop", "edge", "floor", "top", "rim"]) ink[n] = s.getPropertyValue("--" + n).trim(); };
    // Every program keeps its place while it is here: the first places are the nearest to the shield.
    const PLACES = [[300, 290], [118, 290], [240, 290], [62, 290], [5, 400], [175, 400], [45, 400], [135, 400], [215, 400], [325, 400], [90, 400]], MORE = [270, 400];
    // In a replay the one it is about stands in front, and where it sent is beside it.
    const AGAIN = [[62, 290], [118, 290], [175, 400], [215, 400], [240, 290], [325, 400], [300, 290], [5, 400]];
    // A large window has room for one more ring. The table grows for it only while somebody stands there.
    const OUTER = [[25, 530], [155, 530], [345, 530], [195, 530], [67, 530], [112, 530], [297, 530], [242, 530]];
    let grown = 0;
    const fit = (h, g) => Math.min(W / mix(1090, 1370, g), h / mix(725, 910, g));
    const wide = () => W > 0 && fit(H - 74, 1) >= .78, isOuter = n => !!n.place && n.place[1] > 450;
    const room = () => W && W < 620 ? 6 : wide() ? 18 : 10;
    const angleOf = n => (n.place || MORE)[0];
    const wave = (c, n, big) => { if (move !== "none") waves.push({ c, n, k: big || 0 }); };

    function size() {
      const r = stage.getBoundingClientRect();
      if (!r.width) return;
      dpr = Math.min(devicePixelRatio || 1, 2);
      W = r.width; H = r.height;
      canvas.width = Math.round(W * dpr); canvas.height = Math.round(H * dpr);
      draw(0, true);
      drawLine();
    }

    function put2(e, x, y, s, a, z) {
      const gone = a < .01;
      if (gone && e.gone) return;
      e.gone = gone;
      e.style.transform = `translate3d(${x.toFixed(2)}px,${y.toFixed(2)}px,0) scale(${s.toFixed(4)})`;
      e.style.opacity = a < .995 ? a.toFixed(3) : ""; e.style.visibility = gone ? "hidden" : ""; e.style.zIndex = Math.round(z);
    }

    // Your things beside the shield. Only what everyone has, and the folders you guard yourself.
    const things = { secrets: { icon: "key", name: t("live.secrets"), x: 124, y: -76 }, personal: { icon: "fileText", name: t("live.files"), x: 124, y: 98 }, guards: { icon: "folderLock", name: t("live.guards"), x: -124, y: -76, hide: true }, sites: { icon: "globe", name: t("sites.title"), x: -124, y: 98 } };
    for (const [id, x] of Object.entries(things)) {
      x.h = 26;
      x.el = el("div", { class: "live-thing" }, el("button", { class: "tile", "aria-label": x.name, onclick: () => { if (!moved) id === "guards" ? intoShield().then(() => { if (things2 && things2.guards.length === 1) reveal("guard0"); }) : id === "sites" ? show("sites") : openThing(id); } }, icon(x.icon)), el("span", { text: x.name }), (id === "sites" || id === "guards") && el("small"));
      stage.append(x.el);
    }
    const lockIcon = g => g.locked ? guardState(g).paused ? "lockOpen" : "lock" : guardState(g).paused ? "pause" : "folderLock";
    let lockTimer = 0;
    /// Locked, or open for a while: seen on the table, and again when the time is over.
    async function lookAtGuards() {
      try {
        const all = await call("guards"), g = things.guards, locked = all.filter(x => x.locked), open = locked.filter(x => guardState(x).paused);
        if (closed) return;
        g.hide = !all.length;
        g.el.querySelector("span").textContent = all.length === 1 ? folderName(all[0].path) : t("live.guards");
        const look = open.length ? "lockOpen" : locked.length && locked.length === all.length ? "lock" : "folderLock";
        if (look !== g.icon) { g.icon = look; g.el.querySelector("button").replaceChildren(icon(look)); }
        g.el.querySelector("small").textContent = open.length ? t("things.unlocked") : look === "lock" ? t("things.locked") : "";
        clearTimeout(lockTimer);
        const ends = open.map(guardState).filter(x => !x.forever).map(x => x.until - Date.now());
        if (ends.length) lockTimer = setTimeout(() => { if (closed) return; lookAtGuards(); if (inShield) { thingsShown = ""; loadThings(); } }, Math.min(...ends) + 11000); // the guard looks every 10 seconds
      } catch { }
    }
    setTimeout(lookAtGuards);

    // Yellow while one of your sites leaked and waits for you.
    async function lookAtSites() {
      try {
        const now = sitesNow((await call("sites")).sites), x = things.sites, words = now.wait ? now.text : "";
        x.warn = now.wait > 0;
        x.el.querySelector("small").textContent = words;
        x.el.querySelector("button").setAttribute("aria-label", x.name + (words ? ": " + words : ""));
      } catch { }
    }
    lookAtSites();

    // Two different programs may have the same file name; then the guard says how to tell them apart.
    const nameOf = p => p.label || p.name.replace(/\.exe$/i, "");
    function name(n) {
      const span = n.el.querySelector("span"), text = nameOf(n.p);
      if (span.textContent !== text) span.textContent = text;
      n.el.querySelector(".ai").hidden = !n.p.ai;
    }

    // The ring is the whole processor and what is filled is its part, with the number beside it. On the table around the
    // three busiest, however little that is: on a processor with many cores one program rarely takes more than a few
    // percent. Around the program you went into always.
    const BUSY = 3;
    function rings() {
      const load = n => past || show2 || n.ghost || n.id === "more" ? 0 : n.p.load || 0, busy = nodes.filter(n => load(n) >= (n.ring ? .3 : .5)).sort((a, b) => load(b) - load(a)).slice(0, BUSY);
      for (const n of nodes) {
        const ring = n.el.querySelector(".cpu"), part = n.el.querySelector(".cpu-n"), v = load(n);
        n.ring = busy.includes(n);
        ring.hidden = part.hidden = !(n.ring || chosen === n && v >= .1);
        // A sliver is always there to be seen; the exact part is the number.
        if (!ring.hidden) { ring.style.setProperty("--part", Math.max(2.5, Math.min(100, v)).toFixed(1) + "%"); part.textContent = (v < 9.5 ? v.toFixed(1) : Math.round(v)) + "%"; }
      }
    }

    const picture = (p, holder, tint) => {
      holder.replaceChildren(icon(p.id === "windows" ? "app" : p.id === "more" ? "list" : "terminal"));
      if (p.id !== "windows" && p.id !== "more") Home.icon(p.image).then(src => {
        if (!src) return;
        holder.replaceChildren(el("img", { src, alt: "", draggable: "false" }));
        if (tint) Home.tint(p.image, src).then(c => { if (c) tint.style.setProperty("--tint", c); });
      });
    };

    function add(p, ghost) {
      const taken = new Set(nodes.filter(n => !n.ghost === !ghost && !n.bye).map(n => n.place)), spots = p.id.startsWith("again ") ? AGAIN : wide() ? [...PLACES, ...OUTER] : PLACES, mine = p.keep && !taken.has(p.keep) ? p.keep : null, place = p.id === "more" ? MORE : mine || spots.find(x => !taken.has(x)) || spots[spots.length - 1];
      const n = { id: p.id, p, ghost, place, ...spot(...place), h: 30, s: 1, a: 0, sx: W / 2, sy: H / 2, in: 0, out: 0, files: 0, keys: 0, lit: { in: 0, out: 0, files: 0, keys: 0 } };
      const inside = el("div", { class: "in" });
      n.el = el("button", { class: "live-node" + (ghost ? " ghost" : ""), "aria-describedby": "live-tip" }, el("div", { class: "face" }, el("i", { class: "cpu", hidden: "" }), el("em", { class: "cpu-n", title: t("live.cpu"), hidden: "" }), inside, el("i", { class: "ai", title: t("story.ai"), hidden: "" }, icon("sparkle"))), el("span"), el("b", { class: "count", hidden: "" }));
      picture(p, inside, n.el);
      name(n);
      const e = n.el;
      e.addEventListener("pointerenter", () => { hover = n; showTip(n); });
      e.addEventListener("pointerleave", () => { if (hover === n) hover = null; hideTip(n); });
      e.addEventListener("focus", () => { hover = n; showTip(n); });
      e.addEventListener("blur", () => { if (hover === n) hover = null; hideTip(n); });
      e.addEventListener("keydown", ev => { if (ev.key === "Escape" && tipOf === n && !tip.hidden) { hideTip(n); ev.stopPropagation(); } });
      e.addEventListener("click", () => { if (moved) return; hideTip(n); if (n.id === "more") everyone(); else if (chosen === n) leaveLayer(); else choose(n); });
      nodes.push(n);
      stage.append(e);
      return n;
    }
    function remove(n) {
      nodes = nodes.filter(x => x !== n);
      n.el.remove();
      if (hover === n) hover = null;
      hideTip(n);
      if (hero === n) { hero = null; inn = 0; }
      if (chosen === n) { chosen = null; trail = []; whereAmI(); if (panel === "program") feedPanel(); }
    }

    // --- The card next to the program you point at ---
    // The panel on the right stays as it is: its buttons must not go away while the mouse is on its way to them.
    const tip = el("div", { class: "live-tip", id: "live-tip", role: "tooltip", hidden: "" });
    stage.append(tip);
    let tipOf = null, tipTimer = 0;
    function placeTip() {
      const w = tip.offsetWidth, h = tip.offsetHeight, side = 44 * tipOf.ss + 10;
      const x = tipOf.sx + side + w <= W - 8 ? tipOf.sx + side : tipOf.sx - side - w;
      tip.style.transform = `translate(${Math.round(Math.max(8, Math.min(W - w - 8, x)))}px,${Math.round(Math.max(8, Math.min(H - h - 8, tipOf.sy - h / 2)))}px)`;
    }
    function hideTip(n) {
      if (tipOf !== n) return;
      clearTimeout(tipTimer);
      tipOf = null; tip.hidden = true;
    }
    function showTip(n) {
      if (tipOf) hideTip(tipOf);
      if (past || show2 || chosen || place || inShield || outside || n.id === "more") return; // the panel shows that one already
      tipOf = n;
      tipTimer = setTimeout(async () => { // not for every program the mouse passes over
        const p = n.p, hit = n.wait, row = (name, value, cls) => value != null && [el("dt", { text: name }), el("dd", { class: cls, text: value })];
        const fill = (did, today) => {
          const some = k => !did ? "…" : did[k] ? t("live.files.n", { n: did[k] }) : t(did.uncounted ? "live.files.reader" : "live.files.none");
          tip.replaceChildren(...[
            hit && el("div", { class: "tag " + sevClass(hit) }, kindIcon(hit.kind), sevLabel(hit) + " · " + when(hit.ts)),
            el("strong", { text: p.label || p.name }), hit && el("p", { text: hit.title + (waitCount(hit) > 1 ? " " + t("live.wait.more", { n: waitCount(hit) - 1 }) : "") }),
            el("dl", { class: "live-facts" },
              row(t("live.gotToday"), today ? kb(today[0]) : "…"), row(t("live.sentToday"), today ? kb(today[1]) : "…"), p.load >= .1 && row(t("live.cpu"), p.load.toFixed(1) + "%"),
              row(t("live.files"), some("personal")), row(t("live.secrets"), did && did.secrets ? secretWords(did) : some("secrets"), did && did.secrets ? "bad" : null),
              did && did.entered.length > 0 && row(t("live.guards"), t("live.guards.in", { list: did.entered.join(", ") })),
              p.blocked != null && row(t("live.net"), t("live.net.off"))),
            el("p", { class: "muted small", text: t("live.tip") })].filter(Boolean));
          tip.hidden = false;
          placeTip();
        };
        fill();
        try {
          const [did, d] = await Promise.all([call("touched", { id: p.id }), call("traffic", { days: 1 })]);
          const mine = d.programs.filter(x => p.keys.includes(x.program));
          if (tipOf === n) fill(did, [mine.reduce((s, x) => s + (x.received || 0), 0), mine.reduce((s, x) => s + (x.sent || 0), 0)]);
        } catch (e) { if (Check.on) fail(e); else hideTip(n); }
      }, 130);
    }

    // --- Things at the edge of the table, and around the program you went into ---
    const labels = new Map(); // key -> a small sign standing somewhere in the space
    function sign(key, make) {
      let w = labels.get(key);
      if (!w) { w = { el: make() }; labels.set(key, w); stage.append(w.el); }
      w.seen = true;
      return w;
    }
    const tileOf = (ico, name, note, cls, go) => el("div", { class: "live-thing sat " + (cls || "") }, el(go ? "button" : "div", { class: "tile", "aria-label": go ? name : null, onclick: go ? () => { if (!moved) go(); } : null }, icon(ico)), el("span", { text: name }), note ? el("small", { text: note }) : null);
    // Your things on the left, who it talks to on the right, the internet at this moment at the back.
    function around(n) {
      const a = n.about || {}, did = a.did, items = [];
      const left = [{ id: "secrets", icon: "key", name: t("live.secrets"), n: did && did.secrets, note: did && did.secretNames && did.secrets ? secretWords(did, 1) : null, now: n.lit.keys, red: did && did.secrets > 0, go: () => openThing("secrets") }, { id: "personal", icon: "fileText", name: t("live.files"), n: did && did.personal, now: n.lit.files, go: () => openThing("personal") }];
      if (n.p.ai) left.push({ id: "ai", icon: "sparkle", name: n.p.ai.replace(/\.exe$/i, ""), n: 1, note: t("one.started"), now: 0, go: () => openAi() });
      if (n.p.id === "windows") left.push({ id: "under", icon: "app", name: t("one.win.title"), n: 1, note: t("one.win.short"), now: 0, go: () => openWindows() });
      for (const g of (did ? did.entered : []).slice(0, 2)) left.push({ id: "g" + g, icon: "folderLock", name: g.split("\\").filter(Boolean).pop() || g, n: 1, note: t("live.entered"), now: 0, red: true, go: () => intoShield() });
      for (const k of ["changed", "deleted"]) if (a[k]) left.push({ id: k, icon: k === "deleted" ? "fileX" : "fileText", name: t("line." + k), n: a[k], now: 1, note: String(a[k]), red: k === "deleted", go: () => openThing("personal") });
      left.forEach((x, i) => items.push({ ...x, a: 180 + (i - (left.length - 1) / 2) * 34, note: x.note || (!did ? "" : x.n ? t("live.files.n", { n: x.n }) : t(did.uncounted ? "live.files.reader" : "live.files.none")), colour: x.red ? "red" : "accent" }));
      const owners = (a.talks ? a.talks.owners : []).slice(0, 4), most = Math.max(1, ...owners.map(o => o.sent + o.received));
      owners.forEach((o, i) => items.push({ id: "o" + i, icon: "globe", name: o.owner || t("talks.unknown"), n: .4 + .6 * Math.sqrt((o.sent + o.received) / most), now: 0, a: (i - (owners.length - 1) / 2) * 34, colour: "in", go: () => openCompany(o.owner, o.country), note: "↓ " + kb(o.received) + "  ↑ " + kb(o.sent) }));
      const cut = n.p.blocked != null, moving = !cut && (n.speedIn || n.speedOut);
      items.push({ id: "net", icon: cut ? "ban" : "network", name: t("live.net"), n: 1, a: 270, colour: "muted", net: !cut, go: () => openInternet(), note: n.ghost ? "↓ " + kb(n.p.received) + "  ↑ " + kb(n.p.sent) : cut ? t("live.net.off") : moving ? t("live.rate", { a: kb(n.speedIn), b: kb(n.speedOut) }) : t("live.rate.none") });
      return items;
    }

    // Around the shield: each of your things, with the programs that touched it.
    function aroundShield() {
      const d = things2;
      if (!d) return [];
      const items = [{ id: "secrets", icon: "key", name: t("live.secrets"), who: d.secrets, now: nodes.some(n => n.lit.keys > .3), kinds: ["secret"] }, { id: "personal", icon: "fileText", name: t("live.files"), who: d.personal, now: nodes.some(n => n.lit.files > .3), kinds: ["leak", "sweep", "mass-change"] },
        ...d.guards.slice(0, 4).map((g, i) => ({ id: "guard" + i, icon: g.lock ? lockIcon(g.lock) : g.paused ? "pause" : "folderLock", name: folderName(g.path), who: g.who, paused: g.paused, note: g.lock && g.lock.locked ? t(guardState(g.lock).paused ? "things.unlocked" : "things.locked") : "", go: () => show("settings", { tab: "guards", folder: g.path }) }))];
      if (!d.guards.length) items.push({ id: "guardNone", icon: "folderLock", name: t("live.guards"), who: [], none: t("live.guards.no"), go: () => show("settings", { tab: "guards" }) });
      const places = items.map((x, i) => ({ ...x, a: [200, 340, 90, 270, 35, 235][i] }));
      if (web2) places.push({ id: "sites", icon: "globe", name: t("sites.title"), who: [], a: 145, note: web2.text, warn: web2.wait > 0, go: () => show("sites") });
      return places.map(x => ({ ...x, red: x.who.some(v => v.new) || (x.kinds || []).some(k => d.signals.some(s => s.kind === k && s.severity === 2 && !s.acked)) }));
    }
    const folderName = path => path.split("\\").filter(Boolean).pop() || path;
    const visitor = v => (v.label || v.name).replace(/\.exe$/i, "");
    const onTable = v => everybody.find(p => p.id === v.id || p.keys.includes(v.id));
    function shieldTile(x) {
      const note = x.note || x.none || (x.paused ? t("things.paused") : x.who.length ? t(x.who.length === 1 ? "things.who1" : "things.whoN", { n: x.who.length }) : t("things.nobody"));
      const minis = x.who.slice(0, 4).map(v => {
        const holder = el("i"), p = onTable(v);
        picture({ id: v.id, image: v.image }, holder);
        return p ? el("button", { class: v.new ? "bad" : null, title: visitor(v), "aria-label": t("live.show", { name: v.label || v.name }), onclick: () => { if (!moved) goTo(p); } }, holder) : el("span", { class: "mini" + (v.new ? " bad" : ""), title: visitor(v) + " · " + t("things.ended") }, holder);
      });
      return el("div", { "data-sat": x.id, class: "live-thing sat " + (x.red ? "danger" : x.warn ? "warn" : x.who.length || x.go ? "" : "never") }, el("button", { class: "tile", "aria-label": x.name + ": " + note, onclick: () => { if (moved) return; if (x.go) x.go(); else if (things[x.id]) openThing(x.id); else reveal(x.id); } }, icon(x.icon)),
        el("span", { text: x.name }), el("small", { text: note }), minis.length ? el("div", { class: "live-minis" }, minis, x.who.length > 4 && el("small", { text: "+" + (x.who.length - 4) })) : null);
    }

    // --- The network around this computer ---
    const ICONS = { phone: "phone", tablet: "phone", tv: "tv", computer: "pc", printer: "printer" };
    function aroundNetwork() {
      const d = net2;
      if (!d) return [];
      const most = W < 700 ? 5 : 7, [gate, ...others] = d.routers;
      const items = [...others.map(r => ({ id: "r" + r.mac, icon: "router", name: t("devices.router"), note: r.net })),
        ...d.usb.filter(x => x.here).map((x, i) => ({ id: "usb" + i, icon: x.kind === "phone" ? "phone" : "usb", name: x.name, note: "USB", usb: true })),
        ...netDevices(d).map(x => ({ id: x.mac, icon: ICONS[x.kind] || "network", name: deviceName(x), note: x.new ? t("net.new") : x.online ? (x.kind ? t("devices.kind." + x.kind) : t("devices.online")) : t("net.away"), off: !x.online, red: x.new }))];
      const shown = items.length > most ? [...items.slice(0, most - 1), { id: "rest", icon: "list", name: t("net.more", { n: items.length - most + 1 }), note: "", to: items[most - 1].id }] : items;
      const list = shown.map((x, i) => ({ ...x, a: (337 + (i + .5) * 250 / shown.length) % 360 }));
      if (gate) list.unshift({ id: "r" + gate.mac, icon: "router", name: t("devices.router"), note: [gate.maker, gate.model].filter(Boolean).join(" · "), gate: true, a: 270 });
      return list;
    }
    // The new ones first, then those here now, then the ones seen last.
    const netDevices = d => [...d.devices].sort((a, b) => !!b.new - !!a.new || b.online - a.online || String(b.last || "").localeCompare(String(a.last || "")) || a.mac.localeCompare(b.mac));
    const netTile = x => el("div", { class: "live-thing sat " + (x.red ? "warn" : x.off ? "never" : "") + (x.cls || "") }, el("button", { class: "tile", "aria-label": x.name + (x.note ? ": " + x.note : ""), onclick: () => { if (moved) return; if (x.go) x.go(); else showDevice(x.to || x.id); } }, icon(x.icon)), el("span", { text: x.name }), x.note ? el("small", { text: x.note }) : null);
    function showDevice(id) {
      const part = side.querySelector(`[data-thing="${CSS.escape(id)}"]`);
      if (!part) return;
      part.scrollIntoView({ block: "nearest", behavior: move === "none" ? "auto" : "smooth" });
      for (const x of side.querySelectorAll(".picked")) x.classList.remove("picked");
      part.classList.add("picked");
    }

    function settle(dt) { // first back out, then in; a new wish turns it round at any moment
      const want = show2 || outside ? null : place || (inShield ? core : chosen), by = move === "none" ? 1 : dt / .42;
      // From one thing straight into the next: it slides into the middle, the table is not passed through.
      if (inn > .6 && hero && want && hero !== want && out === 0) { hopOld = hero; hero = want; hop = 1; inn = 1; from = from || { x: W + 60, y: H * .42 }; }
      hop = Math.max(0, hop - by);
      if (!hop) { hopOld = null; if (inn === 0 || inn === 1) from = inn === 1 && hero === want ? null : from; }
      if (inn === 0) hero = want;
      inn = hero && hero === want && out === 0 ? Math.min(1, inn + by) : Math.max(0, inn - by);
      if (inn === 0) hero = want;
      out = outside && inn === 0 ? Math.min(1, out + by) : Math.max(0, out - by);
    }

    const CLEAR = "transparent";
    function draw(dt, now) {
      // The window went to a screen with another scale: the canvas has to follow, or it slips away from the programs.
      if (Math.min(devicePixelRatio || 1, 2) !== dpr) return size();
      time += dt;
      if (move !== "none") space.clock += dt * (move === "less" ? .4 : 1);
      space.still = move === "none";
      const still = now || move === "none", soft = still ? 1 : 1 - Math.exp(-dt * 5.5), turn = still ? 1 : 1 - Math.exp(-dt * (grab ? 16 : 4)), lively = move === "full" ? 1 : 0;
      if (now) { if (inn > 0 && inn < 1) inn = Math.round(inn); if (out > 0 && out < 1) out = Math.round(out); hop = 0; } else settle(dt);
      const cast = past || show2;
      grown = mix(grown, nodes.some(n => isOuter(n) && !n.bye && !n.ghost === !cast) ? 1 : 0, soft);
      // The camera looks more from above in a tall window and more from the side in a wide one, so the table fills both.
      lean = Math.asin(clamp((H / fit(H, grown) - 250) / mix(800, 1090, grown), .5, .74));
      cam.yaw = mix(cam.yaw, turned + lively * (Math.sin(space.clock * .13) * 4 + look.x * 5), turn);
      cam.pitch = mix(cam.pitch, clamp(lean + tilt + lively * look.y * .05, .36, 1.2), turn);
      space.aim(cam.yaw, cam.pitch);
      const E = ease(inn), F = ease(out), free = H - (below = mix(below, outside || place && !place.history && !place.far ? 0 : show2 ? 58 : 74, soft)), base = fit(free, grown), small = clamp(base, .5, 1.35), O = { x: W / 2, y: free * mix(.455, .415, grown) }, zero = space.project({ x: 0, y: 0 }, 0);
      cx.setTransform(dpr, 0, 0, dpr, 0, 0); cx.globalAlpha = 1; cx.clearRect(0, 0, W, H);
      for (const w of labels.values()) w.seen = false;
      const focus = cast ? null : hover && hover !== hero ? hover : null;

      // The table. Going in, it grows past us around the chosen one.
      const sink = inn > 0 && hero && hero.under ? E : 0, f = inn > 0 && hero && !hero.under ? space.project(hero, hero.h) : zero, zoom = Math.exp(Math.log(2.7) * (E - sink) + Math.log(.16) * F), K = ease(hop), mid2 = { x: W / 2, y: H * .4 }, shift = K > 0 && from ? { x: (from.x - mid2.x) * K, y: (from.y - mid2.y) * K } : { x: 0, y: 0 }, grow = 1 - .62 * K;
      const o = { x: mix(O.x + (f.x - zero.x) * base, O.x, E), y: mix(O.y + (f.y - zero.y) * base, H * .4, E) - sink * H * 1.05 }, away = (1 - stepIn(.1, .75, E)) * (1 - stepIn(.35, .85, F)), quiet = (1 - stepIn(0, .45, E)) * (1 - stepIn(0, .4, F));
      space.put(o, f, base * zoom); space.veil = away;
      const bad = show2 ? show2.told && show2.s.severity === 2 : past ? root.classList.contains("is-red") : state === "red";
      if (away > .01) { space.table(mix(455, 585, grown), 205, grown > .5 ? [290, 400, 530] : [290, 400], bad ? `color-mix(in srgb, ${ink.red} 22%, transparent)` : ink.lamp); space.shadow({ x: 0, y: 0 }, 74, 1); }

      const own = clamp(small, .55, 1.35), edgeOf = (n, side) => ({ ...spot(angleOf(n) + side, mix(505, 640, grown)), h: 30 });
      for (const n of nodes) {
        const mine = hero === n && inn > 0, here = !n.bye && (cast ? n.ghost : !n.ghost), q = space.at(n);
        const a = !here ? 0 : focus && focus !== n && !n.level ? .4 : 1;
        n.a = still ? a : mix(n.a, a, soft);
        const want = own * q.k * (.6 + .4 * n.a) * (n.level ? 1.06 : 1);
        n.s = still || !n.s0 ? want : mix(n.s, want, 1 - Math.exp(-dt * 12)); n.s0 = 1;
        space.shadow(n, 46, n.a);
        n.sx = q.x; n.sy = q.y; n.ss = mine ? mix(n.s, own * 1.75, E) : n.s * zoom;
        if (n === hopOld && hop > 0 && from) put2(n.el, mid2.x - (from.x - mid2.x) * (1 - K) * .8, mid2.y - (from.y - mid2.y) * (1 - K) * .5, own * 1.75 * (.4 + .6 * K), K, 540);
        else put2(n.el, q.x + (mine ? shift.x : 0), q.y + (mine ? shift.y : 0), n.ss * (mine ? grow : 1), mine ? mix(n.a, 1, E) : n.a * away, mine ? 560 : 500 + q.z * .5);
        const far = (Math.round(clamp((60 - (mine ? 999 * E : q.z)) / 460, 0, 1) * 10) / 10).toFixed(1);
        if (n.far !== far) { n.far = far; n.el.style.setProperty("--far", far); }
        n.el.classList.toggle("on", chosen === n); n.el.classList.toggle("hero", mine && inn === 1);
        const off = !here || inn > .5 && !mine || out > .5; if (n.el.disabled !== off) n.el.disabled = off;
        for (const k of ["in", "out", "files", "keys"]) n.lit[k] = still ? Math.min(1, n[k]) : mix(n.lit[k], Math.min(1, n[k]), soft);
      }

      for (const n of nodes) if (n.bye && n.a < .02) remove(n);

      space.veil = quiet;
      waves = waves.filter(w => (w.k += dt * .7) < 1);
      for (const w of waves) space.wave(w.n || { x: 0, y: 0 }, w.k, w.c, !!w.n);
      const touch = {};
      if (quiet > .01) {
        if (show2) stepLines(space, edgeOf, touch);
        else for (const n of nodes) {
          if (n.a < .02 || n.id === "more") continue;
          const hot = n.level === "red", sure = focus === n || hot ? 1 : focus ? .25 : .75, cut = n.p.blocked != null, dot = r => r * small;
          if (cut) {
            const l = space.arc(n, edgeOf(n, 0), 45), m = space.along(l, .55), z = 6 * small;
            space.thread(l, ink.muted, .3 * n.a, 1.3, [4, 6]);
            cx.globalAlpha = n.a * quiet; cx.strokeStyle = ink.red; cx.lineWidth = 2.5; cx.beginPath(); cx.moveTo(m.x - z, m.y - z); cx.lineTo(m.x + z, m.y + z); cx.moveTo(m.x + z, m.y - z); cx.lineTo(m.x - z, m.y + z); cx.stroke();
          } else if (n.p.sent + n.p.received > 0 || n.ghost && n.in + n.out > 0) {
            const got = space.arc(n, edgeOf(n, -3), 45), sent = space.arc(n, edgeOf(n, 3), 45), c = hot ? ink.red : ink.out;
            space.thread(got, ink.in, (.1 + .3 * n.lit.in) * sure * n.a, 1.6); space.thread(sent, c, (.1 + .35 * n.lit.out) * sure * n.a, hot ? 2.6 : 1.6);
            space.beads(got, ink.in, n.lit.in * sure * n.a, dot(3), 1 + Math.min(3, Math.round(n.in)), .2, true); space.beads(sent, c, n.lit.out * sure * n.a, dot(hot ? 3.8 : 3), 1 + Math.min(4, Math.round(n.out)), hot ? .36 : .2);
          }
          for (const [k, id, had] of [["files", "personal", n.p.personal], ["keys", "secrets", n.p.secrets]]) {
            if (!had && n.lit[k] < .01) continue;
            const l = space.arc(things[id], n, 70), c = hot || k === "keys" ? ink.red : ink.accent;
            space.thread(l, c, (.12 + .35 * n.lit[k]) * sure * n.a, 1.7); space.beads(l, c, n.lit[k] * sure * n.a, dot(3), 2, .22);
            if (n.lit[k] > .3 && n.a > .5) touch[id] = k === "keys" || hot ? "danger" : touch[id] || "touched";
          }
        }
      }

      space.veil = away;
      for (const [id, x] of Object.entries({ ...things, ...(show2 ? show2.extras : {}) })) {
        const q = space.at(x), a = x.hide || show2 && (id === "guards" || id === "sites") ? 0 : 1;
        if (a) space.shadow(x, 38, .8);
        put2(x.el, q.x, q.y, own * q.k * zoom, a * away, 500 + q.z * .5);
        const cls = "live-thing " + (touch[id] || (x.warn ? "warn" : "")); if (x.el.className !== cls) x.el.className = cls;
      }
      const c = space.at({ x: 0, y: 0 }, 62 + lively * Math.sin(space.clock * .9) * 3), mid = hero === core;
      put2(centre, c.x + (mid ? shift.x : 0), c.y + (mid ? shift.y : 0), mid ? grow * mix(own * c.k * 1.06, own * 1.6, E) : own * c.k * 1.06 * zoom, mid ? 1 : away, mid && inn > 0 ? 560 : 500);
      const shut = inn > .5 && !mid || out > .5; if (centre.disabled !== shut) centre.disabled = shut;
      face.style.transform = `perspective(420px) rotateX(${((cam.pitch - .7) * -14).toFixed(2)}deg) rotateY(${(-space.side * 26).toFixed(2)}deg)`;

      // Inside a program: what belongs to it unfolds around it.
      if (inn > 0 && hero) {
        const v = space.veil = stepIn(.3, 1, E) * (1 - .85 * K), hub = { x: 0, y: 0, h: 60 }, tight = W < 700;
        if (hero.under) { o.x = W / 2; o.y = mix(H * 1.35, H * .4, E); }
        o.x += shift.x; o.y += shift.y;
        space.put(o, space.project({ x: 0, y: 0 }, 74), base * mix(hero.under ? .95 : .35, .95, E) * grow);
        space.table(440, 150, [330], hero.level === "red" ? `color-mix(in srgb, ${ink.red} 22%, transparent)` : ink.lamp); space.shadow({ x: 0, y: 0 }, 84, 1);
        if (hero.items) {
          const h = space.at(hub), hb = sign("hub " + hero.id + hero.rev, () => doorTile({ icon: hero.icon, name: hero.name, red: hero.items.some(x => x.red), n: 1 }, "hub"));
          put2(hb.el, h.x, h.y, own * h.k * 1.3 * mix(.6, 1, E) * grow, stepIn(.2, .8, E), 620);
          for (const x of hero.items) {
            const p = { ...spot(x.a, 330), h: x.h }, q = space.at(p), l = space.arc(hub, p, 46), w = sign("place " + hero.id + hero.rev + " " + x.id, () => doorTile(x));
            space.shadow(p, 50, .85, 150);
            space.thread(l, ink[x.colour || "muted"], x.n === 0 ? .2 : .42, x.red ? 2.4 : 1.7, x.in || x.out ? null : [2, 7]);
            if (x.in) space.beads(l, ink.in, .8, 3.4, x.in, .22); if (x.out) space.beads(l, ink.out, .8, 3.4, x.out, .2, !hero.id.startsWith("tool"));
            put2(w.el, q.x, q.y, own * q.k * mix(.45, tight ? .85 : 1, E) * grow, v, 600 + q.z * .5);
          }
        }
        else if (hero === core) for (const x of aroundShield()) {
          const p = { ...spot(x.a, 330), h: x.a === 270 ? 105 : 30 }, q = space.at(p), l = space.arc(hub, p, 46), w = sign("mine " + x.id + " " + thingsRev, () => shieldTile(x));
          space.shadow(p, 50, .85, 150);
          space.thread(l, x.red ? ink.red : ink.accent, x.who.length ? .5 : .2, x.who.length ? 2.2 : 1.3, x.who.length ? null : [2, 7]);
          w.el.classList.toggle("touched", x.now);
          put2(w.el, q.x, q.y, own * q.k * mix(.45, tight ? .85 : 1, E), v, 600 + q.z * .5);
        }
        else for (const x of around(hero)) {
          const p = { ...spot(x.a, 330), h: x.net ? 105 : 30 }, q = space.at(p), l = space.arc(hub, p, 46);
          const w = sign("sat " + hero.id + " " + x.id + " " + x.name, () => tileOf(x.icon, x.name, " ", !x.n ? "never" : x.red ? "danger" : "", x.go)), small2 = w.el.querySelector("small");
          if (small2.textContent !== x.note) small2.textContent = x.note;
          w.el.classList.toggle("never", !x.n); w.el.classList.toggle("danger", !!x.red);
          space.shadow(p, 50, .85, 150);
          if (x.n) space.thread(l, ink[x.colour], .2 + .35 * Math.min(1, x.n), 1.2 + 1.4 * Math.min(1, x.n), x.id[0] === "o" || x.net ? null : [2, 7]);
          if (x.now > .02) space.beads(l, ink[x.colour], x.now, 3.6, 4, .3, true);
          if (x.net) { space.beads(l, ink.in, hero.lit.in, 3.4, 1 + Math.min(3, Math.round(hero.in)), .26, true); space.beads(l, ink.out, hero.lit.out, 3.4, 1 + Math.min(3, Math.round(hero.out)), .2); }
          put2(w.el, q.x, q.y, own * q.k * mix(.45, tight ? .85 : 1, E), v, 500 + q.z * .5);
        }
      }
      // Out in the network: this computer in the middle, the router behind it, the other devices around.
      if (out > 0) {
        const v = space.veil = stepIn(.35, 1, F), tight = W < 700;
        space.put(o, space.project({ x: 0, y: 0 }, 60), base * mix(1.9, .95, F));
        space.table(440, 130, [330], state === "red" ? `color-mix(in srgb, ${ink.red} 22%, transparent)` : ink.lamp);
        const hub = { x: 0, y: 0, h: 44 }, h = space.at(hub), pc = sign("pc " + state, () => netTile({ icon: "pc", name: t("live.here"), note: "", go: () => choose(null), cls: "pc" }));
        space.shadow(hub, 62, 1);
        put2(pc.el, h.x, h.y, own * h.k * 1.35, v, 620);
        const all = aroundNetwork(), gate = all.find(x => x.gate), at = x => ({ ...spot(x.a, 330), h: x.gate ? 85 : 30 });
        const flow = k => Math.min(1, Math.max(0, ...nodes.filter(n => !n.ghost).map(n => n.lit[k])));
        for (const x of all) {
          const p = at(x), q = space.at(p), w = sign("dev " + x.id + " " + netRev, () => netTile(x));
          space.shadow(p, 50, x.off ? .4 : .85, 150);
          // Everything at home goes through the router; what plugs into this computer hangs on it.
          const l = space.arc(x.gate || x.usb || !gate ? hub : at(gate), p, 46);
          space.thread(l, x.red ? ink.yellow : x.gate ? ink.accent : ink.muted, x.off ? .16 : x.gate ? .6 : .38, x.gate ? 2.4 : 1.5, x.off ? [2, 7] : null);
          if (x.gate) { space.beads(l, ink.in, flow("in"), 3.4, 3, .24, true); space.beads(l, ink.out, flow("out"), 3.4, 3, .2); }
          put2(w.el, q.x, q.y, own * q.k * (tight ? .85 : 1), v * (x.off ? .6 : 1), 600 + q.z * .5);
        }
      }
      for (const [k, w] of labels) if (!w.seen) { w.el.remove(); labels.delete(k); }
      cx.globalAlpha = 1;
      const straight = Math.abs(turned - Math.round(turned / 360) * 360) < 1 && Math.abs(tilt) < .02; if (reset.hidden !== straight) reset.hidden = straight;
      if (tipOf && !tip.hidden) placeTip();
    }

    let last = 0, seen = true, lively = 0;
    function frame(ms) {
      if (closed) return;
      if (!root.isConnected) return close();
      requestAnimationFrame(frame);
      // Smooth while you touch it or something is played; a calmer pace the rest of the time costs the computer half as much.
      const touched = ms - lively < 2500 || past && past.playing || show2 && show2.playing;
      const rest = move === "none" ? 250 : move === "less" ? 45 : !document.hasFocus() ? 40 : touched ? 12 : 30;
      if (document.hidden || !Home.shown || !seen || ms - last < rest) return;
      const gone = (ms - last) / 1000, dt = Math.min(.1, gone); // after a real break it just goes on
      last = ms;
      if (past && past.playing) playOn(gone);
      if (show2 && show2.playing) { show2.at = Math.min(show2.length, show2.at + Math.min(.4, gone)); if (show2.at >= show2.length) show2.playing = false; tellStep(); }
      if (W) draw(dt);
    }

    // Where you are, said in words above the picture.
    function whereAmI() {
      const deep = !!(chosen || past || show2 || inShield || outside || place);
      ai2.hidden = net3.hidden = win2.hidden = cpu2.hidden = deep; line.classList.toggle("far", !!(place && place.far)); for (const b of scale.children) b.classList.toggle("on", b.dataset.k === (place && place.far || "day"));
      back.hidden = !deep; line.hidden = !!(show2 || outside || place && !place.history && !place.far); list.hidden = deep; away2.hidden = deep; legend.hidden = !!(show2 || outside || place); player.hidden = !show2;
      where.replaceChildren(...(outside ? [el("strong", { text: t("net.title") })] : crumbs()));
      if (deep) { hover = null; if (tipOf) hideTip(tipOf); }
    }
    function leaveLayer() {
      if (show2) return endShow();
      from = { x: -60, y: H * .42 };
      if (trail.length > 1) { trail.pop(); return trail[trail.length - 1].go(); }
      if (past && !trail.length) now(); else choose(null);
    }

    // --- A signal, shown again step by step ---
    // Only what the guard wrote down when it raised the signal: who did what, when, and where to.
    const LASTS = 1.1; // seconds a step stays lit
    async function playAgain(id) {
      let r, s;
      try { [r, s] = await Promise.all([call("replay", { id }), call("signal", { id })]); } catch (e) { return fail(e); }
      if (closed || !r || !s || !r.steps.length) { if (!closed) toast(t("replay.none"), true); return; }
      leave(); dropShow();
      chosen = null; panel = "replay";
      const short = p => { const parts = (p || "").split("\\").filter(Boolean); return parts[parts.length - 1] || p || ""; };
      const who = r.chain.length ? r.chain[r.chain.length - 1].name : s.process || r.steps[0].who, cast = new Map();
      const actor = (name, image) => {
        if (!name) name = who;
        if (cast.has(name)) return cast.get(name);
        if (cast.size > 6) return cast.get(who);
        const n = add({ id: "again " + name, name, image: image || (r.chain.find(c => c.name === name) || {}).image || "", keys: [], sent: 0, received: 0, personal: 0, secrets: 0, blocked: null }, true);
        cast.set(name, n);
        return n;
      };
      actor(who);
      for (const x of r.steps) if (x.do !== "link") actor(x.who);
      const chain = r.chain.map(c => actor(c.name, c.image));
      // Places that are touched: your tiles, and up to three folders by name.
      const extras = {}, spots2 = [{ x: -128, y: -54 }, { x: -128, y: 74 }, { x: 0, y: 150 }];
      const extra = (key, ico, name, at) => {
        if (extras[key]) return key;
        const free = at || spots2[Object.keys(extras).filter(k => k[0] !== "~").length];
        if (!free) return Object.keys(extras)[0];
        const node = el("div", { class: "live-thing" }, el("div", { class: "tile" }, icon(ico)), el("span", { text: name }), el("small"));
        stage.append(node);
        extras[key] = { ...free, h: 26, el: node, note: node.querySelector("small") };
        return key;
      };
      const sites = [], from = Date.parse(r.steps[0].at);
      let clock2 = .6, before = from;
      const steps = r.steps.map(x => {
        const when = Date.parse(x.at), gap = Math.max(0, when - before) / 1000;
        clock2 += before === from && when === from ? 0 : clamp(.35 + .3 * Math.log2(1 + gap), .4, 1.7); before = when;
        const y = { ...x, when, t: clock2, node: x.do === "link" ? null : actor(x.who) };
        if (x.do === "send") { const name = (x.what || t("live.net")).split(" (")[0]; if (!sites.includes(name) && sites.length < 4) sites.push(name); y.site = Math.max(0, sites.includes(name) ? sites.indexOf(name) : 3); }
        else if (x.do === "open") y.thing = x.secret ? "secrets" : "personal";
        else if (x.do === "link") { y.thing = extra(x.what || "", "folderLock", short(x.what)); y.copy = extra("~" + x.file, "swap", t("replay.linkName"), { x: -285, y: 20 }); }
        else y.thing = extra(x.what || "", x.do === "guard" ? "folderLock" : "fileText", short(x.what));
        return y;
      });
      // Too many moments go by faster, so that nobody waits long.
      const pace2 = Math.min(1, 16 / clock2); for (const y of steps) y.t *= pace2;
      const end = steps[steps.length - 1].t + 1.3;
      steps.push({ do: "told", when: Date.parse(r.told), t: end });
      show2 = { s, r, steps, chain, cast, extras, sites, at: 0, length: end + 1.6, playing: true, told: false, index: -1, main: cast.get(who) };
      keepHead();
      root.classList.add("again"); root.classList.remove("is-red", "is-yellow");
      title.textContent = s.title; sub.textContent = t("replay.sub"); learn.hidden = true;
      const words = steps.map(sayStep), times = steps.map(x => new Date(x.when).toTimeString().slice(0, 8));
      put(el("div", { class: "tag " + sevClass(s) }, kindIcon(s.kind), sevLabel(s) + " · " + when(s.ts)), el("h2", { text: t("replay.steps") }),
        show2.list = el("ol", { class: "live-steps" }, steps.map((x, i) => el("li", null, el("button", { onclick: () => jump(x.t + .15) }, el("time", { text: times[i] }), el("span", { text: words[i] }))))),
        el("div", { class: "live-acts" }, btn("", "info", t("live.details"), () => openSignal(s.id)), btn("primary", "back", t("live.toTable"), endShow)));
      const go = el("button", { class: "live-play", onclick: () => { if (!show2) return; if (show2.at >= show2.length) { show2.at = 0; show2.index = -1; } show2.playing = !show2.playing; tellStep(); } });
      const slide = el("input", { type: "range", min: 0, max: 1000, value: 0, "aria-label": t("replay.time"), oninput: () => jump(slide.value / 1000 * show2.length) });
      player.replaceChildren(go, el("span", { class: "live-clock" }), slide);
      Object.assign(show2, { go, slide, clock: player.querySelector(".live-clock"), times, words });
      for (const n of nodes) n.level = n.ghost ? null : n.level;
      whereAmI(); tellStep(true);
      stage.scrollIntoView({ block: "nearest" });
    }
    function jump(to) { if (!show2) return; show2.playing = false; show2.at = clamp(to, 0, show2.length); show2.index = -1; tellStep(); if (W) draw(0, true); }
    // The panel, the clock and the button follow the moment.
    function tellStep(first) {
      const s = show2, i = s.steps.findLastIndex(x => x.t <= s.at + .001), told = i === s.steps.length - 1, x = s.steps[Math.max(0, i)];
      if (document.activeElement !== s.slide || s.playing) s.slide.value = Math.round(s.at / s.length * 1000);
      const icon2 = s.playing ? "pause2" : "play"; if (s.go.dataset.icon !== icon2) { s.go.dataset.icon = icon2; s.go.replaceChildren(icon(icon2)); s.go.setAttribute("aria-label", t(s.playing ? "replay.pause" : "replay.play")); }
      if (i === s.index && !first) return;
      const forward = i > s.index; s.index = i;
      s.clock.textContent = s.times[Math.max(0, i)]; s.slide.setAttribute("aria-valuetext", s.times[Math.max(0, i)] + " " + s.words[Math.max(0, i)]);
      [...s.list.children].forEach((li, k) => { li.className = k === i ? "on" : k < i ? "done" : ""; if (k === i) { const a = li.getBoundingClientRect(), b = side.getBoundingClientRect(); if (a.top < b.top || a.bottom > b.bottom) side.scrollTop += a.top - b.top - b.height / 2; } });
      for (const [key, e] of Object.entries(s.extras)) {
        const n = s.steps.slice(0, i + 1).filter(y => y.thing === key && (y.do === "delete" || y.do === "change")).reduce((k, y) => k + (y.n || 1), 0), gone = x.do !== "change" && s.steps.some(y => y.thing === key && y.do === "delete");
        e.note.textContent = n ? t(gone ? "replay.gone" : "replay.changed", { n }) : "";
      }
      if (told !== s.told) {
        s.told = told;
        const c = s.s.severity === 2 ? "red" : "yellow";
        root.classList.toggle("is-" + c, told); s.main.level = told ? c : null; s.main.el.classList.toggle(c, told);
        if (told && forward) wave(ink[c], s.main);
      }
    }
    // What happens at this moment of the replay, and faintly what has happened already.
    function stepLines(space, edgeOf, touch) {
      const s = show2, ties = new Map();
      s.steps.forEach(x => {
        if (x.do === "told" || x.t > s.at) return;
        const key = (x.node ? x.node.id : "") + x.do + (x.thing ?? "") + (x.site ?? ""), on = x.do === "link" ? 1 : 1 - clamp((s.at - x.t - LASTS) / .5, 0, 1), had = ties.get(key);
        if (!had || had.on < on) ties.set(key, { x, on });
      });
      const thing = id => things[id] || s.extras[id];
      const link = s.steps.find(x => x.copy && x.t <= s.at), linked = link && s.extras[link.copy];
      for (let i = 1; i < s.chain.length; i++) if (s.chain[i] !== s.chain[i - 1]) space.thread(space.arc(s.chain[i - 1], s.chain[i], 30), ink.muted, .55, 1.6, [1, 7]);
      for (const { x, on } of ties.values()) {
        const a = .16 + .6 * on;
        if (x.do === "send") { const l = space.arc(x.node, siteAt(x.site), 45); space.thread(l, s.told ? ink.red : ink.out, a, 1.8 + on); space.beads(l, s.told ? ink.red : ink.out, on, 3.8, 6, .42); }
        else if (x.do === "link") { const l = space.arc(thing(x.thing), thing(x.copy), 60); space.thread(l, ink.yellow, .8, 2.2, [2, 8]); touch[x.copy] = "warn"; }
        else if (x.do === "delete" && linked && link.thing === x.thing) { const l1 = space.arc(thing(x.thing), linked, 60), l2 = space.arc(linked, x.node, 20); space.beads(l1, ink.red, on, 3.6, 6, .5); space.thread(l2, ink.red, a, 2.2); space.beads(l2, ink.red, on, 3.6, 4, .5); }
        else { const back2 = x.do === "change", c = x.do === "delete" || x.do === "guard" || x.secret ? ink.red : ink.accent, l = space.arc(thing(x.thing), x.node, 70); space.thread(l, c, a, 1.8 + on); space.beads(l, c, on, 3.4, 4, .4, back2); }
        if (x.thing && on > .3) touch[x.thing] = x.do === "delete" || x.do === "guard" || x.secret ? "danger" : "touched";
      }
      s.sites.forEach((name, i) => {
        const first = s.steps.find(x => x.site === i); if (first.t > s.at) return;
        const w = sign("site " + i + name, () => el("div", { class: "live-site" }, el("div", null, icon("globe"), el("span", { text: name })))), q = space.at(siteAt(i)), half = w.half ||= w.el.firstChild.offsetWidth / 2 + 8;
        w.el.classList.toggle("bad", s.told && s.s.severity === 2);
        put2(w.el, clamp(q.x, Math.min(half, W / 2), Math.max(W - half, W / 2)), clamp(q.y, 64, H - 76), clamp(q.k, .88, 1.12), space.veil, 500 + q.z * .5);
      });
    }
    const siteAt = i => ({ ...spot([8, 335, 30, 300][i], 505), h: 30 });
    function dropShow() {
      if (!show2) return;
      for (const n of nodes.filter(n => n.ghost)) remove(n);
      for (const x of Object.values(show2.extras)) x.el.remove();
      show2 = null;
      root.classList.remove("again", "is-red", "is-yellow");
    }
    function endShow() { dropShow(); trail = []; now(); }
    // A button for signals the guard can show again.
    const againButton = (id, place, cls) => call("replay", { id }).then(r => { if (r && r.steps.length && place.isConnected) place.prepend(btn(cls, "play", t("replay.go"), () => playAgain(id))); }).catch(() => {});

    // --- What the guard says ---
    const pace = (bytes, seconds) => bytes > 0 ? Math.min(8, .5 + Math.log2(1 + bytes / seconds / 1500) * .6) : 0;

    let everybody = [];
    function take(d, seconds) {
      total = d.total;
      everybody = d.programs;
      const places = room(), byId = new Map(d.programs.map(p => [p.id, p]));
      for (const n of [...nodes]) if (!n.ghost && n.id !== "more" && (!byId.has(n.id) || isOuter(n) && !wide() && n !== chosen && n !== hero && n !== hover)) remove(n); // gone, or its ring no longer fits
      const wanted = new Set(d.programs.filter((p, i) => i < places || p.blocked != null || waitOf(p)).map(p => p.id));
      for (const n of nodes) {
        const p = byId.get(n.id);
        if (!p) continue;
        const got = p.received - n.p.received, sent = p.sent - n.p.sent, files = p.personal - n.p.personal, keys = p.secrets - n.p.secrets;
        n.in = pace(got, seconds) / 2; n.out = pace(sent, seconds) / 2; n.files = files > 0 ? 1 : 0; n.keys = keys > 0 ? 1 : 0;
        n.speedIn = Math.max(0, got) / seconds; n.speedOut = Math.max(0, sent) / seconds;
        n.newIn = (n.newIn || 0) + Math.max(0, got); n.newOut = (n.newOut || 0) + Math.max(0, sent); n.newFiles = (n.newFiles || 0) + Math.max(0, files + keys);
        if (p.blocked != null && n.p.blocked == null) wave(ink.out, n);
        n.p = p;
        name(n);
        n.el.classList.toggle("cut", p.blocked != null);
      }
      for (const p of d.programs) if (wanted.has(p.id) && !nodes.some(n => n.id === p.id)) bring(p, wanted);
      // The rest stand together in one ball, so that the table stays readable.
      const on = table().length, more = nodes.find(n => n.id === "more"), left = Math.max(0, total - on);
      if (left > 0) { const n = more || add({ id: "more", name: "", image: "", keys: [], sent: 0, received: 0, personal: 0, secrets: 0, blocked: null }); n.p.label = t("live.others", { n: left }); name(n); }
      else if (more) remove(more);
      level();
      rings();
    }
    const table = () => nodes.filter(n => !n.ghost && n.id !== "more");
    // The quietest gives way only to one that is really busier, and never one you are looking at.
    function bring(p, wanted) {
      if (table().length >= room()) {
        const order = new Map(everybody.map((p, i) => [p.id, i]));
        const out = table().sort((a, b) => order.get(b.id) - order.get(a.id)).find(n => !(wanted && wanted.has(n.id)) && n !== chosen && n !== hero && n !== hover && !n.level);
        if (out) remove(out); else if (wanted) return null;
      }
      return add(p);
    }

    // A program is marked while it has signals you have not looked at, however many others wait too.
    const waitCount = w => w ? w.red + w.yellow : 0;
    function waitOf(p) {
      const mine = (p.keys || []).map(k => waits[k]).filter(Boolean);
      if (!mine.length) return null;
      const top = mine.reduce((a, b) => b.severity > a.severity || b.severity === a.severity && b.id > a.id ? b : a);
      return { ...top, red: mine.reduce((s, w) => s + w.red, 0), yellow: mine.reduce((s, w) => s + w.yellow, 0) };
    }
    function level() {
      for (const n of nodes) {
        if (n.ghost || n.id === "more") { if (!n.ghost) n.el.setAttribute("aria-label", n.p.label + ". " + t("live.shield")); continue; }
        const hit = n.wait = waitOf(n.p), many = waitCount(hit), badge = n.el.querySelector(".count");
        n.level = hit ? (hit.severity === 2 ? "red" : "yellow") : null;
        n.el.classList.toggle("wait", !!hit);
        badge.hidden = !many; badge.textContent = many > 99 ? "99+" : many;
        n.el.setAttribute("aria-label", t("live.show", { name: n.p.label || n.p.name }) + (many ? ". " + t("live.wait", { n: many }) : ""));
        n.el.classList.toggle("red", n.level === "red"); n.el.classList.toggle("yellow", n.level === "yellow");
      }
    }

    function headline() {
      const s = status, n = s ? s.red + s.yellow : 0, was = state;
      state = !s ? "ok" : s.red ? "red" : s.yellow ? "yellow" : "ok";
      if (past || show2) return;
      root.classList.toggle("is-red", state === "red"); root.classList.toggle("is-yellow", state === "yellow");
      title.textContent = n === 0 ? t("status.ok") : n === 1 ? t("status.attention1") : t("status.attention", { n });
      withUsual(sub, t("live.watching", { n: total }) + " " + (s ? t("status.since", { t: when(s.since) }) : ""));
      learn.hidden = true; // said in the panel of the bell
      if (was !== state || !face.dataset.state) {
        face.dataset.state = state;
        if (state !== "ok" && was !== state) wave(ink[state]);
        else if (state === "ok" && was !== "ok") wave(ink.green);
      }
    }

    let asking = false;
    async function poll(full) {
      if (closed || asking || !root.isConnected) return;
      asking = true;
      try {
        full = full || polls % 5 === 0;
        polls++;
        const d = await call("live", { full });
        const now = performance.now(), seconds = polledAt ? Math.max(.5, (now - polledAt) / 1000) : 2;
        polledAt = now;
        if (closed) return;
        const fresh = d.lastId !== lastId;
        if (d.alerts) { alerts = d.alerts; waits = d.waits || {}; dayData = d.day; }
        take(d, seconds);
        if (d.alerts) { headline(); drawDay(); if (!past) freshLine(); if (panel === "program" && chosen) waiting(chosen); if (inShield) loadThings(); if (outside) loadNetwork(); }
        // What stands around a place is asked again now and then, but not under your hand.
        if (place && !place.under && !place.far && !past && polls % 15 === 1 && !side.matches(":hover") && !root.contains(document.activeElement)) refill(place);
        if (fresh) {
          const known = lastId;
          lastId = d.lastId;
          const rows = await call("signals", { limit: 12, learned: true });
          if (closed) return;
          const news = rows.filter(s => s.id > known).map(s => ({ at: new Date(s.ts), text: s.title, id: s.id, cls: sevClass(s) }));
          feed = [...news, ...feed].sort((a, b) => b.at - a.at).slice(0, 14);
          if (known && !d.alerts) { asking = false; await loadStatus(); return poll(true); }
        }
        happenings();
        if (panel === "feed" || panel === "alert") feedPanel();
      } catch (e) { if (Check.on) fail(e); } // the guard is being restarted: the next question tells
      finally { asking = false; }
    }

    // Every few questions: who moved the most since the last time, in words.
    function happenings() {
      if (polls % 4) return;
      const busy = table().map(n => ({ n, v: (n.newIn || 0) + (n.newOut || 0) + (n.newFiles || 0) * 50000 })).filter(x => x.v > 20000).sort((a, b) => b.v - a.v)[0];
      if (busy) {
        const n = busy.n, parts = [];
        if (n.newIn > 1024) parts.push(t("live.got", { s: kb(n.newIn) }));
        if (n.newOut > 1024) parts.push(t("live.sent", { s: kb(n.newOut) }));
        if (n.newFiles) parts.push(t("live.opened", { n: n.newFiles }));
        if (parts.length) {
          feed = [{ at: new Date(), who: n.p.label || n.p.name, text: parts.join(", ") + "." }, ...feed.filter(f => f.id || f.who !== (n.p.label || n.p.name))].slice(0, 14);
          wave(ink.accent, n, .45);
        }
      }
      for (const n of nodes) n.newIn = n.newOut = n.newFiles = 0;
    }

    // --- The panel on the right ---
    const clock = d => d.toDateString() !== new Date().toDateString() ? String(d.getDate()).padStart(2, "0") + "." + String(d.getMonth() + 1).padStart(2, "0") : d.toLocaleTimeString(lang === "en" ? "en-GB" : "bg-BG", { hour: "2-digit", minute: "2-digit" });
    const row = f => {
      const words = el("span", null, f.who && el("strong", { text: f.who + " " }), f.text);
      return el("li", { class: f.cls || null }, el("time", { text: clock(f.at) }), f.id ? el("button", { class: "live-link", onclick: () => openSignal(f.id) }, words) : words);
    };
    const put = (...kids) => { const keep = side.scrollTop; side.replaceChildren(...kids.flat().filter(Boolean)); side.scrollTop = keep; };

    function feedPanel() {
      const s = alerts.find(x => x.id > hushed);
      if (s) return alertPanel(s);
      if (panel === "feed" && side.contains(document.activeElement) && side.firstChild) return; // do not pull a line from under the keyboard
      panel = "feed";
      put(el("h2", { text: t("live.feed") }), feed.length ? el("ul", { class: "live-feed" }, feed.map(row)) : el("p", { class: "muted", text: t("live.feed.empty") }));
    }

    let shownAlert = 0;
    function alertPanel(s) {
      if (panel === "alert" && shownAlert === s.id + (s.running ? .5 : 0)) return;
      panel = "alert"; shownAlert = s.id + (s.running ? .5 : 0);
      const name = s.process || (s.image || "").split("\\").pop(), n = status ? status.red + status.yellow : alerts.length;
      const own = nodes.find(x => x.wait && x.wait.id === s.id);
      const what = (s.what || "").split("\n\n").slice(0, 2).join("\n\n");
      put(el("div", { class: "tag " + sevClass(s) }, kindIcon(s.kind), sevLabel(s) + " · " + when(s.ts)),
        el("h2", { text: s.title }), el("p", { class: "live-what", text: what.length > 330 ? what.slice(0, 320) + "…" : what }),
        el("div", { class: "live-acts" },
          s.running && btn("danger", "stop", t("act.stop"), async () => { await stopProgram(s.pid, name); poll(true); }),
          s.image && s.image.includes("\\") && btn("", "ban", t("act.block"), async () => { await blockProgram(s.image, name); poll(true); }),
          btn(s.running ? "" : "primary", "info", t("live.details"), () => openSignal(s.id)),
          btn("ai", "sparkle", t("act.ask"), () => openAdvisor({ signal: s.id }, s.title)),
          own && waitCount(own.wait) > 1 && btn("", "list", t("live.wait.same", { name: own.p.label || own.p.name, n: waitCount(own.wait) }), () => choose(own)),
          n > 1 && btn("quiet", "list", t("live.all", { n }), () => { signalOpts = { filter: "important" }; show("signals", signalOpts); }),
          btn("quiet", "check", t("live.later"), () => { hushed = Math.max(...alerts.map(a => a.id)); panel = ""; shownAlert = 0; feedPanel(); })));
      againButton(s.id, side.querySelector(".live-acts"), s.running ? "" : "primary");
    }

    // Equal signals together, every one of them named: what is shown here counts as seen.
    // With "normal": a yellow line can be marked as normal right there, when all of it is one and the same thing.
    // A red one, or several different things under one title, are first opened and read.
    function together(all, normal) {
      const same = new Map();
      for (const s of all) { const k = s.severity + s.title; if (!same.has(k)) same.set(k, { s, n: 0, keys: new Set() }); const g = same.get(k); g.n++; g.keys.add(s.key); }
      return el("ul", { class: "live-feed all" }, [...same.values()].map(g => el("li", { class: sevClass(g.s) },
        el("button", { class: "live-link", onclick: () => openSignal(g.s.id) }, g.s.title + (g.n > 1 ? " ×" + g.n : ""), el("span", { class: "muted small", text: " · " + when(g.s.ts) })),
        normal && g.s.severity === 1 && g.s.key && g.keys.size === 1 && canBeNormal(g.s.key) && el("button", { class: "btn quiet small live-normal", onclick: () => normal(g.s) }, icon("check"), t("act.normal")))));
    }
    async function lookedAt(op, args) {
      try { await call(op, args); await loadStatus(); await poll(true); } catch (e) { fail(e); }
    }
    // In the panel of a program: what waits there. Opening it is looking at it; what comes in later, while nobody
    // may be at the computer, is added but waits until the program is pressed again.
    let waitBox = null, waitShown = "";
    async function waiting(n, opened) {
      const box = waitBox, w = n.wait, now = w ? w.id + ":" + waitCount(w) : "";
      if (!box || !opened && now === waitShown) return;
      waitShown = now;
      if (!w && !opened) return; // seen: the lines stay while the panel is open
      let all;
      try { all = await call("waiting", { keys: n.p.keys }); } catch { waitShown = ""; return; }
      if (waitBox !== box) return;
      const fresh = all.filter(s => !s.acked), seen = all.filter(s => s.acked);
      const normal = async s => { if (await markNormal(s.id, s.key) && waitBox === box) { waitShown = ""; waiting(n, true); } };
      box.replaceChildren(...[fresh.length && el("div", { class: "tag " + sevClass(fresh[0]) }, icon("bell"), t("live.wait", { n: fresh.length })), fresh.length && together(fresh, normal),
        seen.length && el("p", { class: "muted small", text: t("live.seenToday") }), seen.length && together(seen, normal)].filter(Boolean));
      if (opened && fresh.length) lookedAt("ackProgram", { keys: n.p.keys, upTo: Math.max(...fresh.map(s => s.id)) });
    }

    async function choose(n) {
      if (show2) return;
      chosen = n; inShield = false; outside = false; place = null;
      rings();
      if (n) { const k = n.p.key || n.p.keys[0]; step("p" + k, nameOf(n.p), () => goKey(k)); } else trail = [];
      whereAmI(); drawLine();
      if (past) { past.playing = false; past.shown = ""; return moment(); }
      if (!n) { panel = ""; shownAlert = 0; feedPanel(); return; }
      panel = "program";
      const p = n.p, got = el("dd", { text: "…" }), sent = el("dd", { text: "…" });
      const files = el("dd", { text: "…" }), secrets = el("dd", { text: "…" }), guards = el("dd", { text: "…" }), talks = el("div", { class: "live-talks" }), note = el("p", { class: "muted small live-note" });
      const real = p.image && p.image.includes("\\") && p.id !== "windows";
      put(el("h2", { text: p.label || p.name }), el("p", { class: "muted small mono", text: p.id === "windows" ? t("live.windows") : p.image }),
        waitBox = el("div", { class: "live-wait" }),
        el("dl", { class: "live-facts" },
          el("dt", { text: t("live.gotToday") }), got, el("dt", { text: t("live.sentToday") }), sent,
          el("dt", { text: t("live.files") }), files, el("dt", { text: t("live.secrets") }), secrets, el("dt", { text: t("live.guards") }), guards,
          p.ai && [el("dt", { text: t("story.ai") }), el("dd", { text: p.ai })],
          p.load != null && p.id !== "windows" && [el("dt", { text: t("live.cpu") }), el("dd", null, p.load < .1 ? t("load.little") : p.load.toFixed(1) + "%", " · ",
            el("button", { class: "live-link small", text: t("load.byHour"), onclick: () => { Object.assign(loadOpts, { days: 1, open: "work" + p.keys[0], all: { work: true } }); show("load"); } }))],
          el("dt", { text: t("live.net") }), el("dd", { text: p.blocked != null ? t("live.net.off") : p.sent + p.received > 0 ? t("live.net.on") : t("live.net.none") })), note, talks,
        el("div", { class: "live-acts" },
          btn("", "history", t("act.story"), () => openStory(p.pid, p.start, p.image)),
          real && (p.blocked != null
            ? btn("", "globe", t("live.unblock"), async () => { try { await call("unblock", { id: p.blocked }); } catch (e) { fail(e); } await poll(true); if (chosen === n) choose(n); })
            : btn("", "ban", t("act.block"), async () => { await blockProgram(p.image, p.name); await poll(true); if (chosen === n) choose(n); })),
          btn("quiet", "check", t("act.close"), () => choose(null))));
      if (real) call("aiTools.may", { image: p.image, pid: p.pid }).then(m => {
        if (!m.may && !m.marked || chosen !== n) return;
        document.querySelector(".live-acts")?.append(btn("quiet", "sparkle", m.script ? t(m.marked ? "tools.unmarkScript" : "tools.yesScript", { name: m.script }) : t(m.marked ? "tools.unmark" : "tools.yes"), async () => { if (await markAi(p.image, !m.marked, p.pid) && chosen === n) { await poll(true); choose(n); } }));
      }).catch(() => {});
      waitShown = ""; waiting(n, true);
      call("talks", { keys: p.keys, days: 1 }).then(d => {
        if (!d.on) return;
        n.about = { ...n.about, talks: d };
        talks.replaceChildren(...[el("h3", { text: t("talks.today") }), ...talksList(d, 4),
          d.owners.length > 0 && p.keys.length === 1 && el("button", { class: "live-link small", text: t("talks.all"), onclick: () => { Object.assign(trafficOpts, { days: 1, home: false, program: p.keys[0] }); show("traffic"); } })].filter(Boolean));
      }).catch(() => {});
      call("peeks", { keys: p.keys }).then(d => {
        const today = d.flatMap(x => x.items).filter(i => i.today > 0);
        if (today.length) guards.parentNode.append(el("dt", { text: t("peeks.today") }), el("dd", null, today.map(i => el("div", { text: t("peeks." + i.what) + ": " + askTimes(i.today) }))));
      }).catch(() => {});
      call("asks", { keys: p.keys }).then(d => {
        const today = d.flatMap(x => x.items).filter(i => i.today > 0);
        if (today.length) guards.parentNode.append(el("dt", { text: t("asks.today") }), el("dd", null, today.map(i => el("div", { text: t("asks." + i.what) + ": " + askTimes(i.today) }))));
      }).catch(() => {});
      call("touched", { id: p.id }).then(d => {
        n.about = { ...n.about, did: d };
        const some = (n, dd) => { dd.textContent = n ? t("live.files.n", { n }) : t(d.uncounted ? "live.files.reader" : "live.files.none"); };
        some(d.personal, files); some(d.secrets, secrets);
        if (d.personal) files.replaceChildren(...personalWords(d));
        if (d.secrets) secrets.replaceChildren(...d.secretNames.map(x => el("div", { text: x })));
        secrets.classList.toggle("bad", d.secrets > 0);
        guards.textContent = !d.guards ? t("live.guards.no") : d.entered.length ? t("live.guards.in", { list: d.entered.join(", ") })
          : d.paused === d.guards ? t("live.guards.paused") : p.id === "windows" ? t("live.files.reader") : t("live.guards.none") + (d.paused ? " " + t("live.guards.some", { n: d.paused }) : "");
        note.replaceChildren(t("live.files.note", { when: when(d.since) }), moreOf("live.files.note"));
        if (d.users.length) guards.parentNode.append(el("dt", { text: t("live.users") }), el("dd", { text: d.users.join(", ") }));
      }).catch(() => { files.textContent = secrets.textContent = guards.textContent = "–"; });
      try {
        const d = await call("traffic", { days: 1 }), mine = d.programs.filter(x => p.keys.includes(x.program));
        got.textContent = kb(mine.reduce((s, x) => s + (x.received || 0), 0)); sent.textContent = kb(mine.reduce((s, x) => s + (x.sent || 0), 0));
      } catch { got.textContent = sent.textContent = "–"; }
    }

    const goTo = p => { if (past) { const then = nodes.find(n => n.ghost && !n.bye && p.keys.includes(n.p.key)); if (then) return choose(then); now(); } const n = nodes.find(n => n.id === p.id) || bring(p); level(); choose(n); };

    // --- Your things: who opened, changed or entered them ---
    async function intoShield() {
      chosen = null; outside = false; place = null; step("shield", t("things.title"), () => intoShield()); inShield = true; if (past) past.playing = false; panel = "things"; thingsShown = ""; thingsFirst = "";
      wave(ink[state === "ok" ? "green" : state]);
      whereAmI();
      put(el("h2", { text: t("things.title") }), el("p", { class: "muted", text: "…" }));
      await loadThings();
    }
    let thingsShown = "";
    /// What you pressed in the picture comes first in the panel and stands out; the rest stays below it.
    let thingsFirst = "";
    const reveal = id => {
      thingsFirst = id;
      side.querySelector(".live-part.on")?.classList.remove("on");
      if (!putFirst()) return;
      side.scrollTop = 0;
      side.querySelector(".live-part.on").scrollIntoView({ block: "nearest" }); // in a narrow window the panel is below the picture
    };
    function putFirst() {
      const s = thingsFirst && side.querySelector(`[data-thing="${thingsFirst}"]`);
      if (!s) return false;
      const top = side.querySelector(".live-part");
      if (top !== s) top.before(s);
      s.classList.add("on");
      return true;
    }
    const openFolder = async path => { if (past) now(); await intoShield(); reveal("guard" + (things2 ? things2.guards.findIndex(g => g.path === path) : 0)); };
    async function loadThings() {
      let d;
      const from = past ? { ago: past.ago, until: past.slot } : {};
      let web = null, locks = [];
      try { [d, web, locks] = await Promise.all([call("things", { days: thingsDays, ...from }), past ? null : call("sites"), past ? [] : call("guards")]); } catch (e) { return fail(e); }
      for (const g of d.guards) g.lock = locks.find(x => x.path.toLowerCase() === g.path.toLowerCase());
      web = web && sitesNow(web.sites);
      const now = JSON.stringify([d, web, thingsDays, from]);
      if (closed || !inShield || past && past.slot !== from.until || now === thingsShown) return;
      // Not under the hand: what you are about to press stays where it is until the next time.
      if (thingsShown && !past && (side.contains(document.activeElement) && side.contains(document.activeElement.closest(".live-visit")) || side.matches(":hover"))) return;
      thingsShown = now; things2 = d; web2 = web; thingsRev++;
      const last = v => v.last ? " · " + t("things.last", { t: when(v.last) }) : "";
      const did = v => [v.names && v.names.join(", "), v.opened && t("things.opened", { n: v.opened }), v.changed && t("things.changed", { n: v.changed }), v.deleted && t("things.deleted", { n: v.deleted })].filter(Boolean).join(", ") + last(v);
      const line = (v, words) => { const p = onTable(v), name = el("strong", { text: v.label || v.name }); return el("li", { class: "live-visit" + (v.new ? " red" : "") }, p ? el("button", { class: "live-link", onclick: () => goTo(p) }, name) : name, el("span", { class: "muted small", text: words + (p ? "" : " · " + t("things.ended")) }), v.signal && el("button", { class: "live-link small", text: t("live.details"), onclick: () => openSignal(v.signal) })); };
      // Locking and unlocking right here, with the bar in the panel and its words under the folder in the picture.
      const lockRow = (g, id) => {
        if (!g) return null;
        const box = el("div", { class: "live-lock" }), { paused, text } = guardState(g);
        const w = lockWork(g, text, () => box, () => { thingsShown = ""; loadThings(); lookAtGuards(); }, words => { const s = stage.querySelector(`[data-sat="${id}"] > small`); if (s) s.textContent = words; });
        const unlock = (minutes, words) => btn("", "lockOpen", t(words), () => w.change("pauseGuard", { path: g.path, minutes }));
        box.append(w.said, w.track, el("div", { class: "row" }, !g.locked ? btn("quiet", "lock", t("things.lock"), () => w.change("lockGuard", { path: g.path, on: true }))
          : paused ? btn("primary", "lock", t("guards.lockNow"), () => w.change("pauseGuard", { path: g.path, minutes: -1 })) : [unlock(10, "things.unlock10"), unlock(60, "things.unlock60")]));
        return box;
      };
      const part = (id, name, who, words, note, more, top) => el("section", { class: "live-part", "data-thing": id }, el("h3", { text: name }), note && el("p", { class: "muted small", text: note }), top,
        who.length ? el("ul", { class: "live-feed all" }, who.slice(0, 12).map(v => line(v, words(v)))) : el("p", { class: "muted small", text: t("things.nobody") }), who.length > 12 && el("p", { class: "muted small", text: t("talks.more", { n: who.length - 12 }) }), more);
      put(el("h2", { text: t("things.title") }),
        past ? el("p", { class: "muted small", text: t("line.until", { d: dayWords(past.ago), t: hhmm(past.slot + 1) }) }) : el("div", { class: "row" }, [1, 8].map(n => el("button", { class: "chip" + (thingsDays === n ? " on" : ""), "aria-pressed": thingsDays === n ? "true" : "false", text: t("things.days" + n), onclick: () => { thingsDays = n; thingsShown = ""; loadThings(); } }))),
        d.first && d.first > d.from && el("p", { class: "muted small", text: t("things.since", { t: when(d.first) }) }),
        web && el("section", { class: "live-part", "data-thing": "sites" }, el("h3", { text: t("sites.title") }), btn(web.wait ? "" : "quiet", "globe", web.text, () => show("sites"))),
        part("secrets", t("live.secrets"), d.secrets, did), part("personal", t("live.files"), d.personal, did),
        d.guards.map((g, i) => part("guard" + i, folderName(g.path), g.who, v => v.signal ? t(v.opened === 1 ? "things.entered1" : "things.enteredN", { n: v.opened }) + last(v) : v.opened ? t("things.read", { n: v.opened }) + last(v) : t("things.allowed"), g.paused && !g.lock ? t("things.paused") : g.path, !past && g.who.some(v => v.allowed && v.opened) ? guardNames(g.path) : null, lockRow(g.lock, "guard" + i))),
        !d.guards.length && el("section", { class: "live-part", "data-thing": "guardNone" }, el("h3", { text: t("live.guards") }), el("p", { class: "muted small", text: t("things.noGuards") })),
        d.signals.length > 0 && el("section", { class: "live-part" }, el("h3", { text: t("things.signals") }), el("ul", { class: "live-feed" }, d.signals.map(s => row({ at: new Date(s.ts), text: s.title, id: s.id, cls: sevClass(s) })))),
        el("p", { class: "muted small", text: t("things.note") }),
        el("div", { class: "live-acts" }, btn("quiet", "folderLock", t("things.guards"), () => show("settings", { tab: "guards" })), btn("quiet", "check", t("act.close"), () => choose(null))));
      putFirst();
    }

    async function intoNetwork() {
      if (past) now();
      chosen = null; inShield = false; place = null; trail = []; step("network", t("net.title"), () => intoNetwork()); outside = true; panel = "network"; netShown = ""; netAsked = 0;
      whereAmI();
      put(el("h2", { text: t("net.title") }), el("p", { class: "muted", text: "…" }));
      await loadNetwork();
    }
    // Asked as rarely as the page with the devices does: every question may wake the whole network.
    async function loadNetwork(force) {
      const now = performance.now();
      if (!force && netAsked && now - netAsked < (net2 && net2.looking ? 5000 : 30000)) return;
      netAsked = now;
      let d;
      try { d = await call("devices"); } catch (e) { return fail(e); }
      const text = JSON.stringify(d);
      if (closed || !outside || text === netShown) return;
      if (!force && netShown && (document.querySelector(".modal-scrim") || side.matches(":hover") || side.contains(document.activeElement))) return;
      netShown = text; net2 = d; netRev++;
      const one = (id, name, words, cls, ...more) => el("li", { class: "live-visit " + (cls || ""), "data-thing": id }, el("strong", { text: name }), words.filter(Boolean).map(w => el("span", { class: "muted small", text: w })), more);
      const usb = d.usb.filter(x => x.here), all = netDevices(d);
      put(el("h2", { text: t("net.title") }), el("p", { class: "muted small", role: "status", text: d.searching ? t("devices.searching") : t("net.note") }),
        d.signals.length > 0 && el("section", { class: "live-part" }, el("h3", { text: t("things.signals") }), el("ul", { class: "live-feed" }, d.signals.slice(0, 5).map(s => row({ at: new Date(s.ts), text: s.title, id: s.id, cls: sevClass(s) })))),
        d.networks.map(n => el("section", { class: "live-part" }, el("h3", { text: n }), el("ul", { class: "live-feed all" },
          d.routers.filter(r => r.net === n).map(r => one("r" + r.mac, t("devices.router"), [[r.maker, r.model].filter(Boolean).join(" · "), r.ip])),
          all.filter(x => x.net === n).map(x => one(x.mac, deviceName(x), [x.new && t("net.new"), deviceAbout(x), deviceState(x) + (x.since ? " · " + t("devices.since", { d: day(x.since) }) : "")], x.new ? "yellow" : "",
            el("button", { class: "live-link small", text: t("devices.rename"), onclick: () => renameDevice(x, () => loadNetwork(true)) })))))),
        !d.networks.length && el("p", { class: "muted", text: t("devices.empty") }),
        usb.length > 0 && el("section", { class: "live-part" }, el("h3", { text: t("devices.usb") }), el("ul", { class: "live-feed all" }, usb.map((x, i) => one("usb" + i, x.name, [t("devices.usb." + x.kind), t("devices.usbHere", { t: when(x.last) })])))),
        el("div", { class: "live-acts" }, btn("quiet", "network", t("net.page"), () => show("devices")), btn("quiet", "check", t("act.close"), () => choose(null))));
    }

    // The same programs as a plain list, with a search.
    function everyone() {
      if (show2) return endShow();
      wave(ink[state === "ok" ? "green" : state]);
      chosen = null; inShield = false; outside = false; place = null; trail = []; panel = "everyone";
      whereAmI();
      const rows = el("ul", { class: "live-feed all" }), find = el("input", { type: "search", class: "live-find", placeholder: t("live.find"), "aria-label": t("live.find"), oninput: () => fill() });
      const fill = () => {
        const q = find.value.trim().toLowerCase(), hits = everybody.filter(p => ((p.label || "") + " " + p.name).toLowerCase().includes(q));
        rows.replaceChildren(...(hits.length ? hits.map(p => { const w = waitOf(p); return el("li", { class: w ? (w.severity === 2 ? "red" : "yellow") : null },
          el("button", { class: "live-link", onclick: () => goTo(p) }, el("strong", { text: p.label || p.name }), el("br"),
            el("span", { class: "muted small", text: p.blocked != null ? t("live.net.off") : t("live.since", { a: kb(p.received), b: kb(p.sent) }) }))); }) : [el("li", { class: "muted", text: t("live.find.none") })]));
      };
      fill();
      put(el("h2", { text: t("live.everyone") }), find, rows,
        el("div", { class: "live-acts" }, btn("quiet", "list", t("live.programs"), () => show("programs")), btn("quiet", "check", t("act.close"), () => choose(null))));
    }

    // --- The day ---
    // --- What happened today, by program ---
    let dayKey = "", dayOpen = null, dayAll = false, dayOrder = [];
    const FEW = 5;
    // "python.exe" is already said in front, so the title goes on without it.
    function said(g) {
      const name = g.label || g.name;
      for (const start of [name && `${name} (${g.name}) `, name && name + " ", g.name && g.name + " "]) if (start && g.title.startsWith(start)) return g.title.slice(start.length);
      return g.title;
    }
    function drawDay() {
      if (!dayData) return;
      const waiting = status ? status.all : 0, fresh = dayData.groups.reduce((s, g) => s + g.new, 0), older = Math.max(0, waiting - fresh);
      const k = JSON.stringify([dayData, dayAll, dayOpen, older, new Date().getHours(), Math.floor(new Date().getMinutes() / 5)]);
      if (k === dayKey) return;
      dayKey = k;
      const had = today.contains(document.activeElement) ? document.activeElement.dataset.k : null, groups = [...dayData.groups];
      // An open line stays where it is, though it has just been seen.
      if (dayOpen != null) groups.sort((a, b) => dayOrder.indexOf(a.key) - dayOrder.indexOf(b.key));
      dayOrder = groups.map(g => g.key);
      const shown = dayAll ? groups : groups.filter((g, i) => i < FEW || g.key === dayOpen);
      const line = (cls, name, ...what) => el("div", { class: "day-line muted " + cls }, icon(name), el("span", null, ...what));
      today.replaceChildren(...[
        shown.length > 0 && el("ul", null, shown.map(g => {
          const open = g.key === dayOpen, more = el("div", { class: "day-more" });
          if (open) fillDay(g, more);
          return el("li", { class: (g.severity === 2 ? "red" : "yellow") + (g.new ? " new" : "") },
            el("button", { class: "day-row", "data-k": g.key, "aria-expanded": open ? "true" : "false", onclick: () => { dayOpen = open ? null : g.key; drawDay(); if (!open && g.new) lookedAt("ackDay", { key: g.key, upTo: g.id }); } },
              kindIcon(g.kind),
              el("span", { class: "day-text" }, g.name && el("strong", { text: g.label || g.name }), " " + said(g) + (g.same > 1 ? " ×" + g.same : ""),
                g.others > 0 && el("span", { class: "muted", text: " " + t(g.others === 1 ? "live.day.other1" : "live.day.others", { n: g.others }) })),
              el("span", { class: "day-when muted small", text: when(g.ts) }),
              el("span", { class: "day-state small", text: g.new ? t("live.day.new", { n: g.new }) : t("live.day.seen") })),
            more);
        })),
        groups.length > FEW && btn("quiet", "list", dayAll ? t("live.day.less") : t("live.day.all", { n: groups.length }), () => { dayAll = !dayAll; drawDay(); }),
        dayData.newOnline > 0 && line("", "globe", t("live.day.online", { n: dayData.newOnline })),
        older > 0 && line("", "history", t("live.day.older", { n: older }) + " ", el("button", { class: "live-link", text: t("live.day.show"), onclick: () => { signalOpts = { filter: "important" }; show("signals", signalOpts); } })),
        line("calm", "check", t(groups.length ? "live.day.rest" : "live.day.calm"))].filter(Boolean));
      if (had != null) [...today.querySelectorAll("[data-k]")].find(b => b.dataset.k === had)?.focus();
    }
    async function fillDay(g, box) {
      let all;
      try { all = await call("dayOf", { key: g.key }); } catch (e) { return fail(e); }
      box.replaceChildren(together(all));
    }

    // --- The line of time ---
    // The guard writes down in pieces of five minutes how much each program sent, received and touched. A moment is
    // the last three of them, so that a program that is quiet for a minute does not come and go.
    const WIDE = 3, days = new Map(); // how many days ago -> what was written down
    const slotNow = () => { const d = new Date(); return Math.floor((d.getHours() * 60 + d.getMinutes()) / 5); };
    const hhmm = slot => { const m = clamp(slot, 0, 288) * 5; return String(Math.floor(m / 60) % 24).padStart(2, "0") + ":" + String(m % 60).padStart(2, "0"); };
    const span = slot => hhmm(slot - WIDE + 1) + "–" + hhmm(slot + 1);
    const dayAt = ago => { const d = new Date(); d.setHours(12, 0, 0, 0); d.setDate(d.getDate() - ago); return d; };
    const dayWords = ago => ago === 0 ? t("line.today") : ago === 1 ? t("line.yesterday") : dayAt(ago).toLocaleDateString(lang === "en" ? "en-GB" : "bg-BG", { weekday: "short", day: "numeric", month: "short" });
    async function dayOfLine(ago, again) {
      const had = days.get(ago), date = isoDay(dayAt(ago));
      if (had && had.d.date === date && (ago || !again && performance.now() - had.at < 60000)) return had.d;
      const d = await call("times", { ago });
      for (const s of d.signals) { const at = new Date(s.ts); s.slot = Math.floor((at.getHours() * 60 + at.getMinutes()) / 5); }
      for (const p of d.programs) p.bySlot = new Map(p.points.map(x => [x[0], x]));
      days.set(ago, { d, at: performance.now() });
      return d;
    }
    let lineAsking = false;
    async function freshLine() {
      if (lineAsking) return;
      lineAsking = true;
      try { await dayOfLine(0); if (!closed) drawLine(); } catch (e) { if (Check.on) fail(e); } finally { lineAsking = false; }
    }
    const programOf = (d, n) => d.programs.filter(p => p.id === n.p.key || n.p.keys.includes(p.id));
    function drawLine() {
      const ago = past ? past.ago : 0, d = (days.get(ago) || {}).d, last2 = ago ? 287 : slotNow(), at = past ? past.slot : 288;
      dayName.textContent = dayWords(ago);
      dayOn.disabled = ago === 0;
      const first = d && d.first ? Math.round((dayAt(0) - new Date(new Date(d.first).setHours(12, 0, 0, 0))) / 864e5) : 0;
      dayBack.disabled = ago >= Math.min(7, first);
      clock3.textContent = past ? hhmm(past.slot + 1) : new Date().toLocaleTimeString("en-GB", { hour: "2-digit", minute: "2-digit" }); nowBtn.disabled = !past;
      if (document.activeElement !== slide || +slide.value !== at) slide.value = past ? at : last2;
      slide.setAttribute("aria-valuetext", past ? dayWords(ago) + " " + span(past.slot) : t("line.now"));
      const r = track.getBoundingClientRect(), k = Math.min(devicePixelRatio || 1, 2), g = track.getContext("2d");
      if (!r.width) return;
      if (track.width !== Math.round(r.width * k)) { track.width = Math.round(r.width * k); track.height = Math.round(r.height * k); }
      g.setTransform(k, 0, 0, k, 0, 0); g.clearRect(0, 0, r.width, r.height);
      const x = slot => slot / 288 * r.width, base = r.height - 13;
      g.font = "11px " + getComputedStyle(root).fontFamily; g.fillStyle = ink.muted; g.textAlign = "center";
      const each = r.width < 420 ? 6 : 3;
      for (let h = 0; h <= 24; h += each) { g.globalAlpha = .9; g.textAlign = h === 0 ? "left" : h === 24 ? "right" : "center"; g.fillText(String(h % 24).padStart(2, "0"), x(h * 12), r.height - 1); }
      g.globalAlpha = 1; g.fillStyle = ink.line; g.fillRect(0, base, r.width, 1);
      drawDots(d, ago);
      if (!d) return;
      // Inside a program the line is only its own.
      const mine = chosen ? programOf(d, chosen) : d.programs, sum = new Float64Array(289), touched = new Uint8Array(289);
      for (const p of mine) for (const y of p.points) if (y[0] < 289) { sum[y[0]] += y[1] + y[2]; if (y[3] + y[4]) touched[y[0]] = Math.max(touched[y[0]], y[4] ? 2 : 1); }
      const most = Math.sqrt(Math.max(1, ...sum)), w = Math.max(1, r.width / 288 - .6);
      for (let i = 0; i < 288; i++) {
        if (!sum[i] && !touched[i]) continue;
        const on = past ? i <= past.slot && i > past.slot - WIDE : i === last2, h = Math.max(1.5, (base - 9) * Math.sqrt(sum[i]) / most);
        g.globalAlpha = on ? 1 : past && i > past.slot ? .25 : .5; g.fillStyle = ink.accent; g.fillRect(x(i), base - h, w, h);
      }
      g.globalAlpha = 1;
      const names = chosen && new Set(mine.map(p => (p.image || p.id).toLowerCase()));
      if (past) { g.fillStyle = ink.top || ink.accent; g.fillStyle = getComputedStyle(root).color; g.fillRect(x(past.slot + 1) - 1, 0, 2, base); }
    }

    // To a moment: the programs that were at work then stand at the table, each in the place it has now.
    async function travel(ago, slot, playing) {
      if (show2) return;
      if (ago === 0 && slot >= slotNow()) return past ? now(true) : drawLine();
      slot = clamp(slot, 0, 287);
      if (!past) {
        keepHead();
        past = { ago, slot, playing: !!playing, shown: "" };
        hover = null; panel = "past";
        root.classList.add("past"); root.classList.remove("is-red", "is-yellow");
        title.textContent = t("line.title"); learn.hidden = true;
        past.want = chosen ? chosen.p : null; // you stay inside the program; moment() finds it in that day
        whereAmI();
      } else { if (past.ago !== ago) past.shown = ""; past.ago = ago; past.slot = slot; past.playing = !!playing; }
      run.replaceChildren(icon(past.playing ? "pause2" : "play")); run.setAttribute("aria-label", t(past.playing ? "replay.pause" : "line.play"));
      drawLine();
      return moment();
    }
    function inWindow(p, slot) { const v = [0, 0, 0, 0, 0, 0]; for (let i = Math.max(0, slot - WIDE + 1); i <= slot; i++) { const x = p.bySlot.get(i); if (x) for (let k = 0; k < 6; k++) v[k] += x[k + 1] || 0; } return v; }
    async function moment() {
      const mine = past;
      let d;
      try { d = await dayOfLine(mine.ago); } catch (e) { return fail(e); }
      if (closed || past !== mine) return;
      const { ago, slot } = mine, key = ago + " " + slot + " " + (chosen ? chosen.id : "") + inShield + (place ? place.id : "");
      if (mine.shown === key) return;
      mine.shown = key;
      const file = p => p.name || (p.image || p.id).split("\\").pop(), same = (x, s) => (s.image ? (x.p.image || "").toLowerCase() === s.image.toLowerCase() : x.name.toLowerCase() === (s.process || "").toLowerCase());
      const told = d.signals.filter(s => s.slot <= slot && s.slot > slot - WIDE);
      const then = d.programs.map(p => { const [sent, received, personal, secrets, changed, deleted] = inWindow(p, slot); return { p, id: p.id, name: file(p), sent, received, personal, secrets, changed, deleted, hits: 0 }; })
        .map(x => ({ ...x, v: x.sent + x.received + (x.personal + x.secrets + x.changed + x.deleted) * 50000 })).filter(x => x.v > 0);
      for (const s of told) {
        let x = then.find(x => same(x, s));
        if (!x && (s.image || s.process)) then.push(x = { p: { id: "s" + (s.image || s.process), image: s.image || "", points: [] }, id: "s" + (s.image || s.process), name: s.process || s.image.split("\\").pop(), sent: 0, received: 0, personal: 0, secrets: 0, changed: 0, deleted: 0, v: 0 });
        if (x) x.hits = Math.max(x.hits || 0, s.severity);
      }
      if (mine.want) { const p = d.programs.find(p => mine.want.keys.includes(p.id)); mine.who = mine.want; mine.want = null; mine.enter = p ? p.id : mine.who.keys[0]; }
      const keep = mine.enter || chosen && chosen.p.key;
      if (keep && !then.some(x => x.id === keep)) { // On a day without it you still stay inside, with nothing to show.
        const who = mine.enter ? mine.who : chosen.p, p = d.programs.find(p => p.id === keep) || { id: keep, name: who.name, image: who.image || "", points: [] }; then.push({ p, id: p.id, name: file(p), sent: 0, received: 0, personal: 0, secrets: 0, changed: 0, deleted: 0, v: 0, hits: 0 }); }
      then.sort((a, b) => (b.id === keep) - (a.id === keep) || b.hits - a.hits || b.v - a.v);
      const cast = then.slice(0, room()), labels2 = new Map();
      for (const x of cast) labels2.set(x.name, (labels2.get(x.name) || 0) + 1);
      for (const n of nodes) if (n.ghost && !cast.some(x => "past " + x.id === n.id)) { if (move === "none") remove(n); else n.bye = true; }
      for (const x of cast) {
        const live = everybody.find(p => p.keys.includes(x.id)), here = live && nodes.find(n => !n.ghost && n.id === live.id);
        const p = { id: "past " + x.id, key: x.id, name: x.name, label: live && live.label || (labels2.get(x.name) > 1 ? x.name.replace(/\.exe$/i, "") + " · " + ((x.p.image || "").split("\\").slice(-2)[0] || "") : null), image: x.p.image, keys: [x.id], sent: x.sent, received: x.received, personal: x.personal, secrets: x.secrets, blocked: null, keep: here && here.place };
        let n = nodes.find(n => n.id === p.id);
        if (n) { n.bye = false; n.p = p; name(n); } else n = add(p, true);
        const spent = WIDE * 300;
        n.in = pace(x.received, spent); n.out = pace(x.sent, spent); n.files = x.personal ? 1 : 0; n.keys = x.secrets ? 1 : 0;
        n.about = { did: { personal: x.personal, secrets: x.secrets, entered: [] }, changed: x.changed, deleted: x.deleted };
        const lv = x.hits === 2 ? "red" : x.hits ? "yellow" : null;
        if (lv && n.level !== lv) wave(ink[lv], n);
        n.level = lv; n.el.classList.toggle("red", lv === "red"); n.el.classList.toggle("yellow", lv === "yellow");
        n.el.setAttribute("aria-label", t("live.show", { name: x.name }));
        if (mine.enter === x.id) { if (hero && hero === chosen) hero = n; chosen = n; mine.enter = null; }
      }
      const worst = Math.max(0, ...told.map(s => s.severity));
      root.classList.toggle("is-red", worst === 2); root.classList.toggle("is-yellow", worst === 1);
      sub.textContent = dayWords(ago) + ", " + span(slot) + ". " + t("live.pastSum", { a: kb(then.reduce((s, x) => s + x.received, 0)), b: kb(then.reduce((s, x) => s + x.sent, 0)) });
      whereAmI(); drawLine();
      // Your things at that moment: not asked for every step while the line is being pulled.
      if (place) { const at = place; clearTimeout(thingsTimer); thingsTimer = setTimeout(() => { if (past === mine && place === at) refill(at); }, 150); return; }
      if (inShield) { clearTimeout(thingsTimer); thingsTimer = setTimeout(() => { if (past === mine && inShield) loadThings(); }, 150); return; }
      const signals = list2 => el("ul", { class: "live-feed" }, list2.map(s => row({ at: new Date(s.ts), text: s.title, id: s.id, cls: sevClass(s) })));
      const main = told.reduce((a, s) => !a || s.severity > a.severity ? s : a, null), acts = el("div", { class: "live-acts" }), before = d.first && new Date(d.first) > new Date(dayAt(ago).setHours(0, slot * 5 + 5, 0, 0));
      if (chosen) {
        const x = then.find(x => x.id === chosen.p.key), all = [0, 0, 0, 0, 0, 0], own = d.signals.filter(s => same(x, s));
        for (const y of x.p.points) for (let k = 0; k < 6; k++) all[k] += y[k + 1] || 0;
        const fact = (label, now2, whole, cls) => [el("dt", { text: label }), el("dd", { class: cls }, now2, el("span", { class: "muted small", text: " " + t("line.whole", { n: whole }) }))];
        acts.append(btn("quiet", "check", t("act.close"), () => choose(null)));
        put(el("h2", { text: chosen.p.label || x.name }), el("p", { class: "muted small mono", text: x.p.image || "" }), el("p", { class: "muted small", text: dayWords(ago) + ", " + span(slot) }),
          el("dl", { class: "live-facts" }, fact(t("line.got"), kb(x.received), kb(all[1])), fact(t("line.sent"), kb(x.sent), kb(all[0])), fact(t("live.files"), String(x.personal), all[2]), fact(t("live.secrets"), String(x.secrets), all[3], x.secrets ? "bad" : null),
            all[4] > 0 && fact(t("line.changed"), String(x.changed), all[4]), all[5] > 0 && fact(t("line.deleted"), String(x.deleted), all[5])),
          own.length > 0 && el("h3", { text: t("line.itsSignals") }), own.length > 0 && signals(own.slice(0, 12)), acts);
      } else {
        acts.append(btn("primary", "history", t("live.back"), () => now()));
        put(el("h2", { text: told.length ? t("live.replay") : then.length ? t("live.quiet") : t("line.empty") }),
          before && el("p", { class: "muted small", text: t("things.since", { t: when(d.first) }) }), told.length > 0 && signals(told.slice(0, 12)),
          then.length > 0 && el("h3", { text: t("live.then") }), then.length > 0 && el("ul", { class: "live-feed all" }, then.slice(0, 14).map(x => { const words = [el("strong", { text: x.name }), el("br"), el("span", { class: "muted small", text: "↓ " + kb(x.received) + "  ↑ " + kb(x.sent) + (x.personal + x.secrets ? ", " + t("live.opened", { n: x.personal + x.secrets }) : "") })], n = nodes.find(n => n.id === "past " + x.id && !n.bye);
            return el("li", { class: x.hits ? (x.hits === 2 ? "red" : "yellow") : null }, n ? el("button", { class: "live-link", onclick: () => choose(n) }, words) : el("span", null, words)); })), acts);
      }
      if (main && !mine.playing) { clearTimeout(againTimer); againTimer = setTimeout(() => { if (past === mine && mine.shown === key && acts.isConnected) againButton(main.id, acts, ""); }, 350); }
    }
    let thingsTimer = 0, againTimer = 0;
    // The day by itself: eight pieces a second, and it waits a little where a signal came.
    function playOn(seconds) {
      const p = past, d = (days.get(p.ago) || {}).d;
      p.wait = (p.wait ?? .12) - Math.min(.4, seconds);
      if (p.wait > 0) return;
      const next = p.slot + 1;
      if (next > 287 || p.ago === 0 && next >= slotNow()) { if (p.ago) travel(p.ago - 1, 0, true); else now(true); return; }
      p.wait = d && d.signals.some(s => s.slot === next) ? 1.4 : .12;
      travel(p.ago, next, true);
    }
    run.addEventListener("click", async () => {
      if (past) return travel(past.ago, past.slot, !past.playing);
      // From now there is nothing ahead: today from its first record.
      let d;
      try { d = await dayOfLine(0); } catch (e) { return fail(e); }
      const first = Math.min(288, ...d.programs.flatMap(p => p.points.map(x => x[0])), ...d.signals.map(s => s.slot));
      if (first < slotNow()) travel(0, first, true); else toast(t("line.nothing"));
    });
    slide.addEventListener("input", () => travel(past ? past.ago : 0, +slide.value, false));
    const otherDay = by => travel((past ? past.ago : 0) + by, past ? past.slot : slotNow(), false);

    function leave() {
      inShield = false; outside = false; place = null;
      if (past) for (const n of nodes.filter(n => n.ghost)) { if (move === "none") remove(n); else n.bye = true; }
      past = null; run.replaceChildren(icon("play"));
      root.classList.remove("past", "is-red", "is-yellow");
    }
    // Staying: the program or the shield you are in is the same one, only at this moment.
    function now(stay) {
      const live = stay && past && chosen && everybody.find(p => p.keys.includes(chosen.p.key)), shield = stay && inShield, kept = stay && place;
      if (live) { const n = nodes.find(n => !n.ghost && n.id === live.id) || bring(live); if (hero === chosen) hero = n; }
      leave(); dropShow(); head.style.minHeight = "";
      if (live) { whereAmI(); level(); headline(); freshLine(); return choose(nodes.find(n => !n.ghost && n.id === live.id)); }
      if (shield) { headline(); freshLine(); return intoShield().then(drawLine); }
      if (kept) { place = kept; whereAmI(); level(); headline(); freshLine(); return refill(kept); }
      trail = [];
      chosen = null; panel = ""; shownAlert = 0;
      whereAmI(); level(); headline(); freshLine(); drawLine(); feedPanel();
    }

    // ===== One picture: every thing is a door =====
    // A place: something in the middle, with what belongs to it around it. trail: the way you came.
    let place = null, trail = [], hop = 0, hopOld = null, from = null, farPick = null, dotsKey = "", companiesAt = null;
    const short3 = s => (s || "").replace(/\.exe$/i, ""), locale = lang === "en" ? "en-GB" : "bg-BG", num = n => (n || 0).toLocaleString(locale), flows = x => "↓ " + kb(x.received) + "  ↑ " + kb(x.sent);
    // Only by the whole key: two programs may have one file name.
    const byKey = k => everybody.find(p => p.keys.includes(k));
    const programsWord = n => t(n === 1 ? "things.who1" : "things.whoN", { n });
    function goKey(k) {
      const then = past && nodes.find(n => n.ghost && !n.bye && n.p.key === k), p = byKey(k);
      if (then) choose(then); else if (p) goTo(p); else choose(null);
    }
    function step(key, label, go) {
      const i = trail.findIndex(x => x.key === key);
      if (i >= 0) trail.length = i + 1; else trail.push({ key, label, go });
    }
    function crumbs() {
      const base = show2 ? t("replay.title") : past ? dayWords(past.ago) + ", " + span(past.slot) : t("live.here");
      if (show2) return [el("strong", { text: base })];
      const shown = trail.slice(-3), parts = [shown.length ? el("button", { class: "crumb", text: base, onclick: () => choose(null) }) : el("strong", { text: base })];
      if (trail.length > 3) parts.push(el("i", { text: "›" }), el("span", { text: "…" }));
      shown.forEach((x, i) => parts.push(el("i", { text: "›" }), i === shown.length - 1 ? el("strong", { text: x.label }) : el("button", { class: "crumb", text: x.label, onclick: () => { from = { x: -60, y: H * .42 }; x.go(); } })));
      return parts;
    }
    // What was pressed is where the next thing comes from.
    stage.addEventListener("click", e => { const x = e.target.closest(".live-thing, .live-node"); if (!x) return; const a = (x.querySelector(".tile, .face") || x).getBoundingClientRect(), b = stage.getBoundingClientRect(); from = { x: a.left + a.width / 2 - b.left, y: a.top + a.height / 2 - b.top }; }, true);
    side.addEventListener("click", () => { from = { x: W + 60, y: H * .42 }; }, true);

    const around360 = (items, most = W < 700 ? 5 : 7) => {
      const shown = items.length > most ? [...items.slice(0, most - 1), { id: "rest", icon: "list", name: t("net.more", { n: items.length - most + 1 }), n: 1, go: () => side.querySelectorAll(".live-feed.all li")[most - 1]?.scrollIntoView({ block: "start", behavior: move === "none" ? "auto" : "smooth" }) }] : items, n = shown.length;
      return shown.map((x, i) => { const a = (n === 1 ? 0 : (n === 2 ? 180 : 270) + i * 360 / n) % 360; return { ...x, a, h: 30 + 75 * Math.max(0, -Math.sin(a * Math.PI / 180)) }; });
    };
    function doorTile(x, cls = "") {
      const holder = el("i", { class: "pic" });
      if (x.pic) picture(x.pic, holder); else holder.append(icon(x.icon));
      const kind = "tile" + (x.pic ? " round" : "");
      return el("div", { class: "live-thing sat " + (x.red ? "danger " : x.warn ? "warn " : x.n === 0 ? "never " : "") + cls },
        x.go ? el("button", { class: kind, "aria-label": x.name + (x.note ? ": " + x.note : ""), onclick: () => { if (!moved) x.go(); } }, holder) : el("div", { class: kind }, holder), el("span", { text: x.name }), x.note ? el("small", { text: x.note }) : null);
    }
    // A program as a door: one that runs now can be entered, of one that does not only the numbers are known.
    const progItem = (key, name, image, more) => { const p = byKey(key); return { id: "p" + key, name: short3(p && p.label || name), pic: { id: p ? p.id : key, image: image || p && p.image || "" }, n: 1, ended: !p, go: p ? () => goTo(p) : null, ...more }; };

    async function openPlace(spec) {
      if (show2) dropShow();
      if (past && !spec.history) now();
      spec.x ??= 0; spec.y ??= 0; spec.h ??= 62; spec.items = []; spec.rev = 0;
      chosen = null; inShield = false; outside = false; place = spec; panel = "place"; if (past) past.playing = false;
      step(spec.id, spec.name, () => openPlace(spec));
      whereAmI(); drawLine();
      put(el("h2", { text: spec.name }), el("p", { class: "muted", text: "…" }));
      side.scrollTop = 0;
      await refill(spec);
    }
    async function refill(spec) {
      try { await spec.fill(spec); } catch (e) { if (place === spec) fail(e); }
      if (place === spec) { spec.rev++; whereAmI(); drawLine(); }
    }
    const lines = items => el("ul", { class: "live-feed all" }, items.map(x => { const words = [el("strong", { text: x.name }), x.words && [el("br"), el("span", { class: "muted small", text: x.words })]].flat(2).filter(Boolean); return el("li", { class: x.red ? "red" : x.warn ? "yellow" : null }, x.go ? el("button", { class: "live-link", onclick: x.go }, words) : el("span", null, words)); }));
    const acts3 = (...more) => el("div", { class: "live-acts" }, more, btn("quiet", "back", t("live.toTable"), () => leaveLayer()));
    const said3 = (...parts) => parts.filter(Boolean).join(" · ");

    // One of your things: everybody who touched it.
    const openThing = k => openPlace({ id: "thing " + k, name: things[k].name, icon: things[k].icon, x: things[k].x, y: things[k].y, h: 26, history: true, async fill(spec) {
      const d = await call("things", past ? { days: 1, ago: past.ago, until: past.slot } : { days: 1 });
      if (place !== spec) return;
      const items = d[k].map(v => { const red = v.new || k === "secrets", names = v.names && v.names.length ? v.names : null, did = [v.opened && t("things.opened", { n: num(v.opened) }), v.changed && t("things.changed", { n: num(v.changed) }), v.deleted && t("things.deleted", { n: num(v.deleted) })].filter(Boolean).join(", "), p = onTable(v);
        return { ...progItem(v.id, v.label || v.name, v.image, p ? { go: () => goTo(p), ended: false } : {}), note: names ? secretWords({ secretNames: names, secrets: names.length }, 1) : did, words: said3(names && names.join(", "), did, v.last && t("things.last", { t: when(v.last) }), !p && t("things.ended")), red, colour: red ? "red" : "accent" }; });
      spec.items = around360(items);
      put(el("h2", { text: spec.name }), el("p", { class: "muted small", text: past ? t("line.until", { d: dayWords(past.ago), t: hhmm(past.slot + 1) }) : t("one.thing.help") }),
        items.length ? lines(items) : el("p", { class: "muted", text: t("things.nobody") }),
        d.signals.length > 0 && el("section", { class: "live-part" }, el("h3", { text: t("things.signals") }), signalLines(d.signals)),
        el("p", { class: "muted small", text: t("things.note") }), acts3(btn("", "folderLock", t("one.things.all"), () => intoShield())));
    } });

    // Whom the computer talks to, by company, and which programs do.
    async function companies(days = 1) {
      if (companiesAt && companiesAt.days === days && performance.now() - companiesAt.at < 20000) return companiesAt.d;
      const d = await call("companies", { days });
      companiesAt = { at: performance.now(), days, d };
      return d;
    }
    const noTalks = d => t(!d.on ? "talks.off" : "talks.soon"), firmName = c => c.owner || t("talks.unknown");
    const openCompany = (owner, land) => openPlace({ id: "company " + owner + "|" + land, name: owner || t("talks.unknown"), icon: "globe", ...spot(0, 420), h: 30, async fill(spec) {
      const mine = d => d.companies.find(c => c.owner === owner && c.country === (land || "")) || owner && d.companies.find(c => c.owner === owner);
      let d = await companies(), c = mine(d), days = 1;
      if (!c && d.on) { d = await companies(days = 31); c = mine(d); }
      if (place !== spec) return;
      if (!c) { put(el("h2", { text: spec.name }), el("p", { class: "muted", text: d.on ? t("one.company.none") : noTalks(d) }), acts3(btn("", "globe", t("one.companies.all"), () => openInternet()))); return; }
      const items = c.programs.map(w => { const p = progItem(w.program, w.name, w.image); return { ...p, note: flows(w), words: said3(flows(w), p.ended && t("things.ended")), out: w.sent > 1e5 ? 2 : 1, in: w.received > 1e6 ? 2 : 1 }; });
      spec.items = around360(items);
      put(el("h2", { text: spec.name }), el("p", { class: "muted small", text: said3(country(c.country), t(days === 1 ? "things.days1" : "one.month") + " " + flows(c)) }), c.provider && el("p", { class: "small", text: t("talks.provider") }),
        c.sites.length > 0 && el("p", { class: "small", text: t("one.sites", { list: c.sites.join(", ") }) }),
        el("h3", { text: t("one.company.who") }), lines(items), acts3(btn("", "globe", t("one.companies.all"), () => openInternet())));
    } });
    const openInternet = () => openPlace({ id: "internet", name: t("live.net"), icon: "globe", ...spot(270, 505), h: 30, async fill(spec) {
      const d = await companies();
      if (place !== spec) return;
      const items = d.companies.map(c => ({ id: "c" + c.owner + "|" + c.country, icon: "globe", name: firmName(c), note: flows(c), words: said3(country(c.country), programsWord(c.programs.length), flows(c)), n: 1, in: c.received > c.sent ? 2 : 1, out: c.sent > c.received ? 2 : 1, go: () => openCompany(c.owner, c.country) }));
      spec.items = around360(items);
      put(el("h2", { text: t("one.companies") }), items.length ? [el("p", { class: "muted small", text: t("one.companies.help") }), lines(items)] : el("p", { class: "muted", text: noTalks(d) }), acts3(btn("", "network", t("net.title"), () => intoNetwork())));
    } });

    // The AI tools, and one of them.
    const toolDid = x => t("one.ai.did", { r: num(x.read), c: num(x.changed), d: num(x.deleted) });
    const openAi = () => openPlace({ id: "ai", name: t("nav.ai"), icon: "sparkle", ...spot(300, 290), h: 30, async fill(spec) {
      const d = await call("aiTools", { days: 7 });
      if (place !== spec) return;
      const items = d.tools.map(x => ({ id: x.id, icon: "sparkle", name: x.name, note: x.deleted ? t("things.deleted", { n: num(x.deleted) }) : t("things.changed", { n: num(x.changed) }), words: toolDid(x) + " · ↑ " + kb(x.sent), n: 1, out: x.now ? 2 : 0, red: x.events.some(e => e.severity === 2 && !e.acked), go: () => openTool(x.id) }));
      spec.items = around360(items);
      put(el("h2", { text: spec.name }), items.length ? [el("p", { class: "muted small", text: t("one.ai.help") }), lines(items)] : el("p", { class: "muted", text: t("tools.none") }), acts3(btn("", "list", t("one.asList"), () => show("ai"))));
    } });
    const openTool = id => openPlace({ id: "tool " + id, name: t("nav.ai"), icon: "sparkle", ...spot(300, 290), h: 30, async fill(spec) {
      const x = (await call("aiTools", { days: 7 })).tools.find(x => x.id === id);
      if (place !== spec || !x) return;
      spec.name = x.name;
      const at = trail.find(s => s.key === spec.id); if (at) at.label = x.name;
      const did = f => [f.read && t("one.ai.read", { n: num(f.read) }), f.changed && t("things.changed", { n: num(f.changed) }), f.deleted && t("things.deleted", { n: num(f.deleted) })].filter(Boolean).join(", ");
      const where3 = x.folders.map(f => ({ id: "f" + f.path, icon: f.deleted ? "fileX" : "fileText", name: folderName(f.path), note: did(f), words: said3(f.path, did(f)), n: 1, red: f.personal, colour: f.personal ? "red" : "accent", go: f.personal ? () => openThing("personal") : null }));
      const to = x.to.map(o => ({ id: "o" + o.name + o.country, icon: "globe", name: o.name || t("talks.unknown"), note: "↑ " + kb(o.sent), words: said3(country(o.country), "↑ " + kb(o.sent)), n: 1, out: 2, colour: "out", go: () => openCompany(o.name || "", o.country || "") }));
      const fan = (list3, at) => list3.slice(0, 3).map((x, i, l) => ({ ...x, a: (at + (i - (l.length - 1) / 2) * 38 + 360) % 360, h: 30 }));
      spec.items = [...fan(where3, 180), ...fan(to, 0)];
      put(el("h2", { text: x.name }), el("p", { class: "muted small", text: said3(x.maker, country(x.country), x.local && t("tools.local")) }), el("p", { text: t("one.ai.week", { did: toolDid(x), s: kb(x.sent) }) }),
        x.events.length > 0 && [el("h3", { text: t("one.ai.look") }), signalLines(x.events)],
        el("h3", { text: t("one.ai.where") }), where3.length ? lines(where3) : el("p", { class: "muted", text: t("one.ai.nowhere") }), el("h3", { text: t("one.ai.to") }), to.length ? lines(to) : el("p", { class: "muted", text: t("one.ai.nobody") }),
        x.ran.length > 0 && [el("h3", { text: t("one.ai.ran") }), el("p", { text: x.ran.map(r => r.name + " ×" + num(r.times)).join(" · ") })], acts3(btn("", "sparkle", t("one.ai.all"), () => openAi())));
    } });

    // Under the table: Windows, on which everything stands.
    const GROUPS = { login: "power", task: "history", service: "sliders", deep: "target", background: "eyeOff", settings: "wall" }, groupName = k => t(k === "background" || k === "settings" ? "one.win." + k : "startup.g." + k);
    async function windowsAll() {
      const [d, w] = await Promise.all([call("startup"), call("windows.day")]), g = k => d.items.filter(i => i.group === k);
      return { d, groups: { login: g("login"), task: g("task"), service: g("service"), deep: g("deep"), background: w.activities.filter(a => a.starts + a.sent + a.sentHome + a.reads > 0), settings: d.settings } };
    }
    const openWindows = () => openPlace({ id: "windows", name: "Windows", icon: "app", under: true, async fill(spec) {
      const all = await windowsAll();
      if (place !== spec) return;
      const items = Object.entries(all.groups).filter(([k, r]) => k !== "deep" || r.length).map(([k, r]) => {
        const bad = r.filter(x => x.level === 2).length, odd = r.filter(x => x.level === 1).length, words = String(r.length) + (bad ? " · " + t("one.win.bad", { n: bad }) : odd ? " · " + t("one.win.odd", { n: odd }) : "");
        return { id: k, icon: GROUPS[k], name: groupName(k), note: words, words, n: r.length ? 1 : 0, red: bad > 0, warn: !bad && odd > 0, colour: bad ? "red" : odd ? "yellow" : "accent", go: () => openGroup(k) };
      });
      spec.items = around360(items);
      put(el("h2", { text: t("one.win.title") }), el("p", { class: "muted small", text: t("one.win.help") }), lines(items), acts3(btn("", "list", t("one.asList"), () => show("startup"))));
    } });
    const openGroup = k => openPlace({ id: "win " + k, name: groupName(k), icon: GROUPS[k], under: true, async fill(spec) {
      const all = await windowsAll();
      if (place !== spec) return;
      const rows = [...all.groups[k]].sort((a, b) => (b.level || 0) - (a.level || 0) || !!a.windows - !!b.windows);
      const items = rows.map((x, i) => k === "background" ? { id: k + i, icon: "app", name: t("win.k." + x.id), note: x.sent ? "↑ " + kb(x.sent) : "", words: activityLine(x), n: 1, go: () => openActivity(x) }
        : { id: k + i, icon: x.level === 2 ? "shieldOff" : k === "settings" ? "sliders" : "power", name: x.name.split("\\").pop(), note: k === "settings" ? t("startup.g." + x.group) : x.on === false ? t("startup.off") : x.windows ? "Windows" : x.signer || t("startup.unsigned"), words: k === "settings" ? said3(t("startup.g." + x.group), x.value) : x.command || x.value,
          n: x.on === false ? 0 : 1, red: x.level === 2, warn: x.level === 1, colour: x.level === 2 ? "red" : x.level === 1 ? "yellow" : "accent", go: () => k === "settings" ? openSetting(x) : openStartItem(x, all.d) });
      spec.items = around360(items);
      put(el("h2", { text: spec.name }), el("p", { class: "muted small", text: t(items.length ? "one.win.first" : "one.win.none") }), lines(items.slice(0, 60)), items.length > 60 && btn("quiet", "list", t("live.all", { n: items.length }), () => show("startup")), acts3(btn("", "app", t("one.win.all"), () => openWindows())));
    } });

    // --- Signals: they live in the time ---
    const slotOf = d => Math.floor((d.getHours() * 60 + d.getMinutes()) / 5), agoOf = d => Math.round((dayAt(0) - new Date(new Date(d).setHours(12, 0, 0, 0))) / 864e5);
    function toSignal(s) {
      const at = new Date(s.ts), ago = agoOf(at), slot = slotOf(at);
      if (ago > 7 || ago === 0 && slot >= slotNow()) return openSignal(s.id); // too long ago, or right now
      if (chosen || place || inShield || outside || show2) toTable();
      travel(ago, slot, false);
    }
    const signalLines = list3 => el("ul", { class: "live-feed all" }, list3.map(s => el("li", { class: sevClass(s) }, el("button", { class: "live-link", onclick: () => openSignal(s.id) }, s.title), el("span", { class: "muted small" }, when(s.ts), agoOf(s.ts) <= 7 && [" · ", el("button", { class: "live-link small", text: t("one.moment"), onclick: () => toSignal(s) })]))));
    function toTable() { if (show2) endShow(); else if (past) now(); if (chosen || place || inShield || outside) choose(null); }
    async function openToday() {
      toTable();
      panel = "today";
      let rows;
      try { rows = await call("signals", { limit: 60, min: 1 }); } catch (e) { return fail(e); }
      if (panel !== "today") return;
      drawDay();
      const fresh = rows.filter(s => !s.acked), old = rows.filter(s => s.acked).slice(0, 12), s = status, ill = s && (!s.watching || s.problems && s.problems.length);
      put(el("h2", { text: t(fresh.length ? "one.today.wait" : "one.today.calm") }), ill && el("button", { class: "live-link small", text: t(s.watching ? "status.problems" : "card.watch.off") + " ›", onclick: () => show("overview") }),
        s && s.learning && el("p", { class: "muted small", text: t("status.learning", { d: day(s.learningUntil) }) }),
        fresh.length > 0 && el("div", { class: "today-list" }, signalList(fresh)), el("h3", { text: t("live.day") }), today, old.length > 0 && [el("h3", { text: t("one.today.seen") }), signalLines(old)],
        el("div", { class: "live-acts" }, btn("quiet", "list", t("one.signals.all"), () => show("signals")), btn("quiet", "fileText", t("one.overview"), () => show("overview")), btn("quiet", "check", t("act.close"), () => { panel = ""; shownAlert = 0; feedPanel(); })));
      side.scrollTop = 0;
    }
    const dots = el("div", { class: "line-dots" });
    track.parentNode.append(dots);
    function drawDots(d, ago) {
      const names = chosen && d && new Set(programOf(d, chosen).map(p => (p.image || p.id).toLowerCase())), all = (d ? d.signals : []).filter(s => !names || names.has((s.image || "").toLowerCase()));
      // One dot for each piece of time, the strongest signal gives its colour.
      const bySlot = new Map();
      for (const s of all) { const b = bySlot.get(s.slot); if (!b) bySlot.set(s.slot, { ...s, n: 1 }); else { b.n++; if (s.severity > b.severity) Object.assign(b, { severity: s.severity, title: s.title }); } }
      const list3 = [...bySlot.values()].sort((a, b) => a.slot - b.slot), k = ago + JSON.stringify(list3.map(s => [s.slot, s.severity, s.n]));
      if (k === dotsKey) return;
      dotsKey = k;
      dots.replaceChildren(...list3.map(s => { const words = hhmm(s.slot) + " · " + s.title + (s.n > 1 ? " +" + (s.n - 1) : ""), b = el("button", { class: s.severity === 2 ? "red" : "yellow", title: words, "aria-label": words, onclick: () => { if (ago === 0 && s.slot >= slotNow() - 1) openToday(); else travel(ago, s.slot, false); } }); b.style.left = (s.slot + .5) / 288 * 100 + "%"; return b; }));
    }

    // --- Farther away in the time: a month, a year ---
    const scale = el("div", { class: "live-scale", role: "group", "aria-label": t("one.scale") }, ["day", "month", "year"].map(k => el("button", { "data-k": k, text: t("one.scale." + k), onclick: () => { if (k !== "day") openFar(k); else if (place && place.far) choose(null); } })));
    const farBox = el("div", { class: "live-far" });
    line.insertBefore(scale, dayBack.parentNode); line.append(farBox);
    const openFar = k => { farPick = null; return openPlace({ id: "far " + k, name: t("one.far." + k), icon: "history", far: k, async fill(spec) {
      const pick = farPick, d = await call("traffic", { days: k === "month" ? 30 : 365, ...(pick ? { only: pick } : {}) });
      if (place !== spec || pick !== farPick) return;
      const x = d.days.find(x => x.day === pick), sum = f => d.days.reduce((s, x) => s + (x[f] || 0), 0);
      const label = x => k === "month" ? new Date(x.day + "T12:00:00").toLocaleDateString(locale, { day: "numeric", month: "long" }) : new Date(x.day.slice(0, 7) + "-15T12:00:00").toLocaleDateString(locale, { month: "long", year: "numeric" });
      const items = d.programs.filter(p => p.sent + p.received > 0).sort((a, b) => b.sent + b.received - a.sent - a.received).map((p, i) => { const one = progItem(p.program, p.name, p.image); return { ...one, note: flows(p), words: said3(flows(p), one.ended && t("things.ended")), in: 1 + (i < 2), out: 1 }; });
      spec.items = around360(items);
      const most = Math.max(1, ...d.days.map(x => x.sent + x.received));
      const old = farBox.contains(document.activeElement);
      farBox.replaceChildren(...d.days.map(x => { const bar = el("i"), b = el("button", { class: x.day === pick ? "on" : null, title: label(x) + " · " + flows(x), "aria-label": label(x) + ", " + flows(x), "aria-pressed": x.day === pick ? "true" : "false", onclick: () => { farPick = farPick === x.day ? null : x.day; refill(spec); } }, bar); bar.style.height = Math.max(4, 100 * (x.sent + x.received) / most) + "%"; return b; }));
      if (old) farBox.querySelector(".on")?.focus();
      const back3 = x && k === "month" ? agoOf(x.day + "T12:00:00") : 99;
      put(el("h2", { text: x ? label(x) : spec.name }), el("p", { class: "muted small", text: t("one.far.all", { s: flows(x || { sent: sum("sent"), received: sum("received") }) }) + (x ? "" : " " + t("one.far.help")) }), el("h3", { text: t("one.far.who") }), lines(items.slice(0, 60)),
        acts3(back3 <= 7 && btn("primary", "history", t("one.far.enter"), () => { choose(null); if (back3 > 0) travel(back3, 144, false); }), btn("", "list", t("one.asList"), () => { Object.assign(trafficOpts, { days: k === "month" ? 30 : 365, program: null }); show("traffic"); })));
    } }); };

    // For the search above the picture.
    Home.ringsOf = parts => { const list = table(), was = list.map(n => n.p.load); list.forEach((n, i) => n.p.load = parts[i] || 0); rings(); const seen = list.map(n => n.el.querySelector(".cpu-n").hidden ? "" : n.el.querySelector(".cpu-n").textContent); list.forEach((n, i) => n.p.load = was[i]); rings(); return seen; }; // for the page check
    Home.doors = { programs: () => everybody, program: goTo, companies, company: openCompany, internet: openInternet, thing: openThing, folder: openFolder, shield: intoShield, ai: openAi, tool: openTool, windows: openWindows, group: openGroup, windowsAll, today: openToday, far: openFar, everyone: () => { toTable(); everyone(); }, table: toTable,
      network: async id => { await intoNetwork(); if (id) showDevice(id); }, from: () => { from = { x: W / 2, y: -60 }; } };
    title.tabIndex = 0; title.setAttribute("role", "button"); title.addEventListener("click", () => openToday()); title.addEventListener("keydown", e => { if (e.key === "Enter") openToday(); });

    // --- Starting and stopping ---
    const watch = new ResizeObserver(size);
    watch.observe(stage);
    const dark = matchMedia("(prefers-color-scheme: dark)");
    const repaint = () => { colours(); drawLine(); };
    dark.addEventListener("change", repaint);
    // Not drawn while it is scrolled away.
    const inView = new IntersectionObserver(x => { seen = x[x.length - 1].isIntersecting; });
    inView.observe(stage);
    // The mouse turns the table a little; dragging turns it as far as you like.
    stage.addEventListener("pointerdown", e => { if (e.button || e.target.closest(".live-top, .live-player, .live-line")) return; grab = { x: e.clientX, y: e.clientY, turned, tilt }; moved = false; });
    stage.addEventListener("pointermove", e => { if (grab || e.pointerType !== "mouse" || e.target.closest("button")) return; const b = stage.getBoundingClientRect(); look = { x: 1 - (e.clientX - b.left) / b.width * 2, y: (e.clientY - b.top) / b.height * 2 - 1 }; });
    for (const e of ["pointermove", "pointerdown", "wheel", "keydown", "click"]) root.addEventListener(e, () => { lively = performance.now(); }, { passive: true });
    stage.addEventListener("pointerleave", () => { look = { x: 0, y: 0 }; });
    const pull = e => {
      if (!grab) return;
      const dx = e.clientX - grab.x, dy = e.clientY - grab.y;
      if (!moved && Math.hypot(dx, dy) > 6) { moved = true; stage.classList.add("drag"); }
      if (moved) { turned = grab.turned - dx * .3; tilt = clamp(grab.tilt + dy * .003, -.42, .42); }
    }, drop = () => { if (!grab) return; grab = null; stage.classList.remove("drag"); setTimeout(() => { moved = false; }); };
    // Escape goes one step back, unless something lies over the page.
    const escape = e => { if (e.key !== "Escape" || Sheet.open || !(chosen || past || show2 || inShield || outside || place) || !document.getElementById("drawer").hidden || document.querySelector(".modal") || e.target.matches?.("input[type=text], input[type=search]")) return; leaveLayer(); };
    window.addEventListener("pointermove", pull); window.addEventListener("pointerup", drop); window.addEventListener("pointercancel", drop); document.addEventListener("keydown", escape, true);
    const timer = setInterval(() => { if (!root.isConnected) close(); else if (!document.hidden && Home.shown) poll(); }, 2000);
    function close() {
      if (closed) return;
      closed = true;
      clearInterval(timer); watch.disconnect(); inView.disconnect(); window.removeEventListener("pointermove", pull); window.removeEventListener("pointerup", drop); window.removeEventListener("pointercancel", drop); document.removeEventListener("keydown", escape, true); dark.removeEventListener("change", repaint);
      if (Home.now === page) Home.now = null;
    }
    const page = { root, close, again: playAgain, refresh: async () => { headline(); lookAtSites(); lookAtGuards(); if (inShield) { thingsShown = ""; loadThings(); } await poll(true); } };
    this.now?.close();
    this.now = page;
    colours(); size(); headline(); whereAmI(); drawLine();
    requestAnimationFrame(frame);
    page.ready = poll(true);
    return page;
  },
};
