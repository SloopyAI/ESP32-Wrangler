using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Media;

namespace ESP32_Wrangler.Models
{
    public enum MemoryRegionType
    {
        Flash,          // .flash.text, .flash.rodata (stored in SPI flash)
        InternalDram,   // .dram0.data, .dram0.bss (eats scarce internal SRAM)
        InternalIram,   // .iram0.text (loaded from flash into fast internal SRAM)
        Rtc             // .rtc.data, .rtc.text (deep sleep memory)
    }

    public class MapSymbolItem
    {
        public string Name { get; set; } = "";
        public string DemangledName { get; set; } = "";
        public long Address { get; set; }
        public long Size { get; set; }
        public MemoryRegionType Region { get; set; }

        public string SizeFormatted => Size >= 1024 ? $"{Size / 1024.0:F1} KB" : $"{Size} B";
        public string AddressHex => $"0x{Address:X8}";
    }

    public class MapObjectItem
    {
        public string ObjectFileName { get; set; } = ""; // e.g. "lv_btn.c.o", "main.cpp.o"
        public string ArchiveName { get; set; } = "";    // e.g. "liblvgl.a", "libFrameworkArduino.a"
        public string SubGroup { get; set; } = "";       // e.g. "Widgets", "Fonts", "App"
        public long FlashBytes { get; set; }
        public long DramBytes { get; set; }
        public long IramBytes { get; set; }
        public long RamBytes => DramBytes + IramBytes;
        public List<MapSymbolItem> Symbols { get; set; } = new();

        public string DisplayName => ObjectFileName;
        public string FlashFormatted => FlashBytes >= 1024 ? $"{FlashBytes / 1024.0:F1} KB" : $"{FlashBytes} B";
        public string RamFormatted => (DramBytes + IramBytes) >= 1024 ? $"{(DramBytes + IramBytes) / 1024.0:F1} KB" : $"{(DramBytes + IramBytes)} B";
        public string DramFormatted => DramBytes >= 1024 ? $"{DramBytes / 1024.0:F1} KB" : $"{DramBytes} B";
        public string IramFormatted => IramBytes >= 1024 ? $"{IramBytes / 1024.0:F1} KB" : $"{IramBytes} B";
        public string TooltipText => ESP32_Wrangler.Services.FirmwareObjectCatalog.GetTooltip(this);
    }

    public class MapSubsystemGroup
    {
        public string DisplayName { get; set; } = "";    // e.g. "Graphics: LVGL", "WiFi Core"
        public string CategoryKey { get; set; } = "";
        public long FlashBytes { get; set; }
        public double FlashPercent { get; set; }
        public long DramBytes { get; set; }
        public double DramPercent { get; set; }
        public long IramBytes { get; set; }
        public string QuickNotes { get; set; } = "";
        public ObservableCollection<MapObjectItem> Objects { get; set; } = new();

        public string FlashFormatted => FlashBytes >= 1024 ? $"{FlashBytes / 1024.0:F1} KB" : $"{FlashBytes} B";
        public string RamFormatted => (DramBytes + IramBytes) >= 1024 ? $"{(DramBytes + IramBytes) / 1024.0:F1} KB" : $"{(DramBytes + IramBytes)} B";
        public string DramFormatted => DramBytes >= 1024 ? $"{DramBytes / 1024.0:F1} KB" : $"{DramBytes} B";
        public string IramFormatted => IramBytes >= 1024 ? $"{IramBytes / 1024.0:F1} KB" : $"{IramBytes} B";
        public string FileCountText => $"{Objects.Count} file{(Objects.Count == 1 ? "" : "s")}";
    }

    public class MapAnalysisReport
    {
        public string MapFilePath { get; set; } = "";
        public DateTime BuildTimestamp { get; set; }
        public string ChipVariant { get; set; } = "ESP32";    // e.g. "ESP32-S3 (Xtensa)", "ESP32-C3 (RISC-V)"
        public bool HasPsram { get; set; }
        public long TotalFlashBytes { get; set; }
        public long TotalInternalDramBytes { get; set; }
        public long TotalInternalIramBytes { get; set; }
        public long TotalInternalSramBytes => TotalInternalDramBytes + TotalInternalIramBytes;
        public long PartitionCapacityBytes { get; set; } = 3L * 1024 * 1024; // Default fallback: 3MB
        public long TotalSramCapacityBytes { get; set; } = 384L * 1024;      // Default fallback: 384KB
        public ObservableCollection<MapSubsystemGroup> Subsystems { get; set; } = new();
        public List<string> Recommendations { get; set; } = new();

        public double FlashUsagePercent => PartitionCapacityBytes > 0 ? Math.Min(100.0, (TotalFlashBytes / (double)PartitionCapacityBytes) * 100.0) : 0.0;
        public double SramUsagePercent => TotalSramCapacityBytes > 0 ? Math.Min(100.0, (TotalInternalSramBytes / (double)TotalSramCapacityBytes) * 100.0) : 0.0;

        public string FlashSummaryText => PartitionCapacityBytes > 0 
            ? $"{TotalFlashBytes / 1024.0:F1} KB / {PartitionCapacityBytes / 1024.0:F0} KB ({FlashUsagePercent:F1}%)" 
            : $"{TotalFlashBytes / 1024.0:F1} KB";

        public string SramSummaryText => TotalSramCapacityBytes > 0 
            ? $"{TotalInternalSramBytes / 1024.0:F1} KB / {TotalSramCapacityBytes / 1024.0:F0} KB ({SramUsagePercent:F1}%)" 
            : $"{TotalInternalSramBytes / 1024.0:F1} KB";
    }
}
