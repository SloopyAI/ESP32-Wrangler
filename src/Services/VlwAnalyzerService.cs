using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ESP32_Wrangler.Services
{
    public class VlwUnicodeRange
    {
        public int StartCode { get; set; }
        public int EndCode { get; set; }
        public int Count { get; set; }
        public string DisplayText { get; set; } = "";

        public override string ToString() => DisplayText;
    }

    public class VlwGlyphInfo : INotifyPropertyChanged
    {
        public int Unicode { get; set; }
        public int Height { get; set; }
        public int Width { get; set; }
        public int XAdv { get; set; }
        public int DY { get; set; }
        public int DX { get; set; }
        public int Offset { get; set; }   // TRUE file offset of this glyph's bitmap (computed, not stored in file)
        public string DisplayText { get; set; } = "";
        public bool IsPrintable { get; set; }

        // Dynamic tile spacing (proportional to font size)
        public System.Windows.Thickness TileMargin { get; set; } = new System.Windows.Thickness(4, 2, 4, 2);
        public ImageSource? PixelBitmap { get; set; }
        public double CellWidthDip { get; set; }
        public double CellHeightDip { get; set; }
        public string ToolTipText => $"U+{Unicode:X4}";

        public static readonly Brush DefaultBg = System.Windows.Media.Brushes.Transparent;
        public static readonly Brush SelectedBg = MakeFrozen(0x00, 0x3D, 0x66);

        private static Brush MakeFrozen(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        private Brush _highlightBg = DefaultBg;
        public Brush HighlightBg
        {
            get => _highlightBg;
            set
            {
                if (ReferenceEquals(_highlightBg, value)) return;
                _highlightBg = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HighlightBg)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public class VlwAnalysisResult
    {
        public string FileName { get; set; } = "";
        public long FileSizeBytes { get; set; }
        public int TotalHeight { get; set; }
        public int MaxWidth { get; set; }
        public string ShowcaseText { get; set; } = "";
        public string RangesSummary { get; set; } = "";
        public string DetailedAnalysisText { get; set; } = "";
        public bool IsMonospace { get; set; }
        
        public List<VlwGlyphInfo> Glyphs { get; set; } = new();
        public List<VlwUnicodeRange> Ranges { get; set; } = new();

        // Extended stats for detailed view
        public int GlyphCount { get; set; }
        public int FontSize { get; set; }
        public int Ascent { get; set; }
        public int Descent { get; set; }
    }

    public static class VlwAnalyzerService
    {
        private const int SaneLimit = 1024; // any glyph value beyond this is treated as corrupt

        private static bool IsSane(int w, int h, int xadv, int dy, int dx) =>
            Math.Abs((long)w) <= SaneLimit && Math.Abs((long)h) <= SaneLimit &&
            Math.Abs((long)xadv) <= SaneLimit && Math.Abs((long)dy) <= SaneLimit &&
            Math.Abs((long)dx) <= SaneLimit;

        public static async Task<VlwAnalysisResult> AnalyzeAsync(string filePath, bool buildBitmaps = false, double dpiScale = 1.0)
        {
            var result = new VlwAnalysisResult
            {
                FileName = Path.GetFileName(filePath),
                FileSizeBytes = new FileInfo(filePath).Length
            };
            if (dpiScale <= 0) dpiScale = 1.0;

            await Task.Run(() =>
            {
                string ext = Path.GetExtension(filePath).ToLowerInvariant();
                byte[]? inMemoryBytes = null;
                if (ext == ".h" || ext == ".c")
                {
                    inMemoryBytes = ExtractVlwBytesFromHeader(filePath);
                    result.FileSizeBytes = inMemoryBytes.Length;
                }

                using Stream stream = inMemoryBytes != null
                    ? new MemoryStream(inMemoryBytes, writable: false)
                    : new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new BinaryReader(stream);

                if (stream.Length < 24) throw new InvalidDataException("Not a VLW file (too short).");

                // VLW Header (24 bytes)
                // gCount, version, fontSize, reserved, ascent, descent (all Big Endian int32)
                result.GlyphCount = ReadBigEndianInt32(reader);
                int version = ReadBigEndianInt32(reader);
                result.FontSize = ReadBigEndianInt32(reader);
                int reserved = ReadBigEndianInt32(reader);
                result.Ascent = ReadBigEndianInt32(reader);
                result.Descent = ReadBigEndianInt32(reader);

                result.TotalHeight = result.Ascent + result.Descent;

                // Never trust gCount: it cannot exceed what the file can physically hold
                long maxPossible = (stream.Length - 24) / 28;
                int count = (int)Math.Clamp((long)result.GlyphCount, 0L, Math.Min(maxPossible, (long)int.MaxValue));

                // Bitmaps are only drawn for sane metrics
                if (Math.Abs((long)result.Ascent) > SaneLimit || Math.Abs((long)result.Descent) > SaneLimit)
                    buildBitmaps = false;

                List<int> unicodes = new List<int>(count);
                int maxWidth = 0;
                bool isMonospace = true;
                int firstXadv = -1;
                StringBuilder showcaseBuilder = new StringBuilder();

                int parsed = 0;
                int cellTop = 0;
                int cellBottom = Math.Max(1, result.Ascent + result.Descent);

                for (int i = 0; i < count; i++)
                {
                    if (stream.Position + 28 > stream.Length) break; // EOF safeguard

                    int uni = ReadBigEndianInt32(reader);
                    int h = ReadBigEndianInt32(reader);
                    int w = ReadBigEndianInt32(reader);
                    int xadv = ReadBigEndianInt32(reader);
                    int dy = ReadBigEndianInt32(reader);
                    int dx = ReadBigEndianInt32(reader);
                    int offset = ReadBigEndianInt32(reader);

                    unicodes.Add(uni);
                    parsed++;

                    // Shared vertical extent so every cell has the same height and baseline
                    if (w > 0 && h > 0 && IsSane(w, h, xadv, dy, dx))
                    {
                        int top = result.Ascent - dy;
                        cellTop = Math.Min(cellTop, top);
                        cellBottom = Math.Max(cellBottom, top + h);
                    }
                    if (w > maxWidth) maxWidth = w;
                    
                    if (firstXadv == -1) firstXadv = xadv;
                    else if (xadv != firstXadv) isMonospace = false;

                    bool printable = IsPrintable(uni);
                    string text = printable ? $"{(char)uni} " : $"[0x{uni:X4}] ";
                    result.Glyphs.Add(new VlwGlyphInfo
                    {
                        Unicode = uni,
                        Height = h,
                        Width = w,
                        XAdv = xadv,
                        DY = dy,
                        DX = dx,
                        Offset = offset,
                        DisplayText = text,
                        IsPrintable = printable
                    });

                    // Append to showcase: print hex if unprintable, otherwise the char
                    showcaseBuilder.Append(text);
                }

                // Pass 2: pixel data. Bitmaps follow ALL headers, back to back, in glyph order.
                // (The 7th header int is padding, NOT an offset.) Only valid if every header was read.
                if (parsed == count)
                {
                    long cursor = stream.Position;
                    foreach (var g in result.Glyphs)
                    {
                        long len = (g.Width > 0 && g.Height > 0) ? (long)g.Width * g.Height : 0;
                        g.Offset = (int)Math.Min(cursor, (long)int.MaxValue);
                        if (len == 0) continue;
                        if (len > int.MaxValue || cursor + len > stream.Length) break; // truncated file

                        byte[] alpha = reader.ReadBytes((int)len);
                        cursor += len;

                        if (buildBitmaps && IsSane(g.Width, g.Height, g.XAdv, g.DY, g.DX))
                            BuildCell(g, alpha, result.Ascent, cellTop, cellBottom, dpiScale);
                    }
                }

                // Set proportional tile margins to mimic space characters, giving a similar spread to the TTF preview
                double horizontalSpace = Math.Max(1.0, Math.Round(result.FontSize / 12.0));
                var fontProportionalMargin = new System.Windows.Thickness(horizontalSpace, 1, horizontalSpace, 1);

                // Every glyph receives font-proportional margins; blank ones also receive DIP sizes
                if (buildBitmaps)
                {
                    foreach (var g in result.Glyphs)
                    {
                        g.TileMargin = fontProportionalMargin;
                        if (g.PixelBitmap == null)
                        {
                            g.CellWidthDip = Math.Clamp(g.XAdv, 1, SaneLimit) / dpiScale;
                            g.CellHeightDip = (cellBottom - cellTop) / dpiScale;
                        }
                    }
                }

                result.MaxWidth = maxWidth;
                result.IsMonospace = isMonospace;
                result.ShowcaseText = showcaseBuilder.ToString().Trim();
                
                result.Ranges = BuildUnicodeRanges(unicodes);
                result.RangesSummary = string.Join("\n", result.Ranges.Select(r => r.DisplayText));

                // Build detailed statistics text table matching Python output format
                result.DetailedAnalysisText = BuildDetailedAnalysisTable(result, version);
            });

            return result;
        }

        private static readonly byte[] GammaTable = InitGammaTable();

        private static byte[] InitGammaTable()
        {
            var table = new byte[256];
            for (int i = 0; i < 256; i++)
            {
                table[i] = (byte)Math.Round(Math.Pow(i / 255.0, 2.2) * 255.0);
            }
            return table;
        }

        /// <summary>
        /// Composes one glyph into a fixed-height cell on the shared baseline, placed using dX/dY/xAdv.
        /// Values are bounded by SaneLimit by the caller, so no integer overflow is possible.
        /// </summary>
        private static void BuildCell(VlwGlyphInfo g, byte[] alpha, int ascent, int cellTop, int cellBottom, double dpi)
        {
            int minX = Math.Min(0, g.DX);
            int maxX = Math.Max(g.XAdv, g.DX + g.Width);
            int cellW = Math.Max(1, maxX - minX);
            int cellH = cellBottom - cellTop;          // identical for every glyph so baselines line up
            int gx = g.DX - minX;                      // glyph left inside the cell
            int gy = (ascent - g.DY) - cellTop;        // glyph top inside the cell

            var bgra = new byte[cellW * cellH * 4];
            for (int row = 0; row < g.Height; row++)
            {
                for (int col = 0; col < g.Width; col++)
                {
                    byte rawA = alpha[row * g.Width + col];
                    if (rawA == 0) continue;
                    byte a = rawA;                      // Direct linear alpha for crisp preview rendering
                    int d = ((gy + row) * cellW + gx + col) * 4;
                    bgra[d] = 0x00;       // B
                    bgra[d + 1] = 0xFF;   // G (#FFFF00 Yellow)
                    bgra[d + 2] = 0xFF;   // R
                    bgra[d + 3] = a;      // Gamma-corrected alpha
                }
            }

            // DPI = 96*scale so one image pixel is exactly one device pixel
            var bmp = BitmapSource.Create(cellW, cellH, 96 * dpi, 96 * dpi, PixelFormats.Bgra32, null, bgra, cellW * 4);
            bmp.Freeze(); // built on a worker thread; must be frozen for the UI thread
            g.PixelBitmap = bmp;
            g.CellWidthDip = cellW / dpi;
            g.CellHeightDip = cellH / dpi;
        }

        private static string BuildDetailedAnalysisTable(VlwAnalysisResult result, int version)
        {
            var sb = new StringBuilder(result.Glyphs.Count * 90);
            sb.AppendLine("=====================================================================================");
            sb.AppendLine("VLW FONT ANALYZER - DETAILED GLYPH METRICS");
            sb.AppendLine($"File: {result.FileName}");
            sb.AppendLine($"Size: {result.FileSizeBytes:N0} bytes");
            sb.AppendLine("=====================================================================================");
            sb.AppendLine($"Total Glyphs (gCount) : {result.GlyphCount}");
            sb.AppendLine($"Font Version          : {version}");
            sb.AppendLine($"Font Size             : {result.FontSize} pt");
            sb.AppendLine($"Ascent                : {result.Ascent} px");
            sb.AppendLine($"Descent               : {result.Descent} px");
            sb.AppendLine("-------------------------------------------------------------------------------------");
            sb.AppendLine("GLYPH METRICS DIAGRAM:");
            sb.AppendLine("(Cursor X, Y)");
            sb.AppendLine("       +-------------------------------------------------------------+");
            sb.AppendLine("       |                                                             |");
            sb.AppendLine("       |             <------- Width ------->                         |");
            sb.AppendLine("       |             +---------------------+  ^                      |");
            sb.AppendLine("       |   |         |       ######        |  |                      |");
            sb.AppendLine("       |   |         |      ##    ##       |  |                      |");
            sb.AppendLine("       | (Offset Y)  |      ##    ##       | Height                  |");
            sb.AppendLine(" ------|---V---------|-------######--------|--|----------------------| Baseline");
            sb.AppendLine("       |             |            ##       |  |                      |");
            sb.AppendLine("       |             |            ##       |  |                      |");
            sb.AppendLine("       |             |      #######        |  |                      |");
            sb.AppendLine("       |             +---------------------+  v                      |");
            sb.AppendLine("       |             ^                                               |");
            sb.AppendLine("       |<-dX (Xpos) ->                                               |");
            sb.AppendLine("       |                                                             |");
            sb.AppendLine("       |<----------------------- xAdv ------------------------------>|");
            sb.AppendLine("       +-------------------------------------------------------------+");
            sb.AppendLine("                                                               (Next Cursor X, Y)");
            sb.AppendLine("-------------------------------------------------------------------------------------");
            sb.AppendLine($"{"Unicode",-10} | {"Char",-6} | {"Width",-6} | {"Height",-7} | {"xAdv",-5} | {"dY",-4} | {"dX",-4} | {"Offset"}");
            sb.AppendLine("-------------------------------------------------------------------------------------");

            int minUnicode = 0xFFFF;
            int maxUnicode = 0;
            int printableCount = 0;

            foreach (var g in result.Glyphs)
            {
                if (g.Unicode < minUnicode) minUnicode = g.Unicode;
                if (g.Unicode > maxUnicode) maxUnicode = g.Unicode;

                string charStr;
                if (g.IsPrintable)
                {
                    charStr = ((char)g.Unicode).ToString();
                    printableCount++;
                }
                else
                {
                    charStr = "?";
                }

                sb.AppendLine($"0x{g.Unicode:X4}     | {charStr,-6} | {g.Width,-6} | {g.Height,-7} | {g.XAdv,-5} | {g.DY,-4} | {g.DX,-4} | 0x{g.Offset:X8}");
            }

            sb.AppendLine("-------------------------------------------------------------------------------------");
            sb.AppendLine("FONT SUMMARY:");
            if (result.Glyphs.Count > 0)
            {
                string minChar = (minUnicode < 256 && IsPrintable(minUnicode)) ? ((char)minUnicode).ToString() : "?";
                string maxChar = (maxUnicode < 256 && IsPrintable(maxUnicode)) ? ((char)maxUnicode).ToString() : "?";
                sb.AppendLine($"Lowest Unicode Code  : 0x{minUnicode:X4} ({minChar})");
                sb.AppendLine($"Highest Unicode Code : 0x{maxUnicode:X4} ({maxChar})");
                sb.AppendLine($"Printable Characters : {printableCount} of {result.GlyphCount}");
            }
            else
            {
                sb.AppendLine("No glyph data found.");
            }
            sb.AppendLine("=====================================================================================");

            return sb.ToString();
        }

        private static int ReadBigEndianInt32(BinaryReader reader)
        {
            var bytes = reader.ReadBytes(4);
            if (BitConverter.IsLittleEndian) Array.Reverse(bytes);
            return BitConverter.ToInt32(bytes, 0);
        }

        private static bool IsPrintable(int uni)
        {
            // Simple check: exclude control chars (0-31, 127) and unused blocks
            return (uni > 31 && uni < 127) || (uni > 160);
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
            list.Add(CreateRangeObj(rangeStart, rangeEnd, count)); // flush last

            return list;
        }

        private static VlwUnicodeRange CreateRangeObj(int start, int end, int count)
        {
            string text = start == end
                ? $"\u2022 Single Character: 0x{start:X4} ({(IsPrintable(start) ? ((char)start).ToString() : "?")})"
                : $"\u2022 Range: 0x{start:X4} - 0x{end:X4} ({count} characters)";

            return new VlwUnicodeRange
            {
                StartCode = start,
                EndCode = end,
                Count = count,
                DisplayText = text
            };
        }

        public static byte[] ExtractVlwBytesFromHeader(string filePath)
        {
            string text = File.ReadAllText(filePath);
            
            // Find opening brace of the PROGMEM / uint8_t byte array
            int braceOpen = text.IndexOf('{');
            int braceClose = text.LastIndexOf('}');
            if (braceOpen == -1 || braceClose == -1 || braceClose <= braceOpen)
                throw new InvalidDataException("Could not locate C array '{ ... }' in font header.");

            var bytes = new List<byte>(Math.Min(1024 * 1024, (braceClose - braceOpen) / 4));
            ReadOnlySpan<char> span = text.AsSpan(braceOpen + 1, braceClose - braceOpen - 1);

            int i = 0;
            while (i < span.Length)
            {
                // Skip whitespace, comments, commas, etc.
                if (span[i] == '/' && i + 1 < span.Length)
                {
                    if (span[i + 1] == '/')
                    {
                        // Skip line comment
                        while (i < span.Length && span[i] != '\n') i++;
                        continue;
                    }
                    if (span[i + 1] == '*')
                    {
                        // Skip block comment
                        i += 2;
                        while (i + 1 < span.Length && !(span[i] == '*' && span[i + 1] == '/')) i++;
                        i += 2;
                        continue;
                    }
                }

                // Match hex literals: 0x..
                if (span[i] == '0' && i + 1 < span.Length && (span[i + 1] == 'x' || span[i + 1] == 'X'))
                {
                    i += 2;
                    int val = 0;
                    int digits = 0;
                    while (i < span.Length && digits < 2)
                    {
                        char c = span[i];
                        int d = c switch
                        {
                            >= '0' and <= '9' => c - '0',
                            >= 'a' and <= 'f' => c - 'a' + 10,
                            >= 'A' and <= 'F' => c - 'A' + 10,
                            _ => -1
                        };
                        if (d == -1) break;
                        val = (val << 4) | d;
                        digits++;
                        i++;
                    }
                    if (digits > 0)
                    {
                        bytes.Add((byte)val);
                    }
                    continue;
                }

                i++;
            }

            if (bytes.Count < 24)
                throw new InvalidDataException("Extracted byte array is too short to be a valid VLW font.");

            return bytes.ToArray();
        }
    }
}

