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
import { SITE_COPY, type Locale } from '../data/content';
import { PauseGlyph, PlayGlyph, WindowsColorStartIcon } from './Icons';
import { LakeScene } from '../motion/LakeScene';
import { fullCapsuleWidth, MelosCapsule } from './MelosCapsule';
import { SegmentedControl } from './SegmentedControl';
import { WaterOpticsVolume } from './WaterOpticsVolume';
import type { PreviewPlayer } from './usePreviewPlayer';

interface TaskbarSectionProps {
  locale: Locale;
  player: PreviewPlayer;
  ambientPaused?: boolean;
}

type PresetWidth = 360 | 150 | 88 | 36;
const AUTO_WIDTH_CYCLE: PresetWidth[] = [360, 150, 88, 36];

function closestPreset(width: number): PresetWidth {
  if (width >= 204) return 360;
  if (width >= 127) return 150;
  if (width >= 72) return 88;
  return 36;
}

export function TaskbarSection({ locale, player, ambientPaused = false }: TaskbarSectionProps) {
  const zh = locale === 'zh';
  const copy = SITE_COPY[locale].taskbar;
  const sectionRef = useRef<HTMLElement>(null);
  const slotRef = useRef<HTMLDivElement>(null);
  const barrierPointer = useRef<number | null>(null);
  function stopBarrier(e: React.PointerEvent) {
    if (barrierPointer.current !== e.pointerId) return;
    barrierPointer.current = null;
    setSqueezing(false);
  }
  const dragOrigin = useRef({ x: 0, width: 360, unitsPerPixel: 1 });

  const [chosenWidth, setCapsuleWidth] = useState<number>();
  const capsuleWidth = chosenWidth ?? fullCapsuleWidth(player.track, locale);
  const [presetTarget, setPresetTarget] = useState<number>();
  const [autoWidth, setAutoWidth] = useState(false);
  const [squeezing, setSqueezing] = useState(false);
  const [inView, setInView] = useState(false);

  const [volumeTheme, setVolumeTheme] = useState<'dark' | 'light'>('light');

  const { changeVolume, toggleMute } = player;
  const volume = Math.round(player.volume * 100);
  const mode = closestPreset(presetTarget ?? capsuleWidth);

  // Reflow the controls at each intermediate width. A CSS stretch would also
  // squash the native circles and change the taskbar height on narrow presets.
  useEffect(() => {
    if (presetTarget === undefined) return;
    const start = performance.now();
    const from = Number(slotRef.current?.style.getPropertyValue('--capsule-dip')) || presetTarget;
    let id = 0;
    const tick = (now: number) => {
      const t = ambientPaused ? 1 : Math.max(0, Math.min(1, (now - start) / 230));
      setCapsuleWidth(Math.round(from + (presetTarget - from) * (1 - (1 - t) ** 3)));
      if (t < 1) id = requestAnimationFrame(tick);
      else setPresetTarget(undefined);
    };
    id = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(id);
  }, [presetTarget, ambientPaused]);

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
      setPresetTarget(AUTO_WIDTH_CYCLE[(AUTO_WIDTH_CYCLE.indexOf(mode) + 1) % AUTO_WIDTH_CYCLE.length]);
    }, 2600);

    return () => window.clearInterval(interval);
  }, [autoWidth, ambientPaused, inView, mode]);

  const widthOptions = [
    { value: 360 as PresetWidth, label: zh ? '完整' : 'Full' },
    { value: 150 as PresetWidth, label: zh ? '紧凑' : 'Compact' },
    { value: 88 as PresetWidth, label: zh ? '极简' : 'Mini' },
    { value: 36 as PresetWidth, label: zh ? '仅封面' : 'Cover' },
  ] as const;

  const themeOptions = [
    { value: 'dark' as const, label: zh ? '深色' : 'Dark' },
    { value: 'light' as const, label: zh ? '浅色' : 'Light' },
  ] as const;

  const capsuleStyle = {
    '--capsule-dip': capsuleWidth,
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
      <div className="squeeze-arena">
        <div className="desk-wrap">
          <div className="squeeze-desktop">
            <LakeScene wallpaper />
            <div className={'squeeze-bar' + (squeezing ? ' is-squeezing' : '')} onFocus={() => setAutoWidth(false)}>
              <div className="squeeze-bar__sys" aria-hidden="true">
                <WindowsColorStartIcon />
                <Search size={16} />
              </div>

              <div className="squeeze-slot" style={capsuleStyle} ref={slotRef}>
                <div className="squeeze-measure" aria-hidden="true"><span>{capsuleWidth}</span></div>
                <MelosCapsule width={capsuleWidth} locale={locale} player={player} ambientPaused={ambientPaused} />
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
                  aria-valuetext={String(capsuleWidth)}
                  aria-label={copy.widthLabel}
                  onPointerDown={(e) => {
                    const pixels = slotRef.current?.getBoundingClientRect().width;
                    if (!pixels || e.button !== 0 || !e.isPrimary || barrierPointer.current !== null) return;
                    barrierPointer.current = e.pointerId;
                    setPresetTarget(undefined);
                    dragOrigin.current = { x: e.clientX, width: capsuleWidth, unitsPerPixel: capsuleWidth / pixels };
                    setAutoWidth(false);
                    setSqueezing(true);
                    e.currentTarget.setPointerCapture(e.pointerId);
                  }}
                  onPointerMove={(e) => {
                    if (barrierPointer.current !== e.pointerId || !e.currentTarget.hasPointerCapture(e.pointerId)) return;
                    handleBarrierDrag(e.clientX);
                  }}
                  onPointerUp={stopBarrier}
                  onPointerCancel={stopBarrier}
                  onLostPointerCapture={stopBarrier}
                  onKeyDown={(e) => {
                    if (e.altKey || e.ctrlKey || e.metaKey || e.nativeEvent.isComposing) return;
                    const widths: Record<string, number> = {
                      ArrowLeft: capsuleWidth - 12, ArrowDown: capsuleWidth - 12,
                      ArrowRight: capsuleWidth + 12, ArrowUp: capsuleWidth + 12, Home: 36, End: 360,
                    };
                    if (!(e.key in widths)) return;
                    e.preventDefault();
                    setAutoWidth(false);
                    setPresetTarget(undefined);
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

          <div className="open-header">
            <h2 id="taskbar-heading" className="open-title">
              {zh ? '给图标留出位置' : 'Room for your apps'}
            </h2>
            <p className="open-lede">
              {zh
                ? '拖动分隔线，歌名和按键会依次收起，最后只留封面。'
                : 'Drag the divider or choose a width. The title and playback controls give way to a single album cover as space runs out.'}
            </p>
          </div>

          <div className="squeeze-meta-row">
            <SegmentedControl
              options={widthOptions}
              value={mode}
              onChange={(next) => {
                setAutoWidth(false);
                setPresetTarget(next);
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
        </div>
      </div>

      {/* Part 2B: 250% Macro Frameless Sloshing Blown-Glass Water-Optics Studio */}
      <div
        id="water-studio"
        tabIndex={-1}
        data-scroll-stage="water-studio"
        className={'water-studio' + (volumeTheme === 'light' ? ' water-studio--light' : '')}
      >
        <div className="desk-wrap water-studio__inner">
          <div className="water-studio__light" aria-hidden="true" />
          <div className="water-studio__top">
            <div>
              <h3 className="water-studio__title">
                {zh ? '滚轮调音量' : 'Scroll to change volume'}
              </h3>
              <p className="water-studio__desc">
                {zh
                  ? '把鼠标停在胶囊上，滚动就能调节音量。按住 Shift 再滚动，还能切歌。'
                  : 'Scroll over the capsule on your taskbar to change the volume. Hold Shift as you scroll to skip tracks.'}
              </p>
            </div>
            <SegmentedControl
              options={themeOptions}
              value={volumeTheme}
              onChange={setVolumeTheme}
              ariaLabel={zh ? '切换音量计外观' : 'Switch water optics glass environment'}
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
                  {zh ? '拖动水面，试试音量' : 'Drag the waterline to change the volume'}
                </strong>
              </div>
              <p className="water-guide__sub">
                {zh
                  ? '也可以用方向键调节，点扬声器静音。'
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
