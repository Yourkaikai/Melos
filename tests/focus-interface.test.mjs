import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';
import { runInNewContext } from 'node:vm';

const read = name => readFileSync(new URL('../src/AFMediaBar/Assets/Focus/' + name, import.meta.url), 'utf8');

function studioFixture(initial) {
  const viewer = read('viewer.js');
  function block(from, until) {
    const start = viewer.indexOf(from);
    const end = viewer.indexOf(until, start);
    assert.ok(start >= 0 && end > start);
    return viewer.slice(start, end);
  }
  const model = [
    block('const STUDIO_PRESETS', '// Runtime state'),
    block('let inkOverride', 'let savedScene'),
    block('function applyStudioPreset', 'function setCustomLyric'),
    block('function chooseInk', 'function seekLine'),
    'let activeStage = {}; function scene(next) { activeStage = next;',
    block('semanticMode = semanticChoice || next.semanticMode', ';'), '; }',
    '({ applyStudioPreset, chooseInk, chooseMode, chooseBlur, scene, mode: () => lyricMode(activeStage),',
    'read: () => [semanticMode,lyricMode(activeStage),blurMode,inkOverride].join("/") })'
  ].join('\n');
  let stored = { 'melos.focus.studio.v1': JSON.stringify(initial) };
  const noop = () => {};
  return (localStorage = {
    getItem: key => stored?.[key],
    setItem: (key, value) => { stored = { [key]: value }; }
  }) => runInNewContext(model, {
    localStorage, catalog: { INK_ENGINES: [{ id: 'test-ink' }] }, syncChrome: noop,
    jumpLine: noop, closePopovers: noop, wake: noop, dockEl: {}, animationFrame: 1, bgNeedsRepaint: false
  });
}

test('BUG-646 focus restores explicit mood and fine tuning, not scene defaults', () => {
  const open = studioFixture();
  assert.equal(open().read(), 'cute/letters/smart/auto');
  open().chooseBlur('crisp');
  const automatic = open();
  automatic.scene({ semanticMode: 'off' }); // Stardust
  assert.equal(automatic.read(), 'off/letters/crisp/auto');
  automatic.scene({}); // Ordinary scenes should not inherit stickers or stardust's override.
  assert.equal(automatic.read(), 'poetic/letters/crisp/auto');
  automatic.scene({ semanticMode: 'poetic' });
  assert.equal(automatic.read(), 'poetic/letters/crisp/auto');
  for (const [preset, state] of [['minimal','off/line/soft/auto'], ['poetic','poetic/letters/smart/auto'], ['vivid','cute/letters/smart/auto']]) {
    open().applyStudioPreset(preset);
    const reopened = open();
    reopened.scene({});
    assert.equal(reopened.read(), state);
    reopened.scene({ semanticMode: 'poetic' });
    assert.equal(reopened.read(), state);
  }
  const customized = open();
  customized.applyStudioPreset('minimal');
  customized.chooseInk('test-ink');
  customized.chooseMode('letters');
  customized.chooseBlur('crisp');
  assert.equal(open().read(), 'off/letters/crisp/test-ink');
  for (const bad of ['{', 'null', '{"fx":"bad","ink":"removed","mode":"bad","blur":"bad"}'])
    assert.equal(open({ getItem: () => bad }).read(), 'cute/letters/smart/auto');
  const fail = () => { throw Error('Storage disabled'); };
  const privateView = open({ getItem: fail, setItem: fail });
  privateView.applyStudioPreset('minimal');
  assert.equal(privateView.read(), 'off/line/soft/auto');
});

test('Icecloud defaults to whole lines and remembers its choice separately from all other backgrounds', () => {
  const cloud = { id: 'icecloud' };
  for (const initial of [undefined, { mode: 'letters' }, { mode: 'line' }, { icecloudMode: 'bad' }]) {
    const open = studioFixture(initial);
    const shared = initial?.mode ?? 'letters';
    const first = open();
    first.scene(cloud);
    assert.equal(first.mode(), 'line');
    first.chooseBlur('crisp');
    first.scene({ id: 'reeded' });
    assert.equal(first.mode(), shared);
    const next = open();
    assert.equal(next.mode(), shared);
    next.scene(cloud);
    next.chooseMode('letters');
    next.scene({ id: 'mist' });
    assert.equal(next.mode(), shared);
    next.chooseMode('line');
    const restored = open();
    restored.scene(cloud);
    assert.equal(restored.mode(), 'letters');
    restored.scene({ id: 'personal' });
    assert.equal(restored.mode(), 'line');
    restored.scene(cloud);
    restored.applyStudioPreset('poetic');
    assert.equal(open().mode(), 'line');
    restored.chooseMode('line');
    restored.scene({ id: 'reeded' });
    restored.applyStudioPreset('vivid');
    restored.scene(cloud);
    assert.equal(restored.mode(), 'line');
    assert.equal(open().mode(), 'letters');
  }
});

test('FEAT-044 gentle motion is independent of lyric presets and stops all Focus audio demand', () => {
  const viewer = read('viewer.js');
  const block = (start, end) => viewer.slice(viewer.indexOf(start), viewer.indexOf(end, viewer.indexOf(start)));
  const model = [
    read('gold-music.js'),
    block('const STUDIO_PRESETS', '// Runtime state'),
    block('let inkOverride', 'let savedScene'),
    block('function applyStudioPreset', 'function setCustomLyric'),
    block('function chooseBackgroundMotion', 'function seekLine'),
    block('function applyBackgroundMotion', 'function paintFrame'),
    block('function advanceClock', 'function stopFrames'),
    '({ chooseBackgroundMotion, applyStudioPreset, enabled: () => followBeat,',
    'draw(now) { const frame = {}; applyBackgroundMotion(frame, advanceClock(now), 0, 0);',
    'return { music: frame.music, time: sceneTime, travel: currentTravel }; } })'
  ].join('\n');
  const messages = [];
  const noop = () => {};
  const data = new Map();
  const open = () => runInNewContext(model, {
    localStorage: { getItem: k => data.get(k), setItem: (k, v) => data.set(k, v) },
    catalog: { INK_ENGINES: [] }, syncChrome: noop, wake: noop, tick: noop, jumpLine: noop, closePopovers: noop,
    dockEl: {}, bgNeedsRepaint: false, window: {}, document: { body: { dataset: { perfTier: 'high' } } },
    host: { postMessage: msg => messages.push(msg.type) }, media: { isPlaying: true, isConnected: true, trackId: 1, canFollowAudio: true },
    lastStamp: 0, currentTravel: 4, sceneTime: 0, playbackPaused: () => false, lyrics: [],
    motionQuery: {}, forcedColors: {}, activeStage: {}, pictureStage: {}, previewLine: null,
    couplingTelemetry: { enterImpulse: 1, flow: 2 }, neutralCoupling: {}
  });
  const first = open();
  assert.equal(first.enabled(), true);
  first.draw(1);
  first.chooseBackgroundMotion('gentle');
  first.chooseBackgroundMotion('gentle');
  first.applyStudioPreset('vivid', 'studio');
  const reopened = open();
  assert.equal(reopened.enabled(), false);
  for (let time = 10; time <= 3000; time += 10) {
    assert.equal(reopened.draw(time).music, undefined);
  }
  const last = reopened.draw(3010);
  assert.ok(Math.abs(last.time - 3 * .88) < 1e-6);
  assert.equal(last.travel, 4);
  assert.deepEqual(messages, ['focusPulse', 'focusPulseStop']);
  reopened.chooseBackgroundMotion('beat');
  reopened.draw(3020);
  assert.equal(open().enabled(), true);
  assert.deepEqual(messages, ['focusPulse', 'focusPulseStop', 'focusPulse']);
});

test('BUG-596 local pictures stay outside the scrolling list and only bounded pixels are kept', async () => {
  const html = read('focus.html');
  const viewer = read('viewer.js');
  const button = html.indexOf('id="picture-pick"');
  assert.ok(button > 0 && button < html.indexOf('class="gallery-scroll"'));
  let closed = 0, decoded = 0, failed = false;
  const bitmap = { width: 4608, height: 2592, close() { closed++; } };
  const canvas = {
    getContext: () => ({ drawImage(image) { assert.equal(image, bitmap); } }),
    toBlob(done, type) {
      assert.deepEqual([this.width, this.height], [2560, 1440]);
      done(failed ? null : { type });
    }
  };
  const start = viewer.indexOf('async function preparePicture');
  const end = viewer.indexOf('async function changePicture', start);
  assert.ok(start > 0 && end > start);
  const prepare = runInNewContext(viewer.slice(start, end) + '\npreparePicture', {
    document: { createElement: () => canvas },
    async createImageBitmap() { decoded++; return bitmap; }
  });
  await assert.rejects(prepare({ type: 'image/svg+xml', size: 100 }));
  await assert.rejects(prepare({ type: 'image/webp', size: 21 * 1024 * 1024 }));
  assert.equal(decoded, 0);
  const png = (w, h) => {
    const data = Buffer.alloc(32);
    data.write('89504e470d0a1a0a0000000d49484452', 'hex');
    data.writeUInt32BE(w, 16);
    data.writeUInt32BE(h, 20);
    return new Blob([data], { type: 'image/png' });
  };
  await assert.rejects(prepare(png(16384, 16384)));
  await assert.rejects(prepare(png(0, 120)));
  await assert.rejects(prepare(new Blob(['no image'], { type: 'image/jpeg' })));
  assert.equal(decoded, 0);
  await assert.rejects(prepare(new Blob(['not a picture'])));
  const unknown = png(640, 480).slice();
  assert.equal(unknown.type, '');
  assert.equal((await prepare(unknown)).type, 'image/jpeg');
  assert.equal((await prepare(png(4608, 2592))).type, 'image/jpeg');
  assert.deepEqual([canvas.width, canvas.height], [1, 1]);
  failed = true;
  await assert.rejects(prepare(png(9200, 6900)));
  assert.equal(closed, 3);
  assert.deepEqual([canvas.width, canvas.height], [1, 1]);
});

function loadViewerText() {
  const window = {};
  for (const module of ['interface-text.js', 'atmosphere/preset.js', 'stage-catalog.js', 'emoji-catalog.js', 'song-scene.js']) {
    runInNewContext(read(module), { window }, { filename: module });
  }
  return window;
}

const han = /\p{Script=Han}/u;

test('BUG-150 switching languages updates control text and accessible names only', () => {
  const { focusText: ui } = loadViewerText();
  const html = read('focus.html');
  const items = Array.from(html.matchAll(/data-i18n(-[\w-]+)?="(\w+)"/g), ([, attr, key]) => ({
    attr: attr?.slice(1), dataset: { i18n: key }, getAttribute: () => key,
    setAttribute(name, value) { assert.equal(this.attr, name); this.textContent = value; },
  }));
  const doc = {
    documentElement: {},
    querySelectorAll: selector => items.filter(el =>
      selector === (el.attr ? '[data-i18n-' + el.attr + ']' : '[data-i18n]')),
  };
  assert.ok(items.length > 70);
  assert.match(html, /id="custom-lyric-input"[^>]*data-i18n-placeholder/);
  assert.doesNotMatch(html, /id="(?:lyric|focus-bilingual-text|custom-lyric-input)"[^>]*data-i18n="/);
  for (const [input, lang, sample] of [
    ['en-US', 'en', 'Try a line'], ['zh-Hant', 'zh-Hant', '試一句'], ['zh-CN', 'zh-Hans', '试一句'],
  ]) {
    assert.equal(ui.setLanguage(input), true);
    assert.equal(ui.setLanguage(lang), false);
    ui.localizeDocument(doc);
    assert.equal(doc.documentElement.lang, lang);
    assert.equal(ui.t('lab'), sample);
    for (const { textContent, dataset } of items) {
      assert.ok(textContent, dataset.i18n);
      assert.notEqual(textContent, dataset.i18n);
      assert.equal(han.test(textContent), lang !== 'en', textContent);
    }
    assert.ok(ui.t('previewing', '$& 風 <b>').includes('$& 風 <b>'));
  }
});

test('lyrics, background and photo remain directly reachable beside playback and tools', () => {
  const html = read('focus.html');
  const dock = html.slice(html.indexOf('<nav class="dock'), html.indexOf('</nav>'));
  const shared = dock.slice(dock.indexOf('id="studio-trigger"'));
  assert.match(dock, /<\/div>\s*<\/div>\s*<\/div>\s*<button id="studio-trigger"/);
  for (const id of ['studio-trigger', 'stage-trigger', 'photo-trigger', 'dock-more']) {
    assert.equal(dock.split('id="' + id + '"').length, 2);
    assert.ok(shared.includes('id="' + id + '"'));
  }
  assert.match(shared, /id="studio-trigger"[^>]*popovertarget="studio-popover" data-studio="lyrics"[^>]*>[\s\S]*?data-i18n="lyricsButton"/);
  assert.match(shared, /id="stage-trigger"[^>]*popovertarget="studio-popover" data-studio="scene"[^>]*>[\s\S]*?data-i18n="backgroundButton"/);
  assert.equal(dock.match(/popovertarget="studio-popover"/g)?.length, 2);
  const tabs = Array.from(html.matchAll(/role="tab" id="([^"]+)" [^>]*aria-controls="([^"]+)" data-page="([^"]+)"/g));
  assert.deepEqual(tabs.map(tab => tab[3]), ['lyrics', 'type', 'scene']);
  for (const [, id, panel] of tabs) {
    const target = html.match(new RegExp('<div [^>]*id="' + panel + '"[^>]*>'))?.[0] || '';
    assert.ok(target.includes('role="tabpanel"') && target.includes('aria-labelledby="' + id + '"'));
  }
  const { focusText: ui } = loadViewerText();
  for (const [locale, scene, style] of [['zh-CN', '换背景', '歌词'], ['zh-Hant', '換背景', '歌詞'], ['en', 'Background', 'Lyrics']]) {
    ui.setLanguage(locale);
    assert.equal(ui.t('backgroundButton'), scene);
    assert.equal(ui.t('lyricsButton'), style);
  }
});

test('brush samples paint on palette changes and only animate the requested stroke', () => {
  const { focusCatalog } = loadViewerText();
  let accent = '#a9d7fe', next = 0;
  const frames = new Map();
  const window = {};
  runInNewContext(read('brush-swatches.js'), {
    window,
    getComputedStyle: () => ({ color: accent }),
    performance: { now: () => 0 },
    requestAnimationFrame(fn) { frames.set(++next, fn); return next; },
    cancelAnimationFrame(handle) { frames.delete(handle); }
  });
  const brushes = focusCatalog.INK_ENGINES.filter(ink => ink.id !== 'auto').map(({ id }) => {
    let paints = 0;
    const noop = () => {};
    const ctx = {
      save: noop, restore: noop, scale: noop, translate: noop, beginPath: noop, closePath: noop,
      fill: noop, stroke: noop, lineTo: noop, moveTo: noop, arc: noop, ellipse: noop, fillRect: noop,
      quadraticCurveTo: noop, bezierCurveTo: noop, clearRect() { paints++; },
      createLinearGradient: () => ({ addColorStop: noop }), createRadialGradient: () => ({ addColorStop: noop }),
    };
    const button = { dataset: { inkId: id }, querySelector: () => canvas };
    const canvas = { parentElement: button, getContext: () => ctx, paints: () => paints };
    return canvas;
  });
  const api = window.focusBrushSwatches;
  const host = { querySelectorAll: () => brushes };
  function step(now) {
    assert.equal(frames.size, 1);
    const [id, callback] = frames.entries().next().value;
    frames.delete(id);
    callback(now);
  }
  api.paint(host, false);
  api.paint(host, false);
  assert.ok(brushes.every(c => c.paints() === 1));
  assert.equal(frames.size, 0);
  api.play(brushes[0].parentElement);
  step(300);
  assert.equal(brushes[0].paints(), 2);
  assert.equal(brushes[1].paints(), 1);
  api.play(brushes[1].parentElement);
  step(900);
  assert.equal(frames.size, 0);
  assert.equal(brushes[0].paints(), 3);
  api.play(brushes[2].parentElement);
  accent = '#f4adc8';
  api.paint(host, true);
  assert.equal(frames.size, 0);
  assert.ok(brushes.every(c => c.paints() >= 2));
});

test('BUG-150 all scenes, menus and pens are localized without changing the renderer catalog', () => {
  const { focusText: ui, focusCatalog: stages, focusEmojiCatalog: emoji } = loadViewerText();
  const before = JSON.stringify([stages, emoji]);
  for (const lang of ['zh-Hant', 'en']) {
    ui.setLanguage(lang);
    const labels = [];
    for (const entry of stages.STAGES) {
      const { name, texture, note } = ui.stage(entry);
      labels.push(name, texture, note);
    }
    for (const item of stages.INK_ENGINES) {
      const { short, label, desc } = ui.ink(item);
      labels.push(short, label, desc);
    }
    for (const group of emoji.collections) labels.push(ui.collection(group));
    for (const label of labels) {
      assert.ok(label);
      assert.equal(han.test(label), lang !== 'en', label);
    }
  }
  assert.equal(JSON.stringify([stages, emoji]), before);
});

test('BUG-150 scene explanations change language without translating matched words', () => {
  const { focusText: ui, focusSongScene: pick } = loadViewerText();
  const title = pick.fromTitle('花開');
  const lyric = pick.fromLyrics({ title: 'A', artist: 'B' }, [{ parts: ['Sunlight'], start: 0 }]);
  assert.equal(title.note, 'titleMatch');
  assert.equal(lyric.note, 'lyricMatch');
  ui.setLanguage('en');
  assert.equal(ui.t(title.note, title.word), 'Inspired by “花開” in the title');
  ui.setLanguage('zh-TW');
  assert.ok(ui.t(lyric.note, lyric.word).includes('Sunlight'));
  for (const [gap, expected] of [[2, 'fast'], [4, 'relaxed'], [6, 'slow']]) {
    const lines = Array.from({length: 6}, (_, i) => ({ parts: ['123'], start: gap * i }));
    assert.equal(pick.fromLyrics({ title: '', artist: '' }, lines).note, expected);
  }
});

test('BUG-151 every emoji button actually triggers its advertised effect in every language', () => {
  const { focusText: ui, focusEmojiCatalog: emoji } = loadViewerText();
  for (const locale of ['zh-Hans', 'zh-Hant', 'en']) {
    ui.setLanguage(locale);
    for (const item of emoji.entries) {
      const word = ui.motif(item);
      assert.equal(han.test(word), locale !== 'en', word);
      assert.deepEqual(Array.from(emoji.select(word), hit => hit.id), [item.id], locale + ' ' + word);
    }
  }
});

test('BUG-151 every sample preserves the order of its effects and fits the input limit', () => {
  const { focusText: ui, focusEmojiCatalog: emoji } = loadViewerText();
  const before = JSON.stringify(emoji);
  const ids = text => Array.from(emoji.select(text), hit => hit.id);
  for (const locale of ['zh-Hans', 'zh-Hant', 'en']) {
    ui.setLanguage(locale);
    for (const original of emoji.randomPool) {
      const { label, parts, description } = ui.sample(original);
      const text = parts.join('');
      if (locale === 'en') assert.ok(!han.test(label + text + description), original.id);
      assert.ok(emoji.splitGraphemes(text).length <= 64);
      assert.deepEqual(ids(text), ids(original.parts.join('')), locale + ' ' + label);
    }
  }
  assert.equal(JSON.stringify(emoji), before);
});

test('BUG-311 contrast lyrics page by keyboard, keep a line for context and reset only on lyric change', () => {
  const viewer = read('viewer.js');
  const start = viewer.indexOf('    const accessible = frame.text');
  const end = viewer.indexOf('\n  }', start);
  const down = viewer.indexOf("  document.addEventListener('keydown',");
  const up = viewer.indexOf("  window.addEventListener('focus-flag-font-ready'", down);
  assert.ok(start > 0 && end > start && down > 0 && up > down);
  // Run the production handler with the same scroller dimensions as the 420 x 280 WebView2 probe.
  const lyricLive = {
    textContent: '', scrollTop: 0, clientHeight: 163, scrollHeight: 689,
    scrollBy(_x, y) { this.scrollTop = Math.max(0, this.scrollTop + y); },
  };
  let dispatch, open = false;
  const scope = {
    document: { addEventListener(type, listener) { if (type === 'keydown') dispatch = listener; } },
    photo: { active: false }, frame: { text: '首行' }, line: { translation: 'Translation' }, previewLine: false, bilingualEnabled: true,
    emptyTitle: { textContent: 'Song' }, emptyDetail: { textContent: 'No synced lyrics' }, showEmpty: false,
    lyricLive, forcedColors: { matches: true }, dockEl: { inert: false },
    getComputedStyle: () => ({ lineHeight: '25.515px' }), isAnyPopoverOpen: () => open,
  };
  runInNewContext(viewer.slice(down, up), scope);
  const render = runInNewContext("() => {" + viewer.slice(start, end) + "}", scope);
  function press(key, input = false) {
    let prevented = false;
    dispatch({ key, target: { matches: () => input }, preventDefault() { prevented = true; } });
    return prevented;
  }
  render();
  assert.equal(lyricLive.textContent, '首行\nTranslation');
  assert.ok(press('PageDown'));
  const y = lyricLive.scrollTop;
  assert.ok(y > 130 && y < 140);
  render();
  assert.equal(lyricLive.scrollTop, y);
  assert.ok(press('PageUp'));
  assert.equal(lyricLive.scrollTop, 0);
  assert.ok(press('PageDown'));
  scope.frame.text = '';
  scope.showEmpty = true;
  render();
  assert.equal(lyricLive.textContent, 'Song\nNo synced lyrics');
  assert.equal(lyricLive.scrollTop, 0);
  assert.ok(!press('PageDown', true));
  open = true;
  assert.ok(!press('PageDown'));
  open = false;
  scope.forcedColors.matches = false;
  assert.ok(!press('PageDown'));
  scope.forcedColors.matches = true;
  lyricLive.scrollHeight = lyricLive.clientHeight;
  assert.ok(!press('PageDown'));
  assert.equal(lyricLive.scrollTop, 0);
});

test('BUG-520 pointer scrubbing commits once, survives stale clocks and honors cancellation', () => {
  const js = read('viewer.js');
  const listeners = {}, sent = [];
  const trackSeek = {
    addEventListener(type, handler) { listeners[type] = handler; },
    getBoundingClientRect: () => ({ left: 100, width: 400 }),
    setPointerCapture(id) { this.pointer = id; },
    hasPointerCapture(id) { return this.pointer === id; },
    releasePointerCapture() { this.pointer = null; },
    get valueAsNumber() { return Number(this.value); },
    style: { setProperty() {} }, getAttribute() {}, setAttribute() {},
  };
  const scope = {
    trackSeek, trackStrip: {}, dockEl: {}, dockPlayback: {}, photo: { active: false }, stageViewport: { focus() {} },
    stageStatus: {}, trackPosition: {}, document: {}, timeline: { positionAt: () => 21 },
    media: { trackId: 12, canSeek: true, duration: 240 }, host: { postMessage: msg => sent.push(msg) },
    scrub: null, pendingSeek: null, seekSequence: 0, previewLine: null, clockTimer: 0, performance,
    clockText: String, t: String, dismissStatus() {}, scheduleStatusDismiss() {}, scheduleAutoHide() {},
    clearTimeout() {}, setTimeout(callback) { scope.timeout = callback; },
  };
  runInNewContext(js.slice(js.indexOf('  function syncTrackClock()'), js.indexOf('  function syncMediaChrome()')), scope);
  const point = clientX => ({ clientX, isPrimary: true, button: 0, pointerId: 2, preventDefault() {} });
  listeners.pointerdown(point(200));
  assert.equal(trackSeek.valueAsNumber, 60);
  listeners.pointermove(point(400));
  assert.equal(trackSeek.valueAsNumber, 180);
  assert.equal(sent.length, 0);
  listeners.pointerup(point(400));
  listeners.lostpointercapture(point(400));
  scope.syncTrackClock();
  assert.equal(trackSeek.valueAsNumber, 180);
  assert.equal(sent.length, 1);
  assert.equal(sent[0].position, 180);
  scope.timeout();
  assert.equal(scope.stageStatus.textContent, 'seekFailed');
  assert.equal(trackSeek.valueAsNumber, 21);
  listeners.pointerdown(point(205));
  listeners.pointercancel(point(205));
  listeners.pointerup(point(205));
  listeners.pointerdown(point(205));
  scope.media.trackId++;
  listeners.pointerup(point(300));
  assert.equal(sent.length, 1);
});

function mountVerses() {
  const window = loadViewerText();
  const drawn = [];
  window.focusEmojiStickers = { draw: (_, motif) => drawn.push(motif.id) };
  const document = { createElement() {
    return {
      children: [], dataset: {}, classList: { toggle() {}, remove(name) { delete this[name]; }, add(name) { this[name] = true; } },
      style: { setProperty(name, value) { this[name] = value; }, removeProperty(name) { delete this[name]; } },
      offsetHeight: 34, scrollHeight: 34,
      get firstElementChild() { return this.children[0]; },
      setAttribute() {}, addEventListener() {}, getContext() {},
      insertBefore(child, next) {
        child.parent = this;
        this.children.splice(next ? this.children.indexOf(next) : this.children.length, 0, child);
      },
      append(child) { child.parent = this; this.children.push(child); },
      replaceChildren() { this.children = []; },
      remove() { this.parent.children.splice(this.parent.children.indexOf(this), 1); },
      querySelector(selector) {
        return this.children.map(el => '.' + el.className === selector ? el : el.querySelector(selector)).find(Boolean);
      },
    };
  }};
  for (const file of ['media-timeline.js', 'multiline.js']) runInNewContext(read(file), { window, document });
  const stage = window.focusCatalog.resolveStage('sea');
  const stack = document.createElement();
  const verses = window.createFocusVerses(stack, () => {});
  return { drawn, stage, stack, verses };
}

test('BUG-521 live verses show the catalog sticker only on the active lyric in vivid mode', () => {
  const { drawn, stage, stack, verses } = mountVerses();
  const lines = ['咖啡 再续杯', '咖啡色', '晚安'].map((text, i) => ({ text, start: i * 5, end: i * 5 + 5 }));
  const show = (index, mode = 'cute') => {
    verses.render(lines, { index, age: 1 }, 5 * index + 1, 960, 540, false, true,
      false, stage, { scale: 1 }, true, 1, true, mode);
    return Boolean(stack.querySelector('.verse-sticker'));
  };
  assert.equal(stage.semanticMode, 'poetic');
  assert.equal(show(0, stage.semanticMode), false, 'sea leaves the lyric clear until vivid is selected');
  assert.equal(show(0), true);
  assert.equal(show(0), true);
  assert.deepEqual(drawn, ['coffee']);
  assert.equal(show(0, 'poetic'), false);
  assert.equal(show(0, 'off'), false);
  assert.equal(show(1), false);
  assert.equal(show(2), true);
  assert.deepEqual(drawn, ['coffee', 'sleep']);
});

test('the singing line keeps its center and outer previews sit closer to the adjacent lyrics', () => {
  const { stack, verses, stage } = mountVerses();
  const lines = Array.from({ length: 7 }, (_, i) => ({ text: String(i), start: i * 5, end: i * 5 + 5 }));
  function positions(index, height) {
    verses.render(lines, { index, age: 1 }, index * 5 + 1, 960, height, false, true,
      false, stage, { scale: 1 }, true, 1);
    const spacing = parseFloat(stack.style['--verse-slot']);
    return stack.children.filter(row => !row.inert).map(row => spacing * row.style['--step']).sort((a, b) => a - b);
  }
  const full = positions(3, 720);
  assert.equal(full.length, 5);
  assert.equal(full[2], 0);
  assert.ok(full[3] > 0 && full[4] > full[3] && full[4] - full[3] < full[3]);
  assert.equal(full[0], -full[4]);
  assert.equal(full[1], -full[3]);
  assert.deepEqual(positions(4, 720), full);
  const compact = positions(4, 450);
  assert.equal(compact.length, 3);
  assert.equal(compact[1], 0);
  assert.equal(compact[0], -compact[2]);
});

test('CJK lines prefer a central pause without isolating a short introductory clause or losing word cues', () => {
  const { stack, verses, stage } = mountVerses();
  const lines = ['从前，有人时常站在这座老桥上等我', '風が吹いて、波が止まる', '走过那条小路，我们再回头']
    .map((text, i) => ({ text, start: i * 5, end: i * 5 + 5 }));
  const parts = ['走过那条小路，', '我们再回头'];
  Object.assign(lines[2], { parts, partStarts: [0, 2] });
  verses.render(lines, { index: 2, age: 1 }, 11, 820, 450, true, true,
    true, stage, { scale: 1 }, true, 1);
  const [lead, japanese, timed] = stack.children.map(row => row.firstElementChild);
  assert.notEqual(lead.style.wordBreak, 'keep-all');
  assert.equal(japanese.style.wordBreak, 'keep-all');
  assert.equal(timed.style.wordBreak, 'keep-all');
  assert.deepEqual(timed.children.map(span => span.textContent), parts);
  assert.deepEqual(timed.children.map(span => Boolean(span.classList['is-ahead'])), [false, true]);
});

test('BUG-536 transport buttons skip recordings, independent of lyric lines or seek permission', () => {
  const script = read('viewer.js');
  const events = [];
  const posted = {};
  const context = {
    prevTrackBtn: { addEventListener(type, handler) { posted.previous = handler; } },
    nextTrackBtn: { addEventListener(type, handler) { posted.next = handler; } },
    host: { postMessage(message) { events.push([message.type, message.trackId]); } },
    media: { trackId: 42, canSkipPrevious: false, canSkipNext: true, canSeek: false },
    previewLine: null, scrub: null, wake() {},
  };
  const fn = script.slice(script.indexOf('  function skipTrack('), script.indexOf('  function togglePause('));
  const binds = script.split('\n').filter(line => /(?:prev|next)TrackBtn\.addEventListener/.test(line));
  runInNewContext([fn, ...binds].join('\n'), context);
  posted.previous();
  posted.next();
  context.media.canSkipPrevious = true;
  posted.previous();
  context.previewLine = {};
  posted.next();
  context.previewLine = null;
  context.scrub = {};
  posted.previous();
  assert.deepEqual(events, [['skipNext', 42], ['skipPrevious', 42]]);
  assert.match(script, /if \(key === 'ArrowRight'\).*jumpLine\(1\)/);
  assert.match(script, /if \(key === 'ArrowLeft'\).*jumpLine\(-1\)/);
});

test('BUG-724 focus hides cursor only in active fullscreen quiet mode and wakes immediately on fullscreen re-entry', () => {
  const css = read('stage.css');
  const verseArtCss = read('verse-art.css');
  const script = read('viewer.js');

  assert.doesNotMatch(css, /body\.is-quiet\s*\{\s*cursor:\s*none/m);
  assert.doesNotMatch(css, /body\.is-quiet\s+\.verse:not\(:disabled\)\s*\{\s*cursor:\s*none/m);
  assert.doesNotMatch(css, /body\.is-fullscreen\.is-quiet\s*\{\s*cursor:\s*none/m);
  assert.doesNotMatch(css, /^#photo\s*\{[^}]*cursor:\s*none/m);
  assert.match(css, /body\.is-fullscreen\.is-window-active\.is-quiet\s*\{\s*cursor:\s*none;/m);
  assert.match(css, /body\.is-fullscreen\.is-window-active\.is-quiet\s+\.verse:not\(:disabled\)\s*\{\s*cursor:\s*none;/m);
  assert.match(css, /body\.is-fullscreen\.is-window-active\s+#photo\s*\{\s*cursor:\s*none;\s*\}/m);
  assert.match(css, /body:is\(:not\(\.is-quiet\), :not\(\.is-fullscreen\), :not\(\.is-window-active\)\)\s+\.verse\[data-seekable="true"\]:not\(\[inert\]\):hover/);
  assert.doesNotMatch(verseArtCss, /body:not\(\.is-quiet\)\s+\.verse/);
  assert.match(verseArtCss, /body:is\(:not\(\.is-quiet\), :not\(\.is-fullscreen\), :not\(\.is-window-active\)\)\s+\.verse\[data-cue-time\]/);
  assert.match(verseArtCss, /body:is\(:not\(\.is-quiet\), :not\(\.is-fullscreen\), :not\(\.is-window-active\)\)\s+\.verse\[data-depth="2"\]:hover/);

  const start = script.indexOf("  // Cursor visibility can generate a synthetic move at the same coordinates.");
  const end = script.indexOf("  document.addEventListener('pointerdown',", start);
  const syncStart = script.indexOf("  function syncFullscreenButton()");
  const syncEnd = script.indexOf("  async function toggleFullscreen()", syncStart);
  assert.ok(start > 0 && end > start && syncStart > 0 && syncEnd > syncStart);

  const listeners = {};
  const bodyClasses = new Set(['is-quiet']);
  const fullBtnClasses = new Set();
  const makeClassList = set => ({
    toggle(name, force) {
      const next = force === undefined ? !set.has(name) : Boolean(force);
      if (next) set.add(name); else set.delete(name);
      return next;
    },
    contains: name => set.has(name),
  });
  const cursorHidden = () =>
    bodyClasses.has('is-fullscreen') && bodyClasses.has('is-window-active') && bodyClasses.has('is-quiet');
  let wakes = 0, hides = 0, reveals = 0, cancels = 0;
  let nowMs = 1000;
  const scope = {
    document: {
      body: { classList: makeClassList(bodyClasses) },
      fullscreenElement: null,
      hasFocus: () => false,
      addEventListener(type, handler) { listeners[type] = handler; },
    },
    window: {},
    performance: { now: () => nowMs },
    host: {},
    media: { isFullScreen: false, isWindowActive: true },
    photo: { active: false },
    fullBtn: { classList: makeClassList(fullBtnClasses), setAttribute() {}, title: '' },
    dockEl: { inert: true },
    studioPopover: {},
    stageViewport: { contains: () => true },
    bgWrap: { getBoundingClientRect: () => ({ left: 0 }) },
    height: 720,
    width: 1280,
    lastPtrX: -999,
    lastPtrY: -999,
    quietEnteredAt: 0,
    dockHovered: false,
    revealTimer: 0,
    t: k => k,
    wake() { wakes++; scope.dockEl.inert = false; bodyClasses.delete('is-quiet'); },
    scheduleAutoHide() { hides++; },
    cancelReveal() { cancels++; scope.revealTimer = 0; },
    showWindowActions() {},
    isPopoverOpen: () => false,
    setTimeout() { reveals++; return 1; },
  };

  runInNewContext([script.slice(syncStart, syncEnd), script.slice(start, end)].join('\n'), scope);

  // 1. Windowed + active: dock stays quiet on middle hover, cursor stays visible.
  scope.syncFullscreenButton();
  scope.syncWindowActive();
  assert.equal(cursorHidden(), false);
  listeners.pointermove({ pointerType: 'mouse', clientX: 400, clientY: 300, buttons: 0, target: {} });
  assert.equal(wakes, 0);
  assert.equal(scope.dockEl.inert, true);
  assert.equal(cancels, 1);
  assert.equal(cursorHidden(), false);

  // 2. Fullscreen + inactive (e.g., secondary monitor while working on primary monitor): cursor NEVER hides.
  scope.media.isFullScreen = true;
  scope.media.isWindowActive = false;
  scope.syncFullscreenButton();
  scope.syncWindowActive();
  assert.equal(bodyClasses.has('is-fullscreen'), true);
  assert.equal(bodyClasses.has('is-window-active'), false);
  assert.equal(cursorHidden(), false);

  // 3. Fullscreen + active: quiet hides cursor, synthetic zero-distance move does not wake, real move wakes.
  scope.media.isWindowActive = true;
  scope.syncWindowActive();
  assert.equal(cursorHidden(), true);
  scope.lastPtrX = 400;
  scope.lastPtrY = 300;
  listeners.pointermove({ pointerType: 'mouse', clientX: 400, clientY: 300, buttons: 0, target: {} });
  assert.equal(wakes, 0);
  assert.equal(cursorHidden(), true);
  listeners.pointermove({ pointerType: 'mouse', clientX: 403, clientY: 300, buttons: 0, target: {} });
  assert.equal(wakes, 1);
  assert.equal(scope.dockEl.inert, false);
  assert.equal(cursorHidden(), false);

  // 4. Leaving active fullscreen resets lastPtrX/Y so re-entering at the exact same pixel wakes immediately.
  listeners.pointerleave();
  scope.dockEl.inert = true;
  bodyClasses.add('is-quiet');
  assert.equal(cursorHidden(), true);
  listeners.pointermove({ pointerType: 'mouse', clientX: 403, clientY: 300, buttons: 0, target: {} });
  assert.equal(wakes, 2);
  assert.equal(scope.dockEl.inert, false);
  assert.equal(cursorHidden(), false);
});

test('BUG-816 short seeks reject static readback and natural playback drift', () => {
  const js = read('viewer.js');
  const scope = { performance: { now: () => 300 } };
  runInNewContext(js.slice(js.indexOf('  function confirmsSeek('), js.indexOf('  function commitScrub(')), scope);
  const seek = { started: 0, rate: 1, origin: 10, position: 10.5 };
  assert.equal(scope.confirmsSeek(seek, { position: 10 }), false);
  assert.equal(scope.confirmsSeek(seek, { position: 10.3 }), false);
  assert.equal(scope.confirmsSeek(seek, { position: 10.5 }), true);
  seek.position = 9.7;
  assert.equal(scope.confirmsSeek(seek, { position: 10.1 }), false);
  assert.equal(scope.confirmsSeek(seek, { position: 9.7 }), true);
});
