# Isolated taskbar freeze evidence probe (QA only)

This is a stand-alone proof, **not a Melos production patch**, an Explorer fault injector, or evidence that BUG-001 was fixed. The Melos app, installer, release, M0, and the separate BUG-002 branch are untouched.

## What gets measured

- No recording by default. The factory returns no probe without exact process-local `MELOS_TASKBAR_FREEZE_DIAG=1`; it starts no background service. The tests opt in on their isolated process only. This switch in an installed Melos binary does nothing.
- The owning WPF thread publishes immutable stage markers for a fixed enum (dock/undock SetParent, visibility commit, AppBar query, region commit). The poll driver queues one asynchronous heartbeat and can publish its first 2,500 ms overdue observation into a one-slot in-memory mailbox before any consumer or other work. The threshold is measured since queueing a heartbeat, not exact beginning of a freeze.
- No filesystem writer, memory sampler, WCT/process opening, network, window titles, media text, user content, raw handles or Explorer calls. The permitted sample fields are the probe's own PID and **managed** UI/sampler thread IDs, stage labels and intervals. Managed thread IDs are not Win32 TIDs for WCT.
- A slow reader keeps the first unread record; no growing queue. Rejected posts are not counted as UI hangs. A later driver should target 500 ms polls; if more than 2 seconds elapse between polls the experiment drops that observation, favoring no warning over confusing driver starvation/sleep with an unresponsive UI. A late callback cannot acknowledge a replacement heartbeat. Stopping prevents new evidence, although a poll already at the queue call may finish posting a harmless acknowledgement. The adopter must keep output away from the independent driver and obtain separate approval before using native TIDs/WCT or persisting data.
- The integration fixture uses a real WPF Dispatcher on an owned STA thread, virtual monotonic time, and a bounded test-owned gate. It creates or shows no application window and uses no external player. It proves delivery and ordering of bounded evidence; it does **not** reproduce an Explorer hang or imply event/IO availability if Windows suspends the entire process.

Run on disposable Windows with the repository SDK:

```powershell
dotnet test ./experiments/qa/taskbar-freeze-diagnostics/TaskbarFreezeProbe.Tests.csproj -c Release --logger "console;verbosity=detailed"
```

## Where to look later, not a diagnosis

At baseline `1c2a1b4` / V1.4.2:
- In [TaskbarWindow.xaml.cs](../../../src/AFMediaBar/Views/Windows/TaskbarWindow.xaml.cs), startup and reattachment go through `SetupWindow`/`UpdatePosition` to `DockWindow`. `DetachFromTaskbar` calls `UndockWindow`. The ordinary visibility path probes the parent and still sets WPF `Visibility` synchronously. A probe is not evidence the parent remains responsive.
- In [TaskbarDockService.cs](../../../src/AFMediaBar/Classes/Services/Taskbar/TaskbarDockService.cs), consider the actual `SetParent`, `SHAppBarMessage` and `SetWindowRgn` boundaries. Track them separately instead of attributing any watchdog gap to a known API.
- Existing [UiFreezeWatchdog.cs](../../../src/AFMediaBar/Classes/Services/Diagnostics/UiFreezeWatchdog.cs) samples process counters before calling its log writer; the experiment instead deposits the minimal stage record before any consumer. A healthy Melos heartbeat while Explorer is stuck is also a possible outcome.

## Reproduction decision gate

No Windows 11 21H2 x64 client has been established for this run. [The GH x64 Windows images](https://github.com/actions/runner-images) are Server; the Windows 11 hosted label is ARM. [Current Microsoft downloads](https://www.microsoft.com/software-download/windows11) are not evidence of access to a matching historic test guest. The probe does not buy/provision a lab, use other hardware or seek unofficial OS images.

In an authorized disposable Windows 11 **21H2**, build **22000.x**, **x64 client** guest, record the exact build/revision, Melos hash, player version, taskbar/seconds configuration and transparent-tool version. Keep the Windows settings, taskbar clock seconds preference, display/DPI, music source and public test track fixed. Use normal playback through MusicPlayer2 at baseline, locally, without personal accounts. No deliberate Explorer hang/restart, forced virtual desktop switching, or mouse storm during the timed run.

| Cell | Melos | TranslucentTB |
| --- | --- | --- |
| 1 | off | off |
| 2 | off | on |
| 3 | on | off |
| 4 | on | on |

Use fresh equivalent snapshots, vary order, repeat each cell, and continue steady playback for **at least 35–45 minutes** per run unless the unforced issue occurs sooner. Use separate observations for the native Start/menu/taskbar/tray and Melos. Record when last known healthy and first observed hung, which surface still works, and keep the native player activity as a separate observation. Do not infer the exact onset if it was unattended. If a causal follow-up later varies seconds or virtual desktops, change one factor and do not replace the baseline. If a hang occurs, in that lab only, capture timestamped built-in wait-chain results for the matching tasks/threads with explicit approval; do not imply that a WM_NULL result, the last phase, or this fixture proves AB-BA. Avoid dumps or raw logs with personal content. A negative cell is useful comparison, not a universal fix.
