using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ESP32_Wrangler.Services;
using Microsoft.Win32;

namespace ESP32_Wrangler
{
    public partial class MainWindow : Window
    {
        private ProjectPatchService? _patchService;
        private List<PatchRequirement>? _currentRequirements;

        private void BrowsePatchProjectBtn_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog 
            { 
                Title = "Select PlatformIO Project Root",
                InitialDirectory = string.IsNullOrEmpty(_options.userSelProjectPath) ? null : _options.userSelProjectPath
            };

            if (dialog.ShowDialog() == true)
            {
                LoadProjectIntoBuilder(dialog.FolderName);
            }
        }

        private async void AnalyzePatchBtn_Click(object sender, RoutedEventArgs e)
        {
            string path = PatchProjectPath.Text.Trim();
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
            {
                ModernMessageBox.Show(this, "Please select a project root first!", "Missing Project", ModernMessageBox.IconType.Error);
                return;
            }

            PatchAnalysisList.Children.Clear();
            PatchPlanList.Children.Clear();
            PatchAnalysisHeader.Text = "Analysis Results";
            AnalyzePatchBtn.IsEnabled = false;

            var scanningLabel = new TextBlock { 
                Text = "\n🔍 Scanning project structure...", 
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 10, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            scanningLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextSub");
            PatchAnalysisList.Children.Add(scanningLabel);
            
            await Task.Delay(400); // Small delay for visual feedback

            try
            {
                _patchService = new ProjectPatchService(path);
                _currentRequirements = await _patchService.AnalyzeProjectAsync(msg => { });
                PatchAnalysisList.Children.Clear(); // Clear the "Scanning" label

                if (_currentRequirements == null || _currentRequirements.Count == 0)
                {
                    AddAnalysisLabel("Analysis failed. See log for details.", Brushes.Red);
                }
                else
                {
                    foreach (var req in _currentRequirements.Where(r => !r.IsOptional))
                    {
                        AddAnalysisItem(req);
                    }

                    bool anyRequiredMissing = _currentRequirements.Any(r => !r.IsMet && !r.IsOptional);
                    ApplyPatchBtn.IsEnabled = true; // Stay enabled for feedback
                    
                    if (!anyRequiredMissing)
                    {
                        var stack = new StackPanel { Margin = new Thickness(0, 60, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
                        stack.Children.Add(new TextBlock { 
                            Text = "Nothing to fix!", 
                            Foreground = (Brush)Application.Current.FindResource("SuccessBrush"), 
                            FontSize = 28,
                            FontWeight = FontWeights.Bold,
                            HorizontalAlignment = HorizontalAlignment.Center
                        });
                        
                        var noteText = new TextBlock { 
                            Text = "Don't forget to add your WiFi details into wifi_credentials.h", 
                            FontSize = 14,
                            FontWeight = FontWeights.SemiBold,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Margin = new Thickness(0,10,0,0)
                        };
                        noteText.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
                        stack.Children.Add(noteText);

                        PatchPlanList.Children.Add(stack);
                    }
                    else
                    {
                        foreach (var req in _currentRequirements.Where(r => !r.IsMet && !r.IsOptional))
                        {
                            AddPlanItem(req);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AddAnalysisLabel("Error: " + ex.Message, Brushes.Red);
            }
            finally
            {
                AnalyzePatchBtn.IsEnabled = true;
                if (PatchOptionalContainer != null) PatchOptionalContainer.Visibility = Visibility.Visible;
            }
        }

        private void AddAnalysisItem(PatchRequirement req)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 5) };
            
            var icon = new TextBlock { 
                Text = req.IsMet ? "✅" : "❌", 
                Margin = new Thickness(0, 0, 10, 0),
                FontSize = 18,
                VerticalAlignment = VerticalAlignment.Center
            };
            icon.SetResourceReference(TextBlock.ForegroundProperty, req.IsMet ? "SuccessBrush" : "DangerBrush");
    
            var textStack = new StackPanel();
            var title = new TextBlock { 
                Text = req.Title, 
                FontWeight = FontWeights.Bold, 
                FontSize = 18
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
            
            var desc = new TextBlock { 
                Text = req.Description, 
                TextWrapping = TextWrapping.Wrap, 
                FontSize = 14,
                Margin = new Thickness(0, 4, 0, 0)
            };
            desc.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
    
            textStack.Children.Add(title);
            textStack.Children.Add(desc);
    
            panel.Children.Add(icon);
            panel.Children.Add(textStack);
            PatchAnalysisList.Children.Add(panel);
        }

        private void AddAnalysisLabel(string text, Brush color)
        {
            PatchAnalysisList.Children.Add(new TextBlock { 
                Text = text, 
                Foreground = color, 
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 10, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
        }

        private void AddPlanItem(PatchRequirement req)
        {
            var panel = new Border { 
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 8),
                Tag = req.Title // Use for finding the status later
            };
            panel.SetResourceReference(Border.BackgroundProperty, "HeaderBg");
            panel.SetResourceReference(Border.BorderBrushProperty, "BorderMain");
    
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
    
            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            
            var title = new TextBlock { Text = req.Title, FontWeight = FontWeights.Bold, FontSize = 14 };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
            
            var statusLabel = new TextBlock { Text = "PENDING", FontSize = 10, FontWeight = FontWeights.Bold };
            statusLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextSub");
            
            textStack.Children.Add(title);
            textStack.Children.Add(statusLabel);
    
            var statusText = new TextBlock { 
                Name = "Status",
                Text = "WAITING", 
                VerticalAlignment = VerticalAlignment.Center,
                FontWeight = FontWeights.Black,
                FontSize = 12
            };
            statusText.SetResourceReference(TextBlock.ForegroundProperty, "TextSub");
            Grid.SetColumn(statusText, 1);
    
            grid.Children.Add(textStack);
            grid.Children.Add(statusText);
            panel.Child = grid;
    
            PatchPlanList.Children.Add(panel);
        }

        private async void ApplyPatchBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_patchService == null || _currentRequirements == null) return;

            var missing = _currentRequirements.Where(r => !r.IsMet && !r.IsOptional).ToList();
            bool includeCrashReporter = IncludeCrashReporterCheckBox.IsChecked == true;
            var optionalMissing = includeCrashReporter 
                ? _currentRequirements.Where(r => r.IsOptional && !r.IsMet).ToList() 
                : new List<PatchRequirement>();

            if (missing.Count == 0 && optionalMissing.Count == 0)
            {
                ModernMessageBox.Show(this, "This project already meets all selected requirements. No patching required!", "All Good", ModernMessageBox.IconType.Success);
                return;
            }

            if (!ModernMessageBox.ShowConfirm(this, "This will modify your project files and create .bak backups. Proceeed?", "Confirm Patch")) return;

            if (optionalMissing.Count > 0)
            {
                // Clear "Nothing to fix!" message if it exists
                if (missing.Count == 0)
                    {
                        PatchPlanList.Children.Clear();
                    }

                    foreach (var optReq in optionalMissing)
                    {
                        missing.Add(optReq);
                        AddPlanItem(optReq);
                }
            }

            ApplyPatchBtn.IsEnabled = false;

            bool success = await _patchService.ApplyPatchAsync(missing, "", msg => {
                Application.Current.Dispatcher.Invoke(() => {
                    // Update the plan UI based on the message
                    UpdatePlanStatus(msg);
                });
            });

            if (success)
            {
                ModernMessageBox.Show(this, "Project patched successfully! Please rebuild.", "Success", ModernMessageBox.IconType.Success);
                AnalyzePatchBtn_Click(null!, null!); // Re-analyze
            }
            else
            {
                ModernMessageBox.Show(this, "Patching failed. Please check the files manually.", "Process Error", ModernMessageBox.IconType.Error);
                ApplyPatchBtn.IsEnabled = true;
            }
        }

        private void UpdatePlanStatus(string msg)
        {
            // The service sends messages like "Copied: filename", "Updating platformio.ini...", etc.
            // We'll map these to our plan items.
            foreach (var child in PatchPlanList.Children)
            {
                if (child is Border border && border.Child is Grid grid)
                {
                    var titleText = (grid.Children[0] as StackPanel)?.Children[0] as TextBlock;
                    var statusText = grid.Children[1] as TextBlock;

                    if (titleText != null && statusText != null)
                    {
                        bool match = false;
                        if (titleText.Text == "Mongoose Core Files" && msg.Contains("Copied:")) match = true;
                        if (titleText.Text == "LittleFS Support" && (msg.Contains("platformio.ini") || msg.Contains("Network-ready"))) match = true;
                        if (titleText.Text == "C++ Standard" && msg.Contains("platformio.ini")) match = true;
                        if (titleText.Text == "Library: ArduinoJson" && msg.Contains("platformio.ini")) match = true;
                        if (titleText.Text == "Server Initialization" && (msg.Contains("Server Init") || msg.Contains("Network-ready") || msg.Contains("setup()"))) match = true;
                        if (titleText.Text == "Server Loop Polling" && (msg.Contains("loop()"))) match = true;
                        if (titleText.Text == "WiFi Connectivity" && (msg.Contains("WiFi Setup") || msg.Contains("WiFi"))) match = true;
                        if (titleText.Text == "Add security password" && msg.Contains("Security")) match = true;
                        
                        // Crash Reporter Mappings
                        if (titleText.Text == "Crash Reporter Support" && msg.Contains("crashReporter.h")) match = true;
                        if (titleText.Text == "Crash Reporter Linker Flag" && msg.Contains("linker flags")) match = true;
                        if (titleText.Text == "Crash Reporter Initialization" && (msg.Contains("Network-ready") || msg.Contains("checkAndReportCrash"))) match = true;

                        if (match)
                        {
                            statusText.Text = "DONE";
                            statusText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessBrush");
                            border.SetResourceReference(Border.BorderBrushProperty, "SuccessBrush");
                            border.SetResourceReference(Border.BackgroundProperty, "HeaderBg"); // Subtle highlight
                            
                            var subTitle = (grid.Children[0] as StackPanel)?.Children[1] as TextBlock;
                            if (subTitle != null) subTitle.Text = msg;
                        }
                    }
                }
            }
        }

        private void ResetAutoPatchIntro()
        {
            if (PatchAnalysisHeader == null || PatchAnalysisList == null) return;
    
            if (PatchOptionalContainer != null) PatchOptionalContainer.Visibility = Visibility.Collapsed;
            if (IncludeCrashReporterCheckBox != null) IncludeCrashReporterCheckBox.IsChecked = false;

            PatchAnalysisHeader.Text = "Overview";
            PatchAnalysisList.Children.Clear();
    
            var intro = new TextBlock { 
                TextWrapping = TextWrapping.Wrap, 
                FontSize = 18, 
                LineHeight = 26 
            };
            intro.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
            
            intro.Inlines.Add("This auto patcher attempts to take a platformio project that isnt compatible with this App as it hasnt got the wifi Over the Air Server included and patch the few places in the code needed to make it OTA compatible. It also looks to see if it needs to mount a LittleFS partition so this App can transfer files to and from the board.");
            intro.Inlines.Add(new System.Windows.Documents.LineBreak());
            intro.Inlines.Add(new System.Windows.Documents.LineBreak());
            intro.Inlines.Add(new System.Windows.Documents.LineBreak());
            intro.Inlines.Add(new System.Windows.Documents.LineBreak());
            
            var icon = new System.Windows.Documents.Run("⚠️ ");
            icon.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "AnsiBrightYellow");
            
            var noteText = new System.Windows.Documents.Run("Note : This auto patcher may fail and not produce compilable output depending on how non-standard your input project is. Make sure you back up your project before you try this !");
            noteText.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextMain");
    
            intro.Inlines.Add(icon);
            intro.Inlines.Add(noteText);
    
            PatchAnalysisList.Children.Add(intro);
        }
    }
}
