// The old resolution stops matching even when the CSS box stays unchanged.
export function watchPixelRatio(refresh: () => void) {
  let resolution: MediaQueryList;
  function bind() {
    resolution = window.matchMedia(`(resolution: ${window.devicePixelRatio}dppx)`);
    resolution.addEventListener('change', changed);
  }
  function changed() {
    resolution.removeEventListener('change', changed);
    bind();
    refresh();
  }
  bind();
  return () => resolution.removeEventListener('change', changed);
}
