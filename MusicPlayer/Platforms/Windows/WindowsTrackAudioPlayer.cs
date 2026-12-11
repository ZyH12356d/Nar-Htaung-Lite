using MusicPlayer.Services;
using global::Windows.Media.Core;
using global::Windows.Media.Playback;
using global::Windows.Storage.Streams;

namespace MusicPlayer.Platforms.Windows;

internal sealed class WindowsTrackAudioPlayer : ITrackAudioPlayer
{
    private readonly MediaPlayer _player = new() { AudioCategory = MediaPlayerAudioCategory.Media };
    private readonly WindowsMediaNotificationService? _mediaControls;
    private readonly IRandomAccessStream _stream;
    private readonly MediaSource _source;

    public WindowsTrackAudioPlayer(Stream stream, WindowsMediaNotificationService? mediaControls)
    {
        _mediaControls = mediaControls;
        try
        {
            _stream = stream.AsRandomAccessStream();
            _source = MediaSource.CreateFromStream(_stream, string.Empty);
            _player.MediaEnded += Ended;
            _player.MediaFailed += Failed;
            _mediaControls?.Attach(_player);
            _player.Source = _source;
        }
        catch { Dispose(); throw; }
    }

    public event EventHandler? PlaybackEnded;
    public event EventHandler? PlaybackFailed;
    public double Duration => _player.PlaybackSession.NaturalDuration.TotalSeconds;
    public double CurrentPosition => _player.PlaybackSession.Position.TotalSeconds;
    public bool CanSeek => _player.PlaybackSession.CanSeek;

    public void Play() => _player.Play();
    public void Pause() => _player.Pause();
    public void Stop() { _player.Pause(); Seek(0); }
    public void Seek(double seconds)
    {
        if (CanSeek) _player.PlaybackSession.Position = TimeSpan.FromSeconds(seconds);
    }
    public void SetVolume(double level) => _player.Volume = level;

    private void Ended(MediaPlayer sender, object args) => PlaybackEnded?.Invoke(this, EventArgs.Empty);
    private void Failed(MediaPlayer sender, MediaPlayerFailedEventArgs args) => PlaybackFailed?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        _mediaControls?.Detach();
        _player.MediaEnded -= Ended;
        _player.MediaFailed -= Failed;
        _player.Dispose();
        _source?.Dispose();
        _stream?.Dispose();
    }
}
