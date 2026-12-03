using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using BadWolfLauncher.Core;

namespace BadWolfLauncher.Services;

internal sealed class GlobalHotkey : IDisposable
{
    private readonly HwndSource _source;
    private readonly Action _activate;
    private int _activeId;
    private HotkeySettings? _active;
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
    }

    public void Clear()
    {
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
            _activate();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!_source.IsDisposed)
        {
            Clear();
            _source.RemoveHook(WindowProc);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
