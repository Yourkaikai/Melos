import { useEffect, useState } from 'react';
import { ArrowDown, ArrowUpRight, Check, Copy, Heart, Shield } from 'lucide-react';
import type { Locale } from '../data/content';
import {
  MELOS_COMMUNITY,
  MELOS_DOWNLOAD_PAGE_URL,
  MELOS_ISSUES_URL,
  MELOS_MIRRORS,
  RELEASE,
} from '../data/release';

const WEBVIEW_URL = 'https://developer.microsoft.com/microsoft-edge/webview2/#download';

interface FaqItem {
  q: string;
  a: string;
  url?: string;
  urlLabel?: string;
}

const DOWNLOAD_COPY: Record<
  Locale,
  {
    heading: string;
    specLine: string;
    source: string;
    installer: string;
    installerTag: string;
    installerDetail: string;
    installerAction: string;
    installerMirrorAction: string;
    installerGithubAction: string;
    portable: string;
    portableTag: string;
    portableDetail: string;
    portableAction: string;
    portableMirrorAction: string;
    portableGithubAction: string;
    preview: string;
    sourcePackage: string;
    sourceAction: string;
    verification: string;
    checksumFile: string;
    verificationHint: string;
    copy: string;
    copied: string;
    copyFailed: string;
    mobileBridgeEyebrow: string;
    mobileBridgeTitle: string;
    mobileBridgeDesc: string;
    mobileBridgeCopyBtn: string;
    mobileBridgeCopiedBtn: string;
    mobileBridgeCopyFallback: string;
    mobileBridgeMirrorBtn: string;
    mobileBridgeHint: string;
    reassureTitle: string;
    reassureBody: string;
    reassureSizeNote: string;
    reassureFeedbackPrefix: string;
    reassureFeedbackAction: string;
    supportEyebrow: string;
    supportTitle: string;
    supportDesc: string;
    supportCta: string;
    faq: string;
    faqs: readonly FaqItem[];
  }
> = {
  zh: {
    heading: '下载 Melos',
    specLine: 'Windows 10 / 11 · x64 · GPL-3.0-or-later · 开源免费无广告',
    source: 'Melos 由 Yourkaikai 维护，内置自包含 .NET 10 运行时，安装后即可运行。',
    installer: '安装版',
    installerTag: '推荐 · 免管理员权限',
    installerDetail: '通过向导安装，默认装到当前用户目录，可自选路径与桌面快捷方式。',
    installerAction: '下载安装版（GitHub 直链）',
    installerMirrorAction: '国内高速下载（夸克网盘）',
    installerGithubAction: 'GitHub 官方直链',
    portable: '便携版',
    portableTag: 'ZIP · 解压即用',
    portableDetail: '解压后运行 AFMediaBar.exe，保留同目录下的 Assets 文件夹。',
    portableAction: '下载便携版（GitHub 直链）',
    portableMirrorAction: '国内高速下载（夸克网盘）',
    portableGithubAction: 'GitHub 直链',
    preview: '开发预览。发布构建提供安装包、便携包和源码下载。',
    sourcePackage: '对应源码',
    sourceAction: '下载对应源码',
    verification: '发行说明与 SHA-256 校验',
    checksumFile: '下载 SHA256SUMS.txt',
    verificationHint: '在下载目录运行以下 PowerShell 命令，核对文件 SHA-256（不同渠道文件哈希完全一致）。',
    copy: '复制',
    copied: '已复制',
    copyFailed: '请手动选择并复制校验值。',
    mobileBridgeEyebrow: '当前为手机或非 Windows 设备',
    mobileBridgeTitle: 'Melos 是 Windows 桌面软件，发到电脑安装更省心',
    mobileBridgeDesc: '抖音、小红书或微信内置浏览器无法直接安装 .exe。复制下载页链接发给微信「文件传输助手」，回到 Windows 电脑打开即可快速安装。',
    mobileBridgeCopyBtn: '复制下载页链接发电脑',
    mobileBridgeCopiedBtn: '已复制，去发给电脑吧',
    mobileBridgeCopyFallback: `请手动复制地址在电脑打开：${MELOS_DOWNLOAD_PAGE_URL}`,
    mobileBridgeMirrorBtn: '手机先存夸克网盘',
    mobileBridgeHint: '也可以点右上角收藏本页，回到 Windows 10 / 11 电脑再下载。',
    reassureTitle: '开源免费 · 无广告无遥测 · 首次安装 SmartScreen 提示说明',
    reassureBody: '独立个人开源软件暂未购买商业代码签名证书，首次双击安装包如遇 Windows「已保护你的电脑 / 未知发布者」蓝色弹窗，点击「更多信息 → 仍要运行」即可继续。默认按当前用户安装（无需管理员权限），主程序沿用上游名称 AFMediaBar.exe，可展开下方核对 SHA-256。',
    reassureSizeNote: '安装版约 122.0 MiB（127.9 MB）、便携版约 145.8 MiB（152.9 MB），均内置自包含 .NET 10 运行时，无需另装运行库。',
    reassureFeedbackPrefix: '遇到问题或想提建议？',
    reassureFeedbackAction: '前往 GitHub Issues 反馈',
    supportEyebrow: '独立开源 · 免费无广告',
    supportTitle: '如果 Melos 每天在任务栏陪你听歌',
    supportDesc: '欢迎请开发者喝杯咖啡，支持光场着色器、玻璃水光学与歌词引擎持续打磨。',
    supportCta: '赞赏支持 Melos',
    faq: '常见问题',
    faqs: [
      {
        q: '为什么任务栏没有显示正在播放的歌曲？',
        a: '请先在音乐软件中开始播放一首歌（未播放时任务栏默认只保留小音符图标）。Melos 通过 Windows 原生系统媒体控制（GSMTC）读取播放状态，零 Explorer 注入。若仍未显示，请检查播放器设置：① 网易云音乐：设置 → 快捷键 / 常规 → 开启「系统媒体控制（SMTC）」；② QQ 音乐：设置 → 常规设置 / 热键 → 开启「系统媒体控制」；③ Spotify：设置 → 显示 → 开启「使用媒体键时显示桌面叠加层」；④ 酷狗 20.1+ 与 Chrome / Edge 网页听歌通常默认支持。改完设置后可右键 Melos 托盘图标点击「重新连接播放器」。',
      },
      {
        q: 'Windows 提示「已保护你的电脑 / 未知发布者」怎么办？',
        a: 'Melos 为个人开源项目（GPL-3.0-or-later），暂未购买商业签名证书，因此首次运行会触发 SmartScreen 提醒。请从本页获取安装包，点击弹窗里的「更多信息 → 仍要运行」即可安装；也可以用同版本的 SHA256SUMS.txt 核对哈希值，若校验不一致请删除并重新下载。',
      },
      {
        q: '运行 Melos 或副屏「专注模式」需要哪些系统组件？',
        a: '安装版与便携版均自带 .NET 10 运行时，无需额外安装框架。副屏专注模式使用 Microsoft Edge WebView2 Runtime（Windows 11 默认自带）；若部分精简版 Windows 10 无法加载专注模式，从微软官网补装一次 WebView2 Runtime 即可。',
        url: WEBVIEW_URL,
        urlLabel: '下载 WebView2 Runtime',
      },
      {
        q: '支持哪些音乐播放器？',
        a: 'Melos 可读取 QQ 音乐、网易云音乐、Spotify、Apple Music、酷狗音乐、汽水音乐和浏览器等应用提供的 Windows 系统媒体会话。可用的播放控制随播放器而异。',
      },
      {
        q: '遇到 Bug 或想提新功能建议去哪里反馈？',
        a: '欢迎前往 Melos GitHub Issues 提交反馈（附带 Windows 版本、Melos 版本和正在使用的播放器名称即可快速定位）。',
        url: MELOS_ISSUES_URL,
        urlLabel: '前往 GitHub Issues 反馈',
      },
      {
        q: '如何卸载 Melos？',
        a: '安装版可从 Windows「已安装的应用」卸载。便携版可退出后删除整个程序目录。设置与缓存保存在 %LOCALAPPDATA%\\AFMediaBar。',
      },
    ],
  },
  en: {
    heading: 'Download Melos',
    specLine: 'Windows 10 / 11 · x64 · GPL-3.0-or-later · Free & Open Source',
    source: 'Melos is maintained by Yourkaikai. Both packages bundle the self-contained .NET 10 runtime.',
    installer: 'Installer',
    installerTag: 'Recommended · No admin needed',
    installerDetail: 'Guided per-user setup with a choice of install location and an optional desktop shortcut.',
    installerAction: 'Download Installer (GitHub)',
    installerMirrorAction: 'China Mirror (Quark Drive)',
    installerGithubAction: 'GitHub Direct',
    portable: 'Portable',
    portableTag: 'ZIP · Extract & run',
    portableDetail: 'Extract the ZIP and run AFMediaBar.exe. Keep the Assets folder beside it.',
    portableAction: 'Download ZIP (GitHub)',
    portableMirrorAction: 'China Mirror (Quark Drive)',
    portableGithubAction: 'GitHub Direct',
    preview: 'Development preview. The release build includes the installer, portable package, and source downloads.',
    sourcePackage: 'Corresponding source',
    sourceAction: 'Download corresponding source',
    verification: 'Release notes & SHA-256 verification',
    checksumFile: 'Download SHA256SUMS.txt',
    verificationHint: 'Run this PowerShell command in your download folder and compare the SHA-256 hash.',
    copy: 'Copy',
    copied: 'Copied',
    copyFailed: 'Select and copy the checksum manually.',
    mobileBridgeEyebrow: 'Viewing on mobile or non-Windows',
    mobileBridgeTitle: 'Melos is a Windows desktop app — open this page on your PC',
    mobileBridgeDesc: 'Mobile browsers cannot install Windows .exe packages. Copy the download link and send it to your Windows 10/11 PC.',
    mobileBridgeCopyBtn: 'Copy download link for PC',
    mobileBridgeCopiedBtn: 'Copied — open on your PC',
    mobileBridgeCopyFallback: `Copy this link on your Windows PC: ${MELOS_DOWNLOAD_PAGE_URL}`,
    mobileBridgeMirrorBtn: 'Save on Quark Drive',
    mobileBridgeHint: 'You can also bookmark this page and return on your Windows desktop.',
    reassureTitle: 'Free & open source · Zero ads or telemetry · Windows SmartScreen note',
    reassureBody: 'Melos is an independent open-source project without a paid code-signing certificate yet. If SmartScreen shows an unknown publisher prompt, click "More info" -> "Run anyway". Default per-user setup requires no UAC elevation, the binary keeps the upstream AFMediaBar.exe name, and every build is verifiable via SHA-256 below.',
    reassureSizeNote: 'Installer ~122.0 MiB (127.9 MB) and portable ZIP ~145.8 MiB (152.9 MB) include the self-contained .NET 10 runtime.',
    reassureFeedbackPrefix: 'Found a bug or have a suggestion?',
    reassureFeedbackAction: 'Open a GitHub Issue',
    supportEyebrow: 'Independent · Free & Ad-Free',
    supportTitle: 'Enjoying Melos in your daily taskbar?',
    supportDesc: 'Buy the creator a coffee to support upcoming shaders, blown-glass water optics, and lyrics work.',
    supportCta: 'Support Melos',
    faq: 'Frequently asked questions',
    faqs: [
      {
        q: 'Why is the current track missing?',
        a: 'Start playing a track first (while idle, Melos keeps only a quiet note icon on the taskbar). Melos reads playback state from Windows GSMTC with zero Explorer injection. Verify system media controls are enabled in your player settings (NetEase, QQ Music, Spotify, or browser), then right-click the Melos tray icon and choose "Reconnect player".',
      },
      {
        q: 'What if Windows shows an unknown publisher warning?',
        a: 'Melos is an open-source project (GPL-3.0-or-later) without a paid EV signing certificate yet. Click "More info" -> "Run anyway" in the SmartScreen prompt, and verify the SHA-256 hash against SHA256SUMS.txt for the same release. If it differs, delete the file and download it again.',
      },
      {
        q: 'What do I need to run Melos and Focus mode?',
        a: 'Both packages bundle the .NET 10 runtime. Focus mode uses Microsoft Edge WebView2 Runtime (preinstalled on Windows 11). If it is missing on Windows 10, install it from Microsoft.',
        url: WEBVIEW_URL,
        urlLabel: 'Download WebView2 Runtime',
      },
      {
        q: 'Which music players work with Melos?',
        a: 'Melos can read Windows media sessions from apps such as QQ Music, NetEase Cloud Music, Spotify, Apple Music, Kugou Music, Soda Music, and web browsers. Available playback controls vary by player.',
      },
      {
        q: 'Where can I report bugs or request features?',
        a: 'Open an issue on Melos GitHub Issues with your Windows version, Melos version, and music player.',
        url: MELOS_ISSUES_URL,
        urlLabel: 'Open GitHub Issues',
      },
      {
        q: 'How do I uninstall Melos?',
        a: 'Remove the installer build via Windows Installed Apps. To remove the portable build, exit Melos and delete the folder. Settings and cache live in %LOCALAPPDATA%\\AFMediaBar.',
      },
    ],
  },
};

const PACKAGE_SIZE = new Intl.NumberFormat('en', { maximumFractionDigits: 1 });

function DownloadArrow({ external = false }: { external?: boolean }) {
  return external ? <ArrowUpRight size={14} aria-hidden="true" /> : <ArrowDown size={14} aria-hidden="true" />;
}

function useShowMobileBridge() {
  const [show, setShow] = useState(false);

  useEffect(() => {
    const ua = navigator.userAgent || '';
    const isMobileOrNonWindows =
      /Android|iPhone|iPad|iPod|Mobile|MicroMessenger|BytedanceWebview|Aweme|xhs/i.test(ua) ||
      !/Windows NT/i.test(ua);
    const mq = window.matchMedia('(max-width: 760px)');
    const sync = () => setShow(isMobileOrNonWindows || mq.matches);
    sync();
    mq.addEventListener('change', sync);
    return () => mq.removeEventListener('change', sync);
  }, []);

  return show;
}

async function writeToClipboard(text: string): Promise<boolean> {
  try {
    await navigator.clipboard.writeText(text);
    return true;
  } catch {
    try {
      const input = document.createElement('textarea');
      input.value = text;
      input.setAttribute('readonly', '');
      input.style.position = 'fixed';
      input.style.opacity = '0';
      document.body.appendChild(input);
      input.select();
      const ok = document.execCommand('copy');
      document.body.removeChild(input);
      return ok;
    } catch {
      return false;
    }
  }
}

interface DownloadSectionProps {
  locale: Locale;
  onOpenSponsor: () => void;
}

/**
 * ACT 5B — Calm, De-Noised Swiss Download Ledger, Mobile-to-PC Bridge, SmartScreen Reassurance & Support Band.
 */
export function DownloadSection({ locale, onOpenSponsor }: DownloadSectionProps) {
  const zh = locale === 'zh';
  const copy = DOWNLOAD_COPY[locale];
  const showMobileBridge = useShowMobileBridge();
  const [copyResult, setCopyResult] = useState<{ hash: string; success: boolean }>();
  const [bridgeCopyState, setBridgeCopyState] = useState<'idle' | 'copied' | 'failed'>('idle');
  const [groupCopyState, setGroupCopyState] = useState<'idle' | 'copied'>('idle');
  const { downloads } = RELEASE;
  const changelog = zh ? RELEASE.changelog : RELEASE.englishChangelog;
  const quarkMirrorUrl = MELOS_MIRRORS.quarkShareUrl.trim();
  const showChinaMirror = Boolean(zh && quarkMirrorUrl);

  const packages = [
    {
      name: copy.installer,
      tag: copy.installerTag,
      detail: copy.installerDetail,
      label: copy.installerAction,
      mirrorLabel: copy.installerMirrorAction,
      githubLabel: copy.installerGithubAction,
      filename: RELEASE.installerFilename,
      download: downloads?.installer,
      primary: true,
    },
    {
      name: copy.portable,
      tag: copy.portableTag,
      detail: copy.portableDetail,
      label: copy.portableAction,
      mirrorLabel: copy.portableMirrorAction,
      githubLabel: copy.portableGithubAction,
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
    const ok = await writeToClipboard(hash);
    setCopyResult({ hash, success: ok });
  }

  async function copyDownloadPageLink() {
    const ok = await writeToClipboard(MELOS_DOWNLOAD_PAGE_URL);
    setBridgeCopyState(ok ? 'copied' : 'failed');
  }

  async function copyGroupNumber() {
    if (!MELOS_COMMUNITY.qqGroupNumber) return;
    const ok = await writeToClipboard(MELOS_COMMUNITY.qqGroupNumber);
    if (ok) setGroupCopyState('copied');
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
          {/* Calm Monumental Header */}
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

          {showMobileBridge && (
            <aside className="dl-mobile-bridge" aria-label={copy.mobileBridgeEyebrow}>
              <div className="dl-mobile-bridge__copy">
                <p className="dl-mobile-bridge__eyebrow">{copy.mobileBridgeEyebrow}</p>
                <h3>{copy.mobileBridgeTitle}</h3>
                <p>{copy.mobileBridgeDesc}</p>
              </div>

              <div className="dl-mobile-bridge__actions">
                <button
                  type="button"
                  className="btn-porcelain"
                  onClick={() => void copyDownloadPageLink()}
                >
                  {bridgeCopyState === 'copied' ? (
                    <Check size={15} aria-hidden="true" />
                  ) : (
                    <Copy size={15} aria-hidden="true" />
                  )}
                  <span>
                    {bridgeCopyState === 'copied'
                      ? copy.mobileBridgeCopiedBtn
                      : copy.mobileBridgeCopyBtn}
                  </span>
                </button>

                {quarkMirrorUrl && (
                  <a
                    className="btn-hairline"
                    href={quarkMirrorUrl}
                    target="_blank"
                    rel="noreferrer"
                  >
                    <span>{copy.mobileBridgeMirrorBtn}</span>
                    <DownloadArrow external />
                  </a>
                )}

                {MELOS_COMMUNITY.qqGroupNumber && (
                  <button
                    type="button"
                    className="btn-hairline"
                    onClick={() => void copyGroupNumber()}
                  >
                    <span>
                      {groupCopyState === 'copied'
                        ? zh
                          ? `已复制交流群号 ${MELOS_COMMUNITY.qqGroupNumber}`
                          : `Copied group ${MELOS_COMMUNITY.qqGroupNumber}`
                        : zh
                          ? `复制交流群号：${MELOS_COMMUNITY.qqGroupNumber}`
                          : `Copy group: ${MELOS_COMMUNITY.qqGroupNumber}`}
                    </span>
                  </button>
                )}
              </div>

              <p role="status" className="dl-mobile-bridge__hint">
                {bridgeCopyState === 'failed'
                  ? copy.mobileBridgeCopyFallback
                  : copy.mobileBridgeHint}
              </p>
            </aside>
          )}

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
                      {showChinaMirror ? (
                        <>
                          <a
                            className={file.primary ? 'btn-porcelain dl-btn' : 'btn-hairline dl-btn'}
                            href={quarkMirrorUrl}
                            target="_blank"
                            rel="noreferrer"
                          >
                            <DownloadArrow external />
                            <span>{file.mirrorLabel}</span>
                          </a>
                          <a className="btn-hairline dl-btn dl-mirror" href={file.download.href} download>
                            <DownloadArrow />
                            <span>{file.githubLabel}</span>
                          </a>
                        </>
                      ) : (
                        <a
                          className={file.primary ? 'btn-porcelain dl-btn' : 'btn-hairline dl-btn'}
                          href={file.download.href}
                          download
                        >
                          <DownloadArrow />
                          <span>{file.label}</span>
                        </a>
                      )}
                    </div>
                  )}

                  <p className="dl-col__file">
                    <code>{file.filename}</code>
                    <span>
                      {file.download
                        ? `${PACKAGE_SIZE.format(file.download.size / 1048576)} MiB · ${PACKAGE_SIZE.format(file.download.size / 1000000)} MB`
                        : 'win-x64'}
                    </span>
                  </p>
                </div>
              </article>
            ))}
          </div>

          {/* Always-visible SmartScreen trust reassurance box right under Download CTAs */}
          <div className="dl-reassure" role="note" aria-label={copy.reassureTitle}>
            <div className="dl-reassure__item">
              <Shield size={16} aria-hidden="true" />
              <div>
                <strong>{copy.reassureTitle}</strong>
                <p>{copy.reassureBody}</p>
              </div>
            </div>
            <div className="dl-reassure__meta">
              <span>{copy.reassureSizeNote}</span>
              <span>
                {copy.reassureFeedbackPrefix}{' '}
                <a className="text-link" href={MELOS_ISSUES_URL} target="_blank" rel="noreferrer">
                  <span>{copy.reassureFeedbackAction}</span>
                  <DownloadArrow external />
                </a>
              </span>
            </div>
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
                  {item.url && item.urlLabel && (
                    <a className="text-link" href={item.url} target="_blank" rel="noreferrer">
                      <span>{item.urlLabel}</span>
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
