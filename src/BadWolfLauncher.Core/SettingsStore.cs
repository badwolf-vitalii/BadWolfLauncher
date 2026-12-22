using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace BadWolfLauncher.Core;

public sealed class SettingsStore
{
    private readonly string _path;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public string DataDirectory => Path.GetDirectoryName(_path)!;

    public SettingsStore(string path) => _path = Path.GetFullPath(path);

    public LauncherSettings Load()
    {
        if (!File.Exists(_path)) return new();
        var settings = JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(_path), Options)
            ?? throw new InvalidDataException("The launcher settings are invalid.");
        Validate(settings);
        return settings;
    }

    internal static void Validate(LauncherSettings settings)
    {
        if (settings is null || settings.Hotkey is null || settings.ProgramPaths is null ||
            string.IsNullOrWhiteSpace(settings.Hotkey.Key) || !Enum.IsDefined(settings.Theme) ||
            !LauncherZoom.IsValid(settings.ZoomPercent) ||
            !LauncherBackgroundTransparency.IsValid(settings.BackgroundTransparencyPercent) ||
            settings.WatchedProcesses is null || settings.WatchedProcesses.Any(x => x is null ||
                string.IsNullOrWhiteSpace(x.Name) || string.IsNullOrWhiteSpace(x.ExecutablePath) ||
                !Path.IsPathFullyQualified(x.ExecutablePath) || !LaunchPlanner.IsExecutable(x.ExecutablePath) || x.Arguments is null) ||
            settings.WatchedProcesses.Select(x => x.ExecutablePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != settings.WatchedProcesses.Length)
            throw new InvalidDataException("The launcher settings are invalid.");
    }

    public void Save(LauncherSettings settings)
    {
        Validate(settings);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, Options));
            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}

