#include <Arduino.h>
#include <LittleFS.h>
#include "lfsFileServer.h"
#include "DisplayBridge.h"
#include "wifi_credentials.h"
#include <WiFi.h>
#include "__HEADER_FILENAME__"

LGFX_S3_ILI9341 lcd;

// Required by lfsFileServer
const char* master_password = "";

void runFontTest() {
    lcd.setRotation(0);
    lcd.fillScreen(TFT_BLACK);

    int screenW = lcd.width();
    int screenH = lcd.height();

    // Load VLW font directly from PROGMEM header array
    bool loaded = lcd.loadFont(__ARRAY_NAME__);

    if (!loaded) {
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

    int fontH = lcd.fontHeight() + 2;
    if (fontH < 12) fontH = 18;

    // Use native LovyanGFX top-center text datum alignment
    lcd.setTextDatum(top_center);

    int centerX = screenW / 2;

    // Calculate vertical starting position for 7-line centered layout
    int startY = (screenH - (7 * fontH)) / 2;
    if (startY < 4) startY = 4;

    lcd.startWrite();
    
    // Message 1: "Hello World" in Vibrant Yellow
    lcd.setTextColor(TFT_YELLOW, TFT_BLACK);
    lcd.drawString("Hello World", centerX, startY);

    // Message 2: "Font created with ESP32 Wrangler App" in High-Contrast Cyan (3 lines)
    lcd.setTextColor(TFT_CYAN, TFT_BLACK);
    lcd.drawString("Font created", centerX, startY + fontH);
    lcd.drawString("with ESP32", centerX, startY + (fontH * 2));
    lcd.drawString("Wrangler App", centerX, startY + (fontH * 3));

    // Message 3: "Thanks to Bodmer for excellent VLW work" in High-Contrast Green (3 lines)
    lcd.setTextColor(TFT_GREEN, TFT_BLACK);
    lcd.drawString("Thanks to", centerX, startY + (fontH * 4));
    lcd.drawString("Bodmer for his", centerX, startY + (fontH * 5));
    lcd.drawString("excellent VLW", centerX, startY + (fontH * 6));

    lcd.endWrite();
    lcd.unloadFont();

    Serial.println("[VLW TEST] Clean string test rendered to LCD successfully.");
}

void setup() {
    Serial.begin(115200);

    // Initialize LCD (320x240 Portrait Mode)
    lcd.init();
    lcd.setBrightness(255);
    lcd.setRotation(0);
    lcd.fillScreen(TFT_BLACK);

    // Mount LittleFS filesystem
    if (!LittleFS.begin()) {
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
    delay(5);
}
