import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';

const routes = { 'zh-Hans': 'privacy/', 'zh-Hant': 'privacy/zh-Hant/', en: 'privacy/en/' };
const assets = new URL('../public/', import.meta.url);

for (const [language, path] of Object.entries(routes)) {
  test('The ' + language + ' privacy policy works without JS on both hosts', async () => {
    const html = await readFile(new URL(path + 'index.html', assets), 'utf8');
    assert.ok(html.includes('<html lang="' + language + '">'));
    assert.doesNotMatch(html, /<(?:script|iframe|form)\b/i);
    assert.match(html, /<article>[\s\S]*Microsoft Store[\s\S]*<\/article>/);
    assert.match(html, /href="https:\/\/github\.com\/Yourkaikai\/Melos\/issues"/);
    const remove = { 'zh-Hans': '移除', 'zh-Hant': '移除', en: 'Remove' };
    assert.ok(html.includes(remove[language]), 'Missing local background removal instructions');
    const anchors = [...html.matchAll(/href="#([^"]+)"/g)].map(m => m[1]);
    for (const id of anchors) assert.ok(html.includes('id="' + id + '"'), 'Missing anchor ' + id);
    for (const base of ['https://example.org/', 'https://example.org/Melos/']) {
      const page = new URL(path, base);
      const hrefs = [...html.matchAll(/href="([^"]+)"/g)].map(m => new URL(m[1], page).href);
      for (const route of [...Object.values(routes), '', 'privacy/policy.css']) {
        const url = new URL(route, base).href;
        assert.ok(hrefs.includes(url), 'Expected a local link to ' + url);
      }
    }
  });
}
