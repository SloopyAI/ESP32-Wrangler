using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;

namespace ESP32_Wrangler.Services
{
    public class ImageProcessingResult
    {
        public bool IsSuccess { get; set; }
        public string? ProcessedPath { get; set; }
        public bool IsModified { get; set; }
    }

    public class ImageProcessingService
    {
        private readonly HttpClient _http;
        private readonly UserOptions _options;

        public ImageProcessingService(HttpClient http, UserOptions options)
        {
            _http = http;
            _options = options;
        }

        /// <summary>
        /// Downloads an image from an HTTP/HTTPS URL into the target local directory.
        /// </summary>
        public async Task<string> DownloadWebFileAsync(string url, string targetDir)
        {
            string fileName = "web_drop_image";
            try
            {
                Uri uri = new Uri(url);
                fileName = Path.GetFileName(uri.LocalPath);
                if (string.IsNullOrEmpty(fileName) || !fileName.Contains("."))
                    fileName = $"web_drop_{DateTime.Now:HHmmss}.jpg";
            }
            catch { fileName = $"web_drop_{DateTime.Now:HHmmss}.jpg"; }

            byte[] bytes;
            using (var response = await _http.GetAsync(url))
            {
                response.EnsureSuccessStatusCode();
                bytes = await response.Content.ReadAsByteArrayAsync();
            }

            string destPath = Path.Combine(targetDir, fileName);
            await File.WriteAllBytesAsync(destPath, bytes);
            return destPath;
        }

        /// <summary>
        /// Displays the interactive Image Processor window allowing cropping, resizing, dithering,
        /// and format conversion (JPEG/PNG/BMP/RGB565) before uploading to an ESP32 or saving locally.
        /// </summary>
        public ImageProcessingResult ProcessImage(byte[] bytes, string fileName, string intermediateDir, bool isTargetEsp32, Window owner, Func<string, bool>? conflictChecker = null)
        {
            Directory.CreateDirectory(intermediateDir);

            using (var ms = new MemoryStream(bytes))
            {
                var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                var dialog = new ImageProcessorWindow(decoder.Frames[0], fileName, intermediateDir, isTargetEsp32, _options, bytes) 
                { 
                    Owner = owner 
                };

                if (conflictChecker != null)
                {
                    dialog.ConflictChecker = conflictChecker;
                }

                if (dialog.ShowDialog() == true && dialog.ProcessedPath != null)
                {
                    return new ImageProcessingResult { IsSuccess = true, ProcessedPath = dialog.ProcessedPath, IsModified = dialog.IsModified };
                }
            }

            return new ImageProcessingResult { IsSuccess = false, IsModified = false };
        }
    }
}
