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
        // Model an installation upgrading from preference-only playback.
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={test.Library.Database.DatabasePath};Pooling=False"))
        {
            db.Open();
            using var clear = db.CreateCommand();
            clear.CommandText = "DELETE FROM PlaybackSession";
            clear.ExecuteNonQuery();
        }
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
        Check(test.Audio.Current!.CanSeek && !test.Player.CanSeek, "Seeking was enabled before the decoder reported the track duration.");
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
        await test.Player.CycleRepeat();
        await test.Player.CycleRepeat();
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

        await player.CycleRepeat(); // Repeat All starts the next pass.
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
        Check(test.Player.ActiveCollectionId == other.Id && test.Player.CurrentSong?.FilePath == test.Songs[0].FilePath, "Previous with no history should restart the first track.");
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
        Check(restored.CurrentSong?.FilePath == test.Songs[3].FilePath, "Repeat Off wrapped at the end of the restored collection.");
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

    public static async Task UpcomingHistoryAsync()
    {
        await using var test = await Fixture.CreateAsync();
        var player = test.Player;
        await player.PlayFromCollectionAsync(null, shuffle: true);
        var first = player.CurrentSong!;
        var announced = player.Upcoming.ToArray();
        Check(announced.Length == 4 && announced.Select(e => e.Id).Distinct().Count() == 4,
            "The queue did not announce distinct upcoming occurrences.");

        // Selecting the third row must leave both skipped rows available.
        await player.PlayUpcoming(announced[2]);
        Check(player.CurrentSong!.Id == announced[2].Song.Id &&
            player.Upcoming.SequenceEqual(new[] { announced[0], announced[1], announced[3] }),
            "Selecting a shuffled row consumed an unplayed track.");
        await player.PlayUpcoming(announced[2]);
        Check(player.Upcoming.Count == 3, "A stale queue row advanced playback twice.");
        await player.HandleMediaActionAsync(MediaPlaybackActions.Next);
        await player.PlayPrevious();
        Check(player.CurrentSong!.Id == announced[2].Song.Id && player.Upcoming[0] == announced[0],
            "Previous lost the actual listening order.");
        await player.PlayPrevious();
        Check(player.CurrentSong!.Id == first.Id && player.Upcoming[0] == announced[2],
            "Walking back twice lost the forward path.");
        await player.PlayNext();
        await player.HandleTrackEnded();
        Check(player.CurrentSong!.Id == announced[0].Song.Id, "Media actions and the displayed order disagree.");
        var remaining = player.Upcoming.Select(e => e.Song.Id).ToHashSet();
        await player.ToggleShuffle();
        Check(player.Upcoming.Select(e => e.Song.Id).SequenceEqual(player.Playlist.Where(s => remaining.Contains(s.Id)).Select(s => s.Id)),
            "Turning off shuffle did not restore source order for remaining tracks.");
    }

    public static async Task EndOfQueueAsync()
    {
        await using var test = await Fixture.CreateAsync();
        var player = test.Player;
        await player.PlayFromCollectionAsync(test.First.Id);
        await player.CycleRepeat(); // All
        await player.CycleRepeat(); // One
        var first = player.CurrentSong!.Id;
        test.Audio.Current!.Finish();
        await MainThread.InvokeOnMainThreadAsync(() => { });
        Check(player.CurrentSong!.Id == first && player.IsPlaying, "Repeat One did not replay the current song.");
        await player.PlayNext();
        var last = test.Audio.Current!;
        Check(player.CurrentSong!.Id != first && player.Upcoming.Count == 0, "Manual Next did not bypass Repeat One.");
        await player.CycleRepeat(); // Off
        last.Finish();
        await MainThread.InvokeOnMainThreadAsync(() => { });
        Check(!player.IsPlaying && player.CurrentPosition == player.Duration && !test.Notifications.IsPlaying &&
            test.Notifications.HasTrack, "Repeat Off did not stop at the completed position with paused media controls.");
        await player.PlayNext();
        Check(!player.IsPlaying && test.Audio.Current == last, "Next unexpectedly wrapped at the boundary.");
        await player.HandleMediaActionAsync(MediaPlaybackActions.Play);
        Check(player.IsPlaying && player.CurrentPosition == 0 && test.Audio.Current != last,
            "Replay after completion did not start at zero.");

        var single = await test.Library.CreateCollectionAsync("Single", new[] { test.Songs[0].FilePath });
        await player.PlayFromCollectionAsync(single.Id);
        await player.CycleRepeat();
        var next = player.Upcoming.Single();
        test.Audio.Current!.Finish();
        await MainThread.InvokeOnMainThreadAsync(() => { });
        Check(player.CurrentSong!.Id == next.Song.Id && player.IsPlaying && player.Upcoming.Single().Id != next.Id,
            "Single-track Repeat All did not create a fresh pass.");
        var stale = test.Audio.Current!.CaptureEnd();
        await player.PlayFromCollectionAsync(null, shuffle: true);
        var current = player.CurrentSong;
        stale();
        await MainThread.InvokeOnMainThreadAsync(() => { });
        Check(player.CurrentSong == current, "An old native callback advanced a new source.");
    }

    public static async Task SeekFailureAsync()
    {
        await using var test = await Fixture.CreateAsync();
        var player = test.Player;
        await player.PlayFromCollectionAsync(test.First.Id);
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            player.Seek(-3);
            player.Seek(double.NaN);
            player.Seek(999);
            Check(player.CurrentPosition == player.Duration, "Seek was not clamped to duration.");
            player.Seek(19);
            test.Audio.Current!.FailSeek = true;
            player.Seek(55);
        });
        Check(!player.IsPlaying && player.CurrentPosition == 19 && player.PlaybackError.Length > 0 &&
            !player.CanSeek && !test.Notifications.IsPlaying, "Native seek failure advertised a bogus position or playing state.");
        await player.HandleMediaActionAsync(MediaPlaybackActions.Play);
        Check(player.IsPlaying && player.CurrentPosition == 19 && player.PlaybackError.Length == 0,
            "Media controls could not recover after seek failed.");
    }

    public static async Task AddToQueueOrderAsync()
    {
        await using var test = await Fixture.CreateAsync(songCount: 6);
        var tracks = test.Library.Songs.OrderBy(s => s.Title, StringComparer.Ordinal).ToArray();
        var source = await test.Library.CreateCollectionAsync("A through D", tracks.Take(4).Select(s => s.FilePath));
        await test.Player.PlayFromCollectionAsync(source.Id, tracks[0], order: new LibraryOrder(SongSort.Title, false));
        await test.Player.EnqueueAsync(tracks[4], next: false);
        Check(test.Player.CurrentSong == tracks[0] && test.Player.IsPlaying &&
            test.Player.Upcoming.Select(e => e.Song).SequenceEqual(new[] { tracks[4], tracks[1], tracks[2], tracks[3] }),
            "Adding E while A plays should put E before B, C and D.");

        await MainThread.InvokeOnMainThreadAsync(test.Player.Dispose);
        using var restored = new PlayerService(test.Audio, test.Notifications, test.Library);
        await restored.InitializeAsync();
        await restored.EnqueueAsync(tracks[5], next: false);
        Check(!restored.IsPlaying && restored.CurrentSong == tracks[0] &&
            restored.Upcoming.Select(e => e.Song).SequenceEqual(new[] { tracks[4], tracks[5], tracks[1], tracks[2], tracks[3] }),
            "Adding F after relaunch should keep E, F ahead of B, C and D.");
        await restored.HandleMediaActionAsync(MediaPlaybackActions.Next);
        Check(restored.IsPlaying && restored.CurrentSong == tracks[4], "Next should play E.");
        test.Audio.Current!.Finish();
        await MainThread.InvokeOnMainThreadAsync(() => { });
        Check(restored.CurrentSong == tracks[5], "The natural end of E should play F.");
        await restored.PlayNext();
        Check(restored.CurrentSong == tracks[1], "After F, playback should return to B.");
    }

    public static async Task EditableSessionAsync()
    {
        await using var test = await Fixture.CreateAsync();
        var player = test.Player;
        var song = test.Library.Songs.Single(s => s.FilePath == test.Songs[0].FilePath);
        await player.EnqueueAsync(song, next: false);
        Check(player.CurrentSong == song && !player.IsPlaying && player.Upcoming.Count == 0, "Enqueue into an empty player should select a paused track.");
        await player.PlayFromCollectionAsync(test.First.Id, shuffle: true);
        var original = player.Upcoming.Single();
        await player.CycleRepeat();
        await player.EnqueueAsync(song, next: true);
        var first = player.Upcoming[0];
        await player.EnqueueAsync(song, next: false);
        var last = player.Upcoming[1];
        Check(first.Song.Id == last.Song.Id && first.Id != last.Id, "Manual duplicate occurrences collided.");
        await player.MoveUpcoming(last.Id, first.Id);
        await player.RemoveUpcoming(first.Id);
        Check(player.Upcoming.SequenceEqual(new[] { last, original }), "Editing one occurrence disturbed another.");
        var starting = player.CurrentSong!.Id;
        await player.PlayNext();
        Check(player.CurrentSong!.Id == song.Id, "Play next escaped the edited order.");
        await test.Library.CreateCollectionAsync("Unrelated edit", Array.Empty<string>());
        Check(player.CurrentSong!.Id == song.Id, "A library change removed a manually queued track from another source.");
        await MainThread.InvokeOnMainThreadAsync(() => player.Seek(29));
        await player.HandleMediaActionAsync(MediaPlaybackActions.Pause);
        Check(test.First.SongPaths.Count == 2 && !test.First.SongPaths.Contains(song.FilePath), "Queue editing changed a collection.");
        using var restored = new PlayerService(test.Audio, test.Notifications, test.Library);
        await restored.InitializeAsync();
        Check(!restored.IsPlaying && restored.CurrentSong!.Id == song.Id && restored.CurrentPosition == 29 &&
            restored.Repeat == RepeatMode.All && restored.IsShuffle && restored.Upcoming.Single().Id == original.Id,
            "A cold player did not restore the precise session.");
        await restored.TogglePlayPause();
        Check(restored.IsPlaying && restored.CurrentPosition == 29, "An out-of-collection occurrence could not resume.");
        await restored.PlayPrevious();
        Check(restored.CurrentSong!.Id == starting && restored.Upcoming[0].Id == last.Id, "History lost its entry identities on disk.");
        await restored.ClearUpcoming();
        await restored.HandleTrackEnded();
        Check(!restored.IsPlaying && restored.Upcoming.Count == 0, "Clearing the queue allowed Repeat All to repopulate it.");
        using var again = new PlayerService(test.Audio, test.Notifications, test.Library);
        await again.InitializeAsync();
        Check(again.CurrentPosition == restored.Duration && again.Upcoming.Count == 0, "Restart lost a cleared queue or end state.");
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        public void Advance(double seconds) => _timestamp += TimeSpan.FromSeconds(seconds).Ticks;
    }

    public static async Task ListeningLibraryAsync()
    {
        var clock = new ManualClock();
        await using var test = await Fixture.CreateAsync(clock: clock);
        var library = test.Library;
        var player = test.Player;
        var song = library.Songs[0];
        await library.ToggleFavoriteAsync(song);
        await player.PlayFromCollectionAsync(ListeningLibrary.Favorites, song);
        Check(player.Playlist.Single().Id == song.Id && player.ActiveCollectionName == "Favorites", "Favorites was not a playable source.");
        await MainThread.InvokeOnMainThreadAsync(() => { clock.Advance(6); test.Audio.Current!.Seek(6); });
        await player.TogglePlayPause();
        clock.Advance(60);
        await player.TogglePlayPause();
        await MainThread.InvokeOnMainThreadAsync(() => { clock.Advance(10); player.Seek(80); });
        await player.TogglePlayPause();
        Check(song.LastPlayedAt == 0, "Pause, a seek or buffering counted as listening.");
        await player.TogglePlayPause();
        await MainThread.InvokeOnMainThreadAsync(() => { clock.Advance(4); test.Audio.Current!.Seek(84); });
        await player.TogglePlayPause();
        Check(library.GetCollectionSongs(ListeningLibrary.Recent).Single().Id == song.Id && song.DurationMs == 180000,
            "Ten seconds of listening or decoded duration did not reach the library.");
        var saved = await library.Database.LoadAsync();
        Check(saved.Songs.Single(s => s.Id == song.Id) is { LastPlayedAt: > 0, FavoriteAt: > 0, DurationMs: 180000 },
            "Listening metadata was lost after a database reload.");
        await library.ToggleFavoriteAsync(song);
        Check(player.CurrentSong is null && library.Songs.Contains(song) && File.Exists(song.FilePath), "Unfavoriting removed audio or retained an invalid queue.");
        foreach (var key in Enum.GetValues<SongSort>())
        foreach (var descending in new[] { false, true })
        {
            var sort = new LibraryOrder(key, descending);
            await library.SaveOrderAsync("home", sort);
            Check(await library.ReadOrderAsync("home") == sort, "Sort direction or key was not saved.");
            if (key is SongSort.Duration or SongSort.RecentlyPlayed)
                Check(sort.Apply(library.Songs).First() == song, "Unknown duration/history sorted before known values.");
        }
    }

    public static async Task ListeningRecoveryAsync()
    {
        await using var test = await Fixture.CreateAsync();
        var path = Path.Combine(test.Files.Root, "legacy-duration.m4a");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "audio-source.m4a"), path);
        var track = new Song { Title = "Existing local download", FilePath = path, ThumbnailDataUrl = ArtworkRegression.DataUrl };
        await test.Library.AddSongAsync(track);
        await test.Library.RefreshArtworkAsync();
        var catalog = await test.Library.Database.LoadAsync();
        Check(track.DurationMs > 0 && catalog.Songs.Single(s => s.Id == track.Id).DurationMs == track.DurationMs,
            "Tag-based duration backfill did not persist a playable legacy download.");

        using var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={test.Library.Database.DatabasePath};Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "CREATE TRIGGER reject_favorite BEFORE UPDATE OF FavoriteAt ON Songs BEGIN SELECT RAISE(ABORT,'write failed'); END;";
        command.ExecuteNonQuery();
        try
        {
            await test.Library.ToggleFavoriteAsync(track);
            throw new Exception("Expected a favorite write failure.");
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode == 19) { }
        Check(track.FavoriteAt == 0 && !test.Library.GetCollectionSongs(ListeningLibrary.Favorites).Any(),
            "A failed favorite update changed the library.");
        command.CommandText = "DROP TRIGGER reject_favorite;";
        command.ExecuteNonQuery();
        await test.Library.ToggleFavoriteAsync(track);
        var saved = await test.Library.Database.LoadAsync();
        Check(saved.Songs.Single(s => s.Id == track.Id).FavoriteAt > 0, "A favorite could not be saved after retry.");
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
        public static async Task<Fixture> CreateAsync(IPlaybackFocus? playbackFocus = null, TimeProvider? clock = null, int songCount = 5)
        {
            var test = new Fixture();
            Preferences.Clear();
            FileSystem.AppDataDirectory = test.Files.Root;
            for (var i = 0; i < songCount; i++)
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
            test.Player = new PlayerService(test.Audio, test.Notifications, test.Library, playbackFocus: playbackFocus, clock: clock);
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
            await Player.DisposeAsync();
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
        public event EventHandler? PlaybackEnded;
        public bool FailSeek { get; set; }
        public Action CaptureEnd()
        {
            var handler = PlaybackEnded;
            return () => handler?.Invoke(this, EventArgs.Empty);
        }
        public void Finish() { IsPlaying = false; PlaybackEnded?.Invoke(this, EventArgs.Empty); }
        public double Duration { get; set; } = 180;
        // A Windows decoder can advertise seeking while it is still opening.
        public bool CanSeek => true;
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
            if (FailSeek) throw new InvalidOperationException("Simulated seek failure");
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
