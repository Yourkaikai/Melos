import { useCallback, useEffect, useRef, useState, type CSSProperties } from 'react';
import { ArchitectureSection } from './components/ArchitectureSection';
import { CommunityFooter } from './components/CommunityFooter';
import { CraftSection } from './components/CraftSection';
import { DownloadSection } from './components/DownloadSection';
import { Header } from './components/Header';
import { LyricsSection } from './components/LyricsSection';
import { PersistentTaskbar } from './components/PersistentTaskbar';
import { TaskbarSection } from './components/TaskbarSection';
import { usePreviewPlayer } from './components/usePreviewPlayer';
import { VinylDeskHero } from './components/VinylDeskHero';
import { type Locale } from './data/content';
import { scrollChoreographer } from './motion/scrollChoreographer';

export function App() {
  const [locale, setLocale] = useState<Locale>(() => {
    try {
      return localStorage.getItem('melos-language') === 'en' ? 'en' : 'zh';
    } catch {
      return 'zh';
    }
  });
  const [manuallyPaused, setManuallyPaused] = useState(false);
  const [reducedMotion, setReducedMotion] = useState(false);
  const [taskbarExpanded, setTaskbarExpanded] = useState(false);
  const [draggingTrack, setDraggingTrack] = useState(false);
  const sponsorTriggerRef = useRef<((tab?: 'melos' | 'upstream') => void) | null>(null);

  const ambientPaused = manuallyPaused || reducedMotion;
  const player = usePreviewPlayer();

  useEffect(() => {
    const preference = window.matchMedia('(prefers-reduced-motion: reduce)');
    const sync = () => setReducedMotion(preference.matches);
    sync();
    preference.addEventListener('change', sync);
    try {
      setManuallyPaused(localStorage.getItem('melos-motion') === 'paused');
    } catch {
      /* Optional storage. */
    }
    return () => {
      preference.removeEventListener('change', sync);
    };
  }, []);

  function toggleAmbient() {
    const next = !manuallyPaused;
    setManuallyPaused(next);
    try {
      localStorage.setItem('melos-motion', next ? 'paused' : 'on');
    } catch {
      /* Optional storage. */
    }
  }

  const openSponsor = useCallback(() => {
    sponsorTriggerRef.current?.('melos');
  }, []);

  useEffect(() => {
    scrollChoreographer.init();
    return () => scrollChoreographer.destroy();
  }, []);

  useEffect(() => {
    document.documentElement.lang = locale === 'zh' ? 'zh-CN' : 'en';
    document.title =
      locale === 'zh'
        ? 'Melos · 把桌面的空白，留给一直陪着你的歌'
        : 'Melos · Music in your Windows taskbar';
    try {
      localStorage.setItem('melos-language', locale);
    } catch {
      /* Storage is optional. */
    }
  }, [locale]);

  useEffect(() => {
    const target = document.getElementById(window.location.hash.slice(1));
    if (!target) return;
    const frame = requestAnimationFrame(() => target.scrollIntoView({ behavior: 'instant' }));
    return () => cancelAnimationFrame(frame);
  }, []);

  const { track } = player;
  const isLight = Boolean(track.isLight);
  const siteAtmosphere = {
    '--site-album': track.palette,
    '--site-album-deep': track.paletteDeep,
    '--site-accent': track.highlight,
    '--site-glow': track.glow,
    '--site-reflection': track.shaderColors[2],
  } as CSSProperties;

  return (
    <div
      className={'melos-shell' + (isLight ? ' melos-shell--alabaster' : '')}
      data-site-polarity={isLight ? 'light' : 'dark'}
      data-motion={ambientPaused ? 'still' : 'on'}
      style={siteAtmosphere}
    >
      <a className="skip-navigation" href="#main">
        {locale === 'zh' ? '跳到正文' : 'Skip to content'}
      </a>

      <Header
        locale={locale}
        isLightSurface={isLight}
        onToggleLocale={() => setLocale(locale === 'zh' ? 'en' : 'zh')}
        onOpenSponsor={openSponsor}
      />

      <main id="main" tabIndex={-1}>
        <VinylDeskHero
          locale={locale}
          player={player}
          ambientPaused={ambientPaused}
          taskbarExpanded={taskbarExpanded}
          onSelectTrack={player.select}
          onDragTrackState={setDraggingTrack}
          onToggleTaskbarPlayer={() => setTaskbarExpanded((v) => !v)}
        />
        <TaskbarSection locale={locale} player={player} ambientPaused={ambientPaused} />
        <CraftSection
          player={player}
          locale={locale}
          ambientPaused={ambientPaused}
          taskbarExpanded={taskbarExpanded}
          onSelectTrack={player.select}
          onToggleTaskbarPlayer={() => setTaskbarExpanded((v) => !v)}
        />
        <LyricsSection locale={locale} ambientPaused={ambientPaused} />
        <ArchitectureSection locale={locale} />
        <DownloadSection locale={locale} onOpenSponsor={openSponsor} />
      </main>

      <CommunityFooter locale={locale} sponsorTriggerRef={sponsorTriggerRef} />

      {/* Persistent Genuine Windows 11 + Melos Taskbar anchored at viewport bottom */}
      <PersistentTaskbar
        locale={locale}
        player={player}
        expanded={taskbarExpanded}
        onToggleExpanded={() => setTaskbarExpanded((v) => !v)}
        onCloseExpanded={() => setTaskbarExpanded(false)}
        ambientPaused={ambientPaused}
        reducedMotion={reducedMotion}
        onToggleAmbient={toggleAmbient}
        dragHover={draggingTrack}
        onDropTrack={player.select}
      />

      <audio ref={player.audio} preload="none" loop={player.repeat} />
    </div>
  );
}

export default App;
