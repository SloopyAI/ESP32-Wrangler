using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;


namespace ESP32_Wrangler.Services
{
    public class CrashDecoderService
    {
        private bool _isCollecting = false;
        public bool IsCollecting => _isCollecting;
        private string _reason = "Unknown";
        private string _taskInfo = "Unknown";
        private string _faultAddress = "";
        private readonly List<string> _addresses = new List<string>();
        private readonly string _addr2linePath;
        
        public event Action<string>? OnCrashReportReady;

        public CrashDecoderService()
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            _addr2linePath = Path.Combine(
                userProfile,
                ".platformio",
                "packages",
                "toolchain-xtensa-esp32s3",
                "bin",
                "xtensa-esp32s3-elf-addr2line.exe");
        }

        /// <summary>
        /// Inspects incoming serial/UDP console lines for ESP32 panic markers.
        /// Captures stack addresses, reason, and fault address, and triggers addr2line symbol decoding.
        /// </summary>
        /// <returns>True if the line was handled/absorbed by the crash collector, false for normal logging.</returns>
        public bool ProcessLine(string line, string projectPath)
        {
            if (string.IsNullOrEmpty(line) || line.Length < 5)
            {
                return false;
            }

            // 1. If we are collecting, handle it immediately
            if (_isCollecting)
            {
                if (line.Contains("--- [END RECOVERY] ---"))
                {
                    _isCollecting = false;
                    OnCrashReportReady?.Invoke("\x1b[33m[SYSTEM] Crash detected. Running automated source decoder...\x1b[0m\n");
                    _ = DecodeAndReport(projectPath);
                    return true; 
                }

                string upper = line.ToUpper();
                if (upper.Contains("REASON:")) _reason = line.Substring(upper.IndexOf("REASON:") + 7).Trim();
                if (upper.Contains("TASK:")) _taskInfo = line.Substring(upper.IndexOf("TASK:") + 5).Trim();
                
                if (upper.Contains("DIAG:"))
                {
                    var parts = line.Split(',');
                    if (parts.Length > 1) _faultAddress = parts[1].Trim();
                }
                
                var matches = Regex.Matches(line, @"0x[0-9a-fA-F]+");
                foreach (Match m in matches)
                {
                    string addr = m.Value;
                    if (addr.StartsWith("0x8")) addr = "0x4" + addr.Substring(3);
                    _addresses.Add(addr);
                }
                return true; // Filter out; the user will see the polished report instead
            }

            // 2. Check for start marker (fast path for normal logs)
            if (line.Length > 20 && line.Contains("[WRANGLER CRASH RECOVERY]"))
            {
                _isCollecting = true;
                _addresses.Clear();
                _reason = "Unknown";
                _taskInfo = "Unknown";
                _faultAddress = "";
                return true;
            }

            return false;
        }

        private async Task DecodeAndReport(string projectPath)
        {
            if (_addresses.Count == 0) return;

            string projectName = !string.IsNullOrEmpty(projectPath) ? Path.GetFileName(projectPath) : "Unknown Project";
            string elfPath = FindElfFile(projectPath);

            string bannerColor = "\x1b[1;31m";                             // Dynamic Red (swaps shade per theme)
            string headerColor = "\x1b[1;36;1003m";                        // Dynamic Cyan/Blue (flips live!)
            string infoColor   = "\x1b[37m";                               // Dynamic White/Black (flips live!)
            string reasonColor = $"\x1b[37;1004m";                         // Dynamic White/Black with larger font

            var sb = new StringBuilder();
            sb.AppendLine($"{bannerColor}" + new string('=', 60) + "\x1b[0m");
            sb.AppendLine($"{bannerColor}  CRASH DETECTED - AUTOMATED DIAGNOSTIC\x1b[0m");
            sb.AppendLine($"{bannerColor}" + new string('=', 60) + "\x1b[0m");
            
            sb.AppendLine($"{headerColor}REASON:\x1b[0m");
            sb.AppendLine($"{reasonColor}{_reason}\x1b[0m");
            sb.AppendLine(); // Spacer
            
            sb.AppendLine($"{headerColor}PROJECT:\x1b[0m");
            sb.AppendLine($"{infoColor}{projectName}\x1b[0m");
            sb.AppendLine(); // Spacer

            sb.AppendLine($"{headerColor}TASK:\x1b[0m");
            sb.AppendLine($"{infoColor}{_taskInfo}\x1b[0m");
            sb.AppendLine(); // Spacer
            
            sb.AppendLine($"{headerColor}STACK TRACE:\x1b[0m");
            sb.AppendLine(); // Spacer

            if (string.IsNullOrEmpty(elfPath) || !File.Exists(_addr2linePath))
            {
                sb.AppendLine("\x1b[31m[ERROR] Could not decode: Missing .elf file or addr2line tool.\x1b[0m");
                foreach (var addr in _addresses) sb.AppendLine($"  {addr}");
            }
            else
            {
                try
                {
                    string allAddrs = string.Join(" ", _addresses);
                    string args = $"-pfiaC -e \"{elfPath}\" {allAddrs}";

                    var startInfo = new ProcessStartInfo
                    {
                        FileName = _addr2linePath,
                        Arguments = args,
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };

                    using (var process = Process.Start(startInfo))
                    {
                        if (process != null)
                        {
                            string raw = await process.StandardOutput.ReadToEndAsync();
                            // DEBUG LOG: Show what addr2line actually said
                            // [DEBUG] Keeping this commented out for now. Uncomment if symbol mapping fails.
            // OnCrashReportReady?.Invoke($"\x1b[33m[DEBUG] Raw addr2line output:\n{raw}\x1b[0m\n");
                            sb.Append(FormatFinalStack(raw, projectPath));
                        }
                    }
                }
                catch (Exception ex)
                {
                    sb.AppendLine($"\x1b[31m[ERROR] Decoder failed: {ex.Message}\x1b[0m");
                }
            }

            sb.AppendLine($"{bannerColor}" + new string('=', 60) + "\x1b[0m\n");
            OnCrashReportReady?.Invoke(sb.ToString());
        }

        private string FormatFinalStack(string raw, string projectPath)
        {
            var rawLines = raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var frames = new List<(string FileInfo, string Func, string Addr)>();
            
            foreach (var line in rawLines)
            {
                string cleaned = line.Trim();
                bool isSystem = cleaned.Contains("esp-idf") || cleaned.Contains("framework-arduinoespressif32") || 
                                cleaned.Contains("toolchain-xtensa-esp32s3") || cleaned.Contains(".pio/libdeps") ||
                                cleaned.Contains("??:0") || cleaned.Contains("??:?");

                if (isSystem) continue;

                // Robust match for: [ADDR: ]FUNC at FILE:LINE [DISCRIMINATOR]
                var match = Regex.Match(cleaned, @"(?:(?<addr>0x[0-9a-fA-F]+):\s+)?(?<func>.+?)\s+at\s+(?<file>.+):(?<line>\d+)");
                
                if (match.Success)
                {
                    string filePart = match.Groups["file"].Value.Trim();
                    if (!string.IsNullOrEmpty(projectPath)) filePart = filePart.Replace(projectPath, ".");
                    
                    frames.Add(($"{filePart}:{match.Groups["line"].Value}", match.Groups["func"].Value.Trim(), match.Groups["addr"].Value));
                }
            }

            string noteColor = "\x1b[36m"; // Unified Cyan/Blue for both themes
            string reasonLower = _reason.ToLower();
            string diagnosticNote = "";

            if (reasonLower.Contains("watchdog")) {
                diagnosticNote = $"  {noteColor}[DIAGNOSTIC NOTE]\x1b[0m\n" + 
                                 "  \x1b[37mThe system hung in a blocking loop (Watchdog Timeout).\x1b[0m\n" +
                                 "  \x1b[37mCheck your code for missing yields or infinite loops!\x1b[0m\n\n";
            }
            else if (reasonLower.Contains("abort") && !reasonLower.Contains("divide")) {
                diagnosticNote = $"  {noteColor}[DIAGNOSTIC NOTE]\x1b[0m\n" + 
                                 "  \x1b[37mThis Software Abort was likely triggered by a failed assertion\x1b[0m\n" +
                                 "  \x1b[37mor a runtime check in your code.\x1b[0m\n\n";
            }
            else if (reasonLower.Contains("storeprohibited") || reasonLower.Contains("loadprohibited")) {
                diagnosticNote = $"  {noteColor}[DIAGNOSTIC NOTE]\x1b[0m\n";
                bool isNull = _faultAddress == "0" || _faultAddress == "0x0" || _faultAddress == "0x00000000";
                string displayAddr = _faultAddress.StartsWith("0x") ? _faultAddress : "0x" + _faultAddress;

                if (isNull) {
                    diagnosticNote += "  \x1b[37mThis is a \x1b[1;31mNull Pointer Dereference\x1b[0m (Memory Access Violation).\x1b[0m\n\n";
                } else {
                    diagnosticNote += $"  \x1b[37mMemory Access Violation at \x1b[1;31m{displayAddr}\x1b[0m (Out of range).\x1b[0m\n\n";
                }
            }

            if (frames.Count == 0 || (_reason.Contains("Watchdog") && frames.Count < 3)) 
            {
                if (!string.IsNullOrEmpty(diagnosticNote)) return diagnosticNote;
                return "  \x1b[31m[Note: No valid project addresses could be mapped. This usually means the stack is severely corrupted.]\x1b[0m\n";
            }

            // Robust Deduplication
            var uniqueFrames = new List<(string FileInfo, string Func, string Addr)>();
            var seen = new HashSet<string>();
            foreach (var f in frames) {
                string key = $"{f.FileInfo}|{f.Func}".Trim();
                if (seen.Add(key)) {
                    uniqueFrames.Add(f);
                }
            }
            frames = uniqueFrames;

            // Narrow the column cap to 40
            int maxFileLen = frames.Count > 0 ? frames.Max(f => f.FileInfo.Length) : 0;
            if (maxFileLen > 40) maxFileLen = 40; 
            
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(diagnosticNote)) sb.Append(diagnosticNote);

            string infoColor = "\x1b[37m"; 
            string dimColor  = "\x1b[37;2m"; 

            int count = 1;
            foreach (var frame in frames)
            {
                string filePart = frame.FileInfo.PadRight(maxFileLen);
                string label = $"  #{count++} {filePart}   ";
                string funcPart = !string.IsNullOrEmpty(frame.Func) ? $"{dimColor}{frame.Func}\x1b[0m" : "";
                sb.AppendLine($"{infoColor}{label}{funcPart}\x1b[0m");
            }

            return sb.ToString();
        }

        private string FindElfFile(string projectPath)
        {
            if (string.IsNullOrEmpty(projectPath)) return "";
            string buildDir = Path.Combine(projectPath, ".pio", "build");
            if (!Directory.Exists(buildDir)) return "";
            return Directory.GetFiles(buildDir, "firmware.elf", SearchOption.AllDirectories).FirstOrDefault() ?? "";
        }
    }
}
