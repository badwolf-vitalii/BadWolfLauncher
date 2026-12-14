using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using BadWolfLauncher.Core;
using Microsoft.Win32.SafeHandles;

namespace BadWolfLauncher.Services;

internal sealed record RunningProcess(int Pid, long Created, string ExecutablePath, bool NotResponding)
{
    public string Name => Path.GetFileNameWithoutExtension(ExecutablePath);
    public string DisplayName => $"{Name}  (PID {Pid}) — {ExecutablePath}";
}

internal interface IProcessWatchService
{
    IReadOnlyList<RunningProcess> Read();
    Task<IReadOnlyList<RunningProcess>> CloseAsync(IReadOnlyList<RunningProcess> targets, bool force);
    void Start(WatchedProcess watch);
}

internal sealed class WindowsProcessWatchService : IProcessWatchService
{
    private const uint Query = 0x1000, Synchronize = 0x100000, Terminate = 1, WaitTimeout = 0x102;
    private readonly int _session;
    private readonly SecurityIdentifier _user;

    internal WindowsProcessWatchService()
    {
        using var self = Process.GetCurrentProcess();
        _session = self.SessionId;
        using var identity = WindowsIdentity.GetCurrent();
        _user = identity.User ?? throw new InvalidOperationException("Current Windows user is unavailable.");
    }

    public IReadOnlyList<RunningProcess> Read()
    {
        var result = new List<RunningProcess>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id <= 4 || process.Id == Environment.ProcessId || process.SessionId != _session) continue;
                    using var handle = OpenProcess(Query | Synchronize, false, process.Id);
                    var item = Describe(handle, process.Id);
                    if (item is null) continue;
                    var window = process.MainWindowHandle;
                    result.Add(item with { NotResponding = window != IntPtr.Zero && IsHungAppWindow(window) });
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException or NotSupportedException or UnauthorizedAccessException)
                {
                    // A process may exit or become inaccessible while enumerating.
                }
            }
        }
        return result.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.ExecutablePath, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Pid).ToArray();
    }

    private RunningProcess? Describe(SafeProcessHandle handle, int pid)
    {
        if (handle.IsInvalid || WaitForSingleObject(handle, 0) != WaitTimeout ||
            !ProcessIdToSessionId((uint)pid, out var session) || session != (uint)_session ||
            !IsProcessCritical(handle, out var critical) || critical || !IsOwnedByCurrentUser(handle))
            return null;
        var path = new StringBuilder(32768);
        var length = (uint)path.Capacity;
        if (!QueryFullProcessImageName(handle, 0, path, ref length) ||
            !GetProcessTimes(handle, out var created, out _, out _, out _))
            return null;
        var executable = path.ToString();
        return Path.IsPathFullyQualified(executable) && LaunchPlanner.IsExecutable(executable)
            ? new RunningProcess(pid, created, executable, false) : null;
    }

    private bool IsOwnedByCurrentUser(SafeProcessHandle handle)
    {
        if (!OpenProcessToken(handle, 8, out var token)) return false;
        using (token)
        {
            _ = GetTokenInformation(token, 1, IntPtr.Zero, 0, out var size);
            if (size <= 0 || size > 65536) return false;
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                return GetTokenInformation(token, 1, buffer, size, out _) &&
                    _user.Equals(new SecurityIdentifier(Marshal.ReadIntPtr(buffer)));
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    internal static bool SameIdentity(RunningProcess a, RunningProcess b) =>
        a.Pid == b.Pid && a.Created == b.Created &&
        string.Equals(a.ExecutablePath, b.ExecutablePath, StringComparison.OrdinalIgnoreCase);

    public Task<IReadOnlyList<RunningProcess>> CloseAsync(IReadOnlyList<RunningProcess> targets, bool force) =>
        Task.Run<IReadOnlyList<RunningProcess>>(async () =>
        {
            var pending = new List<(RunningProcess Target, SafeProcessHandle Handle)>();
            var refused = new List<RunningProcess>();
            try
            {
                foreach (var target in targets)
                {
                    if (target.Pid <= 4 || target.Pid == Environment.ProcessId) { refused.Add(target); continue; }
                    SafeProcessHandle? handle = OpenProcess(Query | Synchronize | (force ? Terminate : 0), false, target.Pid);
                    try
                    {
                        if (handle.IsInvalid)
                        {
                            if (Marshal.GetLastWin32Error() != 87) refused.Add(target);
                            continue;
                        }
                        if (WaitForSingleObject(handle, 0) != WaitTimeout) continue;
                        var identity = Describe(handle, target.Pid);
                        if (identity is null) { refused.Add(target); continue; }
                        if (!SameIdentity(identity, target)) continue;
                        // Holding the verified process handle prevents PID
                        // recycling while requesting the normal window close.
                        if (force)
                        {
                            if (!TerminateProcess(handle, 1))
                            {
                                if (WaitForSingleObject(handle, 0) == WaitTimeout) refused.Add(target);
                                continue;
                            }
                        }
                        else
                        {
                            using var process = Process.GetProcessById(target.Pid);
                            if (!process.CloseMainWindow()) { refused.Add(target); continue; }
                        }
                        pending.Add((target, handle));
                        handle = null;
                    }
                    catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException)
                    {
                        if (handle is null || handle.IsInvalid || WaitForSingleObject(handle, 0) == WaitTimeout)
                            refused.Add(target);
                    }
                    finally { handle?.Dispose(); }
                }
                var deadline = Stopwatch.StartNew();
                while (deadline.Elapsed < TimeSpan.FromSeconds(5) &&
                       pending.Any(x => WaitForSingleObject(x.Handle, 0) == WaitTimeout))
                    await Task.Delay(100).ConfigureAwait(false);
                return refused.Concat(pending.Where(x => WaitForSingleObject(x.Handle, 0) == WaitTimeout)
                    .Select(x => x.Target)).ToArray();
            }
            finally { foreach (var entry in pending) entry.Handle.Dispose(); }
        });

    public void Start(WatchedProcess watch)
    {
        if (!Path.IsPathFullyQualified(watch.ExecutablePath) ||
            !LaunchPlanner.IsExecutable(watch.ExecutablePath) || !File.Exists(watch.ExecutablePath))
            throw new InvalidOperationException("The saved executable is missing or invalid.");
        if (string.Equals(watch.ExecutablePath, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The launcher cannot restart itself from this list.");
        using var process = Process.Start(new ProcessStartInfo(watch.ExecutablePath, watch.Arguments)
        {
            WorkingDirectory = Path.GetDirectoryName(watch.ExecutablePath)!,
            UseShellExecute = false
        }) ?? throw new InvalidOperationException("Windows could not start the executable.");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(uint pid, out uint session);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessCritical(SafeProcessHandle process, [MarshalAs(UnmanagedType.Bool)] out bool critical);
    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref uint length);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass, IntPtr information,
        int length, out int returnedLength);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsHungAppWindow(IntPtr window);
}
