namespace ESP32_Wrangler.Models
{
    public class EspChipInfo
    {
        public string Model { get; set; } = "Unknown ESP32";
        public uint ModelEnumId { get; set; } = 0;
        public int Cores { get; set; } = 0;
        public int Revision { get; set; } = 0;
        public long FlashSizeBytes { get; set; } = 0;

        public string FlashSizeString => FlashSizeBytes switch
        {
            >= 1024 * 1024 * 1024 => $"{FlashSizeBytes / (1024.0 * 1024.0 * 1024.0):0.#} GB",
            >= 1024 * 1024 => $"{FlashSizeBytes / (1024.0 * 1024.0):0.#} MB",
            >= 1024 => $"{FlashSizeBytes / 1024.0:0.#} KB",
            > 0 => $"{FlashSizeBytes} B",
            _ => "Unknown"
        };

        public string ToDebugString()
        {
            return $"[CHIP INFO] Model: {Model} | Model ID: {ModelEnumId} | Cores: {Cores} | Rev: {Revision} | Flash: {FlashSizeString}";
        }

        public static string GetChipName(uint chipId)
        {
            return chipId switch
            {
                0 => "ESP32",
                1 => "ESP32",
                2 => "ESP32-S2",
                5 => "ESP32-C3",
                9 => "ESP32-S3",
                12 => "ESP32-C2",
                13 => "ESP32-C6",
                16 => "ESP32-H2",
                18 => "ESP32-P4",
                _ => $"Unknown Chip (ID: {chipId})"
            };
        }

        public static uint? GetEnumIdFromModelName(string? modelName)
        {
            if (string.IsNullOrWhiteSpace(modelName)) return null;
            string upper = modelName.ToUpperInvariant();
            if (upper.Contains("S3")) return 9;
            if (upper.Contains("C3")) return 5;
            if (upper.Contains("S2")) return 2;
            if (upper.Contains("C6")) return 13;
            if (upper.Contains("C2")) return 12;
            if (upper.Contains("H2")) return 16;
            if (upper.Contains("P4")) return 18;
            if (upper.Contains("ESP32")) return 0;
            return null;
        }
    }
}
