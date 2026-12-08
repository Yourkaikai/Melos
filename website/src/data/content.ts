export type Locale = 'zh' | 'en';
export type TrackId = 'ordinary-girl' | 'amber' | 'teal' | 'alabaster';
export type ShaderMode = 'default' | 'caustics' | 'aurora';
export type FocusStageId = 'sea' | 'aurora' | 'caustics' | 'reeded' | 'amber';
type Localized = Record<Locale, string>;

export interface DemoTrack {
  id: TrackId;
  title: Localized;
  artist: string;
  mood: Localized;
  duration: number;
  cover: string;
  /** Primary album field hue */
  palette: string;
  /** Deeper velvet shadow base */
  paletteDeep: string;
  /** Three harmonious orbital / shader colors [primary, deep, crest] */
  shaderColors: [string, string, string];
  /** Primary text ink (WCAG >= 7.5:1 dark / >= 8.0:1 light) */
  ink: string;
  /** Secondary muted ink */
  inkMuted: string;
  /** Luminous jewel crest / optical progress slit highlight */
  highlight: string;
  /** Soft ambient glow halo color */
  glow: string;
  /** True when bright daylight cover flips surface polarity to gallery alabaster */
  isLight?: boolean;
  lyrics: Localized[];
  source?: { url: string; album: Localized };
}

export const DEMO_TRACKS: DemoTrack[] = [
  {
    id: 'ordinary-girl',
    title: { zh: '普通女孩', en: '普通女孩' },
    artist: '沙一汀EL',
    mood: { zh: '深蓝油画', en: 'Cobalt Oil' },
    duration: 144,
    cover: './assets/sensitive-kid-cover.webp',
    palette: '#143870',
    paletteDeep: '#091833',
    shaderColors: ['#2a6ad0', '#0a1c3c', '#9cd3ff'],
    ink: '#f3f8ff',
    inkMuted: '#b7d0f5',
    highlight: '#9cd3ff',
    glow: '#2b6fd6',
    lyrics: [],
    source: {
      url: 'https://y.qq.com/n/ryqq/songDetail/0029ygEq44K0sy',
      album: { zh: '敏感小孩', en: 'Sensitive Kid' },
    },
  },
  {
    id: 'amber',
    title: { zh: '长虹琥珀', en: 'Reeded Amber' },
    artist: 'Atelier Solis',
    mood: { zh: '暖金玻璃', en: 'Amber Glass' },
    duration: 23.8,
    cover: './assets/amber.webp',
    palette: '#593317',
    paletteDeep: '#241308',
    shaderColors: ['#c87c34', '#261409', '#ffdca8'],
    ink: '#fff7ec',
    inkMuted: '#e2c5a2',
    highlight: '#ffd79b',
    glow: '#c77a32',
    lyrics: [
      { zh: '晚风漫过长虹玻璃', en: 'Evening breeze crosses the fluted glass' },
      { zh: '暖光落在胡桃木桌沿', en: 'Warm light settles along the walnut edge' },
      { zh: '低频像潮水轻轻回荡', en: 'Sub-bass echoes softly like a calm tide' },
      { zh: '整间暗房随旋律呼吸', en: 'The darkroom breathes with every bar' },
    ],
  },
  {
    id: 'teal',
    title: { zh: '深港雾色', en: 'Deep Harbor' },
    artist: 'Nordic Drift',
    mood: { zh: '深港雾青', en: 'Harbor Teal' },
    duration: 27.43,
    cover: './assets/teal.webp',
    palette: '#143c41',
    paletteDeep: '#081b1e',
    shaderColors: ['#27848c', '#081e22', '#8ee5dd'],
    ink: '#ebfdfb',
    inkMuted: '#a6d6d2',
    highlight: '#8ae3db',
    glow: '#298790',
    lyrics: [],
  },
  {
    id: 'alabaster',
    title: { zh: '清晨白石', en: 'Morning Alabaster' },
    artist: 'Atelier Solis',
    mood: { zh: '日光白石', en: 'Alabaster' },
    duration: 20.43,
    cover: './assets/alabaster.webp',
    palette: '#e7e2d9',
    paletteDeep: '#d7cfc1',
    shaderColors: ['#c88b61', '#dcd4c6', '#f7efe3'],
    ink: '#161413',
    inkMuted: '#564d44',
    highlight: '#a25f32',
    glow: '#d4a373',
    isLight: true,
    lyrics: [
      { zh: '枝叶把光筛得很轻', en: 'Leaves sift the morning light' },
      { zh: '晨光停在白石上', en: 'Daybreak rests on pale stone' },
      { zh: '风从敞开的门经过', en: 'A breeze finds the open door' },
      { zh: '屋里多了一点暖意', en: 'The room grows a little warmer' },
    ],
  },
];

export interface FocusStagePreset {
  id: FocusStageId;
  label: Localized;
  subtitle: Localized;
  shortLabel: Localized;
  shader?: 'aurora' | 'caustics' | 'glass';
  colors: [string, string, string];
  isLight?: boolean;
  poster?: string;
}

export const FOCUS_STAGES: FocusStagePreset[] = [
  {
    id: 'sea',
    label: { zh: '海光', en: 'Sunlit Sea' },
    shortLabel: { zh: '海光', en: 'Sea' },
    subtitle: { zh: '浅海水面摄影', en: 'Shallow-water photograph' },
    colors: ['#3288a8', '#0c354c', '#c3f0ff'],
    poster: './assets/focus-water.webp',
  },
  {
    id: 'aurora',
    label: { zh: '北境极光', en: 'Borealis' },
    shortLabel: { zh: '极光', en: 'Aurora' },
    subtitle: { zh: '流动的光带', en: 'Ribbons of light' },
    shader: 'aurora',
    colors: ['#32d4a4', '#081226', '#5674e8'],
  },
  {
    id: 'caustics',
    label: { zh: '泻湖水纹', en: 'Lagoon' },
    shortLabel: { zh: '水纹', en: 'Lagoon' },
    subtitle: { zh: '水下折光', en: 'Light through water' },
    shader: 'caustics',
    colors: ['#2e9cc4', '#081e30', '#a9eeff'],
  },
  {
    id: 'reeded',
    label: { zh: '长虹玻璃', en: 'Reeded Glass' },
    shortLabel: { zh: '玻璃', en: 'Glass' },
    subtitle: { zh: '竖纹折光', en: 'Fluted optical refraction' },
    shader: 'glass',
    colors: ['#c67936', '#16284d', '#f5d2a4'],
  },
  {
    id: 'amber',
    label: { zh: '暗室琥珀', en: 'Amber Caustics' },
    shortLabel: { zh: '琥珀', en: 'Amber' },
    subtitle: { zh: '琥珀色水光', en: 'Amber reflections' },
    shader: 'caustics',
    colors: ['#d07c2e', '#1c0e06', '#ffe0a8'],
  },
];

export const SITE_COPY = {
  zh: {
    chapters: [
      { id: 'top', label: '首屏' },
      { id: 'taskbar', label: '任务栏' },
      { id: 'craft', label: '专辑色域' },
      { id: 'lyrics', label: '逐字歌词' },
      { id: 'architecture', label: '原生架构' },
      { id: 'download', label: '下载' },
    ],
    lyrics: { toggleTranslation: '双语译文' },
    taskbar: {
      widthLabel: '调节任务栏预览宽度',
      volumeInteractiveLabel: '调节预览音量',
    },
    arch: {
      players: [
        { name: 'QQ 音乐', note: '开启「系统媒体控制（SMTC）」即可同步曲目、进度与逐字歌词；扫码或 Cookie 登录后支持红心收藏。' },
        { name: '网易云音乐', note: '3.1.41 / 3.1.44：在「设置 → 系统」开启 SMTC；旧版 3.0.0 若没有开关，只有能从主窗口识别歌名时才显示歌名，无可靠进度。仍未识别请点 Melos 待机图标排查。' },
        { name: 'Spotify', note: '在设置 → 显示中开启「使用媒体键时显示桌面叠加层」即可同步；账号授权后支持专用控制与收藏。' },
        { name: 'Apple Music', note: 'Windows 商店版原生支持 SMTC，开始播放即可自动同步封面、进度与歌词。' },
        { name: '酷狗音乐', note: 'Windows 20.1+ 支持切歌、5 种播放模式与酷狗词源；进度条仅供查看。' },
        { name: '汽水音乐', note: '桌面端开始播放即可自动同步，优先匹配汽水逐字歌词。' },
        { name: 'YouTube Music / 浏览器', note: 'YouTube Music 一等支持并自动清洗 MV/Topic 后缀；Chrome / Edge 等网页播歌支持桌面暂停时一键跟随。' },
        { name: '洛雪音乐 (LX Music)', note: '安装版原生支持 SMTC；便携版或同步洛雪歌词可在设置开启开放 API（默认 23330 端口）直连。' },
        { name: 'AIMP', note: '无需插件，通过官方 5.40 Remote SDK 原生读取本地曲目、进度与播放控制。' },
        { name: 'foobar2000 / MusicBee / AnyListen', note: 'foobar2000 免插件支持内置 SMTC 与 DUI 只读进度，装 foo_beefweb 解锁拖动进度、循环/随机与托盘态控制（无通用红心，WASAPI 独占/ASIO 绕过混音器）；MusicBee 装 mb_MediaControl，AnyListen / 椒盐 / PotPlayer 开 SMTC 即可。' },
      ],
    },
    community: {
      sponsorModal: {
        title: '支持 Melos 持续开发',
        close: '关闭',
        wechat: '微信赞赏',
        alipay: '支付宝赞赏',
        afdian: '前往爱发电支持',
      },
    },
    footer: {
      gradflow: '上游开源致谢：AF Media Bar (MIT) · FluentFlyout (GPL-3.0) · GradFlow (MIT)',
    },
  },
  en: {
    chapters: [
      { id: 'top', label: 'Overview' },
      { id: 'taskbar', label: 'Taskbar' },
      { id: 'craft', label: 'Color Field' },
      { id: 'lyrics', label: 'Lyrics' },
      { id: 'architecture', label: 'Architecture' },
      { id: 'download', label: 'Download' },
    ],
    lyrics: { toggleTranslation: 'Translation' },
    taskbar: {
      widthLabel: 'Adjust the taskbar preview width',
      volumeInteractiveLabel: 'Adjust the preview volume',
    },
    arch: {
      players: [
        { name: 'QQ Music', note: 'Enable System Media Controls (SMTC) for track, timeline, and synced lyrics; sign in to save favorites.' },
        { name: 'NetEase Cloud Music', note: 'Enable SMTC under Settings → System in 3.1.41 / 3.1.44. If 3.0.0 has no toggle, title-only mode requires a usable window caption and has no seekable timeline. Click the Melos idle icon for diagnostics.' },
        { name: 'Spotify', note: 'Enable "Show desktop overlay when using media keys" in Display settings; optional authorization adds Connect controls.' },
        { name: 'Apple Music', note: 'Microsoft Store edition works out of the box via Windows SMTC.' },
        { name: 'Kugou Music', note: 'Windows 20.1+ supports track skipping, 5 repeat modes, and Kugou lyrics; progress bar is view-only.' },
        { name: 'Soda Music', note: 'Works automatically once playing and prioritizes Soda synced lyrics.' },
        { name: 'YouTube Music & Browsers', note: 'First-class YouTube Music cleaning plus one-click browser follow when desktop players are paused.' },
        { name: 'LX Music', note: 'Installer supports SMTC; portable builds or native LX lyrics connect directly via OpenAPI (port 23330).' },
        { name: 'AIMP', note: 'Plugin-free native integration via the official AIMP 5.40 Remote SDK.' },
        { name: 'foobar2000 / MusicBee / AnyListen', note: 'foobar2000 works plugin-free via built-in SMTC + DUI view-only progress, or with foo_beefweb for seek, repeat/shuffle, and tray support (no universal Favorites; WASAPI Exclusive/ASIO bypasses Windows mixer); MusicBee uses mb_MediaControl, and AnyListen / Salt Player / PotPlayer use SMTC.' },
      ],
    },
    community: {
      sponsorModal: {
        title: 'Support Melos Development',
        close: 'Close',
        wechat: 'WeChat Pay',
        alipay: 'Alipay',
        afdian: 'Support on Afdian',
      },
    },
    footer: {
      gradflow: 'Upstream credits: AF Media Bar (MIT) · FluentFlyout (GPL-3.0) · GradFlow (MIT)',
    },
  },
} as const;

export function demoLyricIndex(track: DemoTrack, position: number) {
  if (!track.lyrics.length) return 0;
  return Math.min(track.lyrics.length - 1, Math.floor((position / track.duration) * track.lyrics.length));
}
