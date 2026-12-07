(() => {
  'use strict';

  const catalog = window.focusCatalog;
  const timeline = window.focusMediaTimeline;
  const host = window.chrome?.webview;
  const stageViewport = document.querySelector('#stage-viewport');
  const bgWrap = document.querySelector('.stage-bg-wrap');
  const bgCanvas = document.querySelector('#bg-canvas');
  const bgCtx = bgCanvas.getContext('2d', { alpha: false });
  const lyricCanvas = document.querySelector('#lyric-canvas');
  const lyricCtx = lyricCanvas.getContext('2d', { alpha: true });
  const lyricLive = document.querySelector('#lyric');
  const emptyState = document.querySelector('#focus-empty');
  const emptyTitle = document.querySelector('#focus-title');
  const emptyDetail = document.querySelector('#focus-detail');
  const phraseFill = document.querySelector('#phrase-fill');
  const dockEl = document.querySelector('#dock');

  const dockStageName = document.querySelector('#dock-stage-name');
  const galleryActiveSwatch = document.querySelector('#gallery-active-swatch');
  const galleryActiveName = document.querySelector('#gallery-active-name');
  const galleryActiveNote = document.querySelector('#gallery-active-note');
  const galleryActiveMeta = document.querySelector('#gallery-active-meta');
  const studioInkHint = document.querySelector('#studio-ink-hint');
  const advancedToggleBtn = document.querySelector('#advanced-toggle');
  const advancedDrawer = document.querySelector('#studio-advanced');
  const labTriggerBtn = document.querySelector('#lab-trigger');
  const previewExit = document.querySelector('#preview-exit');
  const labPopover = document.querySelector('#lyric-lab');
  const labForm = document.querySelector('#lyric-lab-form');
  const labInput = document.querySelector('#custom-lyric-input');
  const labRandomBtn = document.querySelector('#lab-random');
  const labDetected = document.querySelector('#lab-detected');
  const labPresetsHost = document.querySelector('#lab-presets');
  const labCollections = document.querySelector('#lab-collections');
  const labViews = [...document.querySelectorAll('[data-lab-view]')];
  const labMode = document.querySelector('#lab-mode');
  const emojiLibrary = window.focusEmojiCatalog;
  let labView = 'samples';
  let labGroup = emojiLibrary.collections[0].id;
  const labStatus = document.querySelector('#lab-status');
  const labResetBtn = document.querySelector('#lab-reset');
  const pauseBtn = document.querySelector('#pause-btn');
  const prevLineBtn = document.querySelector('#prev-line');
  const nextLineBtn = document.querySelector('#next-line');
  const transport = document.querySelector('.dock__transport');
  const sceneModeButtons = [...document.querySelectorAll('[data-scene-mode]')];
  const switchMonitorBtn = document.querySelector('#switch-monitor');
  const fullBtn = document.querySelector('#full');
  const closeBtn = document.querySelector('#close');
  const windowChromeEl = document.querySelector('#window-chrome');
  const windowDragEl = document.querySelector('#window-drag');
  const windowChromeActions = document.querySelector('#window-chrome-actions');
  const winMinimizeBtn = document.querySelector('#win-minimize');
  const winMaximizeBtn = document.querySelector('#win-maximize');
  const winCloseBtn = document.querySelector('#win-close');
  const stageStatus = document.querySelector('#stage-status') || document.createElement('div');
  if (!stageStatus.isConnected) {
    stageStatus.id = 'stage-status';
    stageStatus.className = 'stage-status';
    stageStatus.setAttribute('role', 'status');
    document.body.append(stageStatus);
  }
  const galleryPopover = document.querySelector('#stage-gallery');
  const galleryScroll = galleryPopover.querySelector('.gallery-scroll');
  const studioPopover = document.querySelector('#studio-popover');

  const presetButtons = [...document.querySelectorAll('[data-preset]')];
  const modeButtons = [...document.querySelectorAll('[data-mode]')];
  const blurButtons = [...document.querySelectorAll('[data-blur]')];

  const motionQuery = matchMedia('(prefers-reduced-motion: reduce)');
  let media = { isConnected: false, isPlaying: false, canPlayPause: false, canSeek: false,
    title: '', artist: '', position: 0, duration: 0, playbackRate: 1, receivedAt: 0,
    isFullScreen: Boolean(host), isMaximized: false, hasMultipleMonitors: false };
  let lyrics = [];
  let previewLine = null;
  let previewStartedAt = 0;
  let previewPausedAge = null;
  let customLineText = '';

  // 3 visual-first mood presets (1-tap coordinated feel)
  const STUDIO_PRESETS = {
    vivid:   { mode: 'letters', fx: 'cute',   blur: 'smart', ink: 'auto' },
    poetic:  { mode: 'letters', fx: 'poetic', blur: 'smart', ink: 'auto' },
    minimal: { mode: 'line',    fx: 'off',    blur: 'soft',  ink: 'auto' },
  };

  const SHORT_INK_LABELS = {
    auto: '自动匹配',
    silk: '织绸',
    stardust: '星尘',
    mist: '雾凝',
    prism: '折光',
    curtain: '光帘',
    corona: '蚀环',
    press: '活版',
    fiber: '银纤',
  };

  // Runtime state
  const defaultStage = 'sea';
  let activeStage = catalog.resolveStage(defaultStage);
  let inkOverride = 'auto';
  let semanticMode = 'cute';
  let semanticChoice = null;
  let blurMode = 'smart';
  let mode = 'letters';
  let savedScene = {};
  const scenePreferenceKey = 'focus.background';
  try { savedScene = JSON.parse(localStorage.getItem(scenePreferenceKey)) || {}; } catch {}
  let sceneMode = ['song', 'rotate'].includes(savedScene.mode) ? savedScene.mode : 'fixed';
  let songChoice = null;
  let songTimer = 0;
  let rotateTimer = 0;

  let width = innerWidth;
  let height = innerHeight;
  let lastStamp = 0;
  let animationFrame = 0;
  let nextPaintAt = 0;
  let phraseTimer = 0;
  let sceneTime = 0;
  let hiddenTimer = 0;
  let backgroundDissolve = null;
  let lyricDissolve = null;
  let lyricCanvasHasInk = false;

  let dockHovered = false;
  let chromeHovered = false;
  let pendingWindowDrag = null;
  let stagePressWakes = false;
  let lastPtrX = -999;
  let lastPtrY = -999;
  let quietEnteredAt = 0;

  const neutralCoupling = {
    cx: 0.5, cy: 0.49, halfW: 0.28, activity: 0.6,
    focusX: 0.5, focusY: 0.49, focusPulse: 0, enterImpulse: 0, exitImpulse: 0,
  };
  let couplingTelemetry = neutralCoupling;

  const allPopovers = [galleryPopover, studioPopover, labPopover];

  const nativePopover = typeof HTMLElement.prototype.showPopover === 'function';
  if (!nativePopover) {
    document.querySelectorAll('[popovertarget]').forEach((btn) => {
      btn.addEventListener('click', (e) => {
        const target = document.getElementById(btn.getAttribute('popovertarget'));
        if (!target) return;
        e.preventDefault();
        const open = target.classList.toggle(':popover-open');
        if (open) {
          allPopovers.forEach((el) => {
            if (el !== target) el.classList.remove(':popover-open');
          });
          if (target === galleryPopover) syncGalleryTab();
        }
      });
    });
  }

  function isPopoverOpen(panel) {
    return nativePopover ? panel.matches(':popover-open') : panel.classList.contains(':popover-open');
  }

  function isAnyPopoverOpen() {
    return allPopovers.some(isPopoverOpen);
  }

  function closePopovers() {
    if (nativePopover) {
      allPopovers.forEach((p) => { try { if (p.matches(':popover-open')) p.hidePopover(); } catch {} });
    } else {
      allPopovers.forEach((p) => p.classList.remove(':popover-open'));
    }
  }

  function setScenePreview(element, index, stage) {
    element.style.setProperty('--scene-x', `${index % 6 / 5 * 100}%`);
    element.style.setProperty('--scene-y', `${Math.floor(index / 6) / 4 * 100}%`);
    element.toggleAttribute('data-scene-poster', Boolean(stage.poster));
    if (stage.poster) element.style.setProperty('--scene-poster', `url("${stage.poster}")`);
    else element.style.removeProperty('--scene-poster');
  }

  function swatchGradient(colors) {
    return `linear-gradient(125deg, ${colors.join(', ')})`;
  }

  const tileButtons = new Map();
  const inkButtons = new Map();
  let scenePreviewsWarmed = false;
  let gradflowWarmTimer = 0;
  let galleryScrolled = false;
  let gradflowUsedFallback = false;
  let gradflowReveal = null;

  function warmScenePreviews() {
    if (scenePreviewsWarmed) return;
    scenePreviewsWarmed = true;
    const img = new Image();
    img.decoding = 'async';
    img.src = 'scene-previews.webp';
    img.decode?.().catch(() => {});
  }

  function scheduleIdleWork(fn, delayMs = 180) {
    setTimeout(() => {
      if (document.hidden) return;
      if (typeof requestIdleCallback === 'function') {
        requestIdleCallback(() => { if (!document.hidden) fn(); }, { timeout: 500 });
      } else {
        fn();
      }
    }, delayMs);
  }

  function cancelGradFlowWarm() {
    clearTimeout(gradflowWarmTimer);
    gradflowWarmTimer = 0;
  }

  function scheduleGradFlowPrewarm(stage, delayMs = 80) {
    cancelGradFlowWarm();
    gradflowWarmTimer = setTimeout(() => {
      gradflowWarmTimer = 0;
      if (!document.hidden) window.focusGradFlow?.prewarm?.(stage);
    }, delayMs);
  }

  function buildMenus() {
    const assistantHost = document.querySelector('#gallery-assistant');
    const curatedHost = document.querySelector('#gallery-curated');
    let assistantCount = 0;
    let curatedCount = 0;

    for (const [index, stage] of catalog.STAGES.entries()) {
      const btn = document.createElement('button');
      btn.className = 'stage-tile';
      btn.dataset.stageId = stage.id;
      btn.setAttribute('aria-pressed', 'false');
      btn.title = `${stage.name} (${stage.en}) · ${stage.texture}`;
      setScenePreview(btn, index, stage);

      const sw = document.createElement('span');
      sw.className = 'stage-tile__swatch';
      sw.setAttribute('aria-hidden', 'true');
      sw.style.backgroundImage = swatchGradient(stage.swatch);

      const info = document.createElement('span');
      info.className = 'stage-tile__info';
      const title = document.createElement('span');
      title.className = 'stage-tile__title';
      title.textContent = stage.name;
      const sub = document.createElement('span');
      sub.className = 'stage-tile__sub';
      sub.textContent = stage.texture === stage.name ? '' : stage.texture;

      info.append(title, sub);
      btn.append(sw, info);
      btn.addEventListener('click', () => {
        cancelGradFlowWarm();
        closePopovers();
        selectManualStage(stage.id);
      });
      if (stage.engine === 'gradflow') {
        btn.addEventListener('pointerenter', () => scheduleGradFlowPrewarm(stage, 80), { passive: true });
        btn.addEventListener('pointerleave', cancelGradFlowWarm, { passive: true });
      }

      if (stage.group === 'assistant') {
        assistantHost.append(btn);
        assistantCount++;
      } else {
        curatedHost.append(btn);
        curatedCount++;
      }
      tileButtons.set(stage.id, btn);
    }

    document.querySelector('#assistant-count').textContent = `${assistantCount} 款`;
    document.querySelector('#curated-count').textContent = `${curatedCount} 款`;

    const inkHost = document.querySelector('#ink-pills');
    for (const engine of catalog.INK_ENGINES) {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'ink-pill';
      btn.dataset.inkId = engine.id;
      btn.setAttribute('aria-pressed', String(engine.id === inkOverride));
      btn.textContent = SHORT_INK_LABELS[engine.id] || engine.label;
      btn.title = engine.desc;
      btn.addEventListener('click', () => chooseInk(engine.id));
      inkHost.append(btn);
      inkButtons.set(engine.id, btn);
    }

    for (const group of emojiLibrary.collections) {
      const label = document.createElement('label');
      const radio = document.createElement('input');
      radio.type = 'radio';
      radio.name = 'lyric-collection';
      radio.value = group.id;
      radio.checked = group.id === labGroup;
      radio.setAttribute('aria-controls', 'lab-presets');
      label.append(radio, document.createTextNode(group.label));
      labCollections.append(label);
    }
    renderLabGroup();
  }

  function labText(className, text) {
    const span = document.createElement('span');
    span.className = className;
    span.textContent = text;
    return span;
  }

  function renderLabGroup() {
    const browsing = labView === 'emoji';
    const group = emojiLibrary.collections.find(g => g.id === labGroup);
    const items = browsing ? emojiLibrary.entries : emojiLibrary.presets;
    const fragment = document.createDocumentFragment();
    labViews.forEach(btn => btn.setAttribute('aria-pressed', String(btn.dataset.labView === labView)));
    labPresetsHost.dataset.view = labView;
    labPresetsHost.setAttribute('aria-label', group.label + (browsing ? '表情' : '例句'));
    for (const item of items.filter(item => item.group === labGroup)) {
      const btn = document.createElement('button');
      const text = browsing ? item.word : item.parts.join('');
      btn.type = 'button';
      btn.className = 'lab-chip';
      btn.dataset.text = text;
      btn.setAttribute('aria-pressed', String(text === customLineText));
      btn.title = browsing ? '试播「' + text + '」' : item.description;
      const icons = labText('lab-chip__icons', browsing ? item.emoji :
        emojiLibrary.select(text).map(hit => hit.emoji).join(''));
      icons.setAttribute('aria-hidden', 'true');
      btn.append(icons);
      if (browsing) {
        btn.append(labText('lab-chip__name', item.label));
      } else {
        const words = document.createElement('span');
        words.className = 'lab-chip__copy';
        words.append(labText('lab-chip__text', text), labText('lab-chip__label', item.label));
        btn.append(words);
      }
      btn.addEventListener('click', () => {
        setCustomLyric(browsing ? null : item.parts, text);
      });
      fragment.append(btn);
    }
    labPresetsHost.replaceChildren(fragment);
    labPresetsHost.scrollTop = 0;
  }

  const maxLyricLength = 64;
  function splitCustomText(raw) {
    const clean = String(raw || '').trim().replace(/\s+/g, ' ');
    return clean ? [emojiLibrary.splitGraphemes(clean).slice(0, maxLyricLength).join('')] : null;
  }

  function updateDetectedBadges(text) {
    const sample = splitCustomText(text)?.[0] || '';
    labDetected.replaceChildren();
    if (!sample) return;
    const hits = emojiLibrary.select(sample);
    if (!hits.length) {
      labDetected.append(labText('lab-egg-pill--hint', '这句按原文播放'));
      return;
    }
    for (const hit of hits) {
      const pill = document.createElement('span');
      pill.className = 'lab-egg-pill';
      const picture = labText('lab-egg-icon', hit.emoji);
      picture.setAttribute('aria-hidden', 'true');
      pill.title = hit.label;
      pill.append(picture, document.createTextNode(hit.word));
      labDetected.append(pill);
    }
  }

  let lastRandomText = '';
  function playRandomEasterEgg() {
    const pool = emojiLibrary.randomPool.filter(item => item.group === labGroup && item.parts.join('') !== lastRandomText);
    if (!pool.length) return;
    const pick = pool[Math.floor(Math.random() * pool.length)];
    lastRandomText = pick.parts.join('');
    setCustomLyric(pick.parts, lastRandomText);
  }

  function resolveActivePresetKey() {
    if (semanticMode === 'cute') return 'vivid';
    if (semanticMode === 'poetic') return 'poetic';
    if (semanticMode === 'off') return 'minimal';
    return 'vivid';
  }

  function applySoftFocus() {
    let px = 0;
    if (blurMode === 'soft') px = activeStage.engine === 'sea' ? 2 : 12;
    else if (blurMode === 'crisp') px = 0;
    else px = activeStage.softFocus || 0;
    document.documentElement.style.setProperty('--bg-blur', `${px}px`);
    document.body.dataset.bgBlur = px > 0 ? 'on' : 'off';
  }

  function syncChrome() {
    const idx = catalog.STAGES.indexOf(activeStage);
    document.body.dataset.polarity = activeStage.polarity || 'dark';
    document.documentElement.style.setProperty('--stage-accent', activeStage.accent || '#6edcff');

    const grad = swatchGradient(activeStage.swatch);
    setScenePreview(document.body, idx, activeStage);
    setScenePreview(galleryActiveSwatch, idx, activeStage);
    dockStageName.textContent = activeStage.name;

    galleryActiveSwatch.style.backgroundImage = grad;
    galleryActiveName.textContent = activeStage.name;
    galleryActiveNote.textContent = sceneMode === 'song'
      ? songChoice?.note || (media.isConnected && media.title ? '正在为本曲选景' : '等待播放器提供曲目')
      : activeStage.note || `${activeStage.en} · ${activeStage.texture}`;
    const effectiveMode = motionQuery.matches && sceneMode === 'rotate' ? 'fixed' : sceneMode;
    sceneModeButtons.forEach(btn => {
      btn.hidden = motionQuery.matches && btn.dataset.sceneMode === 'rotate';
      btn.setAttribute('aria-pressed', String(btn.dataset.sceneMode === effectiveMode));
    });
    galleryActiveMeta.textContent = `${idx + 1} / ${catalog.STAGES.length}`;

    const activePreset = resolveActivePresetKey();
    presetButtons.forEach((b) => b.setAttribute('aria-pressed', String(b.dataset.preset === activePreset)));
    modeButtons.forEach((b) => b.setAttribute('aria-pressed', String(b.dataset.mode === mode)));
    blurButtons.forEach((b) => b.setAttribute('aria-pressed', String(b.dataset.blur === blurMode)));

    const activeInkId = inkOverride === 'auto' ? activeStage.inkStyle : inkOverride;
    const inkMeta = catalog.INK_ENGINES.find((e) => e.id === activeInkId);
    const inkName = inkMeta ? inkMeta.label : '织绸流韵';
    studioInkHint.textContent = inkOverride === 'auto'
      ? `随场景自动匹配 · ${inkName}`
      : `手动混搭 · ${inkName}`;

    tileButtons.forEach((btn, id) => btn.setAttribute('aria-pressed', String(id === activeStage.id)));
    inkButtons.forEach((btn, id) => btn.setAttribute('aria-pressed', String(id === inkOverride)));

    labTriggerBtn.classList.toggle('is-active', Boolean(customLineText));
    labResetBtn.hidden = !customLineText;
    previewExit.hidden = !previewLine;
    labTriggerBtn.hidden = Boolean(previewLine);
    labStatus.textContent = customLineText
      ? `正在试播：「${customLineText}」`
      : '试播结束后会回到实时歌词';
    labPresetsHost.querySelectorAll('.lab-chip').forEach((btn) => {
      btn.setAttribute('aria-pressed', String(Boolean(customLineText) && btn.dataset.text === customLineText));
    });
    labMode.hidden = semanticMode === 'cute';
    labMode.firstElementChild.textContent = semanticMode === 'poetic' ? '诗意氛围仅显示光影' : '纯净氛围仅显示歌词';
    updateDetectedBadges(labInput.value);
    applySoftFocus();
  }

  function applyStudioPreset(key, keepOpen = false) {
    const cfg = STUDIO_PRESETS[key];
    if (!cfg) return;
    mode = cfg.mode;
    semanticChoice = semanticMode = cfg.fx;
    blurMode = cfg.blur;
    inkOverride = cfg.ink;
    syncChrome();
    jumpLine(0);
    if (keepOpen) labInput.focus({ preventScroll: true });
    else closePopovers();
    wake();
  }

  function setCustomLyric(parts, rawText) {
    const list = Array.isArray(parts) ? parts : splitCustomText(rawText);
    if (!list || !list.length) return;
    const joined = list.join('');
    const len = emojiLibrary.splitGraphemes(joined).length;
    const dur = Math.max(3.8, Math.min(5.6, 2.8 + len * 0.16));
    previewLine = { text: joined, parts: list, duration: dur };
    previewStartedAt = performance.now();
    previewPausedAge = null;
    customLineText = joined;
    lyricDissolve = null;
    labInput.value = joined;
    closePopovers();
    stageViewport.focus({ preventScroll: true });
    syncMediaChrome();
    syncChrome();
    tick();
    wake();
  }

  function endPreview() {
    const restoreFocus = document.activeElement === previewExit ||
      (document.activeElement === pauseBtn && !media.canPlayPause);
    previewLine = null;
    previewPausedAge = null;
    customLineText = '';
    syncMediaChrome();
    syncChrome();
    if (restoreFocus) labTriggerBtn.focus({ preventScroll: true });
  }

  function sizeCanvas(canvas, ctx, scale) {
    const w = Math.max(1, Math.round(width * scale));
    const h = Math.max(1, Math.round(height * scale));
    if (canvas.width !== w) canvas.width = w;
    if (canvas.height !== h) canvas.height = h;
    ctx.setTransform(w / width, 0, 0, h / height, 0, 0);
  }

  function measure() {
    width = Math.max(1, innerWidth);
    height = Math.max(1, innerHeight);
    const dpr = window.devicePixelRatio || 1;
    const longEdge = Math.max(width, height);
    sizeCanvas(bgCanvas, bgCtx, Math.min(dpr, 1.35, 1920 / longEdge));
    sizeCanvas(lyricCanvas, lyricCtx, Math.min(dpr, 2, 2600 / longEdge));
  }

  function resolvePhrase(stamp) {
    if (previewLine) {
      const age = previewPausedAge ?? Math.max(0, (stamp - previewStartedAt) / 1000);
      if (age < previewLine.duration) return { index: 0, line: previewLine, age };
      endPreview();
    }

    const position = timeline.positionAt(media, stamp);
    const index = timeline.precedingLine(lyrics, position);
    const line = lyrics[index];
    return line && position < line.end ? { index, line, age: position - line.start } : null;
  }

  function paintBackground(frame, dt) {
    bgCtx.save();
    try {
      if (activeStage.engine === 'gradflow') {
        const src = window.focusGradFlow.render(width, height, dt, activeStage, couplingTelemetry, frame.reduced);
        if (src) {
          if (gradflowUsedFallback && !frame.reduced) {
            gradflowUsedFallback = false;
            gradflowReveal = { elapsed: 0, duration: 0.18 };
          } else {
            gradflowUsedFallback = false;
          }
          if (gradflowReveal) {
            gradflowReveal.elapsed += dt;
            const p = gradflowReveal.elapsed / gradflowReveal.duration;
            if (p >= 1) {
              gradflowReveal = null;
              bgCtx.drawImage(src, 0, 0, width, height);
            } else {
              window.focusGradFlow.drawFallback(bgCtx, width, height, activeStage, frame.reduced);
              bgCtx.globalAlpha = smoothOpacity(p);
              bgCtx.drawImage(src, 0, 0, width, height);
              bgCtx.globalAlpha = 1;
            }
          } else {
            bgCtx.drawImage(src, 0, 0, width, height);
          }
        } else {
          gradflowUsedFallback = true;
          gradflowReveal = null;
          window.focusGradFlow.drawFallback(bgCtx, width, height, activeStage, frame.reduced);
        }
      } else if (activeStage.engine === 'mist') {
        window.focusMist?.setCoupling?.(couplingTelemetry.focusX, couplingTelemetry.focusY, couplingTelemetry.focusPulse);
        window.focusMist?.drawBackground?.(bgCtx, frame);
      } else if (activeStage.engine === 'sea') {
        window.focusSea.drawBackground(bgCtx, frame);
      } else if (activeStage.engine === 'gold') {
        window.focusGold.drawBackground(bgCtx, frame);
      } else if (activeStage.engine === 'photon') {
        window.focusPhoton.draw(bgCtx, { ...frame, text: '' });
      } else if (activeStage.engine === 'amll') {
        window.focusAlbum.drawBackground(bgCtx, frame, activeStage.id);
        window.focusCoverFields.drawBackground(bgCtx, frame, activeStage.id);
      }
    } finally {
      bgCtx.restore();
    }
  }

  // Start from the visible frame, including an interrupted dissolve.
  function captureDissolve(source, previous, duration) {
    if (motionQuery.matches || document.hidden || !lastStamp) return null;
    const image = previous?.image || document.createElement('canvas');
    const w = Math.min(source.width, bgCanvas.width);
    const h = Math.min(source.height, bgCanvas.height);
    if (image.width !== w || image.height !== h) {
      image.width = w;
      image.height = h;
    }
    const ctx = image.getContext('2d');
    ctx.globalCompositeOperation = 'copy';
    ctx.drawImage(source, 0, 0, w, h);
    return { image, elapsed: null, duration };
  }

  function smoothOpacity(value) {
    const p = Math.max(0, Math.min(1, value));
    return p * p * (3 - 2 * p);
  }

  function blendDissolve(ctx, dissolve, dt) {
    if (motionQuery.matches) return null;
    dissolve.elapsed = dissolve.elapsed === null ? 0 : dissolve.elapsed + dt;
    if (dissolve.elapsed >= dissolve.duration) return null;
    const p = dissolve.elapsed / dissolve.duration;
    ctx.save();
    if (ctx === lyricCtx) {
      // Let the two sets of letterforms trade places without stacking readable strokes.
      ctx.globalCompositeOperation = 'destination-out';
      ctx.globalAlpha = 1 - smoothOpacity((p - 0.20) / 0.80);
      ctx.fillStyle = '#000';
      ctx.fillRect(0, 0, width, height);
      ctx.globalCompositeOperation = 'source-over';
      ctx.globalAlpha = 1 - smoothOpacity(p / 0.68);
    } else {
      ctx.globalAlpha = 1 - smoothOpacity(p);
    }
    if (ctx.globalAlpha > 0) ctx.drawImage(dissolve.image, 0, 0, width, height);
    ctx.restore();
    return dissolve;
  }

  function paintFrame(phrase, dt) {
    const staticMode = motionQuery.matches;
    const line = phrase?.line;
    const parts = line?.parts || [];
    const duration = line?.duration || 4;
    const frame = {
      w: width,
      h: height,
      t: staticMode ? 0 : sceneTime,
      age: staticMode ? duration * 0.5 : (phrase?.age || 0),
      duration,
      text: line?.text || '',
      parts,
      index: phrase?.index || 0,
      isLive: Boolean(line && line !== previewLine),
      wordCues: line?.wordCues,
      reduced: staticMode,
    };

    if (!line) couplingTelemetry = neutralCoupling;
    paintBackground(frame, Math.min(0.08, dt));
    if (activeStage.engine === 'sea') {
      if (backgroundDissolve) {
        if (motionQuery.matches) {
          backgroundDissolve = null;
        } else {
          backgroundDissolve.elapsed = backgroundDissolve.elapsed === null ? 0 : backgroundDissolve.elapsed + dt;
          if (backgroundDissolve.elapsed >= backgroundDissolve.duration) {
            backgroundDissolve = null;
          } else {
            const alpha = 1 - smoothOpacity(backgroundDissolve.elapsed / backgroundDissolve.duration);
            bgCanvas.style.opacity = alpha.toFixed(4);
          }
        }
      }
      const seaLive = !backgroundDissolve;
      bgWrap.classList.toggle('is-sea-live', seaLive);
      if (seaLive && bgCanvas.style.opacity) bgCanvas.style.opacity = '';
    } else {
      bgWrap.classList.remove('is-sea-live');
      if (bgCanvas.style.opacity) bgCanvas.style.opacity = '';
      if (backgroundDissolve) backgroundDissolve = blendDissolve(bgCtx, backgroundDissolve, dt);
    }

    if (lyricCanvasHasInk) {
      lyricCtx.clearRect(0, 0, width, height);
      if (!line) window.focusStageType.clear();
    }
    lyricCanvasHasInk = Boolean(line || lyricDissolve);
    if (line) {
      lyricCtx.save();
      try {
        const nextTelemetry = window.focusKineticStage.draw(lyricCtx, frame, activeStage, mode, inkOverride, semanticMode);
        if (nextTelemetry) couplingTelemetry = nextTelemetry;
      } finally {
        lyricCtx.restore();
      }
    }
    if (lyricDissolve) lyricDissolve = blendDissolve(lyricCtx, lyricDissolve, dt);

    if (!dockEl.inert) {
      const progress = `scaleX(${phrase ? Math.min(1, phrase.age / duration).toFixed(4) : 0})`;
      if (phraseFill.style.transform !== progress) phraseFill.style.transform = progress;
    }

    const showEmpty = !line && (!media.isConnected || !lyrics.length);
    if (showEmpty !== !emptyState.hidden) emptyState.hidden = !showEmpty;
    const accessible = frame.text || (showEmpty ? `${emptyTitle.textContent} ${emptyDetail.textContent}`.trim() : '');
    if (lyricLive.textContent !== accessible) lyricLive.textContent = accessible;
    const position = timeline.positionAt(media, lastStamp);
    const { previous, next } = timeline.adjacentLines(lyrics, position);
    const canSeek = media.canSeek && !previewLine;
    const disablePrevious = !(canSeek && previous);
    const disableNext = !(canSeek && next);
    if (prevLineBtn.disabled !== disablePrevious) prevLineBtn.disabled = disablePrevious;
    if (nextLineBtn.disabled !== disableNext) nextLineBtn.disabled = disableNext;
  }

  function advanceClock(stamp) {
    const elapsed = lastStamp ? Math.max(0, (stamp - lastStamp) / 1000) : 0;
    const dt = Math.min(0.08, elapsed);
    lastStamp = stamp;
    if (!motionQuery.matches) {
      const breath = 0.88 + 0.36 * (couplingTelemetry.enterImpulse || 0) + 0.22 * (couplingTelemetry.exitImpulse || 0);
      sceneTime += dt * breath;
    }
    return elapsed;
  }

  function stopFrames() {
    cancelAnimationFrame(animationFrame);
    animationFrame = 0;
    clearTimeout(phraseTimer);
  }

  function releaseBackground() {
    backgroundDissolve = null;
    lyricDissolve = null;
    window.focusAlbum?.deactivate?.();
    window.focusMist?.suspend?.();
    window.focusSea.suspend();
  }

  // Sample the media clock at presentation time. The authored effects target 60 fps
  // even when a high-refresh gaming monitor supplies animation callbacks much faster.
  function onAnimationFrame(stamp) {
    const interval = 1000 / 60;
    if (stamp + 0.5 < nextPaintAt) {
      animationFrame = requestAnimationFrame(onAnimationFrame);
      return;
    }
    nextPaintAt += (Math.floor((stamp + 0.5 - nextPaintAt) / interval) + 1) * interval;
    tick(stamp);
  }

  function tick(stamp = performance.now()) {
    stopFrames();
    if (document.hidden) return;
    const dt = advanceClock(stamp);
    const phrase = resolvePhrase(stamp);
    paintFrame(phrase, dt);
    // Sea motion is already composited by the video element. Wake the canvas at the
    // next lyric boundary when there is no ink or transition to animate.
    if (!motionQuery.matches && (activeStage.engine !== 'sea' || (phrase && (previewLine ? previewPausedAge === null : media.isPlaying)) || backgroundDissolve || lyricDissolve)) {
      animationFrame = requestAnimationFrame(onAnimationFrame);
    } else if (previewLine && phrase) {
      if (previewPausedAge === null) phraseTimer = setTimeout(tick, Math.ceil((previewLine.duration - phrase.age) * 1000));
    } else if (media.isPlaying && media.playbackRate > 0) {
      const position = timeline.positionAt(media, stamp);
      const nextLine = lyrics[timeline.precedingLine(lyrics, position) + 1];
      const boundary = Math.min(phrase?.line.end ?? Infinity, nextLine?.start ?? Infinity);
      if (Number.isFinite(boundary) && boundary <= (media.positionLimit ?? (media.duration || Infinity))) {
        phraseTimer = setTimeout(tick, Math.max(16, Math.ceil((boundary - position) * 1000 / media.playbackRate)));
      }
    }
  }

  function syncGalleryTab() {
    const tab = document.getElementById('gallery-tab-' + (activeStage.group === 'assistant' ? 'assistant' : 'curated'));
    if (tab) tab.checked = true;
    showSelectedGallery();
    if (isPopoverOpen(galleryPopover)) {
      tileButtons.get(activeStage.id)?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
    }
  }

  function showSelectedGallery() {
    for (const radio of galleryPopover.querySelectorAll('input[name="gallery-library"]')) {
      const panel = document.getElementById(radio.getAttribute('aria-controls'));
      if (panel) panel.hidden = !radio.checked;
    }
  }

  galleryPopover.addEventListener('change', showSelectedGallery);

  function chooseStage(id, fromUrl = false) {
    const next = catalog.resolveStage(id);
    const prevEngine = activeStage?.engine;
    const sameGradflow = prevEngine === 'gradflow' && next.engine === 'gradflow';
    if (next.id !== activeStage.id) lyricDissolve = captureDissolve(lyricCanvas, lyricDissolve, 0.32);
    if (prevEngine !== next.engine) {
      if (prevEngine === 'sea') {
        bgWrap.classList.remove('is-sea-live');
        bgCanvas.style.opacity = '';
        window.focusSea.drawSnapshot(bgCtx, width, height);
        if (backgroundDissolve && backgroundDissolve.elapsed !== null) {
          const p = Math.min(1, backgroundDissolve.elapsed / backgroundDissolve.duration);
          bgCtx.save();
          bgCtx.globalAlpha = 1 - smoothOpacity(p);
          bgCtx.drawImage(backgroundDissolve.image, 0, 0, width, height);
          bgCtx.restore();
        }
      }
      backgroundDissolve = captureDissolve(bgCanvas, backgroundDissolve, 0.6);
    } else if (motionQuery.matches) {
      backgroundDissolve = null;
    }

    if (prevEngine !== next.engine) {
      if (prevEngine === 'amll') {
        window.focusAlbum.dispose();
        window.focusCoverFields.deactivate();
      }
      if (prevEngine === 'gold') window.focusGold.deactivate();
      if (prevEngine === 'photon') window.focusPhoton.deactivate();
      if (prevEngine === 'mist') window.focusMist.deactivate();
      if (prevEngine === 'gradflow') window.focusGradFlow.deactivate();
      if (prevEngine === 'sea') window.focusSea.deactivate();
    }
    activeStage = next;
    measure();
    if (next.engine === 'sea') {
      if (backgroundDissolve) {
        bgWrap.classList.remove('is-sea-live');
        bgCanvas.style.opacity = '1';
        bgCtx.drawImage(backgroundDissolve.image, 0, 0, width, height);
      } else {
        bgWrap.classList.add('is-sea-live');
        bgCanvas.style.opacity = '';
      }
    } else {
      bgWrap.classList.remove('is-sea-live');
      bgCanvas.style.opacity = '';
    }
    semanticMode = semanticChoice || next.semanticMode || 'cute';

    if (next.engine === 'gradflow') {
      gradflowUsedFallback = false;
      gradflowReveal = null;
      window.focusGradFlow.setStage(next, !sameGradflow || motionQuery.matches);
    } else {
      gradflowUsedFallback = false;
      gradflowReveal = null;
    }

    if (!fromUrl) {
      const targetHash = '#' + next.id;
      if (location.hash !== targetHash) history.replaceState(history.state, '', targetHash);
    }
    syncChrome();
    syncGalleryTab();
    tick();
    scheduleAutoRotate();
  }

  function selectManualStage(id) {
    if (sceneMode === 'rotate') chooseStage(id);
    else setSceneMode('fixed', id);
  }

  function stepStage(delta) {
    const idx = catalog.STAGES.indexOf(activeStage);
    const nextIdx = (idx + delta + catalog.STAGES.length) % catalog.STAGES.length;
    selectManualStage(catalog.STAGES[nextIdx].id);
  }

  function chooseInk(id) {
    inkOverride = catalog.INK_ENGINES.some(e => e.id === id) ? id : 'auto';
    syncChrome();
    jumpLine(0);
    wake();
  }

  function chooseMode(nextMode) {
    mode = nextMode === 'line' ? 'line' : 'letters';
    syncChrome();
    jumpLine(0);
    wake();
  }

  function chooseBlur(nextBlur) {
    blurMode = ['smart', 'soft', 'crisp'].includes(nextBlur) ? nextBlur : 'smart';
    syncChrome();
    wake();
  }

  function jumpLine(delta) {
    if (!delta) {
      if (previewLine) {
        previewStartedAt = performance.now();
        if (previewPausedAge !== null) previewPausedAge = 0;
      }
      tick();
    } else if (media.canSeek && !previewLine) {
      const position = timeline.positionAt(media, performance.now());
      const { previous, next } = timeline.adjacentLines(lyrics, position);
      const target = delta < 0 ? previous : next;
      if (target) host?.postMessage({ type: 'seek', trackId: media.trackId, position: Math.max(0, target.start) });
    }
  }

  function togglePause() {
    if (previewLine) {
      const now = performance.now();
      if (previewPausedAge === null) previewPausedAge = Math.max(0, (now - previewStartedAt) / 1000);
      else {
        previewStartedAt = now - previewPausedAge * 1000;
        previewPausedAge = null;
      }
      syncMediaChrome();
      tick(now);
    } else if (media.canPlayPause) host?.postMessage({ type: 'togglePlayback', trackId: media.trackId, play: !media.isPlaying });
    if (!dockEl.inert) wake();
  }

  function scheduleAutoRotate() {
    clearTimeout(rotateTimer);
    if (sceneMode !== 'rotate' || document.hidden || motionQuery.matches) return;
    rotateTimer = setTimeout(() => stepStage(1), 16000);
  }

  function clearSongWait() {
    clearTimeout(songTimer);
    songTimer = 0;
  }

  function selectSongScene(allowFallback = false) {
    if (sceneMode !== 'song' || songChoice || document.hidden || !media.isConnected || !media.title.trim()) return;
    const match = window.focusSongScene.fromTitle(media.title);
    if (!match && !lyrics.length && !allowFallback) {
      // Lyrics often arrive in a later host message. Keep the previous scene while waiting.
      if (!songTimer) songTimer = setTimeout(() => selectSongScene(true), 4000);
      return;
    }
    clearSongWait();
    songChoice = match || window.focusSongScene.fromLyrics(media, lyrics);
    if (activeStage.id !== songChoice.id) chooseStage(songChoice.id);
    else syncChrome();
  }

  function setSceneMode(value, id = activeStage.id) {
    sceneMode = value;
    clearSongWait();
    songChoice = null;
    try { localStorage.setItem(scenePreferenceKey, JSON.stringify({ mode: value, stage: id })); } catch {}
    if (activeStage.id !== id) chooseStage(id);
    else {
      syncChrome();
      scheduleAutoRotate();
    }
    if (value === 'song') selectSongScene();
  }

  function receiveMediaState({ data: state }) {
    if (state?.type !== 'state') return;
    const { title = '', artist = '', trackId, isConnected = false, isPlaying = false } = state;
    const changedTrack = title !== media.title || artist !== media.artist || trackId !== media.trackId;
    const changedSong = changedTrack || isConnected !== media.isConnected;
    const fullscreenChanged = Boolean(state.isFullScreen) !== Boolean(media.isFullScreen);
    const maximizedChanged = Boolean(state.isMaximized) !== Boolean(media.isMaximized);
    const monitorsChanged = Boolean(state.hasMultipleMonitors) !== Boolean(media.hasMultipleMonitors);
    const lastMedia = media;
    const receivedAt = performance.now();
    media = {
      title, artist, trackId, isConnected, isPlaying: isConnected && isPlaying, receivedAt,
      position: Number.isFinite(state.position) ? state.position : 0,
      positionLimit: Number.isFinite(state.positionLimit) ? state.positionLimit : undefined,
      duration: Number.isFinite(state.duration) ? state.duration : 0,
      playbackRate: Number.isFinite(state.playbackRate) ? state.playbackRate : 1,
      canSeek: Boolean(isConnected && state.canSeek),
      canPlayPause: Boolean(isConnected && (state.canPlayPause ?? true)),
      isFullScreen: Boolean(state.isFullScreen),
      isMaximized: Boolean(state.isMaximized),
      hasMultipleMonitors: Boolean(state.hasMultipleMonitors),
    };
    if (!isConnected || changedTrack) lyrics = [];
    if (isConnected && Array.isArray(state.lyrics)) lyrics = timeline.prepareLyrics(state.lyrics);
    if (changedTrack) lyricDissolve = null;
    if (changedSong) {
      clearSongWait();
      songChoice = null;
      if (sceneMode === 'song') syncChrome();
    }
    if (changedSong || Array.isArray(state.lyrics)) selectSongScene();

    if (changedSong || Array.isArray(state.lyrics) || media.isPlaying !== lastMedia.isPlaying ||
        media.canSeek !== lastMedia.canSeek || media.canPlayPause !== lastMedia.canPlayPause) syncMediaChrome();
    if (fullscreenChanged) handleFullscreenChange();
    else if (maximizedChanged || monitorsChanged) syncWindowChrome();
    if (!animationFrame) tick(receivedAt);
  }

  function syncMediaChrome() {
    const trial = Boolean(previewLine);
    const playing = trial ? previewPausedAge === null : media.isPlaying;
    const label = trial ? (playing ? '暂停试播' : '继续试播') : (playing ? '暂停播放' : '播放');
    const canJump = !trial && media.canSeek && lyrics.length > 0;
    prevLineBtn.hidden = nextLineBtn.hidden = !canJump;
    pauseBtn.hidden = !trial && !media.canPlayPause;
    transport.hidden = !canJump && pauseBtn.hidden;
    pauseBtn.setAttribute('aria-label', label);
    pauseBtn.title = label + ' (Space)';
    pauseBtn.classList.toggle('is-playing', playing);
    pauseBtn.disabled = pauseBtn.hidden;

    const title = media.isConnected ? (media.title || '当前曲目') : '播放音乐后，歌词会出现在这里';
    const detail = media.isConnected ? [media.artist, '暂无同步歌词'].filter(Boolean).join(' · ') : '';
    if (emptyTitle.textContent !== title) emptyTitle.textContent = title;
    if (emptyDetail.textContent !== detail) emptyDetail.textContent = detail;
  }

  let statusTimer = 0;
  function dismissStatus() {
    clearTimeout(statusTimer);
    stageStatus.replaceChildren();
  }

  function scheduleStatusDismiss() {
    clearTimeout(statusTimer);
    if (!stageStatus.childNodes.length) return;
    statusTimer = setTimeout(() => {
      if (!stageStatus.matches(':hover, :focus-within')) dismissStatus();
    }, 9000);
  }

  function showFullscreenFailure(exiting) {
    if (exiting) {
      stageStatus.textContent = '未能退出全屏，可按 Esc 退出。';
    } else if (window.top !== window.self) {
      stageStatus.textContent = '当前预览未能全屏。';
      const link = document.createElement('a');
      link.href = location.href;
      link.target = '_blank';
      link.rel = 'noopener';
      link.textContent = '在新标签页打开';
      stageStatus.append(link);
    } else {
      stageStatus.textContent = '当前窗口未能全屏，可在浏览器中按 F11。';
    }
    scheduleStatusDismiss();
    wake();
  }

  function syncFullscreenButton() {
    const active = Boolean(host ? media.isFullScreen : document.fullscreenElement);
    const label = active ? '退出全屏' : '全屏';
    fullBtn.classList.toggle('is-fullscreen', active);
    fullBtn.setAttribute('aria-label', label);
    fullBtn.setAttribute('aria-pressed', String(active));
    fullBtn.title = label + ' (F)';
  }

  async function toggleFullscreen() {
    dismissStatus();
    if (host) {
      host.postMessage({ type: 'toggleFullscreen' });
      return;
    }
    const exiting = Boolean(document.fullscreenElement);
    try {
      if (exiting) await document.exitFullscreen();
      else await document.documentElement.requestFullscreen();
      if (Boolean(document.fullscreenElement) === exiting) showFullscreenFailure(exiting);
    } catch {
      showFullscreenFailure(exiting);
    }
    syncFullscreenButton();
  }

  function isWindowedChromeVisible() {
    return Boolean(host) && !media.isFullScreen;
  }

  function cancelPendingWindowDrag() {
    if (!pendingWindowDrag) return;
    window.removeEventListener('pointermove', onWindowDragMove, true);
    window.removeEventListener('pointerup', cancelPendingWindowDrag, true);
    window.removeEventListener('pointercancel', cancelPendingWindowDrag, true);
    window.removeEventListener('blur', cancelPendingWindowDrag);
    pendingWindowDrag = null;
  }

  function onWindowDragMove(e) {
    if (!pendingWindowDrag || e.pointerId !== pendingWindowDrag.pointerId) return;
    if ((e.buttons & 1) === 0) {
      cancelPendingWindowDrag();
      return;
    }
    if (Math.hypot(e.clientX - pendingWindowDrag.x, e.clientY - pendingWindowDrag.y) < 3) return;
    cancelPendingWindowDrag();
    host?.postMessage({ type: 'window-drag' });
  }

  function syncWindowChrome() {
    const showChrome = isWindowedChromeVisible();
    if (windowChromeEl) windowChromeEl.hidden = !showChrome;
    if (!showChrome) {
      chromeHovered = false;
      cancelPendingWindowDrag();
    }
    if (windowChromeActions) windowChromeActions.inert = !showChrome || dockEl.inert;
    if (winMaximizeBtn) {
      const maximized = Boolean(media.isMaximized);
      const label = maximized ? '向下还原' : '最大化';
      winMaximizeBtn.classList.toggle('is-maximized', maximized);
      winMaximizeBtn.setAttribute('aria-label', label);
      winMaximizeBtn.title = label;
    }
    if (switchMonitorBtn) {
      switchMonitorBtn.hidden = !host || !media.hasMultipleMonitors;
    }
  }

  function closeFocus() {
    host?.postMessage({ type: 'close' });
  }

  function enterCinemaQuiet() {
    if (dockHovered || chromeHovered || isAnyPopoverOpen() ||
        dockEl.querySelector(':focus-visible') || windowChromeActions?.querySelector(':focus-visible')) return;
    clearTimeout(hiddenTimer);
    quietEnteredAt = performance.now();
    dockEl.inert = true;
    if (windowChromeActions) windowChromeActions.inert = true;
    document.body.classList.add('is-quiet');
    window.focusGradFlow?.setPointer?.(0.5, 0.5, false);
  }

  function scheduleAutoHide(delayMs = 2200) {
    clearTimeout(hiddenTimer);
    if (dockEl.inert || dockHovered || chromeHovered || isAnyPopoverOpen()) return;
    hiddenTimer = setTimeout(enterCinemaQuiet, delayMs);
  }

  function wake(delayMs = 2200) {
    const wasQuiet = dockEl.inert;
    dockEl.inert = false;
    if (windowChromeActions) windowChromeActions.inert = !isWindowedChromeVisible();
    document.body.classList.remove('is-quiet');
    if (wasQuiet && !animationFrame) tick();
    scheduleAutoHide(delayMs);
  }

  dockEl.addEventListener('pointerenter', (e) => {
    if (e.pointerType === 'touch' || dockEl.inert) return;
    dockHovered = true;
    wake();
  });
  dockEl.addEventListener('pointerleave', () => {
    dockHovered = false;
    scheduleAutoHide(1800);
  });
  dockEl.addEventListener('focusin', () => wake());
  dockEl.addEventListener('focusout', () => scheduleAutoHide());
  windowChromeActions?.addEventListener('pointerenter', (e) => {
    if (e.pointerType === 'touch' || windowChromeActions.inert) return;
    chromeHovered = true;
    wake();
  });
  windowChromeActions?.addEventListener('pointerleave', () => {
    chromeHovered = false;
    scheduleAutoHide(1800);
  });
  windowChromeActions?.addEventListener('focusin', () => wake());
  windowChromeActions?.addEventListener('focusout', () => scheduleAutoHide());
  windowDragEl?.addEventListener('pointerdown', (e) => {
    if (!isWindowedChromeVisible() || e.button !== 0) return;
    if (e.detail >= 2) {
      cancelPendingWindowDrag();
      return;
    }
    e.preventDefault();
    wake();
    cancelPendingWindowDrag();
    pendingWindowDrag = { pointerId: e.pointerId, x: e.clientX, y: e.clientY };
    window.addEventListener('pointermove', onWindowDragMove, true);
    window.addEventListener('pointerup', cancelPendingWindowDrag, true);
    window.addEventListener('pointercancel', cancelPendingWindowDrag, true);
    window.addEventListener('blur', cancelPendingWindowDrag);
  });
  windowDragEl?.addEventListener('dblclick', (e) => {
    if (!isWindowedChromeVisible() || e.button !== 0) return;
    e.preventDefault();
    cancelPendingWindowDrag();
    host?.postMessage({ type: 'window-toggle-maximize' });
  });
  winMinimizeBtn?.addEventListener('click', () => host?.postMessage({ type: 'window-minimize' }));
  winMaximizeBtn?.addEventListener('click', () => {
    host?.postMessage({ type: 'window-toggle-maximize' });
    wake();
  });
  winCloseBtn?.addEventListener('click', () => host?.postMessage({ type: 'window-close' }));
  stageStatus.addEventListener('pointerleave', scheduleStatusDismiss);
  stageStatus.addEventListener('focusout', scheduleStatusDismiss);

  // Clicking empty stage toggles instant cinema immersion (movie-player feel)
  stageViewport.addEventListener('pointerdown', () => {
    stagePressWakes = document.body.classList.contains('is-quiet') || isAnyPopoverOpen();
  });
  stageViewport.addEventListener('click', () => {
    dismissStatus();
    if (stagePressWakes || isAnyPopoverOpen() || document.body.classList.contains('is-quiet')) {
      stagePressWakes = false;
      closePopovers();
      wake();
    } else {
      dockHovered = false;
      chromeHovered = false;
      enterCinemaQuiet();
    }
  });

  // Event wiring
  document.querySelector('#prev-stage').addEventListener('click', () => stepStage(-1));
  document.querySelector('#next-stage').addEventListener('click', () => stepStage(1));
  prevLineBtn.addEventListener('click', () => { jumpLine(-1); wake(); });
  nextLineBtn.addEventListener('click', () => { jumpLine(1); wake(); });
  pauseBtn.addEventListener('click', togglePause);
  sceneModeButtons.forEach(btn => btn.addEventListener('click', () => {
    if (sceneMode !== btn.dataset.sceneMode) setSceneMode(btn.dataset.sceneMode);
  }));
  switchMonitorBtn?.addEventListener('click', () => {
    host?.postMessage({ type: 'window-switch-monitor' });
    wake();
  });
  fullBtn.addEventListener('click', toggleFullscreen);
  closeBtn.hidden = !host;
  closeBtn.addEventListener('click', closeFocus);

  advancedToggleBtn.addEventListener('click', () => {
    const open = advancedDrawer.hidden;
    advancedDrawer.hidden = !open;
    advancedToggleBtn.setAttribute('aria-expanded', String(open));
    wake();
  });

  presetButtons.forEach((b) => b.addEventListener('click', () => applyStudioPreset(b.dataset.preset)));
  modeButtons.forEach((b) => b.addEventListener('click', () => chooseMode(b.dataset.mode)));
  blurButtons.forEach((b) => b.addEventListener('click', () => chooseBlur(b.dataset.blur)));

  labForm.addEventListener('submit', (e) => {
    e.preventDefault();
    const val = labInput.value.trim();
    if (!val) return;
    setCustomLyric(null, val);
  });
  function readLabInput(event) {
    if (event.isComposing) return;
    const chars = emojiLibrary.splitGraphemes(labInput.value);
    if (chars.length > maxLyricLength) {
      labInput.value = chars.slice(0, maxLyricLength).join('');
      updateDetectedBadges(labInput.value);
      labDetected.append(labText('lab-egg-pill--hint', '最多 ' + maxLyricLength + ' 个字或表情'));
    } else {
      updateDetectedBadges(labInput.value);
    }
  }
  labInput.addEventListener('input', readLabInput);
  labInput.addEventListener('compositionend', readLabInput);
  labCollections.addEventListener('change', event => {
    labGroup = event.target.value;
    renderLabGroup();
  });
  labViews.forEach(btn => btn.addEventListener('click', () => {
    labView = btn.dataset.labView;
    renderLabGroup();
  }));
  labMode.querySelector('button').addEventListener('click', () => applyStudioPreset('vivid', true));
  labRandomBtn.addEventListener('click', playRandomEasterEgg);
  previewExit.addEventListener('click', () => { endPreview(); tick(); wake(); });
  labResetBtn.addEventListener('click', () => {
    endPreview();
    tick();
    closePopovers();
  });

  galleryScroll?.addEventListener('scroll', () => {
    galleryScrolled = galleryScroll.scrollTop > 0;
  }, { passive: true });
  galleryPopover.addEventListener('toggle', (event) => {
    if (event.newState === 'open') {
      warmScenePreviews();
      syncGalleryTab();
      if (document.getElementById('gallery-tab-assistant')?.checked) {
        scheduleIdleWork(() => window.focusGradFlow?.prewarm?.(activeStage.engine === 'gradflow' ? activeStage : 'silk'), 220);
      }
    } else {
      cancelGradFlowWarm();
    }
    wake();
  });
  galleryPopover.addEventListener('change', (event) => {
    if (!event.target.matches('input[name="gallery-library"]')) return;
    if (galleryScroll && galleryScrolled) {
      galleryScroll.scrollTop = 0;
      galleryScrolled = false;
    }
    if (event.target.id === 'gallery-tab-assistant') {
      scheduleIdleWork(() => window.focusGradFlow?.prewarm?.('silk'), 220);
    }
  });
  studioPopover.addEventListener('toggle', () => {
    // Collapse advanced drawer back cleanly whenever mood picker closes
    if (nativePopover && !studioPopover.matches(':popover-open')) {
      advancedDrawer.hidden = true;
      advancedToggleBtn.setAttribute('aria-expanded', 'false');
    }
    wake();
  });
  labPopover.addEventListener('toggle', () => {
    wake();
    if (nativePopover && labPopover.matches(':popover-open')) {
      labInput.focus({ preventScroll: true });
    }
  });

  function handleFullscreenChange() {
    scheduleMeasure();
    syncFullscreenButton();
    syncWindowChrome();
    dismissStatus();
    if ((host ? media.isFullScreen : document.fullscreenElement) && !isAnyPopoverOpen()) {
      dockHovered = false;
      chromeHovered = false;
      stageViewport.focus({ preventScroll: true });
      enterCinemaQuiet();
    } else {
      wake();
    }
  }
  document.addEventListener('fullscreenchange', handleFullscreenChange);

  // Cursor visibility can generate a synthetic move at the same coordinates.
  document.addEventListener('pointermove', (e) => {
    if (e.pointerType === 'touch') return;
    const dist = lastPtrX < -500 ? 99 : Math.hypot(e.clientX - lastPtrX, e.clientY - lastPtrY);
    const sinceQuiet = performance.now() - quietEnteredAt;
    if (dist < 4 || (sinceQuiet < 260 && dist < 14)) return;
    lastPtrX = e.clientX;
    lastPtrY = e.clientY;
    const revealDepth = Math.min(112, Math.max(64, height * 0.10));
    if (isWindowedChromeVisible() || e.clientY >= height - revealDepth) wake();
    if (dockEl.inert) return;
    const u = Math.max(0, Math.min(1, e.clientX / Math.max(width, 1)));
    const v = Math.max(0, Math.min(1, 1 - e.clientY / Math.max(height, 1)));
    window.focusGradFlow?.setPointer?.(u, v, true);
  }, { passive: true });

  document.addEventListener('pointerleave', () => {
    dockHovered = false;
    chromeHovered = false;
    window.focusGradFlow?.setPointer?.(0.5, 0.5, false);
    scheduleAutoHide(1400);
  });

  document.addEventListener('pointerdown', (e) => {
    if (e.target !== stageViewport && !stageViewport.contains(e.target)) wake();
  }, { passive: true });

  document.addEventListener('visibilitychange', () => {
    if (document.hidden) {
      advanceClock(performance.now());
      stopFrames();
      clearTimeout(rotateTimer);
      clearSongWait();
      releaseBackground();
    } else {
      lastStamp = 0;
      scheduleAutoRotate();
      selectSongScene();
      tick();
    }
  });
  motionQuery.addEventListener('change', () => {
    syncChrome();
    scheduleAutoRotate();
    tick();
  });
  document.addEventListener('focusbackgroundready', (event) => {
    if (event.detail === activeStage.id && motionQuery.matches && !document.hidden) tick();
  });
  window.addEventListener('pagehide', releaseBackground);

  window.addEventListener('hashchange', () => {
    selectManualStage(catalog.resolveStage(location.hash.slice(1) || defaultStage).id);
  });

  function togglePanelFromKeyboard(panel) {
    const trigger = dockEl.querySelector(`[popovertarget="${panel.id}"]`);
    wake();
    trigger.focus({ preventScroll: true });
    trigger.click();
  }

  document.addEventListener('keydown', (e) => {
    if (e.defaultPrevented || e.isComposing || e.altKey || e.ctrlKey || e.metaKey || e.key === 'Shift') return;
    const wasQuiet = dockEl.inert;
    const key = e.key;
    if (key === 'Tab') {
      wake();
      if (wasQuiet && !stageStatus.contains(e.target)) {
        const buttons = dockEl.querySelectorAll('button:not(:disabled):not([hidden])');
        e.preventDefault();
        (e.shiftKey ? buttons[buttons.length - 1] : buttons[0]).focus({ preventScroll: true });
      }
      return;
    }
    if (key === 'Escape') {
      if (isAnyPopoverOpen()) { e.preventDefault(); closePopovers(); }
      else if (previewLine) { e.preventDefault(); if (!e.repeat) { endPreview(); tick(); wake(); } }
      else if (host) { e.preventDefault(); if (!e.repeat) closeFocus(); }
      return;
    }
    if (e.target.isContentEditable || e.target.matches?.('input, textarea, select')) return;
    if (key === ' ' && e.target.closest?.('button, a[href]')) return;
    if (key.startsWith('Arrow') && isAnyPopoverOpen()) return;
    const low = key.toLowerCase();
    if (key === 'ArrowRight') { e.preventDefault(); if (!e.repeat) jumpLine(1); }
    else if (key === 'ArrowLeft') { e.preventDefault(); if (!e.repeat) jumpLine(-1); }
    else if (key === '[' || key === 'ArrowUp') { e.preventDefault(); stepStage(-1); }
    else if (key === ']' || key === 'ArrowDown') { e.preventDefault(); stepStage(1); }
    else if (key === ' ') { e.preventDefault(); if (!e.repeat) togglePause(); }
    else if (low === 'f') { e.preventDefault(); if (!e.repeat) toggleFullscreen(); }
    else if (low === 'b') {
      const order = ['smart', 'soft', 'crisp'];
      chooseBlur(order[(order.indexOf(blurMode) + 1) % order.length]);
    } else if (low === 'e') {
      const order = ['vivid', 'poetic', 'minimal'];
      const cur = resolveActivePresetKey();
      applyStudioPreset(order[(order.indexOf(cur) + 1) % order.length]);
    } else if (low === 'm') { chooseMode(mode === 'letters' ? 'line' : 'letters'); }
    else if (low === 'g') {
      if (!e.repeat) togglePanelFromKeyboard(galleryPopover);
    } else if (low === 'a') {
      if (!e.repeat) togglePanelFromKeyboard(studioPopover);
    } else if (low === 'l') {
      if (!e.repeat && !previewLine) togglePanelFromKeyboard(labPopover);
    }
  });

  window.addEventListener('focus-flag-font-ready', () => tick());
  let resizeTimer = 0;
  function scheduleMeasure() {
    clearTimeout(resizeTimer);
    resizeTimer = setTimeout(() => { measure(); tick(); }, 80);
  }
  function watchDensity() {
    const density = matchMedia(`(resolution: ${window.devicePixelRatio || 1}dppx)`);
    density.addEventListener('change', () => {
      if (activeStage.engine === 'sea') scheduleMeasure();
      watchDensity();
    }, { once: true });
  }
  window.addEventListener('resize', scheduleMeasure);
  watchDensity();

  buildMenus();
  syncMediaChrome();
  syncFullscreenButton();
  syncWindowChrome();
  const initialStage = catalog.STAGES.some(stage => stage.id === savedScene.stage) ? savedScene.stage : defaultStage;
  chooseStage(location.hash.slice(1) || initialStage, true);
  wake(2400);
  scheduleIdleWork(warmScenePreviews, 180);
  host?.addEventListener('message', receiveMediaState);
  host?.postMessage({ type: 'ready' });
  window.dispatchEvent(new Event('focusviewerready'));
})();
