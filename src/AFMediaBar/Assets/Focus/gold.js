// Stardust. The flight uses the scene clock, the ink follows the current lyric.
window.focusGold = (() => {
  'use strict';

  const tau = 2 * Math.PI;
  const clamp = v => Math.max(0, Math.min(1, v));
  const smooth = v => { const x = clamp(v); return x * x * (3 - 2 * x); };
  function seeded(n) {
    return () => { n = (Math.imul(n, 1664525) + 1013904223) | 0; return (n >>> 0) / 4294967296; };
  }
  function surface(w, h) {
    const canvas = document.createElement('canvas');
    canvas.width = Math.max(1, Math.ceil(w));
    canvas.height = Math.max(1, Math.ceil(h));
    // These are small stamps or CPU-populated alpha masks. Hint software
    // backing on their first context request, leaving both live canvases
    // accelerated. It avoids a cold shader stall in the first lyric.
    canvas.getContext('2d', { willReadFrequently: true });
    return canvas;
  }
  function inexpensive() {
    const tier = document.body?.dataset?.perfTier;
    return tier === 'minimal' || tier === 'efficiency';
  }

  // A broken veil of fine silver dust, partly behind a much warmer, thinner cloud.
  // Columns are the centre, spread, shear, relative grain count and scattered light.
  const silver = [
    [.333, .250, .068, .123,  .09, 1.5, '#e4dbd554'],
    [.622, .206, .054, .115,  .24, 1.1, '#d8d0d753'],
    [.687, .640, .076, .143, -.32, 1.5, '#ddd2c951'],
    [.285, .582, .090, .145, -.13, 1.0, '#cdb8b129'],
    [.542, .843, .138, .075, -.36,  .8, '#d9c4b428'],
    [.497, .105, .131, .061,  .15,  .5, '#c6aeaa13'],
  ];
  const amber = [
    [.438, .407, .116, .163,  .08, 1.3, '#d4a27041'],
    [.566, .350, .085, .092, -.21,  .7, '#b4383059'],
    [.565, .666, .080, .155,  .21, 1.0, '#be473e50'],
    [.374, .647, .076, .113,  .26,  .6, '#ac764330'],
    [.487, .501, .182, .237,  .03, 2.1, '#ac7b6333'],
  ];
  let sky;
  const inks = new Map();

  // The album renderer already interpolates colours, including interrupted
  // fades. Use its accent at different exposures for the same grain at depth,
  // in flight, on a stroke and in the specular highlight of that stroke.
  function pigment(light) {
    const tone = (base, role, level) => light ? light.tone(base, role, level) : base;
    const paper = light?.paper || 0;
    return {
      night: tone('#0c0909', 0, .023),
      distance: tone('#ddd4d1', 2, .78),
      dust: tone('#fdb882', 3, .48 + .09 * paper),
      edge: tone('#ff981e', 3, .40 + .08 * paper),
      body: tone('#ffdc69', 3, .74 + .05 * paper),
      crest: tone('#fff197', 1, .912 + .026 * paper),
      glint: tone('#fffbd5', 2, .965),
    };
  }
  const gold = pigment(null);

  // Let the dark sky show through between the two banks of dust. This
  // low-resolution mask only runs while the background is being prepared.
  function clearings() {
    const canvas = surface(400, 240), ctx = canvas.getContext('2d');
    ctx.scale(canvas.width, canvas.height);
    for (const [x, y, rx, ry, opacity] of [
      [.481, .258, .084, .156, .48], [.556, .214, .067, .117, .55],
      [.527, .377, .050, .079, .38], [.480, .632, .071, .197, .60],
      [.356, .785, .080, .241, .62], [.589, .611, .072, .162, .36],
    ]) {
      ctx.save();
      ctx.translate(x, y);
      ctx.scale(rx, ry);
      const cut = ctx.createRadialGradient(0, 0, .2, 0, 0, 1);
      cut.addColorStop(0, '#000');
      cut.addColorStop(1, 'transparent');
      ctx.fillStyle = cut;
      ctx.globalAlpha = opacity;
      ctx.fillRect(-1, -1, 2, 2);
      ctx.restore();
    }
    return canvas;
  }

  function veil(clouds, w, h, warm) {
    const canvas = surface(w, h), ctx = canvas.getContext('2d');
    const random = seeded(warm ? 1403 : 717);
    const sample = () => random() + random() + random() - 1.5;
    const image = ctx.createImageData(w, h), data = image.data;
    const stride = w * 4;
    // Subpixel footprints accumulate on the alpha plane. No full-screen readback.
    for (const [cx, cy, sx, sy, skew, weight] of clouds) {
      const count = Math.round(w * h * weight * .009);
      for (let i = 0; i < count; i++) {
        const u = 2 * sample(), v = 2 * sample();
        const x = cx + (u + v * skew) * sx;
        const y = cy + v * sy;
        const px = (x + .019 * Math.sin(17 * y + 9 * x) + .008 * Math.sin(33 * y - 9 * x)) * w;
        const py = (y + .031 * Math.cos(17 * x - 4 * y) + .011 * Math.sin(37 * x + 18 * y)) * h;
        if (px < 0 || py < 0 || px >= w - 1 || py >= h - 1) continue;
        const dx = px % 1, dy = py % 1;
        const offset = ((py | 0) * w + (px | 0)) * 4 + 3;
        const falloff = smooth(Math.min(px / w, 1 - px / w) * 4.15 - .18)
          * smooth(Math.min(py / h, 1 - py / h) * 5.2);
        // A quieter channel through the middle keeps the silhouettes clean.
        const a = (x - .5) * 5.5, b = (y - .48) * 4.2;
        const pocket = .38 + .62 * smooth(a * a + b * b);
        const light = (20 + random() ** 2 * 128) * (warm ? .60 : 1) * falloff * pocket;
        data[offset] += (1 - dx) * (1 - dy) * light;
        data[offset + 4] += dx * (1 - dy) * light;
        data[offset + stride] += (1 - dx) * dy * light;
        data[offset + stride + 4] += dx * dy * light;
      }
    }
    ctx.putImageData(image, 0, 0);
    return canvas;
  }

  function buildSky(w, h, low) {
    const random = seeded(1387);
    const clouds = surface(400, 240), g = clouds.getContext('2d');
    g.scale(clouds.width, clouds.height);
    for (const [x, y, sx, sy, , , color] of [...amber, ...silver]) {
      g.save();
      g.translate(x, y);
      g.scale(sx * 3.18, sy * 3.18);
      const pool = g.createRadialGradient(0, 0, 0, 0, 0, 1);
      pool.addColorStop(0, color);
      pool.addColorStop(1, 'transparent');
      g.fillStyle = pool;
      g.fillRect(-1, -1, 2, 2);
      g.restore();
    }
    const ember = surface(32, 32);
    const stars = Array.from({ length: low ? 390 : 1000 }, () => new Star(random));
    const back = veil(silver, w, h, false), front = veil(amber, w, h, true);
    const dusk = clearings();
    g.globalCompositeOperation = 'destination-out';
    g.drawImage(dusk, 0, 0, 1, 1);
    for (const layer of [back, front]) {
      const ctx = layer.getContext('2d');
      ctx.globalCompositeOperation = 'destination-out';
      ctx.drawImage(dusk, 0, 0, w, h);
    }
    dusk.width = dusk.height = 0;
    // The two arms are denser than the travelling foreground. Their fine
    // grains stay below one pixel in the distance and resolve as we pass.
    const current = Array.from({ length: low ? 590 : 2100 }, (_, i) => ({
      z: random(), speed: .13 + random() * .15,
      radius: .052 + random() * .071,
      angle: (i % 2) * Math.PI + (random() + random() + random() - 1.5) * (i % 3 ? .49 : 1.2),
      heat: random(),
    }));
    return { w, h, low, clouds, ember, stars, back, front, current, travel: 0, drift: 0, boost: 0, time: null };
  }

  // Recolour the existing alpha footprints. Never resample the cover, the
  // hundreds of thousands of grains, or the glyph masks during a transition.
  function dye(canvas, color) {
    const ctx = canvas.getContext('2d');
    ctx.globalCompositeOperation = 'source-in';
    ctx.fillStyle = color;
    ctx.fillRect(0, 0, canvas.width, canvas.height);
  }

  function lightSky(light) {
    if (sky.paint && sky.light === light) return;
    sky.light = light;
    const previous = sky.paint;
    const paint = sky.paint = light ? pigment(light) : gold;
    if (previous?.distance !== paint.distance) dye(sky.back, paint.distance);
    if (previous?.dust !== paint.dust) dye(sky.front, paint.dust);
    const b = sky.ember.getContext('2d');
    const spark = b.createRadialGradient(16, 16, 0, 16, 16, 16);
    spark.addColorStop(0, paint.glint);
    spark.addColorStop(.18, paint.crest);
    spark.addColorStop(.32, paint.body + 'be');
    spark.addColorStop(.55, paint.edge + '42');
    spark.addColorStop(1, paint.edge + '00');
    b.clearRect(0, 0, 32, 32);
    b.fillStyle = spark;
    b.fillRect(0, 0, 32, 32);
    if (!light) return;
    sky.tint ??= surface(sky.clouds.width, sky.clouds.height);
    const ctx = sky.tint.getContext('2d');
    ctx.save();
    ctx.globalCompositeOperation = 'copy';
    ctx.drawImage(sky.clouds, 0, 0);
    ctx.globalCompositeOperation = 'source-atop';
    const tint = ctx.createLinearGradient(0, 0, sky.tint.width, sky.tint.height);
    tint.addColorStop(0, light.tone('#211a17', 0, .09, .8));
    tint.addColorStop(.33, light.tone('#bfb1ae', 2, .58, .68));
    tint.addColorStop(.51, light.tone('#302529', 0, .115, .55));
    tint.addColorStop(.70, light.tone('#975d43', 3, .37, .88));
    tint.addColorStop(1, light.tone('#35201b', 1, .2, .9));
    ctx.globalAlpha = .92 * light.amount;
    ctx.fillStyle = tint;
    ctx.fillRect(0, 0, sky.tint.width, sky.tint.height);
    ctx.restore();
  }

  /*
   * Star adapted from tdous/star-field-canvas, src/Star.ts
   * https://github.com/tdous/star-field-canvas/blob/28c139ebdbc538b85bcd01ea084aee0044ce303b/src/Star.ts
   * Melos uses normalized world coordinates and a time-based shutter.
   *
   * MIT License
   *
   * Copyright (c) 2019 Tom
   *
   * Permission is hereby granted, free of charge, to any person obtaining a copy
   * of this software and associated documentation files (the "Software"), to deal
   * in the Software without restriction, including without limitation the rights
   * to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
   * copies of the Software, and to permit persons to whom the Software is
   * furnished to do so, subject to the following conditions:
   *
   * The above copyright notice and this permission notice shall be included in all
   * copies or substantial portions of the Software.
   *
   * THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
   * IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
   * FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
   * AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
   * LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
   * OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
   * SOFTWARE.
   */
  // In projection, the fastest stars used to grow brightest at the edge.
  // Keep the vanishing point open for letters, then taper both exposure
  // and apparent size over an ellipse around the two spiral arms.
  function aperture(x, y) {
    return 1 - .975 * smooth((x*x + .72*y*y - .021) / .198);
  }

  class Star {
    constructor(random) {
      this.x = (random() - .5) * .405;
      this.y = (random() - .5) * .45;
      this.v = .12 + random() * .31;
      this.radius = random() * 2 + 1;
      this.z = random();
    }

    draw(ctx, w, h, travel, shutter, scale, drive, spark) {
      // Evaluate both ends of the exposure at the same depth cycle. A new
      // star never connects back across the screen to the old one.
      const z = 1 - (this.z + travel * this.v) % 1;
      const x = this.x / z, y = this.y / z;
      if (Math.abs(x) > .56 || Math.abs(y) > .59) return;
      const focus = aperture(x, y);
      const clearance = Math.abs(x) + 2.25 * Math.abs(y);
      const opacity = (1 - z) * smooth((clearance - .10 - .022 * drive) * 5.8)
        * (.34 + .24 * this.radius) * focus;
      if (opacity < .012) return;
      const newX = w * x, newY = h * y;
      const lastZ = Math.min(1, z + this.v * shutter * (.12 + .88 * focus));
      const lastX = w * (this.x / lastZ), lastY = h * (this.y / lastZ);
      const radius = (.24 + (1 - z) * this.radius) * scale * (.48 + .52 * focus);
      const hot = this.radius > 2.72;
      if (shutter > 0) {
        ctx.lineWidth = radius;
        ctx.strokeStyle = hot ? sky.paint.crest : sky.paint.dust;
        ctx.globalAlpha = opacity * (.49 + .15 * drive);
        ctx.beginPath();
        ctx.moveTo(newX, newY);
        ctx.lineTo(lastX, lastY);
        ctx.stroke();
        if (hot) {
          ctx.globalAlpha = opacity * shutter * (.46 - .17 * drive);
          ctx.lineWidth = radius * (3.6 - .75 * drive);
          ctx.stroke();
          ctx.lineWidth = radius * .63;
          ctx.globalAlpha = Math.min(1, opacity * (.66 + .32 * spark));
          ctx.beginPath();
          ctx.moveTo(newX, newY);
          ctx.lineTo(newX * .63 + lastX * .37, newY * .63 + lastY * .37);
          ctx.stroke();
        }
      }
      ctx.globalAlpha = opacity;
      if (hot) {
        const r = radius * (3.55 + 1.3 * spark);
        ctx.drawImage(sky.ember, newX - r, newY - r, 2 * r, 2 * r);
      } else {
        ctx.fillStyle = sky.paint.glint;
        ctx.fillRect(newX - radius * .5, newY - radius * .5, radius, radius);
      }
    }
  }

  // Cross the two dust clouds half a cycle apart. Each is transparent when it
  // wraps behind the far plane. A held frame always samples the same depth.
  function passThrough(ctx, layer, w, h, depth, light) {
    const zoom = .71 / (1 - .61 * depth);
    const exposure = Math.sin(Math.PI * depth);
    ctx.globalAlpha = exposure * exposure * light;
    ctx.drawImage(layer, w * .5 * (1 - zoom), h * .48 * (1 - zoom), w * zoom, h * zoom);
  }

  function drawFlight(ctx, frame, t) {
    const { w, h, age, duration, text, reduced } = frame;
    const dt = sky.time === null || reduced || frame.paused ? 0 : Math.max(0, Math.min(.1, t - sky.time));
    sky.time = t;
    // Hold the cruise through rests. The two halves of the acceleration
    // meet across the line break, even when no word cues are available.
    // Quiet backgrounds keep cruising while the lyric particles still hand off between lines.
    const follow = frame.followBeat !== false;
    const relay = follow && frame.relay;
    const pulse = relay ? Math.sin(Math.PI * relay.progress) ** 2 : 0;
    const push = relay ? pulse : follow && text && duration > 1.2
      ? smooth(1 - Math.min(age / Math.min(.49, duration * .29), (duration - age) / Math.min(.54, duration * .33))) : 0;
    sky.boost += (push - sky.boost) * (1 - Math.exp(-dt * 10));
    const { kick = 0, spark = 0, drive = 0 } = frame.music || {};
    // Integrate velocity, never multiply elapsed song time by the latest
    // beat. Near stars surge past the slower dust without jumping backwards.
    const cruise = 1 + 1.85 * sky.boost;
    const thrust = kick * (1.6 + 1.05 * drive) + 2.45 * drive;
    sky.travel += dt * (cruise + thrust);
    sky.drift += dt * (cruise + .38 * thrust);
    const travel = reduced ? 0 : sky.travel;
    const shutter = reduced ? 0 : .05 + .15 * sky.boost + .091 * thrust;
    const depth = (.46 + (reduced ? 0 : sky.drift) * .174) % 1;
    passThrough(ctx, sky.back, w, h, depth, .96);
    passThrough(ctx, sky.front, w, h, (depth + .5) % 1, 1);
    const scale = Math.max(.65, Math.min(w, h) / 975);
    // Lift the distant arms with the moving letters. Ease the camera back
    // onto its original path at both ends, including across a short breath.
    const hand = relay ? pulse * (relay.index % 2 ? -1 : 1) : 0;
    const bank = .27 * Math.sin(t * .36) + .29 * hand + .21 * drive * Math.sin(t * .97);
    ctx.translate(w * (.50 + .023 * Math.sin(t * .44) + .024 * hand),
      h * (.48 + .026 * Math.sin(t * .32) - .021 * hand));
    ctx.lineCap = 'round';
    ctx.fillStyle = sky.paint.body;
    for (const m of sky.current) {
      const z = 1 - (m.z + travel * m.speed) % 1;
      const r = m.radius / z;
      if (r > .86) continue;
      const angle = m.angle - .94 + 2.25 * z + bank + .18 * Math.sin(9 * z + .38 * t) + hand * (.65 - z);
      const x = Math.cos(angle) * r, y = Math.sin(angle) * r;
      const a = smooth((Math.abs(x) + 1.65 * Math.abs(y) - .09) * 6);
      if (a <= 0 || Math.abs(x) > .56 || Math.abs(y) > .58) continue;
      const size = scale * (.66 + m.heat * (.9 + .42 * spark) + .84 * r);
      ctx.globalAlpha = a * (1 - z) * (.18 + .62 * m.heat) * (1 - .34 * pulse) * (1 + .12 * drive) * aperture(x, y);
      ctx.fillRect(x * w, y * h, size, size);
    }
    const width = scale * (1 - .18 * pulse) * (1 - .12 * drive);
    for (const star of sky.stars) star.draw(ctx, w, h, travel, shutter, width, drive, spark);
  }

  function drawBackground(ctx, frame) {
    const { w, h } = frame;
    const low = inexpensive();
    const scale = Math.min((low ? 920 : 1760) / Math.max(w, h), (ctx.canvas?.width || w) / w);
    const pw = Math.max(1, Math.round(w * scale)), ph = Math.max(1, Math.round(h * scale));
    // Reuse the same grains through small changes during a window drag.
    if (!sky || Math.abs(pw - sky.w) > sky.w * .1 || Math.abs(ph - sky.h) > sky.h * .1 || sky.low !== low) {
      releaseSky();
      sky = buildSky(pw, ph, low);
    }
    const t = frame.reduced ? 0 : frame.t;
    const light = window.focusAlbum?.material(frame.reduced);
    lightSky(light);
    ctx.save();
    ctx.fillStyle = sky.paint.night;
    ctx.fillRect(0, 0, w, h);
    ctx.drawImage(light ? sky.tint : sky.clouds, 0, 0, w, h);
    drawFlight(ctx, frame, t);
    ctx.restore();
    return sky.paint;
  }

  // Sample the exact shaped glyph once. Bright flakes, pores and ragged edges
  // remain registered to the strokes even at fractional DPI and on long holds.
  function bakeGlyph(glyph, size, low) {
    const { mask, box, inkBounds } = glyph, side = mask.width;
    const random = seeded(glyph.char.codePointAt(0) + 721 * glyph.index);
    const m = mask.getContext('2d').getImageData(0, 0, side, side).data;
    const paper = surface(side, side), g = paper.getContext('2d');
    const image = g.createImageData(side, side), data = image.data;
    const ratio = box / side;
    const marks = [];
    // Tight strokes on small and wrapped lines need a firmer center. Keep
    // the same flying specks, but let less of a neighboring pixel bleed in.
    const detail = Math.min(1, Math.max(.38, size / 70));
    const spread = .46 * detail;
    const step = Math.max(1, Math.round(size / ratio / (low ? 24 : 38)));
    const left = Math.max(3, Math.floor((inkBounds.left - glyph.left) / ratio) - 3);
    const right = Math.min(side - 3, Math.ceil((inkBounds.right - glyph.left) / ratio) + 3);
    const top = Math.max(3, Math.floor((inkBounds.top - glyph.top) / ratio) - 3);
    const bottom = Math.min(side - 3, Math.ceil((inkBounds.bottom - glyph.top) / ratio) + 3);
    for (let y = top; y < bottom; y++) {
      for (let x = left; x < right; x++) {
        const i = (y * side + x) * 4;
        const near = i + ((random() * 7 | 0) - 3 + side * ((random() * 7 | 0) - 3)) * 4;
        const opacity = m[i + 3] * (1 - spread) + m[near + 3] * spread;
        if (opacity < 1) continue;
        const fleck = random(), fire = random();
        data[i + 3] = opacity * (fleck < .08 ? fleck * 3 : .71 + .29 * fire);
        if (x % step === 0 && y % step === 0 && opacity > 65) {
          marks.push({
            x: (x + (random() - .5) * step) * ratio,
            y: (y + (random() - .5) * step) * ratio,
            phase: random() * tau, drift: random() - .5, delay: random() * .32,
            scale: .3 + .8 * random(), hot: fire > .5,
          });
        }
      }
    }
    g.putImageData(image, 0, 0);
    // Scatter light at two short radii behind the grain, never blur the ink.
    const plate = surface(side, side), p = plate.getContext('2d');
    p.save();
    for (const [radius, strength] of [[.028, .94], [.118, .71]]) {
      p.filter = 'blur(' + radius * size / ratio + 'px)';
      p.globalAlpha = strength * (.38 + detail * .62);
      p.drawImage(mask, 0, 0);
    }
    p.restore();
    return { paper, plate, marks };
  }

  function lightGlyph(mat, paint) {
    if (mat.paint === paint) return;
    mat.paint = paint;
    const { paper, plate } = mat;
    const g = paper.getContext('2d');
    const shine = g.createLinearGradient(0, paper.height * .17, paper.width * .12, paper.height * .82);
    shine.addColorStop(0, paint.glint);
    shine.addColorStop(.52, paint.crest);
    shine.addColorStop(.88, paint.body);
    shine.addColorStop(1, paint.crest);
    dye(paper, shine);
    dye(plate, paint.edge);
  }

  function drawInk(ctx, frame, plan, mode, timing, mods, withGlyphMod) {
    const low = inexpensive();
    const paint = sky?.paint || gold;
    const { t, age, duration } = frame;
    const { kick = 0, spark = 0, drive = 0 } = frame.music || {};
    const timed = mode === 'letters' && frame.wordCues?.length;
    // A short wash passes over an untimed line once. With real cues its
    // leading edge travels across the entire sung word, including long notes.
    const sweep = (age - .18) / Math.min(2.25, duration * .65);
    const liftOff = !frame.reduced && !frame.relay?.outgoing && duration > 1.15
      ? smooth(1 - (duration - age) / .56) : 0;
    let ink = inks.get(plan);
    if (!ink || ink.low !== low) {
      if (ink) release(plan, freeGlyph);
      ink = { low, glyphs: [] };
      inks.set(plan, ink);
    }
    if (plan.warming) {
      const glyph = plan.glyphs[ink.glyphs.length];
      if (glyph) ink.glyphs.push(glyph.isColorEmoji || !glyph.inkBounds ? null : bakeGlyph(glyph, plan.size, low));
      return;
    }
    let first = 0, last = -1;
    ctx.save();
    for (let i = 0; i < plan.glyphs.length; i++) {
      const cue = timed && frame.wordCues[i];
      if (cue && i > last) {
        first = last = i;
        while (frame.wordCues[last + 1] === cue) last++;
      }
      const enter = timing.enters[i], exit = timing.leaves[i];
      const glyph = plan.glyphs[i], size = plan.size;
      if (glyph.isColorEmoji || !glyph.inkBounds || enter <= 0 || exit >= 1) continue;
      // Spread the raster cost over the actual sung onsets of a long line.
      const mat = ink.glyphs[i] ??= bakeGlyph(glyph, size, low);
      lightGlyph(mat, paint);
      const progress = cue ? (age - cue.start) / Math.max(.04, cue.end - cue.start) : sweep;
      const wave = cue ? (progress * 1.5 - .25) * (last - first + 1) - (i - first) :
        (progress * 1.32 - .16) * plan.glyphs.length - i;
      const stamp = () => {
        ctx.globalAlpha = smooth(enter / .68) * (1 - smooth((exit - .04) / .86));
        ctx.drawImage(mat.plate, glyph.left, glyph.top, glyph.box, glyph.box);
        ctx.drawImage(mat.paper, glyph.left, glyph.top, glyph.box, glyph.box);
        if (frame.reduced) return;
        const holding = enter === 1 && exit === 0;
        const glintStep = low ? 15 : 6;
        const catching = wave > -.38 && wave < 1.38;
        const stride = !holding ? 1 : catching || liftOff > 0 ? (low ? 5 : 2) : glintStep;
        // The stroke remains legible as the first flakes peel off. The
        // central mass only disperses inside the lyric engine's release.
        const reach = size * (timed ? .68 : 1.12);
        const visible = frame.relay ? smooth(enter) * (1 - smooth(exit)) : 1;
        for (let k = i % stride; k < mat.marks.length; k += stride) {
          const m = mat.marks[k];
          const local = (m.x / glyph.box - .5) * 1.56 + .5;
          const flash = catching ? smooth(1 - Math.abs(wave - local) * 2.65) : 0;
          const peel = m.drift > .22 ? liftOff * (m.drift - .22) * 2.3 : 0;
          const away = frame.relay?.outgoing ? 0 : smooth((exit - m.delay) / (1 - m.delay));
          const incoming = enter === 1 || frame.relay?.incoming ? 0 : 1 - smooth((enter - m.delay) / (1 - m.delay));
          const lift = Math.max(incoming, peel + (1 - peel) * away);
          const roll = Math.sin(m.phase + 3.5 * lift + t * .82);
          // Light flecks lift to the beat while the solid glyph never scales.
          const beat = m.hot && m.drift > .06 ? kick * (.09 + .14 * drive) * (1 - lift) : 0;
          const drift = reach * (lift + .06 * flash + beat) * m.scale;
          // Grains start behind their strokes and pass the camera on exit.
          // Only loose flecks move in depth. The readable mask stays put.
          const x0 = glyph.left + m.x, y0 = glyph.top + m.y;
          const depth = (incoming > 0 ? -.54 : 1.15) * lift * lift * m.scale;
          const x = x0 + depth * (x0 - frame.w * .5) + drift * (m.drift * .95 + .46 * roll);
          const y = y0 + depth * (y0 - frame.h * .48) + drift * (.79 * Math.cos(m.phase + 2.9 * lift) - .21 * roll);
          const r = Math.max(.73, size * .016) * (.55 + .6 * m.scale) * (1 + .69 * lift + .32 * flash + beat);
          const sparkle = k % glintStep === i % glintStep ? 1 : Math.max(flash, smooth(lift / .16));
          const alpha = visible * sparkle * Math.sqrt(1 - lift) *
            (.24 + .23 * roll + .72 * lift + .57 * flash + (m.hot ? .36 * spark : 0));
          if (alpha < .015) continue;
          ctx.globalAlpha = Math.min(1, alpha);
          ctx.fillStyle = m.hot || flash > .4 ? paint.glint : paint.body;
          ctx.fillRect(x, y, r, r * .88);
          if (sky && !low && m.phase > 5.86 && m.hot && alpha > .25) {
            const flare = (alpha - .25) * size * .44;
            ctx.drawImage(sky.ember, x - flare / 2, y - flare / 2, flare, flare);
            if (flash > .5) ctx.drawImage(sky.ember, x - flare, y - r * 1.5, flare * 2, r * 3);
          }
        }
      };
      if (mods?.[i]) withGlyphMod(ctx, glyph, mods[i], stamp);
      else stamp();
    }
    ctx.restore();
    return timing.telemetry;
  }

  // DOM lyrics retain their native line wrapping and word masks. Bake a
  // single small tile for those glyphs and for the still photo caption.
  function leafTexture() {
    const tile = surface(80, 80), ctx = tile.getContext('2d');
    const random = seeded(2026);
    const image = ctx.createImageData(tile.width, tile.height);
    for (let i = 0; i < image.data.length; i += 4) {
      const heat = random();
      image.data[i] = image.data[i + 1] = image.data[i + 2] = heat > .32 ? 255 : 0;
      image.data[i + 3] = (heat > .32 ? 110 : 67) * random();
    }
    ctx.putImageData(image, 0, 0);
    return 'url(' + tile.toDataURL() + ')';
  }

  function release(plan, free) {
    for (const item of inks.get(plan)?.glyphs || []) if (item) free(item);
    inks.delete(plan);
  }

  function releaseSky() {
    if (!sky) return;
    for (const layer of [sky.clouds, sky.ember, sky.front, sky.back, sky.tint])
      if (layer) layer.width = layer.height = 0;
    sky = null;
  }

  function freeGlyph(glyph) {
    for (const layer of [glyph.paper, glyph.plate]) if (layer?.getContext) layer.width = layer.height = 0;
  }

  function deactivate() {
    window.focusGoldMorph?.clear();
    releaseSky();
    for (const plan of inks.keys()) release(plan, freeGlyph);
  }

  return { drawBackground, drawInk, leafTexture, deactivate, release,
    get paint() { return sky?.paint || gold; }, get guide() { return this.paint.crest; } };
})();
