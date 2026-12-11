using Plugin.Maui.Audio;
using MusicPlayer.Models;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.Maui.Storage;
using Timer = System.Timers.Timer;

namespace MusicPlayer.Services;

public class PlayerService : INotifyPropertyChanged, IDisposable
{
    private const double DuckedVolume = 0.2;
    private readonly IAudioManager _audioManager;
    private readonly IMediaNotificationService _notificationService;
    private readonly LibraryService _library;
    private readonly ILocalAudioSource _localAudio;
    private readonly IPlaybackFocus? _playbackFocus;
    private readonly Timer _progressTimer = new(200) { AutoReset = true };
    private ITrackAudioPlayer? _audioPlayer;
    private Stream? _audioStream;
    private IReadOnlyList<Song> _playlist = Array.Empty<Song>();
    private Dictionary<string, int> _songIndex = new();
    private readonly HashSet<string> _playedInShuffle = new();
    private Song? _currentSong;
    private bool _isPlaying, _isShuffle, _isRepeat, _isPlayerExpanded, _initialized, _disposed;
    private double _currentPosition, _duration, _resumePosition;
    private double _pendingResumePosition;
    private int _progressUpdateQueued;
    private bool _ducked;
    private Task? _initialization;

    public PlayerService(IAudioManager audioManager, IMediaNotificationService notificationService, LibraryService library,
        ILocalAudioSource? localAudio = null, IPlaybackFocus? playbackFocus = null)
    {
        _audioManager = audioManager;
        _notificationService = notificationService;
        _library = library;
        _localAudio = localAudio ?? new UnsupportedLocalAudioSource();
        _playbackFocus = playbackFocus;
        if (_playbackFocus is not null) _playbackFocus.Interrupted += OnPlaybackInterrupted;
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
    public bool IsShuffle { get => _isShuffle; private set { _isShuffle = value; OnPropertyChanged(); } }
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
            ReplaceQueue(savedCollection);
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
        ReplaceQueue(collectionId);
        ReconcileCurrentSong(selectFirst: true);
    });

    public Task PlayFromCollectionAsync(string? collectionId, Song? song = null, bool shuffle = false) => RunAsync(() =>
    {
        _playedInShuffle.Clear();
        IsShuffle = shuffle;
        ReplaceQueue(collectionId);
        var selected = song is not null ? FindMember(song.FilePath)
            : _playlist.Count == 0 ? null : _playlist[shuffle ? Random.Shared.Next(_playlist.Count) : 0];
        if (selected is null) { ReconcileCurrentSong(selectFirst: true); return; }
        PlayCore(selected);
    });

    private void LibraryChanged() => MainThread.BeginInvokeOnMainThread(() =>
    {
        if (!_initialized || _disposed) return;
        ReplaceQueue(ActiveCollectionId);
        ReconcileCurrentSong(selectFirst: false);
    });

    private void ArtworkChanged(Song song) => MainThread.BeginInvokeOnMainThread(() =>
    {
        if (_disposed || CurrentSong?.FilePath != song.FilePath) return;
        _notificationService.UpdateMetadata(song.Title, song.Author, song.NotificationArtwork, Duration);
        _notificationService.UpdatePlaybackStatus(IsPlaying, CurrentPosition);
    });

    private Song? FindMember(string? path) => path is not null && _songIndex.TryGetValue(path, out var index) ? _playlist[index] : null;

    private void ReplaceQueue(string? collectionId)
    {
        if (collectionId is not null && !_library.Collections.Any(c => c.Id == collectionId))
            collectionId = null;
        if (collectionId != ActiveCollectionId) _playedInShuffle.Clear();
        ActiveCollectionId = collectionId;
        _playlist = Array.AsReadOnly(_library.GetCollectionSongs(ActiveCollectionId)
            .DistinctBy(s => s.FilePath).ToArray());
        _songIndex = _playlist.Select((song, index) => (song, index)).ToDictionary(x => x.song.FilePath, x => x.index);
        _playedInShuffle.RemoveWhere(path => !_songIndex.ContainsKey(path));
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
        if (next is not null && continuePlaying) NextCore();
        else
        {
            StopNativePlayer();
            ReleasePlaybackFocus();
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
            if (IsShuffle) _playedInShuffle.Add(song.FilePath);
            CurrentSong = song;
            Duration = 0;
            _pendingResumePosition = double.IsFinite(resumeAt) ? Math.Max(0, resumeAt) : 0;
            Preferences.Set("LastSongPath", song.FilePath);
            SavePosition(_pendingResumePosition);
            if (song.IsLocal) _audioPlayer = _localAudio.CreatePlayer(song.FilePath);
            else
            {
                _audioStream = new FileStream(song.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                _audioPlayer = CreateDownloadPlayer(_audioStream);
            }
            _audioPlayer.PlaybackEnded += OnPlaybackEnded;
            _audioPlayer.PlaybackFailed += OnPlaybackFailed;
            UpdateDuration(_audioPlayer);
            StartNativePlayback();
            _notificationService.UpdateMetadata(song.Title, song.Author, song.NotificationArtwork, Duration);
            _notificationService.UpdatePlaybackStatus(IsPlaying, CurrentPosition);
        }
        catch (Exception ex)
        {
            PlaybackError = song.IsLocal
                ? "This device song could not be played. Sync device music to refresh access and check that the file is still available and supported by your device."
                : "This song could not be played. Check that its audio file is still available.";
            StopNativePlayer();
            ReleasePlaybackFocus();
            IsPlaying = false;
            _notificationService.Clear();
            Console.WriteLine($"Error playing song natively: {ex.Message}");
        }
    }

    private ITrackAudioPlayer CreateDownloadPlayer(Stream stream)
    {
#if ANDROID
        return new PluginTrackAudioPlayer(_audioManager.CreatePlayer(stream, new AudioPlayerOptions
        {
            AudioUsageKind = global::Android.Media.AudioUsageKind.Media,
            AudioContentType = global::Android.Media.AudioContentType.Music
        }));
#elif WINDOWS
        return new Platforms.Windows.WindowsTrackAudioPlayer(stream,
            _notificationService as Platforms.Windows.WindowsMediaNotificationService);
#else
        return new PluginTrackAudioPlayer(_audioManager.CreatePlayer(stream));
#endif
    }

    private void StartNativePlayback()
    {
        if (_audioPlayer is not { } player) return;
        if (_playbackFocus is not null && !_playbackFocus.TryAcquire())
        {
            IsPlaying = false;
            PlaybackError = "Audio is in use. Try playing again when the interruption ends.";
            return;
        }

        RestorePendingPosition(player);
        player.SetVolume(_ducked ? DuckedVolume : 1);
        player.Play();
        PlaybackError = "";
        IsPlaying = true;
        _progressTimer.Start();
    }

    private void ReleasePlaybackFocus()
    {
        _ducked = false;
        _playbackFocus?.Release();
    }

    private void OnPlaybackInterrupted(PlaybackInterruption interruption) => MainThread.BeginInvokeOnMainThread(() =>
    {
        if (_disposed || !IsPlaying || _audioPlayer is not { } player) return;
        try
        {
            switch (interruption)
            {
                case PlaybackInterruption.Duck:
                case PlaybackInterruption.RestoreVolume:
                    _ducked = interruption == PlaybackInterruption.Duck;
                    player.SetVolume(_ducked ? DuckedVolume : 1);
                    break;
                case PlaybackInterruption.FocusLost:
                    PauseNativePlayback(player);
                    break;
                case PlaybackInterruption.OutputDisconnected:
                    PauseNativePlayback(player, outputDisconnected: true);
                    break;
            }
        }
        catch (Exception ex) { HandleNativePlaybackFailure(ex); }
    });

    private void PauseNativePlayback(ITrackAudioPlayer player, bool outputDisconnected = false)
    {
        player.Pause();
        _progressTimer.Stop();
        IsPlaying = false;
        var position = _pendingResumePosition > 0 ? _pendingResumePosition : player.CurrentPosition;
        // Windows can reset the native clock while routing away from a disconnected output.
        if (outputDisconnected && position < CurrentPosition) position = _pendingResumePosition = CurrentPosition;
        SavePosition(position);
        ReleasePlaybackFocus();
        _notificationService.UpdatePlaybackStatus(false, CurrentPosition);
    }

    private void StopNativePlayer()
    {
        _progressTimer.Stop();
        _pendingResumePosition = 0;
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
            catch (Exception ex) { HandleNativePlaybackFailure(ex); }
            finally { Interlocked.Exchange(ref _progressUpdateQueued, 0); }
        });
    }

    private void UpdateProgress()
    {
        if (_disposed || _audioPlayer is not { } player || !IsPlaying) return;
        // The Windows decoder may report the duration only after playback starts.
        if (UpdateDuration(player) && CurrentSong is { } song)
            _notificationService.UpdateMetadata(song.Title, song.Author, song.NotificationArtwork, Duration);
        if (_pendingResumePosition > 0)
        {
            if (RestorePendingPosition(player)) _notificationService.UpdatePlaybackStatus(true, CurrentPosition);
            return;
        }
        var position = player.CurrentPosition;
        if (Math.Abs(position - CurrentPosition) < 0.1) return;
        var persist = Math.Floor(position) != Math.Floor(CurrentPosition);
        CurrentPosition = position;
        if (persist) Preferences.Set("LastSongPosition", position);
    }

    private bool UpdateDuration(ITrackAudioPlayer player)
    {
        if (Duration > 0) return false;
        var duration = player.Duration;
        if (!double.IsFinite(duration) || duration <= 0) return false;
        Duration = duration;
        return true;
    }

    private bool RestorePendingPosition(ITrackAudioPlayer player)
    {
        if (_pendingResumePosition <= 0 || Duration <= 0 || !player.CanSeek) return false;
        SeekCore(player, _pendingResumePosition < Duration ? _pendingResumePosition : 0);
        return true;
    }

    private void SavePosition(double position)
    {
        CurrentPosition = _resumePosition = position;
        Preferences.Set("LastSongPosition", position);
    }

    private void OnPlaybackEnded(object? sender, EventArgs e) => MainThread.BeginInvokeOnMainThread(() =>
    {
        if (_disposed || !IsPlaying || (sender is not null && !ReferenceEquals(sender, _audioPlayer))) return;
        _progressTimer.Stop();
        TrackEndedCore();
    });

    private void OnPlaybackFailed(object? sender, EventArgs e) => MainThread.BeginInvokeOnMainThread(() =>
    {
        if (_disposed || !ReferenceEquals(sender, _audioPlayer)) return;
        SavePosition(CurrentPosition);
        StopNativePlayer();
        ReleasePlaybackFocus();
        IsPlaying = false;
        PlaybackError = CurrentSong?.IsLocal == true
            ? "This device audio could not be played. Sync device music to refresh access, or choose another song."
            : "This song could not be played. Try playing it again or choose another song.";
        _notificationService.Clear();
    });

    public Task ToggleShuffle() => RunAsync(() =>
    {
        _playedInShuffle.Clear();
        IsShuffle = !IsShuffle;
        if (IsShuffle && CurrentSong is { } song) _playedInShuffle.Add(song.FilePath);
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
        try
        {
            if (IsPlaying) PauseNativePlayback(_audioPlayer);
            else
            {
                StartNativePlayback();
                _notificationService.UpdatePlaybackStatus(IsPlaying, CurrentPosition);
            }
        }
        catch (Exception ex) { HandleNativePlaybackFailure(ex); }
    }

    private void HandleNativePlaybackFailure(Exception error)
    {
        SavePosition(CurrentPosition);
        StopNativePlayer();
        ReleasePlaybackFocus();
        IsPlaying = false;
        PlaybackError = "Playback was interrupted. Try playing the song again.";
        _notificationService.UpdatePlaybackStatus(false, CurrentPosition);
        Console.WriteLine($"Audio playback was interrupted: {error.Message}");
    }

    public void Seek(double seconds)
    {
        if (_disposed || Duration <= 0 || !double.IsFinite(seconds) || _audioPlayer is not { CanSeek: true } player) return;
        SeekCore(player, Math.Clamp(seconds, 0, Duration));
        _notificationService.UpdatePlaybackStatus(IsPlaying, CurrentPosition);
    }

    private void SeekCore(ITrackAudioPlayer player, double position)
    {
        player.Seek(position);
        _pendingResumePosition = 0;
        SavePosition(position);
    }

    public Task PlayNext() => RunAsync(NextCore);
    private void NextCore()
    {
        if (_playlist.Count == 0) return;
        var index = CurrentSong is not null && _songIndex.TryGetValue(CurrentSong.FilePath, out var current) ? current : -1;
        if (IsShuffle && _playlist.Count > 1)
        {
            if (index >= 0) _playedInShuffle.Add(_playlist[index].FilePath);
            if (_playedInShuffle.Count == _playlist.Count) _playedInShuffle.Clear();
            // Keep the last song eligible in the new pass, but never start with it.
            var choices = _playlist.Where((song, position) => position != index && !_playedInShuffle.Contains(song.FilePath)).ToArray();
            PlayCore(choices[Random.Shared.Next(choices.Length)]);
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
        if (_playbackFocus is not null) _playbackFocus.Interrupted -= OnPlaybackInterrupted;
        StopNativePlayer();
        ReleasePlaybackFocus();
        _notificationService.Clear();
        _progressTimer.Dispose();
    }
}
