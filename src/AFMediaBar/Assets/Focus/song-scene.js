(() => {
  'use strict';

  // Use the same bilingual imagery and word boundaries as the lyric renderer.
  const motifs = {
    wave: 'sea', drop: 'lagoon', rain: 'mist', cloud: 'mist', snow: 'photon',
    wind: 'borealis', flower: 'dream', butterfly: 'dream', star: 'gold',
    meteor: 'gold', planet: 'andromeda', night: 'twilight', sun: 'dusk',
    fire: 'plasma', firework: 'magma', bolt: 'neon', rainbow: 'spectrum',
    dream: 'mystic', shatter: 'mono', coffee: 'amber', spin: 'neon',
    sunset: 'dusk', sunrise: 'cathedral', sunlight: 'cathedral', aurora: 'borealis',
    moonlight: 'tide', neon: 'neon', candle: 'amber', lantern: 'amber',
    piano: 'photon', guitar: 'amber', violin: 'cosmic', 'love-letter': 'newsprint',
  };

  function matchImagery(texts, source) {
    const votes = new Map();
    for (const text of texts) {
      const seen = new Set();
      for (const hit of window.focusEmojiCatalog.select(text.slice(0, 200))) {
        const id = motifs[hit.id] || motifs[hit.type];
        if (!id || seen.has(id)) continue;
        seen.add(id);
        const vote = votes.get(id) || { id, note: source + '里的「' + hit.word + '」', count: 0 };
        vote.count++;
        votes.set(id, vote);
      }
    }
    return [...votes.values()].sort((a, b) => b.count - a.count)[0];
  }

  function fromLyrics(media, lines) {
    // Sample across the song so a spoken intro or one long verse cannot dominate.
    const count = Math.min(32, lines.length);
    const texts = [];
    const gaps = [];
    for (let n = 0; n < count; n++) {
      const i = Math.floor(n * lines.length / count);
      const text = lines[i].parts.join('').trim();
      if (/^(作[词詞曲]|[编編]曲|制作人|演唱|歌手|词|詞|曲|lyrics by|composed by)\s*[:：]/i.test(text)) continue;
      texts.push(text);
      const gap = lines[i + 1]?.start - lines[i].start;
      if (gap >= 0.5 && gap <= 15) gaps.push(gap);
    }
    const match = matchImagery(texts, '歌词');
    if (match) return match;

    let pool = ['tide', 'gold', 'cosmic', 'mist', 'photon', 'amber', 'twilight'];
    let note = '为这首歌选用舒缓背景';
    if (gaps.length >= 4) {
      const median = gaps.sort((a, b) => a - b)[Math.floor(gaps.length / 2)];
      if (median < 2.5) {
        pool = ['neon', 'cyber', 'spectrum'];
        note = '歌词换句较快，搭配流动光影';
      } else if (median > 5) {
        pool = ['mist', 'tide', 'gold'];
        note = '歌词留白较多，搭配舒缓背景';
      }
    }
    const seconds = Math.round(media.duration) || 0;
    return { id: pool[(seconds + media.title.length + media.artist.length) % pool.length], note };
  }

  window.focusSongScene = { fromTitle: title => matchImagery([title], '歌名'), fromLyrics };
})();
