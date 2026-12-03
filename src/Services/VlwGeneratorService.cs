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
    public class VlwGeneratorResult
    {
        public string VlwPath { get; set; } = "";
        public string HeaderPath { get; set; } = "";
        public int GlyphCount { get; set; }
        public int FontSize { get; set; }
    }

    public static class VlwGeneratorService
    {
        [DllImport("freetype", CallingConvention = CallingConvention.Cdecl)]
        private static extern unsafe void FT_GlyphSlot_Embolden(FT_GlyphSlotRec_* slot);

        public static async Task<VlwGeneratorResult> GenerateVlwFontAsync(
            string fontFilePath,
            int fontSizePixels,
            List<int> unicodes,
            string targetVlwPath,
            FontStyle fontStyle,
            FontWeight fontWeight,
            bool createHeaderFile = true)
        {
            var result = new VlwGeneratorResult
            {
                VlwPath = targetVlwPath,
                FontSize = fontSizePixels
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
                        // 1. Initialize FreeType
                        if (FT_Init_FreeType(&library) != FT_Error.FT_Err_Ok)
                            throw new Exception("Failed to initialize FreeType library.");

                        byte[] pathBytes = Encoding.UTF8.GetBytes(fontFilePath + "\0");
                        fixed (byte* pPath = pathBytes)
                        {
                            if (FT_New_Face(library, pPath, 0, &face) != FT_Error.FT_Err_Ok)
                                throw new Exception("Failed to load font face.");
                        }

                        // 2. Set Pixel Size (1 pt = 1 px, 72 DPI Bodmer standard)
                        uint targetPixelSize = (uint)fontSizePixels;
                        FT_Set_Pixel_Sizes(face, 0, targetPixelSize);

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
                                    FT_Set_Pixel_Sizes(loadedFaFace, 0, targetPixelSize);
                                    faFace = loadedFaFace;
                                }
                            }
                        }

                        // Calculate Global Ascent & Descent for Bodmer exact parity
                        int globalAscent, globalDescent;
                        int faceUnits = face->units_per_EM;
                        if (faceUnits > 0)
                        {
                            double scale = (double)targetPixelSize / faceUnits;
                            globalAscent = (int)Math.Round(face->ascender * scale);
                            globalDescent = (int)Math.Abs(Math.Round(face->descender * scale));
                        }
                        else
                        {
                            globalAscent = (int)targetPixelSize;
                            globalDescent = 0;
                        }

                        // Handle Synthetic Italic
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

                        // Determine Render Mode
                        // For small fonts (< 14px), experiment with monochrome rendering & autohinting to eliminate blurry pixel blending
                        bool isSmallFont = targetPixelSize < 14;
                        var renderMode = isSmallFont ? FT_Render_Mode_.FT_RENDER_MODE_MONO : FT_Render_Mode_.FT_RENDER_MODE_NORMAL;
                        FT_LOAD loadFlags = isSmallFont 
                            ? (FT_LOAD.FT_LOAD_FORCE_AUTOHINT | FT_LOAD.FT_LOAD_MONOCHROME) 
                            : FT_LOAD.FT_LOAD_DEFAULT;

                        // 3. Filter & Sort unicodes
                        var sortedUnicodes = unicodes
                            .Where(u => u >= 32 && u != 127)
                            .Distinct()
                            .OrderBy(u => u)
                            .ToList();

                        result.GlyphCount = sortedUnicodes.Count;
                        var glyphRecords = new List<(int uni, int h, int w, int xAdv, int dY, int dX, byte[] pixels)>();

                        // 4. Rasterize Glyphs
                        foreach (int uni in sortedUnicodes)
                        {
                            uint glyphIndex = FT_Get_Char_Index(face, (uint)uni);
                            FT_FaceRec_* activeFace = face;

                            if (glyphIndex == 0 && faFace != null)
                            {
                                glyphIndex = FT_Get_Char_Index(faFace, (uint)uni);
                                if (glyphIndex > 0)
                                {
                                    activeFace = faFace;
                                }
                            }

                            if (glyphIndex == 0 && uni != 32) continue;

                            if (glyphIndex > 0)
                            {
                                if (FT_Load_Glyph(activeFace, glyphIndex, loadFlags) != FT_Error.FT_Err_Ok) continue;

                                if (syntheticBold && activeFace == face && activeFace->glyph->format == FT_Glyph_Format_.FT_GLYPH_FORMAT_OUTLINE)
                                {
                                    FT_GlyphSlot_Embolden(activeFace->glyph);
                                }

                                if (FT_Render_Glyph(activeFace->glyph, renderMode) != FT_Error.FT_Err_Ok) continue;
                            }

                            FT_GlyphSlotRec_* slot = activeFace->glyph;
                            ref FT_Bitmap_ bitmap = ref slot->bitmap;

                            int width = (int)bitmap.width;
                            int height = (int)bitmap.rows;
                            int pitch = bitmap.pitch;
                            int xAdvance = glyphIndex > 0 ? (int)(slot->advance.x >> 6) : (int)(targetPixelSize / 2);
                            int dX = slot->bitmap_left;
                            int dY = slot->bitmap_top; // Distance from baseline up to bitmap top

                            if (dY > globalAscent) globalAscent = dY;
                            if (height - dY > globalDescent) globalDescent = height - dY;

                            byte[] alphaBytes = new byte[width * height];
                            byte* buffer = (byte*)bitmap.buffer;

                            if (buffer != null && width > 0 && height > 0)
                            {
                                if (bitmap.pixel_mode == FT_Pixel_Mode_.FT_PIXEL_MODE_GRAY)
                                {
                                    for (int y = 0; y < height; y++)
                                    {
                                        byte* row = buffer + (y * pitch);
                                        for (int x = 0; x < width; x++)
                                        {
                                            alphaBytes[y * width + x] = row[x];
                                        }
                                    }
                                }
                                else if (bitmap.pixel_mode == FT_Pixel_Mode_.FT_PIXEL_MODE_MONO)
                                {
                                    for (int y = 0; y < height; y++)
                                    {
                                        byte* row = buffer + (y * pitch);
                                        for (int x = 0; x < width; x++)
                                        {
                                            byte b = row[x >> 3];
                                            bool bit = (b & (0x80 >> (x & 7))) != 0;
                                            alphaBytes[y * width + x] = bit ? (byte)255 : (byte)0;
                                        }
                                    }
                                }
                            }

                            glyphRecords.Add((uni, height, width, xAdvance, dY, dX, alphaBytes));
                        }

                        // 5. Write Binary .vlw file
                        using (var fs = new FileStream(targetVlwPath, FileMode.Create, FileAccess.Write))
                        using (var bw = new BinaryWriter(fs))
                        {
                            WriteBigEndianInt32(bw, glyphRecords.Count);
                            WriteBigEndianInt32(bw, 11);
                            WriteBigEndianInt32(bw, fontSizePixels);
                            WriteBigEndianInt32(bw, 0);
                            WriteBigEndianInt32(bw, globalAscent);
                            WriteBigEndianInt32(bw, globalDescent);

                            foreach (var g in glyphRecords)
                            {
                                WriteBigEndianInt32(bw, g.uni);
                                WriteBigEndianInt32(bw, g.h);
                                WriteBigEndianInt32(bw, g.w);
                                WriteBigEndianInt32(bw, g.xAdv);
                                WriteBigEndianInt32(bw, g.dY);
                                WriteBigEndianInt32(bw, g.dX);
                                WriteBigEndianInt32(bw, 0);
                            }

                            foreach (var g in glyphRecords)
                            {
                                if (g.pixels.Length > 0) bw.Write(g.pixels);
                            }
                        }
                    }
                    finally
                    {
                        if (faFace != null) FT_Done_Face(faFace);
                        if (face != null) FT_Done_Face(face);
                        if (library != null) FT_Done_FreeType(library);
                    }
                }

                // 6. Generate Header
                if (createHeaderFile)
                {
                    string headerPath = Path.ChangeExtension(targetVlwPath, ".h");
                    var analysis = VlwAnalyzerService.AnalyzeAsync(targetVlwPath).Result;
                    VlwHeaderExporter.GenerateAndSaveHeaderAsync(targetVlwPath, headerPath, analysis).Wait();
                    result.HeaderPath = headerPath;
                }
            });

            return result;
        }

        private static void WriteBigEndianInt32(BinaryWriter writer, int value)
        {
            byte[] bytes = BitConverter.GetBytes(value);
            if (BitConverter.IsLittleEndian) Array.Reverse(bytes);
            writer.Write(bytes);
        }
    }
}
