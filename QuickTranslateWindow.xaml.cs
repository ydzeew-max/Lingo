using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Lingo.Services;
using Lingo.Controls;
using WpfClipboard = System.Windows.Clipboard;
using WpfColor = System.Windows.Media.Color;
using WpfApplication = System.Windows.Application;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfBrush = System.Windows.Media.Brush;
using WpfComboBox = System.Windows.Controls.ComboBox;
using WpfPoint = System.Windows.Point;

namespace Lingo
{
    public partial class QuickTranslateWindow : Window
    {
        private static readonly string[] SupportedLanguages = new[]
        {
            "Русский",
            "English",
            "Deutsch (Немецкий)",
            "Français (Французский)",
            "Español (Испанский)",
            "Italiano (Итальянский)",
            "中文 (Китайский)",
            "日本語 (Японский)",
            "한국어 (Корейский)",
            "Português (Португальский)",
            "Türkçe (Турецкий)",
            "العربية (Арабский)",
            "Polski (Польский)",
            "Українська (Украинский)",
            "Nederlands (Нидерландский)"
        };

        private static readonly SolidColorBrush EmeraldBrush = CreateFrozenBrush(WpfColor.FromRgb(52, 211, 153));

        private static SolidColorBrush CreateFrozenBrush(WpfColor color)
        {
            var b = new SolidColorBrush(color);
            b.Freeze();
            return b;
        }

        private readonly IntPtr _targetHwnd;
        private readonly SelectionHelper.POINT _cursorPt;
        private string _originalText;
        private string _sourceLang = "English";
        private string _targetLang = "Русский";
        private bool _isInitializing = true;
        private bool _isPinned = false;
        private bool _isClosing = false;
        private bool _isManualInputMode = false;
        private double _swapRotation = 0;
        private DateTime _shownTime;
        private CancellationTokenSource? _cts;
        private TextToSpeechService? _tts;
        private DispatcherTimer? _copyTimer;

        public QuickTranslateWindow(IntPtr targetHwnd, SelectionHelper.POINT cursorPt, string selectedText)
        {
            InitializeComponent();
            _targetHwnd = targetHwnd;
            _cursorPt = cursorPt;
            _originalText = selectedText ?? string.Empty;
            _shownTime = DateTime.UtcNow;

            SourceLangCombo.ItemsSource = SupportedLanguages;
            TargetLangCombo.ItemsSource = SupportedLanguages;

            Loaded += QuickTranslateWindow_Loaded;
            Unloaded += QuickTranslateWindow_Unloaded;
        }

        private void QuickTranslateWindow_Loaded(object sender, RoutedEventArgs e)
        {
            _shownTime = DateTime.UtcNow;
            ApplySmartPositioning();
            PlayEntranceAnimation();

            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    SelectionHelper.SetForegroundWindow(hwnd);
                }
                Activate();
                Focus();
            }
            catch { }

            InitializeLanguagesAndTranslate();
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            _isClosing = true;
            StopSpinnerAnimation();
            _copyTimer?.Stop();
            _copyTimer = null;
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
            _tts?.Dispose();
            _tts = null;
        }

        private void QuickTranslateWindow_Unloaded(object sender, RoutedEventArgs e)
        {
            _isClosing = true;
            StopSpinnerAnimation();
            _copyTimer?.Stop();
            _copyTimer = null;
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
            _tts?.Dispose();
            _tts = null;
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try
                {
                    DragMove();
                }
                catch { }
            }
        }

        private void ApplySmartPositioning()
        {
            try
            {
                var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(_cursorPt.X, _cursorPt.Y));
                var dpi = VisualTreeHelper.GetDpi(this);
                double dpiX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
                double dpiY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

                double cursorDipX = _cursorPt.X / dpiX;
                double cursorDipY = _cursorPt.Y / dpiY;

                double workLeft = screen.WorkingArea.Left / dpiX;
                double workTop = screen.WorkingArea.Top / dpiY;
                double workRight = screen.WorkingArea.Right / dpiX;
                double workBottom = screen.WorkingArea.Bottom / dpiY;

                UpdateLayout();
                double winWidth = ActualWidth > 0 ? ActualWidth : 390;
                double winHeight = ActualHeight > 0 ? ActualHeight : 185;

                const double offsetFromCursor = 14;

                // Smart Vertical Placement: decide Below vs Above based on available screen space
                double spaceBelow = workBottom - (cursorDipY + offsetFromCursor);
                double spaceAbove = (cursorDipY - offsetFromCursor) - workTop;
                double targetY;

                if (spaceBelow >= winHeight + 8)
                {
                    targetY = cursorDipY + offsetFromCursor;
                }
                else if (spaceAbove >= winHeight + 8)
                {
                    targetY = cursorDipY - offsetFromCursor - winHeight;
                }
                else
                {
                    targetY = spaceBelow >= spaceAbove
                        ? Math.Max(workTop + 8, workBottom - winHeight - 8)
                        : workTop + 8;
                }

                // Smart Horizontal Placement: center/offset near cursor and clamp Left/Right
                double targetX = cursorDipX - 50;
                if (targetX + winWidth > workRight - 8)
                {
                    targetX = workRight - winWidth - 8;
                }
                if (targetX < workLeft + 8)
                {
                    targetX = workLeft + 8;
                }

                Left = targetX;
                Top = targetY;
            }
            catch (Exception ex)
            {
                App.LogError($"Positioning error: {ex.Message}");
            }
        }

        private void PlayEntranceAnimation()
        {
            Opacity = 0.0;
            var fadeAnim = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            BeginAnimation(OpacityProperty, fadeAnim);
        }

        private void StartSpinnerAnimation()
        {
            var rotateAnim = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            SpinnerRotate.BeginAnimation(RotateTransform.AngleProperty, rotateAnim);
        }

        private void StopSpinnerAnimation()
        {
            SpinnerRotate.BeginAnimation(RotateTransform.AngleProperty, null);
        }

        private void InitializeLanguagesAndTranslate()
        {
            _isInitializing = true;

            if (string.IsNullOrWhiteSpace(_originalText))
            {
                _isManualInputMode = true;
                _sourceLang = App.Settings.CurrentSettings.SourceLanguage;
                _targetLang = App.Settings.CurrentSettings.TargetLanguage;

                SelectComboItem(SourceLangCombo, _sourceLang, "English");
                SelectComboItem(TargetLangCombo, _targetLang, "Русский");
                _isInitializing = false;

                DirectionStatusText.Text = "Ручной ввод (нажмите Enter для перевода)";
                ToggleOriginalButton.Visibility = Visibility.Collapsed;
                OriginalBorder.Visibility = Visibility.Collapsed;
                TranslationTextBox.Text = string.Empty;
                UpdatePlaceholderVisibility();
                TranslationTextBox.Focus();
                return;
            }

            _isManualInputMode = false;

            // Smart auto-detection with a lightweight, dependency-free detector.
            // Reliable results use the detected language; ambiguous short strings
            // keep the previous controlled Russian/English fallback.
            var detection = LanguageDetector.Analyze(_originalText);
            if (detection.IsReliable && LanguageDetector.IsSupportedCode(detection.Code))
            {
                _sourceLang = LanguageDetector.GetDisplayName(detection.Code);
                _targetLang = detection.Code.Equals("ru", StringComparison.OrdinalIgnoreCase)
                    ? "English"
                    : "Русский";
            }
            else if (HasCyrillic(_originalText))
            {
                _sourceLang = "Русский";
                _targetLang = "English";
            }
            else
            {
                _sourceLang = "English";
                _targetLang = "Русский";
            }

            SelectComboItem(SourceLangCombo, _sourceLang, "English");
            SelectComboItem(TargetLangCombo, _targetLang, "Русский");
            _isInitializing = false;

            UpdateDirectionStatus();

            OriginalTextBlock.Text = _originalText;
            ToggleOriginalButton.Visibility = Visibility.Visible;

            PerformTranslation(_originalText);
        }

        private void SelectComboItem(WpfComboBox combo, string? name, string fallback)
        {
            if (string.IsNullOrWhiteSpace(name))
                name = fallback;

            string clean = CleanLangName(name);

            foreach (var item in combo.Items)
            {
                if (item is string s && (s.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                                         CleanLangName(s).Equals(clean, StringComparison.OrdinalIgnoreCase)))
                {
                    combo.SelectedItem = item;
                    return;
                }
            }

            foreach (var item in combo.Items)
            {
                if (item is string s && CleanLangName(s).Equals(CleanLangName(fallback), StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = item;
                    return;
                }
            }

            if (combo.Items.Count > 0)
                combo.SelectedIndex = 0;
        }

        private static bool HasCyrillic(string text)
        {
            foreach (char c in text)
            {
                if ((c >= 0x0400 && c <= 0x04FF) || (c >= 0x0500 && c <= 0x052F))
                    return true;
            }
            return false;
        }

        private void UpdateDirectionStatus()
        {
            string src = CleanLangName(_sourceLang);
            string tgt = CleanLangName(_targetLang);
            DirectionStatusText.Text = $"Авто: {src} → {tgt}";
        }

        private static string CleanLangName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Авто";
            int idx = name.IndexOf(" (");
            if (idx > 0) return name.Substring(0, idx).Trim();
            idx = name.IndexOf(" [");
            if (idx > 0) return name.Substring(0, idx).Trim();
            return name.Trim();
        }

        private void UpdatePlaceholderVisibility()
        {
            if (LoadingPanel.Visibility == Visibility.Visible)
            {
                PlaceholderText.Visibility = Visibility.Collapsed;
                return;
            }

            PlaceholderText.Visibility = string.IsNullOrEmpty(TranslationTextBox.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void Language_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;

            _sourceLang = SourceLangCombo.SelectedItem as string ?? "English";
            _targetLang = TargetLangCombo.SelectedItem as string ?? "Русский";
            UpdateDirectionStatus();

            string textToTranslate = !string.IsNullOrWhiteSpace(_originalText)
                ? _originalText
                : TranslationTextBox.Text;

            if (!string.IsNullOrWhiteSpace(textToTranslate))
            {
                PerformTranslation(textToTranslate);
            }
        }

        private async void PerformTranslation(string textToTranslate)
        {
            if (string.IsNullOrWhiteSpace(textToTranslate))
            {
                TranslationTextBox.Text = string.Empty;
                OfflineBadge.Visibility = Visibility.Collapsed;
                UpdatePlaceholderVisibility();
                return;
            }

            _cts?.Cancel();
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;

            LoadingPanel.Visibility = Visibility.Visible;
            PlaceholderText.Visibility = Visibility.Collapsed;
            TranslationTextBox.Visibility = Visibility.Collapsed;
            StartSpinnerAnimation();

            try
            {
                string api = App.Settings.CurrentSettings.TranslationApi;
                var result = await Task.Run(async () =>
                {
                    return await App.Translator.TranslateDetailedAsync(textToTranslate, _sourceLang, _targetLang, api, token);
                }, token);

                if (!token.IsCancellationRequested)
                {
                    TranslationTextBox.Visibility = Visibility.Visible;
                    TranslationTextBox.Text = result.Text;

                    if (result.IsOfflineFallback || api.Equals("offline", StringComparison.OrdinalIgnoreCase))
                    {
                        OfflineBadge.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        OfflineBadge.Visibility = Visibility.Collapsed;
                    }

                    TranslationTextBox.Focus();
                    TranslationTextBox.CaretIndex = TranslationTextBox.Text.Length;

                    ApplySmartPositioning();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                TranslationTextBox.Visibility = Visibility.Visible;
                App.LogError($"Quick translate error: {ex.Message}");
            }
            finally
            {
                StopSpinnerAnimation();
                LoadingPanel.Visibility = Visibility.Collapsed;
                TranslationTextBox.Visibility = Visibility.Visible;
                UpdatePlaceholderVisibility();
            }
        }

        private void ToggleOriginal_Click(object sender, RoutedEventArgs e)
        {
            if (OriginalBorder.Visibility == Visibility.Visible)
            {
                OriginalBorder.Visibility = Visibility.Collapsed;
                OriginalChevron.Kind = AppIconKind.ChevronDown;
            }
            else
            {
                OriginalBorder.Visibility = Visibility.Visible;
                OriginalChevron.Kind = AppIconKind.ChevronUp;
            }
            ApplySmartPositioning();
        }

        private void SwapLanguages_Click(object sender, RoutedEventArgs e)
        {
            _swapRotation += 180;
            var anim = new DoubleAnimation
            {
                To = _swapRotation,
                Duration = TimeSpan.FromSeconds(0.22),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            var transform = new RotateTransform();
            SwapButton.RenderTransform = transform;
            SwapButton.RenderTransformOrigin = new WpfPoint(0.5, 0.5);
            transform.BeginAnimation(RotateTransform.AngleProperty, anim);

            _isInitializing = true;
            int srcIdx = SourceLangCombo.SelectedIndex;
            int tgtIdx = TargetLangCombo.SelectedIndex;
            SourceLangCombo.SelectedIndex = tgtIdx;
            TargetLangCombo.SelectedIndex = srcIdx;

            _sourceLang = SourceLangCombo.SelectedItem as string ?? "English";
            _targetLang = TargetLangCombo.SelectedItem as string ?? "Русский";
            _isInitializing = false;

            UpdateDirectionStatus();

            string textToTranslate = !string.IsNullOrWhiteSpace(_originalText)
                ? _originalText
                : TranslationTextBox.Text;

            if (!string.IsNullOrWhiteSpace(textToTranslate))
            {
                PerformTranslation(textToTranslate);
            }
        }

        private void Pin_Click(object sender, RoutedEventArgs e)
        {
            _isPinned = !_isPinned;

            if (_isPinned)
            {
                PinIcon.Kind = AppIconKind.Pin;
                PinIcon.Foreground = (WpfBrush)FindResource("AccentBrush");
                PinButton.ToolTip = "Открепить окно (сейчас закреплено)";
            }
            else
            {
                PinIcon.Kind = AppIconKind.PinOutline;
                PinIcon.Foreground = (WpfBrush)FindResource("TextSecondary");
                PinButton.ToolTip = "Закрепить окно (не закрывать при клике вне окна)";
            }
        }

        private void Copy_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(TranslationTextBox.Text)) return;

            try
            {
                WpfClipboard.SetText(TranslationTextBox.Text);

                CopyIcon.Kind = AppIconKind.Check;
                CopyIcon.Foreground = EmeraldBrush;
                CopyButtonText.Text = "Скопировано";
                CopyButtonText.Foreground = EmeraldBrush;

                _copyTimer?.Stop();
                _copyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1300) };
                _copyTimer.Tick += (s, ev) =>
                {
                    _copyTimer?.Stop();
                    _copyTimer = null;
                    CopyIcon.Kind = AppIconKind.ContentCopy;
                    CopyIcon.Foreground = (WpfBrush)FindResource("TextSecondary");
                    CopyButtonText.Text = "Копировать";
                    CopyButtonText.Foreground = (WpfBrush)FindResource("TextPrimary");
                };
                _copyTimer.Start();
            }
            catch { }
        }

        private async void Replace_Click(object sender, RoutedEventArgs e)
        {
            string replacement = TranslationTextBox.Text;
            if (string.IsNullOrWhiteSpace(replacement) || _targetHwnd == IntPtr.Zero)
            {
                Copy_Click(sender, e);
                return;
            }

            CloseWindow();
            await SelectionHelper.ReplaceSelectionAsync(_targetHwnd, replacement);
        }

        private void Speak_Click(object sender, RoutedEventArgs e)
        {
            string text = TranslationTextBox.Text;
            if (string.IsNullOrWhiteSpace(text)) return;

            _tts ??= new TextToSpeechService();
            _tts.ToggleSpeak(text, _targetLang, "quick");
        }

        private void Clear_Click(object sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
            _originalText = string.Empty;
            _isManualInputMode = true;
            TranslationTextBox.Text = string.Empty;
            OriginalBorder.Visibility = Visibility.Collapsed;
            ToggleOriginalButton.Visibility = Visibility.Collapsed;
            OfflineBadge.Visibility = Visibility.Collapsed;
            DirectionStatusText.Text = "Ручной ввод (нажмите Enter для перевода)";
            UpdatePlaceholderVisibility();
            TranslationTextBox.Focus();
        }

        private void OpenInLingo_Click(object sender, RoutedEventArgs e)
        {
            string orig = _originalText;
            string trans = TranslationTextBox.Text;
            CloseWindow();

            if (WpfApplication.Current.MainWindow is MainWindow mainWin)
            {
                mainWin.ShowAndActivate();
                if (!string.IsNullOrWhiteSpace(orig))
                {
                    mainWin.InputTextBox.Text = orig;
                    mainWin.OutputTextBox.Text = trans;
                }
                else if (!string.IsNullOrWhiteSpace(trans))
                {
                    mainWin.InputTextBox.Text = trans;
                }
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            CloseWindow();
        }

        private void Window_Deactivated(object? sender, EventArgs e)
        {
            if (!_isPinned && !_isClosing)
            {
                // Do not close if a language ComboBox dropdown is open
                if (SourceLangCombo.IsDropDownOpen || TargetLangCombo.IsDropDownOpen)
                    return;

                // Grace period so OS focus transitions during Alt+Q release don't prematurely close the popup
                if ((DateTime.UtcNow - _shownTime).TotalMilliseconds < 500)
                    return;

                CloseWindow();
            }
        }

        private void Window_PreviewKeyDown(object sender, WpfKeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                CloseWindow();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0 && (Keyboard.Modifiers & ModifierKeys.Control) == 0)
            {
                if (_isManualInputMode && !string.IsNullOrWhiteSpace(TranslationTextBox.Text))
                {
                    // Translate what user typed manually
                    _originalText = TranslationTextBox.Text.Trim();
                    _isManualInputMode = false;

                    if (HasCyrillic(_originalText) && CleanLangName(_sourceLang) == CleanLangName(_targetLang))
                    {
                        _targetLang = "English";
                        SelectComboItem(TargetLangCombo, _targetLang, "English");
                    }

                    OriginalTextBlock.Text = _originalText;
                    ToggleOriginalButton.Visibility = Visibility.Visible;
                    UpdateDirectionStatus();
                    PerformTranslation(_originalText);
                    e.Handled = true;
                }
                else
                {
                    Replace_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                }
            }
        }

        private void TranslationTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdatePlaceholderVisibility();
        }

        private void CloseWindow()
        {
            if (_isClosing) return;
            _isClosing = true;

            try
            {
                StopSpinnerAnimation();
                _copyTimer?.Stop();
                _copyTimer = null;
                _tts?.Stop();
                Close();
            }
            catch { }
        }
    }
}
