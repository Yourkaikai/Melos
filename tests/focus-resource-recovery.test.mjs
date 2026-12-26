import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createHash } from 'node:crypto';
import { runInNewContext } from 'node:vm';

const read = name => readFileSync(new URL('../src/AFMediaBar/Assets/Focus/' + name, import.meta.url), 'utf8');
test('BUG-885 BUG-886 the only inline script is the local bootstrap, drop and accidental pinch are guarded', () => {
  const html = read('focus.html').replace(/\r\n?/g, '\n');
  const scripts = Array.from(html.matchAll(/<script>([\s\S]*?)<\/script>/g));
  assert.equal(scripts.length, 1);
  const signature = createHash('sha256').update(scripts[0][1]).digest('base64');
  assert.ok(html.includes("script-src 'self' 'sha256-" + signature + "';"));
  for (const image of html.matchAll(/<img\b[^>]+>/g)) assert.match(image[0], /draggable="false"/);
  assert.match(html, /id="custom-lyric-input"[^>]+maxlength="512"/);
  assert.match(read('stage.css'), /html, body \{\s*touch-action: pan-x pan-y/);
  const viewer = read('viewer.js');
  const listeners = {};
  runInNewContext(viewer.slice(viewer.indexOf("for (const type of ['dragover'"), viewer.indexOf('const stageViewport')),
    { document: { addEventListener(name, callback) { listeners[name] = callback; } } });
  for (const event of ['drop', 'dragstart', 'dragover']) {
    let canceled = false;
    listeners[event]({ preventDefault() { canceled = true; } });
    assert.equal(canceled, true);
  }
});

test('BUG-887 recycled sticker surfaces and completed dissolves give their pixel buffers back', () => {
  const canvases = [];
  const window = {};
  const ink = { translate() {}, scale() {}, fillText() {}, measureText() {
    return { actualBoundingBoxLeft: 0, actualBoundingBoxRight: 1, actualBoundingBoxAscent: 1, actualBoundingBoxDescent: 0 };
  } };
  runInNewContext(read('emoji-stickers.js').replace('window.focusEmojiStickers =', 'window.stamp = stampFor; window.focusEmojiStickers ='),
    { window, document: { createElement() { const canvas = { getContext() { return ink; } }; canvases.push(canvas); return canvas; } } });
  for (let i = 0; i < 500; i++) window.stamp(String(i));
  assert.equal(canvases.filter(c => c.width === 144 && c.height === 144).length, 32);
  window.focusEmojiStickers.clear();
  assert.ok(canvases.every(c => c.width === 1 && c.height === 1));
  const viewer = read('viewer.js');
  const blend = runInNewContext(viewer.slice(viewer.indexOf('function releaseDissolve'), viewer.indexOf('function playbackPaused')) +
    '\nblendDissolve', { motionQuery: { matches: false } });
  const image = { width: 3840, height: 2160 };
  assert.equal(blend({}, { image, elapsed: 0.55, duration: 0.6 }, 0.08), null);
  assert.deepEqual(image, { width: 1, height: 1 });
});

test('BUG-895 JPEG metadata, WebP variants and large-but-normal photos stay eligible', async () => {
  const viewer = read('viewer.js');
  const inspect = runInNewContext(viewer.slice(viewer.indexOf('async function pictureDimensions'),
    viewer.indexOf('async function changePicture')) + '\npictureDimensions');
  for (const marker of [0xc0, 0xc2]) {
    const jpeg = Buffer.alloc(65549);
    jpeg.write('ffd8ffe1ffff', 'hex');
    jpeg[65539] = 0xff;
    jpeg[65540] = marker;
    jpeg.write('0008081af423f001', 65541, 'hex');
    assert.deepEqual(Array.from(await inspect(new Blob([jpeg]))), [9200, 6900]);
  }
  for (const variant of ['VP8 ', 'VP8L', 'VP8X']) {
    const data = Buffer.alloc(32);
    data.write('RIFF');
    data.write('WEBP' + variant, 8);
    if (variant === 'VP8 ') {
      data.write('9d012a', 23, 'hex');
      data.writeUInt16LE(4096, 26);
      data.writeUInt16LE(2160, 28);
    } else if (variant === 'VP8L') {
      data[20] = 0x2f;
      data.writeUInt32LE(4095 | (2159 << 14), 21);
    } else {
      data.writeUIntLE(4095, 24, 3);
      data.writeUIntLE(2159, 27, 3);
    }
    assert.deepEqual(Array.from(await inspect(new Blob([data]))), [4096, 2160]);
  }
});
