using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.QQMusic;

namespace AFMediaBar.Classes.Services;

internal static class QQMusicClientFavorite
{
    // QQ's /favor and /unfavor act on its current recording, even when the window
    // is minimized. The resolved catalog ID is used by the caller for account readback.
    internal static async Task<bool> TrySetResolvedAsync(
        MediaSnapshot snapshot, int songId, bool liked, CancellationToken token, Action<bool>? confirmationChanged = null)
    {
        token.ThrowIfCancellationRequested();
        if (songId <= 0 || !snapshot.IsConnected || !QQMusicFavoriteResolveKey.IsQqMusicSource(snapshot.SourceId))
            return false;

        nint player = 0;
        int processId = 0;
        Task confirmation = Task.CompletedTask;
        nint[] previousDialogs = [];
        uint? inputAtDispatch = null;
        var helper = await QQMusicTransport.TryLaunchAsync(liked ? "/favor" : "/unfavor", null,
            client =>
            {
                if (token.IsCancellationRequested) return false;
                processId = client.Id;
                player = FindPlayer(processId, snapshot);
                // An existing modal belongs to a previous action in QQ. Leave it to its owner.
                if (player == 0 || !IsWindowEnabled(player)) return false;
                previousDialogs = OwnedDialogs(player, processId).ToArray();
                inputAtDispatch = ReadInputTime();
                return !previousDialogs.Any(NativeMethods.IsWindowVisible);
            }, onStarted: () =>
            {
                if (!liked) confirmation = ObserveRemovalAsync(snapshot, player, processId,
                    previousDialogs, inputAtDispatch, confirmationChanged, token);
            }).ConfigureAwait(false);
        await confirmation.ConfigureAwait(false);
        return helper.HasValue;
    }

    private static nint FindPlayer(int processId, MediaSnapshot snapshot)
    {
        // The player retains the caption while minimized or in the tray. MainWindowHandle
        // can instead refer to the transient "已开始播放提示" notification or the modal itself.
        var caption = new StringBuilder(512);
        nint player = 0;
        nint hwnd = 0;
        while ((hwnd = NativeMethods.FindWindowEx(0, hwnd, "TXGuiFoundation", null)) != 0)
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out int ownerProcess);
            if (ownerProcess != processId || GetWindow(hwnd, GwOwner) != 0) continue;
            var length = GetWindowText(hwnd, caption, caption.Capacity);
            if (length == 0 || length == caption.Capacity - 1 || !MatchesCaption(snapshot, caption.ToString())) continue;
            if (player != 0) return 0;
            player = hwnd;
        }
        return player;
    }

    private static async Task ObserveRemovalAsync(MediaSnapshot snapshot, nint player, int processId,
        nint[] previousDialogs, uint? lastInput, Action<bool>? confirmationChanged, CancellationToken token)
    {
        var start = Stopwatch.GetTimestamp();
        bool interveningInput = !lastInput.HasValue;
        void ObserveInput()
        {
            var now = ReadInputTime();
            if (!now.HasValue || now != lastInput && (BelongsToQQ(NativeMethods.GetForegroundWindow()) ||
                NativeMethods.GetCursorPos(out var cursor) && BelongsToQQ(NativeMethods.WindowFromPoint(cursor))))
                interveningInput = true;
            lastInput = now;
        }
        bool BelongsToQQ(nint hwnd)
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out int actual);
            return actual == processId;
        }
        do
        {
            token.ThrowIfCancellationRequested();
            ObserveInput();
            if (!IsWindowEnabled(player))
            {
                var dialogs = OwnedDialogs(player, processId).Except(previousDialogs).ToArray();
                if (dialogs.Length > 0)
                {
                    bool CanAct()
                    {
                        token.ThrowIfCancellationRequested();
                        ObserveInput();
                        return !interveningInput && FindPlayer(processId, snapshot) == player &&
                            !IsWindowEnabled(player) && IsOwnedByPlayer(dialogs[0], player, processId);
                    }
                    if (dialogs.Length == 1 && CanAct() &&
                        QQMusicRemovalConfirmation.FindButton(dialogs[0]) is { } button)
                    {
                        using (button)
                        {
                            if (button.TryInvoke(dialogs[0], CanAct))
                            {
                                // A provider can accept the default action before its dialog actually closes.
                                for (var attempt = 0; attempt < 6 && IsStillOpen(); attempt++)
                                    await Task.Delay(100, token).ConfigureAwait(false);
                            }
                        }
                    }
                    if (IsStillOpen())
                        await WaitForConfirmationAsync(IsStillOpen, confirmationChanged, token, TimeSpan.FromSeconds(30))
                            .ConfigureAwait(false);
                    return;

                    bool IsStillOpen() => !IsWindowEnabled(player) &&
                        dialogs.Any(dialog => IsOwnedByPlayer(dialog, player, processId));
                }
            }
            await Task.Delay(90, token).ConfigureAwait(false);
        }
        while (Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(2));
    }

    internal static async Task WaitForConfirmationAsync(Func<bool> isStillOpen, Action<bool>? confirmationChanged,
        CancellationToken token, TimeSpan timeout)
    {
        // Minimizing QQ hides an owned dialog without resolving it. A timeout only ends observation.
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
        wait.CancelAfter(timeout);
        token.ThrowIfCancellationRequested();
        confirmationChanged?.Invoke(true);
        while (isStillOpen()) await Task.Delay(180, wait.Token).ConfigureAwait(false);
        wait.Token.ThrowIfCancellationRequested();
        confirmationChanged?.Invoke(false);
    }

    private static IEnumerable<nint> OwnedDialogs(nint player, int processId)
    {
        // GetLastActivePopup can return QQ's invisible TXGFLayerMask instead of the dialog.
        nint dialog = 0;
        while ((dialog = NativeMethods.FindWindowEx(0, dialog, "TXGuiFoundation", "QQ音乐")) != 0)
            if (IsOwnedByPlayer(dialog, player, processId)) yield return dialog;
    }

    private static bool IsOwnedByPlayer(nint hwnd, nint player, int processId)
    {
        NativeMethods.GetWindowThreadProcessId(hwnd, out int actual);
        return actual == processId && GetWindow(hwnd, GwOwner) == player;
    }

    private static uint? ReadInputTime()
    {
        var info = new NativeMethods.LastInputInfo { Size = (uint)Marshal.SizeOf<NativeMethods.LastInputInfo>() };
        return NativeMethods.GetLastInputInfo(ref info) ? info.Time : null;
    }

    private const uint GwOwner = 4;

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint hwnd, uint command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(nint hwnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, StringBuilder text, int capacity);

    internal static bool MatchesCaption(MediaSnapshot snapshot, string caption)
    {
        if (string.IsNullOrWhiteSpace(snapshot.Title)) return false;
        if (string.IsNullOrWhiteSpace(snapshot.Artist))
            return QQMusicTrackPreviewWindow.MatchesCaption(caption, QQMusicTrackPreview.Track.From(snapshot.Title, ""));
        var title = snapshot.Title.Trim();
        var prefix = title + " - ";
        var text = caption.Trim();
        if (!text.StartsWith(prefix, StringComparison.Ordinal)) return false;
        return QQMusicTrackPreview.Track.From(title, text[prefix.Length..]) ==
            QQMusicTrackPreview.Track.From(title, snapshot.Artist);
    }
}
