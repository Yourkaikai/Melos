import { useState, type CSSProperties } from 'react';
import { ArrowDownRight, Sparkles } from 'lucide-react';
import { DEMO_TRACKS, type Locale, type ShaderMode, type TrackId } from '../data/content';
import { GradFlowCanvas, type GradFlowShaderKind } from '../motion/GradFlowCanvas';
import { LivingPlayerCard } from './LivingPlayerCard';
import { SegmentedControl } from './SegmentedControl';
import { DisplayText } from './DisplayText';
import type { PreviewPlayer } from './usePreviewPlayer';

interface CraftSectionProps {
  locale: Locale;
  player: PreviewPlayer;
  ambientPaused: boolean;
  taskbarExpanded: boolean;
  onSelectTrack: (id: TrackId) => void;
  onToggleTaskbarPlayer: () => void;
}

/**
 * ACT 3 — 100vw Full-Bleed Interactive GradFlow Chromatic Chamber.
 * - Zero outer card wrapper: the entire viewport band becomes a live reactive WebGL shader field.
 * - Moving the cursor anywhere across the chamber stirs real optical refraction behind the 1:1 Melos player.
 * - Switching to `清晨白石` flips the entire chamber into sunlit gallery alabaster with carbon ink.
 */
export function CraftSection({
  locale,
  player,
  ambientPaused,
  taskbarExpanded,
  onSelectTrack,
  onToggleTaskbarPlayer,
}: CraftSectionProps) {
  const zh = locale === 'zh';
  const { track } = player;
  const [material, setMaterial] = useState<ShaderMode>('caustics');
  const [calm, setCalm] = useState(false);
  const shaderOptions = [
    { value: 'default' as ShaderMode, label: zh ? '原色光场' : 'Color Field' },
    { value: 'caustics' as ShaderMode, label: zh ? '水纹' : 'Caustics' },
    { value: 'aurora' as ShaderMode, label: zh ? '极光' : 'Aurora' },
    { value: 'glass' as ShaderMode, label: zh ? '长虹玻璃' : 'Reeded' },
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
            scale={material === 'glass' ? 0.92 : 1.08}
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
              {zh ? (
                <>
                  <span><DisplayText>封面变了，</DisplayText></span>
                  <span className="open-title__tint"><DisplayText>光色也变了。</DisplayText></span>
                </>
              ) : (
                <>
                  <span>A new record,</span>
                  <span className="open-title__tint">a different light.</span>
                </>
              )}
            </h2>
            <p className="open-lede">
              {zh
                ? '选一张封面，看看它的颜色怎样铺满播放器。'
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

        {/* Centerpiece: 1:1 Melos Unified Player floating freely over the live shader */}
        <div className="craft-cinema__player-wrap">
          <LivingPlayerCard
            player={player}
            locale={locale}
            material={material}
            calm={calm}
            ambientPaused={ambientPaused}
          />
        </div>

        {/* Bottom open control strip: 4 live mini vinyl sleeves + Shader switcher + Calm focus */}
        <div className="craft-cinema__controls">
          <div
            className="craft-sleeves"
            role="group"
            aria-label={zh ? '切换专辑唱片' : 'Switch album sleeve'}
          >
            {DEMO_TRACKS.map((item) => {
              const active = item.id === track.id;
              return (
                <button
                  key={item.id}
                  type="button"
                  className={'craft-sleeve' + (active ? ' is-active' : '')}
                  aria-pressed={active}
                  style={
                    {
                      '--sleeve-accent': item.highlight,
                    } as CSSProperties
                  }
                  onClick={() => onSelectTrack(item.id)}
                >
                  <img src={item.cover} width={40} height={40} alt="" loading="lazy" />
                  <span>
                    <strong>{item.title[locale]}</strong>
                    <small>{item.mood[locale]}</small>
                  </span>
                </button>
              );
            })}
          </div>

          {!isDaylight && (
            <div className="craft-shader-bar">
              {!calm && <SegmentedControl
                options={shaderOptions}
                value={material}
                onChange={setMaterial}
                ariaLabel={zh ? '切换实时着色器材质' : 'Switch live shader material'}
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

        {track.source && <p className="craft-cinema__footnote">
            {zh
              ? '《普通女孩》封面与曲目信息来自 QQ 音乐。'
              : 'Artwork and track details for Ordinary Girl are from QQ Music.'}
        </p>}
      </div>
    </section>
  );
}
