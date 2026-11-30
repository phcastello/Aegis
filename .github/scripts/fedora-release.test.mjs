import assert from 'node:assert/strict';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';
import { advancePointer, assertContext, assertStableSource, asset, feedPath, makeVersion, manifest, publish, resolvePlan } from './fedora-release.mjs';
import { GitHubError } from './distribution-state.mjs';

const sourceCommit = 'a'.repeat(40);
const publishedAt = '2026-11-29T22:00:00.000Z';
const signature = version => Buffer.from(`trusted comment: timestamp:1\tversion:${version}\n`).toString('base64');
const feed = version => manifest({ version, sourceCommit, publishedAt }, signature(version), 'b'.repeat(64));
const env = {
  GITHUB_REPOSITORY: 'phcastello/Aegis', GITHUB_EVENT_NAME: 'workflow_dispatch', GITHUB_REF: 'refs/heads/main',
  GITHUB_WORKFLOW_REF: 'phcastello/Aegis/.github/workflows/aegis-fedora-release.yml@refs/heads/main',
  GITHUB_RUN_ATTEMPT: '1', GITHUB_SHA: 'c'.repeat(40), GITHUB_RUN_ID: '10', GITHUB_RUN_NUMBER: '9',
};

test('the release version comes from a base version and a fresh trusted workflow number', () => {
  assert.doesNotThrow(() => assertContext(env));
  assert.throws(() => assertContext({ ...env, GITHUB_RUN_ATTEMPT: '2' }), /Do not rerun/);
  assert.throws(() => assertContext({ ...env, GITHUB_REF: 'refs/heads/feat/update' }), /reviewed main/);
  assert.equal(makeVersion('0.10.0', '9'), '0.10.0-unstable.9');
  assert.equal(makeVersion('0.10.0', '9', 'stable'), '0.10.0');
  assert.throws(() => makeVersion('0.10.0-unstable.9', 10));
  assert.throws(() => makeVersion('0.10.0', '09'));
});

test('Fedora feed has the exact RPM URL and rejects a signature for a different version', () => {
  const version = '0.10.0-unstable.1';
  assert.deepEqual(feed(version), { schema: 1, version, pub_date: publishedAt, sourceCommit,
    platforms: { 'linux-x86_64-rpm': {
      url: 'https://github.com/phcastello/Aegis/releases/download/node-fedora-v0.10.0-unstable.1/Aegis-Fedora-x86_64.rpm',
      signature: signature(version), sha256: 'b'.repeat(64),
    } },
  });
  assert.throws(() => manifest({ version, sourceCommit, publishedAt }, signature('0.10.0-unstable.2'), 'b'.repeat(64)), /exact release version/);
});

function stateFixture(current, collision = false) {
  let head = '1'.repeat(40);
  const sibling = '2'.repeat(40);
  const result = '3'.repeat(40);
  const trees = [];
  const patches = [];
  return { trees, patches, sibling, result, state: {
    async api(path, method, body) {
      if (path === 'git/ref/heads/aegis-distribution') return { object: { sha: head } };
      if (path === `contents/${feedPath}?ref=${head}`) return current && { content: Buffer.from(JSON.stringify(current)).toString('base64') };
      if (path === `git/commits/${head}`) return { tree: { sha: head } };
      if (path === 'git/trees') { trees.push(body); return { sha: body.base_tree }; }
      if (path === 'git/commits') { assert.deepEqual(body.parents, [head]); return { sha: result }; }
      assert.equal(path, 'git/refs/heads/aegis-distribution');
      assert.equal(method, 'PATCH');
      patches.push(body);
      if (collision && patches.length === 1) { head = sibling; throw new GitHubError(422, path); }
      return {};
    },
  } };
}

test('Fedora recommendation retries concurrent updates without touching the shared files', async () => {
  const fixture = stateFixture(feed('0.10.0-unstable.9'), true);
  const next = feed('0.10.0-unstable.10');
  assert.equal(await advancePointer(next, fixture.state), fixture.result);
  assert.equal(fixture.trees.at(-1).base_tree, fixture.sibling);
  for (const update of fixture.trees) {
    assert.deepEqual(update.tree.map(entry => entry.path), [feedPath]);
    assert.deepEqual(JSON.parse(update.tree[0].content), next);
  }
  assert.deepEqual(fixture.patches, [{ sha: fixture.result, force: false }, { sha: fixture.result, force: false }]);
});

test('an older or altered immutable version does not update the Fedora feed', async () => {
  const current = feed('0.10.0-unstable.10');
  const fixture = stateFixture(current);
  await assert.rejects(advancePointer(feed('0.10.0-unstable.9'), fixture.state), /older version/);
  await assert.rejects(advancePointer({ ...current, sourceCommit: 'e'.repeat(40) }, fixture.state), /cannot change/);
  assert.equal(await advancePointer(current, fixture.state), '1'.repeat(40));
  assert.deepEqual(fixture.patches, []);
});

test('stable requires the reviewed main ancestry and both canonical published tags', async () => {
  const plan = { sourceCommit, version: '0.10.0', controlSha: env.GITHUB_SHA };
  const annotated = 'd'.repeat(40);
  function fixture({ comparison = 'ahead', published = true, tagSha = sourceCommit } = {}) {
    return { async api(path) {
      if (path === `compare/${sourceCommit}...${env.GITHUB_SHA}`) return { status: comparison };
      if (path === 'git/ref/tags/v0.10.0') return { object: { type: 'commit', sha: sourceCommit } };
      if (path === 'git/ref/tags/node-v0.10.0') return { object: { type: 'tag', sha: annotated } };
      if (path === `git/tags/${annotated}`) return { object: { type: 'commit', sha: tagSha } };
      const tag = path.replace('releases/tags/', '');
      assert.ok(['v0.10.0', 'node-v0.10.0'].includes(tag));
      return { tag_name: tag, draft: !published, prerelease: false };
    } };
  }
  await assertStableSource(plan, fixture());
  await assert.rejects(assertStableSource(plan, fixture({ comparison: 'diverged' })), /ancestor/);
  await assert.rejects(assertStableSource(plan, fixture({ tagSha: 'e'.repeat(40) })), /does not match/);
  await assert.rejects(assertStableSource(plan, fixture({ published: false })), /Publish canonical/);
  await assert.rejects(resolvePlan({ sha: sourceCommit, branch: 'feat/aegis', channel: 'stable', env }), /canonical main/);
});

test('stable supersedes the final preview while same-family preview is older', async () => {
  const fixture = stateFixture(feed('0.10.0-unstable.9'));
  assert.equal(await advancePointer(feed('0.10.0'), fixture.state), fixture.result);
  const stable = stateFixture(feed('0.10.0'));
  await assert.rejects(advancePointer(feed('0.10.0-unstable.10'), stable.state), /older version/);
  assert.deepEqual(stable.patches, []);
});

test('publication verifies every public file and uses an existing exact tag only for stable', async t => {
  const directory = mkdtempSync(join(tmpdir(), 'aegis-fedora-test-'));
  t.after(() => rmSync(directory, { recursive: true, force: true }));
  const filename = [asset, `${asset}.sig`, 'SHA256SUMS'];
  writeFileSync(join(directory, asset), 'unsigned RPM bytes');

  function attempt(alter, channel = 'unstable') {
    const prerelease = channel === 'unstable';
    const version = makeVersion('0.10.0', '9', channel);
    const plan = { schema: 1, channel, version, sourceCommit, publishedAt, controlSha: env.GITHUB_SHA, runId: env.GITHUB_RUN_ID };
    const tag = `node-fedora-v${version}`;
    const url = name => `https://github.com/phcastello/Aegis/releases/download/${tag}/${name}`;
    writeFileSync(join(directory, `${asset}.sig`), signature(version));
    let published = false;
    const fixture = stateFixture(null);
    const state = { async api(path, ...args) {
      if (path.startsWith('contents/.github/workflows?ref=')) { assert.ok(prerelease); return []; }
      if (path === `git/ref/tags/${tag}`) return published || !prerelease ? { object: { type: 'commit', sha: sourceCommit } } : null;
      if (path === `releases/tags/${tag}`) {
        assert.ok(published);
        return { tag_name: tag, draft: false, prerelease, assets: filename.map(name => ({
          name, browser_download_url: url(name), size: readFileSync(join(directory, name)).length,
        })) };
      }
      if (!prerelease) {
        if (path.startsWith('compare/')) return { status: 'identical' };
        if (path.startsWith('git/ref/tags/')) return { object: { type: 'commit', sha: sourceCommit } };
        if (path.startsWith('releases/tags/')) return { tag_name: path.split('/').at(-1), draft: false, prerelease: false };
        if (path.startsWith('releases?')) return [];
      }
      return fixture.state.api(path, ...args);
    } };
    const runGh = args => {
      assert.equal(args[2], tag);
      assert.ok(args.includes('--latest=false'));
      if (args[1] === 'create') {
        assert.ok(args.includes('--draft'));
        assert.equal(args.includes('--prerelease'), prerelease);
        assert.equal(args.includes('--target'), prerelease);
        assert.equal(args.includes('--verify-tag'), !prerelease);
      } else { assert.equal(args[1], 'edit'); assert.ok(args.includes(`--prerelease=${prerelease}`)); published = true; }
    };
    const fetcher = async address => {
      const name = filename.find(item => address === url(item));
      assert.ok(name);
      assert.deepEqual(fixture.patches, []);
      return new Response(alter && name === asset ? 'tampered' : readFileSync(join(directory, name)));
    };
    return { fixture, outcome: publish({ plan, directory, state, runGh, fetcher, env }) };
  }

  const rejected = attempt(true);
  await assert.rejects(rejected.outcome, /Public asset differs/);
  assert.deepEqual(rejected.fixture.patches, []);
  const accepted = attempt(false);
  assert.equal((await accepted.outcome).pointer, accepted.fixture.result);
  assert.equal(accepted.fixture.patches.length, 1);
  const stable = attempt(false, 'stable');
  assert.equal((await stable.outcome).tag, 'node-fedora-v0.10.0');
  assert.equal(stable.fixture.patches.length, 1);
});
