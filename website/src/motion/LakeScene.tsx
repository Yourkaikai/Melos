import { watchPixelRatio } from './watchPixelRatio';
import { memo, useEffect, useRef, useState } from 'react';
import { lakeSurface, paintHills } from './lake';

export function HorizonBackdrop({ paused }: { paused: boolean }) {
  const [film, setFilm] = useState<string>();
  const video = useRef<HTMLVideoElement>(null);
  useEffect(() => setFilm(document.documentElement.dataset.film || ''), []);

  useEffect(() => {
    const player = video.current;
    if (!film || !player || paused) return;
    let visible = false;
    const sync = () => {
      if (!visible || document.hidden) {
        player.pause();
        return;
      }
      // Leave the matching poster in place while waiting, or if autoplay is blocked.
      if (!player.hasAttribute('src')) player.src = './assets/scenes/' + film + '.mp4';
      player.muted = true;
      void player.play().catch(() => {});
    };
    const viewport = new IntersectionObserver(([entry]) => {
      visible = entry.isIntersecting;
      sync();
    });
    viewport.observe(player);
    document.addEventListener('visibilitychange', sync);
    return () => {
      player.pause();
      viewport.disconnect();
      document.removeEventListener('visibilitychange', sync);
    };
  }, [film, paused]);

  if (film === undefined) return null;
  if (!film) return <LakeScene paused={paused} />;
  return (
    <video className="horizon-film" ref={video} aria-hidden="true" muted loop playsInline
      preload="none" disablePictureInPicture
      onPlaying={e => { e.currentTarget.dataset.ready = ''; }}
      onError={e => { delete e.currentTarget.dataset.ready; }} />
  );
}

interface LakeProps {
  paused?: boolean;
  wallpaper?: boolean;
}

export const LakeScene = memo(function LakeScene({ paused = false, wallpaper = false }: LakeProps) {
  const sky = useRef<HTMLCanvasElement>(null);
  const lake = useRef<HTMLCanvasElement>(null);
  const stopped = useRef(paused);
  const refresh = useRef<() => void>(null);

  useEffect(() => {
    stopped.current = paused;
    refresh.current?.();
  }, [paused]);

  useEffect(() => {
    if (wallpaper && document.documentElement.dataset.film) return;
    const hills = sky.current!;
    const water = lake.current!;
    const landscape = hills.getContext('2d', { alpha: false });
    const surface = water.getContext('2d', { alpha: false });
    if (!landscape || !surface) return;
    let draw: ((time: number) => void) | undefined;
    let frame = 0;
    let visible = false;
    let elapsed = 0;
    let last = 0;
    const animate = (now: number) => {
      // Cap surface updates independently of screen refresh rate.
      if (now - last >= 48 && draw) {
        elapsed += Math.min(now - last, 100) / 1000;
        draw(elapsed);
        last = now;
      }
      frame = requestAnimationFrame(animate);
    };
    function sync() {
      cancelAnimationFrame(frame);
      if (wallpaper || !visible || document.hidden || stopped.current || !draw) return;
      last = performance.now();
      frame = requestAnimationFrame(animate);
    }
    const resize = () => {
      if (!visible) return;
      const width = hills.clientWidth;
      const height = hills.clientHeight;
      if (!width || !height) return;
      const scale = Math.min(window.devicePixelRatio, 2240 / width, 1300 / height);
      const w = Math.round(width * scale);
      const h = Math.round(height * scale);
      if (draw && hills.width === w && hills.height === h) return;
      hills.width = w;
      hills.height = h;
      const sun = paintHills(landscape, wallpaper);
      const detail = Math.min(scale, 1152 / width, 320 / water.clientHeight);
      water.width = Math.round(width * detail);
      water.height = Math.max(1, Math.round(water.clientHeight * detail));
      draw = lakeSurface(surface, hills, sun);
      draw(elapsed);
    };
    refresh.current = sync;
    const rescale = () => { resize(); sync(); };
    const stopWatchingScale = watchPixelRatio(rescale);
    const size = new ResizeObserver(rescale);
    size.observe(hills);
    const viewport = new IntersectionObserver(([entry]) => {
      visible = entry.isIntersecting;
      resize();
      sync();
    });
    viewport.observe(hills.parentElement!);
    document.addEventListener('visibilitychange', sync);
    return () => {
      refresh.current = null;
      cancelAnimationFrame(frame);
      stopWatchingScale();
      size.disconnect();
      viewport.disconnect();
      document.removeEventListener('visibilitychange', sync);
    };
  }, [wallpaper]);

  return (
    <div className={wallpaper ? 'squeeze-desktop__wallpaper' : 'horizon-scene'} aria-hidden="true">
      <canvas ref={sky} />
      <canvas ref={lake} />
    </div>
  );
});
