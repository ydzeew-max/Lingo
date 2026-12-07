using System;
using System.Drawing;
using System.Windows;
using System.Windows.Forms;
using WpfApplication = System.Windows.Application;
using WpfPoint = System.Windows.Point;

namespace Lingo
{
    public partial class TrayMenuWindow : Window
    {
        private readonly Action _onOpen;
        private readonly Action _onSettings;
        private readonly Action _onExit;
        private readonly Action? _onQuickTranslate;
        private readonly Action? _onSnip;
        private bool _isClosing = false;

        public TrayMenuWindow(Action onOpen, Action onSettings, Action onExit, Action? onQuickTranslate = null, Action? onSnip = null)
        {
            InitializeComponent();
            _onOpen = onOpen;
            _onSettings = onSettings;
            _onExit = onExit;
            _onQuickTranslate = onQuickTranslate;
            _onSnip = onSnip;
        }

        public void ShowAtCursor(System.Drawing.Point cursor)
        {
            var helper = new System.Windows.Interop.WindowInteropHelper(this);
            helper.EnsureHandle();

            var screen = Screen.FromPoint(cursor);
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
            double dpiX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double dpiY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

            Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            double menuWidth = DesiredSize.Width > 0 ? DesiredSize.Width : 180;
            double menuHeight = DesiredSize.Height > 0 ? DesiredSize.Height : 175;

            double curXDip = cursor.X / dpiX;
            double curYDip = cursor.Y / dpiY;

            double workLeft = screen.WorkingArea.Left / dpiX;
            double workTop = screen.WorkingArea.Top / dpiY;
            double workRight = screen.WorkingArea.Right / dpiX;
            double workBottom = screen.WorkingArea.Bottom / dpiY;

            double targetLeft = curXDip - (menuWidth / 2);
            double targetTop = curYDip - menuHeight - 4;

            // Clamp horizontal position within working area
            if (targetLeft + menuWidth > workRight - 4)
                targetLeft = workRight - menuWidth - 4;
            if (targetLeft < workLeft + 4)
                targetLeft = workLeft + 4;

            // If taskbar is at top or menu goes above screen, place below cursor
            if (targetTop < workTop + 4)
                targetTop = curYDip + 4;

            // Ensure menu never overlaps bottom taskbar
            if (targetTop + menuHeight > workBottom - 4)
                targetTop = workBottom - menuHeight - 4;

            Left = targetLeft;
            Top = targetTop;

            Show();
            Activate();
            Focus();
        }

        private void Window_Deactivated(object? sender, EventArgs e)
        {
            CloseMenu();
        }

        private void Open_Click(object sender, RoutedEventArgs e)
        {
            CloseMenu();
            _onOpen.Invoke();
        }

        private void Snip_Click(object sender, RoutedEventArgs e)
        {
            CloseMenu();
            _onSnip?.Invoke();
        }

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            CloseMenu();
            _onSettings.Invoke();
        }

        private void Exit_Click(object sender, RoutedEventArgs e)
        {
            CloseMenu();
            _onExit.Invoke();
        }

        private void CloseMenu()
        {
            if (_isClosing) return;
            _isClosing = true;
            try
            {
                Close();
            }
            catch { }
        }
    }
}
