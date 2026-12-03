using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ESP32_Wrangler.Constants;
using ESP32_Wrangler.Models;

namespace ESP32_Wrangler.Services
{
    public class DeploymentService
    {
        private readonly HttpClient _http;
        private readonly ConnectionService? _connectionService;
        private bool _isFlashing = false;

        public event Action<int, string>? OnProgressChanged; // Percentage, StatusMessage
        public event Action<string>? OnLogReceived;

        public bool IsFlashing => _isFlashing;

        public DeploymentService(HttpClient http, ConnectionService? connectionService = null)
        {
            _http = http;
            _connectionService = connectionService;
        }

        public async Task<bool> UploadFirmwareOtaAsync(string firmwarePath, string targetIp, EspChipInfo? chipInfo = null)
        {
            string baseUrl = targetIp.StartsWith("http") ? targetIp : $"http://{targetIp}{EspApi.DefaultPort}";
            try
            {
                // Validate target chip compatibility
                if (FirmwareHeaderParser.TryReadTargetChipId(firmwarePath, out uint targetChipId, out string readErr))
                {
                    var chip = chipInfo ?? _connectionService?.CurrentChipInfo;
                    if (!FirmwareHeaderParser.ValidateChipCompatibility(targetChipId, chip, out bool isMismatch, out string chipMsg))
                    {
                        if (isMismatch)
                        {
                            OnLogReceived?.Invoke($"\x1b[31;1m[ERROR] {chipMsg}\x1b[0m\n");
                            OnProgressChanged?.Invoke(0, "OTA Target Mismatch");
                            return false;
                        }
                    }
                    else if (!string.IsNullOrEmpty(chipMsg))
                    {
                        OnLogReceived?.Invoke($"\x1b[37m[INFO] {chipMsg}\x1b[0m\n");
                    }
                }

                _isFlashing = true;
                long fileSize = new FileInfo(firmwarePath).Length;

                OnProgressChanged?.Invoke(0, "Starting OTA Flash...");

                using (var fileStream = new FileStream(firmwarePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    byte[] buffer = new byte[EspApi.NetworkChunkSize];
                    int bytesRead;
                    long offset = 0;

                    while ((bytesRead = await fileStream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        bool isFinalChunk = (offset + bytesRead >= fileSize);
                        int pct = (int)((offset + bytesRead) * 100 / fileSize);

                        if (isFinalChunk)
                        {
                            OnProgressChanged?.Invoke(100, "OTA Flashing: 100%");
                            OnLogReceived?.Invoke($"\x1b[37m[INFO] OTA Progress: 100% ({fileSize,9:N0} / {fileSize,9:N0} bytes)\x1b[0m\n\n");
                        }

                        var content = new ByteArrayContent(buffer, 0, bytesRead);
                        try
                        {
                            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                            {
                                var response = await _http.PostAsync($"{baseUrl}{EspApi.Ota}?offset={offset}&total={fileSize}", content, cts.Token);

                                if (!response.IsSuccessStatusCode)
                                {
                                    string errorMsg = await GetBoardErrorMessage(response, "OTA", offset);
                                    OnLogReceived?.Invoke($"\x1b[31;1m[ERROR] {errorMsg}\x1b[0m\n");
                                    OnProgressChanged?.Invoke(0, "OTA Failed");
                                    return false;
                                }
                            }
                        }
                        catch (TaskCanceledException)
                        {
                            OnLogReceived?.Invoke($"\x1b[31;1m[ERROR] Connection timed out (15s). The ESP32 likely crashed or rebooted during OTA.\x1b[0m\n");
                            OnProgressChanged?.Invoke(0, "OTA Connection Timeout");
                            return false;
                        }
                        catch (HttpRequestException ex)
                        {
                            OnLogReceived?.Invoke($"\x1b[31;1m[ERROR] Network communication failed: {ex.Message}\x1b[0m\n");
                            OnProgressChanged?.Invoke(0, "OTA Network Error");
                            return false;
                        }

                        offset += bytesRead;

                        if (!isFinalChunk)
                        {
                            OnProgressChanged?.Invoke(pct, $"OTA Flashing: {pct}%");
                            // Console progress update (every 4 chunks to avoid spam)
                            if ((offset / bytesRead) % 4 == 0)
                            {
                                OnLogReceived?.Invoke($"\x1b[37m[INFO] OTA Progress: {pct,3}% ({offset,9:N0} / {fileSize,9:N0} bytes)\x1b[0m\n");
                            }
                        }
                    }
                }

                OnLogReceived?.Invoke($"\n\x1b[37m[SUCCESS] OTA Transfer Complete! The board will now reboot.\x1b[0m\n");
                OnProgressChanged?.Invoke(100, "OTA Flash Complete");
                return true;
            }
            catch (Exception ex)
            {
                OnLogReceived?.Invoke($"\x1b[31;1m[ERROR] OTA Upload Exception: {ex.Message}\x1b[0m\n");
                OnProgressChanged?.Invoke(0, "OTA Exception");
                return false;
            }
            finally
            {
                _isFlashing = false;
            }
        }

        private async Task<string> GetBoardErrorMessage(HttpResponseMessage response, string context, long offset)
        {
            return await NetworkErrorHelper.GetBoardErrorMessageAsync(response, context, offset);
        }
    }
}
