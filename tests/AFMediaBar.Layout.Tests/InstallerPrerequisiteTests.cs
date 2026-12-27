using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace AFMediaBar.Layout.Tests;

/// <summary>检查安装向导的组件提示和静默更新边界。 / Check runtime notices and silent update boundaries in the installer.</summary>
[TestClass]
public sealed class InstallerPrerequisiteTests
{
    private static string Read(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "AFMediaBar.slnx")))
                return File.ReadAllText(Path.Combine(dir.FullName, name));
        }

        throw new DirectoryNotFoundException("Could not locate repository root.");
    }

    [TestMethod]
    [DataRow("README.md", "切换媒体源", "找不到歌名？查看连接指引")]
    [DataRow("README.en-US.md", "Switch media source", "Can't see song title? Connection guide")]
    public void DownloadsAndConnectionGuide_Bug378(string path, string menu, string guide)
    {
        var text = Read(path);
        using var manifest = System.Text.Json.JsonDocument.Parse(Read("docs/latest.json"));
        var release = manifest.RootElement;
        var setup = release.GetProperty("packages").EnumerateArray().Single(p =>
            p.GetProperty("url").GetString()!.StartsWith("https://github.com/Yourkaikai/Melos/", StringComparison.Ordinal));
        var url = setup.GetProperty("url").GetString()!;
        var tag = AFMediaBar.Classes.Services.Updates.UpdateVersionPolicy.FormatDisplay(release.GetProperty("version").GetString());
        Assert.IsFalse(string.IsNullOrEmpty(tag));
        string portable = url[..url.LastIndexOf('/')] + "/Melos-" + tag + "-win-x64.zip";
        foreach (var item in new[] { url, portable, setup.GetProperty("sha256").GetString()!, release.GetProperty("releasePageUrl").GetString()! })
            Assert.IsTrue(text.Contains(item, StringComparison.Ordinal), $"{path} is missing {item}");
        int start = text.IndexOf(menu, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0 && text.IndexOf(guide, start, StringComparison.Ordinal) > start);
    }

    [TestMethod]
    [DataRow("README.md", "开机自动启动", "允许浏览器网页与其他播放器", "切换媒体源", "默认关闭", "在线歌词", "查询封面", "绑定本机")]
    [DataRow("README.en-US.md", "Start when signing in", "Allow web browsers & other players", "Switch media source", "off by default", "online lyric", "Artwork lookup", "PC binding")]
    public void Bug387_BothGuidesDistinguishReleasedFeaturesAndAutomaticNetworkRequests(
        string file, string login, string optIn, string select, string disabledByDefault, string lyrics, string artwork, string spotify)
    {
        var guide = Read(file);
        var line = guide.Split('\n').FirstOrDefault(s => s.Contains(optIn, StringComparison.Ordinal));
        Assert.IsNotNull(line, $"Missing {optIn} in {file}");
        foreach (var part in new[] { "V2.0", disabledByDefault, select })
            StringAssert.Contains(line, part);
        foreach (var part in new[] { login, lyrics, artwork, spotify })
            StringAssert.Contains(guide, part);
    }

    private static string Between(string script, string start, string end)
    {
        int from = script.IndexOf(start, StringComparison.Ordinal);
        Assert.IsTrue(from >= 0, start);
        int to = script.IndexOf(end, from + start.Length, StringComparison.Ordinal);
        Assert.IsTrue(to > from, end);
        return script[from..to];
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle OpenExistingTarget(string path, uint access, uint sharing, nint security,
        uint disposition, uint flags, nint template);

    [TestMethod]
    public void Bug333_SilentProbeOnlyChecksTheChosenExecutableWithoutWritingOrCreatingIt()
    {
        var folder = Directory.CreateTempSubdirectory("MelosProbe-");
        static int Probe(string path)
        {
            using var file = OpenExistingTarget(path, 2, 7, 0, 3, 0, 0);
            return file.IsInvalid ? Marshal.GetLastWin32Error() : 0;
        }
        try
        {
            var app = Path.Combine(folder.FullName, "AFMediaBar.exe");
            var other = Path.Combine(folder.CreateSubdirectory("portable").FullName, "AFMediaBar.exe");
            Assert.AreEqual(2, Probe(app));
            Assert.IsFalse(File.Exists(app));
            Assert.AreEqual(3, Probe(Path.Combine(folder.FullName, "missing", "AFMediaBar.exe")));
            File.WriteAllText(app, "old");
            File.WriteAllText(other, "portable");
            var before = File.GetLastWriteTimeUtc(app);
            using (File.OpenHandle(app, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.AreEqual(32, Probe(app));
                Assert.AreEqual(0, Probe(other));
            }
            Assert.AreEqual(0, Probe(app));
            Assert.AreEqual("old", File.ReadAllText(app));
            Assert.AreEqual("portable", File.ReadAllText(other));
            Assert.AreEqual(before, File.GetLastWriteTimeUtc(app));
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void Bug333_OnlyTheInteractiveWizardCanOfferToCloseAnOccupiedTarget()
    {
        var script = Read("installer/AFMediaBar.iss");
        var probe = Between(script, "function PrepareToInstall", "procedure RegisterExtraCloseApplicationsResources");
        var registration = Between(script, "procedure RegisterExtraCloseApplicationsResources", "function InitializeSetup");
        const string target = @"ExpandConstant('{app}\{#MyAppExeName}')";
        StringAssert.Contains(script, "CloseApplications=yes");
        StringAssert.Contains(script, "CloseApplicationsFilterExcludes=*");
        StringAssert.Contains(probe, "if not WizardSilent then Exit;");
        StringAssert.Contains(probe, $"OpenExistingTarget({target}, 2, 7, 0, 3, 0, 0)");
        StringAssert.Contains(probe, "CloseHandle(Target)");
        StringAssert.Contains(probe, "if (Reason = 2) or (Reason = 3) then Exit;");
        StringAssert.Contains(probe, "Result := CustomMessage('UpdateTargetBusy')");
        StringAssert.Contains(registration, "if (not WizardSilent) or ExplicitCloseRequested then");
        StringAssert.Contains(registration, "RegisterExtraCloseApplicationsResource(");
        StringAssert.Contains(registration, target);
        foreach (var language in new[] { "chinesesimplified", "english" })
        {
            StringAssert.Contains(script, language + ".ApplicationsFound=");
            StringAssert.Contains(script, language + ".UpdateTargetBusy=");
        }
    }

    [TestMethod]
    public void Bug642_ReleaseSiteUsesTheVerifiedInstallerForCrawlersAndBothDirectFallbacks()
    {
        var template = Read("website/index.html");
        var build = Read("website/scripts/build.mjs");
        StringAssert.Contains(template, "https://yourkaikai.github.io/Melos/#download");
        Assert.IsFalse(template.Contains("/releases/download/", StringComparison.Ordinal));
        StringAssert.Contains(build, "verifyPublishedInstaller(release.version, installer, published)");
        StringAssert.Contains(build, "published.version, installer.href");
        var web = Read("website/src/data/verifiedDownload.ts");
        foreach (var host in AFMediaBar.Classes.Services.Updates.GitHubAcceleratorPolicy.DefaultAccelerators)
            StringAssert.Contains(web, "'" + host + "'");
        var actions = Read("website/src/components/PackageActions.tsx");
        StringAssert.Contains(actions, "href={download.href}");
        StringAssert.Contains(actions, "URL.revokeObjectURL");
        StringAssert.Contains(web, "crypto.subtle.digest('SHA-256', bytes)");
        Assert.IsTrue(web.IndexOf("throw new DigestMismatch()", StringComparison.Ordinal)
            < web.IndexOf("return new Blob([bytes]", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Bug643_FailedOrCanceledPrerequisitesCannotAuthorizeFilesLeftInTemp()
    {
        var script = Read("installer/AFMediaBar.iss");
        var download = Between(script, "function NextButtonClick", "procedure InstallPrerequisitesAfterExtract");
        var install = Between(script, "procedure InstallPrerequisitesAfterExtract", "procedure CurPageChanged");
        var error = Between(download, "except", "finally");
        StringAssert.Contains(download, "if not IncludeComponents.Checked");
        StringAssert.Contains(download, "for ComponentIndex := 1 to 2");
        StringAssert.Contains(Between(download, "DownloadPage.Download;", "except"), "DownloadedVCRedist := True");
        StringAssert.Contains(Between(download, "DownloadPage.Download;", "except"), "DownloadedWebView2 := True");
        StringAssert.Contains(error, "IncludeComponents.Checked := False");
        StringAssert.Contains(error, "DeleteFile(");
        Assert.IsFalse(error.Contains("FileExists(", StringComparison.Ordinal));
        Assert.IsFalse(error.Contains("Downloaded", StringComparison.Ordinal));
        foreach (var path in new[] { "VCPath", "WV2Path" })
        {
            var guard = Between(install, "Verified := OpenVerifiedComponent(" + path + ");", "Verified.Free;");
            StringAssert.Contains(guard, "if Verified <> nil then try");
            StringAssert.Contains(guard, path + ", '/");
            StringAssert.Contains(guard, "finally");
        }
        var verify = Read("installer/VerifyMicrosoftComponent.iss");
        StringAssert.Contains(verify, "WinVerifyTrust($FFFFFFFF, Policy, Data) = 0");
        StringAssert.Contains(verify, "Result := Name = 'Microsoft Corporation'");
        StringAssert.Contains(verify, "WTD_STATEACTION_CLOSE");
        StringAssert.Contains(verify, "fmShareDenyWrite");
    }

    [TestMethod]
    public void Bug301_OnlyUnverifiedComponentsHaveANonblockingNoticeOnTheInteractiveFinishPage()
    {
        var script = Read("installer/AFMediaBar.iss");
        var download = Between(script, "function NextButtonClick", "procedure InstallPrerequisitesAfterExtract");
        var install = Between(script, "procedure InstallPrerequisitesAfterExtract", "procedure CurPageChanged");
        var finish = Between(script, "procedure CurPageChanged", "procedure CurStepChanged");

        StringAssert.Contains(Between(download, "begin", "DownloadPage.Add"), "or WizardSilent then Exit");
        StringAssert.Contains(Between(download, "if DownloadPage.AbortedByUser", "end else begin"), "Result := False");
        StringAssert.Contains(Between(download, "Prerequisite download failed:", "finally"), "Result := True");
        StringAssert.Contains(Between(install, "begin", "if DownloadedVCRedist"), "if WizardSilent then Exit");
        var vcResult = Between(install, "else if not IsVCRedistInstalled", "if DownloadedWebView2");
        StringAssert.Contains(Between(vcResult, "end else begin", "end;"), "NeedVCRedist := False");
        StringAssert.Contains(install, "NeedWebView2 := not IsWebView2Installed");
        Assert.IsFalse((download + install + finish).Contains("MsgBox(", StringComparison.OrdinalIgnoreCase));

        StringAssert.Contains(finish, "if (CurPageID <> wpFinished) or WizardSilent then Exit");
        StringAssert.Contains(Between(finish, "if NeedVCRedist then", "if NeedWebView2 then"), "'PrereqVCIncomplete'");
        StringAssert.Contains(Between(finish, "if NeedWebView2 then", "if Notes = '' then Exit"), "'PrereqWebView2Incomplete'");
        StringAssert.Contains(finish, "FinishedLabel.AdjustHeight");
        StringAssert.Contains(finish, "RunList");
        StringAssert.Contains(script, "Flags: nowait postinstall skipifsilent");
    }

    [TestMethod]
    public void Bug301_BothLanguagesSeparateMicrosoftPermissionFromFocusModeAndPerUserSetup()
    {
        var script = Read("installer/AFMediaBar.iss");
        var messages = Between(script, "[CustomMessages]", "[Tasks]").Split('\n');
        foreach (var (language, admin, focus) in new[]
                 {
                     ("chinesesimplified", "管理员权限", "专注模式"),
                     ("english", "administrator", "Focus Mode")
                 })
        {
            string Message(string key) => messages.Single(line =>
                line.StartsWith($"{language}.{key}=", StringComparison.Ordinal)).Split('=', 2)[1];

            StringAssert.Contains(Message("PrereqNeedVCRedist"), admin);
            StringAssert.Contains(Message("PrereqVCIncomplete"), "Visual C++");
            foreach (string key in new[] { "PrereqNeedWebView2", "PrereqInstallingWV2", "PrereqWebView2Incomplete" })
            {
                StringAssert.Contains(Message(key), focus);
                Assert.IsFalse(Message(key).Contains("WebView2", StringComparison.OrdinalIgnoreCase));
            }
        }

        StringAssert.Contains(script, "PrivilegesRequired=lowest");
        // On a 1024x768 English desktop the permission text was beyond the horizontal scrollbar.
        var wizard = Between(script, "procedure InitializeWizard;", "function UpdateReadyMemo(");
        StringAssert.Contains(wizard, "ReadyMemo.WordWrap := True");
        StringAssert.Contains(wizard, "ReadyMemo.ScrollBars := ssVertical");
        var chinese = Read("README.md");
        StringAssert.Contains(chinese, "单独请求管理员权限");
        StringAssert.Contains(chinese, "静默升级不会下载或安装这两项");
        var english = Read("README.en-US.md");
        Assert.IsFalse(english.Contains("no UAC", StringComparison.OrdinalIgnoreCase));
        StringAssert.Contains(english, "Silent updates skip both components");
    }

    [TestMethod]
    public void Bug909_UninstallMatchesAnExecutableBoundaryAndRechecksTheLoadedEntry()
    {
        var setup = Read("installer/AFMediaBar.iss");
        var start = setup.IndexOf("function StartupTargetsInstall(", StringComparison.Ordinal);
        var end = setup.IndexOf("function ShouldRelaunchAfterUpdate", start, StringComparison.Ordinal);
        var cleanup = setup[start..end];
        StringAssert.Contains(cleanup, "CompareText(Copy(Command, 1, Length(Target)), Target)");
        StringAssert.Contains(cleanup, "(Tail = '') or (Tail = ' ') or (Tail = #9)");
        StringAssert.Contains(cleanup, "if (Pos(' ', Expected) <> 0) or (Pos(#9, Expected) <> 0) then Exit");
        StringAssert.Contains(cleanup, "if not StartupTargetsInstall(Command, ExpandConstant(");
        StringAssert.Contains(cleanup, "RegQueryStringValue(Root, Key, 'AFMediaBar', Current)");
        StringAssert.Contains(cleanup, "if Current <> Command then Exit;");
        Assert.IsTrue(cleanup.IndexOf("if Current <> Command", StringComparison.Ordinal) <
                      cleanup.IndexOf("RegDeleteValue(", StringComparison.Ordinal));
        StringAssert.Contains(cleanup, "RegGetSubkeyNames(HKU, '', Profiles)");
        Assert.IsFalse(setup.Contains("RegLoadKey", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void Bug1364_ChangeDriveChecksTheSameScopeBeforeWritingOrClosingApps()
    {
        var script = Read("installer/AFMediaBar.iss");
        var check = Between(script, "function CheckInstallDirectory", "function NextButtonClick");
        StringAssert.Contains(check, "RegQueryStringValue(HKA, Key, 'InstallLocation'");
        StringAssert.Contains(check, "ExpandConstant('{#MyAppId}') + '_is1'");
        StringAssert.Contains(check, "ms-settings:appsfeatures");
        Assert.IsFalse(check.Contains("UninstallString") || check.Contains("DirExists"));
        StringAssert.Contains(script, "CheckInstallDirectory(WizardDirValue, True)");
        var prepare = Between(script, "function PrepareToInstall", "procedure RegisterExtraCloseApplicationsResources");
        int verify = prepare.IndexOf("CheckInstallDirectory(", StringComparison.Ordinal);
        Assert.IsTrue(verify >= 0 && verify < prepare.IndexOf("if not WizardSilent", StringComparison.Ordinal));
    }

}
