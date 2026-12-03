using System.Windows;

namespace ESP32_Wrangler.UI
{
    public partial class AiPasteWindow : Window
    {
        public bool IsConfirmed { get; private set; } = false;

        public AiPasteWindow()
        {
            InitializeComponent();
        }

        private void OkBtn_Click(object sender, RoutedEventArgs e)
        {
            IsConfirmed = true;
            this.DialogResult = true;
            this.Close();
        }

        private void CancelBtn_Click(object sender, RoutedEventArgs e)
        {
            IsConfirmed = false;
            this.DialogResult = false;
            this.Close();
        }
    }
}
