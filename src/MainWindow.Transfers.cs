using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using ESP32_Wrangler.Models;
using ESP32_Wrangler.Services;
using ESP32_Wrangler.Constants;

namespace ESP32_Wrangler
{
    public partial class MainWindow
    {
        private readonly System.Threading.SemaphoreSlim _transferGate = new System.Threading.SemaphoreSlim(1, 1);
        private int _queuedTransfers = 0;

        private async Task WaitForTransferGateAsync()
        {
            bool isQueued = _transferGate.CurrentCount == 0;
            if (isQueued) _queuedTransfers++;
            try
            {
                await _transferGate.WaitAsync();
            }
            finally
            {
                if (isQueued) _queuedTransfers--;
            }
        }

        private Progress<TransferProgressReport> CreateProgressHandler(bool isLocalInjection)
        {
            return new Progress<TransferProgressReport>(report =>
            {
                TransferProgress.IsIndeterminate = report.IsIndeterminate;
                if (!report.IsIndeterminate) TransferProgress.Value = report.Percent;
                TransferStatus.Text = _queuedTransfers > 0
                    ? $"{report.Status}  [+{_queuedTransfers} queued]"
                    : report.Status;
                if (report.CompletedPath != null)
                {
                    if (isLocalInjection) InjectLocalFileItem(report.CompletedPath, report.IsDirectoryComplete, report.CompletedSize, report.CompletedMTime);
                    else InjectEsp32FileItem(report.CompletedPath, report.IsDirectoryComplete, report.CompletedSize, report.CompletedMTime);
                }
            });
        }

        private async Task UploadFile(string localFullPath, string esp32DestPath, string? overrideName = null, bool skipConflictCheck = false, bool skipRefresh = false)
        {
            string baseUrl = _connectionService.GetBaseUrl();
            if (string.IsNullOrEmpty(baseUrl)) return;

            try
            {
                _isBusyWithTransfer = true; 
                Mouse.OverrideCursor = Cursors.Wait;
                string newName = overrideName ?? Path.GetFileName(localFullPath);

                // --- FILENAME LENGTH CHECK ---
                bool isLittleFs = !(esp32DestPath.StartsWith("/sd/", StringComparison.OrdinalIgnoreCase) || esp32DestPath.Equals("/sd", StringComparison.OrdinalIgnoreCase));
                int maxLen = isLittleFs ? EspApi.MaxLittleFSFilenameLength : EspApi.MaxSDFilenameLength;
                string fsName = isLittleFs ? "LittleFS" : "SD Card";
                int byteLen = System.Text.Encoding.UTF8.GetByteCount(newName);

                if (newName.Length > maxLen || byteLen > maxLen)
                {
                    ModernMessageBox.Show(this, $"FILENAME TOO LONG FOR ESP32!\n\n" +
                        $"The ESP32 ({fsName}) has a limit of {maxLen} characters per file.\n" +
                        $"'{newName}' is {Math.Max(newName.Length, byteLen)} characters.\n\n" +
                        $"Please shorten the filename before uploading.",
                        $"{fsName} Limit Warning", ModernMessageBox.IconType.Error);
                    return;
                }

                // --- CAPACITY CHECKS ---
                long fileSize = new FileInfo(localFullPath).Length;
                long freeSpace = _esp32TotalBytes - _esp32UsedBytes;

                if (fileSize > freeSpace)
                {
                    ModernMessageBox.Show(this, $"NOT ENOUGH SPACE!\nRequired: {fileSize / 1024.0:F0} KB\nAvailable: {freeSpace / 1024.0:F0} KB",
                        "Abort Upload", ModernMessageBox.IconType.Error);
                    return;
                }

                if (fileSize > (freeSpace * 0.5))
                {
                    if (!ModernMessageBox.ShowConfirm(this, $"This file will use {(fileSize * 100.0 / freeSpace):F0}% of your REMAINING free space.\nProceed anyway?",
                        "Capacity Warning")) return;
                }

                // Conflict Check
                bool isTargetCurrentFolder = esp32DestPath.TrimEnd('/') == _currentEsp32Path.TrimEnd('/');
                if (!skipConflictCheck && isTargetCurrentFolder && _esp32Items.Any(x => x.Name.Equals(newName, StringComparison.OrdinalIgnoreCase)))
                {
                    if (!ModernMessageBox.ShowConfirm(this, $"File '{newName}' already exists on ESP32. Overwrite existing file?",
                        "Confirm Overwrite")) return;
                }

                TransferProgress.IsIndeterminate = false;
                TransferProgress.Maximum = 100;
                var progress = CreateProgressHandler(isLocalInjection: false);

                InjectEsp32FileItem(esp32DestPath, false, 0, DateTimeOffset.Now.ToUnixTimeSeconds());
                await Task.Run(async () => await _transferService.UploadFileAsync(localFullPath, esp32DestPath, baseUrl, progress, newName));

                if (!skipRefresh)
                {
                    await LoadEsp32Directory(_currentEsp32Path);
                    await LoadEsp32StorageInfo();
                }
                SetStatusTemporarily("Upload Successful: " + newName);
            }
            catch (Exception ex) 
            { 
                TransferStatus.Text = "Upload Error: " + ex.Message; 
                ModernMessageBox.Show(this, "Upload Failed: " + ex.Message, "Error", ModernMessageBox.IconType.Error);
            }
            finally
            {
                TransferProgress.Value = 0;
                Mouse.OverrideCursor = null;
                _isBusyWithTransfer = false;
            }
        }

        private async Task DownloadFile(FileItem item, string? customTargetDir = null, bool skipRefresh = false)
        {
            string baseUrl = _connectionService.GetBaseUrl();
            if (string.IsNullOrEmpty(baseUrl)) return;
            try
            {
                _isBusyWithTransfer = true;
                Mouse.OverrideCursor = Cursors.Wait;
                string targetDir = customTargetDir ?? _currentLocalPath;

                // Smart Renaming
                string destPath = Path.Combine(targetDir, item.Name);
                if (File.Exists(destPath))
                {
                    var existingFiles = Directory.GetFiles(targetDir).Select(Path.GetFileName).ToList();
                    string newName = _transferService.GetNextAvailableName(item.Name, existingFiles!);
                    destPath = Path.Combine(targetDir, newName);
                }

                TransferProgress.IsIndeterminate = false;
                TransferProgress.Maximum = 100;
                var progress = CreateProgressHandler(isLocalInjection: true);

                InjectLocalFileItem(destPath, false, 0, DateTimeOffset.Now.ToUnixTimeSeconds());
                await Task.Run(async () => await _transferService.DownloadFileAsync(item.Path, destPath, baseUrl, progress, item.Size));

                if (!skipRefresh) LoadLocalDirectory(_currentLocalPath);
                SetStatusTemporarily("Download Successful!");
            }
            catch (Exception ex) { TransferStatus.Text = "Download Error: " + ex.Message; }
            finally
            {
                TransferProgress.IsIndeterminate = false;
                Mouse.OverrideCursor = null;
                _isBusyWithTransfer = false;
            }
        }

        private async Task UploadFolder(string localFolderPath, string esp32DestPath, string? overrideName = null, bool skipRefresh = false)
        {
            string baseUrl = _connectionService.GetBaseUrl();
            if (string.IsNullOrEmpty(baseUrl)) return;

            try
            {
                _isBusyWithTransfer = true;
                string folderName = overrideName ?? Path.GetFileName(localFolderPath);

                // Conflict Check for folders
                bool isTargetCurrentFolder = esp32DestPath.TrimEnd('/') == _currentEsp32Path.TrimEnd('/');
                if (isTargetCurrentFolder && _esp32Items.Any(x => x.IsDirectory && x.Name.Equals(folderName, StringComparison.OrdinalIgnoreCase)))
                {
                    if (!ModernMessageBox.ShowConfirm(this, $"A folder named '{folderName}' already exists on the ESP32.\n\nDo you want to merge this folder? Existing files with the same names will be overwritten.",
                        "Confirm Folder Merge"))
                    {
                        return;
                    }
                }

                long totalFolderSize = ShellService.GetDirectorySize(localFolderPath);
                long freeSpace = _esp32TotalBytes - _esp32UsedBytes;

                if (totalFolderSize > freeSpace)
                {
                    ModernMessageBox.Show(this, $"NOT ENOUGH SPACE FOR FOLDER!\nRequired: {totalFolderSize / 1024.0:F0} KB\nAvailable: {freeSpace / 1024.0:F0} KB",
                        "Abort Upload", ModernMessageBox.IconType.Error);
                    return;
                }

                Mouse.OverrideCursor = Cursors.Wait;
                
                var files = Directory.GetFiles(localFolderPath, "*", SearchOption.AllDirectories);
                TransferProgress.Maximum = files.Length;
                TransferProgress.Value = 0;

                var progress = CreateProgressHandler(isLocalInjection: false);
                
                string destPath = (esp32DestPath.TrimEnd('/') + "/" + folderName).Replace("//", "/");
                InjectEsp32FileItem(destPath, true, 0, DateTimeOffset.Now.ToUnixTimeSeconds());

                await Task.Run(async () => await _transferService.UploadFolderAsync(localFolderPath, esp32DestPath, baseUrl, folderName, progress));

                if (!skipRefresh)
                {
                    await LoadEsp32Directory(_currentEsp32Path);
                    await LoadEsp32StorageInfo();
                }
                SetStatusTemporarily("Folder Upload Successful!");
            }
            catch (Exception ex) { ModernMessageBox.Show(this, "Upload Folder Error: " + ex.Message, "Process Error", ModernMessageBox.IconType.Error); }
            finally
            {
                TransferProgress.Value = 0;
                Mouse.OverrideCursor = null;
                _isBusyWithTransfer = false;
            }
        }

        private async Task DownloadFolder(FileItem folderItem, string localDestPath, bool skipRefresh = false)
        {
            try
            {
                _isBusyWithTransfer = true;
                Mouse.OverrideCursor = Cursors.Wait;

                string originalFolderName = folderItem.Name;
                string currentName = originalFolderName;
                string rootFolder = Path.Combine(localDestPath, currentName);
                
                // Smart Renaming for local folder
                if (Directory.Exists(rootFolder))
                {
                    var existingDirs = Directory.GetDirectories(localDestPath).Select(Path.GetFileName).ToList();
                    currentName = _transferService.GetNextAvailableName(originalFolderName, existingDirs!);
                    rootFolder = Path.Combine(localDestPath, currentName);
                }

                Directory.CreateDirectory(rootFolder);
                long rootMtime = new DateTimeOffset(new DirectoryInfo(rootFolder).LastWriteTimeUtc).ToUnixTimeSeconds();
                InjectLocalFileItem(rootFolder, true, 0, rootMtime);

                var allFiles = await _transferService.GetRecursiveFileListAsync(folderItem.Path, _connectionService.GetBaseUrl());
                TransferProgress.Maximum = allFiles.Count;
                TransferProgress.Value = 0;

                var progress = CreateProgressHandler(isLocalInjection: true);

                await Task.Run(async () => await _transferService.DownloadFolderAsync(folderItem.Path, rootFolder, _connectionService.GetBaseUrl(), progress));

                if (!skipRefresh) LoadLocalDirectory(_currentLocalPath);
                SetStatusTemporarily("Folder Download Successful!");
            }
            catch (Exception ex) { ModernMessageBox.Show(this, "Folder Download Error: " + ex.Message, "Process Error", ModernMessageBox.IconType.Error); }
            finally
            {
                TransferProgress.Value = 0;
                Mouse.OverrideCursor = null;
                _isBusyWithTransfer = false;
            }
        }


        private async void Esp32Delete_Click(object? sender, RoutedEventArgs? e)
        {
            string baseUrl = _connectionService.GetBaseUrl();
            if (string.IsNullOrEmpty(baseUrl)) return;

            var items = Esp32ListView.SelectedItems.Cast<FileItem>().ToList();
            if (items.Count == 0) return;

            string msg = items.Count == 1 ? $"Delete {items[0].Name} from ESP32?" : $"Delete {items.Count} items from ESP32?";
            if (ModernMessageBox.ShowConfirm(this, msg, "Confirm Delete"))
            {
                await WaitForTransferGateAsync();
                try
                {
                    baseUrl = _connectionService.GetBaseUrl();
                    if (string.IsNullOrEmpty(baseUrl)) return;

                    _isBusyWithTransfer = true;
                    Mouse.OverrideCursor = Cursors.Wait;
                    
                    await _transferService.DeleteItemsAsync(items, baseUrl);

                    await LoadEsp32Directory(_currentEsp32Path);
                    await LoadEsp32StorageInfo();
                    SetStatusTemporarily($"Deleted {items.Count} items from ESP32");
                }
                catch (Exception ex)
                {
                    ModernMessageBox.Show(this, "Operation Error: " + ex.Message, "Error", ModernMessageBox.IconType.Error);
                }
                finally
                {
                    Mouse.OverrideCursor = null;
                    _isBusyWithTransfer = false;
                    _transferGate.Release();
                }
            }
        }

        private List<FileItem> GetEffectiveClipboardItems(out bool isEsp32Source)
        {
            // If the user explicitly copied ESP32 items internally, prioritize those
            if (_isClipboardSourceEsp32 && _clipboardItems.Count > 0)
            {
                isEsp32Source = true;
                return _clipboardItems;
            }

            // Check system clipboard for external Windows Explorer file copies
            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    var dropList = Clipboard.GetFileDropList();
                    if (dropList != null && dropList.Count > 0)
                    {
                        var externalItems = new List<FileItem>();
                        foreach (string? p in dropList)
                        {
                            if (string.IsNullOrEmpty(p)) continue;
                            bool isDir = Directory.Exists(p);
                            bool isFile = File.Exists(p);
                            if (isDir || isFile)
                            {
                                externalItems.Add(new FileItem
                                {
                                    Name = Path.GetFileName(p),
                                    Path = p,
                                    IsDirectory = isDir,
                                    Size = isDir ? 0 : new FileInfo(p).Length
                                });
                            }
                        }

                        if (externalItems.Count > 0)
                        {
                            isEsp32Source = false;
                            return externalItems;
                        }
                    }
                }
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                // Fallback silently if system clipboard is locked by another app
            }
            catch (Exception)
            {
                // Silently swallow any clipboard reading errors
            }

            // Default fallback to internal memory items
            isEsp32Source = _isClipboardSourceEsp32;
            return _clipboardItems;
        }

        private void LocalCopy_Click(object? sender, RoutedEventArgs? e)
        {
            _clipboardItems = LocalListView.SelectedItems.Cast<FileItem>().ToList();
            if (_clipboardItems.Count > 0)
            {
                _isClipboardSourceEsp32 = false;
                _isCutMode = false;
                try
                {
                    var dropList = new System.Collections.Specialized.StringCollection();
                    foreach (var item in _clipboardItems) dropList.Add(item.Path);
                    Clipboard.SetFileDropList(dropList);
                }
                catch { }
                SetStatusTemporarily($"Copied {_clipboardItems.Count} items from Local");
            }
        }

        private void LocalCut_Click(object sender, RoutedEventArgs e)
        {
            _clipboardItems = LocalListView.SelectedItems.Cast<FileItem>().ToList();
            if (_clipboardItems.Count > 0)
            {
                _isClipboardSourceEsp32 = false;
                _isCutMode = true;
                try
                {
                    var dropList = new System.Collections.Specialized.StringCollection();
                    foreach (var item in _clipboardItems) dropList.Add(item.Path);
                    Clipboard.SetFileDropList(dropList);
                }
                catch { }
                SetStatusTemporarily($"Cut {_clipboardItems.Count} items from Local");
            }
        }

        private async void LocalPaste_Click(object? sender, RoutedEventArgs? e)
        {
            var itemsToPaste = GetEffectiveClipboardItems(out bool isClipboardSourceEsp32).ToList();
            if (itemsToPaste.Count == 0) return;
            bool isCutMode = _isCutMode;
            if (isCutMode)
            {
                _clipboardItems.Clear();
                _isCutMode = false;
            }

            await WaitForTransferGateAsync();
            try
            {
                _isBusyWithTransfer = true;
                Mouse.OverrideCursor = Cursors.Wait;
                TransferProgress.IsIndeterminate = false;
                TransferProgress.Maximum = itemsToPaste.Count;
                TransferProgress.Value = 0;

                string baseUrl = _connectionService.GetBaseUrl();
                if (isClipboardSourceEsp32 && string.IsNullOrEmpty(baseUrl)) return;
                int successCount = 0;

                var existingInLocal = Directory.GetFileSystemEntries(_currentLocalPath).Select(Path.GetFileName).ToList();

                foreach (var item in itemsToPaste)
                {
                    TransferStatus.Text = $"Pasting ({successCount + 1}/{itemsToPaste.Count}): {item.Name}";
                    string newName = _transferService.GetNextAvailableName(item.Name, existingInLocal!);
                    string destPath = Path.Combine(_currentLocalPath, newName);
                    existingInLocal.Add(newName);

                    if (isClipboardSourceEsp32)
                    {
                        if (item.IsDirectory) await DownloadFolder(item, _currentLocalPath, true);
                        else
                        {
                            var progress = CreateProgressHandler(isLocalInjection: true);
                            InjectLocalFileItem(destPath, false, 0, DateTimeOffset.Now.ToUnixTimeSeconds());
                            await Task.Run(async () => await _transferService.DownloadFileAsync(item.Path, destPath, baseUrl, progress, item.Size));
                        }

                        if (isCutMode)
                        {
                            try { await _transferService.DeleteItemsAsync(new[] { item }, baseUrl); }
                            catch { }
                        }
                    }
                    else
                    {
                        if (isCutMode)
                        {
                            if (item.Path == destPath) continue;
                            if (!ShellService.TryMoveFileSystemItem(item.Path, destPath, item.IsDirectory, out string? err))
                            {
                                SetStatusTemporarily(err!);
                                continue;
                            }
                        }
                        else
                        {
                            if (item.IsDirectory) ShellService.CopyDirectory(item.Path, destPath);
                            else
                            {
                                if (!ShellService.TryCopyFile(item.Path, destPath, true, out string? err))
                                {
                                    SetStatusTemporarily(err!);
                                    continue;
                                }
                            }
                        }
                    }
                    successCount++;
                    TransferProgress.Value = successCount;
                }

                if (isCutMode && isClipboardSourceEsp32) await LoadEsp32Directory(_currentEsp32Path);

                LoadLocalDirectory(_currentLocalPath);
                SetStatusTemporarily($"Paste Complete: {successCount} items processed");
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, "Paste Error: " + ex.Message, "Process Error", ModernMessageBox.IconType.Error);
            }
            finally
            {
                TransferProgress.IsIndeterminate = false;
                Mouse.OverrideCursor = null;
                _isBusyWithTransfer = false;
                _transferGate.Release();
            }
        }

        private void Esp32Copy_Click(object? sender, RoutedEventArgs? e)
        {
            _clipboardItems = Esp32ListView.SelectedItems.Cast<FileItem>().ToList();
            if (_clipboardItems.Count > 0)
            {
                _isClipboardSourceEsp32 = true;
                _isCutMode = false;
                SetStatusTemporarily($"Copied {_clipboardItems.Count} items from ESP32");
            }
        }

        private void Esp32Cut_Click(object sender, RoutedEventArgs e)
        {
            _clipboardItems = Esp32ListView.SelectedItems.Cast<FileItem>().ToList();
            if (_clipboardItems.Count > 0)
            {
                _isClipboardSourceEsp32 = true;
                _isCutMode = true;
                SetStatusTemporarily($"Cut {_clipboardItems.Count} items from ESP32");
            }
        }

        private async void Esp32Paste_Click(object? sender, RoutedEventArgs? e)
        {
            var itemsToPaste = GetEffectiveClipboardItems(out bool isClipboardSourceEsp32).ToList();
            if (itemsToPaste.Count == 0) return;
            string baseUrl = _connectionService.GetBaseUrl();
            if (string.IsNullOrEmpty(baseUrl)) return;
            bool isCutMode = _isCutMode;
            if (isCutMode)
            {
                _clipboardItems.Clear();
                _isCutMode = false;
            }

            await WaitForTransferGateAsync();
            try
            {
                baseUrl = _connectionService.GetBaseUrl();
                if (string.IsNullOrEmpty(baseUrl)) return;

                _isBusyWithTransfer = true;
                Mouse.OverrideCursor = Cursors.Wait;
                TransferProgress.IsIndeterminate = false;
                TransferProgress.Maximum = itemsToPaste.Count;
                TransferProgress.Value = 0;

                int successCount = 0;
                var namesInDir = _esp32Items.Select(x => x.Name).ToList();

                foreach (var item in itemsToPaste)
                {
                    int maxLen = GetEsp32RootPath() == "/lfs" ? EspApi.MaxLittleFSFilenameLength : EspApi.MaxSDFilenameLength;
                    string newName = _transferService.GetNextAvailableName(item.Name, namesInDir, maxLen);
                    namesInDir.Add(newName);

                    string destPath = (_currentEsp32Path.EndsWith("/") ? _currentEsp32Path : _currentEsp32Path + "/") + newName;

                    if (!isClipboardSourceEsp32)
                    {
                        if (item.IsDirectory) await UploadFolder(item.Path, _currentEsp32Path, newName, true);
                        else await UploadFile(item.Path, _currentEsp32Path, newName, false, true);

                        if (isCutMode)
                        {
                            try
                            {
                                if (item.IsDirectory) Directory.Delete(item.Path, true);
                                else File.Delete(item.Path);
                            }
                            catch { }
                        }
                    }
                    else
                    {
                        TransferProgress.IsIndeterminate = true;
                        TransferStatus.Text = isCutMode ? $"Moving ({successCount + 1}/{itemsToPaste.Count}): {item.Name}" : $"Copying ({successCount + 1}/{itemsToPaste.Count}): {item.Name}";
                        if (isCutMode)
                        {
                            if (item.Path == destPath) continue;
                            await _transferService.RenameItemAsync(item.Path, destPath, baseUrl);
                        }
                        else await _transferService.CopyItemAsync(item.Path, destPath, baseUrl);
                    }
                    successCount++;
                    TransferProgress.IsIndeterminate = false;
                    TransferProgress.Value = successCount;
                }

                if (isCutMode && !isClipboardSourceEsp32) LoadLocalDirectory(_currentLocalPath);

                await LoadEsp32Directory(_currentEsp32Path);
                await LoadEsp32StorageInfo();
                SetStatusTemporarily($"Paste Complete: {successCount} items processed");
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, "Paste Error: " + ex.Message, "Process Error", ModernMessageBox.IconType.Error);
            }
            finally
            {
                TransferProgress.IsIndeterminate = false;
                Mouse.OverrideCursor = null;
                _isBusyWithTransfer = false;
                _transferGate.Release();
            }
        }
    }
}
