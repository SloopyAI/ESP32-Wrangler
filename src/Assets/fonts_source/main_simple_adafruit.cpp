#include <Arduino.h>
#include <LittleFS.h>
#include "lfsFileServer.h"
#include "DisplayBridge.h"
#include "wifi_credentials.h"
#include <WiFi.h>
#include "__HEADER_FILENAME__"

// Note: The Adafruit library is not doing the font rendering (LovyanGFX handles all display drawing).
// However, we include Adafruit as a dependency in platformio.ini to pull in the header file containing the Adafruit font struct definitions.

LGFX_S3_ILI9341 lcd;

// Required by lfsFileServer
const char* master_password = "";

void runFontTest() {
    lcd.setRotation(0);
    lcd.fillScreen(TFT_BLACK);

    int screenW = lcd.width();
    int screenH = lcd.height();

    // Set Adafruit GFX Font
    lcd.setFont(&__ADA_FONT_VAR__);

    int fontH = lcd.fontHeight() + 2;
    if (fontH < 12) fontH = 18;

    // Use native LovyanGFX top-center text datum alignment
    lcd.setTextDatum(top_center);

    int centerX = screenW / 2;

    // Calculate vertical starting position for 7-line centered layout
    int startY = (screenH - (7 * fontH)) / 2;
    if (startY < 4) startY = 4;

    // Lock SPI CS LOW for maximum drawing throughput across multiple display commands
    lcd.startWrite();

    // Message 1: "Hello World" in Vibrant Red
    lcd.setTextColor(TFT_RED, TFT_BLACK);
    lcd.drawString("Hello World", centerX, startY);

    // Message 2: "Font created with ESP32 Wrangler App" in High-Contrast Silver (3 lines)
    lcd.setTextColor(TFT_SILVER, TFT_BLACK);
    lcd.drawString("Font created", centerX, startY + fontH);
    lcd.drawString("with ESP32", centerX, startY + (fontH * 2));
    lcd.drawString("Wrangler App", centerX, startY + (fontH * 3));

    // Message 3: "Thanks to Adafruit & LovyanGFX" in High-Contrast Orange (3 lines)
    lcd.setTextColor(TFT_ORANGE, TFT_BLACK);
    lcd.drawString("Thanks to", centerX, startY + (fontH * 4));
    lcd.drawString("Adafruit &", centerX, startY + (fontH * 5));
    lcd.drawString("LovyanGFX", centerX, startY + (fontH * 6));

    lcd.endWrite();

    Serial.println("[ADA GFX TEST] Clean string test rendered to LCD successfully.");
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

    // Initial Adafruit font render test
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
