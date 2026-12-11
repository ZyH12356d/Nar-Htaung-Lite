using Plugin.Maui.Audio;

namespace MusicPlayer.Services;

internal sealed class PluginTrackAudioPlayer : ITrackAudioPlayer
{
    private readonly IAudioPlayer _player;
    public PluginTrackAudioPlayer(IAudioPlayer player) { _player = player; _player.PlaybackEnded += Ended; }
    public event EventHandler? PlaybackEnded;
    public event EventHandler? PlaybackFailed { add { } remove { } }
    private void Ended(object? sender, EventArgs args) => PlaybackEnded?.Invoke(this, args);
    public double Duration => _player.Duration;
    public double CurrentPosition => _player.CurrentPosition;
    public bool CanSeek => _player.CanSeek;
    public void Play() => _player.Play();
    public void Pause() => _player.Pause();
    public void Stop() => _player.Stop();
    public void Seek(double seconds) => _player.Seek(seconds);
    public void SetVolume(double level) => _player.Volume = level;
    public void Dispose() { _player.PlaybackEnded -= Ended; _player.Dispose(); }
}
