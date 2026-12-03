using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ESP32_Wrangler.Models;

namespace ESP32_Wrangler.Services
{
    public class ProjectScanResult
    {
        public List<BuildEnv> DetectedEnvs { get; set; } = new List<BuildEnv>();
        public string DataDir { get; set; } = "data";
        public string ProjectName { get; set; } = "";
    }

    public class ProjectComponentStatus
    {
        public string SourceStatus { get; set; } = "";
        public bool SourceOk { get; set; }
        public string FirmwareStatus { get; set; } = "";
        public bool FirmwareOk { get; set; }
        public string DataStatus { get; set; } = "";
        public bool DataOk { get; set; }
    }

    public class HarvestResult
    {
        public string NotesContent { get; set; } = "";
        public string? IconEntryName { get; set; }
    }

    public class CarryOverResult
    {
        public List<string> Entries { get; set; } = new List<string>();
        public string? ZipPath { get; set; }
        public string StatusText { get; set; } = "";
        public bool Found => Entries.Count > 0;
    }

    public class RecoveredAssets
    {
        public string? PendingImagePath { get; set; }
        public string? PendingVideoPath { get; set; }
        public string? Summary { get; set; }
        public string? DetailedDescription { get; set; }
    }

    public class BundleService
    {
        private readonly UserOptions _options;

        public BundleService(UserOptions options)
        {
            _options = options;
        }

        public string GetGalleryPath() => GalleryService.GetGalleryPath();

        public string GetStagingNotesPath()
        {
            string appDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ESP32_Wrangler");
            Directory.CreateDirectory(appDataFolder);
            return Path.Combine(appDataFolder, "tempNotes.md");
        }

        /// <summary>
        /// Scans a raw Markdown document to extract the project summary blurb located under '## Project Summary'.
        /// </summary>
        /// <param name="md">The full markdown text content.</param>
        /// <returns>Extracted summary text, or empty string if not found.</returns>
        public string ExtractSummaryFromMarkdown(string md)
        {
            try
            {
                string header = "## Project Summary";
                int startIdx = md.IndexOf(header, StringComparison.OrdinalIgnoreCase);
                if (startIdx == -1) return "";

                string afterHeader = md.Substring(startIdx + header.Length).Trim();
                
                int endIdx = afterHeader.IndexOf("**Bundle build date:**", StringComparison.OrdinalIgnoreCase);
                if (endIdx == -1) endIdx = afterHeader.IndexOf("## ", StringComparison.OrdinalIgnoreCase);

                if (endIdx != -1) return afterHeader.Substring(0, endIdx).Trim();
                return afterHeader.Trim();
            }
            catch { return ""; }
        }

        public string ExtractDescriptionFromMarkdown(string md)
        {
            if (string.IsNullOrWhiteSpace(md)) return "";
            try
            {
                string[] patterns = { "## Project description", "## Detailed Project description" };
                int headerIdx = -1;
                string foundPattern = "";
                
                foreach (var p in patterns)
                {
                    headerIdx = md.LastIndexOf(p, StringComparison.OrdinalIgnoreCase);
                    if (headerIdx != -1) 
                    {
                        foundPattern = p;
                        break;
                    }
                }

                if (headerIdx == -1) return "";

                string recovered = md.Substring(headerIdx + foundPattern.Length).Trim();
                if (recovered.EndsWith("---")) recovered = recovered.Substring(0, recovered.Length - 3).Trim();

                return recovered;
            }
            catch { return ""; }
        }

        public bool IsSubstantialDescription(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            
            bool containsPlaceholder = text.Contains("Don't be lazy", StringComparison.OrdinalIgnoreCase);
            if (containsPlaceholder) return false;

            string trimmed = text.Trim();
            int lineCount = trimmed.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Length;
            bool hasBullets = trimmed.Contains("- ") || trimmed.Contains("* ");

            return (trimmed.Length > 100 || lineCount > 4 || hasBullets);
        }

        private void DeleteEntryIfExists(ZipArchive archive, string entryName)
        {
            var existing = archive.GetEntry(entryName);
            existing?.Delete();
        }

        private void CreateEntrySafe(ZipArchive archive, string sourceFile, string entryName)
        {
            DeleteEntryIfExists(archive, entryName);
            archive.CreateEntryFromFile(sourceFile, entryName);
        }

        /// <summary>
        /// Recursively archives a local directory into a ZipArchive instance, with optional filtering to include
        /// only recognized C/C++ source code and headers.
        /// </summary>
        /// <param name="archive">Target ZipArchive opened in Update or Create mode.</param>
        /// <param name="sourcePath">Absolute disk path of the source directory.</param>
        /// <param name="entryRoot">Root prefix within the zip archive.</param>
        /// <param name="onlyCode">When true, ignores binaries and non-code assets using BundleNotesService rules.</param>
        public void AddDirectoryToZip(ZipArchive archive, string sourcePath, string entryRoot, bool onlyCode = false)
        {
            if (!Directory.Exists(sourcePath)) return;

            if (onlyCode)
            {
                var resolved = BundleNotesService.ResolveSourceFiles(sourcePath);
                foreach (var rf in resolved)
                {
                    string zipEntryName = Path.Combine(entryRoot, rf.RelativePath).Replace("\\", "/");
                    CreateEntrySafe(archive, rf.DiskPath, zipEntryName);
                }
                return;
            }

            var files = Directory.GetFiles(sourcePath, "*.*", SearchOption.AllDirectories);

            foreach (var file in files)
            {
                string ext = Path.GetExtension(file).ToLower();
                if (ext == ".exe" || ext == ".ext") continue;

                string relativePath = file.Substring(sourcePath.Length + 1);
                string zipEntryName = Path.Combine(entryRoot, relativePath).Replace("\\", "/");
                CreateEntrySafe(archive, file, zipEntryName);
            }
        }

        /// <summary>
        /// Inspects a PlatformIO project's filesystem to verify the presence and sizes of source files,
        /// compiled firmware binaries, and LittleFS/SPIFFS data directories.
        /// </summary>
        /// <param name="projectPath">Root path of the PlatformIO project.</param>
        /// <param name="dataDir">Relative name of the filesystem asset directory (e.g. "data" or "root").</param>
        /// <param name="selectedEnv">Currently selected build environment metadata, or null.</param>
        /// <returns>A populated <see cref="ProjectComponentStatus"/> indicating presence and file counts.</returns>
        public ProjectComponentStatus GetComponentStatus(string projectPath, string dataDir, BuildEnv? selectedEnv)
        {
            var status = new ProjectComponentStatus();
            if (string.IsNullOrEmpty(projectPath)) return status;

            try
            {
                // 1. Source Status
                int sourceCount = 0;
                string[] sourceFolders = BundleNotesService.GetStandardSourceDirs(projectPath);

                foreach (var folder in sourceFolders)
                {
                    var fPath = Path.GetFullPath(Path.Combine(projectPath, folder));
                    if (Directory.Exists(fPath))
                    {
                        sourceCount += BundleNotesService.ResolveSourceFiles(fPath).Count;
                    }
                }
                foreach (var absPath in BundleNotesService.GetExtraSourcePaths(projectPath))
                {
                    if (Directory.Exists(absPath))
                    {
                        sourceCount += BundleNotesService.ResolveSourceFiles(absPath).Count;
                    }
                }

                if (File.Exists(Path.Combine(projectPath, "platformio.ini")))
                {
                    sourceCount++;
                }

                if (sourceCount > 0)
                {
                    status.SourceStatus = $"✅ Found {sourceCount} files";
                    status.SourceOk = true;
                }
                else
                {
                    status.SourceStatus = "❌ Source code not found in src/lib/include";
                    status.SourceOk = false;
                }

                // 2. Firmware Status
                if (selectedEnv != null && File.Exists(selectedEnv.BinPath))
                {
                    long size = new FileInfo(selectedEnv.BinPath).Length;
                    status.FirmwareStatus = $"✅ firmware.bin found ({ShellService.FormatSize(size)})";
                    status.FirmwareOk = true;
                }
                else
                {
                    status.FirmwareStatus = "❌ firmware.bin not found";
                    status.FirmwareOk = false;
                }

                // 3. Data Status
                var dataPath = Path.Combine(projectPath, dataDir);
                if (Directory.Exists(dataPath))
                {
                    var files = Directory.GetFiles(dataPath, "*.*", SearchOption.AllDirectories);
                    long totalSize = files.Sum(f => new FileInfo(f).Length);
                    int dataFiles = files.Length;
                    if (dataFiles > 0)
                    {
                        status.DataStatus = $"✅ Found {dataFiles} files in {dataDir}/ ({ShellService.FormatSize(totalSize)})";
                        status.DataOk = true;
                    }
                    else
                    {
                        status.DataStatus = $"❌ Folder found, but {dataDir}/ is empty";
                        status.DataOk = false;
                    }
                }
                else
                {
                    status.DataStatus = $"❌ Folder '{dataDir}' not found";
                    status.DataOk = false;
                }
            }
            catch { }

            return status;
        }

        public async Task<HarvestResult> HarvestMetadataAsync(BundleBuildOptions options)
        {
            return await Task.Run(() =>
            {
                var result = new HarvestResult();
                try
                {
                    string? iconEntryName = null;
                    if (!string.IsNullOrEmpty(options.PendingImagePath)) iconEntryName = "icon" + Path.GetExtension(options.PendingImagePath);
                    else if (!string.IsNullOrEmpty(options.PendingVideoPath)) iconEntryName = "preview.mp4";
                    result.IconEntryName = iconEntryName;

                    // Decision Logic for Description (Strict Parity with original)
                    string? stagingDescription = null;
                    string stagingPath = GetStagingNotesPath();

                    if (File.Exists(stagingPath))
                    {
                        string stagingFullText = File.ReadAllText(stagingPath);
                        stagingDescription = ExtractDescriptionFromMarkdown(stagingFullText);
                    }

                    string? descriptionToUse = stagingDescription;
                    bool isPlaceholder = !string.IsNullOrWhiteSpace(descriptionToUse) && descriptionToUse.Contains("Don't be lazy", StringComparison.OrdinalIgnoreCase);

                    if (string.IsNullOrWhiteSpace(descriptionToUse) || isPlaceholder)
                    {
                        // If staging is empty/placeholder, only use recovery if AI is enabled
                        descriptionToUse = options.UseAiDescription ? options.RecoveredDescription : null;
                    }
                    else if (options.UseAiDescription && !string.IsNullOrWhiteSpace(options.RecoveredDescription))
                    {
                        // Even if staging has content, if recovery is significantly longer, use it
                        // BUT we prioritize active edits (staging) if it's substantial (>200 chars).
                        if (descriptionToUse.Length < 200 && options.RecoveredDescription.Length > descriptionToUse.Length)
                        {
                            descriptionToUse = options.RecoveredDescription;
                        }
                    }

                    result.NotesContent = BundleNotesService.GenerateNotes(
                        options.ProjectPath, options.BundleName, options.Summary,
                        options.IncludeSource, options.IncludeFirmware, options.SelectedBinPath,
                        options.IncludeData, options.DataDir, iconEntryName, descriptionToUse,
                        options.IncludeLocalPath ? options.ProjectPath : null);
                }
                catch (Exception ex)
                {
                    result.NotesContent = $"# Harvesting Error\n{ex.Message}";
                }
                return result;
            });
        }

        public async Task<List<SecurityHit>> ScanForSecretsAsync(List<string> filePaths)
        {
            var hits = new List<SecurityHit>();
            
            await Task.Run(() =>
            {
                foreach (var path in filePaths)
                {
                    if (!File.Exists(path)) continue;
                    
                    bool isCode = BundleNotesService.IsCodeFile(path);
                    bool isPio = Path.GetFileName(path).Equals("platformio.ini", StringComparison.OrdinalIgnoreCase);
                    
                    if (!isCode && !isPio) continue;

                    var lines = File.ReadAllLines(path);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string line = lines[i];
                        string? anonymized = GetAnonymizedLine(line, isPio);
                        
                        if (anonymized != null)
                        {
                            hits.Add(new SecurityHit
                            {
                                FilePath = path,
                                LineNumber = i + 1,
                                OriginalLine = line,
                                AnonymizedLine = anonymized
                            });
                        }
                    }
                }
            });

            return hits;
        }

        private string? GetAnonymizedLine(string line, bool isPio)
        {
            if (string.IsNullOrWhiteSpace(line)) return null;
            
            // Standard Code Pattern (C/C++/H/HPP)
            // Matches: const char* api_key = "mysecret"; or #define WIFI_PASSWORD "12345"
            // We look for explicit credential patterns (API/Access keys require both 'api'/'access' and 'key',
            // passwords require 'password'/'passwd'/'passcode'/'wifi_pass' to avoid false positives on 'key', 'pass', 'auth')
            var codeRegex = new System.Text.RegularExpressions.Regex(
                @"(?i)[a-z0-9_]*(api.*key|key.*api|access.*key|key.*access|password|passwd|passcode|pask|wifi_pass|net_pass|user_pass|ssid|wifi_ssid|wifi_name|auth_token|access_token|api_token|secret_key|app_secret)[a-z0-9_]*\s*[:=\s]+\s*[""']([^""']{4,})[""']");
            
            var match = codeRegex.Match(line);
            if (match.Success)
            {
                string keyword = match.Groups[1].Value.ToLower();
                string secret = match.Groups[2].Value;

                string replacement = "YOUR_API_KEY";
                if (keyword.Contains("pass") || keyword == "pask") replacement = "YOUR_PASSWORD";
                else if (keyword.Contains("ssid") || keyword.Contains("wifi")) replacement = "YOUR_SSID";

                // Replace the secret part of the line with the specific placeholder
                return line.Replace($"\"{secret}\"", $"\"{replacement}\"")
                           .Replace($"'{secret}'", $"'{replacement}'");
            }

            // PlatformIO Pattern (platformio.ini)
            if (isPio)
            {
                // Matches: build_flags = -DWIFI_PASS=\"mysecret\" or monitor_password = mysecret
                var pioRegex = new System.Text.RegularExpressions.Regex(
                    @"(?i)(api.*key|key.*api|access.*key|key.*access|password|passwd|passcode|pask|wifi_pass|ssid|wifi_ssid|auth_token|access_token|api_token|secret_key|app_secret).*[=]\s*(.*)");
                
                var pioMatch = pioRegex.Match(line);
                if (pioMatch.Success)
                {
                    string keyword = pioMatch.Groups[1].Value.ToLower();
                    string value = pioMatch.Groups[2].Value.Trim();
                    
                    if (value.Length > 3)
                    {
                        string replacement = "YOUR_API_KEY";
                        if (keyword.Contains("pass") || keyword == "pask") replacement = "YOUR_PASSWORD";
                        else if (keyword.Contains("ssid") || keyword.Contains("wifi")) replacement = "YOUR_SSID";

                        // Handle escaped quotes in build_flags
                        if (value.Contains("\\\""))
                        {
                             return line.Replace(value, $"\\\"{replacement}\\\"");
                        }
                        return line.Replace(value, replacement);
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Orchestrates the complete bundle creation process: anonymizes credentials into temporary memory,
        /// generates zip archive with source, firmware and data, emits notes.md documentation, and restores original files.
        /// </summary>
        /// <param name="options">Bundle packaging and environment options.</param>
        /// <param name="onAiDialog">Callback invoked when AI note generation confirmation is required.</param>
        /// <returns>Tuple containing final markdown documentation and whether the build was cancelled.</returns>
        public async Task<(string mdContent, bool isAborted)> BuildBundleAsync(BundleBuildOptions options, Func<Task<bool>> onAiDialog)
        {
            string tempZipPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".zip");
            string mdContent = "";
            bool isAborted = false;
            var backupFiles = new Dictionary<string, string>();

            try
            {
                // --- Step 1: Backup and Anonymize (The Sandwich Bottom) ---
                var hitsByFile = options.SecurityHits.GroupBy(h => h.FilePath);
                foreach (var group in hitsByFile)
                {
                    string filePath = group.Key;
                    if (!File.Exists(filePath)) continue;

                    // Store original in memory
                    backupFiles[filePath] = File.ReadAllText(filePath);

                    // Modify file on disk for bundling
                    var lines = File.ReadAllLines(filePath);
                    foreach (var hit in group)
                    {
                        if (hit.LineNumber <= lines.Length && lines[hit.LineNumber - 1] == hit.OriginalLine)
                        {
                            lines[hit.LineNumber - 1] = hit.AnonymizedLine;
                        }
                    }
                    File.WriteAllLines(filePath, lines);
                }

                // Pre-create the file to allow Update mode
                using (new FileStream(tempZipPath, FileMode.Create)) { }

                await Task.Run(async () =>
                {
                    using (var archive = ZipFile.Open(tempZipPath, ZipArchiveMode.Update))
                    {
                        // 1. Data Folder
                        if (options.IncludeData)
                        {
                            string dataPath = Path.Combine(options.ProjectPath, options.DataDir);
                            if (Directory.Exists(dataPath))
                            {
                                AddDirectoryToZip(archive, dataPath, options.DataDir);
                            }
                        }

                        // 2. Binary & Partition Table
                        if (options.IncludeFirmware && !string.IsNullOrEmpty(options.SelectedBinPath) && File.Exists(options.SelectedBinPath))
                        {
                            CreateEntrySafe(archive, options.SelectedBinPath, "firmware.bin");

                            string? buildDir = Path.GetDirectoryName(options.SelectedBinPath);
                            if (!string.IsNullOrEmpty(buildDir))
                            {
                                string partBinPath = Path.Combine(buildDir, "partitions.bin");
                                if (File.Exists(partBinPath) && new FileInfo(partBinPath).Length > 0)
                                {
                                    CreateEntrySafe(archive, partBinPath, "partitions.bin");
                                }
                            }
                        }

                        // 3. Source
                        if (options.IncludeSource)
                        {
                            string projectFolderName = Path.GetFileName(options.ProjectPath) ?? "Project";
                            string[] stdFolders = BundleNotesService.GetStandardSourceDirs(options.ProjectPath);
                            foreach (var f in stdFolders)
                            {
                                string fPath = Path.GetFullPath(Path.Combine(options.ProjectPath, f));
                                if (Directory.Exists(fPath)) AddDirectoryToZip(archive, fPath, "source code/" + projectFolderName + "/" + f, true);
                            }

                            string iniPath = Path.Combine(options.ProjectPath, "platformio.ini");
                            if (File.Exists(iniPath)) CreateEntrySafe(archive, iniPath, "source code/" + projectFolderName + "/platformio.ini");

                            // Explicitly include documentation files if they exist in the root (but they won't be counted as "source")
                            string[] docFiles = { "notes.md", "LICENSE.txt", "README.md" };
                            foreach (var doc in docFiles)
                            {
                                string docPath = Path.Combine(options.ProjectPath, doc);
                                if (File.Exists(docPath)) CreateEntrySafe(archive, docPath, "source code/" + projectFolderName + "/" + doc);
                            }

                            var extraSourcePaths = BundleNotesService.GetExtraSourcePaths(options.ProjectPath);
                            foreach (var absPath in extraSourcePaths)
                            {
                                string folderName = Path.GetFileName(absPath);
                                AddDirectoryToZip(archive, absPath, "source code/" + folderName, true);
                            }
                        }

                        // 4. Icons & Gallery Assets
                        string? activeIconPath = options.PendingImagePath;
                        if (!string.IsNullOrEmpty(activeIconPath) && !File.Exists(activeIconPath)) activeIconPath = null;

                        string? activeVideoPath = options.PendingVideoPath;
                        if (!string.IsNullOrEmpty(activeVideoPath) && !File.Exists(activeVideoPath)) activeVideoPath = null;

                        string? iconEntryName = null;
                        if (!string.IsNullOrEmpty(activeIconPath)) iconEntryName = "icon" + Path.GetExtension(activeIconPath);
                        else if (!string.IsNullOrEmpty(activeVideoPath)) iconEntryName = "preview.mp4";

                        // 5. Manifest / Notes
                        if (options.UseAiDescription)
                        {
                            mdContent = BundleNotesService.GenerateNotes(options.ProjectPath, options.BundleName, options.Summary,
                                options.IncludeSource, options.IncludeFirmware, options.SelectedBinPath,
                                options.IncludeData, options.DataDir, iconEntryName, options.RecoveredDescription,
                                options.IncludeLocalPath ? options.ProjectPath : null);
                            if (await onAiDialog())
                            {
                                string stagingPath = GetStagingNotesPath();
                                if (File.Exists(stagingPath))
                                {
                                    mdContent = File.ReadAllText(stagingPath);
                                }
                            }
                            else
                            {
                                isAborted = true;
                                return;
                            }
                        }
                        else
                        {
                            mdContent = BundleNotesService.GenerateNotes(options.ProjectPath, options.BundleName, options.Summary,
                                options.IncludeSource, options.IncludeFirmware, options.SelectedBinPath,
                                options.IncludeData, options.DataDir, iconEntryName, options.RecoveredDescription,
                                options.IncludeLocalPath ? options.ProjectPath : null);
                        }

                        DeleteEntryIfExists(archive, "notes.md");
                        var notesEntry = archive.CreateEntry("notes.md");
                        using (var entryStream = notesEntry.Open())
                        using (var writer = new StreamWriter(entryStream, new UTF8Encoding(false)))
                        {
                            writer.Write(mdContent);
                            writer.Flush();
                        }

                        if (!string.IsNullOrEmpty(activeIconPath) && File.Exists(activeIconPath))
                        {
                            CreateEntrySafe(archive, activeIconPath, iconEntryName ?? "icon.png");
                        }
                        else if (!string.IsNullOrEmpty(activeVideoPath) && File.Exists(activeVideoPath))
                        {
                            CreateEntrySafe(archive, activeVideoPath, iconEntryName ?? "preview.mp4");
                        }

                        // 7. Custom Assets (Persistence + New)
                        if (!string.IsNullOrEmpty(options.ScavengePath) && File.Exists(options.ScavengePath))
                        {
                            try
                            {
                                using (var oldArchive = ZipFile.OpenRead(options.ScavengePath))
                                {
                                    foreach (var entryName in options.CarryOverEntries)
                                    {
                                        var oldEntry = oldArchive.GetEntry(entryName);
                                        if (oldEntry != null)
                                        {
                                            DeleteEntryIfExists(archive, oldEntry.FullName);
                                            var newEntry = archive.CreateEntry(oldEntry.FullName);
                                            using (var oldStream = oldEntry.Open())
                                            using (var newStream = newEntry.Open())
                                            {
                                                oldStream.CopyTo(newStream);
                                            }
                                        }
                                    }
                                }
                            }
                            catch { }
                        }

                        foreach (var path in options.CustomAssetPaths)
                        {
                            if (File.Exists(path))
                            {
                                CreateEntrySafe(archive, path, "user added files/" + Path.GetFileName(path));
                            }
                            else if (Directory.Exists(path))
                            {
                                string dirName = Path.GetFileName(path);
                                AddDirectoryToZip(archive, path, "user added files/" + dirName);
                            }
                        }
                    }
                });

                if (isAborted) return (mdContent, true);

                string galleryPath = !string.IsNullOrEmpty(options.TargetGalleryPath) && Directory.Exists(options.TargetGalleryPath) 
                    ? options.TargetGalleryPath 
                    : GetGalleryPath();
                string safeName = options.BundleName;
                foreach (char c in Path.GetInvalidFileNameChars()) safeName = safeName.Replace(c, '_');
                if (string.IsNullOrWhiteSpace(safeName)) safeName = "NewBundle";

                string finalZipPath = Path.Combine(galleryPath, safeName + ".zip");

                if (File.Exists(finalZipPath)) File.Delete(finalZipPath);
                File.Move(tempZipPath, finalZipPath);

                return (mdContent, false);
            }
            finally
            {
                // --- Step 4: Restore Original Files (The Sandwich Top) ---
                foreach (var backup in backupFiles)
                {
                    try { File.WriteAllText(backup.Key, backup.Value); } catch { }
                }

                if (File.Exists(tempZipPath)) { try { File.Delete(tempZipPath); } catch { } }
                try { File.Delete(GetStagingNotesPath()); } catch { }
            }
        }
    }
}
