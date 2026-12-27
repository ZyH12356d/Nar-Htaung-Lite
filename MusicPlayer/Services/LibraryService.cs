using System.Collections.ObjectModel;
using MusicPlayer.Models;

namespace MusicPlayer.Services;

public partial class LibraryService
{
    private readonly CoverArtService _coverArt;
    private readonly string _root;
    private readonly LibraryDatabase _database;
    private readonly SemaphoreSlim _mutationLock = new(1, 1);
    private readonly object _initializationLock = new();
    private Task? _loadTask, _artworkRepairTask;

    public LibraryService(CoverArtService coverArt)
    {
        _coverArt = coverArt;
        _root = FileSystem.AppDataDirectory;
        _database = new LibraryDatabase(_root);
    }

    // Lightweight metadata only. Artwork bytes are served from disk when a visible image requests them.
    public ObservableCollection<Song> Songs { get; } = new();
    public event Action? LibraryUpdated;
    public event Action? QueueChanged;
    public event Action<Song>? ArtworkUpdated;

    internal LibraryDatabase Database => _database;

    public async Task<LibraryOrder> ReadOrderAsync(string view)
    {
        await LoadLibraryAsync();
        var value = await _database.ReadSettingAsync("sort/" + view);
        var parts = value?.Split('/');
        return parts is { Length: 2 } && Enum.TryParse<SongSort>(parts[0], out var key) && Enum.IsDefined(key)
            && bool.TryParse(parts[1], out var descending) ? new(key, descending) : LibraryOrder.Default(view);
    }

    public Task SaveOrderAsync(string view, LibraryOrder order) =>
        _database.SaveSettingAsync("sort/" + view, $"{order.Key}/{order.Descending}");

    public Task ToggleFavoriteAsync(Song song) => UpdateListeningAsync(song.Id, true);
    internal Task MarkPlayedAsync(string id) => UpdateListeningAsync(id, false);
    private async Task UpdateListeningAsync(string id, bool favorite)
    {
        await LoadLibraryAsync();
        await _mutationLock.WaitAsync();
        try
        {
            var song = await MainThread.InvokeOnMainThreadAsync(() => Songs.FirstOrDefault(s => s.Id == id));
            if (song is null) return;
            var value = favorite && song.FavoriteAt > 0 ? 0 : DateTime.UtcNow.Ticks;
            if (favorite) await _database.SaveFavoriteAsync(id, value);
            else await _database.SaveListenAsync(id, value);
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (favorite) song.FavoriteAt = value;
                else song.LastPlayedAt = value;
                QueueChanged?.Invoke();
                LibraryUpdated?.Invoke();
            });
        }
        finally { _mutationLock.Release(); }
    }

    internal async Task StoreDurationsAsync(List<(string Id, long Ms)> values)
    {
        if (values.Count == 0) return;
        await _mutationLock.WaitAsync();
        try
        {
            await _database.SaveDurationsAsync(values);
            var found = values.ToDictionary(x => x.Id, x => x.Ms);
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                foreach (var song in Songs)
                    if (song.DurationMs == 0 && found.TryGetValue(song.Id, out var ms)) song.DurationMs = ms;
                LibraryUpdated?.Invoke();
            });
        }
        finally { _mutationLock.Release(); }
    }

    public Task LoadLibraryAsync()
    {
        lock (_initializationLock) return _loadTask ??= LoadCoreAsync();
    }

    private async Task LoadCoreAsync()
    {
        var catalog = await _database.LoadAsync();
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            Songs.Clear();
            foreach (var song in catalog.Songs) Songs.Add(song);
            PublishCollections(catalog.Collections);
            CollectionError = catalog.CollectionError;
            LibraryUpdated?.Invoke();
        });
        _ = RefreshArtworkAsync();
    }

    public async Task CacheArtworkAsync(Song song, CoverArt artwork)
    {
        song.ThumbnailPath = await ArtworkFiles.WriteAsync(_root, song, artwork);
        song.ThumbnailDataUrl = "";
    }

    public Task RefreshArtworkAsync()
    {
        lock (_initializationLock)
            return _artworkRepairTask is { IsCompleted: false } ? _artworkRepairTask : _artworkRepairTask = RepairArtworkAsync();
    }

    private async Task RepairArtworkAsync()
    {
        try
        {
            var snapshot = await MainThread.InvokeOnMainThreadAsync(() => Songs.ToList());
            foreach (var batch in snapshot.Where(s => !s.IsLocal && s.DurationMs == 0).Chunk(64))
            {
                var durations = await Task.Run(() =>
                {
                    var found = new List<(string, long)>();
                    foreach (var track in batch)
                    {
                        try
                        {
                            using var file = TagLib.File.Create(track.FilePath);
                            var ms = (long)file.Properties.Duration.TotalMilliseconds;
                            if (ms > 0) found.Add((track.Id, ms));
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TagLib.CorruptFileException or TagLib.UnsupportedFormatException) { }
                    }
                    return found;
                });
                await StoreDurationsAsync(durations);
            }
            // Checking the local cache stays off the UI thread. Existing covers aren't loaded into memory.
            var missing = await Task.Run(() => snapshot.Where(s => !s.IsLocal && (
                !ArtworkFiles.IsManagedPath(_root, s.ThumbnailPath) || !File.Exists(s.ThumbnailPath))).ToList());
            var pendingUiUpdate = 0;
            foreach (var song in missing)
            {
                CoverArt? artwork = await Task.Run(() =>
                {
                    try
                    {
                        using var audio = TagLib.File.Create(song.FilePath);
                        var picture = audio.Tag.Pictures.FirstOrDefault();
                        return picture is null ? null : CoverArtService.FromBytes(picture.Data.Data);
                    }
                    catch { return null; }
                });
                artwork ??= await _coverArt.GetAsync(song.VideoId, new[] { song.ThumbnailUrl });
                if (artwork is null) continue;

                await _mutationLock.WaitAsync();
                try
                {
                    if (!await MainThread.InvokeOnMainThreadAsync(() => Songs.Contains(song)) ||
                        !await Task.Run(() => File.Exists(song.FilePath))) continue;
                    var repaired = new Song { Id = song.Id, FilePath = song.FilePath, VideoId = song.VideoId };
                    await CacheArtworkAsync(repaired, artwork);
                    if (!await _database.UpdateArtworkAsync(repaired)) continue;
                    await MainThread.InvokeOnMainThreadAsync(() =>
                    {
                        song.ThumbnailPath = repaired.ThumbnailPath;
                        song.ThumbnailRevision = repaired.ThumbnailRevision;
                        ArtworkUpdated?.Invoke(song);
                    });
                    if (++pendingUiUpdate >= 16)
                    {
                        await MainThread.InvokeOnMainThreadAsync(() => LibraryUpdated?.Invoke());
                        pendingUiUpdate = 0;
                    }
                }
                catch (Exception ex) { Console.WriteLine($"Could not repair cover for {song.Title}: {ex.Message}"); }
                finally { _mutationLock.Release(); }
            }
            if (pendingUiUpdate > 0) await MainThread.InvokeOnMainThreadAsync(() => LibraryUpdated?.Invoke());
        }
        catch (Exception ex) { Console.WriteLine($"Could not repair cover artwork: {ex.Message}"); }
    }

    public async Task AddSongAsync(Song song)
    {
        await LoadLibraryAsync();
        await _mutationLock.WaitAsync();
        try
        {
            await ArtworkFiles.PrepareLegacyAsync(_root, song);
            song.ThumbnailDataUrl = "";
            if (song.AddedAtUtcTicks <= 0) song.AddedAtUtcTicks = DateTime.UtcNow.Ticks;
            await _database.SaveSongAsync(song);
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                var existing = Songs.FirstOrDefault(s => s.FilePath == song.FilePath);
                if (existing is not null)
                {
                    song.FavoriteAt = existing.FavoriteAt;
                    song.LastPlayedAt = existing.LastPlayedAt;
                    if (song.DurationMs == 0) song.DurationMs = existing.DurationMs;
                    Songs.Remove(existing);
                }
                Songs.Insert(0, song);
                RebuildCollectionIndex();
                QueueChanged?.Invoke();
                LibraryUpdated?.Invoke();
            });
        }
        finally { _mutationLock.Release(); }
    }

    public Task DeleteSongAsync(Song song) => DeleteSongsAsync(new[] { song });
}
