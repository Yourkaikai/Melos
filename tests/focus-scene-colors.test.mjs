import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';

function setup() {
  let now = 50;
  const window = {};
  const document = {
    addEventListener() {},
    createElement: () => ({ setAttribute() {}, addEventListener() {}, getContext: () => null }),
  };
  const vm = { window, document, performance: { now: () => now } };
  for (const name of ['stage-catalog.js', 'scene-colors.js', 'gradflow-engine.js', 'album-background.js']) {
    const url = new URL('../src/AFMediaBar/Assets/Focus/' + name, import.meta.url);
    runInNewContext(readFileSync(url, 'utf8'), vm, { filename: name });
  }
  const { STAGES, STAGE_MAP, GRADFLOW_PRESETS } = window.focusCatalog;
  const materials = STAGES.filter(s => s.engine === 'gradflow' && s.shaderType !== 'silk');
  return { stages: STAGE_MAP, materials, presets: GRADFLOW_PRESETS, flow: window.focusGradFlow,
    album: window.focusAlbum, paint: window.focusSceneColors, advance: ms => now += ms };
}

const rose = { start: '#FFE0E6', mid: '#FFC7D3', end: '#FFD0DA', accent: '#EFA1B3', ink: '#791F3E', light: true };
const red = { start: '#8B0928', mid: '#9E0A2D', end: '#6B071F', accent: '#B6203A', ink: '#FFF1E4', light: false };
const blue = { start: '#0E2757', mid: '#102D64', end: '#0B1E43', accent: '#2258BE', ink: '#ECF4FF', light: false };
const grey = { start: '#161616', mid: '#252525', end: '#111111', accent: '#515151', ink: '#EFEFEF', light: false };
const level = ([r, g, b]) => .213 * r + .715 * g + .072 * b;
const chroma = c => Math.max(...c) - Math.min(...c);

test('all 19 non-silk materials take live sleeve colours and restore the exact preset when disabled', () => {
  const { materials, flow, album, presets, paint } = setup();
  assert.equal(materials.length, 19);
  for (const [id, preset] of Object.entries(presets)) {
    if (preset.type === 'silk') assert.equal(paint(id, rose), null);
  }
  for (const stage of materials) {
    const { id } = stage;
    const preset = presets[id];
    const original = [preset.color1, preset.color2, preset.color3].map(({ r, g, b }) => [r / 255, g / 255, b / 255]);
    assert.equal(paint(id, null), null);
    flow.setStage(stage, true);
    const samples = new Set();
    for (const palette of [rose, blue, red, grey]) {
      album.setPalette(palette, '', stage, true);
      const { colors, pocketTint } = paint(id, palette);
      assert.deepEqual(flow.getState().colors, colors, id);
      assert.equal(flow.getState().type, flow.TYPE_NUMBER[preset.type], id);
      const paper = stage.polarity === 'light';
      assert.equal(flow.paperWeight(), Number(paper), id);
      assert.ok(paper ? level(pocketTint) > .9 : pocketTint[0] < .18, id);
      for (const c of [...colors, pocketTint]) {
        assert.ok(c.length === 3 && c.every(v => v >= 0 && v <= 1), id);
      }
      samples.add(JSON.stringify(colors));
    }
    assert.equal(samples.size, 4, id);
    album.setPalette(null, '', stage, true);
    assert.deepEqual(Array.from(flow.getState().colors, c => Array.from(c)), original, id);
  }
});

test('paper and ink, light sources, water, contour lines and smoke have independent colour roles', () => {
  const { paint } = setup();
  for (const sleeve of [rose, blue, red]) {
    const colors = id => paint(id, sleeve).colors;
    const [black, paper, spot] = colors('newsprint');
    assert.ok(level(black) < .15 && level(paper) > .9 && chroma(spot) > chroma(black) + .15);
    assert.ok(colors('dream').every(c => level(c) > .7));
    assert.ok(colors('mono').every(c => chroma(c) < .10));
    assert.ok(chroma(colors('mystic')[2]) > chroma(colors('mono')[2]) + .08);
    const [sea, depth, crest] = colors('lagoon');
    const [resin, shade, glow] = colors('amber');
    assert.ok(level(depth) > level(shade) && level(sea) > level(resin) && level(crest) > level(glow));
    for (const id of ['magma', 'cathedral', 'atlas', 'maelstrom', 'twilight', 'andromeda', 'reeded', 'icecloud', 'sahara']) {
      const [body, shadow, peak] = colors(id).map(level);
      assert.ok(shadow < .11 && shadow + .10 < body && body + .12 < peak, id);
    }
    const [trough, wave, foam] = colors('inferno').map(level);
    assert.ok(trough < .1 && wave > .4 && foam > .8);
    for (const id of ['neon', 'borealis']) {
      const [front, sky, back] = colors(id);
      assert.ok(level(sky) < .09 && chroma(front) > .2 && chroma(back) > .2);
      const hue = c => c.map(v => (v - Math.min(...c)) / chroma(c));
      const a = hue(front), b = hue(back);
      assert.ok(a.some((v, i) => Math.abs(v - b[i]) > .55), id);
    }
    assert.ok(colors('spectrum').every(c => chroma(c) > .24));
  }
  for (const id of ['spectrum', 'neon', 'borealis', 'andromeda']) {
    assert.ok(paint(id, grey).colors.every(c => chroma(c) < 1e-6), id);
  }
});

test('light pink reflections stay warm and amber retains honey highlights on red and rose', () => {
  const { paint } = setup();
  const glass = paint('reeded', rose).colors[0];
  const curtain = paint('borealis', rose).colors[2];
  assert.ok(glass[0] > glass[2] && glass[2] > glass[1] && glass[1] > .42, 'milk pink, without a violet shadow');
  assert.ok(curtain[0] > curtain[1] && curtain[1] > curtain[2]);
  const [amber, , glint] = paint('amber', rose).colors;
  const [ruby, , redGlint] = paint('amber', red).colors;
  assert.ok(amber[1] > ruby[1] + .12);
  for (const [r, g, b] of [glint, redGlint]) assert.ok(r > g && g > b + .2);
});

test('warm, cool and monochrome sleeves leave the water, dunes, resin and map distinct', () => {
  const { paint } = setup();
  for (const sleeve of [red, rose, blue, grey]) {
    const warmth = id => paint(id, sleeve).colors.map(([r, , b]) => r - b);
    const [water, depths] = warmth('lagoon');
    assert.ok(water < -.18 && depths < -.1);
    for (const stage of ['amber', 'sahara']) {
      const [body, , sun] = warmth(stage);
      assert.ok(body > .22 && sun > .08, stage);
    }
    const [slate, , copper] = warmth('atlas');
    assert.ok(slate < 0 && copper > 0);
    assert.ok(warmth('inferno')[1] > .26 && warmth('magma')[0] > .3);
  }
  // A blue or red sleeve can still change the colour of light on the same water.
  assert.ok(paint('lagoon', red).colors[2][0] > paint('lagoon', blue).colors[2][0]);
});

test('ribbon materials color the whole band but leave the words over a near-black floor', () => {
  const { paint, stages } = setup();
  const yellow = { ...rose, start: '#FFE9B0', mid: '#FFDB7E', end: '#FFD170', accent: '#FFA939' };
  assert.equal(stages.reeded.inkVariant, 'fluted');
  assert.equal(stages.icecloud.inkVariant, 'billow');
  assert.equal(stages.mystic.inkVariant, 'smoke');
  for (const id of ['reeded', 'icecloud']) {
    for (const palette of [grey, red, blue, rose, yellow]) {
      const { ribbon } = paint(id, palette);
      assert.equal(ribbon.length, 5);
      assert.ok(level(ribbon[0]) < .085 && level(ribbon[4]) > .93);
      assert.ok(ribbon.every((stop, i) => !i || level(stop) > level(ribbon[i - 1])));
    }
    const pink = paint(id, rose).ribbon;
    assert.ok(pink.slice(1,4).every(([r,g,b]) => r > b && b > g));
    const gold = paint(id, yellow).ribbon;
    assert.ok(gold[1][0] > 2 * gold[1][1] && gold[2][1] > .8 && gold[2][2] < .13);
    assert.ok(paint(id, grey).ribbon.every(c => chroma(c) < .001));
  }
});

test('rapid switches and a photo hold keep the displayed mix until playback resumes', () => {
  const { flow, stages, album, paint, advance } = setup();
  const draw = (stage, reduced = false) => {
    flow.render(1024, 576, .016, stage, null, reduced, true);
    return flow.getState().colors;
  };
  const { borealis, newsprint } = stages;
  album.setPalette(rose, '', borealis, true);
  const start = draw(borealis);
  album.setPalette(blue, '', borealis, false);
  advance(700);
  const midway = draw(borealis);
  const end = paint('borealis', blue).colors;
  midway.forEach((c, i) => c.forEach((v, j) => assert.ok(Math.abs(v - (start[i][j] + end[i][j]) * .5) < 1e-6)));
  album.setPalette(red, '', borealis, false);
  assert.deepEqual(draw(borealis), midway);
  advance(540);
  const held = draw(borealis);
  advance(3800);
  flow.resumeAfterPhoto(3800);
  album.resumeAfterPhoto(3800);
  assert.deepEqual(draw(borealis), held);
  flow.setStage(newsprint);
  assert.deepEqual(draw(newsprint), held);
  advance(250);
  assert.deepEqual(draw(newsprint, true), paint('newsprint', red).colors);
  assert.equal(flow.paperWeight(), 1);
  assert.equal(flow.isTransitioning(), false);
});
