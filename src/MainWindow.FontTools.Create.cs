using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace ESP32_Wrangler
{
    public partial class MainWindow : Window
    {

        private string? _selectedTtfFontPath;
        private string? _lastGeneratedVlwFilename;
        private static readonly int[] DefaultFontSizes = new[] { 10, 11, 12, 14, 16, 18, 20, 22, 24, 28, 30, 32, 36, 40, 48, 72 };
        private readonly HashSet<int> _excludedUnicodes = new();
        private readonly HashSet<int> _customUnicodes = new();
        private bool _isInitializingTtfControls;
        private bool _isTtfControlsInitialized;

        private void TabControlFontTools_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (e.Source == TabControlFontTools && TabControlFontTools.SelectedItem == TabCreateFont)
            {
                if (_isTtfControlsInitialized) return;
                _isTtfControlsInitialized = true;
                Dispatcher.InvokeAsync(InitializeTtfFontControls, System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }

        public void RestoreFontFormatSelection()
        {
            _isInitializingTtfControls = true;
            try
            {
                if (_options.FontOutputFormat == "Lvgl")
                {
                    if (RbFormatLvgl != null) RbFormatLvgl.IsChecked = true;
                }
                else if (_options.FontOutputFormat == "AdafruitGfx")
                {
                    if (RbFormatAdafruit != null) RbFormatAdafruit.IsChecked = true;
                }
                else
                {
                    if (RbFormatVlw != null) RbFormatVlw.IsChecked = true;
                }

                bool isAdafruit = RbFormatAdafruit?.IsChecked == true;
                bool isLvgl = RbFormatLvgl?.IsChecked == true;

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
            }
            finally
            {
                _isInitializingTtfControls = false;
            }
        }

        private void InitializeTtfFontControls()
        {
            if (_isInitializingTtfControls) return;
            _isInitializingTtfControls = true;

            try
            {
                if (CboTtfFontSize.ItemsSource == null)
                {
                    CboTtfFontSize.ItemsSource = DefaultFontSizes;
                    int targetSize = _options.SelectedFontSize > 0 ? _options.SelectedFontSize : 24;
                    CboTtfFontSize.SelectedItem = DefaultFontSizes.Contains(targetSize) ? targetSize : (DefaultFontSizes.FirstOrDefault(s => s >= targetSize) != 0 ? DefaultFontSizes.FirstOrDefault(s => s >= targetSize) : 24);
                }

                if (CboSystemFonts.ItemsSource == null)
                {
                    // Restore saved zoom scale choice
                    if (CmbAdafruitZoom != null)
                    {
                        int zoomIdx = _options.AdafruitZoomScale switch
                        {
                            1 => 0,
                            3 => 2,
                            _ => 1
                        };
                        CmbAdafruitZoom.SelectedIndex = zoomIdx;
                        if (CmbCreateTabZoom != null) CmbCreateTabZoom.SelectedIndex = zoomIdx;
                    }

                    // Restore saved LVGL BPP choice
                    if (CmbLvglBpp != null)
                    {
                        CmbLvglBpp.SelectedIndex = _options.LvglBpp switch
                        {
                            1 => 0,
                            2 => 1,
                            8 => 3,
                            _ => 2
                        };
                    }

                    if (ChkLvglOption2 != null)
                    {
                        ChkLvglOption2.IsChecked = _options.LvglGenerateHeaderAlso;
                    }

                    // Load saved options
                    ChkRangeLowAscii.IsChecked = _options.VlwRangeLowAscii;
                    ChkRangeExtendedAscii.IsChecked = _options.VlwRangeExtendedAscii;
                    ChkRangeNumerics.IsChecked = _options.VlwRangeNumerics;
                    ChkRangeCurrency.IsChecked = _options.VlwRangeCurrency;
                    ChkRangeMath.IsChecked = _options.VlwRangeMath;
                    ChkRangeFrench.IsChecked = _options.VlwRangeFrench;
                    ChkRangeGerman.IsChecked = _options.VlwRangeGerman;
                    ChkRangeGreek.IsChecked = _options.VlwRangeGreek;
                    ChkRangeBoxDrawing.IsChecked = _options.VlwRangeBoxDrawing;
                    ChkRangeFontAwesome.IsChecked = _options.VlwRangeFontAwesome;
                    TxtCustomChars.Text = "";
                    UpdateTargetFolderLabels();

                    var fontItems = new List<SystemFontItem>();

                    foreach (var family in System.Windows.Media.Fonts.SystemFontFamilies.OrderBy(f => GetFontFamilyDisplayName(f)))
                    {
                        // Filter out composite / pack-URI fonts that don't have physical file paths
                        if (family.GetTypefaces().Any(t => t.TryGetGlyphTypeface(out var g) && g.FontUri != null && g.FontUri.IsFile && File.Exists(g.FontUri.LocalPath)))
                        {
                            fontItems.Add(new SystemFontItem
                            {
                                DisplayName = GetFontFamilyDisplayName(family),
                                Family = family
                            });
                        }
                    }

                    CboSystemFonts.ItemsSource = fontItems;
                    UpdateRangeVisibilityForFormat(RbFormatAdafruit?.IsChecked == true);

                    // Select persisted font if available, else Consolas, Arial, or Segoe UI
                    SystemFontItem? defaultItem = null;
                    if (!string.IsNullOrEmpty(_options.SelectedFontFamily))
                    {
                        defaultItem = fontItems.FirstOrDefault(i => i.DisplayName.Equals(_options.SelectedFontFamily, StringComparison.OrdinalIgnoreCase));
                    }

                    if (defaultItem == null)
                    {
                        defaultItem = fontItems.FirstOrDefault(i => i.DisplayName.Equals("Consolas", StringComparison.OrdinalIgnoreCase))
                                   ?? fontItems.FirstOrDefault(i => i.DisplayName.Equals("Arial", StringComparison.OrdinalIgnoreCase))
                                   ?? fontItems.FirstOrDefault(i => i.DisplayName.Equals("Segoe UI", StringComparison.OrdinalIgnoreCase))
                                   ?? fontItems.FirstOrDefault();
                    }

                    if (defaultItem != null)
                    {
                        CboSystemFonts.SelectedItem = defaultItem;
                    }
                }
            }
            finally
            {
                _isInitializingTtfControls = false;
            }

            UpdateTtfPreviewStats();
        }

        private static string GetFontFamilyDisplayName(System.Windows.Media.FontFamily family)
        {
            var lang = System.Windows.Markup.XmlLanguage.GetLanguage("en-us");
            if (family.FamilyNames.TryGetValue(lang, out string? name) && !string.IsNullOrEmpty(name))
            {
                return name;
            }
            return family.Source;
        }

        private void CboSystemFonts_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (CboSystemFonts.SelectedItem is SystemFontItem selectedFont)
            {
                if (!_isInitializingTtfControls)
                {
                    _options.SelectedFontFamily = selectedFont.DisplayName;
                    _options.Save();
                }

                var variants = new List<FontVariantItem>();

                foreach (var typeface in selectedFont.Family.GetTypefaces())
                {
                    if (typeface.TryGetGlyphTypeface(out var g) && g.FontUri != null && g.FontUri.IsFile && File.Exists(g.FontUri.LocalPath))
                    {
                        string weightName = typeface.Weight == System.Windows.FontWeights.Bold ? "Bold" : (typeface.Weight == System.Windows.FontWeights.Normal ? "Regular" : typeface.Weight.ToString());
                        string styleName = typeface.Style == System.Windows.FontStyles.Italic ? "Italic" : (typeface.Style == System.Windows.FontStyles.Oblique ? "Oblique" : "");
                        
                        string variantName = $"{weightName} {styleName}".Trim();
                        if (string.IsNullOrEmpty(variantName)) variantName = "Regular";

                        // Avoid duplicate variant names
                        if (!variants.Any(v => v.DisplayName.Equals(variantName, StringComparison.OrdinalIgnoreCase)))
                        {
                            variants.Add(new FontVariantItem
                            {
                                DisplayName = variantName,
                                Typeface = typeface,
                                FilePath = g.FontUri.LocalPath
                            });
                        }
                    }
                }

                CboFontVariant.ItemsSource = variants;

                FontVariantItem? defaultVariant = null;
                if (!string.IsNullOrEmpty(_options.SelectedFontVariant))
                {
                    defaultVariant = variants.FirstOrDefault(v => v.DisplayName.Equals(_options.SelectedFontVariant, StringComparison.OrdinalIgnoreCase));
                }

                if (defaultVariant == null)
                {
                    defaultVariant = variants.FirstOrDefault(v => v.DisplayName.Equals("Regular", StringComparison.OrdinalIgnoreCase)) ?? variants.FirstOrDefault();
                }

                if (defaultVariant != null)
                {
                    CboFontVariant.SelectedItem = defaultVariant;
                }
            }
        }

        private void CboFontVariant_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (!_isInitializingTtfControls && CboFontVariant.SelectedItem is FontVariantItem selectedVariant)
            {
                _options.SelectedFontVariant = selectedVariant.DisplayName;
                _options.Save();
            }

            UpdateTtfPreviewStats();
        }

        private void CboTtfFontSize_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (!_isInitializingTtfControls && CboTtfFontSize.SelectedItem is int selectedSize)
            {
                _options.SelectedFontSize = selectedSize;
                _options.Save();
            }

            UpdateTtfPreviewStats();
        }

        private IEnumerable<int> GetUnicodesForCheckbox(System.Windows.Controls.CheckBox chk)
        {
            var list = new List<int>();
            if (chk == ChkRangeLowAscii)
            {
                for (int i = 32; i <= 126; i++) list.Add(i);
            }
            else if (chk == ChkRangeExtendedAscii)
            {
                for (int i = 128; i <= 255; i++) list.Add(i);
            }
            else if (chk == ChkRangeNumerics)
            {
                for (int i = 0x0030; i <= 0x0039; i++) list.Add(i); // 0-9
                list.AddRange(new int[] { 0x002E, 0x002C, 0x002B, 0x002D, 0x00B0 }); // . , + - Â°
            }
            else if (chk == ChkRangeCurrency)
            {
                list.AddRange(new int[] { 0x00A3, 0x0024, 0x00A5, 0x20AC });
            }
            else if (chk == ChkRangeMath)
            {
                for (int i = 0x2200; i <= 0x22FF; i++) list.Add(i);
                list.AddRange(new int[] { 0x00A9, 0x00AE, 0x00B0, 0x00B1, 0x00B5, 0x00B7, 0x00D7, 0x00F7 });
            }
            else if (chk == ChkRangeFrench)
            {
                list.AddRange(new int[] {
                    0x00E0, 0x00E2, 0x00E7, 0x00E9, 0x00E8, 0x00EA, 0x00EB, 0x00EE, 0x00EF, 0x00F4,
                    0x00F9, 0x00FB, 0x0153,
                    0x00C0, 0x00C2, 0x00C7, 0x00C9, 0x00C8, 0x00CA, 0x00CB, 0x00CE, 0x00CF, 0x00D4,
                    0x00D9, 0x00DB, 0x0152
                });
            }
            else if (chk == ChkRangeGerman)
            {
                list.AddRange(new int[] { 0x00E4, 0x00F6, 0x00FC, 0x00DF, 0x00C4, 0x00D6, 0x00DC });
            }
            else if (chk == ChkRangeGreek)
            {
                // Common Greek letters only (no accented/archaic): upper 0x0391-0x03A9 (skip 0x03A2), lower 0x03B1-0x03C9
                for (int i = 0x0391; i <= 0x03A9; i++) if (i != 0x03A2) list.Add(i);
                for (int i = 0x03B1; i <= 0x03C9; i++) list.Add(i);
            }
            else if (chk == ChkRangeBoxDrawing)
            {
                for (int i = 0x2500; i <= 0x259F; i++) list.Add(i);
            }
            else if (chk == ChkRangeFontAwesome)
            {
                list.AddRange(FontAwesomeLvglCodes);
            }
            return list;
        }

        private void ClearExclusionsForCheckbox(System.Windows.Controls.CheckBox chk)
        {
            var unicodes = GetUnicodesForCheckbox(chk);
            foreach (var u in unicodes)
            {
                _excludedUnicodes.Remove(u);
            }
        }

        private void TtfRange_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.CheckBox chk && chk.IsChecked == false)
            {
                ClearExclusionsForCheckbox(chk);
            }
            SaveTtfRangeOptionsAndRefresh();
        }

        private void TxtCustomChars_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            SaveTtfRangeOptionsAndRefresh();
        }

        private void TxtCustomChars_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter || e.Key == System.Windows.Input.Key.Return)
            {
                string typedText = TxtCustomChars.Text;
                if (!string.IsNullOrEmpty(typedText))
                {
                    for (int i = 0; i < typedText.Length; i += char.IsSurrogatePair(typedText, i) ? 2 : 1)
                    {
                        int codePoint = char.ConvertToUtf32(typedText, i);
                        if (codePoint >= 32)
                        {
                            _customUnicodes.Add(codePoint);
                        }
                    }

                    _isInitializingTtfControls = true;
                    TxtCustomChars.Text = "";
                    _isInitializingTtfControls = false;

                    UpdateTtfPreviewStats();
                }

                e.Handled = true;
            }
        }

        private void SaveTtfRangeOptionsAndRefresh()
        {
            if (_isInitializingTtfControls) return;

            _options.VlwRangeLowAscii = ChkRangeLowAscii.IsChecked == true;
            _options.VlwRangeExtendedAscii = ChkRangeExtendedAscii.IsChecked == true;
            _options.VlwRangeNumerics = ChkRangeNumerics.IsChecked == true;
            _options.VlwRangeCurrency = ChkRangeCurrency.IsChecked == true;
            _options.VlwRangeMath = ChkRangeMath.IsChecked == true;
            _options.VlwRangeFrench = ChkRangeFrench.IsChecked == true;
            _options.VlwRangeGerman = ChkRangeGerman.IsChecked == true;
            _options.VlwRangeGreek = ChkRangeGreek.IsChecked == true;
            _options.VlwRangeBoxDrawing = ChkRangeBoxDrawing.IsChecked == true;
            _options.VlwRangeFontAwesome = ChkRangeFontAwesome.IsChecked == true;
            _options.Save();

            UpdateTtfPreviewStats();
        }

        private void BtnResetExclusions_Click(object sender, RoutedEventArgs e)
        {
            _excludedUnicodes.Clear();
            _customUnicodes.Clear();
            UpdateTtfPreviewStats();
        }

        private void TxtTtfShowcase_PreviewMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            bool isControl = System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control);
            bool isShift = System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift);

            if (isControl || isShift)
            {
                int uniTarget = -1;

                if (e.OriginalSource is System.Windows.Documents.Run run && run.Tag is int uni)
                {
                    uniTarget = uni;
                }
                else if (e.OriginalSource is FrameworkElement fe && fe.Parent is System.Windows.Documents.InlineUIContainer container && container.Tag is int uniBadge)
                {
                    uniTarget = uniBadge;
                }

                if (uniTarget != -1)
                {
                    if (isShift)
                    {
                        if (CboFontVariant.SelectedItem is FontVariantItem selectedVariant &&
                            selectedVariant.Typeface.TryGetGlyphTypeface(out var g))
                        {
                            var activeUnicodes = GetSelectedUnicodesForFont(g);
                            foreach (int u in activeUnicodes)
                            {
                                if (u != uniTarget)
                                {
                                    _excludedUnicodes.Add(u);
                                    _customUnicodes.Remove(u);
                                }
                            }
                            _excludedUnicodes.Remove(uniTarget);
                        }
                    }
                    else if (isControl)
                    {
                        _excludedUnicodes.Add(uniTarget);
                        _customUnicodes.Remove(uniTarget);
                    }

                    UpdateTtfPreviewStats();
                    e.Handled = true;
                }
            }
        }

        private IEnumerable<int> GetUnicodesFromCheckbox(System.Windows.Controls.CheckBox chk)
        {
            if (chk == null || chk.Visibility != Visibility.Visible || chk.IsChecked != true)
                return Enumerable.Empty<int>();

            return chk.Name switch
            {
                nameof(ChkRangeLowAscii) => Enumerable.Range(32, 95),       // 32..126
                nameof(ChkRangeExtendedAscii) => Enumerable.Range(128, 128), // 128..255
                nameof(ChkRangeNumerics) => Enumerable.Range(48, 10).Concat(new[] { 0x2E, 0x2C, 0x2B, 0x2D, 0xB0 }),
                nameof(ChkRangeCurrency) => new[] { 0xA3, 0x24, 0xA5, 0x20AC },
                nameof(ChkRangeMath) => Enumerable.Range(0x2200, 256).Concat(new[] { 0xA9, 0xAE, 0xB0, 0xB1, 0xB5, 0xB7, 0xD7, 0xF7 }),
                nameof(ChkRangeFrench) => new[] { 0xE0, 0xE2, 0xE7, 0xE9, 0xE8, 0xEA, 0xEB, 0xEE, 0xEF, 0xF4, 0xF9, 0xFB, 0x153, 0xC0, 0xC2, 0xC7, 0xC9, 0xC8, 0xCA, 0xCB, 0xCE, 0xCF, 0xD4, 0xD9, 0xDB, 0x152 },
                nameof(ChkRangeGerman) => new[] { 0xE4, 0xF6, 0xFC, 0xDF, 0xC4, 0xD6, 0xDC },
                nameof(ChkRangeGreek) => Enumerable.Range(0x391, 25).Where(i => i != 0x3A2).Concat(Enumerable.Range(0x3B1, 25)),
                nameof(ChkRangeBoxDrawing) => Enumerable.Range(0x2500, 160),
                nameof(ChkRangeFontAwesome) => FontAwesomeLvglCodes,
                _ => Enumerable.Empty<int>()
            };
        }

        private List<int> GetSelectedUnicodesForFont(System.Windows.Media.GlyphTypeface glyphTypeface)
        {
            var presetUnicodes = new HashSet<int>();

            // 1. Gather unicodes ONLY from VISIBLE & CHECKED range checkboxes
            System.Windows.Controls.CheckBox[] rangeCheckboxes = {
                ChkRangeLowAscii, ChkRangeExtendedAscii, ChkRangeNumerics,
                ChkRangeCurrency, ChkRangeMath, ChkRangeFrench,
                ChkRangeGerman, ChkRangeGreek, ChkRangeBoxDrawing,
                ChkRangeFontAwesome
            };

            foreach (var chk in rangeCheckboxes)
            {
                foreach (int codePoint in GetUnicodesFromCheckbox(chk))
                {
                    presetUnicodes.Add(codePoint);
                }
            }

            // 2. Remove user-clicked exclusions
            presetUnicodes.ExceptWith(_excludedUnicodes);

            // 3. Add custom characters ONLY if custom character panel is visible
            if (PnlCustomChars != null && PnlCustomChars.Visibility == Visibility.Visible)
            {
                presetUnicodes.UnionWith(_customUnicodes);

                string liveText = TxtCustomChars.Text;
                if (!string.IsNullOrEmpty(liveText))
                {
                    for (int i = 0; i < liveText.Length; i += char.IsSurrogatePair(liveText, i) ? 2 : 1)
                    {
                        int codePoint = char.ConvertToUtf32(liveText, i);
                        if (codePoint >= 32) presetUnicodes.Add(codePoint);
                    }
                }
            }

            // 4. Return sorted unicodes that exist in the selected physical font OR fallback FontAwesome font
            bool hasFaFallback = GetFontAwesomeAssetPath() != null;
            return presetUnicodes
                .Where(u => glyphTypeface.CharacterToGlyphMap.ContainsKey(u) || (hasFaFallback && FontAwesomeLvglCodes.Contains(u)))
                .OrderBy(u => u)
                .ToList();
        }

        private void UpdateTtfPreviewStats()
        {
            if (!_isTtfControlsInitialized) return;

            if (CboFontVariant.SelectedItem is FontVariantItem selectedVariant)
            {
                _selectedTtfFontPath = selectedVariant.FilePath;
                int fontSize = CboTtfFontSize.SelectedItem is int sz ? sz : 24;

                string filename = Path.GetFileName(selectedVariant.FilePath);
                TxtTtfFileName.Text = $"Filename: {filename}";
                TxtTtfFamilyName.Text = $"Font Variant: {selectedVariant.DisplayName}";
                TxtTtfTargetSize.Text = $"Target Size: {fontSize} pt";

                if (selectedVariant.Typeface.TryGetGlyphTypeface(out var g))
                {
                    var selectedUnicodes = GetSelectedUnicodesForFont(g);
                    TxtTtfGlyphCount.Text = $"Selected Glyphs: {selectedUnicodes.Count:N0}";
                    TxtExcludedCount.Text = $"{_excludedUnicodes.Count} removed";

                    // Match showcase styling to the selected font family, weight, style, and size
                    TxtTtfShowcase.FontFamily = selectedVariant.Typeface.FontFamily;
                    TxtTtfShowcase.FontWeight = selectedVariant.Typeface.Weight;
                    TxtTtfShowcase.FontStyle = selectedVariant.Typeface.Style;
                    TxtTtfShowcase.FontSize = fontSize; // Actually use the true size so it matches VLW
                    UpdateTtfShowcaseZoom();

                    // Update Showcase Runs
                    TxtTtfShowcase.Inlines.Clear();
                    
                    const int MAX_SHOWCASE_RENDER = 1000; // Safeguard against WPF layout choke
                    int count = 0;

                    foreach (int uni in selectedUnicodes)
                    {
                        if (count++ >= MAX_SHOWCASE_RENDER)
                        {
                            var moreRun = new System.Windows.Documents.Run($" ... (+{selectedUnicodes.Count - MAX_SHOWCASE_RENDER} more)")
                            {
                                Foreground = System.Windows.Media.Brushes.Gray,
                                FontStyle = System.Windows.FontStyles.Italic
                            };
                            TxtTtfShowcase.Inlines.Add(moreRun);
                            break;
                        }

                        // Whitespace / Control character visual badging
                        if (uni == 0x00A0)
                        {
                            AddShowcaseBadge(uni, "[NBSP]");
                        }
                        else
                        {
                            string charStr = char.ConvertFromUtf32(uni);
                            string faPath = GetFontAwesomeAssetPath() ?? "";
                            bool isFa = FontAwesomeLvglCodes.Contains(uni) && !string.IsNullOrEmpty(faPath);

                            var run = new System.Windows.Documents.Run(charStr + " ")
                            {
                                Tag = uni,
                                ToolTip = CreateShowcaseToolTip(isFa 
                                    ? $"LVGL Symbol U+{uni:X4}\n(Ctrl + Click to remove | Shift + Click to keep only this)"
                                    : $"Glyph U+{uni:X4} ('{charStr}')\n(Ctrl + Click to remove | Shift + Click to keep only this)"),
                                Foreground = System.Windows.Media.Brushes.Yellow,
                                Background = System.Windows.Media.Brushes.Transparent
                            };

                            if (isFa)
                            {
                                string? faDir = System.IO.Path.GetDirectoryName(faPath);
                                if (!string.IsNullOrEmpty(faDir))
                                {
                                    run.FontFamily = new System.Windows.Media.FontFamily(new Uri(faDir + "\\"), "./#Font Awesome 5 Free");
                                }
                            }

                            TxtTtfShowcase.Inlines.Add(run);
                        }
                    }

                    BtnBuildVlwFromTtf.IsEnabled = selectedUnicodes.Count > 0;

                    // Check missing glyphs for each preset range
                    var missingRanges = new List<string>();
                    void CheckRange(string name, IEnumerable<int> unicodes)
                    {
                        int missing = unicodes.Count(u => !g.CharacterToGlyphMap.ContainsKey(u));
                        if (missing > 0) missingRanges.Add($"{name}: {missing}");
                    }

                    if (ChkRangeLowAscii.IsChecked == true) CheckRange("Low ASCII", Enumerable.Range(32, 95));
                    if (ChkRangeExtendedAscii.IsChecked == true) CheckRange("Extended ASCII", Enumerable.Range(128, 128));
                    if (ChkRangeNumerics.IsChecked == true) CheckRange("Numerics", new[] { 0x0030, 0x0031, 0x0032, 0x0033, 0x0034, 0x0035, 0x0036, 0x0037, 0x0038, 0x0039, 0x002E, 0x002C, 0x002B, 0x002D, 0x00B0 });
                    if (ChkRangeCurrency.IsChecked == true) CheckRange("Currency", new[] { 0x00A3, 0x0024, 0x00A5, 0x20AC });
                    if (ChkRangeMath.IsChecked == true) CheckRange("Math", Enumerable.Range(0x2200, 256).Concat(new[] { 0x00A9, 0x00AE, 0x00B0, 0x00B1, 0x00B5, 0x00B7, 0x00D7, 0x00F7 }));
                    if (ChkRangeFrench.IsChecked == true) CheckRange("French", new[] { 0x00E0, 0x00E2, 0x00E7, 0x00E9, 0x00E8, 0x00EA, 0x00EB, 0x00EE, 0x00EF, 0x00F4, 0x00F9, 0x00FB, 0x0153, 0x00C0, 0x00C2, 0x00C7, 0x00C9, 0x00C8, 0x00CA, 0x00CB, 0x00CE, 0x00CF, 0x00D4, 0x00D9, 0x00DB, 0x0152 });
                    if (ChkRangeGerman.IsChecked == true) CheckRange("German", new[] { 0x00E4, 0x00F6, 0x00FC, 0x00DF, 0x00C4, 0x00D6, 0x00DC });
                    if (ChkRangeGreek.IsChecked == true) CheckRange("Greek", Enumerable.Range(0x0391, 25).Where(i => i != 0x03A2).Concat(Enumerable.Range(0x03B1, 25)));
                    if (ChkRangeBoxDrawing.IsChecked == true) CheckRange("Box Drawing", Enumerable.Range(0x2500, 160));

                    // Simple check for missing custom characters in live text
                    int missingCount = 0;
                    string customText = TxtCustomChars.Text;
                    if (!string.IsNullOrEmpty(customText))
                    {
                        for (int i = 0; i < customText.Length; i += char.IsSurrogatePair(customText, i) ? 2 : 1)
                        {
                            int codePoint = char.ConvertToUtf32(customText, i);
                            if (codePoint >= 32 && !g.CharacterToGlyphMap.ContainsKey(codePoint))
                                missingCount++;
                        }
                    }

                    var warnings = new List<string>();
                    if (missingRanges.Count > 0)
                        warnings.Add($"Missing glyphs in ranges: {string.Join(", ", missingRanges)}");
                    if (missingCount > 0)
                        warnings.Add($"{missingCount} character(s) in custom text box missing");

                    TxtCustomCharsWarning.Text = warnings.Count > 0 ? "âš ï¸ " + string.Join("; ", warnings) : "";
                    TxtCustomCharsWarning.Visibility = warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                }

                TtfPreviewPanel.Visibility = Visibility.Visible;
            }
        }

        private static System.Windows.Controls.ToolTip CreateShowcaseToolTip(string text)
        {
            return new System.Windows.Controls.ToolTip
            {
                Content = text,
                FontSize = 16,
                FontWeight = System.Windows.FontWeights.SemiBold,
                Padding = new Thickness(10, 6, 10, 6),
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(24, 24, 30)),
                Foreground = System.Windows.Media.Brushes.Yellow,
                BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0, 180, 216)),
                BorderThickness = new Thickness(1.5)
            };
        }

        private void AddShowcaseBadge(int uni, string badgeText)
        {
            var border = new System.Windows.Controls.Border
            {
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(40, 40, 50)),
                BorderBrush = System.Windows.Media.Brushes.DarkGray,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(2, 0, 4, 0),
                Padding = new Thickness(3, 0, 3, 0),
                ToolTip = CreateShowcaseToolTip($"Glyph U+{uni:X4} ({badgeText})\n(Ctrl + Click to remove | Shift + Click to keep only this)")
            };

            var tb = new System.Windows.Controls.TextBlock
            {
                Text = badgeText,
                FontSize = 12,
                Foreground = System.Windows.Media.Brushes.LightCyan,
                FontFamily = new System.Windows.Media.FontFamily("Consolas")
            };

            border.Child = tb;

            var container = new System.Windows.Documents.InlineUIContainer(border)
            {
                Tag = uni
            };

            TxtTtfShowcase.Inlines.Add(container);
        }

        private async void BtnBuildAdafruitFromTtf_Click(object sender, RoutedEventArgs e)
        {
            if (CboFontVariant.SelectedItem is FontVariantItem selectedVariantItem)
            {
                _selectedTtfFontPath = selectedVariantItem.FilePath;
            }

            if (string.IsNullOrEmpty(_selectedTtfFontPath) || !File.Exists(_selectedTtfFontPath))
            {
                ModernMessageBox.Show(this, "Please select a valid System Font family and variant first.", "No Font Selected", ModernMessageBox.IconType.Error);
                return;
            }

            if (CboFontVariant.SelectedItem is not FontVariantItem selectedVariant ||
                !selectedVariant.Typeface.TryGetGlyphTypeface(out var glyphTypeface))
            {
                ModernMessageBox.Show(this, "Unable to read glyph typeface metrics for the selected font.", "Font Error", ModernMessageBox.IconType.Error);
                return;
            }

            int fontSize = CboTtfFontSize.SelectedItem is int size ? size : 24;
            var selectedUnicodes = GetSelectedUnicodesForFont(glyphTypeface);

            if (selectedUnicodes.Count == 0)
            {
                ModernMessageBox.Show(this, "No valid glyphs selected for this font.", "No Glyphs", ModernMessageBox.IconType.Error);
                return;
            }

            string defaultAdafileName = $"{Path.GetFileNameWithoutExtension(_selectedTtfFontPath)}{fontSize}pt7b.h";
            var saveFileDialogAda = new SaveFileDialog
            {
                Filter = "Adafruit GFX Header Files (*.h)|*.h|All Files (*.*)|*.*",
                Title = "Save Generated Adafruit GFX Font Header",
                FileName = defaultAdafileName,
                DefaultExt = ".h"
            };

            if (!string.IsNullOrEmpty(_options.adafruitHeaderSaveSelect) && Directory.Exists(_options.adafruitHeaderSaveSelect))
            {
                saveFileDialogAda.InitialDirectory = _options.adafruitHeaderSaveSelect;
            }
            else if (!string.IsNullOrEmpty(_builderProjectPath) && Directory.Exists(_builderProjectPath))
            {
                saveFileDialogAda.InitialDirectory = _builderProjectPath;
            }

            if (saveFileDialogAda.ShowDialog(this) == true)
            {
                string targetAdaPath = saveFileDialogAda.FileName;
                string? selDir = Path.GetDirectoryName(targetAdaPath);
                if (!string.IsNullOrEmpty(selDir))
                {
                    _options.adafruitHeaderSaveSelect = selDir;
                    _options.Save();
                    UpdateTargetFolderLabels();
                }

                BtnBuildAdafruitFromTtf.IsEnabled = false;

                try
                {
                    var options = new Services.AdafruitGfxGeneratorOptions
                    {
                        VariableName = "",
                        IncludeComments = ChkAdafruitComments.IsChecked == true
                    };

                    var genResult = await Services.AdafruitGfxGeneratorService.GenerateAsync(
                        _selectedTtfFontPath,
                        fontSize,
                        selectedUnicodes,
                        targetAdaPath,
                        selectedVariant.Typeface.Style,
                        selectedVariant.Typeface.Weight,
                        options);

                    _sessionVlwFontPath = targetAdaPath;
                    _lastGeneratedVlwFilename = Path.GetFileName(targetAdaPath);
                    _options.AdafruitFontPath = targetAdaPath;
                    _options.Save();

                    if (TxtSelectedVlwFont != null)
                    {
                        TxtSelectedVlwFont.Text = Path.GetFileName(targetAdaPath);
                        TxtSelectedVlwFont.ToolTip = targetAdaPath;
                    }

                    _ = AnalyzeAdafruitFontAsync(targetAdaPath);

                    string warningMsg = genResult.Warnings.Count > 0 
                        ? "\n\nâš ï¸ WARNINGS:\n" + string.Join("\nâ€¢ ", genResult.Warnings) 
                        : "";

                    ModernMessageBox.Show(this,
                        $"Adafruit GFX Font Header created!\n\nPath: {targetAdaPath}\nGlyphs: {genResult.GlyphCount}\nSize: {genResult.TotalBytes / 1024.0:F1} KB{warningMsg}",
                        genResult.Warnings.Count > 0 ? "Header Created with Warnings" : "Header Created",
                        genResult.Warnings.Count > 0 ? ModernMessageBox.IconType.Error : ModernMessageBox.IconType.Success);
                }
                catch (Exception ex)
                {
                    ModernMessageBox.Show(this, "Failed to generate Adafruit GFX header:\n" + ex.Message, "Generator Error", ModernMessageBox.IconType.Error);
                }
                finally
                {
                    BtnBuildAdafruitFromTtf.IsEnabled = true;
                }
            }
        }

        private async void BtnBuildVlwFromTtf_Click(object sender, RoutedEventArgs e)
        {
            if (CboFontVariant.SelectedItem is FontVariantItem selectedVariantItem)
            {
                _selectedTtfFontPath = selectedVariantItem.FilePath;
            }

            if (string.IsNullOrEmpty(_selectedTtfFontPath) || !File.Exists(_selectedTtfFontPath))
            {
                ModernMessageBox.Show(this, "Please select a valid System Font family and variant first.", "No Font Selected", ModernMessageBox.IconType.Error);
                return;
            }

            if (CboFontVariant.SelectedItem is not FontVariantItem selectedVariant ||
                !selectedVariant.Typeface.TryGetGlyphTypeface(out var glyphTypeface))
            {
                ModernMessageBox.Show(this, "Unable to read glyph typeface metrics for the selected font.", "Font Error", ModernMessageBox.IconType.Error);
                return;
            }

            int fontSize = CboTtfFontSize.SelectedItem is int size ? size : 24;
            var selectedUnicodes = GetSelectedUnicodesForFont(glyphTypeface);

            if (selectedUnicodes.Count == 0)
            {
                ModernMessageBox.Show(this, "No valid glyphs selected for this font.", "No Glyphs", ModernMessageBox.IconType.Error);
                return;
            }

            bool generateHeader = ChkVlwOption2.IsChecked == true;

            string defaultFileName = !string.IsNullOrEmpty(_lastGeneratedVlwFilename)
                ? _lastGeneratedVlwFilename
                : $"{Path.GetFileNameWithoutExtension(_selectedTtfFontPath)}{fontSize}.vlw";

            var saveFileDialog = new SaveFileDialog
            {
                Filter = "VLW Font Files (*.vlw)|*.vlw|All Files (*.*)|*.*",
                Title = "Save Generated VLW Font File",
                FileName = defaultFileName,
                DefaultExt = ".vlw"
            };

            // Set initial directory from fontVLWSaveSelect if valid
            if (!string.IsNullOrEmpty(_options.fontVLWSaveSelect) && Directory.Exists(_options.fontVLWSaveSelect))
            {
                saveFileDialog.InitialDirectory = _options.fontVLWSaveSelect;
            }
            else if (!string.IsNullOrEmpty(_builderProjectPath) && Directory.Exists(_builderProjectPath))
            {
                saveFileDialog.InitialDirectory = _builderProjectPath;
            }

            if (saveFileDialog.ShowDialog(this) == true)
            {
                string targetVlwPath = saveFileDialog.FileName;
                _lastGeneratedVlwFilename = Path.GetFileName(targetVlwPath);

                // Update and save fontVLWSaveSelect with newly selected directory
                string? selectedFolder = Path.GetDirectoryName(targetVlwPath);
                if (!string.IsNullOrEmpty(selectedFolder))
                {
                    _options.fontVLWSaveSelect = selectedFolder;
                    _options.Save();
                    UpdateTargetFolderLabels();
                }

                BtnBuildVlwFromTtf.IsEnabled = false;

                try
                {
                    // Generate VLW font (needed for both VLW output and header generation)
                    var genResult = await Services.VlwGeneratorService.GenerateVlwFontAsync(
                        _selectedTtfFontPath,
                        fontSize,
                        selectedUnicodes,
                        targetVlwPath,
                        selectedVariant.Typeface.Style,
                        selectedVariant.Typeface.Weight,
                        createHeaderFile: false); // We handle header creation separately below based on options

                    _sessionVlwFontPath = targetVlwPath;
                    _options.VlwFontPath = targetVlwPath;
                    _options.Save();

                    if (TxtSelectedVlwFont != null)
                    {
                        TxtSelectedVlwFont.Text = Path.GetFileName(targetVlwPath);
                        TxtSelectedVlwFont.ToolTip = targetVlwPath;
                    }

                    _ = AnalyzeVlwFontAsync(targetVlwPath);

                    var savedFilesList = new List<string>
                    {
                        $"â€¢ VLW Font File:\n  {targetVlwPath}"
                    };

                    // If Header option is checked, generate .h file in vlwHeaderSaveSelect folder (or alongside .vlw if not set)
                    if (generateHeader)
                    {
                        string headerDir = !string.IsNullOrEmpty(_options.vlwHeaderSaveSelect) && Directory.Exists(_options.vlwHeaderSaveSelect)
                            ? _options.vlwHeaderSaveSelect
                            : (selectedFolder ?? Path.GetDirectoryName(targetVlwPath) ?? "");

                        string headerFileName = Path.ChangeExtension(Path.GetFileName(targetVlwPath), ".h");
                        string targetHeaderPath = Path.Combine(headerDir, headerFileName);

                        var analysis = await Services.VlwAnalyzerService.AnalyzeAsync(targetVlwPath);
                        await Services.VlwHeaderExporter.GenerateAndSaveHeaderAsync(targetVlwPath, targetHeaderPath, analysis);

                        savedFilesList.Add($"â€¢ C Header File:\n  {targetHeaderPath}");
                    }

                    string filesHeader = savedFilesList.Count == 1 ? "File Created:" : "Files Created:";
                    long vlwSizeKb = new FileInfo(targetVlwPath).Length / 1024;
                    string vlwFileName = Path.GetFileName(targetVlwPath);
                    string summaryMessage = $"Glyphs Packaged: {genResult.GlyphCount}.           {vlwFileName} file is {vlwSizeKb} KB.\n\n{filesHeader}\n\n" +
                                           string.Join("\n\n", savedFilesList) +
                                           "\n\nFont creation completed successfully!";

                    bool boardConnected = !string.IsNullOrEmpty(_connectionService.ActiveIp);

                    if (boardConnected && !generateHeader)
                    {
                        string baseUrl = _connectionService.GetBaseUrl();

                        var progress = new Progress<Services.TransferProgressReport>(report =>
                        {
                            Dispatcher.Invoke(() =>
                            {
                                TransferProgress.Visibility = Visibility.Visible;
                                TransferStatus.Visibility = Visibility.Visible;
                                if (report.IsIndeterminate)
                                {
                                    TransferProgress.IsIndeterminate = true;
                                }
                                else
                                {
                                    TransferProgress.IsIndeterminate = false;
                                    TransferProgress.Value = report.Percent;
                                }
                                TransferStatus.Text = report.Status;
                            });
                        });

                        var dialog = new FontUploadDialog(targetVlwPath, baseUrl, _transferService, progress, summaryMessage, this);
                        dialog.ShowDialog();

                        if (dialog.Result == FontUploadDialog.DialogResultType.UploadSuccess)
                        {
                            Dispatcher.Invoke(() =>
                            {
                                TransferProgress.Visibility = Visibility.Collapsed;
                                TransferStatus.Visibility = Visibility.Collapsed;
                            });
                        }
                        else if (dialog.Result == FontUploadDialog.DialogResultType.UploadFailed)
                        {
                            Dispatcher.Invoke(() =>
                            {
                                TransferProgress.Visibility = Visibility.Collapsed;
                                TransferStatus.Visibility = Visibility.Collapsed;
                            });

                            ModernMessageBox.Show(this, $"Font upload failed: {dialog.ErrorMessage}", "Upload Failed", ModernMessageBox.IconType.Error);
                        }
                        else
                        {
                            Dispatcher.Invoke(() =>
                            {
                                TransferProgress.Visibility = Visibility.Collapsed;
                                TransferStatus.Visibility = Visibility.Collapsed;
                            });
                        }
                    }
                    else
                    {
                        var dialog = new FontUploadDialog(summaryMessage, this);
                        dialog.ShowDialog();
                    }
                }
                catch (Exception ex)
                {
                    ModernMessageBox.Show(this, "Failed to generate font files:\n" + ex.Message, "Generation Error", ModernMessageBox.IconType.Error);
                }
                finally
                {
                    BtnBuildVlwFromTtf.IsEnabled = true;
                }
            }
        }

        private void ChkVlwOption2_Click(object sender, RoutedEventArgs e)
        {
        }

        private void UpdateTargetFolderLabels()
        {
            string vlwFolder = !string.IsNullOrEmpty(_options.fontVLWSaveSelect)
                ? _options.fontVLWSaveSelect
                : "-";

            string vlwHeaderFolder = !string.IsNullOrEmpty(_options.vlwHeaderSaveSelect)
                ? _options.vlwHeaderSaveSelect
                : "-";

            string adafruitHeaderFolder = !string.IsNullOrEmpty(_options.adafruitHeaderSaveSelect)
                ? _options.adafruitHeaderSaveSelect
                : "-";

            string lvglBinFolder = !string.IsNullOrEmpty(_options.LvglBinSaveSelect)
                ? _options.LvglBinSaveSelect
                : "-";

            string lvglHeaderFolder = !string.IsNullOrEmpty(_options.LvglCSourceSaveSelect)
                ? _options.LvglCSourceSaveSelect
                : (!string.IsNullOrEmpty(_options.LvglHeaderSaveSelect) ? _options.LvglHeaderSaveSelect : "-");

            if (TxtVlwFolderPath != null)
            {
                TxtVlwFolderPath.Text = vlwFolder;
                TxtVlwFolderPath.ToolTip = vlwFolder;
            }

            if (TxtHeaderFolderPath != null)
            {
                TxtHeaderFolderPath.Text = vlwHeaderFolder;
                TxtHeaderFolderPath.ToolTip = vlwHeaderFolder;
            }

            if (TxtTab1HeaderFolderPath != null)
            {
                TxtTab1HeaderFolderPath.Text = vlwHeaderFolder;
                TxtTab1HeaderFolderPath.ToolTip = vlwHeaderFolder;
            }

            if (TxtAdafruitHeaderFolderPath != null)
            {
                TxtAdafruitHeaderFolderPath.Text = adafruitHeaderFolder;
                TxtAdafruitHeaderFolderPath.ToolTip = adafruitHeaderFolder;
            }

            if (TxtLvglBinFolderPath != null)
            {
                TxtLvglBinFolderPath.Text = lvglBinFolder;
                TxtLvglBinFolderPath.ToolTip = lvglBinFolder;
            }

            if (TxtLvglHeaderFolderPath != null)
            {
                TxtLvglHeaderFolderPath.Text = lvglHeaderFolder;
                TxtLvglHeaderFolderPath.ToolTip = lvglHeaderFolder;
            }
        }

        private void CmbLvglBpp_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_options != null && CmbLvglBpp != null && !_isInitializingTtfControls)
            {
                _options.LvglBpp = CmbLvglBpp.SelectedIndex switch
                {
                    0 => 1,
                    1 => 2,
                    3 => 8,
                    _ => 4
                };
                _options.Save();
            }

            UpdateTtfPreviewStats();
        }

        private void ChkLvglOption2_Click(object sender, RoutedEventArgs e)
        {
            if (_options != null && ChkLvglOption2 != null)
            {
                _options.LvglGenerateCSourceAlso = ChkLvglOption2.IsChecked == true;
                _options.Save();
            }
        }

        private void BtnLvglOption1_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Select Target Folder for Generated LVGL Binary (.bin) Files"
            };

            if (!string.IsNullOrEmpty(_options.LvglBinSaveSelect) && Directory.Exists(_options.LvglBinSaveSelect))
            {
                dialog.InitialDirectory = _options.LvglBinSaveSelect;
            }

            if (dialog.ShowDialog() == true)
            {
                _options.LvglBinSaveSelect = dialog.FolderName;
                _options.Save();
                UpdateTargetFolderLabels();
            }
        }

        private void BtnLvglOption2_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Select Target Folder for Generated LVGL C Source (.c) Files"
            };

            if (!string.IsNullOrEmpty(_options.LvglCSourceSaveSelect) && Directory.Exists(_options.LvglCSourceSaveSelect))
            {
                dialog.InitialDirectory = _options.LvglCSourceSaveSelect;
            }
            else if (!string.IsNullOrEmpty(_options.LvglHeaderSaveSelect) && Directory.Exists(_options.LvglHeaderSaveSelect))
            {
                dialog.InitialDirectory = _options.LvglHeaderSaveSelect;
            }

            if (dialog.ShowDialog() == true)
            {
                _options.LvglCSourceSaveSelect = dialog.FolderName;
                _options.Save();
                UpdateTargetFolderLabels();
            }
        }

        private async void BtnBuildLvglFont_Click(object sender, RoutedEventArgs e)
        {
            if (CboFontVariant.SelectedItem is FontVariantItem selectedVariantItem)
            {
                _selectedTtfFontPath = selectedVariantItem.FilePath;
            }

            if (string.IsNullOrEmpty(_selectedTtfFontPath) || !File.Exists(_selectedTtfFontPath))
            {
                ModernMessageBox.Show(this, "Please select a valid System Font family and variant first.", "No Font Selected", ModernMessageBox.IconType.Error);
                return;
            }

            if (CboFontVariant.SelectedItem is not FontVariantItem selectedVariant ||
                !selectedVariant.Typeface.TryGetGlyphTypeface(out var glyphTypeface))
            {
                ModernMessageBox.Show(this, "Unable to read glyph typeface metrics for the selected font.", "Font Error", ModernMessageBox.IconType.Error);
                return;
            }

            int fontSize = CboTtfFontSize.SelectedItem is int sz ? sz : 24;
            var unicodesToInclude = GetSelectedUnicodesForFont(glyphTypeface);
            if (unicodesToInclude.Count == 0)
            {
                ModernMessageBox.Show(this, "No characters selected to generate.\n\nPlease check at least one Unicode range or add custom characters.", "No Characters Selected", ModernMessageBox.IconType.Error);
                return;
            }

            int bpp = CmbLvglBpp?.SelectedIndex switch
            {
                0 => 1,
                1 => 2,
                3 => 8,
                _ => 4
            };

            string fontBaseName = $"{Path.GetFileNameWithoutExtension(_selectedTtfFontPath)}_{fontSize}px";
            bool generateCSource = ChkLvglOption2?.IsChecked == true;

            var saveFileDialog = new SaveFileDialog
            {
                Filter = "LVGL Binary Font Files (*.bin)|*.bin|All Files (*.*)|*.*",
                Title = "Save Generated LVGL Font File",
                FileName = $"{fontBaseName}.bin",
                DefaultExt = ".bin"
            };

            if (!string.IsNullOrEmpty(_options.LvglBinSaveSelect) && Directory.Exists(_options.LvglBinSaveSelect))
            {
                saveFileDialog.InitialDirectory = _options.LvglBinSaveSelect;
            }
            else if (!string.IsNullOrEmpty(_builderProjectPath) && Directory.Exists(_builderProjectPath))
            {
                saveFileDialog.InitialDirectory = _builderProjectPath;
            }

            if (saveFileDialog.ShowDialog(this) != true)
            {
                return;
            }

            string targetBinPath = saveFileDialog.FileName;
            string? selectedFolder = Path.GetDirectoryName(targetBinPath);
            if (!string.IsNullOrEmpty(selectedFolder))
            {
                _options.LvglBinSaveSelect = selectedFolder;
                _options.Save();
                UpdateTargetFolderLabels();
            }

            string rootName = Path.GetFileNameWithoutExtension(targetBinPath);

            string targetCSourceDir = !string.IsNullOrEmpty(_options.LvglCSourceSaveSelect) && Directory.Exists(_options.LvglCSourceSaveSelect)
                ? _options.LvglCSourceSaveSelect
                : (selectedFolder ?? AppDomain.CurrentDomain.BaseDirectory);

            string targetCSourcePath = Path.Combine(targetCSourceDir, $"{rootName}.c");

            BtnBuildLvglFont.IsEnabled = false;
            try
            {
                var options = new Services.LvglGeneratorOptions
                {
                    Bpp = bpp,
                    FontName = fontBaseName,
                    GenerateBinary = true,
                    GenerateCSource = generateCSource
                };

                var genResult = await Services.LvglFontGeneratorService.GenerateAsync(
                    _selectedTtfFontPath,
                    fontSize,
                    unicodesToInclude,
                    targetBinPath,
                    targetCSourcePath,
                    selectedVariant.Typeface.Style,
                    selectedVariant.Typeface.Weight,
                    options);

                _lastGeneratedVlwFilename = targetBinPath;
                _sessionVlwFontPath = targetBinPath;
                _options.LvglFontPath = targetBinPath;
                _options.Save();

                _ = AnalyzeLvglFontAsync(targetBinPath);

                var savedFilesList = new List<string>
                {
                    $"â€¢ LVGL Binary File:\n  {targetBinPath}"
                };

                if (generateCSource)
                {
                    savedFilesList.Add($"â€¢ LVGL C Source File:\n  {targetCSourcePath}");
                }

                string filesHeader = savedFilesList.Count == 1 ? "File Created:" : "Files Created:";
                long binSizeKb = new FileInfo(targetBinPath).Length / 1024;
                string summaryMessage = $"Glyphs Packaged: {genResult.GlyphCount} ({bpp} bpp).           {Path.GetFileName(targetBinPath)} is {binSizeKb} KB.\n\n{filesHeader}\n\n" +
                                       string.Join("\n\n", savedFilesList) +
                                       "\n\nLVGL font creation completed successfully!";

                bool boardConnected = !string.IsNullOrEmpty(_connectionService.ActiveIp);

                if (boardConnected && !generateCSource)
                {
                    string baseUrl = _connectionService.GetBaseUrl();

                    var progress = new Progress<Services.TransferProgressReport>(report =>
                    {
                        Dispatcher.Invoke(() =>
                        {
                            TransferProgress.Visibility = Visibility.Visible;
                            TransferStatus.Visibility = Visibility.Visible;
                            if (report.IsIndeterminate)
                            {
                                TransferProgress.IsIndeterminate = true;
                            }
                            else
                            {
                                TransferProgress.Value = report.Percent;
                            }
                            TransferStatus.Text = report.Status;
                        });
                    });

                    var dialog = new FontUploadDialog(targetBinPath, baseUrl, _transferService, progress, summaryMessage, this);
                    dialog.ShowDialog();

                    if (dialog.Result == FontUploadDialog.DialogResultType.UploadSuccess)
                    {
                        Dispatcher.Invoke(() =>
                        {
                            TransferProgress.Visibility = Visibility.Collapsed;
                            TransferStatus.Visibility = Visibility.Collapsed;
                        });
                    }
                    else if (dialog.Result == FontUploadDialog.DialogResultType.UploadFailed)
                    {
                        Dispatcher.Invoke(() =>
                        {
                            TransferProgress.Visibility = Visibility.Collapsed;
                            TransferStatus.Visibility = Visibility.Collapsed;
                        });

                        ModernMessageBox.Show(this, $"Font upload failed: {dialog.ErrorMessage}", "Upload Failed", ModernMessageBox.IconType.Error);
                    }
                    else
                    {
                        Dispatcher.Invoke(() =>
                        {
                            TransferProgress.Visibility = Visibility.Collapsed;
                            TransferStatus.Visibility = Visibility.Collapsed;
                        });
                    }
                }
                else
                {
                    var dialog = new FontUploadDialog(summaryMessage, this);
                    dialog.ShowDialog();
                }
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, "Failed to generate LVGL font files:\n" + ex.Message, "Generation Error", ModernMessageBox.IconType.Error);
            }
            finally
            {
                BtnBuildLvglFont.IsEnabled = true;
            }
        }

        private void BtnAdafruitHeaderFolder_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Select Target Folder for Generated Adafruit C Header Files"
            };

            if (!string.IsNullOrEmpty(_options.adafruitHeaderSaveSelect) && Directory.Exists(_options.adafruitHeaderSaveSelect))
            {
                dialog.InitialDirectory = _options.adafruitHeaderSaveSelect;
            }

            if (dialog.ShowDialog() == true)
            {
                _options.adafruitHeaderSaveSelect = dialog.FolderName;
                _options.Save();
                UpdateTargetFolderLabels();
            }
        }

        private void BtnVlwOption1_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Select Target Folder for Generated VLW Font Files"
            };

            if (!string.IsNullOrEmpty(_options.fontVLWSaveSelect) && Directory.Exists(_options.fontVLWSaveSelect))
            {
                dialog.InitialDirectory = _options.fontVLWSaveSelect;
            }

            if (dialog.ShowDialog() == true)
            {
                _options.fontVLWSaveSelect = dialog.FolderName;
                _options.Save();
                UpdateTargetFolderLabels();
            }
        }

        private void BtnVlwOption2_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Select Target Folder for Generated VLW C Header Files"
            };

            if (!string.IsNullOrEmpty(_options.vlwHeaderSaveSelect) && Directory.Exists(_options.vlwHeaderSaveSelect))
            {
                dialog.InitialDirectory = _options.vlwHeaderSaveSelect;
            }

            if (dialog.ShowDialog() == true)
            {
                _options.vlwHeaderSaveSelect = dialog.FolderName;
                _options.Save();
                UpdateTargetFolderLabels();
            }
        }

        private void BtnCreateMainCpp_Click(object sender, RoutedEventArgs e)
        {
            bool isAdafruit = RbFormatAdafruit?.IsChecked == true;
            bool isLvgl = RbFormatLvgl?.IsChecked == true;

            try
            {
                int fontSize = CboTtfFontSize.SelectedItem is int sz ? sz : 24;
                string rawName = !string.IsNullOrEmpty(_lastGeneratedVlwFilename)
                    ? Path.GetFileNameWithoutExtension(_lastGeneratedVlwFilename)
                    : (!string.IsNullOrEmpty(_selectedTtfFontPath)
                        ? $"{Path.GetFileNameWithoutExtension(_selectedTtfFontPath)}{fontSize}"
                        : "testfont_1");



                bool isSimple = RadVlwTestOpt2A.IsChecked == true;
                string templateFileName;

                if (isAdafruit)
                {
                    templateFileName = isSimple ? "main_simple_adafruit.cpp" : "main_complex_adafruit.cpp";
                }
                else if (isLvgl)
                {
                    bool isBinFile = RadLvglTestOpt1A.IsChecked == true;
                    templateFileName = (isBinFile, isSimple) switch
                    {
                        (true, true) => "main_simple_lvgl_bin.cpp",
                        (true, false) => "main_complex_lvgl_bin.cpp",
                        (false, true) => "main_simple_lvgl_c.cpp",
                        (false, false) => "main_complex_lvgl_c.cpp"
                    };
                }
                else
                {
                    bool isVlwFile = RadVlwTestOpt1A.IsChecked == true;
                    templateFileName = (isVlwFile, isSimple) switch
                    {
                        (true, true) => "main_simple_vlw.cpp",
                        (true, false) => "main_complex_vlw.cpp",
                        (false, true) => "main_simple_header.cpp",
                        (false, false) => "main_complex_header.cpp"
                    };
                }

                // Locate template in Assets\fonts_source
                string appDir = AppDomain.CurrentDomain.BaseDirectory;
                string templatePath = Path.Combine(appDir, "Assets", "fonts_source", templateFileName);

                if (!File.Exists(templatePath))
                {
                    // Fallback search relative to solution root if running under dev/bin folder
                    templatePath = Path.GetFullPath(Path.Combine(appDir, "..", "..", "..", "Assets", "fonts_source", templateFileName));
                }

                if (!File.Exists(templatePath))
                {
                    ModernMessageBox.Show(this, $"Template file '{templateFileName}' could not be found in Assets\\fonts_source.", "Template Error", ModernMessageBox.IconType.Error);
                    return;
                }

                string codeContent = File.ReadAllText(templatePath);

                if (isAdafruit)
                {
                    string headerFilename = $"{rawName}.h";
                    string adaFontVar = rawName;

                    codeContent = codeContent.Replace("__HEADER_FILENAME__", headerFilename);
                    codeContent = codeContent.Replace("__ADA_FONT_VAR__", adaFontVar);
                }
                else if (isLvgl)
                {
                    string fontFilename = $"\"{rawName}.bin\"";
                    string fontBasename = rawName;

                    codeContent = codeContent.Replace("__FONT_FILENAME__", fontFilename);
                    codeContent = codeContent.Replace("{{FONT_BASENAME}}", fontBasename);
                }
                else
                {
                    string fontFilename = $"{rawName}.vlw";
                    string headerFilename = $"{rawName}.h";
                    string arrayName = rawName.ToLowerInvariant();
                    string sizeVarName = $"{arrayName}_size";

                    codeContent = codeContent.Replace("__FONT_FILENAME__", fontFilename);
                    codeContent = codeContent.Replace("__HEADER_FILENAME__", headerFilename);
                    codeContent = codeContent.Replace("__ARRAY_NAME__", arrayName);
                    codeContent = codeContent.Replace("__SIZE_VAR__", sizeVarName);
                }

                Clipboard.SetText(codeContent);

                ModernMessageBox.Show(this, $"main.cpp source code for '{rawName}' successfully created and copied to clipboard!", "Clipboard Copied", ModernMessageBox.IconType.Success);
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, $"Failed to create main.cpp code: {ex.Message}", "Error", ModernMessageBox.IconType.Error);
            }
        }

    }


    public class SystemFontItem
    {
        public string DisplayName { get; set; } = "";
        public System.Windows.Media.FontFamily Family { get; set; } = null!;
        public override string ToString() => DisplayName;
    }

    public class FontVariantItem
    {
        public string DisplayName { get; set; } = "";
        public System.Windows.Media.Typeface Typeface { get; set; } = null!;
        public string FilePath { get; set; } = "";
        public override string ToString() => DisplayName;
    }
}

