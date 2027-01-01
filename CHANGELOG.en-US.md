# Melos Changelog

[简体中文](CHANGELOG.md) · English

## V2.0.32

- On Windows 11, the capsule stays in its usual spot on the taskbar when you open Start, Search or Quick Settings. It no longer jumps above the taskbar.
- Reduced flicker when opening Start and improved responsiveness after opening and closing menus in quick succession.
- Lyrics and playback progress keep updating while a menu is open. You can click pause, play, previous or next. Windows may close the menu on the same click.
- The pointer changes to a hand over available playback controls and returns to its previous shape when you move away.

## V2.0.31

- Spotify sign-in now continues when you switch pages or close Settings. Reopen Settings to check progress and see the result.
- Melos now allows more time to finish connecting after you return from the browser. If the connection fails, Settings shows what happened and what to try next.
- You can still skip tracks and pause playback on your current device while signing in to Spotify again. If you cancel or sign-in fails, your existing connection stays active.
- Fixed an issue where clicking Cancel could disconnect a device you had just linked. If the sign-in file is in use, you can click Disconnect again once the file is available.
- Improved reliability when reopening Melos immediately after quitting. If the previous instance keeps the app locked, Melos now records diagnostics without personal file paths.

## V2.0.30

- Improved capsule visibility on Windows 10 after clicking an empty area of the taskbar or opening an app from the notification area.
- Improved recovery after closing Start, Search, Wi-Fi or volume controls. The capsule could stay hidden or stop opening the expanded card.
- When Start, Search or Quick Settings covers the capsule, a temporary view appears beside the taskbar if space allows. Clicks pass through it. Close the menu to use the controls in their usual place.
- Fixed an idle record jumping toward Start and back when opening or closing windows.
- Album tint no longer keeps a fixed accent in place of the cover color. Choose Show corner background to restore your material without moving the capsule.
- Brief audio gaps between videos now keep the previous frame visible for a moment to reduce flicker.
- Reduced unexpected switches to the small record during NetEase Cloud Music playback. Lyrics can keep scrolling when the playback position is available even if the track duration is missing.
- Improved the pause button in the fullscreen capsule for games where scrolling to change the volume worked but clicking Pause did nothing.
- Follow Windows style or customize corners, text color, alignment and spectrum spacing. Corner placement, full height, background and width have separate controls.
- Move the cover to the right of the text, reorder components, adjust artwork size, shape and rotation, or italicize just the lyrics.
- Choose one click action for the capsule or assign actions by area. An optional cover shortcut restores the running Spotify or NetEase Cloud Music desktop window.
- Drag the four-arrow handle to move a pinned expanded player. Unpin it to return to the capsule.
- Choose Start with a player in App settings. If you quit Melos, it waits for the player to restart. This option is off by default.
- Add multiple local lyrics folders. On a horizontal capsule, lyrics scroll up when the second line shows the next line.
- Salt Player users can opt in to local SPW Lyrics text and timing offsets. Other enabled sources take over if no lyrics match.
- Improved local playback controls after linking Spotify Connect, resuming after long pauses, and brief flashes of missing art or text when skipping.
- The taskbar spectrum follows the current player only. It stays still while paused or when Windows cannot isolate the player's audio.
- Fixed the unclickable app theme button, an invisible About logo in light mode, a white outline after clicking navigation, and clipped light around the capsule.
- Opening Other display modes from search preserves your selection. Retrying an update checks the latest version first.
- Thanks to 22Goose, BAKUMAN-0704, Kyloren-Sweet, s17765152890-gif and GaBoron for contributions, integration support and testing.

## V2.0.29

- Settings has a new blue-gray glass background. Open Application theme in the top right to switch between light and dark, follow the system, or turn off Glass effects for a solid background.
- Updated the sidebar, search box and menus. Hover, pressed and keyboard focus states make it easier to see which option you are changing.
- The expanded card and floating capsule settings now share your theme and glass preferences.
- With Avoid taskbar icons enabled, the horizontal capsule shrinks as new apps take up space. It keeps a clickable record visible when possible and expands again when space opens up.
- Fixed a sizing issue that could cut off the song title after the record expanded. Your width and font size preferences also survive track changes.
- When a game or video fills one monitor, the capsule on the other still adjusts to changes in taskbar icons.

## V2.0.28

- Improved capsule recovery when you close Start or Windows Search during playback. The capsule could stay hidden or stop responding to clicks.
- Choose Games only or All fullscreen apps for the fullscreen capsule. Select Even when paused to keep it visible, or use the 4-second track alert in games.
- With Mouse controls enabled, scroll over the fullscreen capsule to adjust music volume in 2% steps without changing game volume.
- As lyrics change length, the capsule adjusts to the available space and leaves room for the Start button and search box as they move.
- Improved recovery on the main display when an app is full screen on a second display.
- If the capsule still disappears, generate a diagnostic summary in Settings → Application → Files and diagnostics to help identify where recovery stopped.

## V2.0.27

- Fixed several cases where Melos reported a failed QQ Music sign-in after you approved the QR code in the QQ mobile app.
- Improved how the taskbar capsule reappears when you open or close the Start menu, especially with a maximized or full-screen app.
- When the capsule sits flush with the bottom-left corner, long lyrics can use more of the space on the left without covering the Start button.
- Fixed an issue where clicking playback controls during full-screen video spanning two displays could bring the secondary taskbar capsule over the video.

## V2.0.26

- Right-click the capsule or the tray icon to turn on Game Mode. In a detected fullscreen game, choose one line of lyrics, brief track announcements, or the full capsule.
- The game capsule remembers its own position and moves out of the way when clicks are disabled. You can also keep the fullscreen capsule visible while paused and retain word highlighting and lighting effects.
- Focus mode adds Blue smoke and gives Fluted glass an icy blue palette. Blue smoke shows whole lines by default and remembers your choice separately. You can also turn off background pulses.
- Hover over the capsule or tray icon for a preview filled with cover art. Short titles appear larger and long titles wrap.
- Prefer embedded lyrics from matching audio files in your local lyrics folder. Melos can also read the current track's embedded lyrics directly from MyPlayerGO.
- Choose the current line color for the expanded and desktop cards. Appearance now explains why motion is reduced and links to the relevant setting.
- Improved capsule visibility when opening Start over a browser, kept short lines from pulling the auto-sized capsule to the right, and reduced the risk of an invisible capsule blocking clicks in exclusive fullscreen.
- When changing lyrics, Melos now distinguishes connection failures, disabled sources, and searches with no matches.

## V2.0.25

- Reduced brief flickers of the capsule when clicking Start or a taskbar icon, especially on high refresh rate displays.
- If the taskbar still obscures the capsule after a menu opens, Melos checks the available space again and tries to bring the capsule back.
- When Soda Music starts while Melos is running, Melos waits a few seconds before reading playback and favorite status to reduce startup stalls.

## V2.0.24

- Improved track changes in Soda Music at the end of a song. Melos checks which track is still playing before sending a queued skip.
- Improved taskbar capsule visibility after opening Start, clicking the taskbar or leaving full screen.
- Improved lyric timing in KuGou Music after switching tracks or resuming from a long pause.
- Increased contrast for lyrics and interlude cues on dark cards and solid backgrounds.
- When two Cantonese readings are available for a line, Melos prefers the one without tone numbers. A sole reading stays intact.
- Improved cover loading. Melos can try the original NetEase image when a thumbnail fails and look up a matching release on QQ Music if artwork is still missing.

## V2.0.23

- Use local lyrics across players. Choose a folder under Settings → Lyrics → Lyrics sources. Melos checks it and its subfolders for a matching LRC file before trying your other sources.
- Improved line breaks for bilingual lyrics, word highlighting and lyric timing after track changes. Switching backgrounds and removing custom images in Focus mode is smoother.
- Improved Spotify podcast controls and playback after long pauses. QQ Music favorites are less likely to show the previous track’s status.
- Improved track recognition and playback controls for KuGou, Soda Music and Apple Music. Melos is less likely to pick the wrong window or lose track of an active browser tab.
- Improved capsule placement when switching to full screen or between displays with different scaling. Fixed several cases of overlapping buttons and stuck pressed states.
- Fixed a blank font selection after language changes and a black preview while editing colors. Undo now groups consecutive scroll wheel adjustments.
- Improved wake recovery, download retries and installation checks, and reduced unnecessary work in the background.
- After downloading an update, choose “Change location” to switch drives. Follow Setup to uninstall the previous copy and continue installing. Preferences are kept and future updates use the new folder.
- Five more supporters have joined the credits. Thank you to everyone who supports Melos, including those who prefer to stay anonymous.

## V2.0.22

- Open the desktop capsule directly from Settings. Drag it into place, right-click to snap it to a corner or lock it, and double-click to return it to the taskbar.
- Turn on Lyric waveform to see the music pulse behind the text without reducing the space available for lyrics.
- Enable idle browser following to switch to an audible browser session while music is paused. Music takes priority when it resumes, and manual choices are respected.
- MyPlayerGO can now show lyrics for music while skipping lyric searches for video.
- Improved KuGou lyric recovery after track changes when the artist or playback clock is missing.
- Improved Spotify controls after idle periods, kept lyrics and artwork together during track changes, and reduced cases where browser icons persist instead of album art.
- The idle card can launch the selected player. Settings and the tray menu have a cleaner layout, with clearer spectrum limits.
- Reduced capsule flicker when seeking to the beginning and improved placement during full-screen transitions and across displays with different scaling.
- The update window has a new frosted dark appearance. Improved download recovery, installer checks and focus handling on startup.

## V2.0.21

- All 28 Focus backgrounds have refined colors and lyric spacing. The scene makes room for settings, and hovering over a font or brush previews it on the current lyrics.
- Change backgrounds, adjust lyrics, and take snapshots from the Focus playback bar. In single-line mode, upcoming words no longer appear in gray before they are sung.
- Press and hold to pull the capsule off the taskbar more reliably. It follows the pointer more closely and returns sooner after Start or Quick Settings closes.
- The taskbar capsule hides during full-screen video and games. The optional full-screen capsule remembers where you put it and hides when you pause the music.
- Settings now includes a supporter roll with an option to request a credit for a past contribution. You can also revisit earlier release notes in About & Updates.

## V2.0.20

- Stardust now works with multiline lyrics in Focus. Particles form the current line while the surrounding lines stay easy to read.
- Press A in Focus to choose a lyric style straight from the atmosphere menu. Your choice stays in place when you switch backgrounds. Choose Auto to use the style recommended for each scene.
- Stardust now gathers closer to the lyrics, leaving more space around the edges. The other 27 backgrounds respond more strongly to the music, especially during the chorus.

## V2.0.19

- Focus adds a Stardust animation. All 28 backgrounds now react to the selected player instead of other apps. Single-line lyrics and translations clear fully between lines.
- Expanded and desktop cards keep their album colors with smoother gradients and less banding in dark areas.
- Desktop cards can follow the expanded card’s water and aurora effects. Choose Match under Desktop card materials to see the switch. It is off by default. Animation stops when playback pauses or the display turns off.
- Improved playback controls and favorites for Chinese tracks with Spotify Connect, along with playback after long pauses.
- Improved track detection in classic iTunes for Windows. Messages distinguish a busy player, missing permissions and missing installation components.
- Volume and audio outputs now load independently. If one is slow to respond, you can still use the other.

## V2.0.18

- Focus mode now takes its background colors from the album artwork. Lyrics fade between tracks without a full-screen cover interrupting the view.
- Classic iTunes for Windows can now supply song details and artwork for lyrics matching, playback controls, skipping and seeking. Repeat and shuffle depend on the active playlist.
- Improved responsiveness after idle periods and reduced brief interruptions when the taskbar covers the capsule after repeated clicks.
- Smoother lyric scrolling on high-refresh displays. Bilingual lines no longer get clipped as they move into focus.
- QQ Music is less likely to report a failed seek after a successful jump. Old volume changes no longer overwrite newer adjustments after switching players or output devices.
- Improved artwork updates in Apple Music and NetEase Cloud Music. NetEase favorites now distinguish same-name recordings on different albums. A slow Soda Music response no longer holds up controls for other players.

## V2.0.17

- Opening a card after a period of inactivity no longer waits for background memory cleanup. Cards can finish opening and closing during continuous input.
- On Windows 10 and 11, the capsule now docks independently to reduce the risk of an unresponsive Melos blocking the taskbar. The separate setting has been removed.
- The capsule is less likely to slip behind the taskbar when you click it. The card expands from the capsule and shrinks back to the same point.
- With automatic width enabled, longer lyrics and translations can use the available taskbar space while leaving room for other icons.
- The update progress indicator now shows the active download source, including CNB for direct downloads in China.

## V2.0.16

- Restored the original record and sleeve icon. Window icons follow the app theme, and the tray icon follows the taskbar theme.
- The capsule now leaves more room at the screen edge when docked automatically. As taskbar icons fill the space, the gap narrows first to preserve room for lyrics. Manual positions and the bottom-left corner mode are unchanged.

## V2.0.15

- Melos has a new blue and white music note icon. Player cards now draw more of their color from the album cover. Full screen and Settings stay visible while you hover over the card. Switch between original and translated lyrics right on the card when a translation is available.
- Pick a different set of lyrics for the current song in Settings or return to automatic matching. Matching is more accurate for Japanese songs, collaborations and songs with the same title. Lyrics are less likely to jump back or show the wrong translation.
- In Settings, choose whether to keep the taskbar capsule when you drag out a floating one. Desktop capsules and cards can hide temporarily as the pointer approaches. Lock a desktop card in place or let clicks pass through it. Right-click the tray icon to restore interaction.
- Card settings now group layout, lyrics and motion controls by task. Choose separate visualizations for instrumental breaks and tracks without lyrics. Focus remembers your lyric mood and can keep the screen on during full-screen playback.
- Improved taskbar layering, card opening animations and animated backgrounds on Windows 10 and with independent docking enabled. Improved vertical taskbar layouts and spectrum display on some devices with audio enhancements enabled.
- Improved cover art and favorite status after switching tracks in NetEase Cloud Music, playback position updates in QQ Music and lyric continuity in Spotify. Reduced volume jumps when switching audio devices.
- Improved recovery from interrupted updates and long waits near the end of a download. The installer now lets you skip downloading missing Microsoft components.

## V2.0.13

- Reduced stalls when hovering over the capsule or reopening the player. On Windows 10, the capsule now docks in a separate window. On Windows 11, you can enable “Dock the capsule independently” in Settings → Application → General if the taskbar stops responding, then restart Melos.
- Improved seeking when NetEase Cloud Music is minimized. If a promotion covers the timeline, you can choose to dismiss it and retry. QQ Music seeking now works more reliably with a hidden window and tries to keep paused tracks paused.
- Choose the taskbar capsule, Dynamic Island or floating ball in display settings. Widening a detached capsule now gives lyrics more room. Improved dragging between displays, hover previews and player transitions.
- Use a local picture as the Focus background. Right-click the capsule to open music recognition in a browser, or Shift+right-click for settings. Tray clicks and scrolling can be disabled separately.
- Improved lyric matching for collaborations, Apple Music artwork refresh and Spotify controls. Reduced artwork queued during track changes and added an optional software rendering setting for troubleshooting display issues.

## V2.0.11

- Reduced taskbar delays and the risk of freezing when opening or reopening the player above 30 fps. Fixed cases where the capsule disappeared or its ends were clipped.
- A short guide appears beside the capsule when you first play music after updating. Right-click the tray icon and choose “Capsule gestures” to replay it.
- The capsule folds around the album as you pull it out. On the desktop it opens at its own size. Drag either end to resize it, or double-click an end to reset. Your size is remembered the next time you pull it out. Drag it back to the taskbar to put it away. Drag to the top or flick to another display for Focus. The floating capsule closes when Focus takes over. The optional full-screen capsule lets you read lyrics over borderless games without intercepting clicks.
- Light player cards now pick the title color from the cover. The desktop record card now draws its colors from the artwork and adapts its lyrics to the available space. Choose a playback font and scale capsule text up to 300%. Long lyrics scroll in more capsule layouts.
- Focus mode shows the song and artist. Move the pointer to reveal the seek bar and the Background button. Improved seeking, lyric effects and pointer tracking. Edge glow is now optional in the 60 fps power-saving mode.
- Improved recovery from a stuck Loading title and unresponsive volume controls in NetEase Cloud Music. Reduced stalls when seeking in QQ Music. Smoothed KuGou lyric timing and fixed jumps when saving the default offset.
- Added embedded FLAC lyrics for MusicBee and corrected track skipping in Focus mode. Improved duet matching and display of accented characters and special symbols. Melos now explains how to restore a disabled Windows media session service.

## V2.0.10

- Improved in-app downloads that slowed down midway or stalled near the end. When the server supports partial downloads, Melos distributes work based on measured speeds and fills in missing parts after a connection drops.
- Progress reaches 100% only after the installer passes verification. Download bandwidth remains limited during full-screen games.
- These improvements apply to the next in-app update after you install V2.0.10.

## V2.0.9

- Hover over the song title or lyrics in the taskbar capsule to preview the track. Adjusting volume with the wheel shows a volume bar and percentage. Press and hold the text or cover, drag toward the desktop and release to place a card. Drag the card back to the taskbar to dismiss it. The desktop card has its own material setting.
- For titles in Japanese, Korean, Russian and other languages with a Chinese translation in brackets, Melos also searches for lyrics using the original title. The displayed title stays intact.
- Improved KuGou detection, favorite status updates for MusicPlayer2 and playback mode switching for NetEase Cloud Music. Melos now flags 32-bit NetEase clients.
- Improved seeking when NetEase is minimized. Melos avoids automatically opening the player to retry while a game or another app is in front. If a recognized promotion blocks the seek bar, choose “Close NetEase ad” on the card to dismiss it and seek. Some background seeks can still fail.
- Reduced repeated layout work for long titles. Mouse input takes priority when capsule animations are busy. Freezes at 60 Hz on some integrated GPUs still need verification on affected hardware. Switch to 30 Hz if this happens.
- The updater considers your system region and measured speed when choosing a download source. If a segmented download fails verification, it can retry with a full file. These changes take effect on the next update after installation.

## V2.0.8

- In the card’s Lyrics settings, “Show dots in the lyric line” is on by default. When you use Dots, the same switch is available in the style menu. Turn it off to center the dots.
- During intros and interludes, the dots line up with the lyrics and light up in sequence before singing resumes. During the outro, the expanded card keeps the last lyric above the dots.
- Upgrades from older versions include recent fixes. Opening the card after an update no longer repeats the capsule color tip. Your background and melody styles are preserved.

We could not reproduce the reported taskbar freeze locally. The Asion build of foobar2000 and the Listen 1 extension in Edge on Windows 10 remain untested.

## V2.0.7

- Opening the player card for the first time after an update no longer shows the “Match the capsule to album art” prompt. Your capsule keeps its background color.
- Preview album colors in Settings → Capsule & cards. New installations still show the first-use guide, and a red dot still indicates available updates.
- Upgrading directly from V2.0.5 also brings the visual settings from V2.0.6. Toggle the favorite button and spectrum independently. Chinese lyrics stay aligned across displays with different scaling.
- NetEase Cloud Music can seek while minimized. Bodian now updates progress and lyrics when tracks change, and MusicPlayer2 can read more types of embedded MP3 lyrics.

We could not reproduce the reported taskbar freeze locally. The Asion build of foobar2000 and the Listen 1 extension in Edge on Windows 10 remain untested.

## V2.0.6

- Choose card and capsule options with visual previews. Show a favorite button in the capsule independently of the spectrum.
- Improved Chinese text and mixed-DPI layouts. Jumping between lines while paused no longer leaves only the last few characters visible.
- NetEase Cloud Music keeps the requested position on screen while a seek is pending. Seeking can work when minimized without bringing the player to the foreground.
- Fixed stale progress and lyrics after changing tracks in Bodian. MusicPlayer2 can use more types of embedded MP3 lyrics.
- Added MoeKoe Music recognition and improved foobar2000 progress in the tray. Reconnecting a manually selected browser now waits when multiple tabs share its identifier.
- Reduced delays when the taskbar capsule appears or hides.

Local checks covered MusicPlayer2 with TranslucentTB, stock foobar2000 2.26.3 and two monitors with different scaling. We could not reproduce the reported taskbar freeze. The Asion build and Listen 1 in Edge on Windows 10 remain unverified.

## V2.0.5

- MusicPlayer2 now checks embedded synced lyrics and a matching LRC beside the track first. Plain local text uses estimated timing. Online lyrics are requested only when no usable local lyrics are found.
- Prefer Chinese now applies only to the taskbar capsule. The expanded player and desktop cards keep the original and translation together when available.
- Lyrics are more likely to load on slow connections. Long lines stay visible when their end time is unknown, and late lyrics appear even while paused.
- Set or turn off visuals separately for long breaks and songs without lyrics in the expanded player. Focus mode lets you choose between dots and cover art during long breaks.

## V2.0.4

- Dark artwork retains more of its original color, especially on deep blue backgrounds.
- Word highlights and the progress bar share an accent from the cover. Sung words, upcoming words, translations and nearby lines are easier to distinguish.
- The expanded player and all five desktop card layouts update their lyric colors with each cover. The play button is clearer in the soft palette.

## V2.0.3

- Audio visualization now runs in the background. Track changes and capsule resizing trigger fewer taskbar updates.
- Bilingual lyrics show more context at the start and end of a song. Select a visible line to seek to it.
- The player card preserves the dominant artwork color and adds a panoramic cover layout. The settings icon fades when idle, and capsule playback feedback is clearer.
- The player card checks for a responsive window before switching focus. Background update checks now save settings asynchronously.

## V2.0.2

- The update card now uses a record and tonearm to show download progress. Install when ready or wait until the next launch.
- Melos tests download routes and can switch if the initial transfer stays slow. Route checks and installer downloads bypass the application proxy. Melos still verifies the complete installer.
- Connection diagnostics distinguish a missing connection, a connected player without a title and a blocked source. Spotify gets specific guidance after a re-scan.
- The media source menu shows track titles to help you choose between players.

## V2.0.1

- Panel settings align with the player card. Find display options, compact layout and lyric timing more easily. Expanding more settings keeps the panel anchored.
- The capsule menu has clearer switches and groups. Bilingual lyrics have more space, and album lighting moves more gently.
- Corrected the capsule drag origin on displays with different scaling. The obstruction check now samples the ends and both sides of the capsule.
- With automatic avoidance enabled, the capsule can move into available space when the Soda Music taskbar widget intercepts clicks.

## V2.0

- Capsule & cards brings common controls together. Switch between playing and idle previews to check width, material and text as you adjust them.
- The landscape turntable and idle vinyl have a new design. Focus lyrics are easier to read against light and dark backgrounds.
- Improved taskbar placement across monitors and display scales. Fixed cases where hovering left overlapping controls or clicks stopped working.
- Improved detection and playback controls for NetEase Cloud Music, QQ Music, Soda Music and YouTube Music. Reduced stale playback indicators after track changes.
- Enable Allow web browsers & other players under Media & alerts to select a browser manually. Ordinary video tabs never take over automatically.
- Improved lyric matching for local tracks and alternate recordings. Paste a share message in Lyrics settings to look up lyrics for just the current song.

Available controls vary by player. If Bodian shows the track but cannot pause after installation, quit it from the tray and reopen it from Start. For a regular SoundCloud tab, select the browser manually.

## V1.4.3

A focused reliability release tightening music source routing against video hijacking, improving exact lyric version matching and manual share-link lookup, and fixing multi-monitor card settings and taskbar details.

- **Focused music-source routing**: Restricted the capsule and source picker to explicitly supported music players and music apps so ordinary browser videos do not hijack playback controls.
- **Exact lyric matching & manual share-link lookup**: Improved QQ Music same-title edition matching, NetEase playback detection and title-only fallback, and exact LRCLIB lookups (preserving standard search fallback when exact lookup misses); added manual song-link lyric lookup for Soda Music, KuWo, and KuGou (verified per current recording only, cleared on track change).
- **Monitor-local card settings, taskbar & Focus fixes**: Fixed clicking Settings from a dual-monitor card activating an existing Settings window on the other display; fixed auto-hide taskbar misalignment, the wheel-hint toggle still showing tooltips on hover owners, multi-monitor Desktop Music Card placement, and Stardust Focus lyric timing after pause/seek.
- **Settings search synonym & multi-term matching**: Improved settings search to match split keywords, full-width separators, and synonyms while keeping exact-match ordering intact.
- **Release metadata verification & manifest sync**: Added pre-publish release metadata verification and synced the update manifest and website download links to V1.4.3.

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
