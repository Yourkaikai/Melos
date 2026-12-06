using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class SingleInstanceActivationTests
{
    [TestMethod]
    public async Task ConcurrentBackgroundLaunchesClaimOneHostAndReleaseItOnExit()
    {
        var name = $"Melos.Tests.{Guid.NewGuid():N}";
        var claims = await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(_ => Task.Run(() => SingleInstanceActivation.StartOrNotify(name, false))));
        try
        {
            Assert.AreEqual(1, claims.Count(claim => claim is not null));
        }
        finally
        {
            foreach (var claim in claims)
                claim?.Dispose();
        }

        using var next = SingleInstanceActivation.StartOrNotify(name, false);
        Assert.IsNotNull(next);
    }

    [TestMethod]
    public async Task ManualActivationSurvivesColdStartupAndBackgroundLaunchesStayQuiet()
    {
        var name = $"Melos.Tests.{Guid.NewGuid():N}";
        using var host = SingleInstanceActivation.StartOrNotify(name, false);
        Assert.IsNotNull(host);
        using var notifications = new SemaphoreSlim(0);
        Assert.IsNull(SingleInstanceActivation.StartOrNotify(name, true));
        host.Listen(() => notifications.Release());
        Assert.IsTrue(await notifications.WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.IsNull(SingleInstanceActivation.StartOrNotify(name, false));
        Assert.IsFalse(await notifications.WaitAsync(TimeSpan.FromMilliseconds(150)));
        Assert.IsNull(SingleInstanceActivation.StartOrNotify(name, true));
        Assert.IsTrue(await notifications.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}
