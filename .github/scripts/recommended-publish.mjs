// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

// Executed only from reviewed main, after authorized dispatch and signature checks.
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { copyFileSync, mkdtempSync, mkdirSync, readFileSync, readdirSync, realpathSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { metadata } from '../../apps/aegis-node/scripts/release-metadata.mjs';
import { advanceLegacyStable } from '../../apps/aegis-node/scripts/publish-release.mjs';
import { parseDistributionVersion } from '../../apps/aegis-node/scripts/version.mjs';
import { assertRecommendation, DistributionState, fedoraFeedPath, repository } from './distribution-state.mjs';
import { reservedRunAttempt } from './native-preview.mjs';

export const releaseFiles = ['Aegis-Windows-x86_64-Setup.exe', 'Aegis-Windows-x86_64-Setup.exe.sig',
  'Aegis-Android-arm64.apk', 'latest.json', 'SHA256SUMS'];
const fedoraAsset = 'Aegis-Fedora-x86_64.rpm';
const fedoraFiles = [fedoraAsset, `${fedoraAsset}.sig`, 'SHA256SUMS'];
const json = value => JSON.stringify(value, null, 2) + '\n';
const digestBytes = bytes => createHash('sha256').update(bytes).digest('hex');
const digest = file => digestBytes(readFileSync(file));
const readJson = file => JSON.parse(readFileSync(file, 'utf8'));
const execute = args => spawnSync('gh', args[0] === 'api' ? args : [...args, '--repo', repository], { encoding: 'utf8' });

export function verifyFinal(directory, plan, platform) {
  const received = readJson(join(directory, 'preview.json'));
  const { artifactPlatform: actual, signatures, sha256, ...identity } = received;
  assert.deepEqual(identity, plan, 'Signed artifact does not match the exact reservation.');
  assert.equal(actual, platform); assert.equal(signatures, 'official');
  const names = {
    'Android-arm64': [releaseFiles[2]],
    'Windows-x86_64': releaseFiles.slice(0, 2),
    'Fedora-x86_64': fedoraFiles.slice(0, 2),
  }[platform];
  assert.ok(Array.isArray(names), 'Unknown signed artifact platform.');
  assert.deepEqual(readdirSync(directory).sort(), [...names, 'preview.json', 'SHA256SUMS'].sort(), 'Unexpected signed artifact.');
  assert.deepEqual(Object.keys(sha256).sort(), [...names].sort());
  for (const name of names) {
    assert.equal(realpathSync(join(directory, name)), resolve(directory, name), 'Signed artifacts cannot be symlinks.');
    assert.ok(readFileSync(join(directory, name)).length, 'Empty signed artifact.');
    assert.equal(digest(join(directory, name)), sha256[name], 'Signed artifact hash mismatch.');
  }
  assert.equal(readFileSync(join(directory, 'SHA256SUMS'), 'utf8'),
    Object.entries(sha256).map(([name, hash]) => `${hash}  ${name}\n`).join(''), 'Signed checksums mismatch.');
  return sha256;
}

function checksums(directory, files) {
  return files.filter(name => name !== 'SHA256SUMS')
    .map(name => `${digest(join(directory, name))}  ${name}\n`).join('');
}

function fedoraMetadata(directory, plan) {
  assert.equal(plan.kind, 'normal', 'Fedora accepts normal releases.');
  assert.equal(parseDistributionVersion(plan.version).kind, 'normal', 'Fedora accepts normal versions.');
  const rpm = readFileSync(join(directory, fedoraAsset));
  assert.ok(rpm.length > 96 && rpm.length <= 64 * 1024 * 1024 && rpm.subarray(0, 4).equals(Buffer.from('edabeedb', 'hex')),
    'Invalid Fedora RPM.');
  const signature = readFileSync(join(directory, fedoraFiles[1]), 'utf8').trim();
  assert.match(signature, /^[A-Za-z0-9+/]+={0,2}$/);
  const trusted = Buffer.from(signature, 'base64').toString('utf8').split('\n').find(line => line.startsWith('trusted comment: '));
  const signedVersion = trusted?.split('\t').find(field => field.startsWith('version:'))?.slice(8);
  assert.equal(signedVersion, plan.version, 'Fedora updater signature must bind the exact reserved version.');
  return { schema: 1, version: plan.version, pub_date: new Date(plan.publishedAt).toISOString(), sourceCommit: plan.sourceCommit,
    platforms: { 'linux-x86_64-rpm': {
      url: `https://github.com/${repository}/releases/download/node-fedora-v${plan.version}/${fedoraAsset}`,
      signature, sha256: digestBytes(rpm),
    } } };
}

export function assemble(directory, android, windows, plan, fedora) {
  assert.equal(plan.schema, 2); assert.equal(plan.platform, 'both', 'A recommendation needs both supported platforms.');
  assert.match(plan.sha, /^[a-f0-9]{40}$/); assert.equal(plan.sourceCommit, plan.sha);
  assert.equal(fedora !== undefined, plan.fedora === true, 'The reservation determines whether Fedora is included.');
  const sha256 = { ...verifyFinal(android, plan, 'Android-arm64'), ...verifyFinal(windows, plan, 'Windows-x86_64') };
  let rpmManifest;
  if (fedora) {
    verifyFinal(fedora, plan, 'Fedora-x86_64');
    rpmManifest = fedoraMetadata(fedora, plan);
  }
  mkdirSync(directory, { recursive: true });
  for (const name of releaseFiles.slice(0, 3)) copyFileSync(join(name.endsWith('.apk') ? android : windows, name), join(directory, name));
  const signature = readFileSync(join(directory, releaseFiles[1]), 'utf8');
  const manifest = metadata(plan.version, signature, plan.publishedAt, { ...plan, sha256 });
  writeFileSync(join(directory, 'latest.json'), json(manifest));
  writeFileSync(join(directory, 'SHA256SUMS'), checksums(directory, releaseFiles));
  if (fedora) {
    const output = join(directory, 'fedora');
    mkdirSync(output, { recursive: true });
    for (const name of fedoraFiles) copyFileSync(join(fedora, name), join(output, name));
    writeFileSync(join(directory, fedoraFeedPath), json(rpmManifest));
  }
  return manifest;
}

function prepareRelease({ plan, tag, directory, files, title, notes, runGh }) {
  const prerelease = plan.version.includes('-');
  function gh(args) {
    const result = runGh(args);
    if (result.status !== 0) throw Error(result.stderr || result.stdout || 'Distribution publication failed.');
    return result.stdout;
  }
  function get(path, absent = false) {
    const result = runGh(['api', `repos/${repository}/${path}`]);
    if (result.status === 0) return JSON.parse(result.stdout);
    let response; try { response = JSON.parse(result.stdout); } catch { /* fail closed */ }
    if (absent && String(response?.status) === '404' && response.message === 'Not Found') return null;
    throw Error(result.stderr || 'Cannot inspect distribution state.');
  }
  function assertTag(required) {
    let ref = get(`git/ref/tags/${tag}`, !required);
    if (!ref) return;
    let object = ref.object;
    for (let depth = 0; object.type === 'tag' && depth < 8; depth++) object = get(`git/tags/${object.sha}`).object;
    assert.equal(object.type, 'commit'); assert.equal(object.sha, plan.sha, 'Published tag points to a different source.');
  }
  function release() {
    const current = get(`releases/tags/${tag}`, true);
    if (current) return current;
    const pages = JSON.parse(gh(['api', `repos/${repository}/releases?per_page=100`, '--paginate', '--slurp']));
    assert.ok(Array.isArray(pages) && pages.every(Array.isArray));
    const matches = pages.flat().filter(item => item.tag_name === tag);
    assert.ok(matches.length <= 1, 'Duplicate distribution releases.');
    return matches[0] ?? null;
  }
  function verifyAssets(current, complete = true) {
    assert.equal(current.tag_name, tag); assert.equal(current.prerelease, prerelease);
    const names = current.assets.map(asset => asset.name);
    assert.equal(new Set(names).size, names.length);
    assert.ok(names.every(name => files.includes(name)), 'Unexpected immutable asset.');
    const temp = mkdtempSync(join(tmpdir(), 'aegis-publication-'));
    try {
      if (names.length) gh(['release', 'download', tag, ...names.flatMap(name => ['--pattern', name]), '--dir', temp]);
      for (const name of names) assert.ok(readFileSync(join(temp, name)).equals(readFileSync(join(directory, name))), `Immutable asset differs: ${name}`);
    } finally { rmSync(temp, { recursive: true, force: true }); }
    const missing = files.filter(name => !names.includes(name));
    if (complete) assert.equal(missing.length, 0, 'Published distribution is incomplete.');
    return missing;
  }
  assertTag(false);
  let current = release();
  if (!current) {
    gh(['release', 'create', tag, '--target', plan.sha, '--draft', '--latest=false', ...(prerelease ? ['--prerelease'] : []),
      '--title', title, '--notes', notes, ...files.map(name => join(directory, name))]);
    current = release();
  } else {
    const missing = verifyAssets(current, !current.draft);
    if (missing.length) gh(['release', 'upload', tag, ...missing.map(name => join(directory, name))]);
    current = release();
  }
  verifyAssets(current);
  return () => {
    if (current.draft) gh(['release', 'edit', tag, '--draft=false', `--prerelease=${prerelease}`, '--latest=false']);
    const published = release();
    assert.ok(published && !published.draft, 'Distribution must be public before recommendation.');
    verifyAssets(published); assertTag(true);
  };
}

export async function publishRecommended({ directory, plan, runGh = execute, state = new DistributionState() }) {
  assert.equal(plan.schema, 2); assert.equal(plan.platform, 'both');
  directory = resolve(directory);
  const manifest = readJson(join(directory, 'latest.json'));
  const signature = readFileSync(join(directory, releaseFiles[1]), 'utf8');
  const sha256 = Object.fromEntries(releaseFiles.slice(0, 3).map(name => [name, digest(join(directory, name))]));
  assert.deepEqual(manifest, metadata(plan.version, signature, plan.publishedAt, { ...plan, sha256 }), 'Manifest differs from reserved source or verified bytes.');
  assert.equal(readFileSync(join(directory, 'SHA256SUMS'), 'utf8'), checksums(directory, releaseFiles), 'Native release checksum differs.');
  let fedora;
  const fedoraDirectory = join(directory, 'fedora');
  if (plan.fedora === true) {
    fedora = readJson(join(directory, fedoraFeedPath));
    assert.deepEqual(fedora, fedoraMetadata(fedoraDirectory, plan), 'Fedora manifest differs from reserved source or verified bytes.');
    assert.equal(readFileSync(join(fedoraDirectory, 'SHA256SUMS'), 'utf8'), checksums(fedoraDirectory, fedoraFiles), 'Fedora release checksum differs.');
  }
  const { ledger } = await state.read();
  assertRecommendation(ledger, plan, manifest, fedora);
  const tag = `node-v${plan.version}`;
  const publishNative = prepareRelease({ plan, tag, directory, files: releaseFiles, runGh,
    title: `Aegis Node ${plan.version}`, notes: plan.kind === 'rollback'
      ? `Recovery of ${plan.rollbackOf}; restores code from ${plan.restoresVersion} (${plan.sourceCommit}). No database downgrade is performed.`
      : `Recommended Aegis native distribution ${plan.version}. Source: ${plan.sourceCommit}.` });
  const publishFedora = fedora && prepareRelease({ plan, tag: `node-fedora-v${plan.version}`, directory: fedoraDirectory,
    files: fedoraFiles, runGh, title: `Aegis Fedora ${plan.version}`,
    notes: `Signed Fedora x86_64 distribution from ${plan.sourceCommit}.` });
  publishNative();
  publishFedora?.();
  // A single Git commit recommends the version only after both public releases are verified.
  const pointer = await state.recommend(plan, manifest, fedora);
  if (!plan.version.includes('-')) advanceLegacyStable({ manifest, commit: plan.sha, runGh });
  return { tag, version: plan.version, versionCode: plan.versionCode, pointer, compatibilityFeed: plan.version.includes('-') ? 'unchanged' : 'stable' };
}

export async function verifyPromotion(runId, { state = new DistributionState() } = {}) {
  assert.match(String(runId), /^[1-9]\d*$/);
  const run = await state.api(`actions/runs/${runId}`);
  assert.equal(run.event, 'workflow_dispatch'); assert.equal(run.head_branch, 'main'); assert.equal(run.conclusion, 'success');
  assert.equal(run.path, '.github/workflows/aegis-native-preview.yml');
  assert.equal(run.head_repository.full_name, repository);
  const snapshot = await state.read();
  const plan = snapshot.ledger.reservations.find(item => item.runId === String(runId));
  assert.ok(plan, 'Only a durably reserved v2 run can be promoted.');
  assert.equal(plan.controlSha, run.head_sha); assert.equal(plan.platform, 'both');
  const attempt = reservedRunAttempt(plan);
  assert.equal(run.run_attempt, attempt, 'Promotion must use the exact reserved workflow attempt.');
  if (plan.runAttempt !== undefined) {
    const jobs = [];
    for (let page = 1; ; page++) {
      const response = await state.api(`actions/runs/${runId}/attempts/${attempt}/jobs?per_page=100&page=${page}`);
      assert.ok(Array.isArray(response.jobs));
      jobs.push(...response.jobs);
      if (response.jobs.length < 100) break;
    }
    const signers = jobs.filter(job => job.name === 'sign');
    assert.equal(signers.length, 1, 'Exact reserved attempt must contain the trusted signing job.');
    assert.equal(signers[0].head_sha, plan.controlSha);
    assert.equal(signers[0].status, 'completed');
    assert.equal(signers[0].conclusion, 'success', 'Reserved attempt did not complete trusted signing.');
  }
  return plan;
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const [command, ...args] = process.argv.slice(2);
  if (command === 'plan') {
    const plan = await verifyPromotion(args[0]);
    mkdirSync('promotion-plan', { recursive: true }); writeFileSync('promotion-plan/preview.json', json(plan));
    const { appendFileSync } = await import('node:fs');
    for (const name of ['sha', 'version', 'versionCode']) appendFileSync(process.env.GITHUB_OUTPUT, `${name}=${plan[name]}\n`);
    appendFileSync(process.env.GITHUB_OUTPUT, `fedora=${plan.fedora === true}\n`);
  } else if (command === 'assemble') assemble(resolve(args[0]), resolve(args[1]), resolve(args[2]), readJson(args[3]), args[4]);
  else if (command === 'publish') console.log(await publishRecommended({ directory: args[0], plan: readJson(args[1]) }));
  else throw Error('Unknown recommended publication command.');
}
