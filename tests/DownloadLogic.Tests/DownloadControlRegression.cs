using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using MusicPlayer.Models;
using MusicPlayer.Services;
using YoutubeExplode;
using YoutubeExplode.Common;
using YoutubeExplode.Search;
using YoutubeExplode.Videos;
using YoutubeExplode.Videos.Streams;

internal static class DownloadControlRegression
{
    private const string First = "jNQXAC9IVRw", Second = "aqz-KE-bpKQ", Third = "dQw4w9WgXcQ";
    private static byte[] Audio => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures/audio-source.m4a"));

    public static async Task SavedVideoReuseAsync()
    {
        var bytes = Audio;
        var opened = new ConcurrentQueue<string>();
        await using var test = new ControlCase((id, token) =>
        {
            opened.Enqueue(id);
            return Task.FromResult(new DownloadSource(new MemoryStream(bytes), bytes.Length, id));
        });
        Check(await test.Service.EnqueueAsync(Video(First)) == 1, "A new video was not queued.");
        await test.WaitSettledAsync();
        var original = test.Library.Songs.Single();
        var originalBytes = await File.ReadAllBytesAsync(original.FilePath);
        var collection = await test.Library.CreateCollectionAsync("Reused songs", Array.Empty<string>());
        var renamed = new VideoSearchResult(First, "A changed title", Video(First).Author, null, Array.Empty<Thumbnail>());
        var added = await Task.WhenAll(Enumerable.Range(0, 5)
            .Select(_ => test.Service.EnqueueAsync(renamed, new[] { collection.Id })));
        Check(added.All(count => count == 0) && test.Service.Downloads.Count == 1 && opened.Count == 1 &&
            test.Library.Songs.Single().Id == original.Id && test.Library.GetCollectionSongs(collection.Id).Single().Id == original.Id,
            "Repeated individual requests created work or failed to reuse the existing collection member.");

        await MainThread.InvokeOnMainThreadAsync(test.Service.ClearHistory);
        using var http = new HttpClient(new NotFoundHandler());
        using var youtube = new YoutubeClient(http);
        var covers = new CoverArtService(http, NullLogger<CoverArtService>.Instance);
        var restored = new LibraryService(covers);
        var service = new DownloadService(youtube, restored, NullLogger<DownloadService>.Instance, covers,
            new RecordingNotifications(), (_, _) => throw new Exception("Saved audio must not open a source."));
        Check(restored.Songs.Count == 0, "The restart test did not begin with an unloaded library.");
        Check(await service.EnqueueAsync(renamed, new[] { collection.Id }) == 0 && service.Downloads.Count == 0 &&
            restored.Songs.Single().Id == original.Id, "Individual download did not check persisted SQLite IDs after restart.");
        Check(await service.EnqueueManyAsync(new[] { renamed, renamed }, new[] { collection.Id }) == 0,
            "A playlist re-downloaded a persisted video ID.");
        await restored.RefreshArtworkAsync();

        // Titles do not identify a song: two new video IDs with the same title must both download.
        var second = new VideoSearchResult(Second, original.Title, renamed.Author, null, Array.Empty<Thumbnail>());
        var third = new VideoSearchResult(Third, original.Title, renamed.Author, null, Array.Empty<Thumbnail>());
        var queued = await test.Service.EnqueueManyAsync(new[] { renamed, second, second, third, renamed }, new[] { collection.Id });
        await test.WaitSettledAsync();
        Check(queued == 2 && opened.SequenceEqual(new[] { First, Second, Third }) && test.Library.Songs.Count == 3 &&
            test.Library.GetCollectionSongs(collection.Id).Count() == 3,
            "A mixed playlist duplicated a saved/repeated video or skipped a different ID with the same title.");
        Check(await test.Service.EnqueueManyAsync(new[] { renamed, second, third }) == 0,
            "Repeating a completed playlist queued duplicate audio.");
        var catalog = await new LibraryDatabase(test.Root).LoadAsync();
        var unchangedBytes = await File.ReadAllBytesAsync(original.FilePath);
        Check(catalog.Songs.Count == 3 && catalog.Songs.Select(s => s.VideoId).Distinct().Count() == 3 &&
            Directory.EnumerateFiles(test.Root, "*.m4a").Count() == 3 &&
            originalBytes.SequenceEqual(unchangedBytes),
            "Reusing video IDs created duplicate SQLite rows/files or changed existing audio.");
    }

    public static async Task SharedTracksQueueBeforeMetadataAsync()
    {
        var bytes = Audio;
        var metadata = new SharedVideoHandler();
        var opened = new ConcurrentQueue<string>();
        await using var test = new ControlCase((id, token) =>
        {
            opened.Enqueue(id);
            return Task.FromResult(new DownloadSource(new MemoryStream(bytes), bytes.Length, id));
        }, handler: metadata);
        await test.Service.EnqueueAsync(Video(First));
        await test.WaitSettledAsync();
        var target = await test.Library.CreateCollectionAsync("Shared songs", []);
        IReadOnlyDictionary<string, IVideo> known = new Dictionary<string, IVideo> { [Third] = Video(Third) };
        var ids = new[] { First, Second, Second, Third };
        var reported = new ConcurrentQueue<(string VideoId, bool Saved)>();
        Task RecordSavedTrack(string id)
        {
            reported.Enqueue((id, test.Library.Songs.Any(song => song.VideoId == id)));
            return Task.CompletedTask;
        }

        try
        {
            var added = await test.Service.EnqueueSharedAsync(ids, known, [target.Id], RecordSavedTrack).WaitAsync(TimeSpan.FromSeconds(5));
            Check(added == new DownloadEnqueueResult(2, 1, 0), "Shared tracks waited for metadata or miscounted existing audio.");
            await metadata.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var repeated = await test.Service.EnqueueSharedAsync(ids, known, onFirstSaved: RecordSavedTrack).WaitAsync(TimeSpan.FromSeconds(5));
            Check(repeated == new DownloadEnqueueResult(0, 1, 2) && opened.SequenceEqual(new[] { First }),
                "A repeated share duplicated a queued item or began the next transfer before details arrived.");
            Check(test.Library.GetCollectionSongs(target.Id).Single().VideoId == First,
                "Already downloaded audio was skipped when applying the shared collection destination.");
            Check(reported.IsEmpty, "Queueing tracks or reusing downloaded audio reported a download.");
        }
        finally { metadata.Release.TrySetResult(); }

        await test.WaitSettledAsync();
        Check(opened.SequenceEqual(new[] { First, Second, Third }) &&
            test.Library.Songs.Single(song => song.VideoId == Second).Title == "Resolved shared song" &&
            test.Library.GetCollectionSongs(target.Id).Count() == 3,
            "The queue lost track order, resolved metadata, or collection membership.");
        var saved = await test.Service.EnqueueSharedAsync(ids, new Dictionary<string, IVideo>(), onFirstSaved: RecordSavedTrack);
        Check(saved == new DownloadEnqueueResult(0, 3, 0) && metadata.WatchRequests.SequenceEqual(new[] { Second }),
            "A fully downloaded share fetched track details again or reported queued songs as saved.");
        Check(reported.SequenceEqual(new[] { (Second, true) }),
            "A shared collection should report once, after the first new song has been persisted.");
    }

    public static async Task RetrySavedVideoAsync()
    {
        var bytes = Audio;
        var attempts = 0;
        await using var test = new ControlCase((id, token) => ++attempts == 1
            ? throw new InvalidOperationException("Simulated unavailable video")
            : Task.FromResult(new DownloadSource(new MemoryStream(bytes), bytes.Length, id)));
        await test.Service.EnqueueAsync(Video(First));
        await test.WaitSettledAsync();
        var failed = test.Service.Downloads.Single();
        Check(failed.Status == DownloadStatus.Failed, "The stale retry test did not start with a failed download.");
        await test.Service.EnqueueAsync(Video(First));
        await test.WaitSettledAsync();
        var saved = test.Library.Songs.Single();
        var collection = await test.Library.CreateCollectionAsync("Retry destination", Array.Empty<string>());
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            failed.CollectionIds = new[] { collection.Id };
            test.Service.Retry(failed);
        });
        await test.WaitSettledAsync();
        Check(failed.Status == DownloadStatus.Completed && failed.Progress == 100 && attempts == 2 &&
            test.Library.Songs.Single().Id == saved.Id && Directory.EnumerateFiles(test.Root, "*.m4a").Count() == 1 &&
            test.Library.GetCollectionSongs(collection.Id).Single().Id == saved.Id,
            "Retrying an old failure downloaded a second file or lost its collection destination.");
    }

    public static async Task LongTitlesAsync()
    {
        var bytes = Audio;
        var title = string.Concat(Enumerable.Repeat("မြန်မာသီချင်း 🎵 / : ? ", 120)).TrimEnd();
        await using var test = new ControlCase((id, token) => Task.FromResult(
            new DownloadSource(new MemoryStream(bytes), bytes.Length, id)));
        var collection = await test.Library.CreateCollectionAsync("Long titles", Array.Empty<string>());
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            foreach (var id in new[] { First, Second, Third })
                await test.Service.EnqueueAsync(new VideoSearchResult(id, title,
                    new Author("UC_x5XG1OV2P6uZZ5FSM9Ttw", "Artist"), null, Array.Empty<Thumbnail>()), new[] { collection.Id });
        });
        await test.WaitSettledAsync();
        Check(test.Service.Downloads.All(d => d.Status == DownloadStatus.Completed) && test.Library.Songs.Count == 3,
            "Long Unicode titles could not be downloaded.");
        Check(test.Library.Songs.Select(s => s.FilePath).Distinct().Count() == 3,
            "Matching titles collided on disk.");
        foreach (var song in test.Library.Songs)
        {
            var name = Path.GetFileName(song.FilePath);
            Check(name.Length <= 60 && name.All(char.IsAscii) && Path.GetExtension(name) == ".m4a",
                "Download storage names grew with the displayed title or lost their container extension.");
            using var tagged = TagLib.File.Create(song.FilePath);
            Check(song.Title == title, "Short storage names truncated the library title.");
            Check(tagged.Tag.Title == title,
                $"The complete title was not embedded (expected {title.Length} characters, got {tagged.Tag.Title?.Length ?? 0}).");
            Check(tagged.Properties.AudioBitrate > 0, "The downloaded audio was changed or could not be decoded.");
            var inferred = new Song { FilePath = song.FilePath };
            await ArtworkFiles.PrepareLegacyAsync(test.Root, inferred);
            Check(inferred.VideoId == song.VideoId, "Short names lost the video ID used when rebuilding a library.");
        }
        Check(test.Library.GetCollectionSongs(collection.Id).Count() == 3, "Short names broke collection membership.");
        await test.Library.DeleteSongsAsync(test.Library.Songs.ToArray());
        Check(test.Library.Songs.Count == 0 && !Directory.EnumerateFiles(test.Root, "*.m4a").Any(),
            "Downloads with long titles could not be deleted.");
    }

    public static async Task PauseResumeAsync()
    {
        var bytes = Audio;
        var gate = new GatedStream(bytes);
        var opens = new ConcurrentQueue<long>();
        var attempts = 0;
        await using var test = new ControlCase((id, token) =>
        {
            Stream input = ++attempts == 1 ? gate : new SeekingStream(bytes, opens.Enqueue);
            return Task.FromResult(new DownloadSource(input, bytes.Length, id));
        });
        var night = await test.Library.CreateCollectionAsync("Night", Array.Empty<string>());
        var morning = await test.Library.CreateCollectionAsync("Morning", Array.Empty<string>());
        await MainThread.InvokeOnMainThreadAsync(async () => { await test.Service.EnqueueAsync(Video(First), new[] { night.Id }); });
        await gate.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var item = test.Service.Downloads.Single();
        await EventuallyAsync(() => item.Progress > 0);
        await test.Service.HandleNotificationActionAsync(DownloadActions.Pause, item.Id);
        await gate.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            test.Service.ClearHistory();
            await test.Service.EnqueueAsync(Video(First), new[] { morning.Id });
            Check(item.Status == DownloadStatus.Paused && item.Progress > 0 && test.Service.Downloads.Count == 1,
                "Pausing, clearing finished, or reimporting lost the partial transfer or duplicated it.");
            Check(test.Notifications.States.Last() is { Status: DownloadStatus.Paused, IsRunning: false },
                "The notification did not reflect the paused song.");
        });
        Check(Directory.EnumerateFiles(Path.Combine(test.Root, ".downloads")).Any(), "Pausing deleted the partial audio.");
        await test.Service.HandleNotificationActionAsync(DownloadActions.Resume, item.Id);
        await test.WaitSettledAsync();
        Check(item.Status == DownloadStatus.Completed && opens.Single() >= GatedStream.ChunkSize && attempts == 2,
            "Resume restarted the file instead of seeking to the saved byte offset.");
        Check(test.Library.Songs.Count == 1 && test.Library.GetCollectionSongs(night.Id).Count() == 1 &&
            test.Library.GetCollectionSongs(morning.Id).Count() == 1, "Resume lost the track or its collection destinations.");
        using var tagged = TagLib.File.Create(test.Library.Songs.Single().FilePath);
        Check(tagged.Tag.Title == "Track " + First && tagged.Properties.AudioBitrate > 0,
            "The resumed audio was not published and tagged correctly.");
        Check(test.Notifications.States.Any(s => s?.Status == DownloadStatus.Saving) && test.Notifications.States.Last() is null,
            "The notification did not advance through saving and clear after completion.");
    }

    public static async Task CancelAndRapidRetryAsync()
    {
        var bytes = Audio;
        var gate = new GatedStream(bytes);
        var opens = new ConcurrentQueue<long>();
        var attempts = 0;
        await using var test = new ControlCase((id, token) =>
        {
            Stream input = ++attempts == 1 ? gate : new SeekingStream(bytes, opens.Enqueue);
            return Task.FromResult(new DownloadSource(input, bytes.Length, id));
        });
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            await test.Service.EnqueueAsync(Video(First));
            await test.Service.EnqueueAsync(Video(Second));
            await test.Service.EnqueueAsync(Video(Third));
        });
        await gate.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var first = test.Service.Downloads.Single(d => d.VideoId == First);
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            test.Service.Cancel(test.Service.Downloads.Single(d => d.VideoId == Second));
            test.Service.Pause(test.Service.Downloads.Single(d => d.VideoId == Third));
            test.Service.Cancel(first);
            test.Service.Retry(first); // Retry before the previous stream's cancellation finishes.
        });
        await EventuallyAsync(() => first.Status == DownloadStatus.Completed);
        await MainThread.InvokeOnMainThreadAsync(() => test.Service.CancelAll());
        await test.WaitSettledAsync();
        Check(attempts == 2 && opens.Single() == 0 && test.Library.Songs.Single().VideoId == First,
            "Cancel/retry reused discarded bytes, downloaded a cancelled queued song, or published duplicate audio.");
        Check(test.Service.Downloads.Count(d => d.Status == DownloadStatus.Cancelled) == 2,
            "Cancelling waiting or paused entries did not leave the correct terminal status.");
    }

    public static async Task WholeQueueAsync()
    {
        var bytes = Audio;
        var gate = new GatedStream(bytes);
        var opened = new ConcurrentQueue<string>();
        await using var test = new ControlCase((id, token) =>
        {
            opened.Enqueue(id);
            return Task.FromResult(new DownloadSource(opened.Count == 1 ? gate : new MemoryStream(bytes), bytes.Length, id));
        });
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            await test.Service.EnqueueAsync(Video(First));
            await test.Service.EnqueueAsync(Video(Second));
            await test.Service.EnqueueAsync(Video(Third));
        });
        await gate.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            test.Service.PauseAll();
            test.Service.ResumeAll();
            test.Service.PauseAll();
        });
        await gate.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            Check(test.Service.Downloads.All(d => d.CanResume) && opened.Count == 1,
                "Rapid whole-queue controls started an overlapping transfer or lost a paused entry.");
            test.Service.ClearHistory();
            Check(test.Service.Downloads.Count == 3, "Clear finished deleted paused downloads.");
            test.Service.ResumeAll();
        });
        await test.WaitSettledAsync();
        Check(opened.SequenceEqual(new[] { First, First, Second, Third }) && test.Library.Songs.Count == 3,
            "Resuming the queue changed its order or duplicated a download.");
    }

    public static async Task CancelPreparingAndBackoffAsync()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (var test = new ControlCase(async (id, token) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            throw new Exception("Unreachable");
        }))
        {
            await MainThread.InvokeOnMainThreadAsync(async () => { await test.Service.EnqueueAsync(Video(First)); });
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await test.Service.HandleNotificationActionAsync(DownloadActions.Cancel, test.Service.Downloads.Single().Id);
            await test.WaitSettledAsync();
            Check(test.Service.Downloads.Single().Status == DownloadStatus.Cancelled && test.Library.Songs.Count == 0,
                "Cancelling during stream resolution became a failure or saved audio.");
        }
        var attempts = 0;
        await using (var test = new ControlCase((id, token) =>
        {
            attempts++;
            throw new HttpRequestException("Offline");
        }))
        {
            await MainThread.InvokeOnMainThreadAsync(async () => { await test.Service.EnqueueAsync(Video(First)); });
            await EventuallyAsync(() => test.Service.Downloads.Single().ErrorMessage.Contains("Retrying"));
            var watch = Stopwatch.StartNew();
            await MainThread.InvokeOnMainThreadAsync(() => test.Service.CancelAll());
            await test.WaitSettledAsync();
            Check(watch.Elapsed < TimeSpan.FromSeconds(1) && attempts == 1,
                "Cancellation waited for the retry delay or started another attempt.");
        }
    }

    public static async Task ChangedStreamAsync()
    {
        using var files = new DownloadCase();
        var transfer = new ResumableDownload(files.Root);
        var original = Enumerable.Repeat((byte)1, 2048).ToArray();
        var replacement = Enumerable.Repeat((byte)2, 2048).ToArray();
        await using var gate = new GatedStream(original);
        using var cancellation = new CancellationTokenSource();
        var copying = transfer.CopyAsync(new DownloadSource(gate, original.Length, "first-format"), new InlineProgress(), cancellation.Token);
        await gate.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        try { await copying; throw new Exception("A cancelled copy completed."); }
        catch (OperationCanceledException) { }
        await using var next = new SeekingStream(replacement, offset => Check(offset == 0, "A different stream appended to incompatible partial bytes."));
        await transfer.CopyAsync(new DownloadSource(next, replacement.Length, "different-format"), new InlineProgress(), CancellationToken.None);
        Check((await File.ReadAllBytesAsync(transfer.Path)).SequenceEqual(replacement), "Resuming a changed stream corrupted the file.");
        await transfer.DeleteAsync();
        files.AssertClean();
    }

    public static async Task NotificationActionsAsync()
    {
        var bytes = Audio;
        var gate = new GatedStream(bytes);
        var count = 0;
        var notifications = new RecordingNotifications { Permission = false };
        await using var test = new ControlCase((id, token) => Task.FromResult(new DownloadSource(
            ++count == 1 ? gate : new MemoryStream(bytes), bytes.Length, id)), notifications);
        await MainThread.InvokeOnMainThreadAsync(async () => { await test.Service.EnqueueAsync(Video(First)); });
        await gate.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var item = test.Service.Downloads.Single();
        await EventuallyAsync(() => item.Progress > 0);
        await test.Service.HandleNotificationActionAsync(DownloadActions.Cancel, "stale-notification-id");
        await test.Service.HandleNotificationActionAsync("not-a-download-action", item.Id);
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            Check(item.Status == DownloadStatus.Downloading && test.Service.NotificationWarning.Contains("Allow notifications"),
                "A stale action affected the current song or denied permission blocked downloading.");
            var state = DownloadNotificationState.From(test.Service.Downloads)!;
            Check(state.ItemId == item.Id && state.Title == item.Title && state.Author == item.Author &&
                state.Progress > 0 && state.PendingCount == 1 && state.IsRunning,
                "Download notification metadata did not match the current transfer.");
        });
        notifications.OnUpdate = state =>
        {
            if (state?.Status == DownloadStatus.Saving) test.Service.Cancel(item); // Saving is an atomic commit.
        };
        await test.Service.HandleNotificationActionAsync(DownloadActions.Pause, item.Id);
        await test.Service.HandleNotificationActionAsync(DownloadActions.Resume, item.Id);
        await test.WaitSettledAsync();
        Check(item.Status == DownloadStatus.Completed && notifications.PermissionRequests == 1 && notifications.States.Last() is null,
            "Notification actions, permission handling, or the final save boundary failed.");
    }

    public static async Task YoutubeRangeResumeAsync()
    {
        var bytes = Audio;
        using var handler = new RangeHandler(bytes);
        using var http = new HttpClient(handler);
        using var youtube = new YoutubeClient(http);
        var info = new AudioOnlyStreamInfo("https://audio.test/stream?itag=140", Container.Mp4,
            new FileSize(bytes.Length), new Bitrate(128_000), "mp4a.40.2", null, true);
        string orphan = "", unrelated = "";
        await using var test = new ControlCase(async (id, token) => new DownloadSource(
            await youtube.Videos.Streams.GetAsync(info, token), bytes.Length, "itag140"), prepareFiles: root =>
        {
            var staging = Path.Combine(root, ".downloads");
            Directory.CreateDirectory(staging);
            orphan = Path.Combine(staging, $"{Guid.NewGuid():N}.partial.m4a");
            unrelated = Path.Combine(staging, "unrelated.txt");
            File.WriteAllText(orphan, "Abandoned bytes from a previous session");
            File.WriteAllText(unrelated, "Preserve unrelated files");
        });
        await MainThread.InvokeOnMainThreadAsync(async () => { await test.Service.EnqueueAsync(Video(First)); });
        await handler.Gate.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(!File.Exists(orphan) && File.Exists(unrelated), "Startup cleanup deleted unrelated files or retained an abandoned partial.");
        File.Delete(unrelated);
        var item = test.Service.Downloads.Single();
        await MainThread.InvokeOnMainThreadAsync(() => test.Service.Pause(item));
        await handler.Gate.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await MainThread.InvokeOnMainThreadAsync(() => test.Service.Resume(item));
        await test.WaitSettledAsync();
        Check(item.Status == DownloadStatus.Completed && handler.Offsets.Contains(GatedStream.ChunkSize),
            "The actual YoutubeExplode media stream did not request the saved byte range when resuming.");
    }

    private static VideoSearchResult Video(string id) => new(id, "Track " + id,
        new Author("UC_x5XG1OV2P6uZZ5FSM9Ttw", "Artist"), null, Array.Empty<Thumbnail>());
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task EventuallyAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!await MainThread.InvokeOnMainThreadAsync(condition)) await Task.Delay(10, timeout.Token);
    }
    private sealed class InlineProgress : IProgress<double> { public void Report(double value) { } }
    private sealed class SeekingStream(byte[] bytes, Action<long> seek) : MemoryStream(bytes)
    {
        public override long Seek(long offset, SeekOrigin origin) { seek(offset); return base.Seek(offset, origin); }
    }
    private sealed class GatedStream(byte[] bytes) : MemoryStream(bytes)
    {
        public const int ChunkSize = 512;
        public TaskCompletionSource Blocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token)
        {
            if (Position >= ChunkSize)
            {
                Blocked.TrySetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                finally { Stopped.TrySetResult(); }
            }
            return await base.ReadAsync(buffer, offset, Math.Min(ChunkSize, count), token);
        }
    }
    private sealed class RecordingNotifications : IDownloadNotificationService
    {
        public bool Permission { get; init; } = true;
        public int PermissionRequests { get; private set; }
        public List<DownloadNotificationState?> States { get; } = new();
        public Action<DownloadNotificationState?>? OnUpdate { get; set; }
        public Task<bool> EnsurePermissionAsync() { PermissionRequests++; return Task.FromResult(Permission); }
        public void Update(DownloadNotificationState? state)
        {
            Check(MainThread.IsMainThread, "A notification was updated outside the UI thread.");
            States.Add(state);
            OnUpdate?.Invoke(state);
        }
    }
    private sealed class ControlCase : IAsyncDisposable
    {
        private readonly DownloadCase _files = new();
        private readonly HttpClient _http;
        private readonly YoutubeClient _youtube;
        public string Root => _files.Root;
        public LibraryService Library { get; }
        public DownloadService Service { get; }
        public RecordingNotifications Notifications { get; }
        public ControlCase(Func<string, CancellationToken, Task<DownloadSource>> source, RecordingNotifications? notifications = null,
            Action<string>? prepareFiles = null, HttpMessageHandler? handler = null)
        {
            FileSystem.AppDataDirectory = Root;
            _http = new HttpClient(handler ?? new NotFoundHandler());
            _youtube = new YoutubeClient(_http);
            var covers = new CoverArtService(_http, NullLogger<CoverArtService>.Instance);
            Library = new LibraryService(covers);
            Notifications = notifications ?? new RecordingNotifications();
            prepareFiles?.Invoke(Root);
            Service = new DownloadService(_youtube, Library, NullLogger<DownloadService>.Instance, covers, Notifications, source);
        }
        public Task WaitSettledAsync() => EventuallyAsync(() => Service.Downloads.All(d => !d.IsPending) &&
            (!Directory.Exists(Path.Combine(Root, ".downloads")) || !Directory.EnumerateFiles(Path.Combine(Root, ".downloads")).Any()));
        public async ValueTask DisposeAsync()
        {
            await MainThread.InvokeOnMainThreadAsync(() => Service.CancelAll());
            await WaitSettledAsync();
            await Library.RefreshArtworkAsync();
            _youtube.Dispose();
            _http.Dispose();
            _files.Dispose();
        }
    }
    private sealed class SharedVideoHandler : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<string> WatchRequests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri?.AbsolutePath != "/watch") return new(HttpStatusCode.NotFound);
            var id = request.RequestUri.Query.TrimStart('?').Split('&').First(parameter => parameter.StartsWith("v="))[2..];
            WatchRequests.Enqueue(id);
            if (id != Second) return new(HttpStatusCode.NotFound);
            Started.TrySetResult();
            await Release.Task.WaitAsync(token);
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent($$$"""
                    <html><head>
                    <meta property="og:url" content="https://www.youtube.com/watch?v={{{Second}}}">
                    <meta itemprop="uploadDate" content="2024-05-01">
                    <script>var ytInitialPlayerResponse = {"playabilityStatus":{"status":"OK"},"videoDetails":{"videoId":"{{{Second}}}","title":"Resolved shared song","author":"Artist","channelId":"UC_x5XG1OV2P6uZZ5FSM9Ttw","lengthSeconds":"180"}};</script>
                    </head><body><div id="player"></div></body></html>
                    """)
            };
        }
    }

    private sealed class RangeHandler(byte[] bytes) : HttpMessageHandler
    {
        public GatedStream Gate { get; } = new(bytes);
        public ConcurrentQueue<long> Offsets { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var range = request.RequestUri!.Query.TrimStart('?').Split('&').Single(p => p.StartsWith("range="))[6..];
            var start = int.Parse(range.Split('-')[0]);
            Offsets.Enqueue(start);
            Stream content = Offsets.Count == 1 ? Gate : new MemoryStream(bytes[start..]);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(content) });
        }
    }
    private sealed class NotFoundHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
