using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;
using AFMediaBar.ViewModels.Pages;
using AFMediaBar.Views.Windows;
using Wpf.Ui.Abstractions.Controls;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using Image = System.Windows.Controls.Image;
using TextBlock = System.Windows.Controls.TextBlock;

namespace AFMediaBar.Views.Pages
{
    /// <summary>
    /// 设置窗口中的「请喝奶茶」赞赏页：展示互动投喂口味、微信/支付宝收款码与爱发电入口。
    /// Sponsor / Tip Jar page in Settings: showcases playful treat picks, WeChat &amp; Alipay QR codes, and the Afdian entry.
    /// </summary>
    public partial class SponsorPage : INavigableView<SponsorViewModel>
    {
        /// <summary>
        /// 标记互动投喂按钮是否处于当前选中状态。
        /// Marks whether an interactive treat button is currently selected.
        /// </summary>
        public static readonly DependencyProperty IsSelectedProperty =
            DependencyProperty.RegisterAttached(
                "IsSelected",
                typeof(bool),
                typeof(SponsorPage),
                new PropertyMetadata(false));

        /// <summary>获取投喂按钮是否处于选中状态。 / Gets whether a treat button is currently selected.</summary>
        public static bool GetIsSelected(DependencyObject target) => (bool)target.GetValue(IsSelectedProperty);

        /// <summary>设置投喂按钮是否处于选中状态。 / Sets whether a treat button is currently selected.</summary>
        public static void SetIsSelected(DependencyObject target, bool value) => target.SetValue(IsSelectedProperty, value);

        internal static readonly DependencyProperty TreatHighContrastProperty =
            DependencyProperty.Register(nameof(TreatHighContrast), typeof(bool), typeof(SponsorPage), new PropertyMetadata(false));

        /// <summary>选中的口味使用系统高亮前景。 / Applies the system highlight text to the selected treat.</summary>
        public bool TreatHighContrast => (bool)GetValue(TreatHighContrastProperty);

        private static readonly KeySpline FallbackEaseOut = new(0.23d, 1d, 0.32d, 1d);
        private static readonly TimeSpan HoverDuration = TimeSpan.FromMilliseconds(180);
        private static readonly TimeSpan PressDuration = TimeSpan.FromMilliseconds(95);
        private static readonly TimeSpan SheenDuration = TimeSpan.FromMilliseconds(540);
        private static readonly TimeSpan WhisperDuration = TimeSpan.FromMilliseconds(220);
        private const int MaxActiveCelebrationParticles = 18;

        private readonly Random _random = new();
        private bool _isDialogOpen;
        private bool _isSubscribed;
        private int _celebrationCount;

        /// <summary>赞助页视图模型。 / View model for the Sponsor page.</summary>
        public SponsorViewModel ViewModel { get; }

        /// <summary>创建赞助页并装载收款码与主题配色。 / Creates the Sponsor page and initializes QR assets and theme accents.</summary>
        /// <param name="viewModel">注入的赞助页视图模型。 / Injected Sponsor page view model.</param>
        public SponsorPage(SponsorViewModel viewModel)
        {
            ViewModel = viewModel;
            DataContext = this;

            InitializeComponent();
            ApplyAccentPalette();
            LoadQrImages();
        }

        private void RegisterThanks_Click(object sender, RoutedEventArgs e) =>
            (Window.GetWindow(this) as SettingsWindow)?.NavigateToSetting("Thanks.Register");

        private void OpenThanks_Click(object sender, RoutedEventArgs e)
        {
            (Window.GetWindow(this) as SettingsWindow)?.NavigateToThanksPage();
        }

        private void OnPageLoaded(object sender, RoutedEventArgs e)
        {
            ViewModel.Activate();
            ApplyAccentPalette();

            if (!_isSubscribed)
            {
                _isSubscribed = true;
                ViewModel.TreatSelected += OnTreatSelected;
                ApplicationThemeManager.Changed += OnThemeChanged;
                SystemParameters.StaticPropertyChanged += OnSystemParameterChanged;
            }

            SettingsRevealAnimator.Play(sender as Panel);
        }

        private void OnPageUnloaded(object sender, RoutedEventArgs e)
        {
            ViewModel.Deactivate();

            if (_isSubscribed)
            {
                _isSubscribed = false;
                ViewModel.TreatSelected -= OnTreatSelected;
                ApplicationThemeManager.Changed -= OnThemeChanged;
                SystemParameters.StaticPropertyChanged -= OnSystemParameterChanged;
            }

            CelebrationCanvas.Children.Clear();
            _celebrationCount = 0;
        }

        private void OnThemeChanged(ApplicationTheme theme, Color accent) =>
            Dispatcher.InvokeAsync(ApplyAccentPalette);

        private void OnSystemParameterChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SystemParameters.HighContrast))
                Dispatcher.InvokeAsync(ApplyAccentPalette);
        }

        private void ApplyAccentPalette()
        {
            bool highContrast = SystemParameters.HighContrast;
            bool dark = SettingsGlassPalette.ResolveAppDarkMode();
            SetValue(TreatHighContrastProperty, highContrast);

            if (highContrast)
            {
                Resources["SponsorHeroWashBrush"] = Brushes.Transparent;
                Resources["SponsorHeroChipBgBrush"] = SystemColors.ControlBrush;
                Resources["SponsorHeroChipBorderBrush"] = SystemColors.WindowTextBrush;
                Resources["SponsorHeroChipFgBrush"] = SystemColors.WindowTextBrush;
                Resources["SponsorEmblemBgBrush"] = SystemColors.ControlBrush;
                Resources["SponsorEmblemBorderBrush"] = SystemColors.WindowTextBrush;
                Resources["SponsorEmblemFgBrush"] = SystemColors.HighlightBrush;
                Resources["SponsorTreatActiveBorderBrush"] = SystemColors.HighlightBrush;
                Resources["SponsorWhisperBorderBrush"] = SystemColors.WindowTextBrush;
                Resources["SponsorWeChatTintBrush"] = SystemColors.ControlBrush;
                Resources["SponsorWeChatBorderBrush"] = SystemColors.WindowTextBrush;
                Resources["SponsorWeChatHoverBorderBrush"] = SystemColors.HighlightBrush;
                Resources["SponsorWeChatInkBrush"] = SystemColors.WindowTextBrush;
                Resources["SponsorAlipayTintBrush"] = SystemColors.ControlBrush;
                Resources["SponsorAlipayBorderBrush"] = SystemColors.WindowTextBrush;
                Resources["SponsorAlipayHoverBorderBrush"] = SystemColors.HighlightBrush;
                Resources["SponsorAlipayInkBrush"] = SystemColors.WindowTextBrush;
                Resources["SponsorSheenBrush"] = Brushes.Transparent;
                return;
            }

            if (dark)
            {
                Resources["SponsorHeroWashBrush"] = CreateRadialWash(
                    new Point(0.90, 0.08),
                    0.78,
                    0.96,
                    new GradientStop(Color.FromArgb(0x0E, 0xFF, 0xFF, 0xFF), 0.0),
                    new GradientStop(Color.FromArgb(0x07, 0xFF, 0xFF, 0xFF), 0.48),
                    new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.0));
                Resources["SponsorHeroChipBgBrush"] = FrozenBrush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));
                Resources["SponsorHeroChipBorderBrush"] = FrozenBrush(Color.FromArgb(0x32, 0xFF, 0xFF, 0xFF));
                Resources["SponsorHeroChipFgBrush"] = FrozenBrush(Color.FromRgb(0xEE, 0xEE, 0xEE));
                Resources["SponsorEmblemBgBrush"] = CreateLinearBrush(
                    new Point(0, 0),
                    new Point(1, 1),
                    new GradientStop(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF), 0.0),
                    new GradientStop(Color.FromArgb(0x0B, 0xFF, 0xFF, 0xFF), 1.0));
                Resources["SponsorEmblemBorderBrush"] = FrozenBrush(Color.FromArgb(0x32, 0xFF, 0xFF, 0xFF));
                Resources["SponsorEmblemFgBrush"] = FrozenBrush(Color.FromRgb(0xEE, 0xEE, 0xEE));
                Resources["SponsorTreatActiveBorderBrush"] = FrozenBrush(Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF));
                Resources["SponsorWhisperBorderBrush"] = FrozenBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));

                Resources["SponsorWeChatTintBrush"] = FrozenBrush(Color.FromArgb(0x1E, 0x07, 0xC1, 0x60));
                Resources["SponsorWeChatBorderBrush"] = FrozenBrush(Color.FromArgb(0x46, 0x07, 0xC1, 0x60));
                Resources["SponsorWeChatHoverBorderBrush"] = FrozenBrush(Color.FromArgb(0xA4, 0x07, 0xC1, 0x60));
                Resources["SponsorWeChatInkBrush"] = FrozenBrush(Color.FromRgb(0x4C, 0xE8, 0x96));

                Resources["SponsorAlipayTintBrush"] = FrozenBrush(Color.FromArgb(0x1E, 0x16, 0x77, 0xFF));
                Resources["SponsorAlipayBorderBrush"] = FrozenBrush(Color.FromArgb(0x46, 0x16, 0x77, 0xFF));
                Resources["SponsorAlipayHoverBorderBrush"] = FrozenBrush(Color.FromArgb(0xA4, 0x16, 0x77, 0xFF));
                Resources["SponsorAlipayInkBrush"] = FrozenBrush(Color.FromRgb(0x72, 0xB0, 0xFF));

                Resources["SponsorSheenBrush"] = CreateLinearBrush(
                    new Point(0, 0),
                    new Point(1, 0),
                    new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.0),
                    new GradientStop(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF), 0.5),
                    new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.0));
            }
            else
            {
                Resources["SponsorHeroWashBrush"] = CreateRadialWash(
                    new Point(0.90, 0.08),
                    0.78,
                    0.96,
                    new GradientStop(Color.FromArgb(0x09, 0x00, 0x00, 0x00), 0.0),
                    new GradientStop(Color.FromArgb(0x04, 0x00, 0x00, 0x00), 0.48),
                    new GradientStop(Color.FromArgb(0x00, 0x00, 0x00, 0x00), 1.0));
                Resources["SponsorHeroChipBgBrush"] = FrozenBrush(Color.FromArgb(0x12, 0x00, 0x00, 0x00));
                Resources["SponsorHeroChipBorderBrush"] = FrozenBrush(Color.FromArgb(0x32, 0x00, 0x00, 0x00));
                Resources["SponsorHeroChipFgBrush"] = FrozenBrush(Color.FromRgb(0x2C, 0x2C, 0x2C));
                Resources["SponsorEmblemBgBrush"] = CreateLinearBrush(
                    new Point(0, 0),
                    new Point(1, 1),
                    new GradientStop(Color.FromArgb(0x16, 0x00, 0x00, 0x00), 0.0),
                    new GradientStop(Color.FromArgb(0x0B, 0x00, 0x00, 0x00), 1.0));
                Resources["SponsorEmblemBorderBrush"] = FrozenBrush(Color.FromArgb(0x32, 0x00, 0x00, 0x00));
                Resources["SponsorEmblemFgBrush"] = FrozenBrush(Color.FromRgb(0x2C, 0x2C, 0x2C));
                Resources["SponsorTreatActiveBorderBrush"] = FrozenBrush(Color.FromArgb(0xA8, 0x00, 0x00, 0x00));
                Resources["SponsorWhisperBorderBrush"] = FrozenBrush(Color.FromArgb(0x24, 0x00, 0x00, 0x00));

                Resources["SponsorWeChatTintBrush"] = FrozenBrush(Color.FromArgb(0x16, 0x07, 0xC1, 0x60));
                Resources["SponsorWeChatBorderBrush"] = FrozenBrush(Color.FromArgb(0x3E, 0x07, 0xC1, 0x60));
                Resources["SponsorWeChatHoverBorderBrush"] = FrozenBrush(Color.FromArgb(0x94, 0x07, 0xC1, 0x60));
                Resources["SponsorWeChatInkBrush"] = FrozenBrush(Color.FromRgb(0x05, 0x87, 0x43));

                Resources["SponsorAlipayTintBrush"] = FrozenBrush(Color.FromArgb(0x14, 0x16, 0x77, 0xFF));
                Resources["SponsorAlipayBorderBrush"] = FrozenBrush(Color.FromArgb(0x3C, 0x16, 0x77, 0xFF));
                Resources["SponsorAlipayHoverBorderBrush"] = FrozenBrush(Color.FromArgb(0x90, 0x16, 0x77, 0xFF));
                Resources["SponsorAlipayInkBrush"] = FrozenBrush(Color.FromRgb(0x0D, 0x59, 0xC8));

                Resources["SponsorSheenBrush"] = CreateLinearBrush(
                    new Point(0, 0),
                    new Point(1, 0),
                    new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.0),
                    new GradientStop(Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF), 0.5),
                    new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.0));
            }
        }

        private void LoadQrImages()
        {
            ApplyQrImage(WeChatQrImage, WeChatQrFallback, ViewModel.WeChatQrAssetPath, decodePixelHeight: 520);
            ApplyQrImage(AlipayQrImage, AlipayQrFallback, ViewModel.AlipayQrAssetPath, decodePixelHeight: 520);
        }

        private static void ApplyQrImage(Image target, UIElement fallback, string assetPath, int decodePixelHeight)
        {
            var bitmap = TryLoadPackBitmap(assetPath, decodePixelHeight);
            if (bitmap is not null)
            {
                target.Source = bitmap;
                target.Visibility = Visibility.Visible;
                fallback.Visibility = Visibility.Collapsed;
            }
            else
            {
                target.Source = null;
                target.Visibility = Visibility.Collapsed;
                fallback.Visibility = Visibility.Visible;
            }
        }

        private static BitmapImage? TryLoadPackBitmap(string assetPath, int decodePixelHeight)
        {
            if (string.IsNullOrWhiteSpace(assetPath))
                return null;

            try
            {
                var normalized = assetPath.Trim().TrimStart('/');
                var uri = new Uri($"pack://application:,,,/AFMediaBar;component/{normalized}", UriKind.Absolute);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelHeight = decodePixelHeight;
                bitmap.UriSource = uri;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch
            {
                return null;
            }
        }

        private void OnTreatSelected(object? sender, SponsorTreatKind treat)
        {
            var motion = MotionPolicy.ResolveCurrent();
            if (motion.UseTransitions)
            {
                PlayEmblemPulse();
                PlayWhisperReveal();
            }

            if (treat == SponsorTreatKind.MoralSupport && motion.UseDecorativeEffects)
            {
                SpawnCelebrationParticles();
            }
        }

        private void PlayEmblemPulse()
        {
            var scaleAnimation = new DoubleAnimationUsingKeyFrames
            {
                BeginTime = TimeSpan.Zero,
                Duration = new Duration(TimeSpan.FromMilliseconds(260)),
                FillBehavior = FillBehavior.HoldEnd,
            };
            scaleAnimation.KeyFrames.Add(new LinearDoubleKeyFrame(1.0d, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            scaleAnimation.KeyFrames.Add(new EasingDoubleKeyFrame(
                1.14d,
                KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(100)),
                new CubicEase { EasingMode = EasingMode.EaseOut }));
            scaleAnimation.KeyFrames.Add(new EasingDoubleKeyFrame(
                1.0d,
                KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(260)),
                new BackEase { Amplitude = 0.45d, EasingMode = EasingMode.EaseOut }));

            scaleAnimation.Completed += (_, _) =>
            {
                HeroEmblemScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                HeroEmblemScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                HeroEmblemScale.ScaleX = 1.0d;
                HeroEmblemScale.ScaleY = 1.0d;
            };

            HeroEmblemScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnimation, HandoffBehavior.SnapshotAndReplace);
            HeroEmblemScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnimation.Clone(), HandoffBehavior.SnapshotAndReplace);
        }

        private void PlayWhisperReveal()
        {
            var spline = ResolveEaseOut();
            WhisperBanner.BeginAnimation(OpacityProperty, null);
            WhisperOffset.BeginAnimation(TranslateTransform.YProperty, null);

            var opacityAnim = new DoubleAnimationUsingKeyFrames
            {
                BeginTime = TimeSpan.Zero,
                Duration = new Duration(WhisperDuration),
                FillBehavior = FillBehavior.HoldEnd,
            };
            opacityAnim.KeyFrames.Add(new LinearDoubleKeyFrame(0.35d, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            opacityAnim.KeyFrames.Add(new SplineDoubleKeyFrame(1.0d, KeyTime.FromTimeSpan(WhisperDuration), spline));
            opacityAnim.Completed += (_, _) =>
            {
                WhisperBanner.BeginAnimation(OpacityProperty, null);
                WhisperBanner.Opacity = 1.0d;
                WhisperOffset.BeginAnimation(TranslateTransform.YProperty, null);
                WhisperOffset.Y = 0d;
            };

            var offsetAnim = new DoubleAnimationUsingKeyFrames
            {
                BeginTime = TimeSpan.Zero,
                Duration = new Duration(WhisperDuration),
                FillBehavior = FillBehavior.HoldEnd,
            };
            offsetAnim.KeyFrames.Add(new LinearDoubleKeyFrame(4.5d, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            offsetAnim.KeyFrames.Add(new SplineDoubleKeyFrame(0d, KeyTime.FromTimeSpan(WhisperDuration), spline));

            WhisperBanner.BeginAnimation(OpacityProperty, opacityAnim, HandoffBehavior.SnapshotAndReplace);
            WhisperOffset.BeginAnimation(TranslateTransform.YProperty, offsetAnim, HandoffBehavior.SnapshotAndReplace);
        }

        private void SpawnCelebrationParticles()
        {
            if (CelebrationCanvas.ActualWidth <= 0 || CelebrationCanvas.ActualHeight <= 0)
                return;

            var origin = new Point(CelebrationCanvas.ActualWidth * 0.84, CelebrationCanvas.ActualHeight * 0.64);
            if (SpiritTreatButton.ActualWidth > 0 && SpiritTreatButton.ActualHeight > 0)
            {
                origin = SpiritTreatButton.TranslatePoint(
                    new Point(SpiritTreatButton.ActualWidth * 0.5, SpiritTreatButton.ActualHeight * 0.25),
                    CelebrationCanvas);
            }

            var palette = new[]
            {
                Color.FromRgb(0x68, 0x68, 0x68),
                Color.FromRgb(0x88, 0x88, 0x88),
                Color.FromRgb(0xA4, 0xA4, 0xA4),
                Color.FromRgb(0xBC, 0xBC, 0xBC),
            };

            const int burstCount = 6;
            for (var index = 0; index < burstCount; index++)
            {
                if (_celebrationCount >= MaxActiveCelebrationParticles)
                    break;

                _celebrationCount++;
                bool isHeart = index % 2 == 0;
                var color = palette[_random.Next(palette.Length)];
                var particle = new SymbolIcon
                {
                    Symbol = isHeart ? SymbolRegular.Heart16 : SymbolRegular.Sparkle16,
                    Filled = isHeart,
                    FontSize = 12 + _random.Next(0, 5),
                    Foreground = FrozenBrush(color),
                    Opacity = 0d,
                    IsHitTestVisible = false,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                };

                var translate = new TranslateTransform();
                var scale = new ScaleTransform(0.65, 0.65);
                var group = new TransformGroup();
                group.Children.Add(scale);
                group.Children.Add(translate);
                particle.RenderTransform = group;

                var startX = origin.X + (_random.NextDouble() * 58d - 29d);
                var startY = origin.Y + (_random.NextDouble() * 14d - 7d);
                Canvas.SetLeft(particle, startX);
                Canvas.SetTop(particle, startY);
                CelebrationCanvas.Children.Add(particle);

                var durationMs = 680 + _random.Next(0, 260);
                var delayMs = index * 36;
                var driftY = -(42d + _random.NextDouble() * 34d);
                var driftX = _random.NextDouble() * 36d - 18d;
                var duration = TimeSpan.FromMilliseconds(durationMs);
                var beginTime = TimeSpan.FromMilliseconds(delayMs);

                var moveY = new DoubleAnimation(0d, driftY, duration)
                {
                    BeginTime = beginTime,
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                };
                var moveX = new DoubleAnimation(0d, driftX, duration)
                {
                    BeginTime = beginTime,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                };
                var grow = new DoubleAnimation(0.65d, 1.15d, duration)
                {
                    BeginTime = beginTime,
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                };
                var fade = new DoubleAnimationUsingKeyFrames
                {
                    BeginTime = beginTime,
                    Duration = new Duration(duration),
                };
                fade.KeyFrames.Add(new LinearDoubleKeyFrame(0d, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.95d, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(durationMs * 0.22))));
                fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.85d, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(durationMs * 0.60))));
                fade.KeyFrames.Add(new LinearDoubleKeyFrame(0d, KeyTime.FromTimeSpan(duration)));

                fade.Completed += (_, _) =>
                {
                    CelebrationCanvas.Children.Remove(particle);
                    _celebrationCount = Math.Max(0, _celebrationCount - 1);
                };

                translate.BeginAnimation(TranslateTransform.YProperty, moveY);
                translate.BeginAnimation(TranslateTransform.XProperty, moveX);
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow.Clone());
                particle.BeginAnimation(OpacityProperty, fade);
            }
        }

        private void OnQrCardMouseEnter(object sender, MouseEventArgs e)
        {
            if (sender is not Button button)
                return;

            var parts = ResolveQrCardParts(button);
            var motion = MotionPolicy.ResolveCurrent();
            var duration = motion.UseTransitions ? HoverDuration : TimeSpan.Zero;
            var spline = ResolveEaseOut();

            AnimateScalar(parts.Lift, TranslateTransform.YProperty, motion.UseTransitions ? -3.5d : 0d, duration, spline);
            AnimateOpacity(parts.Shadow, motion.UseDecorativeEffects ? 1.0d : 0d, duration);
            AnimateOpacity(parts.AccentRim, 1.0d, duration);

            if (motion.UseDecorativeEffects)
            {
                PlayCardSheen(parts.SheenClip, parts.SheenBand, parts.SheenX);
            }
        }

        private void OnQrCardMouseLeave(object sender, MouseEventArgs e)
        {
            if (sender is not Button button)
                return;

            var parts = ResolveQrCardParts(button);
            var motion = MotionPolicy.ResolveCurrent();
            var duration = motion.UseTransitions ? HoverDuration : TimeSpan.Zero;
            var spline = ResolveEaseOut();

            AnimateScalar(parts.Lift, TranslateTransform.YProperty, 0d, duration, spline);
            AnimateScalar(parts.Scale, ScaleTransform.ScaleXProperty, 1.0d, duration, spline);
            AnimateScalar(parts.Scale, ScaleTransform.ScaleYProperty, 1.0d, duration, spline);
            AnimateOpacity(parts.Shadow, 0d, duration);
            AnimateOpacity(parts.AccentRim, 0d, duration);
        }

        private void OnQrCardMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not Button button || !MotionPolicy.ResolveCurrent().UseTransitions)
                return;

            var parts = ResolveQrCardParts(button);
            var spline = ResolveEaseOut();
            AnimateScalar(parts.Scale, ScaleTransform.ScaleXProperty, 0.985d, PressDuration, spline);
            AnimateScalar(parts.Scale, ScaleTransform.ScaleYProperty, 0.985d, PressDuration, spline);
        }

        private void OnQrCardMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is not Button button || !MotionPolicy.ResolveCurrent().UseTransitions)
                return;

            var parts = ResolveQrCardParts(button);
            var spline = ResolveEaseOut();
            AnimateScalar(parts.Scale, ScaleTransform.ScaleXProperty, 1.0d, PressDuration, spline);
            AnimateScalar(parts.Scale, ScaleTransform.ScaleYProperty, 1.0d, PressDuration, spline);
        }

        private void PlayCardSheen(FrameworkElement clipHost, Rectangle sheenBand, TranslateTransform sheenX)
        {
            double width = clipHost.ActualWidth;
            if (width <= 0)
                return;

            var sweep = new DoubleAnimation(-140d, width + 140d, SheenDuration)
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            var opacity = new DoubleAnimationUsingKeyFrames
            {
                BeginTime = TimeSpan.Zero,
                Duration = new Duration(SheenDuration),
            };
            opacity.KeyFrames.Add(new LinearDoubleKeyFrame(0d, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            opacity.KeyFrames.Add(new LinearDoubleKeyFrame(1d, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(140))));
            opacity.KeyFrames.Add(new LinearDoubleKeyFrame(0d, KeyTime.FromTimeSpan(SheenDuration)));

            sheenX.BeginAnimation(TranslateTransform.XProperty, sweep, HandoffBehavior.SnapshotAndReplace);
            sheenBand.BeginAnimation(OpacityProperty, opacity, HandoffBehavior.SnapshotAndReplace);
        }

        private async void OnWeChatQrClick(object sender, RoutedEventArgs e) =>
            await ShowQrZoomDialogAsync(isWeChat: true);

        private async void OnAlipayQrClick(object sender, RoutedEventArgs e) =>
            await ShowQrZoomDialogAsync(isWeChat: false);

        private async Task ShowQrZoomDialogAsync(bool isWeChat)
        {
            if (_isDialogOpen || SettingsWindow.FindDialogHost(this) is not { } host)
                return;

            _isDialogOpen = true;
            try
            {
                var assetPath = isWeChat ? ViewModel.WeChatQrAssetPath : ViewModel.AlipayQrAssetPath;
                var title = isWeChat
                    ? Localize("Sponsor.Qr.WeChat.Title", "微信赞赏")
                    : Localize("Sponsor.Qr.Alipay.Title", "支付宝投喂");
                var subtitle = Localize(
                    "Sponsor.Qr.Dialog.Subtitle",
                    "感谢认可，金额完全随意；能让你用得顺手就是最好的回报。");
                var closeText = Localize("Sponsor.Qr.Dialog.Close", "先不扫了，下次一定");

                var image = new Image
                {
                    Height = Math.Clamp(host.ActualHeight - 246, 160, 368),
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Source = TryLoadPackBitmap(assetPath, decodePixelHeight: 760),
                };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                image.SizeChanged += OnQrImageSizeChanged;

                var mat = new Border
                {
                    Background = Brushes.White,
                    Padding = new Thickness(12),
                    CornerRadius = new CornerRadius(16),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Child = image,
                };

                var caption = new TextBlock
                {
                    Margin = new Thickness(0, 12, 0, 0),
                    FontSize = 12.5,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    Text = subtitle,
                };
                caption.SetResourceReference(TextBlock.ForegroundProperty, "AfSettingsPopupMutedTextBrush");

                var content = new StackPanel
                {
                    Width = 330,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                content.Children.Add(mat);
                content.Children.Add(caption);

                var dialog = new ContentDialog(host)
                {
                    Title = title,
                    Content = content,
                    CloseButtonText = closeText,
                    DefaultButton = ContentDialogButton.Close,
                };
                dialog.SetResourceReference(FrameworkElement.StyleProperty, "AfSettingsDialogStyle");
                await dialog.ShowAsync();
            }
            catch
            {
                // Ignore cancellation or host teardown if the settings window closes while the dialog is open.
            }
            finally
            {
                _isDialogOpen = false;
            }
        }

        private void OnQrImageSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is FrameworkElement element && e.NewSize.Width > 0 && e.NewSize.Height > 0)
            {
                var clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width, e.NewSize.Height), 8, 8);
                clip.Freeze();
                element.Clip = clip;
            }
        }

        private void OnRoundedClipSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is FrameworkElement element && e.NewSize.Width > 0 && e.NewSize.Height > 0)
            {
                var clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width, e.NewSize.Height), 15, 15);
                clip.Freeze();
                element.Clip = clip;
            }
        }

        private QrCardParts ResolveQrCardParts(Button button) =>
            ReferenceEquals(button, WeChatQrButton)
                ? new QrCardParts(WeChatCardLift, WeChatCardScale, WeChatCardShadow, WeChatAccentRim, WeChatSheenClip, WeChatSheenBand, WeChatSheenX)
                : new QrCardParts(AlipayCardLift, AlipayCardScale, AlipayCardShadow, AlipayAccentRim, AlipaySheenClip, AlipaySheenBand, AlipaySheenX);

        private static void AnimateScalar(Animatable target, DependencyProperty property, double to, TimeSpan duration, KeySpline spline)
        {
            if (duration <= TimeSpan.Zero)
            {
                target.BeginAnimation(property, null);
                target.SetValue(property, to);
                return;
            }

            var animation = new DoubleAnimationUsingKeyFrames
            {
                BeginTime = TimeSpan.Zero,
                Duration = new Duration(duration),
                FillBehavior = FillBehavior.HoldEnd,
            };
            animation.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromTimeSpan(duration), spline));
            animation.Completed += (_, _) =>
            {
                target.BeginAnimation(property, null);
                target.SetValue(property, to);
            };
            target.BeginAnimation(property, animation, HandoffBehavior.SnapshotAndReplace);
        }

        private static void AnimateOpacity(UIElement target, double to, TimeSpan duration)
        {
            if (duration <= TimeSpan.Zero)
            {
                target.BeginAnimation(OpacityProperty, null);
                target.Opacity = to;
                return;
            }

            var animation = new DoubleAnimation(to, duration)
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.HoldEnd,
            };
            animation.Completed += (_, _) =>
            {
                target.BeginAnimation(OpacityProperty, null);
                target.Opacity = to;
            };
            target.BeginAnimation(OpacityProperty, animation, HandoffBehavior.SnapshotAndReplace);
        }

        private static KeySpline ResolveEaseOut() =>
            Application.Current?.TryFindResource("AfSplineEaseOut") as KeySpline ?? FallbackEaseOut;

        private static string Localize(string key, string fallback)
        {
            var resolved = Translations.Get(key);
            return string.Equals(resolved, key, StringComparison.Ordinal) ? fallback : resolved;
        }

        private static SolidColorBrush FrozenBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private static LinearGradientBrush CreateLinearBrush(Point start, Point end, params GradientStop[] stops)
        {
            var brush = new LinearGradientBrush(new GradientStopCollection(stops), start, end);
            brush.Freeze();
            return brush;
        }

        private static RadialGradientBrush CreateRadialWash(Point center, double radiusX, double radiusY, params GradientStop[] stops)
        {
            var brush = new RadialGradientBrush
            {
                Center = center,
                GradientOrigin = center,
                RadiusX = radiusX,
                RadiusY = radiusY,
                GradientStops = new GradientStopCollection(stops),
            };
            brush.Freeze();
            return brush;
        }

        private readonly record struct QrCardParts(
            TranslateTransform Lift,
            ScaleTransform Scale,
            Border Shadow,
            Border AccentRim,
            Grid SheenClip,
            Rectangle SheenBand,
            TranslateTransform SheenX);
    }
}
