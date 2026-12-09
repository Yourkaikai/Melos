# Melos

<div align="center">

  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/icon_white.png">
    <img src="docs/assets/icon_dark.png" alt="Melos record and sleeve mark" width="132" height="132">
  </picture>

  <h3>Leave desktop space for the songs that stay.</h3>

  <p>
    Free, open-source Windows 10 / 11 taskbar music capsule, floating desktop card, and 3D synced lyrics companion — zero ads, zero telemetry, zero Explorer injection.
  </p>

  <p>
    <a href="https://github.com/Yourkaikai/Melos/releases/latest"><img src="https://img.shields.io/github/v/release/Yourkaikai/Melos?style=flat-square&label=Release&color=111111" alt="Latest Release"></a>
    <img src="https://img.shields.io/badge/Windows-10%201809%2B%20%2F%2011%20x64-27272A?style=flat-square" alt="Windows 10 1809+ / 11 x64">
    <a href="COPYING"><img src="https://img.shields.io/github/license/Yourkaikai/Melos?style=flat-square&color=3F3F46" alt="License"></a>
    <a href="https://github.com/Yourkaikai/Melos/stargazers"><img src="https://img.shields.io/github/stars/Yourkaikai/Melos?style=flat-square&color=18181B" alt="Stars"></a>
    <a href="https://github.com/Yourkaikai/Melos/releases"><img src="https://img.shields.io/github/downloads/Yourkaikai/Melos/total?style=flat-square&label=Downloads&color=27272A" alt="Downloads"></a>
  </p>

  <p>
    <a href="README.md">简体中文</a> · <b>English</b>
    <br>
    <a href="https://yourkaikai.github.io/Melos/#download"><b>Website Download</b></a> ·
    <a href="https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/Melos-Setup-V1.4.2.exe"><b>Direct Installer (V1.4.2)</b></a> ·
    <a href="https://github.com/Yourkaikai/Melos/releases/tag/V1.4.2">Releases</a> ·
    <a href="RELEASE_NOTES.md">Release notes</a> ·
    <a href="CHANGELOG.en-US.md">Changelog</a> ·
    <a href="https://github.com/Yourkaikai/Melos/issues">Issues &amp; Feedback</a>
  </p>

  <img src="website/public/assets/site-share.jpg" alt="Melos Windows taskbar music companion and album color-field preview" width="880">

</div>

## Download (Not a Developer? Start Here)

| Channel | Recommended File | Notes |
| --- | --- | --- |
| **GitHub Direct (Recommended)** | [Download `Melos-Setup-V1.4.2.exe`](https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/Melos-Setup-V1.4.2.exe) (119.3 MiB) | Per-user installer, no UAC required, in-app one-click updates |
| **Portable ZIP** | [Download `Melos-V1.4.2-win-x64.zip`](https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/Melos-V1.4.2-win-x64.zip) (143.0 MiB) | Extract and run `AFMediaBar.exe` (keep the adjacent `Assets` folder) |
| **China High-Speed Mirror** | [Quark Drive (no passcode)](https://pan.quark.cn/s/2d22fe9c3d2a) → pick **`Melos-Setup-V1.4.2.exe`** | Fast domestic download in Mainland China |
| **Interactive Website** | [yourkaikai.github.io/Melos](https://yourkaikai.github.io/Melos/#download) | Interactive preview & download hub |

> [!CAUTION]
> **Do not click the green `Code -> Download ZIP` button or download `Source code` archives** — those contain developer source code, not a runnable Windows installer.

> [!TIP]
> **Already on V1.2 / V1.3 / V1.4 / V1.4.1?** Open **Settings -> About & updates -> Check for updates** inside Melos to upgrade seamlessly to **V1.4.2** while keeping all preferences and logins.

---

## V1.3 Live Interface Showcase

<div align="center">
  <img src="docs/assets/showcase_v13.jpg" alt="Melos V1.3 expanded 3D cylinder lyric player, frameless live shader Focus Mode, and floating Desktop Music Card" width="880">
</div>

Windows 11 centers your taskbar icons and leaves the far left empty; dual-monitor setups often leave a spare display dark while working or gaming. Melos renders natively in a standalone WPF process with **zero Explorer injection**:

- **Always-inline taskbar capsule**: Rotating vinyl art, word-by-word lyrics, live spectrum, and always-visible playback controls adapt automatically to centered/left-aligned Win11, Win10, and 4-edge taskbars.
- **Expanded 3D optical lyric drum**: Click the capsule to open an album-tinted player (**Color Field**, **Caustics**, and **Aurora** anti-banding materials) with a curved 3D lyric drum.
- **Standalone Desktop Music Card (New in V1.3)**: Float a standalone draggable, position-lockable music card anywhere across multi-monitor desktops.
- **Optical water-ripple volume**: Scroll over the capsule to adjust the active player's volume smoothly; hold `Shift + Scroll` to skip tracks.
- **Frameless Focus Mode**: **28 instant-switching live shader stages** (Reeded Glass, Borealis, Lagoon Caustics, and more) in a borderless window or fullscreen on your chosen display.
- **Featherweight footprint**: ~**8.5 MB** private working set (~0% CPU) at steady idle; **zero WebView2 processes** until Focus Mode is opened, auto-suspending on minimize/sleep and reclaiming memory immediately on close.

## Features

| Category | Capabilities |
| --- | --- |
| **Media controls** | Always-inline previous, play/pause, next, seeking, repeat/shuffle sync, source switching, and return-to-auto-follow |
| **Live lyrics** | Word-by-word lyrics in taskbar and expanded views, customizable source priority, per-track timing offsets, and bilingual translations |
| **4-edge & smart layout** | Auto-docks Start on centered Win11 and End beside the tray on left-aligned Win11/Win10 or vertical taskbars; fixed-width slider, icon avoidance, drag placement, and 48px cover-only sidebars |
| **Display surfaces** | Taskbar capsule, Dynamic Island, 3D expanded card, and **Standalone Desktop Music Card**; compatible with translucent taskbars |
| **Focus mode** | Frameless fusion window or fullscreen synced lyrics & controls, **28 live shader stages**, and multi-display picker |
| **Audio output** | Scroll-over-capsule per-app volume, mixer, output device switcher, and spatial audio settings |
| **Player favorites** | Heart button synced with NetEase Cloud Music (local state / QR login), QQ Music (QR / cookie), Apple Music, Kugou, Kuwo, Soda Music, and Spotify |

## 3-Step Quick Start

1. **Install**: Run **`Melos-Setup-V1.4.2.exe`** (per-user install by default, no UAC prompt; bundles the self-contained .NET 10 runtime).
2. **Play a track**: While idle, Melos rests as a quiet vinyl mark. Start playing in any music app and the capsule wakes automatically.
3. **Track not showing? Click the idle mark**: Clicking the idle icon (or tray **Can't find track?**) opens the built-in diagnostic guide that detects your active player, shows exact setup steps, and reconnects on click.

<details>
<summary><b>Edge, Windows SmartScreen &amp; Win11 Smart App Control bypass (+ SHA-256 verification)</b></summary>

Melos is an independent open-source app undergoing community code-signing review. After verifying the checksum:

- **Microsoft Edge ("isn't commonly downloaded")**: Hover the download -> click **`...` -> Keep -> Show more -> Keep anyway**.
- **Windows SmartScreen blue dialog**: Click **More info -> Run anyway**.
- **Windows 11 Smart App Control gray dialog**: Right-click the installer -> **Properties** -> check **Unblock** at the bottom; if Smart App Control is enforced system-wide and still blocks unsigned open-source apps, disable it under **Windows Security -> App & browser control -> Smart App Control**.

Verify against `SHA256SUMS.txt` on the [V1.4.2 Release page](https://github.com/Yourkaikai/Melos/releases/tag/V1.4.2):

```powershell
Get-FileHash .\Melos-Setup-V1.4.2.exe -Algorithm SHA256
# Expected (GitHub Releases V1.4.2): 5a702d404d0a52b92c833f502c80c3fa4452a7b2ba741b3e1ad749b3dc0f5bc1
```

</details>

<details>
<summary><b>System Requirements &amp; Quick FAQ</b></summary>

- **Requirements**: 64-bit Windows 11 or Windows 10 1809 (build 17763) or later. Only Focus Mode requires Microsoft Edge WebView2 Runtime ([Microsoft download](https://developer.microsoft.com/microsoft-edge/webview2/#download)).
- **NetEase is playing but Melos only shows its idle icon?** Play or skip to another track, then click the idle icon or right-click the Melos tray icon and choose **Can't find track?**. The connection guide distinguishes playback without a track title, an empty media-session title, and blocked sources. Click **Reconnect** after making changes.
  - **Verified settings path in NetEase Windows 3.1.41 / 3.1.44:** *Settings → System → Enable SMTC* (below the main-window close options), not General or Shortcuts.
  - **No toggle in NetEase 3.0.0?** We checked build 3.0.0.201446: the System section does not have this toggle. Without usable Windows media metadata, Melos can only fall back to a recognizable `Track - Artist` main-window caption. That mode does not supply a seekable timeline. If Melos still shows the idle icon, use the [official NetEase Windows download page](https://music.163.com/#/download) to upgrade to a version with the toggle. Full support for 3.0.0 is not guaranteed.
  - **Full player and Focus Mode:** Once Melos shows a track, click the taskbar artwork or title to open the full card, then choose Focus Mode there. While idle, the icon opens troubleshooting instead.
- **QQ / Kugou lyrics stuck on line 1 ("No timeline")?**: Upgrade both Melos to V1.4 and the player to its latest desktop build (Kugou requires **20.1+ standard desktop**, not Concept or mini mode); never launch music players "As Administrator".
- **Capsule too narrow or shifting?**: Set width to **Fixed width** in Settings to drag the width slider, disable *Avoid taskbar icons*, or switch to **Dynamic Island / Desktop Music Card**.
- **Bilingual lyrics & timing offset?**: The horizontal taskbar capsule stays single-line due to taskbar height; switch to **Dynamic Island** or the **expanded / floating desktop card** with *Two-line lyrics* enabled. Per-track lyric offsets save automatically.
- **`Unknown Hard Error` on launch?**: Press `Win+R`, open `%TEMP%`, delete `.net\AFMediaBar`, check antivirus quarantine, and install the latest Microsoft **VC++ 2015–2022 (x64) Redistributable** on stripped Windows 10 builds.

</details>

## Supported Music Players

> After changing a player's media-control setting, **skip to a new track** and click **Reconnect** in Melos. Avoid launching music players "As Administrator", as elevated processes block standard-privilege volume control and local reads.

| Player | Connection | Setup & Notes | Title | Skip | Seek | Lyrics |
| --- | --- | --- | :---: | :---: | :---: | --- |
| **Spotify** | Windows SMTC | Settings -> Display -> enable *Show desktop overlay when using media keys*. | ✅ | ✅ | ✅ | Online synced |
| **Apple Music (Windows)** | Windows SMTC | Microsoft Store app works out of the box; V1.3 fixes clock-drift lyric lag, pause/resume stalls, and adds Favorites. | ✅ | ✅ | ✅ | Online synced |
| **YouTube Music (PWA / Desktop)** | Windows SMTC (first-class) | Auto-detected; strips `- YouTube` / `Official MV` / `- Topic` noise, supports Favorites and manual source selection. | ✅ | ✅ | ✅ | Online synced |
| **Chrome / Edge / Firefox / Brave / Arc** | Windows SMTC | Auto-follows when no desktop player is active; click **Follow browser** when a desktop player is paused. Check `chrome://flags/#hardware-media-key-handling` if silent. | ✅ | ✅ | ✅ | Online synced (cleaned) |
| **NetEase Cloud Music** | Windows SMTC (preferred) / caption fallback | Enable SMTC under Settings → System in 3.1.41 / 3.1.44. Title-only fallback requires a recognizable track caption. For 3.0.0, see troubleshooting above. | ✅ | With SMTC | With SMTC | Online synced |
| **QQ Music** | Windows SMTC | Settings -> General / Hotkeys -> enable *System Media Controls (SMTC)*; QR Favorites, 4-state repeat, and seek. | ✅ | ✅ | ✅ | QQ / Online synced |
| **Kugou Music** | Windows SMTC + desktop bridge | Windows **20.1+ standard desktop** (not Concept/mini mode); supports skip, Favorites, and 5 repeat modes; progress bar is view-only. | ✅ | ✅ | View-only | Kugou / Online synced |
| **Kuwo Music** | Windows SMTC + desktop bridge | Full V1.3 support for playback controls, repeat modes, and Favorites. | ✅ | ✅ | ✅ | Kuwo / Online synced |
| **Soda Music** | Windows SMTC + background bridge | Auto-syncs on playback with background controls and Favorites; prioritizes Soda lyrics. | ✅ | ✅ | ✅ | Soda / Online synced |
| **Bodian Music** | Native desktop adapter (no SMTC) | Works in normal, minimized, and tray-hidden states without stealing focus (keep default media hotkeys enabled); progress bar is view-only. | ✅ | ✅ | View-only | QQ / Online synced |
| **foobar2000** | Built-in SMTC + DUI bar / `foo_beefweb` | Plugin-free transport + Default UI status-bar timeline & lyric sync; install official `foo_beefweb` (`127.0.0.1:8880`) for full timeline, absolute seek, repeat/shuffle sync, artwork, and tray-minimized support. | ✅ | ✅ | View-only / `foo_beefweb` ✅ | Online matched |
| **LX Music (`lx-music-desktop`)** | SMTC / Official OpenAPI | Installer supports SMTC; portable builds or native LX lyrics can enable Settings -> Open API (port `23330`) and reconnect. | ✅ | ✅ | ✅ | LX / Online synced |
| **AIMP** | Official Remote SDK | **No plugin required** (supports official AIMP 5.40 Remote API shared-memory layout). | ✅ | ✅ | ✅ | Online matched |
| **AnyListen / MusicBee / Salt / PotPlayer / VLC** | Windows SMTC / plugin SMTC | Keep SMTC / media-key integration enabled (MusicBee uses `mb_MediaControl`); strips filename extensions automatically. | ✅ | ✅ | ✅ | Online matched |

Uninstall via Windows Installed Apps, or exit and delete the folder for portable builds. Settings and cache live in `%LOCALAPPDATA%\AFMediaBar`. Open **Settings -> About & updates -> Check for updates** inside Melos to upgrade seamlessly, or run the latest `Setup` installer over older versions to preserve all settings. Report issues on [GitHub Issues](https://github.com/Yourkaikai/Melos/issues).

## How It Works

```mermaid
flowchart LR
    A[Media apps] -->|GSMTC / Official local APIs| B[Melos]
    C[Windows Core Audio] -->|Devices, volume, loopback| B
    D[Windows taskbar] -->|4-edge placement & auto-hide| B
    B --> E[Standalone WPF taskbar child window / desktop card]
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

Use the site's **Support Melos** dialog or the in-app **Support** page to support Melos. Upstream creator AmorFate accepts contributions on [Afdian](https://ifdian.net/a/amorfate).
