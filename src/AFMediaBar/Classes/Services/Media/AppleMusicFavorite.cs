using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Interop;

namespace AFMediaBar.Classes.Services;

internal static class AppleMusicFavorite
{
    private static readonly SemaphoreSlim Access = new(1, 1);

    internal static bool Supports(MediaSnapshot track) =>
        track.IsConnected && track.SourceId.Equals(AppleMusicTimeline.SourceId, StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(track.Title) && !string.IsNullOrWhiteSpace(track.Artist);

    internal static async Task<bool?> ApplyAsync(MediaSnapshot track, bool? target, CancellationToken token)
    {
        if (!Supports(track))
            return null;

        return await PlayerWindowAccess.ReadBoundedAsync<bool?>(Access,
            current => ApplyCoreAsync(track, target, current), token, TimeSpan.FromSeconds(4)).ConfigureAwait(false);
    }

    private static async Task<bool?> ApplyCoreAsync(MediaSnapshot track, bool? target, CancellationToken token)
    {
        int pid = 0;
        var processes = Process.GetProcessesByName("AppleMusic");
        try
        {
            using var self = Process.GetCurrentProcess();
            foreach (var process in processes)
            {
                try
                {
                    if (process.HasExited || process.SessionId != self.SessionId) continue;
                    if (pid != 0) return null;
                    pid = process.Id;
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or UnauthorizedAccessException) { }
            }
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }

        if (pid == 0) return null;
        var windows = new List<nint>();
        NativeMethods.EnumWindows((window, _) =>
        {
            if (BackgroundPlayerWindow.Owns(window, pid)) windows.Add(window);
            return true;
        }, 0);
        foreach (var candidate in windows.OrderByDescending(PlayerWindowAccess.Area))
        {
            token.ThrowIfCancellationRequested();
            if (!BackgroundPlayerWindow.Owns(candidate, pid)) continue;
            bool invoked = false;
            try
            {
                var window = AutomationElement.FromHandle(candidate);
                var lcd = window.FindFirst(TreeScope.Descendants, ById("TransportBar"))?
                    .FindFirst(TreeScope.Descendants, ById("LCD"));
                if (lcd is null || ReadStar(lcd, track) is not { } before) continue;
                if (!target.HasValue || before.Liked == target) return before.Liked;
                if (!before.Button.TryGetCurrentPattern(InvokePattern.Pattern, out var action) ||
                    !PlayerWindowAccess.CanControl(pid) || !BackgroundPlayerWindow.Owns(candidate, pid)) return null;
                token.ThrowIfCancellationRequested();
                invoked = true;
                ((InvokePattern)action).Invoke();
                for (var attempt = 0; attempt < 15; attempt++)
                {
                    await Task.Delay(120, token).ConfigureAwait(false);
                    if (ReadStar(lcd, track)?.Liked == target) return target;
                }
                return null;
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or ElementNotEnabledException or
                                      InvalidOperationException or COMException or Win32Exception or ArgumentException or UnauthorizedAccessException)
            {
                if (ex is UnauthorizedAccessException) PlayerWindowAccess.Warn("Apple Music accessibility denied", pid);
                if (invoked) return null;
            }
        }
        return null;
    }

    private static (AutomationElement Button, bool Liked)? ReadStar(AutomationElement lcd, MediaSnapshot track)
    {
        var labels = lcd.FindAll(TreeScope.Descendants, ById("ScrollingText"));
        if (labels.Count != 2 || !string.Equals(labels[0].Current.Name.Trim(), track.Title.Trim(), StringComparison.OrdinalIgnoreCase))
            return null;
        // Depending on the recording, SMTC's Artist is the artist or the full "artist — album" line.
        var subtitle = labels[1].Current.Name.Trim();
        var artist = track.Artist.Trim();
        if (!subtitle.Equals(artist, StringComparison.OrdinalIgnoreCase) &&
            !subtitle.StartsWith(artist + " — ", StringComparison.OrdinalIgnoreCase))
            return null;

        // Both states have the same accessible button name. WinUI exposes the outlined
        // and filled SF Symbols in the raw tree even when the player is in the background.
        var buttons = lcd.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
        foreach (AutomationElement button in buttons)
        {
            if (!button.Current.IsEnabled)
                continue;
            var glyph = TreeWalker.RawViewWalker.GetFirstChild(button)?.Current.Name;
            if (glyph is "\U001002C2" or "\U001002C3")
                return (button, glyph == "\U001002C3");
        }
        return null;
    }

    private static PropertyCondition ById(string id) => new(AutomationElement.AutomationIdProperty, id);
}
