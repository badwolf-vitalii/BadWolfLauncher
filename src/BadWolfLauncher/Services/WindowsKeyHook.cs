using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace BadWolfLauncher.Services;

// A foreground-scoped low-level hook is needed because handling a WPF key
// event alone does not stop the Windows Shell from opening Start. Only Win
// gestures begun in our own foreground window are consumed. No key injection,
// text capture, or persistent keyboard history is used.
internal sealed class WindowsKeyHook : IDisposable
{
    private readonly IntPtr _window;
    private readonly Action _toggle;
    private readonly Action? _activate;
    private readonly Action? _altTab;
    private readonly Action? _backgroundClick;
    private readonly HookProc _mouseCallback;
    private IntPtr _mouseHook;
    private bool _backgroundClickEnabled;
    private readonly AltTabGesture _altTabGesture = new();
    private readonly Func<RegisteredHotkey?>? _readHotkey;
    private readonly Action<RegisteredHotkey, uint, bool>? _activateHotkey;
    private readonly ConfiguredHotkeyGesture _configuredHotkey = new();
    private readonly ModifierChord _modifierChord = new();
    private volatile bool _modifierEnabled;
    private int _modifierGeneration;
    private readonly HookProc _callback;
    private readonly WindowsKeyDiagnostics? _diagnostics;
    private WindowsKeyGesture _gesture = new();
    private readonly Thread _thread;
    private readonly Dispatcher _dispatcher;
    private IntPtr _hook;
    private volatile bool _capturing;
    private volatile bool _disposed;

    internal WindowsKeyHook(IntPtr window, Action toggle, WindowsKeyDiagnostics? diagnostics = null,
        Action? activate = null, bool modifierEnabled = false,
        Func<RegisteredHotkey?>? readHotkey = null,
        Action<RegisteredHotkey, uint, bool>? activateHotkey = null,
        Action? altTab = null, Action? backgroundClick = null)
    {
        _window = window;
        _toggle = toggle;
        _activate = activate;
        _altTab = altTab;
        _backgroundClick = backgroundClick;
        _mouseCallback = MouseCallback;
        _readHotkey = readHotkey;
        _activateHotkey = activateHotkey;
        _modifierEnabled = modifierEnabled;
        _diagnostics = diagnostics;
        _callback = Callback;
        // WH_KEYBOARD_LL callbacks execute on the installing thread. A busy
        // WPF dispatcher (layout, Shell COM, modal operations, debugging) can
        // exceed LowLevelHooksTimeout and Windows silently removes the hook.
        // Keep all native hook operations on a dedicated message-loop thread.
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() =>
        {
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                InstallOrRefresh();
                ready.SetResult(dispatcher);
                Dispatcher.Run();
            }
            catch (Exception ex)
            {
                _diagnostics?.Write($"HOOK thread error: {ex.GetType().Name}: {ex.Message}");
                if (!ready.TrySetException(ex))
                    System.Diagnostics.Trace.TraceError("Windows-key hook thread: " + ex.Message);
            }
            finally
            {
                if (_hook != IntPtr.Zero)
                {
                    var removed = UnhookWindowsHookEx(_hook);
                    _diagnostics?.Write($"HOOK thread exit: unhook={removed}");
                }
                _hook = IntPtr.Zero;
                RemoveMouseHook();
                _capturing = false;
                GC.KeepAlive(_callback);
                GC.KeepAlive(_mouseCallback);
            }
        })
        {
            IsBackground = true,
            Name = "BadWolfLauncher Windows key"
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _dispatcher = ready.Task.GetAwaiter().GetResult();
    }

    internal bool IsCapturing => _capturing;
    internal bool ModifierEnabled => _modifierEnabled;
    internal int ModifierGeneration => Volatile.Read(ref _modifierGeneration);
    internal int HookThreadId => _thread.ManagedThreadId;
    internal bool IsForegroundWindow => GetForegroundWindow() == _window;
    internal string WindowState => $"main=0x{_window.ToInt64():X} foreground=0x{GetForegroundWindow().ToInt64():X} visible={IsWindowVisible(_window)} capturing={_capturing}";

    internal void Refresh()
    {
        if (_disposed) return;
        if (!_thread.IsAlive || _dispatcher.HasShutdownStarted)
            throw new InvalidOperationException("The Windows-key hook thread is no longer running.");
        _dispatcher.Invoke(() =>
        {
            InstallOrRefresh();
            RefreshMouseHook();
        }, DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromSeconds(2));
    }

    // The mouse observer shares the dedicated message-loop thread but has
    // its own lifecycle. It is installed only for a visible click-through
    // launcher; registration failure must not break keyboard shortcuts.
    internal void SetBackgroundClickEnabled(bool enabled)
    {
        if (_disposed || _backgroundClick is null) return;
        if (!_thread.IsAlive || _dispatcher.HasShutdownStarted) return;
        _dispatcher.Invoke(() =>
        {
            if (_backgroundClickEnabled == enabled && (!enabled || _mouseHook != IntPtr.Zero)) return;
            _backgroundClickEnabled = enabled;
            RefreshMouseHook();
        }, DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromSeconds(2));
    }

    private void RefreshMouseHook()
    {
        if (!_backgroundClickEnabled)
        {
            RemoveMouseHook();
            return;
        }
        var next = SetWindowsHookEx(14, _mouseCallback, GetModuleHandle(null), 0);
        if (next == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            _diagnostics?.Write($"HOOK background click observer install failed: {error}");
            System.Diagnostics.Trace.TraceWarning("Background click observer could not be installed: " + error);
            return;
        }
        RemoveMouseHook();
        _mouseHook = next;
    }

    private void RemoveMouseHook()
    {
        if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
        _mouseHook = IntPtr.Zero;
    }

    private IntPtr MouseCallback(int code, IntPtr message, IntPtr data)
    {
        // Only button-down edges matter. Never suppress input or record mouse
        // movements/positions. Native hit testing already accounts for the
        // zero-alpha pixels of the layered launcher and other windows.
        if (code >= 0 && !_disposed && _backgroundClickEnabled &&
            IsMouseButtonDown(message.ToInt32()) && GetForegroundWindow() == _window &&
            IsWindowVisible(_window) && IsWindowEnabled(_window))
        {
            try
            {
                var point = Marshal.PtrToStructure<MousePoint>(data);
                if (GetWindowRect(_window, out var rect) &&
                    point.X >= rect.Left && point.X < rect.Right &&
                    point.Y >= rect.Top && point.Y < rect.Bottom)
                {
                    var target = WindowFromPoint(point);
                    // Native child windows/popups and owned dialogs belong to
                    // the launcher and must not trigger dismissal.
                    if (target != IntPtr.Zero && target != _window && GetAncestor(target, 3) != _window)
                        _backgroundClick?.Invoke();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError("Could not queue background click: " + ex.Message);
            }
        }
        return CallNextHookEx(_mouseHook, code, message, data);
    }

    internal static bool IsMouseButtonDown(int message) => message is 0x0201 or 0x0204 or 0x0207 or 0x020B;

    [StructLayout(LayoutKind.Sequential)]
    private struct MousePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(MousePoint point);
    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out MouseRect rect);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(IntPtr hwnd);

    internal void SetModifierEnabled(bool enabled)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(WindowsKeyHook));
        if (!_thread.IsAlive || _dispatcher.HasShutdownStarted)
            throw new InvalidOperationException("The Windows-key hook thread is no longer running.");
        _dispatcher.Invoke(() =>
        {
            if (_modifierEnabled == enabled) return;
            _modifierEnabled = enabled;
            ResetModifierChord();
            _diagnostics?.Write($"HOOK modifier-only shortcut enabled={enabled}");
        }, DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromSeconds(2));
    }

    private void ResetModifierChord()
    {
        Interlocked.Increment(ref _modifierGeneration);
        // Ignore mouse buttons and generic aliases. A chord already held
        // during installation or settings changes cannot activate on release.
        _modifierChord.Reset(_modifierEnabled
            ? Enumerable.Range(8, 247).Where(key => key is not (0x10 or 0x11 or 0x12 or 0x13) && IsDown(key))
            : Array.Empty<int>());
    }

    private void InstallOrRefresh()
    {
        // Refresh on activation because Windows has no API to query whether a
        // low-level hook was silently removed. Install the replacement before
        // releasing the old one; preserve any in-progress captured key pair.
        var next = SetWindowsHookEx(13, _callback, GetModuleHandle(null), 0);
        if (next == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            _diagnostics?.Write($"HOOK install FAILED error={error} {WindowState}");
            throw new Win32Exception(error, "The Windows-key shortcut could not be installed.");
        }
        var previous = _hook;
        var removed = previous == IntPtr.Zero || UnhookWindowsHookEx(previous);
        _hook = next;
        _diagnostics?.Write($"HOOK installed handle=0x{next.ToInt64():X} previousRemoved={removed} thread={Environment.CurrentManagedThreadId} {WindowState}");
        if (!_gesture.IsCapturing)
        {
            _gesture = new WindowsKeyGesture();
            // A key already held before installation belongs to Windows.
            foreach (var key in new[] { WindowsKeyGesture.LeftWin, WindowsKeyGesture.RightWin })
                if (IsDown(key)) _gesture.Update(key, true, false, false);
            var registered = _readHotkey?.Invoke();
            _configuredHotkey.Reset(Enumerable.Range(8, 247).Where(IsDown), registered);
        }
        _capturing = _gesture.IsCapturing;
        _altTabGesture.Reset(IsDown(0x09));
        ResetModifierChord();
        _diagnostics?.Write($"HOOK ready state={_gesture.DiagnosticState} modifierEnabled={_modifierEnabled}");
    }

    internal void CancelGesture()
    {
        if (!_disposed && !_dispatcher.HasShutdownStarted)
            _ = _dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() => _gesture.Cancel()));
    }

    private IntPtr Callback(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0)
        {
            // KBDLLHOOKSTRUCT: vkCode, scanCode, flags, time, dwExtraInfo.
            var flags = Marshal.ReadInt32(data, 8);
            var key = NormalizeKey(Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4), flags);
            var pressed = (flags & 0x80) == 0;
            var registration = _readHotkey?.Invoke();
            var configuredMatch = !_disposed &&
                _configuredHotkey.Update(key, pressed, registration,
                    pressed && registration?.VirtualKey == key && IsDown(key));
            var suppress = false;
            // Do not register keyboard Raw Input in this process. On some
            // Windows versions a process that registers it can miss its own
            // low-level hook callbacks while foreground. One hook observes
            // both shortcuts, without logging ordinary key identities.
            var modifierActivate = false;
            if (!_disposed && _modifierEnabled && key is > 0 and < 0xFF)
            {
                if (key == 0x13 || (key is 0xA0 or 0xA1 && (flags & 1) != 0))
                    _modifierChord.Cancel();
                else
                    modifierActivate = _modifierChord.Update(key, pressed);
            }
            if (modifierActivate)
            {
                _diagnostics?.Write("HOOK modifier-only chord completed");
                // Only open or activate the launcher if it is not already the
                // foreground main window. The captured Win-first gesture
                // inside that window remains reserved.
                if (GetForegroundWindow() != _window)
                {
                    try { _activate?.Invoke(); }
                    catch (Exception ex) { System.Diagnostics.Trace.TraceError("Could not queue modifier shortcut: " + ex.Message); }
                }
            }
            var isWin = key is WindowsKeyGesture.LeftWin or WindowsKeyGesture.RightWin;
            // Remappers, remote desktops and accessibility tools can send
            // legitimate Win presses marked LLKHF_INJECTED. Treat them exactly
            // like physical Win presses, with the same foreground restriction.
            if (!_disposed && (isWin || _gesture.IsCapturing))
            {
                var foregroundHandle = GetForegroundWindow();
                var foreground = foregroundHandle == _window;
                var shift = isWin && IsDown(0x10);
                var control = isWin && IsDown(0x11);
                var alt = isWin && IsDown(0x12);
                var wasCapturing = _gesture.IsCapturing;
                var trace = isWin && _diagnostics is not null &&
                    (foreground || wasCapturing || IsWindowVisible(_window));
                var before = trace ? _gesture.DiagnosticState : "";
                var decision = _gesture.Update(key, pressed, foreground, shift || control || alt,
                    alreadyDown: !isWin && pressed && IsDown(key));
                _capturing = _gesture.IsCapturing;
                if (trace)
                    _diagnostics!.Write($"HOOK Win {(key == WindowsKeyGesture.LeftWin ? "L" : "R")} {(pressed ? "down" : "up")} " +
                        $"flags=0x{flags:X} main=0x{_window.ToInt64():X} foreground=0x{foregroundHandle.ToInt64():X} " +
                        $"match={foreground} shift={shift} ctrl={control} alt={alt} " +
                        $"before=[{before}] after=[{_gesture.DiagnosticState}] suppress={decision.Suppress} toggle={decision.Toggle}");
                else if (!isWin && wasCapturing && pressed && _diagnostics is not null)
                    _diagnostics.Write("HOOK pending Win gesture encountered another key (identity not recorded)");
                if (decision.Toggle)
                {
                    // The callback only queues UI work; never query SQLite or
                    // rebuild the library from inside a low-level keyboard hook.
                    try { _toggle(); }
                    catch (Exception ex)
                    {
                        // Never let managed exceptions escape a native callback.
                        System.Diagnostics.Trace.TraceError("Could not queue Windows-key action: " + ex.Message);
                    }
                }
                suppress = decision.Suppress;
            }

            // Win may have been swallowed in the foreground or Windows may
            // fail to deliver a registered Win chord. Recognize the registered
            // chord in the same hook, but preserve ordinary system delivery
            // outside the launcher. GlobalHotkey coalesces native duplicates.
            if (configuredMatch && registration is not null)
            {
                _diagnostics?.Write($"HOOK configured Win hotkey matched forwarded={!suppress}");
                try { _activateHotkey?.Invoke(registration, unchecked((uint)Marshal.ReadInt32(data, 12)), !suppress); }
                catch (Exception ex) { System.Diagnostics.Trace.TraceError("Could not queue configured hotkey: " + ex.Message); }
            }
            // Observe the task-switch gesture on the native hook (WPF may not
            // receive system-reserved Alt+Tab). Never consume it or inject input.
            if (!_disposed && key == 0x09 && _altTabGesture.Update(pressed,
                (flags & 0x20) != 0, IsDown(0x11),
                IsDown(0x5B) || IsDown(0x5C), GetForegroundWindow() == _window, suppress))
            {
                try { _altTab?.Invoke(); }
                catch (Exception ex) { System.Diagnostics.Trace.TraceError("Could not queue Alt+Tab action: " + ex.Message); }
            }
            if (suppress) return new IntPtr(1);
        }
        return CallNextHookEx(_hook, code, message, data);
    }

    // LLKHF_EXTENDED is bit 0 (unlike the Raw Input RI_KEY_E0 bit).
    internal static int NormalizeKey(int key, int scanCode, int flags) => key switch
    {
        0x11 => (flags & 1) != 0 ? 0xA3 : 0xA2,
        0x12 => (flags & 1) != 0 ? 0xA5 : 0xA4,
        0x10 => scanCode == 0x36 ? 0xA1 : 0xA0,
        _ => key
    };

    private static bool IsDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!_dispatcher.HasShutdownStarted)
            _dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
        if (Thread.CurrentThread != _thread)
            _thread.Join(TimeSpan.FromSeconds(2));
    }

    private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int type, HookProc callback, IntPtr module, uint threadId);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);
}

// Track only the Tab key pair, not keyboard history. Shift is allowed for
// reverse task switching; Ctrl+Alt+Tab and Win chords are not this gesture.
internal sealed class AltTabGesture
{
    private bool _tabHeld;

    internal void Reset(bool tabHeld) => _tabHeld = tabHeld;

    internal bool Update(bool pressed, bool altDown, bool controlDown, bool winDown, bool foreground, bool suppressed)
    {
        var firstPress = pressed && !_tabHeld;
        _tabHeld = pressed;
        return firstPress && altDown && !controlDown && !winDown && foreground && !suppressed;
    }
}

// Pure gesture state: track only the currently suppressed key pairs, not
// text or key history. Repeat keydown is idempotent. A chord begun with
// a captured Win must not turn its following key into ordinary UI input.
internal sealed class WindowsKeyGesture
{
    internal const int LeftWin = 0x5B, RightWin = 0x5C;
    private int _held;
    private int _captured;
    private int _candidate;
    private readonly HashSet<int> _chordKeys = new();
    internal bool IsCapturing => _captured != 0 || _chordKeys.Count != 0;
    internal string DiagnosticState => $"held={_held} captured={_captured} candidate={_candidate} extraCount={_chordKeys.Count}";

    internal (bool Suppress, bool Toggle) Update(int key, bool pressed, bool foreground, bool modifiers,
        bool alreadyDown = false)
    {
        var bit = key == LeftWin ? 1 : key == RightWin ? 2 : 0;
        if (!foreground || modifiers) _candidate = 0;
        if (bit == 0)
        {
            if (!pressed) return (_chordKeys.Remove(key), false);
            _candidate = 0;
            if (_chordKeys.Contains(key)) return (true, false);
            // Never swallow the release of a key whose press went to Windows.
            if (_captured != 0 && foreground && !alreadyDown)
            {
                _chordKeys.Add(key);
                return (true, false);
            }
            return (false, false);
        }

        if (pressed)
        {
            if ((_held & bit) != 0) return ((_captured & bit) != 0, false);
            var otherHeld = _held != 0;
            _held |= bit;
            if (otherHeld) _candidate = 0;
            // Keep Ctrl/Alt/Shift-first chords on their ordinary system path.
            if (!foreground || modifiers) return (false, false);
            _captured |= bit;
            if (!otherHeld && _chordKeys.Count == 0) _candidate = bit;
            return (true, false);
        }

        var captured = (_captured & bit) != 0;
        var toggle = captured && _candidate == bit && foreground && !modifiers;
        _held &= ~bit;
        _captured &= ~bit;
        if (_candidate == bit) _candidate = 0;
        // Complete the suppressed pair even if the foreground window changed.
        return (captured, toggle);
    }

    internal void Cancel() => _candidate = 0;
}

// Track only the eight modifier sides and the registered trigger's held state.
// Physical transitions are necessary when the Win key has been swallowed or
// a remote keyboard/guard hook does not update GetAsyncKeyState.
internal sealed class ConfiguredHotkeyGesture
{
    private readonly HashSet<int> _modifiers = new();
    private RegisteredHotkey? _registration;
    private bool _triggerHeld;

    internal void Reset(IEnumerable<int> pressed, RegisteredHotkey? registration)
    {
        _modifiers.Clear();
        _registration = registration;
        _triggerHeld = false;
        foreach (var key in pressed)
        {
            if (IsModifier(key)) _modifiers.Add(key);
            if (registration?.VirtualKey == key) _triggerHeld = true;
        }
    }

    internal bool Update(int key, bool pressed, RegisteredHotkey? registration, bool alreadyDown = false)
    {
        if (IsModifier(key))
        {
            if (pressed) _modifiers.Add(key);
            else _modifiers.Remove(key);
        }
        if (!ReferenceEquals(_registration, registration))
        {
            _registration = registration;
            _triggerHeld = false;
        }
        // Non-Win combinations retain the ordinary RegisterHotKey path.
        if (registration is null || (registration.Modifiers & 8) == 0 || key != registration.VirtualKey)
            return false;
        if (!pressed)
        {
            _triggerHeld = false;
            return false;
        }
        if (_triggerHeld || alreadyDown) return false;
        _triggerHeld = true;
        uint mask = 0;
        if (_modifiers.Contains(0xA4) || _modifiers.Contains(0xA5)) mask |= 1;
        if (_modifiers.Contains(0xA2) || _modifiers.Contains(0xA3)) mask |= 2;
        if (_modifiers.Contains(0xA0) || _modifiers.Contains(0xA1)) mask |= 4;
        if (_modifiers.Contains(0x5B) || _modifiers.Contains(0x5C)) mask |= 8;
        return mask == registration.Modifiers;
    }

    private static bool IsModifier(int key) => key is >= 0xA0 and <= 0xA5 or 0x5B or 0x5C;
}
