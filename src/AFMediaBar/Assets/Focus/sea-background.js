(() => {
  'use strict';

  const VERSION = '20261227-focus';
  const { poster: posterPath, swatch } = window.focusCatalog.STAGE_MAP.sea;
  const hd = { poster: posterPath, video: `sea/water.mp4?v=${VERSION}` };
  const uhd = { poster: `sea/water-4k.webp?v=${VERSION}`, video: `sea/water-4k.mp4?v=${VERSION}` };

  const bgWrap = document.querySelector('.stage-bg-wrap');
  const bgCanvas = document.querySelector('#bg-canvas');

  let layerEl = null;
  let posterEl = null;
  let bridgeCanvas = null;
  let reflection = null;
  let caustics = null;
  let daylight = '';
  let gleam = 0, driftX = 0, driftY = 0;
  let video = null;

  let activeTier = null;
  let loadedPosterUrl = '';
  let pendingTime = null;
  let playbackRequested = false;
  let active = false;
  let generation = 0, retries = 0, retryTimer = 0;
  let failedUhd = false, failedHd = false, awaitingSource = false;
  let reducedState = false;

  // Static 192x108 refraction cache sourced only from the poster image so the live
  // hardware-composited <video> is never read back into 2D Canvas during playback.
  const refractCanvas = document.createElement('canvas');
  refractCanvas.width = 192;
  refractCanvas.height = 108;
  const refractCtx = refractCanvas.getContext('2d', { alpha: false });
  let refractKey = '';

  function notifyReady() {
    document.dispatchEvent(new CustomEvent('focusbackgroundready', { detail: 'sea' }));
  }

  function ensureLayer() {
    if (layerEl) return;
    layerEl = document.createElement('div');
    layerEl.className = 'sea-stage-layer';
    layerEl.setAttribute('aria-hidden', 'true');

    posterEl = document.createElement('img');
    posterEl.className = 'sea-stage-poster';
    posterEl.alt = '';
    posterEl.decoding = 'async';
    posterEl.addEventListener('load', notifyReady);

    video = document.createElement('video');
    video.className = 'sea-stage-video';
    video.muted = true;
    video.defaultMuted = true;
    video.playsInline = true;
    video.loop = true;
    video.preload = 'auto';
    video.disablePictureInPicture = true;
    video.disableRemotePlayback = true;
    video.setAttribute('aria-hidden', 'true');
    video.addEventListener('loadedmetadata', () => {
      awaitingSource = false;
      restoreVideoTime();
    });
    video.addEventListener('loadeddata', onMediaReady);
    video.addEventListener('playing', syncPlayingState);
    video.addEventListener('seeked', onMediaReady);
    video.addEventListener('error', onMediaError);

    layerEl.append(posterEl, video);
    if (bgWrap && bgCanvas) bgWrap.insertBefore(layerEl, bgCanvas);
    else if (bgWrap) bgWrap.append(layerEl);
  }

  function clearBridge() {
    if (bridgeCanvas) {
      bridgeCanvas.width = bridgeCanvas.height = 1;
      bridgeCanvas.remove();
      bridgeCanvas = null;
    }
  }

  function captureBridge() {
    if (!layerEl || !hasVideoFrame()) return;
    clearBridge();
    const scale = Math.min(1, 1280 / video.videoWidth, 720 / video.videoHeight);
    bridgeCanvas = document.createElement('canvas');
    bridgeCanvas.className = 'sea-stage-bridge';
    bridgeCanvas.width = Math.max(1, Math.round(video.videoWidth * scale));
    bridgeCanvas.height = Math.max(1, Math.round(video.videoHeight * scale));
    const ctx = bridgeCanvas.getContext('2d', { alpha: false });
    ctx.drawImage(video, 0, 0, bridgeCanvas.width, bridgeCanvas.height);
    layerEl.insertBefore(bridgeCanvas, video);
  }

  function hasVideoFrame() {
    return (
      !awaitingSource && pendingTime === null &&
      video && !video.error &&
      video.readyState >= HTMLMediaElement.HAVE_CURRENT_DATA &&
      video.videoWidth > 0 &&
      !video.seeking
    );
  }

  function syncPlayingState() {
    if (!layerEl) return;
    const showVideo = active && !reducedState && hasVideoFrame();
    layerEl.classList.toggle('is-playing', Boolean(showVideo));
    if (showVideo) clearBridge();
  }

  function restoreVideoTime() {
    if (awaitingSource || !video || pendingTime === null || !Number.isFinite(video.duration) || video.duration <= 0) return;
    const time = Math.min(pendingTime, Math.max(0, video.duration - 0.04));
    for (let i = 0; i < video.seekable.length; i++) {
      if (video.seekable.start(i) <= time && video.seekable.end(i) >= time) {
        pendingTime = null;
        video.currentTime = time;
        return;
      }
    }
    if (video.readyState >= HTMLMediaElement.HAVE_CURRENT_DATA) {
      pendingTime = null;
    }
  }

  function onMediaReady() {
    restoreVideoTime();
    syncPlayingState();
    notifyReady();
  }

  function onMediaError() {
    if (!active || !activeTier) return;
    suspend();
    if (activeTier === uhd) {
      failedUhd = true;
      if (!reducedState && !document.hidden) play(hd);
      return;
    }
    failedHd = true;
    pendingTime = null;
    clearBridge();
    syncPlayingState();
    notifyReady();
  }

  function chooseTier(frame) {
    const tier = document.body?.dataset?.perfTier || 'high';
    if (failedUhd || tier === 'minimal' || tier === 'efficiency' || tier === 'balanced') return hd;
    const dpr = window.devicePixelRatio || 1;
    const pw = frame.w * dpr;
    const ph = frame.h * dpr;
    return pw > 2880 || ph > 1620 ? uhd : hd;
  }

  function syncPoster(tier) {
    if (!posterEl || loadedPosterUrl === tier.poster) return;
    loadedPosterUrl = tier.poster;
    posterEl.src = tier.poster;
  }

  function play(tier) {
    ensureLayer();
    active = true;
    layerEl.hidden = false;
    syncPoster(tier);

    if (activeTier !== tier) {
      const prevTime = pendingTime ?? (video.currentTime || 0);
      if (activeTier && hasVideoFrame()) captureBridge();
      suspend();
      pendingTime = prevTime > 0.04 ? prevTime : null;
      activeTier = tier;
      awaitingSource = true;
      retries = 0;
      syncPlayingState();
      video.src = tier.video;
    }

    if (!playbackRequested && !retryTimer && !failedHd) {
      playbackRequested = true;
      const request = ++generation;
      video.play().then(() => {
        if (request === generation) retries = 0;
      }).catch(() => {
        if (request !== generation) return;
        playbackRequested = false;
        if (video.error || ++retries > 2) return onMediaError();
        retryTimer = setTimeout(() => {
          retryTimer = 0;
          if (request === generation && active && !document.hidden) play(tier);
        }, 500 * retries);
      });
    }
    syncPlayingState();
  }

  function suspend() {
    generation++;
    if (retryTimer) clearTimeout(retryTimer);
    retryTimer = 0;
    if (!playbackRequested || !video) return;
    playbackRequested = false;
    video.pause();
  }

  function deactivate() {
    active = false;
    suspend();
    clearBridge();
    reflection?.remove();
    reflection = null;
    if (caustics) caustics.width = caustics.height = 1;
    caustics?.remove();
    caustics = null;
    gleam = 0;
    failedUhd = failedHd = awaitingSource = false;
    activeTier = null;
    pendingTime = null;
    refractKey = '';
    if (posterEl) {
      posterEl.removeAttribute('src');
      loadedPosterUrl = '';
    }
    if (video) {
      video.removeAttribute('src');
      video.load();
    }
    if (layerEl) {
      layerEl.classList.remove('is-playing');
      layerEl.hidden = true;
    }
  }

  function drawCover(ctx, source, w, h) {
    const sw = source?.videoWidth || source?.naturalWidth || source?.width;
    const sh = source?.videoHeight || source?.naturalHeight || source?.height;
    if (!sw || !sh) return false;
    const scale = Math.max(w / sw, h / sh);
    const cropW = w / scale;
    const cropH = h / scale;
    ctx.drawImage(source, (sw - cropW) / 2, (sh - cropH) / 2, cropW, cropH, 0, 0, w, h);
    return true;
  }

  function updateRefractionCache(frame) {
    if (!posterEl?.naturalWidth) return null;
    const key = `${loadedPosterUrl}|${frame.w}x${frame.h}`;
    if (refractKey === key) return refractCanvas;

    const sw = posterEl.naturalWidth;
    const sh = posterEl.naturalHeight;
    const scale = Math.max(frame.w / sw, frame.h / sh);
    const cropW = frame.w / scale;
    const cropH = frame.h / scale;
    refractCtx.drawImage(
      posterEl,
      (sw - cropW) / 2,
      (sh - cropH) / 2,
      cropW,
      cropH,
      0,
      0,
      refractCanvas.width,
      refractCanvas.height,
    );
    refractKey = key;
    return refractCanvas;
  }

  // A pair of crossing ripples concentrates light on the shallows. Generate
  // the small texture once and leave the native 4K video on the compositor.
  function makeCaustics() {
    const surface = document.createElement('canvas');
    const w = surface.width = 420, h = surface.height = 256;
    const g = surface.getContext('2d');
    const image = g.createImageData(w, h);
    for (let y = 0; y < h; y++) {
      for (let x = 0; x < w; x++) {
        const u = x / w, v = y / h;
        const a = u * 31 + v * 12 + 2.8*Math.sin(15*v + u*6);
        const b = v * 37 - u * 14 + 2.2*Math.sin(17*u - v*7);
        const ridge = Math.sin(a + Math.cos(b)) + Math.sin(b + .7*Math.sin(a));
        const edge = Math.min(1, Math.hypot(u-.5, (v-.5)*1.6)*1.75);
        const i = (x + y*w)*4;
        image.data[i] = 208;
        image.data[i+1] = 251;
        image.data[i+2] = 255;
        image.data[i+3] = 255*edge*edge / (1 + 32*ridge*ridge);
      }
    }
    g.putImageData(image, 0, 0);
    surface.style.cssText = 'position:absolute;inset:-9%;width:118%;height:118%;mix-blend-mode:screen';
    layerEl.append(surface);
    return surface;
  }

  function sunlight(frame) {
    const m = !frame.reduced && frame.music;
    // Keep the music in the native ripples. Even a full chorus only adds a
    // faint second reflection at the edges, never another grid over the words.
    gleam = m ? .04*m.energy + .09*m.spark + .08*m.kick + .21*m.drive : 0;
    if (gleam < .004) {
      if (caustics) caustics.style.opacity = '0';
      return;
    }
    caustics ??= makeCaustics();
    const t = frame.current ?? frame.t;
    driftX = .048*Math.sin(t*.29) + .019*m.drive*Math.sin(t*.84);
    driftY = .039*Math.sin(t*.37 + 1.3) - .012*m.kick + .019*m.drive*Math.cos(t*.84);
    caustics.style.opacity = gleam.toFixed(3);
    caustics.style.transform = 'translate(' + (driftX*100).toFixed(2) + '%, ' + (driftY*100).toFixed(2) + '%)';
  }

  function drawSnapshot(ctx, w, h) {
    const source = !reducedState && hasVideoFrame()
      ? video
      : (bridgeCanvas || (posterEl?.naturalWidth ? posterEl : null));
    if (drawCover(ctx, source, w, h)) {
      if (reflection) {
        ctx.save();
        ctx.globalCompositeOperation = 'color';
        ctx.drawImage(reflection, 0, 0, w, h);
        ctx.restore();
      }
      if (caustics && gleam >= .004) {
        ctx.save();
        ctx.globalCompositeOperation = 'screen';
        ctx.globalAlpha = gleam;
        ctx.drawImage(caustics, w*(1.18*driftX-.09), h*(1.18*driftY-.09), w*1.18, h*1.18);
        ctx.restore();
      }
      ctx.save();
      ctx.fillStyle = daylight;
      ctx.fillRect(0, 0, w, h);
      ctx.restore();
      return true;
    }

    const fallback = ctx.createLinearGradient(0, 0, w, h);
    fallback.addColorStop(0, swatch[0]);
    fallback.addColorStop(0.48, swatch[1]);
    fallback.addColorStop(1, swatch[2]);
    ctx.fillStyle = fallback;
    ctx.fillRect(0, 0, w, h);
    return false;
  }

  function drawBackground(_ctx, frame) {
    ensureLayer();
    active = true;
    reducedState = Boolean(frame.reduced);
    layerEl.hidden = false;

    const tier = chooseTier(frame);
    syncPoster(tier);

    // Photos and outgoing scene dissolves use the same daylight as the video.
    const wash = document.body.dataset?.bgBlur === 'on' ? 'rgba(226,247,251,.29)' : 'rgba(226,247,251,.16)';
    if (daylight !== wash) {
      daylight = wash;
      layerEl.style.cssText = '--sea-daylight:' + daylight;
    }

    // Leave the native video on its own plane. Only the low-resolution
    // reflected light above it changes when the album switches.
    const light = window.focusAlbum.lightFor('sea', frame.reduced);
    if (light !== reflection) {
      reflection?.remove();
      reflection = light;
      if (light) {
        // Keep each real glint and trough at its own brightness. This blends
        // on the compositor, without reading a single playing video frame.
        light.style.cssText = 'position:absolute;inset:0;width:100%;height:100%;mix-blend-mode:color';
        if (caustics) layerEl.insertBefore(light, caustics);
        else layerEl.append(light);
      }
    }

    if (frame.reduced || frame.paused || document.hidden) {
      suspend();
      syncPlayingState();
    } else {
      play(tier);
    }

    sunlight(frame);
    const refSource = updateRefractionCache(frame);
    if (refSource) frame.seaFrame = refSource;
    return Boolean(refSource);
  }

  window.focusSea = { drawBackground, drawSnapshot, suspend, deactivate };
})();
