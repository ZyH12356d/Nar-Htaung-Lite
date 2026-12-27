using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using MusicPlayer.Models;
using YoutubeExplode.Common;
using YoutubeExplode.Search;
using YoutubeExplode.Videos;

namespace MusicPlayer.Services;

public class LibraryService
{
    public ObservableCollection<Song> Songs { get; } = new(Fixtures.Songs());
    public ObservableCollection<MusicCollection> Collections { get; } = new();
    private readonly Dictionary<string, LibraryOrder> _orders = new();
    public Task<LibraryOrder> ReadOrderAsync(string view) => Task.FromResult(_orders.GetValueOrDefault(view, LibraryOrder.Default(view)));
    public Task SaveOrderAsync(string view, LibraryOrder order) { _orders[view] = order; return Task.CompletedTask; }
    public Task ToggleFavoriteAsync(Song song) { song.FavoriteAt = song.FavoriteAt > 0 ? 0 : DateTime.UtcNow.Ticks; LibraryUpdated?.Invoke(); return Task.CompletedTask; }
    public string CollectionError => "";
    public event Action? LibraryUpdated;
    public LibraryService()
    {
        Collections.Add(new MusicCollection { Id = "night", Name = "Late night", SongPaths = Songs.Take(2).Select(s => s.FilePath).ToList() });
        Collections.Add(new MusicCollection { Id = "morning", Name = "Sunday mornings", SongPaths = Songs.Skip(2).Take(2).Select(s => s.FilePath).ToList() });
        Collections.Add(new MusicCollection { Id = "travel", Name = "On the move", SongPaths = Songs.Skip(4).Take(2).Select(s => s.FilePath).ToList() });
        Collections.Add(new MusicCollection { Id = "empty", Name = "A new beginning", SongPaths = new() });
    }
    public void UseLargeFixture(int count)
    {
        count = Math.Clamp(count, 1, 5000);
        Songs.Clear();
        var covers = Enumerable.Range(0, 5).Select(Fixtures.Art).ToArray();
        for (var i = 0; i < count; i++)
            Songs.Add(new Song { Title = $"Stress track {i + 1:0000}", Author = $"Artist {i % 25 + 1}", VideoId = $"TEST{i:0000000}",
                FilePath = $"/preview/stress-{i}.m4a", ThumbnailDataUrl = covers[i % covers.Length] });
        Collections.Clear();
        Collections.Add(new MusicCollection { Id = "large", Name = "Large collection", SongPaths = Songs.Take(count / 2).Select(s => s.FilePath).ToList() });
        Collections.Add(new MusicCollection { Id = "small", Name = "Every tenth", SongPaths = Songs.Where((_, i) => i % 10 == 0).Select(s => s.FilePath).ToList() });
        LibraryUpdated?.Invoke();
    }
    public Task LoadLibraryAsync() => Task.CompletedTask;
    public Task SyncLocalAudioAsync(IReadOnlyList<LocalAudioTrack> tracks, CancellationToken cancellationToken = default)
    {
        foreach (var track in tracks)
        {
            var song = Songs.FirstOrDefault(s => s.FilePath == track.Source);
            if (song is null) { song = new Song { IsLocal = true, LocalFolderKey = track.FolderKey, FilePath = track.Source, Title = track.Title, Author = track.Author }; Songs.Add(song); }
            var folder = Collections.FirstOrDefault(c => c.FolderKey == track.FolderKey);
            if (folder is null) { folder = new MusicCollection { Name = track.FolderName, FolderKey = track.FolderKey, FolderPath = track.FolderPath }; Collections.Add(folder); }
            if (!folder.SongPaths.Contains(song.FilePath)) folder.SongPaths.Add(song.FilePath);
        }
        LibraryUpdated?.Invoke();
        return Task.CompletedTask;
    }
    public IEnumerable<Song> GetCollectionSongs(string? id) => id is null ? Songs : ListeningLibrary.IsBuiltIn(id) ? ListeningLibrary.Tracks(Songs, id) : Songs.Where(s => Collections.FirstOrDefault(c => c.Id == id)?.SongPaths.Contains(s.FilePath) == true);
    public Task<MusicCollection> CreateCollectionAsync(string name, IEnumerable<string> paths)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 60) throw new ArgumentException("Use a collection name between 1 and 60 characters.");
        if (Collections.Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("You already have a collection with that name.");
        var collection = new MusicCollection { Name = name, SongPaths = paths.Distinct().ToList() };
        Collections.Add(collection); LibraryUpdated?.Invoke(); return Task.FromResult(collection);
    }
    public Task AddSongsToCollectionAsync(string id, IEnumerable<string> paths) { var c = Collections.Single(c => c.Id == id); c.SongPaths = c.SongPaths.Concat(paths).Distinct().ToList(); LibraryUpdated?.Invoke(); return Task.CompletedTask; }
    public Task RemoveSongFromCollectionAsync(string id, string path) => RemoveSongsFromCollectionAsync(id, new[] { path });
    public Task RemoveSongsFromCollectionAsync(string id, IEnumerable<string> paths)
    {
        var selected = paths.ToHashSet();
        Collections.Single(c => c.Id == id).SongPaths.RemoveAll(selected.Contains);
        LibraryUpdated?.Invoke(); return Task.CompletedTask;
    }
    public Task DeleteSongAsync(Song song) => DeleteSongsAsync(new[] { song });
    public Task DeleteSongsAsync(IEnumerable<Song> songs)
    {
        var ids = songs.Select(s => s.Id).ToHashSet();
        foreach (var song in Songs.Where(s => ids.Contains(s.Id)).ToArray())
        { Songs.Remove(song); foreach (var c in Collections) c.SongPaths.Remove(song.FilePath); }
        LibraryUpdated?.Invoke(); return Task.CompletedTask;
    }
    public async Task DeleteCollectionsAsync(IEnumerable<string> collectionIds, bool deleteSongs, IEnumerable<string>? confirmedSongIds = null)
    {
        var ids = collectionIds.ToHashSet();
        var collections = Collections.Where(c => ids.Contains(c.Id)).ToArray();
        var paths = collections.SelectMany(c => c.SongPaths).ToHashSet();
        var confirmed = confirmedSongIds?.ToHashSet();
        if (deleteSongs) await DeleteSongsAsync(Songs.Where(s => paths.Contains(s.FilePath) && (confirmed is null || confirmed.Contains(s.Id))).ToArray());
        foreach (var collection in collections) Collections.Remove(collection);
        LibraryUpdated?.Invoke();
    }
    public void Clear() { Songs.Clear(); Collections.Clear(); LibraryUpdated?.Invoke(); }
}
public class PlayerService : INotifyPropertyChanged, IDisposable
{
    public string PlaybackError => "";
    private readonly LibraryService _library;
    private Song? _song;
    private bool _playing = true, _expanded;
    private readonly PlaybackQueue _queue = new();
    private double _position = 62;
    public IReadOnlyList<Song> Playlist { get; private set; } = Array.Empty<Song>();
    public string? ActiveCollectionId { get; private set; }
    public string ActiveCollectionName => ActiveCollectionId is null ? "All music" : ListeningLibrary.IsBuiltIn(ActiveCollectionId) ? ListeningLibrary.Name(ActiveCollectionId) : _library.Collections.FirstOrDefault(c => c.Id == ActiveCollectionId)?.Name ?? "Collection";
    public Song? CurrentSong { get => _song; private set { _song = value; Changed(); } }
    public bool IsPlaying { get => _playing; set { _playing = value; Changed(); } }
    public bool IsShuffle => _queue.Shuffle;
    public RepeatMode Repeat => _queue.Repeat;
    public IReadOnlyList<PlaybackEntry> Upcoming => _queue.Upcoming;
    public bool CanSeek => true;
    public bool IsPlayerExpanded { get => _expanded; set { _expanded = value; Changed(); } }
    public double Duration => 243;
    public double CurrentPosition { get => _position; private set { _position = value; Changed(); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    public PlayerService(LibraryService library) { _library = library; ReplaceQueue(); _song = Playlist.FirstOrDefault(); _queue.Start(Playlist, _song, false); library.LibraryUpdated += LibraryChanged; }
    public Task InitializeAsync() => Task.CompletedTask;
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
    private void ReplaceQueue()
    {
        if (ActiveCollectionId is not null && !ListeningLibrary.IsBuiltIn(ActiveCollectionId) && !_library.Collections.Any(c => c.Id == ActiveCollectionId)) ActiveCollectionId = null;
        Playlist = _library.GetCollectionSongs(ActiveCollectionId).ToList().AsReadOnly();
        Changed(nameof(Playlist)); Changed(nameof(ActiveCollectionId)); Changed(nameof(ActiveCollectionName));
    }
    private void Reconcile(bool selectFirst)
    {
        if (Playlist.Any(s => s.FilePath == CurrentSong?.FilePath)) return;
        if (CurrentSong is null && !selectFirst) return;
        CurrentSong = Playlist.FirstOrDefault(); CurrentPosition = 0;
        if (CurrentSong is null) { IsPlaying = false; IsPlayerExpanded = false; }
    }
    private void LibraryChanged() { ReplaceQueue(); _queue.Reconcile(Playlist, _library.Songs); Reconcile(false); Changed(nameof(Upcoming)); }
    public Task SelectCollectionAsync(string? id) { ActiveCollectionId = id; ReplaceQueue(); Reconcile(true); _queue.Start(Playlist, CurrentSong, IsShuffle); Changed(nameof(Upcoming)); return Task.CompletedTask; }
    public Task PlayFromCollectionAsync(string? id, Song? song = null, bool shuffle = false, LibraryOrder? order = null, string? filter = null)
    {
        ActiveCollectionId = id; ReplaceQueue();
        if (!string.IsNullOrEmpty(filter)) Playlist = Playlist.Where(s => s.Matches(filter)).ToArray();
        if (order is { } sort) Playlist = sort.Apply(Playlist).ToArray();
        var selected = song is not null ? Playlist.FirstOrDefault(s => s.FilePath == song.FilePath) : Playlist.Count == 0 ? null : Playlist[shuffle ? Random.Shared.Next(Playlist.Count) : 0];
        _queue.Start(Playlist, selected, shuffle); Changed(nameof(IsShuffle)); Changed(nameof(Upcoming));
        if (selected is null) { Reconcile(true); return Task.CompletedTask; }
        return PlaySong(selected);
    }
    public Task PlaySong(Song song)
    {
        var member = Playlist.FirstOrDefault(s => s.FilePath == song.FilePath);
        if (member is not null) { CurrentSong = member; IsPlaying = true; CurrentPosition = 0; }
        return Task.CompletedTask;
    }
    public Task TogglePlayPause() { if (CurrentSong is not null) IsPlaying = !IsPlaying; return Task.CompletedTask; }
    public Task EnqueueAsync(Song song, bool next)
    {
        _queue.Enqueue(song, next);
        CurrentSong ??= _queue.Current?.Song;
        Changed(nameof(Upcoming));
        return Task.CompletedTask;
    }
    public Task MoveUpcoming(Guid id, Guid to) { _queue.Move(id,to); Changed(nameof(Upcoming)); return Task.CompletedTask; }
    public Task RemoveUpcoming(Guid id) { _queue.Remove(id); Changed(nameof(Upcoming)); return Task.CompletedTask; }
    public Task ClearUpcoming() { _queue.ClearUpcoming(); Changed(nameof(Upcoming)); return Task.CompletedTask; }
    public Task ToggleShuffle() { _queue.ToggleShuffle(); Changed(nameof(IsShuffle)); Changed(nameof(Upcoming)); return Task.CompletedTask; }
    public Task CycleRepeat() { _queue.CycleRepeat(); Changed(nameof(Repeat)); Changed(nameof(Upcoming)); return Task.CompletedTask; }
    public Task PlayNext() => PlayEntry(_queue.Advance());
    public Task PlayPrevious() => PlayEntry(_queue.Previous());
    public Task PlayUpcoming(PlaybackEntry entry) => PlayEntry(_queue.Advance(entry));
    private Task PlayEntry(Song? song)
    {
        Changed(nameof(Upcoming));
        if (song is not null) { CurrentSong = song; IsPlaying = true; CurrentPosition = 0; }
        return Task.CompletedTask;
    }
    public void Seek(double value) => CurrentPosition = value;
    public void Dispose() => _library.LibraryUpdated -= LibraryChanged;
}
public class DownloadService
{
    private readonly LibraryService _library;
    public ObservableCollection<DownloadItem> Downloads { get; } = new();
    public event Action? DownloadsChanged;
    public int ActiveDownloadCount => Downloads.Count(d => d.IsPending);
    public string NotificationWarning => string.Empty;
    public void RefreshPreview() => DownloadsChanged?.Invoke();
    public DownloadService(LibraryService library)
    {
        _library = library;
        var songs = Fixtures.Songs();
        for (var i = 0; i < 6; i++)
            Downloads.Add(new DownloadItem { Title = songs[i].Title, Author = songs[i].Author, ThumbnailUrl = songs[i].ArtworkSource, VideoId = "jNQXAC9IVRw", Progress = i == 0 ? 63 : i == 4 ? 38 : 0, Status = i switch { 0 => DownloadStatus.Downloading, 1 => DownloadStatus.Completed, 2 => DownloadStatus.Waiting, 3 => DownloadStatus.Failed, 4 => DownloadStatus.Paused, _ => DownloadStatus.Cancelled }, ErrorMessage = i == 3 ? "Getting audio streams: This video is unavailable. Try another track or retry later." : "" });
    }
    public void ClearHistory() { foreach (var d in Downloads.Where(d => !d.IsPending).ToList()) Downloads.Remove(d); DownloadsChanged?.Invoke(); }
    public void Pause(DownloadItem item) { if (item.CanPause) item.Status = DownloadStatus.Paused; DownloadsChanged?.Invoke(); }
    public void Resume(DownloadItem item) { if (item.CanResume) item.Status = DownloadStatus.Waiting; DownloadsChanged?.Invoke(); }
    public void Cancel(DownloadItem item) { if (item.CanCancel) { item.Status = DownloadStatus.Cancelled; item.Progress = 0; } DownloadsChanged?.Invoke(); }
    public void PauseAll() { foreach (var item in Downloads.Where(d => d.CanPause).ToArray()) Pause(item); }
    public void ResumeAll() { foreach (var item in Downloads.Where(d => d.CanResume).ToArray()) Resume(item); }
    public void CancelAll() { foreach (var item in Downloads.Where(d => d.CanCancel).ToArray()) Cancel(item); }
    public void Retry(DownloadItem item) { item.Status = DownloadStatus.Waiting; item.ErrorMessage = ""; DownloadsChanged?.Invoke(); }
    public Task<int> EnqueueAsync(IVideo video, IEnumerable<string>? collectionIds = null) => EnqueueManyAsync(new[] { video }, collectionIds);
    public Task<int> EnqueueManyAsync(IEnumerable<IVideo> videos, IEnumerable<string>? collectionIds = null) =>
        Task.FromResult(EnqueueTracks(videos.Select(video => (video.Id.Value, video.Title, video.Author.ChannelTitle)),
            collectionIds?.ToArray() ?? Array.Empty<string>()));

    public async Task<DownloadEnqueueResult> EnqueueSharedAsync(IEnumerable<string> videoIds,
        IReadOnlyDictionary<string, IVideo> knownVideos, IEnumerable<string>? collectionIds = null,
        Func<string, Task>? onFirstSaved = null)
    {
        var ids = videoIds.Distinct().ToArray();
        var destinations = collectionIds?.ToArray() ?? Array.Empty<string>();
        var saved = _library.Songs.Where(song => ids.Contains(song.VideoId))
            .DistinctBy(song => song.VideoId).ToDictionary(song => song.VideoId);
        if (saved.Count > 0)
            foreach (var destination in destinations)
                await _library.AddSongsToCollectionAsync(destination, saved.Values.Select(song => song.FilePath));
        var added = EnqueueTracks(ids.Where(id => !saved.ContainsKey(id)).Select(id =>
        {
            var video = knownVideos.GetValueOrDefault(id);
            return (id, video?.Title ?? "Shared track", video?.Author.ChannelTitle ?? string.Empty);
        }), destinations);
        return new(added, saved.Count, ids.Length - saved.Count - added);
    }

    private int EnqueueTracks(IEnumerable<(string Id, string Title, string Author)> tracks, IReadOnlyList<string> destinations)
    {
        var added = 0;
        foreach (var track in tracks.DistinctBy(t => t.Id))
        {
            if (Downloads.FirstOrDefault(d => d.VideoId == track.Id && d.IsPending) is { } active)
            {
                active.CollectionIds = active.CollectionIds.Concat(destinations).Distinct().ToArray();
                continue;
            }
            Downloads.Insert(0, new DownloadItem { VideoId = track.Id, Title = track.Title, Author = track.Author, CollectionIds = destinations, Status = DownloadStatus.Waiting });
            added++;
        }
        DownloadsChanged?.Invoke();
        return added;
    }
}
public static class Fixtures
{
    public static List<Song> Songs() =>
    [
        Song("Midnight on the way home", "The Quiet Hours", 0),
        Song("Rain over Yangon", "Sunday Collective", 1),
        Song("အမှတ်တရညများ", "ကိုယ်ပိုင်သံစဉ်", 2),
        Song("Everything in its right place — the long way around (Acoustic Session)", "The Quiet Hours", 3),
        Song("A little closer", "Sunday Collective", 4),
        new Song { Title = "An old favorite", Author = "Unknown artist", FilePath = "/preview/old.m4a" },
        Song("Still, the morning comes", "The Quiet Hours", 2)
    ];
    private static Song Song(string title, string author, int tone) => new() { Title = title, Author = author, VideoId = $"DEMO{tone}{title.Length:000000}", FilePath = $"/preview/{tone}-{title}.m4a", ThumbnailDataUrl = Art(tone) };
    public static string Art(int tone)
    {
        string[] sky = ["#d79b72", "#46747a", "#9ba09c", "#6e6682", "#b7b887"];
        string[] hill = ["#493f3b", "#193d41", "#3c4b43", "#292a45", "#506248"];
        var svg = $"<svg xmlns='http://www.w3.org/2000/svg' width='500' height='500' viewBox='0 0 500 500'><defs><linearGradient id='a' x2='.4' y2='1'><stop stop-color='{sky[tone]}'/><stop offset='1' stop-color='{hill[tone]}'/></linearGradient><filter id='n'><feTurbulence baseFrequency='.7' numOctaves='3' stitchTiles='stitch'/><feColorMatrix type='saturate' values='0'/></filter></defs><rect width='500' height='500' fill='url(#a)'/><circle cx='{340-tone*28}' cy='160' r='72' fill='#f4dab3' opacity='.65'/><path d='M0 365 155 215 325 390 455 295 500 330V500H0Z' fill='{hill[tone]}' opacity='.8'/><path d='M0 425Q130 330 280 440T500 390V500H0Z' fill='#172c29' opacity='.7'/><rect width='500' height='500' filter='url(#n)' opacity='.045'/><path d='M35 36h430M35 464h430' stroke='#ffffff25'/><text x='36' y='443' fill='#f6f0df' font-family='sans-serif' font-size='12' letter-spacing='5'>NAR HTAUNG / SESSIONS</text></svg>";
        return "data:image/svg+xml;base64," + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(svg));
    }
}
