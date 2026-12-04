import { useEffect, useLayoutEffect, useRef, useState, type CSSProperties } from 'react';
import { Pause, Play } from 'lucide-react';
import { demoLyricIndex, SITE_COPY, type Locale, type TrackId } from '../data/content';
import { scrollChoreographer } from '../motion/scrollChoreographer';
import { NextTrackIcon, PauseGlyph, PlayGlyph, PrevTrackIcon, WindowsColorStartIcon } from './Icons';
import { LivingPlayerCard } from './LivingPlayerCard';
import type { PreviewPlayer } from './usePreviewPlayer';

interface PersistentTaskbarProps {
  locale: Locale;
  player: PreviewPlayer;
  expanded: boolean;
  onToggleExpanded: () => void;
  onCloseExpanded: () => void;
  ambientPaused: boolean;
  reducedMotion: boolean;
  onToggleAmbient: () => void;
  dragHover: boolean;
  onDropTrack: (id: TrackId) => void;
}

export function PersistentTaskbar({
  locale,
  player,
  expanded,
  onToggleExpanded,
  onCloseExpanded,
  ambientPaused,
  reducedMotion,
  onToggleAmbient,
  dragHover,
  onDropTrack,
}: PersistentTaskbarProps) {
  const zh = locale === 'zh';
  const { track, playing } = player;
  const [startOpen, setStartOpen] = useState(false);
  const [dropActive, setDropActive] = useState(false);
  const [activeChapter, setActiveChapter] = useState('top');
  const scrollLine = useRef<HTMLElement>(null);
  const flyoutVisited = useRef(false);
  const dockRef = useRef<HTMLDivElement>(null);
  const flyoutRef = useRef<HTMLDivElement>(null);
  const flyoutTrigger = useRef<HTMLButtonElement>(null);
  const capsuleTrigger = useRef<HTMLButtonElement>(null);
  const startMenuRef = useRef<HTMLDivElement>(null);
  const startTrigger = useRef<HTMLButtonElement>(null);
  const lineIndex = demoLyricIndex(track, player.position);
  const activeText =
    track.lyrics.length > 0
      ? track.lyrics[lineIndex]?.[locale] ?? `${track.title[locale]} · ${track.artist}`
      : `${track.title[locale]} · ${track.artist}`;
  const playbackRatio =
    track.duration > 0 ? Math.min(1, Math.max(0, player.position / track.duration)) : 0;
  const chapters = SITE_COPY[locale].chapters;

  useEffect(() => {
    return scrollChoreographer.subscribe((state) => {
      setActiveChapter((current) => current === state.activeChapter ? current : state.activeChapter);
      if (scrollLine.current) scrollLine.current.style.transform = `scaleX(${state.progress})`;
    });
  }, []);

  useLayoutEffect(() => {
    if (!expanded) return;
    flyoutVisited.current = true;
    const active = document.activeElement;
    flyoutTrigger.current =
      active instanceof HTMLButtonElement && active.matches('[data-taskbar-trigger="true"]')
        ? active
        : capsuleTrigger.current;
    setStartOpen(false);
    flyoutRef.current?.querySelector<HTMLElement>('.melos-play-orb, .living-card__source-tag')?.focus({ preventScroll: true });
  }, [expanded]);

  useLayoutEffect(() => {
    if (startOpen) startMenuRef.current?.querySelector('a')?.focus({ preventScroll: true });
  }, [startOpen]);

  // Close popups on outside click or Escape
  useEffect(() => {
    if (!expanded && !startOpen) return;
    function onPointerDown(e: PointerEvent) {
      const target = e.target as HTMLElement | null;
      if (target?.closest('[data-taskbar-trigger="true"]')) {
        if (startOpen) setStartOpen(false);
        return;
      }
      if (!dockRef.current?.contains(target)) {
        if (expanded) onCloseExpanded();
        if (startOpen) setStartOpen(false);
      }
    }
    function onKeyDown(e: KeyboardEvent) {
      if (e.key !== 'Escape' || e.defaultPrevented || document.querySelector('dialog[open]')) return;
      if (expanded) {
        if (flyoutRef.current?.contains(document.activeElement)) {
          flyoutTrigger.current?.focus({ preventScroll: true });
        }
        onCloseExpanded();
      }
      if (startOpen) {
        if (startMenuRef.current?.contains(document.activeElement)) {
          startTrigger.current?.focus({ preventScroll: true });
        }
        setStartOpen(false);
      }
    }
    document.addEventListener('pointerdown', onPointerDown);
    document.addEventListener('keydown', onKeyDown);
    return () => {
      document.removeEventListener('pointerdown', onPointerDown);
      document.removeEventListener('keydown', onKeyDown);
    };
  }, [expanded, startOpen, onCloseExpanded]);

  const styleVars = {
    '--tb-album': track.palette,
    '--tb-deep': track.paletteDeep,
    '--tb-ink': track.isLight ? '#222428' : '#f5f7fb',
    '--tb-light': track.highlight,
    '--tb-glow': track.glow,
    '--playback': playbackRatio.toFixed(4),
  } as CSSProperties;

  const playLabel = player.buffering
    ? (zh ? '取消缓冲' : 'Cancel buffering')
    : playing ? (zh ? '暂停' : 'Pause') : zh ? '播放' : 'Play';
  const motionLabel = ambientPaused
    ? (zh ? '恢复背景动效' : 'Resume motion')
    : (zh ? '暂停背景动效' : 'Pause motion');

  return (
    <div
      ref={dockRef}
      style={styleVars}
      className={
        'win-dock' +
        (track.isLight ? ' win-dock--light' : '') +
        (dragHover || dropActive ? ' win-dock--drop-ready' : '')
      }
      onDragOver={(e) => {
        if (!e.dataTransfer.types.includes('text/melos-track')) return;
        e.preventDefault();
        setDropActive(true);
      }}
      onDragLeave={() => setDropActive(false)}
      onDrop={(e) => {
        e.preventDefault();
        setDropActive(false);
        const id = e.dataTransfer.getData('text/melos-track') as TrackId;
        if (id) onDropTrack(id);
      }}
    >
      {/* Spring-rising 1:1 Melos Expanded Player right out of the Taskbar */}
      <div
        ref={flyoutRef}
        id="live-taskbar-flyout"
        className={'win-dock__flyout' + (expanded ? ' is-open' : '')}
        aria-hidden={!expanded}
        inert={!expanded}
      >
        {(expanded || flyoutVisited.current) && (
          <LivingPlayerCard
            player={player}
            locale={locale}
            ambientPaused={ambientPaused || !expanded}
          />
        )}
      </div>

      {/* Start Quick Launcher Popup */}
      {startOpen && (
        <div
          ref={startMenuRef}
          id="live-taskbar-start-menu"
          className="win-dock__start-menu"
          role="region"
          aria-label={zh ? '快速跳转章节' : 'Quick jump chapters'}
        >
          <div className="win-dock__start-head">
            <strong>Melos</strong>
            <span>{zh ? '章节快速跳转' : 'Jump to act'}</span>
          </div>
          <nav className="win-dock__start-grid">
            {chapters.map((c) => (
              <a
                key={c.id}
                href={`#${c.id}`}
                className={activeChapter === c.id ? 'is-active' : undefined}
                aria-current={activeChapter === c.id ? 'location' : undefined}
                onClick={() => setStartOpen(false)}
              >
                {c.label}
              </a>
            ))}
          </nav>
        </div>
      )}

      {/* Subtle Scroll Filament along top edge of the Windows Taskbar */}
      <span className="win-dock__scroll-line" aria-hidden="true">
        <i ref={scrollLine} />
      </span>

      {/* Real Translucent Windows 11 Taskbar Surface */}
      <div className="win-dock__bar">
        {/* Chapter launcher */}
        <div className="win-dock__left">
          <button
            ref={startTrigger}
            type="button"
            className={'win-dock__sys-btn' + (startOpen ? ' is-active' : '')}
            aria-label={zh ? '打开快速导航菜单' : 'Open quick jump menu'}
            aria-expanded={startOpen}
            aria-controls={startOpen ? 'live-taskbar-start-menu' : undefined}
            onClick={() => {
              setStartOpen((v) => !v);
              if (expanded) onCloseExpanded();
            }}
          >
            <WindowsColorStartIcon />
          </button>
        </div>

        {/* Center: 1:1 AUTHENTIC MELOS TASKBAR CAPSULE (Matches real TaskBarMediaControl.xaml!) */}
        <div
          className={
            'win-capsule' +
            (track.isLight ? ' win-capsule--light' : '') +
            (playing && !ambientPaused ? ' win-capsule--alive' : '') +
            (expanded ? ' win-capsule--expanded' : '')
          }
        >
          {/* Localized left-cap concentric CapsuleRimLight halo */}
          <span className="win-capsule__rim-halo" aria-hidden="true" />

          {/* Hover top pull-handle (exact TaskbarFullPanelHandle) */}
          <span className="win-capsule__handle" aria-hidden="true" />

          <div className="win-capsule__stage">
            <button
              ref={capsuleTrigger}
              type="button"
              className="win-capsule__main"
              data-taskbar-trigger="true"
              aria-expanded={expanded}
              aria-label={zh
                ? `${expanded ? '收起' : '展开'}播放器 · ${track.title.zh}`
                : `${expanded ? 'Close' : 'Open'} player · ${track.title.en}`}
              aria-controls="live-taskbar-flyout"
              onClick={() => {
                setStartOpen(false);
                onToggleExpanded();
              }}
            >
              <span className={'win-capsule__disc' + (playing && !ambientPaused ? ' is-spinning' : '')}>
                <img src={track.cover} width={30} height={30} alt="" />
                <span className="win-capsule__disc-shine" aria-hidden="true" />
              </span>
              <span className="win-capsule__copy">
                {dropActive || dragHover ? (
                  <span className="win-capsule__drop-cue">
                    {zh ? '松手将唱片放入任务栏…' : 'Drop sleeve into taskbar…'}
                  </span>
                ) : (
                  <span className="win-capsule__lyric">
                    {player.error ? (zh ? '试听加载失败，点播放重试' : 'Preview failed. Press Play to retry.') : activeText}
                  </span>
                )}
              </span>
            </button>

            {/* 4 low-profile album-tinted spectrum bars right beside transport */}
            <span className="win-capsule__eq" aria-hidden="true">
              <i />
              <i />
              <i />
              <i />
            </span>

            {/* Frameless Hi-Fi Transport (Prev / Play-Pause / Next — zero divider, zero arrow!) */}
            <div className="win-capsule__controls">
              <button
                type="button"
                className="win-capsule__act win-capsule__act--sub"
                onClick={() => player.step(-1)}
                aria-label={zh ? '上一首' : 'Previous track'}
              >
                <PrevTrackIcon />
              </button>
              {!track.source && (
                <button
                  type="button"
                  className="win-capsule__act win-capsule__act--play"
                  onClick={player.toggle}
                  aria-label={playLabel}
                >
                  {playing || player.buffering ? <PauseGlyph /> : <PlayGlyph />}
                </button>
              )}
              <button
                type="button"
                className="win-capsule__act win-capsule__act--sub"
                onClick={() => player.step(1)}
                aria-label={zh ? '下一首' : 'Next track'}
              >
                <NextTrackIcon />
              </button>
            </div>

            {/* Full-span 2px luminous liquid bottom progress rail (exact TaskbarRestProgress!) */}
            {!track.source && (
              <span className="win-capsule__rail-track" aria-hidden="true">
                <span className="win-capsule__rail-fill" />
              </span>
            )}
          </div>

        </div>

        {/* Ambient motion control */}
        {!reducedMotion && (
          <div className="win-dock__right">
            <button
              type="button"
              className="win-dock__tray-btn"
              onClick={onToggleAmbient}
              aria-label={motionLabel}
              title={motionLabel}
            >
              {ambientPaused ? <Play size={12} aria-hidden="true" /> : <Pause size={12} aria-hidden="true" />}
            </button>
          </div>
        )}
      </div>
    </div>
  );
}
