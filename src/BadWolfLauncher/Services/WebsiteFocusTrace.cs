using System;
using System.Diagnostics;
using System.Windows.Threading;

namespace BadWolfLauncher.Services;

// Passive, bounded observation of foreground and native keyboard focus after
// an explicit website launch. No global input or accessibility hooks, no
// window titles/URLs, no retries or foreground manipulation.
internal sealed class WebsiteFocusTrace : IDisposable
{
    private readonly Func<string> _capture;
    private readonly Action<string> _write;
    private readonly DispatcherTimer _timer;
    private readonly TimeSpan _duration;
    private readonly Stopwatch _clock = new();
    private string? _previous;
    private int _nextCheckpoint;
    private bool _disposed;

    internal WebsiteFocusTrace(Dispatcher dispatcher, Func<string> capture, Action<string> write,
        TimeSpan? interval = null, TimeSpan? duration = null)
    {
        _capture = capture;
        _write = write;
        _duration = duration ?? TimeSpan.FromSeconds(8);
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = interval ?? TimeSpan.FromMilliseconds(50)
        };
        _timer.Tick += Tick;
    }

    internal bool IsRunning => _timer.IsEnabled;

    private string Capture()
    {
        try { return _capture(); }
        catch (Exception ex) { return "snapshot unavailable: " + ex.GetType().Name; }
    }

    internal void Mark(string phase)
    {
        if (_disposed) return;
        _write($"WEB focus {phase}: {Capture()}");
    }

    internal void Start()
    {
        if (_disposed) return;
        Stop("superseded");
        _clock.Restart();
        _previous = Capture();
        _nextCheckpoint = 100;
        _write($"WEB focus watch +0ms: {_previous}");
        _timer.Start();
    }

    private void Tick(object? sender, EventArgs e)
    {
        var elapsed = _clock.ElapsedMilliseconds;
        var state = Capture();
        if (state != _previous || elapsed >= _nextCheckpoint)
        {
            _write($"WEB focus watch +{elapsed}ms: {state}");
            _previous = state;
            // Keep periodic checkpoints even when nothing changes; otherwise
            // only log changes. At most one sample per timer tick.
            if (elapsed >= _nextCheckpoint)
                _nextCheckpoint = elapsed < 500 ? 500 : elapsed < 1000 ? 1000 :
                    checked((int)(elapsed / 1000 + 1) * 1000);
        }
        if (_clock.Elapsed >= _duration) Stop("completed");
    }

    internal void Stop(string reason)
    {
        if (!_timer.IsEnabled) return;
        _timer.Stop();
        _write($"WEB focus watch end ({reason}) +{_clock.ElapsedMilliseconds}ms: {Capture()}");
        _clock.Stop();
    }

    public void Dispose()
    {
        if (_disposed) return;
        Stop("disposed");
        _disposed = true;
        _timer.Tick -= Tick;
    }
}
