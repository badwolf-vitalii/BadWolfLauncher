using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace BadWolfLauncher.Services;

// Observe keyboard transitions using Raw Input without suppressing legacy
// keyboard messages. Retain only transient pressed-key state for chord
// recognition; never record key sequences, text, or send synthetic input.
internal sealed class ModifierHotkey : IDisposable
{
    private const int WmInput = 0x00FF, WmInputDeviceChange = 0x00FE;
    private const uint RidInput = 0x10000003, RimTypeKeyboard = 1;
    private const uint RidevRemove = 0x0001, RidevInputSink = 0x0100, RidevDevNotify = 0x2000;
    private readonly HwndSource _source;
    private readonly Action _activate;
    private readonly Action<int, bool, int>? _observeWin;
    private readonly ModifierChord _chord = new();
    private bool _disposed;
    private int _generation;

    public ModifierHotkey(HwndSource source, Action activate, Action<int, bool, int>? observeWin = null)
    {
        _source = source;
        _activate = activate;
        _observeWin = observeWin;
        _source.AddHook(WindowProc);
    }

    public bool Enabled { get; private set; }

    public void SetEnabled(bool enabled)
    {
        if (_disposed || Enabled == enabled) return;
        if (!RegisterKeyboard(enabled, _source.Handle))
            throw new InvalidOperationException("The Ctrl+Alt+Win shortcut could not be registered.",
                new Win32Exception(Marshal.GetLastWin32Error()));

        Enabled = enabled;
        ResetChord(enabled);
    }

    private void ResetChord(bool readHeldKeys)
    {
        ++_generation;
        // A gesture already in progress when enabling the service or changing
        // keyboard devices must not open the launcher on release.
        _chord.Reset(readHeldKeys
            ? Enumerable.Range(8, 247)
                .Where(key => key is not (0x10 or 0x11 or 0x12 or 0x13) && (GetAsyncKeyState(key) & 0x8000) != 0)
            : Array.Empty<int>());
    }

    private static bool RegisterKeyboard(bool enabled, IntPtr window)
    {
        var device = new RawInputDevice
        {
            UsagePage = 1,
            Usage = 6, // Generic desktop keyboard.
            Flags = enabled ? RidevInputSink | RidevDevNotify : RidevRemove,
            Target = enabled ? window : IntPtr.Zero
        };
        return RegisterRawInputDevices(ref device, 1, (uint)Marshal.SizeOf<RawInputDevice>());
    }

    private IntPtr WindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (!Enabled || _disposed) return IntPtr.Zero;

        if (message == WmInputDeviceChange)
        {
            ResetChord(true);
        }
        else if (message == WmInput)
        {
            var size = (uint)Marshal.SizeOf<RawKeyboardInput>();
            var read = GetRawInputData(lParam, RidInput, out var input, ref size,
                (uint)Marshal.SizeOf<RawInputHeader>());
            if (read == uint.MaxValue ||
                read < (uint)(Marshal.SizeOf<RawInputHeader>() + Marshal.SizeOf<RawKeyboard>()))
            {
                _chord.Cancel();
            }
            else if (input.Header.Type == RimTypeKeyboard)
            {
                var keyboard = input.Keyboard;
                if (keyboard.MakeCode == 0xFF)
                    _chord.Cancel(); // Keyboard overrun: do not activate an uncertain gesture.
                else if (keyboard.VirtualKey is > 0 and < 0xFF)
                {
                    var key = NormalizeKey(keyboard.VirtualKey, keyboard.MakeCode, keyboard.Flags);
                    var pressed = (keyboard.Flags & 1) == 0;
                    if (key is 0x5B or 0x5C) _observeWin?.Invoke(key, pressed, keyboard.Flags);
                    // Pause and the synthetic extended Shift prefix used by
                    // Print Screen may not have ordinary matched key-up events.
                    if (key == 0x13 || (keyboard.VirtualKey == 0x10 && (keyboard.Flags & 2) != 0))
                        _chord.Cancel();
                    else if (_chord.Update(key, pressed))
                    {
                        var generation = _generation;
                        _source.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                        {
                            if (!_disposed && Enabled && generation == _generation) _activate();
                        }));
                    }
                }
            }
        }

        // Do not mark WM_INPUT as handled. Windows performs its own cleanup
        // and every other keyboard shortcut continues through the normal path.
        return IntPtr.Zero;
    }

    // Raw Input may supply generic Ctrl/Alt/Shift virtual keys. Preserve both
    // sides independently so releasing one side does not release the other.
    internal static int NormalizeKey(int key, int scanCode, int flags) => key switch
    {
        0x11 when (flags & 4) != 0 => 0x13, // E1 Pause prefix is not a physical Ctrl.
        0x11 => (flags & 2) != 0 ? 0xA3 : 0xA2,
        0x12 => (flags & 2) != 0 ? 0xA5 : 0xA4,
        0x10 => scanCode == 0x36 ? 0xA1 : 0xA0,
        _ => key
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!_source.IsDisposed)
        {
            if (Enabled) _ = RegisterKeyboard(false, _source.Handle);
            _source.RemoveHook(WindowProc);
        }
        Enabled = false;
        ResetChord(false);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort UsagePage, Usage;
        public uint Flags;
        public IntPtr Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint Type, Size;
        public IntPtr Device, WParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawKeyboard
    {
        public ushort MakeCode, Flags, Reserved, VirtualKey;
        public uint Message, ExtraInformation;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawKeyboardInput
    {
        public RawInputHeader Header;
        public RawKeyboard Keyboard;
        // Reserve space for the full native RAWINPUT union (RAWMOUSE is
        // larger than RAWKEYBOARD). Accept either full or keyboard-only size.
        public ulong UnionPadding;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(ref RawInputDevice devices, uint count, uint size);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(IntPtr rawInput, uint command, out RawKeyboardInput data,
        ref uint size, uint headerSize);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}

internal sealed class ModifierChord
{
    private readonly HashSet<int> _modifiers = new();
    private readonly HashSet<int> _otherKeys = new();
    private bool _candidate, _cancelled;

    private static bool IsModifier(int key) => key is 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C;

    private bool AllPressed =>
        (_modifiers.Contains(0xA2) || _modifiers.Contains(0xA3)) &&
        (_modifiers.Contains(0xA4) || _modifiers.Contains(0xA5)) &&
        (_modifiers.Contains(0x5B) || _modifiers.Contains(0x5C));

    public void Reset(IEnumerable<int> pressed)
    {
        _modifiers.Clear();
        _otherKeys.Clear();
        foreach (var key in pressed)
        {
            if (IsModifier(key)) _modifiers.Add(key);
            else _otherKeys.Add(key);
        }
        _candidate = false;
        _cancelled = _modifiers.Count != 0;
    }

    public void Cancel() => _cancelled = _modifiers.Count != 0;

    // Activate only after every chord modifier has been released. Any other
    // key held or used during the entire gesture cancels it, even if that
    // key is released before Ctrl, Alt or Win.
    public bool Update(int key, bool pressed)
    {
        if (!IsModifier(key))
        {
            if (pressed) _otherKeys.Add(key);
            else _otherKeys.Remove(key);
            if (_modifiers.Count != 0) _cancelled = true;
            return false;
        }

        if (pressed)
        {
            if (_modifiers.Count == 0)
            {
                _candidate = false;
                _cancelled = _otherKeys.Count != 0;
            }
            _modifiers.Add(key);
            if (AllPressed && !_cancelled) _candidate = true;
            return false;
        }

        if (!_modifiers.Remove(key) || _modifiers.Count != 0) return false;
        var activate = _candidate && !_cancelled;
        _candidate = false;
        _cancelled = false;
        return activate;
    }
}
