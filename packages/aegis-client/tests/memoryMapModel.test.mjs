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

const link = (id, from, to, extra = {}) => ({ id, from, to, label: 'uses', ended: false, validFrom: null, validUntil: null, createdAt: '2021-01-01T00:00:00Z', certainty: null, facts: [], ...extra });
const node = (id, name, kind, text = 'Um fato.') => ({ id, name, aliases: [], kind, isOwner: false, createdAt: '2020-01-01T00:00:00Z', facts: [fact(`f-${id}`, text)], mentions: [] });
const groupOf = (built, id) => built.groups[built.stars[built.indexById.get(id)].group];

test('a community needs at least three stars linked without the owner', () => {
  const data = memoryData({ count: 8 });
  data.links = [link('a', 'n0', 'n1'), link('b', 'n1', 'n2'), link('c', 'n4', 'n5')];
  const built = model.buildMapModel(data);
  assert.equal(groupOf(built, 'n0'), groupOf(built, 'n2'));
  assert.equal(groupOf(built, 'n0').community, true);
  assert.equal(groupOf(built, 'n0').members.length, 3);
  assert.equal(groupOf(built, 'n4').community, false, 'two linked stars are too few');
});

test('a link to the owner does not join two memories into one community', () => {
  const data = memoryData({ count: 4 });
  data.links = [link('x', 'owner', 'n0'), link('y', 'owner', 'n1'), link('z', 'owner', 'n2')];
  const built = model.buildMapModel(data);
  assert.ok(built.groups.every(group => !group.community));
});

test('everyone else goes by the family of the kind, each with its caption', () => {
  const data = memoryData({ count: 0 });
  data.nodes.push(node('p1', 'Alfa', 'PERSON'), node('p2', 'Beta', 'PET'), node('l1', 'Gama', 'PLACE'), node('t1', 'Delta', 'SOFTWARE'), node('t2', 'Épsilon', 'PROJECT'), node('e1', 'Zeta', 'EVENT'), node('u1', 'Eta', 'algo-novo'), node('u2', 'Teta', null));
  const built = model.buildMapModel(data);
  const caption = id => groupOf(built, id).caption;
  assert.equal(caption('p1'), 'Pessoas'); assert.equal(caption('p2'), 'Pessoas');
  assert.equal(caption('l1'), 'Lugares');
  assert.equal(caption('t1'), 'Coisas e projetos'); assert.equal(caption('t2'), 'Coisas e projetos');
  assert.equal(caption('e1'), 'Eventos');
  assert.equal(caption('u1'), 'Coisas e projetos', 'unknown kinds stay with the things');
});

test('the common English kinds of the server map to the looks, the unknown stays neutral', () => {
  for (const [kind, name] of [['PERSON', 'Pessoa'], ['PET', 'Animal'], ['ANIMAL', 'Animal'], ['PLACE', 'Lugar'], ['PROJECT', 'Projeto'], ['EVENT', 'Evento'], ['DEVICE', 'Coisa'], ['SOFTWARE', 'Coisa'], ['SERVICE', 'Coisa'], ['GAME', 'Coisa'], ['ORGANIZATION', 'Organização'], ['TEAM', 'Organização']]) {
    assert.equal(labels.kindName(kind), name, kind);
    assert.equal(labels.kindLook(kind).known, true, kind);
  }
  assert.equal(labels.kindLook('FLORB').known, false);
  assert.ok(labels.kindLook('FLORB').hue && labels.kindLook('FLORB').icon);
});

test('a link still in force is not ended, an ended one is, and a past month uses its own date', () => {
  const data = memoryData({ count: 2 });
  data.links = [link('live', 'n0', 'n1', { validUntil: '2026-12-31T00:00:00Z' }), link('over', 'n0', 'n1', { ended: true, validUntil: '2025-03-01T00:00:00Z' })];
  const built = model.buildMapModel(data);
  const [live, over] = built.links;
  const now = built.monthMax;
  assert.equal(model.linkEnded(live, now, now), false, 'valid until the end of the month, the server says not ended');
  assert.equal(model.linkEnded(over, now, now), true);
  assert.equal(model.linkEnded(over, model.monthOf('2025-02-10T00:00:00Z'), now), false, 'before it stopped');
  assert.equal(model.linkEnded(over, model.monthOf('2025-04-10T00:00:00Z'), now), true, 'after it stopped');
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

test('a node that only appears in a link is still a star, so its link is kept', () => {
  const data = memoryData({ count: 4 });
  data.nodes.push({ id: 'bare', name: 'Sem fatos', aliases: [], kind: 'PLACE', isOwner: false, createdAt: '2020-01-01T00:00:00Z', facts: [], mentions: [] });
  data.nodes.push({ id: 'lonely', name: 'Sozinho', aliases: [], kind: 'PLACE', isOwner: false, createdAt: '2020-01-01T00:00:00Z', facts: [], mentions: [] });
  data.links = [link('x', 'n0', 'bare')];
  const built = model.buildMapModel(data);
  assert.ok(built.indexById.has('bare'), 'linked node kept');
  assert.equal(built.links.length, 1);
  assert.ok(!built.indexById.has('lonely'), 'a node with nothing at all stays out');
});

// Groups sent by the server: the star sits in its primary group, every group it belongs to is listed.
const serverGroup = (key, kind, members, extra = {}) => ({ key, kind, entityId: null, label: key, featured: false, members, ...extra });
test('server groups place each star in its primary group and list every membership', () => {
  const data = memoryData({ count: 6 });
  data.groups = [
    serverGroup('e:n0', 'entity', ['n0', 'n1', 'n2'], { entityId: 'n0', label: 'Ana Exemplo', featured: true }),
    serverGroup('t:jogo', 'type', ['n1', 'n3', 'n4', 'n5', 'owner', 'ghost'])
  ];
  data.nodes.find(node => node.id === 'n1').group = 'e:n0';
  const built = model.buildMapModel(data);
  const entity = built.groups.find(group => group.key === 'e:n0');
  assert.equal(entity.caption, 'Ana Exemplo');
  assert.equal(entity.featured, true);
  assert.deepEqual(entity.members, [built.indexById.get('n0'), built.indexById.get('n1'), built.indexById.get('n2')]);
  const star = built.stars[built.indexById.get('n1')];
  assert.equal(built.groups[star.group].key, 'e:n0', 'primary group is the one the server names');
  assert.deepEqual(star.groups.map(index => built.groups[index].key), ['e:n0', 't:jogo']);
  assert.ok(built.groups.every(group => !group.members.includes(built.owner)), 'the owner is never a member');
  assert.ok(!built.groups.some(group => group.members.length === 0), 'unknown members are dropped');
});

test('stars without a server primary group fall to the families, and a new kind still gets a group', () => {
  const data = memoryData({ count: 5 });
  data.groups = [serverGroup('t:lugar-novo', 'type', ['n0', 'n1'])];
  const built = model.buildMapModel(data);
  for (const star of built.stars) if (!star.isOwner) assert.ok(star.group >= 0, `${star.name} has a group`);
  const family = built.groups[built.stars[built.indexById.get('n3')].group];
  assert.equal(family.key.startsWith('f:'), true);
  assert.equal(built.groups.find(group => group.key === 't:lugar-novo').kind, 'type');
  assert.equal(built.groups.find(group => group.key === 't:lugar-novo').community, false);
});

test('a member listed twice is counted once and a missing groups field keeps today\'s families', () => {
  const data = memoryData({ count: 4 });
  data.groups = [serverGroup('b:amigo', 'bond', ['n0', 'n0', 'n1'])];
  assert.equal(model.buildMapModel(data).groups.find(group => group.key === 'b:amigo').members.length, 2);
  const plain = model.buildMapModel(memoryData({ count: 4 }));
  assert.ok(plain.groups.every(group => group.featured === false));
});

test('searchGroups finds group names, featured first, and stays empty for a blank query', () => {
  const data = memoryData({ count: 6 });
  data.groups = [
    serverGroup('b:amigo', 'bond', ['n0', 'n1'], { label: 'Amigos do dono' }),
    serverGroup('t:amigo', 'type', ['n2', 'n3', 'n4'], { label: 'Amigo de viagem', featured: true })
  ];
  const built = model.buildMapModel(data);
  assert.deepEqual(model.searchGroups(built, 'amig').map(group => group.key), ['t:amigo', 'b:amigo']);
  assert.deepEqual(model.searchGroups(built, '   '), []);
});
