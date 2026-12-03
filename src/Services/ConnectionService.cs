using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using ESP32_Wrangler.Constants;

using ESP32_Wrangler.Models;

namespace ESP32_Wrangler.Services
{
    public class ConnectionService : INotifyPropertyChanged
    {
        private string _activeIp = "";
        private EspChipInfo? _currentChipInfo = null;

        public EspChipInfo? CurrentChipInfo
        {
            get => _currentChipInfo;
            set
            {
                if (_currentChipInfo != value)
                {
                    _currentChipInfo = value;
                    OnPropertyChanged();
                }
            }
        }

        public string ActiveIp
        {
            get => _activeIp;
            set
            {
                if (_activeIp != value)
                {
                    _activeIp = value;
                    OnPropertyChanged();
                }
            }
        }

        public string GetBaseUrl()
        {
            if (string.IsNullOrEmpty(ActiveIp)) return "";
            return ActiveIp.StartsWith("http") ? ActiveIp : $"http://{ActiveIp}{EspApi.DefaultPort}";
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
