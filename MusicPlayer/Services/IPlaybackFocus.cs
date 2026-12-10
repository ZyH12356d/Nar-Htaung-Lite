namespace MusicPlayer.Services;

public enum PlaybackInterruption
{
    FocusLost,
    OutputDisconnected,
    Duck,
    RestoreVolume
}

public interface IPlaybackFocus
{
    event Action<PlaybackInterruption>? Interrupted;
    bool TryAcquire();
    void Release();
}
