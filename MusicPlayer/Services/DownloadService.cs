using Microsoft.Extensions.Logging;
using MusicPlayer.Models;
using System.Collections.ObjectModel;
using System.Net;
using YoutubeExplode.Exceptions;
using YoutubeExplode.Videos;
using YoutubeExplode.Videos.Streams;

namespace MusicPlayer.Services
{
    public class DownloadService
    {
        private readonly YoutubeExplode.YoutubeClient _youtube;
        private readonly LibraryService _libraryService;
        private readonly ILogger<DownloadService> _logger;
        private readonly CoverArtService _coverArt;
        private readonly IDownloadNotificationService _notifications;
        private readonly Func<string, CancellationToken, Task<DownloadSource>> _openSource;
        private readonly string _downloadRoot;
        private readonly Task _startupCleanup;
        private readonly Dictionary<DownloadItem, ResumableDownload> _transfers = new();
        private DownloadRun? _activeRun;
        private DownloadNotificationState? _lastNotification;
        private long _lastNotificationTime;
        private bool _permissionRequested;
        private bool _isProcessing;

        public ObservableCollection<DownloadItem> Downloads { get; } = new();

        public int ActiveDownloadCount => Downloads.Count(IsActive);
        public string NotificationWarning { get; private set; } = string.Empty;

        public event Action? DownloadsChanged;

        public DownloadService(YoutubeExplode.YoutubeClient youtube,
            LibraryService libraryService, ILogger<DownloadService> logger, CoverArtService coverArt,
            IDownloadNotificationService? notifications = null)
            : this(youtube, libraryService, logger, coverArt, notifications, null) { }

        internal DownloadService(YoutubeExplode.YoutubeClient youtube,
            LibraryService libraryService, ILogger<DownloadService> logger, CoverArtService coverArt,
            IDownloadNotificationService? notifications,
            Func<string, CancellationToken, Task<DownloadSource>>? openSource)
        {
            _youtube = youtube;
            _libraryService = libraryService;
            _logger = logger;
            _coverArt = coverArt;
            _notifications = notifications ?? new StubDownloadNotificationService();
            _openSource = openSource ?? OpenSourceAsync;
            _downloadRoot = FileSystem.AppDataDirectory;
            _startupCleanup = RemoveOrphanedPartialsAsync();
        }

        public Task<int> EnqueueAsync(IVideo video, IEnumerable<string>? collectionIds = null) =>
            EnqueueManyAsync(new[] { video }, collectionIds);

        public async Task<int> EnqueueManyAsync(IEnumerable<IVideo> videos, IEnumerable<string>? collectionIds = null)
        {
            var tracks = videos.Select(video => new DownloadRequest(video.Id.Value, video));
            var result = await EnqueueTracksAsync(tracks, collectionIds);
            return result.Added;
        }

        public Task<DownloadEnqueueResult> EnqueueSharedAsync(IEnumerable<string> videoIds,
            IReadOnlyDictionary<string, IVideo> knownVideos, IEnumerable<string>? collectionIds = null,
            Func<string, Task>? onFirstSaved = null)
        {
            Func<string, Task>? once = onFirstSaved is null ? null
                : id => Interlocked.Exchange(ref onFirstSaved, null)?.Invoke(id) ?? Task.CompletedTask;
            return EnqueueTracksAsync(videoIds.Select(id => new DownloadRequest(id, knownVideos.GetValueOrDefault(id), once)),
                collectionIds);
        }

        private async Task<DownloadEnqueueResult> EnqueueTracksAsync(IEnumerable<DownloadRequest> requests,
            IEnumerable<string>? collectionIds)
        {
            var tracks = requests.DistinctBy(track => track.VideoId).ToArray();
            var destinations = collectionIds?.Distinct().ToArray() ?? Array.Empty<string>();
            await _libraryService.LoadLibraryAsync();
            var added = 0;
            var savedPaths = new List<string>();
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                var saved = _libraryService.Songs.Where(s => !string.IsNullOrEmpty(s.VideoId))
                    .GroupBy(s => s.VideoId).ToDictionary(g => g.Key, g => g.First());
                foreach (var track in tracks)
                {
                    if (saved.TryGetValue(track.VideoId, out var song)) savedPaths.Add(song.FilePath);
                    else if (EnqueueCore(track, destinations)) added++;
                }
                if (added > 0) _ = PrepareNotificationsAsync();
                NotifyChanged();
            });
            try
            {
                // Reuse local audio while still applying the playlist's collection destination.
                if (savedPaths.Count > 0)
                    foreach (var id in destinations)
                        await _libraryService.AddSongsToCollectionAsync(id, savedPaths);
            }
            finally
            {
                await MainThread.InvokeOnMainThreadAsync(() => { _ = ProcessQueueAsync(); });
            }
            return new(added, savedPaths.Count, tracks.Length - savedPaths.Count - added);
        }

        // Called only on the UI thread, including a whole playlist batch in one dispatch.
        private bool EnqueueCore(DownloadRequest track, IReadOnlyList<string> destinations)
        {
            if (Downloads.FirstOrDefault(d => d.VideoId == track.VideoId && IsActive(d)) is { } active)
            {
                active.CollectionIds = active.CollectionIds.Concat(destinations).Distinct().ToArray();
                return false;
            }
            var item = new DownloadItem
            {
                VideoId = track.VideoId,
                CollectionIds = destinations,
                Status = DownloadStatus.Waiting,
                OnNewAudioSaved = track.OnNewAudioSaved
            };
            if (track.Video is { } video) ApplyTrackDetails(item, video);
            else item.SetTrackDetails("Shared track", string.Empty, Array.Empty<string>(), pending: true);
            item.PropertyChanged += ItemChanged;
            Downloads.Insert(0, item);
            return true;
        }

        private static void ApplyTrackDetails(DownloadItem item, IVideo video)
        {
            item.DurationMs = Math.Max(0, (long)(video.Duration?.TotalMilliseconds ?? 0));
            item.SetTrackDetails(video.Title, video.Author.ChannelTitle,
                video.Thumbnails.OrderByDescending(t => t.Resolution.Width).Select(t => t.Url).ToArray());
        }

        private sealed record DownloadRequest(string VideoId, IVideo? Video, Func<string, Task>? OnNewAudioSaved = null);

        private async Task ProcessQueueAsync()
        {
            if (_isProcessing)
                return;

            _isProcessing = true;
            try
            {
                await _startupCleanup;
                // The collection shows newest first; process requests oldest first.
                while (Downloads.LastOrDefault(d => d.Status == DownloadStatus.Waiting) is { } item)
                {
                    if (!_transfers.TryGetValue(item, out var transfer))
                        _transfers[item] = transfer = new ResumableDownload(_downloadRoot);
                    using var cancellation = new CancellationTokenSource();
                    var run = new DownloadRun(item, transfer, cancellation);
                    _activeRun = run;
                    item.Status = DownloadStatus.Processing;
                    await Task.Run(() => DownloadItemAsync(run));
                    // Decide retention on the queue's UI thread, after the worker has stopped using the file.
                    if (run.DiscardPartial || item.Status is not (DownloadStatus.Paused or DownloadStatus.Waiting))
                    {
                        _transfers.Remove(item);
                        await DeletePartialAsync(transfer);
                    }
                    _activeRun = null;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "The download queue stopped unexpectedly.");
            }
            finally
            {
                _isProcessing = false;
                _activeRun = null;
                NotifyChanged();
            }
        }

        private async Task DownloadItemAsync(DownloadRun run)
        {
            var item = run.Item;
            var cancellationToken = run.Cancellation.Token;
            var stage = "Preparing download";
            try
            {
                // Recheck after waiting in the queue, including retries of older failed/cancelled items.
                // The catalog is loaded from SQLite before any audio source is opened.
                await _libraryService.LoadLibraryAsync();
                var saved = await MainThread.InvokeOnMainThreadAsync(() =>
                    _libraryService.Songs.FirstOrDefault(s => s.VideoId == item.VideoId));
                if (saved is not null)
                {
                    await MainThread.InvokeOnMainThreadAsync(async () =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        item.Status = DownloadStatus.Saving;
                        if (item.NeedsTrackDetails)
                            item.SetTrackDetails(saved.Title, saved.Author, new[] { saved.ThumbnailUrl });
                        await CompleteItemAsync(item, saved);
                    });
                    return;
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (item.NeedsTrackDetails)
                {
                    stage = "Getting track details";
                    var video = await _youtube.Videos.GetAsync(item.VideoId, cancellationToken);
                    await MainThread.InvokeOnMainThreadAsync(() =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        ApplyTrackDetails(item, video);
                        NotifyChanged();
                    });
                }
                Directory.CreateDirectory(Path.GetDirectoryName(run.Transfer.Path)!);
                // Keep the complete title in tags/UI, with a short ASCII storage name regardless of language.
                var filePath = AudioFilePaths.CreateDownloadPath(_downloadRoot, item.VideoId);

                var transferAttempt = 0;
                await DownloadRetryPolicy.ExecuteAsync(async () =>
                {
                    var currentAttempt = ++transferAttempt;
                    await MainThread.InvokeOnMainThreadAsync(() =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        item.Status = DownloadStatus.Processing;
                        item.ErrorMessage = string.Empty;
                    });
                    // Coalesce before dispatch so fast transfers cannot flood the UI thread.
                    var progress = new DownloadProgress(p =>
                    {
                        // Ignore late callbacks after retrying or starting tagging.
                        if (ReferenceEquals(_activeRun, run) && !cancellationToken.IsCancellationRequested &&
                            currentAttempt == transferAttempt && item.Status == DownloadStatus.Downloading)
                        {
                            item.Progress = Math.Round(p * 100, 1);
                        }
                    });

                    // Resolve inside each attempt, so a retry gets fresh stream URLs.
                    stage = "Getting audio streams";
                    await using var source = await _openSource(item.VideoId, cancellationToken);
                    stage = "Downloading audio";
                    await MainThread.InvokeOnMainThreadAsync(() =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        item.Status = DownloadStatus.Downloading;
                    });
                    await run.Transfer.CopyAsync(source, progress, cancellationToken);
                }, (nextAttempt, wait, ex) =>
                {
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        if (cancellationToken.IsCancellationRequested) return;
                        item.Status = DownloadStatus.Processing;
                        item.ErrorMessage = $"Connection interrupted. Retrying ({nextAttempt}/{DownloadRetryPolicy.MaxAttempts}) in {wait.TotalSeconds:0}s...";
                    });
                    _logger.LogWarning(ex, "Retrying {VideoId} at {Stage}, attempt {Attempt}.",
                        item.VideoId, stage, nextAttempt);
                }, cancellationToken: cancellationToken);

                stage = "Preparing artwork";
                var artwork = await _coverArt.GetAsync(item.VideoId,
                    item.ThumbnailUrls.Count > 0 ? item.ThumbnailUrls : new[] { item.ThumbnailUrl }, cancellationToken);
                // Commit is short and cannot be paused halfway through publishing a library record.
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    item.Status = DownloadStatus.Saving;
                    item.ErrorMessage = string.Empty;
                });
                stage = "Saving audio";
                await DownloadFile.SaveAsync(filePath, path => Task.Run(() => File.Copy(run.Transfer.Path, path)),
                    metadataPath => { AudioFileMetadata.Write(metadataPath, item.Title, item.Author, artwork); return Task.CompletedTask; },
                    (_, _, _) => { }, ex => _logger.LogWarning(ex, "Keeping audio without tags for {VideoId}.", item.VideoId),
                ex => _logger.LogWarning(ex, "Could not remove a temporary file for {VideoId}.", item.VideoId));

                stage = "Adding audio to library";
                var song = new Song
                {
                    Title = item.Title,
                    Author = item.Author,
                    FilePath = filePath,
                    VideoId = item.VideoId,
                    DurationMs = item.DurationMs,
                    ThumbnailUrl = item.ThumbnailUrl
                };

                if (artwork is { } cover)
                {
                    try { await _libraryService.CacheArtworkAsync(song, cover); }
                    catch (Exception ex) { _logger.LogWarning(ex, "Could not cache artwork for {VideoId}.", item.VideoId); }
                }

                await MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    await _libraryService.AddSongAsync(song);
                    await CompleteItemAsync(item, song, newAudio: true);
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            catch (Exception ex)
            {
                var detail = ex switch
                {
                    YoutubeAccessDeniedException => ex.Message,
                    RequestLimitExceededException => $"YouTube is limiting requests. Wait before trying again. {ex.Message}",
                    HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } =>
                        $"YouTube is limiting requests (HTTP 429). Wait before trying again. {ex.Message}",
                    HttpRequestException { StatusCode: HttpStatusCode.Forbidden } =>
                        $"Access denied (HTTP 403). {ex.Message}",
                    _ when YoutubeAudioHttpHandler.IsCipherManifestFailure(ex) =>
                        "YouTube didn't provide an audio stream this app could open. Try another upload of the song.",
                    _ => ex.Message
                };
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    if (cancellationToken.IsCancellationRequested) return;
                    item.Status = DownloadStatus.Failed;
                    item.ErrorMessage = $"{stage}: {detail}";
                });
                _logger.LogError(ex, "Download failed for {VideoId} at {Stage}.", item.VideoId, stage);
            }
            finally
            {
                await MainThread.InvokeOnMainThreadAsync(NotifyChanged);
            }
        }

        // Called on the UI thread for both newly downloaded audio and a reused local song.
        private async Task CompleteItemAsync(DownloadItem item, Song song, bool newAudio = false)
        {
            item.ErrorMessage = string.Empty;
            try
            {
                // Another import can add destinations while a collection write is in progress.
                var applied = new HashSet<string>();
                while (item.CollectionIds.Where(id => !applied.Contains(id)).ToArray() is { Length: > 0 } pending)
                {
                    await _libraryService.AddSongToCollectionsAsync(song, pending);
                    applied.UnionWith(pending);
                }
            }
            catch (Exception ex)
            {
                item.ErrorMessage = "Saved to All music, but the selected collection could not be updated.";
                _logger.LogWarning(ex, "Could not add {VideoId} to its selected collections.", item.VideoId);
            }
            item.Progress = 100;
            var report = item.OnNewAudioSaved;
            item.OnNewAudioSaved = null;
            item.Status = DownloadStatus.Completed;
            if (newAudio && report is not null) _ = ReportSharedDownloadAsync(report, item.VideoId);
        }

        private async Task ReportSharedDownloadAsync(Func<string, Task> report, string videoId)
        {
            try { await report(videoId); }
            catch (Exception ex) { _logger.LogWarning(ex, "Could not report a completed shared download."); }
        }

        private async Task<DownloadSource> OpenSourceAsync(string videoId, CancellationToken cancellationToken)
        {
            var manifest = await YoutubeAudioHttpHandler.GetAudioManifestAsync(_youtube, videoId, cancellationToken);
            var info = AudioDownloadPolicy.Select(manifest.GetAudioOnlyStreams());
            var itag = new Uri(info.Url).Query.TrimStart('?').Split('&').FirstOrDefault(p => p.StartsWith("itag=")) ?? string.Empty;
            var identity = $"{itag}|{info.Container.Name}|{info.AudioCodec}|{info.Bitrate.BitsPerSecond}|{info.Size.Bytes}";
            return new(await _youtube.Videos.Streams.GetAsync(info, cancellationToken), info.Size.Bytes, identity);
        }

        private static bool IsActive(DownloadItem item) => item.IsPending;

        public void Pause(DownloadItem item) => MainThread.BeginInvokeOnMainThread(() => PauseCore(item));
        private void PauseCore(DownloadItem item)
        {
            if (!Downloads.Contains(item) || !item.CanPause) return;
            item.Status = DownloadStatus.Paused;
            item.ErrorMessage = string.Empty;
            if (_activeRun?.Item == item) _activeRun.Cancellation.Cancel();
            NotifyChanged();
        }
        public void Resume(DownloadItem item) => MainThread.BeginInvokeOnMainThread(() =>
        {
            if (!Downloads.Contains(item) || !item.CanResume) return;
            item.Status = DownloadStatus.Waiting;
            _ = PrepareNotificationsAsync();
            NotifyChanged();
            _ = ProcessQueueAsync();
        });
        public void Cancel(DownloadItem item) => MainThread.BeginInvokeOnMainThread(() => CancelCore(item));
        private void CancelCore(DownloadItem item)
        {
            if (!Downloads.Contains(item) || !item.CanCancel) return;
            item.Status = DownloadStatus.Cancelled;
            item.ErrorMessage = string.Empty;
            item.Progress = 0;
            if (_activeRun?.Item == item)
            {
                _activeRun.DiscardPartial = true;
                _activeRun.Cancellation.Cancel();
            }
            else if (_transfers.Remove(item, out var transfer)) _ = DeletePartialAsync(transfer);
            NotifyChanged();
        }
        public void PauseAll() => MainThread.BeginInvokeOnMainThread(() =>
        {
            foreach (var item in Downloads.Where(d => d.CanPause).ToArray()) PauseCore(item);
        });
        public void ResumeAll() => MainThread.BeginInvokeOnMainThread(() =>
        {
            foreach (var item in Downloads.Where(d => d.CanResume)) item.Status = DownloadStatus.Waiting;
            _ = PrepareNotificationsAsync();
            NotifyChanged();
            _ = ProcessQueueAsync();
        });
        public void CancelAll() => MainThread.BeginInvokeOnMainThread(() =>
        {
            foreach (var item in Downloads.Where(d => d.CanCancel).ToArray()) CancelCore(item);
        });
        public Task HandleNotificationActionAsync(string action, string itemId) => MainThread.InvokeOnMainThreadAsync(() =>
        {
            if (!DownloadActions.IsSupported(action) || Downloads.FirstOrDefault(d => d.Id == itemId) is not { } item) return;
            if (action == DownloadActions.Pause) PauseCore(item);
            else if (action == DownloadActions.Resume) Resume(item);
            else CancelCore(item);
        });
        private async Task DeletePartialAsync(ResumableDownload transfer)
        {
            try { await transfer.DeleteAsync(); }
            catch (Exception ex) { _logger.LogWarning(ex, "Could not remove a partial download."); }
        }
        private Task RemoveOrphanedPartialsAsync() => Task.Run(() =>
        {
            // The queue is session-scoped. A force-stopped session must not leave abandoned audio taking space.
            var staging = Path.GetFullPath(Path.Combine(_downloadRoot, ".downloads"));
            if (!Directory.Exists(staging)) return;
            try
            {
                foreach (var file in Directory.EnumerateFiles(staging, "*.partial.m4a"))
                {
                    var name = Path.GetFileName(file);
                    if (Guid.TryParseExact(name[..^".partial.m4a".Length], "N", out _) &&
                        Path.GetFullPath(file).StartsWith(staging + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        File.Delete(file);
                }
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Could not remove abandoned partial downloads."); }
        });
        private async Task PrepareNotificationsAsync()
        {
            if (_permissionRequested || !Downloads.Any(d => d.IsPending)) return;
            _permissionRequested = true;
            try
            {
                NotificationWarning = await _notifications.EnsurePermissionAsync() ? string.Empty :
                    "Allow notifications in Android app settings to see download progress outside the app.";
                PublishNotification(force: true);
                DownloadsChanged?.Invoke();
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Could not request download notifications."); }
        }
        private void ItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(DownloadItem.Status)) NotifyChanged();
            else if (args.PropertyName == nameof(DownloadItem.Progress)) PublishNotification();
        }
        private void NotifyChanged() { PublishNotification(); DownloadsChanged?.Invoke(); }
        private void PublishNotification(bool force = false)
        {
            var state = DownloadNotificationState.From(Downloads);
            if (!force && state == _lastNotification) return;
            var now = Environment.TickCount64;
            if (!force && state is not null && _lastNotification is not null &&
                state.ItemId == _lastNotification.ItemId && state.Status == _lastNotification.Status &&
                state.PendingCount == _lastNotification.PendingCount && now - _lastNotificationTime < 500) return;
            _lastNotification = state;
            _lastNotificationTime = now;
            try { _notifications.Update(state); }
            catch (Exception ex) { _logger.LogWarning(ex, "Could not update the download notification."); }
        }
        private sealed record DownloadRun(DownloadItem Item, ResumableDownload Transfer, CancellationTokenSource Cancellation)
        {
            public bool DiscardPartial { get; set; }
        }
        public void ClearHistory()
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                foreach (var item in Downloads.Where(d => !IsActive(d)).ToList())
                {
                    item.PropertyChanged -= ItemChanged;
                    Downloads.Remove(item);
                }
                NotifyChanged();
            });
        }

        public void Retry(DownloadItem item)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (!Downloads.Contains(item) || item.Status is not (DownloadStatus.Failed or DownloadStatus.Cancelled) ||
                    Downloads.Any(d => d != item && d.VideoId == item.VideoId && IsActive(d)))
                    return;
                item.ErrorMessage = string.Empty;
                item.Progress = 0;
                item.Status = DownloadStatus.Waiting;
                _ = PrepareNotificationsAsync();
                NotifyChanged();
                _ = ProcessQueueAsync();
            });
        }
    }
}
