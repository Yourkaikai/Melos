# V2 Spike 1 / isolated owned-window DComp proof

On a disposable GitHub Windows desktop, one test process creates a synthetic host and a separate process owns a rounded capsule on its own message-pump thread. Both use a real Windows DirectComposition target powered by D3D11 WARP / Direct2D. The capsule is positioned against the bottom of the synthetic host, not the actual taskbar. There is no GDI drawing fallback.

Evidence is an actual DWM/Desktop readback of only the synthetic host bounds. The test checks an inside pixel, a clipped capsule corner, the capsule bottom stripe flush against the host, and the adjacent outside host color. It saves a PNG only if the entire bounded crop lies within the expected synthetic colors and their blends. There is no broad screenshot or synthetic pixel substitution.

The host performs repeated real direct-composition submissions within one short callback without pumping messages. The test proves the host stops answering its own message while the capsule still receives six messages and commits a color change. The original owner is then closed with ordinary WM_CLOSE and a new synthetic PID is created; the same capsule handle realigns to the new owned host. Both processes have normal expiry timers. Nothing touches or kills Explorer, creates global hooks, or force terminates any process.

No proof of the real shell, spacing/DPI across monitors, actual taskbar rounded-corner input or transparency, compatibility with any game/anti-cheat, GPU performance, or older Windows builds. Only synthetic PNG/text get uploaded; no compiled artifacts are distributed.

- [DirectComposition owned HWND target](https://learn.microsoft.com/en-us/windows/win32/api/dcomp/nf-dcomp-idcompositiondesktopdevice-createtargetforhwnd)
- [Drawing a real composition surface](https://learn.microsoft.com/en-us/windows/win32/api/dcomp/nf-dcomp-idcompositionsurface-begindraw)
