using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ESP32_Wrangler.Models;

namespace ESP32_Wrangler.Services
{
    public class BuildService
    {
        private Process? _currentPioProcess;
        private readonly StringBuilder _currentBuildLog = new();
        
        public event Action<string>? OnOutputReceived;
        public event Action<string, bool>? OnBuildComplete; // ActionName, Success

        public bool IsRunning => _currentPioProcess != null;

        /// <summary>
        /// Executes a PlatformIO CLI command in the background, redirecting stdout/stderr to the console.
        /// </summary>
        /// <param name="projectPath">Root path containing platformio.ini</param>
        /// <param name="arguments">CLI arguments passed to platformio.exe (e.g., 'run -e esp32s3')</param>
        /// <param name="actionName">Display name for banner output and completion events</param>
        public async Task<bool> RunPlatformIOAsync(string projectPath, string arguments, string actionName)
        {
            if (string.IsNullOrEmpty(projectPath) || !File.Exists(Path.Combine(projectPath, "platformio.ini")))
            {
                OnOutputReceived?.Invoke("\x1b[31;1m[ERROR] No PlatformIO project selected.\x1b[0m\n");
                return false;
            }

            // 1. Resolve PlatformIO Path
            string pioPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                                        @".platformio\penv\Scripts\platformio.exe");

            if (!File.Exists(pioPath)) pioPath = "platformio.exe";

            _currentBuildLog.Clear();

            try
            {
                bool success = false;
                await Task.Run(() =>
                {
                    var startInfo = new ProcessStartInfo
                    {
                        FileName = pioPath,
                        Arguments = arguments,
                        WorkingDirectory = projectPath,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        StandardOutputEncoding = Encoding.UTF8
                    };

                    _currentPioProcess = new Process { StartInfo = startInfo };
                    using (var process = _currentPioProcess)
                    {
                        process.OutputDataReceived += (s, ev) => HandlePioOutput(ev.Data);
                        process.ErrorDataReceived += (s, ev) => HandlePioOutput(ev.Data);

                        process.Start();
                        process.BeginOutputReadLine();
                        process.BeginErrorReadLine();
                        process.WaitForExit();

                        success = (process.ExitCode == 0);
                        
                        string finalLog = "";
                        lock (_currentBuildLog) { finalLog = _currentBuildLog.ToString(); }

                        OnBuildComplete?.Invoke(actionName, success);
                        _currentPioProcess = null;
                    }
                });
                return success;
            }
            catch (Exception ex)
            {
                OnOutputReceived?.Invoke($"\x1b[31;1m[ERROR] Failed to launch compiler: {ex.Message}\x1b[0m\n");
                OnBuildComplete?.Invoke(actionName, false);
                _currentPioProcess = null;
                return false;
            }
        }

        /// <summary>
        /// Runs esptool to flash a firmware.bin directly via USB.
        /// Uses the same OnOutputReceived / OnBuildComplete events as RunPlatformIOAsync,
        /// so all existing console output wiring and ResetUiAfterBuild work automatically.
        /// </summary>
        /// <param name="executable">Path to esptool.exe (standalone) or python.exe</param>
        /// <param name="scriptPath">Path to esptool.py, or null when using standalone exe</param>
        /// <param name="firmwarePath">Full path to the extracted firmware.bin temp file</param>
        /// <param name="actionName">Display name used in banners and build complete events</param>
        public async Task<bool> RunEsptoolAsync(
            string executable, string? scriptPath, string firmwarePath, string? otaDataPath, string actionName, EspChipInfo? chipInfo = null, string? partitionsPath = null)
        {
            if (FirmwareHeaderParser.TryReadTargetChipId(firmwarePath, out uint targetChipId, out string readErr))
            {
                if (!FirmwareHeaderParser.ValidateChipCompatibility(targetChipId, chipInfo, out bool isMismatch, out string chipMsg))
                {
                    if (isMismatch)
                    {
                        OnOutputReceived?.Invoke($"\x1b[31;1m[ERROR] {chipMsg}\x1b[0m\n");
                        OnBuildComplete?.Invoke(actionName, false);
                        return false;
                    }
                }
                else if (!string.IsNullOrEmpty(chipMsg))
                {
                    OnOutputReceived?.Invoke($"\x1b[37m[INFO] {chipMsg}\x1b[0m\n");
                }
            }

            string baseArgs = "--chip auto --baud 921600 write_flash -z";
            if (!string.IsNullOrEmpty(partitionsPath) && File.Exists(partitionsPath))
            {
                OnOutputReceived?.Invoke("\x1b[37m[INFO] Including bundled partition table (partitions.bin -> 0x8000)\x1b[0m\n");
                baseArgs += $" 0x8000 \"{partitionsPath}\"";
            }
            if (!string.IsNullOrEmpty(otaDataPath))
            {
                baseArgs += $" 0xe000 \"{otaDataPath}\"";
            }
            baseArgs += $" 0x10000 \"{firmwarePath}\"";

            string arguments = scriptPath != null
                ? $"\"{scriptPath}\" {baseArgs}"
                : baseArgs;

            _currentBuildLog.Clear();

            try
            {
                bool success = false;
                await Task.Run(() =>
                {
                    var startInfo = new ProcessStartInfo
                    {
                        FileName               = executable,
                        Arguments              = arguments,
                        WorkingDirectory       = Path.GetDirectoryName(firmwarePath) ?? Path.GetTempPath(),
                        RedirectStandardOutput = true,
                        RedirectStandardError  = true,
                        UseShellExecute        = false,
                        CreateNoWindow         = true,
                        StandardOutputEncoding = Encoding.UTF8
                    };

                    _currentPioProcess = new Process { StartInfo = startInfo };
                    using (var process = _currentPioProcess)
                    {
                        process.OutputDataReceived += (s, ev) => HandlePioOutput(ev.Data);
                        process.ErrorDataReceived  += (s, ev) => HandlePioOutput(ev.Data);

                        process.Start();
                        process.BeginOutputReadLine();
                        process.BeginErrorReadLine();
                        process.WaitForExit();

                        success = (process.ExitCode == 0);
                        OnBuildComplete?.Invoke(actionName, success);
                        _currentPioProcess = null;
                    }
                });
                return success;
            }
            catch (Exception ex)
            {
                OnOutputReceived?.Invoke($"\x1b[31;1m[ERROR] Failed to launch esptool: {ex.Message}\x1b[0m\n");
                OnBuildComplete?.Invoke(actionName, false);
                _currentPioProcess = null;
                return false;
            }
        }

        private void HandlePioOutput(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;

            lock (_currentBuildLog)
            {
                _currentBuildLog.AppendLine(line);
            }

            string formatted = line;
            if (line.Contains("SUCCESS")) formatted = $"\x1b[1;92m{line}\x1b[0m";
            else if (line.Contains("FAILED") || line.Contains("Error") || line.Contains("error:")) formatted = $"\x1b[1;31m{line}\x1b[0m";
            else if (line.Contains("Processing")) formatted = $"\x1b[1;96m{line}\x1b[0m";

            OnOutputReceived?.Invoke(formatted + "\n");
        }

        public void StopBuild()
        {
            try
            {
                if (_currentPioProcess != null && !_currentPioProcess.HasExited)
                {
                    _currentPioProcess.Kill(true);
                }
            }
            catch { }
            _currentPioProcess = null;
        }

        public string GetLastBuildLog()
        {
            lock (_currentBuildLog)
            {
                return _currentBuildLog.ToString();
            }
        }
    }
}
