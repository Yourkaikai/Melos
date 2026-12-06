using System;
using AFMediaBar.Classes.Services.Updates;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 更新清单端点解析：主地址与一方 GitHub Pages 回退地址顺序，以及环境变量覆盖行为。
/// Update manifest endpoint resolution: primary and first-party GitHub Pages fallback ordering plus environment override.
/// </summary>
[TestClass]
public sealed class UpdateManifestClientTests
{
    /// <summary>默认端点列表按顺序包含 GitHub Raw 主地址与一方 GitHub Pages HTTPS 回退地址。/ Default endpoints include the GitHub Raw primary followed by the first-party GitHub Pages HTTPS fallback.</summary>
    [TestMethod]
    public void ResolveEndpoints_IncludesFirstPartyGitHubPagesFallback()
    {
        var previous = Environment.GetEnvironmentVariable(UpdateManifestClient.ManifestUrlOverrideVariable);
        try
        {
            Environment.SetEnvironmentVariable(UpdateManifestClient.ManifestUrlOverrideVariable, null);
            var endpoints = UpdateManifestClient.ResolveEndpoints();

            Assert.AreEqual(2, endpoints.Count);
            Assert.AreEqual("https://raw.githubusercontent.com/Yourkaikai/Melos/main/docs/latest.json", endpoints[0]);
            Assert.AreEqual("https://yourkaikai.github.io/Melos/latest.json", endpoints[1]);
            foreach (var endpoint in endpoints)
            {
                Assert.IsTrue(Uri.TryCreate(endpoint, UriKind.Absolute, out var uri));
                Assert.AreEqual(Uri.UriSchemeHttps, uri.Scheme);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(UpdateManifestClient.ManifestUrlOverrideVariable, previous);
        }
    }

    /// <summary>测试/验收覆盖变量仍完全替换默认端点列表，不会悄悄回退到线上地址。/ The override variable still replaces the entire endpoint list without falling back to live URLs.</summary>
    [TestMethod]
    public void ResolveEndpoints_EnvironmentOverrideReplacesAllDefaults()
    {
        var previous = Environment.GetEnvironmentVariable(UpdateManifestClient.ManifestUrlOverrideVariable);
        try
        {
            Environment.SetEnvironmentVariable(
                UpdateManifestClient.ManifestUrlOverrideVariable,
                "  http://127.0.0.1:8080/latest.json  ");

            var endpoints = UpdateManifestClient.ResolveEndpoints();

            Assert.AreEqual(1, endpoints.Count);
            Assert.AreEqual("http://127.0.0.1:8080/latest.json", endpoints[0]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(UpdateManifestClient.ManifestUrlOverrideVariable, previous);
        }
    }
}
