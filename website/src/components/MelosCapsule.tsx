import { useEffect, useId, useRef, useState, type Ref } from 'react';
import { scrollChoreographer } from '../motion/scrollChoreographer';
import type { Locale } from '../data/content';
import type { PreviewPlayer } from './usePreviewPlayer';
import { WaterOpticsVolume } from './WaterOpticsVolume';

const frames: Partial<Record<number, [number, number]>> = {
  285: [0, 0],
  360: [0, 36],
  150: [0, 72],
  88: [152, 72],
  36: [242, 72],
};

interface CapsuleProps {
  locale: Locale;
  player: PreviewPlayer;
  ambientPaused: boolean;
  width?: number;
  panel?: string;
  expanded?: boolean;
  onExpand?: () => void;
  trigger?: Ref<HTMLButtonElement>;
}

export function fullCapsuleWidth(track: PreviewPlayer['track'], locale: Locale) {
  return track.source || (locale === 'en' && track.id === 'alabaster') ? 360 : 285;
}

// The atlas contains actual TaskBarMediaControl renders at 3x. Each row is 36
// logical pixels tall. Rows 4–6 are the playing state, followed by the filled rail.
// Each stop uses the exact frame. Between stops keep the endcaps and
// controls at their native sizes and clip the title as the space narrows.
export function MelosCapsule({
  locale, player, ambientPaused, width, onExpand, expanded, panel, trigger,
}: CapsuleProps) {
  const id = useId();
  const { track, playing, buffering, position, volume } = player;
  const zh = locale === 'zh';
  const sheet = track.source ? track.id : track.id + '-' + locale;
  const src = './assets/capsules/' + sheet + '.png';
  const w = width ?? fullCapsuleWidth(track, locale);
  const full = w >= 204;
  const hasText = w >= 127;
  const hasPlay = w >= 72;
  const playX = full ? w - 63 : hasText ? w - 37 : (w + 11) / 2;
  const discX = hasText ? 21 : hasPlay ? (w - 29) / 2 : w / 2;
  const rail = w - (full ? 68.5 : 66);
  const ratio = Math.min(1, position / track.duration);
  const percent = (n: number) => n / w * 100 + '%';
  const actions = (x: number) => ({ left: percent(x), width: percent(24) });
  const moving = playing && !ambientPaused;
  const row = (playing || buffering) && hasPlay ? 108 : 0;
  const progressY = full ? 29 : 28.5;
  // Replace the played part of the translucent rail without doubling its alpha.
  const framePath = 'M0 0H' + w + 'V36H0Z'
    + (hasText && ratio > 0 ? 'M45 ' + progressY + 'h' + rail * ratio + 'v4H45Z' : '');
  const playLabel = buffering ? (zh ? '取消缓冲' : 'Cancel buffering')
    : playing ? (zh ? '暂停' : 'Pause') : (zh ? '播放' : 'Play');
  const description = track.title[locale] + ' · ' + track.artist;
  const expand = expanded ? (zh ? '收起播放卡片' : 'Close player') : (zh ? '展开播放卡片' : 'Open player');
  const bar = useRef<HTMLDivElement>(null);
  const [waterStart, setWaterStart] = useState<number>();
  const current = useRef(player);
  useEffect(() => { current.current = player; }, [player]);

  useEffect(() => {
    const target = bar.current!;
    let timer: number;
    let remainder = 0;
    let last = 0;
    let shifting = false;
    function wheel(e: WheelEvent) {
      if (e.ctrlKey || e.metaKey || !e.deltaY || Math.abs(e.deltaX) > Math.abs(e.deltaY) || !hasText) return;
      const preview = current.current;
      if (scrollChoreographer.scrolling) return;
      e.preventDefault();
      if (last + 220 < e.timeStamp || remainder * e.deltaY < 0 || shifting !== e.shiftKey) remainder = 0;
      last = e.timeStamp;
      shifting = e.shiftKey;
      remainder += e.deltaY * (e.deltaMode === 1 ? 34 : e.deltaMode === 2 ? 100 : 1);
      const steps = Math.trunc(remainder / 100);
      if (!steps) return;
      remainder %= 100;
      if (shifting) {
        preview.step(steps < 0 ? -1 : 1);
        return;
      }
      const before = Math.round(preview.volume * 100);
      const next = Math.max(0, Math.min(100, before - Math.max(-3, Math.min(3, steps)) * 5));
      current.current = { ...preview, volume: next / 100 };
      preview.changeVolume(next / 100);
      setWaterStart((start) => start ?? before);
      clearTimeout(timer);
      timer = window.setTimeout(() => setWaterStart(undefined), 1050);
    }
    setWaterStart(undefined);
    target.addEventListener('wheel', wheel, { passive: false });
    return () => {
      clearTimeout(timer);
      target.removeEventListener('wheel', wheel);
    };
  }, [hasText]);

  function slice(sx: number, sy: number, sw: number, x = 0, y = 0, height = 36, dw = sw) {
    return (
      <svg x={x} y={y} width={dw} height={height} overflow="hidden"
        viewBox={[sx, sy, sw, height].join(' ')} preserveAspectRatio="none">
        <use href={'#' + id} />
      </svg>
    );
  }

  const preset = frames[w];
  function nativeFrame() {
    if (preset) return slice(preset[0], row + preset[1], w);
    if (!hasText) {
      const block = hasPlay ? 59 : 30;
      const margin = (w - block) / 2;
      return (
        <>
          {slice(152, row + 72, 14.5, 0, 0, 36, margin)}
          {slice(hasPlay ? 166.5 : 245, row + 72, block, margin)}
          {slice(225.5, row + 72, 14.5, w - margin, 0, 36, margin)}
        </>
      );
    }
    const spectrum = w >= 152 && !full;
    const end = full ? 120 : 40;
    const cut = w - end - (spectrum ? 28 : 0);
    return (
      <>
        {slice(0, row + 36, cut)}
        {spectrum && slice(240, row + 36, 28, cut)}
        {full ? slice(240, row + 36, end, w - end) : slice(110, row + 72, end, w - end)}
      </>
    );
  }

  return (
    <div className="native-capsule" ref={bar} role="group" lang={track.id === 'ordinary-girl' && locale === 'en' ? 'en' : 'zh'} aria-label={description} title={description}
      style={{ aspectRatio: w + ' / 36', maxWidth: panel === 'live-taskbar-flyout' ? w + 'px' : undefined }}>
      {preset && !row && !ratio ? (
        <span className="native-frame" aria-hidden="true">
          <img loading="lazy" src={src} alt="" width={1080} height={666} draggable={false}
            style={{ width: percent(360), left: percent(-preset[0]), top: -preset[1] / 36 * 100 + '%' }} />
        </span>
      ) : (
        <svg className="native-frame" viewBox={'0 0 ' + w + ' 36'} aria-hidden="true" focusable="false">
          <defs>
            <image id={id} href={src} width={360} height={222} />
            <clipPath id={id + '-disc'}><circle cx={discX} cy={18} r={13.9} /></clipPath>
            <clipPath id={id + '-base'}><path clipRule="evenodd" d={framePath} /></clipPath>
          </defs>
          <g clipPath={'url(#' + id + '-base)'}>{nativeFrame()}</g>
          {(playing || ratio > 0) && (
            <g clipPath={'url(#' + id + '-disc)'}>
              <g key={sheet} className="native-spin" data-paused={!moving} style={{ transformOrigin: discX + 'px 18px' }}>
                {slice(6, 111, 30, discX - 15, 3, 30)}
              </g>
            </g>
          )}
          {moving && w >= 152 && [0, 1, 2, 3, 4].map((i) => (
            <g key={i} className="native-band" style={{ animationDelay: i * -.32 + 's' }}>
              {slice(300, 118, 2, w - (full ? 117 : 65) + 4 * i, 10, 16)}
            </g>
          ))}
          {hasText && ratio > 0 && slice(45, 217, 216.5 * ratio, 45, progressY, 4, rail * ratio)}
        </svg>
      )}
      {onExpand && (
        <button ref={trigger} type="button" className="native-open" aria-controls={panel}
          data-taskbar-trigger={panel === 'live-taskbar-flyout'} aria-expanded={expanded}
          title={expand} aria-label={expand + ' · ' + description} onClick={onExpand}
          style={{ width: percent(full ? playX - 26 : playX) }} />
      )}
      {full && <button className="native-action" style={actions(playX - 25)} type="button"
        aria-label={zh ? '上一首' : 'Previous track'} onClick={() => player.step(-1)} />}
      {hasPlay && (track.source ? (
        <a className="native-action" style={actions(playX)} href={track.source.url} target="_blank" rel="noreferrer"
          aria-label={zh ? '在 QQ 音乐打开' : 'Open on QQ Music'} />
      ) : (
        <button className="native-action" style={actions(playX)} type="button"
          aria-label={playLabel} title={playLabel} onClick={player.toggle} />
      ))}
      {full && <button className="native-action" style={actions(playX + 25)} type="button"
        aria-label={zh ? '下一首' : 'Next track'} onClick={() => player.step(1)} />}
      {hasText && !track.source && (
        <input className="native-progress" type="range" min={0} max={track.duration} step={.1}
          value={position} style={{ left: percent(45), width: percent(rail) }}
          aria-label={zh ? '试听进度' : 'Preview position'}
          aria-valuetext={Math.round(position) + ' / ' + Math.round(track.duration) + ' s'}
          onChange={(e) => player.seek(e.currentTarget.valueAsNumber)} />
      )}
      {waterStart !== undefined && hasText && (
        <div className="native-level" role="status" aria-label={Math.round(volume * 100) + '%'}>
          <WaterOpticsVolume embedded initialVolume={waterStart} volume={Math.round(volume * 100)} locale={locale}
            onChange={(v) => player.changeVolume(v / 100)} onToggleMute={player.toggleMute} theme="light"
            ariaLabel={zh ? '音量' : 'Volume'} ambientPaused={ambientPaused} />
        </div>
      )}
    </div>
  );
}
