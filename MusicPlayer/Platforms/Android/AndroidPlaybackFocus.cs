using Android.Content;
using Android.Media;
using Android.OS;
using MusicPlayer.Services;

namespace MusicPlayer.Platforms.Android;

internal sealed class AndroidPlaybackFocus : IPlaybackFocus, IDisposable
{
    private readonly Context _context = Platform.AppContext;
    private readonly AudioManager? _manager = Platform.AppContext.GetSystemService(Context.AudioService) as AudioManager;
    private readonly Handler _mainHandler = new(Looper.MainLooper!);
    private FocusListener? _listener;
    private AudioFocusRequestClass? _request;
    private NoisyReceiver? _receiver;

    public event Action<PlaybackInterruption>? Interrupted;

    public bool TryAcquire()
    {
        if (_listener is not null) return true;
        if (_manager is null) return false;

        var listener = new FocusListener(FocusChanged);
        AudioFocusRequest result;
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            using var attributesBuilder = new AudioAttributes.Builder();
            using var attributes = attributesBuilder.SetUsage(AudioUsageKind.Media)!
                .SetContentType(AudioContentType.Music)!.Build()!;
            using var builder = new AudioFocusRequestClass.Builder(AudioFocus.Gain);
            _request = builder.SetAudioAttributes(attributes)!
                .SetWillPauseWhenDucked(false)!
                .SetOnAudioFocusChangeListener(listener, _mainHandler)!.Build()!;
            result = _manager.RequestAudioFocus(_request);
        }
        else result = _manager.RequestAudioFocus(listener, global::Android.Media.Stream.Music, AudioFocus.Gain);

        if (result != AudioFocusRequest.Granted)
        {
            _request?.Dispose();
            _request = null;
            listener.Dispose();
            return false;
        }

        _listener = listener;
        var receiver = new NoisyReceiver(OutputDisconnected);
        try
        {
            using var filter = new IntentFilter(AudioManager.ActionAudioBecomingNoisy);
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
                _context.RegisterReceiver(receiver, filter, ReceiverFlags.NotExported);
            else
                _context.RegisterReceiver(receiver, filter);
            _receiver = receiver;
            return true;
        }
        catch
        {
            receiver.Dispose();
            Release();
            throw;
        }
    }

    public void Release()
    {
        if (_listener is not { } listener) return;
        _listener = null;
        if (_receiver is { } receiver)
        {
            _receiver = null;
            _context.UnregisterReceiver(receiver);
            receiver.Dispose();
        }

        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            if (_request is { } request)
            {
                _request = null;
                _manager?.AbandonAudioFocusRequest(request);
                request.Dispose();
            }
        }
        else _manager?.AbandonAudioFocus(listener);
        listener.Dispose();
    }

    private void FocusChanged(FocusListener source, AudioFocus change)
    {
        if (!ReferenceEquals(_listener, source)) return;
        var interruption = change switch
        {
            AudioFocus.Loss or AudioFocus.LossTransient => PlaybackInterruption.FocusLost,
            AudioFocus.LossTransientCanDuck => PlaybackInterruption.Duck,
            AudioFocus.Gain => PlaybackInterruption.RestoreVolume,
            _ => (PlaybackInterruption?)null
        };
        if (interruption is { } value) Interrupted?.Invoke(value);
    }

    private void OutputDisconnected(NoisyReceiver source)
    {
        if (ReferenceEquals(_receiver, source)) Interrupted?.Invoke(PlaybackInterruption.OutputDisconnected);
    }

    public void Dispose()
    {
        Release();
        _mainHandler.Dispose();
    }

    private sealed class FocusListener(Action<FocusListener, AudioFocus> callback)
        : Java.Lang.Object, AudioManager.IOnAudioFocusChangeListener
    {
        public void OnAudioFocusChange(AudioFocus focusChange) => callback(this, focusChange);
    }

    private sealed class NoisyReceiver(Action<NoisyReceiver> callback) : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent)
        {
            if (intent?.Action == AudioManager.ActionAudioBecomingNoisy) callback(this);
        }
    }
}
