using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ESP32_Wrangler.Constants;

namespace ESP32_Wrangler
{
    public partial class VideoProcessorWindow : Window
    {
        private readonly string _sourcePath;
        private readonly string _originalFileName;
        private readonly string _intermediateDir;
        private readonly bool _isTargetEsp32;
        private readonly bool _isTargetSd;

        public Func<string, bool>? ConflictChecker { get; set; }
        public string? ProcessedPath { get; private set; }
        public string? ReroutedTargetEspPath { get; private set; }

        private DispatcherTimer? _playbackTimer;
        private bool _isPlaying = false;
        private double _totalDurationSec = 0;

        // Unified Timeline State (in seconds)
        private double _trimStartSec = 0;
        private double _trimEndSec = 0;
        private double _currentPlayheadSec = 0;

        private enum DragMode { None, Playhead, StartHandle, EndHandle }
        private DragMode _activeDragMode = DragMode.None;

        // Crop state
        private bool _isDraggingCrop = false;
        private bool _isResizingCrop = false;
        private Point _dragStartPos;
        private Rect _cropRect;

        // FFmpeg process tracking for clean cancellation
        private Process? _activeFfmpegProcess;
        private bool _isAborted = false;

        private int _originalWidth = 0;
        private int _originalHeight = 0;
        private double _sourceFps = 30.0;
        private bool _isSourceMjpegAvi = false;
        private bool _userModified = false;

        // 2-Phase Progress & Upload Support
        public Func<string, IProgress<Services.TransferProgressReport>, CancellationToken, Task<bool>>? UploadHandler { get; set; }
        private CancellationTokenSource? _uploadCts;
        public bool UploadSucceeded { get; private set; } = false;

        // Session Memory (remembers user choices across opens in this application session)
        private static bool _hasSessionSettings = false;
        private static string _sessionResolutionTag = "320x240";
        private static string _sessionCustomW = "320";
        private static string _sessionCustomH = "240";
        private static bool _sessionLockAspect = true;
        private static string _sessionQualityTag = "5";
        private static string _sessionFpsTag = "20";
        private static bool _sessionStripAudio = true;
        private static bool _sessionVibrance = true;
        private static bool _sessionForceSar = true;

        public VideoProcessorWindow(
            string sourcePath,
            string originalFileName,
            string intermediateDir,
            bool isTargetEsp32,
            bool isTargetSd)
        {
            InitializeComponent();
            PreviewKeyDown += VideoProcessorWindow_PreviewKeyDown;

            _sourcePath = sourcePath;
            _originalFileName = originalFileName;
            _intermediateDir = intermediateDir;
            _isTargetEsp32 = isTargetEsp32;
            _isTargetSd = isTargetSd;

            _isSourceMjpegAvi = Path.GetExtension(_sourcePath).Equals(".avi", StringComparison.OrdinalIgnoreCase);

            PopulateResolutions();
            InitializeDefaultFilename();
            RestoreSessionSettings();
            UpdateActionButtonLabel();

            Title = $"Video File Processor — {Path.GetFileName(_sourcePath)}";
        }

        private void PopulateResolutions()
        {
            ResolutionCombo.Items.Clear();

            // Sorted from smallest to largest resolution pairs
            ResolutionCombo.Items.Add(new ComboBoxItem { Content = "128 x 160 (Portrait)", Tag = "128x160" });
            ResolutionCombo.Items.Add(new ComboBoxItem { Content = "160 x 128 (Landscape)", Tag = "160x128" });
            ResolutionCombo.Items.Add(new ComboBoxItem { Content = "180 x 320 (Portrait 9:16)", Tag = "180x320" });
            ResolutionCombo.Items.Add(new ComboBoxItem { Content = "320 x 180 (Landscape 16:9)", Tag = "320x180" });
            ResolutionCombo.Items.Add(new ComboBoxItem { Content = "240 x 240 (Square)", Tag = "240x240" });
            ResolutionCombo.Items.Add(new ComboBoxItem { Content = "240 x 320 (Portrait)", Tag = "240x320" });
            ResolutionCombo.Items.Add(new ComboBoxItem { Content = "320 x 240 (Landscape)", Tag = "320x240", IsSelected = true });
            ResolutionCombo.Items.Add(new ComboBoxItem { Content = "272 x 480 (Portrait 9:16)", Tag = "272x480" });
            ResolutionCombo.Items.Add(new ComboBoxItem { Content = "480 x 272 (Landscape 16:9)", Tag = "480x272" });
            ResolutionCombo.Items.Add(new ComboBoxItem { Content = "320 x 480 (Portrait)", Tag = "320x480" });
            ResolutionCombo.Items.Add(new ComboBoxItem { Content = "480 x 320 (Landscape)", Tag = "480x320" });
            ResolutionCombo.Items.Add(new ComboBoxItem { Content = "480 x 480 (Square)", Tag = "480x480" });
            ResolutionCombo.Items.Add(new ComboBoxItem { Content = "Custom...", Tag = "custom" });
        }

        private void InitializeDefaultFilename()
        {
            string baseName = Path.GetFileNameWithoutExtension(_originalFileName);
            string safeName = Regex.Replace(baseName, @"[^a-zA-Z0-9_\-\.]", "_");
            OutputFileNameBox.Text = safeName + ".avi";
        }

        private void RestoreSessionSettings()
        {
            if (!_hasSessionSettings) return;

            // Restore Resolution
            if (!string.IsNullOrEmpty(_sessionResolutionTag))
            {
                bool found = false;
                foreach (ComboBoxItem item in ResolutionCombo.Items)
                {
                    if (item.Tag?.ToString() == _sessionResolutionTag)
                    {
                        item.IsSelected = true;
                        found = true;
                        break;
                    }
                }
                if (!found && _sessionResolutionTag == "custom")
                {
                    ResolutionCombo.SelectedIndex = ResolutionCombo.Items.Count - 1;
                    WidthBox.Text = _sessionCustomW;
                    HeightBox.Text = _sessionCustomH;
                }
            }

            // Restore Lock Aspect
            LockAspectCheck.IsChecked = _sessionLockAspect;

            // Restore Quality
            foreach (ComboBoxItem item in QualityCombo.Items)
            {
                if (item.Tag?.ToString() == _sessionQualityTag)
                {
                    item.IsSelected = true;
                    break;
                }
            }

            // Restore FPS
            foreach (ComboBoxItem item in FpsCombo.Items)
            {
                if (item.Tag?.ToString() == _sessionFpsTag)
                {
                    item.IsSelected = true;
                    break;
                }
            }

            // Restore Audio Mode
            AudioStripRadio.IsChecked = _sessionStripAudio;
            AudioPreserveRadio.IsChecked = !_sessionStripAudio;

            // Restore Checkboxes
            VibranceCheck.IsChecked = _sessionVibrance;
            ForceSarCheck.IsChecked = _sessionForceSar;
        }

        private void SaveSessionSettings()
        {
            if (!IsLoaded) return;
            if (ResolutionCombo == null || WidthBox == null || HeightBox == null) return;

            _hasSessionSettings = true;
            if (ResolutionCombo.SelectedItem is ComboBoxItem resItem)
            {
                _sessionResolutionTag = resItem.Tag?.ToString() ?? "320x240";
            }
            _sessionCustomW = WidthBox.Text ?? "320";
            _sessionCustomH = HeightBox.Text ?? "240";
            _sessionLockAspect = LockAspectCheck?.IsChecked == true;

            if (QualityCombo?.SelectedItem is ComboBoxItem qItem)
            {
                _sessionQualityTag = qItem.Tag?.ToString() ?? "5";
            }

            if (FpsCombo?.SelectedItem is ComboBoxItem fItem)
            {
                _sessionFpsTag = fItem.Tag?.ToString() ?? "20";
            }

            _sessionStripAudio = AudioStripRadio?.IsChecked == true;
            _sessionVibrance = VibranceCheck?.IsChecked == true;
            _sessionForceSar = ForceSarCheck?.IsChecked == true;
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            PlayerStatusBadge.Visibility = Visibility.Visible;
            PlayerStatusText.Text = "Loading Preview...";

            // Setup playback ticker
            _playbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _playbackTimer.Tick += PlaybackTimer_Tick;

            // Load video in MediaElement
            try
            {
                Player.Source = new Uri(_sourcePath);
                Player.Play();
                Player.Pause(); // Pre-rolls the first frame onto screen
            }
            catch (Exception ex)
            {
                PlayerStatusText.Text = "Preview Error: " + ex.Message;
            }
        }

        private void Player_MediaOpened(object sender, RoutedEventArgs e)
        {
            PlayerStatusBadge.Visibility = Visibility.Collapsed;

            if (Player.NaturalDuration.HasTimeSpan)
            {
                _totalDurationSec = Player.NaturalDuration.TimeSpan.TotalSeconds;
                if (_totalDurationSec <= 0) _totalDurationSec = 1.0;

                _trimStartSec = 0;
                _trimEndSec = _totalDurationSec;
                _currentPlayheadSec = 0;

                TrimStartBox.Text = FormatSeconds(0);
                TrimEndBox.Text = FormatSeconds(_totalDurationSec);
                UpdateTrimDuration();
                UpdateTimecodeText(0, _totalDurationSec);

                _originalWidth = Player.NaturalVideoWidth;
                _originalHeight = Player.NaturalVideoHeight;

                if (SourceResolutionText != null)
                {
                    SourceResolutionText.Text = $"Input: {_originalWidth} × {_originalHeight} px";
                }

                // Auto-match resolution preset to source dimensions / orientation if no prior session setting
                if (!_hasSessionSettings)
                {
                    AutoSelectPreset(Player.NaturalVideoWidth, Player.NaturalVideoHeight);
                }
                ResetCropBox();
                UpdateTimelineVisuals();
                UpdateActionButtonLabel();

                _ = ProbeVideoMetadataAsync();
            }
        }

        private async Task ProbeVideoMetadataAsync()
        {
            try
            {
                string ffprobePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg", "ffprobe.exe");
                if (!File.Exists(ffprobePath))
                {
                    ffprobePath = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "ffmpeg", "ffprobe.exe"));
                }

                if (!File.Exists(ffprobePath) || !File.Exists(_sourcePath)) return;

                var psi = new ProcessStartInfo
                {
                    FileName = ffprobePath,
                    Arguments = $"-v error -select_streams v:0 -show_entries stream=width,height,avg_frame_rate,r_frame_rate -of csv=p=0:s=x \"{_sourcePath}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true
                };

                using var proc = Process.Start(psi);
                if (proc == null) return;

                string output = await proc.StandardOutput.ReadToEndAsync();
                await proc.WaitForExitAsync();

                if (!string.IsNullOrWhiteSpace(output))
                {
                    // Output format: widthxheightxavg_fpsxr_fps e.g. 1920x1080x24/1x24/1
                    var parts = output.Trim().Split('x');
                    int w = 0, h = 0;
                    double fps = 0;

                    if (parts.Length >= 2)
                    {
                        int.TryParse(parts[0], out w);
                        int.TryParse(parts[1], out h);
                    }

                    // Look for frame rate fraction
                    for (int i = 2; i < parts.Length; i++)
                    {
                        var ratePart = parts[i].Trim();
                        if (ratePart.Contains('/'))
                        {
                            var fraction = ratePart.Split('/');
                            if (fraction.Length == 2 &&
                                double.TryParse(fraction[0], NumberStyles.Any, CultureInfo.InvariantCulture, out double num) &&
                                double.TryParse(fraction[1], NumberStyles.Any, CultureInfo.InvariantCulture, out double den) &&
                                den > 0)
                            {
                                fps = num / den;
                                if (fps > 0) break;
                            }
                        }
                        else if (double.TryParse(ratePart, NumberStyles.Any, CultureInfo.InvariantCulture, out double directFps) && directFps > 0)
                        {
                            fps = directFps;
                            break;
                        }
                    }

                    Dispatcher.Invoke(() =>
                    {
                        if (w > 0 && h > 0 && SourceResolutionText != null)
                        {
                            SourceResolutionText.Text = $"Input: {w} × {h} px";
                        }
                        if (fps > 0)
                        {
                            _sourceFps = fps;
                            if (SourceFpsText != null)
                            {
                                SourceFpsText.Text = (fps % 1 == 0) ? $"{fps:F0} fps" : $"{fps:F2} fps";
                            }
                        }
                    });
                }
            }
            catch { }
        }

        private void Player_MediaFailed(object? sender, ExceptionRoutedEventArgs e)
        {
            PlayerStatusBadge.Visibility = Visibility.Visible;
            PlayerStatusText.Text = "Codec preview unavailable. Video will still convert via FFmpeg.";
        }

        private void AutoSelectPreset(int srcW, int srcH)
        {
            if (srcW <= 0 || srcH <= 0) return;

            string targetTag = $"{srcW}x{srcH}";
            foreach (ComboBoxItem item in ResolutionCombo.Items)
            {
                if (item.Tag?.ToString() == targetTag)
                {
                    item.IsSelected = true;
                    return;
                }
            }

            if (srcW >= srcH)
            {
                double ratio = (double)srcW / srcH;
                if (ratio >= 1.6) SelectTag("320x180");
                else SelectTag("320x240");
            }
            else
            {
                double ratio = (double)srcH / srcW;
                if (ratio >= 1.6) SelectTag("180x320");
                else SelectTag("240x320");
            }
        }

        private void SelectTag(string tag)
        {
            foreach (ComboBoxItem item in ResolutionCombo.Items)
            {
                if (item.Tag?.ToString() == tag)
                {
                    item.IsSelected = true;
                    return;
                }
            }
        }

        // --- PLAYBACK ENGINE ---

        private void PlaybackTimer_Tick(object? sender, EventArgs e)
        {
            if (_activeDragMode == DragMode.None && _totalDurationSec > 0)
            {
                double curSec = Player.Position.TotalSeconds;

                // Loop playback inside trim range
                if (curSec >= _trimEndSec || curSec < _trimStartSec)
                {
                    Player.Position = TimeSpan.FromSeconds(_trimStartSec);
                    curSec = _trimStartSec;
                }

                _currentPlayheadSec = curSec;
                UpdateTimelineVisuals();
                UpdateTimecodeText(curSec, _totalDurationSec);
            }
        }

        private void PlayPauseBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isPlaying)
            {
                Player.Pause();
                _playbackTimer?.Stop();
                PlayPauseBtn.Content = "▶ Play";
                _isPlaying = false;
            }
            else
            {
                if (Player.Position.TotalSeconds >= _trimEndSec || Player.Position.TotalSeconds < _trimStartSec)
                {
                    Player.Position = TimeSpan.FromSeconds(_trimStartSec);
                }
                Player.Play();
                _playbackTimer?.Start();
                PlayPauseBtn.Content = "⏸ Pause";
                _isPlaying = true;
            }
        }

        private void VideoProcessorWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // Do not intercept arrow keys if user is currently typing in an editable TextBox
            if (Keyboard.FocusedElement is TextBox tb && !tb.IsReadOnly) return;

            if (e.Key == Key.Left || e.Key == Key.Right)
            {
                if (_totalDurationSec <= 0) return;

                // Pause if playing
                if (_isPlaying)
                {
                    Player.Pause();
                    _playbackTimer?.Stop();
                    PlayPauseBtn.Content = "▶ Play";
                    _isPlaying = false;
                }

                double stepFps = _sourceFps > 0 ? _sourceFps : 30.0;
                double frameSec = 1.0 / stepFps;
                int frameMultiplier = (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) ? 5 : 1;
                double deltaSec = frameSec * frameMultiplier;

                if (e.Key == Key.Left) deltaSec = -deltaSec;

                double targetSec = Math.Clamp(_currentPlayheadSec + deltaSec, _trimStartSec, _trimEndSec);
                _currentPlayheadSec = targetSec;
                Player.Position = TimeSpan.FromSeconds(targetSec);
                UpdateTimecodeText(targetSec, _totalDurationSec);
                UpdateTimelineVisuals();

                e.Handled = true;
            }
        }

        // --- UNIFIED TIMELINE INTERACTION ---

        private void TimelineCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateTimelineVisuals();
        }

        private double SecToX(double sec)
        {
            if (_totalDurationSec <= 0) return 0;
            double trackW = Math.Max(10, TimelineCanvas.ActualWidth - 20);
            return 10 + (sec / _totalDurationSec) * trackW;
        }

        private double XToSec(double x)
        {
            double trackW = Math.Max(10, TimelineCanvas.ActualWidth - 20);
            double clampedX = Math.Clamp(x - 10, 0, trackW);
            return (clampedX / trackW) * _totalDurationSec;
        }

        private void UpdateTimelineVisuals()
        {
            if (TimelineCanvas == null || TimelineTrack == null || _totalDurationSec <= 0) return;

            double trackW = Math.Max(10, TimelineCanvas.ActualWidth - 20);
            TimelineTrack.Width = trackW;
            Canvas.SetLeft(TimelineTrack, 10);

            double startX = SecToX(_trimStartSec);
            double endX = SecToX(_trimEndSec);
            double playheadX = SecToX(_currentPlayheadSec);

            // Position Start & End Handles
            Canvas.SetLeft(StartHandle, startX - StartHandle.ActualWidth + 4);
            Canvas.SetLeft(EndHandle, endX - 4);

            // Active region bar between Start and End
            Canvas.SetLeft(ActiveRegionRect, startX);
            ActiveRegionRect.Width = Math.Max(4, endX - startX);

            // Position Playhead
            Canvas.SetLeft(PlayheadHandle, playheadX - (PlayheadHandle.ActualWidth / 2.0));
        }

        private void TimelineCanvas_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_totalDurationSec <= 0) return;
            Point pt = e.GetPosition(TimelineCanvas);

            double startX = SecToX(_trimStartSec);
            double endX = SecToX(_trimEndSec);
            double playheadX = SecToX(_currentPlayheadSec);

            // 1. Playhead priority (top pointer or needle line within 10px)
            // If clicking top header area (Y <= 20) anywhere near playhead, or needle line
            bool hitTopPointer = pt.Y <= 22 && Math.Abs(pt.X - playheadX) <= 14;
            bool hitPlayhead = Math.Abs(pt.X - playheadX) <= 9;

            if (hitTopPointer || hitPlayhead)
            {
                _activeDragMode = DragMode.Playhead;
                TimelineCanvas.CaptureMouse();
                return;
            }

            // 2. Start Handle bracket [ (left of startX)
            if (pt.X >= (startX - 22) && pt.X <= (startX + 6))
            {
                _activeDragMode = DragMode.StartHandle;
                TimelineCanvas.CaptureMouse();
                return;
            }

            // 3. End Handle bracket ] (right of endX)
            if (pt.X >= (endX - 6) && pt.X <= (endX + 22))
            {
                _activeDragMode = DragMode.EndHandle;
                TimelineCanvas.CaptureMouse();
                return;
            }

            // 4. Clicked on track: scrub playhead directly to clicked point (clamped between start and end)
            _activeDragMode = DragMode.Playhead;
            TimelineCanvas.CaptureMouse();

            double clickedSec = Math.Clamp(XToSec(pt.X), _trimStartSec, _trimEndSec);
            _currentPlayheadSec = clickedSec;
            Player.Position = TimeSpan.FromSeconds(clickedSec);
            UpdateTimecodeText(clickedSec, _totalDurationSec);
            UpdateTimelineVisuals();
        }

        private void TimelineCanvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (_activeDragMode == DragMode.None || _totalDurationSec <= 0) return;

            Point pt = e.GetPosition(TimelineCanvas);
            double sec = XToSec(pt.X);
            const double minGap = 0.5;

            if (_activeDragMode == DragMode.StartHandle)
            {
                // Clamp and stop: cannot cross End thumb OR push the scrub cursor
                double maxAllowed = Math.Min(_trimEndSec - minGap, _currentPlayheadSec);
                _trimStartSec = Math.Clamp(sec, 0, maxAllowed);
                TrimStartBox.Text = FormatSeconds(_trimStartSec);
                UpdateTrimDuration();
            }
            else if (_activeDragMode == DragMode.EndHandle)
            {
                // Clamp and stop: cannot cross Start thumb OR push the scrub cursor
                double minAllowed = Math.Max(_trimStartSec + minGap, _currentPlayheadSec);
                _trimEndSec = Math.Clamp(sec, minAllowed, _totalDurationSec);
                TrimEndBox.Text = FormatSeconds(_trimEndSec);
                UpdateTrimDuration();
            }
            else if (_activeDragMode == DragMode.Playhead)
            {
                // Scrubber moves strictly between Start and End
                _currentPlayheadSec = Math.Clamp(sec, _trimStartSec, _trimEndSec);
                Player.Position = TimeSpan.FromSeconds(_currentPlayheadSec);
                UpdateTimecodeText(_currentPlayheadSec, _totalDurationSec);
            }

            UpdateTimelineVisuals();
        }

        private void TimelineCanvas_MouseUp(object sender, MouseButtonEventArgs e)
        {
            _activeDragMode = DragMode.None;
            TimelineCanvas.ReleaseMouseCapture();
        }

        private void UpdateTrimDuration()
        {
            double dur = Math.Max(0, _trimEndSec - _trimStartSec);
            if (TrimDurationText != null) TrimDurationText.Text = FormatSeconds(dur);
            UpdateEstimatedOutput(dur);
        }

        private void TrimBox_LostFocus(object sender, RoutedEventArgs e)
        {
            double s = ParseSeconds(TrimStartBox.Text);
            double end = ParseSeconds(TrimEndBox.Text);

            if (s >= 0 && end > s + 0.5 && end <= _totalDurationSec)
            {
                _trimStartSec = s;
                _trimEndSec = end;
                _currentPlayheadSec = Math.Clamp(_currentPlayheadSec, _trimStartSec, _trimEndSec);
                Player.Position = TimeSpan.FromSeconds(_currentPlayheadSec);
                UpdateTimelineVisuals();
                UpdateTrimDuration();
            }
            else
            {
                TrimStartBox.Text = FormatSeconds(_trimStartSec);
                TrimEndBox.Text = FormatSeconds(_trimEndSec);
            }
        }

        private void UpdateTimecodeText(double cur, double total)
        {
            TimecodeText.Text = $"{FormatSeconds(cur)} / {FormatSeconds(total)}";
        }

        private string FormatSeconds(double sec)
        {
            TimeSpan t = TimeSpan.FromSeconds(sec);
            return string.Format("{0:D2}:{1:D2}.{2:D2}", (int)t.TotalMinutes, t.Seconds, t.Milliseconds / 10);
        }

        private double ParseSeconds(string text)
        {
            var parts = text.Split(':');
            if (parts.Length == 2 && double.TryParse(parts[0], out double m) && double.TryParse(parts[1], NumberStyles.Any, CultureInfo.InvariantCulture, out double s))
            {
                return (m * 60.0) + s;
            }
            return -1;
        }

        // --- CROP BOX LOGIC ---

        private void PreviewContainer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateCropCanvasSize();
            ResetCropBox();
        }

        private void UpdateCropCanvasSize()
        {
            if (Player == null || CropCanvas == null || PreviewContainer == null) return;
            double containerW = PreviewContainer.ActualWidth;
            double containerH = PreviewContainer.ActualHeight;
            double videoW = Player.NaturalVideoWidth;
            double videoH = Player.NaturalVideoHeight;

            if (containerW <= 0 || containerH <= 0 || videoW <= 0 || videoH <= 0)
            {
                CropCanvas.Width = containerW > 0 ? containerW : 320;
                CropCanvas.Height = containerH > 0 ? containerH : 240;
                return;
            }

            double scale = Math.Min(containerW / videoW, containerH / videoH);
            CropCanvas.Width = Math.Floor(videoW * scale);
            CropCanvas.Height = Math.Floor(videoH * scale);
        }

        private void ResetCrop_Click(object sender, RoutedEventArgs e)
        {
            ResetCropBox();
        }

        private void ResetCropBox()
        {
            UpdateCropCanvasSize();

            double canvasW = CropCanvas.Width;
            double canvasH = CropCanvas.Height;
            if (canvasW <= 0) canvasW = 320;
            if (canvasH <= 0) canvasH = 240;

            GetTargetDimensions(out int targetW, out int targetH);
            double targetAspect = (double)targetW / targetH;

            double cropW, cropH;
            if (LockAspectCheck?.IsChecked == true)
            {
                cropW = canvasW;
                cropH = cropW / targetAspect;
                if (cropH > canvasH)
                {
                    cropH = canvasH;
                    cropW = cropH * targetAspect;
                }
            }
            else
            {
                cropW = canvasW;
                cropH = canvasH;
            }

            double left = (canvasW - cropW) / 2.0;
            double top = (canvasH - cropH) / 2.0;

            SetCropBounds(new Rect(left, top, cropW, cropH));
        }

        private void SetCropBounds(Rect r)
        {
            _cropRect = r;
            Canvas.SetLeft(CropBox, r.Left);
            Canvas.SetTop(CropBox, r.Top);
            CropBox.Width = Math.Max(20, r.Width);
            CropBox.Height = Math.Max(20, r.Height);

            UpdateCropInfoReadout();
        }

        private void UpdateCropInfoReadout()
        {
            if (CropAreaText == null || Player == null) return;

            CalculateVideoCrop(out int cropW, out int cropH, out int cropX, out int cropY);
            CropAreaText.Text = $"Crop: {cropW} × {cropH}";
        }

        private void CropCanvas_MouseDown(object sender, MouseButtonEventArgs e)
        {
            Point pt = e.GetPosition(CropCanvas);
            _dragStartPos = pt;

            Point gripPt = e.GetPosition(CropResizeGrip);
            if (gripPt.X >= 0 && gripPt.X <= CropResizeGrip.ActualWidth &&
                gripPt.Y >= 0 && gripPt.Y <= CropResizeGrip.ActualHeight)
            {
                _isResizingCrop = true;
                CropCanvas.CaptureMouse();
                return;
            }

            if (_cropRect.Contains(pt))
            {
                _isDraggingCrop = true;
                CropCanvas.CaptureMouse();
            }
        }

        private void CropCanvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_isDraggingCrop && !_isResizingCrop) return;

            Point cur = e.GetPosition(CropCanvas);
            double dx = cur.X - _dragStartPos.X;
            double dy = cur.Y - _dragStartPos.Y;
            _dragStartPos = cur;

            double maxW = CropCanvas.ActualWidth;
            double maxH = CropCanvas.ActualHeight;

            if (_isDraggingCrop)
            {
                double newL = Math.Clamp(_cropRect.Left + dx, 0, maxW - _cropRect.Width);
                double newT = Math.Clamp(_cropRect.Top + dy, 0, maxH - _cropRect.Height);
                SetCropBounds(new Rect(newL, newT, _cropRect.Width, _cropRect.Height));
            }
            else if (_isResizingCrop)
            {
                double maxCropW = maxW - _cropRect.Left;
                double maxCropH = maxH - _cropRect.Top;

                double newW = Math.Clamp(_cropRect.Width + dx, 30, maxCropW);
                double newH = _cropRect.Height + dy;

                if (LockAspectCheck.IsChecked == true)
                {
                    GetTargetDimensions(out int targetW, out int targetH);
                    double aspect = (double)targetW / targetH;
                    newH = newW / aspect;

                    if (newH > maxCropH)
                    {
                        newH = maxCropH;
                        newW = newH * aspect;
                    }
                }
                else
                {
                    newH = Math.Clamp(newH, 30, maxCropH);
                }

                SetCropBounds(new Rect(_cropRect.Left, _cropRect.Top, newW, newH));
            }
        }

        private void CropCanvas_MouseUp(object sender, MouseButtonEventArgs e)
        {
            _isDraggingCrop = false;
            _isResizingCrop = false;
            CropCanvas.ReleaseMouseCapture();
        }

        private void LockAspect_Changed(object sender, RoutedEventArgs e)
        {
            if (IsLoaded) ResetCropBox();
        }

        private void ResolutionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (WidthBox == null || HeightBox == null) return;
            if (ResolutionCombo.SelectedItem is ComboBoxItem item)
            {
                string tag = item.Tag?.ToString() ?? "";
                bool isCustom = (tag == "custom");

                // Lock boxes for presets, unlock for custom
                WidthBox.IsEnabled = isCustom;
                HeightBox.IsEnabled = isCustom;

                if (!isCustom && tag.Contains("x"))
                {
                    var parts = tag.Split('x');
                    WidthBox.Text = parts[0];
                    HeightBox.Text = parts[1];
                }
                else if (isCustom && IsLoaded)
                {
                    WidthBox.Focus();
                    WidthBox.SelectAll();
                }

                if (IsLoaded) ResetCropBox();
            }
            SettingChanged_Trigger(sender, e);
        }

        private void CustomDimension_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (WidthBox == null || HeightBox == null) return;
            SettingChanged_Trigger(sender, e);
        }

        private void QualityCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (QualityCombo?.SelectedItem is ComboBoxItem item && BufferWarningBadge != null)
            {
                int q = int.Parse(item.Tag?.ToString() ?? "5");
                BufferWarningBadge.Visibility = (q == 3) ? Visibility.Visible : Visibility.Collapsed;
            }
            SettingChanged_Trigger(sender, e);
        }

        private void GetTargetDimensions(out int w, out int h)
        {
            w = 320;
            h = 240;
            if (WidthBox != null) int.TryParse(WidthBox.Text, out w);
            if (HeightBox != null) int.TryParse(HeightBox.Text, out h);
            if (w <= 0) w = 320;
            if (h <= 0) h = 240;

            // Enforce even dimensions for YUV420p
            w = (w / 2) * 2;
            h = (h / 2) * 2;
        }

        private void SettingChanged_Trigger(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            _userModified = true;
            SaveSessionSettings();
            UpdateActionButtonLabel();
            UpdateEstimatedOutput(_trimEndSec - _trimStartSec);
        }

        private bool IsVideoModified()
        {
            if (!_isSourceMjpegAvi) return true; // non-avi (e.g. mp4, mkv, mov) must always convert
            if (_userModified) return true;

            // Trim modified?
            if (_totalDurationSec > 0)
            {
                if (_trimStartSec > 0.05 || Math.Abs(_trimEndSec - _totalDurationSec) > 0.1)
                    return true;
            }

            // Resolution changed?
            if (_originalWidth > 0 && _originalHeight > 0)
            {
                GetTargetDimensions(out int tw, out int th);
                if (tw != _originalWidth || th != _originalHeight)
                    return true;
            }

            // Crop applied?
            if (_cropRect.Width > 0 && _cropRect.Height > 0)
            {
                if (CropCanvas != null && (_cropRect.Width < CropCanvas.ActualWidth - 4 || _cropRect.Height < CropCanvas.ActualHeight - 4))
                    return true;
            }

            return false;
        }

        private void UpdateActionButtonLabel()
        {
            if (ActionBtn == null) return;

            bool isModified = IsVideoModified();
            string action = isModified ? "CONVERT" : "COPY";
            string target = _isTargetEsp32 ? "TO ESP32" : "TO PC";

            ActionBtn.Content = $"{action} {target}";
        }

        private void UpdateEstimatedOutput(double durSec)
        {
            if (SummaryInfoText == null) return;
            int fps = 20;
            if (FpsCombo?.SelectedItem is ComboBoxItem fItem) int.TryParse(fItem.Tag?.ToString(), out fps);
            if (fps <= 0) fps = 20;

            int totalFrames = (int)(durSec * fps);
            int q = 5;
            if (QualityCombo?.SelectedItem is ComboBoxItem qItem) int.TryParse(qItem.Tag?.ToString(), out q);

            double avgKb = (q == 3) ? 19.5 : (q == 5) ? 13.5 : (q == 7) ? 8.5 : (q == 8) ? 7.5 : 6.0;
            double totalMb = (totalFrames * avgKb) / 1024.0;

            SummaryInfoText.Text = $"Estimated: ~{totalFrames:N0} frames | ~{totalMb:F1} MB | Target: Active Folder";
        }

        // --- CONVERSION PIPELINE ---

        private async void ActionBtn_Click(object sender, RoutedEventArgs e)
        {
            string outName = OutputFileNameBox.Text.Trim();
            if (string.IsNullOrEmpty(outName)) outName = "video.avi";
            if (!outName.EndsWith(".avi", StringComparison.OrdinalIgnoreCase)) outName += ".avi";

            if (_isTargetEsp32)
            {
                bool isLittleFs = !_isTargetSd;
                int maxLen = isLittleFs ? EspApi.MaxLittleFSFilenameLength : EspApi.MaxSDFilenameLength;
                string fsName = isLittleFs ? "LittleFS" : "SD Card";
                int byteLen = System.Text.Encoding.UTF8.GetByteCount(outName);

                if (outName.Length > maxLen || byteLen > maxLen)
                {
                    ModernMessageBox.Show(this, $"FILENAME TOO LONG FOR ESP32!\n\n" +
                                    $"The ESP32 ({fsName}) has a limit of {maxLen} characters per file.\n" +
                                    $"Your current name is {Math.Max(outName.Length, byteLen)} characters.\n\n" +
                                    $"Please shorten the filename before converting.",
                                    $"{fsName} Limit Warning", ModernMessageBox.IconType.Error);
                    return;
                }
            }

            if (ConflictChecker != null && !ConflictChecker(outName)) return;

            // LittleFS capacity check: video cannot exceed LittleFS flash storage
            if (_isTargetEsp32 && !_isTargetSd)
            {
                double durSec = _trimEndSec - _trimStartSec;
                int fps = 20;
                if (FpsCombo.SelectedItem is ComboBoxItem fItem) int.TryParse(fItem.Tag?.ToString(), out fps);
                int totalFrames = (int)(durSec * fps);
                int q = 5;
                if (QualityCombo.SelectedItem is ComboBoxItem qItem) int.TryParse(qItem.Tag?.ToString(), out q);
                double totalBytes = totalFrames * ((q == 3) ? 20000 : (q == 5) ? 14000 : 9000);

                if (totalBytes > 800 * 1024)
                {
                    ModernMessageBox.Show(this,
                        $"This converted video (~{totalBytes / 1048576.0:F1} MB) will not fit in LittleFS flash.\n\nPlease convert the file to your SD Card, or convert to a PC folder instead.\n(To convert to a PC folder, use right-click menu 'Convert video to avi')",
                        "LittleFS Storage Notice", ModernMessageBox.IconType.Error);
                    DialogResult = false;
                    return;
                }
            }

            bool isModified = IsVideoModified();

            // Direct Copy optimization when file is already compliant AVI and untouched
            if (!isModified)
            {
                string copyDest = Path.Combine(_intermediateDir, outName);
                try
                {
                    if (!copyDest.Equals(_sourcePath, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Copy(_sourcePath, copyDest, true);
                    }
                    ProcessedPath = copyDest;
                    DialogResult = true;
                    return;
                }
                catch (Exception ex)
                {
                    ModernMessageBox.Show(this, "Failed to copy video: " + ex.Message, "Error", ModernMessageBox.IconType.Error);
                    return;
                }
            }

            string destPath = Path.Combine(_intermediateDir, outName);
            bool success = await RunFfmpegAsync(destPath);
            if (!success || !File.Exists(destPath))
            {
                ProgressOverlay.Visibility = Visibility.Collapsed;
                return;
            }

            ProcessedPath = destPath;

            // Phase 2: If target is ESP32 and UploadHandler is supplied, upload directly while keeping dialog open
            if (_isTargetEsp32 && UploadHandler != null)
            {
                bool uploadOk = await RunPhase2UploadAsync(destPath);
                if (uploadOk)
                {
                    UploadSucceeded = true;
                    ProgressTitleText.Text = "Completed Successfully!";
                    ProgressDetailText.Text = "Video converted and transferred to ESP32.";
                    ProgressDetailText.Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("SuccessBrush");
                    ProgressOkBtn.IsEnabled = true;
                    ProgressOkBtn.Focus();
                }
                else
                {
                    ProgressOverlay.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                // Local PC conversion completed
                ProgressTitleText.Text = "Conversion Complete!";
                ProgressDetailText.Text = "Video converted to PC folder.";
                ProgressDetailText.Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("SuccessBrush");
                ProgressOkBtn.IsEnabled = true;
                ProgressOkBtn.Focus();
            }
        }

        private async Task<bool> RunPhase2UploadAsync(string filePath)
        {
            Phase2Panel.Visibility = Visibility.Visible;
            TransferProgressBar.Value = 0;
            Phase2PercentText.Text = "0%";
            TransferStatusText.Text = "Initiating ESP32 upload...";
            ProgressDetailText.Text = $"File: {Path.GetFileName(filePath)} ({new FileInfo(filePath).Length / 1024.0:F1} KB)";

            _uploadCts = new CancellationTokenSource();

            var progress = new Progress<Services.TransferProgressReport>(report =>
            {
                Dispatcher.Invoke(() =>
                {
                    if (report.IsIndeterminate)
                    {
                        TransferProgressBar.IsIndeterminate = true;
                        Phase2PercentText.Text = "...";
                    }
                    else
                    {
                        TransferProgressBar.IsIndeterminate = false;
                        TransferProgressBar.Value = report.Percent;
                        Phase2PercentText.Text = $"{report.Percent:F0}%";
                    }
                    TransferStatusText.Text = report.Status;
                });
            });

            try
            {
                bool ok = await UploadHandler!(filePath, progress, _uploadCts.Token);
                if (ok)
                {
                    TransferProgressBar.Value = 100;
                    Phase2PercentText.Text = "100%";
                    TransferStatusText.Text = "Upload complete!";
                    await Task.Delay(400); // Brief pause so user can see completion
                    return true;
                }
                return false;
            }
            catch (OperationCanceledException)
            {
                TransferStatusText.Text = "Upload aborted.";
                return false;
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, "Upload Error: " + ex.Message, "Upload Failed", ModernMessageBox.IconType.Error);
                return false;
            }
            finally
            {
                _uploadCts?.Dispose();
                _uploadCts = null;
            }
        }

        private async Task<bool> RunFfmpegAsync(string outputPath)
        {
            GetTargetDimensions(out int outW, out int outH);
            CalculateVideoCrop(out int cropW, out int cropH, out int cropX, out int cropY);

            // Stop player to release file lock
            Player.Stop();
            _playbackTimer?.Stop();
            Player.Source = null;
            Player.Close();
            GC.Collect();
            GC.WaitForPendingFinalizers();

            ProgressOkBtn.IsEnabled = false;
            ProgressOverlay.Visibility = Visibility.Visible;
            ConversionProgressBar.Value = 0;
            Phase1PercentText.Text = "0%";
            ProgressStatusText.Text = "Starting FFmpeg...";
            ProgressTitleText.Text = _isTargetEsp32 ? "Phase 1 of 2: Converting Video..." : "Converting Video...";
            if (!_isTargetEsp32)
            {
                Phase2Panel.Visibility = Visibility.Collapsed;
            }
            else
            {
                Phase2Panel.Visibility = Visibility.Visible;
                TransferProgressBar.Value = 0;
                Phase2PercentText.Text = "Waiting...";
                TransferStatusText.Text = "Waiting for conversion to complete...";
            }

            string ffmpegPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg", "ffmpeg.exe");
            if (!File.Exists(ffmpegPath))
            {
                ffmpegPath = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "ffmpeg", "ffmpeg.exe"));
            }

            if (!File.Exists(ffmpegPath))
            {
                ModernMessageBox.Show(this, "ffmpeg.exe was not found.", "FFmpeg Missing", ModernMessageBox.IconType.Error);
                ProgressOverlay.Visibility = Visibility.Collapsed;
                return false;
            }

            double startSec = _trimStartSec;
            double endSec = _trimEndSec;
            double durSec = Math.Max(0.5, endSec - startSec);

            int fps = 20;
            if (FpsCombo.SelectedItem is ComboBoxItem fItem) int.TryParse(fItem.Tag?.ToString(), out fps);

            int q = 5;
            if (QualityCombo.SelectedItem is ComboBoxItem qItem) int.TryParse(qItem.Tag?.ToString(), out q);

            string audioArg = (AudioStripRadio.IsChecked == true) ? "-an" : "-c:a pcm_s16le -ar 22050 -ac 1";
            string vibrance = (VibranceCheck.IsChecked == true) ? ",vibrance=intensity=0.3" : "";
            string setsar = (ForceSarCheck.IsChecked == true) ? ",setsar=1:1" : "";

            string filterGraph = $"crop={cropW}:{cropH}:{cropX}:{cropY},scale={outW}:{outH}{setsar}{vibrance}";

            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = $"-y -ss {startSec.ToString("F3", CultureInfo.InvariantCulture)} -to {endSec.ToString("F3", CultureInfo.InvariantCulture)} -i \"{_sourcePath}\" " +
                            $"-vf \"{filterGraph}\" -vcodec mjpeg -pix_fmt yuvj420p -vsync cfr -q:v {q} -r {fps} {audioArg} \"{outputPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };

            _isAborted = false;
            var tcs = new TaskCompletionSource<int>();

            try
            {
                _activeFfmpegProcess = new Process { StartInfo = psi, EnableRaisingEvents = true };
                _activeFfmpegProcess.ErrorDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data))
                    {
                        ParseFfmpegProgress(e.Data, durSec);
                    }
                };
                _activeFfmpegProcess.Exited += (s, e) => tcs.TrySetResult(_activeFfmpegProcess.ExitCode);

                _activeFfmpegProcess.Start();
                _activeFfmpegProcess.BeginErrorReadLine();

                int exitCode = await tcs.Task;
                if (_isAborted) return false;

                if (exitCode != 0)
                {
                    ModernMessageBox.Show(this, $"FFmpeg exited with error code {exitCode}", "Encoding Error", ModernMessageBox.IconType.Error);
                    return false;
                }

                // Check peak frame size vs 16KB ESP32 buffer
                InspectConvertedAvi(outputPath);
                return true;
            }
            catch (Exception ex)
            {
                if (!_isAborted)
                    ModernMessageBox.Show(this, "Conversion Error: " + ex.Message, "Error", ModernMessageBox.IconType.Error);
                return false;
            }
            finally
            {
                _activeFfmpegProcess?.Dispose();
                _activeFfmpegProcess = null;
            }
        }

        private void ParseFfmpegProgress(string line, double totalDurSec)
        {
            var mTime = Regex.Match(line, @"time=(\d+):(\d+):(\d+\.\d+)");
            var mSpeed = Regex.Match(line, @"speed=\s*([\d\.]+)x");
            var mFrame = Regex.Match(line, @"frame=\s*(\d+)");

            if (mTime.Success)
            {
                double h = double.Parse(mTime.Groups[1].Value);
                double m = double.Parse(mTime.Groups[2].Value);
                double s = double.Parse(mTime.Groups[3].Value, CultureInfo.InvariantCulture);
                double currentSec = (h * 3600) + (m * 60) + s;

                double pct = Math.Clamp((currentSec / totalDurSec) * 100.0, 0, 100);
                string speed = mSpeed.Success ? mSpeed.Groups[1].Value + "x" : "1.0x";
                string frame = mFrame.Success ? mFrame.Groups[1].Value : "0";

                Dispatcher.Invoke(() =>
                {
                    ConversionProgressBar.Value = pct;
                    Phase1PercentText.Text = $"{pct:F0}%";
                    ProgressStatusText.Text = $"Encoding: {pct:F0}% ({speed})";
                    ProgressDetailText.Text = $"Encoded Frame: {frame}";
                });
            }
        }

        private void InspectConvertedAvi(string aviPath)
        {
            try
            {
                using var fs = File.OpenRead(aviPath);
                byte[] header = new byte[8];
                long maxChunk = 0;

                while (fs.Position + 8 <= fs.Length)
                {
                    int n = fs.Read(header, 0, 8);
                    if (n != 8) break;

                    if (header[0] == '0' && header[1] == '0' && header[2] == 'd' && header[3] == 'c')
                    {
                        uint sz = (uint)(header[4] | (header[5] << 8) | (header[6] << 16) | (header[7] << 24));
                        if (sz > maxChunk) maxChunk = sz;
                        fs.Seek(sz + (sz & 1), SeekOrigin.Current);
                    }
                }

                if (maxChunk > 16384)
                {
                    ModernMessageBox.Show(this,
                        $"Notice: The peak JPEG frame size is {maxChunk:N0} bytes (exceeds standard 16 KB ESP32 buffer).\n\nIf the video skips on your display, consider re-encoding with q=8 or q=9.",
                        "Peak Frame Notice", ModernMessageBox.IconType.Error);
                }
            }
            catch { }
        }

        private void CalculateVideoCrop(out int cropW, out int cropH, out int cropX, out int cropY)
        {
            double canvasW = CropCanvas.Width;
            double canvasH = CropCanvas.Height;
            double videoW = _originalWidth > 0 ? _originalWidth : Player.NaturalVideoWidth;
            double videoH = _originalHeight > 0 ? _originalHeight : Player.NaturalVideoHeight;

            if (videoW <= 0 || videoH <= 0 || canvasW <= 0 || canvasH <= 0)
            {
                GetTargetDimensions(out cropW, out cropH);
                cropX = 0;
                cropY = 0;
                return;
            }

            double scale = canvasW / videoW;

            cropX = (int)Math.Max(0, _cropRect.Left / scale);
            cropY = (int)Math.Max(0, _cropRect.Top / scale);
            cropW = (int)Math.Min(videoW - cropX, _cropRect.Width / scale);
            cropH = (int)Math.Min(videoH - cropY, _cropRect.Height / scale);

            cropW = (cropW / 2) * 2;
            cropH = (cropH / 2) * 2;
            cropX = (cropX / 2) * 2;
            cropY = (cropY / 2) * 2;

            if (cropW <= 0) cropW = (int)videoW;
            if (cropH <= 0) cropH = (int)videoH;
        }

        private void ProgressOkBtn_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
        }

        private void CancelBtn_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        private void Window_Closing(object? sender, CancelEventArgs e)
        {
            if (_activeFfmpegProcess != null && !_activeFfmpegProcess.HasExited)
            {
                try { _activeFfmpegProcess.Kill(entireProcessTree: true); } catch { }
            }

            Player.Stop();
            _playbackTimer?.Stop();
            Player.Source = null;
            Player.Close();
        }
    }
}
