(() => {
  'use strict';

  // Hold the composition locally. Host clock and song changes still arrive normally.
  window.createFocusPhoto = (dialog, onReturn) => {
    const canvas = dialog.querySelector('canvas');
    const words = dialog.querySelector('.photo-words');
    const line = dialog.querySelector('#photo-line');
    const translation = dialog.querySelector('#photo-translation');
    const credit = dialog.querySelector('.photo-credit');
    const art = new Image();
    art.alt = '';
    art.draggable = false;
    art.onerror = () => art.remove();
    let session;

    function fit() {
      if (!dialog.open || !session) return;
      const available = dialog.clientHeight * .64;
      let size = Math.min(dialog.clientWidth * .062, dialog.clientHeight * .085, 148) * session.scale;
      if (line.childElementCount === 2) {
        const longer = Math.max(...Array.from(line.children, part => part.textContent.length));
        size = Math.max(.84 * size, Math.min(size, words.clientWidth / (longer * 1.05)));
      }
      // One-off measurements on entry, line selection and resize only.
      do {
        words.style.fontSize = Math.max(16, size) + 'px';
        if (words.offsetHeight <= available || size <= 16) break;
        size = Math.max(16, size * .86);
      } while (true);
    }

    function show(index) {
      const { lines, bilingual } = session;
      session.index = index;
      const selected = lines[index];
      const text = selected?.text || '';
      // Native joining and stacked marks must not inherit decorative tracking.
      line.dataset.script = /[\u0590-\u0fff\u1000-\u109f\u1780-\u17ff\ufb1d-\ufdff\ufe70-\ufeff]/u.test(text)
        ? 'native' : window.focusCatalog.classifyBilingualScript(text);
      line.lang = /[\p{Script=Hiragana}\p{Script=Katakana}]/u.test(text) ? 'ja' : '';
      line.toggleAttribute('data-brief', line.dataset.script === 'cjk' && [...text].length <= 5);
      // Keep the start of a second phrase with its verb when the two halves
      // are similar in length. Long uninterrupted phrases still wrap freely.
      const clauses = text.split(/(?<=[，、；。！？])/u);
      if (clauses.length === 2 && Math.min(...clauses.map(s => s.length)) >= text.length * .35) {
        line.replaceChildren(...clauses.map(part => {
          const span = document.createElement('span');
          span.textContent = part;
          return span;
        }));
      } else {
        line.textContent = text;
      }
      translation.textContent = bilingual ? selected?.translation || '' : '';
      words.hidden = !selected;
      dialog.classList.toggle('is-cover', !selected);
      fit();
      dialog.scrollTop = 0;
    }

    function open({ media, lyrics, position, bilingual, type, background, stage, surface, ink, cover }) {
      if (dialog.open) return;
      const timeline = window.focusMediaTimeline;
      const phrase = timeline.presentationAt(lyrics, position, media.duration, true);
      session = { lines: lyrics, bilingual, scale: type.scale, anchor: phrase?.rest?.nextIndex ?? 0 };
      canvas.width = background.width;
      canvas.height = background.height;
      const ctx = canvas.getContext('2d', { alpha: false });
      if (stage.engine === 'sea') {
        window.focusSea.drawSnapshot(ctx, canvas.width, canvas.height);
        if (background.style.opacity) {
          ctx.globalAlpha = Number(background.style.opacity);
          ctx.drawImage(background, 0, 0);
          ctx.globalAlpha = 1;
        }
      } else {
        ctx.drawImage(background, 0, 0);
      }
      dialog.dataset.polarity = surface;
      dialog.style.color = ink;
      dialog.style.setProperty('--lyric-face', type.family);
      dialog.querySelector('#photo-title').textContent = media.title;
      dialog.querySelector('#photo-artist').textContent = media.artist;
      if (cover) {
        art.src = cover;
        credit.prepend(art);
      }
      dialog.showModal();
      show(phrase?.index ?? -1);
    }

    function move(delta) {
      const { index, anchor, lines } = session;
      const target = index < 0 ? (delta < 0 ? anchor - 1 : anchor) : index + delta;
      if (target >= 0 && target < lines.length) show(target);
    }

    function close() {
      if (!dialog.open) return;
      dialog.close();
      canvas.width = canvas.height = 1;
      art.remove();
      art.removeAttribute('src');
      session = null;
      line.textContent = translation.textContent = '';
      onReturn();
    }

    dialog.addEventListener('click', close);
    dialog.addEventListener('cancel', event => { event.preventDefault(); close(); });
    function handleKey(event) {
      event.stopPropagation();
      if (event.isComposing || event.altKey || event.ctrlKey || event.metaKey) return;
      const key = event.key;
      if (key === 'Tab') {
        event.preventDefault();
        dialog.focus({ preventScroll: true });
      } else if (key === 'ArrowLeft' || key === 'ArrowRight') {
        event.preventDefault();
        move(key === 'ArrowLeft' ? -1 : 1);
      } else if (key.toLowerCase() === 'p' || key === 'Escape' || key === 'Enter') {
        event.preventDefault();
        if (!event.repeat) close();
      }
    }
    dialog.addEventListener('keydown', handleKey);
    return { open, close, fit, handleKey, get active() { return dialog.open; } };
  };
})();
