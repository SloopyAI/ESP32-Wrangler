using System;
using System.Collections.Generic;
using System.Linq;
using ESP32_Wrangler.Models;

namespace ESP32_Wrangler.Services
{
    /// <summary>
    /// Provides plain-English descriptions and symbol breakdowns for ESP32 / GCC / FreeRTOS
    /// firmware objects and subsystems shown in the Inspect Map tab.
    /// </summary>
    public static class FirmwareObjectCatalog
    {
        // 1. Subsystem Group Explanations (View 0: Standard Overview)
        private static readonly Dictionary<string, string> SubsystemDescriptions = new(StringComparer.OrdinalIgnoreCase)
        {
            ["lvgl"] = "Light and Versatile Graphics Library (LVGL). Open-source UI engine providing widgets, font rendering, styling, layouts, and display buffering.",
            ["lovyangfx"] = "LovyanGFX Display Engine. High-speed LCD/OLED driver handling SPI/parallel DMA transfers, touch controllers, and in-memory sprites.",
            ["tft_espi"] = "Bodmer TFT_eSPI Display Library. Feature-rich Arduino TFT/LCD driver handling SPI display controllers, smooth fonts, touch input, and off-screen sprites.",
            ["app"] = "Your Application Code. Custom project source files, state machines, UI pages, and static buffers compiled from your src/ folder.",
            ["arduino"] = "Arduino Core & HAL. Core framework providing Serial, GPIO, I2C, SPI, timers, String utilities, and hardware abstraction.",
            ["wifi"] = "Espressif WiFi & Radio Stack. 802.11 MAC layer, baseband driver, WPA2/WPA3 supplicant authentication, and RF calibration.",
            ["lwip"] = "Lightweight IP (lwIP) Network Stack. TCP/IP protocol suite handling sockets, IPv4 routing, TCP windows, UDP, DHCP, and DNS.",
            ["runtime"] = "C/C++ Standard Runtime (libc / libstdc++ / libgcc). Compiler runtime for printf formatting, malloc heap management, math, locales, and exceptions.",
            ["crypto"] = "TLS & Cryptography (mbedTLS). Security engine providing SSL/TLS handshakes, HTTPS encryption, AES, SHA, and X.509 certificate verification.",
            ["system"] = "ESP-IDF System & FreeRTOS Kernel. Preemptive multitasking scheduler, queues, mutexes, boot initialization, crash panic handlers, and hardware timers.",
            ["storage"] = "Filesystem & Flash Storage. LittleFS, SPIFFS, FATFS, SD card drivers, and Virtual File System (VFS) wear-leveling layers.",

            // Standard ESP-IDF & Arduino Archive Libraries (View 0 "Lib: ..." rows)
            ["libnvs_flash.a"] = "Non-Volatile Storage (NVS). Flash key-value database used by ESP-IDF and Arduino Preferences to store WiFi credentials, RF calibration, and user settings across reboots.",
            ["libvfs.a"] = "Virtual File System (VFS). Unifies file operations (fopen, read, write) across LittleFS, FATFS, SD cards, and UART under standard POSIX file path mounts.",
            ["libspi_flash.a"] = "SPI Flash Memory Driver. Low-level driver managing raw Flash sector reads/writes, erasing, MMU cache mapping, and partition table lookups.",
            ["libesp_netif.a"] = "ESP Network Interface (ESP-NETIF). Abstraction and glue layer connecting physical network drivers (WiFi, Ethernet) to the lwIP TCP/IP stack.",
            ["libhal.a"] = "ESP-IDF Low-Level Hardware Abstraction Layer. Direct silicon register manipulation for ESP32 peripherals (DMA, SPI, I2C, UART, timers, brownout, and cache).",
            ["libnewlib.a"] = "ESP-IDF Newlib System Locks & Syscalls. Bridges standard C library calls (time, locks, heap, I/O) to FreeRTOS and ESP32 hardware.",
            ["libesp_timer.a"] = "ESP High-Resolution Hardware Timer. 64-bit microsecond alarm service driving periodic and one-shot callbacks in the background.",
            ["libesp_event.a"] = "ESP Event Loop Library. Publish/subscribe event bus used by WiFi, IP, and system drivers to broadcast state changes (e.g. WIFI_EVENT_STA_CONNECTED).",
            ["libbootloader_support.a"] = "Bootloader & Partition Verification. Validates app image headers, SHA-256 checksums, OTA boot data, and flash encryption state.",
            ["libapp_update.a"] = "ESP-IDF OTA App Updater. Writes new firmware images to OTA partitions and switches the active boot partition.",
            ["libUpdate.a"] = "Arduino OTA & Stream Updater. High-level Arduino class (Update) for flashing firmware.bin or LittleFS images over HTTP/WebSockets.",
            ["libHTTPClient.a"] = "Arduino HTTPClient Library. High-level wrapper for sending GET/POST HTTP and HTTPS requests.",
            ["libESPmDNS.a"] = "Arduino mDNS Responder. Resolves .local hostnames (e.g. esp32.local) on the local LAN without a central DNS server.",
            ["libmdns.a"] = "ESP-IDF Multicast DNS (mDNS) Engine. Announces device services and resolves .local network addresses via UDP port 5353.",
            ["libMongoose.a"] = "Mongoose Embedded Web Server. Event-driven HTTP, REST, WebSocket, and MQTT networking engine.",
            ["libWire.a"] = "Arduino Wire (I2C) Library. Two-wire serial bus driver for communicating with I2C sensors, touch controllers, and displays.",
            ["libSPI.a"] = "Arduino SPI Library. High-speed Serial Peripheral Interface bus driver for displays, SD cards, and external peripherals.",
            ["liblog.a"] = "ESP-IDF Logging Library. Formats and outputs timestamped ESP_LOGI / ESP_LOGE diagnostic messages to UART/USB.",
            ["libpthread.a"] = "POSIX Threads (pthreads) Compatibility. Wraps FreeRTOS tasks and mutexes in standard C++ std::thread / pthread APIs.",
            ["libxtensa.a"] = "Xtensa CPU Architecture Core. Low-level CPU register access, interrupt vector helpers, and window-spill assembly routines.",
            ["libxt_hal.a"] = "Xtensa Processor HAL. Cadence/Tensilica processor hardware abstraction for caches, timers, and debug registers.",
            ["libefuse.a"] = "ESP32 eFuse Manager. Reads factory MAC addresses, chip revision, calibration data, and security bits from one-time-programmable eFuses.",
            ["libesp_pm.a"] = "ESP Power Management. Controls dynamic CPU frequency scaling (DFS) and automatic light/deep sleep locks.",
            ["libesp_ringbuf.a"] = "ESP FreeRTOS Ringbuffer. Thread-safe, lock-free circular buffers for passing variable-length binary packets between ISRs and tasks.",
            ["libesp_ipc.a"] = "Inter-Processor Call (IPC). Executes high-priority functions synchronously on the opposite CPU core (Core 0 <-> Core 1).",
            ["libesp_rom.a"] = "ESP32 Mask ROM Veneers. Hooks and jump tables into functions permanently burned into the ESP32 silicon ROM.",
            ["libespcoredump.a"] = "ESP Core Dump Generator. Saves task stacks and CPU registers to Flash or UART when an unrecoverable crash occurs.",
            ["libesp_phy.a"] = "ESP Radio PHY Driver. Controls the 2.4 GHz physical radio modem, analog calibration, and antenna coexistence.",
            ["libsdmmc.a"] = "SD/MMC Protocol Driver. Handles command/response framing and block transfers for SD and eMMC memory cards.",
            ["libSD.a"] = "Arduino SD Card Library. High-level file and directory wrapper for SPI-connected SD card slots.",
            ["libSD_MMC.a"] = "Arduino SD_MMC Library. High-speed 1-bit / 4-bit SDIO bus driver for onboard SD card slots.",
            ["libesp_lcd.a"] = "ESP-IDF LCD Panel Driver. Hardware RGB, I80 parallel, and SPI display controller framework.",
            ["libbt.a"] = "ESP32 Bluetooth & BLE Stack. Bluetooth Low Energy and Classic host/controller protocol stack.",
            ["libbtdm_app.a"] = "Bluetooth Dual-Mode Baseband. Low-level RF link controller for Bluetooth and BLE.",
            ["libbtbb.a"] = "Bluetooth Baseband PHY. Physical layer radio timing and modulation for Bluetooth.",
            ["libjson.a"] = "ESP-IDF cJSON Library. Lightweight C JSON parser and serializer built into the ESP-IDF SDK.",
            ["libcore.a"] = "ESP32 Core System Support. Low-level interrupt allocation, CPU core helpers, and system glue.",
            ["libcxx.a"] = "ESP-IDF C++ Runtime Glue. Thread-safe static initialization guards and C++ exception hooks for FreeRTOS.",
            ["libesp_common.a"] = "ESP-IDF Common Utilities. Error-code lookup tables (esp_err_to_name) and shared SDK definitions.",
            ["libesp_diagnostics.a"] = "ESP Diagnostics & Telemetry. Crash metrics, backtrace collectors, and RTC diagnostic storage.",
            ["libesp_eth.a"] = "ESP Ethernet Driver. Wired Ethernet MAC and PHY transceiver driver layer.",
            ["libmesh.a"] = "ESP-WIFI-MESH Stack. Self-organizing multi-hop WiFi mesh networking protocol layer.",
            ["libprotobuf-c.a"] = "Protocol Buffers (protobuf-c). Compact binary data serialization engine used by ESP provisioning.",
            ["libprotocomm.a"] = "ESP Protocol Communication. Secure transport layer for device provisioning over BLE or SoftAP.",
            ["libtcpip_adapter.a"] = "TCP/IP Adapter Layer. Legacy network interface compatibility wrapper over ESP-NETIF.",
            ["libAdafruit NeoPixel.a"] = "Adafruit NeoPixel Library. Driver for WS2812 / SK6812 addressable RGB LEDs using ESP32 RMT hardware."
        };

        // 2. Specific Object File Stem Explanations (Normalized without .o / .c.obj / lib_a-)
        private static readonly Dictionary<string, string> ObjectDescriptions = new(StringComparer.OrdinalIgnoreCase)
        {
            // GCC Standard C++ Runtime (libstdc++.a / libgcc.a)
            ["wlocale-inst"] = "C++ Wide-Character Locales (libstdc++). Wide-string (wchar_t) stream formatting, number punctuation, and collations. Pulled in by <sstream>, <iomanip>, or C++ string conversions.",
            ["locale-inst"] = "C++ Standard Locales (libstdc++). Standard 8-bit char locale facets for formatting numbers, dates, and text in C++ streams (std::locale).",
            ["ios_init"] = "C++ I/O Streams Init (libstdc++). Initializes standard C++ stream buffers (std::cin, std::cout, std::cerr) at startup.",
            ["eh_personality"] = "C++ Exception Unwinder (libstdc++). DWARF stack unwinding engine for try/catch/throw exception handling.",
            ["eh_alloc"] = "C++ Exception Allocator (libstdc++). Emergency fallback buffer and heap allocator for in-flight C++ exceptions.",
            ["eh_globals"] = "C++ Exception State (libstdc++). Thread-local storage tracking active C++ exceptions.",
            ["del_op"] = "C++ Operator delete (libstdc++). Standard deallocation wrapper calling free().",
            ["new_op"] = "C++ Operator new (libstdc++). Standard dynamic object allocation wrapper calling malloc().",
            ["atomicity"] = "C++ Atomic Primitives (libstdc++). Atomic reference-counting helpers used by std::shared_ptr and basic_string.",

            // Newlib Standard C Library (libc.a / libm.a)
            ["svfprintf"] = "Newlib Printf Engine (libc). Core string formatter powering printf(), snprintf(), and sprintf(). Large Flash footprint due to float and format specifier parsing.",
            ["vfprintf"] = "Newlib Stream Printf Engine (libc). Core file/stream formatting engine for fprintf() and vprintf().",
            ["svfiprintf"] = "Newlib Integer Printf Engine (libc). Integer-only string formatter used by printf/sprintf variants.",
            ["vfiprintf"] = "Newlib Integer Stream Printf (libc). Integer-only stream formatter.",
            ["svfscanf"] = "Newlib Scanf Engine (libc). Core string parsing engine powering sscanf() and fscanf().",
            ["sscanf"] = "Newlib String Scanner (libc). Parses formatted text strings into variables.",
            ["sprintf"] = "Newlib String Formatter (libc). Formats variables into character arrays.",
            ["snprintf"] = "Newlib Safe String Formatter (libc). Length-bounded string formatter.",
            ["mallocr"] = "Newlib Reentrant Heap Allocator (libc). Standard C dynamic memory manager (malloc / free / realloc).",
            ["freer"] = "Newlib Heap Deallocator (libc). Releases dynamically allocated memory blocks back to the heap.",
            ["dtoa"] = "Double-to-ASCII Converter (libc). High-precision floating-point to text conversion used by printf(%f) and JSON serializers.",
            ["strtod"] = "String-to-Double Parser (libc). Converts text strings into floating-point numbers.",
            ["strtol"] = "String-to-Long Parser (libc). Converts text strings into 32-bit integers.",
            ["strtoull"] = "String-to-UInt64 Parser (libc). Converts text strings into 64-bit unsigned integers.",
            ["strftime"] = "Date & Time Formatter (libc). Formats time structs (struct tm) into human-readable date/time strings.",
            ["lcltime_r"] = "Local Time Converter (libc). Thread-safe conversion of Unix timestamps into local date/time components (localtime_r).",
            ["tzset_r"] = "Timezone Parser (libc). Parses POSIX timezone rules and daylight saving offsets.",
            ["makebuf"] = "Newlib Stream Buffer Allocator (libc). Allocates internal I/O buffers for FILE* streams.",
            ["setenv_r"] = "Environment Variable Manager (libc). Stores and updates environment strings (such as TZ for timezones).",

            // FreeRTOS Kernel (libfreertos.a)
            ["tasks"] = "FreeRTOS Task Scheduler. Core RTOS kernel managing task switching, priority queues, tick interrupts, and task states.",
            ["queue"] = "FreeRTOS Queues & Mutexes. Inter-task message queues, binary semaphores, counting semaphores, and mutex locks.",
            ["timers"] = "FreeRTOS Software Timers. Background RTOS daemon task that fires periodic and one-shot timer callbacks.",
            ["event_groups"] = "FreeRTOS Event Groups. Multi-bit synchronization flags allowing tasks to wait on combinations of events.",
            ["stream_buffer"] = "FreeRTOS Stream & Message Buffers. Lock-free single-producer/single-consumer byte streams between ISRs and tasks.",
            ["port"] = "FreeRTOS CPU Port Layer. Architecture-specific context switch, interrupt stack frame, and hardware tick timer setup.",

            // WiFi, Radio & lwIP Networking
            ["wpa_supplicant"] = "WiFi WPA Supplicant. Handles WPA2/WPA3 4-way handshakes, session key negotiation, and station authentication.",
            ["phy_init"] = "ESP32 RF & Radio Calibration. Calibrates the 2.4 GHz radio transceiver, PLL synthesizer, and TX power limits at boot.",
            ["tcp_in"] = "lwIP TCP Receiver. Processes incoming TCP packets, sequence numbers, ACKs, and out-of-order reassembly.",
            ["tcp_out"] = "lwIP TCP Transmitter. Segments outgoing TCP data, manages congestion windows, and queues retransmission timers.",
            ["tcp"] = "lwIP TCP State Machine. Manages TCP connection lifecycles (SYN, ESTABLISHED, FIN, TIME_WAIT) and timers.",
            ["udp"] = "lwIP UDP Engine. Connectionless datagram packet transmission and port demultiplexing.",
            ["ip4"] = "lwIP IPv4 Router. IPv4 header validation, checksum verification, and packet forwarding.",
            ["ip4_frag"] = "lwIP IPv4 Fragmentation. Splits and reassembles large IP packets exceeding the network MTU (1500 bytes).",
            ["dhcp"] = "lwIP DHCP Client. Automatically negotiates IP address, subnet mask, gateway, and DNS server from your router.",
            ["dns"] = "lwIP DNS Resolver. Resolves domain hostnames into IP addresses via UDP port 53.",
            ["sockets"] = "lwIP BSD Sockets API. Standard POSIX socket interface (connect, send, recv, select, close) on top of lwIP.",
            ["pbuf"] = "lwIP Packet Buffers. Zero-copy chained memory buffers holding raw network frames in RAM.",

            // ESP-IDF Hardware & System Core
            ["panic"] = "ESP-IDF Crash & Panic Handler. Captures CPU registers, prints Guru Meditation Error backtraces, and handles watchdog resets.",
            ["cpu_start"] = "ESP-IDF Boot Startup. Configures MMU flash cache, initializes PSRAM, boots the second CPU core, and starts FreeRTOS.",
            ["spiram"] = "ESP-IDF PSRAM Driver. Initializes external SPI RAM, runs memory integrity tests, and maps PSRAM into the heap.",
            ["opiram_psram"] = "ESP32-S3 Octal PSRAM Driver. Configures high-speed 8-line Octal SPI (OPI) external PSRAM chips.",
            ["esp_timer"] = "ESP-IDF High-Resolution Timer. 64-bit microsecond hardware timer service used for system timekeeping and callbacks.",
            ["heap_caps"] = "ESP-IDF Capabilities Heap Manager. Routes memory allocations across internal DRAM, IRAM, DMA-capable RAM, and PSRAM.",
            ["multi_heap"] = "ESP-IDF Multi-Heap Allocator. Low-level block allocator managing fragmentation across disparate physical RAM regions.",
            ["spi_flash_chip_generic"] = "SPI Flash Controller Driver. Executes raw read, write, and sector-erase commands on the external program Flash chip.",
            ["uart"] = "ESP-IDF UART Driver. Hardware serial controller, FIFO interrupt handler, and baud rate generator.",
            ["gpio"] = "ESP-IDF GPIO Matrix Driver. Configures pin pull-ups, drive strength, interrupt triggers, and peripheral signal routing.",

            // Arduino Core & Common Libraries
            ["HardwareSerial"] = "Arduino HardwareSerial. C++ wrapper around ESP32 UART controllers powering Serial.begin(), print(), and read().",
            ["esp32-hal-misc"] = "Arduino Core Utilities. Implements millis(), micros(), delay(), yield(), and chip temperature/reset helpers.",
            ["esp32-hal-psram"] = "Arduino PSRAM Wrapper. Provides ps_malloc(), ps_calloc(), and ESP.getPsramSize() to Arduino sketches.",
            ["WString"] = "Arduino String Class. Dynamic heap-allocated string object (String) with concatenation and search methods.",
            ["Updater"] = "Arduino OTA & Flash Updater. Streams new firmware binaries or LittleFS images directly into inactive Flash partitions.",
            ["esp_crt_bundle"] = "Mozilla Root CA Certificate Bundle. Compressed store of trusted root SSL certificates for HTTPS verification.",
            ["mongoose"] = "Mongoose Embedded Networking Engine. Event-driven HTTP, WebSocket, and MQTT server/client library."
        };

        /// <summary>
        /// Builds a rich, multi-line tooltip for any row in the Inspect Map DataGrid.
        /// </summary>
        public static string GetTooltip(MapObjectItem item)
        {
            if (item == null) return "";

            string objName = item.ObjectFileName?.Trim() ?? "";
            string archName = item.ArchiveName?.Trim() ?? "";
            string subGroup = item.SubGroup?.Trim() ?? "";

            // Case 1: View 0 (Subsystem Group Row where SubGroup is "X files" and ArchiveName holds CategoryKey)
            if (subGroup.EndsWith(" file", StringComparison.OrdinalIgnoreCase) ||
                subGroup.EndsWith(" files", StringComparison.OrdinalIgnoreCase))
            {
                if (SubsystemDescriptions.TryGetValue(archName, out var subDesc))
                {
                    return $"{objName}\n{WrapText(subDesc, 55)}";
                }
                return $"{objName}\nExternal library or component archive ({subGroup}).";
            }

            // Case 2: Individual Object File
            string stem = NormalizeStem(objName);
            string? explanation = null;

            // 2a. Exact stem lookup (or without Newlib's "lib_a-" prefix)
            if (ObjectDescriptions.TryGetValue(stem, out var exactDesc))
            {
                explanation = exactDesc;
            }
            else if (stem.StartsWith("lib_a-", StringComparison.OrdinalIgnoreCase))
            {
                string unprefixed = stem.Substring(6);
                if (ObjectDescriptions.TryGetValue(unprefixed, out var libaDesc))
                {
                    explanation = libaDesc;
                }
            }

            // 2b. Prefix & Archive fallback rules if no exact match
            if (string.IsNullOrEmpty(explanation))
            {
                explanation = GetFallbackExplanation(stem, objName, archName, subGroup);
            }

            return WrapText(explanation, 55);
        }

        private static string WrapText(string text, int maxLineLength)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length <= maxLineLength)
                return text;

            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var lines = new List<string>();
            var currentLine = "";

            foreach (var word in words)
            {
                if (currentLine.Length == 0)
                {
                    currentLine = word;
                }
                else if (currentLine.Length + 1 + word.Length <= maxLineLength)
                {
                    currentLine += " " + word;
                }
                else
                {
                    lines.Add(currentLine);
                    currentLine = word;
                }
            }

            if (currentLine.Length > 0)
                lines.Add(currentLine);

            return string.Join("\n", lines);
        }

        private static string NormalizeStem(string fileName)
        {
            string s = fileName.Trim();

            string[] extensions = { ".cpp.obj", ".c.obj", ".S.obj", ".s.obj", ".cpp.o", ".c.o", ".S.o", ".s.o", ".obj", ".o" };
            foreach (var ext in extensions)
            {
                if (s.EndsWith(ext, StringComparison.OrdinalIgnoreCase) && s.Length > ext.Length)
                {
                    return s.Substring(0, s.Length - ext.Length);
                }
            }

            return s;
        }

        private static string GetFallbackExplanation(string stem, string objName, string archName, string subGroup)
        {
            string lowerStem = stem.ToLowerInvariant();
            string lowerArch = archName.ToLowerInvariant();

            if (subGroup == "App Source" || string.IsNullOrEmpty(archName))
            {
                return $"Your Application Source File ({objName}). Compiled directly from your project's src/ folder.";
            }

            if (SubsystemDescriptions.TryGetValue(archName, out var archDesc))
            {
                return $"{objName} — {archDesc}";
            }

            if (lowerArch.Contains("lvgl"))
            {
                if (lowerStem.StartsWith("lv_font_"))
                    return $"LVGL Bitmap Font ({stem}). Pre-rendered glyph bitmaps and kerning tables stored in Flash (.rodata).";
                if (lowerStem.StartsWith("lv_draw"))
                    return $"LVGL Rendering Pipeline ({objName}). Software rasterizer for blending rectangles, arcs, lines, gradients, and images.";
                return $"LVGL Graphics Component ({subGroup}). Part of the Light and Versatile Graphics Library (liblvgl.a).";
            }

            if (lowerArch.Contains("lovyangfx") || lowerStem.StartsWith("lgfx"))
            {
                return $"LovyanGFX Display Driver ({objName}). Handles display bus communication, color conversion, font rendering, or sprites.";
            }

            if (lowerArch.Contains("tft_espi") || lowerStem.Contains("tft_espi"))
            {
                return $"Bodmer TFT_eSPI Display Driver ({objName}). Handles TFT SPI bus transfers, anti-aliased fonts, touch input, or sprites.";
            }

            if (lowerStem.StartsWith("esp32-hal-"))
            {
                string peripheral = lowerStem.Replace("esp32-hal-", "").ToUpperInvariant();
                return $"Arduino ESP32 Hardware Abstraction Layer ({peripheral}). Low-level C driver bridging Arduino APIs to ESP-IDF hardware registers.";
            }

            if (lowerStem.StartsWith("unwind-") || lowerStem.StartsWith("eh_"))
            {
                return $"C++ Exception Unwinding Runtime ({archName}). Stack frame unwinding tables and handlers for C++ exceptions.";
            }

            if (lowerArch.Contains("mbedtls") || lowerArch.Contains("mbedcrypto") || lowerArch.Contains("mbedx509"))
            {
                return $"mbedTLS Cryptography & SSL ({objName}). Implements encryption ciphers, hashing, or TLS certificate validation.";
            }

            if (lowerArch.Contains("net80211") || lowerArch.Contains("libpp"))
            {
                return $"Espressif Proprietary WiFi MAC ({archName}). Closed-source 802.11 wireless frame processor and hardware packet scheduler.";
            }

            if (lowerArch.Contains("wpa_supplicant"))
            {
                return $"WiFi Security & Authentication ({objName}). Part of the WPA2/WPA3 enterprise and personal security handshake engine.";
            }

            if (lowerArch.Contains("lwip"))
            {
                return $"lwIP TCP/IP Networking ({objName}). Core network protocol module from the Lightweight IP stack.";
            }

            if (lowerArch.Contains("freertos"))
            {
                return $"FreeRTOS Kernel Module ({objName}). Real-time operating system primitive for multitasking and synchronization.";
            }

            if (lowerArch.Contains("libc.") || lowerArch.Contains("libm."))
            {
                return $"Standard C / Math Runtime ({archName}). Embedded Newlib function implementation.";
            }

            if (lowerArch.Contains("libstdc++"))
            {
                return $"GNU Standard C++ Library ({objName}). C++ language runtime and STL support module.";
            }

            if (lowerArch.Contains("littlefs"))
            {
                return $"LittleFS Flash Filesystem ({objName}). Power-fail resilient wear-leveling filesystem for SPI Flash.";
            }

            return $"Library Object '{objName}' from archive '{archName}'.";
        }
    }
}
