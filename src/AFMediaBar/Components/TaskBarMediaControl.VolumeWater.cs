using System.Windows;
using System.Windows.Media;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Components;

public partial class TaskBarMediaControl
{
    /// <summary>当前胶囊是否正处于全胶囊水流音量动画状态。 / Whether the full-capsule volume liquid animation is active.</summary>
    internal bool IsVolumeWaterActive => CapsuleVolumeWaterLayer?.IsWaterActive == true;

    private void InitializeCapsuleVolumeWater()
    {
        CapsuleVolumeWaterLayer.PaintFadeProvider = CapsuleRimGlow.GetPaintFades;
        CapsuleVolumeWaterLayer.StageChanged += OnVolumeWaterStageChanged;
    }

    private void OnVolumeWaterStageChanged(CapsuleWaterStageState stage)
    {
        double mediaRaw = Math.Clamp(stage.MediaPresence, 0.0, 1.0);
        double mediaEase = stage.IsEntering
            ? mediaRaw * mediaRaw * (3.0 - 2.0 * mediaRaw)
            : 1.0 - Math.Pow(1.0 - mediaRaw, 3.0);

        double shellRaw = Math.Clamp(stage.ShellPresence, 0.0, 1.0);
        double shellSmooth = shellRaw * shellRaw * (3.0 - 2.0 * shellRaw);
        double shellEase = 1.0 - Math.Pow(1.0 - shellRaw, 3.0);

        // Smoothly tuck away media stage BEFORE volume numerals appear, and resurface gently AFTER volume UI dissolves — zero text collision!
        double contentScale = 0.956 + 0.044 * mediaEase;
        double contentShiftY = mediaEase >= 0.999
            ? 0.0
            : (stage.IsEntering
                ? (1.0 - mediaEase) * (stage.LastDirection >= 0 ? -2.6 : 2.6)
                : (1.0 - mediaEase) * 2.2);

        CapsuleContentStage.Opacity = mediaEase;
        CapsuleContentStageScale.ScaleX = contentScale;
        CapsuleContentStageScale.ScaleY = contentScale;
        CapsuleContentStageTranslate.Y = contentShiftY;

        // Prevent invisible hover/device buttons from stealing focus highlights or wheel scrolls while the capsule is crystal water.
        bool mediaInteractive = mediaRaw >= 0.30;
        if (CapsuleContentStage.IsHitTestVisible != mediaInteractive)
            CapsuleContentStage.IsHitTestVisible = mediaInteractive;

        // Complementary 1:1 optical handoff between resting album glass and crystal water chamber (zero dark dip or double rim).
        CapsuleShellInterior.Opacity = Math.Clamp(1.0 - shellSmooth * 0.96, 0.04, 1.0);
        CapsuleRimBreathHost.Opacity = Math.Clamp(1.0 - shellEase * 1.02, 0.0, 1.0);

        // Suppress hover wheel-hint tooltips while the capsule itself is presenting or transitioning through the liquid volume mode.
        bool allowTooltips = stage.OverallReveal <= 0.001 && mediaRaw >= 0.999 && !SettingsManager.Current.Interaction.DisableWheelHints;
        if (_wheelTooltip.IsEnabled != allowTooltips)
            _wheelTooltip.IsEnabled = allowTooltips;
        if (_artworkWheelTooltip.IsEnabled != allowTooltips)
            _artworkWheelTooltip.IsEnabled = allowTooltips;
        if (!allowTooltips)
            CloseWheelTooltips();
    }

    /// <summary>
    /// 触发全胶囊音量水流反馈：整个胶囊平滑化作透明水囊并以对应百分比水位、波浪与定向流光暗示音量增减。
    /// Triggers the full-capsule liquid volume animation with water fill, wave dynamics, and directional flow cues.
    /// </summary>
    /// <param name="volumePercent">目标音量百分比（0..100）。 / Target volume percent (0..100).</param>
    /// <param name="deltaSteps">带符号的滚轮步数（正数增加、负数减少）。 / Signed wheel steps (+ up, - down).</param>
    /// <param name="previousPercent">可选的前一音量百分比，用于首次唤醒时展现起势。 / Optional prior volume percent for initial motion.</param>
    public void ShowVolumeWaterFeedback(int volumePercent, int deltaSteps, int? previousPercent = null)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(() => ShowVolumeWaterFeedback(volumePercent, deltaSteps, previousPercent));
            return;
        }

        if (_currentMode != WindowMode.Taskbar || !_isConnected || IsAdvancePruned)
            return;

        SyncVolumeWaterPalette();
        CloseWheelTooltips();
        bool reducedMotion = !CurrentMotion.UseContinuousMotion || SystemParameters.HighContrast;
        CapsuleVolumeWaterLayer.ShowVolume(volumePercent, deltaSteps, previousPercent, reducedMotion);
    }

    /// <summary>同步异步音频读取确认后的精确音量值。 / Synchronizes the exact confirmed volume percent after audio I/O finishes.</summary>
    public void SyncVolumeWaterConfirmed(int volumePercent)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(() => SyncVolumeWaterConfirmed(volumePercent));
            return;
        }

        CapsuleVolumeWaterLayer.SyncConfirmedVolume(volumePercent);
    }

    /// <summary>优雅收起全胶囊水流动画（或立即清理以释放帧循环）。 / Dismisses the full-capsule water overlay gracefully or immediately.</summary>
    internal void DismissVolumeWater(bool immediate = false)
    {
        if (CapsuleVolumeWaterLayer is null)
            return;

        CapsuleVolumeWaterLayer.Dismiss(immediate);
    }

    /// <summary>按当前专辑主题色、表面深浅极性与专注配色同步光学水色板。 / Syncs the optical water palette with the current album accent, surface polarity, and focus palette.</summary>
    private void SyncVolumeWaterPalette()
    {
        if (CapsuleVolumeWaterLayer is null)
            return;

        bool darkSurface = _capsuleField is { } field ? !field.IsLightSurface : _isDarkAppearance;
        Color? albumAccent = ResolveWaterAlbumSeed();
        var palette = CapsuleWaterPalettePolicy.Resolve(
            albumAccent,
            isDarkSurface: darkSurface,
            useFocusPalette: UsesFocusPalette,
            highContrast: SystemParameters.HighContrast);
        CapsuleVolumeWaterLayer.SetPalette(palette, SongTitle?.FontFamily);
    }

    private Color? ResolveWaterAlbumSeed()
    {
        var preferences = SettingsManager.Current.FullPanelPresentation;
        if (preferences.VisualTheme != PlayerVisualTheme.Default && !preferences.GetMaterial().FollowArtwork)
            return GradFlowMaterialSettings.ParseColor(preferences.GetMaterial().Color1);

        if (BitmapHelper.UseAlbumArtAsAccentColor && _snapshot.Artwork is not null)
            return GetEffectiveAccentColor();

        return null;
    }

    /// <summary>供离线渲染 QA 确定性步进水体动画帧。 / Deterministically advances water animation frames for offline QA rendering.</summary>
    internal void StepVolumeWaterForPreview(double elapsedSeconds)
    {
        SyncVolumeWaterPalette();
        CapsuleVolumeWaterLayer.StepForPreview(elapsedSeconds);
    }
}
