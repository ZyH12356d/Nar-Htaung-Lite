using Plugin.Maui.Audio;
using MusicPlayer.Models;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.Maui.Storage;
using Timer = System.Timers.Timer;

namespace MusicPlayer.Services;

public class PlayerService : INotifyPropertyChanged, IDisposable, IAsyncDisposable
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
    private readonly PlaybackQueue _queue = new();
    private bool _completed;
    private Song? _currentSong;
    private bool _isPlaying, _isPlayerExpanded, _initialized, _disposed;
    private double _currentPosition, _duration, _resumePosition;
    private double _pendingResumePosition;
    private int _progressUpdateQueued;
    private bool _ducked;
    private Task? _initialization;
    private LibraryOrder? _sourceOrder;
    private string? _sourceFilter;
    private Task _metadataWrites = Task.CompletedTask;
    private Task _lastSave = Task.CompletedTask;
    private PlaybackSession? _unsavedSnapshot;
    private bool _dirty = true;
    private long _lastCheckpoint;
    private readonly ListeningTime _listening;
    private string? _listeningSong;
    private bool _recentRecorded;
    private bool _durationAttempted;


    public PlayerService(IAudioManager audioManager, IMediaNotificationService notificationService, LibraryService library,
        ILocalAudioSource? localAudio = null, IPlaybackFocus? playbackFocus = null, TimeProvider? clock = null)
    {
        _listening = new(clock);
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
        : ListeningLibrary.IsBuiltIn(ActiveCollectionId) ? ListeningLibrary.Name(ActiveCollectionId)
        : _library.Collections.FirstOrDefault(c => c.Id == ActiveCollectionId)?.Name ?? "Collection";
    public Song? CurrentSong { get => _currentSong; private set { _currentSong = value; OnPropertyChanged(); } }
    public bool IsPlaying { get => _isPlaying; private set { _isPlaying = value; OnPropertyChanged(); } }
    public bool IsShuffle => _queue.Shuffle;
    public RepeatMode Repeat => _queue.Repeat;
    public IReadOnlyList<PlaybackEntry> Upcoming => _queue.Upcoming;
    public bool CanSeek { get; private set; }
    public bool IsPlayerExpanded { get => _isPlayerExpanded; set { _isPlayerExpanded = value; OnPropertyChanged(); } }
    public double CurrentPosition { get => _currentPosition; private set { _currentPosition = value; OnPropertyChanged(); } }
    public double Duration { get => _duration; private set { _duration = value; OnPropertyChanged(); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    private string _playbackError = "";
    public string PlaybackError { get => _playbackError; private set { _playbackError = value; OnPropertyChanged(); } }
    private void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        if (name == nameof(Upcoming)) _dirty = true;
        PropertyChanged?.Invoke(this, new(name));
    }

    public void SavePlaybackPosition()
    {
        if (!_initialized || _disposed) return;
        Checkpoint();
    }

    private void Checkpoint()
    {
        if (!_initialized || _disposed) return;
        var snapshot = _dirty ? _queue.Snapshot(ActiveCollectionId, _sourceOrder, _sourceFilter) : null;
        _dirty = false;
        _lastCheckpoint = Environment.TickCount64;
        _lastSave = WriteAfterAsync(_lastSave, snapshot, CurrentPosition, _completed);
    }

    private async Task WriteAfterAsync(Task previous, PlaybackSession? state, double position, bool completed)
    {
        await previous.ConfigureAwait(false);
        state ??= _unsavedSnapshot;
        try
        {
            await _library.Database.WritePlaybackAsync(state, position, completed).ConfigureAwait(false);
            _unsavedSnapshot = null;
        }
        catch (Exception ex)
        {
            _unsavedSnapshot = state;
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (_disposed) return;
                _dirty = true;
                PlaybackError = $"Could not save playback for restart. {ex.Message}";
            });
        }
    }

    public Task InitializeAsync() => _initialization ??= InitializeCoreAsync();

    private async Task InitializeCoreAsync()
    {
        await _library.LoadLibraryAsync();
        var saved = await _library.Database.ReadPlaybackAsync();
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            if (_disposed) return;
            if (saved.Session is { } session)
            {
                _sourceOrder = session.Order;
                _sourceFilter = session.Filter;
                ReplaceQueue(session.Source);
                _queue.Restore(session, _playlist, _library.Songs);
                CurrentSong = _queue.Current?.Song;
                var same = _queue.Current is not null && _queue.Current.Id == session.Current?.Id;
                _completed = same && saved.Completed;
                _resumePosition = same && double.IsFinite(saved.Position) ? Math.Max(0, saved.Position) : 0;
                CurrentPosition = _resumePosition;
                _initialized = true;
                OnPropertyChanged(nameof(Upcoming));
                OnPropertyChanged(nameof(IsShuffle));
                OnPropertyChanged(nameof(Repeat));
                return;
            }
            var savedCollection = Preferences.Get("PlaybackCollectionId", "");
            ReplaceQueue(savedCollection);
            var lastPath = Preferences.Get("LastSongPath", "");
            CurrentSong = _playlist.FirstOrDefault(s => s.FilePath == lastPath);
            _queue.Start(_playlist, CurrentSong, false);
            _resumePosition = CurrentSong is null ? 0 : Math.Max(0, Preferences.Get("LastSongPosition", 0.0));
            CurrentPosition = _resumePosition;
            _initialized = true;
        });
    }

    private async Task RunAsync(Action action)
    {
        await InitializeAsync();
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            if (_disposed) return;
            action();
            Checkpoint();
        });
        await _metadataWrites;
        await _lastSave;
    }

    public Task SelectCollectionAsync(string? collectionId) => RunAsync(() =>
    {
        if (ActiveCollectionId != collectionId) { _sourceOrder = null; _sourceFilter = null; }
        RefreshSource(collectionId);
        ReconcileCurrentSong(selectFirst: true);
    });

    public Task PlayFromCollectionAsync(string? collectionId, Song? song = null, bool shuffle = false, LibraryOrder? order = null, string? filter = null) => RunAsync(() =>
    {
        _sourceOrder = order;
        _sourceFilter = filter;
        ReplaceQueue(collectionId);
        var selected = song is not null ? FindMember(song.FilePath)
            : _playlist.Count == 0 ? null : _playlist[shuffle ? Random.Shared.Next(_playlist.Count) : 0];
        _queue.Start(_playlist, selected ?? FindMember(CurrentSong?.FilePath), shuffle);
        OnPropertyChanged(nameof(IsShuffle));
        OnPropertyChanged(nameof(Upcoming));
        if (selected is null) { ReconcileCurrentSong(selectFirst: true); return; }
        PlayCore(selected);
    });

    private void LibraryChanged() => MainThread.BeginInvokeOnMainThread(() =>
    {
        if (!_initialized || _disposed) return;
        RefreshSource(ActiveCollectionId);
        ReconcileCurrentSong(selectFirst: false);
        Checkpoint();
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
        if (collectionId is not null && !ListeningLibrary.IsBuiltIn(collectionId) && !_library.Collections.Any(c => c.Id == collectionId))
            collectionId = null;
        ActiveCollectionId = collectionId;
        var songs = _library.GetCollectionSongs(ActiveCollectionId);
        if (!string.IsNullOrEmpty(_sourceFilter)) songs = songs.Where(s => s.Matches(_sourceFilter));
        _playlist = Array.AsReadOnly((_sourceOrder?.Apply(songs) ?? songs).DistinctBy(s => s.FilePath).ToArray());
        _songIndex = _playlist.Select((song, index) => (song, index)).ToDictionary(x => x.song.FilePath, x => x.index);
        Preferences.Set("PlaybackCollectionId", ActiveCollectionId ?? "");
        OnPropertyChanged(nameof(Playlist));
        OnPropertyChanged(nameof(ActiveCollectionId));
        OnPropertyChanged(nameof(ActiveCollectionName));
    }

    private void RefreshSource(string? id)
    {
        var previousId = ActiveCollectionId;
        ReplaceQueue(id);
        if (previousId != ActiveCollectionId && previousId != id)
            _queue.Start(_playlist, FindMember(CurrentSong?.FilePath), IsShuffle);
        else
            _queue.Reconcile(_playlist, _library.Songs);
        OnPropertyChanged(nameof(Upcoming));
    }

    private void ReconcileCurrentSong(bool selectFirst)
    {
        var retained = _queue.Current?.Song;
        if (retained is not null)
        {
            if (!ReferenceEquals(retained, CurrentSong)) CurrentSong = retained;
            return;
        }
        if (CurrentSong is null && !selectFirst) return;
        var continuePlaying = IsPlaying;
        var next = _queue.Advance();
        if (next is null && _playlist.Count > 0)
        {
            next = _playlist[0];
            _queue.Start(_playlist, next, IsShuffle);
        }
        OnPropertyChanged(nameof(Upcoming));
        if (next is not null && continuePlaying) PlayCore(next);
        else
        {
            StopNativePlayer();
            ReleasePlaybackFocus();
            IsPlaying = false;
            _completed = false;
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

    public Task EnqueueAsync(Song song, bool next) => RunAsync(() =>
    {
        var member = _library.Songs.FirstOrDefault(s => s.Id == song.Id);
        if (member is null) return;
        _queue.Enqueue(member, next);
        if (CurrentSong is null) CurrentSong = _queue.Current?.Song;
        OnPropertyChanged(nameof(Upcoming));
    });

    public Task MoveUpcoming(Guid id, Guid target) => EditUpcoming(() => _queue.Move(id, target));
    public Task RemoveUpcoming(Guid id) => EditUpcoming(() => _queue.Remove(id));
    public Task ClearUpcoming() => EditUpcoming(_queue.ClearUpcoming);
    private Task EditUpcoming(Action edit) => RunAsync(() =>
    {
        edit();
        OnPropertyChanged(nameof(Upcoming));
    });

    // A source list can play its own members. Queue controls address individual occurrences.
    public Task PlaySong(Song song) => RunAsync(() =>
    {
        var member = FindMember(song.FilePath);
        if (member is null) return;
        if (member.Id == CurrentSong?.Id) PlayCore(member);
        else if (Upcoming.FirstOrDefault(e => e.Song.Id == member.Id) is { } entry)
            PlayUpcomingCore(entry);
        else
        {
            _queue.Start(_playlist, member, IsShuffle);
            OnPropertyChanged(nameof(Upcoming));
            PlayCore(member);
        }
    });

    private void PlayCore(Song song, double resumeAt = 0)
    {
        if (IsPlaying && _audioPlayer is { } previous)
        {
            try { CountListening(previous.CurrentPosition); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }
        StopNativePlayer();
        PlaybackError = "";
        try
        {
            // Drop the previous source even if the new file cannot be opened or decoded.
            _completed = false;
            _listening.Reset();
            _listeningSong = song.Id;
            _recentRecorded = false;
            _durationAttempted = false;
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
        _listening.Anchor(CurrentPosition);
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
        CountListening(position);
        SavePosition(position);
        Checkpoint();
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
            var previous = _audioPlayer;
            _audioPlayer = null;
            try { previous.Stop(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            try { previous.Dispose(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }
        SetCanSeek(false);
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
        CountListening(position);
        if (Math.Abs(position - CurrentPosition) < 0.1) return;
        CurrentPosition = position;
        if (Environment.TickCount64 - _lastCheckpoint >= 5000) Checkpoint();
    }

    private void CountListening(double position)
    {
        if (_recentRecorded || _listeningSong is null || !_listening.Sample(position)) return;
        _recentRecorded = true;
        TrackWrite(_library.MarkPlayedAsync(_listeningSong));
    }

    private void TrackWrite(Task write)
    {
        var task = ReportWriteAsync(write);
        _metadataWrites = _metadataWrites.IsCompleted ? task : Task.WhenAll(_metadataWrites, task);
    }

    private async Task ReportWriteAsync(Task write)
    {
        try { await write; }
        catch (Exception ex) { MainThread.BeginInvokeOnMainThread(() => PlaybackError = $"Library update failed. {ex.Message}"); }
    }

    private bool UpdateDuration(ITrackAudioPlayer player)
    {
        if (Duration > 0)
        {
            SetCanSeek(player.CanSeek);
            return false;
        }
        var duration = player.Duration;
        if (!double.IsFinite(duration) || duration <= 0) return false;
        Duration = duration;
        SetCanSeek(player.CanSeek);
        if (!_durationAttempted && CurrentSong is { DurationMs: 0 } track && duration >= 0.001)
        {
            _durationAttempted = true;
            TrackWrite(_library.StoreDurationsAsync(new() { (track.Id, (long)(duration * 1000)) }));
        }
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
        if (_disposed || !IsPlaying || !ReferenceEquals(sender, _audioPlayer)) return;
        _progressTimer.Stop();
        TrackEndedCore();
        Checkpoint();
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
        Checkpoint();
    });

    public Task ToggleShuffle() => RunAsync(() =>
    {
        _queue.ToggleShuffle();
        OnPropertyChanged(nameof(IsShuffle));
        OnPropertyChanged(nameof(Upcoming));
    });

    public Task CycleRepeat() => RunAsync(() =>
    {
        _queue.CycleRepeat();
        OnPropertyChanged(nameof(Repeat));
        OnPropertyChanged(nameof(Upcoming));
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
        if (_completed && CurrentSong is { } finished)
        {
            PlayCore(finished);
            return;
        }
        if (_audioPlayer is null)
        {
            if (CurrentSong is { } song && _queue.Current?.Song.Id == song.Id) PlayCore(song, _resumePosition);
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
        if (_disposed || Duration <= 0 || !double.IsFinite(seconds) || _audioPlayer is not { } player) return;
        try
        {
            SetCanSeek(player.CanSeek);
            if (!CanSeek) return;
            if (IsPlaying) CountListening(player.CurrentPosition);
            SeekCore(player, Math.Clamp(seconds, 0, Duration));
            _completed = false;
            Checkpoint();
            PlaybackError = "";
            _notificationService.UpdatePlaybackStatus(IsPlaying, CurrentPosition);
        }
        catch (Exception ex) { HandleNativePlaybackFailure(ex); }
    }

    private void SetCanSeek(bool value)
    {
        if (CanSeek == value) return;
        CanSeek = value;
        OnPropertyChanged(nameof(CanSeek));
    }

    private void SeekCore(ITrackAudioPlayer player, double position)
    {
        player.Seek(position);
        _listening.Anchor(position);
        _pendingResumePosition = 0;
        SavePosition(position);
    }

    public Task PlayNext() => RunAsync(() => PlayUpcomingCore());
    public Task PlayUpcoming(PlaybackEntry entry) => RunAsync(() => PlayUpcomingCore(entry));

    private bool PlayUpcomingCore(PlaybackEntry? entry = null)
    {
        if (_queue.Advance(entry) is not { } song) return false;
        OnPropertyChanged(nameof(Upcoming));
        PlayCore(song);
        return true;
    }

    public Task PlayPrevious() => RunAsync(() =>
    {
        if (_queue.Previous() is not { } song) return;
        OnPropertyChanged(nameof(Upcoming));
        PlayCore(song);
    });

    public Task HandleTrackEnded() => RunAsync(TrackEndedCore);
    private void TrackEndedCore()
    {
        if (!IsPlaying || CurrentSong is null) return;
        CountListening(Duration > 0 ? Duration : CurrentPosition);
        if (Repeat == RepeatMode.One) PlayCore(CurrentSong);
        else if (!PlayUpcomingCore())
        {
            // Keep the ended player attached so system media controls can replay it.
            _progressTimer.Stop();
            _completed = true;
            IsPlaying = false;
            SavePosition(Duration > 0 ? Duration : CurrentPosition);
            ReleasePlaybackFocus();
            _notificationService.UpdatePlaybackStatus(false, CurrentPosition);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await MainThread.InvokeOnMainThreadAsync(Dispose);
        await _metadataWrites.ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (_initialized) Checkpoint();
        _disposed = true;
        _lastSave.GetAwaiter().GetResult();
        _library.QueueChanged -= LibraryChanged;
        _library.ArtworkUpdated -= ArtworkChanged;
        if (_playbackFocus is not null) _playbackFocus.Interrupted -= OnPlaybackInterrupted;
        StopNativePlayer();
        ReleasePlaybackFocus();
        _notificationService.Clear();
        _progressTimer.Dispose();
    }
}
