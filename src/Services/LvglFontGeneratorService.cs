using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using FreeTypeSharp;
using static FreeTypeSharp.FT;

namespace ESP32_Wrangler.Services
{
    public class LvglGeneratorOptions
    {
        public int Bpp { get; set; } = 4; // 1, 2, 4, 8
        public string FontName { get; set; } = "my_font";
        public bool GenerateCSource { get; set; } = true;
        public bool GenerateHeader
        {
            get => GenerateCSource;
            set => GenerateCSource = value;
        }
        public bool GenerateBinary { get; set; } = true;
    }

    public class LvglGeneratorResult
    {
        public string? BinPath { get; set; }
        public string? CSourcePath { get; set; }
        public string? HeaderPath
        {
            get => CSourcePath;
            set => CSourcePath = value;
        }
        public int GlyphCount { get; set; }
        public int FontSize { get; set; }
        public int Bpp { get; set; }
        public long BinSizeBytes { get; set; }
        public long CSourceSizeBytes { get; set; }
        public long HeaderSizeBytes
        {
            get => CSourceSizeBytes;
            set => CSourceSizeBytes = value;
        }
    }

    public static class LvglFontGeneratorService
    {
        [DllImport("freetype", CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe void FT_GlyphSlot_Embolden(FT_GlyphSlotRec_* slot);

        private class RenderedGlyph
        {
            public int Unicode;
            public int BoxW;
            public int BoxH;
            public int AdvW;   // In normal pixels
            public int OfsX;
            public int OfsY;
            public byte[] RawPixels = Array.Empty<byte>();
            public byte[] PackedBitmap = Array.Empty<byte>();
            public int BitmapByteOffset;
        }

        public static async Task<LvglGeneratorResult> GenerateAsync(
            string fontFilePath,
            int fontSizePixels,
            List<int> unicodes,
            string targetBinPath,
            string targetHeaderPath,
            FontStyle fontStyle,
            FontWeight fontWeight,
            LvglGeneratorOptions options)
        {
            var result = new LvglGeneratorResult
            {
                FontSize = fontSizePixels,
                Bpp = options.Bpp
            };

            await Task.Run(() =>
            {
                unsafe
                {
                    FT_LibraryRec_* library = null;
                    FT_FaceRec_* face = null;
                    FT_FaceRec_* faFace = null;

                    try
                    {
                        if (FT_Init_FreeType(&library) != FT_Error.FT_Err_Ok)
                            throw new Exception("Failed to initialize FreeType.");

                        byte[] pathBytes = Encoding.UTF8.GetBytes(fontFilePath + "\0");
                        fixed (byte* pPath = pathBytes)
                        {
                            if (FT_New_Face(library, pPath, 0, &face) != FT_Error.FT_Err_Ok)
                                throw new Exception($"Failed to load font file: {fontFilePath}");
                        }

                        FT_Set_Pixel_Sizes(face, 0, (uint)fontSizePixels);

                        // Handle Synthetic Italic / Oblique
                        bool isItalic = (face->style_flags & 1) != 0;
                        bool reqItalic = fontStyle == FontStyles.Italic || fontStyle == FontStyles.Oblique;
                        if (reqItalic && !isItalic)
                        {
                            FT_Matrix_ matrix;
                            matrix.xx = 1 << 16;
                            matrix.xy = (int)(Math.Tan(15 * Math.PI / 180) * 65536.0); // 15-degree shear
                            matrix.yx = 0;
                            matrix.yy = 1 << 16;
                            FT_Set_Transform(face, &matrix, null);
                        }

                        // Handle Synthetic Bold
                        bool isNativeBold = (face->style_flags & 2) != 0;
                        bool reqBold = fontWeight >= FontWeights.SemiBold;
                        bool syntheticBold = reqBold && !isNativeBold;

                        // Optional fallback face for FontAwesome / LVGL symbols
                        string? faPath = MainWindow.GetFontAwesomeAssetPath();
                        if (!string.IsNullOrEmpty(faPath) && File.Exists(faPath))
                        {
                            byte[] faBytes = Encoding.UTF8.GetBytes(faPath + "\0");
                            fixed (byte* pFa = faBytes)
                            {
                                FT_FaceRec_* loadedFaFace = null;
                                if (FT_New_Face(library, pFa, 0, &loadedFaFace) == FT_Error.FT_Err_Ok)
                                {
                                    FT_Set_Pixel_Sizes(loadedFaFace, 0, (uint)fontSizePixels);
                                    faFace = loadedFaFace;
                                }
                            }
                        }

                        int faceUnits = face->units_per_EM;
                        double scale = faceUnits > 0 ? (double)fontSizePixels / faceUnits : 1.0;
                        int ascent = faceUnits > 0 ? (int)Math.Round(face->ascender * scale) : (int)(fontSizePixels * 0.8);
                        int descent = faceUnits > 0 ? (int)Math.Round(face->descender * scale) : -(int)(fontSizePixels * 0.2);
                        int lineHeight = Math.Max(fontSizePixels, ascent - descent);

                        // Filter and sort unicodes
                        var sortedUnicodes = unicodes.Where(u => u > 0 && u <= 0x10FFFF).Distinct().OrderBy(u => u).ToList();
                        if (sortedUnicodes.Count == 0)
                            throw new InvalidOperationException("No valid glyphs selected for font generation.");

                        // 1. Rasterize each glyph
                        var renderedList = new List<RenderedGlyph>();
                        var allBitmapBytes = new List<byte>();

                        foreach (int code in sortedUnicodes)
                        {
                            uint glyphIndex = FT_Get_Char_Index(face, (uint)code);
                            FT_FaceRec_* activeFace = face;

                            if (glyphIndex == 0 && code >= 0x20 && code <= 0x7E)
                            {
                                // Symbol fallback PUA
                                glyphIndex = FT_Get_Char_Index(face, (uint)code + 0xF000);
                            }

                            if (glyphIndex == 0 && faFace != null)
                            {
                                glyphIndex = FT_Get_Char_Index(faFace, (uint)code);
                                if (glyphIndex > 0)
                                {
                                    activeFace = faFace;
                                }
                            }

                            if (glyphIndex == 0 && code != ' ')
                            {
                                // Unknown/missing glyph: still output an empty glyph with advance width
                                renderedList.Add(new RenderedGlyph
                                {
                                    Unicode = code,
                                    AdvW = fontSizePixels / 2,
                                    BoxW = 0,
                                    BoxH = 0,
                                    OfsX = 0,
                                    OfsY = 0,
                                    BitmapByteOffset = allBitmapBytes.Count
                                });
                                continue;
                            }

                            var loadErr = FT_Load_Glyph(activeFace, glyphIndex, (int)FT_LOAD.FT_LOAD_DEFAULT);
                            if (loadErr != FT_Error.FT_Err_Ok) continue;

                            if (syntheticBold && activeFace == face && activeFace->glyph->format == FT_Glyph_Format_.FT_GLYPH_FORMAT_OUTLINE)
                            {
                                FT_GlyphSlot_Embolden(activeFace->glyph);
                            }

                            var renderMode = options.Bpp == 1 ? FT_Render_Mode_.FT_RENDER_MODE_MONO : FT_Render_Mode_.FT_RENDER_MODE_NORMAL;
                            var renderErr = FT_Render_Glyph(activeFace->glyph, renderMode);
                            if (renderErr != FT_Error.FT_Err_Ok) continue;

                            FT_GlyphSlotRec_* slot = activeFace->glyph;
                            ref FT_Bitmap_ bmp = ref slot->bitmap;

                            int w = (int)bmp.width;
                            int h = (int)bmp.rows;
                            int pitch = bmp.pitch;
                            int advW = (int)(slot->advance.x >> 6);
                            int ofsX = slot->bitmap_left;
                            // LVGL baseline convention: distance from baseline to bottom edge of box
                            int ofsY = slot->bitmap_top - h;

                            byte[] grayPixels = new byte[w * h];
                            byte* buffer = (byte*)bmp.buffer;

                            if (buffer != null && w > 0 && h > 0)
                            {
                                for (int y = 0; y < h; y++)
                                {
                                    byte* row = buffer + (y * pitch);
                                    for (int x = 0; x < w; x++)
                                    {
                                        if (options.Bpp == 1)
                                        {
                                            byte b = row[x >> 3];
                                            bool bit = (b & (0x80 >> (x & 7))) != 0;
                                            grayPixels[y * w + x] = bit ? (byte)255 : (byte)0;
                                        }
                                        else
                                        {
                                            grayPixels[y * w + x] = row[x];
                                        }
                                    }
                                }
                            }

                            // Pack to target BPP
                            byte[] packed = LvglBitmapHelper.PackFromGrayscale(grayPixels, w, h, options.Bpp);

                            var glyph = new RenderedGlyph
                            {
                                Unicode = code,
                                BoxW = w,
                                BoxH = h,
                                AdvW = advW,
                                OfsX = ofsX,
                                OfsY = ofsY,
                                RawPixels = grayPixels,
                                PackedBitmap = packed,
                                BitmapByteOffset = allBitmapBytes.Count
                            };

                            allBitmapBytes.AddRange(packed);
                            renderedList.Add(glyph);
                        }

                        result.GlyphCount = renderedList.Count;

                        // 2. Cluster into contiguous CMAP subtables (gaps > 6 codepoints split)
                        var cmapSubtables = ClusterCmaps(renderedList);

                        // 3. Emit .c C source file if requested
                        if (options.GenerateCSource && !string.IsNullOrEmpty(targetHeaderPath))
                        {
                            string cDir = Path.GetDirectoryName(targetHeaderPath) ?? "";
                            if (!string.IsNullOrEmpty(cDir)) Directory.CreateDirectory(cDir);

                            string cCode = GenerateCSourceCode(
                                Path.GetFileNameWithoutExtension(targetHeaderPath),
                                fontSizePixels,
                                lineHeight,
                                Math.Abs(descent),
                                options.Bpp,
                                renderedList,
                                allBitmapBytes,
                                cmapSubtables);

                            File.WriteAllText(targetHeaderPath, cCode, Encoding.UTF8);
                            result.CSourcePath = targetHeaderPath;
                            result.CSourceSizeBytes = new FileInfo(targetHeaderPath).Length;
                        }

                        // 4. Emit .bin Binary file if requested
                        if (options.GenerateBinary && !string.IsNullOrEmpty(targetBinPath))
                        {
                            string binDir = Path.GetDirectoryName(targetBinPath) ?? "";
                            if (!string.IsNullOrEmpty(binDir)) Directory.CreateDirectory(binDir);

                            byte[] binBytes = GenerateBinaryData(
                                fontSizePixels,
                                ascent,
                                descent,
                                lineHeight,
                                options.Bpp,
                                renderedList,
                                cmapSubtables);

                            File.WriteAllBytes(targetBinPath, binBytes);
                            result.BinPath = targetBinPath;
                            result.BinSizeBytes = binBytes.Length;
                        }
                    }
                    finally
                    {
                        if (faFace != null) FT_Done_Face(faFace);
                        if (face != null) FT_Done_Face(face);
                        if (library != null) FT_Done_FreeType(library);
                    }
                }
            });

            return result;
        }

        private class CmapSubtable
        {
            public int RangeStart;
            public int RangeLength;
            public int GlyphIdStart;
        }

        private static List<CmapSubtable> ClusterCmaps(List<RenderedGlyph> glyphs)
        {
            var subtables = new List<CmapSubtable>();
            if (glyphs.Count == 0) return subtables;

            int currentStart = glyphs[0].Unicode;
            int currentLength = 1;
            int currentGlyphIdStart = 1; // 1-based (Glyph 0 is reserved dummy)

            for (int i = 1; i < glyphs.Count; i++)
            {
                int prevCode = glyphs[i - 1].Unicode;
                int currCode = glyphs[i].Unicode;

                // If gap is 1 (consecutive) or small gap <= 5, group together
                if (currCode == prevCode + 1)
                {
                    currentLength++;
                }
                else
                {
                    subtables.Add(new CmapSubtable
                    {
                        RangeStart = currentStart,
                        RangeLength = currentLength,
                        GlyphIdStart = currentGlyphIdStart
                    });

                    currentGlyphIdStart += currentLength;
                    currentStart = currCode;
                    currentLength = 1;
                }
            }

            subtables.Add(new CmapSubtable
            {
                RangeStart = currentStart,
                RangeLength = currentLength,
                GlyphIdStart = currentGlyphIdStart
            });

            return subtables;
        }

        private static string GenerateCSourceCode(
            string fontName,
            int fontSize,
            int lineHeight,
            int baseLine,
            int bpp,
            List<RenderedGlyph> glyphs,
            List<byte> allBitmaps,
            List<CmapSubtable> cmaps)
        {
            var sb = new StringBuilder();
            string safeName = RegexSafeIdentifier(fontName);

            sb.AppendLine("/*");
            sb.AppendLine(" * Generated by ESP32 Wrangler - LVGL Font Generator");
            sb.AppendLine($" * Font: {fontName}, Size: {fontSize} px, BPP: {bpp}");
            sb.AppendLine($" * Total Glyphs: {glyphs.Count}");
            sb.AppendLine(" */");
            sb.AppendLine();
            sb.AppendLine("#if defined(LV_LVGL_H_INCLUDE_SIMPLE)");
            sb.AppendLine("    #include \"lvgl.h\"");
            sb.AppendLine("#elif defined(LV_CONF_INCLUDE_SIMPLE)");
            sb.AppendLine("    #include \"lvgl.h\"");
            sb.AppendLine("#else");
            sb.AppendLine("    #include \"lvgl/lvgl.h\"");
            sb.AppendLine("#endif");
            sb.AppendLine();

            // 1. Bitmaps array
            sb.AppendLine("/*-----------------");
            sb.AppendLine(" *    BITMAPPINGS");
            sb.AppendLine(" *----------------*/");
            sb.AppendLine("static const uint8_t glyph_bitmap[] = {");
            for (int i = 0; i < allBitmaps.Count; i += 16)
            {
                sb.Append("    ");
                int chunk = Math.Min(16, allBitmaps.Count - i);
                for (int c = 0; c < chunk; c++)
                {
                    sb.Append($"0x{allBitmaps[i + c]:X2}, ");
                }
                sb.AppendLine();
            }
            sb.AppendLine("};");
            sb.AppendLine();

            // 2. Glyph descriptors array (Dummy Slot 0 preserved!)
            sb.AppendLine("/*---------------------");
            sb.AppendLine(" *  GLYPH DESCRIPTORS");
            sb.AppendLine(" *--------------------*/");
            sb.AppendLine("static const lv_font_fmt_txt_glyph_dsc_t glyph_dsc[] = {");
            sb.AppendLine("    {.bitmap_index = 0, .adv_w = 0, .box_w = 0, .box_h = 0, .ofs_x = 0, .ofs_y = 0}, // Reserved index 0");

            foreach (var g in glyphs)
            {
                char ch = (g.Unicode >= 32 && g.Unicode < 127) ? (char)g.Unicode : ' ';
                // Fixed-point FP12.4 advance width rule: adv_w = pixels * 16
                int fp16Adv = g.AdvW * 16;
                sb.AppendLine($"    {{.bitmap_index = {g.BitmapByteOffset}, .adv_w = {fp16Adv}, .box_w = {g.BoxW}, .box_h = {g.BoxH}, .ofs_x = {g.OfsX}, .ofs_y = {g.OfsY}}}, // U+{g.Unicode:X4} '{ch}'");
            }
            sb.AppendLine("};");
            sb.AppendLine();

            // 3. CMAP subtables array
            sb.AppendLine("/*---------------------");
            sb.AppendLine(" *  CHARACTER MAPPINGS");
            sb.AppendLine(" *--------------------*/");
            sb.AppendLine("static const lv_font_fmt_txt_cmap_t cmaps[] = {");
            foreach (var cm in cmaps)
            {
                sb.AppendLine("    {");
                sb.AppendLine($"        .range_start = {cm.RangeStart},");
                sb.AppendLine($"        .range_length = {cm.RangeLength},");
                sb.AppendLine($"        .glyph_id_start = {cm.GlyphIdStart},");
                sb.AppendLine("        .unicode_list = NULL,");
                sb.AppendLine("        .glyph_id_ofs_list = NULL,");
                sb.AppendLine("        .list_length = 0,");
                sb.AppendLine("        .type = LV_FONT_FMT_TXT_CMAP_FORMAT0_TINY");
                sb.AppendLine("    },");
            }
            sb.AppendLine("};");
            sb.AppendLine();

            // 4. Font format descriptor struct
            sb.AppendLine("/*--------------------");
            sb.AppendLine(" *  FONT DESCRIPTOR");
            sb.AppendLine(" *-------------------*/");
            sb.AppendLine("static const lv_font_fmt_txt_dsc_t font_dsc = {");
            sb.AppendLine("    .glyph_bitmap = glyph_bitmap,");
            sb.AppendLine("    .glyph_dsc = glyph_dsc,");
            sb.AppendLine("    .cmaps = cmaps,");
            sb.AppendLine("    .kern_dsc = NULL,");
            sb.AppendLine("    .kern_scale = 0,");
            sb.AppendLine($"    .cmap_num = {cmaps.Count},");
            sb.AppendLine($"    .bpp = {bpp},");
            sb.AppendLine("    .kern_classes = 0,");
            sb.AppendLine("    .bitmap_format = 0");
            sb.AppendLine("};");
            sb.AppendLine();

            // 5. Public lv_font_t object with v7/v8/v9 compatibility
            int underlinePos = -(Math.Max(1, fontSize / 12));
            int underlineThick = Math.Max(1, fontSize / 18);

            sb.AppendLine("/*--------------------");
            sb.AppendLine(" *   PUBLIC FONT");
            sb.AppendLine(" *-------------------*/");
            sb.AppendLine("#if defined(LVGL_VERSION_MAJOR) && (LVGL_VERSION_MAJOR >= 8)");
            sb.AppendLine($"const lv_font_t {safeName} = {{");
            sb.AppendLine("#else");
            sb.AppendLine($"lv_font_t {safeName} = {{");
            sb.AppendLine("#endif");
            sb.AppendLine("    .get_glyph_dsc = lv_font_get_glyph_dsc_fmt_txt,");
            sb.AppendLine("    .get_glyph_bitmap = lv_font_get_bitmap_fmt_txt,");
            sb.AppendLine($"    .line_height = {lineHeight},");
            sb.AppendLine($"    .base_line = {baseLine},");
            sb.AppendLine("#if defined(LVGL_VERSION_MAJOR) && (LVGL_VERSION_MAJOR >= 8)");
            sb.AppendLine("    .subpx = LV_FONT_SUBPX_NONE,");
            sb.AppendLine($"    .underline_position = {underlinePos},");
            sb.AppendLine($"    .underline_thickness = {underlineThick},");
            sb.AppendLine("#endif");
            sb.AppendLine("    .dsc = &font_dsc");
            sb.AppendLine("};");
            sb.AppendLine();

            return sb.ToString();
        }

        private static byte[] GenerateBinaryData(
            int fontSize,
            int ascent,
            int descent,
            int lineHeight,
            int bpp,
            List<RenderedGlyph> glyphs,
            List<CmapSubtable> cmaps)
        {
            using var ms = new MemoryStream();
            using var bw = new BinaryWriter(ms);

            // 1. Build 'glyf' bitstream and calculate loca offsets
            var glyfStream = new MemoryStream();
            var glyfWriter = new BinaryWriter(glyfStream);
            glyfWriter.Write((uint)0); // placeholder for glyf record size
            glyfWriter.Write(Encoding.ASCII.GetBytes("glyf"));

            // Calculate bit length requirements (Total bits: 8 + 2*8 + 2*8 = 40 bits = exactly 5 bytes)
            byte xyBits = 8;
            byte whBits = 8;
            byte advBits = 8;

            var locaOffsets = new List<uint>();

            // Glyph 0: Dummy reserved glyph (5-byte zero header, 0 bitmap bytes)
            locaOffsets.Add((uint)glyfStream.Position);
            var bs0 = new LvglBitStreamWriter();
            bs0.WriteBits(0, advBits);
            bs0.WriteBitsSigned(0, xyBits);
            bs0.WriteBitsSigned(0, xyBits);
            bs0.WriteBits(0, whBits);
            bs0.WriteBits(0, whBits);
            glyfWriter.Write(bs0.ToArray());

            foreach (var g in glyphs)
            {
                uint currentGlyfOffset = (uint)glyfStream.Position;
                locaOffsets.Add(currentGlyfOffset);

                var bs = new LvglBitStreamWriter();
                bs.WriteBits((uint)g.AdvW, advBits);
                bs.WriteBitsSigned(g.OfsX, xyBits);
                bs.WriteBitsSigned(g.OfsY, xyBits);
                bs.WriteBits((uint)g.BoxW, whBits);
                bs.WriteBits((uint)g.BoxH, whBits);

                // Append packed bitmap bits directly from raw grayscale pixels
                int totalPixels = g.BoxW * g.BoxH;
                if (totalPixels > 0 && g.RawPixels.Length > 0)
                {
                    for (int pIdx = 0; pIdx < totalPixels; pIdx++)
                    {
                        byte alpha = pIdx < g.RawPixels.Length ? g.RawPixels[pIdx] : (byte)0;
                        switch (bpp)
                        {
                            case 1:
                                bs.WriteBits((uint)(alpha >= 128 ? 1 : 0), 1);
                                break;
                            case 2:
                                uint q2 = (uint)Math.Clamp((alpha + 42) / 85, 0, 3);
                                bs.WriteBits(q2, 2);
                                break;
                            case 4:
                                uint q4 = (uint)Math.Clamp((alpha + 8) / 17, 0, 15);
                                bs.WriteBits(q4, 4);
                                break;
                            case 8:
                                bs.WriteBits(alpha, 8);
                                break;
                            default:
                                bs.WriteBits((uint)(alpha >= 128 ? 1 : 0), 1);
                                break;
                        }
                    }
                }

                byte[] glyphPayload = bs.ToArray();
                glyfWriter.Write(glyphPayload);
            }

            // Record exact content length of glyf table before padding alignment
            long glyfContentLength = glyfStream.Position;

            // Patch glyf record size (aligned to 4)
            while ((glyfStream.Position % 4) != 0) glyfWriter.Write((byte)0);
            glyfStream.Position = 0;
            glyfWriter.Write((uint)glyfContentLength);
            byte[] glyfTableBytes = glyfStream.ToArray();

            // 2. Build 'loca' table
            using var locaStream = new MemoryStream();
            using var locaWriter = new BinaryWriter(locaStream);
            locaWriter.Write((uint)0); // placeholder
            locaWriter.Write(Encoding.ASCII.GetBytes("loca"));
            locaWriter.Write((uint)locaOffsets.Count); // loca_count required by LVGL lv_binfont_loader

            bool useOffset32 = glyfContentLength > 65535;
            foreach (uint off in locaOffsets)
            {
                if (useOffset32) locaWriter.Write(off);
                else locaWriter.Write((ushort)off);
            }
            while ((locaStream.Position % 4) != 0) locaWriter.Write((byte)0);
            locaStream.Position = 0;
            locaWriter.Write((uint)locaStream.Length);
            byte[] locaTableBytes = locaStream.ToArray();

            // 3. Build 'cmap' table
            using var cmapStream = new MemoryStream();
            using var cmapWriter = new BinaryWriter(cmapStream);
            cmapWriter.Write((uint)0); // placeholder
            cmapWriter.Write(Encoding.ASCII.GetBytes("cmap"));
            cmapWriter.Write((uint)cmaps.Count);

            foreach (var cm in cmaps)
            {
                cmapWriter.Write((uint)0); // data_offset (0 for FORMAT0_TINY)
                cmapWriter.Write((uint)cm.RangeStart);
                cmapWriter.Write((ushort)cm.RangeLength);
                cmapWriter.Write((ushort)cm.GlyphIdStart);
                cmapWriter.Write((ushort)0); // data_entries_count
                cmapWriter.Write((byte)2);    // format_type: 2 = FORMAT0_TINY
                cmapWriter.Write((byte)0);    // padding
            }
            while ((cmapStream.Position % 4) != 0) cmapWriter.Write((byte)0);
            cmapStream.Position = 0;
            cmapWriter.Write((uint)cmapStream.Length);
            byte[] cmapTableBytes = cmapStream.ToArray();

            // 4. Build 'head' table
            using var headStream = new MemoryStream();
            using var headWriter = new BinaryWriter(headStream);
            headWriter.Write((uint)0); // placeholder
            headWriter.Write(Encoding.ASCII.GetBytes("head"));
            headWriter.Write((uint)1); // version
            headWriter.Write((ushort)3); // tables_count: cmap, loca, glyf
            headWriter.Write((ushort)fontSize);
            headWriter.Write((ushort)ascent);
            headWriter.Write((short)descent);
            headWriter.Write((ushort)ascent);  // typoAscent
            headWriter.Write((short)descent);  // typoDescent
            headWriter.Write((ushort)0);       // typoLineGap
            headWriter.Write((short)descent);  // minY
            headWriter.Write((short)ascent);   // maxY
            headWriter.Write((ushort)(fontSize / 2)); // defaultAdvanceWidth
            headWriter.Write((ushort)0);       // kerningScale
            headWriter.Write((byte)(useOffset32 ? 1 : 0)); // indexToLocFormat
            headWriter.Write((byte)1);         // glyphIdFormat (2 bytes)
            headWriter.Write((byte)0);         // advanceWidthFormat (uint)
            headWriter.Write((byte)bpp);
            headWriter.Write(xyBits);
            headWriter.Write(whBits);
            headWriter.Write(advBits);
            headWriter.Write((byte)0);         // compressionId: raw bits
            headWriter.Write((byte)0);         // subpixelsMode: none
            headWriter.Write((byte)0);         // padding
            headWriter.Write((short)(descent / 2)); // underlinePosition
            headWriter.Write((ushort)1);       // underlineThickness
            while ((headStream.Position % 4) != 0) headWriter.Write((byte)0);
            headStream.Position = 0;
            headWriter.Write((uint)headStream.Length);
            byte[] headTableBytes = headStream.ToArray();

            // Write all tables into the final file output
            bw.Write(headTableBytes);
            bw.Write(cmapTableBytes);
            bw.Write(locaTableBytes);
            bw.Write(glyfTableBytes);

            return ms.ToArray();
        }

        private static string RegexSafeIdentifier(string name)
        {
            var clean = System.Text.RegularExpressions.Regex.Replace(name, @"[^a-zA-Z0-9_]", "_");
            if (char.IsDigit(clean[0])) clean = "_" + clean;
            return clean;
        }
    }
}
