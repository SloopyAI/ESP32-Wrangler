using System.Windows;
using System.Windows.Media;

namespace ESP32_Wrangler
{
    public partial class ModernMessageBox : Window
    {
        public enum IconType { Success, Question, Error }

        public ModernMessageBox(string message, string title = "Notification", IconType type = IconType.Success, string? footer = null)
        {
            InitializeComponent();
            MsgText.Text = message;
            TitleText.Text = title;

            if (!string.IsNullOrEmpty(footer))
            {
                FooterText.Text = footer;
                FooterText.Visibility = Visibility.Visible;
            }

            if (type == IconType.Question)
            {
                IconPath.Data = Geometry.Parse("M12,2A10,10 0 0,0 2,12A10,10 0 0,0 12,22A10,10 0 0,0 22,12A10,10 0 0,0 12,2M11,15H13V17H11V15M11.07,12.85C11.07,11.64 11.92,11.03 12.55,10.5C13.21,10 13.66,9.58 13.66,8.65C13.66,7.74 12.92,7 12,7C11.08,7 10.34,7.74 10.34,8.65H8.34C8.34,6.63 9.97,5 12,5C14.03,5 15.66,6.63 15.66,8.65C15.66,10.15 14.69,10.89 13.88,11.53C13.26,12.03 12.82,12.41 12.82,13.1H10.82C10.82,12.82 10.82,12.82 11.07,12.85");
                IconPath.Fill = (Brush)Application.Current.FindResource("AccentBlue");
            }
            else if (type == IconType.Error)
            {
                IconPath.Data = Geometry.Parse("M12,2A10,10 0 0,1 22,12A10,10 0 0,1 12,22A10,10 0 0,1 2,12A10,10 0 0,1 12,2M13,17H11V15H13V17M13,13H11V7H13V13Z");
                IconPath.Fill = (Brush)Application.Current.FindResource("DangerBrush");
            }
            else
            {
                // Success is the default in XAML but we ensure it matches here too
                IconPath.Fill = (Brush)Application.Current.FindResource("SuccessBrush");
            }
        }

        public static void Show(Window owner, string message, string title = "Notification", IconType type = IconType.Success, string? footer = null)
        {
            var win = new ModernMessageBox(message, title, type, footer) { Owner = owner };
            win.ShowDialog();
        }

        public static bool ShowConfirm(Window owner, string message, string title = "Confirm", bool defaultNo = false)
        {
            var win = new ModernMessageBox(message, title, IconType.Question) { Owner = owner };
            win.CancelBtn.Visibility = Visibility.Visible;
            win.OkBtn.Content = "YES";
            win.CancelBtn.Content = "NO";
            
            if (defaultNo)
            {
                win.OkBtn.IsDefault = false;
                win.CancelBtn.IsDefault = true;
                
                // Swap the visual prominence if possible - standard is blue for default
                // For now just setting IsDefault is enough for keyboard/accessibility
            }
            
            return win.ShowDialog() == true;
        }

        public enum ConfirmResult { Yes, No, Cancel }

        public static ConfirmResult ShowYesNoCancel(Window owner, string message, string title = "Confirm")
        {
            var win = new ModernMessageBox(message, title, IconType.Question) { Owner = owner };
            win.ExtraBtn.Visibility = Visibility.Visible;
            win.ExtraBtn.Content = "CANCEL";
            win.CancelBtn.Visibility = Visibility.Visible;
            win.CancelBtn.Content = "NO";
            win.OkBtn.Content = "YES";

            bool? res = win.ShowDialog();
            if (win._extraClicked) return ConfirmResult.Cancel;
            if (res == true) return ConfirmResult.Yes;
            return ConfirmResult.No;
        }

        private bool _extraClicked = false;

        private void Extra_Click(object sender, RoutedEventArgs e)
        {
            _extraClicked = true;
            this.DialogResult = false;
            this.Close();
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = true;
            this.Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = false;
            this.Close();
        }
        
        private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                this.DialogResult = false;
                this.Close();
            }
        }
    }
}
