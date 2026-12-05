using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Input;
using ESP32_Wrangler.Constants;
using FFMpegCore;
using System.Diagnostics;

namespace ESP32_Wrangler
{
    public partial class AudioProcessorWindow : Window
    {
        private string _sourcePath;
        private readonly string _fileName;
        private readonly string _targetDir;
        private readonly bool   _isEsp32Target;
        private bool _firstFocus = true;
        private string? _tempImagePath;

        private double _originalDurationSeconds = 0;
        private long _originalBytes = 0;
        private long _originalBitrate = 0;
        private int _originalSampleRate = 44100;
        private int _originalChannels = 2;

        /// <summary>Path to the final file ready for upload. Set on successful confirm.</summary>
        public string? ProcessedPath { get; private set; }

        /// <summary>
        /// Optional callback to check for filename conflicts before confirming.
        /// Return false to cancel (keep dialog open so user can fix the name).
        /// </summary>
        public Func<string, bool>? ConflictChecker { get; set; }

        public AudioProcessorWindow(
            string sourcePath,
            string fileName,
            string targetDir,
            bool isEsp32Target = false)
        {
            InitializeComponent();

            _sourcePath    = sourcePath;
            _fileName      = fileName;
            _targetDir     = targetDir;
            _isEsp32Target = isEsp32Target;

            // ESC closes/cancels
            this.KeyDown += (s, e) => { if (e.Key == Key.Escape) Cancel_Click(null!, null!); };

            // Populate UI
            OutputNameBox.Text = fileName;

            string ext       = Path.GetExtension(fileName).ToUpper().TrimStart('.');
            string baseName  = Path.GetFileNameWithoutExtension(fileName);
            FileInfoText.Text = $"{ext}";
            CurrentFormatText.Text = ext;

            if (File.Exists(sourcePath))
            {
                long bytes = new FileInfo(sourcePath).Length;
                FileSizeText.Text = FormatBytes(bytes);
            }
            
            UpdateSendButtonText();
        }

        private string FormatRate(int rate) => rate >= 1000 ? $"{rate / 1000.0:0.#} kHz" : $"{rate} Hz";

        private void PopulateSampleRates(int currentRate)
        {
            SampleRateText.Text = FormatRate(currentRate);
            SampleRateRadioPanel.Children.Clear();

            var noChange = new System.Windows.Controls.RadioButton
            {
                Content = "No Change",
                IsChecked = true,
                Width = 115,
                Margin = new Thickness(0, 0, 0, 8),
                Foreground = (Brush)FindResource("TextMain"),
                Tag = 0
            };
            noChange.Checked += Option_Changed;
            noChange.Unchecked += Option_Changed;
            SampleRateRadioPanel.Children.Add(noChange);

            int[] standardRates = { 48000, 44100, 32000, 22050, 16000, 8000 };

            foreach (var rate in standardRates)
            {
                if (rate < currentRate)
                {
                    var rb = new System.Windows.Controls.RadioButton
                    {
                        Content = FormatRate(rate),
                        Width = 115,
                        Margin = new Thickness(0, 0, 0, 8),
                        Foreground = (Brush)FindResource("TextMain"),
                        Tag = rate
                    };
                    rb.Checked += Option_Changed;
                    rb.Unchecked += Option_Changed;
                    SampleRateRadioPanel.Children.Add(rb);
                }
            }
        }

        private void PopulateBitrates(long currentBitrateBps)
        {
            long currentKbps = currentBitrateBps / 1000;
            BitrateText.Text = $"{currentKbps} kbps";
            BitrateRadioPanel.Children.Clear();

            var noChange = new System.Windows.Controls.RadioButton
            {
                Content = "No Change",
                IsChecked = true,
                Width = 115,
                Margin = new Thickness(0, 0, 0, 8),
                Foreground = (Brush)FindResource("TextMain"),
                Tag = 0L
            };
            noChange.Checked += Option_Changed;
            noChange.Unchecked += Option_Changed;
            BitrateRadioPanel.Children.Add(noChange);

            long[] standardKbps = { 320, 256, 192, 128, 96, 64, 48, 32 };

            foreach (var kbps in standardKbps)
            {
                if (kbps < currentKbps)
                {
                    var rb = new System.Windows.Controls.RadioButton
                    {
                        Content = $"{kbps} kbps",
                        Width = 115,
                        Margin = new Thickness(0, 0, 0, 8),
                        Foreground = (Brush)FindResource("TextMain"),
                        Tag = kbps
                    };
                    rb.Checked += Option_Changed;
                    rb.Unchecked += Option_Changed;
                    BitrateRadioPanel.Children.Add(rb);
                }
            }
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            if (this.Owner != null)
            {
                this.Left = this.Owner.Left + (this.Owner.ActualWidth - this.ActualWidth) / 2;
                double newTop = this.Owner.Top + (this.Owner.ActualHeight - this.ActualHeight) / 2 - 60;
                this.Top = Math.Max(newTop, System.Windows.SystemParameters.WorkArea.Top);
            }
            
            string ext = System.IO.Path.GetExtension(_sourcePath).TrimStart('.').ToLower();
            if (ext == "m4a") ext = "mp4";
            if (MetadataTabItem != null)
            {
                MetadataTabItem.Visibility = (ext == "mp3") ? Visibility.Visible : Visibility.Collapsed;
            }

            try
            {
                using (var taglibFile = TagLib.File.Create(_sourcePath))
                {
                    MetaTitle.Text = !string.IsNullOrWhiteSpace(taglibFile.Tag.Title) ? taglibFile.Tag.Title : "-";
                    MetaArtist.Text = taglibFile.Tag.Performers.Length > 0 ? string.Join(", ", taglibFile.Tag.Performers) : "-";
                    MetaAlbum.Text = !string.IsNullOrWhiteSpace(taglibFile.Tag.Album) ? taglibFile.Tag.Album : "-";
                    MetaAlbumArtist.Text = taglibFile.Tag.AlbumArtists.Length > 0 ? string.Join(", ", taglibFile.Tag.AlbumArtists) : "-";
                    MetaTrack.Text = taglibFile.Tag.Track > 0 ? taglibFile.Tag.Track.ToString() : "-";
                    MetaGenre.Text = taglibFile.Tag.Genres.Length > 0 ? string.Join(", ", taglibFile.Tag.Genres) : "-";
                    MetaDate.Text = taglibFile.Tag.Year > 0 ? taglibFile.Tag.Year.ToString() : "-";
                    
                    // Attempt to extract Publisher or Comment for the Publisher field
                    string pub = !string.IsNullOrWhiteSpace(taglibFile.Tag.Publisher) ? taglibFile.Tag.Publisher : "-";
                    if (pub == "-" && !string.IsNullOrWhiteSpace(taglibFile.Tag.Comment)) pub = taglibFile.Tag.Comment;
                    MetaPublisher.Text = pub;

                    if (taglibFile.Tag.Pictures.Length > 0)
                    {
                        var pic = taglibFile.Tag.Pictures[0];
                        
                        try
                        {
                            _tempImagePath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "esp32_temp_art" + (pic.MimeType.Contains("png") ? ".png" : ".jpg"));
                            System.IO.File.WriteAllBytes(_tempImagePath, pic.Data.Data);
                        }
                        catch { }

                        var ms = new System.IO.MemoryStream(pic.Data.Data);
                        var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                        bitmap.BeginInit();
                        bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                        bitmap.StreamSource = ms;
                        bitmap.EndInit();
                        MetaAlbumArt.Source = bitmap;
                    }
                    else
                    {
                        MetaAlbumArt.Source = null;
                    }
                }
            }
            catch 
            { 
                MetaAlbumArt.Source = null;
            }

            try
            {
                IMediaAnalysis audioInfo = await FFProbe.AnalyseAsync(_sourcePath);
                var audio = audioInfo.PrimaryAudioStream;
                bool hasAlbumArt = audioInfo.VideoStreams.Any() || audioInfo.PrimaryVideoStream != null;

                _originalDurationSeconds = audioInfo.Duration.TotalSeconds;
                if (File.Exists(_sourcePath)) _originalBytes = new FileInfo(_sourcePath).Length;

                if (audio != null)
                {
                    if (audio.Channels > 1)
                    {
                        ChannelsText.Text = "Stereo";
                        MixToMonoCheck.IsEnabled = true;
                        MixToMonoCheck.IsChecked = false;
                        _originalChannels = audio.Channels;
                    }
                    else
                    {
                        ChannelsText.Text = "Mono";
                        MixToMonoCheck.IsEnabled = false;
                        _originalChannels = 1;
                    }

                    if (audio.SampleRateHz > 0)
                    {
                        _originalSampleRate = audio.SampleRateHz;
                        PopulateSampleRates(audio.SampleRateHz);
                    }
                    else
                    {
                        SampleRateText.Text = "Unknown";
                    }

                    long bitRate = (long)(audio.BitRate > 0 ? audio.BitRate : audioInfo.Format.BitRate);
                    if (bitRate > 0)
                    {
                        _originalBitrate = bitRate;
                        PopulateBitrates(bitRate);
                    }
                    else
                    {
                        BitrateText.Text = "Unknown";
                    }
                }

                if (hasAlbumArt)
                {
                    AlbumArtText.Text = "Album Art Detected in MP3";
                    AlbumArtText.Foreground = (Brush)FindResource("AccentBlue");
                    StripArtCheck.IsEnabled = true;
                    StripArtCheck.IsChecked = false;
                }
                else
                {
                    AlbumArtText.Text = "No Album Art";
                    AlbumArtText.Foreground = (Brush)FindResource("TextSub");
                    StripArtCheck.IsEnabled = false;
                }
            }
            catch (Exception ex)
            {
                try
                {
                    int fallbackChannels = 0;
                    using (var proc = new System.Diagnostics.Process())
                    {
                        proc.StartInfo.FileName = Services.FfmpegLocator.ResolveExe("ffprobe.exe") ?? "ffprobe.exe";
                        proc.StartInfo.Arguments = $"-v error -f {ext} -show_entries stream=channels -of default=noprint_wrappers=1:nokey=1 \"{_sourcePath}\"";
                        proc.StartInfo.UseShellExecute = false;
                        proc.StartInfo.RedirectStandardOutput = true;
                        proc.StartInfo.CreateNoWindow = true;
                        proc.Start();
                        
                        string output = await proc.StandardOutput.ReadToEndAsync();
                        await proc.WaitForExitAsync();
                        
                        if (proc.ExitCode == 0) int.TryParse(output.Trim(), out fallbackChannels);
                    }

                    if (fallbackChannels > 0)
                    {
                        if (fallbackChannels > 1)
                        {
                            ChannelsText.Text = "Stereo";
                            MixToMonoCheck.IsEnabled = true;
                            MixToMonoCheck.IsChecked = false;
                        }
                        else
                        {
                            ChannelsText.Text = "Mono";
                            MixToMonoCheck.IsEnabled = false;
                        }

                        string outputVid = "";
                        using (var procVid = new System.Diagnostics.Process())
                        {
                            procVid.StartInfo.FileName = Services.FfmpegLocator.ResolveExe("ffprobe.exe") ?? "ffprobe.exe";
                            procVid.StartInfo.Arguments = $"-v error -f {ext} -show_entries stream=codec_type -of default=noprint_wrappers=1:nokey=1 \"{_sourcePath}\"";
                            procVid.StartInfo.UseShellExecute = false;
                            procVid.StartInfo.RedirectStandardOutput = true;
                            procVid.StartInfo.CreateNoWindow = true;
                            procVid.Start();
                            
                            outputVid = await procVid.StandardOutput.ReadToEndAsync();
                            await procVid.WaitForExitAsync();
                        }

                        if (outputVid.Contains("video"))
                        {
                            AlbumArtText.Text = "Album Art Detected in MP3";
                            AlbumArtText.Foreground = (Brush)FindResource("AccentBlue");
                            StripArtCheck.IsEnabled = true;
                            StripArtCheck.IsChecked = false;
                        }
                        else
                        {
                            AlbumArtText.Text = "No Album Art";
                            AlbumArtText.Foreground = (Brush)FindResource("TextSub");
                            StripArtCheck.IsEnabled = false;
                        }

                        // Sample Rate fallback
                        string outputSr = "";
                        using (var procSr = new System.Diagnostics.Process())
                        {
                            procSr.StartInfo.FileName = Services.FfmpegLocator.ResolveExe("ffprobe.exe") ?? "ffprobe.exe";
                            procSr.StartInfo.Arguments = $"-v error -f {ext} -show_entries stream=sample_rate -of default=noprint_wrappers=1:nokey=1 \"{_sourcePath}\"";
                            procSr.StartInfo.UseShellExecute = false;
                            procSr.StartInfo.RedirectStandardOutput = true;
                            procSr.StartInfo.CreateNoWindow = true;
                            procSr.Start();
                            
                            outputSr = await procSr.StandardOutput.ReadToEndAsync();
                            await procSr.WaitForExitAsync();
                        }

                        if (int.TryParse(outputSr.Trim(), out int fallbackSr) && fallbackSr > 0)
                        {
                            PopulateSampleRates(fallbackSr);
                        }
                        else
                        {
                            SampleRateText.Text = "Unknown";
                        }

                        // Bitrate fallback
                        string outputBr = "";
                        using (var procBr = new System.Diagnostics.Process())
                        {
                            procBr.StartInfo.FileName = Services.FfmpegLocator.ResolveExe("ffprobe.exe") ?? "ffprobe.exe";
                            procBr.StartInfo.Arguments = $"-v error -f {ext} -show_entries format=bit_rate -of default=noprint_wrappers=1:nokey=1 \"{_sourcePath}\"";
                            procBr.StartInfo.UseShellExecute = false;
                            procBr.StartInfo.RedirectStandardOutput = true;
                            procBr.StartInfo.CreateNoWindow = true;
                            procBr.Start();
                            
                            outputBr = await procBr.StandardOutput.ReadToEndAsync();
                            await procBr.WaitForExitAsync();
                        }

                        if (long.TryParse(outputBr.Trim(), out long fallbackBr) && fallbackBr > 0)
                        {
                            PopulateBitrates(fallbackBr);
                        }
                        else
                        {
                            BitrateText.Text = "Unknown";
                        }

                        return;
                    }
                }
                catch { }

                ChannelsText.Text = "Error analyzing file";
                StatusHint.Text = "FFprobe error: " + ex.Message;
            }

            UpdateSendButtonText();
        }

        private void Option_Changed(object sender, RoutedEventArgs e)
        {
            UpdateSendButtonText();
        }

        private void UpdateSendButtonText()
        {
            if (SendBtn == null) return;
            
            bool hasChanges = false;
            
            string targetFormat = "";
            if (FormatMp3Radio?.IsChecked == true) targetFormat = "mp3";
            else if (FormatWavRadio?.IsChecked == true) targetFormat = "wav";
            else if (FormatAacRadio?.IsChecked == true) targetFormat = "aac";
            else if (FormatFlacRadio?.IsChecked == true) targetFormat = "flac";
            else if (FormatWmaRadio?.IsChecked == true) targetFormat = "wma";

            int targetSampleRate = 0;
            if (SampleRateRadioPanel != null)
            {
                foreach (var child in SampleRateRadioPanel.Children)
                {
                    if (child is System.Windows.Controls.RadioButton rb && rb.IsChecked == true && rb.Tag is int rate)
                    {
                        targetSampleRate = rate;
                        break;
                    }
                }
            }

            long targetBitrate = 0;
            if (BitrateRadioPanel != null)
            {
                foreach (var child in BitrateRadioPanel.Children)
                {
                    if (child is System.Windows.Controls.RadioButton rb && rb.IsChecked == true && rb.Tag is long rate && rate > 0)
                    {
                        targetBitrate = rate;
                        break;
                    }
                }
            }

            if (MixToMonoCheck?.IsChecked == true || StripArtCheck?.IsChecked == true || targetSampleRate > 0 || targetBitrate > 0 || !string.IsNullOrEmpty(targetFormat) || NormalizeVolumeCheck?.IsChecked == true)
            {
                hasChanges = true;
            }

            if (hasChanges)
            {
                SendBtn.Content = _isEsp32Target ? "CONVERT TO ESP32" : "CONVERT TO PC";
            }
            else
            {
                SendBtn.Content = _isEsp32Target ? "SEND TO ESP32" : "SAVE TO PC";
            }

            if (_originalDurationSeconds > 0)
            {
                long estimatedBytes = 0;
                string format = string.IsNullOrEmpty(targetFormat) ? Path.GetExtension(_sourcePath).TrimStart('.').ToLower() : targetFormat;
                if (format == "m4a") format = "aac";

                if (BitrateGroupBox != null)
                {
                    bool enableBitrate = (format != "wav" && format != "flac");
                    BitrateGroupBox.IsEnabled = enableBitrate;
                    BitrateGroupBox.Opacity = enableBitrate ? 1.0 : 0.4;
                }
                
                int newChannels = MixToMonoCheck?.IsChecked == true ? 1 : _originalChannels;
                int newSampleRate = targetSampleRate > 0 ? targetSampleRate : _originalSampleRate;
                long newBitrate = targetBitrate > 0 ? targetBitrate * 1000 : _originalBitrate;

                if (format == "wav")
                {
                    estimatedBytes = (long)(newSampleRate * 16 * newChannels * _originalDurationSeconds / 8);
                }
                else if (format == "mp3" || format == "aac" || format == "wma")
                {
                    if (newBitrate > 320000) newBitrate = 320000; // Cap at 320k if converting from lossless
                    if (newBitrate > 0) estimatedBytes = (long)(newBitrate * _originalDurationSeconds / 8);
                }
                else if (format == "flac")
                {
                    estimatedBytes = (long)(newSampleRate * 16 * newChannels * _originalDurationSeconds / 8 * 0.6); // Roughly 60% of WAV
                }

                if (estimatedBytes > 0)
                {
                    double mbytes = estimatedBytes / 1048576.0;
                    if (_originalBytes > 0)
                    {
                        double percent = (estimatedBytes / (double)_originalBytes) * 100;
                        EstimatedSizeText.Text = $"Est. Size: {mbytes:F1} MB ({percent:F0}%)";
                        EstimatedSizeText.Foreground = percent < 100 ? (Brush)FindResource("AccentGold") : (Brush)FindResource("TextSub");
                    }
                    else
                    {
                        EstimatedSizeText.Text = $"Est. Size: {mbytes:F1} MB";
                        EstimatedSizeText.Foreground = (Brush)FindResource("AccentGold");
                    }
                }
                else
                {
                    EstimatedSizeText.Text = "";
                }
            }
        }

        private async void Send_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string rawName = OutputNameBox.Text.Trim();

                if (string.IsNullOrWhiteSpace(rawName))
                {
                    StatusHint.Text = "⚠  Please enter a filename.";
                    return;
                }

                string targetFormat = "";
                if (FormatMp3Radio.IsChecked == true) targetFormat = "mp3";
                else if (FormatWavRadio.IsChecked == true) targetFormat = "wav";
                else if (FormatAacRadio.IsChecked == true) targetFormat = "aac";
                else if (FormatFlacRadio.IsChecked == true) targetFormat = "flac";
                else if (FormatWmaRadio.IsChecked == true) targetFormat = "wma";

                string originalExt = Path.GetExtension(_fileName).ToLower();
                string typedExt    = Path.GetExtension(rawName).ToLower();

                string finalName;
                if (!string.IsNullOrEmpty(targetFormat))
                {
                    // If converting, force the new extension
                    finalName = Path.GetFileNameWithoutExtension(rawName) + "." + targetFormat;
                }
                else if (!string.IsNullOrEmpty(typedExt))
                {
                    finalName = rawName;
                }
                else
                {
                    finalName = rawName + originalExt;
                }

                if (_isEsp32Target)
                {
                    bool isLittleFs = true;
                    if (Application.Current.MainWindow is MainWindow mw)
                    {
                        isLittleFs = mw.GetEsp32RootPath() == "/lfs";
                    }
                    int maxLen = isLittleFs ? EspApi.MaxLittleFSFilenameLength : EspApi.MaxSDFilenameLength;
                    string fsName = isLittleFs ? "LittleFS" : "SD Card";
                    int byteLen = System.Text.Encoding.UTF8.GetByteCount(finalName);

                    if (finalName.Length > maxLen || byteLen > maxLen)
                    {
                        ModernMessageBox.Show(this, $"FILENAME TOO LONG FOR ESP32!\n\n" +
                                            $"The ESP32 ({fsName}) has a limit of {maxLen} characters per file.\n" +
                                            $"Your current name is {Math.Max(finalName.Length, byteLen)} characters.\n\n" +
                                            $"Please shorten the filename before processing.", 
                                            $"{fsName} Limit Warning", ModernMessageBox.IconType.Error);
                        return; // Stay in dialog
                    }
                }

                if (ConflictChecker != null && !ConflictChecker(finalName))
                    return;

                string newPath = Path.Combine(_targetDir, finalName);

                int targetSampleRate = 0;
                foreach (var child in SampleRateRadioPanel.Children)
                {
                    if (child is System.Windows.Controls.RadioButton rb && rb.IsChecked == true && rb.Tag is int rate)
                    {
                        targetSampleRate = rate;
                        break;
                    }
                }

                long targetBitrate = 0;
                foreach (System.Windows.Controls.RadioButton rb in BitrateRadioPanel.Children)
                {
                    if (rb.IsChecked == true && rb.Tag is long rate && rate > 0)
                    {
                        targetBitrate = rate;
                        break;
                    }
                }

                if (MixToMonoCheck.IsChecked == true || StripArtCheck.IsChecked == true || targetSampleRate > 0 || targetBitrate > 0 || !string.IsNullOrEmpty(targetFormat) || NormalizeVolumeCheck.IsChecked == true)
                {
                    if (FormatGroupBox != null) FormatGroupBox.IsEnabled = false;
                    MixToMonoCheck.IsEnabled = false;
                    StripArtCheck.IsEnabled = false;
                    SampleRateRadioPanel.IsEnabled = false;
                    BitrateRadioPanel.IsEnabled = false;
                    NormalizeVolumeCheck.IsEnabled = false;
                    OutputNameBox.IsEnabled = false;
                    Mouse.OverrideCursor = Cursors.Wait;
                    string originalContent = SendBtn.Content?.ToString() ?? "SENDING...";
                    SendBtn.Content = "PROCESSING...";
                    SendBtn.IsEnabled = false;

                    try
                    {
                        string ext = System.IO.Path.GetExtension(_sourcePath).TrimStart('.').ToLower();
                        if (ext == "m4a") ext = "mp4";
                        
                        string convertToFormat = string.IsNullOrEmpty(targetFormat) ? ext : targetFormat;

                        string uniqueTemp = Path.Combine(_targetDir, Guid.NewGuid().ToString() + "." + convertToFormat);

                        string inputFmt = ext == "wma" ? "asf" : ext;
                        await FFMpegArguments
                            .FromFileInput(_sourcePath, true, opt => opt.ForceFormat(inputFmt).WithCustomArgument("-probesize 100M"))
                            .OutputToFile(uniqueTemp, true, opt => {
                                if (!string.IsNullOrEmpty(targetFormat)) 
                                {
                                    string ffmpegFormat = targetFormat == "aac" ? "adts" : (targetFormat == "wma" ? "asf" : targetFormat);
                                    opt.ForceFormat(ffmpegFormat);
                                }

                                if (MixToMonoCheck.IsChecked == true) opt.WithCustomArgument("-ac 1");
                                if (StripArtCheck.IsChecked == true) opt.WithCustomArgument("-vn");
                                if (targetSampleRate > 0) opt.WithCustomArgument($"-ar {targetSampleRate}");
                                
                                long ffmpegBitrate = targetBitrate > 0 ? targetBitrate * 1000 : _originalBitrate;
                                if (convertToFormat == "mp3" || convertToFormat == "aac" || convertToFormat == "wma")
                                {
                                    if (ffmpegBitrate <= 0) ffmpegBitrate = 128000;
                                    if (ffmpegBitrate > 320000) ffmpegBitrate = 320000;
                                    opt.WithCustomArgument($"-b:a {ffmpegBitrate / 1000}k");
                                }
                                if (NormalizeVolumeCheck.IsChecked == true) opt.WithCustomArgument("-af loudnorm");
                            })
                            .ProcessAsynchronously();

                        // Now that conversion is done, safely move it to the final intended name
                        if (File.Exists(newPath)) File.Delete(newPath); // Clean up if replacing self or old file
                        File.Move(uniqueTemp, newPath);

                        // If the original _sourcePath wasn't the target newPath, and it was a temp file, delete it
                        if (!string.Equals(_sourcePath, newPath, StringComparison.OrdinalIgnoreCase) 
                            && _sourcePath.Contains("ESP32_FileDrop"))
                        {
                            try { File.Delete(_sourcePath); } catch { }
                        }
                    }
                    catch (Exception ex)
                    {
                        StatusHint.Text = "Conversion failed: " + ex.Message;
                        Mouse.OverrideCursor = null;
                        SendBtn.IsEnabled = true;
                        SendBtn.Content = originalContent;
                        if (FormatGroupBox != null) FormatGroupBox.IsEnabled = true;
                        MixToMonoCheck.IsEnabled = true;
                        StripArtCheck.IsEnabled = true;
                        SampleRateRadioPanel.IsEnabled = true;
                        BitrateRadioPanel.IsEnabled = true;
                        NormalizeVolumeCheck.IsEnabled = true;
                        OutputNameBox.IsEnabled = true;
                        return; // Halt sending
                    }
                    finally
                    {
                        Mouse.OverrideCursor = null;
                    }
                }
                else
                {
                    // No conversion: just copy/rename if the name changed
                    if (!string.Equals(_sourcePath, newPath, StringComparison.OrdinalIgnoreCase))
                    {
                        if (File.Exists(newPath)) File.Delete(newPath);
                        File.Copy(_sourcePath, newPath, overwrite: true);
                    }
                }

                ProcessedPath = newPath;
                this.DialogResult = true;
                this.Close();
            }
            catch (Exception ex)
            {
                StatusHint.Text = "Error: " + ex.Message;
                Mouse.OverrideCursor = null;
                SendBtn.IsEnabled = true;
                OutputNameBox.IsEnabled = true;
            }
        }

        private void OutputNameBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (_firstFocus)
            {
                // Select all on first focus so the user can immediately retype
                Dispatcher.BeginInvoke(new Action(() => OutputNameBox.SelectAll()));
                _firstFocus = false;
            }
        }

        private void MetaAlbumArt_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!string.IsNullOrEmpty(_tempImagePath) && System.IO.File.Exists(_tempImagePath))
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = _tempImagePath,
                        UseShellExecute = true
                    });
                }
                catch { }
            }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = false;
            this.Close();
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 1024)        return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
            return $"{bytes / (1024.0 * 1024):F2} MB";
        }
    }
}
