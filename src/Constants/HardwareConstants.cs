namespace ESP32_Wrangler.Constants
{
    public static class EspApi
    {
        // --- Connection Settings ---
        public const string DefaultPort = ":8123";
        public const int DefaultConsolePort = 8124;
        public const int ConnectionTimeoutMs = 2000;
        public const int DiscoveryTimeoutMs = 350;
        public const int HeartbeatIntervalMs = 5000;
        public const int HeartbeatTimeoutMs = 800;

        // --- API Endpoints ---
        public const string Ping     = "/api/ping";
        public const string List     = "/api/list";
        public const string Info     = "/api/info";
        public const string Upload   = "/api/upload";
        public const string Download = "/api/download";
        public const string Delete   = "/api/delete";
        public const string Rename   = "/api/rename";
        public const string Reboot   = "/api/reboot";
        public const string MkDir    = "/api/mkdir";
        public const string Ota      = "/api/ota";
        public const string Copy     = "/api/copy";

        // --- Hardware Limits --- 
        public const int MaxLittleFSFilenameLength = 31; // LittleFS limit (32 bytes incl null terminator when formatted by mklittlefs)
        public const int MaxSDFilenameLength = 255; // SD limit (CONFIG_FATFS_MAX_LFN = 255)
        public const int MaxEsp32TotalPathLength = 250; // lfsFileServer.h path_buf[256] limit
        
        // --- Identification Tokens ---
        public const int NetworkChunkSize = 8192;
        public static readonly string[] IdentityTokens = { "ESP32", "MOVER", "WRANGLER" };
    }

    public static class NetworkErrorHelper
    {
        public static async System.Threading.Tasks.Task<string> GetBoardErrorMessageAsync(System.Net.Http.HttpResponseMessage response, string actionName, long offset = -1)
        {
            string body = "";
            try { body = (await response.Content.ReadAsStringAsync()).Trim(); } catch { }

            if ((int)response.StatusCode == 401)
                return "ACCESS DENIED: Incorrect Security Password. Please check the 'Security' tab.";

            if ((int)response.StatusCode == 507 || 
                body.Contains("Insufficient Storage", System.StringComparison.OrdinalIgnoreCase) || 
                body.Contains("Write Err", System.StringComparison.OrdinalIgnoreCase))
            {
                return "ESP32 storage is full.";
            }

            string offsetPart = offset >= 0 ? $" at offset {offset}" : "";
            string reason = string.IsNullOrWhiteSpace(body) ? response.StatusCode.ToString() : $"{response.StatusCode}\nBoard Message: {body}";
            return $"{actionName} failed{offsetPart}: {reason}";
        }
    }
}
