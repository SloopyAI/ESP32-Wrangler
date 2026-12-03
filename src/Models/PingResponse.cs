namespace ESP32_Wrangler.Models
{
    public class PingResponse
    {
        public string status { get; set; } = "";
        public bool locked { get; set; } = false;
        public bool sd { get; set; } = false;
        public int? rssi { get; set; } = null;
    }
}
