using System;
using System.ComponentModel;
using System.Text.Json.Serialization;

namespace ESP32_Wrangler.Models
{
    public class FileItem : INotifyPropertyChanged
    {
        private string _name = string.Empty;
        private bool _isEditing = false;
        private bool _isDir = false;
        private long _mtime = 0;
        private long _size = 0;

        public string Name
        {
            get => _name;
            set
            {
                _name = value;
                OnPropertyChanged(nameof(Name));
            }
        }

        public string Path { get; set; } = string.Empty;

        public long Size
        {
            get => _size;
            set
            {
                _size = value;
                OnPropertyChanged(nameof(Size));
                OnPropertyChanged(nameof(SizeStr));
            }
        }

        public long mtime
        {
            get => _mtime;
            set
            {
                _mtime = value;
                OnPropertyChanged(nameof(mtime));
                OnPropertyChanged(nameof(DateStr));
                OnPropertyChanged(nameof(Modified));
            }
        }

        public bool isDir
        {
            get => _isDir;
            set
            {
                _isDir = value;
                OnPropertyChanged(nameof(isDir));
                OnPropertyChanged(nameof(IsDirectory));
                OnPropertyChanged(nameof(HeaderIcon));
            }
        }

        private bool _isDropTarget = false;

        public bool IsEditing
        {
            get => _isEditing;
            set
            {
                _isEditing = value;
                OnPropertyChanged(nameof(IsEditing));
            }
        }

        public bool IsDropTarget
        {
            get => _isDropTarget;
            set
            {
                _isDropTarget = value;
                OnPropertyChanged(nameof(IsDropTarget));
            }
        }

        // --- Logic Properties ---
        public bool IsDirectory
        {
            get => isDir;
            set => isDir = value;
        }
        public DateTime Modified
        {
            get => DateTimeOffset.FromUnixTimeSeconds(mtime).LocalDateTime;
            set => mtime = new DateTimeOffset(value).ToUnixTimeSeconds();
        }

        public string SizeStr => isDir ? "<DIR>" : (Size / 1024.0).ToString("N2") + " KB";
        public string DateStr => mtime > 0 ? Modified.ToString("yyyy-MM-dd") + " " + Modified.ToString("HH:mm:ss") : "---";
        public string HeaderIcon => isDir ? "📁" : "📄";

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        public override string ToString() => Name;

        // Backup for Cancel
        [JsonIgnore] public string OldName { get; set; } = string.Empty;
    }
}
