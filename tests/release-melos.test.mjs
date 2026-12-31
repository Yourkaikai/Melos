import { test } from 'node:test';
import assert from 'node:assert/strict';
import { checkNotes, publishedData, releaseMetadata, reviewFiles, updateReadme } from '../tools/release-melos.mjs';

const project = 'src/AFMediaBar/AFMediaBar.csproj';
const staged = 'installer/update-release.json';
const tag = 'V1.2.4';
const notes = { version: '1.2.4', changelog: ['改善任务栏显示。'], englishChangelog: ['Improved taskbar visibility.'] };
const history = '# History\n\n## V1.2.3\n\n- Original\n\n## V1.2.2\n\n- Before\n';
const files = {
  [project]: '<Version>1.2.3</Version>\r\n<ReleaseDisplayVersion>V1.2.3</ReleaseDisplayVersion>\r\n',
  'RELEASE_NOTES.md': '# Melos V1.2.3\n\n- Original\n\nhttps://yourkaikai.github.io/Melos/ SHA256SUMS.txt\n',
  'CHANGELOG.md': history, 'CHANGELOG.en-US.md': history,
};
test('Melos release preparation preserves history and is repeatable', () => {
  const out = releaseMetadata(notes, files);
  assert.deepEqual(releaseMetadata(notes, out), out);
  assert.ok(out[project].includes('1.2.4</Version>\r\n'));
  assert.match(out['CHANGELOG.md'], /## V1\.2\.4\n\n- 改善任务栏显示。\n\n## V1\.2\.3/);
  assert.ok(out['CHANGELOG.en-US.md'].endsWith(history.slice(history.indexOf('## '))));
  assert.ok(out['RELEASE_NOTES.md'].endsWith('SHA256SUMS.txt\n'));
  assert.deepEqual(JSON.parse(out[staged]), { schemaVersion: 1, product: 'melos', mandatory: false,
    version: '1.2.4', title: 'Melos V1.2.4', changelog: notes.changelog });
});

test('Melos release preparation rejects ambiguous, older or mandatory versions and incomplete notes', () => {
  for (const version of ['V1.2.4', '1.2.4-test', '1.2', '01.2.4', '1.2.65536', '0.9.9'])
    assert.throws(() => releaseMetadata({ ...notes, version }, files));
  for (const extra of [{ mandatory: true }, { englishChangelog: [] }, { changelog: ['first', 'second'] },
    { changelog: ['first\n## Fake'] }]) assert.throws(() => checkNotes({ ...notes, ...extra }));
  assert.throws(() => releaseMetadata(notes, { ...files, [project]: files[project].repeat(2) }));
  const many = Array.from({ length: 21 }, (_, i) => 'Change ' + i);
  assert.throws(() => checkNotes({ ...notes, changelog: many, englishChangelog: many }));
  checkNotes({ ...notes, changelog: many.slice(1), englishChangelog: many.slice(1) });
});

test('Melos release index excludes local records, signing material and premature manifest changes', () => {
  reviewFiles([project, staged, 'CHANGELOG.md']);
  for (const file of ['HANDOFF.md', 'AGENTS.md', 'docs/handoff/date.md', 'debug.log', 'issuer.pfx',
    'docs/latest.json', 'docs/SETTINGS_UI_UPGRADE.md', 'README.md', 'website/src/data/release.json', 'artifacts/temp.exe'])
    assert.throws(() => reviewFiles([project, staged, file]));
  assert.throws(() => reviewFiles(['README.md']));
});

function fixture() {
  const repo = 'Yourkaikai/Melos';
  const base = 'https://github.com/' + repo + '/releases/';
  const metadata = JSON.parse(releaseMetadata(notes, files)[staged]);
  const assets = ['Melos-Setup-' + tag + '.exe', 'Melos-' + tag + '-win-x64.zip',
    'Melos-' + tag + '-source.zip', 'SHA256SUMS.txt'].map((name, i) => ({
    name, size: 1048576 * (i + 1), state: 'uploaded', digest: 'sha256:' + String(i + 1).repeat(64),
    browser_download_url: base + 'download/' + tag + '/' + name,
  }));
  const release = { tag_name: tag, draft: false, prerelease: false, html_url: base + 'tag/' + tag, assets };
  const entry = (asset, mirror = false) => ({
    url: mirror ? 'https://cnb.cool/' + repo + '/-/releases/download/' + tag + '/' + asset.name : asset.browser_download_url,
    size: asset.size, sha256: asset.digest.slice(7),
  });
  const manifest = { ...metadata, releasePageUrl: release.html_url,
    packages: [entry(assets[0], true), entry(assets[0])], downloads: { portableMirror: entry(assets[1], true) } };
  return { metadata, manifest, release };
}

test('Melos release links require matching GitHub and CNB bytes and official bilingual notes', () => {
  const { metadata, manifest, release } = fixture();
  const generate = () => publishedData(tag, manifest, release, metadata, releaseMetadata(notes, files)['CHANGELOG.en-US.md']);
  const outcome = generate();
  assert.deepEqual(outcome.data.englishChangelog, notes.englishChangelog);
  assert.equal(outcome.downloads.portable.domestic, manifest.downloads.portableMirror.url);
  manifest.downloads.portableMirror.size++;
  assert.throws(generate);
  manifest.downloads.portableMirror.size--;
  manifest.packages[1].sha256 = 'f'.repeat(64);
  assert.throws(generate);
  manifest.packages[1].sha256 = manifest.packages[0].sha256;
  manifest.version = '1.2.5';
  assert.throws(generate);
});

test('Melos download rows use published sizes, preserve unrelated versions and can be retried', () => {
  const { metadata, manifest, release } = fixture();
  const data = publishedData(tag, manifest, release, metadata, releaseMetadata(notes, files)['CHANGELOG.en-US.md']);
  const rows = ['## Download Melos V1.2.3', ...release.assets.slice(0, 2).map(a =>
    a.browser_download_url.replaceAll(tag, 'V1.2.3') + ' (10.5 MiB)'), '# ' + 'c'.repeat(64), 'V1.2.30'].join('\n');
  const change = input => updateReadme(input, 'V1.2.3', tag, data.files);
  const next = change(rows);
  assert.equal(change(next), next);
  assert.ok(next.includes('1.0 MiB') && next.includes('2.0 MiB') && next.endsWith('V1.2.30'));
  assert.ok(next.includes('# ' + '1'.repeat(64)));
  assert.throws(() => change(rows.replace('10.5 MiB', 'missing')));
});
