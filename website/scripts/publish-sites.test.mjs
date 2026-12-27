import assert from 'node:assert/strict';
import test from 'node:test';
import { readFile } from 'node:fs/promises';
import { mirrorHtml, publishedTag, websiteRelease } from './publish-sites.mjs';

const base = 'https://github.com/Yourkaikai/Melos/releases';
const tag = 'V9.8.7';
const url = base + '/tag/' + tag;
const names = ['Melos-Setup-V9.8.7.exe', 'Melos-V9.8.7-win-x64.zip', 'Melos-V9.8.7-source.zip', 'SHA256SUMS.txt'];
const sha256 = 'd'.repeat(64);
const release = {
  tag_name: tag, html_url: url, draft: false, prerelease: false,
  assets: names.map(name => ({
    name, state: 'uploaded', size: 123, digest: 'sha256:' + sha256,
    browser_download_url: base + '/download/' + tag + '/' + name,
  })),
};
const manifest = {
  schemaVersion: 1, product: 'melos', version: '9.8.7', title: 'Melos ' + tag, releasePageUrl: url,
  packages: [{ url: release.assets[0].browser_download_url, size: 123, sha256 }], changelog: ['新版本'],
};
const previous = { version: 'V9.8.6', englishChangelog: ['old'] };

test('a new stable release replaces stale website filenames and notes', () => {
  const log = '## V9.9.0\n- Next\n## V9.8.7\n\n- Current\n\n## V9.8.6\n- Old';
  const data = websiteRelease(manifest, release, log, previous);
  assert.equal(data.version, tag);
  assert.deepEqual([data.installerFilename, data.portableFilename, data.sourceFilename], names.slice(0, 3));
  assert.deepEqual(data.changelog, manifest.changelog);
  assert.deepEqual(data.englishChangelog, ['Current']);
  assert.equal(websiteRelease(manifest, release, '', previous).englishChangelog[0].includes(tag), true);
});

test('never publish a draft, pre-release, wrong tag, missing file or unverified installer', () => {
  for (const change of [{ draft: true }, { prerelease: true }, { tag_name: 'V9.8.6' }, { assets: release.assets.slice(1) }]) {
    assert.throws(() => websiteRelease(manifest, { ...release, ...change }, '', previous));
  }
  assert.throws(() => websiteRelease({ ...manifest, packages: [] }, release, '', previous));
  assert.throws(() => publishedTag({ releasePageUrl: 'https://example.org/tag/' + tag }));
  assert.throws(() => publishedTag({ releasePageUrl: url + '/../../malicious' }));
});

test('Azure previews use the mirror and preserve the GitHub canonical and package URLs', async () => {
  const source = await readFile(new URL('../index.html', import.meta.url), 'utf8');
  const azure = mirrorHtml(source);
  assert.match(azure, /rel="canonical" href="https:\/\/yourkaikai.github.io\/Melos\/"/);
  assert.match(azure, /property="og:url" content="https:\/\/blue-mushroom-0c83d8000\.5\.azurestaticapps\.net\/"/);
  assert.equal(azure.replaceAll('https://blue-mushroom-0c83d8000.5.azurestaticapps.net/', 'https://yourkaikai.github.io/Melos/'), source);
});

test('BUG-996 limits website writes to a dedicated deployment and keeps release metadata', async () => {
  const yaml = await readFile(new URL('../../.github/workflows/publish-sites.yml', import.meta.url), 'utf8');
  const [build, pages, azure, verify] = yaml.split(/^  (?:pages|azure|verify):\r?$/m);
  assert.match(build, /contents: read/);
  assert.doesNotMatch(build, /: write|secrets\.|environment: melos-azure/);
  assert.match(pages, /contents: write/);
  assert.match(pages, /rsync -a --delete /);
  assert.ok(pages.includes("--filter='P /*.txt'") && !pages.includes("--exclude='/*.txt'"));
  assert.ok(azure.includes('needs.pages.outputs.superseded'));
  for (const path of ['.git', 'latest.json', '.nojekyll', 'CNAME', 'BingSiteAuth.xml'])
    assert.ok(pages.includes('--exclude=/' + path));
  assert.doesNotMatch(pages + azure, /pnpm |npm |checkout@|publish-sites\.mjs/);
  assert.match(azure, /environment: melos-azure/);
  assert.match(verify, /publish-sites\.mjs verify/);
});
