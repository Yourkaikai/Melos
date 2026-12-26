using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class StartupRegistrationAuditTests
{
    private const string Executable = @"C:\Example Melos\AFMediaBar.exe";
    private static readonly string Own = StartupRegistrationPolicy.BuildCommandLine(Executable);
    private static readonly string Other = StartupRegistrationPolicy.BuildCommandLine(@"D:\Other\AFMediaBar.exe");

    private sealed class Entry(string? command = null)
    {
        internal string? Command = command;
        internal int Writes;
        internal bool IgnoreChanges;
        internal string? ConcurrentOwner;

        internal string? Apply(bool enable, bool automatic = true, bool installed = true) =>
            StartupRegistrationService.ApplyVerified(enable, automatic, Executable, () => installed, () => Command,
                (expected, replacement) =>
                {
                    if (ConcurrentOwner is not null) Command = ConcurrentOwner;
                    if (expected != Command) return;
                    Writes++;
                    if (!IgnoreChanges) Command = replacement;
                });
    }

    [TestMethod]
    public void Bug835_MissingInstalledRegistrationNeedsVerifiedWriteAndExplicitRetry()
    {
        var entry = new Entry { IgnoreChanges = true };
        Assert.AreEqual(StartupRegistrationState.Missing, StartupRegistrationPolicy.Classify(entry.Command, Executable, true));
        Assert.IsFalse(string.IsNullOrWhiteSpace(entry.Apply(true)));
        Assert.IsNull(entry.Command);
        Assert.AreEqual(1, entry.Writes, "Do not force an entry back against external policy.");
        entry.IgnoreChanges = false;
        Assert.IsNull(entry.Apply(true));
        Assert.AreEqual(Own, entry.Command);
        Assert.AreEqual(2, entry.Writes);
        Assert.IsNull(entry.Apply(true));
        Assert.AreEqual(2, entry.Writes);
    }

    [TestMethod]
    public void Bug835_FailedDisableNeverRequestsReactivation()
    {
        var entry = new Entry(Own) { IgnoreChanges = true };
        Assert.IsFalse(string.IsNullOrWhiteSpace(entry.Apply(false, automatic: false)));
        Assert.AreEqual(Own, entry.Command);
        entry.IgnoreChanges = false;
        Assert.IsNull(entry.Apply(false, automatic: false));
        Assert.IsNull(entry.Command);
        Assert.IsNull(entry.Apply(false));
        Assert.AreEqual(2, entry.Writes);
    }

    [TestMethod]
    public void Bug835_AnInheritedPreferenceCannotAdoptAnotherCopyOrRegisterAPortable()
    {
        var entry = new Entry();
        Assert.IsNull(entry.Apply(true, installed: false));
        Assert.AreEqual(0, entry.Writes);
        entry.Command = Other;
        Assert.IsNull(entry.Apply(true));
        Assert.IsNull(entry.Apply(false, automatic: false));
        Assert.AreEqual(Other, entry.Command);
        Assert.AreEqual(0, entry.Writes);
        Assert.IsNull(entry.Apply(true, automatic: false, installed: false));
        Assert.AreEqual(Own, entry.Command);
    }

    [TestMethod]
    public void Bug835_ChangedOwnerAndMalformedCommandsDoNotGrantOwnership()
    {
        var entry = new Entry { ConcurrentOwner = Other };
        Assert.IsNotNull(entry.Apply(true));
        Assert.AreEqual(Other, entry.Command);
        Assert.AreEqual(0, entry.Writes);
        Assert.IsFalse(StartupRegistrationPolicy.Matches($"\"{Executable}\".other --startup", Executable));
        Assert.IsTrue(StartupRegistrationPolicy.Matches("C:\\Melos.exe\t--startup", "C:\\Melos.exe"));
        Assert.IsFalse(StartupRegistrationPolicy.NeedsChange(Own.ToLowerInvariant(), Executable, true));
    }
}
