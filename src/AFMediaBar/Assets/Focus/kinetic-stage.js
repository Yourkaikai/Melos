// 8 Physically Coupled Kinetic Typography Engines — Museum-Grade Intertextuality Edition.
// Both the resting materiality of every letterform AND its entrance/exit physics mirror its background shader,
// while guaranteeing crisp full-line legibility by ~1.35s across every line length.
(() => {
  'use strict';

  const TAU = Math.PI * 2;
  const clamp = (v, lo = 0, hi = 1) => Math.max(lo, Math.min(hi, v));
  const smooth = (v) => { const t = clamp(v); return t * t * (3 - 2 * t); };
  const easeOutExp = (v) => { const t = clamp(v); return t >= 1 ? 1 : 1 - Math.pow(2, -9 * t); };
  const easeOutCubic = (v) => { const t = clamp(v); return 1 - Math.pow(1 - t, 3); };

  function makeCanvas(w, h) {
    const c = document.createElement('canvas');
    c.width = Math.max(1, Math.ceil(w));
    c.height = Math.max(1, Math.ceil(h));
    return c;
  }

  function randomFrom(seed) {
    let s = seed >>> 0;
    return () => {
      s = (Math.imul(s, 1664525) + 1013904223) >>> 0;
      return s / 4294967296;
    };
  }

  function hexToRgb(hex) {
    const s = String(hex || '#e6e4df').replace('#', '');
    const n = parseInt(s.length === 3 ? s.split('').map(c => c + c).join('') : s, 16);
    return [(n >> 16) & 255, (n >> 8) & 255, n & 255];
  }

  const stripCanvas = document.createElement('canvas');
  const stripCtx = stripCanvas.getContext('2d');
  const sustainCanvas = document.createElement('canvas');
  const sustainCtx = sustainCanvas.getContext('2d');
  const settledCanvas = document.createElement('canvas');
  const settledCtx = settledCanvas.getContext('2d');
  let capturingSettled = false;
  const settledCache = {
    valid: false,
    plan: null,
    stageId: '',
    inkStyle: '',
    variant: '',
    dpi: 1,
    tier: 'high',
    t: -999,
    x: 0,
    y: 0,
    drawW: 0,
    drawH: 0,
  };

  function resolveInkPerfTier() {
    return document.body?.dataset?.perfTier || 'high';
  }

  function isLowCostInkTier() {
    const tier = resolveInkPerfTier();
    return tier === 'minimal' || tier === 'efficiency';
  }

  function clearStripBuffers() {
    settledCache.valid = false;
    settledCache.plan = null;
    departingSmoke = null;
    vapor = null;
    stripCanvas.width = stripCanvas.height = 1;
    settledCanvas.width = settledCanvas.height = 1;
    sustainCanvas.width = sustainCanvas.height = 1;
  }

  const inkByLayout = new WeakMap();

  function ensureCache(plan, builder) {
    let ink = inkByLayout.get(plan);
    if (!ink) {
      ink = builder();
      inkByLayout.set(plan, ink);
    }
    const end = plan.warming ? ink.cursor + 1 : plan.glyphs.length;
    while (ink.cursor < end && ink.cursor < plan.glyphs.length) {
      const i = ink.cursor++;
      const glyph = plan.glyphs[i];
      if (!glyph.isColorEmoji && glyph.inkBounds) ink[i] = ink.build(glyph, i);
    }
    return ink;
  }

  function projectLiveBackground(ctx, frame, stage, x, y, w, h, inset = 0) {
    if (stage.engine === 'gradflow' && window.focusGradFlow) {
      return window.focusGradFlow.project(ctx, frame, x + inset, y - inset, w - inset * 2, h, x, y, w, h);
    }
    if (stage.engine === 'sea' && frame.seaFrame) {
      const source = frame.seaFrame;
      const sx = source.width / frame.w, sy = source.height / frame.h;
      ctx.drawImage(source, x * sx, y * sy, w * sx, h * sy, x, y, w, h);
      return true;
    }
    return false;
  }

  function makeTintedMask(mask, color) {
    const c = makeCanvas(mask.width, mask.height);
    const g = c.getContext('2d');
    g.drawImage(mask, 0, 0);
    g.globalCompositeOperation = 'source-in';
    g.fillStyle = color;
    g.fillRect(0, 0, c.width, c.height);
    return c;
  }

  // Dilated dark optical etch contour that keeps strokes razor-sharp over blazing highlights (magma, inferno, caustics, spectrum)
  function makeEtchHalo(mask, color, radiusPx) {
    const w = mask.width, h = mask.height;
    const c = makeCanvas(w, h);
    const g = c.getContext('2d');
    const r = Math.max(1.2, radiusPx);
    for (let a = 0; a < 10; a++) {
      const ang = (a / 10) * TAU;
      g.drawImage(mask, Math.cos(ang) * r, Math.sin(ang) * r);
    }
    g.globalCompositeOperation = 'source-in';
    g.fillStyle = color;
    g.fillRect(0, 0, w, h);
    return c;
  }

  function makeInkedPlate(glyph, stage, styleTag) {
    const w = glyph.mask.width;
    const h = glyph.mask.height;
    const tile = makeCanvas(w, h);
    const g = tile.getContext('2d');
    const stops = stage.ink?.stops || ['#f0f0ec', '#d8d8d2', '#b9b9b3'];

    g.drawImage(glyph.mask, 0, 0);
    g.globalCompositeOperation = 'source-atop';
    const grad = g.createLinearGradient(w * 0.22, h * 0.14, w * 0.68, h * 0.88);
    grad.addColorStop(0, stops[0]);
    grad.addColorStop(0.52, stops[1] || stops[0]);
    grad.addColorStop(1, stops[2] || stops[1] || stops[0]);
    g.fillStyle = grad;
    g.fillRect(0, 0, w, h);

    if (styleTag === 'aurora') {
      // Fine vertical aurora warp threads permanently woven inside strokes
      const step = Math.max(2.6, w * 0.044);
      for (let x = step * 0.5; x < w; x += step) {
        g.fillStyle = 'rgba(42,74,78,.17)';
        g.fillRect(x, 0, step * 0.20, h);
        g.fillStyle = 'rgba(225,255,244,.26)';
        g.fillRect(x + step * 0.22, 0, step * 0.15, h);
      }
    } else if (styleTag === 'bevel' || styleTag === 'sea') {
      const bevel = makeCanvas(w, h);
      const b = bevel.getContext('2d');
      const isSea = styleTag === 'sea';
      const edge = isSea ? Math.max(0.45, w * 0.004) : Math.max(0.85, w * 0.011);
      const lightRim = stage.ink?.rim || '#ffffff';
      const darkRim = stage.ink?.etch || (stage.polarity === 'light' ? 'rgba(255,255,255,.55)' : 'rgba(14,18,28,.76)');
      const edges = [[edge, lightRim]];
      if (!isSea) edges.push([-edge, darkRim]);
      for (const [shift, tint] of edges) {
        b.globalCompositeOperation = 'source-over';
        b.clearRect(0, 0, w, h);
        b.drawImage(glyph.mask, 0, 0);
        b.globalCompositeOperation = 'destination-out';
        b.drawImage(glyph.mask, shift, shift * 1.2);
        b.globalCompositeOperation = 'source-in';
        b.fillStyle = tint;
        b.fillRect(0, 0, w, h);
        g.drawImage(bevel, 0, 0);
      }
      bevel.width = bevel.height = 0;
    } else if (styleTag === 'fold') {
      // 60-degree sapphire crystal facet sheen inside strokes matching maelstrom folds
      const fGrad = g.createLinearGradient(0, h * 0.85, w * 0.9, h * 0.1);
      fGrad.addColorStop(0, 'rgba(18,32,68,0.16)');
      fGrad.addColorStop(0.45, 'rgba(255,255,255,0.02)');
      fGrad.addColorStop(0.50, 'rgba(218,242,255,0.34)');
      fGrad.addColorStop(0.55, 'rgba(255,255,255,0.04)');
      fGrad.addColorStop(1, 'rgba(14,24,52,0.14)');
      g.fillStyle = fGrad;
      g.fillRect(0, 0, w, h);
    } else if (styleTag === 'silk') {
      // Diagonal satin weave shimmer + subtle micro-twill
      const sheen = g.createLinearGradient(0, h * 0.15, w, h * 0.72);
      sheen.addColorStop(0, 'rgba(255,255,255,0)');
      sheen.addColorStop(0.38, 'rgba(255,255,255,0.16)');
      sheen.addColorStop(0.50, 'rgba(255,255,255,0.03)');
      sheen.addColorStop(0.68, 'rgba(255,255,255,0.10)');
      sheen.addColorStop(1, 'rgba(0,0,0,0.10)');
      g.fillStyle = sheen;
      g.fillRect(0, 0, w, h);

      g.save();
      g.strokeStyle = 'rgba(255,255,255,0.065)';
      g.lineWidth = Math.max(0.6, w * 0.005);
      const gap = Math.max(4, w * 0.038);
      for (let d = -h; d < w + h; d += gap) {
        g.beginPath();
        g.moveTo(d, 0);
        g.lineTo(d + h * 0.45, h);
        g.stroke();
      }
      g.restore();
    } else if (styleTag === 'topo') {
      // Permanent delicate copper-gold bathymetric contour lines etched inside the letterforms!
      g.save();
      g.strokeStyle = 'rgba(255, 198, 128, 0.34)';
      g.lineWidth = Math.max(0.75, w * 0.0075);
      const seed = glyph.char.codePointAt(0) * 0.37;
      for (let level = 0; level < 7; level++) {
        const baseY = h * (0.14 + level * 0.125);
        g.beginPath();
        for (let x = 0; x <= w; x += Math.max(3, w * 0.04)) {
          const u = x / w;
          const wave = Math.sin(u * 5.2 + seed + level * 1.1) * h * 0.045
                     + Math.cos(u * 9.1 - seed * 1.4 + level * 0.7) * h * 0.022;
          if (x === 0) g.moveTo(x, baseY + wave);
          else g.lineTo(x, baseY + wave);
        }
        g.stroke();
      }
      g.restore();
    } else if (styleTag === 'press') {
      // Subtle 30-degree tactile letterpress paper tooth inside the deep indigo-black ink
      const rand = randomFrom(991 + glyph.char.codePointAt(0));
      g.fillStyle = 'rgba(243, 236, 222, 0.10)';
      const step = Math.max(2.4, w * 0.022);
      for (let y = 0; y < h; y += step) {
        for (let x = 0; x < w; x += step) {
          if (rand() > 0.78) g.fillRect(x, y, step * 0.52, step * 0.52);
        }
      }
    }
    return tile;
  }

  // Ink, highlights and stickers all use the same per-glyph cue, including spatial reveals.
  function computeTiming(plan, frame, mode, attackSec, releaseSec, staggerCap, airTheme) {
    const n = plan.glyphs.length;
    // With overlapping timestamps the next singer can take over before
    // the written end. Fade the sharp face and lift its smoke at one cue.
    const line = frame.smoke?.lines[frame.index], next = frame.smoke?.lines[frame.index + 1];
    const overlap = line && next && next.start < line.end;
    const dur = Math.max(frame.isLive ? 0.04 : 1.4, overlap ? next.start - line.start : frame.duration || 4);
    const age = frame.reduced ? dur * 0.5 : clamp(frame.age, 0, dur);
    // A paused line seek lands exactly at age zero and won't advance its entrance.
    // Show the same settled ink at that boundary; normal play, mid-line pauses and the preview keep their own timing.
    const showSettledCue = frame.reduced || (frame.isLive && frame.paused && age === 0);

    const liveWords = frame.isLive && mode === 'letters' && frame.wordCues?.length;
    // Let the fog settle during a sung syllable. The original cue still
    // owns its first pixel, and a late syllable must still get a clean hold.
    const billow = line && !frame.reduced && !isLowCostInkTier();
    const totalEntranceBudget = billow ? Math.min(.94, dur * .34) : frame.isLive ? Math.min(.42, dur * .26) :
      airTheme ? Math.min(1.34, dur * 0.35) : Math.min(1.18, dur * 0.30);
    const attack = billow ? totalEntranceBudget * (liveWords ? .63 : mode === 'letters' ? .78 : .90)
      : liveWords ? Math.min(attackSec, .27, dur * .2) : mode === 'letters'
      ? Math.min(attackSec, totalEntranceBudget * 0.54)
      : Math.min(attackSec, dur * 0.24);
    // Preserve a shared hold, especially if the last syllable lands just
    // before the next line. No early, reverse-order exit across live lyrics.
    const lastStart = !liveWords ? 0 : overlap
      ? frame.wordCues.findLast(cue => cue && cue.start < dur)?.start ?? 0
      : frame.wordCues.at(-1).start;
    const shed = billow && next && !next.native && next.duration >= .36 && dur >= .48 && next.start - line.end < 3.8;
    const release = shed
      ? Math.min(frame.verse ? .42 : .60, dur * .24, (dur - lastStart) * .41)
      : frame.isLive ? Math.min(releaseSec, .18, dur * .12, (dur - lastStart) * .22)
      : Math.min(releaseSec, dur * 0.16);
    const stagger = mode === 'letters' && n > 1
      ? Math.min(staggerCap, (totalEntranceBudget - attack) / (n - 1))
      : 0;

    const starts = new Float32Array(n);
    const enters = new Float32Array(n);
    const leaves = new Float32Array(n);
    let activeWeightSum = 0;
    let activeXSum = 0;
    let activeYSum = 0;
    let maxEnterRate = 0;
    let maxLeave = 0;
    let avgPresence = 0;

    for (let i = 0; i < n; i++) {
      const s = i / Math.max(1, n - 1);
      const cue = mode === 'letters' ? frame.wordCues?.[plan.glyphs[i].index] : null;
      let start = cue?.start ?? i * stagger;
      if (mode === 'line' && airTheme === 'dusk') start = s * (frame.isLive ? Math.min(.1, dur * .1) : .23);
      if (mode === 'line' && airTheme === 'tide') {
        const delay = frame.isLive ? Math.min(.09, dur * .1) : .15;
        start = delay * clamp(window.focusCoverFields.waterline(plan.glyphs[i].nx, frame.reduced ? 0 : frame.t));
      }
      starts[i] = start;
      const enterDuration = cue && billow
        ? Math.max(.01, Math.min(attack, (cue.end - cue.start) * .94, (dur - start) * .40))
        : cue ? Math.max(.01, Math.min(attack, (cue.end - cue.start) * (frame.isLive ? .4 : 1)))
        : Math.max(frame.isLive ? 0.01 : 0.18, attack);
      const e = showSettledCue ? 1 : clamp((age - start) / enterDuration);
      const leaveStart = frame.isLive
        ? Math.max(start + enterDuration, dur - release)
        : dur - release - 0.055 * s;
      const leaveDuration = frame.isLive ? Math.max(0.01, dur - leaveStart)
        : Math.max(0.16, release - 0.035 * s);
      const l = showSettledCue ? 0 : clamp((age - leaveStart) / leaveDuration);
      enters[i] = e;
      leaves[i] = l;

      const presence = smooth(e) * (1 - smooth(l));
      avgPresence += presence;
      const frontier = Math.sin(Math.PI * e) * (1 - l);
      if (frontier > 0.001) {
        activeWeightSum += frontier;
        activeXSum += plan.glyphs[i].nx * frontier;
        activeYSum += plan.glyphs[i].ny * frontier;
        if (frontier > maxEnterRate) maxEnterRate = frontier;
      }
      if (l > maxLeave) maxLeave = l;
    }

    avgPresence /= Math.max(1, n);
    const focusX = activeWeightSum > 0.02
      ? activeXSum / activeWeightSum
      : 0.5 + 0.08 * Math.sin(frame.t * 0.55);
    const focusY = activeWeightSum > 0.02
      ? activeYSum / activeWeightSum
      : plan.centerY / Math.max(frame.h, 1);

    const enterImpulse = maxEnterRate;
    const exitImpulse = Math.sin(Math.PI * maxLeave);
    const focusPulse = frame.reduced
      ? 0
      : clamp(0.18 * avgPresence + 0.72 * enterImpulse + 0.35 * exitImpulse);

    return {
      enters,
      leaves,
      starts,
      attack,
      release,
      shed,
      telemetry: {
        cx: plan.centerX / Math.max(frame.w, 1),
        cy: plan.centerY / Math.max(frame.h, 1),
        halfW: plan.halfWidthNorm,
        activity: avgPresence,
        focusX,
        focusY,
        focusPulse,
        enterImpulse,
        exitImpulse,
      },
    };
  }

  function bakeInkGlyphs(plan, build) {
    return Object.assign([], { build, cursor: 0 });
  }

  // In a stack a visible neighbor becomes the singing row. Crossfade its
  // existing type into the ink and back on the same baselines, even when wrapped.
  function drawReadingGuide(ctx, plan, stage, timing) {
    if (!plan.font) return;
    ctx.save();
    ctx.font = plan.font;
    ctx.textAlign = 'center';
    ctx.textBaseline = 'alphabetic';
    ctx.fillStyle = stage.ink?.stops?.[0] || (stage.polarity === 'light' ? '#102e39' : '#fffaf4');
    if (stage.id === 'gold') ctx.fillStyle = window.focusGold.guide;
    for (const glyph of plan.glyphs) {
      if (!glyph.inkBounds || glyph.isColorEmoji) continue;
      const ahead = .51 * (1 - smooth(timing.enters[glyph.index]));
      const context = .54 * smooth(timing.leaves[glyph.index]);
      if (ahead + context < .005) continue;
      ctx.globalAlpha = Math.max(ahead, context);
      ctx.fillText(glyph.char, glyph.cx, glyph.top + glyph.originY);
    }
    ctx.restore();
  }

  // The same soft edge as the DOM verses, travelling across a whole timed
  // word rather than restarting on every glyph. It follows the song clock,
  // so a pause or a backwards seek lands on exactly the same note.
  function shadeSustain(ctx, frame, plan, timing) {
    let first = null;
    for (let i = 0; i < plan.glyphs.length; i++) {
      const glyph = plan.glyphs[i], cue = frame.wordCues[glyph.index];
      if (!glyph.inkBounds || glyph.isColorEmoji || !cue || cue.end - cue.start < .56 ||
          frame.age < cue.start || frame.age >= cue.end) continue;
      if (!first) first = glyph;
      const next = plan.glyphs[i + 1];
      if (next?.row === glyph.row && frame.wordCues[next.index] === cue && next.inkBounds && !next.isColorEmoji) continue;
      const x = first.inkBounds.left, width = glyph.inkBounds.right - x;
      const progress = (frame.age - cue.start) / (cue.end - cue.start);
      const edge = x + width * (1.45 * progress - .225);
      const shade = ctx.createLinearGradient(edge - width * .225, 0, edge + width * .225, 0);
      shade.addColorStop(0, 'transparent');
      shade.addColorStop(1, '#000');
      ctx.save();
      ctx.globalCompositeOperation = 'destination-out';
      ctx.globalAlpha = .37 * smooth(timing.enters[i]) * (1 - smooth(timing.leaves[i]));
      ctx.fillStyle = shade;
      ctx.fillRect(x, glyph.cy - plan.size * .64, width, plan.size * 1.28);
      ctx.restore();
      first = null;
    }
  }

  function drawSourceEmoji(ctx, plan, timing, mods) {
    if (!plan.colorGlyphs.length) return;
    ctx.save();
    for (const glyph of plan.colorGlyphs) {
      const i = glyph.index;
      const alpha = smooth(timing.enters[i]) * (1 - smooth(timing.leaves[i]));
      if (alpha <= 0) continue;
      ctx.globalAlpha = alpha;
      withGlyphMod(ctx, glyph, mods?.[i], () => {
        ctx.drawImage(glyph.mask, glyph.left, glyph.top, glyph.box, glyph.box);
      });
    }
    ctx.restore();
  }

  function prepareStrip(ctx, plan, canvas = stripCanvas, layer = stripCtx) {
    const { size } = plan;
    const visible = plan.glyphs.filter(g => g.inkBounds || g.isColorEmoji);
    const glyphs = visible.length ? visible : [plan.glyphs[0]];
    const pad = Math.ceil(size * 0.72);
    const x = Math.floor(Math.min(...glyphs.map(g => g.left))) - pad;
    const y = Math.floor(Math.min(...glyphs.map(g => g.top))) - pad;
    const width = Math.ceil(Math.max(...glyphs.map(g => g.left + g.box)) - x) + pad;
    const height = Math.ceil(Math.max(...glyphs.map(g => g.top + g.box)) - y) + pad;
    const dpi = Math.min(2, Math.max(1, ctx.getTransform().a));
    const pw = Math.max(1, Math.ceil(width * dpi));
    const ph = Math.max(1, Math.ceil(height * dpi));
    if (canvas.width !== pw || canvas.height !== ph) {
      canvas.width = pw;
      canvas.height = ph;
    }
    layer.setTransform(1, 0, 0, 1, 0, 0);
    layer.clearRect(0, 0, pw, ph);
    layer.setTransform(dpi, 0, 0, dpi, -x * dpi, -y * dpi);
    return { x, y, width, height, dpi };
  }

  function flushStripWithShadow(ctx, frame, stage, rect, refractAlpha, refractInset, shadowScale = 1, postOverlayFn = null) {
    const { x, y, width, height, dpi } = rect;
    const isLight = stage.polarity === 'light';
    const lowCost = isLowCostInkTier();
    if (refractAlpha > 0.005) {
      stripCtx.save();
      stripCtx.globalCompositeOperation = 'source-atop';
      stripCtx.globalAlpha = lowCost ? refractAlpha * 0.85 : refractAlpha;
      if (stage.engine !== 'sea' && !lowCost) {
        stripCtx.filter = isLight
          ? 'saturate(0.45) contrast(1.15) brightness(0.84)'
          : 'grayscale(0.55) contrast(1.24) brightness(1.98)';
      }
      projectLiveBackground(stripCtx, frame, stage, x, y, width, height, refractInset);
      stripCtx.restore();
    }

    if (postOverlayFn) {
      stripCtx.save();
      stripCtx.globalCompositeOperation = 'source-atop';
      postOverlayFn(stripCtx, rect);
      stripCtx.restore();
    }

    const drawW = stripCanvas.width / dpi;
    const drawH = stripCanvas.height / dpi;
    const shadowCol = stage.ink?.shadow || (isLight ? 'rgba(255,255,255,.55)' : 'rgba(4,8,20,.72)');
    const shadowOffY = Math.max(1, frame.size * 0.022 * shadowScale) * dpi;
    const shadowBlurPx = lowCost ? 0 : Math.max(1.5, frame.size * 0.048 * shadowScale) * dpi;

    if (capturingSettled) {
      const pw = stripCanvas.width;
      const ph = stripCanvas.height;
      if (settledCanvas.width !== pw || settledCanvas.height !== ph) {
        settledCanvas.width = pw;
        settledCanvas.height = ph;
      }
      const ctxScale = Math.max(0.5, ctx.getTransform().a || dpi);
      const scaleRatio = dpi / ctxScale;
      settledCtx.setTransform(1, 0, 0, 1, 0, 0);
      settledCtx.clearRect(0, 0, pw, ph);
      settledCtx.save();
      if (!lowCost) {
        settledCtx.shadowColor = shadowCol;
        settledCtx.shadowOffsetY = shadowOffY * scaleRatio;
        settledCtx.shadowBlur = shadowBlurPx * scaleRatio;
      }
      settledCtx.drawImage(stripCanvas, 0, 0);
      settledCtx.restore();
      settledCache.x = x;
      settledCache.y = y;
      settledCache.drawW = drawW;
      settledCache.drawH = drawH;
      settledCache.valid = true;
      ctx.drawImage(settledCanvas, x, y, drawW, drawH);
      return;
    }

    ctx.save();
    if (!lowCost) {
      ctx.shadowColor = shadowCol;
      ctx.shadowOffsetY = shadowOffY;
      ctx.shadowBlur = shadowBlurPx;
    }
    ctx.drawImage(stripCanvas, x, y, drawW, drawH);
    ctx.restore();
  }

  function withGlyphMod(targetCtx, glyph, mod, fn) {
    if (!mod || (Math.abs(mod.dx) < 0.05 && Math.abs(mod.dy) < 0.05 && Math.abs(mod.rot) < 0.001 && Math.abs(mod.scale - 1) < 0.001)) {
      fn();
      return;
    }
    targetCtx.save();
    targetCtx.translate(glyph.cx + mod.dx, glyph.cy + mod.dy);
    if (mod.rot) targetCtx.rotate(mod.rot);
    if (mod.scale !== 1) targetCtx.scale(mod.scale, mod.scale);
    targetCtx.translate(-glyph.cx, -glyph.cy);
    fn();
    targetCtx.restore();
  }

  const glowMaskCache = new WeakMap();
  function getGlowMask(mask, color) {
    const rev = mask._glyphRev || 0;
    let entry = glowMaskCache.get(mask);
    if (!entry || entry._rev !== rev) {
      entry = { _rev: rev, tints: Object.create(null) };
      glowMaskCache.set(mask, entry);
    }
    if (!entry.tints[color]) entry.tints[color] = makeTintedMask(mask, color);
    return entry.tints[color];
  }

  function applyInnerGlowPass(ctx, plan, stage, mods) {
    if (!mods) return;
    const isLight = stage.polarity === 'light';
    const lowCost = isLowCostInkTier();
    const size = plan.size;
    const dpi = Math.min(2, Math.max(1, ctx.getTransform().a));
    ctx.save();
    for (let i = 0; i < plan.glyphs.length; i++) {
      const mod = mods[i];
      if (!mod || mod.glow < 0.025) continue;
      const glyph = plan.glyphs[i];
      if (glyph.isColorEmoji || !glyph.inkBounds) continue;
      const glowColor = isLight ? (mod.type === 'bright' || mod.type === 'beam' ? '#e88b20' : '#4a5c96') : mod.glowColor;
      const tint = getGlowMask(glyph.mask, glowColor);
      withGlyphMod(ctx, glyph, mod, () => {
        ctx.save();
        ctx.globalCompositeOperation = isLight ? 'multiply' : 'screen';
        if (!lowCost) {
          ctx.shadowColor = glowColor;
          ctx.shadowBlur = size * (isLight ? 0.12 : 0.24) * clamp(mod.glow) * dpi;
        }
        ctx.globalAlpha = clamp(mod.glow * (isLight ? 0.36 : (lowCost ? 0.52 : 0.80)));
        ctx.drawImage(tint, glyph.left, glyph.top, glyph.box, glyph.box);
        if (!isLight && !lowCost && mod.glow > 0.45) {
          // Crisp hot inner highlight for "亮" flash peak
          ctx.shadowBlur = size * 0.09 * dpi;
          ctx.globalAlpha = clamp((mod.glow - 0.34) * 0.90);
          ctx.drawImage(tint, glyph.left, glyph.top, glyph.box, glyph.box);
        }
        ctx.restore();
      });
    }
    ctx.restore();
  }

  // ═══════════════════════════════════════════════════════════════════════════
  // 1. SILK ENGINE (织绸流韵) — cyber, cosmic, matrix, plasma, neon, inferno
  // ═══════════════════════════════════════════════════════════════════════════
  function drawSilk(ctx, frame, plan, stage, mode, timing, mods) {
    const variant = stage.inkVariant || 'silk';
    const baked = ensureCache(plan, () =>
      bakeInkGlyphs(plan, glyph => ({
        plate: makeInkedPlate(glyph, stage, 'silk'),
        rim: makeTintedMask(glyph.mask, stage.ink?.rim || '#ffffff'),
        rimB: stage.ink?.rimB ? makeTintedMask(glyph.mask, stage.ink.rimB) : null,
        etch: stage.ink?.etch ? makeEtchHalo(glyph.mask, stage.ink.etch, Math.max(1.2, glyph.mask.width * 0.009)) : null,
      }))
    );
    if (plan.warming) return;

    const { enters, leaves, telemetry } = timing;
    const rect = prepareStrip(ctx, plan);
    const gf = (stage.engine === 'gradflow' && window.focusGradFlow?.getState?.()) || { time: frame.t, time2: frame.t * 0.6 };
    const bands = 12;
    const size = plan.size;
    const isWave = variant === 'wave';
    const isNeon = variant === 'neon';

    for (let i = 0; i < plan.glyphs.length; i++) {
      const enter = enters[i], leave = leaves[i];
      if (enter <= 0 || leave >= 1 || !baked[i]) continue;
      const glyph = plan.glyphs[i];
      const { plate, rim, rimB, etch } = baked[i];
      const { left, top, box } = glyph;

      withGlyphMod(stripCtx, glyph, mods?.[i], () => {
        if (enter >= 1 && leave <= 0) {
          if (etch) {
            stripCtx.globalAlpha = 0.55;
            stripCtx.drawImage(etch, left, top + size * 0.008, box, box);
          }
          if (isNeon && rimB) {
            const edgeShift = Math.max(1.0, size * 0.015);
            stripCtx.save();
            stripCtx.globalCompositeOperation = 'screen';
            stripCtx.globalAlpha = 0.42 * (1 - glyph.nx * 0.65);
            stripCtx.drawImage(rim, left - edgeShift, top - edgeShift * 0.4, box, box);
            stripCtx.globalAlpha = 0.42 * (0.35 + glyph.nx * 0.65);
            stripCtx.drawImage(rimB, left + edgeShift, top + edgeShift * 0.4, box, box);
            stripCtx.restore();
          }
          stripCtx.globalAlpha = 1;
          stripCtx.drawImage(plate, left, top, box, box);
          return;
        }

        const pw = plate.width, ph = plate.height;
        for (let b = 0; b < bands; b++) {
          const u = (b + 0.5) / bands;
          const phase = gf.time2 * 0.7 + i * 0.9 + u * 4.2;
          const waveDelay = isWave ? Math.abs(u - 0.5) * 0.28 : u * 0.22;
          const arrive = easeOutExp((enter - waveDelay) / Math.max(0.2, 1 - waveDelay));
          const depart = smooth((leave - (1 - u) * 0.20) / 0.80);
          const loose = 1 - arrive;
          const alpha = smooth(arrive * 1.48) * (1 - depart);
          if (alpha < 0.004) continue;

          const sy = Math.round((ph * b) / bands);
          const sh = Math.round((ph * (b + 1)) / bands) - sy;
          const dyStrip = top + (box * sy) / ph;
          const dhStrip = (box * sh) / ph + 0.35;

          const driftX = (loose * loose * -0.44 + depart * 0.36) * size * (0.65 + 0.55 * Math.sin(phase)) * (frame.isLive ? .26 : 1);
          const driftY = isWave
            ? (loose * 0.26 - depart * 0.22) * size * Math.cos(phase * 1.1)
            : (loose * 0.16 - depart * 0.14) * size * (u - 0.5 + 0.35 * Math.sin(phase));

          const glint = Math.sin(Math.PI * arrive) * (1 - depart) * 0.36;
          if (glint > 0.02 && stage.polarity !== 'light') {
            stripCtx.save();
            stripCtx.globalCompositeOperation = 'screen';
            stripCtx.globalAlpha = glint;
            stripCtx.drawImage(isNeon && glyph.nx > 0.5 && rimB ? rimB : rim, 0, sy, pw, sh, left + driftX * 1.24, dyStrip + driftY, box, dhStrip);
            stripCtx.restore();
          }
          stripCtx.globalAlpha = alpha;
          stripCtx.drawImage(plate, 0, sy, pw, sh, left + driftX, dyStrip + driftY, box, dhStrip);
        }
        stripCtx.globalAlpha = 1;
      });
    }

    const refract = (stage.refractAlpha || .20) * (frame.isLive && mode === 'letters' && frame.wordCues ? .62 : 1);
    flushStripWithShadow(ctx, { ...frame, size }, stage, rect, refract, size * .04, 1.05);
    return telemetry;
  }

  // ═══════════════════════════════════════════════════════════════════════════
  // 2. VELVET STARDUST ENGINE (丝绒星尘细粒) — gold, andromeda, sahara + mix-in
  // ═══════════════════════════════════════════════════════════════════════════
  function buildDustGlyph(glyph, size, idx, stage, dustColors) {
    const { mask, box } = glyph;
    const pixels = mask.getContext('2d').getImageData(0, 0, mask.width, mask.height).data;
    const scale = mask.width / box;
    const inside = (x, y) => {
      const px = Math.floor(x * scale), py = Math.floor(y * scale);
      if (px < 0 || py < 0 || px >= mask.width || py >= mask.height) return false;
      return pixels[(py * mask.width + px) * 4 + 3] > 80;
    };
    const rand = randomFrom(4177 + idx * 137 + glyph.char.codePointAt(0) * 13);
    const marks = [];
    // Finer velvet grain density eliminates noisy speckled chunks on large 8-char headlines!
    const step = Math.max(0.60, Math.min(1.92, size / 54));

    for (let y = step * 0.5; y < box; y += step) {
      for (let x = step * 0.5; x < box; x += step) {
        const px = x + (rand() - 0.5) * step * 0.92;
        const py = y + (rand() - 0.5) * step * 0.92;
        if (!inside(px, py)) continue;
        const clump = Math.sin((px / step) * 0.85 + Math.sin((py / step) * 0.62)) * Math.cos((py / step) * 0.85);
        if (rand() < 0.012 + 0.042 * Math.max(0, clump)) continue;
        const radius = step * (0.46 + 0.28 * rand() + 0.05 * clump);
        const light = rand();
        const tone = light > 0.94 ? 5 : light > 0.64 ? 4 : light > 0.34 ? 3 : light > 0.14 ? 2 : light > 0.04 ? 1 : 0;
        const cohort = (marks.length * 3) % 10;
        const jitter = rand();
        const arrive = cohort < 3 ? 0.25 + jitter * 0.12 : cohort < 6 ? 0.38 + jitter * 0.18 : 0.72 + jitter * 0.26;
        marks.push({
          x: px, y: py,
          len: radius * (1.12 + rand() * 0.26),
          tilt: stage.inkVariant === 'sand' ? -0.06 : -0.20,
          r: radius,
          tone,
          arrive,
          phase: rand() * TAU,
          delay: rand() * 0.12,
          range: 0.45 + rand() * 1.18,
          stream: rand() * 2 - 1,
        });
      }
    }

    const still = makeCanvas(box * 2, box * 2);
    const g = still.getContext('2d');
    g.scale(still.width / box, still.height / box);
    // Subtle translucent atmospheric starlight veil beneath grains keeps complex strokes smooth and velvet-rich
    if (stage.ink?.core) {
      const coreTint = makeTintedMask(mask, stage.ink.core);
      g.drawImage(coreTint, 0, 0, box, box);
      coreTint.width = coreTint.height = 0;
    }
    for (const p of marks) {
      g.fillStyle = dustColors[p.tone];
      g.beginPath();
      g.ellipse(p.x, p.y, p.len, p.r, p.tilt, 0, TAU);
      g.fill();
    }
    return { marks, still };
  }

  function drawStardust(ctx, frame, plan, stage, mode, timing, mods) {
    if (stage.id === 'gold') return window.focusGold.drawInk(ctx, frame, plan, mode, timing, mods, withGlyphMod);
    // Album-tinted scenes carry reading ink without a separate dust palette.
    // Match that contrast for both the still strokes and the airborne grains.
    const stops = stage.ink?.stops;
    const dustColors = stage.ink?.dust || (stops?.length >= 3
      ? [stops[2], stops[2], stops[1], stops[1], stops[0], stops[0]]
      : ['#bfb6a7', '#d2cabd', '#e3ddd2', '#efe9df', '#f7f3eb', '#dbc69e']);
    const baked = ensureCache(plan, () =>
      bakeInkGlyphs(plan, (g, i) => buildDustGlyph(g, plan.size, i, stage, dustColors))
    );
    if (plan.warming) return;

    const { enters, leaves, telemetry } = timing;
    const { w, h } = frame;
    const size = plan.size;
    const portrait = h > w;
    const variant = stage.inkVariant;
    const isLight = stage.polarity === 'light';
    const rim = stage.ink?.rim || '#ffeed6';

    ctx.save();
    for (let i = 0; i < plan.glyphs.length; i++) {
      const progress = enters[i], exit = leaves[i];
      if (progress <= 0 || exit >= 1 || !baked[i]) continue;
      const glyph = plan.glyphs[i];
      const mat = baked[i];

      withGlyphMod(ctx, glyph, mods?.[i], () => {
        if (progress >= 1 && exit <= 0) {
          ctx.save();
          if (stage.id !== 'gold' && !isLowCostInkTier()) {
            ctx.shadowColor = stage.ink?.shadow || 'rgba(6,8,18,.64)';
            ctx.shadowBlur = Math.max(2, size * 0.048);
            ctx.shadowOffsetY = Math.max(1, size * 0.018);
          }
          ctx.globalAlpha = 1;
          ctx.drawImage(mat.still, glyph.left, glyph.top, glyph.box, glyph.box);
          ctx.restore();

          if (!frame.reduced && !isLight) {
            const stride = variant === 'nebula' ? 31 : 35;
            for (let j = i % 7; j < mat.marks.length; j += stride) {
              const p = mat.marks[j];
              ctx.globalAlpha = 0.20 * Math.pow(0.5 + 0.5 * Math.sin(frame.t * 0.95 + p.phase), 3);
              ctx.fillStyle = (variant === 'nebula' && j % 2 === 0) ? '#c9c4ff' : rim;
              ctx.fillRect(glyph.left + p.x - p.r, glyph.top + p.y - p.r, p.r * 1.75, p.r * 1.25);
            }
          }
          return;
        }

        const px = glyph.cx / Math.max(w, 1);
        for (const p of mat.marks) {
          const gather = 1 - smooth((progress - p.delay) / (p.arrive - p.delay));
          const release = smooth((exit - p.delay * 0.55) / (1 - p.delay * 0.55));
          const s = gather + release;
          if (s >= 0.997) continue;
          const airborne = 1 - smooth((s - 0.30) / 0.70);
          const alpha = release > 0 ? airborne : airborne * (0.29 + 0.71 * (1 - smooth(s / 0.17)));
          const dir = release > 0 ? 1 : -1;

          let dx, dy;
          if (variant === 'nebula') {
            const travel = Math.min(w * (portrait ? 0.36 : 0.22), size * 3.9);
            const along = dir * s * travel * p.range;
            dx = along * 0.86 + Math.sin(p.phase + s * 3.8) * s * size * 0.30;
            dy = -along * 0.44 + Math.cos(p.phase + s * 4.2) * s * size * 0.44 + p.stream * size * 0.42 * s;
          } else if (variant === 'sand') {
            const travel = Math.min(w * 0.26, size * 4.1);
            dx = (dir > 0 ? 1 : -0.92) * s * travel * p.range;
            dy = (dir > 0 ? -0.32 : 0.48) * s * size * p.range + Math.sin(s * 5.0 + p.phase) * s * size * 0.24 + p.stream * size * 0.20 * s;
          } else {
            const lane = 0.23 + 0.20 * Math.sin((px + (dir < 0 ? 0.12 : -0.04)) * 4.4);
            const travel = Math.min(w * (portrait ? 0.38 : 0.20), size * 3.7);
            dx = dir * s * travel * p.range + Math.sin(p.phase + s * 3.3) * s * size * 0.22;
            dy = (lane * h - plan.centerY) * s * (0.70 + 0.14 * p.range)
              + Math.sin(s * 4.9 + p.phase) * s * size * 0.42
              + p.stream * size * 0.38 * s;
            if (dir > 0) dy = -dy + size * s * 0.22;
          }

          ctx.globalAlpha = alpha;
          ctx.fillStyle = dustColors[p.tone];
          ctx.beginPath();
          ctx.ellipse(glyph.left + p.x + dx, glyph.top + p.y + dy, p.len * (1 + s * 0.65), p.r, p.tilt, 0, TAU);
          ctx.fill();
        }
      });
    }
    ctx.restore();
    return telemetry;
  }

  // ═══════════════════════════════════════════════════════════════════════════
  // 3. MIST / SMOKE / HORIZON ENGINE (雾凝烟散) — mist, mystic, mono, dream, twilight
  // ═══════════════════════════════════════════════════════════════════════════
  // A wisp rises from a real top edge, not a second image of the character.
  // Pick a different stroke for each glyph as its mask is baked.
  function strokeTip(alpha, n, seed) {
    const target = n * (.5 + .19 * Math.sin(seed));
    let best = Infinity, tip = null;
    for (let y = 0; y < Math.min(n, best); y++) {
      for (let x = 0; x < n; x++) {
        if (alpha[(y * n + x) * 4 + 3] < 140) continue;
        const score = y + .58 * Math.abs(x - target);
        if (score < best) {
          best = score;
          tip = { x: x / n, y: y / n };
        }
      }
    }
    return tip;
  }

  // Six turbulent columns share one small surface across the entire line.
  // Sample at rising coordinates so density travels up through the eddies.
  // The standing wisps are driven by the scene clock.
  let vapor = null;
  const plumeSide = 64;
  function createVapor() {
    const canvas = makeCanvas(6 * plumeSide, plumeSide);
    const ctx = canvas.getContext('2d');
    const pixels = ctx.createImageData(canvas.width, canvas.height);
    const rand = randomFrom(29367);
    const values = Float32Array.from({ length: 128 * 128 }, () => rand() - .5);
    function noise(x, y, wrapX = 127, wrapY = 127) {
      const col = Math.floor(x), row = Math.floor(y);
      const u = smooth(x - col), v = smooth(y - row);
      const a = col & wrapX, b = (col + 1) & wrapX;
      const c = (row & wrapY) << 7, d = ((row + 1) & wrapY) << 7;
      return (1-v) * (values[c+a] * (1-u) + values[c+b] * u)
        + v * (values[d+a] * (1-u) + values[d+b] * u);
    }
    return { canvas, ctx, pixels, noise, time: -1, current: null };
  }

  function smokePlumes(t) {
    vapor ??= createVapor();
    const { canvas, ctx, pixels, noise } = vapor;
    if (Math.abs(t - vapor.time) < 1 / 32) return canvas;
    vapor.time = t;
    const data = pixels.data;
    let i = 0;
    for (let y = 0; y < plumeSide; y++) {
      const h = 1 - (y + .5) / plumeSide;
      const lift = h - t * .36;
      const fade = smooth(h * 9) * (1 - smooth((h - .13) / .87));
      for (let x = 0; x < canvas.width; x++) {
        const u = (x + .5) / plumeSide;
        const local = u - Math.floor(u) - .5;
        const bend = noise(u * 2.3, lift * 3.7);
        const twist = noise(u * 4.8 + bend * 1.9, lift * 5.2 + t * .19);
        const curl = noise(u * 7.5 + twist * 2.4, lift * 7.1 + bend * 2.6);
        const w = local + (.03 + h * .62) * (bend + .47 * twist + .26 * curl);
        const core = w / (.108 + .30 * h);
        const fringe = noise(u * 14 + 4 * curl, lift * 11 + 3 * twist);
        const fold = smooth(.53 + 1.5 * curl + .62 * twist + .39 * fringe);
        const density = Math.exp(-core * core) * (.14 + .86 * fold);
        const a = fade * density * (1 - smooth((Math.abs(local) - .31) / .18));
        data[i++] = 255;
        data[i++] = 255;
        data[i++] = 255;
        data[i++] = Math.round(255 * a);
      }
    }
    ctx.putImageData(pixels, 0, 0);
    return canvas;
  }

  function drawWisp(ctx, plumes, glyph, tip, frame, size, t, enter, leave) {
    const seed = glyph.index * 13.7 + glyph.char.codePointAt(0);
    // A single breeze crosses the line. Its crest follows the phrase,
    // so only a small part of the lettering is shedding vapour at once.
    const wave = Math.cos(t * 1.28 - glyph.nx * 15 + .38 * Math.sin(seed));
    const breath = smooth((wave + .51) * .69);
    const release = smooth(leave);
    const open = smooth(enter);
    const height = size * (frame.verse ? .61 : .98) * (.49 + .55 * breath + .24 * release);
    const width = size * (1.70 + .47 * breath + .20 * Math.sin(seed));
    const x = glyph.left + tip.x * glyph.box;
    const y = glyph.top + tip.y * glyph.box + size * (.105 - .16 * release);
    const column = (glyph.index * 5 + Math.floor(glyph.index / 7) * 3) % 6;
    ctx.save();
    ctx.globalCompositeOperation = 'destination-over';
    const drift = .46 + .22 * Math.sin(.76 * t + glyph.nx * 4);
    ctx.transform(1, 0, -drift, 1, x, y);
    const intensity = .13 + .43 * breath + .22 * Math.sin(Math.PI * enter);
    ctx.globalAlpha = open * (1 - release) * intensity * (frame.verse ? .78 : 1);
    ctx.drawImage(plumes, column * plumeSide, 0, plumeSide, plumeSide, -width / 2, -height, width, height);
    ctx.restore();
  }
  // A single tile of wind and density, sampled in screen space with the
  // media clock. Neighbouring strokes and the two lines share every eddy.
  function smokeCurrent(noise) {
    const field = new Float32Array(256 * 128 * 3);
    for (let j = 0, i = 0; j < 128; j++) {
      for (let k = 0; k < 256; k++) {
        const u = k / 32, v = j / 32;
        const bank = noise(u, v, 7, 3);
        const roll = noise(u * 2 + bank * 1.8 + 3, v * 2 - bank, 15, 7);
        const curl = noise(u * 4 + roll * 2.1, v * 4 + bank * 2.6, 31, 15);
        const veil = noise(u * 8 + v * 4 + curl * 1.5, v * 8 + roll * 2, 15, 31);
        field[i++] = .66 * bank + .31 * roll + .13 * curl;
        field[i++] = .56 * roll - .43 * bank + .21 * curl;
        field[i++] = smooth(.49 + .67 * roll + .98 * curl + .52 * veil);
      }
    }
    return field;
  }

  // A small, independent coverage map survives recycling of the live glyphs.
  function smokeSurface(glyphs, size, mods, resolution) {
    const x = Math.min(...glyphs.map(g => g.inkBounds.left)) - size * .68;
    const y = Math.min(...glyphs.map(g => g.inkBounds.top)) - size * .68;
    const width = Math.max(...glyphs.map(g => g.inkBounds.right)) + size * .68 - x;
    const height = Math.max(...glyphs.map(g => g.inkBounds.bottom)) + size * .68 - y;
    const scale = Math.min(resolution / size, Math.sqrt(65000 / (width * height)));
    const canvas = makeCanvas(width * scale, height * scale);
    const g = canvas.getContext('2d', { willReadFrequently: true });
    const cols = canvas.width, rows = canvas.height;
    g.setTransform(scale, 0, 0, scale, -x * scale, -y * scale);
    for (const glyph of glyphs) {
      withGlyphMod(g, glyph, mods?.[glyph.index], () =>
        g.drawImage(glyph.mask, glyph.left, glyph.top, glyph.box, glyph.box));
    }
    const mask = g.getImageData(0, 0, cols, rows).data;
    g.setTransform(1, 0, 0, 1, 0, 0);
    g.filter = 'blur(' + Math.max(1, size * scale * .158) + 'px)';
    g.globalCompositeOperation = 'copy';
    g.drawImage(canvas, 0, 0);
    g.filter = 'none';
    const fog = g.getImageData(0, 0, cols, rows).data;
    const pixels = g.createImageData(cols, rows);
    return { canvas, g, mask, fog, pixels, x, y, size, scale };
  }

  function sampleOpacity(data, a, b, dx, dy) {
    return (1-dy) * (data[a] * (1-dx) + data[a+4] * dx)
      + dy * (data[b] * (1-dx) + data[b+4] * dx);
  }

  // Trace the flowing density back to the sharp and diffuse stroke masks.
  // The leading edge unravels first. Gathering uses the same flow going
  // forward in time, with the strokes drawing the fog back to their centres.
  function flowInk(ctx, s, frame, phase, rise, drift, dye) {
    const { canvas, g, mask, fog, pixels, size, scale } = s;
    const w = canvas.width, h = canvas.height, unit = scale * size;
    const field = vapor.current ??= smokeCurrent(vapor.noise);
    const t = frame.smoke.position;
    const freq = 32 / Math.max(26, frame.h * .092);
    const step = freq / scale;
    const x0 = (s.x + drift) * freq - t * 12;
    const y0 = (s.y - rise) * freq + t * 15;
    const scatter = smooth((phase - .18) / .82);
    const r = 225 + 30 * dye[0], green = 225 + 30 * dye[1], blue = 225 + 30 * dye[2];
    for (let j = 0, i = 0; j < h; j++) {
      const fy = y0 + j * step;
      const row = Math.floor(fy), v = fy - row;
      const top = (row & 127) * 256, bottom = ((row + 1) & 127) * 256;
      for (let k = 0; k < w; k++, i += 4) {
        const fx = x0 + k * step;
        const col = Math.floor(fx), u = fx - col;
        const x = col & 255, next = (col + 1) & 255;
        const a = (top+x)*3, b = (top+next)*3, c = (bottom+x)*3, d = (bottom+next)*3;
        const aa = (1-v)*(1-u), ab = (1-v)*u, ac = v*(1-u), ad = v*u;
        const wind = aa*field[a] + ab*field[b] + ac*field[c] + ad*field[d];
        const roll = aa*field[a+1] + ab*field[b+1] + ac*field[c+1] + ad*field[d+1];
        const density = aa*field[a+2] + ab*field[b+2] + ac*field[c+2] + ad*field[d+2];
        const loose = smooth((phase - .14 + .38 * wind + .18 * roll + .32 * (.5-j/h)) / .79);
        const bend = unit * (.08 * scatter + .85 * loose);
        const sx = k + wind * bend + (j-h*.5) * .24 * scatter;
        const sy = j + roll * bend * .72;
        if (sx < 0 || sy < 0 || sx >= w-1 || sy >= h-1) {
          pixels.data[i+3] = 0;
          continue;
        }
        const ix = sx | 0, iy = sy | 0;
        const o = (iy*w + ix)*4 + 3, p = o + w*4;
        const ink = sampleOpacity(mask, o, p, sx-ix, sy-iy);
        const mist = sampleOpacity(fog, o, p, sx-ix, sy-iy);
        // Compress bright knots where several thick strokes feed one wisp.
        const cloud = mist / (1 + mist / 116) * (.36 + 2.02 * density);
        const vaporized = loose * (1.55 - .55 * loose);
        pixels.data[i] = r;
        pixels.data[i+1] = green;
        pixels.data[i+2] = blue;
        pixels.data[i+3] = ink * (1-vaporized) + cloud * vaporized;
      }
    }
    g.putImageData(pixels, 0, 0);
    ctx.save();
    ctx.translate(s.x + drift, s.y - rise);
    ctx.drawImage(canvas, 0, 0, w / scale, h / scale);
    ctx.restore();
  }

  let departingSmoke = null;
  function shedInk(frame, plan, timing, mods, light) {
    const { lines, position, track } = frame.smoke;
    const { starts, release } = timing;
    const line = lines[frame.index], next = lines[frame.index + 1];
    const end = Math.min(next.start, line.end);
    const left = end - position;
    if (left > release + .08 || left < 0 || !release) return false;
    const old = departingSmoke;
    if (old && old.start === line.start && old.text === line.text && old.track === track &&
        old.end === end && old.w === frame.w && old.h === frame.h && old.type === frame.lyricType &&
        old.stack === Boolean(frame.verse)) return true;
    const glyphs = plan.glyphs.filter(g => g.inkBounds && !g.isColorEmoji && starts[g.index] < end - line.start);
    if (!glyphs.length) return false;
    const stack = Boolean(frame.verse);
    const duration = Math.min(stack ? .84 : 1.24, next.start - end + next.duration * .60);
    departingSmoke = { ...smokeSurface(glyphs, plan.size, mods, 46), end, duration, release,
      w: frame.w, h: frame.h, type: frame.lyricType, stack, track, index: frame.index,
      start: line.start, text: line.text, last: position, dye: light.colors?.[0] || [.12,.29,1] };
    return true;
  }

  function drawSmokeExit(ctx, frame) {
    const s = departingSmoke;
    if (!s) return false;
    const cue = frame.smoke;
    const line = cue?.lines[s.index];
    const now = cue?.position;
    if (!line || cue.track !== s.track || line.start !== s.start || line.text !== s.text ||
        cue.multi !== s.stack || frame.w !== s.w || frame.h !== s.h || frame.lyricType !== s.type ||
        now < s.last - .045 || now - s.last > .45 || now >= s.end + s.duration ||
        (frame.paused && frame.isLive && frame.age === 0) || isLowCostInkTier()) {
      departingSmoke = null;
      return false;
    }
    s.last = now;
    const elapsed = now - s.end + s.release;
    if (elapsed <= 0) return false;
    const leaving = clamp(elapsed / s.release);
    const tail = clamp((now - s.end) / s.duration);
    const age = elapsed / (s.duration + s.release);
    const rise = s.size * (s.stack ? .82 : 1.38) * age * smooth((age - .085) * 2.45);
    ctx.save();
    ctx.globalCompositeOperation = 'destination-over';
    ctx.globalAlpha = (s.stack ? .55 : .95) * smooth(leaving / .30)
      * (1 - .24 * smooth(leaving)) * (1 - smooth(tail));
    flowInk(ctx, s, frame, .94 * leaving + .24 * tail, rise, rise * .46, s.dye);
    ctx.restore();
    return true;
  }

  function bakeMistGlyph(glyph, stage, seed) {
    const levels = 8;
    const n = glyph.mask.width;
    const alpha = glyph.mask.getContext('2d').getImageData(0, 0, n, n).data;
    const plate = makeCanvas(n, n), g = plate.getContext('2d');
    const ink = g.createImageData(n, n);
    const bands = new Uint8Array(n * n);
    const rand = randomFrom(seed);
    const baseRgb = hexToRgb(stage.ink?.stops?.[1] || '#dad9d3');
    const isLight = stage.polarity === 'light';
    const isHorizon = stage.inkVariant === 'horizon';
    const isMono = stage.inkVariant === 'mono';
    const smoke = stage.inkVariant === 'billow';

    for (let y = 0; y < n; y++) {
      for (let x = 0; x < n; x++) {
        const o = (y * n + x) * 4;
        if (!alpha[o + 3]) continue;
        const u = (x / n - 0.16) / 0.68;
        const v = (y / n - 0.11) / 0.66;
        const r = rand();
        const fog = window.focusMist?.billow
          ? window.focusMist.billow(u * 2.7 + (seed % 9) * 0.6, v * 2.6 - (seed % 11) * 0.4, 33)
          : 0.5 + 0.25 * Math.sin(u * 5 + v * 4);
        const field = isHorizon
          ? 0.85 - v * 0.62 + (fog - 0.45) * 0.55
          : 0.18 + 0.49 * u - 0.14 * v + 0.91 * (fog - 0.42);
        const inkWave = isMono ? (fog - 0.45) * 86 : (fog - 0.46) * 62;
        const delta = smoke ? (fog - .5) * 76 + (1 - v) * 9
          : (isLight ? -1 : 1) * (inkWave + (r - 0.5) * 8 + (1 - v) * 4);
        const grainAlpha = isLight
          ? (0.88 + 0.12 * smooth((fog - 0.25) * 4))
          : (0.78 + 0.22 * smooth((fog - 0.29) * 4));
        const band = Math.min(levels - 1, Math.floor(clamp(field) * levels));
        bands[y * n + x] = band;
        for (let ch = 0; ch < 3; ch++) {
          const val = clamp(baseRgb[ch] + delta, 0, 255);
          ink.data[o + ch] = val;
        }
        ink.data[o + 3] = alpha[o + 3] * (smoke ? 1 : grainAlpha);
      }
    }
    g.putImageData(ink, 0, 0);
    const layers = window.focusInkLayers.bake(ink, bands, levels, true);

    // Bottom-up twilight horizon rim highlight for twilight stage
    let horizonRim = null;
    if (isHorizon) {
      horizonRim = makeCanvas(n, n);
      const hg = horizonRim.getContext('2d');
      hg.drawImage(glyph.mask, 0, 0);
      hg.globalCompositeOperation = 'destination-out';
      hg.drawImage(glyph.mask, 0, -Math.max(1.4, n * 0.015));
      hg.globalCompositeOperation = 'source-in';
      hg.fillStyle = stage.ink?.rim || '#d9ccff';
      hg.fillRect(0, 0, n, n);
    }

    const tip = smoke ? strokeTip(alpha, n, seed) : null;
    return { plate, layers, horizonRim, tip };
  }

  const stampLayer = window.focusInkLayers.stamp;

  function gatheringMask(glyph, plan) {
    // Bound total work for long lines, even if every letter enters at once.
    return smokeSurface([glyph], plan.size, null, Math.min(42, Math.sqrt(14500 / plan.glyphs.length)));
  }

  function drawMist(ctx, frame, plan, stage, mode, timing, mods) {
    const smoke = stage.inkVariant === 'billow';
    const warm = smoke && plan.warming && frame.smoke && !isLowCostInkTier();
    const baked = ensureCache(plan, () => bakeInkGlyphs(plan, g => {
      const atlas = bakeMistGlyph(g, stage, g.char.codePointAt(0));
      if (warm) atlas.gather = gatheringMask(g, plan);
      return atlas;
    }));
    if (plan.warming) return;

    const { enters, leaves, telemetry } = timing;
    const t = frame.reduced ? 0 : frame.t;
    const breeze = window.focusMist?.wind ? window.focusMist.wind(t) : { x: -Math.cos(t * 0.1), y: Math.cos(t * 0.08) * 0.6 };
    const drift = breeze.x * 0.42 - 0.72;
    const size = plan.size;
    const isLight = stage.polarity === 'light';
    const isHorizon = stage.inkVariant === 'horizon';
    const dest = ctx;
    const rect = smoke ? prepareStrip(ctx, plan) : null;
    const light = smoke ? ribbonLight(stage, frame) : null;
    const plumes = smoke && !frame.reduced && !isLowCostInkTier() ? smokePlumes(light.ribbonTime) : null;
    const shedding = plumes && timing.shed && shedInk(frame, plan, timing, mods, light);
    if (smoke) ctx = stripCtx;

    ctx.save();
    for (let i = 0; i < plan.glyphs.length; i++) {
      const p = enters[i], retired = leaves[i];
      if (p <= 0 || retired >= 1 || !baked[i]) continue;
      const glyph = plan.glyphs[i];
      const atlas = baked[i];
      const levels = atlas.layers.length;
      const seed = glyph.char.codePointAt(0) % 19;

      withGlyphMod(ctx, glyph, mods?.[i], () => {
        if (plumes && atlas.tip) drawWisp(ctx, plumes, glyph, atlas.tip, frame, size, light.ribbonTime, p, retired);
        if (shedding && retired > 0) {
          stampLayer(ctx, atlas.plate, glyph, 0, 0, 1 - smooth((retired - .12) / .36));
          return;
        }
        if (plumes && frame.smoke && p < 1 && retired <= 0) {
          // No readable ink before a word starts. First a soft pocket of the
          // surrounding smoke, then fine edges, finally the native-DPI face.
          const focus = smooth((p - .65) / .34);
          // Let one soft front travel across an untimed line. Only the
          // density varies across it, never the onset of a timed word.
          const front = mode === 'line' ? .18 * (glyph.nx - .5) * (4 * p * (1 - p)) : 0;
          const phase = 1 - p + front;
          const drift = size * smooth((phase - .43) / .57);
          const pool = atlas.gather ??= gatheringMask(glyph, plan);
          ctx.save();
          ctx.globalAlpha = smooth(p / .54) * (1 - focus);
          flowInk(ctx, pool, frame, phase, .22 * drift, -.08 * drift, light.colors?.[0] || [.12,.29,1]);
          // Both masks represent the same ink. Sum their complementary
          // weights so a half-formed stroke never dims as the plate takes over.
          ctx.globalCompositeOperation = 'lighter';
          stampLayer(ctx, atlas.plate, glyph, 0, 0, focus);
          ctx.restore();
          return;
        }
        if (p >= 1 && retired <= 0) {
          ctx.save();
          if (!smoke && stage.id !== 'mist' && !isLowCostInkTier()) {
            ctx.shadowColor = stage.ink?.shadow || (isLight ? 'rgba(255,250,248,.6)' : 'rgba(6,8,20,.70)');
            ctx.shadowBlur = Math.max(2, size * 0.044);
            ctx.shadowOffsetY = Math.max(1, size * 0.018);
          }
          stampLayer(ctx, atlas.plate, glyph, 0, 0, 1);
          ctx.restore();

          // Twilight: live bottom-up lilac rim glow reflected from the glowing horizon beneath!
          if (isHorizon && atlas.horizonRim) {
            ctx.save();
            ctx.globalCompositeOperation = 'screen';
            const pulse = 0.52 + 0.22 * Math.sin(t * 0.9 + glyph.nx * 3.4);
            stampLayer(ctx, atlas.horizonRim, glyph, 0, size * 0.006, pulse);
            ctx.restore();
          }

          const bank = 3.0 + 2.7 * Math.sin(t * 0.26 + glyph.nx * 4.2);
          ctx.save();
          ctx.globalCompositeOperation = isLight ? 'multiply' : 'screen';
          for (let k = 0; k < levels; k++) {
            const sheen = (isLight ? 0.08 : 0.15) * Math.exp(-Math.pow((k - bank) / 1.65, 2));
            if (sheen > 0.008) stampLayer(ctx, atlas.layers[k].c, glyph, 0, 0, sheen);
          }
          ctx.restore();
          return;
        }

        for (let k = 0; k < levels; k++) {
          const layer = atlas.layers[k], s = k / (levels - 1);
          if (retired > 0) {
            const evap = smooth((retired - 0.21 * s) / (0.79 + 0.005 * s));
            stampLayer(ctx, layer.c, glyph, 0, 0, Math.pow(1 - evap, 1.35));
            const haze = Math.sin(Math.PI * evap) * (isLight ? 0.55 : 0.80) * (1 - 0.38 * evap);
            const vx = smoke ? size * (.10 + .11 * Math.sin(seed + 4 * s + t)) * evap
              : isHorizon ? (s - 0.5) * size * 0.18 * evap : -drift * size * 0.26 * evap;
            const vy = -size * (smoke ? .20 + .26 * s : .18 + .10 * s) * evap;
            stampLayer(ctx, layer.vapor, glyph, vx, vy, haze, 1 + 0.12 * evap);
            continue;
          }
          const open = smooth((p - 0.26 * s) / 0.74);
          const loose = 1 - open;
          const dx = smoke ? size * loose * (.12 * Math.sin(seed + 4 * s + t) - .08)
            : isHorizon ? size * (s - 0.5) * 0.16 * loose
            : size * drift * Math.pow(loose, 1.25) * (0.51 + 0.54 * s);
          const dy = smoke ? size * (.16 + .19 * s) * loose ** 1.4
            : isHorizon ? size * (0.34 + 0.22 * s) * Math.pow(loose, 1.2)
            : size * (breeze.y * 0.24 + 0.09 * Math.sin(seed + k * 1.6)) * loose;
          const fog = clamp(loose * 2.2);
          stampLayer(ctx, layer.cloud, glyph, dx * 1.22, dy * 1.08, open * fog * (isLight ? 0.95 : 1.28));
          stampLayer(ctx, layer.c, glyph, dx, dy, open * (1 - fog * 0.78));
        }
      });
    }
    ctx.restore();
    if (smoke) {
      flushStripWithShadow(dest, { ...frame, size }, stage, rect, 0, 0, .86,
        (g, r) => paintRibbonInk(g, r, plan, light, false));
    }
    return telemetry;
  }

  // ═══════════════════════════════════════════════════════════════════════════
  // 4. PRISM / OPTICAL GLASS ENGINE (折光玻璃)
  // ═══════════════════════════════════════════════════════════════════════════
  function ribbonLight(stage, frame) {
    return (stage.engine === 'gradflow' && window.focusGradFlow?.getState?.())
      || { ribbonTime: frame.reduced ? 0 : frame.t };
  }

  // Frosted core, white lip and a narrow inner shadow on the unlit side.
  // Derive both edges from the actual stroke once, at the mask's own DPI.
  function glassFace(mask) {
    const n = mask.width;
    const plate = makeCanvas(n, n);
    const g = plate.getContext('2d');
    const image = mask.getContext('2d').getImageData(0, 0, n, n);
    const a = image.data;
    const r = Math.max(1, Math.round(n * .012));
    const dx = Math.max(1, Math.round(r * .56));
    for (let y = 0; y < n; y++) {
      // One broad reflection across the face. It never follows the ribs.
      const depth = (y / n - .13) / .66;
      const facet = 8 + 28 * smooth(depth / .51) - 34 * smooth((depth - .44) / .18)
        + 17 * smooth((depth - .62) / .38);
      for (let x = 0; x < n; x++) {
        const i = (y * n + x) * 4;
        if (!a[i + 3]) continue;
        const lit = x < dx || y < r ? 1 : 1 - a[i + 3 - 4 * (r * n + dx)] / 255;
        const dim = x + dx >= n || y + r >= n ? 1 : 1 - a[i + 3 + 4 * (r * n + dx)] / 255;
        const shade = (facet + 62 * dim) * (1 - lit);
        a[i] = 255 - shade;
        a[i + 1] = 255 - shade * .90;
        a[i + 2] = 255 - shade * .75;
      }
    }
    g.putImageData(image, 0, 0);
    return plate;
  }

  function paintRibbonInk(g, rect, plan, light, glass) {
    const dye = light.colors?.[0] || [.12, .29, 1];
    const tint = alpha => 'rgb(' + dye.map(v => Math.round(v * 255)).join(' ') + ' / ' + alpha + ')';
    const { size } = plan;
    let row = -1;
    for (const glyph of plan.glyphs) {
      if (glyph.row === row || !glyph.inkBounds) continue;
      row = glyph.row;
      const y = glyph.cy;
      const grad = g.createLinearGradient(0, y - size * .5, 0, y + size * .5);
      if (glass) {
        grad.addColorStop(0, tint(.008));
        grad.addColorStop(.48, tint(.102));
        grad.addColorStop(.65, tint(.015));
        grad.addColorStop(1, tint(.142));
      } else {
        grad.addColorStop(0, 'rgba(255,255,255,.24)');
        grad.addColorStop(.50, tint(.075));
        grad.addColorStop(1, tint(.26));
      }
      g.fillStyle = grad;
      g.fillRect(rect.x, y - .55 * size, rect.width, size * 1.1);
    }
  }

  function drawPrism(ctx, frame, plan, stage, mode, timing, mods) {
    const variant = stage.inkVariant || 'caustics';

    const baked = ensureCache(plan, () => {
      const gfColors = window.focusCatalog.GRADFLOW_PRESETS[stage.gradflowPreset || stage.id];
      const c1 = gfColors ? `rgb(${gfColors.color1.r} ${gfColors.color1.g} ${gfColors.color1.b})` : '#ff5a1e';
      const c3 = gfColors ? `rgb(${gfColors.color3.r} ${gfColors.color3.g} ${gfColors.color3.b})` : '#78d2ff';
      const plateTag = ['fold', 'sea'].includes(variant) ? variant : 'bevel';
      return bakeInkGlyphs(plan, glyph => ({
        plate: variant === 'fluted' ? glassFace(glyph.mask) : makeInkedPlate(glyph, stage, plateTag),
        etch: stage.ink?.etch ? makeEtchHalo(glyph.mask, stage.ink.etch, Math.max(1.2, glyph.mask.width * 0.010)) : null,
        chanA: variant === 'prism' ? makeTintedMask(glyph.mask, c1) : null,
        chanB: variant === 'prism' ? makeTintedMask(glyph.mask, c3) : null,
      }));
    });
    if (plan.warming) return;

    const { enters, leaves, telemetry } = timing;
    const rect = prepareStrip(ctx, plan);
    const size = plan.size;
    const fluted = variant === 'fluted';

    for (let i = 0; i < plan.glyphs.length; i++) {
      const enter = enters[i], leave = leaves[i];
      if (enter <= 0 || leave >= 1 || !baked[i]) continue;
      const glyph = plan.glyphs[i];
      const { plate, etch, chanA, chanB } = baked[i];
      const { left, top, box } = glyph;

      withGlyphMod(stripCtx, glyph, mods?.[i], () => {
        if (enter >= 1 && leave <= 0) {
          if (etch) {
            stripCtx.globalAlpha = variant === 'caustics' ? 0.65 : 0.46;
            stripCtx.drawImage(etch, left, top + size * 0.008, box, box);
          }
          stripCtx.globalAlpha = 1;
          stripCtx.drawImage(plate, left, top, box, box);
          return;
        }

        if (variant === 'sea') {
          const arrival = smooth(enter);
          const departure = smooth(leave);
          stripCtx.globalAlpha = arrival * (1 - departure);
          stripCtx.drawImage(plate, left, top + size * (0.07 * (1 - arrival) - 0.06 * departure), box, box);
        } else if (fluted) {
          // One intact silhouette on entry, hold and release.
          stripCtx.globalAlpha = smooth(enter) * (1 - smooth(leave));
          stripCtx.drawImage(plate, left, top + (1 - easeOutCubic(enter)) * size * .045, box, box);
          stripCtx.globalAlpha = 1;
        } else if (variant === 'fold') {
          const cuts = [-0.55, 0.32, 0.68, 1.55];
          const slope = 0.68;
          for (let j = 0; j < 3; j++) {
            const arrive = easeOutCubic(enter * 1.2 - j * 0.10);
            const depart = smooth(leave * 1.2 - (2 - j) * 0.10);
            const open = 1 - arrive + depart;
            const alpha = smooth((1 - open) * 1.5);
            if (alpha < 0.005) continue;
            const side = j - 1;
            const dx = open * size * (side * 0.28 + 0.12);
            const dy = open * size * (-side * 0.20 + 0.08);
            stripCtx.save();
            stripCtx.translate(left + dx, top + dy);
            stripCtx.globalAlpha = alpha;
            stripCtx.beginPath();
            stripCtx.moveTo((cuts[j] - slope * 0.5) * box, 0);
            stripCtx.lineTo((cuts[j + 1] - slope * 0.5) * box, 0);
            stripCtx.lineTo((cuts[j + 1] + slope * 0.5) * box, box);
            stripCtx.lineTo((cuts[j] + slope * 0.5) * box, box);
            stripCtx.closePath();
            stripCtx.clip();
            stripCtx.drawImage(plate, 0, 0, box, box);
            stripCtx.restore();
          }
        } else if (variant === 'prism') {
          const arrive = easeOutExp(enter);
          const depart = smooth(leave);
          const disp = (1 - arrive) * 0.18 + depart * 0.22;
          const alpha = smooth(arrive * 1.45) * (1 - depart);
          if (alpha > 0.005) {
            const ox = size * disp * 0.75;
            const oy = size * disp * 0.55;
            stripCtx.save();
            stripCtx.globalCompositeOperation = 'screen';
            stripCtx.globalAlpha = alpha * Math.min(0.62, disp * 2.8);
            if (chanA) stripCtx.drawImage(chanA, left - ox, top - oy, box, box);
            if (chanB) stripCtx.drawImage(chanB, left + ox, top + oy, box, box);
            stripCtx.restore();
            stripCtx.globalAlpha = alpha;
            stripCtx.drawImage(plate, left, top + (1 - arrive - depart * 0.7) * size * 0.08, box, box);
          }
        } else {
          const tilt = Math.sin(i * 1.57 + 0.62) * 0.24;
          const cuts = [-0.4, 0.38, 0.65, 1.4];
          for (let j = 0; j < 3; j++) {
            const arrive = smooth(enter * 1.18 - Math.abs(j - 1) * 0.18);
            const depart = smooth(leave * 1.18 - (j === 1 ? 0.18 : 0));
            const open = 1 - arrive + depart;
            const alpha = smooth((1 - open) * 1.45);
            if (alpha < 0.004) continue;
            const side = j - 1;
            const dx = open * size * (side * 0.23 + 0.035 * Math.sin(i * 1.3));
            const dy = open * size * (side * tilt * 0.46 + (j === 1 ? 0.085 : -0.08));
            stripCtx.save();
            stripCtx.translate(left + dx, top + dy);
            stripCtx.globalAlpha = alpha;
            stripCtx.beginPath();
            stripCtx.moveTo((cuts[j] - tilt) * box, 0);
            stripCtx.lineTo((cuts[j + 1] - tilt) * box, 0);
            stripCtx.lineTo((cuts[j + 1] + tilt) * box, box);
            stripCtx.lineTo((cuts[j] + tilt) * box, box);
            stripCtx.closePath();
            stripCtx.clip();
            stripCtx.drawImage(plate, 0, 0, box, box);
            stripCtx.restore();
          }
        }
      });
    }

    const flutedOverlay = fluted
      ? (g, r) => paintRibbonInk(g, r, plan, ribbonLight(stage, frame), true) : null;
    const refractAmt = stage.refractAlpha ?? (variant === 'caustics' ? 0.24 : 0.20);
    const inset = variant === 'caustics' ? size * 0.075 : size * 0.04;
    const shadowScale = variant === 'sea' ? 0.55 : fluted || variant === 'caustics' ? 1.15 : 1;
    flushStripWithShadow(ctx, { ...frame, size }, stage, rect, refractAmt, inset, shadowScale, flutedOverlay);
    return telemetry;
  }

  // ═══════════════════════════════════════════════════════════════════════════
  // 5. CURTAIN / CATHEDRAL RAYS ENGINE (光帘垂瀑) — borealis, cathedral, dusk
  // ═══════════════════════════════════════════════════════════════════════════
  function drawCurtain(ctx, frame, plan, stage, mode, timing, mods) {
    const variant = stage.inkVariant || 'aurora';

    const baked = ensureCache(plan, () =>
      bakeInkGlyphs(plan, glyph => ({
        plate: makeInkedPlate(glyph, stage, variant === 'aurora' ? 'aurora' : 'silk'),
        glow: makeTintedMask(glyph.mask, stage.ink?.rim || '#ffe6bd'),
        etch: stage.ink?.etch ? makeEtchHalo(glyph.mask, stage.ink.etch, Math.max(1.1, glyph.mask.width * 0.0085)) : null,
      }))
    );
    if (plan.warming) return;

    const { enters, leaves, telemetry } = timing;
    const rect = prepareStrip(ctx, plan);
    const size = plan.size;
    const gf = (stage.engine === 'gradflow' && window.focusGradFlow?.getState?.()) || { time: frame.t };
    const t = frame.reduced ? 0 : gf.time;

    const raySrcX = frame.w * 0.5 + frame.h * 0.18 * Math.sin(t * 0.12);
    const raySrcY = frame.h * (0.5 - 0.78);

    for (let i = 0; i < plan.glyphs.length; i++) {
      const enter = enters[i], leave = leaves[i];
      if (enter <= 0 || leave >= 1 || !baked[i]) continue;
      const glyph = plan.glyphs[i];
      const { plate, glow, etch } = baked[i];
      const { left, top, box } = glyph;

      withGlyphMod(stripCtx, glyph, mods?.[i], () => {
        if (enter >= 1 && leave <= 0) {
          if (etch) {
            stripCtx.globalAlpha = 0.45;
            stripCtx.drawImage(etch, left, top + size * 0.008, box, box);
          }
          // Cathedral: live golden zenith top-edge rim highlight dynamically tracking the drifting ceiling beam!
          if (variant === 'rays') {
            const vx = raySrcX - glyph.cx;
            const vy = raySrcY - glyph.cy;
            const len = Math.max(1, Math.hypot(vx, vy));
            const ox = (vx / len) * Math.max(1.2, size * 0.017);
            const oy = (vy / len) * Math.max(1.2, size * 0.017);
            stripCtx.save();
            stripCtx.globalCompositeOperation = 'screen';
            stripCtx.globalAlpha = 0.58;
            stripCtx.drawImage(glow, left + ox, top + oy, box, box);
            stripCtx.restore();
          }
          stripCtx.globalAlpha = 1;
          stripCtx.drawImage(plate, left, top, box, box);
          return;
        }

        if (variant === 'rays') {
          const vx = glyph.cx - raySrcX;
          const vy = glyph.cy - raySrcY;
          const len = Math.max(1, Math.hypot(vx, vy));
          const ux = vx / len, uy = vy / len;
          const count = 11;
          for (let b = 0; b < count; b++) {
            const u = (b + 0.5) / count;
            const shimmer = 0.5 + 0.5 * Math.sin(i * 1.4 + u * 6.5 + t * 0.5);
            const reveal = easeOutExp(enter * 1.32 - shimmer * 0.32);
            const lift = smooth(leave * 1.30 - (1 - shimmer) * 0.30);
            const amt = reveal * (1 - lift);
            if (amt < 0.004) continue;

            const sx = Math.round((plate.width * b) / count);
            const sw = Math.round((plate.width * (b + 1)) / count) - sx;
            const dist = (1 - reveal) * size * (0.46 + 0.20 * shimmer) - lift * size * 0.34;
            const dx = -ux * dist;
            const dy = -uy * dist;

            const halo = Math.sin(Math.PI * reveal) * (1 - lift) * 0.36;
            if (halo > 0.02) {
              stripCtx.save();
              stripCtx.globalCompositeOperation = 'screen';
              stripCtx.globalAlpha = halo;
              stripCtx.drawImage(glow, sx, 0, sw, plate.height, left + (box * sx) / plate.width + dx * 1.32, top + dy * 1.32, (box * sw) / plate.width + 0.2, box);
              stripCtx.restore();
            }

            stripCtx.globalAlpha = smooth(amt * 1.55);
            stripCtx.drawImage(plate, sx, 0, sw, plate.height, left + (box * sx) / plate.width + dx, top + dy, (box * sw) / plate.width + 0.2, box);
          }
          stripCtx.globalAlpha = 1;
        } else {
          const count = 15;
          for (let b = 0; b < count; b++) {
            const u = (b + 0.5) / count;
            const ripple = 0.5 + 0.5 * Math.sin(i * 1.71 + u * 7.6 + Math.sin(u * 4));
            const reveal = smooth(enter * 1.38 - ripple * 0.38);
            const lift = smooth(leave * 1.32 - (1 - ripple) * 0.32);
            const amt = reveal * (1 - lift);
            if (amt < 0.003) continue;
            const sx = Math.round((plate.width * b) / count);
            const sw = Math.round((plate.width * (b + 1)) / count) - sx;
            const sh = Math.min(plate.height, plate.height * (amt * 1.14));
            const shift = (1 - reveal + lift) * size * (0.30 + 0.15 * ripple);
            stripCtx.globalAlpha = smooth(amt * 1.55);
            stripCtx.drawImage(plate, sx, 0, sw, sh, left + (box * sx) / plate.width, top - shift, (box * sw) / plate.width + 0.18, (box * sh) / plate.height);
          }
          stripCtx.globalAlpha = 1;
        }
      });
    }

    flushStripWithShadow(ctx, { ...frame, size }, stage, rect, stage.refractAlpha || 0.16, 0, 1.05);
    return telemetry;
  }

  // ═══════════════════════════════════════════════════════════════════════════
  // 6. CORONA / TOPO ENGINE (蚀环等高) — magma (obsidian eclipse + orbiting gold) & atlas (etched copper contours!)
  // ═══════════════════════════════════════════════════════════════════════════
  function buildTopoShells(glyph, stage) {
    const w = glyph.mask.width, h = glyph.mask.height;
    const plate = makeInkedPlate(glyph, stage, 'topo');
    const etch = makeEtchHalo(glyph.mask, stage.ink?.etch || 'rgba(8,18,52,.78)', Math.max(1.3, w * 0.011));

    const contour = makeCanvas(w, h);
    const cg = contour.getContext('2d');
    const r = Math.max(1.1, w * 0.0095);
    for (let a = 0; a < 8; a++) {
      const ang = (a / 8) * TAU;
      cg.drawImage(glyph.mask, Math.cos(ang) * r, Math.sin(ang) * r);
    }
    cg.globalCompositeOperation = 'destination-out';
    cg.drawImage(glyph.mask, 0, 0);
    cg.globalCompositeOperation = 'source-in';
    cg.fillStyle = stage.ink?.rim || '#ffc885';
    cg.fillRect(0, 0, w, h);

    const outerRing = makeCanvas(w, h);
    const og = outerRing.getContext('2d');
    const r2 = Math.max(2.6, w * 0.025);
    for (let a = 0; a < 10; a++) {
      const ang = (a / 10) * TAU;
      og.drawImage(glyph.mask, Math.cos(ang) * r2, Math.sin(ang) * r2);
    }
    og.globalCompositeOperation = 'destination-out';
    const rInner = Math.max(1.8, w * 0.018);
    for (let a = 0; a < 8; a++) {
      const ang = (a / 8) * TAU;
      og.drawImage(glyph.mask, Math.cos(ang) * rInner, Math.sin(ang) * rInner);
    }
    og.globalCompositeOperation = 'source-in';
    og.fillStyle = stage.ink?.rim || '#ffc885';
    og.fillRect(0, 0, w, h);

    return { plate, etch, contour, outerRing };
  }

  function drawCorona(ctx, frame, plan, stage, mode, timing, mods) {
    const isTopo = stage.inkVariant === 'topo';
    const baked = ensureCache(plan, () =>
      bakeInkGlyphs(plan, glyph => isTopo
        ? buildTopoShells(glyph, stage)
        : {
            plate: makeInkedPlate(glyph, stage, 'silk'),
            rim: makeTintedMask(glyph.mask, stage.ink?.rim || '#ffd496'),
            // Refined obsidian eclipse halo separates strokes cleanly even right across the blazing solar ring!
            etch: makeEtchHalo(glyph.mask, stage.ink?.etch || 'rgba(10,8,20,.88)', Math.max(1.8, glyph.mask.width * 0.015)),
          }
      )
    );
    if (plan.warming) return;

    const { enters, leaves, telemetry } = timing;
    const rect = prepareStrip(ctx, plan);
    const size = plan.size;
    const gf = (stage.engine === 'gradflow' && window.focusGradFlow?.getState?.()) || { time: frame.t };
    const t = frame.reduced ? 0 : gf.time;

    const coronaAngle = t * 0.21 + 1.2;
    const lx = Math.cos(coronaAngle) * Math.max(1.3, size * 0.022);
    const ly = -Math.sin(coronaAngle) * Math.max(1.3, size * 0.022);

    for (let i = 0; i < plan.glyphs.length; i++) {
      const enter = enters[i], leave = leaves[i];
      if (enter <= 0 || leave >= 1 || !baked[i]) continue;
      const glyph = plan.glyphs[i];
      const item = baked[i];
      const { left, top, box } = glyph;
      const arrive = easeOutCubic(enter);
      const depart = smooth(leave);
      const vis = arrive * (1 - depart);

      withGlyphMod(stripCtx, glyph, mods?.[i], () => {
        if (isTopo) {
          const ringAlpha = Math.sin(Math.PI * enter) * 0.88 + Math.sin(Math.PI * leave) * 0.72;
          // Keep a permanent hairline copper elevation contour (0.42) during hold so typography mirrors the chart!
          const contourAlpha = clamp(smooth(enter * 2.2) * (1 - smooth(leave * 1.15)) * (0.44 + 0.56 * ringAlpha));
          const fillAlpha = smooth((enter - 0.28) / 0.72) * (1 - smooth(leave / 0.74));
          const lift = (1 - arrive) * size * 0.14 - depart * size * 0.10;

          if (ringAlpha > 0.01) {
            stripCtx.globalAlpha = ringAlpha * 0.44;
            stripCtx.drawImage(item.outerRing, left, top + lift * 1.4, box, box);
          }
          if (fillAlpha > 0.005) {
            stripCtx.globalAlpha = fillAlpha * 0.62;
            stripCtx.drawImage(item.etch, left, top + lift * 0.35, box, box);
            stripCtx.globalAlpha = fillAlpha;
            stripCtx.drawImage(item.plate, left, top + lift * 0.35, box, box);
          }
          if (contourAlpha > 0.01) {
            stripCtx.globalAlpha = contourAlpha;
            stripCtx.drawImage(item.contour, left, top + lift * 0.42, box, box);
          }
        } else {
          const scale = 0.94 + 0.06 * arrive + 0.03 * depart;
          const dw = box * scale, dh = box * scale;
          const ox = left + (box - dw) * 0.5;
          const oy = top + (box - dh) * 0.5;

          // 1. Obsidian eclipse separation contour
          stripCtx.globalAlpha = vis * 0.82;
          stripCtx.drawImage(item.etch, ox, oy, dw, dh);

          // 2. Live orbiting molten-gold corona arc
          stripCtx.save();
          stripCtx.globalCompositeOperation = 'screen';
          stripCtx.globalAlpha = vis * (0.58 + 0.32 * Math.sin(Math.PI * enter));
          stripCtx.drawImage(item.rim, ox + lx, oy + ly, dw, dh);
          stripCtx.restore();

          // 3. Crisp moon-ash silver core
          stripCtx.globalAlpha = vis;
          stripCtx.drawImage(item.plate, ox, oy, dw, dh);
        }
      });
    }
    stripCtx.globalAlpha = 1;

    flushStripWithShadow(ctx, { ...frame, size }, stage, rect, isTopo ? 0.10 : 0.12, 0, 1.15);
    return telemetry;
  }

  // ═══════════════════════════════════════════════════════════════════════════
  // 7. HALFTONE LETTERPRESS ENGINE (活版网点) — newsprint (30° rotated halftone dots + tactile paper ink!)
  // ═══════════════════════════════════════════════════════════════════════════
  function buildHalftoneGlyph(glyph, size, idx) {
    const { mask, box } = glyph;
    const pixels = mask.getContext('2d').getImageData(0, 0, mask.width, mask.height).data;
    const scale = mask.width / box;
    const pitch = Math.max(2.1, size / 25);
    const angle = 0.5236; // Exact 30 degrees matching halftoneGradient Rot(0.5236)
    const ca = Math.cos(angle), sa = Math.sin(angle);
    const cx = box * 0.5, cy = box * 0.5;
    const rand = randomFrom(7919 + idx * 97 + glyph.char.codePointAt(0));
    const dots = [];
    const span = box * 0.78;

    for (let gy = -span; gy <= span; gy += pitch) {
      for (let gx = -span; gx <= span; gx += pitch) {
        const x = cx + gx * ca - gy * sa;
        const y = cy + gx * sa + gy * ca;
        const px = Math.floor(x * scale), py = Math.floor(y * scale);
        if (px < 0 || py < 0 || px >= mask.width || py >= mask.height) continue;
        const a = pixels[(py * mask.width + px) * 4 + 3] / 255;
        if (a < 0.25) continue;
        dots.push({
          x, y,
          r: pitch * (0.48 + 0.22 * a),
          delay: clamp((x / box) * 0.45 + rand() * 0.30, 0, 0.70),
          accent: rand() > 0.90,
        });
      }
    }
    return { dots };
  }

  function drawPress(ctx, frame, plan, stage, mode, timing, mods) {
    const baked = ensureCache(plan, () =>
      bakeInkGlyphs(plan, (glyph, i) => ({
        ...buildHalftoneGlyph(glyph, plan.size, i),
        plate: makeInkedPlate(glyph, stage, 'press'),
        vermilion: makeTintedMask(glyph.mask, stage.ink?.rim || '#f0501e'),
      }))
    );
    if (plan.warming) return;

    const { enters, leaves, telemetry } = timing;
    const inkColor = stage.ink?.stops?.[0] || '#131b3c';
    const accentColor = stage.ink?.rim || '#f0501e';
    const size = plan.size;

    ctx.save();
    for (let i = 0; i < plan.glyphs.length; i++) {
      const enter = enters[i], leave = leaves[i];
      if (enter <= 0 || leave >= 1 || !baked[i]) continue;
      const glyph = plan.glyphs[i];
      const item = baked[i];
      const { left, top, box } = glyph;

      withGlyphMod(ctx, glyph, mods?.[i], () => {
        if (enter >= 1 && leave <= 0) {
          ctx.save();
          if (!isLowCostInkTier()) {
            ctx.shadowColor = stage.ink?.shadow || 'rgba(243,236,222,.90)';
            ctx.shadowBlur = Math.max(2.5, size * 0.045);
          }
          ctx.globalAlpha = 1;
          ctx.drawImage(item.plate, left, top, box, box);
          ctx.restore();
          return;
        }

        const solidAmt = smooth((enter - 0.56) / 0.44) * (1 - smooth(leave / 0.48));
        const dotAmt = 1 - solidAmt * 0.85;
        const regShift = (1 - easeOutCubic(enter)) * size * 0.036 + smooth(leave) * size * 0.03;

        if (regShift > 0.35) {
          ctx.globalAlpha = Math.sin(Math.PI * enter) * 0.38 + Math.sin(Math.PI * leave) * 0.28;
          ctx.drawImage(item.vermilion, left + regShift, top - regShift * 0.55, box, box);
        }

        if (dotAmt > 0.02) {
          for (const d of item.dots) {
            const grow = easeOutCubic((enter - d.delay * 0.52) / Math.max(0.2, 1 - d.delay * 0.52));
            const shrink = smooth((leave - (1 - d.delay) * 0.35) / 0.65);
            const rad = d.r * grow * (1 - shrink);
            if (rad < 0.28) continue;
            ctx.globalAlpha = clamp(dotAmt * (0.92 - shrink * 0.5));
            ctx.fillStyle = d.accent && grow < 0.88 ? accentColor : inkColor;
            ctx.beginPath();
            ctx.arc(left + d.x, top + d.y, rad, 0, TAU);
            ctx.fill();
          }
        }

        if (solidAmt > 0.01) {
          ctx.globalAlpha = solidAmt;
          ctx.drawImage(item.plate, left, top, box, box);
        }
      });
    }
    ctx.restore();
    return telemetry;
  }

  // ═══════════════════════════════════════════════════════════════════════════
  // 8. SILVER FIBER ENGINE (银纤织缕) — photon + mix-in
  // ═══════════════════════════════════════════════════════════════════════════
  function buildSilverFibers(glyph, size, idx, colors) {
    const { mask, box } = glyph;
    const pixels = mask.getContext('2d').getImageData(0, 0, mask.width, mask.height).data;
    const scale = mask.width / box;
    const inside = (x, y) => {
      const px = Math.floor(x * scale), py = Math.floor(y * scale);
      if (px < 0 || py < 0 || px >= mask.width || py >= mask.height) return false;
      return pixels[(py * mask.width + px) * 4 + 3] > 83;
    };
    const rand = randomFrom(5179 + idx * 149 + glyph.char.codePointAt(0) * 17);
    const marks = [];
    const small = 1 - smooth((size - 34) / 22);
    const pitch = Math.max(0.64, size * (0.029 - 0.006 * small));
    const slice = Math.max(0.32, size * 0.0085);
    const slope = -0.31;

    for (let band = -pitch; band < box * 1.4; band += pitch) {
      const offset = (rand() - 0.5) * pitch * 0.22;
      const yAt = x => band + offset + x * slope + pitch * 0.27 * Math.sin(x / (pitch * 7) + band / (pitch * 8));
      let start = -1;
      for (let x = 0; x < box + slice; x += slice) {
        const present = x < box && inside(x, yAt(x));
        if (present && start < 0) start = x;
        if (present || start < 0) continue;
        for (let a = start; a < x;) {
          const b = Math.min(x, a + pitch * (1.4 + rand() * 4.2));
          const width = Math.max(slice * 0.6, b - a - pitch * 0.12);
          const mid = a + width * 0.5;
          const light = rand();
          const tone = light > 0.95 ? 0 : light > 0.89 ? 5 : light > 0.58 ? 4 : light > 0.28 ? 3 : light > 0.10 ? 2 : 1;
          const cohort = (marks.length * 3) % 10;
          const arrive = cohort < 3 ? 0.24 + rand() * 0.12 : cohort < 6 ? 0.35 + rand() * 0.19 : 0.72 + rand() * 0.28;
          marks.push({
            x: mid, y: yAt(mid), len: width,
            tilt: (yAt(b) - yAt(a)) / Math.max(0.01, b - a),
            r: pitch * (0.56 + 0.10 * small + 0.26 * rand()),
            tone, arrive, delay: rand() * 0.12, range: 0.45 + rand() * 1.22, stream: rand() * 2 - 1,
          });
          a = b;
        }
        start = -1;
      }
    }

    const still = makeCanvas(box * 2, box * 2);
    const g = still.getContext('2d');
    g.scale(still.width / box, still.height / box);
    for (const p of marks) {
      const half = p.len * 0.5;
      g.strokeStyle = colors[p.tone];
      g.lineWidth = p.r;
      g.beginPath();
      g.moveTo(p.x - half, p.y - half * p.tilt);
      g.lineTo(p.x + half, p.y + half * p.tilt);
      g.stroke();
    }
    return { marks, still };
  }

  function drawFiber(ctx, frame, plan, stage, mode, timing, mods) {
    const stops = stage.ink?.stops;
    const colors = stage.ink?.dust || (stops?.length >= 3
      ? [stops[2], stops[2], stops[1], stops[1], stops[0], stops[0]]
      : ['#9ba1a1', '#c4c4bf', '#d3d2cb', '#e2dfd9', '#eeece5', '#afb7b8']);
    const baked = ensureCache(plan, () =>
      bakeInkGlyphs(plan, (g, i) => buildSilverFibers(g, plan.size, i, colors))
    );
    if (plan.warming) return;
    const { enters, leaves, telemetry } = timing;
    const { w, h } = frame;
    const size = plan.size;
    const portrait = h > w;

    ctx.save();
    for (let i = 0; i < plan.glyphs.length; i++) {
      const progress = enters[i], exit = leaves[i];
      if (progress <= 0 || exit >= 1 || !baked[i]) continue;
      const glyph = plan.glyphs[i], mat = baked[i];
      withGlyphMod(ctx, glyph, mods?.[i], () => {
        if (progress >= 1 && exit <= 0) {
          ctx.save();
          if (stage.id !== 'photon' && !isLowCostInkTier()) {
            ctx.shadowColor = stage.ink?.shadow || 'rgba(10,16,24,.64)';
            ctx.shadowBlur = Math.max(2, size * 0.04);
          }
          ctx.globalAlpha = 1;
          ctx.drawImage(mat.still, glyph.left, glyph.top, glyph.box, glyph.box);
          ctx.restore();
          return;
        }
        const travel = Math.min(w * (portrait ? 0.40 : 0.24), size * 4.2);
        for (const p of mat.marks) {
          const gather = 1 - smooth((progress - p.delay) / (p.arrive - p.delay));
          const release = smooth((exit - p.delay * 0.55) / (1 - p.delay * 0.55));
          const s = gather + release;
          if (s >= 0.997) continue;
          const airborne = 1 - smooth((s - 0.30) / 0.70);
          const alpha = release > 0 ? airborne : airborne * (0.29 + 0.71 * (1 - smooth(s / 0.17)));
          const dir = release > 0 ? 1 : -1;
          const dx = dir * s * travel * p.range;
          const dy = dx * (p.tilt + p.stream * 0.10) + Math.sin(s * 3.2) * size * 0.33 * dir
            + (portrait ? h * 0.12 : size * 0.75) * p.stream * s * s;
          const half = p.len * 0.5;
          const tail = half * (1 + s * 3);
          ctx.globalAlpha = alpha;
          ctx.strokeStyle = colors[p.tone];
          ctx.lineWidth = p.r;
          ctx.beginPath();
          ctx.moveTo(glyph.left + p.x + dx - tail, glyph.top + p.y + dy - tail * p.tilt);
          ctx.lineTo(glyph.left + p.x + dx + half, glyph.top + p.y + dy + half * p.tilt);
          ctx.stroke();
        }
      });
    }
    ctx.restore();
    return telemetry;
  }

  // Per-engine reveal timing profiles (snappy musical arrival leaves longer clean hold for semantic Easter eggs)
  const INK_ENGINES = {
    silk: drawSilk, stardust: drawStardust, mist: drawMist, prism: drawPrism,
    curtain: drawCurtain, corona: drawCorona, press: drawPress, fiber: drawFiber,
  };
  const TIMING_PROFILES = {
    silk:     [0.60, 0.40, 0.085],
    stardust: [0.64, 0.44, 0.085],
    mist:     [0.68, 0.44, 0.085],
    prism:    [0.60, 0.38, 0.082],
    curtain:  [0.64, 0.42, 0.085],
    corona:   [0.62, 0.42, 0.085],
    press:    [0.58, 0.38, 0.080],
    fiber:    [0.62, 0.42, 0.085],
    dusk:     [0.66, 0.38, 0.095],
    tide:     [0.72, 0.44, 0.095],
  };

  const STRIP_ENGINES = new Set(['silk', 'prism', 'curtain', 'corona']);

  function isStationaryStripHold(plan, timing, mods) {
    const { enters, leaves } = timing;
    for (let i = 0; i < plan.glyphs.length; i++) {
      if (enters[i] < 1 || leaves[i] > 0) return false;
      const mod = mods?.[i];
      if (mod && (Math.abs(mod.dx) >= 0.05 || Math.abs(mod.dy) >= 0.05 || Math.abs(mod.rot) >= 0.001 || Math.abs(mod.scale - 1) >= 0.001)) {
        return false;
      }
    }
    return true;
  }

  // ── Master Dispatch (Back FX -> Kinetic Ink with Glyph Physics -> Inner Stroke Glow -> Front FX/Stickers) ──
  function draw(ctx, frame, stage, mode, inkOverride, semanticMode = 'cute') {
    if (!frame.text) return null;
    const inkStyle = !inkOverride || inkOverride === 'auto' ? stage.inkStyle : inkOverride;
    const plan = frame.warmingPlan || window.focusStageType.layout(ctx, frame, stage, inkStyle, semanticMode === 'cute');
    if (!plan.glyphs.length) return null;

    const effectiveStage = inkStyle === stage.inkStyle
      ? stage
      : {
          ...stage,
          inkVariant: inkOverride === 'stardust'
            ? (['nebula', 'sand', 'gold'].includes(stage.inkVariant) ? stage.inkVariant : 'gold')
            : inkOverride === 'prism'
              ? (['fluted', 'fold', 'prism', 'caustics', 'water'].includes(stage.inkVariant) ? stage.inkVariant : 'prism')
              : inkOverride === 'curtain'
                ? (['aurora', 'rays', 'film'].includes(stage.inkVariant) ? stage.inkVariant : 'aurora')
                : inkOverride === 'corona'
                  ? (['eclipse', 'topo'].includes(stage.inkVariant) ? stage.inkVariant : 'eclipse')
                  : inkOverride,
        };

    let airTheme = null;
    if (window.focusAirStage && window.focusCoverFields) {
      if (inkStyle === 'prism' && effectiveStage.inkVariant === 'water') airTheme = 'tide';
      if (inkStyle === 'curtain' && effectiveStage.inkVariant === 'film') airTheme = 'dusk';
    }
    if (plan.warming) {
      if (airTheme) return window.focusAirStage.draw(ctx, frame, airTheme, plan);
      return (INK_ENGINES[inkStyle] || drawSilk)(ctx, frame, plan, effectiveStage);
    }
    let [atk, rel, stag] = TIMING_PROFILES[airTheme || inkStyle] || TIMING_PROFILES.silk;
    // Live lyrics share a short hand-off with their translation. Keep the full
    // effect in previews and let actual word timestamps own the stagger.
    if (frame.isLive) {
      atk *= .70;
      rel *= .72;
      stag *= .78;
    }
    const timing = computeTiming(plan, frame, mode, atk, rel, stag, airTheme);
    const fx = window.focusSemanticFX;
    const { mods, motifs } = fx && semanticMode !== 'off'
      ? fx.computeGlyphMods(plan, timing, frame, semanticMode)
      : { mods: null, motifs: [] };
    const hasWords = frame.isLive && !frame.reduced && !(frame.paused && frame.age === 0) &&
      mode === 'letters' && frame.wordCues?.length;
    if (mods && frame.isLive) {
      // Preserve the selected motif while keeping a short phrase or a held
      // vowel on its baseline. The full artwork remains available in previews.
      for (let i = 0; i < mods.length; i++) {
        const mod = mods[i];
        const cue = frame.wordCues?.[i];
        if (!mod || (frame.duration >= 1.2 && !(cue && cue.end - cue.start >= .56))) continue;
        mod.dx *= .32;
        mod.dy *= .32;
        mod.rot *= .32;
        mod.scale = 1 + (mod.scale - 1) * .32;
      }
    }

    // 1. Semantic Back Atmosphere Layer (spotlight beam for "光", sunburst rays for "亮", landing ripples)
    if (fx && motifs.length) {
      fx.drawBack(ctx, frame, plan, effectiveStage, timing, motifs, semanticMode);
    }

    // destination-out must fade only the glyphs. Use one reusable line-sized
    // surface only while a sustained cue overlaps a semantic backdrop.
    const composite = ctx;
    // Particle trails and screen blends need the full destination. Their glyphs
    // keep their original opacity on a semantic backdrop instead of erasing it.
    const direct = Boolean(airTheme || !STRIP_ENGINES.has(inkStyle));
    const sustain = hasWords && !direct && motifs.length && frame.wordCues.some(cue =>
      cue && cue.end - cue.start >= .56 && frame.age >= cue.start && frame.age < cue.end)
      ? prepareStrip(ctx, plan, sustainCanvas, sustainCtx) : null;
    if (sustain) ctx = sustainCtx;

    // 2. Kinetic Ink Engine with Per-Glyph Semantic Motion (tilt/sway/float/heartbeat/flash scale)
    let telemetry = timing.telemetry;
    // A solo line reveals only the words whose cues have started (BUG-701).
    if (frame.verse) drawReadingGuide(ctx, plan, effectiveStage, timing);
    if (airTheme) {
      window.focusAirStage.draw(ctx, frame, airTheme, plan, timing, mods, withGlyphMod);
    } else {
      if (plan.colorGlyphs.length < plan.glyphs.length) {
        const drawInk = INK_ENGINES[inkStyle] || drawSilk;
        const useStripHoldCache = STRIP_ENGINES.has(inkStyle) && isStationaryStripHold(plan, timing, mods);
        if (useStripHoldCache) {
          const tier = resolveInkPerfTier();
          const dpi = Math.min(2, Math.max(1, ctx.getTransform().a));
          const variant = effectiveStage.inkVariant || '';
          const staticHold = frame.reduced || frame.paused || (
            effectiveStage.engine !== 'gradflow' &&
            !(inkStyle === 'curtain' && variant === 'rays') &&
            !(inkStyle === 'corona' && variant !== 'topo')
          );
          const refreshInterval = tier === 'minimal' || tier === 'efficiency' ? 0.05 : (tier === 'balanced' ? 0.04 : 0.033);
          if (
            settledCache.valid &&
            !(variant === 'fluted' && window.focusGradFlow?.isTransitioning?.()) &&
            settledCache.plan === plan &&
            settledCache.stageId === (effectiveStage.id || '') &&
            settledCache.inkStyle === inkStyle &&
            settledCache.variant === variant &&
            settledCache.dpi === dpi &&
            settledCache.tier === tier &&
            (staticHold || Math.abs(frame.t - settledCache.t) < refreshInterval)
          ) {
            ctx.drawImage(settledCanvas, settledCache.x, settledCache.y, settledCache.drawW, settledCache.drawH);
          } else {
            capturingSettled = true;
            settledCache.valid = false;
            try {
              telemetry = drawInk(ctx, frame, plan, effectiveStage, mode, timing, mods);
              if (settledCache.valid) {
                settledCache.plan = plan;
                settledCache.stageId = effectiveStage.id || '';
                settledCache.inkStyle = inkStyle;
                settledCache.variant = variant;
                settledCache.dpi = dpi;
                settledCache.tier = tier;
                settledCache.t = frame.t;
              }
            } finally {
              capturingSettled = false;
            }
          }
        } else {
          telemetry = drawInk(ctx, frame, plan, effectiveStage, mode, timing, mods);
        }
      }
      drawSourceEmoji(ctx, plan, timing, mods);
    }

    if (hasWords && (!direct || !motifs.length)) shadeSustain(ctx, frame, plan, timing);
    if (sustain) {
      ctx = composite;
      ctx.drawImage(sustainCanvas, sustain.x, sustain.y, sustainCanvas.width / sustain.dpi, sustainCanvas.height / sustain.dpi);
    }

    // 3. Inner Stroke Illumination Pass ("亮" lights up from inside its own strokes, "光" warms under spotlight)
    if (mods) {
      applyInnerGlowPass(ctx, plan, effectiveStage, mods);
    }

    // 4. Semantic Foreground Micro-FX & Cute Emoji Stickers (wind ribbons + 🍃, stars ✨⭐, 💡, ☁️, 🌊, 🕯️, 💗)
    if (fx && motifs.length) {
      fx.drawFront(ctx, frame, plan, effectiveStage, timing, motifs, semanticMode);
      // Couple bright/beam/star peaks lightly back into the living shader background!
      let peakGlow = 0;
      if (mods) {
        for (let i = 0; i < mods.length; i++) {
          if (mods[i] && mods[i].glow > peakGlow) peakGlow = mods[i].glow;
        }
      }
      if (telemetry && peakGlow > 0.1) {
        telemetry = { ...telemetry, focusPulse: clamp(telemetry.focusPulse + peakGlow * 0.24) };
      }
    }

    return telemetry;
  }

  // Keep exactly one upcoming layout. An idle slice bakes one or a few
  // glyphs. Seeking or changing the scene cancels remaining work, and
  // ensureCache completes any unfinished glyphs on demand at the cue.
  let pending;
  function cancelNext() {
    if (!pending) return;
    if (pending.id) cancelIdleCallback(pending.id);
    pending = null;
    window.focusStageType.discardPrepared();
  }

  function prepareNext(ctx, frame, line, stage, brush, verses, semantic, bilingual, relay, from) {
    if (!line || document.hidden || frame.paused || frame.reduced || line.native ||
        typeof requestIdleCallback !== 'function') return cancelNext();
    const { w, h, lyricType: type, index } = frame;
    if (pending?.line === line && pending.stage === stage && pending.brush === brush &&
        pending.w === w && pending.h === h && pending.type === type && pending.verses === verses &&
        pending.semantic === semantic && pending.bilingual === bilingual) return;
    cancelNext();
    const job = pending = { line, stage, brush, w, h, type, verses, semantic, bilingual };
    const style = brush === 'auto' ? stage.inkStyle : brush;
    const view = { ...frame, text: line.text, parts: line.parts, hasTranslation: Boolean(bilingual && line.translation) };
    let cursor = 0, plan;
    function run(deadline) {
      job.id = 0;
      if (pending !== job || document.hidden) return;
      if (!plan) {
        if (verses) {
          view.verse = verses.geometryAt(index + 1, view);
          if (!view.verse || view.verse.glyphs.length !== window.focusEmojiCatalog.splitGraphemes(line.text).length) return;
        }
        plan = window.focusStageType.layout(ctx, view, stage, style, !verses && semantic === 'cute', false, true);
        if (!plan.glyphs.length) return;
        view.warmingPlan = plan;
      } else if (cursor < plan.glyphs.length) {
        const start = performance.now();
        try {
          plan.warming = true;
          do {
            draw(ctx, view, stage, null, brush, semantic);
            cursor++;
          } while (cursor < plan.glyphs.length && deadline.timeRemaining() > 2 && performance.now() - start < 1.4);
        } finally { plan.warming = false; }
      } else {
        if (relay && from) window.focusGoldMorph.prepare(ctx, frame, stage, verses, semantic === 'cute', bilingual, from, line);
        return;
      }
      job.id = requestIdleCallback(run);
    }
    job.id = requestIdleCallback(run);
  }

  function release(plan) {
    const baked = inkByLayout.get(plan);
    if (baked) {
      for (const item of baked) {
        if (!item) continue;
        for (const value of Object.values(item)) {
          const surface = value?.getContext ? value : value?.canvas;
      if (surface?.getContext) surface.width = surface.height = 0;
        }
        for (const layer of item.layers || []) freeLayer(layer);
      }
      inkByLayout.delete(plan);
    }
    for (const { mask } of plan.glyphs) {
      const entry = glowMaskCache.get(mask);
      if (entry) {
        freeLayer(entry.tints);
        glowMaskCache.delete(mask);
      }
    }
    window.focusSemanticFX?.release?.(plan);
    window.focusAirStage?.release?.(plan, freeLayer);
    window.focusGold?.release?.(plan, freeLayer);
  }

  function freeLayer(layer) {
    for (const value of Object.values(layer)) {
      const surface = value?.getContext ? value : value?.canvas;
      if (surface?.getContext) surface.width = surface.height = 0;
    }
  }

  window.focusKineticStage = { draw, prepareNext, release, drawSmokeExit,
    invalidateBackground() { settledCache.valid = false; },
    clear() { cancelNext(); clearStripBuffers(); } };
})();
