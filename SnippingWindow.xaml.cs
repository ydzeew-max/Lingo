using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WpfPoint = System.Windows.Point;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfMouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;

namespace Lingo
{
    public partial class SnippingWindow : Window
    {
        private WpfPoint _startPoint;
        private bool _isDragging;
        private Bitmap? _fullScreenCapture;
        public Bitmap? CapturedBitmap { get; private set; }

        public SnippingWindow()
        {
            InitializeComponent();

            Left = SystemParameters.VirtualScreenLeft;
            Top = SystemParameters.VirtualScreenTop;
            Width = SystemParameters.VirtualScreenWidth;
            Height = SystemParameters.VirtualScreenHeight;

            // Capture crystal-clear 1:1 original desktop pixels BEFORE showing overlay
            CaptureDesktop();
        }

        private void CaptureDesktop()
        {
            try
            {
                int physLeft = System.Windows.Forms.SystemInformation.VirtualScreen.Left;
                int physTop = System.Windows.Forms.SystemInformation.VirtualScreen.Top;
                int physWidth = System.Windows.Forms.SystemInformation.VirtualScreen.Width;
                int physHeight = System.Windows.Forms.SystemInformation.VirtualScreen.Height;

                if (physWidth > 0 && physHeight > 0)
                {
                    _fullScreenCapture = new Bitmap(physWidth, physHeight, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    using var g = Graphics.FromImage(_fullScreenCapture);
                    g.CopyFromScreen(physLeft, physTop, 0, 0, new System.Drawing.Size(physWidth, physHeight), CopyPixelOperation.SourceCopy);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Capture desktop error: {ex.Message}");
            }
        }

        private void CancelSnip()
        {
            if (_isDragging)
            {
                _isDragging = false;
                ReleaseMouseCapture();
                SelectionBorder.Visibility = Visibility.Collapsed;
            }
            CapturedBitmap?.Dispose();
            CapturedBitmap = null;
            DialogResult = false;
            Close();
        }

        private void Window_PreviewKeyDown(object sender, WpfKeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                CancelSnip();
                e.Handled = true;
            }
        }

        private void Window_PreviewMouseDown(object sender, WpfMouseButtonEventArgs e)
        {
            if (e.RightButton == MouseButtonState.Pressed)
            {
                CancelSnip();
                e.Handled = true;
            }
        }

        private void Window_KeyDown(object sender, WpfKeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                CancelSnip();
                e.Handled = true;
            }
        }

        private void Window_MouseDown(object sender, WpfMouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                _startPoint = e.GetPosition(SelectionCanvas);
                _isDragging = true;

                Canvas.SetLeft(SelectionBorder, _startPoint.X);
                Canvas.SetTop(SelectionBorder, _startPoint.Y);
                SelectionBorder.Width = 0;
                SelectionBorder.Height = 0;
                SelectionBorder.Visibility = Visibility.Visible;
                CaptureMouse();
            }
        }

        private void Window_MouseMove(object sender, WpfMouseEventArgs e)
        {
            if (_isDragging)
            {
                var currentPoint = e.GetPosition(SelectionCanvas);

                double x = Math.Min(_startPoint.X, currentPoint.X);
                double y = Math.Min(_startPoint.Y, currentPoint.Y);
                double w = Math.Abs(currentPoint.X - _startPoint.X);
                double h = Math.Abs(currentPoint.Y - _startPoint.Y);

                Canvas.SetLeft(SelectionBorder, x);
                Canvas.SetTop(SelectionBorder, y);
                SelectionBorder.Width = w;
                SelectionBorder.Height = h;
            }
        }

        private void Window_MouseUp(object sender, WpfMouseButtonEventArgs e)
        {
            if (_isDragging)
            {
                _isDragging = false;
                ReleaseMouseCapture();

                var currentPoint = e.GetPosition(SelectionCanvas);

                if (_fullScreenCapture != null)
                {
                    try
                    {
                        double minX = Math.Min(_startPoint.X, currentPoint.X);
                        double minY = Math.Min(_startPoint.Y, currentPoint.Y);
                        double maxX = Math.Max(_startPoint.X, currentPoint.X);
                        double maxY = Math.Max(_startPoint.Y, currentPoint.Y);

                        double scaleX = (double)_fullScreenCapture.Width / Math.Max(1, ActualWidth);
                        double scaleY = (double)_fullScreenCapture.Height / Math.Max(1, ActualHeight);

                        int cropX = (int)Math.Round(minX * scaleX);
                        int cropY = (int)Math.Round(minY * scaleY);
                        int cropW = (int)Math.Round((maxX - minX) * scaleX);
                        int cropH = (int)Math.Round((maxY - minY) * scaleY);

                        cropX = Math.Clamp(cropX, 0, _fullScreenCapture.Width);
                        cropY = Math.Clamp(cropY, 0, _fullScreenCapture.Height);
                        cropW = Math.Clamp(cropW, 0, _fullScreenCapture.Width - cropX);
                        cropH = Math.Clamp(cropH, 0, _fullScreenCapture.Height - cropY);

                        if (cropW > 6 && cropH > 6)
                        {
                            CapturedBitmap = _fullScreenCapture.Clone(new Rectangle(cropX, cropY, cropW, cropH), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            DialogResult = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Crop error: {ex.Message}");
                    }
                }

                _fullScreenCapture?.Dispose();
                _fullScreenCapture = null;
                Close();
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            _fullScreenCapture?.Dispose();
            _fullScreenCapture = null;
            if (DialogResult != true)
            {
                CapturedBitmap?.Dispose();
                CapturedBitmap = null;
            }
        }
    }
}
