// Release assets only. This never pushes a branch, replaces an existing asset,
// changes the app's update authority, or reads a local installation package.
import { createHash } from 'node:crypto';
import { createReadStream } from 'node:fs';
import { mkdtemp, open, rmdir, unlink } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

const repository = 'Yourkaikai/Melos';
const ghBase = 'https://github.com/' + repository + '/releases';
const api = 'https://api.cnb.cool';
const maxBytes = 400 * 1024 * 1024;
const githubHosts = ['github.com', 'release-assets.githubusercontent.com', 'objects.githubusercontent.com'];
const cnbHosts = ['cnb.cool', 'asset.cnb.cool'];

class MirrorError extends Error {}

async function retryTransient(send) {
  for (let attempt = 0; ; ++attempt) {
    try {
      const response = await send();
      if (attempt >= 2 || ![408, 429, 500, 502, 503, 504].includes(response.status)) return response;
      await response.body?.cancel();
    } catch (error) {
      if (attempt >= 2 || !(error instanceof TypeError || error?.name === 'TimeoutError')) throw error;
    }
    await new Promise(resolve => setTimeout(resolve, 250 * 2 ** attempt));
  }
}
function check(ok, message) {
  if (!ok) throw new MirrorError(message);
}

export function mirrorBase(tag, repo) {
  check(/^V\d+(?:\.\d+){1,3}$/.test(tag) && tag.length <= 48, 'Invalid release tag.');
  check(typeof repo === 'string' && repo.length <= 240 &&
    /^(?:[A-Za-z0-9_][A-Za-z0-9_.-]*\/)+[A-Za-z0-9_][A-Za-z0-9_.-]*$/.test(repo) && !repo.endsWith('.git'),
  'Expected an existing public CNB repository path, not a URL.');
  return 'https://cnb.cool/' + repo + '/-/releases/download/' + tag + '/';
}

// Only the four stable GitHub assets are eligible. Order source before binaries.
export function releaseFiles(tag, repo, release) {
  const base = mirrorBase(tag, repo);
  check(release?.tag_name === tag && release.draft === false && release.prerelease === false &&
    release.html_url === ghBase + '/tag/' + tag && Array.isArray(release.assets), 'Not the expected stable GitHub release.');
  const files = {};
  for (const [kind, name] of Object.entries({
    source: 'Melos-' + tag + '-source.zip', checksums: 'SHA256SUMS.txt',
    portable: 'Melos-' + tag + '-win-x64.zip', installer: 'Melos-Setup-' + tag + '.exe',
  })) {
    const matches = release.assets.filter(item => item?.name === name);
    const asset = matches[0];
    const original = ghBase + '/download/' + tag + '/' + name;
    check(matches.length === 1 && asset.state === 'uploaded' && asset.browser_download_url === original &&
      Number.isSafeInteger(asset.size) && asset.size > 0 && asset.size <= maxBytes &&
      /^sha256:[0-9a-f]{64}$/.test(asset.digest), 'Missing or invalid GitHub asset: ' + name);
    files[kind] = { name, original, url: base + name, size: asset.size, sha256: asset.digest.slice(7) };
  }
  return files;
}

function safeHost(url, hosts) {
  return url.protocol === 'https:' && !url.username && !url.password && !url.port &&
    !url.hash && hosts.includes(url.hostname);
}

// Public downloads use no token, including on redirects. Never accept an HTML
// login page, partial response or missing/corrupt bytes as a published copy.
async function readAsset(request, file, output = null) {
  const hosts = output ? githubHosts : cnbHosts;
  const signal = AbortSignal.timeout(180_000);
  let url = new URL(output ? file.original : file.url);
  for (let hop = 0; hop < 4; hop++) {
    check(safeHost(url, hosts), 'Unexpected release redirect.');
    const response = await retryTransient(() => request(url.href, {
      headers: { 'Accept-Encoding': 'identity' }, redirect: 'manual', credentials: 'omit', signal,
    }));
    if ([301, 302, 303, 307, 308].includes(response.status)) {
      await response.body?.cancel();
      const location = response.headers.get('location');
      check(location, 'Missing release redirect.');
      url = new URL(location, url);
      continue;
    }
    const length = response.headers.get('content-length');
    if (response.status !== 200 || !response.body || (length !== null && Number(length) !== file.size)) {
      await response.body?.cancel();
      throw new MirrorError('Public asset not available or wrong length: ' + file.name + ' (HTTP ' + response.status + ').');
    }
    let received = 0;
    const digest = createHash('sha256');
    for await (const bytes of response.body) {
      received += bytes.length;
      check(received <= file.size, 'Excess bytes: ' + file.name);
      digest.update(bytes);
      if (output) await output.writeFile(bytes);
    }
    check(received === file.size && digest.digest('hex') === file.sha256, 'Checksum mismatch: ' + file.name);
    return;
  }
  throw new MirrorError('Too many release redirects.');
}

async function jsonRequest(request, url, token, method = 'GET', body, statuses = [200]) {
  const headers = { Accept: 'application/json' };
  if (token) headers.Authorization = 'Bearer ' + token;
  if (body) headers['Content-Type'] = 'application/json';
  const send = () => request(url, { method, headers, body: body ? JSON.stringify(body) : undefined,
    redirect: 'error', signal: AbortSignal.timeout(30_000) });
  // A create request might already have succeeded. Do not replay it blindly.
  const response = method === 'POST' ? await send() : await retryTransient(send);
  check(statuses.includes(response.status), 'Release API ' + method + ' returned HTTP ' + response.status + '.');
  if (response.status === 404 || method === 'PATCH' || (method === 'POST' && !body)) {
    // Confirmation has no response schema. A 200 with a plain-text ack is valid.
    await response.body?.cancel();
    return null;
  }
  const text = await response.text();
  return text ? JSON.parse(text) : {};
}

async function upload(request, token, base, file) {
  const dir = await mkdtemp(join(tmpdir(), 'melos-cnb-'));
  const path = join(dir, file.name);
  try {
    const output = await open(path, 'wx');
    try {
      await readAsset(request, file, output);
    } finally {
      await output.close();
    }
    const info = await jsonRequest(request, base + '/asset-upload-url', token, 'POST',
      { asset_name: file.name, size: file.size, overwrite: false, ttl: 0 }, [201]);
    check(info.upload_url && info.verify_url, 'Incomplete CNB upload response.');
    const uploadUrl = new URL(info.upload_url, api);
    const confirmUrl = new URL(info.verify_url, api);
    check(safeHost(confirmUrl, ['api.cnb.cool']) && confirmUrl.href.toLowerCase().startsWith(
      base.toLowerCase() + '/asset-upload-confirmation/'),
      'Unrecognized upload confirmation URL.');
    // Only the official API receives a bearer token. Storage pre-signed
    // requests must not forward credentials or follow an upload redirect.
    const storage = /^[a-z0-9.-]+\.cos\.[a-z0-9-]+\.myqcloud\.com$/.test(uploadUrl.hostname);
    check(safeHost(uploadUrl, ['api.cnb.cool', ...cnbHosts]) ||
      (storage && safeHost(uploadUrl, [uploadUrl.hostname])), 'Unrecognized CNB upload host.');
    const headers = { 'Content-Length': String(file.size), 'Content-Type': 'application/octet-stream' };
    if (uploadUrl.origin === api) headers.Authorization = 'Bearer ' + token;
    const result = await retryTransient(async () => {
      const stream = createReadStream(path);
      const closed = new Promise(resolve => stream.once('close', resolve));
      let failed;
      stream.once('error', error => { failed = error; });
      try {
        const response = await request(uploadUrl.href, { method: 'PUT', headers, body: stream,
          duplex: 'half', redirect: 'error', signal: AbortSignal.timeout(240_000) });
        if (failed) throw new MirrorError('Could not read verified local package.');
        return response;
      } finally {
        stream.destroy();
        await closed;
      }
    });
    await result.body?.cancel();
    check([200, 201, 204].includes(result.status), 'Upload failed for ' + file.name + ' (HTTP ' + result.status + ').');
    await jsonRequest(request, confirmUrl.href, token, 'POST', null, [200, 201, 204]);
  } finally {
    await unlink(path).catch(error => { if (error.code !== 'ENOENT') throw error; });
    await rmdir(dir);
  }
}

export async function syncRelease(tag, repo, files, token, request = fetch) {
  mirrorBase(tag, repo);
  check(token, 'MELOS_CNB_TOKEN is not configured.');
  const root = api + '/' + repo;
  const project = await jsonRequest(request, root, token);
  check(project.visibility_level === 'Public' && project.path?.toLowerCase() === repo.toLowerCase() &&
    !project.freeze, 'CNB repository must be public, writable and match the configured path.');
  const releases = root + '/-/releases';
  const existing = await jsonRequest(request, releases + '/tags/' + tag, token, 'GET', null, [200, 404]);
  const body = 'Melos ' + tag + ' · ' + ghBase + '/tag/' + tag;
  const release = existing ?? await jsonRequest(request, releases, token, 'POST', {
    tag_name: tag, target_commitish: 'main', name: 'Melos ' + tag, make_latest: 'false',
    draft: true, prerelease: false, body,
  }, [201]);
  check(/^[a-zA-Z0-9_-]+$/.test(release.id || '') && release.tag_name === tag && !release.prerelease &&
    typeof release.draft === 'boolean', 'Unrecognized CNB release.');
  // Never publish a maintainer's draft (or unrelated attachments) on a retry.
  if (existing) {
    check(existing.body === body && (existing.assets ?? []).every(asset =>
      Object.values(files).some(file => file.name === asset.name)), 'This release is not managed by the Melos mirror.');
  }
  const base = releases + '/' + release.id;
  for (const file of Object.values(files)) {
    const previous = (release.assets ?? []).filter(asset => asset.name === file.name);
    if (previous.length) {
      // Re-runs must never replace assets. Public read-back below checks their bytes.
      check(previous.length === 1 && previous[0].size === file.size, 'Existing CNB asset has a different size: ' + file.name);
      continue;
    }
    await upload(request, token, base, file);
  }
  if (release.draft) {
    await jsonRequest(request, base, token, 'PATCH', { draft: false, make_latest: 'false' });
  }
}

export async function verifyMirror(files, request = fetch) {
  for (const file of Object.values(files)) await readAsset(request, file);
  const record = ({ url, size, sha256 }) => ({ url, size, sha256 });
  return { installer: record(files.installer), portable: record(files.portable) };
}

async function main() {
  const [mode, tag, repo] = process.argv.slice(2);
  check(['verify', 'sync'].includes(mode) && process.argv.length === 5,
    'Usage: node installer/cnb-release.mjs verify|sync Vx.y.z owner/repo');
  mirrorBase(tag, repo);
  const actions = process.env.GITHUB_ACTIONS === 'true';
  const release = await jsonRequest(fetch, 'https://api.github.com/repos/' + repository + '/releases/tags/' + tag,
    actions ? process.env.GH_TOKEN : undefined);
  const files = releaseFiles(tag, repo, release);
  if (mode === 'sync') {
    check(!actions || (process.env.GITHUB_REPOSITORY === repository && process.env.GITHUB_REF === 'refs/tags/' + tag),
      'Unexpected release workflow context.');
    await syncRelease(tag, repo, files, process.env.MELOS_CNB_TOKEN);
    console.log('CNB upload finished. Anonymous verification is still required before enabling links.');
  } else {
    console.log(JSON.stringify(await verifyMirror(files)));
  }
}

if (process.argv[1] && pathToFileURL(resolve(process.argv[1])).href === import.meta.url) {
  main().catch(error => {
    // Signed upload URLs and API error bodies must never reach the workflow log.
    console.error(error instanceof MirrorError ? error.message : 'CNB request or file operation failed.');
    process.exitCode = 1;
  });
}
