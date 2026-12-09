# Melos V2 precursor spike: actual native footprint

This folder is an isolated development probe, not app code. GitHub-hosted Windows only; no binaries are uploaded, no build is shipped, and no personal Windows machine or real media profile is used.

It builds a C++20 x64 DLL and genuinely executes a C# NativeAOT x64 executable. It exercises an owned Win32 HWND (with real paint, an offscreen pixel check of just that window, a rounded region and one synthetic click to its own message handler), an explicit blittable C ABI, and a native Windows SDK `GlobalSystemMediaTransportControlsSessionManager` read. Nothing intercepts Explorer, other apps' windows, or media-control commands. Reports only disclose counts/status, never track text. An empty media list is valid proof of the read call, not proof of a third-party player. The lifetime of all callback state is bounded to the synchronous native call; rejected callbacks do not escape the ABI and still release the window.

Inspect both the exact executed PE sizes and their real import lists. Separate PDBs, SDK files and Windows DLLs are not installer payload sizes. Do not use this to infer performance, battery or memory use on physical consumer machines. The DirectWrite extension exercises a generated two-layer COLRv0/CPAL font by enumerating its color glyph runs and counting two concrete rendered colors in a private 128 x 128 bitmap. A monochrome fixture is a required negative control. Both font test inputs are generated locally in CI, not installed, not uploaded, and not counted in the two-file runtime size. This is not real glyph data, fallback coverage, GPU rendering, or a playback benchmark. A test-only separate native MediaPlayer fixture can publish a uniquely identified synthetic playing session with a 5/75-second timeline. It is not included in the runtime size, does not play audio, and does not establish real-player integration, command, or event coverage.

- [NativeAOT](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/)
- [GSMTC public API](https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssessionmanager)

- [DirectWrite color font rendering](https://learn.microsoft.com/en-us/windows/win32/directwrite/color-fonts)
