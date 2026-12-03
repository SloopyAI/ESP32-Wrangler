using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using ESP32_Wrangler.Models;
using ESP32_Wrangler.Constants;
using ESP32_Wrangler.Services;

namespace ESP32_Wrangler
{
    public partial class MainWindow
    {
        private async Task ProcessAndUploadSingleVideo(
            FileItem item,
            string? targetPath = null,
            bool deleteSourceOnSuccess = false,
            string? overrideName = null,
            bool skipRefresh = false)
        {
            try
            {
                _isBusyWithTransfer = true;

                bool isLocal = item.Path.Contains(":") || item.Path.StartsWith("\\\\");
                bool isTargetEsp32 = targetPath == null
                    || (!targetPath.Contains(":") && !targetPath.StartsWith("\\\\"));

                string intermediateDir = isTargetEsp32
                    ? Path.Combine(Path.GetTempPath(), "ESP32_FileDrop")
                    : (targetPath ?? _currentLocalPath);

                Directory.CreateDirectory(intermediateDir);

                // Startup scratch cleanup (older than 24h)
                try
                {
                    string dropDir = Path.Combine(Path.GetTempPath(), "ESP32_FileDrop");
                    if (Directory.Exists(dropDir))
                    {
                        foreach (var f in Directory.GetFiles(dropDir))
                        {
                            if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1))
                                try { File.Delete(f); } catch { }
                        }
                    }
                }
                catch { }

                string sourceVideoPath;
                bool isTemporaryLocalFile = false;

                if (isLocal)
                {
                    sourceVideoPath = item.Path;
                }
                else
                {
                    // Remote ESP32 file: stream directly to disk (prevents Large Object Heap RAM fragmentation)
                    string tempName = overrideName ?? item.Name;
                    sourceVideoPath = Path.Combine(intermediateDir, tempName);
                    isTemporaryLocalFile = true;

                    TransferStatus.Text = $"Downloading {item.Name} for processing...";
                    TransferProgress.IsIndeterminate = true;

                    string downloadUrl = $"{_connectionService.GetBaseUrl()}{EspApi.Download}?path={Uri.EscapeDataString(item.Path)}";
                    using (var response = await _http.GetAsync(downloadUrl, System.Net.Http.HttpCompletionOption.ResponseHeadersRead))
                    {
                        response.EnsureSuccessStatusCode();
                        using (var netStream = await response.Content.ReadAsStreamAsync())
                        using (var fileStream = new FileStream(sourceVideoPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true))
                        {
                            await netStream.CopyToAsync(fileStream);
                        }
                    }
                }

                // Check zero-byte file
                if (!File.Exists(sourceVideoPath) || new FileInfo(sourceVideoPath).Length == 0)
                {
                    ModernMessageBox.Show(this, "The video file is empty or corrupted (0 bytes).", "Invalid Video", ModernMessageBox.IconType.Error);
                    return;
                }

                bool isTargetSd = isTargetEsp32 && (
                    (targetPath != null && targetPath.StartsWith("/sd", StringComparison.OrdinalIgnoreCase)) ||
                    (targetPath == null && _currentEsp32Path.StartsWith("/sd", StringComparison.OrdinalIgnoreCase))
                );

                var dialog = new VideoProcessorWindow(
                    sourceVideoPath,
                    overrideName ?? item.Name,
                    intermediateDir,
                    isTargetEsp32,
                    isTargetSd)
                {
                    Owner = this
                };

                // Conflict checker
                dialog.ConflictChecker = (name) =>
                {
                    if (isTargetEsp32)
                    {
                        bool isTargetCurrent = targetPath == null
                            || targetPath.TrimEnd('/') == _currentEsp32Path.TrimEnd('/');
                        if (isTargetCurrent
                            && _esp32Items.Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                        {
                            return ModernMessageBox.ShowConfirm(this,
                                $"File '{name}' already exists on ESP32. Overwrite?",
                                "Confirm Overwrite");
                        }
                    }
                    else
                    {
                        string targetFolder = targetPath ?? _currentLocalPath;
                        string destPath = Path.Combine(targetFolder, name);
                        if (File.Exists(destPath) && !destPath.Equals(item.Path, StringComparison.OrdinalIgnoreCase))
                        {
                            return ModernMessageBox.ShowConfirm(this,
                                $"File '{name}' already exists on PC. Overwrite?",
                                "Confirm Overwrite");
                        }
                    }
                    return true;
                };

                // Wire Phase 2 live upload handler so upload happens inside the dialog
                if (isTargetEsp32)
                {
                    string baseUrl = _connectionService.GetBaseUrl();
                    string targetFolder = targetPath ?? _currentEsp32Path;

                    dialog.UploadHandler = async (localFile, progressReporter, cancelToken) =>
                    {
                        if (string.IsNullOrEmpty(baseUrl)) return false;

                        string finalTarget = dialog.ReroutedTargetEspPath ?? targetFolder;
                        string filename = Path.GetFileName(localFile);

                        // Capacity checks
                        long fileSize = new FileInfo(localFile).Length;
                        long freeSpace = _esp32TotalBytes - _esp32UsedBytes;

                        if (fileSize > freeSpace)
                        {
                            ModernMessageBox.Show(this, $"NOT ENOUGH SPACE!\nRequired: {fileSize / 1024.0:F0} KB\nAvailable: {freeSpace / 1024.0:F0} KB",
                                "Abort Upload", ModernMessageBox.IconType.Error);
                            return false;
                        }

                        // Combined progress reporter (updates both dialog and bottom app progress bar)
                        var combinedProgress = new Progress<TransferProgressReport>(report =>
                        {
                            progressReporter.Report(report);
                            Dispatcher.Invoke(() =>
                            {
                                TransferProgress.IsIndeterminate = report.IsIndeterminate;
                                if (!report.IsIndeterminate) TransferProgress.Value = report.Percent;
                                TransferStatus.Text = report.Status;
                            });
                        });

                        InjectEsp32FileItem(finalTarget, false, 0, DateTimeOffset.Now.ToUnixTimeSeconds());
                        await Task.Run(async () => await _transferService.UploadFileAsync(localFile, finalTarget, baseUrl, combinedProgress));
                        return true;
                    };
                }

                if (dialog.ShowDialog() == true && dialog.ProcessedPath != null && File.Exists(dialog.ProcessedPath))
                {
                    if (!isTargetEsp32)
                    {
                        if (!skipRefresh) LoadLocalDirectory(_currentLocalPath);
                    }
                    else
                    {
                        // If UploadHandler was not used or failed to trigger, fallback to direct upload
                        if (!dialog.UploadSucceeded)
                        {
                            string finalTarget = dialog.ReroutedTargetEspPath ?? (targetPath ?? _currentEsp32Path);
                            await UploadFile(dialog.ProcessedPath, finalTarget, skipConflictCheck: true, skipRefresh: true);
                        }

                        try
                        {
                            if (dialog.ProcessedPath != sourceVideoPath && File.Exists(dialog.ProcessedPath))
                                File.Delete(dialog.ProcessedPath);
                        }
                        catch { }
                    }

                    if (deleteSourceOnSuccess && isLocal && item.Path != dialog.ProcessedPath)
                    {
                        try { File.Delete(item.Path); } catch { }
                    }
                }

                // Clean up remote temporary download if source was on ESP32
                if (isTemporaryLocalFile && File.Exists(sourceVideoPath))
                {
                    try { File.Delete(sourceVideoPath); } catch { }
                }
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, "Video Processing Error: " + ex.ToString(), "Error", ModernMessageBox.IconType.Error);
            }
            finally
            {
                _isBusyWithTransfer = false;
                TransferProgress.IsIndeterminate = false;
                TransferStatus.Text = "Ready";
                if (targetPath == null || (!targetPath.Contains(":") && !targetPath.StartsWith("\\\\")))
                {
                    if (!skipRefresh) await LoadEsp32Directory(_currentEsp32Path);
                }
                else
                {
                    if (!skipRefresh) LoadLocalDirectory(_currentLocalPath);
                }
            }
        }
    }
}

