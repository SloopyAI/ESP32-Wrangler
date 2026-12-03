using System.Collections.Generic;

namespace ESP32_Wrangler.Models
{
    public class BundleBuildOptions
    {
        public string ProjectPath { get; set; } = "";
        public string BundleName { get; set; } = "";
        public string Summary { get; set; } = "";
        public string DataDir { get; set; } = "data";
        public string? TargetGalleryPath { get; set; }
        
        public bool IncludeSource { get; set; }
        public bool IncludeFirmware { get; set; }
        public bool IncludeData { get; set; }
        public bool UseAiDescription { get; set; }
        public bool IncludeLocalPath { get; set; }
        
        public string? SelectedBinPath { get; set; }
        public string? PendingImagePath { get; set; }
        public string? PendingVideoPath { get; set; }
        public string? RecoveredDescription { get; set; }
        
        public HashSet<string> CustomAssetPaths { get; set; } = new HashSet<string>();
        public List<string> CarryOverEntries { get; set; } = new List<string>();
        public string? ScavengePath { get; set; }
        public List<SecurityHit> SecurityHits { get; set; } = new List<SecurityHit>();
    }
}
