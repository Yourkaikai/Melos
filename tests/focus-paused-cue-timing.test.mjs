import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';

const source = readFileSync(new URL('../src/AFMediaBar/Assets/Focus/kinetic-stage.js', import.meta.url), 'utf8');

function timingAndDraws(source, input) {
  // The real dispatch computes shared timings and draws its color glyph path. All glyphs
  // use this path so the clock contract needs no fake Canvas raster or graphics dependency.
  const glyphs = [0, 1, 2].map(index => ({
    index, nx: (index + 1) * 0.25,
    mask: {}, left: 1, top: 1, box: 2,
  }));
  let observed, draws = 0;
  const window = {
    focusInkLayers: { stamp() {} },
    focusStageType: {
      layout: () => ({ glyphs, colorGlyphs: glyphs, centerX: 50, centerY: 50, halfWidthNorm: 0.3 }),
    },
    focusSemanticFX: {
      computeGlyphMods(_plan, timing) {
        observed = { enters: [...timing.enters], leaves: [...timing.leaves], starts: [...timing.starts] };
        return { mods: null, motifs: [] };
      },
    },
  };
  new Function('window', 'document', source)(window, { createElement: () => ({ getContext: () => ({}) }) });
  window.focusKineticStage.draw({ save() {}, restore() {}, drawImage() { draws++; } }, {
    w: 100, h: 100, t: 2, age: 0, duration: 12, text: '风水月', isLive: true,
    paused: false, reduced: false,
    wordCues: [{ start: 0, end: 2 }, { start: 4, end: 6 }, { start: 8, end: 10 }],
    ...input,
  }, { id: 'gold', inkStyle: 'stardust' }, 'letters', 'auto');
  return { ...observed, draws };
}

const read = frame => timingAndDraws(source, frame);
test('paused live cue at its exact start draws all original-style lyric glyphs', () => {
  assert.deepEqual(read({ paused: true }), { enters: [1, 1, 1], leaves: [0, 0, 0], starts: [0, 4, 8], draws: 3 });
});
test('live playback still animates in from the untouched exact cue start', () => {
  assert.deepEqual(read({}), { enters: [0, 0, 0], leaves: [0, 0, 0], starts: [0, 4, 8], draws: 0 });
});
test('a mid-line pause freezes the genuine per-word entrance phase, not a static full line', () => {
  const playing = read({ age: 5 });
  const paused = read({ paused: true, age: 5 });
  assert.deepEqual(paused, playing);
  assert.deepEqual(paused.enters, [1, 1, 0]);
});
test('a pause near exit leaves the same fading phase as the paused media clock', () => {
  const playing = read({ age: 11.95 });
  assert.deepEqual(read({ paused: true, age: 11.95 }), playing);
  assert.ok(playing.leaves.some(v => v > 0));
});
test('the paused interactive preview is not affected by the live-lyric fix', () => {
  assert.deepEqual(read({ paused: true, isLive: false }), read({ isLive: false }));
  assert.equal(read({ paused: true, isLive: false }).draws, 0);
});
test('reduced motion continues to draw the original settled line and keep time cues', () => {
  assert.deepEqual(read({ reduced: true, paused: true }), read({ reduced: true, age: 5 }));
  assert.deepEqual(read({ reduced: true }).enters, [1, 1, 1]);
});
