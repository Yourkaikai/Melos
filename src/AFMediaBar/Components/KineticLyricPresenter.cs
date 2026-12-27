using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Resources;

namespace AFMediaBar.Components;

/// <summary>
/// Renders the active line with a soft, time-synced highlight and horizontal tracking
/// for overflowing text. The surrounding panel controls its line-level focus handoff.
/// </summary>
public sealed class KineticLyricPresenter : Grid
{
    private sealed class TokenSlot
    {
        public required GradientStop[] Stops { get; init; }
        public required TranslateTransform Translate { get; init; }
        public required ScaleTransform Scale { get; init; }
        public required bool IsWordRun { get; init; }
        public required bool IsWhitespace { get; init; }
        public double StartNorm { get; init; }
        public double EndNorm { get; init; }
        public double CenterNorm { get; init; }
    }

    private readonly LyricInkLight _inkLight = new();
    private CapsuleLyricCues? _cues;
    private double _position = double.NaN;

    private readonly UnclippedHorizontalHost _currentHost = new() { IsHitTestVisible = false };
    private readonly Grid _currentLayer = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
    // Snap the line to the window grid, never round each token's advance separately.
    // The ink clock uses the same fractional advances returned by FormattedText.
    private readonly StackPanel _currentPanel = new()
    {
        Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, UseLayoutRounding = false
    };
    private readonly TranslateTransform _currentPan = new();
    private readonly ScaleTransform _currentScale = new();

    private readonly List<TokenSlot> _currentSlots = new();

    private string _currentText = string.Empty;
    private LyricLine? _currentTiming;
    private bool _isPlaceholder;
    private double _currentLineWidth;
    private double _currentFontSize = 19.5;
    private int _visualCharCount = 1;

    // Adaptive palette colors
    private Color _sungColor = Colors.White;
    private Color _peakColor = Color.FromRgb(0xFF, 0xEC, 0xF0);
    private Color _unsungColor = Color.FromArgb(0x62, 0xFF, 0xDC, 0xE4);
    private Color _haloColor = Color.FromArgb(0x40, 0xFF, 0xEC, 0xF0);
    private double _inkLightScale = 1;
    private bool _paletteInitialized;
    private bool _paletteAnimating;
    private long _paletteAnimStart;
    private double _paletteAnimDurationSec;
    private Color _fromSung, _fromPeak, _fromUnsung, _fromHalo;
    private Color _toSung, _toPeak, _toUnsung, _toHalo;

    private double? _progress;
    private bool _showHighlight;
    private bool _lineIsRtl;
    private double _motionStrength;
    private bool _continuousMotion;
    private Color _previewColor;
    private double _focus = 1;

    private double _lastRenderedStageWidth;
    private readonly RectangleGeometry _horizontalViewportClip = new();
    private bool _maskFadeLeft;
    private bool _maskFadeRight;
    private double _maskStageWidth;

    public static readonly DependencyProperty LyricFontFamilyProperty = DependencyProperty.Register(
        nameof(LyricFontFamily), typeof(FontFamily), typeof(KineticLyricPresenter),
        new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public FontFamily LyricFontFamily
    {
        get => (FontFamily)GetValue(LyricFontFamilyProperty);
        set => SetValue(LyricFontFamilyProperty, value);
    }

    private FontFamily? _measuredFamily;
    private double _measuredDpi;

    public double CurrentLineWidth => _currentLineWidth;
    public double CurrentFontSize => _currentFontSize;
    public double DisplayedFontSize => _currentFontSize * _currentScale.ScaleY;
    public double? Progress => _progress;

    public KineticLyricPresenter()
    {
        ClipToBounds = false;
        Clip = _horizontalViewportClip;
        IsHitTestVisible = false;

        var motion = new TransformGroup();
        motion.Children.Add(_currentScale);
        motion.Children.Add(_currentPan);
        _currentLayer.RenderTransform = motion;
        _currentLayer.RenderTransformOrigin = new Point(0, 0.5);
        _currentLayer.Children.Add(_currentPanel);
        _currentHost.Child = _currentLayer;

        Children.Add(_currentHost);

        SizeChanged += (_, _) =>
        {
            UpdateViewportClip(ActualWidth, ActualHeight);
            if (ActualWidth > 40 && Math.Abs(ActualWidth - _lastRenderedStageWidth) > 8 && !string.IsNullOrEmpty(_currentText))
                BuildSlots(_currentText, _currentPanel, _currentSlots, out _currentLineWidth, out _currentFontSize, out _visualCharCount);
            ApplyCurrentWaveVisuals();
        };
        Unloaded += (_, _) => SettlePaletteTransition();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) SettlePaletteTransition();
        };
    }

    protected override AutomationPeer? OnCreateAutomationPeer() => null;

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size constraint)
    {
        // Rebuild after DPI propagation, even when the panel width in DIPs has not changed.
        if (_currentText.Length > 0 &&
            (!Equals(_measuredFamily, LyricFontFamily) || _measuredDpi != VisualTreeHelper.GetDpi(this).PixelsPerDip))
        {
            BuildSlots(_currentText, _currentPanel, _currentSlots, out _currentLineWidth, out _currentFontSize, out _visualCharCount);
            ApplyCurrentWaveVisuals();
        }
        return base.MeasureOverride(constraint);
    }

    public void ConfigurePalette(Color sung, Color peak, Color unsung, Color halo,
        bool useFocusPalette = false, bool animate = false, TimeSpan? duration = null)
    {
        var resolvedUnsung = Color.FromArgb((byte)Math.Max(unsung.A, Math.Round(sung.A * 0.62)), unsung.R, unsung.G, unsung.B);
        _inkLightScale = useFocusPalette ? PanelColorFieldPolicy.FocusLyricLightScale : 1;

        var morphDuration = duration ?? TimeSpan.FromMilliseconds(600);
        bool canAnimate = animate && _paletteInitialized && IsVisible && morphDuration > TimeSpan.Zero &&
                          (_sungColor != sung || _peakColor != peak || _unsungColor != resolvedUnsung || _haloColor != halo);

        _paletteInitialized = true;
        if (!canAnimate)
        {
            StopPaletteAnimationClock();
            _sungColor = _toSung = sung;
            _peakColor = _toPeak = peak;
            _unsungColor = _toUnsung = resolvedUnsung;
            _haloColor = _toHalo = halo;
            _inkLight.Accent = halo;
            ApplyCurrentWaveVisuals();
            return;
        }

        // Retarget smoothly from whichever intermediate perceptual frame is currently displayed.
        _fromSung = _sungColor;
        _fromPeak = _peakColor;
        _fromUnsung = _unsungColor;
        _fromHalo = _haloColor;
        _toSung = sung;
        _toPeak = peak;
        _toUnsung = resolvedUnsung;
        _toHalo = halo;
        _paletteAnimStart = Stopwatch.GetTimestamp();
        _paletteAnimDurationSec = Math.Max(0.05, morphDuration.TotalSeconds);
        if (!_paletteAnimating)
        {
            _paletteAnimating = true;
            _paletteLastRenderTick = 0;
            CompositionTarget.Rendering += PaletteTransition_Rendering;
        }
    }

    private long _paletteLastRenderTick;

    public void SettlePaletteTransition()
    {
        if (!_paletteAnimating) return;
        StopPaletteAnimationClock();
        _sungColor = _toSung;
        _peakColor = _toPeak;
        _unsungColor = _toUnsung;
        _haloColor = _toHalo;
        _inkLight.Accent = _toHalo;
        ApplyCurrentWaveVisuals();
    }

    private void StopPaletteAnimationClock()
    {
        if (!_paletteAnimating) return;
        _paletteAnimating = false;
        CompositionTarget.Rendering -= PaletteTransition_Rendering;
    }

    /// <summary>宿主窗口关闭时停止色彩时钟并清空所有逐词渐变槽位与字形子元素。 / Stops the palette clock and clears all per-token gradient slots and glyph visuals on host close.</summary>
    internal void ReleaseResources()
    {
        StopPaletteAnimationClock();
        _currentSlots.Clear();
        _currentPanel.Children.Clear();
        _currentLayer.OpacityMask = null;
        _currentText = string.Empty;
        _currentTiming = null;
        _cues = null;
    }

    private void PaletteTransition_Rendering(object? sender, EventArgs e)
    {
        if (!_paletteAnimating) return;
        long now = Stopwatch.GetTimestamp();
        double elapsed = Stopwatch.GetElapsedTime(_paletteAnimStart, now).TotalSeconds;
        double raw = Math.Clamp(elapsed / _paletteAnimDurationSec, 0.0, 1.0);
        if (raw < 1.0 && _paletteLastRenderTick != 0)
        {
            int capHz = Math.Clamp(HardwarePerformanceTierPolicy.CurrentBudget.MaxAnimationFrameRateHz, 30, 60);
            if (Stopwatch.GetElapsedTime(_paletteLastRenderTick, now).TotalMilliseconds < (1000.0 / capHz) - 0.8)
                return;
        }
        _paletteLastRenderTick = now;
        double eased = PerceptualColorAnimation.EaseFluidCrossfade(raw);

        _sungColor = PerceptualColorAnimation.Lerp(_fromSung, _toSung, eased);
        _peakColor = PerceptualColorAnimation.Lerp(_fromPeak, _toPeak, eased);
        _unsungColor = PerceptualColorAnimation.Lerp(_fromUnsung, _toUnsung, eased);
        _haloColor = PerceptualColorAnimation.Lerp(_fromHalo, _toHalo, eased);
        _inkLight.Accent = _haloColor;
        ApplyCurrentWaveVisuals();

        if (raw >= 1.0)
            StopPaletteAnimationClock();
    }

    public void SetLine(string text, bool isPlaceholder, LyricLine? timing = null)
    {
        bool sameContent = string.Equals(_currentText, text, StringComparison.Ordinal) &&
            _isPlaceholder == isPlaceholder && ReferenceEquals(_currentTiming, timing) &&
            (string.IsNullOrEmpty(text) || _currentSlots.Count > 0);
        _currentText = text;
        _currentTiming = timing;
        _isPlaceholder = isPlaceholder;
        _progress = null;
        _position = double.NaN;
        if (!sameContent)
        {
            _cues = CreateDisplayCues(text, timing);
            BuildSlots(text, _currentPanel, _currentSlots, out _currentLineWidth, out _currentFontSize, out _visualCharCount);
        }
        ApplyCurrentWaveVisuals();
    }

    private static CapsuleLyricCues? CreateDisplayCues(string text, LyricLine? timing)
    {
        if (string.IsNullOrEmpty(text) || timing is null || !double.IsFinite(timing.Start) ||
            !double.IsFinite(timing.End) || timing.End <= timing.Start)
            return null;

        // Display text can be trimmed while the original line still supplies timing.
        // Generate UTF-16 offsets against the same string that BuildSlots will shape.
        return CapsuleLyricCues.ForDisplay(timing, text);
    }

    public void SetFocus(Color previewColor, double scale, double progress)
    {
        _previewColor = previewColor;
        _focus = progress;
        _currentScale.ScaleX = scale;
        _currentScale.ScaleY = scale;
        ApplyCurrentWaveVisuals();
    }

    internal bool HasBacklightTail(double position) => _cues is not null && position < _cues.SettledAt;

    internal double? ResolveProgress(LyricLine line, double position) =>
        ReferenceEquals(_currentTiming, line) && _currentLineWidth > 0 && _inkLight.GetCursorX(position) is { } x
            ? Math.Clamp(x / _currentLineWidth, 0, 1)
            : LyricHighlightPolicy.ResolveProgress(line, position);

    public void SetProgress(double? progress, bool showHighlight, bool continuousMotion, double motionStrength,
        double position = double.NaN)
    {
        if (_position.Equals(position) && _progress == progress && _showHighlight == showHighlight &&
            _continuousMotion == continuousMotion && _motionStrength == motionStrength) return;
        _position = position;
        _progress = progress;
        _showHighlight = showHighlight;
        _continuousMotion = continuousMotion;
        _motionStrength = motionStrength;
        ApplyCurrentWaveVisuals();
    }

    /// <summary>
    /// Tokenizes lyrics into native-kerned Latin/numeric word runs and individual CJK graphemes.
    /// Keeps words like "political" and "abyss" in one TextBlock so DirectWrite kerning stays flawless,
    /// while 5-stop LinearGradientBrush sweeps continuously letter-by-letter across every token.
    /// </summary>
    private static List<(string Text, bool IsWordRun, bool IsWhitespace)> Tokenize(string text, out int visualCharCount)
    {
        var tokens = new List<(string Text, bool IsWordRun, bool IsWhitespace)>();
        var wordBuf = new StringBuilder();
        visualCharCount = 0;

        void FlushWord()
        {
            if (wordBuf.Length > 0)
            {
                tokens.Add((wordBuf.ToString(), IsWordRun: true, IsWhitespace: false));
                wordBuf.Clear();
            }
        }

        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            string g = enumerator.GetTextElement();
            if (string.IsNullOrEmpty(g)) continue;
            visualCharCount++;

            if (string.IsNullOrWhiteSpace(g))
            {
                FlushWord();
                tokens.Add((g, IsWordRun: false, IsWhitespace: true));
                continue;
            }

            if (IsLatinWordElement(g, wordBuf.Length > 0))
            {
                wordBuf.Append(g);
            }
            else
            {
                FlushWord();
                tokens.Add((g, IsWordRun: false, IsWhitespace: false));
            }
        }

        FlushWord();
        visualCharCount = Math.Max(1, visualCharCount);
        return tokens;
    }

    internal static bool IsLatinWordElement(string grapheme, bool insideWord)
    {
        char c = grapheme[0];
        if (c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            return true;
        if (char.IsLetterOrDigit(grapheme, 0) && c is not (>= '\u2e80' and <= '\u9fff' or
            >= '\uac00' and <= '\ud7af' or >= '\uf900' and <= '\ufaff') && char.ConvertToUtf32(grapheme, 0) < 0x20000)
            return true;
        // Keep apostrophes & hyphens glued inside English words ("What'd", "don't", "self-made")
        if (insideWord && c is '\'' or '\u2019' or '-')
            return true;
        return false;
    }

    internal static double PrefixAdvance(Rect? bounds, double width, bool rtl) =>
        bounds is { IsEmpty: false } box ? Math.Clamp(rtl ? -box.Left : box.Right, 0, width) : 0;

    private void BuildSlots(string text, StackPanel panel, List<TokenSlot> slots, out double totalWidth, out double chosenFontSize, out int visualCharCount)
    {
        panel.Children.Clear();
        slots.Clear();
        _inkLight.SetLine([], 0);
        totalWidth = 0;
        chosenFontSize = 19.5;
        visualCharCount = 1;

        if (string.IsNullOrEmpty(text))
            return;

        double stageWidth = ActualWidth > 40 ? ActualWidth : 366;
        _lastRenderedStageWidth = stageWidth;
        UpdateViewportClip(stageWidth, ActualHeight > 0 ? ActualHeight : 32);

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        _measuredDpi = dpi;
        _measuredFamily = LyricFontFamily;
        var typeface = new Typeface(LyricFontFamily, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
        var culture = Translations.ActiveCulture;
        bool rtl = _lineIsRtl = UseRtlShaping(text);
        var direction = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        // Adaptive editorial sizing: 19.5 DIP for concise lines, smoothly scaling for longer English/CJK lines
        double[] candidateSizes = _isPlaceholder ? [16.5, 15.0] : [19.5, 18.3, 17.0, 15.8, 14.7];
        chosenFontSize = candidateSizes[^1];
        foreach (double size in candidateSizes)
        {
            var probe = new FormattedText(text, culture, direction, typeface, size, Brushes.White, dpi);
            totalWidth = probe.WidthIncludingTrailingWhitespace;
            chosenFontSize = size;
            if (totalWidth <= stageWidth - 6)
                break;
        }

        var tokens = Tokenize(text, out visualCharCount);
        if (rtl)
        {
            // Let WPF shape contextual forms and mixed-direction runs in a single line.
            tokens.Clear();
            tokens.Add((text, true, false));
        }
        if (tokens.Count == 0) return;

        // Measure exact horizontal spans for continuous intra-word gradient sweep
        double cursorX = 0;
        var startXs = new double[tokens.Count];
        var endXs = new double[tokens.Count];
        var sourceEdges = new double[text.Length + 1];
        int sourceOffset = 0;
        for (int i = 0; i < tokens.Count; i++)
        {
            string measureText = tokens[i].IsWhitespace ? " " : tokens[i].Text;
            var ft = new FormattedText(measureText, culture, direction, typeface, chosenFontSize, Brushes.White, dpi);
            double w = ft.WidthIncludingTrailingWhitespace;
            startXs[i] = cursorX;
            if (_cues is not null)
            {
                double priorEdge = cursorX;
                foreach (int boundary in StringInfo.ParseCombiningCharacters(measureText))
                {
                    if (boundary == 0) continue;
                    var prefix = ft.BuildHighlightGeometry(new Point(), 0, boundary);
                    double advance = PrefixAdvance(prefix?.Bounds, w, rtl);
                    sourceEdges[sourceOffset + boundary] = Math.Max(priorEdge, cursorX + advance);
                    priorEdge = sourceEdges[sourceOffset + boundary];
                }
            }
            cursorX += w;
            sourceOffset += tokens[i].Text.Length;
            sourceEdges[sourceOffset] = cursorX;
            endXs[i] = cursorX;
        }
        totalWidth = Math.Max(1.0, cursorX);
        if (_cues is not null)
        {
            var spans = _cues.Groups.Where(cue => cue.End > cue.Onset).Select(cue =>
                new LyricInkLight.Span(cue, sourceEdges[cue.Start], sourceEdges[cue.Start + cue.Length])).ToArray();
            _inkLight.SetLine(spans, chosenFontSize);
        }

        Color initialColor = _isPlaceholder ? _unsungColor : _sungColor;
        for (int i = 0; i < tokens.Count; i++)
        {
            double tokenWidth = endXs[i] - startXs[i];
            int count = Math.Clamp((int)Math.Ceiling(tokenWidth / (chosenFontSize * 0.30)), 4, 48) + 1;
            var stops = new GradientStop[count];
            var stopCollection = new GradientStopCollection(count);
            for (int k = 0; k < count; k++)
            {
                var stop = new GradientStop(initialColor, k / (double)(count - 1));
                stops[k] = stop;
                stopCollection.Add(stop);
            }

            var brush = new LinearGradientBrush(stopCollection, new Point(rtl ? 1 : 0, 0.5), new Point(rtl ? 0 : 1, 0.5));
            var translate = new TranslateTransform();
            var scale = new ScaleTransform(1, 1);
            var group = new TransformGroup();
            group.Children.Add(scale);
            group.Children.Add(translate);

            var tb = new TextBlock
            {
                FlowDirection = direction,
                Text = tokens[i].IsWhitespace ? "\u00A0" : tokens[i].Text,
                FontFamily = LyricFontFamily,
                FontSize = chosenFontSize,
                FontWeight = FontWeights.Medium,
                Foreground = brush,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.78),
                RenderTransform = group,
                IsHitTestVisible = false
            };

            panel.Children.Add(tb);
            double sNorm = startXs[i] / totalWidth;
            double eNorm = endXs[i] / totalWidth;
            slots.Add(new TokenSlot
            {
                Stops = stops,
                Translate = translate,
                Scale = scale,
                IsWordRun = tokens[i].IsWordRun,
                IsWhitespace = tokens[i].IsWhitespace,
                StartNorm = sNorm,
                EndNorm = eNorm,
                CenterNorm = (sNorm + eNorm) * 0.5
            });
        }
    }

    private int _waveBatch;
    private bool _waveDirty;

    internal readonly struct WaveScope(KineticLyricPresenter owner) : IDisposable
    {
        public void Dispose()
        {
            if (--owner._waveBatch == 0 && owner._waveDirty)
                owner.ApplyCurrentWaveVisuals();
        }
    }

    internal WaveScope BatchWaveUpdates()
    {
        _waveBatch++;
        return new WaveScope(this);
    }

    internal static bool UseRtlShaping(string text) =>
        text.Any(ch => ch is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFC');

    private void ApplyCurrentWaveVisuals()
    {
        if (_waveBatch > 0) { _waveDirty = true; return; }
        _waveDirty = false;
        if (_currentSlots.Count == 0)
        {
            return;
        }

        double stageW = ActualWidth > 40 ? ActualWidth : 366;
        double? highlight = _showHighlight ? _progress : null;
        double strength = highlight.HasValue && _continuousMotion ? _motionStrength * _focus : 0;
        _inkLight.SetTime(_position, strength * _inkLightScale * (_cues?.Timed == true ? 1 : 0.72));
        foreach (var slot in _currentSlots)
        {
            ResolveSlotTransform(slot, highlight, out double y, out double scale);
            slot.Translate.Y = y;
            slot.Scale.ScaleX = scale;
            slot.Scale.ScaleY = scale;

            for (int k = 0; k < slot.Stops.Length; k++)
            {
                double u = slot.Stops[k].Offset;
                double sampleNorm = slot.StartNorm + (slot.EndNorm - slot.StartNorm) * u;
                var color = ResolveWaveColorAt(sampleNorm, highlight);
                var focusedInk = _focus < 1 ? LerpColor(_previewColor, color, _focus) : color;
                var tinted = _inkLight.Tint(focusedInk, sampleNorm * _currentLineWidth);
                if (slot.Stops[k].Color != tinted) slot.Stops[k].Color = tinted;
            }
        }

        UpdateHorizontalPan(_progress, stageW);
    }

    private double ResolveWaveSpread() => Math.Clamp(2.8 / Math.Max(6, _visualCharCount), 0.085, 0.19);

    private Color ResolveWaveColorAt(double sampleNorm, double? progress)
    {
        if (_isPlaceholder) return _unsungColor;
        if (progress is not { } p) return _sungColor;

        if (p <= 0) return _unsungColor;
        if (p >= 1) return _sungColor;
        // Keep the near-white crest around the syllable front. Sung ink settles into the album color.
        double spread = Math.Min(0.16, 0.88 / Math.Max(1, _visualCharCount));
        double wave = SmoothStep(sampleNorm - spread, sampleNorm + spread, p);
        double crest = 4.0 * wave * (1.0 - wave);

        Color baseGrad = LerpColor(_unsungColor, _sungColor, wave);
        return LerpColor(baseGrad, _peakColor, crest);
    }

    private void ResolveSlotTransform(TokenSlot slot, double? progress, out double y, out double scale)
    {
        if (_isPlaceholder || slot.IsWhitespace || progress is not { } p)
        {
            y = 0;
            scale = 1.0;
            return;
        }

        double liftStrength = _continuousMotion ? _motionStrength * SmoothStep(0.0, 0.06, p) : 0;
        if (liftStrength <= 0.01)
        {
            y = 0;
            scale = 1.0;
            return;
        }

        double spread = ResolveWaveSpread();
        double wave = SmoothStep(slot.CenterNorm - spread, slot.CenterNorm + spread, p);
        double crest = 4.0 * wave * (1.0 - wave);

        // Restrained silky buoyancy (words stay unified near baseline; zero superscript/jumpy glyph artifacts!)
        double maxLift = slot.IsWordRun ? 0.90 : 1.20;
        double maxScale = slot.IsWordRun ? 0.016 : 0.022;
        y = (1.0 - wave) * 0.45 * liftStrength - crest * maxLift * liftStrength - wave * 0.15 * liftStrength;
        scale = 1.0 + crest * maxScale * liftStrength;
    }

    private void UpdateViewportClip(double width, double height)
    {
        double w = Math.Max(0, width);
        double h = Math.Max(32, height);
        // Strict horizontal clipping at [0, width] with generous vertical headroom so
        // line transitions, buoyancy, descenders, and halos are never vertically sliced.
        _horizontalViewportClip.Rect = new Rect(0, -40, w, h + 80);
    }

    private void UpdateHorizontalPan(double? progress, double stageW)
    {
        UpdateViewportClip(stageW, ActualHeight > 0 ? ActualHeight : 32);
        // A paused seek may replace a line and set its progress before WPF arranges
        // the new tokens. ActualWidth can still describe the previous, longer line.
        double effectiveWidth = _currentLineWidth;
        if (effectiveWidth <= stageW - 2)
        {
            _currentPan.X = 0;
            UpdateHorizontalEdgeMask(false, false, stageW);
            return;
        }

        if (progress is not { } p)
        {
            _currentPan.X = _lineIsRtl ? stageW - effectiveWidth : 0;
            UpdateHorizontalEdgeMask(_lineIsRtl, !_lineIsRtl, stageW);
            return;
        }

        double overflow = Math.Max(0, effectiveWidth - (stageW - 10));
        double focusX = (_lineIsRtl ? 1 - p : p) * effectiveWidth;
        double targetPan = -Math.Clamp(focusX - stageW * 0.48, 0, overflow);
        _currentPan.X = targetPan * _focus;

        bool fadeLeft = _currentPan.X < -1.0;
        bool fadeRight = effectiveWidth * _currentScale.ScaleX + _currentPan.X > stageW - 2.0;
        UpdateHorizontalEdgeMask(fadeLeft, fadeRight, stageW);
    }

    private void UpdateHorizontalEdgeMask(bool fadeLeft, bool fadeRight, double stageW)
    {
        if (fadeLeft == _maskFadeLeft && fadeRight == _maskFadeRight && Math.Abs(stageW - _maskStageWidth) < 4)
            return;

        _maskFadeLeft = fadeLeft;
        _maskFadeRight = fadeRight;
        _maskStageWidth = stageW;

        if (!fadeLeft && !fadeRight)
        {
            OpacityMask = null;
            return;
        }

        double fadeFrac = stageW > 40 ? Math.Clamp(22.0 / stageW, 0.03, 0.14) : 0.06;
        // Absolute mapping anchors the left/right fade stationary at viewport [0, stageW] even while child text pans!
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(0, 0),
            EndPoint = new Point(Math.Max(1, stageW), 0)
        };
        if (fadeLeft)
        {
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), fadeFrac));
        }
        else
        {
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), 0.0));
        }

        if (fadeRight)
        {
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), 1.0 - fadeFrac));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.0));
        }
        else
        {
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), 1.0));
        }

        brush.Freeze();
        OpacityMask = brush;
    }

    /// <summary>
    /// Measures and arranges overflowing lyric rows at their full intrinsic width without installing a
    /// pre-transform WPF LayoutClip, so trailing words remain intact when panned into the viewport.
    /// </summary>
    private sealed class UnclippedHorizontalHost : Decorator
    {
        protected override Size MeasureOverride(Size constraint)
        {
            if (Child is null) return new Size(0, 0);
            Child.Measure(new Size(double.PositiveInfinity, constraint.Height));
            double w = double.IsInfinity(constraint.Width) ? Child.DesiredSize.Width : Math.Min(constraint.Width, Child.DesiredSize.Width);
            return new Size(w, Child.DesiredSize.Height);
        }

        protected override Size ArrangeOverride(Size arrangeSize)
        {
            if (Child is not null)
            {
                double w = Math.Max(arrangeSize.Width, Child.DesiredSize.Width);
                double y = (arrangeSize.Height - Child.DesiredSize.Height) * 0.5;
                Child.Arrange(new Rect(0, y, w, Child.DesiredSize.Height));
            }
            return arrangeSize;
        }

        protected override Geometry? GetLayoutClip(Size layoutSlotSize) => null;
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / Math.Max(0.0001, edge1 - edge0), 0, 1);
        return t * t * (3.0 - 2.0 * t);
    }

    private static Color LerpColor(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromArgb(
            (byte)Math.Clamp(Math.Round(a.A + (b.A - a.A) * t), 0, 255),
            (byte)Math.Clamp(Math.Round(a.R + (b.R - a.R) * t), 0, 255),
            (byte)Math.Clamp(Math.Round(a.G + (b.G - a.G) * t), 0, 255),
            (byte)Math.Clamp(Math.Round(a.B + (b.B - a.B) * t), 0, 255));
    }
}
