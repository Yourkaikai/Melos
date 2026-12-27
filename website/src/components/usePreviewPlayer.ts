import { useCallback, useEffect, useRef, useState } from 'react';
import { DEMO_TRACKS, type TrackId } from '../data/content';

export function usePreviewPlayer() {
  const audio = useRef<HTMLAudioElement>(null);
  const lastVolume = useRef(0.65);
  const currentIndex = useRef(0);
  const pendingSeek = useRef<number | null>(null);
  const [index, setIndex] = useState(0);
  const [playing, setPlaying] = useState(false);
  const [buffering, setBuffering] = useState(false);
  const [position, setPosition] = useState(0);
  const [volume, setVolume] = useState(lastVolume.current);
  const [repeat, setRepeat] = useState(false);
  const [error, setError] = useState(false);
  const track = DEMO_TRACKS[index];

  useEffect(() => {
    const player = audio.current;
    if (!player) return;
    player.volume = lastVolume.current;
    if (!DEMO_TRACKS[0].source) player.src = './assets/' + DEMO_TRACKS[0].id + '.mp3';

    const sync = () => {
      if (pendingSeek.current === null && player.hasAttribute('src')) setPosition(player.currentTime);
    };
    const started = () => {
      if (!player.hasAttribute('src') || player.paused) return;
      setPlaying(true);
      setBuffering(false);
      setError(false);
      document.dispatchEvent(new CustomEvent('melos:preview-play', { detail: 'record' }));
    };
    const stalled = () => {
      if (!player.paused && player.readyState < HTMLMediaElement.HAVE_FUTURE_DATA) {
        setPlaying(false);
        setBuffering(true);
      }
    };
    const stopped = () => {
      if (!player.paused && !player.ended) return;
      setPlaying(false);
      setBuffering(false);
    };
    const failed = () => {
      if (!player.error || !player.hasAttribute('src')) return;
      player.pause();
      setError(true);
      setPlaying(false);
      setBuffering(false);
    };
    const other = (event: Event) => {
      if ((event as CustomEvent).detail !== 'record') player.pause();
    };
    const hidden = () => {
      if (document.hidden) player.pause();
    };

    const events = {
      loadedmetadata: () => {
        if (pendingSeek.current === null || !player.hasAttribute('src') || player.readyState < 1) return;
        player.currentTime = pendingSeek.current;
        pendingSeek.current = null;
        sync();
      },
      timeupdate: sync,
      playing: started,
      waiting: stalled,
      pause: stopped,
      ended: stopped,
      error: failed,
    };
    Object.entries(events).forEach(([event, handler]) => player.addEventListener(event, handler));
    document.addEventListener('melos:preview-play', other);
    document.addEventListener('visibilitychange', hidden);
    return () => {
      player.pause();
      Object.entries(events).forEach(([event, handler]) => player.removeEventListener(event, handler));
      document.removeEventListener('melos:preview-play', other);
      document.removeEventListener('visibilitychange', hidden);
    };
  }, []);

  const play = useCallback(() => {
    const player = audio.current;
    const source = player?.getAttribute('src');
    if (!player || !source) return;
    if (player.error) player.load();
    setError(false);
    setBuffering(true);
    void player.play().catch((reason: DOMException) => {
      if (reason.name === 'AbortError' || player.getAttribute('src') !== source || !player.paused) return;
      setError(true);
      setPlaying(false);
      setBuffering(false);
    });
  }, []);

  const select = useCallback((id: TrackId) => {
    const next = DEMO_TRACKS.findIndex((item) => item.id === id);
    const player = audio.current;
    if (!player || next === currentIndex.current || next < 0) return;

    const continuePlaying = !player.paused && !player.ended && !player.error;
    const nextTrack = DEMO_TRACKS[next];
    pendingSeek.current = null;
    currentIndex.current = next;
    setIndex(next);
    setPlaying(false);
    setBuffering(false);
    setPosition(0);
    setError(false);

    if (nextTrack.source) {
      player.pause();
      player.removeAttribute('src');
      player.load();
    } else {
      player.src = './assets/' + id + '.mp3';
      if (continuePlaying) play();
    }
  }, [play]);

  function step(direction: number) {
    // The linked QQ Music sleeve is selectable in the gallery but has no local audio.
    const tracks = DEMO_TRACKS.filter((item) => !item.source);
    if (!tracks.length) return;
    const current = tracks.indexOf(DEMO_TRACKS[currentIndex.current]);
    const next = current < 0 ? (direction > 0 ? 0 : tracks.length - 1) : (current + direction + tracks.length) % tracks.length;
    select(tracks[next].id);
  }

  function seek(seconds: number) {
    const player = audio.current;
    if (!player?.hasAttribute('src')) return;
    const next = Math.max(0, Math.min(seconds, track.duration));
    if (player.readyState < 1 || player.error) pendingSeek.current = next;
    else {
      pendingSeek.current = null;
      player.currentTime = next;
    }
    setPosition(next);
  }

  const changeVolume = useCallback((value: number) => {
    if (value > 0) lastVolume.current = value;
    if (audio.current) {
      audio.current.muted = value === 0;
      audio.current.volume = value;
    }
    setVolume(value);
  }, []);

  return {
    audio,
    track,
    playing,
    buffering,
    position,
    volume,
    repeat,
    error,
    select,
    step,
    seek,
    toggle: () => {
      const player = audio.current;
      if (!player?.hasAttribute('src')) return;
      if (player.paused || player.error) play();
      else player.pause();
    },
    changeVolume,
    toggleMute: () => changeVolume(volume === 0 ? lastVolume.current : 0),
    toggleRepeat: () => setRepeat((value) => !value),
  };
}
export type PreviewPlayer = ReturnType<typeof usePreviewPlayer>;
