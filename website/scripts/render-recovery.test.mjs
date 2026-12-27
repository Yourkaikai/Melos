import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';
import { runInNewContext } from 'node:vm';
import ts from 'typescript';

async function motion(name, environment) {
  const source = await readFile(new URL('../src/motion/' + name + '.ts', import.meta.url), 'utf8');
  const exports = {};
  const js = ts.transpileModule(source, {
    compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2020 },
  }).outputText;
  runInNewContext(js, { ...environment, exports });
  return exports;
}

test('BUG-1266: anchored sections account for scroll padding and individual margins', async () => {
  const window = new EventTarget();
  const documentElement = { scrollHeight: 3100, scrollPaddingTop: '64px' };
  const sections = [['top', 0, 0], ['craft', 1000, 36], ['download', 2000, 0]].map(([id, y, gap]) => ({
    id, scrollMarginTop: gap + 'px',
    getBoundingClientRect: () => ({ top: y - window.scrollY, height: 1000 }),
  }));
  let tick;
  const { scrollChoreographer: scroller } = await motion('scrollChoreographer', {
    document: { documentElement, querySelectorAll: () => sections },
    window: Object.assign(window, { scrollY: 0, innerHeight: 700 }),
    getComputedStyle: element => element,
    ResizeObserver: class { observe() {} disconnect() {} },
    requestAnimationFrame: callback => { tick = callback; return 1; },
    cancelAnimationFrame() {}, performance,
  });
  let current;
  scroller.subscribe(state => { current = state; });
  scroller.init();
  for (const [y, id] of [[800, 'top'], [900, 'craft'], [1900, 'craft'], [1936, 'download']]) {
    window.scrollY = y;
    window.dispatchEvent(new Event('scroll'));
    tick();
    assert.equal(current.headerChapter, id);
  }
  scroller.destroy();
});

test('BUG-1268: observe repeated DPR changes and release the most recent media query', async () => {
  const queries = [];
  const window = {
    devicePixelRatio: 1,
    matchMedia(media) {
      const query = Object.assign(new EventTarget(), { media });
      queries.push(query);
      return query;
    },
  };
  const { watchPixelRatio } = await motion('watchPixelRatio', { window });
  const changes = [];
  const stop = watchPixelRatio(() => changes.push(window.devicePixelRatio));
  for (const ratio of [2, 1.25, 1]) {
    window.devicePixelRatio = ratio;
    queries.at(-1).dispatchEvent(new Event('change'));
    assert.equal(queries.at(-1).media, '(resolution: ' + ratio + 'dppx)');
  }
  stop();
  queries.forEach(query => query.dispatchEvent(new Event('change')));
  assert.deepEqual(changes, [2, 1.25, 1]);
});
