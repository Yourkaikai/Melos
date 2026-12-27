import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';
import test from 'node:test';

const lines = [
  { start: 2, end: 7, text: '转弯', translation: 'Turn' },
  { start: 7, end: 12, text: '小路' },
  { start: 20, end: 25, text: '回家' },
];

function load() {
  const handlers = {};
  const elements = {};
  const node = () => ({
    dataset: {},
    toggleAttribute(key, present) { if (present) this[key] = true; else delete this[key]; },
    style: { setProperty() {} },
    prepend(el) { this.child = el; },
    getContext() { return { drawImage() {} }; },
    offsetHeight: 100
  });
  const dialog = {
    ...node(), open: false, dataset: {}, classList: { toggle() {} },
    clientWidth: 1200, clientHeight: 720,
    querySelector(selector) { return elements[selector] ??= node(); },
    addEventListener(name, handler) { handlers[name] = handler; },
    focus() { this.focused = true; },
    showModal() { this.open = true; },
    close() { this.open = false; }
  };
  let returns = 0;
  const host = {
    window: { focusEmojiCatalog: {} },
    Image: class { remove() {} removeAttribute() {} }
  };
  for (const module of ['stage-catalog.js', 'media-timeline.js', 'photo.js']) {
    const url = new URL('../src/AFMediaBar/Assets/Focus/' + module, import.meta.url);
    runInNewContext(readFileSync(url, 'utf8'), host, { filename: module });
  }
  const photo = host.window.createFocusPhoto(dialog, () => returns++);
  const media = { title: '林间', artist: '新雨', duration: 31 };
  return {
    open(position, lyrics = lines, bilingual = true) {
      photo.open({ media, lyrics, position, bilingual, type: { scale: 1 },
        stage: { engine: 'gradflow' }, background: { width: 1200, height: 720 } });
    },
    key(key) {
      let stopped = false;
      handlers.keydown({ key, stopPropagation() { stopped = true; }, preventDefault() {} });
      assert.ok(stopped, 'photo controls must not also seek or close the host');
    },
    media, elements, handlers, photo, returns: () => returns
  };
}

test('a held line stays complete while live metadata changes, arrows are local and exit releases the frame', () => {
  const { open, key, media, elements, photo, returns } = load();
  open(2);
  media.title = '另一首';
  assert.equal(elements['#photo-title'].textContent, '林间');
  assert.equal(elements['#photo-line'].textContent, '转弯');
  assert.equal(elements['#photo-line']['data-brief'], true);
  assert.equal(elements['#photo-translation'].textContent, 'Turn');
  key('ArrowLeft');
  assert.equal(elements['#photo-line'].textContent, '转弯');
  key('ArrowRight');
  assert.equal(elements['#photo-line'].textContent, '小路');
  assert.equal(elements['#photo-translation'].textContent, '');
  key('Escape');
  assert.equal(photo.active, false);
  assert.equal(returns(), 1);
  assert.equal(elements.canvas.width, 1);
});

test('interlude photos start on the album and navigate to the adjacent real cues', () => {
  const { open, key, elements, handlers } = load();
  open(15);
  assert.ok(elements['.photo-words'].hidden);
  key('ArrowRight');
  assert.equal(elements['#photo-line'].textContent, '回家');
  handlers.click();
  open(15);
  key('ArrowLeft');
  assert.equal(elements['#photo-line'].textContent, '小路');
  key('p');
  open(3, lines, false);
  assert.equal(elements['#photo-translation'].textContent, '');
  key('p');
  open(4, []);
  key('ArrowRight');
  assert.ok(elements['.photo-words'].hidden);
});

test('BUG-815 a short breath preserves the current line and local navigation', () => {
  const { open, key, elements } = load();
  open(12.5, [lines[0], lines[1], { ...lines[2], start: 13 }]);
  assert.equal(elements['#photo-line'].textContent, '小路');
  key('ArrowRight');
  assert.equal(elements['#photo-line'].textContent, '回家');
  key('ArrowLeft');
  assert.equal(elements['#photo-line'].textContent, '小路');
});

test('BUG-950 photo keeps joined script shaping and releases its view on suspension', () => {
  const { open, key, elements, photo, returns } = load();
  open(3, [{ start: 2, end: 7, text: 'سلام', translation: '问候' }]);
  key('Tab');
  assert.equal(elements['#photo-line'].dataset.script, 'native');
  photo.close();
  photo.close();
  assert.equal(photo.active, false);
  assert.equal(elements['#photo-line'].textContent, '');
  assert.equal(elements['#photo-translation'].textContent, '');
  assert.equal(returns(), 1);
});
