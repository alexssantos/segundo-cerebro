import { animate, motionValue } from 'motion';
import { all, areaHeat, areas, frame2, groupIds, HEAT, heatOf, HUE, isTag, L, label, N, near, notesOf, OFF, P2, P3, paintOf, R2, R3, REST, zone } from './graph.js';

const hex = (c, a) => `rgba(${[1, 3, 5].map(k => parseInt(c.slice(k, k + 2), 16))},${a})`;
const sprite = (size, stops) => { const s = document.createElement('canvas'); s.width = s.height = size; const q = s.getContext('2d'), h = size / 2, d = q.createRadialGradient(h, h, 0, h, h, h); stops.forEach(x => d.addColorStop(...x)); q.fillStyle = d; q.fillRect(0, 0, size, size); return s; };
// O disco cheio vai até 1/5 da imagem, o raio do ponto; daí em diante é brilho, fraco para não esconder a diferença de tamanho
const star = {}, cloud = {};
[...HUE, REST, OFF, ...HEAT.map(h => h.c)].forEach(c => { const k = c === OFF ? .5 : 1; star[c] = sprite(192, [[0, c === OFF ? '#a4aac0' : '#fff'], [.14, hex(c, k === 1 ? 1 : .75)], [.2, hex(c, k === 1 ? 1 : .75)], [.225, hex(c, .32 * k)], [.55, hex(c, .08 * k)], [1, hex(c, 0)]]); cloud[c] = sprite(256, [[0, hex(c, .3)], [.5, hex(c, .13)], [1, hex(c, 0)]]); });
// Estrelas de fundo, muito distantes: só giram com a câmera
const sky = Array.from({length: 420}, (_, i) => { const c = 1 - 2 * ((i + .5) / 420), a = i * 2.39996 + Math.sin(i * 12.9) * .9, s = Math.sqrt(1 - c * c); return [s * Math.cos(a), c, s * Math.sin(a), .12 + Math.abs(Math.sin(i * 78.2)) * .4]; });

const calm = matchMedia('(prefers-reduced-motion: reduce)').matches;
// Molas do Motion, sem quique: partem e chegam devagar e, se a troca for desfeita no meio, seguem da velocidade em que estão
const morph = motionValue(0), warm = motionValue(0);
const glide = (value, to, seconds) => animate(value, to, calm ? {duration: 0} : {type: 'spring', visualDuration: seconds, bounce: 0});
let W = 1, H = 1, F = 1, flat = 0, goalFlat = 0, heat = 0, pace = 0, yaw = .5, pitch = -.25, spin = !calm, over = -1, focus = null, shift = 0, goalShift = 0, rise = 0, goalRise = 0, cv, cx, onPick = () => {};
let zoomK = 1, goalZoom = 1; const T = [0, 0, 0], pan = [0, 0, 0];
const pos = (i, k) => P3[i * 3 + k] + (P2[i * 3 + k] - P3[i * 3 + k]) * flat;
// Tamanho pelos links: na nota, com outras notas; na tag, com as notas que a usam. O expoente deixa clara a diferença entre pouco e muito citado.
const S = N.map((n, i) => ({i, x: 0, y: 0, z: 0, k: 0, r: 1.8 + Math.min(26, notesOf(i).length ** .7 * 2.5)}));
const mids = areas.map(a => {
  const ids = all.filter(i => zone[i] === a.i && near[i].size), m = P => [0, 1, 2].map(k => ids.reduce((s, i) => s + P[i * 3 + k], 0) / Math.max(1, ids.length));
  const spread = (P, c) => Math.sqrt(ids.reduce((s, i) => s + (P[i * 3] - c[0]) ** 2 + (P[i * 3 + 1] - c[1]) ** 2 + (P[i * 3 + 2] - c[2]) ** 2, 0) / Math.max(1, ids.length));
  const c3 = m(P3), c2 = m(P2); return {a, heat: areaHeat(a.i), c3, c2, r3: spread(P3, c3), r2: spread(P2, c2)};
});
const mix = (a, b) => a + (b - a) * flat;
// Espaço que a barra, os painéis e a legenda deixam livre; no plano, o desenho inteiro cabe nele
let room = {side: 0, top: 0, bottom: 0, lift: 0}, rise3 = 0;
const far2 = () => F / Math.min(Math.max(80, W - room.side) / 2 / frame2[0].half, Math.max(80, H - room.top - room.bottom) / 2 / frame2[1].half);
const center = () => { goalRise = goalFlat ? (room.bottom - room.top) / 2 + room.lift : rise3; };
const recenter = () => { for (let k = 0; k < 3; k++) pan[k] = goalFlat && k < 2 ? frame2[k].mid : 0; };

let lens;
function project() {
  const R = mix(R3, R2), dist = mix(R3 * 2.1, far2()) / zoomK, y = yaw * (1 - flat), q = pitch * (1 - flat), cy = Math.cos(y), sy = Math.sin(y), cq = Math.cos(q), sq = Math.sin(q);
  lens = (a, b, c, out) => {
    const x = a - T[0], h = b - T[1], d = c - T[2], x1 = x * cy + d * sy, d1 = d * cy - x * sy, y1 = h * cq - d1 * sq, z = h * sq + d1 * cq + dist;
    out.z = z; out.k = z > R * .06 ? F / z : 0; out.x = W / 2 + shift + x1 * out.k; out.y = H / 2 - rise + y1 * out.k;
    out.a = Math.min(1, Math.max(.25, 1.15 - (z - dist + R) / (2 * R) * .75 * (1 - flat))); return out;
  };
  for (const s of S) lens(pos(s.i, 0), pos(s.i, 1), pos(s.i, 2), s);
  return {cy, sy, cq, sq};
}
let last = 0, idle = 0, passed = 16;
const moving = () => Math.abs(goalFlat - flat) > .02;
const fingers = new Map();
function frame(now) {
  const dt = Math.min(50, now - last), state = () => [flat, heat, zoomK, shift, rise, ...T].join(), before = state(); last = now; passed = dt;
  flat = morph.get(); heat = warm.get();
  const ease = calm ? 1 : 1 - Math.exp(-dt / (moving() ? 320 : 170));
  zoomK += (goalZoom - zoomK) * ease; if (Math.abs(goalZoom - zoomK) < .001) zoomK = goalZoom;
  shift += (goalShift - shift) * ease; if (Math.abs(goalShift - shift) < .5) shift = goalShift;
  rise += (goalRise - rise) * ease; if (Math.abs(goalRise - rise) < .5) rise = goalRise;
  for (let k = 0; k < 3; k++) { const g = focus?.at ? focus.at(k) : pan[k]; T[k] += (g - T[k]) * ease; if (Math.abs(g - T[k]) < .05) T[k] = g; }
  // O giro ganha e perde velocidade aos poucos, e só volta quando o 3D já se formou
  const turning = spin && !goalFlat && !moving() && over < 0 && !fingers.size; pace += ((turning ? 1 : 0) - pace) * (1 - Math.exp(-dt / 300)); if (!turning && pace < .01) pace = 0;
  yaw += dt * .00009 * pace;
  if (pace || fading || before !== state()) idle = 0;
  if (idle++ < 3) paint();
  requestAnimationFrame(frame);
}
const wake = () => { idle = 0; };
const lerp = (a, b, t) => { if (t <= 0 || a === b) return a; if (t >= 1) return b; const v = (c, k) => parseInt(c.slice(k, k + 2), 16); return `rgb(${[1, 3, 5].map(k => Math.round(v(a, k) + (v(b, k) - v(a, k)) * t))})`; };

// Nomes escritos no gráfico: entram e saem aos poucos, e quem já está visível tem a preferência
const names = new Map(); let fading = false;
const width = new Map();
function measure(text, font) { const k = font + text; let w = width.get(k); if (w === undefined) { cx.font = font; width.set(k, w = cx.measureText(text).width); } return w; }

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
  for (const c of centers) { const r = mix(c.m.r3, c.m.r2) * c.k * 2.3; const a = f ? (f.area === c.m.a.i ? 1 : .15) : .8 * c.a; for (const [paint, k] of [[c.m.a.c, 1 - heat], [c.m.heat, heat]]) if (k > .004) { cx.globalAlpha = a * k; cx.drawImage(cloud[paint], c.x - r, c.y - r, r * 2, r * 2); } }
  // Ligações: na cor da área quando ficam dentro dela, neutras quando cruzam
  const batch = new Map(), inner = HUE.map(c => lerp(c, '#7f8cb0', heat));
  for (const [a, b] of L) {
    const s = S[a], t = S[b]; if (!s.k || !t.k) continue;
    const hot = f && f.hot(a, b), c = zone[a] === zone[b] && zone[a] >= 0 ? inner[zone[a]] : hot ? '#dfe6f7' : '#7f8cb0', depth = hot ? 99 : Math.floor((s.a + t.a) * 10);
    const key = c + depth; let g = batch.get(key); if (!g) batch.set(key, g = {c, depth, hot, p: []}); g.p.push(s, t);
  }
  for (const g of batch.values()) {
    cx.beginPath(); for (let i = 0; i < g.p.length; i += 2) { cx.moveTo(g.p[i].x, g.p[i].y); cx.lineTo(g.p[i + 1].x, g.p[i + 1].y); }
    cx.strokeStyle = g.c; cx.globalAlpha = g.hot ? .8 : (.05 + .015 * g.depth) * (f ? .2 : 1); cx.lineWidth = g.hot ? 1.3 : .8; cx.stroke();
  }
  for (const s of S) {
    if (!s.k) continue;
    const c = paintOf(s.i), w = heatOf(s.i), r = Math.max(1.1, s.r * s.k * .6) * (isTag(s.i) ? .7 : 1), g = r * 5; if (s.x < -g || s.x > W + g || s.y < -g || s.y > H + g) continue;
    const seen = on(s.i) ? (f ? 1 : s.a) : .13; cx.globalAlpha = seen;
    if (isTag(s.i)) { cx.beginPath(); cx.arc(s.x, s.y, r * 1.25, 0, 7); cx.strokeStyle = lerp(c, w, heat); cx.lineWidth = Math.max(1.1, r * .4); cx.stroke(); }
    else if (c === w || heat <= 0) cx.drawImage(star[c], s.x - g, s.y - g, g * 2, g * 2);
    else for (const [paint, k] of [[c, 1 - heat], [w, heat]]) if (k > .004) { cx.globalAlpha = seen * k; cx.drawImage(star[paint], s.x - g, s.y - g, g * 2, g * 2); }
  }
  cx.globalCompositeOperation = 'source-over'; cx.textBaseline = 'top'; cx.lineJoin = 'round';
  cx.textRendering = 'geometricPrecision'; // sem isto o texto anda de pixel em pixel e treme
  const used = [], still = !moving(); names.forEach(l => { l.goal = 0; });
  const box = l => { const w = measure(l.text, l.font) / 2 + (l.dot ? 12 : 4), px = Math.min(W - w, Math.max(w, l.x)); return [px - w, l.y - 2, px + w, l.y + l.size + 4]; };
  const put = (key, x, y, alpha, look) => {
    const old = names.get(key), l = Object.assign(old || {a: 0}, look, {x, y}), b = box(l), m = old?.a > .3 ? 5 : 0;
    if (used.some(u => b[0] + m < u[2] && b[2] - m > u[0] && b[1] + m < u[3] && b[3] - m > u[1])) return false;
    used.push(b); l.goal = alpha; if (!old) names.set(key, l); return true;
  };
  const shown = k => names.get(k)?.a > .3 ? 1.35 : 1, under = s => s.y + Math.max(4, s.r * s.k * .9) + 4;
  // O nome da área fica acima dela; se bater em outro, vai para baixo
  const reach = c => mix(c.m.r3, c.m.r2) * c.k * .95, SIDES = {a: c => c.y - reach(c) - 14, b: c => c.y + reach(c) - 6};
  const sides = c => (shown('b' + c.m.a.i) > 1 ? ['b', 'a'] : ['a', 'b']);
  // Primeiro o nome das áreas, depois o das notas mais ligadas, sem sobrepor
  centers.forEach(c => { for (const side in SIDES) { const l = names.get(side + c.m.a.i); if (l) { l.x = c.x; l.y = SIDES[side](c); l.dot = lerp(c.m.a.c, c.m.heat, heat); } } });
  names.forEach(l => { if (l.i !== undefined && S[l.i].k) { l.x = S[l.i].x; l.y = under(S[l.i]); } });
  if (over < 0 && zoomK < 2.6) centers.sort((a, b) => a.z / shown(sides(a)[0] + a.m.a.i) - b.z / shown(sides(b)[0] + b.m.a.i)).forEach(c => { if (!f || f.area === c.m.a.i) sides(c).some(side => put(side + c.m.a.i, c.x, SIDES[side](c), 1, {text: c.m.a.n, font: '600 17px "Geist Variable", sans-serif', size: 17, dot: lerp(c.m.a.c, c.m.heat, heat)})); });
  const min = f || zoomK > 2.4 ? 0 : zoomK > 1.5 ? 5 : 16, rank = s => near[s.i].size * s.a * shown(s.i);
  // Na troca entre 3D e plano só ficam os nomes das áreas; os das notas voltam na chegada
  if (still) S.filter(s => s.k && (s.i === f?.i || (N[s.i].n && on(s.i) && near[s.i].size >= min && (f || (s.a > (shown(s.i) > 1 ? .42 : .5) && !isTag(s.i))))))
    .sort((a, b) => (b.i === f?.i) - (a.i === f?.i) || rank(b) - rank(a)).forEach(s => {
      const me = s.i === f?.i, y = under(s); if (s.x < 0 || s.x > W || y < 0 || y > H) return;
      let text = label(s.i); if (text.length > 34 && !me) text = text.slice(0, 32) + '…';
      put(s.i, s.x, y, f ? 1 : Math.max(.65, s.a), {i: s.i, text, font: `${me ? 600 : 500} ${me ? 14 : 12}px "Geist Variable", sans-serif`, size: me ? 14 : 12});
    });
  fading = false; const soft = calm ? 1 : 1 - Math.exp(-passed / 110);
  names.forEach((l, key) => {
    l.a += (l.goal - l.a) * soft; if (Math.abs(l.goal - l.a) < .02) l.a = l.goal; else fading = true;
    if (!l.a && !l.goal) { names.delete(key); return; }
    const b = box(l), x = (b[0] + b[2]) / 2 + (l.dot ? 8 : 0);
    cx.font = l.font; cx.globalAlpha = l.a; cx.textAlign = 'center'; cx.strokeStyle = 'rgba(5,7,13,.88)'; cx.lineWidth = 4; cx.strokeText(l.text, x, l.y); cx.fillStyle = '#eef1f8'; cx.fillText(l.text, x, l.y);
    if (l.dot) { cx.beginPath(); cx.arc(b[0] + 9, l.y + l.size * .5, 5, 0, 7); cx.fillStyle = l.dot; cx.fill(); }
  });
}

function hit(px, py) {
  let best = -1, score = 1e9;
  for (const s of S) { if (!s.k) continue; const d = Math.hypot(s.x - px, s.y - py), r = Math.max(9, s.r * s.k * .9); if (d < r && d + s.z * .01 < score) { score = d + s.z * .01; best = s.i; } }
  return best;
}
// O desenho acompanha o dedo ou o mouse: no 3D vale para o lado da frente, no plano para tudo
function turn(dx, dy) {
  if (goalFlat) { if (focus?.at) { for (let k = 0; k < 3; k++) pan[k] = T[k]; focus = {...focus, at: null}; } const u = far2() / zoomK / F; pan[0] -= dx * u; pan[1] -= dy * u; T[0] = pan[0]; T[1] = pan[1]; }
  else { yaw -= dx * .005; pitch = Math.min(1.5, Math.max(-1.5, pitch + dy * .005)); }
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
    if (!q) { const o = moving() ? -1 : hit(...p); if (o !== over) { over = o; cv.classList.toggle('hot', o >= 0); wake(); } return; }
    if (fingers.size === 2) { const o = [...fingers].find(([id]) => id !== e.pointerId)[1], a = Math.hypot(q[0] - o[0], q[1] - o[1]); if (a > 0) zoom(Math.hypot(p[0] - o[0], p[1] - o[1]) / a); moved = 99; }
    else { moved += Math.abs(p[0] - q[0]) + Math.abs(p[1] - q[1]); if (moved > 4) { over = -1; cv.classList.add('drag'); turn(p[0] - q[0], p[1] - q[1]); } }
    fingers.set(e.pointerId, p);
  };
  const lift = e => { fingers.delete(e.pointerId); cv.classList.remove('drag'); wake(); };
  cv.onpointerup = e => { const click = moved <= 4 && fingers.size === 1; lift(e); if (click) { const i = hit(e.clientX, e.clientY); onPick(i); } };
  cv.onpointercancel = lift; cv.onpointerleave = () => { if (over >= 0) { over = -1; wake(); } };
  cv.addEventListener('wheel', e => { e.preventDefault(); zoom(Math.exp(-e.deltaY * .0014)); }, {passive: false});
  cv.onkeydown = e => {
    const k = {ArrowLeft: [24, 0], ArrowRight: [-24, 0], ArrowUp: [0, 24], ArrowDown: [0, -24]}[e.key];
    if (k) turn(...k); // as setas movem a câmera, não o desenho
    else if (e.key === '+' || e.key === '=') zoom(1.25); else if (e.key === '-') zoom(.8); else return;
    e.preventDefault();
  };
  new ResizeObserver(() => { const d = Math.min(2, devicePixelRatio || 1); W = cv.clientWidth; H = cv.clientHeight; F = Math.min(W * (W >= 1024 ? .75 : 1.15), H) * .98; cv.width = W * d; cv.height = H * d; wake(); }).observe(cv);
  document.fonts?.ready.then(() => { width.clear(); wake(); });
  requestAnimationFrame(frame);
}

// Leva a câmera ao alvo escolhido; `go` também aproxima
export function aim(t, go) {
  over = -1;
  if (t.node !== undefined) { focus = {...nodeFocus(t.node), at: k => pos(t.node, k)}; if (go) goalZoom = Math.max(goalZoom, 1.9); }
  else if (t.group) { const ids = new Set(groupIds(t)); const list = [...ids]; focus = {ids, hot: (a, b) => ids.has(a) && ids.has(b), at: k => list.reduce((s, i) => s + pos(i, k), 0) / Math.max(1, list.length)}; goalZoom = 1; }
  else { const ids = new Set(all.filter(i => zone[i] === t.area)), m = mids.find(m => m.a.i === t.area); focus = {area: t.area, ids, hot: (a, b) => ids.has(a) && ids.has(b), at: k => mix(m.c3[k], m.c2[k])}; goalZoom = 1.7; }
  wake();
}
export function release() { if (focus?.at) for (let k = 0; k < 3; k++) pan[k] = T[k]; focus = null; over = -1; wake(); }
export function home() { release(); goalZoom = 1; recenter(); }
export function setPlane(v) {
  // Tira as voltas completas que o giro acumulou: a imagem é a mesma, mas não há o que desenrolar na troca
  if (!flat) yaw = Math.atan2(Math.sin(yaw), Math.cos(yaw)); else if (flat === 1) { yaw = .5; pitch = -.25; }
  goalFlat = v ? 1 : 0; center(); home(); glide(morph, goalFlat, 1.4);
}
// Troca as cores das áreas pelas da atividade, e de volta
export function setHeat(v) { glide(warm, v ? 1 : 0, .6); wake(); }
export function setSpin(v) { spin = v; wake(); }
// Desvia o centro para o espaço que os painéis deixam livre
export function setCenter(x, y, free) { goalShift = x; rise3 = y; room = free; center(); wake(); }
