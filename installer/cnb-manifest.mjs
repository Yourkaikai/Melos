// Publish only the manifest already verified by publish-update-manifest.ps1.
// The isolated branch has one file, no checkout, no tag and no installer binaries.
import { execFileSync } from 'node:child_process';
import { mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { setTimeout as delay } from 'node:timers/promises';

const repository = 'https://cnb.cool/Yourkaikai/Melos';
const branch = 'melos-updates';
const ref = 'refs/heads/' + branch;
const endpoint = repository + '/-/git/raw/' + branch + '/latest.json';

export function releaseTag(m) {
  if (typeof m.version !== 'string' || !/^(?:0|[1-9]\d*)(?:\.(?:0|[1-9]\d*)){1,3}$/.test(m.version))
    throw new Error('Invalid release version.');
  const full = 'V' + m.version;
  const short = full.replace(/^(V\d+\.\d+)\.0(?:\.0)?$/, '$1').replace(/^(V\d+\.\d+\.\d+)\.0$/, '$1');
  return m.releasePageUrl === 'https://github.com/Yourkaikai/Melos/releases/tag/' + full ? full : short;
}

function validate(bytes) {
  if (bytes.length > 256 * 1024) throw new Error('Manifest too large.');
  const m = JSON.parse(bytes);
  const tag = releaseTag(m);
  const path = '/download/' + tag + '/Melos-Setup-' + tag + '.exe';
  const github = 'https://github.com/Yourkaikai/Melos/releases';
  const [copy, original] = m.packages ?? [];
  if (m.product !== 'melos' || m.schemaVersion !== 1 || !/^V\d+(?:\.\d+){1,3}$/.test(tag) ||
      m.mandatory || m.minimumSupportedVersion || m.accelerators || m.releaseNotesUrl || m.downloads?.github ||
      m.releasePageUrl !== github + '/tag/' + tag || m.packages?.length !== 2 ||
      copy.url !== repository + '/-/releases' + path || original.url !== github + path ||
      !Number.isSafeInteger(copy.size) || copy.size <= 0 || copy.size !== original.size ||
      !/^[a-f0-9]{64}$/i.test(copy.sha256) || copy.sha256 !== original.sha256)
    throw new Error('Expected the verified Melos installer pair.');
  return m.version;
}

export function publishBranch(bytes, remote, token) {
  const version = validate(bytes);
  if (token && remote !== repository) throw new Error('Unexpected CNB destination.');
  const cwd = mkdtempSync(join(tmpdir(), 'melos-manifest-'));
  const env = { ...process.env, GIT_TERMINAL_PROMPT: '0' };
  delete env.MELOS_CNB_MANIFEST_TOKEN;
  const options = ['-c', 'credential.helper=', '-c', 'http.followRedirects=false',
    '-c', 'user.name=github-actions[bot]', '-c', 'user.email=41898282+github-actions[bot]@users.noreply.github.com'];
  if (token) {
    env.MELOS_CNB_AUTH = 'Authorization: Basic ' + Buffer.from('cnb:' + token).toString('base64');
    options.push('--config-env=http.extraHeader=MELOS_CNB_AUTH');
  }
  const git = (args, input) => execFileSync('git', [...options, ...args],
    { cwd, env, input, windowsHide: true, stdio: 'pipe', timeout: 60000 });
  try {
    git(['init', '--bare', '--quiet']);
    const parent = [];
    if (git(['ls-remote', '--heads', remote, ref]).length) {
      git(['fetch', '--quiet', '--no-tags', '--depth=1', remote, ref]);
      if (git(['ls-tree', '--name-only', 'FETCH_HEAD']).toString().trim() !== 'latest.json')
        throw new Error('Unmanaged CNB branch.');
      const previous = git(['show', 'FETCH_HEAD:latest.json']);
      if (previous.equals(bytes)) return false;
      const old = validate(previous).split('.').map(Number);
      const next = version.split('.').map(Number);
      const delta = [0, 1, 2, 3].map(i => (next[i] ?? 0) - (old[i] ?? 0)).find(d => d !== 0);
      if (!(delta > 0)) throw new Error('Cannot overwrite the same or a newer release.');
      parent.push('-p', 'FETCH_HEAD');
    }
    const blob = git(['hash-object', '-w', '--stdin'], bytes).toString().trim();
    const tree = git(['mktree'], '100644 blob ' + blob + '\tlatest.json\n').toString().trim();
    const commit = git(['commit-tree', tree, ...parent, '-m', 'Publish Melos V' + version]).toString().trim();
    git(['push', '--quiet', remote, commit + ':' + ref]);
    return true;
  } finally {
    rmSync(cwd, { recursive: true, force: true });
  }
}

export async function verifyPublicManifest(bytes, request = fetch) {
  const reply = await request(endpoint, { redirect: 'error', cache: 'no-store', signal: AbortSignal.timeout(10000) });
  if (reply.status !== 200 || !bytes.equals(Buffer.from(await reply.arrayBuffer())))
    throw new Error('Public CNB manifest does not match the verified GitHub copy.');
}

async function run() {
  const { MELOS_CNB_REPOSITORY, MELOS_CNB_MANIFEST_TOKEN, GITHUB_REF_NAME, GITHUB_REPOSITORY } = process.env;
  if (GITHUB_REPOSITORY !== 'Yourkaikai/Melos' || MELOS_CNB_REPOSITORY !== GITHUB_REPOSITORY || !MELOS_CNB_MANIFEST_TOKEN)
    throw new Error('Expected the configured Melos mirror.');
  const bytes = execFileSync('git', ['show', 'refs/remotes/origin/main:docs/latest.json']);
  validate(bytes);
  if (releaseTag(JSON.parse(bytes)) !== GITHUB_REF_NAME) throw new Error('The primary release has changed.');
  const pages = execFileSync('git', ['show', 'refs/remotes/origin/gh-pages:latest.json']);
  if (!bytes.equals(pages)) throw new Error('Primary and Pages manifests do not agree.');
  publishBranch(bytes, repository, MELOS_CNB_MANIFEST_TOKEN);
  for (let attempt = 0; ; attempt++) {
    try { await verifyPublicManifest(bytes); break; }
    catch (error) { if (attempt >= 5) throw error; await delay(5000); }
  }
  console.log('Verified ' + GITHUB_REF_NAME + ' at ' + endpoint);
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href)
  run().catch(() => { console.error('CNB manifest sync failed. Check the release, branch permission and public copy.'); process.exitCode = 1; });
