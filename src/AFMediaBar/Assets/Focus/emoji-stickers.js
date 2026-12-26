// Place lyric stickers once per text layout, then animate each image around its reserved spot.
(() => {
  'use strict';

  const TAU = Math.PI * 2;
  const clamp = (value, low, high) => Math.max(low, Math.min(high, value));
  const smooth = value => { const t = clamp(value, 0, 1); return t * t * (3 - 2 * t); };
  const stampCache = new Map();

  function stampFor(emoji) {
    if (stampCache.has(emoji)) return stampCache.get(emoji);
    const canvas = document.createElement('canvas');
    canvas.width = canvas.height = 144;
    const ink = canvas.getContext('2d');
    ink.font = '112px "Segoe UI Emoji","Apple Color Emoji","Noto Color Emoji",sans-serif';
    ink.textAlign = 'left';
    ink.textBaseline = 'alphabetic';
    const m = ink.measureText(emoji);
    const width = m.actualBoundingBoxLeft + m.actualBoundingBoxRight;
    const height = m.actualBoundingBoxAscent + m.actualBoundingBoxDescent;
    const fit = 132 / Math.max(width, height, 1);
    ink.translate(72, 72);
    ink.scale(fit, fit);
    ink.fillText(emoji, (m.actualBoundingBoxLeft - m.actualBoundingBoxRight) / 2,
      (m.actualBoundingBoxAscent - m.actualBoundingBoxDescent) / 2);
    if (stampCache.size >= 32) {
      const first = stampCache.keys().next().value;
      const old = stampCache.get(first);
      old.width = old.height = 1;
      stampCache.delete(first);
    }
    stampCache.set(emoji, canvas);
    return canvas;
  }

  function overlaps(a, b) {
    return a.left < b.right && a.right > b.left && a.top < b.bottom && a.bottom > b.top;
  }

  // The whole gesture fits this envelope, including the little trail and entrance overshoot.
  // Reserving it before playback keeps neighbouring stickers still as their words enter or leave.
  function place(plan, motifs) {
    if (!motifs.length) return;
    const { size, w, h } = plan;
    const ink = plan.glyphs.flatMap(g => g.inkBounds ? [g.inkBounds] : []);
    if (!ink.length) return;
    const taken = [];
    const padding = Math.max(1.5, size * 0.095);
    const margin = Math.max(3, size * 0.14);
    const top = Math.min(...ink.map(r => r.top));
    const bottom = Math.max(...ink.map(r => r.bottom));
    // The translation begins immediately below the last ink row, including
    // when the stage has been scaled to fit a narrow window.
    const floor = plan.hasTranslation ? Math.min(bottom, h - margin) : h - margin;
    const ranked = [...motifs].sort((a, b) => b.priority - a.priority || a.start - b.start);
    for (const [i, motif] of ranked.entries()) {
      const focus = plan.glyphs[motif.focusIndex];
      const bounds = focus.inkBounds;
      if (!bounds) continue;
      const preferred = motif.anchorDir;
      const anchorX = clamp(motif.spanCx, focus.cx - size * 0.65, focus.cx + size * 0.65);
      const nominal = clamp(size * (i === 0 ? 0.55 : 0.47), 12, 62);
      // Interior rows can use the gap on either side. A compact mark there is preferable
      // to sending it to a distant word. Only use the outside margin if both gaps are full.
      const interior = motif.row > 0 && (motif.row < plan.rows - 1 || plan.hasTranslation);
      for (const shelf of interior ? ['word', 'compact', 'outside'] : ['word', 'outside']) {
        if (motif.sticker) break;
        const compact = shelf === 'compact';
        for (const ratio of compact ? [0.86, 0.72, 0.60] : [1, 0.82]) {
          if (motif.sticker) break;
          const px = Math.max(7, nominal * ratio);
          const rx = px * (compact ? 0.62 : 1.12);
          const ry = px * (compact ? 0.62 : 0.95);
          if (2 * (margin + rx) > w) continue;
          for (const side of [preferred, -preferred]) {
            const edge = shelf === 'outside' ? (side < 0 ? top : bottom) : (side < 0 ? bounds.top : bounds.bottom);
            const y = edge + side * (ry + (compact ? Math.min(padding, 1.4) : padding));
            if (y - ry < margin || y + ry > floor) continue;
            for (const shift of [0, 0.42, -0.42, 0.82, -0.82]) {
              const x = clamp(anchorX + size * shift, margin + rx, w - margin - rx);
              const rect = { left: x - rx, right: x + rx, top: y - ry, bottom: y + ry };
              if (ink.some(r => overlaps(rect, r)) || taken.some(r => overlaps(rect, r))) continue;
              motif.sticker = { x, y, px, side, rect, compact, primary: i === 0 };
              taken.push(rect);
              break;
            }
            if (motif.sticker) break;
          }
        }
      }
    }
  }

  const gestures = {
    meteor: 'glide', letter: 'glide', wind: 'drift', cloud: 'drift', wave: 'drift',
    butterfly: 'drift', planet: 'orbit', spin: 'orbit', time: 'orbit',
    coffee: 'rest', dream: 'rest', secret: 'rest', night: 'rest', hug: 'rest',
    pet: 'hop', lucky: 'hop', music: 'beat', heart: 'beat', ring: 'chime', bolt: 'chime',
    rain: 'fall', drop: 'fall', snow: 'fall', bubble: 'rise', fire: 'rise', sun: 'rise',
    flower: 'bloom', firework: 'bloom', star: 'bloom', bright: 'bloom', beam: 'bloom',
    rainbow: 'bloom', shatter: 'chime',
  };

  function gesturePose(m, age, still) {
    if (still) return { x: 0, y: 0, tilt: 0, scale: 1 };
    const side = m.sticker.side;
    const arrive = 1 - smooth(age / 0.52);
    const sway = Math.sin(age * 2.4) * (0.35 + 0.65 * Math.exp(-age * 1.25));
    const tap = Math.sin(age * 10) * Math.exp(-age * 2.8);
    let x = 0, y = -side * 0.10 * arrive, tilt = 0, scale = 1 - 0.26 * arrive;
    switch (gestures[m.type]) {
      case 'glide':
        x = -0.21 * arrive + 0.035 * sway;
        y += side * 0.07 * Math.sin(age * 4.3) * Math.exp(-age * 1.8);
        tilt = -0.18 * arrive + 0.055 * sway;
        break;
      case 'drift':
        x = -0.12 * arrive + 0.072 * sway;
        y += side * 0.034 * Math.sin(age * 3.1);
        tilt = -0.22 * arrive + 0.15 * sway;
        break;
      case 'orbit':
        tilt = -0.30 * arrive + 0.10 * sway;
        x = 0.035 * sway;
        break;
      case 'hop':
        y += side * 0.14 * Math.abs(tap);
        tilt = -0.16 * tap;
        break;
      case 'beat':
        scale += 0.095 * Math.max(0, tap) + 0.025 * Math.max(0, Math.sin(age * 4.4));
        tilt = m.type === 'music' ? 0.10 * tap : 0;
        break;
      case 'chime':
        tilt = 0.22 * Math.sin(age * 18) * Math.exp(-age * 3.4);
        break;
      case 'fall':
        y = -0.14 * arrive + 0.04 * tap;
        tilt = m.type === 'snow' ? 0.16 * sway : 0;
        break;
      case 'rise':
        y = (m.id === 'sunset' ? -0.15 : 0.15) * arrive - 0.025 * sway;
        break;
      case 'bloom':
        tilt = -0.14 * arrive + 0.035 * sway;
        scale += 0.068 * tap;
        break;
    }
    return { x, y, tilt, scale };
  }

  function fleck(ctx, x, y, r) {
    ctx.beginPath();
    ctx.moveTo(x, y - r);
    ctx.quadraticCurveTo(x + r * 0.12, y - r * 0.12, x + r * 0.74, y);
    ctx.quadraticCurveTo(x + r * 0.12, y + r * 0.12, x, y + r);
    ctx.quadraticCurveTo(x - r * 0.12, y + r * 0.12, x - r * 0.74, y);
    ctx.quadraticCurveTo(x - r * 0.12, y - r * 0.12, x, y - r);
    ctx.fill();
  }

  function stroke(ctx, x, y, a, b, c, d, endX, endY) {
    ctx.beginPath();
    ctx.moveTo(x, y);
    ctx.bezierCurveTo(a, b, c, d, endX, endY);
    ctx.stroke();
  }

  function accents(ctx, m, t, side, still, light) {
    const phase = still ? 0.42 : (t * 0.74) % 1;
    const breath = still ? 0.6 : 0.55 + Math.sin(t * 3.2) * 0.23;
    const cool = light ? '#34556d' : '#b5ddec';
    const warm = light ? '#8c592d' : '#f0cf9c';
    ctx.lineWidth = 0.034;
    ctx.lineCap = 'round';
    ctx.strokeStyle = cool;
    ctx.fillStyle = cool;
    // Satellites stay local to the picture. Hold a quieter trace after its first gesture.
    ctx.globalAlpha *= (m.sticker.primary ? 0.83 : 0.61) * (still ? 0.78 : 0.52 + 0.48 * Math.exp(-t * 0.72));
    if (m.type === 'coffee' && ['coffee', 'tea'].includes(m.id) && !/冰|冷|iced|cold/i.test(m.word)) {
      ctx.strokeStyle = light ? '#775944' : '#f1ddcb';
      for (let i = 0; i < 2; i++) {
        const k = (phase + i * 0.5) % 1, x = -0.10 + i * 0.15;
        ctx.save();
        ctx.globalAlpha *= Math.sin(Math.PI * k);
        stroke(ctx, x, -0.29 - k * 0.07, x - 0.16, -0.46, x + 0.14, -0.55, x + 0.03, -0.66 - k * 0.12);
        ctx.restore();
      }
    } else if (m.type === 'pet') {
      ctx.fillStyle = light ? '#805b55' : '#e3c9b9';
      for (let i = 0; i < 2; i++) {
        ctx.save();
        ctx.globalAlpha *= still ? 0.8 : smooth((t - i * 0.12) / 0.27);
        ctx.translate(-0.85 + i * 0.25, side * (0.02 + i * 0.15));
        ctx.rotate(-0.40 + i * 0.55);
        ctx.beginPath(); ctx.ellipse(0, 0.04, 0.055, 0.04, 0, 0, TAU); ctx.fill();
        for (const dx of [-0.054, 0, 0.054]) {
          ctx.beginPath(); ctx.arc(dx, -0.026 - (dx === 0 ? 0.022 : 0), 0.022, 0, TAU); ctx.fill();
        }
        ctx.restore();
      }
    } else if (m.type === 'music') {
      ctx.fillStyle = warm; ctx.strokeStyle = warm;
      const x = -0.68, y = side * (0.24 + 0.08 * phase);
      ctx.beginPath(); ctx.ellipse(x, y, 0.075, 0.049, -0.4, 0, TAU); ctx.fill();
      stroke(ctx, x + 0.06, y, x + 0.06, y - 0.06, x + 0.055, y - 0.14, x + 0.055, y - 0.21);
      stroke(ctx, x + 0.05, y - 0.21, x + 0.13, y - 0.18, x + 0.18, y - 0.18, x + 0.16, y - 0.105);
    } else if (m.type === 'wind' || m.type === 'letter' || m.type === 'meteor' || m.type === 'butterfly') {
      ctx.strokeStyle = m.type === 'meteor' ? warm : cool;
      const bend = side * (0.22 + breath * 0.08);
      if (m.type === 'letter') ctx.setLineDash([0.048, 0.076]);
      stroke(ctx, -0.96, bend * 0.25, -0.77, bend * 1.85, -0.65, -bend, -0.45, -bend * 0.22);
      if (m.type === 'wind') stroke(ctx, -0.81, bend + side * 0.10, -0.70, bend + side * 0.09, -0.59, side * 0.10, -0.48, side * 0.15);
    } else if (m.type === 'flower') {
      ctx.fillStyle = m.id === 'sunflower' ? warm : m.id === 'rose' ? (light ? '#a04450' : '#f5a4ac') : (light ? '#895a78' : '#eec3d3');
      for (let i = 0; i < 2; i++) {
        const k = (phase + i * 0.5) % 1;
        ctx.save();
        ctx.globalAlpha *= Math.sin(k * Math.PI);
        ctx.beginPath(); ctx.ellipse(-0.53 - k * 0.34, side * (0.27 - k * 0.50), 0.081, 0.039, -0.74 + k, 0, TAU); ctx.fill();
        ctx.restore();
      }
    } else if (m.type === 'wave' || m.type === 'drop' || m.type === 'rain') {
      if (m.id === 'tears' || m.type === 'wave' || m.type === 'drop') {
        ctx.beginPath(); ctx.ellipse(-0.10, 0.54, 0.20 + phase * 0.14, 0.046 + phase * 0.035, 0, 0.12, Math.PI * 1.80); ctx.stroke();
      } else {
        for (let i = 0; i < 2; i++) {
          const x = -0.54 - i * 0.14, y = -0.16 + ((phase + i * 0.45) % 1) * 0.34;
          stroke(ctx, x, y, x - 0.01, y + 0.03, x - 0.04, y + 0.07, x - 0.055, y + 0.12);
        }
      }
    } else if (m.id === 'milk-tea') {
      ctx.fillStyle = light ? '#805649' : '#dba886';
      for (let i = 0; i < 3; i++) {
        const settle = still ? 1 : smooth((t - i * 0.09) / 0.36);
        const y = 0.28 + settle * (0.16 + 0.06 * Math.sin(i * 2));
        ctx.beginPath(); ctx.arc(-0.72 + i * 0.13, y, 0.048 + 0.008 * (i % 2), 0, TAU); ctx.fill();
      }
    } else if (m.type === 'bubble' || m.id === 'beer') {
      for (let i = 0; i < 2; i++) {
        const k = (phase + i * 0.5) % 1;
        ctx.beginPath(); ctx.arc(-0.54 - k * 0.18, side * (0.08 + k * 0.40), 0.06 + k * 0.04, 0, TAU); ctx.stroke();
      }
    } else if (m.type === 'ring' || m.type === 'bolt') {
      for (let i = 0; i < 2; i++) {
        const x = 0.47 + i * 0.14;
        stroke(ctx, x, -0.21 - 0.07 * i, x + 0.09, -0.17, x + 0.13, -0.10, x + 0.10, 0);
      }
    } else if (['firework', 'bright', 'star', 'sun', 'planet', 'lucky', 'beam', 'snow'].includes(m.type) || m.id === 'toast') {
      ctx.fillStyle = ['snow', 'planet'].includes(m.type) ? cool : warm;
      fleck(ctx, -0.59, side * 0.20, 0.13 * (0.70 + breath * 0.35));
      fleck(ctx, 0.51, -side * 0.25, 0.075);
    }
  }

  function draw(ctx, motif, state, frame, stage) {
    const spot = motif.sticker;
    if (!spot || state.vis < 0.008) return;
    const still = frame.reduced, age = state.age;
    const pose = gesturePose(motif, age, still || spot.compact);
    const light = stage.polarity === 'light';
    ctx.save();
    ctx.globalAlpha = state.vis * (spot.primary ? 1 : 0.92);
    ctx.translate(spot.x, spot.y);
    ctx.scale(spot.px, spot.px);
    if (!spot.compact) {
      ctx.save();
      accents(ctx, motif, age, spot.side, still, light);
      ctx.restore();
    }
    ctx.translate(pose.x, pose.y);
    ctx.rotate(pose.tilt);
    ctx.scale(pose.scale, pose.scale);
    ctx.shadowColor = light ? 'rgba(40,43,61,.29)' : 'rgba(8,10,20,.58)';
    ctx.shadowBlur = Math.min(5, spot.px * 0.10);
    ctx.shadowOffsetY = Math.max(0.5, spot.px * 0.025);
    ctx.drawImage(stampFor(motif.emoji), -0.5, -0.5, 1, 1);
    ctx.restore();
  }

  window.focusEmojiStickers = { place, draw, clear() {
    for (const stamp of stampCache.values()) stamp.width = stamp.height = 1;
    stampCache.clear();
  } };
})();
