using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using ESP32_Wrangler.Models;
using ESP32_Wrangler.Constants;

namespace ESP32_Wrangler.Services
{
    public class TransferProgressReport
    {
        public double Percent { get; set; }
        public string Status { get; set; } = "";
        public bool IsIndeterminate { get; set; }

        // Live UI Injection fields
        public string? CompletedPath { get; set; }
        public bool IsDirectoryComplete { get; set; }
        public long CompletedSize { get; set; }
        public long CompletedMTime { get; set; }
    }

    public class TransferService
    {
        private readonly HttpClient _http;
        private readonly ConnectionService _connectionService;

        public TransferService(HttpClient http, ConnectionService connectionService)
        {
            _http = http;
            _connectionService = connectionService;
        }

        private void ApplyHistoricalTimestamp(string filePath, long unixSeconds)
        {
            if (unixSeconds <= 0) return;
            for (int i = 0; i < 5; i++)
            {
                try 
                { 
                    File.SetLastWriteTimeUtc(filePath, DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime); 
                    return; 
                } 
                catch 
                { 
                    Thread.Sleep(200); 
                }
            }
        }

        /// <summary>
        /// Streams binary data in 8KB chunks to the ESP32 HTTP upload endpoint.
        /// Includes a 15-second per-chunk timeout to detect board resets or panics.
        /// </summary>
        public async Task UploadStreamAsync(
            Stream source, 
            string destPath, 
            long fileSize, 
            long mtime, 
            string baseUrl, 
            IProgress<TransferProgressReport>? progress = null,
            string? displayFileName = null)
        {
            string fileName = displayFileName ?? Path.GetFileName(destPath);
            byte[] buffer = new byte[EspApi.NetworkChunkSize];
            int bytesRead;
            long sentTotal = 0;

            while ((bytesRead = await source.ReadAsync(buffer, 0, buffer.Length)) > 0)
            {
                var content = new ByteArrayContent(buffer, 0, bytesRead);
                string url = $"{baseUrl}{EspApi.Upload}?path={Uri.EscapeDataString(destPath)}&offset={sentTotal}&total={fileSize}&mtime={mtime}";

                try
                {
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                    {
                        var response = await _http.PostAsync(url, content, cts.Token);
                        await EnsureUploadChunkSuccessAsync(response, sentTotal, destPath);
                    }
                }
                catch (TaskCanceledException)
                {
                    throw new Exception("Connection timed out (15s). The ESP32 likely crashed or rebooted while saving the file. Check the ESP32 partition table or logs.");
                }
                catch (HttpRequestException ex)
                {
                    throw new Exception($"Network communication failed: {ex.Message}. The board may have unexpectedly rebooted.");
                }

                sentTotal += bytesRead;
                progress?.Report(new TransferProgressReport
                {
                    Percent = fileSize > 0 ? (double)sentTotal / fileSize * 100 : 0,
                    Status = $"Uploading: {fileName} ({(sentTotal / 1024):F0}/{(fileSize / 1024):F0} KB)"
                });
            }
        }

        /// <summary>
        /// Uploads a single file from the local disk to the target path on the ESP32.
        /// </summary>
        public async Task UploadFileAsync(string localFullPath, string esp32DestPath, string baseUrl, IProgress<TransferProgressReport>? progress, string? targetFileName = null)
        {
            string fileName = !string.IsNullOrWhiteSpace(targetFileName) ? targetFileName : Path.GetFileName(localFullPath);
            long fileSize = new FileInfo(localFullPath).Length;
            string destPath = esp32DestPath.TrimEnd('/') + "/" + fileName.TrimStart('/');
            var fi = new FileInfo(localFullPath);
            long mtime = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeSeconds();

            var sw = System.Diagnostics.Stopwatch.StartNew();

            using (var fileStream = new FileStream(localFullPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await UploadStreamAsync(fileStream, destPath, fileSize, mtime, baseUrl, progress, fileName);
            }

            sw.Stop();
            double seconds = sw.Elapsed.TotalSeconds;
            double rateKB = (fileSize / 1024.0) / (seconds > 0 ? seconds : 1.0);
            string fsType = (esp32DestPath.StartsWith("/sd/", StringComparison.OrdinalIgnoreCase) || esp32DestPath.Equals("/sd", StringComparison.OrdinalIgnoreCase)) ? "SD" : "LFS";
            System.Diagnostics.Debug.WriteLine($"[{fsType}_UPLOAD]: {fileName} ({fileSize / 1024.0:F1} KB) -> ESP32 in {seconds:F3}s ({rateKB:F1} KB/s)");

            long finalMTime = new DateTimeOffset(new FileInfo(localFullPath).LastWriteTimeUtc).ToUnixTimeSeconds();
            progress?.Report(new TransferProgressReport {
                Percent = 100, Status = "Done",
                CompletedPath = destPath, IsDirectoryComplete = false, CompletedSize = fileSize, CompletedMTime = finalMTime
            });
        }

        /// <summary>
        /// Downloads a file in a single HTTP GET stream (used for small files, LittleFS, or non-S3 chips).
        /// </summary>
        public async Task DownloadFileSimpleAsync(string esp32SourcePath, string localDestPath, string baseUrl, IProgress<TransferProgressReport>? progress, long expectedSize = -1)
        {
            string fileName = Path.GetFileName(esp32SourcePath);
            progress?.Report(new TransferProgressReport { Status = "Downloading: " + fileName, IsIndeterminate = true });

            var sw = System.Diagnostics.Stopwatch.StartNew();

            var response = await _http.GetAsync($"{baseUrl}{EspApi.Download}?path={Uri.EscapeDataString(esp32SourcePath)}", HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            
            long remoteMTime = 0;
            if (response.Headers.TryGetValues("X-File-MTime", out var mtimeValues))
                long.TryParse(mtimeValues.FirstOrDefault(), out remoteMTime);

            long totalRead = 0;
            using (var fs = new FileStream(localDestPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var stream = await response.Content.ReadAsStreamAsync())
            {
                long totalBytes = response.Content.Headers.ContentLength ?? expectedSize;
                byte[] buffer = new byte[81920]; // 80KB buffer matching .NET default
                int bytesRead;
                long lastReportTick = 0;

                while ((bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                {
                    await fs.WriteAsync(buffer, 0, bytesRead);
                    totalRead += bytesRead;

                    long currentTick = Environment.TickCount64;
                    if (currentTick - lastReportTick >= 100 || totalRead == totalBytes) // throttle to 10fps
                    {
                        lastReportTick = currentTick;
                        if (totalBytes > 0)
                        {
                            progress?.Report(new TransferProgressReport
                            {
                                Percent = (double)totalRead / totalBytes * 100,
                                Status = $"Downloading: {fileName} ({(totalRead / 1024):F0}/{(totalBytes / 1024):F0} KB)"
                            });
                        }
                        else
                        {
                            progress?.Report(new TransferProgressReport
                            {
                                IsIndeterminate = true,
                                Status = $"Downloading: {fileName} ({(totalRead / 1024):F0} KB)"
                            });
                        }
                    }
                }
            }

            if (remoteMTime > 0)
            {
                ApplyHistoricalTimestamp(localDestPath, remoteMTime);
            }

            sw.Stop();
            double seconds = sw.Elapsed.TotalSeconds;
            double rateKB = (totalRead / 1024.0) / (seconds > 0 ? seconds : 0.001);
            string fsType = esp32SourcePath.StartsWith("/sdcard") ? "SD" : "FLASH";
            System.Diagnostics.Debug.WriteLine($"[{fsType}_DOWNLOAD_SIMPLE]: {fileName} ({totalRead / 1024.0:F1} KB) <- ESP32 in {seconds:F3}s ({rateKB:F1} KB/s)");
            
            progress?.Report(new TransferProgressReport { 
                Percent = 100, Status = "Done", 
                CompletedPath = localDestPath, CompletedSize = totalRead, IsDirectoryComplete = false, CompletedMTime = remoteMTime 
            });
        }

        /// <summary>
        /// High-speed download: Uses 4 concurrent HTTP streams for large SD card files on ESP32-S3 boards.
        /// Automatically falls back to single-stream download for LittleFS or older ESP32 chips.
        /// </summary>
        public async Task DownloadFileAsync(string esp32SourcePath, string localDestPath, string baseUrl, IProgress<TransferProgressReport>? progress, long expectedSize = -1)
        {
            string fileName = Path.GetFileName(esp32SourcePath);
            long totalBytes = expectedSize;

            // Only allow 4-stream downloads on ESP32-S3 boards. Standard ESP32/C3/S2 use 1-stream.
            bool isS3 = _connectionService.CurrentChipInfo?.Model?.Contains("S3", StringComparison.OrdinalIgnoreCase) == true;
            bool isLittleFS = !esp32SourcePath.StartsWith("/sd", StringComparison.OrdinalIgnoreCase);

            if (!isS3 || isLittleFS || totalBytes <= 0 || totalBytes < 512 * 1024)
            {
                await DownloadFileSimpleAsync(esp32SourcePath, localDestPath, baseUrl, progress, totalBytes);
                return;
            }

            progress?.Report(new TransferProgressReport { Status = "Downloading: " + fileName, IsIndeterminate = false, Percent = 0 });

            var sw = System.Diagnostics.Stopwatch.StartNew();

            int numChunks = 4;
            long chunkSize = totalBytes / numChunks;

            // Pre-allocate the destination file to its full length to allow threads to write to their seek positions
            try
            {
                using (var fs = new FileStream(localDestPath, FileMode.Create, FileAccess.Write, FileShare.Write))
                {
                    fs.SetLength(totalBytes);
                }
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to pre-allocate destination file: {ex.Message}", ex);
            }

            long totalRead = 0;
            object lockObj = new object();
            long lastReportTick = 0;

            var tasks = new List<Task<long>>();
            for (int i = 0; i < numChunks; i++)
            {
                long start = i * chunkSize;
                long end = (i == numChunks - 1) ? totalBytes - 1 : (start + chunkSize - 1);
                
                tasks.Add(DownloadChunkAsync(esp32SourcePath, localDestPath, baseUrl, start, end, bytesRead =>
                {
                    lock (lockObj)
                    {
                        totalRead += bytesRead;
                        long currentTick = Environment.TickCount64;
                        if (currentTick - lastReportTick >= 100 || totalRead == totalBytes)
                        {
                            lastReportTick = currentTick;
                            progress?.Report(new TransferProgressReport
                            {
                                Percent = (double)totalRead / totalBytes * 100,
                                Status = $"Downloading: {fileName} ({(totalRead / 1024):F0}/{(totalBytes / 1024):F0} KB)"
                            });
                        }
                    }
                }));
            }

            long[] mtimes = await Task.WhenAll(tasks);

            long finalMTime = mtimes.FirstOrDefault(m => m > 0);
            if (finalMTime > 0)
            {
                ApplyHistoricalTimestamp(localDestPath, finalMTime);
            }

            sw.Stop();
            double seconds = sw.Elapsed.TotalSeconds;
            double rateKB = (totalBytes / 1024.0) / (seconds > 0 ? seconds : 1.0);
            string fsType = (esp32SourcePath.StartsWith("/sd/", StringComparison.OrdinalIgnoreCase) || esp32SourcePath.Equals("/sd", StringComparison.OrdinalIgnoreCase)) ? "SD" : "LFS";
            System.Diagnostics.Debug.WriteLine($"[{fsType}_DOWNLOAD_QUAD]: {fileName} ({totalBytes / 1024.0:F1} KB) <- ESP32 in {seconds:F3}s ({rateKB:F1} KB/s)");
            
            progress?.Report(new TransferProgressReport { 
                Percent = 100, Status = "Done", 
                CompletedPath = localDestPath, CompletedSize = totalBytes, IsDirectoryComplete = false, CompletedMTime = finalMTime 
            });
        }

        private async Task<long> DownloadChunkAsync(string esp32SourcePath, string localDestPath, string baseUrl, long start, long end, Action<int> onBytesRead)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}{EspApi.Download}?path={Uri.EscapeDataString(esp32SourcePath)}");
            request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(start, end);

            using (var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();

                long remoteMTime = 0;
                if (response.Headers.TryGetValues("X-File-MTime", out var mtimeValues))
                    long.TryParse(mtimeValues.FirstOrDefault(), out remoteMTime);

                using (var stream = await response.Content.ReadAsStreamAsync())
                using (var fs = new FileStream(localDestPath, FileMode.Open, FileAccess.Write, FileShare.Write))
                {
                    fs.Position = start;
                    byte[] buffer = new byte[32768];
                    int bytesRead;
                    while ((bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        await fs.WriteAsync(buffer, 0, bytesRead);
                        onBytesRead(bytesRead);
                    }
                }
                return remoteMTime;
            }
        }

        public async Task UploadFolderAsync(string localFolderPath, string esp32DestPath, string baseUrl, string folderName, IProgress<TransferProgressReport>? progress)
        {
            // 1. Create Directories
            var allDirs = Directory.GetDirectories(localFolderPath, "*", SearchOption.AllDirectories).ToList();
            allDirs.Insert(0, localFolderPath);

            foreach (var dir in allDirs)
            {
                string relative = Path.GetRelativePath(Path.GetDirectoryName(localFolderPath) ?? localFolderPath, dir).Replace("\\", "/");
                string destPath = (esp32DestPath.TrimEnd('/') + "/" + relative).Replace("//", "/");
                await CreateDirectoryAsync(destPath, baseUrl);
                
                long dirMTime = new DateTimeOffset(new DirectoryInfo(dir).LastWriteTimeUtc).ToUnixTimeSeconds();
                progress?.Report(new TransferProgressReport {
                    Percent = 0, Status = $"Created Folder: {Path.GetFileName(dir)}",
                    CompletedPath = destPath, IsDirectoryComplete = true, CompletedSize = 0, CompletedMTime = dirMTime
                });
            }

            // 2. Upload Files
            var files = Directory.GetFiles(localFolderPath, "*", SearchOption.AllDirectories);
            int count = 0;

            foreach (var file in files)
            {
                string relative = Path.GetRelativePath(localFolderPath, file).Replace("\\", "/");
                string folderAndFile = (folderName + "/" + relative).Replace("//", "/");
                string destPath = (esp32DestPath.TrimEnd('/') + "/" + folderAndFile).Replace("//", "/");

                long fileSize = new FileInfo(file).Length;
                long finalMTime = new DateTimeOffset(new FileInfo(file).LastWriteTimeUtc).ToUnixTimeSeconds();

                // Inject placeholder instantly
                progress?.Report(new TransferProgressReport {
                    Percent = count, Status = $"Starting: {Path.GetFileName(file)}",
                    CompletedPath = destPath, IsDirectoryComplete = false, CompletedSize = 0, CompletedMTime = finalMTime
                });

                using (var fileStream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var fileProgress = progress != null ? new Progress<TransferProgressReport>(r =>
                    {
                        progress.Report(new TransferProgressReport
                        {
                            Percent = count,
                            Status = $"File {count + 1}/{files.Length}: {Path.GetFileName(file)} ({r.Status.Substring(r.Status.IndexOf('('))}"
                        });
                    }) : null;

                    await UploadStreamAsync(fileStream, destPath, fileSize, finalMTime, baseUrl, fileProgress, Path.GetFileName(file));
                }
                
                progress?.Report(new TransferProgressReport {
                    Percent = count, Status = $"Finished: {Path.GetFileName(file)}",
                    CompletedPath = destPath, IsDirectoryComplete = false, CompletedSize = fileSize, CompletedMTime = finalMTime
                });
                count++;
            }
        }

        public async Task DownloadFolderAsync(string esp32SourcePath, string localRootPath, string baseUrl, IProgress<TransferProgressReport>? progress)
        {
            var allItems = new List<FileItem>();
            await GetRecursiveFileListInternal(esp32SourcePath, baseUrl, allItems);

            int count = 0;
            foreach (var item in allItems)
            {
                progress?.Report(new TransferProgressReport
                {
                    Percent = count,
                    Status = $"Downloading ({count + 1}/{allItems.Count}): {item.Name}"
                });

                string relative = item.Path.Substring(esp32SourcePath.Length).TrimStart('/');
                string localPath = Path.Combine(localRootPath, relative.Replace("/", "\\"));
                
                if (!item.IsDirectory)
                {
                    // Inject placeholder instantly
                    progress?.Report(new TransferProgressReport {
                        Percent = count, Status = $"Starting: {item.Name}",
                        CompletedPath = localPath, IsDirectoryComplete = false, CompletedSize = 0, CompletedMTime = item.mtime
                    });
                }
                
                if (item.IsDirectory)
                {
                    Directory.CreateDirectory(localPath);
                    progress?.Report(new TransferProgressReport {
                        Percent = count, Status = $"Created Folder: {item.Name}",
                        CompletedPath = localPath, IsDirectoryComplete = true, CompletedSize = 0, CompletedMTime = item.mtime
                    });
                    count++;
                    continue;
                }

                string? localDir = Path.GetDirectoryName(localPath);
                if (localDir != null) Directory.CreateDirectory(localDir);

                using (var response = await _http.GetAsync($"{baseUrl}{EspApi.Download}?path={Uri.EscapeDataString(item.Path)}", HttpCompletionOption.ResponseHeadersRead))
                {
                    response.EnsureSuccessStatusCode();

                    long remoteMTime = 0;
                    if (response.Headers.TryGetValues("X-File-MTime", out var mtimeValues))
                        long.TryParse(mtimeValues.FirstOrDefault(), out remoteMTime);

                    long totalBytes = response.Content.Headers.ContentLength ?? item.Size;
                    long totalRead = 0;

                    using (var fs = new FileStream(localPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    using (var stream = await response.Content.ReadAsStreamAsync())
                    {
                        byte[] buffer = new byte[81920]; // 80KB buffer
                        int bytesRead;
                        long lastReportTick = 0;

                        while ((bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                        {
                            await fs.WriteAsync(buffer, 0, bytesRead);
                            totalRead += bytesRead;

                            long currentTick = Environment.TickCount64;
                            if (currentTick - lastReportTick >= 100 || totalRead == totalBytes)
                            {
                                lastReportTick = currentTick;
                                string sizeStr = totalBytes > 0 ? $"({(totalRead / 1024):F0}/{(totalBytes / 1024):F0} KB)" : $"({(totalRead / 1024):F0} KB)";
                                progress?.Report(new TransferProgressReport
                                {
                                    Percent = count, // Using file count as base progress indicator
                                    Status = $"File {count + 1}/{allItems.Count}: {item.Name} {sizeStr}"
                                });
                            }
                        }
                    }

                    if (remoteMTime > 0)
                    {
                        ApplyHistoricalTimestamp(localPath, remoteMTime);
                    }

                    progress?.Report(new TransferProgressReport {
                        Percent = count, Status = $"Finished: {item.Name}",
                        CompletedPath = localPath, IsDirectoryComplete = false, CompletedSize = totalBytes, CompletedMTime = remoteMTime > 0 ? remoteMTime : item.mtime
                    });
                }
                count++;
            }
        }

        private async Task GetRecursiveFileListInternal(string path, string baseUrl, List<FileItem> result)
        {
            var json = await _http.GetStringAsync($"{baseUrl}{EspApi.List}?path={Uri.EscapeDataString(path)}");
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString };
            var list = JsonSerializer.Deserialize<List<FileItem>>(json, options);
            if (list == null) return;

            foreach (var item in list)
            {
                result.Add(item);
                if (item.IsDirectory) await GetRecursiveFileListInternal(item.Path, baseUrl, result);
            }
        }

        public async Task<List<FileItem>> GetRecursiveFileListAsync(string path, string baseUrl)
        {
            var result = new List<FileItem>();
            var json = await _http.GetStringAsync($"{baseUrl}{EspApi.List}?path={Uri.EscapeDataString(path)}");
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString };
            var list = JsonSerializer.Deserialize<List<FileItem>>(json, options);
            
            if (list == null) return result;

            foreach (var item in list)
            {
                if (item.IsDirectory)
                {
                    var subFiles = await GetRecursiveFileListAsync(item.Path, baseUrl);
                    result.AddRange(subFiles);
                }
                else
                {
                    result.Add(item);
                }
            }
            return result;
        }

        public async Task<List<FileItem>> ListDirectoryAsync(string path, string baseUrl)
        {
            var json = await _http.GetStringAsync($"{baseUrl}{EspApi.List}?path={Uri.EscapeDataString(path)}");
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString };
            var list = JsonSerializer.Deserialize<List<FileItem>>(json, options);
            return list ?? new List<FileItem>();
        }

        public async Task DeleteItemsAsync(IEnumerable<FileItem> items, string baseUrl)
        {
            foreach (var item in items)
            {
                await _http.DeleteAsync($"{baseUrl}{EspApi.Delete}?path={Uri.EscapeDataString(item.Path)}");
            }
        }

        public async Task RenameItemAsync(string oldPath, string newPath, string baseUrl)
        {
            await _http.GetAsync($"{baseUrl}{EspApi.Rename}?old={Uri.EscapeDataString(oldPath)}&new={Uri.EscapeDataString(newPath)}");
        }

        public async Task CopyItemAsync(string oldPath, string newPath, string baseUrl)
        {
            await _http.GetAsync($"{baseUrl}{EspApi.Copy}?old={Uri.EscapeDataString(oldPath)}&new={Uri.EscapeDataString(newPath)}");
        }

        public async Task CreateDirectoryAsync(string path, string baseUrl)
        {
            await _http.GetAsync($"{baseUrl}{EspApi.MkDir}?path={Uri.EscapeDataString(path)}");
        }

        public string GetNextAvailableName(string originalName, List<string> existingNames, int maxLen = 0)
        {
            string nameOnly = Path.GetFileNameWithoutExtension(originalName);
            string ext = Path.GetExtension(originalName);

            // Strip existing " - Copy" or " - Copy (N)" suffix if present
            var match = Regex.Match(nameOnly, @"^(.*?)\s*-\s*Copy(?:\s*\((\d+)\))?$", RegexOptions.IgnoreCase);
            if (match.Success)
            {
                nameOnly = match.Groups[1].Value;
            }

            // Truncate base name initially if original name exceeds maxLen
            if (maxLen > 0 && (nameOnly.Length + ext.Length) > maxLen)
            {
                int allowedLen = Math.Max(1, maxLen - ext.Length);
                if (nameOnly.Length > allowedLen)
                {
                    nameOnly = nameOnly.Substring(0, allowedLen);
                }
            }

            string initialCheck = $"{nameOnly}{ext}";
            if (!existingNames.Contains(initialCheck, StringComparer.OrdinalIgnoreCase) &&
                (maxLen == 0 || initialCheck.Length <= maxLen))
            {
                return initialCheck;
            }

            int count = 1;
            while (true)
            {
                string suffix = (count == 1) ? " - Copy" : $" - Copy ({count})";
                string targetBase = nameOnly;

                if (maxLen > 0)
                {
                    int allowedBaseLen = maxLen - ext.Length - suffix.Length;
                    if (allowedBaseLen > 0 && targetBase.Length > allowedBaseLen)
                    {
                        targetBase = targetBase.Substring(0, allowedBaseLen);
                    }
                }

                string candidate = $"{targetBase}{suffix}{ext}";
                if (!existingNames.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                {
                    return candidate;
                }

                count++;
            }
        }

        private static async Task EnsureUploadChunkSuccessAsync(HttpResponseMessage response, long sentTotal, string destPath)
        {
            if (response.IsSuccessStatusCode)
            {
                return;
            }

            string errDetails = "";
            try 
            { 
                errDetails = (await response.Content.ReadAsStringAsync()).Trim(); 
            } 
            catch { }

            int status = (int)response.StatusCode;
            string fileName = Path.GetFileName(destPath);
            bool isSd = destPath.StartsWith("/sd", StringComparison.OrdinalIgnoreCase);
            string targetFs = isSd ? "SD card" : "LittleFS";

            if (errDetails.Contains("Filename exceeds", StringComparison.OrdinalIgnoreCase))
            {
                throw new Exception($"Upload failed for '{fileName}': {errDetails}");
            }

            bool isStorageFull = status == 507 
                || errDetails.Contains("Write Err", StringComparison.OrdinalIgnoreCase)
                || errDetails.Contains("Insufficient Storage", StringComparison.OrdinalIgnoreCase);

            if (isStorageFull)
            {
                if (!isSd && sentTotal == 0 && fileName.Length > 22)
                {
                    throw new Exception(
                        $"Upload failed for '{fileName}' ({fileName.Length} chars). " +
                        $"LittleFS could not open the upload file — either LittleFS is full, or your ESP32 board is still running older lfsFileServer.h firmware that appends '.tmp.4691' (+9 chars > 31-char limit).");
                }
                throw new Exception($"Upload failed for '{fileName}'. {targetFs} is full.");
            }

            string reason = string.IsNullOrWhiteSpace(errDetails) ? response.StatusCode.ToString() : $"{response.StatusCode} ({errDetails})";
            throw new Exception($"Upload Failed at offset {sentTotal}: {reason}");
        }
    }
}
