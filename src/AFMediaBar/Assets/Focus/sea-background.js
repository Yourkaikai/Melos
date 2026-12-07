(() => {
  'use strict';

  const VERSION = 'calm3';
  const { poster: posterPath, swatch } = window.focusCatalog.STAGE_MAP.sea;
  const hd = { poster: posterPath, video: `sea/water.mp4?v=${VERSION}` };
  const uhd = { poster: `sea/water-4k.webp?v=${VERSION}`, video: `sea/water-4k.mp4?v=${VERSION}` };

  const bgWrap = document.querySelector('.stage-bg-wrap');
  const bgCanvas = document.querySelector('#bg-canvas');

  let layerEl = null;
  let posterEl = null;
  let bridgeCanvas = null;
  let video = null;

  let activeTier = null;
  let loadedPosterUrl = '';
  let pendingTime = null;
  let playbackRequested = false;
  let active = false;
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
    video.addEventListener('loadedmetadata', restoreVideoTime);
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
      pendingTime === null &&
      video &&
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
    if (!video || pendingTime === null || !Number.isFinite(video.duration) || video.duration <= 0) return;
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
    pendingTime = null;
    clearBridge();
    syncPlayingState();
    notifyReady();
  }

  function chooseTier(frame) {
    const tier = document.body?.dataset?.perfTier || 'high';
    if (tier === 'minimal' || tier === 'efficiency' || tier === 'balanced') return hd;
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
      syncPlayingState();
      video.src = tier.video;
    }

    if (!playbackRequested) {
      playbackRequested = true;
      restoreVideoTime();
      video.play().catch(() => {});
    }
    syncPlayingState();
  }

  function suspend() {
    if (!playbackRequested || !video) return;
    playbackRequested = false;
    video.pause();
  }

  function deactivate() {
    active = false;
    suspend();
    clearBridge();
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

  function drawSnapshot(ctx, w, h) {
    const source = !reducedState && hasVideoFrame()
      ? video
      : (bridgeCanvas || (posterEl?.naturalWidth ? posterEl : null));
    if (drawCover(ctx, source, w, h)) return true;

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

    if (frame.reduced || frame.paused || document.hidden) {
      suspend();
      syncPlayingState();
    } else {
      play(tier);
    }

    const refSource = updateRefractionCache(frame);
    if (refSource) frame.seaFrame = refSource;
    return Boolean(refSource);
  }

  window.focusSea = { drawBackground, drawSnapshot, suspend, deactivate };
})();
