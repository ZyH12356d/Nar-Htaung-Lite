using MusicPlayer.Models;

namespace MusicPlayer.Services;

// Simulates only the explicit Sync workflow. No operating-system permissions or device scans.
public sealed class LocalMusicSyncService(LibraryService library)
{
    public bool IsSupported => true;
    public bool AllowAccess { get; set; } = true;
    public void OpenSettings() { }
    public async Task<LocalMusicSyncResult> SyncAsync(CancellationToken cancellationToken = default)
    {
        await Task.Delay(350, cancellationToken);
        if (!AllowAccess) throw new LocalAudioAccessException();
        LocalAudioTrack[] tracks = [
            new("/preview/device/summer.mp3", "primary:Music", "Music", "Internal storage/Music", "Summer on the radio", "Local artist", DateTime.UtcNow.Ticks),
            new("/preview/device/memories.flac", "primary:Music", "Music", "Internal storage/Music", "မြန်မာသီချင်း အမှတ်တရ", "Device artist", DateTime.UtcNow.Ticks),
            new("/preview/device/episode.m4a", "primary:Podcasts", "Podcasts", "Internal storage/Podcasts", "A quiet conversation", "Podcast host", DateTime.UtcNow.Ticks)
        ];
        await library.SyncLocalAudioAsync(tracks, cancellationToken);
        return new(3, 2);
    }
}
