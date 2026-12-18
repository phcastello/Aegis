// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

import assert from 'node:assert/strict';
import test from 'node:test';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { basename, join } from 'node:path';
import { tmpdir } from 'node:os';
import { manifest as artifactManifest } from './native-preview.mjs';
import { assemble, publishRecommended, releaseFiles, verifyFinal, verifyPromotion } from './recommended-publish.mjs';

const signature = version => Buffer.from(`untrusted comment: fixture\nsignature\ntrusted comment: timestamp:1\tfile:Aegis.exe\tversion:${version}\nglobal-signature`).toString('base64');
const json = value => JSON.stringify(value, null, 2) + '\n';
function fixture(t, changes = {}) {
  const work = mkdtempSync(join(tmpdir(), 'aegis-recommend-'));
  t.after(() => rmSync(work, { recursive: true, force: true }));
  const android = join(work, 'android'), windows = join(work, 'windows'), directory = join(work, 'release');
  const fedora = changes.fedora ? join(work, 'fedora') : undefined;
  mkdirSync(android); mkdirSync(windows);
  const plan = { schema: 2, version: '0.7.2-unstable.2', versionCode: 7002002, kind: 'normal', sha: 'a'.repeat(40), sourceCommit: 'a'.repeat(40),
    sourceVersion: '0.7.2', compatibility: { api: 1, nodeData: 1 }, publishedAt: '2026-10-23T00:00:00.000Z',
    platform: 'both', branch: 'fix/test', number: 2, repository: 'phcastello/Aegis', runId: '123', controlSha: 'b'.repeat(40), ...changes };
  writeFileSync(join(android, 'Aegis-Android-arm64.apk'), 'signed APK bytes');
  writeFileSync(join(windows, 'Aegis-Windows-x86_64-Setup.exe'), 'signed updater bytes');
  writeFileSync(join(windows, 'Aegis-Windows-x86_64-Setup.exe.sig'), signature(plan.version));
  artifactManifest(android, plan, 'Android-arm64', true); artifactManifest(windows, plan, 'Windows-x86_64', true);
  if (fedora) {
    mkdirSync(fedora);
    const rpm = Buffer.alloc(128);
    Buffer.from('edabeedb', 'hex').copy(rpm);
    writeFileSync(join(fedora, 'Aegis-Fedora-x86_64.rpm'), rpm);
    writeFileSync(join(fedora, 'Aegis-Fedora-x86_64.rpm.sig'), signature(plan.version));
    artifactManifest(fedora, plan, 'Fedora-x86_64', true);
  }
  const result = assemble(directory, android, windows, plan, fedora);
  const releases = new Map(), tags = new Map(), calls = [], recommendations = [];
  let failure;
  const view = value => ({ tag_name: value.tag_name, draft: value.draft, prerelease: value.prerelease, assets: [...value.files.keys()].map(name => ({ name })) });
  function runGh(args) {
    calls.push(args);
    if (failure) { const failed = failure(args); if (failed) return { status: 1, stdout: '', stderr: 'simulated publication interruption' }; }
    const ok = value => ({ status: 0, stdout: value === undefined ? '' : JSON.stringify(value), stderr: '' });
    const absent = () => ({ status: 1, stdout: JSON.stringify({ status: '404', message: 'Not Found' }), stderr: 'HTTP 404' });
    if (args[0] === 'api') {
      if (args[1].endsWith('/releases?per_page=100')) return ok([[...releases.values()].map(view)]);
      if (args[1].includes('/git/ref/tags/')) return tags.has(args[1].split('/').at(-1)) ? ok({ object: { type: 'commit', sha: tags.get(args[1].split('/').at(-1)) } }) : absent();
      const item = releases.get(args[1].split('/').at(-1));
      return item && !item.draft ? ok(view(item)) : absent();
    }
    const [group, command, tag] = args; assert.equal(group, 'release');
    const item = releases.get(tag), files = args.slice(3).filter(path => existsSync(path) && !['--dir'].includes(path));
    if (command === 'create') {
      assert.ok(!item);
      if(tag==='node-preview') assert.ok(recommendations.length, 'Legacy feed advances after complete recommendation.');
      releases.set(tag, { tag_name: tag, draft: args.includes('--draft'), prerelease: args.includes('--prerelease'),
        files: new Map(files.map(path => [basename(path), readFileSync(path)])) });
      tags.set(tag, args[args.indexOf('--target') + 1]);
    } else if (command === 'download') {
      const target = args[args.indexOf('--dir') + 1];
      for (let index = 0; index < args.length; index++) if (args[index] === '--pattern') {
        const name = args[++index]; if (!item.files.has(name)) return absent();
        writeFileSync(join(target, name), item.files.get(name));
      }
    } else if (command === 'upload') {
      assert.ok(!args.includes('--clobber'));
      for (const path of files) { const name = basename(path); assert.ok(!item.files.has(name)); item.files.set(name, readFileSync(path)); }
    } else if (command === 'edit') { item.draft = false; item.prerelease = args.includes('--prerelease=true'); }
    else throw Error(`Unexpected command ${args}`);
    return ok();
  }
  const state = { read: async () => ({ ledger: { reservations: [plan] } }), recommend: async (received, candidate, fedoraManifest) => {
    assert.deepEqual(received, plan); const published = releases.get(`node-v${plan.version}`);
    assert.ok(published && !published.draft); assert.equal(published.files.size, releaseFiles.length);
    for (const name of releaseFiles) assert.ok(published.files.get(name).equals(readFileSync(join(directory, name))));
    if (fedora) {
      const rpmRelease = releases.get(`node-fedora-v${plan.version}`);
      assert.ok(rpmRelease && !rpmRelease.draft);
      assert.deepEqual([...rpmRelease.files.keys()], ['Aegis-Fedora-x86_64.rpm', 'Aegis-Fedora-x86_64.rpm.sig', 'SHA256SUMS']);
      for (const [name, bytes] of rpmRelease.files) assert.ok(bytes.equals(readFileSync(join(directory, 'fedora', name))));
      assert.deepEqual(fedoraManifest, JSON.parse(readFileSync(join(directory, 'fedora-rpm.json'))));
    } else {
      assert.equal(fedoraManifest, undefined);
    }
    recommendations.push(candidate); return 'c'.repeat(40);
  } };
  const publish = (options = {}) => publishRecommended({ directory, plan, state, runGh, ...options });
  return { work, android, windows, fedora, directory, plan, result, releases, tags, calls, recommendations, state, publish,
    setFailure: fn => { failure = fn; } };
}

test('real both-platform plan retains distribution platform and independently validates artifact platform', t => {
  const f = fixture(t);
  const artifact = JSON.parse(readFileSync(join(f.android, 'preview.json')));
  assert.equal(artifact.platform, 'both'); assert.equal(artifact.artifactPlatform, 'Android-arm64');
  verifyFinal(f.android, f.plan, 'Android-arm64');
  assert.equal(f.result.schema, 2); assert.equal(f.result.sourceCommit, f.plan.sha);
  assert.equal(f.result.android.aarch64.versionCode, f.plan.versionCode);
  assert.match(f.result.android.aarch64.sha256, /^[a-f0-9]{64}$/);
  assert.throws(() => verifyFinal(f.android, { ...f.plan, sourceCommit: 'd'.repeat(40) }, 'Android-arm64'), /reservation/);
  writeFileSync(join(f.android, 'Aegis-Android-arm64.apk'), 'tampered');
  assert.throws(() => verifyFinal(f.android, f.plan, 'Android-arm64'), /hash mismatch/);
});
test('publication makes all immutable bytes public and verifies downloads before atomic recommendation', async t => {
  const f = fixture(t); const result = await f.publish();
  assert.equal(result.compatibilityFeed, 'unchanged'); assert.equal(f.recommendations.length, 1);
  assert.ok(!f.calls.some(args => args.includes('--clobber') || args.some(value => value.includes('node-preview'))));
  const before = f.calls.length; await f.publish();
  assert.ok(!f.calls.slice(before).some(args => ['create', 'upload', 'edit'].includes(args[1])), 'same bytes retry is publication no-op');
});
test('Fedora promotion requires the signed RPM and preserves the exact updater feed schema and tag', async t => {
  const f = fixture(t, { fedora: true, version: '0.10.0-unstable.7', versionCode: 10000002, sourceVersion: '0.10.0' });
  assert.throws(() => assemble(f.directory, f.android, f.windows, f.plan), /reservation determines/);
  await f.publish();
  const [name, metadata] = Object.entries(JSON.parse(readFileSync(join(f.directory, 'fedora-rpm.json'))).platforms)[0];
  assert.equal(name, 'linux-x86_64-rpm');
  assert.equal(metadata.url, 'https://github.com/phcastello/Aegis/releases/download/node-fedora-v0.10.0-unstable.7/Aegis-Fedora-x86_64.rpm');
  assert.equal(metadata.signature, signature(f.plan.version));
  assert.match(metadata.sha256, /^[a-f0-9]{64}$/);
  const before = f.calls.length;
  await f.publish();
  assert.ok(!f.calls.slice(before).some(args => ['create', 'upload', 'edit'].includes(args[1])));
});
test('partial Fedora publication leaves both update feeds untouched and resumes with the same public bytes', async t => {
  const f = fixture(t, { fedora: true }), fedoraTag = `node-fedora-v${f.plan.version}`;
  f.setFailure(args => args[1] === 'edit' && args[2] === fedoraTag);
  await assert.rejects(f.publish(), /interruption/);
  assert.equal(f.recommendations.length, 0);
  assert.equal(f.releases.get(fedoraTag).draft, true);
  assert.equal(f.releases.get(`node-v${f.plan.version}`).draft, false);
  const before = f.calls.length;
  f.setFailure(); await f.publish();
  assert.equal(f.recommendations.length, 1);
  assert.deepEqual(f.calls.slice(before).filter(args => ['create', 'upload', 'edit'].includes(args[1])).map(args => args.slice(1, 3)),
    [['edit', fedoraTag]]);
});
test('republished Fedora bytes, signatures or metadata must match the exact reservation', async t => {
  const f = fixture(t, { fedora: true }), rpm = 'Aegis-Fedora-x86_64.rpm';
  await f.publish(); f.recommendations.length = 0;
  const release = f.releases.get(`node-fedora-v${f.plan.version}`);
  const original = release.files.get(rpm);
  release.files.set(rpm, Buffer.from('other bytes'));
  await assert.rejects(f.publish(), /Immutable asset differs/);
  release.files.set(rpm, original);
  writeFileSync(join(f.fedora, `${rpm}.sig`), signature('0.7.2-unstable.1'));
  artifactManifest(f.fedora, f.plan, 'Fedora-x86_64', true);
  assert.throws(() => assemble(f.directory, f.android, f.windows, f.plan, f.fedora), /must bind the exact reserved version/);
  writeFileSync(join(f.directory, 'fedora-rpm.json'), json({ schema: 1 }));
  await assert.rejects(f.publish(), /Fedora manifest differs/);
  assert.equal(f.recommendations.length, 0);
});
test('stable promotion retains its historical code and advances both recommended and legacy stable feed', async t => {
  const f=fixture(t,{version:'0.7.2',versionCode:7002999});
  assert.equal((await f.publish()).compatibilityFeed,'stable');
  assert.equal(f.recommendations.length,1);
  assert.deepEqual(JSON.parse(f.releases.get('node-preview').files.get('latest.json')),f.result);
  const before=f.calls.length;await f.publish();
  assert.ok(!f.calls.slice(before).some(args=>['create','upload','edit'].includes(args[1])));
});
test('stable Fedora follows the same promotion without changing legacy stable installer metadata', async t => {
  const f = fixture(t, { version:'0.10.0', versionCode: 10000999, sourceVersion: '0.10.0', fedora: true });
  assert.equal((await f.publish()).compatibilityFeed, 'stable');
  assert.equal(f.releases.get('node-fedora-v0.10.0').prerelease, false);
  assert.deepEqual(JSON.parse(f.releases.get('node-preview').files.get('latest.json')), f.result);
});
test('partial upload leaves the previous recommendation and resumes only missing immutable assets', async t => {
  const f = fixture(t), tag = `node-v${f.plan.version}`;
  f.releases.set(tag, { tag_name: tag, draft: true, prerelease: true, files: new Map([[releaseFiles[0], readFileSync(join(f.directory, releaseFiles[0]))]]) });
  f.tags.set(tag, f.plan.sha);
  f.setFailure(args => args[1] === 'upload');
  await assert.rejects(f.publish(), /interruption/);
  assert.equal(f.recommendations.length, 0); assert.equal(f.releases.get(tag).draft, true);
  f.setFailure(); await f.publish();
  assert.equal(f.recommendations.length, 1);
  const upload = f.calls.filter(args => args[1] === 'upload').at(-1);
  assert.ok(!upload.some(path => path.endsWith(releaseFiles[0])));
});
test('different published bytes, wrong source tag, absent assets and inconsistent metadata cannot advance pointer', async t => {
  for (const mode of ['bytes', 'tag', 'missing', 'metadata']) {
    const f = fixture(t); await f.publish(); f.recommendations.length = 0;
    const current = f.releases.get(`node-v${f.plan.version}`);
    if (mode === 'bytes') current.files.set(releaseFiles[0], Buffer.from('other bytes'));
    if (mode === 'tag') f.tags.set(`node-v${f.plan.version}`, 'd'.repeat(40));
    if (mode === 'missing') current.files.delete(releaseFiles[2]);
    if (mode === 'metadata') { const manifest = JSON.parse(readFileSync(join(f.directory, 'latest.json'))); manifest.sourceCommit = 'd'.repeat(40); writeFileSync(join(f.directory, 'latest.json'), json(manifest)); }
    await assert.rejects(f.publish()); assert.equal(f.recommendations.length, 0);
  }
});
test('pointer write failure preserves previous recommendation and retries the same bytes', async t => {
  const f = fixture(t);
  const recommend = f.state.recommend;
  f.state.recommend = async () => { throw Error('pointer unavailable'); };
  await assert.rejects(f.publish(), /pointer unavailable/);
  assert.equal(f.recommendations.length, 0);
  assert.equal(f.releases.get(`node-v${f.plan.version}`).draft, false);
  const before = f.calls.length;
  f.state.recommend = recommend;
  await f.publish();
  assert.equal(f.recommendations.length, 1);
  assert.ok(!f.calls.slice(before).some(args => ['create', 'upload', 'edit'].includes(args[1])));
});
test('rollback is rebuilt under a new version/code with exact restored source recorded', async t => {
  const f = fixture(t, { version: '0.7.2-unstable.5.rollback.1', versionCode: 7002006, kind: 'rollback', rollbackOf: '0.7.2-unstable.5', restoresVersion: '0.7.2-unstable.4' });
  await f.publish();
  assert.equal(f.result.rollbackOf, '0.7.2-unstable.5'); assert.equal(f.result.restoresVersion, '0.7.2-unstable.4');
  assert.equal(f.result.sourceCommit, f.plan.sha); assert.equal(f.result.versionCode, 7002006);
});
test('promotion admits only successful main manual v2 runs with both complete platforms', async () => {
  const plan = { schema: 2, runId: '123', controlSha: 'b'.repeat(40), platform: 'both' };
  const run = { event: 'workflow_dispatch', head_branch: 'main', conclusion: 'success', path: '.github/workflows/aegis-native-preview.yml',
    head_repository: { full_name: 'phcastello/Aegis' }, head_sha: plan.controlSha,run_attempt:1 };
  const state = { api: async () => run, read: async () => ({ ledger: { reservations: [plan] } }) };
  assert.deepEqual(await verifyPromotion('123', { state }), plan);
  for (const [field, value] of [['head_branch', 'fix/untrusted'], ['event', 'push'], ['conclusion', 'failure'], ['head_sha', 'c'.repeat(40)]]) {
    const previous = run[field]; run[field] = value; await assert.rejects(verifyPromotion('123', { state })); run[field] = previous;
  }
  run.run_attempt=2;await assert.rejects(verifyPromotion('123',{state}),/exact reserved workflow attempt/);run.run_attempt=1;
  plan.platform = 'android'; await assert.rejects(verifyPromotion('123', { state }));
});
test('promotion of a new stable retry requires the signed attempt and rejects earlier or later artifacts', async()=>{
  const plan={schema:2,runId:'123',controlSha:'b'.repeat(40),platform:'both',version:'0.8.0',runAttempt:2};
  const run={event:'workflow_dispatch',head_branch:'main',conclusion:'success',path:'.github/workflows/aegis-native-preview.yml',head_repository:{full_name:'phcastello/Aegis'},head_sha:plan.controlSha,run_attempt:2};
  const signer={name:'sign',head_sha:plan.controlSha,status:'completed',conclusion:'success'};
  const state={api:async path=>path.includes('/attempts/2/jobs')?{jobs:[signer]}:run,read:async()=>({ledger:{reservations:[plan]}})};
  assert.deepEqual(await verifyPromotion('123',{state}),plan);
  for(const attempt of [1,3]) {run.run_attempt=attempt;await assert.rejects(verifyPromotion('123',{state}),/exact reserved workflow attempt/);}
  run.run_attempt=2;
  signer.conclusion='failure';await assert.rejects(verifyPromotion('123',{state}),/did not complete trusted signing/);signer.conclusion='success';
  signer.name='not-sign';await assert.rejects(verifyPromotion('123',{state}),/must contain the trusted signing job/);signer.name='sign';
  signer.head_sha='c'.repeat(40);await assert.rejects(verifyPromotion('123',{state}));
});
