using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace ESP32_Wrangler
{
    public partial class MainWindow : Window
    {
        #region Drag and Drop Font Detection & Auto-Analysis

        public enum DroppedFontType
        {
            Unknown,
            Vlw,
            AdafruitGfx,
            LvglBin,
            LvglC
        }

        private static DroppedFontType DetectDroppedFontType(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return DroppedFontType.Unknown;

            string ext = Path.GetExtension(filePath).ToLowerInvariant();

            if (ext == ".vlw")
            {
                try
                {
                    var fi = new FileInfo(filePath);
                    if (fi.Length >= 24)
                        return DroppedFontType.Vlw;
                }
                catch { }
                return DroppedFontType.Unknown;
            }

            if (ext == ".bin")
            {
                try
                {
                    using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    if (fs.Length >= 48)
                    {
                        byte[] header = new byte[8];
                        int read = fs.Read(header, 0, 8);
                        if (read == 8)
                        {
                            string tag = Encoding.ASCII.GetString(header, 4, 4);
                            if (tag == "head")
                                return DroppedFontType.LvglBin;
                        }
                    }
                }
                catch { }
                return DroppedFontType.Unknown;
            }

            if (ext == ".h" || ext == ".c")
            {
                try
                {
                    string headSnippet;
                    string tailSnippet = "";

                    using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        // 1. Read first 64KB (head)
                        using (var reader = new StreamReader(fs, Encoding.UTF8, true, 1024, leaveOpen: true))
                        {
                            char[] buffer = new char[65536];
                            int charsRead = reader.ReadBlock(buffer, 0, buffer.Length);
                            headSnippet = new string(buffer, 0, charsRead);
                        }

                        // 2. If file is larger than 64KB, also read the last 32KB (tail where lv_font_t lives)
                        if (fs.Length > 65536)
                        {
                            long tailOffset = Math.Max(0, fs.Length - 32768);
                            fs.Seek(tailOffset, SeekOrigin.Begin);
                            using (var reader = new StreamReader(fs, Encoding.UTF8, true, 1024))
                            {
                                tailSnippet = reader.ReadToEnd();
                            }
                        }
                    }

                    string combined = headSnippet + "\n" + tailSnippet;

                    // 1. Check Adafruit GFX signatures
                    if (Regex.IsMatch(combined, @"\b(GFXglyph|GFXfont)\b"))
                    {
                        return DroppedFontType.AdafruitGfx;
                    }

                    // 2. Check LVGL C font signatures (matches top or bottom structs)
                    if (Regex.IsMatch(combined, @"\b(lv_font_t|lv_font_fmt_txt_dsc_t|LV_FONT_DECLARE|glyph_bitmap|glyph_dsc)\b"))
                    {
                        return DroppedFontType.LvglC;
                    }

                    // 3. Check VLW header signatures (e.g. ESP32 Wrangler export comment, glyph_count variable, or Version 11 header byte sequence)
                    if (Regex.IsMatch(combined, @"\b(VLW Font|_glyph_count)\b", RegexOptions.IgnoreCase) ||
                        Regex.IsMatch(headSnippet, @"0x00,\s*0x00,\s*0x00,\s*0x0B", RegexOptions.IgnoreCase))
                    {
                        return DroppedFontType.Vlw;
                    }
                }
                catch { }
            }

            return DroppedFontType.Unknown;
        }

        private static bool HasCandidateFontExtension(string filePath)
        {
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            return ext == ".vlw" || ext == ".bin" || ext == ".h" || ext == ".c";
        }

        private void FontTab_DragEnter(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Any(HasCandidateFontExtension))
                {
                    e.Effects = DragDropEffects.Copy;
                    if (BrdFontToolsDropTarget != null)
                    {
                        BrdFontToolsDropTarget.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x00, 0xE5, 0xFF));
                    }
                    e.Handled = true;
                    return;
                }
            }
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }

        private void FontTab_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Any(HasCandidateFontExtension))
                {
                    e.Effects = DragDropEffects.Copy;
                    e.Handled = true;
                    return;
                }
            }
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }

        private void FontTab_DragLeave(object sender, DragEventArgs e)
        {
            if (BrdFontToolsDropTarget != null)
            {
                BrdFontToolsDropTarget.BorderBrush = System.Windows.Media.Brushes.Transparent;
            }
        }

        private async void FontTab_Drop(object sender, DragEventArgs e)
        {
            if (BrdFontToolsDropTarget != null)
            {
                BrdFontToolsDropTarget.BorderBrush = System.Windows.Media.Brushes.Transparent;
            }

            if (!e.Data.GetDataPresent(DataFormats.FileDrop))
                return;

            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length == 0)
                return;

            string? candidate = files.FirstOrDefault(HasCandidateFontExtension);
            if (string.IsNullOrEmpty(candidate))
            {
                string firstFile = Path.GetFileName(files[0]);
                ModernMessageBox.Show(this,
                    $"The file '{firstFile}' does not have a supported font extension (.vlw, .bin, .h, .c).",
                    "Unsupported File",
                    ModernMessageBox.IconType.Error);
                return;
            }

            if (!File.Exists(candidate))
            {
                ModernMessageBox.Show(this,
                    $"Could not access the dropped file:\n{candidate}\n\nIf dragging from an archive (e.g. .zip), please extract it first.",
                    "File Access Error",
                    ModernMessageBox.IconType.Error);
                return;
            }

            var detectedType = DetectDroppedFontType(candidate);

            if (detectedType == DroppedFontType.Unknown)
            {
                string ext = Path.GetExtension(candidate).ToLowerInvariant();
                string filename = Path.GetFileName(candidate);

                if (ext == ".bin")
                {
                    ModernMessageBox.Show(this,
                        $"The file '{filename}' does not contain a valid LVGL binary font header.",
                        "Invalid LVGL Font",
                        ModernMessageBox.IconType.Error);
                }
                else if (ext == ".h" || ext == ".c")
                {
                    ModernMessageBox.Show(this,
                        $"The file '{filename}' does not contain a recognized Adafruit GFX, LVGL, or VLW font definition.",
                        "Not a Supported Font File",
                        ModernMessageBox.IconType.Error);
                }
                else
                {
                    ModernMessageBox.Show(this,
                        $"The file '{filename}' is not a supported font file.",
                        "Invalid Font File",
                        ModernMessageBox.IconType.Error);
                }
                return;
            }

            await LoadDroppedFontFileAsync(candidate, detectedType);
        }

        private async Task LoadDroppedFontFileAsync(string filePath, DroppedFontType detectedType)
        {
            try
            {
                // 1. Ensure the Font Tools tab is active
                if (tabFontTools != null && !tabFontTools.IsSelected)
                {
                    tabFontTools.IsSelected = true;
                }

                // 2. Select the Analyze Font sub-tab (Tab 0)
                if (TabControlFontTools != null && TabControlFontTools.SelectedIndex != 0)
                {
                    TabControlFontTools.SelectedIndex = 0;
                }

                // 3. Select the appropriate format radio button with ClearAnalyzePreview suppressed
                _suppressClearAnalyzePreview = true;
                try
                {
                    switch (detectedType)
                    {
                        case DroppedFontType.Vlw:
                            if (RbFormatVlw != null && RbFormatVlw.IsChecked != true)
                                RbFormatVlw.IsChecked = true;
                            _options.FontOutputFormat = "Vlw";
                            _options.VlwFontPath = filePath;
                            break;

                        case DroppedFontType.AdafruitGfx:
                            if (RbFormatAdafruit != null && RbFormatAdafruit.IsChecked != true)
                                RbFormatAdafruit.IsChecked = true;
                            _options.FontOutputFormat = "AdafruitGfx";
                            _options.AdafruitFontPath = filePath;
                            break;

                        case DroppedFontType.LvglBin:
                        case DroppedFontType.LvglC:
                            if (RbFormatLvgl != null && RbFormatLvgl.IsChecked != true)
                                RbFormatLvgl.IsChecked = true;
                            _options.FontOutputFormat = "Lvgl";
                            _options.LvglFontPath = filePath;
                            break;
                    }
                    _options.Save();
                }
                finally
                {
                    _suppressClearAnalyzePreview = false;
                }

                // 4. Update session font path and text box
                _sessionVlwFontPath = filePath;
                if (TxtSelectedVlwFont != null)
                {
                    TxtSelectedVlwFont.Text = Path.GetFileName(filePath);
                    TxtSelectedVlwFont.ToolTip = filePath;
                }

                // 5. Trigger the appropriate analyzer
                switch (detectedType)
                {
                    case DroppedFontType.Vlw:
                        await AnalyzeVlwFontAsync(filePath);
                        break;

                    case DroppedFontType.AdafruitGfx:
                        await AnalyzeAdafruitFontAsync(filePath);
                        break;

                    case DroppedFontType.LvglBin:
                    case DroppedFontType.LvglC:
                        await AnalyzeLvglFontAsync(filePath);
                        break;
                }
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this,
                    $"Error analyzing dropped font:\n{ex.Message}",
                    "Analysis Error",
                    ModernMessageBox.IconType.Error);
            }
        }

        #endregion
    }
}

