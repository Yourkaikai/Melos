import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';
import { fileURLToPath } from 'node:url';
import { createElement } from 'react';
import { renderToString } from 'react-dom/server';
import { createServer } from 'vite';

const root = fileURLToPath(new URL('../', import.meta.url));
const current = JSON.parse(await readFile(new URL('../src/data/release.json', import.meta.url), 'utf8'));

const supporters = JSON.parse(await readFile(new URL('../../docs/supporters.json', import.meta.url), 'utf8'));

// Use complete filenames deliberately different from the project's default naming convention.
const future = {
  version: 'V9.8.7',
  installerFilename: 'Melos-Preview-V9.8.7-x64.exe',
  portableFilename: 'Melos-V9.8.7-arm64-portable.zip',
};
const legacy = {
  version: 'V1.4.2',
  installerFilename: 'Melos-Setup-V1.4.2.exe',
  portableFilename: 'Melos-V1.4.2-win-x64.zip',
};

for (const fixture of [future, legacy, current]) {
  test('BUG-401: download instructions use release filenames for ' + fixture.version, async () => {
    const release = { ...current, ...fixture };
    const info = file => ({ href: 'https://example.invalid/' + file, size: 100, sha256: 'a'.repeat(64) });
    const downloads = {
      installer: info(release.installerFilename),
      portable: info(release.portableFilename),
      source: info(release.sourceFilename),
      checksums: 'https://example.invalid/sums',
    };
    const server = await createServer({
      root, configFile: false, appType: 'custom', logLevel: 'error',
      server: { middlewareMode: true, hmr: false, watch: null },
      optimizeDeps: { noDiscovery: true },
      define: { __MELOS_DOWNLOADS__: JSON.stringify(downloads) },
      plugins: [{
        name: 'fixture-release',
        enforce: 'pre',
        load(id) {
          if (id.endsWith('/src/data/release.json')) return JSON.stringify(release);
        },
      }],
    });
    try {
      const { DownloadSection } = await server.ssrLoadModule('/src/components/DownloadSection.tsx');
      const { MELOS_MIRRORS, RELEASE } = await server.ssrLoadModule('/src/data/release.ts');
      const { CommunityFooter } = await server.ssrLoadModule('/src/components/CommunityFooter.tsx');
      assert.equal(RELEASE.version, fixture.version);
      for (const locale of ['zh', 'en']) {
        const footer = renderToString(createElement(CommunityFooter, { locale, sponsorTriggerRef: { current: null } }));
        assert.ok(footer.includes(locale === 'zh' ? 'href="./privacy/"' : 'href="./privacy/en/"'));
        const thanks = footer.match(/<section class="sponsor-thanks">([\s\S]*?)<\/section>/)?.[1] ?? '';
        const entries = [...thanks.matchAll(/<li>[\s\S]*?<\/li>/g)].map(match => match[0]);
        assert.deepEqual(entries, supporters.map(name => renderToString(createElement('li', null, name))));
        const html = renderToString(createElement(DownloadSection, { locale, onOpenSponsor() {} }));
        assert.ok(html.includes(locale === 'zh' ? '检查更新' : 'Check for updates'));
        assert.ok(html.includes(locale === 'zh' ? '来不及写日志' : 'before it can write a log'));
        const descriptions = [...html.matchAll(/<p class="dl-col__detail">([^<]+)<\/p>/g)].map(match => match[1]);
        const steps = html.match(/class="dl-reassure__item"[\s\S]*?<p>([^<]+)<\/p>/)?.[1];
        const names = text => text?.match(/[\w.-]*Melos-[\w.-]+\.(?:exe|zip)/g);
        assert.equal(descriptions.length, 2);
        assert.deepEqual(names(descriptions[0]), [fixture.installerFilename], locale + ' installer');
        assert.deepEqual(names(descriptions[1]), [fixture.portableFilename], locale + ' portable');
        assert.deepEqual(names(steps), [fixture.installerFilename], locale + ' first launch');
        assert.ok(steps.includes(locale === 'zh' ? '媒体与通知' : 'Media &amp; alerts'));
        assert.ok(steps.includes(locale === 'zh' ? '重新检测' : 'Re-scan'));
        assert.ok(html.includes(locale === 'zh' ? '检查遮挡' : 'Check for overlap'));
        assert.ok(html.includes(locale === 'zh' ? '允许浏览器网页与其他播放器' : 'Allow web browsers &amp; other players'));
        const mirror = MELOS_MIRRORS.quarkShareUrl.trim();
        const verifiedVersion = MELOS_MIRRORS.quarkVersion;
        const showsMirror = markup => markup.includes('href="' + mirror + '"');
        assert.equal(showsMirror(html), Boolean(mirror && locale === 'zh' && fixture.version === verifiedVersion));

        // The website can go live before a shared folder finishes syncing.
        // Exercise both states even when today's release already matches the folder.
        if (fixture === current) {
          try {
            for (const version of [legacy.version, current.version]) {
              MELOS_MIRRORS.quarkVersion = version;
              const preview = renderToString(createElement(DownloadSection, { locale, onOpenSponsor() {} }));
              assert.equal(showsMirror(preview), Boolean(mirror && locale === 'zh' && version === current.version));
            }
          } finally {
            MELOS_MIRRORS.quarkVersion = verifiedVersion;
          }
        }
      }
    } finally {
      await server.close();
    }
  });
}
