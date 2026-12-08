# ESP32 Wrangler

**ESP32 Wrangler** is a Windows desktop **companion app for PlatformIO** designed to streamline and organise ESP32 development, wireless file management, firmware bundling, media conversion, font analysis/creation, and over-the-air (OTA) code updating.

> **Important Requirement:** ESP32 Wrangler is a **companion tool for PlatformIO**. If you want to use it to
> **clean, compile, or flash** an ESP32 chip, you must already have **VS Code** and **PlatformIO** installed on your
> system.

---

## Table of Contents

- [Installation & Requirements](#installation--requirements)
- [1. Connecting ESP32 to Wrangler](#1-connecting-esp32-to-wrangler)
- [2. Gallery](#2-gallery)
- [3. LittleFS / SD Card](#3-littlefs--sd-card)
  - [Image Processor](#image-processor)
  - [Video Processor](#video-processor)
  - [Audio Processor](#audio-processor)
  - [C++ Header Export](#c-header-export)
- [4. Bundle Builder](#4-bundle-builder)
- [5. Auto Patch](#5-auto-patch)
- [6. Font Tools](#6-font-tools)
  - [Analyze Font](#analyze-font)
  - [Create Font](#create-font)
- [7. Partitions](#7-partitions)
- [8. Inspect Map](#8-inspect-map)
- [9. OTA Console](#9-ota-console)
- [10. Security](#10-security)

---

## Installation & Requirements

- **OS:** Windows 10 / 11 (64-bit)
- **Required for Building / Flashing:** **VS Code** + **PlatformIO** (already installed and working)
- **Installer:** Download `ESP32_Wrangler_Setup_v1.0.0.exe` from the **Releases** page and run the
  setup wizard. (The dowwnload filesize is quite large as it contains dotNet redistributible and some project demo video mp4 files).

---

## 1. Connecting Wrangler to an ESP32

> **First-Time Flashing:** For your very first Wrangler-compatible flash on a board, you **must connect and flash over
> USB** (tick **Use USB for flashing**). Once Wrangler's OTA-enabled firmware is on the board, you can connect and
> flash wirelessly over Wi-Fi.

The **Auto Patch** tab inserts snippets of code into your ESP32 project source so it can be compiled to make it Wrangler compatible. Once it compiles it can be flashed and  auto-discovered on your local network using **mDNS** initernally. (If you dont want to auto patch one of your own projects, you could usb flash one of the bridgeToOTA bundle firmwares from the gallery tab)

- **Single Board Online:** If Wrangler App. finds only **one** Wrangler-enabled ESP32 on the network, it
  **automatically connects** to that board.
- **Multiple Boards Online:** If it finds **more than one**, it lists all discovered IP addresses in the connection
  dropdown box and waits for you to select which board to communicate with.

---

## 2. Gallery

The **Gallery** tab is a project hub and showcase for your ESP32 projects. It allows you to quickly find a project and then inspect documentation, extract source code, or flash the firmware and/or the littleFS data files.

<img src="Docs/Gallery.jpg" alt="ESP32 Wrangler Main Window" width="50%" />

### What you can do here:
- **Browse Projects & Bundles:** View saved PlatformIO projects and firmware bundles with thumbnails/videos and descriptions.
- **To See project managment options:** Right click on the image/video region of the panel to see context menu, then select either extract source code, view documentation md file, open bundle as a zip file, or delete the project
- **To See Programming options:** Left click on the Deploy Project button, this offers 3 options, flash the firmware, flash the data files to LittleFS or do both actions.

**Note:** if you are programming a board with firmware for the first time, you must connect via usb (tick the "use USB for flashing" checkbox)
Once the OTA enabled firmware in the board, then you can use either wireless or USB connection.

### Included Demo Projects
The current release build comes with several quite "meaty" demo projects pre-bundled in the Gallery. Most of them will run with just an **ESP32-S3** and an **ILI9341** display:

| Project     | Notes |
| --- | --- |
| **Boids_demo** | |
| **BridgeToOTA S3** | |
| **BridgeToOTA_Non_S3** | |
| **Clock++** | |
| **ESP32_Fruity_Chess S3** | |
| **Font Testing** | |
| **Huge Game of Life** | |
| **LVGL_Tutorial S3** | |
| **Mini_widgets** | |
| **OpenWeatherApp** | |
| **PhoteFrame_Waveshare 35** &nbsp;&nbsp;&nbsp;&nbsp;| *Requires a Waveshare 3.5" display* |
| **QuizDemo** | |
| **S3_Pinouts** | *Not a project, just where I store a pinout diagram for easy finding* |
| **Sandfall Demo** | |
| **SlidingBlockPuzzle** | |
| **Video_player_CYD** | *Requires an ESP32-DOWD CPU* |
| **Wordle** | |

---

## 3. LittleFS / SD Card

The **LittleFS / SD Card** tab is a dual-pane file manager for transferring files between your PC and your ESP32's
**LittleFS** flash partition or **SD Card** over Wi-Fi/USB.

<img src="Docs/LittleFS.jpg" alt="ESP32 LittleFS/SD Card Window" width="50%" />

### What you can do here:
- **Dual-Pane File Management:** Browse local PC folders on one side and the ESP32's LittleFS or SD Card on the
  other.
- **Upload / Download / Delete / Rename:** Drag and drop files or use toolbar actions to manage files on the board.
- **Board Asset Viewer:** Preview images and assets stored directly on the ESP32.
- **Smart Media Drop Processors:** Dragging media files onto the ESP32 pane automatically opens the appropriate
  converter so assets are optimized for microcontroller flash/RAM before uploading:

#### Image Processor
<img src="Docs/ImageProc.jpg" alt="Image Processor Window" width="50%" />

- Resize, crop, and convert PNG/JPG/BMP images into ESP32-friendly formats (e.g., RGB565, compressed assets) before uploading. This is fairly flexible, e.g. you can drag and drop an image from a webpage straight to the ESP32.

#### Video Processor
<img src="Docs/VideoProc.jpg" alt="Video Processor Window" width="50%" />

- An ESP32 cannot realistically decode and display a full MP4 video file, so this tool uses `ffmpeg` to trim, resize, adjust frame rate, and transcode video clips (such as MP4s) down into a simpler, lightweight **AVI** format that an ESP32 can handle.

#### Audio Processor
<img src="Docs/Audio.jpg" alt="Audio Processor Window" width="50%" />

- Transcode between audio formats and resample audio files (such as WAV and MP3) for ESP32 I2S/DAC playback.

#### C++ Header Export
![Export C++ Header](docs/images/sub_export_cpp_header.png)
- **Convert File to C++ Header:** Right-click any file to convert it into a **C++ header (`progmem` / `uint8_t[]`)**
  for embedding directly in firmware (with a 2 MB safety limit and overwrite prompt).
- **Convert Image to C++ Header:** Right-click an **image file** to convert the image directly into a C++ image
  header for display in firmware.

---

## 4. Bundle Builder

The **Bundle Builder** tab lets you package a complete ESP32 release into a single portable `.zip` bundle containing
compiled firmware, LittleFS assets, partition tables, project documentation notes and any other arbitrary files the user wants to save.

### What you can do here:
- **Browse Project:** Click **Browse Project** and select your PlatformIO project folder (the folder where
  `platformio.ini` lives).
- **Add Project Media (Optional):** Drag and drop an image or video illustrating your specific project.
- **Include Extra Files (Optional):** Attach any extra user-selected files you want included in the bundle (for example, datasheets, wiring diagrams, etc).

- **Add AI Project Description (Optional):** Optionally include an externally AI-generated project description.
  While Wrangler can automatically extract many technical details on its own (best suited for LovyanGFX projects), it relies on an external AI tool for a full written explanation of what the project does. Wrangler makes this workflow quick and easy: it copies a project-specific prompt straight to your clipboard so you can paste it into an external AI tool (such as OpenCode). The prompt also tells the AI tool the exact file path to write its output to, allowing Wrangler to automatically pick it up and append it to your project's auto generatred notes. Once the AI tool finishes writing the file, just switch back to Wrangler and click **OK** to complete the bundle `.zip` with full documentation, including the AI write-up.
  You can also easily customize the AI prompt template if you want to tweak what Wrangler copies to the
  clipboard.

### What Bundle Builder Packages Automatically:
You don't need to hunt down build outputs manually — Bundle Builder automatically finds and packages them into a
single `.zip` bundle:
- **Compiled Binaries:** `firmware.bin` and `partitions.bin`.
- **Source & Data:** Your project source code and `data` folder (LittleFS assets).
- **Bundle Documentation:** The notes.md file that Wrangler builds for you.
- **User Selected Files:** Optional: Any user selected files e.g. datasheets you may want to save for easy finding in future.

---

## 5. Auto Patch

The **Auto Patch** tab automatically injects several small code snippets into your existing PlatformIO C++ project so your firmware is Wrangler compatible. E.g. it supports wireless file transfer, OTA console logging, and crash reporting.

<img src="Docs/AutoPatch.jpg" alt="Auto Patch Tab" width="50%" />

### 1. Analyze Project Compatibility
- Scan an existing PlatformIO project to check whether it already has ESP32 Wrangler's OTA, file server, console,
  and crash-reporting hooks, and see exactly which code blocks are missing.

### 2. Patch Missing Code To Enable Wrangler Comms
- Automatically inject the missing Wrangler support into your project source code:
  - **LittleFS & Wi-Fi Initialization:** Adds LittleFS init and Wi-Fi setup (`wifi_credentials.h`).
  - **Mongoose HTTP Server:** Copies `mongoose.c` and `mongoose.h` into your project to provide the embedded web
    server functions.
  - **LFS File Server (`lfsFileServer.h`):** Enables wireless LittleFS / SD Card file transfers.
  - **OTA Network Console (`netConsole.h`):** Streams Serial Prints over Wi-Fi to the **OTA Console** tab.
  - **Crash Reporter (`crashReporter.h`):** Captures ESP32 panic/backtrace dumps for decoding.

- **Note:**
	Before doing this auto patch make a backup of the source code, as this patching may fail, depending on how non standard your main.cpp  setup() and loop() are. 

	Once your source code has been patched then you can build it and do the initial flashing using the usb mode on the consoleOTA tab.
	
---

## 6. Font Tools

There are 3 different main Font standards for ESP32 work. (LVGL `.bin` / `.c`, Adafruit GFX `.h`, or VLW font files `.vlw` / `.h`). Previously to generate new font files you have to go to 2 different websites, or download 500 Megs Processing IDE. Wrangler pulls all those different standards into one tool and is more convenient to use.  In addition it allows the user to drag any existing .vlw, .bin, .h .c font file into the analyse tab and see what characters are in the font and a rendered version of the font from the file itself.

In addition Wrangler font tools also gives an optional main.cpp sample code to show you how to use the font variant you just created.  There are actually 10 different samples it can provide.

**VLW binary file for saving in LFS,  vlm header file for compiling into code.**

**Adafruit GFX font header for compiling.**

**LVGL binary bin file for saving in LFS, lvgl header file for compiling into code**

That's 5 variants and there is a simple string print example and a more complex unicode codepoint iterator example, giving 10 font sample snippets in total.


The **Font Tools** tab provides two sub-tabs for inspecting existing embedded fonts and generating new ones for
**LVGL**, **Adafruit GFX**, and **VLW**

### Analyze Font
- **Inspect Existing Fonts:** Load LVGL `.bin` / `.c`, Adafruit GFX `.h`, or `.vlw` font files.
- **Glyph & Metrics Preview:** View character coverage, bounding boxes, BPP (bits per pixel), and memory footprint.
- **Export:** Convert or export analyzed font data to C++ headers.

### Create Font
<img src="Docs/CreateFont.jpg" alt="Create Font Tab" width="50%" />

- **Generate from TTF/OTF:** Pick any TrueType/OpenType font.
- **Custom Glyph & Range Selection:** Choose exact Unicode ranges, ASCII sets, or specific icon glyphs to tailor the font set to exactly what you need, so keeping the flash usage small.
- **Multi-Format Output:** Generate **LVGL** (`.bin` / `.c`), **Adafruit GFX** (`.h`), or **VLW** (`.vlw`) fonts
  with live preview.

---

## 7. Partitions

PlatformIO has a large number of partition definition files, which are hard to remember all the details
The is tab has a drop down that lists them all that are suitble for the connected board. It allows you to see what partition is in use and a selection of other ones you could use. It shows a visual map so the layout is easy to understand

The **Partitions** tab lets you view, inspect, and customize your ESP32 flash partition layout.

<img src="Docs/Partitions.jpg" alt="Partitions Tab" width="50%" />

### What you can do here:
- **Read Partition Table:** Inspect flash offsets, sizes, and partition types (`app0`, `app1`, `spiffs`/`littlefs`,
  `nvs`, `coredump`, etc.).
- **Custom Partition Editor:** Adjust partition sizes (e.g., expanding LittleFS storage or app slots) via the
  **Custom Partition Dialog**.
- **Write partition CSV:** This allows you to write your selected partition layout to the PlatformIO.ini file.

---

## 8. Inspect Map

The **Inspect Map** tab parses your PlatformIO linker `.map` file to show exactly what is consuming flash and RAM in your compiled firmware. There is a dropdown menu to allow you to select how you want it to present the data, E.g. you can ask to show top 20 Flash hogs, or top 20 Ram hogs.

<img src="Docs/InspectMap.jpg" alt="Inspect Map Tab" width="50%" />

### What you can do here:
- **Memory Breakdown:** See flash (`.text`, `.rodata`) and RAM (`.data`, `.bss`) usage by section.
- **Object & Symbol Catalog:** Sort and filter by `.o` object files, libraries, and individual symbols to hunt down
  code bloat.

---

## 9. OTA Console

The **OTA Console** tab gives you a live wireless debug terminal and crash backtrace decoder without needing a USB
cable plugged in.

<img src="Docs/ConsoleOta.jpg" alt="Inspect Map Tab" width="50%" />

### What you can do here:
- **Live Wireless Logs (`netConsole.h`):** Including `netConsole.h` in any `.cpp` file hooks standard
  `Serial.print` calls so they still output to USB Serial **and** are mirrored wirelessly to the OTA Console
  terminal. *(Note: the OTA Console is receive-only — typing commands in the console to send back to the ESP32 is
  not currently implemented.)*
- **Crash Decoder:** Automatically or manually decode ESP32 panic backtraces (`xtensa-esp32s3-elf-addr2line`)
  against your `.elf` file to pinpoint the exact source file and line number of a crash.

---

## 10. Security

The **Security** tab is **hidden by default** and only appears if you set a master password in your ESP32 firmware
code. See **`const char* master_password = "";`** in main.cpp


### What it does:
- **Password Protection:** When a master password is enabled on the ESP32, ESP32 Wrangler requires you to enter the matching password on the security tab before it will allow **LittleFS / SD Card browsing** or **firmware updating**.
