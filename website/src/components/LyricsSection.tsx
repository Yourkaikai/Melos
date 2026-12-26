import { Fragment, useCallback, useEffect, useRef, useState, type CSSProperties } from 'react';
import { Captions, Maximize2, X } from 'lucide-react';
import { FOCUS_STAGES, SITE_COPY, type FocusStageId, type Locale } from '../data/content';
import { GradFlowCanvas } from '../motion/GradFlowCanvas';
import { NextTrackIcon, PauseGlyph, PlayGlyph, PrevTrackIcon } from './Icons';
import { SegmentedControl } from './SegmentedControl';

interface LyricsSectionProps {
  locale: Locale;
  ambientPaused: boolean;
}

const LINES = [
  { zh: '晚风漫过长虹玻璃', en: 'Evening breeze crosses the fluted glass' },
  { zh: '把唱片的光影留在桌沿', en: 'Leaving the record’s glow along the desk' },
  { zh: '唱针落下，世界静了半拍', en: 'The needle drops and the room hushes' },
] as const;

const LINE_SECONDS = 6;
const DURATION = LINES.length * LINE_SECONDS;
const CHORDS = [
  [48, 55, 60, 64, 67],
  [45, 52, 57, 60, 64],
  [41, 48, 53, 57, 60],
];
const LINE_CUES = LINES.map(({ zh, en }) => ({
  zh: zh.match(/\p{Script=Han}[^\p{Script=Han}]*/gu) ?? [],
  en: en.split(' '),
}));

function makeAccompaniment(context: AudioContext) {
  const sampleRate = 22050;
  const buffer = context.createBuffer(1, DURATION * sampleRate, sampleRate);
  const samples = buffer.getChannelData(0);

  CHORDS.forEach((chord, line) => {
    chord.forEach((note, beat) => {
      const start = Math.round((line * LINE_SECONDS + beat * 0.66) * sampleRate);
      const frequency = 440 * 2 ** ((note - 69) / 12);
      for (let index = 0; index < 3 * sampleRate && start + index < samples.length; index++) {
        const time = index / sampleRate;
        const phase = 2 * Math.PI * frequency * time;
        const fade = Math.min(time / 0.035, 1) * Math.exp(-time * 1.9) * Math.min((3 - time) * 8, 1);
        samples[start + index] += (Math.sin(phase) + 0.16 * Math.sin(2 * phase)) * fade * 0.105;
      }
    });
  });

  return buffer;
}

function formatTime(seconds: number) {
  return `0:${Math.floor(seconds).toString().padStart(2, '0')}`;
}

/**
 * ACT 4 — 100vw Full-Bleed Cinema Focus Lyrics Theater.
 * - Zero outer card box: edge-to-edge living light canvas across all 5 Focus stages.
 * - Monumental per-character buoyant sweeping lyrics with rack-focus blurred surrounding lines.
 * Playing the accompaniment advances the highlighted lyric cues.
 */
export function LyricsSection({ locale, ambientPaused }: LyricsSectionProps) {
  const zh = locale === 'zh';
  const translationLocale = zh ? 'en' : 'zh';
  const focusDialog = useRef<HTMLDialogElement>(null);
  const playedBeforeDialog = useRef(false);
  const audioRef = useRef<{ context: AudioContext; buffer: AudioBuffer } | null>(null);
  const playbackRef = useRef<{ source: AudioBufferSourceNode; startedAt: number } | null>(null);

  const [elapsed, setElapsed] = useState(0);
  const [playing, setPlaying] = useState(false);
  const [showTranslation, setShowTranslation] = useState(true);
  const [audioError, setAudioError] = useState(false);
  const [stageId, setStageId] = useState<FocusStageId>('sea');
  const [dialogOpen, setDialogOpen] = useState(false);

  const activeStage = FOCUS_STAGES.find((s) => s.id === stageId) ?? FOCUS_STAGES[0];
  const activeLine = Math.min(LINES.length - 1, Math.floor(elapsed / LINE_SECONDS));
  const lineProgress = (elapsed - activeLine * LINE_SECONDS) / LINE_SECONDS;
  const cues = LINE_CUES[activeLine][locale];
  const activeCue = Math.min(cues.length - 1, Math.floor(lineProgress * cues.length));
  const activeCues = cues.map((cue, cueIndex) => (
    <Fragment key={cueIndex}>
      {!zh && cueIndex > 0 ? ' ' : null}
      <span
        className="lyrics-cue"
        data-cue={cueIndex < activeCue ? 'played' : cueIndex === activeCue ? 'current' : 'upcoming'}
      >
        {cue}
      </span>
    </Fragment>
  ));

  useEffect(
    () => () => {
      const audio = audioRef.current;
      audioRef.current = null;
      playbackRef.current = null;
      if (audio) void audio.context.close().catch(() => {});
    },
    [],
  );

  // Light-dismiss fallback for browsers without native closedby="any"
  useEffect(() => {
    const dialog = focusDialog.current;
    if (!dialog || 'closedBy' in HTMLDialogElement.prototype) return;
    const isOutside = (e: PointerEvent) => {
      const r = dialog.getBoundingClientRect();
      return e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom;
    };
    let pressedOutside = false;
    const onDown = (e: PointerEvent) => {
      pressedOutside = isOutside(e);
    };
    const onUp = (e: PointerEvent) => {
      if (pressedOutside && isOutside(e)) dialog.close();
    };
    dialog.addEventListener('pointerdown', onDown);
    dialog.addEventListener('pointerup', onUp);
    return () => {
      dialog.removeEventListener('pointerdown', onDown);
      dialog.removeEventListener('pointerup', onUp);
    };
  }, []);

  useEffect(() => {
    const context = audioRef.current?.context;
    if (!playing && context && context.state === 'running') void context.suspend().catch(() => {});
  }, [playing]);

  const stopAudio = useCallback(() => {
    const playback = playbackRef.current;
    playbackRef.current = null;
    if (playback) {
      playback.source.stop();
      playback.source.disconnect();
    }
  }, []);

  const pausePreview = useCallback(() => {
    const playback = playbackRef.current;
    const audio = audioRef.current;
    if (!playback || !audio) return;
    setElapsed(Math.min(DURATION, audio.context.currentTime - playback.startedAt));
    stopAudio();
    setPlaying(false);
  }, [stopAudio]);

  useEffect(() => {
    if (!playing) return;

    const interval = window.setInterval(() => {
      const playback = playbackRef.current;
      const audio = audioRef.current;
      if (!playback || !audio) return;

      const position = Math.min(DURATION, audio.context.currentTime - playback.startedAt);
      setElapsed(position);
      if (position >= DURATION) {
        playback.source.disconnect();
        playbackRef.current = null;
        setPlaying(false);
      }
    }, 60);

    function pauseWhenHidden() {
      if (document.hidden) pausePreview();
    }
    function pauseForOtherPreview(event: Event) {
      if ((event as CustomEvent<string>).detail !== 'lyrics') pausePreview();
    }

    document.addEventListener('visibilitychange', pauseWhenHidden);
    document.addEventListener('melos:preview-play', pauseForOtherPreview);

    return () => {
      window.clearInterval(interval);
      document.removeEventListener('visibilitychange', pauseWhenHidden);
      document.removeEventListener('melos:preview-play', pauseForOtherPreview);
    };
  }, [playing, pausePreview]);

  function playFrom(position: number) {
    stopAudio();
    document.dispatchEvent(new CustomEvent('melos:preview-play', { detail: 'lyrics' }));
    try {
      if (!audioRef.current) {
        const context = new AudioContext();
        audioRef.current = { context, buffer: makeAccompaniment(context) };
      }
      const { context, buffer } = audioRef.current;
      const source = context.createBufferSource();

      source.buffer = buffer;
      source.connect(context.destination);
      source.start(0, position);
      playbackRef.current = { source, startedAt: context.currentTime - position };
      setElapsed(position);
      setAudioError(false);
      setPlaying(true);
      void context.resume().then(() => {
        if (!playbackRef.current) return context.suspend();
      }).catch(() => {
        if (playbackRef.current?.source !== source) return;
        stopAudio();
        setPlaying(false);
        setAudioError(true);
      });
    } catch {
      void audioRef.current?.context.suspend().catch(() => {});
      setPlaying(false);
      setAudioError(true);
    }
  }

  function seek(position: number) {
    if (playing && position < DURATION) {
      playFrom(position);
    } else {
      stopAudio();
      setElapsed(position);
      setPlaying(false);
    }
  }

  function togglePlayback() {
    if (!playing) {
      playFrom(elapsed >= DURATION ? 0 : elapsed);
      return;
    }
    pausePreview();
  }

  const stageOptions = FOCUS_STAGES.map((s) => ({
    value: s.id,
    label: s.shortLabel[locale],
  }));

  return (
    <section
      id="lyrics"
      tabIndex={-1}
      data-scroll-stage="lyrics"
      className="lyrics-cinema"
      style={{ '--stage-accent': activeStage.colors[2], '--stage-light': activeStage.colors[0] } as CSSProperties}
      aria-labelledby="lyrics-heading"
    >
      {/* Full-bleed 100vw edge-to-edge living stage */}
      <div className="lyrics-cinema__bg" aria-hidden="true">
        {activeStage.shader ? (
          <GradFlowCanvas
            mode={activeStage.shader}
            colors={activeStage.colors}
            scale={activeStage.id === 'reeded' ? 0.92 : 1.05}
            speed={playing ? 0.78 : 0.4}
            noise={0.14}
            intensity={0.86}
            interactive
            scrollReactive
            maxDpr={0.78}
            maxFps={30}
            paused={ambientPaused || dialogOpen}
          />
        ) : (
          <div className="lyrics-cinema__sea">
            <img src={activeStage.poster} alt="" width={1280} height={720} loading="lazy" />
            <span className="lyrics-cinema__sea-shimmer" />
          </div>
        )}
        <span className="lyrics-cinema__vignette" />
      </div>

      <div className="desk-wrap lyrics-cinema__inner">
        {/* Top whisper theater bar */}
        <div className="lyrics-cinema__top">
          <div className="lyrics-cinema__label">
            <h2 id="lyrics-heading">
              {zh ? '专注歌词' : 'Focus lyrics'}
            </h2>
            <p>
              <span>{activeStage.label[locale]}</span>
              <i aria-hidden="true">/</i>
              <span>{zh ? '点一句歌词，跳到那一段' : 'Select a line to jump to it'}</span>
            </p>
          </div>

          <button
            type="button"
            className="lyrics-cinema__fullscreen"
            aria-haspopup="dialog"
            aria-controls="melos-focus-preview"
            onClick={() => {
              playedBeforeDialog.current = Boolean(playbackRef.current);
              setDialogOpen(true);
              if (!focusDialog.current?.open) focusDialog.current?.showModal();
            }}
          >
            <Maximize2 size={14} aria-hidden="true" />
            <span>{zh ? '全屏预览' : 'Fullscreen preview'}</span>
          </button>
        </div>

        {/* Center Monumental Unboxed Kinetic Lyrics */}
        <div className="lyrics-cinema__stage">
          <div className="lyrics-score">
            {LINES.map((line, index) => {
              const isCurrent = index === activeLine;
              const distance = Math.abs(index - activeLine);
              return (
                <button
                  key={line.zh}
                  type="button"
                  className={
                    'lyrics-line' +
                    (isCurrent ? ' lyrics-line--active' : '') +
                    (distance === 1 ? ' lyrics-line--near' : '') +
                    (distance > 1 ? ' lyrics-line--far' : '')
                  }
                  aria-label={line[locale]}
                  aria-current={isCurrent ? 'true' : undefined}
                  onClick={() => seek(index * LINE_SECONDS)}
                >
                  {isCurrent ? activeCues : line[locale]}
                </button>
              );
            })}
          </div>

          <div className="lyrics-translation-slot">
            {showTranslation && (
              <p key={activeLine} className="lyrics-translation" lang={translationLocale}>
                {LINES[activeLine][translationLocale]}
              </p>
            )}
          </div>
        </div>

        {/* Bottom Hairline Theater Console */}
        <div className="lyrics-cinema__console">
          <div className="lyrics-console__left">
            <div className="lyrics-transport">
              <button
                type="button"
                className="melos-quiet-btn"
                aria-label={zh ? '上一句' : 'Previous line'}
                disabled={activeLine === 0}
                onClick={() => seek((activeLine - 1) * LINE_SECONDS)}
              >
                <PrevTrackIcon />
              </button>
              <button
                type="button"
                className="lyrics-play-orb"
                aria-label={playing ? (zh ? '暂停试听' : 'Pause preview') : zh ? '播放和弦试听' : 'Play chord preview'}
                onClick={togglePlayback}
              >
                {playing ? <PauseGlyph /> : <PlayGlyph />}
              </button>
              <button
                type="button"
                className="melos-quiet-btn"
                aria-label={zh ? '下一句' : 'Next line'}
                disabled={activeLine === LINES.length - 1}
                onClick={() => seek((activeLine + 1) * LINE_SECONDS)}
              >
                <NextTrackIcon />
              </button>
            </div>

            <div className="lyrics-timeline">
              <span className="lyrics-time">{formatTime(elapsed)}</span>
              <input
                type="range"
                className="optical-range optical-range--light"
                min={0}
                max={DURATION}
                step={0.1}
                value={elapsed}
                style={{ '--range-p': `${((elapsed / DURATION) * 100).toFixed(1)}%` } as CSSProperties}
                onChange={(e) => seek(e.currentTarget.valueAsNumber)}
                aria-label={zh ? '试听进度' : 'Preview position'}
                aria-valuetext={`${formatTime(elapsed)} / ${formatTime(DURATION)}`}
              />
              <span className="lyrics-time">{formatTime(DURATION)}</span>
            </div>
          </div>

          <div className="lyrics-console__right">
            <SegmentedControl
              className="stage-selector"
              options={stageOptions}
              value={stageId}
              onChange={setStageId}
              ariaLabel={zh ? '切换专注歌词光影舞台' : 'Switch Focus Lyrics atmosphere stage'}
            />

            <button
              type="button"
              className={'craft-pill-btn' + (showTranslation ? ' is-active' : '')}
              aria-pressed={showTranslation}
              onClick={() => setShowTranslation((v) => !v)}
            >
              <Captions size={14} aria-hidden="true" />
              <span>{SITE_COPY[locale].lyrics.toggleTranslation}</span>
            </button>
          </div>
        </div>

        {audioError && (
          <p className="lyrics-error" role="status">
            {zh ? '浏览器未能播放试听音频。' : 'The browser could not play the preview audio.'}
          </p>
        )}
      </div>

      {/* Native Fullscreen Second-Display Focus Dialog */}
      <dialog
        ref={focusDialog}
        id="melos-focus-preview"
        className="optical-dialog focus-dialog"
        aria-labelledby="melos-focus-preview-title"
        onClose={() => {
          setDialogOpen(false);
          if (!playedBeforeDialog.current) pausePreview();
        }}
        {...({ closedby: 'any' } as Record<string, string>)}
      >
        <div className="focus-dialog__screen">
          {dialogOpen && (
            <div className="focus-dialog__bg" aria-hidden="true">
              {activeStage.shader ? (
                <GradFlowCanvas
                  mode={activeStage.shader}
                  colors={activeStage.colors}
                  scale={1.0}
                  speed={0.55}
                  noise={0.14}
                  maxDpr={0.85}
                  maxFps={30}
                  paused={ambientPaused}
                />
              ) : (
                <img src={activeStage.poster} alt="" />
              )}
              <span className="focus-dialog__vignette" />
            </div>
          )}

          <div className="focus-dialog__inner">
            <div className="optical-dialog__head">
              <h1 id="melos-focus-preview-title" className="dialog-heading">
                {zh ? `副屏专注歌词 · ${activeStage.label.zh}` : `Second-display Focus · ${activeStage.label.en}`}
              </h1>
              <div className="focus-dialog__tools">
                <button
                  type="button"
                  className="focus-dialog__audio"
                  onClick={togglePlayback}
                  aria-label={playing ? (zh ? '暂停试听' : 'Pause preview') : zh ? '播放和弦试听' : 'Play chord preview'}
                >
                  {playing ? <PauseGlyph /> : <PlayGlyph />}
                </button>
                <form method="dialog">
                  <button
                    type="submit"
                    className="optical-dialog__close"
                    aria-label={zh ? '关闭预览' : 'Close preview'}
                  >
                    <X size={18} aria-hidden="true" />
                  </button>
                </form>
              </div>
            </div>

            <div className="focus-dialog__center">
              <p className="focus-dialog__prev">
                {LINES[(activeLine + LINES.length - 1) % LINES.length][locale]}
              </p>
              <p className="focus-dialog__lyric">{activeCues}</p>
              {showTranslation && (
                <p className="focus-dialog__trans" lang={translationLocale}>
                  {LINES[activeLine][translationLocale]}
                </p>
              )}
            </div>

            <div className="focus-dialog__foot">
              <SegmentedControl
                className="stage-selector"
                options={stageOptions}
                value={stageId}
                onChange={setStageId}
                ariaLabel={zh ? '切换专注光影舞台' : 'Switch Focus stage'}
              />
              <p className="focus-dialog__note">
                {audioError
                  ? zh
                    ? '浏览器未能播放试听音频。'
                    : 'The browser could not play the preview audio.'
                  : zh
                    ? '桌面版可将这个歌词窗口铺满副屏，点任意歌词跳转。'
                    : 'In the desktop app, this lyrics view fills a second display.'}
              </p>
            </div>
          </div>
        </div>
      </dialog>
    </section>
  );
}
