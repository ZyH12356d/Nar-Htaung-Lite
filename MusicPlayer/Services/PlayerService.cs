using Plugin.Maui.Audio;
using MusicPlayer.Models;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.Maui.Storage;
using Timer = System.Timers.Timer;

namespace MusicPlayer.Services;

public class PlayerService : INotifyPropertyChanged, IDisposable
{
    private readonly IAudioManager _audioManager;
    private readonly IMediaNotificationService _notificationService;
    private readonly LibraryService _library;
    private readonly ILocalAudioSource _localAudio;
    private readonly Timer _progressTimer = new(200) { AutoReset = true };
    private ITrackAudioPlayer? _audioPlayer;
    private Stream? _audioStream;
    private IReadOnlyList<Song> _playlist = Array.Empty<Song>();
    private Dictionary<string, int> _songIndex = new();
    private Song? _currentSong;
    private bool _isPlaying, _isShuffle, _isRepeat, _isPlayerExpanded, _initialized, _disposed;
    private double _currentPosition, _duration, _resumePosition;
    private int _progressUpdateQueued;
    private Task? _initialization;

    public PlayerService(IAudioManager audioManager, IMediaNotificationService notificationService, LibraryService library,
        ILocalAudioSource? localAudio = null)
    {
        _audioManager = audioManager;
        _notificationService = notificationService;
        _library = library;
        _localAudio = localAudio ?? new UnsupportedLocalAudioSource();
        _library.QueueChanged += LibraryChanged;
        _library.ArtworkUpdated += ArtworkChanged;
        _progressTimer.Elapsed += (_, _) => QueueProgressUpdate();
    }

    // Only the player changes the queue. Visiting Home or repairing artwork must not replace it.
    public IReadOnlyList<Song> Playlist => _playlist;
    public string? ActiveCollectionId { get; private set; }
    public string ActiveCollectionName => ActiveCollectionId is null ? "All music"
        : _library.Collections.FirstOrDefault(c => c.Id == ActiveCollectionId)?.Name ?? "Collection";
    public Song? CurrentSong { get => _currentSong; private set { _currentSong = value; OnPropertyChanged(); } }
    public bool IsPlaying { get => _isPlaying; private set { _isPlaying = value; OnPropertyChanged(); } }
    public bool IsShuffle { get => _isShuffle; set { _isShuffle = value; OnPropertyChanged(); } }
    public bool IsRepeat { get => _isRepeat; set { _isRepeat = value; OnPropertyChanged(); } }
    public bool IsPlayerExpanded { get => _isPlayerExpanded; set { _isPlayerExpanded = value; OnPropertyChanged(); } }
    public double CurrentPosition { get => _currentPosition; private set { _currentPosition = value; OnPropertyChanged(); } }
    public double Duration { get => _duration; private set { _duration = value; OnPropertyChanged(); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    private string _playbackError = "";
    public string PlaybackError { get => _playbackError; private set { _playbackError = value; OnPropertyChanged(); } }
    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));

    public Task InitializeAsync() => _initialization ??= InitializeCoreAsync();

    private async Task InitializeCoreAsync()
    {
        await _library.LoadLibraryAsync();
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            if (_disposed) return;
            var savedCollection = Preferences.Get("PlaybackCollectionId", "");
            ActiveCollectionId = _library.Collections.Any(c => c.Id == savedCollection) ? savedCollection : null;
            ReplaceQueue();
            var lastPath = Preferences.Get("LastSongPath", "");
            CurrentSong = _playlist.FirstOrDefault(s => s.FilePath == lastPath);
            _resumePosition = CurrentSong is null ? 0 : Math.Max(0, Preferences.Get("LastSongPosition", 0.0));
            CurrentPosition = _resumePosition;
            _initialized = true;
        });
    }

    private async Task RunAsync(Action action)
    {
        await InitializeAsync();
        await MainThread.InvokeOnMainThreadAsync(() => { if (!_disposed) action(); });
    }

    public Task SelectCollectionAsync(string? collectionId) => RunAsync(() =>
    {
        ActiveCollectionId = collectionId;
        ReplaceQueue();
        ReconcileCurrentSong(selectFirst: true);
    });

    public Task PlayFromCollectionAsync(string? collectionId, Song? song = null, bool shuffle = false) => RunAsync(() =>
    {
        ActiveCollectionId = collectionId;
        IsShuffle = shuffle;
        ReplaceQueue();
        var selected = song is not null ? FindMember(song.FilePath)
            : _playlist.Count == 0 ? null : _playlist[shuffle ? Random.Shared.Next(_playlist.Count) : 0];
        if (selected is null) { ReconcileCurrentSong(selectFirst: true); return; }
        PlayCore(selected);
    });

    private void LibraryChanged() => MainThread.BeginInvokeOnMainThread(() =>
    {
        if (!_initialized || _disposed) return;
        ReplaceQueue();
        ReconcileCurrentSong(selectFirst: false);
    });

    private void ArtworkChanged(Song song) => MainThread.BeginInvokeOnMainThread(() =>
    {
        if (_disposed || CurrentSong?.FilePath != song.FilePath) return;
        _notificationService.UpdateMetadata(song.Title, song.Author, song.NotificationArtwork, Duration);
        _notificationService.UpdatePlaybackStatus(IsPlaying, CurrentPosition);
    });

    private Song? FindMember(string? path) => path is not null && _songIndex.TryGetValue(path, out var index) ? _playlist[index] : null;

    private void ReplaceQueue()
    {
        if (ActiveCollectionId is not null && !_library.Collections.Any(c => c.Id == ActiveCollectionId))
            ActiveCollectionId = null;
        _playlist = Array.AsReadOnly(_library.GetCollectionSongs(ActiveCollectionId)
            .DistinctBy(s => s.FilePath).ToArray());
        _songIndex = _playlist.Select((song, index) => (song, index)).ToDictionary(x => x.song.FilePath, x => x.index);
        Preferences.Set("PlaybackCollectionId", ActiveCollectionId ?? "");
        OnPropertyChanged(nameof(Playlist));
        OnPropertyChanged(nameof(ActiveCollectionId));
        OnPropertyChanged(nameof(ActiveCollectionName));
    }

    private void ReconcileCurrentSong(bool selectFirst)
    {
        var retained = FindMember(CurrentSong?.FilePath);
        if (retained is not null)
        {
            if (!ReferenceEquals(retained, CurrentSong)) CurrentSong = retained;
            return;
        }
        if (CurrentSong is null && !selectFirst) return;
        var continuePlaying = IsPlaying;
        var next = _playlist.FirstOrDefault();
        if (next is not null && continuePlaying) PlayCore(next);
        else
        {
            StopNativePlayer();
            IsPlaying = false;
            CurrentSong = next;
            Duration = CurrentPosition = _resumePosition = 0;
            Preferences.Set("LastSongPath", next?.FilePath ?? "");
            Preferences.Set("LastSongPosition", 0.0);
            if (next is null) _notificationService.Clear();
            else
            {
                _notificationService.UpdateMetadata(next.Title, next.Author, next.NotificationArtwork, 0);
                _notificationService.UpdatePlaybackStatus(false, 0);
            }
            if (next is null) IsPlayerExpanded = false;
        }
    }

    // Queue rows and skip controls may only play members of the active collection.
    public Task PlaySong(Song song) => RunAsync(() =>
    {
        var member = FindMember(song.FilePath);
        if (member is not null) PlayCore(member);
    });

    private void PlayCore(Song song, double resumeAt = 0)
    {
        StopNativePlayer();
        PlaybackError = "";
        try
        {
            // Drop the previous source even if the new file cannot be opened or decoded.
            CurrentSong = song;
            Duration = CurrentPosition = _resumePosition = 0;
            Preferences.Set("LastSongPath", song.FilePath);
            Preferences.Set("LastSongPosition", 0.0);
            if (song.IsLocal) _audioPlayer = _localAudio.CreatePlayer(song.FilePath);
            else
            {
                _audioStream = new FileStream(song.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                _audioPlayer = new PluginTrackAudioPlayer(_audioManager.CreatePlayer(_audioStream));
            }
            _audioPlayer.PlaybackEnded += OnPlaybackEnded;
            _audioPlayer.PlaybackFailed += OnPlaybackFailed;
            Duration = _audioPlayer.Duration;
            CurrentPosition = resumeAt > 0 && resumeAt < Duration ? resumeAt : 0;
            if (CurrentPosition > 0) _audioPlayer.Seek(CurrentPosition);
            Preferences.Set("LastSongPosition", CurrentPosition);
            _audioPlayer.Play();
            IsPlaying = true;
            _progressTimer.Start();
            _notificationService.UpdateMetadata(song.Title, song.Author, song.NotificationArtwork, Duration);
            _notificationService.UpdatePlaybackStatus(true, CurrentPosition);
        }
        catch (Exception ex)
        {
            PlaybackError = song.IsLocal
                ? "This device song could not be played. Sync device music to refresh access and check that the file is still available and supported by your device."
                : "This song could not be played. Check that its audio file is still available.";
            StopNativePlayer();
            IsPlaying = false;
            _notificationService.Clear();
            Console.WriteLine($"Error playing song natively: {ex.Message}");
        }
    }

    private void StopNativePlayer()
    {
        _progressTimer.Stop();
        if (_audioPlayer is not null)
        {
            _audioPlayer.PlaybackEnded -= OnPlaybackEnded;
            _audioPlayer.PlaybackFailed -= OnPlaybackFailed;
            _audioPlayer.Stop();
            _audioPlayer.Dispose();
            _audioPlayer = null;
        }
        _audioStream?.Dispose();
        _audioStream = null;
    }

    private void QueueProgressUpdate()
    {
        // A busy UI must not accumulate timer callbacks and replay stale work after a swipe.
        if (Interlocked.Exchange(ref _progressUpdateQueued, 1) != 0) return;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            try { UpdateProgress(); }
            finally { Interlocked.Exchange(ref _progressUpdateQueued, 0); }
        });
    }

    private void UpdateProgress()
    {
        if (_disposed || _audioPlayer is null || !IsPlaying) return;
        var position = _audioPlayer.CurrentPosition;
        if (Math.Abs(position - CurrentPosition) < 0.1) return;
        var persist = Math.Floor(position) != Math.Floor(CurrentPosition);
        CurrentPosition = position;
        if (persist) Preferences.Set("LastSongPosition", position);
    }

    private void OnPlaybackEnded(object? sender, EventArgs e) => MainThread.BeginInvokeOnMainThread(() =>
    {
        if (_disposed || (sender is not null && !ReferenceEquals(sender, _audioPlayer))) return;
        _progressTimer.Stop();
        TrackEndedCore();
    });

    private void OnPlaybackFailed(object? sender, EventArgs e) => MainThread.BeginInvokeOnMainThread(() =>
    {
        if (_disposed || !ReferenceEquals(sender, _audioPlayer)) return;
        StopNativePlayer();
        IsPlaying = false;
        PlaybackError = "This device audio could not be played. Sync device music to refresh access, or choose another song.";
        _notificationService.Clear();
    });

    public Task TogglePlayPause() => RunAsync(TogglePlayPauseCore);
    public Task HandleMediaActionAsync(string? action) => action switch
    {
        MediaPlaybackActions.Previous => PlayPrevious(),
        MediaPlaybackActions.Next => PlayNext(),
        MediaPlaybackActions.Toggle => TogglePlayPause(),
        MediaPlaybackActions.Play => RunAsync(() => { if (!IsPlaying) TogglePlayPauseCore(); }),
        MediaPlaybackActions.Pause => RunAsync(() => { if (IsPlaying) TogglePlayPauseCore(); }),
        _ => Task.CompletedTask
    };

    private void TogglePlayPauseCore()
    {
        if (_audioPlayer is null)
        {
            if (CurrentSong is { } song && _songIndex.ContainsKey(song.FilePath)) PlayCore(song, _resumePosition);
            return;
        }
        if (IsPlaying) { _audioPlayer.Pause(); _progressTimer.Stop(); IsPlaying = false; }
        else { _audioPlayer.Play(); _progressTimer.Start(); IsPlaying = true; }
        _notificationService.UpdatePlaybackStatus(IsPlaying, _audioPlayer.CurrentPosition);
    }

    public void Seek(double seconds)
    {
        if (_audioPlayer is null || _disposed) return;
        _audioPlayer.Seek(Math.Clamp(seconds, 0, Duration));
        CurrentPosition = _audioPlayer.CurrentPosition;
        Preferences.Set("LastSongPosition", CurrentPosition);
        _notificationService.UpdatePlaybackStatus(IsPlaying, CurrentPosition);
    }

    public Task PlayNext() => RunAsync(NextCore);
    private void NextCore()
    {
        if (_playlist.Count == 0) return;
        var index = CurrentSong is not null && _songIndex.TryGetValue(CurrentSong.FilePath, out var current) ? current : -1;
        if (IsShuffle && _playlist.Count > 1)
        {
            var choice = Random.Shared.Next(_playlist.Count - (index >= 0 ? 1 : 0));
            if (index >= 0 && choice >= index) choice++;
            PlayCore(_playlist[choice]);
        }
        else PlayCore(_playlist[(index + 1) % _playlist.Count]);
    }

    public Task PlayPrevious() => RunAsync(() =>
    {
        if (_playlist.Count == 0) return;
        var index = CurrentSong is not null && _songIndex.TryGetValue(CurrentSong.FilePath, out var current) ? current : -1;
        PlayCore(_playlist[index < 0 ? 0 : (index - 1 + _playlist.Count) % _playlist.Count]);
    });

    public Task HandleTrackEnded() => RunAsync(TrackEndedCore);
    private void TrackEndedCore()
    {
        if (IsRepeat && CurrentSong is { } song && _songIndex.ContainsKey(song.FilePath)) PlayCore(song);
        else NextCore();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _library.QueueChanged -= LibraryChanged;
        _library.ArtworkUpdated -= ArtworkChanged;
        StopNativePlayer();
        _notificationService.Clear();
        _progressTimer.Dispose();
    }
}
