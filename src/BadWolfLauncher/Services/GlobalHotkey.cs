using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Threading;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using BadWolfLauncher.Core;

namespace BadWolfLauncher.Services;

internal sealed class GlobalHotkey : IDisposable
{
    private readonly HwndSource _source;
    private readonly Action _activate;
    private int _activeId;
    private HotkeySettings? _active;
    private RegisteredHotkey? _registration;
    private bool _disposed;

    public GlobalHotkey(HwndSource source, Action activate)
    {
        _source = source;
        _activate = activate;
        _source.AddHook(WindowProc);
    }

    public void Register(HotkeySettings settings)
    {
        if (_active == settings) return;
        if (!Enum.TryParse<Key>(settings.Key, true, out var key) || key == Key.None ||
            key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
                Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin ||
            (!settings.Ctrl && !settings.Alt && !settings.Shift && !settings.Win))
            throw new ArgumentException("Choose a key and at least one modifier.");

        var virtualKey = KeyInterop.VirtualKeyFromKey(key);
        if (virtualKey == 0) throw new ArgumentException("The selected hotkey is not supported.");

        // Do not re-register an identical Windows hotkey just because an
        // imported setting uses another enum alias or different casing.
        if (_active is HotkeySettings previous && (previous with { Key = settings.Key }) == settings &&
            Enum.TryParse<Key>(previous.Key, true, out var previousKey) &&
            KeyInterop.VirtualKeyFromKey(previousKey) == virtualKey)
        {
            _active = settings;
            return;
        }

        var modifiers = 0x4000u; // MOD_NOREPEAT
        if (settings.Alt) modifiers |= 0x0001;
        if (settings.Ctrl) modifiers |= 0x0002;
        if (settings.Shift) modifiers |= 0x0004;
        if (settings.Win) modifiers |= 0x0008;
        var nextId = _activeId == 0xB001 ? 0xB002 : 0xB001;

        // Register the new hotkey first so a conflict leaves the old one usable.
        if (!RegisterHotKey(_source.Handle, nextId, modifiers, (uint)virtualKey))
            throw new InvalidOperationException("The shortcut could not be registered. It may already be in use.",
                new Win32Exception(Marshal.GetLastWin32Error()));
        if (_activeId != 0) UnregisterHotKey(_source.Handle, _activeId);
        _activeId = nextId;
        _active = settings;
        Volatile.Write(ref _registration, new RegisteredHotkey(virtualKey, modifiers & 0x000Fu));
    }

    // Only successfully registered settings can be recognized by the shared
    // hook. Keep the reservation with Windows, including conflict detection.
    internal RegisteredHotkey? Registration => Volatile.Read(ref _registration);

    internal void ReportHookMatch(RegisteredHotkey registration, uint inputTime, bool forwarded)
    {
        if (!ReferenceEquals(Registration, registration)) return;
        // The hook observes the input before Windows can post WM_HOTKEY.
        // Remember forwarded presses so native delivery cannot open twice.
        if (forwarded) registration.NoteHookPress(inputTime);
        _ = _source.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!_disposed && ReferenceEquals(Registration, registration)) _activate();
        }));
    }

    public void Clear()
    {
        Volatile.Write(ref _registration, null);
        if (_activeId != 0) UnregisterHotKey(_source.Handle, _activeId);
        _activeId = 0;
        _active = null;
    }

    public HotkeySettings? Active => _active;

    private IntPtr WindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == 0x0312 && _activeId != 0 && wParam.ToInt32() == _activeId)
        {
            handled = true;
            if (Registration?.ConsumeHookPress(unchecked((uint)GetMessageTime())) != true)
                _activate();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Volatile.Write(ref _registration, null);
        if (!_source.IsDisposed)
        {
            Clear();
            _source.RemoveHook(WindowProc);
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetMessageTime();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}

// Immutable registration identity plus a bounded queue of native duplicates.
// This is touched by the keyboard thread and by the WPF message handler.
internal sealed class RegisteredHotkey
{
    private readonly Queue<uint> _forwardedPresses = new();
    internal int VirtualKey { get; }
    internal uint Modifiers { get; }

    internal RegisteredHotkey(int virtualKey, uint modifiers)
    {
        VirtualKey = virtualKey;
        Modifiers = modifiers;
    }

    internal void NoteHookPress(uint time)
    {
        lock (_forwardedPresses)
        {
            while (_forwardedPresses.Count >= 16) _forwardedPresses.Dequeue();
            _forwardedPresses.Enqueue(time);
        }
    }

    internal bool ConsumeHookPress(uint messageTime)
    {
        lock (_forwardedPresses)
        {
            while (_forwardedPresses.TryPeek(out var time))
            {
                // The native message can be posted a little after the input.
                // Compare native tick timestamps, not dispatcher delivery time.
                var elapsed = unchecked((int)(messageTime - time));
                if (elapsed < 0) return false;
                _forwardedPresses.Dequeue();
                if (elapsed <= 250) return true;
            }
            return false;
        }
    }
}
