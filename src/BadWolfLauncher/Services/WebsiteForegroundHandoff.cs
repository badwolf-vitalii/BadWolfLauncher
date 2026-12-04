using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace BadWolfLauncher.Services;

internal readonly record struct WebsiteWindow(IntPtr Handle, uint ProcessId, bool Minimized);

internal interface IWebsiteFocusApi
{
    IntPtr Foreground { get; }
    string? ResolveExecutable(string url);
    IReadOnlyList<WebsiteWindow> FindWindows(string executable);
    bool GrantForeground(uint processId);
    bool Activate(IntPtr source, WebsiteWindow target);
    bool IsFirefoxRemoteWindow(IntPtr hwnd, WebsiteWindow target);
}

// The user explicitly requested the URL from the foreground launcher.
// Transfer activation using normal Windows APIs, only to the verified
// Shell-associated executable. The narrowly scoped Firefox remoting recovery
// can also repair a focus transition within the already identified browser.
internal sealed class WebsiteForegroundHandoff(IWebsiteFocusApi api)
{
    internal Action? Prepare(IntPtr source, string url, Action<string> trace,
        Action<FirefoxRemoteFocusRecovery>? registerRecovery = null)
    {
        if (source == IntPtr.Zero || api.Foreground != source)
        {
            trace("WEB focus skipped: launcher is not foreground");
            return null;
        }
        var executable = api.ResolveExecutable(url);
        if (executable is null)
        {
            trace("WEB focus skipped: no direct executable association");
            return null;
        }

        trace($"WEB handler={Path.GetFileName(executable)} source=0x{source.ToInt64():X}");
        var windows = api.FindWindows(executable);
        var target = Choose(windows);
        if (api.Foreground != source)
        {
            trace("WEB focus skipped: foreground changed during handler discovery");
            return null;
        }
        if (target is WebsiteWindow existing)
        {
            var granted = api.GrantForeground(existing.ProcessId);
            trace($"WEB before Shell candidates={windows.Count} pid={existing.ProcessId} hwnd=0x{existing.Handle.ToInt64():X} minimized={existing.Minimized} grant={granted}");
            // Do not guess which window received the URL when multiple
            // Firefox windows exist. Recovery is scoped to the sole known
            // browser window and is armed only by an accepted website launch.
            if (windows.Count == 1 &&
                string.Equals(Path.GetFileName(executable), "firefox.exe", StringComparison.OrdinalIgnoreCase))
                registerRecovery?.Invoke(new FirefoxRemoteFocusRecovery(api, executable, existing, trace));
        }
        else trace("WEB before Shell: no existing handler window");

        return () =>
        {
            // Shell may have activated a different window of the same
            // browser, or the user may have switched to another application.
            // Neither case calls for a foreground override.
            var foreground = api.Foreground;
            if (foreground != source)
            {
                trace($"WEB after Shell: foreground changed to 0x{foreground.ToInt64():X}; no activation override");
                return;
            }

            // Refresh the candidate after ShellExecute: it may have created
            // a new browser window or restored an existing one.
            var current = api.FindWindows(executable);
            if (Choose(current) is not WebsiteWindow destination)
            {
                trace("WEB after Shell: no handler window yet; leave activation to Windows");
                return;
            }
            if (api.Foreground != source)
            {
                trace("WEB focus skipped: foreground changed before activation");
                return;
            }

            var activated = api.Activate(source, destination);
            trace($"WEB activate candidates={current.Count} pid={destination.ProcessId} hwnd=0x{destination.Handle.ToInt64():X} minimized={destination.Minimized} result={activated} foreground=0x{api.Foreground.ToInt64():X}");
        };
    }

    // Prefer a usable non-minimized browser window. Enumeration preserves
    // top-level order, so the first suitable visible window is preferred.
    private static WebsiteWindow? Choose(IReadOnlyList<WebsiteWindow> windows)
    {
        foreach (var window in windows)
            if (!window.Minimized) return window;
        return windows.Count == 0 ? null : windows[0];
    }
}

internal sealed class NativeWebsiteFocusApi : IWebsiteFocusApi
{
    public IntPtr Foreground => GetForegroundWindow();

    // Foreground HWND alone does not establish keyboard focus. Inspect the
    // foreground GUI thread without attaching input queues or changing focus.
    internal static string DescribeForeground()
    {
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) return "foreground=0x0 focus=unknown";
        var thread = GetWindowThreadProcessId(foreground, out var pid);
        var state = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        var ok = thread != 0 && GetGUIThreadInfo(thread, ref state);
        var error = ok ? 0 : Marshal.GetLastWin32Error();
        var next = GetForegroundWindow();
        if (next != foreground)
            return $"foreground transition=0x{foreground.ToInt64():X}->0x{next.ToInt64():X}";
        var executable = Path.GetFileName(ReadExecutable(pid)) ?? "unknown";
        var description = $"foreground=0x{foreground.ToInt64():X} pid={pid} exe={executable} thread={thread} class={DiagnosticWindowClass(WindowClass(foreground))}";
        if (!ok) return description + $" focus=unknown guiError={error}";
        var root = state.Focus == IntPtr.Zero ? IntPtr.Zero : GetAncestor(state.Focus, 2);
        _ = GetWindowThreadProcessId(state.Focus, out var focusPid);
        return description + $" active=0x{state.Active.ToInt64():X} focus=0x{state.Focus.ToInt64():X} " +
            $"focusRoot=0x{root.ToInt64():X} focusPid={focusPid} focusClass={DiagnosticWindowClass(WindowClass(state.Focus))} " +
            $"capture=0x{state.Capture.ToInt64():X} menu=0x{state.MenuOwner.ToInt64():X} flags=0x{state.Flags:X}";
    }

    private static string WindowClass(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return "-";
        var value = new StringBuilder(256);
        return GetClassName(hwnd, value, value.Capacity) > 0 ? value.ToString() : "unknown";
    }

    internal static bool IsFirefoxRemoteClass(string name) =>
        name.StartsWith("Mozilla_firefox_", StringComparison.OrdinalIgnoreCase) &&
        name.EndsWith("_RemoteWindow", StringComparison.OrdinalIgnoreCase);

    internal static string DiagnosticWindowClass(string name)
    {
        if (IsFirefoxRemoteClass(name)) return "Mozilla_firefox_[profile]_RemoteWindow";
        // Some applications embed an arbitrary path in the class name.
        if (name.Contains('\\') || name.Contains('/')) return "[path-bearing class]";
        return name;
    }

    public bool IsFirefoxRemoteWindow(IntPtr hwnd, WebsiteWindow target)
    {
        if (hwnd == IntPtr.Zero || hwnd == target.Handle || IsWindowVisible(hwnd)) return false;
        var thread = GetWindowThreadProcessId(hwnd, out var pid);
        var targetThread = GetWindowThreadProcessId(target.Handle, out var targetPid);
        return thread != 0 && thread == targetThread && pid == target.ProcessId &&
            targetPid == target.ProcessId && IsFirefoxRemoteClass(WindowClass(hwnd));
    }

    public string? ResolveExecutable(string url) => WindowsLauncher.ResolveWebsiteExecutable(url);

    public IReadOnlyList<WebsiteWindow> FindWindows(string executable)
    {
        var result = new List<WebsiteWindow>();
        var paths = new Dictionary<uint, string?>();
        // Read the z-order explicitly. The bounded walk also protects against
        // windows being destroyed or reordered while we inspect them.
        var visited = new HashSet<IntPtr>();
        for (var hwnd = GetTopWindow(IntPtr.Zero); hwnd != IntPtr.Zero &&
            visited.Count < 4096 && visited.Add(hwnd); hwnd = GetWindow(hwnd, 2)) // GW_HWNDNEXT
        {
            if (!IsCandidate(hwnd)) continue;
            _ = GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0 || pid == (uint)Environment.ProcessId) continue;
            if (!paths.TryGetValue(pid, out var path))
            {
                path = ReadExecutable(pid);
                paths.Add(pid, path);
            }
            // Never match a process by a partial name, window caption, or URL
            // text. A different installation/profile host is not guessed.
            if (string.Equals(path, executable, StringComparison.OrdinalIgnoreCase))
                result.Add(new WebsiteWindow(hwnd, pid, IsIconic(hwnd)));
        }
        return result;
    }

    private static bool IsCandidate(IntPtr hwnd)
    {
        if (!IsWindowVisible(hwnd) || !IsWindowEnabled(hwnd) || GetWindow(hwnd, 4) != IntPtr.Zero) // GW_OWNER
            return false;
        const int ToolWindow = 0x80, NoActivate = 0x08000000;
        if ((GetWindowLong(hwnd, -20) & (ToolWindow | NoActivate)) != 0) return false; // GWL_EXSTYLE
        if (DwmGetWindowAttribute(hwnd, 14, out var cloaked, sizeof(int)) == 0 && cloaked != 0) // DWMWA_CLOAKED
            return false;
        return IsIconic(hwnd) || (GetWindowRect(hwnd, out var rect) &&
            (long)rect.Right - rect.Left >= 100 && (long)rect.Bottom - rect.Top >= 80);
    }

    private static string? ReadExecutable(uint pid)
    {
        using var process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process.IsInvalid) return null;
        var length = 32768;
        var path = new StringBuilder(length);
        return QueryFullProcessImageName(process, 0, path, ref length) ? path.ToString() : null;
    }

    public bool GrantForeground(uint processId) => AllowSetForegroundWindow(processId);

    public bool Activate(IntPtr source, WebsiteWindow target)
    {
        if (Foreground != source || !IsCandidate(target.Handle)) return false;
        _ = GetWindowThreadProcessId(target.Handle, out var pid);
        if (pid != target.ProcessId) return false;
        // Restore only the identified browser window, never an unrelated
        // window. No input injection, thread attachment or lock bypass.
        if (IsIconic(target.Handle)) _ = ShowWindowAsync(target.Handle, 9); // SW_RESTORE
        var foreground = Foreground;
        if (foreground == target.Handle) return true;
        return foreground == source && SetForegroundWindow(target.Handle);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size, Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public Rect CaretRect;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetTopWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref int length);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(IntPtr hwnd, int command);
}
