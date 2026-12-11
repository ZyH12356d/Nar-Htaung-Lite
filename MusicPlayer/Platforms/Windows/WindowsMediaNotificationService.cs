using System.Diagnostics;
using System.Runtime.InteropServices;
using MusicPlayer.Services;
using global::Windows.Media;
using global::Windows.Media.Playback;

namespace MusicPlayer.Platforms.Windows;

internal sealed class WindowsMediaNotificationService(Func<PlayerService> resolvePlayer) : IMediaNotificationService
{
    private SystemMediaTransportControls? _controls;
    private double _duration;
    private double _position;

    internal void Attach(MediaPlayer player)
    {
        Detach();
        try
        {
            // Route system actions through PlayerService so Windows and the in-app queue agree.
            player.CommandManager.IsEnabled = false;
            _controls = player.SystemMediaTransportControls;
            _controls.IsPlayEnabled = true;
            _controls.IsPauseEnabled = true;
            _controls.IsPreviousEnabled = true;
            _controls.IsNextEnabled = true;
            _controls.ButtonPressed += ButtonPressed;
            _controls.PlaybackPositionChangeRequested += PositionChangeRequested;
        }
        catch (COMException ex) { Debug.WriteLine($"Could not attach Windows media controls: {ex.Message}"); }
    }

    internal void Detach()
    {
        if (_controls is not { } controls) return;
        Clear();
        _controls = null;
        try
        {
            controls.ButtonPressed -= ButtonPressed;
            controls.PlaybackPositionChangeRequested -= PositionChangeRequested;
        }
        catch (COMException ex) { Debug.WriteLine($"Could not detach Windows media controls: {ex.Message}"); }
    }

    public void UpdateMetadata(string title, string author, string thumbnailUrl, double durationSeconds)
    {
        if (_controls is not { } controls) return;
        try
        {
            _duration = durationSeconds;
            var updater = controls.DisplayUpdater;
            updater.Type = MediaPlaybackType.Music;
            updater.MusicProperties.Title = title;
            updater.MusicProperties.Artist = author;
            updater.Update();
            controls.IsEnabled = true;
            UpdateTimeline(controls);
        }
        catch (COMException ex) { Debug.WriteLine($"Could not update Windows media metadata: {ex.Message}"); }
    }

    public void UpdatePlaybackStatus(bool isPlaying, double positionSeconds)
    {
        if (_controls is not { } controls) return;
        try
        {
            _position = positionSeconds;
            controls.PlaybackStatus = isPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
            UpdateTimeline(controls);
        }
        catch (COMException ex) { Debug.WriteLine($"Could not update Windows playback status: {ex.Message}"); }
    }

    private void UpdateTimeline(SystemMediaTransportControls controls)
    {
        if (_duration <= 0) return;
        var end = TimeSpan.FromSeconds(_duration);
        controls.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
        {
            EndTime = end,
            MaxSeekTime = end,
            Position = TimeSpan.FromSeconds(Math.Clamp(_position, 0, _duration))
        });
    }

    public void Clear()
    {
        _position = _duration = 0;
        if (_controls is not { } controls) return;
        try
        {
            controls.IsEnabled = false;
            controls.PlaybackStatus = MediaPlaybackStatus.Closed;
            controls.DisplayUpdater.ClearAll();
            controls.DisplayUpdater.Update();
        }
        catch (COMException ex) { Debug.WriteLine($"Could not clear Windows media controls: {ex.Message}"); }
    }

    private void ButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        var action = args.Button switch
        {
            SystemMediaTransportControlsButton.Play => MediaPlaybackActions.Play,
            SystemMediaTransportControlsButton.Pause or SystemMediaTransportControlsButton.Stop => MediaPlaybackActions.Pause,
            SystemMediaTransportControlsButton.Previous => MediaPlaybackActions.Previous,
            SystemMediaTransportControlsButton.Next => MediaPlaybackActions.Next,
            _ => null
        };
        if (action is null) return;
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (!ReferenceEquals(_controls, sender)) return;
            try { await resolvePlayer().HandleMediaActionAsync(action); }
            catch (Exception ex) { Debug.WriteLine($"Could not handle Windows media action: {ex.Message}"); }
        });
    }

    private void PositionChangeRequested(SystemMediaTransportControls sender, PlaybackPositionChangeRequestedEventArgs args)
    {
        var seconds = args.RequestedPlaybackPosition.TotalSeconds;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (!ReferenceEquals(_controls, sender)) return;
            try { resolvePlayer().Seek(seconds); }
            catch (Exception ex) { Debug.WriteLine($"Could not handle Windows seek: {ex.Message}"); }
        });
    }
}
