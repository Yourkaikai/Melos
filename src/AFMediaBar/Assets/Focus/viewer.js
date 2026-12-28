(() => {
  'use strict';

  const catalog = window.focusCatalog;
  const ui = window.focusText;
  const { t } = ui;
  ui.setLanguage(new URLSearchParams(location.search).get('lang'));
  const timeline = window.focusMediaTimeline;
  const host = window.chrome?.webview;
  for (const type of ['dragover', 'drop', 'dragstart'])
    document.addEventListener(type, event => event.preventDefault(), true);
  const stageViewport = document.querySelector('#stage-viewport');
  const lyricPage = document.querySelector('.lyric-page');
  const bgWrap = document.querySelector('.stage-bg-wrap');
  const bgCanvas = document.querySelector('#bg-canvas');
  const bgCtx = bgCanvas.getContext('2d', { alpha: false });
  const lyricCanvas = document.querySelector('#lyric-canvas');
  const lyricCtx = lyricCanvas.getContext('2d', { alpha: true });
  const bilingualBox = document.querySelector('#focus-bilingual');
  const bilingualTextEl = document.querySelector('#focus-bilingual-text');
  const lyricLive = document.querySelector('#lyric');
  const emptyState = document.querySelector('#focus-empty');
  const restDots = document.querySelector('#rest-dots');
  const emptyTitle = document.querySelector('#focus-title');
  const emptyDetail = document.querySelector('#focus-detail');
  const sleeve = document.querySelector('#focus-art');
  const trackArt = document.querySelector('#track-art');
  const trackStrip = document.querySelector('#track-strip');
  const trackSeek = document.querySelector('#track-seek');
  const trackName = document.querySelector('#track-name');
  const trackArtist = document.querySelector('#track-artist');
  const trackPosition = document.querySelector('#track-position');
  const trackDuration = document.querySelector('#track-duration');
  let scrub = null;
  let pendingSeek = null;
  let seekSequence = 0;
  const focusNow = document.querySelector('#focus-now');
  const photoTrigger = document.querySelector('#photo-trigger');
  const albumLight = document.querySelector('#album-light');

  let clockTimer = 0;
  const phraseFill = document.querySelector('#phrase-fill');
  const dockEl = document.querySelector('#dock');
  const dockMore = document.querySelector('#dock-more');
  const dockPlayback = document.querySelector('#dock-playback');
  const dockTools = document.querySelector('#dock-tools');

  const stageTrigger = document.querySelector('#stage-trigger');
  const galleryActiveSwatch = document.querySelector('#gallery-active-swatch');
  const galleryActiveName = document.querySelector('#gallery-active-name');
  const galleryActiveNote = document.querySelector('#gallery-active-note');
  const galleryActiveMeta = document.querySelector('#gallery-active-meta');
  const studioInkHint = document.querySelector('#studio-ink-hint');
  const inkHost = document.querySelector('#ink-pills');
  const labTriggerBtn = document.querySelector('#lab-trigger');
  const bilingualToggleBtn = document.querySelector('#bilingual-toggle');
  const bilingualGlyphEl = document.querySelector('#bilingual-glyph');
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
  const prevTrackBtn = document.querySelector('#prev-track');
  const nextTrackBtn = document.querySelector('#next-track');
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
  const galleryPage = document.querySelector('#stage-gallery');
  const galleryScroll = galleryPage.querySelector('.gallery-scroll');
  const studioPopover = document.querySelector('#studio-popover');

  const presetButtons = [...document.querySelectorAll('[data-preset]')];
  const modeButtons = [...document.querySelectorAll('[data-mode]')];
  const restButtons = [...document.querySelectorAll('[data-rest-style]')];
  const restPreference = 'melos.focus.interlude.v1';
  let restStyle = 'dots';
  try { if (localStorage.getItem(restPreference) === 'cover') restStyle = 'cover'; } catch {}
  const blurButtons = [...document.querySelectorAll('[data-blur]')];
  const backgroundMotionButtons = [...document.querySelectorAll('[data-background-motion]')];

  const faceButtons = [...document.querySelectorAll('[data-face]')];
  const sizeButtons = [...document.querySelectorAll('[data-type-size]')];
  const typeKey = 'melos.focus.typography.v1';
  const typeSizes = { small: .89, normal: 1, large: 1.13 };
  let fontChoice = 'auto';
  let typeSize = 'normal';
  let typePreview = null;
  let typeTimer = 0;
  let lyricType;
  try {
    const saved = JSON.parse(localStorage.getItem(typeKey));
    if (faceButtons.some(btn => btn.dataset.face === saved?.face)) fontChoice = saved.face;
    if (sizeButtons.some(btn => btn.dataset.typeSize === saved?.size)) typeSize = saved.size;
  } catch {}

  const motionQuery = matchMedia('(prefers-reduced-motion: reduce)');
  const forcedColors = matchMedia('(forced-colors: active)');
  const DEFAULT_FONT_STACKS = catalog?.FONT_STACKS ? { ...catalog.FONT_STACKS } : null;
  let media = { isConnected: false, isPlaying: false, canPlayPause: false, canSeek: false, canSkipPrevious: false, canSkipNext: false,
    title: '', artist: '', position: 0, duration: 0, playbackRate: 1, receivedAt: 0,
    isFullScreen: Boolean(host), isMaximized: false, hasMultipleMonitors: false,
    isWindowActive: host ? false : Boolean(document.hasFocus?.()),
    bilingualGlyph: '', bilingualLabel: '', bilingualTooltip: '' };
  let lyrics = [];
  let hasReceivedHostState = false;
  let readyRetryTimer = 0;
  let readyRetryCount = 0;
  const MAX_READY_RETRIES = 5;
  const READY_RETRY_INTERVAL_MS = 400;

  function stopReadyRetry() {
    if (readyRetryTimer) {
      clearTimeout(readyRetryTimer);
      readyRetryTimer = 0;
    }
  }

  function postHostReady() {
    if (!host) return;
    host.postMessage({ type: 'ready' });
    if (hasReceivedHostState || document.hidden || readyRetryCount >= MAX_READY_RETRIES) {
      stopReadyRetry();
      return;
    }
    stopReadyRetry();
    readyRetryTimer = setTimeout(() => {
      readyRetryTimer = 0;
      if (hasReceivedHostState || document.hidden || readyRetryCount >= MAX_READY_RETRIES) return;
      readyRetryCount++;
      postHostReady();
    }, READY_RETRY_INTERVAL_MS);
  }

  function requestHostState() {
    if (!host || document.hidden) return;
    if (!hasReceivedHostState) {
      readyRetryCount = 0;
      postHostReady();
      return;
    }
    host.postMessage({ type: 'requestState' });
  }
  let bilingualEnabled = false;
  let activeFontFamilyCss = '';
  let activeLatinFontCss = '';
  let activeCjkFontCss = '';
  let lastBilingualLineKey = '';
  let lastBilingualLayoutKey = '';
  let lastTranslationOffset;
  let lastBilingualTopPx = -1;
  let lastBilingualSizePx = -1;
  let lastBilingualWidthPx = -1;
  let lastBilingualLiftPx = 0;
  let lastBilingualScript = '';
  let lastBilingualTone = '';
  let lastBilingualFont = '';
  let lastBilingualInk = '';
  let bilingualLiftResetTimer = 0;
  const BILINGUAL_LIFT_RESET_DELAY_MS = 2200;
  let previewLine = null;
  let previewStartedAt = 0;
  let previewPausedAge = null;
  let customLineText = '';

  // 3 visual-first mood presets (1-tap coordinated feel)
  const STUDIO_PRESETS = {
    vivid:   { mode: 'letters', fx: 'cute',   blur: 'smart' },
    poetic:  { mode: 'letters', fx: 'poetic', blur: 'smart' },
    minimal: { mode: 'line',    fx: 'off',    blur: 'soft' },
  };

  // Runtime state
  const defaultStage = 'sea';
  let activeStage = catalog.resolveStage(defaultStage);
  let readingStage = activeStage;
  const pictureStage = { ...catalog.resolveStage('cyber'), id: 'personal', group: 'curated',
    engine: 'picture', shaderType: null, polarity: 'dark', softFocus: 0, poster: null, semanticMode: 'cute' };
  const pictureFile = document.querySelector('#picture-file');
  const picturePick = document.querySelector('#picture-pick');
  const pictureUse = document.querySelector('#picture-use');
  const pictureRemove = document.querySelector('#picture-remove');
  let picture = null;
  let pictureGeneration = 0;
  let stageRevision = 0;
  let inkOverride = 'auto';
  let semanticMode = 'cute';
  let semanticChoice = null;
  let blurMode = 'smart';
  let followBeat = true;
  // Keep the existing studio preference shared by every background except Icecloud.
  const modeDefaults = { mode: 'letters', icecloudMode: 'line' };
  const lyricModes = { ...modeDefaults };
  const modeKey = stage => stage.id === 'icecloud' ? 'icecloudMode' : 'mode';
  const lyricMode = stage => lyricModes[modeKey(stage)];
  const studioKey = 'melos.focus.studio.v1';
  try {
    const saved = JSON.parse(localStorage.getItem(studioKey));
    // An untouched mood follows the scene. Changing only ink or blur must not pin it.
    if (Object.values(STUDIO_PRESETS).some(p => p.fx === saved?.fx))
      semanticChoice = semanticMode = saved.fx;
    for (const key of Object.keys(modeDefaults)) {
      if (['line', 'letters'].includes(saved?.[key])) lyricModes[key] = saved[key];
    }
    if (['smart', 'soft', 'crisp'].includes(saved?.blur)) blurMode = saved.blur;
    followBeat = saved?.followBeat !== false;
    if (catalog.INK_ENGINES.some(e => e.id === saved?.ink)) inkOverride = saved.ink;
  } catch {}

  function saveStudio() {
    try {
      localStorage.setItem(studioKey, JSON.stringify({
        fx: semanticChoice, ...lyricModes, blur: blurMode, ink: inkOverride, followBeat
      }));
    } catch {}
  }

  let savedScene = {};
  const scenePreferenceKey = 'focus.background';
  try { savedScene = JSON.parse(localStorage.getItem(scenePreferenceKey)) || {}; } catch {}
  let sceneMode = ['song', 'rotate'].includes(savedScene.mode) ? savedScene.mode : 'fixed';
  let songChoice = null;
  let songTimer = 0;
  let rotateTimer = 0;
  const paletteKey = 'melos.focus.albumColors.v1';
  let usePalette = true;
  let albumPalette = null;
  try { usePalette = localStorage.getItem(paletteKey) !== 'off'; } catch {}

  let width = innerWidth;
  let height = innerHeight;
  let lastStamp = 0;
  let animationFrame = 0;
  let nextPaintAt = 0;
  let phraseTimer = 0;
  let sceneTime = 0;
  let currentTravel = 0;
  let hiddenTimer = 0;
  let revealTimer = 0;
  let backgroundDissolve = null;
  let readingChange = false;
  let displayedPaper = 0;
  let lyricDissolve = null;
  let lyricCanvasHasInk = false;
  let relayActive = false;
  let dustPaint;
  let bgBlurPx = 0;
  let bgNeedsRepaint = true;
  let lastBgPaintStamp = 0;
  let bgDtAcc = 0;
  let cachedDockHeight = 48;
  let bgBlurCanvas = null;
  let bgBlurCtx = null;

  let dockHovered = false;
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

  const allPopovers = [studioPopover, labPopover];
  const galleryOpen = () => isPopoverOpen(studioPopover) && !galleryPage.hidden;

  // Both dock buttons point at this view. Switching their destination in place
  // prevents a light-dismiss and reopen from moving the lyrics twice.
  for (const trigger of dockEl.querySelectorAll('[data-studio]')) {
    trigger.addEventListener('click', event => {
      const page = trigger.dataset.studio;
      if (isPopoverOpen(studioPopover)) {
        if (page === studioPopover.dataset.page) return;
        event.preventDefault();
      }
      showStudioPage(page);
    });
  }

  const nativePopover = typeof HTMLElement.prototype.showPopover === 'function';
  if (!nativePopover) {
    document.querySelectorAll('[popovertarget]').forEach((btn) => {
      btn.addEventListener('click', (e) => {
        if (e.defaultPrevented) return;
        const target = document.getElementById(btn.getAttribute('popovertarget'));
        if (!target) return;
        e.preventDefault();
        const open = target.classList.toggle(':popover-open');
        if (!open || target !== studioPopover) resetStudio();
        if (open) {
          trackFade.clear();
          allPopovers.forEach((el) => {
            if (el !== target) el.classList.remove(':popover-open');
          });
          if (target === studioPopover) openStudio();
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
      resetStudio();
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
  // One gesture can audition several finishes. Only activating a button saves one.
  const sidePreview = matchMedia('(min-width: 800px) and (min-height: 480px)');
  let inkPreview = null;
  let inkTimer = 0;

  function syncInkHint() {
    const id = inkPreview || inkOverride;
    const activeId = id === 'auto' ? activeStage.inkStyle : id;
    const engine = catalog.INK_ENGINES.find(item => item.id === activeId);
    const label = ui.ink(engine || catalog.INK_ENGINES[0]).label;
    const key = inkPreview ? 'previewInk' : id === 'auto' ? 'autoInk' : 'manualInk';
    studioInkHint.textContent = t(key, label);
    studioInkHint.classList.toggle('sr-only', !inkPreview);
    inkButtons.forEach((btn, value) => {
      btn.toggleAttribute('data-matched', inkOverride === 'auto' && value === activeStage.inkStyle);
    });
  }

  function previewInk(id) {
    clearTimeout(inkTimer);
    if (id === inkOverride) id = null;
    if (inkPreview === id) return;
    const apply = () => {
      inkPreview = id;
      syncInkHint();
      tick();
    };
    if (!id) apply();
    else if (sidePreview.matches && !motionQuery.matches && !forcedColors.matches) {
      inkTimer = setTimeout(() => { if (isPopoverOpen(studioPopover) && studioPopover.dataset.page === 'lyrics') apply(); }, 150);
    }
  }

  function paintInks() {
    if (isPopoverOpen(studioPopover) && studioPopover.dataset.page === 'lyrics' && !forcedColors.matches)
      window.focusBrushSwatches.paint(inkHost, document.body.dataset.polarity !== 'dark');
  }

  // A single still of the actual scene for the active gallery tile.
  let refreshSwatches = false;
  const stageSample = document.createElement('canvas');
  stageSample.width = 272;
  stageSample.height = 148;
  const sampleCtx = stageSample.getContext('2d');
  function sampleBackdrop() {
    if (!galleryOpen() || !sampleCtx || !bgCanvas.width) return;
    const { width: w, height: h } = stageSample;
    if (activeStage.engine === 'sea') window.focusSea.drawSnapshot(sampleCtx, w, h);
    else sampleCtx.drawImage(bgCanvas, 0, 0, w, h);
    const paint = host => {
      let image = host.querySelector('.scene-sample');
      if (!image) {
        image = document.createElement('canvas');
        image.width = w;
        image.height = h;
        image.className = 'scene-sample';
        image.setAttribute('aria-hidden', 'true');
        host.prepend(image);
      }
      image.getContext('2d')?.drawImage(stageSample, 0, 0);
    };
    paint(galleryActiveSwatch);
    const active = tileButtons.get(activeStage.id)?.querySelector('.stage-tile__swatch');
    const old = galleryPage.querySelector('.stage-tile .scene-sample');
    if (old && old.parentElement !== active) {
      old.width = old.height = 1;
      old.remove();
    }
    if (active) paint(active);
  }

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
    img.src = 'scene-previews.webp?v=20261228-mode';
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
      if (!document.hidden && activeStage.engine === 'gradflow' && isPopoverOpen(studioPopover)) window.focusGradFlow?.prewarm?.(stage);
    }, delayMs);
  }

  function buildMenus() {
    const assistantHost = document.querySelector('#gallery-assistant');
    const curatedHost = document.querySelector('#gallery-curated');

    for (const [index, stage] of catalog.STAGES.entries()) {
      const btn = document.createElement('button');
      btn.className = 'stage-tile';
      btn.dataset.stageId = stage.id;
      btn.setAttribute('aria-pressed', 'false');
      setScenePreview(btn, index, stage);

      const sw = document.createElement('span');
      sw.className = 'stage-tile__swatch';
      sw.setAttribute('aria-hidden', 'true');
      sw.style.backgroundImage = swatchGradient(stage.swatch);

      const info = document.createElement('span');
      info.className = 'stage-tile__info';
      const title = document.createElement('span');
      title.className = 'stage-tile__title';
      const sub = document.createElement('span');
      sub.className = 'stage-tile__sub';

      info.append(title, sub);
      btn.append(sw, info);
      btn.addEventListener('click', () => {
        cancelGradFlowWarm();
        selectManualStage(stage.id);
      });
      if (stage.engine === 'gradflow') {
        btn.addEventListener('pointerenter', () => scheduleGradFlowPrewarm(stage, 80), { passive: true });
        btn.addEventListener('pointerleave', cancelGradFlowWarm, { passive: true });
      }

      if (stage.group === 'assistant') {
        assistantHost.append(btn);
      } else {
        curatedHost.append(btn);
      }
      tileButtons.set(stage.id, btn);
    }

    inkHost.addEventListener('pointerleave', () => previewInk(null));
    for (const engine of catalog.INK_ENGINES) {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'ink-pill';
      btn.dataset.inkId = engine.id;
      btn.setAttribute('aria-pressed', String(engine.id === inkOverride));
      const automatic = engine.id === 'auto';
      if (!automatic) {
        const sample = document.createElement('canvas');
        sample.setAttribute('aria-hidden', 'true');
        btn.append(sample);
      }
      btn.append(document.createElement('span'));
      function audition() {
        if (!automatic && !motionQuery.matches && !forcedColors.matches &&
            perfTier !== 'minimal' && perfTier !== 'efficiency') window.focusBrushSwatches.play(btn);
        previewInk(engine.id);
      }
      btn.addEventListener('pointerenter', e => { if (e.pointerType === 'mouse') audition(); });
      if (automatic) btn.addEventListener('pointerleave', () => previewInk(null));
      btn.addEventListener('focus', () => { if (btn.matches(':focus-visible')) audition(); });
      btn.addEventListener('blur', () => previewInk(null));
      btn.addEventListener('click', () => {
        clearTimeout(inkTimer);
        inkPreview = null;
        chooseInk(automatic && inkOverride === 'auto' ? activeStage.inkStyle : engine.id);
      });
      (automatic ? document.querySelector('#ink-auto') : inkHost).append(btn);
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
      label.append(radio, document.createTextNode(''));
      labCollections.append(label);
    }
    localizeMenus();
  }

  function localizeMenus() {
    ui.localizeDocument(document);
    for (const stage of catalog.STAGES) {
      const btn = tileButtons.get(stage.id);
      const { name, texture, note } = ui.stage(stage);
      btn.title = note || name;
      btn.querySelector('.stage-tile__title').textContent = name;
      btn.querySelector('.stage-tile__sub').textContent = texture === name ? '' : texture;
    }
    for (const group of ['assistant', 'curated']) {
      const count = document.querySelector('#gallery-' + group).childElementCount;
      document.querySelector('#' + group + '-count').textContent = t('count', count);
    }
    for (const engine of catalog.INK_ENGINES) {
      const btn = inkButtons.get(engine.id);
      const ink = ui.ink(engine);
      btn.lastElementChild.textContent = engine.id === 'auto' ? ink.short : ink.label;
      btn.setAttribute('aria-description', ink.desc);
      if (engine.id === 'auto') btn.title = ink.desc;
    }
    for (const radio of labCollections.querySelectorAll('input')) {
      const group = emojiLibrary.collections.find(item => item.id === radio.value);
      radio.nextSibling.textContent = ui.collection(group);
    }
    // Keep the active chip and scroll position while translating the open lab.
    const active = [...labPresetsHost.children].indexOf(document.activeElement);
    const offset = labPresetsHost.scrollTop;
    renderLabGroup();
    labPresetsHost.scrollTop = offset;
    if (active >= 0) labPresetsHost.children[active]?.focus({ preventScroll: true });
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
    labPresetsHost.setAttribute('aria-label', t(browsing ? 'emojiThemeLabel' : 'sampleThemeLabel', ui.collection(group)));
    for (const source of items.filter(item => item.group === labGroup)) {
      const btn = document.createElement('button');
      const item = browsing ? source : ui.sample(source);
      const text = browsing ? ui.motif(source) : item.parts.join('');
      btn.type = 'button';
      btn.className = 'lab-chip';
      btn.dataset.text = text;
      btn.setAttribute('aria-pressed', String(text === customLineText));
      btn.title = browsing ? t('playSample', text) : item.description;
      const icons = labText('lab-chip__icons', browsing ? item.emoji :
        emojiLibrary.select(text).map(hit => hit.emoji).join(''));
      icons.setAttribute('aria-hidden', 'true');
      btn.append(icons);
      if (browsing) {
        btn.append(labText('lab-chip__name', text));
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
      labDetected.append(labText('lab-egg-pill--hint', t('plain')));
      return;
    }
    for (const hit of hits) {
      const pill = document.createElement('span');
      pill.className = 'lab-egg-pill';
      const picture = labText('lab-egg-icon', hit.emoji);
      picture.setAttribute('aria-hidden', 'true');
      pill.title = ui.motif(hit);
      pill.append(picture, document.createTextNode(hit.word));
      labDetected.append(pill);
    }
  }

  let lastRandomText = '';
  function playRandomEasterEgg() {
    const pool = emojiLibrary.randomPool.filter(item => item.group === labGroup)
      .map(ui.sample).filter(item => item.parts.join('') !== lastRandomText);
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

  function resolveBgBlurPx() {
    if (blurMode === 'soft') return activeStage.engine === 'sea' ? 2 : 12;
    if (blurMode === 'crisp') return 0;
    return activeStage.softFocus || 0;
  }

  function applySoftFocus() {
    const px = resolveBgBlurPx();
    document.documentElement.style.setProperty('--bg-blur', `${px}px`);
    document.body.dataset.bgBlur = px > 0 ? 'on' : 'off';
    if (px !== bgBlurPx) {
      bgBlurPx = px;
      sizeBackgroundCanvas();
      bgNeedsRepaint = true;
    }
  }

  function syncChrome() {
    syncLyricType();
    const idx = catalog.STAGES.indexOf(activeStage);
    syncAlbumChrome();

    const grad = swatchGradient(activeStage.swatch);
    setScenePreview(document.body, Math.max(0, idx), activeStage);
    setScenePreview(galleryActiveSwatch, Math.max(0, idx), activeStage);
    const personal = activeStage === pictureStage;
    pictureUse.setAttribute('aria-pressed', String(personal));
    const scene = personal ? { name: t('personalScene'), note: t('pictureHint') } : ui.stage(activeStage);
    stageTrigger.title = scene.name + ' · ' + t('changeScene');
    stageTrigger.setAttribute('aria-label', t('backgroundButton') + ' · ' + scene.name);

    galleryActiveSwatch.style.backgroundImage = grad;
    galleryActiveName.textContent = scene.name;
    galleryActiveNote.textContent = sceneMode !== 'song' ? scene.note
      : songChoice ? t(songChoice.note, songChoice.word)
        : t(media.isConnected && media.title ? 'choosing' : 'waiting');
    const effectiveMode = motionQuery.matches && sceneMode === 'rotate' ? 'fixed' : sceneMode;
    sceneModeButtons.forEach(btn => {
      btn.hidden = motionQuery.matches && btn.dataset.sceneMode === 'rotate';
      btn.setAttribute('aria-pressed', String(btn.dataset.sceneMode === effectiveMode));
    });
    galleryActiveMeta.textContent = personal ? '' : `${idx + 1} / ${catalog.STAGES.length}`;

    const activePreset = resolveActivePresetKey();
    const preset = STUDIO_PRESETS[activePreset];
    const mode = lyricMode(activeStage);
    const followsPreset = preset.mode === mode && preset.blur === blurMode;
    const moodNote = document.querySelector('#mood-note');
    moodNote.hidden = followsPreset;
    moodNote.textContent = t(!semanticChoice && mode === modeDefaults[modeKey(activeStage)] && blurMode === 'smart' ? 'typeAuto' : 'custom');
    presetButtons.forEach(b => b.setAttribute('aria-pressed', String(followsPreset && b.dataset.preset === activePreset)));
    restButtons.forEach(b => b.setAttribute('aria-pressed', String(b.dataset.restStyle === restStyle)));
    modeButtons.forEach((b) => b.setAttribute('aria-pressed', String(b.dataset.mode === mode)));
    blurButtons.forEach((b) => b.setAttribute('aria-pressed', String(b.dataset.blur === blurMode)));
    backgroundMotionButtons.forEach(b => b.setAttribute('aria-pressed',
      String(b.dataset.backgroundMotion === (followBeat ? 'beat' : 'gentle'))));

    syncInkHint();

    tileButtons.forEach((btn, id) => btn.setAttribute('aria-pressed', String(id === activeStage.id)));
    inkButtons.forEach((btn, id) => btn.setAttribute('aria-pressed', String(id === inkOverride)));

    labTriggerBtn.classList.toggle('is-active', Boolean(customLineText));
    labResetBtn.hidden = !customLineText;
    previewExit.hidden = !previewLine;
    labTriggerBtn.hidden = false;
    labStatus.textContent = customLineText
      ? t('previewing', customLineText)
      : t('previewHint');
    labPresetsHost.querySelectorAll('.lab-chip').forEach((btn) => {
      btn.setAttribute('aria-pressed', String(Boolean(customLineText) && btn.dataset.text === customLineText));
    });
    labMode.hidden = semanticMode === 'cute';
    labMode.firstElementChild.textContent = t(semanticMode === 'poetic' ? 'lightOnly' : 'textOnly');
    labMode.querySelector('button').title = labMode.firstElementChild.textContent;
    updateDetectedBadges(labInput.value);
    applySoftFocus();
  }

  function applyStudioPreset(key, source) {
    const cfg = STUDIO_PRESETS[key];
    if (!cfg) return;
    lyricModes[modeKey(activeStage)] = cfg.mode;
    semanticChoice = semanticMode = cfg.fx;
    blurMode = cfg.blur;
    // Mood controls pacing and ornaments. Keep the chosen brush.
    saveStudio();
    syncChrome();
    jumpLine(0);
    if (source === 'lab') labInput.focus({ preventScroll: true });
    else if (source !== 'studio') closePopovers();
    wake();
  }

  function setCustomLyric(parts, rawText) {
    const list = Array.isArray(parts) ? parts : splitCustomText(rawText);
    if (!list || !list.length) return;
    const joined = list.join('');
    const len = emojiLibrary.splitGraphemes(joined).length;
    const dur = Math.max(3.8, Math.min(5.6, 2.8 + len * 0.16));
    previewLine = { text: joined, parts: list, duration: dur, native: timeline.requiresNativeText(joined) };
    previewStartedAt = performance.now();
    previewPausedAge = null;
    customLineText = joined;
    lyricDissolve = releaseDissolve(lyricDissolve);
    hideBilingualOverlay(true);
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
    if (restoreFocus) {
      setDockExpanded(true);
      labTriggerBtn.focus({ preventScroll: true });
    }
  }

  function sizeCanvas(canvas, ctx, scale) {
    const w = Math.max(1, Math.round(width * scale));
    const h = Math.max(1, Math.round(height * scale));
    let resized = false;
    if (canvas.width !== w) { canvas.width = w; resized = true; }
    if (canvas.height !== h) { canvas.height = h; resized = true; }
    ctx.setTransform(w / width, 0, 0, h / height, 0, 0);
    return resized;
  }

  function normalizePerfTier(value) {
    return value === 'minimal' || value === 'efficiency' || value === 'balanced' ? value : 'high';
  }

  let perfTier = normalizePerfTier(new URLSearchParams(location.search).get('tier'));
  document.body.dataset.perfTier = perfTier;

  function resolvePerfLimits() {
    if (perfTier === 'minimal') {
      return { bgDpr: 0.65, bgEdge: 720, lyricDpr: 1.0, lyricEdge: 1280, fps: 30 };
    }
    if (perfTier === 'efficiency') {
      return { bgDpr: 0.85, bgEdge: 960, lyricDpr: 1.15, lyricEdge: 1440, fps: 60 };
    }
    if (perfTier === 'balanced') {
      return { bgDpr: 1.0, bgEdge: 1280, lyricDpr: 1.5, lyricEdge: 1920, fps: 60 };
    }
    return { bgDpr: 1.35, bgEdge: 1920, lyricDpr: 2.0, lyricEdge: 2600, fps: 120 };
  }

  function applyPerformanceTier(nextTier) {
    const normalized = normalizePerfTier(nextTier);
    if (normalized === perfTier && document.body.dataset.perfTier === normalized) return;
    perfTier = normalized;
    document.body.dataset.perfTier = normalized;
    measure();
  }

  function sizeBackgroundCanvas() {
    const dpr = window.devicePixelRatio || 1;
    const longEdge = Math.max(1, width, height);
    const limits = resolvePerfLimits();
    const baseScale = Math.min(dpr, limits.bgDpr, limits.bgEdge / longEdge);
    const softDownscale = bgBlurPx > 0 && activeStage.engine !== 'sea'
      ? (1 + bgBlurPx * (perfTier === 'minimal' || perfTier === 'efficiency' ? 0.28 : 0.22))
      : 1;
    const resized = sizeCanvas(bgCanvas, bgCtx, baseScale / softDownscale);
    bgCtx.imageSmoothingEnabled = true;
    bgCtx.imageSmoothingQuality = perfTier === 'minimal' || perfTier === 'efficiency' ? 'medium' : 'high';
    if (resized) {
      bgNeedsRepaint = true;
      if (activeStage.engine === 'sea' && backgroundDissolve?.image)
        bgCtx.drawImage(backgroundDissolve.image, 0, 0, width, height);
    }
    return resized;
  }

  function measure() {
    width = Math.max(1, innerWidth);
    height = Math.max(1, innerHeight);
    cachedDockHeight = dockEl?.offsetHeight || 48;
    lastBilingualLayoutKey = '';
    lastBilingualTopPx = -1;
    lastBilingualSizePx = -1;
    lastBilingualWidthPx = -1;
    bgBlurPx = resolveBgBlurPx();
    document.documentElement.style.setProperty('--bg-blur', `${bgBlurPx}px`);
    document.body.dataset.bgBlur = bgBlurPx > 0 ? 'on' : 'off';
    const dpr = window.devicePixelRatio || 1;
    const longEdge = Math.max(1, width, height);
    const limits = resolvePerfLimits();
    sizeBackgroundCanvas();
    sizeCanvas(lyricCanvas, lyricCtx, Math.min(dpr, limits.lyricDpr, limits.lyricEdge / longEdge));
    bgNeedsRepaint = true;
  }

  function prepareFocusLyrics(rawLines) {
    const valid = rawLines
      .filter((line) => line && typeof line.text === 'string' && line.text.trim() &&
        Number.isFinite(line.start) && Number.isFinite(line.end) && line.end > line.start)
      .slice()
      .sort((a, b) => a.start - b.start);
    const prepared = timeline.prepareLyrics(valid);
    for (let i = 0; i < prepared.length; i++) {
      const rawTrans = typeof valid[i]?.translation === 'string' ? valid[i].translation.trim() : '';
      const origText = prepared[i].text.trim();
      prepared[i].translation = rawTrans && rawTrans !== origText ? rawTrans : '';
    }
    return prepared;
  }

  const CJK_OR_GENERIC_FONT_RE = /^(?:noto\s+(?:sans|serif)\s+sc|source\s+han|songti|pingfang|microsoft\s+(?:yahei|jhenghei)|simsun|simhei|kaiti|fangsong|dengxian|yu\s+gothic|malgun\s+gothic|serif|sans-serif|monospace|system-ui)$/i;

  function splitFontStackEntries(stack) {
    if (!stack || typeof stack !== 'string') return [];
    return stack.split(',').map((entry) => entry.trim()).filter(Boolean);
  }

  function normalizeFontEntryKey(entry) {
    return entry.trim().replace(/^["']|["']$/g, '').toLowerCase();
  }

  function composeScriptAwareFontStack(baseStack, latinFont, cjkFont) {
    const baseEntries = splitFontStackEntries(baseStack);
    let cjkStart = baseEntries.findIndex((entry) => CJK_OR_GENERIC_FONT_RE.test(normalizeFontEntryKey(entry)));
    if (cjkStart < 0) cjkStart = baseEntries.length;
    const latinHead = baseEntries.slice(0, cjkStart);
    const cjkTail = baseEntries.slice(cjkStart);

    const combined = [
      ...splitFontStackEntries(latinFont),
      ...latinHead,
      ...splitFontStackEntries(cjkFont),
      ...cjkTail,
    ];
    const seen = new Set();
    const deduped = [];
    for (const entry of combined) {
      const key = normalizeFontEntryKey(entry);
      if (!key || seen.has(key)) continue;
      seen.add(key);
      deduped.push(entry);
    }
    return deduped.join(', ');
  }

  function applyFocusFontFamily(nextCss, nextLatin, nextCjk) {
    const hasScriptFields = typeof nextLatin === 'string' || typeof nextCjk === 'string';
    const normalizedLatin = typeof nextLatin === 'string' ? nextLatin.trim() : (hasScriptFields ? '' : activeLatinFontCss);
    const normalizedCjk = typeof nextCjk === 'string' ? nextCjk.trim() : (hasScriptFields ? '' : activeCjkFontCss);
    const normalizedCss = hasScriptFields && !normalizedLatin && !normalizedCjk
      ? ''
      : (typeof nextCss === 'string' ? nextCss.trim() : (hasScriptFields ? '' : activeFontFamilyCss));

    if (normalizedCss === activeFontFamilyCss &&
        normalizedLatin === activeLatinFontCss &&
        normalizedCjk === activeCjkFontCss) {
      return false;
    }

    verses.clear();
    activeFontFamilyCss = normalizedCss;
    activeLatinFontCss = normalizedLatin;
    activeCjkFontCss = normalizedCjk;

    if (normalizedLatin || normalizedCjk) {
      if (catalog?.FONT_STACKS && DEFAULT_FONT_STACKS) {
        catalog.FONT_STACKS.sans = composeScriptAwareFontStack(DEFAULT_FONT_STACKS.sans, normalizedLatin, normalizedCjk);
        catalog.FONT_STACKS.serif = composeScriptAwareFontStack(DEFAULT_FONT_STACKS.serif, normalizedLatin, normalizedCjk);
        catalog.FONT_STACKS.star = composeScriptAwareFontStack(DEFAULT_FONT_STACKS.star, normalizedLatin, normalizedCjk);
        document.documentElement.style.setProperty('--focus-lyric-font', catalog.FONT_STACKS.sans);
      } else if (normalizedCss) {
        document.documentElement.style.setProperty('--focus-lyric-font', normalizedCss);
      }
    } else if (!hasScriptFields && normalizedCss) {
      document.documentElement.style.setProperty('--focus-lyric-font', normalizedCss);
      if (catalog?.FONT_STACKS) {
        catalog.FONT_STACKS.sans = normalizedCss;
        catalog.FONT_STACKS.serif = normalizedCss;
        catalog.FONT_STACKS.star = normalizedCss;
      }
    } else {
      document.documentElement.style.removeProperty('--focus-lyric-font');
      if (catalog?.FONT_STACKS && DEFAULT_FONT_STACKS) {
        Object.assign(catalog.FONT_STACKS, DEFAULT_FONT_STACKS);
      }
    }
    syncLyricType();
    window.focusStageType?.clear?.();
    lastBilingualLineKey = '';
    lastBilingualLayoutKey = '';
    lastBilingualTopPx = -1;
    lastBilingualSizePx = -1;
    return true;
  }

  function syncBilingualChrome() {
    if (!bilingualToggleBtn) return;
    bilingualToggleBtn.classList.toggle('is-active', bilingualEnabled);
    bilingualToggleBtn.setAttribute('aria-pressed', String(bilingualEnabled));
    const label = media.bilingualLabel || t('bilingual');
    const tooltip = media.bilingualTooltip || t('bilingualKey');
    const glyph = media.bilingualGlyph || t('glyph');
    if (bilingualToggleBtn.getAttribute('aria-label') !== label) bilingualToggleBtn.setAttribute('aria-label', label);
    if (bilingualToggleBtn.title !== tooltip) bilingualToggleBtn.title = tooltip;
    if (bilingualGlyphEl && bilingualGlyphEl.textContent !== glyph) bilingualGlyphEl.textContent = glyph;
  }

  function setBilingualEnabled(nextEnabled) {
    const normalized = Boolean(nextEnabled);
    if (normalized === bilingualEnabled) return false;
    bilingualEnabled = normalized;
    if (!normalized) {
      hideBilingualOverlay(true);
    } else {
      lastBilingualLineKey = '';
      lastBilingualLayoutKey = '';
      lastBilingualTopPx = -1;
      lastBilingualSizePx = -1;
      lastBilingualWidthPx = -1;
    }
    syncBilingualChrome();
    return true;
  }

  function syncLyricType() {
    const face = typePreview?.face || fontChoice;
    const auto = face === 'auto';
    const key = auto ? activeStage.type[0] : face;
    const tone = key === 'star' ? 'sans' : key;
    const family = (auto ? catalog.FONT_STACKS : DEFAULT_FONT_STACKS)[key];
    const scale = typeSizes[typePreview?.typeSize || typeSize];
    lyricType = { tone, family, scale, auto };
    document.documentElement.style.setProperty('--lyric-face', family);
    document.documentElement.style.setProperty('--lyric-scale', scale);
    // Carry the single-line spacing into the denser CJK stack. Keep the
    // tuned spacing for sea, star particles, photos and explicit font choices.
    const useStageSpacing = auto && !['sea', 'gold', 'personal'].includes(activeStage.id);
    const tracking = activeStage.type[2] * (tone === 'serif' ? .78 : .64);
    document.documentElement.style.setProperty('--scene-tracking', useStageSpacing ? tracking + 'em' : '');
    for (const button of faceButtons) {
      const choice = button.dataset.face;
      button.setAttribute('aria-pressed', String(choice === fontChoice));
      button.style.setProperty('--specimen', choice === 'auto' ? catalog.FONT_STACKS[activeStage.type[0]] : DEFAULT_FONT_STACKS[choice]);
    }
    sizeButtons.forEach(btn => btn.setAttribute('aria-pressed', String(btn.dataset.typeSize === typeSize)));
  }

  function previewType(button) {
    clearTimeout(typeTimer);
    if (!button) {
      if (typePreview) {
        typePreview = null;
        redrawType();
      }
      return;
    }
    if (!sidePreview.matches || forcedColors.matches || motionQuery.matches) return;
    typeTimer = setTimeout(() => {
      if (!isPopoverOpen(studioPopover) || studioPopover.dataset.page !== 'type') return;
      typePreview = button.dataset;
      redrawType();
    }, 155);
  }

  function chooseLyricType(face, size) {
    clearTimeout(typeTimer);
    if (!typePreview && fontChoice === face && typeSize === size) return;
    typePreview = null;
    fontChoice = face;
    typeSize = size;
    try { localStorage.setItem(typeKey, JSON.stringify({ face, size })); } catch {}
    redrawType();
    wake();
  }

  function redrawType() {
    syncLyricType();
    verses.clear();
    window.focusStageType.clear();
    lyricDissolve = releaseDissolve(lyricDissolve);
    lastBilingualLayoutKey = '';
    tick();
  }

  function resolveBilingualStageInk(stage) {
    if (!stage || stage.polarity === 'light') return '';
    const stops = stage.ink?.stops;
    if (Array.isArray(stops) && stops.length > 0 && typeof stops[0] === 'string') {
      return stops[0];
    }
    return '';
  }

  const verseToggle = document.querySelector('#verse-toggle');
  const verseOptions = studioPopover.querySelector('.verse-options');
  const verseButtons = verseOptions.querySelectorAll('button');
  const versePreference = 'melos.focus.multiline.v1';
  let multiEnabled = true;
  try { multiEnabled = localStorage.getItem(versePreference) !== 'off'; } catch {}
  const verses = window.createFocusVerses(document.querySelector('#verse-stack'), (line, index) => {
    if (!multiEnabled || line.unsynced || previewLine || !media.canSeek || lyrics[index] !== line || isAnyPopoverOpen()) return;
    seekLine(line);
    stageViewport.focus({ preventScroll: true });
    if (!dockEl.inert) wake();
  }, clockText);

  function syncVerseToggle() {
    verseToggle.classList.toggle('is-active', multiEnabled);
    verseToggle.setAttribute('aria-pressed', String(multiEnabled));
    verseToggle.hidden = verseOptions.hidden = Boolean(previewLine);
    for (const button of verseButtons) {
      button.setAttribute('aria-pressed', String((button.dataset.verses === 'multi') === multiEnabled));
    }
  }

  function toggleVerses() {
    if (previewLine) return;
    multiEnabled = !multiEnabled;
    try { localStorage.setItem(versePreference, multiEnabled ? 'on' : 'off'); } catch {}
    syncVerseToggle();
    syncChrome();
    tick();
    if (!dockEl.inert) wake();
  }

  function toggleBilingual() {
    if (host) {
      host.postMessage({ type: 'toggleBilingual' });
    } else if (setBilingualEnabled(!bilingualEnabled)) {
      tick();
    }
    if (!dockEl.inert) wake();
  }

  function cancelBilingualLiftReset() {
    if (bilingualLiftResetTimer) {
      clearTimeout(bilingualLiftResetTimer);
      bilingualLiftResetTimer = 0;
    }
  }

  function resetBilingualLiftNow() {
    cancelBilingualLiftReset();
    if (lastBilingualLiftPx !== 0) {
      lyricCanvas.style.setProperty('--bilingual-lift', '0px');
      lastBilingualLiftPx = 0;
    }
  }

  function hideBilingualOverlay(resetLiftImmediately = true) {
    if (bilingualBox && !bilingualBox.hidden) bilingualBox.hidden = true;
    if (bilingualTextEl && bilingualTextEl.textContent) bilingualTextEl.textContent = '';
    if (resetLiftImmediately) {
      resetBilingualLiftNow();
    } else if (lastBilingualLiftPx !== 0 && !bilingualLiftResetTimer) {
      bilingualLiftResetTimer = setTimeout(() => {
        bilingualLiftResetTimer = 0;
        if (lastBilingualLiftPx !== 0 && (!bilingualBox || bilingualBox.hidden)) {
          lyricCanvas.style.setProperty('--bilingual-lift', '0px');
          lastBilingualLiftPx = 0;
        }
      }, BILINGUAL_LIFT_RESET_DELAY_MS);
    }
    lastBilingualLineKey = '';
    lastBilingualLayoutKey = '';
    lastTranslationOffset = undefined;
  }

  function estimateBilingualHeight(rawTrans, transSize, boxWidth, script, tone) {
    const effectiveWidth = script === 'latin'
      ? Math.min(boxWidth, Math.max(220, 56 * transSize * 0.56))
      : Math.max(220, boxWidth);
    const tracking = script === 'cjk' ? .076 : (tone === 'sans' ? .004 : .012);
    const charAdvance = script === 'cjk'
      ? transSize * (1 + tracking)
      : transSize * (0.55 + tracking);
    const estimatedLines = Math.max(1, Math.ceil((rawTrans.length * charAdvance) / Math.max(180, effectiveWidth)));
    const lineHeight = script === 'cjk' ? 1.50 : 1.44;
    return Math.ceil(estimatedLines * transSize * lineHeight);
  }

  function updateBilingualOverlay(phrase, frame, plan) {
    if (!bilingualBox || !bilingualTextEl) return;
    const rawTrans = bilingualEnabled && phrase?.line && !previewLine
      ? (phrase.line.translation || '').trim()
      : '';
    if (!rawTrans || !plan || !plan.glyphs?.length) {
      const keepLiftHysteresis = !phrase && bilingualEnabled && !previewLine && media.isConnected;
      hideBilingualOverlay(!keepLiftHysteresis);
      return;
    }

    cancelBilingualLiftReset();

    const lineKey = `${media.trackId ?? 0}|${phrase.index}|${rawTrans}`;
    const isNewLine = bilingualBox.hidden || lineKey !== lastBilingualLineKey;

    const script = catalog.classifyBilingualScript(rawTrans);
    const { tone, family: fontStack } = lyricType;
    const stageInk = resolveBilingualStageInk(readingStage);
    const layoutKey = `${lineKey}|${width}x${height}|${activeStage.id}|${tone}|${fontStack}|${plan.size.toFixed(1)}|${plan.rows}|${Math.round(plan.lineWidth || 0)}|${isWindowedChromeVisible() ? 1 : 0}`;

    if (isNewLine || layoutKey !== lastBilingualLayoutKey) {
      lastBilingualLayoutKey = layoutKey;

      if (script !== lastBilingualScript) {
        bilingualBox.dataset.script = script;
        lastBilingualScript = script;
      }
      if (tone !== lastBilingualTone) {
        bilingualBox.dataset.tone = tone;
        lastBilingualTone = tone;
      }
      if (fontStack !== lastBilingualFont) {
        bilingualBox.style.setProperty('--bilingual-font-family', fontStack);
        lastBilingualFont = fontStack;
      }
      if (stageInk !== lastBilingualInk) {
        if (stageInk) bilingualBox.style.setProperty('--bilingual-ink-top', stageInk);
        else bilingualBox.style.removeProperty('--bilingual-ink-top');
        lastBilingualInk = stageInk;
      }

      if (isNewLine) {
        lastBilingualLineKey = lineKey;
        bilingualTextEl.textContent = rawTrans;
        bilingualBox.hidden = false;
      }

      // Script-aware optical sizing: CJK glyphs carry ~15% heavier ink box than Latin cap-height,
      // so EN->ZH sits cleanly at ~0.32x–0.36x while ZH/JA->EN pairs gracefully at ~0.31x–0.35x.
      const ratio = script === 'cjk'
        ? (plan.rows >= 2 ? 0.36 : 0.33)
        : (plan.rows >= 2 ? 0.35 : 0.32);
      const minPx = 15;
      const maxPx = script === 'cjk' ? 27 : 26;
      let transSize = Math.round(Math.max(minPx, Math.min(maxPx, plan.size * ratio)) * 10) / 10;

      // Harmonize translation measure with the active primary line width so the pair forms one cohesive silhouette.
      const baseMeasure = Math.max(420, (plan.lineWidth || width * 0.52) * (script === 'cjk' ? 1.06 : 1.12));
      const maxMeasure = Math.min(width * 0.76, script === 'cjk' ? 880 : 940);
      let widthPx = Math.round(Math.min(maxMeasure, Math.max(Math.min(width * 0.72, 460), baseMeasure)));

      // Measure real rendered height of primary + tight Gestalt spacing + translation block,
      // then lift the combined lockup so its visual center of gravity rests near optical center (48%).
      let minTop = plan.centerY - plan.size * 0.5;
      let maxBottom = plan.centerY + plan.size * 0.5;
      for (const glyph of plan.glyphs) {
        if (glyph.inkBounds) {
          if (glyph.inkBounds.top < minTop) minTop = glyph.inkBounds.top;
          if (glyph.inkBounds.bottom > maxBottom) maxBottom = glyph.inkBounds.bottom;
        }
      }
      let gapPx = Math.round(Math.max(15, Math.min(26, plan.size * 0.24)));
      const baseGapPx = gapPx;
      const topSafeMargin = isWindowedChromeVisible() ? 52 : Math.round(Math.max(20, height * 0.036));
      const maxHeadroomUpLift = Math.max(0, Math.floor(minTop - topSafeMargin));
      const dockHeight = cachedDockHeight || 48;
      const dockTop = height - 20 - dockHeight;
      const clearance = Math.round(Math.max(18, Math.min(44, height * 0.042)));
      const bottomLimit = dockTop - clearance;

      const computeOpticalLift = (transH, gap) => {
        const lockupHeight = (maxBottom - minTop) + gap + transH;
        const desiredCenter = height * 0.478;
        const currentCenter = minTop + lockupHeight * 0.5;
        const baseMaxUpLift = Math.max(12, Math.min(height * 0.085, (gap + transH) * 0.54, maxHeadroomUpLift));
        const desiredLift = Math.max(10, Math.min(baseMaxUpLift, Math.max(0, currentCenter - desiredCenter) + (gap + transH) * 0.24));
        return -Math.round(Math.min(desiredLift, maxHeadroomUpLift));
      };

      let liftPx = 0;
      let rawTop = 0;
      const fitWithHeadroom = (transH) => {
        const maxExtraUpLift = Math.min(maxHeadroomUpLift, Math.max(Math.abs(liftPx), Math.round(height * 0.18)));
        const minGapPx = Math.max(10, Math.round(baseGapPx * 0.72));
        const neededOverflow = (Math.round(maxBottom + liftPx + gapPx) + transH) - bottomLimit;
        if (neededOverflow > 0) {
          const extraLift = Math.min(neededOverflow, Math.max(0, maxExtraUpLift - Math.abs(liftPx)));
          liftPx -= extraLift;
        }
        rawTop = Math.round(maxBottom + liftPx + gapPx);
        if (rawTop + transH > bottomLimit && gapPx > minGapPx) {
          const gapShrink = Math.min(gapPx - minGapPx, (rawTop + transH) - bottomLimit);
          gapPx -= gapShrink;
          rawTop = Math.round(maxBottom + liftPx + gapPx);
        }
      };

      // Pure-JS math fitting first so short viewports never trigger multi-pass layout thrashing.
      let estH = estimateBilingualHeight(rawTrans, transSize, widthPx, script, tone);
      liftPx = computeOpticalLift(estH, gapPx);
      rawTop = Math.round(maxBottom + liftPx + gapPx);

      if (rawTop + estH > bottomLimit) {
        const expandedMeasure = Math.round(Math.min(width * 0.80, script === 'cjk' ? 960 : 1020));
        if (expandedMeasure > widthPx + 16) {
          widthPx = expandedMeasure;
          estH = estimateBilingualHeight(rawTrans, transSize, widthPx, script, tone);
        }
        fitWithHeadroom(estH);

        const minFitPx = 12;
        for (let step = 0; step < 10 && rawTop + estH > bottomLimit && transSize > minFitPx; step++) {
          transSize = Math.max(minFitPx, Math.round((transSize - 1.5) * 10) / 10);
          estH = estimateBilingualHeight(rawTrans, transSize, widthPx, script, tone);
          gapPx = baseGapPx;
          liftPx = computeOpticalLift(estH, gapPx);
          fitWithHeadroom(estH);
        }
      }

      if (transSize !== lastBilingualSizePx) {
        bilingualBox.style.setProperty('--bilingual-font-size', `${transSize}px`);
        lastBilingualSizePx = transSize;
      }
      if (widthPx !== lastBilingualWidthPx) {
        bilingualBox.style.setProperty('--bilingual-width', `${widthPx}px`);
        lastBilingualWidthPx = widthPx;
      }

      // Single DOM height read after final CSS custom properties are committed.
      const domH = bilingualTextEl.offsetHeight;
      const measuredH = domH > 0 ? domH : estH;
      gapPx = baseGapPx;
      liftPx = computeOpticalLift(measuredH, gapPx);
      rawTop = Math.round(maxBottom + liftPx + gapPx);
      if (rawTop + measuredH > bottomLimit) {
        fitWithHeadroom(measuredH);
      }

      const minNonCollidingTop = Math.round(maxBottom + liftPx + Math.max(8, Math.round(gapPx * 0.6)));
      const topPx = Math.max(minNonCollidingTop, Math.min(rawTop, Math.round(bottomLimit - measuredH)));

      if (liftPx !== lastBilingualLiftPx) {
        lyricCanvas.style.setProperty('--bilingual-lift', `${liftPx}px`);
        lastBilingualLiftPx = liftPx;
      }
      if (topPx !== lastBilingualTopPx) {
        bilingualBox.style.setProperty('--bilingual-top', `${topPx}px`);
        lastBilingualTopPx = topPx;
      }
    }

    const offset = timeline.translationOffset(frame, lyricMode(readingStage) === 'letters' ? frame.wordCues?.[0]?.start : 0);
    if (offset !== lastTranslationOffset) {
      lastTranslationOffset = offset;
      const opacity = timeline.translationOpacity(offset);
      bilingualTextEl.style.opacity = 'calc(var(--bilingual-target-opacity) * ' + opacity + ')';
      bilingualTextEl.style.transform = 'translateY(' + offset + 'px)';
    }
  }

  function resolvePhrase(stamp) {
    if (previewLine) {
      const age = previewPausedAge ?? Math.max(0, (stamp - previewStartedAt) / 1000);
      if (age < previewLine.duration) return { index: 0, line: previewLine, age };
      endPreview();
    }

    const position = timeline.positionAt(media, stamp);
    return timeline.presentationAt(lyrics, position, media.duration, multiEnabled && lyrics.length > 1);
  }

  function paintRest(rest, position, reduced) {
    if (restDots.hidden === Boolean(rest)) restDots.hidden = !rest;
    if (!rest) return;
    // In single-line view the preview moves up before the canvas takes over.
    const liftLead = multiEnabled && lyrics.length > 1 ? 0 : .42;
    for (let i = 0; i < 3; i++) {
      const dot = restDots.children[i];
      const pose = timeline.dotPose(i, position - rest.start, rest.hasNext ? rest.end - position : Infinity, reduced, liftLead);
      dot.style.opacity = pose.opacity.toFixed(3);
      dot.style.transform = 'translateX(' + pose.shift.toFixed(2) + '%) scale(' + pose.scale.toFixed(3) + ')';
    }
  }

  function releaseSoftPass() {
    if (bgBlurCanvas) bgBlurCanvas.width = bgBlurCanvas.height = 1;
    bgBlurCanvas = bgBlurCtx = null;
  }

  function applyBackgroundSoftPass() {
    if (bgBlurPx <= 0 || activeStage.engine === 'sea' || perfTier === 'minimal' || perfTier === 'efficiency') return releaseSoftPass();
    const pw = bgCanvas.width;
    const ph = bgCanvas.height;
    if (pw < 2 || ph < 2) return;
    if (!bgBlurCanvas) {
      bgBlurCanvas = document.createElement('canvas');
      bgBlurCtx = bgBlurCanvas.getContext('2d', { alpha: false });
    }
    if (bgBlurCanvas.width !== pw) bgBlurCanvas.width = pw;
    if (bgBlurCanvas.height !== ph) bgBlurCanvas.height = ph;
    bgBlurCtx.filter = 'blur(1.8px)';
    bgBlurCtx.drawImage(bgCanvas, -2, -2, pw + 4, ph + 4);
    bgBlurCtx.filter = 'none';
    bgCtx.drawImage(bgBlurCanvas, 0, 0, width, height);
  }

  function paintBackground(frame, dt) {
    const coupling = followBeat ? couplingTelemetry : neutralCoupling;
    bgCtx.save();
    try {
      if (activeStage === pictureStage && !picture) {
        bgCtx.fillStyle = '#0b0c10';
        bgCtx.fillRect(0, 0, width, height);
      } else if (activeStage === pictureStage) {
        const scale = Math.max(width / picture.naturalWidth, height / picture.naturalHeight);
        const w = picture.naturalWidth * scale, h = picture.naturalHeight * scale;
        bgCtx.drawImage(picture, (width - w) / 2, (height - h) / 2, w, h);
        bgCtx.fillStyle = 'rgba(8, 10, 16, .56)';
        bgCtx.fillRect(0, 0, width, height);
      } else if (activeStage.engine === 'gradflow') {
        const targetMaxEdge = Math.max(bgCanvas.width, bgCanvas.height);
        const src = window.focusGradFlow.render(
          width, height, dt, activeStage, coupling, frame.reduced, frame.paused, targetMaxEdge, frame.music, followBeat, frame.reading
        );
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
        window.focusMist?.setCoupling?.(coupling.focusX, coupling.focusY, coupling.focusPulse);
        window.focusMist?.drawBackground?.(bgCtx, frame);
      } else if (activeStage.engine === 'sea') {
        window.focusSea.drawBackground(bgCtx, frame);
      } else if (activeStage.engine === 'gold') {
        const paint = window.focusGold.drawBackground(bgCtx, frame);
        if (dustPaint !== paint) {
          dustPaint = paint;
          const style = document.body.style;
          style.setProperty('--dust-crest', paint.crest);
          style.setProperty('--dust-body', paint.body);
          style.setProperty('--dust-glint', paint.glint);
        }
      } else if (activeStage.engine === 'photon') {
        window.focusPhoton.draw(bgCtx, { ...frame, text: '' });
      } else if (activeStage.engine === 'amll') {
        window.focusAlbum.drawBackground(bgCtx, frame, activeStage.id);
        window.focusCoverFields.drawBackground(bgCtx, frame, activeStage.id);
      }
      if (activeStage !== pictureStage) window.focusAlbum.applyLight(bgCtx, frame, activeStage);
      if (activeStage.engine !== 'sea') {
        applyBackgroundSoftPass();
      }
    } finally {
      bgCtx.restore();
    }
  }

  // Start from the visible frame, including an interrupted dissolve.
  function releaseDissolve(dissolve) {
    if (dissolve?.image) dissolve.image.width = dissolve.image.height = 1;
    return null;
  }

  function captureDissolve(source, previous, duration) {
    if (motionQuery.matches || document.hidden || !lastStamp) return releaseDissolve(previous);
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
    return { image, elapsed: null, duration, paper: displayedPaper };
  }

  function smoothOpacity(value) {
    const p = Math.max(0, Math.min(1, value));
    return p * p * (3 - 2 * p);
  }

  function blendDissolve(ctx, dissolve, dt) {
    if (motionQuery.matches) return releaseDissolve(dissolve);
    dissolve.elapsed = dissolve.elapsed === null ? 0 : dissolve.elapsed + dt;
    if (dissolve.elapsed >= dissolve.duration) return releaseDissolve(dissolve);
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

  function playbackPaused() {
    return previewLine ? previewPausedAge !== null : !media.isPlaying;
  }

  function applyBackgroundMotion(frame, dt, index, position) {
    if (!followBeat || activeStage === pictureStage || !media.isConnected || previewLine ||
        frame.reduced || forcedColors.matches) return;
    const tier = document.body.dataset.perfTier;
    frame.music = window.focusGoldMusic.frame(host, media, lyrics, index, lastStamp,
      tier === 'minimal' || tier === 'efficiency', position);
    // Keep the distance already travelled when changing modes so the waves never rewind.
    if (!frame.paused) {
      const { energy, drive, kick } = frame.music;
      currentTravel += Math.min(.08, dt) * (.45 * (energy || 0) + 2.55 * drive + (1.23 + .95 * drive) * kick);
    }
  }

  function paintFrame(phrase, dt) {
    const staticMode = motionQuery.matches;
    const line = phrase?.line;
    const parts = line?.parts || [];
    const duration = line?.duration || 4;
    const isPaused = playbackPaused();
    const frame = {
      w: width,
      h: height,
      lyricType,
      t: staticMode ? 0 : sceneTime,
      age: staticMode ? duration * 0.5 : (phrase?.age || 0),
      duration,
      text: line?.text || '',
      parts,
      index: phrase?.index || 0,
      isLive: Boolean(line && line !== previewLine),
      hasTranslation: Boolean(bilingualEnabled && !previewLine && line?.translation),
      paused: isPaused,
      wordCues: line?.wordCues,
      followBeat,
      reduced: staticMode,
    };

    const position = timeline.positionAt(media, lastStamp);
    const rest = phrase?.rest;
    applyBackgroundMotion(frame, dt, phrase?.index, position);
    frame.current = staticMode ? 0 : frame.t + currentTravel;
    if (line || (rest?.hasNext && rest.end - position < .32 * media.playbackRate)) trackFade.clear();
    const cover = timeline.showRestCover(rest, position, restStyle);
    const restMotion = rest && !staticMode && !forcedColors.matches ? timeline.restMotion(rest, position) : null;
    frame.flow = followBeat ? restMotion?.flow ?? 1 : 1;
    // Video and still-picture scenes sleep between cues. Keep their cover
    // stationary instead of waking the render loop to animate it.
    const animateArt = cover && restMotion && activeStage.engine !== 'sea' && activeStage !== pictureStage;
    if (animateArt) sleeve.style.transform = 'scale(' + (1 + restMotion.open * .065).toFixed(4) + ')';
    else if (sleeve.style.transform) sleeve.style.removeProperty('transform');
    const showEmpty = cover || (!line && (!media.isConnected || !lyrics.length));
    if (showEmpty) {
      const detail = media.isConnected
        ? (cover ? media.artist : [media.artist, t('noLyrics')].filter(Boolean).join(' · ')) : '';
      if (emptyDetail.textContent !== detail) emptyDetail.textContent = detail;
    }
    if (showEmpty && emptyState.classList.contains('is-interlude') !== cover)
      emptyState.classList.toggle('is-interlude', cover);
    if (!trackFade.active)
      paintRest(restStyle === 'dots' ? rest : null, position, staticMode || forcedColors.matches);
    // A sleeve yields to one preview, then the surrounding verses return at the cue.
    const context = multiEnabled && lyrics.length > 1 && !(rest && restStyle === 'cover');
    const multi = Boolean(line?.native) || (!previewLine && media.isConnected && !showEmpty && (context || Boolean(phrase?.rest)));
    frame.reading = multi ? 2 : (line || showEmpty ? 1 : 0);
    const brush = inkPreview || inkOverride;
    if (readingStage.inkVariant === 'billow' && (brush === 'auto' || brush === 'mist') &&
        !previewLine && media.isConnected && !staticMode && !forcedColors.matches &&
        !rest && !line?.native && !trackFade.active) {
      frame.smoke = { lines: lyrics, position, track: media.trackId, multi };
    }
    const particleInk = brush === 'stardust' || (brush === 'auto' && activeStage.engine === 'gold');
    if (particleInk && !line?.native && media.isConnected && !previewLine && !staticMode && !forcedColors.matches &&
        !trackFade.active && !rest) {
      frame.relay = window.focusGoldMorph.at(lyrics, position, phrase?.index, isPaused);
    }
    if (!line || multi) {
      couplingTelemetry = restMotion
        ? { ...neutralCoupling, ...restMotion, activity: .6 - .46 * restMotion.open }
        : neutralCoupling;
      if (line && !staticMode && !isPaused && duration >= 1.2) {
        // Reuse the single-line light response, at a lower amplitude for reading.
        // Only the actual lyric cues drive it. Gaps and rapid cues stay quiet.
        const enter = Math.max(0, 1 - frame.age / .75);
        const exit = Math.max(0, 1 - (duration - frame.age) / .45);
        couplingTelemetry = { ...neutralCoupling, enterImpulse: .36 * enter,
          exitImpulse: .18 * exit, focusPulse: .22 * Math.sin(Math.PI * enter) };
      }
    }
    bgDtAcc += dt;
    const bgTargetFps = activeStage.engine === 'mist' ? 45 : 60;
    const bgIntervalMs = 1000 / bgTargetFps;
    if (activeStage.engine === 'sea') releaseSoftPass();
    const forceBgPaint = bgNeedsRepaint ||
      frame.paused ||
      frame.reduced ||
      activeStage.engine === 'sea' ||
      Boolean(backgroundDissolve || gradflowReveal);
    const repaint = activeStage === pictureStage
      ? bgNeedsRepaint || !lastBgPaintStamp || Boolean(backgroundDissolve)
      : forceBgPaint || !lastBgPaintStamp || (lastStamp - lastBgPaintStamp + 0.5 >= bgIntervalMs);
    if (repaint) {
      const effBgDt = Math.min(0.08, bgDtAcc || dt);
      bgDtAcc = 0;
      bgNeedsRepaint = false;
      lastBgPaintStamp = lastStamp;
      paintBackground(frame, effBgDt);
    }
    if (activeStage.engine === 'sea') {
      if (backgroundDissolve) {
        if (motionQuery.matches) {
          backgroundDissolve = releaseDissolve(backgroundDissolve);
        } else {
          backgroundDissolve.elapsed = backgroundDissolve.elapsed === null ? 0 : backgroundDissolve.elapsed + dt;
          if (backgroundDissolve.elapsed >= backgroundDissolve.duration) {
            backgroundDissolve = releaseDissolve(backgroundDissolve);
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

    if (refreshSwatches && !backgroundDissolve && !gradflowReveal) {
      refreshSwatches = false;
      sampleBackdrop();
    }

    // Follow the same interpolation as the colours, even if a new sleeve
    // interrupts a fade. No pixel readback or independent swap timer.
    displayedPaper = activeStage.engine === 'gradflow'
      ? window.focusGradFlow.paperWeight() : Number(isPaper(activeStage));
    if (backgroundDissolve) {
      const k = smoothOpacity(backgroundDissolve.elapsed / backgroundDissolve.duration);
      displayedPaper = backgroundDissolve.paper * (1 - k) + displayedPaper * k;
    }
    // GradFlow compresses the highlights until the paper tint comes through.
    const inkThreshold = activeStage.engine === 'gradflow' && !backgroundDissolve ? .62 : .5;
    // When the incoming sleeve reverses a dissolve, keep the original ink
    // for the first part of the new fade before changing its tint.
    const keepTint = backgroundDissolve && isPaper(activeStage) === (lyricPage.dataset.surface === 'light') &&
      backgroundDissolve.elapsed < backgroundDissolve.duration * .3;
    if (readingChange && (staticMode || (!keepTint && (displayedPaper >= inkThreshold) === isPaper(activeStage)))) {
      readingChange = false;
      syncReadingInk();
      paintInks();
    }
    // Keep the outgoing text and translation together while the scene moves on.
    if (trackFade.active) return;
    const mode = lyricMode(readingStage);
    if (!line) lyricDissolve = releaseDissolve(lyricDissolve);
    if (lyricCanvasHasInk) {
      lyricCtx.clearRect(0, 0, width, height);
      if (!line) window.focusStageType.clear();
    }
    if (multi) {
      lyricDissolve = releaseDissolve(lyricDissolve);
      if (!verses.visible) hideBilingualOverlay(true);
      // A delayed player update can cap the projected position in the
      // middle of a long note, even while the player reports "playing".
      verses.setPlaying(!isPaused && media.playbackRate > 0 && position < (media.positionLimit ?? Infinity));
      verses.render(previewLine ? [previewLine] : lyrics, phrase, position, width, height, bilingualEnabled, !previewLine && media.canSeek && !lyrics[0]?.unsynced,
        mode === 'letters' && !staticMode, readingStage, lyricType, staticMode, media.playbackRate, context, semanticMode);
      if (line && !line.native && !rest && !staticMode && !forcedColors.matches) {
        verses.paintInk(frame, readingStage, mode, brush, lyricCanvas.width / width);
      } else verses.detachInk();
    } else if (verses.visible) {
      verses.clear();
    }
    lyricCanvasHasInk = !multi && Boolean(line || lyricDissolve);
    let activePlan = null;
    if (line && !multi) {
      lyricCtx.save();
      try {
        const nextTelemetry = window.focusKineticStage.draw(lyricCtx, frame, readingStage, mode, brush, semanticMode);
        if (nextTelemetry) couplingTelemetry = nextTelemetry;
        if (bilingualEnabled && !previewLine && line.translation) {
          const inkStyle = brush === 'auto' ? readingStage.inkStyle : brush;
          activePlan = window.focusStageType.layout(lyricCtx, frame, readingStage, inkStyle, semanticMode === 'cute');
        }
      } finally {
        lyricCtx.restore();
      }
    }
    window.focusKineticStage.prepareNext(lyricCtx, frame, frame.isLive ? lyrics[frame.index + 1] : null,
      readingStage, brush, multi ? verses : null, semanticMode, bilingualEnabled, particleInk, line);
    if (frame.relay && window.focusGoldMorph.draw(lyricCtx, frame, readingStage, multi ? verses : null,
      semanticMode === 'cute', bilingualEnabled)) relayActive = lyricCanvasHasInk = true;
    if (window.focusKineticStage.drawSmokeExit(lyricCtx, frame)) lyricCanvasHasInk = true;
    if (lyricDissolve) lyricDissolve = blendDissolve(lyricCtx, lyricDissolve, dt);
    if (!multi) updateBilingualOverlay(line ? phrase : null, frame, activePlan);

    if (!dockEl.inert && trackStrip.hidden && !dockPlayback.inert) {
      const progress = `scaleX(${line ? Math.min(1, phrase.age / duration).toFixed(4) : 0})`;
      if (phraseFill.style.transform !== progress) phraseFill.style.transform = progress;
    }

    if (showEmpty !== !emptyState.hidden) emptyState.hidden = !showEmpty;
    const accessible = frame.text
      ? (bilingualEnabled && !previewLine && line?.translation ? `${frame.text}\n${line.translation}` : frame.text)
      : (showEmpty ? `${emptyTitle.textContent}\n${emptyDetail.textContent}`.trim() : '');
    if (lyricLive.textContent !== accessible) {
      lyricLive.textContent = accessible;
      if (forcedColors.matches) lyricLive.scrollTop = 0;
    }
  }

  function advanceClock(stamp) {
    const elapsed = lastStamp ? Math.max(0, (stamp - lastStamp) / 1000) : 0;
    const dt = Math.min(0.08, elapsed);
    lastStamp = stamp;
    // A palette dissolve or a fresh host state can repaint a paused frame.
    // Let the dissolve finish without moving the suspended grains.
    if (!motionQuery.matches && !playbackPaused()) {
      const coupling = followBeat ? couplingTelemetry : neutralCoupling;
      const breath = 0.88 + 0.36 * (coupling.enterImpulse || 0) + 0.22 * (coupling.exitImpulse || 0);
      sceneTime += dt * breath * (coupling.flow ?? 1);
    }
    return elapsed;
  }

  function stopFrames() {
    cancelAnimationFrame(animationFrame);
    animationFrame = 0;
    clearTimeout(phraseTimer);
  }

  function releaseBackground() {
    readingChange = false;
    syncReadingInk();
    backgroundDissolve = releaseDissolve(backgroundDissolve);
    lyricDissolve = releaseDissolve(lyricDissolve);
    gradflowReveal = null;
    gradflowUsedFallback = false;
    bgNeedsRepaint = true;
    lastBgPaintStamp = 0;
    bgDtAcc = 0;
    if (bgBlurCanvas) {
      bgBlurCanvas.width = bgBlurCanvas.height = 1;
    }
    window.focusKineticStage?.clear?.();
    window.focusStageType?.dispose?.();
    window.focusGoldMorph?.clear?.();
    window.focusGradFlow?.deactivate?.();
    window.focusMist?.deactivate?.();
    window.focusSea?.deactivate?.();
    window.focusGold?.deactivate?.();
    window.focusGoldMusic.reset();
    window.focusPhoton?.deactivate?.();
    window.focusCoverFields?.deactivate?.();
    window.focusAlbum?.dispose?.();
  }

  let lastFrameErrorAt = 0;

  // Sample the media clock at presentation time. Adapt FPS cap by hardware performance tier
  // (120 fps on High, 60 fps on Balanced/Efficiency, 30 fps on Minimal) while keeping pacing deterministic.
  function onAnimationFrame(stamp) {
    const interval = 1000 / resolvePerfLimits().fps;
    if (stamp + 0.5 < nextPaintAt) {
      animationFrame = requestAnimationFrame(onAnimationFrame);
      return;
    }
    nextPaintAt += (Math.floor((stamp + 0.5 - nextPaintAt) / interval) + 1) * interval;
    tick(stamp);
  }

  function tick(stamp = performance.now()) {
    stopFrames();
    if (document.hidden || photo.active) return;
    let phrase = null;
    try {
      const dt = advanceClock(stamp);
      phrase = resolvePhrase(stamp);
      relayActive = false;
      paintFrame(phrase, dt);
    } catch (err) {
      // Self-heal transient background/shader/dissolve errors so the lyric animation loop
      // never stalls permanently while music continues playing (e.g. during auto-match stage swaps).
      backgroundDissolve = releaseDissolve(backgroundDissolve);
      lyricDissolve = releaseDissolve(lyricDissolve);
      if (stamp - lastFrameErrorAt > 4000) {
        lastFrameErrorAt = stamp;
        console.error('[Focus] Frame render recovered from error:', err);
      }
    }
    // Pause continuous background/canvas animation when playback is paused and no dissolve is active,
    // eliminating needless 120 FPS WebGL/4K video GPU drain while idle.
    const isActivelyPlaying = !playbackPaused();
    const gradflowTransitioning = activeStage.engine === 'gradflow' && Boolean(window.focusGradFlow?.isTransitioning?.());
    const hasActiveTransition = Boolean(trackFade.active || backgroundDissolve || lyricDissolve || gradflowReveal || gradflowTransitioning ||
      window.focusAlbum.isTransitioning());
    // Sea's video still runs independently. Update only the light and
    // the verse clock at a lower cadence when the ink canvas is asleep.
    const quietVerses = verses.visible && !verses.hasInk && (dockEl.inert || !trackStrip.hidden);
    const rest = phrase?.rest;
    const cueStart = rest?.hasNext ? rest.end - (restStyle === 'cover' ? .76 : 2.35) : Infinity;
    const playhead = timeline.positionAt(media, stamp);
    const animatingCue = rest && ((restStyle === 'dots' && playhead < rest.start + .28) || playhead >= cueStart);
    const needsFrames = relayActive || (activeStage.engine !== 'sea' && activeStage !== pictureStage) || animatingCue || (phrase && !rest && !quietVerses);
    if (!motionQuery.matches && (hasActiveTransition || (isActivelyPlaying && needsFrames))) {
      animationFrame = requestAnimationFrame(onAnimationFrame);
    } else if (followBeat && media.canFollowAudio && activeStage.engine === 'sea' && !previewLine && media.isPlaying &&
               !motionQuery.matches && !forcedColors.matches) {
      phraseTimer = setTimeout(tick, 40);
    } else if (previewLine && phrase) {
      if (previewPausedAge === null) phraseTimer = setTimeout(tick, Math.ceil((previewLine.duration - phrase.age) * 1000));
    } else if (media.isPlaying && media.playbackRate > 0) {
      const position = playhead;
      const nextLine = lyrics[timeline.precedingLine(lyrics, position) + 1];
      const nextWord = quietVerses && lyricMode(readingStage) === 'letters' && !motionQuery.matches
        ? phrase?.line?.partStarts?.find(start => start > phrase.age) : undefined;
      const lineEnd = phrase?.line?.end;
      const boundary = Math.min(cueStart > position ? cueStart : Infinity,
        media.positionLimit > position ? media.positionLimit : Infinity,
        lineEnd > position ? lineEnd : Infinity, nextLine?.start ?? Infinity,
        nextWord == null ? Infinity : phrase.line.start + nextWord);
      if (Number.isFinite(boundary) && boundary <= (media.positionLimit ?? (media.duration || Infinity))) {
        phraseTimer = setTimeout(tick, Math.max(16, Math.ceil((boundary - position) * 1000 / media.playbackRate)));
      }
    }
  }

  function syncGalleryTab() {
    const tab = document.getElementById('gallery-tab-' + (activeStage.group === 'assistant' ? 'assistant' : 'curated'));
    if (tab) tab.checked = true;
    showSelectedGallery();
    revealGalleryTile();
  }

  function revealGalleryTile() {
    if (!galleryOpen()) return;
    if (activeStage === pictureStage && galleryScroll) galleryScroll.scrollTop = 0;
    const tile = document.activeElement?.closest('.stage-tile') || tileButtons.get(activeStage.id);
    tile?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
  }

  function showSelectedGallery() {
    for (const radio of galleryPage.querySelectorAll('input[name="gallery-library"]')) {
      const panel = document.getElementById(radio.getAttribute('aria-controls'));
      if (panel) panel.hidden = !radio.checked;
    }
  }

  galleryPage.addEventListener('change', showSelectedGallery);

  // Only the resized pixels stay in the local WebView profile. No file paths, EXIF or host messages.
  function pictureStore(value) {
    return new Promise((resolve, reject) => {
      const request = indexedDB.open('melos-personal-scene', 1);
      request.onupgradeneeded = () => request.result.createObjectStore('images');
      request.onerror = () => reject(request.error);
      request.onsuccess = () => {
        const db = request.result;
        try {
          const tx = db.transaction('images', value === undefined ? 'readonly' : 'readwrite');
          const store = tx.objectStore('images');
          const op = value === undefined ? store.get('current')
            : value === null ? store.delete('current') : store.put(value, 'current');
          tx.oncomplete = () => resolve(op.result);
          tx.onabort = () => reject(tx.error);
        } catch (err) { reject(err); }
        finally { db.close(); }
      };
    });
  }

  async function preparePicture(file) {
    if ((file.type && !['image/jpeg', 'image/png', 'image/webp'].includes(file.type)) || file.size > 20 * 1024 * 1024)
      throw new Error('Invalid picture');
    // A small compressed file can still have a very large decoded surface.
    const [width, height] = await pictureDimensions(file);
    if (!width || !height || width * height > 64 * 1024 * 1024)
      throw new Error('Picture resolution exceeds the decoded pixel budget');
    const bitmap = await createImageBitmap(file);
    let canvas;
    try {
      const scale = Math.min(1, 2560 / Math.max(bitmap.width, bitmap.height));
      canvas = document.createElement('canvas');
      canvas.width = Math.max(1, Math.round(bitmap.width * scale));
      canvas.height = Math.max(1, Math.round(bitmap.height * scale));
      canvas.getContext('2d', { alpha: false }).drawImage(bitmap, 0, 0, canvas.width, canvas.height);
      const result = await new Promise(done => canvas.toBlob(done, 'image/jpeg', .9));
      if (!result) throw new Error('Cannot encode picture');
      return result;
    } finally {
      if (canvas) canvas.width = canvas.height = 1;
      bitmap.close();
    }
  }

  async function pictureDimensions(file) {
    // Probe headers only. A JPEG may have large EXIF / ICC segments before its
    // frame descriptor. In that case read the rest of the bounded file once.
    let data = new DataView(await file.slice(0, 65536).arrayBuffer());
    if (data.byteLength >= 24 && data.getUint32(0) === 0x89504e47 &&
        data.getUint32(4) === 0x0d0a1a0a && data.getUint32(12) === 0x49484452)
      return [data.getUint32(16), data.getUint32(20)]; // PNG IHDR

    if (data.byteLength >= 25 && data.getUint32(0) === 0x52494646 && data.getUint32(8) === 0x57454250) {
      const format = data.getUint32(12);
      if (format === 0x56503858 && data.byteLength >= 30) { // VP8X, 24-bit canvas dimensions minus one
        const edge = at => 1 + data.getUint16(at, true) + (data.getUint8(at + 2) << 16);
        return [edge(24), edge(27)];
      }
      if (format === 0x5650384c && data.getUint8(20) === 0x2f) { // VP8L
        const bits = data.getUint32(21, true);
        return [(bits & 0x3fff) + 1, ((bits >>> 14) & 0x3fff) + 1];
      }
      if (format === 0x56503820 && data.byteLength >= 30 && data.getUint16(23) === 0x9d01 && data.getUint8(25) === 0x2a)
        return [data.getUint16(26, true) & 0x3fff, data.getUint16(28, true) & 0x3fff]; // VP8
    }

    if (data.byteLength >= 2 && data.getUint16(0) === 0xffd8) {
      let pos = 2;
      while (pos + 9 <= file.size) {
        if (pos + 9 > data.byteLength) data = new DataView(await file.arrayBuffer());
        if (data.getUint8(pos++) !== 0xff) break;
        const marker = data.getUint8(pos++);
        if (marker === 0xff) { pos--; continue; } // Marker fill byte
        if (marker === 0xda || marker === 0xd9) break; // Start of scan or end of image
        if (marker === 1 || (marker >= 0xd0 && marker <= 0xd7)) continue;
        const size = data.getUint16(pos);
        if (size < 2 || pos + size > file.size) break;
        if (size >= 8 && marker >= 0xc0 && marker <= 0xcf && ![0xc4, 0xc8, 0xcc].includes(marker))
          return [data.getUint16(pos + 5), data.getUint16(pos + 3)];
        pos += size;
      }
    }
    throw new Error('No supported picture header');
  }

  // Release the decoded pixels independently of any write already in flight.
  // The next visible frame restores only the active photo, or a gallery thumbnail.
  function releasePicture() {
    pictureGeneration++;
    pictureChecked = false;
    if (picture) {
      URL.revokeObjectURL(picture.src);
      picture.removeAttribute('src');
      picture.remove();
      picture = null;
    }
    pictureStage.poster = null;
    pictureUse.hidden = pictureRemove.hidden = true;
    picturePick.disabled = pictureRemove.disabled = false;
  }

  async function changePicture(file, restore = false) {
    const generation = ++pictureGeneration, revision = stageRevision;
    let url;
    picturePick.disabled = pictureRemove.disabled = true;
    try {
      const blob = restore ? await pictureStore() : file ? await preparePicture(file) : null;
      if (generation !== pictureGeneration) return;
      if (restore && !blob) {
        if (revision === stageRevision && activeStage === pictureStage) setSceneMode('fixed', defaultStage);
        return;
      }
      const next = blob ? new Image(42, 28) : null;
      if (next) next.draggable = false;
      if (next) {
        next.alt = '';
        next.src = url = URL.createObjectURL(blob);
        await next.decode();
      }
      if (generation !== pictureGeneration) return;
      if (!restore) await pictureStore(blob);
      if (generation !== pictureGeneration) return;
      const previous = picture;
      if (!next && activeStage === pictureStage) setSceneMode('fixed', defaultStage);
      previous?.remove();
      if (previous) URL.revokeObjectURL(previous.src);
      picture = next;
      pictureStage.poster = url || null;
      url = null;
      pictureUse.hidden = pictureRemove.hidden = !next;
      if (!next) return;
      pictureUse.prepend(next);
      if (revision === stageRevision && (!restore || activeStage === pictureStage)) {
        if (activeStage === pictureStage) chooseStage(pictureStage.id);
        else setSceneMode('fixed', pictureStage.id);
      }
    } catch {
      if (generation !== pictureGeneration) return;
      if (restore && revision === stageRevision && activeStage === pictureStage) setSceneMode('fixed', defaultStage);
      stageStatus.textContent = t(file ? 'pictureError' : 'pictureStoreError');
      scheduleStatusDismiss();
    } finally {
      if (url) URL.revokeObjectURL(url);
      if (generation === pictureGeneration) picturePick.disabled = pictureRemove.disabled = false;
    }
  }

  picturePick.addEventListener('click', () => pictureFile.click());
  pictureFile.addEventListener('change', () => {
    const file = pictureFile.files[0];
    pictureFile.value = '';
    if (file) changePicture(file);
  });
  pictureUse.addEventListener('click', () => setSceneMode('fixed', pictureStage.id));
  pictureRemove.addEventListener('click', () => changePicture(null));

  function chooseStage(id, fromUrl = false) {
    stageRevision++;
    const next = id === pictureStage.id && picture ? pictureStage : catalog.resolveStage(id);
    if (next === pictureStage) trackFade.clear();
    bgNeedsRepaint = true;
    const prevEngine = activeStage?.engine;
    const sameGradflow = prevEngine === 'gradflow' && next.engine === 'gradflow';
    if (!verses.visible && next.id !== activeStage.id) lyricDissolve = captureDissolve(lyricCanvas, lyricDissolve, 0.32);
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
      backgroundDissolve = releaseDissolve(backgroundDissolve);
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
    const invert = isPaper(next) !== (lyricPage.dataset.surface === 'light');
    // Keep the previous ink on the old half of a dissolve, including rapid reversals.
    readingChange = invert && !motionQuery.matches && !document.hidden && Boolean(lastStamp &&
      (sameGradflow || backgroundDissolve));
    activeStage = next;
    refreshSwatches = galleryOpen();
    document.body.classList.toggle('is-stardust', next.engine === 'gold');
    if (next.engine === 'gold' && !document.body.style.getPropertyValue('--gold-leaf')) {
      document.body.style.setProperty('--gold-leaf', window.focusGold.leafTexture());
    }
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
    semanticMode = semanticChoice || next.semanticMode || 'poetic';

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
    if (sceneMode === 'rotate' && !motionQuery.matches) chooseStage(id);
    else setSceneMode('fixed', id);
  }

  function stepStage(delta) {
    const idx = catalog.STAGES.indexOf(activeStage);
    const nextIdx = (idx < 0 ? (delta < 0 ? catalog.STAGES.length - 1 : 0)
      : (idx + delta + catalog.STAGES.length) % catalog.STAGES.length);
    selectManualStage(catalog.STAGES[nextIdx].id);
  }

  function chooseInk(id) {
    inkOverride = catalog.INK_ENGINES.some(e => e.id === id) ? id : 'auto';
    saveStudio();
    syncChrome();
    jumpLine(0);
    wake();
  }

  function chooseMode(nextMode) {
    lyricModes[modeKey(activeStage)] = nextMode === 'line' ? 'line' : 'letters';
    saveStudio();
    syncChrome();
    jumpLine(0);
    if (!dockEl.inert) wake();
  }

  function chooseBlur(nextBlur) {
    blurMode = ['smart', 'soft', 'crisp'].includes(nextBlur) ? nextBlur : 'smart';
    saveStudio();
    syncChrome();
    bgNeedsRepaint = true;
    if (!animationFrame) tick();
    if (!dockEl.inert) wake();
  }

  function chooseBackgroundMotion(value) {
    const enabled = value === 'beat';
    if (enabled === followBeat) return;
    followBeat = enabled;
    saveStudio();
    if (!enabled) {
      window.focusGoldMusic.reset();
      if (media.canFollowAudio && media.isPlaying) host?.postMessage({ type: 'focusPulseStop' });
    }
    syncChrome();
    bgNeedsRepaint = true;
    tick();
    if (!dockEl.inert) wake();
  }

  function seekLine(target) {
    requestSeek(Math.max(0, target.start));
  }

  function jumpLine(delta) {
    if (!delta) {
      if (previewLine) {
        previewStartedAt = performance.now();
        if (previewPausedAge !== null) previewPausedAge = Math.max(.1, previewPausedAge);
      }
      tick();
    } else if (media.canSeek && !lyrics[0]?.unsynced && !previewLine) {
      const position = timeline.positionAt(media, performance.now());
      const { previous, next } = timeline.adjacentLines(lyrics, position);
      const target = delta < 0 ? previous : next;
      if (target) seekLine(target);
    }
  }

  // The transport buttons change tracks even without lyrics. Left/right arrows
  // still navigate timed lines and a trial never controls the real player.
  function skipTrack(next) {
    if (previewLine || scrub || !(next ? media.canSkipNext : media.canSkipPrevious)) return;
    host?.postMessage({ type: next ? 'skipNext' : 'skipPrevious', trackId: media.trackId });
    wake();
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
    if (sceneMode !== 'rotate' || document.hidden || motionQuery.matches || photo.active) return;
    rotateTimer = setTimeout(() => stepStage(1), 16000);
  }

  function clearSongWait() {
    clearTimeout(songTimer);
    songTimer = 0;
  }

  function selectSongScene(allowFallback = false) {
    if (sceneMode !== 'song' || songChoice || document.hidden || photo.active || !media.isConnected || !media.title.trim()) return;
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
    if (value !== 'fixed' && id === pictureStage.id) id = defaultStage;
    stageRevision++;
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

  function isPaper(stage) {
    return window.focusAlbum.silkFor(stage)?.paper ?? (stage.polarity === 'light');
  }

  function syncReadingInk() {
    if (readingChange) return;
    const paper = isPaper(activeStage);
    const silk = window.focusAlbum.silkFor(activeStage);
    if (readingStage.id !== activeStage.id || readingStage.ink !== (silk?.ink || activeStage.ink)) {
      readingStage = silk ? { ...activeStage, polarity: paper ? 'light' : 'dark', ink: silk.ink } : activeStage;
      lastBilingualLayoutKey = '';
      window.focusStageType.clear();
    }
    document.body.dataset.polarity = readingStage.polarity || 'dark';
    document.body.classList.toggle('is-sea', readingStage.engine === 'sea');
    document.body.dataset.scene = readingStage.id;
    lyricPage.dataset.surface = paper ? 'light' : 'dark';
    const base = readingStage.engine === 'sea' ? '#102e39' : readingStage.ink?.stops?.[0] || '#fffaf4';
    document.body.style.setProperty('--scene-ink', base);
    if (activeStage.id === 'reeded' || activeStage.id === 'icecloud') {
      // The surrounding verses stay luminous even on pale covers with dark ink.
      lyricPage.style.setProperty('--reading-ink', 'color-mix(in srgb, white 82%, var(--stage-accent))');
      return;
    }
    const tinted = usePalette && activeStage !== pictureStage && albumPalette?.light === paper;
    const baseWeight = readingStage.engine === 'sea' ? 90 : 72;
    lyricPage.style.setProperty('--reading-ink',
      tinted ? `color-mix(in srgb, ${base} ${baseWeight}%, ${albumPalette.ink})` : base);
  }

  function syncAlbumChrome() {
    syncReadingInk();
    const personal = activeStage === pictureStage;
    const enabled = usePalette && !personal;
    albumLight.hidden = personal;
    albumLight.setAttribute('aria-pressed', String(enabled));
    // Match each material's pigment rather than the cover's text colour.
    const sleeveColor = enabled && albumPalette?.accent;
    const native = activeStage.accent || '#6edcff';
    const followsSleeve = activeStage.shaderType === 'silk' || activeStage.engine === 'gold' || activeStage.engine === 'sea';
    const ribbon = sleeveColor && (activeStage.id === 'reeded' || activeStage.id === 'icecloud')
      ? window.focusSceneColors(activeStage.id, albumPalette).ribbon : null;
    const accent = ribbon ? 'rgb(' + ribbon[3].map(v => Math.round(v * 255)).join(' ') + ')'
      : !sleeveColor ? native : followsSleeve ? sleeveColor
      : `color-mix(in srgb, ${native} 64%, ${sleeveColor})`;
    document.documentElement.style.setProperty('--stage-accent', accent);
    albumLight.firstElementChild.style.background = albumPalette
      ? swatchGradient([albumPalette.start, albumPalette.mid, albumPalette.end]) : '';
    document.body.classList.toggle('album-lit', Boolean(enabled && albumPalette));
    paintInks();
  }

  function syncAlbum(initial = false) {
    if (photo.active) return;
    refreshSwatches = galleryOpen();
    const palette = usePalette ? albumPalette : null;
    const cover = palette ? sleeve.getAttribute('src') : '';
    const silk = activeStage.engine === 'gradflow' && activeStage.shaderType === 'silk';
    const resumeDissolve = !initial && silk && backgroundDissolve && !motionQuery.matches && !document.hidden;
    const instant = motionQuery.matches || (initial && (silk || activeStage.engine === 'gold')) || resumeDissolve;
    if (window.focusAlbum.setPalette(palette, cover, activeStage, instant)) {
      window.focusKineticStage.invalidateBackground();
      bgNeedsRepaint = true;
      if (silk) {
        // Don't run a dark intermediate scene underneath a fading light scene.
        // The canvas already contains both layers at their last visible mix.
        if (resumeDissolve) backgroundDissolve = captureDissolve(bgCanvas, backgroundDissolve, 1.4);
        readingChange = (!instant || resumeDissolve) && !document.hidden &&
          (resumeDissolve || isPaper(activeStage) !== (lyricPage.dataset.surface === 'light'));
      }
    }
    syncAlbumChrome();
  }

  const trackFade = window.createTrackFade(stageViewport, lyricPage, () => {
    if (lyricCanvasHasInk) lyricCtx.clearRect(0, 0, width, height);
    lyricCanvasHasInk = false;
    if (verses.visible) verses.clear();
    hideBilingualOverlay(true);
    lyricDissolve = releaseDissolve(lyricDissolve);
  });
  for (const panel of allPopovers) {
    panel.addEventListener('beforetoggle', e => {
      if (e.newState === 'open') trackFade.clear();
    });
  }

  function receiveMediaState({ data: state }) {
    if (state?.type === 'focusPulse') {
      window.focusGoldMusic.accept(state, performance.now());
      return;
    }
    if (state?.type === 'setAppearance') {
      if (applyFocusFontFamily(state.fontFamilyCss ?? state.fontFamily, state.latinFont, state.cjkFont)) tick();
      return;
    }
    if (state?.type === 'seekResult') {
      if (!pendingSeek || state.sequence !== pendingSeek.sequence || state.trackId !== media.trackId) return;
      if (state.error || state.verified) finishSeek(state.error);
      return;
    }
    if (state?.type !== 'state') return;
    const languageChanged = typeof state.locale === 'string' && ui.setLanguage(state.locale);
    const isFirstHostState = !hasReceivedHostState;
    hasReceivedHostState = true;
    readyRetryCount = 0;
    stopReadyRetry();
    const { title = '', artist = '', trackId, isConnected = false, isPlaying = false } = state;
    const changedTrack = title !== media.title || artist !== media.artist || trackId !== media.trackId;
    const changedSong = changedTrack || isConnected !== media.isConnected;
    if (changedSong) window.focusGoldMusic.reset();
    const fullscreenChanged = Boolean(state.isFullScreen) !== Boolean(media.isFullScreen);
    const maximizedChanged = Boolean(state.isMaximized) !== Boolean(media.isMaximized);
    const monitorsChanged = Boolean(state.hasMultipleMonitors) !== Boolean(media.hasMultipleMonitors);
    const activeChanged = typeof state.isWindowActive === 'boolean' &&
      state.isWindowActive !== Boolean(media.isWindowActive);
    const lastMedia = media;
    const receivedAt = performance.now();
    media = {
      title, artist, trackId, isConnected, isPlaying: isConnected && isPlaying, receivedAt,
      position: Number.isFinite(state.position) ? state.position : 0,
      positionLimit: Number.isFinite(state.positionLimit) ? state.positionLimit : undefined,
      duration: Number.isFinite(state.duration) ? state.duration : 0,
      playbackRate: Number.isFinite(state.playbackRate) ? state.playbackRate : 1,
      canFollowAudio: state.canFollowAudio === true,
      canSeek: Boolean(isConnected && state.canSeek),
      canSkipPrevious: Boolean(isConnected && state.canSkipPrevious),
      canSkipNext: Boolean(isConnected && state.canSkipNext),
      canPlayPause: Boolean(isConnected && (state.canPlayPause ?? true)),
      isFullScreen: Boolean(state.isFullScreen),
      isMaximized: Boolean(state.isMaximized),
      hasMultipleMonitors: Boolean(state.hasMultipleMonitors),
      isWindowActive: typeof state.isWindowActive === 'boolean' ? state.isWindowActive : Boolean(media.isWindowActive),
      bilingualGlyph: typeof state.bilingualGlyph === 'string' && state.bilingualGlyph.trim() ? state.bilingualGlyph.trim() : media.bilingualGlyph,
      bilingualLabel: typeof state.bilingualLabel === 'string' && state.bilingualLabel.trim() ? state.bilingualLabel.trim() : media.bilingualLabel,
      bilingualTooltip: typeof state.bilingualTooltip === 'string' && state.bilingualTooltip.trim() ? state.bilingualTooltip.trim() : media.bilingualTooltip,
    };
    if (changedSong || !media.canSeek || media.duration <= 0) {
      finishSeek();
      cancelScrub();
    } else if (pendingSeek && confirmsSeek(pendingSeek, media)) {
      finishSeek();
    }
    if (changedSong || typeof state.sleeve === 'string') {
      if (isConnected && /^#[0-9a-f]{6}$/i.test(state.sleeveAccent))
        restDots.style.setProperty('--sleeve-accent', state.sleeveAccent);
      else restDots.style.removeProperty('--sleeve-accent');
      const src = isConnected && state.sleeve?.startsWith('data:image/jpeg;base64,') ? state.sleeve : '';
      for (const image of [sleeve, trackArt]) {
        if (src && image.getAttribute('src') !== src) image.src = src;
        if (!src) image.removeAttribute('src');
        image.hidden = !src;
      }
      const p = state.albumPalette;
      albumPalette = src && typeof p?.light === 'boolean' &&
        [p.start, p.mid, p.end, p.accent, p.ink].every(color => /^#[0-9a-f]{6}$/i.test(color)) ? p : null;
      syncAlbum(isFirstHostState);
    }
    if (!isConnected || changedTrack) lyrics = [];
    if (isConnected && Array.isArray(state.lyrics)) {
      lyrics = prepareFocusLyrics(state.lyrics);
      if (state.unsynced) for (const line of lyrics) line.unsynced = line.native = true;
    }
    if (changedSong || media.isPlaying !== lastMedia.isPlaying) {
      const canFade = (lyricCanvasHasInk || verses.visible) && !photo.active && !previewLine &&
        !document.hidden && !motionQuery.matches && !forcedColors.matches && !isAnyPopoverOpen();
      trackFade.update(lastMedia, media, canFade);
    }
    if (isPopoverOpen(studioPopover) && (changedSong || Array.isArray(state.lyrics))) syncChrome();
    if (!trackFade.active && (changedTrack || (!isConnected && lastMedia.isConnected))) {
      hideBilingualOverlay(true);
    }
    if (changedTrack) {
      lyricDissolve = releaseDissolve(lyricDissolve);
    }
    if (changedSong) {
      clearSongWait();
      songChoice = null;
      if (sceneMode === 'song') syncChrome();
    }
    if (changedSong || Array.isArray(state.lyrics)) selectSongScene();

    if (languageChanged) {
      localizeMenus();
      setDockExpanded(dockPlayback.inert);
      syncChrome();
      syncFullscreenButton();
      syncWindowChrome();
    }
    if (languageChanged || changedSong || media.duration !== lastMedia.duration || Array.isArray(state.lyrics) || media.isPlaying !== lastMedia.isPlaying ||
        media.canSkipPrevious !== lastMedia.canSkipPrevious || media.canSkipNext !== lastMedia.canSkipNext ||
        media.canSeek !== lastMedia.canSeek || media.canPlayPause !== lastMedia.canPlayPause) syncMediaChrome();
    if (typeof state.fontFamilyCss === 'string' || typeof state.latinFont === 'string' || typeof state.cjkFont === 'string') {
      applyFocusFontFamily(state.fontFamilyCss, state.latinFont, state.cjkFont);
    }
    if (typeof state.bilingualEnabled === 'boolean') setBilingualEnabled(state.bilingualEnabled);
    syncBilingualChrome();
    if (typeof state.performanceTier === 'string') applyPerformanceTier(state.performanceTier);
    if (fullscreenChanged) handleFullscreenChange();
    else if (maximizedChanged || monitorsChanged) syncWindowChrome();
    if (activeChanged || isFirstHostState) syncWindowActive();
    if (!scrub && !trackStrip.hidden && !dockEl.inert) syncTrackClock();
    if (!animationFrame || isFirstHostState || changedSong || Array.isArray(state.lyrics) ||
        media.isPlaying !== lastMedia.isPlaying) {
      tick(receivedAt);
    }
    if (host && !document.hidden && Number.isFinite(state.stateSeq)) {
      host.postMessage({ type: 'stateAck', stateSeq: state.stateSeq, trackId: media.trackId });
    }
  }

  function clockText(seconds) {
    const t = Math.max(0, Math.floor(seconds || 0));
    const hours = Math.floor(t / 3600);
    const minutes = Math.floor(t / 60) % 60;
    return (hours ? hours + ':' + String(minutes).padStart(2, '0') : minutes) + ':' + String(t % 60).padStart(2, '0');
  }

  // Update just the transport while awake. A sleeping canvas stays asleep.
  function syncTrackClock() {
    clearTimeout(clockTimer);
    if (document.hidden || photo.active || trackStrip.hidden || dockEl.inert || dockPlayback.inert || scrub) return;
    const pos = pendingSeek?.position ?? timeline.positionAt(media, performance.now());
    trackSeek.value = String(pos);
    paintTrackTime(pos);
    if (!pendingSeek && media.isPlaying && media.playbackRate > 0)
      clockTimer = setTimeout(syncTrackClock, 250);
  }

  function paintTrackTime(pos) {
    const text = clockText(pos);
    if (trackPosition.textContent !== text) trackPosition.textContent = text;
    const label = text + ' / ' + clockText(media.duration);
    if (trackSeek.getAttribute('aria-valuetext') !== label) trackSeek.setAttribute('aria-valuetext', label);
    const ratio = Math.min(1, Math.max(0, pos / (media.duration || 1)));
    trackSeek.style.setProperty('--played', (ratio * 100).toFixed(3) + '%');
  }

  function cancelScrub() {
    if (!scrub) return;
    const id = scrub.pointer;
    scrub = null;
    if (trackSeek.hasPointerCapture(id)) trackSeek.releasePointerCapture(id);
    syncTrackClock();
    scheduleAutoHide();
  }

  function finishSeek(error) {
    if (!pendingSeek) return;
    clearTimeout(pendingSeek.timer);
    pendingSeek = null;
    if (error) {
      stageStatus.textContent = t(error);
      scheduleStatusDismiss();
    }
    syncTrackClock();
  }

  // Hold only the thumb while awaiting a fresh timeline. Never move the lyrics on an unverified seek.
  function requestSeek(position) {
    if (!host || !Number.isFinite(position) || !media.canSeek || previewLine) return;
    finishSeek();
    dismissStatus();
    const sequence = ++seekSequence;
    pendingSeek = { sequence, position, origin: timeline.positionAt(media, performance.now()),
      rate: media.isPlaying ? media.playbackRate : 0, started: performance.now(), timer: setTimeout(() => finishSeek('seekFailed'), 4000) };
    syncTrackClock();
    host.postMessage({ type: 'seek', trackId: media.trackId, sequence, position });
  }

  function confirmsSeek(pending, state) {
    const distance = pending.position - pending.origin;
    const drift = pending.rate * (performance.now() - pending.started) / 1000;
    const delta = state.position - pending.origin;
    if (Math.abs(distance) <= .1 && state.receivedAt > pending.started &&
        Math.abs(state.position - pending.position - drift) <= .1) return true;
    const fromTarget = state.position - pending.position;
    if (fromTarget < -1.25 || fromTarget > Math.max(0, drift) + 1.25) return false;
    const change = delta - drift;
    if (Math.abs(change) <= .1) return false;
    return distance < 0 ? change < distance * .5 && (delta < 0 || Math.abs(change - distance) <= .1)
      : change > .1 && delta > distance * .5;
  }

  function commitScrub(trackId) {
    if (trackId !== media.trackId || !media.canSeek || previewLine || trackStrip.hidden) return;
    const position = Math.min(media.duration, Math.max(0, trackSeek.valueAsNumber));
    requestSeek(position);
  }

  trackSeek.addEventListener('pointerdown', e => {
    if (!e.isPrimary || e.button !== 0 || trackSeek.disabled || scrub) return;
    // WebView2's native range thumb may capture the pointer separately. Own the
    // entire gesture so a release outside the track still commits exactly once.
    e.preventDefault();
    // Chromium treats a focused range as :focus-visible even after a mouse click,
    // which would keep cinema controls awake. Keyboard navigation keeps its own focus.
    stageViewport.focus({ preventScroll: true });
    scrub = { pointer: e.pointerId, trackId: media.trackId };
    trackSeek.setPointerCapture(e.pointerId);
    moveScrub(e);
  });
  function moveScrub(e) {
    if (scrub?.pointer !== e.pointerId) return;
    const rect = trackSeek.getBoundingClientRect();
    if (!rect.width) return;
    const fraction = Math.max(0, Math.min(1, (e.clientX - rect.left) / rect.width));
    trackSeek.value = String(media.duration * fraction);
    paintTrackTime(trackSeek.valueAsNumber);
  }
  trackSeek.addEventListener('pointermove', moveScrub);
  trackSeek.addEventListener('input', () => {
    if (scrub) paintTrackTime(trackSeek.valueAsNumber);
    else syncTrackClock();
  });
  trackSeek.addEventListener('pointerup', e => {
    if (scrub?.pointer !== e.pointerId) return;
    moveScrub(e);
    const { trackId } = scrub;
    scrub = null;
    commitScrub(trackId);
    scheduleAutoHide();
  });
  trackSeek.addEventListener('lostpointercapture', cancelScrub);
  trackSeek.addEventListener('pointercancel', cancelScrub);
  trackSeek.addEventListener('keydown', e => {
    if (e.isComposing || e.altKey || e.ctrlKey || e.metaKey) return;
    if (e.key === ' ') {
      e.preventDefault();
      if (!e.repeat && !scrub) togglePause();
      return;
    }
    if (!['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown', 'Home', 'End', 'PageUp', 'PageDown'].includes(e.key)) return;
    e.preventDefault();
    if (scrub || e.repeat) return;
    const step = e.key.startsWith('Page') ? 30 : 5;
    const direction = ['ArrowLeft', 'ArrowDown', 'PageDown'].includes(e.key) ? -1 : 1;
    trackSeek.value = e.key === 'Home' ? '0' : e.key === 'End' ? trackSeek.max :
      String(trackSeek.valueAsNumber + direction * step);
    paintTrackTime(trackSeek.valueAsNumber);
    commitScrub(media.trackId);
  });

  function syncMediaChrome() {
    syncVerseToggle();
    const trial = Boolean(previewLine);
    const playing = trial ? previewPausedAge === null : media.isPlaying;
    const label = trial ? (playing ? t('pausePreview') : t('resumePreview')) : (playing ? t('pause') : t('play'));
    const canSkip = !trial && (media.canSkipPrevious || media.canSkipNext);
    prevTrackBtn.hidden = nextTrackBtn.hidden = !canSkip;
    prevTrackBtn.disabled = trial || !media.canSkipPrevious;
    nextTrackBtn.disabled = trial || !media.canSkipNext;
    pauseBtn.hidden = !trial && !media.canPlayPause;
    transport.hidden = !canSkip && pauseBtn.hidden;
    pauseBtn.setAttribute('aria-label', label);
    pauseBtn.title = label + ' (Space)';
    pauseBtn.classList.toggle('is-playing', playing);
    pauseBtn.disabled = pauseBtn.hidden;

    if (trial) { finishSeek(); cancelScrub(); }
    focusNow.hidden = trial || !media.isConnected || !media.title || !lyrics.length;
    focusNow.querySelector('strong').textContent = media.title;
    focusNow.lastElementChild.textContent = media.artist;
    photoTrigger.hidden = trial || !media.isConnected || !media.title;
    trackStrip.hidden = trial || !media.isConnected || !(media.duration > 0);
    dockMore.hidden = transport.hidden && trackStrip.hidden;
    if (dockEl.inert || dockMore.hidden) setDockExpanded(dockMore.hidden);
    trackName.textContent = media.title;
    trackArtist.textContent = media.artist;
    trackSeek.setAttribute('aria-label', [media.title, media.artist, t('progress')].filter(Boolean).join(' · '));
    trackSeek.disabled = !media.canSeek || trackStrip.hidden;
    trackSeek.title = media.canSeek ? '' : t('seekUnavailable');
    trackSeek.max = String(media.duration || 1);
    trackDuration.textContent = clockText(media.duration);
    document.body.dataset.playback = playing ? 'playing' : (trial || media.isConnected) ? 'paused' : 'idle';
    syncTrackClock();
    const title = media.isConnected ? (media.title || t('now')) : t('disconnected');
    if (emptyTitle.textContent !== title) emptyTitle.textContent = title;
  }

  let statusTimer = 0;
  function dismissStatus() {
    clearTimeout(statusTimer);
    if (stageStatus.popover && stageStatus.matches(':popover-open')) stageStatus.hidePopover();
    stageStatus.replaceChildren();
  }

  function scheduleStatusDismiss() {
    clearTimeout(statusTimer);
    if (!stageStatus.childNodes.length) return;
    if (stageStatus.showPopover && !stageStatus.matches(':popover-open')) {
      stageStatus.popover = 'manual';
      stageStatus.showPopover();
    }
    statusTimer = setTimeout(() => {
      if (!stageStatus.matches(':hover, :focus-within')) dismissStatus();
    }, 9000);
  }

  function showFullscreenFailure(exiting) {
    if (exiting) {
      stageStatus.textContent = t('exitError');
    } else if (window.top !== window.self) {
      stageStatus.textContent = t('embedError');
      const link = document.createElement('a');
      link.href = location.href;
      link.target = '_blank';
      link.rel = 'noopener';
      link.textContent = t('newTab');
      stageStatus.append(link);
    } else {
      stageStatus.textContent = t('fullscreenError');
    }
    scheduleStatusDismiss();
    wake();
  }

  function syncFullscreenButton() {
    const active = Boolean(host ? media.isFullScreen : document.fullscreenElement);
    document.body.classList.toggle('is-fullscreen', active);
    const label = active ? t('exitFullscreen') : t('fullscreen');
    fullBtn.classList.toggle('is-fullscreen', active);
    fullBtn.setAttribute('aria-label', label);
    fullBtn.setAttribute('aria-pressed', String(active));
    fullBtn.title = label + ' (F)';
  }

  function syncWindowActive() {
    const active = host ? Boolean(media.isWindowActive) : Boolean(document.hasFocus?.());
    document.body.classList.toggle('is-window-active', active);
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
      cancelPendingWindowDrag();
    }
    if (!showChrome && windowChromeActions) windowChromeActions.inert = true;
    if (winMaximizeBtn) {
      const maximized = Boolean(media.isMaximized);
      const label = maximized ? t('restore') : t('maximize');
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

  function setDockExpanded(expanded) {
    dockMore.title = t(expanded ? 'backControls' : 'moreControls');
    dockMore.setAttribute('aria-label', dockMore.title);
    if (expanded === dockPlayback.inert) return;
    dockPlayback.inert = expanded;
    dockTools.inert = !expanded;
    dockEl.classList.toggle('is-compact', !expanded);
    dockMore.setAttribute('aria-expanded', String(expanded));
    syncTrackClock();
  }

  dockMore.addEventListener('click', event => {
    const expand = dockEl.classList.contains('is-compact');
    setDockExpanded(expand);
    if (expand && !event.detail)
      dockTools.querySelector('button:not([hidden]):enabled')?.focus({ preventScroll: true });
    wake();
  });

  function enterCinemaQuiet(holdingPhoto = false) {
    if (scrub || (!holdingPhoto && (dockHovered || dockEl.matches(':hover') || isAnyPopoverOpen() ||
        dockEl.querySelector(':focus-visible') || document.querySelector('#verse-stack :focus-visible')))) return;
    clearTimeout(hiddenTimer);
    quietEnteredAt = performance.now();
    dockEl.inert = true;
    if (!windowChromeActions?.matches(':hover')) showWindowActions(false);
    document.body.classList.add('is-quiet');
    clearTimeout(clockTimer);
    window.focusGradFlow?.setPointer?.(0.5, 0.5, false);
  }

  function scheduleAutoHide(delayMs = 1250) {
    clearTimeout(hiddenTimer);
    if (dockEl.inert || dockHovered || isAnyPopoverOpen()) return;
    hiddenTimer = setTimeout(enterCinemaQuiet, delayMs);
  }

  // Reset after the fade, so the previous options never flash on the next reveal.
  dockEl.addEventListener('transitionend', event => {
    if (event.target === dockEl && event.propertyName === 'opacity' && dockEl.inert) {
      setDockExpanded(dockMore.hidden);
    }
  });

  function cancelReveal() {
    if (!revealTimer) return;
    clearTimeout(revealTimer);
    revealTimer = 0;
  }

  function wake(delayMs = 1500) {
    if (photo.active) return;
    cancelReveal();
    const wasQuiet = dockEl.inert;
    if (wasQuiet) setDockExpanded(dockMore.hidden || isPopoverOpen(labPopover));
    dockEl.inert = false;
    document.body.classList.remove('is-quiet');
    if (wasQuiet) syncTrackClock();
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
    scheduleAutoHide(850);
  });
  dockEl.addEventListener('focusin', () => wake());
  dockEl.addEventListener('focusout', () => scheduleAutoHide());
  document.querySelector('#verse-stack').addEventListener('focusout', () => scheduleAutoHide());
  // The title bar has its own reveal zone. Moving or resizing the window never opens playback.
  function showWindowActions(show) {
    if (!windowChromeActions || !isWindowedChromeVisible()) return;
    const hide = !show && !windowChromeActions.querySelector(':focus-visible');
    if (windowChromeActions.inert !== hide) windowChromeActions.inert = hide;
  }
  windowChromeActions?.addEventListener('focusout', event => {
    if (!windowChromeActions.contains(event.relatedTarget)) showWindowActions(false);
  });
  windowDragEl?.addEventListener('pointerdown', (e) => {
    if (!isWindowedChromeVisible() || e.button !== 0) return;
    if (e.detail >= 2) {
      cancelPendingWindowDrag();
      return;
    }
    e.preventDefault();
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
      enterCinemaQuiet();
    }
  });

  let photoStartedAt = 0;
  const photo = window.createFocusPhoto(document.querySelector('#photo'), () => {
    if (document.hidden) return;
    lastStamp = performance.now();
    const held = lastStamp - photoStartedAt;
    window.focusGradFlow.resumeAfterPhoto(held);
    window.focusAlbum.resumeAfterPhoto(held);
    nextPaintAt = 0;
    bgNeedsRepaint = true;
    stageViewport.focus({ preventScroll: true });
    syncAlbum();
    selectSongScene();
    scheduleAutoRotate();
    verses.clear();
    tick();
  });

  function holdForPhoto() {
    if (photoTrigger.hidden || scrub || photo.active) return;
    clearAudition();
    trackFade.clear();
    closePopovers();
    dismissStatus();
    cancelReveal();
    dockHovered = false;
    stageViewport.focus({ preventScroll: true });
    enterCinemaQuiet(true);
    window.focusKineticStage.clear();
    photoStartedAt = performance.now();
    photo.open({ media, lyrics, position: timeline.positionAt(media, photoStartedAt),
      bilingual: bilingualEnabled, type: lyricType, background: bgCanvas, stage: activeStage,
      surface: lyricPage.dataset.surface, ink: lyricPage.style.getPropertyValue('--reading-ink'),
      cover: sleeve.getAttribute('src') });
    stopFrames();
    clearTimeout(rotateTimer);
    clearSongWait();
    window.focusSea.suspend();
    window.focusMist.suspend();
    window.focusAlbum.deactivate();
  }

  photoTrigger.addEventListener('click', holdForPhoto);
  albumLight.addEventListener('click', () => {
    usePalette = !usePalette;
    try { localStorage.setItem(paletteKey, usePalette ? 'on' : 'off'); } catch {}
    syncAlbum();
    tick();
  });


  // Event wiring
  document.querySelector('#prev-stage').addEventListener('click', () => stepStage(-1));
  document.querySelector('#next-stage').addEventListener('click', () => stepStage(1));
  prevTrackBtn.addEventListener('click', () => skipTrack(false));
  nextTrackBtn.addEventListener('click', () => skipTrack(true));
  pauseBtn.addEventListener('click', togglePause);
  sceneModeButtons.forEach(btn => btn.addEventListener('click', () => {
    if (sceneMode !== btn.dataset.sceneMode) setSceneMode(btn.dataset.sceneMode);
  }));
  switchMonitorBtn?.addEventListener('click', () => {
    host?.postMessage({ type: 'window-switch-monitor' });
    wake();
  });
  fullBtn.addEventListener('click', toggleFullscreen);
  verseButtons.forEach(button => button.addEventListener('click', () => {
    if ((button.dataset.verses === 'multi') !== multiEnabled) toggleVerses();
  }));
  verseToggle.addEventListener('click', event => {
    toggleVerses();
    if (event.detail) stageViewport.focus({ preventScroll: true });
  });
  bilingualToggleBtn?.addEventListener('click', toggleBilingual);
  closeBtn.hidden = !host;
  closeBtn.addEventListener('click', closeFocus);

  function clearAudition() {
    window.focusBrushSwatches.stop();
    previewInk(null);
    previewType(null);
  }
  sidePreview.addEventListener('change', clearAudition);
  // Keep the same popover, tab strip and playback controls when comparing pages.
  const studioTabs = [...studioPopover.querySelectorAll('[role="tab"]')];
  const studioPeek = document.querySelector('#studio-peek');
  const studioPages = studioTabs.map(tab => document.getElementById(tab.getAttribute('aria-controls')));
  function showStudioPage(page) {
    const index = studioTabs.findIndex(tab => tab.dataset.page === page);
    if (index < 0) return;
    clearAudition();
    cancelGradFlowWarm();
    studioPopover.dataset.page = page;
    studioTabs.forEach((tab, i) => {
      tab.tabIndex = index === i ? 0 : -1;
      tab.setAttribute('aria-selected', String(i === index));
      studioPages[i].hidden = i !== index;
    });
    studioPopover.scrollTop = 0;
    if (!isPopoverOpen(studioPopover)) return;
    if (page === 'scene') {
      warmScenePreviews();
      syncGalleryTab();
      sampleBackdrop();
      if (!pictureChecked) {
        pictureChecked = true;
        if (!picture && !picturePick.disabled) changePicture(null, true);
      }
      if (document.getElementById('gallery-tab-assistant').checked) {
        scheduleGradFlowPrewarm(activeStage, 220);
      }
    } else if (page === 'type') {
      const text = resolvePhrase(performance.now())?.line?.text || t('moonlight');
      const sample = text.match(/[\p{Script=Han}\p{Script=Hiragana}\p{Script=Katakana}\p{Script=Hangul}]{1,2}/u)?.[0] || 'Aa';
      for (const button of faceButtons) button.firstElementChild.textContent = sample;
    } else paintInks();
    wake();
  }

  let pictureChecked = false;
  for (const [index, tab] of studioTabs.entries()) {
    tab.addEventListener('click', () => showStudioPage(tab.dataset.page));
    tab.addEventListener('keydown', event => {
      if (event.isComposing || event.altKey || event.ctrlKey || event.metaKey) return;
      const n = studioTabs.length;
      const next = { ArrowLeft: (index + n - 1) % n, ArrowRight: (index + 1) % n, Home: 0, End: n - 1 }[event.key];
      if (next == null) return;
      event.preventDefault();
      studioTabs[next].focus({ preventScroll: true });
      showStudioPage(studioTabs[next].dataset.page);
    });
  }

  document.querySelector('#studio-done').addEventListener('click', () => {
    closePopovers();
    stageViewport.focus({ preventScroll: true });
    wake();
  });

  // Hold to judge the composition at its actual size. Never change the song,
  // stored preferences, scroll offset or tab during a peek.
  function finishPeek() {
    studioPopover.classList.remove('is-peeking');
  }
  studioPeek.addEventListener('pointerdown', event => {
    if (event.button !== 0 || !event.isPrimary) return;
    studioPeek.setPointerCapture(event.pointerId);
    studioPopover.classList.add('is-peeking');
  });
  studioPeek.addEventListener('lostpointercapture', finishPeek);
  studioPeek.addEventListener('keydown', event => {
    if (event.isComposing || event.altKey || event.ctrlKey || event.metaKey) return;
    if (event.key !== ' ' && event.key !== 'Enter') return;
    event.preventDefault();
    studioPopover.classList.add('is-peeking');
  });
  studioPeek.addEventListener('keyup', event => {
    if (event.key === ' ' || event.key === 'Enter') finishPeek();
  });
  studioPeek.addEventListener('blur', finishPeek);
  window.addEventListener('blur', finishPeek);

  for (const button of [...faceButtons, ...sizeButtons]) {
    button.addEventListener('pointerenter', e => { if (e.pointerType === 'mouse') previewType(button); });
    button.addEventListener('focus', () => { if (button.matches(':focus-visible')) previewType(button); });
    button.addEventListener('blur', () => previewType(null));
  }
  for (const group of [faceButtons[0].parentElement, sizeButtons[0].parentElement])
    group.addEventListener('pointerleave', () => previewType(null));

  faceButtons.forEach(btn => btn.addEventListener('click', () => chooseLyricType(btn.dataset.face, typeSize)));
  sizeButtons.forEach(btn => btn.addEventListener('click', () => chooseLyricType(fontChoice, btn.dataset.typeSize)));
  presetButtons.forEach((b) => b.addEventListener('click', () => applyStudioPreset(b.dataset.preset, 'studio')));
  modeButtons.forEach((b) => b.addEventListener('click', () => chooseMode(b.dataset.mode)));
  restButtons.forEach(b => b.addEventListener('click', () => {
    restStyle = b.dataset.restStyle;
    try { localStorage.setItem(restPreference, restStyle); } catch {}
    syncChrome();
    tick();
    wake();
  }));
  blurButtons.forEach((b) => b.addEventListener('click', () => chooseBlur(b.dataset.blur)));
  backgroundMotionButtons.forEach(b => b.addEventListener('click', () => chooseBackgroundMotion(b.dataset.backgroundMotion)));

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
      labDetected.append(labText('lab-egg-pill--hint', t('limit', maxLyricLength)));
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
  labMode.querySelector('button').addEventListener('click', () => applyStudioPreset('vivid', 'lab'));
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
  galleryPage.addEventListener('change', (event) => {
    if (!event.target.matches('input[name="gallery-library"]')) return;
    if (galleryScroll && galleryScrolled) {
      galleryScroll.scrollTop = 0;
      galleryScrolled = false;
    }
    if (event.target.id === 'gallery-tab-assistant') {
      scheduleGradFlowPrewarm('silk', 220);
    }
  });
  function resetStudio() {
    finishPeek();
    clearAudition();
    cancelGradFlowWarm();
  }

  function openStudio() {
    syncChrome();
    showStudioPage(studioPopover.dataset.page);
  }

  studioPopover.addEventListener('toggle', () => {
    if (isPopoverOpen(studioPopover)) openStudio();
    else resetStudio();
    wake();
  });
  labPopover.addEventListener('toggle', () => {
    wake();
    if (nativePopover && labPopover.matches(':popover-open')) {
      labPopover.scrollTop = 0;
      labInput.focus({ preventScroll: true });
    }
  });

  function handleFullscreenChange() {
    scheduleMeasure();
    syncFullscreenButton();
    syncWindowChrome();
    dismissStatus();
    if (!isAnyPopoverOpen()) {
      dockHovered = false;
      stageViewport.focus({ preventScroll: true });
      enterCinemaQuiet();
    } else {
      wake();
    }
  }
  document.addEventListener('fullscreenchange', handleFullscreenChange);

  // Cursor visibility can generate a synthetic move at the same coordinates.
  document.addEventListener('pointermove', (e) => {
    if (e.pointerType === 'touch' || photo.active) return;
    const dist = lastPtrX < -500 ? 99 : Math.hypot(e.clientX - lastPtrX, e.clientY - lastPtrY);
    const sinceQuiet = performance.now() - quietEnteredAt;
    const fullscreen = host ? media.isFullScreen : Boolean(document.fullscreenElement);
    if (dist < 1 || (!fullscreen && (dist < 4 || (sinceQuiet < 260 && dist < 14)))) return;
    lastPtrX = e.clientX;
    lastPtrY = e.clientY;
    // Ignore quick crossings on the way to the taskbar. A tap still responds immediately.
    const nearBottom = e.clientY >= height - 44 && !e.buttons;
    if (fullscreen) {
      if (dockEl.inert) wake(2000);
      else scheduleAutoHide(2000);
    } else if (!nearBottom) cancelReveal();
    else if (!dockEl.inert) scheduleAutoHide(1500);
    else if (!revealTimer) revealTimer = setTimeout(() => wake(), 105);
    showWindowActions(e.clientY < 48);
    if (dockEl.inert) return;
    // In the side-by-side layout the scene itself may have followed the lyric.
    // Keep the lens under the pointer, and let it rest over the controls.
    const editing = isPopoverOpen(studioPopover);
    if (editing && !stageViewport.contains(e.target)) {
      window.focusGradFlow?.setPointer?.(0.5, 0.5, false);
      return;
    }
    const origin = editing ? bgWrap.getBoundingClientRect().left : 0;
    const u = Math.max(0, Math.min(1, (e.clientX - origin) / Math.max(width, 1)));
    const v = Math.max(0, Math.min(1, 1 - e.clientY / Math.max(height, 1)));
    window.focusGradFlow?.setPointer?.(u, v, true);
  }, { passive: true });

  document.addEventListener('pointerleave', () => {
    cancelReveal();
    dockHovered = false;
    lastPtrX = -999;
    lastPtrY = -999;
    window.focusGradFlow?.setPointer?.(0.5, 0.5, false);
    showWindowActions(false);
    scheduleAutoHide(850);
  });

  document.addEventListener('pointerdown', (e) => {
    if (!stageViewport.contains(e.target) && !windowChromeEl?.contains(e.target)) wake();
  }, { passive: true });

  document.addEventListener('visibilitychange', () => {
    if (document.hidden) {
      photo.close();
      releasePicture();
      trackFade.clear();
      cancelReveal();
      cancelScrub();
      clearTimeout(clockTimer);
      advanceClock(performance.now());
      stopFrames();
      stopReadyRetry();
      clearTimeout(rotateTimer);
      clearSongWait();
      cancelGradFlowWarm();
      releaseBackground();
      verses.clear();
      window.focusEmojiStickers?.clear?.();
      if (host) {
        for (const image of [sleeve, trackArt]) {
          image.removeAttribute('src');
          image.hidden = true;
        }
        window.focusAlbum?.releaseSleeve?.();
      }
    } else {
      if (photo.active) return;
      if (!picture && (activeStage === pictureStage || galleryOpen())) changePicture(null, true);
      lastStamp = 0;
      nextPaintAt = 0;
      bgNeedsRepaint = true;
      if (activeStage.engine === 'gradflow') {
        window.focusGradFlow?.setStage?.(activeStage, true);
      } else if (activeStage.engine === 'sea') {
        bgWrap.classList.add('is-sea-live');
      }
      scheduleAutoRotate();
      selectSongScene();
      syncTrackClock();
      tick();
      requestHostState();
    }
  });
  forcedColors.addEventListener('change', () => {
    if (forcedColors.matches) {
      clearAudition();
      trackFade.clear();
    } else paintInks();
    tick();
  });
  motionQuery.addEventListener('change', () => {
    bgNeedsRepaint = true;
    if (motionQuery.matches) {
      clearAudition();
      gradflowReveal = null;
      trackFade.clear();
    }
    syncAlbum();
    syncChrome();
    scheduleAutoRotate();
    tick();
  });
  document.addEventListener('focusbackgroundready', (event) => {
    if (event.detail === activeStage.id && !document.hidden) {
      window.focusKineticStage.invalidateBackground();
      bgNeedsRepaint = true;
      if (!animationFrame) tick();
    }
  });
  window.addEventListener('pagehide', () => {
    stopReadyRetry();
    photo.close();
    releasePicture();
    releaseBackground();
  });

  window.addEventListener('hashchange', () => {
    selectManualStage(catalog.resolveStage(location.hash.slice(1) || defaultStage).id);
  });

  function togglePanelFromKeyboard(panel, trigger = dockEl.querySelector(`[popovertarget="${panel.id}"]`)) {
    wake();
    if (panel === labPopover) setDockExpanded(true);
    trigger.focus({ preventScroll: true });
    trigger.click();
    if (panel === studioPopover) {
      const target = isPopoverOpen(studioPopover) ? studioTabs.find(tab => tab.tabIndex === 0) : stageViewport;
      target.focus({ preventScroll: true });
    }
  }

  document.addEventListener('keydown', (e) => {
    if (photo.active) return photo.handleKey(e);
    if (e.defaultPrevented || e.isComposing || e.altKey || e.ctrlKey || e.metaKey || e.key === 'Shift') return;
    const wasQuiet = dockEl.inert;
    const key = e.key;
    if (key === 'Tab') {
      const panel = allPopovers.find(isPopoverOpen);
      if (panel) {
        const stops = Array.from(panel.querySelectorAll('button, input, textarea, select, a[href], [tabindex]'))
          .filter(el => el.tabIndex >= 0 && !el.matches(':disabled') && !el.closest('[inert]') && el.getClientRects().length);
        const index = stops.indexOf(document.activeElement);
        if (index < 0 || (e.shiftKey ? index === 0 : index === stops.length - 1)) {
          e.preventDefault();
          stops[e.shiftKey ? stops.length - 1 : 0]?.focus({ preventScroll: true });
        }
        return;
      }
      wake();
      if (!isAnyPopoverOpen()) showWindowActions(true);
      if (wasQuiet && !stageStatus.contains(e.target)) {
        e.preventDefault();
        const first = dockEl.querySelector('.dock__face:not([inert]) :is(button, input):enabled:not([hidden])');
        const last = dockMore.hidden ? (photoTrigger.hidden ? stageTrigger : photoTrigger) : dockMore;
        (e.shiftKey ? last : first ?? stageTrigger).focus({ preventScroll: true });
      }
      return;
    }
    if (key === 'Escape') {
      if (isAnyPopoverOpen()) {
        e.preventDefault();
        closePopovers();
        // Space belongs to playback once Escape has returned to the lyrics.
        stageViewport.focus({ preventScroll: true });
        wake();
      }
      else if (previewLine) { e.preventDefault(); if (!e.repeat) { endPreview(); tick(); wake(); } }
      else if (!dockEl.inert && !dockTools.inert && !dockMore.hidden) {
        e.preventDefault();
        if (!e.repeat) {
          setDockExpanded(false);
          dockMore.focus({ preventScroll: true });
        }
      } else if (host) { e.preventDefault(); if (!e.repeat) closeFocus(); }
      return;
    }
    if (e.target.isContentEditable || e.target.matches?.('input, textarea, select')) return;
    if (key === ' ' && e.target.closest?.('button, a[href]')) return;
    if (isAnyPopoverOpen() && !['a', 'g', 'l'].includes(key.toLowerCase())) return;
    // Very long lines in contrast themes may need several pages. Leave popovers in charge of their own scrolling.
    if ((key === 'PageDown' || key === 'PageUp') && forcedColors.matches && !isAnyPopoverOpen() &&
        lyricLive.scrollHeight > lyricLive.clientHeight) {
      e.preventDefault();
      const step = Math.max(1, lyricLive.clientHeight - parseFloat(getComputedStyle(lyricLive).lineHeight));
      lyricLive.scrollBy(0, key === 'PageDown' ? step : -step);
      return;
    }
    const low = key.toLowerCase();
    if (e.repeat) {
      if (['[', ']', 'ArrowUp', 'ArrowDown', ' '].includes(key)) e.preventDefault();
      return;
    }
    if (key === 'ArrowRight') { e.preventDefault(); if (!e.repeat) jumpLine(1); }
    else if (key === 'ArrowLeft') { e.preventDefault(); if (!e.repeat) jumpLine(-1); }
    else if (key === '[' || key === 'ArrowUp') { e.preventDefault(); stepStage(-1); }
    else if (key === ']' || key === 'ArrowDown') { e.preventDefault(); stepStage(1); }
    else if (key === ' ') { e.preventDefault(); if (!e.repeat) togglePause(); }
    else if (low === 'v') { e.preventDefault(); if (!e.repeat) toggleVerses(); }
    else if (low === 'p') { e.preventDefault(); if (!e.repeat) holdForPhoto(); }
    else if (low === 'f') { e.preventDefault(); if (!e.repeat) toggleFullscreen(); }
    else if (low === 't') { e.preventDefault(); if (!e.repeat) toggleBilingual(); }
    else if (low === 'b') {
      const order = ['smart', 'soft', 'crisp'];
      chooseBlur(order[(order.indexOf(blurMode) + 1) % order.length]);
    } else if (low === 'e') {
      const order = ['vivid', 'poetic', 'minimal'];
      const cur = resolveActivePresetKey();
      applyStudioPreset(order[(order.indexOf(cur) + 1) % order.length]);
    } else if (low === 'm') { chooseMode(lyricMode(activeStage) === 'letters' ? 'line' : 'letters'); }
    else if (low === 'g') {
      if (!e.repeat) togglePanelFromKeyboard(studioPopover, stageTrigger);
    } else if (low === 'a') {
      if (!e.repeat) togglePanelFromKeyboard(studioPopover);
    } else if (low === 'l') {
      if (!e.repeat) togglePanelFromKeyboard(labPopover);
    }
  });

  window.addEventListener('focus-flag-font-ready', () => {
    verses.invalidateFontMetrics();
    window.focusStageType.clear();
    lastBilingualLayoutKey = '';
    if (document.hidden) return;
    if (photo.active) photo.fit();
    else tick();
  });
  let resizeTimer = 0;
  function scheduleMeasure() {
    clearTimeout(resizeTimer);
    resizeTimer = setTimeout(() => { measure(); tick(); revealGalleryTile(); photo.fit(); }, 80);
  }
  function watchDensity() {
    const density = matchMedia(`(resolution: ${window.devicePixelRatio || 1}dppx)`);
    density.addEventListener('change', () => {
      scheduleMeasure();
      watchDensity();
    }, { once: true });
  }
  window.addEventListener('focus', syncWindowActive);
  window.addEventListener('blur', syncWindowActive);
  window.addEventListener('resize', scheduleMeasure);
  watchDensity();

  buildMenus();
  syncMediaChrome();
  syncBilingualChrome();
  syncFullscreenButton();
  syncWindowActive();
  syncWindowChrome();
  host?.addEventListener('message', receiveMediaState);
  const initialStage = location.hash.slice(1) || (sceneMode === 'fixed' && savedScene.stage === pictureStage.id
    ? pictureStage.id : catalog.STAGES.some(stage => stage.id === savedScene.stage) ? savedScene.stage : defaultStage);
  if (initialStage === pictureStage.id) {
    // Do not initialize the default video while waiting for IndexedDB.
    activeStage = readingStage = pictureStage;
    sceneMode = 'fixed';
    measure();
    syncReadingInk();
    syncChrome();
    if (!document.hidden) changePicture(null, true);
  } else chooseStage(initialStage, true);
  scheduleIdleWork(warmScenePreviews, 180);
  postHostReady();
  window.dispatchEvent(new Event('focusviewerready'));
})();
