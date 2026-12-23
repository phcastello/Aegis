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
