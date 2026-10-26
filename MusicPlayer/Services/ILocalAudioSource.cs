using MusicPlayer.Models;

namespace MusicPlayer.Services;

public interface ILocalAudioSource
{
    bool IsSupported { get; }
    // Called only by an explicit Sync action, never by startup, playback, or a library load.
    Task<bool> RequestAccessAsync();
    Task<IReadOnlyList<LocalAudioTrack>> ScanAsync(CancellationToken cancellationToken);
    ITrackAudioPlayer CreatePlayer(string source);
    void OpenSettings();
}

public sealed class UnsupportedLocalAudioSource : ILocalAudioSource
{
    public bool IsSupported => false;
    public Task<bool> RequestAccessAsync() => Task.FromResult(false);
    public Task<IReadOnlyList<LocalAudioTrack>> ScanAsync(CancellationToken cancellationToken) =>
        throw new NotSupportedException("Device music sync is available on Android.");
    public ITrackAudioPlayer CreatePlayer(string source) => throw new NotSupportedException("This device audio source is unavailable.");
    public void OpenSettings() { }
}

public sealed class LocalAudioAccessException() : UnauthorizedAccessException(
    "Music access wasn’t allowed. Your library is unchanged. Allow music and audio access in app settings, then tap Sync again.");
