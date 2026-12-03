using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ESP32_Wrangler.Models;

namespace ESP32_Wrangler.Services
{
    public static class FirmwareMapParser
    {
        public static MapAnalysisReport Parse(string mapFilePath, long partitionSizeBytes = 0)
        {
            var report = new MapAnalysisReport
            {
                MapFilePath = mapFilePath
            };

            if (!File.Exists(mapFilePath))
            {
                report.Recommendations.Add("Map file not found: " + mapFilePath);
                return report;
            }

            var fi = new FileInfo(mapFilePath);
            report.BuildTimestamp = fi.LastWriteTime;

            if (partitionSizeBytes > 0)
            {
                report.PartitionCapacityBytes = partitionSizeBytes;
            }

            // Intermediate data structures
            var objectMap = new Dictionary<string, MapObjectItem>(StringComparer.OrdinalIgnoreCase);
            bool inMemoryMap = false;
            bool readingMemoryConfig = false;
            long dramCap = 0;
            long iramCap = 0;
            string? pendingSection = null;

            // Regex for 1-line or 2-line mapping:
            // Line with section + addr + size + target
            // e.g.:  .flash.text   0x42000020   0x1b4   path/to/archive.a(file.o)
            var hexRegex = new Regex(@"^\s+0x([0-9a-fA-F]+)\s+0x([0-9a-fA-F]+)\s+(.+)$", RegexOptions.Compiled);

            using (var fs = new FileStream(mapFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536))
            using (var reader = new StreamReader(fs))
            {
                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    // 1. Detect Memory Configuration block for chip variant & limits
                    if (!inMemoryMap)
                    {
                        if (line.StartsWith("Memory Configuration"))
                        {
                            readingMemoryConfig = true;
                            continue;
                        }

                        if (readingMemoryConfig)
                        {
                            if (line.StartsWith("Linker script and memory map"))
                            {
                                readingMemoryConfig = false;
                                inMemoryMap = true;
                                continue;
                            }

                            string trimmedConfig = line.Trim();
                            if (trimmedConfig.StartsWith("dram0_0_seg"))
                            {
                                var parts = trimmedConfig.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                                if (parts.Length >= 3 && long.TryParse(parts[2].Replace("0x", ""), NumberStyles.HexNumber, null, out long dramLen))
                                {
                                    dramCap = dramLen;
                                }
                            }
                            else if (trimmedConfig.StartsWith("iram0_0_seg"))
                            {
                                var parts = trimmedConfig.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                                if (parts.Length >= 3 && long.TryParse(parts[2].Replace("0x", ""), NumberStyles.HexNumber, null, out long iramLen))
                                {
                                    iramCap = iramLen;
                                }
                            }
                            else if (trimmedConfig.StartsWith("ext_ram_seg") || trimmedConfig.Contains("spiram"))
                            {
                                report.HasPsram = true;
                            }
                            continue;
                        }

                        if (line.StartsWith("Linker script and memory map"))
                        {
                            inMemoryMap = true;
                            continue;
                        }

                        // Still before memory map -> ignore dead/discarded code
                        continue;
                    }

                    // Detect toolchain from LOAD lines right after "Linker script and memory map"
                    if (line.StartsWith("LOAD ") && line.Contains("toolchain"))
                    {
                        if (line.Contains("esp32s3")) report.ChipVariant = "ESP32-S3 (Xtensa)";
                        else if (line.Contains("esp32s2")) report.ChipVariant = "ESP32-S2 (Xtensa)";
                        else if (line.Contains("esp32c3")) report.ChipVariant = "ESP32-C3 (RISC-V)";
                        else if (line.Contains("esp32c6")) report.ChipVariant = "ESP32-C6 (RISC-V)";
                        else if (line.Contains("esp32h2")) report.ChipVariant = "ESP32-H2 (RISC-V)";
                        else if (line.Contains("xtensa-esp32-")) report.ChipVariant = "ESP32 (Classic Xtensa)";
                        continue;
                    }

                    // 2. Stop condition: End of memory map
                    if (line.StartsWith("Cross Reference Table") || line.StartsWith("/DISCARD/"))
                    {
                        break;
                    }

                    // 3. Ignore relaxation duplicate notes
                    if (line.Contains("(size before relaxing)"))
                    {
                        continue;
                    }

                    // 4. Ignore linker script assertions & directives
                    if (line.Contains("=") || line.Contains("ASSERT (") || line.Contains("ALIGN (") || line.Contains("ABSOLUTE (") || line.Contains("ORIGIN ("))
                    {
                        pendingSection = null;
                        continue;
                    }

                    // Check for target lines
                    string sec = "";
                    long addr = 0;
                    long sz = 0;
                    string target = "";

                    string lineTrimmed = line.Trim();
                    if (string.IsNullOrEmpty(lineTrimmed))
                    {
                        pendingSection = null;
                        continue;
                    }

                    // Handle single-line or multi-line section entries
                    if (line.StartsWith(" .") || line.StartsWith(" COMMON"))
                    {
                        var tokens = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (tokens.Length >= 4 && tokens[1].StartsWith("0x") && tokens[2].StartsWith("0x"))
                        {
                            sec = tokens[0];
                            long.TryParse(tokens[1].Replace("0x", ""), NumberStyles.HexNumber, null, out addr);
                            long.TryParse(tokens[2].Replace("0x", ""), NumberStyles.HexNumber, null, out sz);
                            
                            // Target is remainder of the line to preserve spaces in library paths
                            int idx3 = line.IndexOf(tokens[2], StringComparison.Ordinal);
                            if (idx3 >= 0)
                            {
                                int pathIdx = idx3 + tokens[2].Length;
                                target = line.Substring(pathIdx).Trim();
                            }
                            else
                            {
                                target = string.Join(" ", tokens.Skip(3));
                            }
                            pendingSection = null;
                        }
                        else if (tokens.Length == 1)
                        {
                            pendingSection = tokens[0];
                            continue;
                        }
                        else
                        {
                            pendingSection = null;
                            continue;
                        }
                    }
                    else if (pendingSection != null)
                    {
                        var match = hexRegex.Match(line);
                        if (match.Success)
                        {
                            sec = pendingSection;
                            long.TryParse(match.Groups[1].Value, NumberStyles.HexNumber, null, out addr);
                            long.TryParse(match.Groups[2].Value, NumberStyles.HexNumber, null, out sz);
                            target = match.Groups[3].Value.Trim();
                        }
                        pendingSection = null;
                    }
                    else
                    {
                        continue;
                    }

                    if (sz <= 0 || string.IsNullOrEmpty(target) || target.StartsWith("*fill*"))
                    {
                        continue;
                    }

                    // Check if SPIRAM driver was included in the binary
                    if (!report.HasPsram && (target.Contains("spiram") || target.Contains("opiram_psram")))
                    {
                        report.HasPsram = true;
                    }

                    // Identify memory region
                    var region = ClassifyRegion(sec, addr);
                    if (region == null)
                    {
                        continue; // debug or non-allocable section
                    }

                    // Normalize target path
                    string objKey = NormalizeObjectKey(target);
                    if (!objectMap.TryGetValue(objKey, out var objItem))
                    {
                        objItem = CreateObjectItem(objKey, target);
                        objectMap[objKey] = objItem;
                    }

                    // Accumulate size into appropriate bucket
                    switch (region.Value)
                    {
                        case MemoryRegionType.Flash:
                            objItem.FlashBytes += sz;
                            report.TotalFlashBytes += sz;
                            break;
                        case MemoryRegionType.InternalDram:
                            objItem.DramBytes += sz;
                            report.TotalInternalDramBytes += sz;
                            // .data also exists in the flash firmware image
                            if (sec.StartsWith(".data") || sec.StartsWith(".dram0.data"))
                            {
                                report.TotalFlashBytes += sz;
                            }
                            break;
                        case MemoryRegionType.InternalIram:
                            objItem.IramBytes += sz;
                            report.TotalInternalIramBytes += sz;
                            // IRAM is stored in flash image and copied to IRAM at boot
                            report.TotalFlashBytes += sz;
                            break;
                    }

                    // Extract symbol name if available from section (e.g. .data._ZL8s_planes or .text.myFunc)
                    string symName = ExtractSymbolName(sec);
                    if (!string.IsNullOrEmpty(symName))
                    {
                        objItem.Symbols.Add(new MapSymbolItem
                        {
                            Name = symName,
                            Address = addr,
                            Size = sz,
                            Region = region.Value
                        });
                    }
                }
            }

            // Classic ESP32 has separate DRAM and IRAM pools; ESP32-S3/S2/C3/C6 alias both onto one shared DIRAM pool
            if (dramCap > 0 || iramCap > 0)
            {
                bool isClassicEsp32 = report.ChipVariant.StartsWith("ESP32 (Classic", StringComparison.OrdinalIgnoreCase);
                report.TotalSramCapacityBytes = isClassicEsp32
                    ? (dramCap + iramCap)
                    : Math.Max(dramCap, iramCap);
            }

            // Group all objects into high-level subsystems
            var groups = GroupIntoSubsystems(objectMap.Values, report.TotalFlashBytes, report.TotalInternalSramBytes);
            foreach (var g in groups)
            {
                report.Subsystems.Add(g);
            }

            // Generate actionable recommendations
            GenerateRecommendations(report, objectMap.Values);

            return report;
        }

        private static MemoryRegionType? ClassifyRegion(string sec, long addr)
        {
            string s = sec.ToLowerInvariant();

            // Ignore non-allocable ELF metadata (.xt.prop, .xt.lit, .debug_*, .comment) or any section at address < 0x30000000
            if (addr < 0x30000000 || s.StartsWith(".xt.") || s.StartsWith(".debug_") || s.StartsWith(".comment") || s.StartsWith(".xtensa") || s.StartsWith(".riscv") || s.Contains("noload"))
            {
                return null;
            }

            if (s.StartsWith(".rtc") || (addr >= 0x50000000 && addr < 0x60100000) || (addr >= 0x3FF80000 && addr < 0x3FF82000) || (addr >= 0x400C0000 && addr < 0x400C2000))
            {
                return MemoryRegionType.Rtc;
            }

            // IRAM (Internal Instruction RAM loaded from Flash: ESP32-S3 0x40370000..0x403DFFFF, Classic ESP32 0x40080000..0x4009FFFF)
            if (s.StartsWith(".iram0") || s.StartsWith(".iram1") || (addr >= 0x40370000 && addr < 0x403E0000) || (addr >= 0x40080000 && addr < 0x400A0000))
            {
                return MemoryRegionType.InternalIram;
            }

            // DRAM (Static Data & BSS: ESP32-S3 0x3FC88000..0x3FCFFFFF, Classic ESP32 0x3FFAE000..0x3FFFFFFF)
            if (s.StartsWith(".dram0") || s.StartsWith(".data") || s.StartsWith(".bss") || s.StartsWith("common") || (addr >= 0x3FC80000 && addr < 0x3FD00000) || (addr >= 0x3FFAE000 && addr < 0x40000000))
            {
                return MemoryRegionType.InternalDram;
            }

            // Flash Code & Read-Only Data
            return MemoryRegionType.Flash;
        }

        private static string NormalizeObjectKey(string rawTarget)
        {
            string t = rawTarget.Replace('\\', '/');
            // Remove build directory hash e.g. .pio/build/esp32-s3-devkitc-1/libfbf/liblvgl.a(lv_btn.c.o) -> liblvgl.a(lv_btn.c.o)
            int lastSlash = t.LastIndexOf('/');
            if (t.Contains('(') && t.Contains(')'))
            {
                // Archive with member e.g. liblvgl.a(lv_btn.c.o)
                int openParen = t.IndexOf('(');
                string archivePart = t.Substring(0, openParen);
                string memberPart = t.Substring(openParen);
                string archiveName = archivePart.Substring(archivePart.LastIndexOf('/') + 1);
                return $"{archiveName}{memberPart}";
            }

            return lastSlash >= 0 ? t.Substring(lastSlash + 1) : t;
        }

        private static MapObjectItem CreateObjectItem(string key, string fullPath)
        {
            var item = new MapObjectItem();
            string p = fullPath.Replace('\\', '/');

            if (key.Contains('(') && key.EndsWith(")"))
            {
                int openParen = key.IndexOf('(');
                item.ArchiveName = key.Substring(0, openParen);
                item.ObjectFileName = key.Substring(openParen + 1, key.Length - openParen - 2);
            }
            else
            {
                item.ObjectFileName = key;
                item.ArchiveName = ExtractLooseLibraryName(p);
            }

            // Subgroup classification for LVGL and App code
            if (item.ArchiveName.Equals("liblvgl.a", StringComparison.OrdinalIgnoreCase))
            {
                item.SubGroup = CategorizeLvgl(item.ObjectFileName);
            }
            else if (p.Contains("/src/", StringComparison.OrdinalIgnoreCase) && !p.Contains("/lib", StringComparison.OrdinalIgnoreCase))
            {
                item.SubGroup = "App Source";
            }
            else if (!string.IsNullOrEmpty(item.ArchiveName))
            {
                item.SubGroup = item.ArchiveName;
            }
            else
            {
                item.SubGroup = "System / CRT";
            }

            return item;
        }

        private static string ExtractLooseLibraryName(string normalizedPath)
        {
            // Matches PlatformIO unarchived library path e.g. ".pio/build/esp32-s3-devkitc-1/lib8a6/LovyanGFX/..."
            int buildIdx = normalizedPath.IndexOf("/.pio/build/", StringComparison.OrdinalIgnoreCase);
            if (buildIdx < 0 && normalizedPath.StartsWith(".pio/build/", StringComparison.OrdinalIgnoreCase))
                buildIdx = 0;

            if (buildIdx >= 0)
            {
                var segments = normalizedPath.Substring(buildIdx).TrimStart('/').Split('/');
                // segments: [0]=.pio, [1]=build, [2]=<env>, [3]=libXXX, [4]=<LibraryName>
                if (segments.Length >= 5 && segments[3].StartsWith("lib", StringComparison.OrdinalIgnoreCase))
                {
                    return segments[4];
                }
            }

            if (normalizedPath.Contains("/LovyanGFX/", StringComparison.OrdinalIgnoreCase)) return "LovyanGFX";
            if (normalizedPath.Contains("/TFT_eSPI/", StringComparison.OrdinalIgnoreCase)) return "TFT_eSPI";
            return "";
        }

        public static string CategorizeLvgl(string fname)
        {
            string f = fname.ToLowerInvariant();
            if (f.StartsWith("lv_font_") || f.Contains("font"))
                return "Fonts (Montserrat & Custom)";
            if (f.StartsWith("lv_draw"))
                return "Draw Engine & Rendering";
            if (f.StartsWith("lv_obj") || f.StartsWith("lv_group") || f.StartsWith("lv_style") || f.StartsWith("lv_theme") || f.StartsWith("lv_event"))
                return "Core Engine & Styling";
            if (f.StartsWith("lv_flex") || f.StartsWith("lv_grid"))
                return "Layouts (Flex / Grid)";
            if (f.StartsWith("lv_anim") || f.StartsWith("lv_timer") || f.StartsWith("lv_mem") || f.StartsWith("lv_ll") || f.StartsWith("lv_math"))
                return "System, Utilities & Anim";
            if (f.StartsWith("lv_btn") || f.StartsWith("lv_slider") || f.StartsWith("lv_switch") || f.StartsWith("lv_arc") || f.StartsWith("lv_bar") ||
                f.StartsWith("lv_chart") || f.StartsWith("lv_table") || f.StartsWith("lv_label") || f.StartsWith("lv_roller") || f.StartsWith("lv_dropdown") ||
                f.StartsWith("lv_textarea") || f.StartsWith("lv_img") || f.StartsWith("lv_canvas") || f.StartsWith("lv_checkbox") || f.StartsWith("lv_meter") ||
                f.StartsWith("lv_menu") || f.StartsWith("lv_msgbox") || f.StartsWith("lv_span") || f.StartsWith("lv_tabview") || f.StartsWith("lv_tileview"))
                return "Widgets (UI Controls)";

            return "Other LVGL";
        }

        private static string ExtractSymbolName(string sec)
        {
            // Section names like: .data._ZL8s_planes or .text.my_func or .rodata.font_data
            if (sec.StartsWith(".data.") || sec.StartsWith(".bss.") || sec.StartsWith(".text.") || sec.StartsWith(".rodata.") || sec.StartsWith(".literal."))
            {
                int dotIdx = sec.IndexOf('.', 1);
                if (dotIdx > 0 && dotIdx < sec.Length - 1)
                {
                    string sym = sec.Substring(dotIdx + 1);
                    return DemangleSymbolName(sym);
                }
            }
            return "";
        }

        public static string DemangleSymbolName(string sym)
        {
            if (string.IsNullOrEmpty(sym)) return sym;

            // GCC Itanium ABI for local/static variables: _ZL<length><name>
            // e.g. _ZL4s_ui -> s_ui, _ZL8s_planes -> s_planes
            if (sym.StartsWith("_ZL"))
            {
                int i = 3;
                while (i < sym.Length && char.IsDigit(sym[i]))
                {
                    i++;
                }
                if (i > 3 && i < sym.Length)
                {
                    return sym.Substring(i);
                }
            }

            // GCC anonymous namespace static: _ZN12_GLOBAL__N_1...
            if (sym.StartsWith("_Z"))
            {
                // Simple cleanup if ending with a clean identifier
                int lastDigit = -1;
                for (int j = 2; j < sym.Length; j++)
                {
                    if (char.IsDigit(sym[j])) lastDigit = j;
                    else break;
                }
                if (lastDigit >= 2 && lastDigit + 1 < sym.Length)
                {
                    return sym.Substring(lastDigit + 1);
                }
            }

            return sym;
        }

        private static List<MapSubsystemGroup> GroupIntoSubsystems(IEnumerable<MapObjectItem> objects, long totalFlash, long totalSram)
        {
            var dict = new Dictionary<string, MapSubsystemGroup>(StringComparer.OrdinalIgnoreCase);

            MapSubsystemGroup GetGroup(string key, string displayName, string quickNotes)
            {
                if (!dict.TryGetValue(key, out var group))
                {
                    group = new MapSubsystemGroup
                    {
                        CategoryKey = key,
                        DisplayName = displayName,
                        QuickNotes = quickNotes
                    };
                    dict[key] = group;
                }
                return group;
            }

            foreach (var obj in objects)
            {
                string arch = obj.ArchiveName.ToLowerInvariant();
                string file = obj.ObjectFileName.ToLowerInvariant();

                MapSubsystemGroup g;

                if (arch.Contains("lvgl"))
                {
                    g = GetGroup("lvgl", "Graphics: LVGL (liblvgl.a)", "UI controls, drawing pipeline & fonts");
                }
                else if (arch.Contains("lovyangfx") || file.Contains("lovyangfx") || file.StartsWith("lgfx_"))
                {
                    g = GetGroup("lovyangfx", "Graphics: LovyanGFX", "Display panel, touch bus & sprites");
                }
                else if (arch.Contains("tft_espi") || file.Contains("tft_espi"))
                {
                    g = GetGroup("tft_espi", "Graphics: TFT_eSPI", "Bodmer TFT display driver, fonts & sprites");
                }
                else if (obj.SubGroup == "App Source")
                {
                    g = GetGroup("app", "Your App Code", "Application logic, pages & custom buffers");
                }
                else if (obj.SubGroup == "System / CRT")
                {
                    g = GetGroup("runtime", "C/C++ Standard Runtime", "Standard C runtime & math libraries");
                }
                else if (arch.Contains("arduino") || file.StartsWith("esp32-hal-"))
                {
                    g = GetGroup("arduino", "Arduino Core & HAL", "Serial, Stream, Print, GPIO hal");
                }
                else if (arch.Contains("net80211") || arch.Contains("libpp") || arch.Contains("wpa") || arch.Contains("coexist") || arch.Contains("smartconfig") || arch.Contains("wifi"))
                {
                    g = GetGroup("wifi", "WiFi Core & Radio", "Espressif 802.11 MAC, WPA supplicant");
                }
                else if (arch.Contains("lwip"))
                {
                    g = GetGroup("lwip", "Network Stack (lwIP)", "TCP/IP sockets, DNS & buffers");
                }
                else if (arch.Contains("libc") || arch.Contains("libm") || arch.Contains("libgcc") || arch.Contains("libstdc++"))
                {
                    g = GetGroup("runtime", "C/C++ Standard Runtime", "Standard C runtime & math libraries");
                }
                else if (arch.Contains("mbedtls") || arch.Contains("wolfssl"))
                {
                    g = GetGroup("crypto", "TLS & Cryptography", "mbedTLS SSL certificates & AES");
                }
                else if (arch.Contains("freertos") || arch.Contains("esp_system") || arch.Contains("soc") || arch.Contains("heap") || arch.Contains("driver") || arch.Contains("esp_hw_support"))
                {
                    g = GetGroup("system", "ESP-IDF System & RTOS", "FreeRTOS kernel, system drivers & timers");
                }
                else if (arch.Contains("littlefs") || arch.Contains("spiffs") || arch.Contains("fatfs") || arch.Contains("libsd") || arch.Contains("libfs"))
                {
                    g = GetGroup("storage", "Filesystem & Storage", "LittleFS, SD Card & VFS layer");
                }
                else
                {
                    string cleanLibName = !string.IsNullOrEmpty(obj.ArchiveName) ? obj.ArchiveName : "Other Components";
                    g = GetGroup(cleanLibName, $"Lib: {cleanLibName}", "External / 3rd party dependency");
                }

                g.FlashBytes += obj.FlashBytes;
                g.DramBytes += obj.DramBytes;
                g.IramBytes += obj.IramBytes;
                g.Objects.Add(obj);
            }

            var result = dict.Values.OrderByDescending(x => x.FlashBytes).ToList();
            long sumGroupFlash = result.Sum(x => x.FlashBytes);
            foreach (var g in result)
            {
                g.FlashPercent = sumGroupFlash > 0 ? (g.FlashBytes / (double)sumGroupFlash) * 100.0 : 0.0;
                long gSram = g.DramBytes + g.IramBytes;
                g.DramPercent = totalSram > 0 ? (gSram / (double)totalSram) * 100.0 : 0.0;
            }

            return result;
        }

        private static void GenerateRecommendations(MapAnalysisReport report, IEnumerable<MapObjectItem> objects)
        {
            // 1. Overall SRAM Health Check first
            long freeSram = report.TotalSramCapacityBytes - report.TotalInternalSramBytes;
            bool isSramLow = freeSram < 65536;

            if (isSramLow)
            {
                report.Recommendations.Add($"(!) [Critical] Free internal SRAM before heap is only {freeSram / 1024.0:F1} KB! Your board is at risk of stack overflow or malloc failures.");
            }
            else
            {
                report.Recommendations.Add($"(*) [Healthy] {freeSram / 1024.0:F1} KB of internal SRAM remains available for runtime heap and stack allocation.");
            }

            // 2. File-level Static RAM audit (Threshold: >= 32 KB, or >= 16 KB if SRAM is low)
            long thresholdBytes = isSramLow ? (16L * 1024) : (32L * 1024);
            var appLargeDram = objects
                .Where(o => (o.SubGroup == "App Source" || string.IsNullOrEmpty(o.ArchiveName)) && o.DramBytes >= thresholdBytes)
                .OrderByDescending(o => o.DramBytes)
                .ToList();

            foreach (var item in appLargeDram)
            {
                // Find the largest symbol in this object if available to give concrete insight
                var largestSymbol = item.Symbols
                    .Where(s => s.Region == MemoryRegionType.InternalDram)
                    .OrderByDescending(s => s.Size)
                    .FirstOrDefault();

                string symDetail = largestSymbol != null && largestSymbol.Size >= 2048 
                    ? $" (largest: '{largestSymbol.Name}' at {largestSymbol.Size / 1024.0:F1} KB)" 
                    : "";

                string prefix = isSramLow ? "(!)" : "(i)";
                string category = isSramLow ? "[High RAM]" : "[RAM Notice]";

                if (report.HasPsram)
                {
                    report.Recommendations.Add($"{prefix} {category} '{item.ObjectFileName}' consumes {item.DramBytes / 1024.0:F1} KB of internal SRAM{symDetail}.\n    Tip: Consider dynamic allocation in PSRAM via ps_malloc if internal RAM is tight.");
                }
                else
                {
                    report.Recommendations.Add($"{prefix} {category} '{item.ObjectFileName}' consumes {item.DramBytes / 1024.0:F1} KB of internal SRAM{symDetail}.\n    Tip: Mark large static tables 'const' or PROGMEM to keep them in Flash.");
                }
            }

            // 3. PSRAM status note
            if (report.HasPsram)
            {
                report.Recommendations.Add("(*) [PSRAM] External SPIRAM driver is enabled in firmware.");
            }
            else
            {
                report.Recommendations.Add("(*) [Standard] Non-PSRAM build. All heap and static buffers reside in internal SRAM.");
            }
        }
    }
}
