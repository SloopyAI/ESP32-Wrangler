#include <Arduino.h>
#include <LittleFS.h>
#include <WiFi.h>
#include "DisplayBridge.h"

// Critical: prevents LovyanGFX from injecting its own internal dummy
// LVGL shims which clash with LVGL v9 headers
#define M5GFX_USING_REAL_LVGL 1
#include "lvgl.h"

#include "touchCalib.h"
#include "wifi_credentials.h"
#include "lfsFileServer.h"

const char* master_password = "";

static LGFX_S3_ILI9341 lcd;
static const int BUF_LINES = 80;

void my_disp_flush(lv_display_t* disp, const lv_area_t* area, uint8_t* px_map) {
	uint32_t w = lv_area_get_width(area);
	uint32_t h = lv_area_get_height(area);
	lcd.pushImageDMA(area->x1, area->y1, w, h, (uint16_t*)px_map);
	lv_display_flush_ready(disp);
}

static lv_obj_t* content_cont = nullptr;
static lv_font_t* loaded_bin_font = nullptr;

void my_touchpad_read(lv_indev_t* indev_driver, lv_indev_data_t* data) {
	int x, y;
	bool touched = lcd.getTouch(&x, &y);
	if (!touched) {
		data->state = LV_INDEV_STATE_RELEASED;
	} else {
		data->state = LV_INDEV_STATE_PRESSED;
		data->point.x = x;
		data->point.y = y;
	}
}

static void font_cleanup() {
	if (loaded_bin_font) {
		lv_binfont_destroy(loaded_bin_font);
		loaded_bin_font = nullptr;
	}
}

static const lv_font_t* font_load_fs_bin() {
	font_cleanup();
	loaded_bin_font = lv_binfont_create("/fonts/" __FONT_FILENAME__);
	if (!loaded_bin_font) {
		loaded_bin_font = lv_binfont_create("A:/fonts/" __FONT_FILENAME__);
	}
	return loaded_bin_font;
}

void runFontTest() {
	lv_obj_clean(content_cont);

	const lv_font_t* testFont = font_load_fs_bin();
	if (!testFont) return;

	// Get screen dimensions
	int screenW = lv_display_get_horizontal_resolution(lv_display_get_default());
	int screenH = lv_display_get_vertical_resolution(lv_display_get_default());

	// Calculate font height
	int fontH = testFont->line_height + 2;
	if (fontH < 8) fontH = 16;

	// Center X position
	int centerX = screenW / 2;

	// Calculate vertical starting position for 7-line centered layout
	int startY = (screenH - (7 * fontH)) / 2;
	if (startY < 4) startY = 4;

	struct { const char* text; uint32_t color; int line; } lines[] = {
		{"Hello World", 0xFFEB3B, 0},
		{"Font created", 0x00FFFF, 1},
		{"with ESP32", 0x00FFFF, 2},
		{"Wrangler App", 0x00FFFF, 3},
		{"Thanks to LVGL", 0x00FF00, 4},
		{"guys for the", 0x00FF00, 5},
		{"open standard", 0x00FF00, 6},
	};

	for (int i = 0; i < 7; i++) {
		lv_obj_t* lbl = lv_label_create(content_cont);
		lv_label_set_text(lbl, lines[i].text);
		lv_obj_set_style_text_font(lbl, testFont, 0);
		lv_obj_set_style_text_color(lbl, lv_color_hex(lines[i].color), 0);
		lv_obj_align(lbl, LV_ALIGN_TOP_MID, 0, startY + (fontH * lines[i].line));
	}
}

void build_ui() {
	lv_obj_t* scr = lv_screen_active();
	lv_obj_set_style_bg_color(scr, lv_color_hex(0x10141D), 0);
	lv_obj_set_scrollable(scr, false);
	lv_obj_clean(scr);

	// Full screen content container (no top/bottom bars)
	content_cont = lv_obj_create(scr);
	lv_obj_set_size(content_cont, LV_PCT(100), LV_PCT(100));
	lv_obj_set_style_bg_opa(content_cont, LV_OPA_TRANSP, 0);
	lv_obj_set_style_border_width(content_cont, 0, 0);
	lv_obj_set_scroll_dir(content_cont, LV_DIR_VER);
	lv_obj_set_scrollbar_mode(content_cont, LV_SCROLLBAR_MODE_AUTO);
}

void setup() {
	Serial.begin(115200);

	lcd.init();
	lcd.initDMA();
	lcd.setRotation(0);
#ifdef _WIN32
	lcd.setSwapBytes(false);
#else
	lcd.setSwapBytes(true);
#endif
	lcd.fillScreen(TFT_BLACK);
	lcd.setBrightness(250);

	if (!LittleFS.begin()) Serial.println("LittleFS Mount Failed");
	else calibrateTouchScreen(lcd);

	lv_init();
	lv_fs_memfs_init();
	lv_display_t* lv_disp = lv_display_create(lcd.width(), lcd.height());
	lv_display_set_flush_cb(lv_disp, my_disp_flush);
	size_t draw_buf_size = lcd.width() * BUF_LINES * sizeof(uint16_t);
	uint16_t* buf = (uint16_t*)heap_caps_malloc(draw_buf_size, MALLOC_CAP_DMA | MALLOC_CAP_INTERNAL);
	if (!buf) buf = (uint16_t*)malloc(draw_buf_size);
	lv_display_set_buffers(lv_disp, buf, NULL, (uint32_t)draw_buf_size, LV_DISPLAY_RENDER_MODE_PARTIAL);

	lv_indev_t* lv_touch_indev = lv_indev_create();
	lv_indev_set_type(lv_touch_indev, LV_INDEV_TYPE_POINTER);
	lv_indev_set_read_cb(lv_touch_indev, my_touchpad_read);

	build_ui();
	runFontTest();
	lv_timer_handler();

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

	initLFSFileServer();
}

void loop() {
	pollLFSFileServer();
	static uint32_t last_tick = 0;
	uint32_t current_tick = millis();
	lv_tick_inc(current_tick - last_tick);
	last_tick = current_tick;
	lv_timer_handler();
	delay(2);
}