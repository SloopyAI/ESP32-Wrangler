using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace ESP32_Wrangler.UI
{
    public partial class FlashDeployDialog : Window
    {
        public enum FlashMethod
        {
            WiFi,
            USB
        }

        public FlashMethod SelectedMethod { get; private set; }
        public string? SelectedIp { get; private set; }
        public bool ShouldFlashPartitions { get; private set; }
        private bool _isConnectedInitially = false;
        private const string IP_PLACEHOLDER = "Pick an IP Addr";

        public FlashDeployDialog(string currentConnectedIp, IEnumerable<string> discoveredIps, string lastMethod = "USB", string lastIp = "")
        {
            InitializeComponent();
            
            _isConnectedInitially = !string.IsNullOrEmpty(currentConnectedIp);
            
            if (_isConnectedInitially)
            {
                PanelWiFiConnected.Visibility = Visibility.Visible;
                PanelWiFiDisconnected.Visibility = Visibility.Collapsed;
                TxtConnectedIp.Text = $"Already connected to board:\nReady for Flashing at {currentConnectedIp}";
                SelectedIp = currentConnectedIp;
                BtnProceed.IsEnabled = true;
            }
            else
            {
                PanelWiFiConnected.Visibility = Visibility.Collapsed;
                PanelWiFiDisconnected.Visibility = Visibility.Visible;
                
                var ips = discoveredIps.Where(ip => !string.IsNullOrEmpty(ip)).Distinct().ToList();
                ips.Insert(0, IP_PLACEHOLDER);

                CmbDiscoveredBoards.ItemsSource = ips;
                
                // Try to pre-select last IP if it exists in the list
                int foundIdx = -1;
                if (!string.IsNullOrEmpty(lastIp))
                {
                    foundIdx = ips.IndexOf(lastIp);
                }

                if (foundIdx != -1)
                    CmbDiscoveredBoards.SelectedIndex = foundIdx;
                else
                    CmbDiscoveredBoards.SelectedIndex = 0;

                UpdateProceedButtonState();
            }

            // Apply last method memory
            if (lastMethod == "USB")
                RadioUSB.IsChecked = true;
            else
                RadioWiFi.IsChecked = true;
        }

        private void RadioMethod_Checked(object sender, RoutedEventArgs e)
        {
            UpdateProceedButtonState();
        }

        private void CmbDiscoveredBoards_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateProceedButtonState();
        }

        private void UpdateProceedButtonState()
        {
            if (BtnProceed == null) return; // if called during init

            if (RadioWiFi.IsChecked == true)
            {
                if (_isConnectedInitially)
                {
                    BtnProceed.IsEnabled = true;
                }
                else
                {
                    string? sel = CmbDiscoveredBoards.SelectedItem as string;
                    BtnProceed.IsEnabled = !string.IsNullOrEmpty(sel) && sel != IP_PLACEHOLDER;
                }
            }
            else if (RadioUSB.IsChecked == true)
            {
                BtnProceed.IsEnabled = true;
            }
        }

        private void ChkFlashPartitions_Click(object sender, RoutedEventArgs e)
        {
            RadioUSB.IsChecked = true;
            UpdateProceedButtonState();
        }

        private void Proceed_Click(object sender, RoutedEventArgs e)
        {
            if (RadioWiFi.IsChecked == true)
            {
                SelectedMethod = FlashMethod.WiFi;
                ShouldFlashPartitions = false;
                if (!_isConnectedInitially)
                {
                    string? sel = CmbDiscoveredBoards.SelectedItem as string;
                    if (sel == IP_PLACEHOLDER || string.IsNullOrEmpty(sel)) return;
                    SelectedIp = sel;
                }
            }
            else
            {
                SelectedMethod = FlashMethod.USB;
                ShouldFlashPartitions = ChkFlashPartitions.IsChecked == true;
                SelectedIp = null;
            }

            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                DialogResult = false;
                Close();
            }
        }
    }
}
