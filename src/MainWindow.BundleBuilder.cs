using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using System.Diagnostics;
using ESP32_Wrangler.Services;
using System.Text;
using ESP32_Wrangler.UI;
using ESP32_Wrangler.Models;

namespace ESP32_Wrangler
{
    public class BuildEnv
    {
        public string Name { get; set; } = "";
        public string Status { get; set; } = "Ready";
        public string BinPath { get; set; } = "";
    }

    public partial class MainWindow
    {
        private string _builderProjectPath = "";
        private string _builderDataDir = "data";
        private ObservableCollection<BuildEnv> _detectedEnvs = new ObservableCollection<BuildEnv>();
        private string? _builderPendingImagePath = null;
        private string? _builderPendingVideoPath = null;
        private string? _builderRecoveredDescription = null;
        private int _currentStep = 1;
        private string _lastGeneratedZipPath = "";
        private System.Windows.Threading.DispatcherTimer? _bundleNameDebounceTimer;
        private bool _mediaExplicitlyRemoved = false;

        // --- Custom Assets Feature ---
        private HashSet<string> _customAssetPaths = new HashSet<string>();
        private List<string> _carryOverEntries = new List<string>();
        private string? _existingZipPathForCarryOver = null;
        private List<SecurityHit> _securityHits = new List<SecurityHit>();

        private void InitializeBundleBuilder()
        {
            EnvComboBox.ItemsSource = _detectedEnvs;
            UpdateWizardUI();
        }

        private void ShowInvalidProjectError(string? checkPath = null)
        {
            string path = checkPath ?? _builderProjectPath;
            string msg = "The selected folder is not a valid PlatformIO project!";

            // 1. Check for the .ini file first
            if (string.IsNullOrEmpty(path) || !File.Exists(Path.Combine(path, "platformio.ini")))
            {
                msg = "This folder is missing 'platformio.ini'.\n\nPlease select the root directory of your PlatformIO project.";
            }
            // 2. If .ini exists but no environments found, it's a build issue
            else if (_detectedEnvs.Count == 0)
            {
                msg = "The PlatformIO build folder doesn't exist!\n\nHave you built the project yet?";
            }

            ModernMessageBox.Show(this, msg, "Project Error", ModernMessageBox.IconType.Error);
        }

        private void UpdateWizardUI()
        {
            // Reset visibilities
            BuilderStep1.Visibility = Visibility.Collapsed;
            BuilderStep2.Visibility = Visibility.Collapsed;
            BuilderStep3.Visibility = Visibility.Collapsed;
            BuilderStep4.Visibility = Visibility.Collapsed;
            BuilderBackBtn.Visibility = _currentStep > 1 ? Visibility.Visible : Visibility.Collapsed;

            // Get theme brushes
            var activeBrush = (System.Windows.Media.Brush)FindResource("AccentBlue");
            var inactiveBrush = (System.Windows.Media.Brush)FindResource("BorderMain");

            // Update Dot & Label states for all 4 steps
            var dots = new[] { Step1Dot, Step2Dot, Step3Dot, Step4Dot };
            var navs = new[] { (FrameworkElement)Step1Dot.Parent, (FrameworkElement)Step2Nav, (FrameworkElement)Step3Nav, (FrameworkElement)Step4Nav };

            for (int i = 0; i < dots.Length; i++)
            {
                int stepNum = i + 1;
                bool isActiveOrPast = stepNum <= _currentStep;
                bool isCurrent = stepNum == _currentStep;

                dots[i].Background = isCurrent ? activeBrush : inactiveBrush;
                navs[i].Opacity = isCurrent ? 1.0 : 0.4;
            }

            switch (_currentStep)
            {
                case 1:
                    BuilderStep1.Visibility = Visibility.Visible;
                    BuilderNextBtn.Content = "Next";
                    break;

                case 2:
                    BuilderStep3.Visibility = Visibility.Visible;
                    BuilderNextBtn.Content = "Next";
                    break;

                case 3:
                    BuilderStep2.Visibility = Visibility.Visible;
                    BuilderNextBtn.Content = "Next";
                    UpdateComponentStatuses();
                    break;

                case 4:
                    BuilderStep4.Visibility = Visibility.Visible;
                    BuilderNextBtn.Content = "Build Bundle";

                    ReviewProjectName.Text = BundleNameBox.Text;
                    ReviewSourceStatus.Text = (IncludeSourceBox.IsChecked == true ? SourceStatusText.Text : "❌ Skipped");
                    ReviewSourceStatus.Foreground = (IncludeSourceBox.IsChecked == true ? SourceStatusText.Foreground : (System.Windows.Media.Brush)FindResource("TextSub"));

                    ReviewFirmwareStatus.Text = (IncludeFirmwareBox.IsChecked == true ? FirmwareStatusText.Text : "❌ Skipped");
                    ReviewFirmwareStatus.Foreground = (IncludeFirmwareBox.IsChecked == true ? FirmwareStatusText.Foreground : (System.Windows.Media.Brush)FindResource("TextSub"));

                    ReviewDataStatus.Text = (IncludeDataBox.IsChecked == true ? DataStatusText.Text : "❌ Skipped");
                    ReviewDataStatus.Foreground = (IncludeDataBox.IsChecked == true ? DataStatusText.Foreground : (System.Windows.Media.Brush)FindResource("TextSub"));

                    // Update dots
                    Step3Dot.Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFrom("#42A5F5")!;
                    Step4Dot.Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFrom("#42A5F5")!;
                    Step4Nav.Opacity = 1.0;

                    // Discovery for Custom Assets
                    RefreshCarryOverAssets();
                    break;
            }
        }

        private async void BuilderNext_Click(object sender, RoutedEventArgs e)
        {
            if (_currentStep == 4)
            {
                BuildBundle_Click(sender, e);
                return;
            }

            if (_currentStep == 1)
            {
                if (string.IsNullOrEmpty(_builderProjectPath))
                {
                    ModernMessageBox.Show(this, "Please select a project root first!", "Missing Project", ModernMessageBox.IconType.Question);
                    return;
                }

                if (!File.Exists(Path.Combine(_builderProjectPath, "platformio.ini")))
                {
                    ShowInvalidProjectError();
                    return;
                }
            }

            if (_currentStep == 2)
            {
                if (_detectedEnvs.Count == 0)
                {
                    ShowInvalidProjectError();
                    return;
                }

                var selectedEnv = EnvComboBox.SelectedItem as BuildEnv;
                if (EnvComboBox.SelectedItem == null)
                {
                    ModernMessageBox.Show(this, "Please select a target build environment first!", "Build Error", ModernMessageBox.IconType.Question);
                    return;
                }
            }

            if (_currentStep == 3)
            {
                var filesToScan = new List<string>();
                
                if (IncludeSourceBox.IsChecked == true)
                {
                    string[] stdFolders = BundleNotesService.GetStandardSourceDirs(_builderProjectPath);
                    foreach (var f in stdFolders)
                    {
                        string fPath = Path.GetFullPath(Path.Combine(_builderProjectPath, f));
                        if (Directory.Exists(fPath)) 
                        {
                            var resolved = BundleNotesService.ResolveSourceFiles(fPath);
                            filesToScan.AddRange(resolved.Where(r => !r.SkipPasswordScan).Select(r => r.DiskPath));
                        }
                    }
                    var extraPaths = BundleNotesService.GetExtraSourcePaths(_builderProjectPath);
                    foreach (var p in extraPaths)
                    {
                        if (Directory.Exists(p)) 
                        {
                            var resolved = BundleNotesService.ResolveSourceFiles(p);
                            filesToScan.AddRange(resolved.Where(r => !r.SkipPasswordScan).Select(r => r.DiskPath));
                        }
                    }
                    filesToScan.Add(Path.Combine(_builderProjectPath, "platformio.ini"));
                }

                if (filesToScan.Count > 0)
                {
                    var hits = await _bundleService.ScanForSecretsAsync(filesToScan);
                    if (hits.Count > 0)
                    {
                        var auditWindow = new SecurityAuditWindow(hits);
                        auditWindow.Owner = this;
                        if (auditWindow.ShowDialog() != true) return; // User cancelled
                        _securityHits = hits.Where(h => h.ShouldAnonymize).ToList();
                    }
                    else
                    {
                        _securityHits.Clear();
                    }
                }
                else
                {
                    _securityHits.Clear();
                }
            }

            _currentStep++;
            UpdateWizardUI();
        }

        private void BuilderBack_Click(object sender, RoutedEventArgs e)
        {
            if (_currentStep > 1)
            {
                _currentStep--;
                UpdateWizardUI();
            }
        }

        // --- Custom Assets Logic ---
        private void RefreshCarryOverAssets()
        {
            try
            {
                _carryOverEntries.Clear();
                _existingZipPathForCarryOver = null;
                CarryOverStatusLabel.Text = "";

                string outName = BundleNameBox.Text.Trim();
                if (string.IsNullOrEmpty(outName)) return;
                foreach (char c in Path.GetInvalidFileNameChars()) outName = outName.Replace(c, '_');

                string galleryPath = GetGalleryPath();

                string zipPath = Path.Combine(galleryPath, outName + ".zip");

                if (File.Exists(zipPath))
                {
                    using (var archive = ZipFile.OpenRead(zipPath))
                    {
                        var customEntries = archive.Entries.Where(e => e.FullName.StartsWith("user added files/", StringComparison.OrdinalIgnoreCase)).ToList();
                        if (customEntries.Count > 0)
                        {
                            _carryOverEntries = customEntries.Select(e => e.FullName).ToList();
                            _existingZipPathForCarryOver = zipPath;
                            int folders = customEntries.Count(e => e.FullName.EndsWith("/") || e.FullName.EndsWith("\\"));
                            int files = customEntries.Count - folders;
                            
                            string countText = files > 0 ? $"{files} file{(files != 1 ? "s" : "")}" : "";
                            if (folders > 0) countText += (countText != "" ? " & " : "") + $"{folders} folder{(folders != 1 ? "s" : "")}";
                            
                            CarryOverStatusLabel.Text = $"📦 Found {countText} from previous build (retained)";
                        }
                    }
                }
            }
            catch { /* Silent fail for discovery */ }
        }

        private void UseCustomFilesBox_Changed(object sender, RoutedEventArgs e)
        {
            if (CustomDropZone != null) 
                CustomDropZone.Visibility = (UseCustomFilesBox.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void DropZone_DragEnter(object sender, DragEventArgs e) => e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        private void DropZone_DragOver(object sender, DragEventArgs e) => e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;

        private void DropZone_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] paths = (string[])e.Data.GetData(DataFormats.FileDrop);
                int extSkipped = 0;
                bool hasExe = false;

                foreach (var path in paths) 
                {
                    // 1. Check for Executables (Directly or inside Folders)
                    bool itemHasExe = false;
                    if (Directory.Exists(path))
                    {
                        if (Directory.GetFiles(path, "*.exe", SearchOption.AllDirectories).Any())
                            itemHasExe = true;
                    }
                    else if (File.Exists(path) && Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        itemHasExe = true;
                    }

                    if (itemHasExe)
                    {
                        hasExe = true;
                        continue; // Reject the entire item (file or folder)
                    }

                    // 2. Check for Restricted .ext files (Files only)
                    if (File.Exists(path) && Path.GetExtension(path).Equals(".ext", StringComparison.OrdinalIgnoreCase))
                    {
                        extSkipped++;
                        continue;
                    }

                    _customAssetPaths.Add(path);
                }
                
                if (hasExe)
                {
                    ModernMessageBox.Show(this, 
                        "Executables (.exe) are not permitted in bundles, even inside folders.\n\nItems containing executables were rejected.", 
                        "Security Restriction", 
                        ModernMessageBox.IconType.Error);
                }

                if (extSkipped > 0)
                {
                    ModernMessageBox.Show(this, 
                        $"{extSkipped} file{(extSkipped != 1 ? "s" : "")} with '.ext' extension were ignored.", 
                        "Restricted Format", 
                        ModernMessageBox.IconType.Success);
                }

                UpdateCustomAssetCount();
            }
        }

        private void UpdateCustomAssetCount()
        {
            if (_customAssetPaths.Count > 0)
            {
                CustomAssetCountLabel.Text = $"{_customAssetPaths.Count} new item{(_customAssetPaths.Count != 1 ? "s" : "")} added queue";
                CustomAssetCountLabel.Visibility = Visibility.Visible;
            }
            else CustomAssetCountLabel.Visibility = Visibility.Collapsed;
        }

        private void BuilderBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog { Title = "Select PlatformIO Project Root" };

            _mediaExplicitlyRemoved = false;

            if (!string.IsNullOrEmpty(_options.userSelProjectPath) && Directory.Exists(_options.userSelProjectPath))
            {
                dialog.InitialDirectory = _options.userSelProjectPath;
                dialog.FolderName = _options.userSelProjectPath;
            }

            if (dialog.ShowDialog() == true)
            {
                LoadProjectIntoBuilder(dialog.FolderName);
                _currentStep = 1; // Stay on 1 to show the path, then they click Next
                UpdateWizardUI();
            }
        }

        private async void LoadProjectIntoBuilder(string path)
        {
            if (string.IsNullOrEmpty(path)) return;

            // Immediate validation
            string iniPath = Path.Combine(path, "platformio.ini");
            if (!File.Exists(iniPath))
            {
                ShowInvalidProjectError(path);
                return;
            }

            // Update UI instantly
            await Application.Current.Dispatcher.InvokeAsync(() => {
                _builderProjectPath = path;
                BuilderRootLabel.Text = path;
                BundleNameBox.Text = Path.GetFileName(path);
                _detectedEnvs.Clear();
                _builderRecoveredDescription = null;
                _builderPendingImagePath = null;
                _builderPendingVideoPath = null;

                // Clear any existing preview
                BundlePreviewImage.Source = null;
                BundleImagePlaceholder.Visibility = Visibility.Visible;

                _customAssetPaths.Clear();
                _carryOverEntries.Clear();
                if (UseCustomFilesBox != null) UseCustomFilesBox.IsChecked = false;
                if (CarryOverStatusLabel != null) CarryOverStatusLabel.Text = "";
                if (CustomAssetCountLabel != null) CustomAssetCountLabel.Visibility = Visibility.Collapsed;

                // Save this as the single source of truth for the project root
                _options.userSelProjectPath = path;
                _options.AddRecentProject(path); // Update history
                _options.Save();

                // Keep Auto Patch and Console path labels in sync
                if (PatchProjectPath != null) PatchProjectPath.Text = path;
                if (ConsoleProjectPathLabel != null)
                {
                    ConsoleProjectPathLabel.Text = "Project: " + Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    ConsoleProjectPathLabel.ToolTip = path;
                }
                if (InspectProjectPathLabel != null)
                {
                    InspectProjectPathLabel.Text = "Project: " + Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    InspectProjectPathLabel.ToolTip = path;
                }
                UpdatePartitionsProjectInfo();
                UpdateInspectBuildForProject(path);
            });

            try
            {
                // 1. Parse platformio.ini
                if (File.Exists(iniPath))
                {
                    var iniLines = File.ReadAllLines(iniPath);
                    var dataDirMatch = iniLines.FirstOrDefault(l => l.Trim().StartsWith("data_dir"));
                    if (dataDirMatch != null)
                    {
                        var parts = dataDirMatch.Split('=');
                        if (parts.Length > 1) _builderDataDir = parts[1].Trim();
                    }
                    else _builderDataDir = "data";
                }

                // 2. Discover Environments and Binaries
                string pioBuildDir = Path.Combine(path, ".pio", "build");
                if (Directory.Exists(pioBuildDir))
                {
                    var envDirs = Directory.GetDirectories(pioBuildDir);
                    foreach (var ed in envDirs)
                    {
                        string envName = Path.GetFileName(ed);
                        string binPath = Path.Combine(ed, "firmware.bin");
                        bool exists = File.Exists(binPath);
                        
                        _detectedEnvs.Add(new BuildEnv { 
                            Name = envName, 
                            BinPath = binPath,
                            Status = exists ? "READY (firmware.bin found)" : "MISSING (firmware.bin not found)"
                        });
                    }
                }

                if (_detectedEnvs.Count == 1) EnvComboBox.SelectedIndex = 0;

                // 3. Scan for components status
                UpdateComponentStatuses();

                BundleSummaryBox.Text = $"PlatformIO Project: {Path.GetFileName(path)}";

                // 4. Try to recover existing icon and summary from Gallery
                if (_mediaExplicitlyRemoved) return; // Don't recover if user just deleted it
                await TryRecoverExistingAssets(path);

                // If AI is checked, refresh the prompt for the new project immediately
                await RefreshAiPrompt();
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, "Harvest Failed: " + ex.Message, "Process Error", ModernMessageBox.IconType.Error);
            }
        }

        private async Task TryRecoverExistingAssets(string projectPath, string? overrideName = null)
        {
            if (_mediaExplicitlyRemoved) return;
            try
            {
                string folderName = overrideName ?? Path.GetFileName(projectPath);
                if (string.IsNullOrEmpty(folderName)) return;

                string galleryPath = GetGalleryPath();
                string zipPath = "";

                if (Directory.Exists(galleryPath))
                {
                    var allZips = Directory.GetFiles(galleryPath, "*.zip");
                    zipPath = allZips.FirstOrDefault(z => Path.GetFileNameWithoutExtension(z).Equals(folderName, StringComparison.OrdinalIgnoreCase)) ?? "";
                    if (string.IsNullOrEmpty(zipPath))
                    {
                        // No zip found
                    }
                }

                if (!string.IsNullOrEmpty(zipPath) && File.Exists(zipPath))
                {
                    // Open with FileShare.ReadWrite to avoid collisions with the Gallery scanner
                    using (var fsZip = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (ZipArchive archive = new ZipArchive(fsZip, ZipArchiveMode.Read))
                    {
                        // 1. Look for an image at the root only
                        var imageEntry = archive.Entries.FirstOrDefault(e =>
                            (string.IsNullOrEmpty(Path.GetDirectoryName(e.FullName)) || !e.FullName.Contains("/") && !e.FullName.Contains("\\")) &&
                            (e.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                             e.Name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                             e.Name.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                             e.Name.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) ||
                             e.Name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)));

                        if (imageEntry != null && imageEntry.Name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                        {
                            // RECOVER VIDEO THUMBNAIL
                            string tempVidPath = Path.Combine(Path.GetTempPath(), "recovered_" + Guid.NewGuid().ToString().Substring(0, 8) + ".mp4");
                            using (var entryStream = imageEntry.Open())
                            using (var fs = new FileStream(tempVidPath, FileMode.Create)) { await entryStream.CopyToAsync(fs); }

                            await Application.Current.Dispatcher.InvokeAsync(() => {
                                _builderPendingVideoPath = tempVidPath;
                                BundlePreviewImage.Source = ThumbnailService.GetThumbnail(tempVidPath, 400, 300);
                                BundleImagePlaceholder.Visibility = Visibility.Collapsed;
                            });
                        }
                        else if (imageEntry != null)
                        {
                            Debug.WriteLine($"[RECOVERY] Found icon entry: {imageEntry.Name}");
                            string tempPath = Path.Combine(Path.GetTempPath(), "recovered_" + Guid.NewGuid().ToString().Substring(0, 8) + Path.GetExtension(imageEntry.Name));
                            
                            using (var entryStream = imageEntry.Open())
                            using (var fs = new FileStream(tempPath, FileMode.Create))
                            {
                                await entryStream.CopyToAsync(fs);
                            }

                            await Application.Current.Dispatcher.InvokeAsync(() => {
                                _builderPendingImagePath = tempPath;
                                var bitmap = new BitmapImage();
                                bitmap.BeginInit();
                                bitmap.UriSource = new Uri(tempPath);
                                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                                bitmap.EndInit();
                                bitmap.Freeze();

                                BundlePreviewImage.Source = bitmap;
                                BundleImagePlaceholder.Visibility = Visibility.Collapsed;
                                Debug.WriteLine($"[RECOVERY] Displaying recovered icon.");
                            });
                        }
                        else
                        {
                            // If we had a hit but no image in the bundle, ensure we clear any existing image
                            // (Crucial for when this is triggered via renaming instead of initial load)
                            await Application.Current.Dispatcher.InvokeAsync(() => {
                                _builderPendingImagePath = null;
                                BundlePreviewImage.Source = null;
                                BundleImagePlaceholder.Visibility = Visibility.Visible;
                            });
                        }

                        // 2. Look for notes.md at the root
                        var notesEntry = archive.Entries.FirstOrDefault(e =>
                            e.Name.Equals("notes.md", StringComparison.OrdinalIgnoreCase) &&
                            (string.IsNullOrEmpty(Path.GetDirectoryName(e.FullName)) || !e.FullName.Contains("/") && !e.FullName.Contains("\\")));

                        if (notesEntry != null)
                        {
                            using (var sr = new StreamReader(notesEntry.Open()))
                            {
                                string content = await sr.ReadToEndAsync();
                                
                                // Extract Summary for Page 2
                                string summary = ExtractSummaryFromMarkdown(content);
                                if (!string.IsNullOrEmpty(summary))
                                {
                                    await Application.Current.Dispatcher.InvokeAsync(() => {
                                        BundleSummaryBox.Text = summary;
                                    });
                                }

                                // Extract Description for Page 4
                                string detailed = ExtractDescriptionFromMarkdown(content);
                                System.Diagnostics.Debug.WriteLine($"[DEBUG] Recovery: Extracted description length = {detailed?.Length ?? 0}");
                                _builderRecoveredDescription = !string.IsNullOrEmpty(detailed) ? detailed : null;
                            }
                        }
                        else
                        {
                            System.Diagnostics.Debug.WriteLine($"[RECOVERY] No notes.md found in zip root.");
                            _builderRecoveredDescription = null; // Clear if we loaded a valid ZIP but it has no notes
                        }
                    }
                }
                else
                {
                    Debug.WriteLine($"[RECOVERY] No matching ZIP found in Gallery for '{folderName}'");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Asset Recovery Failed: " + ex.Message);
            }
        }

        private async void BundleNameBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (string.IsNullOrEmpty(_builderProjectPath)) return;

            // Initialize or reset the debounce timer
            if (_bundleNameDebounceTimer == null)
            {
                _bundleNameDebounceTimer = new System.Windows.Threading.DispatcherTimer();
                _bundleNameDebounceTimer.Interval = TimeSpan.FromMilliseconds(750);
                _bundleNameDebounceTimer.Tick += async (s, ev) =>
                {
                    _bundleNameDebounceTimer.Stop();
                    string currentName = BundleNameBox.Text.Trim();
                    if (!string.IsNullOrEmpty(currentName))
                    {
                        await TryRecoverExistingAssets(_builderProjectPath, currentName);
                    }
                };
            }

            _bundleNameDebounceTimer.Stop();
            _bundleNameDebounceTimer.Start();
        }

        private string ExtractSummaryFromMarkdown(string md)
        {
            try
            {
                string header = "## Project Summary";
                int startIdx = md.IndexOf(header, StringComparison.OrdinalIgnoreCase);
                if (startIdx == -1) return "";

                string afterHeader = md.Substring(startIdx + header.Length).Trim();

                // The summary ends before the build date or the next section
                int endIdx = afterHeader.IndexOf("**Bundle build date:**", StringComparison.OrdinalIgnoreCase);
                if (endIdx == -1) endIdx = afterHeader.IndexOf("## ", StringComparison.OrdinalIgnoreCase);

                string summary = (endIdx != -1) ? afterHeader.Substring(0, endIdx).Trim() : afterHeader.Trim();

                // CLEANUP: If the summary contains the "Local project path on disk" block (from a previous bugged version), strip it out.
                // This prevents the path from being "sucked in" to the summary box and then duplicated.
                var lines = summary.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None).ToList();
                for (int i = 0; i < lines.Count; i++)
                {
                    if (lines[i].Contains("**Local project path on disk:**", StringComparison.OrdinalIgnoreCase))
                    {
                        lines.RemoveAt(i); // Remove header
                        if (i < lines.Count) lines.RemoveAt(i); // Remove the path line that follows
                        i--; // Recheck current index
                    }
                }

                return string.Join(Environment.NewLine, lines).Trim();
            }
            catch { return ""; }
        }

        private string ExtractDescriptionFromMarkdown(string md)
        {
            string logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ESP32_Wrangler", "debug_log.txt");
            File.AppendAllText(logPath, $"[EXTRACT] Input MD Length: {md?.Length ?? 0}\n");

            if (string.IsNullOrWhiteSpace(md)) return "";
            try
            {
                // Search from the BOTTOM of the file to handle duplicate/nested headers
                string[] patterns = { "## Project description", "## Detailed Project description" };
                int headerIdx = -1;
                string foundPattern = "";
                
                foreach (var p in patterns)
                {
                    headerIdx = md.LastIndexOf(p, StringComparison.OrdinalIgnoreCase);
                    if (headerIdx != -1) 
                    {
                        foundPattern = p;
                        break;
                    }
                }

                File.AppendAllText(logPath, $"[EXTRACT] Pattern Match: '{foundPattern}' at Index: {headerIdx}\n");

                if (headerIdx == -1) return "";

                // Get everything after the header pattern
                string recovered = md.Substring(headerIdx + foundPattern.Length).Trim();
                
                File.AppendAllText(logPath, $"[EXTRACT] Recovered Text Length: {recovered.Length}\n");

                // Remove trailing dividers or common footer boilerplate if any
                if (recovered.EndsWith("---")) recovered = recovered.Substring(0, recovered.Length - 3).Trim();

                return recovered;
            }
            catch (Exception ex) { 
                File.AppendAllText(logPath, $"[EXTRACT] ERROR: {ex.Message}\n");
                return ""; 
            }
        }

        private string? ExtractDescriptionFromZip(string zipPath)
        {
            if (!File.Exists(zipPath)) return null;
            try
            {
                using var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var archive = new ZipArchive(fs, ZipArchiveMode.Read);
                var notesEntry = archive.Entries.FirstOrDefault(e =>
                    e.Name.Equals("notes.md", StringComparison.OrdinalIgnoreCase) &&
                    (string.IsNullOrEmpty(Path.GetDirectoryName(e.FullName)) || !e.FullName.Contains('/') && !e.FullName.Contains('\\')));

                if (notesEntry == null) return null;
                using var sr = new StreamReader(notesEntry.Open());
                string content = sr.ReadToEnd();
                string desc = ExtractDescriptionFromMarkdown(content);
                return string.IsNullOrWhiteSpace(desc) ? null : desc.Trim();
            }
            catch { return null; }
        }

        private string GetGalleryPath()
        {
            if (!string.IsNullOrEmpty(_currentGalleryPath) && Directory.Exists(_currentGalleryPath))
            {
                return _currentGalleryPath;
            }
            return GalleryService.GetGalleryPath();
        }

        private void ComponentBox_Changed(object sender, RoutedEventArgs e)
        {
            UpdateComponentStatuses();
        }

        private void UpdateComponentStatuses()
        {
            if (string.IsNullOrEmpty(_builderProjectPath)) return;

            // Handle Source Security Warning Panel
            SourceWarningPanel.Visibility = (IncludeSourceBox.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed;
            SourcePathPreview.Text = _builderProjectPath;

            try {
                var selectedEnv = EnvComboBox.SelectedItem as BuildEnv ?? _detectedEnvs.FirstOrDefault();
                var status = _bundleService.GetComponentStatus(_builderProjectPath, _builderDataDir, selectedEnv);

                // 1. Source Status
                if (IncludeSourceBox.IsChecked == true) {
                    SourceStatusText.Text = status.SourceStatus;
                    SourceStatusText.Foreground = status.SourceOk ? (System.Windows.Media.Brush)FindResource("SuccessBrush") : System.Windows.Media.Brushes.Crimson;
                } else {
                    SourceStatusText.Text = "";
                }

                // 2. Firmware Status
                if (IncludeFirmwareBox.IsChecked == true) {
                    FirmwareStatusText.Text = status.FirmwareStatus;
                    FirmwareStatusText.Foreground = status.FirmwareOk ? (System.Windows.Media.Brush)FindResource("SuccessBrush") : System.Windows.Media.Brushes.Crimson;
                } else {
                    FirmwareStatusText.Text = "";
                }

                // 3. Data Status
                if (IncludeDataBox.IsChecked == true) {
                    DataStatusText.Text = status.DataStatus;
                    DataStatusText.Foreground = status.DataOk ? (System.Windows.Media.Brush)FindResource("SuccessBrush") : System.Windows.Media.Brushes.Crimson;
                } else {
                    DataStatusText.Text = "";
                }
            } catch {
                // Silent fail for UI status
            }
        }


        private void BundleImage_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files.Length > 0)
                {
                    string ext = Path.GetExtension(files[0]).ToLower();
                    string[] allowed = { ".png", ".jpg", ".jpeg", ".bmp" };
                    if (allowed.Contains(ext))
                    {
                        try
                        {
                            var bitmap = new BitmapImage();
                            bitmap.BeginInit();
                            bitmap.UriSource = new Uri(files[0]);
                            bitmap.DecodePixelWidth = 400;
                            bitmap.EndInit();
                            BundlePreviewImage.Source = bitmap;
                            BundleImagePlaceholder.Visibility = Visibility.Collapsed;
                            _builderPendingImagePath = files[0];
                            _builderPendingVideoPath = null; // Clear video if image dropped
                            _mediaExplicitlyRemoved = false; // Reset if new file dropped
                        }
                        catch (Exception ex)
                        {
                            ModernMessageBox.Show(this, "Failed to load image: " + ex.Message, "Invalid Image", ModernMessageBox.IconType.Error);
                        }
                    }
                    else if (ext == ".mp4")
                    {
                        _builderPendingVideoPath = files[0];
                        _builderPendingImagePath = null; // Clear image if video dropped
                        _mediaExplicitlyRemoved = false; // Reset if new file dropped
                        BundlePreviewImage.Source = ThumbnailService.GetThumbnail(files[0], 400, 300);
                        BundleImagePlaceholder.Visibility = Visibility.Collapsed;
                    }
                }
            }
        }

        private void RemoveBundleImage_Click(object sender, RoutedEventArgs e)
        {
            _builderPendingImagePath = null;
            _builderPendingVideoPath = null;
            _mediaExplicitlyRemoved = true; // Mark as explicitly removed
            BundlePreviewImage.Source = null;
            BundleImagePlaceholder.Visibility = Visibility.Visible;

            // Clear the thumbnail cache for this bundle name since the media is being removed/changed
            string outName = BundleNameBox.Text.Trim();
            if (!string.IsNullOrEmpty(outName))
            {
                GalleryService.ClearThumbnailCache(outName);
            }
        }

        private async void BuildBundle_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_builderProjectPath))
            {
                ModernMessageBox.Show(this, "Please select a project root first!", "Missing Project", ModernMessageBox.IconType.Question);
                return;
            }

            // 1. Determine target path and check for existing bundle
            string outName = BundleNameBox.Text.Trim();
            if (string.IsNullOrEmpty(outName)) outName = "NewBundle";
            foreach (char c in Path.GetInvalidFileNameChars()) outName = outName.Replace(c, '_');

            string galleryPath = GetGalleryPath();
            string zipPath = Path.Combine(galleryPath, outName + ".zip");
            _lastGeneratedZipPath = zipPath;

            bool zipAlreadyExists = File.Exists(zipPath);

            // 2. IMMEDIATE OVERWRITE CHECK
            if (zipAlreadyExists)
            {
                System.Diagnostics.Debug.WriteLine($"[DEBUG] Zip exists at {zipPath}");
                if (!ModernMessageBox.ShowConfirm(this, $"Bundle '{outName}.zip' already exists! Overwrite?", "Confirm Overwrite")) return;
            }

            // 0. Resolve environment first so we have the binPath for notes generation
            var selectedEnv = EnvComboBox.SelectedItem as BuildEnv ?? (_detectedEnvs.Count > 0 ? _detectedEnvs[0] : null);
            if (selectedEnv == null)
            {
                ModernMessageBox.Show(this, "Please select an environment from the list!", "Configuration missing", ModernMessageBox.IconType.Question);
                return;
            }

            bool includeFirmware = IncludeFirmwareBox.IsChecked == true;
            if (includeFirmware && !File.Exists(selectedEnv.BinPath))
            {
                ModernMessageBox.Show(this, "Selected environment binary is missing! Please build the project in PlatformIO first.", "Build missing", ModernMessageBox.IconType.Error);
                return;
            }

            string? descriptionToUse = null;
            bool aiEnabled = UseAiDescriptionBox.IsChecked == true;

            string stagingPath = GetStagingNotesPath();
            System.Diagnostics.Debug.WriteLine($"[DEBUG] Build Click: aiEnabled={aiEnabled}, zipExists={zipAlreadyExists}");

            if (!aiEnabled)
            {
                // Path 2 & 4: AI is not enabled
                // Clean up any stale staging file right now
                try { File.Delete(stagingPath); } catch { }

                if (zipAlreadyExists)
                {
                    // Directly inspect the target ZIP file being overwritten
                    string? existingDesc = ExtractDescriptionFromZip(zipPath);
                    if (!string.IsNullOrEmpty(existingDesc))
                    {
                        int lineCount = existingDesc.Trim().Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None).Length;
                        int charCount = existingDesc.Length;

                        string promptMsg =
                            $"An existing project description was found in '{Path.GetFileName(zipPath)}':\n\n" +
                            $"• Length: {lineCount} line(s) ({charCount:N0} characters)\n\n" +
                            $"Wrangler will regenerate the bundle metadata and specs at the top of the documentation.\n\n" +
                            $"Do you want to preserve the \"Project Description\" portion of the docs?\n\n" +
                            $"• Click 'YES' to preserve the existing project description\n" +
                            $"• Click 'NO' to replace it with a fresh blank template\n" +
                            $"• Click 'CANCEL' to abort building";

                        var choice = ModernMessageBox.ShowYesNoCancel(this, promptMsg, "Preserve Project Description?");
                        if (choice == ModernMessageBox.ConfirmResult.Cancel)
                        {
                            return; // Drop out and do nothing, stays on tab
                        }
                        else if (choice == ModernMessageBox.ConfirmResult.Yes)
                        {
                            descriptionToUse = existingDesc;
                            _builderRecoveredDescription = existingDesc;
                        }
                    }
                }
            }
            else
            {
                // Path 1 & 3: AI is enabled
                // No reuse prompts. Generate fresh markdown and WRITE it to the staging file 
                // so it's ready for the user to edit when the AI prompt appears.
                string? iconName = null;
                if (!string.IsNullOrEmpty(_builderPendingImagePath)) iconName = "icon" + Path.GetExtension(_builderPendingImagePath);
                else if (!string.IsNullOrEmpty(_builderPendingVideoPath)) iconName = "preview.mp4";

                var freshNotes = BundleNotesService.GenerateNotes(_builderProjectPath, outName, BundleSummaryBox.Text,
                    IncludeSourceBox.IsChecked == true, includeFirmware, selectedEnv.BinPath,
                    IncludeDataBox.IsChecked == true, _builderDataDir, iconName, null,
                    IncludeLocalPathBox.IsChecked == true ? _builderProjectPath : null);
                try { File.WriteAllText(stagingPath, freshNotes); } catch { }
                }

                // 3. PREPARE OPTIONS
                var options = new BundleBuildOptions
                {
                    ProjectPath = _builderProjectPath,
                    BundleName = outName,
                    TargetGalleryPath = galleryPath,
                    Summary = BundleSummaryBox.Text,
                IncludeSource = IncludeSourceBox.IsChecked == true,
                IncludeFirmware = includeFirmware,
                IncludeData = IncludeDataBox.IsChecked == true,
                IncludeLocalPath = IncludeLocalPathBox.IsChecked == true,
                SelectedBinPath = selectedEnv.BinPath,
                DataDir = _builderDataDir,

                PendingImagePath = _builderPendingImagePath,
                PendingVideoPath = _builderPendingVideoPath,
                UseAiDescription = UseAiDescriptionBox.IsChecked == true,
                RecoveredDescription = descriptionToUse, // Pass the chosen one
                CustomAssetPaths = _customAssetPaths,
                CarryOverEntries = _carryOverEntries.ToList(),
                ScavengePath = zipAlreadyExists ? zipPath : null,
                SecurityHits = _securityHits
            };

            // 4. EXECUTE BUILD via SERVICE
            try
            {
                var result = await _bundleService.BuildBundleAsync(options, async () => {
                    bool isConfirmed = false;
                    await Application.Current.Dispatcher.InvokeAsync(() => {
                        var pasteWin = new AiPasteWindow();
                        pasteWin.Owner = this;
                        if (pasteWin.ShowDialog() == true) isConfirmed = true;
                    });
                    return isConfirmed;
                });

                if (result.isAborted) return;

                _lastGeneratedZipPath = zipPath;
                ModernMessageBox.Show(this, "New bundle created successfully!\n\nLocation: " + zipPath, "Build Success", ModernMessageBox.IconType.Success);
                UpdateGalleryView();
                
                // CRITICAL: Clear newly added assets after success so they don't double up on the next build pass
                _customAssetPaths.Clear();
                UpdateCustomAssetCount();
                
                // Show the markdown viewer for the user to review
                if (!string.IsNullOrEmpty(result.mdContent))
                {
                    // KEEP STATE FRESH: Extract the description from what we just built
                    // so if the user goes back and builds again, the state accurately reflects the new ZIP.
                    string extractedDesc = ExtractDescriptionFromMarkdown(result.mdContent);
                    if (!string.IsNullOrEmpty(extractedDesc))
                    {
                        _builderRecoveredDescription = extractedDesc;
                        System.Diagnostics.Debug.WriteLine($"[DEBUG] Build Success: Freshly extracted description length = {_builderRecoveredDescription.Length}");
                    }

                    var viewer = new BundleMarkdownWindow(result.mdContent, outName, _builderPendingImagePath ?? "");
                    viewer.Show();
                }

                _currentStep = 1;
                UpdateWizardUI();
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, "Build Failed: " + ex.Message, "Process Error", ModernMessageBox.IconType.Error);
            }
            finally
            {
            }
        }






        public void CopyZipPath_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_lastGeneratedZipPath))
            {
                ModernMessageBox.Show(this, "No bundle has been generated in this session yet!", "Information", ModernMessageBox.IconType.Question);
                return;
            }

            try
            {
                Clipboard.SetText(_lastGeneratedZipPath);
                ModernMessageBox.Show(this, "The ZIP file path has been successfully copied to your clipboard.", "Clipboard Success");
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, "Failed to copy path: " + ex.Message, "System Error", ModernMessageBox.IconType.Error);
            }
        }


        private bool IsSubstantialDescription(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            
            bool containsPlaceholder = text.Contains("Don't be lazy", StringComparison.OrdinalIgnoreCase);
            if (containsPlaceholder) return false;

            string trimmed = text.Trim();
            int lineCount = trimmed.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Length;
            bool hasBullets = trimmed.Contains("- ") || trimmed.Contains("* ");

            // Lenient check: If it's more than 100 chars, or has multiple lines, or has bullet points
            return (trimmed.Length > 100 || lineCount > 4 || hasBullets);
        }



        private string GetStagingNotesPath()
        {
            string appDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ESP32_Wrangler");
            Directory.CreateDirectory(appDataFolder);
            return Path.Combine(appDataFolder, "tempNotes.md");
        }

        private async void UseAiDescriptionBox_Changed(object sender, RoutedEventArgs e)
        {
            if (AiPromptPanel == null) return;
            bool isChecked = UseAiDescriptionBox.IsChecked == true;
            AiPromptPanel.Visibility = isChecked ? Visibility.Visible : Visibility.Collapsed;

            if (isChecked)
            {
                await RefreshAiPrompt();
            }
        }

        private async Task RefreshAiPrompt()
        {
            if (UseAiDescriptionBox.IsChecked != true) return;

            string stagingPath = GetStagingNotesPath();
            var selectedEnv = EnvComboBox.SelectedItem as BuildEnv ?? (_detectedEnvs.Count > 0 ? _detectedEnvs[0] : null);

            // Generate and write the current notes to the staging file so the AI has something to read
            var harvestResult = await _bundleService.HarvestMetadataAsync(new BundleBuildOptions {
                ProjectPath = _builderProjectPath,
                BundleName = BundleNameBox.Text,
                Summary = BundleSummaryBox.Text,
                IncludeSource = IncludeSourceBox.IsChecked == true,
                IncludeFirmware = IncludeFirmwareBox.IsChecked == true,
                IncludeData = IncludeDataBox.IsChecked == true,
                SelectedBinPath = selectedEnv?.BinPath,
                DataDir = _builderDataDir,
                PendingImagePath = _builderPendingImagePath,
                PendingVideoPath = _builderPendingVideoPath,
                RecoveredDescription = _builderRecoveredDescription,
                UseAiDescription = true
            });
            string mdContent = harvestResult.NotesContent;
            try
            {
                File.WriteAllText(stagingPath, mdContent);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Failed to write staging notes: " + ex.Message);
            }

            string templatePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "AI Prompt", "AI_prompt_template.txt");
            string finalPrompt = "";

            if (File.Exists(templatePath))
            {
                try
                {
                    string template = File.ReadAllText(templatePath);
                    finalPrompt = template.Replace("{{PROJECT_PATH}}", _builderProjectPath)
                                         .Replace("{{STAGING_PATH}}", stagingPath);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("Error reading AI template: " + ex.Message);
                }
            }

            // Fallback if template is missing or failed to load
            if (string.IsNullOrEmpty(finalPrompt))
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("Please perform a deep architectural and logical analysis of the ESP32 project located at:");
                sb.AppendLine($"\"{_builderProjectPath}\"");
                sb.AppendLine("I need you to generate a \"Detailed Project Description\" based on your findings in the source code (logic, UI structure, networking, and sensor handling).");
                sb.AppendLine();
                sb.AppendLine("Once you have the analysis:");
                sb.AppendLine($"1. Read the existing staging file at: \"{stagingPath}\"");
                sb.AppendLine($"2. Write your findings ONLY back to that same file under the project description section.");
                sb.AppendLine("3. Do NOT duplicate any information (features, technical specs, or summaries) that is already present in the existing file. Focus on adding fresh technical depth and insights you discovered that are currently missing.");
                finalPrompt = sb.ToString();
            }

            try
            {
                Clipboard.SetText(finalPrompt);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Failed to copy AI prompt to clipboard: " + ex.Message);
            }
        }
    }
}
