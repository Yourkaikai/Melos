import { useEffect, useRef, useState, type CSSProperties } from 'react';
import {
  Code2,
  Compass,
  FileText,
  GripVertical,
  MessageSquare,
  Minus,
  MoveHorizontal,
  Plus,
  Search,
  Terminal,
  Volume2,
  VolumeX,
} from 'lucide-react';
import { demoLyricIndex, SITE_COPY, type Locale } from '../data/content';
import { NextTrackIcon, PauseGlyph, PlayGlyph, PrevTrackIcon, WindowsColorStartIcon } from './Icons';
import { SegmentedControl } from './SegmentedControl';
import { DisplayText } from './DisplayText';
import { WaterOpticsVolume } from './WaterOpticsVolume';
import type { PreviewPlayer } from './usePreviewPlayer';

interface TaskbarSectionProps {
  locale: Locale;
  player: PreviewPlayer;
  ambientPaused?: boolean;
}

type PresetWidth = 360 | 135 | 88 | 36;
const AUTO_WIDTH_CYCLE: PresetWidth[] = [360, 135, 88, 36];

function closestPreset(width: number): PresetWidth {
  if (width >= 220) return 360;
  if (width >= 112) return 135;
  if (width >= 62) return 88;
  return 36;
}

/**
 * ACT 2 — Zero-Box Physical Manipulation Playground:
 * 2A) Full-Width Squeezable Taskbar Edge: 1:1 Melos capsule physically compresses across
 *     360 -> 135 -> 88 -> 36 DIP matching real `TaskBarMediaControl.xaml`.
 * 2B) 250% Macro Blown-Glass Water-Optics Studio: unmistakable mouse-wheel cue on desktop,
 *     touch-first horizontal swipe + quick-pour buttons on mobile/touch devices.
 */
export function TaskbarSection({ locale, player, ambientPaused = false }: TaskbarSectionProps) {
  const zh = locale === 'zh';
  const copy = SITE_COPY[locale].taskbar;
  const sectionRef = useRef<HTMLElement>(null);
  const slotRef = useRef<HTMLDivElement>(null);
  const dragOrigin = useRef({ x: 0, width: 360, unitsPerPixel: 1 });

  const [capsuleWidth, setCapsuleWidth] = useState(360);
  const [autoWidth, setAutoWidth] = useState(false);
  const [squeezing, setSqueezing] = useState(false);
  const [inView, setInView] = useState(false);

  const [volumeTheme, setVolumeTheme] = useState<'dark' | 'light'>('dark');

  const { track, playing, changeVolume, toggleMute } = player;
  const volume = Math.round(player.volume * 100);
  const mode = closestPreset(capsuleWidth);
  const activeText =
    track.lyrics.length > 0
      ? track.lyrics[demoLyricIndex(track, player.position)]?.[locale] ?? `${track.title[locale]} · ${track.artist}`
      : `${track.title[locale]} · ${track.artist}`;
  const playbackRatio =
    track.duration > 0 ? Math.min(1, Math.max(0, player.position / track.duration)) : 0;
  const canShowText = mode >= 135;
  const playLabel = player.buffering
    ? (zh ? '取消缓冲' : 'Cancel buffering')
    : playing ? (zh ? '暂停' : 'Pause') : zh ? '播放' : 'Play';

  useEffect(() => {
    const el = sectionRef.current;
    if (!el) return;
    const io = new IntersectionObserver(
      ([entry]) => setInView(entry.isIntersecting),
      { threshold: 0.16 },
    );
    io.observe(el);
    return () => io.disconnect();
  }, []);

  // Pause the optional width demonstration when it leaves the viewport.
  useEffect(() => {
    if (!autoWidth || ambientPaused || !inView) return;

    const interval = window.setInterval(() => {
      if (document.hidden) return;
      setCapsuleWidth((width) => AUTO_WIDTH_CYCLE[(AUTO_WIDTH_CYCLE.indexOf(closestPreset(width)) + 1) % AUTO_WIDTH_CYCLE.length]);
    }, 2600);

    return () => window.clearInterval(interval);
  }, [autoWidth, ambientPaused, inView]);

  const widthOptions = [
    { value: 360 as PresetWidth, label: zh ? '360 · 完整' : '360 · Full' },
    { value: 135 as PresetWidth, label: zh ? '135 · 紧凑' : '135 · Compact' },
    { value: 88 as PresetWidth, label: zh ? '88 · 极简' : '88 · Minimal' },
    { value: 36 as PresetWidth, label: zh ? '36 · 仅封面' : '36 · Art' },
  ] as const;

  const themeOptions = [
    { value: 'dark' as const, label: zh ? '黑曜石暗室' : 'Obsidian Dark' },
    { value: 'light' as const, label: zh ? '晶白玻璃态' : 'Crystal Light' },
  ] as const;

  const capsuleStyle = {
    '--capsule-dip': capsuleWidth,
    '--cap-bg': track.palette,
    '--cap-deep': track.paletteDeep,
    '--cap-ink': track.isLight ? '#222428' : '#f5f7fb',
    '--cap-glow': track.highlight,
    '--playback': playbackRatio.toFixed(4),
  } as CSSProperties;

  function stepVolume(delta: number) {
    changeVolume(Math.max(0, Math.min(100, volume + delta)) / 100);
  }

  function handleBarrierDrag(clientX: number) {
    const origin = dragOrigin.current;
    const rawW = Math.round(origin.width + (clientX - origin.x) * origin.unitsPerPixel);
    const clamped = Math.max(36, Math.min(360, rawW));
    setCapsuleWidth(clamped);
  }

  return (
    <section
      ref={sectionRef}
      id="taskbar"
      tabIndex={-1}
      data-scroll-stage="taskbar"
      className="play-act"
      aria-labelledby="taskbar-heading"
    >
      {/* Part 2A: Full-Width Open Squeezable Taskbar Stage */}
      <div className="squeeze-arena">
        <div className="desk-wrap">
          <div className="open-header">
            <h2 id="taskbar-heading" className="open-title">
              {zh ? (
                <>
                  <span><DisplayText>任务栏满了，</DisplayText></span>
                  <span className="open-title__tint"><DisplayText>音乐也有位置。</DisplayText></span>
                </>
              ) : (
                <>
                  <span>A full taskbar.</span>
                  <span className="open-title__tint">Still room for music.</span>
                </>
              )}
            </h2>
            <p className="open-lede">
              {zh
                ? '拖动分隔线，或点选四种宽度。空间充裕时可以看歌词、切歌，最窄时只留一张唱片封面。'
                : 'Drag the divider or choose a width. Lyrics and playback controls give way to a single album cover as space runs out.'}
            </p>
          </div>

          {/* Etched Architectural DIP Ruler Ticks */}
          <div className="squeeze-meta-row">
            <SegmentedControl
              options={widthOptions}
              value={mode}
              onChange={(next) => {
                setAutoWidth(false);
                setCapsuleWidth(next);
              }}
              ariaLabel={zh ? '任务栏四档尺寸' : 'Taskbar adaptive width presets'}
            />
            {!ambientPaused && (
              <button
                type="button"
                className="mini-replay-btn"
                onClick={() => setAutoWidth(!autoWidth)}
                aria-label={autoWidth ? (zh ? '暂停自动演示' : 'Pause demo') : (zh ? '播放自动演示' : 'Play demo')}
              >
                {autoWidth ? <PauseGlyph /> : <PlayGlyph />}
                <span>{autoWidth ? (zh ? '暂停演示' : 'Pause demo') : (zh ? '自动演示' : 'Play demo')}</span>
              </button>
            )}
          </div>

          {/* Full-Bleed Physical Squeezable Windows Taskbar (1:1 Authentic Melos Capsule!) */}
          <div className="squeeze-desktop">
            <picture className="squeeze-desktop__wallpaper" aria-hidden="true">
              <source media="(max-width: 760px)" srcSet="./assets/desktop-light-720.webp" />
              <img src="./assets/desktop-light-1200.webp" width={1200} height={800} loading="lazy" decoding="async" alt="" />
            </picture>
            <div className={'squeeze-bar' + (squeezing ? ' is-squeezing' : '')} onFocus={() => setAutoWidth(false)}>
              <div className="squeeze-bar__sys" aria-hidden="true">
                <WindowsColorStartIcon />
                <Search size={16} />
              </div>

              <div className="squeeze-slot" style={capsuleStyle} ref={slotRef}>
                <div className="squeeze-measure" aria-hidden="true"><span>{capsuleWidth} DIP</span></div>
                <div
                  className={
                    'macro-capsule' +
                    (track.isLight ? ' macro-capsule--light' : '') +
                    (playing && !ambientPaused ? ' macro-capsule--alive' : '')
                  }
                  data-mode={mode}
                >
                  {/* Concentric left-cap CapsuleRimLight halo */}
                  <span className="macro-capsule__rim-halo" aria-hidden="true" />

                  <span className={'macro-capsule__cover' + (playing && !ambientPaused ? ' is-spinning' : '')}>
                    <img src={track.cover} alt="" width={30} height={30} />
                    <span className="macro-capsule__cover-shine" aria-hidden="true" />
                  </span>

                  {canShowText && <span className="macro-capsule__lyric">{activeText}</span>}

                  {mode === 360 && (
                    <span className="macro-capsule__eq" aria-hidden="true">
                      <i />
                      <i />
                      <i />
                      <i />
                    </span>
                  )}

                  {mode === 360 && (
                    <button
                      type="button"
                      className="macro-capsule__btn macro-capsule__btn--sub"
                      onClick={() => player.step(-1)}
                      aria-label={zh ? '上一首' : 'Previous track'}
                    >
                      <PrevTrackIcon />
                    </button>
                  )}

                  {mode > 36 && !track.source && (
                    <button
                      type="button"
                      className="macro-capsule__btn macro-capsule__btn--play"
                      onClick={player.toggle}
                      aria-label={playLabel}
                    >
                      {playing || player.buffering ? <PauseGlyph /> : <PlayGlyph />}
                    </button>
                  )}

                  {mode === 360 && (
                    <button
                      type="button"
                      className="macro-capsule__btn macro-capsule__btn--sub"
                      onClick={() => player.step(1)}
                      aria-label={zh ? '下一首' : 'Next track'}
                    >
                      <NextTrackIcon />
                    </button>
                  )}

                  {canShowText && !track.source && (
                    <span className="macro-capsule__rail-track" aria-hidden="true">
                      <span className="macro-capsule__rail-fill" />
                    </span>
                  )}
                </div>
              </div>

              {/* Draggable Physical Squeeze Barrier + Crowding Pinned Desktop Icons */}
              <div className="squeeze-crowd">
                <button
                  type="button"
                  className="squeeze-handle"
                  role="slider"
                  aria-valuemin={36}
                  aria-valuemax={360}
                  aria-valuenow={capsuleWidth}
                  aria-valuetext={`${capsuleWidth} DIP`}
                  aria-label={copy.widthLabel}
                  onPointerDown={(e) => {
                    const pixels = slotRef.current?.getBoundingClientRect().width;
                    if (!pixels || e.button !== 0) return;
                    dragOrigin.current = { x: e.clientX, width: capsuleWidth, unitsPerPixel: capsuleWidth / pixels };
                    setAutoWidth(false);
                    setSqueezing(true);
                    e.currentTarget.setPointerCapture(e.pointerId);
                  }}
                  onPointerMove={(e) => {
                    if (!squeezing) return;
                    handleBarrierDrag(e.clientX);
                  }}
                  onPointerUp={() => setSqueezing(false)}
                  onPointerCancel={() => setSqueezing(false)}
                  onLostPointerCapture={() => setSqueezing(false)}
                  onKeyDown={(e) => {
                    const widths: Record<string, number> = {
                      ArrowLeft: capsuleWidth - 12, ArrowDown: capsuleWidth - 12,
                      ArrowRight: capsuleWidth + 12, ArrowUp: capsuleWidth + 12, Home: 36, End: 360,
                    };
                    if (!(e.key in widths)) return;
                    e.preventDefault();
                    setAutoWidth(false);
                    setCapsuleWidth(Math.max(36, Math.min(360, widths[e.key])));
                  }}
                >
                  <GripVertical size={14} aria-hidden="true" />
                  <span>{zh ? '拖动' : 'Drag'}</span>
                </button>

                <div className="squeeze-apps" aria-hidden="true">
                  <span><Compass size={16} /></span>
                  <span><Code2 size={16} /></span>
                  <span><Terminal size={16} /></span>
                  <span><FileText size={16} /></span>
                  <span><MessageSquare size={16} /></span>
                </div>
              </div>
            </div>
          </div>
        </div>
      </div>

      {/* Part 2B: 250% Macro Frameless Sloshing Blown-Glass Water-Optics Studio */}
      <div
        id="water-studio"
        tabIndex={-1}
        data-scroll-stage="water-studio"
        className={'water-studio' + (volumeTheme === 'light' ? ' water-studio--light' : '')}
      >
        {/* Colossal whisper-subtle numeric echo behind the blown-glass vessel */}
        <span className="water-studio__ghost-num" aria-hidden="true">
          {String(volume).padStart(2, '0')}
        </span>

        <div className="desk-wrap water-studio__inner">
          <div className="water-studio__top">
            <div>
              <h3 className="water-studio__title">
                {zh ? <DisplayText>音量，随水位升降。</DisplayText> : 'Volume, by the waterline.'}
              </h3>
              <p className="water-studio__desc">
                {zh
                  ? '在 Windows 任务栏上滚动滚轮，胶囊就会变成玻璃音量计。水面越高，声音越大。'
                  : 'Scroll over the taskbar player in Windows to reveal a glass volume meter. The water rises as the volume increases.'}
              </p>
            </div>
            <SegmentedControl
              options={themeOptions}
              value={volumeTheme}
              onChange={setVolumeTheme}
              ariaLabel={zh ? '切换水光学暗室或晶白玻璃态' : 'Switch water optics glass environment'}
            />
          </div>

          <div className="water-studio__vessel-wrap">
            <WaterOpticsVolume
              volume={volume}
              onChange={(pct) => changeVolume(pct / 100)}
              onToggleMute={toggleMute}
              theme={volumeTheme}
              locale={locale}
              ariaLabel={copy.volumeInteractiveLabel}
              ambientPaused={ambientPaused}
              macro
            />
          </div>

          {/* Clear Unmistakable Interactive Guide — Desktop Mouse Wheel vs Mobile Touch Swipe + Quick-Pour */}
          <div className="water-guide">
            {/* Desktop pointer + scroll-wheel cue */}
            <div className="water-guide--desktop">
              <div className="water-guide__primary">
                <MoveHorizontal size={17} aria-hidden="true" />
                <strong>
                  {zh ? '左右拖动水位调节音量' : 'Drag the waterline to change the volume'}
                </strong>
              </div>
              <p className="water-guide__sub">
                {zh
                  ? '将焦点移到音量滑块后可以用方向键或滚轮调节，点扬声器静音。'
                  : 'Focus the volume slider to use the arrow keys or wheel. Click the speaker to mute.'}
              </p>
            </div>

            {/* Mobile / Touch swipe cue + tactile quick-pour buttons */}
            <div className="water-guide--touch">
              <div className="water-guide__primary">
                <MoveHorizontal size={16} aria-hidden="true" />
                <strong>
                  {zh ? '左右滑动玻璃，试试音量' : 'Swipe across the glass to change the volume'}
                </strong>
              </div>
              <div className="water-touch-controls" role="group" aria-label={zh ? '触屏快捷音量调节' : 'Touch quick volume controls'}>
                <button
                  type="button"
                  className="water-touch-btn"
                  onClick={() => stepVolume(-10)}
                  aria-label={zh ? '减小音量 10%' : 'Decrease volume 10%'}
                >
                  <Minus size={14} aria-hidden="true" />
                  <span>10%</span>
                </button>
                <button
                  type="button"
                  className="water-touch-btn water-touch-btn--mute"
                  onClick={toggleMute}
                  aria-label={volume > 0 ? (zh ? '静音' : 'Mute') : zh ? '取消静音' : 'Unmute'}
                >
                  {volume > 0 ? <Volume2 size={15} aria-hidden="true" /> : <VolumeX size={15} aria-hidden="true" />}
                  <span>{volume > 0 ? (zh ? '静音' : 'Mute') : zh ? '恢复' : 'Unmute'}</span>
                </button>
                <button
                  type="button"
                  className="water-touch-btn"
                  onClick={() => stepVolume(10)}
                  aria-label={zh ? '增大音量 10%' : 'Increase volume 10%'}
                >
                  <Plus size={14} aria-hidden="true" />
                  <span>10%</span>
                </button>
              </div>
            </div>
          </div>
        </div>
      </div>
    </section>
  );
}
