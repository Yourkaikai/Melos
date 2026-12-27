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

test('BUG-952 sustain erases on a private ink surface only over active semantic backdrops', () => {
  const source = read('kinetic-stage.js');
  const start = source.indexOf('const composite = ctx;', source.indexOf('fx.drawBack(ctx,'));
  const stop = source.indexOf('// 2. Kinetic Ink', start);
  const flush = source.indexOf('if (hasWords && (!direct', stop);
  const end = source.indexOf('// 3. Inner Stroke', flush);
  assert.ok(start > 0 && stop > start && flush > stop && end > flush);
  const draw = source.slice(start, stop) + source.slice(flush, end);
  for (const [age, motifs, isolated] of [[.5, [1], true], [1, [1], false], [.5, [], false]]) {
    const log = [];
    runInNewContext(draw, {
      airTheme: null, inkStyle: 'silk', STRIP_ENGINES: new Set(['silk']), motifs, hasWords: true, frame: { age, wordCues: [{ start: 0, end: 1 }] }, plan: {}, timing: {},
      sustainCtx: { id: 'ink' }, sustainCanvas: { width: 100, height: 60 },
      ctx: { id: 'scene', drawImage(...args) { log.push(...args.slice(1)); } },
      prepareStrip() { return { x: 5, y: 10, dpi: 2 }; },
      shadeSustain(ctx) { log.push(ctx.id); }
    });
    assert.deepEqual(log, isolated ? ['ink', 5, 10, 50, 30] : ['scene']);
  }
});

test('BUG-953 confirmed seek restarts transport updates and preserves hour precision', () => {
  const viewer = read('viewer.js');
  const clock = viewer.slice(viewer.indexOf('function clockText('), viewer.indexOf('function syncTrackClock('));
  const finish = viewer.slice(viewer.indexOf('function finishSeek('), viewer.indexOf('function requestSeek('));
  let count = 0;
  const result = runInNewContext(clock + finish + 'finishSeek(); finishSeek(); clockText(3661.9)',
    { pendingSeek: { timer: 1 }, clearTimeout() {}, syncTrackClock() { count++; } });
  assert.equal(count, 1);
  assert.equal(result, '1:01:01');
});

test('BUG-1013 non-GradFlow stages follow their own clock and background readiness invalidates ink', () => {
  const stage = read('kinetic-stage.js');
  assert.equal(stage.match(/stage\.engine === 'gradflow' && window\.focusGradFlow\?\.getState/g)?.length, 4);
  assert.equal(read('viewer.js').match(/focusKineticStage\.invalidateBackground\(\)/g)?.length, 2);
});

test('BUG-1015 the incoming track cannot reveal a stale outgoing frame', () => {
  const host = { window: {} };
  runInNewContext(read('album-reveal.js'), host);
  const steps = [];
  const stage = { classList: { add() {}, remove() { steps.push('show'); } } };
  const effect = { cancel() { steps.push('cancel'); } };
  const fade = host.window.createTrackFade(stage, { animate: () => effect }, () => steps.push('clear'));
  fade.update({trackId:1, isConnected:true}, {trackId:2, isConnected:true, isPlaying:true}, true);
  effect.onfinish();
  assert.deepEqual(steps, ['clear','cancel','show']);
  fade.clear();
  assert.equal(steps.length, 3);
});

test('BUG-1016 trial pauses stay visible and do not collapse the open controls', () => {
  const src = read('viewer.js');
  const set = src.match(/if \(dockEl\.inert \|\| dockMore\.hidden\) setDockExpanded\(dockMore.hidden\);/)[0];
  const playback = src.match(/document\.body\.dataset\.playback = .*;/)[0];
  const host = { document: {body:{dataset:{}}}, dockEl:{inert:false}, dockMore:{hidden:false},
    trial:true, playing:false, media:{isConnected:false}, setDockExpanded() { assert.fail(); } };
  runInNewContext(set + playback, host);
  assert.equal(host.document.body.dataset.playback, 'paused');
});

test('BUG-1020 high contrast restores native progress and selected controls after base rules', () => {
  const css = read('stage.css');
  const contrast = css.lastIndexOf('@media (forced-colors: active)');
  assert.ok(contrast > css.indexOf('#track-seek {'));
  assert.match(css.slice(contrast), /#track-seek \{ appearance: auto;/);
  assert.match(css.slice(contrast), /#lyric-lab \.seg-control/);
});

test('BUG-1254 BUG-1255 overlapping leads and missing first word cues', () => {
  const window = { focusEmojiCatalog: { splitGraphemes: Array.from } };
  runInNewContext(read('media-timeline.js'), { window });
  const { prepareLyrics, presentationAt, requiresNativeText } = window.focusMediaTimeline;
  const lines = prepareLyrics([
    { text: 'cat a hat', start: 1, end: 12, words: [{ text: 'a', start: 2, end: 3 }] },
    { text: 'echo', start: 2, end: 4 }, { text: 'next', start: 20, end: 26 },
  ]);
  assert.equal(lines[0].wordCues[4].offset, 4);
  assert.equal(presentationAt(lines, 6, 30).index, 0);
  assert.equal(presentationAt(lines, 15, 30).rest.start, 12);
  for (const text of ['สวัสดี', 'भारत', 'مرحبا', 'a'.repeat(80)]) assert.ok(requiresNativeText(text));
});

test('BUG-1256 releasing an inactive personal background permits a later lookup', () => {
  const source = read('viewer.js');
  const scope = { pictureChecked: true, pictureGeneration: 2, picture: null, pictureStage: {},
    pictureUse: {}, pictureRemove: {}, picturePick: {} };
  runInNewContext(source.slice(source.indexOf('function releasePicture()'), source.indexOf('async function changePicture')) +
    'releasePicture()', scope);
  assert.equal(scope.pictureChecked, false);
  assert.equal(scope.pictureGeneration, 3);
  assert.equal(scope.pictureUse.hidden, true);
  assert.match(source, /activeStage === pictureStage\) setSceneMode\('fixed', defaultStage\)/);
});

test('BUG-1257 scaled overflow gutters do not seek in LTR or RTL', () => {
  const source = read('multiline.js');
  const body = source.slice(source.indexOf('const { left, width } = row.getBoundingClientRect();'),
    source.indexOf('if (x < 0 || x >= row.clientWidth) return;') + 'if (x < 0 || x >= row.clientWidth) return;'.length);
  for (const scale of [.54, .66, 1]) for (const rtl of [true, false]) {
    const row = { offsetWidth: 200, clientWidth: 184, clientLeft: rtl ? 16 : 0,
      getBoundingClientRect: () => ({ left: 50, width: 200 * scale }) };
    const hit = clientX => runInNewContext('(() => {' + body + 'return true;})()', { row, event: { clientX } });
    assert.equal(hit(50 + scale * (rtl ? 5 : 195)), undefined);
    assert.equal(hit(50 + scale * (rtl ? 195 : 5)), true);
  }
  assert.match(source, /const offsetStep =/);
  assert.match(source, /row.dataset.depth === '0'.*entry.geometry = null/);
  assert.match(read('studio.css'), /#stage-gallery \.gallery-scroll \{ min-height: 92px/);
});

test('BUG-1258 delayed verified drift and short seeks respect natural movement', () => {
  const source = read('viewer.js');
  const scope = { performance: { now: () => 2000 } };
  runInNewContext(source.slice(source.indexOf('function confirmsSeek('), source.indexOf('function commitScrub(')), scope);
  const pending = { origin: 30, position: 31, rate: 1, started: 0 };
  assert.equal(scope.confirmsSeek(pending, { position: 33 }), true);
  assert.equal(scope.confirmsSeek(pending, { position: 32 }), false);
  assert.equal(scope.confirmsSeek({ ...pending, rate: 0, position: 30 }, { receivedAt: 2000, position: 30 }), true);
});

test('BUG-1259 layer owners release wrapped ink and semantic plates', () => {
  const source = read('kinetic-stage.js');
  const scope = {};
  runInNewContext(source.slice(source.indexOf('function freeLayer('), source.indexOf('window.focusKineticStage =')), scope);
  const canvas = { getContext() {}, width: 150, height: 240 };
  scope.freeLayer({ warm: { canvas } });
  assert.equal(canvas.width + canvas.height, 0);
  assert.match(read('semantic-fx.js'), /motif\.plate\.width = motif\.plate\.height = 0/);
  assert.match(read('gold.js'), /for \(const plan of inks.keys\(\)\) release/);
});

test('BUG-1260 GradFlow holds a cold morph and retires failed framebuffers', () => {
  const source = read('gradflow-engine.js');
  const branch = source.slice(source.indexOf("if (!morphProg && programs.get('morph')"), source.indexOf('const activeProg = targetProg'));
  for (const compiling of [true, false]) {
    const scope = { programs: new Map([['morph', { status: compiling ? 'compiling' : 'ready' }]]),
      morphProg: !compiling, targetProg: {}, targetCfg: {}, current: {}, state: { type: 3 },
      transitionStart: 0, performance: { now: () => 800 }, releaseFBOs() { scope.released = true; } };
    runInNewContext('if (true) {' + branch, scope);
    assert.equal(scope.state.mix, compiling ? 0 : 1);
    if (compiling) assert.equal(scope.targetProg, null);
    else assert.equal(scope.released, true);
  }
});
