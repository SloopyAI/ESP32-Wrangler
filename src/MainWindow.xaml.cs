// booked into the crash reporter experimental
using System;
using ESP32_Wrangler.Services;
using ESP32_Wrangler.Models;
using ESP32_Wrangler.UI;

using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Media;
using System.Runtime.InteropServices;
using System.Collections.Specialized;
using System.Windows.Data;

namespace ESP32_Wrangler
{
    public partial class MainWindow : Window, INotifyPropertyChanged
    {
        private ObservableCollection<ProjectBundle> _bundles = new ObservableCollection<ProjectBundle>();
        public ObservableCollection<ProjectBundle> Bundles
        {
            get => _bundles;
            set
            {
                _bundles = value;
                OnPropertyChanged(nameof(Bundles));
            }
        }

        private ProjectBundle? _selectedBundle;
        public ProjectBundle? SelectedBundle
        {
            get => _selectedBundle;
            set
            {
                _selectedBundle = value;
                OnPropertyChanged(nameof(SelectedBundle));
            }
        }

        private ObservableCollection<FileItem> _localItems = new ObservableCollection<FileItem>();
        private string _currentLocalPath = @"C:\";

        private ObservableCollection<FileItem> _esp32Items = new ObservableCollection<FileItem>();
        private string _currentEsp32Path = "/";

        private string GetDisplayEsp32Path(string path)
        {
            if (string.IsNullOrEmpty(path)) return "/";
            if (path.StartsWith("/lfs")) return path.Length > 4 ? path.Substring(4) : "/";
            if (path.StartsWith("/sd")) return path.Length > 3 ? path.Substring(3) : "/";
            return path;
        }
        private HttpClient _http;

        private Stack<string> _esp32BackStack = new Stack<string>();
        private bool _isBusyWithTransfer = false;
        private bool _manualDisconnect = false;
        // --- Connection State ---
        private string _esp32Ip { get => _connectionService.ActiveIp; set => _connectionService.ActiveIp = value; }
        private long _esp32TotalBytes = 0;
        private long _esp32UsedBytes = 0;
        
        private FileSystemWatcher? _localWatcher;
        private FileSystemWatcher? _galleryWatcher;
        private DispatcherTimer? _galleryDebounceTimer;
        private BoardAssetViewer? _activeViewer;

        private List<FileItem> _clipboardItems = new List<FileItem>();
        private bool _isClipboardSourceEsp32 = false;
        private bool _isCutMode = false;

        private readonly BundleService _bundleService;
        private readonly BuildService _buildService;
        private readonly DeploymentService _deploymentService;
        private readonly ConsoleService _consoleService;
        private readonly ConnectionService _connectionService;
        private readonly DiscoveryService _discoveryService;
        private readonly TransferService _transferService;
        private readonly CrashDecoderService _crashDecoderService;

        private Point _dragStartPoint;
        private bool _isLeftMouseDown = false;
        private FileItem? _itemToSelectOnUp = null;

        private Stack<string> _localBackStack = new Stack<string>();
        private UserOptions _options = new UserOptions();

        private string _lastSuccessfulIp = "";

        public ObservableCollection<string> DiscoveredIps { get; } = new ObservableCollection<string>();

        private bool _isSecurityRequired = false;
        public bool IsSecurityRequired
        {
            get => _isSecurityRequired;
            set
            {
                _isSecurityRequired = value;
                OnPropertyChanged(nameof(IsSecurityRequired));
            }
        }

        private bool _isAccessDenied = false;
        public bool IsAccessDenied
        {
            get => _isAccessDenied;
            set
            {
                _isAccessDenied = value;
                OnPropertyChanged(nameof(IsAccessDenied));
            }
        }

        private bool _isSDAvailable = false;
        public bool IsSDAvailable
        {
            get => _isSDAvailable;
            set
            {
                _isSDAvailable = value;
                OnPropertyChanged(nameof(IsSDAvailable));
            }
        }

        public string SecurityPassword
        {
            get => _options.SecurityPassword;
            set
            {
                _options.SecurityPassword = value;
                _options.Save();
                OnPropertyChanged(nameof(SecurityPassword));
            }
        }

        private void OpenGalleryFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string path = (!string.IsNullOrEmpty(_currentGalleryPath) && Directory.Exists(_currentGalleryPath))
                    ? _currentGalleryPath
                    : GalleryService.GetGalleryPath();
                if (Directory.Exists(path))
                {
                    System.Diagnostics.Process.Start("explorer.exe", path);
                }
            }
            catch (Exception ex)
            {
                ModernMessageBox.Show(this, "Failed to open folder: " + ex.Message, "Error", ModernMessageBox.IconType.Error);
            }
        }

        private void SecurityPasswordBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (sender is TextBox tb)
            {
                SecurityPassword = tb.Text;
            }
        }

        public MainWindow()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            _options = UserOptions.Load();
            _isInitializingTtfControls = true;

            InitializeComponent();
            System.Diagnostics.Debug.WriteLine($"[PERF] InitializeComponent: {sw.ElapsedMilliseconds}ms");
            
            var version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            if (version != null)
            {
                this.Title = $"ESP32 Wrangler (V{version.Major}.{version.Minor}.{version.Build})";
            }
            
            sw.Restart();
            
            // --- DYNAMIC SCREEN SIZING (80% W, 90% H) ---
            this.Width = SystemParameters.WorkArea.Width * 0.8;
            this.Height = SystemParameters.WorkArea.Height * 0.9;
            this.Left = (SystemParameters.WorkArea.Width - this.Width) / 2;
            this.Top = (SystemParameters.WorkArea.Height - this.Height) / 2;

            this.DataContext = this;

            ConsoleRTB.FontSize = _options.ConsoleZoom;
            _currentEsp32Path = "/";
            _currentLocalPath = _options.LastLocalPath;
            if (string.IsNullOrEmpty(_currentLocalPath) || !Directory.Exists(_currentLocalPath))
            {
                _currentLocalPath = AppDomain.CurrentDomain.BaseDirectory;
            }

            _http = new HttpClient(new SecurityHandler(_options));
            _http.Timeout = TimeSpan.FromMinutes(10);
            _http.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");

            _bundleService = new BundleService(_options);
            _buildService = new BuildService();
            _connectionService = new ConnectionService();
            _deploymentService = new DeploymentService(_http, _connectionService);
            _consoleService = new ConsoleService(_connectionService);
            _transferService = new TransferService(_http, _connectionService);
            _discoveryService = new DiscoveryService(_http, _connectionService);
            _crashDecoderService = new CrashDecoderService();
            System.Diagnostics.Debug.WriteLine($"[PERF] Services Init: {sw.ElapsedMilliseconds}ms");
            sw.Restart();

            // Wire up Service Events
            _buildService.OnOutputReceived += (text) => Dispatcher.InvokeAsync(() => AppendToConsole(text));
            _buildService.OnBuildComplete += (action, success) => Dispatcher.InvokeAsync(() => {
                _consoleService.PrintEndBanner(action, success);
                ResetUiAfterBuild();
                if (success)
                {
                    UpdateInspectBuildProjectInfo();
                }
            });

            _deploymentService.OnLogReceived += (text) => Dispatcher.InvokeAsync(() => AppendToConsole(text));
            _deploymentService.OnProgressChanged += (pct, status) => Dispatcher.InvokeAsync(() => {
                TransferProgress.Value = pct;
                TransferStatus.Text = status;
            });

            _consoleService.OnSystemMessage += (msg) => Dispatcher.InvokeAsync(() => AppendToConsole($"[YEL]{msg}[/]"));
            _consoleService.OnLogProcessed += (segments) => Dispatcher.InvokeAsync(() => AppendSegmentsToConsole(segments));
            _consoleService.LineFilter = (line) => _crashDecoderService.ProcessLine(line, _builderProjectPath);
            _crashDecoderService.OnCrashReportReady += (report) => Dispatcher.InvokeAsync(() => AppendToConsole(report));

            LocalListView.ItemsSource = _localItems;
            Esp32ListView.ItemsSource = _esp32Items;

            LocalPathLabel.Text = _currentLocalPath;
            Esp32PathLabel.Text = GetDisplayEsp32Path(_currentEsp32Path);

            LoadLocalDirectory(_currentLocalPath);
            System.Diagnostics.Debug.WriteLine($"[PERF] LoadLocalDirectory: {sw.ElapsedMilliseconds}ms");
            sw.Restart();

            InitializeDiscoverySubscriptions();

            InitializeGalleryWatcher();
            RefreshGallery();
            InitializeBundleBuilder();
            InitializeInspectBuild();
            System.Diagnostics.Debug.WriteLine($"[PERF] Gallery/Bundle Init: {sw.ElapsedMilliseconds}ms");
            sw.Restart();

            this.Loaded += (s, e) => { 
                var sw2 = System.Diagnostics.Stopwatch.StartNew();
                _discoveryService.StartEngines();
                if (!string.IsNullOrEmpty(IpComboBox.Text)) _ = ConnectToIp(IpComboBox.Text); 
                if (!string.IsNullOrEmpty(_options.userSelProjectPath)) LoadProjectIntoBuilder(_options.userSelProjectPath);
                RestoreFontFormatSelection();
                System.Diagnostics.Debug.WriteLine($"[PERF] Loaded Event Logic: {sw2.ElapsedMilliseconds}ms");
            };

            System.Diagnostics.Debug.WriteLine($"[PERF] Total Constructor: {sw.ElapsedMilliseconds}ms");
        }

        private void JumpToSecurityTab_Click(object sender, RoutedEventArgs e)
        {
            MainTabControl.SelectedItem = tabSecurity;
        }

        private void GalleryTab_Refresh_Click(object sender, RoutedEventArgs e)
        {
            RefreshGallery();
        }

        private void InitializeGalleryWatcher()
        {
            // Standardize to project root Gallery for dev transparency
            string bundlesPath = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "Gallery"));
            
            if (!Directory.Exists(bundlesPath))
            {
                bundlesPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Gallery");
            }

            if (!Directory.Exists(bundlesPath)) Directory.CreateDirectory(bundlesPath);

            _galleryDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _galleryDebounceTimer.Tick += (s, e) => { _galleryDebounceTimer.Stop(); RefreshGallery(); };

            _galleryWatcher = new FileSystemWatcher(bundlesPath)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.DirectoryName,
                IncludeSubdirectories = true,
                EnableRaisingEvents = true
            };

            Action trigger = () => App.Current.Dispatcher.Invoke(() => { _galleryDebounceTimer.Stop(); _galleryDebounceTimer.Start(); });
            _galleryWatcher.Created += (s, e) => trigger();
            _galleryWatcher.Deleted += (s, e) => trigger();
            _galleryWatcher.Renamed += (s, e) => trigger();
            _galleryWatcher.Changed += (s, e) => trigger();
        }

        private void RefreshGallery()
        {
            UpdateGalleryView();
        }

        private void DeleteProject_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is ProjectBundle bundle)
            {
                if (bundle.IsFolder)
                {
                    DeleteGalleryFolder_Click(sender, e);
                    return;
                }

                if (ModernMessageBox.ShowConfirm(this, $"Are you sure you want to delete the project bundle '{bundle.Name}'?\n\nThis will move the ZIP file to the Windows Recycle Bin.", "Confirm Delete"))
                {
                    try
                    {
                        if (File.Exists(bundle.ZipPath))
                        {
                            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                                bundle.ZipPath,
                                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                            RefreshGallery();
                        }
                    }
                    catch (Exception ex)
                    {
                        ModernMessageBox.Show(this, "Delete Failed: " + ex.Message, "Process Error", ModernMessageBox.IconType.Error);
                    }
                }
            }
        }


        private void OpenBundleZip_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is ProjectBundle bundle)
            {
                try
                {
                    if (File.Exists(bundle.ZipPath))
                    {
                        SafeProcessStart(bundle.ZipPath);
                    }
                }
                catch (Exception ex)
                {
                    ModernMessageBox.Show(this, "Open Failed: " + ex.Message, "Process Error", ModernMessageBox.IconType.Error);
                }
            }
        }

        private void BrowseBtn_RightClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is Button btn)
            {
                ShowRecentProjectsMenu(btn);
                e.Handled = true;
            }
        }

        private void ShowRecentProjectsMenu(Button target)
        {
            if (_options.RecentProjects == null || _options.RecentProjects.Count == 0) return;

            // Use the named style from XAML to avoid crashes
            var menu = new ContextMenu { Style = (Style)FindResource("RecentProjectsMenuStyle") };
            
            var header = new MenuItem { 
                Header = "Recent Projects", 
                FontWeight = FontWeights.Bold, 
                IsEnabled = false,
                Style = (Style)FindResource("RecentProjectsItemStyle")
            };
            menu.Items.Add(header);
            menu.Items.Add(new Separator());

            foreach (var path in _options.RecentProjects)
            {
                string folderName = Path.GetFileName(path);
                if (string.IsNullOrEmpty(folderName)) folderName = path;

                var item = new MenuItem { 
                    Header = folderName, 
                    ToolTip = path, 
                    Tag = path,
                    Style = (Style)FindResource("RecentProjectsItemStyle")
                };
                item.Click += (s, ev) => {
                    string selectedPath = (string)((MenuItem)s).Tag;
                    LoadProjectIntoBuilder(selectedPath);
                };
                menu.Items.Add(item);
            }

            target.ContextMenu = menu;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Right;
            menu.PlacementTarget = target;
            menu.IsOpen = true;
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        // --- Status Helper ---
        private static string FormatStatusText(string text)
        {
            return text;
        }

        public void SetStatusText(string message)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(() => SetStatusText(message));
                return;
            }
            StatusText.Text = FormatStatusText(message);
        }

        public void UpdateStatus(string message, bool isError = false)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(() => UpdateStatus(message, isError));
                return;
            }

            SetStatusText(message);
            TransferStatus.Text = message;
            
            if (isError)
            {
                StatusCircle.Fill = Brushes.Red;
                StatusCircle.ToolTip = "Error/Disconnected";
            }
            else
            {
                StatusCircle.Fill = (Brush)Application.Current.FindResource("SuccessBrush");
                StatusCircle.ToolTip = "Operational";
            }
        }
    }
}
