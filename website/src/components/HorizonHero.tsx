import { useEffect, useRef, useState } from 'react';
import { ChevronDown, Pause, Play } from 'lucide-react';
import { scrollChoreographer } from '../motion/scrollChoreographer';
import { connectDesktop } from '../motion/desktopTransition';
import { HorizonBackdrop } from '../motion/LakeScene';
import type { Locale } from '../data/content';
import { MELOS_RELEASES_URL, RELEASE } from '../data/release';
import { WindowsIcon } from './Icons';
import { MelosCapsule } from './MelosCapsule';
import { LivingPlayerCard } from './LivingPlayerCard';
import type { PreviewPlayer } from './usePreviewPlayer';

interface HeroProps {
  locale: Locale;
  player: PreviewPlayer;
  ambientPaused: boolean;
}

function ListenBar({ locale, player, ambientPaused }: HeroProps) {
  const zh = locale === 'zh';
  const [open, setOpen] = useState(false);
  const listen = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!open) return;
    if (listen.current?.querySelector('.native-open:focus-visible')) {
      listen.current.querySelector<HTMLElement>('.melos-play-orb, .living-card__source-tag')?.focus({ preventScroll: true });
    }
    const close = (event: PointerEvent | FocusEvent) => {
      if (!listen.current?.contains(event.target as Node)) setOpen(false);
    };
    document.addEventListener('pointerdown', close);
    document.addEventListener('focusin', close);
    const openedAt = window.scrollY;
    const unsubscribe = scrollChoreographer.subscribe(() => {
      if (Math.abs(window.scrollY - openedAt) > 64) setOpen(false);
    });
    return () => {
      unsubscribe();
      document.removeEventListener('pointerdown', close);
      document.removeEventListener('focusin', close);
    };
  }, [open]);
  return (
    <div ref={listen} className="listen" data-expanded={open} role="group" aria-label={zh ? '试听 Melos' : 'Try Melos'}
      onKeyDown={(e) => {
        if (e.key === 'Escape' && open) {
          e.preventDefault();
          setOpen(false);
          e.currentTarget.querySelector<HTMLButtonElement>('.native-open')?.focus({ preventScroll: true });
        }
      }}>
      <div id="listen-card" hidden={!open}>
        {open && <LivingPlayerCard locale={locale} player={player} ambientPaused={ambientPaused} />}
      </div>
      <MelosCapsule locale={locale} player={player} ambientPaused={ambientPaused}
        panel="listen-card" expanded={open} onExpand={() => setOpen(!open)} />
      {player.error && !open && <p role="status">{zh ? '试听加载失败，点播放重试。' : 'Preview unavailable. Press play to retry.'}</p>}
    </div>
  );
}

export function HorizonHero(props: HeroProps & { onToggleAmbient: () => void; reducedMotion: boolean }) {
  const { locale, player, ambientPaused, onToggleAmbient, reducedMotion } = props;
  const zh = locale === 'zh';
  const { track } = player;
  useEffect(() => {
    if (!ambientPaused) return connectDesktop();
  }, [ambientPaused]);
  return (
    <section id="top" data-scroll-stage="top" tabIndex={-1} aria-labelledby="hero-title"
      className="horizon" data-track={track.id}>
      <div className="horizon-view" aria-hidden="true">
        <div className="horizon-media"><HorizonBackdrop paused={ambientPaused} /></div>
      </div>
      <div className="horizon-copy">
        <h1 id="hero-title">{zh ? '把音乐放进任务栏' : 'Music in your taskbar'}</h1>
        <p>{zh ? <><span>看歌词、切歌、调音量，</span><span>都不用切换窗口。</span></> : 'Follow lyrics, skip tracks and adjust volume without switching windows.'}</p>
        <a className="horizon-download" href="#download">
          <WindowsIcon />
          {zh ? '下载 Windows 版' : 'Download for Windows'}
        </a>
        <div className="horizon-version">
          <a href={MELOS_RELEASES_URL} target="_blank" rel="noreferrer"
            title={zh ? '查看版本说明' : 'View release notes'}>{RELEASE.version}</a>
          <span>Windows 10 / 11</span>
          <span>{zh ? '免费开源' : 'Free & open source'}</span>
        </div>
      </div>
      <ListenBar {...props} />
      <a href="#taskbar" className="horizon-next">
        <span>{zh ? '探索功能' : 'Explore features'}</span>
        <ChevronDown size={19} strokeWidth={1.6} aria-hidden="true" />
      </a>
      {!reducedMotion && (
        <button type="button" className="horizon-motion" onClick={onToggleAmbient}
          aria-label={ambientPaused ? (zh ? '开启背景动效' : 'Resume background motion') : (zh ? '暂停背景动效' : 'Pause background motion')}>
          {ambientPaused ? <Play size={15} fill="currentColor" /> : <Pause size={15} fill="currentColor" />}
        </button>
      )}
    </section>
  );
}
