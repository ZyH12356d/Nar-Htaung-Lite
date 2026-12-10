using Microsoft.AspNetCore.Components;
using MusicPlayer.Models;
using MusicPlayer.Services;
using YoutubeExplode;
using YoutubeExplode.Search;
namespace MusicPlayer.Components.Pages.Search;

public partial class Search : IAsyncDisposable
{
    [Inject] public Services.DownloadService DownloadService { get; set; } = default!;
    [Inject] public YoutubeClient Youtube { get; set; } = default!;
    [Inject] public HttpClient PlaylistHttp { get; set; } = default!;
    [Inject] public Services.LibraryService Library { get; set; } = default!;
    [Inject] public SharingService Sharing { get; set; } = default!;
    [SupplyParameterFromQuery(Name = "code")] public string? CollectionCode { get; set; }
    private const int PageSize = 15;
    private const int SearchDelayMilliseconds = 350;
    private string searchQuery = string.Empty;
    private bool isSearching, isLoadingMore, hasMore, _hasSearched;
    private string _error = string.Empty;
    private List<VideoSearchResult> results = new();
    private Song[] _offlinePicks = [];
    private SharedCollection? _sharedCollection;
    private SearchRequest? _search;
    private CancellationTokenSource? _debounce;
    private Task _cleanupTask = Task.CompletedTask;
    private bool _disposed;
    private string? _previousCollectionCode;
    protected override async Task OnInitializedAsync()
    {
        DownloadService.DownloadsChanged += DownloadChanged;
        Library.LibraryUpdated += LibraryChanged;
        await Library.LoadLibraryAsync();
        ChooseOfflinePicks();
    }
    protected override Task OnParametersSetAsync()
    {
        var code = CollectionCode?.Trim();
        if (code == _previousCollectionCode) return Task.CompletedTask;
        var previous = _previousCollectionCode;
        _previousCollectionCode = code;
        if (SharingService.LooksLikeCode(code ?? ""))
        {
            searchQuery = code!;
            return HandleSearch();
        }
        return previous is not null && searchQuery == previous ? ClearSearch() : Task.CompletedTask;
    }
    private void DownloadChanged() => _ = InvokeAsync(StateHasChanged);
    private void LibraryChanged() => _ = InvokeAsync(() =>
    {
        if (_disposed || _hasSearched) return;
        ChooseOfflinePicks();
        StateHasChanged();
    });
    private void ChooseOfflinePicks()
    {
        var songs = Library.Songs.ToArray();
        Random.Shared.Shuffle(songs);
        _offlinePicks = songs.Take(5).ToArray();
    }
    private async Task SearchSuggestion(string value) { searchQuery = value; await HandleSearch(); }
    private async Task SearchQueryChanged()
    {
        CancelDebounce();
        CancelSearch();
        ResetSearchState();
        if (_disposed) return;
        if (!isSearching)
        {
            ChooseOfflinePicks();
            return;
        }

        using var debounce = new CancellationTokenSource();
        _debounce = debounce;
        try
        {
            await Task.Delay(SearchDelayMilliseconds, debounce.Token);
            await StartSearch();
        }
        catch (OperationCanceledException) when (debounce.IsCancellationRequested) { }
        finally { if (ReferenceEquals(_debounce, debounce)) _debounce = null; }
    }
    private Task HandleSearch()
    {
        CancelDebounce();
        return StartSearch();
    }
    private async Task ClearSearch() { searchQuery = string.Empty; await SearchQueryChanged(); }
    private async Task StartSearch()
    {
        if (_disposed) return;
        CancelSearch();
        ResetSearchState();
        if (!isSearching) return;

        var search = new SearchRequest();
        _search = search;
        try
        {
            if (SharingService.LooksLikeCode(searchQuery))
                await (search.FetchTask = FindSharedCollectionAsync(search, searchQuery));
            else if (TryGetPlaylistId(searchQuery) is { } playlistId)
                await (search.FetchTask = LoadPlaylistAsync(search, playlistId));
            else if (IsPlaylistLink(searchQuery))
                _error = "This playlist link is incomplete or invalid. Copy the playlist’s share link from YouTube and try again.";
            else
            {
                search.Enumerator = Youtube.Search.GetVideosAsync(searchQuery.Trim()).GetAsyncEnumerator(search.Cancellation.Token);
                await (search.FetchTask = FetchNextPageAsync(search));
            }
        }
        catch (OperationCanceledException) when (search.Cancellation.IsCancellationRequested) { }
        catch (SharingException ex) { if (IsCurrent(search)) _error = ex.Message; }
        catch (Exception ex)
        {
            if (IsCurrent(search)) _error = IsPlaylistLink(searchQuery)
                ? ex is YoutubeExplode.Exceptions.PlaylistUnavailableException
                    ? $"This playlist is private or unavailable. Use a public or unlisted playlist link. {ex.Message}"
                    : $"The playlist couldn’t load. {ex.Message}"
                : $"Search couldn’t finish. {ex.Message}";
        }
        finally { if (IsCurrent(search)) isSearching = false; }
    }

    private async Task FindSharedCollectionAsync(SearchRequest search, string code)
    {
        var collection = await Sharing.FindAsync(code, search.Cancellation.Token);
        if (!IsCurrent(search)) return;
        _sharedCollection = collection;
        if (collection is null)
            _error = "This collection code isn’t available. Check the code or ask the creator for a new one.";
    }
    private void ResetSearchState()
    {
        isSearching = _hasSearched = !string.IsNullOrWhiteSpace(searchQuery);
        isLoadingMore = hasMore = false;
        _error = string.Empty;
        results.Clear();
        _sharedCollection = null;
        ResetPlaylist();
    }
    private async Task LoadMore()
    {
        var search = _search;
        if (search?.Enumerator is null || isSearching || isLoadingMore || !hasMore) return;
        isLoadingMore = true; _error = string.Empty;
        try { await (search.FetchTask = FetchNextPageAsync(search)); }
        catch (OperationCanceledException) when (search.Cancellation.IsCancellationRequested) { }
        catch (Exception ex) { if (IsCurrent(search)) _error = $"More results couldn’t load. {ex.Message}"; }
        finally { if (IsCurrent(search)) isLoadingMore = false; }
    }
    private async Task FetchNextPageAsync(SearchRequest search)
    {
        var enumerator = search.Enumerator;
        if (enumerator is null) return;
        var page = await Task.Run(async () =>
        {
            var loaded = new List<VideoSearchResult>();
            while (loaded.Count < PageSize && await enumerator.MoveNextAsync())
            {
                search.Cancellation.Token.ThrowIfCancellationRequested();
                loaded.Add(enumerator.Current);
            }
            return loaded;
        }, search.Cancellation.Token);
        if (!IsCurrent(search)) return;
        results.AddRange(page.Where(video => results.All(existing => existing.Id != video.Id)));
        hasMore = page.Count == PageSize;
    }
    private bool IsCurrent(SearchRequest search) => !_disposed && ReferenceEquals(_search, search);
    private void CancelDebounce()
    {
        _debounce?.Cancel();
        _debounce = null;
    }
    private void CancelSearch()
    {
        var search = _search;
        _search = null;
        if (search is null) return;
        search.Cancellation.Cancel();
        _cleanupTask = Task.WhenAll(_cleanupTask, DisposeSearchAsync(search));
    }
    private static async Task DisposeSearchAsync(SearchRequest search)
    {
        // MoveNextAsync must finish before its enumerator can be disposed.
        try { await search.FetchTask; } catch { }
        try { if (search.Enumerator is not null) await search.Enumerator.DisposeAsync(); }
        finally { search.Cancellation.Dispose(); }
    }
    private sealed class SearchRequest
    {
        public CancellationTokenSource Cancellation { get; } = new();
        public IAsyncEnumerator<VideoSearchResult>? Enumerator { get; set; }
        public Task FetchTask { get; set; } = Task.CompletedTask;
    }
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        DownloadService.DownloadsChanged -= DownloadChanged;
        Library.LibraryUpdated -= LibraryChanged;
        CancelDebounce();
        CancelSearch();
        await _cleanupTask;
    }
}
