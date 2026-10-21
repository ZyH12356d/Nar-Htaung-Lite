using YoutubeExplode.Playlists;

namespace MusicPlayer.Components.Pages.Search;

public partial class Search
{
    private Playlist? _playlist;
    private List<PlaylistVideo> _playlistVideos = new();
    private readonly HashSet<string> _selectedPlaylistVideos = new();
    private bool _savePlaylistCollection = true, _isAddingPlaylist;
    private string _playlistCollectionName = string.Empty, _playlistNotice = string.Empty;
    private string _playlistAvailability = string.Empty;
    private int _visiblePlaylistTracks = PlaylistPageSize;
    private const int PlaylistPageSize = 50;

    private static Uri? YouTubeLink(string input)
    {
        var value = input.Trim();
        if (!value.Contains("://", StringComparison.Ordinal)) value = "https://" + value;
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            uri.Scheme is "https" or "http" &&
            (uri.Host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase)) ? uri : null;
    }

    private static bool IsPlaylistLink(string input) => YouTubeLink(input) is { } uri &&
        (uri.AbsolutePath.TrimEnd('/').Equals("/playlist", StringComparison.OrdinalIgnoreCase) ||
         uri.Query.TrimStart('?').Split('&').Any(part => part.StartsWith("list=", StringComparison.OrdinalIgnoreCase)));

    private static PlaylistId? TryGetPlaylistId(string input)
    {
        if (YouTubeLink(input) is not { } uri) return null;
        // Short share URLs can also carry a playlist. Parse the list value independently of the host/path.
        var parameter = uri.Query.TrimStart('?').Split('&')
            .FirstOrDefault(part => part.StartsWith("list=", StringComparison.OrdinalIgnoreCase));
        return parameter is null ? null : PlaylistId.TryParse(Uri.UnescapeDataString(parameter[5..]));
    }

    private void ResetPlaylist()
    {
        _playlist = null;
        _playlistVideos.Clear();
        _selectedPlaylistVideos.Clear();
        _playlistNotice = string.Empty;
        _playlistAvailability = string.Empty;
        _playlistCollectionName = string.Empty;
        _savePlaylistCollection = true;
        _visiblePlaylistTracks = PlaylistPageSize;
    }

    private async Task LoadPlaylistAsync(SearchRequest search, PlaylistId id)
    {
        // Metadata and every continuation page stay off the UI thread. Publish only a complete preview.
        var loaded = await Task.Run(() => Services.PlaylistReader.ReadAsync(Youtube, PlaylistHttp, id,
            search.Cancellation.Token), search.Cancellation.Token);
        if (!IsCurrent(search)) return;
        _playlist = loaded.Playlist;
        _playlistVideos = loaded.Videos;
        _selectedPlaylistVideos.UnionWith(loaded.Videos.Select(v => v.Id.Value));
        _playlistAvailability = loaded.IsMix
            ? $"YouTube Mix · Showing up to {Services.PlaylistReader.MixTrackLimit} tracks. Recommendations can change. " : string.Empty;
        if (loaded.SkippedCount > 0) _playlistAvailability += $"Skipped {loaded.SkippedCount} unavailable entries.";
        var name = loaded.Playlist.Title.Trim();
        _playlistCollectionName = string.IsNullOrEmpty(name) ? "YouTube playlist" : name[..Math.Min(name.Length, 60)];
    }

    private void TogglePlaylistTrack(string id)
    {
        if (!_selectedPlaylistVideos.Add(id)) _selectedPlaylistVideos.Remove(id);
        _playlistNotice = string.Empty;
    }

    private void ToggleAllPlaylistTracks()
    {
        if (_selectedPlaylistVideos.Count == _playlistVideos.Count) _selectedPlaylistVideos.Clear();
        else _selectedPlaylistVideos.UnionWith(_playlistVideos.Select(v => v.Id.Value));
        _playlistNotice = string.Empty;
    }

    private async Task DownloadPlaylistAsync()
    {
        if (_isAddingPlaylist || _playlist is null || _selectedPlaylistVideos.Count == 0) return;
        var selected = _playlistVideos.Where(v => _selectedPlaylistVideos.Contains(v.Id.Value)).ToArray();
        _isAddingPlaylist = true;
        _error = _playlistNotice = string.Empty;
        try
        {
            var destinations = Array.Empty<string>();
            if (_savePlaylistCollection)
            {
                var name = _playlistCollectionName.Trim();
                if (name.Length is < 1 or > 60) throw new ArgumentException("Use a collection name between 1 and 60 characters.");
                var collection = Library.Collections.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    ?? await Library.CreateCollectionAsync(name, Array.Empty<string>());
                destinations = new[] { collection.Id };
            }
            var added = await DownloadService.EnqueueManyAsync(selected, destinations);
            _playlistNotice = added == 0
                ? "All selected tracks are already saved or queued. Your collection selection has been applied."
                : $"Added {added} {(added == 1 ? "track" : "tracks")} to Downloads. Already saved or queued tracks were reused.";
        }
        catch (Exception ex) { _error = $"The playlist couldn’t be added. Some tracks may already be queued. {ex.Message}"; }
        finally { _isAddingPlaylist = false; }
    }
}
