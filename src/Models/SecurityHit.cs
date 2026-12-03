using System.IO;

namespace ESP32_Wrangler.Models
{
    public class SecurityHit
    {
        public string FilePath { get; set; } = "";
        public string FileName => Path.GetFileName(FilePath);
        public int LineNumber { get; set; }
        public string OriginalLine { get; set; } = "";
        public string AnonymizedLine { get; set; } = "";
        public bool ShouldAnonymize { get; set; } = true;
    }
}
