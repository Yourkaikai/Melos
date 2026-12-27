import { useEffect, useLayoutEffect, useRef, useState, type CSSProperties } from 'react';
import { Pause, Play } from 'lucide-react';
import { SITE_COPY, type Locale, type TrackId } from '../data/content';
import { scrollChoreographer } from '../motion/scrollChoreographer';
import { MelosCapsule } from './MelosCapsule';
import { WindowsColorStartIcon } from './Icons';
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
  const { track } = player;
  const [startOpen, setStartOpen] = useState(false);
  const [dropActive, setDropActive] = useState(false);
  const [surface, setSurface] = useState('top');
  const [activeChapter, setActiveChapter] = useState('top');
  const scrollLine = useRef<HTMLElement>(null);
  const flyoutVisited = useRef(false);
  const dockRef = useRef<HTMLDivElement>(null);
  const flyoutRef = useRef<HTMLDivElement>(null);
  const flyoutTrigger = useRef<HTMLButtonElement>(null);
  const capsuleTrigger = useRef<HTMLButtonElement>(null);
  const startMenuRef = useRef<HTMLDivElement>(null);
  const startTrigger = useRef<HTMLButtonElement>(null);
  const chapters = SITE_COPY[locale].chapters;

  useEffect(() => {
    return scrollChoreographer.subscribe((state) => {
      const chapter = state.activeChapter;
      setSurface(state.dockChapter);
      setActiveChapter(chapter === 'water-studio' ? 'taskbar' : chapter === 'faq' ? 'download' : chapter);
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
    function onPointerDown(e: PointerEvent | FocusEvent) {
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
    document.addEventListener('focusin', onPointerDown);
    document.addEventListener('keydown', onKeyDown);
    return () => {
      document.removeEventListener('pointerdown', onPointerDown);
      document.removeEventListener('focusin', onPointerDown);
      document.removeEventListener('keydown', onKeyDown);
    };
  }, [expanded, startOpen, onCloseExpanded]);

  const hidden = !dragHover && (surface === 'top' || surface === 'taskbar' || surface === 'water-studio');
  useLayoutEffect(() => {
    if (!hidden) return;
    if (expanded) onCloseExpanded();
    if (startOpen) setStartOpen(false);
  }, [hidden, expanded, startOpen, onCloseExpanded]);

  const styleVars = {
    '--tb-album': track.palette,
    '--tb-deep': track.paletteDeep,
    '--tb-ink': track.isLight ? '#222428' : '#f5f7fb',
    '--tb-light': track.highlight,
    '--tb-glow': track.glow,
  } as CSSProperties;

  const motionLabel = ambientPaused
    ? (zh ? '恢复背景动效' : 'Resume motion')
    : (zh ? '暂停背景动效' : 'Pause motion');

  return (
    <div
      ref={dockRef}
      hidden={hidden}
      style={styleVars}
      className={
        'win-dock' +
        (track.isLight ? ' win-dock--light' : '') +
        (surface !== 'download' && surface !== 'faq' ? ' win-dock--night' : '') +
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

        <div className="dock-player">
          <MelosCapsule locale={locale} player={player} trigger={capsuleTrigger}
            expanded={expanded} panel="live-taskbar-flyout" ambientPaused={ambientPaused}
            onExpand={() => { setStartOpen(false); onToggleExpanded(); }} />
          {(dragHover || dropActive || player.error) && (
            <span className="dock-note" data-error={!!player.error} role="status">
              {player.error ? (zh ? '试听加载失败，点播放重试。' : 'Preview failed. Press Play to retry.')
                : (zh ? '松手放入任务栏' : 'Drop into the taskbar')}
            </span>
          )}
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
