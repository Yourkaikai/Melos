import { useState } from 'react';
import { Radio } from 'lucide-react';
import { DisplayText } from './DisplayText';
import { SITE_COPY, type Locale } from '../data/content';

interface ArchitectureSectionProps {
  locale: Locale;
}

/**
 * ACT 5A — Full-Bleed Edge-to-Edge Brushed-Aluminum Vinyl Acoustic Stage.
 * - Full-viewport architectural vinyl macro photograph behind sculpted smoke glass (100vw × 100% stage).
 * - Interactive compatible-player resonance strip lets visitors tap any Windows media app to inspect GSMTC status.
 * - Open 4-column Swiss Liner-Notes specification grid with generous bottom clearance above the taskbar.
 */
export function ArchitectureSection({ locale }: ArchitectureSectionProps) {
  const zh = locale === 'zh';
  const { players } = SITE_COPY[locale].arch;
  const [activePlayer, setActivePlayer] = useState(0);

  const specs = [
    {
      code: 'GSMTC / CORE AUDIO',
      title: zh ? 'Windows 媒体会话' : 'Windows media sessions',
      body: zh
        ? '通过 GSMTC 读取曲名、封面和进度，通过 Core Audio 调节应用音量与输出设备。'
        : 'GSMTC supplies track details, artwork, and playback position. Core Audio handles app volume and output devices.',
    },
    {
      code: 'MULTI-SOURCE SYNC',
      title: zh ? '多来源歌词匹配' : 'Lyrics from multiple sources',
      body: zh
        ? '按曲名、歌手和时长匹配逐字歌词与译文；纯音乐或无歌词曲目自动切为实时声波画面。'
        : 'Title, artist, and duration match timed lyrics and translations. Instrumentals switch smoothly to a live waveform.',
    },
    {
      code: '30 FPS GPU GUARD',
      title: zh ? '跟随系统的节制渲染' : 'System-aware rendering',
      body: zh
        ? '独立 WPF 进程、零 Explorer 注入；响应减少动态设置，隐藏或遮挡面板自动冻结光效。'
        : 'Standalone WPF process with zero Explorer injection. Respects reduced-motion and suspends offscreen shaders.',
    },
    {
      code: 'MULTI-DPI WORKAREA',
      title: zh ? '多屏与缩放自适应' : 'Multiple displays & DPI',
      body: zh
        ? '弹窗根据所在屏幕的缩放比例与任务栏可用空间精准定位，适配摆在任意一侧的副屏。'
        : 'Popups align to each monitor’s scale factor and work area, including secondary screens on either side.',
    },
  ];

  return (
    <section
      id="architecture"
      tabIndex={-1}
      data-scroll-stage="architecture"
      className="liner-act"
      aria-labelledby="architecture-heading"
    >
      {/* Full-bleed edge-to-edge brushed-aluminum vinyl macro backdrop (zero dead black void!) */}
      <div className="liner-bg" aria-hidden="true">
        <img
          src="./assets/record-1200.webp"
          srcSet="./assets/record-800.webp 800w, ./assets/record-1200.webp 1200w, ./assets/record-1942.webp 1942w"
          sizes="100vw"
          width={1200}
          height={504}
          loading="lazy"
          alt=""
        />
        <span className="liner-bg__veil" />
      </div>

      <div className="desk-wrap liner-inner">
        {/* Top split title & honest single-sentence philosophy */}
        <div className="liner-head">
          <h2 id="architecture-heading" className="open-title">
            {zh ? (
              <>
                <span>沿用你的</span>
                <span className="open-title__tint"><DisplayText>音乐播放器。</DisplayText></span>
              </>
            ) : (
              <>
                <span>Keep the player</span>
                <span className="open-title__tint">you already love.</span>
              </>
            )}
          </h2>
          <p className="open-lede">
            {zh
              ? '歌单留在原来的软件里。只要播放器向 Windows 提供系统媒体会话，Melos 就能在任务栏接管封面、歌词与音量。'
              : 'Your playlists stay where they live. Any app publishing a Windows media session flows directly into Melos.'}
          </p>
        </div>

        {/* Interactive Compatible Player Resonance Ledger (1px hairline top/bottom) */}
        <div className="liner-players">
          <div className="liner-players__status">
            <Radio size={14} aria-hidden="true" />
            <span>{zh ? '兼容的播放器' : 'Compatible players'}</span>
          </div>

          <div
            className="liner-players__list"
            role="group"
            aria-label={zh ? '兼容的媒体来源' : 'Compatible media sources'}
          >
            {players.map(({ name }, idx) => {
              const selected = idx === activePlayer;
              return (
                <button
                  key={name}
                  type="button"
                  className={'liner-player-btn' + (selected ? ' is-selected' : '')}
                  aria-pressed={selected}
                  onClick={() => setActivePlayer(idx)}
                >
                  <i aria-hidden="true" />
                  <span>{name}</span>
                </button>
              );
            })}
          </div>
          <p className="liner-player-detail" aria-live="polite">
            <strong>{players[activePlayer].name}</strong>
            <span>{players[activePlayer].note}</span>
          </p>
        </div>

        {/* Open 4-column Swiss Liner-Notes Specification Grid */}
        <div className="liner-specs">
          {specs.map((item) => (
            <article key={item.code} className="liner-spec">
              <h3>{item.title}</h3>
              <p>{item.body}</p>
            </article>
          ))}
        </div>
      </div>
    </section>
  );
}
