import { useState } from 'react';
import { ArrowDownRight, Sparkles } from 'lucide-react';
import { type Locale, type ShaderMode } from '../data/content';
import { GradFlowCanvas, type GradFlowShaderKind } from '../motion/GradFlowCanvas';
import { LivingPlayerCard } from './LivingPlayerCard';
import { SegmentedControl } from './SegmentedControl';
import { RecordShelf } from './VinylDeskHero';
import type { PreviewPlayer } from './usePreviewPlayer';

interface CraftSectionProps {
  locale: Locale;
  player: PreviewPlayer;
  ambientPaused: boolean;
  taskbarExpanded: boolean;
  onDragTrackState: (dragging: boolean) => void;
  onToggleTaskbarPlayer: () => void;
}

export function CraftSection({
  locale,
  player,
  ambientPaused,
  taskbarExpanded,
  onDragTrackState,
  onToggleTaskbarPlayer,
}: CraftSectionProps) {
  const zh = locale === 'zh';
  const { track } = player;
  const [material, setMaterial] = useState<ShaderMode>('caustics');
  const [calm, setCalm] = useState(false);
  const shaderOptions = [
    { value: 'default' as ShaderMode, label: zh ? '原色' : 'Album' },
    { value: 'caustics' as ShaderMode, label: zh ? '水纹' : 'Caustics' },
    { value: 'aurora' as ShaderMode, label: zh ? '极光' : 'Aurora' },
  ] as const;

  const isDaylight = Boolean(track.isLight);
  const bgShaderMode: GradFlowShaderKind =
    material === 'default' ? 'silk' : material;

  return (
    <section
      id="craft"
      tabIndex={-1}
      data-scroll-stage="craft"
      data-polarity={isDaylight ? 'light' : 'dark'}
      className={'craft-cinema' + (calm ? ' is-calm' : '')}
      aria-labelledby="sleeve-heading"
    >
      {/* Full-bleed 100vw interactive WebGL shader background (or sunlit alabaster paper chamber) */}
      <div className="craft-cinema__bg" aria-hidden="true">
        {!isDaylight && !calm ? (
          <GradFlowCanvas
            mode={bgShaderMode}
            colors={track.shaderColors}
            scale={1.08}
            speed={player.playing ? 0.68 : 0.34}
            noise={0.12}
            intensity={0.78}
            interactive
            scrollReactive
            maxDpr={0.72}
            maxFps={30}
            paused={ambientPaused}
          />
        ) : (
          <div className="craft-cinema__still" />
        )}
        <span className="craft-cinema__scrim" />
      </div>

      <div className="desk-wrap craft-cinema__inner">
        {/* Top open architectural header strip */}
        <div className="craft-cinema__head">
          <div>
            <h2 id="sleeve-heading" className="open-title">
              {zh ? '换张唱片，换种颜色' : 'A palette for every record'}
            </h2>
            <p className="open-lede">
              {zh
                ? '选一张封面，看它的颜色如何铺满播放卡片。'
                : 'Pick a sleeve to see how its colors fill the player.'}
            </p>
          </div>

          <button
            type="button"
            className="craft-dock-trigger"
            data-taskbar-trigger="true"
            aria-expanded={taskbarExpanded}
            aria-controls="live-taskbar-flyout"
            onClick={onToggleTaskbarPlayer}
          >
            <span>
              {taskbarExpanded
                ? zh
                  ? '收起任务栏播放器'
                  : 'Close taskbar player'
                : zh
                  ? '在任务栏中预览'
                  : 'Preview in the taskbar'}
            </span>
            <ArrowDownRight size={14} aria-hidden="true" />
          </button>
        </div>

        <div className="album-pair">
          <RecordShelf locale={locale} player={player} ambientPaused={ambientPaused} onDragTrackState={onDragTrackState} />
          <div className="craft-cinema__player-wrap">
            <LivingPlayerCard player={player} locale={locale} material={material} calm={calm} ambientPaused={ambientPaused} />
            {!isDaylight && (
              <div className="craft-shader-bar">
                {!calm && <SegmentedControl
                  options={shaderOptions}
                  value={material}
                  onChange={setMaterial}
                  ariaLabel={zh ? '选择卡片背景' : 'Switch live shader material'}
                />}
                <button
                  type="button"
                  className={'craft-pill-btn' + (calm ? ' is-active' : '')}
                  aria-pressed={calm}
                  onClick={() => setCalm((v) => !v)}
                >
                  <Sparkles size={13} aria-hidden="true" />
                  <span>{zh ? '柔和配色' : 'Focus colors'}</span>
                </button>
              </div>
            )}
          </div>
        </div>

        {track.source && <p className="craft-cinema__footnote">
            {zh
              ? '《普通女孩》封面与曲目信息来自 QQ 音乐。'
              : 'Artwork and track details for Ordinary Girl are from QQ Music.'}
        </p>}
      </div>
    </section>
  );
}
