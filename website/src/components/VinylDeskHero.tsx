import { useEffect, useRef, useState } from 'react';
import { PanelsTopLeft } from 'lucide-react';
import { DEMO_TRACKS, type Locale, type TrackId } from '../data/content';
import { RELEASE } from '../data/release';
import { GradFlowCanvas, type GradFlowShaderKind } from '../motion/GradFlowCanvas';
import { WindowsIcon } from './Icons';
import { DisplayText } from './DisplayText';
import type { PreviewPlayer } from './usePreviewPlayer';

interface VinylDeskHeroProps {
  locale: Locale;
  player: PreviewPlayer;
  ambientPaused: boolean;
  taskbarExpanded: boolean;
  onSelectTrack: (id: TrackId) => void;
  onDragTrackState: (dragging: boolean) => void;
  onToggleTaskbarPlayer: () => void;
}

/**
 * ACT 1 — Luminous Gallery LP Sculpture & Interactive Listening Desk.
 * - Full-bleed live WebGL album atmosphere (caustics / aurora / reeded glass / alabaster daylight).
 * - Monumental 12" LP gatefold sleeve paired with a half-emerged spinning vinyl record & SVG gimbal tonearm.
 * - Pointer-coupled 3D optical tilt and satin foil sheen across the album artwork.
 * - Sleek architectural 4-album dock below + magnetic next-chapter scroll teaser pulling eyes downward.
 */
export function VinylDeskHero({
  locale,
  player,
  ambientPaused,
  taskbarExpanded,
  onSelectTrack,
  onDragTrackState,
  onToggleTaskbarPlayer,
}: VinylDeskHeroProps) {
  const zh = locale === 'zh';
  const { track } = player;

  const sculptureRef = useRef<HTMLDivElement>(null);
  const platterRef = useRef<HTMLDivElement>(null);
  const swapTimerRef = useRef(0);
  const armTimerRef = useRef(0);

  const [dropOverSculpture, setDropOverSculpture] = useState(false);
  const [armEngaged, setArmEngaged] = useState(true);
  const [swappingDisc, setSwappingDisc] = useState(false);
  const [scratching, setScratching] = useState(false);

  const rotRef = useRef({
    angle: 22,
    velocity: 14,
    dragging: false,
    lastPointerAngle: 0,
    centerX: 0,
    centerY: 0,
  });

  // Smooth rotational physics for the emerging 12" vinyl disc
  useEffect(() => {
    const el = platterRef.current;
    if (!el || ambientPaused || !player.playing) return;
    let inView = false;
    let rafId = 0;
    let lastNow = performance.now();

    const tick = (now: number) => {
      const dt = Math.min(0.05, Math.max(0.001, (now - lastNow) / 1000));
      lastNow = now;
      const r = rotRef.current;

      if (!r.dragging) {
        r.velocity += (34 - r.velocity) * (1 - Math.exp(-3.4 * dt));
        r.angle = (r.angle + r.velocity * dt + 360) % 360;
      }

      el.style.transform = `rotate(${r.angle.toFixed(2)}deg)`;
      rafId = requestAnimationFrame(tick);
    };

    const sync = () => {
      cancelAnimationFrame(rafId);
      if (inView && !document.hidden) {
        lastNow = performance.now();
        rafId = requestAnimationFrame(tick);
      }
    };
    const observer = new IntersectionObserver(([entry]) => {
      inView = entry.isIntersecting;
      sync();
    });
    observer.observe(el);
    document.addEventListener('visibilitychange', sync);
    return () => {
      observer.disconnect();
      document.removeEventListener('visibilitychange', sync);
      cancelAnimationFrame(rafId);
    };
  }, [ambientPaused, player.playing]);

  useEffect(() => {
    return () => {
      window.clearTimeout(swapTimerRef.current);
      window.clearTimeout(armTimerRef.current);
    };
  }, []);

  // Subtle pointer-coupled 3D optical tilt & satin sheen on the LP sculpture
  function handleStagePointerMove(e: React.PointerEvent<HTMLDivElement>) {
    if (ambientPaused || e.pointerType === 'touch' || rotRef.current.dragging) return;
    const el = sculptureRef.current;
    if (!el) return;
    const rect = el.getBoundingClientRect();
    const nx = Math.max(-1, Math.min(1, ((e.clientX - rect.left) / rect.width) * 2 - 1));
    const ny = Math.max(-1, Math.min(1, ((e.clientY - rect.top) / rect.height) * 2 - 1));
    el.style.setProperty('--tilt-y', `${(nx * 5.2).toFixed(2)}deg`);
    el.style.setProperty('--tilt-x', `${(-ny * 4.4).toFixed(2)}deg`);
    el.style.setProperty('--shine-x', `${(50 + nx * 32).toFixed(1)}%`);
    el.style.setProperty('--shine-y', `${(45 + ny * 32).toFixed(1)}%`);
  }

  function handleStagePointerLeave() {
    const el = sculptureRef.current;
    if (!el) return;
    el.style.setProperty('--tilt-y', '0deg');
    el.style.setProperty('--tilt-x', '0deg');
    el.style.setProperty('--shine-x', '34%');
    el.style.setProperty('--shine-y', '24%');
  }

  function pointerAngle(e: React.PointerEvent) {
    const r = rotRef.current;
    return (Math.atan2(e.clientY - r.centerY, e.clientX - r.centerX) * 180) / Math.PI;
  }

  function handlePlatterDown(e: React.PointerEvent<HTMLDivElement>) {
    if (e.button !== 0) return;
    const rect = e.currentTarget.getBoundingClientRect();
    const r = rotRef.current;
    r.centerX = rect.left + rect.width / 2;
    r.centerY = rect.top + rect.height / 2;
    r.lastPointerAngle = pointerAngle(e);
    r.dragging = true;
    setScratching(true);
    e.currentTarget.setPointerCapture(e.pointerId);
  }

  function handlePlatterMove(e: React.PointerEvent<HTMLDivElement>) {
    const r = rotRef.current;
    if (!r.dragging) return;
    const nextAngle = pointerAngle(e);
    let delta = nextAngle - r.lastPointerAngle;
    if (delta > 180) delta -= 360;
    if (delta < -180) delta += 360;
    r.angle = (r.angle + delta + 360) % 360;
    r.velocity = Math.max(-240, Math.min(240, delta * 36));
    r.lastPointerAngle = nextAngle;
    if (platterRef.current) {
      platterRef.current.style.transform = `rotate(${r.angle.toFixed(2)}deg)`;
      platterRef.current.setAttribute('aria-valuenow', String(Math.round(r.angle)));
    }
  }

  function handlePlatterUp() {
    rotRef.current.dragging = false;
    setScratching(false);
  }

  function triggerSleevePick(id: TrackId) {
    if (id === track.id) return;
    onSelectTrack(id);
    if (ambientPaused) return;
    setArmEngaged(false);
    setSwappingDisc(true);
    rotRef.current.velocity = 136;

    window.clearTimeout(swapTimerRef.current);
    window.clearTimeout(armTimerRef.current);
    swapTimerRef.current = window.setTimeout(() => setSwappingDisc(false), 210);
    armTimerRef.current = window.setTimeout(() => setArmEngaged(true), 360);
  }

  const heroShaderMode: GradFlowShaderKind =
    track.id === 'amber'
      ? 'glass'
      : track.id === 'teal'
        ? 'aurora'
        : 'caustics';

  return (
    <section
      id="top"
      tabIndex={-1}
      data-scroll-stage="top"
      data-polarity={track.isLight ? 'light' : 'dark'}
      className="desk-hero"
      aria-labelledby="hero-title"
    >
      {/* Full-bleed velvety WebGL album light field reacting live to cursor & scroll */}
      <div className="desk-hero__atmo" aria-hidden="true">
        {!track.isLight ? (
          <GradFlowCanvas
            mode={heroShaderMode}
            colors={track.shaderColors}
            scale={1.12}
            speed={player.playing ? 0.56 : 0.3}
            noise={0.1}
            intensity={0.76}
            interactive
            scrollReactive
            maxDpr={0.68}
            maxFps={30}
            paused={ambientPaused}
          />
        ) : (
          <div className="desk-hero__daylight" />
        )}
        <span className="desk-hero__atmo-mask" />
      </div>

      <div className="desk-wrap desk-hero__grid">
        {/* Left: Sculptural Editorial Typography & Jewel-Precision Actions */}
        <div className="desk-hero__copy">
          <h1 id="hero-title" className="desk-hero__title">
            {zh ? (
              <>
                <span className="desk-line desk-line--primary"><DisplayText>音乐，</DisplayText></span>
                <span className="desk-line desk-line--accent"><DisplayText>就在任务栏。</DisplayText></span>
              </>
            ) : (
              <>
                <span className="desk-line desk-line--primary">Music, right</span>
                <span className="desk-line desk-line--accent">in your taskbar.</span>
              </>
            )}
          </h1>

          <p className="desk-hero__lede">
            {zh
              ? <>沿用你的播放器，<span className="hero-reading-phrase">看逐字歌词、切歌、调音量。</span><br />换一张唱片，桌面也随封面变色。</>
              : 'Keep your favorite music app. Follow lyrics, skip a track, or adjust the volume from your Windows taskbar. Pick a record to change the light.'}
          </p>

          <div className="desk-hero__actions">
            <a
              className="btn-porcelain"
              href="#download"
            >
              <WindowsIcon />
              <span>{zh ? '下载 Windows 版' : 'Download for Windows'}</span>
            </a>
            <button
              type="button"
              className="btn-glass-quiet"
              data-taskbar-trigger="true"
              aria-expanded={taskbarExpanded}
              aria-controls="live-taskbar-flyout"
              onClick={onToggleTaskbarPlayer}
            >
              <PanelsTopLeft size={16} aria-hidden="true" />
              <span>
                {taskbarExpanded
                  ? zh
                    ? '收起播放器'
                    : 'Close preview'
                  : zh
                    ? '体验播放器'
                    : 'Try the player'}
              </span>
            </button>
          </div>

          <p className="desk-hero__meta">
            {zh ? (
              <>
                <span>{RELEASE.version}</span>
                <span aria-hidden="true">·</span>
                <span>Windows 10 1809+ / 11 x64</span>
                <span aria-hidden="true">·</span>
                <span>开源免费无广告</span>
                <span aria-hidden="true">·</span>
                <span>支持网易云 / QQ 音乐 / Spotify / YouTube 等</span>
              </>
            ) : (
              <>
                <span>{RELEASE.version}</span>
                <span aria-hidden="true">·</span>
                <span>Windows 10 1809+ / 11 x64</span>
                <span aria-hidden="true">·</span>
                <span>Free &amp; Open Source</span>
                <span aria-hidden="true">·</span>
                <span>Zero Ads</span>
              </>
            )}
          </p>
        </div>

        {/* Right: Monumental Gallery LP Jacket + Emerging Spinning 12" Vinyl + Sleek Album Dock */}
        <div
          className="desk-hero__stage"
          onPointerMove={handleStagePointerMove}
          onPointerLeave={handleStagePointerLeave}
        >
          <div
            ref={sculptureRef}
            className={
              'lp-sculpture' +
              (dropOverSculpture ? ' is-drop-target' : '') +
              (swappingDisc ? ' is-swapping' : '') +
              (scratching ? ' is-scratching' : '')
            }
            onDragOver={(e) => {
              if (!e.dataTransfer.types.includes('text/melos-track')) return;
              e.preventDefault();
              setDropOverSculpture(true);
            }}
            onDragLeave={() => setDropOverSculpture(false)}
            onDrop={(e) => {
              e.preventDefault();
              setDropOverSculpture(false);
              onDragTrackState(false);
              const id = e.dataTransfer.getData('text/melos-track') as TrackId;
              if (id) triggerSleevePick(id);
            }}
          >
            {/* Soft album-tinted optical back-bloom */}
            <span className="lp-sculpture__aura" aria-hidden="true" />

            {/* Emerging 12" Spun Black Vinyl Record (scratchable & spinning with inertia) */}
            <div className="lp-disc-tray">
              <div
                ref={platterRef}
                className="lp-disc"
                role="slider"
                tabIndex={0}
                aria-label={zh ? '按住搓动黑胶唱盘' : 'Spin vinyl record'}
                aria-valuemin={0}
                aria-valuemax={360}
                aria-valuenow={Math.round(Math.abs(rotRef.current.angle))}
                onPointerDown={handlePlatterDown}
                onPointerMove={handlePlatterMove}
                onPointerUp={handlePlatterUp}
                onPointerCancel={handlePlatterUp}
                onLostPointerCapture={handlePlatterUp}
                onKeyDown={(e) => {
                  const current = Math.round(rotRef.current.angle);
                  const steps: Record<string, number> = { ArrowRight: current + 15, ArrowUp: current + 15, ArrowLeft: current - 15, ArrowDown: current - 15, Home: 0, End: 360 };
                  if (!(e.key in steps)) return;
                  e.preventDefault();
                  const angle = Math.max(0, Math.min(360, steps[e.key]));
                  rotRef.current.angle = angle;
                  e.currentTarget.style.transform = `rotate(${angle}deg)`;
                  e.currentTarget.setAttribute('aria-valuenow', String(angle));
                }}
              >
                <span className="lp-disc__grooves" aria-hidden="true" />
                <span className="lp-disc__runout" aria-hidden="true" />
                <span className="lp-disc__specular" aria-hidden="true" />
                <span className="lp-disc__label">
                  <img src={track.cover} width={140} height={140} alt="" />
                  <span className="lp-disc__ring" aria-hidden="true" />
                  <span className="lp-disc__spindle" aria-hidden="true" />
                </span>
              </div>

              {/* Precision Machined SVG Gimbal Tonearm tracking the outer groove */}
              <svg
                className={'lp-tonearm' + (armEngaged ? ' is-engaged' : '')}
                viewBox="0 0 92 228"
                fill="none"
                aria-hidden="true"
              >
                <defs>
                  <linearGradient id="melos-arm-metal" x1="0" y1="0" x2="1" y2="0">
                    <stop offset="0%" stopColor="#697383" />
                    <stop offset="46%" stopColor="#f1f5fb" />
                    <stop offset="100%" stopColor="#464d59" />
                  </linearGradient>
                  <radialGradient id="melos-gimbal-cap" cx="38%" cy="32%" r="65%">
                    <stop offset="0%" stopColor="#e5ebf5" />
                    <stop offset="55%" stopColor="#6d7686" />
                    <stop offset="100%" stopColor="#1b1f27" />
                  </radialGradient>
                  <linearGradient id="melos-headshell" x1="0" y1="0" x2="1" y2="1">
                    <stop offset="0%" stopColor="#353b47" />
                    <stop offset="100%" stopColor="#12151c" />
                  </linearGradient>
                </defs>
                <rect x="44" y="6" width="16" height="19" rx="3" fill="url(#melos-arm-metal)" opacity="0.92" />
                <rect x="44" y="13" width="16" height="2" fill="#181c24" opacity="0.6" />
                <circle cx="52" cy="40" r="18" fill="#141820" stroke="rgba(255,255,255,0.22)" strokeWidth="1.2" />
                <circle cx="52" cy="40" r="12.5" fill="url(#melos-gimbal-cap)" />
                <circle cx="52" cy="40" r="4.2" fill="#151820" stroke="rgba(255,255,255,0.3)" strokeWidth="0.8" />
                <path
                  d="M52 50 L52 134 C52 152 46 164 33 178"
                  stroke="rgba(0,0,0,0.45)"
                  strokeWidth="6.5"
                  strokeLinecap="round"
                  transform="translate(2 4)"
                />
                <path
                  d="M52 50 L52 134 C52 152 46 164 33 178"
                  stroke="url(#melos-arm-metal)"
                  strokeWidth="4.2"
                  strokeLinecap="round"
                />
                <g transform="translate(31 178) rotate(36)">
                  <path d="M5 10 L15 14" stroke="url(#melos-arm-metal)" strokeWidth="1.6" strokeLinecap="round" />
                  <rect
                    x="-7"
                    y="-2"
                    width="14"
                    height="30"
                    rx="2.5"
                    fill="url(#melos-headshell)"
                    stroke="rgba(255,255,255,0.22)"
                    strokeWidth="0.9"
                  />
                  <circle cx="0" cy="6" r="1.7" className="turntable-arm-led" />
                </g>
              </svg>
            </div>

            {/* Monumental 12" Museum-Printed LP Gatefold Jacket */}
            <div className="lp-jacket">
              <img
                key={track.id}
                src={track.cover}
                width={320}
                height={320}
                fetchPriority="high"
                alt={`${track.title[locale]} · ${track.artist}`}
              />
              <span className="lp-jacket__spine" aria-hidden="true" />
              <span className="lp-jacket__sheen" aria-hidden="true" />
              <span className="lp-jacket__bevel" aria-hidden="true" />
            </div>

            {/* Soft Studio Desk Floor Reflection */}
            <span className="lp-sculpture__shadow" aria-hidden="true" />
          </div>

          <div className="record-shelf">
            <div className="record-caption">
              <span className="desk-hero__eq" data-playing={player.playing} aria-hidden="true">
                <i /><i /><i />
              </span>
              <div className="record-caption__text">
                <strong>{track.title[locale]}</strong>
                <span>{track.artist}</span>
              </div>
            </div>
            <div
              className="hero-album-rail"
              role="group"
              aria-label={zh ? '选择唱片' : 'Choose a record'}
            >
              {DEMO_TRACKS.map((item) => {
                const active = item.id === track.id;
                return (
                  <button
                    key={item.id}
                    type="button"
                    draggable
                    aria-pressed={active}
                    aria-label={item.title[locale]}
                    title={item.title[locale]}
                    className={'hero-album-chip' + (active ? ' is-active' : '')}
                    onDragStart={(e) => {
                      e.dataTransfer.setData('text/melos-track', item.id);
                      e.dataTransfer.effectAllowed = 'copy';
                      onDragTrackState(true);
                    }}
                    onDragEnd={() => onDragTrackState(false)}
                    onClick={() => triggerSleevePick(item.id)}
                  >
                    <img src={item.cover} width={44} height={44} alt="" />
                  </button>
                );
              })}
            </div>
          </div>
        </div>
      </div>

      {/* Magnetic Next-Chapter Invitation Pull — makes visitors want to glide straight into Act 2 */}
      <a className="hero-next-cue" href="#taskbar">
        <span className="hero-next-cue__track" aria-hidden="true">
          <i />
        </span>
        <span className="hero-next-cue__text">
          {zh ? '探索任务栏' : 'Explore the taskbar'}
        </span>
      </a>
    </section>
  );
}
