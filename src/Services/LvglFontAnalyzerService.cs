using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ESP32_Wrangler.Services
{
    public class LvglAnalysisResult : IFontAnalysisResult
    {
        public string FileName { get; set; } = "";
        public long FileSizeBytes { get; set; }
        public int TotalHeight { get; set; }
        public int MaxWidth { get; set; }
        public bool IsMonospace { get; set; }
        public int GlyphCount => Glyphs.Count;
        public int FontSize { get; set; }
        public int Ascent { get; set; }
        public int Descent { get; set; }
        public int Bpp { get; set; } = 4;
        public List<VlwUnicodeRange> Ranges { get; set; } = new();
        public List<FontGlyphInfo> Glyphs { get; set; } = new();
        public string DetailedAnalysisText { get; set; } = "";
    }

    public static class LvglFontAnalyzerService
    {
        public static async Task<LvglAnalysisResult> AnalyzeAsync(string filePath, double dpiScale = 1.0, int zoomScale = 1)
        {
            if (!File.Exists(filePath))
                throw new FileNotFoundException("File not found", filePath);

            if (dpiScale <= 0) dpiScale = 1.0;
            if (zoomScale <= 0) zoomScale = 1;

            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext == ".bin")
            {
                return await Task.Run(() => AnalyzeBinary(filePath, dpiScale, zoomScale));
            }
            else if (ext == ".h" || ext == ".c")
            {
                return await Task.Run(() => AnalyzeHeader(filePath, dpiScale, zoomScale));
            }
            else
            {
                throw new NotSupportedException($"Unsupported LVGL font file extension: '{ext}'. Supported extensions are .bin, .c, and .h.");
            }
        }

        private static LvglAnalysisResult AnalyzeBinary(string filePath, double dpiScale, int zoomScale)
        {
            byte[] fileBytes = File.ReadAllBytes(filePath);
            var result = new LvglAnalysisResult
            {
                FileName = Path.GetFileName(filePath),
                FileSizeBytes = fileBytes.Length
            };

            using var ms = new MemoryStream(fileBytes);
            using var reader = new BinaryReader(ms);

            // 1. Read 'head' table
            if (fileBytes.Length < 48)
                throw new InvalidDataException("File is too small to be a valid LVGL binary font.");

            uint headRecordSize = reader.ReadUInt32();
            string headTag = Encoding.ASCII.GetString(reader.ReadBytes(4));
            if (headTag != "head")
                throw new InvalidDataException($"Expected 'head' table marker, found '{headTag}'.");

            uint version = reader.ReadUInt32();
            ushort tablesCount = reader.ReadUInt16();
            ushort fontSize = reader.ReadUInt16();
            ushort ascent = reader.ReadUInt16();
            short descent = reader.ReadInt16();
            ushort typoAscent = reader.ReadUInt16();
            short typoDescent = reader.ReadInt16();
            ushort typoLineGap = reader.ReadUInt16();
            short minY = reader.ReadInt16();
            short maxY = reader.ReadInt16();
            ushort defaultAdvanceWidth = reader.ReadUInt16();
            ushort kerningScale = reader.ReadUInt16();
            byte indexToLocFormat = reader.ReadByte();
            byte glyphIdFormat = reader.ReadByte();
            byte advanceWidthFormat = reader.ReadByte();
            byte bpp = reader.ReadByte();
            byte xyBits = reader.ReadByte();
            byte whBits = reader.ReadByte();
            byte advanceWidthBits = reader.ReadByte();
            byte compressionId = reader.ReadByte();
            byte subpixelsMode = reader.ReadByte();
            byte padding = reader.ReadByte();
            short underlinePos = reader.ReadInt16();
            ushort underlineThickness = reader.ReadUInt16();

            result.FontSize = fontSize;
            result.Ascent = ascent;
            result.Descent = descent;
            result.TotalHeight = Math.Max((int)fontSize, ascent - descent);
            result.Bpp = bpp > 0 ? bpp : 4;

            // Seek past head table according to record size
            ms.Position = headRecordSize;

            // 2. Locate tables: cmap, loca, glyf
            uint cmapOffset = 0, cmapSize = 0;
            uint locaOffset = 0, locaSize = 0;
            uint glyfOffset = 0, glyfSize = 0;

            while (ms.Position + 8 <= ms.Length)
            {
                long pos = ms.Position;
                uint recSize = reader.ReadUInt32();
                string tag = Encoding.ASCII.GetString(reader.ReadBytes(4));

                if (tag == "cmap")
                {
                    cmapOffset = (uint)pos;
                    cmapSize = recSize;
                }
                else if (tag == "loca")
                {
                    locaOffset = (uint)pos;
                    locaSize = recSize;
                }
                else if (tag == "glyf")
                {
                    glyfOffset = (uint)pos;
                    glyfSize = recSize;
                }

                if (recSize == 0) break;
                ms.Position = pos + recSize;
            }

            if (cmapOffset == 0 || glyfOffset == 0)
                throw new InvalidDataException("Missing essential tables ('cmap' or 'glyf') in LVGL font file.");

            // 3. Parse cmap subtables
            ms.Position = cmapOffset + 8; // skip size & tag
            uint subtableCount = reader.ReadUInt32();
            var unicodeToGlyphId = new SortedDictionary<int, int>();

            for (uint i = 0; i < subtableCount; i++)
            {
                uint dataOffset = reader.ReadUInt32();
                uint rangeStart = reader.ReadUInt32();
                ushort rangeLength = reader.ReadUInt16();
                ushort glyphIdStart = reader.ReadUInt16();
                ushort dataEntriesCount = reader.ReadUInt16();
                byte formatType = reader.ReadByte();
                byte cmapPad = reader.ReadByte();

                long nextSubtablePos = ms.Position;

                if (formatType == 0 || formatType == 2) // FORMAT0 or FORMAT0_TINY (continuous)
                {
                    for (int c = 0; c < rangeLength; c++)
                    {
                        int unicode = (int)rangeStart + c;
                        int glyphId = glyphIdStart + c;
                        unicodeToGlyphId[unicode] = glyphId;
                    }
                }
                else if (dataOffset > 0 && (formatType == 1 || formatType == 3)) // SPARSE
                {
                    ms.Position = cmapOffset + dataOffset;
                    for (int e = 0; e < dataEntriesCount; e++)
                    {
                        ushort codeDelta = reader.ReadUInt16();
                        ushort glyphDelta = reader.ReadUInt16();
                        int unicode = (int)rangeStart + codeDelta;
                        int glyphId = glyphIdStart + glyphDelta;
                        unicodeToGlyphId[unicode] = glyphId;
                    }
                }

                ms.Position = nextSubtablePos;
            }

            // 4. Parse loca table offsets
            var glyphOffsets = new List<uint>();
            if (locaOffset > 0)
            {
                ms.Position = locaOffset + 8;
                uint locaCount = reader.ReadUInt32();
                int bytesPerEntry = indexToLocFormat == 0 ? 2 : 4;

                // Support both standard LVGL (has locaCount) and legacy files
                long expectedEntries = (locaSize - 12) / bytesPerEntry;
                if (locaCount == 0 || locaCount > expectedEntries + 10)
                {
                    // Fallback to legacy format without locaCount header
                    ms.Position = locaOffset + 8;
                    locaCount = (uint)((locaSize - 8) / bytesPerEntry);
                }

                for (int i = 0; i < locaCount && ms.Position < locaOffset + locaSize; i++)
                {
                    uint off = indexToLocFormat == 0 ? reader.ReadUInt16() : reader.ReadUInt32();
                    glyphOffsets.Add(off);
                }
            }

            // 5. Parse glyf table and extract glyphs
            int maxWidth = 0;
            int totalXAdv = 0;
            int xadvCount = 0;
            int firstAdv = -1;
            bool isMonospace = true;

            byte[] glyfData = new byte[glyfSize - 8];
            Array.Copy(fileBytes, glyfOffset + 8, glyfData, 0, glyfData.Length);

            foreach (var kvp in unicodeToGlyphId)
            {
                int uni = kvp.Key;
                int gId = kvp.Value;

                if (gId < 0 || gId >= glyphOffsets.Count) continue;
                uint gOffset = glyphOffsets[gId];
                // loca offsets in standard LVGL binary fonts are relative to the start of the 'glyf' table header (8 bytes)
                int dataOffset = (int)(gOffset >= 8 ? gOffset - 8 : gOffset);
                if (dataOffset >= glyfData.Length) continue;

                var bs = new LvglBitStreamReader(glyfData, dataOffset);

                int advW = defaultAdvanceWidth;
                if (advanceWidthBits > 0)
                {
                    advW = (int)bs.ReadBits(advanceWidthBits);
                }
                // If advanceWidthFormat == 1, advW is in 1/16th pixels (fixed-point)
                if (advanceWidthFormat == 1)
                {
                    advW = (advW + 8) / 16;
                }

                int ofsX = bs.ReadBitsSigned(xyBits);
                int ofsY = bs.ReadBitsSigned(xyBits);
                int boxW = (int)bs.ReadBits(whBits);
                int boxH = (int)bs.ReadBits(whBits);

                if (firstAdv == -1) firstAdv = advW;
                else if (advW != firstAdv) isMonospace = false;
                totalXAdv += advW;
                xadvCount++;
                if (boxW > maxWidth) maxWidth = boxW;

                // Extract bitmap pixels
                byte[] grayPixels = LvglBitmapHelper.UnpackToGrayscale(glyfData, bs.BitPosition, boxW, boxH, bpp);

                int minX = Math.Min(0, ofsX);
                int maxX = Math.Max(advW, ofsX + boxW);
                int cellW = Math.Max(1, maxX - minX);
                int totalCellH = Math.Max(1, result.TotalHeight);
                int gx = ofsX - minX;
                int gy = result.Ascent - boxH - ofsY;

                double horizontalSpace = Math.Max(1.0, Math.Round((double)totalCellH / 12.0)) * zoomScale;
                var tileMargin = new System.Windows.Thickness(horizontalSpace, 1, horizontalSpace, 1);

                var glyphInfo = new FontGlyphInfo
                {
                    Unicode = uni,
                    Width = boxW,
                    Height = boxH,
                    DX = ofsX,
                    DY = ofsY,
                    XAdv = advW,
                    Offset = glyfOffset + 8 + gOffset,
                    IsPrintable = uni >= 32 && !char.IsControl((char)uni),
                    PixelBitmap = BuildGlyphTileBitmap(grayPixels, boxW, boxH, gx, gy, cellW, totalCellH, dpiScale, zoomScale),
                    CellWidthDip = (cellW * zoomScale) / dpiScale,
                    CellHeightDip = (totalCellH * zoomScale) / dpiScale,
                    TileMargin = tileMargin
                };

                result.Glyphs.Add(glyphInfo);
            }

            result.MaxWidth = maxWidth;
            result.IsMonospace = isMonospace && result.Glyphs.Count > 1;
            result.Ranges = BuildUnicodeRanges(result.Glyphs.Select(g => g.Unicode));
            result.DetailedAnalysisText = BuildDetailedText(result, "LVGL Binary Font (.bin)");

            return result;
        }

        private static LvglAnalysisResult AnalyzeHeader(string filePath, double dpiScale, int zoomScale)
        {
            string sourceText = File.ReadAllText(filePath);
            var result = new LvglAnalysisResult
            {
                FileName = Path.GetFileName(filePath),
                FileSizeBytes = new FileInfo(filePath).Length
            };

            // 1. Strip comments
            string cleanText = StripComments(sourceText);

            // 2. Extract BPP, Stride & Bitmap Format
            var bppMatch = Regex.Match(cleanText, @"\.bpp\s*=\s*(\d+)");
            int bpp = bppMatch.Success && int.TryParse(bppMatch.Groups[1].Value, out int b) ? b : 4;
            result.Bpp = bpp;

            var strideMatch = Regex.Match(cleanText, @"\.stride\s*=\s*(\d+)");
            int stride = strideMatch.Success && int.TryParse(strideMatch.Groups[1].Value, out int st) ? st : 0;

            var fmtMatch = Regex.Match(cleanText, @"\.bitmap_format\s*=\s*(\d+)");
            int bitmapFormat = fmtMatch.Success && int.TryParse(fmtMatch.Groups[1].Value, out int bf) ? bf : 0;

            // 3. Extract line_height & base_line
            var lineHMatch = Regex.Match(cleanText, @"\.line_height\s*=\s*(\d+)");
            var baseLMatch = Regex.Match(cleanText, @"\.base_line\s*=\s*(-?\d+)");
            if (lineHMatch.Success && int.TryParse(lineHMatch.Groups[1].Value, out int lh))
                result.TotalHeight = lh;
            if (baseLMatch.Success && int.TryParse(baseLMatch.Groups[1].Value, out int bl))
                result.Descent = -bl;
            result.Ascent = result.TotalHeight + result.Descent;
            result.FontSize = result.TotalHeight;

            // 4. Extract glyph_bitmap[]
            byte[] glyphBitmaps = ExtractByteArray(cleanText, "glyph_bitmap");

            // 5. Extract glyph_dsc[]
            var glyphDescriptors = ExtractGlyphDescriptors(cleanText);

            // 6. Extract cmaps
            var unicodeToGlyphId = ExtractCmaps(cleanText);

            int maxWidth = 0;
            int firstAdv = -1;
            bool isMonospace = true;

            foreach (var kvp in unicodeToGlyphId)
            {
                int uni = kvp.Key;
                int gId = kvp.Value;

                if (gId < 0 || gId >= glyphDescriptors.Count) continue;
                var dsc = glyphDescriptors[gId];

                // adv_w in LVGL C descriptors is fixed-point FP12.4 (divide by 16)
                int advW = (dsc.AdvW + 8) / 16;
                if (firstAdv == -1) firstAdv = advW;
                else if (advW != firstAdv) isMonospace = false;
                if (dsc.BoxW > maxWidth) maxWidth = dsc.BoxW;

                // Unpack or decompress bitmap pixels
                int byteOffset = dsc.BitmapIndex;
                byte[] grayPixels;
                if (bitmapFormat == 1 || bitmapFormat == 2)
                {
                    bool prefilter = (bitmapFormat == 1);
                    grayPixels = LvglFontDecompressor.Decompress(glyphBitmaps, byteOffset, dsc.BoxW, dsc.BoxH, bpp, prefilter);
                }
                else
                {
                    grayPixels = LvglBitmapHelper.UnpackToGrayscale(glyphBitmaps, byteOffset * 8, dsc.BoxW, dsc.BoxH, bpp, stride);
                }

                int minX = Math.Min(0, dsc.OfsX);
                int maxX = Math.Max(advW, dsc.OfsX + dsc.BoxW);
                int cellW = Math.Max(1, maxX - minX);
                int totalCellH = Math.Max(1, result.TotalHeight);
                int gx = dsc.OfsX - minX;
                int gy = result.Ascent - dsc.BoxH - dsc.OfsY;

                double horizontalSpace = Math.Max(1.0, Math.Round((double)totalCellH / 12.0)) * zoomScale;
                var tileMargin = new System.Windows.Thickness(horizontalSpace, 1, horizontalSpace, 1);

                var glyphInfo = new FontGlyphInfo
                {
                    Unicode = uni,
                    Width = dsc.BoxW,
                    Height = dsc.BoxH,
                    DX = dsc.OfsX,
                    DY = dsc.OfsY,
                    XAdv = advW,
                    Offset = dsc.BitmapIndex,
                    IsPrintable = uni >= 32 && !char.IsControl((char)uni),
                    PixelBitmap = BuildGlyphTileBitmap(grayPixels, dsc.BoxW, dsc.BoxH, gx, gy, cellW, totalCellH, dpiScale, zoomScale),
                    CellWidthDip = (cellW * zoomScale) / dpiScale,
                    CellHeightDip = (totalCellH * zoomScale) / dpiScale,
                    TileMargin = tileMargin
                };

                result.Glyphs.Add(glyphInfo);
            }

            result.MaxWidth = maxWidth;
            result.IsMonospace = isMonospace && result.Glyphs.Count > 1;
            result.Ranges = BuildUnicodeRanges(result.Glyphs.Select(g => g.Unicode));
            result.DetailedAnalysisText = BuildDetailedText(result, "LVGL C Header Font (.h)");

            return result;
        }

        private static string StripComments(string text)
        {
            var blockComments = @"/\*(.*?)\*/";
            var lineComments = @"//(.*?)\r?\n";
            string noBlock = Regex.Replace(text, blockComments, "", RegexOptions.Singleline);
            return Regex.Replace(noBlock, lineComments, "\n");
        }

        private static byte[] ExtractByteArray(string text, string arrayName)
        {
            var match = Regex.Match(text, arrayName + @"\s*\[\s*\]\s*=\s*\{([^}]+)\}", RegexOptions.Singleline);
            if (!match.Success) return Array.Empty<byte>();

            string body = match.Groups[1].Value;
            var parts = body.Split(new[] { ',', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var list = new List<byte>();
            foreach (var p in parts)
            {
                string s = p.Trim();
                if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                {
                    if (byte.TryParse(s[2..], System.Globalization.NumberStyles.HexNumber, null, out byte b))
                        list.Add(b);
                }
                else if (byte.TryParse(s, out byte b))
                {
                    list.Add(b);
                }
            }
            return list.ToArray();
        }

        private struct RawGlyphDsc
        {
            public int BitmapIndex;
            public int AdvW;
            public int BoxW;
            public int BoxH;
            public int OfsX;
            public int OfsY;
        }

        private static List<RawGlyphDsc> ExtractGlyphDescriptors(string text)
        {
            var list = new List<RawGlyphDsc>();
            var arrayMatch = Regex.Match(text, @"glyph_dsc\s*\[\s*\]\s*=\s*\{([\s\S]+?)\};", RegexOptions.Singleline);
            if (!arrayMatch.Success) return list;

            string content = arrayMatch.Groups[1].Value;
            var structMatches = Regex.Matches(content, @"\{([^}]+)\}");
            foreach (Match m in structMatches)
            {
                string s = m.Groups[1].Value;
                var dsc = new RawGlyphDsc();

                var mBmp = Regex.Match(s, @"\.bitmap_index\s*=\s*(\d+)");
                var mAdv = Regex.Match(s, @"\.adv_w\s*=\s*(\d+)");
                var mBoxW = Regex.Match(s, @"\.box_w\s*=\s*(\d+)");
                var mBoxH = Regex.Match(s, @"\.box_h\s*=\s*(\d+)");
                var mOfsX = Regex.Match(s, @"\.ofs_x\s*=\s*(-?\d+)");
                var mOfsY = Regex.Match(s, @"\.ofs_y\s*=\s*(-?\d+)");

                if (mBmp.Success) int.TryParse(mBmp.Groups[1].Value, out dsc.BitmapIndex);
                if (mAdv.Success) int.TryParse(mAdv.Groups[1].Value, out dsc.AdvW);
                if (mBoxW.Success) int.TryParse(mBoxW.Groups[1].Value, out dsc.BoxW);
                if (mBoxH.Success) int.TryParse(mBoxH.Groups[1].Value, out dsc.BoxH);
                if (mOfsX.Success) int.TryParse(mOfsX.Groups[1].Value, out dsc.OfsX);
                if (mOfsY.Success) int.TryParse(mOfsY.Groups[1].Value, out dsc.OfsY);

                list.Add(dsc);
            }
            return list;
        }

        private static Dictionary<string, List<ushort>> ExtractUnicodeLists(string text)
        {
            var result = new Dictionary<string, List<ushort>>(StringComparer.Ordinal);
            var matches = Regex.Matches(text, @"(?:uint16_t|unsigned\s+short)\s+(\w+)\s*\[\s*\]\s*=\s*\{([\s\S]+?)\};", RegexOptions.Singleline);
            foreach (Match m in matches)
            {
                string arrayName = m.Groups[1].Value.Trim();
                string arrayBody = m.Groups[2].Value;

                var list = new List<ushort>();
                var tokens = arrayBody.Split(new[] { ',', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var tok in tokens)
                {
                    string s = tok.Trim();
                    if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                    {
                        if (ushort.TryParse(s[2..], System.Globalization.NumberStyles.HexNumber, null, out ushort val))
                            list.Add(val);
                    }
                    else if (ushort.TryParse(s, out ushort val))
                    {
                        list.Add(val);
                    }
                }
                result[arrayName] = list;
            }
            return result;
        }

        private static SortedDictionary<int, int> ExtractCmaps(string text)
        {
            var map = new SortedDictionary<int, int>();
            var unicodeLists = ExtractUnicodeLists(text);

            var cmapArrayMatch = Regex.Match(text, @"cmaps\s*\[\s*\]\s*=\s*\{([\s\S]+?)\};", RegexOptions.Singleline);
            if (!cmapArrayMatch.Success) return map;

            string content = cmapArrayMatch.Groups[1].Value;
            var subtableMatches = Regex.Matches(content, @"\{([^}]+)\}");

            foreach (Match sm in subtableMatches)
            {
                string s = sm.Groups[1].Value;
                var rStart = Regex.Match(s, @"\.range_start\s*=\s*(\d+)");
                var rLen = Regex.Match(s, @"\.range_length\s*=\s*(\d+)");
                var gStart = Regex.Match(s, @"\.glyph_id_start\s*=\s*(\d+)");
                var uListMatch = Regex.Match(s, @"\.unicode_list\s*=\s*(\w+)");
                var listLenMatch = Regex.Match(s, @"\.list_length\s*=\s*(\d+)");

                if (rStart.Success && gStart.Success)
                {
                    int start = int.Parse(rStart.Groups[1].Value);
                    int gId = int.Parse(gStart.Groups[1].Value);
                    string uListName = uListMatch.Success ? uListMatch.Groups[1].Value : "NULL";

                    if (uListName != "NULL" && unicodeLists.TryGetValue(uListName, out var offsets))
                    {
                        // SPARSE / SPARSE_TINY subtable: codepoint = range_start + offset
                        for (int i = 0; i < offsets.Count; i++)
                        {
                            int codepoint = start + offsets[i];
                            map[codepoint] = gId + i;
                        }
                    }
                    else if (rLen.Success)
                    {
                        // FORMAT0 / FORMAT0_TINY: continuous range
                        int len = int.Parse(rLen.Groups[1].Value);
                        for (int i = 0; i < len; i++)
                        {
                            map[start + i] = gId + i;
                        }
                    }
                }
            }

            return map;
        }

        private static ImageSource? BuildGlyphTileBitmap(
            byte[] grayPixels, 
            int boxW, int boxH, 
            int gx, int gy, 
            int cellW, int cellH, 
            double dpiScale, int zoomScale)
        {
            if (cellW <= 0 || cellH <= 0) return null;

            int scaledW = cellW * zoomScale;
            int scaledH = cellH * zoomScale;
            var wbm = new WriteableBitmap(scaledW, scaledH, 96 * dpiScale, 96 * dpiScale, PixelFormats.Bgra32, null);
            byte[] bgra = new byte[scaledW * scaledH * 4];

            if (boxW > 0 && boxH > 0 && grayPixels != null && grayPixels.Length > 0)
            {
                // Render text with alpha blending onto a transparent / dark tile
                for (int y = 0; y < boxH; y++)
                {
                    int targetY = gy + y;
                    if (targetY < 0 || targetY >= cellH) continue; // Out of bounds safety clipping

                    for (int x = 0; x < boxW; x++)
                    {
                        int targetX = gx + x;
                        if (targetX < 0 || targetX >= cellW) continue; // Out of bounds safety clipping

                        byte a = grayPixels[y * boxW + x];
                        if (a == 0) continue;

                        // Text color: Consistent Yellow (#FFFF00) matching VLW and Adafruit GFX
                        byte r = 255, g = 255, b = 0;

                        for (int zy = 0; zy < zoomScale; zy++)
                        {
                            for (int zx = 0; zx < zoomScale; zx++)
                            {
                                int px = (targetX * zoomScale) + zx;
                                int py = (targetY * zoomScale) + zy;
                                if (px < 0 || px >= scaledW || py < 0 || py >= scaledH) continue;

                                int idx = (py * scaledW + px) * 4;
                                bgra[idx] = (byte)((b * a) / 255);
                                bgra[idx + 1] = (byte)((g * a) / 255);
                                bgra[idx + 2] = (byte)((r * a) / 255);
                                bgra[idx + 3] = a;
                            }
                        }
                    }
                }
            }

            wbm.WritePixels(new System.Windows.Int32Rect(0, 0, scaledW, scaledH), bgra, scaledW * 4, 0);
            wbm.Freeze();
            return wbm;
        }

        private static List<VlwUnicodeRange> BuildUnicodeRanges(IEnumerable<int> unicodes)
        {
            var sorted = unicodes.Distinct().OrderBy(u => u).ToList();
            var ranges = new List<VlwUnicodeRange>();
            if (sorted.Count == 0) return ranges;

            int start = sorted[0];
            int prev = start;
            int count = 1;

            for (int i = 1; i < sorted.Count; i++)
            {
                int curr = sorted[i];
                if (curr == prev + 1)
                {
                    prev = curr;
                    count++;
                }
                else
                {
                    ranges.Add(new VlwUnicodeRange
                    {
                        StartCode = start,
                        EndCode = prev,
                        Count = count,
                        DisplayText = $"U+{start:X4} - U+{prev:X4} ({count} chars)"
                    });
                    start = curr;
                    prev = curr;
                    count = 1;
                }
            }

            ranges.Add(new VlwUnicodeRange
            {
                StartCode = start,
                EndCode = prev,
                Count = count,
                DisplayText = $"U+{start:X4} - U+{prev:X4} ({count} chars)"
            });

            return ranges;
        }

        private static string BuildDetailedText(LvglAnalysisResult res, string formatLabel)
        {
            var sb = new StringBuilder();
            sb.AppendLine("================================================================================");
            sb.AppendLine($"  {formatLabel} Analysis Report");
            sb.AppendLine("================================================================================");
            sb.AppendLine($"Filename        : {res.FileName}");
            sb.AppendLine($"Size on Disk    : {res.FileSizeBytes / 1024.0:F1} KB ({res.FileSizeBytes:N0} bytes)");
            sb.AppendLine($"Anti-Aliasing   : {res.Bpp} bpp ({(1 << res.Bpp)} shades)");
            sb.AppendLine($"Font Height     : {res.TotalHeight} px (Ascent: {res.Ascent}, Descent: {res.Descent})");
            sb.AppendLine($"Max Width       : {res.MaxWidth} px");
            sb.AppendLine($"Monospace       : {(res.IsMonospace ? "Yes" : "No (Proportional)")}");
            sb.AppendLine($"Glyph Count     : {res.GlyphCount} characters");
            sb.AppendLine();
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine("  Included Unicode Ranges");
            sb.AppendLine("--------------------------------------------------------------------------------");
            foreach (var r in res.Ranges)
            {
                sb.AppendLine($"  • {r.DisplayText}");
            }
            sb.AppendLine();
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine("  Glyph Metrics Detail (First 100 characters)");
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine("  Code   Char  Advance  Box(WxH)   Offset(X,Y)  Bitmap Offset");
            sb.AppendLine("  -----------------------------------------------------------");
            foreach (var g in res.Glyphs.Take(100))
            {
                char ch = g.IsPrintable ? (char)g.Unicode : ' ';
                sb.AppendLine($"  U+{g.Unicode:X4}  '{ch}'   {g.XAdv,4} px   {g.Width,3}x{g.Height,-3}   ({g.DX,3},{g.DY,3})      byte {g.Offset}");
            }
            if (res.Glyphs.Count > 100)
            {
                sb.AppendLine($"  ... and {res.Glyphs.Count - 100} more characters.");
            }
            return sb.ToString();
        }
    }
}
