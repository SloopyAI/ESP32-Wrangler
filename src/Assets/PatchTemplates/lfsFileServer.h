#pragma once
#ifndef ENABLE_COMMS_DEBUG
  #define ENABLE_COMMS_DEBUG 0
#endif

#if ENABLE_COMMS_DEBUG
  #define LFS_DEBUG_PRINTF(...)  Serial.printf(__VA_ARGS__)
  #define LFS_DEBUG_PRINTLN(...) Serial.println(__VA_ARGS__)
#else
  #define LFS_DEBUG_PRINTF(...)  ((void)0)
  #define LFS_DEBUG_PRINTLN(...) ((void)0)
#endif



// --- MONGOOSE NETWORKING SETUP (Simulator Stealth Mode) ---
#if defined(_WIN32) && !defined(ARDUINO)
    #include <stdint.h>
    #include <malloc.h> // Includes alloca to prevent redefinition warnings

    // 1. Lock the doors so the real Windows headers (and Raylib/LGFX) don't clash
    #ifndef _WINDOWS_
        #define _WINDOWS_
    #endif
    #ifndef _WINSOCK2API_
        #define _WINSOCK2API_
    #endif
    #ifndef _WINSOCKAPI_
        #define _WINSOCKAPI_
    #endif
    #ifndef _WS2TCPIP_H_
        #define _WS2TCPIP_H_
    #endif
    #ifndef _WINERROR_
        #define _WINERROR_
    #endif
    #ifndef NOMINMAX
        #define NOMINMAX
    #endif
    #ifndef WIN32_LEAN_AND_MEAN
        #define WIN32_LEAN_AND_MEAN
    #endif
    #ifndef NOGDI
        #define NOGDI
    #endif
    #ifndef NOUSER
        #define NOUSER
    #endif

    // 2. Manually Borrow essential types and structs to keep the library single-file
    typedef uintptr_t UINT_PTR;
    typedef UINT_PTR  SOCKET;
    typedef int       socklen_t;
    #ifndef INVALID_SOCKET
        #define INVALID_SOCKET (SOCKET)(~0)
    #endif
    #ifndef _TIMEVAL_DEFINED
        #define _TIMEVAL_DEFINED
        struct timeval { long tv_sec; long tv_usec; };
    #endif
    #ifndef _SOCKADDR_DEFINED
        #define _SOCKADDR_DEFINED
        struct sockaddr { unsigned short sa_family; char sa_data[14]; };
    #endif
    #ifndef _IN_ADDR_DEFINED
        #define _IN_ADDR_DEFINED
        struct in_addr { union { struct { unsigned char s_b1, s_b2, s_b3, s_b4; } s_un_b; unsigned long s_addr; } s_un; };
    #endif
    #ifndef _SOCKADDR_IN_DEFINED
        #define _SOCKADDR_IN_DEFINED
        struct sockaddr_in { short sin_family; unsigned short sin_port; struct in_addr sin_addr; char sin_zero[8]; };
    #endif
    #ifndef _ADDRINFO_DEFINED
        #define _ADDRINFO_DEFINED
        struct addrinfo { int ai_flags; int ai_family; int ai_socktype; int ai_protocol; uint32_t ai_addrlen; char *ai_canonname; struct sockaddr *ai_addr; struct addrinfo *ai_next; };
    #endif
    #ifndef _FD_SET_DEFINED
        #define _FD_SET_DEFINED
        typedef struct fd_set { unsigned int fd_count; SOCKET fd_array[64]; } fd_set;
    #endif

    // 3. Selective Mongoose Features (Lightweight Build)
    #define MG_ARCH MG_ARCH_WIN32
    #define MG_ENABLE_WINSOCK  1
    #define MG_ENABLE_DIRLIST  0  // We have our own lfs_list_dir logic
    #define MG_ENABLE_LOG      1  
    #define MG_ENABLE_DNS      0
    #define MG_ENABLE_SNTP     0
    #define MG_ENABLE_MQTT     0
    #define MG_ENABLE_CUSTOM_MILLIS 0 
    #define MG_ENABLE_MD5      1
#endif

#include <Arduino.h>
#include <LittleFS.h>
#ifndef _WIN32
  #include <esp_vfs_fat.h>
  #include "ff.h"
  #include <FFat.h>
#endif
#include <map>

#ifndef _WIN32
#include <utime.h>
#else
#include <sys/utime.h>
#endif
#include <ArduinoJson.h>
#include <SD.h>
#include <SD_MMC.h>
#include <Update.h>
#include <lwip/sockets.h>
#ifndef _WIN32
  #include <sys/time.h>
#endif
#ifdef ARDUINO
  #include <WiFi.h>
  #include <ESPmDNS.h>
#endif
#include "esp_chip_info.h"
#include <vector>
#include <new>

// KILL CLASHING MACROS (Simulator Cleanup)
#if defined(_WIN32)
    #undef sleep
    #undef Sleep
    #undef mkdir
    #undef ERROR
#endif

#include "mongoose.h"
#include "netConsole.h"

// Fix for ESP32 Arduino IPAddress.h conflict
#ifdef INADDR_NONE
  #undef INADDR_NONE
#endif
#ifdef INADDR_ANY
  #undef INADDR_ANY
#endif

// --- GLOBALS (Inline for C++20 Header-Only support) ---
inline struct mg_mgr  lfs_mgr;
inline bool           lfs_fs_locked = false;
inline bool           lfs_reboot_pending = false; // Deferred reboot flag
inline bool           lfs_transfer_active = false; // Flag for main loop throttling
inline uint32_t       lfs_last_transfer_event = 0;
inline const char* lfs_listen_on = "http://0.0.0.0:8123";

// --- SECURITY ---
extern const char* master_password;
inline String security_password = ""; 
inline String _hashed_token = ""; 

inline String lfs_compute_md5(String input) {
    unsigned char digest[16];
    mg_md5_ctx ctx;
    mg_md5_init(&ctx);
    mg_md5_update(&ctx, (const unsigned char*)input.c_str(), input.length());
    mg_md5_final(&ctx, digest);
    char md5String[33];
    for (int i = 0; i < 16; i++) sprintf(&md5String[i * 2], "%02x", digest[i]);
    return String(md5String);
}

inline bool lfs_is_authorized(struct mg_http_message *hm) {
    if (security_password.length() == 0) return true;
    static String last_pass = "";
    if (_hashed_token == "" || last_pass != security_password) {
        _hashed_token = lfs_compute_md5(security_password);
        last_pass = security_password;
    }
    char pass_buf[64] = "";
    if (mg_http_get_var(&hm->query, "pass", pass_buf, sizeof(pass_buf)) <= 0) return false;
    return (String(pass_buf) == _hashed_token);
}

// --- FILESYSTEM HELPERS ---
inline fs::FS* getActiveSD() {
    if (SD.cardType() != CARD_NONE) return &SD;
    if (SD_MMC.cardType() != CARD_NONE) return &SD_MMC;
    return &SD;
}

inline fs::FS* getTargetFS(const String& path) {
    if (path.startsWith("/sd/") || path == "/sd") return getActiveSD();
    return &LittleFS;
}

inline String getLocalPath(const String& path) {
    if (path.startsWith("/sd/")) return path.substring(3);
    if (path == "/sd") return "/";
    if (path.startsWith("/lfs/")) return path.substring(4);
    if (path == "/lfs") return "/";
    return path;
}

inline String getVfsPath(const String& path) {
    if (path.startsWith("/sd/")) return "/sdcard" + path.substring(3);
    if (path == "/sd") return "/sdcard";
    if (path.startsWith("/lfs/")) return "/littlefs" + path.substring(4);
    if (path == "/lfs") return "/littlefs";
    return path;
}

#ifndef _WIN32
/**
 * @brief Custom timestamp helper for FatFs (SD Card)
 * 
 * THE BUG: The standard POSIX `utime()` function provided by ESP-IDF has a severe bug
 * where it allocates a `FILINFO` struct on the stack without initializing it. This causes
 * stack garbage to leak into the `fattrib` field, incorrectly setting the file to 
 * read-only (`AM_RDO`). This creates undeletable "zombie" files.
 * 
 * THE FIX: We bypass the buggy POSIX wrapper entirely by calling the raw FatFs library
 * `f_utime` directly, ensuring our `FILINFO` struct is fully zero-initialized.
 * We also use `localtime_r` so the FAT table correctly stores the local ESP32 time 
 * (meaning the timestamps will appear correctly if the SD card is plugged into a Windows PC).
 */
inline void lfs_set_utime(const String& path, time_t mtime) {
    if (path.startsWith("/lfs/") || path == "/lfs") {
        struct utimbuf new_times;
        new_times.actime = mtime;
        new_times.modtime = mtime;
        utime(getVfsPath(path).c_str(), &new_times);
        return;
    }

    if (!path.startsWith("/sd/") && path != "/sd") return; // Ignore unknowns

    FILINFO fno;
    memset(&fno, 0, sizeof(fno));

    struct tm tm_info;
    localtime_r(&mtime, &tm_info); // Use localtime_r so FAT stores local time
    fno.fdate = (uint16_t)(((tm_info.tm_year - 80) << 9) | ((tm_info.tm_mon + 1) << 5) | tm_info.tm_mday);
    fno.ftime = (uint16_t)((tm_info.tm_hour << 11) | (tm_info.tm_min << 5) | (tm_info.tm_sec / 2));

    String fatPath = "0:" + getLocalPath(path);
    f_utime(fatPath.c_str(), &fno);
}
#endif

// --- RECURSIVE ENGINE ---

inline void lfs_create_dirs(String path) {
    fs::FS* targetFS = getTargetFS(path);
    String localPath = getLocalPath(path);
    if (!localPath.startsWith("/")) localPath = "/" + localPath;
    if (!path.startsWith("/")) path = "/" + path;
    int start = 0;
    while (true) {
        int index = localPath.indexOf('/', start + 1);
        if (index == -1) break;
        String dir = localPath.substring(0, index);
        if (!targetFS->exists(dir)) {
            (targetFS->mkdir)(dir.c_str());
        }
        start = index;
    }
}

inline void lfs_delete_recursive(const String& path) {
    fs::FS* targetFS = getTargetFS(path);
    String p = getLocalPath(path);
    if (!p.startsWith("/")) p = "/" + p;
    File root = targetFS->open(p.c_str(), "r");
    if (!root) {
        targetFS->remove(p.c_str());
        return;
    }

    if (root.isDirectory()) {
        std::vector<String> items;
        File file = root.openNextFile();
        while (file) {
            String name = String(file.name());
            String fullPath = path;
            if (!fullPath.endsWith("/")) fullPath += "/";
            fullPath += name;
            items.push_back(fullPath);
            file = root.openNextFile();
        }
        root.close();

        for (const String& itemPath : items) {
            lfs_delete_recursive(itemPath);
        }
        (targetFS->rmdir)(p.c_str());
    } else {
        root.close();
        targetFS->remove(p.c_str());
    }
}

inline void lfs_copy_recursive(const String& srcPath, const String& destPath) {
    fs::FS* srcFS = getTargetFS(srcPath);
    fs::FS* destFS = getTargetFS(destPath);
    String sLocal = getLocalPath(srcPath);
    String dLocal = getLocalPath(destPath);
    if (destPath.startsWith(srcPath + "/")) return; // Circular copy guard

    File src = srcFS->open(sLocal.c_str(), "r");
    if (!src) return;

    if (src.isDirectory()) {
        if (!destFS->exists(dLocal)) {
            (destFS->mkdir)(dLocal.c_str());
        }

        std::vector<String> items;
        File child = src.openNextFile();
        while (child) {
            items.push_back(String(child.name()));
            child = src.openNextFile();
        }
        src.close(); 

        for (const String& name : items) {
            String s = srcPath + "/" + name;
            String d = destPath + "/" + name;
            s.replace("//", "/"); d.replace("//", "/");
            lfs_copy_recursive(s, d);
            yield(); 
        }
    } else {
        uint8_t* buf = (uint8_t*)malloc(2048);
        if (buf) {
            File dst = destFS->open(dLocal.c_str(), "w");
            if (dst) {
                while (src.available()) {
                    size_t n = src.read(buf, 2048);
                    if (n == 0) break; // Read error (e.g. SD pulled)
                    size_t w = dst.write(buf, n);
                    if (w != n) break; // Write error (e.g. SD pulled or full)
                    yield();
                }
                dst.close();
            }
            free(buf);
        }
        src.close();
    }
}

// --- HANDLERS ---

inline void lfs_handle_ping(struct mg_connection *c, struct mg_http_message *hm) {
    bool locked = (security_password.length() > 0);
    bool hasSD = (SD.cardType() != CARD_NONE) || (SD_MMC.cardType() != CARD_NONE);
    mg_http_reply(c, 200, "Content-Type: application/json\r\nConnection: close\r\n", 
                  "{\"status\":\"ESP32_WRANGLER\",\"locked\":%s,\"sd\":%s}\n", 
                  locked ? "true" : "false", hasSD ? "true" : "false");
}

inline void lfs_handle_info(struct mg_connection *c, struct mg_http_message *hm) {
    JsonDocument info;
    info["total"] = (uint64_t)LittleFS.totalBytes();
    info["used"] = (uint64_t)LittleFS.usedBytes();
    
    if (SD.cardType() != CARD_NONE) {
        info["sd_total"] = (uint64_t)SD.totalBytes();
        info["sd_used"] = (uint64_t)SD.usedBytes();
    } else if (SD_MMC.cardType() != CARD_NONE) {
        info["sd_total"] = (uint64_t)SD_MMC.totalBytes();
        info["sd_used"] = (uint64_t)SD_MMC.usedBytes();
    }
    
    esp_chip_info_t chip_info;
    esp_chip_info(&chip_info);
    info["chip_model"] = ESP.getChipModel();
    info["chip_id"] = (uint32_t)chip_info.model;
    info["chip_cores"] = ESP.getChipCores();
    info["chip_revision"] = ESP.getChipRevision();
    info["flash_size"] = (uint64_t)ESP.getFlashChipSize();
    
    String res; serializeJson(info, res);
    mg_http_reply(c, 200, "Content-Type: application/json\r\nConnection: close\r\n", "%s", res.c_str());
}

inline void lfs_handle_list(struct mg_connection *c, struct mg_http_message *hm) {
    if (lfs_fs_locked) { mg_http_reply(c, 503, "Connection: close\r\n", "[]"); return; }
    
    char* b = (char*)malloc(512);
    if (!b) {
        mg_http_reply(c, 500, "Connection: close\r\n", "Out of Memory\n");
        return;
    }
    mg_http_get_var(&hm->query, "path", b, 256);
    mg_url_decode(b, strlen(b), b, 256, 0);
    
    String path = String(b);
    free(b);
    if (!path.startsWith("/")) path = "/" + path;
    if (path.length() > 1 && path.endsWith("/")) path.remove((unsigned int)path.length() - 1);

    JsonDocument doc;
    JsonArray arr = doc.to<JsonArray>();
    File root = getTargetFS(path)->open(getLocalPath(path).c_str());
    if (root && root.isDirectory()) {
        File file = root.openNextFile();
        while (file) {
            JsonObject obj = arr.add<JsonObject>();
            String fileName = String(file.name());
            obj["name"] = fileName;
            String fullPath = path;
            if (!fullPath.endsWith("/")) fullPath += "/";
            fullPath += fileName;
            obj["path"] = fullPath;
            obj["size"] = (uint32_t)file.size();
            obj["isDir"] = file.isDirectory();
            obj["mtime"] = (uint32_t)file.getLastWrite();
            file = root.openNextFile();
            yield(); 
        }
    }
    String res; serializeJson(doc, res);
    mg_http_reply(c, 200, "Content-Type: application/json\r\nConnection: close\r\n", "%s", res.c_str());
}

inline void lfs_handle_delete(struct mg_connection *c, struct mg_http_message *hm) {
    if (lfs_fs_locked) { mg_http_reply(c, 503, "", "BUSY"); return; }
    lfs_fs_locked = true;
    char path_raw[256] = "";
    mg_http_get_var(&hm->query, "path", path_raw, sizeof(path_raw));
    char path_buf[256];
    mg_url_decode(path_raw, strlen(path_raw), path_buf, sizeof(path_buf), 0);
    lfs_delete_recursive(String(path_buf));
    mg_http_reply(c, 200, "", "OK\n");
    lfs_fs_locked = false;
}

struct DownloadState {
    File f;
    uint8_t buf[16384]; // 16KB buffer per socket to conserve SRAM for parallel connections
    size_t buf_len;
    size_t buf_pos;
    uint32_t startTime;
    size_t totalBytes;
    size_t bytesSent;   // Track bytes sent in this range chunk
    size_t limitBytes;  // Total bytes to send for this range chunk
    
    // Profiling
    uint32_t totalReadTimeMs;
    uint32_t totalNetTimeMs;
    uint32_t readCount;
    uint32_t netCount;
};

static int lfs_active_download_channels = 0;

inline void download_stream_handler(struct mg_connection *c, int ev, void *ev_data) {
    if (ev == MG_EV_WRITE || ev == MG_EV_POLL) {
        DownloadState *ds = (DownloadState *)c->fn_data;
        if (ds && ds->f) {
            // Feed Mongoose's network buffer in small chunks to avoid massive memmove CPU penalties
            while (c->send.len < 8192) {
                if (ds->bytesSent >= ds->limitBytes) break; // Reached end of requested Range chunk

                if (ds->buf_pos >= ds->buf_len) {
                    if (!ds->f.available()) break; // EOF
                    uint32_t rt = millis();
                    ds->buf_len = ds->f.read(ds->buf, sizeof(ds->buf));
                    ds->totalReadTimeMs += (millis() - rt);
                    ds->readCount++;
                    ds->buf_pos = 0;
                    if (ds->buf_len == 0) break;
                }
                
                size_t to_send = ds->buf_len - ds->buf_pos;
                if (to_send > 4096) to_send = 4096;
                
                // Enforce chunk range boundary:
                if (ds->bytesSent + to_send > ds->limitBytes) {
                    to_send = ds->limitBytes - ds->bytesSent;
                }
                
                uint32_t nt = millis();
                mg_send(c, ds->buf + ds->buf_pos, to_send);
                ds->totalNetTimeMs += (millis() - nt);
                ds->netCount++;
                
                ds->buf_pos += to_send;
                ds->bytesSent += to_send;
            }
            
            if ((!ds->f.available() && ds->buf_pos >= ds->buf_len) || ds->bytesSent >= ds->limitBytes) {
                ds->f.close();
                delete ds;
                c->fn_data = NULL;
                c->is_draining = 1;

                if (lfs_active_download_channels > 0) lfs_active_download_channels--;
                LFS_DEBUG_PRINTF("[Transfer] Download channel finished. Remaining HTTP channels: %d\n", lfs_active_download_channels);
            }
        }
    } else if (ev == MG_EV_CLOSE) {
        DownloadState *ds = (DownloadState *)c->fn_data;
        if (ds) {
            if (ds->f) ds->f.close();
            delete ds;
            c->fn_data = NULL;

            if (lfs_active_download_channels > 0) lfs_active_download_channels--;
            LFS_DEBUG_PRINTF("[Transfer] Download channel closed. Remaining HTTP channels: %d\n", lfs_active_download_channels);
        }
    }
}

inline void lfs_handle_download(struct mg_connection *c, struct mg_http_message *hm) {
    if (lfs_fs_locked) { mg_http_reply(c, 503, "", "BUSY"); return; }
    
    char path_raw[256] = "";
    mg_http_get_var(&hm->query, "path", path_raw, sizeof(path_raw));
    char path_buf[256];
    mg_url_decode(path_raw, strlen(path_raw), path_buf, sizeof(path_buf), 0);
    
    File f = getTargetFS(String(path_buf))->open(getLocalPath(String(path_buf)).c_str(), "r");
    if (f) {

        struct mg_str *range_h = mg_http_get_header(hm, "Range");
        size_t range_start = 0;
        size_t range_end = f.size() - 1;
        bool is_range = false;

        if (range_h != NULL) {
            char range_buf[64];
            snprintf(range_buf, sizeof(range_buf), "%.*s", (int)range_h->len, range_h->buf);
            long long start = -1, end = -1;
            if (sscanf(range_buf, "bytes=%lld-%lld", &start, &end) == 2) {
                range_start = start;
                range_end = end;
                is_range = true;
            } else if (sscanf(range_buf, "bytes=%lld-", &start) == 1) {
                range_start = start;
                is_range = true;
            } else {
                LFS_DEBUG_PRINTF("[Transfer] Range header parse failed! Value: '%s'\n", range_buf);
            }
        } else {
            LFS_DEBUG_PRINTF("[Transfer] No Range header found in this request.\n");
        }

        size_t chunk_size = range_end - range_start + 1;
        time_t mtime = f.getLastWrite();

        lfs_active_download_channels++;
        LFS_DEBUG_PRINTF("[Transfer] New download request (Active HTTP Channels: %d)\n", lfs_active_download_channels);

        DownloadState *ds = new (std::nothrow) DownloadState();
        if (!ds) {
            LFS_DEBUG_PRINTF("[Transfer] ERROR: Out of memory allocating DownloadState (16KB) for '%s'!\n", path_buf);
            f.close();
            mg_http_reply(c, 500, "Connection: close\r\n", "Out of Memory\n");
            return;
        }

        if (is_range) {
            f.seek((uint32_t)range_start);
            mg_printf(c, "HTTP/1.1 206 Partial Content\r\n"
                         "Content-Type: application/octet-stream\r\n"
                         "Content-Length: %llu\r\n"
                         "Content-Range: bytes %llu-%llu/%llu\r\n"
                         "X-File-MTime: %llu\r\n"
                         "Connection: close\r\n\r\n", 
                         (uint64_t)chunk_size, (uint64_t)range_start, (uint64_t)range_end, (uint64_t)f.size(), (uint64_t)mtime);
            LFS_DEBUG_PRINTF("[Transfer] Starting Range stream to PC: %s (bytes %zu-%zu/%u)\n", path_buf, range_start, range_end, f.size());
        } else {
            mg_printf(c, "HTTP/1.1 200 OK\r\n"
                         "Content-Type: application/octet-stream\r\n"
                         "Content-Length: %llu\r\n"
                         "X-File-MTime: %llu\r\n"
                         "Connection: close\r\n\r\n", 
                         (uint64_t)f.size(), (uint64_t)mtime);
            LFS_DEBUG_PRINTF("[Transfer] Starting full download stream to PC: %s (%u bytes)\n", path_buf, f.size());
        }
        

        ds->f = f;
        ds->buf_len = 0;
        ds->buf_pos = 0;
        ds->startTime = millis();
        ds->totalBytes = f.size();
        ds->bytesSent = 0;
        ds->limitBytes = chunk_size;
        ds->totalReadTimeMs = 0;
        ds->totalNetTimeMs = 0;
        ds->readCount = 0;
        ds->netCount = 0;
        c->fn_data = ds;
        c->pfn = download_stream_handler;
    } else {
        mg_http_reply(c, 404, "", "Not Found\n");
    }
}

inline void lfs_handle_copy(struct mg_connection *c, struct mg_http_message *hm) {
    if (lfs_fs_locked) { mg_http_reply(c, 503, "", "BUSY"); return; }
    lfs_fs_locked = true;
    char old_b[256] = {0}, new_b[256] = {0};
    mg_http_get_var(&hm->query, "old", old_b, sizeof(old_b));
    mg_http_get_var(&hm->query, "new", new_b, sizeof(new_b));
    char old_path[256], new_path[256];
    mg_url_decode(old_b, strlen(old_b), old_path, sizeof(old_path), 0);
    mg_url_decode(new_b, strlen(new_b), new_path, sizeof(new_path), 0);
    lfs_copy_recursive(String(old_path), String(new_path));
    mg_http_reply(c, 200, "", "OK\n");
    lfs_fs_locked = false;
}

inline void lfs_handle_rename(struct mg_connection *c, struct mg_http_message *hm) {
    if (lfs_fs_locked) { mg_http_reply(c, 503, "", "BUSY"); return; }
    lfs_fs_locked = true;
    char old_b[256] = {0}, new_b[256] = {0};
    mg_http_get_var(&hm->query, "old", old_b, sizeof(old_b));
    mg_http_get_var(&hm->query, "new", new_b, sizeof(new_b));
    char old_path[256], new_path[256];
    mg_url_decode(old_b, strlen(old_b), old_path, sizeof(old_path), 0);
    mg_url_decode(new_b, strlen(new_b), new_path, sizeof(new_path), 0);
    if (getTargetFS(old_path)->rename(getLocalPath(old_path).c_str(), getLocalPath(new_path).c_str())) mg_http_reply(c, 200, "", "OK\n");
    else mg_http_reply(c, 500, "", "Fail\n");
    lfs_fs_locked = false;
}

inline void lfs_handle_mkdir(struct mg_connection *c, struct mg_http_message *hm) {
    char path_buf[256] = {0};
    mg_http_get_var(&hm->query, "path", path_buf, sizeof(path_buf));
    (getTargetFS(String(path_buf))->mkdir)(getLocalPath(String(path_buf)).c_str());
    mg_http_reply(c, 200, "", "OK\n");
}

inline void lfs_handle_reboot(struct mg_connection *c, struct mg_http_message *hm) {
    mg_http_reply(c, 200, "Connection: close\r\n", "Rebooting...\n");
    c->is_draining = 1; 
    lfs_reboot_pending = true;
}

// --- Main File Server handler function ---

static bool lfs_server_initialized = false;
static String g_upload_tmp_path = "";

inline void lfs_fn(struct mg_connection *c, int ev, void *ev_data) {
    static File g_singleUpload; 
    
    if (ev == MG_EV_HTTP_MSG) {
        struct mg_http_message *hm = (struct mg_http_message *) ev_data;

        // --- SECURITY CHECK (Skip for ping) ---
        if (!mg_match(hm->uri, mg_str("/api/ping"), NULL)) {
            if (!lfs_is_authorized(hm)) {
                mg_http_reply(c, 401, "Connection: close\r\n", "Incorrect Security Password\n");
                return;
            }
        }

        // --- 0. AUTO-DISCOVERY ---
        NetLog.setRemote(IPAddress(c->rem.addr.ip[0], c->rem.addr.ip[1], c->rem.addr.ip[2], c->rem.addr.ip[3]), 8124);

        if (mg_strcmp(hm->uri, mg_str("/api/ota")) == 0) {
            char offset_raw[32] = "0", total_raw[32] = "0";
            mg_http_get_var(&hm->query, "offset", offset_raw, sizeof(offset_raw));
            mg_http_get_var(&hm->query, "total", total_raw, sizeof(total_raw));
            uint64_t offset = strtoull(offset_raw, NULL, 10), total = strtoull(total_raw, NULL, 10);

            if (offset == 0) {
                LFS_DEBUG_PRINTF("[OTA] Starting Update! Total size: %llu bytes\n", total);
#ifdef ARDUINO
                Update.abort(); // Clear any stale state from a previous failed/aborted update
                if (!Update.begin(total)) {
                    char errBuf[160];
                    if (Update.getError() == UPDATE_ERROR_SIZE) {
                        snprintf(errBuf, sizeof(errBuf), 
                                 "OTA Fail: Compiled binary size (%llu bytes) exceeds partition CSV limit!\n", 
                                 total);
                    } else {
                        snprintf(errBuf, sizeof(errBuf), "OTA Fail: %s (%llu bytes)\n", 
                                 Update.errorString(), total);
                    }
                    mg_http_reply(c, 500, "", "%s", errBuf);
                    return;
                }
#endif
            }
            lfs_last_transfer_event = millis();
#ifdef ARDUINO
            if (hm->body.len > 0) Update.write((uint8_t *)hm->body.buf, hm->body.len);
            if (offset + hm->body.len >= total) {
                if (Update.end(true)) {
                    mg_http_reply(c, 200, "Connection: close\r\n", "OTA Success\n");
                    c->is_draining = 1; lfs_reboot_pending = true;
                } else {
                    char errBuf[128];
                    snprintf(errBuf, sizeof(errBuf), "OTA End Fail: %s\n", Update.errorString());
                    mg_http_reply(c, 500, "", "%s", errBuf);
                }
            } else mg_http_reply(c, 200, "", "OK\n");
#else
            mg_http_reply(c, 200, "", "OK (Simulated OTA)\n");
#endif
            return;
        }
        
        if (mg_strcmp(hm->uri, mg_str("/api/upload")) == 0) {
            char path_raw[256] = "", offset_raw[32] = "0", total_raw[32] = "0", mtime_raw[32] = "0";
            mg_http_get_var(&hm->query, "path", path_raw, sizeof(path_raw));
            mg_http_get_var(&hm->query, "offset", offset_raw, sizeof(offset_raw));
            mg_http_get_var(&hm->query, "total", total_raw, sizeof(total_raw));
            mg_http_get_var(&hm->query, "mtime", mtime_raw, sizeof(mtime_raw));
            char path_buf[256]; mg_url_decode(path_raw, strlen(path_raw), path_buf, sizeof(path_buf), 0);
            uint64_t offset = strtoull(offset_raw, NULL, 10), total = strtoull(total_raw, NULL, 10);
            uint64_t mtime = strtoull(mtime_raw, NULL, 10);

            if (offset == 0) { 
                if (g_singleUpload) g_singleUpload.close(); 
                lfs_create_dirs(path_buf);
                // Use fixed suffix to avoid collision with external .tmp files
                char tmp[300]; 
                snprintf(tmp, sizeof(tmp), "%s.tmp.4691", path_buf);
                g_upload_tmp_path = String(tmp);
                g_singleUpload = getTargetFS(path_buf)->open(getLocalPath(g_upload_tmp_path).c_str(), "w");
            }
            lfs_last_transfer_event = millis();
            if (g_singleUpload) {
                bool writeError = false;
                if (hm->body.len > 0) {
                    size_t w = g_singleUpload.write((uint8_t *)hm->body.buf, hm->body.len);
                    if (w != hm->body.len) writeError = true;
                }
                
                if (writeError) {
                    g_singleUpload.close();
                    if (g_upload_tmp_path.length() > 0) {
                        getTargetFS(path_buf)->remove(getLocalPath(g_upload_tmp_path).c_str());
                        g_upload_tmp_path = "";
                    }
                    mg_http_reply(c, 507, "Content-Type: text/plain\r\n", "Insufficient Storage\n");
                    return;
                }

                if (offset + hm->body.len >= total) {
                    g_singleUpload.close(); 
                    
                    if (getTargetFS(path_buf)->exists(getLocalPath(path_buf).c_str())) {
                        getTargetFS(path_buf)->remove(getLocalPath(path_buf).c_str());
                    }
                    if (g_upload_tmp_path.length() > 0) {
                        bool rnOk = getTargetFS(path_buf)->rename(getLocalPath(g_upload_tmp_path).c_str(), getLocalPath(path_buf).c_str()); 
                        g_upload_tmp_path = "";
                        
                        if (!rnOk) {
                            getTargetFS(path_buf)->remove(getLocalPath(path_buf).c_str());
                            mg_http_reply(c, 500, "Content-Type: text/plain\r\n", "Rename Err\n");
                            return;
                        }
                    }

                    if (mtime > 0) {
#ifndef _WIN32
                        lfs_set_utime(String(path_buf), (time_t)mtime);
#else
                        struct _utimbuf new_times;
                        new_times.actime = mtime;
                        new_times.modtime = mtime;
                        _utime(getLocalPath(path_buf).c_str(), &new_times);
#endif
                    }
                }
                mg_http_reply(c, 200, "", "OK\n");
            } else {
                mg_http_reply(c, 507, "Content-Type: text/plain\r\n", "Cannot create file: Insufficient Storage\n");
            }
            return;
        }

        if (mg_match(hm->uri, mg_str("/api/ping"), NULL))      lfs_handle_ping(c, hm);
        else if (mg_match(hm->uri, mg_str("/api/info"), NULL)) lfs_handle_info(c, hm);
        else if (mg_match(hm->uri, mg_str("/api/list"), NULL)) lfs_handle_list(c, hm);
        else if (mg_match(hm->uri, mg_str("/api/delete"), NULL)) lfs_handle_delete(c, hm);
        else if (mg_match(hm->uri, mg_str("/api/download"), NULL)) lfs_handle_download(c, hm);
        else if (mg_match(hm->uri, mg_str("/api/copy"), NULL))   lfs_handle_copy(c, hm);
        else if (mg_match(hm->uri, mg_str("/api/rename"), NULL)) lfs_handle_rename(c, hm);
        else if (mg_match(hm->uri, mg_str("/api/mkdir"), NULL))  lfs_handle_mkdir(c, hm);
        else if (mg_match(hm->uri, mg_str("/api/reboot"), NULL)) lfs_handle_reboot(c, hm);
        else if (mg_match(hm->uri, mg_str("/api/time"), NULL)) {
            char t_raw[32] = "0";
            mg_http_get_var(&hm->query, "t", t_raw, sizeof(t_raw));
            uint64_t pc_time = strtoull(t_raw, NULL, 10);
            if (pc_time > 0) {
#ifndef _WIN32
                time_t esp_now;
                time(&esp_now);
                struct tm esp_tm;
                localtime_r(&esp_now, &esp_tm);
                
                if (esp_tm.tm_year + 1900 < 2020) {
                    // 1. Extract the offset in seconds
                    char tz_raw[32] = "0";
                    mg_http_get_var(&hm->query, "tz", tz_raw, sizeof(tz_raw));
                    int offset = atoi(tz_raw);
                    
                    // 2. Construct POSIX TZ string (e.g. UTC-1 for +3600)
                    char tzStr[32];
                    int h = abs(offset) / 3600;
                    int m = (abs(offset) % 3600) / 60;
                    if (m == 0) snprintf(tzStr, sizeof(tzStr), "UTC%s%d", (offset > 0) ? "-" : "+", h);
                    else snprintf(tzStr, sizeof(tzStr), "UTC%s%d:%02d", (offset > 0) ? "-" : "+", h, m);
                    
                    // 3. Set global timezone and UTC system time
                    setenv("TZ", tzStr, 1);
                    tzset();
                    
                    struct timeval tv;
                    tv.tv_sec = (time_t)pc_time; // Pure UTC
                    tv.tv_usec = 0;
                    settimeofday(&tv, NULL);
                }
#else
#endif
                mg_http_reply(c, 200, "Content-Type: text/plain\r\nConnection: close\r\n", "OK\n");
            } else {
                mg_http_reply(c, 400, "Connection: close\r\n", "Invalid Time\n");
            }
        }
        else mg_http_reply(c, 404, "", "Not Found\n");
    }
}

inline void initLFSFileServer() {
    security_password = master_password;
    mg_log_set(MG_LL_ERROR);

    bool isReady = true;
#ifdef ARDUINO
    isReady = (WiFi.status() == WL_CONNECTED);
    if (!LittleFS.begin(false) || LittleFS.totalBytes() == 0) {
        LFS_DEBUG_PRINTLN("[LFS] WARNING: LittleFS is not mounted or has 0 capacity!");
    }
#endif
    if (!isReady) return;

#ifdef ARDUINO
    if (MDNS.begin("esp32wrangler")) {
        MDNS.addService("http", "tcp", 8123);
    } else {
        LFS_DEBUG_PRINTLN("[mDNS] ERROR: Failed to initialize MDNS!");
    }
#endif

    mg_mgr_init(&lfs_mgr);
    mg_mdns_listen(&lfs_mgr, NULL, NULL);

    if (mg_http_listen(&lfs_mgr, lfs_listen_on, lfs_fn, NULL) == NULL) {
        LFS_DEBUG_PRINTLN("[LFS] Server Socket Error!");
    } else {
        LFS_DEBUG_PRINTF("[LFS] Wrangler Server Ready on %s\r\n", lfs_listen_on);
        lfs_server_initialized = true;
    }
}

inline void pollLFSFileServer() {
    if (!lfs_server_initialized) return;

    NetLog.flushTimed();
    
    // Hyper-poll Mongoose to forcefully saturate the lwIP TCP window!
    for (int i = 0; i < 10; i++) {
        mg_mgr_poll(&lfs_mgr, 0); 
    }
    
    // Auto-reset transfer active flag after 500ms of inactivity
    lfs_transfer_active = (millis() - lfs_last_transfer_event < 500);

    if (lfs_reboot_pending) {
        lfs_reboot_pending = false; 
        uint32_t t = millis();
        while (millis() - t < 100) { mg_mgr_poll(&lfs_mgr, 1); yield(); }
        ESP.restart();
    }
}

inline void yieldAndPollFileServer() {
    pollLFSFileServer();
    yield();
}

inline void delayAndPollFileServer(uint32_t ms) {
    if (ms == 0) {
        yieldAndPollFileServer();
        return;
    }
    uint32_t start = millis();
    while (millis() - start < ms) {
        yieldAndPollFileServer();
        uint32_t remaining = ms - (millis() - start);
        delay(remaining > 10 ? 10 : remaining);
    }
}
