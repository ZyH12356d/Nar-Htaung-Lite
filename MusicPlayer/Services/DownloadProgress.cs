namespace MusicPlayer.Services;

// A fast transfer can report once per 64 KiB. Bound UI work before dispatching it,
// retaining the final progress and allowing only one UI callback to wait at a time.
internal sealed class DownloadProgress(Action<double> report) : IProgress<double>
{
    private readonly object _gate = new();
    private double _latest;
    private long _lastPost = Environment.TickCount64 - 200;
    private bool _queued;

    public void Report(double value)
    {
        // Do not spend the first UI update on the initial zero-byte report. A download
        // paused after its first chunk must still display the bytes it already received.
        if (value <= 0) return;
        lock (_gate)
        {
            _latest = Math.Clamp(value, 0, 1);
            if (_queued || (_latest < 1 && Environment.TickCount64 - _lastPost < 200)) return;
            _queued = true;
            _lastPost = Environment.TickCount64;
        }
        MainThread.BeginInvokeOnMainThread(() =>
        {
            double latest;
            lock (_gate) { latest = _latest; _queued = false; }
            report(latest);
        });
    }
}
