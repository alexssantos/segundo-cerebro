import { all, areas, groupIds, HUE, isTag, L, label, N, near, OFF, P2, P3, paintOf, R2, R3, REST, zone } from './graph.js';

const hex = (c, a) => `rgba(${[1, 3, 5].map(k => parseInt(c.slice(k, k + 2), 16))},${a})`;
const sprite = (size, stops) => { const s = document.createElement('canvas'); s.width = s.height = size; const q = s.getContext('2d'), h = size / 2, d = q.createRadialGradient(h, h, 0, h, h, h); stops.forEach(x => d.addColorStop(...x)); q.fillStyle = d; q.fillRect(0, 0, size, size); return s; };
const star = {}, cloud = {};
[...HUE, REST, OFF].forEach(c => { const k = c === OFF ? .5 : 1; star[c] = sprite(96, [[0, c === OFF ? '#c8cdde' : '#fff'], [.13, hex(c, 1)], [.23, hex(c, .5 * k)], [.55, hex(c, .13 * k)], [1, hex(c, 0)]]); cloud[c] = sprite(256, [[0, hex(c, .3)], [.5, hex(c, .13)], [1, hex(c, 0)]]); });
// Estrelas de fundo, muito distantes: só giram com a câmera
const sky = Array.from({length: 420}, (_, i) => { const c = 1 - 2 * ((i + .5) / 420), a = i * 2.39996 + Math.sin(i * 12.9) * .9, s = Math.sqrt(1 - c * c); return [s * Math.cos(a), c, s * Math.sin(a), .12 + Math.abs(Math.sin(i * 78.2)) * .4]; });

const calm = matchMedia('(prefers-reduced-motion: reduce)').matches;
let W = 1, H = 1, F = 1, flat = 0, goalFlat = 0, yaw = .5, pitch = -.25, spin = !calm, over = -1, focus = null, shift = 0, goalShift = 0, rise = 0, goalRise = 0, cv, cx, onPick = () => {};
let zoomK = 1, goalZoom = 1; const T = [0, 0, 0], pan = [0, 0, 0];
const pos = (i, k) => P3[i * 3 + k] + (P2[i * 3 + k] - P3[i * 3 + k]) * flat;
const S = N.map((n, i) => ({i, x: 0, y: 0, z: 0, k: 0, r: 2.3 + Math.sqrt(near[i].size) * 1.55}));
const mids = areas.map(a => {
  const ids = all.filter(i => zone[i] === a.i && near[i].size), m = P => [0, 1, 2].map(k => ids.reduce((s, i) => s + P[i * 3 + k], 0) / Math.max(1, ids.length));
  const spread = (P, c) => Math.sqrt(ids.reduce((s, i) => s + (P[i * 3] - c[0]) ** 2 + (P[i * 3 + 1] - c[1]) ** 2 + (P[i * 3 + 2] - c[2]) ** 2, 0) / Math.max(1, ids.length));
  const c3 = m(P3), c2 = m(P2); return {a, c3, c2, r3: spread(P3, c3), r2: spread(P2, c2)};
});
const mix = (a, b) => a + (b - a) * flat;

let lens;
function project() {
  const R = mix(R3, R2), dist = R * 2.1 / zoomK, y = yaw * (1 - flat), q = pitch * (1 - flat), cy = Math.cos(y), sy = Math.sin(y), cq = Math.cos(q), sq = Math.sin(q);
  lens = (a, b, c, out) => {
    const x = a - T[0], h = b - T[1], d = c - T[2], x1 = x * cy + d * sy, d1 = d * cy - x * sy, y1 = h * cq - d1 * sq, z = h * sq + d1 * cq + dist;
    out.z = z; out.k = z > R * .06 ? F / z : 0; out.x = W / 2 + shift + x1 * out.k; out.y = H / 2 - rise + y1 * out.k;
    out.a = Math.min(1, Math.max(.25, 1.15 - (z - dist + R) / (2 * R) * .75 * (1 - flat))); return out;
  };
  for (const s of S) lens(pos(s.i, 0), pos(s.i, 1), pos(s.i, 2), s);
  return {cy, sy, cq, sq};
}
let last = 0, idle = 0;
const fingers = new Map();
function frame(now) {
  const dt = Math.min(50, now - last); last = now;
  const ease = calm ? 1 : 1 - Math.exp(-dt / 170), state = () => [flat, zoomK, shift, rise, ...T].join(), before = state();
  flat += (goalFlat - flat) * ease; if (Math.abs(goalFlat - flat) < .001) flat = goalFlat;
  zoomK += (goalZoom - zoomK) * ease; if (Math.abs(goalZoom - zoomK) < .001) zoomK = goalZoom;
  shift += (goalShift - shift) * ease; if (Math.abs(goalShift - shift) < .5) shift = goalShift;
  rise += (goalRise - rise) * ease; if (Math.abs(goalRise - rise) < .5) rise = goalRise;
  for (let k = 0; k < 3; k++) { const g = focus?.at ? focus.at(k) : pan[k]; T[k] += (g - T[k]) * ease; if (Math.abs(g - T[k]) < .05) T[k] = g; }
  const turning = spin && !goalFlat && over < 0 && !fingers.size; if (turning) yaw += dt * .00009;
  if (turning || before !== state()) idle = 0;
  if (idle++ < 3) paint();
  requestAnimationFrame(frame);
}
const wake = () => { idle = 0; };
const nodeFocus = i => ({i, ids: new Set([i, ...near[i]]), hot: (a, b) => a === i || b === i});

function paint() {
  const cam = project(), d = Math.min(2, devicePixelRatio || 1), f = over >= 0 ? nodeFocus(over) : focus, on = i => !f || f.ids.has(i);
  cx.setTransform(d, 0, 0, d, 0, 0); cx.globalCompositeOperation = 'source-over'; cx.globalAlpha = 1; cx.fillStyle = '#05070d'; cx.fillRect(0, 0, W, H);
  cx.fillStyle = '#cfd8ee';
  for (const [x, y, z, a] of sky) {
    const x1 = x * cam.cy + z * cam.sy, z1 = z * cam.cy - x * cam.sy, y1 = y * cam.cq - z1 * cam.sq, z2 = y * cam.sq + z1 * cam.cq; if (z2 < .1) continue;
    cx.globalAlpha = a; cx.fillRect(W / 2 + x1 / z2 * F, H / 2 + y1 / z2 * F, 1.3, 1.3);
  }
  cx.globalCompositeOperation = 'lighter';
  // Nebulosa de cada área
  const centers = mids.map(m => ({m, ...lens(mix(m.c3[0], m.c2[0]), mix(m.c3[1], m.c2[1]), mix(m.c3[2], m.c2[2]), {})})).filter(c => c.k);
  for (const c of centers) { const r = mix(c.m.r3, c.m.r2) * c.k * 2.3; cx.globalAlpha = f ? (f.area === c.m.a.i ? 1 : .15) : .8 * c.a; cx.drawImage(cloud[c.m.a.c], c.x - r, c.y - r, r * 2, r * 2); }
  // Ligações: na cor da área quando ficam dentro dela, neutras quando cruzam
  const batch = new Map();
  for (const [a, b] of L) {
    const s = S[a], t = S[b]; if (!s.k || !t.k) continue;
    const hot = f && f.hot(a, b), c = zone[a] === zone[b] && zone[a] >= 0 ? HUE[zone[a]] : hot ? '#dfe6f7' : '#7f8cb0', depth = hot ? 9 : Math.floor((s.a + t.a) * 2);
    const key = c + depth; let g = batch.get(key); if (!g) batch.set(key, g = {c, depth, hot, p: []}); g.p.push(s, t);
  }
  for (const g of batch.values()) {
    cx.beginPath(); for (let i = 0; i < g.p.length; i += 2) { cx.moveTo(g.p[i].x, g.p[i].y); cx.lineTo(g.p[i + 1].x, g.p[i + 1].y); }
    cx.strokeStyle = g.c; cx.globalAlpha = g.hot ? .8 : (.05 + .075 * g.depth) * (f ? .2 : 1); cx.lineWidth = g.hot ? 1.3 : .8; cx.stroke();
  }
  for (const s of [...S].sort((a, b) => b.z - a.z)) {
    if (!s.k) continue;
    const c = paintOf(s.i), r = Math.max(1.5, s.r * s.k * .6) * (isTag(s.i) ? .8 : 1), g = r * 5; if (s.x < -g || s.x > W + g || s.y < -g || s.y > H + g) continue;
    cx.globalAlpha = on(s.i) ? (f ? 1 : s.a) : .13;
    if (isTag(s.i)) { cx.beginPath(); cx.arc(s.x, s.y, r * 1.25, 0, 7); cx.strokeStyle = c; cx.lineWidth = Math.max(1.1, r * .4); cx.stroke(); }
    else cx.drawImage(star[c], s.x - g, s.y - g, g * 2, g * 2);
  }
  cx.globalCompositeOperation = 'source-over'; cx.textBaseline = 'top'; cx.lineJoin = 'round';
  const used = [], clear = b => !used.some(u => b[0] < u[2] && b[2] > u[0] && b[1] < u[3] && b[3] > u[1]);
  const write = (text, x, y, font, size, alpha, dot) => {
    cx.font = font; const w = cx.measureText(text).width / 2 + (dot ? 12 : 4), px = Math.min(W - w, Math.max(w, x)), b = [px - w, y - 2, px + w, y + size + 4]; if (!clear(b)) return;
    used.push(b); cx.globalAlpha = alpha; cx.textAlign = 'center'; cx.strokeStyle = 'rgba(5,7,13,.88)'; cx.lineWidth = 4; cx.strokeText(text, px + (dot ? 8 : 0), y); cx.fillStyle = '#eef1f8'; cx.fillText(text, px + (dot ? 8 : 0), y);
    if (dot) { cx.beginPath(); cx.arc(px - w + 9, y + size * .5, 5, 0, 7); cx.fillStyle = dot; cx.fill(); }
  };
  // Primeiro o nome das áreas, depois o das notas mais ligadas, sem sobrepor
  if (over < 0 && zoomK < 2.6) centers.sort((a, b) => a.z - b.z).forEach(c => { if (!f || f.area === c.m.a.i) write(c.m.a.n, c.x, c.y - mix(c.m.r3, c.m.r2) * c.k * .95 - 14, '600 17px "Geist Variable", sans-serif', 17, 1, c.m.a.c); });
  const min = f || zoomK > 2.4 ? 0 : zoomK > 1.5 ? 5 : 16;
  S.filter(s => s.k && (s.i === f?.i || (N[s.i].n && on(s.i) && near[s.i].size >= min && (f || (s.a > .5 && !isTag(s.i))))))
    .sort((a, b) => (b.i === f?.i) - (a.i === f?.i) || near[b.i].size * b.a - near[a.i].size * a.a).forEach(s => {
      const me = s.i === f?.i, y = s.y + Math.max(4, s.r * s.k * .9) + 4; if (s.x < 0 || s.x > W || y < 0 || y > H) return;
      let text = label(s.i); if (text.length > 34 && !me) text = text.slice(0, 32) + '…';
      write(text, s.x, y, `${me ? 600 : 500} ${me ? 14 : 12}px "Geist Variable", sans-serif`, me ? 14 : 12, f ? 1 : Math.max(.65, s.a));
    });
}

function hit(px, py) {
  let best = -1, score = 1e9;
  for (const s of S) { if (!s.k) continue; const d = Math.hypot(s.x - px, s.y - py), r = Math.max(9, s.r * s.k * .9); if (d < r && d + s.z * .01 < score) { score = d + s.z * .01; best = s.i; } }
  return best;
}
function turn(dx, dy) {
  if (goalFlat) { if (focus?.at) { for (let k = 0; k < 3; k++) pan[k] = T[k]; focus = {...focus, at: null}; } const u = R2 * 2.1 / zoomK / F; pan[0] -= dx * u; pan[1] -= dy * u; T[0] = pan[0]; T[1] = pan[1]; }
  else { yaw += dx * .005; pitch = Math.min(1.5, Math.max(-1.5, pitch - dy * .005)); }
  wake();
}
let moved = 0;
const zoom = f => { goalZoom = Math.min(9, Math.max(.5, goalZoom * f)); wake(); };

export const startsTurning = !calm;
export function mount(canvas, pick) {
  cv = canvas; cx = cv.getContext('2d'); onPick = pick;
  cv.onpointerdown = e => { cv.setPointerCapture(e.pointerId); fingers.set(e.pointerId, [e.clientX, e.clientY]); if (fingers.size === 1) moved = 0; };
  cv.onpointermove = e => {
    const p = [e.clientX, e.clientY], q = fingers.get(e.pointerId);
    if (!q) { const o = hit(...p); if (o !== over) { over = o; cv.classList.toggle('hot', o >= 0); wake(); } return; }
    if (fingers.size === 2) { const o = [...fingers].find(([id]) => id !== e.pointerId)[1], a = Math.hypot(q[0] - o[0], q[1] - o[1]); if (a > 0) zoom(Math.hypot(p[0] - o[0], p[1] - o[1]) / a); moved = 99; }
    else { moved += Math.abs(p[0] - q[0]) + Math.abs(p[1] - q[1]); if (moved > 4) { over = -1; cv.classList.add('drag'); turn(p[0] - q[0], p[1] - q[1]); } }
    fingers.set(e.pointerId, p);
  };
  const lift = e => { fingers.delete(e.pointerId); cv.classList.remove('drag'); wake(); };
  cv.onpointerup = e => { const click = moved <= 4 && fingers.size === 1; lift(e); if (click) { const i = hit(e.clientX, e.clientY); onPick(i); } };
  cv.onpointercancel = lift; cv.onpointerleave = () => { if (over >= 0) { over = -1; wake(); } };
  cv.addEventListener('wheel', e => { e.preventDefault(); zoom(Math.exp(-e.deltaY * .0014)); }, {passive: false});
  cv.onkeydown = e => {
    const k = {ArrowLeft: [-24, 0], ArrowRight: [24, 0], ArrowUp: [0, -24], ArrowDown: [0, 24]}[e.key];
    if (k) turn(...k); else if (e.key === '+' || e.key === '=') zoom(1.25); else if (e.key === '-') zoom(.8); else return;
    e.preventDefault();
  };
  new ResizeObserver(() => { const d = Math.min(2, devicePixelRatio || 1); W = cv.clientWidth; H = cv.clientHeight; F = Math.min(W * (W >= 1024 ? .75 : 1.15), H) * .98; cv.width = W * d; cv.height = H * d; wake(); }).observe(cv);
  document.fonts?.ready.then(wake);
  requestAnimationFrame(frame);
}

// Leva a câmera ao alvo escolhido; `go` também aproxima
export function aim(t, go) {
  over = -1;
  if (t.node !== undefined) { focus = {...nodeFocus(t.node), at: k => pos(t.node, k)}; if (go) goalZoom = Math.max(goalZoom, 1.9); }
  else if (t.group) { const ids = new Set(groupIds(t)); focus = {ids, hot: (a, b) => ids.has(a) && ids.has(b)}; goalZoom = 1; pan.fill(0); }
  else { const ids = new Set(all.filter(i => zone[i] === t.area)), m = mids.find(m => m.a.i === t.area); focus = {area: t.area, ids, hot: (a, b) => ids.has(a) && ids.has(b), at: k => mix(m.c3[k], m.c2[k])}; goalZoom = 1.7; }
  wake();
}
export function release() { if (focus?.at) for (let k = 0; k < 3; k++) pan[k] = T[k]; focus = null; over = -1; wake(); }
export function home() { release(); goalZoom = 1; pan.fill(0); }
export function setPlane(v) { goalFlat = v ? 1 : 0; home(); }
export function setSpin(v) { spin = v; wake(); }
// Desvia o centro para o espaço que os painéis deixam livre
export function setCenter(x, y) { goalShift = x; goalRise = y; wake(); }
