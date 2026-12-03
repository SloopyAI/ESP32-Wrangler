using System;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ESP32_Wrangler.Services
{
    public class DocumentationContext
    {
        public string Markdown { get; set; } = "";
        public string TempFolder { get; set; } = "";
        public string MdFilePath => Path.Combine(TempFolder, "notes.md");
    }

    public class ProjectBundle
    {
        public string Name { get; set; } = "Unknown Project";
        public string Version { get; set; } = "v1.0";
        public string Summary { get; set; } = "";
        public string ZipPath { get; set; } = "";
        public string BundleFileName => IsFolder ? Path.GetFileName(FolderPath) : Path.GetFileName(ZipPath);
        public ImageSource? PreviewImage { get; set; }
        public string Notes { get; set; } = "";
        public string? PreviewVideoPath { get; set; }
        public bool IsVideo => !string.IsNullOrEmpty(PreviewVideoPath);
        public bool HasFirmware { get; set; }
        public bool HasLFS { get; set; }
        public bool HasSource { get; set; }

        public bool IsFolder { get; set; }
        public string FolderPath { get; set; } = "";
        public int SubItemCount { get; set; }

        public string? BoardName { get; set; }
        public bool HasBoardName => !string.IsNullOrWhiteSpace(BoardName);

        public DocumentationContext ExtractDocumentation()
        {
            var ctx = new DocumentationContext();
            ctx.TempFolder = Path.Combine(Path.GetTempPath(), "ESP32_Wrangler_Docs", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(ctx.TempFolder);

            string[] imgExts = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".ico", ".webp" };
            using (var fs = new FileStream(ZipPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (ZipArchive archive = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                foreach (var entry in archive.Entries)
                {
                    string ext = Path.GetExtension(entry.Name).ToLower();
                    bool isMd = entry.Name.Equals("notes.md", StringComparison.OrdinalIgnoreCase);
                    bool isRootMedia = (!entry.FullName.Contains("/") && !entry.FullName.Contains("\\")) && (imgExts.Contains(ext) || ext == ".mp4");
                    bool isUserAddedImage = entry.FullName.Replace("\\", "/").StartsWith("user added files/", StringComparison.OrdinalIgnoreCase) && imgExts.Contains(ext);

                    if (isMd || isRootMedia)
                    {
                        var target = Path.Combine(ctx.TempFolder, entry.Name);
                        entry.ExtractToFile(target, true);
                        if (isMd) ctx.Markdown = File.ReadAllText(target);
                    }
                    else if (isUserAddedImage)
                    {
                        var target = Path.Combine(ctx.TempFolder, entry.FullName.Replace("/", "\\"));
                        var dir = Path.GetDirectoryName(target);
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                        entry.ExtractToFile(target, true);
                    }
                }
            }
            return ctx;
        }

        public void ExtractVideo()
        {
            if (PreviewVideoPath != "[PENDING]") return;

            try
            {
                using (var fs = new FileStream(ZipPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (ZipArchive archive = new ZipArchive(fs, ZipArchiveMode.Read))
                {
                    var videoEntry = archive.Entries.FirstOrDefault(e =>
                        !e.FullName.Contains("/") && !e.FullName.Contains("\\") &&
                        e.Name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase));

                    if (videoEntry != null)
                    {
                        string safeBundleName = string.Join("_", Name.Split(Path.GetInvalidFileNameChars()));
                        string videoDir = Path.Combine(Path.GetTempPath(), "ESP32_Wrangler_Videos");
                        Directory.CreateDirectory(videoDir);
                        string tempPath = Path.Combine(videoDir, $"ESP32_Wrangler_{safeBundleName}_{videoEntry.Name}");
                        videoEntry.ExtractToFile(tempPath, true);
                        PreviewVideoPath = tempPath;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ProjectBundle] Failed on-demand video extraction: {ex.Message}");
                PreviewVideoPath = ""; // Reset so we don't try again
            }
        }
    }

    /// <summary>
    /// Service responsible for scanning, indexing, and loading project bundle ZIP files and subfolders
    /// from the application Gallery directory into observable model collections for the UI.
    /// </summary>
    public static class GalleryService
    {
        /// <summary>
        /// Scans the specified gallery path (or the default Gallery directory) and returns an observable collection
        /// of <see cref="ProjectBundle"/> instances with parsed metadata, thumbnails, and notes.
        /// </summary>
        /// <param name="targetPath">Optional subfolder path within the Gallery to scan; defaults to the root Gallery path.</param>
        public static ObservableCollection<ProjectBundle> LoadBundles(string? targetPath = null)
        {
            try
            {
                string videoDir = Path.Combine(Path.GetTempPath(), "ESP32_Wrangler_Videos");
                if (Directory.Exists(videoDir))
                {
                    foreach (var file in Directory.GetFiles(videoDir))
                    {
                        string fileName = Path.GetFileName(file);
                        if (fileName.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) && 
                            fileName.IndexOf("ESP32_Wrangler", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            try { File.Delete(file); } catch { }
                        }
                    }
                }
            }
            catch { }

            var bundles = new ObservableCollection<ProjectBundle>();
            
            string bundlesPath = string.IsNullOrEmpty(targetPath) ? GetGalleryPath() : targetPath;

            if (!Directory.Exists(bundlesPath))
            {
                if (!string.IsNullOrEmpty(targetPath)) return bundles; // return empty if missing subfolder
                Directory.CreateDirectory(bundlesPath);
            }

            try 
            {
                var dirs = Directory.GetDirectories(bundlesPath).OrderBy(d => Path.GetFileName(d)).ToList();
                foreach (var dir in dirs)
                {
                    string name = Path.GetFileName(dir);
                    int itemCount = Directory.GetFileSystemEntries(dir).Length;
                    var bundle = new ProjectBundle 
                    {
                        Name = name,
                        IsFolder = true,
                        FolderPath = dir,
                        SubItemCount = itemCount,
                        Summary = $"Subdirectory • {itemCount} items"
                    };
                    
                    try {
                        string iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Images", "folderIcon.png");
                        if (!File.Exists(iconPath)) iconPath = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "Assets", "Images", "folderIcon.png"));
                        if (File.Exists(iconPath))
                        {
                            var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                            bitmap.BeginInit();
                            bitmap.UriSource = new Uri(iconPath);
                            bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                            bitmap.EndInit();
                            bitmap.Freeze();
                            bundle.PreviewImage = bitmap;
                        }
                    } catch { }

                    bundles.Add(bundle);
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Error loading dirs: {ex.Message}"); }

            var zipFiles = Directory.GetFiles(bundlesPath, "*.zip")
                .OrderBy(f => !Path.GetFileName(f).StartsWith("BridgeToOTA", StringComparison.OrdinalIgnoreCase))
                .ThenBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var zipFile in zipFiles)
            {
                try
                {
                    var bundle = ParseZipBundle(zipFile);
                    if (bundle != null) bundles.Add(bundle);
                }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Error loading {zipFile}: {ex.Message}"); }
            }

            return bundles;
        }

        public static string GetGalleryPath()
        {
            string bundlesPath = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "Gallery"));
            if (!Directory.Exists(bundlesPath))
            {
                bundlesPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Gallery");
            }
            if (!Directory.Exists(bundlesPath)) Directory.CreateDirectory(bundlesPath);
            return bundlesPath;
        }

        private static ProjectBundle? ParseZipBundle(string zipPath)
        {
            try
            {
                var bundle = new ProjectBundle { ZipPath = zipPath, Name = Path.GetFileNameWithoutExtension(zipPath) };
                using (var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (ZipArchive archive = new ZipArchive(fs, ZipArchiveMode.Read))
                {
                    string[] preferred = { "icon", "preview", "cover", "image", "screenshot", "screen", "thumbnail" };
                    string[] imgExts = { ".png", ".jpg", ".jpeg", ".bmp", ".webp" };
                    
                    ZipArchiveEntry? notesEntry = null;
                    ZipArchiveEntry? imgEntry = null;
                    ZipArchiveEntry? videoEntry = null;
                    bool foundPreferred = false;

                    foreach (var entry in archive.Entries)
                    {
                        string lowerName = entry.Name.ToLower();
                        string lowerFull = entry.FullName.ToLower();

                        if (lowerName == "firmware.bin") bundle.HasFirmware = true;
                        if (lowerFull.StartsWith("data/")) bundle.HasLFS = true;
                        if (lowerFull.StartsWith("source code/")) bundle.HasSource = true;

                        if (lowerName == "notes.md") notesEntry = entry;

                        // Image/Video Discovery (Root folder only)
                        if (!lowerFull.Contains("/") && !lowerFull.Contains("\\"))
                        {
                            string ext = Path.GetExtension(lowerName);
                            if (imgExts.Contains(ext))
                            {
                                bool isPreferred = preferred.Any(p => Path.GetFileNameWithoutExtension(lowerName).Equals(p, StringComparison.OrdinalIgnoreCase));
                                if (!foundPreferred || isPreferred)
                                {
                                    imgEntry = entry;
                                    if (isPreferred) foundPreferred = true;
                                }
                            }
                            if (lowerName.EndsWith(".mp4")) videoEntry = entry;
                        }
                    }

                    // --- Process Discovered Entries ---
                    if (notesEntry != null)
                    {
                        using (StreamReader reader = new StreamReader(notesEntry.Open()))
                        {
                            bundle.Notes = reader.ReadToEnd();
                            ParseNotesMetadata(bundle);
                        }
                    }

                    if (imgEntry != null)
                    {
                        using (var stream = imgEntry.Open())
                        {
                            var memoryStream = new MemoryStream();
                            stream.CopyTo(memoryStream);
                            memoryStream.Position = 0;
                            var bitmap = new BitmapImage();
                            bitmap.BeginInit();
                            bitmap.StreamSource = memoryStream;
                            bitmap.CacheOption = BitmapCacheOption.OnLoad;
                            bitmap.EndInit();
                            bitmap.Freeze();
                            bundle.PreviewImage = bitmap;
                        }
                    }
                    else if (videoEntry != null)
                    {
                        // --- THUMBNAIL CACHE LOGIC ---
                        string cacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ESP32_Wrangler", "Thumbnails");
                        if (!Directory.Exists(cacheDir)) Directory.CreateDirectory(cacheDir);

                        string cacheKey = Path.GetFileName(zipPath) + ".jpg";
                        string cachePath = Path.Combine(cacheDir, cacheKey);
                        bool cacheValid = false;

                        if (File.Exists(cachePath))
                        {
                            var zipInfo = new FileInfo(zipPath);
                            var cacheInfo = new FileInfo(cachePath);
                            if (cacheInfo.LastWriteTime >= zipInfo.LastWriteTime) cacheValid = true;
                        }

                        if (cacheValid)
                        {
                            try
                            {
                                var bitmap = new BitmapImage();
                                bitmap.BeginInit();
                                bitmap.UriSource = new Uri(cachePath);
                                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                                bitmap.EndInit();
                                bitmap.Freeze();
                                bundle.PreviewImage = bitmap;
                                bundle.PreviewVideoPath = "[PENDING]"; // Defer extraction
                            }
                            catch { cacheValid = false; }
                        }

                        if (!cacheValid)
                        {
                            // Slow path: Extract once to get the thumb
                            string tempDir = Path.Combine(Path.GetTempPath(), "ESP32_Wrangler_Thumbs", Guid.NewGuid().ToString("N"));
                            Directory.CreateDirectory(tempDir);
                            string tempVidPath = Path.Combine(tempDir, videoEntry.Name);
                            videoEntry.ExtractToFile(tempVidPath, true);
                            
                            var thumb = ThumbnailService.GetThumbnail(tempVidPath, 400, 300);
                            if (thumb is BitmapSource bs)
                            {
                                bundle.PreviewImage = thumb;
                                SaveThumbnailToCache(bs, cachePath);
                            }
                            
                            // Cleanup temp video after thumbing
                            try { Directory.Delete(tempDir, true); } catch { }
                            
                            bundle.PreviewVideoPath = "[PENDING]";
                        }
                    }
                    else
                    {
                        LoadDefaultIcon(bundle);
                    }
                }
                return bundle;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[GalleryService] Fail on {Path.GetFileName(zipPath)}: {ex.Message}");
                return null;
            }
        }

        private static void SaveThumbnailToCache(BitmapSource bitmap, string path)
        {
            try
            {
                var encoder = new JpegBitmapEncoder { QualityLevel = 80 };
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var fs = new FileStream(path, FileMode.Create))
                {
                    encoder.Save(fs);
                }
            }
            catch { }
        }

        private static void ParseNotesMetadata(ProjectBundle bundle)
        {
            // 1. Extract Title
            var titleMatch = Regex.Match(bundle.Notes, @"^#\s*(.+)$", RegexOptions.Multiline);
            if (titleMatch.Success)
            {
                var cleanTitle = titleMatch.Groups[1].Value.Trim();
                if (!string.IsNullOrEmpty(cleanTitle)) bundle.Name = cleanTitle;
            }

            // 2. Summary Extraction
            int summaryIdx = bundle.Notes.IndexOf("Project Summary", StringComparison.OrdinalIgnoreCase);
            if (summaryIdx >= 0)
            {
                int startOfContent = bundle.Notes.IndexOf('\n', summaryIdx);
                if (startOfContent >= 0)
                {
                    startOfContent++;
                    int nextHeader = bundle.Notes.IndexOf("\n#", startOfContent);
                    string rawContent = (nextHeader >= 0)
                        ? bundle.Notes.Substring(startOfContent, nextHeader - startOfContent)
                        : bundle.Notes.Substring(startOfContent);

                    rawContent = Regex.Replace(rawContent, @"!\[.*?\]\(.*?\)", "");
                    rawContent = Regex.Replace(rawContent, @"(?mi)^\*\*Bundle build date:.*?\*\*.*$", "", RegexOptions.IgnoreCase);

                    var lines = rawContent.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(l => l.Trim())
                        .Where(l => !string.IsNullOrEmpty(l));

                    bundle.Summary = string.Join(" ", lines);
                }
            }

            if (string.IsNullOrWhiteSpace(bundle.Summary))
            {
                var paragraphs = bundle.Notes.Split(new[] { "\r\n\r\n", "\n\n" }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(p => p.Trim())
                    .Where(p => !p.StartsWith("#") && !p.StartsWith("![") && !p.ToLower().Contains("bundle build date"))
                    .ToList();
                if (paragraphs.Count > 0)
                {
                    var lines = paragraphs[0].Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(l => l.Trim())
                        .Where(l => !string.IsNullOrEmpty(l));
                    bundle.Summary = string.Join(" ", lines);
                }
            }

            // 3. Extract Board Name / Board ID
            var boardMatch = Regex.Match(bundle.Notes, @"\|\s*\*\*(?:Board Name|Board ID)\*\*\s*\|\s*([^|]+)\|", RegexOptions.IgnoreCase);
            if (boardMatch.Success)
            {
                var parsedBoard = boardMatch.Groups[1].Value.Trim();
                if (!string.IsNullOrWhiteSpace(parsedBoard))
                {
                    bundle.BoardName = parsedBoard;
                }
            }
        }

        private static void LoadDefaultIcon(ProjectBundle bundle)
        {
            try
            {
                string defaultIconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Images", "defaultIcon.png");
                if (!File.Exists(defaultIconPath))
                    defaultIconPath = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "Assets", "Images", "defaultIcon.png"));

                if (File.Exists(defaultIconPath))
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.UriSource = new Uri(defaultIconPath);
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    bundle.PreviewImage = bitmap;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[GalleryService] Failed to load default icon: {ex.Message}"); }
        }
        public static void ClearThumbnailCache(string bundleName)
        {
            try
            {
                string cacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ESP32_Wrangler", "Thumbnails");
                string cachePath = Path.Combine(cacheDir, bundleName + ".zip.jpg");
                if (File.Exists(cachePath)) File.Delete(cachePath);
            }
            catch { }
        }
    }
}
