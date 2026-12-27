import { createHash } from 'node:crypto';
import { createReadStream } from 'node:fs';
import { mirrorBase } from '../../installer/cnb-release.mjs';

export async function verifyFile(path, expected) {
  const hash = createHash('sha256');
  for await (const chunk of createReadStream(path)) hash.update(chunk);
  if (hash.digest('hex') !== expected) throw new Error(`SHA-256 mismatch: ${path}`);
}

// BUG-448. Match update tags such as V2.0 for manifest version 2.0.0.
function releaseTag(value) {
  if (typeof value !== 'string' || !/^(?:0|[1-9]\d*)(?:\.(?:0|[1-9]\d*)){2,3}$/.test(value)) return null;
  const parts = value.split('.');
  while (parts.length > 2 && parts.at(-1) === '0') parts.pop();
  return 'V' + parts.join('.');
}

// The crawler, the no-JS page and the interactive UI must point to the same asset.
export function setDownloadMetadata(template, version, href) {
  let count = 0;
  const result = template.replace(/(<script type="application\/ld\+json">)([\s\S]*?)(<\/script>)/g,
    (tag, open, content, close) => {
      const entry = JSON.parse(content);
      if (entry['@type'] !== 'SoftwareApplication' || entry.name !== 'Melos') return tag;
      count++;
      const json = JSON.stringify({ ...entry, softwareVersion: version, downloadUrl: href });
      return open + json.replaceAll('<', '\\u003c') + close;
    });
  if (count !== 1) throw new Error('Expected one Melos SoftwareApplication entry.');
  return result;
}

export function verifyPublishedInstaller(version, installer, manifest) {
  const candidates = Array.isArray(manifest?.packages) ? manifest.packages.filter(pkg => pkg?.url === installer.href) : [];
  if (manifest?.schemaVersion !== 1 || manifest.product !== 'melos' ||
      !version || !releaseTag(manifest.version) || (version !== releaseTag(manifest.version) && version !== `V${manifest.version}`) || candidates.length !== 1 ||
      candidates[0].size !== installer.size || String(candidates[0].sha256).toLowerCase() !== installer.sha256.toLowerCase()) {
    throw new Error(`Installer and docs/latest.json disagree for ${version}. Use the verified published assets and update manifest.`);
  }
}

// Do not infer a ZIP mirror from an EXE link. Both files need the publisher's
// per-release proof, and must match the local GitHub assets used for this build.
export function applyVerifiedMirrors(version, downloads, manifest) {
  const mirrors = Array.isArray(manifest?.packages)
    ? manifest.packages.filter(pkg => pkg?.url?.startsWith?.('https://cnb.cool/')) : [];
  const copy = mirrors.length === 1 ? mirrors[0] : null;
  const portable = manifest?.downloads?.portableMirror;
  if (!portable || typeof copy?.url !== 'string') return;
  const repo = /^https:\/\/cnb\.cool\/(.+?)\/-\/releases\/download\//.exec(copy.url)?.[1];
  if (!repo) return;
  let base;
  try {
    verifyPublishedInstaller(version, downloads.installer, manifest);
    base = mirrorBase(version, repo);
  } catch {
    return;
  }
  function matches(file, candidate, name) {
    return file.href === 'https://github.com/Yourkaikai/Melos/releases/download/' + version + '/' + name &&
      candidate.url === base + name && candidate.size === file.size && String(candidate.sha256).toLowerCase() === file.sha256.toLowerCase();
  }
  if (matches(downloads.installer, copy, 'Melos-Setup-' + version + '.exe') &&
      matches(downloads.portable, portable, 'Melos-' + version + '-win-x64.zip')) {
    downloads.installer.domestic = copy.url;
    downloads.portable.domestic = portable.url;
    return true;
  }
}
