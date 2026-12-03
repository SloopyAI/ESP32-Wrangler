using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ESP32_Wrangler.Services
{
    public class AdafruitGfxAnalysisResult : IFontAnalysisResult
    {
        public string FileName { get; set; } = "";
        public long FileSizeBytes { get; set; }
        public int GlyphCount { get; set; }
        public int TotalHeight { get; set; }
        public int MaxWidth { get; set; }
        public bool IsMonospace { get; set; }
        public List<VlwUnicodeRange> Ranges { get; set; } = new();
        public List<FontGlyphInfo> Glyphs { get; set; } = new();
        public string DetailedAnalysisText { get; set; } = "";
    }

    public static class AdafruitGfxAnalyzerService
    {
        public static async Task<AdafruitGfxAnalysisResult> AnalyzeAsync(string headerFilePath, double dpiScale = 1.0, int pixelScale = 2)
        {
            var result = new AdafruitGfxAnalysisResult
            {
                FileName = Path.GetFileName(headerFilePath),
                FileSizeBytes = new FileInfo(headerFilePath).Length
            };

            await Task.Run(() =>
            {
                string text = File.ReadAllText(headerFilePath);

                // Strip C/C++ comments so hex values inside comments (e.g. /* 0x21 exclam */) are not erroneously parsed into bitmaps
                string cleanText = Regex.Replace(text, @"/\*.*?\*/", "", RegexOptions.Singleline);
                cleanText = Regex.Replace(cleanText, @"//.*", "");

                string bitmapBody = ExtractBlockContent(cleanText, "Bitmaps");
                if (string.IsNullOrEmpty(bitmapBody)) bitmapBody = ExtractBlockContent(cleanText, "uint8_t");

                string glyphsBody = ExtractBlockContent(cleanText, "GFXglyph");
                string fontBody = ExtractBlockContent(cleanText, "GFXfont");

                if (string.IsNullOrEmpty(bitmapBody) || string.IsNullOrEmpty(glyphsBody) || string.IsNullOrEmpty(fontBody))
                {
                    result.DetailedAnalysisText = "ERROR: The selected header file (.h) does not contain valid Adafruit GFX font structures.\n\nExpected C++ structs: GFXfont, GFXglyph, and Bitmaps.";
                    return;
                }

                byte[] bitmaps = ParseHexByteArray(bitmapBody);
                List<ParsedGlyph> parsedGlyphs = ParseGlyphStructs(glyphsBody);
                var fontTokens = fontBody.Split(',')
                    .Select(t => t.Trim())
                    .Where(t => !string.IsNullOrEmpty(t))
                    .ToList();

                if (fontTokens.Count < 5)
                {
                    throw new InvalidOperationException("GFXfont struct body does not contain expected parameters.");
                }

                int firstCode = ParseInt(fontTokens[fontTokens.Count - 3]);
                int lastCode = ParseInt(fontTokens[fontTokens.Count - 2]);
                int yAdvance = ParseInt(fontTokens[fontTokens.Count - 1]);

                // Clamp glyphs to the range defined in GFXfont struct to ignore inactive #if (e.g. #if TOMTHUMB_USE_EXTENDED) blocks
                int expectedGlyphCount = Math.Max(0, lastCode - firstCode + 1);
                if (expectedGlyphCount > 0 && parsedGlyphs.Count > expectedGlyphCount)
                {
                    parsedGlyphs = parsedGlyphs.Take(expectedGlyphCount).ToList();
                }

                var validGlyphs = parsedGlyphs.Where(g => g.Width > 0 || g.Height > 0).ToList();
                int validGlyphCount = validGlyphs.Count;
                int blankGlyphCount = parsedGlyphs.Count - validGlyphCount;

                result.TotalHeight = yAdvance;
                result.GlyphCount = validGlyphs.Count;

                int maxWidth = 0;
                var unicodes = new List<int>();
                int minYOffset = validGlyphs.Select(pg => pg.YOffset).DefaultIfEmpty(0).Min();
                int maxDescent = validGlyphs.Select(pg => pg.YOffset + pg.Height).DefaultIfEmpty(0).Max();
                
                bool isTopLeftOrigin = maxDescent > (Math.Abs(minYOffset) * 2);
                
                int ascent = -minYOffset;
                int totalCellHeight;
                if (isTopLeftOrigin)
                {
                    totalCellHeight = Math.Max(yAdvance, maxDescent);
                }
                else
                {
                    totalCellHeight = Math.Max(yAdvance, ascent + Math.Max(0, maxDescent));
                }

                for (int i = 0; i < parsedGlyphs.Count; i++)
                {
                    var g = parsedGlyphs[i];
                    int uni = firstCode + i;
                    unicodes.Add(uni);

                    if (g.Width > maxWidth) maxWidth = g.Width;

                    var glyphInfo = new FontGlyphInfo
                    {
                        Unicode = uni,
                        Width = g.Width,
                        Height = g.Height,
                        DX = g.XOffset,
                        DY = g.YOffset,
                        XAdv = g.XAdvance,
                        Offset = g.BitmapOffset
                    };

                    byte[]? alphaPixels = null;
                    int activeWidth = g.Width;

                    if (g.Width > 0 && g.Height > 0)
                    {
                        alphaPixels = UnpackMonochromeToAlpha(bitmaps, (int)g.BitmapOffset, g.Width, g.Height);

                        // If width is padded to 8 (byte-aligned like TomThumb) but character is narrower,
                        // detect true ink width to avoid excessive empty padding in showcase tile
                        if (g.Width == 8 && g.XAdvance < 8)
                        {
                            int maxPixelX = -1;
                            for (int y = 0; y < g.Height; y++)
                            {
                                for (int x = 0; x < g.Width; x++)
                                {
                                    if (alphaPixels[y * g.Width + x] > 0 && x > maxPixelX)
                                    {
                                        maxPixelX = x;
                                    }
                                }
                            }
                            activeWidth = Math.Max(g.XAdvance, maxPixelX + 1);
                        }
                    }

                    int minX = (g.Width > 0) ? Math.Min(0, g.XOffset) : 0;
                    int maxX = Math.Max(g.XAdvance, (g.Width > 0 ? g.XOffset + activeWidth : 0));
                    int cellWidth = Math.Max(1, maxX - minX);
                    int gx = (g.Width > 0) ? (g.XOffset - minX) : 0;
                    int gy = isTopLeftOrigin ? g.YOffset : (ascent + g.YOffset);

                    glyphInfo.CellWidthDip = (cellWidth * pixelScale) / dpiScale;
                    glyphInfo.CellHeightDip = (totalCellHeight * pixelScale) / dpiScale;

                    double horizontalSpace = Math.Max(1.0, Math.Round((double)totalCellHeight / 12.0)) * pixelScale;
                    glyphInfo.TileMargin = new System.Windows.Thickness(horizontalSpace, 1, horizontalSpace, 1);

                    if (alphaPixels != null && g.Width > 0 && g.Height > 0)
                    {
                        glyphInfo.PixelBitmap = BuildBitmap(alphaPixels, g.Width, activeWidth, g.Height, gx, gy, cellWidth, totalCellHeight, dpiScale, pixelScale);
                    }

                    result.Glyphs.Add(glyphInfo);
                }

                result.MaxWidth = maxWidth;
                result.IsMonospace = validGlyphs.Select(g => g.XAdvance).Distinct().Count() == 1;

                result.Ranges = BuildUnicodeRanges(unicodes);

                // Variable Name Extraction
                Match mFontVar = Regex.Match(text, @"const\s+GFXfont\s+(\w+)");
                string fontVarName = mFontVar.Success ? mFontVar.Groups[1].Value : "Unknown";

                Match mGlyphVar = Regex.Match(text, @"const\s+GFXglyph\s+(\w+)");
                string glyphVarName = mGlyphVar.Success ? mGlyphVar.Groups[1].Value : "Unknown";

                Match mBitmapVar = Regex.Match(text, @"const\s+uint8_t\s+(\w+)");
                string bitmapVarName = mBitmapVar.Success ? mBitmapVar.Groups[1].Value : "Unknown";

                // Memory Breakdown Calculations
                int bitmapBytes = bitmaps.Length;
                int glyphTableBytes = parsedGlyphs.Count * 7;
                int headerStructBytes = 7;
                int totalFlashBytes = bitmapBytes + glyphTableBytes + headerStructBytes;
                double totalFlashKb = totalFlashBytes / 1024.0;

                // Metrics & Spacing Calculations (computed on valid glyphs only)
                int minAdv = validGlyphs.Count > 0 ? validGlyphs.Min(g => g.XAdvance) : 0;
                int maxAdv = validGlyphs.Count > 0 ? validGlyphs.Max(g => g.XAdvance) : 0;
                double avgAdv = validGlyphs.Count > 0 ? validGlyphs.Average(g => g.XAdvance) : 0;
                int maxGlyphW = validGlyphs.Count > 0 ? validGlyphs.Max(g => g.Width) : 0;
                int maxGlyphH = validGlyphs.Count > 0 ? validGlyphs.Max(g => g.Height) : 0;

                // Baseline Reconstruction for Top-Left fonts
                int reconstructedBaseline = -1;
                char baselineSourceChar = '?';
                if (isTopLeftOrigin)
                {
                    int[] testChars = { 65, 77, 48, 120 }; // A, M, 0, x
                    foreach (int testChar in testChars)
                    {
                        int idx = testChar - firstCode;
                        if (idx >= 0 && idx < parsedGlyphs.Count)
                        {
                            var g = parsedGlyphs[idx];
                            if (g.Width > 0 && g.Height > 0)
                            {
                                reconstructedBaseline = g.YOffset + g.Height;
                                baselineSourceChar = (char)testChar;
                                break;
                            }
                        }
                    }
                }

                // Unicode Coverage & Gap Detection
                string rangeStr = $"U+{firstCode:X4} - U+{lastCode:X4}";
                int headerGapCount = Math.Max(0, (lastCode - firstCode + 1) - parsedGlyphs.Count);
                int totalMissing = headerGapCount + blankGlyphCount;

                string gapInfo = (totalMissing == 0) 
                    ? "0 (Continuous)" 
                    : $"{totalMissing} missing ({blankGlyphCount} blank entries)";

                var sb = new System.Text.StringBuilder();
                sb.AppendLine("==================================================");
                sb.AppendLine(" ADAFRUIT GFX FONT ANALYSIS");
                sb.AppendLine("==================================================");
                sb.AppendLine($"File Name              : {result.FileName}");
                sb.AppendLine($"Font Variable          : {fontVarName}");
                sb.AppendLine($"Glyph Array            : {glyphVarName} ({validGlyphCount} valid glyphs, {parsedGlyphs.Count} total)");
                sb.AppendLine($"Bitmap Array           : {bitmapVarName}");
                sb.AppendLine();
                sb.AppendLine("--------------------------------------------------");
                sb.AppendLine(" MEMORY & FOOTPRINT (ESP32 FLASH)");
                sb.AppendLine("--------------------------------------------------");
                sb.AppendLine($"Bitmap Data Size       : {bitmapBytes:N0} bytes ({bitmapBytes / 1024.0:F1} KB)");
                sb.AppendLine($"Glyph Index Table      : {glyphTableBytes:N0} bytes ({parsedGlyphs.Count} x 7 B)");
                sb.AppendLine($"Font Header Struct     : {headerStructBytes} bytes");
                sb.AppendLine($"Total Flash Footprint  : {totalFlashBytes:N0} bytes ({totalFlashKb:F1} KB)");
                sb.AppendLine();
                sb.AppendLine("--------------------------------------------------");
                sb.AppendLine(" METRICS & GEOMETRY");
                sb.AppendLine("--------------------------------------------------");
                sb.AppendLine($"Line Height (yAdvance) : {yAdvance} px");
                if (isTopLeftOrigin)
                {
                    sb.AppendLine($"Coordinate System      : Top-Left Origin");
                    sb.AppendLine($"Top Padding            : {minYOffset} px (blank space at top)");
                    sb.AppendLine($"Max Extent             : {maxDescent} px (lowest point from top)");
                    if (reconstructedBaseline >= 0)
                    {
                        int estAscent = reconstructedBaseline - minYOffset;
                        int estDescent = maxDescent - reconstructedBaseline;
                        sb.AppendLine($"Reconstructed Baseline : {reconstructedBaseline} px (from top edge, via '{baselineSourceChar}')");
                        sb.AppendLine($"  - Estimated Ascent   : {estAscent} px");
                        sb.AppendLine($"  - Estimated Descent  : {estDescent} px");
                    }
                }
                else
                {
                    sb.AppendLine($"Coordinate System      : Baseline Origin");
                    sb.AppendLine($"Font Ascent            : {ascent} px (above baseline)");
                    sb.AppendLine($"Font Descent           : {maxDescent} px (below baseline)");
                }
                sb.AppendLine($"Max Bounding Box       : {maxGlyphW} x {maxGlyphH} px");
                if (result.IsMonospace)
                {
                    sb.AppendLine($"Spacing Mode           : Monospace ({minAdv} px)");
                }
                else
                {
                    sb.AppendLine($"Spacing Mode           : Proportional");
                    sb.AppendLine($"  - Min XAdvance       : {minAdv} px");
                    sb.AppendLine($"  - Max XAdvance       : {maxAdv} px");
                    sb.AppendLine($"  - Avg XAdvance       : {avgAdv:F1} px");
                }
                sb.AppendLine();
                sb.AppendLine("--------------------------------------------------");
                sb.AppendLine(" UNICODE RANGE & COVERAGE");
                sb.AppendLine("--------------------------------------------------");
                sb.AppendLine($"Unicode Range          : {rangeStr}");
                sb.AppendLine($"Total Defined          : {validGlyphCount} glyphs ({parsedGlyphs.Count} table entries)");
                sb.AppendLine($"Gaps / Missing         : {gapInfo}");
                sb.AppendLine("==================================================");

                result.DetailedAnalysisText = sb.ToString();
            });

            return result;
        }

        private static bool glyphMatchSuccess(Match m1, Match m2, Match m3) => m1.Success && m2.Success && m3.Success;

        private struct ParsedGlyph
        {
            public uint BitmapOffset;
            public int Width;
            public int Height;
            public int XAdvance;
            public int XOffset;
            public int YOffset;
        }

        private static List<ParsedGlyph> ParseGlyphStructs(string content)
        {
            var list = new List<ParsedGlyph>();
            var matches = Regex.Matches(content, @"\{\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*,\s*(-?\d+)\s*,\s*(-?\d+)\s*\}");
            foreach (Match m in matches)
            {
                list.Add(new ParsedGlyph
                {
                    BitmapOffset = uint.Parse(m.Groups[1].Value),
                    Width = int.Parse(m.Groups[2].Value),
                    Height = int.Parse(m.Groups[3].Value),
                    XAdvance = int.Parse(m.Groups[4].Value),
                    XOffset = int.Parse(m.Groups[5].Value),
                    YOffset = int.Parse(m.Groups[6].Value)
                });
            }
            return list;
        }

        private static byte[] ParseHexByteArray(string content)
        {
            var bytes = new List<byte>();
            var matches = Regex.Matches(content, @"0x[0-9A-Fa-f]{1,2}|\b\d+\b");
            foreach (Match m in matches)
            {
                bytes.Add(Convert.ToByte(m.Value, m.Value.StartsWith("0x") ? 16 : 10));
            }
            return bytes.ToArray();
        }

        private static int ParseInt(string val)
        {
            var m = Regex.Match(val, @"-?(?:0x[0-9A-Fa-f]+|\d+)");
            if (!m.Success) return 0;
            string token = m.Value;
            if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return Convert.ToInt32(token, 16);
            return int.Parse(token);
        }

        private static byte[] UnpackMonochromeToAlpha(byte[] bitmaps, int byteOffset, int width, int height)
        {
            byte[] alpha = new byte[width * height];
            int bo = byteOffset;
            byte bits = 0;
            int bit = 0;

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    if ((bit++ & 7) == 0)
                    {
                        bits = (bo < bitmaps.Length) ? bitmaps[bo++] : (byte)0;
                    }
                    if ((bits & 0x80) != 0)
                    {
                        alpha[y * width + x] = 255;
                    }
                    bits <<= 1;
                }
            }

            return alpha;
        }

        private static BitmapSource BuildBitmap(byte[] alpha, int glyphWidth, int renderWidth, int height, int xOffset, int yOffset, int cellWidth, int cellHeight, double dpi, int scale)
        {
            int scaledW = cellWidth * scale;
            int scaledH = cellHeight * scale;

            var bgra = new byte[scaledW * scaledH * 4];

            for (int y = 0; y < height; y++)
            {
                int py = yOffset + y;
                if (py < 0 || py >= cellHeight) continue;

                for (int x = 0; x < renderWidth; x++)
                {
                    int px = xOffset + x;
                    if (px < 0 || px >= cellWidth) continue;

                    byte a = alpha[y * glyphWidth + x];
                    if (a == 0) continue;

                    for (int sy = 0; sy < scale; sy++)
                    {
                        for (int sx = 0; sx < scale; sx++)
                        {
                            int targetX = px * scale + sx;
                            int targetY = py * scale + sy;
                            int idx = (targetY * scaledW + targetX) * 4;

                            bgra[idx + 0] = 0x00; // B
                            bgra[idx + 1] = 0xFF; // G (#FFFF00 Yellow)
                            bgra[idx + 2] = 0xFF; // R
                            bgra[idx + 3] = 0xFF; // Alpha
                        }
                    }
                }
            }

            var bmp = BitmapSource.Create(scaledW, scaledH, 96 * dpi, 96 * dpi, PixelFormats.Bgra32, null, bgra, scaledW * 4);
            bmp.Freeze();
            return bmp;
        }

        private static List<VlwUnicodeRange> BuildUnicodeRanges(List<int> unicodes)
        {
            var list = new List<VlwUnicodeRange>();
            if (unicodes.Count == 0) return list;

            unicodes.Sort();

            int rangeStart = unicodes[0];
            int rangeEnd = unicodes[0];
            int count = 1;

            for (int i = 1; i < unicodes.Count; i++)
            {
                int current = unicodes[i];
                if (current == rangeEnd + 1)
                {
                    rangeEnd = current;
                    count++;
                }
                else
                {
                    list.Add(CreateRangeObj(rangeStart, rangeEnd, count));
                    rangeStart = current;
                    rangeEnd = current;
                    count = 1;
                }
            }
            list.Add(CreateRangeObj(rangeStart, rangeEnd, count));

            return list;
        }

        private static VlwUnicodeRange CreateRangeObj(int start, int end, int count)
        {
            string text = start == end
                ? $"• Single Character: 0x{start:X4} ({(IsPrintable(start) ? ((char)start).ToString() : "?")})"
                : $"• Range: 0x{start:X4} - 0x{end:X4} ({count} characters)";

            return new VlwUnicodeRange
            {
                StartCode = start,
                EndCode = end,
                Count = count,
                DisplayText = text
            };
        }

        private static bool IsPrintable(int uni)
        {
            return (uni > 31 && uni < 127) || (uni > 160);
        }

        private static string ExtractBlockContent(string text, string keyword)
        {
            int keyIdx = text.IndexOf(keyword, StringComparison.Ordinal);
            if (keyIdx < 0) return "";

            int openBrace = text.IndexOf('{', keyIdx);
            if (openBrace < 0) return "";

            int endLimit = text.Length;
            if (keyword.Equals("Bitmaps", StringComparison.Ordinal) || keyword.Equals("uint8_t", StringComparison.Ordinal))
            {
                int glyphIdx = text.IndexOf("GFXglyph", openBrace, StringComparison.Ordinal);
                if (glyphIdx > openBrace) endLimit = glyphIdx;
            }
            else if (keyword.Equals("GFXglyph", StringComparison.Ordinal))
            {
                int fontIdx = text.IndexOf("GFXfont", openBrace, StringComparison.Ordinal);
                if (fontIdx > openBrace) endLimit = fontIdx;
            }

            int closeBrace = text.LastIndexOf('}', endLimit - 1);
            if (closeBrace <= openBrace) return "";

            return text.Substring(openBrace + 1, closeBrace - openBrace - 1);
        }
    }
}
