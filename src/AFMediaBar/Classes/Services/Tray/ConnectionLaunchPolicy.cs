using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;
using Microsoft.Win32;
using System.IO;
using System.Security;

namespace AFMediaBar.Classes.Services;

internal readonly record struct ConnectionLaunchPlan(QuickLaunchEntry? Direct, IReadOnlyList<QuickLaunchEntry> Menu)
{
    internal bool Visible => Direct is not null || Menu.Count > 0;
}

internal static class ConnectionLaunchPolicy
{
    internal static ConnectionLaunchPlan Resolve(string? player, QuickLaunchSettings settings,
        IReadOnlyList<QuickLaunchEntry> installed)
    {
        if (player is null or "web")
        {
            var entries = QuickOpenMenuPolicy.Select(settings);
            return entries.Count == 1 ? new(entries[0], []) : new(null, entries);
        }

        // A specific choice must never silently open the first unrelated app.
        var matches = (settings.Entries ?? []).Where(entry => Matches(player, entry))
            .Take(QuickOpenMenuPolicy.MaximumItems).ToArray();
        IReadOnlyList<QuickLaunchEntry> targets = matches.Length > 0 ? matches : installed;
        if (targets.Count == 1) return new(targets[0], []);
        return new(null, targets.Count > 0 ? targets : QuickOpenMenuPolicy.Select(settings));
    }

    internal static bool Matches(string player, QuickLaunchEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.SourceId))
            return RunningPlayerDiagnosticPolicy.MatchesGuidePlayer(player, entry.SourceId);
        if (entry.Kind == QuickLaunchTargetKind.AppUserModelId)
            return RunningPlayerDiagnosticPolicy.MatchesGuidePlayer(player, entry.Target);
        return entry.Kind == QuickLaunchTargetKind.Executable && RunningPlayerDiagnosticPolicy.GuideProcesses(player)
            .Any(name => string.Equals(Path.GetFileName(entry.Target), name + ".exe", StringComparison.OrdinalIgnoreCase));
    }

    // Called only after choosing a player. Don't search the disk or execute uninstall commands.
    internal static IReadOnlyList<QuickLaunchEntry> FindInstalled(string player)
    {
        var found = new Dictionary<string, QuickLaunchEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in RunningPlayerDiagnosticPolicy.GuideProcesses(player))
        {
            string executable = process + ".exe";
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var root = RegistryKey.OpenBaseKey(hive, view);
                    const string prefix = @"Software\Microsoft\Windows\CurrentVersion\";
                    using var appPath = root.OpenSubKey(prefix + @"App Paths\" + executable);
                    Consider(appPath?.GetValue(null) as string);
                    using var uninstall = root.OpenSubKey(prefix + @"Uninstall\" + process);
                    if (uninstall?.GetValue("InstallLocation") is string location && !string.IsNullOrWhiteSpace(location))
                        Consider(Path.Combine(location.Trim().Trim('"'), executable));
                }
                catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException
                    or ArgumentException or NotSupportedException) { }
            }

            void Consider(string? value)
            {
                var path = value?.Trim().Trim('"');
                if (!IsLocalTarget(path, executable) || !File.Exists(path)) return;
                path = Path.GetFullPath(path);
                found.TryAdd(path, new QuickLaunchEntry(player, process, QuickLaunchTargetKind.Executable, path, executable));
            }
        }
        return found.Values.ToArray();
    }

    internal static bool IsLocalTarget(string? path, string executable) =>
        path is { Length: > 3 } && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' &&
        !path.AsSpan(2).Contains(':') && !path.Contains('"') &&
        string.Equals(Path.GetFileName(path), executable, StringComparison.OrdinalIgnoreCase);
}
