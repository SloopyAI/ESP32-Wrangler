using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ESP32_Wrangler.Services
{
    public enum PatchId
    {
        None,
        ArduinoJson,
        MongooseArch,
        CppStandard,
        LittleFS,
        WiFi,
        MongooseCore,
        SecurityPassword,
        ServerInit,
        ServerPoll,
        CrashReporterSupport,
        CrashReporterLinker,
        CrashReporterInit
    }

    public class PatchRequirement
    {
        public PatchId Id { get; set; } = PatchId.None;
        public string? Title { get; set; }
        public string? Description { get; set; }
        public bool IsMet { get; set; }
        public bool IsOptional { get; set; }
        public string? Type { get; set; } // "INI", "FILE", "CODE"
    }

    public class ProjectPatchService
    {
        private string _projectRoot;
        private string? _mainCppPath;
        private string _iniPath;

        public ProjectPatchService(string projectRoot)
        {
            _projectRoot = projectRoot;
            _iniPath = Path.Combine(projectRoot, "platformio.ini");
        }

        public async Task<List<PatchRequirement>> AnalyzeProjectAsync(Action<string> log)
        {
            var requirements = new List<PatchRequirement>();
            log($"Analyzing project at: {_projectRoot}");
            _mainCppPath = FindMainCpp(_projectRoot);

            if (!File.Exists(_iniPath))
            {
                log("Error: platformio.ini not found. This is not a valid PlatformIO project.");
                return requirements;
            }

            // 1. Check platformio.ini for LittleFS and ArduinoJson
            var iniContent = File.ReadAllText(_iniPath);
            bool hasLittleFSIni = iniContent.Contains("board_build.filesystem = littlefs");
            bool hasJson = iniContent.Contains("bblanchon/ArduinoJson") || iniContent.Contains("ArduinoJson");
            bool hasMongooseArch = iniContent.Contains("MG_ARCH=MG_ARCH_ESP32");

            requirements.Add(new PatchRequirement 
            { 
                Id = PatchId.ArduinoJson,
                Title = "Library: ArduinoJson", 
                Description = hasJson ? "ArduinoJson library dependency found!" : "Current code does NOT include ArduinoJson (Required for Mongoose server)", 
                IsMet = hasJson,
                Type = "INI"
            });

            requirements.Add(new PatchRequirement 
            { 
                Id = PatchId.MongooseArch,
                Title = "Mongoose Architecture Flag", 
                Description = hasMongooseArch ? "Mongoose ESP32 architecture flag is set." : "Mongoose needs the MG_ARCH_ESP32 flag in platformio.ini.", 
                IsMet = hasMongooseArch,
                Type = "INI"
            });

            // C++ Standard check (Need 17+ for inline variables)
            bool hasModernCpp = iniContent.Contains("-std=c++17") || 
                               iniContent.Contains("-std=gnu++17") || 
                               iniContent.Contains("-std=c++20") || 
                               iniContent.Contains("-std=gnu++20");

            bool hasStandardUnflag = iniContent.Contains("build_unflags") && iniContent.Contains("-std=gnu++11");

            requirements.Add(new PatchRequirement 
            { 
                Id = PatchId.CppStandard,
                Title = "C++ Standard & Unflags", 
                Description = (hasModernCpp && hasStandardUnflag) ? "Project uses C++17+ and explicitly unflags C++11." : "C++ standard needs adjustment (Requires C++17 and unflagging gnu++11).", 
                IsMet = hasModernCpp && hasStandardUnflag,
                Type = "INI"
            });

            bool hasCrashLinker = iniContent.Contains("--wrap=esp_panic_handler");
            requirements.Add(new PatchRequirement
            {
                Id = PatchId.CrashReporterLinker,
                Title = "Crash Reporter Linker Flag",
                Description = hasCrashLinker ? "Panic handler wrapper is active." : "Linker needs --wrap flag.",
                IsMet = hasCrashLinker,
                IsOptional = true,
                Type = "INI"
            });


            // 1b. Global Scan for WiFi and LittleFS Mounts
            bool hasWiFiInclude = false;
            bool hasWiFiBegin = false;
            bool hasLittleFSMount = false;

            var standardDirs = BundleNotesService.GetStandardSourceDirs(_projectRoot);
            foreach (var dir in standardDirs)
            {
                string dirPath = Path.Combine(_projectRoot, dir);
                if (Directory.Exists(dirPath))
                {
                    var allFiles = Directory.GetFiles(dirPath, "*.*", SearchOption.AllDirectories)
                                            .Where(s => s.EndsWith(".cpp") || s.EndsWith(".h") || s.EndsWith(".hpp"));

                    foreach (var file in allFiles)
                    {
                        var content = File.ReadAllText(file);
                        bool hasWiFiCall = content.IndexOf("WiFi.begin(", StringComparison.OrdinalIgnoreCase) >= 0 || 
                                           Regex.IsMatch(content, @"\b[a-zA-Z0-9_]*wifi\s*\(", RegexOptions.IgnoreCase);

                        if (hasWiFiCall) hasWiFiBegin = true;
                        if (content.Contains("#include <WiFi.h>") || content.Contains("#include \"WiFi.h\"")) hasWiFiInclude = true;
                        if (content.Contains("LittleFS.begin(")) hasLittleFSMount = true;

                        if (hasWiFiBegin && hasWiFiInclude && hasLittleFSMount) break;
                    }
                }
                if (hasWiFiBegin && hasWiFiInclude && hasLittleFSMount) break;
            }

            // Combine INI and CODE checks for a single LittleFS requirement
            string lfsDesc = "Project configured and LittleFS mounted in setup().";
            if (!hasLittleFSIni && !hasLittleFSMount) lfsDesc = "Missing INI config and mounting code.";
            else if (!hasLittleFSIni) lfsDesc = "Missing 'board_build.filesystem = littlefs' in platformio.ini.";
            else if (!hasLittleFSMount) lfsDesc = "Missing 'LittleFS.begin()' in setup().";

            requirements.Add(new PatchRequirement
            {
                Id = PatchId.LittleFS,
                Title = "LittleFS Support",
                Description = lfsDesc,
                IsMet = hasLittleFSIni && hasLittleFSMount,
                Type = "INI"
            });

            requirements.Add(new PatchRequirement
            {
                Id = PatchId.WiFi,
                Title = "WiFi Connectivity",
                Description = (hasWiFiInclude && hasWiFiBegin) ? "WiFi initialization looks good!" : "WiFi setup is missing or incomplete (Needs WiFi.begin).",
                IsMet = hasWiFiInclude && hasWiFiBegin,
                Type = "CODE"
            });

            // 2. Check for Mover OTA Files in lib/
            string libPath = Path.Combine(_projectRoot, "lib", "Mongoose");
            bool hasLib = Directory.Exists(libPath) && 
                          File.Exists(Path.Combine(libPath, "mongoose.c")) && 
                          File.Exists(Path.Combine(libPath, "lfsFileServer.h"));

            // We'll store the LFS mount status in the requirements metadata or a local flag for the patch phase
            // For now, let's add a hidden requirement or just use the local bool hasLittleFSMount later.
            // Actually, let's just make sure ApplyPatchAsync has access to this info.

            requirements.Add(new PatchRequirement 
            { 
                Id = PatchId.MongooseCore,
                Title = "Mongoose Core Files", 
                Description = hasLib ? "Mongoose library files are present in lib/Mongoose." : "Mongoose core files need to be added to the project structure.", 
                IsMet = hasLib,
                Type = "FILE"
            });

            // 3. Find main.cpp and scan for code calls
            _mainCppPath = FindMainCpp(_projectRoot);
            if (_mainCppPath != null)
            {
                log($"Found main source file: {Path.GetFileName(_mainCppPath)}");
                var code = File.ReadAllText(_mainCppPath);
                
                bool hasInclude = code.Contains("#include \"lfsFileServer.h\"") || code.Contains("#include <lfsFileServer.h>");
                bool hasInit = code.Contains("initLFSFileServer()");
                bool hasPoll = code.Contains("pollLFSFileServer()");
                bool hasSecurity = code.Contains("const char* master_password");

                requirements.Add(new PatchRequirement 
                { 
                    Id = PatchId.SecurityPassword,
                    Title = "Add security password (default = off)", 
                    Description = hasSecurity ? "Security configuration header found." : "Security password block missing (added as password = \"\" to disable security).", 
                    IsMet = hasSecurity,
                    Type = "CODE"
                });

                requirements.Add(new PatchRequirement 
                { 
                    Id = PatchId.ServerInit,
                    Title = "Server Initialization", 
                    Description = hasInit ? "initLFSFileServer() is correctly called in setup()." : "Server initialization call needs to be added to your setup() function.", 
                    IsMet = hasInit,
                    Type = "CODE"
                });

                requirements.Add(new PatchRequirement 
                { 
                    Id = PatchId.ServerPoll,
                    Title = "Server Loop Polling", 
                    Description = hasPoll ? "pollLFSFileServer() is correctly called in loop()." : "The server needs to be polled in loop() to handle network requests.", 
                    IsMet = hasPoll,
                    Type = "CODE"
                });

                bool hasCrashInclude = code.Contains("crashReporter.h");
                bool hasCrashFile = File.Exists(Path.Combine(_projectRoot, "src", "crashReporter.h"));
                bool hasCrashInit = code.Contains("checkAndReportCrash()");

                requirements.Add(new PatchRequirement
                {
                    Id = PatchId.CrashReporterSupport,
                    Title = "Crash Reporter Support",
                    IsMet = hasCrashInclude && hasCrashFile,
                    IsOptional = true,
                    Type = "CODE"
                });

                requirements.Add(new PatchRequirement
                {
                    Id = PatchId.CrashReporterInit,
                    Title = "Crash Reporter Initialization",
                    IsMet = hasCrashInit,
                    IsOptional = true,
                    Type = "CODE"
                });
            }
            else
            {
                log("Warning: Could not locate a file with setup() and loop() functions.");
            }

            return requirements;
        }

        public static string? FindMainCpp(string root)
        {
            var standardDirs = BundleNotesService.GetStandardSourceDirs(root);
            foreach (var dir in standardDirs)
            {
                string dirPath = Path.Combine(root, dir);
                if (!Directory.Exists(dirPath)) continue;

                foreach (var file in Directory.GetFiles(dirPath, "*.cpp", SearchOption.AllDirectories))
                {
                    var content = File.ReadAllText(file);
                    // Support both setup() and setup(void)
                    bool hasSetup = Regex.IsMatch(content, @"void\s+setup\s*\(\s*(void)?\s*\)");
                    bool hasLoop = Regex.IsMatch(content, @"void\s+loop\s*\(\s*(void)?\s*\)");

                    if (hasSetup && hasLoop)
                    {
                        return file;
                    }
                }
            }
            return null;
        }

        public async Task<bool> ApplyPatchAsync(List<PatchRequirement> missing, string templateSourceDir, Action<string> log)
        {
            try
            {
                // 1. Copy Files
                if (missing.Any(m => m.Type == "FILE" || m.Id == PatchId.CrashReporterSupport))
                {
                    log("Copying Mongoose and LFS Server files...");
                    string destLib = Path.Combine(_projectRoot, "lib", "Mongoose");
                    Directory.CreateDirectory(destLib);

                    // We now expect all template files to be in the app's internal Assets folder
                    string[] filesToCopy = { "mongoose.c", "mongoose.h", "lfsFileServer.h", "wifi_credentials.h", "netConsole.h", "crashReporter.h" };
                    string localAssets = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "PatchTemplates");

                    foreach (var fileName in filesToCopy)
                    {
                        string src = Path.Combine(localAssets, fileName);
                        
                        if (File.Exists(src))
                        {
                            // Surgical destination: crashReporter goes to src, others go to lib/Mongoose
                            string targetDir = (fileName == "crashReporter.h") 
                                ? Path.Combine(_projectRoot, "src") 
                                : Path.Combine(_projectRoot, "lib", "Mongoose");

                            Directory.CreateDirectory(targetDir);
                            File.Copy(src, Path.Combine(targetDir, fileName), true);
                            log($"Copied: {fileName} to {Path.GetFileName(targetDir)}");
                        }
                        else
                        {
                            log($"Error: Critical template file missing in App Assets: {fileName}");
                        }
                    }

                    // Auto-patch Visual Studio C++ project (.vcxproj) if present for MSVC simulator builds
                    try
                    {
                        var vcxprojFiles = Directory.GetFiles(_projectRoot, "*.vcxproj", SearchOption.AllDirectories);
                        foreach (var vcxprojPath in vcxprojFiles)
                        {
                            string xml = File.ReadAllText(vcxprojPath);
                            if (!xml.Contains("mongoose.c"))
                            {
                                int itemGroupIdx = xml.IndexOf("</ItemGroup>");
                                if (itemGroupIdx != -1)
                                {
                                    string mongooseRelPath = Path.Combine(Path.GetFileName(_projectRoot) + "_PLATIO", "lib", "Mongoose", "mongoose.c");
                                    if (!File.Exists(Path.Combine(Path.GetDirectoryName(vcxprojPath)!, mongooseRelPath)))
                                    {
                                        mongooseRelPath = Path.Combine("lib", "Mongoose", "mongoose.c");
                                    }

                                    string entry = $"    <ClCompile Include=\"{mongooseRelPath}\" />\n  ";
                                    xml = xml.Insert(itemGroupIdx, entry);
                                    File.WriteAllText(vcxprojPath, xml);
                                    log($"Patched {Path.GetFileName(vcxprojPath)}: Added mongoose.c for MSVC Simulator build");
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        log($"Warning: Could not auto-patch .vcxproj file: {ex.Message}");
                    }
                }

                // 2. Update INI
                if (missing.Any(m => m.Type == "INI"))
                {
                    log("Updating platformio.ini...");
                    BackupFile(_iniPath);
                    var lines = File.ReadAllLines(_iniPath).ToList();
                    bool iniChanged = false;

                    // LittleFS
                    if (!lines.Any(l => l.Contains("board_build.filesystem = littlefs")))
                    {
                        // Find a good spot (under [env:...])
                        int envIdx = lines.FindIndex(l => l.Trim().StartsWith("[env:"));
                        if (envIdx != -1)
                        {
                            lines.Insert(envIdx + 1, "; auto patcher added\nboard_build.filesystem = littlefs");
                            iniChanged = true;
                        }
                    }

                    // Mongoose Arch Flag
                    if (!lines.Any(l => l.Contains("MG_ARCH=MG_ARCH_ESP32")))
                    {
                        int flagsIdx = lines.FindIndex(l => l.Trim().StartsWith("build_flags"));
                        if (flagsIdx != -1)
                        {
                            lines.Insert(flagsIdx + 1, "    ; auto patcher added\n    -D MG_ARCH=MG_ARCH_ESP32");
                            iniChanged = true;
                        }
                        else
                        {
                            int envIdx = lines.FindIndex(l => l.Trim().StartsWith("[env:"));
                            if (envIdx != -1)
                            {
                                lines.Insert(envIdx + 1, "; auto patcher added\nbuild_flags = \n    -D MG_ARCH=MG_ARCH_ESP32");
                                iniChanged = true;
                            }
                        }
                    }

                    // ArduinoJson
                    if (!lines.Any(l => l.Contains("bblanchon/ArduinoJson") || l.Contains("ArduinoJson")))
                    {
                        int libDepsIdx = lines.FindIndex(l => l.Trim().StartsWith("lib_deps"));
                        if (libDepsIdx != -1)
                        {
                            // Better style: append on a new indented line
                            lines.Insert(libDepsIdx + 1, "    ; auto patcher added\n    bblanchon/ArduinoJson");
                            iniChanged = true;
                        }
                        else
                        {
                            int envIdx = lines.FindIndex(l => l.Trim().StartsWith("[env:"));
                            if (envIdx != -1)
                            {
                                lines.Insert(envIdx + 1, "; auto patcher added\nlib_deps = bblanchon/ArduinoJson");
                                iniChanged = true;
                            }
                        }
                    }



                    // C++ Standard (Ensure C++17)
                    if (!lines.Any(l => l.Contains("-std=c++17") || l.Contains("-std=gnu++17") || l.Contains("-std=c++20") || l.Contains("-std=gnu++20")))
                    {
                        int flagsIdx = lines.FindIndex(l => l.Trim().StartsWith("build_flags"));
                        if (flagsIdx != -1)
                        {
                            lines.Insert(flagsIdx + 1, "    ; auto patcher added\n    -std=gnu++17");
                            iniChanged = true;
                        }
                        else
                        {
                            int envIdx = lines.FindIndex(l => l.Trim().StartsWith("[env:"));
                            if (envIdx != -1)
                            {
                                lines.Insert(envIdx + 1, "; auto patcher added\nbuild_flags = \n    -std=gnu++17");
                                iniChanged = true;
                            }
                        }
                    }

                    // Crash Reporter Linker & Monitor Flags
                    if (missing.Any(r => r.Id == PatchId.CrashReporterLinker))
                    {
                        int envIdx = lines.FindIndex(l => l.Trim().StartsWith("[env:"));
                        if (envIdx != -1)
                        {
                            // 1. Add Monitor Filter only if missing
                            if (!lines.Any(l => l.Contains("monitor_filters")))
                            {
                                lines.Insert(envIdx + 1, "monitor_filters = esp32_exception_decoder  ; PlatformIO IDE decodes stack traces in its own serial monitor");
                                iniChanged = true;
                            }
                            
                            // 2. Add Linker Wrappers only if missing from build_flags
                            int flagsIdx = lines.FindIndex(l => l.Trim().StartsWith("build_flags"));
                            if (flagsIdx != -1)
                            {
                                if (!lines.Any(l => l.Contains("--wrap=esp_panic_handler")))
                                {
                                    lines.Insert(flagsIdx + 1, "    -Wl,--wrap=esp_panic_handler               ; Intercepts hardware panics → our handler saves backtrace to RTC memory");
                                    iniChanged = true;
                                }
                                if (!lines.Any(l => l.Contains("--wrap=abort")))
                                {
                                    // Use a fresh search for flagsIdx in case the previous insert shifted things
                                    int currentFlagsIdx = lines.FindIndex(l => l.Trim().StartsWith("build_flags"));
                                    lines.Insert(currentFlagsIdx + 1, "    -Wl,--wrap=abort                           ; Intercepts software aborts → our handler saves crash reason to RTC memory");
                                    iniChanged = true;
                                }
                            }
                            else
                            {
                                lines.Insert(envIdx + 2, "build_flags = \n    -Wl,--wrap=esp_panic_handler               ; Intercepts hardware panics → our handler saves backtrace to RTC memory\n    -Wl,--wrap=abort                           ; Intercepts software aborts → our handler saves crash reason to RTC memory");
                                iniChanged = true;
                            }
                        }
                    }

                    if (iniChanged) File.WriteAllLines(_iniPath, lines);

                    // C++ Standard (Ensure gnu++11 is UNFLAGGED exclusively)
                    if (!lines.Any(l => l.Contains("build_unflags") && l.Contains("-std=gnu++11")))
                    {
                        int unflagsIdx = lines.FindIndex(l => l.Trim().StartsWith("build_unflags"));
                        if (unflagsIdx != -1)
                        {
                            lines.Insert(unflagsIdx + 1, "    -std=gnu++11");
                            iniChanged = true;
                        }
                        else
                        {
                            // Try to find build_flags first to group them together
                            int targetIdx = lines.FindIndex(l => l.Trim().StartsWith("build_flags"));
                            
                            if (targetIdx != -1)
                            {
                                // Scan forward to find the end of the build_flags block (where indentation stops)
                                int scanIdx = targetIdx + 1;
                                while (scanIdx < lines.Count && (string.IsNullOrWhiteSpace(lines[scanIdx]) || lines[scanIdx].StartsWith(" ") || lines[scanIdx].StartsWith("\t")))
                                {
                                    scanIdx++;
                                }
                                targetIdx = scanIdx - 1; // Insert AFTER the last indented line or blank line in that block
                            }
                            else
                            {
                                // If no build_flags, fall back to top of [env:]
                                targetIdx = lines.FindIndex(l => l.Trim().StartsWith("[env:"));
                            }

                            if (targetIdx != -1)
                            {
                                // Add a spacing newline if we are attaching to a block
                                lines.Insert(targetIdx + 1, "\n; auto patcher added\nbuild_unflags = \n    -std=gnu++11");
                                iniChanged = true;
                            }
                        }
                    }

                    if (iniChanged) File.WriteAllLines(_iniPath, lines);
                }

                // 3. Handle CODE Changes (main.cpp)
                _mainCppPath = FindMainCpp(_projectRoot);
                if (_mainCppPath != null)
                {
                    string code = File.ReadAllText(_mainCppPath);
                    BackupFile(_mainCppPath);

                    // 3a. Inject Headers
                    var lines = code.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None).ToList();
                    int lastIncludeIdx = -1;
                    for (int i = 0; i < lines.Count; i++) if (lines[i].Trim().StartsWith("#include")) lastIncludeIdx = i;
                    if (lastIncludeIdx != -1) {
                        // Skip past #endif if we are in a block
                        int check = lastIncludeIdx + 1;
                        while (check < lines.Count && (string.IsNullOrWhiteSpace(lines[check]) || lines[check].Trim().StartsWith("#endif") || lines[check].Trim().StartsWith("//"))) {
                            if (lines[check].Trim().StartsWith("#endif"))
                            {
                                lastIncludeIdx = check;
                                break;
                            }
                            check++;
                        }
                    }

                    var newHeaders = new List<string>();
                    // Headers are checked directly against the code, NOT gated on requirement titles.
                    // "Mongoose Core Files" is a FILE requirement (lib/ presence) - if already Met it
                    // won't be in 'missing', so we'd never add the #includes. Direct check fixes this.
                    if (!code.Contains("#include <WiFi.h>") && !code.Contains("#include \"WiFi.h\""))
                        newHeaders.Add("#include <WiFi.h>");
                    if (!code.Contains("#include \"wifi_credentials.h\"") && !code.Contains("#include <wifi_credentials.h>"))
                        newHeaders.Add("#include \"wifi_credentials.h\"");
                    if (!code.Contains("#include \"lfsFileServer.h\"") && !code.Contains("#include <lfsFileServer.h>"))
                        newHeaders.Add("#include \"lfsFileServer.h\"");
                    if (missing.Any(r => r.Id == PatchId.CrashReporterSupport) && !code.Contains("#include \"crashReporter.h\"") && !code.Contains("#include <crashReporter.h>")) 
                        newHeaders.Add("#include \"crashReporter.h\"");

                    if (newHeaders.Count > 0) {
                        newHeaders.Insert(0, "// auto patcher added");
                        lines.InsertRange(lastIncludeIdx + 1, newHeaders);
                        code = string.Join("\n", lines);
                    }

                    // 3b. Inject Globals
                    if (missing.Any(r => r.Id == PatchId.SecurityPassword) && !code.Contains("master_password"))
                    {
                        string securityCode = "\n// auto patcher added\nconst char* master_password = \"\"; // Change this to lock the board\n\n";

                        code = code.Insert(code.IndexOf("void setup"), securityCode);
                        log("Injected Security Password");
                    }

                    // 3c. Inject setup() body
                    var setupMatch = Regex.Match(code, @"void\s+setup\s*\(\s*(?:void)?\s*\)\s*\{");
                    if (setupMatch.Success)
                    {
                        int setupStart = setupMatch.Index + setupMatch.Length;
                        int setupEnd = FindClosingBrace(code, setupStart);

                        if (setupEnd != -1)
                        {
                            string setupBody = code.Substring(setupStart, setupEnd - setupStart);
                            
                            // Find the best "Network Point" for injections.
                            // We use the LAST network keyword so we land after the full
                            // connection loop (while WL_CONNECTED / localIP print), not inside it.
                            int networkIdx = setupStart;
                            var netMatches = Regex.Matches(setupBody, @"WL_CONNECTED|WiFi\.localIP|WiFi\.begin", RegexOptions.IgnoreCase);
                            if (netMatches.Count > 0) {
                                var lastNetMatch = netMatches[netMatches.Count - 1];
                                int scanIdx = setupStart + lastNetMatch.Index + lastNetMatch.Length;
                                int braceDepth = 0;
                                while (scanIdx < setupEnd) {
                                    char c = code[scanIdx];
                                    if (c == '{')
                                    {
                                        braceDepth++;
                                    }
                                    else if (c == '}')
                                    {
                                        braceDepth--;
                                        if (braceDepth <= 0)
                                        {
                                            networkIdx = scanIdx + 1;
                                            break;
                                        }
                                    }
                                    else if (c == ';' && braceDepth == 0)
                                    {
                                        networkIdx = scanIdx + 1;
                                        break;
                                    }
                                    scanIdx++;
                                }
                            }

                            // Build surgical injections for setup()
                            if (missing.Any(r => r.Id == PatchId.WiFi) && !code.Contains("WiFi.begin("))
                            {
                                // Find Serial.begin() to inject WiFi after it (so Serial output isn't lost)
                                int wifiInsertIdx = setupStart;
                                var serialMatch = Regex.Match(setupBody, @"Serial\.begin\s*\(\s*\d+\s*\)\s*;");
                                if (serialMatch.Success)
                                    wifiInsertIdx = setupStart + serialMatch.Index + serialMatch.Length;

                                string wifiCode = @"

	// auto patcher added
	// --- START WIFI SETUP ---
	if (strcmp(WIFI_SSID, ""YOUR_SSID"") == 0 || strcmp(WIFI_PASSWORD, ""YOUR_PASSWORD"") == 0) {
#ifdef ARDUINO
		// maybe the wifi manager app has run and the actual users
		// SSID and password are stored in the nonvolatile flash
		// this will use those args if they are present
		WiFi.begin();
#endif
	}
	else {
		WiFi.begin(WIFI_SSID, WIFI_PASSWORD);
	}

	Serial.print(""Connecting to WiFi"");
	while (WiFi.status() != WL_CONNECTED) {
		delay(500);
		Serial.print(""."");
	}
	Serial.printf(""\nConnected via SSID '%s', IP: %s\n"", WiFi.SSID().c_str(), WiFi.localIP().toString().c_str());";
                                code = code.Insert(wifiInsertIdx, wifiCode);
                                setupEnd += wifiCode.Length;
                                log("Injected WiFi Setup");

                                // Recalculate networkIdx from scratch using the updated code.
                                // Simple offset was wrong: networkIdx started at setupStart (not wifiInsertIdx),
                                // so adding wifiCode.Length landed it inside the WiFi block itself.
                                string updatedSetupBody = code.Substring(setupStart, setupEnd - setupStart);
                                networkIdx = setupStart;
                                var updatedMatches = Regex.Matches(updatedSetupBody, @"WL_CONNECTED|WiFi\.localIP|WiFi\.begin", RegexOptions.IgnoreCase);
                                if (updatedMatches.Count > 0) {
                                    var lastM = updatedMatches[updatedMatches.Count - 1];
                                    int si = setupStart + lastM.Index + lastM.Length;
                                    int bd = 0;
                                    while (si < setupEnd) {
                                        char ch = code[si];
                                        if (ch == '{')
                                        {
                                            bd++;
                                        }
                                        else if (ch == '}')
                                        {
                                            bd--;
                                            if (bd <= 0)
                                            {
                                                networkIdx = si + 1;
                                                break;
                                            }
                                        }
                                        else if (ch == ';' && bd == 0)
                                        {
                                            networkIdx = si + 1;
                                            break;
                                        }
                                        si++;
                                    }
                                }
                            }

                            string netInjections = "";
                            // LittleFS mount: checked directly against code, not requirement title.
                            if (!code.Contains("LittleFS.begin("))
                            {
                                netInjections += "\n\tif (LittleFS.begin()) {\n" +
                                                 "\t\tSerial.println(\"LittleFS mounted successfully\");\n" +
                                                 "\t} else {\n" +
                                                 "\t\tSerial.println(\"Failed to mount LittleFS\");\n" +
                                                 "\t}\n";
                            }
                            if (missing.Any(r => r.Id == PatchId.ServerInit) && !code.Contains("initLFSFileServer()"))
                            {
                                netInjections += "\n\n\tinitLFSFileServer();  // Start OTA Server";
                            }
                            if (missing.Any(r => r.Id == PatchId.CrashReporterInit) && !code.Contains("checkAndReportCrash()"))
                            {
                                netInjections += "\n\tcheckAndReportCrash(); // Check for crashes once network is up";
                            }

                            if (!string.IsNullOrEmpty(netInjections))
                            {
                                netInjections += "\n\t// End of Auto Patched block";

                                code = code.Insert(networkIdx, netInjections);
                                log("Injected Network-ready components");
                            }
                        }
                    }

                    // 3d. Inject loop() body
                    if (missing.Any(r => r.Id == PatchId.ServerPoll) && !code.Contains("pollLFSFileServer()"))
                    {
                        var loopMatch = Regex.Match(code, @"void\s+loop\s*\(\s*(?:void)?\s*\)\s*\{");
                        if (loopMatch.Success)
                        {
                            code = code.Insert(loopMatch.Index + loopMatch.Length, 
                                "\n\t// auto patcher added\n\tpollLFSFileServer();\n");


                            log("Injected Server Loop Polling");
                        }
                    }

                    File.WriteAllText(_mainCppPath, code);
                }

                return true;
            }
            catch (Exception ex)
            {
                log($"Patch Error: {ex.Message}");
                return false;
            }
        }

        private int FindClosingBrace(string code, int startPos)
        {
            int braceCount = 1;
            for (int i = startPos; i < code.Length; i++)
            {
                if (code[i] == '{') braceCount++;
                else if (code[i] == '}') {
                    braceCount--;
                    if (braceCount == 0) return i;
                }
            }
            return -1;
        }

        private void BackupFile(string path)
        {
            try
            {
                string backupPath = path + ".bak";
                if (File.Exists(path))
                {
                    File.Copy(path, backupPath, true);
                }
            }
            catch { /* Best effort */ }
        }
    }
}
