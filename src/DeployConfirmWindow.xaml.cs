using System.Windows;
using System.Windows.Media;
using ESP32_Wrangler.Services;

namespace ESP32_Wrangler
{
    public partial class DeployConfirmWindow : Window
    {
        public bool Result { get; private set; } = false;

        public static bool Show(Window owner, string title, string message, long bundleSize = 0, long boardFreeSpace = 0, string note = "")
        {
            var window = new DeployConfirmWindow(title, message, bundleSize, boardFreeSpace, note) { Owner = owner };
            window.ShowDialog();
            return window.Result;
        }

        public DeployConfirmWindow(string title, string message, long bundleSize = 0, long boardFreeSpace = 0, string note = "")
        {
            InitializeComponent();
            HeaderText.Text = title;
            MessageText.Text = message;

            if (!string.IsNullOrWhiteSpace(note))
            {
                NoteText.Text = note;
                NoteBorder.Visibility = Visibility.Visible;
            }

            if (bundleSize > 0 || boardFreeSpace > 0)
            {
                StorageInfoBorder.Visibility = Visibility.Visible;
                BundleSizeText.Text = ShellService.FormatSize(bundleSize);
                BoardSpaceText.Text = ShellService.FormatSize(boardFreeSpace);

                if (bundleSize > boardFreeSpace)
                {
                    var dangerBrush = (Brush)Application.Current.FindResource("DangerBrush");
                    AlertIcon.Fill = dangerBrush;
                    ErrorText.Visibility = Visibility.Visible;
                    ErrorText.Text = "NOT ENOUGH SPACE TO FLASH ALL DATA FILES!";
                    MessageText.Text = "This bundle cannot be deployed because there is not enough free space on the board. Please go and make space on the LittleFS partition before continuing.";
                    ProceedBtn.Visibility = Visibility.Collapsed;
                    CancelBtn.Content = "CLOSE";
                    CancelBtn.Background = dangerBrush;
                    CancelBtn.Foreground = Brushes.White;
                    CancelBtn.Width = 140;
                    PromptText.Visibility = Visibility.Collapsed;
                    NoteBorder.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                StorageInfoBorder.Visibility = Visibility.Collapsed;
            }
        }



        private void Proceed_Click(object sender, RoutedEventArgs e)
        {
            Result = true;
            this.Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            Result = false;
            this.Close();
        }

        private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                Result = false;
                this.Close();
            }
        }
    }
}
