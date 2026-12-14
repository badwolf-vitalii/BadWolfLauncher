using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace BadWolfLauncher.Services;

internal enum SystemPowerAction { ShutDown, Restart, Sleep, Hibernate, SwitchUser, SignOut }

internal static class WindowsPowerActions
{
    internal static string DisplayName(SystemPowerAction action) => action switch
    {
        SystemPowerAction.ShutDown => "Shut down",
        SystemPowerAction.Restart => "Restart",
        SystemPowerAction.Sleep => "Sleep",
        SystemPowerAction.Hibernate => "Hibernate",
        SystemPowerAction.SwitchUser => "Switch user",
        SystemPowerAction.SignOut => "Sign out",
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    internal static string? ConfirmationMessage(SystemPowerAction action) => action switch
    {
        SystemPowerAction.ShutDown => "Shut down this PC?\n\nSave your work in all open applications before continuing.",
        SystemPowerAction.Restart => "Restart this PC?\n\nSave your work in all open applications before continuing.",
        SystemPowerAction.SignOut => "Sign out of the current Windows user account?\n\nSave your work in all open applications before continuing.",
        SystemPowerAction.Sleep or SystemPowerAction.Hibernate or SystemPowerAction.SwitchUser => null,
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    // Explicit, local, non-forced commands. A positive /t implies /f in
    // shutdown.exe, so always use /t 0; /l cannot be combined with /t.
    // Never use a shell, search PATH, or pass caller-controlled arguments.
    internal static ProcessStartInfo? CreateShutdownStartInfo(SystemPowerAction action)
    {
        string[]? arguments = action switch
        {
            SystemPowerAction.ShutDown => new[] { "/s", "/t", "0" },
            SystemPowerAction.Restart => new[] { "/r", "/t", "0" },
            SystemPowerAction.SignOut => new[] { "/l" },
            SystemPowerAction.Sleep or SystemPowerAction.Hibernate or SystemPowerAction.SwitchUser => null,
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        if (arguments is null) return null;
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"))
        {
            WorkingDirectory = Environment.SystemDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return info;
    }

    internal static async Task ExecuteAsync(SystemPowerAction action)
    {
        var info = CreateShutdownStartInfo(action);
        if (info is not null)
        {
            using var process = Process.Start(info) ?? throw new InvalidOperationException("Windows shutdown.exe could not be started.");
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            try
            {
                await Task.WhenAll(process.WaitForExitAsync(), output, error)
                    .WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // A request might already have been accepted by Windows.
                // Do not retry automatically or attempt to abort it.
                throw new TimeoutException("Windows did not confirm the request in time. Check the system state before retrying.");
            }
            if (process.ExitCode != 0)
            {
                var details = (await error.ConfigureAwait(false)).Trim();
                if (details.Length == 0) details = (await output.ConfigureAwait(false)).Trim();
                throw new InvalidOperationException($"Windows rejected the request (exit code {process.ExitCode})." +
                    (details.Length == 0 ? "" : "\n" + details));
            }
            return;
        }

        // SetSuspendState can return only after resume. Keep it off the WPF
        // dispatcher; the UI and session-ending messages must remain responsive.
        await Task.Run(() =>
        {
            switch (action)
            {
                case SystemPowerAction.Sleep:
                case SystemPowerAction.Hibernate:
                    Suspend(action == SystemPowerAction.Hibernate);
                    break;
                case SystemPowerAction.SwitchUser:
                    // WTS_CURRENT_SERVER_HANDLE, WTS_CURRENT_SESSION. This
                    // disconnects, rather than logs off, the current session.
                    if (!WTSDisconnectSession(IntPtr.Zero, uint.MaxValue, false))
                        throw NativeFailure("Windows could not switch users.", Marshal.GetLastWin32Error());
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(action));
            }
        }).ConfigureAwait(false);
    }

    private static void Suspend(bool hibernate)
    {
        if (hibernate && !IsPwrHibernateAllowed())
            throw new InvalidOperationException("Hibernation is unavailable. Enable it in Windows power settings if the PC supports it.");

        // Enable only a privilege already assigned to the current account;
        // never elevate. Restore the original token state even on failure.
        if (!OpenProcessToken(GetCurrentProcess(), 0x20 | 0x08, out var token))
            throw NativeFailure("Could not access the current Windows security token.", Marshal.GetLastWin32Error());
        using (token)
        {
            if (!LookupPrivilegeValue(null, "SeShutdownPrivilege", out var luid))
                throw NativeFailure("Could not find the Windows shutdown privilege.", Marshal.GetLastWin32Error());

            var requested = new TokenPrivileges { Count = 1, Luid = luid, Attributes = 2 };
            var adjusted = AdjustTokenPrivileges(token, false, ref requested, Marshal.SizeOf<TokenPrivileges>(),
                out var previous, out _);
            var error = Marshal.GetLastWin32Error();
            if (!adjusted || error != 0)
                throw NativeFailure("The current Windows account cannot request this power state.", error);
            try
            {
                if (!SetSuspendState(hibernate, false, false))
                    throw NativeFailure(hibernate ? "Windows could not hibernate." : "Windows could not enter sleep.",
                        Marshal.GetLastWin32Error());
            }
            finally
            {
                if (previous.Count != 0 &&
                    !RestoreTokenPrivileges(token, false, ref previous, 0, IntPtr.Zero, IntPtr.Zero))
                    Trace.TraceWarning("Could not restore the original Windows shutdown privilege state.");
            }
        }
    }

    private static Win32Exception NativeFailure(string message, int error) =>
        new(error, message + " " + new Win32Exception(error).Message);

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges { public uint Count; public Luid Luid; public uint Attributes; }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", EntryPoint = "LookupPrivilegeValueW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValue(string? system, string name, out Luid luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle token, bool disableAll,
        ref TokenPrivileges state, int bufferLength, out TokenPrivileges previous, out int returnLength);

    [DllImport("advapi32.dll", EntryPoint = "AdjustTokenPrivileges", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RestoreTokenPrivileges(SafeAccessTokenHandle token, bool disableAll,
        ref TokenPrivileges state, int bufferLength, IntPtr previous, IntPtr returnLength);

    [DllImport("powrprof.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool IsPwrHibernateAllowed();

    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SetSuspendState([MarshalAs(UnmanagedType.U1)] bool hibernate,
        [MarshalAs(UnmanagedType.U1)] bool force, [MarshalAs(UnmanagedType.U1)] bool disableWakeEvents);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSDisconnectSession(IntPtr server, uint session, bool wait);
}
