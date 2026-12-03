using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace ESP32_Wrangler.Services
{
    public enum CppExportVariant
    {
        RawBytes,
        Rgb565,
        Rgb565ByteSwapped,
        Paletted8Bit,
        MonochromeOled
    }

    public static class CppHeaderExporter
    {
        public static string SanitizeHeaderGuard(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return "DATA_H";

            string cleaned = Regex.Replace(fileName, @"[^a-zA-Z0-9_]", "_").ToUpperInvariant();
            if (char.IsDigit(cleaned[0]))
            {
                cleaned = "_" + cleaned;
            }
            return cleaned.EndsWith("_H") ? cleaned : cleaned + "_H";
        }

        public static async Task GenerateBinaryHeaderAsync(string inputFilePath, string outputHeaderPath)
        {
            await Task.Run(() =>
            {
                FileInfo fi = new FileInfo(inputFilePath);
                long fileSize = fi.Length;
                string fileName = fi.Name;
                string guard = SanitizeHeaderGuard(fileName);
                string varName = SanitizeIdentifier(fileName);

                using var inStream = new FileStream(inputFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
                using var outStream = new FileStream(outputHeaderPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536);
                using var writer = new StreamWriter(outStream, Encoding.ASCII);

                writer.WriteLine($"#ifndef {guard}");
                writer.WriteLine($"#define {guard}");
                writer.WriteLine();
                writer.WriteLine("#include <Arduino.h>");
                writer.WriteLine();
                writer.WriteLine($"// Source: {fileName}");
                writer.WriteLine($"// Size: {fileSize:N0} bytes");
                writer.WriteLine($"const uint32_t {varName}_len = {fileSize};");
                writer.WriteLine($"const uint8_t {varName}[] PROGMEM = {{");

                byte[] buffer = new byte[65536];
                int bytesRead;
                long totalWritten = 0;
                var lineSb = new StringBuilder(120);

                int lineByteCount = 0;
                while ((bytesRead = inStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    for (int i = 0; i < bytesRead; i++)
                    {
                        if (lineByteCount == 0)
                        {
                            lineSb.Append("    ");
                        }

                        lineSb.Append("0x");
                        lineSb.Append(buffer[i].ToString("X2"));

                        totalWritten++;
                        bool isLast = (totalWritten == fileSize);
                        if (!isLast)
                        {
                            lineSb.Append(", ");
                        }

                        lineByteCount++;
                        if (lineByteCount == 16 || isLast)
                        {
                            writer.WriteLine(lineSb.ToString());
                            lineSb.Clear();
                            lineByteCount = 0;
                        }
                    }
                }

                writer.WriteLine("};");
                writer.WriteLine();
                writer.WriteLine($"#endif // {guard}");
            });
        }

        public static string SanitizeIdentifier(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return "image_data";

            string cleaned = Regex.Replace(input, @"[^a-zA-Z0-9_]", "_");

            if (char.IsDigit(cleaned[0]))
            {
                cleaned = "_" + cleaned;
            }

            // Guard against common C++ keywords
            string[] keywords = { "alignas", "alignof", "and", "bool", "char", "class", "const", "default", "double", "enum", "float", "int", "long", "short", "struct", "void" };
            if (keywords.Contains(cleaned.ToLower()))
            {
                cleaned += "_var";
            }

            return cleaned;
        }

        public static string CalculateStorageBytes(string imagePath, CppExportVariant variant)
        {
            try
            {
                byte[] fileBytes = File.ReadAllBytes(imagePath);
                int width = 0, height = 0;
                using (var ms = new MemoryStream(fileBytes))
                {
                    var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    width = decoder.Frames[0].PixelWidth;
                    height = decoder.Frames[0].PixelHeight;
                }

                long totalBytes = 0;
                switch (variant)
                {
                    case CppExportVariant.RawBytes:
                        totalBytes = fileBytes.Length;
                        break;
                    case CppExportVariant.Rgb565:
                    case CppExportVariant.Rgb565ByteSwapped:
                        totalBytes = (long)width * height * 2;
                        break;
                    case CppExportVariant.Paletted8Bit:
                        totalBytes = ((long)width * height) + 512; // 1 byte/px + 256 16-bit palette entries
                        break;
                    case CppExportVariant.MonochromeOled:
                        int bytesPerRow = (width + 7) / 8;
                        totalBytes = (long)bytesPerRow * height;
                        break;
                }

                double kb = totalBytes / 1024.0;
                return (kb >= 1024.0) ? $"{totalBytes:N0} bytes ({kb / 1024.0:F2} MB)" : $"{totalBytes:N0} bytes ({kb:F1} KB)";
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[CalculateStorageBytes ERR] {ex.Message}");
                return "Unknown";
            }
        }

        /// <summary>
        /// Writes a decorative block-comment banner at the top of the generated header.
        /// </summary>
        private static void WriteBanner(
            StringBuilder sb, string imagePath, string destPath,
            CppExportVariant variant, int width, int height,
            string storageSummary, int threshold, bool enableDither, bool invertBits)
        {
            const int W = 100; // total banner width
            string bar = "/" + new string('*', W - 1);
            string end = " " + new string('*', W - 2) + "/";

            // Build active sub-options description
            var opts = new System.Text.StringBuilder();
            if (variant == CppExportVariant.MonochromeOled)
            {
                opts.Append($"Threshold: {threshold}");
                if (enableDither) opts.Append(", Dithering: ON");
                if (invertBits)   opts.Append(", Invert Bits: ON");
            }
            else if (variant == CppExportVariant.Paletted8Bit && enableDither)
            {
                opts.Append("Dithering: ON");
            }

            string variantLabel = variant switch
            {
                CppExportVariant.RawBytes          => "Raw Bytes",
                CppExportVariant.Rgb565            => "RGB565",
                CppExportVariant.Rgb565ByteSwapped => "RGB565 Byte-Swapped",
                CppExportVariant.Paletted8Bit      => "8-Bit Paletted",
                CppExportVariant.MonochromeOled    => "Monochrome OLED (1-bit)",
                _                                  => variant.ToString()
            };

            string convDate = DateTime.Now.ToString("dd/MM/yyyy  HH:mm:ss");
            string srcFile  = Path.GetFileName(imagePath);
            string dstFile  = string.IsNullOrEmpty(destPath) ? "(preview)" : destPath;

            string Line(string content) => " * " + content;

            sb.AppendLine(bar);
            sb.AppendLine(Line("Auto-generated by ESP32 Wrangler"));
            sb.AppendLine(" *");
            sb.AppendLine(Line($"Conversion date  : {convDate}"));
            sb.AppendLine(Line($"Source file      : {srcFile}"));
            sb.AppendLine(Line($"Destination      : {dstFile}"));
            sb.AppendLine(" *");
            sb.AppendLine(Line($"Format           : {variantLabel}"));
            if (opts.Length > 0)
                sb.AppendLine(Line($"Options          : {opts}"));
            sb.AppendLine(" *");
            sb.AppendLine(Line($"Image size       : {width} x {height} pixels"));
            sb.AppendLine(Line($"Storage required : {storageSummary}"));
            sb.AppendLine(" *");
            sb.AppendLine(end);
            sb.AppendLine();
        }

        public static string GenerateHeader(
            string imagePath, CppExportVariant variant, string variableName,
            int threshold = 128, bool enableDither = false, bool invertBits = false,
            string destPath = "")
        {
            variableName = SanitizeIdentifier(variableName);
            string fileRootName = Path.GetFileNameWithoutExtension(imagePath);
            string guardName = SanitizeIdentifier(fileRootName).ToUpper() + "_H";

            byte[] fileBytes = File.ReadAllBytes(imagePath);
            BitmapFrame frame;

            using (var ms = new MemoryStream(fileBytes))
            {
                var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                frame = decoder.Frames[0];
            }

            int width = frame.PixelWidth;
            int height = frame.PixelHeight;
            string storageSummary = CalculateStorageBytes(imagePath, variant);

            var sb = new StringBuilder();
            WriteBanner(sb, imagePath, destPath, variant, width, height,
                        storageSummary, threshold, enableDither, invertBits);
            sb.AppendLine($"#ifndef {guardName}");
            sb.AppendLine($"#define {guardName}");
            sb.AppendLine();
            sb.AppendLine($"const uint16_t {variableName}_width  = {width};");
            sb.AppendLine($"const uint16_t {variableName}_height = {height};");
            sb.AppendLine();

            switch (variant)
            {
                case CppExportVariant.RawBytes:
                    GenerateRawBytesHeader(sb, imagePath, fileBytes, variableName);
                    break;
                case CppExportVariant.Rgb565:
                    GenerateRgb565Header(sb, frame, variableName, byteSwapped: false);
                    break;
                case CppExportVariant.Rgb565ByteSwapped:
                    GenerateRgb565Header(sb, frame, variableName, byteSwapped: true);
                    break;
                case CppExportVariant.Paletted8Bit:
                    GeneratePalettedHeader(sb, frame, variableName, enableDither);
                    break;
                case CppExportVariant.MonochromeOled:
                    GenerateMonochromeHeader(sb, frame, variableName, threshold, enableDither, invertBits);
                    break;
            }

            sb.AppendLine();
            sb.AppendLine($"#endif // {guardName}");
            return sb.ToString();
        }

        private static void GenerateRawBytesHeader(StringBuilder sb, string imagePath, byte[] fileBytes, string variableName)
        {
            string ext = Path.GetExtension(imagePath).ToLower();
            byte[] bytesToFormat = fileBytes;

            // If WebP, convert to PNG bytes in memory for raw byte export
            if (ext == ".webp")
            {
                using (var ms = new MemoryStream(fileBytes))
                {
                    var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(decoder.Frames[0]);
                    using (var outMs = new MemoryStream())
                    {
                        encoder.Save(outMs);
                        bytesToFormat = outMs.ToArray();
                    }
                }
            }

            sb.AppendLine($"const uint8_t {variableName}_raw[{bytesToFormat.Length}] PROGMEM = {{");

            int lineLen = 16;
            for (int i = 0; i < bytesToFormat.Length; i += lineLen)
            {
                sb.Append("    ");
                int chunkSize = Math.Min(lineLen, bytesToFormat.Length - i);
                for (int j = 0; j < chunkSize; j++)
                {
                    sb.Append($"0x{bytesToFormat[i + j]:X2}");
                    if (i + j < bytesToFormat.Length - 1) sb.Append(", ");
                    else sb.Append("  ");
                }
                sb.AppendLine($"// Bytes {i}-{i + chunkSize - 1}");
            }
            sb.AppendLine("};");
        }

        private static void GenerateRgb565Header(StringBuilder sb, BitmapFrame frame, string variableName, bool byteSwapped)
        {
            int width = frame.PixelWidth;
            int height = frame.PixelHeight;

            FormatConvertedBitmap converted = new FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgra32, null, 0);
            byte[] pixels = new byte[width * height * 4];
            converted.CopyPixels(pixels, width * 4, 0);

            sb.AppendLine($"const uint16_t {variableName}_pixels[{width * height}] PROGMEM = {{");

            const int maxValuesPerLine = 16;

            for (int y = 0; y < height; y++)
            {
                for (int xChunk = 0; xChunk < width; xChunk += maxValuesPerLine)
                {
                    sb.Append("    ");
                    int chunkSize = Math.Min(maxValuesPerLine, width - xChunk);

                    for (int j = 0; j < chunkSize; j++)
                    {
                        int x = xChunk + j;
                        int index = (y * width + x) * 4;
                        byte b = pixels[index];
                        byte g = pixels[index + 1];
                        byte r = pixels[index + 2];

                        ushort rgb565 = (ushort)(((r & 0xF8) << 8) | ((g & 0xFC) << 3) | (b >> 3));

                        if (byteSwapped)
                        {
                            rgb565 = (ushort)((rgb565 >> 8) | ((rgb565 & 0xFF) << 8));
                        }

                        sb.Append($"0x{rgb565:X4}");
                        if (y < height - 1 || xChunk + j < width - 1) sb.Append(", ");
                        else sb.Append("  ");
                    }

                    if (width <= maxValuesPerLine)
                    {
                        sb.AppendLine($"// Row {y}");
                    }
                    else
                    {
                        int endPixel = xChunk + chunkSize - 1;
                        sb.AppendLine($"// Row {y} (p{xChunk}-{endPixel})");
                    }
                }
            }
            sb.AppendLine("};");
        }

        private static void GeneratePalettedHeader(StringBuilder sb, BitmapFrame frame, string variableName, bool enableDither)
        {
            int width = frame.PixelWidth;
            int height = frame.PixelHeight;

            FormatConvertedBitmap converted = new FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgra32, null, 0);
            byte[] pixels = new byte[width * height * 4];
            converted.CopyPixels(pixels, width * 4, 0);

            // Build representative palette, then a O(1) lookup table for assignment
            List<ushort> palette    = MedianCutQuantise(pixels, width * height);
            byte[]       lut        = BuildPaletteLut(palette);
            byte[]       indexedPixels = new byte[width * height];
            for (int i = 0; i < width * height; i++)
            {
                int j = i * 4;
                byte b = pixels[j], g = pixels[j + 1], r = pixels[j + 2];
                ushort rgb565 = (ushort)(((r & 0xF8) << 8) | ((g & 0xFC) << 3) | (b >> 3));
                indexedPixels[i] = lut[rgb565];
            }

            // Output Palette Array
            sb.AppendLine($"const uint16_t {variableName}_palette[{palette.Count}] PROGMEM = {{");
            const int paletteValuesPerLine = 16;
            for (int p = 0; p < palette.Count; p += paletteValuesPerLine)
            {
                sb.Append("    ");
                int chunkSize = Math.Min(paletteValuesPerLine, palette.Count - p);
                for (int j = 0; j < chunkSize; j++)
                {
                    ushort palVal = palette[p + j];
                    sb.Append($"0x{palVal:X4}");
                    if (p + j < palette.Count - 1) sb.Append(", ");
                }
                sb.AppendLine();
            }
            sb.AppendLine("};");
            sb.AppendLine();

            // Output Indexed Pixel Array
            sb.AppendLine($"const uint8_t {variableName}_pixels[{width * height}] PROGMEM = {{");
            const int maxValuesPerLine = 16;

            for (int y = 0; y < height; y++)
            {
                for (int xChunk = 0; xChunk < width; xChunk += maxValuesPerLine)
                {
                    sb.Append("    ");
                    int chunkSize = Math.Min(maxValuesPerLine, width - xChunk);

                    for (int j = 0; j < chunkSize; j++)
                    {
                        int x = xChunk + j;
                        byte idx = indexedPixels[y * width + x];
                        sb.Append($"0x{idx:X2}");
                        if (y < height - 1 || xChunk + j < width - 1) sb.Append(", ");
                        else sb.Append("  ");
                    }

                    if (width <= maxValuesPerLine)
                    {
                        sb.AppendLine($"// Row {y}");
                    }
                    else
                    {
                        int endPixel = xChunk + chunkSize - 1;
                        sb.AppendLine($"// Row {y} (p{xChunk}-{endPixel})");
                    }
                }
            }
            sb.AppendLine("};");
        }

        private static void GenerateMonochromeHeader(StringBuilder sb, BitmapFrame frame, string variableName, int threshold, bool enableDither, bool invertBits)
        {
            int width  = frame.PixelWidth;
            int height = frame.PixelHeight;

            bool[,] mono = BuildMonoBitmap(frame, threshold, enableDither, invertBits);

            int bytesPerRow = (width + 7) / 8;
            byte[] monoBytes = new byte[bytesPerRow * height];

            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    if (mono[y, x])
                    {
                        int byteIdx = y * bytesPerRow + (x / 8);
                        int bitIdx  = 7 - (x % 8);
                        monoBytes[byteIdx] |= (byte)(1 << bitIdx);
                    }

            sb.AppendLine($"const uint8_t {variableName}_mono[{monoBytes.Length}] PROGMEM = {{");
            const int maxBytesPerLine = 16;

            for (int y = 0; y < height; y++)
            {
                for (int bChunk = 0; bChunk < bytesPerRow; bChunk += maxBytesPerLine)
                {
                    sb.Append("    ");
                    int chunkSize = Math.Min(maxBytesPerLine, bytesPerRow - bChunk);

                    for (int j = 0; j < chunkSize; j++)
                    {
                        int b   = bChunk + j;
                        int idx = y * bytesPerRow + b;
                        sb.Append($"0x{monoBytes[idx]:X2}");
                        if (idx < monoBytes.Length - 1) sb.Append(", ");
                        else sb.Append("  ");
                    }

                    if (bytesPerRow <= maxBytesPerLine)
                        sb.AppendLine($"// Row {y}");
                    else
                    {
                        int endByte = bChunk + chunkSize - 1;
                        sb.AppendLine($"// Row {y} (b{bChunk}-{endByte})");
                    }
                }
            }
            sb.AppendLine("};");
        }

        /// <summary>
        /// Shared pixel processor: grayscale → clamp → threshold → FS dither → invert.
        /// Returns bool[height, width]; true = pixel ON (white).
        /// </summary>
        private static bool[,] BuildMonoBitmap(BitmapFrame frame, int threshold, bool enableDither, bool invertBits)
        {
            int width  = frame.PixelWidth;
            int height = frame.PixelHeight;

            FormatConvertedBitmap converted = new FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgra32, null, 0);
            byte[] pixels = new byte[width * height * 4];
            converted.CopyPixels(pixels, width * 4, 0);

            double[,] gray = new double[height, width];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int i = (y * width + x) * 4;
                    gray[y, x] = (0.299 * pixels[i + 2]) + (0.587 * pixels[i + 1]) + (0.114 * pixels[i]);
                }

            bool[,] result = new bool[height, width];

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    // Fix #7: clamp accumulated FS errors before thresholding to prevent cascade overflow
                    double oldVal = Math.Clamp(gray[y, x], 0.0, 255.0);
                    double newVal = oldVal >= threshold ? 255.0 : 0.0;
                    bool isSet   = newVal > 0;

                    if (enableDither)
                    {
                        double err = oldVal - newVal;
                        if (x + 1 < width) gray[y, x + 1]     += err * (7.0 / 16.0);
                        if (y + 1 < height)
                        {
                            if (x > 0)       gray[y + 1, x - 1] += err * (3.0 / 16.0);
                            gray[y + 1, x]                       += err * (5.0 / 16.0);
                            if (x + 1 < width) gray[y + 1, x + 1] += err * (1.0 / 16.0);
                        }
                    }

                    result[y, x] = invertBits ? !isSet : isSet;
                }
            }

            return result;
        }

        /// <summary>
        /// Generates a live preview BitmapSource matching the export settings.
        /// NOTE: Must be called from the UI thread — WriteableBitmap has thread affinity.
        /// </summary>
        public static BitmapSource GeneratePreviewBitmap(
            string imagePath, CppExportVariant variant,
            int threshold = 128, bool enableDither = false, bool invertBits = false)
        {
            byte[] fileBytes = File.ReadAllBytes(imagePath);
            BitmapFrame frame;
            using (var ms = new MemoryStream(fileBytes))
            {
                var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                frame = decoder.Frames[0];
            }

            int width  = frame.PixelWidth;
            int height = frame.PixelHeight;

            switch (variant)
            {
                case CppExportVariant.MonochromeOled:
                {
                    bool[,] mono    = BuildMonoBitmap(frame, threshold, enableDither, invertBits);
                    byte[] outPx    = new byte[width * height * 4];
                    for (int y = 0; y < height; y++)
                        for (int x = 0; x < width; x++)
                        {
                            int idx  = (y * width + x) * 4;
                            byte val = mono[y, x] ? (byte)255 : (byte)0;
                            outPx[idx]     = val; // B
                            outPx[idx + 1] = val; // G
                            outPx[idx + 2] = val; // R
                            outPx[idx + 3] = 255; // A
                        }
                    var wb = new System.Windows.Media.Imaging.WriteableBitmap(
                        width, height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                    wb.WritePixels(new System.Windows.Int32Rect(0, 0, width, height), outPx, width * 4, 0);
                    return wb;
                }

                case CppExportVariant.Paletted8Bit:
                {
                    FormatConvertedBitmap conv = new FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgra32, null, 0);
                    byte[] srcPx = new byte[width * height * 4];
                    conv.CopyPixels(srcPx, width * 4, 0);

                    // Same Median Cut path as header generation — preview matches exported data
                    List<ushort> palette = MedianCutQuantise(srcPx, width * height);
                    byte[]       lut     = BuildPaletteLut(palette);
                    byte[]       indexed = new byte[width * height];
                    for (int i = 0; i < width * height; i++)
                    {
                        int j = i * 4;
                        byte b = srcPx[j], g = srcPx[j + 1], r = srcPx[j + 2];
                        ushort rgb565 = (ushort)(((r & 0xF8) << 8) | ((g & 0xFC) << 3) | (b >> 3));
                        indexed[i] = lut[rgb565];
                    }

                    byte[] outPx = new byte[width * height * 4];
                    for (int i = 0; i < width * height; i++)
                    {
                        ushort c = palette[indexed[i]];
                        int idx        = i * 4;
                        outPx[idx]     = (byte)((c & 0x1F) << 3);        // B
                        outPx[idx + 1] = (byte)(((c >> 5) & 0x3F) << 2); // G
                        outPx[idx + 2] = (byte)((c >> 11) << 3);         // R
                        outPx[idx + 3] = 255;                             // A
                    }
                    var wb = new System.Windows.Media.Imaging.WriteableBitmap(
                        width, height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                    wb.WritePixels(new System.Windows.Int32Rect(0, 0, width, height), outPx, width * 4, 0);
                    return wb;
                }

                case CppExportVariant.Rgb565ByteSwapped:
                {
                    // Show the deliberately corrupted render: encode each pixel to RGB565,
                    // swap its two bytes, then decode that swapped value back as RGB565.
                    // This is exactly what a display would show if byte order were mismatched.
                    FormatConvertedBitmap conv = new FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgra32, null, 0);
                    byte[] srcPx = new byte[width * height * 4];
                    conv.CopyPixels(srcPx, width * 4, 0);

                    byte[] outPx = new byte[width * height * 4];
                    for (int i = 0; i < width * height; i++)
                    {
                        int j = i * 4;
                        byte b = srcPx[j], g = srcPx[j + 1], r = srcPx[j + 2];

                        // Encode to RGB565 then byte-swap
                        ushort rgb565   = (ushort)(((r & 0xF8) << 8) | ((g & 0xFC) << 3) | (b >> 3));
                        ushort swapped  = (ushort)((rgb565 >> 8) | ((rgb565 & 0xFF) << 8));

                        // Decode the swapped word as if it were a normal RGB565 value
                        int idx        = i * 4;
                        outPx[idx]     = (byte)((swapped & 0x1F) << 3);         // B (actually scrambled)
                        outPx[idx + 1] = (byte)(((swapped >> 5) & 0x3F) << 2);  // G (actually scrambled)
                        outPx[idx + 2] = (byte)((swapped >> 11) << 3);          // R (actually scrambled)
                        outPx[idx + 3] = 255;
                    }
                    var wb = new System.Windows.Media.Imaging.WriteableBitmap(
                        width, height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                    wb.WritePixels(new System.Windows.Int32Rect(0, 0, width, height), outPx, width * 4, 0);
                    return wb;
                }

                default:
                {
                    // RawBytes / Rgb565 — show original decoded image, no distortion
                    return new FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgra32, null, 0);
                }
            }
        }

        /// <summary>
        /// Median Cut colour quantisation using a RGB565 histogram.
        /// Works on at most 65,536 unique colour entries (not one entry per pixel),
        /// dramatically reducing the cost of the splitting passes.
        /// Weighted averages per bucket stay in RGB565 bit-field space.
        /// Returns up to <paramref name="maxColours"/> RGB565 palette entries.
        /// </summary>
        private static List<ushort> MedianCutQuantise(byte[] srcPx, int pixelCount, int maxColours = 256)
        {
            // --- Step 1: Build RGB565 histogram (one pass, O(pixels)) ---
            long[] hist = new long[65536];
            for (int i = 0; i < pixelCount; i++)
            {
                int j = i * 4;
                byte b = srcPx[j], g = srcPx[j + 1], r = srcPx[j + 2];
                hist[(ushort)(((r & 0xF8) << 8) | ((g & 0xFC) << 3) | (b >> 3))]++;
            }

            // Collect unique colours with pixel counts
            var unique = new List<(ushort Rgb, long Count)>();
            for (int v = 0; v < 65536; v++)
                if (hist[v] > 0) unique.Add(((ushort)v, hist[v]));

            if (unique.Count == 0) return new List<ushort> { 0 };

            // Exact palette — image has fewer unique colours than the palette limit
            if (unique.Count <= maxColours)
                return unique.Select(u => u.Rgb).ToList();

            // --- Step 2: Median Cut on unique-colour entries ---
            var buckets = new List<List<(ushort Rgb, long Count)>> { unique };

            while (buckets.Count < maxColours)
            {
                // Find bucket with widest range (channels scaled to 8-bit for fair comparison)
                int splitIdx = -1, bestRange = -1;
                for (int b = 0; b < buckets.Count; b++)
                {
                    if (buckets[b].Count <= 1) continue;
                    GetBucketRange(buckets[b], out int rR, out int rG, out int rB);
                    int maxRange = Math.Max(rR, Math.Max(rG, rB));
                    if (maxRange > bestRange)
                    {
                        bestRange = maxRange;
                        splitIdx = b;
                    }
                }
                if (splitIdx == -1 || bestRange == 0) break;

                var toSplit = buckets[splitIdx];
                GetBucketRange(toSplit, out int rangeR, out int rangeG, out int rangeB);

                // Sort by dominant channel (raw RGB565 bit-field channel values)
                List<(ushort Rgb, long Count)> sorted;
                if (rangeR >= rangeG && rangeR >= rangeB)
                    sorted = toSplit.OrderBy(c => (c.Rgb >> 11) & 0x1F).ToList();
                else if (rangeG >= rangeR && rangeG >= rangeB)
                    sorted = toSplit.OrderBy(c => (c.Rgb >> 5) & 0x3F).ToList();
                else
                    sorted = toSplit.OrderBy(c => c.Rgb & 0x1F).ToList();

                int mid = sorted.Count / 2;
                buckets[splitIdx] = sorted.GetRange(0, mid);
                buckets.Add(sorted.GetRange(mid, sorted.Count - mid));
            }

            // --- Step 3: Weighted average per bucket → one RGB565 palette entry ---
            var palette = new List<ushort>(buckets.Count);
            foreach (var bkt in buckets)
            {
                if (bkt.Count == 0) continue;
                long totalCount = bkt.Sum(c => c.Count);
                long sumR = 0, sumG = 0, sumB = 0;
                foreach (var (rgb, cnt) in bkt)
                {
                    sumR += ((rgb >> 11) & 0x1F) * cnt;
                    sumG += ((rgb >>  5) & 0x3F) * cnt;
                    sumB +=  (rgb        & 0x1F) * cnt;
                }
                // Average stays in RGB565 channel space (R5, G6, B5) — no lossy expand/collapse
                ushort entry = (ushort)(
                    ((sumR / totalCount) << 11) |
                    ((sumG / totalCount) <<  5) |
                     (sumB / totalCount));
                if (!palette.Contains(entry)) palette.Add(entry);
            }
            return palette;
        }

        /// <summary>
        /// Computes the per-channel range of a bucket's RGB565 entries,
        /// scaled to 8-bit so R, G, B ranges are comparable.
        /// </summary>
        private static void GetBucketRange(
            List<(ushort Rgb, long Count)> bkt,
            out int rangeR, out int rangeG, out int rangeB)
        {
            int minR = 31, maxR = 0, minG = 63, maxG = 0, minB = 31, maxB = 0;
            foreach (var (rgb, _) in bkt)
            {
                int r = (rgb >> 11) & 0x1F;
                int g = (rgb >>  5) & 0x3F;
                int b =  rgb        & 0x1F;
                if (r < minR) minR = r;
                if (r > maxR) maxR = r;
                if (g < minG) minG = g;
                if (g > maxG) maxG = g;
                if (b < minB) minB = b;
                if (b > maxB) maxB = b;
            }
            rangeR = (maxR - minR) << 3;  // scale R5 range to ~8-bit
            rangeG = (maxG - minG) << 2;  // scale G6 range to ~8-bit
            rangeB = (maxB - minB) << 3;  // scale B5 range to ~8-bit
        }

        /// <summary>
        /// Precomputes a 65,536-entry lookup table mapping every possible RGB565 value
        /// to its nearest palette index. O(65536 × palette.Count) — computed once,
        /// then per-pixel assignment is O(1).
        /// </summary>
        private static byte[] BuildPaletteLut(List<ushort> palette)
        {
            byte[] lut = new byte[65536];
            for (int v = 0; v < 65536; v++)
            {
                byte r = (byte)(((v >> 11) & 0x1F) << 3); // expand R5 → ~R8
                byte g = (byte)(((v >>  5) & 0x3F) << 2); // expand G6 → ~G8
                byte b = (byte)( (v        & 0x1F) << 3); // expand B5 → ~B8
                lut[v] = (byte)FindNearestPaletteIndex(palette, r, g, b);
            }
            return lut;
        }

        /// <summary>
        /// Returns the index in <paramref name="palette"/> whose RGB565 colour is
        /// closest to (r, g, b) by squared Euclidean distance on expanded channels.
        /// </summary>
        private static int FindNearestPaletteIndex(List<ushort> palette, byte r, byte g, byte b)
        {
            int bestIdx = 0, bestDist = int.MaxValue;
            for (int k = 0; k < palette.Count; k++)
            {
                ushort pc = palette[k];
                int pr = (pc >> 11) << 3;           // expand R5 → ~R8
                int pg = ((pc >> 5) & 0x3F) << 2;  // expand G6 → ~G8
                int pb = (pc & 0x1F) << 3;          // expand B5 → ~B8
                int dr = r - pr, dg = g - pg, dbv = b - pb;
                int dist = dr * dr + dg * dg + dbv * dbv;
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestIdx = k;
                }
                if (dist == 0) break; // exact match — no need to continue
            }
            return bestIdx;
        }
    }
}
