# Melos Changelog

[简体中文](CHANGELOG.md) · English

## V1.4.2

A major reliability and live-verified player compatibility release across QQ Music, NetEase Cloud Music 3.1.44, KuGou Music 20.1, and KuWo Music 9.6, paired with the return of album-sampled Pure Solid cards and custom RGB tuning.

- **Album-sampled Pure Solid card theme + custom RGB tuning**: Pure Solid mode on both Expanded Panel and Desktop Music Card now defaults to **Follow album artwork** with OKLCH-calibrated flat surfaces (zero shaders/glare), plus a live hex readout, 8 curated swatches, and an inline RGB tuner.
- **KuGou Music 20.1+ live-verified overhaul**: Fixed the #1 *"no progress / frozen lyrics on next track"* bug when KuGou overwrites footer timestamps with `'限时免费听'` (duration LRU cache + smooth slider-percentage fallback + `IsBusy` semaphore isolation); enabled zero-flash minimized & tray-hidden seeking, skipped invisible lyric subtrees (3–10× faster reads), guarded modal `'安全验证'` popups, fixed marquee `shift=9` rotation, and extracted `《Album》` from `AlbumArtist`.
- **KuWo Music 9.6 first-class upgrade**: Fixed 175% DPI detection (`1.50x` quantized scale auto-detection), added read-only `Local\kwplayobject.section` shared memory for millisecond timeline, seeking, online syllable lyrics (with 29s preview guard), and HD artwork; restored minimized & modal-disabled silent transport, region-based heart detection, and `KwService` audio binding.
- **NetEase Cloud Music 3.1.44 live-verified fixes**: Fixed mixed-DPI secondary-monitor CEF seek offset (4s timeout/focus-steal → 50ms, zero focus-steal), added `Role=57` support for silent background & minimized play/pause, and cut Similar Songs switch latency from ~8s down to 0.74s via live caption rescue and rate-limited SMTC refresh.
- **QQ Music smooth seek, zero residue & 77-bug regression ledger**: Eliminated QQ Music seek stutter and `TXGuiFoundation` white-bar residue on tray wakeups, added legacy-client banner, resolved red-team P0/P1 findings, and codified all 77 historical bugs in `docs/BUG_HISTORY.md` with 1,485 automated tests.

## V1.4.1

A craft and reliability release focused on zero-flicker 240 Hz free-drag resizing, instant QQ/NetEase seeking, hide-artwork mode, taskbar deadlock & drift fixes, Focus Mode handshake hardening, and crisp zero-blur settings switches.

- **Zero-flicker 240 Hz free-drag resize (Expanded Panel & Desktop Card)**: Added persisted 8-way free scaling with 100% magnetic detent, double-click spring reset, HiDPI precision cursors, and bevel-locked album-harmonized optical rim lighting; eliminated 240 Hz flicker, corner teleporting, taskbar drop-overlap, and per-frame brush leaks via a fixed panel envelope and double-buffered card stage.
- **Hide Album Artwork & distinct 3D vs Flat lyrics**: Added the **Hide album artwork** toggle in Panel Settings for a clean lyrics-first card and widened the sheet height limit so *More settings* never clips; sharpened the contrast between the curved 3D lyric drum and crisp flat lyrics.
- **Reliable instant QQ Music & NetEase seeking**: Restored on-demand fresh SMTC session readback with live native footer-clock recovery and safe tray-wakeup layout timing in QQ Music (eliminating false *"Player hasn't confirmed seek"* errors), added slider prewarm caching, and fixed the `HideAudioFeedback` ToolTip parent exception and audio refresh cross-thread guard.
- **Taskbar deadlock, auto-hide drift & fixed-width lyric fixes**: Eliminated Win11 Explorer cross-process deadlocks and auto-hide upward capsule drift; unified fixed-width taskbar lyric geometry and marquee replay.
- **Focus Mode handshake, Win10 frameless card, Settings sharpness & iGPU budgets**: Added deterministic JS state ACK replay for Focus Mode first-open blank stages, removed the Windows 10 grey border on the Desktop Music Card, trimmed frame-1/iGPU memory & CPU budgets, and removed text shift/blur during Settings tab switches.

## V1.4

A deep polish focused on long-session zero-leak stability, 30 Hz Minimal mode, flat matte capsule materials, NetEase 3.1.44 fixes, and rock-solid taskbar docking.

- **Long-session stability, memory & 240 Hz overhaul**: Fixed SMTC/UIA thread & handle growth and 240 Hz taskbar repaint drain; added 60-second post-panel deep memory reclaim, lazy provider artwork caches, bounded cover decoding, zero-shadow 0 Hz idle Desktop Music Card rendering, OKLCH LUT sampling, and O(log N) lyric lookups.
- **New `Minimal (30 Hz power saver)` performance tier**: Expanded **Settings → Application → Performance mode** to 5 explicit tiers with clear FPS ceilings for thin-and-light and lower-spec PCs.
- **Flat Matte Frosted Capsule & top-card material selector**: Removed the glossy top sheen for a flat architectural matte finish and promoted **Clear / Matte / Album / Solid** controls with live opacity sliders (`15–90%` matte, `25–100%` album) directly into the top Display Modes card.
- **NetEase Cloud Music 3.1.44 full fix**: Restored multi-artist SMTC merge, timelines, and lyrics; fixed `localTrack` null crashes; rebuilt silent background seeking without popping up NetEase's main window; fixed Dynamic Island click routing.
- **Taskbar Auto docking & Focus Mode polish**: Fixed crowded centered Win11 taskbars flipping `Auto` to `End` beside Start and hardened secondary-monitor XAML detection; polished Focus Mode stages and HTTP timeout resilience.

## V1.3

A comprehensive visual, Focus Mode, Windows 10 compatibility, and multi-player favorites upgrade.

- **3D optical lyric drum & anti-banding optics**: Upgraded the expanded player to a 3D curved lyric drum; added blue-noise dithering and smoother multi-stop gradients to eliminate dark color-field banding; feathered the taskbar capsule halo; replaced the idle logo with a refined vinyl disc state.
- **Standalone Desktop Music Card & Obsidian-Titanium Update Card**: Added a floating, draggable, position-lockable Desktop Music Card and redesigned the in-app update prompt into a smoked-obsidian & liquid-silver ceremony card.
- **Focus Mode overhaul**: Removed the white top bar in windowed mode for seamless frameless fusion with hover-reveal controls; added a multi-monitor display picker (stay on primary or glide to secondary); rebuilt the live shader gallery for near-instant switching.
- **Full Windows 10 compatibility & resilience**: Hardened Windows 10 1809+ taskbar docking, DPI handling, automatic Explorer-restart reattachment, and clear guidance when WebView2 Runtime is missing.
- **Bodian Music, foobar2000 & 6-platform favorites**: Added native tray-safe Bodian Music support and plugin-free + `foo_beefweb` foobar2000 support; added NetEase QR sign-in and 6-platform favorites polish; removed ~6 MB of unused legacy assets and added an optional Sponsor page in Settings.

## V1.2

Fixes NetEase foreground popups on skip, duplicate multi-launches, QQ Music QR sign-in, and restores full in-app auto-upgrades.

- **Silent NetEase Cloud Music controls**: Background transport prefers native Windows SMTC and only dispatches `orpheus://` protocol commands when NetEase is already foreground; updated setup guides to **NetEase 3.x → Settings → System → Enable SMTC**.
- **Single-instance activation & in-app updater**: Added pre-WPF single-instance activation (re-launch brings Settings forward, `--startup` exits quietly), restored **Settings → About & updates** downloads with alternate mirror retries, SHA-256 verification, and restart-to-install, and updated Setup to cleanly close legacy copies during upgrades.
- **QQ Music QR login & heart flow**: Replaced the revoked QQ Connect AppID with full `y.qq.com` OAuth ticket exchange and strict `qm_keyst` verification; replaced legacy "paste cookie" heart tooltips and wired unconfigured/expired heart clicks straight to **Extra features**.
- **Apple Music lyrics & Kugou polish**: Strips Windows Apple Music `Artist — Album` em-dash suffixes (`- Single` / `- EP`), safely dismisses Kugou's repeat-mode popup, and skips queued Settings navigation after window close.

## V1.1

A major experience, compatibility, and memory-stability update addressing Day-1 user feedback.

- **Out-of-the-box parity & refreshed preferences**: New installs default to always-inline capsule controls, click-to-open expanded player, full-capsule scroll water-ripple app volume, default-on heart favorites, and the refreshed frosted-glass Panel Preferences sheet; completely retired the taskbar `MEM XX%` performance monitor and renamed Quick Launch to Open Music App.
- **Smart Auto placement & 4-edge taskbars**: Added `Auto` dock placement (Start on centered Win11; End beside the tray on left-aligned Win11/Win10 and vertical sidebars, reacting live to Windows alignment changes), 48px @ 150% DPI (32 DIP) cover-only vertical sidebars, vertical album color-field glass, and edge-aligned popup transitions.
- **Universal player support & built-in connection guide**: Unified 6-state connection panel opened from the idle note, tray, or Settings with active audio-session detection, single-source allow-list unblock, and instant reconnect; added native AIMP 5.40 Remote SDK and LX Music OpenAPI providers, first-class YouTube Music and one-click browser follow, and safe title-only NetEase caption fallback.
- **Memory, handle, COM & WebView2 hardening**: Fixed NetEase `OpenProcess` handle leaks, deterministic MSAA `IAccessible` COM cleanup for Kugou and NetEase, paused/screen-off polling storms on QQ Music and Kugou, standalone playback Idle-pruning bug, and redundant SMTC thumbnail re-hashing; hardened Focus WebView2 with background-networking flags, minimize/display-off suspend, and close-time deep trim; added GitHub Pages fallback for in-app update checks.

## V1.0

The first public release of Melos.

- Adaptive taskbar capsule with playback controls, word-by-word lyrics, water-ripple volume feedback, and audio device switching.
- Expanded player with artwork colors, rotating vinyl, color field, caustics, and aurora materials.
- Focus mode puts timed lyrics and playback controls on a separate display with 28 live shader stages (including reeded glass).
- Windows x64 installer, portable package, and corresponding source code. [Release notes](RELEASE_NOTES.md)
- Volume and device menus can reopen during dismissal.
- Pause, resume or exit a Focus lyric preview independently of your music.
- Website previews follow real audio playback and support native navigation and reduced motion.
- Melos now uses a charcoal and silver mark across the website and the Windows app.
- The tray icon follows the taskbar theme and preserves the spindle hole and angled gap at small sizes.

The AF Media Bar project maintains its own release history. [Upstream releases](https://github.com/Fervent-Tempo/AF-Media-Bar/releases)
