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
  let lastFlow;
  let lastSize;
  let pendingAlbum;
  let needsStill = false;
  let loading;
  let requestedTheme;
  let lastSource;

  // The panel supplies the actual projected colours, including album editions.
  // Silk can change both its surface and ink. The other shaders retain their
  // original tonal structure (paper, stars, water, etc.).
  let paletteKey = '';
  let sourcePalette = null;
  let sleeveSource = '';
  let light;
  let albumSilk;
  let fade;
  let lightLayer;
  let cachedLight;
  let cachedMaterial;
  let film;
  let sceneFade;
  const duration = 1400;
  const mix = (a, b, k) => a.map((c, i) => c + (b[i] - c) * k);
  const luma = ([r, g, b]) => .213 * r + .715 * g + .072 * b;
  const rgb = hex => [1, 3, 5].map(i => parseInt(hex.slice(i, i + 2), 16) / 255);

  // Re-light a sampled hue without clipping saturated highlights or crushing
  // the subtle colour shifts in the shadows.
  function atLevel(color, level) {
    const y = luma(color);
    const gain = Math.min(1.55, level / Math.max(.001, y - Math.min(...color)),
      (1 - level) / Math.max(.001, Math.max(...color) - y));
    return color.map(c => level + (c - y) * gain);
  }

  const hex = color => '#' + color.map(c => Math.round(c * 255).toString(16).padStart(2, '0')).join('');

  function silkPalette(palette, accent, dark, bright) {
    const mid = rgb(palette.mid);
    const paper = palette.light;
    if (typeof paper !== 'boolean' || !/^#[0-9a-f]{6}$/i.test(palette.ink)) return null;
    const ink = rgb(palette.ink);
    if (paper !== (luma(ink) < luma(mid))) return null;

    // Keep the approved blush folds and ivory crest for light rose sleeves.
    const [r, g, b] = mid;
    if (paper && r > b && b > g && r - g > .07) {
      return {
        paper, colors: [mix(rgb('#fa8db3'), mid, .22), mix(mid, rgb('#fff7f5'), .28), rgb('#fffefd')],
        pocketTint: rgb('#fff5f4'),
        ink: { stops: ['#602337', '#792e49', '#8c3953'], shadow: 'rgba(255,248,246,.6)',
          rim: '#ae496a', etch: 'rgba(255,252,252,.45)' },
      };
    }

    // Separate the brightness of a fold from its hue. Avoid reintroducing the
    // preset's indigo into a neutral sleeve or black into a pale one.
    const tint = (color, y, amount) => mix([y, y, y], atLevel(color, y), amount);
    if (paper) {
      const fold = tint(mix(dark, accent, .56), .715, .72);
      const body = tint(mid, .865, .83);
      const crest = tint(bright, .985, .58);
      return {
        paper, colors: [fold, body, crest], pocketTint: mix(body, crest, .75),
        ink: { stops: [.17, .21, .255].map(y => hex(tint(ink, y, .66))),
          shadow: 'rgba(255,255,255,.6)', rim: hex(tint(ink, .36, .68)), etch: 'rgba(255,255,255,.45)' },
      };
    }
    const shadow = tint(dark, .06, .82);
    const body = tint(mid, Math.max(.155, Math.min(.24, luma(mid))), .8);
    const sheen = tint(mix(bright, accent, .72), .53, .72);
    return {
      paper, colors: [shadow, body, sheen], pocketTint: shadow,
      ink: { stops: [.965, .92, .84].map(y => hex(tint(ink, y, .44))),
        shadow: 'rgba(8,8,12,.66)', rim: hex(tint(ink, .96, .65)), etch: 'rgba(8,8,12,.5)' },
    };
  }

  function silkFor(stage) {
    return stage?.engine === 'gradflow' && stage.shaderType === 'silk' ? albumSilk : null;
  }

  function recolor(colors, stage) {
    if (!light) return colors;
    const silk = silkFor(stage);
    const ranked = [0, 1, 2].sort((a, b) => luma(colors[a]) - luma(colors[b]));
    return colors.map((color, i) => {
      const role = ranked.indexOf(i);
      if (silk) return silk.colors[role];
      const next = atLevel(light.colors[role], luma(color));
      return mix(color, next, role === 0 ? .76 : .82);
    });
  }

  function sampleLight(now, reduced = false) {
    // A reduced-motion frame commits the destination. Re-enabling animation
    // must not reveal an earlier frame of the dissolve on a paused stage.
    if (reduced) fade = null;
    if (!fade) return light;
    const t = (now - fade.start) / duration;
    if (t >= 1) {
      fade = null;
      return light;
    }
    const { from, to } = fade;
    const k = t * t * (3 - 2 * t);
    return {
      colors: from.colors.map((c, i) => mix(c, to.colors[i], k)),
      paper: from.paper + (to.paper - from.paper) * k,
      opacity: from.opacity + (to.opacity - from.opacity) * k,
    };
  }

  function setPalette(palette, src, stage, instant) {
    const fields = palette ? [palette.start, palette.mid, palette.end, palette.accent] : null;
    const key = fields?.every(s => /^#[0-9a-f]{6}$/i.test(s)) ? fields.join('') + palette.light + palette.ink : '';
    const source = typeof src === 'string' && src.startsWith('data:image/jpeg;base64,') ? src : '';
    if (paletteKey === key && sleeveSource === source) return false;
    sleeveSource = source;
    if (paletteKey === key) return true;
    paletteKey = key;
    sourcePalette = key && typeof palette.light === 'boolean' && /^#[0-9a-f]{6}$/i.test(palette.ink)
      ? Object.freeze({ ...palette }) : null;
    const now = performance.now();
    const previous = sampleLight(now);
    light = null;
    albumSilk = null;
    if (key) {
      const [dark, body, bright] = fields.slice(0, 3).map(rgb).sort((a, b) => luma(a) - luma(b));
      const accent = rgb(palette.accent);
      light = { colors: [dark, mix(body, accent, .4), mix(bright, accent, .25), accent],
        paper: palette.light ? 1 : 0, opacity: 1 };
      albumSilk = silkPalette(palette, accent, dark, bright);
    }
    const off = { ...(light || previous), opacity: 0 };
    fade = instant || document.hidden || stage.engine === 'picture'
      ? null : { start: now, from: previous || off, to: light || off };
    if (stage.engine === 'gradflow' && !document.hidden) window.focusGradFlow.setStage(stage, instant);
    return true;
  }

  // A pigment can be a dark mass in the fog and a highlight on a strand.
  // Each renderer controls the exposure and how much of its native hue remains.
  // Hold the same reference after a fade, so textures need no idle repaints.
  function material(reduced) {
    const current = sampleLight(performance.now(), reduced);
    if (!current || !current.opacity) return null;
    if (cachedMaterial?.current !== current) {
      cachedMaterial = {
        current,
        value: {
          amount: current.opacity,
          paper: current.paper,
          tone(base, role, level, strength = 1) {
            // Pastel sleeves keep their soft shadows. Projecting their full
            // chroma into the deepest values turns blush into saturated red.
            const depth = Math.max(0, 1 - level / .6);
            const chroma = 1 - depth * (.24 + .48 * current.paper);
            const tint = mix([level, level, level], atLevel(current.colors[role], level), chroma);
            return hex(mix(rgb(base), tint, strength * current.opacity));
          },
        },
      };
    }
    return cachedMaterial.value;
  }

  // Only the video plane and the album mesh need an extra compositing pass.
  // The former takes colour from a reflected sky, the latter keeps its centre
  // in shadow for the lyrics even when a very bright sleeve fills the mesh.
  function lightFor(engine, reduced) {
    const current = sampleLight(performance.now(), reduced);
    if (!current) return null;
    if (cachedLight?.current === current && cachedLight.engine === engine) return lightLayer;
    if (!lightLayer) {
      lightLayer = document.createElement('canvas');
      lightLayer.width = 320;
      lightLayer.height = 180;
    }
    const g = lightLayer.getContext('2d');
    const [dark, , , accent] = current.colors;
    g.clearRect(0, 0, lightLayer.width, lightLayer.height);
    g.save();
    g.scale(lightLayer.width, lightLayer.height);
    g.globalAlpha = current.opacity;
    function pool(x, y, radius, color, opacity) {
      const ramp = g.createRadialGradient(x, y, 0, x, y, radius);
      const channels = color.map(v => Math.round(v * 255)).join(',');
      ramp.addColorStop(0, 'rgba(' + channels + ',' + opacity + ')');
      ramp.addColorStop(1, 'rgba(' + channels + ',0)');
      g.fillStyle = ramp;
      g.fillRect(0, 0, 1, 1);
    }
    if (engine === 'sea') {
      // One reflection across the water. Bound the album contribution before
      // compositing so even opposing reds cannot turn the shallows purple.
      const sky = mix(rgb('#b4e1ed'), atLevel(accent, .8), .34);
      pool(.2, -.21, 1.58, sky, .94);
    } else {
      pool(.5, .48, .66, mix([.08,.08,.11], atLevel(dark, .09), .68 - .35 * current.paper), .52);
    }
    g.restore();
    cachedLight = { current, engine };
    return lightLayer;
  }

  function applyLight(ctx, frame, stage) {
    if (stage.engine !== 'amll') return;
    const layer = lightFor(stage.engine, frame.reduced);
    if (layer) ctx.drawImage(layer, 0, 0, frame.w, frame.h);
  }

  function isTransitioning() {
    return Boolean(sceneFade || (fade && performance.now() - fade.start < duration));
  }

  function resumeAfterPhoto(ms) {
    if (fade) fade.start += ms;
    if (sceneFade) sceneFade.start += ms;
  }

  function loadScript(name) {
    return new Promise((resolve, reject) => {
      const script = document.createElement('script');
      script.src = 'amll/' + name + '?v=20261228-mode';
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
        pause() {
          super.pause();
          this.lastFrameTime = NaN;
        }
        onRedraw(time, elapsed) {
          // Never spend an entire cover transition in the first frame after a stall.
          if (elapsed > 100) {
            if (Number.isFinite(this.flowSpeed))
              time = this.frameTime = time - (elapsed - 100) * this.flowSpeed;
            elapsed = 100;
          }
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
      canvas.addEventListener('webglcontextrestored', e => { if (e.target === canvas) {
        contextLost = false;
        lastSource = undefined;
        // The FBO is still empty here. Let onRedraw publish a settled frame.
        needsStill = active;
        if (!active) mesh?.pause();
      } });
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
    const { kick = 0, drive = 0, energy = 0 } = frame.music || {};
    // The source mesh has a bass input of its own. Film responds slowly to
    // the phrase; water rolls forward on the downbeat.
    const tide = theme === 'tide';
    const flow = frozen ? 0 : (6 + (tide ? 7.8 : 5.9)*drive + (tide ? 3.8*kick : 1.8*energy)) * (frame.flow ?? 1);
    if (!frame.paused || frame.reduced || !frame.music)
      mesh.setLowFreqVolume(frame.reduced ? .08 : .08 + (tide ? .59*kick : .27*energy + .23*kick) + .3*drive);
    if (!active || flow !== lastFlow) {
      mesh.setFlowSpeed(flow);
      lastFlow = flow;
    }
    if (!active || frozen !== lastFrozen) {
      mesh.setStaticMode(frozen);
      lastFrozen = frozen;
      needsStill = frozen;
    }
    if (!active) {
      active = true;
      mesh.resume();
    }
    lastTheme = theme;
    const source = sleeveSource || window.previewCovers?.[covers[theme].index];
    if (!contextLost && lastSource !== source) {
      lastSource = source;
      needsStill = frozen;
      if (source) {
        const renderer = mesh;
        const fallback = window.previewCovers?.[covers[theme].index];
        async function submit(url) {
          const image = new Image();
          image.src = url;
          if (image.decode) await image.decode();
          if (image.complete && !image.naturalWidth) throw new Error('Empty album image');
          if (renderer === mesh && lastSource === source) await renderer.setAlbum(image);
        }
        const load = submit(source).catch(error => {
          if (fallback && fallback !== source && renderer === mesh && lastSource === source) return submit(fallback);
          throw error;
        });
        pendingAlbum = load;
        load.catch((error) => {
          if (pendingAlbum === load) lastSource = undefined;
          console.warn('无法载入 AMLL 封面', error);
        }).finally(() => {
          if (pendingAlbum !== load) return;
          pendingAlbum = undefined;
          if (!active) mesh?.pause();
          else if (needsStill) mesh?.resume();
        });
      }
    }
  }

  function drawBackground(ctx, frame, theme) {
    if (!Object.prototype.hasOwnProperty.call(covers, theme) || frame.w < 1 || frame.h < 1) return;
    if (!document.hidden) prepare(frame, theme);

    // Tide and dusk can now share one live sleeve. Blend their two distinct
    // surface treatments even when AMLL has no new image to transition to.
    const target = theme === 'dusk' ? 1 : 0;
    const now = performance.now();
    if (frame.reduced || film == null || film === target) {
      film = target;
      sceneFade = null;
    } else {
      if (sceneFade?.target !== target) sceneFade = { start: now, from: film, target };
      const t = Math.min(1, (now - sceneFade.start) / duration);
      film = sceneFade.from + (target - sceneFade.from) * t * t * (3 - 2 * t);
      if (t >= 1) sceneFade = null;
    }
    frame.filmAmount = film;
    const pigments = frame.coverLight = material(frame.reduced);
    const cover = covers[theme];
    const { w, h } = frame;
    const [x, y] = sceneFade ? mix(covers.tide.center, covers.dusk.center, film) : cover.center;
    const gradient = ctx.createRadialGradient(w * x, h * y, 0, w * x, h * y, Math.hypot(w, h) * .68);
    const tint = part => {
      const glow = part === 'glow';
      // Keep the bank in shadow when a pale cover arrives. The horizon and
      // the fold catch different amounts of that light.
      const lift = (pigments?.paper || 0) * (glow ? .16 : .045);
      const cold = pigments?.tone(covers.tide[part], glow ? 2 : 0, (glow ? .36 : .12) + lift, glow ? .25 : .13) || covers.tide[part];
      const warm = pigments?.tone(covers.dusk[part], glow ? 3 : 1, (glow ? .48 : .14) + lift, glow ? .69 : .46) || covers.dusk[part];
      return sceneFade ? hex(mix(rgb(cold), rgb(warm), film)) : (film ? warm : cold);
    };
    gradient.addColorStop(0, tint('glow'));
    gradient.addColorStop(1, tint('base'));
    ctx.save();
    ctx.fillStyle = gradient;
    ctx.fillRect(0, 0, w, h);
    if (mesh && !contextLost && canvas.width && canvas.height) {
      if (pigments) ctx.globalAlpha *= 1 - (.79 - .34 * film) * pigments.amount;
      ctx.drawImage(canvas, 0, 0, w, h);
    }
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
    canvas = mesh = pendingAlbum = lastSize = lastTheme = lastSource = undefined;
    if (lightLayer) lightLayer.width = lightLayer.height = 1;
    film = sceneFade = lightLayer = cachedLight = cachedMaterial = undefined;
    contextLost = false;
  }

  document.addEventListener('visibilitychange', () => {
    if (document.hidden) deactivate();
  });
  window.focusAlbum = { releaseSleeve() { sleeveSource = ""; }, setPalette, getPalette: () => sourcePalette, silkFor, recolor, applyLight, lightFor, material,
    isTransitioning, resumeAfterPhoto, drawBackground, deactivate, dispose };
})();
