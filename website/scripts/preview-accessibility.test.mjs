import { readFile } from 'node:fs/promises';
import test from 'node:test';
import assert from 'node:assert/strict';

test('BUG-1355 keeps preselection and keyboard access across preview surfaces', async () => {
  const read = path => readFile(new URL('../src/' + path, import.meta.url), 'utf8');
  const player = await read('components/usePreviewPlayer.ts');
  assert.match(player, /loadedmetadata:[^}]*player.currentTime = pendingSeek.current/);
  for (const name of ['HorizonHero', 'PersistentTaskbar']) {
    const source = await read('components/' + name + '.tsx');
    for (const op of ['add', 'remove']) assert.ok(source.includes(op + "EventListener('focusin'"));
  }
  const css = await read('styles/tokens.css');
  assert.match(css, /data-landed.*listen.*visibility: hidden/);
  assert.match(css, /active-line > span.*background: none; color:/);
});
