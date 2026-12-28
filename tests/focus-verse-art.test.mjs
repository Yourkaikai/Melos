import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';

function load(name, window, document) {
  const url = new URL('../src/AFMediaBar/Assets/Focus/' + name, import.meta.url);
  new Function('window', 'document', readFileSync(url, 'utf8'))(window, document);
}

test('BUG-697 parent preview scale and line animation leave wrapped glyph geometry unchanged', () => {
  const window = {};
  const source = readFileSync(new URL('../src/AFMediaBar/Assets/Focus/gray-lyrics.js', import.meta.url), 'utf8');
  const text = { data: '风又来', fontSize: '20px', fontFamily: 'serif', fontWeight: '500' };
  let zoom = 1;
  const rect = (x, y, w, h) => ({ left: 105 + x * zoom, top: 43 + y * zoom, width: w * zoom, height: h * zoom });
  const row = {
    classList: { contains: () => false }, firstElementChild: text, width: '40px',
    getBoundingClientRect: () => rect(0, 0, 40, 52)
  };
  const document = {
    createTreeWalker() {
      let seen = false;
      return { currentNode: text, nextNode: () => { if (seen) return false; seen = true; return true; } };
    },
    createRange() {
      let index;
      return {
        setStart(_node, start) { index = start; }, setEnd() {},
        getBoundingClientRect: () => rect([0, 20, 10][index], index === 2 ? 28 : 0, 20, 24),
      };
    }
  };
  new Function('window', 'document', 'NodeFilter', 'getComputedStyle', source)(
    window, document, { SHOW_TEXT: 4 }, el => el);
  for (zoom of [1, .71, .53 * .68, .77 * .95]) {
    const plan = window.focusStageType.measureVerse(row, { w: 160, h: 90 });
    assert.equal(plan.rows, 2);
    assert.ok(Math.abs(plan.width - 40) < 1e-6);
    assert.ok(Math.abs(plan.height - 52) < 1e-6);
    plan.glyphs.forEach((glyph, i) => {
      assert.ok(Math.abs(glyph.advance - 20) < 1e-6);
      assert.ok(Math.abs(glyph.x - [70, 90, 80][i]) < 1e-6);
      assert.ok(Math.abs(glyph.y - [31, 31, 59][i]) < 1e-6);
    });
  }
});

function timeline() {
  const window = { focusEmojiCatalog: { splitGraphemes: text => [...text] } };
  load('media-timeline.js', window);
  return window;
}

const vocal = {
  start: 0, end: 3, text: '等天明',
  words: [{ text: '等', start: 0, end: .2 }, { text: '天明', start: 1, end: 3 }],
};

function readCanvas(age, options = {}, mode = 'letters') {
  const window = timeline();
  const [line] = window.focusMediaTimeline.prepareLyrics([vocal]);
  const glyphs = [...vocal.text].map((char, index) => ({
    char, index, row: 0, cx: 20 + 20 * index, cy: 50, nx: .2, ny: .5, top: 30, originY: 24,
    inkBounds: { left: 10 + 20 * index, right: 30 + 20 * index },
  }));
  const plan = { glyphs, colorGlyphs: [], font: '500 20px serif', size: 20, centerX: 50, centerY: 50, halfWidthNorm: .3 };
  const guide = [], edges = [];
  let observed;
  window.focusStageType = { layout: () => plan };
  window.focusInkLayers = { stamp() {} };
  window.focusCoverFields = { waterline: () => 1 };
  window.focusAirStage = { draw(_ctx, _frame, _theme, _plan, timing) { observed = timing; } };
  load('kinetic-stage.js', window, { createElement: () => ({ getContext: () => ({}) }) });
  const ink = {
    save() {}, restore() {}, fillRect() {},
    fillText(char) { guide.push(char); },
    createLinearGradient(x) { edges.push(x); return { addColorStop() {} }; },
  };
  window.focusKineticStage.draw(ink, { w: 100, h: 100, t: 0, isLive: true, age, ...line, ...options },
    { id: 'tide', inkStyle: 'prism', inkVariant: 'water' }, mode, 'auto');
  return { guide: guide.join(''), edges, enters: [...observed.enters], leaves: [...observed.leaves] };
}

test('BUG-701: a solo line reveals timed words without a grey copy of the phrase', () => {
  for (const paused of [false, true]) {
    const first = readCanvas(.5, { paused });
    assert.equal(first.guide, '');
    assert.deepEqual(first.enters, [1, 0, 0]);
    const held = readCanvas(1.6, { paused });
    assert.equal(held.guide, '');
    assert.deepEqual(held.enters, [1, 1, 1]);
    assert.deepEqual(readCanvas(.5, { paused }), first);
    assert.equal(readCanvas(.5, { paused, verse: {} }).guide, '天明');
  }
  const delayed = readCanvas(.25, { wordCues: Array(3).fill({ start: .6, end: 2 }) });
  assert.equal(delayed.guide, '');
  assert.deepEqual(delayed.enters, [0, 0, 0]);
  assert.equal(readCanvas(.5, {}, 'line').guide, '');
});

test('a whole held word follows one edge through pause and seek', () => {
  const beginning = readCanvas(1.4);
  const ending = readCanvas(2.5);
  assert.equal(beginning.edges.length, 1);
  assert.equal(ending.edges.length, 1);
  assert.ok(beginning.edges[0] < ending.edges[0]);
  assert.deepEqual(readCanvas(1.4, { paused: true }), beginning);
  assert.deepEqual(readCanvas(1.4, { reduced: true }).edges, []);
  assert.equal(readCanvas(.5, { wordCues: null }).guide, '');
});

test('a stacked line keeps its neutral preview through particle arrival and departure', () => {
  const multi = { verse: {}, wordCues: null };
  assert.equal(readCanvas(0, multi).guide, vocal.text);
  assert.equal(readCanvas(1.5, multi).guide, '');
  assert.equal(readCanvas(2.98, multi).guide, vocal.text);
  assert.equal(readCanvas(2.98, { verse: {} }).guide, vocal.text);
});

test('BUG-687: the reading guide never repaints a finished lyric during exit', () => {
  for (const age of [2.96, 2.99, 3]) {
    assert.equal(readCanvas(age).guide, '');
    assert.equal(readCanvas(age, { paused: true }).guide, '');
    assert.equal(readCanvas(age, { wordCues: null }).guide, '');
  }
  assert.deepEqual(readCanvas(3).leaves, [1, 1, 1]);
  assert.equal(readCanvas(.5, { paused: true, verse: {} }).guide, '天明');
});

test('very short lines and late final syllables get a readable hold before their shared exit', () => {
  const quick = readCanvas(.09, { duration: .16, wordCues: null }, 'line');
  assert.deepEqual(quick.enters, [1, 1, 1]);
  assert.deepEqual(quick.leaves, [0, 0, 0]);
  const cues = [{ start: 0, end: 1 }, { start: 1, end: 1.9 }, { start: 1.9, end: 2 }];
  const hold = readCanvas(1.955, { wordCues: cues, duration: 2 });
  assert.deepEqual(hold.enters, [1, 1, 1]);
  assert.deepEqual(hold.leaves, [0, 0, 0]);
  const { leaves } = readCanvas(1.99, { wordCues: cues, duration: 2 });
  assert.ok(leaves[0] > 0 && leaves.every(amount => amount === leaves[0]));
});

function makeVerses() {
  const window = timeline();
  const motions = [];
  function createElement() {
    return {
      children: [], dataset: {}, classList: { toggle() {}, add() {}, remove() {} },
      style: { setProperty() {}, removeProperty() {} }, scrollHeight: 32,
      replaceChildren() { this.children = []; },
      insertBefore(child) { this.children.push(child); },
      append(child) {
        this.children.push(child);
        child.remove = () => this.children.splice(this.children.indexOf(child), 1);
      },
      getContext: () => ({ setTransform() {}, clearRect() {}, save() {}, restore() {} }),
      addEventListener() {}, querySelector() {}, setAttribute() {},
      animate(_frames, { duration }) {
        const motion = {
          duration, playState: 'running', currentTime: 0,
          pause() { this.playState = 'paused'; },
          play() { this.playState = 'running'; },
          cancel() { this.playState = 'idle'; },
        };
        motions.push(motion);
        return motion;
      },
    };
  }
  window.focusCatalog = { classifyBilingualScript: () => 'cjk' };
  load('multiline.js', window, { createElement });
  const stack = createElement();
  const verses = window.createFocusVerses(stack, () => {});
  return { window, motions, verses };
}

test('multiline reuses the singing row surface, preserving captions and resting native text', () => {
  const { window, verses } = makeVerses();
  const lines = window.focusMediaTimeline.prepareLyrics([vocal, { start: 3, end: 6, text: '下一句' }]);
  lines[0].translation = 'Dawn';
  const stage = { id: 'gold' };
  const render = (index, w = 960) =>
    verses.render(lines, { index, age: .5 }, index * 3 + .5, w, 540, true, true, true, stage, { scale: 1 }, false, 1);
  const frame = { w: 960, h: 540, text: vocal.text };
  let measures = 0;
  const draws = [];
  window.focusStageType = {
    clear() {},
    measureVerse(row) {
      measures++;
      return { glyphs: [1, 2, 3], size: 30, width: 260, height: 68 };
    },
  };
  window.focusKineticStage = { draw(ctx, view, theme, mode, brush, stickers) {
    draws.push([view.verse.size, theme.id, mode, brush, stickers]);
    return {};
  } };
  render(0);
  const paint = (brush = 'auto') => verses.paintInk(frame, stage, 'letters', brush, 2);
  const first = verses.rowAt(0);
  paint();
  paint('stardust');
  assert.equal(measures, 1);
  const [text, caption, surface] = first.children;
  assert.equal(caption.textContent, 'Dawn');
  assert.equal(surface.className, 'verse-ink');
  assert.equal(surface.width, 760);
  assert.deepEqual(draws, [[30, 'gold', 'letters', 'auto', 'off'], [30, 'gold', 'letters', 'stardust', 'off']]);
  assert.equal(verses.rowAt(1).children.length, 1);
  // A resize and cue change transfer only the canvas, never the source words.
  frame.w = 880;
  frame.text = lines[1].text;
  render(1, frame.w);
  paint();
  assert.deepEqual(first.children, [text, caption]);
  assert.equal(verses.rowAt(1).children.at(-1), surface);
  verses.paintInk({ ...frame, reduced: true }, stage, 'letters', 'auto', 2);
  assert.equal(verses.hasInk, false);
  assert.equal(verses.rowAt(1).children.length, 1);
  window.focusStageType.measureVerse = () => { measures++; return null; };
  paint();
  paint();
  assert.equal(measures, 3, 'overflow keeps native text without repeated DOM work');
  assert.equal(verses.hasInk, false);
  verses.clear();
});

test('multiline only fills timed sustains and stops the fill on pause, seek or teardown', () => {
  const { window, motions, verses } = makeVerses();
  const lines = window.focusMediaTimeline.prepareLyrics([vocal]);
  const stage = {};
  const render = (age, rate = 1, reduced = false) => {
    verses.render(lines, { index: 0, age }, age, 960, 540, false, true, true, stage, { scale: 1 }, reduced, rate);
  };
  render(.15);
  assert.equal(motions.length, 0, 'a breath after a short syllable is not a held note');
  render(1.5);
  assert.equal(motions[0].duration, 2000);
  assert.equal(motions[0].currentTime, 500);
  verses.setPlaying(false);
  render(1.75);
  assert.equal(motions[0].playState, 'paused');
  assert.equal(motions[0].currentTime, 750);
  verses.setPlaying(true);
  render(2, 1.5);
  assert.equal(motions[0].playState, 'running');
  assert.equal(motions[0].playbackRate, 1.5);
  render(.1);
  assert.equal(motions[0].playState, 'idle');
  render(1.5, 1, true);
  assert.equal(motions.length, 1);
  render(1.5);
  verses.clear();
  assert.equal(motions[1].playState, 'idle');
});

test('character timestamps respect Japanese phrases and toggling translations invalidates sticker placement', () => {
  const window = timeline();
  const ctx = {
    save() {}, restore() {}, setTransform() {}, clearRect() {}, scale() {}, fillText() {},
    measureText(text) {
      const size = Number(this.font.match(/([0-9.]+)px/)[1]);
      return {
        width: [...text].length * size, actualBoundingBoxAscent: size * .8, actualBoundingBoxDescent: size * .2,
        actualBoundingBoxLeft: size * .5, actualBoundingBoxRight: size * .5,
      };
    },
  };
  load('gray-lyrics.js', window, { createElement: () => ({ getContext: () => ctx }) });
  load('emoji-stickers.js', window);
  const text = '月明かりが波の向こうで静かに揺れている';
  const frame = { w: 1080, h: 600, text, parts: [...text] };
  const layout = hasTranslation => window.focusStageType.layout(ctx, { ...frame, hasTranslation },
    { id: 'cosmic' }, 'silk', true);
  const single = layout(false);
  assert.equal(single.glyphs.filter(g => g.row === 0).map(g => g.char).join(''), '月明かりが波の向こうで');
  const bottom = Math.max(...single.glyphs.map(g => g.inkBounds.bottom));
  function place(plan) {
    const last = plan.glyphs.at(-1);
    const motif = { focusIndex: last.index, anchorDir: 1, row: last.row, spanCx: last.cx, priority: 1, start: last.index };
    window.focusEmojiStickers.place(plan, [motif]);
    return motif.sticker.rect.bottom;
  }
  assert.ok(place(single) > bottom);
  const bilingual = layout(true);
  assert.notEqual(single, bilingual);
  assert.ok(place(bilingual) <= bottom);
});

test('fluted glass keeps each letter intact and never samples the ribs into the text', () => {
  let reads = 0, plate, shaded;
  const face = { width: 36, getContext: () => ({
    getImageData() {
      reads++;
      const data = new Uint8ClampedArray(36*36*4);
      for (let y = 7; y < 29; y++) data.fill(255, (36*y+8)*4, (36*y+28)*4);
      return { data };
    }
  }) };
  const glyph = { index: 0, char: '潮', mask: face, row: 0, box: 36, left: 32, top: 32,
    cx: 50, cy: 50, nx: .5, ny: .5, inkBounds: { left: 38, right: 62, top: 38, bottom: 62 } };
  const plan = { glyphs: [glyph], colorGlyphs: [], size: 24, centerX: 50, centerY: 50, halfWidthNorm: .2 };
  const window = {
    focusStageType: { layout: () => plan },
    focusInkLayers: { stamp() {} },
    focusGradFlow: { getState: () => ({ colors: [[.1,.25,1]] }), project() { assert.fail('background projection'); } },
  };
  let letters = 0;
  const ctx = {
    save() {}, restore() {}, clearRect() {}, setTransform() {}, getTransform() { return { a: 1 }; },
    drawImage(image, ...rect) {
      if (image !== plate) return;
      letters++;
      assert.equal(rect.length, 4, 'paint the whole glyph without sampling slices');
      assert.equal(rect[2], glyph.box);
    },
    fillRect() {},
    createLinearGradient(x0, y0, x1, y1) {
      assert.equal(x0, x1, 'same tone across every horizontal stroke');
      assert.ok(y1 - y0 >= plan.size);
      return { addColorStop() {} };
    },
  };
  const document = { body: { dataset: {} }, createElement: () => {
    const canvas = { getContext: () => ({ ...ctx, putImageData(image) { plate = canvas; shaded = image.data; } }) };
    return canvas;
  } };
  load('stage-catalog.js', window, document);
  load('kinetic-stage.js', window, document);
  for (const age of [.09, 1.2, 3.94]) {
    window.focusKineticStage.draw(ctx, { text: '潮', age, duration: 4, t: age, w: 100, h: 100, isLive: true },
      window.focusCatalog.STAGE_MAP.reeded, 'letters', 'auto', 'off');
  }
  assert.equal(letters, 3);
  assert.equal(reads, 1, 'bake only once for the layout');
  const sample = (x, y, ch = 0) => shaded[(36*y+x)*4+ch];
  assert.equal(sample(18, 7), 255, 'thin white upper lip');
  assert.ok(sample(18, 28) < sample(18, 27), 'soft lower bevel');
  for (let y = 0; y < 36; y++) for (let x = 0; x < 36; x++) {
    const inside = x >= 8 && x < 28 && y >= 7 && y < 29;
    assert.equal(sample(x, y, 3), inside ? 255 : 0, 'unchanged silhouette');
    if (x > 8 && x < 27 && y > 7 && y < 28) assert.ok(sample(x, y) >= 218, 'bright face');
  }
});

function smokeFixture() {
  const lines = [
    { text: '风', start: 0, end: 4, duration: 4 },
    { text: '月', start: 4, end: 8, duration: 4 }
  ];
  const image = (w, h) => ({ data: new Uint8ClampedArray(w*h*4), width: w, height: h });
  const material = {
    save() {}, restore() {}, drawImage() {}, putImageData() {}, setTransform() {}, transform() {},
    clearRect() {}, fillRect() {}, getTransform: () => ({ a: 1 }), createImageData: image,
    createLinearGradient: () => ({ addColorStop() {} }),
    getImageData(x, y, w, h) {
      const px = image(w, h);
      px.data.fill(255);
      return px;
    },
  };
  const document = { body: { dataset: {} }, createElement: () => ({ getContext: () => material }) };
  const glyph = { index: 0, char: '风', mask: {width: 32, getContext: () => material},
    row: 0, box: 32, left: 34, top: 34, cx: 50, cy: 50, nx: .5, ny: .5,
    inkBounds: { left: 42, right: 58, top: 42, bottom: 58 } };
  const plan = { glyphs: [glyph], colorGlyphs: [], size: 20, centerX: 50, centerY: 50, halfWidthNorm: .2 };
  const window = { focusStageType: { layout: () => plan },
    focusInkLayers: { bake: () => [], stamp() {} } };
  load('stage-catalog.js', window, document);
  load('kinetic-stage.js', window, document);
  const fx = window.focusKineticStage;
  function frame(position, track = 1) {
    const index = position < 4 ? 0 : 1;
    return { ...lines[index], index, age: position - lines[index].start, t: position, w: 100, h: 100,
      isLive: true, smoke: { lines, track, position, multi: false } };
  }
  const release = () => fx.draw(material, frame(3.86), window.focusCatalog.STAGE_MAP.icecloud, 'letters', 'auto', 'off');
  const dest = { save() {}, restore() {}, translate(x, y) { this.y = y; }, transform() {}, drawImage() {} };
  return { lines, document, window, fx, frame, release, dest, material, plan };
}

test('billow carries real outgoing strokes past the cue, under the next line and on the playback clock', () => {
  const { lines, document, window, fx, frame, release, dest, material } = smokeFixture();
  assert.equal(fx.drawSmokeExit(dest, frame(4.1)), false, 'no invented smoke on a seek');
  release();
  assert.equal(fx.drawSmokeExit(dest, frame(3.9)), true);
  const start = dest.y;
  assert.equal(fx.drawSmokeExit(dest, frame(4.22)), true);
  assert.equal(dest.globalCompositeOperation, 'destination-over');
  assert.ok(dest.y < start);
  const hold = [dest.y, dest.globalAlpha];
  assert.equal(fx.drawSmokeExit(dest, { ...frame(4.22), paused: true, t: 50 }), true);
  assert.deepEqual([dest.y, dest.globalAlpha], hold);
  for (const now of [4.55, 4.85, 5.15]) assert.equal(fx.drawSmokeExit(dest, frame(now)), true);
  assert.ok(dest.globalAlpha < .05);
  assert.equal(fx.drawSmokeExit(dest, frame(5.25)), false);
  // The host can keep a line alive past the following vocal cue.
  // At the handover its opaque plate must already be yielding to the mist.
  let fading;
  lines[0].end = lines[0].duration = 4.7;
  window.focusSemanticFX = { computeGlyphMods(_plan, timing) {
    fading = timing.leaves[0]; return { mods: null, motifs: [] };
  } };
  fx.draw(material, frame(3.96), window.focusCatalog.STAGE_MAP.icecloud, 'letters', 'auto');
  assert.ok(fading > .7);
  assert.equal(fx.drawSmokeExit(dest, frame(4.1)), true);
  fx.clear();
  lines[0].end = lines[0].duration = 4;
  for (const other of [frame(4.1, 2), frame(1.2), frame(4.75), { ...frame(4.1), smoke: null },
    { ...frame(4), paused: true }, { ...frame(4.1), w: 160 }]) {
    release();
    assert.equal(fx.drawSmokeExit(dest, other), false, 'discard on track, seek, mode or size changes');
  }
  document.body.dataset.perfTier = 'minimal';
  release();
  assert.equal(fx.drawSmokeExit(dest, frame(3.94)), false);
});

test('billow gathers along the current while keeping sung, paused and short cues readable', () => {
  const { window, fx, frame, material, plan, document } = smokeFixture();
  let timing;
  const clouds = [];
  material.translate = (x, y) => clouds.push({ x, y, alpha: material.globalAlpha });
  window.focusSemanticFX = { computeGlyphMods(_plan, value) {
    timing = value;
    return { mods: null, motifs: [] };
  } };
  const draw = (position, overrides = {}, mode = 'line') => {
    clouds.length = 0;
    fx.draw(material, { ...frame(position), ...overrides }, window.focusCatalog.STAGE_MAP.icecloud, mode, 'auto');
    return timing;
  };
  assert.ok(draw(3.57).leaves[0] > 0, 'a long phrase starts shedding before the old 180 ms cutoff');
  assert.equal(draw(4).enters[0], 0);
  assert.equal(clouds.length, 0);
  assert.ok(draw(4.18).enters[0] < .35);
  const haze = clouds.at(-1);
  assert.ok(haze && haze.alpha > 0 && haze.alpha < 1);
  assert.ok(draw(4.44).enters[0] < .8);
  assert.ok(clouds.at(-1).y > haze.y, 'the cloud comes down to meet the baseline');
  const paused = clouds.at(-1);
  draw(4.44, { paused: true, t: 95 });
  assert.deepEqual(clouds.at(-1), paused);
  assert.equal(draw(4.91).enters[0], 1);
  assert.equal(clouds.length, 0);
  const sung = { wordCues: [{ start: .3, end: .8 }] };
  assert.equal(draw(4.29, sung, 'letters').enters[0], 0);
  assert.equal(clouds.length, 0, 'no future strokes');
  assert.ok(draw(4.56, sung, 'letters').enters[0] < 1);
  assert.equal(draw(4.8, sung, 'letters').enters[0], 1);
  const late = draw(3.95, { wordCues: [{ start: 3.9, end: 4 }] }, 'letters');
  assert.equal(late.enters[0], 1);
  assert.equal(late.leaves[0], 0);
  for (const opt of [{ paused: true }, { reduced: true }]) {
    assert.equal(draw(4, opt).enters[0], 1);
    assert.equal(clouds.length, 0);
  }
  document.body.dataset.perfTier = 'efficiency';
  draw(4.18);
  assert.equal(clouds.length, 0);
  fx.release(plan);
});

test('gold grains follow word cues, reuse each mask and disperse without repainting the old line', () => {
  const window = timeline();
  const [line] = window.focusMediaTimeline.prepareLyrics([vocal]);
  let reads = 0;
  const material = {
    createImageData: (w, h) => ({ data: new Uint8ClampedArray(w * h * 4) }),
    getImageData(x, y, w, h) {
      reads++;
      const image = this.createImageData(w, h);
      image.data.fill(255);
      return image;
    },
    putImageData() {}, drawImage() {}, fillRect() {}, save() {}, restore() {},
    createLinearGradient() { return { addColorStop() {} }; },
  };
  const document = { body: { dataset: {} }, createElement: () => ({ width: 32, getContext: () => material }) };
  const glyphs = [...line.text].map((char, index) => ({
    char, index, row: 0, cx: 20 + 20 * index, cy: 50, nx: .2, ny: .5, left: 4 + 20 * index,
    top: 30, originY: 24, box: 32, mask: document.createElement('canvas'),
    inkBounds: { left: 10 + 20 * index, right: 30 + 20 * index, top: 36, bottom: 56 },
  }));
  const plan = { glyphs, colorGlyphs: [], font: '900 20px sans-serif', size: 20, centerX: 50, centerY: 50, halfWidthNorm: .3 };
  window.focusStageType = { layout: () => plan };
  window.focusInkLayers = { stamp() {} };
  load('gold.js', window, document);
  load('kinetic-stage.js', window, document);
  function draw(age, options = {}) {
    const paint = { guide: '', layers: 0, grains: [] };
    const ctx = {
      save() {}, restore() {}, drawImage() { paint.layers++; },
      fillRect(x, y) { paint.grains.push([x, y]); }, fillText(char) { paint.guide += char; },
      createLinearGradient() { return { addColorStop() {} }; },
    };
    window.focusKineticStage.draw(ctx, { ...line, w: 100, h: 100, t: age, age, isLive: true, ...options },
      { id: 'gold', inkStyle: 'stardust' }, 'letters', 'auto', 'off');
    return paint;
  }
  const held = draw(.5);
  assert.equal(held.layers, 2); // Light and grain share one mask.
  assert.equal(held.guide, '');
  assert.ok(held.grains.length > 0);
  assert.equal(reads, 1);
  assert.deepEqual(draw(.5, { paused: true }), held);
  assert.deepEqual(draw(0, { reduced: true }), { guide: '', layers: 6, grains: [] });
  assert.equal(draw(0, { paused: true }).layers, 6);
  assert.ok(draw(2.92).grains.length > held.grains.length * 3);
  assert.deepEqual(draw(3), { guide: '', layers: 0, grains: [] });
  assert.deepEqual(draw(.5), held);
  assert.equal(reads, 3);
  window.focusGold.deactivate();
  assert.deepEqual(draw(.5), held);
  assert.equal(reads, 4);
});

test('BUG-810 BUG-816 preserve shaped and oversized lyrics without allocating per-character cues', () => {
  const { prepareLyrics, adjacentLines } = timeline().focusMediaTimeline;
  const words = [{ start: 1, end: 2, text: 'مرحبا' }];
  const lines = prepareLyrics([
    { start: 0, end: 1, text: '前句' }, { start: 1, end: 3, text: 'مرحبا', words },
    { start: 1, end: 3, text: 'אור' }, { start: 3, end: 6, text: '风'.repeat(1500) },
  ]);
  assert.equal(adjacentLines(lines, 1.5).previous, lines[0]);
  assert.equal(adjacentLines(lines, 1.5).next, lines[3]);
  for (const line of lines.slice(1)) {
    assert.equal(line.native, true);
    assert.equal(line.wordCues, undefined);
    assert.deepEqual(line.parts, [line.text]);
  }
});
