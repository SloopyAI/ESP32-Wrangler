using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace ESP32_Wrangler.Services
{
    public enum FontOutputFormat
    {
        Vlw,
        AdafruitGfx,
        Lvgl
    }

    public interface IFontAnalysisResult
    {
        string FileName { get; }
        long FileSizeBytes { get; }
        int GlyphCount { get; }
        int TotalHeight { get; }
        int MaxWidth { get; }
        bool IsMonospace { get; }
        List<VlwUnicodeRange> Ranges { get; }
        List<FontGlyphInfo> Glyphs { get; }
        string DetailedAnalysisText { get; }
    }

    public class FontGlyphInfo : System.ComponentModel.INotifyPropertyChanged
    {
        public int Unicode { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public int DX { get; set; }
        public int DY { get; set; }
        public int XAdv { get; set; }
        public long Offset { get; set; }
        public bool IsPrintable { get; set; }

        public Thickness TileMargin { get; set; } = new Thickness(4, 2, 4, 2);
        public ImageSource? PixelBitmap { get; set; }
        public double CellWidthDip { get; set; }
        public double CellHeightDip { get; set; }
        public string ToolTipText => $"U+{Unicode:X4}";

        public static readonly Brush DefaultBg = Brushes.Transparent;
        public static readonly Brush SelectedBg = MakeFrozen(0x00, 0x3D, 0x66);

        private Brush _highlightBg = DefaultBg;
        public Brush HighlightBg
        {
            get => _highlightBg;
            set
            {
                if (ReferenceEquals(_highlightBg, value)) return;
                _highlightBg = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HighlightBg)));
            }
        }

        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

        private static Brush MakeFrozen(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }
    }
}
