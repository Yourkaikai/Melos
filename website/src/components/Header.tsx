import { useEffect, useRef, useState } from 'react';
import { ArrowDown, Heart, Menu, X } from 'lucide-react';
import type { Locale } from '../data/content';
import { MELOS_REPO_URL } from '../data/release';
import { scrollChoreographer } from '../motion/scrollChoreographer';
import { GitHubIcon } from './Icons';

interface HeaderProps {
  locale: Locale;
  isLightSurface: boolean;
  onToggleLocale: () => void;
  onOpenSponsor: () => void;
}

/**
 * Site navigation and mobile disclosure.
 */
export function Header({ locale, isLightSurface, onToggleLocale, onOpenSponsor }: HeaderProps) {
  const zh = locale === 'zh';
  const [open, setOpen] = useState(false);
  const [scrolled, setScrolled] = useState(false);
  const [surface, setSurface] = useState('top');
  const [activeId, setActiveId] = useState('top');
  const trigger = useRef<HTMLButtonElement>(null);
  const header = useRef<HTMLElement>(null);
  const navigation = useRef<HTMLElement>(null);

  useEffect(() => {
    return scrollChoreographer.subscribe((state) => {
      setScrolled(state.scrollY > 36);
      setSurface(state.headerChapter);
      setActiveId((prev) => (prev === state.activeChapter ? prev : state.activeChapter));
    });
  }, []);

  const navChapter = activeId === 'water-studio' ? 'taskbar' : activeId;

  useEffect(() => {
    if (!open) return;
    navigation.current?.querySelector('a')?.focus({ preventScroll: true });

    function onEscape(event: KeyboardEvent) {
      if (event.key === 'Escape' && !event.defaultPrevented && !document.querySelector('dialog[open]')) {
        setOpen(false);
        trigger.current?.focus({ preventScroll: true });
      }
    }
    const small = matchMedia('(max-width: 900px)');
    const close = () => setOpen(false);
    small.addEventListener('change', close);
    document.addEventListener('focusin', onOutside);
    window.addEventListener('blur', close);
    function onOutside(event: Event) {
      if (!header.current?.contains(event.target as Node)) setOpen(false);
    }

    document.addEventListener('keydown', onEscape);
    document.addEventListener('pointerdown', onOutside);
    return () => {
      small.removeEventListener('change', close);
      window.removeEventListener('blur', close);
      document.removeEventListener('focusin', onOutside);
      document.removeEventListener('keydown', onEscape);
      document.removeEventListener('pointerdown', onOutside);
    };
  }, [open]);

  const night = ((surface === 'water-studio' || surface === 'craft') && !isLightSurface) ||
    surface === 'lyrics' || surface === 'architecture';
  const links = [
    ['taskbar', zh ? '任务栏' : 'Taskbar'],
    ['craft', zh ? '专辑卡片' : 'Album card'],
    ['lyrics', zh ? '专注歌词' : 'Lyrics'],
    ['architecture', zh ? '支持的播放器' : 'Players'],
    ['faq', zh ? '常见问题' : 'FAQ'],
  ] as const;

  return (
    <header
      ref={header}
      className={
        'topbar' +
        (scrolled ? ' topbar--scrolled' : '') +
        (surface === 'top' ? ' topbar--intro' : '') +
        (night ? ' topbar--night' : isLightSurface ? ' topbar--light' : '')
      }
    >
      <div className="desk-wrap topbar__inner">
        <a
          className="brand-mark"
          href="#top"
          onClick={() => setOpen(false)}
          aria-label={zh ? 'Melos 首页' : 'Melos home'}
        >
          <span className="brand-symbol" aria-hidden="true" />
          <span>Melos</span>
        </a>

        <nav
          ref={navigation}
          id="site-navigation"
          aria-label={zh ? '主导航' : 'Main navigation'}
          className={'topbar__nav' + (open ? ' is-open' : '')}
        >
          {links.map(([id, label]) => (
            <a
              key={id}
              href={`#${id}`}
              className={navChapter === id ? 'is-active' : undefined}
              aria-current={navChapter === id ? 'location' : undefined}
              onClick={() => setOpen(false)}
            >
              {label}
            </a>
          ))}
          <div className="topbar__menu-extras">
            <button
              type="button"
              aria-haspopup="dialog"
              aria-controls="sponsor-dialog"
              onClick={() => {
                setOpen(false);
                trigger.current?.focus({ preventScroll: true });
                onOpenSponsor();
              }}
            >
              <Heart size={15} aria-hidden="true" />
              {zh ? '支持 Melos' : 'Support Melos'}
            </button>
            <a href={MELOS_REPO_URL} target="_blank" rel="noreferrer">
              <GitHubIcon className="repo-icon" />
              {zh ? 'GitHub 仓库' : 'GitHub Repository'}
            </a>
          </div>
        </nav>

        <div className="topbar__right">
          <button
            type="button"
            className="topbar__ghost"
            onClick={() => {
              onToggleLocale();
              setOpen(false);
            }}
            aria-label={zh ? 'Switch to English' : '切换为简体中文'}
          >
            {zh ? 'EN' : '中文'}
          </button>
          <a
            className="topbar__ghost topbar__repo"
            href={MELOS_REPO_URL}
            aria-label={zh ? 'Melos GitHub 开源仓库' : 'Melos on GitHub'}
            title={zh ? 'Melos GitHub 开源仓库' : 'Melos on GitHub'}
            target="_blank"
            rel="noreferrer"
          >
            <GitHubIcon className="repo-icon" />
          </a>
          <button
            type="button"
            className="topbar__sponsor"
            aria-label={zh ? '支持 Melos' : 'Support Melos'}
            aria-haspopup="dialog"
            aria-controls="sponsor-dialog"
            onClick={() => {
              setOpen(false);
              onOpenSponsor();
            }}
          >
            <Heart size={16} aria-hidden="true" />
            <span>{zh ? '支持' : 'Support'}</span>
          </button>
          <a
            className="topbar__dl"
            href="#download"
            onClick={() => setOpen(false)}
          >
            <span>{zh ? '下载' : 'Download'}</span>
            <ArrowDown size={13} aria-hidden="true" />
          </a>
          <button
            type="button"
            ref={trigger}
            className="topbar__toggle"
            aria-label={zh ? '导航菜单' : 'Navigation menu'}
            aria-expanded={open}
            aria-controls="site-navigation"
            onClick={() => setOpen((value) => !value)}
          >
            {open ? <X size={18} /> : <Menu size={18} />}
          </button>
        </div>
      </div>
    </header>
  );
}
