"use strict";
// The look with a menu: every page has its place on the left, and the start page is one of them.

const Menu = {
  begin() {
    const pics = { status: "status", signals: "bell", programs: "app", ai: "sparkle", traffic: "swap", load: "target", devices: "network", startup: "power", settings: "sliders" };
    const get = id => document.getElementById(id);
    document.querySelectorAll("#nav button").forEach(b => b.prepend(icon(pics[b.dataset.view])));
    get("nav").addEventListener("click", e => { const b = e.target.closest("button[data-view]"); if (b) show(b.dataset.view); });
    get("ask-open").prepend(icon("sparkle")); get("ask-open").addEventListener("click", () => openAsk());
    get("find").addEventListener("submit", e => { e.preventDefault(); startSearch(get("find-q").value); });
    // Ctrl+F or "/" jumps to the search box, as in most programs.
    document.addEventListener("keydown", e => {
      const typing = /^(INPUT|TEXTAREA|SELECT)$/.test(document.activeElement?.tagName || "");
      if ((e.ctrlKey && e.key.toLowerCase() === "f") || (e.key === "/" && !typing)) { e.preventDefault(); get("find-q").focus(); }
    });
  },
  show(name, opts) {
    current = name;
    document.querySelectorAll("#nav button").forEach(b => b.classList.toggle("on", b.dataset.view === name));
    // Every opening gets a place of its own. Pressed twice quickly, or on the way to another page, the older one
    // is still waiting for the guard: it then draws in a place that is no longer on the screen.
    const box = document.getElementById("view"), page = el("div");
    box.replaceChildren(page);
    box.className = "v-" + name;
    if (!opts || !opts.again) listBox().scrollTop = 0;
    if (name === "search") document.getElementById("find-q").value = (opts && opts.q || "").trim();
    return views[name](page, opts || {}).catch(fail);
  },
  refresh(fromGuard) {
    // Screens that only list things are refreshed in place; Settings would lose what you are doing.
    const rest = document.querySelector(".status-rest");
    if (fromGuard && current === "status" && Home.now && status && rest) { Home.now.refresh(); statusRest(rest).catch(fail); }
    else if (fromGuard && (current === "status" || current === "signals")) show(current, signalOpts);
  },
};

// The living start page of this look: the shield in the middle, the busiest programs around it, the internet beyond them.
const Board = {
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

  open(box) {
    const move = this.move;
    const canvas = el("canvas", { "aria-hidden": "true" }), cx = canvas.getContext("2d");
    const face = shield("ok"), centre = el("button", { class: "live-shield", "aria-label": t("live.shield"), onclick: () => everyone() }, face);
    const key = (cls, text) => el("div", null, el("i", { class: cls }), text);
    const stage = el("div", { class: "live-stage" }, canvas, centre,
      el("div", { class: "live-key" }, key("files", t("live.key.files")), key("in", t("live.key.in")), key("out", t("live.key.out")), key("hot", t("live.key.hot"))));
    const side = el("aside", { class: "live-side" });
    const title = el("h1", { "aria-live": "polite" }), sub = el("p", { class: "muted" }), learn = el("p", { class: "muted small" });
    const bars = el("div", { class: "live-bars" }), today = el("div", { class: "live-today" });
    const root = el("div", { class: "live move-" + move },
      el("div", { class: "live-head" }, title, sub, learn),
      el("div", { class: "live-main" }, stage, side),
      el("section", { class: "live-day" }, el("h2", { text: t("live.day") }), today, el("p", { class: "muted small live-hours", text: t("live.day.help") }), bars));
    box.append(root);

    let W = 0, H = 0, C = { x: 0, y: 0 }, mouse = null, time = 0, ink = {};
    let nodes = [], dots = [], waves = [], sparks = [], tilt = { x: 0, y: 0 };
    let hover = null, chosen = null, panel = "feed", past = null, alerts = [], waits = {}, dayData = null, hours = [], total = 0, lastId = 0, feed = [], hushed = 0;
    let state = "ok", alarmAt = -99, polls = 0, polledAt = 0, closed = false;

    // --- The picture ---
    const colours = () => { const s = getComputedStyle(document.documentElement); for (const n of ["in", "out", "red", "yellow", "green", "line", "muted", "accent"]) ink[n] = s.getPropertyValue("--" + n).trim(); };
    // The orbits: as many as the programs need. With more of them everything gets smaller, as if seen from further away.
    let plan = { rings: [{ rx: 1, ry: 1, cap: 8 }], scale: 1, room: 8 }, phase = [-2.2, -1.7, -2.5, -2], turn = 1;
    function planFor(count) {
      const base = Math.max(.82, Math.min(1.6, W / 850, H / 470)), most = { x: W / 2 - 62 * base, y: H / 2 - 52 * base };
      let best = null;
      for (let r = 1; r <= 4; r++) {
        const scale = Math.max(.78, base * [1, .88, .78, .7][r - 1]), inner = [.74, .5, .4, .34][r - 1], rings = [];
        for (let i = 0; i < r; i++) {
          const k = r === 1 ? inner : inner + (.93 - inner) * i / (r - 1), ry = most.y * k, rx = Math.min(most.x * k, ry * 2.3);
          rings.push({ rx, ry, cap: Math.max(3, Math.floor(Math.PI * (rx + ry) / (128 * scale))) });
        }
        // Circles too close to one another, or to the shield, would lie on top of each other.
        if (best && (rings[0].ry < 100 * scale || rings[1].ry - rings[0].ry < 74 * scale)) break;
        if (r === 1) rings[0].cap = Math.min(rings[0].cap, 9);
        best = { rings, scale, room: rings.reduce((s, x) => s + x.cap, 0) };
        if (best.room >= count) break;
      }
      return best;
    }
    let seen = [], dpr = 1;
    const orbit = i => seen[i] || plan.rings[i];
    const angleOf = n => phase[n.ring] + n.slot;
    const on = (a, rx, ry) => ({ x: C.x + Math.cos(a) * rx, y: C.y + Math.sin(a) * ry });
    const homeOf = n => { const o = orbit(n.ring), p = on(angleOf(n), o.rx, o.ry); if (move === "full") { p.x += Math.sin(time * .5 + n.seed) * 4; p.y += Math.cos(time * .6 + n.seed * 2) * 4; } p.y -= 8; return p; };
    const edge = () => { const o = orbit(plan.rings.length - 1); return { rx: o.rx + 74 * plan.scale, ry: o.ry + 62 * plan.scale }; };
    const outside = n => { const e = edge(); return on(angleOf(n), e.rx * 1.12, e.ry * 1.12); };
    const wave = (c, at, big) => { if (move !== "none") waves.push({ c, x: at ? at.x : C.x, y: at ? at.y : C.y, big: big || 1, t: 0 }); };
    const burst = (x, y, c, n) => { if (move !== "none") for (let i = 0; i < n; i++) { const a = Math.random() * 6.28, v = 40 + Math.random() * 190; sparks.push({ x, y, vx: Math.cos(a) * v, vy: Math.sin(a) * v, t: 0, c }); } };

    function size() {
      const r = stage.getBoundingClientRect();
      if (!r.width) return;
      const first = !W;
      dpr = Math.min(devicePixelRatio || 1, 2);
      W = r.width; H = r.height; C = { x: W / 2, y: H / 2 - 6 };
      canvas.width = Math.round(W * dpr); canvas.height = Math.round(H * dpr);
      arrange();
      if (first || move === "none") for (const n of nodes) Object.assign(n, homeOf(n));
    }

    // The busiest go nearest to the shield. Within an orbit everyone keeps the order they already have.
    let ranks = new Map();
    function arrange() {
      if (!W) return;
      plan = planFor(nodes.length);
      const byRank = [...nodes].sort((a, b) => (b.level ? 1 : 0) - (a.level ? 1 : 0) || (ranks.get(a.id) ?? 99) - (ranks.get(b.id) ?? 99));
      let at = 0;
      plan.rings.forEach((o, r) => {
        const lastRing = r === plan.rings.length - 1;
        // Shared out evenly, so that no orbit is packed while the next holds a single one.
        const share = lastRing ? byRank.length - at : Math.min(o.cap, Math.ceil(nodes.length * o.cap / plan.room));
        const here = byRank.slice(at, at + share);
        at += share;
        const turnOf = n => { const a = n.x == null ? 9 : Math.atan2((n.y + 8 - C.y) / o.ry, (n.x - C.x) / o.rx) - phase[r]; return ((a % 6.2832) + 6.2832) % 6.2832; };
        here.map(n => ({ n, a: turnOf(n) })).sort((x, y) => x.a - y.a).forEach((x, i) => { x.n.ring = r; x.n.slot = i * 6.2832 / Math.max(here.length, r ? 3 : 5); });
      });
    }

    // Two different programs may have the same file name; then the guard says how to tell them apart.
    function name(n) {
      const text = n.p.label || n.p.name.replace(/\.exe$/i, ""), span = n.el.querySelector("span");
      if (span.textContent === text) return;
      span.textContent = text;
    }

    function add(p, ghost) {
      const n = { id: p.id, p, ghost, ring: 0, slot: 0, size: .4, seed: Math.random() * 9, vx: 0, vy: 0, in: 0, out: 0, files: 0, debt: {} };
      const picture = el("div", { class: "face" }, icon(p.id === "windows" ? "app" : "terminal"));
      n.el = el("button", { class: "live-node", "aria-describedby": "live-tip" }, picture, el("span"), el("b", { class: "count", hidden: "" }));
      name(n);
      if (p.id !== "windows") Board.icon(p.image).then(src => { if (src) picture.replaceChildren(el("img", { src, alt: "", draggable: "false" })); });
      const e = n.el;
      e.addEventListener("pointerenter", () => { hover = n; showTip(n); });
      e.addEventListener("pointerleave", () => { if (hover === n) hover = null; hideTip(n); });
      e.addEventListener("focus", () => { hover = n; showTip(n); });
      e.addEventListener("blur", () => { if (hover === n) hover = null; hideTip(n); });
      e.addEventListener("keydown", ev => { if (ev.key === "Escape") hideTip(n); });
      e.addEventListener("pointerdown", ev => { n.grab = { x: ev.clientX, y: ev.clientY, moved: false }; e.setPointerCapture(ev.pointerId); });
      e.addEventListener("pointermove", ev => {
        if (!n.grab) return;
        if (Math.hypot(ev.clientX - n.grab.x, ev.clientY - n.grab.y) > 5) { n.grab.moved = true; hideTip(n); }
        if (n.grab.moved) { const r = stage.getBoundingClientRect(); n.pull = { x: ev.clientX - r.left, y: ev.clientY - r.top }; }
      });
      const drop = () => { n.dragged = !!(n.grab && n.grab.moved); n.grab = n.pull = null; };
      e.addEventListener("pointerup", drop);
      e.addEventListener("pointercancel", drop);
      e.addEventListener("click", () => { if (n.dragged) { n.dragged = false; return; } hideTip(n); choose(chosen === n ? null : n); });
      nodes.push(n);
      arrange();
      Object.assign(n, W && move !== "none" ? outside(n) : homeOf(n));
      stage.append(e);
      return n;
    }
    function remove(n) {
      nodes = nodes.filter(x => x !== n);
      n.el.remove();
      if (hover === n) hover = null;
      hideTip(n);
      if (chosen === n) { chosen = null; if (panel === "program") feedPanel(); }
      arrange();
    }

    // --- The card next to the program you point at ---
    // The panel on the right stays as it is: its buttons must not go away while the mouse is on its way to them.
    const tip = el("div", { class: "live-tip", id: "live-tip", role: "tooltip", hidden: "" });
    stage.append(tip);
    let tipOf = null, tipTimer = 0;
    function placeTip() {
      const w = tip.offsetWidth, h = tip.offsetHeight, side = 40 * tipOf.size + 10;
      const x = tipOf.x + side + w <= W - 8 ? tipOf.x + side : tipOf.x - side - w;
      tip.style.transform = `translate(${Math.round(Math.max(8, Math.min(W - w - 8, x)))}px,${Math.round(Math.max(8, Math.min(H - h - 8, tipOf.y - h / 2)))}px)`;
    }
    function hideTip(n) {
      if (tipOf !== n) return;
      clearTimeout(tipTimer);
      tipOf = null; tip.hidden = true;
    }
    function showTip(n) {
      if (tipOf) hideTip(tipOf);
      if (past || chosen === n) return; // the panel shows that one already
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

    function line(a, b, c, alpha, w, dash) {
      cx.globalAlpha = alpha; cx.strokeStyle = c; cx.lineWidth = w; cx.setLineDash(dash || []);
      cx.beginPath(); cx.moveTo(a.x, a.y); cx.lineTo(b.x, b.y); cx.stroke(); cx.setLineDash([]);
    }
    function flow(n, a, b, rate, c, dt, r) {
      if (move === "none" || rate <= 0 || dots.length > 260) return;
      const k = c + (a === n);
      n.debt[k] = (n.debt[k] || 0) + rate * dt * (move === "less" ? .35 : 1);
      while (n.debt[k] > 1) {
        n.debt[k]--;
        dots.push({ n, out: a !== C && b !== C, from: a === n, c, r: r || 2.2, t: 0, s: .55 + Math.random() * .3, bend: (Math.random() - .5) * 26 });
      }
    }

    function draw(dt) {
      time += dt;
      const near = move === "none" ? 1 : Math.min(1, dt * 9), d = dpr;
      // The window went to a screen with another scale: the canvas has to follow, or it slips away from the programs.
      if (Math.min(devicePixelRatio || 1, 2) !== dpr) return size();
      // The orbits move to their new size together with the programs on them.
      plan.rings.forEach((o, i) => { const s = seen[i] || (seen[i] = { rx: o.rx, ry: o.ry }); s.rx += (o.rx - s.rx) * near; s.ry += (o.ry - s.ry) * near; });
      seen.length = plan.rings.length;
      cx.setTransform(d, 0, 0, d, 0, 0);
      cx.clearRect(0, 0, W, H);
      centre.style.transform = `translate(${C.x}px,${C.y}px) scale(${Math.max(.75, plan.scale)})`;
      const focus = hover || chosen;
      // They go round like planets, the outer ones slower. They wait while you point at one, or it could not be pressed.
      turn += ((move !== "full" || focus || past ? 0 : mouse ? .25 : 1) - turn) * Math.min(1, dt * 4);
      for (let i = 0; i < phase.length; i++) phase[i] = (phase[i] + dt * turn * .045 / (1 + i * .55)) % 6.2832;
      cx.strokeStyle = ink.line; cx.lineWidth = 1; cx.globalAlpha = .9;
      for (const o of seen) {
        cx.beginPath(); cx.ellipse(C.x, C.y, o.rx, o.ry, 0, 0, 7); cx.stroke();
      }
      const far = edge();
      cx.globalAlpha = .55; cx.setLineDash([3, 7]);
      cx.beginPath(); cx.ellipse(C.x, C.y, far.rx, far.ry, 0, 0, 7); cx.stroke(); cx.setLineDash([]);
      for (const n of nodes) {
        const to = n.pull || homeOf(n);
        if (move === "none") { n.x = to.x; n.y = to.y; }
        else {
          const k = n.pull ? 380 : 70, d = n.pull ? 30 : 9;
          for (let left = dt; left > 0; left -= .02) {
            const h = Math.min(.02, left);
            n.vx += ((to.x - n.x) * k - n.vx * d) * h; n.vy += ((to.y - n.y) * k - n.vy * d) * h;
            n.x += n.vx * h; n.y += n.vy * h;
          }
        }
        const want = plan.scale * (n.level ? 1.12 : 1);
        n.size = move === "none" ? want : n.size + (want - n.size) * Math.min(1, dt * 5);
        n.el.style.transform = `translate(${n.x}px,${n.y}px) scale(${n.size})`;
        n.el.classList.toggle("dim", !!focus && focus !== n);
        n.el.classList.toggle("on", chosen === n);
        const far = outside(n), dim = focus && focus !== n ? .25 : 1, hot = n.level === "red", cut = n.p.blocked != null;
        const talks = !cut && (n.p.sent + n.p.received > 0 || n.out > 0), reads = n.p.personal + n.p.secrets > 0;
        if (talks) line(n, far, hot ? ink.red : ink.muted, (focus === n || hot ? .55 : .16) * dim, hot ? 2.5 : 1.2);
        if (cut) {
          const m = { x: (n.x + far.x) / 2, y: (n.y + far.y) / 2 };
          line(n, m, ink.muted, .3, 1.2, [4, 5]);
          line({ x: m.x - 6, y: m.y - 6 }, { x: m.x + 6, y: m.y + 6 }, ink.red, 1, 2.5);
          line({ x: m.x + 6, y: m.y - 6 }, { x: m.x - 6, y: m.y + 6 }, ink.red, 1, 2.5);
        }
        if (reads) line(C, n, hot ? ink.red : ink.accent, (hot || focus === n ? .55 : .2) * dim, hot ? 2 : 1.2, [2, 6]);
        if (!cut) { flow(n, far, n, n.in, ink["in"], dt); flow(n, n, far, n.out, hot ? ink.red : ink["out"], dt, hot ? 3 : 0); }
        flow(n, C, n, n.files, hot ? ink.red : ink.accent, dt);
      }
      dots = dots.filter(d => (d.t += dt * d.s) < 1 && nodes.includes(d.n));
      for (const d of dots) {
        const other = d.out ? outside(d.n) : C, a = d.from ? d.n : other, b = d.from ? other : d.n;
        const dx = b.x - a.x, dy = b.y - a.y, l = Math.hypot(dx, dy) || 1, k = Math.sin(d.t * Math.PI);
        cx.globalAlpha = k * (focus && focus !== d.n ? .12 : .95); cx.fillStyle = d.c;
        cx.beginPath(); cx.arc(a.x + dx * d.t - dy / l * k * d.bend, a.y + dy * d.t + dx / l * k * d.bend, d.r, 0, 7); cx.fill();
      }
      waves = waves.filter(w => (w.t += dt * .75) < 1);
      for (const w of waves) { cx.globalAlpha = (1 - w.t) * .6; cx.strokeStyle = w.c; cx.lineWidth = 3 * (1 - w.t) + .5; cx.beginPath(); cx.arc(w.x, w.y, (50 + w.t * 330) * w.big, 0, 7); cx.stroke(); }
      sparks = sparks.filter(s => (s.t += dt * 1.3) < 1);
      for (const s of sparks) { s.x += s.vx * dt; s.y += s.vy * dt; s.vx *= .96; s.vy *= .96; cx.globalAlpha = 1 - s.t; cx.fillStyle = s.c; cx.fillRect(s.x - 1.8, s.y - 1.8, 3.6, 3.6); }
      cx.globalAlpha = 1;
      if (tipOf && !tip.hidden) placeTip();
      if (move === "none") return;
      // The shield turns towards the danger, otherwise towards the mouse.
      const look = nodes.find(n => n.level === "red") || mouse || C, soon = Math.min(1, dt * 7);
      tilt.x += (Math.max(-1, Math.min(1, (look.x - C.x) / 260)) - tilt.x) * soon;
      tilt.y += (Math.max(-1, Math.min(1, (look.y - C.y) / 200)) - tilt.y) * soon;
      const fast = state === "red" && time - alarmAt < 8;
      face.style.transform = `rotateY(${tilt.x * 26}deg) rotateX(${-tilt.y * 22}deg) scale(${1 + Math.sin(time * (fast ? 6 : 1.6)) * (fast ? .035 : .018)})`;
    }

    let last = 0, lively = 0;
    function frame(ms) {
      if (closed) return;
      if (!root.isConnected) return close();
      requestAnimationFrame(frame);
      // Smooth while you touch it; a calmer pace the rest of the time costs the computer half as much.
      const touched = ms - lively < 2500;
      const rest = move === "none" ? 250 : move === "less" ? 45 : !document.hasFocus() ? 40 : touched ? 15 : 30;
      if (document.hidden || !Board.shown || ms - last < rest) return;
      // A long pause is made up in small steps, or the springs would overshoot; after a real break it just goes on.
      const dt = Math.min(.1, (ms - last) / 1000);
      last = ms;
      if (W) draw(dt);
    }

    // --- What the guard says ---
    const pace = (bytes, seconds) => bytes > 0 ? Math.min(8, .5 + Math.log2(1 + bytes / seconds / 1500) * .6) : 0;

    function take(d, seconds) {
      total = d.total;
      ranks = new Map(d.programs.map((p, i) => [p.id, i]));
      const room = W ? planFor(99).room : 8;
      const byId = new Map(d.programs.map(p => [p.id, p]));
      for (const n of [...nodes]) if (!n.ghost && !byId.has(n.id)) remove(n);
      const wanted = new Set(d.programs.filter((p, i) => i < room || p.blocked != null || waitOf(p)).map(p => p.id));
      for (const n of nodes) {
        const p = byId.get(n.id);
        if (!p) continue;
        const got = p.received - n.p.received, sent = p.sent - n.p.sent, files = p.personal + p.secrets - n.p.personal - n.p.secrets;
        n.in = pace(got, seconds); n.out = pace(sent, seconds); n.files = files > 0 ? Math.min(8, files) : 0;
        n.newIn = (n.newIn || 0) + Math.max(0, got); n.newOut = (n.newOut || 0) + Math.max(0, sent); n.newFiles = (n.newFiles || 0) + Math.max(0, files);
        if (p.blocked != null && n.p.blocked == null) { const f = outside(n); burst((n.x + f.x) / 2, (n.y + f.y) / 2, ink["out"], 26); }
        n.p = p;
        name(n);
        n.el.classList.toggle("cut", p.blocked != null);
      }
      // The quietest gives way only to one that is really busier, and never one you are looking at.
      const have = () => nodes.filter(n => !n.ghost);
      for (const p of d.programs) {
        if (!wanted.has(p.id) || nodes.some(n => n.id === p.id)) continue;
        if (have().length >= room) {
          const out = [...have()].reverse().find(n => !wanted.has(n.id) && n !== chosen && n !== hover && !n.level && !n.pull);
          if (!out) continue;
          remove(out);
        }
        add(p);
      }
      level();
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
      if (past) return;
      for (const n of nodes) {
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
      if (past) return;
      root.classList.toggle("is-red", state === "red"); root.classList.toggle("is-yellow", state === "yellow");
      title.textContent = n === 0 ? t("status.ok") : n === 1 ? t("status.attention1") : t("status.attention", { n });
      withUsual(sub, t("live.watching", { n: total }) + " " + (s ? t("status.since", { t: when(s.since) }) : ""));
      learn.textContent = s && s.learning ? t("status.learning", { d: day(s.learningUntil) }) : "";
      learn.hidden = !learn.textContent;
      if (was !== state || !face.dataset.state) {
        face.dataset.state = state;
        face.innerHTML = shield(state).innerHTML;
        if (state !== "ok" && was !== state) { alarmAt = time; wave(ink[state]); }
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
        if (d.alerts) { alerts = d.alerts; hours = await call("hours"); waits = d.waits || {}; dayData = d.day; }
        take(d, seconds);
        if (d.alerts) { headline(); drawHours(); drawDay(); if (panel === "program" && chosen) waiting(chosen); }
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
      const busy = nodes.filter(n => !n.ghost).map(n => ({ n, v: (n.newIn || 0) + (n.newOut || 0) + (n.newFiles || 0) * 50000 })).filter(x => x.v > 20000).sort((a, b) => b.v - a.v)[0];
      if (busy) {
        const n = busy.n, parts = [];
        if (n.newIn > 1024) parts.push(t("live.got", { s: kb(n.newIn) }));
        if (n.newOut > 1024) parts.push(t("live.sent", { s: kb(n.newOut) }));
        if (n.newFiles) parts.push(t("live.opened", { n: n.newFiles }));
        if (parts.length) {
          feed = [{ at: new Date(), who: n.p.label || n.p.name, text: parts.join(", ") + "." }, ...feed.filter(f => f.id || f.who !== (n.p.label || n.p.name))].slice(0, 14);
          wave(ink.accent, n, .28);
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
      chosen = n;
      if (past) return;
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
        talks.replaceChildren(...[el("h3", { text: t("talks.today") }), ...talksList(d, 4),
          d.owners.length > 0 && p.keys.length === 1 && el("button", { class: "live-link small", text: t("talks.all"), onclick: () => { Object.assign(trafficOpts, { days: 1, home: false, program: p.keys[0] }); show("traffic"); } })].filter(Boolean));
      }).catch(() => {});
      call("asks", { keys: p.keys }).then(d => {
        const today = d.flatMap(x => x.items).filter(i => i.today > 0);
        if (today.length) guards.parentNode.append(el("dt", { text: t("asks.today") }), el("dd", null, today.map(i => el("div", { text: t("asks." + i.what) + ": " + askTimes(i.today) }))));
      }).catch(() => {});
      call("touched", { id: p.id }).then(d => {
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

    function everyone() {
      if (past) return now();
      wave(ink[state === "ok" ? "green" : state]);
      chosen = null; panel = "everyone";
      put(el("h2", { text: t("live.everyone") }), el("ul", { class: "live-feed all" }, nodes.map(n => el("li", null,
        el("button", { class: "live-link", onclick: () => choose(n) }, el("strong", { text: n.p.label || n.p.name }), el("br"),
          el("span", { class: "muted small", text: n.p.blocked != null ? t("live.net.off") : t("live.since", { a: kb(n.p.received), b: kb(n.p.sent) }) }))))),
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

    let hoursKey = "";
    function drawHours() {
      const h0 = new Date().getHours(), k = JSON.stringify(hours) + h0 + (past ? past.h : "");
      if (k === hoursKey) return;
      hoursKey = k;
      const most = Math.max(1, ...hours.map(h => h.sent + h.received)), on = past ? past.h : h0;
      const had = document.activeElement && bars.contains(document.activeElement) ? document.activeElement.dataset.h : null;
      bars.replaceChildren(...hours.map((h, i) => {
        const bar = el("i"), v = h.sent + h.received, words = t("live.hour", { a: i, b: i + 1 }) + ": " + kb(v) + (h.red ? ", " + t("live.reds", { n: h.red }) : "") + (h.yellow ? ", " + t("live.yellows", { n: h.yellow }) : "");
        // By the root, so that a quiet hour next to a big download can still be seen.
        bar.style.height = (i > h0 ? 4 : Math.max(4, 78 * Math.sqrt(v / most))) + "%";
        return el("button", { "data-h": i, class: i === on ? "on" : i > h0 ? "future" : null, disabled: i > h0, title: words, "aria-label": words, "aria-pressed": i === on ? "true" : "false", onclick: () => i === h0 ? now() : visit(i) },
          el("span", { class: "live-bar" }, bar, h.red + h.yellow > 0 && el("b", { class: h.red ? "red" : "" })), el("span", { class: "live-h", text: i }));
      }));
      if (had != null) bars.querySelector(`[data-h="${had}"]`)?.focus();
    }

    async function visit(h) {
      leave();
      past = { h };
      chosen = null; panel = "past";
      root.classList.add("past"); root.classList.remove("is-red", "is-yellow");
      drawHours();
      const x = hours[h];
      title.textContent = t("live.past", { a: h, b: h + 1 });
      sub.textContent = t("live.pastSum", { a: kb(x.received), b: kb(x.sent) });
      learn.hidden = true;
      let rows;
      try { rows = await call("hour", { hour: h }); } catch (e) { return fail(e); }
      if (closed || !past || past.h !== h) return;
      const main = rows.find(s => s.severity > 0 && !s.learned);
      if (main) replay(main);
      put(el("h2", { text: main ? t("live.replay") : t("live.quiet") }),
        rows.length ? el("ul", { class: "live-feed" }, rows.map(s => row({ at: new Date(s.ts), text: s.title, id: s.id, cls: sevClass(s) }))) : el("p", { class: "muted", text: t("live.nothing") }),
        el("div", { class: "live-acts" }, btn("primary", "history", t("live.back"), now)));
    }

    // Shows again only what the record says: who it was, whether it opened your files, whether it sent anything.
    const READS = ["leak", "secret", "sweep", "guard", "bait", "mass-change"], SENDS = ["leak", "bad-address", "first-net", "inspect"];
    function replay(s) {
      const c = s.severity === 2 ? "red" : "yellow";
      root.classList.add("is-" + c);
      wave(ink[c]);
      if (!s.process && !s.image) return;
      const name = s.process || s.image.split("\\").pop();
      const n = add({ id: "past " + s.id, name, image: s.image, keys: [], sent: 0, received: 0, personal: READS.includes(s.kind) ? 1 : 0, secrets: 0, blocked: null }, true);
      n.level = c; n.el.classList.add(c, "ghost");
      n.files = n.p.personal ? 6 : 0; n.out = SENDS.includes(s.kind) ? 7 : 0;
      past.n = n;
    }
    function leave() {
      if (past && past.n) remove(past.n);
      past = null;
      root.classList.remove("past", "is-red", "is-yellow");
    }
    function now() {
      leave();
      chosen = null; panel = ""; shownAlert = 0;
      level(); headline(); drawHours(); feedPanel();
    }

    // --- Starting and stopping ---
    const watch = new ResizeObserver(size);
    watch.observe(stage);
    const dark = matchMedia("(prefers-color-scheme: dark)");
    dark.addEventListener("change", colours);
    stage.addEventListener("pointermove", e => { const r = stage.getBoundingClientRect(); mouse = { x: e.clientX - r.left, y: e.clientY - r.top }; });
    for (const e of ["pointermove", "pointerdown", "wheel", "keydown", "click"]) root.addEventListener(e, () => { lively = performance.now(); }, { passive: true });
    stage.addEventListener("pointerleave", () => { mouse = null; });
    const timer = setInterval(() => { if (!root.isConnected) close(); else if (!document.hidden && Board.shown) poll(); }, 2000);
    function close() {
      if (closed) return;
      closed = true;
      clearInterval(timer); watch.disconnect(); dark.removeEventListener("change", colours);
      if (Board.now === page) Board.now = null;
    }
    const page = { root, close, refresh: async () => { headline(); await poll(true); } };
    this.now?.close();
    this.now = page;
    colours(); size(); headline();
    requestAnimationFrame(frame);
    page.ready = poll(true);
    return page;
  },
};
