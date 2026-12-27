import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { change, validate } from '../tools/supporters.mjs';

test('the public directory contains only normalized, unique aliases', async () => {
  validate(JSON.parse(await readFile(new URL('../docs/supporters.json', import.meta.url), 'utf8')));
  for (const entry of ['123', 'https://example.org', '#abc', '字１２３４５', 'a\nb', 'a\u202e', 'a@b', 'z'.repeat(17), { alias: 'a' }]) {
    assert.throws(() => validate([entry]));
  }
});

test('adding requires verification and consent, and rejects duplicates', () => {
  const request = { action: 'add', alias: '  ＱＡ·一 ', verified: true, consent: true };
  assert.throws(() => change([], { ...request, verified: false }));
  assert.throws(() => change([], { ...request, consent: false }));
  assert.throws(() => change(['qa·一'], request));
  assert.deepEqual(change([], request), ['QA·一']);
});

test('rename requires renewed consent, removal only needs verified identity', () => {
  const names = ['QA'];
  const rename = { action: 'rename', previous: 'QA', alias: '测试', verified: true };
  assert.throws(() => change(names, rename));
  const next = change(names, { ...rename, consent: true });
  assert.deepEqual(next, ['测试']);
  assert.deepEqual(names, ['QA']);
  const remove = { action: 'remove', previous: '测试' };
  assert.throws(() => change(next, remove));
  assert.deepEqual(change(next, { ...remove, verified: true }), []);
});

test('BUG-1347: a directory must be sorted and fit the desktop reader', () => {
  assert.throws(() => validate(['Zulu', 'Alpha']));
  assert.throws(() => validate(Array.from({ length: 2001 }, (_, i) => 'Name' + String(i).padStart(4, '0'))));
});
