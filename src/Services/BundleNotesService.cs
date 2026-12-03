using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ESP32_Wrangler.Services
{
    public static class BundleNotesService
    {
        public static string GenerateNotes(string projectRoot, string bundleName, string userSummary, 
                                          bool incSource, bool incFirmware, string? binPath, 
                                          bool incData, string dataDir, 
                                          string? iconName = null,
                                          string? recoveredDescription = null,
                                          string? localPath = null)
 {
     var sb = new StringBuilder();
     sb.AppendLine($"# {bundleName}");
     
     if (!string.IsNullOrEmpty(iconName))
     {
         string ext = Path.GetExtension(iconName).ToLower();
         bool isImage = ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".gif" || ext == ".bmp" || ext == ".webp";
         
         if (isImage)
         {
             sb.AppendLine($"![Project Icon]({iconName})");
         }
     }

     sb.AppendLine();
            sb.AppendLine("## Project Summary");
            sb.AppendLine(userSummary);
            sb.AppendLine();

            sb.AppendLine($"**Bundle build date:** {DateTime.Now:f}");
            sb.AppendLine();

            if (!string.IsNullOrEmpty(localPath))
            {
                sb.AppendLine("**Local project path on disk:**");
                sb.AppendLine(localPath);
                sb.AppendLine();
            }

            // 1. Bundle Contents
            sb.AppendLine("## Bundle Contents");
            
            if (incSource)
            {
                var stats = GetSourceStats(projectRoot);
                if (stats.count > 0)
                    sb.AppendLine($"- {"Source Code:".PadRight(15)} ✅ Included ({stats.count} files   {ShellService.FormatSize(stats.size)})");
                else
                    sb.AppendLine($"- {"Source Code:".PadRight(15)} ❗ Not Found (No source files detected)");
            }

            long firmwareSize = 0;
            if (incFirmware)
            {
                if (!string.IsNullOrEmpty(binPath) && File.Exists(binPath))
                {
                    firmwareSize = new FileInfo(binPath).Length;
                    sb.AppendLine($"- {"Firmware:".PadRight(18)} ✅ Included (firmware.bin    {ShellService.FormatSize(firmwareSize)})");
                }
                else sb.AppendLine($"- {"Firmware:".PadRight(18)} ❗ Not Found (Binary missing from build folder)");
            }

            if (incData)
            {
                string fullDataPath = Path.Combine(projectRoot, dataDir);
                var stats = GetDirStats(fullDataPath);
                if (stats.count > 0)
                    sb.AppendLine($"- {"LittleFS Data:".PadRight(18)} ✅ Included ({stats.count} files in /{dataDir}    {ShellService.FormatSize(stats.size)})");
                else
                    sb.AppendLine($"- {"LittleFS Data:".PadRight(18)} ❗ Not Found (Folder /{dataDir} is empty or missing)");
            }
            
            sb.AppendLine();

            // 2. PlatformIO Specs
            var pioInfo = ParsePlatformIO(projectRoot);
            sb.AppendLine("## Project Specs");
            
            sb.AppendLine("| Property | Configured Value |");
            sb.AppendLine("| :--- | :--- |");
            sb.AppendLine($"| **Board Name** | {pioInfo.Board} |");
            sb.AppendLine($"| **Framework** | {pioInfo.Framework} |");
            if (!string.IsNullOrEmpty(pioInfo.MonitorSpeed))
            {
                sb.AppendLine($"| **Monitor Speed** | {pioInfo.MonitorSpeed} baud |");
            }

            if (!string.IsNullOrEmpty(pioInfo.UploadSpeed))
            {
                sb.AppendLine($"| **Upload Speed** | {pioInfo.UploadSpeed} baud |");
            }

            if (!string.IsNullOrEmpty(pioInfo.MemoryType))
            {
                sb.AppendLine($"| **Memory Type** | {pioInfo.MemoryType} |");
            }

            if (!string.IsNullOrEmpty(pioInfo.FlashMode))
            {
                sb.AppendLine($"| **Flash Mode** | {pioInfo.FlashMode} |");
            }

            if (!string.IsNullOrEmpty(pioInfo.FlashSize))
            {
                sb.AppendLine($"| **Flash Size** | {pioInfo.FlashSize} |");
            }

            if (pioInfo.HasPSRAM)
            {
                sb.AppendLine($"| **PSRAM** | Enabled |");
            }
            
            var extraSourcePaths = GetExtraSourcePaths(projectRoot);
            if (pioInfo.IncludePaths.Any() || extraSourcePaths.Any())
            {
                sb.AppendLine();
                sb.AppendLine("## Include Paths");
                foreach (var path in pioInfo.IncludePaths) sb.AppendLine($"- {path}");

                foreach (var absPath in extraSourcePaths)
                {
                    string rel = Path.GetRelativePath(projectRoot, absPath).Replace("\\", "/");
                    sb.AppendLine($"- {rel}  *(auto-discovered)*");
                }
            }

            if (pioInfo.LibDeps.Any())
            {
                sb.AppendLine();
                sb.AppendLine("## Library Dependencies");
                foreach (var lib in pioInfo.LibDeps) sb.AppendLine($"- {lib}");
            }

            if (!string.IsNullOrEmpty(pioInfo.CppStd))
            {
                sb.AppendLine();
                sb.AppendLine("## Compiler Standard");
                sb.AppendLine($"- {pioInfo.CppStd}");
            }

            sb.AppendLine();

            // 3. Partitions
            var partitionInfo = FindAndParsePartitions(projectRoot, pioInfo.PartitionsFile);
            if (partitionInfo.Found)
            {
                string sourceNote = partitionInfo.IsDefaultFallback ? "(Standard ESP32 Default)" : "";
                sb.AppendLine("## Partition Layout");
                sb.AppendLine($"- **Definition File:** `{partitionInfo.FileName}` {sourceNote}");
                sb.AppendLine("| Partition | Base Addr | Size |");
                sb.AppendLine("| :--- | :--- | :--- |");
                foreach (var rec in partitionInfo.Records)
                {
                    sb.AppendLine(rec);
                }

                // Firmware Capacity Check
                if (firmwareSize > 0)
                {
                    long appSize = 0;
                    if (partitionInfo.Sizes.ContainsKey("app0")) appSize = partitionInfo.Sizes["app0"];
                    else if (partitionInfo.Sizes.ContainsKey("factory")) appSize = partitionInfo.Sizes["factory"];

                    if (appSize > 0)
                    {
                        double percent = (double)firmwareSize / appSize * 100.0;
                        sb.AppendLine();
                        sb.AppendLine($"*Firmware.bin ({ShellService.FormatSize(firmwareSize)}) is taking up {percent:0}% of the configured App size*");
                    }
                }

                // OTA Safety Warning
                bool hasApp0 = partitionInfo.Sizes.ContainsKey("app0");
                bool hasApp1 = partitionInfo.Sizes.ContainsKey("app1");
                bool hasFactory = partitionInfo.Sizes.ContainsKey("factory");
                
                // standard OTA setup needs at least two app-spaced slots to cycle through
                int appCount = 0;
                if (hasApp0)
                {
                    appCount++;
                }

                if (hasApp1)
                {
                    appCount++;
                }

                if (hasFactory)
                {
                    appCount++;
                }

                if (appCount < 2)
                {
                    sb.AppendLine();
                    sb.AppendLine("> [!CAUTION]");
                    sb.AppendLine("> **NON-OTA COMPLIANT PARTITION TABLE DETECTED!**");
                    sb.AppendLine("> This partition layout only specifies a single App slot. **OTA (Over-The-Air) firmware updates will NOT WORK** with this configuration as it lacks a secondary 'App' landing zone for incoming builds.");
                }
            }
            else
            {
                sb.AppendLine("- *No specific partition table found (using default).*");
            }
            sb.AppendLine();

            // 4. Hardware / Pins (Only included if hardware is actually detected)
            var hardware = ScrapeHardware(projectRoot);
            if (hardware.Frequencies.Any() || hardware.Pins.Any())
            {
                sb.AppendLine("## Display Hardware Info (Scraped from LGFX_Config.h)");
                
                if (hardware.Frequencies.Any())
                {
                    sb.AppendLine();
                    sb.AppendLine("### Hardware Configuration");
                    sb.AppendLine();
                    sb.AppendLine("| Property | Value |");
                    sb.AppendLine("| :--- | :--- |");
                    foreach (var f in hardware.Frequencies)
                    {
                        var parts = f.Split(new[] { ':' }, 2);
                        if (parts.Length == 2)
                            sb.AppendLine($"| {parts[0].Trim()} | {parts[1].Trim()} |");
                        else
                            sb.AppendLine($"| {f.Trim()} | |");
                    }
                }

                if (hardware.Pins.Any())
                {
                    sb.AppendLine();
                    string pinHeader = "### Display SPI Pinouts";
                    if (!string.IsNullOrEmpty(hardware.Controller)) pinHeader += $" ({hardware.Controller})";
                    
                    sb.AppendLine();
                    sb.AppendLine(pinHeader);
                    sb.AppendLine();
                    sb.AppendLine("| Display Pin | GPIO Pin |");
                    sb.AppendLine("| :--- | :--- |");

                    foreach (var pin in hardware.Pins)
                    {
                        if (pin.Key.Equals("BUSY", StringComparison.OrdinalIgnoreCase)) continue;

                        string pinVal = $"GPIO Pin {pin.Value}";
                        if (pin.Key.Equals("INT", StringComparison.OrdinalIgnoreCase) && pin.Value == "-1")
                        {
                            pinVal = "-1 (Pin defined in code, if used)";
                        }
                        
                        string pinKey = pin.Key;
                        if (pinKey.Equals("SDA", StringComparison.OrdinalIgnoreCase)) pinKey = "SDA (I2C)";
                        else if (pinKey.Equals("SCL", StringComparison.OrdinalIgnoreCase)) pinKey = "SCL (I2C)";

                        sb.AppendLine($"| {pinKey} | {pinVal} |");
                    }
                }
                sb.AppendLine();
            }
            
            string gpioNotes = ScrapeGpioPins(projectRoot);
            if (!string.IsNullOrEmpty(gpioNotes))
            {
                sb.AppendLine(gpioNotes);
            }

            sb.AppendLine("## Project description");
            if (!string.IsNullOrEmpty(recoveredDescription))
            {
                sb.AppendLine(recoveredDescription);
            }
            else
            {
                sb.AppendLine("Don't be lazy fill in a detailed description of your project");
            }

            return sb.ToString();
        }



        private static long ParseHexOrInt(string val)
        {
            try {
                val = val.Trim().ToLower();
                if (val.StartsWith("0x")) return Convert.ToInt64(val, 16);
                return long.Parse(val);
            } catch { return 0; }
        }

        private static readonly string[] _codeExtensions = { ".c", ".cpp", ".cc", ".cxx", ".h", ".hpp", ".hh", ".ino", ".s", ".S" };

        public static bool IsCodeFile(string path)
        {
            string ext = Path.GetExtension(path).ToLower();
            return _codeExtensions.Contains(ext);
        }

        public class ResolvedSourceFile
        {
            public string DiskPath { get; set; } = string.Empty;
            public string RelativePath { get; set; } = string.Empty;
            public long FileSize { get; set; }
            public bool SkipPasswordScan { get; set; }
        }

        public static List<ResolvedSourceFile> ResolveSourceFiles(string rootPath)
        {
            var result = new List<ResolvedSourceFile>();
            if (string.IsNullOrEmpty(rootPath) || !Directory.Exists(rootPath)) return result;

            var codeFiles = Directory.GetFiles(rootPath, "*.*", SearchOption.AllDirectories).Where(IsCodeFile).ToList();
            var replacedOriginals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var templates = new List<(string diskPath, string cleanRel)>();

            // 1. Identify .h and .hpp templates
            foreach (var file in codeFiles)
            {
                string ext = Path.GetExtension(file).ToLower();
                if (ext != ".h" && ext != ".hpp") continue;

                string baseName = Path.GetFileNameWithoutExtension(file);
                var match = Regex.Match(baseName, @"^(?<prefix>.+?)[\s_-]*forbundling$", RegexOptions.IgnoreCase);
                if (!match.Success) continue;

                string cleanPrefix = match.Groups["prefix"].Value.TrimEnd(' ', '_', '-');
                if (string.IsNullOrWhiteSpace(cleanPrefix)) continue;

                string dir = Path.GetDirectoryName(file) ?? string.Empty;
                string targetPath = Path.Combine(dir, cleanPrefix + ext);
                if (File.Exists(targetPath)) replacedOriginals.Add(targetPath);

                string relDir = Path.GetRelativePath(rootPath, dir);
                string cleanRel = (relDir == "." || string.IsNullOrEmpty(relDir))
                    ? (cleanPrefix + ext)
                    : Path.Combine(relDir, cleanPrefix + ext);

                templates.Add((file, cleanRel.Replace("\\", "/")));
            }

            var templatePaths = new HashSet<string>(templates.Select(t => t.diskPath), StringComparer.OrdinalIgnoreCase);

            // 2. Add regular code files (excluding replaced originals and templates)
            foreach (var file in codeFiles)
            {
                if (replacedOriginals.Contains(file) || templatePaths.Contains(file)) continue;

                result.Add(new ResolvedSourceFile
                {
                    DiskPath = file,
                    RelativePath = Path.GetRelativePath(rootPath, file).Replace("\\", "/"),
                    FileSize = new FileInfo(file).Length,
                    SkipPasswordScan = false
                });
            }

            // 3. Add templates under their clean target names
            foreach (var (diskPath, cleanRel) in templates)
            {
                result.Add(new ResolvedSourceFile
                {
                    DiskPath = diskPath,
                    RelativePath = cleanRel,
                    FileSize = new FileInfo(diskPath).Length,
                    SkipPasswordScan = true
                });
            }

            return result;
        }

        private static (int count, long size) GetDirStats(string path, bool onlyCode = false)
        {
            if (!Directory.Exists(path)) return (0, 0);

            if (onlyCode)
            {
                var resolved = ResolveSourceFiles(path);
                return (resolved.Count, resolved.Sum(r => r.FileSize));
            }

            var files = Directory.GetFiles(path, "*.*", SearchOption.AllDirectories);

            int count = 0;
            long totalSize = 0;
            foreach (var f in files)
            {
                count++;
                totalSize += new FileInfo(f).Length;
            }
            return (count, totalSize);
        }

        private static (int count, long size) GetSourceStats(string projectRoot)
        {
            int totalCount = 0;
            long totalSize = 0;
            string[] stdFolders = GetStandardSourceDirs(projectRoot);
            foreach (var f in stdFolders)
            {
                var stats = GetDirStats(Path.GetFullPath(Path.Combine(projectRoot, f)), true);
                totalCount += stats.count;
                totalSize += stats.size;
            }
            string iniPath = Path.Combine(projectRoot, "platformio.ini");
            if (File.Exists(iniPath))
            {
                totalCount++;
                totalSize += new FileInfo(iniPath).Length;
            }

            // Count files from auto-discovered extra paths (from platformio.ini)
            foreach (var absPath in GetExtraSourcePaths(projectRoot))
            {
                var stats = GetDirStats(absPath, true);
                totalCount += stats.count;
                totalSize += stats.size;
            }
            return (totalCount, totalSize);
        }

        public class PIOInfo {
            public string Board { get; set; } = "Unknown";
            public string Framework { get; set; } = "Unknown";
            public string PartitionsFile { get; set; } = "";
            public string MonitorSpeed { get; set; } = "";
            public string UploadSpeed { get; set; } = "";
            public string MemoryType { get; set; } = "";
            public string FlashMode { get; set; } = "";
            public string FlashSize { get; set; } = "";
            public string CppStd { get; set; } = "";
            public bool HasPSRAM { get; set; } = false;
            public List<string> LibDeps { get; set; } = new List<string>();
            public List<string> IncludePaths { get; set; } = new List<string>();
            public List<string> LibExtraDirs { get; set; } = new List<string>();
            // Standard dir overrides — default to PlatformIO conventions
            public string SrcDir { get; set; } = "src";
            public string LibDir { get; set; } = "lib";
            public string IncludeDir { get; set; } = "include";
        }

        private static PIOInfo ParsePlatformIO(string root)
        {
            var info = new PIOInfo();
            string iniPath = Path.Combine(root, "platformio.ini");
            if (!File.Exists(iniPath)) return info;

            var lines = File.ReadAllLines(iniPath);
            bool inLibDeps = false;
            bool inBuildFlags = false;
            bool inLibExtraDirs = false;



            foreach (var line in lines)
            {
                var clean = line.Trim();
                // Skip comments and empty lines
                if (string.IsNullOrEmpty(clean) || clean.StartsWith(";") || clean.StartsWith("#")) continue;
                
                // RULE: If a line starts at the root (no space/tab), it MUST end any previous multi-line block.
                bool isRootLine = !line.StartsWith(" ") && !line.StartsWith("\t");
                if (isRootLine)
                {
                    inLibDeps = false;
                    inBuildFlags = false;
                    inLibExtraDirs = false;
                }

                if (clean.StartsWith("[") && clean.EndsWith("]")) continue;

                if (isRootLine)
                {
                    int eqIdx = clean.IndexOf('=');
                    if (eqIdx == -1) continue;

                    string key = clean.Substring(0, eqIdx).Trim().ToLower();
                    string val = clean.Substring(eqIdx + 1).Trim();

                    // Strip inline comments from the root value
                    val = val.Split(new[] { ';', '#' }, 2)[0].Trim();

                    // Root Key Detection
                    if (key == "board") info.Board = val;
                    else if (key == "framework") info.Framework = val;
                    else if (key == "board_build.partitions") info.PartitionsFile = val;
                    else if (key == "monitor_speed") info.MonitorSpeed = val;
                    else if (key == "upload_speed") info.UploadSpeed = val;
                    else if (key == "board_build.arduino.memory_type") info.MemoryType = val;
                    else if (key == "board_build.flash_mode") info.FlashMode = val;
                    else if (key == "board_upload.flash_size") info.FlashSize = val;
                    // Standard directory overrides
                    else if (key == "src_dir")     info.SrcDir     = val;
                    else if (key == "lib_dir")     info.LibDir     = val;
                    else if (key == "include_dir") info.IncludeDir = val;
                    
                    else if (key == "lib_deps")
                    {
                        inLibDeps = true;
                        if (!string.IsNullOrEmpty(val)) info.LibDeps.Add(val);
                    }
                    else if (key == "lib_extra_dirs")
                    {
                        inLibExtraDirs = true;
                        if (!string.IsNullOrEmpty(val)) info.LibExtraDirs.Add(val);
                    }
                    else if (key == "build_flags")
                    {
                        inBuildFlags = true;
                        if (!string.IsNullOrEmpty(val)) ProcessBuildFlag(val, info);
                    }
                }
                else
                {
                    // Indented Continuation Line
                    if (inLibDeps)
                    {
                        var d = clean.Split(new[] { ';', '#' }, 2)[0].Trim();
                        if (!string.IsNullOrEmpty(d)) info.LibDeps.Add(d);
                    }
                    else if (inLibExtraDirs)
                    {
                        var d = clean.Split(new[] { ';', '#' }, 2)[0].Trim();
                        if (!string.IsNullOrEmpty(d)) info.LibExtraDirs.Add(d);
                    }
                    else if (inBuildFlags)
                    {
                        var f = clean.Split(new[] { ';', '#' }, 2)[0].Trim();
                        if (!string.IsNullOrEmpty(f)) ProcessBuildFlag(f, info);
                    }
                }
            }
            return info;
        }

        /// <summary>
        /// Returns absolute paths to every folder that platformio.ini requires
        /// for an ESP32 build that lives OUTSIDE the standard project tree.
        /// Paths already inside src/, lib/, include/ are excluded (already bundled).
        /// </summary>
        public static List<string> GetExtraSourcePaths(string projectRoot)
        {
            var info = ParsePlatformIO(projectRoot);
            var extras = new List<string>();

            // 1. From lib_extra_dirs
            foreach (var rel in info.LibExtraDirs)
            {
                string abs = Path.GetFullPath(Path.Combine(projectRoot, rel.Trim()));
                if (Directory.Exists(abs) && !IsSubPath(projectRoot, abs))
                    extras.Add(abs);
            }

            // 2. From -I flags that point outside the project root
            foreach (var iPath in info.IncludePaths)
            {
                string abs = Path.GetFullPath(Path.Combine(projectRoot, iPath.Trim()));
                if (Directory.Exists(abs) && !IsSubPath(projectRoot, abs))
                    extras.Add(abs);
            }

            // 3. Standard dirs (src_dir/lib_dir/include_dir) that redirect outside the project
            foreach (var rel in new[] { info.SrcDir, info.LibDir, info.IncludeDir })
            {
                string abs = Path.GetFullPath(Path.Combine(projectRoot, rel.Trim()));
                if (Directory.Exists(abs) && !IsSubPath(projectRoot, abs))
                    extras.Add(abs);
            }

            // Deduplicate (case-insensitive on Windows)
            return extras
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Returns true if <paramref name="child"/> is a subdirectory of
        /// <paramref name="parent"/> (or the same directory).
        /// </summary>
        private static bool IsSubPath(string parent, string child)
        {
            string p = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar)
                       + Path.DirectorySeparatorChar;
            string c = Path.GetFullPath(child).TrimEnd(Path.DirectorySeparatorChar)
                       + Path.DirectorySeparatorChar;
            return c.StartsWith(p, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Returns the resolved relative folder paths for the three standard PlatformIO
        /// source directories, honouring any src_dir/lib_dir/include_dir overrides in
        /// platformio.ini. Falls back to "src", "lib", "include" if no override is set.
        /// Only returns dirs that reside INSIDE the project root; externally-redirected
        /// dirs are handled by GetExtraSourcePaths() instead.
        /// </summary>
        public static string[] GetStandardSourceDirs(string projectRoot)
        {
            var info = ParsePlatformIO(projectRoot);
            var result = new List<string>();
            
            // Standard PlatformIO dirs + common custom ones
            var candidateDirs = new List<string> { info.SrcDir, info.LibDir, info.IncludeDir, "libs", "test", "boards" };

            // Also include any lib_extra_dirs that are INSIDE the project root
            foreach (var extra in info.LibExtraDirs)
            {
                candidateDirs.Add(extra.Trim());
            }

            foreach (var rel in candidateDirs)
            {
                if (string.IsNullOrWhiteSpace(rel)) continue;
                
                string abs = Path.GetFullPath(Path.Combine(projectRoot, rel.Trim()));
                
                // Only include paths that are inside the project root and are NOT the project root itself
                if (IsSubPath(projectRoot, abs) && abs.TrimEnd(Path.DirectorySeparatorChar) != Path.GetFullPath(projectRoot).TrimEnd(Path.DirectorySeparatorChar))
                {
                    if (Directory.Exists(abs))
                        result.Add(rel.Trim());
                }
            }
            
            return result.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        private static void ProcessBuildFlag(string flag, PIOInfo info)
        {
            if (string.IsNullOrWhiteSpace(flag)) return;

            // Handle -I include (with a space)
            if (flag.StartsWith("-I ") || flag.TrimStart().StartsWith("-I "))
            {
                string path = flag.TrimStart().Substring(2).Trim();
                if (!string.IsNullOrEmpty(path)) info.IncludePaths.Add(path);
                return;
            }

            // Handle multiple flags on one line (e.g. build_flags = -DTEST -std=gnu++17)
            if (flag.Contains(" "))
            {
                foreach (var part in flag.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    ProcessBuildFlag(part, info);
                }
                return;
            }

            if (flag.Contains("-std=gnu++") || flag.Contains("-std=c++"))
            {
                var parts = flag.Split('=');
                if (parts.Length > 1)
                {
                    string ver = parts[1].Replace("gnu++", "").Replace("c++", "").Trim();
                    info.CppStd = $"C++ {ver}";
                }
            }
            else if (flag.Contains("-DBOARD_HAS_PSRAM"))
            {
                info.HasPSRAM = true;
            }
            else if (flag.TrimStart().StartsWith("-I"))
            {
                string path = flag.TrimStart().Substring(2).Trim();
                if (!string.IsNullOrEmpty(path)) info.IncludePaths.Add(path);
            }
        }

        public class PartitionInfo {
            public bool Found { get; set; }
            public bool IsDefaultFallback { get; set; }
            public string FileName { get; set; } = "";
            public List<string> Records { get; set; } = new List<string>();
            public Dictionary<string, long> Sizes { get; set; } = new Dictionary<string, long>();
        }

        private static PartitionInfo FindAndParsePartitions(string root, string fileName)
        {
            var info = new PartitionInfo();
            string fullPath = "";
            bool wasExplicitlyRequested = !string.IsNullOrEmpty(fileName);

            // 1. Try project root
            if (wasExplicitlyRequested) {
                string namedRootFile = Path.Combine(root, fileName);
                if (File.Exists(namedRootFile)) {
                    fullPath = namedRootFile;
                    info.FileName = fileName;
                }
            } else {
                string rootFile = Path.Combine(root, "partitions.csv");
                if (File.Exists(rootFile)) {
                    fullPath = rootFile;
                    info.FileName = "partitions.csv";
                }
            }

            // 2. Try PlatformIO folders
            if (string.IsNullOrEmpty(fullPath))
            {
                string pioBaseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".platformio");
                if (Directory.Exists(pioBaseDir))
                {
                    var partitionDirs = new List<string>();
                    try {
                        string pkgDir = Path.Combine(pioBaseDir, "packages");
                        if (Directory.Exists(pkgDir))
                            partitionDirs.AddRange(Directory.GetDirectories(pkgDir, "partitions", SearchOption.AllDirectories));
                    } catch { }

                    string targetName = wasExplicitlyRequested ? fileName : "default.csv";
                    foreach (var path in partitionDirs)
                    {
                        string target = Path.Combine(path, targetName);
                        if (File.Exists(target)) 
                        { 
                            fullPath = target; 
                            info.FileName = targetName; 
                            info.IsDefaultFallback = !wasExplicitlyRequested;
                            break; 
                        }
                    }
                }
            }

            // If we still have nothing and it was a specific request, we failed the user's explicit choice
            if (string.IsNullOrEmpty(fullPath) && wasExplicitlyRequested)
            {
                info.Records.Add($"| **ERROR** | ??? | ❌ Could not find `{fileName}` in Project or PlatformIO |");
                info.Found = true; // Set to true so the table header shows the error
                info.FileName = fileName + " (MISSING)";
                return info;
            }

            if (!string.IsNullOrEmpty(fullPath) && File.Exists(fullPath))
            {
                info.Found = true;
                var lines = File.ReadAllLines(fullPath);
                foreach (var line in lines)
                {
                    if (line.StartsWith("#") || string.IsNullOrWhiteSpace(line)) continue;
                    var parts = line.Split(',');
                    if (parts.Length >= 5)
                    {
                        string name = parts[0].Trim();
                        string offset = parts[3].Trim();
                        string sizeStr = parts[4].Trim();
                        long sizeVal = ParseHexOrInt(sizeStr);
                        info.Sizes[name] = sizeVal;
                        string displayName = name.Equals("spiffs", StringComparison.OrdinalIgnoreCase) ? "Spiffs/LittleFS" : name;
                        info.Records.Add($"| **{displayName}** | {offset} | {sizeStr} ({ShellService.FormatSize(sizeVal)}) |");
                    }
                }
            }
            return info;
        }

        private class HardwareInfo {
            public string Controller { get; set; } = "";
            public List<string> Frequencies { get; set; } = new List<string>();
            public Dictionary<string, string> Pins { get; set; } = new Dictionary<string, string>();
        }

        private static HardwareInfo ScrapeHardware(string root)
        {
            var info = new HardwareInfo();
            string[] searchFolders = { "src", "include" };
            // Prioritize LGFX config files specifically
            string[] highValueFiles = { "LGFX_Config.h", "LGFX_Config.cpp", "lovyan_config.h" };
            
            var cfgRegex = new Regex(@"cfg\.([a-z0-9_]+)\s*=\s*([^;]+);", RegexOptions.IgnoreCase);

            foreach (var folder in searchFolders)
            {
                string folderPath = Path.Combine(root, folder);
                if (!Directory.Exists(folderPath)) continue;
                foreach (var file in Directory.GetFiles(folderPath, "*.*", SearchOption.AllDirectories))
                {
                    string ext = Path.GetExtension(file).ToLower();
                    if (ext != ".h" && ext != ".cpp" && ext != ".hpp") continue;

                    string fileName = Path.GetFileName(file);
                    // If it's not a high-value file, we only look at it if it contains "LGFX" or "Config" in the name
                    bool isLikelyConfig = fileName.StartsWith("LGFX_Config", StringComparison.OrdinalIgnoreCase) && 
                                         !fileName.Contains("copy", StringComparison.OrdinalIgnoreCase) && 
                                         fileName.EndsWith(".h", StringComparison.OrdinalIgnoreCase);
                    
                    if (!isLikelyConfig) continue;

                    string currentContext = "";

                    try {
                        foreach (var line in File.ReadAllLines(file))
                        {
                            string cl = line.Trim();
                            if (cl.StartsWith("//") || cl.StartsWith("#")) continue; // Explicitly skip comments and defines

                            if (cl.Contains("_bus_instance.config") || cl.Contains("Bus_Config")) currentContext = "bus";
                            else if (cl.Contains("_panel_instance.config") || cl.Contains("Panel_Config")) currentContext = "panel";
                            else if (cl.Contains("_touch_instance.config") || cl.Contains("Touch_Config")) currentContext = "touch";
                            else if (cl.Contains("_light_instance.config") || cl.Contains("Light_Config")) currentContext = "backlight_pwm";

                            var cm = cfgRegex.Match(cl);
                            if (cm.Success)
                            {
                                string p = cm.Groups[1].Value;
                                string v = cm.Groups[2].Value.Trim().Trim('(', ')');
                                if (p.StartsWith("offset_")) continue;

                                string resolvedName = p;
                                if (!string.IsNullOrEmpty(currentContext))
                                {
                                    if (p == "freq") resolvedName = $"{currentContext}_freq";
                                    else if (p == "pin_cs" || p == "pin_bl" || p == "spi_host") resolvedName = $"{currentContext}_{p.Replace("pin_", "")}";
                                }

                                string finalLabel = resolvedName;
                                if (resolvedName == "freq_read") finalLabel = "Display Panel Read Freq";
                                else if (resolvedName == "freq_write") finalLabel = "Display Panel Write Freq";
                                else if (resolvedName == "touch_freq") finalLabel = "Touch Screen Read Freq";
                                else if (resolvedName == "backlight_pwm_freq") finalLabel = "Backlight PWM Freq";

                                if (p.Contains("pin")) {
                                    string cleanName = resolvedName.Replace("pin_", "").ToUpper();
                                    if (!info.Pins.ContainsKey(cleanName)) info.Pins[cleanName] = v;
                                }
                                else if (p.Contains("freq")) {
                                    long f = ParseHexOrInt(v);
                                    string unitVal = f.ToString();
                                    if (f >= 1000000) unitVal = $"{f / 1000000.0:0.##} MHz";
                                    else if (f >= 1000) unitVal = $"{f / 1000.0:0.##} kHz";
                                    else if (f > 0) unitVal = $"{f} Hz";
                                    else unitVal = v;
                                    
                                    info.Frequencies.Add($"{finalLabel}: {unitVal}");
                                }
                                else if (p.Contains("host") || p.Contains("mode")) {
                                    string displayVal = v;
                                    if ((resolvedName.Equals("touch_spi_host", StringComparison.OrdinalIgnoreCase) || p.Equals("touch_spi_host", StringComparison.OrdinalIgnoreCase)) && v == "-1")
                                    {
                                        displayVal = "-1 (-1 means use software bit banging)";
                                    }
                                    info.Frequencies.Add($"{finalLabel}: {displayVal}");
                                }
                            }

                            // Try to catch the controller type if we see it being instantiated/configured
                            if (string.IsNullOrEmpty(info.Controller) && (cl.Contains("Panel_") || cl.Contains("panel::Panel_")))
                            {
                                var panelMatch = Regex.Match(cl, @"Panel_([A-Z0-9]+)", RegexOptions.IgnoreCase);
                                if (panelMatch.Success) info.Controller = panelMatch.Groups[1].Value;
                            }
                        }
                    } catch { }
                }
            }
            info.Frequencies = info.Frequencies.Distinct().OrderBy(x => x).ToList();
            return info;
        }

        private static string ScrapeGpioPins(string projectRoot)
        {
            string? mainCpp = ProjectPatchService.FindMainCpp(projectRoot);
            if (string.IsNullOrEmpty(mainCpp) || !File.Exists(mainCpp)) return "";

            var code = File.ReadAllText(mainCpp);

            // Create a version of the code with comments stripped for scanning to avoid picking up dead code
            code = Regex.Replace(code, @"//.*", "");
            code = Regex.Replace(code, @"/\*.*?\*/", "", RegexOptions.Singleline);

            var defines = new Dictionary<string, string>();
            
            // Pass 1: find #defines (handle parentheses e.g. #define PIN (5))
            var defineMatches = Regex.Matches(code, @"#define\s+([A-Za-z0-9_]+)\s+\(?(\d+)\)?");
            foreach (Match m in defineMatches)
            {
                defines[m.Groups[1].Value] = m.Groups[2].Value;
            }
            
            // Look for const/constexpr with various types (static const uint8_t PIN = 5;)
            var constMatches = Regex.Matches(code, @"(?:static\s+)?(?:const|constexpr)\s+(?:int|uint8_t|byte|size_t)\s+([A-Za-z0-9_]+)\s*=\s*(\d+)");
            foreach (Match m in constMatches)
            {
                defines[m.Groups[1].Value] = m.Groups[2].Value;
            }

            var pinsFound = new List<(string PinStr, string Macro, string Mode)>();

            // Pass 2: pinMode
            var pinMatches = Regex.Matches(code, @"pinMode\s*\(\s*([A-Za-z0-9_]+)\s*,\s*([A-Za-z0-9_]+)\s*\)");
            foreach (Match m in pinMatches)
            {
                string pinArg = m.Groups[1].Value;
                string modeArg = m.Groups[2].Value;

                if (int.TryParse(pinArg, out int num))
                {
                    pinsFound.Add(($"GPIO {num}", "-", modeArg));
                }
                else if (defines.TryGetValue(pinArg, out string? resolvedNum))
                {
                    pinsFound.Add(($"GPIO {resolvedNum}", pinArg, modeArg));
                }
                else
                {
                    pinsFound.Add(($"Unknown", pinArg, modeArg));
                }
            }

            // Wire.begin(sda, scl)
            var wireMatches = Regex.Matches(code, @"Wire\.begin\s*\(\s*([A-Za-z0-9_]+)\s*,\s*([A-Za-z0-9_]+)\s*\)");
            foreach (Match m in wireMatches) {
                string sda = m.Groups[1].Value;
                string scl = m.Groups[2].Value;
                
                string sdaResolved = int.TryParse(sda, out _) ? $"GPIO {sda}" : (defines.ContainsKey(sda) ? $"GPIO {defines[sda]}" : "Unknown");
                string sclResolved = int.TryParse(scl, out _) ? $"GPIO {scl}" : (defines.ContainsKey(scl) ? $"GPIO {defines[scl]}" : "Unknown");

                pinsFound.Add((sdaResolved, int.TryParse(sda, out _) ? "-" : sda, "I2C SDA"));
                pinsFound.Add((sclResolved, int.TryParse(scl, out _) ? "-" : scl, "I2C SCL"));
            }

            // SPI.begin or sdSPI.begin (4 arguments)
            var spiMatches = Regex.Matches(code, @"[A-Za-z0-9_]+\.begin\s*\(\s*([A-Za-z0-9_]+)\s*,\s*([A-Za-z0-9_]+)\s*,\s*([A-Za-z0-9_]+)\s*,\s*([A-Za-z0-9_]+)\s*\)");
            foreach (Match m in spiMatches) {
                string[] labels = { "SPI SCLK", "SPI MISO", "SPI MOSI", "SPI CS" };
                for (int j = 1; j <= 4; j++) {
                    string arg = m.Groups[j].Value;
                    string res = int.TryParse(arg, out _) ? $"GPIO {arg}" : (defines.ContainsKey(arg) ? $"GPIO {defines[arg]}" : "Unknown");
                    pinsFound.Add((res, int.TryParse(arg, out _) ? "-" : arg, labels[j - 1]));
                }
            }

            // Adafruit_NeoPixel
            var neoMatches = Regex.Matches(code, @"Adafruit_NeoPixel\s*(?:\w+\s*)?\(\s*[A-Za-z0-9_]+\s*,\s*([A-Za-z0-9_]+)\s*,");
            foreach (Match m in neoMatches) {
                string pin = m.Groups[1].Value;
                string pinResolved = int.TryParse(pin, out _) ? $"GPIO {pin}" : (defines.ContainsKey(pin) ? $"GPIO {defines[pin]}" : "Unknown");
                pinsFound.Add((pinResolved, int.TryParse(pin, out _) ? "-" : pin, "NeoPixel"));
            }

            // DHT Sensor (pin, type)
            var dhtMatches = Regex.Matches(code, @"DHT\s+\w+\s*\(\s*([A-Za-z0-9_]+)\s*,");
            foreach (Match m in dhtMatches) {
                string pin = m.Groups[1].Value;
                string pinResolved = int.TryParse(pin, out _) ? $"GPIO {pin}" : (defines.ContainsKey(pin) ? $"GPIO {defines[pin]}" : "Unknown");
                pinsFound.Add((pinResolved, int.TryParse(pin, out _) ? "-" : pin, "DHT Sensor"));
            }

            // OneWire (pin)
            var owMatches = Regex.Matches(code, @"OneWire\s+\w+\s*\(\s*([A-Za-z0-9_]+)\s*\)");
            foreach (Match m in owMatches) {
                string pin = m.Groups[1].Value;
                string pinResolved = int.TryParse(pin, out _) ? $"GPIO {pin}" : (defines.ContainsKey(pin) ? $"GPIO {defines[pin]}" : "Unknown");
                pinsFound.Add((pinResolved, int.TryParse(pin, out _) ? "-" : pin, "OneWire"));
            }

            // FastLED (Advanced LED Library - Pin is typically the 2nd template argument)
            var fastMatches = Regex.Matches(code, @"FastLED\.addLeds\s*<\s*[A-Za-z0-9_]+\s*,\s*([A-Za-z0-9_]+)\s*[>,]");
            foreach (Match m in fastMatches) {
                string pin = m.Groups[1].Value;
                string pinResolved = int.TryParse(pin, out _) ? $"GPIO {pin}" : (defines.ContainsKey(pin) ? $"GPIO {defines[pin]}" : "Unknown");
                pinsFound.Add((pinResolved, int.TryParse(pin, out _) ? "-" : pin, "FastLED"));
            }

            // Servo (pin)
            var servoMatches = Regex.Matches(code, @"\w+\.attach\s*\(\s*([A-Za-z0-9_]+)\s*\)");
            foreach (Match m in servoMatches) {
                string pin = m.Groups[1].Value;
                string pinResolved = int.TryParse(pin, out _) ? $"GPIO {pin}" : (defines.ContainsKey(pin) ? $"GPIO {defines[pin]}" : "Unknown");
                pinsFound.Add((pinResolved, int.TryParse(pin, out _) ? "-" : pin, "Servo"));
            }

            // Touch Read / LEDC
            var touchMatches = Regex.Matches(code, @"touchRead\s*\(\s*([A-Za-z0-9_]+)\s*\)");
            foreach (Match m in touchMatches) {
                string pin = m.Groups[1].Value;
                string pinResolved = int.TryParse(pin, out _) ? $"GPIO {pin}" : (defines.ContainsKey(pin) ? $"GPIO {defines[pin]}" : "Unknown");
                pinsFound.Add((pinResolved, int.TryParse(pin, out _) ? "-" : pin, "Capacitive Touch"));
            }

            var ledcMatches = Regex.Matches(code, @"ledcAttachPin\s*\(\s*([A-Za-z0-9_]+)\s*,");
            foreach (Match m in ledcMatches) {
                string pin = m.Groups[1].Value;
                string pinResolved = int.TryParse(pin, out _) ? $"GPIO {pin}" : (defines.ContainsKey(pin) ? $"GPIO {defines[pin]}" : "Unknown");
                pinsFound.Add((pinResolved, int.TryParse(pin, out _) ? "-" : pin, "LEDC (PWM)"));
            }

            // SoftwareSerial rx, tx
            var swMatches = Regex.Matches(code, @"SoftwareSerial\s+\w+\s*\(\s*([A-Za-z0-9_]+)\s*,\s*([A-Za-z0-9_]+)\s*\)");
            foreach (Match m in swMatches) {
                string rx = m.Groups[1].Value;
                string tx = m.Groups[2].Value;
                string rxR = int.TryParse(rx, out _) ? $"GPIO {rx}" : (defines.ContainsKey(rx) ? $"GPIO {defines[rx]}" : "Unknown");
                string txR = int.TryParse(tx, out _) ? $"GPIO {tx}" : (defines.ContainsKey(tx) ? $"GPIO {defines[tx]}" : "Unknown");
                pinsFound.Add((rxR, int.TryParse(rx, out _) ? "-" : rx, "SoftSerial RX"));
                pinsFound.Add((txR, int.TryParse(tx, out _) ? "-" : tx, "SoftSerial TX"));
            }

            if (pinsFound.Count == 0) return "";

            var sb = new StringBuilder();
            sb.AppendLine("## GPIO defined in code");
            
            // Using a non-breaking space (U+00A0) and shortening the 3rd column to give the middle more room
            sb.AppendLine("| Pin | Pin\u00A0Definition | Usage |");
            sb.AppendLine("| :--- | :--- | :--- |");
            
            // sort by pin number if possible
            var sortedPins = pinsFound.OrderBy(p => {
                if (p.PinStr.StartsWith("GPIO ")) {
                    if (int.TryParse(p.PinStr.Substring(5), out int pn)) return pn;
                }
                return 999;
            }).ToList();

            foreach (var p in sortedPins) {
                sb.AppendLine($"| {p.PinStr} | {p.Macro} | {p.Mode} |");
            }
            sb.AppendLine();
            return sb.ToString();
        }
    }
}

