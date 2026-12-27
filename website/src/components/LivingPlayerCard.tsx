import { useState, type CSSProperties } from 'react';
import {
  ArrowUpRight,
  Captions,
  Disc3,
  Repeat,
  Volume2,
  VolumeX,
} from 'lucide-react';
import { demoLyricIndex, type Locale, type ShaderMode } from '../data/content';
import { GradFlowCanvas } from '../motion/GradFlowCanvas';
import { NextTrackIcon, PauseGlyph, PlayGlyph, PrevTrackIcon } from './Icons';
import type { PreviewPlayer } from './usePreviewPlayer';

function formatClock(seconds: number) {
  const safe = Math.max(0, Math.floor(seconds));
  return `${Math.floor(safe / 60)}:${String(safe % 60).padStart(2, '0')}`;
}

export function Transport({ player, locale }: { player: PreviewPlayer; locale: Locale }) {
  const zh = locale === 'zh';
  const active = player.playing || player.buffering;
  const playLabel = player.buffering
    ? (zh ? '取消缓冲' : 'Cancel buffering')
    : active ? (zh ? '暂停' : 'Pause') : zh ? '播放' : 'Play';
  return (
    <div className="melos-transport">
      <button
        type="button"
        className="melos-quiet-btn"
        onClick={() => player.step(-1)}
        aria-label={zh ? '上一首' : 'Previous track'}
      >
        <PrevTrackIcon />
      </button>
      {!player.track.source && (
        <button
          type="button"
          className="melos-play-orb"
          onClick={player.toggle}
          aria-label={playLabel}
        >
          {active ? <PauseGlyph /> : <PlayGlyph />}
        </button>
      )}
      <button
        type="button"
        className="melos-quiet-btn"
        onClick={() => player.step(1)}
        aria-label={zh ? '下一首' : 'Next track'}
      >
        <NextTrackIcon />
      </button>
    </div>
  );
}

interface LivingPlayerCardProps {
  player: PreviewPlayer;
  locale: Locale;
  material?: ShaderMode;
  calm?: boolean;
  compact?: boolean;
  ambientPaused?: boolean;
  id?: string;
}

/**
 * 1:1 faithful web rendition of Melos's unified rectangular album color-field player (`DESIGN.md`):
 * - Razor-sharp full-height 1:1 left album jacket with 6-stop cosine velvet legibility scrim
 * - 0.75px architectural hairline seam + 16px 4-stop rightward contact shadow
 * - Living 4-Orb Lissajous color field (Default) OR real WebGL GradFlow shaders (Caustics / Aurora)
 * - Automatic dual-polarity flip to warm sunlit gallery alabaster (#E7E2D9 + #161413) for bright covers
 * - Depth-of-field kinetic lyric stage (Prev / Active sweeping wave / Translation / Next)
 * - Frameless integrated bottom transport + Swiss-chronograph tabular clock + 2.6px->4.2px optical progress slit
 */
export function LivingPlayerCard({
  player,
  locale,
  material = 'default',
  calm = false,
  compact = false,
  ambientPaused = false,
  id,
}: LivingPlayerCardProps) {
  const zh = locale === 'zh';
  const { track } = player;
  const [translation, setTranslation] = useState(false);
  const lines = track.lyrics;
  const effectivePos = player.position;
  const activeIdx = demoLyricIndex(track, effectivePos);
  const progressRatio = track.duration > 0 ? Math.min(1, Math.max(0, effectivePos / track.duration)) : 0;

  // Compute sub-line singing sweep ratio for the active lyric line
  const lineDuration = lines.length ? track.duration / lines.length : track.duration;
  const lineLocalRatio = lines.length
    ? Math.min(1, Math.max(0, (effectivePos - activeIdx * lineDuration) / Math.max(0.1, lineDuration)))
    : 0;
  const displaySweep = lineLocalRatio;

  const isLight = Boolean(track.isLight);
  const showShader = material !== 'default' && !calm && !isLight;

  const cardStyle = {
    '--card-base': track.palette,
    '--card-deep': track.paletteDeep,
    '--card-ink': track.ink,
    '--card-muted': isLight ? '#5a5047' : track.inkMuted,
    '--card-highlight': track.highlight,
    '--card-orb1': track.shaderColors[0],
    '--card-orb2': track.shaderColors[1],
    '--card-orb3': track.shaderColors[2],
    '--card-glow': track.glow,
    '--card-progress': progressRatio,
    '--lyric-sweep': `${(displaySweep * 100).toFixed(1)}%`,
  } as CSSProperties;

  return (
    <div
      id={id}
      style={cardStyle}
      data-material={showShader ? material : 'default'}
      data-polarity={isLight ? 'light' : 'dark'}
      data-playing={player.playing && !ambientPaused ? 'true' : 'false'}
      data-calm={calm ? 'true' : 'false'}
      className={'living-card' + (compact ? ' living-card--compact' : '')}
    >
      {/* Left 1:1 full-height album jacket with 6-stop velvet scrim & specular cover sheen */}
      <div className="living-card__jacket">
        <img
          src={track.cover}
          alt=""
          width={240}
          height={240}
          loading={compact ? 'eager' : 'lazy'}
        />
        <span className="living-card__jacket-sheen" aria-hidden="true" />
        {!track.source && (
          <div className="living-card__scrim">
            <strong>{track.title[locale]}</strong>
            <small>{track.artist}</small>
          </div>
        )}
      </div>

      {/* Architectural hairline seam + 16px rightward contact shadow */}
      <span className="living-card__seam" aria-hidden="true" />

      {/* Right living album color-field stage */}
      <div className="living-card__stage">
        {/* Background Layer: 4-Orb Lissajous color field OR authentic WebGL GradFlow shader */}
        <div className="living-card__field" aria-hidden="true">
          {showShader ? (
            <GradFlowCanvas
              mode={material}
              colors={track.shaderColors}
              scale={1.05}
              speed={player.playing ? 0.82 : 0.36}
              noise={0.14}
              readingEnvelope
              intensity={track.isLight ? 0.92 : 0.88}
              maxDpr={0.95}
              maxFps={30}
              paused={ambientPaused}
            />
          ) : (
            <div className={'lissajous-field' + (ambientPaused ? ' lissajous-field--paused' : '')}>
              <span className="lissajous-orb lissajous-orb--1" />
              <span className="lissajous-orb lissajous-orb--2" />
              <span className="lissajous-orb lissajous-orb--3" />
              <span className="lissajous-silk" />
            </div>
          )}
          <span className="living-card__top-sheen" />
        </div>

        {/* Depth-of-field kinetic lyric theater */}
        <div className="living-card__lyrics">
          {track.source ? (
            <div className="living-card__featured">
              <span className="living-card__featured-album">{track.source.album[locale]}</span>
              <strong lang={track.id === 'ordinary-girl' && !zh ? 'en' : 'zh'}>{track.title[locale]}</strong>
              <p lang="zh">{track.artist}</p>
              <small>{zh ? '图文展示' : 'Artwork preview'}</small>
            </div>
          ) : lines.length > 0 ? (
            <>
              <button
                type="button"
                className="living-card__ctx living-card__ctx--prev"
                onClick={() => player.seek(((activeIdx + lines.length - 1) % lines.length) * lineDuration)}
              >
                {lines[(activeIdx + lines.length - 1) % lines.length][locale]}
              </button>
              <strong className="living-card__active-line">
                <span>{lines[activeIdx][locale]}</span>
              </strong>
              {translation ? (
                <p className="living-card__translation" lang={zh ? 'en' : 'zh'}>
                  {lines[activeIdx][zh ? 'en' : 'zh']}
                </p>
              ) : (
                <button
                  type="button"
                  className="living-card__ctx living-card__ctx--next"
                  onClick={() => player.seek(((activeIdx + 1) % lines.length) * lineDuration)}
                >
                  {lines[(activeIdx + 1) % lines.length][locale]}
                </button>
              )}
            </>
          ) : (
            <div className="living-card__instrumental">
              <div className="living-card__melody-wave" aria-hidden="true">
                <span />
                <span />
                <span />
                <span />
                <span />
              </div>
              <strong>{zh ? '纯音乐' : 'Instrumental'}</strong>
              <small>
                <Disc3 size={13} aria-hidden="true" /> {track.artist}
              </small>
            </div>
          )}
        </div>

        {/* Frameless integrated bottom transport + Swiss-chronograph tabular clock */}
        <div className="living-card__dock">
          <div className="living-card__dock-left">
            {!track.source && !compact && (
              <button
                type="button"
                className={'melos-quiet-btn' + (player.repeat ? ' is-active' : '')}
                aria-pressed={player.repeat}
                aria-label={zh ? '循环试听' : 'Loop preview'}
                onClick={player.toggleRepeat}
              >
                <Repeat size={14} aria-hidden="true" />
              </button>
            )}
            <Transport player={player} locale={locale} />
          </div>

          <div className="living-card__dock-right">
            {track.source ? (
              <a
                className="living-card__source-tag"
                href={track.source.url}
                target="_blank"
                rel="noreferrer"
                aria-label={zh ? '在 QQ 音乐打开《普通女孩》' : 'Open Ordinary Girl on QQ Music'}
              >
                <span>{zh ? 'QQ 音乐' : 'QQ Music'}</span>
                <ArrowUpRight size={11} aria-hidden="true" />
              </a>
            ) : (
              <time className="living-card__clock">
                <strong>{formatClock(player.position)}</strong>
                <span> / {formatClock(track.duration)}</span>
              </time>
            )}
            {lines.length > 0 && !compact && (
              <button
                type="button"
                className={'melos-quiet-btn' + (translation ? ' is-active' : '')}
                aria-pressed={translation}
                aria-label={zh ? '切换译文' : 'Toggle translation'}
                onClick={() => setTranslation((v) => !v)}
              >
                <Captions size={15} aria-hidden="true" />
              </button>
            )}
          </div>
        </div>
        {player.error && !track.source && (
          <p className="living-card__status" role="status">
            {zh ? '试听加载失败，点播放重试。' : 'Preview could not load. Press Play to retry.'}
          </p>
        )}
        {!track.source && (
          <div className="living-card__volume">
            <button
              type="button"
              className="melos-quiet-btn"
              aria-label={player.volume ? (zh ? '静音' : 'Mute') : zh ? '取消静音' : 'Unmute'}
              onClick={player.toggleMute}
            >
              {player.volume ? <Volume2 size={15} aria-hidden="true" /> : <VolumeX size={15} aria-hidden="true" />}
            </button>
            <input
              type="range"
              aria-label={zh ? '试听音量' : 'Preview volume'}
              min={0}
              max={1}
              step={0.01}
              value={player.volume}
              onChange={(e) => player.changeVolume(Number(e.target.value))}
            />
          </div>
        )}
      </div>

      {/* Bottom-edge luminous optical progress slit (2.6px resting -> 4.2px hover) */}
      {!track.source && (
        <div className="living-card__slit">
          <div className="living-card__slit-track" aria-hidden="true">
            <div className="living-card__slit-fill">
              <span className="living-card__slit-tip" />
            </div>
          </div>
          <input
            type="range"
            className="living-card__slit-input"
            aria-label={zh ? '播放进度' : 'Playback position'}
            aria-valuetext={`${formatClock(player.position)} / ${formatClock(track.duration)}`}
            min={0}
            max={track.duration}
            step={0.1}
            value={player.position}
            onChange={(e) => player.seek(Number(e.target.value))}
          />
        </div>
      )}
    </div>
  );
}
