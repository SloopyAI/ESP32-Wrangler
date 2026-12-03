using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ESP32_Wrangler.Models;
using ESP32_Wrangler.Services;

namespace ESP32_Wrangler
{
    public partial class MainWindow
    {
        private MapAnalysisReport? _currentMapReport;
        private List<MapObjectItem> _allFlatObjects = new();

        private void InitializeInspectBuild()
        {
            if (InspectFilterComboBox != null)
            {
                InspectFilterComboBox.SelectedIndex = 0;
                InspectFilterComboBox.SelectionChanged += InspectFilterComboBox_SelectionChanged;
            }
        }

        public void UpdateInspectBuildProjectInfo()
        {
            string projPath = _activeProjectRootPath;
            if (string.IsNullOrEmpty(projPath))
            {
                projPath = _builderProjectPath;
            }
            if (string.IsNullOrEmpty(projPath) && _options.RecentProjects != null && _options.RecentProjects.Count > 0)
            {
                projPath = _options.RecentProjects[0];
            }

            if (!string.IsNullOrEmpty(projPath) && Directory.Exists(projPath))
            {
                UpdateInspectBuildForProject(projPath);
            }
            else
            {
                if (InspectMapPathLabel != null)
                {
                    InspectMapPathLabel.Text = "No project selected. Select a project in Bundle Builder, Auto Patch, or Partitions.";
                }
            }
        }

        public void UpdateInspectBuildForProject(string projectPath)
        {
            if (string.IsNullOrEmpty(projectPath) || !Directory.Exists(projectPath)) return;

            if (InspectProjectPathLabel != null)
            {
                InspectProjectPathLabel.Text = "Project: " + Path.GetFileName(projectPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                InspectProjectPathLabel.ToolTip = projectPath;
            }

            try
            {
                // Match the active environment's firmware.map if available, otherwise latest .pio build map
                string pioBuild = Path.Combine(projectPath, ".pio", "build");
                string mapPath = "";

                if (Directory.Exists(pioBuild))
                {
                    // Check selected env from Bundle Builder if matching
                    string selectedEnv = EnvComboBox?.Text?.Trim() ?? "";
                    if (!string.IsNullOrEmpty(selectedEnv))
                    {
                        string envMap = Path.Combine(pioBuild, selectedEnv, "firmware.map");
                        if (File.Exists(envMap))
                        {
                            mapPath = envMap;
                        }
                    }

                    if (string.IsNullOrEmpty(mapPath))
                    {
                        var envMaps = Directory.GetFiles(pioBuild, "firmware.map", SearchOption.AllDirectories)
                            .Select(f => new FileInfo(f))
                            .OrderByDescending(f => f.LastWriteTime)
                            .ToList();

                        if (envMaps.Count > 0)
                        {
                            mapPath = envMaps.First().FullName;
                        }
                    }
                }

                // Fallback: any .map in project tree (excluding font archives)
                if (string.IsNullOrEmpty(mapPath))
                {
                    var anyMaps = Directory.GetFiles(projectPath, "*.map", SearchOption.AllDirectories)
                        .Where(f => !f.Contains("Fonts_Archive") && !f.Contains(@"\lgfx\Fonts\"))
                        .Select(f => new FileInfo(f))
                        .OrderByDescending(f => f.LastWriteTime)
                        .ToList();

                    if (anyMaps.Count > 0)
                    {
                        mapPath = anyMaps.First().FullName;
                    }
                }

                if (!string.IsNullOrEmpty(mapPath) && File.Exists(mapPath))
                {
                    if (InspectMapPathLabel != null)
                    {
                        InspectMapPathLabel.Text = mapPath;
                    }
                    LoadAndAnalyzeMap(mapPath);
                }
                else
                {
                    if (InspectMapPathLabel != null)
                    {
                        InspectMapPathLabel.Text = $"No firmware.map found in: {projectPath} (Build project first)";
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[InspectBuild] Error updating for project {projectPath}: {ex.Message}");
            }
        }

        private void LoadAndAnalyzeMap(string mapFilePath)
        {
            if (string.IsNullOrEmpty(mapFilePath) || !File.Exists(mapFilePath))
            {
                ModernMessageBox.Show(this, "The specified map file does not exist.", "File Error", ModernMessageBox.IconType.Error);
                return;
            }

            try
            {
                System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;

                long partitionCap = GetActiveAppPartitionSizeBytes();
                _currentMapReport = FirmwareMapParser.Parse(mapFilePath, partitionCap);

                // Update UI Gauges
                InspectFlashProgressBar.Value = _currentMapReport.FlashUsagePercent;
                InspectFlashText.Text = _currentMapReport.FlashSummaryText;

                InspectSramProgressBar.Value = _currentMapReport.SramUsagePercent;
                InspectSramText.Text = _currentMapReport.SramSummaryText;

                string psramStatus = _currentMapReport.HasPsram ? "Enabled" : "Not Present / Not Enabled";
                InspectChipBadgeText.Text = $"Target: {_currentMapReport.ChipVariant}  |  PSRAM: {psramStatus}";
                InspectBuildDateText.Text = $"Build Date: {_currentMapReport.BuildTimestamp:yyyy-MM-dd HH:mm:ss} ({GetTimeAgo(_currentMapReport.BuildTimestamp)})";

                // Update Recommendations
                InspectRecommendationsItemsControl.ItemsSource = _currentMapReport.Recommendations;

                // Flatten all objects for custom filter modes
                _allFlatObjects = _currentMapReport.Subsystems
                    .SelectMany(s => s.Objects)
                    .ToList();

                ApplyInspectFilter();
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, $"Failed to analyze map file:\n{ex.Message}", "Analysis Error", ModernMessageBox.IconType.Error);
            }
            finally
            {
                System.Windows.Input.Mouse.OverrideCursor = null;
            }
        }

        private void InspectFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ApplyInspectFilter();
        }

        private void ApplyInspectFilter()
        {
            if (_currentMapReport == null || InspectDataGrid == null) return;

            int filterIndex = InspectFilterComboBox?.SelectedIndex ?? 0;

            switch (filterIndex)
            {
                case 0: // Standard Overview (Grouped Subsystems)
                default:
                    var groupRows = _currentMapReport.Subsystems.Select(g => new MapObjectItem
                    {
                        ObjectFileName = g.DisplayName,
                        ArchiveName = g.CategoryKey,
                        SubGroup = g.FileCountText,
                        FlashBytes = g.FlashBytes,
                        DramBytes = g.DramBytes,
                        IramBytes = g.IramBytes
                    }).ToList();

                    InspectDataGrid.ItemsSource = groupRows;
                    break;

                case 1: // My Code Only (App Source)
                    InspectDataGrid.ItemsSource = _allFlatObjects
                        .Where(o => o.SubGroup == "App Source")
                        .OrderByDescending(o => o.DramBytes + o.IramBytes)
                        .ToList();
                    break;

                case 2: // Top 20 RAM Hogs (Internal SRAM)
                    InspectDataGrid.ItemsSource = _allFlatObjects
                        .OrderByDescending(o => o.DramBytes + o.IramBytes)
                        .Take(20)
                        .ToList();
                    break;

                case 3: // Top 20 Flash Hogs (ROM)
                    InspectDataGrid.ItemsSource = _allFlatObjects
                        .OrderByDescending(o => o.FlashBytes)
                        .Take(20)
                        .ToList();
                    break;

                case 4: // Full Tree (All Raw Objects)
                    InspectDataGrid.ItemsSource = _allFlatObjects
                        .OrderByDescending(o => o.FlashBytes)
                        .ToList();
                    break;
            }
        }

        private void InspectExportSummary_Click(object sender, RoutedEventArgs e)
        {
            if (_currentMapReport == null)
            {
                ModernMessageBox.Show(this, "No map file has been analyzed yet.", "Export Summary", ModernMessageBox.IconType.Error);
                return;
            }

            var sb = new StringBuilder();
            sb.AppendLine("================================================================================");
            sb.AppendLine("                      ESP32 WRANGLER - FIRMWARE BUILD AUDIT                    ");
            sb.AppendLine("================================================================================");
            sb.AppendLine($"Map File:     {_currentMapReport.MapFilePath}");
            sb.AppendLine($"Build Date:   {_currentMapReport.BuildTimestamp:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"Target Chip:  {_currentMapReport.ChipVariant}");
            sb.AppendLine($"PSRAM Driver: {(_currentMapReport.HasPsram ? "Enabled" : "Not Present")}");
            sb.AppendLine($"Flash Usage:  {_currentMapReport.FlashSummaryText}");
            sb.AppendLine($"SRAM Usage:   {_currentMapReport.SramSummaryText}");
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine(string.Format("{0,-32} {1,12} {2,8} {3,12} {4,8}", "SUBSYSTEM / MODULE", "FLASH", "FLASH %", "RAM", "RAM %"));
            sb.AppendLine("--------------------------------------------------------------------------------");

            foreach (var g in _currentMapReport.Subsystems)
            {
                sb.AppendLine(string.Format("{0,-32} {1,12} {2,7:F1}% {3,12} {4,7:F1}%",
                    g.DisplayName, g.FlashFormatted, g.FlashPercent, g.RamFormatted, g.DramPercent));
            }

            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine("RECOMMENDATIONS:");
            foreach (var rec in _currentMapReport.Recommendations)
            {
                sb.AppendLine("  * " + rec);
            }
            sb.AppendLine("================================================================================");

            Clipboard.SetText(sb.ToString());
            ModernMessageBox.Show(this, "Build audit summary has been copied to your clipboard!", "Export Successful", ModernMessageBox.IconType.Success);
        }

        private long GetActiveAppPartitionSizeBytes()
        {
            try
            {
                string csvName = !string.IsNullOrEmpty(_activeProjectConfiguredCsv) ? _activeProjectConfiguredCsv : "default.csv";
                string? csvPath = null;

                if (!string.IsNullOrEmpty(_activeProjectRootPath))
                {
                    string localCsv = Path.Combine(_activeProjectRootPath, csvName);
                    if (File.Exists(localCsv))
                    {
                        csvPath = localCsv;
                    }
                }

                if (csvPath == null)
                {
                    string pioPartDir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        ".platformio", "packages", "framework-arduinoespressif32", "tools", "partitions");
                    string stdCsv = Path.Combine(pioPartDir, csvName);
                    if (File.Exists(stdCsv))
                    {
                        csvPath = stdCsv;
                    }
                }

                if (csvPath != null && File.Exists(csvPath))
                {
                    foreach (var rawLine in File.ReadAllLines(csvPath))
                    {
                        string line = rawLine.Trim();
                        if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;

                        var cols = line.Split(',');
                        if (cols.Length >= 5)
                        {
                            string name = cols[0].Trim().ToLowerInvariant();
                            string type = cols[1].Trim().ToLowerInvariant();
                            string subType = cols[2].Trim().ToLowerInvariant();
                            string sizeStr = cols[4].Trim();

                            if (type == "app" || name == "app0" || name == "factory" || subType == "ota_0" || subType == "factory")
                            {
                                long parsedSize = ParsePartitionSizeValue(sizeStr);
                                if (parsedSize > 0)
                                {
                                    return parsedSize;
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
            }

            // Fallback: standard default.csv app0 size (1.25 MB) or 1/3rd of configured flash
            return _activeProjectConfiguredFlashBytes >= 8L * 1024 * 1024 ? (3328L * 1024) : (1280L * 1024);
        }

        private static long ParsePartitionSizeValue(string sizeText)
        {
            if (string.IsNullOrWhiteSpace(sizeText)) return 0;
            string s = sizeText.Trim();

            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                if (long.TryParse(s.Substring(2), System.Globalization.NumberStyles.HexNumber, null, out long hexVal))
                    return hexVal;
            }
            else if (s.EndsWith("K", StringComparison.OrdinalIgnoreCase))
            {
                if (long.TryParse(s.Substring(0, s.Length - 1).Trim(), out long kVal))
                    return kVal * 1024L;
            }
            else if (s.EndsWith("M", StringComparison.OrdinalIgnoreCase))
            {
                if (long.TryParse(s.Substring(0, s.Length - 1).Trim(), out long mVal))
                    return mVal * 1024L * 1024L;
            }
            else if (long.TryParse(s, out long decVal))
            {
                return decVal;
            }

            return 0;
        }

        private static string GetTimeAgo(DateTime dt)
        {
            var span = DateTime.Now - dt;
            if (span.TotalMinutes < 1) return "just now";
            if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes}m ago";
            if (span.TotalHours < 24) return $"{(int)span.TotalHours}h ago";
            return $"{(int)span.TotalDays}d ago";
        }
    }
}
