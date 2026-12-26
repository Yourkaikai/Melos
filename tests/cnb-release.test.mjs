import { mkdtempSync, rmSync } from 'node:fs';
import { join } from 'node:path';
import { tmpdir } from 'node:os';
import { execFileSync } from 'node:child_process';
import { publishBranch, verifyPublicManifest, releaseTag } from '../installer/cnb-manifest.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { releaseFiles, mirrorBase, syncRelease, verifyMirror } from '../installer/cnb-release.mjs';
import { applyVerifiedMirrors } from '../website/scripts/verify-downloads.mjs';

const tag = 'V2.0.13';
const repo = 'example/Melos';
const github = 'https://github.com/Yourkaikai/Melos/releases';
const api = 'https://api.cnb.cool/' + repo;
const releases = api + '/-/releases';
const site = 'https://cnb.cool/' + repo + '/-/releases/download/' + tag + '/';
const names = ['Melos-' + tag + '-source.zip', 'SHA256SUMS.txt', 'Melos-' + tag + '-win-x64.zip', 'Melos-Setup-' + tag + '.exe'];
const bytes = name => Buffer.from('test payload ' + name);
const metadata = () => ({
  tag_name: tag, html_url: github + '/tag/' + tag, prerelease: false, draft: false,
  assets: names.map(name => ({
    name, state: 'uploaded', size: bytes(name).length,
    digest: 'sha256:' + createHash('sha256').update(bytes(name)).digest('hex'),
    browser_download_url: github + '/download/' + tag + '/' + name,
  })),
});
const files = releaseFiles(tag, repo, metadata());
const json = (data, status = 200) => Response.json(data, { status });
const secret = 'example-test-token';

// Simulate both APIs, private storage and the public CDN. No real credentials,
// network, installer or implicit access to the local candidate are needed.
function fixture({ fault = '', existing = [] } = {}) {
  const uploaded = new Map();
  const requests = [];
  const create = () => ({ id: '42', tag_name: tag, draft: fault !== 'published', prerelease: false,
    body: fault === 'foreign' ? 'manual draft' : 'Melos ' + tag + ' · ' + github + '/tag/' + tag, assets: existing });
  let published = false;
  const request = async (url, opts) => {
    const method = opts.method ?? 'GET';
    const body = () => JSON.parse(opts.body);
    requests.push(method + ' ' + url);
    if (url.startsWith(api + '/') || url === api) {
      assert.equal(opts.headers.Authorization, 'Bearer ' + secret);
      assert.equal(opts.redirect, 'error');
      if (url === api) return json({ path: repo, visibility_level: fault === 'private' ? 'Private' : 'Public' });
      if (url === releases + '/tags/' + tag) return existing.length ? json(create()) : json({}, 404);
      if (url === releases && method === 'POST') {
        assert.equal(body().tag_name, tag);
        assert.equal(body().draft, true);
        assert.equal(body().body, create().body);
        return json(create(), 201);
      }
      if (url === releases + '/42/asset-upload-url') {
        const { asset_name, size, overwrite } = body();
        assert.equal(overwrite, false);
        assert.equal(bytes(asset_name).length, size);
        return json({
          upload_url: fault === 'upload-host' ? 'https://untrusted.invalid/a' : 'https://storage.cos.ap-shanghai.myqcloud.com/' + asset_name,
          verify_url: fault === 'confirm-host' ? 'https://untrusted.invalid/a' :
            '/' + repo + '/-/releases/42/asset-upload-confirmation/example/' + asset_name,
        }, 201);
      }
      if (url.startsWith(releases + '/42/asset-upload-confirmation/')) return new Response('OK');
      if (url === releases + '/42' && method === 'PATCH') {
        assert.equal(body().draft, false);
        published = true;
        return json({});
      }
      assert.fail('Unexpected API operation ' + method);
    }
    assert.equal(opts.headers.Authorization, undefined);
    const name = url.split('/').at(-1);
    if (method === 'PUT') {
      assert.equal(opts.redirect, 'error');
      const chunks = [];
      for await (const b of opts.body) chunks.push(b);
      assert.deepEqual(Buffer.concat(chunks), bytes(name));
      if (fault === 'interrupted') return new Response(null, { status: 503 });
      uploaded.set(name, bytes(name));
      return new Response(null, { status: 204 });
    }
    assert.equal(opts.credentials, 'omit');
    if (url.startsWith(site)) {
      return Response.redirect(fault === 'redirect' ? 'https://untrusted.invalid/file' : 'https://asset.cnb.cool/' + name);
    }
    assert.ok(url.startsWith(github + '/download/') || url.startsWith('https://asset.cnb.cool/'));
    if (fault === 'html') return new Response('<html>login</html>');
    if (fault === 'partial') return new Response(bytes(name), { status: 206 });
    if (fault === 'length') return new Response(bytes(name), { headers: { 'Content-Length': '0' } });
    if (fault === 'oversize') return new Response(Buffer.concat([bytes(name), Buffer.from('x')]));
    if (fault === 'digest') return new Response(Buffer.alloc(bytes(name).length));
    return new Response(bytes(name));
  };
  return { request, requests, uploaded, published: () => published };
}

test('CNB accepts only the canonical four uploaded files of the exact stable GitHub release', () => {
  assert.equal(mirrorBase(tag, 'org/desk/Melos'), 'https://cnb.cool/org/desk/Melos/-/releases/download/' + tag + '/');
  for (const repo of ['../upstream', 'my/project.git', 'user', 'https://foo/bar', 'x/y?z', 'x/%2E%2E/b', 'x/./z', 'x/y#z'])
    assert.throws(() => mirrorBase(tag, repo));
  for (const t of ['preview', 'V2.0.13/extra', 'v2.0.13', 'V2.0.13-beta']) assert.throws(() => mirrorBase(t, repo));
  for (const patch of [{ draft: true }, { prerelease: true }, { html_url: 'https://other.invalid' }, { tag_name: 'V1.0' }])
    assert.throws(() => releaseFiles(tag, repo, { ...metadata(), ...patch }));
  const dup = metadata();
  dup.assets.push(dup.assets[1]);
  assert.throws(() => releaseFiles(tag, repo, dup));
  for (const patch of [{ size: 0 }, { state: 'pending' }, { browser_download_url: 'https://other.invalid/a' }, { digest: null }]) {
    const rel = metadata();
    Object.assign(rel.assets[3], patch);
    assert.throws(() => releaseFiles(tag, repo, rel));
  }
});

test('CNB writes only missing assets, source first, no token to file hosts, public byte checks before links', async () => {
  const f = fixture();
  await syncRelease(tag, repo, files, secret, f.request);
  assert.deepEqual([...f.uploaded.keys()], names);
  assert.ok(f.published());
  const links = await verifyMirror(files, f.request);
  assert.equal(links.installer.url, site + names[3]);
  assert.equal(links.portable.url, site + names[2]);
  assert.equal(f.requests.filter(r => r.startsWith('GET ' + site)).length, 4);
  const resume = fixture({ existing: [{ name: names[0], size: bytes(names[0]).length }] });
  await syncRelease(tag, repo, files, secret, resume.request);
  assert.deepEqual([...resume.uploaded.keys()], names.slice(1));
  assert.ok(!resume.requests.includes('POST ' + releases));
});

test('CNB retry leaves complete releases and unrelated drafts untouched', async () => {
  const existing = metadata().assets;
  const done = fixture({ existing, fault: 'published' });
  await syncRelease(tag, repo, files, secret, done.request);
  assert.equal(done.requests.length, 2);
  assert.ok(done.requests.every(req => req.startsWith('GET ')));
  for (const opts of [{ existing, fault: 'foreign' }, { existing: [...existing, { name: 'draft.txt' }] }]) {
    const f = fixture(opts);
    await assert.rejects(syncRelease(tag, repo, files, secret, f.request), /not managed/);
    assert.ok(f.requests.every(req => req.startsWith('GET ')));
  }
});

test('CNB cannot overwrite releases, publish a failed draft, or forward credentials to untrusted hosts', async () => {
  const absent = fixture();
  await assert.rejects(syncRelease(tag, repo, files, '', absent.request));
  assert.equal(absent.requests.length, 0);
  for (const opts of [
    { fault: 'private' }, { fault: 'interrupted' }, { fault: 'upload-host' }, { fault: 'confirm-host' },
    { fault: 'digest' }, { existing: [{ name: names[0], size: 1 }] },
  ]) {
    const f = fixture(opts);
    await assert.rejects(syncRelease(tag, repo, files, secret, f.request));
    assert.ok(!f.published());
    assert.ok(!f.requests.some(s => s.includes('untrusted.invalid')));
    assert.ok(!f.uploaded.size);
  }
});

test('CNB rejects a bad anonymous read, including a successful HTML response and wrong bytes of equal length', async () => {
  for (const fault of ['html', 'partial', 'length', 'oversize', 'digest', 'redirect']) {
    const f = fixture({ fault });
    await assert.rejects(verifyMirror(files, f.request));
    assert.ok(!f.requests.some(s => s.includes('untrusted.invalid')));
  }
});

test('site enables domestic direct links only for both verified files in the exact published release', async () => {
  const proof = await verifyMirror(files, fixture().request);
  const info = file => ({ href: file.original, size: file.size, sha256: file.sha256 });
  const pair = () => ({ installer: info(files.installer), portable: info(files.portable) });
  const snapshot = () => ({ product: 'melos', schemaVersion: 1, version: '2.0.13',
    packages: [structuredClone(proof.installer), { ...proof.installer, url: files.installer.original }],
    downloads: { portableMirror: structuredClone(proof.portable) } });
  const good = pair();
  applyVerifiedMirrors(tag, good, snapshot());
  assert.equal(good.installer.domestic, proof.installer.url);
  assert.equal(good.portable.domestic, proof.portable.url);
  assert.equal(good.installer.href, files.installer.original);
  const reordered = snapshot(), alternate = pair();
  reordered.packages.reverse();
  for (const entry of [...reordered.packages, reordered.downloads.portableMirror])
    entry.sha256 = entry.sha256.toUpperCase();
  applyVerifiedMirrors(tag, alternate, reordered);
  assert.deepEqual(alternate, good, 'BUG-824 mirror proof is independent of package order and digest case');
  for (const alter of [
    m => delete m.downloads, m => m.packages.shift(), m => m.packages.pop(), m => m.version = '2.0.14',
    m => m.packages[0].url += '?redirect=1', m => m.downloads.portableMirror.url = proof.portable.url.replace(repo, 'alt/repo'),
    m => m.packages[0].url = proof.installer.url.replace('cnb.cool', 'cnb.cool.fake.invalid'),
    m => m.downloads.portableMirror.size++, m => m.packages[0].sha256 = '0'.repeat(64),
  ]) {
    const manifest = snapshot();
    alter(manifest);
    const fallback = pair();
    applyVerifiedMirrors(tag, fallback, manifest);
    assert.deepEqual(fallback, pair());
  }
});

test('BUG-690: mirror only verified installers to an isolated, fast-forward-only branch', async () => {
  const remote = mkdtempSync(join(tmpdir(), 'melos-local-cnb-'));
  const payload = (version, sha256 = 'a'.repeat(64)) => {
    const suffix = '/download/V' + version + '/Melos-Setup-V' + version + '.exe';
    const packages = ['https://cnb.cool/Yourkaikai/Melos/-/releases', github]
      .map(base => ({ url: base + suffix, size: 42, sha256 }));
    return Buffer.from(JSON.stringify({ product: 'melos', schemaVersion: 1, version, packages,
      releasePageUrl: github + '/tag/V' + version }));
  };
  const git = (...args) => execFileSync('git', args, { cwd: remote, windowsHide: true });
  try {
    git('init', '--bare', '--quiet');
    const first = payload('2.0.9'), next = payload('2.0.10');
    assert.throws(() => publishBranch(Buffer.from('{}'), remote));
    assert.throws(() => publishBranch(first, remote, 'test-token'));
    assert.equal(publishBranch(first, remote), true);
    assert.equal(publishBranch(first, remote), false);
    assert.equal(publishBranch(next, remote), true);
    assert.throws(() => publishBranch(first, remote));
    assert.throws(() => publishBranch(payload('2.0.10', 'b'.repeat(64)), remote));
    assert.equal(git('for-each-ref', '--format=%(refname)').toString().trim(), 'refs/heads/melos-updates');
    const fromGit = git('show', 'melos-updates:latest.json');
    assert.deepEqual(fromGit, next);
    await verifyPublicManifest(next, async (url, options) => {
      assert.equal(url, 'https://cnb.cool/Yourkaikai/Melos/-/git/raw/melos-updates/latest.json');
      assert.equal(options.redirect, 'error');
      assert.equal(options.headers, undefined);
      return new Response(fromGit);
    });
    await assert.rejects(verifyPublicManifest(next, async () => new Response(first)));
  } finally {
    rmSync(remote, { recursive: true, force: true });
  }
});

test('BUG-730 CNB matches both full release tags and shortened zero-patch labels', () => {
  assert.equal(releaseTag({version:'2.1.0'}), 'V2.1');
  assert.equal(releaseTag({version:'2.1.0', releasePageUrl:'https://github.com/Yourkaikai/Melos/releases/tag/V2.1.0'}), 'V2.1.0');
  assert.equal(releaseTag({version:'2.1.9'}), 'V2.1.9');
  assert.throws(() => releaseTag({version:'2.1.0/beta'}));
});

for (const [format, eol] of [['LF', '\n'], ['CRLF', '\r\n']]) {
  test('BUG-824 verified transfer retries the last live route and rejects an overflowing partial writer (' + format + ')', () => verifyTransfer(eol));
}

async function verifyTransfer(eol) {
  const { stripTypeScriptTypes } = await import('node:module');
  const { readFile } = await import('node:fs/promises');
  const raw = await readFile(new URL('../website/src/data/verifiedDownload.ts', import.meta.url), 'utf8');
  const ts = raw.replace(/\r?\n/g, eol);
  const source = stripTypeScriptTypes(ts.replace(/^import .+\r?\n/, '')).replaceAll('export ', '');
  const fixtureBytes = Uint8Array.of(1, 2, 3, 4);
  const bytes = await crypto.subtle.digest('SHA-256', fixtureBytes);
  const file = { size: 4, href: github + '/download/' + tag + '/Melos-test.zip',
    sha256: Buffer.from(bytes).toString('hex') };
  const requests = [];
  async function read(_url, { headers }) {
    requests.push(headers.Range);
    const response = { status: 206, headers: { 'content-range': 'bytes 0-3/4' } };
    if (requests.length === 1) {
      const stream = new ReadableStream({ start(controller) {
        controller.enqueue(Uint8Array.of(255, 0));
        controller.enqueue(fixtureBytes);
        controller.close();
      } });
      return new Response(stream, response);
    }
    if (requests.length <= 3) return new Response('', { status: 502 });
    return new Response(fixtureBytes, response);
  }
  const transfer = new Function('MELOS_REPO_URL', 'fetch', source + '\nreturn createTransfer;')(
    github.replace(/\/releases$/, ''), read)(file, tag, 'Melos-test.zip');
  const result = await transfer(new AbortController().signal, () => {});
  assert.deepEqual(requests, Array(4).fill('bytes=0-3'));
  assert.deepEqual(new Uint8Array(await result.arrayBuffer()), fixtureBytes);
}
