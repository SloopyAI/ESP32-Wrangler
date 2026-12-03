using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;

namespace ESP32_Wrangler
{
    public class PartitionBlockViewModel
    {
        public string Name { get; set; } = "";
        public string TypeAndSubType { get; set; } = "";
        public string BaseHex { get; set; } = "";
        public long SizeBytes { get; set; }
        public string SizeText { get; set; } = "";
        public string SizeFormatted { get; set; } = "";
        public double DisplayWidth { get; set; }
        public System.Windows.Media.Brush BlockBrush { get; set; } = System.Windows.Media.Brushes.Gray;
        public System.Windows.Media.Brush BorderBrush { get; set; } = System.Windows.Media.Brushes.DarkGray;
        public System.Windows.Media.Brush TextAccentBrush { get; set; } = System.Windows.Media.Brushes.White;

        // Firmware application usage indicators
        public bool HasAppUsage { get; set; }
        public double AppUsagePercent { get; set; }
        public string AppUsageText { get; set; } = "";
        public double GaugeHeight { get; set; }
        public string FirmwareTooltip { get; set; } = "";
        public System.Windows.Media.Brush GaugeFillBrush { get; set; } = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(244, 67, 54));
        public System.Windows.Media.Brush AppUsageTextBrush { get; set; } = System.Windows.Media.Brushes.White;
        public bool HasOverflow { get; set; }
    }

    public partial class MainWindow
    {
        private string _activeProjectConfiguredCsv = "";
        private string _activeProjectRootPath = "";
        private long _activeProjectConfiguredFlashBytes = 8L * 1024 * 1024; // Default to 8MB
        private string _lastCustomPartitionCsvName = "partitions_custom.csv";

        public void UpdatePartitionsProjectInfo()
        {
            string projPath = _builderProjectPath;
            if (string.IsNullOrEmpty(projPath) && _options.RecentProjects != null && _options.RecentProjects.Count > 0)
            {
                projPath = _options.RecentProjects[0];
            }

            if (string.IsNullOrEmpty(projPath) || !Directory.Exists(projPath))
            {
                if (PartitionsProjectInfoText != null)
                    PartitionsProjectInfoText.Text = "No PlatformIO project selected. Select a project in Bundle Builder or Auto Patch.";
                return;
            }

            _activeProjectRootPath = projPath;

            string iniPath = Path.Combine(projPath, "platformio.ini");
            if (!File.Exists(iniPath))
            {
                if (PartitionsProjectInfoText != null)
                    PartitionsProjectInfoText.Text = $"platformio.ini not found in: {projPath}";
                return;
            }

            string board = "Unknown";
            string flashSize = "Default (4MB)";
            string partitions = "default.csv";
            bool hasExplicitFlashSize = false;
            _activeProjectConfiguredFlashBytes = 4L * 1024 * 1024; // Reset default before reading platformio.ini

            try
            {
                var lines = File.ReadAllLines(iniPath);
                foreach (var rawLine in lines)
                {
                    string line = rawLine.Trim();
                    if (string.IsNullOrEmpty(line) || line.StartsWith(";") || line.StartsWith("#")) continue;

                    // Strip inline comments (; or #)
                    int commentIdx = line.IndexOfAny(new[] { ';', '#' });
                    if (commentIdx >= 0) line = line[..commentIdx].Trim();

                    if ((line.StartsWith("board_upload.flash_size", StringComparison.OrdinalIgnoreCase) ||
                         line.StartsWith("board_build.flash_size", StringComparison.OrdinalIgnoreCase)) && line.Contains("="))
                    {
                        var parts = line.Split('=', 2);
                        if (parts.Length > 1)
                        {
                            flashSize = parts[1].Trim();
                            string val = flashSize;
                            hasExplicitFlashSize = true;
                            if (val.StartsWith("16", StringComparison.OrdinalIgnoreCase)) _activeProjectConfiguredFlashBytes = 16L * 1024 * 1024;
                            else if (val.StartsWith("8", StringComparison.OrdinalIgnoreCase)) _activeProjectConfiguredFlashBytes = 8L * 1024 * 1024;
                            else if (val.StartsWith("4", StringComparison.OrdinalIgnoreCase)) _activeProjectConfiguredFlashBytes = 4L * 1024 * 1024;
                            else if (val.StartsWith("32", StringComparison.OrdinalIgnoreCase)) _activeProjectConfiguredFlashBytes = 32L * 1024 * 1024;
                        }
                    }
                    else if (line.StartsWith("board_build.partitions", StringComparison.OrdinalIgnoreCase) && line.Contains("="))
                    {
                        var parts = line.Split('=', 2);
                        if (parts.Length > 1) partitions = Path.GetFileName(parts[1].Trim());
                    }
                    else if (line.StartsWith("board", StringComparison.OrdinalIgnoreCase) && !line.StartsWith("board_", StringComparison.OrdinalIgnoreCase) && line.Contains("="))
                    {
                        var parts = line.Split('=', 2);
                        if (parts.Length > 1) board = parts[1].Trim();
                    }
                }
            }
            catch { }

            _activeProjectConfiguredCsv = partitions;

            // If platformio.ini omitted board_upload.flash_size, infer flash size from the partition CSV profile
            if (!hasExplicitFlashSize)
            {
                var stdMatch = StandardPartitions.FirstOrDefault(p => p.FileName.Equals(partitions, StringComparison.OrdinalIgnoreCase));
                if (stdMatch != null)
                {
                    _activeProjectConfiguredFlashBytes = (long)stdMatch.FlashSizeMb * 1024L * 1024L;
                    flashSize = $"Default ({stdMatch.FlashSizeMb}MB)";
                }
                else
                {
                    var customMatch = InspectCustomPartitionCsv(projPath, partitions, 4);
                    _activeProjectConfiguredFlashBytes = (long)customMatch.FlashSizeMb * 1024L * 1024L;
                    flashSize = $"Default ({customMatch.FlashSizeMb}MB)";
                }
            }

            string folderName = Path.GetFileName(projPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

            if (PartitionsProjectInfoText != null)
            {
                PartitionsProjectInfoText.Text = $"Board:  {board}    |    Flash Size:  {flashSize}    |    Partitions:  {partitions}    ({folderName})";
            }

            // Check if current partitions file is custom vs standard PlatformIO CSV
            if (PartitionsCustomNoticePanel != null)
            {
                bool isStandard = StandardPartitions.Any(p => p.FileName.Equals(partitions, StringComparison.OrdinalIgnoreCase));
                PartitionsCustomNoticePanel.Visibility = isStandard ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
            }

            UpdatePartitionsBoardInfo(resetToProjectCsv: true);
        }

        public record PartitionProfile(string FileName, int FlashSizeMb, string Description, bool SupportsOta, bool HasSeparatorAbove);

        public static readonly List<PartitionProfile> StandardPartitions = new()
        {
            // 4MB Profiles
            new("default.csv", 4, "Default (1.25MB App0, 1.25MB App1, 1.4MB SPIFFS/LFS)", true, default),
            new("default_ffat.csv", 4, "Default FFat (1.25MB App0, 1.25MB App1, 1.4MB FFat)", true, default),
            new("huge_app.csv", 4, "Huge App (3.1MB App, No OTA, 896KB SPIFFS/LFS)", false, default),
            new("min_spiffs.csv", 4, "Min SPIFFS (1.9MB App0, 1.9MB App1, 190KB SPIFFS/LFS)", true, default),
            new("minimal.csv", 4, "Minimal (1.3MB App, No OTA, No FS)", false, default),
            new("no_ota.csv", 4, "No OTA (2MB App, 2MB SPIFFS/LFS)", false, default),
            new("noota_3g.csv", 4, "No OTA 3G (3MB App, 1MB SPIFFS/LFS)", false, default),
            new("noota_3gffat.csv", 4, "No OTA 3G FFat (3MB App, 1MB FFat)", false, default),
            new("noota_ffat.csv", 4, "No OTA FFat (2MB App, 2MB FFat)", false, default),

            // 8MB Profiles
            new("default_8MB.csv", 8, "Default 8MB (3.3MB App0, 3.3MB App1, 1MB LFS)", true, default),
            new("default_ffat_8MB.csv", 8, "Default FFat 8MB (3.3MB App0, 3.3MB App1, 1MB FFat)", true, default),
            new("large_spiffs_8MB.csv", 8, "Large SPIFFS 8MB (1.8MB App0, 1.8MB App1, 4.3MB LFS)", true, default),
            new("large_ffat_8MB.csv", 8, "Large FFat 8MB (1.8MB App0, 1.8MB App1, 4.3MB FFat)", true, default),
            new("max_app_8MB.csv", 8, "Max App 8MB (6.5MB App, No OTA, 1.2MB LFS)", false, default),

            // 16MB Profiles
            new("default_16MB.csv", 16, "Default 16MB (6.5MB App0, 6.5MB App1, 2.5MB LFS)", true, default),
            new("large_spiffs_16MB.csv", 16, "Large SPIFFS 16MB (4.5MB App0, 4.5MB App1, 6.7MB LFS)", true, default),
            new("ffat.csv", 16, "FFat 16MB (4.5MB App0, 4.5MB App1, 6.7MB FFat)", true, default),
            new("app3M_fat9M_16MB.csv", 16, "Dual App 16MB (3MB Apps, 9.4MB FAT)", true, default)
        };

        private static readonly System.Windows.Media.SolidColorBrush s_infoYellowBrush = new((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#FFCC00"));
        private static readonly System.Windows.Media.SolidColorBrush s_textMutedBrush = new((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#888888"));

        public void UpdatePartitionsBoardInfo(bool resetToProjectCsv = false)
        {
            if (PartitionsBoardInfoText == null) return;

            string ip = _connectionService.ActiveIp;
            var chip = _connectionService.CurrentChipInfo;

            PartitionsBoardInfoText.Foreground = s_infoYellowBrush;

            if (string.IsNullOrEmpty(ip) || chip == null || string.IsNullOrEmpty(chip.Model))
            {
                PartitionsBoardInfoText.Text = "Board not connected";

                // Keep selector fully enabled using platformio.ini flash size
                if (PartitionsSelectorBorder != null) PartitionsSelectorBorder.Opacity = 1.0;
                if (PartitionsCsvComboBox != null) PartitionsCsvComboBox.IsEnabled = true;

                int iniMb = (int)(_activeProjectConfiguredFlashBytes / (1024 * 1024));
                if (PartitionsRealFlashStatusText != null)
                {
                    PartitionsRealFlashStatusText.Text = $"Offline Mode (platformio.ini: {iniMb} MB) — Showing partition tables ≤ {iniMb} MB:";
                    PartitionsRealFlashStatusText.Foreground = s_infoYellowBrush;
                }

                PopulateCompatiblePartitions(_activeProjectConfiguredFlashBytes, resetToProjectCsv: resetToProjectCsv);
                return;
            }

            long effectiveFlashBytes = chip.FlashSizeBytes > 0 ? chip.FlashSizeBytes : _activeProjectConfiguredFlashBytes;
            string flashStr = chip.FlashSizeBytes > 0 ? chip.FlashSizeString : $"{(int)(effectiveFlashBytes / (1024 * 1024))} MB (from .ini)";
            PartitionsBoardInfoText.Text = $"Board:  {chip.Model}    |    Flash Size:  {flashStr}    |    IP:  {ip}";

            // Enable selector and populate compatible CSVs (CSV flash <= Board flash)
            if (PartitionsSelectorBorder != null) PartitionsSelectorBorder.Opacity = 1.0;
            if (PartitionsCsvComboBox != null)
            {
                PartitionsCsvComboBox.IsEnabled = true;
                PopulateCompatiblePartitions(effectiveFlashBytes, resetToProjectCsv: resetToProjectCsv);
            }
        }

        private void PopulateCompatiblePartitions(long flashSizeBytes, string? forceSelectFileName = null, bool resetToProjectCsv = false)
        {
            if (PartitionsCsvComboBox == null) return;

            int flashMb = (int)(flashSizeBytes / (1024 * 1024));
            if (flashMb <= 0) flashMb = (int)(_activeProjectConfiguredFlashBytes / (1024 * 1024));
            if (flashMb <= 0) flashMb = 4; // fallback

            if (PartitionsRealFlashStatusText != null)
            {
                PartitionsRealFlashStatusText.Text = $"Hardware Flash Capacity: {flashMb} MB ({flashSizeBytes:N0} bytes) — Showing partition tables ≤ {flashMb} MB:";
                PartitionsRealFlashStatusText.Foreground = s_infoYellowBrush;
            }

            var previousSelection = forceSelectFileName ?? (PartitionsCsvComboBox.SelectedItem as PartitionProfile)?.FileName;

            // Start with standard profiles that fit onto this flash chip, PLUS always include the project's configured CSV from platformio.ini
            var rawCompatible = StandardPartitions
                .Where(p => p.FlashSizeMb <= flashMb || p.FileName.Equals(_activeProjectConfiguredCsv, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.FlashSizeMb)
                .ThenBy(p => p.FileName)
                .ToList();

            // Collect all custom CSVs in the active project directory
            var customProfiles = new List<PartitionProfile>();
            if (!string.IsNullOrEmpty(_activeProjectRootPath) && Directory.Exists(_activeProjectRootPath))
            {
                try
                {
                    var projectCsvs = Directory.GetFiles(_activeProjectRootPath, "*.csv", SearchOption.TopDirectoryOnly);
                    foreach (var csvFile in projectCsvs)
                    {
                        string fn = Path.GetFileName(csvFile);
                        if (!StandardPartitions.Any(p => p.FileName.Equals(fn, StringComparison.OrdinalIgnoreCase)))
                        {
                            var cp = InspectCustomPartitionCsv(_activeProjectRootPath, fn, flashMb);
                            customProfiles.Add(cp);
                        }
                    }
                }
                catch { }
            }

            var compatible = new List<PartitionProfile>();

            // Insert all custom partitions at the very top
            foreach (var cp in customProfiles)
            {
                compatible.Add(cp with { HasSeparatorAbove = false });
            }

            int prevSize = customProfiles.Count > 0 ? customProfiles[0].FlashSizeMb : -1;
            foreach (var p in rawCompatible)
            {
                bool hasSep = (prevSize != -1 && p.FlashSizeMb != prevSize);
                compatible.Add(p with { HasSeparatorAbove = hasSep });
                prevSize = p.FlashSizeMb;
            }

            PartitionsCsvComboBox.ItemsSource = compatible;

            // Priority 1: Force select requested file (e.g. newly created custom CSV)
            // Priority 2: When resetting to project (or if no manual selection should override), match configured CSV from platformio.ini
            // Priority 3: Re-select previous user selection (only during background board refresh while user is previewing)
            // Priority 4: Match configured CSV from platformio.ini
            // Priority 5: Fall back to first in list
            PartitionProfile? toSelect = null;
            if (!string.IsNullOrEmpty(forceSelectFileName))
            {
                toSelect = compatible.FirstOrDefault(p => p.FileName.Equals(forceSelectFileName, StringComparison.OrdinalIgnoreCase));
            }
            if (toSelect == null && resetToProjectCsv && !string.IsNullOrEmpty(_activeProjectConfiguredCsv))
            {
                toSelect = compatible.FirstOrDefault(p => p.FileName.Equals(_activeProjectConfiguredCsv, StringComparison.OrdinalIgnoreCase));
            }
            if (toSelect == null && !resetToProjectCsv && !string.IsNullOrEmpty(previousSelection))
            {
                toSelect = compatible.FirstOrDefault(p => p.FileName.Equals(previousSelection, StringComparison.OrdinalIgnoreCase));
            }
            if (toSelect == null && !string.IsNullOrEmpty(_activeProjectConfiguredCsv))
            {
                toSelect = compatible.FirstOrDefault(p => p.FileName.Equals(_activeProjectConfiguredCsv, StringComparison.OrdinalIgnoreCase));
            }
            if (toSelect == null)
            {
                toSelect = compatible.FirstOrDefault();
            }

            PartitionsCsvComboBox.SelectedItem = toSelect;
            UpdatePartitionFeedback(toSelect);
            RenderPartitionMemoryMap(toSelect);
        }

        private PartitionProfile InspectCustomPartitionCsv(string projectRoot, string csvFileName, int fallbackMb)
        {
            string csvPath = Path.Combine(projectRoot, csvFileName);
            bool supportsOta = false;
            int maxMb = fallbackMb;
            long maxByte = 0;

            if (File.Exists(csvPath))
            {
                try
                {
                    int otaCount = 0;
                    var lines = File.ReadAllLines(csvPath);
                    foreach (var rawLine in lines)
                    {
                        string line = rawLine.Trim();
                        if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;
                        var parts = line.Split(',').Select(p => p.Trim()).ToArray();
                        if (parts.Length >= 5)
                        {
                            if (parts[2].Contains("ota_", StringComparison.OrdinalIgnoreCase)) otaCount++;

                            long offset = ParseSizeOrHex(parts[3]);
                            long size = ParseSizeOrHex(parts[4]);
                            if (offset + size > maxByte) maxByte = offset + size;
                        }
                    }
                    supportsOta = (otaCount >= 2);
                    if (maxByte > 0)
                    {
                        double calculatedMb = maxByte / (1024.0 * 1024.0);
                        if (calculatedMb > 8) maxMb = 16;
                        else if (calculatedMb > 4) maxMb = 8;
                        else maxMb = 4;
                    }
                }
                catch { }
            }

            return new PartitionProfile(csvFileName, maxMb, $"[Project Custom] {(supportsOta ? "Dual OTA" : "No OTA")}", supportsOta, default);
        }

        private static long ParseSizeOrHex(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return 0;
            s = s.Trim();
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                if (long.TryParse(s[2..], System.Globalization.NumberStyles.HexNumber, null, out long hexVal)) return hexVal;
            }
            if (long.TryParse(s, out long val)) return val;
            return 0;
        }

        private void PartitionsCsvComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (PartitionsCsvComboBox.SelectedItem is PartitionProfile profile)
            {
                UpdatePartitionFeedback(profile);
                RenderPartitionMemoryMap(profile);
            }
        }

        private static readonly System.Windows.Media.SolidColorBrush s_ledRed = new((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#FF2222"));
        private static readonly System.Windows.Media.SolidColorBrush s_ledYellow = new((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#FFEB3B")); // True saturated bright LED yellow
        private static readonly System.Windows.Media.SolidColorBrush s_ledGreen = new((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#00E676"));

        private void UpdatePartitionFeedback(PartitionProfile? profile)
        {
            if (PartitionsFeedbackPanel == null || PartitionsStatusLed1 == null || PartitionsFeedbackText1 == null) return;

            if (profile == null)
            {
                PartitionsFeedbackPanel.Visibility = System.Windows.Visibility.Collapsed;
                return;
            }

            PartitionsFeedbackPanel.Visibility = System.Windows.Visibility.Visible;

            var chip = _connectionService.CurrentChipInfo;
            int actualFlashMb = (chip != null && chip.FlashSizeBytes > 0) ? (int)(chip.FlashSizeBytes / (1024 * 1024)) : 0;

            // --- LINE 1: Primary Status (Error / Warning / Valid) ---
            if (actualFlashMb > 0 && profile.FlashSizeMb > actualFlashMb)
            {
                PartitionsStatusLed1.Fill = s_ledRed;
                PartitionsFeedbackText1.Foreground = s_ledRed;
                PartitionsFeedbackText1.Text = $"Error: Board does not have enough flash for this partition option ({profile.FlashSizeMb}MB required, board has {actualFlashMb}MB).";
            }
            else if (!profile.SupportsOta)
            {
                PartitionsStatusLed1.Fill = s_ledYellow;
                PartitionsFeedbackText1.Foreground = s_ledYellow;
                PartitionsFeedbackText1.Text = "Warning: This is a valid option, but Wrangler won't be able to do 'Over The Air' updates (No secondary OTA partition slot).";
            }
            else
            {
                PartitionsStatusLed1.Fill = s_ledGreen;
                PartitionsFeedbackText1.Foreground = s_ledGreen;
                PartitionsFeedbackText1.Text = "This is a valid selection (Supports OTA updates).";
            }

            // --- LINE 2: Secondary Warning (Underutilized Flash) ---
            if (actualFlashMb > 0 && profile.FlashSizeMb < actualFlashMb)
            {
                if (PartitionsFeedbackLine2 != null && PartitionsStatusLed2 != null && PartitionsFeedbackText2 != null)
                {
                    PartitionsFeedbackLine2.Visibility = System.Windows.Visibility.Visible;
                    PartitionsStatusLed2.Fill = s_ledYellow;
                    PartitionsFeedbackText2.Foreground = s_ledYellow;
                    PartitionsFeedbackText2.Text = $"Note: The board has {actualFlashMb} MB flash; {actualFlashMb - profile.FlashSizeMb} MB of flash is unallocated and unused with this {profile.FlashSizeMb} MB config.";
                }
            }
            else
            {
                if (PartitionsFeedbackLine2 != null) PartitionsFeedbackLine2.Visibility = System.Windows.Visibility.Collapsed;
            }
        }

        private void RenderPartitionMemoryMap(PartitionProfile? profile)
        {
            if (PartitionsMapBorder == null || PartitionsBarItemsControl == null) return;

            if (profile == null)
            {
                PartitionsMapBorder.Visibility = System.Windows.Visibility.Collapsed;
                return;
            }

            // Locate CSV file: custom in project root vs standard in PlatformIO package
            string? csvPath = null;
            if (!string.IsNullOrEmpty(_activeProjectRootPath))
            {
                string localPath = Path.Combine(_activeProjectRootPath, profile.FileName);
                if (File.Exists(localPath)) csvPath = localPath;
            }

            if (csvPath == null)
            {
                string pioPartFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), 
                    ".platformio", "packages", "framework-arduinoespressif32", "tools", "partitions");
                string stdPath = Path.Combine(pioPartFolder, profile.FileName);
                if (File.Exists(stdPath)) csvPath = stdPath;
            }

            if (csvPath == null || !File.Exists(csvPath))
            {
                PartitionsMapBorder.Visibility = System.Windows.Visibility.Collapsed;
                return;
            }

            var blocks = new List<PartitionBlockViewModel>();
            long totalUsedBytes = 0;

            try
            {
                var lines = File.ReadAllLines(csvPath);
                foreach (var rawLine in lines)
                {
                    string line = rawLine.Trim();
                    if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;

                    var parts = line.Split(',').Select(p => p.Trim()).ToArray();
                    if (parts.Length < 5) continue;

                    string name = parts[0];
                    string type = parts[1];
                    string subType = parts[2];
                    long offset = ParseSizeOrHex(parts[3]);
                    long size = ParseSizeOrHex(parts[4]);

                    if (offset + size > totalUsedBytes) totalUsedBytes = offset + size;

                    var vm = CreatePartitionBlock(name, type, subType, offset, size);
                    blocks.Add(vm);
                }
            }
            catch { }

            if (blocks.Count == 0)
            {
                PartitionsMapBorder.Visibility = System.Windows.Visibility.Collapsed;
                return;
            }

            // Check if there is trailing unallocated flash space compared to table flash size or board flash
            long targetFlashBytes = (long)profile.FlashSizeMb * 1024L * 1024L;
            if (targetFlashBytes > totalUsedBytes)
            {
                long unallocated = targetFlashBytes - totalUsedBytes;
                blocks.Add(new PartitionBlockViewModel
                {
                    Name = "unused",
                    TypeAndSubType = "unallocated",
                    BaseHex = $"0x{totalUsedBytes:X}",
                    SizeBytes = unallocated,
                    SizeText = FormatMemorySize(unallocated),
                    SizeFormatted = $"{FormatMemorySize(unallocated)} ({unallocated:N0} bytes)",
                    DisplayWidth = 85,
                    BlockBrush = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#1E1E24")),
                    BorderBrush = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#444455")),
                    TextAccentBrush = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#888888"))
                });
            }

            // Apply readable non-linear width scaling:
            // Ensure minimum readable width of 75px for tiny partitions (nvs, otadata), while scaling larger partitions proportionally
            double totalWidthBudget = 820.0;
            double minWidth = 75.0;
            double allocatedMin = blocks.Count * minWidth;
            double remainingBudget = Math.Max(0, totalWidthBudget - allocatedMin);

            double sumLargeBytes = blocks.Where(b => b.SizeBytes > 256 * 1024).Sum(b => b.SizeBytes);

            foreach (var b in blocks)
            {
                double baseMin = (b.Name.StartsWith("app", StringComparison.OrdinalIgnoreCase) || b.Name.Equals("factory", StringComparison.OrdinalIgnoreCase)) ? 80.0 : 75.0;
                if (sumLargeBytes > 0 && b.SizeBytes > 256 * 1024)
                {
                    double prop = (double)b.SizeBytes / sumLargeBytes;
                    b.DisplayWidth = Math.Round(baseMin + (prop * remainingBudget));
                }
                else
                {
                    b.DisplayWidth = baseMin;
                }
            }

            // Inspect compiled firmware binary in project .pio/build output
            TryApplyFirmwareAppUsage(blocks);

            // Done
            PartitionsBarItemsControl.ItemsSource = blocks;
            PartitionsMapBorder.Visibility = System.Windows.Visibility.Visible;
        }

        private void TryApplyFirmwareAppUsage(List<PartitionBlockViewModel> blocks)
        {
            if (string.IsNullOrEmpty(_activeProjectRootPath) || !Directory.Exists(_activeProjectRootPath)) return;

            string buildDir = Path.Combine(_activeProjectRootPath, ".pio", "build");
            if (!Directory.Exists(buildDir)) return;

            try
            {
                var binFiles = Directory.GetFiles(buildDir, "firmware.bin", SearchOption.AllDirectories);
                if (binFiles.Length == 0) return;

                // Pick the most recently compiled firmware.bin
                var newestBin = binFiles.Select(f => new FileInfo(f)).OrderByDescending(f => f.LastWriteTime).FirstOrDefault();
                if (newestBin == null || !newestBin.Exists || newestBin.Length == 0) return;

                long fwBytes = newestBin.Length;
                string fwFormatted = FormatMemorySize(fwBytes);

                foreach (var b in blocks)
                {
                    string sub = b.TypeAndSubType.ToLowerInvariant();
                    string name = b.Name.ToLowerInvariant();
                    bool isAppSlot = sub.StartsWith("app") || sub.Contains("ota_") || name.StartsWith("app") || name == "factory";

                    if (isAppSlot && b.SizeBytes > 0)
                    {
                        double percent = ((double)fwBytes / b.SizeBytes) * 100.0;
                        b.HasAppUsage = true;
                        b.AppUsagePercent = percent;
                        b.AppUsageText = $"{Math.Round(percent)}%";

                        // Gauge track max height inside the 80px border is 74px (accounting for 3px margins top/bottom)
                        double visualPercent = Math.Min(100.0, Math.Max(3.0, percent));
                        b.GaugeHeight = Math.Round((visualPercent / 100.0) * 74.0);

                        if (percent >= 100.0)
                        {
                            b.HasOverflow = true;
                            b.GaugeFillBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 23, 68)); // High-intensity crimson
                            b.AppUsageTextBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 34, 34)); // Warning Red
                            b.FirmwareTooltip = $"\n⚠️ OVERFLOW: firmware.bin ({fwFormatted}, {fwBytes:N0} bytes) EXCEEDS slot by {FormatMemorySize(fwBytes - b.SizeBytes)}!\nCompiled: {newestBin.LastWriteTime:g}";
                        }
                        else
                        {
                            b.HasOverflow = false;
                            b.GaugeFillBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(244, 67, 54)); // Bright red
                            b.AppUsageTextBrush = System.Windows.Media.Brushes.White;
                            b.FirmwareTooltip = $"\nFirmware Used: {fwFormatted} ({fwBytes:N0} bytes) — {percent:0.#}%\nCompiled: {newestBin.LastWriteTime:g}";
                        }
                    }
                }
            }
            catch { }
        }

        private PartitionBlockViewModel CreatePartitionBlock(string name, string type, string subType, long offset, long size)
        {
            string nameLower = name.ToLowerInvariant();
            string subLower = subType.ToLowerInvariant();

            string displayName = name;
            if (nameLower == "spiffs")
            {
                displayName = "spiffs/littleFS";
            }

            // Color palette by functional role
            string bgHex, borderHex, accentHex;

            if (nameLower.StartsWith("app") || subLower.Contains("ota_") || nameLower == "factory")
            {
                // App firmware slots: Deep Tech Blue / Cyan
                bgHex = "#0D47A1";
                borderHex = "#00E5FF";
                accentHex = "#80D8FF";
            }
            else if (nameLower.Contains("spiffs") || nameLower.Contains("littlefs") || subLower.Contains("spiffs") || subLower.Contains("fat"))
            {
                // Filesystem / Storage: Purple / Violet
                bgHex = "#4A148C";
                borderHex = "#BA68C8";
                accentHex = "#E1BEE7";
            }
            else if (nameLower == "nvs" || nameLower == "otadata")
            {
                // System Metadata / NVRAM: Slate / Teal
                bgHex = "#263238";
                borderHex = "#78909C";
                accentHex = "#CFD8DC";
            }
            else if (nameLower.Contains("coredump"))
            {
                // Crash logging: Dark Red / Crimson
                bgHex = "#3E2723";
                borderHex = "#FF8A80";
                accentHex = "#FFCDD2";
            }
            else
            {
                // Other / Custom: Amber
                bgHex = "#3E2723";
                borderHex = "#FFB74D";
                accentHex = "#FFE0B2";
            }

            return new PartitionBlockViewModel
            {
                Name = displayName,
                TypeAndSubType = $"{type} / {subType}",
                BaseHex = $"0x{offset:X}",
                SizeBytes = size,
                SizeText = FormatMemorySize(size),
                SizeFormatted = $"{FormatMemorySize(size)} ({size:N0} bytes)",
                BlockBrush = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(bgHex)),
                BorderBrush = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(borderHex)),
                TextAccentBrush = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(accentHex))
            };
        }

        private static string FormatMemorySize(long bytes)
        {
            if (bytes >= 1024 * 1024)
            {
                double mb = bytes / (1024.0 * 1024.0);
                return (mb == (int)mb) ? $"{mb:0} MB" : $"{mb:0.##} MB";
            }
            if (bytes >= 1024)
            {
                double kb = bytes / 1024.0;
                return (kb == (int)kb) ? $"{kb:0} KB" : $"{kb:0.#} KB";
            }
            return $"{bytes} B";
        }

        private void UpdatePartitionsIniBtn_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            if (PartitionsCsvComboBox.SelectedItem is not PartitionProfile selectedProfile)
            {
                ModernMessageBox.Show(this, "Please select a partition CSV file first.", "No Partition Selected", ModernMessageBox.IconType.Question);
                return;
            }

            if (string.IsNullOrEmpty(_activeProjectRootPath) || !Directory.Exists(_activeProjectRootPath))
            {
                ModernMessageBox.Show(this, "No active PlatformIO project is currently loaded.", "Missing Project", ModernMessageBox.IconType.Question);
                return;
            }

            string iniPath = Path.Combine(_activeProjectRootPath, "platformio.ini");
            if (!File.Exists(iniPath))
            {
                ModernMessageBox.Show(this, $"platformio.ini not found in:\n{_activeProjectRootPath}", "File Not Found", ModernMessageBox.IconType.Error);
                return;
            }

            string targetCsv = selectedProfile.FileName;
            string targetFlashSize = $"{selectedProfile.FlashSizeMb}MB";
            string projectName = Path.GetFileName(_activeProjectRootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

            bool confirm = ModernMessageBox.ShowConfirm(this,
                $"Are you sure you want to update platformio.ini for '{projectName}' to use:\n\nboard_upload.flash_size = {targetFlashSize}\nboard_build.partitions = {targetCsv}",
                "Confirm Partition Scheme Update");

            if (!confirm) return;

            try
            {
                var lines = File.ReadAllLines(iniPath).ToList();
                bool foundPartitions = false;
                bool foundFlashSize = false;

                for (int i = 0; i < lines.Count; i++)
                {
                    string trimmed = lines[i].Trim();
                    if (trimmed.StartsWith("board_build.partitions", StringComparison.OrdinalIgnoreCase) && trimmed.Contains("="))
                    {
                        lines[i] = $"board_build.partitions = {targetCsv}";
                        foundPartitions = true;
                    }
                    else if (trimmed.StartsWith("board_upload.flash_size", StringComparison.OrdinalIgnoreCase) && trimmed.Contains("="))
                    {
                        lines[i] = $"board_upload.flash_size = {targetFlashSize}";
                        foundFlashSize = true;
                    }
                }

                if (!foundFlashSize)
                {
                    int insertIndex = lines.FindIndex(l => l.Trim().StartsWith("[env", StringComparison.OrdinalIgnoreCase));
                    if (insertIndex >= 0)
                    {
                        lines.Insert(insertIndex + 1, $"board_upload.flash_size = {targetFlashSize}");
                    }
                    else
                    {
                        lines.Add($"board_upload.flash_size = {targetFlashSize}");
                    }
                }

                if (!foundPartitions)
                {
                    int insertIndex = lines.FindIndex(l => l.Trim().StartsWith("board_upload.flash_size", StringComparison.OrdinalIgnoreCase));
                    if (insertIndex < 0)
                        insertIndex = lines.FindIndex(l => l.Trim().StartsWith("[env", StringComparison.OrdinalIgnoreCase));

                    if (insertIndex >= 0)
                    {
                        lines.Insert(insertIndex + 1, $"board_build.partitions = {targetCsv}");
                    }
                    else
                    {
                        lines.Add($"board_build.partitions = {targetCsv}");
                    }
                }

                File.WriteAllLines(iniPath, lines);

                // Refresh top display
                UpdatePartitionsProjectInfo();

                ModernMessageBox.Show(this,
                    $"platformio.ini was successfully updated!\n\nboard_upload.flash_size = {targetFlashSize}\nboard_build.partitions = {targetCsv}",
                    "Partition & Flash Size Updated",
                    ModernMessageBox.IconType.Success);
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, $"Failed to update platformio.ini:\n{ex.Message}", "Error Updating File", ModernMessageBox.IconType.Error);
            }
        }

        private void MakeCustomMapBtn_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_activeProjectRootPath) || !Directory.Exists(_activeProjectRootPath))
            {
                ModernMessageBox.Show(this, "Please select an active PlatformIO project first.", "No Project Selected", ModernMessageBox.IconType.Question);
                return;
            }

            // Determine true flash size:
            // 1. If connected, use the real hardware flash size reported by the ESP32 chip
            // 2. If not connected, use the flash size configured in platformio.ini
            long targetFlashBytes = 0;
            if (_connectionService.CurrentChipInfo != null && _connectionService.CurrentChipInfo.FlashSizeBytes > 0)
            {
                targetFlashBytes = _connectionService.CurrentChipInfo.FlashSizeBytes;
            }
            else
            {
                targetFlashBytes = _activeProjectConfiguredFlashBytes > 0 ? _activeProjectConfiguredFlashBytes : 8L * 1024 * 1024;
            }

            // Determine currently selected CSV filename and its source path
            string? currentSelFileName = (PartitionsCsvComboBox?.SelectedItem as PartitionProfile)?.FileName;
            string? sourceCsvPath = null;

            if (!string.IsNullOrEmpty(currentSelFileName))
            {
                // Check if it's a project custom CSV
                string localPath = Path.Combine(_activeProjectRootPath, currentSelFileName);
                if (File.Exists(localPath))
                {
                    sourceCsvPath = localPath;
                }
                else
                {
                    // Check if it's a standard PlatformIO CSV
                    string pioPartFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), 
                        ".platformio", "packages", "framework-arduinoespressif32", "tools", "partitions");
                    string stdPath = Path.Combine(pioPartFolder, currentSelFileName);
                    if (File.Exists(stdPath)) sourceCsvPath = stdPath;
                }
            }

            // If user has a custom partition selected, keep that filename.
            // If user has a standard partition selected, give a clean custom name based on it.
            string initialName = _lastCustomPartitionCsvName;
            if (!string.IsNullOrEmpty(currentSelFileName))
            {
                bool isStandard = StandardPartitions.Any(p => p.FileName.Equals(currentSelFileName, StringComparison.OrdinalIgnoreCase));
                if (!isStandard)
                {
                    initialName = currentSelFileName;
                }
                else
                {
                    string stem = Path.GetFileNameWithoutExtension(currentSelFileName);
                    initialName = $"{stem}_custom.csv";
                }
            }

            var dlg = new CustomPartitionDialog(targetFlashBytes, _activeProjectRootPath, this, initialName, 
                isHardwareDetected: (_connectionService.CurrentChipInfo?.FlashSizeBytes > 0),
                sourceCsvPath: sourceCsvPath);
            bool? result = dlg.ShowDialog();

            if (result == true && !string.IsNullOrEmpty(dlg.CreatedCsvFileName))
            {
                _lastCustomPartitionCsvName = dlg.CreatedCsvFileName;

                // Refresh list of available partitions and silently force-select the newly created custom CSV
                PopulateCompatiblePartitions(targetFlashBytes, forceSelectFileName: dlg.CreatedCsvFileName);
            }
        }
    }
}
