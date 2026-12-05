using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Text.RegularExpressions;
using ESP32_Wrangler.Services;

namespace ESP32_Wrangler.UI
{
    public partial class BundleMarkdownWindow : Window
    {
        public BundleMarkdownWindow(string markdown, string projectName, string iconPath = "")
        {
            InitializeComponent();
            
            // Set dynamic height: 90% of the monitor's work area (accounts for taskbar)
            this.Height = SystemParameters.WorkArea.Height * 0.9;
            
            ProjectNameText.Text = projectName;
            VersionText.Text = "Build Manifest";

            try
            {
                // If we are in the review phase, map the relative icon to the actual pending path
                if (!string.IsNullOrEmpty(iconPath) && File.Exists(iconPath))
                {
                    // Use a more robust regex that handles any standard image extension
                    string extension = Path.GetExtension(iconPath).TrimStart('.');
                    string pattern = @"\(icon\.[a-zA-z]+\)";
                    
                    // We use IndexOf/Substring or a simpler approach to avoid Regex replacement escaping issues with backslashes
                    if (Regex.IsMatch(markdown, pattern, RegexOptions.IgnoreCase))
                    {
                        markdown = Regex.Replace(markdown, pattern, $"({iconPath.Replace("$", "$$")})", RegexOptions.IgnoreCase);
                    }
                }

                DocViewer.Document = MarkDownRenderer.Render(markdown);
                DocViewer.PreviewMouseWheel += DocViewer_PreviewMouseWheel;
            }
            catch (Exception ex)
            {
                DocViewer.Document = MarkDownRenderer.Render($"# Rendering Error\r\n{ex.Message}");
            }

        }

        public BundleMarkdownWindow(ProjectBundle bundle)
        {
            InitializeComponent();
            
            // Set dynamic height: 90% of the monitor's work area
            this.Height = SystemParameters.WorkArea.Height * 0.9;
            
            ProjectNameText.Text = bundle.Name;
            VersionText.Text = bundle.Version;

            try
            {
                var doc = bundle.ExtractDocumentation();
                string markdown = doc.Markdown;

                if (string.IsNullOrEmpty(markdown))
                    markdown = "# No Documentation Found\r\nThis bundle does not contain a `notes.md` file in the root.";

                if (!string.IsNullOrEmpty(bundle.ZipPath) && File.Exists(bundle.ZipPath))
                {
                    using var fs = new FileStream(bundle.ZipPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var archive = new ZipArchive(fs, ZipArchiveMode.Read);
                    DocViewer.Document = MarkDownRenderer.Render(markdown, doc.TempFolder, relPath =>
                    {
                        string normalized = relPath.Replace('\\', '/').TrimStart('.', '/');
                        var entry = archive.Entries.FirstOrDefault(e =>
                            e.FullName.Replace('\\', '/').Equals(normalized, StringComparison.OrdinalIgnoreCase));
                        return entry?.Open();
                    });
                }
                else
                {
                    DocViewer.Document = MarkDownRenderer.Render(markdown, doc.TempFolder);
                }
                DocViewer.PreviewMouseWheel += DocViewer_PreviewMouseWheel;
                
                // Cleanup temp dir on close
                this.Closed += (s, e) => {
                    try { if (!string.IsNullOrEmpty(doc.TempFolder) && Directory.Exists(doc.TempFolder)) Directory.Delete(doc.TempFolder, true); } catch { }
                };
            }
            catch (Exception ex)
            {
                DocViewer.Document = MarkDownRenderer.Render($"# Rendering Error\r\nFailed to extract or render documentation: {ex.Message}");
            }
            
        }

        private void DocViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            var scrollViewer = FindVisualChild<ScrollViewer>(DocViewer);
            if (scrollViewer != null)
            {
                // Reduced sensitivity from 1.5 to 0.6 for smoother scrolling
                scrollViewer.ScrollToVerticalOffset(scrollViewer.VerticalOffset - (e.Delta * 0.6));
                e.Handled = true;
            }
        }

        private T? FindVisualChild<T>(DependencyObject? depObj) where T : DependencyObject
        {
            if (depObj != null)
            {
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(depObj); i++)
                {
                    DependencyObject child = VisualTreeHelper.GetChild(depObj, i);
                    if (child is T t) return t;
                    T? childItem = FindVisualChild<T>(child);
                    if (childItem != null) return childItem;
                }
            }
            return null;
        }

        private void Minimize_Click(object sender, RoutedEventArgs e)
        {
            this.WindowState = WindowState.Minimized;
        }

        private void Maximize_Click(object sender, RoutedEventArgs e)
        {
            this.WindowState = (this.WindowState == WindowState.Maximized) 
                ? WindowState.Normal : WindowState.Maximized;
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                Maximize_Click(sender, e);
            }
            else if (e.LeftButton == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }

        private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                this.Close();
            }
        }
    }
}
