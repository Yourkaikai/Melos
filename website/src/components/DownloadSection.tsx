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
    specLine: 'Windows 10 1809+ / 11 · x64 · GPL-3.0-or-later · 开源免费无广告',
    source: 'Melos 由 Yourkaikai 维护，内置自包含 .NET 10 运行时，安装后即可运行。',
    installer: '安装版',
    installerTag: '推荐 · 免管理员权限',
    installerDetail: '从 GitHub 下载 Melos-Setup-V1.4.3.exe 后双击安装（默认装到当前用户目录，支持后续在「设置 → 关于与更新」一键自动升级）。',
    installerAction: '下载安装版（GitHub 直链）',
    installerMirrorAction: '国内高速下载（夸克网盘）',
    installerGithubAction: 'GitHub 官方直链',
    portable: '便携版',
    portableTag: 'ZIP · 解压即用',
    portableDetail: '下载 Melos-V1.4.3-win-x64.zip 解压后运行 AFMediaBar.exe，并保留同目录下的 Assets 文件夹。',
    portableAction: '下载便携版（GitHub 直链）',
    portableMirrorAction: '国内高速下载（夸克网盘）',
    portableGithubAction: 'GitHub 直链',
    preview: '开发预览。发布构建提供安装包、便携包和源码下载。',
    sourcePackage: '对应源码',
    sourceAction: '下载对应源码',
    verification: '发行说明、SHA-256 校验与代码签名声明',
    signingPolicyTitle: 'Code signing policy（代码签名与隐私声明）',
    signingPolicyRoles: 'Authors / Reviewers / Approvers: Yourkaikai (https://github.com/Yourkaikai)',
    signingPolicyPrivacy: 'This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.',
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
    reassureTitle: '3 步快速上手 · 开源免费无广告 · SmartScreen 提示说明',
    reassureBody: '① 双击运行 Melos-Setup-V1.4.3.exe（若 Edge 提示「很少有人下载」，点该行右侧「...」→「保留」→「显示详细信息」→「仍然保留」；若弹 Windows 蓝色提醒，点「更多信息 → 仍要运行」即可）；② 打开受支持的音乐软件播一首歌，胶囊立刻出现（点击胶囊展开完整卡片，悬停滚轮玻璃水调当前应用音量）；③ 若没出歌名，直接点任务栏待机黑胶图标查看该软件的一步连接指引。',
    reassureSizeNote: '安装版与便携版均内置自包含 .NET 10 运行时，无需另装运行库（主程序沿用上游名称 AFMediaBar.exe，具体大小与 SHA-256 见上方与下方核验区）。',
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
        a: '① 请先在音乐软件中播放一首歌（未播歌时任务栏只保留一枚小音符）；② 直接点击任务栏小音符或右键托盘选择「找不到歌名？」，Melos 会自动识别正在运行的播放器并只展示对应的开启步骤；③ 常见开关：网易云 3.x 在「设置 → 系统」勾选「开启SMTC」（若旧版 3.0.x 无此项请先更新至最新 3.x，或使用 BetterNCM InfLink-rs）；QQ 音乐在「设置 → 常规设置 / 热键」开 SMTC；Spotify 在「设置 → 显示」开「使用媒体键时显示桌面叠加层」；旧版 Edge 如果已经出现在「切换媒体源」里但没有自动接管，可手动选中它。浏览器可能只上报曲名，没有播放进度；洛雪便携版可在设置开开放 API（23330 端口）。请勿以管理员身份运行音乐软件，改完后切一首歌再点「我开好了，重新连接」。',
      },
      {
        q: '任务栏图标靠左、Windows 10 或左右竖向任务栏也能用吗？',
        a: '可以。V1.1 新增「智能自动」停靠位置：居中 Win11 默认停靠左侧空白区；左对齐 Win11、Windows 10 及左右竖向任务栏自动停靠托盘侧，开关应用不挤位，切换系统对齐方式实时跟随；支持解锁后自由拖动，并针对 48px 窄竖栏提供纯封面极简模式。窄屏开启 125% 缩放时，如果搜索框和固定图标已占满任务栏，媒体条会收起。可将 Windows 任务栏的搜索框改为搜索图标，或在 Melos 设置中切换到灵动岛。',
      },
      {
        q: '占内存和 CPU 吗？打游戏会掉帧吗？',
        a: 'Melos 是独立 WPF 进程、零 Explorer 注入。实测空闲稳态下任务管理器专用工作集约 8.5 MB、CPU 占用约 0%；平时不启动任何 WebView2 进程，仅在你主动打开副屏「专注模式」时按需创建，最小化或息屏自动挂起，关闭窗口立即深度回收内存；全屏游戏或息屏时也会自动暂停渲染与采样。',
      },
      {
        q: 'Windows 提示「已保护你的电脑 / 未知发布者」怎么办？',
        a: 'Melos 为个人开源项目（GPL-3.0-or-later），暂未购买商业签名证书，因此新版本刚发布时可能触发 Edge 或 Windows SmartScreen 提醒：① 若 Edge 下载栏提示「很少有人下载」，将鼠标移到该文件行，点右侧「...」→「保留」→「显示详细信息」→「仍然保留」；② 双击安装若弹 Windows 蓝色提醒，点「更多信息 → 仍要运行」即可。也可使用同版本的 SHA256SUMS.txt 核对哈希值，若校验不一致请删除并重新下载。',
      },
      {
        q: '运行 Melos 或副屏「专注模式」需要哪些系统组件？',
        a: '安装版与便携版均自带 .NET 10 运行时，无需额外安装框架。副屏专注模式使用 Microsoft Edge WebView2 Runtime（Windows 11 默认自带）；全新安装的 Windows 10（包括 Enterprise 和 LTSC）也可能缺少它。若专注模式提示缺失，请从微软官网安装 Evergreen Runtime，然后关闭并重新打开专注模式。',
        url: WEBVIEW_URL,
        urlLabel: '下载 WebView2 Runtime',
      },
      {
        q: '支持哪些音乐播放器？',
        a: '支持 QQ 音乐、网易云音乐（SMTC 首选，窗口标题自动降级为仅识别歌名模式）、Spotify、Apple Music、酷狗音乐（20.1+ 切歌与 5 模式，进度仅供查看）、汽水音乐、YouTube Music、Chrome / Edge / Firefox 等网页播歌（支持桌面暂停时一键跟随）、洛雪音乐（SMTC / OpenAPI 23330）、AIMP（官方 5.40 SDK 免插件直连）、AnyListen、foobar2000（免插件内置 SMTC + DUI 只读进度；安装 foo_beefweb 解锁拖动进度与循环/随机控制，无通用红心收藏）、MusicBee（mb_MediaControl）、椒盐音乐与 PotPlayer / VLC。',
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
    specLine: 'Windows 10 1809+ / 11 · x64 · GPL-3.0-or-later · Free & Open Source',
    source: 'Melos is maintained by Yourkaikai. Both packages bundle the self-contained .NET 10 runtime.',
    installer: 'Installer',
    installerTag: 'Recommended · No admin needed',
    installerDetail: 'Download and run Melos-Setup-V1.4.3.exe — guided per-user setup (no admin needed) with in-app upgrades via Settings → About & updates.',
    installerAction: 'Download Installer (GitHub)',
    installerMirrorAction: 'China Mirror (Quark Drive)',
    installerGithubAction: 'GitHub Direct',
    portable: 'Portable',
    portableTag: 'ZIP · Extract & run',
    portableDetail: 'Extract Melos-V1.4.3-win-x64.zip and run AFMediaBar.exe. Keep the Assets folder beside it.',
    portableAction: 'Download ZIP (GitHub)',
    portableMirrorAction: 'China Mirror (Quark Drive)',
    portableGithubAction: 'GitHub Direct',
    preview: 'Development preview. The release build includes the installer, portable package, and source downloads.',
    sourcePackage: 'Corresponding source',
    sourceAction: 'Download corresponding source',
    verification: 'Release notes, SHA-256 & Code signing policy',
    signingPolicyTitle: 'Code signing policy',
    signingPolicyRoles: 'Authors / Reviewers / Approvers: Yourkaikai (https://github.com/Yourkaikai)',
    signingPolicyPrivacy: 'This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.',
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
    reassureTitle: '3-step quick start · Free & open source · Windows SmartScreen note',
    reassureBody: '1) Run Melos-Setup-V1.4.3.exe (if Edge warns "isn\'t commonly downloaded", hover the item -> "..." -> "Keep" -> "Show more" -> "Keep anyway"; if Windows SmartScreen appears, click "More info -> Run anyway"); 2) Play a song in a supported music app — click the capsule to expand the player or scroll to adjust app volume with water ripples; 3) If a track is missing, click the idle vinyl icon to open the built-in per-player connection guide.',
    reassureSizeNote: 'Both packages bundle the self-contained .NET 10 runtime (exact sizes & SHA-256 checksums are listed above and below; executable name remains AFMediaBar.exe).',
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
        a: 'Start playing a track first (while idle, Melos shows a subtle note icon). Click that note icon — or right-click the tray icon and choose "Can\'t find track?" — to open the built-in guide tailored to your running player. Ensure system media controls are enabled (Spotify Display overlay, NetEase 3.x Settings → System → Enable SMTC, QQ Music SMTC, or LX Music OpenAPI port 23330), avoid running players as Administrator, then skip to a new track and click Reconnect. If an older Edge appears under Switch media source, select it there. Some versions report the title without playback progress.',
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
        a: 'Melos is an open-source project (GPL-3.0-or-later) without a paid EV signing certificate yet, so newly released installers may trigger Edge or Windows SmartScreen prompts: in Edge Downloads, hover the file -> click "..." -> "Keep" -> "Show more" -> "Keep anyway"; in Windows SmartScreen, click "More info -> Run anyway" after verifying the SHA-256 hash against SHA256SUMS.txt.',
      },
      {
        q: 'What do I need to run Melos and Focus mode?',
        a: 'Both packages bundle the .NET 10 runtime. Focus mode uses Microsoft Edge WebView2 Runtime (preinstalled on Windows 11). Clean Windows 10 installations, including Enterprise and LTSC, can also lack this component. If Focus mode reports it missing, install the Evergreen Runtime from Microsoft and reopen Focus mode.',
        url: WEBVIEW_URL,
        urlLabel: 'Download WebView2 Runtime',
      },
      {
        q: 'Which music players work with Melos?',
        a: 'QQ Music, NetEase Cloud Music (SMTC preferred; safe title-only caption fallback), Spotify, Apple Music, Kugou Music (20.1+ skip & 5 modes, view-only progress), Soda Music, YouTube Music, Chrome/Edge/Firefox web players (with one-click follow when desktop players pause), LX Music (SMTC / OpenAPI 23330), AIMP (plugin-free 5.40 Remote SDK), AnyListen, foobar2000 (plugin-free built-in SMTC + DUI view-only progress; install foo_beefweb for seek, repeat/shuffle, and tray-minimized support; no universal Favorites), MusicBee (mb_MediaControl), Salt Player, and PotPlayer/VLC.',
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
  const quarkMirrorUrl = RELEASE.version === 'V1.4.2' ? MELOS_MIRRORS.quarkShareUrl.trim() : '';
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
            <div className="dl-reassure" style={{ marginTop: '14px' }}>
              <p className="dl-reassure__title">{copy.signingPolicyTitle}</p>
              <p className="dl-reassure__body">
                Free code signing provided by{' '}
                <a className="text-link" href="https://signpath.io/" target="_blank" rel="noreferrer">
                  SignPath.io
                </a>
                , certificate by{' '}
                <a className="text-link" href="https://signpath.org/" target="_blank" rel="noreferrer">
                  SignPath Foundation
                </a>
                . {copy.signingPolicyRoles}. {copy.signingPolicyPrivacy}
              </p>
            </div>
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
