# Melos

<div align="center">

  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="src/AFMediaBar/Assets/icon_white.png">
    <img src="src/AFMediaBar/Assets/icon_dark.png" alt="Melos record and sleeve mark" width="160" height="160">
  </picture>

  <p>Read live lyrics, control playback and volume, switch audio outputs, and see system metrics from the Windows taskbar.</p>

  <p>
    <a href="README.md">简体中文</a> · English
    <br>
    <a href="https://yourkaikai.github.io/Melos/#download">Install V1.00</a> · <a href="RELEASE_NOTES.md">Release notes</a> · <a href="CHANGELOG.en-US.md">Changelog</a>
  </p>

</div>

## Overview

Melos is a music companion for the Windows taskbar. It reads Windows Global System Media Transport Controls (GSMTC) sessions and puts artwork, title, artist, progress, and live lyrics in the taskbar. Hover to access playback controls, open the expanded player, or put Focus mode on a separate display.

Melos runs as its own process and hosts its WPF media bar in a taskbar child window. NetEase Cloud Music, QQ Music, Spotify, browsers, and other apps must publish a Windows media session. Some players require enabling system media controls or media keys first. Play/pause, skipping, seeking, shuffle, and repeat depend on the active player's capabilities.

## Features

| Category | Capabilities |
| --- | --- |
| Media | Previous, play/pause, next, seeking, and source switching |
| Live lyrics | Word-by-word lyrics in the taskbar and expanded player, with source preferences, per-track timing adjustments, and optional translations |
| Taskbar layout | Avoids icons and system areas, progressively collapses in tight spaces, and can attach to the taskbar on a selected display |
| Expanded player | Rotating vinyl, cover-derived colors, caustics, aurora, and reeded glass |
| Focus mode | A separate window for timed lyrics and playback controls, with support for a second display |
| Audio output | Adjust volume, see app volume, switch the default output, or access spatial audio settings |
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

- Requires x64 Windows 11 or Windows 10 1809 (build 17763) or later. Microsoft's .NET 10 support for Windows 10 is limited to LTSC and Enterprise editions in their support lifecycle. Both packages bundle the .NET 10 runtime. [Microsoft .NET platform support](https://learn.microsoft.com/en-us/dotnet/core/install/windows#supported-versions)
- Focus mode uses Microsoft Edge WebView2 Runtime. Install it from Microsoft if it is missing. [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/#download)

Get the V1.00 files from the [Melos download page](https://yourkaikai.github.io/Melos/#download). Use `SHA256SUMS.txt` from the same page to verify them.

1. **Installer**. Run `Melos-Setup-V1.00.exe` and choose an install location and scope. Setup creates a Start menu entry and offers a desktop shortcut.
2. **Portable**. Extract `Melos-V1.00-win-x64.zip` and run `AFMediaBar.exe`. Keep the `Assets` folder beside it.
3. **Source**. Download `Melos-V1.00-source.zip` from the same page.

Remove the installed build through Windows Installed Apps. To remove the portable build, quit Melos and delete its extracted directory. Settings and cache are stored in `%LOCALAPPDATA%\AFMediaBar`. Check for updates in Settings.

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
