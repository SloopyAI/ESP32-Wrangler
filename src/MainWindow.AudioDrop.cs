using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using ESP32_Wrangler.Models;
using ESP32_Wrangler.Constants;

namespace ESP32_Wrangler
{
    public partial class MainWindow
    {
        private async Task ProcessAndUploadSingleAudio(
            FileItem item,
            string? targetPath = null,
            bool deleteSourceOnSuccess = false,
            string? overrideName = null,
            bool skipRefresh = false)
        {
            try
            {
                _isBusyWithTransfer = true;

                byte[] bytes;
                bool isLocal = item.Path.Contains(":") || item.Path.StartsWith("\\\\");
                if (isLocal)
                    bytes = await File.ReadAllBytesAsync(item.Path);
                else
                    bytes = await _http.GetByteArrayAsync(
                        $"{_connectionService.GetBaseUrl()}{EspApi.Download}" +
                        $"?path={Uri.EscapeDataString(item.Path)}");

                bool isTargetEsp32 = targetPath == null
                    || (!targetPath.Contains(":") && !targetPath.StartsWith("\\\\"));

                string intermediateDir = isTargetEsp32
                    ? Path.Combine(Path.GetTempPath(), "ESP32_FileDrop")
                    : (targetPath ?? _currentLocalPath);

                Directory.CreateDirectory(intermediateDir);

                string tempName = overrideName ?? item.Name;
                string tempPath  = Path.Combine(intermediateDir, tempName);
                await File.WriteAllBytesAsync(tempPath, bytes);

                // ** CRITICAL FIX **: Preserve the original file's historical timestamp on the temp file!
                if (isLocal)
                {
                    try { File.SetLastWriteTimeUtc(tempPath, new FileInfo(item.Path).LastWriteTimeUtc); } catch { }
                }

                var dialog = new AudioProcessorWindow(
                    tempPath, tempName, intermediateDir, isTargetEsp32)
                {
                    Owner = this
                };

                // Conflict checker — same pattern as ImageProcessorWindow
                dialog.ConflictChecker = (name) =>
                {
                    bool isTargetCurrent = targetPath == null
                        || targetPath.TrimEnd('/') == _currentEsp32Path.TrimEnd('/');
                    if (isTargetCurrent
                        && _esp32Items.Any(x =>
                            x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    {
                        return ModernMessageBox.ShowConfirm(this,
                            $"File '{name}' already exists on ESP32. Overwrite?",
                            "Confirm Overwrite");
                    }
                    return true;
                };

                if (dialog.ShowDialog() == true && dialog.ProcessedPath != null)
                {
                    if (!isTargetEsp32)
                    {
                        if (!skipRefresh) LoadLocalDirectory(_currentLocalPath);
                    }
                    else
                    {
                        await UploadFile(dialog.ProcessedPath,
                            targetPath ?? _currentEsp32Path, skipConflictCheck: true, skipRefresh: true);
                        // Clean up temp file only if the dialog renamed it (new file created)
                        try
                        {
                            if (dialog.ProcessedPath != tempPath && File.Exists(tempPath))
                                File.Delete(tempPath);
                            // If no rename: the original tempPath IS the ProcessedPath,
                            // UploadFile read it, now we can delete it.
                            if (File.Exists(dialog.ProcessedPath))
                                File.Delete(dialog.ProcessedPath);
                        }
                        catch { }
                    }

                    if (deleteSourceOnSuccess)
                    {
                        try
                        {
                            if (item.Path.Contains(":") || item.Path.StartsWith("\\\\"))
                            {
                                if (item.Path != dialog.ProcessedPath)
                                    File.Delete(item.Path);
                            }
                            else
                            {
                                await _http.DeleteAsync(
                                    $"{_connectionService.GetBaseUrl()}{EspApi.Delete}" +
                                    $"?path={Uri.EscapeDataString(item.Path)}");
                            }
                        }
                        catch { }
                    }

                    if (!skipRefresh)
                    {
                        if (isTargetEsp32 || deleteSourceOnSuccess)
                            await LoadEsp32Directory(_currentEsp32Path);
                        if (!isTargetEsp32 || deleteSourceOnSuccess)
                            LoadLocalDirectory(_currentLocalPath);
                    }
                }
                else
                {
                    // User cancelled — clean up the temp copy
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                }
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this,
                    "Audio Processing Error: " + ex.Message,
                    "Processing Error", ModernMessageBox.IconType.Error);
            }
            finally { _isBusyWithTransfer = false; }
        }
    }
}
