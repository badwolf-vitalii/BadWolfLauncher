using System;
using System.IO;
using Microsoft.Win32;

namespace BadWolfLauncher.Services;

internal static class WindowsStartup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static void EnsureEnabled()
    {
        var path = Environment.ProcessPath ?? throw new InvalidOperationException("The launcher executable path is unavailable.");
        if (!File.Exists(path) || string.Equals(Path.GetFileName(path), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Run the launcher executable directly to enable Windows startup.");
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, true)
            ?? throw new InvalidOperationException("Cannot access the Windows startup registry key.");
        var command = "\"" + path + "\"";
        if (!string.Equals(key.GetValue("BadWolfLauncher") as string, command, StringComparison.OrdinalIgnoreCase))
            key.SetValue("BadWolfLauncher", command, RegistryValueKind.String);
    }
}
