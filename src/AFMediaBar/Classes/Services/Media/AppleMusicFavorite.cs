using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using AFMediaBar.Classes.Models;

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

        await Access.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run<bool?>(async () =>
            {
                nint mainWindowHandle = 0;
                var processes = Process.GetProcessesByName("AppleMusic");
                try
                {
                    foreach (var process in processes)
                    {
                        if (mainWindowHandle != 0)
                            continue;

                        try
                        {
                            if (!process.HasExited && process.MainWindowHandle != 0)
                                mainWindowHandle = process.MainWindowHandle;
                        }
                        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                        {
                        }
                    }
                }
                finally
                {
                    foreach (var process in processes)
                        process.Dispose();
                }

                if (mainWindowHandle == 0)
                    return null;

                var window = AutomationElement.FromHandle(mainWindowHandle);
                var lcd = window.FindFirst(TreeScope.Descendants, ById("TransportBar"))?
                    .FindFirst(TreeScope.Descendants, ById("LCD"));
                if (lcd is null || ReadStar(lcd, track) is not { } before)
                    return null;
                if (!target.HasValue || before.Liked == target)
                    return before.Liked;
                if (!before.Button.TryGetCurrentPattern(InvokePattern.Pattern, out var action))
                    return null;

                token.ThrowIfCancellationRequested();
                ((InvokePattern)action).Invoke();
                for (var attempt = 0; attempt < 15; attempt++)
                {
                    await Task.Delay(120, token).ConfigureAwait(false);
                    if (ReadStar(lcd, track)?.Liked == target)
                        return target;
                }
                return null;
            }, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or ElementNotEnabledException or
                                   InvalidOperationException or COMException or Win32Exception or ArgumentException)
        {
            return null;
        }
        finally
        {
            Access.Release();
        }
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
