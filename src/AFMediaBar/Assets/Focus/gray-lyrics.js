(() => {
  'use strict';

  const segmenter = typeof Intl.Segmenter === 'function'
    ? new Intl.Segmenter('zh-CN', { granularity: 'grapheme' })
    : null;
  const wordSegmenter = segmenter && new Intl.Segmenter('zh-CN', { granularity: 'word' });
  const japaneseWords = segmenter && new Intl.Segmenter('ja', { granularity: 'word' });
  const kana = /[\p{Script=Hiragana}\p{Script=Katakana}]/u;
  const whitespace = /^\s+$/u;
  const latinWordChar = /^(?!.*\u20e3)[\p{Script=Latin}\p{Script=Greek}\p{Script=Cyrillic}\p{Number}]/u;
  const wordJoiner = /^['’.‐‑-]$/u;
  const westernGlyph = /^[\x21-\x7e\p{Script=Latin}\p{Script=Greek}\p{Script=Cyrillic}\p{Number}]/u;
  const opening = /^[\p{Ps}\p{Pi}]$/u;
  const closing = /^[\p{Pe}\p{Pf}、，。；：？！,.!?:;%％…—]$/u;
  const clauseEnd = /^[、，。；：？！,.!?:;…—]$/u;
  const emojiPresentation = /\p{Emoji_Presentation}|\p{Emoji}\ufe0f|[#*0-9]\ufe0f?\u20e3|\p{Extended_Pictographic}\u200d/u;
  const flagSequence = /^(?:\p{Regional_Indicator}{2}|\u{1f3f4}[\u{e0061}-\u{e007a}]+\u{e007f})$/u;
  const emojiFamily = '"Apple Color Emoji","Segoe UI Emoji","Noto Color Emoji",emoji';
  const flagFamily = '"Focus Lyric Flags",' + emojiFamily;

  let cached = null, prepared = null;
  let flagFace = null;
  let flagFontReady = false;
  const MAX_TEXT_MASK_POOL = 64;
  const MAX_EMOJI_MASK_POOL = 16;
  const textMaskPool = [];
  const emojiMaskPool = [];

  function acquireMaskCanvas(dim, isEmoji) {
    const pool = isEmoji ? emojiMaskPool : textMaskPool;
    const mask = pool.pop() || document.createElement('canvas');
    if (mask.width !== dim || mask.height !== dim) {
      mask.width = mask.height = dim;
    }
    mask._glyphRev = (mask._glyphRev || 0) + 1;
    const g = mask.getContext('2d', { willReadFrequently: !isEmoji });
    g.setTransform(1, 0, 0, 1, 0, 0);
    g.clearRect(0, 0, dim, dim);
    return { mask, g };
  }

  function recyclePlanGlyphs(plan) {
    if (!plan?.glyphs) return;
    window.focusKineticStage?.release?.(plan);
    for (const glyph of plan.glyphs) {
      const mask = glyph?.mask;
      if (!mask) continue;
      glyph.mask = null;
      const pool = glyph.isColorEmoji ? emojiMaskPool : textMaskPool;
      const cap = glyph.isColorEmoji ? MAX_EMOJI_MASK_POOL : MAX_TEXT_MASK_POOL;
      if (pool.length < cap) {
        pool.push(mask);
      } else {
        mask.width = mask.height = 1;
      }
    }
  }

  function releaseMaskPools() {
    while (textMaskPool.length) {
      const c = textMaskPool.pop();
      c.width = c.height = 1;
    }
    while (emojiMaskPool.length) {
      const c = emojiMaskPool.pop();
      c.width = c.height = 1;
    }
  }

  // Register once without fetching. Only flag sequences in CSS or a canvas cue
  // request the bundled glyphs. Ordinary prose keeps the selected family.
  if (typeof FontFace === 'function' && document.fonts?.add) {
    flagFace = new FontFace('Focus Lyric Flags', 'url("./lyric-flags.woff2?v=20261227-focus")',
      { unicodeRange: 'U+1F1E6-1F1FF, U+1F3F4, U+E0061-E007A, U+E007F', display: 'swap' });
    document.fonts.add(flagFace);
    flagFace.loaded.then(() => {
      flagFontReady = true;
      window.dispatchEvent(new Event('focus-flag-font-ready'));
    }).catch(() => { /* The native emoji font remains available offline. */ });
  }

  function splitGraphemes(text) {
    if (!text) return [];
    if (window.focusEmojiCatalog?.splitGraphemes) return window.focusEmojiCatalog.splitGraphemes(text);
    if (segmenter) return Array.from(segmenter.segment(text), ({ segment }) => segment);
    return Array.from(text);
  }

  function resolveTypography(stage, inkStyle) {
    const stacks = window.focusCatalog?.FONT_STACKS || {
      serif: '"Noto Serif SC","Source Han Serif SC","Songti SC","SimSun",serif',
      sans: '"Noto Sans SC","Microsoft YaHei","PingFang SC",sans-serif',
      star: '"Microsoft YaHei","Noto Sans SC","PingFang SC",sans-serif',
    };
    let [familyKey, weight, tracking, heightFrac, centerFrac] = stage?.type || ['sans', 640, 0.082, 0.098, 0.492];
    if (inkStyle === 'stardust' && weight < 720) {
      familyKey = familyKey === 'serif' ? 'serif' : 'star';
      weight = 780;
      tracking = Math.min(tracking, 0.068);
    } else if (inkStyle === 'press') {
      familyKey = 'serif';
      weight = Math.max(weight, 800);
    } else if (inkStyle === 'fiber' && weight < 720) {
      familyKey = 'sans';
      weight = 760;
    }
    return {
      family: stacks[familyKey] || stacks.sans,
      weight,
      tracking,
      heightFrac,
      centerFrac,
    };
  }

  function classifyBreaks(text, parts, chars, opens, closes) {
    const phraseEnds = new Set();
    // Character-level timestamps are not phrase boundaries. Prefer pauses
    // and whole words when a provider timestamps every individual syllable.
    if (Array.isArray(parts) && parts.length < chars.length * .75 && parts.join('') === text) {
      let position = 0;
      for (const part of parts) {
        position += part.length;
        phraseEnds.add(position);
      }
    }
    const wordEnds = new Set();
    const japanese = kana.test(text);
    const words = japanese ? japaneseWords : wordSegmenter;
    for (const { index } of words?.segment(text) || []) wordEnds.add(index);

    const breaks = [];
    let offset = 0;
    for (let i = 1; i < chars.length; i++) {
      const before = chars[i - 1];
      const after = chars[i];
      offset += before.length;
      if (opens[i - 1] || closes[i] || whitespace.test(after) || /[\u00a0\u202f]/u.test(before)) continue;

      const leftWord = latinWordChar.test(before);
      const rightWord = latinWordChar.test(after);
      if ((leftWord && rightWord)
        || (leftWord && wordJoiner.test(after) && latinWordChar.test(chars[i + 1] || ''))
        || (rightWord && wordJoiner.test(before) && latinWordChar.test(chars[i - 2] || ''))) continue;

      if (japanese && /^[ぁぃぅぇぉっゃゅょァィゥェォッャュョー]$/u.test(after)) continue;
      const word = wordEnds.has(offset);
      const pause = whitespace.test(before) || clauseEnd.test(before);
      // Keep a Japanese particle with the preceding word when possible.
      const phrase = japanese ? word && /^[がをではにへともて]$/u.test(before) : phraseEnds.has(offset);
      breaks.push({ index: i, penalty: pause ? 0 : phrase ? .25 : word ? .65 : 1.5 });
    }
    return breaks;
  }

  function chooseRows(text, parts, chars, measureRow, opens, closes, preferredSize, safeWidth, maxHeight) {
    const whole = measureRow(0, chars.length);
    const single = { rows: [whole], size: Math.min(preferredSize, safeWidth / Math.max(0.25, whole.emWidth)) };
    if (single.size >= preferredSize * .84) return single;

    const breaks = classifyBreaks(text, parts, chars, opens, closes);
    const wrappedSize = preferredSize * 0.86;
    const minWrappedSize = wrappedSize * 0.72;
    const best = { 2: null, 3: null };

    function consider(rows, penalty) {
      const widths = rows.map(row => row.emWidth);
      const narrowest = Math.min(...widths);
      if (!narrowest) return;
      const widest = Math.max(...widths);
      const count = rows.length;
      const average = widths.reduce((sum, width) => sum + width, 0) / count;
      const sizeLimit = Math.min(wrappedSize, maxHeight / (1 + (count - 1) * 1.5));
      const extraWidth = Math.max(0, widest - safeWidth / sizeLimit);
      const overflowAtMinimum = Math.max(0, widest - safeWidth / minWrappedSize);
      const score = extraWidth * 0.65 + overflowAtMinimum * 2 + 0.16 * (widest - narrowest) + 0.40 * average * penalty;
      if (best[count] && best[count].score <= score) return;
      best[count] = {
        rows,
        score,
        size: Math.min(sizeLimit, safeWidth / widest),
      };
    }

    for (const point of breaks) {
      consider([measureRow(0, point.index), measureRow(point.index, chars.length)], point.penalty);
    }
    const two = best[2];
    if (two && two.size >= minWrappedSize) return two;

    // A very long line can use a third row on a narrow screen if it buys a legible size.
    for (let i = 0; i < breaks.length - 1; i++) {
      const left = breaks[i];
      for (let j = i + 1; j < breaks.length; j++) {
        const right = breaks[j];
        consider([
          measureRow(0, left.index),
          measureRow(left.index, right.index),
          measureRow(right.index, chars.length),
        ], left.penalty + right.penalty);
      }
    }
    const three = best[3];
    if (three && three.size > (two?.size ?? single.size) * 1.12) return three;
    return two && two.size > single.size * 1.04 ? two : single;
  }

  // Sample live line breaks once per layout. Coordinates are relative to
  // the resting row, even mid-glide when the whole button is moving/scaling.
  function measureVerse(row, frame) {
    const text = row?.firstElementChild;
    if (!text || row.classList.contains('has-overflow')) return null;
    const box = row.getBoundingClientRect();
    // Range bounds include the studio's animated parent scale as well as
    // the row glide. Convert back to the original CSS border box exactly once.
    const scale = box.width / parseFloat(getComputedStyle(row).width);
    if (!Number.isFinite(scale) || scale <= 0) return null;
    const style = getComputedStyle(text), size = parseFloat(style.fontSize);
    const font = style.fontWeight + ' ' + size + 'px ' + style.fontFamily;
    const walker = document.createTreeWalker(text, NodeFilter.SHOW_TEXT);
    const range = document.createRange(), glyphs = [];
    let rows = 0, previousY;
    while (walker.nextNode()) {
      const node = walker.currentNode;
      let index = 0;
      for (const char of splitGraphemes(node.data)) {
        if (glyphs.length >= 180) return null;
        range.setStart(node, index);
        index += char.length;
        range.setEnd(node, index);
        const r = range.getBoundingClientRect();
        if (!r.width || !r.height) {
          const prior = glyphs[glyphs.length - 1];
          const y = prior?.y ?? frame.h / 2;
          glyphs.push({ char, x: prior?.x ?? frame.w / 2, y, baseline: y + size * .36, row: Math.max(0, rows - 1), advance: 0 });
          continue;
        }
        const x = frame.w / 2 + (r.left + r.width / 2 - box.left - box.width / 2) / scale;
        const y = frame.h / 2 + (r.top + r.height / 2 - box.top - box.height / 2) / scale;
        if (!rows || Math.abs(previousY - y) > size * .65) rows++;
        previousY = y;
        glyphs.push({ char, x, y, baseline: y + size * .36, row: rows - 1, advance: r.width / scale });
      }
    }
    return { glyphs, rows, font, size, width: box.width / scale, height: box.height / scale };
  }

  function layout(ctx, frame, stage, inkStyle, reserveStickers = false, measureOnly = false, warm = false) {
    const verse = frame.verse;
    const { w, h, text, parts } = frame;
    const hasTranslation = reserveStickers && Boolean(frame.hasTranslation);
    const tier = document.body?.dataset?.perfTier;
    const density = tier === 'minimal' ? 1 : tier === 'efficiency' ? 1.15 :
      Math.min(2, Math.max(1.5, window.devicePixelRatio || 1));
    const stageId = typeof stage === 'string' ? stage : (stage?.id || 'cyber');
    const styleKey = inkStyle || (typeof stage === 'object' ? stage?.inkStyle : null) || 'silk';
    const matches = plan => plan && plan.verse === verse && plan.w === w && plan.h === h &&
      plan.text === text && plan.stageId === stageId && plan.styleKey === styleKey &&
      plan.density === density && plan.type === frame.lyricType && plan.flagFontReady === flagFontReady &&
      plan.reserveStickers === reserveStickers && plan.hasTranslation === hasTranslation &&
      (plan.parts === parts || (Array.isArray(parts) && parts.length === plan.parts?.length &&
        parts.every((part, index) => part === plan.parts[index])));
    if (!warm && matches(cached)) return cached;
    if (!measureOnly) {
      if (warm) {
        recyclePlanGlyphs(prepared);
        prepared = null;
      } else {
        recyclePlanGlyphs(cached);
        cached = null;
        if (matches(prepared)) {
          cached = prepared;
          prepared = null;
          return cached;
        }
      }
    }
    if (text.length > 720) return { glyphs: [], size: 0 };
    const stageObj = typeof stage === 'string' ? window.focusCatalog?.resolveStage(stage) : stage;
    const typo = resolveTypography(stageObj, styleKey);
    const type = frame.lyricType;
    if (type && !type.auto) {
      typo.family = type.family;
      typo.weight = type.tone === 'kai' ? 400 : 550;
      typo.tracking = type.tone === 'sans' ? .038 : .065;
    }
    if (type && type.tone !== 'sans' && window.focusCatalog.classifyBilingualScript(text) === 'latin') {
      typo.weight = 400;
    }
    const chars = splitGraphemes(text);
    if (chars.length > 180) return { glyphs: [], size: 0 };
    const brief = chars.length <= 5;
    if (brief && !(stageObj?.id === 'gold' && styleKey === 'stardust')) typo.tracking = Math.max(.11, typo.tracking);
    else if (chars.length > 15) typo.tracking = Math.min(.055, typo.tracking);
    const faces = chars.map(ch => {
      if (ch.includes('\ufe0e') || !emojiPresentation.test(ch)) return null;
      if (!flagSequence.test(ch)) return emojiFamily;
      if (flagFace?.status === 'unloaded') flagFace.load().catch(() => {});
      return flagFontReady ? flagFamily : emojiFamily;
    });

    ctx.save();
    const textFont = size => verse?.font || `${typo.weight} ${size}px ${typo.family}`;
    const glyphFont = (size, face) => face ? `400 ${size}px ${face}` : textFont(size);

    const spaces = chars.map(ch => whitespace.test(ch));
    const opens = chars.map((ch, i) => opening.test(ch) || (/^["']$/u.test(ch) && (i === 0 || spaces[i - 1] || opening.test(chars[i - 1]))));
    const closes = chars.map((ch, i) => closing.test(ch) || (/^["']$/u.test(ch) && !opens[i]));
    const widths = chars.map((ch, i) => {
      ctx.font = glyphFont(100, faces[i]);
      return ctx.measureText(ch).width / 100;
    });
    const gaps = chars.map((ch, i) => {
      const next = chars[i + 1];
      if (!next || spaces[i] || spaces[i + 1]) return 0;
      const curWest = !faces[i] && westernGlyph.test(ch);
      const nextWest = !faces[i + 1] && westernGlyph.test(next);
      if (opens[i] || closes[i + 1]) return 0.012;
      // Display-scale Latin headlines look far cleaner with subtle optical tightening than loose CJK tracking.
      if (curWest && nextWest) return brief ? .006 : -.012;
      // Mixed CJK <-> Latin boundary gets crisp editorial breathing room.
      if (curWest !== nextWest) return 0.065;
      return typo.tracking;
    });
    const offsets = [0];
    for (let i = 0; i < chars.length; i++) offsets.push(offsets[i] + widths[i] + gaps[i]);

    function measureRow(start, end) {
      let textStart = start;
      let textEnd = end;
      while (textStart < textEnd && spaces[textStart]) textStart++;
      while (textEnd > textStart && spaces[textEnd - 1]) textEnd--;
      const emWidth = textEnd > textStart ? offsets[textEnd] - offsets[textStart] - gaps[textEnd - 1] : 0;
      return { start, end, textStart, textEnd, emWidth };
    }

    const safeWidth = Math.min(w * 0.82, h * 1.70);
    const shortLineLift = offsets[offsets.length - 1] <= 5.5 ? 1.14 : 1;
    const preferredSize = Math.min(140, Math.min(124, h * typo.heightFrac * shortLineLift, w * 0.145) * (type?.scale || 1));
    const { rows: rowData, size } = verse
      ? { rows: [measureRow(0, chars.length)], size: verse.size }
      : chooseRows(text, parts, chars, measureRow, opens, closes, preferredSize, safeWidth, h * 0.42);
    const font = textFont(size);
    ctx.textAlign = 'center';
    ctx.textBaseline = 'alphabetic';
    const metrics = chars.map((ch, i) => {
      ctx.font = glyphFont(size, faces[i]);
      return ctx.measureText(ch);
    });
    ctx.font = font;

    // The middle line has no outside edge for a sticker. Leave room next to its own word.
    const middle = rowData.length === 3 ? rowData[1] : null;
    const hits = reserveStickers && middle ? window.focusEmojiCatalog.select(chars) : null;
    const needsGap = hits?.some(hit => hit.focusIndex >= middle.start && hit.focusIndex < middle.end);
    const lineStep = needsGap ? Math.min(size * 1.98, (h * 0.48 - size) / 2) : size * 1.50;
    const centerX = w * 0.5;
    const centerY = verse ? h * .5 : h * typo.centerFrac;
    const maxLineWidth = verse?.width ?? Math.max(...rowData.map(row => row.emWidth)) * size;

    const glyphs = [];
    const colorGlyphs = [];

    rowData.forEach((row, rowIdx) => {
      // Preserve the shaping metrics of ordinary rows. Mixed faces share one baseline.
      const rowMetrics = faces.slice(row.textStart, row.textEnd).some(Boolean)
        ? metrics.slice(row.textStart, row.textEnd)
        : [ctx.measureText(chars.slice(row.textStart, row.textEnd).join(''))];
      const ascent = Math.max(0, ...rowMetrics.map(m => m.actualBoundingBoxAscent));
      const descent = Math.max(0, ...rowMetrics.map(m => m.actualBoundingBoxDescent));
      const y = centerY + (rowIdx - (rowData.length - 1) * 0.5) * lineStep;
      const rowWidth = row.emWidth * size;
      let x = centerX - rowWidth * 0.5;

      for (let index = row.start; index < row.end; index++) {
        const char = chars[index];
        // Edge spaces keep their source index so per-glyph motion and motifs stay aligned.
        const visibleAdvance = index >= row.textStart && index < row.textEnd;
        const pos = verse?.glyphs[index];
        const advance = pos ? pos.advance : visibleAdvance ? widths[index] * size : 0;
        const cx = pos?.x ?? x + advance * 0.5;
        const rowCenterY = pos?.y ?? y;
        const baselineY = pos?.baseline ?? y + (ascent - descent) * 0.5;
        x += advance + (visibleAdvance && index < row.textEnd - 1 ? gaps[index] * size : 0);

        const m = metrics[index];
        const pad = 2;
        const originY = Math.max(size * 1.04, m.actualBoundingBoxAscent + pad);
        const box = Math.ceil(Math.max(1, size * 1.56, 2 * (Math.max(m.actualBoundingBoxLeft, m.actualBoundingBoxRight) + pad), originY + m.actualBoundingBoxDescent + pad));
        const isEmoji = Boolean(faces[index]);
        let mask;
        if (!measureOnly) {
          const stamp = acquireMaskCanvas(Math.ceil(box * density), isEmoji);
          mask = stamp.mask;
          const g = stamp.g;
          g.scale(mask.width / box, mask.height / box);
          g.font = glyphFont(size, faces[index]);
          g.textAlign = 'center';
          g.textBaseline = 'alphabetic';
          g.fillStyle = '#ffffff';
          g.fillText(char, box * 0.5, originY);
        }

        const glyph = {
          char,
          isColorEmoji: !!faces[index],
          index,
          row: pos?.row ?? rowIdx,
          cx,
          cy: rowCenterY,
          nx: cx / Math.max(w, 1),
          ny: rowCenterY / Math.max(h, 1),
          advance,
          mask,
          box,
          originY,
          left: cx - box * 0.5,
          top: baselineY - originY,
          inkBounds: spaces[index] ? null : {
            left: cx - m.actualBoundingBoxLeft - pad, top: baselineY - m.actualBoundingBoxAscent - pad,
            right: cx + m.actualBoundingBoxRight + pad, bottom: baselineY + m.actualBoundingBoxDescent + pad,
          },
        };
        glyphs.push(glyph);
        if (glyph.isColorEmoji) colorGlyphs.push(glyph);
      }
    });

    ctx.restore();
    if (measureOnly) return { glyphs, font, size };
    const plan = {
      type: frame.lyricType, parts, text, stageId, styleKey, density, flagFontReady, reserveStickers, hasTranslation,
      w, h,
      size,
      font,
      verse, rows: verse?.rows ?? rowData.length,
      semanticHits: hits,
      centerX,
      centerY,
      baselineY: centerY,
      lineWidth: maxLineWidth,
      halfWidthNorm: Math.min(0.46, Math.max(0.15, (maxLineWidth * 0.5) / Math.max(w, 1))),
      glyphs,
      colorGlyphs,
    };
    if (warm) prepared = plan;
    else cached = plan;
    return plan;
  }

  window.focusStageType = {
    layout, measureVerse,
    discardPrepared() {
      recyclePlanGlyphs(prepared);
      prepared = null;
    },
    clear() {
      recyclePlanGlyphs(cached);
      cached = null;
    },
    dispose() {
      this.discardPrepared();
      recyclePlanGlyphs(cached);
      cached = null;
      releaseMaskPools();
    },
  };
})();
