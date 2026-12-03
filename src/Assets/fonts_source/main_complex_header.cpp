#include <Arduino.h>
#include <vector>
#include <WiFi.h>
#include "wifi_credentials.h"
#include "DisplayBridge.h"
#include "lfsFileServer.h"
#include "__HEADER_FILENAME__"

LGFX_S3_ILI9341 lcd;

// Required by lfsFileServer
const char* master_password = "";

// Converts any 16-bit / 32-bit Unicode codepoint into a valid multi-byte UTF-8 String
String unicodeToUtf8(uint32_t uni) {
    if (uni < 0x80) {
        char b[2] = { (char)uni, 0 };
        return String(b);
    } else if (uni < 0x800) {
        char b[3] = {
            (char)(0xC0 | ((uni >> 6) & 0x1F)),
            (char)(0x80 | (uni & 0x3F)),
            0
        };
        return String(b);
    } else if (uni < 0x10000) {
        char b[4] = {
            (char)(0xE0 | ((uni >> 12) & 0x0F)),
            (char)(0x80 | ((uni >> 6) & 0x3F)),
            (char)(0x80 | (uni & 0x3F)),
            0
        };
        return String(b);
    } else {
        char b[5] = {
            (char)(0xF0 | ((uni >> 18) & 0x07)),
            (char)(0x80 | ((uni >> 12) & 0x3F)),
            (char)(0x80 | ((uni >> 6) & 0x3F)),
            (char)(0x80 | (uni & 0x3F)),
            0
        };
        return String(b);
    }
}

// Reads 32-bit Big-Endian integer from in-memory array byte buffer
uint32_t readBigEndianInt32FromBuffer(const uint8_t* data, size_t offset) {
    return ((uint32_t)data[offset] << 24) |
           ((uint32_t)data[offset + 1] << 16) |
           ((uint32_t)data[offset + 2] << 8) |
           (uint32_t)data[offset + 3];
}

// Extract exact list of Unicode codepoints stored in the in-memory .vlw header array
std::vector<uint32_t> extractVlwUnicodesFromMemory(const uint8_t* fontArray, size_t fontArraySize) {
    std::vector<uint32_t> unicodes;
    if (!fontArray || fontArraySize < 24) return unicodes;

    // Read 24-byte global header
    uint32_t gCount = readBigEndianInt32FromBuffer(fontArray, 0);

    unicodes.reserve(gCount);

    // Read per-glyph metadata (28 bytes per glyph starting at offset 24)
    size_t offset = 24;
    for (uint32_t i = 0; i < gCount; i++) {
        if (offset + 28 > fontArraySize) break;
        uint32_t uni = readBigEndianInt32FromBuffer(fontArray, offset);
        unicodes.push_back(uni);
        offset += 28;
    }

    return unicodes;
}

void runFontTest() {
    lcd.setRotation(0);
    lcd.fillScreen(TFT_BLACK);

    int screenW = lcd.width();
    int screenH = lcd.height();

    // Reserve top banner area for benchmark timing stats
    const int bannerHeight = 16;

    // Extract exact list of Unicodes packaged in the header array
    std::vector<uint32_t> fontUnicodes = extractVlwUnicodesFromMemory(__ARRAY_NAME__, __SIZE_VAR__);

    // Start benchmark timer (measures PROGMEM header parse + screen render)
    uint32_t tStart = micros();

    // Load VLW font directly from PROGMEM header array
    bool loaded = lcd.loadFont(__ARRAY_NAME__);
    uint32_t tLoad = micros();

    if (!loaded || fontUnicodes.empty()) {
        // Display clear error alert on screen if font array fails to parse
        lcd.setFont(&fonts::Font0);
        lcd.setTextColor(TFT_RED, TFT_BLACK);
        lcd.setTextSize(1);
        lcd.setCursor(5, 5);
        lcd.println("ERROR: Could not load header font");
        lcd.setTextColor(TFT_WHITE, TFT_BLACK);
        lcd.setCursor(5, 25);
        lcd.println("Check __HEADER_FILENAME__ content.");
        Serial.println("[ERROR] Failed to load font array from __HEADER_FILENAME__!");
        return;
    }

    lcd.setTextColor(TFT_WHITE, TFT_BLACK);
    int fontH = lcd.fontHeight() + 2;
    if (fontH < 8) fontH = 16;

    int cursorX = 2;
    int cursorY = bannerHeight + 2;
    int renderedChars = 0;

    // Lock SPI bus for maximum hardware rendering speed
    lcd.startWrite();

    // Render characters stored in the font file until screen is full or codepoints run out
    for (uint32_t uni : fontUnicodes) {
        // Exclude control codes & spaces (handled dynamically by driver)
        if (uni < 32 || uni == 127) continue;

        String charStr = unicodeToUtf8(uni);
        int charW = lcd.textWidth(charStr);
        if (charW <= 0) continue;

        // Wrap to next row if exceeding right screen margin
        if (cursorX + charW > screenW - 2) {
            cursorX = 2;
            cursorY += fontH;
        }

        // Stop rendering if vertical display height is exceeded
        if (cursorY + fontH > screenH) break;

        lcd.drawString(charStr, cursorX, cursorY);
        cursorX += charW + 2;
        renderedChars++;
    }

    lcd.endWrite();

    uint32_t tEnd = micros();
    uint32_t totalUs = tEnd - tStart;
    float totalMs = totalUs / 1000.0f;
    float loadMs = (tLoad - tStart) / 1000.0f;

    // Unload VLW font to switch back to system font for top banner
    lcd.unloadFont();

    // Draw top red benchmark banner across full dynamic screen width
    lcd.fillRect(0, 0, screenW, bannerHeight, TFT_BLACK);
    lcd.setFont(&fonts::Font0);
    lcd.setTextColor(TFT_RED, TFT_BLACK);
    lcd.setTextSize(1);
    lcd.setCursor(2, 4);
    lcd.printf("Time: %.1fms (Load: %.1fms) Chars: %d/%d", totalMs, loadMs, renderedChars, (int)fontUnicodes.size());

    Serial.printf("[VLW BENCHMARK] Total: %.2f ms | Load: %.2f ms | Rendered: %d of %d chars\n", totalMs, loadMs, renderedChars, (int)fontUnicodes.size());
}

// @SIM BUTTON GPIO_PIN=0, Title="Redraw Font"
#define BUTTON_PIN 0  // Built-in BOOT button (GPIO 0) on standard ESP32 / ESP32-S3

// Debounce state tracking
static int lastButtonReading = HIGH;
static int stableButtonState = HIGH;
static unsigned long lastDebounceTime = 0;
const unsigned long debounceDelayMs = 50;

void setup() {
    Serial.begin(115200);

    // Initialize Pushbutton Pin with internal pullup resistor
    pinMode(BUTTON_PIN, INPUT_PULLUP);

    // Initialize LCD (320x240 Portrait Mode)
    lcd.init();
    lcd.setBrightness(255);
    lcd.setRotation(0);
    lcd.fillScreen(TFT_BLACK);

    // Mount LittleFS filesystem
    if (LittleFS.begin()) {
        Serial.println("LittleFS mounted successfully");
    } else {
        Serial.println("Failed to mount LittleFS");
    }

    // Initial VLW font render test
    runFontTest();

    // Connect to WiFi
    WiFi.begin(WIFI_SSID, WIFI_PASSWORD);
    Serial.print("Connecting to WiFi");
    while (WiFi.status() != WL_CONNECTED) {
        delay(500);
        Serial.print(".");
    }
    Serial.println("\nConnected!");
    Serial.print("IP: ");
    Serial.println(WiFi.localIP());

    // Start OTA Web File Server for uploading files over WiFi
    initLFSFileServer();
}

void loop() {
    // Poll file server for Web OTA uploads
    pollLFSFileServer();

    // Read button state
    int currentReading = digitalRead(BUTTON_PIN);

    // Reset debounce timer on state change
    if (currentReading != lastButtonReading) {
        lastDebounceTime = millis();
        lastButtonReading = currentReading;
    }

    // Process button state after debounce interval
    if ((millis() - lastDebounceTime) > debounceDelayMs) {
        if (currentReading != stableButtonState) {
            stableButtonState = currentReading;

            // Trigger redraw on button press (active LOW)
            if (stableButtonState == LOW) {
                Serial.println("[BUTTON] Pressed! Redrawing entire LCD from VLW header array...");
                runFontTest();
            }
        }
    }

    delay(5);
}
