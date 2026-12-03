using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ESP32_Wrangler.Models;
using ESP32_Wrangler.Services;
using ESP32_Wrangler.Constants;

namespace ESP32_Wrangler
{
    public partial class MainWindow
    {
        private async Task DeployLittleFsOnly(ProjectBundle bundle)
        {
            string baseUrl = _connectionService.GetBaseUrl();
            if (string.IsNullOrEmpty(baseUrl))
            {
                ModernMessageBox.Show(this, "Please connect to an ESP32 board before attempting to send files.", "Board not connected ?", ModernMessageBox.IconType.Error);
                return;
            }

            if (!File.Exists(bundle.ZipPath))
            {
                ModernMessageBox.Show(this, $"Bundle zip not found at: {bundle.ZipPath}", "Deploy Error", ModernMessageBox.IconType.Error);
                return;
            }

            try
            {
                // PRE-FLIGHT: Calculate Size and Check Space
                long totalBundleSize = 0;
                List<ZipArchiveEntry> dataEntries;

                using (ZipArchive archive = ZipFile.OpenRead(bundle.ZipPath))
                {
                    dataEntries = archive.Entries
                        .Where(e => e.FullName.StartsWith("data/", StringComparison.OrdinalIgnoreCase))
                        .Where(e => !e.FullName.EndsWith("/")) // Only count files for size
                        .ToList();

                    if (dataEntries.Count == 0)
                    {
                        ModernMessageBox.Show(this, "This bundle contains no 'data' folder for LittleFS deployment.", "Invalid Bundle", ModernMessageBox.IconType.Error);
                        return;
                    }

                    totalBundleSize = dataEntries.Sum(e => e.Length);
                }

                // Refresh Board Info one last time before starting
                await LoadEsp32StorageInfo();
                long freeSpace = _esp32TotalBytes - _esp32UsedBytes;

                // Launch Custom Confirm Dialog
                string confirmMsg = "This will write the LittleFS data files from the data folder in the bundle. Existing files will not be affected unless they have the same name, in which case existing files will be overwritten.";
                if (!DeployConfirmWindow.Show(this, "LittleFS Files Deployment", confirmMsg, totalBundleSize, freeSpace)) return;

                // BEGIN DEPLOYMENT
                _isBusyWithTransfer = true;
                Mouse.OverrideCursor = Cursors.Wait;
                TransferStatus.Text = "Starting Deployment...";
                TransferProgress.IsIndeterminate = false;
                TransferProgress.Maximum = dataEntries.Count;
                TransferProgress.Value = 0;

                using (ZipArchive archive = ZipFile.OpenRead(bundle.ZipPath))
                {
                    // Re-fetch since previous entries are disposed from the first 'using'
                    var currentEntries = archive.Entries
                        .Where(e => e.FullName.StartsWith("data/", StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    int count = 0;
                    foreach (var entry in currentEntries)
                    {
                        string relativePath = entry.FullName.Substring(5);
                        if (string.IsNullOrEmpty(relativePath)) continue;

                        string destPath = "/" + relativePath.TrimStart('/');
                        TransferStatus.Text = $"Deploying Data: {relativePath}";

                        if (entry.FullName.EndsWith("/"))
                        {
                            await _http.GetAsync($"{baseUrl}{EspApi.MkDir}?path={Uri.EscapeDataString(destPath)}");
                        }
                        else
                        {
                            string? dir = Path.GetDirectoryName(destPath.Replace("/", "\\"))?.Replace("\\", "/");
                            if (!string.IsNullOrEmpty(dir) && dir != "/")
                            {
                                await _http.GetAsync($"{baseUrl}{EspApi.MkDir}?path={Uri.EscapeDataString(dir)}");
                            }

                            using (var stream = entry.Open())
                            {
                                await UploadFromZipStream(stream, destPath, entry.Length);
                            }
                        }

                        count++;
                        TransferProgress.Value = count;
                    }
                }
                _esp32BackStack.Clear();
                await LoadEsp32Directory(GetEsp32RootPath());
                await LoadEsp32StorageInfo();
                SetStatusTemporarily($"Successfully deployed '{bundle.Name}' data!");
                
                ModernMessageBox.Show(this, 
                    $"Successfully deployed all data files from '{bundle.Name}' to the ESP32 board.", 
                    "Deployment Success");
            }
            catch (Exception ex)
            {
                string extraInfo = "";
                if (!ex.Message.Contains("ACCESS DENIED") && !ex.Message.Contains("Board Message:"))
                {
                    extraInfo = "\n\nServer is not responding, are you sure the current board code has the Mongoose Server running ?\n" +
                                     "If you havent burnt that firmware version yet, you can do this via usb cable and then use wifi OTA from then onwards";
                }

                TransferStatus.Text = "Deployment Error: " + ex.Message;
                ModernMessageBox.Show(this, "Deployment Error: " + ex.Message + extraInfo, "Error", ModernMessageBox.IconType.Error);
            }
            finally
            {
                TransferProgress.Value = 0;
                Mouse.OverrideCursor = null;
                _isBusyWithTransfer = false;
            }
        }

        private async Task UploadFromZipStream(Stream source, string destPath, long fileSize)
        {
            string baseUrl = _connectionService.GetBaseUrl();
            IProgress<TransferProgressReport>? progress = null;
            if (fileSize > 256 * 1024)
            {
                progress = new Progress<TransferProgressReport>(p =>
                {
                    TransferStatus.Text = $"Deploying File: {Path.GetFileName(destPath)} ({p.Status})";
                });
            }

            await _transferService.UploadStreamAsync(source, destPath, fileSize, 0, baseUrl, progress, Path.GetFileName(destPath));
        }

        public async Task DeployFirmwareOnly(ProjectBundle bundle)
        {
            string baseUrl = _connectionService.GetBaseUrl();
            if (string.IsNullOrEmpty(baseUrl))
            {
                ModernMessageBox.Show(this, "Please connect to an ESP32 board before attempting to send files.", "Board not connected ?", ModernMessageBox.IconType.Error);
                return;
            }

            try
            {
                // Check if firmware.bin exists in zip and validate target chip
                long fwSize = 0;
                using (ZipArchive archive = ZipFile.OpenRead(bundle.ZipPath))
                {
                    var fwEntry = archive.Entries.FirstOrDefault(e => e.Name.Equals("firmware.bin", StringComparison.OrdinalIgnoreCase));
                    if (fwEntry == null)
                    {
                        ModernMessageBox.Show(this, "This bundle contains no 'firmware.bin' file for application updates.", "Invalid Bundle", ModernMessageBox.IconType.Error);
                        return;
                    }
                    fwSize = fwEntry.Length;

                    // Read header and validate chip compatibility
                    using (var stream = fwEntry.Open())
                    {
                        if (FirmwareHeaderParser.TryReadTargetChipId(stream, out uint targetChipId, out string readErr))
                        {
                            await LoadEsp32StorageInfo();
                            if (!FirmwareHeaderParser.ValidateChipCompatibility(targetChipId, _connectionService.CurrentChipInfo, out bool isMismatch, out string chipMsg))
                            {
                                if (isMismatch)
                                {
                                    ModernMessageBox.Show(this, chipMsg, "Firmware Target Mismatch", ModernMessageBox.IconType.Error);
                                    return;
                                }
                            }
                        }
                    }
                }

                // Show Confirm Dialog
                string msg = $"Deploy '{bundle.Name}' Firmware?\n\nThis will update the application binary (Firmware) over wifi.\nYour existing firware will be overwritten, but your LittleFS data will remain intact.";
                if (DeployConfirmWindow.Show(this, "Firmware Update Confirmation", msg))
                {
                    _isBusyWithTransfer = true;
                    Mouse.OverrideCursor = Cursors.Wait;
                    TransferStatus.Text = "Starting OTA Update...";
                    TransferProgress.IsIndeterminate = false;
                    TransferProgress.Maximum = fwSize;
                    TransferProgress.Value = 0;

                    using (ZipArchive archive = ZipFile.OpenRead(bundle.ZipPath))
                    {
                        var fwEntry = archive.Entries.First(e => e.Name.Equals("firmware.bin", StringComparison.OrdinalIgnoreCase));
                        using (var stream = fwEntry.Open())
                        {
                            await UploadFwFromZipStream(stream, fwSize);
                        }
                    }

                    SetStatusTemporarily("Firmware update successful!");
                    ModernMessageBox.Show(this, "Firmware update completed successfully! Your ESP32 has been updated.", "Flash Success");
                    Disconnect(isManual: true, clearList: false);
                    _ = RebootAndReconnectToBoardAsync(baseUrl);
                }
            }
            catch (Exception ex)
            {
                string extraInfo = "";
                if (!ex.Message.Contains("ACCESS DENIED") && !ex.Message.Contains("Board Message:"))
                {
                    extraInfo = "\n\nServer is not responding, are you sure the current board code has the Mongoose Server running ?\n" +
                                     "If you havent burnt that firmware version yet, you can do this via usb cable and then use wifi OTA from then onwards";
                }

                TransferStatus.Text = "OTA Error: " + ex.Message;
                ModernMessageBox.Show(this, "OTA Update Error: " + ex.Message + extraInfo, "Firmware update failed", ModernMessageBox.IconType.Error);
            }
            finally 
            { 
                TransferProgress.Value = 0; 
                Mouse.OverrideCursor = null; 
                _isBusyWithTransfer = false; 
            }
        }

        private async Task UploadFwFromZipStream(Stream source, long totalSize)
        {
            string baseUrl = _connectionService.GetBaseUrl();
            byte[] buffer = new byte[EspApi.NetworkChunkSize];
            int bytesRead;
            long offset = 0;

            while ((bytesRead = await source.ReadAsync(buffer, 0, buffer.Length)) > 0)
            {
                byte[] chunk = new byte[bytesRead];
                Array.Copy(buffer, 0, chunk, 0, bytesRead);
                
                var content = new ByteArrayContent(chunk);
                string url = $"{baseUrl}{EspApi.Ota}?offset={offset}&total={totalSize}";
                
                try
                {
                    using (var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15)))
                    {
                        var response = await _http.PostAsync(url, content, cts.Token);
                        if (!response.IsSuccessStatusCode)
                        {
                            throw new Exception(await GetBoardErrorMessage(response, "OTA", offset));
                        }
                    }
                }
                catch (TaskCanceledException)
                {
                    throw new Exception("Connection timed out (15s). The ESP32 likely crashed or rebooted during the OTA update. Ensure your partition table supports OTA (e.g., default_8MB.csv).");
                }
                catch (HttpRequestException ex)
                {
                    throw new Exception($"Network communication failed: {ex.Message}. The board may have reset.");
                }


                offset += bytesRead;
                TransferProgress.Value = offset;
                TransferStatus.Text = $"OTA Update: {(offset * 100 / totalSize)}%";
            }
        }
        public async Task DeployBoth(ProjectBundle bundle)
        {
            string baseUrl = _connectionService.GetBaseUrl();
            if (string.IsNullOrEmpty(baseUrl))
            {
                ModernMessageBox.Show(this, "Please connect to an ESP32 board before attempting to send files.", "Board not connected ?", ModernMessageBox.IconType.Error);
                return;
            }

            try
            {
                // PRE-FLIGHT: Check both
                long totalLfsSize = 0;
                long fwSize = 0;
                List<ZipArchiveEntry> dataEntries = new List<ZipArchiveEntry>();

                using (ZipArchive archive = ZipFile.OpenRead(bundle.ZipPath))
                {
                    dataEntries = archive.Entries
                        .Where(e => e.FullName.StartsWith("data/", StringComparison.OrdinalIgnoreCase))
                        .Where(e => !e.FullName.EndsWith("/"))
                        .ToList();

                    var fwEntry = archive.Entries.FirstOrDefault(e => e.Name.Equals("firmware.bin", StringComparison.OrdinalIgnoreCase));
                    
                    if (dataEntries.Count == 0 && fwEntry == null)
                    {
                        ModernMessageBox.Show(this, "This bundle contains neither 'data' nor 'firmware.bin'.", "Invalid Bundle", ModernMessageBox.IconType.Error);
                        return;
                    }
                    if (fwEntry != null)
                    {
                        fwSize = fwEntry.Length;
                        using (var stream = fwEntry.Open())
                        {
                            if (FirmwareHeaderParser.TryReadTargetChipId(stream, out uint targetChipId, out string readErr))
                            {
                                await LoadEsp32StorageInfo();
                                if (!FirmwareHeaderParser.ValidateChipCompatibility(targetChipId, _connectionService.CurrentChipInfo, out bool isMismatch, out string chipMsg))
                                {
                                    if (isMismatch)
                                    {
                                        ModernMessageBox.Show(this, chipMsg, "Firmware Target Mismatch", ModernMessageBox.IconType.Error);
                                        return;
                                    }
                                }
                            }
                        }
                    }
                    totalLfsSize = dataEntries.Sum(e => e.Length);
                }

                // Confirm Both
                string msg = $"Full Deployment for '{bundle.Name}'?\n\nThis will update BOTH the LittleFS data files and the application firmware binary. The board will reboot after completion.";
                string note = "Note: The LittleFS partition must already exist to transfer the data files. If it doesn't, flash a firmware first that creates the desired LittleFS partition.";
                await LoadEsp32StorageInfo();
                long freeSpace = _esp32TotalBytes - _esp32UsedBytes;

                if (!DeployConfirmWindow.Show(this, "Full Project Deployment", msg, totalLfsSize, freeSpace, note)) return;

                _isBusyWithTransfer = true;
                Mouse.OverrideCursor = Cursors.Wait;

                // STAGE 1: LittleFS
                if (dataEntries.Count > 0)
                {
                    TransferStatus.Text = "Stage 1/2: Deploying LittleFS Files...";
                    TransferProgress.Maximum = dataEntries.Count;
                    TransferProgress.Value = 0;

                    using (ZipArchive archive = ZipFile.OpenRead(bundle.ZipPath))
                    {
                        var currentEntries = archive.Entries.Where(e => e.FullName.StartsWith("data/", StringComparison.OrdinalIgnoreCase)).ToList();
                        int count = 0;
                        foreach (var entry in currentEntries)
                        {
                            string relativePath = entry.FullName.Substring(5);
                            if (string.IsNullOrEmpty(relativePath)) continue;
                            string destPath = "/" + relativePath.TrimStart('/');
                            
                            if (entry.FullName.EndsWith("/")) await _http.GetAsync($"{baseUrl}{EspApi.MkDir}?path={Uri.EscapeDataString(destPath)}");
                            else
                            {
                                string? dir = Path.GetDirectoryName(destPath.Replace("/", "\\"))?.Replace("\\", "/");
                                if (!string.IsNullOrEmpty(dir) && dir != "/") await _http.GetAsync($"{baseUrl}{EspApi.MkDir}?path={Uri.EscapeDataString(dir)}");
                                using (var stream = entry.Open()) await UploadFromZipStream(stream, destPath, entry.Length);
                            }
                            count++;
                            TransferProgress.Value = count;
                            TransferStatus.Text = $"Stage 1/2: {(count * 100 / dataEntries.Count)}% ({relativePath})";
                        }
                    }
                }

                // STAGE 2: Firmware
                if (fwSize > 0)
                {
                    TransferStatus.Text = "Stage 2/2: Updating Firmware...";
                    TransferProgress.Maximum = fwSize;
                    TransferProgress.Value = 0;

                    using (ZipArchive archive = ZipFile.OpenRead(bundle.ZipPath))
                    {
                        var fwEntry = archive.Entries.First(e => e.Name.Equals("firmware.bin", StringComparison.OrdinalIgnoreCase));
                        using (var stream = fwEntry.Open())
                        {
                            await UploadFwFromZipStream(stream, fwSize);
                        }
                    }
                }

                SetStatusTemporarily("Full deployment successful!");
                ModernMessageBox.Show(this, "The complete project has been deployed successfully! Your ESP32 has been updated and will now reboot.", "Deployment Success");
                Disconnect(isManual: true, clearList: false);
                _ = RebootAndReconnectToBoardAsync(baseUrl);
            }
            catch (Exception ex)
            {
                string extraInfo = "";
                if (!ex.Message.Contains("ACCESS DENIED") && !ex.Message.Contains("Board Message:"))
                {
                    extraInfo = "\n\nServer is not responding, are you sure the current board code has the Mongoose Server running ?\n" +
                                     "If you havent burnt that firmware version yet, you can do this via usb cable and then use wifi OTA from then onwards";
                }

                TransferStatus.Text = "Deployment Error: " + ex.Message;
                ModernMessageBox.Show(this, "Deployment failed during transfer: " + ex.Message + extraInfo, "Process Failed", ModernMessageBox.IconType.Error);
            }
            finally
            {
                TransferProgress.Value = 0;
                Mouse.OverrideCursor = null;
                _isBusyWithTransfer = false;
            }
        }
    }
}
