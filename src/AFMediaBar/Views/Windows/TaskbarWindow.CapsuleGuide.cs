using System.Windows.Input;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarWindow
{
    internal Func<bool>? CanTeachCapsule { get; set; }
    internal Func<bool>? OtherFlyoutOpen { get; set; }
    private Window? _capsuleGuide;
    private DispatcherTimer? _guideTimer;
    private long _guideStart;
    private bool _guideReady;
    private TrayIconBounds _guideAnchor;
    private long _nextGuideCheck;
    private bool _guideAutomatic;

    private bool CanPresentGuide => CanAnchorPanel && !_fullscreenGameFocused && !_isDragging &&
        !IsCompactFlyoutVisible && OtherFlyoutOpen?.Invoke() != true &&
        _cardPhase == CardPhase.Idle && !PlayerMenu.IsOpen && !MediaControl.IsUpdateOverlayActive &&
        !FocusFlightTransitionWindow.IsFlightActive && !FocusLyricsWindow.IsOpen &&
        !UpdateCeremonyCardWindow.IsCurrentlyOpen && HasOpenPanel?.Invoke() != true;

    // Piggyback on the existing fullscreen check. No new idle or per-song polling.
    private void CheckCapsuleGuide(bool fullscreen)
    {
        if (_capsuleGuide != null)
        {
            if (fullscreen) DismissCapsuleGuide();
            return;
        }
        if (SettingsManager.Current.Update.CapsulePullGuideSeen) return;
        if (fullscreen || _floating != null || !_lastSnapshot.IsPlaying || !CanShowCardPeek || !CanPresentGuide ||
            Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed ||
            EscapeHeld || CanTeachCapsule?.Invoke() != true)
        {
            _guideReady = false;
            return;
        }
        // Two eligible samples let Explorer finish attaching the taskbar child.
        if (!_guideReady) { _guideReady = true; return; }
        _guideReady = false;
        ShowCapsuleGuide(automatic: true);
    }

    internal void ReplayCapsuleGuide()
    {
        if (!CanPresentGuide) return;
        DismissCapsuleGuide();
        ShowCapsuleGuide(automatic: false);
    }

    private void ShowCapsuleGuide(bool automatic)
    {
        try
        {
            var bounds = GetMediaBarScreenPhysicalBounds();
            var monitor = MonitorUtil.GetMonitorAt(new POINT { X = (bounds.Left + bounds.Right) / 2,
                Y = (bounds.Top + bounds.Bottom) / 2 });
            if (bounds.Right <= bounds.Left || bounds.Bottom <= bounds.Top ||
                !monitor.monitorArea.IntersectsWith(bounds.ToRect())) return;
            int side = CapsuleGuideTimeline.Neighbor(monitor.monitorArea, MonitorUtil.GetMonitors());
            bool reduced = SystemParameters.HighContrast || !SystemParameters.ClientAreaAnimation ||
                !MotionPolicy.ResolveCurrent().UseDecorativeEffects;
            var guide = new CapsuleGestureGuide(_lastSnapshot, CurrentTaskbarEdge, side, reduced);
            if (guide.Width * monitor.dpiX / 96 > monitor.workArea.Width ||
                guide.Height * monitor.dpiY / 96 > monitor.workArea.Height) return;
            var window = _capsuleGuide = TrayTrackPreview.CreateWindow(guide);
            _guideAnchor = bounds;
            _guideAutomatic = automatic;
            TrayTrackPreview.PreparePassiveWindow(window);
            if (window != _capsuleGuide) return;
            if (!CanPresentGuide || !GuideAnchorStillValid() || (automatic && !_lastSnapshot.IsPlaying))
            {
                DismissCapsuleGuide();
                return;
            }
            window.Show();
            if (window != _capsuleGuide) return;
            TaskbarPopupPlacement.PositionFlyout(window, guide, bounds, guide.Width, guide.Height, false, CurrentTaskbarEdge);
            _guideStart = Environment.TickCount64;
            _ = GetAsyncKeyState(0x1B);
            _nextGuideCheck = 0;
            _guideTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
                { Interval = TimeSpan.FromMilliseconds(reduced ? 120 : 33) };
            _guideTimer.Tick += OnCapsuleGuideTick;
            _guideTimer.Start();
            AppLogService.Current?.Info("CapsuleGuide", $"shown auto={automatic} edge={CurrentTaskbarEdge} side={side} reduced={reduced}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException)
        {
            DismissCapsuleGuide();
            AppLogService.Current?.Info("CapsuleGuide", $"unavailable {ex.GetType().Name}");
        }
    }

    private void OnCapsuleGuideTick(object? sender, EventArgs e)
    {
        if (sender != _guideTimer || _capsuleGuide?.Content is not CapsuleGestureGuide guide) return;
        long elapsed = Environment.TickCount64 - _guideStart;
        if ((GetAsyncKeyState(0x1B) & 0x8001) != 0 || elapsed >= guide.Duration)
        {
            DismissCapsuleGuide();
            if (elapsed >= 2300) MarkCapsuleGuideSeen();
            return;
        }
        if (elapsed >= _nextGuideCheck)
        {
            _nextGuideCheck = elapsed + 160;
            if (!CanPresentGuide || (_guideAutomatic && !_lastSnapshot.IsConnected) || !GuideAnchorStillValid())
            {
                DismissCapsuleGuide();
                return;
            }
            if (elapsed >= 2300) MarkCapsuleGuideSeen();
        }
        guide.Advance(elapsed);
    }

    private bool GuideAnchorStillValid()
    {
        try
        {
            var current = GetMediaBarScreenPhysicalBounds();
            return Math.Abs(current.Left - _guideAnchor.Left) < 24 && Math.Abs(current.Top - _guideAnchor.Top) < 24;
        }
        catch (InvalidOperationException) { return false; }
    }

    private static void MarkCapsuleGuideSeen()
    {
        var current = SettingsManager.Current.Update;
        if (!current.CapsulePullGuideSeen)
            SettingsManager.SetUpdateSettings(current with { CapsulePullGuideSeen = true });
    }

    internal void DismissCapsuleGuide()
    {
        if (_guideTimer != null)
        {
            _guideTimer.Stop();
            _guideTimer.Tick -= OnCapsuleGuideTick;
            _guideTimer = null;
        }
        RetireCardPeek(ref _capsuleGuide);
    }
}
