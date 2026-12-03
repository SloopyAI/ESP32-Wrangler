using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using ESP32_Wrangler.Models;
using ESP32_Wrangler.Constants;
using ESP32_Wrangler.Services;

namespace ESP32_Wrangler
{
    public partial class MainWindow
    {
        public string GetEsp32RootPath()
        {
            if (Esp32FsComboBox == null) return "/lfs";
            return Esp32FsComboBox.SelectedIndex == 1 ? "/sd" : "/lfs";
        }
        
        private async void Esp32FsComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!this.IsLoaded || Esp32FsComboBox == null) return;
            string prefix = GetEsp32RootPath();
            _esp32BackStack.Clear(); 
            _esp32Items.Clear();
            _currentEsp32Path = ""; // Reset path so LoadEsp32Directory doesn't inherit old scroll offset
            Esp32PathLabel.Text = GetDisplayEsp32Path(prefix);
            await LoadEsp32Directory(prefix);
            await LoadEsp32StorageInfo();
        }
        private void MainWindow_Closing(object sender, CancelEventArgs e)
        {
            _options.LastLocalPath = _currentLocalPath;
            _options.Save();

            // Kill any active PlatformIO task (Compile/Clean/Burn)
            StopBuild(true);

            _consoleService.Stop();
        }

        private string _lastLoggedChipId = "";

        private async Task LoadEsp32StorageInfo()
        {
            try
            {
                string baseUrl = _connectionService.GetBaseUrl();
                if (string.IsNullOrEmpty(baseUrl)) return;

                var infoResponse = await _http.GetAsync($"{baseUrl}{EspApi.Info}");
                if (!infoResponse.IsSuccessStatusCode)
                {
                    if ((int)infoResponse.StatusCode == 401) IsAccessDenied = true;
                    return;
                }
                IsAccessDenied = false; // It worked!
                var json = await infoResponse.Content.ReadAsStringAsync();
                Debug.WriteLine($"[FS INFO] Raw JSON from ESP32: {json}");

                using (var doc = JsonDocument.Parse(json))
                {
                    bool isSd = false;
                    this.Dispatcher.Invoke(() => { isSd = (Esp32FsComboBox != null && Esp32FsComboBox.SelectedIndex == 1); });

                    if (isSd && doc.RootElement.TryGetProperty("sd_total", out var sdTotalProp))
                    {
                        _esp32TotalBytes = sdTotalProp.GetInt64();
                        _esp32UsedBytes = doc.RootElement.GetProperty("sd_used").GetInt64();
                    }
                    else
                    {
                        _esp32TotalBytes = doc.RootElement.GetProperty("total").GetInt64();
                        _esp32UsedBytes = doc.RootElement.GetProperty("used").GetInt64();
                    }
                    
                    Debug.WriteLine($"[FS INFO] Parsed Total: {_esp32TotalBytes}, Used: {_esp32UsedBytes} (SD: {isSd})");

                    var chipInfo = new EspChipInfo();
                    if (doc.RootElement.TryGetProperty("chip_model", out var modelProp))
                    {
                        chipInfo.Model = modelProp.GetString() ?? "Unknown ESP32";
                    }
                    if (doc.RootElement.TryGetProperty("chip_id", out var idProp))
                    {
                        if (idProp.ValueKind == JsonValueKind.Number) chipInfo.ModelEnumId = idProp.GetUInt32();
                        else if (idProp.ValueKind == JsonValueKind.String && uint.TryParse(idProp.GetString(), out uint idVal)) chipInfo.ModelEnumId = idVal;
                    }
                    if (doc.RootElement.TryGetProperty("chip_cores", out var coresProp) && coresProp.ValueKind == JsonValueKind.Number)
                    {
                        chipInfo.Cores = coresProp.GetInt32();
                    }
                    if (doc.RootElement.TryGetProperty("chip_revision", out var revProp) && revProp.ValueKind == JsonValueKind.Number)
                    {
                        chipInfo.Revision = revProp.GetInt32();
                    }
                    if (doc.RootElement.TryGetProperty("flash_size", out var flashProp) && flashProp.ValueKind == JsonValueKind.Number)
                    {
                        chipInfo.FlashSizeBytes = flashProp.GetInt64();
                    }

                    _connectionService.CurrentChipInfo = chipInfo;
                    Debug.WriteLine(chipInfo.ToDebugString());
                    this.Dispatcher.Invoke(() => UpdatePartitionsBoardInfo());

                    string chipSignature = $"{chipInfo.Model}|{chipInfo.ModelEnumId}|{chipInfo.Cores}|{chipInfo.Revision}|{chipInfo.FlashSizeBytes}";
                    if (_lastLoggedChipId != chipSignature && !string.IsNullOrEmpty(chipInfo.Model))
                    {
                        _lastLoggedChipId = chipSignature;
                        this.Dispatcher.Invoke(() =>
                        {
                            AppendToConsole($"[YEL][SYSTEM] {chipInfo.ToDebugString()}[/]\n");
                        });
                    }

                    double pct = (_esp32TotalBytes > 0) ? (_esp32UsedBytes * 100.0 / _esp32TotalBytes) : 0;
                    string usedStr = (_esp32UsedBytes >= 1073741824) ? $"{_esp32UsedBytes / 1073741824.0:F2} GB" : (_esp32UsedBytes >= 1048576) ? $"{_esp32UsedBytes / 1048576.0:F2} MB" : $"{_esp32UsedBytes / 1024.0:F0} KB";
                    string totalStr = (_esp32TotalBytes >= 1073741824) ? $"{_esp32TotalBytes / 1073741824.0:F2} GB" : (_esp32TotalBytes >= 1048576) ? $"{_esp32TotalBytes / 1048576.0:F2} MB" : $"{_esp32TotalBytes / 1024.0:F0} KB";

                    this.Dispatcher.Invoke(() =>
                    {
                        StorageLabel.Text = isSd ? "SD Card Usage:" : "LittleFS Usage:";
                        StorageProgress.Value = pct;
                        StorageProgress.Foreground = (pct > 80) ? Brushes.Red : Brushes.LimeGreen;
                        StorageInfoText.Text = $"{usedStr} / {totalStr}  ({pct:F0}%)";
                    });
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ERR] Space Info Loop: {ex.Message}");
            }
        }

        private async Task LoadEsp32Directory(string path)
        {
            string baseUrl = _connectionService.GetBaseUrl();
            if (string.IsNullOrEmpty(baseUrl))
            {
                _esp32Items.Clear();
                return;
            }
            double savedScrollOffset = 0;
            bool wasAtBottom = false;
            ScrollViewer? esp32ScrollViewer = null;
            if (path == _currentEsp32Path)
            {
                esp32ScrollViewer = FindVisualChild<ScrollViewer>(Esp32ListView);
                if (esp32ScrollViewer != null) 
                {
                    savedScrollOffset = esp32ScrollViewer.VerticalOffset;
                    wasAtBottom = esp32ScrollViewer.VerticalOffset >= (esp32ScrollViewer.ScrollableHeight - 1);
                }
            }

            try
            {
                _isBusyWithTransfer = true; 
                var sw = Stopwatch.StartNew();
                Mouse.OverrideCursor = Cursors.Wait;
                string url = $"{baseUrl}{EspApi.List}?path={Uri.EscapeDataString(path)}";
                Debug.WriteLine($"[TX] Requesting List: {url}");

                var response = await _http.GetAsync(url);
                sw.Stop();
                Debug.WriteLine($"[RX] List returned in {sw.ElapsedMilliseconds}ms");

                if (!response.IsSuccessStatusCode)
                {
                    if ((int)response.StatusCode == 401) IsAccessDenied = true;
                    _esp32Items.Clear();
                    return;
                }

                IsAccessDenied = false; // SUCCESS!
                var responseBody = await response.Content.ReadAsStringAsync();

                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    NumberHandling = JsonNumberHandling.AllowReadingFromString
                };
                var list = JsonSerializer.Deserialize<List<FileItem>>(responseBody, options);

                if (list != null)
                {
                    _currentEsp32Path = path;
                    Esp32PathLabel.Text = GetDisplayEsp32Path(_currentEsp32Path);

                    _esp32Items = new System.Collections.ObjectModel.ObservableCollection<FileItem>(list.OrderByDescending(x => x.IsDirectory).ThenBy(x => x.Name));
                    Esp32ListView.ItemsSource = _esp32Items;

                    if (esp32ScrollViewer != null)
                    {
                        if (wasAtBottom)
                        {
                            _ = Dispatcher.InvokeAsync(() => esp32ScrollViewer.ScrollToBottom(), System.Windows.Threading.DispatcherPriority.ContextIdle);
                        }
                        else if (savedScrollOffset > 0)
                        {
                            _ = Dispatcher.InvokeAsync(() =>
                            {
                                // VirtualizingStackPanel clamps ScrollToVerticalOffset if it hasn't measured items yet.
                                // We force it to "walk" down to the target offset by repeatedly scrolling and updating layout.
                                int safety = 0;
                                while (Math.Abs(esp32ScrollViewer.VerticalOffset - savedScrollOffset) > 1.0 && safety++ < 20)
                                {
                                    double oldOffset = esp32ScrollViewer.VerticalOffset;
                                    esp32ScrollViewer.ScrollToVerticalOffset(savedScrollOffset);
                                    Esp32ListView.UpdateLayout();
                                    if (Math.Abs(esp32ScrollViewer.VerticalOffset - oldOffset) < 1.0) break; // Clamped at true bottom
                                }
                            }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                        }
                    }
                    _ = LoadEsp32StorageInfo();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RX] LOAD ERROR: {ex.Message}");
                UpdateStatus("Error: " + ex.Message, true);
                _esp32Items.Clear(); 
                _esp32Ip = ""; 
            }
            finally
            {
                Mouse.OverrideCursor = null;
                _isBusyWithTransfer = false;
            }
        }

        private async void Esp32Refresh_Click(object sender, RoutedEventArgs e)
        {
            string baseUrl = _connectionService.GetBaseUrl();
            if (string.IsNullOrEmpty(baseUrl))
            {
                ModernMessageBox.Show(this, "Please connect to an ESP32 board first!", "Action Required", ModernMessageBox.IconType.Error);
                return;
            }
            await LoadEsp32Directory(_currentEsp32Path);
            await LoadEsp32StorageInfo();
        }



        private void SetupLocalWatcher(string path)
        {
            try
            {
                if (_localWatcher != null)
                {
                    _localWatcher.EnableRaisingEvents = false;
                    _localWatcher.Dispose();
                    _localWatcher = null;
                }

                if (!Directory.Exists(path)) return;

                _localWatcher = new FileSystemWatcher(path)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                    IncludeSubdirectories = false,
                    EnableRaisingEvents = true
                };

                FileSystemEventHandler handler = (s, e) => 
                {
                    if (_isBusyWithTransfer) return;
                    Dispatcher.InvokeAsync(() => LoadLocalDirectory(_currentLocalPath));
                };
                RenamedEventHandler renamedHandler = (s, e) => 
                {
                    if (_isBusyWithTransfer) return;
                    Dispatcher.InvokeAsync(() => LoadLocalDirectory(_currentLocalPath));
                };

                _localWatcher.Created += handler;
                _localWatcher.Deleted += handler;
                _localWatcher.Changed += handler;
                _localWatcher.Renamed += renamedHandler;
            }
            catch { /* Permission / Path errors */ }
        }

        private void LocalRefresh_Click(object sender, RoutedEventArgs e)
        {
            LoadLocalDirectory(_currentLocalPath);
        }

        private void LoadLocalDirectory(string targetPath)
        {
            try
            {
                if (!Directory.Exists(targetPath)) return;

                double savedScrollOffset = 0;
                bool wasAtBottom = false;
                ScrollViewer? localScrollViewer = null;
                if (targetPath == _currentLocalPath)
                {
                    localScrollViewer = FindVisualChild<ScrollViewer>(LocalListView);
                    if (localScrollViewer != null) 
                    {
                        savedScrollOffset = localScrollViewer.VerticalOffset;
                        wasAtBottom = localScrollViewer.VerticalOffset >= (localScrollViewer.ScrollableHeight - 1);
                    }
                }

                _currentLocalPath = targetPath;
                LocalPathLabel.Text = _currentLocalPath;
                SetupLocalWatcher(_currentLocalPath);

                var tempItems = new List<FileItem>();

                foreach (var d in Directory.GetDirectories(targetPath))
                {
                    var di = new DirectoryInfo(d);
                    tempItems.Add(new FileItem { Name = di.Name, Path = di.FullName, Modified = di.LastWriteTime, IsDirectory = true });
                }

                foreach (var f in Directory.GetFiles(targetPath))
                {
                    var fi = new FileInfo(f);
                    tempItems.Add(new FileItem { Name = fi.Name, Path = fi.FullName, Modified = fi.LastWriteTime, IsDirectory = false, Size = fi.Length });
                }

                _localItems = new System.Collections.ObjectModel.ObservableCollection<FileItem>(tempItems.OrderByDescending(x => x.IsDirectory).ThenBy(x => x.Name));
                LocalListView.ItemsSource = _localItems;

                if (localScrollViewer != null)
                {
                    if (wasAtBottom)
                    {
                        _ = Dispatcher.InvokeAsync(() => localScrollViewer.ScrollToBottom(), System.Windows.Threading.DispatcherPriority.ContextIdle);
                    }
                    else if (savedScrollOffset > 0)
                    {
                        _ = Dispatcher.InvokeAsync(() =>
                        {
                            // VirtualizingStackPanel clamps ScrollToVerticalOffset if it hasn't measured items yet.
                            // We force it to "walk" down to the target offset by repeatedly scrolling and updating layout.
                            int safety = 0;
                            while (Math.Abs(localScrollViewer.VerticalOffset - savedScrollOffset) > 1.0 && safety++ < 20)
                            {
                                double oldOffset = localScrollViewer.VerticalOffset;
                                localScrollViewer.ScrollToVerticalOffset(savedScrollOffset);
                                LocalListView.UpdateLayout();
                                if (Math.Abs(localScrollViewer.VerticalOffset - oldOffset) < 1.0) break; // Clamped at true bottom
                            }
                        }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                    }
                }
            }
            catch (Exception ex) { ModernMessageBox.Show(this, "Error: " + ex.Message, "Error", ModernMessageBox.IconType.Error); }
        }

        private void LocalUpBtn_Click(object sender, RoutedEventArgs e) => NavigateUp(true);
        private async void Esp32UpBtn_Click(object sender, RoutedEventArgs e) => NavigateUp(false);

        private void LocalPathLabel_RightClick(object sender, MouseButtonEventArgs e)
        {
            try
            {
                string path = LocalPathLabel.Text;
                if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
                {
                    Process.Start("explorer.exe", $"\"{path}\"");
                    TransferStatus.Text = "Opening PC directory...";
                    e.Handled = true;
                }
            }
            catch { }
        }

        private void LocalBack_Click(object sender, RoutedEventArgs e) => NavigateBack(true);
        private async void Esp32Back_Click(object sender, RoutedEventArgs e) => NavigateBack(false);

        private async void NavigateBack(bool isLocal)
        {
            if (isLocal)
            {
                if (_localBackStack.Count > 0) LoadLocalDirectory(_localBackStack.Pop());
            }
            else
            {
                if (_esp32BackStack.Count > 0) await LoadEsp32Directory(_esp32BackStack.Pop());
            }
        }

        private async void NavigateUp(bool isLocal)
        {
            if (isLocal)
            {
                var parent = Directory.GetParent(_currentLocalPath);
                if (parent != null)
                {
                    _localBackStack.Push(_currentLocalPath);
                    LoadLocalDirectory(parent.FullName);
                }
            }
            else
            {
                if (_currentEsp32Path == "/" || _currentEsp32Path == "/lfs" || _currentEsp32Path == "/sd" || string.IsNullOrEmpty(_currentEsp32Path)) return;

                _esp32BackStack.Push(_currentEsp32Path);

                var parts = _currentEsp32Path.TrimEnd('/').Split('/');
                var parent = string.Join("/", parts.Take(parts.Length - 1));
                if (string.IsNullOrEmpty(parent)) parent = GetEsp32RootPath();
                await LoadEsp32Directory(parent);
            }
        }

        private void LocalPathLabel_GotFocus(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox tb) tb.SelectAll();
        }

        private void LocalPathLabel_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is TextBox tb && !tb.IsFocused)
            {
                tb.Focus();
                e.Handled = true;
            }
        }

        private void LocalPathLabel_Click(object sender, MouseButtonEventArgs e)
        {
            OpenLocalFolderSelector();
        }

        private void LocalPathTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && sender is TextBox tb)
            {
                string newPath = tb.Text.Trim();
                if (Directory.Exists(newPath))
                {
                    _localBackStack.Push(_currentLocalPath);
                    LoadLocalDirectory(newPath);
                    // Move focus away to confirm entry
                    LocalListView.Focus();
                }
                else
                {
                    ModernMessageBox.Show(this, "The directory path does not exist:\n" + newPath, "Path Error", ModernMessageBox.IconType.Error);
                    tb.Text = _currentLocalPath; // Revert
                }
                e.Handled = true;
            }
        }

        private void OpenLocalFolderSelector()
        {
            var dialog = new OpenFolderDialog
            {
                InitialDirectory = _currentLocalPath,
                Title = "Select PC Folder"
            };

            if (dialog.ShowDialog() == true)
            {
                _localBackStack.Push(_currentLocalPath);
                LoadLocalDirectory(dialog.FolderName);
            }
        }

        private async Task CommitRename(FileItem item, string newName, string? side)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(newName))
                {
                    item.Name = item.OldName;
                    return;
                }

                if (side == "ESP32")
                {
                    int maxLen = GetEsp32RootPath() == "/lfs" ? EspApi.MaxLittleFSFilenameLength : EspApi.MaxSDFilenameLength;
                    if (maxLen > 0 && newName.Length > maxLen)
                    {
                        ModernMessageBox.Show(this, $"Filename is too long ({newName.Length} characters). Maximum allowed length for this filesystem is {maxLen} characters.", "Filename Too Long", ModernMessageBox.IconType.Error);
                        item.Name = item.OldName;
                        return;
                    }

                    string baseUrl = _connectionService.GetBaseUrl();
                    string dir = Path.GetDirectoryName(item.Path.Replace("/", "\\"))?.Replace("\\", "/") ?? "/";
                    if (string.IsNullOrEmpty(dir)) dir = "/";
                    string newPath = dir.EndsWith("/") ? dir + newName : dir + "/" + newName;

                    await _http.GetAsync($"{baseUrl}{EspApi.Rename}?old={Uri.EscapeDataString(item.Path)}&new={Uri.EscapeDataString(newPath)}");
                    await LoadEsp32Directory(_currentEsp32Path);
                }
                else // Local
                {
                    string dir = Path.GetDirectoryName(item.Path) ?? "";
                    string newPath = Path.Combine(dir, newName);
                    if (!ShellService.TryMoveFileSystemItem(item.Path, newPath, item.IsDirectory, out string? err))
                    {
                        item.Name = item.OldName;
                        SetStatusTemporarily(err!);
                        return;
                    }
                    LoadLocalDirectory(_currentLocalPath);
                }
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, "Rename Error: " + ex.Message, "Process Error", ModernMessageBox.IconType.Error);
                item.Name = item.OldName;
            }
        }

        // --- Live UI Injection Methods ---
        public void InjectLocalFileItem(string fullPath, bool isDir, long size, long mtime)
        {
            if (_localItems == null || string.IsNullOrEmpty(_currentLocalPath)) return;
            
            string? parent = Path.GetDirectoryName(fullPath);
            if (parent == null) return;
            if (!string.Equals(parent.TrimEnd('\\'), _currentLocalPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;

            string name = Path.GetFileName(fullPath);
            var existing = _localItems.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            
            if (existing != null)
            {
                existing.Size = size;
                existing.mtime = mtime;
            }
            else
            {
                _localItems.Add(new FileItem { Name = name, Path = fullPath, IsDirectory = isDir, Size = size, mtime = mtime });
            }
        }

        public void InjectEsp32FileItem(string remotePath, bool isDir, long size, long mtime)
        {
            if (_esp32Items == null || string.IsNullOrEmpty(_currentEsp32Path)) return;
            
            string parent = "";
            int lastSlash = remotePath.LastIndexOf('/');
            if (lastSlash >= 0)
            {
                parent = remotePath.Substring(0, lastSlash);
            }
            if (string.IsNullOrEmpty(parent)) parent = "/";

            if (!string.Equals(parent, _currentEsp32Path, StringComparison.Ordinal)) return;

            string name = remotePath.Substring(lastSlash + 1);
            var existing = _esp32Items.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.Ordinal));
            
            if (existing != null)
            {
                existing.Size = size;
                existing.mtime = mtime;
            }
            else
            {
                _esp32Items.Add(new FileItem { Name = name, Path = remotePath, IsDirectory = isDir, Size = size, mtime = mtime });
            }
        }

        // --- Column Sorting Logic ---
        private GridViewColumnHeader? _lastHeaderClicked = null;
        private ListSortDirection _lastDirection = ListSortDirection.Ascending;

        private void HeaderClicked(object sender, RoutedEventArgs e)
        {
            if (!(e.OriginalSource is GridViewColumnHeader headerClicked) || headerClicked.Role == GridViewColumnHeaderRole.Padding) return;
            if (!(sender is ListView listView)) return;
            string propertyName = "";

            string? header = headerClicked.Column?.Header as string;
            if (header == "Name") propertyName = "Name";
            else if (header == "Size") propertyName = "Size";
            else if (header == "Modified") propertyName = "mtime";
            else return;

            ListSortDirection direction;
            if (headerClicked != _lastHeaderClicked) direction = ListSortDirection.Ascending;
            else direction = (_lastDirection == ListSortDirection.Ascending) ? ListSortDirection.Descending : ListSortDirection.Ascending;

            Sort(listView, propertyName, direction);
            _lastHeaderClicked = headerClicked;
            _lastDirection = direction;
        }

        private void Sort(ListView lv, string sortBy, ListSortDirection direction)
        {
            ICollectionView dataView = CollectionViewSource.GetDefaultView(lv.ItemsSource);
            if (dataView == null) return;
            dataView.SortDescriptions.Clear();
            dataView.SortDescriptions.Add(new SortDescription("isDir", ListSortDirection.Descending));
            dataView.SortDescriptions.Add(new SortDescription(sortBy, direction));
            dataView.Refresh();
        }
    }
}
