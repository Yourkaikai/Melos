import { useState } from 'react';
import { Music2, Search, X } from 'lucide-react';
import { SITE_COPY, type Locale } from '../data/content';

// The two localizations share player order, including the alias lookup below.
const playerIcons = [
  'qq.ico', 'netease.ico', 'spotify.png', 'apple.png', 'itunes.png', 'kugou.ico',
  'qishui.png', 'youtube.png', 'lx.ico', 'aimp.png', 'foobar.ico',
];

interface ArchitectureSectionProps {
  locale: Locale;
}

export function ArchitectureSection({ locale }: ArchitectureSectionProps) {
  const zh = locale === 'zh';
  const { players } = SITE_COPY[locale].arch;
  const [search, setSearch] = useState('');
  const query = search.toLowerCase().replace(/\s/g, '');
  const matches = players.map((player, index) => ({
    ...player, icon: playerIcons[index],
  })).filter(({ name, note }, index) => {
    const alias = SITE_COPY[zh ? 'en' : 'zh'].arch.players[index]?.name;
    return [name, alias, note, SITE_COPY[zh ? 'en' : 'zh'].arch.players[index]?.note].join(' ').toLowerCase().replace(/\s/g, '').includes(query);
  });

  const specs = [
    {
      title: zh ? 'Windows 媒体控制' : 'Windows media sessions',
      body: zh
        ? '查看曲名、封面和进度，单独调节播放器音量或切换输出设备。'
        : 'GSMTC supplies track details, artwork, and playback position. Core Audio handles app volume and output devices.',
    },
    {
      title: zh ? '多来源歌词匹配' : 'Lyrics from multiple sources',
      body: zh
        ? '按曲名、歌手和时长匹配逐字歌词与译文。纯音乐或无歌词曲目自动切为实时声波画面。'
        : 'Title, artist, and duration match timed lyrics and translations. Instrumentals switch smoothly to a live waveform.',
    },
    {
      title: zh ? '跟随系统减少动效' : 'System-aware rendering',
      body: zh
        ? 'Melos 独立运行，跟随系统减少动态效果的设置。面板隐藏或被遮挡时，光效自动暂停。'
        : 'Standalone WPF process with zero Explorer injection. Respects reduced-motion and suspends offscreen shaders.',
    },
    {
      title: zh ? '多屏与缩放自适应' : 'Multiple displays & DPI',
      body: zh
        ? '弹窗根据所在屏幕的缩放比例与任务栏可用空间精准定位，适配摆在任意一侧的副屏。'
        : 'Popups align to each monitor’s scale factor and work area, including secondary screens on either side.',
    },
  ];

  return (
    <section id="architecture" tabIndex={-1} data-scroll-stage="architecture"
      className="player-guide" aria-labelledby="architecture-heading">
      <div className="desk-wrap guide-layout">
        <div className="guide-intro">
          <h2 id="architecture-heading" className="open-title">
            {zh ? '支持的播放器' : 'Supported players'}
          </h2>
          <p className="open-lede">
            {zh
              ? '歌单留在原来的音乐软件里。选择常用的播放器，查看接入方法。'
              : 'Keep your playlists where they are. Choose your player to see how to connect it to Melos.'}
          </p>
          <div className="guide-search">
            <Search size={18} aria-hidden="true" />
            <input type="search" autoComplete="off" name="player" placeholder={zh ? '搜索播放器…' : 'Find a player…'}
              aria-label={zh ? '搜索播放器' : 'Find a player'} aria-controls="player-list"
              value={search} onChange={(event) => setSearch(event.currentTarget.value)} />
            {search && (
              <button type="button" aria-label={zh ? '清空搜索' : 'Clear search'}
                onClick={(event) => {
                  setSearch('');
                  event.currentTarget.parentElement?.querySelector('input')?.focus();
                }}>
                <X size={17} aria-hidden="true" />
              </button>
            )}
          </div>
          <details className="hairline-details guide-specs">
            <summary>{zh ? '播放、歌词和屏幕适配' : 'Playback, lyrics and displays'}</summary>
            <dl className="hairline-details__body">
              {specs.map(({ title, body }) => (
                <div key={title}><dt>{title}</dt><dd>{body}</dd></div>
              ))}
            </dl>
          </details>
        </div>
        <div id="player-list">
          {matches.map(({ name, note, icon }) => (
            <details className="hairline-details" key={name} name="music-app">
              <summary>
                {icon ? <img src={'./assets/players/' + icon} width="28" height="28" loading="lazy" alt="" /> : <Music2 size={24} aria-hidden="true" />}
                <span>{name}</span>
              </summary>
              <p className="hairline-details__body">{note}</p>
            </details>
          ))}
          {!matches.length && (
            <p role="status" className="open-lede">
              {zh ? '没找到这个播放器。试试名称中的几个字，或清空搜索查看全部。'
                : 'No match. Try part of the name or clear the search to see all players.'}
            </p>
          )}
        </div>
      </div>
    </section>
  );
}
