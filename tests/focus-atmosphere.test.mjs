import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';

const sky = { start:'#D7EFFF', mid:'#BDE5FF', end:'#ADDDFF', accent:'#6FBFFF', ink:'#054674', light:true };
const red = { start:'#8B0928', mid:'#9E0A2D', end:'#6B071F', accent:'#B6203A', ink:'#FFF1E4', light:false };
const rose = { start:'#FFE0E6', mid:'#FFC7D3', end:'#FFD0DA', accent:'#EFA1B3', ink:'#791F3E', light:true };

// Exercise each real canvas renderer with WebGL and media playback unavailable.
// Record gradients and blend operations separately from expensive texture writes.
function openStage() {
  const noop = () => {};
  const stops = [], blends = [], textures = [];
  const gradient = () => ({ addColorStop(position, color) { stops.push(color); } });
  const pixels = (w, h) => ({ data: new Uint8ClampedArray(w * h * 4) });
  function context() {
    const stack = [];
    return {
      globalAlpha: 1,
      save() { stack.push(this.globalAlpha); }, restore() { this.globalAlpha = stack.pop(); },
      scale: noop, translate: noop, fill: noop, fillRect: noop, clearRect: noop, drawImage: noop,
      arc: noop, beginPath: noop, moveTo: noop, lineTo: noop, stroke: noop,
      createRadialGradient: gradient, createLinearGradient: gradient, createImageData: pixels,
      getImageData: (x, y, w, h) => pixels(w, h), putImageData: image => textures.push(image.data.length),
      set globalCompositeOperation(mode) { blends.push(mode); },
    };
  }
  function element(tag) {
    const ctx = context();
    return {
      style: {}, classList: { toggle: noop }, setAttribute: noop, addEventListener: noop, append: noop, remove: noop,
      getContext: type => type === '2d' ? ctx : null,
      naturalWidth: tag === 'img' ? 96 : 0, naturalHeight: tag === 'img' ? 54 : 0,
    };
  }
  let time = 1;
  const window = { addEventListener: noop };
  const document = { body: element('body'), getElementById: noop, querySelector: noop,
    createElement: element, addEventListener: noop };
  const env = { document, window, performance: { now: () => time }, Image: class {},
    HTMLMediaElement: { HAVE_CURRENT_DATA: 2 },
    Path2D: class { moveTo() {} lineTo() {} closePath() {} } };
  for (const name of ['stage-catalog', 'album-background', 'atmosphere/preset', 'mist', 'gold', 'photon',
    'cover-fields', 'sea-background']) {
    const url = new URL('../src/AFMediaBar/Assets/Focus/' + name + '.js', import.meta.url);
    runInNewContext(readFileSync(url, 'utf8'), env, { filename: name });
  }
  const ctx = context(), album = window.focusAlbum;
  function draw(id, options) {
    stops.length = blends.length = 0;
    const frame = { w: 96, h: 54, reduced: true, paused: true, text: '', t: 0, ...options };
    if (id === 'dusk' || id === 'tide') {
      frame.coverLight = album.material(true);
      window.focusCoverFields.drawBackground(ctx, frame, id);
    } else if (id === 'mist') window.focusMist.drawBackground(ctx, frame);
    else if (id === 'gold') {
      const paint = window.focusGold.drawBackground(ctx, frame);
      return { colors: Object.values(paint), modes: [...blends] };
    } else if (id === 'photon') window.focusPhoton.draw(ctx, frame);
    else if (id === 'sea') {
      window.focusSea.drawBackground(ctx, frame);
      assert.ok(window.focusSea.drawSnapshot(ctx, frame.w, frame.h));
    }
    return { colors: [...stops], modes: [...blends] };
  }
  const dust = () => window.focusGold.drawBackground(ctx, { w: 96, h: 54, t: time / 1000, text: '' });
  function flight(t, age, options) {
    const rays = [];
    let head, side;
    ctx.moveTo = (x, y) => { head = Math.hypot(x, y); side = Math.abs(x) / 320; };
    ctx.lineTo = (x, y) => rays.push([head, Math.hypot(x, y), side, ctx.globalAlpha]);
    window.focusGold.drawBackground(ctx, { w: 320, h: 180, t, age, duration: 4, text: '星尘', ...options });
    return rays;
  }
  return { album, stages: window.focusCatalog.STAGE_MAP, advance: ms => time += ms, draw, textures, dust, flight,
    fields: window.focusCoverFields };
}

test('curated scenes follow the player through their own surfaces and respect reduced motion', () => {
  const { draw, fields, textures } = openStage();
  const music = { kick: .84, spark: .81, energy: .75, drive: .92 };
  for (const id of ['photon', 'sea', 'dusk', 'tide', 'mist']) {
    draw(id); // Build any cached textures before comparing per-frame paint.
    const still = draw(id);
    assert.deepEqual(draw(id, { music }), still, id + ' static');
    const hot = draw(id, { reduced: false, music });
    assert.notDeepEqual(hot, still, id + ' live');
    const count = textures.length;
    assert.deepEqual(draw(id, { reduced: false, music }), hot, id + ' held');
    assert.equal(textures.length, count, id + ' reuses surfaces');
    assert.deepEqual(draw(id), still, id + ' no motion after release');
  }
  assert.ok(fields.waterline(.4, 0, music) < fields.waterline(.4, 0));
  assert.ok(fields.filmEdge(.5, 0, music) > fields.filmEdge(.5, 0));
});

test('Stardust flies out through sustained lyrics, stretches across the cut and stops on pause', () => {
  const { flight } = openStage();
  const cruise = flight(0, 2);
  assert.ok(cruise.length > 200);
  assert.notDeepEqual(flight(.05, 2.05), cruise);
  const median = rays => rays.map(([head, tail]) => head - tail).sort((a, b) => a - b)[rays.length >> 1];
  let cut;
  for (let i = 0; i <= 12; i++) cut = flight(.1 + i / 30, 3.6 + i / 30);
  assert.ok(cut.every(([head, tail]) => Number.isFinite(head) && head > tail && tail > 0));
  assert.ok(median(cut) > 2 * median(cruise));
  assert.deepEqual(flight(.5, 4, { paused: true }), cut);
  assert.deepEqual(flight(.6, 4, { paused: true }), cut);
  assert.deepEqual(flight(.7, 0, { reduced: true }), []);
});

test('gentle Stardust cruises through line breaks even when the lyric particles change hands', () => {
  const a = openStage(), b = openStage();
  const calm = { followBeat: false };
  const start = a.flight(0, 2, calm);
  b.flight(0, 2, calm);
  const cut = a.flight(.08, 4, calm);
  assert.notDeepEqual(start, cut);
  assert.deepEqual(cut, b.flight(.08, 2, calm));
  assert.deepEqual(a.flight(.16, 0, { ...calm, relay: { progress: .5, index: 1 } }), b.flight(.16, 2, calm));
});

test('bass and sustained sections extend the same star trails independently of a lyric change', () => {
  const { flight } = openStage();
  const length = music => {
    const rays = flight(0, 2, { music });
    assert.ok(rays.every(([head, tail]) => head > tail && tail > 0));
    return rays.map(([head, tail]) => head - tail).sort((a, b) => a - b)[rays.length >> 1];
  };
  const rest = length({}), beat = length({ kick: .85 }), chorus = length({ kick: .85, drive: .95 });
  assert.ok(beat > rest * 2 && chorus > beat * 1.6);
  assert.deepEqual(flight(0, 2, { reduced: true, music: { kick: 1, drive: 1 } }), []);
});

test('Stardust concentrates the flight near the words and tapers long exposures at the sides', () => {
  const { flight } = openStage();
  for (const music of [{}, { kick: .93, drive: .97, spark: .9 }]) {
    const rays = flight(0, 2, { music });
    const centre = rays.filter(([, , x]) => x < .21);
    const sides = rays.filter(([, , x]) => x > .38);
    const exposure = group => group.reduce((sum, [a, b, , alpha]) => sum + (a - b) * alpha, 0);
    assert.ok(centre.length > 125 && rays.length < 840);
    assert.ok(exposure(sides) < exposure(centre) * .09);
    assert.ok(sides.every(([, , , alpha]) => alpha < .17));
  }
});

test('Stardust tints both particle planes and the ink together, including interrupted fades', () => {
  const { album, stages, advance, dust, textures } = openStage();
  const original = dust();
  const n = textures.length;
  album.setPalette(sky, '', stages.gold, true);
  const blue = dust();
  assert.equal(blue, dust());
  album.setPalette(red, '', stages.gold, false);
  assert.deepEqual(dust(), blue);
  advance(700);
  const halfway = dust();
  album.setPalette(rose, '', stages.gold, false);
  assert.deepEqual(dust(), halfway);
  advance(1500);
  const pink = dust();
  for (const role of ['distance', 'dust', 'edge', 'body', 'crest', 'glint']) {
    assert.notEqual(blue[role], pink[role], role);
    assert.notEqual(blue[role], halfway[role], role);
    assert.ok(blue[role].slice(1, 3) < blue[role].slice(5), role);
    assert.ok(pink[role].slice(1, 3) > pink[role].slice(5), role);
  }
  album.setPalette(null, '', stages.gold, false);
  advance(1500);
  assert.deepEqual(dust(), original);
  assert.equal(textures.length, n);
});

test('a complete card palette is read-only and clears with missing or disabled projection', () => {
  const { album, stages } = openStage();
  const source = { ...sky };
  assert.equal(album.getPalette(), null);
  album.setPalette(source, '', stages.mist, true);
  const value = album.getPalette();
  source.mid = red.mid;
  assert.deepEqual({ ...value }, sky);
  assert.ok(Object.isFrozen(value));
  assert.equal(album.setPalette(sky, '', stages.mist, true), false);
  assert.equal(album.getPalette(), value);
  for (const missing of [undefined, { ...red, ink: undefined }, { ...sky, mid: 'bad' }, null]) {
    album.setPalette(missing, '', stages.mist, true);
    assert.equal(album.getPalette(), null);
  }
});

test('photo hold and a rapid reversal continue from the displayed light, then stop repainting', () => {
  const { album, stages, advance } = openStage();
  const sample = () => album.material(false).tone('#303030', 3, .17);
  album.setPalette(rose, '', stages.gold, true);
  const pastel = sample();
  album.setPalette(red, '', stages.gold, false);
  assert.equal(sample(), pastel);
  advance(700);
  const half = sample();
  assert.notEqual(half, pastel);
  advance(4500);
  album.resumeAfterPhoto(4500);
  assert.equal(sample(), half);
  album.setPalette(sky, '', stages.gold, false);
  assert.equal(sample(), half);
  advance(1400);
  const settled = album.material(false);
  assert.equal(album.isTransitioning(), false);
  assert.notEqual(sample(), half);
  assert.equal(album.material(false), settled);
  album.setPalette(null, '', stages.gold, false);
  assert.equal(album.getPalette(), null);
  advance(700);
  assert.equal(album.material(false).amount, .5);
  advance(700);
  assert.equal(album.material(false), null);
});

test('a reduced-motion frame commits the destination before motion is re-enabled', () => {
  const { album, stages, advance } = openStage();
  album.setPalette(rose, '', stages.mist, true);
  album.setPalette(sky, '', stages.mist, false);
  advance(300);
  const target = album.material(true);
  assert.equal(album.isTransitioning(), false);
  assert.equal(album.material(false), target);
  album.setPalette(null, '', stages.sea, false);
  advance(200);
  assert.equal(album.lightFor('sea', true), null);
  assert.equal(album.lightFor('sea', false), null);
});

test('a warm sleeve tints one reflection without turning the sea pink or purple', () => {
  const { album, stages, draw } = openStage();
  function reflection(palette) {
    album.setPalette(palette, '', stages.sea, true);
    const { colors } = draw('sea');
    const stops = colors.map(color => color.match(/^rgba\((\d+),(\d+),(\d+),([.\d]+)\)$/))
      .filter(stop => stop && Number(stop[4]) > 0);
    assert.equal(stops.length, 1);
    return stops[0].slice(1, 4).map(Number);
  }
  const blue = reflection(sky);
  for (const palette of [rose, red]) {
    const [r, g, b] = reflection(palette);
    assert.ok(r < g && g < b, 'even the strongest part of the reflection keeps a blue cast');
    assert.ok(r > blue[0], 'the warm sleeve still changes the water');
  }
});

test('six materials keep their native masks and restore the original paint when disabled', () => {
  const { album, stages, draw, textures } = openStage();
  for (const id of ['mist', 'gold', 'photon', 'dusk', 'tide', 'sea']) {
    draw(id);
    const original = draw(id);
    const count = textures.length;
    album.setPalette(sky, '', stages[id], true);
    const blue = draw(id);
    assert.notDeepEqual(blue.colors, original.colors, id);
    if (id === 'sea') {
      assert.match(album.lightFor('sea', true).style.cssText, /mix-blend-mode:color/);
      assert.ok(blue.modes.includes('color'), 'snapshot must match the native video plane');
    }
    if (id === 'photon') assert.ok(blue.modes.includes('screen'));
    if (id === 'gold' || id === 'tide') assert.ok(blue.modes.includes('source-atop'));
    assert.ok(!draw(id).modes.includes('copy'), id + ' repainted a cached reflection');
    album.setPalette(red, '', stages[id], true);
    assert.notDeepEqual(draw(id).colors, blue.colors, id);
    album.setPalette(null, '', stages[id], true);
    if (id === 'gold') {
      const reset = draw(id);
      assert.deepEqual(reset.colors, original.colors);
      assert.deepEqual(reset.modes, ['source-in', 'source-in'], 'retint both layers without rebuilding the grains');
    }
    assert.deepEqual(draw(id), original, id);
    assert.equal(textures.length, count, id + ' rebuilt a texture during a color change');
  }
});
