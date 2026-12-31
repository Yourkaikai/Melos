using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Resources;
namespace AFMediaBar.Classes.Services;

/// <summary>解析并执行播放器表面共用的媒体滚轮语义。 / Resolves and executes media-wheel semantics shared by player surfaces.</summary>
public sealed class GlobalInteractionRouter
{
    /// <summary>标签与结果之间可能出现的分隔符：中文用全角冒号，英文用半角冒号。/ Separators that may sit between a label and its value: a full-width colon in Chinese and a colon in English.</summary>
    private static readonly char[] LabelSeparators = ['：', ':'];

    private readonly MediaSessionService _mediaSessionService;
    private readonly AudioInteractionService _audioInteractionService;

    public GlobalInteractionRouter(
        MediaSessionService mediaSessionService,
        AudioInteractionService audioInteractionService)
    {
        _mediaSessionService = mediaSessionService;
        _audioInteractionService = audioInteractionService;
    }

    public async Task<WheelTooltipResult?> ExecuteWheelAsync(
        int delta,
        bool isShiftDown,
        bool isLeftButtonDown,
        bool isRightButtonDown,
        Action<WheelTooltipResult>? previewOutput = null)
    {
        var settings = SettingsManager.Current.Interaction;
        var action = GlobalWheelGesturePolicy.Resolve(
            settings,
            isShiftDown,
            isLeftButtonDown,
            isRightButtonDown);
        if (delta == 0)
            return null;

        var steps = WheelInput.GetStepCount(delta);
        switch (action)
        {
            case WheelAction.PreviousNext:
                // 整次滚轮属于原播放器，切走再切回也不能续发剩余步数。
                // A wheel gesture belongs to one selection even if the original player returns.
                var sourceVersion = _mediaSessionService.TransportSourceVersion;
                for (var index = 0; index < steps; index++)
                {
                    if (delta > 0)
                        await _mediaSessionService.SkipPreviousAsync();
                    else
                        await _mediaSessionService.SkipNextAsync();
                    if (sourceVersion != _mediaSessionService.TransportSourceVersion)
                        return null;
                }

                // 结果里带上切歌之后的曲名：提示要回答的是"刚才发生了什么"，只写"下一首"等于把用户已经知道的事说了一遍。
                // 切歌是异步的：播放器要过一会儿才发布新会话，因此这里先给出当时读到的曲名，并把结果标记为"曲名可能变化"，
                // 由提示的轮询在标题真正更新后改写——否则提示会一直显示切歌**之前**的那首。
                // The result carries the title after the skip: the tooltip answers "what just happened", and saying only "next" would
                // restate what the user already knows. A skip is asynchronous — the player publishes the new session a moment later — so the
                // title read here is provisional and the result is marked as "the title may still change", letting the tooltip's poll rewrite
                // it once the new track arrives. Otherwise the tooltip keeps showing the track from *before* the skip.
                return new WheelTooltipResult(
                    WheelTooltipPolicy.BuildSkipActionName(delta),
                    ResolveCurrentTitle(),
                    DetailFollowsMedia: true);

            case WheelAction.SwitchMediaSource:
                return CycleMediaSource(delta > 0 ? -steps : steps);

            case WheelAction.CurrentApplicationVolume:
            {
                int signedSteps = delta > 0 ? steps : -steps;
                var adjusted = await _audioInteractionService.AdjustCurrentMediaVolumeDetailedAsync(signedSteps);
                return new WheelTooltipResult(
                    Translations.Get("Wheel.Action.CurrentMediaVolume"),
                    adjusted.Message,
                    DetailFollowsMedia: false,
                    VolumePercent: adjusted.VolumePercent,
                    PreviousVolumePercent: adjusted.PreviousVolumePercent,
                    VolumeDeltaSteps: signedSteps);
            }

            case WheelAction.OutputDevice:
            {
                try
                {
                    var detail = await _audioInteractionService.CycleOutputDeviceAsync(delta > 0 ? -steps : steps,
                        deferApply: true, label => previewOutput?.Invoke(new WheelTooltipResult(Translations.Get("Common.OutputDevice"), label)));
                    if (detail is null) return null;
                    return new WheelTooltipResult(Translations.Get("Common.OutputDevice"), StripLabel(detail));
                }
                catch (Exception exception)
                {
                    System.Diagnostics.Debug.WriteLine($"[GlobalInteractionRouter] Device switch failed: {exception}");
                    return new WheelTooltipResult(Translations.Get("Common.OutputDevice"), Translations.Get("Panel.Feedback.DeviceFailed"));
                }
            }

            // 不绑定：什么都不做，也不写结果——"滚了但没反应"配上提示里的"已禁用"就是明确的答案。
            // Not bound: nothing happens and no result is written; "the wheel did nothing" plus "disabled" in the tooltip is the answer.
            case WheelAction.Disabled:
            default:
                return null;
        }
    }

    /// <summary>取当前媒体的曲名，用于切歌结果。/ Reads the current media title for the skip result.</summary>
    private string? ResolveCurrentTitle() => _mediaSessionService.CurrentSnapshot?.Title;

    /// <summary>
    /// 去掉音频服务返回文本里已经带上的标签。音频服务把"输出设备：X"整句交给托盘提示用，
    /// 而这里的提示自己拼"动作名：结果"，两层标签会变成"输出设备：输出设备：X"。
    ///
    /// 标签本身按当前界面语言取值，因此这里也按同一语言匹配：简繁用全角冒号，英文用半角冒号加空格，
    /// 只认一种冒号会让另一种语言整句留在结果里。
    /// Strips the label the audio service already embedded. That service hands the tray tooltip a whole sentence such as
    /// "output device: X", while this tooltip composes its own "action: result", and two labels would read
    /// "output device: output device: X".
    ///
    /// The label itself is read in the active interface language, so it is matched in that language too: Chinese writes a
    /// full-width colon and English a colon followed by a space, and accepting only one of them would leave the whole
    /// sentence in the result for the other.
    /// </summary>
    private static string? StripLabel(string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail))
            return null;

        var label = Translations.Get("Common.OutputDevice");
        var remainder = detail.StartsWith(label, StringComparison.Ordinal)
            ? detail[label.Length..]
            : detail;
        return remainder.TrimStart(LabelSeparators).Trim();
    }

    private WheelTooltipResult? CycleMediaSource(int signedSteps)
    {
        var sessions = _mediaSessionService.CurrentSessionOptions;
        if (sessions.Count == 0 || signedSteps == 0)
            return null;

        var current = sessions.ToList().FindIndex(session => session.IsSelected);
        if (current < 0)
            current = 0;
        var target = sessions[WheelInput.MoveCircular(current, signedSteps, sessions.Count)];
        // Re-selecting the current source would silently turn automatic following into a manual pin.
        if (target.IsSelected) return null;
        _mediaSessionService.SelectSession(target.Key);
        return new WheelTooltipResult(Translations.Get("Wheel.Action.MediaSource"), target.DisplayName);
    }
}

/// <summary>一次滚轮手势的结果：动作名与结果细节，供提示文案拼装。/ Result of one wheel gesture: the action name and its detail, for the tooltip to compose.</summary>
/// <param name="ActionName">动作的显示名（例如「下一首」）。/ Display name of the action, such as "next".</param>
/// <param name="Detail">结果细节（曲名、媒体名、设备名或音量）；读不到时为 null。/ Result detail (title, media name, device name, or volume), or null when unreadable.</param>
/// <param name="DetailFollowsMedia">
/// 细节是否还会随媒体变化：切歌是异步的，提示因此要在轮询里重新读一次曲名，否则会一直显示切歌之前的那首。
/// Whether the detail still follows the media: a skip is asynchronous, so the tooltip re-reads the title on every poll instead of keeping the
/// track from before the skip.
/// </param>
public readonly record struct WheelTooltipResult(
    string ActionName,
    string? Detail,
    bool DetailFollowsMedia = false,
    int? VolumePercent = null,
    int? PreviousVolumePercent = null,
    int VolumeDeltaSteps = 0);

/// <summary>无 UI 依赖的全局滚轮映射。 / UI-independent global wheel mapping.</summary>
public static class GlobalWheelGesturePolicy
{
    public static WheelAction Resolve(
        GlobalInteractionSettings settings,
        bool isShiftDown,
        bool isLeftButtonDown,
        bool isRightButtonDown,
        Action<WheelTooltipResult>? previewOutput = null)
    {
        settings = settings.Normalize();
        return IsChordHeld(settings, isShiftDown, isLeftButtonDown, isRightButtonDown)
            ? settings.ChordWheelAction
            : settings.PrimaryWheelAction;
    }

    /// <summary>
    /// 当前是否按住了共用的组合键。判定只有一处，媒体栏读取 WPF 的输入状态、托盘读取全局钩子的状态，
    /// 两者必须得到同一个结论，否则同一个手势在两处会落到不同的槽位。
    /// Whether the shared chord key is currently held. The rule lives in exactly one place: the media bar reads WPF input state and
    /// the tray reads the global hook's state, and both must reach the same conclusion or one gesture would land in different slots.
    /// </summary>
    /// <param name="settings">交互设置（内部会归一化）。/ Interaction settings, normalized internally.</param>
    /// <param name="isShiftDown">Shift 是否按住。/ Whether Shift is held.</param>
    /// <param name="isLeftButtonDown">鼠标左键是否按住。/ Whether the left button is held.</param>
    /// <param name="isRightButtonDown">鼠标右键是否按住。/ Whether the right button is held.</param>
    public static bool IsChordHeld(
        GlobalInteractionSettings settings,
        bool isShiftDown,
        bool isLeftButtonDown,
        bool isRightButtonDown,
        Action<WheelTooltipResult>? previewOutput = null)
    {
        settings = settings.Normalize();
        return settings.Modifier switch
        {
            InteractionModifier.Shift => isShiftDown,
            InteractionModifier.LeftMouseButton => isLeftButtonDown,
            InteractionModifier.RightMouseButton => isRightButtonDown,
            _ => false
        };
    }

    /// <summary>
    /// 合并 WPF 线程键盘态与 Win32 物理异步按键态判断 Shift 是否按住；任务栏胶囊为不激活窗口，前台位于其他程序或高权限窗口时需靠异步按键态兜底。
    /// Combines WPF thread keyboard state with Win32 asynchronous key state to detect whether Shift is held; the taskbar capsule never activates,
    /// so asynchronous key state prevents missed Shift chords when focus sits in another or elevated window.
    /// </summary>
    public static bool IsShiftHeld(bool wpfShiftDown, bool asyncShiftDown) => wpfShiftDown || asyncShiftDown;

    /// <summary>
    /// 把驱动或触控板将 Shift+滚轮转换来的横向滚轮增量折算回纵向滚轮方向（向左为上一首正增量，向右为下一首负增量）。
    /// Maps horizontal wheel delta synthesized by mouse drivers or touchpads for Shift+Wheel back to vertical wheel polarity
    /// (tilt/scroll left -> positive previous-track delta; right -> negative next-track delta).
    /// </summary>
    public static int NormalizeShiftHorizontalWheelDelta(int horizontalDelta) =>
        horizontalDelta == int.MinValue ? int.MaxValue : -horizontalDelta;

    /// <summary>解析同一修饰键下的托盘滚轮绑定。 / Resolves tray-wheel binding using the shared modifier.</summary>
    public static TrayWheelBehavior ResolveTray(
        GlobalInteractionSettings settings,
        bool isShiftDown,
        bool isLeftButtonDown,
        bool isRightButtonDown,
        Action<WheelTooltipResult>? previewOutput = null)
    {
        settings = settings.Normalize();
        return IsChordHeld(settings, isShiftDown, isLeftButtonDown, isRightButtonDown)
            ? settings.TrayChordWheelAction
            : settings.TrayPrimaryWheelAction;
    }
}

/// <summary>解析播放器静置内容的点击绑定；不支持完整面板的形态会将“打开完整面板”映射为播放/暂停。 / Resolves click bindings for rest-layer content, mapping OpenFullPanel to TogglePlayPause on surfaces without a full panel.</summary>
public static class PlayerClickBindingPolicy
{
    internal enum CapsuleRegion { Artwork, Text, Gap, Spectrum, Corner }

    // Explicit buttons, seek rails and the idle record have their own handlers. Only the
    // connected taskbar surface participates in the whole-capsule mapping.
    internal static PlayerClickAction ResolveCapsule(GlobalInteractionSettings settings, CapsuleRegion region,
        bool panelEnabled)
    {
        var action = settings.WholeCapsuleClick ? settings.CapsuleAction : region switch
        {
            CapsuleRegion.Artwork => settings.ArtworkClickAction,
            CapsuleRegion.Text => settings.TextClickAction,
            CapsuleRegion.Gap => settings.GapAction,
            CapsuleRegion.Spectrum => settings.SpectrumAction,
            CapsuleRegion.Corner => PlayerClickAction.OpenFullPanel,
            _ => PlayerClickAction.Disabled
        };
        return action == PlayerClickAction.OpenFullPanel && !panelEnabled ? PlayerClickAction.Disabled : action;
    }

    /// <summary>
    /// 按交互设置与承载形态解析封面或文字点击动作。
    /// Resolves the artwork or text click action for the supplied interaction settings and surface capability.
    /// </summary>
    /// <param name="settings">交互设置。/ Interaction settings.</param>
    /// <param name="artwork">是否点击封面区。/ Whether the artwork slot was clicked.</param>
    /// <param name="supportsFullPanel">当前形态是否支持展开完整面板。/ Whether the current host surface supports opening the full panel.</param>
    public static PlayerClickAction Resolve(
        GlobalInteractionSettings settings,
        bool artwork,
        bool supportsFullPanel = true)
    {
        var normalized = settings.Normalize();
        var action = artwork ? normalized.ArtworkClickAction : normalized.TextClickAction;
        return !supportsFullPanel && action == PlayerClickAction.OpenFullPanel
            ? PlayerClickAction.TogglePlayPause
            : action;
    }
}
