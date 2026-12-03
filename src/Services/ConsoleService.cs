using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ESP32_Wrangler.Constants;

namespace ESP32_Wrangler.Services
{
    public class LogSegment
    {
        public string Text { get; set; } = "";
        public string? ForegroundKey { get; set; }
        public string? BackgroundKey { get; set; }
        public bool IsBold { get; set; }
        public bool IsItalic { get; set; }
        public double? FontSize { get; set; }
    }

    public class ConsoleService : IDisposable
    {
        private readonly ConnectionService _connectionService;
        private UdpClient? _udpClient;
        private CancellationTokenSource? _consoleCts;

        public ConsoleService(ConnectionService connectionService)
        {
            _connectionService = connectionService;
        }

        public bool IsPaused { get; set; }
        public bool IsFlashing { get; set; }
        public string ReconnectingIp { get; set; } = "";
        
        // --- ANSI State Tracking ---
        private string? _currentForegroundKey = null;
        private string? _currentBackgroundKey = null;
        private bool _isBold = false;
        private bool _isItalic = false;
        private double? _currentFontSize = null;

        private static readonly Regex AnsiRegex = new(@"\x1b\[([\d;]*)m", RegexOptions.Compiled);
        private static readonly Regex MarkupRegex = new(@"\[([A-Z0-9 \+\/]+)\]", RegexOptions.Compiled);

        public event Action<List<LogSegment>>? OnLogProcessed;
        public event Action<string>? OnSystemMessage;
        public Func<string, bool>? LineFilter { get; set; }

        private static readonly Dictionary<string, string> MarkupMap = new()
        {
            { "RST", "\x1b[0m" }, { "/", "\x1b[0m" },
            { "B", "\x1b[1m" }, { "BOLD", "\x1b[1m" },
            { "I", "\x1b[3m" }, { "ITALIC", "\x1b[3m" },
            { "BLK", "\x1b[30m" }, { "BLACK", "\x1b[30m" },
            { "RED", "\x1b[31m" }, { "GRN", "\x1b[32m" }, { "YEL", "\x1b[33m" },
            { "BLU", "\x1b[34m" }, { "MAG", "\x1b[35m" }, { "CYN", "\x1b[36m" }, { "WHT", "\x1b[37m" }, { "WHITE", "\x1b[37m" },
            { "BLK+", "\x1b[90m" },
            { "RED+", "\x1b[91m" }, { "GRN+", "\x1b[92m" }, { "YEL+", "\x1b[93m" },
            { "BLU+", "\x1b[94m" }, { "MAG+", "\x1b[95m" }, { "CYN+", "\x1b[96m" }, { "WHT+", "\x1b[97m" },
            { "BG BLK", "\x1b[40m" }, { "BG RED", "\x1b[41m" }, { "BG GRN", "\x1b[42m" }, { "BG YEL", "\x1b[43m" }, { "BG BLU", "\x1b[44m" },
            { "BG BLK+", "\x1b[100m" }, { "BG RED+", "\x1b[101m" }, { "BG GRN+", "\x1b[102m" }, { "BG YEL+", "\x1b[103m" }, { "BG BLU+", "\x1b[104m" },
            { "ERROR", "\x1b[1;91m" }, { "SUCCESS", "\x1b[37m" }, { "WARN", "\x1b[1;93m" }, { "INFO", "\x1b[37m" },
            { "H1", "\x1b[1;1001m" }, { "TITLE", "\x1b[1;1001m" }, { "HUGE", "\x1b[1;1002m" }, { "H2", "\x1b[1;1003m" },
            { "OK", "\x1b[1;37mOK\x1b[0m" }, { "FAIL", "\x1b[1;91mFAIL\x1b[0m" }, { "DONE", "\x1b[1;37mDONE\x1b[0m" },
            { "WAIT", "\x1b[1;93mWAIT\x1b[0m" }, { "BOOT", "\x1b[1;36mBOOT\x1b[0m" },
            { "OTA", "\x1b[37m" }
        };

        public void Initialize(int port = EspApi.DefaultConsolePort)
        {
            if (_udpClient != null && _consoleCts != null && !_consoleCts.IsCancellationRequested)
            {
                return;
            }

            Stop();

            _consoleCts = new CancellationTokenSource();
            OnSystemMessage?.Invoke($"[SYSTEM] UDP Console Listener started on port {port}...\n");
            
            Task.Run(() => StartUdpListener(port, _consoleCts.Token));
        }

        public void Stop()
        {
            _consoleCts?.Cancel();
            _udpClient?.Close();
            _udpClient = null;
        }

        private async Task StartUdpListener(int port, CancellationToken token)
        {
            UdpClient? localClient = null;
            try
            {
                localClient = new UdpClient();
                _udpClient = localClient;
                localClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                localClient.Client.Bind(new IPEndPoint(IPAddress.Any, port));

                while (!token.IsCancellationRequested)
                {
                    UdpReceiveResult result;
                    try
                    {
                        if (_udpClient == null) break;
                        result = await _udpClient.ReceiveAsync(token);
                    }
                    catch { break; }

                    string fromIp = result.RemoteEndPoint.Address.ToString();
                    string message = Encoding.UTF8.GetString(result.Buffer);

                    string allowedIp = !string.IsNullOrEmpty(_connectionService.ActiveIp)
                        ? _connectionService.ActiveIp
                        : ReconnectingIp;

                    if (IsPaused || IsFlashing || string.IsNullOrEmpty(allowedIp) || fromIp != allowedIp)
                    {
                        continue;
                    }

                    ProcessMessage(message, fromIp);
                }
            }
            catch (Exception ex)
            {
                if (!(ex is OperationCanceledException))
                    OnSystemMessage?.Invoke($"[UDP-ERR] {ex.Message}\n");
            }
            finally
            {
                localClient?.Close();
            }
        }

        public void ProcessMessage(string text, string fromIp)
        {
            if (string.IsNullOrEmpty(text)) return;

            // Normalize line endings
            text = text.Replace("\r\n", "\n").Replace("\r", "");

            var lines = text.Split('\n');
            for (int lineIdx = 0; lineIdx < lines.Length; lineIdx++)
            {
                string line = lines[lineIdx];

                // Check for suppression
                if (LineFilter?.Invoke(line) == true) continue;

                // If it's the very last empty element from a split (e.g. "Hello\n" -> ["Hello", ""]), skip it
                if (lineIdx == lines.Length - 1 && string.IsNullOrEmpty(line)) break;

                if (string.IsNullOrWhiteSpace(line)) 
                {
                    OnLogProcessed?.Invoke(new List<LogSegment> { new LogSegment { Text = "\n" } });
                    continue;
                }

                // Pre-process custom [TAG] markup
                string processedLine = MarkupRegex.Replace(line, match =>
                {
                    string tag = match.Groups[1].Value.ToUpper();
                    return MarkupMap.TryGetValue(tag, out string? ansi) ? ansi : match.Value;
                });

                var segments = new List<LogSegment>();
                var parts = AnsiRegex.Split(processedLine);

                for (int i = 0; i < parts.Length; i++)
                {
                    if (i > 0 && i % 2 != 0)
                    {
                        UpdateAnsiState(parts[i]);
                        continue;
                    }
                    if (string.IsNullOrEmpty(parts[i])) continue;

                    segments.Add(new LogSegment
                    {
                        Text = parts[i],
                        ForegroundKey = _currentForegroundKey,
                        BackgroundKey = _currentBackgroundKey,
                        IsBold = _isBold,
                        IsItalic = _isItalic,
                        FontSize = _currentFontSize
                    });
                }

                // Add the newline we lost during split
                segments.Add(new LogSegment { Text = "\n" });

                if (segments.Count > 0) OnLogProcessed?.Invoke(segments);
            }
        }

        public void PrintBanner(string title, string path, string colorCode = "\x1b[1;96m", int width = 85)
        {
            string line = new string('=', width);
            var sb = new StringBuilder();
            sb.Append($"\n{colorCode}{line}\x1b[0m\n");
            
            string cleanTitle = title.Length > width - 6 ? title.Substring(0, width - 9) + "..." : title;
            sb.Append($"{colorCode}|| {cleanTitle.PadRight(width - 6)} ||\x1b[0m\n");

            string cleanPath = path.Length > width - 6 ? path.Substring(0, width - 9) + "..." : path;
            sb.Append($"{colorCode}|| {cleanPath.PadRight(width - 6)} ||\x1b[0m\n");

            sb.Append($"{colorCode}{line}\x1b[0m\n\n");
            
            ProcessMessage(sb.ToString(), "");
        }

        public void PrintEndBanner(string action, bool success)
        {
            string color = success ? "\x1b[1;92m" : "\x1b[1;91m";
            string status = success ? "SUCCESS" : "FAILED";
            var sb = new StringBuilder();
            sb.Append($"\n{color}================================================\x1b[0m\n");
            sb.Append($"{color}  {action.ToUpper()} {status}\x1b[0m\n");
            sb.Append($"{color}================================================\x1b[0m\n\n");
            
            ProcessMessage(sb.ToString(), "");
        }

        private void UpdateAnsiState(string codeString)
        {
            if (string.IsNullOrEmpty(codeString))
            {
                ResetAnsi();
                return;
            }

            var matches = Regex.Matches(codeString, @"\d+");
            if (matches.Count == 0)
            {
                ResetAnsi();
                return;
            }

            foreach (Match m in matches)
            {
                if (!int.TryParse(m.Value, out int val)) continue;

                if (val == 0) ResetAnsi();
                else if (val == 1) _isBold = true;
                else if (val == 22) _isBold = false;
                else if (val == 3) _isItalic = true;
                else if (val == 23) _isItalic = false;
                else if (val >= 30 && val <= 37) _currentForegroundKey = GetStandardBrushKey(val - 30, false);
                else if (val >= 90 && val <= 97) _currentForegroundKey = GetStandardBrushKey(val - 90, true);
                else if (val >= 40 && val <= 47) _currentBackgroundKey = GetStandardBrushKey(val - 40, false);
                else if (val >= 100 && val <= 107) _currentBackgroundKey = GetStandardBrushKey(val - 100, true);
                else if (val == 39) _currentForegroundKey = null;
                else if (val == 49) _currentBackgroundKey = null;
                else if (val == 1001) _currentFontSize = 32;
                else if (val == 1002) _currentFontSize = 48;
                else if (val == 1003) _currentFontSize = 20;
                else if (val == 1004) _currentFontSize = 26;
            }
        }

        private void ResetAnsi()
        {
            _currentForegroundKey = null;
            _currentBackgroundKey = null;
            _isBold = false;
            _isItalic = false;
            _currentFontSize = null;
        }

        private string GetStandardBrushKey(int index, bool isBright)
        {
            string prefix = isBright ? "AnsiBright" : "Ansi";
            string color = index switch
            {
                0 => "Black", 1 => "Red", 2 => "Green", 3 => "Yellow",
                4 => "Blue", 5 => "Magenta", 6 => "Cyan", _ => "White"
            };
            return prefix + color;
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
