using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Maui.Storage;
using MusicPlayer.Models;
using MusicPlayer.Services;
using Plugin.Maui.Audio;

internal static class PlaybackRegression
{
    public static async Task ProgressBacklogAsync()
    {
        await using var test = await Fixture.CreateAsync();
        await test.Player.PlayFromCollectionAsync(null, test.Songs[0]);
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readingsBefore = 0;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            readingsBefore = test.Audio.Current!.PositionReads;
            started.SetResult();
            release.Wait(TimeSpan.FromSeconds(5));
        });
        try { await started.Task; await Task.Delay(1100); }
        finally { release.Set(); }
        // This barrier follows all already queued timer work. Five old callbacks would
        // execute back-to-back after the simulated busy UI; the player should retain one.
        var reads = await MainThread.InvokeOnMainThreadAsync(() => test.Audio.Current!.PositionReads - readingsBefore);
        Check(reads <= 2, $"A busy UI accumulated {reads} native progress reads instead of coalescing them.");
    }

    public static async Task SwitchAsync()
    {
        await using var test = await Fixture.CreateAsync();
        await test.Player.PlayFromCollectionAsync(null, test.Songs[0]);
        var oldNative = test.Audio.Current!;
        await test.Player.SelectCollectionAsync(test.First.Id);
        Check(oldNative.Disposed && !oldNative.IsPlaying, "The old collection kept playing.");
        test.CheckFirstCollection();
        for (var i = 0; i < 12; i++)
        {
            await test.Player.PlayNext(); test.CheckFirstCollection();
            await test.Player.PlayPrevious(); test.CheckFirstCollection();
            await test.Player.HandleTrackEnded(); test.CheckFirstCollection();
        }
        var current = test.Player.CurrentSong;
        await test.Player.PlaySong(test.Songs[0]);
        Check(test.Player.CurrentSong == current, "A stale queue row played a song from another collection.");
        // A different Song instance for the same file must still be found in the active queue.
        await test.Player.PlaySong(new Song { FilePath = test.Songs[3].FilePath });
        Check(test.Player.CurrentSong?.FilePath == test.Songs[3].FilePath, "Queue membership used object identity instead of the saved file.");
        await test.Player.PlayPrevious();
        Check(test.Player.CurrentSong?.FilePath == test.Songs[1].FilePath, "Previous did not use the active collection order.");
        await test.Player.SelectCollectionAsync(null);
        Check(test.Player.Playlist.Count == test.Songs.Count, "All downloads did not restore the full queue.");
        Check(!test.Audio.UsedOffUiThread, "Native playback was updated off the UI thread.");
    }

    public static async Task RefreshAsync()
    {
        await using var test = await Fixture.CreateAsync();
        await test.Player.PlayFromCollectionAsync(test.First.Id, test.Songs[1]);
        test.Player.Seek(27);
        var native = test.Audio.Current;
        await test.Library.CreateCollectionAsync("Unrelated", new[] { test.Songs[0].FilePath });
        await test.Player.InitializeAsync(); // Home can initialize again without taking queue ownership.
        test.CheckFirstCollection();
        Check(test.Audio.Current == native && test.Player.CurrentPosition == 27, "A library refresh restarted collection playback.");
        var added = new Song { Title = "Downloaded later", FilePath = Path.Combine(test.Files.Root, "later.m4a"), ThumbnailDataUrl = ArtworkRegression.DataUrl };
        await File.WriteAllTextAsync(added.FilePath, "audio");
        await MainThread.InvokeOnMainThreadAsync(() => test.Library.AddSongAsync(added));
        test.CheckFirstCollection();
        await test.Library.AddSongsToCollectionAsync(test.First.Id, new[] { added.FilePath });
        Check(test.Player.Playlist.Count == 3 && test.Player.Playlist.Contains(added), "Adding a song did not update the active queue.");
        await test.Library.RemoveSongFromCollectionAsync(test.First.Id, test.Songs[1].FilePath);
        Check(test.Player.CurrentSong?.FilePath != test.Songs[1].FilePath && test.Player.IsPlaying && File.Exists(test.Songs[1].FilePath), "Removing the current song did not continue inside the collection.");
        await MainThread.InvokeOnMainThreadAsync(() => test.Library.DeleteSongAsync(test.Library.Songs.Single(s => s.FilePath == test.Songs[3].FilePath)));
        Check(test.Player.Playlist.All(s => s.FilePath != test.Songs[3].FilePath), "Deleting a song left it in the play queue.");
        await test.Library.RemoveSongFromCollectionAsync(test.First.Id, added.FilePath);
        Check(test.Player.Playlist.Count == 0 && test.Player.CurrentSong is null && !test.Player.IsPlaying && test.Audio.Current!.Disposed, "An empty collection kept an old song playing.");
        await test.Player.PlayNext();
        await test.Player.PlayPrevious();
        await test.Player.HandleTrackEnded();
        Check(test.Player.CurrentSong is null, "An empty collection fell back to all downloads.");
    }

    public static async Task RestoreAsync()
    {
        await using var test = await Fixture.CreateAsync();
        await test.Player.PlayFromCollectionAsync(test.First.Id, test.Songs[3]);
        test.Player.Seek(41);
        await MainThread.InvokeOnMainThreadAsync(test.Player.Dispose);
        using var restored = new PlayerService(test.Audio, new Notification(), test.Library);
        await restored.InitializeAsync();
        Check(restored.ActiveCollectionId == test.First.Id && restored.Playlist.Count == 2 && restored.CurrentSong?.FilePath == test.Songs[3].FilePath, "Restarting restored the wrong collection queue.");
        Check(!restored.IsPlaying && restored.CurrentPosition == 41, "Startup lost the saved position or started audio automatically.");
        await restored.TogglePlayPause();
        Check(restored.IsPlaying && test.Audio.Current!.CurrentPosition == 41, "Resume did not restore the matching song position.");
        await restored.PlayFromCollectionAsync(null, test.Songs[0]);
        Check(restored.CurrentPosition == 0, "A new song reused another song's saved position.");
        await MainThread.InvokeOnMainThreadAsync(restored.Dispose);
        Preferences.Set("PlaybackCollectionId", test.First.Id);
        Preferences.Set("LastSongPath", test.Songs[0].FilePath);
        Preferences.Set("LastSongPosition", 89.0);
        using var stale = new PlayerService(test.Audio, new Notification(), test.Library);
        await stale.InitializeAsync();
        Check(stale.CurrentSong is null && stale.Playlist.Count == 2, "A stale preference restored a song outside the saved collection.");
        await stale.SelectCollectionAsync(test.First.Id);
        Check(stale.CurrentSong?.FilePath == test.Songs[1].FilePath && !stale.IsPlaying, "Selecting a collection while paused did not select its own first song.");
        await MainThread.InvokeOnMainThreadAsync(stale.Dispose);
    }

    public static async Task DelayedDurationAsync()
    {
        await using var test = await Fixture.CreateAsync();
        test.Audio.NextDuration = 0;
        await test.Player.PlayFromCollectionAsync(test.First.Id, test.Songs[3]);
        var durationReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        test.Player.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(PlayerService.Duration) && test.Player.Duration == 180) durationReady.TrySetResult();
        };
        await MainThread.InvokeOnMainThreadAsync(() => { test.Audio.Current!.Duration = 180; });
        await durationReady.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await MainThread.InvokeOnMainThreadAsync(() => test.Player.Seek(41));
        Check(test.Audio.Current!.CurrentPosition == 41 && test.Player.CurrentPosition == 41, "Once the duration is available, seeking should use the full track range.");

        await MainThread.InvokeOnMainThreadAsync(test.Player.Dispose);
        using var restored = new PlayerService(test.Audio, new Notification(), test.Library);
        await restored.InitializeAsync();
        test.Audio.NextDuration = 0;
        await restored.TogglePlayPause();
        var openingPlayer = test.Audio.Current!;
        await restored.TogglePlayPause();
        Check(restored.CurrentPosition == 41 && Preferences.Get("LastSongPosition", 0.0) == 41,
            "Pausing before the decoder finished opening erased the saved position.");
        await restored.TogglePlayPause();
        await MainThread.InvokeOnMainThreadAsync(() => { openingPlayer.Duration = 180; });
        await openingPlayer.Seeked.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var position = await MainThread.InvokeOnMainThreadAsync(() => openingPlayer.CurrentPosition);
        Check(restored.IsPlaying && restored.Duration == 180 && position == 41 && Preferences.Get("LastSongPosition", 0.0) == 41,
            "Playback did not resume at the saved position when the decoder became seekable.");
        await MainThread.InvokeOnMainThreadAsync(restored.Dispose);
    }

    public static async Task ShuffleAsync()
    {
        await using var test = await Fixture.CreateAsync();
        await test.Player.PlayFromCollectionAsync(test.First.Id, shuffle: true);
        Check(test.Player.IsShuffle && test.Player.IsPlaying, "Collection shuffle did not start playback.");
        for (var i = 0; i < 30; i++)
        {
            var previous = test.Player.CurrentSong?.FilePath;
            await test.Player.PlayNext();
            test.CheckFirstCollection();
            Check(test.Player.CurrentSong?.FilePath != previous, "Shuffle immediately repeated the same song despite other available songs.");
            await test.Player.PlayPrevious(); test.CheckFirstCollection();
        }
        test.Player.IsRepeat = true;
        var repeated = test.Player.CurrentSong?.FilePath;
        await test.Player.HandleTrackEnded();
        Check(test.Player.CurrentSong?.FilePath == repeated && test.Player.CurrentPosition == 0, "Repeat escaped the active collection or resumed at the old position.");
        var empty = await test.Library.CreateCollectionAsync("Empty", Array.Empty<string>());
        await test.Player.PlayFromCollectionAsync(empty.Id, shuffle: true);
        Check(test.Player.CurrentSong is null && !test.Player.IsPlaying, "Shuffling an empty collection retained audio from another collection.");
        await test.Player.PlayFromCollectionAsync(null, shuffle: true);
        Check(test.Player.Playlist.Count == test.Songs.Count && test.Player.CurrentSong is not null, "Home shuffle failed to select all downloads.");
    }

    public static async Task ShuffleCyclesAsync()
    {
        await using var test = await Fixture.CreateAsync();
        var player = test.Player;
        await player.PlayFromCollectionAsync(null, test.Songs[0]);
        await player.ToggleShuffle();

        for (var pass = 0; pass < 8; pass++)
        {
            var played = new HashSet<string> { player.CurrentSong!.FilePath };
            for (var i = 1; i < player.Playlist.Count; i++)
            {
                if (i == 2) await player.HandleTrackEnded();
                else if (i == 3) await player.HandleMediaActionAsync(MediaPlaybackActions.Next);
                else await player.PlayNext();
                Check(played.Add(player.CurrentSong!.FilePath), "Shuffle repeated a song before reaching every track in the queue.");
            }
            Check(played.SetEquals(test.Songs.Select(song => song.FilePath)), "Shuffle missed a track in its pass through the queue.");
            var last = player.CurrentSong!.FilePath;
            await player.PlayNext();
            Check(player.CurrentSong?.FilePath != last, "Starting a fresh shuffle pass immediately repeated the last track.");
        }
    }

    public static async Task ShuffleQueueEditAsync()
    {
        await using var test = await Fixture.CreateAsync();
        var player = test.Player;
        await player.PlayFromCollectionAsync(test.First.Id, test.Songs[1], shuffle: true);
        await player.PlayNext();
        Check(player.CurrentSong?.FilePath == test.Songs[3].FilePath, "Shuffle skipped the only unplayed song.");

        var added = new[] { test.Songs[0].FilePath, test.Songs[2].FilePath };
        await test.Library.AddSongsToCollectionAsync(test.First.Id, added);
        await test.Library.CreateCollectionAsync("Unrelated", new[] { test.Songs[4].FilePath });
        await player.PlayNext();
        var afterEdit = player.CurrentSong!.FilePath;
        Check(added.Contains(afterEdit), "Editing the library reset shuffle progress for the active collection.");

        await test.Library.RemoveSongFromCollectionAsync(test.First.Id, afterEdit);
        Check(player.IsPlaying && player.CurrentSong?.FilePath == added.Single(path => path != afterEdit),
            "Removing the current song caused shuffle to repeat a track before playing the remaining song.");
    }

    public static async Task NativeFailureAsync()
    {
        await using var test = await Fixture.CreateAsync();
        await test.Player.PlayFromCollectionAsync(null, test.Songs[0]);
        var previous = test.Audio.Current!;
        test.Audio.FailNext = true;
        await test.Player.SelectCollectionAsync(test.First.Id);
        test.CheckFirstCollection();
        Check(previous.Disposed && !previous.IsPlaying && !test.Player.IsPlaying && test.Player.Duration == 0, "A native playback failure kept the old collection playing or displayed its duration.");
        await test.Player.PlayNext();
        test.CheckFirstCollection();
        Check(test.Player.IsPlaying, "Playback could not recover inside the selected collection.");
    }

    public static async Task NotificationControlsAsync()
    {
        await using var test = await Fixture.CreateAsync();
        await test.Player.PlayFromCollectionAsync(test.First.Id, test.Songs[1]);
        test.Player.Seek(23);
        var native = test.Audio.Current;
        await test.Player.HandleMediaActionAsync(MediaPlaybackActions.Pause);
        await test.Player.HandleMediaActionAsync(MediaPlaybackActions.Pause);
        Check(!test.Player.IsPlaying && !test.Notifications.IsPlaying && test.Notifications.HasTrack, "Pausing from the notification removed the track or a repeated pause resumed audio.");
        await test.Player.HandleMediaActionAsync(MediaPlaybackActions.Play);
        await test.Player.HandleMediaActionAsync(MediaPlaybackActions.Play);
        Check(test.Player.IsPlaying && test.Notifications.IsPlaying && test.Audio.Current == native && test.Player.CurrentPosition == 23, "Play commands toggled or restarted the paused song.");
        for (var i = 0; i < 8; i++)
        {
            await test.Player.HandleMediaActionAsync(MediaPlaybackActions.Next);
            test.CheckFirstCollection();
            Check(test.Notifications.Title == test.Player.CurrentSong?.Title, "The notification title did not follow Next.");
            await test.Player.HandleMediaActionAsync(MediaPlaybackActions.Previous);
            test.CheckFirstCollection();
        }
        await test.Player.HandleMediaActionAsync(MediaPlaybackActions.Toggle);
        Check(!test.Player.IsPlaying, "The media play/pause command was ignored.");
        await test.Player.SelectCollectionAsync(null);
        var song = test.Player.CurrentSong;
        await test.Player.HandleMediaActionAsync("unrecognized");
        await test.Player.HandleMediaActionAsync(null);
        Check(test.Player.CurrentSong == song && !test.Player.IsPlaying, "An unknown command changed playback.");
        await test.Player.HandleMediaActionAsync(MediaPlaybackActions.Next);
        Check(test.Player.ActiveCollectionId is null && test.Player.Playlist.Count == 5 && test.Player.CurrentSong?.FilePath == test.Songs[2].FilePath, "Notification Next used the previous collection after switching to All downloads.");
        await test.Player.HandleMediaActionAsync(MediaPlaybackActions.Pause);
        var other = await test.Library.CreateCollectionAsync("Other songs", new[] { test.Songs[0].FilePath, test.Songs[4].FilePath });
        await test.Player.SelectCollectionAsync(other.Id);
        Check(!test.Player.IsPlaying && test.Notifications.Title == test.Player.CurrentSong?.Title && test.Notifications.HasTrack, "Switching collections while paused left the old notification title.");
        await test.Player.HandleMediaActionAsync(MediaPlaybackActions.Play);
        await test.Player.HandleMediaActionAsync(MediaPlaybackActions.Previous);
        Check(test.Player.ActiveCollectionId == other.Id && test.Player.CurrentSong?.FilePath == test.Songs[4].FilePath, "Previous ignored the latest collection.");
        var empty = await test.Library.CreateCollectionAsync("No tracks", Array.Empty<string>());
        await test.Player.SelectCollectionAsync(empty.Id);
        Check(!test.Notifications.HasTrack && test.Notifications.Clears > 0, "An empty collection left stale notification controls.");
        foreach (var action in new[] { MediaPlaybackActions.Play, MediaPlaybackActions.Pause, MediaPlaybackActions.Next, MediaPlaybackActions.Previous })
            await test.Player.HandleMediaActionAsync(action);
        Check(test.Player.CurrentSong is null && !test.Player.IsPlaying && !test.Notifications.HasTrack, "A notification command escaped an empty collection.");
    }

    public static async Task NotificationRestoreAsync()
    {
        await using var test = await Fixture.CreateAsync();
        await test.Player.PlayFromCollectionAsync(test.First.Id, test.Songs[3]);
        test.Player.Seek(42);
        await MainThread.InvokeOnMainThreadAsync(test.Player.Dispose);
        var notifications = new Notification();
        using var restored = new PlayerService(test.Audio, notifications, test.Library);
        // The notification receiver can arrive without opening Home or initializing a page.
        await restored.HandleMediaActionAsync(MediaPlaybackActions.Play);
        Check(restored.ActiveCollectionId == test.First.Id && restored.Playlist.Count == 2 && restored.CurrentSong?.FilePath == test.Songs[3].FilePath && restored.CurrentPosition == 42, "Notification resume lost the saved collection or position.");
        Check(notifications.Title == restored.CurrentSong?.Title && notifications.IsPlaying, "Resumed playback was not reflected in the notification.");
        await restored.HandleMediaActionAsync(MediaPlaybackActions.Next);
        Check(restored.CurrentSong?.FilePath == test.Songs[1].FilePath, "Notification Next escaped the restored collection.");
        await MainThread.InvokeOnMainThreadAsync(restored.Dispose);
        Check(!notifications.HasTrack, "Disposing playback left a notification active.");
    }

    public static async Task BatchDeletionAsync()
    {
        await using var test = await Fixture.CreateAsync();
        await test.Player.PlayFromCollectionAsync(test.First.Id, test.Songs[1]);
        test.Player.Seek(32);
        var native = test.Audio.Current!;
        await test.Library.DeleteCollectionsAsync(new[] { test.First.Id }, false);
        Check(test.Player.ActiveCollectionId is null && test.Player.Playlist.Count == 5 &&
            test.Player.CurrentSong?.FilePath == test.Songs[1].FilePath && test.Player.CurrentPosition == 32 && test.Audio.Current == native && test.Player.IsPlaying,
            "Deleting only the active collection interrupted a retained song or kept a deleted queue.");
        var erase = await test.Library.CreateCollectionAsync("Erase", new[] { test.Songs[1].FilePath, test.Songs[3].FilePath });
        await test.Player.PlayFromCollectionAsync(erase.Id, test.Songs[1]);
        native = test.Audio.Current!;
        await test.Library.DeleteCollectionsAsync(new[] { erase.Id }, true);
        Check(native.Disposed && test.Player.ActiveCollectionId is null && test.Player.Playlist.Count == 3 && test.Player.IsPlaying &&
            test.Player.CurrentSong?.FilePath != test.Songs[1].FilePath && !File.Exists(test.Songs[1].FilePath),
            "Deleting the playing download retained deleted audio or failed to continue with surviving songs.");
        await test.Library.DeleteSongsAsync(test.Library.Songs.ToArray());
        Check(test.Player.Playlist.Count == 0 && test.Player.CurrentSong is null && !test.Player.IsPlaying && !test.Notifications.HasTrack,
            "Deleting all songs left playback or its notification active.");
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    public static async Task AudioInterruptionsAsync()
    {
        var focus = new PlaybackFocus { Available = false };
        await using var test = await Fixture.CreateAsync(focus);
        var player = test.Player;
        await player.PlayFromCollectionAsync(null, test.Songs[0]);
        Check(!player.IsPlaying && !test.Audio.Current!.IsPlaying && !test.Notifications.IsPlaying,
            "Playback started even though Android denied audio focus.");

        focus.Available = true;
        await player.HandleMediaActionAsync(MediaPlaybackActions.Play);
        await MainThread.InvokeOnMainThreadAsync(() => player.Seek(21));
        var native = test.Audio.Current!;
        Check(player.IsPlaying && focus.Held && native.IsPlaying, "Resume did not acquire audio focus.");

        await focus.InterruptAsync(PlaybackInterruption.Duck);
        Check(player.IsPlaying && native.Volume < 1 && native.Volume > 0, "A ducking event did not lower only the playback volume.");
        await focus.InterruptAsync(PlaybackInterruption.RestoreVolume);
        Check(player.IsPlaying && native.Volume == 1, "Regaining focus did not restore the volume.");

        await focus.InterruptAsync(PlaybackInterruption.FocusLost);
        Check(!player.IsPlaying && !native.IsPlaying && !focus.Held && !test.Notifications.IsPlaying &&
            player.CurrentPosition == 21, "A call or focus interruption failed to pause and preserve the song position.");
        await focus.InterruptAsync(PlaybackInterruption.RestoreVolume);
        Check(!player.IsPlaying, "A late audio focus event resumed interrupted music.");

        await player.HandleMediaActionAsync(MediaPlaybackActions.Play);
        Check(player.IsPlaying && native.CurrentPosition == 21, "Explicit playback did not resume at the saved position.");
        await focus.InterruptAsync(PlaybackInterruption.Duck);
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            native.Seek(0); // The native clock can reset as the OS changes outputs.
            await focus.InterruptAsync(PlaybackInterruption.OutputDisconnected);
        });
        Check(!player.IsPlaying && !native.IsPlaying && !focus.Held && !test.Notifications.IsPlaying &&
            player.CurrentPosition == 21 && Preferences.Get("LastSongPosition", 0.0) == 21,
            "Disconnecting the audio output failed to pause or lost the most recent position.");
        await player.HandleMediaActionAsync(MediaPlaybackActions.Play);
        Check(player.IsPlaying && native.Volume == 1 && native.CurrentPosition == 21,
            "Explicit resume after disconnect did not restore the position and volume.");
        await player.HandleMediaActionAsync(MediaPlaybackActions.Pause);
        Check(!focus.Held, "A manual pause retained audio focus.");
    }

    private sealed class PlaybackFocus : IPlaybackFocus
    {
        public bool Available { get; set; }
        public bool Held { get; private set; }
        public event Action<PlaybackInterruption>? Interrupted;
        public bool TryAcquire() => Held = Available;
        public void Release() => Held = false;
        public Task InterruptAsync(PlaybackInterruption interruption) =>
            MainThread.InvokeOnMainThreadAsync(() => Interrupted?.Invoke(interruption));
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public DownloadCase Files { get; } = new();
        public List<Song> Songs { get; } = new();
        public LibraryService Library { get; private set; } = default!;
        public PlayerService Player { get; private set; } = default!;
        public MusicCollection First { get; private set; } = default!;
        public AudioManager Audio { get; } = new();
        public Notification Notifications { get; } = new();
        private readonly HttpClient _http = new(new Handler());
        public static async Task<Fixture> CreateAsync(IPlaybackFocus? playbackFocus = null)
        {
            var test = new Fixture();
            Preferences.Clear();
            FileSystem.AppDataDirectory = test.Files.Root;
            for (var i = 0; i < 5; i++)
            {
                var song = new Song { Title = $"Song {i}", FilePath = Path.Combine(test.Files.Root, $"song{i}.m4a"), ThumbnailDataUrl = ArtworkRegression.DataUrl };
                await File.WriteAllTextAsync(song.FilePath, "audio");
                test.Songs.Add(song);
            }
            await File.WriteAllTextAsync(Path.Combine(test.Files.Root, "songs_cache.json"), JsonSerializer.Serialize(test.Songs));
            test.Library = new LibraryService(new CoverArtService(test._http, NullLogger<CoverArtService>.Instance));
            await test.Library.LoadLibraryAsync();
            await test.Library.RefreshArtworkAsync();
            test.First = await test.Library.CreateCollectionAsync("Two favorites", new[] { test.Songs[1].FilePath, test.Songs[3].FilePath });
            test.Player = new PlayerService(test.Audio, test.Notifications, test.Library, playbackFocus: playbackFocus);
            await test.Player.InitializeAsync();
            return test;
        }
        public void CheckFirstCollection()
        {
            var expected = new[] { Songs[1].FilePath, Songs[3].FilePath };
            Check(Player.ActiveCollectionId == First.Id && Player.Playlist.Select(s => s.FilePath).SequenceEqual(expected), "The active queue leaked songs from All downloads.");
            Check(Player.CurrentSong is not null && expected.Contains(Player.CurrentSong.FilePath), "Playback escaped the collection.");
        }
        public async ValueTask DisposeAsync()
        {
            await MainThread.InvokeOnMainThreadAsync(Player.Dispose);
            _http.Dispose();
            Files.Dispose();
        }
    }
    private sealed class AudioManager : IAudioManager
    {
        public NativePlayer? Current { get; private set; }
        public bool UsedOffUiThread { get; private set; }
        public bool FailNext { get; set; }
        public double NextDuration { get; set; } = 180;
        public IAudioPlayer CreatePlayer(Stream stream)
        {
            UsedOffUiThread |= !MainThread.IsMainThread;
            if (FailNext) { FailNext = false; throw new InvalidOperationException("Simulated native decoder failure"); }
            var player = new NativePlayer { Duration = NextDuration };
            NextDuration = 180;
            return Current = player;
        }
    }
    private sealed class NativePlayer : IAudioPlayer
    {
        public event EventHandler? PlaybackEnded { add { } remove { } }
        public double Duration { get; set; } = 180;
        public bool CanSeek => Duration > 0;
        public TaskCompletionSource Seeked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private double _position;
        public int PositionReads { get; private set; }
        public double CurrentPosition { get { PositionReads++; return _position; } private set => _position = value; }
        public bool IsPlaying { get; private set; }
        public double Volume { get; set; } = 1;
        public bool Disposed { get; private set; }
        public void Play() => IsPlaying = true;
        public void Pause() => IsPlaying = false;
        public void Stop() => IsPlaying = false;
        public void Seek(double position)
        {
            if (!CanSeek) return;
            CurrentPosition = position;
            Seeked.TrySetResult();
        }
        public void Dispose() { Disposed = true; IsPlaying = false; }
    }
    private sealed class Notification : IMediaNotificationService
    {
        public string Title { get; private set; } = "";
        public bool HasTrack { get; private set; }
        public bool IsPlaying { get; private set; }
        public int Clears { get; private set; }
        public void UpdateMetadata(string title, string author, string thumbnailUrl, double durationSeconds) { Title = title; HasTrack = true; }
        public void UpdatePlaybackStatus(bool isPlaying, double positionSeconds) => IsPlaying = isPlaying;
        public void Clear() { HasTrack = IsPlaying = false; Title = ""; Clears++; }
    }
    private sealed class Handler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
