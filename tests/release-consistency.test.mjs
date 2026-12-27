import assert from 'node:assert/strict';
import test from 'node:test';
import { createHash } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import { verifyFile, verifyPublishedInstaller } from '../website/scripts/verify-downloads.mjs';

test('BUG-112: reject a checksum from a different local build', async () => {
  const file = new URL(import.meta.url);
  const hash = createHash('sha256').update(await readFile(file)).digest('hex');
  await verifyFile(file, hash);
  await assert.rejects(verifyFile(file, '0'.repeat(64)), /mismatch/);
});

test('BUG-112: release page and update client must point to the same installer bytes', () => {
  const pkg = { url: 'https://example.org/setup.exe', size: 123, sha256: 'a'.repeat(64) };
  const good = { product: 'melos', schemaVersion: 1, version: '1.2.3', packages: [pkg] };
  const verify = manifest => verifyPublishedInstaller('V1.2.3', { ...pkg, href: pkg.url }, manifest);
  verify(good);
  for (const changed of [{ size: 456 }, { sha256: 'b'.repeat(64) }, { url: 'other' }]) {
    assert.throws(() => verify({ ...good, packages: [{ ...pkg, ...changed }] }), /disagree/);
  }
  for (const wrong of [null, { ...good, packages: {} }, { ...good, packages: [null] }, { ...good, version: '1.2.2' }, { ...good, packages: [pkg, pkg] }]) {
    assert.throws(() => verify(wrong), /disagree/);
  }
});

test('BUG-448: use the installer display tag for a numeric manifest version', () => {
  const pkg = { url: 'https://example.org/setup.exe', size: 123, sha256: 'b'.repeat(64) };
  const verify = (tag, version) => verifyPublishedInstaller(tag, { ...pkg, href: pkg.url },
    { product: 'melos', schemaVersion: 1, version, packages: [pkg] });
  verify('V2.0', '2.0.0');
  verify('V2.0', '2.0.0.0');
  verify('V2.0.1', '2.0.1.0');
  verify('V2.0.0.1', '2.0.0.1');
  for (const bad of ['2.0.1', '2.0.0.1', '2.00.0', '2.0', null]) {
    assert.throws(() => verify('V2.0', bad), /disagree/);
  }
  verify('V2.0.0', '2.0.0');
});

test('BUG-567: build and release use Node 24 capable GitHub actions', async () => {
  const minimum = new Map([['checkout', 5], ['setup-dotnet', 5], ['github-script', 8]]);
  for (const workflow of ['build', 'release']) {
    const yaml = await readFile(new URL(`../.github/workflows/${workflow}.yml`, import.meta.url), 'utf8');
    const found = new Set();
    for (const [, name, ref] of yaml.matchAll(/uses:\s*actions\/([\w-]+)@([^\r\n]+)/g)) {
      if (!minimum.has(name)) continue;
      // A full commit pin carries its release tag in the same line for review.
      const version = ref.match(/^(?:[0-9a-f]{40}\s+#\s*)?v(\d+)\b/);
      assert.ok(version && Number(version[1]) >= minimum.get(name), `${workflow}: actions/${name}@${ref}`);
      found.add(name);
    }
    for (const name of minimum.keys()) {
      if (workflow === 'release' || name !== 'github-script') assert.ok(found.has(name), `${workflow}: missing ${name}`);
    }
  }
});
