# M0: can a hidden listener recover after the shell changes?

This is a test-only, freestanding Windows experiment. It neither replaces Melos's taskbar integration nor changes any installer, updater, persisted setting, or release. Everything here runs without a music player or access to another application's process. It does not establish that Melos survives a real Explorer restart.

## Run

From the repository root, on a Windows machine with CMake and a C++17 toolchain:

```powershell
cmake -S experiments/m0/taskbar-recovery -B build-m0-taskbar -A x64
cmake --build build-m0-taskbar --config Release
ctest --test-dir build-m0-taskbar -C Release --repeat until-fail:3 --output-on-failure -V
```

On Linux/macOS omit `-A x64`: only the portable recovery and geometry suite is built; such a run is **not** native notification evidence.

## What the probes measure

1. **Real Win32 routing; synthetic sender.** A test process creates a fresh noninteractive desktop with a random name and attaches only a fresh thread to it. It checks the desktop's name, enumerates only this desktop to ensure the hidden top-level listener is present and that all enumerated top-level windows belong to this process, and never switches the input desktop. Only then does it broadcast the actual registered `TaskbarCreated` message on the private desktop. A hidden, unowned `WS_POPUP` window must receive all three notifications; a message-only window must receive zero. Both queues are fenced; a subsequent direct post to the message-only window must reach it, proving it was alive. A denied private-desktop setup or missing fence fails the test; there is no fallback broadcast on the original desktop. Real Explorer is neither used nor restarted. Do not replace the private desktop with a broadcast from the normal desktop.
2. **Deterministic recovery adapter.** A bare broadcast triggers verification, not blind registration. Repeated notifications coalesce; a simulated binding that still exists is not added again; a missing binding or new incarnation is restored. Bounded retry delays are 100/250/500/1,000ms; after five failed probes there is no endless timer. A later signal can retry after a five-second cooldown, or an independently confirmed new target can invalidate immediately. Invalidated or duplicate completions cannot update current state. The shell/registration adapter is an in-memory fixture, not a claim of Explorer integration. Real target identity and registration validity must still be verified; a window handle by itself is not a generation identifier.
3. **Physical-coordinate placement fixtures.** Work areas are tested individually (never an enclosing virtual-desktop rectangle). A reachable title strip allows a partially off-screen but draggable window to stay; slivers, unreachable title bars, removed displays, and oversized cards are recovered. The tests include negative origins, 96/144/192 DPI, a staggered-display gap, and extreme coordinates. Example: monitors `(0,0)-(1920,1080)` and `(1920,-800)-(3840,280)` do **not** contain a saved card at `(2100,450)-(2470,700)`; the fixture returns `(2100,30)-(2470,280)`. Actual WPF DIPs, per-monitor DPI events, real display topology, and production window placement are not exercised. The product adapter would need to convert to/from physical coordinates consistently and verify the post-move grab area.

## What remains before a production or release claim

On a disposable Windows 10 **client** VM and a Windows 11 **client** VM, install the candidate, record its version and OS build, and manually verify: start/restart Explorer using the normal UI, wait until the tray and taskbar reappear, check the single icon and each shell host, open and close its menu and confirm it still responds, and repeat. Check two actual monitors at 100/150/200%, a staggered layout, removing a monitor with an open card, and sleeping/waking; record each monitor, DPI, actual card rectangle and timing. Check duplicate events do not multiply registrations, threads or timers; capture process counters over at least 35 minutes and actual playback. Only pass what was observed. This harness does not call Explorer APIs, perform UI injection, use a remote hook, manipulate the user's live desktop, or publish anything.

References: [Microsoft: desktops and message boundaries](https://learn.microsoft.com/en-us/windows/win32/winstation/desktops), [message-only windows](https://learn.microsoft.com/en-us/windows/win32/winmsg/window-features#message-only-windows), [taskbar creation notification](https://learn.microsoft.com/en-us/windows/win32/shell/taskbar#taskbar-creation-notification).
