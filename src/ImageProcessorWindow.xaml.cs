using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Windows.Controls;
using System.Collections.Generic;
using System.Windows.Controls.Primitives;
using ESP32_Wrangler.Constants;

namespace ESP32_Wrangler
{
    public partial class ImageProcessorWindow : Window
    {
        private string _fileName;
        private string _targetDir;
        private BitmapSource _originalBitmap;
        private BitmapSource _pristineBitmap; 
        private double _originalWidth, _originalHeight;
        private double _pristineWidth, _pristineHeight;
        private bool _isUpdating = false;
        private bool _isEsp32Target = false;
        
        // --- INTERACTIVE PREVIEW (TRANSFORMS) ---
        private Point _lastMousePos;
        private bool _isDragging = false;
        private System.Windows.Threading.DispatcherTimer _debounceTimer;

        public string? ProcessedPath { get; private set; }
        public bool IsModified { get; private set; }
        private bool _isViewAutoCentered = true;
        private UserOptions _options;
        public Func<string, bool>? ConflictChecker { get; set; }

        private byte[]? _rawBytes;
        private bool _isQualitySliderTouched = false;

        // --- CROP STATE (Screen Coordinate Overlay) ---
        private bool _isDraggingCrop = false;
        private bool _isResizingCrop = false;
        private Point _cropDragStart;
        private Rect _cropRect;

        public ImageProcessorWindow(BitmapSource source, string fileName, string targetDir, bool isEsp32Target = false, UserOptions? options = null, byte[]? rawBytes = null)
        {
            InitializeComponent();
            _rawBytes = rawBytes;
            
            // Allow closing the window with the ESC key
            this.KeyDown += (s, e) => { if (e.Key == Key.Escape) Cancel_Click(null!, null!); };

            _options = options ?? new UserOptions();
            _originalBitmap = source;
            _pristineBitmap = source; // Keep a backup for total reset
            _originalWidth = source.PixelWidth;
            _originalHeight = source.PixelHeight;

            // Initialize Crop Boxes from UserOptions
            CropWBox.Text = _options.LastCropWidth.ToString();
            CropHBox.Text = _options.LastCropHeight.ToString();

            this.Loaded += (s, e) => 
            {
                ResetView_Click(null, null);
            };

            // Use SizeChanged for dynamic centering if user hasn't manually panned
            PreviewGrid.SizeChanged += (s, e) => 
            {
                if (_isViewAutoCentered)
                {
                    ResetView_Click(null, null);
                }
            };
            _pristineWidth = _originalWidth;
            _pristineHeight = _originalHeight;
            _fileName = fileName;
            _targetDir = targetDir;
            _isEsp32Target = isEsp32Target;

            string ext = Path.GetExtension(fileName).ToLower();
            string cleanBase = StripImageExtensions(fileName);
            if (ext == ".ico")
            {
                OutputNameBox.Text = cleanBase + ".png";
                FormatPng.IsChecked = true;
            }
            else if (ext == ".png")
            {
                OutputNameBox.Text = cleanBase + ".png";
                FormatPng.IsChecked = true;
            }
            else if (ext == ".bmp")
            {
                OutputNameBox.Text = cleanBase + ".bmp";
                FormatBmp.IsChecked = true;
            }
            else
            {
                OutputNameBox.Text = cleanBase + ".jpg";
                FormatJpg.IsChecked = true;
            }

            UpdateActionButtonText();
            double ratio = _originalWidth / _originalHeight;
            FileInfoText.Text = $"Source: {Path.GetExtension(fileName).ToUpper().TrimStart('.')} / {(int)_originalWidth}x{(int)_originalHeight}    ({ratio:F2})";

            _isUpdating = true;
            WidthBox.Text = ((int)_originalWidth).ToString();
            HeightBox.Text = ((int)_originalHeight).ToString();
            _isUpdating = false;

            // Auto-detect bit depth and set default
            int bpp = source.Format.BitsPerPixel;
            if (bpp == 32) Depth32.IsChecked = true;
            else if (bpp == 24 || bpp == 16) Depth24.IsChecked = true;
            else if (bpp <= 8) Depth8Pal.IsChecked = true;
            else Depth24.IsChecked = true;

            UpdatePreview();
            UpdateResultDescription();
            
            this.Loaded += (s, e) => {
                ResetView_Click(null, null);
            };

            // Setup debounced preview timer (1 second)
            _debounceTimer = new System.Windows.Threading.DispatcherTimer();
            _debounceTimer.Interval = TimeSpan.FromSeconds(1);
            _debounceTimer.Tick += (s, e) => {
                _debounceTimer.Stop();
                UpdatePreview();
            };
        }

        private void Scaling_Changed(object sender, RoutedEventArgs e)
        {
            if (PreviewImg == null) return;
            
            // Sync the Display scaling mode too for best fidelity
            if (ScalingNone?.IsChecked == true) RenderOptions.SetBitmapScalingMode(PreviewImg, BitmapScalingMode.NearestNeighbor);
            else if (ScalingBilinear?.IsChecked == true) RenderOptions.SetBitmapScalingMode(PreviewImg, BitmapScalingMode.LowQuality);
            else RenderOptions.SetBitmapScalingMode(PreviewImg, BitmapScalingMode.HighQuality);

            UpdatePreview(); 
            UpdateActionButtonText();
        }

        private BitmapSource ScaleBitmap(BitmapSource source, double targetW, double targetH)
        {
            // OOM Failsafe
            if (targetW > 8192) targetW = 8192;
            if (targetH > 8192) targetH = 8192;

            BitmapScalingMode mode = BitmapScalingMode.HighQuality;
            if (ScalingNone?.IsChecked == true) mode = BitmapScalingMode.NearestNeighbor;
            else if (ScalingBilinear?.IsChecked == true) mode = BitmapScalingMode.LowQuality;
            else if (ScalingAvg?.IsChecked == true) mode = BitmapScalingMode.Fant;

            // Use DrawingContext + RenderTargetBitmap to ensure the selected filter is honored on disk/encode
            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, mode);

            using (var dc = visual.RenderOpen())
            {
                dc.DrawImage(source, new Rect(0, 0, targetW, targetH));
            }

            var rtb = new RenderTargetBitmap((int)targetW, (int)targetH, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            
            rtb.Freeze();
            return rtb;
        }

        private void UpdatePreview()
        {
            if (_originalBitmap == null) return;

            // Get target dimensions from boxes
            if (!double.TryParse(WidthBox?.Text, out double tw) || tw <= 0) tw = _originalWidth;
            if (!double.TryParse(HeightBox?.Text, out double th) || th <= 0) th = _originalHeight;

            // ASPECT RATIO SANITY CHECK: If the ratio is crazy (> 8:1 or < 1:8), skip redraw (likely mid-typing)
            double currentRatio = tw / th;
            if (currentRatio > 8.0 || currentRatio < 0.125) return; 

            BitmapSource resized = ScaleBitmap(_originalBitmap, tw, th);
            BitmapSource previewSource = resized;

            if (Depth32.IsChecked == true)
            {
                // Preservation of Full Alpha
                previewSource = resized;
            }
            else if (Depth24.IsChecked == true)
            {
                // 24-bit is OPAQUE. Force-flatten the preview to show the loss of alpha.
                previewSource = new FormatConvertedBitmap(resized, PixelFormats.Bgr24, null, 0);
            }
            else if (Depth16.IsChecked == true)
            {
                // Simulation of 16-bit colors inside a Bgra32 container
                previewSource = ApplyRgb565Filter(resized);
            }
            else if (Depth8Pal.IsChecked == true)
            {
                // For Preview, we want to see the 8-bit 'crunched' colors 
                // BUT we MUST preserve the Alpha channel for the checkerboard.
                // Note: We use the 256 color palette but force transparency preservation.
                previewSource = new FormatConvertedBitmap(resized, PixelFormats.Indexed8, BitmapPalettes.Halftone256, 0);
                
                // If the source was transparent, Indexed8 often loses it.
                // We'll overlay the 8-bit colors back onto the original alpha context for the preview.
                previewSource = ApplyAlphaPreservationFilter(previewSource, resized);
            }
            else if (Depth8Gray.IsChecked == true)
            {
                previewSource = new FormatConvertedBitmap(resized, PixelFormats.Gray8, null, 0);
            }

            // FINAL UI MEMORY SHIELD: 
            // The visual tree holds deep dependency tracking for any UNFROZEN element attached to it.
            // By forcefully freezing the final preview image, we chop off its tracking roots,
            // dropping the memory footprint of assigning it to the screen by over 90%.
            if (previewSource.CanFreeze && !previewSource.IsFrozen)
            {
                previewSource.Freeze();
            }

            PreviewImg.Source = previewSource;
            PreviewImg.Width = tw;
            PreviewImg.Height = th;

            // Sync the backdrop container
            ImageHost.Width = tw;
            ImageHost.Height = th;

            // Dynamically adjust checkerboard density so small images don't lose the pattern
            // and large images don't look like static.
            if (this.Resources["CheckerboardBrush"] is VisualBrush brush)
            {
                // We want roughly 8-10 squares across the largest dimension.
                // Each 'tile' in the brush is 2x2 squares.
                double idealTileSize = Math.Max(tw, th) / 4.0; 
                
                // Clamping to keep it sane
                if (idealTileSize < 4) idealTileSize = 4;
                if (idealTileSize > 32) idealTileSize = 32;

                brush.Viewport = new Rect(0, 0, idealTileSize, idealTileSize);
            }

            UpdateCropFrame();
        }

        private void ScaleInput_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (_isUpdating) return;
            _isUpdating = true;

            try
            {
                if (sender == WidthBox && double.TryParse(WidthBox.Text, out double nw) && nw > 0)
                {
                    if (LockAspect.IsChecked == true)
                    {
                        double ratio = _originalHeight / _originalWidth;
                        HeightBox.Text = ((int)(nw * ratio)).ToString();
                    }
                }
                else if (sender == HeightBox && double.TryParse(HeightBox.Text, out double nh) && nh > 0)
                {
                    if (LockAspect.IsChecked == true)
                    {
                        double ratio = _originalWidth / _originalHeight;
                        WidthBox.Text = ((int)(nh * ratio)).ToString();
                    }
                }
            }
            catch { }

            _isUpdating = false;
            UpdateResultDescription();
            UpdateActionButtonText();
            
            // KICK THE TIMER: Start 1s delay for preview redraw to prevent OOM
            _debounceTimer?.Stop();
            _debounceTimer?.Start();
        }

        private static readonly string[] KnownImageExtensions = { ".jpg", ".jpeg", ".png", ".bmp", ".webp", ".gif", ".ico" };

        private static string StripImageExtensions(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            string result = name.Trim();

            // Strip any stacked or embedded image extensions (e.g., "foo.jpg.webp", "foo.jpg-1.webp" -> "foo-1")
            bool changed = true;
            while (changed)
            {
                changed = false;
                string ext = Path.GetExtension(result);
                if (!string.IsNullOrEmpty(ext) && KnownImageExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
                {
                    result = result.Substring(0, result.Length - ext.Length);
                    changed = true;
                    continue;
                }

                // Also handle cases like "uuid.jpg-1" left after stripping ".webp" from "uuid.jpg-1.webp"
                var match = System.Text.RegularExpressions.Regex.Match(
                    result,
                    @"^(.*?)(\.(?:jpg|jpeg|png|bmp|webp|gif|ico))([-_]\d+)$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (match.Success)
                {
                    result = match.Groups[1].Value + match.Groups[3].Value;
                    changed = true;
                }
            }

            return result;
        }

        private void Depth_Checked(object sender, RoutedEventArgs e)
        {
            bool isJpg = FormatJpg?.IsChecked == true;
            if (JpgQualitySlider != null) JpgQualitySlider.IsEnabled = isJpg;
            if (JpgQualityText != null) JpgQualityText.Opacity = isJpg ? 1.0 : 0.4;
            if (JpgQualityLabel != null) JpgQualityLabel.Opacity = isJpg ? 1.0 : 0.4;

            if ((sender == FormatJpg || sender == FormatPng || sender == FormatBmp) && OutputNameBox != null)
            {
                string targetExt = FormatJpg?.IsChecked == true ? ".jpg" : (FormatPng?.IsChecked == true ? ".png" : ".bmp");
                string currentText = OutputNameBox.Text.Trim();
                if (!string.IsNullOrEmpty(currentText))
                {
                    string baseName = StripImageExtensions(currentText);
                    if (string.IsNullOrEmpty(baseName)) baseName = Path.GetFileNameWithoutExtension(currentText);
                    OutputNameBox.Text = baseName + targetExt;
                }
            }

            UpdatePreview();
            UpdateResultDescription();
            UpdateActionButtonText();
        }

        private void JpgQualitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (JpgQualityText != null)
            {
                JpgQualityText.Text = $"{(int)e.NewValue}%";
            }
            if (_debounceTimer != null)
            {
                _isQualitySliderTouched = true;
                UpdateActionButtonText();
                _debounceTimer.Stop();
                _debounceTimer.Start();
            }
            if (ResultDesc != null && FormatJpg?.IsChecked == true)
            {
                UpdateResultDescription();
            }
        }

        private void UpdateResultDescription()
        {
            if (Depth24 == null || Depth32 == null || FormatJpg == null || ResultDesc == null || WidthBox == null || HeightBox == null) return;
            string format = FormatJpg.IsChecked == true ? "JPG" : (FormatPng.IsChecked == true ? "PNG" : "BMP");
            string jpgQualityStr = FormatJpg.IsChecked == true ? $" ({(JpgQualitySlider != null ? (int)JpgQualitySlider.Value : 85)}% Quality)" : "";
            string depth = Depth32.IsChecked == true ? "32" : (Depth24.IsChecked == true ? "24" : (Depth16.IsChecked == true ? "16" : "8"));
            string mode = Depth8Gray.IsChecked == true ? "grayscale " : "";
            
            ResultDesc.Text = $"Rescaling to {format}{jpgQualityStr} {mode}image {WidthBox.Text} x {HeightBox.Text} pixels, color depth {depth} bits";
        }

        private void Convert_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // 1. Prepare Scaling
                if (!double.TryParse(WidthBox.Text, out double targetWidth) || targetWidth <= 0) targetWidth = _originalWidth;
                if (!double.TryParse(HeightBox.Text, out double targetHeight) || targetHeight <= 0) targetHeight = _originalHeight;

                BitmapSource scaledBitmap = ScaleBitmap(_originalBitmap, targetWidth, targetHeight);

                string targetExt = FormatJpg.IsChecked == true ? ".jpg" : (FormatPng.IsChecked == true ? ".png" : ".bmp");
                string finalName = OutputNameBox.Text.Trim();
                
                // Determine if the image was actually modified
                bool isConverted = false;
                if (WidthBox.Text != ((int)_pristineWidth).ToString() || HeightBox.Text != ((int)_pristineHeight).ToString()) isConverted = true;
                if (Depth16?.IsChecked == true || Depth8Pal?.IsChecked == true || Depth8Gray?.IsChecked == true) isConverted = true;
                if (EnableCrop?.IsChecked == true) isConverted = true;
                if (_isQualitySliderTouched) isConverted = true;
                string srcExt = Path.GetExtension(_fileName).ToLower();
                if (srcExt == ".jpeg") srcExt = ".jpg";
                if (srcExt != targetExt) isConverted = true;
                
                IsModified = isConverted;

                // If empty, start with the original name (no extension)
                if (string.IsNullOrEmpty(finalName)) 
                {
                    finalName = StripImageExtensions(_fileName);
                }
                else
                {
                    // Strip any existing or stacked image extensions so we don't end up with "test.jpg.jpg"
                    finalName = StripImageExtensions(finalName);
                }
                
                // Add the correct target extension
                finalName += targetExt;

                if (_isEsp32Target)
                {
                    bool isLittleFs = true;
                    if (Application.Current.MainWindow is MainWindow mw)
                    {
                        isLittleFs = mw.GetEsp32RootPath() == "/lfs";
                    }
                    
                    int maxLen = isLittleFs ? EspApi.MaxLittleFSFilenameLength : EspApi.MaxSDFilenameLength;
                    string fsName = isLittleFs ? "LittleFS" : "SD Card";
                    int byteLen = System.Text.Encoding.UTF8.GetByteCount(finalName);

                    if (finalName.Length > maxLen || byteLen > maxLen)
                    {
                        ModernMessageBox.Show(this, $"FILENAME TOO LONG FOR ESP32!\n\n" +
                                        $"The ESP32 ({fsName}) has a limit of {maxLen} characters per file.\n" +
                                        $"Your current name is {Math.Max(finalName.Length, byteLen)} characters.\n\n" +
                                        $"Please shorten the filename before converting.", 
                                        $"{fsName} Limit Warning", ModernMessageBox.IconType.Error);
                        return; // Stay in the dialog so the user can fix it!
                    }
                }

                // --- CONFLICT CHECKER ---
                // If a checker is provided, see if we are allowed to proceed with this name.
                // If it returns false, it means a conflict was found and user said "No" to overwrite.
                if (ConflictChecker != null && !ConflictChecker(finalName))
                {
                    return; // Stay in the dialog so the user can change the name!
                }
                
                // 3. Smart Renaming for PC targets (Consistency check)
                string nameOnly = Path.GetFileNameWithoutExtension(finalName);
                string ext = Path.GetExtension(finalName);
                string currentName = finalName;
                string checkPath = Path.Combine(_targetDir, currentName);

                // Only auto-rename if it's a local PC target without a custom conflict checker (consistent with DownloadFile behavior)
                if (!_isEsp32Target && ConflictChecker == null)
                {
                    int count = 1;
                    while (File.Exists(checkPath) || Directory.Exists(checkPath))
                    {
                        currentName = (count == 1) ? $"{nameOnly} - Copy{ext}" : $"{nameOnly} - Copy ({count}){ext}";
                        checkPath = Path.Combine(_targetDir, currentName);
                        count++;
                    }
                }

                ProcessedPath = checkPath;

                // 2. Bit Depth / Custom Formats
                BitmapSource sourceToEncode = scaledBitmap;

                if (Depth32?.IsChecked == true)
                {
                    // Preservation of Alpha/Source pixel format
                }
                else if (Depth16?.IsChecked == true)
                {
                    // For BMP, use real hardware format (Bgr555) for disk size reduction.
                    if (FormatBmp?.IsChecked == true) 
                        sourceToEncode = new FormatConvertedBitmap(scaledBitmap, PixelFormats.Bgr555, null, 0);
                    else 
                        sourceToEncode = ApplyRgb565Filter(scaledBitmap); // Already Alpha-Preserved now
                }
                else if (Depth8Pal?.IsChecked == true)
                {
                    // Use the same Alpha-Re-weaving as the preview for the final save
                    var palScale = new FormatConvertedBitmap(scaledBitmap, PixelFormats.Indexed8, BitmapPalettes.Halftone256, 0);
                    sourceToEncode = ApplyAlphaPreservationFilter(palScale, scaledBitmap);
                }
                else if (Depth8Gray?.IsChecked == true)
                {
                    sourceToEncode = new FormatConvertedBitmap(scaledBitmap, PixelFormats.Gray8, null, 0);
                    // For grayscale, transparency is usually lost, but for preview/pro we can keep it
                    sourceToEncode = ApplyAlphaPreservationFilter(sourceToEncode, scaledBitmap);
                }
                else
                {
                    sourceToEncode = new FormatConvertedBitmap(scaledBitmap, PixelFormats.Bgr24, null, 0);
                }

                // 3. Save to Disk
                if (!isConverted && (srcExt == ".jpg" || srcExt == ".jpeg") && FormatJpg?.IsChecked == true && _rawBytes != null && _rawBytes.Length > 0)
                {
                    // Direct Pass-Through: write raw untouched bytes to preserve 100% original quality
                    File.WriteAllBytes(ProcessedPath, _rawBytes);
                }
                else
                {
                    using (var fs = new FileStream(ProcessedPath, FileMode.Create))
                    {
                        BitmapEncoder encoder;
                        if (FormatPng?.IsChecked == true) encoder = new PngBitmapEncoder();
                        else if (FormatJpg?.IsChecked == true) 
                        {
                            int quality = JpgQualitySlider != null ? (int)JpgQualitySlider.Value : 85;
                            encoder = new JpegBitmapEncoder { QualityLevel = quality };
                        }
                        else encoder = new BmpBitmapEncoder(); 

                        encoder.Frames.Add(BitmapFrame.Create(sourceToEncode));
                        encoder.Save(fs);
                    }
                }

                this.DialogResult = true;
                this.Close();
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, "Conversion Error: " + ex.Message, "Process Error", ModernMessageBox.IconType.Error);
            }
        }

        private void ResetView_Click(object? sender, RoutedEventArgs? e)
        {
            if (_originalBitmap == null || ImgScale == null || ImgPos == null) return;

            // If this was an actual button click (manual), we restore the PRISTINE image totally
            if (sender != null)
            {
                _originalBitmap = _pristineBitmap;
                _originalWidth = _pristineWidth;
                _originalHeight = _pristineHeight;

                _isUpdating = true;
                WidthBox.Text = ((int)_originalWidth).ToString();
                HeightBox.Text = ((int)_originalHeight).ToString();
                _isUpdating = false;

                double ratio = _originalWidth / _originalHeight;
                FileInfoText.Text = $"Source: {Path.GetExtension(_fileName).ToUpper().TrimStart('.')} / {(int)_originalWidth}x{(int)_originalHeight}    ({ratio:F2})";

                UpdateResultDescription();
                UpdatePreview();
            }

            // Use the Actual dimensions of the viewport
            double vw = PreviewViewport.ActualWidth;
            double vh = PreviewViewport.ActualHeight;

            // PHYSICAL PIXEL FITTING: Ignore DPI math, use raw pixels
            if (vw > 0 && vh > 0)
            {
                double iw = _originalBitmap.PixelWidth;
                double ih = _originalBitmap.PixelHeight;

                // FORCE the image control to ignore internal DPI metadata by locking it to physical pixels
                PreviewImg.Width = iw;
                PreviewImg.Height = ih;
                ImageHost.Width = iw;
                ImageHost.Height = ih;

                double fitScale = 1.0; 

                // Cinematic Fitting (using physical pixels)
                if (iw > (vw * 0.98) || ih > (vh * 0.98))
                {
                    double ratioW = (vw * 0.98) / iw;
                    double ratioH = (vh * 0.98) / ih;
                    fitScale = Math.Min(ratioW, ratioH);
                }

                // Now that the baseline is Pixel-Perfect (800 units), pure fitScale works!
                ImgScale.ScaleX = fitScale;
                ImgScale.ScaleY = fitScale;

                // Center locked to 0 since we use HorizontalAlignment="Center" in XAML
                ImgPos.X = 0;
                ImgPos.Y = 0;
                _isViewAutoCentered = true; 
            }
            if (EnableCrop != null) EnableCrop.IsChecked = false;
            UpdateResultDescription();
            UpdatePreview();
        }

        private void FitToCrop_Click(object sender, RoutedEventArgs e)
        {
            if (_originalBitmap == null || !double.TryParse(WidthBox.Text, out double cropW)) return;

            // 1. Reset Pos to Center
            ImgPos.X = 0;
            ImgPos.Y = 0;

            // 2. Calculate Scale to fit WIDTH of the crop box exactly
            // (Now that Stretch is 'None', 1.0 = Original DIP Width)
            double scale = cropW / _originalBitmap.Width;
            ImgScale.ScaleX = scale;
            ImgScale.ScaleY = scale;
            
            // 3. Center the view after fitting
            ImgPos.X = 0;
            ImgPos.Y = 0;
        }

        private void PreviewGrid_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (PreviewImg == null) return;
            if (EnableCrop?.IsChecked == true) return; // Locked during crop mode

            // 1. Zoom toward the center of the viewport (where the Crop Frame is typically)
            Point pivot = new Point(PreviewGrid.ActualWidth / 2, PreviewGrid.ActualHeight / 2);
            Point relativePivot = PreviewGrid.TranslatePoint(pivot, ImageHost);

            // 2. Multi-step Zoom
            double zoomFactor = e.Delta > 0 ? 1.05 : 0.95;
            double oldScaleX = ImgScale.ScaleX;
            double oldScaleY = ImgScale.ScaleY;
            double newScaleX = oldScaleX * zoomFactor;
            double newScaleY = oldScaleY * zoomFactor;

            // 3. STABLE PIXEL MATH for Centered element:
            // dTrans = (LocalPivot - ImageCenter) * (oldScale - newScale)
            double imageCenterX = ImageHost.ActualWidth / 2;
            double imageCenterY = ImageHost.ActualHeight / 2;

            ImgPos.X += (relativePivot.X - imageCenterX) * (oldScaleX - newScaleX);
            ImgPos.Y += (relativePivot.Y - imageCenterY) * (oldScaleY - newScaleY);

            // 4. Commit
            ImgScale.ScaleX = newScaleX;
            ImgScale.ScaleY = newScaleY;

            // FIX: Repaint the crop viewfinder box instantly after zoom 
            UpdateCropFrame();
        }

        private void PreviewGrid_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (EnableCrop?.IsChecked == true) return; // Image locked during crop mode
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                PreviewGrid.CaptureMouse();
                _lastMousePos = e.GetPosition(PreviewGrid);
                _isDragging = true;
            }
        }

        private void PreviewGrid_MouseMove(object sender, MouseEventArgs e)
        {
            if (_isDragging)
            {
                Point currentPos = e.GetPosition(PreviewGrid);
                Vector diff = currentPos - _lastMousePos;
                
                ImgPos.X += diff.X;
                ImgPos.Y += diff.Y;
                
                _isViewAutoCentered = false; // User took manual control
                _lastMousePos = currentPos;
            }
        }

        private void PreviewGrid_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_isDragging)
            {
                PreviewGrid.ReleaseMouseCapture();
                _isDragging = false;
            }
        }

        private void PreviewGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateCropFrame();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = false;
            this.Close();
        }

        private BitmapSource ApplyAlphaPreservationFilter(BitmapSource palettedSource, BitmapSource alphaContext)
        {
            int width = palettedSource.PixelWidth;
            int height = palettedSource.PixelHeight;
            int stride = width * 4;
            
            byte[] colorPixels = new byte[height * stride];
            byte[] alphaPixels = new byte[height * stride];

            // Convert paletted source to BGRA32 to get its 8-bit colors in 32rd-bit space
            var colorCvt = new FormatConvertedBitmap(palettedSource, PixelFormats.Bgra32, null, 0);
            colorCvt.CopyPixels(colorPixels, stride, 0);

            // Get original alpha context
            var alphaCvt = new FormatConvertedBitmap(alphaContext, PixelFormats.Bgra32, null, 0);
            alphaCvt.CopyPixels(alphaPixels, stride, 0);

            // Re-weave: Use colors from paletted, but ALPHAS from the original
            for (int i = 0; i < colorPixels.Length; i += 4)
            {
                colorPixels[i + 3] = alphaPixels[i + 3];
            }

            var result = BitmapSource.Create(width, height, palettedSource.DpiX, palettedSource.DpiY, PixelFormats.Bgra32, null, colorPixels, stride);
            result.Freeze();
            return result;
        }

        private BitmapSource ApplyRgb565Filter(BitmapSource source)
        {
            int width = source.PixelWidth;
            int height = source.PixelHeight;
            int stride = width * 4;
            byte[] pixels = new byte[height * stride];

            var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            converted.CopyPixels(pixels, stride, 0);

            for (int i = 0; i < pixels.Length; i += 4)
            {
                byte b = pixels[i];
                byte g = pixels[i + 1];
                byte r = pixels[i + 2];
                byte a = pixels[i + 3]; // GRAB THE ORIGINAL ALPHA

                // Crunch to RGB565 and back to see the loss
                byte r5 = (byte)(r & 0xF8);
                byte g6 = (byte)(g & 0xFC);
                byte b5 = (byte)(b & 0xF8);

                pixels[i] = b5;
                pixels[i + 1] = g6;
                pixels[i + 2] = r5;
                pixels[i + 3] = a; // PUT THE ORIGINAL ALPHA BACK
            }

            var result = BitmapSource.Create(width, height, source.DpiX, source.DpiY, PixelFormats.Bgra32, null, pixels, stride);
            result.Freeze();
            return result;
        }

        private void UpdateActionButtonText()
        {
            if (ConvertBtn == null) return;

            bool isConverted = false;

            // 1. Check Resolution
            if (WidthBox != null && HeightBox != null)
            {
                if (WidthBox.Text != ( (int)_originalWidth).ToString() || HeightBox.Text != ( (int)_originalHeight).ToString())
                    isConverted = true;
            }

            // 2. Format / Depth (If anything but standard 24/32 bit is clicked, it's a conversion)
            if (Depth16?.IsChecked == true || Depth8Pal?.IsChecked == true || Depth8Gray?.IsChecked == true)
                isConverted = true;

            // If format is BMP or something else unusual compared to source extension
            string ext = Path.GetExtension(_fileName).ToLower();
            if (ext == ".jpeg") ext = ".jpg";
            string targetExt = FormatJpg?.IsChecked == true ? ".jpg" : (FormatPng?.IsChecked == true ? ".png" : ".bmp");
            if (ext != targetExt) isConverted = true;
            if (EnableCrop?.IsChecked == true) isConverted = true;
            if (_isQualitySliderTouched) isConverted = true;

            string action = isConverted ? "CONVERT" : "COPY";
            string target = _isEsp32Target ? "TO ESP32" : "TO PC";

            ConvertBtn.Content = $"{action} {target}";
        }

        private Rect GetRenderedImageBoundsInCanvas()
        {
            if (PreviewImg == null || CropCanvas == null || _originalBitmap == null)
                return new Rect(0, 0, CropCanvas != null ? CropCanvas.ActualWidth : 0, CropCanvas != null ? CropCanvas.ActualHeight : 0);

            try
            {
                GeneralTransform transform = PreviewImg.TransformToVisual(CropCanvas);
                return transform.TransformBounds(new Rect(0, 0, PreviewImg.ActualWidth, PreviewImg.ActualHeight));
            }
            catch
            {
                return new Rect(0, 0, CropCanvas.ActualWidth, CropCanvas.ActualHeight);
            }
        }

        private void EnableCrop_Checked(object sender, RoutedEventArgs e)
        {
            if (CropCanvas == null || CropFrame == null || CropControls == null) return;
            CropCanvas.Visibility = Visibility.Visible;
            CropFrame.Visibility = Visibility.Visible;
            CropControls.Visibility = Visibility.Visible;
            ExecuteCropBtn.IsEnabled = true;

            ResetCropBoxToImage();
        }

        private void EnableCrop_Unchecked(object sender, RoutedEventArgs e)
        {
            if (CropCanvas == null || CropFrame == null || CropControls == null) return;
            CropCanvas.Visibility = Visibility.Collapsed;
            CropFrame.Visibility = Visibility.Collapsed;
            CropControls.Visibility = Visibility.Collapsed;
            ExecuteCropBtn.IsEnabled = false;
        }

        private void ResetCropBoxToImage()
        {
            if (CropCanvas == null || _originalBitmap == null || PreviewImg == null) return;

            Rect imgBounds = GetRenderedImageBoundsInCanvas();
            if (imgBounds.Width <= 0 || imgBounds.Height <= 0) return;

            double imgPixelW = PreviewImg.ActualWidth > 0 ? PreviewImg.ActualWidth : _originalWidth;
            double imgPixelH = PreviewImg.ActualHeight > 0 ? PreviewImg.ActualHeight : _originalHeight;

            if (!double.TryParse(CropWBox.Text, out double targetCropW) || targetCropW <= 0) targetCropW = 240;
            if (!double.TryParse(CropHBox.Text, out double targetCropH) || targetCropH <= 0) targetCropH = 320;

            // Convert image crop pixels (e.g. 240x320) to screen pixels relative to rendered image
            double scaleX = imgBounds.Width / imgPixelW;
            double scaleY = imgBounds.Height / imgPixelH;

            double cw = Math.Clamp(targetCropW * scaleX, 20, imgBounds.Width);
            double ch = Math.Clamp(targetCropH * scaleY, 20, imgBounds.Height);

            double left = imgBounds.Left + (imgBounds.Width - cw) / 2.0;
            double top = imgBounds.Top + (imgBounds.Height - ch) / 2.0;

            SetCropBounds(new Rect(left, top, cw, ch), updateTextBoxes: false);
        }

        private void CropCanvas_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || EnableCrop?.IsChecked != true) return;

            Point pt = e.GetPosition(CropCanvas);
            _cropDragStart = pt;

            Point gripPt = e.GetPosition(CropResizeGrip);
            if (gripPt.X >= 0 && gripPt.X <= CropResizeGrip.ActualWidth &&
                gripPt.Y >= 0 && gripPt.Y <= CropResizeGrip.ActualHeight)
            {
                _isResizingCrop = true;
                CropCanvas.CaptureMouse();
                e.Handled = true;
                return;
            }

            if (_cropRect.Contains(pt))
            {
                _isDraggingCrop = true;
                CropCanvas.CaptureMouse();
                e.Handled = true;
            }
        }

        private void CropCanvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_isDraggingCrop && !_isResizingCrop) return;

            Point cur = e.GetPosition(CropCanvas);
            double dx = cur.X - _cropDragStart.X;
            double dy = cur.Y - _cropDragStart.Y;
            _cropDragStart = cur;

            Rect imgBounds = GetRenderedImageBoundsInCanvas();

            if (_isDraggingCrop)
            {
                double minL = imgBounds.Left;
                double maxL = Math.Max(minL, imgBounds.Right - _cropRect.Width);
                double minT = imgBounds.Top;
                double maxT = Math.Max(minT, imgBounds.Bottom - _cropRect.Height);

                double newL = Math.Clamp(_cropRect.Left + dx, minL, maxL);
                double newT = Math.Clamp(_cropRect.Top + dy, minT, maxT);
                SetCropBounds(new Rect(newL, newT, _cropRect.Width, _cropRect.Height), updateTextBoxes: false);
            }
            else if (_isResizingCrop)
            {
                double maxW = Math.Max(20, imgBounds.Right - _cropRect.Left);
                double maxH = Math.Max(20, imgBounds.Bottom - _cropRect.Top);

                double newW = Math.Clamp(_cropRect.Width + dx, 20, maxW);
                double newH = Math.Clamp(_cropRect.Height + dy, 20, maxH);

                SetCropBounds(new Rect(_cropRect.Left, _cropRect.Top, newW, newH), updateTextBoxes: true);
            }
        }

        private void CropCanvas_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_isDraggingCrop || _isResizingCrop)
            {
                CropCanvas.ReleaseMouseCapture();
                _isDraggingCrop = false;
                _isResizingCrop = false;
            }
        }

        private void SetCropBounds(Rect r, bool updateTextBoxes = true)
        {
            _cropRect = r;
            if (CropFrame != null)
            {
                Canvas.SetLeft(CropFrame, r.Left);
                Canvas.SetTop(CropFrame, r.Top);
                CropFrame.Width = Math.Max(20, r.Width);
                CropFrame.Height = Math.Max(20, r.Height);
            }

            if (updateTextBoxes && CropWBox != null && CropHBox != null && PreviewImg != null)
            {
                Rect imgBounds = GetRenderedImageBoundsInCanvas();
                if (imgBounds.Width > 0 && imgBounds.Height > 0)
                {
                    double imgPixelW = PreviewImg.ActualWidth > 0 ? PreviewImg.ActualWidth : _originalWidth;
                    double imgPixelH = PreviewImg.ActualHeight > 0 ? PreviewImg.ActualHeight : _originalHeight;

                    int pixelW = (int)Math.Max(1, Math.Round(r.Width * (imgPixelW / imgBounds.Width)));
                    int pixelH = (int)Math.Max(1, Math.Round(r.Height * (imgPixelH / imgBounds.Height)));

                    _isUpdating = true;
                    CropWBox.Text = pixelW.ToString();
                    CropHBox.Text = pixelH.ToString();
                    _isUpdating = false;

                    if (_options != null)
                    {
                        _options.LastCropWidth = pixelW;
                        _options.LastCropHeight = pixelH;
                    }
                }
            }
        }

        private void CropBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (_isUpdating || _originalBitmap == null || EnableCrop?.IsChecked != true) return;
            if (_options != null)
            {
                if (sender == CropWBox && double.TryParse(CropWBox.Text, out double cw)) _options.LastCropWidth = cw;
                if (sender == CropHBox && double.TryParse(CropHBox.Text, out double ch)) _options.LastCropHeight = ch;
            }
            ResetCropBoxToImage();
        }

        private void ExecuteCropBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_originalBitmap == null || PreviewImg == null || _cropRect.Width <= 0 || _cropRect.Height <= 0) return;

            try
            {
                // 1. Get the current scaled resolution matching PreviewImg on screen
                if (!double.TryParse(WidthBox.Text, out double tw) || tw <= 0) tw = _originalWidth;
                if (!double.TryParse(HeightBox.Text, out double th) || th <= 0) th = _originalHeight;

                BitmapSource scaledSource = ScaleBitmap(_originalBitmap, tw, th);

                // 2. Map the screen crop rectangle to exact PreviewImg (scaledSource) coordinates
                GeneralTransform transform = CropCanvas.TransformToVisual(PreviewImg);
                Rect imgRect = transform.TransformBounds(_cropRect);

                int ix = (int)Math.Max(0, Math.Round(imgRect.Left));
                int iy = (int)Math.Max(0, Math.Round(imgRect.Top));
                int iw = (int)Math.Min(scaledSource.PixelWidth - ix, Math.Round(imgRect.Width));
                int ih = (int)Math.Min(scaledSource.PixelHeight - iy, Math.Round(imgRect.Height));

                if (iw <= 0 || ih <= 0) return;

                var cropArea = new Int32Rect(ix, iy, iw, ih);
                var cropped = new CroppedBitmap(scaledSource, cropArea);

                // Materialize cropped bitmap
                var writeable = new WriteableBitmap(cropped);
                writeable.Freeze();

                _originalBitmap = writeable;
                _originalWidth = writeable.PixelWidth;
                _originalHeight = writeable.PixelHeight;

                _isUpdating = true;
                WidthBox.Text = _originalWidth.ToString();
                HeightBox.Text = _originalHeight.ToString();
                _isUpdating = false;

                EnableCrop.IsChecked = false;
                UpdateResultDescription();
                UpdatePreview();

                // Center the newly cropped image at the same visual zoom scale
                ImgPos.X = 0;
                ImgPos.Y = 0;
                _isViewAutoCentered = false;
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, $"Crop failed: {ex.Message}", "Processing Error", ModernMessageBox.IconType.Error);
                Debug.WriteLine($"[CROP-ERROR] {ex.StackTrace}");
            }
        }

        private void UpdateCropFrame()
        {
            if (CropCanvas == null || EnableCrop?.IsChecked != true) return;
            ResetCropBoxToImage();
        }

        private void NumericBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (sender is TextBox tb)
            {
                tb.SelectAll();
            }
        }

        private void NumericBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is TextBox tb && !tb.IsKeyboardFocusWithin)
            {
                tb.Focus();
                e.Handled = true;
            }
        }

        private void NumericBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            e.Handled = !e.Text.All(char.IsDigit);
        }

        private void NumericBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Space)
            {
                e.Handled = true;
            }
        }

        private void NumericBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is not TextBox tb) return;

            if (!double.TryParse(tb.Text, out double val) || val < 1)
            {
                _isUpdating = true;
                if (tb == WidthBox)
                {
                    tb.Text = ((int)_originalWidth).ToString();
                }
                else if (tb == HeightBox)
                {
                    tb.Text = ((int)_originalHeight).ToString();
                }
                else if (tb == CropWBox)
                {
                    double defaultW = (_options?.LastCropWidth > 0) ? _options.LastCropWidth : 240;
                    tb.Text = ((int)defaultW).ToString();
                }
                else if (tb == CropHBox)
                {
                    double defaultH = (_options?.LastCropHeight > 0) ? _options.LastCropHeight : 320;
                    tb.Text = ((int)defaultH).ToString();
                }
                _isUpdating = false;

                if (tb == WidthBox || tb == HeightBox)
                {
                    UpdateResultDescription();
                    UpdateActionButtonText();
                    UpdatePreview();
                }
                else if (tb == CropWBox || tb == CropHBox)
                {
                    UpdateCropFrame();
                }
            }
        }
    }
}
