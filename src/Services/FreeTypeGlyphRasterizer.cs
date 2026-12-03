using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FreeTypeSharp;
using static FreeTypeSharp.FT;

namespace ESP32_Wrangler.Services
{
    public unsafe class FreeTypeGlyphRasterizer : IDisposable
    {
        [DllImport("freetype", CallingConvention = CallingConvention.Cdecl)]
        private static extern void FT_GlyphSlot_Embolden(FT_GlyphSlotRec_* slot);

        private FT_LibraryRec_* _library;
        private FT_FaceRec_* _face;
        private bool _disposed;
        private bool _syntheticBold;

        public int PixelSize { get; private set; }
        public int FirstChar { get; private set; }
        public int LastChar { get; private set; }
        public int GlobalAscent { get; private set; }
        public int GlobalDescent { get; private set; }
        public int YAdvance { get; private set; }

        public FreeTypeGlyphRasterizer(string fontPath, int pixelSize, int firstChar = 0x20, int lastChar = 0x7E, FontStyle? fontStyle = null, FontWeight? fontWeight = null)
        {
            PixelSize = pixelSize;
            FirstChar = firstChar;
            LastChar = lastChar;

            if (!File.Exists(fontPath))
                throw new FileNotFoundException("Font file not found", fontPath);

            fixed (FT_LibraryRec_** pLib = &_library)
            {
                var err = FT_Init_FreeType(pLib);
                if (err != FT_Error.FT_Err_Ok)
                    throw new Exception($"FT_Init_FreeType failed: {err}");
            }

            byte[] pathBytes = Encoding.UTF8.GetBytes(fontPath + "\0");
            fixed (byte* pPath = pathBytes)
            {
                fixed (FT_FaceRec_** pFace = &_face)
                {
                    var err = FT_New_Face(_library, pPath, 0, pFace);
                    if (err != FT_Error.FT_Err_Ok)
                    {
                        FT_Done_FreeType(_library);
                        _library = null;
                        throw new Exception($"FT_New_Face failed: {err}");
                    }
                }
            }

            FT_Set_Pixel_Sizes(_face, 0, (uint)pixelSize);

            // Handle Synthetic Italic / Oblique
            bool isItalic = (_face->style_flags & 1) != 0;
            bool reqItalic = fontStyle.HasValue && (fontStyle.Value == FontStyles.Italic || fontStyle.Value == FontStyles.Oblique);
            if (reqItalic && !isItalic)
            {
                FT_Matrix_ matrix;
                matrix.xx = 1 << 16;
                matrix.xy = (int)(Math.Tan(15 * Math.PI / 180) * 65536.0); // 15-degree shear
                matrix.yx = 0;
                matrix.yy = 1 << 16;
                FT_Set_Transform(_face, &matrix, null);
            }

            // Handle Synthetic Bold
            bool isNativeBold = (_face->style_flags & 2) != 0;
            bool reqBold = fontWeight.HasValue && fontWeight.Value >= FontWeights.SemiBold;
            _syntheticBold = reqBold && !isNativeBold;

            int faceUnits = _face->units_per_EM;
            if (faceUnits > 0)
            {
                double scale = (double)pixelSize / faceUnits;
                GlobalAscent = (int)Math.Round(_face->ascender * scale);
                GlobalDescent = (int)Math.Round(_face->descender * scale);
                YAdvance = (int)Math.Round(_face->height * scale);
            }
            else
            {
                GlobalAscent = pixelSize;
                GlobalDescent = -(pixelSize / 4);
                YAdvance = GlobalAscent - GlobalDescent;
            }
        }

        public (int Width, int Height, int XOffset, int YOffset, int XAdvance, byte[] Pixels) RenderGlyph(char c)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(FreeTypeGlyphRasterizer));

            uint glyphIndex = FT_Get_Char_Index(_face, (uint)c);
            if (glyphIndex == 0 && (uint)c >= 0x20 && (uint)c <= 0x7E)
            {
                // Fallback for Symbol fonts (e.g. Wingdings, Webdings) mapped to Private Use Area (0xF020..0xF07E)
                glyphIndex = FT_Get_Char_Index(_face, (uint)c + 0xF000);
            }

            if (glyphIndex == 0 && c != ' ')
            {
                return (0, 0, 0, 0, PixelSize / 2, Array.Empty<byte>());
            }

            var err = FT_Load_Glyph(_face, glyphIndex, (int)FT_LOAD.FT_LOAD_DEFAULT);
            if (err != FT_Error.FT_Err_Ok)
            {
                return (0, 0, 0, 0, PixelSize / 2, Array.Empty<byte>());
            }

            if (_syntheticBold && _face->glyph->format == FT_Glyph_Format_.FT_GLYPH_FORMAT_OUTLINE)
            {
                FT_GlyphSlot_Embolden(_face->glyph);
            }

            err = FT_Render_Glyph(_face->glyph, FT_Render_Mode_.FT_RENDER_MODE_MONO);
            if (err != FT_Error.FT_Err_Ok)
            {
                return (0, 0, 0, 0, PixelSize / 2, Array.Empty<byte>());
            }

            FT_GlyphSlotRec_* glyphSlot = _face->glyph;
            ref FT_Bitmap_ bitmap = ref glyphSlot->bitmap;

            int width = (int)bitmap.width;
            int height = (int)bitmap.rows;
            int pitch = bitmap.pitch;
            int xAdvance = (int)(glyphSlot->advance.x >> 6);
            int xOffset = glyphSlot->bitmap_left;
            int yOffset = GlobalAscent - glyphSlot->bitmap_top;

            byte[] monochromeBitmap = new byte[width * height];
            byte* buffer = (byte*)bitmap.buffer;

            if (buffer != null && width > 0 && height > 0)
            {
                for (int y = 0; y < height; y++)
                {
                    byte* row = buffer + (y * pitch);
                    for (int x = 0; x < width; x++)
                    {
                        byte b = row[x >> 3];
                        bool bit = (b & (0x80 >> (x & 7))) != 0;
                        monochromeBitmap[y * width + x] = bit ? (byte)1 : (byte)0;
                    }
                }
            }

            return (width, height, xOffset, yOffset, xAdvance, monochromeBitmap);
        }

        public WriteableBitmap RenderTextToBitmap(string text, Color fgColor, Color bgColor)
        {
            var glyphs = new List<(char Ch, int Width, int Height, int XOffset, int YOffset, int XAdvance, byte[] Pixels)>();
            int totalWidth = 0;

            foreach (char ch in text)
            {
                var g = RenderGlyph(ch);
                glyphs.Add((ch, g.Width, g.Height, g.XOffset, g.YOffset, g.XAdvance, g.Pixels));
                totalWidth += g.XAdvance;
            }

            if (totalWidth <= 0) totalWidth = 10;
            int totalHeight = Math.Max(10, YAdvance + 4);

            WriteableBitmap wbm = new WriteableBitmap(totalWidth, totalHeight, 96, 96, PixelFormats.Bgra32, null);
            byte[] pixels = new byte[totalWidth * totalHeight * 4];

            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = bgColor.B;
                pixels[i + 1] = bgColor.G;
                pixels[i + 2] = bgColor.R;
                pixels[i + 3] = bgColor.A;
            }

            int currentX = 0;
            foreach (var g in glyphs)
            {
                if (g.Width > 0 && g.Height > 0)
                {
                    for (int gy = 0; gy < g.Height; gy++)
                    {
                        int targetY = g.YOffset + gy;
                        if (targetY < 0 || targetY >= totalHeight) continue;

                        for (int gx = 0; gx < g.Width; gx++)
                        {
                            int targetX = currentX + g.XOffset + gx;
                            if (targetX < 0 || targetX >= totalWidth) continue;

                            if (g.Pixels[gy * g.Width + gx] != 0)
                            {
                                int pIdx = (targetY * totalWidth + targetX) * 4;
                                pixels[pIdx] = fgColor.B;
                                pixels[pIdx + 1] = fgColor.G;
                                pixels[pIdx + 2] = fgColor.R;
                                pixels[pIdx + 3] = fgColor.A;
                            }
                        }
                    }
                }
                currentX += g.XAdvance;
            }

            wbm.WritePixels(new System.Windows.Int32Rect(0, 0, totalWidth, totalHeight), pixels, totalWidth * 4, 0);
            return wbm;
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                if (_face != null)
                {
                    FT_Done_Face(_face);
                    _face = null;
                }
                if (_library != null)
                {
                    FT_Done_FreeType(_library);
                    _library = null;
                }
                _disposed = true;
            }
        }
    }
}
