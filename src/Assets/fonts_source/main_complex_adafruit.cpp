#include <Arduino.h>
#include <LittleFS.h>
#include "lfsFileServer.h"
#include "DisplayBridge.h"
#include "wifi_credentials.h"
#include <WiFi.h>
#include <vector>
#include "__HEADER_FILENAME__"

// Note: The Adafruit library is not doing the font rendering (LovyanGFX handles all display drawing).
// However, we include Adafruit as a dependency in platformio.ini to pull in the header file containing the Adafruit font struct definitions.

LGFX_S3_ILI9341 lcd;

// Required by lfsFileServer
const char* master_password = "";

// Converts any 16-bit / 32-bit Unicode codepoint into a valid multi-byte UTF-8 String
String unicodeToUtf8(uint32_t uni) {
    if (uni < 0x80) {
        char b[2] = { (char)uni, 0 };
        return String(b);
    }
    else if (uni < 0x800) {
        char b[3] = {
            (char)(0xC0 | ((uni >> 6) & 0x1F)),
            (char)(0x80 | (uni & 0x3F)),
            0
        };
        return String(b);
    }
    else if (uni < 0x10000) {
        char b[4] = {
            (char)(0xE0 | ((uni >> 12) & 0x0F)),
            (char)(0x80 | ((uni >> 6) & 0x3F)),
            (char)(0x80 | (uni & 0x3F)),
            0
        };
        return String(b);
    }
    else {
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

void runFontTest() {
    lcd.setRotation(0);
    lcd.fillScreen(TFT_BLACK);

    int screenW = lcd.width();
    int screenH = lcd.height();

    // Reserve top banner area for benchmark timing stats
    const int bannerHeight = 16;

    // Start benchmark timer (measures setup + screen render)
    uint32_t tStart = micros();

    // Set Adafruit GFX font
    lcd.setFont(&__ADA_FONT_VAR__);
    lcd.setTextColor(TFT_YELLOW, TFT_BLACK);

    uint32_t tLoad = micros();

    int fontH = lcd.fontHeight() + 2;
    if (fontH < 8) fontH = 16;

    int cursorX = 2;
    int cursorY = bannerHeight + 2;
    int renderedChars = 0;
    int totalChars = (__ADA_FONT_VAR__.last - __ADA_FONT_VAR__.first + 1);

    // Lock SPI CS LOW for maximum drawing throughput across multiple display commands
    lcd.startWrite();

    // Render printable characters in the Adafruit font
    for (uint16_t c = __ADA_FONT_VAR__.first; c <= __ADA_FONT_VAR__.last; c++) {
        if (c < 32 || (c >= 127 && c <= 159)) continue;

        String charStr = unicodeToUtf8(c);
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

    // Unload GFX font to switch back to system font for top banner
    lcd.setFont(&fonts::Font0);

    // Draw top red benchmark banner across full dynamic screen width
    lcd.fillRect(0, 0, screenW, bannerHeight, TFT_BLACK);
    lcd.setTextColor(TFT_RED, TFT_BLACK);
    lcd.setTextSize(1);
    lcd.setCursor(2, 4);
    lcd.printf("Ada GFX: %.1fms Chars: %d/%d", totalMs, renderedChars, totalChars);

    Serial.printf("[ADA GFX BENCHMARK] Total: %.2f ms | Rendered: %d of %d chars\n", totalMs, renderedChars, totalChars);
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
    if (!LittleFS.begin()) {
        Serial.println("Failed to mount LittleFS");
    }

    // Initial Adafruit GFX font render test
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
                Serial.println("[BUTTON] Pressed! Redrawing entire LCD from Adafruit GFX header...");
                runFontTest();
            }
        }
    }

    delay(5);
}
