using System;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Components;

/// <summary>
/// 管理歌词时间轴、滚动与同步显字。横向胶囊独立绘制当句的字形，其他呈现方式沿用水平擦亮。
/// Coordinates lyric timing and follow scrolling. The horizontal capsule animates shaped glyphs, while
/// the other presentations use a gradient on the original text.
/// </summary>
public partial class TaskBarMediaControl
{
    private LyricDocument? _capsuleVocalDocument;
    private CapsuleVocalTimeline? _capsuleVocalTimeline;
    private double _capsuleVocalDuration;
    private bool _capsuleVocalAtPosition;

    // BUG-927: keep the old line's glyphs and marquee on its own clock. Transport already follows the next track.
    private double DisplayedLyricPosition => _pendingSpotifySnapshot is not null
        ? _heldSpotifyLyricPosition : TaskbarExperiencePolicy.GetLyricPosition(EffectiveSnapshot, DateTimeOffset.UtcNow);

    internal bool CapsuleHasVocalLine => _currentMode == WindowMode.Taskbar && _isConnected && BelievedPlaying &&
        SettingsManager.Current.LyricsEnabled && SongLyricsPanel.IsVisible && _capsuleVocalAtPosition &&
        ReferenceEquals(_capsuleVocalDocument, _snapshot.Lyrics?.Document);

    private void UpdateCapsuleVocalLine(MediaSnapshot snapshot, double position)
    {
        if (snapshot.Lyrics?.Document is not { Lines.Count: > 0 } document || !snapshot.IsConnected)
        {
            _capsuleVocalDocument = null;
            _capsuleVocalTimeline = null;
            _capsuleVocalAtPosition = false;
            return;
        }

        double duration = double.IsFinite(snapshot.Duration) && snapshot.Duration > 0 ? snapshot.Duration : 0;
        if (!ReferenceEquals(_capsuleVocalDocument, document) || _capsuleVocalDuration != duration)
        {
            _capsuleVocalDocument = document;
            _capsuleVocalDuration = duration;
            _capsuleVocalTimeline = new CapsuleVocalTimeline(document, duration);
        }

        _capsuleVocalAtPosition = _capsuleVocalTimeline?.Contains(position) == true;
    }

    /// <summary>擦亮帧间隔：约 30 帧每秒，与歌词行内的时间精度相称。
    /// Highlight frame interval: about 30 frames per second, matching the timing precision inside a lyric line.</summary>
    private const int LyricHighlightFrameIntervalMilliseconds = 33;

    /// <summary>启用擦亮时底色层的不透明度：同一支前景色压暗，形成"已唱/未唱"的对比；数值取自设置，用户可在歌词页调整。
    /// Opacity of the base layer while highlighting is active: the same foreground dimmed, which contrasts sung and unsung text.
    /// The value comes from the settings and is adjustable on the lyrics page.</summary>
    private static double LyricHighlightBaseOpacity => SettingsManager.Current.LyricsUnsungOpacityPercent / 100d;

    /// <summary>裁剪宽度小于该值时不显示高亮层，避免行首出现一条几乎没有宽度的杂线。
    /// Below this clip width the highlight layer stays hidden, which keeps a hair-width line from appearing at the line start.</summary>
    private const double LyricHighlightMinimumWidth = 0.5;

    /// <summary>
    /// 单行歌词裁剪高度：12pt Noto/Inter 的上伸部（如「爱」字头）需要高于旧 22 DIP 行框，否则 ClipToBounds 会削顶。
    /// Single-line lyric clip height: 12pt Noto/Inter ascenders (e.g. the crown of 爱) need more than the old 22 DIP row or ClipToBounds shaves the top.
    /// </summary>
    private const double TaskbarLyricRowClipHeightDip = 36;

    /// <summary>双行歌词模式下主/副行各自的裁剪高度。/ Per-row clip height when two lyric lines are shown.</summary>
    private const double TaskbarLyricDualRowClipHeightDip = 22;

    /// <summary>
    /// 歌词裁剪高度不得超过 SongInfo 内容区，否则 MainBorder 会在顶缘削掉 CJK 上伸笔画。
    /// Lyric clip height must not exceed the song-info content band or MainBorder shaves CJK ascenders at the top.
    /// </summary>
    private static double ResolveTaskbarLyricRowClipHeight(double contentHeight) =>
        Math.Clamp(TaskbarLyricRowClipHeightDip, 22, Math.Max(22, contentHeight - 2));

    private bool HasTwoTaskbarRows => _currentMode == WindowMode.Taskbar && !_isVertical &&
        SongLyricsPanel.Visibility == Visibility.Visible && SongLyricsSecondaryContainer.Visibility == Visibility.Visible;

    private bool HasLyricRail => !_compactGame && SettingsManager.Current.TaskbarExperience.RestProgressVisible && _snapshot.Duration > 0;

    private double TaskbarLyricRowHeight(double height) =>
        Math.Clamp((height - (HasLyricRail ? 5 : 1)) / 2, 1, TaskbarLyricDualRowClipHeightDip);

    private void ConfigureTaskbarLyricRowGeometry(double contentHeight, bool dualRow)
    {
        if (_currentMode == WindowMode.Taskbar && _isVertical)
        {
            SongLyricsPanel.VerticalAlignment = VerticalAlignment.Top;
            SongLyricsPanel.Margin = new Thickness(0);
            SongLyricsContainer.ClearValue(FrameworkElement.HeightProperty);
            SongLyricsContainer.Padding = new Thickness(0);
            SongLyricsContainer.VerticalAlignment = VerticalAlignment.Top;
            return;
        }

        SongLyricsPanel.VerticalAlignment = VerticalAlignment.Center;
        SongLyricsPanel.Margin = dualRow && HasLyricRail ? new Thickness(0, 0, 0, 4) : new Thickness(0);
        SongLyricsContainer.MinHeight = dualRow ? 0 : TaskbarLyricDualRowClipHeightDip;
        SongLyricsContainer.Padding = new Thickness(0);
        SongLyricsContainer.VerticalAlignment = VerticalAlignment.Center;
        if (dualRow)
        {
            double rowHeight = TaskbarLyricRowHeight(contentHeight);
            SongLyricsContainer.Height = rowHeight;
            SongLyricsSecondaryContainer.SetCurrentValue(FrameworkElement.HeightProperty, rowHeight);
        }
        else
        {
            SongLyricsContainer.ClearValue(FrameworkElement.HeightProperty);
            SongLyricsSecondaryContainer.SetCurrentValue(FrameworkElement.HeightProperty, double.NaN);
        }
    }

    /// <summary>裁剪矩形在容器高度不可用时的兜底高度。/ Fallback clip height used when the container height is unavailable.</summary>
    private const double LyricHighlightFallbackHeight = TaskbarLyricRowClipHeightDip;

    private readonly DispatcherTimer _lyricHighlightTimer;
    private LyricLine? _currentLyricLine;
    private LyricLine? _measuredLyricLine;
    private string _measuredLyricText = string.Empty;
    private double _measuredLyricFontSize = double.NaN;
    private double _measuredLyricAvailableWidth = double.NaN;
    private double _activeLyricTextWidth;
    private bool _lyricTimelineActive;
    private DateTimeOffset _lineStartedAt;
    private Brush? _karaokeBaseForeground;

    /// <summary>前沿液态羽化总宽度（DIP）：三段式光学柔光过渡，避免切字生硬同时保证 6 DIP 内进入低亮区。
    /// Total width of the liquid reveal frontier in DIP: 3-stop optical feather for silkier glyph sweeps.</summary>
    private const double LyricKaraokeSoftEdgeDip = 8.5;

    /// <summary>前沿柔光微染中点偏移（DIP）。/ Mid-frontier offset for the subtle album-tinted shimmer, in DIP.</summary>
    private const double LyricKaraokeFrontierMidDip = 2.2;

    /// <summary>前沿过渡落入未唱灰阶的收束偏移（DIP）。/ Inflection offset where the reveal settles smoothly into unsung dimness.</summary>
    private const double LyricKaraokeFrontierSettleDip = 5.4;

    /// <summary>
    /// 记录当前行，供逐字擦亮读取；换行时立即收起旧擦亮。
    /// Records the active line for syllable highlighting and hides the previous reveal immediately on a line change.
    /// </summary>
    /// <param name="line">当前行；位置早于第一行时为 null / Active line, null before the first line.</param>
    private void SetCurrentLyricLine(LyricLine? line)
    {
        if (ReferenceEquals(_currentLyricLine, line))
        {
            return;
        }
        if (_currentLyricLine is { } previous && line is not null &&
            previous.Start == line.Start && previous.End == line.End && previous.Text == line.Text &&
            previous.Words.SequenceEqual(line.Words))
        {
            _currentLyricLine = line;
            return;
        }

        ClearCapsuleGlyphs();
        _currentLyricLine = line;
        _capsuleCues = null;
        _lineStartedAt = DateTimeOffset.UtcNow;
        _measuredLyricLine = null;
        _measuredLyricText = string.Empty;
        // 换行必须先收起：新行的第一帧到来之前不能让上一行的亮区留在屏幕上。
        // A line change has to hide the layer first, so the previous line's reveal cannot stay on screen before the first frame
        // of the new one arrives.
        var clipHeight = ResolveLyricClipHeight();
        SongLyricsHighlightClip.Rect = new Rect(0, 0, 0, clipHeight);
        SongLyricsHighlight.Visibility = Visibility.Collapsed;
        if (SongLyricsActiveGlow is not null && SongLyricsActiveGlowClip is not null)
        {
            SongLyricsActiveGlowClip.Rect = new Rect(0, 0, 0, clipHeight);
            SongLyricsActiveGlow.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>
    /// 按当前状态刷新歌词时间轴与擦亮层。时间轴状态决定跟随滚动，用户开关只改变擦亮层，不重置滚动位置。
    /// Refreshes the lyric timeline and highlight layer for the current state. The timeline state decides follow scrolling, while the
    /// user switch changes only the highlight layer and never resets the scroll position.
    /// </summary>
    private void RefreshLyricHighlightPresentation()
    {
        var presentation = ResolveLyricHighlightPresentation();
        if (!presentation.AdvanceTimeline || ResolveCurrentLyricProgress() is null)
        {
            StopLyricHighlight();
            return;
        }

        var wasTimelineActive = _lyricTimelineActive;
        _lyricTimelineActive = true;
        if (!wasTimelineActive)
        {
            // 只有时间轴真的开始时才切到跟随式；仅开关擦亮层不会改写跑马灯 key 或回到行首。
            // Switch to follow mode only when the timeline actually starts. Toggling just the highlight layer does not rewrite the
            // marquee key or send the line back to its beginning.
            ReapplyLyricMarquee();
        }

        if (!presentation.ShowHighlight)
        {
            _lyricHighlightTimer.Stop();
            ClearCapsuleGlyphs();
            HideLyricHighlightLayer();
            RestoreLyricSolidForeground();
            return;
        }

        _karaokeBaseForeground ??= _inlineLyricForeground ?? SongLyrics.Foreground;
        if (UsesCapsuleGlyphs)
        {
            PresentCapsuleGlyphs(DisplayedLyricPosition);
            return;
        }
        if (_capsuleGlyphKey is not null) ClearCapsuleGlyphs();
        SongLyrics.Opacity = 1;
        if (!_lyricHighlightTimer.IsEnabled)
            _lyricHighlightTimer.Start();
        AdvanceLyricHighlight();
    }

    /// <summary>
    /// 关闭擦亮并还原外观。
    /// Turns highlighting off and restores the appearance.
    /// </summary>
    private void StopLyricHighlight()
    {
        var wasActive = _lyricTimelineActive;
        _lyricHighlightTimer.Stop();
        ClearCapsuleGlyphs();
        if (UsesCapsuleGlyphs) SetCapsuleLyricArrival(false, default);
        _lyricTimelineActive = false;
        _measuredLyricLine = null;
        HideLyricHighlightLayer();
        RestoreLyricSolidForeground();
        // 时间轴停止后这一行才离开跟随式；仅隐藏擦亮层不会走到这里，也不会改动滚动轨迹。
        // The line leaves follow mode only when its timeline stops. Merely hiding the highlight layer never comes through here and never
        // changes the scrolling trajectory.
        if (wasActive)
            ReapplyLyricMarquee();
    }

    /// <summary>
    /// 分别求解时间轴推进与擦亮层可见性。开关和高对比度只影响视觉层；暂停、不可见、后台剪枝与减少动效才停止时间轴。
    /// Separately resolves timeline advancement and highlight visibility. The switch and high contrast affect only the visual layer;
    /// pausing, invisibility, background pruning, and reduced motion stop the timeline itself.
    /// </summary>
    private LyricHighlightPolicy.PresentationState ResolveLyricHighlightPresentation() =>
        LyricHighlightPolicy.ResolvePresentationState(
            highlightEnabled: SettingsManager.Current.LyricsSyllableHighlightEnabled &&
                _snapshot.Lyrics?.Document.SyncType != LyricsSyncType.Unsynced,
            hasCurrentLine: _currentLyricLine is not null,
            connected: _snapshot.IsConnected,
            playing: EffectiveSnapshot.IsPlaying,
            lyricsVisible: SongLyricsPanel.Visibility == Visibility.Visible,
            controlVisible: IsVisible,
            isAdvancePruned: IsAdvancePruned,
            highContrast: SystemParameters.HighContrast,
            useContinuousMotion: CurrentMotion.UseContinuousMotion);

    private void AdvanceLyricHighlight()
    {
        using var operation = new UiFreezeWatchdog.Operation("Taskbar.LyricHighlight");
        var presentation = ResolveLyricHighlightPresentation();
        if (!presentation.AdvanceTimeline)
        {
            StopLyricHighlight();
            return;
        }

        var line = _currentLyricLine!;
        var position = DisplayedLyricPosition;
        if (!presentation.ShowHighlight)
        {
            _lyricHighlightTimer.Stop();
            ClearCapsuleGlyphs();
            HideLyricHighlightLayer();
            RestoreLyricSolidForeground();
            return;
        }

        if (UsesCapsuleGlyphs)
        {
            PresentCapsuleGlyphs(position);
            return;
        }
        if (_capsuleGlyphKey is not null) ClearCapsuleGlyphs();
        var progress = LyricHighlightPolicy.ResolveProgress(line, position, _lineStartedAt);
        if (progress is null)
        {
            StopLyricHighlight();
            return;
        }
        HideLyricHighlightLayer();
        EnsureLyricTextWidth(line);

        if (TryGetFollowWindow(out var sungWidth, out var windowWidth, out _, out _))
        {
            var visibleWidth = Math.Min(sungWidth, ResolveLyricGradientWidth());
            if (visibleWidth < LyricHighlightMinimumWidth)
            {
                ApplyLyricKaraokeGradient(ResolveFollowInset(SongLyrics.TextAlignment, windowWidth), 0);
                return;
            }

            var followLeft = ResolveFollowInset(SongLyrics.TextAlignment, windowWidth);
            ApplyLyricKaraokeGradient(followLeft, visibleWidth);
            return;
        }

        if (_isVertical && SongLyrics.TextWrapping == TextWrapping.Wrap && SongLyrics.ActualWidth > 0 &&
            _activeLyricTextWidth > SongLyrics.ActualWidth && _activeLyric.Length > 0)
        {
            ApplyWrappedLyricProgress(progress.Value);
            return;
        }
        var width = LyricHighlightPolicy.ResolveClipWidth(progress.Value, _activeLyricTextWidth);
        var left = ResolveLyricInset(SongLyrics.TextAlignment);
        if (width < LyricHighlightMinimumWidth)
        {
            ApplyLyricKaraokeGradient(left, 0);
            return;
        }

        ApplyLyricKaraokeGradient(left, width);
    }

    /// <summary>只隐藏擦亮视觉层，不改变时间轴或跑马灯状态。/ Hides only the reveal layer without changing the timeline or marquee state.</summary>
    private void HideLyricHighlightLayer()
    {
        var clipHeight = ResolveLyricClipHeight();
        SongLyricsHighlightClip.Rect = new Rect(0, 0, 0, clipHeight);
        SongLyricsHighlight.Visibility = Visibility.Collapsed;
        if (SongLyricsActiveGlow is not null && SongLyricsActiveGlowClip is not null)
        {
            SongLyricsActiveGlowClip.Rect = new Rect(0, 0, 0, clipHeight);
            SongLyricsActiveGlow.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>
    /// 当前歌词行已经唱到的比例（0–1），供跑马灯判断"擦亮是否贴近右边界"。没有音节时间轴或位置不可解时返回 null。
    /// Reveal progress of the active lyric line (0–1), which the marquee uses to decide whether the reveal has reached the right margin.
    /// Returns null without a syllable timeline or when the position cannot be resolved.
    /// </summary>
    private double? ResolveCurrentLyricProgress()
    {
        if (_currentLyricLine is not { } line)
            return null;

        var position = DisplayedLyricPosition;
        if (UsesCapsuleGlyphs)
        {
            if (!double.IsFinite(position)) return null;
            var cues = _capsuleCues ??= CapsuleLyricCues.ForDisplay(line, _activeLyric);
            return cues.Groups.Length > 0 && line.End > line.Start
                ? cues.SourceProgress(position, _activeLyric.Length) : null;
        }
        return LyricHighlightPolicy.ResolveProgress(line, position, _lineStartedAt);
    }

    /// <summary>
    /// 让跑马灯按"这一行现在有没有推进中的歌词时间轴"重新决策。擦亮开关不参与该决策。
    /// Lets the marquee re-decide whether this line has an advancing lyric timeline. The highlight switch does not participate.
    /// </summary>
    private void ReapplyLyricMarquee() => ApplyMarqueeLayout(ResolveMarqueeReplayWidth());

    private void EnsureLyricTextWidth(LyricLine line)
    {
        var fontSize = SongLyrics.FontSize;
        var availableWidth = double.IsFinite(SongLyrics.Width) && SongLyrics.Width > 0
            ? SongLyrics.Width
            : (double.IsFinite(SongLyrics.ActualWidth) && SongLyrics.ActualWidth > 0
                ? SongLyrics.ActualWidth
                : double.NaN);
        if (ReferenceEquals(_measuredLyricLine, line) &&
            string.Equals(_measuredLyricText, _activeLyric, StringComparison.Ordinal) &&
            Math.Abs(_measuredLyricFontSize - fontSize) < 0.01 &&
            (double.IsNaN(availableWidth) && double.IsNaN(_measuredLyricAvailableWidth) ||
             Math.Abs(_measuredLyricAvailableWidth - availableWidth) < 0.01))
        {
            return;
        }

        _measuredLyricLine = line;
        _measuredLyricText = _activeLyric;
        _measuredLyricFontSize = fontSize;
        _measuredLyricAvailableWidth = availableWidth;
        _activeLyricTextWidth = MeasureTextWidthExact(_activeLyric, SongLyrics);
    }

    /// <summary>
    /// 计算字形起点相对文本元素左边缘的内缩。
    /// Computes how far the glyph run is inset from the text element's left edge.
    /// </summary>
    private double ResolveLyricInset(TextAlignment alignment)
    {
        var availableWidth = double.IsFinite(SongLyrics.Width) && SongLyrics.Width > 0
            ? SongLyrics.Width
            : (double.IsFinite(SongLyrics.ActualWidth) && SongLyrics.ActualWidth > 0
                ? SongLyrics.ActualWidth
                : _activeLyricTextWidth);
        var displayedWidth = HasInlineLyricPreview && GetMarqueeState(SongLyrics) is { } state
            ? MeasureMarqueeWidth(state) : _activeLyricTextWidth;
        var slack = Math.Max(0, availableWidth - displayedWidth);
        return alignment switch
        {
            TextAlignment.Center => slack / 2,
            TextAlignment.Right => slack,
            _ => 0
        };
    }

    /// <summary>
    /// 跟随式窗口的内缩：窗口几乎总是比容器宽（起点为 0），只有在整行唱完、窗口滑到末尾而尾巴比容器短时才有留白，
    /// 因此这里用窗口自己的宽度换算，而不是用整行的宽度。
    /// Inset of a follow window: the window is almost always wider than its container (which means a zero inset), and only once the
    /// whole line has been sung and the window has slid to a tail shorter than the container does any slack appear, so this converts
    /// from the window's own width rather than from the whole line's.
    /// </summary>
    /// <param name="alignment">该行的对齐方式。/ Alignment of the line.</param>
    /// <param name="windowWidth">窗口整体宽度（DIP）。/ Total window width in DIP.</param>
    private double ResolveFollowInset(TextAlignment alignment, double windowWidth)
    {
        var availableWidth = double.IsFinite(SongLyrics.Width) && SongLyrics.Width > 0
            ? SongLyrics.Width
            : (double.IsFinite(SongLyrics.ActualWidth) && SongLyrics.ActualWidth > 0
                ? SongLyrics.ActualWidth
                : windowWidth);
        if (!double.IsFinite(availableWidth) || !double.IsFinite(windowWidth))
            return 0;

        var slack = Math.Max(0, availableWidth - windowWidth);
        return alignment switch
        {
            TextAlignment.Center => slack / 2,
            TextAlignment.Right => slack,
            _ => 0
        };
    }

    private double ResolveLyricClipHeight()
    {
        var height = SongLyricsHighlight.ActualHeight;
        if (!double.IsFinite(height) || height <= 0)
        {
            height = SongLyricsContainer.ActualHeight;
        }

        return double.IsFinite(height) && height > 0 ? height : LyricHighlightFallbackHeight;
    }

    private void RestoreLyricSolidForeground()
    {
        SongLyrics.Opacity = 1;
        if (_karaokeBaseForeground is not null)
        {
            SongLyrics.Foreground = _karaokeBaseForeground;
            _karaokeBaseForeground = null;
        }
        ApplyInlinePreviewForeground();
    }

    private void ApplyWrappedLyricProgress(double progress)
    {
        // BuildHighlightGeometry uses the shaped text's actual line breaks and bidi runs.
        // Reuse the fill until another complete grapheme has been sung.
        int end = Math.Clamp((int)Math.Floor(_activeLyric.Length * progress), 0, _activeLyric.Length);
        if (end < _activeLyric.Length) end = MarqueeTextBoundary.SnapBackward(_activeLyric, end);
        var bright = ResolveKaraokeBrightColor();
        var dim = ResolveKaraokeDimColor(bright);
        var key = (_activeLyric, end, SongLyrics.ActualWidth, SongLyrics.FontSize, SongLyrics.TextAlignment, bright, dim);
        if (_wrappedKey == key && SongLyrics.Foreground is DrawingBrush) return;
        var layout = FormatMarqueeText(_activeLyric, SongLyrics);
        layout.MaxTextWidth = SongLyrics.ActualWidth;
        layout.TextAlignment = SongLyrics.TextAlignment;
        var box = new Rect(0, 0, SongLyrics.ActualWidth, Math.Max(layout.Height, SongLyrics.ActualHeight));
        var fill = new DrawingGroup();
        using (var context = fill.Open())
        {
            context.DrawRectangle(new SolidColorBrush(dim), null, box);
            if (end > 0)
                context.DrawGeometry(new SolidColorBrush(bright), null, layout.BuildHighlightGeometry(new Point(), 0, end));
        }
        var brush = new DrawingBrush(fill)
        {
            ViewboxUnits = BrushMappingMode.Absolute, ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = box, Viewport = box
        };
        brush.Freeze();
        SongLyrics.Foreground = brush;
        _wrappedKey = key;
    }

    private (string, int, double, double, TextAlignment, Color, Color)? _wrappedKey;

    private double ResolveLyricGradientWidth()
    {
        if (GetMarqueeState(SongLyrics) is { Following: true } state && state.AvailableWidth > 0)
            return state.AvailableWidth - Math.Min(0, state.OffsetDip);
        if (double.IsFinite(SongLyrics.Width) && SongLyrics.Width > 0)
            return SongLyrics.Width;
        if (double.IsFinite(SongLyrics.ActualWidth) && SongLyrics.ActualWidth > 0)
            return SongLyrics.ActualWidth;
        return Math.Max(1, _activeLyricTextWidth);
    }

    private Color ResolveKaraokeBrightColor()
    {
        if (_karaokeBaseForeground is SolidColorBrush solid)
            return solid.Color;
        if (SongLyrics.Foreground is SolidColorBrush current)
            return current.Color;
        return Colors.White;
    }

    private Color ResolveKaraokeDimColor(Color bright) =>
        Color.FromArgb(
            (byte)Math.Clamp(LyricHighlightBaseOpacity * 255, 0, 255),
            bright.R,
            bright.G,
            bright.B);

    private static Color ResolveKaraokeFrontierMidColor(Color bright, Color dim)
    {
        byte midAlpha = (byte)Math.Clamp((int)Math.Round(bright.A * 0.78 + dim.A * 0.22), dim.A, bright.A);
        return Color.FromArgb(midAlpha, bright.R, bright.G, bright.B);
    }

    private void ApplyLyricKaraokeGradient(double leftInset, double sungWidthDip)
    {
        var width = Math.Max(1, ResolveLyricGradientWidth());
        var bright = ResolveKaraokeBrightColor();
        var dim = ResolveKaraokeDimColor(bright);
        bool rtl = KineticLyricPresenter.UseRtlShaping(_activeLyric);
        if (rtl && GetMarqueeState(SongLyrics) is not { Following: true })
            leftInset = Math.Max(0, width - _activeLyricTextWidth - leftInset);
        var brightEnd = Math.Clamp(leftInset + Math.Max(0, sungWidthDip), leftInset, width);

        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(rtl ? Math.Min(width, SongLyrics.ActualWidth > 0 ? SongLyrics.ActualWidth : width) : 0, 0),
            EndPoint = new Point(rtl ? Math.Min(0, SongLyrics.ActualWidth - width) : width, 0),
        };

        void AddStop(double offset, Color color)
        {
            offset = Math.Clamp(offset, 0, 1);
            if (brush.GradientStops.Count > 0 &&
                Math.Abs(brush.GradientStops[^1].Offset - offset) < 0.0001)
            {
                brush.GradientStops[^1] = new GradientStop(color, offset);
                return;
            }

            brush.GradientStops.Add(new GradientStop(color, offset));
        }

        var previewStart = ResolveInlinePreviewStartDip(leftInset);
        var currentEnd = Math.Min(width, previewStart ?? width);
        var hasSung = sungWidthDip >= LyricHighlightMinimumWidth;
        AddStop(0, hasSung && leftInset <= 0.5 ? bright : dim);
        if (hasSung)
        {
            if (leftInset > 0.5) AddStop(Math.Max(0, leftInset - 0.01) / width, dim);
            AddStop(leftInset / width, bright);
            AddStop(brightEnd / width, bright);
            if (brightEnd < currentEnd)
            {
                var midPos = Math.Min(currentEnd, brightEnd + LyricKaraokeFrontierMidDip);
                var settlePos = Math.Min(currentEnd, brightEnd + LyricKaraokeFrontierSettleDip);
                var endPos = Math.Min(currentEnd, brightEnd + LyricKaraokeSoftEdgeDip);
                var frontierMid = ResolveKaraokeFrontierMidColor(bright, dim);
                var settleAlpha = (byte)Math.Clamp(
                    (int)Math.Round(dim.A + (bright.A - dim.A) * 0.08),
                    dim.A,
                    Math.Max((int)dim.A, 102));
                var settleColor = Color.FromArgb(settleAlpha, bright.R, bright.G, bright.B);

                if (midPos > brightEnd + 0.1)
                    AddStop(midPos / width, frontierMid);
                if (settlePos > midPos + 0.1)
                    AddStop(settlePos / width, settleColor);
                if (endPos > settlePos + 0.1)
                    AddStop(endPos / width, dim);
                else
                    AddStop(settlePos / width, dim);
            }
        }
        if (previewStart is { } next && next < width)
        {
            AddStop(Math.Max(0, next - 0.01) / width, dim);
            // 逐字擦亮进行中，保持清晰的三级梯度：已唱(100%) > 本句未唱(dim) > 下一句预览(更柔和退后)，不再让预览反客为主比未唱更亮。
            // While karaoke reveal is active, preserve a strict 3-tier hierarchy: sung > current unsung > next-phrase preview.
            byte previewAlpha = (byte)Math.Clamp(
                (int)Math.Round(dim.A * 0.72),
                46,
                Math.Max(46, (int)dim.A - 12));
            var preview = Color.FromArgb(previewAlpha, bright.R, bright.G, bright.B);
            AddStop(next / width, preview);
            AddStop(1, preview);
        }
        else
            AddStop(1, hasSung && brightEnd >= width ? bright : dim);

        brush.Freeze();
        SongLyrics.Foreground = brush;
    }
}

/// <summary>Cached human-vocal intervals from the same adjusted document the capsule displays.</summary>
internal sealed class CapsuleVocalTimeline
{
    private static readonly HashSet<string> SectionLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "前奏", "间奏", "間奏", "间奏中", "間奏中", "尾奏", "过门", "過門", "纯音乐", "純音樂", "伴奏",
        "intro", "interlude", "outro", "instrumental break", "instrumental interlude", "guitar solo", "piano solo",
        "verse", "chorus", "bridge"
    };

    private static readonly HashSet<string> CreditLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "词", "詞", "曲", "词曲", "詞曲", "作词", "作詞", "作曲", "编曲", "編曲", "演唱", "歌手", "原唱",
        "制作", "製作", "制作人", "製作人", "录音", "錄音", "混音", "母带", "母帶", "和声", "和聲", "版权", "版權",
        "lyrics", "lyricist", "composer", "arranger", "artist", "vocals", "producer", "arranged by", "produced by"
    };

    private readonly (double Start, double End)[] _intervals = [];

    internal CapsuleVocalTimeline(LyricDocument document, double duration)
    {
        if (document.SyncType == LyricsSyncType.Unsynced) return;

        var intervals = new List<(double Start, double End)>();
        bool canBridge = false;
        var spans = new List<(double Start, double End, bool Break)>();
        int next = 0;
        for (int i = 0; i < document.Lines.Count; i++)
        {
            var line = document.Lines[i];
            if (!double.IsFinite(line.Start)) continue;
            if (!IsVocalCaption(line.Text))
            {
                spans.Add((line.Start, line.Start, true));
                continue;
            }

            next = Math.Max(i + 1, next);
            while (next < document.Lines.Count && (document.Lines[next].IsBackground ||
                   document.Lines[next].Start <= line.Start)) next++;
            double nextRow = next < document.Lines.Count ? document.Lines[next].Start : double.PositiveInfinity;
            bool hasTimedWords = false;
            foreach (var word in line.Words)
            {
                if (!double.IsFinite(word.Start) || !double.IsFinite(word.End) || word.End <= word.Start ||
                    !HasVocalCharacters(word.Text)) continue;

                hasTimedWords = true;
                spans.Add((Math.Max(line.Start, word.Start), word.End, false));
            }

            // LRC often extends the text display to the next timestamp or the end of the song.
            // Only a source-provided end can establish a stretch without vocals in that window.
            if (!hasTimedWords)
                spans.Add((line.Start, line.HasExplicitEnd && double.IsFinite(line.End) && line.End > line.Start
                    ? line.End : nextRow, false));
        }

        foreach (var span in spans.OrderBy(value => value.Start))
        {
            if (!span.Break) Append(span.Start, span.End);
            else if (canBridge)
            {
                var prior = intervals[^1];
                intervals[^1] = (prior.Start, PanelMelodyPolicy.ResolveCapsuleVocalHoldEnd(prior.End, span.Start,
                    duration, startsInstrumentalSection: true));
                canBridge = false;
            }
        }

        if (canBridge)
        {
            var prior = intervals[^1];
            intervals[^1] = (prior.Start, PanelMelodyPolicy.ResolveCapsuleVocalHoldEnd(prior.End,
                double.PositiveInfinity, duration));
        }
        _intervals = intervals.ToArray();

        void Append(double start, double end)
        {
            if (!(end > start)) return;
            if (canBridge)
            {
                var prior = intervals[^1];
                double holdUntil = PanelMelodyPolicy.ResolveCapsuleVocalHoldEnd(prior.End, start, duration);
                if (holdUntil >= start)
                {
                    intervals[^1] = (prior.Start, Math.Max(prior.End, end));
                    return;
                }

                intervals[^1] = (prior.Start, holdUntil);
            }
            intervals.Add((start, end));
            canBridge = true;
        }
    }

    internal bool Contains(double position)
    {
        if (!double.IsFinite(position)) return false;
        int low = 0, high = _intervals.Length - 1;
        while (low <= high)
        {
            int mid = (low + high) / 2;
            var interval = _intervals[mid];
            if (position < interval.Start) high = mid - 1;
            else if (position >= interval.End) low = mid + 1;
            else return true;
        }
        return false;
    }

    private static bool IsVocalCaption(string text)
    {
        if (LyricPlaceholderPolicy.IsPlaceholder(text)) return false;

        string caption = text.Trim().Trim('(', ')', '（', '）', '[', ']', '【', '】', '［', '］', '♪', '♫').Trim();
        if (SectionLabels.Contains(caption)) return false;

        int separator = caption.AsSpan().IndexOfAny(':', '：');
        return (separator < 0 || !CreditLabels.Contains(caption[..separator].Trim())) && HasVocalCharacters(caption);
    }

    private static bool HasVocalCharacters(string text)
    {
        foreach (var rune in text.EnumerateRunes())
            if (Rune.IsLetterOrDigit(rune)) return true;
        return false;
    }
}
