using System;
using System.IO;
using ESP32_Wrangler.Models;

namespace ESP32_Wrangler.Services
{
    /// <summary>
    /// Parses ESP-IDF firmware binary headers (.bin) to extract target ESP32 chip family IDs
    /// and validate compatibility against connected hardware before flashing.
    /// </summary>
    public static class FirmwareHeaderParser
    {
        public const byte ESP_IMAGE_HEADER_MAGIC = 0xE9;

        /// <summary>
        /// Reads the 24-byte ESP image header from a binary stream and extracts the 16-bit chip ID at offset 12.
        /// </summary>
        public static bool TryReadTargetChipId(Stream stream, out uint chipId, out string errorMessage)
        {
            chipId = 0;
            errorMessage = "";

            byte[] header = new byte[24];
            int read = 0;
            while (read < 24)
            {
                int bytes = stream.Read(header, read, 24 - read);
                if (bytes <= 0) break;
                read += bytes;
            }

            if (read < 24)
            {
                errorMessage = $"Binary header is too short ({read} bytes, expected at least 24 bytes).";
                return false;
            }

            if (header[0] != ESP_IMAGE_HEADER_MAGIC)
            {
                errorMessage = $"Invalid firmware image magic byte: 0x{header[0]:X2} (expected 0xE9).";
                return false;
            }

            // Offset 12 (0x0C): uint16_t chip_id in little-endian
            chipId = BitConverter.ToUInt16(header, 12);
            return true;
        }

        public static bool TryReadTargetChipId(string binFilePath, out uint chipId, out string errorMessage)
        {
            if (!File.Exists(binFilePath))
            {
                chipId = 0;
                errorMessage = $"Firmware binary file not found: {binFilePath}";
                return false;
            }

            try
            {
                using (var fs = new FileStream(binFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    return TryReadTargetChipId(fs, out chipId, out errorMessage);
                }
            }
            catch (Exception ex)
            {
                chipId = 0;
                errorMessage = $"Failed to read firmware binary header: {ex.Message}";
                return false;
            }
        }

        /// <summary>
        /// Compares the compiled binary's target chip family with the currently connected board.
        /// Aborts flashing if a mismatch is detected (e.g. attempting to flash ESP32-S3 firmware to ESP32-Classic).
        /// </summary>
        public static bool ValidateChipCompatibility(uint targetChipId, EspChipInfo? currentChipInfo, out bool isMismatch, out string statusMessage)
        {
            isMismatch = false;
            statusMessage = "";

            string targetName = EspChipInfo.GetChipName(targetChipId);

            if (currentChipInfo == null)
            {
                statusMessage = $"Target binary is compiled for {targetName}. Board chip model unverified over Wi-Fi.";
                return true;
            }

            uint boardChipId = currentChipInfo.ModelEnumId;
            if (boardChipId == 0)
            {
                uint? resolved = EspChipInfo.GetEnumIdFromModelName(currentChipInfo.Model);
                if (resolved.HasValue)
                {
                    boardChipId = resolved.Value;
                }
            }

            string boardName = !string.IsNullOrWhiteSpace(currentChipInfo.Model) && currentChipInfo.Model != "Unknown ESP32"
                ? currentChipInfo.Model
                : EspChipInfo.GetChipName(boardChipId);

            uint normTarget = (targetChipId == 1) ? 0 : targetChipId;
            uint normBoard = (boardChipId == 1) ? 0 : boardChipId;

            if (normTarget != normBoard)
            {
                isMismatch = true;
                statusMessage = $"Firmware Target Mismatch!\n\nThe selected firmware binary was compiled for {targetName} (Chip ID: {targetChipId}), but the connected board is {boardName} (Chip ID: {boardChipId}).\n\nIncompatible firmware, operation aborted.";
                return false;
            }

            statusMessage = $"Chip compatibility verified: {targetName}.";
            return true;
        }
    }
}
