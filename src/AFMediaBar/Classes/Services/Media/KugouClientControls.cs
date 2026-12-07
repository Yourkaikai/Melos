using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Accessibility;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

internal sealed record KugouClientState(double Position, double Duration, DateTimeOffset UpdatedAt, MediaRepeatMode RepeatMode);

internal static partial class KugouClientControls
{
    private const string WindowClass = "kugou_ui";
    private const string WindowSuffix = " - 酷狗音乐";
    private const int SliderRole = 51;
    private const int LinkRole = 30;
    private const int TextRole = 41;
    private const int ButtonRole = 43;
    private static readonly SemaphoreSlim Access = new(1, 1);

    private sealed record PlayerView(nint Handle, int ProcessId, KugouClientState State, IAccessible? ModeButton);

    internal static bool IsSource(string? sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId))
            return false;
        var trimmed = sourceId.Trim();
        if (string.Equals(trimmed, "kugou", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "kgmusic", StringComparison.OrdinalIgnoreCase))
            return true;

        var fileName = System.IO.Path.GetFileName(trimmed);
        return string.Equals(fileName, "KuGou.exe", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(fileName, "KuGouMusic.exe", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(fileName, "kgmusic.exe", StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task<KugouClientState?> ReadAsync(MediaSnapshot snapshot, CancellationToken token)
    {
        if (!IsPlayable(snapshot) || !Access.Wait(0, token))
            return null;

        try
        {
            return await Task.Run(() => ReadPlayer(snapshot, token, keepModeButton: false)?.State, token).ConfigureAwait(false);
        }
        finally
        {
            Access.Release();
        }
    }

    internal static async Task<bool?> CycleModeAsync(MediaSnapshot snapshot, CancellationToken token)
    {
        if (!IsPlayable(snapshot) || !await Access.WaitAsync(TimeSpan.FromMilliseconds(800), token).ConfigureAwait(false))
            return null;

        try
        {
            return await Task.Run(async () =>
            {
                var before = ReadPlayer(snapshot, token, keepModeButton: true);
                try
                {
                    var inputBeforeOpen = ReadInputTime();
                    if (before?.ModeButton is null || FindModeMenu(before.ProcessId) != 0 ||
                        !MatchesCaption(ReadCaption(before.Handle), snapshot.Title, snapshot.Artist))
                        return (bool?)null;

                    var (requestedMode, menuLabel) = before.State.RepeatMode switch
                    {
                        MediaRepeatMode.All => (MediaRepeatMode.Shuffle, "随机播放"),
                        MediaRepeatMode.Shuffle => (MediaRepeatMode.One, "单曲循环"),
                        MediaRepeatMode.One => (MediaRepeatMode.Once, "单曲播放"),
                        MediaRepeatMode.Once => (MediaRepeatMode.Off, "顺序播放"),
                        _ => (MediaRepeatMode.All, "列表循环")
                    };
                    nint openedMenu = 0;
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        before.ModeButton.accDoDefaultAction(0);
                        for (var attempt = 0; attempt < 4; attempt++)
                        {
                            // Capture the menu before honoring cancellation so the original popup
                            // can still be dismissed if the user switched sources during this wait.
                            await Task.Delay(100).ConfigureAwait(false);
                            var menu = FindModeMenu(before.ProcessId);
                            if (openedMenu == 0) openedMenu = menu;
                            token.ThrowIfCancellationRequested();
                            if (menu == 0)
                                continue;
                            if (menu != openedMenu) return false;

                            var popupAcquired = new List<IAccessible>();
                            try
                            {
                                if (OpenAccessibility(menu, popupAcquired) is not { } popup)
                                    continue;
                                var matches = Children(popup, popupAcquired)
                                    .SelectMany(child => Children(child, popupAcquired))
                                    .Where(item =>
                                        Role(item) == ButtonRole && Name(item) == menuLabel && (Convert.ToInt32(item.get_accState(0)) & 1) == 0)
                                    .Take(2).ToArray();
                                if (matches.Length != 1 || !MatchesCaption(ReadCaption(before.Handle), snapshot.Title, snapshot.Artist))
                                    return false;

                                token.ThrowIfCancellationRequested();
                                try { matches[0].accDoDefaultAction(0); }
                                catch (COMException)
                                {
                                    // An invoked menu item can close its own accessibility object before the call returns.
                                }
                            }
                            finally
                            {
                                ReleaseAll(popupAcquired);
                            }

                            for (var check = 0; check < 3; check++)
                            {
                                await Task.Delay(120, token).ConfigureAwait(false);
                                if (ReadPlayer(snapshot, token, keepModeButton: false) is { } after && after.Handle == before.Handle &&
                                    after.State.RepeatMode == requestedMode)
                                {
                                    openedMenu = 0;
                                    return true;
                                }
                            }
                            return false;
                        }
                    }
                    catch (Exception error) when (IsAccessibilityFailure(error))
                    {
                        return false;
                    }
                    finally
                    {
                        DismissOwnedModeMenu(openedMenu, before.Handle, before.ProcessId, inputBeforeOpen, ReadInputTime());
                    }
                    return false;
                }
                finally
                {
                    ReleaseOne(before?.ModeButton);
                }
            }, token).ConfigureAwait(false);
        }
        finally
        {
            Access.Release();
        }
    }

    private static bool IsPlayable(MediaSnapshot snapshot) =>
        snapshot.IsConnected && IsSource(snapshot.SourceId) && !string.IsNullOrWhiteSpace(snapshot.Title);

    private static PlayerView? ReadPlayer(MediaSnapshot snapshot, CancellationToken token, bool keepModeButton)
    {
        var acquired = new List<IAccessible>();
        IAccessible? preserved = null;
        try
        {
            var (hwnd, processId) = FindWindow(snapshot);
            if (hwnd == 0 || OpenAccessibility(hwnd, acquired) is not { } root)
                return null;

            var footer = FindFooter(root, 3, token, acquired);
            if (footer is null)
                return null;

            var groups = Children(footer, acquired);
            var modeButton = groups
                .SelectMany(group => Children(group, acquired))
                .Select(container => Children(container, acquired))
                .Where(items => items.Any(item => Role(item) == SliderRole && Name(item) == "音量"))
                .SelectMany(items => items)
                .FirstOrDefault(item => Role(item) == ButtonRole && ReadMode(Name(item)) != MediaRepeatMode.Unavailable);
            foreach (var group in groups)
            {
                token.ThrowIfCancellationRequested();
                // The title and clock share the same now-playing group. Other tracks in the open page are outside it.
                var items = Children(group, acquired).SelectMany(child => Children(child, acquired)).ToArray();
                if (!HasTrack(items, snapshot, acquired))
                    continue;

                foreach (var candidate in items.SelectMany(item => Children(item, acquired)))
                {
                    if (Role(candidate) == TextRole && TryReadClock(Name(candidate), out var position, out var duration) &&
                        MatchesCaption(ReadCaption(hwnd), snapshot.Title, snapshot.Artist))
                    {
                        preserved = keepModeButton ? modeButton : null;
                        return new PlayerView(hwnd, processId, new KugouClientState(position, duration,
                            DateTimeOffset.UtcNow, modeButton is null ? MediaRepeatMode.Unavailable : ReadMode(Name(modeButton))), preserved);
                    }
                }
            }
        }
        catch (Exception error) when (IsAccessibilityFailure(error))
        {
            // Client shutdown and page replacement can invalidate accessibility objects between reads.
        }
        finally
        {
            ReleaseAll(acquired, preserved);
        }
        return null;
    }

    private static bool IsAccessibilityFailure(Exception error) => error is COMException or InvalidComObjectException or
        InvalidOperationException or ArgumentException or Win32Exception or NotImplementedException;

    private static IAccessible? OpenAccessibility(nint hwnd, ICollection<IAccessible> acquired)
    {
        var iid = typeof(IAccessible).GUID;
        if (NetEaseClientFavorite.AccessibleObjectFromWindow(hwnd, unchecked((uint)-4), ref iid, out var value) == 0 && value is not null)
        {
            acquired.Add(value);
            return value;
        }
        return null;
    }

    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex TrailingParentheticalRegex = new(
        @"\s*(?:\([^()]*\)|\[[^\[\]]*\]|【[^【】]*】)\s*$",
        RegexOptions.Compiled);
    private static readonly Regex PunctuationSpacingRegex = new(
        @"\s*([,.:;!?/\\\-'" + "\"" + @"·•])\s*",
        RegexOptions.Compiled);
    private static readonly Regex CaptionSuffixRegex = new(
        @"\s*[-–—]\s*酷狗音乐$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CaptionSeparatorRegex = new(
        @"\s+[-–—]\s+",
        RegexOptions.Compiled);
    private static readonly char[] ArtistSeparators = ['/', '、', ',', '&', ';', '\\'];

    private static bool HasTrack(IAccessible[] group, MediaSnapshot snapshot, ICollection<IAccessible> acquired)
    {
        var title = group.SelectMany(item => Children(item, acquired)).Any(item =>
            Role(item) == LinkRole && TitlesMatchLoosely(Name(item), snapshot.Title));
        if (!title)
            return false;

        if (string.IsNullOrWhiteSpace(snapshot.Artist))
            return true;

        var artistLinks = group
            .Where(item => Role(item) == LinkRole)
            .Select(Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToArray();
        return artistLinks.Any(name => ArtistsMatchLoosely(name, snapshot.Artist)) ||
            (artistLinks.Length > 1 && ArtistsMatchLoosely(string.Join("/", artistLinks), snapshot.Artist));
    }

    private static IAccessible? FindFooter(IAccessible node, int depth, CancellationToken token, ICollection<IAccessible> acquired)
    {
        token.ThrowIfCancellationRequested();
        var children = Children(node, acquired);
        if (children.Any(child => Role(child) == SliderRole && Name(child) == "进度"))
            return node;
        if (depth == 0)
            return null;

        foreach (var child in children.Reverse())
        {
            if (Role(child) is ButtonRole or LinkRole or SliderRole or TextRole || Name(child) == "内嵌页")
                continue;
            if (FindFooter(child, depth - 1, token, acquired) is { } footer)
                return footer;
        }
        return null;
    }

    private static IAccessible[] Children(IAccessible node, ICollection<IAccessible> acquired)
    {
        var count = Math.Min(node.accChildCount, 96);
        if (count <= 0)
            return [];
        var buffer = new object[count];
        if (AccessibleChildren(node, 0, count, buffer, out var received) < 0)
            return [];
        var items = buffer.Take(received).OfType<IAccessible>().ToArray();
        foreach (var item in items)
        {
            acquired.Add(item);
        }
        return items;
    }

    private static void ReleaseAll(List<IAccessible> acquired, IAccessible? preserve = null)
    {
        var skippedPreserved = false;
        foreach (var item in acquired)
        {
            if (preserve is not null && !skippedPreserved && ReferenceEquals(item, preserve))
            {
                skippedPreserved = true;
                continue;
            }

            ReleaseOne(item);
        }
    }

    private static void ReleaseOne(IAccessible? item)
    {
        if (item is null)
            return;
        try
        {
            if (Marshal.IsComObject(item))
                Marshal.ReleaseComObject(item);
        }
        catch (Exception error) when (IsAccessibilityFailure(error))
        {
        }
    }

    private static int Role(IAccessible node) => Convert.ToInt32(node.get_accRole(0), CultureInfo.InvariantCulture);
    private static string Name(IAccessible node) => node.get_accName(0) ?? string.Empty;

    private static (nint Window, int ProcessId) FindWindow(MediaSnapshot snapshot)
    {
        nint match = 0;
        var processId = 0;
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            var className = new StringBuilder(32);
            if (NativeMethods.GetClassName(hwnd, className, className.Capacity) == 0 || className.ToString() != WindowClass ||
                !MatchesCaption(ReadCaption(hwnd), snapshot.Title, snapshot.Artist) ||
                NativeMethods.GetWindowThreadProcessId(hwnd, out var pid) == 0)
                return true;

            try
            {
                using var process = Process.GetProcessById(pid);
                if (!process.ProcessName.Equals("KuGou", StringComparison.OrdinalIgnoreCase) &&
                    !process.ProcessName.Equals("KuGouMusic", StringComparison.OrdinalIgnoreCase) &&
                    !process.ProcessName.Equals("kgmusic", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
            {
                return true;
            }
            if (match == 0)
            {
                match = hwnd;
                processId = pid;
                return true;
            }
            match = 0;
            return false;
        }, 0);
        return (match, processId);
    }

    private static nint FindModeMenu(int processId)
    {
        nint menu = 0;
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.GetWindowThreadProcessId(hwnd, out var pid) == 0 ||
                pid != processId || ReadCaption(hwnd) != "播放模式")
                return true;
            menu = hwnd;
            return false;
        }, 0);
        return menu;
    }

    private static uint? ReadInputTime()
    {
        var info = new NativeMethods.LastInputInfo { Size = (uint)Marshal.SizeOf<NativeMethods.LastInputInfo>() };
        return NativeMethods.GetLastInputInfo(ref info) ? info.Time : null;
    }

    internal static void DismissOwnedModeMenu(nint menu, nint player, int processId, uint? inputBeforeOpen, uint? lastInput)
    {
        // The menu is a separate top-level window. Never dismiss the player itself,
        // a modal that has disabled the player, or a popup the user may now be using.
        const int disabledStyle = 0x08000000;
        if (menu == 0 || menu == player || !inputBeforeOpen.HasValue || inputBeforeOpen != lastInput ||
            !NativeMethods.IsWindowVisible(menu) || (NativeMethods.GetWindowLong(player, NativeMethods.GWL_STYLE) & disabledStyle) != 0 ||
            !BackgroundPlayerWindow.Owns(player, processId) || !BackgroundPlayerWindow.Owns(menu, processId) ||
            NativeMethods.GetAncestor(menu, 3 /* GA_ROOTOWNER */) != player || ReadCaption(menu) != "播放模式")
            return;
        NativeMethods.SetWindowPos(menu, 0, 0, 0, 0, 0, NativeMethods.SWP_HIDEWINDOW | NativeMethods.SWP_NOACTIVATE |
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE);
    }

    private static MediaRepeatMode ReadMode(string name) => name switch
    {
        "顺序播放" => MediaRepeatMode.Off,
        "单曲播放" => MediaRepeatMode.Once,
        "列表循环" => MediaRepeatMode.All,
        "单曲循环" => MediaRepeatMode.One,
        "随机播放" => MediaRepeatMode.Shuffle,
        _ => MediaRepeatMode.Unavailable
    };

    internal static bool MatchesCaption(string caption, string title, string artist) =>
        MatchesCaptionNormalized(caption, title, artist);

    internal static bool MatchesCaptionNormalized(string caption, string title, string artist)
    {
        if (string.IsNullOrWhiteSpace(caption) || string.IsNullOrWhiteSpace(title))
            return false;

        if (!TryExtractCaptionBody(caption, out var body) || string.IsNullOrWhiteSpace(body))
            return false;

        if (TitlesMatchLoosely(body, title))
            return true;
        if (string.IsNullOrWhiteSpace(artist))
            return false;

        foreach (Match separator in CaptionSeparatorRegex.Matches(body))
        {
            var left = body[..separator.Index].Trim();
            var right = body[(separator.Index + separator.Length)..].Trim();
            if (left.Length == 0 || right.Length == 0)
                continue;

            if ((TitlesMatchLoosely(left, title) && ArtistsMatchLoosely(right, artist)) ||
                (ArtistsMatchLoosely(left, artist) && TitlesMatchLoosely(right, title)))
                return true;
        }

        return false;
    }

    internal static bool TitlesMatchLoosely(string candidate, string expectedTitle)
    {
        if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(expectedTitle))
            return false;

        var left = NormalizeTrackText(candidate);
        var right = NormalizeTrackText(expectedTitle);
        if (left.Length == 0 || right.Length == 0)
            return false;

        if (string.Equals(left, right, StringComparison.Ordinal))
            return true;

        var leftBase = StripTrailingParenthetical(left);
        var rightBase = StripTrailingParenthetical(right);
        if (string.Equals(leftBase, rightBase, StringComparison.Ordinal))
            return true;

        if (string.Equals(CollapsePunctuationSpacing(leftBase), CollapsePunctuationSpacing(rightBase), StringComparison.Ordinal))
            return true;

        return MatchesEllipsisPrefix(left, right) ||
               MatchesEllipsisPrefix(right, left) ||
               MatchesEllipsisPrefix(left, rightBase) ||
               MatchesEllipsisPrefix(right, leftBase);
    }

    internal static bool ArtistsMatchLoosely(string candidate, string expectedArtist)
    {
        if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(expectedArtist))
            return false;

        var left = NormalizeTrackText(candidate);
        var right = NormalizeTrackText(expectedArtist);
        if (left.Length == 0 || right.Length == 0)
            return false;

        if (string.Equals(left, right, StringComparison.Ordinal))
            return true;

        var leftTokens = SplitArtists(left);
        var rightTokens = SplitArtists(right);
        if (leftTokens.Length > 0 && leftTokens.Length == rightTokens.Length)
        {
            if (leftTokens.SequenceEqual(rightTokens, StringComparer.Ordinal))
                return true;

            var leftStripped = leftTokens.Select(StripTrailingParenthetical).ToArray();
            var rightStripped = rightTokens.Select(StripTrailingParenthetical).ToArray();
            if (leftStripped.SequenceEqual(rightStripped, StringComparer.Ordinal))
                return true;

            if (new HashSet<string>(leftStripped, StringComparer.Ordinal).SetEquals(rightStripped))
                return true;
        }

        var canonicalLeft = CanonicalizeArtistForEllipsis(left);
        var canonicalRight = CanonicalizeArtistForEllipsis(right);
        return MatchesEllipsisPrefix(canonicalLeft, canonicalRight) ||
               MatchesEllipsisPrefix(canonicalRight, canonicalLeft);
    }

    private static bool TryExtractCaptionBody(string caption, out string body)
    {
        body = string.Empty;
        var trimmed = caption.Trim();
        var suffixMatch = CaptionSuffixRegex.Match(trimmed);
        if (suffixMatch.Success)
        {
            body = trimmed[..suffixMatch.Index].Trim();
            return true;
        }

        // KuGou scrolls its window caption one character at a time, including a separator
        // space between repetitions. Unrotate a full cycle ending in " - 酷狗音乐 ".
        const string marqueeSuffix = WindowSuffix + " ";
        if (caption.Length <= marqueeSuffix.Length)
            return false;

        var doubled = string.Concat(caption, caption);
        var suffixIndex = doubled.IndexOf(marqueeSuffix, StringComparison.OrdinalIgnoreCase);
        if (suffixIndex < 0 || suffixIndex >= caption.Length)
            return false;

        var duplicateIndex = doubled.IndexOf(marqueeSuffix, suffixIndex + marqueeSuffix.Length, StringComparison.OrdinalIgnoreCase);
        if (duplicateIndex >= 0 && duplicateIndex < suffixIndex + caption.Length)
            return false;

        body = doubled.Substring(suffixIndex + marqueeSuffix.Length, caption.Length - marqueeSuffix.Length).Trim();
        return body.Length > 0;
    }

    private static string NormalizeTrackText(string value)
    {
        var normalized = value.Trim().Normalize(NormalizationForm.FormKC)
            .Replace('\u2018', '\'')
            .Replace('\u2019', '\'')
            .Replace('\u201C', '"')
            .Replace('\u201D', '"')
            .Replace('\u2013', '-')
            .Replace('\u2014', '-')
            .Replace('\u2212', '-')
            .Replace('\u2010', '-');
        return WhitespaceRegex.Replace(normalized, " ").Trim().ToLowerInvariant();
    }

    private static string StripTrailingParenthetical(string normalized)
    {
        var current = normalized;
        while (true)
        {
            var match = TrailingParentheticalRegex.Match(current);
            if (!match.Success)
                break;

            var stripped = current[..match.Index].Trim();
            if (stripped.Length == 0)
                break;

            current = stripped;
        }

        return current;
    }

    private static string CollapsePunctuationSpacing(string normalized) =>
        PunctuationSpacingRegex.Replace(normalized, "$1");

    private static string[] SplitArtists(string normalized) =>
        normalized.Split(ArtistSeparators, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static string CanonicalizeArtistForEllipsis(string normalized)
    {
        var endsWithEllipsis = normalized.EndsWith("...", StringComparison.Ordinal);
        var core = endsWithEllipsis ? normalized[..^3].TrimEnd() : normalized;
        var tokens = SplitArtists(core).Select(StripTrailingParenthetical).Where(t => t.Length > 0).ToArray();
        var joined = tokens.Length > 0 ? string.Join(" / ", tokens) : core;
        return endsWithEllipsis ? joined + "..." : joined;
    }

    private static bool MatchesEllipsisPrefix(string truncatedCandidate, string fullText)
    {
        if (!truncatedCandidate.EndsWith("...", StringComparison.Ordinal))
            return false;

        var prefix = truncatedCandidate[..^3].TrimEnd();
        if (!HasSufficientTruncationPrefix(prefix))
            return false;

        return fullText.Length >= prefix.Length &&
               fullText.StartsWith(prefix, StringComparison.Ordinal);
    }

    private static bool HasSufficientTruncationPrefix(string prefix)
    {
        if (prefix.Length == 0)
            return false;

        var letterOrDigitCount = 0;
        var hasNonAsciiLetter = false;
        foreach (var ch in prefix)
        {
            if (char.IsLetterOrDigit(ch))
                letterOrDigitCount++;
            if (ch > 0x7F && char.IsLetter(ch))
                hasNonAsciiLetter = true;
        }

        return hasNonAsciiLetter ? letterOrDigitCount >= 2 : letterOrDigitCount >= 4;
    }

    internal static bool TryReadClock(string clock, out double position, out double duration)
    {
        position = duration = 0;
        var values = clock.Split('/', StringSplitOptions.TrimEntries);
        if (values.Length != 2 || !TryReadTime(values[0], out var left) || !TryReadTime(values[1], out var right) ||
            right <= 0 || left > right)
            return false;

        (position, duration) = (left, right);
        return true;
    }

    private static bool TryReadTime(string raw, out double seconds)
    {
        seconds = 0;
        var fields = raw.Split(':');
        if (fields.Length is not (2 or 3))
            return false;
        for (var index = 0; index < fields.Length; index++)
        {
            if (!int.TryParse(fields[index], NumberStyles.None, CultureInfo.InvariantCulture, out var part) ||
                part < 0 || (index > 0 && part >= 60))
                return false;
            seconds = seconds * 60 + part;
        }
        return true;
    }

    private static string ReadCaption(nint hwnd)
    {
        var value = new StringBuilder(512);
        GetWindowText(hwnd, value, value.Capacity);
        return value.ToString();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, StringBuilder output, int length);

    [DllImport("oleacc.dll")]
    private static extern int AccessibleChildren(IAccessible container, int start, int count,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object[] children, out int received);
}
