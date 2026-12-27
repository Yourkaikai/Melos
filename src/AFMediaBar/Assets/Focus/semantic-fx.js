// Coordinate meaning-specific glyph motion with the lyric timeline and stage lighting.
(() => {
  'use strict';

  const TAU = Math.PI * 2;
  const clamp = (v, lo = 0, hi = 1) => Math.max(lo, Math.min(hi, v));
  const smooth = (v) => { const t = clamp(v); return t * t * (3 - 2 * t); };

  // Playful spring pop with restrained overshoot (1.0 -> ~1.13 -> 1.0)
  function springPop(t) {
    const x = clamp(t);
    if (x <= 0) return 0;
    if (x >= 1) return 1;
    return 1 - Math.exp(-7.4 * x) * Math.cos(x * Math.PI * 2.1);
  }

  const catalog = window.focusEmojiCatalog;
  const motifsByLayout = new WeakMap();

  function analyze(plan) {
    if (!plan?.glyphs.length) return [];
    if (motifsByLayout.has(plan)) return motifsByLayout.get(plan);

    const matches = plan.semanticHits ?? catalog.select(plan.glyphs.map(g => g.char));
    const motifs = matches.map((hit, index) => {
      const focus = plan.glyphs[hit.focusIndex];
      // A phrase can wrap in the middle. Its ornament stays with the focused word on that row.
      const span = plan.glyphs.slice(hit.start, hit.end + 1).filter(g => g.row === focus.row && g.advance > 0);
      const first = span[0] || focus;
      const last = span[span.length - 1] || focus;
      const left = first.cx - first.advance * 0.5;
      const right = last.cx + last.advance * 0.5;
      const anchorDir = plan.rows > 1 && focus.row >= (plan.rows - 1) / 2 ? 1 : -1;
      return { ...hit, row: focus.row, cx: focus.cx, cy: focus.cy,
        spanCx: (left + right) / 2, spanW: Math.max(plan.size * 0.58, right - left),
        anchorDir, corner: index % 2 ? -1 : 1 };
    });
    window.focusEmojiStickers.place(plan, motifs);
    motifsByLayout.set(plan, motifs);
    return motifs;
  }

  // Per-glyph physical interaction offsets fed straight into kinetic-stage glyph rendering
  function computeGlyphMods(plan, timing, frame, fxMode) {
    const n = plan.glyphs.length;
    if (fxMode === 'off' || !n) return { mods: null, motifs: [] };
    const motifs = analyze(plan);
    if (!motifs.length) return { mods: null, motifs: [] };

    const mods = new Array(n).fill(null);
    const t = frame.reduced ? 0 : frame.t;
    const size = plan.size;

    for (const m of motifs) {
      const spanLen = Math.max(1, m.end - m.start + 1);
      for (let i = m.start; i <= m.end; i++) {
        const enter = timing.enters[i];
        const leave = timing.leaves[i];
        if (enter <= 0.05 || leave >= 0.98) continue;
        const landed = smooth((enter - 0.45) / 0.55) * (1 - smooth(leave * 1.25));
        if (landed <= 0.005) continue;

        const mod = { dx: 0, dy: 0, rot: 0, scale: 1, glow: 0, glowColor: '#fff5d6', type: m.type, landed };
        const ageSinceLand = Math.max(0, frame.age - timing.starts[i] - timing.attack * 0.62);
        const localIdx = i - m.start;
        const localNorm = spanLen > 1 ? (localIdx / (spanLen - 1)) * 2 - 1 : 0;

        if (m.type === 'bright') {
          const flash = frame.reduced ? 0.65 : Math.exp(-Math.pow((ageSinceLand - 0.22) / 0.44, 2));
          const breathe = frame.reduced ? 0.5 : (0.5 + 0.5 * Math.sin(t * 3.8));
          const isFocus = i === m.focusIndex;
          mod.glow = landed * (isFocus ? (0.60 + 0.40 * flash + 0.24 * breathe) : (0.28 + 0.28 * flash));
          mod.glowColor = '#fff9df';
          mod.scale = 1 + landed * (isFocus ? (0.060 * flash + 0.016 * breathe) : 0.018 * flash);
          mod.dy = -landed * (isFocus ? (0.044 * flash + 0.012 * breathe) : 0.016 * flash) * size;
        } else if (m.type === 'beam') {
          const beamPulse = frame.reduced ? 0.72 : (0.72 + 0.28 * Math.sin(ageSinceLand * 2.5 + 0.6));
          mod.glow = landed * (i === m.focusIndex ? 0.88 : 0.36) * beamPulse;
          mod.glowColor = '#fff7df';
          mod.dy = -landed * size * (i === m.focusIndex ? 0.030 : 0.014);
        } else if (m.type === 'wind') {
          const gust = frame.reduced ? 0 : Math.sin(ageSinceLand * 3.8 + localIdx * 0.9) * Math.exp(-ageSinceLand * 0.32);
          const sway = frame.reduced ? 0 : Math.sin(t * 2.4 + i * 0.7) * 0.46;
          mod.rot = landed * (0.088 * gust + 0.034 * sway);
          mod.dx = landed * size * (0.052 * gust + 0.020 * sway);
          mod.dy = -Math.abs(mod.dx) * 0.28;
        } else if (m.type === 'rainbow') {
          const arch = Math.cos(localNorm * Math.PI * 0.45);
          const wave = frame.reduced ? 0 : Math.sin(t * 3.0 - localIdx * 0.8);
          mod.dy = landed * (-size * 0.034 * arch + wave * size * 0.020);
          mod.glow = landed * 0.34;
          mod.glowColor = localIdx % 2 === 0 ? '#ffd8ec' : '#c8f2ff';
        } else if (m.type === 'firework') {
          const burst = frame.reduced ? 0.45 : Math.exp(-Math.pow((ageSinceLand - 0.18) / 0.32, 2));
          mod.scale = 1 + landed * burst * 0.072;
          mod.dy = -landed * burst * size * 0.046;
          mod.glow = landed * (0.42 + 0.52 * burst);
          mod.glowColor = localIdx % 2 === 0 ? '#ffd48a' : '#ff9ec8';
        } else if (m.type === 'bolt') {
          const zing = frame.reduced ? 0 : Math.exp(-ageSinceLand * 5.8) * Math.sin(ageSinceLand * 46);
          const pulse = frame.reduced ? 0.4 : (0.35 + 0.55 * Math.pow(0.5 + 0.5 * Math.sin(t * 9.5 + localIdx), 4));
          mod.dx = landed * zing * size * 0.044;
          mod.rot = landed * zing * 0.056;
          mod.glow = landed * (0.38 + 0.55 * pulse);
          mod.glowColor = '#b8f4ff';
        } else if (m.type === 'meteor') {
          const streak = frame.reduced ? 0.4 : Math.exp(-Math.pow(((ageSinceLand * 0.55) % 1.4) - 0.25, 2) / 0.06);
          mod.glow = landed * (0.32 + 0.52 * streak);
          mod.glowColor = '#d8efff';
          mod.dy = -landed * streak * size * 0.022;
        } else if (m.type === 'planet') {
          const orbit = frame.reduced ? 0 : Math.sin(t * 1.9 + localIdx * 0.9);
          mod.dy = landed * orbit * size * 0.030;
          mod.glow = landed * 0.34;
          mod.glowColor = '#d2c8ff';
        } else if (m.type === 'sun') {
          const warm = frame.reduced ? 0.55 : (0.55 + 0.28 * Math.sin(t * 2.6));
          mod.glow = landed * warm * 0.72;
          mod.glowColor = '#ffe4a3';
          mod.dy = -landed * size * 0.026;
        } else if (m.type === 'butterfly') {
          const flutter = frame.reduced ? 0 : Math.sin(t * 5.4 + localIdx * 1.1);
          mod.dy = landed * (-size * 0.026 + flutter * size * 0.022);
          mod.rot = landed * Math.cos(t * 3.2 + localIdx) * 0.030;
        } else if (m.type === 'hug') {
          const squeeze = frame.reduced ? 0.5 : (0.55 + 0.45 * Math.sin(t * 2.4));
          mod.dx = -localNorm * landed * squeeze * size * 0.052;
          mod.rot = -localNorm * landed * squeeze * 0.040;
          mod.glow = landed * (0.24 + 0.16 * squeeze);
          mod.glowColor = '#ffd4c2';
        } else if (m.type === 'shatter') {
          const drift = frame.reduced ? 0.4 : smooth(ageSinceLand / 0.65);
          mod.dx = localNorm * landed * drift * size * 0.044;
          mod.rot = localNorm * landed * drift * 0.044;
          mod.dy = Math.abs(localNorm) * landed * drift * size * 0.022;
        } else if (m.type === 'music') {
          const groove = frame.reduced ? 0 : Math.sin(t * 5.2 - localIdx * 1.3);
          mod.dy = landed * (-Math.abs(groove) * size * 0.044);
          mod.rot = landed * groove * 0.042;
        } else if (m.type === 'bubble') {
          const fizz = frame.reduced ? 0 : Math.sin(t * 4.0 + localIdx * 1.4);
          mod.dy = landed * (-size * 0.024 + fizz * size * 0.032);
          mod.scale = 1 + landed * (0.02 + 0.02 * Math.sin(t * 4.8 + localIdx));
        } else if (m.type === 'coffee') {
          const sway = frame.reduced ? 0 : Math.sin(t * 1.8 + localIdx);
          mod.rot = landed * sway * 0.020;
          mod.glow = landed * 0.24;
          mod.glowColor = '#ffdfc0';
        } else if (m.type === 'dream') {
          const drift = frame.reduced ? 0 : Math.sin(t * 1.4 + localIdx * 0.8);
          mod.dy = landed * (drift * size * 0.032 - size * 0.018);
          mod.rot = landed * Math.cos(t * 1.2 + localIdx) * 0.022;
          mod.glow = landed * 0.26;
          mod.glowColor = '#dcd8ff';
        } else if (m.type === 'pet') {
          const p = (ageSinceLand * 1.55) % 1.4;
          const hop = frame.reduced ? 0 : (p < 0.35 ? Math.sin((p / 0.35) * Math.PI) : p < 0.65 ? Math.sin(((p - 0.35) / 0.30) * Math.PI) * 0.7 : 0);
          mod.dy = -landed * hop * size * 0.072;
          mod.rot = landed * hop * (localIdx % 2 === 0 ? -0.048 : 0.048);
        } else if (m.type === 'letter') {
          const glide = frame.reduced ? 0 : Math.sin(t * 2.2 + localIdx * 0.7);
          mod.dy = landed * (-size * 0.020 + glide * size * 0.022);
          mod.rot = landed * (-0.022 + glide * 0.018);
        } else if (m.type === 'spin') {
          const waltz = frame.reduced ? 0 : Math.sin(t * 3.1 + localIdx * 1.1);
          mod.rot = landed * waltz * 0.068;
          mod.dy = landed * Math.cos(t * 3.1 + localIdx * 1.1) * size * 0.026;
        } else if (m.type === 'ring') {
          const cyc = (ageSinceLand * 1.1) % 1.5;
          const vib = frame.reduced ? 0 : (cyc < 0.38 ? Math.sin(cyc * 58) * (1 - cyc / 0.38) : 0);
          mod.rot = landed * vib * 0.072;
          mod.dx = landed * vib * size * 0.030;
        } else if (m.type === 'secret') {
          mod.rot = landed * (localNorm * -0.024 + (frame.reduced ? 0 : Math.sin(t * 2.2) * 0.014));
          mod.scale = 1 - landed * 0.022;
        } else if (m.type === 'lucky') {
          const sheen = frame.reduced ? 0.5 : (0.5 + 0.5 * Math.sin(t * 4.5 + localIdx * 1.2));
          mod.glow = landed * (0.36 + 0.40 * sheen);
          mod.glowColor = '#ffe48c';
          mod.dy = -landed * sheen * size * 0.026;
        } else if (m.type === 'cloud') {
          const bob = frame.reduced ? 0 : Math.sin(t * 1.9 + i * 0.8);
          mod.dy = landed * (-size * 0.030 + bob * size * 0.026);
        } else if (m.type === 'wave') {
          const phase = t * 3.1 - localIdx * 1.05;
          mod.dy = frame.reduced ? 0 : landed * Math.sin(phase) * size * 0.036;
          mod.rot = frame.reduced ? 0 : landed * Math.cos(phase) * 0.030;
        } else if (m.type === 'star') {
          const twinkle = frame.reduced ? 0.35 : 0.42 + 0.38 * Math.pow(0.5 + 0.5 * Math.sin(t * 4.2 + i * 1.7), 2);
          mod.glow = landed * twinkle * 0.58;
          mod.glowColor = '#fff2c2';
          mod.dy = frame.reduced ? 0 : -landed * size * 0.018 * (0.5 + 0.5 * Math.sin(t * 2.4 + i));
        } else if (m.type === 'heart') {
          const beatPhase = (ageSinceLand * 1.25) % 1;
          const lub = Math.exp(-Math.pow((beatPhase - 0.14) / 0.075, 2));
          const dub = 0.65 * Math.exp(-Math.pow((beatPhase - 0.32) / 0.075, 2));
          const beat = frame.reduced ? 0 : (lub + dub);
          mod.scale = 1 + landed * beat * 0.056;
          mod.glow = landed * beat * 0.42;
          mod.glowColor = '#ffd1dc';
        } else if (m.type === 'fire') {
          const flicker = frame.reduced ? 0.35 : 0.38 + 0.28 * Math.sin(t * 7.2 + i * 2.1) + 0.15 * Math.sin(t * 11.4);
          mod.glow = landed * flicker * 0.65;
          mod.glowColor = '#ffd28e';
        } else if (m.type === 'drop') {
          const bounce = frame.reduced ? 0 : Math.exp(-ageSinceLand * 5.2) * Math.sin(ageSinceLand * 11.5);
          mod.dy = landed * bounce * size * 0.052;
        } else if (m.type === 'night') {
          mod.glow = landed * 0.30;
          mod.glowColor = '#d4e2ff';
        } else if (m.type === 'time') {
          const pulse = frame.reduced ? 0 : Math.sin(t * 1.8) * 0.015;
          mod.scale = 1 + landed * pulse;
          mod.glow = landed * 0.24;
          mod.glowColor = '#e6f0ff';
        } else if (m.type === 'flower') {
          mod.dy = frame.reduced ? 0 : landed * Math.sin(t * 2.1 + i) * size * 0.024;
          mod.rot = frame.reduced ? 0 : landed * Math.sin(t * 1.6 + i) * 0.026;
          mod.glow = landed * 0.22;
          mod.glowColor = '#ffd4e5';
        } else if (m.type === 'snow') {
          mod.dy = frame.reduced ? 0 : landed * Math.sin(t * 1.8 + i) * size * 0.022;
          mod.glow = landed * 0.32;
          mod.glowColor = '#dcf4ff';
        }
        mods[i] = mod;
      }
    }
    return { mods, motifs };
  }

  // Helper: draw crisp 4-point sparkle star
  function drawSparkle(ctx, x, y, radius, alpha, color, rot = 0) {
    if (alpha < 0.01 || radius < 0.6) return;
    ctx.save();
    ctx.translate(x, y);
    ctx.rotate(rot);
    ctx.globalAlpha = clamp(alpha);
    ctx.fillStyle = color;
    ctx.beginPath();
    const inner = radius * 0.24;
    for (let i = 0; i < 8; i++) {
      const r = i % 2 === 0 ? radius : inner;
      const a = (i * Math.PI) / 4;
      if (i === 0) ctx.moveTo(Math.cos(a) * r, Math.sin(a) * r);
      else ctx.lineTo(Math.cos(a) * r, Math.sin(a) * r);
    }
    ctx.closePath();
    ctx.fill();
    ctx.restore();
  }

  // Helper: draw tiny cute paw print
  function drawPaw(ctx, x, y, r, rot, alpha, color) {
    if (alpha < 0.01) return;
    ctx.save();
    ctx.translate(x, y);
    ctx.rotate(rot);
    ctx.globalAlpha = clamp(alpha);
    ctx.fillStyle = color;
    ctx.beginPath();
    ctx.ellipse(0, r * 0.28, r * 0.55, r * 0.44, 0, 0, TAU);
    ctx.fill();
    const toes = [[-0.64, -0.22], [-0.22, -0.52], [0.22, -0.52], [0.64, -0.22]];
    for (const [tx, ty] of toes) {
      ctx.beginPath();
      ctx.arc(tx * r, ty * r, r * 0.24, 0, TAU);
      ctx.fill();
    }
    ctx.restore();
  }

  // Helper: draw animated flapping vector butterfly
  function drawButterfly(ctx, x, y, scale, wingPhase, rot, alpha, colorA, colorB) {
    if (alpha < 0.01) return;
    const flap = 0.34 + 0.66 * Math.abs(Math.sin(wingPhase));
    ctx.save();
    ctx.translate(x, y);
    ctx.rotate(rot);
    ctx.globalAlpha = clamp(alpha);
    for (const side of [-1, 1]) {
      ctx.save();
      ctx.scale(side * flap, 1);
      ctx.fillStyle = colorA;
      ctx.beginPath();
      ctx.ellipse(scale * 0.42, -scale * 0.24, scale * 0.48, scale * 0.32, -0.35, 0, TAU);
      ctx.fill();
      ctx.fillStyle = colorB;
      ctx.beginPath();
      ctx.ellipse(scale * 0.32, scale * 0.22, scale * 0.34, scale * 0.24, 0.35, 0, TAU);
      ctx.fill();
      ctx.restore();
    }
    ctx.restore();
  }

  // Smooth motif activation & clean early exit so FX fade ahead of departing ink
  function motifState(m, timing, frame) {
    const enter = timing.enters[m.focusIndex];
    const leave = timing.leaves[m.focusIndex];
    const open = smooth((enter - 0.49) / 0.51);
    const close = smooth(leave * 1.34);
    const vis = open * (1 - close);
    const age = Math.max(0, frame.age - timing.starts[m.focusIndex] - timing.attack * 0.49);
    return { open, close, vis, age };
  }

  function resolveFxPerfTier() {
    return document.body?.dataset?.perfTier || 'high';
  }

  // ── BACK LAYER (Drawn BEHIND Lyrics): Spotlight, Rainbow Arch, Sunburst, Planet Back-Ring, Ripples ──
  // Keep the diffuse beam or arc on a local half-resolution surface.
  // Once the entrance is complete, only its opacity needs to change.
  function softPlate(ctx, motif, key, x, y, width, height, opacity, paint) {
    const scale = .5;
    const plate = motif.plate ??= document.createElement('canvas');
    if (motif.plateKey !== key) {
      const w = Math.max(1, Math.ceil(width * scale)), h = Math.max(1, Math.ceil(height * scale));
      if (plate.width !== w) plate.width = w;
      if (plate.height !== h) plate.height = h;
      const g = plate.getContext('2d');
      g.resetTransform();
      g.clearRect(0, 0, w, h);
      g.save();
      g.scale(scale, scale);
      g.translate(-x, -y);
      paint(g, scale);
      g.restore();
      motif.plateKey = key;
    }
    ctx.save();
    ctx.globalAlpha *= opacity;
    ctx.drawImage(plate, x, y, width, height);
    ctx.restore();
  }

  function drawBack(ctx, frame, plan, stage, timing, motifs, fxMode) {
    if (fxMode === 'off' || !motifs.length) return;
    const isLight = stage.polarity === 'light';
    const size = plan.size;
    const t = frame.reduced ? 0 : frame.t;
    const tier = resolveFxPerfTier();
    const lowCostFx = tier === 'minimal' || tier === 'efficiency';
    const balancedFx = tier === 'balanced';

    ctx.save();
    for (const m of motifs) {
      const { vis, age } = motifState(m, timing, frame);
      if (vis < 0.01) continue;
      const pop = frame.reduced ? 1 : springPop(age / 0.52);

      if (m.type === 'beam') {
        const topX = m.cx - Math.min(frame.w * 0.20, size * 2.10);
        const topY = -size * 0.4;
        const coneH = m.cy + size * 1.15;
        const spreadTop = size * 0.28;
        const spreadBot = size * 1.56 * clamp(pop, 0.55, 1.12);
        const coreTop = size * 0.10;
        const coreBot = size * 0.64 * clamp(pop, 0.55, 1.12);
        const blurOuter = Math.round(Math.max(12, size * 0.26));
        const blurCore = Math.round(Math.max(7, size * 0.14));

        ctx.save();
        ctx.globalCompositeOperation = isLight ? 'multiply' : 'screen';

        const left = Math.min(topX - size * 1.2, m.cx - size * 2.8);
        softPlate(ctx, m, [pop, tier, isLight].join(), left, topY - size,
          m.cx + size * 2.8 - left, coneH - topY + 2 * size, vis, (ctx, scale) => {
          ctx.save();
          if (!lowCostFx) {
            ctx.filter = `blur(${scale * (balancedFx ? Math.min(12, blurOuter) : blurOuter)}px)`;
          }
          const beamGrad = ctx.createLinearGradient(topX, 0, m.cx, coneH);
          if (isLight) {
            beamGrad.addColorStop(0, `rgba(240, 166, 62, ${(lowCostFx ? 0.16 : 0.22)})`);
            beamGrad.addColorStop(0.65, `rgba(244, 186, 94, ${(lowCostFx ? 0.11 : 0.16)})`);
            beamGrad.addColorStop(1, 'rgba(244, 186, 94, 0)');
          } else {
            beamGrad.addColorStop(0, `rgba(255, 245, 212, ${(lowCostFx ? 0.26 : 0.36)})`);
            beamGrad.addColorStop(0.55, `rgba(255, 238, 194, ${(lowCostFx ? 0.18 : 0.26)})`);
            beamGrad.addColorStop(0.86, `rgba(255, 232, 180, ${(lowCostFx ? 0.08 : 0.12)})`);
            beamGrad.addColorStop(1, 'rgba(255, 232, 180, 0)');
          }
          ctx.fillStyle = beamGrad;
          ctx.beginPath();
          ctx.moveTo(topX - spreadTop, topY);
          ctx.lineTo(topX + spreadTop, topY);
          ctx.lineTo(m.cx + spreadBot, coneH);
          ctx.lineTo(m.cx - spreadBot * 0.86, coneH);
          ctx.closePath();
          ctx.fill();
          ctx.restore();

          if (!balancedFx) {
            ctx.save();
            if (!lowCostFx) ctx.filter = `blur(${scale * blurCore}px)`;
            const coreGrad = ctx.createLinearGradient(topX, 0, m.cx, m.cy + size * 0.72);
            coreGrad.addColorStop(0, isLight ? `rgba(246, 176, 68, ${(lowCostFx ? 0.13 : 0.18)})` : `rgba(255, 253, 240, ${(lowCostFx ? 0.22 : 0.34)})`);
            coreGrad.addColorStop(0.72, isLight ? `rgba(246, 176, 68, ${(lowCostFx ? 0.08 : 0.12)})` : `rgba(255, 246, 215, ${(lowCostFx ? 0.14 : 0.22)})`);
            coreGrad.addColorStop(1, 'rgba(255, 246, 215, 0)');
            ctx.fillStyle = coreGrad;
            ctx.beginPath();
            ctx.moveTo(topX - coreTop, topY);
            ctx.lineTo(topX + coreTop, topY);
            ctx.lineTo(m.cx + coreBot, m.cy + size * 0.72);
            ctx.lineTo(m.cx - coreBot * 0.88, m.cy + size * 0.72);
            ctx.closePath();
            ctx.fill();
            ctx.restore();
          }

        });

        const poolR = size * 1.24 * (0.94 + 0.06 * Math.sin(t * 2.8));
        const pool = ctx.createRadialGradient(m.cx, m.cy, 0, m.cx, m.cy, poolR);
        pool.addColorStop(0, isLight ? `rgba(252,202,98,${0.32 * vis})` : `rgba(255,252,232,${0.48 * vis})`);
        pool.addColorStop(0.48, isLight ? `rgba(252,202,98,${0.12 * vis})` : `rgba(255,235,184,${0.18 * vis})`);
        pool.addColorStop(1, 'rgba(255,235,184,0)');
        ctx.fillStyle = pool;
        ctx.beginPath();
        ctx.arc(m.cx, m.cy, poolR, 0, TAU);
        ctx.fill();
        ctx.restore();
      } else if (m.type === 'bright') {
        const flash = frame.reduced ? 0.65 : Math.exp(-Math.pow((age - 0.22) / 0.44, 2));
        const pulse = 0.46 + 0.54 * flash + 0.14 * (0.5 + 0.5 * Math.sin(t * 3.8));
        const r = size * (1.22 + 0.46 * flash);
        ctx.save();
        ctx.globalCompositeOperation = isLight ? 'multiply' : 'screen';
        const aura = ctx.createRadialGradient(m.cx, m.cy, 0, m.cx, m.cy, r);
        aura.addColorStop(0, isLight ? `rgba(245,175,65,${0.40 * vis * pulse})` : `rgba(255,252,222,${0.66 * vis * pulse})`);
        aura.addColorStop(0.45, isLight ? `rgba(245,175,65,${0.16 * vis * pulse})` : `rgba(255,230,152,${0.26 * vis * pulse})`);
        aura.addColorStop(1, 'rgba(255,230,152,0)');
        ctx.fillStyle = aura;
        ctx.beginPath();
        ctx.arc(m.cx, m.cy, r, 0, TAU);
        ctx.fill();

        // Crisp 8-ray sunburst starting cleanly outside the glyph perimeter!
        const rayAlpha = vis * (0.48 + 0.52 * flash);
        if (rayAlpha > 0.03) {
          ctx.strokeStyle = isLight ? `rgba(232, 146, 38, ${rayAlpha * 0.90})` : `rgba(255, 248, 206, ${rayAlpha})`;
          if (!lowCostFx) {
            ctx.shadowColor = isLight ? 'rgba(232, 146, 38, 0.35)' : 'rgba(255, 242, 176, 0.72)';
            ctx.shadowBlur = size * 0.12;
          }
          ctx.lineWidth = Math.max(1.6, size * 0.025);
          ctx.lineCap = 'round';
          const rIn = size * (0.62 + 0.06 * flash);
          const rOut = size * (0.82 + 0.22 * flash);
          for (let k = 0; k < 8; k++) {
            const ang = (k / 8) * TAU + (frame.reduced ? 0.2 : t * 0.16);
            const lenMul = k % 2 === 0 ? 1 : 0.74;
            ctx.beginPath();
            ctx.moveTo(m.cx + Math.cos(ang) * rIn, m.cy + Math.sin(ang) * rIn);
            ctx.lineTo(m.cx + Math.cos(ang) * (rIn + (rOut - rIn) * lenMul), m.cy + Math.sin(ang) * (rIn + (rOut - rIn) * lenMul));
            ctx.stroke();
          }
        }
        ctx.restore();
      } else if (m.type === 'rainbow') {
        // Soft-feathered pastel rainbow crowning cleanly ABOVE the lyric strokes!
        const sweep = frame.reduced ? 1 : smooth(age / 0.75);
        if (sweep > 0.02) {
          const bands = isLight
            ? ['rgba(236,92,118,0.44)', 'rgba(246,164,66,0.42)', 'rgba(94,196,138,0.40)', 'rgba(84,164,238,0.42)', 'rgba(154,112,232,0.40)']
            : ['rgba(255,118,148,0.52)', 'rgba(255,196,102,0.48)', 'rgba(128,242,178,0.45)', 'rgba(116,204,255,0.48)', 'rgba(196,148,255,0.46)'];
          const arcR = Math.max(size * 0.96, m.spanW * 0.56);
          const baseY = m.cy - size * 0.14;
          ctx.save();
          ctx.globalCompositeOperation = isLight ? 'multiply' : 'screen';
          const pad = Math.max(16, size * .36);
          softPlate(ctx, m, [sweep, tier, isLight].join(), m.spanCx - arcR - pad, baseY - arcR - pad,
            2 * (arcR + pad), arcR + 2 * pad, vis, (ctx, scale) => {
            if (!lowCostFx) {
              const rainbowBlur = Math.round(Math.max(4, size * 0.065));
              ctx.filter = `blur(${scale * (balancedFx ? Math.min(6, rainbowBlur) : rainbowBlur)}px)`;
            }
            ctx.lineCap = 'round';
            ctx.globalAlpha = lowCostFx ? .78 : 1;
            bands.forEach((col, bi) => {
              ctx.strokeStyle = col;
              ctx.lineWidth = Math.max(3.5, size * (lowCostFx ? 0.088 : 0.066));
              ctx.beginPath();
              ctx.arc(m.spanCx, baseY, arcR - bi * size * 0.060, Math.PI, Math.PI + Math.PI * sweep, false);
              ctx.stroke();
            });
          });
          ctx.restore();
        }
      } else if (m.type === 'sun') {
        const r = size * (1.28 + 0.12 * Math.sin(t * 2.2));
        ctx.save();
        ctx.globalCompositeOperation = isLight ? 'multiply' : 'screen';
        const sunGrad = ctx.createRadialGradient(m.spanCx, m.cy - size * 0.14, 0, m.spanCx, m.cy - size * 0.14, r);
        sunGrad.addColorStop(0, isLight ? `rgba(248,162,56,${0.34 * vis})` : `rgba(255,222,128,${0.52 * vis})`);
        sunGrad.addColorStop(0.50, isLight ? `rgba(244,126,64,${0.14 * vis})` : `rgba(255,158,82,${0.20 * vis})`);
        sunGrad.addColorStop(1, 'rgba(255,158,82,0)');
        ctx.fillStyle = sunGrad;
        ctx.beginPath();
        ctx.arc(m.spanCx, m.cy - size * 0.14, r, 0, TAU);
        ctx.fill();
        ctx.restore();
      } else if (m.type === 'planet') {
        ctx.save();
        ctx.translate(m.spanCx, m.cy);
        ctx.rotate(-0.24);
        ctx.strokeStyle = isLight ? `rgba(74, 88, 168, ${0.42 * vis})` : `rgba(196, 212, 255, ${0.58 * vis})`;
        ctx.lineWidth = Math.max(1.8, size * 0.025);
        ctx.beginPath();
        ctx.ellipse(0, 0, m.spanW * 0.68, size * 0.30, 0, Math.PI, TAU);
        ctx.stroke();
        ctx.restore();
      } else if (m.type === 'bolt') {
        const zap = frame.reduced ? 0.5 : (0.3 + 0.7 * Math.pow(0.5 + 0.5 * Math.sin(t * 10.5), 4));
        const r = size * (1.05 + 0.25 * zap);
        ctx.save();
        ctx.globalCompositeOperation = isLight ? 'multiply' : 'screen';
        const g = ctx.createRadialGradient(m.spanCx, m.cy, 0, m.spanCx, m.cy, r);
        g.addColorStop(0, isLight ? `rgba(60,156,238,${0.26 * vis * zap})` : `rgba(148,238,255,${0.48 * vis * zap})`);
        g.addColorStop(0.55, isLight ? `rgba(245,196,52,${0.12 * vis * zap})` : `rgba(255,232,126,${0.16 * vis * zap})`);
        g.addColorStop(1, 'rgba(148,238,255,0)');
        ctx.fillStyle = g;
        ctx.beginPath();
        ctx.arc(m.spanCx, m.cy, r, 0, TAU);
        ctx.fill();
        ctx.restore();
      } else if (m.type === 'hug') {
        const r = size * (1.08 + 0.10 * Math.sin(t * 2.4));
        ctx.save();
        ctx.globalCompositeOperation = isLight ? 'multiply' : 'screen';
        const g = ctx.createRadialGradient(m.spanCx, m.cy, 0, m.spanCx, m.cy, r);
        g.addColorStop(0, `rgba(255, 182, 152, ${0.34 * vis})`);
        g.addColorStop(1, 'rgba(255, 182, 152, 0)');
        ctx.fillStyle = g;
        ctx.beginPath();
        ctx.arc(m.spanCx, m.cy, r, 0, TAU);
        ctx.fill();
        ctx.restore();
      } else if (m.type === 'fire' || m.type === 'firework') {
        const flicker = 0.78 + 0.22 * Math.sin(t * 6.8 + m.start);
        const r = size * (m.type === 'firework' ? 1.18 : 0.96) * flicker;
        ctx.save();
        ctx.globalCompositeOperation = isLight ? 'multiply' : 'screen';
        const glow = ctx.createRadialGradient(m.spanCx, m.cy, 0, m.spanCx, m.cy, r);
        glow.addColorStop(0, m.type === 'firework' ? `rgba(255, 162, 198, ${0.32 * vis})` : `rgba(255, 168, 76, ${0.30 * vis})`);
        glow.addColorStop(0.6, `rgba(255, 128, 64, ${0.10 * vis})`);
        glow.addColorStop(1, 'rgba(255, 120, 48, 0)');
        ctx.fillStyle = glow;
        ctx.beginPath();
        ctx.arc(m.spanCx, m.cy, r, 0, TAU);
        ctx.fill();
        ctx.restore();
      } else if (m.type === 'time') {
        const strokeCol = isLight ? 'rgba(34, 46, 82, 0.24)' : 'rgba(220, 234, 255, 0.26)';
        for (let k = 0; k < 2; k++) {
          const ringP = frame.reduced ? (0.45 + k * 0.28) : ((age * 0.42 + k * 0.5) % 1);
          const rad = size * (0.56 + ringP * 0.68);
          ctx.strokeStyle = strokeCol;
          ctx.lineWidth = Math.max(1.2, size * 0.014);
          ctx.globalAlpha = vis * (1 - ringP) * 0.85;
          ctx.beginPath();
          ctx.arc(m.spanCx, m.cy, rad, 0, TAU);
          ctx.stroke();
        }
      } else if (m.type === 'drop') {
        const ringP = frame.reduced ? 0.55 : clamp((age - 0.12) / 0.85);
        if (ringP > 0 && ringP < 1) {
          ctx.strokeStyle = isLight ? 'rgba(34, 46, 82, 0.28)' : 'rgba(235, 244, 255, 0.36)';
          ctx.lineWidth = Math.max(1.2, size * 0.014);
          ctx.globalAlpha = vis * (1 - ringP);
          ctx.beginPath();
          ctx.ellipse(m.spanCx, m.cy + size * 0.62, size * (0.28 + ringP * 0.72), size * (0.06 + ringP * 0.11), 0, 0, TAU);
          ctx.stroke();
        }
      } else if (m.type === 'heart') {
        const beat = frame.reduced ? 0.4 : Math.exp(-Math.pow(((age * 1.25) % 1) - 0.16, 2) / 0.015);
        const r = size * (0.78 + beat * 0.38);
        ctx.save();
        ctx.globalCompositeOperation = isLight ? 'multiply' : 'screen';
        const aura = ctx.createRadialGradient(m.spanCx, m.cy, 0, m.spanCx, m.cy, r);
        aura.addColorStop(0, `rgba(255, 168, 196, ${0.28 * vis * (0.4 + 0.6 * beat)})`);
        aura.addColorStop(1, 'rgba(255, 168, 196, 0)');
        ctx.fillStyle = aura;
        ctx.beginPath();
        ctx.arc(m.spanCx, m.cy, r, 0, TAU);
        ctx.fill();
        ctx.restore();
      } else if (m.type === 'dream') {
        const r = size * 1.02;
        ctx.save();
        ctx.globalCompositeOperation = isLight ? 'multiply' : 'screen';
        const aura = ctx.createRadialGradient(m.spanCx, m.cy, 0, m.spanCx, m.cy, r);
        aura.addColorStop(0, `rgba(176, 166, 255, ${0.24 * vis})`);
        aura.addColorStop(1, 'rgba(176, 166, 255, 0)');
        ctx.fillStyle = aura;
        ctx.beginPath();
        ctx.arc(m.spanCx, m.cy, r, 0, TAU);
        ctx.fill();
        ctx.restore();
      }
    }
    ctx.restore();
  }

  // Vivid uses a single annotated picture per motif. Poetic keeps the abstract light and line work.
  function drawFront(ctx, frame, plan, stage, timing, motifs, fxMode) {
    if (fxMode === 'off' || !motifs.length) return;
    if (fxMode === 'cute') {
      for (const motif of motifs) {
        window.focusEmojiStickers.draw(ctx, motif, motifState(motif, timing, frame), frame, stage);
      }
      return;
    }
    const isLight = stage.polarity === 'light';
    const size = plan.size;
    const t = frame.reduced ? 0 : frame.t;
    const lowCostFx = resolveFxPerfTier() === 'minimal' || resolveFxPerfTier() === 'efficiency';
    const accentStroke = isLight ? 'rgba(28, 38, 72, 0.58)' : 'rgba(242, 249, 255, 0.88)';
    const goldSpark = isLight ? '#e88b28' : '#fff4c8';

    ctx.save();
    for (const m of motifs) {
      const { vis, age } = motifState(m, timing, frame);
      if (vis < 0.01) continue;
      const pop = frame.reduced ? 1 : springPop(age / 0.50);
      const dirY = m.anchorDir || -1;
      const clearY = m.cy + dirY * size * 0.78;
      const isBelow = dirY > 0;

      if (m.type === 'wind') {
        // Breeze ribbons sweep cleanly ABOVE & BELOW "风" — zero stroke occlusion!
        const sweep = frame.reduced ? 0.55 : ((age * 0.82) % 1.48);
        const ribbonVis = vis * smooth(sweep / 0.22) * (1 - smooth((sweep - 0.96) / 0.46));
        if (ribbonVis > 0.01) {
          ctx.save();
          ctx.strokeStyle = accentStroke;
          if (!lowCostFx) {
            ctx.shadowColor = isLight ? 'rgba(28, 38, 72, 0.14)' : 'rgba(180, 232, 255, 0.54)';
            ctx.shadowBlur = size * 0.10;
          }
          ctx.lineCap = 'round';
          for (let r = 0; r < 2; r++) {
            const ox = m.cx - size * 0.88 + sweep * size * 0.92;
            const oy = m.cy + (r === 0 ? -size * 0.68 : size * 0.66) + Math.sin(t * 4 + r) * size * 0.03;
            const len = size * (r === 0 ? 0.78 : 0.56);
            const curlR = size * (r === 0 ? 0.12 : 0.09);
            ctx.lineWidth = Math.max(1.7, size * (r === 0 ? 0.026 : 0.019));
            ctx.globalAlpha = ribbonVis * (r === 0 ? 0.92 : 0.72);
            ctx.beginPath();
            ctx.moveTo(ox, oy);
            ctx.bezierCurveTo(ox + len * 0.35, oy - size * 0.09, ox + len * 0.78, oy, ox + len, oy);
            // Smooth G1-tangent curl curving AWAY from the glyph ink!
            const curlSign = r === 0 ? -1 : 1;
            ctx.arc(ox + len, oy + curlSign * curlR, curlR, curlSign < 0 ? Math.PI * 0.5 : -Math.PI * 0.5, curlSign < 0 ? -Math.PI * 0.92 : Math.PI * 0.92, curlSign < 0);
            ctx.stroke();
          }
          ctx.restore();
        }
      } else if (m.type === 'bright') {
        const flash = frame.reduced ? 0.65 : Math.exp(-Math.pow((age - 0.22) / 0.42, 2));
        const flareR = size * (0.20 + 0.26 * flash) * clamp(pop, 0.3, 1.15);
        drawSparkle(ctx, m.cx + size * 0.54, m.cy - size * 0.58, flareR, vis * (0.62 + 0.38 * flash), goldSpark, t * 0.6);
        drawSparkle(ctx, m.cx - size * 0.56, m.cy + size * 0.48, flareR * 0.52, vis * (0.50 + 0.45 * flash), goldSpark, -t * 0.8);
      } else if (m.type === 'beam') {
        for (let k = 0; k < 5; k++) {
          const ph = (t * 0.55 + k * 0.23) % 1;
          const mx = m.cx + (k - 2) * size * 0.26 + Math.sin(t * 1.8 + k * 2.1) * size * 0.08;
          const my = m.cy - size * 0.84 + ph * size * 1.25;
          const ma = vis * Math.sin(Math.PI * ph) * 0.80;
          drawSparkle(ctx, mx, my, size * (0.052 + (k % 2) * 0.030), ma, goldSpark, t + k);
        }
      } else if (m.type === 'meteor') {
        // Luminous diagonal shooting star streaking cleanly across the open sky above "流星" (high visible duty cycle)
        const cyc = frame.reduced ? 0.55 : ((age * 0.58) % 1.18);
        const p = clamp(cyc / 1.05);
        const streakVis = vis * smooth(p / 0.14) * (1 - smooth((p - 0.78) / 0.22));
        if (streakVis > 0.01) {
          const x0 = m.spanCx - size * 1.38;
          const y0 = m.cy - size * 1.38;
          const hx = x0 + p * size * 2.75;
          const hy = y0 + p * size * 0.74;
          const tx = hx - size * 0.92;
          const ty = hy - size * 0.25;
          ctx.save();
          const grad = ctx.createLinearGradient(tx, ty, hx, hy);
          grad.addColorStop(0, 'rgba(255,255,255,0)');
          grad.addColorStop(0.65, isLight ? `rgba(76,128,224,${0.55 * streakVis})` : `rgba(176,226,255,${0.72 * streakVis})`);
          grad.addColorStop(1, isLight ? `rgba(244,162,48,${0.95 * streakVis})` : `rgba(255,252,236,${0.98 * streakVis})`);
          ctx.strokeStyle = grad;
          ctx.lineWidth = Math.max(2.0, size * 0.028);
          ctx.lineCap = 'round';
          ctx.beginPath();
          ctx.moveTo(tx, ty);
          ctx.lineTo(hx, hy);
          ctx.stroke();
          drawSparkle(ctx, hx, hy, size * 0.17, streakVis, isLight ? '#eb8f24' : '#ffffff', t * 3.0);
          ctx.restore();
        }
      } else if (m.type === 'firework') {
        // Colorful 10-ray firework blooming cleanly in the open sky above "烟花" (continuous graceful bloom)
        const cyc = frame.reduced ? 0.50 : ((age * 0.60) % 1.18);
        const p = clamp(cyc / 1.10);
        const burstVis = vis * smooth(p / 0.10) * (1 - smooth((p - 0.64) / 0.36));
        if (burstVis > 0.01) {
          const bx = m.spanCx + size * 0.10 * m.corner;
          const by = m.cy + (isBelow ? size * 0.98 : -size * 1.02);
          const palette = isLight ? ['#e84a76', '#ea8f22', '#2c96e6', '#9258e2'] : ['#ff78a8', '#ffd872', '#7ce6ff', '#c89eff'];
          ctx.save();
          ctx.lineCap = 'round';
          const rays = 10;
          const easeP = 1 - Math.pow(1 - p, 2.4);
          for (let k = 0; k < rays; k++) {
            const ang = (k / rays) * TAU + 0.18;
            const rInner = size * (0.08 + easeP * 0.20);
            const rOuter = size * (0.15 + easeP * 0.44);
            const grav = p * p * size * 0.12;
            ctx.strokeStyle = palette[k % palette.length];
            ctx.lineWidth = Math.max(1.5, size * 0.022 * (1 - p * 0.4));
            ctx.globalAlpha = burstVis;
            ctx.beginPath();
            ctx.moveTo(bx + Math.cos(ang) * rInner, by + Math.sin(ang) * rInner + grav * 0.5);
            ctx.lineTo(bx + Math.cos(ang) * rOuter, by + Math.sin(ang) * rOuter + grav);
            ctx.stroke();
            ctx.fillStyle = '#ffffff';
            ctx.beginPath();
            ctx.arc(bx + Math.cos(ang) * rOuter, by + Math.sin(ang) * rOuter + grav, Math.max(1.2, size * 0.018 * (1 - p * 0.5)), 0, TAU);
            ctx.fill();
          }
          ctx.restore();
        }
      } else if (m.type === 'rainbow') {
        drawSparkle(ctx, m.spanCx - m.spanW * 0.50, m.cy - size * 0.66, size * 0.12 * pop, vis * 0.9, '#ffd2ea', t * 0.8);
        drawSparkle(ctx, m.spanCx + m.spanW * 0.50, m.cy - size * 0.62, size * 0.10 * pop, vis * 0.85, '#b8efff', -t * 0.9);
      } else if (m.type === 'bolt') {
        // Jagged lightning bolt crackles cleanly outside the left edge of "触电", never crossing strokes!
        const flash = frame.reduced ? 0.85 : (0.52 + 0.48 * Math.pow(0.5 + 0.5 * Math.sin(t * 10.5), 3));
        const bx = m.spanCx - m.spanW * 0.58;
        const by = m.cy - size * 0.62;
        ctx.save();
        ctx.strokeStyle = isLight ? '#e88e12' : '#fff08a';
        if (!lowCostFx) {
          ctx.shadowColor = isLight ? 'rgba(232,142,18,0.45)' : 'rgba(130,236,255,0.85)';
          ctx.shadowBlur = size * 0.14;
        }
        ctx.lineWidth = Math.max(2.0, size * 0.028);
        ctx.lineJoin = 'round';
        ctx.lineCap = 'round';
        ctx.globalAlpha = vis * flash;
        ctx.beginPath();
        ctx.moveTo(bx + size * 0.14, by);
        ctx.lineTo(bx - size * 0.04, by + size * 0.28);
        ctx.lineTo(bx + size * 0.12, by + size * 0.28);
        ctx.lineTo(bx - size * 0.08, by + size * 0.62);
        ctx.stroke();
        ctx.restore();
      } else if (m.type === 'butterfly') {
        // Balanced butterfly duet: flapping vector butterfly on LEFT upper sky, 🦋 sticker on RIGHT upper sky!
        const fx = m.spanCx - m.spanW * 0.46 + Math.sin(t * 2.2) * size * 0.18;
        const fy = clearY + dirY * size * 0.08 + Math.sin(t * 4.4) * size * 0.07;
        drawButterfly(
          ctx, fx, fy, size * 0.23 * pop, t * 11.5,
          Math.cos(t * 2.2) * 0.26, vis * 0.94,
          isLight ? '#6488ee' : '#96d8ff',
          isLight ? '#d86ea8' : '#ffb8e2'
        );
      } else if (m.type === 'planet') {
        const rx = m.spanW * 0.68;
        const ry = size * 0.30;
        ctx.save();
        ctx.translate(m.spanCx, m.cy);
        ctx.rotate(-0.24);
        ctx.strokeStyle = isLight ? `rgba(88, 72, 184, ${0.52 * vis})` : `rgba(218, 228, 255, ${0.72 * vis})`;
        ctx.lineWidth = Math.max(1.8, size * 0.025);
        ctx.beginPath();
        ctx.ellipse(0, 0, rx, ry, 0, 0, Math.PI);
        ctx.stroke();
        const ang = frame.reduced ? 0.6 : (t * 1.85) % TAU;
        const mx = Math.cos(ang) * rx;
        const my = Math.sin(ang) * ry;
        ctx.fillStyle = isLight ? '#eb9224' : '#fff4c8';
        if (!lowCostFx) {
          ctx.shadowColor = isLight ? 'rgba(235,146,36,0.4)' : 'rgba(255,240,188,0.85)';
          ctx.shadowBlur = size * 0.10;
        }
        ctx.beginPath();
        ctx.arc(mx, my, Math.max(2.4, size * 0.042), 0, TAU);
        ctx.fill();
        ctx.restore();
      } else if (m.type === 'sun') {
        ctx.save();
        ctx.strokeStyle = isLight ? `rgba(232,138,32,${0.56 * vis})` : `rgba(255,232,150,${0.72 * vis})`;
        ctx.lineWidth = Math.max(1.5, size * 0.020);
        ctx.lineCap = 'round';
        for (let k = 0; k < 6; k++) {
          const ang = -Math.PI * 0.85 + (k / 5) * Math.PI * 0.70 + Math.sin(t * 1.4) * 0.06;
          const r1 = size * 0.64;
          const r2 = size * 0.84;
          ctx.beginPath();
          ctx.moveTo(m.spanCx + Math.cos(ang) * r1, m.cy + Math.sin(ang) * r1);
          ctx.lineTo(m.spanCx + Math.cos(ang) * r2, m.cy + Math.sin(ang) * r2);
          ctx.stroke();
        }
        ctx.restore();
      } else if (m.type === 'coffee') {
        ctx.save();
        ctx.strokeStyle = isLight ? `rgba(116, 76, 48, ${0.46 * vis})` : `rgba(255, 240, 224, ${0.68 * vis})`;
        ctx.lineWidth = Math.max(1.6, size * 0.022);
        ctx.lineCap = 'round';
        for (let s = 0; s < 2; s++) {
          const phase = frame.reduced ? (0.4 + s * 0.3) : ((t * 0.72 + s * 0.5) % 1);
          const sx = isBelow
            ? (m.spanCx + m.spanW * 0.42 + (s === 0 ? -size * 0.18 : size * 0.14))
            : (m.spanCx + (s === 0 ? -size * 0.22 : size * 0.16));
          const sy = isBelow
            ? (m.cy + size * 0.96 - phase * size * 0.10)
            : (m.cy - size * 0.62 - phase * size * 0.20);
          const riseH = isBelow ? size * 0.22 : size * 0.42;
          ctx.globalAlpha = vis * Math.sin(Math.PI * phase) * 0.88;
          ctx.beginPath();
          ctx.moveTo(sx, sy);
          ctx.bezierCurveTo(
            sx - size * 0.09, sy - riseH * 0.35,
            sx + size * 0.09, sy - riseH * 0.68,
            sx - size * 0.03, sy - riseH
          );
          ctx.stroke();
        }
        ctx.restore();
      } else if (m.type === 'bubble') {
        ctx.save();
        for (let k = 0; k < 5; k++) {
          const p = frame.reduced ? (0.25 + k * 0.16) : ((t * 0.65 + k * 0.21) % 1);
          const bx = m.spanCx + (k - 2) * size * 0.32 + Math.sin(t * 3.0 + k * 1.9) * size * 0.08;
          const by = (isBelow ? m.cy + size * 0.62 : m.cy - size * 0.52) - p * size * 0.72;
          const br = Math.max(2.8, size * (0.050 + (k % 3) * 0.024));
          const ba = vis * Math.sin(Math.PI * p) * 0.86;
          ctx.globalAlpha = ba;
          ctx.strokeStyle = isLight ? 'rgba(46, 134, 214, 0.72)' : 'rgba(196, 240, 255, 0.88)';
          ctx.lineWidth = Math.max(1.2, size * 0.016);
          ctx.beginPath();
          ctx.arc(bx, by, br, 0, TAU);
          ctx.stroke();
          ctx.fillStyle = isLight ? 'rgba(255,255,255,0.85)' : '#ffffff';
          ctx.beginPath();
          ctx.arc(bx - br * 0.32, by - br * 0.32, br * 0.22, 0, TAU);
          ctx.fill();
        }
        ctx.restore();
      } else if (m.type === 'music') {
        ctx.save();
        ctx.textAlign = 'center';
        ctx.textBaseline = 'middle';
        ctx.font = `700 ${Math.round(Math.max(15, size * 0.25))}px "Segoe UI Symbol","Noto Sans SC",sans-serif`;
        const notes = ['♪', '♫', '♪'];
        for (let k = 0; k < 3; k++) {
          const p = frame.reduced ? (0.3 + k * 0.22) : ((t * 0.62 + k * 0.34) % 1);
          const nx = m.spanCx + (k - 1) * size * 0.44 + Math.sin(p * Math.PI * 2 + k) * size * 0.09;
          const ny = isBelow
            ? (m.cy + size * 0.62 + p * size * 0.45)
            : (m.cy - size * 0.58 - p * size * 0.56);
          ctx.globalAlpha = vis * Math.sin(Math.PI * p) * 0.92;
          ctx.fillStyle = isLight ? '#2a4a9e' : (k === 1 ? '#ffd898' : '#b8e8ff');
          ctx.fillText(notes[k], nx, ny);
        }
        ctx.restore();
      } else if (m.type === 'dream') {
        ctx.save();
        ctx.textAlign = 'center';
        ctx.textBaseline = 'middle';
        const zs = ['z', 'Z', 'Z'];
        for (let k = 0; k < 3; k++) {
          const p = frame.reduced ? (0.28 + k * 0.25) : ((t * 0.46 + k * 0.33) % 1);
          const zx = m.spanCx - m.spanW * 0.36 + p * size * 0.34 + Math.sin(p * 4 + k) * size * 0.05;
          const zy = (isBelow ? m.cy + size * 0.66 : m.cy - size * 0.58) + dirY * p * size * 0.52;
          const fs = Math.round(Math.max(12, size * (0.16 + p * 0.11)));
          ctx.font = `700 ${fs}px "Segoe UI","Noto Sans SC",sans-serif`;
          ctx.fillStyle = isLight ? '#4f589e' : '#ddd6ff';
          ctx.globalAlpha = vis * Math.sin(Math.PI * p) * 0.88;
          ctx.fillText(zs[k], zx, zy);
        }
        ctx.restore();
      } else if (m.type === 'letter') {
        // Folded white paper airplane soaring along a curved dotted arc cleanly ABOVE "纸飞机"!
        const rawCyc = frame.reduced ? 0.78 : ((age * 0.45) % 1.35);
        const p = 0.16 + 0.84 * smooth(clamp(rawCyc / 1.05));
        const trailVis = vis * (0.38 + 0.62 * smooth(rawCyc / 0.20));
        if (trailVis > 0.01) {
          const x0 = m.spanCx - m.spanW * 0.52;
          const y0 = m.cy + dirY * size * 0.64;
          const x1 = m.spanCx + m.spanW * 0.40;
          const y1 = m.cy + dirY * size * 0.92;
          const cx = m.spanCx;
          const cy = m.cy + dirY * size * 1.20;
          ctx.save();
          ctx.strokeStyle = isLight ? 'rgba(36,56,118,0.58)' : 'rgba(242,248,255,0.82)';
          if (!lowCostFx) {
            ctx.shadowColor = isLight ? 'rgba(255,255,255,0.5)' : 'rgba(6,10,24,0.55)';
            ctx.shadowBlur = size * 0.08;
          }
          ctx.lineWidth = Math.max(1.6, size * 0.022);
          ctx.setLineDash([size * 0.07, size * 0.065]);
          ctx.globalAlpha = trailVis * 0.90;
          ctx.beginPath();
          for (let s = 0; s <= 18; s++) {
            const u = (s / 18) * p;
            const px = (1 - u) * (1 - u) * x0 + 2 * (1 - u) * u * cx + u * u * x1;
            const py = (1 - u) * (1 - u) * y0 + 2 * (1 - u) * u * cy + u * u * y1;
            if (s === 0) ctx.moveTo(px, py); else ctx.lineTo(px, py);
          }
          ctx.stroke();
          ctx.setLineDash([]);
          const px = (1 - p) * (1 - p) * x0 + 2 * (1 - p) * p * cx + p * p * x1;
          const py = (1 - p) * (1 - p) * y0 + 2 * (1 - p) * p * cy + p * p * y1;
          const dx = 2 * (1 - p) * (cx - x0) + 2 * p * (x1 - cx);
          const dy = 2 * (1 - p) * (cy - y0) + 2 * p * (y1 - cy);
          const ang = Math.atan2(dy, dx);
          ctx.translate(px, py);
          ctx.rotate(ang);
          ctx.fillStyle = isLight ? '#24356e' : '#ffffff';
          ctx.globalAlpha = trailVis * 0.98;
          const ps = size * 0.21;
          ctx.beginPath();
          ctx.moveTo(ps, 0);
          ctx.lineTo(-ps * 0.82, -ps * 0.58);
          ctx.lineTo(-ps * 0.40, 0);
          ctx.lineTo(-ps * 0.82, ps * 0.58);
          ctx.closePath();
          ctx.fill();
          ctx.restore();
        }
      } else if (m.type === 'pet') {
        const p1 = frame.reduced ? 1 : springPop(age / 0.45);
        const p2 = frame.reduced ? 1 : springPop((age - 0.16) / 0.45);
        const pawCol = isLight ? 'rgba(92, 68, 56, 0.58)' : 'rgba(255, 226, 232, 0.84)';
        drawPaw(ctx, m.spanCx - m.spanW * 0.42, clearY + dirY * size * 0.04, size * 0.11 * p1, -0.28, vis * 0.88, pawCol);
        drawPaw(ctx, m.spanCx - m.spanW * 0.14, clearY + dirY * size * 0.14, size * 0.095 * p2, 0.22, vis * 0.78, pawCol);
      } else if (m.type === 'hug') {
        drawSparkle(ctx, m.spanCx, clearY - dirY * size * 0.06 - Math.sin(t * 2.6) * size * 0.04, size * 0.12 * pop, vis * 0.9, '#ffb8cc', t * 0.4);
      } else if (m.type === 'shatter') {
        ctx.save();
        for (let k = 0; k < 5; k++) {
          const p = frame.reduced ? 0.55 : clamp((age + k * 0.08) * 0.55);
          const dir = k % 2 === 0 ? 1 : -1;
          const sx = m.spanCx + dir * (size * 0.48 + p * size * 0.52);
          const sy = m.cy + (k - 2) * size * 0.20 + p * p * size * 0.34;
          ctx.save();
          ctx.translate(sx, sy);
          ctx.rotate(t * 1.4 * dir + k);
          ctx.globalAlpha = vis * (1 - p * 0.55) * 0.85;
          ctx.fillStyle = isLight ? 'rgba(66, 98, 152, 0.55)' : 'rgba(210, 236, 255, 0.80)';
          const r = Math.max(2.5, size * 0.052);
          ctx.beginPath();
          ctx.moveTo(0, -r);
          ctx.lineTo(r * 0.85, r * 0.4);
          ctx.lineTo(-r * 0.65, r * 0.8);
          ctx.closePath();
          ctx.fill();
          ctx.restore();
        }
        ctx.restore();
      } else if (m.type === 'ring') {
        ctx.save();
        ctx.strokeStyle = isLight ? 'rgba(34, 62, 132, 0.54)' : 'rgba(182, 232, 255, 0.78)';
        ctx.lineWidth = Math.max(1.5, size * 0.020);
        ctx.lineCap = 'round';
        for (const side of [-1, 1]) {
          for (let k = 0; k < 2; k++) {
            const p = frame.reduced ? (0.4 + k * 0.3) : ((t * 1.6 + k * 0.5) % 1);
            const rx = m.spanCx + side * (m.spanW * 0.54 + p * size * 0.14);
            ctx.globalAlpha = vis * (1 - p) * 0.88;
            ctx.beginPath();
            ctx.arc(rx, m.cy, size * (0.16 + k * 0.10 + p * 0.12), side > 0 ? -0.7 : Math.PI - 0.7, side > 0 ? 0.7 : Math.PI + 0.7);
            ctx.stroke();
          }
        }
        ctx.restore();
      } else if (m.type === 'spin') {
        ctx.save();
        ctx.strokeStyle = isLight ? 'rgba(66, 86, 168, 0.48)' : 'rgba(218, 232, 255, 0.70)';
        ctx.lineWidth = Math.max(1.5, size * 0.020);
        ctx.lineCap = 'round';
        ctx.globalAlpha = vis * 0.85;
        ctx.beginPath();
        ctx.arc(m.spanCx, m.cy, size * 0.74, t * 1.4, t * 1.4 + Math.PI * 0.72);
        ctx.stroke();
        ctx.restore();
      } else if (m.type === 'secret') {
        ctx.save();
        for (let k = 0; k < 3; k++) {
          const pulse = frame.reduced ? 0.8 : (0.35 + 0.65 * Math.pow(0.5 + 0.5 * Math.sin(t * 3.4 - k * 0.9), 2));
          ctx.fillStyle = isLight ? '#485488' : '#dce6ff';
          ctx.globalAlpha = vis * pulse;
          ctx.beginPath();
          ctx.arc(m.spanCx - m.spanW * 0.46 - k * size * 0.14, clearY + dirY * k * size * 0.04, Math.max(2, size * 0.030), 0, TAU);
          ctx.fill();
        }
        ctx.restore();
      } else if (m.type === 'lucky') {
        for (let k = 0; k < 4; k++) {
          const ph = k * 1.6;
          const tw = frame.reduced ? 0.85 : (0.45 + 0.55 * Math.pow(0.5 + 0.5 * Math.sin(t * 4.8 + ph), 2));
          drawSparkle(ctx, m.spanCx + (k - 1.5) * size * 0.48, m.cy + (k % 2 === 0 ? -size * 0.68 : size * 0.64), size * 0.12 * pop * tw, vis * tw, '#ffe072', t * 0.7 + k);
        }
      } else if (m.type === 'star') {
        const spots = [
          [-0.64, -0.66, 0.14, 0.0],
          [0.64, -0.64, 0.16, 1.4],
          [-0.50, 0.64, 0.10, 2.7],
          [0.54, 0.60, 0.12, 4.1],
        ];
        for (const [ox, oy, radF, ph] of spots) {
          const tw = frame.reduced ? 0.8 : 0.45 + 0.55 * Math.pow(0.5 + 0.5 * Math.sin(t * 4.4 + ph), 2);
          drawSparkle(ctx, m.spanCx + ox * m.spanW * 0.62, m.cy + oy * size, size * radF * pop * tw, vis * tw, goldSpark, t * 0.5 + ph);
        }
      } else if (m.type === 'cloud') {
        ctx.fillStyle = isLight ? 'rgba(60,80,120,0.12)' : 'rgba(235,244,255,0.16)';
        ctx.globalAlpha = vis;
        ctx.beginPath();
        ctx.ellipse(m.cx, clearY, size * 0.36, size * 0.12, 0, 0, TAU);
        ctx.fill();
      } else if (m.type === 'wave') {
        ctx.save();
        ctx.strokeStyle = isLight ? 'rgba(30, 86, 136, 0.44)' : 'rgba(175, 228, 255, 0.58)';
        ctx.lineWidth = Math.max(1.5, size * 0.021);
        ctx.lineCap = 'round';
        ctx.globalAlpha = vis * 0.88;
        const wSpan = m.spanW * 0.92;
        const baseY = m.cy + size * 0.64;
        ctx.beginPath();
        for (let s = 0; s <= 24; s++) {
          const u = s / 24;
          const x = m.spanCx - wSpan * 0.5 + u * wSpan;
          const y = baseY + Math.sin(u * TAU * 1.6 - t * 3.4) * size * 0.046;
          if (s === 0) ctx.moveTo(x, y); else ctx.lineTo(x, y);
        }
        ctx.stroke();
        ctx.restore();
      } else if (m.type === 'night') {
        drawSparkle(ctx, m.spanCx - m.spanW * 0.44, clearY, size * 0.11 * pop, vis * 0.82, isLight ? '#526296' : '#dce6ff', t * 0.4);
      } else if (m.type === 'fire') {
        for (let k = 0; k < 5; k++) {
          const p = frame.reduced ? (k * 0.2 + 0.2) : ((t * 0.72 + k * 0.21) % 1);
          const ex = m.spanCx + (k - 2) * size * 0.22 + Math.sin(t * 3.2 + k * 2) * size * 0.07;
          const ey = m.cy - size * 0.56 - p * size * 0.62;
          ctx.fillStyle = k % 2 === 0 ? '#ffe09c' : '#ff9848';
          ctx.globalAlpha = vis * Math.sin(Math.PI * p) * 0.92;
          ctx.beginPath();
          ctx.arc(ex, ey, Math.max(1.5, size * 0.024 * (1 - p * 0.4)), 0, TAU);
          ctx.fill();
        }
      } else if (m.type === 'rain') {
        ctx.save();
        ctx.strokeStyle = isLight ? 'rgba(54, 96, 152, 0.50)' : 'rgba(186, 224, 255, 0.66)';
        ctx.lineWidth = Math.max(1.4, size * 0.017);
        ctx.lineCap = 'round';
        for (let k = 0; k < 4; k++) {
          const p = frame.reduced ? 0.5 : ((t * 1.35 + k * 0.27) % 1);
          const rx = m.spanCx + (k - 1.5) * size * 0.34 - p * size * 0.14;
          const ry = m.cy - size * 0.90 + p * size * 1.40;
          ctx.globalAlpha = vis * Math.sin(Math.PI * p) * 0.85;
          ctx.beginPath();
          ctx.moveTo(rx, ry);
          ctx.lineTo(rx - size * 0.05, ry + size * 0.18);
          ctx.stroke();
        }
        ctx.restore();
      } else if (m.type === 'flower') {
        ctx.save();
        const petalCol = m.id === 'sunflower' ? '#eeb643' : m.id === 'rose' ? '#ff7c98' : '#ffb8d4';
        for (let k = 0; k < 4; k++) {
          const p = frame.reduced ? (0.25 + k * 0.18) : ((t * 0.52 + k * 0.26) % 1);
          const px = m.spanCx + (k - 1.5) * size * 0.38 + Math.sin(t * 2.4 + k * 1.8) * size * 0.14 - p * size * 0.22;
          const py = m.cy - size * 0.88 + p * size * 1.50;
          ctx.save();
          ctx.translate(px, py);
          ctx.rotate(t * 1.8 + k * 1.3);
          ctx.globalAlpha = vis * Math.sin(Math.PI * p) * 0.88;
          ctx.fillStyle = petalCol;
          ctx.beginPath();
          ctx.ellipse(0, 0, Math.max(2.6, size * 0.052), Math.max(1.5, size * 0.030), 0, 0, TAU);
          ctx.fill();
          ctx.restore();
        }
        ctx.restore();
      } else if (m.type === 'snow') {
        ctx.save();
        for (let k = 0; k < 5; k++) {
          const p = frame.reduced ? (0.2 + k * 0.16) : ((t * 0.44 + k * 0.21) % 1);
          const sx = m.spanCx + (k - 2) * size * 0.34 + Math.sin(t * 2.0 + k * 1.7) * size * 0.12;
          const sy = m.cy - size * 0.88 + p * size * 1.52;
          drawSparkle(ctx, sx, sy, Math.max(2.8, size * 0.050), vis * Math.sin(Math.PI * p) * 0.90, isLight ? '#5a8cd8' : '#e6f7ff', t * 0.9 + k);
        }
        ctx.restore();
      }
    }
    ctx.restore();
  }

  window.focusSemanticFX = {
    analyze,
    release(plan) {
      for (const motif of motifsByLayout.get(plan) || []) {
        if (motif.plate) motif.plate.width = motif.plate.height = 0;
      }
      motifsByLayout.delete(plan);
    },
    detectLabels: catalog.select,
    computeGlyphMods,
    drawBack,
    drawFront,
    SHOWCASE_PRESETS: catalog.presets,
    RANDOM_POOL: catalog.randomPool,
    ARCHETYPE_COUNT: catalog.archetypeCount,
  };
})();
