using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging.Abstractions;
using MusicPlayer.Services;
using YoutubeExplode;
using YoutubeExplode.Common;
using YoutubeExplode.Search;

namespace MusicPlayer.Components.Pages.Search;

// Compile the production code-behind with a test-only component base and offline sources.
public partial class Search : ComponentBase
{
    public static async Task DebounceRegressionAsync()
    {
        await using var test = new SearchCase();
        var page = test.Page;
        var typing = new List<Task>();
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            foreach (var query in new[] { "pia", "piano", "piano jazz" })
            {
                page.searchQuery = query;
                typing.Add(page.SearchQueryChanged());
            }
            Check(test.Handler.Queries.IsEmpty, "Typing contacted YouTube before the debounce expired.");
        });
        await Task.WhenAll(typing).WaitAsync(TimeSpan.FromSeconds(5));
        Check(test.Handler.Queries.Count == 1 && test.Handler.Queries.Single().Contains("piano jazz"),
            "Rapid typing searched an intermediate query.");

        Task pending = Task.CompletedTask, submitted = Task.CompletedTask;
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            page.searchQuery = "  acoustic  ";
            pending = page.SearchQueryChanged();
            submitted = page.HandleSearch();
            Check(page._search is not null && page._debounce is null, "Manual submit did not bypass the debounce.");
        });
        await Task.WhenAll(pending, submitted).WaitAsync(TimeSpan.FromSeconds(5));
        Check(test.Handler.Queries.Count == 2, "Manual submit duplicated the pending request.");
        using var payload = JsonDocument.Parse(test.Handler.Queries.Last());
        Check(payload.RootElement.GetProperty("query").GetString() == "acoustic", "Manual submit failed to trim the query.");
    }

    public static async Task ClearRegressionAsync()
    {
        await using var test = new SearchCase(holdRequests: true);
        var page = test.Page;
        Task pending = Task.CompletedTask;
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            page.searchQuery = "pending";
            pending = page.SearchQueryChanged();
            page.searchQuery = "   ";
            _ = page.SearchQueryChanged();
        });
        await pending;
        Check(test.Handler.Queries.IsEmpty, "Clearing the field allowed a pending search to start.");

        Task active = Task.CompletedTask;
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            page.searchQuery = "active";
            active = page.HandleSearch();
        });
        await test.Handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            page.searchQuery = "";
            await page.SearchQueryChanged();
        });
        await active.WaitAsync(TimeSpan.FromSeconds(5));
        Check(test.Handler.Cancellation.IsCancellationRequested && !page.isSearching && !page._hasSearched &&
            page.results.Count == 0 && !page.hasMore && page._error == "", "Clearing an active search left stale state.");
    }

    public static async Task SharedCollectionCodeRegressionAsync()
    {
        await using var test = new SearchCase(holdRequests: true);
        var page = test.Page;
        var sharing = page.Sharing;
        await sharing.SignInAsync("creator@example.com", "unused", null);
        var tracks = new[] { new SharedTrack("TEST0000000", "A song", "Artist") };
        var requestId = Guid.NewGuid().ToString("N");
        var created = await sharing.SaveAsync(null, "collection", "First name", tracks, requestId, isListed: true);
        await sharing.RecordDownloadAsync(created.Code, tracks[0].VideoId);
        var edited = await sharing.SaveAsync(created.Code, "collection", "New name", tracks, requestId, isListed: true);
        Check(created.Code == edited.Code, "Editing changed the collection code.");
        await sharing.SignOutAsync();

        Task pending = Task.CompletedTask;
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            page.searchQuery = "old keyword";
            pending = page.HandleSearch();
        });
        await test.Handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            page.searchQuery = $"  {created.Code.ToLowerInvariant()}  ";
            await page.SearchQueryChanged();
            Check(page._sharedCollection?.Name == "New name" && !page.isSearching && page._error == "",
                "Pasting a valid code did not show the edited collection for a signed-out user.");
            await page.ClearSearch();
            Check(page._sharedCollection is null, "Clearing Search left the shared collection visible.");
            page.CollectionCode = created.Code;
            await page.OnParametersSetAsync();
            Check(page._sharedCollection?.DownloadCount == 1 && page._sharedCollection.Code == created.Code,
                "Opening a ranked share did not load its current preview and download count.");
            page.CollectionCode = null;
            await page.OnParametersSetAsync();
            Check(page._sharedCollection is null, "Removing the ranked collection link left its preview visible.");
            await sharing.SignInAsync("creator@example.com", "unused", null);
            await sharing.DeleteAsync(created.Code);
            await sharing.SignOutAsync();
            page.searchQuery = created.Code;
            await page.HandleSearch();
            Check(page._sharedCollection is null && page._error.Contains("code isn’t available") && !page.isSearching,
                "A deleted code did not show the unavailable state.");
        });
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Check(test.Handler.Queries.Count == 1 && test.Handler.Cancellation.IsCancellationRequested,
            "Pasting a code did not cancel the old search or sent the code to YouTube.");
    }

    public static async Task PaginationRegressionAsync()
    {
        await using var test = new SearchCase(holdRequests: true);
        var page = test.Page;
        var enumerator = new PageEnumerator();
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            page.searchQuery = "old query";
            var request = new SearchRequest { Enumerator = enumerator };
            page._search = request;
            await (request.FetchTask = page.FetchNextPageAsync(request));
            Check(page.results.Count == PageSize && page.hasMore, "The first page lost results or pagination.");
        });
        Task more = Task.CompletedTask;
        await MainThread.InvokeOnMainThreadAsync(() => { more = page.LoadMore(); });
        await enumerator.MoreStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task latest = Task.CompletedTask;
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            page.searchQuery = "latest query";
            latest = page.HandleSearch();
            Check(!enumerator.Disposed, "The old iterator was disposed during MoveNextAsync.");
        });
        await test.Handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        enumerator.Release.TrySetResult();
        await more.WaitAsync(TimeSpan.FromSeconds(5));
        Check(page.results.Count == 0 && page.isSearching && !page.isLoadingMore && !page.hasMore && page._error == "",
            "An old page published results or changed the latest query's state.");
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            page.searchQuery = "";
            await page.SearchQueryChanged();
        });
        await latest.WaitAsync(TimeSpan.FromSeconds(5));
        await page._cleanupTask;
        Check(enumerator.Disposed, "The retired iterator was never disposed.");
    }

    public static async Task DisposalRegressionAsync()
    {
        await using (var test = new SearchCase())
        {
            Task pending = Task.CompletedTask;
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                test.Page.searchQuery = "pending";
                pending = test.Page.SearchQueryChanged();
                await test.Page.DisposeAsync();
            });
            await pending;
            Check(test.Handler.Queries.IsEmpty, "A search started after leaving the page.");
        }
        await using (var test = new SearchCase(holdRequests: true))
        {
            Task active = Task.CompletedTask;
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                test.Page.searchQuery = "active";
                active = test.Page.HandleSearch();
            });
            await test.Handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await MainThread.InvokeOnMainThreadAsync(async () => await test.Page.DisposeAsync());
            await active.WaitAsync(TimeSpan.FromSeconds(5));
            Check(test.Handler.Cancellation.IsCancellationRequested, "Leaving search did not cancel its active request.");
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private sealed class SearchCase : IAsyncDisposable
    {
        private readonly DownloadCase _files = new();
        private readonly HttpClient _http;
        public SearchHandler Handler { get; }
        public Search Page { get; }
        public SearchCase(bool holdRequests = false)
        {
            FileSystem.AppDataDirectory = _files.Root;
            Handler = new SearchHandler(holdRequests);
            _http = new HttpClient(Handler);
            var youtube = new YoutubeClient(_http);
            var covers = new CoverArtService(_http, NullLogger<CoverArtService>.Instance);
            var library = new LibraryService(covers);
            Page = new Search { Youtube = youtube, Library = library, Sharing = new SharingPrototypeService(),
                DownloadService = new DownloadService(youtube, library, NullLogger<DownloadService>.Instance, covers) };
        }
        public async ValueTask DisposeAsync()
        {
            await MainThread.InvokeOnMainThreadAsync(async () => await Page.DisposeAsync());
            Page.Youtube.Dispose();
            _http.Dispose();
            _files.Dispose();
        }
    }

    private sealed class SearchHandler(bool holdRequests) : HttpMessageHandler
    {
        public ConcurrentQueue<string> Queries { get; } = new();
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken Cancellation { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Queries.Enqueue(request.Content is null ? "" : await request.Content.ReadAsStringAsync(token));
            Cancellation = token;
            Started.TrySetResult();
            if (holdRequests) await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException("Simulated search failure");
        }
    }

    private sealed class PageEnumerator : IAsyncEnumerator<VideoSearchResult>
    {
        private int _index = -1;
        public TaskCompletionSource MoreStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Disposed { get; private set; }
        public VideoSearchResult Current => new($"TEST{_index:0000000}", $"Track {_index}",
            new Author("UC_x5XG1OV2P6uZZ5FSM9Ttw", "Artist"), null, Array.Empty<Thumbnail>());
        public async ValueTask<bool> MoveNextAsync()
        {
            if (++_index == PageSize)
            {
                MoreStarted.TrySetResult();
                await Release.Task;
            }
            return _index <= PageSize;
        }
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }
}
