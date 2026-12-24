// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

// Invented data only: every name, fact and date here is made up for tests.
const KINDS = ['pessoa', 'animal', 'projeto', 'lugar', 'coisa', 'evento', null, 'categoria-nova'];
const PREDICATES = ['friend_of', 'lives_in', 'owns', 'works_at', 'FAVORITE_THING', 'uses'];

export function fact(id, text, createdAt = '2026-03-10T12:00:00Z', extra = {}) {
  return { id, text, createdAt, validFrom: null, validUntil: null, saidBy: null, certainty: null, ...extra };
}

// Owner in the centre, `count` memories around it, links within small communities.
export function memoryData({ count = 12, owner = true, unlinked = 0, truncated = false, ended = 0, seedName = 'Memória' } = {}) {
  const nodes = [];
  if (owner) {
    nodes.push({
      id: 'owner', name: 'Dona Exemplo', aliases: [], kind: 'pessoa', isOwner: true, createdAt: '2019-01-05T00:00:00Z',
      facts: [fact('of1', 'Gosta de café.', '2019-02-01T00:00:00Z')], mentions: []
    });
  }
  for (let i = 0; i < count; i++) {
    const kind = KINDS[i % KINDS.length];
    nodes.push({
      id: `n${i}`, name: `${seedName} ${i}`, aliases: i % 3 === 0 ? [`Apelido ${i}`] : [], kind,
      isOwner: false, createdAt: `202${i % 6}-0${(i % 9) + 1}-15T00:00:00Z`,
      facts: Array.from({ length: (i % 4) + 1 }, (_, k) => fact(`f${i}-${k}`, `Fato ${i} número ${k}.`, `202${i % 6}-0${(i % 9) + 1}-20T00:00:00Z`)),
      mentions: i % 5 === 0 ? [fact(`m${i}`, `Texto que cita ${seedName} ${i}.`, '2026-06-01T00:00:00Z')] : []
    });
  }
  const links = [];
  for (let i = 0; i < count; i++) {
    if (owner && i % 4 === 0) links.push({ id: `lo${i}`, from: 'owner', to: `n${i}`, label: 'friend_of', ended: false, validFrom: null, validUntil: null, createdAt: '2020-01-01T00:00:00Z', certainty: 'firm', facts: [] });
    if (i + 1 < count && i % 3 !== 2) {
      const isEnded = ended > 0 && i < ended;
      links.push({
        id: `l${i}`, from: `n${i}`, to: `n${i + 1}`, label: PREDICATES[i % PREDICATES.length], ended: isEnded,
        validFrom: null, validUntil: isEnded ? '2025-01-01T00:00:00Z' : null, createdAt: `202${i % 6}-01-01T00:00:00Z`,
        certainty: i % 7 === 0 ? 'tentative' : 'firm', facts: [`f${i}-0`]
      });
    }
  }
  const unlinkedFacts = Array.from({ length: unlinked }, (_, i) => fact(`u${i}`, `Lembrança solta ${i}.`, '2024-04-01T00:00:00Z'));
  return { generatedAt: '2026-12-23T10:00:00Z', truncated, nodes, links, unlinked: unlinkedFacts };
}

const iso = (m, d = 15) => `${m}-${String(d).padStart(2, '0')}T12:00:00Z`;
const GEN = (n, seed) => { let s = seed; return () => { s = (s * 1664525 + 1013904223) >>> 0; return s / 4294967296; }; };
// Realistic shape: English upper-case kinds, null certainty and saidBy, codes as predicates, long names, a homonym, unlinked facts.
export function realisticData() {
  const R = GEN(1, 4242), pick = a => a[Math.floor(R() * a.length)];
  const kinds = ['PERSON', 'PERSON', 'PERSON', 'PERSON', 'PET', 'ANIMAL', 'PLACE', 'PLACE', 'PROJECT', 'EVENT', 'DEVICE', 'SOFTWARE', 'SERVICE', 'ORGANIZATION', 'GAME', 'TEAM', 'RECIPE', null, 'person', 'Place'];
  const given = ['Alvaro', 'Bianca', 'Caetano', 'Dalila', 'Emanuel', 'Fabiola', 'Gaspar', 'Helena', 'Ivo', 'Janaina', 'Kleber', 'Lorena', 'Murilo', 'Nadia', 'Otavio', 'Priscila', 'Quintino', 'Rosana', 'Silvio', 'Tereza'];
  const things = ['Horta da Varanda', 'Oficina de Cerâmica', 'Aplicativo de Receitas', 'Servidor de Fotos', 'Roteador da Sala', 'Jogo de Tabuleiro Estelar', 'Time de Vôlei do Bairro', 'Cooperativa de Bicicletas Urbanas do Centro Histórico', 'Mercado Municipal', 'Parque das Palmeiras', 'Festa Junina da Rua', 'Curso de Astronomia', 'Biblioteca Comunitária', 'Gato Mingau', 'Cachorra Pimenta', 'Papagaio Zeca', 'Câmera Antiga', 'Projeto Telescópio', 'Padaria Sol Nascente', 'Ateliê Linha Fina', 'Clube de Xadrez', 'Viagem à Serra', 'Casa da Praia', 'Estação Meteorológica'];
  const names = [...given.map((g, i) => (i === 3 ? g : g + ' ' + pick(['Souza', 'Prado', 'Menezes', 'Albuquerque de Vasconcelos'])))];
  names.push('Marina Costa', 'Marina Costa');          // a homonym
  const all = [...names, ...things];
  const nodes = [{ id: 'dona', name: 'Dona Exemplo', aliases: [], kind: 'PERSON', isOwner: true, createdAt: '2020-01-10T00:00:00Z', facts: [], mentions: [] }];
  all.slice(0, 47).forEach((name, i) => {
    const kind = i < names.length ? (i % 9 === 8 ? 'PET' : 'PERSON') : pick(kinds);
    const m = 1 + Math.floor(R() * 60), y = 2021 + Math.floor(m / 12), mm = (m % 12) + 1;
    const nf = Math.floor(Math.pow(R(), 1.8) * 9);
    nodes.push({
      id: `n${i}`, name, aliases: i % 7 === 0 ? [`Apelido ${i}`] : [], kind, isOwner: false, createdAt: iso(`${y}-${String(mm).padStart(2, '0')}`, 1),
      facts: Array.from({ length: nf }, (_, k) => ({ id: `n${i}f${k}`, text: pick(['Gosta de passear aos sábados', 'Mudou de endereço', 'Prefere chá a café', 'Guardou as cartas antigas', 'Está aprendendo a nadar', 'Combinou de voltar em junho', 'Tem uma coleção de selos', 'Foi visto na feira de domingo']) + (R() < .3 ? ` (${k})` : ''), createdAt: iso(`${Math.min(2026, y + (k % 3 === 0 ? 1 : 0))}-${String(((mm + k) % 12) + 1).padStart(2, '0')}`, 5), validFrom: null, validUntil: null, saidBy: null, certainty: null })),
      mentions: []
    });
  });
  const preds = ['friend_of', 'FRIEND_OF', 'lives_in', 'uses', 'develops', 'part_of', 'owns', 'REMINDER_ABOUT', 'follow_up_with', 'SCHEDULED_FOR', 'mentioned_in', 'works_at'];
  const links = []; const seen = new Set();
  const add = (a, b, i) => { const k = a + '|' + b; if (a === b || seen.has(k)) return; seen.add(k); const p = pick(preds); links.push({ id: `l${i}`, from: a, to: b, label: p, ended: R() < .1, validFrom: null, validUntil: null, createdAt: iso('2023-05', 3), certainty: null, facts: p === 'REMINDER_ABOUT' ? [`n${(i % 40)}f0`] : [] }); };
  let li = 0;
  for (let i = 0; i < 17; i++) add('dona', `n${Math.floor(R() * 46)}`, li++);
  const chain = [[1, 2], [2, 3], [3, 4], [10, 11], [11, 12], [12, 13], [13, 10], [20, 21], [21, 22], [30, 31], [35, 36]];
  for (const [a, b] of chain) add(`n${a}`, `n${b}`, li++);
  const hasFact = new Set(links.flatMap(l => l.facts));
  void hasFact;
  const unlinked = Array.from({ length: 52 }, (_, i) => ({ id: `u${i}`, text: `Lembrança solta número ${i + 1}`, createdAt: iso(`${2022 + (i % 5)}-${String((i % 12) + 1).padStart(2, '0')}`, 9), validFrom: null, validUntil: null, saidBy: null, certainty: null }));
  return { generatedAt: '2026-12-23T10:00:00Z', truncated: false, nodes, links, unlinked };
}
export function sizedData(n) {
  const R = GEN(1, 7 + n), pick = a => a[Math.floor(R() * a.length)];
  const nodes = []; const links = [];
  if (n > 0) nodes.push({ id: 'o', name: 'Dona Exemplo', aliases: [], kind: 'PERSON', isOwner: true, createdAt: '2020-01-10T00:00:00Z', facts: [{ id: 'of', text: 'Gosta de café', createdAt: '2020-02-01T00:00:00Z', validFrom: null, validUntil: null, saidBy: null, certainty: null }], mentions: [] });
  const kinds = ['PERSON', 'PLACE', 'PROJECT', 'EVENT', 'PET', 'SOFTWARE', 'ORGANIZATION', null];
  for (let i = 1; i < n; i++) {
    const m = Math.floor(R() * 70), y = 2020 + Math.floor(m / 12);
    nodes.push({ id: `n${i}`, name: `Estrela ${pick(['Alfa', 'Beta', 'Gama', 'Delta', 'Sigma', 'Lira', 'Vega', 'Nuvem'])} ${i}`, aliases: [], kind: pick(kinds), isOwner: false, createdAt: iso(`${y}-${String((m % 12) + 1).padStart(2, '0')}`, 1), facts: Array.from({ length: 1 + Math.floor(R() * 6) }, (_, k) => ({ id: `n${i}f${k}`, text: `Fato ${k} da estrela ${i}`, createdAt: iso(`${y}-${String((m % 12) + 1).padStart(2, '0')}`, 6), validFrom: null, validUntil: null, saidBy: null, certainty: null })), mentions: [] });
    if (R() < .5) links.push({ id: `lo${i}`, from: 'o', to: `n${i}`, label: 'friend_of', ended: false, validFrom: null, validUntil: null, createdAt: iso('2024-01', 2), certainty: null, facts: [] });
    if (i > 2 && R() < .35) links.push({ id: `l${i}`, from: `n${i}`, to: `n${1 + Math.floor(R() * (i - 1))}`, label: pick(['uses', 'part_of', 'REMINDER_ABOUT']), ended: false, validFrom: null, validUntil: null, createdAt: iso('2024-02', 2), certainty: null, facts: [] });
  }
  return { generatedAt: '2026-12-23T10:00:00Z', truncated: false, nodes, links, unlinked: [] };
}

// A memory as the server sends it with groups: anchors with satellites (entity groups), mixed themes, bonds with the owner,
// type groups, the strongest twelve featured, the rest left to the families. Fictional names built from syllables.
export function groupedData({ entities = 900, facts = 1500, seed = 11, cut = 4 } = {}) {
  const R = GEN(1, seed), pick = a => a[Math.floor(R() * a.length)];
  const syl = ['ma', 'ri', 'lu', 'ta', 'ne', 'po', 'ca', 'vi', 'so', 'de', 'ke', 'bra', 'tin', 'gal', 'fe', 'lo', 'mi', 'zu'];
  const name = () => { const s = Array.from({ length: 2 + Math.floor(R() * 2) }, () => pick(syl)).join(''); return s[0].toUpperCase() + s.slice(1) + (R() < .5 ? ' ' + pick(['Prado', 'Ventura', 'Lima Neto', 'Arruda', 'Cordeiro']) : ''); };
  const placeName = () => pick(['Praça', 'Sítio', 'Ateliê', 'Biblioteca', 'Quadra', 'Padaria', 'Horta']) + ' ' + name().split(' ')[0];
  const thingName = () => pick(['Câmera', 'Bicicleta', 'Violão', 'Telescópio', 'Roteador', 'Jogo', 'Livro']) + ' ' + name().split(' ')[0];
  const KINDS = [['PERSON', 50], ['Pessoa', 5], ['PLACE', 8], ['lugar', 4], ['PROJECT', 9], ['THING', 8], ['coisa', 4], ['EVENT', 5], ['PET', 3], ['ORGANIZATION', 4]];
  const kindPool = KINDS.flatMap(([k, w]) => new Array(w).fill(k));
  const idOf = i => `e${String(i).padStart(4, '0')}`;
  const nodes = [{ id: 'owner', name: 'Dona Exemplo', aliases: [], kind: 'PERSON', isOwner: true, createdAt: '2020-01-10T00:00:00Z', facts: [], mentions: [] }];
  const kindOf = i => pick(kindPool);
  for (let i = 0; i < entities; i++) {
    const kind = kindOf(i);
    const person = /^(PERSON|Pessoa)$/.test(kind);
    nodes.push({ id: idOf(i), name: person ? name() : /^(PLACE|lugar)$/.test(kind) ? placeName() : /^(THING|coisa)$/.test(kind) ? thingName() : kind === 'PET' ? 'Gato ' + name().split(' ')[0] : kind === 'EVENT' ? 'Festa de ' + name().split(' ')[0] : kind === 'ORGANIZATION' ? 'Clube ' + name().split(' ')[0] : 'Projeto ' + name().split(' ')[0], aliases: R() < .08 ? ['Apelido ' + i] : [], kind, isOwner: false, createdAt: iso(`${2021 + Math.floor(R() * 5)}-${String(1 + Math.floor(R() * 12)).padStart(2, '0')}`, 1), facts: [], mentions: [] });
  }
  const real = nodes.slice(1), byId = new Map(nodes.map(n => [n.id, n]));
  const free = real.map(n => n.id);
  const take = k => free.splice(0, Math.min(k, free.length));
  const groups = [], primary = new Map();
  // anchors with satellites
  const scale = Math.min(1, entities / 900), anchors = real.filter(n => /^(PERSON|Pessoa)$/.test(n.kind)).slice(0, Math.max(3, Math.round(10 * scale)));
  anchors.forEach(a => { free.splice(free.indexOf(a.id), 1); });
  const links = []; let li = 0;
  const addLink = (a, b, label, extra = {}) => links.push({ id: `l${li++}`, from: a, to: b, label, ended: false, validFrom: null, validUntil: null, createdAt: iso(`${2022 + Math.floor(R() * 4)}-0${1 + Math.floor(R() * 9)}`, 3), certainty: R() < .15 ? 'tentative' : 'firm', facts: [], ...extra });
  anchors.forEach((a, k) => {
    const sat = take(Math.max(3, Math.round((12 + Math.floor(R() * (k < 3 ? 70 : 30))) * scale)));
    groups.push({ key: `e:${a.id}`, kind: 'entity', entityId: a.id, label: a.name, featured: false, members: [a.id, ...sat] });
    primary.set(a.id, `e:${a.id}`); sat.forEach(s => { primary.set(s, `e:${a.id}`); addLink(a.id, s, pick(['friend_of', 'uses', 'part_of', 'lives_in', 'works_at'])); });
    addLink('owner', a.id, 'friend_of');
  });
  // themes of mixed types
  [['Oficina de cerâmica', 28], ['Clube de xadrez', 22], ['Time de vôlei do bairro', 34]].forEach(([label, k], t) => {
    const m = take(Math.max(5, Math.round(k * scale))); const lead = m[0];
    groups.push({ key: `c:${lead}`, kind: 'theme', entityId: null, label, featured: false, members: m });
    m.forEach((id, i) => { primary.set(id, `c:${lead}`); if (i) addLink(m[Math.floor(R() * i)], id, pick(['part_of', 'uses', 'friend_of'])); });
  });
  // bonds with the owner
  [['b:amigo', 'Amigos', 30], ['b:familia', 'Família', 10], ['b:trabalho', 'Trabalho', 25]].forEach(([key, label, k]) => {
    const m = free.filter(id => /^(PERSON|Pessoa)$/.test(byId.get(id).kind)).slice(0, Math.max(4, Math.round(k * scale)));
    groups.push({ key, kind: 'bond', entityId: null, label, featured: false, members: m });
    m.forEach(id => { primary.set(id, key); addLink('owner', id, key === 'b:familia' ? 'family_of' : 'friend_of'); free.splice(free.indexOf(id), 1); });
  });
  // types: kinds with at least six stars left over
  const left = new Map();
  free.forEach(id => { const k = ({ COISA: 'THING', LUGAR: 'PLACE', PESSOA: 'PERSON' })[byId.get(id).kind.toUpperCase()] ?? byId.get(id).kind.toUpperCase(); left.set(k, [...(left.get(k) ?? []), id]); });
  for (const [k, m] of left) if (m.length >= 6 && k !== 'PERSON') { groups.push({ key: `t:${k.toLowerCase()}`, kind: 'type', entityId: null, label: k[0] + k.slice(1).toLowerCase(), featured: false, members: m }); m.forEach(id => primary.set(id, `t:${k.toLowerCase()}`)); }
  // overlap: a few satellites also belong to a second group
  const entityGroups = groups.filter(g => g.kind === 'entity');
  entityGroups.slice(0, 4).forEach((g, i) => { const other = entityGroups[(i + 1) % entityGroups.length]; g.members.push(...other.members.slice(1, 4).filter(id => !g.members.includes(id))); });
  groups.splice(0, groups.length, ...groups.filter(g => g.members.length >= 2));
  groups.sort((p, q) => q.members.length - p.members.length).slice(0, 12).forEach(g => { g.featured = true; });
  // cross links and a few ended ones
  for (let i = 0; i < Math.floor(entities * .35); i++) addLink(pick(real).id, pick(real).id, pick(['uses', 'part_of', 'friend_of']));
  links.filter(l => l.from === l.to).forEach(l => { l.to = 'owner'; });
  links.slice(0, 25).forEach(l => { l.ended = true; l.validUntil = '2025-03-01T00:00:00Z'; });
  // facts: more for anchors and their satellites
  const weights = real.map(n => 1 + (primary.has(n.id) ? 2 : 0) + (anchors.includes(n) ? 12 : 0) + R() * 2), total = weights.reduce((p, q) => p + q, 0);
  const texts = ['Gosta de passear aos sábados', 'Mudou de endereço', 'Prefere chá a café', 'Guardou as cartas antigas', 'Está aprendendo a nadar', 'Combinou de voltar em junho', 'Tem uma coleção de selos', 'Foi visto na feira de domingo'];
  let fi = 0;
  real.forEach((n, i) => {
    const k = Math.round(facts * weights[i] / total);
    for (let j = 0; j < k && fi < facts; j++, fi++) {
      const told = iso(`${2022 + Math.floor(R() * 5)}-${String(1 + Math.floor(R() * 12)).padStart(2, '0')}`, 1 + Math.floor(R() * 27));
      n.facts.push({ id: `f${fi}`, text: pick(texts) + ` (${fi})`, createdAt: told, validFrom: null, validUntil: null, saidBy: R() < .2 ? 'Dona Exemplo' : null, certainty: R() < .1 ? 'tentative' : 'firm',
        ...(R() < .3 ? { firstToldAt: iso(`${2020 + Math.floor(R() * 2)}-0${1 + Math.floor(R() * 9)}`, 5) } : {}), ...(R() < .1 ? { timeText: 'no verão de 2019' } : {}), ...(R() < .05 ? { ended: true, validUntil: '2024-05-01T00:00:00Z' } : {}) });
    }
  });
  nodes.forEach(n => { n.group = primary.get(n.id) ?? null; });
  // the biggest few were cut by the server: only the latest facts came, the rest is loaded on demand
  const details = {};
  real.slice().sort((p, q) => q.facts.length - p.facts.length).slice(0, cut).forEach(n => {
    const keep = Math.max(3, Math.floor(n.facts.length / 3));
    details[n.id] = { id: n.id, facts: n.facts, mentions: [], links: [], truncated: false };
    n.factCount = n.facts.length; n.linkCount = links.filter(l => l.from === n.id || l.to === n.id).length;
    n.facts = n.facts.slice(0, keep);
  });
  const unlinked = Array.from({ length: 25 }, (_, i) => ({ id: `u${i}`, text: `Lembrança solta número ${i + 1}`, createdAt: iso(`${2023 + (i % 3)}-0${(i % 9) + 1}`, 9), validFrom: null, validUntil: null, saidBy: null, certainty: null }));
  return { data: { generatedAt: '2026-12-24T10:00:00Z', truncated: false, nodes, links, unlinked, groups, hasOwner: true, totalFacts: fi, totalLinks: links.length }, details };
}
