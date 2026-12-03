using System;
using System.IO;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace BadWolfLauncher.Services;

// All startup operations are restricted to our own current-user registry value.
// The key path and executable provider can be substituted by the smoke tests.
[SupportedOSPlatform("windows")]
internal sealed class WindowsStartup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "BadWolfLauncher";
    private readonly string _keyPath;
    private readonly Func<string?> _processPath;

    public WindowsStartup(string keyPath = RunKey, Func<string?>? processPath = null)
    {
        _keyPath = keyPath;
        _processPath = processPath ?? (() => Environment.ProcessPath);
    }

    internal sealed record Registration(object Value, RegistryValueKind Kind);

    public Registration? ReadRegistration()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_keyPath);
        var value = key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return value is null ? null : new Registration(value, key!.GetValueKind(ValueName));
    }

    public void RestoreRegistration(Registration? registration)
    {
        if (registration is null)
        {
            using var existing = Registry.CurrentUser.OpenSubKey(_keyPath, writable: true);
            existing?.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }

        using var key = Registry.CurrentUser.CreateSubKey(_keyPath, writable: true)
            ?? throw new InvalidOperationException("Cannot access the Windows startup registry key.");
        key.SetValue(ValueName, registration.Value, registration.Kind);
    }

    public void SetEnabled(bool enabled)
    {
        if (!enabled)
        {
            RestoreRegistration(null);
            return;
        }

        var path = _processPath() ?? throw new InvalidOperationException("The launcher executable path is unavailable.");
        if (!File.Exists(path) || string.Equals(Path.GetFileName(path), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Run the launcher executable directly to enable Windows startup.");

        var command = "\"" + path + "\"";
        var existing = ReadRegistration();
        if (existing?.Kind == RegistryValueKind.String &&
            string.Equals(existing.Value as string, command, StringComparison.OrdinalIgnoreCase))
            return;

        RestoreRegistration(new Registration(command, RegistryValueKind.String));
    }
}
