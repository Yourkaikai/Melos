using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>保证真实打包、重启和网站构建使用经过故障注入的检查路径。 / Ensure the production build, restart and site use the fault-tested checks.</summary>
[TestClass]
public sealed class DeliveryBoundaryTests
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

    private static void Before(string text, string guard, string action)
    {
        int gate = text.IndexOf(guard, StringComparison.Ordinal);
        Assert.IsTrue(gate >= 0 && gate < text.IndexOf(action, StringComparison.Ordinal), $"{guard} must precede {action}");
    }

    [TestMethod]
    public void Bug659_MelosOwnsDistributionAndFeedbackWhileKeepingLicenseNotices()
    {
        var meta = System.Xml.Linq.XDocument.Parse(Read("src/AFMediaBar/AFMediaBar.csproj"));
        string Value(string field) => meta.Descendants(field).Single().Value;
        const string repo = "https://github.com/Yourkaikai/Melos";
        Assert.AreEqual(repo, Value("RepositoryUrl"));
        Assert.AreEqual("Yourkaikai", Value("Company"));
        Assert.AreEqual(Value("Company"), Value("Authors"));
        Assert.AreEqual("Melos", Value("Product"));
        Assert.AreEqual("GPL-3.0-or-later", Value("PackageLicenseExpression"));
        foreach (string page in new[] { "README.md", "README.en-US.md" })
        {
            string readme = Read(page);
            StringAssert.Contains(readme, "[GPL-3.0-or-later](COPYING)");
            Assert.IsFalse(readme.Contains("shields.io/github/license/", StringComparison.OrdinalIgnoreCase),
                "The repository detector only sees the MIT notice in LICENSE.");
        }
        Assert.AreEqual(repo, AFMediaBar.Classes.Services.Credits.CreditLinks.RepositoryUrl);
        Assert.AreEqual(repo + "/issues", AFMediaBar.Classes.Services.Credits.CreditLinks.IssuesUrl);
        using var snapshot = System.Text.Json.JsonDocument.Parse(Read("docs/contributors.json"));
        Assert.AreEqual(AFMediaBar.Classes.Services.Credits.CreditsSourcePolicy.ContributorsApiUrl,
            snapshot.RootElement.GetProperty("source").GetString());
        var setup = Read("installer/AFMediaBar.iss");
        StringAssert.Contains(setup, "#define MyAppPublisher \"" + Value("Company") + "\"");
        StringAssert.Contains(setup, "AppSupportURL=" + repo + "/issues");
        StringAssert.Contains(setup, @"Source: ""{#PublishDir}\LICENSE""");
        StringAssert.Contains(setup, @"Source: ""{#PublishDir}\COPYING""");
        StringAssert.Contains(Read("LICENSE"), "Copyright (c) 2026 AmorFate");
    }

    [TestMethod]
    public void Bug611_SourceArchiveRequiresEmbeddedSupportersAndOfflineTestTools()
    {
        var builder = Read("installer/build-source.ps1");
        var required = builder[builder.IndexOf("$testInputs = @(", StringComparison.Ordinal)..
            builder.IndexOf("$inputs = @(", StringComparison.Ordinal)];
        StringAssert.Contains(Read("src/AFMediaBar/AFMediaBar.csproj"), @"..\..\docs\supporters.json");
        foreach (var input in new[] { "docs/supporters.json", "tools/supporters.mjs", "tools/read-restart-evidence.ps1" })
        {
            StringAssert.Contains(required, $"'{input}'");
            Assert.IsFalse(string.IsNullOrWhiteSpace(Read(input)), input);
        }
        StringAssert.Contains(builder, ") + $testInputs");
        Before(builder, "foreach ($inputPath in $testInputs)", "[IO.Compression.ZipFile]::Open");
    }

    [TestMethod]
    public void Bug377_SourceArchiveCarriesTestInputsWithoutPrivateDirectories()
    {
        var builder = Read("installer/build-source.ps1");
        foreach (var path in new[]
        {
            ".github/workflows/build.yml", ".github/workflows/release.yml",
            "website/scripts/build.mjs", "website/scripts/verify-downloads.mjs",
            "website/src/components/MelosCapsule.tsx", "website/src/components/PersistentTaskbar.tsx",
            "website/src/styles/horizon.css",
            "website/index.html", "website/src/data/verifiedDownload.ts", "website/src/components/PackageActions.tsx",
            "docs/BUG_HISTORY.md"
        })
        {
            StringAssert.Contains(builder, $"'{path}'");
            Assert.IsFalse(string.IsNullOrWhiteSpace(Read(path)), path);
        }
        StringAssert.Contains(builder, "$paths -contains $historyPath");
        StringAssert.Contains(builder, "$zip.CreateEntry($historyPath)");
        foreach (var folder in new[] { "docs", ".github", "website", "website/scripts", ".github/workflows" })
            Assert.IsFalse(builder.Contains($"'{folder}'", StringComparison.OrdinalIgnoreCase), folder);
    }

    [TestMethod]
    public void SiteRejectsMismatchedAssetsBeforeRenderingAndRetryVerifiesExistingRelease_Bug112()
    {
        string build = Read("website/scripts/build.mjs");
        Before(build, "await verifyFile(", "return { href:");
        Before(build, "verifyPublishedInstaller(release.version", "await build(");
        StringAssert.Contains(build, "writeFile(new URL('latest.json', dist), manifest)");
        string workflow = Read(".github/workflows/release.yml");
        int retry = workflow.IndexOf("  retry-manifest:", StringComparison.Ordinal);
        Assert.IsTrue(retry > 0);
        var tail = workflow[retry..];
        StringAssert.Contains(tail, "needs.check-release.outputs.published == 'true'");
        StringAssert.Contains(tail, "publish-update-manifest.ps1 -Tag $env:GITHUB_REF_NAME -Publish");
        Assert.IsFalse(tail.Contains("gh release create", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Bug511_UseActionsQuotaOnlyForReleaseMetadata()
    {
        string script = Read("installer/publish-update-manifest.ps1");
        Before(script, "$env:GITHUB_ACTIONS -eq 'true' -and $env:GH_TOKEN", "$metadataHeaders.Authorization = \"Bearer $env:GH_TOKEN\"");
        Before(script, "$metadataHeaders.Authorization =", "https://api.github.com/repos/$repository/releases/tags/$Tag");
        Before(script, "-Headers $metadataHeaders -MaximumRedirection 0", "Invoke-WebRequest -Uri $assetUrl");
        var publicDownload = script[script.IndexOf("Invoke-WebRequest -Uri $assetUrl", StringComparison.Ordinal)..];
        Assert.IsFalse(publicDownload.Contains("$metadataHeaders", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(publicDownload.Contains("GH_TOKEN", StringComparison.OrdinalIgnoreCase));
        Before(publicDownload, "$downloadedHash -ne $assetSha256", "Publish-Manifest $manifestFile");
    }

    [TestMethod]
    public void Bug645_CnbDistributionRunsAfterPrimaryReleaseAndKeepsAssetCredentialsIsolated()
    {
        var workflow = Read(".github/workflows/release.yml");
        var job = workflow.IndexOf("  mirror-cnb:", StringComparison.Ordinal);
        Assert.IsTrue(job > 0);
        Assert.IsFalse(workflow[..job].Contains("MELOS_CNB_TOKEN", StringComparison.Ordinal));
        var mirror = workflow[job..];
        StringAssert.Contains(mirror, "needs: [release, retry-manifest]");
        StringAssert.Contains(mirror, "vars.MELOS_CNB_REPOSITORY != ''");
        Before(mirror, "cnb-release.mjs sync", "-CnbRepository");
        Assert.IsFalse(mirror[mirror.IndexOf("cnb-release.mjs sync", StringComparison.Ordinal)..]
            .Contains("MELOS_CNB_TOKEN", StringComparison.Ordinal));
        var script = Read("installer/publish-update-manifest.ps1");
        Before(script, "'cnb-release.mjs') verify", "$stage['packages'] = @($installerCopy, $package)");
        Before(script, "Test-InstallerRecord $mirror.portable $portableCopy", "Publish-Manifest $manifestFile");
    }

    [TestMethod]
    public void Bug690_DomesticManifestUsesItsOwnCredentialOnlyAfterPublicVerification()
    {
        var publish = Read("installer/cnb-manifest.mjs");
        Before(publish, "|| !MELOS_CNB_MANIFEST_TOKEN)", "publishBranch(bytes, repository, MELOS_CNB_MANIFEST_TOKEN)");
        Before(publish, "refs/remotes/origin/gh-pages:latest.json", "if (!bytes.equals(pages))");
        Before(publish, "if (!bytes.equals(pages))", "publishBranch(bytes, repository, MELOS_CNB_MANIFEST_TOKEN)");
        Before(publish, "publishBranch(bytes, repository, MELOS_CNB_MANIFEST_TOKEN)", "await verifyPublicManifest(bytes)");
        StringAssert.Contains(publish, "refs/remotes/origin/main:docs/latest.json");
        StringAssert.Contains(publish, "redirect: 'error'");
        Assert.IsFalse(publish.Contains("MELOS_CNB_TOKEN", StringComparison.Ordinal));
        var client = Read("src/AFMediaBar/Classes/Services/Updates/UpdateManifestClient.cs");
        StringAssert.Contains(client, "https://cnb.cool/Yourkaikai/Melos/-/git/raw/melos-updates/latest.json");
        StringAssert.Contains(client, "AllowAutoRedirect = false");
        StringAssert.Contains(client, "MaxManifestBytes = 256 * 1024");
        Before(client, "if (best.Succeeded) return best", "FetchEndpointAsync(DomesticManifest,");
    }

    [TestMethod]
    public void Bug450_ManifestJobsCanRequestPagesBuilds()
    {
        var workflow = Read(".github/workflows/release.yml").ReplaceLineEndings("\n");
        foreach (var job in new[] { "release", "retry-manifest" })
        {
            int start = workflow.IndexOf($"\n  {job}:\n", StringComparison.Ordinal);
            Assert.IsTrue(start > 0);
            int steps = workflow.IndexOf("\n    steps:", start, StringComparison.Ordinal);
            Assert.IsTrue(steps > start);
            var permissions = workflow[start..steps];
            StringAssert.Contains(permissions, "contents: write");
            StringAssert.Contains(permissions, "pages: write");
        }
    }

    [TestMethod]
    public void Bug554_OnlyRemoveTheKnownRetiredRuntimeAfterSuccessfulSetup()
    {
        const string digest = "E254C3AE0AAF363732EB792069345B290A6425E444CFC20B6F48970D21D1E143";
        var installer = Read("installer/AFMediaBar.iss");
        var relaunch = Read("tools/relaunch-app.ps1");
        Before(installer, @"{app}\MicaWPFRuntimeComponent.dll", "GetSHA256OfFile(LegacyFile)");
        Before(installer, digest, "DeleteFile(LegacyFile)");
        Before(installer, "CurStep = ssDone", "    RetireLegacyMicaRuntime;");
        Before(relaunch, digest, "[IO.File]::Move($retired, $backup)");
        Before(relaunch, "[IO.File]::Move($retired, $backup)", "$applied.Push([pscustomobject]");
        StringAssert.Contains(Read("tests/relaunch-app.tests.ps1"), "'unrelated-runtime'");
    }

    [TestMethod]
    public void Bug427_PublishAndRelaunchRejectUndeclaredRuntimeFiles()
    {
        var project = System.Xml.Linq.XDocument.Parse(Read("src/AFMediaBar/AFMediaBar.csproj"));
        var packages = project.Descendants("PackageReference").Select(item => (string)item.Attribute("Include")!).ToArray();
        var declared = project.Descendants("MelosNativeRuntime").Select(item => (string)item.Attribute("Include")!).ToArray();
        CollectionAssert.DoesNotContain(packages, "MicaWPF");
        CollectionAssert.DoesNotContain(declared, "MicaWPFRuntimeComponent.dll");
        var catalog = AFMediaBar.Classes.Services.Credits.OpenSourceLicenseCatalog.Packages;
        CollectionAssert.IsSubsetOf(packages, catalog.Select(entry => entry.Name).ToArray());
        var graph = System.Text.Json.Nodes.JsonNode.Parse(Read("src/AFMediaBar/obj/project.assets.json"))!["libraries"]!.AsObject();
        foreach (var (identity, library) in graph)
        {
            var id = identity.Split('/')[0];
            if (id == "CHTCHSConv") Assert.AreEqual("project", library!["type"]!.ToString());
            if (library!["type"]!.ToString() != "package" || id.StartsWith("Microsoft.") || id.StartsWith("System.")) continue;
            Assert.IsTrue(catalog.Any(p => p.Name == id && p.Version == identity.Split('/')[1]), identity);
        }
        foreach (var name in new[] { "Newtonsoft.Json", "SharpZipLib", "WPF UI" })
            StringAssert.Contains(Read("src/AFMediaBar/Resources/Dependency-LICENSES.txt"), name);
        foreach (var item in project.Descendants("PackageReference"))
            Assert.AreEqual(((string)item.Attribute("Version")!).Trim(), catalog.Single(entry => entry.Name == (string)item.Attribute("Include")!).Version);
        foreach (var name in new[] { "AMLL Core", "Atmosphere", "Twemoji" })
            Assert.IsTrue(AFMediaBar.Classes.Services.Credits.OpenSourceLicenseCatalog.All.Any(entry => entry.Name == name));
        StringAssert.Contains(Read("installer/AFMediaBar.iss"), @"Licenses\WebView2-*.txt");
        StringAssert.Contains(Read("installer/AFMediaBar.iss"), @"Licenses\OFL-*.txt");
        foreach (var notice in new[] { "Dependency-LICENSES.txt", "Lyricify-LICENSE.txt" })
            StringAssert.Contains(Read("installer/AFMediaBar.iss"), @"Source: ""{#PublishDir}\Licenses\" + notice);
        foreach (var name in new[] { "Dependency-LICENSES.txt", "Lyricify-LICENSE.txt", "WebView2-LICENSE.txt", "WebView2-NOTICE.txt", "OFL-Inter.txt", "OFL-NotoSansSC.txt" })
        {
            StringAssert.Contains(Read("installer/build-installer.ps1"), name);
            StringAssert.Contains(Read("tools/relaunch-app.ps1"), name);
        }
        StringAssert.Contains(Read("tests/relaunch-app.tests.ps1"), "'stale-runtime'");
        Before(Read("installer/build-installer.ps1"), "verify-native-runtime.ps1", "& $iscc ");
        Before(Read("tools/relaunch-app.ps1"), "Test-MelosPayload $PublishPath", "$instance.CloseMainWindow()");
    }

    [TestMethod]
    public void Bug139_RepeatedPublishKeepsNativeFilesAndBothDistributionPathsRequireThem()
    {
        var project = System.Xml.Linq.XDocument.Parse(Read("src/AFMediaBar/AFMediaBar.csproj"));
        var runtimeNames = project.Descendants("MelosNativeRuntime").Select(item => (string)item.Attribute("Include")!).ToArray();
        CollectionAssert.AreEquivalent(StartupCrashLogWriter.KeyNativeRuntimeDlls, runtimeNames);
        CollectionAssert.Contains(runtimeNames, "WebView2Loader.dll");
        CollectionAssert.Contains(runtimeNames, "PresentationNative_cor3.dll");
        var target = project.Descendants("Target").Single(item => (string?)item.Attribute("Name") == "KeepNativeRuntimeFilesInPublishList");
        Assert.AreEqual("ComputeResolvedFilesToPublishList", (string?)target.Attribute("AfterTargets"));
        var asset = target.Descendants("ResolvedFileToPublish").Single();
        Assert.AreEqual("true", asset.Element("ExcludeFromSingleFile")?.Value);
        Assert.AreEqual("IfDifferent", asset.Element("CopyToPublishDirectory")?.Value);
        StringAssert.Contains((string)asset.Attribute("Condition")!, "WebView2Loader.dll");
        Before(Read("tools/relaunch-app.ps1"), "verify-native-runtime.ps1", "$instance.CloseMainWindow()");
        Before(Read("installer/build-installer.ps1"), "verify-native-runtime.ps1", "& $iscc ");
        StringAssert.Contains(Read("installer/verify-native-runtime.ps1"), "MelosNativeRuntime");
        var ci = Read(".github/workflows/build.yml");
        Before(ci, "foreach ($attempt in 1, 2)", "dotnet publish");
        Before(ci, "dotnet publish", "verify-native-runtime.ps1");
    }

    [TestMethod]
    public void Bug147_DailyRefreshValidatesBeforeClosingAndRestoresAllAppliedFilesOnFailure()
    {
        var script = Read("tools/relaunch-app.ps1");
        Before(script, "Test-MelosPayload $staging", "$instance.CloseMainWindow()");
        Before(script, "$applied.Push($item)", "$applied.Pop()");
        StringAssert.Contains(script, "$keepBackups = $true");
        Assert.IsFalse(script.Contains("Remove-Item -LiteralPath $existingDll", StringComparison.Ordinal));
        foreach (var pipeline in new[] { "build", "release" })
            StringAssert.Contains(Read($".github/workflows/{pipeline}.yml"), "relaunch-app.tests.ps1");
    }

    [TestMethod]
    public void Bug148_UpdaterNeverForcesAnExitWhenTheHostDeclinesToClose()
    {
        var script = Read("tools/relaunch-app.ps1");
        Before(script, "Test-MelosPayload $staging", "[void]$request.Set()");
        Before(script, "[void]$request.Set()", "LegacyMelosHost]::RequestExit");
        Assert.IsFalse(script.Contains(".Kill(", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(script.Contains("Stop-Process", StringComparison.OrdinalIgnoreCase));
        StringAssert.Contains(Read("installer/build-source.ps1"), "tools/LegacyMelosHost.cs");
    }

    [TestMethod]
    public void BothCopiedPayloadsAreVerifiedBeforeShutdownAndCiChecksBeforePackaging_Bug376()
    {
        var restart = Read("tools/relaunch-app.ps1");
        Before(restart, "Test-MelosPayload $PublishPath", "Test-MelosPayload $staging");
        Before(restart, "Test-MelosPayload $staging", "$instance.CloseMainWindow()");
        foreach (string pipeline in new[] { "release", "build" })
        {
            Before(Read($".github/workflows/{pipeline}.yml"), "verify-focus-assets.tests.ps1", "build-installer.ps1");
        }
    }

    [TestMethod]
    public void VerifyOfflineScenesBeforeClosingDailyOrBuildingInstaller_Bug113()
    {
        Before(Read("tools/relaunch-app.ps1"), "verify-focus-assets.ps1", "$instance.CloseMainWindow()");
        Before(Read("installer/build-installer.ps1"), "verify-focus-assets.ps1", "& $iscc ");
        foreach (string pipeline in new[] { "release", "build" })
        {
            var workflow = Read($".github/workflows/{pipeline}.yml");
            StringAssert.Contains(workflow, "verify-focus-assets.tests.ps1");
            StringAssert.Contains(workflow, "read-restart-evidence.tests.ps1");
            StringAssert.Contains(workflow, "-Filter '*.test.mjs'");
            StringAssert.Contains(workflow, "node --test --test-concurrency=1 $suites.FullName");
        }
    }
}
