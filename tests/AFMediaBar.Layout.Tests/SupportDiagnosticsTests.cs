using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Credits;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>验证本机诊断及公开署名边界。 / Checks local report and public alias boundaries.</summary>
[TestClass]
public sealed class SupportDiagnosticsTests
{
    private static readonly DateTime Now = new(2026, 12, 19, 12, 0, 0);

    [TestMethod]
    public void Bug1410_PreserveDelayedReturnAndBadHitAcrossHealthyClicksWithoutWindowIdentifiers()
    {
        const string prefix = "2026-12-19 11:00:01.000 [INF] [Taskbar] Dock ";
        const string context = " fg=Desktop trayTop=True childTop=False";
        const string waiting = "surface: waiting band=6 ms=3120 cycles=1 order=False clip=True hit=Tray";
        const string bad = "surface: check band=1 ms=565 cycles=2 order=True clip=True hit=Tray";
        const string good = "surface: check band=1 ms=561 cycles=3 order=True clip=True hit=Capsule";
        const string blocked = "reorder blocked: sameBand=False visible=True safe=True awaiting=False band=1 trayTop=True childTop=False.";
        var lines = new List<string>
        {
            prefix + waiting + context, prefix + "band: returned ms=3603", prefix + bad + context,
            prefix + blocked, prefix + blocked + " window=17", prefix + "band: returned ms=123456",
            prefix + waiting + context.Replace("Desktop", "Private"), prefix + waiting + context + " extra",
            prefix + bad + context + "\nPrivate"
        };
        for (int i = 1; i <= 8; i++)
            lines.Add(prefix.Replace("11:00:01", $"11:00:{i * 6:00}") + good + context);
        var events = SupportDiagnostics.RecentEvents(lines, Now);
        Assert.AreEqual(8, events.Length);
        StringAssert.Contains(events[0], "stage=waiting band=6 ms=3120");
        StringAssert.Contains(events[1], "stage=returned ms=3603");
        StringAssert.Contains(events[2], "hit=Tray fg=Desktop trayTop=True childTop=False");
        StringAssert.Contains(events[3], "awaiting=False band=1 trayTop=True childTop=False");
        Assert.AreEqual(4, events.Count(s => s.Contains("hit=Capsule", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void Bug1410_RepeatedReturnsRetainHitEvidenceWithoutFreeFormData()
    {
        const string prefix = "2026-12-19 11:00:01.000 [INF] [Taskbar] Dock surface: ";
        const string ok = "retry band=1 ms=1134 cycles=2 order=True clip=True hit=Capsule";
        var events = SupportDiagnostics.RecentEvents([
            prefix + "waiting band=6 ms=1200 cycles=0 order=False clip=True hit=Tray",
            prefix + "check band=1 ms=563 cycles=2 order=True clip=False hit=Unknown",
            prefix + ok, prefix + ok + " title=Private", prefix + ok + "\nsecret",
            prefix + ok.Replace("Capsule","Private"), prefix + ok.Replace("1134","12345678")
        ], Now);
        Assert.AreEqual(3,events.Length);
        StringAssert.Contains(events[0],"hit=Tray");
        StringAssert.Contains(events[1],"clip=False");
        Assert.AreEqual("12-19 11:00:01  dock.surface  stage=" + ok, events[2]);
    }

    [TestMethod]
    public void Bug1420_HideReceiptAndFirstBandReadAreDistinctAndBounded()
    {
        const string prefix = "2026-12-19 11:00:01.000 [INF] [Taskbar] Dock hide: ";
        foreach (string kind in new[] { "flyoutHide", "flyoutCloak", "foregroundHide", "foregroundCloak" })
        {
            string body = kind + " ms=1320 checkMs=19 band=6";
            var events = SupportDiagnostics.RecentEvents([prefix + body, prefix + body + " title=Private",
                prefix + body + "\nprivate", prefix + body.Replace(kind, "Unknown"), prefix + body.Replace("1320","132000"),
                prefix + body.Replace("19","190000"), prefix + body + "43"], Now);
            Assert.AreEqual("12-19 11:00:01  dock.hide  signal=" + body, events.Single());
        }
    }

    [TestMethod]
    public void Bug1405_ShellBandDiagnosticsUseOnlyKnownTransitions()
    {
        const string prefix = "2026-12-19 11:00:01.000 [INF] [Taskbar] Dock band: ";
        foreach (var stage in new[] { "held", "returned", "returnedInMelos" })
        {
            var result = SupportDiagnostics.RecentEvents([prefix + stage, prefix + stage + " app=Private",
                prefix + "unknown", prefix + stage + "\nprivate"], Now);
            Assert.AreEqual($"12-19 11:00:01  dock.band  stage={stage}", result.Single());
        }
    }

    [TestMethod]
    public void Bug1401_DockRecoveryStageNeverIncludesWindowOrMediaDetails()
    {
        const string prefix = "2026-12-19 11:00:01.000 [INF] [Taskbar] Dock recheck: ";
        foreach (var stage in new[] { "order", "region", "visibility", "controls" })
        {
            var result = SupportDiagnostics.RecentEvents([prefix + stage, prefix + stage + " title=Private",
                prefix + "unknown", prefix + stage + "\nprivate"], Now);
            Assert.AreEqual($"12-19 11:00:01  dock.pending  stage={stage}", result.Single());
        }
    }

    [TestMethod]
    public void Bug1400_ShellDiagnosticsSeparateMissingAndEmptyControlsWithoutWindowData()
    {
        const string prefix = "2026-12-19 11:00:01.000 [WRN] [Taskbar] Occupancy: ";
        var events = SupportDiagnostics.RecentEvents([
            prefix + "controls unavailable", prefix + "no controls", prefix + "no controls title=Private"
        ], Now);
        CollectionAssert.AreEqual(new[] {
            "12-19 11:00:01  dock.controlsUnavailable", "12-19 11:00:01  dock.noControls"
        }, events);
    }

    [TestMethod]
    public void Bug1397_TrayProbeReportsOnlyKnownOutcomes()
    {
        const string prefix = "2026-12-19 11:00:00.000 [WRN] [Taskbar] Occupancy: tray order ";
        var events = SupportDiagnostics.RecentEvents([
            prefix + "unavailable", prefix + "recovered", prefix + "recovered title=Private"
        ], Now);
        CollectionAssert.AreEqual(new[] {
            "12-19 11:00:00  dock.probeUnavailable", "12-19 11:00:00  dock.probeRecovered"
        }, events);
    }

    [TestMethod]
    public void Bug1396_DockSummaryRebuildsOnlyTheAllowlistedFlags()
    {
        const string prefix = "2026-12-19 11:00:00.000 [INF] [Taskbar] ";
        const string block = "Dock reorder blocked: sameBand=True visible=True safe=True awaiting=False.";
        var events = SupportDiagnostics.RecentEvents([
            prefix + block, prefix + block + " title=Private", prefix + block.Replace("True", "Private"),
            prefix + "Dock reorder recovered.", prefix + "unrelated visible=True", prefix + block + "\nprivate"
        ], Now);
        CollectionAssert.AreEqual(new[] {
            "12-19 11:00:00  dock.blocked  sameBand=True visible=True safe=True awaiting=False",
            "12-19 11:00:00  dock.recovered"
        }, events);
    }

    [TestMethod]
    public void Bug1383_LyricEventsAcceptOnlyKnownSourcesAndOutcomes()
    {
        var events = SupportDiagnostics.RecentEvents([
            "2026-12-19 11:00:00.000 [INF] [LyricsLookup] auto Netease=Dns QQMusic=Timeout",
            "2026-12-19 11:00:01.000 [INF] [LyricsLookup] manual Disabled",
            "2026-12-19 11:00:02.000 [INF] [LyricsLookup] manual NeteaseSearch=AccessDenied LRCLIB=Empty",
            "2026-12-19 11:00:03.000 [INF] [Lyrics] retrieving: title=Private",
            "2026-12-19 11:00:04.000 [INF] [LyricsLookup] manual QQMusic=Timeout title=Private",
            "2026-12-19 11:00:05.000 [INF] [LyricsLookup] manual Unknown=Timeout",
            "2026-12-19 11:00:06.000 [INF] [LyricsLookup] manual QQMusic=123",
            "2026-12-19 11:00:07.000 [INF] [LyricsLookup] auto Netease=Proxy https://private.invalid",
            "2026-12-19 11:00:08.000 [INF] [LyricsLookup] auto Netease=Empty\nprivate"
        ], Now);
        CollectionAssert.AreEqual(new[] {
            "12-19 11:00:00  lyrics.auto  Netease=Dns QQMusic=Timeout",
            "12-19 11:00:01  lyrics.manual  Disabled",
            "12-19 11:00:02  lyrics.manual  NeteaseSearch=AccessDenied LRCLIB=Empty"
        }, events);
    }

    [TestMethod]
    public void Bug688_ExportsOnlyKnownITunesBridgeStates()
    {
        var events = SupportDiagnostics.RecentEvents([
            "2026-12-19 11:00:00.000 [INF] [iTunes] itunes.notRegistered",
            "2026-12-19 11:00:01.000 [INF] [iTunes] itunes.accessDenied",
            "2026-12-19 11:00:02.000 [INF] [iTunes] itunes.connected title=Private",
            "2026-12-19 11:00:03.000 [INF] [iTunes] itunes.unknown",
            "2026-12-19 11:00:04.000 [INF] [iTunes] itunes.connected",
            "2026-12-19 11:00:05.000 [INF] [iTunes] itunes.typeLibraryMissing"
        ], Now);
        CollectionAssert.AreEqual(new[] {
            "12-19 11:00:00  itunes.notRegistered",
            "12-19 11:00:01  itunes.accessDenied",
            "12-19 11:00:04  itunes.connected",
            "12-19 11:00:05  itunes.typeLibraryMissing"
        }, events);
    }

    [TestMethod]
    public void ReportRebuildsKnownFieldsWithoutLeakingLogContents()
    {
        var events = SupportDiagnostics.RecentEvents([
            @"2026-12-19 11:00:00.120 [WRN] [Watchdog] UI thread unresponsive (3400 ms, stage 1, operation=C:\Users\Private, lastPanel=ResumeFromIdle, ageMs=61)",
            "2026-12-19 11:00:01.100 [INF] [Watchdog] UI thread recovered after 4200 ms",
            "2026-12-19 11:00:02.000 [INF] [QQSeek] Click layoutMs=842 cached=False down=True up=True paused=True width=87 origin=13.5 duration=183.25",
            "2026-12-19 11:00:03.000 [INF] [Transport] QQ seek target=40.3 native=True readback=40.4",
            "2026-12-19 11:00:04.000 [INF] [Artwork] apple.verify.deferred",
            "2026-12-19 11:00:05.000 [INF] [PanelOpen] blocked waitMs=600 title=Hidden",
            "2026-12-19 11:00:06.000 [INF] [QQSeek] Unconfirmed: no matching readback for 31.5s song=Hidden",
            "2026-12-19 11:00:07.000 [INF] [Other] Click layoutMs=99",
            "2026-12-19 11:00:08.000 [ERR] [Artwork] apple.verify.matched private",
            "2026-12-19 11:00:09.000 [INF] [App] exception: secret account"
        ], Now);
        CollectionAssert.AreEqual(new[] {
            "12-19 11:00:00  ui.stall  3400 ms stage 1 lastPanel=ResumeFromIdle ageMs=61",
            "12-19 11:00:01  ui.recovered  4200 ms",
            "12-19 11:00:02  qq.click  layoutMs=842 cached=False down=True up=True paused=True",
            "12-19 11:00:03  qq.nativeConfirmed",
            "12-19 11:00:04  apple.verify.deferred",
            "12-19 11:00:05  panel.blocked  waitMs=600",
            "12-19 11:00:06  qq.noMovementProof"
        }, events);
    }

    [TestMethod]
    public void ReportLimitsEachKindAndRejectsFutureOldAndOversizeLines()
    {
        var lines = new List<string> {
            "2026-12-18 11:59:59.000 [INF] [Prune] idle prune L1",
            "2026-12-18 12:00:00.000 [INF] [Prune] back to normal operation",
            "2026-12-19 12:00:01.000 [INF] [Prune] idle prune L1",
            "2026-12-19 11:59:58.000 [INF] [Prune] idle prune L1 " + new string('z', 2048)
        };
        lines.AddRange(Enumerable.Range(0, 10).Select(i =>
            $"2026-12-19 11:20:0{i}.123 [INF] [Transport] Spotify next completed=True route=smtc"));
        var events = SupportDiagnostics.RecentEvents(lines, Now);
        Assert.AreEqual(5, events.Length);
        Assert.AreEqual("12-18 12:00:00  idle.resume", events[0]);
        StringAssert.Contains(events[1], "11:20:06  spotify.control  completed=True route=smtc");
    }

    [TestMethod]
    public void Bug692_AudioReportsDistinguishTheFailedReadWithoutExposingDeviceNames()
    {
        var report = SupportDiagnostics.RecentEvents([
            "2026-12-19 11:20:06.123 [WRN] [Audio] read.Devices.defaultOnly",
            "2026-12-19 11:20:07.123 [WRN] [Audio] read.Volume.timeout",
            "2026-12-19 11:20:08.123 [WRN] [Audio] read.Devices.timeout device=private"
        ], Now);
        Assert.AreEqual(2, report.Length);
        StringAssert.Contains(report[0], "read.Devices.defaultOnly");
        StringAssert.Contains(report[1], "read.Volume.timeout");
    }

    [TestMethod]
    public void Bug689_SpotifyFallbackKeepsTheRouteAndExcludesTrackAndAccountDetails()
    {
        var report = SupportDiagnostics.RecentEvents([
            "2026-12-19 11:20:06.123 [INF] [Transport] play completed=True source=Spotify.exe route=spotify-smtc title=private token=private"
        ], Now);
        Assert.AreEqual(1, report.Length);
        StringAssert.Contains(report[0], "spotify.control  completed=True route=spotify-smtc");
        Assert.IsFalse(report[0].Contains("private", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ReportSeparatesPanelReclaimFromGlobalIdleAndOnlyIncludesNumericCounters()
    {
        const string sample = "WorkSet 221.1 MB / Private 711.1 MB / GC 77.7 MB / 句柄 handles 1200 / 线程 threads 51";
        const string after = "WorkSet 1,8 MB / Private 701,2 MB / GC 25,0 MB / 句柄 handles 1190 / 线程 threads 49";
        var events = SupportDiagnostics.RecentEvents([
            $"2026-12-19 11:00:01.000 [INF] [Prune] panel idle expired 深度 deep {sample} → （{after}；private song）",
            $"2026-12-19 11:01:01.000 [INF] [Prune] panel idle expired 温和 gentle {sample}",
            $"2026-12-19 11:02:01.000 [INF] [Prune] idle prune L1 {sample}"
        ], Now);
        Assert.AreEqual(3, events.Length);
        Assert.AreEqual("12-19 11:00:01  panel.idle.deep  WS=221.1 private=711.1 GC=77.7 MiB handles=1200 threads=51 → WS=1,8 private=701,2 GC=25,0 MiB handles=1190 threads=49", events[0]);
        StringAssert.Contains(events[1], "panel.idle.gentle");
        StringAssert.Contains(events[2], "idle.enter");
    }

    [TestMethod]
    public void Bug602_StallScopesAreExactAndLimitedToTheWatchdog()
    {
        var rows = new[] { "Panel.Layout, lastPanel=FirstFrame, ageMs=17", "Taskbar.Region", @"Panel.Show\secret", "Other.Secret" }
            .Select(scope => $"2026-12-19 11:00:01.100 [WRN] [Watchdog] UI thread unresponsive (4000 ms, stage 1, operation={scope}):")
            .Append("2026-12-19 11:00:01.200 [INF] [Watchdog] UI thread recovered after 4200 ms, operation=Panel.Show)");
        var result = SupportDiagnostics.RecentEvents(rows, new DateTime(2026,12,19,12,0,0));
        Assert.AreEqual(5, result.Length);
        StringAssert.Contains(result[0], "operation=Panel.Layout");
        StringAssert.Contains(result[1], "operation=Taskbar.Region");
        Assert.IsFalse(result.Skip(2).Any(s => s.Contains("operation=")));
    }

    [TestMethod]
    public void PublicAliasesRequireExplicitConsentAndCannotAddThemselves()
    {
        var before = SupporterRoll.Names.ToArray();
        Assert.IsNull(SupporterRoll.Draft("听众", false, "{0}"));
        Assert.IsNull(SupporterRoll.Draft("19876543210", true, "{0}"));
        Assert.AreEqual("同意「听众·QA」", SupporterRoll.Draft(" 听众·ＱＡ ", true, "同意「{0}」"));
        foreach (var input in new[] { " ", "123", "A12345", "a\nb", "a\u202e", "a@b", "https://example.org", new string('a',17) })
            Assert.IsNull(SupporterRoll.Normalize(input));
        CollectionAssert.AreEqual(before, SupporterRoll.Names.ToArray());
    }

    [TestMethod]
    public void EmbeddedListIsThePublicFileAndFiltersInvalidOrDuplicateEntries()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "AFMediaBar.slnx")))
            root = root.Parent;
        Assert.IsNotNull(root);
        var json = File.ReadAllText(Path.Combine(root.FullName, "docs", "supporters.json"));
        using var stream = typeof(SupporterRoll).Assembly.GetManifestResourceStream("Melos.Supporters.json");
        Assert.IsNotNull(stream);
        using var reader = new StreamReader(stream);
        Assert.AreEqual(json, reader.ReadToEnd());
        CollectionAssert.AreEqual(System.Text.Json.JsonSerializer.Deserialize<string[]>(json)!, SupporterRoll.Names.ToArray());
        CollectionAssert.AreEqual(new[] { "听众", "QA" },
            SupporterRoll.Parse("""["听众","ＱＡ","qa",null,"@private","订单12345"]""").ToArray());
    }
    [TestMethod]
    public void Bug670_ReportsWhichOpenStageStalledWithoutIncludingArbitraryLogText()
    {
        var events = SupportDiagnostics.RecentEvents([
            "2026-12-19 11:00:00.010 [WRN] [Watchdog] UI thread unresponsive (4200 ms, stage 1, operation=Panel.Template, lastPanel=CheckClickHost, ageMs=101)",
            "2026-12-19 11:00:01.010 [WRN] [Watchdog] UI thread unresponsive (4200 ms, stage 1, operation=Panel.Snapshot, lastPanel=ProbePreparedIndependent, ageMs=88)",
            "2026-12-19 11:00:02.010 [WRN] [Watchdog] UI thread unresponsive (4200 ms, stage 1, operation=Panel.Settings, lastPanel=PreparedHostRejected, ageMs=77)",
            "2026-12-19 11:00:03.010 [INF] [PanelOpen] prepared host rejected waitMs=391 title=Hidden"
        ], Now);
        Assert.AreEqual(4, events.Length);
        StringAssert.Contains(events[0], "operation=Panel.Template");
        StringAssert.Contains(events[1], "lastPanel=ProbePreparedIndependent ageMs=88 operation=Panel.Snapshot");
        StringAssert.Contains(events[2], "lastPanel=PreparedHostRejected ageMs=77 operation=Panel.Settings");
        Assert.AreEqual("12-19 11:00:03  panel.preparedBlocked  waitMs=391", events[3]);
    }

    [TestMethod]
    public void Bug057_SpotifyAuthDiagnosticsExportsOnlyAllowlistedTokensWithoutSecrets()
    {
        var events = SupportDiagnostics.RecentEvents([
            "2026-12-19 11:00:00.000 [WRN] [Spotify] auth stage=TokenExchange outcome=Timeout",
            "2026-12-19 11:00:01.000 [WRN] [Spotify] auth stage=TokenExchange outcome=HttpError status=400 error=invalid_grant",
            "2026-12-19 11:00:02.000 [WRN] [Spotify] auth stage=CredentialStore outcome=RedirectedPath",
            "2026-12-19 11:00:03.000 [INF] [Spotify] auth stage=TokenExchange outcome=Ok",
            "2026-12-19 11:00:04.000 [WRN] [Spotify] auth stage=TokenExchange outcome=Timeout code=secret",
            "2026-12-19 11:00:05.000 [WRN] [Spotify] auth stage=TokenExchange outcome=HttpError status=400 error=custom_secret",
            "2026-12-19 11:00:06.000 [WRN] [Spotify] auth stage=Unknown outcome=Timeout",
            "2026-12-19 11:00:07.000 [WRN] [Spotify] Auth.TokenExchange · HttpRequestException (0x80131500)",
            @"2026-12-19 11:00:08.000 [WRN] [Spotify] auth stage=CredentialStore outcome=RedirectedPath C:\Users\Private",
            "2026-12-19 11:00:09.000 [WRN] [Spotify] auth stage=TokenExchange outcome=Network\nprivate"
        ], Now);
        CollectionAssert.AreEqual(new[]
        {
            "12-19 11:00:00  spotify.auth  stage=TokenExchange outcome=Timeout",
            "12-19 11:00:01  spotify.auth  stage=TokenExchange outcome=HttpError status=400 error=invalid_grant",
            "12-19 11:00:02  spotify.auth  stage=CredentialStore outcome=RedirectedPath",
            "12-19 11:00:03  spotify.auth  stage=TokenExchange outcome=Ok"
        }, events);
    }
}
