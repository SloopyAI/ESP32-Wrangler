using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Diagnostics;
using System.IO.Compression;
using ESP32_Wrangler.Models;
using ESP32_Wrangler.Services;
using ESP32_Wrangler.UI;
using ESP32_Wrangler.Constants;

namespace ESP32_Wrangler
{
    public partial class MainWindow
    {
        private static readonly string[] IMAGE_EXTENSIONS_WITH_WEBP = { ".jpg", ".jpeg", ".png", ".bmp", ".webp", ".gif", ".ico" };
        private static readonly string[] AUDIO_EXTENSIONS = { ".wav", ".mp3", ".aac", ".flac", ".m4a", ".wma" };
        private static readonly string[] VIDEO_EXTENSIONS = { ".mp4", ".avi", ".mov", ".mkv", ".webm" };

        // --- Security Gatekeeper ---
        private bool IsFileSafeToOpen(string path)
        {
            if (Directory.Exists(path)) return true; // Folders are safe
            if (!File.Exists(path)) return false;

            // 1. Basic extension whitelist
            string[] safeExtensions = { 
                ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".ico", ".mp4", ".avi", 
                ".txt", ".md", ".json", ".log", ".zip", ".pdf", ".h", ".hpp", ".cpp", ".c",
                ".wav", ".mp3", ".aac", ".flac", ".m4a", ".wma" 
            };
            string ext = Path.GetExtension(path).ToLower();

            if (!safeExtensions.Contains(ext)) return false;

            // 2. Magic Byte Check (Peek inside the file for MZ signature)
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (fs.Length < 2) return true; // Too small to be an EXE
                    int b1 = fs.ReadByte();
                    int b2 = fs.ReadByte();

                    // 'M' and 'Z' (0x4D, 0x5A) - Windows Executable / DLL
                    if (b1 == 0x4D && b2 == 0x5A) return false;

                    // '#' and '!' (0x23, 0x21) - Unix/Shell Shebang
                    if (b1 == 0x23 && b2 == 0x21) return false;

                    // '<' and '?' (0x3C, 0x3F) or '<' and 's' (0x3C, 0x73) - PHP or HTML Script tags
                    if (b1 == 0x3C && (b2 == 0x3F || b2 == 0x73)) return false;

                    // '@' and 'e' (0x40, 0x65) - Common start of @echo (Batch)
                    if (b1 == 0x40 && b2 == 0x65) return false;
                }
            }
            catch { return false; }

            return true;
        }

        private void SafeProcessStart(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (!File.Exists(path) && !Directory.Exists(path)) return;

            if (IsFileSafeToOpen(path))
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "open" });
            }
            else
            {
                ModernMessageBox.Show(this,
                    $"Security Block: The file '{Path.GetFileName(path)}' was blocked.\n\n" +
                    "Only valid media and document files are allowed to be opened directly.",
                    "Security Warning",
                    ModernMessageBox.IconType.Error);
            }
        }

        // --- Hover Tracking ---
        private Control? _hoveredListView;
        private void List_MouseEnter(object sender, MouseEventArgs e) => _hoveredListView = sender as Control;
        private void List_MouseLeave(object sender, MouseEventArgs e) => _hoveredListView = null;

        private FileItem? _dragHighlightedFolder;

        private void ClearDragHighlight()
        {
            if (_dragHighlightedFolder != null)
            {
                _dragHighlightedFolder.IsDropTarget = false;
                _dragHighlightedFolder = null;
            }
        }

        private void List_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;

            if (sender is ListView listView)
            {
                Point pos = e.GetPosition(listView);
                FileItem? hoveredItem = GetItemAtPosition(listView, pos);

                if (hoveredItem != null && hoveredItem.IsDirectory)
                {
                    if (_dragHighlightedFolder != hoveredItem)
                    {
                        ClearDragHighlight();
                        hoveredItem.IsDropTarget = true;
                        _dragHighlightedFolder = hoveredItem;
                    }
                }
                else
                {
                    ClearDragHighlight();
                }
            }
        }

        private void List_DragLeave(object sender, DragEventArgs e)
        {
            ClearDragHighlight();
        }

        // --- Connection Handling ---
        private async void ReconnectBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_esp32Ip))
            {
                Disconnect();
                TransferStatus.Text = "Disconnected by User";
                return;
            }

            string targetIp = IpComboBox.Text?.Trim() ?? "";

            if (string.IsNullOrEmpty(targetIp))
            {
                ModernMessageBox.Show(this,
                    "No IP address selected.\n\n" +
                    "To connect, please:\n" +
                    "1. Ensure your ESP32 board is powered ON.\n" +
                    "2. Make sure it is connected to the same Wi-Fi network.\n" +
                    "3. Ensure the code on board has the Mongoose OTA/API Server started.\n" +
                    "4. Select or type the board's IP address in the box above.",
                    "Connection Required");
                return;
            }

            await ConnectToIp(targetIp);
        }


        // --- Keyboard Handling ---
        private async void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.FocusedElement is TextBox) return;
            bool isCtrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;

            var target = _hoveredListView;
            if (target == null)
            {
                if (LocalListView.IsKeyboardFocusWithin) target = LocalListView;
                else if (Esp32ListView.IsKeyboardFocusWithin) target = Esp32ListView;
            }
            if (target == null) return;

            bool isLocal = target == LocalListView;

            switch (e.Key)
            {
                case Key.C when isCtrl:
                    if (isLocal)
                        LocalCopy_Click(null, null);
                    else
                        Esp32Copy_Click(null, null);
                    e.Handled = true;
                    break;
                case Key.V when isCtrl:
                    if (isLocal)
                        LocalPaste_Click(null, null);
                    else
                        Esp32Paste_Click(null, null);
                    e.Handled = true;
                    break;
                case Key.Enter:
                    if (target is ListView lv && lv.SelectedItem is FileItem item && item.IsDirectory)
                    {
                        if (isLocal)
                        {
                            _localBackStack.Push(_currentLocalPath);
                            LoadLocalDirectory(item.Path);
                        }
                        else
                        {
                            _esp32BackStack.Push(_currentEsp32Path);
                            await LoadEsp32Directory(item.Path);
                        }
                    }
                    e.Handled = true;
                    break;
                case Key.Back:
                    NavigateBack(isLocal);
                    e.Handled = true;
                    break;
                case Key.Delete:
                    if (isLocal)
                        LocalDelete_Click(null, null);
                    else
                        Esp32Delete_Click(null, null);
                    e.Handled = true;
                    break;
            }
        }

        // --- Mouse Handling ---
        private void ListView_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            (sender as Control)?.Focus();
            var lvi = (e.OriginalSource as DependencyObject)?.FindParent<ListViewItem>();
            if (lvi != null) lvi.IsSelected = true;
        }

        private void MainWindow_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_activeViewer != null)
            {
                _activeViewer.Close();
                _activeViewer = null;
                e.Handled = true;
            }
        }

        // --- Navigation ---
        private async void Esp32NewFolder_Click(object sender, RoutedEventArgs e)
        {
            await CreateNewFolderCommon(true);
        }

        private void Esp32Rename_Click(object sender, RoutedEventArgs e)
        {
            if (Esp32ListView.SelectedItem is FileItem item)
            {
                item.OldName = item.Name;
                item.IsEditing = true;
            }
        }

        // --- In-Situ Rename Event Handlers ---
        private void RenameTextBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is TextBox tb && (bool)e.NewValue)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    tb.Focus();
                    tb.SelectAll();
                }), DispatcherPriority.Input);
            }
        }

        private void RenameTextBox_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox tb && tb.Visibility == Visibility.Visible)
            {
                tb.Focus();
                tb.SelectAll();
            }
        }

        private async void RenameTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (sender is TextBox tb && tb.DataContext is FileItem item)
            {
                if (e.Key == Key.Enter)
                {
                    string newName = tb.Text.Trim();
                    item.IsEditing = false;
                    if (newName != item.OldName)
                        await CommitRename(item, newName, tb.Tag as string);
                }
                else if (e.Key == Key.Escape)
                {
                    item.Name = item.OldName;
                    item.IsEditing = false;
                }
            }
        }

        private async void RenameTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox tb && tb.DataContext is FileItem item && item.IsEditing)
            {
                string newName = tb.Text.Trim();
                item.IsEditing = false;
                if (newName != item.OldName) await CommitRename(item, newName, tb.Tag as string);
            }
        }

        // --- Move Logic ---
        private void ListView_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var listView = sender as ListView;
            listView?.Focus();

            _isLeftMouseDown = true;
            _dragStartPoint = e.GetPosition(null);
            _itemToSelectOnUp = null;
            
            // 1. Find if we clicked on an item
            DependencyObject dep = (DependencyObject)e.OriginalSource;
            ListViewItem? lvi = null;
            DependencyObject curr = dep;
            while (curr != null && curr != sender)
            {
                if (curr is ListViewItem)
                {
                    lvi = curr as ListViewItem;
                    break;
                }
                curr = VisualTreeHelper.GetParent(curr);
            }

            if (lvi != null)
            {
                // --- ITEM CLICK LOGIC ---
                var item = lvi.Content as FileItem;
                if (item != null && listView != null && listView.SelectedItems.Contains(item))
                {
                    // If we click an ALREADY selected item, we handle it on 'MouseUp' instead.
                    // This is standard Windows behavior that allows starting a Drag operation 
                    // on a group of files without deselecting them on 'MouseDown'.
                    if (e.ClickCount > 1) return;
                    _itemToSelectOnUp = item;
                    e.Handled = true;
                }
            }
            else
            {
                // --- BACKGROUND / NON-ITEM CLICK ---
                // We want to deselect ONLY if hitting whitespace. 
                // Don't deselect if hitting a Scrollbar or the Column Headers!
                bool isActionableBackground = true;
                curr = dep;
                while (curr != null && curr != sender)
                {
                    if (curr is GridViewColumnHeader || 
                        curr is System.Windows.Controls.Primitives.ScrollBar) 
                    { 
                        isActionableBackground = false; 
                        break; 
                    }
                    curr = VisualTreeHelper.GetParent(curr);
                }

                if (isActionableBackground)
                {
                    listView?.UnselectAll();
                }
            }
        }

        private void ListView_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _isLeftMouseDown = false;
            if (_itemToSelectOnUp != null)
            {
                var listView = sender as ListView;
                if (listView != null)
                {
                    if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                    {
                        if (listView.SelectedItems.Contains(_itemToSelectOnUp)) listView.SelectedItems.Remove(_itemToSelectOnUp);
                        else listView.SelectedItems.Add(_itemToSelectOnUp);
                    }
                    else listView.SelectedItem = _itemToSelectOnUp;
                }
                _itemToSelectOnUp = null;
            }
        }

        private void LocalListView_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed && _isLeftMouseDown)
            {
                Point mousePos = e.GetPosition(null);
                Vector diff = _dragStartPoint - mousePos;
                if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance || Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
                {
                    _isLeftMouseDown = false; // Reset to prevent re-triggering
                    _itemToSelectOnUp = null;
                    if (LocalListView.SelectedItems.Count > 0)
                    {
                        var selection = LocalListView.SelectedItems.Cast<FileItem>().ToList();
                        
                        // Construct the DataObject with both FileDrop (for Explorer) and custom List<FileItem> (for internal drops)
                        var dragData = new DataObject();
                        var filePaths = selection.Select(f => f.Path).ToArray();
                        dragData.SetData(DataFormats.FileDrop, filePaths);
                        dragData.SetData(typeof(List<FileItem>), selection);

                        DragDrop.DoDragDrop(LocalListView, dragData, DragDropEffects.Copy);
                    }
                }
            }
        }

        private void Esp32ListView_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed && _isLeftMouseDown)
            {
                Point mousePos = e.GetPosition(null);
                Vector diff = _dragStartPoint - mousePos;
                if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance || Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
                {
                    _isLeftMouseDown = false; // Reset to prevent re-triggering
                    _itemToSelectOnUp = null;
                    if (Esp32ListView.SelectedItems.Count > 0)
                    {
                        var selection = Esp32ListView.SelectedItems.Cast<FileItem>().ToList();
                        DragDrop.DoDragDrop(Esp32ListView, selection, DragDropEffects.Copy);
                    }
                }
            }
        }

        private string GetTargetDirectory(ListView listView, DragEventArgs e, string currentPath, bool isEsp32)
        {
            Point dropPoint = e.GetPosition(listView);
            FileItem? targetItem = GetItemAtPosition(listView, dropPoint);
            if (targetItem != null && targetItem.IsDirectory)
            {
                if (isEsp32) return (currentPath.EndsWith("/") ? currentPath : currentPath + "/") + targetItem.Name;
                else return Path.Combine(currentPath, targetItem.Name);
            }
            return currentPath;
        }

        private FileItem? GetItemAtPosition(ListView listView, Point position)
        {
            var element = listView.InputHitTest(position) as DependencyObject;
            while (element != null && !(element is ListViewItem))
                element = VisualTreeHelper.GetParent(element) ?? LogicalTreeHelper.GetParent(element);
            return (element as ListViewItem)?.Content as FileItem;
        }

        private async void Esp32ListView_Drop(object sender, DragEventArgs e)
        {
            ClearDragHighlight();
            string baseUrl = _connectionService.GetBaseUrl();
            if (string.IsNullOrEmpty(baseUrl)) 
            { 
                ModernMessageBox.Show(this, "Please connect to an ESP32 board before attempting to send files.", "Board not connected ?", ModernMessageBox.IconType.Error); 
                return; 
            }
            string targetPath = GetTargetDirectory(Esp32ListView, e, _currentEsp32Path, true);
            bool bypassProcessors = (e.KeyStates & DragDropKeyStates.ControlKey) != 0 ||
                                    Keyboard.Modifiers.HasFlag(ModifierKeys.Control);

            // Capture DragEventArgs payload synchronously before awaiting _transferGate
            List<FileItem>? droppedItems = (e.Data.GetData(typeof(List<FileItem>)) as List<FileItem>)?.ToList();
            string[]? droppedFiles = (droppedItems == null && e.Data.GetDataPresent(DataFormats.FileDrop))
                ? (string[]?)e.Data.GetData(DataFormats.FileDrop)
                : null;
            string? droppedUrl = null;
            if (droppedItems == null && droppedFiles == null &&
                (e.Data.GetDataPresent("UniformResourceLocatorW") || e.Data.GetDataPresent(DataFormats.Text) || e.Data.GetDataPresent(DataFormats.UnicodeText)))
            {
                if (e.Data.GetDataPresent("UniformResourceLocatorW") && e.Data.GetData("UniformResourceLocatorW") is MemoryStream ms)
                {
                    using (var reader = new StreamReader(ms, System.Text.Encoding.Unicode)) droppedUrl = reader.ReadToEnd().TrimEnd('\0');
                }
                else droppedUrl = (e.Data.GetData(DataFormats.UnicodeText) ?? e.Data.GetData(DataFormats.Text))?.ToString();
            }
            e.Handled = true;

            await WaitForTransferGateAsync();
            try
            {
                baseUrl = _connectionService.GetBaseUrl();
                if (string.IsNullOrEmpty(baseUrl)) return;

                if (droppedItems is List<FileItem> items)
                {
                    // Keep track of names locally to handle multiple drops correctly
                    var namesInTarget = _esp32Items.Select(x => x.Name).ToList();

                    foreach (var item in items)
                    {
                        bool isSourceLocal = item.Path.Contains(":") || item.Path.StartsWith("\\\\");

                        // If it's 1 single image, we use the Processor (only for PC sources) unless CTRL is held.
                        if (!bypassProcessors && items.Count == 1 && !item.IsDirectory && isSourceLocal && IMAGE_EXTENSIONS_WITH_WEBP.Contains(Path.GetExtension(item.Name).ToLower()))
                        {
                            string destPath = (targetPath.EndsWith("/") ? targetPath : targetPath + "/") + item.Name;
                            bool isSameFolder = item.Path.Equals(destPath, StringComparison.OrdinalIgnoreCase);
                            
                            // If same folder, it's a Duplicate (Don't delete source). 
                            // If different folder, it's a Move (Delete source).
                            bool deleteSource = !item.Path.Contains(":") && !item.Path.StartsWith("\\\\") && !isSameFolder;
                            
                            // For self-drop duplicates, suggest a new name immediately
                            string suggestedName = item.Name;
                            if (isSameFolder)
                            {
                                suggestedName = GetNextAvailableName(item.Name, namesInTarget);
                            }

                            await ProcessAndUploadSingleItem(item, targetPath, deleteSource, suggestedName);
                            return;
                        }

                        // Single audio file -> Audio Processor (only for PC sources) unless CTRL is held
                        if (!bypassProcessors && items.Count == 1 && !item.IsDirectory && isSourceLocal && AUDIO_EXTENSIONS.Contains(Path.GetExtension(item.Name).ToLower()))
                        {
                            string destPath = (targetPath.EndsWith("/") ? targetPath : targetPath + "/") + item.Name;
                            bool isSameFolder = item.Path.Equals(destPath, StringComparison.OrdinalIgnoreCase);
                            bool deleteSource = !item.Path.Contains(":") && !item.Path.StartsWith("\\\\") && !isSameFolder;
                            string suggestedName = isSameFolder
                                ? GetNextAvailableName(item.Name, namesInTarget) : item.Name;

                            await ProcessAndUploadSingleAudio(item, targetPath, deleteSource, suggestedName);
                            return;
                        }

                        // Video files: Multiple videos rejected immediately (unless bypassing with CTRL)
                        if (!bypassProcessors)
                        {
                            int videoCount = items.Count(x => !x.IsDirectory && VIDEO_EXTENSIONS.Contains(Path.GetExtension(x.Name).ToLower()));
                            if (videoCount > 1)
                            {
                                ModernMessageBox.Show(this, "Wrangler can only convert one video file at a time. Please drop a single video.", "Single Video Only", ModernMessageBox.IconType.Error);
                                return;
                            }
                            if (items.Count == 1 && !item.IsDirectory && VIDEO_EXTENSIONS.Contains(Path.GetExtension(item.Name).ToLower()))
                            {
                                string destPath = (targetPath.EndsWith("/") ? targetPath : targetPath + "/") + item.Name;
                                bool isSameFolder = item.Path.Equals(destPath, StringComparison.OrdinalIgnoreCase);
                                bool deleteSource = !item.Path.Contains(":") && !item.Path.StartsWith("\\\\") && !isSameFolder;
                                string suggestedName = isSameFolder
                                    ? GetNextAvailableName(item.Name, namesInTarget) : item.Name;

                                await ProcessAndUploadSingleVideo(item, targetPath, deleteSource, suggestedName);
                                return;
                            }
                        }

                        if (!item.Path.Contains(":") && !item.Path.StartsWith("\\\\"))
                        {
                            // INTERNAL MOVE / COPY (ESP32 -> ESP32)
                            string destPathBase = (targetPath.EndsWith("/") ? targetPath : targetPath + "/");
                            string destPath = destPathBase + item.Name;
                            
                            TransferProgress.IsIndeterminate = true;
                            _isBusyWithTransfer = true;
                            Mouse.OverrideCursor = Cursors.Wait;

                            try
                            {
                                // SELF-DROP DETECTION -> DUPLICATE IN PLACE
                                if (item.Path == destPath)
                                {
                                    string newName = GetNextAvailableName(item.Name, namesInTarget);
                                    namesInTarget.Add(newName);
                                    string finalDest = destPathBase + newName;
                                    TransferStatus.Text = $"Copying: {item.Name} -> {newName}";
                                    await _http.GetAsync($"{baseUrl}{EspApi.Copy}?old={Uri.EscapeDataString(item.Path)}&new={Uri.EscapeDataString(finalDest)}");
                                }
                                else
                                {
                                    TransferStatus.Text = $"Moving: {item.Name}";
                                    await _http.GetAsync($"{baseUrl}{EspApi.Rename}?old={Uri.EscapeDataString(item.Path)}&new={Uri.EscapeDataString(destPath)}");
                                }
                            }
                            finally
                            {
                                TransferProgress.IsIndeterminate = false;
                                Mouse.OverrideCursor = null;
                                _isBusyWithTransfer = false;
                            }
                        }
                        else
                        {
                            // PC -> ESP32
                            if (item.IsDirectory) await UploadFolder(item.Path, targetPath, null, false);
                            else await UploadFile(item.Path, targetPath, null, false, false);
                        }
                    }
                    await LoadEsp32Directory(_currentEsp32Path);
                    SetStatusTemporarily("Operation Complete");
                }
                else if (droppedFiles is string[] files)
                {
                    // Dropping from External Windows Explorer
                    foreach (var file in files)
                    {
                        if (!bypassProcessors && files.Length == 1 && IMAGE_EXTENSIONS_WITH_WEBP.Contains(Path.GetExtension(file).ToLower()))
                        {
                            var item = new FileItem { Path = file, Name = Path.GetFileName(file), IsDirectory = false };
                            await ProcessAndUploadSingleItem(item, targetPath, false, null);
                            break;
                        }
                        else if (!bypassProcessors && files.Length == 1 && AUDIO_EXTENSIONS.Contains(Path.GetExtension(file).ToLower()))
                        {
                            var item = new FileItem { Path = file, Name = Path.GetFileName(file), IsDirectory = false };
                            await ProcessAndUploadSingleAudio(item, targetPath, false, null);
                            break;
                        }
                        else if (!bypassProcessors && VIDEO_EXTENSIONS.Contains(Path.GetExtension(file).ToLower()))
                        {
                            int videoCount = files.Count(f => VIDEO_EXTENSIONS.Contains(Path.GetExtension(f).ToLower()));
                            if (videoCount > 1)
                            {
                                ModernMessageBox.Show(this, "Wrangler can only convert one video file at a time. Please drop a single video.", "Single Video Only", ModernMessageBox.IconType.Error);
                                break;
                            }
                            var item = new FileItem { Path = file, Name = Path.GetFileName(file), IsDirectory = false };
                            await ProcessAndUploadSingleVideo(item, targetPath, false, null);
                            break;
                        }
                        else if (Directory.Exists(file)) await UploadFolder(file, targetPath, null, false);
                        else await UploadFile(file, targetPath, null, false, false);
                    }
                }
                else if (droppedUrl != null && (droppedUrl.StartsWith("http://") || droppedUrl.StartsWith("https://")))
                {
                    await ProcessAndUploadWebItem(droppedUrl, targetPath);
                    await LoadEsp32Directory(_currentEsp32Path);
                }
            }
            finally
            {
                _transferGate.Release();
            }
        }

        private async void LocalListView_Drop(object sender, DragEventArgs e)
        {
            ClearDragHighlight();
            string targetPath = GetTargetDirectory(LocalListView, e, _currentLocalPath, false);

            // Capture DragEventArgs payload synchronously before awaiting _transferGate
            DragDropKeyStates keyStates = e.KeyStates;
            List<FileItem>? droppedItems = (e.Data.GetData(typeof(List<FileItem>)) as List<FileItem>)?.ToList();
            string[]? droppedFiles = (droppedItems == null && e.Data.GetDataPresent(DataFormats.FileDrop))
                ? (string[]?)e.Data.GetData(DataFormats.FileDrop)
                : null;
            string? droppedUrl = null;
            if (droppedItems == null && droppedFiles == null &&
                (e.Data.GetDataPresent("UniformResourceLocatorW") || e.Data.GetDataPresent(DataFormats.Text) || e.Data.GetDataPresent(DataFormats.UnicodeText)))
            {
                if (e.Data.GetDataPresent("UniformResourceLocatorW") && e.Data.GetData("UniformResourceLocatorW") is MemoryStream ms)
                {
                    using (var reader = new StreamReader(ms, System.Text.Encoding.Unicode)) droppedUrl = reader.ReadToEnd().TrimEnd('\0');
                }
                else droppedUrl = (e.Data.GetData(DataFormats.UnicodeText) ?? e.Data.GetData(DataFormats.Text))?.ToString();
            }
            e.Handled = true;

            await WaitForTransferGateAsync();
            try
            {
                if (droppedItems is List<FileItem> items)
                {
                    bool isSourceLocal = items.Count > 0 && (items[0].Path.Contains(":") || items[0].Path.StartsWith("\\\\"));

                    if (items.Count == 1 && !items[0].IsDirectory && isSourceLocal && IMAGE_EXTENSIONS_WITH_WEBP.Contains(Path.GetExtension(items[0].Name).ToLower()))
                    {
                        var item = items[0];
                        string sourceDir = Path.GetDirectoryName(item.Path) ?? "";
                        bool isSameDir = sourceDir.Equals(targetPath, StringComparison.OrdinalIgnoreCase);
                        if (isSameDir)
                        {
                            var existingNames = Directory.GetFileSystemEntries(targetPath).Select(Path.GetFileName).ToList();
                            string suggestedName = _transferService.GetNextAvailableName(item.Name, existingNames!);
                            await ProcessAndUploadSingleItem(item, targetPath, deleteSourceOnSuccess: false, overrideName: suggestedName);
                        }
                        else
                        {
                            bool isMove = (keyStates & DragDropKeyStates.ControlKey) == 0;
                            await ProcessAndUploadSingleItem(item, targetPath, deleteSourceOnSuccess: isMove, overrideName: item.Name);
                        }
                        LoadLocalDirectory(_currentLocalPath);
                        return;
                    }

                    foreach (var item in items)
                    {
                        string destPath = Path.Combine(targetPath, item.Name);

                        if (item.Path.Contains(":") || item.Path.StartsWith("\\\\"))
                        {
                            // PC -> PC (Move or Duplicate)
                            if (item.Path.Equals(destPath, StringComparison.OrdinalIgnoreCase))
                            {
                                var existingNames = Directory.GetFileSystemEntries(targetPath).Select(Path.GetFileName).ToList();
                                string newName = _transferService.GetNextAvailableName(item.Name, existingNames!);
                                
                                string finalDest = Path.Combine(targetPath, newName);
                                if (item.IsDirectory) ShellService.CopyDirectory(item.Path, finalDest);
                                else File.Copy(item.Path, finalDest);
                            }
                            else
                            {
                                if (item.IsDirectory) Directory.Move(item.Path, destPath);
                                else File.Move(item.Path, destPath);
                            }
                        }
                        else
                        {
                            // ESP32 -> PC
                            if (item.IsDirectory) await DownloadFolder(item, targetPath, true);
                            else await DownloadFile(item, targetPath, true);
                        }
                    }
                    LoadLocalDirectory(_currentLocalPath);
                }
                else if (droppedFiles is string[] files)
                {
                    foreach (var file in files)
                    {
                        var existingNames = Directory.GetFileSystemEntries(targetPath).Select(Path.GetFileName).ToList();
                        string suggestedName = _transferService.GetNextAvailableName(Path.GetFileName(file), existingNames!);

                        if (files.Length == 1 && IMAGE_EXTENSIONS_WITH_WEBP.Contains(Path.GetExtension(file).ToLower()))
                        {
                            var item = new FileItem { Path = file, Name = Path.GetFileName(file), IsDirectory = false };
                            await ProcessAndUploadSingleItem(item, targetPath, false, suggestedName);
                            return;
                        }
                        else if (VIDEO_EXTENSIONS.Contains(Path.GetExtension(file).ToLower()))
                        {
                            int videoCount = files.Count(f => VIDEO_EXTENSIONS.Contains(Path.GetExtension(f).ToLower()));
                            if (videoCount > 1)
                            {
                                ModernMessageBox.Show(this, "Wrangler can only convert one video file at a time. Please drop a single video.", "Single Video Only", ModernMessageBox.IconType.Error);
                                return;
                            }
                            var item = new FileItem { Path = file, Name = Path.GetFileName(file), IsDirectory = false };
                            await ProcessAndUploadSingleVideo(item, targetPath, false, suggestedName);
                            return;
                        }
                        else
                        {
                            string dest = Path.Combine(targetPath, suggestedName);
                            if (Directory.Exists(file)) ShellService.CopyDirectory(file, dest);
                            else File.Copy(file, dest, true);
                        }
                    }
                    LoadLocalDirectory(_currentLocalPath);
                }
                else if (droppedUrl != null && (droppedUrl.StartsWith("http://") || droppedUrl.StartsWith("https://")))
                {
                    await ProcessAndSaveWebToLocal(droppedUrl, targetPath);
                }
            }
            finally
            {
                _transferGate.Release();
            }
        }

        // --- Polish Handlers ---
        private void LocalDelete_Click(object? sender, RoutedEventArgs? e)
        {
            var items = LocalListView.SelectedItems.Cast<FileItem>().ToList();
            if (items.Count == 0) return;

            string msg = items.Count == 1 ? $"Delete {items[0].Name} from your local PC?" : $"Delete {items.Count} items from your local PC?";
            if (ModernMessageBox.ShowConfirm(this, msg, "Confirm Delete"))
            {
                int failCount = 0;
                string? lastError = null;
                foreach (var item in items)
                {
                    if (!ShellService.TryDeleteFileSystemItem(item.Path, item.IsDirectory, out string? err))
                    {
                        failCount++;
                        lastError = err;
                    }
                }

                LoadLocalDirectory(_currentLocalPath);

                if (failCount > 0)
                {
                    SetStatusTemporarily(failCount == 1 ? lastError! : $"{failCount} items failed to delete.");
                }
            }
        }

        private async void LocalNewFolder_Click(object sender, RoutedEventArgs e)
        {
            await CreateNewFolderCommon(false);
        }

        private async Task CreateNewFolderCommon(bool isEsp32)
        {
            try
            {
                string baseName = "New Folder";
                List<string> existingNames;
                
                if (isEsp32)
                {
                    if (string.IsNullOrEmpty(_connectionService.GetBaseUrl())) return;
                    existingNames = _esp32Items.Select(x => x.Name).ToList();
                }
                else
                {
                    existingNames = Directory.GetFileSystemEntries(_currentLocalPath).Select(Path.GetFileName).ToList()!;
                }

                string newName = GetNextAvailableName(baseName, existingNames);

                if (isEsp32)
                {
                    string fullPath = (_currentEsp32Path.EndsWith("/") ? _currentEsp32Path : _currentEsp32Path + "/") + newName;
                    await _http.GetAsync($"{_connectionService.GetBaseUrl()}{EspApi.MkDir}?path={Uri.EscapeDataString(fullPath)}");
                    await LoadEsp32Directory(_currentEsp32Path);
                }
                else
                {
                    string fullPath = Path.Combine(_currentLocalPath, newName);
                    if (!ShellService.TryCreateDirectory(fullPath, out string? err))
                    {
                        SetStatusTemporarily(err!);
                        return;
                    }
                    LoadLocalDirectory(_currentLocalPath);
                }

                // Unified UI Logic: Select the new folder and trigger edit mode
                // Note: We use Background priority to ensure this runs AFTER any 
                // pending FileSystemWatcher refreshes have finished their UI updates.
                _ = Dispatcher.BeginInvoke(new Action(() =>
                {
                    var list = isEsp32 ? _esp32Items : _localItems;
                    var listView = isEsp32 ? Esp32ListView : LocalListView;

                    var newItem = list.FirstOrDefault(x => x.Name == newName);
                    if (newItem != null)
                    {
                        newItem.OldName = newItem.Name;
                        newItem.IsEditing = true;
                        listView.SelectedItem = newItem;
                        listView.ScrollIntoView(newItem);
                    }
                }), System.Windows.Threading.DispatcherPriority.Background);
            }
            catch (Exception ex)
            {
                string side = isEsp32 ? "ESP32" : "Local";
                ModernMessageBox.Show(this, $"{side} New Folder Error: {ex.Message}", "Error", ModernMessageBox.IconType.Error);
            }
        }

        private void LocalRename_Click(object sender, RoutedEventArgs e)
        {
            if (LocalListView.SelectedItem is FileItem item)
            {
                item.OldName = item.Name;
                item.IsEditing = true;
            }
        }

        // --- Gallery ---
        private async void DeployProject_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn)
            {
                if (UseUsbFlashChk.IsChecked == true)
                {
                    // USB mode: go direct — skip the single-item context menu
                    if (btn.Tag is ProjectBundle bundle)
                        await GalleryFlashFirmwareViaUsb(bundle);
                }
                else if (btn.ContextMenu != null)
                {
                    // OTA mode: open context menu as before
                    btn.ContextMenu.PlacementTarget = btn;
                    btn.ContextMenu.IsOpen = true;
                }
            }
        }

        private void DeployOption_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem mi && ((FrameworkElement)mi.Parent).GetValue(ContextMenu.PlacementTargetProperty) is Button btn && btn.Tag is ProjectBundle bundle)
            {
                string mode = mi.Tag?.ToString() ?? "";

                // USB mode intercept — route FW flashing through esptool instead of OTA
                if (UseUsbFlashChk.IsChecked == true && mode == "FW")
                {
                    _ = GalleryFlashFirmwareViaUsb(bundle);
                    return;
                }

                // 2. Validation
                if (mode == "FW" && !bundle.HasFirmware)
                {
                    ModernMessageBox.Show(this, "Not possible to program firmware from this bundle.", "No firmware.bin in this bundle", ModernMessageBox.IconType.Error);
                    return;
                }
                if (mode == "LFS" && !bundle.HasLFS)
                {
                    ModernMessageBox.Show(this, "Not possible to update LittleFS from this bundle.", "No LittleFS Data in this bundle", ModernMessageBox.IconType.Error);
                    return;
                }
                if (mode == "BOTH")
                {
                    if (!bundle.HasFirmware && !bundle.HasLFS)
                    {
                        ModernMessageBox.Show(this, "This bundle contains neither firmware nor LittleFS data.", "Missing Assets", ModernMessageBox.IconType.Error);
                        return;
                    }
                    if (!bundle.HasFirmware)
                    {
                        ModernMessageBox.Show(this, "The firmware binary is missing from this bundle. Deployment is not possible.", "Missing Firmware", ModernMessageBox.IconType.Error);
                        return;
                    }
                    if (!bundle.HasLFS)
                    {
                        ModernMessageBox.Show(this, "The LittleFS data files are missing from this bundle. Deployment is not possible.", "Missing LittleFS Data", ModernMessageBox.IconType.Error);
                        return;
                    }
                }

                // 3. Execution
                if (mode == "LFS") _ = DeployLittleFsOnly(bundle);
                else if (mode == "FW") _ = DeployFirmwareOnly(bundle);
                else if (mode == "BOTH") _ = DeployBoth(bundle);
            }
        }

        private void OpenBundleDocumentation_Click(object sender, RoutedEventArgs e)
        {
            ProjectBundle? bundle = null;
            if (sender is FrameworkElement fe && fe.Tag is ProjectBundle b) bundle = b;
            else bundle = GalleryList.SelectedItem as ProjectBundle;

            if (bundle != null)
            {
                try {
                    var doc = bundle.ExtractDocumentation();

                    // If CONTROL is held, open in external editor. Otherwise, use internal viewer.
                    if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                    {
                        SafeProcessStart(doc.MdFilePath);
                    }
                    else
                    {
                        var notesWin = new ESP32_Wrangler.UI.BundleMarkdownWindow(bundle);
                        notesWin.Show();
                    }
                } catch (Exception ex) {
                    ModernMessageBox.Show(this, "Failed to open documentation: " + ex.Message);
                }
            }
        }

        private void GalleryProject_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is ProjectBundle bundle)
            {
                if (bundle.IsFolder)
                {
                    FolderCard_Click(sender, e);
                    return;
                }

                try
                {
                    if (bundle.IsVideo)
                    {
                        if (bundle.PreviewVideoPath == "[PENDING]") bundle.ExtractVideo();

                        if (!string.IsNullOrEmpty(bundle.PreviewVideoPath) && File.Exists(bundle.PreviewVideoPath))
                        {
                            SafeProcessStart(bundle.PreviewVideoPath);
                        }
                    }
                    else
                    {
                        var doc = bundle.ExtractDocumentation();
                        
                        var firstImg = Directory.GetFiles(doc.TempFolder)
                            .FirstOrDefault(f => IMAGE_EXTENSIONS_WITH_WEBP.Contains(Path.GetExtension(f).ToLower()));

                        if (firstImg != null)
                        {
                            // SAFE: We've already verified the extension is in our whitelist
                            SafeProcessStart(firstImg);
                        }
                        else if (File.Exists(doc.MdFilePath))
                        {
                            // Use internal viewer for the Markdown documentation
                            var notesWin = new ESP32_Wrangler.UI.BundleMarkdownWindow(bundle);
                            notesWin.Owner = this;
                            notesWin.Show();
                        }
                    }
                }
                catch (Exception ex)
                {
                    ModernMessageBox.Show(this, "Failed to open project preview: " + ex.Message);
                }
            }
        }

        private void OpenSourceCode_Click(object sender, RoutedEventArgs e)
        {
            ProjectBundle? bundle = (sender is FrameworkElement fe ? fe.Tag as ProjectBundle : null) ?? GalleryList.SelectedItem as ProjectBundle;
            if (bundle == null) return;

            if (!bundle.HasSource)
            {
                ModernMessageBox.Show(this, "The 'source code' folder was not found in this bundle zip file.", "Missing Source", ModernMessageBox.IconType.Error);
                return;
            }

            try
            {
                // Modern Folder Picker
                var dialog = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = $"Select destination for '{bundle.Name}' Source Code",
                    InitialDirectory = _currentLocalPath
                };

                if (dialog.ShowDialog() == true)
                {
                    string targetRoot = dialog.FolderName;
                    
                    using (ZipArchive archive = ZipFile.OpenRead(bundle.ZipPath))
                    {
                        var sourceEntries = archive.Entries.Where(e => e.FullName.StartsWith("source code/", StringComparison.OrdinalIgnoreCase)).ToList();
                        int count = 0;
                        string? detectedProjectFolder = null;
                        
                        // 1. First Pass: Extract everything in 'source code/'
                        foreach (var entry in sourceEntries)
                        {
                            // Remove "source code/" prefix for extraction
                            string relativePath = entry.FullName.Substring("source code/".Length);
                            if (string.IsNullOrEmpty(relativePath)) continue; // skip the folder entry itself

                            // Identify the project folder name (the first segment after "source code/")
                            if (detectedProjectFolder == null)
                            {
                                var parts = relativePath.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
                                if (parts.Length > 0) detectedProjectFolder = parts[0];
                            }

                            string fullPath = Path.Combine(targetRoot, relativePath);
                            string? dir = Path.GetDirectoryName(fullPath);
                            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                            if (!string.IsNullOrEmpty(entry.Name)) // It's a file
                            {
                                entry.ExtractToFile(fullPath, true);
                                count++;
                            }
                        }

                        // 2. Second Pass: Extract orphaned 'data/' folder from root if it exists
                        // We place it inside the detected project folder so it's next to 'src' and 'lib'
                        if (!string.IsNullOrEmpty(detectedProjectFolder))
                        {
                            var dataEntries = archive.Entries.Where(e => e.FullName.StartsWith("data/", StringComparison.OrdinalIgnoreCase));
                            foreach (var entry in dataEntries)
                            {
                                // We want to put these into: targetRoot / detectedProjectFolder / data / ...
                                // Note: entry.FullName already contains "data/", so Path.Combine handles it.
                                string fullPath = Path.Combine(targetRoot, detectedProjectFolder, entry.FullName);
                                
                                string? dir = Path.GetDirectoryName(fullPath);
                                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                                if (!string.IsNullOrEmpty(entry.Name)) // It's a file
                                {
                                    entry.ExtractToFile(fullPath, true);
                                    count++;
                                }
                            }
                        }
                        
                        ModernMessageBox.Show(this, $"Successfully extracted {count} source files to:\n{targetRoot}", "Extraction Complete");
                        Process.Start(new ProcessStartInfo(targetRoot) { UseShellExecute = true });
                    }
                }
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, "Failed to extract source code: " + ex.Message, "Extraction Error");
            }
        }
        private void LocalListView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (LocalListView.SelectedItem is FileItem item)
            {
                if (item.IsDirectory)
                {
                    _localBackStack.Push(_currentLocalPath);
                    LoadLocalDirectory(item.Path);
                }
                else
                {
                    SafeProcessStart(item.Path);
                }
            }
        }

        private async void Esp32ListView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (Esp32ListView.SelectedItem is FileItem item)
            {
                await WaitForTransferGateAsync();
                try
                {
                    if (item.IsDirectory)
                    {
                        _esp32BackStack.Push(_currentEsp32Path);
                        await LoadEsp32Directory(item.Path);
                    }
                    else
                    {
                        string baseUrl = _connectionService.GetBaseUrl();
                        if (string.IsNullOrEmpty(baseUrl)) return;

                        try
                        {
                            _isBusyWithTransfer = true;
                            Mouse.OverrideCursor = Cursors.Wait;

                            TransferProgress.IsIndeterminate = false;
                            TransferProgress.Maximum = 100;
                            var progress = CreateProgressHandler(isLocalInjection: true);

                            string tempPath = Path.Combine(Path.GetTempPath(), item.Name);
                            InjectLocalFileItem(tempPath, false, 0, DateTimeOffset.Now.ToUnixTimeSeconds());
                            await Task.Run(async () => await _transferService.DownloadFileAsync(item.Path, tempPath, baseUrl, progress, item.Size));
                            
                            SetStatusTemporarily("Download Successful!");
                            SafeProcessStart(tempPath);
                        }
                        catch (Exception ex) 
                        { 
                            TransferStatus.Text = "Launch Error: " + ex.Message;
                            ModernMessageBox.Show(this, "Launch Error: " + ex.Message, "System Error", ModernMessageBox.IconType.Error); 
                        }
                        finally 
                        { 
                            TransferProgress.IsIndeterminate = false; 
                            TransferProgress.Value = 0;
                            Mouse.OverrideCursor = null; 
                            _isBusyWithTransfer = false; 
                        }
                    }
                }
                finally
                {
                    _transferGate.Release();
                }
            }
        }

        private void ConvertCppHeader_Click(object sender, RoutedEventArgs e)
        {
            if (LocalListView.SelectedItems.Count > 1)
            {
                ModernMessageBox.Show(this, "Please select only one image file to convert.", "Selection Error", ModernMessageBox.IconType.Error);
                return;
            }

            if (LocalListView.SelectedItem is FileItem item && !item.IsDirectory)
            {
                string ext = Path.GetExtension(item.Name).ToLower();
                if (!IMAGE_EXTENSIONS_WITH_WEBP.Contains(ext))
                {
                    ModernMessageBox.Show(this, "Please select a supported image file (.jpg, .png, .bmp, .webp).", "Unsupported Format", ModernMessageBox.IconType.Error);
                    return;
                }

                var dialog = new ExportCppHeaderWindow(item.Path, _currentLocalPath) { Owner = this };
                dialog.ShowDialog();
            }
            else
            {
                ModernMessageBox.Show(this, "Please select an image file to convert to a C++ header.", "Selection Required", ModernMessageBox.IconType.Error);
            }
        }

        private async void ConvertBinaryToCppHeader_Click(object sender, RoutedEventArgs e)
        {
            if (LocalListView.SelectedItems.Count > 1)
            {
                ModernMessageBox.Show(this, "Please select only one file to convert.", "Selection Error", ModernMessageBox.IconType.Error);
                return;
            }

            if (LocalListView.SelectedItem is not FileItem item || item.IsDirectory)
            {
                ModernMessageBox.Show(this, "Please select a file to convert to a C++ header.", "Selection Required", ModernMessageBox.IconType.Error);
                return;
            }

            string sourcePath = (!Path.IsPathRooted(item.Path) && !string.IsNullOrEmpty(_currentLocalPath))
                ? Path.Combine(_currentLocalPath, item.Path)
                : item.Path;

            if (!File.Exists(sourcePath))
            {
                ModernMessageBox.Show(this, $"File not found:\n{sourcePath}", "File Error", ModernMessageBox.IconType.Error);
                return;
            }

            string ext = Path.GetExtension(sourcePath).ToLowerInvariant();
            if (ext == ".h" || ext == ".hpp")
            {
                ModernMessageBox.Show(this, "The selected file is already a C/C++ header (.h). Conversion aborted.", "Already Header", ModernMessageBox.IconType.Error);
                return;
            }

            FileInfo fi = new FileInfo(sourcePath);
            if (fi.Length == 0)
            {
                ModernMessageBox.Show(this, "Cannot convert an empty (0 byte) file.", "Empty File", ModernMessageBox.IconType.Error);
                return;
            }

            const long maxBytes = 2 * 1024 * 1024; // 2 MB limit
            if (fi.Length > maxBytes)
            {
                double sizeMb = fi.Length / (1024.0 * 1024.0);
                ModernMessageBox.Show(this, $"The selected file is {sizeMb:F2} MB.\n\nGeneric C++ header conversion is limited to files up to 2 MB.", "File Too Large", ModernMessageBox.IconType.Error);
                return;
            }

            string targetDir = Path.GetDirectoryName(sourcePath) ?? _currentLocalPath;
            string targetPath = Path.Combine(targetDir, fi.Name + ".h");

            if (File.Exists(targetPath))
            {
                bool overwrite = ModernMessageBox.ShowConfirm(this,
                    $"The destination file already exists:\n\n{targetPath}\n\nDo you want to overwrite it?",
                    "Overwrite Existing File?");

                if (!overwrite)
                {
                    return;
                }
            }

            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                await CppHeaderExporter.GenerateBinaryHeaderAsync(sourcePath, targetPath);

                ModernMessageBox.Show(this,
                    $"C++ header generated successfully!\n\nSaved to:\n{targetPath}\n\nSize: {fi.Length:N0} bytes",
                    "Header Generated",
                    ModernMessageBox.IconType.Success);

                LoadLocalDirectory(_currentLocalPath);
            }
            catch (IOException ioEx)
            {
                ModernMessageBox.Show(this,
                    $"Could not write destination file:\n{targetPath}\n\nError: {ioEx.Message}\n\nPlease check if the file is open or locked in another program.",
                    "File Access Error",
                    ModernMessageBox.IconType.Error);
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, $"Conversion failed:\n\n{ex.Message}", "Export Error", ModernMessageBox.IconType.Error);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void ConvertVideoToAvi_Click(object sender, RoutedEventArgs e)
        {
            if (LocalListView.SelectedItems.Count > 1)
            {
                ModernMessageBox.Show(this, "Please select only one video file to convert.", "Selection Error", ModernMessageBox.IconType.Error);
                return;
            }

            if (LocalListView.SelectedItem is FileItem item && !item.IsDirectory)
            {
                string ext = Path.GetExtension(item.Name).ToLower();
                if (!VIDEO_EXTENSIONS.Contains(ext))
                {
                    ModernMessageBox.Show(this, "Please select a supported video file (.mp4, .avi, .mov, .mkv, .webm).", "Unsupported Format", ModernMessageBox.IconType.Error);
                    return;
                }

                _ = ProcessAndUploadSingleVideo(item, targetPath: _currentLocalPath);
            }
            else
            {
                ModernMessageBox.Show(this, "Please select a video file to convert.", "Selection Required", ModernMessageBox.IconType.Error);
            }
        }

        // --- Quick View ---
        private void LocalQuickView_Click(object sender, RoutedEventArgs e)
        {
            if (LocalListView.SelectedItems.Count > 1)
            {
                ModernMessageBox.Show(this, "Please select only one file to view.", "Selection Error", ModernMessageBox.IconType.Error);
                return;
            }

            if (LocalListView.SelectedItem is FileItem item)
            {
                if (!IMAGE_EXTENSIONS_WITH_WEBP.Contains(Path.GetExtension(item.Name).ToLower()))
                {
                    ModernMessageBox.Show(this, "This is not a known image format to display.", "Unsupported Format", ModernMessageBox.IconType.Error);
                    return;
                }

                try
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.UriSource = new Uri(Path.GetFullPath(item.Path));
                    bitmap.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    var viewer = new BoardAssetViewer(bitmap, item.Name) { Owner = this };
                    _activeViewer = viewer;
                    viewer.Show();
                }
                catch (Exception ex)
                {
                    ModernMessageBox.Show(this, "Failed to load image: " + ex.Message, "Visual Error", ModernMessageBox.IconType.Error);
                }
            }
        }

        private async void Esp32QuickView_Click(object sender, RoutedEventArgs e)
        {
            if (Esp32ListView.SelectedItems.Count > 1)
            {
                ModernMessageBox.Show(this, "Please select only one file to view.", "Selection Error", ModernMessageBox.IconType.Error);
                return;
            }

            if (Esp32ListView.SelectedItem is FileItem item)
            {
                if (!IMAGE_EXTENSIONS_WITH_WEBP.Contains(Path.GetExtension(item.Name).ToLower()))
                {
                    ModernMessageBox.Show(this, "This is not a known image format to display.", "Unsupported Format", ModernMessageBox.IconType.Error);
                    return;
                }

                try
                {
                    var bytes = await _http.GetByteArrayAsync($"{_connectionService.GetBaseUrl()}{EspApi.Download}?path={Uri.EscapeDataString(item.Path)}");
                    using (var ms = new MemoryStream(bytes))
                    {
                        var bitmap = new BitmapImage();
                        bitmap.BeginInit();
                        bitmap.StreamSource = ms;
                        bitmap.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
                        bitmap.CacheOption = BitmapCacheOption.OnLoad;
                        bitmap.EndInit();
                        bitmap.Freeze();
                        var viewer = new BoardAssetViewer(bitmap, item.Name) { Owner = this };
                        _activeViewer = viewer;
                        viewer.Show();
                    }
                }
                catch (Exception ex)
                {
                    ModernMessageBox.Show(this, "Failed to download or parse ESP32 image: " + ex.Message, "Visual Error", ModernMessageBox.IconType.Error);
                }
            }
        }

        // --- Props ---
        private void LocalProperties_Click(object sender, RoutedEventArgs e)
        {
            var selectedItems = LocalListView.SelectedItems.Cast<FileItem>().ToList();
            ShellService.ShowLocalProperties(this, selectedItems);
        }

        private void Esp32Properties_Click(object sender, RoutedEventArgs e)
        {
            var selectedItems = Esp32ListView.SelectedItems.Cast<FileItem>().ToList();
            ShellService.ShowEsp32Properties(this, selectedItems);
        }



        private void SetStatusTemporarily(string message, int delayMs = 2000)
        {
            TransferStatus.Text = message;
            _ = Task.Delay(delayMs).ContinueWith(t =>
            {
                Dispatcher.Invoke(() =>
                {
                    // Only clear if another message hasn't replaced it in the meantime
                    if (TransferStatus.Text == message)
                    {
                        TransferStatus.Text = "Idle";
                    }
                });
            });
        }

        private string GetNextAvailableName(string originalName, List<string> existingNames)
        {
            int maxLen = GetEsp32RootPath() == "/lfs" ? EspApi.MaxLittleFSFilenameLength : EspApi.MaxSDFilenameLength;
            return _transferService.GetNextAvailableName(originalName, existingNames, maxLen);
        }
        private void TabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // e.Source check is crucial to ignore SelectionChanged events from ListBoxes/ComboBoxes inside tabs
            if (e.Source is TabControl tc && tc.SelectedItem is TabItem ti)
            {
                if (ti == tabLittleFs)
                {
                    if (!string.IsNullOrEmpty(_esp32Ip))
                    {
                        // Fire and forget refreshes to keep UI responsive
                        _ = LoadEsp32Directory(_currentEsp32Path);
                        _ = LoadEsp32StorageInfo();
                    }
                }
                else if (ti == tabGallery)
                {
                    UpdateGalleryView();
                }
                else if (ti == tabPartitions)
                {
                    UpdatePartitionsProjectInfo();
                }
                else if (ti == tabInspectBuild)
                {
                    UpdateInspectBuildProjectInfo();
                }
                else if (ti == tabAutoPatch)
                {
                    // If no analysis has been run yet, show the overview
                    if (_currentRequirements == null || _currentRequirements.Count == 0)
                    {
                        ResetAutoPatchIntro();
                    }
                }
            }
        }

        private T? FindVisualChild<T>(DependencyObject? depObj) where T : DependencyObject
        {
            if (depObj == null) return null;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(depObj); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(depObj, i);
                if (child != null && child is T tChild) return tChild;
                T? childItem = FindVisualChild<T>(child);
                if (childItem != null) return childItem;
            }
            return null;
        }
    }
}
