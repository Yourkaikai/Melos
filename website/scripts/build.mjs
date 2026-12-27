import { applyVerifiedMirrors, setDownloadMetadata, verifyFile, verifyPublishedInstaller } from './verify-downloads.mjs';
import { validate as validateSupporters } from '../../tools/supporters.mjs';
import { copyFile, readFile, rm, stat, writeFile } from 'node:fs/promises';
import { createElement } from 'react';
import { renderToString } from 'react-dom/server';
import { build, createServer } from 'vite';

const release = JSON.parse(await readFile(new URL('../src/data/release.json', import.meta.url), 'utf8'));
const artifactDir = new URL(`../../artifacts/${release.version}/`, import.meta.url);
const dist = new URL('../dist/', import.meta.url);
const checksumFilename = 'SHA256SUMS.txt';
const releaseAssets = `https://github.com/Yourkaikai/Melos/releases/download/${release.version}`;
const checksumFile = new URL(checksumFilename, artifactDir);

let checksumLines;
try {
  const checksums = await readFile(checksumFile, 'utf8');
  checksumLines = checksums.trim().split(/\r?\n/).map((line) => /^([a-f0-9]{64})\s+\*?(.+)$/i.exec(line));
} catch (error) {
  if (error.code !== 'ENOENT') throw error;
  throw new Error(`Build the ${release.version} desktop release in artifacts/${release.version}/ before building the download site.`, { cause: error });
}

async function downloadInfo(filename) {
  const sha256 = checksumLines.find((entry) => entry?.[2] === filename)?.[1].toLowerCase();
  const info = await stat(new URL(filename, artifactDir));
  if (!info.isFile() || info.size === 0 || !sha256) {
    throw new Error(`Expected a non-empty ${filename} with an entry in ${checksumFilename}.`);
  }
  await verifyFile(new URL(filename, artifactDir), sha256);
  return { href: `${releaseAssets}/${filename}`, size: info.size, sha256 };
}

const [installer, portable, source] = await Promise.all(
  [release.installerFilename, release.portableFilename, release.sourceFilename].map(downloadInfo),
);
const manifest = await readFile(new URL('../../docs/latest.json', import.meta.url), 'utf8');
const published = JSON.parse(manifest);
verifyPublishedInstaller(release.version, installer, published);
const supportersJson = await readFile(new URL('../../docs/supporters.json', import.meta.url), 'utf8');
validateSupporters(JSON.parse(supportersJson));
const downloads = { installer, portable, source, checksums: `${releaseAssets}/${checksumFilename}` };
if (!applyVerifiedMirrors(release.version, downloads, published) && published.downloads?.portableMirror)
  console.warn('CNB release metadata did not match. Domestic links omitted.');
const define = { __MELOS_DOWNLOADS__: JSON.stringify(downloads) };
const cacheDir = 'node_modules/.vite-release';

await build({ define, cacheDir });

// Keep retired source art out of the static download bundle.
for (const name of [
  'desktop-light-720.webp', 'desktop-light-1200.webp', 'mark.webp', 'melos-mark-small.svg',
  'record-800.webp', 'record-1200.webp', 'record-1942.webp',
]) await rm(new URL('assets/' + name, dist), { force: true });

await writeFile(new URL('release.json', dist), JSON.stringify({ ...release, downloads }, null, 2) + '\n');
await copyFile(new URL('../../COPYING', import.meta.url), new URL('COPYING.txt', dist));
await writeFile(new URL('latest.json', dist), manifest);
const sitemap = new URL('sitemap.xml', dist);
const date = new Date().toISOString().slice(0, 10);
await writeFile(sitemap, (await readFile(sitemap, 'utf8')).replace(/<lastmod>[^<]*<\/lastmod>/g, '<lastmod>' + date + '</lastmod>'));
await writeFile(new URL('supporters.json', dist), supportersJson);

// Embed the same download links in the HTML served to browsers without JavaScript.
const server = await createServer({
  define,
  cacheDir,
  appType: 'custom',
  server: { middlewareMode: true, hmr: false, watch: null },
  logLevel: 'error',
});
try {
  const { App } = await server.ssrLoadModule('/src/App.tsx');
  const file = new URL('index.html', dist);
  const template = setDownloadMetadata(await readFile(file, 'utf8'), published.version, installer.href);
  const marker = '<div id="root"></div>';
  if (!template.includes(marker)) throw new Error('Could not find the page root in the production HTML.');
  const markup = renderToString(createElement(App));
  await writeFile(file, template.replace(marker, () => '<div id="root">' + markup + '</div>'));
} finally {
  await server.close();
}
