import { useState } from 'react';
import { ArrowDown, ArrowUpRight, Check, Copy, Heart, Shield } from 'lucide-react';
import type { Locale } from '../data/content';
import { RELEASE } from '../data/release';

const WEBVIEW_URL = 'https://developer.microsoft.com/microsoft-edge/webview2/#download';

const DOWNLOAD_COPY = {
  zh: {
    heading: '下载 Melos',
    specLine: 'Windows 10 / 11 · x64 · GPL-3.0-or-later',
    source: 'Melos 由 Yourkaikai 维护。',
    installer: '安装版',
    installerTag: '推荐',
    installerDetail: '通过向导安装，可选择安装位置和桌面快捷方式。',
    installerAction: '下载安装版',
    portable: '便携版',
    portableTag: 'ZIP · 解压即用',
    portableDetail: '解压后运行 AFMediaBar.exe，保留同目录下的 Assets 文件夹。',
    portableAction: '下载便携版',
    preview: '开发预览。发布构建提供安装包、便携包和源码下载。',
    sourcePackage: '对应源码',
    sourceAction: '下载对应源码',
    verification: '发行说明与 SHA-256 校验',
    checksumFile: '下载 SHA256SUMS.txt',
    verificationHint: '在下载目录运行以下 PowerShell 命令，再核对文件的 SHA-256。',
    copy: '复制',
    copied: '已复制',
    copyFailed: '请手动选择并复制校验值。',
    supportEyebrow: '独立开源 · 免费无广告',
    supportTitle: '如果 Melos 每天在任务栏陪你听歌',
    supportDesc: '欢迎请开发者喝杯咖啡，支持光场着色器、玻璃水光学与歌词引擎持续打磨。',
    supportCta: '赞赏支持 Melos',
    faq: '常见问题',
    webview: '下载 WebView2 Runtime',
    faqs: [
      {
        q: '运行 Melos 需要哪些组件？',
        a: '安装版与便携版均自带 .NET 10 运行时。专注模式使用 Microsoft Edge WebView2 Runtime，缺失时可从微软官网下载安装。',
        url: WEBVIEW_URL,
      },
      {
        q: 'Windows 提示未知发布者怎么办？',
        a: '请从本页下载安装包，并用同版本的 SHA256SUMS.txt 核对哈希值。若校验结果不一致，请删除文件并重新下载。',
      },
      {
        q: '为什么任务栏没有显示正在播放的歌曲？',
        a: 'Melos 通过 Windows 系统媒体会话（GSMTC）读取播放信息，零 Explorer 注入。请先在播放器里开始播放一首歌，并确认设置中已开启「系统媒体控制」。',
      },
      {
        q: '支持哪些音乐播放器？',
        a: 'Melos 可读取 QQ 音乐、网易云音乐、Spotify 和浏览器等应用提供的 Windows 系统媒体会话。可用的播放控制随播放器而异。',
      },
      {
        q: '如何卸载 Melos？',
        a: '安装版可从 Windows「已安装的应用」卸载。便携版可退出后删除整个程序目录。设置与缓存保存在 %LOCALAPPDATA%\\AFMediaBar。',
      },
    ],
  },
  en: {
    heading: 'Download Melos',
    specLine: 'Windows 10 / 11 · x64 · GPL-3.0-or-later',
    source: 'Melos is maintained by Yourkaikai.',
    installer: 'Installer',
    installerTag: 'Recommended',
    installerDetail: 'Guided setup with a choice of install location and an optional desktop shortcut.',
    installerAction: 'Download Installer',
    portable: 'Portable',
    portableTag: 'ZIP · Extract & run',
    portableDetail: 'Extract the ZIP and run AFMediaBar.exe. Keep the Assets folder beside it.',
    portableAction: 'Download ZIP',
    preview: 'Development preview. The release build includes the installer, portable package, and source downloads.',
    sourcePackage: 'Corresponding source',
    sourceAction: 'Download corresponding source',
    verification: 'Release notes & SHA-256 verification',
    checksumFile: 'Download SHA256SUMS.txt',
    verificationHint: 'Run this PowerShell command in your download folder and compare the SHA-256 hash.',
    copy: 'Copy',
    copied: 'Copied',
    copyFailed: 'Select and copy the checksum manually.',
    supportEyebrow: 'Independent · Free & Ad-Free',
    supportTitle: 'Enjoying Melos in your daily taskbar?',
    supportDesc: 'Buy the creator a coffee to support upcoming shaders, blown-glass water optics, and lyrics work.',
    supportCta: 'Support Melos',
    faq: 'Frequently asked questions',
    webview: 'Download WebView2 Runtime',
    faqs: [
      {
        q: 'What do I need to run Melos?',
        a: 'Both packages bundle the .NET 10 runtime. Focus mode uses Microsoft Edge WebView2 Runtime. If it is missing, install it from Microsoft.',
        url: WEBVIEW_URL,
      },
      {
        q: 'What if Windows shows an unknown publisher warning?',
        a: 'Download from this page and compare the SHA-256 hash against SHA256SUMS.txt for the same release. If it differs, delete the file and download it again.',
      },
      {
        q: 'Why is the current track missing?',
        a: 'Melos reads playback state from Windows GSMTC with zero Explorer injection. Start playing a track and verify system media controls are enabled in your player settings.',
      },
      {
        q: 'Which music players work with Melos?',
        a: 'Melos can read Windows media sessions from apps such as QQ Music, NetEase Cloud Music, Spotify, and web browsers. Available playback controls vary by player.',
      },
      {
        q: 'How do I uninstall Melos?',
        a: 'Remove the installer build via Windows Installed Apps. To remove the portable build, exit Melos and delete the folder. Settings and cache live in %LOCALAPPDATA%\\AFMediaBar.',
      },
    ],
  },
} as const;

const PACKAGE_SIZE = new Intl.NumberFormat('en', { maximumFractionDigits: 1 });

function DownloadArrow({ external = false }: { external?: boolean }) {
  return external ? <ArrowUpRight size={14} aria-hidden="true" /> : <ArrowDown size={14} aria-hidden="true" />;
}

interface DownloadSectionProps {
  locale: Locale;
  onOpenSponsor: () => void;
}

/**
 * ACT 5B — Calm, De-Noised Swiss Download Ledger, Whisper Utility Drawer & Tasteful Support Band.
 */
export function DownloadSection({ locale, onOpenSponsor }: DownloadSectionProps) {
  const copy = DOWNLOAD_COPY[locale];
  const [copyResult, setCopyResult] = useState<{ hash: string; success: boolean }>();
  const { downloads } = RELEASE;
  const changelog = locale === 'zh' ? RELEASE.changelog : RELEASE.englishChangelog;

  const packages = [
    {
      name: copy.installer,
      tag: copy.installerTag,
      detail: copy.installerDetail,
      label: copy.installerAction,
      filename: RELEASE.installerFilename,
      download: downloads?.installer,
      primary: true,
    },
    {
      name: copy.portable,
      tag: copy.portableTag,
      detail: copy.portableDetail,
      label: copy.portableAction,
      filename: RELEASE.portableFilename,
      download: downloads?.portable,
      primary: false,
    },
  ];
  const verifiedFiles = downloads && [
    { name: copy.installer, filename: RELEASE.installerFilename, digest: downloads.installer.sha256 },
    { name: copy.portable, filename: RELEASE.portableFilename, digest: downloads.portable.sha256 },
    { name: copy.sourcePackage, filename: RELEASE.sourceFilename, digest: downloads.source.sha256 },
  ];

  async function copyDigest(hash: string) {
    try {
      await navigator.clipboard.writeText(hash);
      setCopyResult({ hash, success: true });
    } catch {
      setCopyResult({ hash, success: false });
    }
  }

  return (
    <>
      <section
        id="download"
        tabIndex={-1}
        data-scroll-stage="download"
        className="dl-act"
        aria-labelledby="download-heading"
      >
        <div className="desk-wrap">
          {/* Calm Monumental Header (zero crowded right paragraphs or awkward parentheses!) */}
          <div className="dl-head">
            <h2 id="download-heading" className="open-title">
              {copy.heading}
            </h2>
            <div className="dl-head__meta">
              <p className="dl-head__version">
                <strong>{RELEASE.title}</strong>
                <span>{copy.specLine}</span>
              </p>
              <p className="dl-head__source">{copy.source}</p>
            </div>
          </div>

          {!downloads && <p className="dl-head__source">{copy.preview}</p>}
          <div className="dl-ledger">
            {packages.map((file) => (
              <article
                key={file.filename}
                className={'dl-col' + (file.primary ? ' dl-col--primary' : '')}
              >
                <header className="dl-col__top">
                  <h3>{file.name}</h3>
                  <span className="dl-col__tag">{file.tag}</span>
                </header>

                <p className="dl-col__detail">{file.detail}</p>

                <div className="dl-col__foot">
                  {file.download && (
                    <div className="dl-col__actions">
                      <a className={file.primary ? 'btn-porcelain dl-btn' : 'btn-hairline dl-btn'} href={file.download.href} download>
                        <DownloadArrow />
                        <span>{file.label}</span>
                      </a>
                    </div>
                  )}

                  <p className="dl-col__file">
                    <code>{file.filename}</code>
                    <span>{file.download ? `${PACKAGE_SIZE.format(file.download.size / 1048576)} MiB` : 'win-x64'}</span>
                  </p>
                </div>
              </article>
            ))}
          </div>

          <div className="dl-utility">
            <details className="hairline-details dl-verify">
              <summary>
                <span className="dl-verify__title">
                  <Shield size={14} aria-hidden="true" />
                  <span>{copy.verification}</span>
                </span>
              </summary>
              <div className="hairline-details__body">
                <ul className="dl-changelog">
                  {changelog.map((item) => (
                    <li key={item}>{item}</li>
                  ))}
                </ul>
                {verifiedFiles && (
                  <>
                    <p>{copy.verificationHint}</p>
                    <code className="verify-cmd">{`Get-FileHash .\\${RELEASE.installerFilename} -Algorithm SHA256`}</code>
                    <dl className="verify-digests">
                      {verifiedFiles.map(({ name, filename, digest }) => {
                        const copied = copyResult?.hash === digest && copyResult.success;
                        const CopyIcon = copied ? Check : Copy;
                        return (
                          <div key={filename}>
                            <dt>{name} · SHA-256</dt>
                            <dd>
                              <code>{digest}</code>
                              <button
                                type="button"
                                className="verify-copy-btn"
                                onClick={() => void copyDigest(digest)}
                                aria-label={`${name} · ${copied ? copy.copied : copy.copy} SHA-256`}
                              >
                                <CopyIcon size={14} aria-hidden="true" />
                                <span>{copied ? copy.copied : copy.copy}</span>
                              </button>
                            </dd>
                          </div>
                        );
                      })}
                    </dl>
                    <p role="status" className="verify-status">
                      {copyResult && (copyResult.success ? copy.copied : copy.copyFailed)}
                    </p>
                  </>
                )}
              </div>
            </details>
            {downloads && (
              <div className="dl-verify__links">
                <a className="text-link" href={downloads.source.href} download>
                  <span>{copy.sourceAction}</span>
                  <DownloadArrow />
                </a>
                <a className="text-link" href={downloads.checksums} download>
                  <span>{copy.checksumFile}</span>
                  <DownloadArrow />
                </a>
              </div>
            )}
          </div>
          {/* Separate, Unhurried, Restrained Support Melos Band (hairline accent CTA — never fights Download!) */}
          <div className="support-act" role="region" aria-labelledby="support-heading">
            <div className="support-strip">
              <div className="support-strip__copy">
                <span className="support-strip__eyebrow">{copy.supportEyebrow}</span>
                <h3 id="support-heading">{copy.supportTitle}</h3>
                <p>{copy.supportDesc}</p>
              </div>

              <button
                type="button"
                className="btn-support-quiet"
                aria-haspopup="dialog"
                aria-controls="sponsor-dialog"
                onClick={onOpenSponsor}
              >
                <Heart size={15} aria-hidden="true" />
                <span>{copy.supportCta}</span>
              </button>
            </div>
          </div>
        </div>
      </section>

      <section id="faq" tabIndex={-1} data-scroll-stage="faq" className="faq-act" aria-labelledby="faq-heading">
        <div className="desk-wrap faq-layout">
          <h2 id="faq-heading" className="open-title faq-title">
            {copy.faq}
          </h2>
          <div className="faq-list">
            {copy.faqs.map((item, index) => (
              <details key={index} className="hairline-details">
                <summary>{item.q}</summary>
                <div className="hairline-details__body">
                  <p>{item.a}</p>
                  {'url' in item && (
                    <a className="text-link" href={item.url} target="_blank" rel="noreferrer">
                      <span>{copy.webview}</span>
                      <DownloadArrow external />
                    </a>
                  )}
                </div>
              </details>
            ))}
          </div>
        </div>
      </section>
    </>
  );
}
