import releaseSnapshot from './release.json';

export interface Download {
  href: string;
  domestic?: string;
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
// Keep the desktop handoff on the site the phone could reach.
export const MELOS_DOWNLOAD_PAGE_URL = new URL('./#download',
  typeof window === 'undefined' ? MELOS_SITE_URL : window.location.href).href;
export const MELOS_REPO_URL = 'https://github.com/Yourkaikai/Melos';
export const MELOS_ISSUES_URL = 'https://github.com/Yourkaikai/Melos/issues/new/choose';
export const MELOS_RELEASES_URL = `https://github.com/Yourkaikai/Melos/releases/tag/${RELEASE.version}`;

/**
 * Domestic high-speed mirror configuration (permanent public Quark Drive share
 * enabled only for the version verified in that folder).
 */
export const MELOS_MIRRORS = {
  quarkVersion: 'V2.0.30' as string,
  quarkShareUrl: 'https://pan.quark.cn/s/2d22fe9c3d2a' as string,
} as const;

/** Community & feedback links (leave group fields empty until ready). */
export const MELOS_COMMUNITY = {
  qqGroupNumber: '' as string,
  qqGroupJoinUrl: '' as string,
  feedbackUrl: MELOS_ISSUES_URL,
} as const;
