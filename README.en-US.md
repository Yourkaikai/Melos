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
    <a href="COPYING"><img src="https://img.shields.io/badge/license-GPL--3.0--or--later-3F3F46?style=flat-square" alt="GPL-3.0-or-later"></a>
    <a href="https://github.com/Yourkaikai/Melos/stargazers"><img src="https://img.shields.io/github/stars/Yourkaikai/Melos?style=flat-square&color=18181B" alt="Stars"></a>
    <a href="https://github.com/Yourkaikai/Melos/releases"><img src="https://img.shields.io/github/downloads/Yourkaikai/Melos/total?style=flat-square&label=Downloads&color=27272A" alt="Downloads"></a>
  </p>

  <p>
    <a href="README.md">简体中文</a> · <b>English</b>
    <br>
    <a href="https://yourkaikai.github.io/Melos/#download"><b>Website Download</b></a> ·
    <a href="https://github.com/Yourkaikai/Melos/releases/download/V2.0.30/Melos-Setup-V2.0.30.exe"><b>Direct Installer (V2.0.30)</b></a> ·
    <a href="https://github.com/Yourkaikai/Melos/releases/tag/V2.0.30">Releases</a> ·
    <a href="RELEASE_NOTES.md">Release notes</a> ·
    <a href="CHANGELOG.en-US.md">Changelog</a> ·
    <a href="https://github.com/Yourkaikai/Melos/issues">Issues &amp; Feedback</a>
  </p>

  <img src="website/public/assets/site-share.jpg" alt="Melos Windows taskbar music companion and album color-field preview" width="880">

</div>

## Download Melos V2.0.30

| Channel | Recommended File | Notes |
| --- | --- | --- |
| **GitHub Direct (Recommended)** | [Download `Melos-Setup-V2.0.30.exe`](https://github.com/Yourkaikai/Melos/releases/download/V2.0.30/Melos-Setup-V2.0.30.exe) (123.4 MiB) | Per-user install by default, one-click updates in the app |
| **Portable ZIP** | [Download `Melos-V2.0.30-win-x64.zip`](https://github.com/Yourkaikai/Melos/releases/download/V2.0.30/Melos-V2.0.30-win-x64.zip) (146.7 MiB) | Extract the whole archive and run `AFMediaBar.exe`. By default it shares settings with the installed app for the same Windows user. |
| **China mirror (CNB)** | [Installer](https://cnb.cool/Yourkaikai/Melos/-/releases/download/V2.0.30/Melos-Setup-V2.0.30.exe) · [Portable ZIP](https://cnb.cool/Yourkaikai/Melos/-/releases/download/V2.0.30/Melos-V2.0.30-win-x64.zip) | No sign-in required. Same SHA-256 as the GitHub files. |
| **Mainland China mirror** | [Quark Drive (no passcode)](https://pan.quark.cn/s/2d22fe9c3d2a) | Use GitHub if `Melos-Setup-V2.0.30.exe` is missing from the folder. |
| **Interactive Website** | [yourkaikai.github.io/Melos](https://yourkaikai.github.io/Melos/#download) | Interactive preview & download hub |

> [!CAUTION]
> **Do not click the green `Code -> Download ZIP` button or download `Source code` archives** — those contain developer source code, not a runnable Windows installer.

> [!IMPORTANT]
> **Trying the portable ZIP?** Both copies share settings. Quit Melos from the tray before switching copies. Opening a second copy brings up the existing window. **Start when signing in** keeps the registered path until you enable it in another copy.

> [!TIP]
> **Already installed Melos?** Open **Settings → About & updates → Check for updates**. You can also check the [latest GitHub release](https://github.com/Yourkaikai/Melos/releases/latest).

---

## V1.3 Live Interface Showcase

<div align="center">
  <img src="docs/assets/showcase_v13.jpg" alt="Melos V1.3 expanded 3D cylinder lyric player, frameless live shader Focus Mode, and floating Desktop Music Card" width="880">
</div>

Windows 11 centers your taskbar icons and leaves the far left empty; dual-monitor setups often leave a spare display dark while working or gaming. Melos renders natively in a standalone WPF process with **zero Explorer injection**:

- **Always-inline taskbar capsule**: Rotating vinyl art, word-by-word lyrics, live spectrum, and always-visible playback controls adapt automatically to centered/left-aligned Win11, Win10, and 4-edge taskbars.
- **Expanded 3D optical lyric drum**: Click the capsule to open an album-tinted player (**Color Field**, **Caustics**, and **Aurora** anti-banding materials) with a curved 3D lyric drum.
- **Standalone Desktop Music Card (New in V1.3)** can be dragged between monitors and remembers its position. The pin keeps the card on top.
- **Optical water-ripple volume**: Scroll over the capsule to adjust the active player's volume smoothly; hold `Shift + Scroll` to skip tracks.
- **Frameless Focus Mode**: **29 live backgrounds** (Blue smoke, Fluted glass, Borealis, Lagoon Caustics, and more) in a borderless window or fullscreen on your chosen display.
- **Featherweight footprint**: ~**8.5 MB** private working set (~0% CPU) at steady idle; **zero WebView2 processes** until Focus Mode is opened, auto-suspending on minimize/sleep and reclaiming memory immediately on close.

## Features

| Category | Capabilities |
| --- | --- |
| **Media controls** | Always-inline previous, play/pause, next, seeking, repeat/shuffle sync, source switching, and return-to-auto-follow |
| **Live lyrics** | Word-by-word lyrics in taskbar and expanded views, customizable source priority, per-track timing offsets, and bilingual translations |
| **4-edge & smart layout** | Auto-docks Start on centered Win11 and End beside the tray on left-aligned Win11/Win10 or vertical taskbars; fixed-width slider, icon avoidance, drag placement, and 48px cover-only sidebars |
| **Display surfaces** | Taskbar capsule, 3D expanded panel and **Standalone Desktop Music Card**, with support for translucent taskbars |
| **Focus mode** | Frameless fusion window or fullscreen synced lyrics & controls, **29 live backgrounds**, and multi-display picker |
| **Game mode** | Right-click the capsule or tray icon to turn it on. In Fullscreen capsule settings, choose Even when paused or a 4-second track alert. For one lyric line or the full capsule, enable Mouse controls to pause, skip, or scroll over the capsule to adjust music volume in 2% steps. |
| **Audio output** | Scroll-over-capsule per-app volume, mixer, output device switcher, and spatial audio settings |
| **Player favorites** | Supported players include NetEase Cloud Music, QQ Music, Apple Music, Kugou, Kuwo and Soda Music. Spotify favorites require the desktop app, authorization and PC binding. See the table below. |

## 3-Step Quick Start

1. **Install**: Run **`Melos-Setup-V2.0.30.exe`**. Melos includes .NET 10 and installs for the current user by default without administrator rights. Installing for all users requires administrator rights. If Visual C++ is missing, Microsoft's installer may ask for permission separately.
2. **Play a song** in one of the supported players listed below. Ordinary browser tabs do not take over the capsule automatically.
3. **No song title?** Right-click the Melos tray icon and choose **Switch media source**. If a player is listed with a troubleshooting message, select that entry. Otherwise, choose **Can't see song title? Connection guide**. Follow the steps for your player, then select **Done, reconnect now**.

**Local lyrics**　Choose a folder in Settings → Lyrics → Lyrics sources. Name files like `Artist - Title.lrc`. If your audio files contain lyrics, enable **Prefer embedded lyrics**. Melos checks matching audio files in the selected folder before looking for LRC files. If you previously picked a specific lyric source for a track, switch it back to automatic matching.

**Changing drives**　Updates use your current folder by default. Starting with V2.0.23, select **Change location** after the download finishes. For earlier versions, run the new installer manually. Choose a folder, follow the prompt to uninstall the old copy in Windows Settings, then return to Setup. Preferences and cache files stay in your user profile.

<details>
<summary><b>How do I check my download?</b></summary>

The **V2.0.30 Windows installer is unsigned**. Open PowerShell in the download folder. Compare the result of this command with the matching entry in `SHA256SUMS.txt` on the [V2.0.30 release page](https://github.com/Yourkaikai/Melos/releases/tag/V2.0.30).

```powershell
Get-FileHash .\Melos-Setup-V2.0.30.exe -Algorithm SHA256
# 930283f8b00dd734ba654b48bce1e9344f1a2ccbc6cb1af891913e60f42073e2
```

A matching checksum confirms that the file contents agree. If the values differ or Windows blocks the installer, stop the installation, leave Windows protection enabled and report the filename and warning to the project.

</details>

<details>
<summary><b>System Requirements &amp; Quick FAQ</b></summary>

- **Requirements**: 64-bit Windows 11 or Windows 10 1809 (build 17763) or later. Only Focus Mode requires Microsoft Edge WebView2 Runtime ([Microsoft download](https://developer.microsoft.com/microsoft-edge/webview2/#download)).
- **Offline installation and updates**: The setup wizard tries to download and install missing Microsoft Visual C++ (x64) or WebView2 components. Melos installation continues if a download fails. Silent updates skip both components. If Melos won't start, rerun Setup while online.
- **Melos exits right away and leaves no tray icon?** Search Windows Settings for “Check for updates”, install available system updates, restart your PC and try again. Keep Windows protection on. If Melos exits before it can write a log, include your Windows version, Melos version and the time you tried to start it in your report.
- **NetEase Cloud Music not detected / window popping up?**: Enable *Settings -> System -> Enable SMTC* in v3.x and skip a track; V1.4 fully fixes NetEase 3.1.44 multi-artist SMTC merge and silent background seeking without popping up the main window.
- **QQ Music or Kugou lyrics stuck?** Update Melos and the desktop player. Use the standard Kugou desktop app 20.1 or later and run both apps without elevation.
- **Capsule too narrow or changing width?** Choose **Fixed width** in **Settings → Capsule & cards** and adjust the slider. If the taskbar is crowded, try the floating desktop card.
- **How do I see bilingual lyrics? Are timing offsets saved?** In **Settings → Lyrics**, set **Lyric language** to bilingual and turn on **Two-line lyrics**. The capsule will show a translation on the second line when available. Focus mode has a separate translation setting. Timing offsets are saved per track.
- **`Unknown Hard Error` on launch?**: Press `Win+R`, open `%TEMP%`, delete `.net\AFMediaBar`, check antivirus quarantine, and install the latest Microsoft **VC++ 2015–2022 (x64) Redistributable** on stripped Windows 10 builds.

</details>

## Supported Music Players

Since V2.0 you can enable **Allow web browsers & other players** under **Settings → Media & alerts**, then select the browser manually under **Switch media source**. This option is off by default. Ordinary tabs never take over automatically.

> After changing a player's media-control setting, **skip to a new track** and click **Reconnect** in Melos. Avoid launching music players "As Administrator", as elevated processes block standard-privilege volume control and local reads.

| Player | Connection | Setup & Notes | Title | Skip | Seek | Lyrics |
| --- | --- | --- | :---: | :---: | :---: | --- |
| **Spotify** | Windows SMTC | Enable *Show desktop overlay when using media keys* under *Settings → Display* if available. For favorites, use the desktop app, authorize a Premium account under **Media & alerts → Spotify Connect** in Melos and choose **Bind this PC**. | ✅ | ✅ | ✅ | Online synced |
| **Apple Music (Windows)** | Windows SMTC | Microsoft Store app works out of the box; V1.3 fixes clock-drift lyric lag, pause/resume stalls, and adds Favorites. | ✅ | ✅ | ✅ | Online synced |
| **iTunes (classic Windows app, preview)** | Windows media controls or the iTunes desktop interface | Start a song in iTunes. If it only shows podcasts and audiobooks, use Apple Music. Repeat and shuffle depend on the active playlist. | ✅ | ✅ | Seekable tracks with a timeline | Online matching |
| **YouTube Music (PWA / Desktop)** | Windows SMTC (first-class) | Auto-detected; strips `- YouTube` / `Official MV` / `- Topic` noise, supports Favorites and manual source selection. | ✅ | ✅ | ✅ | Online synced |
| **NetEase Cloud Music** | Windows SMTC (preferred) / caption fallback | In v3.x: Settings -> System -> check *Enable SMTC* and skip tracks. Silent SMTC transport + local Favorites & QR login. | ✅ | With SMTC | With SMTC | Online synced |
| **QQ Music** | Windows SMTC | Settings -> General -> Notifications -> enable *Show System Media Transport Controls (SMTC)*; QR Favorites, 4-state repeat, and seek. | ✅ | ✅ | ✅ | QQ / Online synced |
| **Kugou Music** | Windows SMTC + desktop bridge | Use the **20.1+ standard Windows desktop app** outside mini mode. Supports skipping, favorites and five playback modes. | ✅ | ✅ | When SMTC allows seeking or Melos can detect the progress slider | Kugou / Online synced |
| **Kuwo Music** | Windows SMTC + desktop bridge | Keep Kuwo visible and unminimized for favorites. The desktop bridge does not switch playback modes. | ✅ | ✅ | When the player exposes a seekable timeline | Online matching |
| **Soda Music** | Windows SMTC + background bridge | Without SMTC, you can skip tracks and, when playback state is available, play or pause. | ✅ | ✅ | With SMTC seek support | Soda / Online synced |
| **Bodian Music** | Native desktop adapter (no SMTC) | Works in normal, minimized, and tray-hidden states without stealing focus (keep default media hotkeys enabled); progress bar is view-only. | ✅ | ✅ | View-only | QQ / Online synced |
| **foobar2000** | Built-in SMTC + DUI bar / `foo_beefweb` | Plugin-free transport + Default UI status-bar timeline & lyric sync; install official `foo_beefweb` (`127.0.0.1:8880`) for full timeline, absolute seek, repeat/shuffle sync, artwork, and tray-minimized support. | ✅ | ✅ | View-only / `foo_beefweb` ✅ | Online matched |
| **LX Music (`lx-music-desktop`)** | SMTC / Official OpenAPI | Installer supports SMTC; portable builds or native LX lyrics can enable Settings -> Open API (port `23330`) and reconnect. | ✅ | ✅ | ✅ | LX / Online synced |
| **MyPlayerGO** | Windows media session | Play music with track information. Video sessions are excluded from automatic lyrics. | Session dependent | Session dependent | Session dependent | Online matching |
| **AIMP** | Official Remote SDK | **No plugin required** (supports official AIMP 5.40 Remote API shared-memory layout). | ✅ | ✅ | ✅ | Online matched |
| **AnyListen / MusicBee / Salt** | Windows SMTC / plugin SMTC | Keep SMTC / media-key integration enabled (MusicBee uses `mb_MediaControl`); strips filename extensions automatically. | ✅ | ✅ | ✅ | Online matched |

Remove the installed app from **Installed apps** in Windows. For a portable copy, exit Melos and delete its extracted folder. To update that copy, extract a new ZIP or run the installer. Both editions share settings and cache in `%LOCALAPPDATA%\AFMediaBar` by default. Report problems on [GitHub Issues](https://github.com/Yourkaikai/Melos/issues).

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

- Opening **Settings → Supporters** fetches the [public list of aliases](docs/SUPPORTERS.md) from the Melos site or GitHub. Searches and draft requests stay on your device. To be credited, send the draft to the author privately.
- When components are missing, you can uncheck the online installation option in Setup. It only runs completed downloads with a trusted signature from Microsoft Corporation. Some features may remain unavailable until you run Setup again while online.
- **Settings → Lyrics → Choose lyrics** uses only enabled sources and the same song metadata as automatic matching. Up to 64 selections are kept locally as a recording fingerprint, source and entry ID. Selections contain no lyric text. Entries without a stable ID apply only to the current playback. Choose **Use automatic** to clear the current selection.

- **China mirror** downloads the file through CNB and its distribution network. They receive your IP address and the file path. The website cannot read a file saved by your browser. You can check its SHA-256 against the release.
- **Fast download** contacts third-party mirrors only when clicked (`v4.gh-proxy.org`, `cdn.gh-proxy.org`, `gh-proxy.com`). They receive your IP address, the public GitHub URL and the requested byte ranges. Requests omit credentials and the referring page. The browser checks the full SHA-256 before saving. You can resume in the same tab after a pause or interruption. Refreshing, closing or cancelling discards unfinished data.
- Melos reads playback state and controls volume locally. It has no ads, telemetry or analytics.
- After you choose **Download update**, Melos reuses a valid local installer when possible. Otherwise it may sample up to four sources in parallel, including third-party accelerators. They receive your IP address and the public installer URL. Melos reads up to 512 KiB per source and continues on the selected connection. It fetches the manifest only from official sources and verifies the full installer against its SHA-256 before installation.
- Automatic update checks and online lyric sources are on by default. You can disable both in Settings. If none of the three GitHub endpoints supplies a valid update manifest, Melos tries its own CNB repository. The service receives your IP address, the file path and your Melos version. Update checks do not send listening history. Lyric lookups may send track titles, artists, albums, durations or track IDs to providers. To stop automatic online lyric lookups, turn off every online lyric source. Hiding lyrics in the capsule alone still allows lookups.
- For missing or low-resolution covers, Melos may automatically query QQ Music or NetEase Cloud Music. Artwork lookup works independently of lyric sources and has no separate switch.
- Favorites depend on the player and account access. NetEase can use local state from the desktop app or a QR sign-in. For QQ Music, sign in to the matching account by QR code or cookie. If Spotify Connect has no bundled client ID, create a Spotify Web API app, register the redirect URI shown in Settings and enter its client ID before completing OAuth in your browser. Sign-in and syncing contact the relevant music service.
- Melos runs with current-user privileges. Report security issues privately via [SECURITY.md](SECURITY.md).

### Code signing policy

The V2.0.30 Windows installer is unsigned. For details about the signing program, see [SignPath.io](https://signpath.io/) and the [SignPath Foundation](https://signpath.org/).

- **Team roles**:
  - **Authors**: [Yourkaikai](https://github.com/Yourkaikai)
  - **Reviewers**: [Yourkaikai](https://github.com/Yourkaikai)
  - **Approvers**: [Yourkaikai](https://github.com/Yourkaikai)
- **Privacy policy** — By default, Melos checks for updates and may request lyrics and cover art online. Account sign-in and syncing contact the relevant music service. See **Privacy and Security** above for the available controls.

## Building from Source

Use the [V2.0.30 source package](https://github.com/Yourkaikai/Melos/releases/download/V2.0.30/Melos-V2.0.30-source.zip) to build and test the desktop app. For work on the website, download the [full repository](https://github.com/Yourkaikai/Melos/archive/refs/tags/V2.0.30.zip).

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

Melos is maintained by Yourkaikai under [GPL-3.0-or-later](COPYING). Third-party code retains its original notices and licenses.

- [MIT notice for included code](LICENSE)
- FluentFlyout components under GPL-3.0-or-later. [FluentFlyout](https://github.com/unchihugo/FluentFlyout)
- GradFlow shaders by Meer Bahadin under MIT License. [GradFlow](https://github.com/meerbahadin/gradflow) · [GradFlow license notice](src/AFMediaBar/Resources/Shaders/GradFlow-LICENSE.txt)

## Sponsorship

Use the site's **Support Melos** dialog or the in-app **Support** page to support Melos.
