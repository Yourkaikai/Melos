import { useEffect, useState } from 'react';
import { ArrowDown, ArrowUpRight, Check, Copy, Heart, LifeBuoy, Shield } from 'lucide-react';
import type { Locale } from '../data/content';
import { PackageActions, usePackageDownload } from './PackageActions';
import {
  MELOS_COMMUNITY,
  MELOS_DOWNLOAD_PAGE_URL,
  MELOS_ISSUES_URL,
  MELOS_MIRRORS,
  RELEASE,
  type Download,
} from '../data/release';

const WEBVIEW_URL = 'https://developer.microsoft.com/microsoft-edge/webview2/#download';
const LOG_DIRECTORY = '%LOCALAPPDATA%\\AFMediaBar\\logs';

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
    signingPolicyTitle: string;
    signingPolicyRoles: string;
    signingPolicyPrivacy: string;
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
    supportTitle: string;
    supportDesc: string;
    supportCta: string;
    faq: string;
    faqs: readonly FaqItem[];
  }
> = {
  zh: {
    heading: '下载 Melos',
    specLine: 'Windows 10 1809+ / 11 · x64',
    source: '两个版本均免费开源，无广告。首次使用建议选安装版。',
    installer: '安装版',
    installerTag: '推荐，无需管理员权限',
    installerDetail: `双击 ${RELEASE.installerFilename} 安装到当前用户目录，后续可在「关于与更新」升级。`,
    installerAction: '下载安装版',
    installerMirrorAction: '夸克网盘 · EXE',
    installerGithubAction: 'GitHub 直链',
    portable: '便携版',
    portableTag: 'ZIP · 解压即用',
    portableDetail: `下载 ${RELEASE.portableFilename} 解压后运行 AFMediaBar.exe，并保留同目录下的 Assets 文件夹。`,
    portableAction: '下载便携版',
    portableMirrorAction: '夸克网盘 · ZIP',
    portableGithubAction: 'GitHub 直链',
    preview: '开发预览。发布构建提供安装包、便携包和源码下载。',
    sourcePackage: '对应源码',
    sourceAction: '下载对应源码',
    verification: '版本说明、SHA-256 与签名',
    signingPolicyTitle: '代码签名与隐私',
    signingPolicyRoles: '开发、审核与发布审批均由 Yourkaikai 负责。',
    signingPolicyPrivacy: 'Melos 默认联网检查更新、查找歌词，必要时也会查询封面。查找歌词或封面时，相关服务会收到歌曲信息。自动检查更新和在线歌词来源可在设置中关闭，封面查询独立运行。',
    checksumFile: '下载 SHA256SUMS.txt',
    verificationHint: '在下载目录运行以下 PowerShell 命令，核对文件 SHA-256（不同渠道文件哈希完全一致）。',
    copy: '复制',
    copied: '已复制',
    copyFailed: '请手动选择并复制校验值。',
    mobileBridgeEyebrow: 'Windows 电脑专用',
    mobileBridgeTitle: '把下载链接发到电脑',
    mobileBridgeDesc: '复制链接，发给微信文件传输助手。在 Windows 电脑上打开链接，选择安装版或便携版。',
    mobileBridgeCopyBtn: '复制下载页链接',
    mobileBridgeCopiedBtn: '已复制，去发给电脑吧',
    mobileBridgeCopyFallback: `请手动复制地址在电脑打开：${MELOS_DOWNLOAD_PAGE_URL}`,
    mobileBridgeMirrorBtn: '手机先存夸克网盘',
    mobileBridgeHint: '也可以点右上角收藏本页，回到 Windows 10 / 11 电脑再下载。',
    reassureTitle: '首次打开 Melos',
    reassureBody: `确认下载来源后，双击运行 ${RELEASE.installerFilename}。打开支持的音乐软件，播放一首歌。任务栏胶囊没显示歌名时，在「设置 → 媒体与通知」点「重新检测」。`,
    reassureSizeNote: '下载慢时可复制直链到迅雷。本版安装包未签名，如遇安全警告请先核对来源和文件校验值。',
    reassureFeedbackPrefix: '遇到问题或想提建议？',
    reassureFeedbackAction: '前往 GitHub Issues 反馈',
    supportTitle: '喜欢用 Melos 听歌？',
    supportDesc: '你可以请开发者喝杯咖啡，支持 Melos 继续更新。',
    supportCta: '支持 Melos',
    faq: '常见问题',
    faqs: [
      {
        q: '为什么任务栏没有显示正在播放的歌曲？',
        a: '在音乐软件里播放一首歌，打开「设置 → 媒体与通知」，点「重新检测」。如果还没显示歌名，右键单击托盘里的 Melos 图标，打开「切换媒体源」，按播放器旁的提示操作。请用普通权限运行播放器。',
      },
      {
        q: '换了屏幕或调整缩放后，胶囊能看到却点不动怎么办？',
        a: '在「设置 → 关于与更新」点「检查遮挡」。如果提示有浮窗挡住胶囊，先收起对应浮窗。开启自动避让后，只要任务栏还有空间，胶囊会避开挡住点击的汽水音乐小窗。仍有问题时，请反馈 Windows 版本、每块屏幕的缩放比例和任务栏截图。',
      },
      {
        q: '任务栏图标靠左、Windows 10 或左右竖向任务栏也能用吗？',
        a: '可以。使用「智能自动」时，Windows 11 居中任务栏会优先用左侧空位。图标靠左、任务栏竖放或使用 Windows 10 时，胶囊会靠近系统托盘。你也可以解锁后自己拖动。窄屏开启 125% 缩放时，如果搜索框和固定图标已占满任务栏，媒体条会收起。可将 Windows 任务栏的搜索框改为搜索图标，或在 Melos 设置中切换到灵动岛。',
      },
      {
        q: '占内存和 CPU 吗？打游戏会掉帧吗？',
        a: 'Melos 独立运行。实测空闲时内存占用约 8.5 MB，处理器占用接近 0%。打开专注模式时才会加载所需组件，最小化或熄屏后会自动暂停。',
      },
      {
        q: 'Windows 提示「已保护你的电脑 / 未知发布者」怎么办？',
        a: '此版本未签名，新文件可能收到信誉提醒。请先核对发布来源、版本和下方 SHA-256。校验只说明文件与发布包一致。若文件不一致、来源不明或安全软件报告威胁，请停止运行并反馈提示内容，保持系统防护开启。',
      },
      {
        q: '运行 Melos 或副屏「专注模式」需要哪些系统组件？',
        a: '安装版和便携版都带有运行所需的框架。部分 Windows 10 电脑可能缺少专注模式所需的微软组件。如果看到缺少组件的提示，请从微软官网下载安装，再重新打开专注模式。',
        url: WEBVIEW_URL,
        urlLabel: '下载微软组件',
      },
      {
        q: '支持哪些音乐播放器？',
        a: '支持 QQ 音乐、网易云音乐、汽水音乐、酷我音乐、酷狗音乐、波点音乐、Spotify、Apple Music、经典版 iTunes（试用）、YouTube Music 等。不同播放器支持的控制和歌词功能有所不同。要手动选择普通网页、PotPlayer 或 VLC，请先在「设置 → 媒体与通知」中开启「允许浏览器网页与其他播放器」，再右键单击 Melos 托盘图标，打开「切换媒体源」。普通网页不会自动接管播放。',
      },
      {
        q: '遇到 Bug 或想提新功能建议去哪里反馈？',
        a: '欢迎前往 Melos GitHub Issues 提交反馈（附带 Windows 版本、Melos 版本和正在使用的播放器名称即可快速定位）。',
        url: MELOS_ISSUES_URL,
        urlLabel: '前往 GitHub Issues 反馈',
      },
      {
        q: '如何卸载 Melos？',
        a: '安装版可从 Windows「已安装的应用」卸载。便携版退出后删除整个程序目录即可。设置与缓存保存在 %LOCALAPPDATA%\\AFMediaBar。',
      },
    ],
  },
  en: {
    heading: 'Download Melos',
    specLine: 'Windows 10 1809+ / 11 · x64',
    source: 'Both editions are free, open source and ad-free. The installer is best for a first install.',
    installer: 'Installer',
    installerTag: 'Recommended · No admin needed',
    installerDetail: `Download and run ${RELEASE.installerFilename} — guided per-user setup (no admin needed) with in-app upgrades via Settings → About & updates.`,
    installerAction: 'Download Installer (GitHub)',
    installerMirrorAction: 'China Mirror (Quark Drive)',
    installerGithubAction: 'GitHub Direct',
    portable: 'Portable',
    portableTag: 'ZIP · Extract & run',
    portableDetail: `Extract ${RELEASE.portableFilename} and run AFMediaBar.exe. Keep the Assets folder beside it.`,
    portableAction: 'Download ZIP (GitHub)',
    portableMirrorAction: 'China Mirror (Quark Drive)',
    portableGithubAction: 'GitHub Direct',
    preview: 'Development preview. The release build includes the installer, portable package, and source downloads.',
    sourcePackage: 'Corresponding source',
    sourceAction: 'Download corresponding source',
    verification: 'Release notes, SHA-256 & signing',
    signingPolicyTitle: 'Code signing policy',
    signingPolicyRoles: 'Yourkaikai writes, reviews and approves releases.',
    signingPolicyPrivacy: 'Melos checks for updates and looks up lyrics online by default. Lyrics and artwork providers receive song details when queried. You can disable automatic update checks and online lyrics in Settings. Cover lookup runs independently.',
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
    reassureTitle: 'First steps with Melos',
    reassureBody: `Check the download source, then run ${RELEASE.installerFilename}. Play a song in a supported music app. If the title is missing from the taskbar, go to Settings → Media & alerts and click Re-scan.`,
    reassureSizeNote: 'Slow connection? Copy the direct link. This installer is unsigned. Check the source and hash if you see a warning.',
    reassureFeedbackPrefix: 'Found a bug or have a suggestion?',
    reassureFeedbackAction: 'Open a GitHub Issue',
    supportTitle: 'Enjoying Melos?',
    supportDesc: 'Buy the developer a coffee to support future updates.',
    supportCta: 'Support Melos',
    faq: 'Frequently asked questions',
    faqs: [
      {
        q: 'Why is the current track missing?',
        a: 'Play a track and select Re-scan in Settings → Media & alerts. If the title is still missing, right-click the Melos tray icon, choose Switch media source and follow the guidance next to your player. Run the player without administrator privileges.',
      },
      {
        q: 'Why can I see the capsule but not click it after changing displays or scaling?',
        a: 'Go to Settings → About & updates → Check for overlap. Hide any floating window it finds. With automatic avoidance on, the capsule can move around the Soda Music widget when space permits. If clicks still fail, include your Windows version, scaling for each display and a taskbar screenshot in your report.',
      },
      {
        q: 'Does Melos work with left-aligned, Windows 10, or vertical side taskbars?',
        a: 'Yes. V1.1 introduces Smart Auto placement: centered Win11 docks on the far left; left-aligned Win11, Windows 10, and Left/Right vertical sidebars dock steadily beside the tray and follow alignment changes live. You can also drag-place freely, and 48px vertical bars use a cover-only pill. On a narrow screen at 125% scaling, the search box and pinned icons can fill the taskbar. Switch the Windows search box to an icon to free up space, or choose Dynamic Island in Melos settings.',
      },
      {
        q: 'How much RAM and CPU does Melos use?',
        a: 'Melos runs as a standalone WPF process with zero Explorer injection. Measured steady idle sits around ~8.5 MB Task Manager Private Working Set and ~0% CPU, with zero WebView2 processes unless you open Focus mode (which auto-suspends when minimized or on display-off and reclaims memory on close).',
      },
      {
        q: 'What if Windows shows an unknown publisher warning?',
        a: 'This release is unsigned and may trigger a reputation warning. Check the source, release version and SHA-256 below. A match only confirms that the file is identical to the release. If the source is unclear, the hash differs or security software flags a threat, stop and report the warning. Keep system protection enabled.',
      },
      {
        q: 'What do I need to run Melos and Focus mode?',
        a: 'Both packages bundle the .NET 10 runtime. Focus mode uses Microsoft Edge WebView2 Runtime (preinstalled on Windows 11). Clean Windows 10 installations, including Enterprise and LTSC, can also lack this component. If Focus mode reports it missing, install the Evergreen Runtime from Microsoft and reopen Focus mode.',
        url: WEBVIEW_URL,
        urlLabel: 'Download WebView2 Runtime',
      },
      {
        q: 'Which music players work with Melos?',
        a: 'Players include QQ Music, NetEase Cloud Music, Soda Music, Kuwo, Kugou, Bodian, Spotify, Apple Music, classic iTunes for Windows (preview) and YouTube Music. Controls and lyrics vary by player. For regular tabs, PotPlayer or VLC, enable Allow web browsers & other players in Settings → Media & alerts. Right-click the Melos tray icon and choose Switch media source. Regular tabs never take over automatically.',
      },
      {
        q: 'Where can I report bugs or request features?',
        a: 'Open an issue on Melos GitHub Issues with your Windows version, Melos version, and music player.',
        url: MELOS_ISSUES_URL,
        urlLabel: 'Open GitHub Issues',
      },
      {
        q: 'How do I uninstall Melos?',
        a: 'Remove the installer build via Windows Installed Apps, or exit and delete the folder for portable builds. Settings and cache live in %LOCALAPPDATA%\\AFMediaBar.',
      },
    ],
  },
};

const PACKAGE_SIZE = new Intl.NumberFormat('en', { maximumFractionDigits: 1 });

function DownloadArrow({ external = false }: { external?: boolean }) {
  return external ? <ArrowUpRight size={14} aria-hidden="true" /> : <ArrowDown size={14} aria-hidden="true" />;
}

function useDownloadMode() {
  const [mode, setMode] = useState<'direct' | 'bridge' | 'embedded' | 'quick'>('direct');

  useEffect(() => {
    const ua = navigator.userAgent || '';
    // A narrow window on a Windows desktop can still install Melos.
    if (/Android|iPhone|iPad|iPod|Mobile/i.test(ua) || !/Windows NT/i.test(ua)) {
      setMode('bridge');
      return;
    }
    if (/MicroMessenger|WeChat|QQ\/|QQClient|XiaoHongShu|XHS|Douyin|aweme|BytedanceWebview/i.test(ua)) {
      setMode('embedded');
      return;
    }
    const info = navigator as Navigator & { deviceMemory?: number; connection?: { saveData?: boolean } };
    if (window.isSecureContext && window.crypto?.subtle && 'ReadableStream' in window &&
        'throwIfAborted' in AbortSignal.prototype && !info.connection?.saveData && (info.deviceMemory ?? 0) > 2)
      setMode('quick');
  }, []);

  return mode;
}

async function writeToClipboard(text: string): Promise<boolean> {
  // Keep the synchronous fallback inside the click gesture on embedded
  // browsers. Awaiting a rejected permission request loses that activation.
  const input = document.createElement('textarea');
  const previous = document.activeElement;
  try {
    input.value = text;
    input.readOnly = true;
    input.style.cssText = 'position:fixed;inset:0 auto auto 0;opacity:0;font-size:16px';
    document.body.appendChild(input);
    input.focus({ preventScroll: true });
    input.select();
    input.setSelectionRange(0, input.value.length);
    if (document.execCommand('copy')) return true;
  } catch { /* Try the native clipboard below. */ }
  finally {
    input.remove();
    if (previous instanceof HTMLElement) previous.focus({ preventScroll: true });
  }
  try {
    await navigator.clipboard.writeText(text);
    return true;
  } catch { return false; }
}

interface DownloadSectionProps {
  locale: Locale;
  onOpenSponsor: () => void;
}

function StartupHelp({ zh }: { zh: boolean }) {
  const [copied, setCopied] = useState<boolean>();
  return (
    <details className="hairline-details dl-startup">
      <summary>
        <span className="dl-verify__title">
          <LifeBuoy size={14} aria-hidden="true" />
          {zh ? '安装后双击没反应？' : 'Nothing happens when you open Melos?'}
        </span>
      </summary>
      <div className="hairline-details__body">
        <p>{zh
          ? '等几秒，再双击一次 Melos 快捷方式或 AFMediaBar.exe。如果它已在后台运行，这次会打开设置。播放一首歌，在「媒体与通知」里点「重新检测」。'
          : 'Wait a few seconds, then double-click the Melos shortcut or AFMediaBar.exe again. If Melos is running in the background, this opens Settings. Play a song and select Re-scan in Media & alerts.'}</p>
        <p>{zh
          ? '也可以从任务栏右侧的隐藏图标打开设置。找不到 Melos 时，请确认便携版已完整解压，或联网重新运行官方安装包，补齐缺少的组件。如果 Windows 阻止运行，请保留防护，记下提示内容。'
          : 'You can also open Settings from the hidden icons in the system tray. If Melos is missing, extract the entire ZIP or rerun the official installer while online to add missing components. If Windows blocks it, keep protection on and note the warning.'}</p>
        <p>{zh
          ? '如果 Melos 一启动就退出，在 Windows 设置里搜索「检查更新」，安装可用的系统更新，重启电脑后再试。退出过早时可能来不及写日志。'
          : 'If Melos exits right away, search Windows Settings for “Check for updates”, install available system updates, restart your PC and try again. Melos may exit before it can write a log.'}</p>
        <p>{zh
          ? '仍打不开时，按 Win + R，粘贴下方路径并回车。'
          : 'Still stuck? Press Win + R, paste this folder path and press Enter.'}</p>
        <div className="dl-startup__path">
          <code className="dl-select">{LOG_DIRECTORY}</code>
          <button type="button" className="dl-copy" onClick={async () => setCopied(await writeToClipboard(LOG_DIRECTORY))}>
            {copied ? <Check size={14} aria-hidden="true" /> : <Copy size={14} aria-hidden="true" />}
            <span role="status">{copied === false ? (zh ? '请手动复制路径' : 'Copy the path manually') :
              copied ? (zh ? '已复制' : 'Copied') : (zh ? '复制路径' : 'Copy path')}</span>
          </button>
        </div>
        <p>{zh
          ? '如果有 app.log 或 crash.log，只摘录出错时间附近的报错，先隐去用户名、路径和账号信息。找不到文件夹也可以反馈，附上系统版本、Melos 版本和启动时间即可。'
          : 'If app.log or crash.log exists, share only the error around the time of launch. Remove names, paths and account details first. If the folder is missing, report that with your Windows and Melos versions and launch time.'}</p>
      </div>
    </details>
  );
}

export function DownloadSection({ locale, onOpenSponsor }: DownloadSectionProps) {
  const zh = locale === 'zh';
  const copy = DOWNLOAD_COPY[locale];
  const mode = useDownloadMode();
  const embedded = mode === 'embedded';
  const bridgeLabel = embedded ? (zh ? '内置浏览器' : 'In-app browser') : copy.mobileBridgeEyebrow;
  const copyOnly = embedded || mode === 'bridge';
  const controller = usePackageDownload();
  const [copyResult, setCopyResult] = useState<{ hash: string; success: boolean }>();
  const [copiedLink, setCopiedLink] = useState<{ href: string; ok: boolean }>();
  const [bridgeCopyState, setBridgeCopyState] = useState<'idle' | 'copied' | 'failed'>('idle');
  const [groupCopyState, setGroupCopyState] = useState<'idle' | 'copied' | 'failed'>('idle');
  const { downloads } = RELEASE;
  const changelog = zh ? RELEASE.changelog : RELEASE.englishChangelog;
  const quarkMirrorUrl = RELEASE.version === MELOS_MIRRORS.quarkVersion ? MELOS_MIRRORS.quarkShareUrl.trim() : '';
  const showChinaMirror = Boolean(zh && quarkMirrorUrl);
  const directLink = (file: Download) => zh && file.domestic ? file.domestic : file.href;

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
    setGroupCopyState(ok ? 'copied' : 'failed');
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

          {copyOnly && (
            <aside className="dl-mobile-bridge" aria-label={bridgeLabel}>
              <div className="dl-mobile-bridge__copy">
                <p className="dl-mobile-bridge__eyebrow">{bridgeLabel}</p>
                <h3>{embedded ? (zh ? '请在浏览器中打开' : 'Open in a browser') : copy.mobileBridgeTitle}</h3>
                <p>{embedded ? (zh ? '复制下载页链接，在浏览器中粘贴并打开，再选择安装包。' : 'Copy the page link and open it in your browser to download Melos.') : copy.mobileBridgeDesc}</p>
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
                      ? embedded ? copy.copied : copy.mobileBridgeCopiedBtn
                      : embedded ? (zh ? '复制下载页链接' : 'Copy page link') : copy.mobileBridgeCopyBtn}
                  </span>
                </button>

                {showChinaMirror && (
                  <a
                    className="btn-hairline"
                    href={quarkMirrorUrl}
                    target="_blank"
                    rel="noreferrer"
                  >
                    <span>{embedded ? (zh ? '夸克网盘下载' : 'Download from Quark Drive') : copy.mobileBridgeMirrorBtn}</span>
                    <DownloadArrow external />
                  </a>
                )}

                {groupCopyState === 'failed' && <span className="dl-select" role="status">
                  {zh ? '请手动复制群号 ' : 'Copy manually '}{MELOS_COMMUNITY.qqGroupNumber}
                </span>}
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
                  ? embedded ? MELOS_DOWNLOAD_PAGE_URL : copy.mobileBridgeCopyFallback
                  : embedded ? '' : copy.mobileBridgeHint}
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
                <div className="package-art" aria-hidden="true">
                  {file.primary ? (
                    <img className="package-app" src="./assets/touch-icon.png" alt="" loading="lazy" width="68" height="68" />
                  ) : (
                    <span className="package-folder">
                      <span className="package-paper" />
                      <span className="package-cover"><span className="brand-symbol" /></span>
                    </span>
                  )}
                </div>
                <header className="dl-col__top">
                  <h3>{file.name}</h3>
                  <span className="dl-col__tag">{file.tag}</span>
                </header>

                <p className="dl-col__detail">{file.detail}</p>

                <div className="dl-col__foot">
                  {file.download && !copyOnly && (
                    <PackageActions controller={controller} zh={zh} quick={mode === 'quick'}
                      mirror={showChinaMirror ? quarkMirrorUrl : ''} file={{ ...file, download: file.download }} />
                  )}

                  <div className="dl-col__file">
                    <span><code>{file.filename}</code>
                      {file.download ? ` · ${PACKAGE_SIZE.format(file.download.size / 1000000)} MB` : ' · win-x64'}
                    </span>
                    {file.download && (
                      <button type="button" className={copyOnly ? 'btn-porcelain dl-btn' : 'dl-copy'} aria-label={file.name + (zh ? ' · 复制下载直链' : ' · Copy download link')}
                        onClick={async () => {
                          const href = directLink(file.download!);
                          setCopiedLink({ href, ok: await writeToClipboard(href) });
                        }}>
                        <Copy size={13} aria-hidden="true" />
                        <span role="status">{copiedLink?.href === directLink(file.download) && copiedLink?.ok
                          ? copy.copied : zh ? '复制直链' : 'Copy link'}</span>
                      </button>
                    )}
                    {file.download && copiedLink?.href === directLink(file.download) && !copiedLink.ok && (
                      <code role="status" className="dl-select">{copiedLink.href}</code>
                    )}
                  </div>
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
            <StartupHelp zh={zh} />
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
              <div className="dl-reassure" style={{ marginTop: '14px' }}>
                <p className="dl-reassure__title">{copy.signingPolicyTitle}</p>
                <p className="dl-reassure__body">
                  {zh ? '本版安装包未签名。SHA-256 仅用于检查文件是否与发布包一致。签名服务与证书计划见 ' :
                    'This installer is unsigned. SHA-256 only checks that the file matches the release. For signing and certificate programs, see '}
                  <a className="text-link" href="https://signpath.io/" target="_blank" rel="noreferrer">
                    SignPath.io
                  </a>
                  {zh ? ' 和 ' : ' and '}
                  <a className="text-link" href="https://signpath.org/" target="_blank" rel="noreferrer">
                    SignPath Foundation
                  </a>
                  {zh ? '。' : '. '}{copy.signingPolicyRoles}
                </p>
                <p className="dl-reassure__body">{copy.signingPolicyPrivacy}</p>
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
          <div className="faq-intro">
            <h2 id="faq-heading" className="open-title faq-title">
              {copy.faq}
            </h2>
            <a className="text-link" href={MELOS_ISSUES_URL} target="_blank" rel="noreferrer">
              {zh ? '去 GitHub 反馈问题' : 'Report an issue on GitHub'}
              <ArrowUpRight size={16} aria-hidden="true" />
            </a>
          </div>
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
