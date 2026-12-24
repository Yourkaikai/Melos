# Melos (`AFMediaBar`) Agent Engineering Guide

> Authoritative project rules for the `Melos-Release` (`Yourkaikai/Melos`) repository. Applies to coding, UI/visual polish, performance work, testing, and releases.
> For full historical defect evidence and regression test anchors, read [`docs/BUG_HISTORY.md`](docs/BUG_HISTORY.md) before modifying taskbar docking, seek/timeline, resizing, memory pruning, or player adapters.

---

## 1. Engineering Red Lines

### 1.1 Repository, Workstream & Installation Boundaries
- **Single active repo**: Treat this repository (`Melos-Release`) as the sole active source tree; ignore archived snapshots (`AF-Media-Bar`, `Melos`).
- **Desktop sync**: Update the local installed app (`%LOCALAPPDATA%\Programs\AFMediaBar`) exclusively through `.\tools\relaunch-app.ps1` after build and tests pass; never hand-edit installed binaries or DLLs.
- **Workstream isolation**: Keep `main` single-writer. Run parallel feature/visual streams in dedicated git branches or worktrees and merge cleanly. Keep community/marketing scripts outside this repo.

### 1.2 Architecture & Resource Boundaries
Enforced automatically by `.\tools\verify-architecture.ps1`:
- **ViewModel purity**: Files under `src/AFMediaBar/ViewModels/` must never reference `Wpf.Ui.Controls`, `AFMediaBar.Views`, `App.Services`, `SettingsWindow`, `NavigationViewItem`, or `SymbolIcon`, and must never construct `*Service` directly (`new *Service`)—inject services via DI.
- **Service ownership**: Place every service under a domain folder in `src/AFMediaBar/Classes/Services/<Domain>/` (never drop `.cs` files directly into `Classes/Services/`).
- **Bilingual XML docs**: Every `public` type (or at least one sibling declaration for top-level `partial` types) requires meaningful bilingual (`中文 / English`) XML `<summary>` documentation—no empty summaries or boilerplate stubs.
- **Deterministic resource lifetime**: Explicitly dispose COM objects (`IAccessible`, CoreAudio/WASAPI), Win32 hooks/handles (`OpenProcess`, `HRGN`), unmanaged buffers, timers, and event subscriptions on every normal and cancellation path.

### 1.3 Product, Copy & Security Invariants
- **Plain user-facing Chinese**: Keep UI labels, tooltips, settings copy, and release notes in plain everyday Chinese. Never leak engineering terms (`XX层`, `SMTC/UIA 句柄`, `LUT`, `DIP`, `HWND`, `WebView2`) into user-facing copy.
- **Spotify 本地播控优先 / Local-first Spotify controls**（BUG-718、BUG-719）
  - 唯一选中的 Spotify 桌面会话支持操作时，播放、暂停、上下一首、拖动进度、随机和循环直接交给 Windows。不等网络、歌名、歌曲 ID 或收藏请求。已知远端、设备受限、会话不明确或已切换时停止。后台尚未发现的远端不能靠 Windows 元数据排除。
  - 每次点击只走一条写入路径。仅 Windows 明确不支持且尚未发送时，允许 Connect 核对本机和曲目后接管。发出后即使失败、超时或暂时没看到状态变化，也不得再走另一条路径补发。用 Windows 事件和时间轴更新本地状态。
  - 后台同步只读、只补缺。仅接受仍匹配的会话、绑定和曲目，迟到的响应不能覆盖更新的本地状态。A 的闲置确认不能给 B 使用。缺少 Connect 确认不应阻塞独立可用的 Windows 播控。
  - 收藏和取消收藏只走 Spotify Web API，核对授权、设备和歌曲 URI。连续点击以最后意图为准，超时先查结果，不盲重试，不把 A 的结果写给 B。
  - 回归测试要让模拟请求保持未完成，验证本地操作已经执行且仅一次。覆盖断网、空响应、旧响应、远端、受限及收藏并发。后续提交说明必须解释原因：网络延迟和缺失元数据不应让本机按键失灵，重复下发可能一次跳两首，收藏需要 Spotify 曲库的真实歌曲标识。
- **Supported music sources (`V1.4.3+`)**: Keep capsule routing restricted to explicitly supported music players and dedicated music PWAs/apps (`MediaSourceKindPolicy.cs`). Do not re-enable generic browser tab auto-following without explicit product sign-off.
- **Low-spec inclusivity & quiet defaults**: Preserve all 5 refresh/performance tiers (including `Minimal 30Hz` power saver and `0 Hz` idle sleep). Keep update prompts non-intrusive (badge/subtle cue, no surprise blocking popups), keep default far-left anchor on centered Win11 taskbar, vinyl idle artwork, and no default `MEM XX%` overlay.
- **Sensitive assets & privacy**: Visually verify pixel content and ownership of any payment QR code, sponsor image, or external-facing asset before committing. Never add telemetry or unapproved network calls without explicit design approval and privacy documentation.

### 1.4 Mandatory Bug Ledger & Regression Gate
Read [`docs/BUG_HISTORY.md`](docs/BUG_HISTORY.md) when fixing any user-reported bug, red-team finding, race/deadlock, leak, compatibility defect, or packaging failure:
- Append a `BUG-NNN` record using the format in `docs/BUG_HISTORY.md` §1.3.
- Add at least one automated regression test in the matching domain test file under `tests/AFMediaBar.Layout.Tests/` (or `HistoricalBugRegressionTests.cs` tagged with `BUG-NNN`). For Win32/UIA/WPF runtime traps hard to trigger in headless CI, pair behavioral policy tests with source-level invariant assertions.

---

## 2. Ten Architectural Iron Laws (`RULE-01` – `RULE-10`)

Every rule below distills a P0/P1 production incident documented in [`docs/BUG_HISTORY.md`](docs/BUG_HISTORY.md). Any violation is a release-blocking regression.

1. **`RULE-01` SMTC Manager Lifecycle (`BUG-012`, `BUG-046`)** — Use one long-lived event-driven `GlobalSystemMediaTransportControlsSessionManager` for passive monitoring, and call `RequestAsync()` on demand **only** during active user-initiated seek verification. Never reuse a cached manager for QQ Music seek readback (5–10s stale cache) and never construct managers repeatedly inside background polling timers (WinRT thread/handle leak).
2. **`RULE-02` Non-Blocking Seek & Prewarm Isolation (`BUG-013`)** — Never run cross-process UIA `FindBar` during the first `400ms` of seek confirmation, and never share the real seek `SemaphoreSlim Gate` with hover prewarming. Cross-process UIA tree walks freeze QQ Music's `TXGuiFoundation` UI thread and stall immediate click-to-seek.
3. **`RULE-03` Never Overwrite XAML `<ToolTip>` with `string` (`BUG-042`)** — Render transient status feedback in dedicated inline text elements. Replacing a declarative `<ToolTip>` object with a `string` and restoring it later throws fatal WPF `ToolTip cannot have a logical or visual parent`.
4. **`RULE-04` Never Block STA `WndProc` / `WM_POWERBROADCAST` with Sync GC (`BUG-044`)** — Keep UI-thread power-broadcast handling strictly non-blocking and throttled; dispatch heavy LOH compaction and working-set trimming to a serialized background worker. Never call compacting GC or `GC.WaitForPendingFinalizers()` synchronously on the WPF STA thread (COM finalizer deadlock).
5. **`RULE-05` Keep Polling-Player Timelines Alive in `Idle` (`BUG-017`)** — In `MemoryPruneLevel.Idle`, throttle polling frequency rather than stopping timers for window-polling players (KuGou, foobar2000 DUI). Only halt polling timers at `MemoryPruneLevel.DisplayOff`, or track #2+ freezes permanently during hands-off listening.
6. **`RULE-06` Silent Background Probing & Auxiliary Window Cleanup (`BUG-022`, `BUG-031`)** — Never call `ShowWindow` (`SW_SHOWNOACTIVATE`) during hover prewarm on hidden/minimized players (steals focus on NetEase CEF; spawns stray white-bar helper windows on QQ Music). Whenever a background probe window is released, hide all companion helper windows atomically.
7. **`RULE-07` Explorer-Safe Cross-Process `SetParent` (`BUG-001`, `BUG-002`, `BUG-003`)** — `SetParent` onto `Shell_TrayWnd` implicitly attaches thread input and creates AB-BA deadlock risk with Explorer. Always set `WS_EX_NOPARENTNOTIFY` before `SetParent`, return `MA_NOACTIVATE` on `WM_MOUSEACTIVATE`, call `SetWindowRgn(..., bRedraw: false)` followed by async `InvalidateRect` (fallback to `0x0` empty region on failure, never `IntPtr.Zero`), probe liveness with `SendMessageTimeoutW(WM_NULL, 120ms)` before `ShowWindow`/`SHAppBarMessage`, and dispatch cross-thread UI work exclusively via `BeginInvoke`.
8. **`RULE-08` Zero-Flicker Resize Envelope & Freezeable Brushes (`BUG-032`, `BUG-034`, `BUG-048`)** — Drive 240 Hz interactive resize inside a fixed HWND envelope instead of calling `SetWindowPos` per frame; never overwrite `PanelRoot.Margin` or `Window.Width` while the fixed envelope is active (prevents `Esc` 110 DIP right-edge clipping); always `.Freeze()` hot-path brushes and clear `VisualBrush.Visual = null` on teardown.
9. **`RULE-09` Side-Effect-Free Readback & Directional Seek Proof (`BUG-011`, `BUG-021`)** — High-frequency lyric/UI frame ticks must call `PanelSeekConfirmation.Peek` (never consuming `Read`) so `TimedOut` feedback is never swallowed prematurely. Confirm small-step seeks only on verified directional movement toward the target that excludes natural playback drift—never pass a static readback on radius tolerance alone.
10. **`RULE-10` Strict SPA Session Verification & Flat Daemon Processes (`BUG-059`, `BUG-060`)** — Applies to companion web/community automation scripts: verify target conversation header + exact trigger message inside the live DOM after any SPA switch before reading or sending, and launch Python daemons directly without nested PowerShell wrappers (prevents orphaned children and ~178 MB overhead).

---

## 3. Visual Acceptance & Non-Disruptive QA Standards

### 3.1 Aesthetic & Layout Invariants
- **Flat matte architectural capsule**: Crisp flat matte frosted surface with soft feathered edges—no glossy white top reflection band, no harsh hard border, no redundant horizontal dividers.
- **High-frequency controls up front**: Surface primary visual controls (e.g., capsule material selector `Full Transparent / Matte Frost / Artwork Tint / Solid`, pure-solid album tint & color tuning, 3D lyric drum toggle) in top-level always-visible cards rather than buried inside collapsed drawers.
- **Consistent rendering quality**: Verify anti-banding shading, crisp flat lyrics when 3D drum is off, clean bilingual typography, and readable contrast across both Light and Dark themes.

### 3.2 Mandatory Visual QA Gate
Before declaring any change touching XAML, rendering, shaders/colors, animations, card resizing, or taskbar placement complete:
1. Capture visual evidence via 192-DPI offscreen capture and/or real desktop screenshots (`relaunch-app.ps1` only after build & tests pass).
2. Inspect every screenshot explicitly for:
   - Zero overlapping, clipped, or truncated text/controls (check both Chinese & English strings).
   - Clean contrast in both Light and Dark themes (no white-on-white badges or dark-on-dark icons).
   - Accurate docking across crowded centered Win11 taskbar, left-aligned taskbar, auto-hide taskbar, secondary/mixed-DPI monitors, and borderless Win10 desktop cards.
3. **Non-disruptive execution**: Never steal window focus, pop modal dialogs over active fullscreen games, or disrupt the user's foreground desktop during automated verification unless explicitly requested.

---

## 4. Build, Test & Release Pipeline

### 4.1 Mandatory Pre-Commit Verification Gate
Run from repository root before committing or opening a PR:
```powershell
dotnet build .\src\AFMediaBar.slnx -c Release
dotnet test .\tests\AFMediaBar.Layout.Tests\AFMediaBar.Layout.Tests.csproj -c Release
.\tools\verify-architecture.ps1
git diff --check
```
- Require **0 build warnings / 0 errors**, **100% test pass**, and **4/4 architecture checks green**.
- When touching Focus mode lyric timing (`Assets/Focus`), also run `node --test .\tests\focus-paused-cue-timing.test.mjs`.

### 4.2 Packaging Invariants (`src/AFMediaBar/AFMediaBar.csproj`)
- Keep `<IncludeNativeLibrariesForSelfExtract>false</IncludeNativeLibrariesForSelfExtract>` enabled so the self-contained build ships flat Microsoft-signed sibling DLLs alongside `AFMediaBar.exe` (prevents `%TEMP%\.net` extraction AV false positives and Win10 startup errors, `BUG-057`).
- Keep the `PruneDuplicateWebView2RuntimesDir` MSBuild target intact so duplicate `runtimes\win-x64\native\WebView2Loader.dll` never breaks `installer/build-installer.ps1` or CI.

### 4.3 Official Release Sequence (`V<major>.<minor>.<patch>`)
Refer to [`.github/workflows/release.yml`](.github/workflows/release.yml) and [`installer/publish-update-manifest.ps1`](installer/publish-update-manifest.ps1) as the authoritative implementation:
1. **Align release metadata** across:
   - `src/AFMediaBar/AFMediaBar.csproj` (`<Version>` numeric e.g. `1.4.3`, `<ReleaseDisplayVersion>` e.g. `V1.4.3`)
   - `RELEASE_NOTES.md`, `CHANGELOG.md`, `CHANGELOG.en-US.md`
   - `installer/update-release.json` (`schemaVersion: 1`, `product: "melos"`, matching `version`, `title`, `changelog`; must **not** include `packages`, `releasePageUrl`, or `downloads`).
2. **Pass full local pre-flight**:
   ```powershell
   dotnet build .\src\AFMediaBar.slnx -c Release
   dotnet test .\tests\AFMediaBar.Layout.Tests\AFMediaBar.Layout.Tests.csproj -c Release
   .\tools\verify-architecture.ps1
   dotnet publish .\src\AFMediaBar\AFMediaBar.csproj -c Release -r win-x64 --self-contained true -p:BuildInParallel=false -o .\artifacts\publish
   .\installer\build-installer.ps1 -SkipPublish
   ```
3. **Tag & let GitHub Actions publish**:
   - Push the release commit to `origin/main`, then push the exact tag matching `<ReleaseDisplayVersion>` (e.g., `V1.4.3`).
   - Let `.github/workflows/release.yml` build, publish the official GitHub Release, and run `installer/publish-update-manifest.ps1 -Publish` to atomically update both `main:docs/latest.json` and `gh-pages:latest.json` with exact CI sizes and SHA-256 hashes.
   - Never create a competing local draft Release before CI runs, and never commit pre-CI local hashes into `docs/latest.json`.
4. **Sync docs, website & post-release verification**:
   - Update `README.md` / `README.en-US.md` links & checksums from CI outputs.
   - Rebuild `website/` (`pnpm build`) and deploy `website/dist` to `gh-pages` while **preserving `.nojekyll`, `BingSiteAuth.xml`, and `latest.json`** at branch root.
   - Verify live HTTP `https://yourkaikai.github.io/Melos/latest.json` returns the exact new `version` and CI `sha256`.
   - Sync domestic mirrors into their existing fixed shared folders (never create new share URLs) and update companion community-ops product fact sheets before restarting monitors.
   - Refresh the local desktop installation via `.\tools\relaunch-app.ps1`.
