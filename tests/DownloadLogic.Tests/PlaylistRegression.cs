using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using MusicPlayer.Models;
using MusicPlayer.Services;
using YoutubeExplode;
using YoutubeExplode.Exceptions;
using YoutubeExplode.Playlists;

namespace MusicPlayer.Components.Pages.Search;

public partial class Search
{
    private const string TestPlaylistId = "PL1234567890123456";

    public static Task PlaylistLinkRegressionAsync()
    {
        foreach (var link in new[]
        {
            $"https://www.youtube.com/playlist?list={TestPlaylistId}&si=shared",
            $"https://music.youtube.com/playlist?list={TestPlaylistId}&si=shared",
            $"https://m.youtube.com/watch?v=jNQXAC9IVRw&list={TestPlaylistId}&index=2",
            $"https://youtu.be/jNQXAC9IVRw?si=shared&list={TestPlaylistId}",
            $"  youtube.com/playlist?list={TestPlaylistId}  "
        })
            Check(TryGetPlaylistId(link)?.Value == TestPlaylistId, $"Playlist share link was not recognized: {link}");
        foreach (var query in new[] { "piano", "playlist songs", TestPlaylistId, "https://youtube.com/watch?v=jNQXAC9IVRw",
            $"https://example.com/playlist?list={TestPlaylistId}", $"https://youtube.com.example.com/playlist?list={TestPlaylistId}" })
            Check(TryGetPlaylistId(query) is null, $"A normal query or unrelated URL was treated as a playlist: {query}");
        Check(IsPlaylistLink("https://youtube.com/playlist?list=") && TryGetPlaylistId("https://youtube.com/playlist?list=") is null,
            "An incomplete playlist link was not recognized for validation.");
        return Task.CompletedTask;
    }

    public static async Task PlaylistPreviewRegressionAsync()
    {
        await using var test = new PlaylistCase();
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            test.Page.searchQuery = $"https://music.youtube.com/playlist?list={TestPlaylistId}";
            await test.Page.SearchQueryChanged();
        });
        var page = test.Page;
        Check(page._playlist?.Title == PlaylistHandler.Title && page._playlistVideos.Count == 3 &&
            page._selectedPlaylistVideos.Count == 3 && page.results.Count == 0 && !page.isSearching && page._error == "",
            $"The complete playlist preview was not published: {page._error}");
        Check(test.Handler.NextRequests == 3 && !test.Handler.CalledOnUi && test.Handler.SearchRequests == 0,
            "Playlist loading skipped continuation pages, blocked the UI, or used keyword search.");
        Check(page._playlistCollectionName.Length == 60 && page._visiblePlaylistTracks == 50,
            "A long playlist title exceeded the collection name limit or preview pagination was not initialized.");
        page.TogglePlaylistTrack(page._playlistVideos[0].Id.Value);
        Check(page._selectedPlaylistVideos.Count == 2, "Deselecting a playlist track failed.");
        page.ToggleAllPlaylistTracks();
        Check(page._selectedPlaylistVideos.Count == 3, "Select all omitted a track.");
        page.ToggleAllPlaylistTracks();
        Check(page._selectedPlaylistVideos.Count == 0, "Deselect all retained tracks.");
        await MainThread.InvokeOnMainThreadAsync(async () => await page.ClearSearch());
        Check(page._playlist is null && page._playlistVideos.Count == 0 && page._selectedPlaylistVideos.Count == 0 &&
            !page._hasSearched && page._playlistNotice == "", "Clearing search retained the previous playlist.");
    }

    public static async Task PlaylistCancellationRegressionAsync()
    {
        foreach (var leavePage in new[] { false, true })
        {
            await using var test = new PlaylistCase(holdNext: true);
            Task loading = Task.CompletedTask;
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                test.Page.searchQuery = $"https://youtube.com/playlist?list={TestPlaylistId}";
                loading = test.Page.HandleSearch();
            });
            await test.Handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                if (leavePage) await test.Page.DisposeAsync();
                else await test.Page.ClearSearch();
            });
            await loading.WaitAsync(TimeSpan.FromSeconds(5));
            Check(test.Handler.Token.IsCancellationRequested && test.Page._playlist is null && test.Page._error == "",
                "An abandoned playlist request was not cancelled or published stale results.");
        }
    }

    public static async Task PlaylistErrorsRegressionAsync()
    {
        await using (var test = new PlaylistCase())
        {
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                test.Page.searchQuery = "https://youtube.com/playlist?list=";
                await test.Page.HandleSearch();
            });
            Check(test.Handler.Requests.IsEmpty && test.Page._error.Contains("incomplete or invalid"),
                "An invalid playlist link contacted YouTube or lacked a validation error.");
        }
        await using (var test = new PlaylistCase(unavailable: true))
        {
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                test.Page.searchQuery = $"https://youtube.com/playlist?list={TestPlaylistId}";
                await test.Page.HandleSearch();
            });
            Check(test.Page._playlist is null && test.Page._error.Contains("private or unavailable") &&
                !test.Page.isSearching && test.Handler.SearchRequests == 0, "An unavailable playlist lacked a useful error.");
        }
        await using (var test = new PlaylistCase(empty: true))
        {
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                test.Page.searchQuery = $"https://youtube.com/playlist?list={TestPlaylistId}";
                await test.Page.HandleSearch();
                await test.Page.DownloadPlaylistAsync();
            });
            Check(test.Page._playlist is not null && test.Page._playlistVideos.Count == 0 &&
                test.Page.DownloadService.Downloads.Count == 0 && test.Page.Library.Collections.Count == 0,
                "An empty playlist queued work or created an empty collection.");
        }
    }

    public static async Task PlaylistImportRegressionAsync()
    {
        await using var test = new PlaylistCase();
        var page = test.Page;
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            page.searchQuery = $"https://youtube.com/playlist?list={TestPlaylistId}";
            await page.HandleSearch();
            await page.Library.LoadLibraryAsync();
            var path = Path.Combine(test.Root, "saved.m4a");
            await File.WriteAllTextAsync(path, "Existing local audio");
            await page.Library.AddSongAsync(new Song { Title = "Existing", VideoId = "jNQXAC9IVRw", FilePath = path });
            page._playlistCollectionName = "Imported favorites";
            page.TogglePlaylistTrack("dQw4w9WgXcQ"); // Import the saved first track and the new second track only.
            await page.DownloadPlaylistAsync();
        });
        var item = page.DownloadService.Downloads.Single();
        var collection = page.Library.Collections.Single();
        Check(item.VideoId == "aqz-KE-bpKQ" && item.CollectionIds.SequenceEqual(new[] { collection.Id }) &&
            page.Library.GetCollectionSongs(collection.Id).Single().VideoId == "jNQXAC9IVRw" && page._playlistNotice.Contains("1 track"),
            "Selection, reuse of local audio, or collection destinations were lost during import.");
        await test.WaitForDownloadsAsync();
        Check(item.Status == DownloadStatus.Failed && item.ErrorMessage.Contains("Simulated unavailable video"),
            "An unavailable playlist track lost its individual failure reason.");
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            // Reuse the collection and saved audio on a second import.
            page._selectedPlaylistVideos.Clear();
            page._selectedPlaylistVideos.Add("jNQXAC9IVRw");
            await page.DownloadPlaylistAsync();
            Check(page.Library.Collections.Count == 1 && page.DownloadService.Downloads.Count == 1 &&
                page._playlistNotice.Contains("already saved or queued"), "Repeated import duplicated a collection or saved track.");
            page._savePlaylistCollection = false;
            page._selectedPlaylistVideos.Clear();
            page._selectedPlaylistVideos.Add("dQw4w9WgXcQ");
            await page.DownloadPlaylistAsync();
        });
        await test.WaitForDownloadsAsync();
        Check(page.DownloadService.Downloads.First().CollectionIds.Count == 0 && page.Library.Collections.Count == 1,
            "Importing to All downloads alone created an unwanted collection.");
    }

    public static async Task PlaylistBatchQueueRegressionAsync()
    {
        await using var test = new PlaylistCase(holdDownloads: true);
        var page = test.Page;
        var startedIds = new List<string>();
        page.DownloadService.Downloads.CollectionChanged += (_, args) =>
        {
            if (args.NewItems is null) return;
            foreach (DownloadItem item in args.NewItems)
                item.PropertyChanged += (_, change) =>
                {
                    if (change.PropertyName == nameof(DownloadItem.Status) && item.Status == DownloadStatus.Processing)
                        startedIds.Add(item.VideoId);
                };
        };
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            page.searchQuery = $"https://youtube.com/playlist?list={TestPlaylistId}";
            await page.HandleSearch();
            var tracks = page._playlistVideos;
            var added = await page.DownloadService.EnqueueManyAsync(tracks.Concat(tracks), new[] { "first" });
            Check(added == 3, "A duplicate playlist entry created another queued download.");
        });
        await test.Handler.DownloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var added = await page.DownloadService.EnqueueManyAsync(page._playlistVideos, new[] { "second" });
            Check(added == 0 && page.DownloadService.Downloads.Count == 3 &&
                page.DownloadService.Downloads.All(d => d.CollectionIds.SequenceEqual(new[] { "first", "second" })),
                "Reimporting queued tracks duplicated work or lost their extra collection.");
        });
        test.Handler.ReleaseDownload.TrySetResult();
        await test.WaitForDownloadsAsync();
        Check(startedIds.SequenceEqual(new[] { "jNQXAC9IVRw", "aqz-KE-bpKQ", "dQw4w9WgXcQ" }),
            $"Batch downloads did not run sequentially in playlist order: {string.Join(", ", startedIds)}");
    }

    public static async Task PlaylistMissingMetadataRegressionAsync()
    {
        await using var test = new PlaylistCase(missingMetadata: true);
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            test.Page.searchQuery = $"https://youtube.com/playlist?list={TestPlaylistId}";
            await test.Page.HandleSearch();
        });
        var page = test.Page;
        Check(page._error == "" && page._playlistVideos.Select(v => v.Id.Value)
            .SequenceEqual(new[] { "jNQXAC9IVRw", "aqz-KE-bpKQ", "9bZkp7q19f0" }),
            $"Missing metadata or a page containing only unavailable entries blocked the playlist: {page._error}");
        Check(page._playlistVideos[0].Author.ChannelTitle == "Unknown artist" &&
            page._playlistVideos[1].Author.ChannelTitle == "Test artist" &&
            string.IsNullOrEmpty(page._playlistVideos[1].Author.ChannelId.Value) &&
            page._playlistVideos.All(v => v.Duration == TimeSpan.FromMinutes(3) && v.Thumbnails.Count > 0),
            "Fallback metadata lost track details or invented a channel identity.");
        Check(page._playlistAvailability.Contains("Skipped 1") && test.Handler.FallbackRequests == 4,
            "Unavailable entries were not reported or prevented continuation to later tracks.");
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            page._savePlaylistCollection = false;
            await page.DownloadPlaylistAsync();
        });
        await test.WaitForDownloadsAsync();
        Check(page.DownloadService.Downloads.Count == 3, "Recovered tracks could not enter the download queue.");
    }

    public static async Task PlaylistMixRegressionAsync()
    {
        foreach (var missingMetadata in new[] { false, true })
        {
            await using var test = new PlaylistCase(missingMetadata: missingMetadata, mix: true);
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                test.Page.searchQuery = "https://youtube.com/playlist?list=RDH4Pi8oiJ1tg&playnext=1";
                await test.Page.HandleSearch();
            });
            Check(test.Page._error == "" && test.Page._playlistVideos.Count == PlaylistReader.MixTrackLimit &&
                test.Page._selectedPlaylistVideos.Count == PlaylistReader.MixTrackLimit &&
                test.Page._playlistAvailability.Contains("YouTube Mix") && test.Page._playlistAvailability.Contains("50 tracks"),
                $"The Mix did not produce a bounded, clearly labelled snapshot: {test.Page._error}");
            Check(test.Handler.NextRequests <= 4, "A Mix kept generating recommendation pages after the snapshot limit.");
        }
    }

    public static async Task PlaylistFallbackCancellationRegressionAsync()
    {
        await using var test = new PlaylistCase(missingMetadata: true, holdFallback: true);
        Task loading = Task.CompletedTask;
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            test.Page.searchQuery = $"https://youtube.com/playlist?list={TestPlaylistId}";
            loading = test.Page.HandleSearch();
        });
        await test.Handler.FallbackStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await MainThread.InvokeOnMainThreadAsync(async () => await test.Page.ClearSearch());
        await loading.WaitAsync(TimeSpan.FromSeconds(5));
        Check(test.Handler.Token.IsCancellationRequested && test.Page._playlist is null && test.Page._error == "",
            "Clearing search did not cancel the fallback metadata request cleanly.");

        await using var malformed = new PlaylistCase(missingPlaylistTitle: true);
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            malformed.Page.searchQuery = $"https://youtube.com/playlist?list={TestPlaylistId}";
            await malformed.Page.HandleSearch();
        });
        Check(malformed.Page._error.Contains("Failed to extract the playlist title") &&
            !malformed.Page._error.Contains("private or unavailable"), "A metadata parsing error was described as a private playlist.");
    }

    private sealed class PlaylistCase : IAsyncDisposable
    {
        private readonly DownloadCase _files = new();
        private readonly HttpClient _http;
        public string Root => _files.Root;
        public PlaylistHandler Handler { get; }
        public Search Page { get; }
        public PlaylistCase(bool holdNext = false, bool unavailable = false, bool empty = false, bool holdDownloads = false,
            bool missingMetadata = false, bool mix = false, bool holdFallback = false, bool missingPlaylistTitle = false)
        {
            FileSystem.AppDataDirectory = Root;
            Handler = new PlaylistHandler(holdNext, unavailable, empty, holdDownloads, missingMetadata, mix, holdFallback, missingPlaylistTitle);
            _http = new HttpClient(Handler);
            var youtube = new YoutubeClient(_http);
            var covers = new CoverArtService(_http, NullLogger<CoverArtService>.Instance);
            var library = new LibraryService(covers);
            Page = new Search { Youtube = youtube, PlaylistHttp = _http, Library = library,
                DownloadService = new DownloadService(youtube, library, NullLogger<DownloadService>.Instance, covers) };
        }
        public async Task WaitForDownloadsAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (await MainThread.InvokeOnMainThreadAsync(() => Page.DownloadService.ActiveDownloadCount > 0))
                await Task.Delay(10, timeout.Token);
        }
        public async ValueTask DisposeAsync()
        {
            Handler.ReleaseDownload.TrySetResult();
            await WaitForDownloadsAsync();
            await MainThread.InvokeOnMainThreadAsync(async () => await Page.DisposeAsync());
            await Page.Library.RefreshArtworkAsync();
            Page.Youtube.Dispose();
            _http.Dispose();
            _files.Dispose();
        }
    }

    private sealed class PlaylistHandler(bool holdNext, bool unavailable, bool empty, bool holdDownloads,
        bool missingMetadata, bool mix, bool holdFallback, bool missingPlaylistTitle) : HttpMessageHandler
    {
        public const string Title = "My playlist with a title long enough to exceed the sixty character collection name limit";
        public ConcurrentQueue<string> Requests { get; } = new();
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FallbackStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource DownloadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseDownload { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken Token { get; private set; }
        public bool CalledOnUi { get; private set; }
        public int NextRequests { get; private set; }
        public int SearchRequests { get; private set; }
        public int FallbackRequests { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri?.Host == "i.ytimg.com") return new(HttpStatusCode.NotFound);
            CalledOnUi |= MainThread.IsMainThread;
            var path = request.RequestUri!.AbsolutePath;
            Requests.Enqueue(path);
            if (path.EndsWith("/search")) SearchRequests++;
            if (path.EndsWith("/browse"))
                return Json(new { sidebar = new { playlistSidebarRenderer = new { items = new[] {
                    new { playlistSidebarPrimaryInfoRenderer = new { title = new { simpleText = missingPlaylistTitle ? null : Title } } }
                } } } });
            if (path.EndsWith("/next"))
            {
                NextRequests++;
                Token = token;
                Started.TrySetResult();
                if (holdNext) await Task.Delay(Timeout.Infinite, token);
                if (unavailable) throw new PlaylistUnavailableException("Private test playlist");
                if (request.Content!.Headers.ContentType?.MediaType == "application/json")
                {
                    FallbackRequests++;
                    FallbackStarted.TrySetResult();
                    if (holdFallback) await Task.Delay(Timeout.Infinite, token);
                }
                using var body = JsonDocument.Parse(await request.Content.ReadAsStringAsync(token));
                var cursor = body.RootElement.GetProperty("playlistIndex").GetInt32();
                var indexes = empty ? Array.Empty<int>() : mix ? Enumerable.Range(Math.Max(0, cursor - 1), 25).ToArray() :
                    missingMetadata ? cursor switch { 0 => new[] { 0, 1 }, 2 => new[] { 2 }, _ => new[] { 3 } } :
                    cursor switch { 0 => new[] { 0, 1 }, 2 => new[] { 1, 2 }, _ => new[] { 2 } };
                return Json(new { responseContext = new { visitorData = "offline" }, contents = new {
                    twoColumnWatchNextResults = new { playlist = new { playlist = new { title = Title,
                        contents = indexes.Select(i => new { playlistPanelVideoRenderer = new {
                            videoId = mix ? $"TEST{i:0000000}" : new[] { "jNQXAC9IVRw", "aqz-KE-bpKQ", "dQw4w9WgXcQ", "9bZkp7q19f0" }[i],
                            title = new { simpleText = $"Track {i}" }, lengthSeconds = "180",
                            isPlayable = !(missingMetadata && !mix && i == 2),
                            navigationEndpoint = new { watchEndpoint = new { index = i + 1 } },
                            shortBylineText = new { runs = new[] { new { text = missingMetadata && i == 0 ? null : "Test artist",
                                navigationEndpoint = new { browseEndpoint = new { browseId = missingMetadata && i == 1 ? null : "UC_x5XG1OV2P6uZZ5FSM9Ttw" } } } } }
                        } }).ToArray()
                    } } }
                } });
            }
            DownloadStarted.TrySetResult();
            if (holdDownloads) await ReleaseDownload.Task.WaitAsync(token);
            throw new VideoUnavailableException("Simulated unavailable video");
        }
        private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value)) };
    }
}
