using System;
using System.Windows;
using System.Windows.Media.Imaging;

namespace ESP32_Wrangler
{
    /// <summary>
    /// Minimalist Internal Image Viewer for ESP32 Assets
    /// </summary>
    public partial class BoardAssetViewer : Window
    {
        private double _zoom = 1.0;
        private double _winZoom = 1.0;
        private double _innerZoom = 1.0;
        private double _baseWidth;
        private double _baseHeight;
        private string _baseTitle = "";

        public BoardAssetViewer(BitmapImage image, string title)
        {
            InitializeComponent();
            
            TargetImage.Source = image;
            _baseTitle = "Image Preview: " + title;
            this.Title = _baseTitle;
            
            // Log dimensions to the new status bar
            ImageStatsLabel.Text = $"Dimensions: {image.PixelWidth} × {image.PixelHeight} pixels";

            // Smart Auto-Size: Center the viewer on the image dimensions
            if (image.PixelWidth > 0 && image.PixelHeight > 0)
            {
                // Constrain initial size slightly
                double initialW = Math.Min(Math.Max(image.PixelWidth, 200), 1200);
                double initialH = Math.Min(Math.Max(image.PixelHeight, 200), 800);
                
                this.Width = initialW + 16;   // Account for standard window chrome
                this.Height = initialH + 65;  // Added extra room for the new bottom status bar
            }

            _baseWidth = this.Width;
            _baseHeight = this.Height;
        }

        private void Window_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            double oldZoom = _zoom;

            // Zoom by 0.125x steps for smoother jumps
            if (e.Delta > 0) _zoom += 0.125;
            else if (_zoom > 0.25) _zoom -= 0.125;

            if (Math.Abs(_zoom - oldZoom) < 0.001) return;

            var workArea = SystemParameters.WorkArea;
            double maxWinZoom = Math.Max(1.0, Math.Min(workArea.Width / _baseWidth, workArea.Height / _baseHeight));
            double newWinZoom = Math.Min(_zoom, maxWinZoom);
            double newInnerZoom = (_zoom > maxWinZoom) ? (_zoom / maxWinZoom) : 1.0;

            // Stage 1: Resize the window symmetrically while it still fits inside the monitor WorkArea
            if (Math.Abs(newWinZoom - _winZoom) >= 0.001)
            {
                double oldW = this.Width;
                double oldH = this.Height;
                double newW = _baseWidth * newWinZoom;
                double newH = _baseHeight * newWinZoom;

                this.Width = newW;
                this.Height = newH;

                double newLeft = this.Left - (newW - oldW) / 2.0;
                double newTop = this.Top - (newH - oldH) / 2.0;
                this.Left = Math.Clamp(newLeft, workArea.Left, Math.Max(workArea.Left, workArea.Right - newW));
                this.Top = Math.Clamp(newTop, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - newH));
                _winZoom = newWinZoom;
            }

            // Stage 2: Once at monitor size, zoom the image internally anchored to the mouse cursor
            if (Math.Abs(newInnerZoom - 1.0) < 0.001)
            {
                _innerZoom = 1.0;
                ImgScale.ScaleX = 1.0;
                ImgScale.ScaleY = 1.0;
                ImgTranslate.X = 0;
                ImgTranslate.Y = 0;
            }
            else if (Math.Abs(newInnerZoom - _innerZoom) >= 0.001)
            {
                Point cursor = e.GetPosition(ImageStage);
                double ratio = newInnerZoom / _innerZoom;

                ImgTranslate.X = cursor.X - (cursor.X - ImgTranslate.X) * ratio;
                ImgTranslate.Y = cursor.Y - (cursor.Y - ImgTranslate.Y) * ratio;
                ImgScale.ScaleX = newInnerZoom;
                ImgScale.ScaleY = newInnerZoom;
                _innerZoom = newInnerZoom;
            }

            this.Title = $"{_baseTitle} (zoom = {_zoom:F2})";
            e.Handled = true;
        }

        private void Window_MouseRightButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            this.Close();
        }
    }
}
