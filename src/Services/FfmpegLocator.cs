using System;
using System.IO;

namespace ESP32_Wrangler.Services
{
    public static class FfmpegLocator
    {
        public static string? ResolveExe(string exeName)
        {
            string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg", exeName);
            if (File.Exists(local)) return local;

            string appData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ESP32 Wrangler",
                "ffmpeg",
                exeName);
            if (File.Exists(appData)) return appData;

            string? pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(pathEnv))
            {
                foreach (string dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    try
                    {
                        string candidate = Path.Combine(dir.Trim(), exeName);
                        if (File.Exists(candidate)) return candidate;
                    }
                    catch { }
                }
            }

            return null;
        }

        public static string ResolveBinaryFolder()
        {
            string? ffmpegExe = ResolveExe("ffmpeg.exe");
            if (!string.IsNullOrEmpty(ffmpegExe))
            {
                string? dir = Path.GetDirectoryName(ffmpegExe);
                if (!string.IsNullOrEmpty(dir)) return dir;
            }
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg");
        }
    }
}
