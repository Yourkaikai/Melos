import { execFileSync } from 'node:child_process';
import { readFile, writeFile } from 'node:fs/promises';
import { setTimeout as delay } from 'node:timers/promises';
import { releaseFiles } from '../../installer/cnb-release.mjs';
import { verifyFile, verifyPublishedInstaller } from './verify-downloads.mjs';

const repo = 'Yourkaikai/Melos';
const root = new URL('../../', import.meta.url);
const dist = new URL('website/dist/', root);
const primary = 'https://yourkaikai.github.io/Melos/';
const mirror = 'https://blue-mushroom-0c83d8000.5.azurestaticapps.net/';
const snapshot = new URL('website/src/data/release.json', root);
const readJson = async file => JSON.parse(await readFile(file, 'utf8'));

export function publishedTag(manifest) {
  const tag = manifest.releasePageUrl?.split('/').at(-1);
  if (!/^V\d+(\.\d+){1,3}$/.test(tag) || manifest.releasePageUrl !== 'https://github.com/' + repo + '/releases/tag/' + tag)
    throw new Error('Unexpected public release URL');
  return tag;
}

// The hand-maintained website snapshot often lags the tag by one commit.
// Derive links and notes from the published version, never the next staged build.
export function websiteRelease(manifest, release, englishLog, previous) {
  const version = publishedTag(manifest);
  const files = releaseFiles(version, repo, release);
  verifyPublishedInstaller(version, { ...files.installer, href: files.installer.original }, manifest);
  const section = englishLog.split(/^##\s+/m).find(s => s.split(/\s+/)[0] === version);
  const bullets = section?.split(/\r?\n/).filter(s => s.startsWith('- ')).map(s => s.slice(2));
  const englishChangelog = previous.version === version && previous.englishChangelog?.length
    ? previous.englishChangelog : bullets?.length ? bullets : ['See the release notes on GitHub for ' + version + '.'];
  return {
    version, title: manifest.title, changelog: manifest.changelog, englishChangelog,
    installerFilename: files.installer.name,
    portableFilename: files.portable.name,
    sourceFilename: files.source.name,
  };
}

async function prepare() {
  if (process.env.GITHUB_ACTIONS !== 'true') throw new Error('Run prepare in a disposable Actions checkout.');
  const manifest = await readJson(new URL('docs/latest.json', root));
  const tag = publishedTag(manifest);
  const release = JSON.parse(execFileSync('gh', ['api', 'repos/' + repo + '/releases/tags/' + tag]));
  const data = websiteRelease(manifest, release, await readFile(new URL('CHANGELOG.en-US.md', root), 'utf8'), await readJson(snapshot));
  const files = releaseFiles(tag, repo, release);
  const dir = 'artifacts/' + tag;
  execFileSync('gh', ['release', 'download', tag, '--repo', repo, '--dir', dir,
    ...Object.values(files).flatMap(file => ['--pattern', file.name])], { stdio: 'inherit' });
  // The production builder verifies all three binaries against this exact file.
  const sums = new URL(dir + '/' + files.checksums.name, root);
  await verifyFile(sums, files.checksums.sha256);
  const lines = (await readFile(sums, 'utf8')).trim().split(/\r?\n/);
  for (const file of [files.installer, files.portable, files.source]) {
    const matches = lines.filter(line => line.endsWith(file.name));
    if (matches.length !== 1 || !matches[0].toLowerCase().startsWith(file.sha256 + ' '))
      throw new Error('Unexpected published checksum for ' + file.name);
  }
  await writeFile(snapshot, JSON.stringify(data, null, 2) + '\n');
  console.log('Building the published release ' + tag);
}

export function mirrorHtml(html) {
  const result = html.replace(/(<meta (?:property="og:(?:url|image|image:secure_url)"|name="twitter:image") content=")https:\/\/yourkaikai\.github\.io\/Melos\//g, '$1' + mirror);
  if (!result.includes('rel="canonical" href="' + primary + '"') || !result.includes('property="og:url" content="' + mirror + '"'))
    throw new Error('Check the canonical and mirror URLs');
  return result;
}

async function azure() {
  const index = new URL('index.html', dist);
  await writeFile(index, mirrorHtml(await readFile(index, 'utf8')));
  await writeFile(new URL('staticwebapp.config.json', dist), JSON.stringify({
    mimeTypes: { '.mp4': 'video/mp4', '.mp3': 'audio/mpeg' },
  }));
}

async function verify(base) {
  const expected = await readJson(new URL('release.json', dist));
  const bundle = (await readFile(new URL('index.html', dist), 'utf8')).match(/src="\.\/(assets\/index-[\w-]+\.js)"/)?.[1];
  if (!bundle) throw new Error('Missing built script');
  const get = async (path, headers) => {
    const res = await fetch(base + path + '?deploy=' + Date.now(), { headers, signal: AbortSignal.timeout(15000) });
    if (!res.ok) throw new Error(path + ' HTTP ' + res.status);
    return res;
  };
  for (let n = 0; ; n++) {
    try {
      const homepage = await (await get('')).text();
      if (!homepage.includes(bundle) || !homepage.includes(expected.version) ||
          !homepage.includes('property="og:url" content="' + base + '"')) throw new Error('Previous homepage is still served');
      for (const name of ['release.json', 'latest.json', 'supporters.json', bundle]) {
        const bytes = Buffer.from(await (await get(name)).arrayBuffer());
        if (!bytes.equals(await readFile(new URL(name, dist)))) throw new Error('Content mismatch for ' + name);
      }
      const video = await get('assets/scenes/harbor.mp4', { Range: 'bytes=0-1023' });
      const bytes = Buffer.from(await video.arrayBuffer());
      if (video.status !== 206 || !video.headers.get('content-type')?.startsWith('video/mp4') ||
          !bytes.equals((await readFile(new URL('assets/scenes/harbor.mp4', dist))).subarray(0, 1024)))
        throw new Error('Incorrect background video range or media type');
      console.log(base + ' verified ' + expected.version + ' ' + bundle);
      return;
    } catch (err) {
      if (n >= 23) throw err;
      console.log(base + ' ' + err.message + ', retrying');
      await delay(10000);
    }
  }
}

if (import.meta.main) {
  switch (process.argv[2]) {
    case 'prepare': await prepare(); break;
    case 'azure': await azure(); break;
    case 'verify': await Promise.all([verify(primary), verify(mirror)]); break;
    default: throw new Error('Expected prepare, azure or verify');
  }
}
