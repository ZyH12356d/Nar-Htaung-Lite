using Android.Media;
using MusicPlayer.Services;

namespace MusicPlayer.Platforms.Android;

internal sealed class AndroidDeviceAudioPlayer : ITrackAudioPlayer
{
    private readonly MediaPlayer _player = new();
    private bool _disposed;
    public AndroidDeviceAudioPlayer(string source)
    {
        try
        {
            using var attributes = new AudioAttributes.Builder();
            _player.SetAudioAttributes(attributes.SetUsage(AudioUsageKind.Media)!.SetContentType(AudioContentType.Music)!.Build());
            _player.SetDataSource(global::Android.App.Application.Context, global::Android.Net.Uri.Parse(source)!);
            _player.Prepare();
            _player.Completion += Ended;
            _player.Error += Failed;
        }
        catch { _player.Dispose(); throw; }
    }
    public event EventHandler? PlaybackEnded;
    public event EventHandler? PlaybackFailed;
    public double Duration => Math.Max(0, _player.Duration) / 1000d;
    public double CurrentPosition => Math.Max(0, _player.CurrentPosition) / 1000d;
    private void Ended(object? sender, EventArgs args) => PlaybackEnded?.Invoke(this, args);
    private void Failed(object? sender, MediaPlayer.ErrorEventArgs args) { args.Handled = true; PlaybackFailed?.Invoke(this, EventArgs.Empty); }
    public void Play() => _player.Start();
    public void Pause() => _player.Pause();
    public void Stop()
    {
        if (_disposed) return;
        try { _player.Pause(); _player.SeekTo(0); }
        catch (Java.Lang.IllegalStateException) { /* A decoder failure can leave MediaPlayer in its error state. */ }
    }
    public void Seek(double seconds) => _player.SeekTo((int)Math.Clamp(seconds * 1000, 0, int.MaxValue));
    public void SetVolume(double level) => _player.SetVolume((float)level, (float)level);
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _player.Completion -= Ended;
        _player.Error -= Failed;
        _player.Release();
        _player.Dispose();
    }
}
