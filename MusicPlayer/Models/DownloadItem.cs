using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace MusicPlayer.Models
{
    public enum DownloadStatus
    {
        Waiting,
        Processing,
        Downloading,
        Completed,
        Failed,
        Paused,
        Cancelled,
        Saving
    }

    public class DownloadItem : INotifyPropertyChanged
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
        private DownloadStatus _status;
        private double _progress;
        private string _errorMessage = string.Empty;

        public long DurationMs { get; set; }
        public string VideoId { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Author { get; set; } = string.Empty;
        public string ThumbnailUrl { get; set; } = string.Empty;
        public IReadOnlyList<string> ThumbnailUrls { get; set; } = Array.Empty<string>();
        public IReadOnlyList<string> CollectionIds { get; set; } = Array.Empty<string>();
        internal bool NeedsTrackDetails { get; private set; }
        internal Func<string, Task>? OnNewAudioSaved { get; set; }
        public bool CanPause => Status is DownloadStatus.Waiting or DownloadStatus.Processing or DownloadStatus.Downloading;
        public bool CanResume => Status == DownloadStatus.Paused;
        public bool CanCancel => CanPause || CanResume;
        public bool IsPending => CanCancel || Status == DownloadStatus.Saving;

        public DownloadStatus Status
        {
            get => _status;
            set => SetProperty(ref _status, value);
        }

        public double Progress
        {
            get => _progress;
            set => SetProperty(ref _progress, value);
        }

        public string ErrorMessage
        {
            get => _errorMessage;
            set => SetProperty(ref _errorMessage, value);
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        internal void SetTrackDetails(string title, string author, IReadOnlyList<string> thumbnails, bool pending = false)
        {
            Title = title;
            Author = author;
            ThumbnailUrls = thumbnails;
            ThumbnailUrl = thumbnails.FirstOrDefault() ?? string.Empty;
            NeedsTrackDetails = pending;
            OnPropertyChanged(nameof(Title));
        }

        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        protected bool SetProperty<T>(ref T storage, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(storage, value))
            {
                return false;
            }

            storage = value;
            OnPropertyChanged(propertyName);
            return true;
        }
    }

    public sealed record DownloadEnqueueResult(int Added, int AlreadyDownloaded, int AlreadyQueued);
}
