import { MELOS_REPO_URL, type Download } from './release';

// Same public release routes as GitHubAcceleratorPolicy. Never take a URL or hash
// from a mirror, query parameter, or local storage. Probes are real file ranges.
const routes = ['https://v4.gh-proxy.org/', 'https://cdn.gh-proxy.org/', 'https://gh-proxy.com/'];
const mib = 1024 * 1024;
const blockSize = 4 * mib;
const lanes = 5;
const maxSize = 180 * mib;

export function eligibleFile(file: Download, version: string, filename: string): boolean {
  return /^V\d+(\.\d+){1,3}$/.test(version) &&
    /^Melos-[\w.-]+\.(exe|zip)$/.test(filename) &&
    file.href === MELOS_REPO_URL + '/releases/download/' + version + '/' + filename &&
    Number.isSafeInteger(file.size) && file.size > 0 && file.size <= maxSize &&
    /^[a-f0-9]{64}$/i.test(file.sha256);
}

export class DigestMismatch extends Error {}
class RangeOverflow extends Error {}

interface Part { next: number; end: number }

// Only the owner writes this range. A broken connection can continue at the
// first byte not yet copied. No second full copy or concurrent last-block writers.
async function readPart(url: string, bytes: Uint8Array, part: Part, stop: AbortSignal,
  progress: (n: number) => void, fasterPeer: () => number, nearFinish: () => boolean) {
  const request = new AbortController();
  const abort = () => request.abort();
  stop.addEventListener('abort', abort, { once: true });
  const started = performance.now();
  let sampleTime = started;
  let sampleOffset = part.next;
  let lastData = started;
  const timer = setInterval(() => {
    const now = performance.now();
    const elapsed = now - started;
    const peer = fasterPeer();
    const speed = (part.next - sampleOffset) / (now - sampleTime);
    if (now - sampleTime >= 2500) {
      sampleTime = now;
      sampleOffset = part.next;
    }
    // Only hand off a trickling range when another worker has actually completed
    // bytes fast enough to pay for a new connection. Slow, healthy links may finish.
    // No other bytes to work on: a recently proven peer can finish the
    // remaining suffix without re-fetching the entire block.
    const idleLimit = nearFinish() && peer >= 80 ? 3000 : peer > 550 ? 5000 : 16000;
    if (now - lastData > idleLimit || elapsed > 90000 ||
        (elapsed > 3500 && now - lastData > 800 && peer > Math.max(550, speed * 4) &&
          part.end - part.next > Math.max(96000, speed * 1800)))
      abort();
  }, 500);
  try {
    const { next: start, end } = part;
    const response = await fetch(url, {
      headers: { Range: 'bytes=' + start + '-' + (end - 1) },
      signal: request.signal, credentials: 'omit', referrerPolicy: 'no-referrer',
      redirect: 'error', cache: 'no-store',
    });
    const length = response.headers.get('content-length');
    if (response.status !== 206 || !response.body ||
        response.headers.get('content-range') !== 'bytes ' + start + '-' + (end - 1) + '/' + bytes.length ||
        (length !== null && Number(length) !== end - start)) throw new Error('Invalid range');
    const stream = response.body.getReader();
    for (;;) {
      const { done, value } = await stream.read();
      if (done) break;
      if (!value.length) continue;
      if (part.next + value.length > end) throw new RangeOverflow('Range overflow');
      lastData = performance.now();
      bytes.set(value, part.next);
      part.next += value.length;
      progress(value.length);
    }
    if (part.next !== end) throw new Error('Truncated range');
  } finally {
    clearInterval(timer);
    stop.removeEventListener('abort', abort);
    request.abort();
  }
}

export interface TransferProgress {
  received: number;
  verifying: boolean;
  recovering: boolean;
}

// One page-local job. Pausing or disconnecting retains bytes only in this tab.
// On a digest mismatch discard the buffer and every partial checkpoint together.
export function createTransfer(file: Download, version: string, filename: string) {
  if (!eligibleFile(file, version, filename)) throw new Error('Invalid release');
  const bytes = new Uint8Array(file.size);
  const pending: Part[] = [];
  for (let next = 0; next < file.size;) {
    // Begin with real 1 MiB pieces. Slow proxies should not own 20 MiB up front.
    const step = pending.length < lanes ? blockSize / 4 :
      file.size - next < blockSize * 3 ? blockSize / 2 : blockSize;
    const end = Math.min(file.size, next + step);
    pending.push({ next, end });
    next = end;
  }
  let received = 0;
  let running = false;
  let disposed = false;
  return async function transfer(signal: AbortSignal, report: (state: TransferProgress) => void): Promise<Blob> {
    if (disposed || running) throw new Error('Unavailable transfer');
    signal.throwIfAborted();
    running = true;
    const batch = new AbortController();
    const abort = () => batch.abort();
    signal.addEventListener('abort', abort, { once: true });
    const sources = routes.map(prefix => ({
      url: prefix + file.href, active: 0, failures: 0, speed: 0, lastHit: -Infinity, lastFailure: -Infinity,
    }));
    let lastReport = -Infinity;
    let lastByte = performance.now(), highWater = received;
    // Route failures may overlap. Bound the total wait with no new bytes,
    // independently of per-request retry budgets.
    const stall = setInterval(() => {
      if (performance.now() - lastByte > (received ? 24000 : 17000)) abort();
    }, 1000);
    function update(n: number) {
      received += n;
      const now = performance.now();
      if (received > highWater) {
        highWater = received;
        lastByte = now;
      }
      if (n && now - lastReport < 150) return;
      lastReport = now;
      report({ received, verifying: false, recovering: n === 0 && sources.some(r => r.failures > 0) });
    }
    async function worker() {
      for (;;) {
        batch.signal.throwIfAborted();
        const part = pending.shift();
        if (!part) return;
        const tried = new Set<string>();
        try {
          while (part.next < part.end) {
            batch.signal.throwIfAborted();
            const options = sources.filter(s => !tried.has(s.url));
            const best = Math.max(0, ...options.map(s => s.speed));
            const rank = (s: typeof sources[number]) =>
              (s.speed || (s.active ? 0 : best / 2)) / (s.active + 1);
            const now = performance.now();
            const penalty = (s: typeof sources[number]) => now - s.lastFailure < 18000 ? s.failures : 0;
            const source = options.sort((a, b) =>
              penalty(a) - penalty(b) || rank(b) - rank(a) || a.active - b.active)[0];
            if (!source) {
              // A single healthy mirror can fail transiently too. Preserve the
              // exclusive range owner until the shared no-progress deadline.
              await new Promise<void>(resolve => {
                const wake = () => {
                  clearTimeout(timer);
                  batch.signal.removeEventListener('abort', wake);
                  resolve();
                };
                const timer = setTimeout(wake, 750);
                batch.signal.addEventListener('abort', wake, { once: true });
              });
              tried.clear();
              continue;
            }
            // Keep slow or recently interrupted links on short requests. Split
            // only ranges we own and put the untouched suffix back in the queue.
            const rate = source.speed;
            const size = rate && rate < 180 ? mib / 2 :
              rate < 450 || source.failures ? mib : rate < 900 ? 2 * mib : blockSize;
            if (part.end - part.next > size) {
              const next = part.next + size;
              pending.unshift({ next, end: part.end });
              part.end = next;
            }
            const start = performance.now();
            const offset = part.next;
            source.active++;
            try {
              await readPart(source.url, bytes, part, batch.signal, update,
                () => Math.max(0, ...sources.map(s =>
                  performance.now() - s.lastHit < 8000 ? s.speed : 0)),
                () => pending.length === 0 && bytes.length - received <= mib);
              const measured = (part.next - offset) / Math.max(performance.now() - start, 1);
              source.lastHit = performance.now();
              source.speed = source.speed ? source.speed * 0.4 + measured * 0.6 : measured;
              source.failures = 0;
            } catch (error) {
              // Missing a clean end-of-stream must not count as a completed block.
              if (error instanceof RangeOverflow || part.next === part.end) {
                received -= part.next - offset;
                part.next = offset;
              }
              if (batch.signal.aborted || error instanceof RangeError) throw error;
              source.lastFailure = performance.now();
              source.speed *= 0.5;
              source.failures++;
              tried.add(source.url);
              update(0);
            } finally {
              source.active--;
            }
          }
        } catch (error) {
          pending.unshift(part);
          throw error;
        }
      }
    }
    try {
      update(0);
      // Wait for all abort handlers to finish before a retry can reuse the buffer.
      // A resumed suffix may be the only range left. Split before workers
      // start, while no in-flight request owns any of the pending bytes.
      while (pending.length && pending.length < lanes) {
        const part = pending.reduce((a,b) => a.end - a.next > b.end - b.next ? a : b);
        if (part.end - part.next < mib / 2) break;
        const middle = part.next + Math.floor((part.end - part.next) / 2);
        pending.push({ next: middle, end: part.end });
        part.end = middle;
      }
      const results = await Promise.allSettled(Array.from({ length: Math.min(pending.length, lanes) }, worker));
      for (const result of results)
        if (result.status === 'rejected' && result.reason instanceof RangeError) throw result.reason;
      if (signal.aborted || pending.length || received !== bytes.length) {
        // The last throttled paint can predate several partial reads. Report
        // exactly what a retry will keep, after every worker has stopped.
        report({ received, verifying: false, recovering: false });
        signal.throwIfAborted();
        throw new Error('Incomplete transfer');
      }
      report({ received, verifying: true, recovering: false });
      const digest = await crypto.subtle.digest('SHA-256', bytes);
      signal.throwIfAborted();
      const hex = Array.from(new Uint8Array(digest), byte => byte.toString(16).padStart(2, '0')).join('');
      disposed = true;
      if (hex !== file.sha256.toLowerCase()) throw new DigestMismatch();
      return new Blob([bytes], { type: 'application/octet-stream' });
    } finally {
      clearInterval(stall);
      running = false;
      signal.removeEventListener('abort', abort);
    }
  };
}
