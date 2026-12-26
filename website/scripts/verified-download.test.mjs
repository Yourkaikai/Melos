import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import test, { after, before } from 'node:test';
import { fileURLToPath } from 'node:url';
import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { createServer } from 'vite';
import { setDownloadMetadata } from './verify-downloads.mjs';

const root = fileURLToPath(new URL('../', import.meta.url));
const version = 'V9.3.1';
const filename = 'Melos-Setup-' + version + '.exe';
const href = 'https://github.com/Yourkaikai/Melos/releases/download/' + version + '/' + filename;
const bytes = Buffer.alloc(1024 * 1024, 'Melos');
const file = data => ({ href, size: data.length, sha256: createHash('sha256').update(data).digest('hex') });
const range = (start, end, data = bytes) => ({
  status: 206, headers: { 'Content-Range': 'bytes ' + start + '-' + (end - 1) + '/' + data.length },
});
const urls = new Set(['v4.gh-proxy.org', 'cdn.gh-proxy.org', 'gh-proxy.com']);
let server, createTransfer, eligibleFile, DigestMismatch;
before(async () => {
  server = await createServer({
    root, configFile: false, appType: 'custom', logLevel: 'error', esbuild: { jsx: 'automatic' },
    server: { middlewareMode: true, hmr: false, watch: null },
    optimizeDeps: { noDiscovery: true },
  });
  ({ createTransfer, eligibleFile, DigestMismatch } = await server.ssrLoadModule('/src/data/verifiedDownload.ts'));
});
after(async () => { await server?.close(); });

test('CNB installer and ZIP are native downloads without a popup, even before hydration', async () => {
  const { PackageActions } = await server.ssrLoadModule('/src/components/PackageActions.tsx');
  const { RELEASE } = await server.ssrLoadModule('/src/data/release.ts');
  for (const zh of [true, false]) {
    for (const name of [RELEASE.installerFilename, RELEASE.portableFilename]) {
      const domestic = 'https://cnb.cool/example/Melos/-/releases/download/' + RELEASE.version + '/' + name;
      const github = 'https://github.com/Yourkaikai/Melos/releases/download/' + RELEASE.version + '/' + name;
      const render = copy => renderToStaticMarkup(createElement(PackageActions, {
        zh, quick: true, mirror: '', controller: {},
        file: { name, filename: name, primary: name.endsWith('.exe'),
          download: { ...file(bytes), href: github, domestic: copy } },
      }));
      const links = render(domestic).match(/<a [^>]+>/g);
      const [link] = links.filter(a => a.includes(domestic));
      assert.equal(links.filter(a => a.includes(domestic)).length, 1);
      assert.match(link, /referrerpolicy="no-referrer"/i);
      assert.match(link, /rel="[^"]*noreferrer/);
      assert.doesNotMatch(link, /target=/);
      if (zh) assert.equal(links[0], link);
      assert.ok(links.some(a => a.includes(github)));
      assert.ok(!render(undefined).includes('cnb.cool'));
    }
  }
});

test('crawler metadata is derived from the published installer, including a shortened release tag', async () => {
  const template = await readFile(new URL('../index.html', import.meta.url), 'utf8');
  const html = setDownloadMetadata(template, '2.0.0', href);
  const obj = JSON.parse(html.match(/<script type="application\/ld\+json">([\s\S]*?)<\/script>/)[1]);
  assert.equal(obj.softwareVersion, '2.0.0');
  assert.equal(obj.downloadUrl, href);
  assert.equal(obj.name, 'Melos');
  assert.throws(() => setDownloadMetadata('', version, href));
});

test('only size-bounded, digest-pinned Melos release assets are eligible', () => {
  assert.ok(eligibleFile(file(bytes), version, filename));
  for (const patch of [{ size: 0 }, { size: 512 * 1024 ** 2 }, { sha256: 'x'.repeat(64) },
    { href: href + '?other' }, { href: href.replace('https:', 'http:') }, { href: 'https://example.invalid/' }]) {
    assert.throws(() => createTransfer({ ...file(bytes), ...patch }, version, filename));
  }
  assert.throws(() => createTransfer(file(bytes), version, '../' + filename));
  assert.throws(() => createTransfer(file(bytes), 'V9.3', filename));
});

function serve(t, send) {
  const calls = [];
  t.mock.method(globalThis, 'fetch', async (url, init) => {
    assert.equal(init.credentials, 'omit');
    assert.equal(init.referrerPolicy, 'no-referrer');
    assert.equal(init.redirect, 'error');
    assert.equal(init.cache, 'no-store');
    const host = new URL(url).host;
    assert.ok(urls.has(host));
    assert.equal(url, 'https://' + host + '/' + href);
    const [, a, b] = /^bytes=(\d+)-(\d+)$/.exec(init.headers.Range);
    const request = { start: Number(a), end: Number(b) + 1, host, signal: init.signal };
    calls.push(request);
    return send(request, calls.length);
  });
  return calls;
}

const run = transfer => transfer(new AbortController().signal, () => {});
const job = (data = bytes) => createTransfer(file(data), version, filename);
test('parallel requests cover the file once and never request a preview before clicking', async t => {
  const data = Buffer.alloc(25 * 1024 ** 2 + 79, 'music');
  const calls = serve(t, ({ start, end }) => new Response(data.subarray(start, end), range(start, end, data)));
  const transfer = job(data);
  assert.equal(calls.length, 0);
  const saved = await run(transfer);
  assert.deepEqual(Buffer.from(await saved.arrayBuffer()), data);
  assert.equal(new Set(calls.map(x => x.host)).size, 3);
  let expected = 0;
  for (const { start, end } of calls.sort((a,b) => a.start - b.start)) {
    assert.equal(start, expected);
    assert.ok(end > start);
    expected = end;
  }
  assert.equal(expected, data.length);
  await assert.rejects(run(transfer));
});

// A sibling range can start before a retry. Check the exact remaining bytes
// independently of the order in which the workers issue their requests.
function assertSuffix(calls, offset) {
  for (const { start, end } of [...calls].sort((a, b) => a.start - b.start)) {
    assert.equal(start, offset);
    assert.ok(end > start);
    offset = end;
  }
  assert.equal(offset, bytes.length);
}

test('incomplete response retries from the missing byte on a different route', async t => {
  const calls = serve(t, ({ start, end }, i) =>
    new Response(bytes.subarray(start, i === 1 ? 301 : end), range(start, end)));
  const result = await run(job());
  assert.deepEqual(Buffer.from(await result.arrayBuffer()), bytes);
  assert.equal(calls[0].start, 0);
  assertSuffix(calls.slice(1), 301);
  assert.notEqual(calls[0].host, calls.find(r => r.start === 301).host);
});

test('network loss retains a resumable checkpoint in the tab', async t => {
  let offline = true;
  const calls = serve(t, ({ start, end }, i) => {
    if (offline && i !== 1) throw new Error('offline');
    return new Response(bytes.subarray(start, offline ? 7214 : end), range(start, end));
  });
  const transfer = job();
  await assert.rejects(run(transfer), /Incomplete transfer/);
  const count = calls.length;
  const retries = calls.filter(c => c.start === 7214);
  assert.deepEqual(new Set(retries.map(c => c.host)), urls);
  assert.ok(retries.length > urls.size);
  offline = false;
  const result = await run(transfer);
  assert.deepEqual(Buffer.from(await result.arrayBuffer()), bytes);
  assertSuffix(calls.slice(count), 7214);
});

test('slow mirrors keep short ranges without holes or redundant downloads', async t => {
  const mib = 1024 ** 2;
  const data = Buffer.alloc(16 * mib + 27, 'slow');
  let now = 0;
  t.mock.method(performance, 'now', () => now);
  const calls = serve(t, ({ start, end }) => {
    now += 8500;
    return new Response(data.subarray(start, end), range(start, end, data));
  });
  const result = await run(job(data));
  assert.deepEqual(Buffer.from(await result.arrayBuffer()), data);
  assert.ok(calls.slice(5).every(r => r.end - r.start <= mib / 2));
  assert.equal(calls.reduce((n, r) => n + r.end - r.start, 0), data.length);
});

test('simultaneous partial reads survive a real pause in all five lanes', async t => {
  const data = Buffer.alloc(18 * 1024 ** 2 + 33, 'pause');
  let reading = true;
  const prefix = 35000;
  const abort = new AbortController();
  const calls = serve(t, ({ start, end, signal }, count) => {
    if (!reading) return new Response(data.subarray(start, end), range(start, end, data));
    const stream = new ReadableStream({
      start(controller) {
        controller.enqueue(data.subarray(start, start + prefix));
        signal.addEventListener('abort', () => controller.error(new Error('paused')));
        if (count === 5) setImmediate(() => abort.abort());
      },
    });
    return new Response(stream, range(start, end, data));
  });
  const transfer = job(data);
  const progress = [];
  await assert.rejects(transfer(abort.signal, state => progress.push(state)), { name: 'AbortError' });
  assert.equal(calls.length, 5);
  assert.deepEqual(progress.at(-1), { received: 5 * prefix, verifying: false, recovering: false });
  reading = false;
  const resumed = await run(transfer);
  assert.deepEqual(Buffer.from(await resumed.arrayBuffer()), data);
  for (const { start } of calls.slice(0, 5)) assert.ok(calls.slice(5).some(c => c.start === start + prefix));
  assert.equal(calls.slice(5).reduce((n, r) => n + r.end - r.start, 5 * prefix), data.length);
});

test('a stalled last 185 kB moves to a proven peer before the normal slow-link deadline', async t => {
  const mib = 1024 ** 2;
  const data = Buffer.alloc(5 * mib, 'suffix');
  let now = 0;
  t.mock.method(performance, 'now', () => now);
  const timers = new Set();
  t.mock.method(globalThis, 'setInterval', fn => { timers.add(fn); return fn; });
  t.mock.method(globalThis, 'clearInterval', fn => timers.delete(fn));
  const calls = serve(t, ({ start, end, signal }, count) => {
    if (count === 5) now = 2100;
    if (count !== 1) return new Response(data.subarray(start, end), range(start, end, data));
    return new Response(new ReadableStream({
      start(controller) {
        controller.enqueue(data.subarray(0, end - 185000));
        signal.addEventListener('abort', () => controller.error(new Error('stalled')));
      },
    }), range(start, end, data));
  });
  const promise = run(job(data));
  await new Promise(r => setImmediate(r));
  now = 4950;
  for (const tick of timers) tick();
  assert.ok(!calls[0].signal.aborted);
  now = 5500;
  for (const tick of timers) tick();
  assert.ok(calls[0].signal.aborted);
  assert.deepEqual(Buffer.from(await (await promise).arrayBuffer()), data);
  assert.equal(calls.length, 6);
  assert.notEqual(calls[5].host, calls[0].host);
  assert.equal(calls[5].start, mib - 185000);
  assert.equal(timers.size, 0);
});

test('200 HTML, wrong total, oversized and wrong start never produce a save', async t => {
  const wrong = [() => new Response('<html/>'),
    ({ start, end }) => new Response(bytes.subarray(start, end), range(start, end, Buffer.alloc(2))),
    ({ start, end }) => new Response(Buffer.alloc(end - start + 1), range(start, end)),
    ({ start, end }) => new Response(bytes.subarray(start, end), range(start + 1, end))];
  let response;
  serve(t, request => response(request));
  for (response of wrong) await assert.rejects(run(job()));
});

test('a same-length corrupted file is discarded and cannot be resumed', async t => {
  serve(t, ({ start, end }) => new Response(Buffer.alloc(end - start), range(start, end)));
  const transfer = job();
  await assert.rejects(run(transfer), DigestMismatch);
  await assert.rejects(run(transfer), /Unavailable/);
});

test('cancel during transfer stops all requests, retry can complete cleanly', async t => {
  const abort = new AbortController();
  let waiting = true;
  const requests = serve(t, ({ start, end, signal }) => {
    if (!waiting) return new Response(bytes.subarray(start, end), range(start, end));
    return new Promise((_, reject) => signal.addEventListener('abort', () => reject(new Error('stop'))));
  });
  const transfer = job();
  const work = transfer(abort.signal, () => {});
  await assert.rejects(run(transfer), /Unavailable/);
  abort.abort();
  await assert.rejects(work, { name: 'AbortError' });
  assert.ok(requests.every(x => x.signal.aborted));
  waiting = false;
  assert.equal((await run(transfer)).size, bytes.length);
});
