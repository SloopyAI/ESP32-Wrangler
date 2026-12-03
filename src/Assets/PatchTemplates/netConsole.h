#pragma once
#include <Arduino.h>

#ifndef ENABLE_COMMS_DEBUG
  #define ENABLE_COMMS_DEBUG 0
#endif

#ifdef ARDUINO
  #include <WiFi.h>
  #include <WiFiUdp.h>
#else
  // --- Win32 Socket for Simulator (Isolated from clashes) ---
  #if defined(_WIN32)
    #pragma comment(lib, "ws2_32.lib")
    
    // We manually declare only what we need to avoid clashing with Raylib/LGFX/Mongoose shims
    extern "C" {
        #ifdef s_addr
          #undef s_addr
        #endif
        struct sim_in_addr { union { struct { uint8_t b1, b2, b3, b4; } s_un_b; uint32_t s_addr; } s_un; };
        struct sim_sockaddr_in { short sin_family; uint16_t sin_port; struct sim_in_addr sin_addr; char sin_zero[8]; };
        
        #ifndef AF_INET
          #define AF_INET 2
        #endif
        #ifndef SOCK_DGRAM
          #define SOCK_DGRAM 2
        #endif
        #ifndef IPPROTO_UDP
          #define IPPROTO_UDP 17
        #endif
        #ifndef INVALID_SOCKET
          #define INVALID_SOCKET (uintptr_t)(~0)
        #endif

        __declspec(dllimport) uintptr_t __stdcall socket(int af, int type, int protocol);
        __declspec(dllimport) int __stdcall closesocket(uintptr_t s);
        __declspec(dllimport) int __stdcall sendto(uintptr_t s, const char* buf, int len, int flags, const struct sockaddr* to, int tolen);
        __declspec(dllimport) uint16_t __stdcall htons(uint16_t hostshort);
    }
    // Restore the s_addr macro for Mongoose compatibility
    #ifndef s_addr
      #define s_addr S_un.S_addr
    #endif
  #endif
#endif

// --- INTERNAL CAPTURE ---
// We grab a reference to the REAL hardware serial before we redefine the word 'Serial'.
namespace NetConsoleInternal {
    inline auto& RealSerial = Serial;
}

class NetConsoleProxy : public Stream {
private:
    #ifdef ARDUINO
    WiFiUDP _udp;
    #else
    uintptr_t _winSocket = INVALID_SOCKET;
    #endif

    // --- Arena Buffer (Setup Boot Log) ---
    static const size_t ARENA_SIZE = 65536; // 64KB Setup Arena
    char* _arenaBuffer = nullptr;
    size_t _arenaHead = 0;
    bool _arenaActive = false;
    bool _arenaOverflowed = false;
    bool _pendingArenaDump = false;
    uint32_t _arenaDumpTime = 0;

    IPAddress _remoteIP;
    uint16_t _port = 0;
    bool _enabled = false;

    // --- Line Buffering ---
    char _localBuffer[512];
    size_t _localIdx = 0;
    uint32_t _lastWriteTime = 0;
    bool _lastCharWasCR = false;

    void addToArena(uint8_t c) {
        if (!_arenaActive || !_arenaBuffer) return;
        
        if (_arenaHead < ARENA_SIZE) {
            _arenaBuffer[_arenaHead++] = (char)c;
        } else {
            if (!_arenaOverflowed) {
                _arenaOverflowed = true;
                const char* warn = "\n--- 64K ARENA OVERFLOW ---\n";
                size_t len = strlen(warn);
                if (ARENA_SIZE > len) {
                    memcpy(&_arenaBuffer[ARENA_SIZE - len], warn, len);
                }
            }
        }
    }

    void dumpArenaAndDestroy() {
        if (!_enabled || _remoteIP[0] == 0) return;

        if (_arenaActive && _arenaBuffer && _arenaHead > 0) {
            // Send the entire arena over UDP in chunks, strictly respecting newline boundaries!
            size_t bytesSent = 0;
            while (bytesSent < _arenaHead) {
                size_t toSend = _arenaHead - bytesSent;
                if (toSend > 1024) {
                    toSend = 1024;
                    // Walk backwards to find the nearest newline so we don't slice a word in half
                    size_t safeSlice = toSend;
                    while (safeSlice > 0 && _arenaBuffer[bytesSent + safeSlice - 1] != '\n') {
                        safeSlice--;
                    }
                    // Only apply the safe slice if we actually found a newline
                    if (safeSlice > 0) {
                        toSend = safeSlice;
                    }
                }
                
                sendRaw(&_arenaBuffer[bytesSent], (int)toSend);
                bytesSent += toSend;
                delay(2); // Yield to network stack to prevent packet loss
            }
        }

        // ----------------------------------------------------
        // THE KILL SWITCH: Destroy the Arena and free the 64KB
        // ----------------------------------------------------
        if (_arenaBuffer) {
            free(_arenaBuffer);
            _arenaBuffer = nullptr;
            _arenaActive = false;
            _arenaHead = 0;
        }
    }

    void sendRaw(const char* data, int len = -1) {
        if (!_enabled || !data) return;
        if (len == -1) len = (int)strlen(data);
        if (len <= 0) return;

        #ifdef ARDUINO
        if (WiFi.status() == WL_CONNECTED) {
            _udp.beginPacket(_remoteIP, _port);
            _udp.write((const uint8_t*)data, len);
            int success = _udp.endPacket();
            if (success == 0) {
#if ENABLE_COMMS_DEBUG
                NetConsoleInternal::RealSerial.printf("[NetConsole] UDP Send Failed! IP: %s\n", _remoteIP.toString().c_str());
#endif
            }
        }
        #else
        if (_winSocket != INVALID_SOCKET) {
            struct sim_sockaddr_in addr;
            memset(&addr, 0, sizeof(addr));
            addr.sin_family = AF_INET;
            addr.sin_port = htons(_port);
            addr.sin_addr.s_un.s_un_b.b1 = _remoteIP[0];
            addr.sin_addr.s_un.s_un_b.b2 = _remoteIP[1];
            addr.sin_addr.s_un.s_un_b.b3 = _remoteIP[2];
            addr.sin_addr.s_un.s_un_b.b4 = _remoteIP[3];
            
            int res = sendto(_winSocket, data, len, 0, (const struct sockaddr*)&addr, sizeof(addr));
            if (res < 0) {
#if ENABLE_COMMS_DEBUG
                NetConsoleInternal::RealSerial.print("[NetConsole] UDP sendto failed!\n");
#endif
            }
        }
        #endif
    }

public:
    NetConsoleProxy() {
        // Allocate the 64KB Arena exactly once on boot
        _arenaBuffer = (char*)malloc(ARENA_SIZE);
        if (_arenaBuffer) {
            _arenaActive = true;
        } else {
#if ENABLE_COMMS_DEBUG
            NetConsoleInternal::RealSerial.print("[NetConsole] FATAL: Failed to allocate 64KB Arena!\n");
#endif
        }
        _arenaHead = 0;
        _arenaOverflowed = false;
        _pendingArenaDump = false;
        _arenaDumpTime = 0;
        _enabled = false;
        _localIdx = 0;
        _lastWriteTime = 0;
        _lastCharWasCR = false;
    }

    ~NetConsoleProxy() {
        if (_arenaBuffer) free(_arenaBuffer);
        #ifndef ARDUINO
        if (_winSocket != INVALID_SOCKET) closesocket(_winSocket);
        #endif
    }

    // Setup the remote target (Usually called by lfsFileServer when a client connects)
    void setRemote(IPAddress ip, uint16_t port = 8124) {
        bool firstConnect = (!_enabled && (port != 0));
        
        _remoteIP = ip;
        _port = port;
        _enabled = (port != 0);

        #ifdef ARDUINO
        if (firstConnect) _udp.begin(8125); // Use a fixed outbound port to ensure socket health
        #else
        if (_enabled && _winSocket == INVALID_SOCKET) {
            _winSocket = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
#if ENABLE_COMMS_DEBUG
            NetConsoleInternal::RealSerial.print("\r\n[NetConsole] Simulator Link Established.\r\n");
#endif
        }
        #endif

        if (firstConnect) {
#if ENABLE_COMMS_DEBUG
            NetConsoleInternal::RealSerial.printf("\r\n[NetConsole] Target set to %s:%u - Logs starting...\r\n", ip.toString().c_str(), port);
#endif
            _pendingArenaDump = true;
            _arenaDumpTime = millis() + 50; // Give PC 50ms to bind its UDP socket before dumping
        }
    }

    // OVERRIDE BULK WRITE (to prevent bypass)
    size_t write(const uint8_t *buffer, size_t size) override {
        size_t n = 0;
        while (size--) n += write(*buffer++);
        return n;
    }

    // --- The "Magic" write hook ---
    size_t write(uint8_t c) override {
        // 1. Store in the 64KB Boot Arena (if it hasn't been destroyed yet)
        if (_arenaActive) {
            addToArena(c);
        }

        // 2. Pass through to physical USB (with CR injection for LF to prevent putty staircasing)
        if (c == '\n' && !_lastCharWasCR) {
            NetConsoleInternal::RealSerial.write('\r');
        }
        NetConsoleInternal::RealSerial.write(c);
        _lastCharWasCR = (c == '\r');

        // 3. Buffer internally
        _localBuffer[_localIdx++] = (char)c;
        _lastWriteTime = millis();

        // 4. Send on newline or if buffer is full
        if (c == '\n' || _localIdx >= 512) {
            flushLocal();
        }

        return 1;
    }

    void flushLocal() {
        if (_enabled && _localIdx > 0) {
            sendRaw(_localBuffer, (int)_localIdx);
        }
        _localIdx = 0; // Always reset to prevent memory corruption
    }

    // Call this in the main loop to flush "hanging" text (like dots) after a timeout
    void flushTimed() {
        if (_pendingArenaDump && millis() >= _arenaDumpTime) {
            _pendingArenaDump = false;
            dumpArenaAndDestroy();
        }

        if (_enabled && _localIdx > 0 && (millis() - _lastWriteTime > 100)) {
            flushLocal();
        }
    }

    // --- Stream Proxying (Pass-through to real hardware) ---
    int available() override { 
        return NetConsoleInternal::RealSerial.available(); 
    }
    int read() override { 
        return NetConsoleInternal::RealSerial.read(); 
    }
    int peek() override { 
        return NetConsoleInternal::RealSerial.peek(); 
    }
    
    #ifdef ARDUINO
    void flush() override { NetConsoleInternal::RealSerial.flush(); }
    #else
    void flush() { }
    #endif

    void begin(unsigned long baud) {
        NetConsoleInternal::RealSerial.begin(baud);
    }

    // --- PROXY BOOLEAN OVERRIDE ---
    // This allows `if (Serial)` to compile and always returns true safely
    operator bool() const {
        return true;
    }

    // Forwarding the S3-specific Serial timeout to the hardware.
    // This is required to prevent our Log Proxy from blocking the CPU on cold-boots 
    // where no Serial Monitor is connected to the USB cable.
    void setTxTimeoutMs(unsigned long timeout) {
        #if defined(ARDUINO) && (ARDUINO_USB_CDC_ON_BOOT == 1)
        NetConsoleInternal::RealSerial.setTxTimeoutMs(timeout);
        #endif
    }
};

// Create the global instance using C++17 'inline' to avoid multi-definition errors
inline NetConsoleProxy NetLog;

// --- THE HIJACK ---
#ifdef Serial
  #undef Serial
#endif
#define Serial NetLog
