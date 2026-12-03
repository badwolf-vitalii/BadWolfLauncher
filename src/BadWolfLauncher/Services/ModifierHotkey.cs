using System;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace BadWolfLauncher.Services;

// Observe only the modifier keys needed for the additional launcher chord.
// No keyboard hook, key logging, synthetic input, or interception.
internal sealed class ModifierHotkey : IDisposable
{
    private readonly DispatcherTimer _timer;
    private readonly Action _activate;
    private readonly ModifierChord _chord = new();
    private bool _disposed;

    public ModifierHotkey(Dispatcher dispatcher, Action activate)
    {
        _activate = activate;
        _timer = new DispatcherTimer(DispatcherPriority.Input, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(30)
        };
        _timer.Tick += OnTick;
    }

    public void SetEnabled(bool enabled)
    {
        if (_disposed || _timer.IsEnabled == enabled) return;
        if (enabled)
        {
            // Enabling while the chord is already held must not activate it.
            _chord.Reset(AllPressed());
            _timer.Start();
        }
        else
        {
            _timer.Stop();
            _chord.Reset(false);
        }
    }

    private static bool Down(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;
    private static bool AllPressed() => Down(0x11) && Down(0x12) && (Down(0x5B) || Down(0x5C));

    private void OnTick(object? sender, EventArgs e)
    {
        if (_chord.Update(AllPressed(), Down(0x10)))
            _activate();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}

internal sealed class ModifierChord
{
    private bool _wasPressed;

    public void Reset(bool pressed) => _wasPressed = pressed;

    public bool Update(bool allPressed, bool shiftPressed)
    {
        var activate = allPressed && !_wasPressed && !shiftPressed;
        _wasPressed = allPressed;
        return activate;
    }
}
