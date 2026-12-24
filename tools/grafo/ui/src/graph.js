// Os dados entram por um <script> no index.html, que o update_constelacao.py preenche.
const D = window.DADOS;
export const full = D.full;
export const N = D.nodes, L = D.links, near = N.map(() => new Set());
L.forEach(([a, b]) => { near[a].add(b); near[b].add(a); });
export const isTag = i => N[i].g === 't', label = i => N[i].n || (isTag(i) ? 'Tag sem nome' : 'Nota privada');
export const all = N.map((_, i) => i), notesOf = i => [...near[i]].filter(j => !isTag(j)), tagsOf = i => [...near[i]].filter(isTag);
export const sortBy = (list, f) => list.map(i => [i, f(i)]).filter(x => x[1] > 0).sort((a, b) => b[1] - a[1] || label(a[0]).localeCompare(label(b[0]), 'pt-BR'));
export const plural = (n, one, many) => `${n} ${n === 1 ? one : many}`;

// Áreas: cor fixa por área; -1 é "outras", -2 é o que não tem nome. A tag herda a área onde mais aparece.
export const HUE = ['#338ced', '#e76624', '#00a888', '#e24d8b', '#a855f7', '#0aac23', '#eb6263', '#d28e05'], REST = '#a9b1c7', OFF = '#8b91a6';
export const areas = D.areas.map((n, i) => ({n, i, c: HUE[i]})).filter(a => a.n);
export const zone = N.map(n => !n.n ? -2 : n.g === 't' ? -1 : n.a);
all.filter(i => isTag(i) && N[i].n).forEach(i => {
  const c = {}; notesOf(i).forEach(j => { c[zone[j]] = (c[zone[j]] || 0) + 1; });
  const top = Object.entries(c).sort((a, b) => b[1] - a[1])[0]; if (top && top[1] / near[i].size > .5) zone[i] = +top[0];
});
export const paintOf = i => zone[i] === -2 ? OFF : zone[i] === -1 ? REST : HUE[zone[i]];
// Atividade: do vermelho (alterada há pouco) ao azul (parada). A tag vale pela nota mais recente que a usa.
export const HEAT = [{max: 7, c: '#ff3a30', n: 'Até 7 dias'}, {max: 30, c: '#ffa24a', n: 'Até 30 dias'}, {max: 90, c: '#e8dccb', n: 'Até 90 dias'}, {max: 180, c: '#74b2ff', n: 'Até 6 meses'}, {max: Infinity, c: '#2b63f0', n: 'Mais de 6 meses'}];
const ageOf = i => N[i].d ? Math.max(0, Math.floor((Date.now() - new Date(N[i].d + 'T00:00')) / 864e5)) : NaN;
export const age = all.map(i => isTag(i) && N[i].n ? Math.min(...notesOf(i).map(ageOf).filter(x => x >= 0)) : ageOf(i)).map(x => Number.isFinite(x) ? x : NaN);
export const dated = age.some(x => x >= 0), step = days => HEAT.findIndex(h => days <= h.max), warmth = days => HEAT[step(days)]?.c ?? OFF;
export const heatOf = i => warmth(age[i]);
const relative = new Intl.RelativeTimeFormat('pt-BR', {numeric: 'auto'});
export const ago = days => days < 14 ? relative.format(-days, 'day') : days < 60 ? relative.format(-Math.round(days / 7), 'week') : days < 365 ? relative.format(-Math.round(days / 30.4), 'month') : relative.format(-Math.floor(days / 365), 'year');
const median = list => { const s = list.filter(x => x >= 0).sort((a, b) => a - b); return s.length ? s[s.length >> 1] : NaN; };
export const notes = all.filter(i => !isTag(i)), known = notes.filter(i => N[i].n), tags = all.filter(i => isTag(i) && N[i].n);
// Forças: ligações aproximam, todos se repelem, o centro segura. Uma vez em 3D e outra no plano.
export function layout(dims) {
  const n = N.length, p = new Float64Array(n * 3), v = new Float64Array(n * 3), push = dims === 3 ? 330 : 150;
  for (let i = 0; i < n; i++) {
    const a = i * 2.39996, r = 14 * (dims === 3 ? Math.cbrt(i + .5) * 1.6 : Math.sqrt(i + .5)), c = dims === 3 ? 1 - 2 * ((i * .618034) % 1) : 0, s = Math.sqrt(1 - c * c);
    p[i * 3] = r * s * Math.cos(a); p[i * 3 + 1] = r * s * Math.sin(a); p[i * 3 + 2] = r * c;
  }
  for (let al = 1; al > .006; al *= .974) {
    for (const [a, b] of L) {
      const i = a * 3, j = b * 3, da = near[a].size, db = near[b].size;
      const x = p[j] + v[j] - p[i] - v[i] || .01, y = p[j + 1] + v[j + 1] - p[i + 1] - v[i + 1] || .01, z = p[j + 2] + v[j + 2] - p[i + 2] - v[i + 2];
      const l = Math.sqrt(x * x + y * y + z * z), k = (l - 44) / l * al / Math.min(da, db) * (zone[a] === zone[b] ? 1 : .22), w = da / (da + db), u = 1 - w;
      v[j] -= x * k * w; v[j + 1] -= y * k * w; v[j + 2] -= z * k * w; v[i] += x * k * u; v[i + 1] += y * k * u; v[i + 2] += z * k * u;
    }
    for (let i = 0; i < n * 3; i += 3) for (let j = i + 3; j < n * 3; j += 3) {
      const x = p[j] - p[i], y = p[j + 1] - p[i + 1], z = p[j + 2] - p[i + 2], f = push * al / Math.max(x * x + y * y + z * z, 40);
      v[i] -= x * f; v[i + 1] -= y * f; v[i + 2] -= z * f; v[j] += x * f; v[j + 1] += y * f; v[j + 2] += z * f;
    }
    // Cada nota é puxada de leve para o centro da sua área, e as áreas se afastam
    const mid = {}; zone.forEach((z, i) => { if (z === -1) return; const m = mid[z] ||= [0, 0, 0, 0]; m[3]++; for (let k = 0; k < 3; k++) m[k] += p[i * 3 + k]; });
    zone.forEach((z, i) => { if (z !== -1 && near[i].size) for (let k = 0; k < 3; k++) v[i * 3 + k] += (mid[z][k] / mid[z][3] - p[i * 3 + k]) * .16 * al; });
    for (let i = 0; i < n * 3; i++) { v[i] = (v[i] - p[i] * .06 * al) * .6; p[i] += v[i]; }
  }
  return p;
}
export const P3 = layout(3), P2 = layout(2);
// Gira o 3D para que, visto de frente, cada ponto já fique perto do seu lugar no plano: a troca percorre menos caminho.
{
  let a = 0, b = 0, d = 0; const A = [0, 0, 0, 0, 0, 0];
  for (const i of all) if (near[i].size) for (let r = 0; r < 2; r++) for (let k = 0; k < 3; k++) A[r * 3 + k] += P2[i * 3 + r] * P3[i * 3 + k];
  for (let k = 0; k < 3; k++) { a += A[k] * A[k]; b += A[k] * A[3 + k]; d += A[3 + k] * A[3 + k]; }
  // Fator polar de A: (A·Aᵀ)^(-1/2)·A, com a raiz da matriz 2x2 em forma fechada
  const s = Math.sqrt(a * d - b * b), t = Math.sqrt(a + d + 2 * s), q = s * t;
  if (q > 0) {
    const x = [0, 1, 2].map(k => ((d + s) * A[k] - b * A[3 + k]) / q), y = [0, 1, 2].map(k => ((a + s) * A[3 + k] - b * A[k]) / q);
    const z = [x[1] * y[2] - x[2] * y[1], x[2] * y[0] - x[0] * y[2], x[0] * y[1] - x[1] * y[0]];
    for (const i of all) { const p = [0, 1, 2].map(k => P3[i * 3 + k]); [x, y, z].forEach((m, r) => { P3[i * 3 + r] = m[0] * p[0] + m[1] * p[1] + m[2] * p[2]; }); }
  }
}
export const reach = p => { const d = N.map((_, i) => near[i].size && Math.hypot(p[i * 3], p[i * 3 + 1], p[i * 3 + 2])).sort((a, b) => a - b); return d[Math.floor(d.length * .985)]; };
export const R3 = reach(P3), R2 = reach(P2);
// Contorno do plano: centro e metade da largura e da altura. Um ponto distante sem nome não conta; os com nome, sempre.
export const frame2 = [0, 1].map(k => {
  const on = all.filter(i => near[i].size), v = on.map(i => P2[i * 3 + k]).sort((a, b) => a - b), named = on.filter(i => N[i].n).map(i => P2[i * 3 + k]), cut = Math.floor(v.length * .01);
  const lo = Math.min(v[cut], ...named), hi = Math.max(v[v.length - 1 - cut], ...named); return {mid: (lo + hi) / 2, half: Math.max(1, (hi - lo) / 2)};
});

// Contas para o painel: só entram notas com nome
export const isIndex = i => /\bMOC\b/.test(label(i)), alone = i => !notesOf(i).length, thin = i => near[i].size - notesOf(i).length < 3;
export const cross = new Map();
L.forEach(([a, b]) => { if (isTag(a) || isTag(b) || zone[a] < 0 || zone[b] < 0 || zone[a] === zone[b]) return; const k = [zone[a], zone[b]].sort((x, y) => x - y).join(); cross.set(k, (cross.get(k) || 0) + 1); });
export const members = z => known.filter(i => zone[i] === z), named = z => areas.find(a => a.i === +z)?.n ?? 'Outras';
export const reachOf = i => new Set([zone[i], ...notesOf(i).map(j => zone[j])].filter(z => z >= 0)).size;
export const spreadOf = i => new Set(notesOf(i).map(j => zone[j]).filter(z => z >= 0)).size;

// O que os painéis mostram. Cada linha tem um alvo: {node}, {area} ou {group, area?}.
const order = list => [...list].sort((a, b) => label(a).localeCompare(label(b), 'pt-BR'));
const row = (i, value) => ({key: 'n' + i, label: label(i), value, color: paintOf(i), heat: heatOf(i), ring: isTag(i), target: {node: i}});
const block = (title, rows, note) => ({title, rows, note});
const filled = list => list.filter(b => b.rows.length);
const pick = known.filter(i => !isIndex(i));

const warmthOf = z => median(members(z).map(i => age[i]));
export function groupIds({group, area}) {
  if (group[0] === 'h') return known.filter(i => step(age[i]) === +group[1]);
  const from = area === undefined ? known : members(area);
  return group === 'outras' ? members(-1) : from.filter(group === 'soltas' ? alone : thin);
}
const attention = area => [['soltas', 'Sem ligação com outra nota'], ['poucas', 'Com menos de 3 tags']]
  .map(([group, text]) => ({key: group, label: text, value: groupIds({group, area}).length, color: REST, target: {group, area}})).filter(r => r.value);

export function view(t) {
  if (t.node !== undefined) {
    const i = t.node, list = order([...near[i]].filter(j => N[j].n)), hidden = near[i].size - list.length;
    return {title: label(i), color: paintOf(i), heat: heatOf(i), ring: isTag(i), badge: zone[i] >= 0 ? named(zone[i]) : isTag(i) ? 'Tag' : 'Nota',
      text: plural(near[i].size, 'ligação', 'ligações') + (hidden ? `, ${hidden} sem nome` : '') + (age[i] >= 0 ? `. ${isTag(i) ? 'Usada em nota alterada' : 'Alterada'} ${ago(age[i])}` : ''),
      blocks: filled([block('Notas', list.filter(j => !isTag(j)).map(j => row(j))), block('Assuntos', list.filter(isTag).map(j => row(j)))])};
  }
  if (t.area !== undefined) {
    const a = areas.find(a => a.i === t.area), list = members(a.i), uses = i => notesOf(i).filter(j => zone[j] === a.i).length;
    const inner = L.filter(([x, y]) => !isTag(x) && !isTag(y) && zone[x] === a.i && zone[y] === a.i).length;
    const talks = [...cross].filter(([k]) => k.split(',').includes(String(a.i))).sort((x, y) => y[1] - x[1]).map(([k, n]) => {
      const o = areas.find(z => z.i === +k.split(',').find(z => +z !== a.i)); return {key: 'a' + o.i, label: o.n, value: n, color: o.c, heat: warmth(warmthOf(o.i)), target: {area: o.i}};
    });
    return {title: a.n, color: a.c, heat: warmth(warmthOf(a.i)), badge: 'Área', text: `${plural(list.length, 'nota', 'notas')} e ${plural(inner, 'ligação', 'ligações')} entre elas` + (dated ? `. Metade foi alterada ${ago(warmthOf(a.i))}${warmthOf(a.i) >= 1 ? ' ou depois' : ''}` : ''), blocks: filled([
      block('Assuntos principais', sortBy(tags, uses).slice(0, 6).map(([i, n]) => row(i, n)), 'Tags, por número de notas'),
      block('Notas mais ligadas', sortBy(list.filter(i => !isIndex(i)), i => notesOf(i).length).slice(0, 6).map(([i, n]) => row(i, n))),
      block('Conversa com', talks, 'Ligações com outras áreas'), block('Pedem atenção', full ? attention(a.i) : [])])};
  }
  if (t.group[0] === 'h') {
    const h = HEAT[+t.group[1]], ids = groupIds(t).sort((a, b) => age[a] - age[b]);
    return {title: h.n, text: 'Notas pela data da última alteração', color: h.c, badge: plural(ids.length, 'nota', 'notas'), blocks: [block('Notas', ids.map(i => row(i, ago(age[i]))))]};
  }
  const [title, text] = {outras: ['Outras', 'Pastas com poucas notas ou sem cor própria'], soltas: ['Notas soltas', 'Não ligam nem são ligadas a outra nota'],
    poucas: ['Poucas tags', 'O mínimo são 3: área, assunto e propósito']}[t.group], ids = groupIds(t);
  return {title, text, color: REST, badge: t.area === undefined ? plural(ids.length, 'nota', 'notas') : named(t.area), blocks: [block('Notas', order(ids).map(i => row(i)))]};
}

const size = areas.map(a => ({a, n: members(a.i).length})).sort((x, y) => y.n - x.n), others = members(-1).length, most = Math.max(...size.map(x => x.n), others);
export const blank = notes.length - known.length;
export const areaRows = size.map(({a, n}) => ({key: 'a' + a.i, label: a.n, value: n, color: a.c, heat: warmth(warmthOf(a.i)), share: n / most * 100, target: {area: a.i}}));
if (others) areaRows.push({key: 'outras', label: 'Outras', value: others, color: REST, heat: warmth(warmthOf(-1)), share: others / most * 100, target: {group: 'outras'}});

export const summary = [];
{
  const top = size[0], pair = [...cross].sort((x, y) => y[1] - x[1])[0];
  if (top) summary.push(`${top.a.n} é a maior área: ${top.n} das ${known.length} notas ${full ? '' : 'com nome '}(${Math.round(top.n / known.length * 100)}%).`);
  if (pair) { const [x, y] = pair[0].split(',').map(named); summary.push(`${x} e ${y} são as áreas que mais conversam, com ${plural(pair[1], 'ligação', 'ligações')}.`); }
  const loose = size.map(({a, n}) => ({a, n, s: members(a.i).filter(alone).length})).filter(x => x.s / x.n >= .25).sort((x, y) => y.s / y.n - x.s / x.n)[0];
  if (loose) summary.push(`${loose.a.n} é a mais solta: ${loose.s} de ${loose.n} notas não ligam a nenhuma outra.`);
}
export const noteBlocks = filled([
  block('Mais ligadas', sortBy(pick, i => notesOf(i).length).slice(0, 6).map(([i, n]) => row(i, n)), 'Ligações com outras notas, sem contar os índices (MOC)'),
  block('Pontes entre áreas', sortBy(pick, reachOf).filter(x => x[1] > 1).sort((a, b) => b[1] - a[1] || notesOf(b[0]).length - notesOf(a[0]).length).slice(0, 5).map(([i, n]) => row(i, `${n} áreas`))),
  block('Pedem atenção', full ? attention() : [])]);
export const tagBlocks = filled([
  block('Mais usados', sortBy(tags, i => notesOf(i).length).slice(0, 8).map(([i, n]) => row(i, n)), 'Tags, por número de notas'),
  block('Cruzam áreas', sortBy(tags, spreadOf).filter(x => x[1] > 1).sort((a, b) => b[1] - a[1] || near[b[0]].size - near[a[0]].size).slice(0, 6).map(([i, n]) => row(i, `${n} áreas`)))]);

export const areaHeat = z => warmth(warmthOf(z));
const perStep = HEAT.map((_, k) => groupIds({group: 'h' + k}).length), top = Math.max(1, ...perStep);
const byAge = pick.filter(i => age[i] >= 0).sort((a, b) => age[a] - age[b]);
export const heatBlocks = dated ? filled([
  block('Última alteração', HEAT.map((h, k) => ({key: 'h' + k, label: h.n, value: perStep[k], color: h.c, share: perStep[k] / top * 100, target: {group: 'h' + k}})), 'Quantas notas em cada faixa'),
  block('Áreas, da mais quente à mais fria', areas.map(a => [a, warmthOf(a.i)]).filter(x => x[1] >= 0).sort((x, y) => x[1] - y[1]).map(([a, d]) => ({key: 'a' + a.i, label: a.n, value: ago(d), color: warmth(d), target: {area: a.i}})), 'Metade das notas da área mudou nesse prazo'),
  block('Muito ligadas e paradas', sortBy(byAge.filter(i => age[i] > 90), i => notesOf(i).length).filter(x => x[1] > 2).slice(0, 5).map(([i]) => ({...row(i, ago(age[i])), color: heatOf(i)})), 'Outras notas dependem delas: vale revisar'),
  block('Alteradas por último', byAge.slice(0, 5).map(i => ({...row(i, ago(age[i])), color: heatOf(i)})))]) : [];

// Busca: sem acento e sem maiúscula. O nome exato vem primeiro; começo do nome vale mais que começo de palavra, que vale mais que o meio.
export const norm = s => s.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
const uses = i => notesOf(i).length;
const pool = [...areaRows.map(r => ({...r, kind: 'Áreas', weight: r.target.group ? 0 : r.value})), ...[...tags, ...known].map(i => ({...row(i, uses(i)), kind: isTag(i) ? 'Tags' : 'Notas', weight: uses(i)}))]
  .map(r => ({...r, plain: norm(r.label).replace(/^#/, '')}));
export function search(text) {
  const q = norm(text.trim()), only = q.startsWith('#'), term = only ? q.slice(1) : q, words = term.split(/\s+/).filter(Boolean);
  const from = pool.filter(r => !only || r.kind === 'Tags');
  const rank = r => !term ? 1 : r.plain === term ? 5 : r.plain.startsWith(term) ? 4 : r.plain.split(/[^a-z0-9.+]+/).some(w => w.startsWith(term)) ? 3 : r.plain.includes(term) ? 2 : words.every(w => r.plain.includes(w)) ? 1 : 0;
  const hits = from.map(r => ({...r, rank: rank(r)})).filter(r => r.rank && (term || only || !/\bMOC\b/.test(r.label))).sort((a, b) => b.rank - a.rank || b.weight - a.weight || a.label.localeCompare(b.label, 'pt-BR'));
  return ['Áreas', 'Tags', 'Notas'].map(kind => { const list = hits.filter(r => r.kind === kind); return {kind, best: list[0]?.rank ?? 0, rows: list.slice(0, only ? 30 : term ? 7 : 5)}; })
    .filter(s => s.rows.length).sort((a, b) => b.best - a.best);
}
// O que falta digitar para chegar ao nome sugerido
export function completion(text, name) {
  const q = norm(text), n = norm(name); if (!q.trim() || q !== q.trimStart()) return '';
  return n.startsWith(q) ? name.slice(text.length) : n.startsWith('#' + q) ? name.slice(text.length + 1) : '';
}
