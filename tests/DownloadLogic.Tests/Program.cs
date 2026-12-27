using System.Net;
using MusicPlayer.Services;

var tests = new (string Name, Func<Task> Run)[]
{
    ("Device music sync is explicit, groups distinct folders, preserves manual downloads, and keeps originals", LocalMusicRegression.SyncAndMembershipAsync),
    ("Denied, revoked, cancelled, overlapping, and failed device syncs preserve the catalog", LocalMusicRegression.AccessAndRollbackAsync),
    ("Device URI playback supports controls and handles revoked access without prompting", LocalMusicRegression.PlaybackAsync),
    ("Local audio schema migration preserves version-one downloads and collection membership", LocalMusicRegression.SchemaUpgradeAsync),
    ("Synced lyrics parse timestamps, offsets, repeats, gaps, and seeks", LyricsRegression.TimingAsync),
    ("Playback progress coalesces timer work while the UI is busy", PlaybackRegression.ProgressBacklogAsync),
    ("YouTube lyrics matching keeps Burmese marks and rejects uncertain recordings", LyricsRegression.MatchingAsync),
    ("LRCLIB requests encode Myanmar text and respect Retry-After and cancellation", LyricsRegression.ProviderAsync),
    ("Native Android canceled requests and stream failures cannot escape lyrics error handling", LyricsRegression.NativeCancellationAsync),
    ("Lyrics choices, spelling aliases, and video-specific timing persist offline", LyricsRegression.PersistenceAsync),
    ("Lyrics use description credits, retain uncertain candidates, and remember manual choices", LyricsRegression.ResolutionAsync),
    ("Storage optimization retains the highest-bitrate supported original audio", AudioStorageRegression.HighestQualityAsync),
    ("Compact metadata preserves every encoded AAC audio byte", AudioStorageRegression.MetadataPreservesAudioAsync),
    ("Embedded artwork is bounded without modifying the audio payload", AudioStorageRegression.ArtworkOverheadAsync),
    ("Metadata failures preserve the original downloaded audio", AudioStorageRegression.MetadataFailureAsync),
    ("Typing searches only the latest query and manual submit skips the delay", MusicPlayer.Components.Pages.Search.Search.DebounceRegressionAsync),
    ("Clearing search cancels pending and active requests", MusicPlayer.Components.Pages.Search.Search.ClearRegressionAsync),
    ("Shared collection codes resolve offline for guests and stop resolving after deletion", MusicPlayer.Components.Pages.Search.Search.SharedCollectionCodeRegressionAsync),
    ("Search pagination cannot publish stale results or dispose a moving iterator", MusicPlayer.Components.Pages.Search.Search.PaginationRegressionAsync),
    ("Leaving search cancels pending typing and active requests", MusicPlayer.Components.Pages.Search.Search.DisposalRegressionAsync),
    ("Playlist share links are recognized in the existing search box", MusicPlayer.Components.Pages.Search.Search.PlaylistLinkRegressionAsync),
    ("Playlist preview loads continuation pages and supports selection", MusicPlayer.Components.Pages.Search.Search.PlaylistPreviewRegressionAsync),
    ("Clearing or leaving search cancels playlist loading", MusicPlayer.Components.Pages.Search.Search.PlaylistCancellationRegressionAsync),
    ("Invalid, private, and empty playlists are handled without keyword search", MusicPlayer.Components.Pages.Search.Search.PlaylistErrorsRegressionAsync),
    ("Playlist imports reuse saved audio and apply selected collection destinations", MusicPlayer.Components.Pages.Search.Search.PlaylistImportRegressionAsync),
    ("Playlist batches merge queued destinations and download in playlist order", MusicPlayer.Components.Pages.Search.Search.PlaylistBatchQueueRegressionAsync),
    ("Missing author/channel metadata and hidden entries do not block playlist import", MusicPlayer.Components.Pages.Search.Search.PlaylistMissingMetadataRegressionAsync),
    ("YouTube Mix links load a finite, labelled snapshot with or without missing metadata", MusicPlayer.Components.Pages.Search.Search.PlaylistMixRegressionAsync),
    ("Fallback playlist reads can be cancelled and parsing errors do not imply privacy", MusicPlayer.Components.Pages.Search.Search.PlaylistFallbackCancellationRegressionAsync),
    ("Home caches For You for five minutes and keeps Weekly Picks fixed until Myanmar Monday", DiscoveryRegression.RunAsync),
    ("Update checks compare published versions for the installed platform", AppUpdateRegression.VersionsAsync),
    ("A missing release feed stays quiet and update checks run once per session", AppUpdateRegression.UnavailableAsync),
    ("The popup checks the backend anonymously and falls back when the route is missing", AppUpdateRegression.BackendAsync),
    ("Release upgrades preserve SQLite songs, audio, covers, and collections", DatabaseRegression.ReleaseUpgradeAsync),
    ("Legacy migration repairs restored audio paths and collection membership", DatabaseRegression.LegacyRelocationAsync),
    ("Restored SQLite libraries repair paths and recover interrupted deletions", DatabaseRegression.DatabaseRelocationAsync),
    ("Short deletion staging also recovers after a backup relocates the library", DatabaseRegression.ShortDeletionRelocationAsync),
    ("Conflicting restored paths roll back without losing audio or records", DatabaseRegression.RelocationRollbackAsync),
    ("Older apps refuse newer schemas without resetting saved data", DatabaseRegression.NewerSchemaAsync),
    ("SQLite migration preserves source IDs, collections, covers, and legacy recovery copies", DatabaseRegression.MigrationAsync),
    ("Existing legacy cover files migrate without network access", DatabaseRegression.ExistingCoverMigrationAsync),
    ("Interrupted migrations roll back and can be retried", DatabaseRegression.RollbackMigrationAsync),
    ("Failed or interrupted deletions preserve audio and collection membership", DatabaseRegression.WriteRollbackAsync),
    ("Blocked SQLite writes leave the UI responsive and publish only after commit", DatabaseRegression.UiThreadAsync),
    ("Artwork repairs do not replace the playback queue", DatabaseRegression.ArtworkDoesNotReplaceQueueAsync),
    ("Offline cover serving exposes only managed images", DatabaseRegression.CoverServingAsync),
    ("100, 500, and 1000-song catalogs load without retaining image payloads", DatabaseRegression.LargeLibrariesAsync),
    ("Successful audio is published only after tagging", SuccessfulDownload),
    ("Failed tagging preserves the original audio", FailedTagging),
    ("Interrupted transfer restarts without partial bytes", InterruptedTransfer),
    ("Failed stream resolution is retried", FailedResolution),
    ("Exhausted retries leave no audio or temporary files", ExhaustedRetries),
    ("Access denial is reported without retry", () => PermanentFailure(new HttpRequestException("Forbidden", null, HttpStatusCode.Forbidden))),
    ("Rate limiting is reported without retry", () => PermanentFailure(new HttpRequestException("Too many requests", null, HttpStatusCode.TooManyRequests))),
    ("Unavailable content keeps its original reason", () => PermanentFailure(new InvalidOperationException("Video is private"))),
    ("Disk failures are not retried", () => PermanentFailure(new IOException("Disk full"))),
    ("Cancellation is not retried", () => PermanentFailure(new TaskCanceledException("Cancelled"))),
    ("Empty audio is rejected", EmptyDownload),
    ("An existing song cannot be overwritten", ExistingDestination),
    ("Concurrent saves use independent temporary files", ConcurrentDownloads),
    ("HTTP timeouts can recover", HttpTimeout),
    ("Network work leaves the UI thread while queue updates stay on it", DownloadThreadingRegression.RunAsync),
    ("Download views put the current transfer first, keep FIFO order, and move completion to Saved", DownloadPresentationRegression.OrderingAsync),
    ("Fast downloads coalesce progress while the UI is busy without losing completion", DownloadPresentationRegression.ProgressBacklogAsync),
    ("Individual and playlist downloads reuse SQLite video IDs after completion, history clearing, and restart", DownloadControlRegression.SavedVideoReuseAsync),
    ("Shared downloads queue before metadata and distinguish saved tracks from queued tracks", DownloadControlRegression.SharedTracksQueueBeforeMetadataAsync),
    ("Retrying an older failure reuses audio saved by a later download", DownloadControlRegression.RetrySavedVideoAsync),
    ("Pause preserves bytes and resume seeks forward without losing collections", DownloadControlRegression.PauseResumeAsync),
    ("Long Unicode download titles keep full metadata with short unique names and remain deletable", DownloadControlRegression.LongTitlesAsync),
    ("Cancelling queued or active downloads discards bytes before rapid retry", DownloadControlRegression.CancelAndRapidRetryAsync),
    ("Rapid pause/resume of the whole queue preserves order and paused entries", DownloadControlRegression.WholeQueueAsync),
    ("Cancel interrupts stream resolution and retry backoff immediately", DownloadControlRegression.CancelPreparingAndBackoffAsync),
    ("A changed audio stream restarts safely instead of appending incompatible bytes", DownloadControlRegression.ChangedStreamAsync),
    ("Download notifications reflect progress and safely dispatch pause/resume/cancel", DownloadControlRegression.NotificationActionsAsync),
    ("YoutubeExplode resumes the saved byte range and startup removes only owned partial files", DownloadControlRegression.YoutubeRangeResumeAsync),
    ("Rejected video/WebM formats cannot block the highest-quality M4A audio or its resume", AudioAccessRegression.UnusedFormatsAsync),
    ("Cipher failures recover with the highest available direct M4A from YouTube", AudioAccessRegression.CipherFallbackAsync),
    ("Actual YouTube access denials identify the phase without retries or exposing signed URLs", AudioAccessRegression.RealDenialAsync),
    ("Audio resolution preserves unavailable responses and cancellation", AudioAccessRegression.UnavailableAndCancellationAsync),
    ("Artwork falls back after a missing high-resolution image", ArtworkRegression.FallbackAsync),
    ("Many thumbnail variants cannot crowd out standard fallbacks", ArtworkRegression.ManyVariantsAsync),
    ("Artwork is accepted despite an incorrect HTTP content type", ArtworkRegression.ContentTypeAsync),
    ("HTML responses cannot become cover artwork", ArtworkRegression.InvalidImageAsync),
    ("Oversized artwork is rejected", ArtworkRegression.OversizedAsync),
    ("Artwork persists separately from audio tags", ArtworkRegression.CacheAsync),
    ("Older cached tracks recover artwork from their video IDs", ArtworkRegression.RepairAsync),
    ("Collections keep existing songs and persist selected tracks", CollectionRegression.PersistenceAsync),
    ("Downloads and collection edits preserve default and shared membership", CollectionRegression.MembershipAsync),
    ("Invalid names and failed saves do not publish collections", CollectionRegression.ValidationAsync),
    ("Damaged collection data leaves downloads usable and is preserved", CollectionRegression.CorruptFileAsync),
    ("Batch song deletion deduplicates identities, preserves unselected files, and survives restart", BatchDeletionRegression.SongsAsync),
    ("Existing long filenames delete without exceeding the component limit", BatchDeletionRegression.LongFilenamesAsync),
    ("Long-name deletion rolls back and recovers after an interrupted batch", BatchDeletionRegression.LongFilenameRecoveryAsync),
    ("Deleting collections only preserves all downloads and shared memberships", BatchDeletionRegression.CollectionsOnlyAsync),
    ("Deleting collections with songs removes their union and repairs other collections", BatchDeletionRegression.CollectionsAndSongsAsync),
    ("Failed batch deletion rolls back every song, collection, membership, and staged audio file", BatchDeletionRegression.RollbackAsync),
    ("Removing selected collection members is atomic and keeps downloaded audio", BatchDeletionRegression.MembershipsAsync),
    ("Deletion respects confirmation snapshots and blocked writes leave the UI responsive", BatchDeletionRegression.SnapshotAndUiAsync),
    ("Deleting active collections and all songs reconciles playback and notifications", PlaybackRegression.BatchDeletionAsync),
    ("Switching collections restricts current, next, previous and track-end playback", PlaybackRegression.SwitchAsync),
    ("Library refreshes preserve collection playback and membership edits update it", PlaybackRegression.RefreshAsync),
    ("Restarting restores the collection and only its matching song position", PlaybackRegression.RestoreAsync),
    ("Playback updates duration and restores seeking when the decoder opens asynchronously", PlaybackRegression.DelayedDurationAsync),
    ("Legacy download durations backfill and failed favorite writes recover", PlaybackRegression.ListeningRecoveryAsync),
    ("Add to queue plays manual additions in order before the source resumes, including after restart", PlaybackRegression.AddToQueueOrderAsync),
    ("Edited queue occurrences, history, modes and pause position survive restart", PlaybackRegression.EditableSessionAsync),
    ("Favorites, ten seconds of listening, duration and per-view sorting persist in SQLite", PlaybackRegression.ListeningLibraryAsync),
    ("Shuffled queue, selected rows, history and media commands share one order", PlaybackRegression.UpcomingHistoryAsync),
    ("Native completion obeys all repeat modes and ignores stale events", PlaybackRegression.EndOfQueueAsync),
    ("Seek failures keep position and recover through system media controls", PlaybackRegression.SeekFailureAsync),
    ("Collection shuffle and repeat stay inside the selected queue", PlaybackRegression.ShuffleAsync),
    ("Shuffle skips and track ends visit every song before repeating", PlaybackRegression.ShuffleCyclesAsync),
    ("Shuffle keeps its progress when the active queue is edited", PlaybackRegression.ShuffleQueueEditAsync),
    ("A native decoder failure cannot retain playback from the previous collection", PlaybackRegression.NativeFailureAsync),
    ("Notification actions use the active collection and keep metadata and pause state in sync", PlaybackRegression.NotificationControlsAsync),
    ("Notification resume restores the saved collection without opening a page", PlaybackRegression.NotificationRestoreAsync),
    ("Playback pauses for audio focus loss and headphone removal and restores volume after ducking", PlaybackRegression.AudioInterruptionsAsync)
};

var failed = 0;
foreach (var test in tests)
{
    try
    {
        await test.Run();
        Console.WriteLine($"PASS: {test.Name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine($"FAIL: {test.Name}: {ex}");
    }
}
Console.WriteLine($"{tests.Length - failed}/{tests.Length} regression checks passed.");
return failed == 0 ? 0 : 1;

static async Task SuccessfulDownload()
{
    using var test = new DownloadCase();
    string? transferPath = null;
    await test.Save(async path =>
    {
        transferPath = path;
        Check(!File.Exists(test.Destination), "Audio was published before transfer completed.");
        Check(Path.GetExtension(path) == ".m4a", "Staging must retain the container extension.");
        await File.WriteAllTextAsync(path, "audio");
    }, async path =>
    {
        Check(path != transferPath, "Tags must be written to a separate copy.");
        Check(!File.Exists(test.Destination), "Audio was published before tagging completed.");
        await File.WriteAllTextAsync(path, "tagged audio");
    });
    Check(await File.ReadAllTextAsync(test.Destination) == "tagged audio", "Missing tagged audio.");
    test.AssertClean();
}

static async Task FailedTagging()
{
    using var test = new DownloadCase();
    await test.Save(path => File.WriteAllTextAsync(path, "original audio"), async path =>
    {
        await File.WriteAllTextAsync(path, "damaged tags");
        throw new IOException("Tag writer failed halfway through.");
    });
    Check(await File.ReadAllTextAsync(test.Destination) == "original audio", "A tag failure damaged the downloaded audio.");
    Check(test.MetadataErrors.Count == 1 && test.Retries.Count == 0, "Tag failure should not retry the download.");
    test.AssertClean();
}

static async Task InterruptedTransfer()
{
    using var test = new DownloadCase();
    var attempts = 0;
    await test.Save(async path =>
    {
        Check(!File.Exists(path), "A previous attempt's bytes were left behind.");
        if (++attempts == 1)
        {
            await File.WriteAllTextAsync(path, "partial");
            throw new HttpRequestException("Server temporarily unavailable", null, HttpStatusCode.ServiceUnavailable);
        }
        await File.WriteAllTextAsync(path, "complete audio");
    });
    Check(attempts == 2 && test.Retries.SequenceEqual(new[] { TimeSpan.FromSeconds(2) }), "Unexpected retry count or delay.");
    Check(await File.ReadAllTextAsync(test.Destination) == "complete audio", "Partial data leaked into the result.");
    test.AssertClean();
}

static async Task FailedResolution()
{
    using var test = new DownloadCase();
    var resolutions = 0;
    await test.Save(path => ++resolutions == 1
        ? Task.FromException(new HttpRequestException("Connection lost while getting streams"))
        : File.WriteAllTextAsync(path, "audio from fresh stream"));
    Check(resolutions == 2 && File.Exists(test.Destination), "Stream resolution was not repeated.");
    test.AssertClean();
}

static async Task ExhaustedRetries()
{
    using var test = new DownloadCase();
    var attempts = 0;
    var error = await Capture(() => test.Save(async path =>
    {
        attempts++;
        await File.WriteAllTextAsync(path, "partial");
        throw new HttpRequestException("Connection reset");
    }));
    Check(error is HttpRequestException && attempts == 3, "Expected three attempts and the original failure.");
    Check(test.Retries.SequenceEqual(new[] { TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4) }), "Expected bounded exponential backoff.");
    Check(!File.Exists(test.Destination), "Failed audio entered the library directory.");
    test.AssertClean();
}

static async Task PermanentFailure(Exception failure)
{
    using var test = new DownloadCase();
    var attempts = 0;
    var error = await Capture(() => test.Save(async path =>
    {
        attempts++;
        await File.WriteAllTextAsync(path, "partial");
        throw failure;
    }));
    Check(ReferenceEquals(error, failure), "The original error was replaced or mislabelled.");
    Check(attempts == 1 && test.Retries.Count == 0, "A permanent failure was retried.");
    Check(!File.Exists(test.Destination), "A failed download was published.");
    test.AssertClean();
}

static async Task EmptyDownload()
{
    using var test = new DownloadCase();
    var error = await Capture(() => test.Save(path => File.WriteAllBytesAsync(path, [])));
    Check(error is InvalidDataException && !File.Exists(test.Destination), "Empty audio was accepted.");
    Check(test.Retries.Count == 0, "Empty output should not be retried as a network error.");
    test.AssertClean();
}

static async Task ExistingDestination()
{
    using var test = new DownloadCase();
    await File.WriteAllTextAsync(test.Destination, "existing song");
    var error = await Capture(() => test.Save(path => File.WriteAllTextAsync(path, "new song")));
    Check(error is IOException, "Expected an explicit destination conflict.");
    Check(await File.ReadAllTextAsync(test.Destination) == "existing song", "An existing song was overwritten.");
    test.AssertClean();
}

static async Task ConcurrentDownloads()
{
    using var test = new DownloadCase();
    var paths = new HashSet<string>();
    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    async Task Transfer(string path)
    {
        Check(paths.Add(path), "Two downloads share a staging file.");
        if (paths.Count == 2)
            ready.SetResult();
        await ready.Task;
        await File.WriteAllTextAsync(path, "audio");
    }
    await Task.WhenAll(test.Save(Transfer), test.Save(Transfer, destination: Path.Combine(test.Root, "other.m4a")));
    Check(paths.Count == 2 && File.Exists(test.Destination), "Concurrent downloads did not finish independently.");
    test.AssertClean();
}

static async Task HttpTimeout()
{
    using var test = new DownloadCase();
    var attempts = 0;
    await test.Save(path => ++attempts == 1
        ? Task.FromException(new TaskCanceledException("HTTP timeout", new TimeoutException()))
        : File.WriteAllTextAsync(path, "audio"));
    Check(attempts == 2 && File.Exists(test.Destination), "An HTTP timeout did not recover.");
    test.AssertClean();
}

static async Task<Exception?> Capture(Func<Task> action)
{
    try { await action(); return null; }
    catch (Exception ex) { return ex; }
}

static void Check(bool condition, string message)
{
    if (!condition)
        throw new Exception(message);
}

sealed class DownloadCase : IDisposable
{
    private readonly string _basePath = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "NarHtaungDownloadTests"));
    public string Root { get; }
    public string Destination => Path.Combine(Root, "song.m4a");
    public List<TimeSpan> Retries { get; } = new();
    public List<Exception> MetadataErrors { get; } = new();
    private readonly List<Exception> _cleanupErrors = new();

    public DownloadCase()
    {
        Root = Path.GetFullPath(Path.Combine(_basePath, Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(Root);
    }

    public Task Save(Func<string, Task> transfer, Func<string, Task>? metadata = null, string? destination = null) =>
        DownloadFile.SaveAsync(destination ?? Destination, transfer, metadata ?? (_ => Task.CompletedTask),
            (_, _, _) => { }, MetadataErrors.Add, _cleanupErrors.Add,
            wait => { Retries.Add(wait); return Task.CompletedTask; });

    public void AssertClean()
    {
        if (_cleanupErrors.Count != 0 || Directory.EnumerateFiles(Path.Combine(Root, ".downloads")).Any())
            throw new Exception("Temporary audio files were not cleaned up.");
    }

    public void Dispose()
    {
        // Delete only this run's resolved, dedicated test directory.
        if (!Path.GetFullPath(Root).StartsWith(_basePath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Refusing to clean a path outside the test directory.");
        Directory.Delete(Root, recursive: true);
    }
}
