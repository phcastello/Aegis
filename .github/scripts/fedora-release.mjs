// Run the publishing control from the reviewed main checkout only.
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { appendFileSync, lstatSync, mkdirSync, readFileSync, readdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { compareVersions, parseDistributionVersion } from '../../apps/aegis-node/scripts/version.mjs';
import { DistributionState, GitHubError, repository, stateBranch } from './distribution-state.mjs';
import { assertAuthorizedActor, assertEnvironment, signingEnvironment } from './native-preview.mjs';

const workflow = '.github/workflows/aegis-fedora-release.yml';
export const asset = 'Aegis-Fedora-x86_64.rpm';
export const feedPath = 'fedora-rpm.json';
const platform = 'linux-x86_64-rpm';
const digest = bytes => createHash('sha256').update(bytes).digest('hex');
const json = value => JSON.stringify(value, null, 2) + '\n';
const shaPattern = /^[a-f0-9]{40}$/;
const hashPattern = /^[a-f0-9]{64}$/;
const regularFile = (directory, name) => {
  const path = join(directory, name);
  assert.ok(lstatSync(path).isFile(), `Expected a regular ${name} file.`);
  return readFileSync(path);
};

export function assertContext(env = process.env) {
  assert.equal(env.GITHUB_REPOSITORY, repository);
  assert.equal(env.GITHUB_EVENT_NAME, 'workflow_dispatch');
  assert.equal(env.GITHUB_REF, 'refs/heads/main', 'Use the reviewed main workflow.');
  assert.equal(env.GITHUB_WORKFLOW_REF, `${repository}/${workflow}@refs/heads/main`);
  assert.equal(env.GITHUB_RUN_ATTEMPT, '1', 'Start a new run for a new version. Do not rerun signing.');
  assert.match(env.GITHUB_SHA ?? '', shaPattern);
  assert.match(env.GITHUB_RUN_ID ?? '', /^[1-9]\d*$/);
  assert.match(env.GITHUB_RUN_NUMBER ?? '', /^[1-9]\d*$/);
}

export function makeVersion(base, number, channel = 'unstable') {
  assert.ok(parseDistributionVersion(base).stable, 'Candidate package.json must have a base release version.');
  if (channel === 'stable') return base;
  assert.equal(channel, 'unstable');
  assert.match(String(number), /^[1-9]\d{0,4}$/);
  assert.ok(Number(number) <= 65535);
  return `${base}-unstable.${number}`;
}

function requireReleaseVersion(version) {
  const parsed = parseDistributionVersion(version);
  assert.ok(parsed.stable || (parsed.preview && !parsed.rollback), 'Fedora release must be stable or unstable.');
  return parsed;
}

const tagFor = version => `node-fedora-v${version}`;
const assetUrl = version => `https://github.com/${repository}/releases/download/${tagFor(version)}/${asset}`;

export function assertPlan(plan, env = process.env) {
  assertContext(env);
  assert.equal(plan.schema, 1);
  assert.match(plan.sourceCommit, shaPattern);
  assert.equal(plan.controlSha, env.GITHUB_SHA);
  assert.equal(plan.runId, env.GITHUB_RUN_ID);
  assert.ok(['stable', 'unstable'].includes(plan.channel));
  assert.equal(plan.version, makeVersion(requireReleaseVersion(plan.version).base, env.GITHUB_RUN_NUMBER, plan.channel));
  assert.equal(new Date(plan.publishedAt).toISOString(), plan.publishedAt);
}

export function verifyCandidate(directory) {
  assert.deepEqual(readdirSync(directory).sort(), [asset, 'SHA256SUMS'].sort());
  const rpm = regularFile(directory, asset);
  assert.ok(rpm.length > 96 && rpm.subarray(0, 4).equals(Buffer.from('edabeedb', 'hex')), 'Invalid RPM lead.');
  assert.ok(rpm.length <= 64 * 1024 * 1024, 'RPM exceeds the Fedora updater limit.');
  const sha256 = digest(rpm);
  assert.equal(regularFile(directory, 'SHA256SUMS').toString(), `${sha256}  ${asset}\n`, 'Candidate RPM checksum differs.');
  return { rpm, sha256 };
}

export function manifest(plan, signature, sha256) {
  assert.match(plan.sourceCommit, shaPattern);
  assert.match(sha256, hashPattern);
  requireReleaseVersion(plan.version);
  assert.equal(new Date(plan.publishedAt).toISOString(), plan.publishedAt);
  assert.match(signature, /^[A-Za-z0-9+/]+={0,2}$/);
  const trusted = Buffer.from(signature, 'base64').toString()
    .split('\n').find(line => line.startsWith('trusted comment: '));
  assert.ok(trusted?.split('\t').includes(`version:${plan.version}`), 'Signature must bind the exact release version.');
  return { schema: 1, version: plan.version, pub_date: plan.publishedAt, sourceCommit: plan.sourceCommit,
    platforms: { [platform]: { url: assetUrl(plan.version), signature, sha256 } } };
}

async function readPointer(state) {
  const ref = await state.api(`git/ref/heads/${stateBranch}`);
  const head = ref.object.sha;
  assert.match(head, shaPattern);
  const file = await state.api(`contents/${feedPath}?ref=${head}`, 'GET', undefined, true);
  if (!file) return { head, current: null };
  const current = JSON.parse(Buffer.from(file.content, 'base64').toString());
  const entry = current.platforms?.[platform];
  assert.deepEqual(current, manifest({ ...current, publishedAt: current.pub_date }, entry?.signature, entry?.sha256),
    'Current Fedora feed is invalid.');
  return { head, current };
}

export async function advancePointer(next, state) {
  for (let attempt = 0; attempt < 8; attempt++) {
    const { head, current } = await readPointer(state);
    if (current) {
      const difference = compareVersions(next.version, current.version);
      assert.ok(difference >= 0, 'Fedora feed cannot move to an older version.');
      if (difference === 0) {
        assert.deepEqual(current, next, 'A published Fedora version cannot change.');
        return head;
      }
    }
    const parent = await state.api(`git/commits/${head}`);
    const tree = await state.api('git/trees', 'POST', { base_tree: parent.tree.sha,
      tree: [{ path: feedPath, mode: '100644', type: 'blob', content: json(next) }] });
    const commit = await state.api('git/commits', 'POST', { tree: tree.sha, parents: [head],
      message: `Recommend Aegis Fedora ${next.version}` });
    try {
      await state.api(`git/refs/heads/${stateBranch}`, 'PATCH', { sha: commit.sha, force: false });
      return commit.sha;
    } catch (error) {
      if (!(error instanceof GitHubError) || ![409, 422].includes(error.status)) throw error;
    }
  }
  throw Error('Concurrent Fedora publication did not converge.');
}

async function assertCandidateWorkflows(sha, state) {
  const files = async ref => {
    const entries = await state.api(`contents/.github/workflows?ref=${ref}`);
    assert.ok(Array.isArray(entries));
    return entries.map(({ path, type, sha }) => `${path}:${type}:${sha}`).sort();
  };
  const [candidate, main] = await Promise.all([files(sha), files('main')]);
  // GitHub restricts release/tag creation when a token cannot write workflows.
  assert.deepEqual(candidate, main, 'Use a candidate with the reviewed main workflow files.');
}

async function tagCommit(ref, state) {
  let object = ref.object;
  for (let depth = 0; object.type === 'tag' && depth < 8; depth++)
    object = (await state.api(`git/tags/${object.sha}`)).object;
  assert.equal(object.type, 'commit', 'Expected a Git tag pointing to a commit.');
  assert.match(object.sha, shaPattern);
  return object.sha;
}

export async function assertStableSource(plan, state) {
  assert.ok(requireReleaseVersion(plan.version).stable);
  const comparison = await state.api(`compare/${plan.sourceCommit}...${plan.controlSha}`);
  assert.ok(['ahead', 'identical'].includes(comparison.status), 'Stable Fedora source must be an ancestor of the reviewed main checkout.');
  for (const tag of [`v${plan.version}`, `node-v${plan.version}`]) {
    const ref = await state.api(`git/ref/tags/${tag}`);
    assert.equal(await tagCommit(ref, state), plan.sourceCommit, `Stable tag ${tag} does not match the source.`);
    const released = await state.api(`releases/tags/${tag}`);
    assert.deepEqual([released.tag_name, released.draft, released.prerelease], [tag, false, false],
      `Publish canonical stable release ${tag} before dispatching Fedora stable.`);
  }
}

async function releaseTarget(plan, state) {
  const tag = tagFor(plan.version);
  const ref = await state.api(`git/ref/tags/${tag}`, 'GET', undefined, true);
  if (plan.channel === 'stable') {
    await assertStableSource(plan, state);
    for (let page = 1; ; page++) {
      const releases = await state.api(`releases?per_page=100&page=${page}`);
      assert.ok(Array.isArray(releases));
      assert.ok(releases.every(release => release.tag_name !== tag), 'Fedora stable release version was already used.');
      if (releases.length < 100) break;
    }
    if (ref) {
      assert.equal(await tagCommit(ref, state), plan.sourceCommit, 'Existing Fedora stable tag does not match the source.');
      return true;
    }
  } else assert.equal(ref, null, 'Fedora release version was already used.');
  await assertCandidateWorkflows(plan.sourceCommit, state);
  return false;
}

export async function resolvePlan({ sha, branch, channel = 'unstable', state = new DistributionState(), env = process.env }) {
  assertContext(env);
  assert.match(sha, shaPattern, 'Provide the candidate full commit SHA.');
  assert.match(branch, /^[A-Za-z0-9][A-Za-z0-9_./-]*$/, 'Provide a repository branch.');
  assert.ok(['stable', 'unstable'].includes(channel));
  if (channel === 'stable') assert.equal(branch, 'main', 'Stable requires the canonical main source.');
  execFileSync('git', ['check-ref-format', '--branch', branch], { stdio: 'pipe' });
  const call = path => state.api(path);
  await assertAuthorizedActor(env.GITHUB_ACTOR, call);
  await assertAuthorizedActor(env.GITHUB_TRIGGERING_ACTOR, call);
  const environment = await call(`environments/${signingEnvironment}`);
  const policies = [];
  for (let page = 1; ; page++) {
    const batch = await call(`environments/${signingEnvironment}/deployment-branch-policies?per_page=100&page=${page}`);
    policies.push(...batch.branch_policies);
    if (batch.branch_policies.length < 100) break;
  }
  assertEnvironment(environment, { branch_policies: policies });
  const comparison = await call(`compare/${sha}...${encodeURIComponent(branch)}`);
  assert.ok(['ahead', 'identical'].includes(comparison.status), 'Candidate SHA must belong to the selected branch.');
  const pkg = await call(`contents/apps/aegis-node/package.json?ref=${sha}`);
  const base = JSON.parse(Buffer.from(pkg.content, 'base64').toString()).version;
  const version = makeVersion(base, env.GITHUB_RUN_NUMBER, channel);
  const { current } = await readPointer(state);
  assert.ok(!current || compareVersions(version, current.version) > 0, 'Run version does not advance the Fedora feed.');
  const plan = { schema: 1, version, channel, sourceCommit: sha, controlSha: env.GITHUB_SHA, runId: env.GITHUB_RUN_ID,
    publishedAt: new Date().toISOString() };
  await releaseTarget(plan, state);
  return plan;
}

const gh = args => execFileSync('gh', [...args, '--repo', repository], { encoding: 'utf8', stdio: ['ignore', 'pipe', 'inherit'] });

export async function publish({ directory, plan, state = new DistributionState(), fetcher = globalThis.fetch, runGh = gh, env = process.env }) {
  assertPlan(plan, env);
  const rpm = regularFile(directory, asset);
  const signature = regularFile(directory, `${asset}.sig`);
  const sha256 = digest(rpm);
  const next = manifest(plan, signature.toString().trim(), sha256);
  const sums = Buffer.from(`${sha256}  ${asset}\n${digest(signature)}  ${asset}.sig\n`);
  writeFileSync(join(directory, 'SHA256SUMS'), sums);
  const files = new Map([[asset, rpm], [`${asset}.sig`, signature], ['SHA256SUMS', sums]]);
  assert.deepEqual(readdirSync(directory).sort(), [...files.keys()].sort());
  const tag = tagFor(plan.version);
  const { current } = await readPointer(state);
  assert.ok(!current || compareVersions(plan.version, current.version) > 0, 'Fedora publication is no longer newer.');
  const useExistingTag = await releaseTarget(plan, state);
  const prerelease = plan.channel === 'unstable';
  const target = useExistingTag ? ['--verify-tag'] : ['--target', plan.sourceCommit];
  runGh(['release', 'create', tag, ...target, '--draft', ...(prerelease ? ['--prerelease'] : []), '--latest=false',
    '--title', `Aegis Fedora ${plan.version}`, '--notes', `Signed Fedora x86_64 distribution from ${plan.sourceCommit}.`,
    ...[...files.keys()].map(file => join(directory, file))]);
  runGh(['release', 'edit', tag, '--draft=false', `--prerelease=${prerelease}`, '--latest=false']);
  const release = await state.api(`releases/tags/${tag}`);
  assert.equal(release.tag_name, tag);
  assert.equal(release.draft, false);
  assert.equal(release.prerelease, prerelease);
  const ref = await state.api(`git/ref/tags/${tag}`);
  assert.equal(await tagCommit(ref, state), plan.sourceCommit);
  assert.deepEqual(release.assets.map(item => item.name).sort(), [...files.keys()].sort());
  for (const item of release.assets) {
    const expectedUrl = `https://github.com/${repository}/releases/download/${tag}/${item.name}`;
    const bytes = files.get(item.name);
    assert.equal(item.browser_download_url, expectedUrl);
    assert.equal(item.size, bytes.length);
    const response = await fetcher(expectedUrl, { signal: AbortSignal.timeout(30000) });
    assert.ok(response.ok && Buffer.from(await response.arrayBuffer()).equals(bytes), `Public asset differs: ${item.name}`);
  }
  return { tag, version: plan.version, pointer: await advancePointer(next, state), url: assetUrl(plan.version) };
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const [command, first, second] = process.argv.slice(2);
  assertContext();
  if (command === 'plan') {
    const plan = await resolvePlan({ sha: process.env.SOURCE_SHA, branch: process.env.SOURCE_BRANCH, channel: process.env.FEDORA_CHANNEL });
    mkdirSync(first, { recursive: true });
    writeFileSync(join(first, 'fedora-plan.json'), json(plan));
    appendFileSync(process.env.GITHUB_OUTPUT, `sha=${plan.sourceCommit}\nversion=${plan.version}\n`);
  } else if (command === 'verify') {
    const plan = JSON.parse(readFileSync(first, 'utf8'));
    assertPlan(plan);
    await releaseTarget(plan, new DistributionState());
    console.log(verifyCandidate(second).sha256);
  } else if (command === 'publish') {
    const plan = JSON.parse(readFileSync(first, 'utf8'));
    console.log(await publish({ plan, directory: second }));
  } else throw Error('Unknown Fedora release command.');
}
