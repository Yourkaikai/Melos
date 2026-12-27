// Hold the last motion pose between host samples. The lyric clock is independent.
window.focusGoldMusic = (() => {
  'use strict';
  const clamp = n => Number.isFinite(n) ? Math.max(0, Math.min(1, n)) : 0;
  const smooth = n => { const v = clamp(n); return v * v * (3 - 2 * v); };
  const quiet = Object.freeze({ kick: 0, spark: 0, drive: 0, energy: 0 });
  const steps = [[1, 1], [1, 2], [2, 1]];
  let documentLines, repeats, track, sample, pose, requested, received, previous, waiting, lastPosition;

  // Compare runs of similar lyric lines (Watanabe & Goto, ISMIR 2020).
  // Only evaluate candidate pairs, avoiding a full self-similarity matrix.
  function similarity(a, b) {
    if (a === b) return 1;
    const size = Math.max(a.length, b.length);
    const edits = Math.floor(size * .28);
    if (!edits || size > 80 || Math.abs(a.length - b.length) > edits) return 0;
    let start = 0;
    while (start < Math.min(a.length, b.length) && a[start] === b[start]) start++;
    let endA = a.length, endB = b.length;
    while (endA > start && endB > start && a[endA - 1] === b[endB - 1]) { endA--; endB--; }
    const row = new Uint8Array(endB - start + 1);
    for (let j = 0; j < row.length; j++) row[j] = j;
    for (let i = start; i < endA; i++) {
      let diagonal = row[0], best = ++row[0];
      for (let j = 1; j < row.length; j++) {
        const above = row[j];
        row[j] = Math.min(above + 1, row[j - 1] + 1, diagonal + (a[i] !== b[start + j - 1]));
        best = Math.min(best, row[j]);
        diagonal = above;
      }
      if (best > edits) return 0;
    }
    const distance = row[row.length - 1];
    return distance <= edits ? 1 - distance / size : 0;
  }

  function findRefrains(lines) {
    const result = new Float32Array(lines.length);
    const segment = new Uint32Array(lines.length);
    const keys = [];
    const postings = new Map(), recent = [];
    let label = 0, until = 0;
    for (let i = 0; i < lines.length; i++) {
      const line = lines[i];
      const text = line.text.normalize('NFKC').trim().toLowerCase();
      // Honour supplied section tags, including non-chorus boundaries. Limit
      // the lifetime of a lone tag if the provider omitted the next heading.
      const tag = text.match(/^[\[【(](chorus|refrain|副歌|サビ|verse|pre[- ]?chorus|bridge|intro|interlude|outro|主歌|[预預]副歌|[過过][門门]|[间間]奏|尾[声聲])(?:\s*\d+)?(?:\s*:[^\]】)]*)?[\]】)]/u);
      if (tag) {
        label = /^(chorus|refrain|副歌|サビ)$/.test(tag[1]) ? 1 : -1;
        until = line.start + 45;
      }
      if (line.start >= until) label = 0;
      const key = text.replace(/[^\p{L}\p{N}]/gu, '');
      keys.push(key);
      const current = new Map();
      // A heading or an instrumental break ends both candidate runs.
      if (i) segment[i] = tag || line.start - lines[i - 1].end > 3 ? i : segment[i - 1];
      recent.unshift(current);
      if (recent.length > 3) recent.pop();
      if (label) result[i] = label;
      if (tag || label < 0 || key.length < 3 || /^(.{1,3})\1+$/u.test(key)) continue;

      // Shared substrings shortlist possible matches. Bound each posting list
      // so a repeated chant cannot turn a long track into a quadratic scan.
      const candidates = new Set();
      const fragments = new Set([key]);
      if (key.length >= 4 && key.length <= 80) {
        // Overlap fragments: a word added at the start can shift every pair.
        for (let k = 0; k < key.length - 1; k++) fragments.add(key.slice(k, k + 2));
      }
      for (const part of fragments) {
        let hits = postings.get(part);
        if (!hits) postings.set(part, hits = []);
        for (const j of hits) if (line.start - lines[j].start >= 12) candidates.add(j);
        if (hits.length >= 8) hits.splice(1, 1);
        hits.push(i);
      }
      for (const j of candidates) {
        const match = similarity(key, keys[j]);
        if (!match) continue;
        current.set(j, match);
        // Permit one inserted ad-lib in one rendition. Do not promote two
        // disjoint lines enclosing unrelated content in both renditions.
        for (const [left, right] of steps) {
          const a = i - left, b = j - right;
          const prev = recent[left]?.get(b);
          if (!prev || j >= a || keys[a] === key || keys[b] === keys[j] ||
              segment[a] !== segment[i] || segment[b] !== segment[j]) continue;
          const x = line.start - lines[a].start, y = lines[j].start - lines[b].start;
          if (Math.min(x, y) < .7 * Math.max(x, y) || x <= 0) continue;
          const score = .90 * Math.sqrt(match * prev);
          for (let k = a; k <= i; k++) result[k] = Math.max(result[k], score);
          for (let k = b; k <= j; k++) result[k] = Math.max(result[k], score);
          break;
        }
      }
    }
    // Identical verses or duplicated transcriptions can span most of a song.
    // A very long undivided repeat needs support from the actual audio.
    for (let i = 0; i < lines.length;) {
      if (result[i] <= 0 || result[i] === 1) { i++; continue; }
      const start = i++;
      while (result[i] > 0 && result[i] < 1 && segment[i] === segment[start]) i++;
      if (lines[i - 1].end - lines[start].start > 48 || i - start >= Math.max(8, .8 * lines.length))
        for (let k = start; k < i; k++) result[k] *= .3;
    }
    return result;
  }

  function reset() {
    documentLines = repeats = track = sample = null;
    pose = quiet;
    lastPosition = undefined;
    previous = requested = received = -Infinity;
    waiting = false;
  }
  reset();

  function accept(message, now) {
    if (!waiting || message.trackId !== track) return;
    waiting = false;
    if (now - requested > 220) return;
    received = now;
    sample = message.pulse;
  }

  function frame(host, media, lines, index, now, low, position) {
    if (track !== media.trackId) {
      reset();
      track = media.trackId;
    }
    if (media.canFollowAudio === false) {
      if (waiting || sample || pose !== quiet) reset();
      return quiet;
    }
    if (!media.isPlaying) return pose;
    if (now - previous > 500 || Math.abs(position - lastPosition) > 1.5) {
      pose = quiet;
      sample = null;
      waiting = false;
    }
    lastPosition = position;
    const dt = Math.min(100, Math.max(0, now - previous));
    previous = now;
    // Pull at most one fresh frame per interval. No polling timer survives
    // pause, photo mode, occlusion or reduced motion.
    if (host && now - requested >= (waiting ? 250 : low ? 49 : 32)) {
      requested = now;
      waiting = true;
      host.postMessage({ type: 'focusPulse', trackId: track });
    }
    if (documentLines !== lines) {
      documentLines = lines;
      repeats = findRefrains(lines);
    }
    const live = now - received <= 180 ? sample : null;
    const energy = clamp(live?.energy);
    const audible = smooth((energy - .18) / .52);
    const line = lines[index];
    const singing = line && (!Number.isFinite(position) || position <= line.end + .4);
    const hook = singing ? repeats[index] : 0;
    // Let a strong instrumental still fly. In a verse, a volume change
    // alone should not trigger the same sustained rush as a confirmed hook.
    const lift = clamp(live?.lift) * (!singing ? 1 : hook < 0 ? .25 : hook > .5 ? 1 : .55);
    const surge = audible * Math.max(hook, lift);
    const follow = (v, target, rise, fall) => v + (target - v) * (1 - Math.exp(-dt / (v < target ? rise : fall)));
    pose = {
      kick: follow(pose.kick, energy ? clamp(live?.kick) : 0, 21, 68),
      spark: follow(pose.spark, energy ? clamp(live?.spark) : 0, 26, 85),
      drive: follow(pose.drive, surge, 455, audible ? 1010 : 280),
      energy: follow(pose.energy, energy, 82, 230)
    };
    return pose;
  }

  return { accept, frame, reset };
})();
