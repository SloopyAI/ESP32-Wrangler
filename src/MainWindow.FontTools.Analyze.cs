using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace ESP32_Wrangler
{
    public partial class MainWindow : Window
    {
        private string? _sessionVlwFontPath;
        private bool _suppressClearAnalyzePreview;

        public static readonly int[] FontAwesomeLvglCodes = new int[]
        {
            0xF001, 0xF008, 0xF00B, 0xF00C, 0xF00D, 0xF011, 0xF013, 0xF015, 0xF019, 0xF01C,
            0xF021, 0xF026, 0xF027, 0xF028, 0xF03E, 0xF043, 0xF048, 0xF04B, 0xF04C, 0xF04D,
            0xF051, 0xF052, 0xF053, 0xF054, 0xF067, 0xF068, 0xF06E, 0xF070, 0xF071, 0xF074,
            0xF077, 0xF078, 0xF079, 0xF07B, 0xF093, 0xF095, 0xF0C4, 0xF0C5, 0xF0C7, 0xF0C9,
            0xF0E0, 0xF0E7, 0xF0EA, 0xF0F3, 0xF11C, 0xF124, 0xF15B, 0xF1EB, 0xF240, 0xF241,
            0xF242, 0xF243, 0xF244, 0xF287, 0xF293, 0xF304, 0xF2ED, 0xF55A, 0xF7C2, 0xF8A2
        };

        public static string? GetFontAwesomeAssetPath()
        {
            string localPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "FontAwesome", "FontAwesome5-Solid+Brands+Regular.ttf");
            if (File.Exists(localPath)) return localPath;

            string devPath = Path.GetFullPath(Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "..", "..", "..", "Assets", "FontAwesome", "FontAwesome5-Solid+Brands+Regular.ttf"));
            if (File.Exists(devPath)) return devPath;

            return null;
        }

        private void FontFormat_Checked(object sender, RoutedEventArgs e)
        {
            bool isAdafruit = RbFormatAdafruit?.IsChecked == true;
            bool isLvgl = RbFormatLvgl?.IsChecked == true;

            if (_options != null && !_isInitializingTtfControls)
            {
                _options.FontOutputFormat = isLvgl ? "Lvgl" : (isAdafruit ? "AdafruitGfx" : "Vlw");
                _options.Save();
            }

            if (TxtFontToolsTitle != null)
            {
                TxtFontToolsTitle.Text = isLvgl ? "LVGL Font Tools" : (isAdafruit ? "Adafruit GFX Font Tools" : "VLW Font Tools");
            }

            if (BtnSelectVlwFont != null)
            {
                BtnSelectVlwFont.Content = isLvgl ? "Select LVGL Font" : (isAdafruit ? "Select Adafruit .h File" : "Select VLW Font File");
            }
            if (PnlAdafruitOptions != null)
            {
                PnlAdafruitOptions.Visibility = isAdafruit ? Visibility.Visible : Visibility.Collapsed;
            }
            if (PnlVlwCreateOptions != null)
            {
                PnlVlwCreateOptions.Visibility = (!isAdafruit && !isLvgl) ? Visibility.Visible : Visibility.Collapsed;
            }
            if (PnlLvglCreateOptions != null)
            {
                PnlLvglCreateOptions.Visibility = isLvgl ? Visibility.Visible : Visibility.Collapsed;
            }
            if (PnlLvglBpp != null)
            {
                PnlLvglBpp.Visibility = isLvgl ? Visibility.Visible : Visibility.Collapsed;
            }
            if (PnlAdafruitZoom != null)
            {
                PnlAdafruitZoom.Visibility = (isAdafruit || isLvgl) ? Visibility.Visible : Visibility.Collapsed;
            }
            if (PnlVlwTestOpt1 != null)
            {
                PnlVlwTestOpt1.Visibility = (!isAdafruit && !isLvgl) ? Visibility.Visible : Visibility.Collapsed;
            }
            if (PnlLvglTestOpt1 != null)
            {
                PnlLvglTestOpt1.Visibility = isLvgl ? Visibility.Visible : Visibility.Collapsed;
            }

            if (!_suppressClearAnalyzePreview)
            {
                ClearAnalyzePreview();
            }

            if (_isTtfControlsInitialized)
            {
                UpdateRangeVisibilityForFormat(isAdafruit);
                UpdateTargetFolderLabels();
            }

            // Do not auto-load saved font on startup/format change so the intro screen shows by default
        }

        private void ClearAnalyzePreview()
        {
            _vlwLoadId++;
            _sessionVlwFontPath = null;
            _vlwGlyphs = new();
            if (ItemsVlwShowcase != null) ItemsVlwShowcase.ItemsSource = null;
            if (LstVlwRanges != null) LstVlwRanges.ItemsSource = null;
            if (TxtVlwDetailedTable != null) TxtVlwDetailedTable.Text = "";
            if (TxtSelectedVlwFont != null)
            {
                TxtSelectedVlwFont.Text = "";
                TxtSelectedVlwFont.ToolTip = null;
            }
            if (PnlAdafruitZoom != null) PnlAdafruitZoom.Visibility = Visibility.Collapsed;
            if (PnlFontExamples != null) PnlFontExamples.Visibility = Visibility.Visible;
            if (VlwAnalysisPanel != null) VlwAnalysisPanel.Visibility = Visibility.Collapsed;
            if (PnlVlwActionBar != null) PnlVlwActionBar.Visibility = Visibility.Collapsed;
        }

        private void TxtSelectedVlwFont_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Delete || e.Key == Key.Back)
            {
                ClearAnalyzePreview();
                e.Handled = true;
            }
        }

        private void UpdateRangeVisibilityForFormat(bool isAdafruit)
        {
            Visibility v = isAdafruit ? Visibility.Collapsed : Visibility.Visible;

            if (ChkRangeNumerics != null) ChkRangeNumerics.Visibility = v;
            if (ChkRangeCurrency != null) ChkRangeCurrency.Visibility = v;
            if (ChkRangeMath != null) ChkRangeMath.Visibility = v;
            if (ChkRangeFrench != null) ChkRangeFrench.Visibility = v;
            if (ChkRangeGerman != null) ChkRangeGerman.Visibility = v;
            if (ChkRangeGreek != null) ChkRangeGreek.Visibility = v;
            if (ChkRangeBoxDrawing != null) ChkRangeBoxDrawing.Visibility = v;
            if (ChkRangeFontAwesome != null) ChkRangeFontAwesome.Visibility = v;
            if (PnlCustomChars != null) PnlCustomChars.Visibility = v;
        }

        private void CmbAdafruitZoom_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_options != null && CmbAdafruitZoom != null && !_isInitializingTtfControls)
            {
                _options.AdafruitZoomScale = CmbAdafruitZoom.SelectedIndex switch
                {
                    0 => 1,
                    2 => 3,
                    _ => 2
                };
                _options.Save();

                if (CmbCreateTabZoom != null && CmbCreateTabZoom.SelectedIndex != CmbAdafruitZoom.SelectedIndex)
                {
                    CmbCreateTabZoom.SelectedIndex = CmbAdafruitZoom.SelectedIndex;
                }
            }

            UpdateTtfShowcaseZoom();

            if (RbFormatAdafruit?.IsChecked == true && !string.IsNullOrEmpty(_sessionVlwFontPath) && File.Exists(_sessionVlwFontPath) && _sessionVlwFontPath.EndsWith(".h", StringComparison.OrdinalIgnoreCase))
            {
                _ = AnalyzeAdafruitFontAsync(_sessionVlwFontPath);
            }
            else if (RbFormatLvgl?.IsChecked == true && !string.IsNullOrEmpty(_sessionVlwFontPath) && File.Exists(_sessionVlwFontPath))
            {
                _ = AnalyzeLvglFontAsync(_sessionVlwFontPath);
            }
        }

        private void CmbCreateTabZoom_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (CmbAdafruitZoom != null && CmbCreateTabZoom != null && CmbAdafruitZoom.SelectedIndex != CmbCreateTabZoom.SelectedIndex)
            {
                CmbAdafruitZoom.SelectedIndex = CmbCreateTabZoom.SelectedIndex;
            }

            UpdateTtfShowcaseZoom();
        }

        private void UpdateTtfShowcaseZoom()
        {
            if (TxtTtfShowcase != null)
            {
                int zoomIdx = CmbCreateTabZoom?.SelectedIndex ?? CmbAdafruitZoom?.SelectedIndex ?? 1;
                double scale = zoomIdx switch
                {
                    0 => 1.0,
                    2 => 3.0,
                    _ => 2.0
                };
                TxtTtfShowcase.LayoutTransform = new System.Windows.Media.ScaleTransform(scale, scale);
            }
        }

        private void BtnSelectVlwFont_Click(object sender, RoutedEventArgs e)
        {
            bool isAdafruit = RbFormatAdafruit?.IsChecked == true;
            bool isLvgl = RbFormatLvgl?.IsChecked == true;

            var openFileDialog = new OpenFileDialog
            {
                Filter = "All Supported Fonts (*.vlw;*.bin;*.c;*.h)|*.vlw;*.bin;*.c;*.h|LVGL Fonts (*.bin;*.c;*.h)|*.bin;*.c;*.h|VLW Font Files (*.vlw)|*.vlw|Adafruit GFX Headers (*.h)|*.h|All files (*.*)|*.*",
                Title = isLvgl
                    ? "Select an LVGL Font File (.bin, .c, or .h)"
                    : (isAdafruit ? "Select an Adafruit GFX Header File (.h)" : "Select a VLW Font File (.vlw)")
            };

            // Use the last saved font directory matching the active mode
            string? activeFontPath = isLvgl
                ? _options.LvglFontPath
                : (isAdafruit ? _options.AdafruitFontPath : _options.VlwFontPath);

            string? savedFolder = !string.IsNullOrEmpty(activeFontPath) ? Path.GetDirectoryName(activeFontPath) : null;
            if (!string.IsNullOrEmpty(savedFolder) && Directory.Exists(savedFolder))
            {
                openFileDialog.InitialDirectory = savedFolder;
            }
            else if (!string.IsNullOrEmpty(_builderProjectPath) && Directory.Exists(_builderProjectPath))
            {
                openFileDialog.InitialDirectory = _builderProjectPath;
            }
            else
            {
                openFileDialog.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            }

            if (openFileDialog.ShowDialog(this) == true)
            {
                string selectedFile = openFileDialog.FileName;
                bool isHeaderFile = selectedFile.EndsWith(".h", StringComparison.OrdinalIgnoreCase);
                bool isVlwFile = selectedFile.EndsWith(".vlw", StringComparison.OrdinalIgnoreCase);
                bool isBinFile = selectedFile.EndsWith(".bin", StringComparison.OrdinalIgnoreCase);
                bool isCFile = selectedFile.EndsWith(".c", StringComparison.OrdinalIgnoreCase);

                // Auto-switch mode based on detected file type or extension
                var detected = DetectDroppedFontType(selectedFile);
                if (detected == DroppedFontType.Vlw || isVlwFile)
                {
                    if (RbFormatVlw != null && RbFormatVlw.IsChecked != true)
                    {
                        RbFormatVlw.IsChecked = true;
                    }
                    isLvgl = false;
                    isAdafruit = false;
                }
                else if (detected == DroppedFontType.AdafruitGfx)
                {
                    if (RbFormatAdafruit != null && RbFormatAdafruit.IsChecked != true)
                    {
                        RbFormatAdafruit.IsChecked = true;
                    }
                    isAdafruit = true;
                    isLvgl = false;
                }
                else if (detected == DroppedFontType.LvglBin || detected == DroppedFontType.LvglC || isBinFile || isCFile)
                {
                    if (RbFormatLvgl != null && RbFormatLvgl.IsChecked != true)
                    {
                        RbFormatLvgl.IsChecked = true;
                    }
                    isLvgl = true;
                    isAdafruit = false;
                }
                else if (isHeaderFile)
                {
                    // Fallback for unclassified .h files: if already on LVGL, stay on LVGL; otherwise switch to Adafruit GFX
                    if (!isLvgl)
                    {
                        if (RbFormatAdafruit != null && RbFormatAdafruit.IsChecked != true)
                        {
                            RbFormatAdafruit.IsChecked = true;
                        }
                        isAdafruit = true;
                    }
                }

                _sessionVlwFontPath = selectedFile;
                if (isLvgl)
                {
                    _options.LvglFontPath = selectedFile;
                }
                else if (isAdafruit)
                {
                    _options.AdafruitFontPath = selectedFile;
                }
                else
                {
                    _options.VlwFontPath = selectedFile;
                }
                _options.Save();

                TxtSelectedVlwFont.Text = Path.GetFileName(selectedFile);
                TxtSelectedVlwFont.ToolTip = selectedFile;
                
                if (isLvgl)
                {
                    _ = AnalyzeLvglFontAsync(selectedFile);
                }
                else if (isAdafruit)
                {
                    _ = AnalyzeAdafruitFontAsync(selectedFile);
                }
                else
                {
                    _ = AnalyzeVlwFontAsync(selectedFile);
                }
            }
        }

        private async Task AnalyzeLvglFontAsync(string filePath)
        {
            int loadId = ++_vlwLoadId;
            try
            {
                double dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
                int zoomScale = CmbAdafruitZoom?.SelectedIndex switch
                {
                    0 => 1,
                    2 => 3,
                    _ => 2
                };
                var result = await Services.LvglFontAnalyzerService.AnalyzeAsync(filePath, dpi, zoomScale);
                if (loadId != _vlwLoadId) return;

                if (result.Glyphs.Count == 0 && result.DetailedAnalysisText.StartsWith("ERROR:"))
                {
                    _vlwGlyphs = new();
                    ItemsVlwShowcase.ItemsSource = null;
                    ModernMessageBox.Show(this, result.DetailedAnalysisText, "Font Format Error", ModernMessageBox.IconType.Error);
                    PnlFontExamples.Visibility = Visibility.Visible;
                    VlwAnalysisPanel.Visibility = Visibility.Collapsed;
                    PnlVlwActionBar.Visibility = Visibility.Collapsed;
                    return;
                }

                TxtVlwFileName.Text = $"Filename: {result.FileName}";
                TxtVlwFileSize.Text = $"Size on Disk: {result.FileSizeBytes / 1024.0:F1} KB ({result.GlyphCount} chars, {result.Bpp} bpp)";
                TxtVlwHeight.Text = $"Total Height: {result.TotalHeight} px";
                string widthSuffix = result.IsMonospace ? " (Fixed Width Font)" : "";
                TxtVlwMaxWidth.Text = $"Max Char Width: {result.MaxWidth} px{widthSuffix}";

                _vlwGlyphs = result.Glyphs;
                ItemsVlwShowcase.ItemsSource = _vlwGlyphs;

                LstVlwRanges.ItemsSource = result.Ranges;
                LstVlwRanges.SelectedIndex = -1;

                TxtVlwDetailedTable.Text = result.DetailedAnalysisText;
                PnlDetailedAnalysis.Visibility = (ChkDetailedAnalysis.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed;

                if (PnlAdafruitZoom != null) PnlAdafruitZoom.Visibility = Visibility.Visible;

                PnlFontExamples.Visibility = Visibility.Collapsed;
                VlwAnalysisPanel.Visibility = Visibility.Visible;
                PnlVlwActionBar.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                if (loadId == _vlwLoadId)
                {
                    _vlwGlyphs = new();
                    ItemsVlwShowcase.ItemsSource = null;
                }
                ModernMessageBox.Show(this, "Failed to analyze LVGL font:\n" + ex.Message, "Analysis Error", ModernMessageBox.IconType.Error);
                PnlFontExamples.Visibility = Visibility.Visible;
                VlwAnalysisPanel.Visibility = Visibility.Collapsed;
                PnlVlwActionBar.Visibility = Visibility.Collapsed;
            }
        }

        private async Task AnalyzeAdafruitFontAsync(string filePath)
        {
            int loadId = ++_vlwLoadId;
            try
            {
                double dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
                int zoomScale = CmbAdafruitZoom?.SelectedIndex switch
                {
                    0 => 1,
                    2 => 3,
                    _ => 2
                };
                var result = await Services.AdafruitGfxAnalyzerService.AnalyzeAsync(filePath, dpi, zoomScale);
                if (loadId != _vlwLoadId) return;

                if (result.Glyphs.Count == 0 && result.DetailedAnalysisText.StartsWith("ERROR:"))
                {
                    _vlwGlyphs = new();
                    ItemsVlwShowcase.ItemsSource = null;
                    if (PnlAdafruitZoom != null) PnlAdafruitZoom.Visibility = Visibility.Collapsed;
                    ModernMessageBox.Show(this, result.DetailedAnalysisText, "Font Format Error", ModernMessageBox.IconType.Error);
                    PnlFontExamples.Visibility = Visibility.Visible;
                    VlwAnalysisPanel.Visibility = Visibility.Collapsed;
                    PnlVlwActionBar.Visibility = Visibility.Collapsed;
                    return;
                }

                TxtVlwFileName.Text = $"Filename: {result.FileName}";
                TxtVlwFileSize.Text = $"Size on Disk: {result.FileSizeBytes / 1024.0:F1} KB ({result.GlyphCount} chars)";
                TxtVlwHeight.Text = $"Total Height: {result.TotalHeight} px";
                string widthSuffix = result.IsMonospace ? " (Fixed Width Font)" : "";
                TxtVlwMaxWidth.Text = $"Max Char Width: {result.MaxWidth} px{widthSuffix}";

                _vlwGlyphs = result.Glyphs;
                ItemsVlwShowcase.ItemsSource = _vlwGlyphs;

                LstVlwRanges.ItemsSource = result.Ranges;
                LstVlwRanges.SelectedIndex = -1;

                TxtVlwDetailedTable.Text = result.DetailedAnalysisText;
                PnlDetailedAnalysis.Visibility = (ChkDetailedAnalysis.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed;

                if (PnlAdafruitZoom != null) PnlAdafruitZoom.Visibility = Visibility.Visible;

                PnlFontExamples.Visibility = Visibility.Collapsed;
                VlwAnalysisPanel.Visibility = Visibility.Visible;
                PnlVlwActionBar.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                if (loadId == _vlwLoadId)
                {
                    _vlwGlyphs = new();
                    ItemsVlwShowcase.ItemsSource = null;
                    if (PnlAdafruitZoom != null) PnlAdafruitZoom.Visibility = Visibility.Collapsed;
                }
                ModernMessageBox.Show(this, "Failed to analyze Adafruit GFX header:\n" + ex.Message, "Analysis Error", ModernMessageBox.IconType.Error);
                PnlFontExamples.Visibility = Visibility.Visible;
                VlwAnalysisPanel.Visibility = Visibility.Collapsed;
                PnlVlwActionBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void BtnSaveVlwAsCppHeader_Click(object sender, RoutedEventArgs e)
        {
            string? sourceVlwPath = !string.IsNullOrEmpty(_sessionVlwFontPath) && File.Exists(_sessionVlwFontPath)
                ? _sessionVlwFontPath
                : (!string.IsNullOrEmpty(_options.VlwFontPath) && File.Exists(_options.VlwFontPath) ? _options.VlwFontPath : null);

            string suggestedFileName = "";
            if (!string.IsNullOrEmpty(sourceVlwPath))
            {
                suggestedFileName = Path.ChangeExtension(Path.GetFileName(sourceVlwPath), ".h");
            }

            string fontDirectory = !string.IsNullOrEmpty(sourceVlwPath)
                ? (Path.GetDirectoryName(sourceVlwPath) ?? "")
                : "";

            var saveFileDialog = new SaveFileDialog
            {
                Filter = "C/C++ Header Files (*.h;*.hpp)|*.h;*.hpp|C Header Files (*.h)|*.h|C++ Header Files (*.hpp)|*.hpp|All Files (*.*)|*.*",
                Title = "Save VLW as C++ Header File",
                FileName = suggestedFileName,
                DefaultExt = ".h"
            };

            if (!string.IsNullOrEmpty(_options.vlwHeaderSaveSelect) && Directory.Exists(_options.vlwHeaderSaveSelect))
            {
                saveFileDialog.InitialDirectory = _options.vlwHeaderSaveSelect;
            }
            else if (!string.IsNullOrEmpty(fontDirectory) && Directory.Exists(fontDirectory))
            {
                saveFileDialog.InitialDirectory = fontDirectory;
            }
            else if (!string.IsNullOrEmpty(_builderProjectPath) && Directory.Exists(_builderProjectPath))
            {
                saveFileDialog.InitialDirectory = _builderProjectPath;
            }

            if (saveFileDialog.ShowDialog() == true)
            {
                string targetHeaderPath = saveFileDialog.FileName;
                
                // Save and persist the chosen save folder for future sessions
                string? selectedFolder = Path.GetDirectoryName(targetHeaderPath);
                if (!string.IsNullOrEmpty(selectedFolder))
                {
                    _options.vlwHeaderSaveSelect = selectedFolder;
                    _options.Save();
                    UpdateTargetFolderLabels();
                }

                if (string.IsNullOrEmpty(sourceVlwPath) || !File.Exists(sourceVlwPath))
                {
                    ModernMessageBox.Show(this, "Please select a valid VLW font file first.", "No Font Loaded", ModernMessageBox.IconType.Error);
                    return;
                }

                try
                {
                    var analysis = await Services.VlwAnalyzerService.AnalyzeAsync(sourceVlwPath);
                    await Services.VlwHeaderExporter.GenerateAndSaveHeaderAsync(sourceVlwPath, targetHeaderPath, analysis);

                    ModernMessageBox.Show(this, $"C++ Header saved successfully:\n{Path.GetFileName(targetHeaderPath)}", "Export Successful", ModernMessageBox.IconType.Success);
                }
                catch (Exception ex)
                {
                    ModernMessageBox.Show(this, "Failed to export C++ header:\n" + ex.Message, "Export Error", ModernMessageBox.IconType.Error);
                }
            }
        }

        private List<Services.FontGlyphInfo> _vlwGlyphs = new();
        private int _vlwLoadId;

        private async Task AnalyzeVlwFontAsync(string filePath)
        {
            int loadId = ++_vlwLoadId;
            try
            {
                // Read DPI on the UI thread so bitmaps are built 1 image pixel = 1 device pixel
                double dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
                var result = await Services.VlwAnalyzerService.AnalyzeAsync(filePath, buildBitmaps: true, dpiScale: dpi);
                if (loadId != _vlwLoadId) return; // a newer load has started, discard this stale result
                
                // Populate UI
                TxtVlwFileName.Text = $"Filename: {result.FileName}";
                TxtVlwFileSize.Text = $"Size on Disk: {result.FileSizeBytes / 1024.0:F1} KB ({result.GlyphCount} chars)";
                TxtVlwHeight.Text = $"Total Height: {result.TotalHeight} px";
                string widthSuffix = result.IsMonospace ? " (Fixed Width Font)" : "";
                TxtVlwMaxWidth.Text = $"Max Char Width: {result.MaxWidth} px{widthSuffix}";
                
                // Pixel-accurate showcase: bind the glyph list (assigned BEFORE the range list is reset,
                // because resetting the selection fires LstVlwRanges_SelectionChanged)
                _vlwGlyphs = result.Glyphs.Select(g => new Services.FontGlyphInfo
                {
                    Unicode = g.Unicode,
                    Width = g.Width,
                    Height = g.Height,
                    DX = g.DX,
                    DY = g.DY,
                    XAdv = g.XAdv,
                    Offset = g.Offset,
                    IsPrintable = g.IsPrintable,
                    TileMargin = g.TileMargin,
                    PixelBitmap = g.PixelBitmap,
                    CellWidthDip = g.CellWidthDip,
                    CellHeightDip = g.CellHeightDip,
                    HighlightBg = g.HighlightBg
                }).ToList();
                ItemsVlwShowcase.ItemsSource = _vlwGlyphs;

                LstVlwRanges.ItemsSource = result.Ranges;
                LstVlwRanges.SelectedIndex = -1; // Reset selection on new file load
                
                TxtVlwDetailedTable.Text = result.DetailedAnalysisText;
                PnlDetailedAnalysis.Visibility = (ChkDetailedAnalysis.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed;

                if (PnlAdafruitZoom != null) PnlAdafruitZoom.Visibility = Visibility.Collapsed;

                PnlFontExamples.Visibility = Visibility.Collapsed;
                VlwAnalysisPanel.Visibility = Visibility.Visible;

                // Only show "Save as C header" action bar for binary .vlw files; hide if already a .h or .c header
                string ext = Path.GetExtension(filePath).ToLowerInvariant();
                PnlVlwActionBar.Visibility = (ext == ".vlw") ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                if (loadId == _vlwLoadId)
                {
                    // Release the old glyphs/bitmaps of the failed load
                    _vlwGlyphs = new();
                    ItemsVlwShowcase.ItemsSource = null;
                }
                ModernMessageBox.Show(this, "Failed to analyze VLW font:\n" + ex.Message, "Analysis Error", ModernMessageBox.IconType.Error);
                PnlFontExamples.Visibility = Visibility.Visible;
                VlwAnalysisPanel.Visibility = Visibility.Collapsed;
                PnlVlwActionBar.Visibility = Visibility.Collapsed;
            }
        }

        private void ChkDetailedAnalysis_Click(object sender, RoutedEventArgs e)
        {
            PnlDetailedAnalysis.Visibility = (ChkDetailedAnalysis.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void LstVlwRanges_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            var selectedRange = LstVlwRanges.SelectedItem as Services.VlwUnicodeRange;
            
            // Highlight tiles in the selected range. Works on data (not containers) so tiles that are
            // scrolled off-screen are still highlighted correctly.
            foreach (var g in _vlwGlyphs)
            {
                g.HighlightBg = (selectedRange != null && g.Unicode >= selectedRange.StartCode && g.Unicode <= selectedRange.EndCode)
                    ? Services.FontGlyphInfo.SelectedBg
                    : Services.FontGlyphInfo.DefaultBg;
            }
        }

        private void VlwPanel_PreviewMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (LstVlwRanges.SelectedIndex != -1 && e.OriginalSource is DependencyObject src)
            {
                // Do not deselect when dragging or clicking scrollbars (track, thumb, repeat buttons)
                if (ESP32_Wrangler.UI.VisualTreeExtensions.FindParent<System.Windows.Controls.Primitives.ScrollBar>(src) != null)
                    return;

                if (LstVlwRanges.ContainerFromElement(src) == null)
                {
                    LstVlwRanges.SelectedIndex = -1;
                }
            }
        }

        private void MainVlwScrollViewer_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            if (sender is System.Windows.Controls.ScrollViewer scroller)
            {
                scroller.ScrollToVerticalOffset(scroller.VerticalOffset - e.Delta);
                e.Handled = true;
            }
        }

        private void MainTtfScrollViewer_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            if (sender is System.Windows.Controls.ScrollViewer scroller)
            {
                scroller.ScrollToVerticalOffset(scroller.VerticalOffset - e.Delta);
                e.Handled = true;
            }
        }

        private void ShowcaseScroller_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            if (sender is System.Windows.Controls.ScrollViewer scroller)
            {
                bool isAtTop = e.Delta > 0 && scroller.VerticalOffset == 0;
                bool isAtBottom = e.Delta < 0 && scroller.VerticalOffset >= scroller.ScrollableHeight;

                if (isAtTop || isAtBottom || scroller.ScrollableHeight == 0)
                {
                    MainTtfScrollViewer.ScrollToVerticalOffset(MainTtfScrollViewer.VerticalOffset - e.Delta);
                    e.Handled = true;
                }
            }
        }
    }
}

