using MusicPlayer.Models;

namespace MusicPlayer.Services;

public partial class LibraryService
{
    public Task DeleteSongsAsync(IEnumerable<Song> songs) =>
        DeleteItemsAsync(songs.Select(s => s.Id).ToHashSet(), new HashSet<string>(), false, null);

    // A dialog can bound deletion to the songs it showed. Downloads added while it is open stay safe.
    public Task DeleteCollectionsAsync(IEnumerable<string> collectionIds, bool deleteSongs,
        IEnumerable<string>? confirmedSongIds = null) =>
        DeleteItemsAsync(new HashSet<string>(), collectionIds.ToHashSet(), deleteSongs, confirmedSongIds?.ToHashSet());

    private async Task DeleteItemsAsync(HashSet<string> songIds, HashSet<string> collectionIds,
        bool deleteCollectionSongs, HashSet<string>? confirmedSongIds)
    {
        await LoadLibraryAsync();
        await _mutationLock.WaitAsync();
        try
        {
            if (collectionIds.Count > 0 && !string.IsNullOrEmpty(CollectionError))
                throw new IOException(CollectionError);
            var targets = await MainThread.InvokeOnMainThreadAsync(() =>
            {
                var collections = Collections.Where(c => collectionIds.Contains(c.Id)).ToArray();
                var memberPaths = deleteCollectionSongs ? collections.SelectMany(c => c.SongPaths).ToHashSet() : new();
                var songs = Songs.Where(s => songIds.Contains(s.Id) ||
                    (memberPaths.Contains(s.FilePath) && (confirmedSongIds is null || confirmedSongIds.Contains(s.Id)))).ToArray();
                return (Collections: collections, Songs: songs);
            });
            if (targets.Songs.Length == 0 && targets.Collections.Length == 0) return;
            var staged = new List<(string Original, string Temporary)>();
            try
            {
                await Task.Run(() =>
                {
                    foreach (var song in targets.Songs)
                    {
                        if (song.IsLocal) continue;
                        if (!File.Exists(song.FilePath)) continue;
                        var temporary = AudioFilePaths.CreateDeletionPath(song.FilePath);
                        File.Move(song.FilePath, temporary);
                        staged.Add((song.FilePath, temporary));
                    }
                });
                await _database.DeleteItemsAsync(targets.Songs.Select(s => s.Id).ToArray(),
                    targets.Collections.Select(c => c.Id).ToArray());
            }
            catch (Exception failure)
            {
                var restoreFailures = await Task.Run(() =>
                {
                    var failures = new List<Exception>();
                    foreach (var file in staged.AsEnumerable().Reverse())
                    {
                        try { File.Move(file.Temporary, file.Original); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failures.Add(ex); }
                    }
                    return failures;
                });
                if (restoreFailures.Count > 0)
                    throw new AggregateException("Deletion failed. Some staged audio will be recovered when the app restarts.",
                        new[] { failure }.Concat(restoreFailures));
                throw;
            }
            var retainedCovers = await MainThread.InvokeOnMainThreadAsync(() =>
            {
                var deletedPaths = targets.Songs.Select(s => s.FilePath).ToHashSet();
                foreach (var song in targets.Songs) Songs.Remove(song);
                foreach (var collection in targets.Collections) Collections.Remove(collection);
                foreach (var collection in Collections) collection.SongPaths.RemoveAll(deletedPaths.Contains);
                RebuildCollectionIndex();
                QueueChanged?.Invoke();
                LibraryUpdated?.Invoke();
                return Songs.Select(s => s.ThumbnailPath).ToHashSet();
            });
            await Task.Run(() =>
            {
                foreach (var path in staged.Select(f => f.Temporary).Concat(targets.Songs
                    .Select(s => s.ThumbnailPath).Where(path => ArtworkFiles.IsManagedPath(_root, path) && !retainedCovers.Contains(path))).Distinct())
                {
                    try { File.Delete(path); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { Console.WriteLine($"Could not remove a deleted track's files: {ex.Message}"); }
                }
            });
        }
        finally { _mutationLock.Release(); }
    }
}
