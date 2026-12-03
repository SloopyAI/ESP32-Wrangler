using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;

namespace ESP32_Wrangler
{
    public partial class NetworkSelector : Window
    {
        public string SelectedTarget { get; private set; } = "192.168.56.1";

        public NetworkSelector()
        {
            InitializeComponent();
            PopulateInterfaces();
        }

        private void PopulateInterfaces()
        {
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                var props = ni.GetIPProperties();
                var ipv4 = props.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);

                if (ipv4 != null)
                {
                    string ip = ipv4.Address.ToString();
                    string desc = $"{ni.Name} ({ip})";
                    
                    // Logic: If it's the VirtualBox/Simulator subnet, suggest the simulator IP
                    string target = ip.StartsWith("192.168.56") ? "192.168.56.1" : "esp32-mover.local";

                    RadioButton rb = new RadioButton
                    {
                        Content = desc,
                        Tag = target,
                        FontSize = 16,
                        FontWeight = FontWeights.Medium,
                        Foreground = System.Windows.Media.Brushes.Black,
                        Margin = new Thickness(0, 5, 0, 10),
                        IsChecked = (target == "192.168.56.1") // Default to simulator if found
                    };
                    InterfaceList.Children.Add(rb);
                }
            }

            // Fallback if no interfaces found
            if (InterfaceList.Children.Count == 0)
            {
                InterfaceList.Children.Add(new TextBlock { Text = "No active network interfaces found.", Foreground = System.Windows.Media.Brushes.Red });
            }
        }

        private void Connect_Click(object sender, RoutedEventArgs e)
        {
            foreach (var child in InterfaceList.Children)
            {
                if (child is RadioButton rb && rb.IsChecked == true)
                {
                    SelectedTarget = rb.Tag?.ToString() ?? "192.168.56.1";
                    break;
                }
            }

            var main = new MainWindow();
            main.IpComboBox.Text = SelectedTarget;
            main.Show();
            this.Close();
        }

        private void Exit_Click(object sender, RoutedEventArgs e)
        {
            Application.Current.Shutdown();
        }

        private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                Application.Current.Shutdown();
            }
        }
    }
}
