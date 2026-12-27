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
    id: 'amber',
    title: { zh: '长虹琥珀', en: 'Reeded Amber' },
    artist: 'Atelier Solis',
    mood: { zh: '暖金玻璃', en: 'Amber Glass' },
    duration: 23.47,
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
    id: 'alabaster',
    title: { zh: '清晨白石', en: 'Morning Alabaster' },
    artist: 'Atelier Solis',
    mood: { zh: '日光白石', en: 'Alabaster' },
    duration: 20.48,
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
  {
    id: 'ordinary-girl',
    title: { zh: '普通女孩', en: 'Ordinary Girl' },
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
      { id: 'craft', label: '专辑卡片' },
      { id: 'lyrics', label: '逐字歌词' },
      { id: 'architecture', label: '支持的播放器' },
      { id: 'download', label: '下载' },
    ],
    lyrics: { toggleTranslation: '双语译文' },
    taskbar: {
      widthLabel: '调节任务栏预览宽度',
      volumeInteractiveLabel: '调节预览音量',
    },
    arch: {
      players: [
        { name: 'QQ 音乐', note: '开启系统媒体控制后，可同步曲目、进度和逐字歌词。登录后可收藏歌曲。' },
        { name: '网易云音乐', note: '兼容的 64 位桌面版未开启系统媒体控制也可切歌、查看进度和收藏。识别到进度条后可后台跳转。' },
        { name: 'Spotify', note: '在设置 → 显示中开启「使用媒体键时显示桌面叠加层」即可同步；账号授权后支持专用控制与收藏。' },
        { name: 'Apple Music', note: 'Windows 商店版开始播放后，自动同步封面、进度与歌词。' },
        { name: 'iTunes', note: 'Windows 经典版可试用。播放音乐后可看歌词、切歌，部分歌曲还支持拖动进度。若只看到播客和有声书，请用 Apple Music 播放音乐。' },
        { name: '酷狗音乐', note: 'Windows 20.1+ 支持切歌、5 种播放模式与酷狗词源。识别到客户端控件后可拖动进度和收藏。' },
        { name: '汽水音乐', note: '桌面端开始播放即可自动同步，优先匹配汽水逐字歌词。' },
        { name: 'YouTube Music / 浏览器', note: '可识别 YouTube Music。普通网页需在「媒体与通知」中开启网页来源，再手动选择浏览器。' },
        { name: '洛雪音乐 (LX Music)', note: '安装版播放后即可同步。使用便携版或需要同步洛雪歌词时，请在洛雪设置中开启「开放 API」。' },
        { name: 'AIMP', note: '5.40 版无需插件，即可查看本地曲目、进度和控制播放。' },
        { name: 'foobar2000 / MusicBee / AnyListen', note: 'foobar2000 可直接查看进度，安装 foo_beefweb 后还能拖动进度、切换播放模式。独占播放时无法单独调节应用音量。MusicBee 需安装 mb_MediaControl。AnyListen、椒盐和 PotPlayer 请开启系统媒体控制。' },
      { name: '酷我音乐 / 波点音乐', note: '播放歌曲即可查看曲名与同步歌词。' },
      { name: 'MyPlayerGO', note: '播放音乐时显示歌词，视频不自动匹配。' },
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
      notices: '第三方许可',
    },
  },
  en: {
    chapters: [
      { id: 'top', label: 'Overview' },
      { id: 'taskbar', label: 'Taskbar' },
      { id: 'craft', label: 'Album card' },
      { id: 'lyrics', label: 'Lyrics' },
      { id: 'architecture', label: 'Players' },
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
        { name: 'NetEase Cloud Music', note: 'Compatible 64-bit builds support skipping tracks, progress and favorites even without SMTC. Background seeking requires a detectable seek bar.' },
        { name: 'Spotify', note: 'Enable "Show desktop overlay when using media keys" in Display settings; optional authorization adds Connect controls.' },
        { name: 'Apple Music', note: 'Microsoft Store edition works out of the box via Windows SMTC.' },
        { name: 'iTunes', note: 'Classic iTunes for Windows (preview). Play a song to see lyrics, skip tracks and seek when available. If you only see podcasts and audiobooks, play music in Apple Music.' },
        { name: 'Kugou Music', note: 'Windows 20.1+ supports skipping, 5 playback modes and Kugou lyrics. Seeking and favorites require detectable player controls.' },
        { name: 'Soda Music', note: 'Works automatically once playing and prioritizes Soda synced lyrics.' },
        { name: 'YouTube Music & Browsers', note: 'Melos recognizes YouTube Music. For regular tabs, enable browsers in Media & alerts and select the browser manually.' },
        { name: 'LX Music', note: 'Installer supports SMTC; portable builds or native LX lyrics connect directly via OpenAPI (port 23330).' },
        { name: 'AIMP', note: 'Plugin-free native integration via the official AIMP 5.40 Remote SDK.' },
        { name: 'foobar2000 / MusicBee / AnyListen', note: 'foobar2000 works plugin-free via built-in SMTC + DUI view-only progress, or with foo_beefweb for seek, repeat/shuffle, and tray support (no universal Favorites; WASAPI Exclusive/ASIO bypasses Windows mixer); MusicBee uses mb_MediaControl, and AnyListen / Salt Player / PotPlayer use SMTC.' },
      { name: 'Kuwo Music / Bodian Music', note: 'Play a song to see the title and synced lyrics.' },
      { name: 'MyPlayerGO', note: 'Automatic lyrics for music playback only.' },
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
      notices: 'Third-party notices',
    },
  },
} as const;

export function demoLyricIndex(track: DemoTrack, position: number) {
  if (!track.lyrics.length) return 0;
  return Math.min(track.lyrics.length - 1, Math.floor((position / track.duration) * track.lyrics.length));
}
