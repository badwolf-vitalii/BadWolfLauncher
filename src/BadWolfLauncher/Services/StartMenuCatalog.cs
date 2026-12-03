using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace BadWolfLauncher.Services;

// A read-only catalog of classic shortcuts. This service does not resolve
// executable targets, start processes, modify shortcuts or change policy.
internal sealed record StartMenuShortcut(string FilePath, string Name, string DisplayName);

internal static class StartMenuCatalog
{
    internal static IReadOnlyList<StartMenuShortcut> Read() => Read(new[]
    {
        (Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Current user"),
        (Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "All users")
    });

    internal static IReadOnlyList<StartMenuShortcut> Read(IEnumerable<(string Directory, string Scope)> roots)
    {
        var result = new List<StartMenuShortcut>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System,
            MatchCasing = MatchCasing.CaseInsensitive,
            MaxRecursionDepth = 32
        };
        foreach (var (directory, scope) in roots)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) continue;
            foreach (var path in Directory.EnumerateFiles(directory, "*.lnk", options))
            {
                if (!string.Equals(Path.GetExtension(path), ".lnk", StringComparison.OrdinalIgnoreCase) ||
                    !seen.Add(path)) continue;
                var name = Path.GetFileNameWithoutExtension(path);
                var display = Path.ChangeExtension(Path.GetRelativePath(directory, path), null);
                result.Add(new StartMenuShortcut(path, name, $"{display} ({scope})"));
            }
        }

        return result.OrderBy(x => x.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
}
