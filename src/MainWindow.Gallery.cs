using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ESP32_Wrangler.Services;

namespace ESP32_Wrangler
{
    public partial class MainWindow
    {
        // ─────────────────────────────────────────────────────────────────────
        // Checkbox handler — DataTrigger drives all visual updates automatically
        // ─────────────────────────────────────────────────────────────────────
        private void UseUsbFlashChk_Changed(object sender, RoutedEventArgs e) { }

        // ─────────────────────────────────────────────────────────────────────
        // ContextMenu.Opened — hide BOTH/LFS items when USB mode is on.
        // Uses the Opened event instead of binding because ContextMenu lives
        // outside the visual tree and can't reach UseUsbFlashChk via ElementName.
        // ─────────────────────────────────────────────────────────────────────
        private void DeployContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            if (sender is ContextMenu menu)
            {
                bool isUsb = UseUsbFlashChk.IsChecked == true;
                foreach (var item in menu.Items.OfType<MenuItem>())
                {
                    string tag = item.Tag?.ToString() ?? "";
                    if (tag == "BOTH" || tag == "LFS")
                        item.Visibility = isUsb ? Visibility.Collapsed : Visibility.Visible;
                }
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // USB firmware flash — extracts firmware.bin from the bundle zip and
        // flashes it directly via PlatformIO's bundled esptool. No project
        // directory required.
        // ─────────────────────────────────────────────────────────────────────
        private async Task GalleryFlashFirmwareViaUsb(ProjectBundle bundle)
        {
            // ── GUARD CHECKS ─────────────────────────────────────────────────
            if (!bundle.HasFirmware)
            {
                ModernMessageBox.Show(this,
                    "This bundle does not contain a firmware.bin file.",
                    "No Firmware", ModernMessageBox.IconType.Error);
                return;
            }

            if (_isFlashing || _buildService.IsRunning)
            {
                ModernMessageBox.Show(this,
                    "A build or flash operation is already in progress.",
                    "Busy", ModernMessageBox.IconType.Error);
                return;
            }

            // ── RESOLVE ESPTOOL ──────────────────────────────────────────────
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string pioPackages = Path.Combine(userProfile, ".platformio", "packages");
            string pythonPath = Path.Combine(userProfile, ".platformio", "penv", "Scripts", "python.exe");

            if (!Directory.Exists(pioPackages))
            {
                ModernMessageBox.Show(this,
                    "PlatformIO packages folder not found.\n\nEnsure PlatformIO is installed.",
                    "PlatformIO Not Found", ModernMessageBox.IconType.Error);
                return;
            }

            // Glob handles versioned folder names like tool-esptoolpy@4.7.0
            string? esptoolDir = Directory.GetDirectories(pioPackages, "tool-esptoolpy*")
                                          .OrderByDescending(d => d)
                                          .FirstOrDefault();

            if (esptoolDir == null)
            {
                ModernMessageBox.Show(this,
                    "esptool package not found under PlatformIO packages.\n\n" +
                    "Please open a PlatformIO project in the Builder tab and compile " +
                    "it at least once to download required packages.",
                    "esptool Not Found", ModernMessageBox.IconType.Error);
                return;
            }

            // Prefer standalone exe (newer PlatformIO); fall back to .py via python
            string exePath = Path.Combine(esptoolDir, "esptool.exe");
            string pyPath = Path.Combine(esptoolDir, "esptool.py");
            string executable;
            string? scriptPath;

            if (File.Exists(exePath))
            {
                executable = exePath;
                scriptPath = null;
            }
            else if (File.Exists(pyPath) && File.Exists(pythonPath))
            {
                executable = pythonPath;
                scriptPath = pyPath;
            }
            else
            {
                ModernMessageBox.Show(this,
                    "Could not find esptool executable or python.exe under PlatformIO.\n\n" +
                    $"Checked:\n  {exePath}\n  {pyPath}\n  {pythonPath}",
                    "esptool Not Found", ModernMessageBox.IconType.Error);
                return;
            }

            // ── CONFIRM ──────────────────────────────────────────────────────
            if (!ModernMessageBox.ShowConfirm(this,
                $"You are about to flash the firmware from '{bundle.Name}' over USB via esptool.\n" +
                $"(On a brand new board with no bootloader, you must use the OTA Console page to flash the board first)\n\n" +
                $"Make sure the ESP32 board is connected via USB cable.\n\nProceed?",
                "Confirm USB Flash"))
                return;

            // ── EXTRACT FIRMWARE ─────────────────────────────────────────────
            // Declared before try so finally can reference them
            string tempDir = Path.Combine(Path.GetTempPath(), "ESP32_Wrangler_USB",
                                             Guid.NewGuid().ToString("N"));
            string tempFwPath = Path.Combine(tempDir, "firmware.bin");
            string tempOtaDataPath = Path.Combine(tempDir, "otadata.bin");
            string? tempPartPath = null;

            try
            {
                Directory.CreateDirectory(tempDir);
                TransferStatus.Text = "Extracting firmware from bundle...";

                // Create a blank 8KB file for the otadata partition (0xFF bytes) to reset OTA state
                File.WriteAllBytes(tempOtaDataPath, Enumerable.Repeat((byte)0xFF, 8192).ToArray());

                using (var fs = new FileStream(bundle.ZipPath, FileMode.Open,
                                               FileAccess.Read, FileShare.ReadWrite))
                using (var archive = new ZipArchive(fs, ZipArchiveMode.Read))
                {
                    var fwEntry = archive.Entries.FirstOrDefault(e =>
                        e.FullName.Equals("firmware.bin", StringComparison.OrdinalIgnoreCase));

                    if (fwEntry == null)
                    {
                        ModernMessageBox.Show(this,
                            "firmware.bin was not found inside the bundle zip.",
                            "Extraction Error", ModernMessageBox.IconType.Error);
                        return;   // finally still runs and cleans up tempDir
                    }

                    using (var entryStream = fwEntry.Open())
                    using (var outStream = File.Create(tempFwPath))
                    {
                        await entryStream.CopyToAsync(outStream);
                    }

                    // Extract bundled partitions.bin if present at root of zip
                    var partEntry = archive.Entries.FirstOrDefault(e =>
                        e.FullName.Equals("partitions.bin", StringComparison.OrdinalIgnoreCase));

                    if (partEntry != null)
                    {
                        string candidatePartPath = Path.Combine(tempDir, "partitions.bin");
                        using (var partStream = partEntry.Open())
                        using (var outPartStream = File.Create(candidatePartPath))
                        {
                            await partStream.CopyToAsync(outPartStream);
                        }

                        if (new FileInfo(candidatePartPath).Length > 0)
                        {
                            tempPartPath = candidatePartPath;
                        }
                    }
                }

                if (FirmwareHeaderParser.TryReadTargetChipId(tempFwPath, out uint targetChipId, out string readErr))
                {
                    if (!FirmwareHeaderParser.ValidateChipCompatibility(targetChipId, _connectionService.CurrentChipInfo, out bool isMismatch, out string chipMsg))
                    {
                        if (isMismatch)
                        {
                            ModernMessageBox.Show(this, chipMsg, "Firmware Target Mismatch", ModernMessageBox.IconType.Error);
                            return;
                        }
                    }
                    else if (!string.IsNullOrEmpty(chipMsg))
                    {
                        _consoleService.PrintBanner("CHIP CHECK", chipMsg);
                    }
                }

                // ── SETUP UI ──────────────────────────────────────────────────
                // Set all busy flags before starting so any concurrent clicks are blocked.
                // ResetUiAfterBuild() (fired by OnBuildComplete) will reset most of these
                // automatically when esptool exits. The finally block handles the rest.
                _isFlashing = true;
                _isConsolePaused = true;
                _isBusyWithTransfer = true;
                _realFlashStarted = false;
                TransferProgress.Value = 0;
                TransferProgress.Maximum = 100;
                TransferProgress.IsIndeterminate = false;
                Mouse.OverrideCursor = Cursors.Wait;

                // Disable OTA console buttons — ResetUiAfterBuild re-enables them
                BuildProjectBtn.IsEnabled = false;
                FlashUSBProjectBtn.IsEnabled = false;
                CleanProjectBtn.IsEnabled = false;

                _consoleService.PrintBanner("FLASHING (USB) STARTED", $"BUNDLE: {bundle.Name}");

                // ── FLASH ─────────────────────────────────────────────────────
                // NOTE: When RunEsptoolAsync completes, OnBuildComplete fires from
                // the background thread via Dispatcher.InvokeAsync → ResetUiAfterBuild
                // runs BEFORE this await returns. It resets: _isFlashing,
                // _isConsolePaused, TransferProgress, OTA console buttons, cursors.
                bool success = await _buildService.RunEsptoolAsync(
                    executable, scriptPath, tempFwPath, tempOtaDataPath, "Flashing (USB)", _connectionService.CurrentChipInfo, tempPartPath);

                // ── POST-FLASH ────────────────────────────────────────────────
                if (success)
                {
                    UseUsbFlashChk.IsChecked = false;   // spec: auto-uncheck on success
                    ModernMessageBox.Show(this,
                        $"'{bundle.Name}' firmware flashed successfully via USB!",
                        "Flash Complete");
                }
                else
                {
                    ModernMessageBox.Show(this,
                        "USB flash failed.\n\nCheck the OTA Console tab for esptool output.",
                        "Flash Failed", ModernMessageBox.IconType.Error);
                }
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this,
                    "USB Flash Error: " + ex.Message,
                    "Error", ModernMessageBox.IconType.Error);
            }
            finally
            {
                // Items not reset by ResetUiAfterBuild, plus full safety-net for
                // the error path where RunEsptoolAsync was never called:
                _isBusyWithTransfer = false;
                TransferStatus.Text = "Idle";
                _isFlashing = false;
                _isConsolePaused = false;
                Mouse.OverrideCursor = null;
                this.Cursor = null;
                BuildProjectBtn.IsEnabled = true;
                BuildProjectBtn.Content = "🔨 Compile";
                FlashUSBProjectBtn.IsEnabled = true;
                CleanProjectBtn.IsEnabled = true;
                TransferProgress.Value = 0;

                // Best-effort temp directory cleanup
                try
                {
                    if (Directory.Exists(tempDir))
                        Directory.Delete(tempDir, true);
                }
                catch { }
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // Gallery Navigation State
        // ─────────────────────────────────────────────────────────────────────
        private System.Collections.Generic.Stack<string> _galleryPathStack = new System.Collections.Generic.Stack<string>();
        private string _currentGalleryPath = "";

        private void FolderCard_Click(object sender, RoutedEventArgs e)
        {
            var bundle = (sender as FrameworkElement)?.Tag as ProjectBundle
                      ?? (sender as FrameworkElement)?.DataContext as ProjectBundle;

            if (bundle != null && bundle.IsFolder)
            {
                if (string.IsNullOrEmpty(_currentGalleryPath))
                {
                    _currentGalleryPath = GalleryService.GetGalleryPath();
                }

                _galleryPathStack.Push(_currentGalleryPath);
                _currentGalleryPath = bundle.FolderPath;

                UpdateGalleryView();
            }
        }

        private void GalleryNavigateUp_Click(object sender, RoutedEventArgs e)
        {
            if (_galleryPathStack.Count > 0)
            {
                _currentGalleryPath = _galleryPathStack.Pop();
                UpdateGalleryView();
            }
        }

        private void UpdateGalleryView()
        {
            var newBundles = GalleryService.LoadBundles(_currentGalleryPath);
            Bundles.Clear();
            foreach (var b in newBundles) Bundles.Add(b);

            if (Bundles.Count > 0 && SelectedBundle == null) SelectedBundle = Bundles[0];

            if (_galleryPathStack.Count > 0)
            {
                GalleryUpBtn.Visibility = Visibility.Visible;
                string relativePath = _currentGalleryPath.Replace(GalleryService.GetGalleryPath(), "").TrimStart('\\', '/');
                GalleryBreadcrumbTxt.Text = "Gallery / " + relativePath.Replace(@"\", " / ");
            }
            else
            {
                GalleryUpBtn.Visibility = Visibility.Collapsed;
                GalleryBreadcrumbTxt.Text = "Gallery /";
                _currentGalleryPath = ""; // reset to root
            }
        }

        private void DeleteGalleryFolder_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is ProjectBundle bundle && bundle.IsFolder)
            {
                if (ModernMessageBox.ShowConfirm(this, $"Are you sure you want to delete the folder '{bundle.Name}'?\n\nThis will move the folder and its contents to the Windows Recycle Bin.", "Confirm Delete"))
                {
                    try
                    {
                        if (Directory.Exists(bundle.FolderPath))
                        {
                            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(
                                bundle.FolderPath,
                                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                            UpdateGalleryView();
                        }
                    }
                    catch (Exception ex)
                    {
                        ModernMessageBox.Show(this, "Delete Failed: " + ex.Message, "Process Error", ModernMessageBox.IconType.Error);
                    }
                }
            }
        }
    }
}
