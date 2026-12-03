using System;
using System.Linq;
using System.Windows;
using Microsoft.Win32;

namespace ESP32_Wrangler
{
    public partial class App : Application
    {
        private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        public static bool IsLightTheme { get; private set; } = false;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            UpdateTheme();
            
            // Configure FFMpegCore
            FFMpegCore.GlobalFFOptions.Configure(new FFMpegCore.FFOptions {
                BinaryFolder = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg")
            });
        }

        public void UpdateTheme()
        {
            IsLightTheme = false;
            var themeUri = new Uri("Themes/DarkTheme.xaml", UriKind.Relative);

            var oldTheme = Resources.MergedDictionaries.FirstOrDefault(d => d.Source != null && d.Source.OriginalString.Contains("Theme.xaml"));
            if (oldTheme != null) Resources.MergedDictionaries.Remove(oldTheme);

            Resources.MergedDictionaries.Add(new ResourceDictionary { Source = themeUri });
        }
    }
}
