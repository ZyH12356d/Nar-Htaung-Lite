using MusicPlayer.Models;

namespace MusicPlayer.Services;

public partial class LibraryService
{
    public async Task SyncLocalAudioAsync(IReadOnlyList<LocalAudioTrack> tracks, CancellationToken cancellationToken = default)
    {
        await LoadLibraryAsync();
        await _mutationLock.WaitAsync(cancellationToken);
        try
        {
            if (!string.IsNullOrEmpty(CollectionError)) throw new IOException(CollectionError);
            await _database.SyncLocalAudioAsync(tracks, cancellationToken);
            // Publish only after the whole scan commits. The queue can safely reconcile by source.
            var catalog = await _database.LoadAsync();
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                var existing = Songs.ToDictionary(s => s.Id);
                Songs.Clear();
                foreach (var saved in catalog.Songs)
                {
                    if (existing.TryGetValue(saved.Id, out var song))
                    {
                        song.DurationMs = saved.DurationMs;
                        song.Title = saved.Title;
                        song.Author = saved.Author;
                        song.LocalFolderKey = saved.LocalFolderKey;
                        Songs.Add(song);
                    }
                    else Songs.Add(saved);
                }
                PublishCollections(catalog.Collections);
                QueueChanged?.Invoke();
                LibraryUpdated?.Invoke();
            });
        }
        finally { _mutationLock.Release(); }
    }
}
