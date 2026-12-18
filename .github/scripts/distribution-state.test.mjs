// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import assert from 'node:assert/strict';
import test from 'node:test';
import { GitHubError, historicalFloor } from './distribution-state.mjs';

import { githubFixture } from './distribution-state.fixture.mjs';
export const planFor = (version, runId = '2') => ({ schema: 2, version, runId, sha: 'a'.repeat(40), sourceCommit: 'a'.repeat(40), sourceVersion: '0.7.2',
  kind: 'normal', publishedAt: '2026-10-23T00:00:00.000Z', compatibility: { api: 1, nodeData: 1 }, platform: 'both' });

test('durable allocation never derives installation code from public preview number', async () => {
  const f = githubFixture();
  const first = await f.state.reserve(planFor('0.7.2-unstable.4'));
  const second = await f.state.reserve(planFor('0.7.2-unstable.5', '3'));
  const rollback = await f.state.reserve({ ...planFor('0.7.2-unstable.5.rollback.1', '4'), kind: 'rollback', rollbackOf: second.version, restoresVersion: first.version });
  const next = await f.state.reserve(planFor('0.7.2-unstable.6', '5'));
  const stable = await f.state.reserve(planFor('0.7.2', '6'));
  assert.deepEqual([first, second, rollback, next, stable].map(item => item.versionCode), [7002002, 7002003, 7002004, 7002005, 7002999]);
  assert.equal((await f.state.read()).ledger.reservations.length, 5);
});
test('concurrent reservation commits cannot reuse a code or version', async () => {
  const f = githubFixture();
  const results = await Promise.allSettled([f.state.reserve(planFor('0.7.2-unstable.2')), f.state.reserve(planFor('0.7.2-unstable.2', '3'))]);
  assert.equal(results.filter(item => item.status === 'fulfilled').length, 1);
  assert.equal((await f.state.read()).ledger.highWaterMark, historicalFloor + 1);
  const reserved = results.find(item => item.status === 'fulfilled').value;
  const { versionCode, ...identity } = reserved;
  assert.deepEqual(await f.state.reserve(identity), reserved, 'same reservation identity is idempotent');
  await assert.rejects(f.state.reserve({ ...identity, sha: 'b'.repeat(40) }), /already reserved/);
});
test('failure after reservation consumes version/code and a new event increases both', async () => {
  const f = githubFixture();
  const failedBuild = await f.state.reserve(planFor('0.7.2-unstable.2'));
  await assert.rejects(f.state.reserve(planFor('0.7.2-unstable.2', '3')));
  const next = await f.state.reserve(planFor('0.7.2-unstable.3', '4'));
  assert.ok(next.versionCode > failedBuild.versionCode);
  await assert.rejects(f.state.reserve(planFor('0.7.2-unstable.1', '5')), /must follow/);
});
test('failed rollback reservation is consumed and the next event can recover the same published faulty distribution', async () => {
  const f = githubFixture();
  const restored = await f.state.reserve(planFor('0.7.2-unstable.4', '4'));
  const faulty = await f.state.reserve(planFor('0.7.2-unstable.5', '5'));
  await f.state.recommend(faulty, { version: faulty.version, versionCode: faulty.versionCode });
  const identity = { kind: 'rollback', rollbackOf: faulty.version, restoresVersion: restored.version };
  const failed = await f.state.reserve({ ...planFor('0.7.2-unstable.5.rollback.1', '6'), ...identity });
  assert.equal(JSON.parse(f.files()['latest.json']).version, faulty.version, 'A failed build does not publish its recovery.');
  const recovered = await f.state.reserve({ ...planFor('0.7.2-unstable.5.rollback.2', '7'), ...identity });
  assert.ok(recovered.versionCode > failed.versionCode);
  await f.state.recommend(recovered, { version: recovered.version, versionCode: recovered.versionCode, ...identity });
  const ledger = (await f.state.read()).ledger;
  assert.equal(ledger.reservations.length, 4);
  assert.equal(ledger.reservations[2].version, failed.version);
  assert.equal(JSON.parse(f.files()['latest.json']).rollbackOf, faulty.version);
});
test('atomic recommendation keeps previous latest through a failed ref update', async () => {
  const f = githubFixture(), one = await f.state.reserve(planFor('0.7.2-unstable.2'));
  const manifest = { version: one.version, versionCode: one.versionCode, bytes: 'verified' };
  await f.state.recommend(one, manifest);
  const before = f.files()['latest.json'];
  const two = await f.state.reserve(planFor('0.7.2-unstable.3', '3'));
  f.setFailure((path, method) => method === 'PATCH');
  await assert.rejects(f.state.recommend(two, { ...manifest, version: two.version, versionCode: two.versionCode }), GitHubError);
  assert.equal(f.files()['latest.json'], before);
  f.setFailure();
  await f.state.recommend(two, { ...manifest, version: two.version, versionCode: two.versionCode });
  assert.equal(JSON.parse(f.files()['latest.json']).version, two.version);
  await assert.rejects(f.state.recommend(one, manifest), /cannot regress/);
});
test('reservation preserves current manifest, pointer retries are idempotent and metadata immutable', async () => {
  const f = githubFixture(), one = await f.state.reserve(planFor('0.7.2-unstable.2'));
  const manifest = { version: one.version, versionCode: one.versionCode };
  const head = await f.state.recommend(one, manifest);
  assert.equal(await f.state.recommend(one, manifest), head);
  await assert.rejects(f.state.recommend(one, { ...manifest, tampered: true }), /cannot change/);
  await f.state.reserve(planFor('0.7.2-unstable.3', '3'));
  assert.deepEqual(JSON.parse(f.files()['latest.json']), manifest);
  assert.equal(f.calls.some(call => call.body?.force === true), false);
});

test('Fedora and other recommended manifests move in one Git ref update', async () => {
  const f = githubFixture();
  const first = await f.state.reserve({ ...planFor('0.7.2-unstable.2'), fedora: true });
  const manifest = plan => ({ version: plan.version, versionCode: plan.versionCode });
  const fedora = plan => ({ schema: 1, version: plan.version, sourceCommit: plan.sourceCommit });
  const start = f.calls.length;
  const head = await f.state.recommend(first, manifest(first), fedora(first));
  const written = f.calls.slice(start);
  assert.deepEqual(written.find(call => call.path === 'git/trees').body.tree.map(entry => entry.path),
    ['ledger.json', 'latest.json', 'fedora-rpm.json']);
  assert.equal(written.filter(call => call.method === 'PATCH').length, 1);
  assert.equal(await f.state.recommend(first, manifest(first), fedora(first)), head);
  await assert.rejects(f.state.recommend(first, manifest(first)), /determines whether Fedora/);
  await assert.rejects(f.state.recommend(first, manifest(first), { ...fedora(first), tampered: true }), /Fedora version cannot change/);

  const second = await f.state.reserve({ ...planFor('0.7.2-unstable.3', '3'), fedora: true });
  f.setFailure((path, method) => method === 'PATCH');
  await assert.rejects(f.state.recommend(second, manifest(second), fedora(second)), GitHubError);
  assert.deepEqual(JSON.parse(f.files()['latest.json']), manifest(first));
  assert.deepEqual(JSON.parse(f.files()['fedora-rpm.json']), fedora(first));
  f.setFailure();
  await f.state.recommend(second, manifest(second), fedora(second));
  assert.deepEqual(JSON.parse(f.files()['latest.json']), manifest(second));
  assert.deepEqual(JSON.parse(f.files()['fedora-rpm.json']), fedora(second));
  await assert.rejects(f.state.recommend(first, manifest(first), fedora(first)), /cannot regress/);

  const rollback = await f.state.reserve({ ...planFor('0.7.2-unstable.3.rollback.1', '4'), kind: 'rollback' });
  await f.state.recommend(rollback, manifest(rollback));
  assert.deepEqual(JSON.parse(f.files()['latest.json']), manifest(rollback));
  assert.deepEqual(JSON.parse(f.files()['fedora-rpm.json']), fedora(second));
});
