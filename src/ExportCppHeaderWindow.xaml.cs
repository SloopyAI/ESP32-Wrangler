using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using ESP32_Wrangler.Services;
using Microsoft.Win32;

namespace ESP32_Wrangler
{
    public partial class ExportCppHeaderWindow : Window
    {
        private static string? _lastCppHeaderExportDir;
        private readonly string _sourceImagePath;
        private string _selectedFolder;
        private bool _isInitializing = true;

        public ExportCppHeaderWindow(string sourceImagePath, string currentDefaultFolder)
        {
            InitializeComponent();
            _sourceImagePath = (!Path.IsPathRooted(sourceImagePath) && !string.IsNullOrEmpty(currentDefaultFolder))
                ? Path.Combine(currentDefaultFolder, sourceImagePath)
                : sourceImagePath;

            // Session persistence for output folder
            if (!string.IsNullOrEmpty(_lastCppHeaderExportDir) && Directory.Exists(_lastCppHeaderExportDir))
            {
                _selectedFolder = _lastCppHeaderExportDir;
            }
            else if (!string.IsNullOrEmpty(currentDefaultFolder) && Directory.Exists(currentDefaultFolder))
            {
                _selectedFolder = currentDefaultFolder;
            }
            else
            {
                _selectedFolder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            }

            string rootName = Path.GetFileNameWithoutExtension(_sourceImagePath);
            VariableNameBox.Text = CppHeaderExporter.SanitizeIdentifier(rootName);

            _isInitializing = false;
            UpdateDestinationPathDisplay();
            GeneratePreview();
        }

        private CppExportVariant SelectedVariant
        {
            get
            {
                if (RadioRgb565.IsChecked == true) return CppExportVariant.Rgb565;
                if (RadioRgb565Swap.IsChecked == true) return CppExportVariant.Rgb565ByteSwapped;
                if (RadioPaletted.IsChecked == true) return CppExportVariant.Paletted8Bit;
                if (RadioMonochrome.IsChecked == true) return CppExportVariant.MonochromeOled;
                return CppExportVariant.RawBytes;
            }
        }

        private string HeaderFileName => Path.GetFileNameWithoutExtension(_sourceImagePath) + ".h";
        private string FullDestinationPath => Path.Combine(_selectedFolder, HeaderFileName);

        private void UpdateDestinationPathDisplay()
        {
            ActiveDestFileText.Text = $"Destination File: {FullDestinationPath}";
        }

        private void UpdateControlStates()
        {
            if (ThresholdSlider == null || EnableDitherBox == null || InvertBitsBox == null) return;

            var variant = SelectedVariant;

            bool isMono     = (variant == CppExportVariant.MonochromeOled);
            bool isPaletted = (variant == CppExportVariant.Paletted8Bit);
            bool isAnyExtra = isMono || isPaletted;

            // Use IsHitTestVisible to block interaction WITHOUT triggering WPF's built-in
            // disabled visual state (which applies its own opacity and conflicts with ours).
            SetControlEnabled(ThresholdSlider, isMono);
            SetControlEnabled(ThresholdLabel, isMono);
            SetControlEnabled(ThresholdValText, isMono);
            SetControlEnabled(EnableDitherBox, isAnyExtra);
            SetControlEnabled(InvertBitsBox, isMono);
        }

        private static void SetControlEnabled(UIElement element, bool enabled)
        {
            if (element == null) return;
            element.IsHitTestVisible = enabled;
            element.Opacity = enabled ? 1.0 : 0.3;
        }

        private void GeneratePreview()
        {
            if (_isInitializing) return;
            try
            {
                UpdateControlStates();

                int threshold    = (int)(ThresholdSlider?.Value ?? 128);
                bool enableDither = EnableDitherBox?.IsChecked == true;
                bool invertBits   = InvertBitsBox?.IsChecked == true;

                if (ThresholdValText != null)
                {
                    int pct = (int)Math.Round((threshold / 255.0) * 100.0);
                    ThresholdValText.Text = $"{pct}% ({threshold})";
                }

                StorageRequiredText.Text = CppHeaderExporter.CalculateStorageBytes(_sourceImagePath, SelectedVariant);

                bool isImageTab = PreviewTabs?.SelectedIndex == 1;

                if (!isImageTab)
                {
                    // Code Preview tab active — generate text only, skip bitmap
                    string code = CppHeaderExporter.GenerateHeader(
                        _sourceImagePath, SelectedVariant, VariableNameBox.Text,
                        threshold, enableDither, invertBits, FullDestinationPath);
                    CodePreviewText.Text = code;
                }
                else
                {
                    // Image Preview tab active — generate bitmap only, skip text
                    if (PreviewImage != null)
                    {
                        var bmp = CppHeaderExporter.GeneratePreviewBitmap(
                            _sourceImagePath, SelectedVariant, threshold, enableDither, invertBits);
                        PreviewImage.Source = bmp;

                        if (PreviewPlaceholder != null)
                            PreviewPlaceholder.Visibility = bmp != null
                                ? Visibility.Collapsed : Visibility.Visible;
                    }

                    // Show byte-swap corruption warning overlay only when relevant
                    if (ByteSwapOverlay != null)
                        ByteSwapOverlay.Visibility = (SelectedVariant == CppExportVariant.Rgb565ByteSwapped)
                            ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                StorageRequiredText.Text = "Unknown";
                if (PreviewTabs?.SelectedIndex == 1)
                    { if (PreviewImage != null) PreviewImage.Source = null; }
                else
                    CodePreviewText.Text = $"// Error generating header: {ex.Message}";
            }
        }

        private void PreviewTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Refresh whichever tab was just switched to
            GeneratePreview();
        }

        private void Option_Checked(object sender, RoutedEventArgs e)
        {
            GeneratePreview();
        }

        private void Control_Changed(object sender, RoutedEventArgs e)
        {
            GeneratePreview();
        }

        private void VariableNameBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            GeneratePreview();
        }

        private void BrowseFolder_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Select Folder to Save C++ Header File",
                InitialDirectory = _selectedFolder
            };

            if (dialog.ShowDialog() == true)
            {
                _selectedFolder = dialog.FolderName;
                _lastCppHeaderExportDir = _selectedFolder;
                UpdateDestinationPathDisplay();
                GeneratePreview();
            }
        }

        private void CopyClipboard_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(CodePreviewText.Text);
                ModernMessageBox.Show(this, "C++ Header code copied to clipboard!", "Success", ModernMessageBox.IconType.Success);
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, "Clipboard error: " + ex.Message, "Error", ModernMessageBox.IconType.Error);
            }
        }

        private void SaveHeader_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!Directory.Exists(_selectedFolder))
                {
                    Directory.CreateDirectory(_selectedFolder);
                }

                if (File.Exists(FullDestinationPath))
                {
                    bool confirm = ModernMessageBox.ShowConfirm(this, $"File '{HeaderFileName}' already exists in destination folder.\n\nOverwrite existing file?", "Confirm Overwrite");
                    if (!confirm) return;
                }

                File.WriteAllText(FullDestinationPath, CodePreviewText.Text);
                _lastCppHeaderExportDir = _selectedFolder;

                ModernMessageBox.Show(this, $"Header file successfully saved to:\n{FullDestinationPath}", "Export Complete", ModernMessageBox.IconType.Success);
                DialogResult = true;
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, "Save Error: " + ex.Message, "Error", ModernMessageBox.IconType.Error);
            }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
