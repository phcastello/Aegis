// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

// Trusted control plane: run this file from the workflow's main checkout only.
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { copyFileSync, lstatSync, mkdirSync, readFileSync, readdirSync, realpathSync, writeFileSync, appendFileSync } from 'node:fs';
import { resolve, join } from 'node:path';
import { execFileSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { allocateVersionCode, androidVersionCode, parseDistributionVersion, compareVersions, rollbackVersion } from '../../apps/aegis-node/scripts/version.mjs';
import { metadata } from '../../apps/aegis-node/scripts/release-metadata.mjs';
import { DistributionState, fedoraFeedPath, historicalFloor, recommendedFeed } from './distribution-state.mjs';

export const signingEnvironment = 'aegis-native-signing';
const fedoraFeed = new URL(fedoraFeedPath, recommendedFeed).href;
const nativeInstallers = {
  'Android-arm64': 'Aegis-Android-arm64.apk',
  'Windows-x86_64': 'Aegis-Windows-x86_64-Setup.exe',
  'Fedora-x86_64': 'Aegis-Fedora-x86_64.rpm'
};

export function parameters({ sha, branch, number, platform }) {
  assert.match(sha, /^[0-9a-f]{40}$/, 'Supply a full lowercase commit SHA from this repository.');
  assert.match(branch, /^[A-Za-z0-9][A-Za-z0-9_./-]*$/, 'Supply a branch name, not a repository or URL.');
  execFileSync('git', ['check-ref-format', '--branch', branch], { stdio: 'pipe' });
  assert.match(String(number), /^[1-9]\d{0,4}$/, 'Public event number must be 1..65535.');
  assert.ok(Number(number) <= 65535, 'Public event exceeds the native version range.');
  assert.ok(['android', 'windows', 'both'].includes(platform), 'Unknown platform.');
  return { sha, branch, number: Number(number), platform };
}

export function assertTrustedDispatch(context, { stable = false } = {}) {
  assert.equal(context.eventName, 'workflow_dispatch', 'Preview requires explicit manual dispatch.');
  assert.equal(context.ref, 'refs/heads/main', 'Run the trusted workflow from main.');
  assert.equal(context.workflowRef, `${context.repository}/.github/workflows/aegis-native-preview.yml@refs/heads/main`, 'Untrusted workflow reference.');
  const attempt = Number(context.attempt ?? 1);
  assert.ok(Number.isSafeInteger(attempt) && attempt >= 1, 'Invalid workflow run attempt.');
  assert.ok(attempt === 1 || stable, 'Start a new run with a new preview number; reruns cannot replace a signed version.');
  return attempt;
}

const dispatchContext = () => ({ eventName: process.env.GITHUB_EVENT_NAME, ref: process.env.GITHUB_REF,
  workflowRef: process.env.GITHUB_WORKFLOW_REF, repository: process.env.GITHUB_REPOSITORY, attempt: process.env.GITHUB_RUN_ATTEMPT });

export function reservedRunAttempt(plan) {
  const attempt = plan.runAttempt ?? 1; // Existing immutable reservations predate this field.
  assert.ok(Number.isSafeInteger(attempt) && attempt >= 1, 'Invalid reserved run attempt.');
  assert.ok(attempt === 1 || parseDistributionVersion(plan.version).stable, 'Only stable pre-reservation retries are supported.');
  return attempt;
}

export function assertPlanAttempt(plan, context = dispatchContext(), runId = process.env.GITHUB_RUN_ID, controlSha = process.env.GITHUB_SHA) {
  const attempt = assertTrustedDispatch(context, { stable: parseDistributionVersion(plan.version).stable });
  assert.equal(plan.repository, context.repository);
  assert.equal(plan.runId, runId, 'Build/sign run differs from reservation.');
  assert.equal(plan.controlSha, controlSha, 'Build/sign control SHA differs from reservation.');
  assert.equal(reservedRunAttempt(plan), attempt, 'Reservation belongs to a different attempt; never rebuild or re-sign it.');
}

export async function verifyReservedAttempt(plan, { state = new DistributionState(), context = dispatchContext(), runId = process.env.GITHUB_RUN_ID, controlSha = process.env.GITHUB_SHA } = {}) {
  assertPlanAttempt(plan, context, runId, controlSha);
  const snapshot = await state.read();
  assert.deepEqual(snapshot.ledger.reservations.find(item => item.runId === runId), plan, 'Signing requires the exact current durable reservation.');
}

export function assertEnvironment(environment, policies) {
  assert.equal(environment.name, signingEnvironment);
  assert.equal(environment.deployment_branch_policy?.custom_branch_policies, true, 'Restrict signing to main and release tags.');
  assert.ok(policies.branch_policies?.some(policy => policy.name === 'main' && (policy.type ?? 'branch') === 'branch'), 'Signing must permit the trusted main branch.');
  assert.ok(policies.branch_policies.every(policy =>
    ((policy.type ?? 'branch') === 'branch' && policy.name === 'main') || (policy.type === 'tag' && policy.name === 'node-v*')),
  'Signing may allow only main and existing node-v* release tags.');
}

export async function assertAuthorizedActor(actor, request = api) {
  assert.match(actor ?? '', /^[A-Za-z0-9][A-Za-z0-9-]*$/, 'Explicit repository identity required.');
  const identity = await request(`collaborators/${encodeURIComponent(actor)}/permission`);
  assert.ok(['admin', 'maintain', 'write'].includes(identity.permission), 'Development publication requires a repository identity with write permission.');
}

// The private host checks health once, before dispatch. This immutable snapshot
// records the API/Node contracts and deployed source, without a live status gate.
export function deploymentSnapshot(value, sha) {
  const snapshot = typeof value === 'string' ? JSON.parse(value) : value;
  assert.deepEqual(Object.keys(snapshot).sort(), ['backend', 'compatibility', 'pwa', 'sourceCommit']);
  assert.equal(snapshot.sourceCommit, sha, 'Deployment preparation belongs to a different candidate.');
  for (const component of ['backend', 'pwa']) assert.match(snapshot[component], /^[a-f0-9]{40}$/, `Missing deployed ${component} source.`);
  assert.deepEqual(snapshot.compatibility, { api: 1, nodeData: 1 }, 'Unsupported API or persisted Node contracts.');
  return snapshot;
}

export function assertIncreasing(version, previous) {
  const code = androidVersionCode(version);
  for (const item of previous) {
    const name = /^node-v(.+)$/.exec(item.tag_name ?? '')?.[1] ??
      /^Aegis Native Preview · (\d+\.\d+\.\d+-unstable\.\d+) ·/.exec(item.display_title ?? '')?.[1];
    if (name) assert.ok(code > androidVersionCode(name), `Preview must be newer than reserved/published version ${name}.`);
  }
  return code;
}

async function api(path) {
  const result = await fetch(`https://api.github.com/repos/${process.env.GITHUB_REPOSITORY}/${path}`, {
    headers: { authorization: `Bearer ${process.env.GH_TOKEN}`, accept: 'application/vnd.github+json', 'X-GitHub-Api-Version': '2022-11-28' }
  });
  assert.equal(result.status, 200, `Cannot verify preview prerequisite: ${path.split('?')[0]} (${result.status}).`);
  return result.json();
}
async function pages(path, field) {
  const result = [];
  for (let page = 1; ; page++) {
    const response = await api(`${path}${path.includes('?') ? '&' : '?'}per_page=100&page=${page}`);
    const values = field ? response[field] : response;
    assert.ok(Array.isArray(values), 'Invalid GitHub response.');
    result.push(...values);
    if (values.length < 100) return result;
  }
}

// The provider keeps the original dispatch, SHA and ref on reruns. Only an
// unreserved stable acceptance may use those immutable results. The ledger
// is authoritative even if a previous plan failed after allocating its code.
async function assertStableRetry({ snapshot, version, attempt, reserve }) {
  const runId = process.env.GITHUB_RUN_ID;
  const controlSha = process.env.GITHUB_SHA;
  assert.match(runId ?? '', /^[1-9]\d*$/);
  assert.match(controlSha ?? '', /^[a-f0-9]{40}$/);
  assert.ok(!snapshot.ledger.reservations.some(item => item.runId === runId || item.version === version), 'Stable rerun already reserved this run or version; never replace signed bytes.');
  const run = await api(`actions/runs/${runId}`);
  assert.equal(String(run.id), runId);
  assert.equal(run.run_attempt, attempt, 'Workflow API reports a different current attempt.');
  assert.equal(run.event, 'workflow_dispatch');
  assert.equal(run.head_branch, 'main');
  assert.equal(run.head_sha, controlSha);
  assert.equal(run.path, '.github/workflows/aegis-native-preview.yml');
  assert.equal(run.head_repository?.full_name, process.env.GITHUB_REPOSITORY);
  assert.equal(run.actor?.login, process.env.GITHUB_ACTOR);
  assert.equal(run.triggering_actor?.login, process.env.GITHUB_TRIGGERING_ACTOR);
  await assertAuthorizedActor(process.env.GITHUB_TRIGGERING_ACTOR);
  for (let prior = 1; prior < attempt; prior++) {
    const jobs = await pages(`actions/runs/${runId}/attempts/${prior}/jobs`, 'jobs');
    assert.ok(jobs.length > 0, 'Missing earlier attempt evidence.');
    // GitHub materializes skipped/cancelled downstream jobs with an empty
    // steps array. A completed plan or any executed build/sign is not retryable.
    assert.ok(!jobs.some(job => job.name === 'plan' && (job.conclusion === 'success' ||
      job.steps?.some(step => step.name === 'Verify protected signing environment, source and version reservation' && step.conclusion === 'success'))), 'An earlier attempt already reserved the version.');
    assert.ok(!jobs.some(job => /^(?:build(?: \(|$)|sign$)/.test(job.name) &&
      (job.conclusion === 'success' || !Array.isArray(job.steps) || job.steps.length > 0)), 'An earlier attempt reached build/signing.');
  }
  if (reserve) {
    const jobs = await pages(`actions/runs/${runId}/attempts/${attempt}/jobs`, 'jobs');
    const gates = jobs.filter(job => job.name === 'acceptance / Aegis Release Acceptance result');
    assert.equal(gates.length, 1, 'Retry requires the complete release acceptance gate in this attempt.');
    assert.equal(gates[0].head_sha, controlSha);
    assert.equal(gates[0].status, 'completed');
    assert.equal(gates[0].conclusion, 'success', 'Retry release acceptance did not pass.');
  }
}
const json = path => JSON.parse(readFileSync(path, 'utf8'));
const writeJson = (path, value) => writeFileSync(path, JSON.stringify(value, null, 2) + '\n');
const digest = path => createHash('sha256').update(readFileSync(path)).digest('hex');
export function output(name, value) {
  assert.match(name, /^[A-Za-z][A-Za-z0-9_]*$/, 'Invalid workflow output name.');
  assert.doesNotMatch(String(value), /[\r\n]/, 'Workflow outputs must be single-line values.');
  appendFileSync(process.env.GITHUB_OUTPUT, `${name}=${value}\n`);
}

export function prepareCandidate(candidate, trusted, version, versionCode, fedora = false) {
  const node = join(candidate, 'apps/aegis-node');
  const baseline = json(join(trusted, 'apps/aegis-node/src-tauri/tauri.conf.json'));
  const config = json(join(node, 'src-tauri/tauri.conf.json'));
  for (const key of ['productName', 'identifier']) assert.equal(config[key], baseline[key], `Preview changes ${key}.`);
  assert.deepEqual(config.plugins.updater, { ...baseline.plugins.updater, endpoints: [recommendedFeed] }, 'Distribution must retain updater identity/key/settings and use the exact recommended endpoint.');
  if (fedora) {
    const linux = json(join(node, 'src-tauri/tauri.linux.conf.json'));
    assert.deepEqual(linux.plugins?.updater, { endpoints: [fedoraFeed] }, 'Fedora must retain the signed updater key and the exact Fedora endpoint.');
  }
  assert.deepEqual(config.bundle.windows, baseline.bundle.windows, 'Preview must retain Windows installation settings.');
  assert.equal(config.app.windows[0].label, baseline.app.windows[0].label);
  const packagePath = join(node, 'package.json');
  const manifest = json(packagePath);
  const requested = parseDistributionVersion(version);
  if (requested.kind !== 'rollback') assert.equal(manifest.version.split('-')[0], version.split('-')[0], 'Preview version must use the candidate release line.');
  manifest.version = version;
  writeJson(packagePath, manifest);
  // The existing sync implementation is reused, but never imported from candidate code.
  copyFileSync(join(trusted, 'apps/aegis-node/scripts/version.mjs'), join(node, 'scripts/version.mjs'));
  const codeArgs = versionCode === undefined ? [] : ['--version-code', String(versionCode)];
  execFileSync(process.execPath, ['scripts/version.mjs', '--write', ...codeArgs], { cwd: node, stdio: 'inherit' });
  execFileSync(process.execPath, ['scripts/version.mjs', ...codeArgs], { cwd: node, stdio: 'inherit' });
}

export async function publishedManifest(version) {
  parseDistributionVersion(version);
  const release = await api(`releases/tags/node-v${version}`);
  assert.equal(release.draft, false, 'Recovery requires a published distribution.');
  const asset = release.assets.find(item => item.name === 'latest.json');
  const url = `https://github.com/phcastello/Aegis/releases/download/node-v${version}/latest.json`;
  assert.equal(asset?.browser_download_url, url, 'Invalid distribution manifest URL.');
  const response = await fetch(url);
  assert.ok(response.ok, 'Cannot read historical distribution manifest.');
  const manifest = await response.json();
  assert.equal(manifest.schema, 2, 'Legacy distributions have no proven data/API compatibility; use a reviewed recovery procedure.');
  assert.equal(manifest.version, version);
  const hashes = { 'Aegis-Android-arm64.apk': manifest.android?.aarch64?.sha256,
    'Aegis-Windows-x86_64-Setup.exe': manifest.platforms?.['windows-x86_64']?.sha256 };
  assert.deepEqual(manifest, metadata(version, manifest.platforms?.['windows-x86_64']?.signature, manifest.publishedAt, { ...manifest, sha256: hashes }), 'Inconsistent historical distribution.');
  return manifest;
}

export async function resolvePreview({ reserve = true } = {}) {
  const version = process.env.PREVIEW_VERSION ?? '';
  const requested = parseDistributionVersion(version);
  const runAttempt = assertTrustedDispatch(dispatchContext(), { stable: requested.stable });
  await assertAuthorizedActor(process.env.GITHUB_ACTOR);
  assert.equal(requested.kind, process.env.DISTRIBUTION_KIND ?? 'normal', 'Version does not match the requested distribution kind.');
  const args = parameters({ sha: process.env.PREVIEW_SHA, branch: process.env.PREVIEW_BRANCH,
    number: requested.preview ?? 1, platform: process.env.PREVIEW_PLATFORM });
  if (!reserve) assert.ok(requested.stable, 'Read-only stable preflight only accepts a stable version.');
  if (requested.stable) {
    assert.equal(args.branch, 'main', 'Stable distribution source must already be integrated into main.');
    assert.equal(args.platform, 'both', 'Stable distribution requires all supported platforms.');
    if (reserve) assert.equal(process.env.ACCEPTED_STABLE_SHA, args.sha, 'Stable reservation requires the exact source accepted by the full release gate.');
  }
  const [environment, branchPolicies] = await Promise.all([
    api(`environments/${signingEnvironment}`), pages(`environments/${signingEnvironment}/deployment-branch-policies`, 'branch_policies')
  ]);
  assertEnvironment(environment, { branch_policies: branchPolicies });
  const comparison = await api(`compare/${args.sha}...${encodeURIComponent(args.branch)}`);
  assert.ok(['ahead', 'identical'].includes(comparison.status), 'SHA must be reachable from the selected repository branch.');
  assert.equal(comparison.base_commit.sha, args.sha);
  const content = await api(`contents/apps/aegis-node/package.json?ref=${args.sha}`);
  const sourceVersion = JSON.parse(Buffer.from(content.content, 'base64')).version;
  assert.equal(typeof sourceVersion, 'string', 'Source package version must be a SemVer string.');
  // Candidate metadata is untrusted input. Reject invalid provenance before any
  // reservation or output can change the SHA consumed by downstream jobs.
  parseDistributionVersion(sourceVersion.replace(/-stage\.([1-9]\d*)$/, '-unstable.$1'));
  let recovery = {};
  if (requested.kind === 'rollback') {
    assert.equal(process.env.COMPATIBILITY_CONFIRMED, 'true', 'Recovery requires explicit API and persisted-data compatibility confirmation.');
    const [faulty, restored] = await Promise.all([publishedManifest(process.env.ROLLBACK_OF), publishedManifest(process.env.RESTORES_VERSION)]);
    assert.equal(rollbackVersion(faulty.version, requested.rollback), version, 'Invalid recovery event version.');
    assert.ok(compareVersions(restored.version, faulty.version) < 0, 'Restore a distribution preceding the faulty distribution.');
    assert.equal(restored.sourceCommit, args.sha, 'Restored SHA differs from the published functional source.');
    assert.deepEqual(faulty.compatibility, restored.compatibility, 'API or persisted-data contracts differ; reviewed recovery required.');
    assert.deepEqual(restored.compatibility, { api: 1, nodeData: 1 }, 'Unsupported recovery compatibility.');
    recovery = { rollbackOf: faulty.version, restoresVersion: restored.version };
  } else assert.equal(requested.base, sourceVersion.split('-')[0], 'Distribution must match the source release line.');
  const fedora = requested.kind === 'normal' && args.platform === 'both';
  if (fedora) {
    const refs = await api('git/matching-refs/tags/node-fedora-v');
    for (const { ref } of refs) {
      const prior = /^refs\/tags\/node-fedora-v(\d+\.\d+\.\d+(?:-unstable\.[1-9]\d*)?)$/.exec(ref)?.[1];
      if (prior) assert.ok(compareVersions(version, prior) > 0, `Version must follow Fedora tag ${prior}.`);
    }
  }
  const [releases, runs] = await Promise.all([pages('releases'), pages('actions/workflows/aegis-native-preview.yml/runs', 'workflow_runs')]);
  const state = new DistributionState();
  const snapshot = await state.read();
  if (runAttempt > 1) await assertStableRetry({ snapshot, version, attempt: runAttempt, reserve });
  let deployment;
  if (process.env.PUBLISH_DEV === 'true') {
    assert.equal(requested.kind, 'normal');
    assert.equal(requested.stable, false, 'publish-dev cannot publish stable distributions.');
    assert.equal(args.platform, 'both');
    deployment = deploymentSnapshot(process.env.DEPLOYMENT, args.sha);
    for (const commit of new Set([deployment.backend, deployment.pwa])) {
      const provenance = await api(`commits/${commit}`);
      assert.equal(provenance.sha, commit, 'Deployed source must be present in this repository.');
    }
    const current = await state.api(`contents/latest.json?ref=${snapshot.head}`);
    const recommended = JSON.parse(Buffer.from(current.content, 'base64'));
    assert.deepEqual(recommended.compatibility, deployment.compatibility, 'Prepared distribution differs from existing Node contracts.');
  }
  const knownRuns = new Set(snapshot.ledger.reservations.map(item => item.runId));
  const knownVersions = new Set(snapshot.ledger.reservations.map(item => item.version));
  for (const item of releases) {
    const previous = /^node-v(.+)$/.exec(item.tag_name ?? '')?.[1];
    if (!previous) continue;
    assert.notEqual(previous, version, 'Distribution version already exists; rebuilding it is forbidden.');
    if (!previous.includes('-stage.')) assert.ok(compareVersions(version, previous) > 0, `Version must follow published ${previous}.`);
    // A missing/deleted ledger must not restart the counter after v2 releases.
    // Legacy inventories lack v2 provenance and retain their original allocation.
    if (!knownVersions.has(previous) && !item.draft && !['0.7.0', '0.7.1'].includes(previous)) {
      const response = await fetch(`https://github.com/phcastello/Aegis/releases/download/node-v${previous}/latest.json`);
      assert.ok(response.ok, 'Cannot verify historical installation code.');
      assert.notEqual((await response.json()).schema, 2, 'A v2 distribution is absent from the durable ledger; restore its Git history before allocation.');
    }
  }
  const previous = [];
  for (const run of runs.filter(run => String(run.id) !== process.env.GITHUB_RUN_ID && !knownRuns.has(String(run.id)) && run.head_branch === 'main' &&
    run.event === 'workflow_dispatch' && /^Aegis Native Preview · /.test(run.display_title ?? ''))) {
    // Only admitted plans can have reached build/signing. Failed input validation
    // must not reserve a typo forever; a later build/sign failure still reserves N.
    const jobs = await pages(`actions/runs/${run.id}/jobs?filter=all`, 'jobs');
    if (jobs.some(job => job.name === 'plan' && job.status === 'completed' && job.conclusion === 'success')) previous.push(run);
  }
  let floor = historicalFloor;
  for (const item of [...releases, ...previous]) {
    const name = /^node-v(.+)$/.exec(item.tag_name ?? '')?.[1] ?? /^Aegis Native Preview · (\d+\.\d+\.\d+-unstable\.\d+) ·/.exec(item.display_title ?? '')?.[1];
    if (name && !knownVersions.has(name)) { try { floor = Math.max(floor, androidVersionCode(name)); } catch { /* v2 codes are durably recorded in the ledger. */ } }
  }
  const identity = { schema: 2, ...args, version, kind: requested.kind, sourceCommit: args.sha, sourceVersion,
    compatibility: { api: 1, nodeData: 1 }, ...(fedora ? { fedora } : {}), ...(deployment ? { deployment } : {}), ...recovery, publishedAt: new Date().toISOString(), repository: process.env.GITHUB_REPOSITORY,
    runId: process.env.GITHUB_RUN_ID, runAttempt, controlSha: process.env.GITHUB_SHA,
    limits: deployment ? 'Authorized development publication; deployment contracts prepared before dispatch. No physical acceptance.'
      : 'Build/signing only; publication requires explicit promotion. No backend deployment or physical acceptance.' };
  let plan;
  if (reserve) {
    // Recheck current state immediately before allocation even if a stable
    // preflight already found an eligible version. Only this job can reserve.
    plan = await state.reserve(identity, floor);
    mkdirSync('preview-plan', { recursive: true });
    writeJson('preview-plan/preview.json', plan);
  } else {
    // The stable acceptance may take hours. Check eligibility without
    // consuming the unique stable version/code or emitting a build plan.
    for (const item of snapshot.ledger.reservations) {
      assert.notEqual(item.runId, identity.runId, 'Run already reserved.');
      assert.ok(compareVersions(identity.version, item.version) > 0, `Version must follow reserved ${item.version}.`);
    }
    plan = { ...identity, versionCode: allocateVersionCode(identity.version, [snapshot.ledger.highWaterMark, floor]) };
  }
  for (const name of ['sha', 'version', 'versionCode']) output(name, plan[name]);
  output('sourceVersion', sourceVersion);
  output('stable', String(requested.stable));
  output('fedora', String(fedora));
  output('runAttempt', runAttempt);
  output('matrix', JSON.stringify({ include: [
    ...(args.platform !== 'windows' ? [{ platform: 'Android-arm64', android: 'true', os: 'ubuntu-24.04' }] : []),
    ...(args.platform !== 'android' ? [{ platform: 'Windows-x86_64', android: 'false', os: 'windows-2022' }] : [])
  ] }));
  return plan;
}

export function manifest(directory, plan, platform, signed = false) {
  assert.ok(Object.hasOwn(nativeInstallers, platform), 'Unknown native artifact platform.');
  const file = nativeInstallers[platform];
  if (platform === 'Fedora-x86_64') assert.equal(plan.fedora, true, 'Reservation does not include Fedora.');
  const filenames = [file, ...(signed && platform !== 'Android-arm64' ? [`${file}.sig`] : [])];
  for (const name of filenames) assert.equal(realpathSync(join(directory, name)), resolve(directory, name), 'Artifacts cannot be symlinks.');
  const hashes = Object.fromEntries(filenames.map(name => [name, digest(join(directory, name))]));
  writeJson(join(directory, 'preview.json'), { ...plan, artifactPlatform: platform, signatures: signed ? 'official' : 'not-for-installation', sha256: hashes });
  writeFileSync(join(directory, 'SHA256SUMS'), Object.entries(hashes).map(([name, hash]) => `${hash}  ${name}\n`).join(''));
  return hashes;
}

export function verifyInput(directory, plan, platform) {
  assert.ok(Object.hasOwn(nativeInstallers, platform), 'Unknown native artifact platform.');
  if (platform === 'Fedora-x86_64') assert.equal(plan.fedora, true, 'Reservation does not include Fedora.');
  const received = json(join(directory, 'preview.json'));
  const { artifactPlatform, signatures, sha256, ...identity } = received;
  assert.deepEqual(identity, plan, 'Artifact reservation/provenance mismatch.');
  assert.equal(signatures, 'not-for-installation');
  assert.equal(artifactPlatform, platform);
  const file = nativeInstallers[platform];
  assert.deepEqual(readdirSync(directory).sort(), [file, 'preview.json', 'SHA256SUMS', ...(platform === 'Android-arm64' ? ['BuildConfig.java'] : [])].sort(), 'Unexpected build artifact.');
  const path = join(directory, file);
  assert.equal(realpathSync(path), resolve(directory, file));
  if (platform === 'Fedora-x86_64') {
    const info = lstatSync(path);
    assert.ok(info.isFile() && info.size > 96 && info.size <= 64 * 1024 * 1024, 'Invalid Fedora RPM size.');
    const bytes = readFileSync(path);
    assert.ok(bytes.subarray(0, 4).equals(Buffer.from('edabeedb', 'hex')), 'Invalid RPM lead.');
  }
  assert.deepEqual(Object.keys(sha256), [file]);
  assert.equal(digest(path), sha256[file], 'Candidate artifact digest mismatch.');
  assert.equal(readFileSync(join(directory, 'SHA256SUMS'), 'utf8'), `${sha256[file]}  ${file}\n`, 'Candidate checksum file differs.');
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const [command, ...args] = process.argv.slice(2);
  if (command === 'resolve') await resolvePreview();
  else if (command === 'preflight-stable') await resolvePreview({ reserve: false });
  else if (command === 'verify-attempt') assertPlanAttempt(json(args[0]));
  else if (command === 'verify-reservation-attempt') await verifyReservedAttempt(json(args[0]));
  else if (command === 'prepare') prepareCandidate(resolve(args[0]), resolve(args[1]), args[2], args[3], args[4] === '--fedora');
  else if (command === 'manifest') manifest(resolve(args[0]), json(args[1]), args[2], args[3] === 'signed');
  else if (command === 'verify-input') verifyInput(resolve(args[0]), json(args[1]), args[2]);
  else throw Error('Unknown preview control command.');
}
