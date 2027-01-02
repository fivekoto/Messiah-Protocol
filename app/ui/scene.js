// The table of the start page as a real space: x and y lie on the floor, h goes up, and the camera looks from above
// and in front. Only plain drawing on a canvas; the balls themselves are buttons of the page, put where it says.
"use strict";

const clamp = (x, a, b) => Math.min(b, Math.max(a, x)), mix = (a, b, k) => a + (b - a) * k;
const ease = k => k * k * k * (k * (k * 6 - 15) + 10), stepIn = (a, b, x) => ease(clamp((x - a) / (b - a), 0, 1));
const spot = (deg, r) => { const k = deg * Math.PI / 180; return { x: Math.cos(k) * r, y: Math.sin(k) * r }; };

function makeSpace(g, ink) {
  const FAR = 1450, FLOOR = -20, ZERO = { x: 0, y: 0 };
  let eye = { c: 1, s: 0, cp: 1, sp: 0 }, S = 1, at = p => p;
  const space = {
    veil: 1, clock: 0, still: false,
    aim(yaw, pitch) { const a = yaw * Math.PI / 180; eye = { c: Math.cos(a), s: Math.sin(a), cp: Math.cos(pitch), sp: Math.sin(pitch) }; },
    get side() { return eye.s; },
    project(p, h = 0) {
      const x = p.x * eye.c - p.y * eye.s, z = p.x * eye.s + p.y * eye.c, k = FAR / (FAR - z * eye.cp - h * eye.sp);
      return { x: x * k, y: (z * eye.sp - h * eye.cp) * k, k, z };
    },
    // Where on the screen (o) the place looked at (focus) lies, and how large everything is.
    put(o, focus, scale) {
      S = scale;
      at = (p, h = p.h || 0) => { const q = space.project(p, h); return { x: o.x + (q.x - focus.x) * scale, y: o.y + (q.y - focus.y) * scale, k: q.k, z: q.z }; };
    },
    at: (p, h) => at(p, h),
    arc: (a, b, lift) => ({ a: at(a), b: at(b), c: at({ x: (a.x + b.x) / 2, y: (a.y + b.y) / 2, h: ((a.h || 0) + (b.h || 0)) / 2 + lift }) }),
    round(r, h, c = ZERO) {
      g.beginPath();
      for (let i = 0; i < 72; i++) { const a = i / 72 * Math.PI * 2, q = at({ x: c.x + Math.cos(a) * r, y: c.y + Math.sin(a) * r }, h); i ? g.lineTo(q.x, q.y) : g.moveTo(q.x, q.y); }
      g.closePath();
    },
    // A soft round light or shadow lying on the floor.
    pool(p, h, r, colour, full, alpha) {
      if (alpha * space.veil < .01 || r < 1) return;
      const q = at(p, h), f = g.createRadialGradient(0, 0, 0, 0, 0, r);
      f.addColorStop(0, colour); f.addColorStop(full, colour); f.addColorStop(1, "transparent");
      g.save(); g.globalAlpha = alpha * space.veil; g.translate(q.x, q.y); g.scale(1, eye.sp);
      g.fillStyle = f; g.beginPath(); g.arc(0, 0, r, 0, 7); g.fill(); g.restore();
    },
    shadow(p, r, alpha, inner = 205) { const h = Math.hypot(p.x, p.y) < inner ? 0 : FLOOR; space.pool(p, h, r * S * space.project(p, h).k, ink.drop, .45, alpha); },
    table(R, inner, rings, light) {
      const shine = (a, b, r) => { const c = at(ZERO, 0), l = r * S * eye.sp, f = g.createLinearGradient(0, c.y - l, 0, c.y + l * 1.2); f.addColorStop(0, a); f.addColorStop(1, b); return f; };
      const disc = (r, h, thick, a, b) => {
        g.globalAlpha = space.veil; space.round(r, h - thick); g.fillStyle = ink.edge; g.fill();
        space.round(r, h); g.fillStyle = shine(a, b, r); g.fill(); g.strokeStyle = shine("transparent", ink.rim, r); g.lineWidth = 1.4; g.stroke();
      };
      space.pool(ZERO, -70, 590 * S * R / 455, ink.under, .62, 1);
      disc(R, FLOOR, 16, ink.panel, ink.floor);
      for (const r of rings) { g.globalAlpha = space.veil; space.round(r, FLOOR); g.strokeStyle = shine(ink.line, ink.rim, 460); g.lineWidth = 1.3; g.stroke(); }
      g.save(); space.round(R, FLOOR); g.clip(); space.pool(ZERO, FLOOR, R * S, light, .25, 1); g.restore();
      if (inner) disc(inner, 0, 20, ink.floor, ink.top);
    },
    along: (q, k) => ({ x: (1 - k) * (1 - k) * q.a.x + 2 * k * (1 - k) * q.c.x + k * k * q.b.x, y: (1 - k) * (1 - k) * q.a.y + 2 * k * (1 - k) * q.c.y + k * k * q.b.y }),
    thread(q, colour, alpha, width, dash) {
      if (alpha * space.veil < .01) return;
      g.globalAlpha = alpha * space.veil; g.strokeStyle = colour; g.lineWidth = width; g.lineCap = "round"; g.setLineDash(dash || []);
      g.beginPath(); g.moveTo(q.a.x, q.a.y); g.quadraticCurveTo(q.c.x, q.c.y, q.b.x, q.b.y); g.stroke(); g.setLineDash([]);
    },
    // Dots that go along a line, from its start to its end, or back.
    beads(q, colour, alpha, r, n, speed, back) {
      if (alpha * space.veil < .01) return;
      g.fillStyle = colour;
      for (let i = 0; i < n; i++) {
        let k = space.still ? (i + 1) / (n + 1) : (space.clock * speed + i / n) % 1;
        const f = Math.sin(k * Math.PI);
        if (back) k = 1 - k;
        const p = space.along(q, k);
        g.globalAlpha = alpha * space.veil * Math.min(1, f * 1.8); g.beginPath(); g.arc(p.x, p.y, r, 0, 7); g.fill();
      }
    },
    wave(c, k, colour, onFloor) { space.round(50 + 330 * (1 - (1 - k) ** 3), onFloor ? FLOOR : 0, c); g.globalAlpha = (1 - k) * .6 * space.veil; g.strokeStyle = colour; g.lineWidth = 2.5; g.stroke(); },
  };
  return space;
}
