(() => {
  'use strict';

  const kana = /[\p{Script=Hiragana}\p{Script=Katakana}]/u;

  function makeRow(line, index, seek) {
    const row = document.createElement('button');
    row.type = 'button';
    row.className = 'verse';
    const original = document.createElement('span');
    original.dir = 'auto';
    original.className = 'verse-original';
    original.dataset.script = window.focusCatalog.classifyBilingualScript(line.text);
    if (kana.test(line.text)) original.lang = 'ja';
    if (original.dataset.script === 'cjk') {
      // Prefer a sung pause only if it can make two comparable lines. Otherwise
      // let the browser balance them, rather than stranding e.g. "从前，".
      const edge = Math.ceil(line.text.length / 3);
      if (/[，。！？、；]/u.test(line.text.slice(edge - 1, -edge))) original.style.wordBreak = 'keep-all';
    }
    const brief = line.text.trim().length <= (original.dataset.script === 'cjk' ? 5 : 9);
    if (brief) original.dataset.brief = '';
    row.append(original);
    const cues = [];
    if (line.partStarts && !line.native) {
      // Only an actual word end can identify a sustained syllable. The gap
      // before the next word may instead be a breath.
      const ends = new Map();
      for (const cue of line.wordCues || []) ends.set(cue.start, cue.end);
      line.parts.forEach((part, i) => {
        const span = document.createElement('span');
        span.textContent = part;
        original.append(span);
        const start = line.partStarts[i];
        const end = Math.min(ends.get(start) ?? start, line.partStarts[i + 1] ?? Infinity);
        cues.push({ span, start, end });
      });
    } else {
      original.textContent = line.text;
    }
    if (line.translation) {
      const translation = document.createElement('span');
      translation.className = 'verse-translation';
      translation.dir = 'auto';
      translation.dataset.script = window.focusCatalog.classifyBilingualScript(line.translation);
      if (kana.test(line.translation)) translation.lang = 'ja';
      translation.textContent = line.translation;
      row.append(translation);
    }
    row.addEventListener('click', event => {
      event.stopPropagation();
      if (row.dataset.seekable !== 'true') return;
      if (event.detail && row.classList.contains('has-overflow')) {
        const { left, width } = row.getBoundingClientRect();
        const scale = row.offsetWidth > 0 && width > 0 ? width / row.offsetWidth : 1;
        const x = (event.clientX - left) / scale - row.clientLeft;
        if (x < 0 || x >= row.clientWidth) return;
      }
      seek(line, index);
    });
    return { row, cues, brief };
  }

  // Reuse the stage's keyword exclusions and artwork. Draw once per cue, with
  // a short compositor entrance so a still or paused background can stay asleep.
  function releaseSticker(row) {
    const sticker = row.querySelector('.verse-sticker');
    if (!sticker) return false;
    sticker.width = sticker.height = 1;
    sticker.remove();
    return true;
  }

  function addSticker(row, line, stage, reduced) {
    const [motif] = window.focusEmojiCatalog.select(line.text);
    if (!motif) return;
    const canvas = document.createElement('canvas');
    canvas.className = 'verse-sticker';
    canvas.setAttribute('aria-hidden', 'true');
    canvas.width = canvas.height = 192;
    const sticker = { x: 96, y: 107, px: 108, side: 1, primary: true, compact: false };
    window.focusEmojiStickers.draw(canvas.getContext('2d'), { ...motif, sticker },
      { vis: 1, age: .5 }, { reduced: true }, stage);
    row.firstElementChild.append(canvas);
    if (!reduced) canvas.animate([
      { opacity: 0, transform: 'translateY(.15em) scale(.7) rotate(-8deg)' },
      { opacity: 1, transform: 'none' }
    ], { duration: 320, easing: 'cubic-bezier(.2,.8,.3,1)' });
  }

  // Measure the original lyric, not the button. A translation can enter or leave
  // the layout, and a half-finished step may already have scaled the line.
  function anchor(row) {
    const box = row.firstElementChild.getBoundingClientRect();
    const matrix = new DOMMatrix(getComputedStyle(row).transform);
    return { y: box.top + box.height / 2, matrix };
  }

  function glide(stack, rows, before, duration) {
    // Baselines are measured on screen, but WAAPI translations are local
    // to the unscaled stack, including while the settings view is opening.
    const pageScale = stack.getBoundingClientRect().height / stack.clientHeight;
    if (!Number.isFinite(pageScale) || pageScale <= 0) return;
    const moves = [];
    for (const entry of rows.values()) {
      const { row } = entry;
      const from = before.get(row);
      if (!from) continue;
      const to = anchor(row);
      const box = row.getBoundingClientRect();
      const center = box.top + box.height / 2;
      const ratio = from.matrix.a / to.matrix.a;
      // Map the final row back to the original text baseline, including scale
      // about the button center. The CSS transform remains the resting pose.
      const { matrix } = to;
      matrix.f += (from.y - to.y + (center - to.y) * (ratio - 1)) / pageScale;
      moves.push([entry, matrix.scale(ratio).toString()]);
    }
    for (const [entry, transform] of moves) {
      entry.motion = entry.row.animate([{ offset: 0, transform }], {
        duration, easing: 'cubic-bezier(.24,.48,.22,1)',
      });
    }
  }

  window.createFocusVerses = (stack, seek, clockText) => {
    const rows = new Map();
    let source, previous, currentCues, held;
    let playing = true;
    let lit = 0;
    let hasTranslations = false;
    let fitTask = 0;

    function cancelFit() {
      if (fitTask) cancelIdleCallback(fitTask);
      fitTask = 0;
    }

    function fitRows(fitting, limit) {
      // Fit each line once per viewport. scrollHeight includes the out-of-flow
      // translation in compact mode so a line never rewraps as it takes focus.
      const oversized = fitting.filter(({ row }) => row.scrollHeight > limit);
      if (oversized.length) {
        for (let pass = 0; pass < 5; pass++) {
          for (const item of oversized) {
            item.mid = (item.low + item.high) / 2;
            item.row.style.fontSize = item.mid + 'px';
          }
          for (const item of oversized) {
            if (item.row.scrollHeight > limit) item.high = item.mid;
            else item.low = item.mid;
          }
        }
        for (const { row, low } of oversized) row.style.fontSize = Math.floor(low * 2) / 2 + 'px';
        const overflow = oversized.filter(({ row }) => row.scrollHeight > limit);
        for (const { row } of overflow) row.classList.add('has-overflow');
      }
      for (const { entry, row } of fitting) {
        entry.needsFit = false;
        row.disabled = row.dataset.seekable !== 'true' && !row.classList.contains('has-overflow');
      }
    }

    // Keep one compact transparent surface on the singing row. Its native
    // button owns the glide, text wrapping, accessibility, stickers and seek.
    let inkCanvas, inkCtx, inkRow, geometry, skippedRow;

    function geometryAt(index, frame) {
      const entry = rows.get(index);
      if (!entry) return null;
      return entry.geometry ??= window.focusStageType.measureVerse(entry.row, frame);
    }

    function detachInk() {
      skippedRow = null;
      if (!inkRow) return;
      inkRow.classList.remove('has-verse-ink');
      inkCanvas.remove();
      inkRow = geometry = null;
      window.focusStageType.clear();
    }

    function paintInk(frame, stage, mode, ink, density) {
      const row = rows.get(previous?.active)?.row;
      if (!row || !frame.text || frame.reduced) {
        const current = rows.get(previous?.active);
        if (current) current.geometry = null;
        detachInk();
        return;
      }
      if (row === skippedRow) return;
      if (row !== inkRow || !geometry || geometry.density !== density) {
        detachInk();
        const verse = geometryAt(previous.active, frame);
        // Keep native shaping for overflow, missing layout or split graphemes.
        // Retry when layout changes, not on every animation frame.
        if (!verse?.glyphs.length || verse.glyphs.length !== window.focusEmojiCatalog.splitGraphemes(frame.text).length) {
          skippedRow = row;
          return;
        }
        if (!inkCanvas) {
          inkCanvas = document.createElement('canvas');
          inkCanvas.className = 'verse-ink';
          inkCanvas.setAttribute('aria-hidden', 'true');
          inkCtx = inkCanvas.getContext('2d');
        }
        if (!inkCtx) {
          skippedRow = row;
          return;
        }
        const w = Math.ceil(verse.width + verse.size * 4);
        const h = Math.ceil(verse.height + verse.size * 2.5);
        inkCanvas.width = Math.ceil(w * density);
        inkCanvas.height = Math.ceil(h * density);
        inkCanvas.style.width = w + 'px';
        inkCanvas.style.height = h + 'px';
        inkCtx.setTransform(density, 0, 0, density,
          (w - frame.w) * .5 * density, (h - frame.h) * .5 * density);
        inkRow = row;
        geometry = Object.assign(verse, { density, w, h });
        row.append(inkCanvas);
      }
      const { w, h } = geometry;
      inkCtx.save();
      try {
        inkCtx.clearRect((frame.w - w) / 2 - 1, (frame.h - h) / 2 - 1, w + 2, h + 2);
        // The row already carries its own emoji. Do not draw a second set.
        const painted = window.focusKineticStage.draw(inkCtx, { ...frame, verse: geometry }, stage, mode, ink, 'off');
        inkRow.classList.toggle('has-verse-ink', Boolean(painted));
      } catch (error) {
        detachInk();
        throw error;
      } finally {
        inkCtx.restore();
      }
    }

    function endSustain() {
      if (!held) return;
      held.motion.cancel();
      held.cue.span.classList.remove('is-held');
      held = null;
    }

    // Keep the baseline still. A soft edge fills the held word once, following
    // its timestamps. On a quiet video scene the compositor can finish it
    // without waking the page for every frame.
    function sustain(cue, age, rate) {
      if (held && (held.cue !== cue || age >= held.cue.end)) endSustain();
      if (!cue || cue.end - cue.start < .56 || age >= cue.end) return;
      const elapsed = (age - cue.start) * 1000;
      if (!held) {
        cue.span.classList.add('is-held');
        const motion = cue.span.animate([
          { maskPosition: '100% 0' }, { maskPosition: '0% 0' },
        ], { duration: (cue.end - cue.start) * 1000, fill: 'both' });
        held = { cue, motion };
      }
      const { motion } = held;
      if (motion.playbackRate !== rate) motion.playbackRate = rate;
      if (playing && motion.playState === 'paused') motion.play();
      if (!playing && motion.playState !== 'paused') motion.pause();
      if (!playing || Math.abs(motion.currentTime - elapsed) > 50) motion.currentTime = elapsed;
    }

    function clear() {
      cancelFit();
      detachInk();
      if (inkCanvas) inkCanvas.width = inkCanvas.height = 1;
      inkCanvas = inkCtx = null;
      endSustain();
      stack.hidden = true;
      for (const entry of rows.values()) releaseSticker(entry.row);
      stack.replaceChildren();
      rows.clear();
      source = previous = currentCues = null;
      lit = 0;
    }

    function layout(lines, center, active, position, width, height, bilingual, canSeek, timed, stage, type, reduced, rate, restNext, context, semanticMode) {
      if (source !== lines) {
        clear();
        hasTranslations = lines.some(line => line.translation);
      }
      cancelFit();
      detachInk();
      const radius = height >= 535 && lines.length > 3 ? 2 : 1;
      const { first, last } = window.focusMediaTimeline.verseRange(lines.length, center, radius);
      const delta = previous ? center - previous.center : 0;
      const stable = previous && previous.width === width && previous.height === height &&
        previous.bilingual === bilingual && previous.stage === stage && previous.type === type;
      const rest = restNext >= 0;
      const restChanged = previous && previous.restNext !== restNext;
      const step = stable && !reduced && (Math.abs(delta) === 1 || (restChanged && delta === 0));
      const duration = !step ? 0 : rest ? 360 :
        window.focusMediaTimeline.verseMotionMs(lines, center, position, rate, delta < 0);
      const before = new Map();
      if (duration >= 80) {
        for (const { row } of rows.values()) before.set(row, anchor(row));
      }
      if (delta || restChanged || !stable || reduced) {
        for (const entry of rows.values()) entry.motion?.cancel();
      }
      source = lines;
      const stickerChanged = previous?.active !== active || previous?.semanticMode !== semanticMode || previous?.stage !== stage;
      previous = { center, active, restNext, context, semanticMode, width, height, bilingual, canSeek, timed, stage, reduced, type };
      stack.hidden = false;
      if (delta || restChanged || !stable) stack.style.setProperty('--verse-fade', (step ? Math.round(duration * .65) : 145) + 'ms');
      const paired = bilingual && hasTranslations;
      stack.classList.toggle('is-bilingual', paired);
      stack.dataset.tone = type.tone;
      stack.style.setProperty('--verse-ink', stage.ink?.stops?.[0] || '#fffaf4');
      for (const [index, entry] of rows) {
        if (index >= first && index <= last) continue;
        releaseSticker(entry.row);
        entry.row.remove();
        rows.delete(index);
      }
      // Compact windows have a shorter dock. Keep the center available for
      // two wrapped lines and their translation, even at 420 × 280.
      const reserved = height <= 490 ? Math.min(136, height * .36) : 164;
      const slot = Math.max(42, Math.min(radius === 1 ? 215 : 190, (height - reserved) / (2 * radius + 1)));
      const size = Math.max(17, Math.min(width * .056, slot * (paired ? .414 : .475), 72) * type.scale);
      // The nearest cue needs more air than the two outer previews. Keep these
      // positions fixed through long lines, translations and changes of focus.
      if (!stable) stack.style.setProperty('--verse-slot', slot * 1.07 + 'px');
      // In a short window only the current translation is visible. Its
      // neighbors give some of their vertical space back to the center.
      const limit = slot * (paired && height <= 490 ? 1.25 : 1.16);
      const fitting = [], deferred = [];
      for (let i = last; i >= first; i--) {
        const added = !rows.has(i);
        if (added) {
          const entry = makeRow(lines[i], i, seek);
          if (clockText && !lines[i].unsynced) entry.row.dataset.cueTime = clockText(lines[i].start);
          stack.insertBefore(entry.row, rows.get(i + 1)?.row || null);
          rows.set(i, entry);
        }
        const entry = rows.get(i);
        const { row, brief } = entry;
        // The rest occupies the active slot. Keep the next verse in its real row
        // so glide() can bring that same element forward at the vocal boundary.
        const slotIndex = rest ? i - restNext + (i >= restNext ? 1 : 0) : i - center;
        const distance = Math.abs(slotIndex);
        row.inert = distance > radius || (!context && i !== (rest ? restNext : active));
        row.dataset.seekable = String(canSeek && context);
        row.disabled = (!canSeek || !context) && !row.classList.contains('has-overflow');
        row.setAttribute('aria-current', String(i === active));
        const depth = row.inert ? 'off' : String(distance);
        if ((row.dataset.depth === '0') !== (depth === '0')) entry.geometry = null;
        row.dataset.depth = depth;
        const offsetStep = distance <= 1 ? distance : 1 + (distance - 1) * .76;
        row.style.setProperty('--step', Math.sign(slotIndex) * (offsetStep - (rest ? .15 : 0)));
        row.style.removeProperty('--scale');
        let stickerLayoutChanged = false;
        if (added || stickerChanged) {
          const oldSticker = releaseSticker(row);
          if (i === active && semanticMode === 'cute') addSticker(row, lines[i], stage, reduced);
          stickerLayoutChanged = Boolean(oldSticker || row.querySelector('.verse-sticker'));
        }
        if (!stable || added || entry.needsFit || stickerLayoutChanged) {
          entry.geometry = null;
          const lineSize = brief ? size * (paired ? 1.06 : 1.12) : size;
          row.style.fontSize = Math.round(lineSize * 2) / 2 + 'px';
          row.classList.remove('has-overflow');
          entry.needsFit = true;
          const offscreen = step && distance > radius && typeof requestIdleCallback === 'function';
          (offscreen ? deferred : fitting).push({ row, entry, low: 14, high: lineSize });
        }
      }
      if (fitting.length) fitRows(fitting, limit);
      // The extra row is outside the visible radius for this entire cue. If
      // playback skips ahead before idle, needsFit forces a fit on entry.
      if (deferred.length) fitTask = requestIdleCallback(() => {
        fitTask = 0;
        fitRows(deferred, limit);
      });
      if (before.size) glide(stack, rows, before, duration);
      else if (stable && Math.abs(delta) > 1 && !reduced) {
        // A scrub goes straight to its destination. Never scroll through skipped lines.
        const target = rows.get(center);
        target.motion = target.row.animate([{ offset: 0, opacity: .66 }],
          { duration: 145, easing: 'ease-out' });
      }
      currentCues?.forEach(({ span }) => span.classList.remove('is-ahead'));
      currentCues = timed ? rows.get(active)?.cues : null;
      if (!currentCues?.length || reduced) endSustain();
      lit = currentCues?.length || 0;
    }

    function render(lines, phrase, position, width, height, bilingual, canSeek, timed, stage, type, reduced, rate, context = true, semanticMode = 'off') {
      const restNext = phrase?.rest?.nextIndex ?? -1;
      const active = phrase?.index ?? -1;
      // Hold the last row through a breath. Do not light the next one before its cue.
      const center = phrase?.index ?? Math.max(0, window.focusMediaTimeline.precedingLine(lines, position));
      if (source !== lines || previous.center !== center || previous.active !== active ||
          previous.restNext !== restNext || previous.context !== context || previous.semanticMode !== semanticMode ||
          previous.width !== width || previous.height !== height || previous.bilingual !== bilingual ||
          previous.canSeek !== canSeek || previous.timed !== timed || previous.stage !== stage ||
          previous.reduced !== reduced || previous.type !== type) {
        layout(lines, center, active, position, width, height, bilingual, canSeek, timed, stage, type, reduced, rate, restNext, context, semanticMode);
      }
      // In single-line mode the kinetic canvas takes over at the cue. Lift the preview
      // as the dots leave, using song time so a seek or pause lands on the same pose.
      if (!context && phrase?.rest?.hasNext && !reduced) {
        const remaining = phrase.rest.end - position;
        const t = Math.max(0, Math.min(1, (.48 - remaining) / .46));
        const lift = t * t * (3 - 2 * t);
        const row = rows.get(restNext).row;
        row.style.setProperty('--step', (.85 * (1 - lift)).toFixed(3));
        row.style.setProperty('--scale', (.68 + .32 * lift).toFixed(3));
      }
      if (!currentCues?.length) return;
      while (lit && currentCues[lit - 1].start > phrase.age) currentCues[--lit].span.classList.add('is-ahead');
      while (lit < currentCues.length && currentCues[lit].start <= phrase.age) currentCues[lit++].span.classList.remove('is-ahead');
      if (!reduced) sustain(currentCues[lit - 1], phrase.age, rate);
    }

    function invalidateFontMetrics() {
      detachInk();
      source = previous = null;
      for (const entry of rows.values()) {
        entry.geometry = null;
        entry.needsFit = true;
      }
    }

    return { render, clear, invalidateFontMetrics, geometryAt, paintInk, detachInk, get hasInk() { return Boolean(inkRow); },
      rowAt: index => rows.get(index)?.row,
      setPlaying(value) { playing = value; }, get visible() { return !stack.hidden; } };
  };
})();
