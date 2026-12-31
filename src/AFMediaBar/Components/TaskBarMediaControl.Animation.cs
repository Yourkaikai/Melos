using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;

namespace AFMediaBar.Components;

/// <summary>
/// 任务栏媒体控件的动效辅助实现。/ Motion helpers for the taskbar media control.
/// </summary>
public partial class TaskBarMediaControl
{
    private long _hoverRevealVersion;
    private long _songInfoCoverVersion;
    private MotionProfile CurrentMotion => ActiveSystemStyle is { Animations: false } or { HighContrast: true }
        ? MotionPolicy.Resolve(MotionPolicy.Limit.WindowsAnimationsOff)
        : MotionPolicy.ResolveCurrent();

    private void OnMotionPreferenceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast))) return;
        if (Dispatcher.HasShutdownStarted) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnMotionPreferenceChanged(sender, e));
            return;
        }
        if (IsLoaded && IsVisible && !IsBackgroundPruned)
        {
            ResumeBackgroundTimers();
            NotifyAudioPresentationChanged();
        }
    }

    private const double LyricFitTolerance = 2;

    private static PowerEase CreateEaseOut() => new() { Power = 3, EasingMode = EasingMode.EaseOut };

    private static PowerEase CreateEaseInOut() => new() { Power = 3, EasingMode = EasingMode.EaseInOut };

    // Press the glyph itself. Keep the button and the capsule hit area stationary.
    private const double TransportPressScale = 0.909;

    /// <summary>按下时长：系统对输入的反应要快于释放的回弹。/ Press-down duration: the system's answer to input lands faster than the release.</summary>
    private static readonly TimeSpan TransportPressDownDuration = TimeSpan.FromMilliseconds(98);

    /// <summary>释放时长：回弹比按下慢一拍，手指离开后按钮自己站稳。/ Release duration: the settle is a beat slower than the press, so the button stands back up on its own.</summary>
    private static readonly TimeSpan TransportPressReleaseDuration = TimeSpan.FromMilliseconds(185);

    private void WireTransportPressFeedback()
    {
        foreach (var button in new[]
                 {
                     TaskbarRestPreviousButton, TaskbarRestPlayPauseButton, TaskbarRestNextButton, TaskbarFavoriteButton,
                     TaskbarPreviousButton, TaskbarPlayPauseButton, TaskbarNextButton
                 })
        {
            if (button is null)
                continue;

            button.PreviewMouseLeftButtonDown += (_, _) => AnimateTransportPress(button, true);
            button.PreviewMouseLeftButtonUp += (_, _) => AnimateTransportPress(button, false);
            button.MouseLeave += (_, _) => AnimateTransportPress(button, false);
            button.LostMouseCapture += (_, _) => AnimateTransportPress(button, false);
            button.LostKeyboardFocus += (_, _) => AnimateTransportPress(button, false);
            button.IsEnabledChanged += (_, _) => { if (!button.IsEnabled) AnimateTransportPress(button, false); };
            button.IsVisibleChanged += (_, _) => { if (!button.IsVisible) AnimateTransportPress(button, false); };
        }
    }

    private void AnimateTransportPress(Button button, bool pressed)
    {
        if (button.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
        {
            scale = new ScaleTransform(1, 1);
            button.RenderTransformOrigin = new Point(0.5, 0.5);
            button.RenderTransform = scale;
        }

        var motion = CurrentMotion;
        var target = pressed && motion.UseTransitions ? TransportPressScale : 1;
        var duration = pressed ? TransportPressDownDuration : TransportPressReleaseDuration;
        GlassControlMotion.Animate(scale, ScaleTransform.ScaleXProperty, target, duration, motion.UseTransitions);
        GlassControlMotion.Animate(scale, ScaleTransform.ScaleYProperty, target, duration, motion.UseTransitions);
    }

    /// <summary>
    /// 注册一个跑马灯元素，并把它的小数位移变换挂到渲染上。歌词的高亮层作为第二层传入，两层共用同一个变换实例，
    /// 因此小数位移同时作用在底色层与高亮层上，亮区与字形始终保持对齐。
    /// Registers one marquee element and attaches its fractional-offset transform to the render. The lyric highlight layer is passed as
    /// the second layer so both share one transform instance: the fractional offset then applies to both layers and the reveal stays
    /// aligned with the glyphs.
    /// </summary>
    /// <param name="element">被推进的文本元素。/ The advanced text element.</param>
    /// <param name="mirroredLayers">需要一起位移的镜像层列表（高亮层、强光扫掠层）。/ Mirrored layers that move along.</param>
    private void AddMarqueeText(TextBlock element, params TextBlock[] mirroredLayers)
    {
        var state = new MarqueeTextState(element);
        element.RenderTransform = state.Transform;
        foreach (var mirroredLayer in mirroredLayers)
        {
            if (mirroredLayer is not null)
            {
                var transform = new TranslateTransform();
                mirroredLayer.RenderTransform = transform;
                state.MirroredLayers.Add((mirroredLayer, transform));
            }
        }

        _marqueeTexts.Add(state);
    }

    private bool CanAdvanceMarquee => (!_isVertical || _currentMode == WindowMode.DynamicIsland) && _isConnected &&
        IsVisible && !IsAdvancePruned && CurrentMotion.UseContinuousMotion;

    // When a game covers a different monitor the visible lyric can use the
    // progress clock. Never resume the hidden taskbar or its decoration timers.
    private bool FollowOnProgressTick => _isConnected && IsVisible && !_isHostVisibilitySuspended &&
        _backgroundPruneLevel == MemoryPruneLevel.None && (!_isVertical || _currentMode == WindowMode.DynamicIsland) &&
        (_isFullscreenGameFocused ? _gameOnOtherMonitor : !CurrentMotion.UseContinuousMotion);

    private bool IsMarqueeRowVisible(TextBlock element) => SongInfoStackPanel.Visibility == Visibility.Visible &&
        (IsLyricMarqueeElement(element)
            ? SongLyricsPanel.Visibility == Visibility.Visible &&
              (!ReferenceEquals(element, SongLyricsSecondary) || SongLyricsSecondaryContainer.Visibility == Visibility.Visible)
            : SongMetadataPanel.Visibility == Visibility.Visible &&
              (!ReferenceEquals(element, SongArtist) || SongArtistContainer.Visibility == Visibility.Visible));

    /// <summary>
    /// 立即应用跑马灯与文字宽度。这里 MUST 同步执行而不是投递到 Loaded 优先级：宿主几何刚写完容器宽度，
    /// 紧接着就是"这段文字放不放得下"的答案，中间插入任何一次几何更新都会让这一步落在旧宽度上。
    /// Applies the marquee and the text widths immediately. This must run synchronously instead of being posted at Loaded priority: the
    /// host geometry has just written the container widths and the answer to "does this text fit" follows right after; letting a geometry
    /// update slip in between leaves this step working from the previous width.
    /// </summary>
    /// <param name="availableWidth">文字区的可用宽度（DIP）。/ Available width of the text region in DIP.</param>
    internal void ApplyMarqueeLayout(double availableWidth)
    {
        if (_currentMode == WindowMode.Taskbar && _isVertical) return;
        // 判据是"文字真的超出了可用宽度"，而不是长度模式：跟随内容模式下媒体栏被任务栏安全上限夹住时，
        // 文字同样会超出，此时也必须能推进看全，否则用户只能看到被截断的标题。
        // 后台剪枝期间否决推进：屏幕熄灭时 16 ms 的逐帧推进同样只有功耗没有画面（见 TaskBarMediaControl.ApplyBackgroundPruneLevel）。
        // The criterion is the text actually overflowing its available width rather than the length mode: in follow-content mode the bar
        // is clamped by the taskbar's safe maximum, the text overflows there too, and it has to stay readable as well.
        // Background pruning vetoes advancing for the same reason the display going dark does: a 16 ms frame advance costs power and shows nothing
        // (see TaskBarMediaControl.ApplyBackgroundPruneLevel).
        var enabled = !_trackNotice && CanAdvanceMarquee;
        var progressOnly = !_trackNotice && FollowOnProgressTick;
        var anyAdvancing = false;
        foreach (var state in _marqueeTexts)
        {
            // Preserve the outgoing window during its short fade instead of resetting its left edge.
            if (_lyricTransitionPending && IsLyricMarqueeElement(state.Element))
                continue;
            var elementWidth = availableWidth;
            if (ReferenceEquals(state.Element, SongLyrics) ||
                ReferenceEquals(state.Element, SongLyricsHighlight) ||
                ReferenceEquals(state.Element, SongLyricsActiveGlow))
            {
                if (double.IsFinite(SongLyricsContainer.Width) && SongLyricsContainer.Width > 0)
                    elementWidth = SongLyricsContainer.Width;
            }
            else if (ReferenceEquals(state.Element, SongLyricsSecondary))
            {
                if (double.IsFinite(SongLyricsSecondaryContainer.Width) && SongLyricsSecondaryContainer.Width > 0)
                    elementWidth = SongLyricsSecondaryContainer.Width;
            }
            else if (ReferenceEquals(state.Element, SongTitle))
            {
                if (double.IsFinite(SongTitleContainer.Width) && SongTitleContainer.Width > 0)
                    elementWidth = SongTitleContainer.Width;
            }
            else if (ReferenceEquals(state.Element, SongArtist))
            {
                if (double.IsFinite(SongArtistContainer.Width) && SongArtistContainer.Width > 0)
                    elementWidth = SongArtistContainer.Width;
            }

            bool rowEnabled = enabled && _currentMode == WindowMode.Taskbar ||
                (enabled || progressOnly) && IsFollowMarqueeElement(state.Element);
            if (_currentMode == WindowMode.Taskbar && !SettingsManager.Current.TaskbarExperience.ScrollLongTitles &&
                (ReferenceEquals(state.Element, SongTitle) || ReferenceEquals(state.Element, SongArtist)))
                rowEnabled = false;
            anyAdvancing |= ConfigureMarqueeText(state, rowEnabled && IsMarqueeRowVisible(state.Element), elementWidth);
        }

        if (SongLyricsPanel.Visibility == Visibility.Visible && !_lyricHighlightTimer.IsEnabled)
            ApplyInlinePreviewForeground();

        if (!anyAdvancing || progressOnly)
        {
            _marqueeTimer.Stop();
            return;
        }

        if (!_marqueeTimer.IsEnabled)
            _marqueeTimer.Start();
    }

    /// <summary>
    /// 按当前内容与可用宽度决定一个文本元素用哪种方式推进，并把该写回的属性写回。
    ///
    /// 正在按歌词时间轴推进的歌词行用跟随式（只丢弃已唱过的字，已唱段始终是窗口前缀）；擦亮层即使隐藏也沿用同一轨迹。
    /// 其余元素用轮转式（没有"唱到哪"的概念，循环滚动才能反复读到）。
    /// Decides how one text element advances for its current content and available width, and writes back the properties that belong to
    /// that decision.
    ///
    /// A lyric line advancing on its lyric timeline uses the follow mode, which only discards characters that are already sung and keeps
    /// the sung run as a prefix of the window. Hiding the highlight layer keeps this same trajectory. Everything else uses rotation,
    /// which loops because it has no notion of "how far the singing has reached".
    /// </summary>
    /// <param name="state">该元素的推进状态。/ Advance state of that element.</param>
    /// <param name="enabled">当前是否允许推进。/ Whether advancing is currently allowed.</param>
    /// <param name="availableWidth">可用宽度（DIP）。/ Available width in DIP.</param>
    /// <returns>该元素当前是否正在推进。/ Whether that element is currently advancing.</returns>
    private bool ConfigureMarqueeText(MarqueeTextState state, bool enabled, double availableWidth)
    {
        var element = state.Element;
        var available = double.IsFinite(availableWidth) ? Math.Max(0, availableWidth) : 0;
        // 应用写入的才是原文：只有当前文本不是我们上一次写进去的窗口时才重新捕获，否则会把窗口误当原文，
        // 于是每推进一轮内容就被缩掉一截。
        // Only what the application wrote counts as the content: it is re-captured when the current text is not the window written last
        // time, otherwise the window would be mistaken for the content and the text would shrink once per round.
        if (!string.Equals(element.Text, state.Window, StringComparison.Ordinal))
            state.Base = element.Text ?? string.Empty;

        state.Alignment = ResolveConfiguredAlignment(element);
        if (ReferenceEquals(element, SongLyrics) && SongLyricsPanel.Visibility == Visibility.Visible)
            state.Base = ResolveFittingLyricText(available);

        bool staticNext = ReferenceEquals(element, SongLyricsSecondary) && IsStaticNextLineSecondary;
        if (staticNext) state.Base = _secondaryLyric;
        state.RightToLeft = KineticLyricPresenter.UseRtlShaping(state.Base);
        bool anchorRight = staticNext && state.RightToLeft;
        if (ReferenceEquals(element, SongLyricsSecondary))
            element.HorizontalAlignment = anchorRight ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        var measured = MeasureMarqueeWidth(state);
        if (staticNext && measured > available)
            state.Alignment = state.RightToLeft ? TextAlignment.Right : TextAlignment.Left;
        var overflow = enabled && available > 0
            ? TaskbarExperiencePolicy.CalculateMarqueeOverflow(measured, available)
            : 0;
        var canScroll = !staticNext && overflow > 1 && state.Base.Length > 0;
        var lyricFrozenByPause = IsLyricMarqueeElement(element) && !BelievedPlaying;
        var followsTimeline = canScroll && IsFollowMarqueeElement(element);
        var heldProgress = followsTimeline && lyricFrozenByPause ? ResolveCurrentLyricProgress() : null;
        var following = followsTimeline && (_lyricTimelineActive || heldProgress.HasValue ||
            FollowOnProgressTick && _currentLyricLine != null ||
            state.Following && ResolveCurrentLyricProgress().HasValue);
        var advancing = canScroll && !lyricFrozenByPause && !FollowOnProgressTick;
        var showingWindow = advancing || following;
        // Pause stops the frame clock without changing the displayed window's identity.
        var readingKey = IsFollowMarqueeElement(element) ? $"{_currentLyricLine?.Start:R}|{state.Base}" : state.Base;
        var key = $"{showingWindow}|{following}|{readingKey}";
        bool restart = !string.Equals(state.Key, key, StringComparison.Ordinal);
        if (restart)
        {
            // Content and mode changes restart reading; resizing alone preserves the reading position and pause.
            state.Key = key;
            state.Position = 0;
            // -1 表示"还没有写过窗口"：下一帧一定会重写窗口文字，不会把上一行的窗口留在屏幕上。
            // A value of minus one means "no window written yet", so the next frame always rewrites the window text instead of leaving the
            // previous line's window on screen.
            state.WindowStart = -1;
            state.OffsetDip = 0;
            state.RevealWidth = 0;
            state.LeadIn = MarqueeTiming.LeadInDuration;
        }

        state.AvailableWidth = available;
        state.Following = following;
        state.Advancing = advancing;
        if (!showingWindow)
        {
            state.PausedTimelinePosition = null;
            state.Position = 0;
            state.WindowStart = -1;
            state.OffsetDip = 0;
            state.RevealWidth = 0;
            state.Window = state.Base;
            state.PrefixWidths = null;
            state.PrefixKey = null;
            state.SungPosition = 0;
            state.SungWidthDip = 0;
            state.WindowWidthDip = 0;
            if (!string.Equals(element.Text, state.Base, StringComparison.Ordinal))
                element.Text = state.Base;
            if (IsFittingPreview(state))
                ApplyPreviewTypeSize();
            // 放得下时保持用户设置的裁剪提示；在横向任务栏上文字或内联预览溢出时改用右侧渐隐溶解，避免生硬的省略号。
            // When it fits, keep the configured trimming; on a horizontal taskbar, overflowing text or inline previews
            // drop the hard ellipsis and dissolve softly under the container's right-edge fade mask.
            // A four-second game notice stays still. End on a whole glyph
            // before the artist rather than dissolving half a word into it.
            bool overflowsRight = !_trackNotice && available > 24 && measured > available + 1;
            bool dissolveOverflow = _currentMode == WindowMode.Taskbar &&
                                    !_isVertical &&
                                    !SystemParameters.HighContrast &&
                                    overflowsRight &&
                                    (ReferenceEquals(element, SongLyrics) || ReferenceEquals(element, SongTitle) && SettingsManager.Current.TaskbarExperience.ScrollLongTitles);
            // A subpixel overhang can cross the scroll threshold during a resize. Keep
            // the native lyric intact there too; an ellipsis would replace its last glyph.
            bool clipLyric = enabled && IsFollowMarqueeElement(element) && !SystemParameters.HighContrast;
            var targetTrimming = staticNext || dissolveOverflow || clipLyric ? TextTrimming.None : TextTrimming.CharacterEllipsis;
            if (element.TextTrimming != targetTrimming)
                element.TextTrimming = targetTrimming;
            // WPF clips an overflowing single-line TextBlock at its physical left edge even
            // with TextAlignment.Right. Give the RTL line its natural width and anchor its box.
            double textWidth = anchorRight ? Math.Max(Math.Ceiling(measured), available) : available;
            if (Math.Abs(element.Width - textWidth) > 0.01)
                element.Width = textWidth;
            if (element.TextAlignment != state.Alignment)
                element.TextAlignment = state.Alignment;
            foreach (var (mirrored, _) in state.MirroredLayers)
            {
                if (!string.Equals(mirrored.Text, state.Base, StringComparison.Ordinal))
                    mirrored.SetCurrentValue(TextBlock.TextProperty, state.Base);
                if (mirrored.TextTrimming != targetTrimming)
                    mirrored.SetCurrentValue(TextBlock.TextTrimmingProperty, targetTrimming);
                if (Math.Abs(mirrored.Width - available) > 0.01)
                    mirrored.SetCurrentValue(FrameworkElement.WidthProperty, available);
                if (mirrored.TextAlignment != state.Alignment)
                    mirrored.SetCurrentValue(TextBlock.TextAlignmentProperty, state.Alignment);
            }
            ApplyMarqueeOffset(state);
            UpdateOverflowEdgeFade(state, available, overflowsLeft: false, overflowsRight && dissolveOverflow);
            return false;
        }

        // Build the table only for overflowing text. Position-only updates reuse the shaped line.
        if (restart || state.PrefixWidths is null || state.PrefixKey != state.MeasureKey)
        {
            state.PrefixKey = state.MeasureKey;
            state.PrefixWidths = MeasureMarqueePrefixes(
                following ? state.Base : MarqueeRotationPolicy.BuildSource(state.Base), element);
        }
        state.ContentWidth = measured;
        if (UsesCapsuleInkEnd(state)) state.DevicePixelScale = ResolveDevicePixelScale(element);
        if (following)
        {
            if (lyricFrozenByPause)
            {
                // Capture the first confirmed pause as the seek baseline. A lagging playing
                // report can still arrive after the local pause action.
                bool confirmedPause = !_transportPlayback.IsActive && !_snapshot.IsPlaying;
                bool pausedSeek = confirmedPause && state.PausedTimelinePosition is { } held &&
                    Math.Abs(_snapshot.Position - held) > 0.05;
                if (restart || pausedSeek)
                    AdvanceFollow(state, alignToTimeline: true);
                else
                    PresentFollowWindow(state);
                if (confirmedPause && (pausedSeek || state.PausedTimelinePosition is null))
                    state.PausedTimelinePosition = _snapshot.Position;
                return false;
            }

            state.PausedTimelinePosition = null;
            // 跟随式的位置、位移与裁剪宽度都按宽度求解，因此这里直接走一帧：擦亮帧（33 ms）可能先于第一帧推进（16 ms）到来，
            // 先算一次可以让头一帧就停在正确的位置上，而不是先显示原文开头。
            // The follow mode solves its position, offset, and clip width by width, so one frame is taken right here: the reveal frame
            // (33 ms) can arrive before the first advance frame (16 ms), and doing it here puts the line at the right place immediately
            // instead of showing the content's head first.
            AdvanceFollow(state, alignToTimeline: restart || _skipCapsuleLineEntrance);
            return true;
        }

        state.PausedTimelinePosition = null;
        PresentRotationWindow(state, force: true);
        return true;
    }

    /// <summary>
    /// 元素上显示的还是不是我们最后写进去的那个窗口。应用会在两次推进之间改写文字（歌词呈现、标题更新），
    /// 那时必须立刻重写窗口：否则屏幕上的文字会被整行原文顶掉、跳回行首，直到下一次"整数位置跨过"才恢复。
    /// Whether the element still shows the window written last time. The application rewrites the text between frames (lyric presentation,
    /// title updates), and the window has to be rewritten at once: otherwise the whole line replaces it, the text on screen snaps back to the
    /// line's head, and it only recovers at the next integer position crossing.
    /// </summary>
    /// <param name="state">该元素的推进状态。/ Advance state of that element.</param>
    private static bool ShowsMarqueeWindow(MarqueeTextState state) =>
        string.Equals(state.Element.Text, state.Window, StringComparison.Ordinal);

    /// <summary>该元素是否可使用歌词时间轴跟随推进。/ Whether the element can follow the lyric timeline.</summary>
    /// <param name="element">文本元素。/ Text element.</param>
    private bool IsFollowMarqueeElement(TextBlock element) =>
        ReferenceEquals(element, SongLyrics) || (
        ReferenceEquals(element, SongLyricsSecondary) && !string.IsNullOrWhiteSpace(_secondaryLyric) &&
        (_secondaryLyric == _translatedLyric || _secondaryLyric == _romanizedLyric));

    private void FollowVisibleLyricsFromProgress()
    {
        if (_lyricTransitionPending || !FollowOnProgressTick) return;
        foreach (var state in _marqueeTexts)
            if (state.Following && IsFollowMarqueeElement(state.Element) && IsMarqueeRowVisible(state.Element))
                AdvanceFollow(state, alignToTimeline: true);
    }

    private bool UsesCapsuleInkEnd(MarqueeTextState state) => state.Following &&
        IsFollowMarqueeElement(state.Element) && state.ContentWidth - state.AvailableWidth > LyricFitTolerance;

    /// <summary>该元素是否是歌词行（两行都算）。/ Whether the element is a lyric row, either row.</summary>
    /// <param name="element">文本元素。/ Text element.</param>
    private bool IsLyricMarqueeElement(TextBlock element) =>
        ReferenceEquals(element, SongLyrics) || ReferenceEquals(element, SongLyricsSecondary);

    // Shape once, rather than reformatting text[..1], text[..2], ... on the UI thread
    // when playback starts or jumps near the end of a long line. WPF emits one or more
    // runs for fallback fonts. A cluster can span multiple UTF-16 units or multiple glyphs.
    internal static double[] MeasureMarqueePrefixes(string text, TextBlock element)
    {
        var widths = new double[text.Length + 1];
        if (text.Length == 0) return widths;
        var formatted = FormatMarqueeText(text, element);
        var drawing = new DrawingGroup();
        using (var context = drawing.Open()) context.DrawText(formatted, new Point());

        int index = 0;
        double width = 0;
        Visit(drawing);
        while (index < text.Length) widths[++index] = width;
        // Glyph advances are rounded separately. Keep the final edge aligned with layout.
        if (width > 0)
        {
            double scale = formatted.WidthIncludingTrailingWhitespace / width;
            for (int i = 1; i < widths.Length; i++) widths[i] *= scale;
        }
        return widths;

        void Visit(DrawingGroup group)
        {
            foreach (var part in group.Children)
            {
                if (part is DrawingGroup nested) Visit(nested);
                if (part is not GlyphRunDrawing glyphs) continue;
                var run = glyphs.GlyphRun;
                var advances = run.AdvanceWidths;
                var clusters = run.ClusterMap;
                int count = clusters?.Count ?? advances.Count;
                for (int start = 0; start < count && index < text.Length;)
                {
                    int glyph = clusters?[start] ?? start;
                    int end = start + 1;
                    while (end < count && clusters?[end] == glyph) end++;
                    int limit = end < count ? clusters?[end] ?? end : advances.Count;
                    double previous = width;
                    for (; glyph < limit; glyph++) width += Math.Max(0, advances[glyph]);
                    for (int i = start; i < end && index < text.Length; i++)
                        widths[++index] = previous + (width - previous) * (i - start + 1) / (end - start);
                    start = end;
                }
            }
        }
    }

    /// <summary>
    /// 把一个正在推进的元素写成当前窗口。窗口文字与容器等宽并硬裁：推进期间不需要省略号（字符会依次进入窗口），
    /// 硬裁也让逐字擦亮的裁剪边界与可见字形一一对应。
    /// Writes one advancing element as its current window. The window text is exactly as wide as its container and hard-cut: an ellipsis
    /// is pointless while characters keep entering the window, and a hard cut keeps the reveal clip aligned with the visible glyphs.
    /// </summary>
    /// <param name="state">该元素的推进状态。/ Advance state of that element.</param>
    private void WriteMarqueeWindow(MarqueeTextState state)
    {
        var element = state.Element;
        var window = state.Following
            ? MarqueeFollowPolicy.BuildWindow(state.Base, state.WindowStart)
            : MarqueeRotationPolicy.BuildWindow(state.Base, state.WindowStart);
        state.Window = window;

        if (!string.Equals(element.Text, state.Window, StringComparison.Ordinal))
            element.Text = state.Window;

        if (element.TextTrimming != TextTrimming.None)
            element.TextTrimming = TextTrimming.None;

        if (Math.Abs(element.Width - state.AvailableWidth) > 0.01)
            element.Width = state.AvailableWidth;

        // 窗口比容器宽时，居中或右对齐会把开头推出容器，窗口就不再是"从头开始"；推进期间统一按左对齐渲染，
        // 停止推进时由 ApplyMarqueeLayout 按设置恢复用户的对齐方式。
        // When the window is wider than its container, centring or right alignment would push its head outside and the window would no
        // longer read as "starting from the beginning"; while advancing it is rendered left-aligned, and ApplyMarqueeLayout restores the
        // user's alignment from the settings once advancing stops.
        var alignment = state.RightToLeft ? TextAlignment.Right : TextAlignment.Left;
        if (element.TextAlignment != alignment)
            element.TextAlignment = alignment;

        foreach (var (mirrored, _) in state.MirroredLayers)
        {
            if (!string.Equals(mirrored.Text, state.Window, StringComparison.Ordinal))
                mirrored.SetCurrentValue(TextBlock.TextProperty, state.Window);
            if (mirrored.TextTrimming != TextTrimming.None)
                mirrored.SetCurrentValue(TextBlock.TextTrimmingProperty, TextTrimming.None);
            if (Math.Abs(mirrored.Width - state.AvailableWidth) > 0.01)
                mirrored.SetCurrentValue(FrameworkElement.WidthProperty, state.AvailableWidth);
            if (mirrored.TextAlignment != alignment)
                mirrored.SetCurrentValue(TextBlock.TextAlignmentProperty, alignment);
        }

        state.DevicePixelScale = ResolveDevicePixelScale(element);
        ApplyMarqueeOffset(state);
    }

    /// <summary>该元素所在显示器的 DPI 缩放，用于把小数位移对齐到设备像素；取不到时按 1 处理。/ DPI scale of the display the element is on, used to snap the fractional offset to device pixels, or one when it cannot be read.</summary>
    /// <param name="element">文本元素。/ Text element.</param>
    private static double ResolveDevicePixelScale(Visual element)
    {
        var scale = VisualTreeHelper.GetDpi(element).DpiScaleX;
        return double.IsFinite(scale) && scale > 0 ? scale : 1;
    }

    /// <summary>
    /// 把位置的小数部分写进渲染变换：窗口字符串只在整数位置跨过时改写，小数部分由连续的位移补上，滚动因此是连续的。
    /// 位移与行进速度同出前缀宽度表（`OffsetDip`），因此"这个字已经移出多少"与"这个字有多宽"永远一致，跨字符边界不会跳。
    /// 歌词两层各有一个变换实例，每帧写同一个位移，亮区因此与字形一起移动。
    /// Writes the fractional part of the position into the render transform: the window string is rewritten only when the integer position
    /// crosses, and the fraction becomes a continuous translation, which is what makes the scroll smooth. The offset and the travel speed come
    /// from the same prefix-width table (`OffsetDip`), so "how much of this character has left" always matches "how wide this character is" and
    /// nothing jumps at a character boundary. Each lyric layer has its own transform instance, written with the same offset every frame, so the
    /// reveal moves with the glyphs.
    /// </summary>
    /// <param name="state">该元素的推进状态。/ Advance state of that element.</param>
    private void ApplyMarqueeOffset(MarqueeTextState state)
    {
        bool showingWindow = state.Advancing || state.Following;
        var offset = showingWindow ? state.OffsetDip : 0;
        if (!double.IsFinite(offset))
            offset = 0;

        // 位移对齐到设备像素：字形压在半个像素上会丢掉 ClearType 而发虚，而每帧一个设备像素的步进在 60 fps 下同样是连续的。
        // Snap the offset to whole device pixels: a glyph sitting on a half pixel loses ClearType and looks soft, while a step of one
        // device pixel per frame is just as continuous at 60 fps.
        offset = SnapToDevicePixel(offset, state.DevicePixelScale);

        WriteMarqueeOffset(state.Transform, state.RightToLeft ? -offset : offset);
        if (ReferenceEquals(state.Element, SongLyrics))
            PositionCapsuleGlyphs(state);
        foreach (var (_, transform) in state.MirroredLayers)
        {
            WriteMarqueeOffset(transform, state.RightToLeft ? -offset : offset);
        }

        if (showingWindow)
        {
            bool overflowsLeft = state.WindowStart > 0 || state.OffsetDip < -0.5;
            if (state.Following && state.ContentWidth - state.AvailableWidth <= LyricFitTolerance)
                overflowsLeft = false;
            bool usesInkEnd = UsesCapsuleInkEnd(state);
            double viewportWidth = usesInkEnd ? SnapToDevicePixel(state.AvailableWidth, state.DevicePixelScale) : state.AvailableWidth;
            double right = state.WindowWidthDip + (usesInkEnd ? offset + state.TrailingInkOverhang : state.OffsetDip - 1);
            bool overflowsRight = !state.Following || right > viewportWidth;
            UpdateOverflowEdgeFade(state, viewportWidth, state.RightToLeft ? overflowsRight : overflowsLeft, state.RightToLeft ? overflowsLeft : overflowsRight);
        }
    }

    private void UpdateOverflowEdgeFade(MarqueeTextState state, double availableWidth, bool overflowsLeft, bool overflowsRight)
    {
        Border? container = ReferenceEquals(state.Element, SongLyrics) ? SongLyricsContainer
            : ReferenceEquals(state.Element, SongTitle) ? SongTitleContainer
            : null;
        if (container is null)
            return;

        bool active = _currentMode == WindowMode.Taskbar &&
                      !_isVertical &&
                      !SystemParameters.HighContrast &&
                      double.IsFinite(availableWidth) &&
                      availableWidth > 24 &&
                      (overflowsLeft || overflowsRight);
        double quantizedWidth = active ? Math.Ceiling(availableWidth / 16.0) * 16.0 : 0;
        bool left = active && overflowsLeft;
        bool right = active && overflowsRight;

        if (Math.Abs(state.FadeMaskWidth - quantizedWidth) < 0.01 &&
            state.FadeMaskLeft == left &&
            state.FadeMaskRight == right)
        {
            return;
        }

        state.FadeMaskWidth = quantizedWidth;
        state.FadeMaskLeft = left;
        state.FadeMaskRight = right;

        if (!active)
        {
            if (container.OpacityMask is not null)
                container.OpacityMask = null;
            return;
        }

        double leftStop = left ? Math.Clamp(Math.Min(8.0, quantizedWidth * 0.06) / quantizedWidth, 0.01, 0.25) : 0.0;
        double rightStop = right ? Math.Clamp(1.0 - Math.Min(10.0, quantizedWidth * 0.075) / quantizedWidth, 0.78, 0.99) : 1.0;

        var mask = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0)
        };
        if (left)
        {
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.0));
            mask.GradientStops.Add(new GradientStop(Colors.White, leftStop));
        }
        else
        {
            mask.GradientStops.Add(new GradientStop(Colors.White, 0.0));
        }
        if (right)
        {
            mask.GradientStops.Add(new GradientStop(Colors.White, rightStop));
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.0));
        }
        else
        {
            mask.GradientStops.Add(new GradientStop(Colors.White, 1.0));
        }
        mask.Freeze();
        container.OpacityMask = mask;
    }

    /// <summary>把位移对齐到设备像素。/ Snaps an offset to whole device pixels.</summary>
    /// <param name="offset">位移（DIP）。/ Offset in DIP.</param>
    /// <param name="scale">该元素所在显示器的 DPI 缩放。/ DPI scale of the display the element is on.</param>
    private static double SnapToDevicePixel(double offset, double scale) =>
        double.IsFinite(scale) && scale > 0 ? Math.Round(offset * scale) / scale : offset;

    /// <summary>把一个变换的位移写成目标值；变换不存在或已经一致时不做任何事。/ Writes one transform's offset, doing nothing when there is no transform or it already matches.</summary>
    /// <param name="transform">目标变换。/ Target transform.</param>
    /// <param name="offset">位移（DIP）。/ Offset in DIP.</param>
    private static void WriteMarqueeOffset(TranslateTransform? transform, double offset)
    {
        if (transform is not null && Math.Abs(transform.X - offset) > 0.01)
            transform.X = offset;
    }

    /// <summary>
    /// 读取按歌词时间轴跟随的主歌词行窗口：窗口内已唱段的裁剪宽度与窗口整体宽度。没有启用跟随时返回 false，
    /// 调用方按整行前缀换算擦亮。
    /// Reads the window of the main lyric line that follows its timeline: the clip width of the sung run inside it and the window's total
    /// width. Returns false when the follow mode is off, in which case the caller converts the reveal from the whole line instead.
    /// </summary>
    /// <param name="sungWidthDip">窗口内已唱段的宽度（DIP）。/ Width of the sung run inside the window, in DIP.</param>
    /// <param name="windowWidthDip">当前窗口的整体宽度（DIP），用于换算字形内缩。/ Total width of the current window in DIP, used to convert the glyph inset.</param>
    /// <param name="contentPosition">原文中已唱到的位置（字符，可含小数）。/ Sung position in the content, in possibly fractional characters.</param>
    /// <param name="contentLength">原文的字符数。/ Content length in characters.</param>
    internal bool TryGetFollowWindow(
        out double sungWidthDip,
        out double windowWidthDip,
        out double contentPosition,
        out int contentLength)
    {
        foreach (var state in _marqueeTexts)
        {
            if (!ReferenceEquals(state.Element, SongLyrics) || !state.Following)
                continue;

            sungWidthDip = state.SungWidthDip;
            windowWidthDip = state.WindowWidthDip;
            contentPosition = state.SungPosition;
            contentLength = state.Base.Length;
            return true;
        }

        sungWidthDip = 0;
        windowWidthDip = 0;
        contentPosition = 0;
        contentLength = 0;
        return false;
    }

    /// <summary>
    /// 停留结束后按固定距离轮转，主歌词按演唱进度跟随。
    /// Rotate by a fixed distance after the lead-in. Follow the sung position on the primary lyric.
    /// </summary>
    private void AdvanceMarqueeStep()
    {
        using var operation = new UiFreezeWatchdog.Operation("Taskbar.Marquee");
        if (!CanAdvanceMarquee || _marqueeTexts.Any(state => state.Advancing && !IsMarqueeRowVisible(state.Element)))
        {
            _marqueeTimer.Stop();
            ReapplyLyricMarquee();
            return;
        }

        var anyAdvancing = false;
        foreach (var state in _marqueeTexts)
        {
            if (!state.Advancing)
                continue;
            if (state.Following && !BelievedPlaying)
            {
                state.Advancing = false;
                continue;
            }

            anyAdvancing = true;
            // 起读停留只属于轮转式：跟随式的位置由亮区决定，等一拍会让亮区先跑出窗口。
            // The lead-in pause belongs to the rotation mode only: a follow window's position is decided by the reveal, and waiting a beat
            // would let the reveal leave the window first.
            if (!state.Following && state.LeadIn > TimeSpan.Zero)
            {
                state.LeadIn -= MarqueeTiming.FrameInterval;
                if (state.LeadIn < TimeSpan.Zero)
                {
                    state.LeadIn = TimeSpan.Zero;
                }

                continue;
            }

            if (state.Following)
            {
                AdvanceFollow(state);
                continue;
            }

            AdvanceRotation(state);
        }

        if (!anyAdvancing)
            _marqueeTimer.Stop();
    }

    private void AdvanceRotation(MarqueeTextState state)
    {
        var widths = state.PrefixWidths;
        if (widths is null || widths[^1] <= 0) return;

        // Advance in pixels. A zero-width mark must not pin the timer to the same character forever.
        state.Position = AdvanceRotationPosition(widths, state.Position);
        PresentRotationWindow(state, force: false);
    }

    internal static double AdvanceRotationPosition(double[] widths, double position)
    {
        int length = widths.Length - 1;
        double previous = MarqueeFollowPolicy.ResolveWidthAt(widths, length, position);
        double next = (previous + MarqueeTiming.DipPerFrame) % widths[^1];
        return MarqueeFollowPolicy.ResolvePositionAtWidth(widths, length, next);
    }

    private void PresentRotationWindow(MarqueeTextState state, bool force)
    {
        int start = (int)Math.Floor(state.Position);
        if (start < state.Base.Length)
            start = MarqueeTextBoundary.SnapBackward(state.Base, start);
        var widths = state.PrefixWidths;
        var measured = state.PrefixMeasuredCharacters;
        state.OffsetDip = MarqueeFollowPolicy.ResolveWidthAt(widths, measured, start) -
                          MarqueeFollowPolicy.ResolveWidthAt(widths, measured, state.Position);
        if (force || start != state.WindowStart || !ShowsMarqueeWindow(state))
        {
            state.WindowStart = start;
            WriteMarqueeWindow(state);
        }
        else
        {
            ApplyMarqueeOffset(state);
        }
    }

    /// <summary>
    /// 跟随式的一帧：按**宽度**求解窗口位置——已唱段有多宽，就把窗口左移到"亮区停在容器的 80% 处"。
    ///
    /// 位置因此只取决于亮区（对亮区单调），不会与"窗口内还能放下几个字"互相追赶；那正是混排长歌词抖动的原因。
    /// 位移与裁剪宽度同出一张前缀宽度表，所以亮区边界、字形与窗口位置三者始终一致。
    /// One follow frame: the window position is solved by **width** — however wide the sung run is, the window slides left until the reveal
    /// rests at 80% of the container.
    ///
    /// The position therefore depends only on the reveal (it is monotone in it) and never chases "how many characters still fit", which is
    /// exactly what used to make long mixed-width lyric lines jitter. The offset and the clip width come from the same prefix-width table,
    /// so the reveal edge, the glyphs, and the window position always agree.
    /// </summary>
    /// <param name="state">该元素的推进状态。/ Advance state of that element.</param>
    private void AdvanceFollow(MarqueeTextState state, bool alignToTimeline = false)
    {
        var contentLength = state.Base.Length;
        var progress = ResolveCurrentLyricProgress();
        var sung = progress is null ? 0 : MarqueeFollowPolicy.ResolveSungPosition(progress.Value, contentLength);
        state.SungPosition = sung;

        var measured = state.PrefixMeasuredCharacters;
        var widths = state.PrefixWidths;

        // 播放位置来自播放器上报的时间轴，很多播放器按整秒上报，于是外推值每秒会被修正回退一次。
        // 呈现层只承认前进，并且每帧最多追赶一小段，因此整块文字不会跟着上报的回退往回跳，也不会被一次台阶整块推走。
        // The playback position comes from the player's reported timeline, and many players report whole seconds, so the extrapolated value is
        // corrected backwards once per second. The presentation only accepts forward motion and catches up by a bounded amount per frame, so
        // the line never jumps backwards with a report and never gets pushed a whole step at once either.
        var rawWidth = MarqueeFollowPolicy.ResolveWidthAt(widths, measured, sung);
        state.RevealWidth = alignToTimeline ? rawWidth : MarqueeFollowPolicy.ResolveRevealWidth(
            state.RevealWidth,
            rawWidth,
            MarqueeFollowPolicy.MaximumRevealAdvanceEm * state.Element.FontSize);
        PresentFollowWindow(state);
    }

    private void PresentFollowWindow(MarqueeTextState state)
    {
        var contentLength = state.Base.Length;
        var measured = state.PrefixMeasuredCharacters;
        var widths = state.PrefixWidths;
        var revealedWidth = state.RevealWidth;
        // Stop once the final ink fits. Its right edge can extend beyond the advance width,
        // and the stationary WPF viewport can lose a fraction of a DIP to pixel rounding.
        bool usesInkEnd = UsesCapsuleInkEnd(state);
        double viewportWidth = usesInkEnd ? SnapToDevicePixel(state.AvailableWidth, state.DevicePixelScale) : state.AvailableWidth;
        double contentEnd = state.ContentWidth + (usesInkEnd ? state.TrailingInkOverhang + 0.5 / state.DevicePixelScale : 0);
        var overflow = Math.Max(0, contentEnd - viewportWidth);
        var dropped = Math.Min(overflow, MarqueeFollowPolicy.ResolveDroppedWidth(revealedWidth, state.AvailableWidth));
        state.Position = MarqueeFollowPolicy.ResolvePositionAtWidth(widths, measured, dropped);

        var windowStart = MarqueeFollowPolicy.SnapStart(
            state.Base,
            (int)Math.Floor(state.Position),
            Math.Max(0, contentLength - 1));
        windowStart = MarqueeTextBoundary.SnapBackward(state.Base, windowStart);
        var windowLeftWidth = MarqueeFollowPolicy.ResolveWidthAt(widths, measured, windowStart);
        state.OffsetDip = -(MarqueeFollowPolicy.ResolveWidthAt(widths, measured, state.Position) - windowLeftWidth);
        if (usesInkEnd && overflow > 0 && dropped == overflow)
            state.OffsetDip = Math.Floor(state.OffsetDip * state.DevicePixelScale) / state.DevicePixelScale;
        state.SungWidthDip = revealedWidth - windowLeftWidth;
        state.WindowWidthDip = state.ContentWidth - windowLeftWidth;

        if (windowStart != state.WindowStart ||
            !ShowsMarqueeWindow(state) ||
            Math.Abs(state.Element.Width - state.AvailableWidth) > 0.01 ||
            state.Element.TextAlignment != (state.RightToLeft ? TextAlignment.Right : TextAlignment.Left))
        {
            state.WindowStart = windowStart;
            WriteMarqueeWindow(state);
            return;
        }

        ApplyMarqueeOffset(state);
    }

    /// <summary>
    /// 停止推进并把每个元素还原成应用写入的原文、取消位移，同时恢复用户设置的对齐方式。悬停进入、切换模式与卸载都走这里，
    /// 因为"还原"必须与"停止计时器"是同一件事，否则屏幕上会留下一段被推进过的文字。
    /// Stops advancing, restores every element to the content the application wrote, clears the offset, and restores the configured
    /// alignment. Hover entry, mode switches, and unloading all go through here, because restoring and stopping the timer have to be one
    /// operation — otherwise an advanced window would be left on screen.
    /// </summary>
    private void StopMarqueeAnimations()
    {
        _marqueeTimer.Stop();
        foreach (var state in _marqueeTexts)
        {
            state.Key = string.Empty;
            state.Position = 0;
            state.WindowStart = -1;
            state.OffsetDip = 0;
            state.RevealWidth = 0;
            state.LeadIn = MarqueeTiming.LeadInDuration;
            state.Advancing = false;
            state.Following = false;
            state.PausedTimelinePosition = null;
            state.Window = state.Base;
            state.PrefixWidths = null;
            state.PrefixKey = null;
            state.SungPosition = 0;
            state.SungWidthDip = 0;
            state.WindowWidthDip = 0;
            if (!string.Equals(state.Element.Text, state.Base, StringComparison.Ordinal))
                state.Element.Text = state.Base;
            if (state.Element.TextTrimming != TextTrimming.CharacterEllipsis)
                state.Element.TextTrimming = TextTrimming.CharacterEllipsis;
            if (state.Element.TextAlignment != state.Alignment)
                state.Element.TextAlignment = state.Alignment;
            foreach (var (mirrored, _) in state.MirroredLayers)
            {
                if (!string.Equals(mirrored.Text, state.Base, StringComparison.Ordinal))
                    mirrored.SetCurrentValue(TextBlock.TextProperty, state.Base);
                if (mirrored.TextTrimming != TextTrimming.CharacterEllipsis)
                    mirrored.SetCurrentValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
                if (mirrored.TextAlignment != state.Alignment)
                    mirrored.SetCurrentValue(TextBlock.TextAlignmentProperty, state.Alignment);
            }
            ApplyMarqueeOffset(state);
            UpdateOverflowEdgeFade(state, 0, overflowsLeft: false, overflowsRight: false);
        }
    }

    /// <summary>
    /// 把设置里的对齐方式写到元素上，但**正在推进**的元素除外：推进期间窗口必须保持左对齐，否则开头会被推出容器，
    /// 而停止推进时跑马灯自己会按设置恢复。悬停进入会重跑一次体验设置，因此这里必须让路。
    /// Writes the configured alignment onto an element, except while that element is advancing: an advancing window has to stay
    /// left-aligned or its head leaves the container, and the marquee restores the configured value once it stops. Hover entry re-runs the
    /// experience settings, so this has to yield.
    /// </summary>
    /// <param name="element">文本元素。/ Text element.</param>
    /// <param name="alignment">设置里的对齐方式。/ Alignment from the settings.</param>
    private void ApplyConfiguredTextAlignment(TextBlock element, TextAlignment alignment)
    {
        foreach (var state in _marqueeTexts)
        {
            if (ReferenceEquals(state.Element, element))
            {
                if (state.Advancing || state.Following)
                    return;
                foreach (var (mirrored, _) in state.MirroredLayers)
                {
                    if (mirrored.TextAlignment != alignment)
                        mirrored.SetCurrentValue(TextBlock.TextAlignmentProperty, alignment);
                }
                break;
            }
        }

        if (element.TextAlignment != alignment)
            element.TextAlignment = alignment;
    }

    /// <summary>
    /// 该元素在设置里配置的对齐方式。推进期间渲染按左对齐，结束后必须回到设置里的值，
    /// 因此这里读设置而不是读元素（元素上那个值可能已经被推进覆盖）。
    /// The alignment configured in the settings for that element. Advancing renders left-aligned and has to return to the configured value
    /// afterwards, so this reads the settings rather than the element, whose own value may already have been overwritten.
    /// </summary>
    /// <param name="element">文本元素。/ Text element.</param>
    private TextAlignment ResolveConfiguredAlignment(TextBlock element)
    {
        if (ReferenceEquals(element, SongLyrics) ||
            ReferenceEquals(element, SongLyricsHighlight) ||
            ReferenceEquals(element, SongLyricsActiveGlow) ||
            ReferenceEquals(element, SongLyricsSecondary))
        {
            return SettingsManager.Current.LyricsTextAlignment switch
            {
                LyricsTextAlignment.Left => TextAlignment.Left,
                LyricsTextAlignment.Right => TextAlignment.Right,
                _ => TextAlignment.Center
            };
        }

        return SettingsManager.Current.TaskbarExperience.Normalize().MediaTextAlignment switch
        {
            TaskbarMediaTextAlignment.Center => TextAlignment.Center,
            TaskbarMediaTextAlignment.Right => TextAlignment.Right,
            _ => TextAlignment.Left
        };
    }

    /// <summary>
    /// 一个文本元素的推进状态：应用写入的原文、我们最后写进去的窗口、连续位置与窗口度量缓存。
    /// Advance state of one text element: the content the application wrote, the window written last time, the continuous position, and
    /// the window's cached metrics.
    /// </summary>
    private readonly record struct MarqueeMeasureKey(string Text, FontFamily FontFamily, FontStyle Style,
        FontWeight Weight, FontStretch Stretch, double FontSize, double PixelsPerDip, string Culture);

    private double MeasureMarqueeWidth(MarqueeTextState state)
    {
        if (string.IsNullOrEmpty(state.Base)) return 0;
        if (IsFittingPreview(state)) return _inlinePairWidth;
        var element = state.Element;
        var key = new MarqueeMeasureKey(state.Base, element.FontFamily, element.FontStyle,
            element.FontWeight, element.FontStretch, element.FontSize, VisualTreeHelper.GetDpi(element).PixelsPerDip,
            Translations.ActiveCulture.Name);
        if (state.MeasureKey != key)
        {
            state.MeasureKey = key;
            var formatted = FormatMarqueeText(state.Base, element);
            state.MeasuredWidth = formatted.WidthIncludingTrailingWhitespace;
            state.TrailingInkOverhang = IsLyricMarqueeElement(element)
                ? Math.Max(0, formatted.Width + formatted.OverhangTrailing - state.MeasuredWidth)
                : 0;
        }
        return state.MeasuredWidth;
    }

    private sealed class MarqueeTextState(TextBlock element)
    {
        /// <summary>被推进的文本元素。/ The advanced text element.</summary>
        public TextBlock Element { get; } = element;

        /// <summary>小数位移用的渲染变换；歌词镜像层另持独立实例，每帧写同一个值。 / Render transform carrying the fractional offset.</summary>
        public TranslateTransform Transform { get; } = new();

        /// <summary>需要跟着一起位移的镜像层变换与元素列表（歌词高亮层、强光扫掠层）。/ Mirrored layers (highlight, active glow).</summary>
        public List<(TextBlock Element, TranslateTransform Transform)> MirroredLayers { get; } = new();

        /// <summary>应用写入的原文。/ Content written by the application.</summary>
        public string Base { get; set; } = string.Empty;
        public bool RightToLeft { get; set; }

        /// <summary>我们最后写进去的窗口文字。/ Window text written last time.</summary>
        public string Window { get; set; } = string.Empty;

        /// <summary>决定是否需要重启推进的一致性键。/ Consistency key deciding whether advancing has to restart.</summary>
        public string Key { get; set; } = string.Empty;

        /// <summary>连续位置（字符）：轮转式按窗口长度回绕，跟随式是原文里的起点。/ Continuous position in characters: wrapped by the window length in the rotation mode and the content start in the follow mode.</summary>
        public double Position { get; set; }

        /// <summary>当前窗口字符串对应的整数位置；-1 表示"还没有写过窗口"。/ Integer position behind the current window string, where minus one means no window written yet.</summary>
        public int WindowStart { get; set; } = -1;

        /// <summary>起读停留的剩余时间（只对轮转式有效）。/ Remaining lead-in time, which only the rotation mode uses.</summary>
        public TimeSpan LeadIn { get; set; } = MarqueeTiming.LeadInDuration;

        /// <summary>该元素当前是否正在推进。/ Whether that element is currently advancing.</summary>
        public bool Advancing { get; set; }

        /// <summary>该元素是否使用跟随式。/ Whether that element uses the follow mode.</summary>
        public bool Following { get; set; }

        public double? PausedTimelinePosition { get; set; }

        /// <summary>当前可用宽度（DIP）。/ Current available width in DIP.</summary>
        public double AvailableWidth { get; set; }

        /// <summary>该元素所在显示器的 DPI 缩放，用于把小数位移对齐到设备像素（窗口每次变化时刷新）。/ DPI scale of the display the element is on, used to snap the fractional offset to device pixels; refreshed whenever the window changes.</summary>
        public double DevicePixelScale { get; set; } = 1;

        /// <summary>设置里配置的对齐方式。/ Alignment configured in the settings.</summary>
        public TextAlignment Alignment { get; set; } = TextAlignment.Left;

        // The prefix table and the measured line must use the same typeface, culture and DPI.
        public double[]? PrefixWidths { get; set; }
        public int PrefixMeasuredCharacters => (PrefixWidths?.Length ?? 1) - 1;
        public MarqueeMeasureKey? PrefixKey { get; set; }

        /// <summary>原文的整体宽度（DIP），用于换算窗口总宽度。/ Total width of the content in DIP, used for the window's overall width.</summary>
        public double ContentWidth { get; set; }
        public MarqueeMeasureKey? MeasureKey { get; set; }
        public double MeasuredWidth { get; set; }
        public double TrailingInkOverhang { get; set; }

        /// <summary>跟随式的位移（DIP）：窗口位置到整数起点之间的宽度。/ Offset of the follow mode in DIP, which is the width between the exact window position and its integer start.</summary>
        public double OffsetDip { get; set; }

        /// <summary>呈现层使用的已唱宽度（DIP）：只前进，每帧最多追赶一小段，因此播放器上报的回退不会把整块文字带回去。/ Sung width used for presentation, in DIP: it only moves forward and catches up by a bounded amount per frame, so a backwards correction from the player's reported timeline never drags the line back.</summary>
        public double RevealWidth { get; set; }

        /// <summary>跟随式里原文中已唱到的位置（字符，可含小数）。/ Sung position in the content for the follow mode, in possibly fractional characters.</summary>
        public double SungPosition { get; set; }

        /// <summary>跟随式里窗口内已唱段的裁剪宽度（DIP）。/ Clip width of the sung run inside the window, in DIP.</summary>
        public double SungWidthDip { get; set; }

        /// <summary>跟随式里窗口的整体宽度（DIP）。/ Total width of the follow window in DIP.</summary>
        public double WindowWidthDip { get; set; }

        public double FadeMaskWidth { get; set; }
        public bool FadeMaskLeft { get; set; }
        public bool FadeMaskRight { get; set; }
    }

    private static double MeasureTextWidth(string text, TextBlock source) =>
        MeasureTextWidthExact(text, source) + 4;

    /// <summary>
    /// 测量文字的自然宽度，不含跑马灯为折返预留的 4 DIP。
    /// Measures the natural text width without the 4 DIP the marquee reserves for its turn-around.
    ///
    /// 逐字擦亮需要这个不带补偿的宽度：裁剪边界按字形实际占用的宽度换算，多出来的 4 DIP 会让擦亮在行尾提前结束。
    /// Syllable highlighting needs the width without that compensation: the clip edge converts glyph width, and the extra 4 DIP
    /// would make the reveal finish before the end of the line.
    /// </summary>
    private static double MeasureTextWidthExact(string text, TextBlock source, double? fontSize = null) =>
        string.IsNullOrEmpty(text) ? 0 : FormatMarqueeText(text, source, fontSize).WidthIncludingTrailingWhitespace;

    private static FormattedText FormatMarqueeText(string text, TextBlock source, double? fontSize = null) =>
        new FormattedText(
            text,
            Translations.ActiveCulture,
            KineticLyricPresenter.UseRtlShaping(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            new Typeface(source.FontFamily, source.FontStyle, source.FontWeight, source.FontStretch),
            fontSize ?? source.FontSize,
            Brushes.Transparent,
            VisualTreeHelper.GetDpi(source).PixelsPerDip)
        {
            Trimming = TextTrimming.None
        };

    /// <summary>
    /// 入场动画：标题/艺术家变化时触发淡入和左滑效果。
    /// Entrance animation: fade-in and left-slide effect when title/artist changes.
    /// </summary>
    private void AnimateEntrance(bool immediate = false)
    {
        try
        {
            var motion = CurrentMotion;
            if (immediate || !motion.UseTransitions)
            {
                SongInfoStackPanel.BeginAnimation(OpacityProperty, null);
                SongInfoStackPanel.Opacity = _isTaskbarHoverVisible ? TaskbarCoveredOpacity : 1;
                if (SongInfoStackPanel.RenderTransform is TranslateTransform instantTransform)
                {
                    instantTransform.BeginAnimation(TranslateTransform.XProperty, null);
                    instantTransform.X = 0;
                }
                return;
            }

            var duration = motion.StandardDuration;
            var opacityAnimation = DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation
            {
                From = 0.0,
                To = _isTaskbarHoverVisible ? TaskbarCoveredOpacity : 1.0,
                Duration = duration,
                EasingFunction = CreateEaseOut()
            });
            var translateAnimation = DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation
            {
                From = -6,
                To = 0,
                Duration = duration,
                EasingFunction = CreateEaseOut()
            });

            SongInfoStackPanel.BeginAnimation(OpacityProperty, opacityAnimation);
            var translateTransform = new TranslateTransform();
            SongInfoStackPanel.RenderTransform = translateTransform;
            translateTransform.BeginAnimation(TranslateTransform.XProperty, translateAnimation);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private bool CanUseTaskbarComponentHover() =>
        _isConnected && _currentMode == WindowMode.Taskbar && !_isVertical;

    private bool CanShowDirectFullPanelHandle()
    {
        var experience = SettingsManager.Current.TaskbarExperience;
        return _isConnected &&
               _currentMode == WindowMode.Taskbar &&
               experience.FullPanelEntryVisible &&
               experience.FullLayerEnabled &&
               (_isVertical || (SongInfoStackPanel.Visibility == Visibility.Visible &&
                                SongInfoStackPanel.Width > 0 && !CanFitTaskbarHoverLayer(experience)));
    }

    // 文字槽缩短或唯一的进度条失效时，展开入口回到原位。/ Fall back to the direct handle if the hover strip has gone away.
    private void UpdateDirectFullPanelHandle()
    {
        bool available = CanShowDirectFullPanelHandle();
        var visibility = available ? Visibility.Visible : Visibility.Collapsed;
        if (TaskbarDirectFullPanelHandle.Visibility == visibility &&
            TaskbarDirectFullPanelHandle.IsHitTestVisible == available) return;
        TaskbarDirectFullPanelHandle.Visibility = visibility;
        TaskbarDirectFullPanelHandle.IsHitTestVisible = available;
        AnimateDirectFullPanelHandle(available && (SongInfoStackPanel.IsMouseOver || TaskbarDirectFullPanelHandle.IsMouseOver),
            immediate: true);
    }

    /// <summary>直接模糊并淡化原文字区域，悬停按钮作为独立兄弟元素保持清晰。</summary>
    private void AnimateSongInfoCovered(bool isCovered, bool immediate = false)
    {
        long version = ++_songInfoCoverVersion;
        if (isCovered && !CanUseTaskbarComponentHover())
            return;

        var motion = CurrentMotion;
        BlurEffect? blur = null;
        var needsBlur = motion.UseDecorativeEffects &&
                        (isCovered || SongInfoStackPanel.Effect is BlurEffect);
        if (needsBlur)
        {
            if (SongInfoStackPanel.Effect is not BlurEffect currentBlur || currentBlur.IsFrozen)
            {
                currentBlur = new BlurEffect
                {
                    Radius = 0,
                    KernelType = KernelType.Gaussian,
                    RenderingBias = RenderingBias.Performance
                };
                SongInfoStackPanel.Effect = currentBlur;
            }

            blur = currentBlur;
        }
        else if (SongInfoStackPanel.Effect is BlurEffect existingBlur)
        {
            // Effect 节点只要存在，文字就会一直被渲染到中间表面并失去字形保真度，
            // 因此不透明状态必须真正清空它，而不是留下一个半径为 0 的模糊。
            // While the effect node exists the text keeps rendering through an intermediate surface and loses glyph
            // fidelity, so the un-covered state must clear it instead of leaving a zero-radius blur behind.
            existingBlur.BeginAnimation(BlurEffect.RadiusProperty, null);
            SongInfoStackPanel.Effect = null;
        }

        var targetRadius = motion.UseDecorativeEffects && isCovered ? TaskbarCoveredBlurRadius : 0;
        var targetOpacity = isCovered ? TaskbarCoveredOpacity : 1;
        if (immediate || !motion.UseTransitions)
        {
            blur?.BeginAnimation(BlurEffect.RadiusProperty, null);
            SongInfoStackPanel.BeginAnimation(OpacityProperty, null);
            if (targetRadius > 0 && blur is not null)
                blur.Radius = targetRadius;
            else
                SongInfoStackPanel.Effect = null;
            SongInfoStackPanel.Opacity = targetOpacity;
            if (TaskbarRestProgress is not null)
            {
                TaskbarRestProgress.BeginAnimation(OpacityProperty, null);
                TaskbarRestProgress.Opacity = isCovered ? 0 : 1;
            }
            return;
        }

        var duration = isCovered ? motion.StandardDuration : motion.FastDuration;
        var easingMode = isCovered ? EasingMode.EaseOut : EasingMode.EaseInOut;
        if (blur is not null)
        {
            var radiusAnimation = DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation
            {
                To = targetRadius,
                Duration = duration,
                EasingFunction = easingMode == EasingMode.EaseOut ? CreateEaseOut() : CreateEaseInOut()
            });
            if (targetRadius <= 0)
            {
                // 恢复动画结束后立即移除 Effect 节点，让文字回到直接合成的清晰状态。
                // Remove the effect node when the un-cover animation ends so the text composites directly again.
                radiusAnimation.Completed += (_, _) =>
                {
                    // 快速重入时新的覆盖状态可能已经换上另一个模糊，只在仍由本次恢复持有该节点时才清空。
                    // A quick re-entry can already have installed another blur, so clear the node only while this
                    // un-cover still owns it.
                    if (version != _songInfoCoverVersion || !ReferenceEquals(SongInfoStackPanel.Effect, blur))
                        return;

                    blur.BeginAnimation(BlurEffect.RadiusProperty, null);
                    SongInfoStackPanel.Effect = null;
                };
            }

            blur.BeginAnimation(BlurEffect.RadiusProperty, radiusAnimation, HandoffBehavior.SnapshotAndReplace);
        }
        SongInfoStackPanel.BeginAnimation(OpacityProperty, DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation
        {
            To = targetOpacity,
            Duration = duration,
            EasingFunction = easingMode == EasingMode.EaseOut ? CreateEaseOut() : CreateEaseInOut()
        }), HandoffBehavior.SnapshotAndReplace);
        if (TaskbarRestProgress is not null)
        {
            TaskbarRestProgress.BeginAnimation(OpacityProperty, DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation
            {
                To = isCovered ? 0 : 1,
                Duration = duration,
                EasingFunction = easingMode == EasingMode.EaseOut ? CreateEaseOut() : CreateEaseInOut()
            }), HandoffBehavior.SnapshotAndReplace);
        }
    }

    private void AnimateDirectFullPanelHandle(bool isVisible, bool immediate = false)
    {
        var targetOpacity = isVisible && CanShowDirectFullPanelHandle() ? 1 : 0;
        var motion = CurrentMotion;
        if (immediate || !motion.UseTransitions)
        {
            TaskbarDirectFullPanelHandle.BeginAnimation(OpacityProperty, null);
            TaskbarDirectFullPanelHandle.Opacity = targetOpacity;
            return;
        }

        TaskbarDirectFullPanelHandle.BeginAnimation(OpacityProperty, DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation
        {
            To = targetOpacity,
            Duration = motion.FastDuration,
            EasingFunction = targetOpacity > 0 ? CreateEaseOut() : CreateEaseInOut()
        }), HandoffBehavior.SnapshotAndReplace);
    }

    private void AnimateComponentHover(Border surface, bool isHovered, bool immediate = false)
    {
        // 胶囊一体化设计：整条媒体栏已有统一的微光底色与发光轮廓（UpdateCapsuleAppearance）。
        // 内部组件（文字、封面、频谱、性能芯片、音量/设备按钮）在任务栏模式下不再绘制独立的灰色矩形遮罩层。
        // Unified capsule design: do not draw clumsy grey rectangular hover masks over any internal components.
        if (_currentMode == WindowMode.Taskbar)
        {
            if (surface == SongInfoHoverOverlay ||
                surface == SongImageHoverOverlay ||
                surface == TaskbarSpectrumHoverSurface ||
                surface == TaskbarPerformanceHoverSurface ||
                surface == TaskbarOutputDeviceHoverSurface ||
                surface == TaskbarVolumeHoverSurface ||
                // 播控组同样不画底色：按钮已是裸图标 + 悬停放大，再叠一层罩子会盖住胶囊底。
                // The transport group also stays unmasked: bare magnifying buttons, no cover on top.
                surface == TaskbarMediaControlsHoverSurface)
            {
                return;
            }
        }

        if (isHovered && !CanUseTaskbarComponentHover())
            return;

        var backgroundColor = isHovered
            ? _taskbarHoverPalette.Surface
            : Colors.Transparent;
        var backgroundOpacity = isHovered ? _taskbarHoverPalette.SurfaceOpacity : 0;
        var borderColor = isHovered ? _taskbarHoverPalette.Border : Colors.Transparent;
        var borderOpacity = isHovered ? _taskbarHoverPalette.BorderOpacity : 0;
        var easingMode = isHovered ? EasingMode.EaseOut : EasingMode.EaseInOut;

        if (surface.Background is not SolidColorBrush background || background.IsFrozen)
        {
            background = new SolidColorBrush(Colors.Transparent);
            surface.Background = background;
        }
        if (surface.BorderBrush is not SolidColorBrush border || border.IsFrozen)
        {
            border = new SolidColorBrush(Colors.Transparent);
            surface.BorderBrush = border;
        }

        var motion = CurrentMotion;
        if (immediate || !motion.UseTransitions)
        {
            background.BeginAnimation(SolidColorBrush.ColorProperty, null);
            background.BeginAnimation(SolidColorBrush.OpacityProperty, null);
            border.BeginAnimation(SolidColorBrush.ColorProperty, null);
            border.BeginAnimation(SolidColorBrush.OpacityProperty, null);
            background.Color = backgroundColor;
            background.Opacity = backgroundOpacity;
            border.Color = borderColor;
            border.Opacity = borderOpacity;
            return;
        }

        var duration = motion.StandardDuration;
        background.BeginAnimation(SolidColorBrush.ColorProperty, DisplayRefreshRatePolicy.AtCurrentRate(new ColorAnimation
        {
            To = backgroundColor,
            Duration = duration,
            EasingFunction = easingMode == EasingMode.EaseOut ? CreateEaseOut() : CreateEaseInOut()
        }));
        background.BeginAnimation(SolidColorBrush.OpacityProperty, DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation
        {
            To = backgroundOpacity,
            Duration = duration,
            EasingFunction = easingMode == EasingMode.EaseOut ? CreateEaseOut() : CreateEaseInOut()
        }));
        border.BeginAnimation(SolidColorBrush.ColorProperty, DisplayRefreshRatePolicy.AtCurrentRate(new ColorAnimation
        {
            To = borderColor,
            Duration = duration,
            EasingFunction = easingMode == EasingMode.EaseOut ? CreateEaseOut() : CreateEaseInOut()
        }));
        border.BeginAnimation(SolidColorBrush.OpacityProperty, DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation
        {
            To = borderOpacity,
            Duration = duration,
            EasingFunction = easingMode == EasingMode.EaseOut ? CreateEaseOut() : CreateEaseInOut()
        }));
    }

    private void RefreshTaskbarHoverAppearance()
    {
        AnimateComponentHover(SongImageHoverOverlay, SongImageBorder.IsMouseOver, immediate: true);
        AnimateComponentHover(SongInfoHoverOverlay, IsTextSurfaceHovered, immediate: true);
        AnimateComponentHover(TaskbarSpectrumHoverSurface, TaskbarSpectrumHoverSurface.IsMouseOver, immediate: true);
        AnimateComponentHover(TaskbarMediaControlsHoverSurface, TaskbarMediaControlsHoverSurface.IsMouseOver, immediate: true);
        AnimateComponentHover(TaskbarPerformanceHoverSurface, TaskbarPerformanceHoverSurface.IsMouseOver, immediate: true);
        AnimateComponentHover(TaskbarOutputDeviceHoverSurface, TaskbarOutputDeviceHoverSurface.IsMouseOver, immediate: true);
        AnimateComponentHover(TaskbarVolumeHoverSurface, TaskbarVolumeHoverSurface.IsMouseOver, immediate: true);
    }

    private void SongImageBorder_MouseEnter(object sender, MouseEventArgs e) =>
        AnimateComponentHover(SongImageHoverOverlay, true);

    private void SongImageBorder_MouseLeave(object sender, MouseEventArgs e)
    {
        AnimateComponentHover(SongImageHoverOverlay, false);

        // 快速启动提示是手动打开的（滚轮预览需要它在指针不动时也出现），因此离开音符时要显式收起，
        // 否则它会留在屏幕上直到下一次交互。封面的滚轮提示同理：组合键按住期间它会一直被重申，
        // 指针离开封面后没有新的鼠标事件能让它自己关掉。
        // The quick-launch tooltip is opened by hand, because a wheel preview has to appear while the pointer is stationary, so it is closed
        // explicitly when the pointer leaves; otherwise it would stay on screen until the next interaction. The artwork's wheel tooltip is
        // the same: the chord keeps re-asserting it, and once the pointer leaves the artwork no mouse event would close it.
        _quickLaunchTooltip.IsOpen = false;
        _artworkWheelTooltip.IsOpen = false;
    }

    // 静置层的四个小组件（频谱、性能、输出设备、音量）共用这两个处理器，因此高亮必须落在事件源上：
    // 写死频谱表面会让悬停设备按钮时亮起的是频谱。
    // The rest layer's four widgets (spectrum, performance, output device, volume) share these two handlers, so the highlight has to land
    // on the event source: naming the spectrum surface outright would light up the spectrum while the device button is hovered.
    private void TaskbarSpectrumHoverSurface_MouseEnter(object sender, MouseEventArgs e) =>
        AnimateComponentHover((Border)sender, true);

    private void TaskbarSpectrumHoverSurface_MouseLeave(object sender, MouseEventArgs e) =>
        AnimateComponentHover((Border)sender, false);

    private void TaskbarPerformanceHoverSurface_MouseEnter(object sender, MouseEventArgs e) =>
        AnimateComponentHover(TaskbarPerformanceHoverSurface, true);

    private void TaskbarPerformanceHoverSurface_MouseLeave(object sender, MouseEventArgs e) =>
        AnimateComponentHover(TaskbarPerformanceHoverSurface, false);

    private void SongInfoStackPanel_MouseEnter(object sender, MouseEventArgs e)
    {
        if (!CanUseTaskbarComponentHover())
            return;

        // 悬停不打断跑马灯：指针移入移出只是用户要操作按钮，标题/歌手/歌词的推进位置与节奏 MUST 继续，
        // 否则每次移入都会从开头重读一遍。
        // Hovering does not interrupt the marquee: moving the pointer in and out only means the user wants a button, and the advance
        // position and pace of the title, artist, and lyrics MUST continue, otherwise every entry restarts the text from its head.
        AnimateComponentHover(SongInfoHoverOverlay, true);
        AnimateDirectFullPanelHandle(true);
        _hoverCloseTimer.Stop();
        _hoverOpenTimer.Stop();
        if (SettingsManager.Current.TaskbarExperience.HoverLayerEnabled)
            _hoverOpenTimer.Start();
    }

    private void SongInfoStackPanel_MouseLeave(object sender, MouseEventArgs e)
    {
        _hoverOpenTimer.Stop();
        ApplyMarqueeLayout(ResolveMarqueeReplayWidth());
        if (!_isTaskbarHoverVisible)
        {
            if (HoverRevealHost.Visibility == Visibility.Visible)
                FinishTaskbarHoverLayerHide(immediate: true);
            if (!TaskbarDirectFullPanelHandle.IsMouseOver)
            {
                AnimateComponentHover(SongInfoHoverOverlay, false);
                AnimateDirectFullPanelHandle(false);
            }
            return;
        }
        _hoverCloseTimer.Stop();
        _hoverCloseTimer.Start();
    }

    private void TaskbarHoverLayer_MouseEnter(object sender, MouseEventArgs e)
    {
        _hoverCloseTimer.Stop();
        AnimateComponentHover(SongInfoHoverOverlay, true);
    }

    private void TaskbarHoverLayer_MouseLeave(object sender, MouseEventArgs e)
    {
        _hoverCloseTimer.Stop();
        _hoverCloseTimer.Start();
    }

    private void TaskbarDirectFullPanelHandle_MouseEnter(object sender, MouseEventArgs e)
    {
        if (!CanShowDirectFullPanelHandle())
            return;
        AnimateComponentHover(SongInfoHoverOverlay, true);
        AnimateDirectFullPanelHandle(true);
    }

    private void TaskbarDirectFullPanelHandle_MouseLeave(object sender, MouseEventArgs e)
    {
        if (SongInfoStackPanel.IsMouseOver)
            return;
        AnimateComponentHover(SongInfoHoverOverlay, false);
        AnimateDirectFullPanelHandle(false);
    }

    private void ShowTaskbarHoverLayer()
    {
        // 宿主正在跟随任务栏动画时不开悬停层：展开会给整块文字区装上 BlurEffect 并播一段裁剪动画，
        // 这两样都与 Shell 的任务栏动画抢同一条合成管线，正是"触边收起时卡顿"里最贵的那一笔。
        // The hover layer is not opened while the host is following the taskbar animation: revealing it installs a BlurEffect on the whole text area and
        // plays a clip animation, and both compete for the same compositing pipeline as the Shell's taskbar animation — the most expensive part of the
        // jank seen when the taskbar hides right after a hover.
        if (_isHostVisibilitySuspended || IsUpdateOverlayActive)
            return;

        if (!_isConnected || _currentMode != WindowMode.Taskbar || _isVertical ||
            !SettingsManager.Current.TaskbarExperience.HoverLayerEnabled ||
            !CanFitTaskbarHoverLayer(SettingsManager.Current.TaskbarExperience.Normalize()) ||
            (!_cornerHovered && !SongInfoStackPanel.IsMouseOver && !HoverRevealHost.IsMouseOver))
            return;

        // 展开只需要"跑马灯按当前文字区宽度重新判定一次"：媒体栏几何每次快照都会重算（悬停层宽度、文字宽度、各处 Margin 都在那里写入），
        // 因此这里 MUST NOT 再跑一遍完整的体验设置——那会连带重建频谱、重排整条几何并走一次尺寸指纹，正好落在指针离开任务栏、
        // Shell 准备开始收起动画的那一刻，而这一刻宿主的冻结请求还排在 UI 线程的队列里。
        // The reveal only needs the marquee re-evaluated against the current text width: the bar's geometry is recomputed on every snapshot (the hover
        // layer's width, the text width, and every margin are written there), so this MUST NOT run a full experience pass — that would rebuild the
        // spectrum, re-lay out the whole bar, and run the size fingerprint exactly at the moment the pointer leaves the taskbar and the Shell is about to
        // start its hide animation, when the host's freeze request is still queued behind that work on the UI thread.
        AnimateTaskbarHoverLayerOpen();
    }

    private void AnimateTaskbarHoverLayerOpen()
    {
        ApplyMarqueeLayout(ResolveMarqueeReplayWidth());
        ++_hoverRevealVersion;
        _isTaskbarHoverVisible = true;
        UpdateProgressSeekSurfaceState();
        UpdateTaskbarProgress(advanceLyrics: false, forceVisualSync: true);
        _hoverHideFallbackTimer.Stop();
        AnimateComponentHover(SongInfoHoverOverlay, true);
        AnimateSongInfoCovered(true);
        bool wasVisible = HoverRevealHost.Visibility == Visibility.Visible;
        double opacity = wasVisible ? HoverRevealHost.Opacity : 0;
        GlassControlMotion.Cancel(HoverRevealHost, OpacityProperty);
        HoverRevealHost.Opacity = opacity;
        HoverRevealHost.Visibility = Visibility.Visible;
        HoverRevealHost.IsHitTestVisible = true;
        var targetWidth = Math.Max(0, SongInfoStackPanel.Width);
        HoverRevealHost.Width = targetWidth;
        HoverRevealClip.BeginAnimation(RectangleGeometry.RectProperty, null);
        HoverRevealClip.Rect = new Rect(0, 0, targetWidth, HoverRevealHost.Height);
        var shift = EnsureHoverRevealShift();
        GlassControlMotion.Cancel(shift, TranslateTransform.YProperty);
        if (!wasVisible) shift.Y = CurrentMotion.UseDecorativeEffects ? 3 : 0;
        GlassControlMotion.Animate(HoverRevealHost, OpacityProperty, 1, TimeSpan.FromMilliseconds(190), CurrentMotion.UseTransitions);
        GlassControlMotion.Animate(shift, TranslateTransform.YProperty, 0, TimeSpan.FromMilliseconds(230), CurrentMotion.UseTransitions);
    }

    private void HideTaskbarHoverLayer(bool immediate = false)
    {
        long version = ++_hoverRevealVersion;
        _hoverOpenTimer.Stop();
        _hoverCloseTimer.Stop();
        _hoverHideFallbackTimer.Stop();
        var keepRegularHover = CanUseTaskbarComponentHover() &&
                               (SongInfoStackPanel.IsMouseOver || TaskbarDirectFullPanelHandle.IsMouseOver);
        if (immediate || HoverRevealHost.Visibility != Visibility.Visible)
        {
            FinishTaskbarHoverLayerHide(immediate);
            AnimateSongInfoCovered(false, immediate: true);
            AnimateComponentHover(SongInfoHoverOverlay, keepRegularHover, immediate);
            AnimateDirectFullPanelHandle(keepRegularHover, immediate: true);
            return;
        }

        AnimateSongInfoCovered(false);
        // 逻辑状态立刻落地：悬停层从这一刻起就是"已关闭"，不依赖动画回调。
        // The logical state lands right away: the layer counts as closed from this moment on, without depending on an animation callback.
        _isTaskbarHoverVisible = false;
        HoverRevealHost.IsHitTestVisible = false;

        if (!CurrentMotion.UseTransitions)
        {
            FinishTaskbarHoverLayerHide();
            return;
        }

        // 与展开共享同一条 GlassControlMotion 版本链：快速划过（<190ms）时旧展开动画的 Completed 绝不能
        // 在收起启动后反向把 HoverRevealHost.Opacity 写回 1，造成播放图标永久叠在清晰歌词上。
        // Share the same GlassControlMotion version chain as the open transition so a fast pass (<190 ms) can never
        // let a stale open Completed callback write HoverRevealHost.Opacity back to 1 over sharp lyrics.
        GlassControlMotion.Animate(
            HoverRevealHost,
            OpacityProperty,
            0,
            TimeSpan.FromMilliseconds(150),
            CurrentMotion.UseTransitions,
            completed: () => { if (version == _hoverRevealVersion && !_isTaskbarHoverVisible) FinishTaskbarHoverLayerHide(); });
        GlassControlMotion.Animate(EnsureHoverRevealShift(), TranslateTransform.YProperty,
            CurrentMotion.UseDecorativeEffects ? 2 : 0, TimeSpan.FromMilliseconds(150), CurrentMotion.UseTransitions);

        // 兜底：动画回调可能永远不来——渲染时钟停走（任务栏自动隐藏、窗口被遮挡）或这次动画被下一次动画顶掉时，
        // 收起动作会卡在半途、悬停层留在屏幕上。计时器只依赖 Dispatcher，因此一定会把状态收干净。
        // Fallback: the animation callback may never arrive — when the render clock stops (auto-hidden taskbar, occluded window) or the
        // animation is replaced by the next one, the collapse freezes halfway and the hover layer stays on screen. The timer only depends
        // on the dispatcher, so the state is always cleaned up.
        if (HoverRevealHost.Visibility == Visibility.Visible)
        {
            _hoverHideFallbackTimer.Interval = TimeSpan.FromMilliseconds(150) + HoverHideFallbackMargin;
            _hoverHideFallbackTimer.Start();
        }
    }

    /// <summary>
    /// 把悬停层收干净：裁剪归零、宽度归零、隐藏并取消命中测试。可以重复调用（动画回调与兜底计时器都会走到这里）。
    /// Finishes hiding the hover layer: zeroes the clip and the width, hides it, and drops hit testing. It is safe to call repeatedly,
    /// since both the animation callback and the fallback timer land here.
    /// </summary>
    private void FinishTaskbarHoverLayerHide(bool immediate = false)
    {
        ++_hoverRevealVersion;
        _hoverHideFallbackTimer.Stop();
        GlassControlMotion.Cancel(HoverRevealHost, OpacityProperty);
        HoverRevealHost.Opacity = 0;
        var shift = EnsureHoverRevealShift();
        GlassControlMotion.Cancel(shift, TranslateTransform.YProperty);
        shift.Y = 0;
        HoverRevealClip.BeginAnimation(RectangleGeometry.RectProperty, null);
        HoverRevealHost.Width = 0;
        HoverRevealClip.Rect = new Rect(0, 0, 0, HoverRevealHost.Height);
        HoverRevealHost.Visibility = Visibility.Collapsed;
        HoverRevealHost.IsHitTestVisible = false;
        _isTaskbarHoverVisible = false;
        UpdateProgressSeekSurfaceState();
        if (!SongInfoStackPanel.IsMouseOver && !TaskbarDirectFullPanelHandle.IsMouseOver)
        {
            AnimateComponentHover(SongInfoHoverOverlay, false, immediate);
            AnimateDirectFullPanelHandle(false, immediate);
        }
    }

    private TranslateTransform EnsureHoverRevealShift()
    {
        if (HoverRevealHost.RenderTransform is TranslateTransform shift && !shift.IsFrozen) return shift;
        var created = new TranslateTransform();
        HoverRevealHost.RenderTransform = created;
        return created;
    }

    /// <summary>
    /// 立即结束所有任务栏指针反馈，不留任何 Blur、裁剪、颜色动画或手动打开的提示窗继续跑。
    /// Immediately settles every taskbar pointer visual, leaving no blur, clip, color animation, or manually opened tooltip running.
    /// </summary>
    private void SettleTaskbarPointerVisuals(bool fadeCapsule = false)
    {
        _hoverOpenTimer.Stop();
        _hoverCloseTimer.Stop();
        _hoverHideFallbackTimer.Stop();
        _wheelTooltipTimer.Stop();
        CloseWheelTooltips();
        _quickLaunchTooltip.IsOpen = false;
        CancelProgressScrub(immediate: true);
        HideTaskbarHoverLayer(immediate: true);
        AnimateSongInfoCovered(false, immediate: true);
        AnimateDirectFullPanelHandle(false, immediate: true);
        AnimateComponentHover(SongImageHoverOverlay, false, immediate: true);
        AnimateComponentHover(SongInfoHoverOverlay, false, immediate: true);
        AnimateComponentHover(TaskbarSpectrumHoverSurface, false, immediate: true);
        AnimateComponentHover(TaskbarMediaControlsHoverSurface, false, immediate: true);
        AnimateComponentHover(TaskbarPerformanceHoverSurface, false, immediate: true);
        AnimateComponentHover(TaskbarOutputDeviceHoverSurface, false, immediate: true);
        AnimateComponentHover(TaskbarVolumeHoverSurface, false, immediate: true);
        if (_currentMode == WindowMode.Taskbar && _isConnected)
        {
            UpdateCapsuleAppearance(false, immediate: !fadeCapsule);
        }
    }

    private void InteractionSurface_MouseEnter(object sender, MouseEventArgs e)
    {
        if (IsUpdateOverlayActive)
        {
            CapsuleUpdateLayer.SetHovered(true);
            return;
        }

        if (_currentMode == WindowMode.Taskbar && _isConnected)
        {
            UpdateCapsuleAppearance(true);
            RespondToContact(e.GetPosition(CapsuleRimGlow));
        }
    }

    /// <summary>
    /// 指针离开整条媒体栏：悬停层如果还开着（逻辑上已关闭、正在播收起动画，或收起被卡住）就直接收起。
    /// 这条路径让"移出程序"不依赖文字区/悬停层各自的通知是否齐全。
    /// The pointer left the whole media bar: when the hover layer is still up — logically closed, mid exit animation, or stuck — it is
    /// collapsed. This path keeps "left the app" from depending on the notifications of the text region and the hover host being complete.
    /// </summary>
    private void InteractionSurface_MouseLeave(object sender, MouseEventArgs e)
    {
        CapsuleUpdateLayer?.SetHovered(false);
        // 这个通知发生在 Shell 因指针离开任务栏而开始自动收起之前，是唯一个能在动画前清掉文字区 Blur 与裁剪动画的时机。
        // 等任务栏矩形开始变化后再清理已经太晚，WPF 与 Shell 会同时提交合成帧，这正是“交互后离开才偶发留角”的条件。
        // This notification arrives before the Shell starts auto-hiding after the pointer leaves the taskbar, making it the only point where the text
        // blur and clip animation can be cleared ahead of that motion. Waiting for the taskbar rectangle to change is too late: WPF and the Shell then
        // submit composition frames together, which is precisely why the sliver occurs only after interacting with and leaving the bar.
        SettleTaskbarPointerVisuals(fadeCapsule: !_isHostVisibilitySuspended && !IsAdvancePruned);
    }

    /// <summary>
    /// 确保胶囊高光边框使用三段折射渐变画刷（LinearGradientBrush），防止退化为纯单色画刷。
    /// Ensures the capsule border uses the 3-stop directional crystal specular LinearGradientBrush.
    /// </summary>
    private void EnsureCapsuleBorderBrush(bool useGlassShell)
    {
        if (CapsuleBorderBrush is not { IsFrozen: false } || CapsuleBorderStart is null)
        {
            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                ColorInterpolationMode = ColorInterpolationMode.ScRgbLinearInterpolation
            };
            var stop1 = new GradientStop(Colors.Transparent, 0.0);
            var stop2 = new GradientStop(Colors.Transparent, 0.46);
            var stop3 = new GradientStop(Colors.Transparent, 1.0);
            brush.GradientStops.Add(stop1);
            brush.GradientStops.Add(stop2);
            brush.GradientStops.Add(stop3);

            CapsuleBorderStart = stop1;
            CapsuleBorderMid = stop2;
            CapsuleBorderEnd = stop3;
            CapsuleBorderBrush = brush;
        }

        if (useGlassShell)
        {
            if (!ReferenceEquals(CapsuleShellBorder.Stroke, CapsuleBorderBrush))
                CapsuleShellBorder.Stroke = CapsuleBorderBrush;
            if (!ReferenceEquals(MainBorder.BorderBrush, Brushes.Transparent))
                MainBorder.BorderBrush = Brushes.Transparent;
        }
        else if (!ReferenceEquals(MainBorder.BorderBrush, CapsuleBorderBrush))
        {
            MainBorder.BorderBrush = CapsuleBorderBrush;
        }
    }

    /// <summary>
    /// 更新一体化胶囊底色、3D晶莹微光折射边框与多层环境极光星云（AmbientGlow + ArtworkAuroraGlow）的视觉与动效过渡。
    /// 播放中呈现充盈通透的专辑氛围色晕与晶莹高光边框；暂停时平滑渐退至优雅内敛的休眠态；
    /// 悬停时进一步聚焦提亮，实现高级多层次的光学质感。
    /// Updates the unified fluent capsule background, border highlight, and ambient glow.
    /// </summary>
    internal void UpdateCapsuleAppearance(bool isHovered, bool immediate = false)
    {
        if (_currentMode != WindowMode.Taskbar || !_isConnected)
            return;

        var isPlaying = BelievedPlaying;
        bool useGlassShell = !SystemParameters.HighContrast;

        var experience = SurfaceExperience.Normalize();
        var bgMode = experience.CapsuleBackgroundMode;
        bool rimLightEnabled = useGlassShell && experience.CapsuleRimLightEnabled;
        bool isSolidColor = useGlassShell && bgMode == CapsuleBackgroundMode.SolidColor;
        bool isFrostedGlass = useGlassShell && bgMode == CapsuleBackgroundMode.FrostedGlass;
        bool hasAlbumColorPill = bgMode == CapsuleBackgroundMode.AlbumColor && _snapshot.Artwork is not null;
        SolidCapsuleVisualStyle? solidStyle = isSolidColor && ActiveSystemStyle is { } system
            ? SystemShell(system, isHovered)
            : isSolidColor
            ? ResolveSolidCapsuleStyle(experience.CapsuleSolidColor, experience.CapsuleSolidOpacityPercent, isPlaying, isHovered,
                EffectiveInkMode == PlayerForegroundMode.Automatic ? SolidCapsuleBackdrop : null)
            : null;
        FrostedCapsuleVisualStyle? frostedStyle = isFrostedGlass
            ? ResolveFrostedCapsuleStyle(!_isDarkAppearance, experience.CapsuleFrostedIntensityPercent, isPlaying, isHovered)
            : null;
        bool borderAgainstDarkBackdrop = solidStyle is { } solid
            ? !solid.IsLightSurface
            : frostedStyle is { } frosted
                ? !frosted.IsLightSurface
                : (hasAlbumColorPill ? _taskbarBackdropIsDark : _isDarkAppearance);
        var targetBg = useGlassShell ? CapsuleGlowPolicy.ResolveBackgroundColor(_isConnected, isPlaying, isHovered, _isDarkAppearance)
            : SystemColors.WindowColor;
        bool kineticStage = IsKineticStageActive && rimLightEnabled && !SystemParameters.HighContrast;
        bool rhythmWire = rimLightEnabled && (experience.RhythmModeEnabled || kineticStage) && ShouldRunCapsuleLight;
        var borderStops = solidStyle is { } solidBorders
            ? (Start: solidBorders.BorderStart, Mid: solidBorders.BorderMid, End: solidBorders.BorderEnd)
            : frostedStyle is { } frostedBorders
                ? (Start: frostedBorders.BorderStart, Mid: frostedBorders.BorderMid, End: frostedBorders.BorderEnd)
                : CapsuleGlowPolicy.ResolveBorderGradientStops(_isConnected, isPlaying, isHovered || rhythmWire, borderAgainstDarkBackdrop);
        double glowScale = isSolidColor ? 0.35 : isFrostedGlass ? 0.45 : 1.0;
        var targetGlow = rimLightEnabled
            ? CapsuleGlowPolicy.ResolveGlowOpacity(_isConnected, isPlaying, isHovered, _isDarkAppearance) * glowScale
            : 0.0;

        CapsuleRimGlow.IsDarkTheme = borderAgainstDarkBackdrop;
        CapsuleRimGlow.EfficiencyReflection = rimLightEnabled && experience.CapsuleRimLightInEfficiency;
        UpdateCapsuleRimSource();
        bool animateRim = CurrentMotion.UseTransitions && !IsAdvancePruned && !_isHostVisibilitySuspended;
        bool lightEngaged = isHovered || IsKeyboardFocusWithin;
        if (!rimLightEnabled)
        {
            CapsuleRimGlow.BeginAnimation(OpacityProperty, null);
            CapsuleRimGlow.Opacity = 0;
            CapsuleRimBreathHost.Visibility = Visibility.Collapsed;
            CapsuleWireframeHost.Visibility = Visibility.Collapsed;
            CapsuleSurfaceReflection.Visibility = Visibility.Collapsed;
            CapsuleInnerBreathOverlay.Visibility = Visibility.Collapsed;
        }
        else
        {
            CapsuleRimBreathHost.Visibility = Visibility.Visible;
            CapsuleWireframeHost.Visibility = Visibility.Visible;
            CapsuleSurfaceReflection.Visibility = Visibility.Visible;
            CapsuleInnerBreathOverlay.Visibility = Visibility.Visible;
            double rimOpacity = SystemParameters.HighContrast ? 0 :
                CapsuleGlowPolicy.ResolveRimOpacity(_isConnected, isPlaying, lightEngaged, _isDarkAppearance);
            GlassControlMotion.Animate(CapsuleRimGlow, OpacityProperty, rimOpacity,
                TimeSpan.FromMilliseconds(lightEngaged ? 180 : 240), !immediate && animateRim);
        }

        SyncCapsuleShellGeometry();
        CapsuleShellHost.Visibility = useGlassShell && !CornerHidesBackground ? Visibility.Visible : Visibility.Collapsed;
        bool useGradientGlass = useGlassShell && !isSolidColor && !isFrostedGlass && (_isDarkAppearance || _capsuleField.HasValue);
        CapsuleShellFill.Fill = isFrostedGlass
            ? EnsureFrostedFillBrush()
            : (useGradientGlass ? CapsuleDarkGlass : _capsuleFlatFill);
        MainBorder.Background = useGlassShell ? Brushes.Transparent : _capsuleFlatFill;

        EnsureCapsuleBorderBrush(useGlassShell);

        if (!useGlassShell) borderStops = (SystemColors.WindowTextColor, SystemColors.WindowTextColor, SystemColors.WindowTextColor);
        double targetStrokeOpacity = !useGlassShell || isSolidColor || isFrostedGlass
            ? 1.0
            : CapsuleGlowPolicy.ResolveStrokeOpacity(_isDarkAppearance, isPlaying, lightEngaged);
        GlassControlMotion.Animate(CapsuleBorderBrush, Brush.OpacityProperty,
            targetStrokeOpacity,
            TimeSpan.FromMilliseconds(lightEngaged ? 180 : 240), !immediate && animateRim);

        double progressOpacity = SystemParameters.HighContrast || ActiveSystemStyle is not null || _isProgressRailHovered || _isProgressScrubbing
            ? 1.0
            : CapsuleGlowPolicy.ResolveProgressRailOpacity(isPlaying, lightEngaged);
        GlassControlMotion.Animate(TaskbarRestProgress, OpacityProperty, progressOpacity,
            TimeSpan.FromMilliseconds(lightEngaged ? 180 : 240), !immediate && animateRim);

        if (Resources["TaskbarRestProgressGlowBrush"] is Brush progressGlowBrush && !progressGlowBrush.IsFrozen)
        {
            double targetRailGlow = SystemParameters.HighContrast || ActiveSystemStyle is not null || !CurrentMotion.UseDecorativeEffects
                ? 0.0
                : CapsuleGlowPolicy.ResolveProgressRailGlowOpacity(isPlaying, lightEngaged || _isProgressRailHovered || _isProgressScrubbing, _isDarkAppearance);
            GlassControlMotion.Animate(progressGlowBrush, Brush.OpacityProperty, targetRailGlow,
                TimeSpan.FromMilliseconds(lightEngaged ? 180 : 240), !immediate && animateRim);
        }

        var motion = CurrentMotion;
        var duration = isHovered ? motion.StandardDuration : motion.FastDuration;
        bool transition = !immediate && animateRim;
        var ease = CreateEaseOut();
        if (frostedStyle is { } frostedFill)
        {
            EnsureFrostedFillBrush();
            _capsuleSurfaceColors.Set(_frostedFillTop!, frostedFill.TopFill, transition, duration, ease);
            _capsuleSurfaceColors.Set(_frostedFillMid!, frostedFill.MidFill, transition, duration, ease);
            _capsuleSurfaceColors.Set(_frostedFillBottom!, frostedFill.BottomFill, transition, duration, ease);

            if (frostedFill.SheenOpacity <= 0.001)
            {
                CapsuleFrostedSheen.BeginAnimation(OpacityProperty, null);
                CapsuleFrostedSheen.Opacity = 0;
                CapsuleFrostedSheen.Visibility = Visibility.Collapsed;
            }
            else
            {
                CapsuleFrostedSheen.Fill = frostedFill.IsLightSurface ? LightFrostedSheenBrush.Value : DarkFrostedSheenBrush.Value;
                CapsuleFrostedSheen.Visibility = Visibility.Visible;
                GlassControlMotion.Animate(CapsuleFrostedSheen, OpacityProperty, frostedFill.SheenOpacity, duration, transition);
            }

            bool allowGrain = CurrentMotion.UseDecorativeEffects;
            if (allowGrain)
            {
                BlueNoiseDitherBrush.Apply(CapsuleFrostedGrain, System.Windows.Shapes.Shape.FillProperty, frostedFill.IsLightSurface);
                CapsuleFrostedGrain.Visibility = Visibility.Visible;
                GlassControlMotion.Animate(CapsuleFrostedGrain, OpacityProperty, frostedFill.GrainOpacity, duration, transition);
            }
            else
            {
                CapsuleFrostedGrain.BeginAnimation(OpacityProperty, null);
                CapsuleFrostedGrain.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            CapsuleFrostedSheen.BeginAnimation(OpacityProperty, null);
            CapsuleFrostedSheen.Visibility = Visibility.Collapsed;
            CapsuleFrostedGrain.BeginAnimation(OpacityProperty, null);
            CapsuleFrostedGrain.Visibility = Visibility.Collapsed;

            if (useGradientGlass)
            {
                double glassOpacity;
                if (hasAlbumColorPill)
                {
                    glassOpacity = CapsulePalette.AlbumOpacity(!_isDarkAppearance, _taskbarBackdropIsDark,
                        experience.CapsuleAlbumOpacityPercent, isPlaying, lightEngaged);
                }
                else
                {
                    // 透明模式（默认，兼容 TranslucentTB）及无封面兜底：不铺厚重底色，仅悬停时给极轻的微光反馈；
                    // 若用户强行指定了与任务栏相反的文字极性，则仍保留可读底衬避免字迹隐身。
                    bool needsForcedInkContrast = _capsuleField is { } field &&
                        EffectiveInkMode != PlayerForegroundMode.Automatic &&
                        field.IsLightSurface == _taskbarBackdropIsDark;
                    glassOpacity = needsForcedInkContrast
                        ? 0.88
                        : (isHovered ? 0.12 : 0.0);
                }
                GlassControlMotion.Animate(CapsuleDarkGlass, Brush.OpacityProperty, glassOpacity, duration, transition);
            }
            else if (solidStyle is { } solidFill)
            {
                _capsuleSurfaceColors.Set(_capsuleFlatFill, solidFill.FillColor, transition, duration, ease);
            }
            else
            {
                var effectiveFlatBg = !hasAlbumColorPill && useGlassShell
                    ? Color.FromArgb((byte)(isHovered ? 0x1E : 0x00), targetBg.R, targetBg.G, targetBg.B)
                    : targetBg;
                _capsuleSurfaceColors.Set(_capsuleFlatFill, effectiveFlatBg, transition, duration, ease);
            }
        }
        _capsuleSurfaceColors.Set(CapsuleBorderStart, borderStops.Start, transition, duration, ease);
        _capsuleSurfaceColors.Set(CapsuleBorderMid, borderStops.Mid, transition, duration, ease);
        _capsuleSurfaceColors.Set(CapsuleBorderEnd, borderStops.End, transition, duration, ease);
        if (!rimLightEnabled)
        {
            AmbientGlow.BeginAnimation(OpacityProperty, null);
            AmbientGlow.Opacity = 0;
        }
        else
        {
            GlassControlMotion.Animate(AmbientGlow, OpacityProperty, targetGlow, duration, transition);
        }
        UpdateArtworkAuroraAppearance(isPlaying, isHovered, targetGlow, immediate);
    }

    private readonly CapsuleColorTransitions _capsuleSurfaceColors = new();
    private readonly SolidColorBrush _capsuleFlatFill = new();
    private LinearGradientBrush? _capsuleFrostedFill;
    private GradientStop? _frostedFillTop;
    private GradientStop? _frostedFillMid;
    private GradientStop? _frostedFillBottom;
    private static readonly Lazy<LinearGradientBrush> DarkFrostedSheenBrush = new(() => CreateFrostedSheenBrush(isLightSurface: false));
    private static readonly Lazy<LinearGradientBrush> LightFrostedSheenBrush = new(() => CreateFrostedSheenBrush(isLightSurface: true));

    private LinearGradientBrush EnsureFrostedFillBrush()
    {
        if (_capsuleFrostedFill is not null)
            return _capsuleFrostedFill;

        _frostedFillTop = new GradientStop(Color.FromArgb(0x7C, 0x19, 0x1C, 0x22), 0.0);
        _frostedFillMid = new GradientStop(Color.FromArgb(0x7C, 0x19, 0x1C, 0x22), 0.52);
        _frostedFillBottom = new GradientStop(Color.FromArgb(0x7C, 0x19, 0x1C, 0x22), 1.0);
        _capsuleFrostedFill = new LinearGradientBrush(
            new GradientStopCollection { _frostedFillTop, _frostedFillMid, _frostedFillBottom },
            new Point(0, 0),
            new Point(0, 1));
        return _capsuleFrostedFill;
    }
    private bool _artworkSpinning;
    private bool _artworkSpinActive;
    private bool _capsuleContinuousRenderSubscribed;
    private DispatcherTimer? _capsuleDecorationTimer;
    private double _artworkSpinVelocity, _artworkSpinDeceleration;
    internal double ArtworkSpinDegreesPerSecond => _artworkSpinVelocity;
    private long _artworkSpinLastFrame;

    private void UpdateCapsuleRimSource()
    {
        double length = _isVertical ? MainBorder.Height : MainBorder.Width;
        double origin = _isVertical ? Canvas.GetTop(SongImageBorder) : Canvas.GetLeft(SongImageBorder);
        double size = _isVertical ? SongImageBorder.Height : SongImageBorder.Width;
        CapsuleRimGlow.SourcePosition = SongImage.ImageSource is not null && SongImageBorder.Visibility == Visibility.Visible
            && double.IsFinite(origin) && length > 0 ? Math.Clamp((origin + size / 2 + 1) / length, 0, 1) : double.NaN;

        var along = double.IsFinite(CapsuleRimGlow.SourcePosition) ? CapsuleRimGlow.SourcePosition : 0.12;
        var center = _isVertical ? new Point(0.12, along) : new Point(along, 0.12);
        CapsuleDarkGlass.Center = CapsuleDarkGlass.GradientOrigin = center;
        var bgMode = SurfaceExperience.CapsuleBackgroundMode;
        double spread = bgMode == CapsuleBackgroundMode.AlbumColor
            ? 0.98
            : (_capsuleField.HasValue ? 0.66 : 0.92);
        CapsuleDarkGlass.RadiusX = _isVertical ? 1.35 : spread;
        CapsuleDarkGlass.RadiusY = _isVertical ? spread : 1.35;
    }

    private void UpdateArtworkSpin()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(UpdateArtworkSpin); return; }
        if (SongImageSpin is null) return;
        if (KeepCoverStill)
        {
            StopArtworkSpinForUnload();
            ResetCoverTurn();
            return;
        }

        if (!IsLoaded || !IsVisible || !_isConnected || !SongImageBorder.IsVisible || !ArtworkSpinPolicy.ShouldSpin(
                true, SongImage?.ImageSource is not null, CurrentMotion.UseContinuousMotion, IsAdvancePruned))
        {
            StopArtworkSpinForUnload();
            return;
        }

        bool playing = BelievedPlaying;
        if (_artworkSpinning == playing) return;
        _artworkSpinning = playing;
        if (!playing)
        {
            if (_artworkSpinVelocity <= 0.00001)
            {
                StopArtworkSpinForUnload();
                return;
            }
            _artworkSpinDeceleration = _artworkSpinVelocity / ArtworkSpinPolicy.SlowStopDuration.TotalSeconds;
        }

        _artworkSpinLastFrame = Stopwatch.GetTimestamp();
        _artworkSpinActive = true;
        SyncCapsuleContinuousRenderSubscription();
    }

    /// <summary>
    /// 胶囊流光与黑胶封面只共享一种帧调度方式，
    /// 避免两条独立帧循环在 144–240 Hz 显示器上交错唤醒分层任务栏窗口的 DWM 上传；两者皆停稳时立即退订。
    /// Shares one scheduler for the capsule light and artwork spin. Saver tiers use a background
    /// timer, other tiers follow composition. Stop both when the last decoration settles.
    /// </summary>
    internal void SyncCapsuleContinuousRenderSubscription()
    {
        var budget = HardwarePerformanceTierPolicy.CurrentBudget;
        var delay = DecorationInterval(budget.Tier, budget.MaxAnimationFrameRateHz, _auroraPulsing, _artworkSpinActive);
        if (delay is { } interval)
        {
            if (_capsuleDecorationTimer == null)
            {
                _capsuleDecorationTimer = CreateFrameTimer(interval);
                _capsuleDecorationTimer.Tick += OnCapsuleContinuousRendering;
            }
            else if (_capsuleDecorationTimer.Interval != interval)
                _capsuleDecorationTimer.Interval = interval;
            _capsuleDecorationTimer.Start();
        }
        else _capsuleDecorationTimer?.Stop();

        bool shouldSubscribe = delay == null && (_auroraPulsing || _artworkSpinActive);
        if (shouldSubscribe == _capsuleContinuousRenderSubscribed)
            return;

        _capsuleContinuousRenderSubscribed = shouldSubscribe;
        if (shouldSubscribe)
            CompositionTarget.Rendering += OnCapsuleContinuousRendering;
        else
            CompositionTarget.Rendering -= OnCapsuleContinuousRendering;
    }

    /// <summary>
    /// 解析 32px 任务栏黑胶封面旋转重绘上限：32px 直径慢速旋转在 15–24 Hz 下单帧边缘位移已低于 0.15 像素，
    /// 视觉上平滑一致，同时将常驻透明分层任务栏窗口的 DWM 表面上传频次再压低约 40%。
    /// Resolves the redraw cap for the 32px spinning disc (15–24 Hz keeps rim displacement below 0.15 px/frame while
    /// cutting continuous layered taskbar DWM surface uploads by ~40%).
    /// </summary>
    internal static int ResolveArtworkSpinCapHz(int maxAnimationFrameRateHz) =>
        maxAnimationFrameRateHz >= 120 ? 24 : maxAnimationFrameRateHz >= 60 ? 20 : 15;

    // A throttled Rendering handler still wakes the compositor at every refresh.
    // In power-saving modes schedule only the frames the decoration will draw,
    // behind input; animation progress is measured in elapsed time, not ticks.
    internal static TimeSpan? DecorationInterval(HardwarePerformanceTier tier, int maxHz, bool light, bool spin)
    {
        if ((!light && !spin) || tier is not (HardwarePerformanceTier.Efficiency or HardwarePerformanceTier.Minimal))
            return null;
        int hz = light ? ResolveCapsuleMusicLightCapHz(tier, maxHz) : ResolveArtworkSpinCapHz(maxHz);
        return TimeSpan.FromMilliseconds(Math.Ceiling(1000d / hz));
    }

    private void OnCapsuleContinuousRendering(object? sender, EventArgs e)
    {
        using var operation = new UiFreezeWatchdog.Operation("Taskbar.Decoration");
        long now = Stopwatch.GetTimestamp();
        int maxHz = HardwarePerformanceTierPolicy.CurrentBudget.MaxAnimationFrameRateHz;

        if (_auroraPulsing)
        {
            if (!CanPresentCapsuleLight)
            {
                StopCapsuleMusicLight(animate: false);
            }
            else
            {
                int lightCapHz = ResolveCapsuleMusicLightCapHz(HardwarePerformanceTierPolicy.CurrentTier, maxHz);
                double lightMinFrameMs = (1000.0 / lightCapHz) - 0.8;
                if (_capsuleLightLastFrame != 0 &&
                    Stopwatch.GetElapsedTime(_capsuleLightLastFrame, now).TotalMilliseconds < lightMinFrameMs)
                {
                    // 流光处于活动态时，封面旋转搭车在同一重绘节拍推进，绝不在中间 VSync 单独触发整窗分层上传。
                    // While music-light is active, artwork spin piggybacks on the same redraw cadence so intermediate VSyncs stay clean.
                    return;
                }

                double lightSeconds = _capsuleLightLastFrame == 0
                    ? 1.0 / lightCapHz
                    : Stopwatch.GetElapsedTime(_capsuleLightLastFrame, now).TotalSeconds;
                _capsuleLightLastFrame = now;
                bool fresh = _capsuleLightLastSample != 0 &&
                    (now - _capsuleLightLastSample) / (double)Stopwatch.Frequency < 0.25;
                AdvanceCapsuleMusicLight(_capsuleLightRms, _capsuleLightBass, fresh && _capsuleLightAudioAvailable, lightSeconds);
            }
        }

        if (_artworkSpinActive)
        {
            int spinCapHz = ResolveArtworkSpinCapHz(maxHz);
            double spinMinFrameMs = (1000.0 / spinCapHz) - 0.8;
            double spinElapsedMs = _artworkSpinLastFrame == 0
                ? (1000.0 / spinCapHz)
                : Stopwatch.GetElapsedTime(_artworkSpinLastFrame, now).TotalMilliseconds;
            if (spinElapsedMs >= spinMinFrameMs)
            {
                _artworkSpinLastFrame = now;
                AdvanceArtworkSpin(spinElapsedMs / 1000.0);
            }
        }

        if (!_auroraPulsing && !_artworkSpinActive)
            SyncCapsuleContinuousRenderSubscription();
    }

    private void AdvanceArtworkSpin(double seconds)
    {
        double cruise = 360 / ArtworkSpinPolicy.RevolutionDuration.TotalSeconds;
        double target = !_artworkSpinning ? 0 : _auroraPulsing && CapsuleRimGlow.IsKineticStage
            ? _kineticStage.Current.SpinVelocityDegPerSec : cruise;
        double rate = _artworkSpinning ? cruise / 0.24 : _artworkSpinDeceleration;
        double previous = _artworkSpinVelocity;
        double rampTime = rate > 0 ? Math.Min(Math.Abs(target - previous) / rate, seconds) : 0;
        _artworkSpinVelocity = previous + Math.CopySign(Math.Min(Math.Abs(target - previous), rampTime * rate), target - previous);
        if (rampTime < seconds) _artworkSpinVelocity = target;
        double travel = (previous + _artworkSpinVelocity) * 0.5 * rampTime + target * (seconds - rampTime);
        SongImageSpin.Angle = (SongImageSpin.Angle + travel) % 360;
        if (!_artworkSpinning && _artworkSpinVelocity <= 0.00001)
            StopArtworkSpinForUnload();
    }

    private void StopArtworkSpinForUnload()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(StopArtworkSpinForUnload); return; }
        _artworkSpinActive = false;
        _artworkSpinning = false;
        _artworkSpinVelocity = 0;
        SyncCapsuleContinuousRenderSubscription();
    }

    /// <summary>微光流动动画的代际：慢停/入位的回调只处理自己那一代，暂停后 1.4 秒内恢复播放时
    /// 旧回调不得插手。/ Generation of the glow-flow animation: settle and glide-in callbacks only act on
    /// their own generation, so a resume within the 1.4 s settle window is never disturbed by an older callback.</summary>
    private long _glowFlowGeneration;

    /// <summary>当前是否处于"流动"态（判定结果缓存，去重避免每次快照重启动画）。
    /// Whether the glow is currently flowing (cached gate; keeps snapshot storms from restarting the animation).</summary>
    private bool _glowFlowing;

    /// <summary>
    /// 按播放状态启停环境微光的"流动"：播放中对角光晕沿对角线缓缓往复，暂停/精简动效/熄屏剪枝下
    /// 从当前位置缓退回原点静止。判定走 <see cref="AmbientGlowFlowPolicy.ShouldFlow"/>（有单测），
    /// 这里只负责动画生命周期。调用点与 UpdateArtworkSpin 完全同源（同一批状态变化触发）。
    /// Starts or stops the ambient glow's flow from playback state: while playing the diagonal aura drifts
    /// slowly back and forth; paused, reduced motion, and pruning ease it home and still. The decision lives in
    /// the tested <see cref="AmbientGlowFlowPolicy.ShouldFlow"/>; this only owns the animation lifetime. It is
    /// invoked from exactly the same state changes as UpdateArtworkSpin.
    /// </summary>
    private void UpdateAmbientGlowFlow()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(UpdateAmbientGlowFlow);
            return;
        }

        if (AmbientGlowDrift is null)
            return;

        if (!IsLoaded || !IsVisible || !_isConnected || !CurrentMotion.UseContinuousMotion || IsAdvancePruned ||
            CornerHidesBackground || _currentMode != WindowMode.Taskbar || !AmbientGlow.IsVisible ||
            !SurfaceExperience.CapsuleRimLightEnabled)
        {
            StopAmbientGlowFlowForUnload();
            AmbientGlowDrift.X = AmbientGlowDrift.Y = 0;
            return;
        }

        // 与封面旋转同一份"期望播放态"：闩锁有效时跟图标走，暂停后光不会多流一拍。
        // Same believed playing-state as the artwork spin: while latched the glow follows the icons, never
        // flowing an extra beat after pause.
        var want = AmbientGlowFlowPolicy.ShouldFlow(
            BelievedPlaying,
            CurrentMotion.UseContinuousMotion,
            IsAdvancePruned);
        if (want == _glowFlowing)
            return;

        _glowFlowing = want;
        _glowFlowGeneration++;

        // 先取当前合成值再摘时钟：摘除后读 X/Y 只会拿到基值 0，慢停就无从"从当前位置"出发。
        // Capture the composed values before detaching clocks: after detach, X/Y read the base 0 and the
        // settle could no longer start "from the current position".
        var currentX = AmbientGlowDrift.X;
        var currentY = AmbientGlowDrift.Y;
        AmbientGlowDrift.BeginAnimation(TranslateTransform.XProperty, null);
        AmbientGlowDrift.BeginAnimation(TranslateTransform.YProperty, null);

        int ambientGlowFps = Math.Min(30, DisplayRefreshRatePolicy.CurrentDesiredFrameRate);

        if (!want)
        {
            // 慢停：缓退回原点（= 流动区间的正中），带代际门闩，恢复播放时旧回调自动失效。
            // Settle: ease back to the origin (the centre of the flow span) with a generation latch, so a
            // quick resume invalidates the callback.
            var generation = _glowFlowGeneration;
            var settleX = DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation(currentX, 0, new Duration(AmbientGlowFlowPolicy.SettleDuration))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.HoldEnd,
            });
            var settleY = DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation(currentY, 0, new Duration(AmbientGlowFlowPolicy.SettleDuration))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.HoldEnd,
            });
            Timeline.SetDesiredFrameRate(settleX, ambientGlowFps);
            Timeline.SetDesiredFrameRate(settleY, ambientGlowFps);
            settleX.Completed += (_, _) =>
            {
                if (generation != _glowFlowGeneration || _glowFlowing)
                    return;
                AmbientGlowDrift.BeginAnimation(TranslateTransform.XProperty, null);
                AmbientGlowDrift.BeginAnimation(TranslateTransform.YProperty, null);
                AmbientGlowDrift.X = 0;
                AmbientGlowDrift.Y = 0;
            };
            AmbientGlowDrift.BeginAnimation(TranslateTransform.XProperty, settleX);
            AmbientGlowDrift.BeginAnimation(TranslateTransform.YProperty, settleY);
            return;
        }

        // 入位：从当前位置滑到往复区间的一端（-Drift），到位后挂标准往复——静止位在区间正中，
        // 所以入位与往复在端点处无缝衔接，且光永远流经原点附近而不是偏向一侧。
        // Glide in: slide from the current position to one end of the ping-pong span (-Drift), then attach the
        // standard back-and-forth — the rest position sits at the span's centre, so the glide hands over
        // seamlessly at the endpoint and the light always travels near the origin instead of hanging off-centre.
        var drift = AmbientGlowFlowPolicy.DriftDistance;
        var startGeneration = _glowFlowGeneration;
        var glideX = DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation(currentX, -drift, new Duration(AmbientGlowFlowPolicy.DriftDuration))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        });
        var glideY = DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation(currentY, -drift, new Duration(AmbientGlowFlowPolicy.DriftDuration))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        });
        Timeline.SetDesiredFrameRate(glideX, ambientGlowFps);
        Timeline.SetDesiredFrameRate(glideY, ambientGlowFps);
        void AttachLoop()
        {
            if (startGeneration != _glowFlowGeneration || !_glowFlowing)
                return;
            int loopFps = Math.Min(30, DisplayRefreshRatePolicy.CurrentDesiredFrameRate);
            var loopX = DisplayRefreshRatePolicy.AtCurrentRate(new DoubleAnimation(-drift, drift, new Duration(AmbientGlowFlowPolicy.DriftDuration))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            });
            Timeline.SetDesiredFrameRate(loopX, loopFps);
            var loopY = loopX.Clone();
            Timeline.SetDesiredFrameRate(loopY, loopFps);
            AmbientGlowDrift.BeginAnimation(TranslateTransform.XProperty, loopX);
            AmbientGlowDrift.BeginAnimation(TranslateTransform.YProperty, loopY);
        }
        glideX.Completed += (_, _) => AttachLoop();
        AmbientGlowDrift.BeginAnimation(TranslateTransform.XProperty, glideX);
        AmbientGlowDrift.BeginAnimation(TranslateTransform.YProperty, glideY);
    }

    /// <summary>控件卸载时摘掉流动时钟：永续时钟不随视觉树消亡（与封面旋转同一类泄漏）。
    /// 重挂载后由 UpdateAmbientGlowFlow 重新判定。
    /// Detaches the flow clocks on unload: a forever clock outlives the visual tree (the same leak class as
    /// the artwork spin). UpdateAmbientGlowFlow re-evaluates on reload.</summary>
    private void StopAmbientGlowFlowForUnload()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(StopAmbientGlowFlowForUnload);
            return;
        }

        if (AmbientGlowDrift is null)
            return;

        _glowFlowGeneration++;
        _glowFlowing = false;
        var x = AmbientGlowDrift.X;
        var y = AmbientGlowDrift.Y;
        AmbientGlowDrift.BeginAnimation(TranslateTransform.XProperty, null);
        AmbientGlowDrift.BeginAnimation(TranslateTransform.YProperty, null);
        AmbientGlowDrift.X = x;
        AmbientGlowDrift.Y = y;
    }

}
