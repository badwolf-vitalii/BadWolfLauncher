using System;
using System.IO;
using System.Text.Json;

namespace BadWolfLauncher.Core;

public static class ShortcutExchange
{
    public const int FormatVersion = 2;
    public const long MaxFileBytes = 32 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private sealed record Archive(int Version, LauncherState Data);

    public static void Export(string path, LauncherState state)
    {
        state.Validate();
        var target = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Create(temporary))
            {
                JsonSerializer.Serialize(stream, new Archive(FormatVersion, state), Options);
                if (stream.Length > MaxFileBytes)
                    throw new InvalidDataException("The exported library exceeds the supported archive size.");
            }
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public static LauncherState Import(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxFileBytes)
            throw new InvalidDataException("The archive exceeds the supported file size (32 MiB).");
        var archive = JsonSerializer.Deserialize<Archive>(stream, Options);
        if (archive is null || (archive.Version != 1 && archive.Version != FormatVersion) || archive.Data is null)
            throw new InvalidDataException("This is not a supported BadWolfLauncher archive.");
        archive.Data.Validate();
        foreach (var entry in archive.Data.Shortcuts)
            LaunchPlanner.ValidateTarget(entry.Kind, entry.Target);
        return archive.Data.NormalizeOrder();
    }
}
