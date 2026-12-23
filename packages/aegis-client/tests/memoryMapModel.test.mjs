// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import assert from 'node:assert/strict';
import test from 'node:test';
import { loadTypeScript } from './loadTypeScript.mjs';
import { memoryData, fact } from './memoryMapFixtures.mjs';

const model = await loadTypeScript('../src/services/memoryMapModel.ts');
const labels = await loadTypeScript('../src/services/memoryMapLabels.ts');

test('owner is the centre, memories without a link fall back to their kind', () => {
  const built = model.buildMapModel(memoryData({ count: 12 }));
  assert.equal(built.owner, built.indexById.get('owner'));
  assert.equal(built.stars[built.owner].group, -1);
  for (const star of built.stars) if (!star.isOwner) assert.ok(star.group >= 0, `${star.name} has a group`);
});

test('communities of linked memories are grouped without the owner', () => {
  const data = memoryData({ count: 6 });
  // Two islands with no owner link between them: n0-n1 and n3-n4 are linked, n2 and n5 stand alone.
  data.links = [
    { id: 'a', from: 'n0', to: 'n1', label: 'uses', ended: false, validFrom: null, validUntil: null, createdAt: '2021-01-01T00:00:00Z', certainty: 'firm', facts: [] },
    { id: 'b', from: 'n3', to: 'n4', label: 'uses', ended: false, validFrom: null, validUntil: null, createdAt: '2021-01-01T00:00:00Z', certainty: 'firm', facts: [] }
  ];
  const built = model.buildMapModel(data);
  const g = name => built.stars[built.indexById.get(name)].group;
  assert.equal(g('n0'), g('n1'));
  assert.equal(g('n3'), g('n4'));
  assert.notEqual(g('n0'), g('n3'));
  const community = built.groups.find(group => group.key.startsWith('c:') && group.members.includes(built.indexById.get('n0')));
  assert.ok(community.members.length === 2);
});

test('a link to the owner does not join two memories into one community', () => {
  const data = memoryData({ count: 4 });
  data.links = [
    { id: 'x', from: 'owner', to: 'n0', label: 'friend_of', ended: false, validFrom: null, validUntil: null, createdAt: '2021-01-01T00:00:00Z', certainty: 'firm', facts: [] },
    { id: 'y', from: 'owner', to: 'n1', label: 'friend_of', ended: false, validFrom: null, validUntil: null, createdAt: '2021-01-01T00:00:00Z', certainty: 'firm', facts: [] }
  ];
  const built = model.buildMapModel(data);
  assert.notEqual(built.stars[built.indexById.get('n0')].group, built.stars[built.indexById.get('n1')].group);
});

test('captions only when a group has one clear known kind', () => {
  const data = memoryData({ count: 0 });
  data.nodes.push(
    { id: 'p1', name: 'Alfa', aliases: [], kind: 'pessoa', isOwner: false, createdAt: '2020-01-01T00:00:00Z', facts: [fact('a', 'Um.')], mentions: [] },
    { id: 'p2', name: 'Beta', aliases: [], kind: 'pessoa', isOwner: false, createdAt: '2020-01-01T00:00:00Z', facts: [fact('b', 'Dois.')], mentions: [] },
    { id: 'z1', name: 'Gama', aliases: [], kind: 'algo-novo', isOwner: false, createdAt: '2020-01-01T00:00:00Z', facts: [fact('c', 'Três.')], mentions: [] },
    { id: 'z2', name: 'Delta', aliases: [], kind: null, isOwner: false, createdAt: '2020-01-01T00:00:00Z', facts: [fact('d', 'Quatro.')], mentions: [] }
  );
  const built = model.buildMapModel(data);
  const captioned = built.groups.filter(group => group.caption);
  assert.deepEqual(captioned.map(group => group.caption), ['Pessoas']);
  // Unknown and missing kinds share one neutral group, with no caption.
  assert.ok(built.groups.some(group => group.caption === null && group.members.length === 2));
});

test('a community of mixed kinds has no caption', () => {
  const data = memoryData({ count: 0 });
  data.nodes.push(
    { id: 'm1', name: 'Ponte', aliases: [], kind: 'pessoa', isOwner: false, createdAt: '2020-01-01T00:00:00Z', facts: [fact('e', 'Um.')], mentions: [] },
    { id: 'm2', name: 'Praça', aliases: [], kind: 'lugar', isOwner: false, createdAt: '2020-01-01T00:00:00Z', facts: [fact('f', 'Dois.')], mentions: [] }
  );
  data.links.push({ id: 'ml', from: 'm1', to: 'm2', label: 'lives_in', ended: false, validFrom: null, validUntil: null, createdAt: '2020-01-01T00:00:00Z', certainty: 'firm', facts: [] });
  const built = model.buildMapModel(data);
  const community = built.groups.find(group => group.members.includes(built.indexById.get('m1')));
  assert.equal(community.members.length, 2);
  assert.equal(community.caption, null);
});

test('unknown kinds still build and keep a neutral look', () => {
  const data = memoryData({ count: 8 });
  const built = model.buildMapModel(data);
  assert.ok(built.stars.some(star => star.kind === 'categoria-nova'));
  assert.equal(labels.kindLook('categoria-nova').known, false);
  assert.equal(labels.kindName('categoria-nova'), null);
});

test('timeline: a memory appears from its month, a link from both ends', () => {
  const built = model.buildMapModel(memoryData({ count: 12 }));
  const early = built.monthMin;
  const visibleEarly = built.stars.filter(star => model.starVisible(star, early)).length;
  const visibleLate = built.stars.filter(star => model.starVisible(star, built.monthMax)).length;
  assert.ok(visibleEarly < visibleLate);
  for (const link of built.links) {
    if (model.linkVisible(link, built, early)) {
      assert.ok(model.starVisible(built.stars[link.a], early) && model.starVisible(built.stars[link.b], early));
    }
  }
});

test('ended links end at their validUntil month, not before', () => {
  const data = memoryData({ count: 6, ended: 1 });
  const built = model.buildMapModel(data);
  const ended = built.links.find(link => link.ended);
  assert.ok(ended);
  assert.equal(model.linkEnded(ended, ended.validUntilMonth - 1, built.monthMax), false);
  assert.equal(model.linkEnded(ended, ended.validUntilMonth, built.monthMax), true);
});

test('facts after the chosen month are hidden in the sheet and do not count', () => {
  const built = model.buildMapModel(memoryData({ count: 6 }));
  const star = built.stars.find(s => s.facts.length > 1);
  const all = model.factsAt(star, built.monthMax).length;
  const none = model.factsAt(star, star.month - 1).length;
  assert.equal(all, star.facts.length);
  assert.equal(none, 0);
});

test('search ignores accents and case, matches aliases, and only visible memories', () => {
  const data = memoryData({ count: 0 });
  data.nodes.push({ id: 'acc', name: 'São Pedro da Conversa', aliases: ['Pedrinho'], kind: 'lugar', isOwner: false, createdAt: '2020-01-01T00:00:00Z', facts: [fact('s', 'Fica perto.')], mentions: [] });
  const built = model.buildMapModel(data);
  assert.equal(model.searchStars(built, 'sao pedro', built.monthMax)[0].name, 'São Pedro da Conversa');
  assert.equal(model.searchStars(built, 'PEDRINHO', built.monthMax)[0].name, 'São Pedro da Conversa');
  assert.deepEqual(model.searchStars(built, 'sao pedro', built.monthMin - 24), []);
});

test('nothing forgotten or superseded is in the model: only what the server sent is shown', () => {
  const data = memoryData({ count: 3 });
  data.links.push({ id: 'dangling', from: 'n0', to: 'ghost', label: 'uses', ended: false, validFrom: null, validUntil: null, createdAt: '2021-01-01T00:00:00Z', certainty: null, facts: [] });
  const built = model.buildMapModel(data);
  assert.ok(built.links.every(link => link.id !== 'dangling'));
});

test('truncation flag is kept for the view', () => {
  assert.equal(model.buildMapModel(memoryData({ truncated: true })).truncated, true);
});
