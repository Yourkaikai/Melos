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
      const offset = text.indexOf(token, cursor);
      if (offset < 0) continue;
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
    return { parts, wordCues };
  }

  function prepareLyrics(lines) {
    return lines
      .filter(({ text, start, end }) => typeof text === 'string' && text.trim() &&
        Number.isFinite(start) && Number.isFinite(end) && end > start)
      .map(({ text, start, end, words }) => ({
        text, start, end, duration: end - start,
        ...alignWords(text, Array.isArray(words) ? words : [], start, end),
      }))
      .sort((a, b) => a.start - b.start);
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
    return {
      previous: current && position >= current.end ? current : lines[index - 1],
      next: lines[index + 1],
    };
  }

  function positionAt(state, stamp) {
    const elapsed = state.isPlaying ? Math.max(0, stamp - state.receivedAt) / 1000 : 0;
    const position = state.position + elapsed * state.playbackRate;
    return Math.max(0, Math.min(position, state.duration || Infinity, state.positionLimit ?? Infinity));
  }

  window.focusMediaTimeline = { prepareLyrics, precedingLine, adjacentLines, positionAt };
})();
