# Melos

<div align="center">

  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/icon_white.png">
    <img src="docs/assets/icon_dark.png" alt="Melos record and sleeve mark" width="140" height="140">
  </picture>

  <h3>Leave desktop space for the songs that stay.</h3>

  <p>
    Free, open-source music and live lyrics companion for the Windows 10 / 11 taskbar — zero ads, zero telemetry, zero Explorer injection.
  </p>

  <p>
    <a href="README.md">简体中文</a> · English
    <br>
    <a href="https://yourkaikai.github.io/Melos/#download"><b>Download V1.3 (Website)</b></a> ·
    <a href="https://github.com/Yourkaikai/Melos/releases/download/V1.3/Melos-Setup-V1.3.exe"><b>Direct Installer (Melos-Setup-V1.3.exe)</b></a> ·
    <a href="https://github.com/Yourkaikai/Melos/releases/tag/V1.3">GitHub Releases</a> ·
    <a href="RELEASE_NOTES.md">Release notes</a> ·
    <a href="CHANGELOG.en-US.md">Changelog</a> ·
    <a href="https://github.com/Yourkaikai/Melos/issues">Issues &amp; Feedback</a>
  </p>

  <img src="website/public/assets/site-share.jpg" alt="Melos Windows taskbar music companion and album color-field preview" width="840">

</div>

> **Not a developer? Skip cloning and grab the installer directly:**
>
> - **Direct download**: [Download `Melos-Setup-V1.3.exe`](https://github.com/Yourkaikai/Melos/releases/download/V1.3/Melos-Setup-V1.3.exe) or visit the [Melos download page](https://yourkaikai.github.io/Melos/#download).
> - **China high-speed mirror**: [Quark Drive mirror (no passcode)](https://pan.quark.cn/s/2d22fe9c3d2a) — download `Melos-Setup-V1.3.exe`.
> - **Do not click the green `Code -> Download ZIP` button**: that downloads source code, not a runnable Windows installer.

---

## Overview

Windows 11 centers your taskbar icons and leaves the far left empty. When gaming or working across two monitors, the second screen often sits blank too.

Melos is a free, open-source music companion for the Windows 10 / 11 taskbar. It reads Windows Global System Media Transport Controls (GSMTC) sessions plus official local player APIs to put a rotating vinyl cover, title, artist, live spectrum, progress, and word-by-word lyrics right in your taskbar — automatically adapting to centered, left-aligned, top, bottom, and vertical side taskbars:

- **Always-visible inline controls**: Previous, play/pause, and next stay cleanly inline without needing hover switching.
- **Click to open the expanded card**: Click anywhere on the capsule's cover or text to open the album-colored full player (featuring **Color Field**, **Caustics**, and **Aurora** materials).
- **Scroll for optical water volume**: Scroll over the capsule to adjust the active player's volume with blown-glass water ripples; hold `Shift + Scroll` to skip tracks.
- **Second-display Focus mode**: 28 live shader stages (including Reeded Glass, Borealis, and Lagoon Caustics) that launch fullscreen onto a secondary display in one click.

Melos runs as a standalone WPF process with **zero Explorer injection**. At steady idle, Task Manager Private Working Set stays around **8.5 MB** (~0% CPU) with **zero WebView2 processes** until Focus mode is opened; Focus WebView2 auto-suspends when minimized or when the display sleeps and reclaims memory on close.

## Features

| Category | Capabilities |
| --- | --- |
| Media | Always-inline previous, play/pause, next, seeking, source switching, and return-to-auto-follow |
| Live lyrics | Word-by-word lyrics in the taskbar and expanded player, with source preferences, per-track timing offsets, and bilingual translations |
| 4-edge & left-align layout | **Smart Auto placement**: docks Start on centered Win11, End beside the tray on left-aligned Win11/Win10 and vertical side taskbars, supports drag placement and 48px cover-only vertical sidebars |
| Expanded player | 3D optical cylinder lyric drum, rotating vinyl, blue-noise anti-banding **Color Field / Caustics / Aurora** materials, plus a floating **Desktop Music Card** |
| Focus mode | Frameless fusion window or fullscreen synced lyrics & controls, **28 instant-switching shader stages** (including Reeded Glass), and multi-display picker |
| Audio output | Scroll-over-capsule water-ripple app volume, per-app mixer, output device switching, and spatial audio settings |
| Quick access | Open music app shortcut, mirrored live spectrum, and track-change notifications |
| Player favorites | Heart button enabled by default: NetEase Cloud Music (local state / QR login), QQ Music (QR / cookie sign-in), Kugou, Soda Music, Spotify, and Apple Music |

## 3-Step Quick Start

1. **Install**: Run **`Melos-Setup-V1.3.exe`** (per-user install by default, no UAC elevation; bundles the self-contained .NET 10 runtime). If Microsoft Edge warns *"isn't commonly downloaded"*, hover the item -> click **`...` -> Keep -> Show more -> Keep anyway**; if Windows SmartScreen prompts on first run, click **More info -> Run anyway**.
2. **Play a track**: While idle, Melos rests as a quiet note icon. Start playing in any music app and the capsule appears automatically.
3. **Track not showing? Click the note icon**: Clicking the idle note (or tray **Can't find track?**) opens the built-in connection guide that detects your running player, shows only the exact setup steps for that app, and reconnects immediately when you click **Reconnect**.

### Packages & Requirements

- **Requirements**: x64 Windows 11 or Windows 10 1809 (build 17763) or later. Both the installer and portable ZIP **bundle the self-contained .NET 10 runtime**, with no separate framework install needed. [Microsoft .NET platform support](https://learn.microsoft.com/en-us/dotnet/core/install/windows#supported-versions)
- **Focus mode**: Uses Microsoft Edge WebView2 Runtime (some clean Windows 10 installations lack this component. [Download the Evergreen Runtime from Microsoft](https://developer.microsoft.com/microsoft-edge/webview2/#download) if prompted).
- **Release files** (verified via `SHA256SUMS.txt`):
  1. **Installer (Recommended)**: `Melos-Setup-V1.3.exe` (118.9 MiB / 124.7 MB)
  2. **Portable**: `Melos-V1.3-win-x64.zip` (142.6 MiB / 149.6 MB; extract and run `AFMediaBar.exe`, keeping the `Assets` folder beside it)
  3. **Source**: `Melos-V1.3-source.zip`

<details>
<summary><b>SHA-256 verification &amp; Windows SmartScreen note</b></summary>

Compare your download against `SHA256SUMS.txt` on the [V1.3 Release page](https://github.com/Yourkaikai/Melos/releases/tag/V1.3):

```powershell
Get-FileHash .\Melos-Setup-V1.3.exe -Algorithm SHA256
# Expected (GitHub Releases): 1ff6c04124dac61c7e843c53853c3b6f82360d018fa971cdfd9867fa43e8dd31
```

> **Edge & Windows SmartScreen note**: Melos is an independent open-source app without a paid code-signing certificate yet. After verifying the SHA-256 checksum, in Edge Downloads click **`...` -> Keep -> Show more -> Keep anyway**, and in Windows SmartScreen click **More info -> Run anyway** to install.

</details>

## Supported Music Players

> After changing a player's media-control setting, **skip to a new track** and click **Reconnect** in Melos. Avoid launching music players "As Administrator", as elevated processes block standard-privilege volume control and local reads.

| Player | Connection | Setup & Notes | Title | Skip | Seek | Lyrics |
| --- | --- | --- | :---: | :---: | :---: | --- |
| **Spotify** | Windows SMTC | Settings -> Display -> enable *Show desktop overlay when using media keys*. | ✅ | ✅ | ✅ | Online synced |
| **Apple Music (Windows)** | Windows SMTC | Microsoft Store app works out of the box. | ✅ | ✅ | ✅ | Online synced |
| **YouTube Music (PWA / Desktop)** | Windows SMTC (first-class) | Auto-detected; strips `- YouTube` / `Official MV` / `- Topic` noise for accurate lyrics. | ✅ | ✅ | ✅ | Online synced |
| **Chrome / Edge / Firefox / Brave / Arc** | Windows SMTC | Auto-follows when no desktop player is active; when a desktop player is paused and the browser plays, click **Follow browser** in the panel (with one-click return to auto-follow). If silent, check `chrome://flags/#hardware-media-key-handling`. | ✅ | ✅ | ✅ | Online synced (cleaned) |
| **NetEase Cloud Music** | Windows SMTC (preferred) / caption fallback | In v3.x (verified on 3.1.41): Settings -> System -> check *Enable SMTC* (update to the latest 3.x if an older 3.0.x/2.x build lacks this checkbox, or use BetterNCM `InfLink-rs`). Caption fallback runs in clean title-only mode without fake progress bars. | ✅ | With SMTC | With SMTC | Online synced |
| **QQ Music** | Windows SMTC | Settings -> General / Hotkeys -> enable *System Media Controls (SMTC)*, then switch tracks. | ✅ | ✅ | ✅ | QQ / Online synced |
| **Kugou Music** | Windows SMTC + desktop bridge | Windows 20.1+ supports skip and 5 repeat modes; progress bar is view-only. | ✅ | ✅ | View-only | Kugou / Online synced |
| **Soda Music** | Windows SMTC | Works automatically once playing; prioritizes Soda lyrics. | ✅ | ✅ | ✅ | Soda / Online synced |
| **Bodian Music** | Native desktop adapter (no SMTC required) | Works automatically once playing, including minimized and tray-hidden states without stealing focus (keep Bodian's default media hotkeys enabled); progress bar is view-only. | ✅ | ✅ | View-only | QQ / Online synced |
| **LX Music (`lx-music-desktop`)** | SMTC / Official OpenAPI | Installer supports SMTC; portable builds or native LX lyrics can enable Settings -> Open API (port `23330`) and click Reconnect. | ✅ | ✅ | ✅ | LX / Online synced |
| **AIMP** | Official Remote SDK | **No plugin required** (supports official AIMP 5.40 Remote API shared-memory layout). | ✅ | ✅ | ✅ | Online matched |
| **AnyListen** | Windows SMTC | Ensure SMTC is enabled in app settings, then reconnect. | ✅ | ✅ | Varies | Online synced |
| **foobar2000** | Built-in SMTC + DUI bar / `foo_beefweb` | Plugin-free built-in UVC supports transport plus view-only Default UI status-bar timeline & lyric sync; install official `foo_beefweb` (`127.0.0.1:8880`) for full timeline, absolute seek, repeat/shuffle sync, artwork, and tray-minimized support (or a v2 x64 `foo_mediacontrol` fork with built-in UVC disabled). Note: no universal Favorites concept, and WASAPI Exclusive/ASIO bypasses the Windows volume mixer. | ✅ | ✅ | View-only / `foo_beefweb` ✅ | Online matched |
| **MusicBee** | Plugin SMTC | Install `mb_MediaControl` into `Plugins`, enable it, and restart MusicBee. | ✅ | ✅ | ✅ | Online matched |
| **Salt Player / PotPlayer / VLC / WMP** | Windows SMTC | Keep system media key / SMTC integration enabled; strips `.flac/.mp3` extensions automatically. | ✅ | ✅ | ✅ | Online matched |

Uninstall the installer build via Windows Installed Apps, or exit and delete the folder for portable builds. Settings and cache live in `%LOCALAPPDATA%\AFMediaBar`. Starting with V1.1.1, open Settings → About & updates → Software updates to check, download and restart. A failed connection can be retried in the app. On V1.1 or earlier, run the V1.1.2 installer once. If several copies are running, let Setup close them when prompted. Your settings are retained. Report issues on [GitHub Issues](https://github.com/Yourkaikai/Melos/issues).

## How It Works

```mermaid
flowchart LR
    A[Media apps] -->|GSMTC / Official local APIs| B[Melos]
    C[Windows Core Audio] -->|Devices, volume, loopback| B
    D[Windows taskbar] -->|4-edge placement & auto-hide| B
    B --> E[Standalone WPF taskbar child window]
```

Melos uses public Windows APIs and official local player APIs to read playback and audio state. Its standalone WPF process renders the taskbar interface with zero Explorer injection.

## Privacy and Security

- Media state and volume controls run locally. Melos has no ads, telemetry, or analytics.
- When online lyric sources are enabled, Melos sends only normalized title, artist, album, or duration to look up lyrics. Sources can be reordered or disabled in Settings.
- Account favorites rely on each player's interface or authorization. NetEase uses local desktop state; QQ Music uses QR/cookie sign-in matching the desktop client.
- Melos runs with current-user privileges. Report security issues privately via [SECURITY.md](SECURITY.md).
- This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

### Code signing policy

Free code signing provided by [SignPath.io](https://signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

- **Team roles**:
  - **Authors**: [Yourkaikai](https://github.com/Yourkaikai)
  - **Reviewers**: [Yourkaikai](https://github.com/Yourkaikai)
  - **Approvers**: [Yourkaikai](https://github.com/Yourkaikai)
- **Privacy policy**: This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

## Building from Source

You need Windows, the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), and PowerShell. Run from the repository root:

```powershell
dotnet restore .\src\AFMediaBar.slnx
dotnet build .\src\AFMediaBar.slnx -c Release --no-restore
dotnet test .\src\AFMediaBar.slnx -c Release --no-build
dotnet run --project .\src\AFMediaBar\AFMediaBar.csproj
```

Publish a self-contained win-x64 build:

```powershell
dotnet publish .\src\AFMediaBar\AFMediaBar.csproj -c Release -r win-x64 --self-contained true -o .\artifacts\publish
```

## Project Structure

```text
├── src/AFMediaBar/                 # WPF application, services, and interface resources
├── tests/AFMediaBar.Layout.Tests/  # Layout, policy, and settings tests
├── tools/                          # Project utilities and static checks
├── installer/                      # Inno Setup script
├── website/                        # Interactive site
└── docs/                           # Documentation, assets, and the version manifest
```

## Contributing

Read [CONTRIBUTING.md](CONTRIBUTING.md) before submitting changes. Include your Windows version, Melos version, media player, and reproduction steps in bug reports. Product changes are recorded in [CHANGELOG.en-US.md](CHANGELOG.en-US.md).

## License and Credits

Melos is maintained by Yourkaikai under [GPL-3.0-or-later](COPYING). Upstream projects retain their original notices and licenses:

- AF Media Bar by AmorFate under [MIT License](LICENSE). [Upstream repository](https://github.com/Fervent-Tempo/AF-Media-Bar) · [Upstream contributors](docs/contributors.json)
- FluentFlyout components under GPL-3.0-or-later. [FluentFlyout](https://github.com/unchihugo/FluentFlyout)
- GradFlow shaders by Meer Bahadin under MIT License. [GradFlow](https://github.com/meerbahadin/gradflow) · [GradFlow license notice](src/AFMediaBar/Resources/Shaders/GradFlow-LICENSE.txt)

## Sponsorship

Use the site's **Support Melos** dialog to support Melos. Upstream creator AmorFate accepts contributions on [Afdian](https://ifdian.net/a/amorfate).
