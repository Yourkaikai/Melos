using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Services.Lyrics;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace AFMediaBar.Classes.Services;

// Reconstruct a report from known tokens. Never export arbitrary message text,
// media titles, account identifiers, filenames, paths, PIDs or exception details.
internal static class SupportDiagnostics
{
    private static readonly Regex Entry = new(
        @"^(?<time>[0-9]{4}-[0-9]{2}-[0-9]{2} [0-9]{2}:[0-9]{2}:[0-9]{2})\.[0-9]{3} \[(?:INF|WRN|ERR)\] \[(?<tag>App|Watchdog|PanelOpen|QQSeek|Transport|Artwork|Perf|Prune|iTunes|Audio|LyricsLookup|Taskbar|Spotify)\] (?<body>.+)\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex DockBlock = new(
        @"\ADock reorder blocked: sameBand=(True|False) visible=(True|False) safe=(True|False) awaiting=(True|False)(?: band=([0-9]{1,2}) trayTop=(True|False) childTop=(True|False))?\.\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex DockReturn = new(
        @"\ADock band: (returned|returnedInMelos) ms=([0-9]{1,5})\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex DockHide = new(
        @"\ADock hide: (flyoutHide|flyoutCloak|foregroundHide|foregroundCloak) ms=([0-9]{1,5}) checkMs=([0-9]{1,5}) band=([0-9]{1,2})\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex DockMenu = new(
        @"\ADock menu: band=([0-9]{1,2}) hit=(Unknown|Capsule|Tray|Other) preview=(InPlace|Shown|Original|NoSpace|Unavailable|Hidden)\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex DockSurface = new(
        @"\ADock surface: (waiting|check|retry) band=([0-9]{1,2}) ms=([0-9]{1,5}) cycles=([0-9]{1,3}) order=(True|False) clip=(True|False) hit=(Unknown|Capsule|Tray|Other)(?: fg=(Unknown|Tray|Desktop|Melos|Shell|Other) trayTop=(True|False) childTop=(True|False))?\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Detail = new(
        @"\b(?:(?:elapsed|queueMs|dispatchMs|layoutMs|ageMs|waitMs|showMs|maxFps)=[0-9]{1,8}(?:ms|Hz)?|(?:cached|down|up|paused|visible|minimized|completed|battery|saver|rdp|retried)=(?:True|False)|(?:tier|prune)=(?:None|Idle|DisplayOff|Suspended|Minimal|Efficiency|Balanced|High)|lastPanel=(?:ClickQueued|ResumeFromIdle|CheckClickHost|ClickHostRejected|ProbePreparedIndependent|ProbePreparedChild|PreparedHostRejected|AwaitFirstFrame|FirstFrame|MotionResumed|ShownWithoutActivation|Closed|IdlePruned)|route=(?:smtc|netease-smtc|spotify-ambiguous|spotify-connect|spotify-smtc|selected-smtc|apple-smtc|qq-client|provider)|stage [0-9]|[0-9]{1,8} ms)\b",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    // Export only known scopes, never the raw operation supplied by a caller.
    private static readonly Regex Operation = new(
        @", (operation=(?:Capsule\.(?:DropDpi|Move|StartFocus)|Focus\.(?:Capture|Launch|Open)|Media\.(?:PlaybackInfo|Timeline)|Panel\.(?:Activate|Audio|Template|Snapshot|Settings|Cleanup|Close|ClosePreview|Closing|Create|Diagnostics|Entrance|Favorite|FirstFrame|IdlePrune|Layout|Position|Prepare|ResumeMotion|Show)|Taskbar\.(?:Decoration|LyricHighlight|Marquee|Pointer|Preview|PreviewShow|Region|Spectrum|Surface)|Tray\.Icon))(?:, lastPanel=|\))",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Memory = new(
        @"WorkSet ([0-9]+(?:[.,][0-9]+)?) MB / Private ([0-9]+(?:[.,][0-9]+)?) MB / GC ([0-9]+(?:[.,][0-9]+)?) MB / 句柄 handles ([0-9]+) / 线程 threads ([0-9]+)",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static string MemoryFields(string body)
    {
        var samples = Memory.Matches(body).Take(2).Where(m => m.Length <= 116 &&
            m.Groups.Cast<Group>().Skip(1).All(value => value.Length <= 9));
        return string.Join(" → ", samples.Select(m =>
            $"WS={m.Groups[1].Value} private={m.Groups[2].Value} GC={m.Groups[3].Value} MiB handles={m.Groups[4].Value} threads={m.Groups[5].Value}"));
    }

    internal static string Create(AppLogService log, string preference, string level)
    {
        var hw = HardwarePerformanceTierPolicy.CurrentCapabilities;
        var power = HardwarePerformanceTierPolicy.CurrentPowerProfile;
        var budget = HardwarePerformanceTierPolicy.CurrentBudget;
        var version = typeof(SupportDiagnostics).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0];
        var now = DateTime.Now;
        var text = new StringBuilder();
        text.AppendLine($"Melos {version} | Windows {Environment.OSVersion.Version} | {now:yyyy-MM-dd HH:mm:ss}");
        text.AppendLine("Taskbar independent=True");
        var vendor = hw.VendorId switch { 0x10DE => "NVIDIA", 0x1002 => "AMD", 0x8086 => "Intel", _ => "other" };
        text.AppendLine($"GPU {vendor} {hw.DedicatedVramMiB:F0} MiB | WPF {hw.WpfRenderTier} | software={hw.IsSoftwareRendering || hw.IsSoftwareAdapter} | WPF SoftwareOnly={hw.IsSoftwareRendering}");
        text.AppendLine($"RAM {hw.TotalRamGiB:F1} GiB | CPU x{hw.LogicalCoreCount} | battery={power.IsOnBattery} saver={power.IsBatterySaverActive} rdp={power.IsRemoteSession}");
        text.AppendLine($"{preference} → {budget.Tier} | target={DisplayRefreshRatePolicy.CurrentDesiredFrameRate} Hz | cap={budget.MaxAnimationFrameRateHz} Hz | prune={level}");
        using var process = Process.GetCurrentProcess();
        text.AppendLine($"Melos private={process.PrivateMemorySize64 / 1048576} MiB handles={process.HandleCount} threads={process.Threads.Count}");
        foreach (var player in new[] { "QQMusic", "cloudmusic", "Spotify", "AppleMusic", "iTunes" })
        {
            var status = PlayerVersion(player);
            if (status is not null) text.AppendLine($"{player} {status}");
        }

        var events = RecentEvents(log.SnapshotForDiagnostics(), now);
        text.AppendLine($"--- {events.Length} events / last 24 h ---");
        foreach (var item in events) text.AppendLine(item);
        return text.ToString().TrimEnd();
    }

    private static string? PlayerVersion(string name)
    {
        try
        {
            var clients = Process.GetProcessesByName(name);
            try
            {
                foreach (var client in clients)
                {
                    try
                    {
                        var path = AudioProcessInfoService.QueryImagePath((uint)client.Id);
                        if ((path is not null ? FileVersionInfo.GetVersionInfo(path) : client.MainModule?.FileVersionInfo) is { } v)
                            return $"{v.FileMajorPart}.{v.FileMinorPart}.{v.FileBuildPart}.{v.FilePrivatePart}";
                    }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException or System.IO.IOException or UnauthorizedAccessException) { }
                }
                return clients.Length == 0 ? null : "running";
            }
            finally { foreach (var client in clients) client.Dispose(); }
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    internal static string[] RecentEvents(IEnumerable<string> lines, DateTime now)
    {
        var records = new List<(string Kind, string Text)>();
        foreach (var line in lines)
        {
            if (line.Length > 2048) continue;
            var match = Entry.Match(line);
            if (!match.Success || !DateTime.TryParseExact(match.Groups["time"].Value, "yyyy-MM-dd HH:mm:ss",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) || time > now || now - time > TimeSpan.FromDays(1)) continue;
            var tag = match.Groups["tag"].Value;
            var body = match.Groups["body"].Value;
            if (tag == "Taskbar")
            {
                if (body == "Dock reorder recovered.")
                    records.Add(("dock.recovered", $"{time:MM-dd HH:mm:ss}  dock.recovered"));
                else if (body is "Dock band: held" or "Dock band: returned" or "Dock band: returnedInMelos")
                {
                    var stage = body["Dock band: ".Length..];
                    records.Add(("dock.band", $"{time:MM-dd HH:mm:ss}  dock.band  stage={stage}"));
                }
                else if (DockReturn.Match(body) is { Success: true } returned)
                    records.Add(("dock.band", $"{time:MM-dd HH:mm:ss}  dock.band  stage={returned.Groups[1].Value} ms={returned.Groups[2].Value}"));
                else if (DockHide.Match(body) is { Success: true } hidden)
                {
                    var f = hidden.Groups;
                    records.Add(("dock.hide", $"{time:MM-dd HH:mm:ss}  dock.hide  signal={f[1].Value} " +
                        $"ms={f[2].Value} checkMs={f[3].Value} band={f[4].Value}"));
                }
                else if (body is "Dock frame: StartPress" or "Dock frame: Reserved" or "Dock frame: Prepared"
                    or "Dock frame: Create" or "Dock frame: CreateDenied"
                    or "Dock frame: InitialBounds" or "Dock frame: Paint" or "Dock frame: PaintBounds"
                    or "Dock frame: Uncovered" or "Dock frame: Show" or "Dock frame: DisplayBounds")
                {
                    var stage = body["Dock frame: ".Length..];
                    records.Add((stage == "StartPress" ? "dock.press" : "dock.frameStage",
                        $"{time:MM-dd HH:mm:ss}  dock.frame  stage={stage}"));
                }
                else if (body is "Dock frame: Shown" or "Dock frame: Hidden" or "Dock frame: Failed"
                    or "Dock frame: Timeout" or "Dock frame: Exited")
                {
                    var stage = body["Dock frame: ".Length..];
                    var group = stage is "Shown" or "Hidden" ? "dock.frame" : "dock.frameFault";
                    records.Add((group, $"{time:MM-dd HH:mm:ss}  dock.frame  stage={stage}"));
                }
                else if (DockMenu.Match(body) is { Success: true } menu)
                {
                    // BUG-1451: short menu openings must not consume the return or fault history.
                    var f = menu.Groups;
                    records.Add(("dock.menu", $"{time:MM-dd HH:mm:ss}  dock.menu  band={f[1].Value} hit={f[2].Value} preview={f[3].Value}"));
                }
                else if (DockSurface.Match(body) is { Success: true } surface)
                {
                    var f = surface.Groups;
                    // A later successful check cannot evict the evidence of a failed return.
                    string surfaceGroup = f[1].Value == "waiting" ? "dock.wait" :
                        f[5].Value == "False" || f[6].Value == "False" || f[7].Value == "Tray" ? "dock.fault" : "dock.surface";
                    string context = f[8].Success ? $" fg={f[8].Value} trayTop={f[9].Value} childTop={f[10].Value}" : "";
                    records.Add((surfaceGroup, $"{time:MM-dd HH:mm:ss}  dock.surface  stage={f[1].Value} " +
                        $"band={f[2].Value} ms={f[3].Value} cycles={f[4].Value} order={f[5].Value} clip={f[6].Value} hit={f[7].Value}{context}"));
                }
                else if (body is "Dock recheck: order" or "Dock recheck: region" or "Dock recheck: visibility" or "Dock recheck: controls" or "Dock recheck: hit")
                {
                    var stage = body["Dock recheck: ".Length..];
                    records.Add(("dock.pending", $"{time:MM-dd HH:mm:ss}  dock.pending  stage={stage}"));
                }
                else if (body == "Occupancy: controls unavailable")
                    records.Add(("dock.controlsUnavailable", $"{time:MM-dd HH:mm:ss}  dock.controlsUnavailable"));
                else if (body == "Occupancy: no controls")
                    records.Add(("dock.noControls", $"{time:MM-dd HH:mm:ss}  dock.noControls"));
                else if (body == "Occupancy: tray order unavailable")
                    records.Add(("dock.probeUnavailable", $"{time:MM-dd HH:mm:ss}  dock.probeUnavailable"));
                else if (body == "Occupancy: tray order recovered")
                    records.Add(("dock.probeRecovered", $"{time:MM-dd HH:mm:ss}  dock.probeRecovered"));
                else if (DockBlock.Match(body) is { Success: true } blocked)
                {
                    var flags = blocked.Groups;
                    string context = flags[5].Success ? $" band={flags[5].Value} trayTop={flags[6].Value} childTop={flags[7].Value}" : "";
                    records.Add(("dock.blocked", $"{time:MM-dd HH:mm:ss}  dock.blocked  sameBand={flags[1].Value} " +
                        $"visible={flags[2].Value} safe={flags[3].Value} awaiting={flags[4].Value}{context}"));
                }
                continue;
            }
            if (tag == "LyricsLookup")
            {
                int split = body.IndexOf(' ');
                if (split > 0 && body[..split] is "auto" or "manual" &&
                    LyricsLookupDiagnostics.IsSafeReport(body[(split + 1)..]))
                {
                    var lookup = "lyrics." + body[..split];
                    records.Add((lookup, $"{time:MM-dd HH:mm:ss}  {lookup}  {body[(split + 1)..]}"));
                }
                continue;
            }
            if (tag == "Spotify")
            {
                if (SpotifyAuthDiagnostics.TryFormatSafeReport(body, out var authReport))
                    records.Add(("spotify.auth", $"{time:MM-dd HH:mm:ss}  spotify.auth  {authReport}"));
                continue;
            }
            string? kind = tag switch
            {
                "App" when body.Contains("session start: Melos ", StringComparison.Ordinal) => "session.start",
                "Watchdog" when body.Contains("UI thread unresponsive", StringComparison.Ordinal) => "ui.stall",
                "Watchdog" when body.Contains("UI thread recovered", StringComparison.Ordinal) => "ui.recovered",
                "Prune" when body.Contains("panel idle expired", StringComparison.Ordinal) =>
                    body.Contains("深度 deep", StringComparison.Ordinal) ? "panel.idle.deep" : "panel.idle.gentle",
                "Prune" when body.Contains("panel closed", StringComparison.Ordinal) => "panel.closed",
                "Prune" when body.Contains("display-off prune L2", StringComparison.Ordinal) => "display.off",
            "Prune" when body.Contains("suspend prune L3", StringComparison.Ordinal) => "suspend.enter",
            "Prune" when body.Contains("idle prune L1", StringComparison.Ordinal) => "idle.enter",
                "Prune" when body.Contains("back to normal operation", StringComparison.Ordinal) => "idle.resume",
                "Perf" when body.Contains("graphics changed", StringComparison.Ordinal) => "gpu.change",
                "Perf" when body.Contains("power profile changed", StringComparison.Ordinal) => "power.change",
                "PanelOpen" when body.StartsWith("blocked ", StringComparison.Ordinal) => "panel.blocked",
                "PanelOpen" when body.StartsWith("prepared host rejected ", StringComparison.Ordinal) => "panel.preparedBlocked",
                "PanelOpen" when body.StartsWith("slow ", StringComparison.Ordinal) => "panel.slow",
                "QQSeek" when body.StartsWith("Window ", StringComparison.Ordinal) => "qq.window",
                "QQSeek" when body.StartsWith("Click ", StringComparison.Ordinal) => "qq.click",
                "QQSeek" when body.StartsWith("Unconfirmed: layout changed", StringComparison.Ordinal) => "qq.layoutChanged",
                "QQSeek" when body.StartsWith("Unconfirmed: footer unavailable (footer lookup expired)", StringComparison.Ordinal) ||
                    body.StartsWith("Unconfirmed: footer unavailable (seek layout expired)", StringComparison.Ordinal) => "qq.layoutTimeout",
                "QQSeek" when body.StartsWith("Unconfirmed: footer unavailable", StringComparison.Ordinal) => "qq.sliderUnavailable",
                "QQSeek" when body.StartsWith("Unconfirmed: no matching readback", StringComparison.Ordinal) => "qq.noMovementProof",
                "QQSeek" when body.StartsWith("Unconfirmed: window unresponsive", StringComparison.Ordinal) => "qq.windowBusy",
                "QQSeek" when body.StartsWith("Unconfirmed: previous footer lookup busy", StringComparison.Ordinal) ||
                    body.StartsWith("Unconfirmed: cancelled hover", StringComparison.Ordinal) => "qq.lookupBusy",
                "QQSeek" when body.StartsWith("Unconfirmed: incomplete pointer", StringComparison.Ordinal) => "qq.incompleteClick",
                "QQSeek" when body.StartsWith("Unconfirmed:", StringComparison.Ordinal) => "qq.unconfirmed",
                "Transport" when body.StartsWith("QQ seek ", StringComparison.Ordinal) =>
                    body.Contains("native=True", StringComparison.Ordinal) ? "qq.nativeConfirmed" : "qq.nativeNotConfirmed",
                "Transport" when body.StartsWith("NetEase seek ", StringComparison.Ordinal) =>
                    body.Contains("native=Verified", StringComparison.Ordinal) ? "netease.verified" : "netease.unverified",
                "Transport" when body.Contains("NetEase background transport busy", StringComparison.Ordinal) => "netease.busy",
                "Transport" when body.StartsWith("Spotify ", StringComparison.Ordinal) && body.Contains("interrupted route=", StringComparison.Ordinal) => "spotify.interrupted",
                "Transport" when body.Contains(" completed=", StringComparison.Ordinal) =>
                    body.Contains("spotify", StringComparison.OrdinalIgnoreCase) ? "spotify.control" :
                    body.Contains("netease", StringComparison.OrdinalIgnoreCase) || body.Contains("cloudmusic", StringComparison.OrdinalIgnoreCase) ? "netease.control" : "player.control",
                "Audio" when body is "read.Devices.timeout" or "read.Devices.unavailable" or "read.Devices.defaultOnly" or
                    "read.Volume.timeout" or "read.Volume.unavailable" => body,
                "iTunes" when body is "itunes.connected" or "itunes.noTrack" or "itunes.accessDenied" or
                    "itunes.notRegistered" or "itunes.typeLibraryMissing" or "itunes.busy" or "itunes.readFailed" or "itunes.connectFailed" or
                    "itunes.timeout" => body,
                "Artwork" when body is "netease.verify.requested" or "netease.verify.deferred" or
                "netease.verify.matched" or "netease.verify.stale" or "browser.verify.requested" or
                "browser.verify.deferred" or "browser.verify.matched" or "browser.verify.stale" => body,
            "Artwork" when body == "apple.verify.requested" => "apple.verify.requested",
                "Artwork" when body == "apple.verify.deferred" => "apple.verify.deferred",
                "Artwork" when body == "apple.verify.matched" => "apple.verify.matched",
                "Artwork" when body == "apple.verify.stale" => "apple.verify.stale",
                _ => null
            };
            if (kind is null) continue;
            var fields = string.Join(" ", Detail.Matches(body).Take(10).Select(m => m.Value));
            if (kind == "ui.stall" && Operation.Match(body) is { Success: true } operation)
                fields += " " + operation.Groups[1].Value;
            if (tag is "Prune" or "Watchdog") fields = (fields + " " + MemoryFields(body)).Trim();
            records.Add((kind, $"{time:MM-dd HH:mm:ss}  {kind}  {fields}".TrimEnd()));
        }
        // A burst of successful transport commands should not evict the last stall.
        return records.Select((item, index) => (item.Kind, item.Text, index))
            .GroupBy(item => item.Kind).SelectMany(group => group.TakeLast(4))
            .OrderBy(item => item.index).Select(item => item.Text).ToArray();
    }
}
