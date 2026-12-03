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
        private ImageProcessingService? _imageProcessingService;
        private ImageProcessingService ImageService => _imageProcessingService ??= new ImageProcessingService(_http, _options);

        private async Task<string?> DownloadWebFile(string url, string targetDir)
        {
            try
            {
                string destPath = await ImageService.DownloadWebFileAsync(url, targetDir);
                TransferStatus.Text = "Downloaded: " + Path.GetFileName(destPath);
                return destPath;
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, "Web Drop Error: " + ex.Message, "Web Drop Error", ModernMessageBox.IconType.Error);
                TransferStatus.Text = "Web Drop Failed";
                return null;
            }
        }

        private async Task ProcessAndUploadSingleItem(FileItem item, string? targetPath = null, bool deleteSourceOnSuccess = false, string? overrideName = null, bool skipRefresh = false)
        {
            try
            {
                _isBusyWithTransfer = true;
                byte[] bytes;
                bool isLocal = item.Path.Contains(":") || item.Path.StartsWith("\\\\");
                if (isLocal) 
                    bytes = await File.ReadAllBytesAsync(item.Path);
                else 
                    bytes = await _http.GetByteArrayAsync($"{_connectionService.GetBaseUrl()}{EspApi.Download}?path={Uri.EscapeDataString(item.Path)}");

                bool isTargetEsp32 = targetPath == null || (!targetPath.Contains(":") && !targetPath.StartsWith("\\\\"));
                string intermediateDir = isTargetEsp32 ? Path.Combine(Path.GetTempPath(), "ESP32_FileDrop") : (targetPath ?? _currentLocalPath);

                var result = ImageService.ProcessImage(bytes, overrideName ?? item.Name, intermediateDir, isTargetEsp32, this, (name) => {
                    if (isTargetEsp32)
                    {
                        bool isTargetCurrent = (targetPath == null || targetPath.TrimEnd('/') == _currentEsp32Path.TrimEnd('/'));
                        if (isTargetCurrent && _esp32Items.Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                        {
                            return ModernMessageBox.ShowConfirm(this, $"File '{name}' already exists on ESP32. Overwrite existing file?", "Confirm Overwrite");
                        }
                    }
                    else
                    {
                        string targetFolder = targetPath ?? _currentLocalPath;
                        string destPath = Path.Combine(targetFolder, name);
                        if (File.Exists(destPath) && !destPath.Equals(item.Path, StringComparison.OrdinalIgnoreCase))
                        {
                            return ModernMessageBox.ShowConfirm(this, $"File '{name}' already exists on PC. Overwrite existing file?", "Confirm Overwrite");
                        }
                    }
                    return true;
                });

                if (result.IsSuccess && result.ProcessedPath != null)
                {
                    // Only preserve the historical date if the user didn't modify/crop/convert the image
                    if (isLocal && !result.IsModified)
                    {
                        try { File.SetLastWriteTimeUtc(result.ProcessedPath, new FileInfo(item.Path).LastWriteTimeUtc); } catch { }
                    }

                    if (!isTargetEsp32) 
                    {
                        if (!skipRefresh) LoadLocalDirectory(_currentLocalPath);
                    }
                    else
                    {
                        await UploadFile(result.ProcessedPath, targetPath ?? _currentEsp32Path, skipConflictCheck: true, skipRefresh: true);
                        try { File.Delete(result.ProcessedPath); } catch { }
                    }

                    if (deleteSourceOnSuccess)
                    {
                        try
                        {
                            if (item.Path.Contains(":") || item.Path.StartsWith("\\\\"))
                            {
                                if (item.IsDirectory) Directory.Delete(item.Path, true);
                                else if (item.Path != result.ProcessedPath) File.Delete(item.Path);
                            }
                            else
                            {
                                await _http.DeleteAsync($"{_connectionService.GetBaseUrl()}{EspApi.Delete}?path={Uri.EscapeDataString(item.Path)}");
                            }
                        }
                        catch { }
                    }

                    if (!skipRefresh)
                    {
                        if (isTargetEsp32 || deleteSourceOnSuccess) await LoadEsp32Directory(_currentEsp32Path);
                        if (!isTargetEsp32 || deleteSourceOnSuccess) LoadLocalDirectory(_currentLocalPath);
                    }
                }
            }
            catch (Exception ex) { ModernMessageBox.Show(this, "Processing Error: " + ex.Message, "Processing Error", ModernMessageBox.IconType.Error); }
            finally { _isBusyWithTransfer = false; }
        }

        private async Task ProcessAndSaveWebToLocal(string url, string? targetPath = null)
        {
            try
            {
                byte[] bytes = await _http.GetByteArrayAsync(url);
                string fileName = Path.GetFileName(new Uri(url).LocalPath);
                if (string.IsNullOrEmpty(fileName) || !fileName.Contains(".")) fileName = "web_drop_image.jpg";
                string targetDir = targetPath ?? _currentLocalPath;

                var result = ImageService.ProcessImage(bytes, fileName, targetDir, false, this);
                if (result.IsSuccess)
                {
                    LoadLocalDirectory(_currentLocalPath);
                }
            }
            catch (Exception ex) { ModernMessageBox.Show(this, "Processing Error: " + ex.Message, "Processing Error", ModernMessageBox.IconType.Error); }
        }

        private async Task ProcessAndUploadWebItem(string url, string? targetPath = null)
        {
            try
            {
                _isBusyWithTransfer = true;
                byte[] bytes = await _http.GetByteArrayAsync(url);
                string fileName = Path.GetFileName(new Uri(url).LocalPath);
                if (string.IsNullOrEmpty(fileName) || !fileName.Contains(".")) fileName = "web_drop_image.jpg";

                string intermediateDir = Path.Combine(Path.GetTempPath(), "ESP32_FileDrop");

                var result = ImageService.ProcessImage(bytes, fileName, intermediateDir, true, this, (name) => {
                    bool isTargetCurrent = (targetPath == null || targetPath.TrimEnd('/') == _currentEsp32Path.TrimEnd('/'));
                    if (isTargetCurrent && _esp32Items.Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    {
                        return ModernMessageBox.ShowConfirm(this, $"File '{name}' already exists on ESP32. Overwrite existing file?", "Confirm Overwrite");
                    }
                    return true;
                });

                if (result.IsSuccess && result.ProcessedPath != null)
                {
                    await UploadFile(result.ProcessedPath, targetPath ?? _currentEsp32Path, skipConflictCheck: true);
                    try { File.Delete(result.ProcessedPath); } catch { }
                }
            }
            catch (Exception ex) { ModernMessageBox.Show(this, "Processing Error: " + ex.Message, "Processing Error", ModernMessageBox.IconType.Error); }
            finally { _isBusyWithTransfer = false; }
        }
    }
}
