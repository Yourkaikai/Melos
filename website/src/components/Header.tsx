import { useEffect, useRef, useState } from 'react';
import { ArrowDown, Heart, Menu, X } from 'lucide-react';
import type { Locale } from '../data/content';
import { UPSTREAM_AF_REPO_URL } from '../data/release';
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
  const [activeId, setActiveId] = useState('top');
  const trigger = useRef<HTMLButtonElement>(null);
  const header = useRef<HTMLElement>(null);
  const navigation = useRef<HTMLElement>(null);

  useEffect(() => {
    return scrollChoreographer.subscribe((state) => {
      setScrolled(state.scrollY > 36);
      setActiveId((prev) => (prev === state.activeChapter ? prev : state.activeChapter));
    });
  }, []);

  const navChapter = activeId === 'water-studio' ? 'taskbar' : activeId;

  useEffect(() => {
    if (!open) return;
    navigation.current?.querySelector('a')?.focus();

    function onEscape(event: KeyboardEvent) {
      if (event.key === 'Escape') {
        setOpen(false);
        trigger.current?.focus();
      }
    }
    function onOutside(event: PointerEvent) {
      if (!header.current?.contains(event.target as Node)) setOpen(false);
    }

    document.addEventListener('keydown', onEscape);
    document.addEventListener('pointerdown', onOutside);
    return () => {
      document.removeEventListener('keydown', onEscape);
      document.removeEventListener('pointerdown', onOutside);
    };
  }, [open]);

  const links = [
    ['taskbar', zh ? '任务栏' : 'Taskbar'],
    ['craft', zh ? '专辑光场' : 'Color Field'],
    ['lyrics', zh ? '专注歌词' : 'Lyrics'],
    ['architecture', zh ? '技术规格' : 'Specs'],
  ] as const;

  return (
    <header
      ref={header}
      className={
        'topbar' +
        (scrolled ? ' topbar--scrolled' : '') +
        (isLightSurface ? ' topbar--light' : '')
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
            <a href={UPSTREAM_AF_REPO_URL} target="_blank" rel="noreferrer">
              <GitHubIcon className="repo-icon" />
              {zh ? '上游项目' : 'Upstream project'}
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
            href={UPSTREAM_AF_REPO_URL}
            aria-label={zh ? '上游 AF Media Bar GitHub 仓库' : 'Upstream AF Media Bar on GitHub'}
            title={zh ? '上游项目 AF Media Bar' : 'Upstream project · AF Media Bar'}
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
            <Heart size={13} aria-hidden="true" />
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
