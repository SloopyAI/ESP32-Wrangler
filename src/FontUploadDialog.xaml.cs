using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace ESP32_Wrangler
{
    public partial class FontUploadDialog : Window
    {
        private readonly string? _vlwFilePath;
        private readonly string? _baseUrl;
        private readonly Services.TransferService? _transferService;
        private readonly IProgress<Services.TransferProgressReport>? _progress;

        public enum DialogResultType
        {
            Cancelled,
            UploadSuccess,
            UploadFailed
        }

        public DialogResultType Result { get; private set; } = DialogResultType.Cancelled;
        public string? ErrorMessage { get; private set; }

        public FontUploadDialog(string vlwFilePath, string baseUrl, Services.TransferService transferService, IProgress<Services.TransferProgressReport> progress, string summaryMessage, Window owner)
        {
            InitializeComponent();
            Owner = owner;

            _vlwFilePath = vlwFilePath;
            _baseUrl = baseUrl;
            _transferService = transferService;
            _progress = progress;

            // Set formatted summary message at the top
            SetFormattedSummary(summaryMessage);

            string ip = baseUrl.Replace("http://", "").Replace(":8123", "");
            string fontType = Path.GetExtension(vlwFilePath).Equals(".bin", StringComparison.OrdinalIgnoreCase) ? "binary" : "VLW";
            MsgText.Text = $"ESP32 is connected over WiFi at {ip}\n\nDo you want to update the {fontType} font file in the LittleFS /fonts folder?";

            // Show Yes/No buttons initially
            ShowConfirmationButtons();
        }

        // Constructor for readonly mode (no connection / header checked) - just shows summary with OK
        public FontUploadDialog(string summaryMessage, Window owner)
        {
            InitializeComponent();
            Owner = owner;

            // Set formatted summary message at the top
            SetFormattedSummary(summaryMessage);

            // Hide question area and show OK button immediately
            MsgText.Visibility = Visibility.Collapsed;
            YesBtn.Visibility = Visibility.Collapsed;
            NoBtn.Visibility = Visibility.Collapsed;
            OkBtn.Visibility = Visibility.Visible;
            OkBtn.Focus();
        }

        private void ShowConfirmationButtons()
        {
            YesBtn.Visibility = Visibility.Visible;
            NoBtn.Visibility = Visibility.Visible;
            OkBtn.Visibility = Visibility.Collapsed;
        }

        private void SetFormattedSummary(string summaryMessage)
        {
            var doc = new FlowDocument();
            var textBrush = (Brush)FindResource("DialogTextMain");
            var para = new Paragraph { Margin = new Thickness(0), FontSize = 16, FontWeight = FontWeights.Medium, Foreground = textBrush };

            // Split by double newline to get sections
            var sections = summaryMessage.Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries);
            
            for (int i = 0; i < sections.Length; i++)
            {
                string section = sections[i].Trim();
                
                // Last section is the success/failure message - make it larger and colored
                if (i == sections.Length - 1)
                {
                    var run = new Run(section)
                    {
                        FontSize = 20,
                        FontWeight = FontWeights.Bold
                    };
                    
                    if (section.Contains("successfully", StringComparison.OrdinalIgnoreCase))
                    {
                        run.Foreground = (Brush)Application.Current.FindResource("SuccessBrush");
                    }
                    else if (section.Contains("failed", StringComparison.OrdinalIgnoreCase) || section.Contains("Failed", StringComparison.OrdinalIgnoreCase))
                    {
                        run.Foreground = (Brush)Application.Current.FindResource("DangerBrush");
                    }
                    
                    para.Inlines.Add(run);
                }
else
                    {
                        // Check if this section contains bullet points (lines starting with •)
                        var lines = section.Split('\n');
                        bool firstLine = true;
                        foreach (var line in lines)
                        {
                            if (!firstLine)
                            {
                                para.Inlines.Add(new Run("\n"));
                            }
                            firstLine = false;
                            
                            // Check if line starts with bullet point
                            string trimmed = line.TrimStart();
                            if (trimmed.StartsWith("•"))
                            {
                                // Add bullet and text in yellow
                                string restOfLine = trimmed.Substring(1).TrimStart();
                                var bulletRun = new Run("• " + restOfLine)
                                {
                                    Foreground = (Brush)Application.Current.FindResource("WarningBrush"), // Yellow
                                    FontSize = 16,
                                    FontWeight = FontWeights.Medium
                                };
                                para.Inlines.Add(bulletRun);
                            }
                            else
                            {
                                para.Inlines.Add(new Run(line));
                            }
                        }
                    }
                
                // Add spacing between sections (except after last)
                if (i < sections.Length - 1)
                {
                    para.Inlines.Add(new Run("\n\n"));
                }
            }

            doc.Blocks.Add(para);
            SummaryText.Document = doc;
        }

        private async void Yes_Click(object sender, RoutedEventArgs e)
        {
            YesBtn.Visibility = Visibility.Collapsed;
            NoBtn.Visibility = Visibility.Collapsed;
            ProgressPanel.Visibility = Visibility.Visible;
            ProgressStatus.Text = "Checking /fonts folder...";
            if (_transferService == null || string.IsNullOrEmpty(_baseUrl) || string.IsNullOrEmpty(_vlwFilePath)) return;

            try
            {
                // 1. Check if /fonts exists on LFS
                var rootItems = await _transferService.ListDirectoryAsync("/", _baseUrl);
                bool fontsExist = rootItems?.Any(i => i.IsDirectory && i.Name.Equals("fonts", StringComparison.OrdinalIgnoreCase)) == true;

                if (!fontsExist)
                {
                    ProgressStatus.Text = "Creating /fonts folder...";
                    await _transferService.CreateDirectoryAsync("/fonts", _baseUrl);
                }

                ProgressStatus.Text = $"Uploading {Path.GetFileName(_vlwFilePath)}...";
                UploadProgress.IsIndeterminate = false;
                UploadProgress.Value = 0;

                var dialogProgress = new Progress<Services.TransferProgressReport>(report =>
                {
                    Dispatcher.Invoke(() =>
                    {
                        if (report.IsIndeterminate)
                        {
                            UploadProgress.IsIndeterminate = true;
                        }
                        else
                        {
                            UploadProgress.IsIndeterminate = false;
                            UploadProgress.Value = report.Percent;
                        }
                        ProgressStatus.Text = report.Status;
                    });
                    _progress?.Report(report);
                });

                // 2. Upload file to /fonts/{filename}
                await _transferService.UploadFileAsync(_vlwFilePath, "/fonts", _baseUrl, dialogProgress);

                // Success
                ProgressPanel.Visibility = Visibility.Collapsed;
                ResultText.Text = "Upload successful!";
                ResultText.Foreground = (Brush)Application.Current.FindResource("SuccessBrush");
                ResultText.Visibility = Visibility.Visible;
                OkBtn.Visibility = Visibility.Visible;
                OkBtn.Focus();

                Result = DialogResultType.UploadSuccess;
            }
            catch (Exception ex)
            {
                ProgressPanel.Visibility = Visibility.Collapsed;
                ResultText.Text = $"Error: {ex.Message}";
                ResultText.Foreground = (Brush)Application.Current.FindResource("DangerBrush");
                ResultText.Visibility = Visibility.Visible;
                OkBtn.Visibility = Visibility.Visible;
                OkBtn.Focus();

                Result = DialogResultType.UploadFailed;
                ErrorMessage = ex.Message;
            }
        }

        private void No_Click(object sender, RoutedEventArgs e)
        {
            Result = DialogResultType.Cancelled;
            Close();
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
            Close();
        }

        private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                if (OkBtn.Visibility == Visibility.Visible)
                {
                    DialogResult = true;
                    Close();
                }
                else
                {
                    Result = DialogResultType.Cancelled;
                    Close();
                }
            }
        }
    }
}