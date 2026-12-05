# Melos

<div align="center">

  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="src/AFMediaBar/Assets/icon_white.png">
    <img src="src/AFMediaBar/Assets/icon_dark.png" alt="Melos record and sleeve mark" width="140" height="140">
  </picture>

  <h3>Leave desktop space for the songs that stay.</h3>

  <p>
    Free, open-source music and live lyrics companion for the Windows 10 / 11 taskbar — zero ads, zero telemetry, zero Explorer injection.
  </p>

  <p>
    <a href="README.md">简体中文</a> · English
    <br>
    <a href="https://yourkaikai.github.io/Melos/#download"><b>Download V1.0 (Website)</b></a> ·
    <a href="https://github.com/Yourkaikai/Melos/releases/tag/V1.0">GitHub Releases</a> ·
    <a href="RELEASE_NOTES.md">Release notes</a> ·
    <a href="CHANGELOG.en-US.md">Changelog</a> ·
    <a href="https://github.com/Yourkaikai/Melos/issues">Issues &amp; Feedback</a>
  </p>

  <img src="website/public/assets/site-share.jpg" alt="Melos Windows taskbar music companion and album color-field preview" width="840">

</div>

## Overview

Windows 11 centers your taskbar icons and leaves the far left empty. When gaming or working across two monitors, the second screen often sits blank too.

Melos is a free, open-source music companion for the Windows taskbar. It reads Windows Global System Media Transport Controls (GSMTC) sessions and puts artwork, title, artist, progress, and word-by-word live lyrics on the far left of your taskbar. Hover to control playback or scroll to adjust volume with an optical water wave, open the album-colored expanded player, or send Focus mode to a second display in one click.

Melos runs as its own process and hosts its WPF media bar in a taskbar child window with zero Explorer injection. Spotify, Apple Music, NetEase Cloud Music, QQ Music, Kugou Music, Soda Music, and browsers must publish a Windows media session. Some players require enabling system media controls or media keys first. Play/pause, skipping, seeking, shuffle, and repeat depend on the active player's capabilities.

## Features

| Category | Capabilities |
| --- | --- |
| Media | Previous, play/pause, next, seeking, and source switching |
| Live lyrics | Word-by-word lyrics in the taskbar and expanded player, with source preferences, per-track timing adjustments, and optional translations |
| Taskbar layout | Avoids icons and system areas, progressively collapses in tight spaces, and can attach to the taskbar on a selected display |
| Expanded player | Rotating vinyl, cover-derived colors, caustics, aurora, and reeded glass |
| Focus mode | A separate window for synced lyrics and playback controls, with 28 live shader stages and one-click second-display placement |
| Audio output | Hover-scroll optical water volume, per-app volume view, one-click default output switching, and spatial audio settings |
| At a glance | Quick launch, spectrum, system metrics, and track change notifications |
| Player favorites | QQ Music and NetEase Cloud Music support account favorites. Spotify-specific controls and favorites require a working Spotify authorization configuration |

Kugou Music for Windows 20.1 supports play, pause, skipping, a read-only timeline, and five playback modes in Melos: sequential, repeat all, shuffle, repeat one, and play one then stop.

## How It Works

```mermaid
flowchart LR
    A[Media apps] -->|GSMTC sessions| B[Melos]
    C[Windows Core Audio] -->|Devices, volume, loopback| B
    D[Windows taskbar] -->|Position and auto-hide state| B
    B --> E[WPF taskbar child window]
```

Melos uses public Windows APIs to read playback and audio information. Its WPF process renders the taskbar interface.

## Installation

- **Requirements**: x64 Windows 11 or Windows 10 1809 (build 17763) or later. Microsoft's .NET 10 support for Windows 10 is limited to LTSC and Enterprise editions in their support lifecycle. Both the installer and portable ZIP **bundle the self-contained .NET 10 runtime** (installer ~122.0 MiB / 127.9 MB, portable ~145.8 MiB / 152.9 MB), with no separate framework install needed. [Microsoft .NET platform support](https://learn.microsoft.com/en-us/dotnet/core/install/windows#supported-versions)
- **Focus mode**: Uses Microsoft Edge WebView2 Runtime (pre-installed on Windows 11). Install it from Microsoft if missing on stripped Windows 10 builds. [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/#download)

Get the V1.0 files from the [Melos download page](https://yourkaikai.github.io/Melos/#download) or [GitHub Releases](https://github.com/Yourkaikai/Melos/releases/tag/V1.0). Verify integrity with `SHA256SUMS.txt` from the same release:

1. **Installer (Recommended)**: Run `Melos-Setup-V1.0.exe` (122.0 MiB / 127.9 MB). Installs per-user by default (no UAC elevation required) with a choice of install path and optional desktop shortcut.
2. **Portable**: Extract `Melos-V1.0-win-x64.zip` (145.8 MiB / 152.9 MB) and run `AFMediaBar.exe`. Keep the `Assets` folder beside it.
3. **Source**: Download `Melos-V1.0-source.zip` (77.8 MiB / 81.6 MB) from the same page.

```powershell
Get-FileHash .\Melos-Setup-V1.0.exe -Algorithm SHA256
# Expected: 4c5829a299596165d4c649d119a673c7ffaaf26b01b1b85021de23f47e8d6d46
```

> **Windows SmartScreen note**: Melos is an independent open-source app without a paid code-signing certificate yet. If Windows shows an unknown publisher prompt on first launch, click **More info -> Run anyway** after checking the SHA-256 hash above.

### 60-Second Quick Start

1. **Play a song first**: While idle, Melos leaves only a subtle note icon in the taskbar. Start playing in any music app and the capsule appears on the far left of your taskbar.
2. **Quick gestures**: Hover and scroll over the capsule for optical water volume; click the capsule to expand the player; click the Focus button to move synced lyrics onto a second display.
3. **If your track does not appear, check system media controls in your player**:
   - **Spotify**: Settings -> Display -> enable *Show desktop overlay when using media keys*
   - **NetEase Cloud Music**: Settings -> Shortcuts / General -> enable *System Media Controls (SMTC)*
   - **QQ Music**: Settings -> General / Hotkeys -> enable *System Media Controls*
   - **Chrome / Edge**: Enabled by default for web media playback
   - After updating player settings, right-click the Melos tray icon and choose **Reconnect player**.

Remove the installed build through Windows Installed Apps. To remove the portable build, quit Melos and delete its extracted directory. Settings and cache are stored in `%LOCALAPPDATA%\AFMediaBar`. Check for updates in Settings. Found a bug or have a feature request? Open an issue on [GitHub Issues](https://github.com/Yourkaikai/Melos/issues).

## Privacy and Security

- Media data, system metrics, and volume controls are handled locally. Melos contains no advertising, telemetry, or analytics.
- When online lyric sources are enabled, Melos uses the title, artist, album, or duration to look up lyrics. Sources can be reordered or disabled in Settings.
- Account favorites and other platform-specific controls depend on the player's interfaces and account access. NetEase uses the desktop sign-in, and QQ Music requires the same account as its desktop app.
- Melos runs with the current user's rights and uses public Windows APIs. Report security issues privately as described in [SECURITY.md](SECURITY.md).

## Building from Source

You need Windows, the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), and PowerShell. Run these commands from the source root.

```powershell
dotnet restore .\src\AFMediaBar.slnx
dotnet build .\src\AFMediaBar.slnx -c Release --no-restore
dotnet test .\src\AFMediaBar.slnx -c Release --no-build
dotnet run --project .\src\AFMediaBar\AFMediaBar.csproj
```

Use the following command to publish the self-contained application and its assets.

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

Read [CONTRIBUTING.md](CONTRIBUTING.md) before submitting changes. Bug reports should include the Windows version, the Melos version, the media player, and exact reproduction steps. Product changes are recorded in the [changelog](CHANGELOG.en-US.md).

## License and Credits

Melos is maintained by Yourkaikai and distributed under [GPL-3.0-or-later](COPYING). The following upstream projects and their contributors made Melos possible. Bundled third-party components retain their existing notices and licenses.

- AF Media Bar was started by AmorFate and is available under the [MIT License](LICENSE). [Upstream repository](https://github.com/Fervent-Tempo/AF-Media-Bar) · [Upstream contributors](docs/contributors.json)
- Window, taskbar, and artwork code includes components from FluentFlyout under GPL-3.0-or-later. [FluentFlyout](https://github.com/unchihugo/FluentFlyout)
- Caustics, aurora, and other materials use Meer Bahadin's MIT-licensed GradFlow. [GradFlow](https://github.com/meerbahadin/gradflow) · [GradFlow license notice](src/AFMediaBar/Resources/Shaders/GradFlow-LICENSE.txt)

## Sponsorship

Use the site's **Support Melos** panel to support Melos. The upstream creator AmorFate accepts contributions on [Afdian](https://ifdian.net/a/amorfate).
