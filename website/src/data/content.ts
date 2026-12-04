export type Locale = 'zh' | 'en';
export type TrackId = 'ordinary-girl' | 'amber' | 'teal' | 'alabaster';
export type ShaderMode = 'default' | 'caustics' | 'aurora' | 'glass';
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
        { name: 'QQ 音乐', note: '登录与桌面客户端相同的 QQ 音乐账号，即可在播放器里收藏歌曲。' },
        { name: '网易云音乐', note: '沿用桌面客户端的登录状态，在任务栏切歌或收藏到「我喜欢」。' },
        { name: 'Spotify', note: '可读取系统媒体会话。Spotify 专用控制需要账号授权。' },
        { name: 'Apple Music', note: '在 Windows 版 Apple Music 播放时，Melos 可读取它提供的系统媒体会话。' },
        { name: '酷狗音乐', note: '支持切歌与播放模式切换。进度条显示当前位置。' },
        { name: '汽水音乐', note: '播放歌曲后，可在任务栏查看曲目信息。可用操作取决于客户端。' },
        { name: '浏览器媒体会话', note: '网页播放器需要向 Windows 提供媒体会话，才能显示在任务栏中。' },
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
        { name: 'QQ Music', note: 'Sign in with the same QQ Music account as the desktop app to save tracks to your library.' },
        { name: 'NetEase Cloud Music', note: 'Use your desktop session to skip tracks or save a song to your favorites.' },
        { name: 'Spotify', note: 'Windows supplies the media session. Spotify-specific controls require account authorization.' },
        { name: 'Apple Music', note: 'Melos can read the Windows media session provided by the Apple Music desktop app.' },
        { name: 'Kugou Music', note: 'Skip tracks, change the playback mode, and see the current position.' },
        { name: 'Soda Music', note: 'See the current track in the taskbar. Available controls depend on the desktop app.' },
        { name: 'Browser media sessions', note: 'A web player appears in the taskbar when it shares a media session with Windows.' },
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
