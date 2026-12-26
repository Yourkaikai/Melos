/*
 * Sampling, x-ranked pairing and stagger adapted from Stefan Nieke's d3-3d
 * particle text morph, docs/examples/particleTextMorph.ts
 * https://github.com/niekes/d3-3d/blob/f0c025398f22d4283f6658c789b21a704138049f/docs/examples/particleTextMorph.ts
 *
 * Copyright 2021, Stefan Nieke
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without modification,
 * are permitted provided that the following conditions are met:
 *
 * * Redistributions of source code must retain the above copyright notice, this
 *   list of conditions and the following disclaimer.
 *
 * * Redistributions in binary form must reproduce the above copyright notice,
 *   this list of conditions and the following disclaimer in the documentation
 *   and/or other materials provided with the distribution.
 *
 * * Neither the name of the author nor the names of contributors may be used to
 *   endorse or promote products derived from this software without specific prior
 *   written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
 * ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT OWNER OR CONTRIBUTORS BE LIABLE FOR
 * ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON
 * ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */
window.focusGoldMorph = (() => {
  'use strict';

  const clamp = x => Math.max(0, Math.min(1, x));
  const smooth = x => { const v = clamp(x); return v * v * (3 - 2 * v); };
  let cache = null;

  // Only neighbouring cues share grains. The clock is the song position,
  // including in the brief silence where neither line owns the ink canvas.
  function at(lines, position, active, paused) {
    if (lines.length < 2) return null;
    const i = active ?? window.focusMediaTimeline.precedingLine(lines, position);
    const line = lines[i];
    if (!line || (paused && position === line.start)) return null;
    const index = position - line.start < Math.min(.49, line.duration * .29) ? i - 1 : i;
    const from = lines[index], to = lines[index + 1];
    if (!from || !to || from.native || to.native || from === to) return null;
    const end = Math.min(from.end, to.start);
    if (to.start - end > .86 || end - from.start < .68 || to.duration < .68) return null;
    const start = end - Math.min(.54, (end - from.start) * .33);
    const finish = to.start + Math.min(.49, to.duration * .29);
    if (position < start || position >= finish) return null;
    const progress = (position - start) / (finish - start);
    return { from, to, index, progress, outgoing: position < end, incoming: position >= to.start };
  }

  // Use the real line breaks and baselines. The normal layout can measure the
  // next cue without creating full-resolution masks or resetting the live one.
  function single(ctx, frame, line, stage, stickers, bilingual) {
    const view = { ...frame, text: line.text, parts: line.parts,
      hasTranslation: Boolean(bilingual && line.translation) };
    const plan = window.focusStageType.layout(ctx, view, stage, 'stardust', stickers, true);
    const glyphs = plan.glyphs.filter(g => g.inkBounds && !g.isColorEmoji)
      .map(g => ({ char: g.char, x: g.cx, baseline: g.top + g.originY }));
    return { glyphs, font: plan.font, size: plan.size };
  }

  function multi(verses, i, frame) {
    const plan = verses.geometryAt ? verses.geometryAt(i, frame) : window.focusStageType.measureVerse(verses.rowAt(i), frame);
    if (!plan) return null;
    return { ...plan, glyphs: plan.glyphs.filter(g => g.char.trim()) };
  }

  // One small alpha atlas per sentence. Group the points by grapheme so a
  // repeated character can carry its own strokes to its next occurrence.
  function sample(plan, low) {
    if (!plan?.glyphs.length || plan.glyphs.length > 180) return [];
    const { glyphs, size, font } = plan;
    const cell = low ? 30 : 44, unit = size / (cell * .63);
    const atlas = document.createElement('canvas');
    atlas.width = cell * Math.min(24, glyphs.length);
    atlas.height = cell * Math.ceil(glyphs.length / 24);
    const g = atlas.getContext('2d', { willReadFrequently: true });
    g.font = font;
    g.textAlign = 'center';
    g.scale(1 / unit, 1 / unit);
    for (let i = 0; i < glyphs.length; i++)
      g.fillText(glyphs[i].char, (i % 24 + .5) * cell * unit, ((i / 24 | 0) + .72) * cell * unit);
    const { data } = g.getImageData(0, 0, atlas.width, atlas.height);
    const groups = glyphs.map(({ char, x, baseline }, i) => {
      const points = [];
      const offset = (i % 24) * cell + (i / 24 | 0) * cell * atlas.width;
      for (let v = 0; v < cell; v++) {
        for (let u = 0; u < cell; u++) {
          if (data[(offset + v * atlas.width + u) * 4 + 3] < 105) continue;
          points.push({ x: x + (u + .5 - cell * .5) * unit, y: baseline + (v + .5 - cell * .72) * unit });
        }
      }
      return { char, points };
    });
    atlas.width = atlas.height = 0;
    return groups.filter(group => group.points.length);
  }

  function pick(pixels, count, random) {
    const shuffled = pixels.slice();
    for (let i = shuffled.length - 1; i > 0; i--) {
      const j = random() * (i + 1) | 0;
      const p = shuffled[i]; shuffled[i] = shuffled[j]; shuffled[j] = p;
    }
    return Array.from({ length: count }, (_, i) => {
      const p = shuffled[i % shuffled.length];
      const jitter = i < shuffled.length ? 0 : 1.7;
      return { x: p.x + (random() - .5) * jitter, y: p.y + (random() - .5) * jitter };
    });
  }

  function pair(a, b, count, random) {
    const paths = [];
    if (!a.length || !b.length) return paths;
    const weight = groups => groups.reduce((sum, g) => sum + g.points.length, 0);
    const total = Math.max(weight(a), weight(b));
    const matched = new Set();
    function connect(source, target, n, echo) {
      const ranked = pick(target, n, random).sort((p, q) => p.x - q.x);
      const particles = pick(source, n, random).sort((p, q) => p.x - q.x);
      for (let i = 0; i < n; i++) {
        const start = particles[i], goal = ranked[i];
        const seed = random();
        paths.push({ start, goal, echo, side: seed < .5 ? -1 : 1,
          z: random() * 2 - 1, phase: random() * 6.283, weight: random(), delay: random() });
      }
    }

    // Every occurrence can answer exactly one earlier occurrence, in reading
    // order. Reserve the rest of the budget for unmatched strokes.
    for (const group of a) {
      if (!/[\p{Letter}\p{Number}]/u.test(group.char)) continue;
      const twin = b.find(g => g.char === group.char && !matched.has(g));
      if (!twin) continue;
      matched.add(group); matched.add(twin);
      const share = Math.min(group.points.length, twin.points.length) / total;
      connect(group.points, twin.points, Math.floor(count * share), true);
    }
    const other = groups => {
      const rest = groups.filter(g => !matched.has(g));
      return (rest.length ? rest : groups).flatMap(g => g.points);
    };
    if (paths.length < count) connect(other(a), other(b), count - paths.length, false);
    return paths;
  }

  function build(ctx, frame, stage, verses, stickers, bilingual, low) {
    const { from, to, index } = frame.relay;
    const plan = (line, i) => verses ? multi(verses, i, frame) : single(ctx, frame, line, stage, stickers, bilingual);
    const a = plan(from, index), b = plan(to, index + 1);
    let seed = 7181 + index;
    const random = () => { seed = Math.imul(seed, 1664525) + 1013904223 | 0; return (seed >>> 0) / 4294967296; };
    const count = verses ? (low ? 500 : 1470) : (low ? 900 : 2850);
    const paths = pair(sample(a, low), sample(b, low), count, random);
    return { from, to, verses, stickers, bilingual, low, paths, w: frame.w, h: frame.h, type: frame.lyricType,
      size: Math.min(frame.h * .125, Math.max(a?.size || 0, b?.size || 0)) };
  }

  function draw(ctx, frame, stage, verses, stickers, bilingual) {
    const { relay, w, h } = frame;
    const { from, to, progress } = relay;
    const low = ['minimal', 'efficiency'].includes(document.body.dataset.perfTier);
    if (upcoming && upcoming.from === from && upcoming.to === to) {
      cache = upcoming;
      upcoming = null;
    }
    if (!cache || cache.from !== from || cache.to !== to || cache.w !== w || cache.h !== h ||
        cache.type !== frame.lyricType || cache.low !== low || cache.verses !== verses ||
        cache.stickers !== stickers || cache.bilingual !== bilingual)
      cache = build(ctx, frame, stage, verses, stickers, bilingual, low);
    if (!cache.paths.length) return false;

    const stops = stage?.ink?.stops;
    const paint = !stops || stage.id === 'gold' ? window.focusGold.paint
      : { glint: stops[0], crest: stops[1] || stops[0], body: stops[2] || stops[0] };
    const { kick = 0, spark = 0, drive = 0 } = frame.music || {};
    const span = Math.min(h * .21, cache.size * (verses ? 1.04 : 1.53)) * (1 + .14 * drive + .08 * kick);
    const scale = Math.max(.83, Math.min(2, cache.size / 58));
    const energy = smooth(progress * 5) * smooth((1 - progress) * 5);
    const turn = relay.index % 2 ? -1 : 1;
    const reach = Math.min(w * .33, span * 3.4);
    ctx.save();
    ctx.lineCap = 'round';
    for (const p of cache.paths) {
      const { start, goal, echo, z, phase, side } = p;
      const tone = clamp((goal.x / w - .13) / .74);
      const k = clamp((progress - .13 * tone - .15 * p.delay) / .72);
      const t = smooth(k);
      const arc = 4 * t * (1 - t);
      const swell = arc * Math.sqrt(arc);
      const x0 = start.x + (goal.x - start.x) * t;
      const y0 = start.y + (goal.y - start.y) * t;
      // Crossing characters travel on opposite sides of the same current.
      // The wake fans out in depth, then converges on the receiving strokes.
      const along = z * .81 + ((start.x + goal.x) / w - 1) * .57;
      const lane = echo && Math.abs(goal.x - start.x) > span * .25 ? Math.sign(goal.x - start.x) : side;
      const twist = 3.8 * along - 2.9 * (t - .5) + .36 * lane;
      const spread = (.085 + .39 * p.weight ** 4);
      const dx = w * .5 - x0 + reach * (along + .19 * lane * Math.sin(2.6 * along + 2.8 * t));
      const dy = h * .48 - y0 + span * (turn * (.57 * Math.sin(twist) + lane * (.23 + .21 * Math.cos(twist)))
        + spread * Math.cos(phase + 3.2 * t));
      const x = x0 + swell * dx, y = y0 + swell * dy;
      const heat = echo ? .86 : .45 + .40 * p.weight;
      const size = scale * (.46 + .92 * p.weight) * (1 + .25 * Math.cos(phase) * swell) * (echo ? 1.18 : 1);
      const a = energy * heat * (verses ? .76 : 1) * (.52 + .48 * swell);
      const ink = p.weight > .90 ? paint.glint : echo && p.weight > .42 ? paint.crest : paint.body;
      if (!low && swell > .14 && p.weight > .67) {
        // The short shutter follows the tangent, including the curling part.
        const shutter = (.027 + .011 * drive + .009 * kick) * swell;
        const tangent = (6 - 12 * t) * Math.sqrt(arc);
        const vx = (goal.x - start.x) * (1 - swell) + tangent * dx
          + swell * reach * .532 * lane * Math.cos(2.6 * along + 2.8 * t);
        const vy = (goal.y - start.y) * (1 - swell) + tangent * dy
          + swell * span * (turn * (-1.653 * Math.cos(twist) + lane * .609 * Math.sin(twist))
            - 3.2 * spread * Math.sin(phase + 3.2 * t));
        ctx.globalAlpha = a * .63;
        ctx.strokeStyle = ink;
        ctx.lineWidth = size * .72;
        ctx.beginPath();
        ctx.moveTo(x, y);
        ctx.lineTo(x - shutter * vx, y - shutter * vy);
        ctx.stroke();
      }
      ctx.fillStyle = ink;
      ctx.globalAlpha = Math.min(1, a * (1 + .26 * spark));
      ctx.fillRect(x - size / 2, y - size / 2, size, size);
    }
    ctx.restore();
    return true;
  }

  function prepare(ctx, frame, stage, verses, stickers, bilingual, from, to) {
    const relay = at([from, to], Math.min(from.end, to.start) - .01, 0, false);
    if (!relay) return;
    relay.index = frame.index;
    const low = ['minimal', 'efficiency'].includes(document.body.dataset.perfTier);
    upcoming = build(ctx, { ...frame, relay }, stage, verses, stickers, bilingual, low);
  }

  let upcoming;
  return { at, draw, prepare, clear() { cache = upcoming = null; } };
})();
