import { scrollChoreographer } from './scrollChoreographer';

function smooth(value: number) {
  const t = Math.min(1, Math.max(0, value));
  return t * t * (3 - 2 * t);
}

// offsetWidth rounds the scaled native capsule and its container separately.
// Retain fractional CSS pixels so the last moving frame fits the real slot.
function box(element: HTMLElement) {
  const { left: x, top, width: w, height: h } = element.getBoundingClientRect();
  const y = top + window.scrollY;
  return { x, y, w, h, cx: x + w / 2, cy: y + h / 2 };
}

// One continuous camera move. First crop the sky down to the desktop, then
// hand the player over to the resizable taskbar. Native scrolling stays in charge.
export function connectDesktop() {
  const hero = document.querySelector<HTMLElement>('.horizon')!;
  const scene = hero.querySelector<HTMLElement>('.horizon-view')!;
  const film = document.documentElement.dataset.film ? hero.querySelector<HTMLElement>('.horizon-media') : null;
  const player = hero.querySelector<HTMLElement>('.listen')!;
  const desktop = document.querySelector<HTMLElement>('.squeeze-desktop__wallpaper')!;
  const slot = document.querySelector<HTMLElement>('.squeeze-slot')!;
  const target = slot.querySelector<HTMLElement>('.native-capsule')!;

  function handoff(value: number) {
    hero.style.setProperty('--land', String(value));
    slot.style.setProperty('--land', String(value));
  }
  let layout: ReturnType<typeof measure> | undefined;
  let last = -1;

  function measure() {
    // Only called on resize. Restore the untransformed starting position
    // before measuring and reapply the current frame before paint.
    player.style.transform = '';
    return { start: box(hero), from: box(player), end: box(desktop), to: box(target) };
  }
  function render(y: number) {
    const { start, end, from, to } = layout ??= measure();
    // In a short viewport, let the entire bottom edge scroll into reach
    // before the handoff starts to fade the controls or move the capsule.
    const begin = start.y + Math.max(0, start.h - window.innerHeight);
    const travel = Math.max(1, end.y - begin - 96);
    const p = Math.min(1, Math.max(0, (y - begin) / travel));
    if (p === last) return;
    last = p;

    // Ease into a 32px gutter below the header. Follow the document again
    // when the desktop reaches that position, including on reverse scroll.
    const gutter = 96 * smooth(p / .65);
    const top = Math.min(end.y, y + gutter);
    const bottom = Math.min(end.y + end.h, y + start.h);
    const frame = smooth(p / .72);
    const width = start.w + (end.w - start.w) * frame;
    const height = Math.max(end.h, bottom - top);
    const radius = (start.w <= 760 ? 16 : 24) * frame;
    hero.toggleAttribute('data-away', p > .28);
    hero.toggleAttribute('data-framed', gutter > 32);
    hero.style.setProperty('--exit', String(smooth(p / .35)));

    // Keep a single, uncropped 16:9 shot running inside the moving aperture.
    // A portrait viewport reveals the sides of the film as it narrows in height.
    const scale = film ? 1 : Math.max(width / start.w, height / start.h);
    const insetX = Math.max(0, (start.w - width / scale) / 2);
    const insetY = Math.max(0, (start.h - height / scale) / 2);
    scene.style.transform = p ? `translate3d(0,${top + height / 2 - start.cy}px,0) scale(${scale})` : '';
    scene.style.clipPath = p ? `inset(${insetY}px ${insetX}px round ${radius / scale}px ${radius / scale}px 0 0)` : '';
    if (film) {
      const zoom = Math.max(width, height * 16 / 9) / Math.max(start.w, start.h * 16 / 9);
      film.style.transform = p ? `translate(-50%, -50%) scale(${zoom})` : '';
      scene.style.setProperty('--frame', String(frame));
    } else {
      scene.style.opacity = String(1 - smooth((p - .85) / .15));
    }

    const approach = smooth((p - .07) / .65);
    const size = 1 + (Math.min(to.w / from.w, to.h / from.h) - 1) * approach;
    const dx = (to.cx - from.cx) * approach;
    const home = from.cy + (y - begin) * .62;
    const dy = home + (to.cy - home) * approach - from.cy;
    player.style.transform = p && p < 1 ? `translate3d(${dx}px,${dy}px,0) scale(${size})` : '';

    // Switch identical translucent sprites at rest. Crossfading them would
    // dim the glass. A manually resized slot needs a two-step dissolve.
    const match = Math.abs(from.w / from.h - to.w / to.h) < .02;
    const landed = p >= .73;
    hero.toggleAttribute('data-landed', landed);
    slot.toggleAttribute('data-arriving', !landed);
    handoff(match ? Number(landed) : smooth((p - .73) / .11));
    player.style.opacity = match ? '' : String(1 - smooth((p - .61) / .12));
    slot.style.setProperty('--measure', String(smooth((p - .74) / .15)));
  }

  const observer = new ResizeObserver(() => {
    layout = undefined;
    last = -1;
    render(window.scrollY);
  });
  for (const el of [scene, player, desktop, target]) observer.observe(el);
  const unsubscribe = scrollChoreographer.subscribe(state => render(state.scrollY));
  return () => {
    unsubscribe();
    observer.disconnect();
    hero.removeAttribute('data-away');
    hero.removeAttribute('data-framed');
    hero.removeAttribute('data-landed');
    slot.removeAttribute('data-arriving');
    slot.style.removeProperty('--measure');
    scene.style.removeProperty('--frame');
    scene.style.opacity = '';
    if (film) film.style.transform = '';
    hero.style.removeProperty('--exit');
    hero.style.removeProperty('--land');
    slot.style.removeProperty('--land');
    scene.style.transform = scene.style.clipPath = player.style.transform = player.style.opacity = '';
  };
}
