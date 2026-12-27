using Microsoft.AspNetCore.Components;
using MusicPlayer.Models;
using MusicPlayer.Services;

namespace MusicPlayer.Components.Pages;

public partial class Home : IDisposable
{
    [Inject] private PlayerService PlayerService { get; set; } = default!;
    [Inject] private LibraryService LibraryService { get; set; } = default!;
    private bool _loading = true;
    private HomeDiscovery? _discovery;
    private PopularCollections? _popular;
    private bool _refreshing;
    private string _refreshStatus = "";
    private string _filter = string.Empty;
    private string Filter
    {
        get => _filter;
        set { _filter = value; _selectedSongIds.Clear(); ApplyFilter(); }
    }
    private List<Song> FilteredSongs = new();
    private LibraryOrder _order = LibraryOrder.Default("home");
    private void SortChanged(LibraryOrder order) { _order = order; ApplyFilter(); }
    private void ApplyFilter()
    {
        FilteredSongs = _order.Apply(LibraryService.Songs.Where(s => s.Matches(_filter))).ToList();
        _selectedSongIds.IntersectWith(FilteredSongs.Select(s => s.Id));
    }
    private readonly HashSet<string> _selectedSongIds = new();
    private bool _selectingSongs, _deleting;
    private Song[]? _pendingDelete;
    private string _deleteError = "";
    protected override async Task OnInitializedAsync()
    {
        LibraryService.LibraryUpdated += LibraryChanged;
        PlayerService.PropertyChanged += PlayerChanged;
        await LibraryService.LoadLibraryAsync();
        await PlayerService.InitializeAsync();
        _order = await LibraryService.ReadOrderAsync("home");
        ApplyFilter();
        _loading = false;
    }
    private async Task RefreshHomeAsync()
    {
        if (_loading || _refreshing || _popular is null) return;
        _refreshing = true;
        _refreshStatus = "Refreshing Home…";
        try
        {
            var ranking = _popular.RefreshAsync();
            await Task.WhenAll(ranking, _discovery?.RefreshAsync() ?? Task.CompletedTask);
            _refreshStatus = await ranking ? "Home refreshed." : "Couldn’t refresh top collections.";
        }
        finally { _refreshing = false; }
    }
    private void LibraryChanged() => _ = InvokeAsync(() =>
    {
        ApplyFilter();
        StateHasChanged();
    });
    private void PlayerChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerService.CurrentSong) or nameof(PlayerService.IsPlaying))
            _ = InvokeAsync(StateHasChanged);
    }
    private async Task PlayAndExpand(Song song)
    {
        await PlayerService.PlayFromCollectionAsync(null, song, order: _order, filter: _filter);
        PlayerService.IsPlayerExpanded = true;
    }
    private async Task PlayShelf(string? source, Song song)
    {
        await PlayerService.PlayFromCollectionAsync(source, song);
        PlayerService.IsPlayerExpanded = true;
    }
    private async Task ShuffleAll()
    {
        await PlayerService.PlayFromCollectionAsync(null, shuffle: true, order: _order);
        PlayerService.IsPlayerExpanded = PlayerService.CurrentSong is not null;
    }
    private void ToggleSong(Song song) { if (!_selectedSongIds.Add(song.Id)) _selectedSongIds.Remove(song.Id); }
    private void ToggleAllSongs()
    {
        if (_selectedSongIds.Count == FilteredSongs.Count) _selectedSongIds.Clear();
        else _selectedSongIds.UnionWith(FilteredSongs.Select(s => s.Id));
    }
    private void CancelSelection() { _selectingSongs = false; _selectedSongIds.Clear(); }
    private void AskDelete(Song song) { _pendingDelete = new[] { song }; _deleteError = ""; }
    private void AskDeleteSelected()
    {
        var songs = FilteredSongs.Where(s => _selectedSongIds.Contains(s.Id)).ToArray();
        if (songs.Length > 0) { _pendingDelete = songs; _deleteError = ""; }
    }
    private void CancelDelete() { if (!_deleting) _pendingDelete = null; }
    private async Task ConfirmDelete()
    {
        if (_deleting || _pendingDelete is null) return;
        _deleting = true; _deleteError = "";
        try
        {
            await LibraryService.DeleteSongsAsync(_pendingDelete);
            _pendingDelete = null;
            CancelSelection();
        }
        catch (Exception ex) { _deleteError = $"Could not delete the selected tracks. {ex.Message}"; }
        finally { _deleting = false; }
    }
    public void Dispose()
    {
        LibraryService.LibraryUpdated -= LibraryChanged;
        PlayerService.PropertyChanged -= PlayerChanged;
    }
}

