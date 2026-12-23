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
