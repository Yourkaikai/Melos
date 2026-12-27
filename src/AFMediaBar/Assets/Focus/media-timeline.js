(() => {
  'use strict';

  const { splitGraphemes } = window.focusEmojiCatalog;

  function alignWords(text, words, lineStart, lineEnd) {
    const spans = [];
    let cursor = 0;
    for (const word of words) {
      if (typeof word.text !== 'string' || !Number.isFinite(word.start) || !Number.isFinite(word.end)) continue;
      const start = Math.max(lineStart, word.start);
      const end = Math.min(lineEnd, word.end);
      const token = word.text.trim();
      if (!token || end <= start) continue;
      const known = Number.isInteger(word.textStart) && word.textStart >= cursor && text.startsWith(token, word.textStart);
      let offset = known ? word.textStart : text.indexOf(token, cursor);
      if (offset < 0) continue;
      if (!known && offset > cursor && /^[a-z0-9]/i.test(token)) {
        while (offset > 0 && /[a-z0-9]/i.test(text[offset - 1])) {
          const next = text.indexOf(token, offset + 1);
          if (next < 0) break;
          offset = next;
        }
      }
      if (!spans.length && offset > 0 && start > lineStart && text.slice(0, offset).trim())
        spans.push({ offset: 0, textEnd: offset, start: 0, end: start - lineStart });
      cursor = offset + token.length;
      spans.push({ offset, textEnd: cursor, start: start - lineStart, end: end - lineStart });
    }
    if (!spans.length) return { parts: [text], wordCues: null };

    const parts = [];
    let from = 0;
    for (const span of spans) {
      parts.push(text.slice(from, span.textEnd));
      from = span.textEnd;
    }
    if (from < text.length) parts[parts.length - 1] += text.slice(from);

    let index = 0;
    let offset = 0;
    const wordCues = splitGraphemes(text).map((glyph) => {
      while (index < spans.length - 1 && offset >= spans[index].textEnd) index++;
      const span = spans[index];
      // Unstamped spaces, punctuation and attached text follow the closest preceding cue.
      const cue = offset + glyph.length <= span.offset ? (spans[index - 1] || span) : span;
      offset += glyph.length;
      return cue;
    });
    // DOM rows light whole tokens. The kinetic canvas still needs per-grapheme cues.
    return { parts, wordCues, partStarts: spans.map(span => span.start) };
  }

  function requiresNativeText(text) {
    // Preserve bidi runs and Arabic joining. Bound both segmentation and
    // the single-line O(n²) row chooser before allocating any glyph masks.
    return text.length > 720 || /[\u0590-\u109f\u1780-\u17ff\u200e\u200f\u202a-\u202e\u2066-\u2069\ufb1d-\ufdff\ufe70-\ufeff]|\S{42,}/u.test(text) ||
      (text.length > 180 && splitGraphemes(text).length > 180);
  }

  function prepareLyrics(lines) {
    const result = lines
      .filter(({ text, start, end }) => typeof text === 'string' && text.trim() &&
        Number.isFinite(start) && Number.isFinite(end) && end > start)
      .map(({ text, start, end, words }) => ({
        text, start, end, duration: end - start,
        ...(requiresNativeText(text) ? { native: true, parts: [text] }
          : alignWords(text, Array.isArray(words) ? words : [], start, end)),
      }))
      .sort((a, b) => a.start - b.start);
    let longest = 0;
    result.forEach((line, i) => {
      if (line.end >= result[longest].end) longest = i;
      else line.longest = longest;
    });
    return result;
  }

  // Index the most recently started cue. The preceding index also makes seeking through gaps possible.
  function precedingLine(lines, position) {
    let lo = 0;
    let hi = lines.length;
    while (lo < hi) {
      const mid = Math.floor((lo + hi) / 2);
      if (lines[mid].start <= position) lo = mid + 1;
      else hi = mid;
    }
    return lo - 1;
  }

  function adjacentLines(lines, position) {
    const index = precedingLine(lines, position);
    const current = lines[index];
    let previous = index - 1;
    while (previous >= 0 && lines[previous].start === current.start) previous--;
    return {
      previous: current && position >= current.end ? current : lines[previous],
      next: lines[index + 1],
    };
  }

  // Keep the context rows in place across short gaps. A single line has no
  // neighbours to anchor, so release it at its own end without starting a rest.
  function presentationAt(lines, position, duration, keepContext = false) {
    if (!lines.length) return null;
    let index = precedingLine(lines, position);
    const next = lines[index + 1];
    let line = lines[index];
    const longest = line?.longest ?? index;
    if (line && position >= line.end && lines[longest]?.end > position) {
      index = longest;
      line = lines[index];
    }
    const start = lines[longest]?.end ?? 0;
    const end = next?.start ?? duration;
    const minimum = !line ? 2.6 : next ? 3.8 : 3.2;
    if (position >= start && position < end && end - start >= minimum)
      return { rest: { start, end, nextIndex: index + 1, hasNext: Boolean(next) } };
    if (!line || (!keepContext && position >= line.end)) return null;
    return { index, line, age: Math.min(position, line.end) - line.start };
  }

  // Leave a beat for the preview to enter its slot before the vocal line moves up.
  // A tail has no incoming verse, so the sleeve can stay until the track changes.
  function showRestCover(rest, position, style) {
    return style === 'cover' && Boolean(rest) && (!rest.hasNext || rest.end - position > .76);
  }

  function ease(t) {
    t = Math.max(0, Math.min(1, t));
    return t * t * (3 - 2 * t);
  }

  // Follow verified gaps between lyric cues. A seek has the same pose as
  // playback at that time. Short breaths never become a new section.
  function restMotion(rest, position) {
    const elapsed = position - rest.start;
    const length = rest.end - rest.start;
    if (!rest.hasNext) {
      const settle = ease(elapsed / Math.min(6, length));
      return { open: .6 * settle, flow: 1 - .62 * settle };
    }
    const intro = rest.nextIndex === 0;
    const unfold = ease(elapsed / Math.min(intro ? 3.2 : 2.4, length * .46));
    const returnToVerse = ease((rest.end - position) / Math.min(2.35, length * .5));
    const open = unfold * returnToVerse;
    return { open, flow: 1 + open * (intro ? .12 : .26) };
  }

  // A single cue tied to the playhead. Do not count down to the end of the track.
  function dotPose(index, elapsed, remaining, reduced, liftLead = 0) {
    if (reduced) return { opacity: .76, scale: 1, shift: 0 };
    const enter = ease(elapsed / .28);
    const lit = ease((2.35 - .36 * index - remaining) / .30);
    const release = ease((.55 + liftLead - .055 * index - remaining) / .39);
    return {
      opacity: (.46 + .52 * lit) * (.18 + .82 * enter) * (1 - release),
      scale: (.92 + .15 * lit) * (.82 + .18 * enter) * (1 - .58 * release),
      shift: (1 - index) * 68 * release,
    };
  }

  function positionAt(state, stamp) {
    const elapsed = state.isPlaying ? Math.max(0, stamp - state.receivedAt) / 1000 : 0;
    const position = state.position + elapsed * state.playbackRate;
    return Math.max(0, Math.min(position, state.duration || Infinity, state.positionLimit ?? Infinity));
  }

  // An extra cue beyond each visible edge lets the next line slide in from its real position.
  function verseRange(count, center, radius) {
    return { first: Math.max(0, center - radius - 1), last: Math.min(count - 1, center + radius + 1) };
  }

  // Reserve a hold after the move, even in a rapid duet or at double speed.
  function verseMotionMs(lines, center, position, rate, backwards) {
    const cue = lines[center];
    const boundary = Math.min(cue.end, lines[center + 1]?.start ?? Infinity);
    const remaining = (boundary - position) * 1000 / (rate > 0 ? rate : 1);
    return Math.round(Math.min(backwards ? 310 : 460, Math.max(0, remaining * .62)));
  }

  // Signed displacement, in pixels. The same song time gives the same pose after a seek.
  function translationOffset({ age, duration, paused, reduced }, firstWord = 0) {
    if (reduced || (paused && age === 0)) return 0;
    // Some word-synced lines include a silent lead-in. Anchor the entry
    // to the first audible word and keep the original line end for exit.
    age -= firstWord;
    duration -= firstWord;
    const lead = Math.min(.085, duration * .045);
    const enter = Math.min(.36, duration * .21);
    const leave = Math.min(.29, duration * .16);
    if (age < lead + enter) return 6 * (1 - Math.max(0, age - lead) / enter) ** 3;
    if (age > duration - leave) return -3 * ((age - duration + leave) / leave) ** 2;
    return 0;
  }

  // Entry moves six pixels, exit only three. Both ends must be transparent.
  function translationOpacity(offset) {
    return Math.max(0, 1 - Math.abs(offset) / (offset < 0 ? 3 : 6));
  }

  window.focusMediaTimeline = { requiresNativeText, verseMotionMs, translationOffset, translationOpacity, verseRange, prepareLyrics, precedingLine, adjacentLines, positionAt, presentationAt, showRestCover, restMotion, dotPose };
})();
