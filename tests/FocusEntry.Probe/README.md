# Focus entry A/B (experiment only)

Same Focus HTML, scripts, lyrics canvas, WebView2, presentation preferences and target monitor in both arms. The only intervention is before the optional card bitmap capture/layered flight window. This is **not** a native renderer, process split, deployment or measurement of total application memory.

## Reproduce on a disposable Windows desktop
1. Check out this draft branch/commit. Use a test Windows profile with WebView2, .NET 10, a visible unlocked session and Windows animations on (don't change someone else's accessibility settings). Run the commands below from the repo root. No installer, admin or real player is required.
2. `dotnet build .\tests\FocusEntry.Probe\FocusEntry.Probe.csproj -c Release`
3. PowerShell (four independent processes, A/B/B/A, 2 opens in each):

   ```powershell
   $dll = Resolve-Path '.\tests\FocusEntry.Probe\bin\Release\net10.0-windows10.0.17763.0\FocusEntry.Probe.dll'
   $old = $env:WEBVIEW2_USER_DATA_FOLDER
   try {
     foreach ($arm in 'flight','direct','direct','flight') {
       $env:WEBVIEW2_USER_DATA_FOLDER = Join-Path $env:TEMP ('melos-focus-' + [guid]::NewGuid().ToString('N'))
       dotnet $dll $arm
       Write-Host "exit=$LASTEXITCODE (0=verified; 3=inconclusive; 1=error)"
     }
   } finally { $env:WEBVIEW2_USER_DATA_FOLDER = $old }
   ```

   Only temporary test browser profiles are created; remove those test profiles after closing the probe. No app setting needs toggling. The probe uses a real WPF source card and Focus stage; it deliberately does not enumerate players. It checks the same sample lyric via the built-in preview and a nonempty rendered canvas, repeat activation without a second window, transient/persistent source behavior, the normal page close command and unchanged app appearance/presentation preferences.
4. The branch's GitHub-hosted-only runner temporarily exercises **both** native Windows animation states (never high contrast) and restores its nonpersistent setting in a verified finally block. In the disabled case both arms must honor the original fallback; in the enabled case the runner requires real flight frames in A and in a separate stock/unset process, and no flight in B. The actual HWND bounds, WPF DPI, browser viewport/DPR and lyric canvas sizes must agree across enabled arms. No production path is forced by the probe. The manual commands above read existing desktop settings; use `off` for an additional stock/unset run.

   For the actual app: exit any already-running Melos instance on the **test** desktop. Start this build in a PowerShell with `$env:MELOS_FOCUS_ENTRY_COMPARE='flight'` or `'direct'`. Use **the same card's Focus button** (the tray shortcut already opens directly). Unset this process variable and restart to restore stock behavior. Only exact lowercase values are recognized. The accessibility, missing-source, invalid-bounds/target and existing-window paths stay in charge. Look for `FocusEntryCompare` when app logging is enabled; a fallback is not an animated baseline.
5. Each `FOCUS_SAMPLE` is one observation. `visibleMs` is entry call → overlay gone and initialized live page detected; `lyricMs` includes driving the sample and checking text/pixels. `readyCpuMs` and `hostPrivate…Bytes` cover only the probe's process at those points, **not** Chromium children, GPU work, peak memory or whole-app steady state. No hard timing gate. The two opens have different cache/source lifetimes; compare matching ordinals only. Hosted results do not establish physical GPU/DPI/refresh-rate performance or identical screenshots.
