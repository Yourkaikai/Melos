(() => {
  'use strict';

  const covers = {
    dusk: { index: 1, base: '#302037', center: [.19, .16], glow: '#a1543d' },
    tide: { index: 0, base: '#162638', center: [.79, .19], glow: '#46476c' },
  };
  let mesh;
  let canvas;
  let active = false;
  let unavailable = false;
  let contextLost = false;
  let lastTheme;
  let lastFrozen;
  let lastSize;
  let pendingAlbum;
  let needsStill = false;
  let loading;
  let requestedTheme;

  function loadScript(name) {
    return new Promise((resolve, reject) => {
      const script = document.createElement('script');
      script.src = 'amll/' + name;
      script.onload = resolve;
      script.onerror = () => reject(new Error(name));
      document.head.append(script);
    });
  }

  function initialize() {
    if (mesh || unavailable) return;
    if (!window.FocusAMLL || !window.previewCovers) {
      loading ??= Promise.all([loadScript('covers.js'), loadScript('focus-mesh.bundle.js')])
        .then(() => document.dispatchEvent(new CustomEvent('focusbackgroundready', { detail: requestedTheme })))
        .catch(error => { unavailable = true; console.warn('无法载入 AMLL 封面背景', error); });
      return;
    }
    canvas = document.createElement('canvas');
    canvas.setAttribute('aria-hidden', 'true');
    canvas.style.cssText = 'position:fixed;inset:0;pointer-events:none;opacity:0';
    // AMLL reuses this context. Keep the latest GPU frame available for the lyric canvas.
    const tier = document.body?.dataset?.perfTier || 'high';
    const gl = canvas.getContext('webgl', {
      antialias: false,
      preserveDrawingBuffer: true,
      powerPreference: tier === 'high' ? 'high-performance' : 'low-power',
    });
    if (!gl) {
      unavailable = true;
      return;
    }
    try {
      // AMLL reports a settled frame after the new album has finished blending.
      // A paused stage needs that frame even though its own animation loop is asleep.
      class StageAlbumRenderer extends window.FocusAMLL.MeshGradientRenderer {
        onRedraw(time, elapsed) {
          const settled = super.onRedraw(time, elapsed);
          if (settled && needsStill && !pendingAlbum && active && !document.hidden) {
            needsStill = false;
            document.dispatchEvent(new CustomEvent('focusbackgroundready', { detail: lastTheme }));
          }
          return settled;
        }
      }
      mesh = new StageAlbumRenderer(canvas);
      mesh.setFPS(30);
      mesh.setLowFreqVolume(.08);
      canvas.addEventListener('webglcontextlost', e => { if (e.target === canvas) contextLost = true; });
      canvas.addEventListener('webglcontextrestored', e => { if (e.target === canvas) contextLost = false; });
      document.body.append(canvas);
    } catch (error) {
      unavailable = true;
      gl.getExtension('WEBGL_lose_context')?.loseContext();
      console.warn('无法启动 AMLL 封面背景', error);
    }
  }

  function prepare(frame, theme) {
    requestedTheme = theme;
    initialize();
    if (!mesh) return;

    const dpr = devicePixelRatio || 1;
    const scale = Math.min(.60, 1100 / (Math.max(frame.w, frame.h) * dpr));
    const size = `${frame.w}:${frame.h}:${scale}:${dpr}`;
    const frozen = Boolean(frame.reduced || frame.paused);
    if (size !== lastSize) {
      canvas.style.width = `${frame.w}px`;
      canvas.style.height = `${frame.h}px`;
      mesh.setRenderScale(scale);
      lastSize = size;
      needsStill = frozen;
    }
    if (!active || frozen !== lastFrozen) {
      mesh.setFlowSpeed(frozen ? 0 : 6);
      mesh.setStaticMode(frozen);
      lastFrozen = frozen;
      needsStill = frozen;
    }
    if (!active) {
      active = true;
      mesh.resume();
    }
    if (lastTheme !== theme) {
      lastTheme = theme;
      needsStill = frozen;
      const source = window.previewCovers?.[covers[theme].index];
      if (source) {
        const image = new Image();
        image.src = source;
        const load = mesh.setAlbum(image);
        pendingAlbum = load;
        load.catch((error) => {
          console.warn('无法载入 AMLL 封面', error);
        }).finally(() => {
          if (pendingAlbum === load) pendingAlbum = undefined;
          if (!active) mesh?.pause();
        });
      }
    }
  }

  function drawBackground(ctx, frame, theme) {
    if (!Object.prototype.hasOwnProperty.call(covers, theme) || frame.w < 1 || frame.h < 1) return;
    if (!document.hidden) prepare(frame, theme);

    const cover = covers[theme];
    const { w, h } = frame;
    const [x, y] = cover.center;
    const gradient = ctx.createRadialGradient(w * x, h * y, 0, w * x, h * y, Math.hypot(w, h) * .68);
    gradient.addColorStop(0, cover.glow);
    gradient.addColorStop(1, cover.base);
    ctx.save();
    ctx.fillStyle = gradient;
    ctx.fillRect(0, 0, w, h);
    if (mesh && !contextLost && canvas.width && canvas.height) ctx.drawImage(canvas, 0, 0, w, h);
    ctx.restore();
  }

  function deactivate() {
    active = false;
    needsStill = false;
    mesh?.pause();
  }

  function dispose() {
    deactivate();
    const oldCanvas = canvas;
    if (mesh) {
      const gl = oldCanvas?.getContext('webgl');
      mesh.dispose();
      gl?.getExtension('WEBGL_lose_context')?.loseContext();
    }
    if (oldCanvas) {
      oldCanvas.remove();
      oldCanvas.width = oldCanvas.height = 1;
    }
    canvas = mesh = pendingAlbum = lastSize = lastTheme = undefined;
    contextLost = false;
  }

  document.addEventListener('visibilitychange', () => {
    if (document.hidden) deactivate();
  });
  window.focusAlbum = { drawBackground, deactivate, dispose };
})();
