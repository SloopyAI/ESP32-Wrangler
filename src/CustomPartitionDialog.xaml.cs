using System;
using System.IO;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace ESP32_Wrangler
{
    public partial class CustomPartitionDialog : Window
    {
        private readonly long _totalFlashBytes;
        private readonly string _projectRootPath;

        public string CreatedCsvFileName { get; private set; } = "";

        // Fixed offsets
        private const long NvsOffset = 0x9000;
        private const long NvsSize = 0x5000;      // 20 KB
        private const long OtaDataOffset = 0xE000;
        private const long OtaDataSize = 0x2000;  // 8 KB
        private const long App0Offset = 0x10000;  // 64 KB
        private const long CoredumpSize = 0x10000;// 64 KB

        private bool _isUpdatingUi = false;

        public CustomPartitionDialog(long targetFlashBytes, string projectRootPath, Window owner, string initialFileName = "partitions_custom.csv", bool isHardwareDetected = false, string? sourceCsvPath = null)
        {
            InitializeComponent();
            this.Owner = owner;

            _totalFlashBytes = targetFlashBytes > 0 ? targetFlashBytes : 8L * 1024 * 1024;
            _projectRootPath = projectRootPath;

            if (!string.IsNullOrEmpty(initialFileName))
            {
                TxtCsvFileName.Text = initialFileName;
            }

            string sourceTag = isHardwareDetected ? "Detected from ESP32" : "From platformio.ini";
            TxtTargetFlashInfo.Text = $"Target Flash Capacity: {FormatMb(_totalFlashBytes)} ({sourceTag})";
            TxtTotalFlash.Text = $"Total: {FormatMb(_totalFlashBytes)}";

            // Prevent event loops during initial field population
            _isUpdatingUi = true;

            bool parsedSource = false;
            if (!string.IsNullOrEmpty(sourceCsvPath) && File.Exists(sourceCsvPath))
            {
                parsedSource = TryLoadFromSourceCsv(sourceCsvPath);
            }

            if (!parsedSource)
            {
                // Fallback default app size ~ 2.5 MB (0x280000) for 8MB, or proportional
                long defaultApp = Math.Min(0x280000, (_totalFlashBytes / 3) & ~0xFFFFL);
                if (defaultApp < 0x100000) defaultApp = 0x140000; // 1.25 MB min default

                TxtAppSize.Text = $"0x{defaultApp:X}";
                ChkDualOta.IsChecked = true;
                ChkCoredump.IsChecked = false;
                RadSpiffs.IsChecked = true;
            }

            _isUpdatingUi = false;

            // Hook up event handlers after controls are safely populated
            ChkDualOta.Checked += (s, e) => Recalculate();
            ChkDualOta.Unchecked += (s, e) => Recalculate();
            ChkCoredump.Checked += (s, e) => Recalculate();
            ChkCoredump.Unchecked += (s, e) => Recalculate();
            RadSpiffs.Checked += (s, e) => Recalculate();
            RadFfat.Checked += (s, e) => Recalculate();
            TxtAppSize.TextChanged += InputFields_Changed;
            TxtDataSize.TextChanged += InputFields_Changed;

            // If we did not parse a custom source, do initial fill remaining
            if (!parsedSource)
            {
                Recalculate();
                DoFillRemaining();
            }
            else
            {
                Recalculate();
            }
        }

        private bool TryLoadFromSourceCsv(string csvPath)
        {
            try
            {
                var lines = File.ReadAllLines(csvPath);
                long appSize = 0;
                int appCount = 0;
                long dataSize = 0;
                bool isFfat = false;
                bool hasCoredump = false;

                foreach (var rawLine in lines)
                {
                    string line = rawLine.Trim();
                    if (string.IsNullOrEmpty(line) || line.StartsWith("#") || line.StartsWith(";")) continue;

                    var parts = line.Split(',').Select(p => p.Trim()).ToArray();
                    if (parts.Length < 5) continue;

                    string name = parts[0].ToLowerInvariant();
                    string type = parts[1].ToLowerInvariant();
                    string subtype = parts[2].ToLowerInvariant();
                    long size = ParseSizeOrHex(parts[4]);

                    if (type == "app" || subtype.StartsWith("ota_") || subtype == "factory")
                    {
                        appCount++;
                        if (appSize == 0 && size > 0)
                        {
                            appSize = size;
                        }
                    }
                    else if (type == "data")
                    {
                        if (subtype == "coredump" || name == "coredump")
                        {
                            hasCoredump = true;
                        }
                        else if (subtype == "spiffs" || subtype == "fat" || name == "spiffs" || name == "littlefs" || name == "ffat" || name == "fatfs")
                        {
                            dataSize = size;
                            if (subtype == "fat" || name.Contains("fat"))
                            {
                                isFfat = true;
                            }
                        }
                    }
                }

                if (appSize > 0)
                {
                    TxtAppSize.Text = $"0x{appSize:X}";
                    ChkDualOta.IsChecked = (appCount >= 2);
                    ChkCoredump.IsChecked = hasCoredump;

                    if (isFfat) RadFfat.IsChecked = true;
                    else RadSpiffs.IsChecked = true;

                    if (dataSize > 0)
                    {
                        TxtDataSize.Text = $"0x{dataSize:X}";
                    }
                    else
                    {
                        // Calculate remainder if missing
                        long appTotal = (appCount >= 2) ? (appSize * 2) : appSize;
                        long avail = _totalFlashBytes - (App0Offset + appTotal + (hasCoredump ? CoredumpSize : 0));
                        if (avail > 0) TxtDataSize.Text = $"0x{SnapTo4K(avail):X}";
                    }

                    return true;
                }
            }
            catch { }

            return false;
        }

        private static long ParseSizeOrHex(string val)
        {
            if (string.IsNullOrWhiteSpace(val)) return 0;
            string clean = val.Trim();

            if (clean.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                if (long.TryParse(clean.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long hexVal))
                    return hexVal;
            }

            if (clean.EndsWith("M", StringComparison.OrdinalIgnoreCase))
            {
                if (double.TryParse(clean.Substring(0, clean.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double mVal))
                    return (long)(mVal * 1024 * 1024);
            }

            if (clean.EndsWith("K", StringComparison.OrdinalIgnoreCase))
            {
                if (double.TryParse(clean.Substring(0, clean.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double kVal))
                    return (long)(kVal * 1024);
            }

            if (long.TryParse(clean, NumberStyles.Integer, CultureInfo.InvariantCulture, out long decVal))
                return decVal;

            return 0;
        }

        private static string FormatMb(long bytes)
        {
            double mb = bytes / (1024.0 * 1024.0);
            return $"{mb:0.##} MB";
        }

        private static bool TryParseSize(string input, out long bytes)
        {
            bytes = 0;
            if (string.IsNullOrWhiteSpace(input)) return false;

            string clean = input.Trim();

            // Hex format (starts with 0x)
            if (clean.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                string hexPart = clean.Substring(2);
                return long.TryParse(hexPart, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bytes) && bytes > 0;
            }

            // Friendly unit suffix (MB / M / KB / K)
            if (clean.EndsWith("mb", StringComparison.OrdinalIgnoreCase))
            {
                if (double.TryParse(clean.Substring(0, clean.Length - 2).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double mb))
                {
                    bytes = (long)(mb * 1024 * 1024);
                    return bytes > 0;
                }
            }
            if (clean.EndsWith("m", StringComparison.OrdinalIgnoreCase))
            {
                if (double.TryParse(clean.Substring(0, clean.Length - 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double mb))
                {
                    bytes = (long)(mb * 1024 * 1024);
                    return bytes > 0;
                }
            }
            if (clean.EndsWith("kb", StringComparison.OrdinalIgnoreCase))
            {
                if (double.TryParse(clean.Substring(0, clean.Length - 2).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double kb))
                {
                    bytes = (long)(kb * 1024);
                    return bytes > 0;
                }
            }
            if (clean.EndsWith("k", StringComparison.OrdinalIgnoreCase))
            {
                if (double.TryParse(clean.Substring(0, clean.Length - 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double kb))
                {
                    bytes = (long)(kb * 1024);
                    return bytes > 0;
                }
            }

            // Decimal float without unit (e.g. 2.5) -> assume MB
            if (clean.Contains(".") && double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out double decMb))
            {
                bytes = (long)(decMb * 1024 * 1024);
                return bytes > 0;
            }

            // Plain integer bytes
            return long.TryParse(clean, NumberStyles.Integer, CultureInfo.InvariantCulture, out bytes) && bytes > 0;
        }

        private static long SnapTo64K(long bytes)
        {
            if (bytes <= 0) return 0x10000;
            // Round to nearest 64KB
            long rem = bytes % 0x10000;
            return rem == 0 ? bytes : bytes + (0x10000 - rem);
        }

        private static long SnapTo4K(long bytes)
        {
            if (bytes <= 0) return 0x1000;
            long rem = bytes % 0x1000;
            return rem == 0 ? bytes : bytes + (0x1000 - rem);
        }

        private void Recalculate()
        {
            if (_isUpdatingUi || ChkDualOta == null || ChkCoredump == null || TxtAppSize == null || TxtDataSize == null || TxtAppFriendlySize == null || TxtDataFriendlySize == null) return;

            bool dualOta = ChkDualOta.IsChecked == true;
            bool includeCoredump = ChkCoredump.IsChecked == true;

            bool appValid = TryParseSize(TxtAppSize.Text, out long appBytes);
            bool dataValid = TryParseSize(TxtDataSize.Text, out long dataBytes);

            if (appValid)
            {
                TxtAppFriendlySize.Text = $"({FormatMb(appBytes)} / {appBytes:N0} bytes)";
            }
            else
            {
                TxtAppFriendlySize.Text = "(Invalid size)";
            }

            if (dataValid)
            {
                TxtDataFriendlySize.Text = $"({FormatMb(dataBytes)} / {dataBytes:N0} bytes)";
            }
            else
            {
                TxtDataFriendlySize.Text = "(Invalid size)";
            }

            if (!appValid || !dataValid)
            {
                SetStatus(false, "Please enter valid numeric sizes (e.g. 0x200000 or 2.5MB).");
                return;
            }

            // Calculate total allocation
            // Baseline: NVS (0x5000) + OtaData (0x2000) = 0x7000 (starts at 0x9000, ends at 0x10000 -> 0x10000 occupied from 0 to App0)
            long appTotal = dualOta ? (appBytes * 2) : appBytes;
            long coredumpTotal = includeCoredump ? CoredumpSize : 0;
            long totalUsed = App0Offset + appTotal + dataBytes + coredumpTotal;
            long remaining = _totalFlashBytes - totalUsed;

            TxtAllocatedFlash.Text = $"Allocated: {FormatMb(totalUsed)}";
            TxtRemainingFlash.Text = $"Free: {FormatMb(Math.Max(0, remaining))}";

            if (totalUsed > _totalFlashBytes)
            {
                long over = totalUsed - _totalFlashBytes;
                SetStatus(false, $"Exceeds flash capacity by {FormatMb(over)} ({over:N0} bytes)!");
            }
            else if (remaining > 0x10000)
            {
                SetStatus(true, $"Configuration valid. {FormatMb(remaining)} of unallocated flash remains.", isWarning: true);
            }
            else
            {
                SetStatus(true, "Configuration valid: fits cleanly within flash memory.");
            }
        }

        private void SetStatus(bool isValid, string message, bool isWarning = false)
        {
            TxtStatusFeedback.Text = message;
            BtnCreateMap.IsEnabled = true; // Always keep button clickable so user receives helpful dialog on click

            if (!isValid)
            {
                StatusLed.Fill = new SolidColorBrush(Color.FromRgb(244, 67, 54)); // Red
                TxtStatusFeedback.Foreground = StatusLed.Fill;
            }
            else if (isWarning)
            {
                StatusLed.Fill = new SolidColorBrush(Color.FromRgb(255, 235, 59)); // Yellow
                TxtStatusFeedback.Foreground = StatusLed.Fill;
            }
            else
            {
                StatusLed.Fill = new SolidColorBrush(Color.FromRgb(76, 175, 80)); // Green
                TxtStatusFeedback.Foreground = StatusLed.Fill;
            }
        }

        private void DoFillRemaining()
        {
            bool dualOta = ChkDualOta.IsChecked == true;
            if (!TryParseSize(TxtAppSize.Text, out long appBytes))
            {
                appBytes = 0x200000;
            }

            // Ensure app size is snapped to 64K
            appBytes = SnapTo64K(appBytes);

            // Turn off coredump
            _isUpdatingUi = true;
            ChkCoredump.IsChecked = false;
            _isUpdatingUi = false;

            // Start of data
            long dataStartOffset = App0Offset + (dualOta ? (appBytes * 2) : appBytes);
            long availableForData = _totalFlashBytes - dataStartOffset;

            if (availableForData <= 0)
            {
                availableForData = 0x10000; // minimal
            }

            availableForData = SnapTo4K(availableForData);

            _isUpdatingUi = true;
            TxtAppSize.Text = $"0x{appBytes:X}";
            TxtDataSize.Text = $"0x{availableForData:X}";
            _isUpdatingUi = false;

            Recalculate();
        }

        private void BtnFillRemaining_Click(object sender, RoutedEventArgs e)
        {
            DoFillRemaining();
        }

        private void InputFields_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            Recalculate();
        }

        private void ChkDualOta_Changed(object sender, RoutedEventArgs e)
        {
            Recalculate();
        }

        private void ChkCoredump_Changed(object sender, RoutedEventArgs e)
        {
            Recalculate();
        }

        private void RadFs_Changed(object sender, RoutedEventArgs e)
        {
            // Just triggers recalculate
            Recalculate();
        }

        private void TxtAppSize_LostFocus(object sender, RoutedEventArgs e)
        {
            if (TryParseSize(TxtAppSize.Text, out long bytes))
            {
                long snapped = SnapTo64K(bytes);
                _isUpdatingUi = true;
                TxtAppSize.Text = $"0x{snapped:X}";
                _isUpdatingUi = false;
                Recalculate();
            }
        }

        private void TxtDataSize_LostFocus(object sender, RoutedEventArgs e)
        {
            if (TryParseSize(TxtDataSize.Text, out long bytes))
            {
                long snapped = SnapTo4K(bytes);
                _isUpdatingUi = true;
                TxtDataSize.Text = $"0x{snapped:X}";
                _isUpdatingUi = false;
                Recalculate();
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = false;
            this.Close();
        }

        private void BtnCreateMap_Click(object sender, RoutedEventArgs e)
        {
            string fileName = TxtCsvFileName.Text.Trim();
            if (string.IsNullOrEmpty(fileName))
            {
                ModernMessageBox.Show(this, "Please enter a valid CSV filename.", "Missing Filename", ModernMessageBox.IconType.Error);
                return;
            }

            if (!fileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
            {
                fileName += ".csv";
            }

            // Validate filename characters
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                if (fileName.Contains(c))
                {
                    ModernMessageBox.Show(this, $"The filename contains invalid characters: '{c}'", "Invalid Filename", ModernMessageBox.IconType.Error);
                    return;
                }
            }

            if (!TryParseSize(TxtAppSize.Text, out long appBytes) || !TryParseSize(TxtDataSize.Text, out long dataBytes))
            {
                ModernMessageBox.Show(this, "Please enter valid numeric sizes for App and Data partitions.", "Invalid Sizes", ModernMessageBox.IconType.Error);
                return;
            }

            appBytes = SnapTo64K(appBytes);
            dataBytes = SnapTo4K(dataBytes);

            bool dualOta = ChkDualOta.IsChecked == true;
            bool includeCoredump = ChkCoredump.IsChecked == true;
            bool isFfat = RadFfat.IsChecked == true;

            string fsName = isFfat ? "ffat" : "spiffs";
            string fsSubtype = isFfat ? "fat" : "spiffs";

            // Check total fitting
            long appTotal = dualOta ? (appBytes * 2) : appBytes;
            long coredumpTotal = includeCoredump ? CoredumpSize : 0;
            long totalUsed = App0Offset + appTotal + dataBytes + coredumpTotal;

            if (totalUsed > _totalFlashBytes)
            {
                long over = totalUsed - _totalFlashBytes;
                ModernMessageBox.Show(this,
                    $"Cannot create partition map: Partition layout exceeds flash capacity by {FormatMb(over)} ({over:N0} bytes).\n\nPlease refer to the Memory Summary feedback message to adjust your partition sizes.",
                    "Flash Capacity Exceeded",
                    ModernMessageBox.IconType.Error);
                return;
            }

            string fullPath = Path.Combine(_projectRootPath, fileName);
            if (File.Exists(fullPath))
            {
                bool overwrite = ModernMessageBox.ShowConfirm(this,
                    $"The partition file '{fileName}' already exists in:\n{_projectRootPath}\n\nDo you want to overwrite it?",
                    "Confirm Overwrite");
                if (!overwrite) return;
            }

            // Build standard CSV
            var sb = new StringBuilder();
            sb.AppendLine("# Name,   Type, SubType, Offset,   Size,     Flags");
            sb.AppendLine($"nvs,      data, nvs,     0x{NvsOffset:X},   0x{NvsSize:X},");
            sb.AppendLine($"otadata,  data, ota,     0x{OtaDataOffset:X},   0x{OtaDataSize:X},");

            long currentOffset = App0Offset;
            sb.AppendLine($"app0,     app,  ota_0,   0x{currentOffset:X},  0x{appBytes:X},");
            currentOffset += appBytes;

            if (dualOta)
            {
                sb.AppendLine($"app1,     app,  ota_1,   0x{currentOffset:X},  0x{appBytes:X},");
                currentOffset += appBytes;
            }

            sb.AppendLine($"{fsName},   data, {fsSubtype},  0x{currentOffset:X},  0x{dataBytes:X},");
            currentOffset += dataBytes;

            if (includeCoredump)
            {
                // Align coredump to 64K if needed
                long coredumpOffset = SnapTo64K(currentOffset);
                sb.AppendLine($"coredump, data, coredump,0x{coredumpOffset:X}, 0x{CoredumpSize:X},");
            }

            try
            {
                File.WriteAllText(fullPath, sb.ToString());
                CreatedCsvFileName = fileName;
                this.DialogResult = true;
                this.Close();
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, $"Failed to save partition file:\n{ex.Message}", "Error Saving File", ModernMessageBox.IconType.Error);
            }
        }
    }
}
