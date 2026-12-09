# Artwork stream lifetime control

QA only: this is a loader-level WPF experiment, not a memory figure for the complete resident application. No network artwork, user settings, renderer configuration, cache limit, WIC options or decode-size policy is changed.

## Reproduce

On native Windows x64 with .NET Desktop Runtime / SDK 10 and PowerShell 7, use separate disposable checkouts of this branch and stock 1c2a1b4689dc63c4f9fde5924b20c535921fc425. Choose a temporary results folder outside both worktrees:

~~~powershell
& .\candidate\qa\artwork-stream-lifetime\Invoke-ArtworkStreamProbe.ps1 -Stock .\stock -Candidate .\candidate -Results "$env:TEMP\melos-artwork-ab"
~~~

The copy of the independent harness under the stock checkout is intentional. Both binaries link the respective real product assembly; the wrapper prints their hashes and checkout refs. Pass `-ControlOnly` to confirm the old retention/eviction controls without building the patch. The harness generates four deterministic large images once (two PNG including alpha, two JPEG quality 94, with square, tall and wide aspect ratios). It reads the same files and encoded dimensions in each build. A small alpha PNG verifies no upscaling.

- **Visual identity**: 17 exact signatures compare decoded dimensions and DPI, native format and bytes, canonical BGRA and production square crop, at caps 64/256/512, for the real WinRT-buffered path, and for the small image. The frozen source remains cloneable, and cache-hit identity, size replacement, true LRU eviction, active-only trim, cancellation and corrupt-input fallback are checked.
- **Reachability**: run separately from memory measurements. While all four cache entries are alive, the old build should still root all four original arrays, and the candidate should not. Both must preserve the active decoded bitmap after trim and allow the images and inputs to die after clearing. The stock WinRT path also reports observed expandable buffer capacity. No memory reading in this mode is a product footprint result.
- **Private bytes**: 1, 10 and 60 seconds after the fourth cover loads, produce exact PrivateMemorySize64 for each build along with warm-baseline deltas, ordinary collection counts, weak witnesses and workload validation. Fresh processes on the same runner alternate which build runs first between quiet and matched repeat reads. The repeat scenario reads a cached synthetic cover every 3s and deliberately models a comparatively large-image workload; ordinary music providers sometimes supply much smaller images. This mode never forces GC or trims the working set. Retained capacity, source reachability and OS committed private bytes are different quantities. The post-timeline cache trim sample is immediate; it is not a delayed remeasurement after a full-app idle policy.

Interpret matched private byte results alongside runtime and GC counters; a null or negative observation is possible because GC can keep reclaimed segments committed. An exact image equality on these fixtures says nothing about remote playback providers, proprietary codecs, 4K WebView performance or the physical GPU. No install, real player or production release is needed.
