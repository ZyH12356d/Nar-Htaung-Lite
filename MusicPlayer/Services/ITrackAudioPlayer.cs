namespace MusicPlayer.Services;

public interface ITrackAudioPlayer : IDisposable
{
    event EventHandler? PlaybackEnded;
    event EventHandler? PlaybackFailed;
    double Duration { get; }
    double CurrentPosition { get; }
    void Play();
    void Pause();
    void Stop();
    void Seek(double seconds);
    void SetVolume(double level);
}
