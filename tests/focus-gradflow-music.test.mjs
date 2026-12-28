import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';

const peak = { kick: .95, spark: .86, energy: .7, drive: 1 };

function openStage(tier = 'high', fallback = false) {
  let clock = 100;
  const noop = () => {};
  const uniforms = {};
  const gl = new Proxy({
    createProgram: () => ({}), createShader: () => ({}), createBuffer: () => ({}),
    getProgramParameter: () => true, getUniformLocation: (_, name) => name,
    uniform1f(key, v) { uniforms[key] = v; },
    uniform3fv(key, v) { uniforms[key] = [...v]; },
    uniform4fv(key, v) { uniforms[key] = [...v]; },
  }, { get: (obj, key) => obj[key] ?? noop });
  const canvas = {
    getContext: () => fallback ? null : gl,
    setAttribute: noop, addEventListener: noop,
  };
  const document = { body: { dataset: { perfTier: tier } }, createElement: () => canvas };
  const window = { devicePixelRatio: 2 };
  for (const name of ['stage-catalog', 'scene-colors', 'gradflow-engine']) {
    const file = new URL('../src/AFMediaBar/Assets/Focus/' + name + '.js', import.meta.url);
    new Function('window', 'document', 'performance', readFileSync(file, 'utf8'))(
      window, document, { now: () => clock });
  }
  const flow = window.focusGradFlow;
  const stages = window.focusCatalog.STAGES.filter(stage => stage.engine === 'gradflow');
  function draw(stage, music, paused = false, reduced = false, followBeat = true) {
    flow.render(1920, 1080, 1 / 30, stage, null, reduced, paused, 0, music, followBeat);
    return { ...uniforms };
  }
  return { stages, flow, draw, canvas, uniforms, window, advance: ms => clock += ms };
}

test('all GradFlow materials receive smoothed controls and hold their pose when paused', () => {
  const { stages, flow, draw, canvas } = openStage('minimal');
  assert.equal(stages.length, 23);
  const variants = new Set();
  for (const stage of stages) {
    flow.setStage(stage, true);
    const a = draw(stage, peak);
    assert.ok(a.u_music.every(v => v > 0 && v < 1), stage.id);
    assert.ok(a.u_travel > 0);
    assert.equal(canvas.width, 720);
    assert.deepEqual(draw(stage, null, true), a);
    variants.add(stage.shaderType + '/' + a.u_weave.join(','));
    const b = draw(stage, peak, false, true);
    assert.deepEqual(b.u_music, [0, 0, 0, 0]);
    assert.equal(b.u_travel, a.u_travel);
    assert.deepEqual(draw(stage, peak, false, true), b);
  }
  assert.equal(variants.size, stages.length);
});

test('glass and smoke absorb sleeve colour, survive a mid-fade change and return to ice blue', () => {
  for (const id of ['reeded', 'icecloud']) {
    const { stages, flow, draw, advance, window } = openStage();
    const stage = stages.find(scene => scene.id === id);
    let palette = null;
    const color = hex => ({ start: hex, mid: hex, end: hex, accent: hex, light: true });
    window.focusAlbum = { silkFor() {}, getPalette: () => palette, recolor: c => c };
    function light() { return draw(stage, null, true)['u_light[0]']; }
    flow.setStage(stage, true);
    const blue = light();
    assert.equal(blue.length, 15);
    assert.ok(Math.abs(blue[6] - .5216573) < .00001 && blue[8] < -.26);
    palette = color('#FFDB7E');
    flow.setStage(stage);
    advance(700);
    const half = light();
    assert.notDeepEqual(half, blue);
    assert.ok(Math.hypot(half[7], half[8]) > .16, 'keep chroma across complementary hues');
    palette = color('#FFC7D3');
    flow.setStage(stage);
    assert.deepEqual(light(), half, 'second cover starts at the displayed colour');
    advance(1401);
    const pink = light();
    assert.ok(pink[7] > .13 && pink[6] > .7);
    palette = null;
    flow.setStage(stage);
    assert.deepEqual(draw(stage, null, true, true)['u_light[0]'], blue);
    assert.equal(flow.isTransitioning(), false);
  }
});

test('blue ribbons keep wall time, CSS glass width and reading room independent of the render tier', () => {
  for (const tier of ['minimal', 'high']) {
    const { stages, flow, canvas, uniforms } = openStage(tier);
    for (const id of ['reeded', 'icecloud']) {
      const stage = stages.find(s => s.id === id);
      flow.setStage(stage, true);
      // Faster lyrics and a strong refrain must not speed up the nine-second pass.
      const step = (width, paused, reduced, rows) =>
        flow.render(width, 720, 1 / 30, stage, { flow: 1.8 }, reduced, paused, 0, peak, true, rows);
      const before = flow.getState().time;
      step(1440, true, false, 0);
      const start = [...uniforms.u_ribbon];
      assert.deepEqual(start.slice(1), [1440, 0, 0]);
      for (let i = 0; i < 270; i++) step(1440, false, false, 2);
      const [t, width, reading, stacked] = uniforms.u_ribbon;
      assert.ok(Math.abs(t - start[0] - 9) < 1e-6);
      assert.ok(flow.getState().time - before > 9);
      assert.ok(reading > .999 && stacked > .999);
      assert.equal(width, 1440);
      assert.equal(canvas.width, tier === 'minimal' ? 720 : 1360);
      step(390, true, false, 1);
      assert.deepEqual(uniforms.u_ribbon, [t, 390, 1, 0]);
      step(390, false, true, 0);
      assert.deepEqual(uniforms.u_ribbon, [t, 390, 0, 0]);
    }
  }
});

test('a refrain carries a wave forward even after a kick fades, without snapping during silk changes', () => {
  const { stages, flow, draw, advance } = openStage();
  const [blue, violet] = stages;
  flow.setStage(blue, true);
  const rest = draw(blue, null);
  assert.equal(rest.u_travel, 0);
  const kick = draw(blue, { kick: .7 });
  const fading = draw(blue, {});
  assert.ok(fading.u_travel > kick.u_travel && fading.u_music[0] < kick.u_music[0]);
  flow.setStage(violet);
  advance(700);
  const mid = draw(violet, peak);
  assert.deepEqual(mid.u_weave, [.5, .5, 0, 0]);
  advance(3000);
  flow.resumeAfterPhoto(3000);
  assert.deepEqual(draw(violet, peak, true), mid);
  advance(700);
  const end = draw(violet, peak);
  assert.deepEqual(end.u_weave, [0, 1, 0, 0]);
  assert.ok(end.u_travel - mid.u_travel > fading.u_travel - kick.u_travel);
  flow.deactivate();
  flow.setStage(blue, true);
  assert.equal(draw(blue, null).u_travel, 0);
});

test('gentle motion releases a held downbeat without rewinding or freezing the scene', () => {
  const { stages, flow, draw } = openStage();
  for (const stage of stages) {
    flow.setStage(stage, true);
    const hit = draw(stage, peak);
    const off = draw(stage, undefined, true, false, false);
    assert.deepEqual(off.u_music, [0, 0, 0, 0]);
    assert.equal(off.u_travel, hit.u_travel);
    const moving = draw(stage, peak, false, false, false);
    assert.deepEqual(moving.u_music, off.u_music);
    assert.equal(moving.u_travel, off.u_travel);
    assert.ok(moving.u_time > off.u_time || moving.u_time2 > off.u_time2, stage.id);
    assert.ok(draw(stage, peak).u_travel > moving.u_travel, stage.id);
  }
});

test('the same downbeat travels further in a refrain across all materials', () => {
  const { stages, flow, draw } = openStage();
  for (const stage of stages) {
    function attack(drive) {
      flow.deactivate();
      flow.setStage(stage, true);
      let held;
      for (let i = 0; i < 45; i++) held = draw(stage, { energy: .65, drive });
      return draw(stage, { energy: .65, drive, kick: .9 }).u_travel - held.u_travel;
    }
    assert.ok(attack(.88) > 2.2 * attack(0), stage.id);
  }
});

test('without WebGL the 2D fallback shares the same rhythm and holds its position', () => {
  const { stages, draw, flow } = openStage('minimal', true);
  function read(music, paused) {
    let spot;
    const gradient = { addColorStop() {} };
    draw(stages[0], music, paused);
    flow.drawFallback({
      createLinearGradient: () => gradient,
      createRadialGradient(...args) { spot = args; return gradient; },
      fillRect() {},
    }, 1024, 512, stages[0], false);
    return spot;
  }
  const origin = read(null);
  const hit = read(peak);
  assert.ok(hit[5] > origin[5]);
  assert.deepEqual(read(null, true), hit);
});
