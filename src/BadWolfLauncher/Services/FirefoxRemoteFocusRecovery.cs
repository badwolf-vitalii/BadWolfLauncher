using System;

namespace BadWolfLauncher.Services;

// Firefox's command-line remoting client may raise a hidden IPC window
// after ShellExecute has already returned and the visible browser has
// received focus. Observe only this explicitly requested launch. If the
// exact hidden Firefox window retains focus, request one ordinary native
// activation of the same, uniquely identified visible browser window.
// Windows foreground restrictions still apply; never simulate input.
internal sealed class FirefoxRemoteFocusRecovery(IWebsiteFocusApi api, string executable,
    WebsiteWindow target, Action<string> trace)
{
    internal const long ObservationLimitMs = 3000;
    internal const long RemoteGraceMs = 200;
    private IntPtr _remote;
    private long _remoteSince;
    private bool _finished;

    // Return false once no further recovery observation is necessary.
    internal bool Observe(long elapsed)
    {
        if (_finished) return false;
        if (elapsed >= ObservationLimitMs)
            return Finish("observation expired");

        var foreground = api.Foreground;
        if (foreground == target.Handle)
        {
            // A normal Firefox remoting handoff may complete by itself.
            _remote = IntPtr.Zero;
            return true;
        }

        if (!api.IsFirefoxRemoteWindow(foreground, target))
            return Finish("foreground no longer belongs to the original browser window or its hidden remoting window");

        if (_remote != foreground)
        {
            _remote = foreground;
            _remoteSince = elapsed;
            trace($"WEB Firefox recovery observed hidden RemoteWindow hwnd=0x{foreground.ToInt64():X} +{elapsed}ms");
            return true;
        }

        if (elapsed - _remoteSince < RemoteGraceMs) return true;

        // Revalidate the association's exact executable, original HWND/PID,
        // sole candidate and current hidden foreground immediately before
        // requesting activation. Do not select a newly created/different
        // window or override any intervening switch to another application.
        var current = api.FindWindows(executable);
        if (current.Count != 1 || current[0].Handle != target.Handle ||
            current[0].ProcessId != target.ProcessId || current[0].Minimized ||
            api.Foreground != foreground || !api.IsFirefoxRemoteWindow(foreground, target))
            return Finish("original visible target or hidden foreground changed");

        _finished = true;
        var result = api.Activate(foreground, current[0]);
        trace($"WEB Firefox recovery attempt result={result} remote=0x{foreground.ToInt64():X} " +
              $"target=0x{target.Handle.ToInt64():X} foreground=0x{api.Foreground.ToInt64():X}");
        return false;
    }

    private bool Finish(string reason)
    {
        _finished = true;
        trace("WEB Firefox recovery stopped: " + reason);
        return false;
    }
}
