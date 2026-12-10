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

export const MELOS_SITE_URL = 'https://yourkaikai.github.io/Melos/';
export const MELOS_DOWNLOAD_PAGE_URL = 'https://yourkaikai.github.io/Melos/#download';
export const MELOS_REPO_URL = 'https://github.com/Yourkaikai/Melos';
export const MELOS_ISSUES_URL = 'https://github.com/Yourkaikai/Melos/issues/new/choose';
export const MELOS_RELEASES_URL = `https://github.com/Yourkaikai/Melos/releases/tag/${RELEASE.version}`;

/**
 * Domestic high-speed mirror configuration (permanent public Quark Drive share
 * containing Melos-Setup-V1.4.2.exe, Melos-V1.4.2-win-x64.zip, and SHA256SUMS.txt).
 */
export const MELOS_MIRRORS = {
  quarkShareUrl: 'https://pan.quark.cn/s/2d22fe9c3d2a' as string,
} as const;

/** Community & feedback links (leave group fields empty until ready). */
export const MELOS_COMMUNITY = {
  qqGroupNumber: '' as string,
  qqGroupJoinUrl: '' as string,
  feedbackUrl: MELOS_ISSUES_URL,
} as const;

export const UPSTREAM_AF_REPO_URL = 'https://github.com/Fervent-Tempo/AF-Media-Bar';
export const UPSTREAM_FLUENT_REPO_URL = 'https://github.com/unchihugo/FluentFlyout';
export const GRADFLOW_REPO_URL = 'https://github.com/meerbahadin/gradflow';
export const UPSTREAM_AFDIAN_URL = 'https://ifdian.net/a/amorfate';
