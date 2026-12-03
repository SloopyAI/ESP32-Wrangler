using System;
using System.IO;

namespace ESP32_Wrangler.Services
{
    /// <summary>
    /// Helper for bit-level stream reading and writing used in LVGL font binary packing and unpacking.
    /// Bitstreams in LVGL are packed MSB first (big-endian bit ordering within bytes).
    /// </summary>
    public class LvglBitStreamReader
    {
        private readonly byte[] _data;
        private int _bitPos;

        public LvglBitStreamReader(byte[] data, int startByte = 0)
        {
            _data = data ?? throw new ArgumentNullException(nameof(data));
            _bitPos = startByte * 8;
        }

        public int BitPosition => _bitPos;
        public int BytePosition => (_bitPos + 7) / 8;
        public bool HasMoreBits => _bitPos < _data.Length * 8;

        public uint ReadBits(int count)
        {
            if (count <= 0) return 0;
            uint val = 0;
            for (int i = 0; i < count; i++)
            {
                if (_bitPos >= _data.Length * 8) break;
                int byteIdx = _bitPos >> 3;
                int bitOffset = 7 - (_bitPos & 7); // MSB first
                int bit = (_data[byteIdx] >> bitOffset) & 1;
                val = (val << 1) | (uint)bit;
                _bitPos++;
            }
            return val;
        }

        public int ReadBitsSigned(int count)
        {
            if (count <= 0) return 0;
            uint val = ReadBits(count);
            // Sign-extend if highest bit is set
            if ((val & (1u << (count - 1))) != 0)
            {
                uint mask = ~((1u << count) - 1);
                val |= mask;
                return (int)val;
            }
            return (int)val;
        }

        public void AlignToByte()
        {
            int rem = _bitPos % 8;
            if (rem != 0) _bitPos += (8 - rem);
        }
    }

    public class LvglBitStreamWriter
    {
        private readonly MemoryStream _ms = new();
        private byte _currentByte;
        private int _bitOffset; // bits accumulated in _currentByte (0..7)

        public void WriteBits(uint value, int count)
        {
            if (count <= 0) return;
            for (int i = count - 1; i >= 0; i--)
            {
                int bit = (int)((value >> i) & 1);
                _currentByte = (byte)((_currentByte << 1) | bit);
                _bitOffset++;
                if (_bitOffset == 8)
                {
                    _ms.WriteByte(_currentByte);
                    _currentByte = 0;
                    _bitOffset = 0;
                }
            }
        }

        public void WriteBitsSigned(int value, int count)
        {
            if (count <= 0) return;
            uint mask = (1u << count) - 1;
            WriteBits((uint)value & mask, count);
        }

        public void Flush()
        {
            if (_bitOffset > 0)
            {
                _currentByte = (byte)(_currentByte << (8 - _bitOffset));
                _ms.WriteByte(_currentByte);
                _currentByte = 0;
                _bitOffset = 0;
            }
        }

        public byte[] ToArray()
        {
            Flush();
            return _ms.ToArray();
        }
    }

    public static class LvglBitmapHelper
    {
        /// <summary>
        /// Unpacks packed LVGL bitmap bytes into a linear 8-bit grayscale array (0..255).
        /// If stride > 0, each row begins aligned to the stride byte boundary.
        /// </summary>
        public static byte[] UnpackToGrayscale(byte[] rawData, int startBit, int w, int h, int bpp, int stride = 0)
        {
            byte[] pixels = new byte[w * h];
            if (w <= 0 || h <= 0 || rawData == null || rawData.Length == 0) return pixels;

            int bitPos = startBit;
            for (int y = 0; y < h; y++)
            {
                int rowStartBit = stride > 0 ? (startBit + (y * stride * 8)) : bitPos;
                bitPos = rowStartBit;

                for (int x = 0; x < w; x++)
                {
                    int byteIdx = bitPos >> 3;
                    if (byteIdx >= rawData.Length) break;

                    int bitInByte = bitPos & 7; // 0..7 from MSB

                    // Read up to 16 bits to safely span byte boundaries
                    int b0 = rawData[byteIdx];
                    int b1 = (byteIdx + 1 < rawData.Length) ? rawData[byteIdx + 1] : 0;
                    int word16 = (b0 << 8) | b1;

                    // Extract bpp bits MSB-first
                    int shift = 16 - bitInByte - bpp;
                    int mask = (1 << bpp) - 1;
                    int rawVal = (word16 >> shift) & mask;
                    bitPos += bpp;

                    byte alpha = 0;
                    switch (bpp)
                    {
                        case 1:
                            alpha = rawVal != 0 ? (byte)255 : (byte)0;
                            break;
                        case 2:
                            alpha = (byte)(rawVal * 85); // 0, 85, 170, 255
                            break;
                        case 4:
                            alpha = (byte)(rawVal * 17); // 0, 17, 34..255
                            break;
                        case 8:
                            alpha = (byte)rawVal;
                            break;
                        default:
                            alpha = rawVal != 0 ? (byte)255 : (byte)0;
                            break;
                    }
                    pixels[y * w + x] = alpha;
                }
            }
            return pixels;
        }

        /// <summary>
        /// Packs an 8-bit grayscale array (0..255) into the target LVGL BPP bitstream.
        /// </summary>
        public static byte[] PackFromGrayscale(byte[] grayscalePixels, int w, int h, int bpp)
        {
            if (w <= 0 || h <= 0 || grayscalePixels == null) return Array.Empty<byte>();
            var writer = new LvglBitStreamWriter();

            int totalPixels = w * h;
            for (int i = 0; i < totalPixels; i++)
            {
                byte alpha = i < grayscalePixels.Length ? grayscalePixels[i] : (byte)0;
                switch (bpp)
                {
                    case 1:
                        writer.WriteBits((uint)(alpha >= 128 ? 1 : 0), 1);
                        break;
                    case 2:
                        uint q2 = (uint)Math.Clamp((alpha + 42) / 85, 0, 3);
                        writer.WriteBits(q2, 2);
                        break;
                    case 4:
                        uint q4 = (uint)Math.Clamp((alpha + 8) / 17, 0, 15);
                        writer.WriteBits(q4, 4);
                        break;
                    case 8:
                        writer.WriteBits(alpha, 8);
                        break;
                    default:
                        writer.WriteBits((uint)(alpha >= 128 ? 1 : 0), 1);
                        break;
                }
            }
            return writer.ToArray();
        }
    }

    /// <summary>
    /// Decompresses LVGL run-length encoded (RLE) glyph bitmaps.
    /// Implements byte-exact parity with lv_font_fmt_txt.c decompress().
    /// </summary>
    public static class LvglFontDecompressor
    {
        private enum RleState
        {
            Single,
            Repeated,
            Counter
        }

        private static readonly byte[] Opa2Table = new byte[] { 0, 85, 170, 255 };
        private static readonly byte[] Opa3Table = new byte[] { 0, 36, 73, 109, 146, 182, 218, 255 };
        private static readonly byte[] Opa4Table = new byte[] { 0, 17, 34, 51, 68, 85, 102, 119, 136, 153, 170, 187, 204, 221, 238, 255 };

        public static byte[] Decompress(byte[] rawData, int byteOffset, int width, int height, int bpp, bool prefilter)
        {
            if (width <= 0 || height <= 0 || rawData == null || byteOffset >= rawData.Length)
                return Array.Empty<byte>();

            byte[] opaTable = bpp switch
            {
                2 => Opa2Table,
                3 => Opa3Table,
                4 => Opa4Table,
                _ => Opa4Table
            };

            var decoder = new RleDecoder(rawData, byteOffset, bpp);

            byte[] lineBuf1 = new byte[width];
            byte[] lineBuf2 = prefilter ? new byte[width] : Array.Empty<byte>();
            byte[] result = new byte[width * height];

            // Line 0
            for (int x = 0; x < width; x++)
            {
                lineBuf1[x] = decoder.Next();
                byte val = lineBuf1[x];
                result[x] = val < opaTable.Length ? opaTable[val] : (byte)255;
            }

            // Remaining lines
            for (int y = 1; y < height; y++)
            {
                int outOffset = y * width;
                if (prefilter)
                {
                    for (int x = 0; x < width; x++)
                    {
                        lineBuf2[x] = decoder.Next();
                        lineBuf1[x] = (byte)(lineBuf2[x] ^ lineBuf1[x]);
                        byte val = lineBuf1[x];
                        result[outOffset + x] = val < opaTable.Length ? opaTable[val] : (byte)255;
                    }
                }
                else
                {
                    for (int x = 0; x < width; x++)
                    {
                        lineBuf1[x] = decoder.Next();
                        byte val = lineBuf1[x];
                        result[outOffset + x] = val < opaTable.Length ? opaTable[val] : (byte)255;
                    }
                }
            }

            return result;
        }

        private class RleDecoder
        {
            private readonly byte[] _data;
            private readonly int _dataOffset;
            private readonly int _bpp;
            private RleState _state = RleState.Single;
            private int _rdp = 0;
            private uint _prevV = 0;
            private int _count = 0;

            public RleDecoder(byte[] data, int dataOffset, int bpp)
            {
                _data = data;
                _dataOffset = dataOffset;
                _bpp = bpp;
            }

            private uint GetBits(int bitPos, int len)
            {
                if (len <= 0) return 0;
                uint bitMask = len switch
                {
                    1 => 0x01,
                    2 => 0x03,
                    3 => 0x07,
                    4 => 0x0F,
                    8 => 0xFF,
                    _ => (uint)((1 << len) - 1)
                };

                int bytePos = _dataOffset + (bitPos >> 3);
                int bitOffset = bitPos & 7;

                if (bytePos >= _data.Length) return 0;

                if (bitOffset + len >= 8)
                {
                    uint b0 = _data[bytePos];
                    uint b1 = (bytePos + 1 < _data.Length) ? _data[bytePos + 1] : 0u;
                    uint in16 = (b0 << 8) | b1;
                    return (in16 >> (16 - bitOffset - len)) & bitMask;
                }
                else
                {
                    uint b0 = _data[bytePos];
                    return (b0 >> (8 - bitOffset - len)) & bitMask;
                }
            }

            public byte Next()
            {
                uint ret = 0;

                if (_state == RleState.Single)
                {
                    ret = GetBits(_rdp, _bpp);
                    if (_rdp != 0 && _prevV == ret)
                    {
                        _count = 0;
                        _state = RleState.Repeated;
                    }

                    _prevV = ret;
                    _rdp += _bpp;
                }
                else if (_state == RleState.Repeated)
                {
                    uint v = GetBits(_rdp, 1);
                    _count++;
                    _rdp += 1;
                    if (v == 1)
                    {
                        ret = _prevV;
                        if (_count == 11)
                        {
                            _count = (int)GetBits(_rdp, 6);
                            _rdp += 6;
                            if (_count != 0)
                            {
                                _state = RleState.Counter;
                            }
                            else
                            {
                                ret = GetBits(_rdp, _bpp);
                                _prevV = ret;
                                _rdp += _bpp;
                                _state = RleState.Single;
                            }
                        }
                    }
                    else
                    {
                        ret = GetBits(_rdp, _bpp);
                        _prevV = ret;
                        _rdp += _bpp;
                        _state = RleState.Single;
                    }
                }
                else if (_state == RleState.Counter)
                {
                    ret = _prevV;
                    _count--;
                    if (_count == 0)
                    {
                        ret = GetBits(_rdp, _bpp);
                        _prevV = ret;
                        _rdp += _bpp;
                        _state = RleState.Single;
                    }
                }

                return (byte)ret;
            }
        }
    }
}
