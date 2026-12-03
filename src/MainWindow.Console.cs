using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Net.Http;
using System.Linq;
using ESP32_Wrangler.Constants;
using ESP32_Wrangler.Services;

namespace ESP32_Wrangler;

public partial class MainWindow
{
    private bool _isConsolePaused 
    { 
        get => _consoleService.IsPaused; 
        set => _consoleService.IsPaused = value; 
    }
    private bool _isFlashing 
    { 
        get => _consoleService.IsFlashing; 
        set => _consoleService.IsFlashing = value; 
    }

    private static readonly Regex PioDurationRegex = new(@"Took\s+([\d\.]+)\s+seconds", RegexOptions.Compiled);
    private static readonly Regex EsptoolProgressRegex = new(@"\((?<pct>\d+)\s*%\)", RegexOptions.Compiled);

    private const int MaxConsoleLines = 2500;
    private const int MaxConsoleChars = 1000000;
    private int _approxConsoleChars = 0;
    private Paragraph? _currentLineParagraph = null;
    private bool _realFlashStarted = false;

    private void InitializeConsole()
    {
        _consoleService.Initialize();
        ConsoleRTB.FontSize = _options.ConsoleZoom;
    }

    private void AppendToConsole(string text)
    {
        _consoleService.ProcessMessage(text, _esp32Ip);

        if (_isFlashing)
        {
            var match = EsptoolProgressRegex.Match(text);
            if (match.Success)
            {
                if (int.TryParse(match.Groups["pct"].Value, out int pct))
                {
                    if (pct < 100) _realFlashStarted = true;
                    if (_realFlashStarted)
                    {
                        TransferProgress.Value = pct;
                        TransferStatus.Text = $"USB Flashing: {pct}%";
                    }
                }
            }
        }
    }

    private void AppendSegmentsToConsole(List<LogSegment> segments)
    {
        foreach (var segment in segments)
        {
            _approxConsoleChars += segment.Text.Length;
            string content = segment.Text;
            int pos = 0;

            while (pos < content.Length)
            {
                if (_currentLineParagraph == null)
                {
                    _currentLineParagraph = new Paragraph { Margin = new Thickness(0) };
                    ConsoleRTB.Document.Blocks.Add(_currentLineParagraph);
                }

                int nextNewline = content.IndexOf('\n', pos);
                bool hasNewline = nextNewline != -1;
                int length = hasNewline ? (nextNewline - pos) : (content.Length - pos);

                if (length > 0)
                {
                    string textPart = content.Substring(pos, length);
                    Run r = new(textPart);

                    if (segment.ForegroundKey != null) r.SetResourceReference(TextElement.ForegroundProperty, segment.ForegroundKey);
                    else r.SetResourceReference(TextElement.ForegroundProperty, "ConsoleFg");

                    if (segment.BackgroundKey != null) r.SetResourceReference(TextElement.BackgroundProperty, segment.BackgroundKey);
                    if (segment.IsBold) r.FontWeight = FontWeights.ExtraBold;
                    if (segment.IsItalic) r.FontStyle = FontStyles.Oblique;
                    if (segment.FontSize.HasValue) r.FontSize = segment.FontSize.Value;

                    _currentLineParagraph.Inlines.Add(r);
                }

                if (hasNewline)
                {
                    _currentLineParagraph = null;
                    pos = nextNewline + 1;
                }
                else pos = content.Length;
            }
        }

        // Trimming and Auto-scroll logic remains same
        if (_approxConsoleChars > MaxConsoleChars || ConsoleRTB.Document.Blocks.Count > MaxConsoleLines)
        {
            int lineTarget = (int)(MaxConsoleLines * 0.8);
            int charTarget = (int)(MaxConsoleChars * 0.8);
            while (ConsoleRTB.Document.Blocks.Count > lineTarget || (_approxConsoleChars > charTarget && ConsoleRTB.Document.Blocks.Count > 0))
            {
                Block? first = ConsoleRTB.Document.Blocks.FirstBlock;
                if (first == null)
                {
                    _approxConsoleChars = 0;
                    break;
                }
                _approxConsoleChars -= new TextRange(first.ContentStart, first.ContentEnd).Text.Length;
                ConsoleRTB.Document.Blocks.Remove(first);
            }
        }

        if (ConsoleRTB.Document.Blocks.Count < 2 || ConsoleScroller.VerticalOffset + ConsoleScroller.ViewportHeight >= ConsoleScroller.ExtentHeight - 100)
            ConsoleScroller.ScrollToEnd();
    }

    private void ClearConsoleBtn_Click(object sender, RoutedEventArgs e)
    {
        ConsoleRTB.Document.Blocks.Clear();
        _currentLineParagraph = null;
        _approxConsoleChars = 0;
    }

    private void ConsoleRTB_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        // Direct key check is more bulletproof than ModifierKeys flags
        if (Keyboard.IsKeyDown(Key.LeftCtrl) || Keyboard.IsKeyDown(Key.RightCtrl))
        {
            // Zoom Logic
            double newSize = ConsoleRTB.FontSize + (e.Delta > 0 ? 2 : -2);
            if (newSize >= 8 && newSize <= 100)
            {
                ConsoleRTB.FontSize = newSize;
                _options.ConsoleZoom = newSize;
                _options.Save();
            }
            e.Handled = true;
        }
        else
        {
            // Explicitly scroll the ScrollViewer - slightly less sensitive
            ConsoleScroller.ScrollToVerticalOffset(ConsoleScroller.VerticalOffset - (e.Delta / 2.0));
            e.Handled = true;
        }
    }

    private void ConsoleRTB_MouseEnter(object sender, MouseEventArgs e)
    {
        ConsoleScroller.Focus();
    }

    private async void FlashUSBProjectBtn_Click(object sender, RoutedEventArgs e)
    {
        TransferProgress.Value = 0;
        ConsoleScroller.ScrollToEnd();
        if (_isConsolePaused)
        {
            StopBuild();
            return;
        }

        bool isCtrlPressed = Keyboard.IsKeyDown(Key.LeftCtrl) || Keyboard.IsKeyDown(Key.RightCtrl);
        bool isShiftPressed = Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift);

        if (isCtrlPressed)
        {
            if (_options.LastFlashMethod == "USB")
            {
                // No confirm, straight to USB flash
                string pioArgs = isShiftPressed ? "run -t nobuild -t upload" : "run --target upload";
                string action = isShiftPressed ? "Flashing (USB) [Build Skip]" : "Flashing (USB)";
                await RunPlatformIO(pioArgs, action);
                return;
            }
            else if (_options.LastFlashMethod == "WiFi")
            {
                string targetIp = _options.LastFlashWiFiIp;
                if (!string.IsNullOrEmpty(targetIp))
                {
                    // No confirm, straight to WiFi flash
                    if (_esp32Ip != targetIp)
                    {
                        IpComboBox.Text = targetIp;
                        await ConnectToIp(targetIp);
                    }
                    await RunPlatformIoAndUploadOta(targetIp, isShiftPressed);
                    return;
                }
            }
            // If we get here, either no settings saved or invalid, fall through to dialog
        }

        var currentIps = DiscoveredIps.Select(x =>
        {
            return x;
        }).ToList();
        if (currentIps.Count == 0)
        {
            currentIps = IpComboBox.Items.Cast<object>().Select(x =>
            {
                return x.ToString() ?? "";
            }).Where(s =>
            {
                return !string.IsNullOrEmpty(s);
            }).ToList();
        }

        var dialog = new UI.FlashDeployDialog(_esp32Ip, currentIps, _options.LastFlashMethod, _options.LastFlashWiFiIp);
        dialog.Owner = this;
        if (dialog.ShowDialog() == true)
        {
            // Remember selection
            _options.LastFlashMethod = dialog.SelectedMethod.ToString();
            if (dialog.SelectedMethod == UI.FlashDeployDialog.FlashMethod.WiFi)
            {
                _options.LastFlashWiFiIp = dialog.SelectedIp ?? "";
            }
            _options.Save();

            if (dialog.SelectedMethod == UI.FlashDeployDialog.FlashMethod.USB)
            {
                string usbMsg = isShiftPressed
                    ? "You are about to flash the existing firmware over USB (Build Skipped). Proceed?"
                    : "You are about to compile and flash the firmware over USB. Proceed?";

                if (ModernMessageBox.ShowConfirm(this, usbMsg, "Confirm USB Flash"))
                {
                    string pioArgs = isShiftPressed ? "run -t nobuild -t upload" : "run --target upload";
                    if (dialog.ShouldFlashPartitions)
                    {
                        pioArgs += " -t uploadfs";
                    }
                    string action = isShiftPressed ? "Flashing (USB) [Build Skip]" : "Flashing (USB)";
                    await RunPlatformIO(pioArgs, action);
                }
            }
            else if (dialog.SelectedMethod == UI.FlashDeployDialog.FlashMethod.WiFi)
            {
                string targetIp = dialog.SelectedIp ?? _esp32Ip;
                if (string.IsNullOrEmpty(targetIp))
                {
                    return; // Action cancelled implicitly
                }

                if (_esp32Ip != targetIp)
                {
                    IpComboBox.Text = targetIp;
                    await ConnectToIp(targetIp);
                }

                string wifiMsg = isShiftPressed
                    ? $"You are about to flash the existing firmware over Wi-Fi (OTA) to {targetIp} (Build Skipped).\n\nProceed?"
                    : $"You are about to compile and flash the firmware over Wi-Fi (OTA) to {targetIp}.\n\nProceed?";

                if (ModernMessageBox.ShowConfirm(this, wifiMsg, "Confirm Wi-Fi Flash"))
                {
                    await RunPlatformIoAndUploadOta(targetIp, isShiftPressed);
                }
            }
        }
    }

    private async Task RunPlatformIoAndUploadOta(string targetIp, bool skipBuild = false)
    {
        if (skipBuild)
        {
            AppendToConsole($"\x1b[96;1m[SYSTEM] Skipping OTA compilation for {targetIp} (Shift held)...\x1b[0m\n");
        }
        else
        {
            AppendToConsole($"\x1b[96;1m[SYSTEM] Starting OTA compilation for {targetIp}...\x1b[0m\n");

            bool buildSuccess = await RunPlatformIO("run", "Compiling for OTA");

            if (!buildSuccess)
            {
                AppendToConsole($"\x1b[31;1m[ERROR] OTA Build Failed. Check compiler output.\x1b[0m\n");
                return;
            }
        }

        // --- 2. Locate Firmware Binary ---
        string buildDir = Path.Combine(_builderProjectPath, ".pio", "build");
        if (!Directory.Exists(buildDir))
        {
            AppendToConsole($"\x1b[31;1m[ERROR] Could not find .pio/build directory. Ensure the project compiles successfully.\x1b[0m\n");
            return;
        }

        string? firmwarePath = Directory.GetFiles(buildDir, "firmware.bin", SearchOption.AllDirectories).FirstOrDefault();
        if (firmwarePath == null)
        {
            AppendToConsole($"\x1b[31;1m[ERROR] Could not find firmware.bin in the build output.\x1b[0m\n");
            return;
        }

        // --- 3. Run the HTTP Upload ---
        await UploadFirmwareOtaAsync(firmwarePath, targetIp);
    }

    private async Task UploadFirmwareOtaAsync(string firmwarePath, string targetIp)
    {
        try
        {
            this.Cursor = Cursors.Wait;
            _isFlashing = true;
            
            bool success = await _deploymentService.UploadFirmwareOtaAsync(firmwarePath, targetIp);

            if (success)
            {
                ModernMessageBox.Show(this, "Firmware update completed successfully over Wi-Fi! Your ESP32 has been updated.", "OTA Success");
                Disconnect(isManual: true, clearList: false);
                _ = RebootAndReconnectToBoardAsync(targetIp);
            }
            else
            {
                ModernMessageBox.Show(this, "OTA Update failed. Check console for details.", "Firmware update failed", ModernMessageBox.IconType.Error);
            }
        }
        catch (Exception ex)
        {
            ModernMessageBox.Show(this, "OTA Update Error: " + ex.Message, "Firmware update failed", ModernMessageBox.IconType.Error);
        }
        finally
        {
            _isFlashing = false;
            this.Cursor = null;
        }
    }

    private async void BuildProjectBtn_Click(object sender, RoutedEventArgs e)
    {
        TransferProgress.Value = 0;
        ConsoleScroller.ScrollToEnd();
        if (_isConsolePaused)
        {
            StopBuild();
            return;
        }
        await RunPlatformIO("run", "Compiling");
    }

    private async void CleanProjectBtn_Click(object sender, RoutedEventArgs e)
    {
        TransferProgress.Value = 0;
        ConsoleScroller.ScrollToEnd();
        if (_isConsolePaused)
        {
            StopBuild();
            return;
        }
        await RunPlatformIO("run --target clean", "Cleaning");
    }

    private void BrowseConsoleProjectBtn_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Select PlatformIO Project Root"
        };

        if (!string.IsNullOrEmpty(_options.userSelProjectPath) && Directory.Exists(_options.userSelProjectPath))
        {
            dialog.InitialDirectory = _options.userSelProjectPath;
            dialog.FolderName = _options.userSelProjectPath;
        }

        if (dialog.ShowDialog() == true)
        {
            LoadProjectIntoBuilder(dialog.FolderName);
        }
    }



    private async Task<bool> RunPlatformIO(string arguments, string actionName)
    {
        string projectPath = _builderProjectPath;

        if (string.IsNullOrEmpty(projectPath) || !File.Exists(Path.Combine(projectPath, "platformio.ini")))
        {
            AppendToConsole($"\x1b[31;1m[ERROR] No PlatformIO project selected in the Builder tab.\x1b[0m\n");
            AppendToConsole($"[INFO] Please go to 'Bundle Builder' and select your project root first.\n");
            return false;
        }

        _isFlashing = actionName.Contains("Flashing");

        if (_isFlashing)
        {
            BuildProjectBtn.IsEnabled = false;
            FlashUSBProjectBtn.IsEnabled = false;
            CleanProjectBtn.IsEnabled = false;
        }
        else
        {
            BuildProjectBtn.IsEnabled = true;
            if (actionName == "Compiling")
            {
                BuildProjectBtn.Content = "⛔ Stop Compile";
            }
            FlashUSBProjectBtn.IsEnabled = false;
            CleanProjectBtn.IsEnabled = false;
        }

        _isConsolePaused = true;
        TransferProgress.Value = 0;
        TransferProgress.Maximum = 100;
        _realFlashStarted = false;

        // --- PRETTY BOXED BANNER ---
        _consoleService.PrintBanner($"{actionName.ToUpper()} STARTED", $"PROJECT: {projectPath}");

        bool success = await _buildService.RunPlatformIOAsync(projectPath, arguments, actionName);

        if (!success)
        {
            try
            {
                string logContent = _buildService.GetLastBuildLog();
                if (!string.IsNullOrEmpty(logContent))
                {
                    var lines = logContent.Split('\n')
                                         .Where(l => !string.IsNullOrWhiteSpace(l))
                                         .Take(1000)
                                         .ToList();

                    string clipText = string.Join("\n", lines);
                    Clipboard.SetText(clipText);
                    SetStatusTemporarily($"Build Failed! (First {lines.Count} lines copied to clipboard)");
                }
            }
            catch { }
        }

        return success;
    }

    private void StopBuild(bool force = false)
    {
        if (_isFlashing && !force) return;
        _buildService.StopBuild();
        ResetUiAfterBuild();
    }

    private void ResetUiAfterBuild()
    {
        Dispatcher.Invoke(() =>
        {
            Mouse.OverrideCursor = null;
            this.Cursor = null;
            _isConsolePaused = false;
            _isFlashing = false;

            BuildProjectBtn.IsEnabled = true;
            BuildProjectBtn.Content = "🔨 Compile";
            FlashUSBProjectBtn.IsEnabled = true;
            CleanProjectBtn.IsEnabled = true;

            TransferProgress.Value = 0;
        });
    }
}
