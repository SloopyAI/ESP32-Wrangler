using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace ESP32_Wrangler
{
    public class UserOptions
    {
        private const int MAX_RECENT_PROJECTS = 7;

        public string LastLocalPath { get; set; } = "";
        public double LastCropWidth { get; set; } = 240;
        public double LastCropHeight { get; set; } = 320;
        public string userSelProjectPath { get; set; } = "";
        public string LastFlashMethod { get; set; } = "USB";
        public string LastFlashWiFiIp { get; set; } = "";
        public List<string> RecentProjects { get; set; } = new();
        public string SecurityPassword { get; set; } = "";
        public double ConsoleZoom { get; set; } = 16.0;
        public string VlwFontPath { get; set; } = "";
        public string AdafruitFontPath { get; set; } = "";
        public string LvglFontPath { get; set; } = "";
        public string fontHeaderSaveSelect { get; set; } = "";
        public string vlwHeaderSaveSelect { get; set; } = "";
        public string adafruitHeaderSaveSelect { get; set; } = "";
        public string LvglBinSaveSelect { get; set; } = "";
        public string LvglCSourceSaveSelect { get; set; } = "";
        public string LvglHeaderSaveSelect
        {
            get => !string.IsNullOrEmpty(LvglCSourceSaveSelect) ? LvglCSourceSaveSelect : _legacyLvglHeaderSaveSelect;
            set
            {
                _legacyLvglHeaderSaveSelect = value;
                if (string.IsNullOrEmpty(LvglCSourceSaveSelect)) LvglCSourceSaveSelect = value;
            }
        }
        private string _legacyLvglHeaderSaveSelect = "";
        public string fontVLWSaveSelect { get; set; } = "";

        // Font Tools Persisted Choices
        public string FontOutputFormat { get; set; } = "Vlw"; // "Vlw", "AdafruitGfx", or "Lvgl"
        public int AdafruitZoomScale { get; set; } = 2;       // 1 (1x1), 2 (2x2), 3 (3x3)
        public int LvglBpp { get; set; } = 4;                 // 1, 2, 4, 8
        public bool LvglGenerateCSourceAlso { get; set; } = true;
        public string SelectedFontFamily { get; set; } = "";
        public string SelectedFontVariant { get; set; } = "";
        public int SelectedFontSize { get; set; } = 24;
        public bool LvglGenerateHeaderAlso
        {
            get => LvglGenerateCSourceAlso;
            set => LvglGenerateCSourceAlso = value;
        }

        // Backward compatibility alias for existing userOptions.json files
        public string fontFolderSaveSelect
        {
            get => fontHeaderSaveSelect;
            set { if (!string.IsNullOrEmpty(value)) fontHeaderSaveSelect = value; }
        }

        // Font TTF Generator Range Options
        public bool VlwRangeLowAscii { get; set; } = true;
        public bool VlwRangeExtendedAscii { get; set; } = false;
        public bool VlwRangeNumerics { get; set; } = false;
        public bool VlwRangeCurrency { get; set; } = false;
        public bool VlwRangeMath { get; set; } = false;
        public bool VlwRangeFrench { get; set; } = false;
        public bool VlwRangeGerman { get; set; } = false;
        public bool VlwRangeGreek { get; set; } = false;
        public bool VlwRangeBoxDrawing { get; set; } = false;
        public bool VlwRangeFontAwesome { get; set; } = false;

        public void AddRecentProject(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            if (RecentProjects == null)
            {
                RecentProjects = new();
            }

            // Remove if already exists (so we can move it to the top)
            RecentProjects.RemoveAll(p => p.Equals(path, StringComparison.OrdinalIgnoreCase));

            // Insert at the front
            RecentProjects.Insert(0, path);

            // Maintain only the last N
            if (RecentProjects.Count > MAX_RECENT_PROJECTS)
            {
                RecentProjects.RemoveRange(MAX_RECENT_PROJECTS, RecentProjects.Count - MAX_RECENT_PROJECTS);
            }

            Save();
        }

        private static string GetFilePath()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "userOptions.json");
        }

        public static UserOptions Load()
        {
            try
            {
                string path = GetFilePath();
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path);
                    var opts = JsonSerializer.Deserialize<UserOptions>(json) ?? new();
                    if (string.IsNullOrEmpty(opts.vlwHeaderSaveSelect) && !string.IsNullOrEmpty(opts.fontHeaderSaveSelect))
                    {
                        opts.vlwHeaderSaveSelect = opts.fontHeaderSaveSelect;
                    }
                    if (string.IsNullOrEmpty(opts.adafruitHeaderSaveSelect) && !string.IsNullOrEmpty(opts.fontHeaderSaveSelect))
                    {
                        opts.adafruitHeaderSaveSelect = opts.fontHeaderSaveSelect;
                    }
                    return opts;
                }
            }
            catch (Exception)
            {
                /* Fallback to defaults */
            }
            return new();
        }

        public void Save()
        {
            try
            {
                string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(GetFilePath(), json);
            }
            catch (Exception)
            {
                /* Quiet fail */
            }
        }
    }
}
