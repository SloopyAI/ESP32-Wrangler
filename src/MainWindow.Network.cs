using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using ESP32_Wrangler.Models;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ESP32_Wrangler.Constants;
using ESP32_Wrangler.Services;

namespace ESP32_Wrangler
{
    public partial class MainWindow
    {
        private const string TARGET_PORT = EspApi.DefaultPort;
        private bool _isUpdatingIpList = false;

        private async Task SyncClockWithEsp32(string baseUrl)
        {
            try
            {
                Dispatcher.Invoke(() => AppendToConsole($"[YEL][SYSTEM] PC attempting to send time sync to {baseUrl}/api/time...[/]\n"));
                
                DateTimeOffset now = DateTimeOffset.Now;
                long currentUnixTime = now.ToUnixTimeSeconds(); // Strict UTC
                int tzOffset = (int)now.Offset.TotalSeconds;
                
                var response = await _http.GetAsync($"{baseUrl}/api/time?t={currentUnixTime}&tz={tzOffset}");
                if (!response.IsSuccessStatusCode)
                {
                    Dispatcher.Invoke(() => AppendToConsole($"[YEL][ERR] Clock Sync HTTP Error: {response.StatusCode}[/]\n"));
                }
            }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() => AppendToConsole($"[YEL][ERR] Clock Sync Exception: {ex.Message}[/]\n"));
            }
        }

        private async Task ConnectToIp(string ip)
        {
            string tsStart = DateTime.Now.ToString("HH:mm:ss.fff");
            System.Diagnostics.Debug.WriteLine($"[{tsStart}] [CONNECT] Starting connection to {ip}...");
            Dispatcher.Invoke(() => AppendToConsole($"[YEL][{tsStart}] [CONNECT] Starting connection sequence to {ip}...[/]\n"));

            // Start Console Stream immediately so we don't miss boot logs
            InitializeConsole();

            _esp32Ip = ip;
            HideRssiGauge();
            StatusCircle.Fill = Brushes.Orange;
            SetStatusText("Connecting: " + ip);
            try
            {
                _esp32BackStack.Clear();

                // 1. Sync clock immediately (lightweight, doesn't rely on SD card)
                string baseUrl = $"http://{ip}{TARGET_PORT}";
                await SyncClockWithEsp32(baseUrl);
                System.Diagnostics.Debug.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] [CONNECT] Clock sync complete for {ip}");

                // 2. Mark connected immediately upon clock sync / ping confirmation
                StatusCircle.Fill = Brushes.LimeGreen;
                SetStatusText("Connected: " + ip);
                _lastSuccessfulIp = ip;
                if (!DiscoveredIps.Contains(ip)) DiscoveredIps.Add(ip);
                _manualDisconnect = false;
                ReconnectBtn.Content = "Disconnect";
                ReconnectBtn.Style = (Style)Application.Current.Resources["ConnectSuccessButton"];

                string tsDone = DateTime.Now.ToString("HH:mm:ss.fff");
                System.Diagnostics.Debug.WriteLine($"[{tsDone}] [CONNECT] Connected to {ip} (loading file tree in background)");
                Dispatcher.Invoke(() => AppendToConsole($"[YEL][{tsDone}] [CONNECT] Connected to {ip}[/]\n"));

                // 3. Load directory list in background on UI context (LoadEsp32Directory automatically calls LoadEsp32StorageInfo when done)
                _ = LoadEsp32Directory(GetEsp32RootPath());
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] [CONNECT] Connection failed for {ip}: {ex.Message}");
                OnDeviceLost();
            }
        }

        private void OnDeviceFound(string ip)
        {
            if (string.IsNullOrEmpty(ip) || ip.StartsWith("127.")) return;
            Dispatcher.InvokeAsync(() =>
            {
                if (!DiscoveredIps.Contains(ip))
                {
                    _isUpdatingIpList = true;
                    DiscoveredIps.Add(ip);
                    _isUpdatingIpList = false;
                }
            });
        }

        private void OnScanCompleted(List<string> activeIps)
        {
            Dispatcher.InvokeAsync(async () =>
            {
                _isUpdatingIpList = true;
                try
                {
                    // 1. Sync DiscoveredIps (remove offline, add newly found)
                    var toRemove = DiscoveredIps.Where(ip => !activeIps.Contains(ip)).ToList();
                    foreach (var ip in toRemove) DiscoveredIps.Remove(ip);

                    foreach (var ip in activeIps)
                    {
                        if (!DiscoveredIps.Contains(ip)) DiscoveredIps.Add(ip);
                    }

                    // 2. Handle Smart Single / Multi Auto-Connect
                    if (string.IsNullOrEmpty(_esp32Ip) && !_manualDisconnect && !_isConsolePaused && !_isBusyWithTransfer)
                    {
                        if (activeIps.Count == 1)
                        {
                            // Exactly 1 board online -> Instant Auto Connect
                            string singleIp = activeIps[0];
                            IpComboBox.Text = singleIp;
                            await ConnectToIp(singleIp);
                        }
                        else if (activeIps.Count >= 2)
                        {
                            // Multiple boards online -> Keep dropdown unselected so picking any item fires SelectionChanged
                            IpComboBox.SelectedIndex = -1;
                            IpComboBox.Text = "Select ESP IP";

                            StatusCircle.Fill = Brushes.Orange;
                            SetStatusText($"Multiple ESP32s found ({activeIps.Count}) - Select in dropdown");
                        }
                        else if (activeIps.Count == 0)
                        {
                            StatusCircle.Fill = Brushes.Orange;
                            SetStatusText("No ESP32 boards found");
                        }
                    }
                }
                finally
                {
                    _isUpdatingIpList = false;
                }
            });
        }

        private async void Connect_Click(object? sender, RoutedEventArgs? e)
        {
            string ip = IpComboBox.Text?.Trim() ?? "";
            if (string.IsNullOrEmpty(ip)) return;
            _esp32Ip = ip;
            if (!DiscoveredIps.Contains(ip)) DiscoveredIps.Add(ip);
            await ConnectToIp(ip);
        }

        private void Disconnect(bool isManual = true, bool clearList = true)
        {
            Dispatcher.Invoke(() =>
            {
                Mouse.OverrideCursor = null;
                // --- SET MANUAL FLAG FIRST ---
                // We do this before clearing _esp32Ip to ensure background discovery tasks
                // that might be "in-flight" respect the user's intent to stay disconnected.
                _manualDisconnect = isManual;
                if (isManual) _rebootCts?.Cancel();

                StatusCircle.Fill = Brushes.Orange;
                SetStatusText("Disconnected (Select Board)");
                
                // --- CONSOLE & IP RESET ---
                if (isManual) _consoleService.ReconnectingIp = "";
                _consoleService.Stop();
                _esp32Ip = "";
                HideRssiGauge();
                _connectionService.CurrentChipInfo = null;
                _lastLoggedChipId = "";
                UpdatePartitionsBoardInfo();

                if (!isManual) _discoveryService.Wakeup();

                // --- IP LIST RESET (Fixes "ghost" connection confusion) ---
                if (clearList) DiscoveredIps.Clear();

                _esp32Items.Clear();
                _discoveryService.Reset();
                IpComboBox.Text = "";
                IpComboBox.SelectedIndex = -1;
                StorageProgress.Value = 0;
                StorageInfoText.Text = "No Board connected";
                SetStatusTemporarily(isManual ? "Disconnected by User" : "Idle (Rebooting...)");
                ReconnectBtn.Content = "Connect";
                ReconnectBtn.Style = (Style)Application.Current.Resources["DangerButton"];
            });
        }

        private CancellationTokenSource? _rebootCts;

        private async void RescanBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusyWithTransfer) return;

            _rebootCts?.Cancel();
            _manualDisconnect = false;
            RescanBtn.IsEnabled = false;
            StatusCircle.Fill = Brushes.Orange;
            SetStatusText("Scanning (mDNS)...");
            TransferStatus.Text = "Scanning network via mDNS...";
            
            // Reset connection state cleanly before scanning
            _isUpdatingIpList = true;
            try
            {
                DiscoveredIps.Clear();
            }
            finally
            {
                _isUpdatingIpList = false;
            }
            _consoleService.Stop();
            _esp32Ip = "";
            HideRssiGauge();

            try
            {
                var rawMdnsIps = await _discoveryService.PerformMdnsQueryScanAsync(800);
                var verifiedIps = new List<string>();

                var verifyTasks = rawMdnsIps.Select(async ip =>
                {
                    string? ok = await _discoveryService.VerifyDeviceSilently(ip, 800);
                    if (ok != null)
                    {
                        lock (verifiedIps) verifiedIps.Add(ok);
                    }
                });
                await Task.WhenAll(verifyTasks);

                // Clean purge: Remove all loopback addresses during manual re-scan
                verifiedIps.RemoveAll(ip => ip.StartsWith("127.") || ip == "localhost");

                OnScanCompleted(verifiedIps);

                SetStatusTemporarily($"mDNS Scan Complete: {verifiedIps.Count} board(s) found", 3000);
            }
            catch (Exception ex)
            {
                TransferStatus.Text = "Scan Error: " + ex.Message;
                await Task.Delay(2000);
            }
            finally
            {
                RescanBtn.IsEnabled = true;
                TransferStatus.Text = "Idle";
            }
        }

        private async Task RebootAndReconnectToBoardAsync(string rawTargetIp)
        {
            if (string.IsNullOrWhiteSpace(rawTargetIp)) return;

            string targetIp = rawTargetIp.Replace("http://", "").Split(':')[0].Trim();
            if (string.IsNullOrEmpty(targetIp)) return;

            _rebootCts?.Cancel();
            _rebootCts = new CancellationTokenSource();
            var token = _rebootCts.Token;

            // Keep UDP listener open for targetIp during the reboot/ping window so the 64KB boot arena dump is never missed
            _consoleService.ReconnectingIp = targetIp;
            InitializeConsole();

            AppendToConsole($"[YEL][RESTART] Rebooting... Targeted reconnection window active for {targetIp} (5s timeout).[/]\n");
            SetStatusText($"Rebooting... Waiting for {targetIp}");
            TransferStatus.Text = $"Rebooting... Waiting for {targetIp}";

            try
            {
                // 1. Grace period: Wait 1.0s for board to begin hardware reboot and close socket
                await Task.Delay(1000, token);

                // 2. Poll target IP every 500ms for up to 5.0s (10 attempts)
                int maxAttempts = 10;
                for (int attempt = 1; attempt <= maxAttempts; attempt++)
                {
                    if (token.IsCancellationRequested || (_manualDisconnect == false && !string.IsNullOrEmpty(_esp32Ip)))
                    {
                        return;
                    }

                    TransferStatus.Text = $"Rebooting... Pinging {targetIp} ({attempt}/{maxAttempts})";
                    string? verifiedIp = await _discoveryService.VerifyDeviceSilently(targetIp, 400);

                    if (verifiedIp != null && !token.IsCancellationRequested)
                    {
                        string ts = DateTime.Now.ToString("HH:mm:ss.fff");
                        AppendToConsole($"[YEL][{ts}] [RESTART] Board at {verifiedIp} is back online! Reconnecting session...[/]\n");
                        SetStatusTemporarily($"Reconnected to {verifiedIp} after reboot!");
                        _manualDisconnect = false;
                        await ConnectToIp(verifiedIp);
                        return;
                    }

                    await Task.Delay(500, token);
                }

                // 3. Fallback on 5s timeout: Resume general auto-discovery
                if (!token.IsCancellationRequested)
                {
                    AppendToConsole($"[YEL][RESTART] Board at {targetIp} did not respond within 5s. Resuming general mDNS discovery...[/]\n");
                    SetStatusText("Idle (Reboot timeout)");
                    TransferStatus.Text = "Idle";
                    _manualDisconnect = false;
                    _discoveryService.Wakeup();
                }
            }
            catch (TaskCanceledException)
            {
                // Reboot loop cancelled by user navigation
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[RESTART] Reboot reconnection exception: {ex.Message}");
            }
            finally
            {
                _consoleService.ReconnectingIp = "";
            }
        }

        private async void RebootBtn_Click(object sender, RoutedEventArgs e)
        {
            string rawIp = _connectionService.ActiveIp;
            string baseUrl = _connectionService.GetBaseUrl();
            if (string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(rawIp))
            {
                ModernMessageBox.Show(this, "Please connect to an ESP32 board before attempting to reboot.", "Board not connected ?", ModernMessageBox.IconType.Error);
                return;
            }
            if (ModernMessageBox.ShowConfirm(this, "Are you sure you want to REBOOT the ESP32?", "Confirm Reboot"))
            {
                string ts = DateTime.Now.ToString("HH:mm:ss.fff");
                System.Diagnostics.Debug.WriteLine($"[{ts}] [RESTART] Reboot button confirmed. Sending reboot command to {baseUrl}{EspApi.Reboot}");
                AppendToConsole($"[YEL][{ts}] [RESTART] Reboot button pressed. Triggering software reboot...[/]\n");
                try
                {
                    // Disconnect manually to set _manualDisconnect = true and suppress general auto-discovery
                    Disconnect(isManual: true, clearList: false);
                    
                    // Dispatch /api/reboot GET request quietly (swallowing expected socket reset exceptions)
                    try
                    {
                        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
                        {
                            await _http.GetAsync($"{baseUrl}{EspApi.Reboot}", cts.Token);
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] [RESTART] Expected reboot HTTP dispatch result: {ex.Message}");
                    }

                    // Start targeted reconnection loop
                    _ = RebootAndReconnectToBoardAsync(rawIp);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] [RESTART] Reboot exception: {ex.Message}");
                }
            }
        }

        private void IpComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingIpList) return;

            if (e.AddedItems.Count > 0 && e.AddedItems[0] is string ip)
            {
                // If we are currently connected to a different IP, shut down the old session first
                if (!string.IsNullOrEmpty(_esp32Ip) && _esp32Ip != ip)
                {
                    Disconnect(isManual: true, clearList: false);
                }

                IpComboBox.Text = ip;
                _esp32Ip = ip;
                _ = ConnectToIp(_esp32Ip);
            }
            else if (string.IsNullOrEmpty(IpComboBox.Text))
            {
                _esp32Ip = "";
                HideRssiGauge();
                _esp32Items.Clear();
                StatusCircle.Fill = Brushes.Orange;
                SetStatusText("Select Board from list");
                StorageProgress.Value = 0;
                StorageInfoText.Text = "No Board connected";
            }
        }

        private void IpComboBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) Connect_Click(null, null);
        }

        private void OnDeviceLost()
        {
            // --- CRITICAL: Never disconnect if we are busy flashing or transferring files ---
            if (_isConsolePaused || _isBusyWithTransfer) return;

            Dispatcher.Invoke(() =>
            {
                if (StatusCircle.Fill == Brushes.LimeGreen || StatusCircle.Fill == Brushes.Orange)
                {
                    string deadIp = _esp32Ip;
                    Disconnect(isManual: false, clearList: true);
                    _manualDisconnect = false;
                    StatusCircle.Fill = Brushes.Red;
                    SetStatusText("Hardware Lost (Retrying Search...)");
                    // deadIp already cleared by Disconnect(clearList: true), but we can be explicit if needed
                    ReconnectBtn.Content = "Connect";
                    ReconnectBtn.Style = (Style)Application.Current.Resources["DangerButton"];
                }
            });
        }

        private void OnDeviceRestored(string ip)
        {
            Dispatcher.Invoke(() =>
            {
                // CRITICAL: Never auto-restore if the user explicitly clicked "Disconnect"
                if (_manualDisconnect) return;

                bool wasLost = (StatusCircle.Fill == Brushes.Red || StatusCircle.Fill == Brushes.Orange);
                
                StatusCircle.Fill = Brushes.LimeGreen;
                SetStatusText("Connected: " + ip);
                _esp32Ip = ip;
                
                // Sync UI elements
                IpComboBox.Text = ip;
                ReconnectBtn.Content = "Disconnect";
                ReconnectBtn.Style = (Style)Application.Current.Resources["ConnectSuccessButton"];

                if (TransferStatus.Text.Contains("Disconnected") || TransferStatus.Text.Contains("Rebooting")) 
                    TransferStatus.Text = "Idle";

                // --- AUTO-REFRESH ON RE-CONNECT ---
                if (wasLost)
                {
                    // Always refresh the global storage info (bottom bar)
                    _ = LoadEsp32StorageInfo();

                    // Only refresh the file list if we are actually looking at the LittleFS tab
                    if (MainTabControl.SelectedItem == tabLittleFs)
                    {
                        _ = LoadEsp32Directory(_currentEsp32Path);
                    }
                }
            });
        }

        private void InitializeDiscoverySubscriptions()
        {
            _discoveryService.OnDeviceFound += OnDeviceFound;
            _discoveryService.OnScanCompleted += OnScanCompleted;
            _discoveryService.OnDeviceLost += OnDeviceLost;
            _discoveryService.OnDeviceRestored += OnDeviceRestored;
            
            _discoveryService.OnScanTimeout += () => UpdateDiscoveryUI("No ESP32 boards found");
            
            _discoveryService.OnSecurityStateChanged += (locked) => Dispatcher.InvokeAsync(() => IsSecurityRequired = locked);
            _discoveryService.OnSDStateChanged += HandleSDStateChanged;
            _discoveryService.OnRssiChanged += HandleRssiChanged;
        }

        private void HideRssiGauge()
        {
            if (RssiPanel == null || RssiFillRect == null || RssiValueText == null || RssiToolTipText == null) return;
            RssiPanel.Visibility = Visibility.Collapsed;
            RssiToolTipText.Text = "";
            RssiFillRect.Height = 0.0;
            RssiValueText.Text = "";
        }

        private static Color InterpolateRssiColor(double t)
        {
            // Red (235, 50, 50) -> Yellow (255, 215, 0) -> Green (40, 220, 80)
            byte r, g, b;
            if (t < 0.5)
            {
                double u = t * 2.0;
                r = (byte)Math.Round(235 + (255 - 235) * u);
                g = (byte)Math.Round(50 + (215 - 50) * u);
                b = (byte)Math.Round(50 + (0 - 50) * u);
            }
            else
            {
                double u = (t - 0.5) * 2.0;
                r = (byte)Math.Round(255 + (40 - 255) * u);
                g = (byte)Math.Round(215 + (220 - 215) * u);
                b = (byte)Math.Round(0 + (80 - 0) * u);
            }
            return Color.FromRgb(r, g, b);
        }

        private void HandleRssiChanged(string host, int? rssi)
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (_manualDisconnect ||
                    string.IsNullOrEmpty(_esp32Ip) ||
                    !string.Equals(host, _esp32Ip, StringComparison.OrdinalIgnoreCase) ||
                    !rssi.HasValue ||
                    rssi.Value >= 0)
                {
                    HideRssiGauge();
                    return;
                }

                // Industry-standard Wi-Fi meter bounds: -90 dBm (0%) to -50 dBm (100%)
                const double barInnerHeight = 24.0;
                const double minRssi = -90.0;
                const double maxRssi = -50.0;

                double t = Math.Clamp((rssi.Value - minRssi) / (maxRssi - minRssi), 0.0, 1.0);
                double fillHeight = Math.Max(2.0, Math.Round(barInnerHeight * t));

                var brush = new SolidColorBrush(InterpolateRssiColor(t));
                brush.Freeze();

                RssiFillRect.Height = fillHeight;
                RssiFillRect.Fill = brush;
                RssiValueText.Text = $"{rssi.Value} dB";
                RssiToolTipText.Text = rssi.Value >= -64
                    ? "Good connection"
                    : rssi.Value >= -77
                        ? "Fair connection"
                        : "Poor connection";
                RssiPanel.Visibility = Visibility.Visible;
            });
        }

        private void UpdateDiscoveryUI(string statusMsg, bool updateTransferStatus = false)
        {
            Dispatcher.InvokeAsync(() => {
                if (updateTransferStatus) TransferStatus.Text = statusMsg; 
                
                if (string.IsNullOrEmpty(_esp32Ip)) {
                    StatusCircle.Fill = Brushes.Orange;
                    SetStatusText(statusMsg);
                }
            });
        }

        private void HandleSDStateChanged(bool hasSD)
        {
            Dispatcher.InvokeAsync(() => {
                IsSDAvailable = hasSD;
                if (!hasSD && Esp32FsComboBox?.SelectedIndex == 1)
                {
                    Esp32FsComboBox.SelectedIndex = 0; // Fallback to LittleFS
                }
            });
        }

        private async Task<string> GetBoardErrorMessage(HttpResponseMessage response, string actionName, long offset = -1)
        {
            return await NetworkErrorHelper.GetBoardErrorMessageAsync(response, actionName, offset);
        }
    }
}
