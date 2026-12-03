using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace BadWolfLauncher.Core;

public sealed record LauncherArchive(int Version, LauncherState Data, LauncherSettings? Settings);

public static class ShortcutExchange
{
    public const int FormatVersion = 3;
    public const long MaxFileBytes = 32 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static void Export(string path, LauncherState state, LauncherSettings settings)
    {
        state.Validate();
        SettingsStore.Validate(settings);
        var target = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Create(temporary))
            {
                JsonSerializer.Serialize(stream, new LauncherArchive(FormatVersion, state, settings), Options);
                if (stream.Length > MaxFileBytes)
                    throw new InvalidDataException("The exported archive exceeds the supported size.");
            }
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public static LauncherArchive Import(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxFileBytes)
            throw new InvalidDataException("The archive exceeds the supported file size (32 MiB).");
        var archive = JsonSerializer.Deserialize<LauncherArchive>(stream, Options);
        if (archive is null || archive.Version is < 1 or > FormatVersion || archive.Data is null)
            throw new InvalidDataException("This is not a supported BadWolfLauncher archive.");
        archive.Data.Validate();
        foreach (var entry in archive.Data.Shortcuts)
            LaunchPlanner.ValidateTarget(entry.Kind, entry.Target);
        // Versions 1 and 2 contained only the library. They must never replace
        // the receiving computer's settings, even if an extra field is present.
        var settings = archive.Version == FormatVersion
            ? PrepareImportedSettings(archive.Settings ?? throw new InvalidDataException("The archive is missing its settings."))
            : null;
        return archive with { Data = archive.Data.NormalizeOrder(), Settings = settings };
    }

    private static LauncherSettings PrepareImportedSettings(LauncherSettings settings)
    {
        SettingsStore.Validate(settings);
        var paths = new Dictionary<LaunchMode, string>();
        foreach (var (mode, value) in settings.ProgramPaths)
        {
            if (mode is not (LaunchMode.TotalCommander or LaunchMode.GitExtensions or
                LaunchMode.NotepadPlusPlus or LaunchMode.Firefox or LaunchMode.VisualStudio) ||
                string.IsNullOrWhiteSpace(value)) continue;

            var trimmed = value.Trim();
            var expanded = Environment.ExpandEnvironmentVariables(trimmed);
            // Do not guess a different executable or retain an invalid override.
            // A missing dictionary entry is an empty field in Settings and
            // leaves the existing automatic detection mechanism available.
            if (Path.IsPathFullyQualified(expanded) && LaunchPlanner.IsExecutable(expanded) && File.Exists(expanded))
                paths.Add(mode, trimmed);
        }
        return settings with { ProgramPaths = paths };
    }
}
