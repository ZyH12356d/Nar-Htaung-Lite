using MusicPlayer.Models;

namespace MusicPlayer.Services;

public sealed class LocalMusicSyncService(LibraryService library, ILocalAudioSource source)
{
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    public bool IsSupported => source.IsSupported;
    public void OpenSettings() => source.OpenSettings();

    public async Task<LocalMusicSyncResult> SyncAsync(CancellationToken cancellationToken = default)
    {
        if (!IsSupported) throw new NotSupportedException("Device music sync is available on Android.");
        if (!await _syncLock.WaitAsync(0, cancellationToken))
            throw new InvalidOperationException("A device music sync is already running.");
        try
        {
            var granted = false;
            await MainThread.InvokeOnMainThreadAsync(async () => { granted = await source.RequestAccessAsync(); });
            cancellationToken.ThrowIfCancellationRequested();
            if (!granted) throw new LocalAudioAccessException();
            // No catalog mutation until a complete scan succeeds. Denied/revoked access,
            // cancellation, and provider errors must not erase a previously synced library.
            var tracks = await source.ScanAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            await library.SyncLocalAudioAsync(tracks, cancellationToken);
            return new(tracks.Select(t => t.Source).Distinct().Count(), tracks.Select(t => t.FolderKey).Distinct().Count());
        }
        finally { _syncLock.Release(); }
    }
}
