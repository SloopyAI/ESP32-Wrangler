#pragma once

#include <Arduino.h>

#define MAX_BACKTRACE 16
#define CRASH_MAGIC 0xDEADBEEF

struct CrashData {
    uint32_t magic;
    uint32_t backtrace[MAX_BACKTRACE];
    int count;
    uint32_t diag[4];     // Internal Panic Info
    char task_name[16];   // Name of the crashing task
    uint32_t core_id;     // CPU Core (0 or 1)
};

#ifndef _WIN32
// ==========================================
// --- ESP32 HARDWARE IMPLEMENTATION ---
// ==========================================
#include <esp_debug_helpers.h>
#include <esp_system.h>
#include <netConsole.h>
#include <freertos/FreeRTOS.h>
#include <freertos/task.h>

// This memory survives a software reboot (Crash)
RTC_NOINIT_ATTR extern CrashData last_crash;

extern "C" void __real_esp_panic_handler(void* info);

extern "C" inline void IRAM_ATTR __wrap_esp_panic_handler(void* info) {
    static bool in_panic = false;
    if (in_panic) return;
    in_panic = true;

    if (last_crash.magic != CRASH_MAGIC) {
        last_crash.magic = CRASH_MAGIC;
        last_crash.diag[0] = 0; last_crash.diag[1] = 0;
        last_crash.diag[2] = 0; last_crash.diag[3] = 0;
    }
    
    // 1. Capture Diagnostics from info struct (only if not already set by __wrap_abort)
    if (info && last_crash.diag[2] == 0) {
        uint32_t* raw = (uint32_t*)info;
        last_crash.diag[0] = raw[0]; // Core
        // Capture the actual faulting address from hardware
        uint32_t vaddr;
        asm volatile("rsr %0, excvaddr" : "=a"(vaddr));
        last_crash.diag[1] = vaddr;  
        last_crash.diag[2] = raw[2]; // Reason string pointer
        last_crash.diag[3] = raw[3]; // Desc string pointer
    }

    // 2. Hardware-Level Identification (Xtensa LX7)
    // GCC emits BREAK 1,1 for integer divide-by-zero, which sets bit 3 of DEBUGCAUSE.
    {
        uint32_t debugcause;
        asm volatile("rsr %0, debugcause" : "=a"(debugcause));
        if (debugcause & (1 << 3)) { 
            last_crash.diag[2] = (uint32_t)"Integer Divide By Zero";
            last_crash.diag[3] = 0;
        }
    }

    // 2. Capture Task Context
    int core = xPortGetCoreID();
    TaskHandle_t task = xTaskGetCurrentTaskHandle();
    const char* name = (task) ? pcTaskGetName(task) : "Unknown";
    if (name) {
        int i = 0;
        for(; i < 15 && name[i]; i++) last_crash.task_name[i] = name[i];
        last_crash.task_name[i] = '\0';
    }
    last_crash.core_id = core;

    // 3. Deep Stack Scan
    // Brute-force scan of the stack for return addresses in the 0x42...... range.
    esp_backtrace_frame_t frame;
    esp_backtrace_get_start(&frame.pc, &frame.sp, &frame.next_pc);
    
    int count = 0;
    last_crash.backtrace[count++] = frame.pc;
    uint32_t* sp_ptr = (uint32_t*)frame.sp;
    for (int j = 0; j < 128 && count < MAX_BACKTRACE; j++) {
        uint32_t val = sp_ptr[j];
        if ((val & 0xFF000000) == 0x42000000) last_crash.backtrace[count++] = val;
    }
    last_crash.count = count;

    in_panic = false;
    __real_esp_panic_handler(info);
}

extern "C" void __real_abort();
extern "C" inline void IRAM_ATTR __wrap_abort() {
    last_crash.magic = CRASH_MAGIC;
    last_crash.diag[0] = 0; last_crash.diag[1] = 0;
    last_crash.diag[2] = (uint32_t)"Software Abort";
    last_crash.diag[3] = 0;
    __real_abort();
}

inline void initCrashReporter() { }

inline void checkAndReportCrash() {
    esp_reset_reason_t reason = esp_reset_reason();
    
    if (reason == ESP_RST_PANIC || reason == ESP_RST_WDT || reason == ESP_RST_INT_WDT || reason == ESP_RST_TASK_WDT || last_crash.magic == CRASH_MAGIC) {
        Serial.println("\n--- [WRANGLER CRASH RECOVERY] ---");
        
        const char* name = "Software Abort"; 
        const char* desc = "Panic triggered by code.";

        if (reason == ESP_RST_WDT || reason == ESP_RST_INT_WDT || reason == ESP_RST_TASK_WDT) {
            name = "Watchdog Timeout";
            desc = "Hardware watchdog triggered.";
        } else {
            // Restore strings from saved RTC pointers (RODATA/DROM range)
            if ((last_crash.diag[2] & 0xF0000000) == 0x30000000) name = (const char*)last_crash.diag[2];
            if ((last_crash.diag[3] & 0xF0000000) == 0x30000000) desc = (const char*)last_crash.diag[3];
        }

        Serial.printf("Reason: %s (%s)\n", name, desc);
        Serial.printf("Task: %s (Core %d)\n", last_crash.task_name, (int)last_crash.core_id);
        Serial.printf("Diag: %d, 0x%08x\n", (int)last_crash.diag[0], last_crash.diag[1]);
        
        if (last_crash.magic == CRASH_MAGIC) {
            Serial.printf("Captured %d addresses:\n", last_crash.count);
            for (int i = 0; i < last_crash.count; i++) {
                uint32_t addr = last_crash.backtrace[i];
                if ((addr >> 28) == 0x8) addr = (addr & 0x7FFFFFFF) | 0x40000000;
                Serial.printf("0x%08x ", addr);
            }
            Serial.println();
        }
        
        Serial.println("--- [END RECOVERY] ---\n");
    }
    
    last_crash.magic = 0; 
}

#else
// ==========================================
// --- WIN32 SIMULATOR SHIMS ---
// ==========================================
inline void initCrashReporter() { }
inline void checkAndReportCrash() { }
#endif
