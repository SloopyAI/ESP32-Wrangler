using System.Collections.Generic;
using System.Windows;
using ESP32_Wrangler.Models;

namespace ESP32_Wrangler.UI
{
    public partial class SecurityAuditWindow : Window
    {
        public List<SecurityHit> Hits { get; private set; }

        public SecurityAuditWindow(List<SecurityHit> hits)
        {
            InitializeComponent();
            Hits = hits;
            HitsList.ItemsSource = Hits;
        }

        private void CancelBtn_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void ApplyBtn_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
            Close();
        }
    }
}