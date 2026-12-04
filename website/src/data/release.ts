import releaseSnapshot from './release.json';

interface Download {
  href: string;
  size: number;
  sha256: string;
}

interface ReleaseDownloads {
  installer: Download;
  portable: Download;
  source: Download;
  checksums: string;
}

declare const __MELOS_DOWNLOADS__: ReleaseDownloads | undefined;

export const RELEASE = {
  ...releaseSnapshot,
  downloads: typeof __MELOS_DOWNLOADS__ === 'undefined' ? undefined : __MELOS_DOWNLOADS__,
};

export const UPSTREAM_AF_REPO_URL = 'https://github.com/Fervent-Tempo/AF-Media-Bar';
export const UPSTREAM_FLUENT_REPO_URL = 'https://github.com/unchihugo/FluentFlyout';
export const GRADFLOW_REPO_URL = 'https://github.com/meerbahadin/gradflow';
export const UPSTREAM_AFDIAN_URL = 'https://ifdian.net/a/amorfate';
