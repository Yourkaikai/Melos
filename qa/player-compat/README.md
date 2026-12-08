# V1.4.2 Windows player compatibility bench

These tests run only in disposable hosted Windows VMs. They do not modify production source, require a music account, redistribute players, or stand in for client Windows validation. This QA branch starts at the official V1.4.2 tag (`87de4b108e848b898929a6796325bde43242093b`), and the workflow refuses diverging production files.

For each player artifact, inspect `result.json` and the adapter NDJSON. A green workflow is not a blanket compatibility pass: it means the bench completed and recorded what it could and could not observe. An installation, download or probe failure remains a blocking setup error, not a claim of incompatibility.

| Layer | What qualifies |
| --- | --- |
| Install | Official publisher CDN HTTPS and known SHA-256 for foobar2000 2.26.3 x64, AIMP 5.40.2731 x64, or VLC 3.0.23 x64; a signed preinstalled Edge version is recorded separately. |
| Launch | An instance associated with that executable remains up; this alone does not prove media playback. |
| Local playback | At least two advancing reads of the same 110s original offline WAV fixture. VLC may use its own localhost-only RC position interface; Edge uses trusted input then the local HTML audio playhead; others have Windows or Melos timeline evidence. Report path, not speaker sound. |
| Windows GSMTC | Matches both the actual player-specific session ID and synthetic track title, with playback status, controls and relative time; no manually seeded fake player session. |
| Melos tagged media layer | Exact tagged source assembly and real OS sessions; AIMP uses its normal Remote API adapter. Measures selected track, metadata, timeline, and post-command pause/resume/seek/next readback when supported. This runs only the media layer in a WPF dispatcher, not packaged UI; cannot certify visual lyrics/capsule. |
| Packaged release | AIMP cell separately SHA-pins and launches the official portable V1.4.2 ZIP, records file version/startup survival. This is not a combined end-to-end package test. |

The source probe and Melos release receive a disposable per-program outbound deny rule. The media fixture is synthesized, account free, and the browser profile is empty. Files uploaded are text findings only. No online music login, taskbar takeover, subscription, plug-in variant, real lyrics lookup, physical speakers, Windows 10/11 desktop SKU or multi-monitor test is claimed. Session absence in hosted Server must be compared on a normal desktop before concluding a feature is incompatible.

Sources: [V1.4.2](https://github.com/Yourkaikai/Melos/releases/tag/V1.4.2), [release asset digests](https://github.com/Yourkaikai/Melos/releases/expanded_assets/V1.4.2), [foobar2000](https://www.foobar2000.org/windows) and [pinned WinGet installer digest](https://raw.githubusercontent.com/microsoft/winget-pkgs/master/manifests/p/PeterPawlowski/foobar2000/2.26.3/PeterPawlowski.foobar2000.installer.yaml), [AIMP vendor SHA](https://aimp.ru/?do=download&os=desktop), [VideoLAN official distribution](https://download.videolan.org/pub/videolan/vlc/3.0.23/win64/).
