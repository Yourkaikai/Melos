using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AFMediaBar.Classes.Services.Updates;

namespace AFMediaBar.Components;

public partial class TaskBarMediaControl
{
    private CapsuleUpdateBannerState _updateBannerState = CapsuleUpdateBannerState.Inactive;
    private double _volumeOverlayMediaPresence = 1.0;
    private double _volumeOverlayShellPresence;
    private bool _volumeOverlayEntering;
    private int _volumeOverlayDirection;
    private double _volumeOverlayOverallReveal;
    private double _updateOverlayReveal;
    private ToolTip? _updateOverlayTooltip;

    /// <summary>用户点击处于最小化更新状态的任务栏胶囊时触发，请求还原完整更新窗口。 / Raised when the user clicks the capsule while the update overlay is active, requesting update-window restoration.</summary>
    public event EventHandler? UpdateOverlayRestoreRequested;

    /// <summary>当前胶囊是否处于最小化更新进度覆盖状态。 / Whether the capsule update progress overlay is currently active.</summary>
    internal bool IsUpdateOverlayActive => _updateBannerState.IsActive || CapsuleUpdateLayer?.IsUpdateActive == true;

    internal void RestoreUpdateOverlay()
    {
        if (IsUpdateOverlayActive) UpdateOverlayRestoreRequested?.Invoke(this, EventArgs.Empty);
    }

    private void InitializeCapsuleUpdateOverlay()
    {
        CapsuleUpdateLayer.RevealChanged += OnUpdateOverlayRevealChanged;
    }

    /// <summary>
    /// 将最新的最小化更新状态应用到任务栏/灵动岛胶囊覆盖层。
    /// Applies the latest minimized update banner state to the capsule overlay.
    /// </summary>
    public void ApplyUpdateOverlay(CapsuleUpdateBannerState state)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(() => ApplyUpdateOverlay(state));
            return;
        }

        _updateBannerState = state ?? CapsuleUpdateBannerState.Inactive;
        if (_updateBannerState.IsActive && IsHoldingTrackGap) FinishTrackGap();
        bool reducedMotion = !CurrentMotion.UseContinuousMotion || SystemParameters.HighContrast;
        bool hostSuspended = IsAdvancePruned;

        CapsuleUpdateLayer.SetFontFamily(SongTitle?.FontFamily);
        CapsuleUpdateLayer.ApplyState(_updateBannerState, reducedMotion, hostSuspended);

        if (_updateBannerState.IsActive)
        {
            CancelProgressScrub(immediate: true);
            if (_isTaskbarHoverVisible || HoverRevealHost.Visibility == Visibility.Visible)
                SettleTaskbarPointerVisuals(fadeCapsule: false);

            CloseWheelTooltips();
            InteractionSurface.Cursor = Cursors.Hand;
            SyncUpdateOverlayTooltip();
        }
        else
        {
            InteractionSurface.Cursor = null;
            ClearUpdateOverlayTooltip();
        }

        RefreshCapsuleOverlayVisibility();
    }

    private void SyncUpdateOverlaySuspension()
    {
        if (CapsuleUpdateLayer is null || !_updateBannerState.IsActive)
            return;

        bool reducedMotion = !CurrentMotion.UseContinuousMotion || SystemParameters.HighContrast;
        CapsuleUpdateLayer.ApplyState(_updateBannerState, reducedMotion, IsAdvancePruned);
    }

    private void DismissUpdateOverlayForUnload()
    {
        _updateBannerState = CapsuleUpdateBannerState.Inactive;
        _updateOverlayReveal = 0.0;
        CapsuleUpdateLayer?.Dismiss(immediate: true);
        ClearUpdateOverlayTooltip();
        if (InteractionSurface is not null)
            InteractionSurface.Cursor = null;
    }

    private void OnUpdateOverlayRevealChanged(double reveal)
    {
        _updateOverlayReveal = Math.Clamp(reveal, 0.0, 1.0);
        if (_updateOverlayReveal <= 0.001 && !_updateBannerState.IsActive)
        {
            InteractionSurface.Cursor = null;
            ClearUpdateOverlayTooltip();
        }

        RefreshCapsuleOverlayVisibility();
    }

    private void RefreshCapsuleOverlayVisibility()
    {
        double updateMediaPresence = Math.Clamp(1.0 - _updateOverlayReveal * 1.15, 0.0, 1.0);
        double mediaRaw = Math.Min(_volumeOverlayMediaPresence, updateMediaPresence);
        double mediaEase = _volumeOverlayEntering
            ? mediaRaw * mediaRaw * (3.0 - 2.0 * mediaRaw)
            : 1.0 - Math.Pow(1.0 - mediaRaw, 3.0);

        double shellRaw = Math.Max(_volumeOverlayShellPresence, _updateOverlayReveal);
        double shellSmooth = shellRaw * shellRaw * (3.0 - 2.0 * shellRaw);
        double shellEase = 1.0 - Math.Pow(1.0 - shellRaw, 3.0);

        double contentScale = 0.956 + 0.044 * mediaEase;
        double contentShiftY = mediaEase >= 0.999
            ? 0.0
            : (_volumeOverlayOverallReveal > 0.001
                ? (_volumeOverlayEntering
                    ? (1.0 - mediaEase) * (_volumeOverlayDirection >= 0 ? -2.6 : 2.6)
                    : (1.0 - mediaEase) * 2.2)
                : (1.0 - mediaEase) * 2.2);

        CapsuleContentStage.Opacity = mediaEase;
        CapsuleContentStageScale.ScaleX = contentScale;
        CapsuleContentStageScale.ScaleY = contentScale;
        CapsuleContentStageTranslate.Y = contentShiftY;

        bool mediaInteractive = mediaRaw >= 0.30 && !IsUpdateOverlayActive;
        if (CapsuleContentStage.IsHitTestVisible != mediaInteractive)
            CapsuleContentStage.IsHitTestVisible = mediaInteractive;

        CapsuleShellInterior.Opacity = Math.Clamp(1.0 - shellSmooth * 0.96, 0.04, 1.0);
        CapsuleRimBreathHost.Opacity = Math.Clamp(1.0 - shellEase * 1.02, 0.0, 1.0);

        // Fade update overlay beneath temporary volume water feedback so dark update fill never muddies light opal glass.
        if (CapsuleUpdateLayer is not null)
            CapsuleUpdateLayer.Opacity = Math.Clamp(1.0 - _volumeOverlayOverallReveal * 1.15, 0.0, 1.0);

        if (IsVolumeWaterActive)
            ClearUpdateOverlayTooltip();
        else if (_updateBannerState.IsActive)
            SyncUpdateOverlayTooltip();

        bool suppress = _volumeOverlayOverallReveal > 0.001 || _updateOverlayReveal > 0.001 || mediaRaw < 0.999;
        if (_wheelHintSuppressedByVolumeTransition != suppress)
        {
            _wheelHintSuppressedByVolumeTransition = suppress;
            RefreshWheelTooltip();
        }
    }

    private void SyncUpdateOverlayTooltip()
    {
        string tipText = CapsuleUpdateVisualPolicy.ResolveTooltip(_updateBannerState);
        if (string.IsNullOrWhiteSpace(tipText))
        {
            ClearUpdateOverlayTooltip();
            return;
        }

        // Reuse one ToolTip object rather than replacing declarative ToolTip with a string (RULE-03).
        _updateOverlayTooltip ??= new ToolTip();
        _updateOverlayTooltip.Content = tipText;
        if (!ReferenceEquals(MainBorder.ToolTip, _updateOverlayTooltip))
            MainBorder.ToolTip = _updateOverlayTooltip;
    }

    private void ClearUpdateOverlayTooltip()
    {
        if (_updateOverlayTooltip is not null)
            _updateOverlayTooltip.IsOpen = false;
        if (ReferenceEquals(MainBorder.ToolTip, _updateOverlayTooltip))
            MainBorder.ToolTip = null;
    }
}
