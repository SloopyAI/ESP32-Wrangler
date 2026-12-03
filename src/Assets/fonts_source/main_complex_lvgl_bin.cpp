#include <Arduino.h>
#include <LittleFS.h>
#include <vector>
#include "DisplayBridge.h"

#define M5GFX_USING_REAL_LVGL 1
#include "lvgl.h"

#include "touchCalib.h"
#include <WiFi.h>
#include "wifi_credentials.h"
#include "lfsFileServer.h"

// @SIM BUTTON GPIO_PIN=0, Title="Redraw Font"
#define BUTTON_PIN 0  // BOOT button (GPIO 0)

static LGFX_S3_ILI9341 lcd;
static const int BUF_LINES = 80;

static lv_obj_t* touch_label = nullptr;
static lv_obj_t* stats_label = nullptr;
static lv_obj_t* content_cont = nullptr;
static lv_font_t* loaded_bin_font = nullptr;

const char* master_password = "";

// LVGL display flush callback: pushes rendered pixel buffer to LCD using DMA
void my_disp_flush(lv_display_t* disp, const lv_area_t* area, uint8_t* px_map) {
	lcd.pushImageDMA(area->x1, area->y1, lv_area_get_width(area), lv_area_get_height(area), (uint16_t*)px_map);
	lv_display_flush_ready(disp);
}

// LVGL input driver callback: reads touch coordinates from LovyanGFX and updates bottom bar
void my_touchpad_read(lv_indev_t* indev, lv_indev_data_t* data) {
	int x, y;
	bool touched = lcd.getTouch(&x, &y);
	data->state = touched ? LV_INDEV_STATE_PRESSED : LV_INDEV_STATE_RELEASED;
	if (touched) { data->point.x = x; data->point.y = y; }
	if (touch_label) {
		if (touched) lv_label_set_text_fmt(touch_label, "LVGL v%d.%d.%d | Touch: X=%3d Y=%3d", lv_version_major(), lv_version_minor(), lv_version_patch(), x, y);
		else lv_label_set_text_fmt(touch_label, "LVGL v%d.%d.%d | Touch: None", lv_version_major(), lv_version_minor(), lv_version_patch());
	}
}

// Loads binary font from LittleFS (or SD) into LVGL, freeing any previously loaded instance
static const lv_font_t* font_load_bin() {
	if (loaded_bin_font) {
		lv_binfont_destroy(loaded_bin_font);
		loaded_bin_font = nullptr;
	}
	loaded_bin_font = lv_binfont_create("/fonts/" __FONT_FILENAME__);
	if (!loaded_bin_font)
		loaded_bin_font = lv_binfont_create("A:/fonts/" __FONT_FILENAME__);
	return loaded_bin_font;
}

// Extracts the exact list of Unicode codepoints from the LVGL font CMAP tables
static std::vector<uint32_t> extractLvglFontUnicodes(const lv_font_t* font) {
	std::vector<uint32_t> unicodes;
	if (!font || !font->dsc) return unicodes;

	const lv_font_fmt_txt_dsc_t* fdsc = (const lv_font_fmt_txt_dsc_t*)font->dsc;
	for (int i = 0; i < fdsc->cmap_num; ++i) {
		const lv_font_fmt_txt_cmap_t* cmap = &fdsc->cmaps[i];
		if (!cmap) continue;

		if (cmap->type == LV_FONT_FMT_TXT_CMAP_FORMAT0_TINY) {
			for (uint32_t c = 0; c < cmap->range_length; c++) {
				unicodes.push_back(cmap->range_start + c);
			}
		}
		else if (cmap->type == LV_FONT_FMT_TXT_CMAP_FORMAT0_FULL) {
			const uint8_t* ofs = (const uint8_t*)cmap->glyph_id_ofs_list;
			for (uint32_t c = 0; c < cmap->range_length; c++) {
				if (ofs && ofs[c] != 0) {
					unicodes.push_back(cmap->range_start + c);
				}
			}
		}
		else if (cmap->type == LV_FONT_FMT_TXT_CMAP_SPARSE_TINY || cmap->type == LV_FONT_FMT_TXT_CMAP_SPARSE_FULL) {
			if (cmap->unicode_list) {
				for (uint32_t c = 0; c < cmap->list_length; c++) {
					unicodes.push_back(cmap->range_start + cmap->unicode_list[c]);
				}
			}
		}
	}
	return unicodes;
}

// Converts a Unicode codepoint into a null-terminated UTF-8 byte sequence without dynamic allocations
static void codepointToUtf8(uint32_t cp, char* out) {
	if (cp < 0x80) { out[0] = (char)cp; out[1] = 0; }
	else if (cp < 0x800) { out[0] = (char)(0xC0 | (cp >> 6)); out[1] = (char)(0x80 | (cp & 0x3F)); out[2] = 0; }
	else if (cp < 0x10000) { out[0] = (char)(0xE0 | (cp >> 12)); out[1] = (char)(0x80 | ((cp >> 6) & 0x3F)); out[2] = (char)(0x80 | (cp & 0x3F)); out[3] = 0; }
	else { out[0] = (char)(0xF0 | (cp >> 18)); out[1] = (char)(0x80 | ((cp >> 12) & 0x3F)); out[2] = (char)(0x80 | ((cp >> 6) & 0x3F)); out[3] = (char)(0x80 | (cp & 0x3F)); out[4] = 0; }
}

// Renders all valid font glyphs sequentially into the container, wrapping at the right margin
void runFontTest() {
	uint32_t t0 = micros();
	if (content_cont) lv_obj_clean(content_cont);

	const lv_font_t* testFont = font_load_bin();
	if (!testFont) {
		if (stats_label) lv_label_set_text(stats_label, "ERR: " __FONT_FILENAME__ " not found");
		return;
	}

	std::vector<uint32_t> fontUnicodes = extractLvglFontUnicodes(testFont);

	int screenW = lcd.width(), margin = 0, cursorX = margin, cursorY = 4;
	int fontH = (testFont->line_height < 8) ? 16 : testFont->line_height + 2;
	int renderedChars = 0, totalValidChars = 0, maxY = 320 - 26 - 22;
	char utf8Buf[8] = {0};

	for (uint32_t uni : fontUnicodes) {
		if (uni == 127) continue;
		lv_font_glyph_dsc_t gdsc;
		if (!lv_font_get_glyph_dsc(testFont, &gdsc, uni, '\0')) continue;
		totalValidChars++;

		int chW = (gdsc.adv_w > 0) ? gdsc.adv_w : testFont->line_height / 2;
		if (cursorX + chW + 2 > screenW - margin) {
			cursorX = margin;
			cursorY += fontH;
		}
		if (cursorY + fontH > maxY) continue;

		codepointToUtf8(uni, utf8Buf);
		lv_obj_t* c = lv_label_create(content_cont);
		lv_label_set_text(c, utf8Buf);
		lv_obj_set_pos(c, cursorX, cursorY);
		lv_obj_set_style_text_font(c, testFont, 0);
		lv_obj_set_style_text_color(c, lv_palette_main(LV_PALETTE_YELLOW), 0);

		cursorX += chW + 2;
		renderedChars++;
	}

	if (stats_label) {
		lv_label_set_text_fmt(stats_label, "Time: %u ms | *.bin load | Chars: %d/%d",
			(unsigned)((micros() - t0) / 1000), renderedChars, totalValidChars);
	}
}

// Builds top stats bar, bottom touch readout bar, and scrollable glyph container
void init_lvgl_ui() {
	lv_indev_t* lv_touch_indev = lv_indev_create();
	lv_indev_set_type(lv_touch_indev, LV_INDEV_TYPE_POINTER);
	lv_indev_set_read_cb(lv_touch_indev, my_touchpad_read);

	lv_obj_t* scr = lv_screen_active();
	lv_obj_set_style_bg_color(scr, lv_color_hex(0x10141D), 0);
	lv_obj_set_scrollable(scr, false);
	lv_obj_clean(scr);

	// Top bar
	lv_obj_t* top_bar = lv_obj_create(scr);
	lv_obj_set_size(top_bar, LV_PCT(100), 22);
	lv_obj_set_style_bg_color(top_bar, lv_color_hex(0x181C26), 0);
	lv_obj_set_style_border_width(top_bar, 0, 0);
	lv_obj_set_style_pad_all(top_bar, 2, 0);
	lv_obj_set_scrollable(top_bar, false);

	stats_label = lv_label_create(top_bar);
	lv_obj_set_style_text_font(stats_label, &lv_font_montserrat_12, 0);
	lv_obj_set_style_text_color(stats_label, lv_palette_main(LV_PALETTE_RED), 0);
	lv_label_set_text(stats_label, "Loading...");

	// Bottom bar
	lv_obj_t* bottom_bar = lv_obj_create(scr);
	lv_obj_set_size(bottom_bar, LV_PCT(100), 26);
	lv_obj_align(bottom_bar, LV_ALIGN_BOTTOM_MID, 0, 0);
	lv_obj_set_style_bg_color(bottom_bar, lv_color_hex(0x141822), 0);
	lv_obj_set_style_border_color(bottom_bar, lv_color_hex(0x283042), 0);
	lv_obj_set_style_border_width(bottom_bar, 1, 0);
	lv_obj_set_style_border_side(bottom_bar, LV_BORDER_SIDE_TOP, 0);
	lv_obj_set_style_pad_all(bottom_bar, 4, 0);
	lv_obj_set_scrollable(bottom_bar, false);

	touch_label = lv_label_create(bottom_bar);
	lv_obj_set_style_text_font(touch_label, &lv_font_montserrat_14, 0);
	lv_obj_set_style_text_color(touch_label, lv_palette_main(LV_PALETTE_ORANGE), 0);
	lv_label_set_text_fmt(touch_label, "LVGL v%d.%d.%d | Touch: None", lv_version_major(), lv_version_minor(), lv_version_patch());

	// Content container
	content_cont = lv_obj_create(scr);
	lv_obj_set_pos(content_cont, 0, 22);
	lv_obj_set_size(content_cont, LV_PCT(100), LV_PCT(100));
	lv_obj_set_style_pad_top(content_cont, 4, 0);
	lv_obj_set_style_pad_bottom(content_cont, 30, 0);
	lv_obj_set_style_pad_hor(content_cont, 0, 0);
	lv_obj_set_style_bg_opa(content_cont, LV_OPA_TRANSP, 0);
	lv_obj_set_style_border_width(content_cont, 0, 0);
	lv_obj_set_scroll_dir(content_cont, LV_DIR_VER);
	lv_obj_set_scrollbar_mode(content_cont, LV_SCROLLBAR_MODE_AUTO);
}

void setup() {
	Serial.begin(115200);

	lcd.init(); lcd.initDMA(); lcd.setRotation(0);
#ifdef _WIN32
	lcd.setSwapBytes(false);
#else
	lcd.setSwapBytes(true);
#endif
	lcd.fillScreen(TFT_BLACK); lcd.setBrightness(250);

	if (!LittleFS.begin()) Serial.println("LittleFS Mount Failed");
	else calibrateTouchScreen(lcd);

	lv_init();
	lv_display_t* lv_disp = lv_display_create(lcd.width(), lcd.height());
	lv_display_set_flush_cb(lv_disp, my_disp_flush);
	size_t draw_buf_size = lcd.width() * BUF_LINES * sizeof(uint16_t);
	uint16_t* buf = (uint16_t*)heap_caps_malloc(draw_buf_size, MALLOC_CAP_DMA | MALLOC_CAP_INTERNAL);
	if (!buf) buf = (uint16_t*)malloc(draw_buf_size);
	lv_display_set_buffers(lv_disp, buf, NULL, (uint32_t)draw_buf_size, LV_DISPLAY_RENDER_MODE_PARTIAL);

	init_lvgl_ui();
	runFontTest();
	lv_timer_handler();

	WiFi.begin(WIFI_SSID, WIFI_PASSWORD);
	Serial.print("Connecting to WiFi");
	while (WiFi.status() != WL_CONNECTED) { delay(500); Serial.print("."); }
	Serial.printf("\nConnected! IP: %s\n", WiFi.localIP().toString().c_str());

	initLFSFileServer();
}

void loop() {
	pollLFSFileServer();

	// Read BOOT button to trigger font redraw
	static int lastBtn = HIGH;
	int btn = digitalRead(BUTTON_PIN);
	if (btn == LOW && lastBtn == HIGH) {
		Serial.println("[BUTTON] Pressed! Redrawing font...");
		runFontTest();
	}
	lastBtn = btn;

	static uint32_t last_tick = 0;
	uint32_t current_tick = millis();
	lv_tick_inc(current_tick - last_tick);
	last_tick = current_tick;
	lv_timer_handler();
	delay(2);
}