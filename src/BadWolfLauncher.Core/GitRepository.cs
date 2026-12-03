using System;
using System.IO;
using System.Security;

namespace BadWolfLauncher.Core;

internal static class GitRepository
{
    // Discover the nearest repository by reading Git metadata only. Do not
    // invoke Git, initialize a repository or modify any of its contents.
    internal static string? FindRoot(string path)
    {
        try
        {
            for (var directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
            {
                var root = directory.FullName;
                var marker = Path.Combine(root, ".git");
                if (Directory.Exists(marker))
                    return IsGitDirectory(marker) ? root : null;

                if (File.Exists(marker))
                {
                    var value = ReadSmallFile(marker);
                    if (value is null || !value.StartsWith("gitdir: ", StringComparison.Ordinal))
                        return null;
                    var gitDir = Path.GetFullPath(value[8..].Trim(), root);
                    return IsGitDirectory(gitDir) ? root : null;
                }

                // Bare repositories have their metadata directly in the root.
                // Do not mistake a working tree's internal .git folder for
                // its root when the original path was inside that folder.
                if (string.Equals(root, path, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(directory.Name, ".git", StringComparison.OrdinalIgnoreCase) &&
                    IsGitDirectory(root))
                    return root;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or SecurityException)
        {
            // Unreadable or invalid metadata is not a confirmed repository.
        }
        return null;
    }

    private static bool IsGitDirectory(string gitDir)
    {
        var head = ReadSmallFile(Path.Combine(gitDir, "HEAD"));
        if (head is null || !(head.StartsWith("ref: refs/", StringComparison.Ordinal) ||
            (head.Length is 40 or 64 && IsHex(head)))) return false;
        var common = gitDir;
        var commonFile = Path.Combine(gitDir, "commondir");
        if (File.Exists(commonFile))
        {
            var value = ReadSmallFile(commonFile);
            if (string.IsNullOrWhiteSpace(value)) return false;
            common = Path.GetFullPath(value, gitDir);
        }
        return Directory.Exists(Path.Combine(common, "objects")) &&
            (Directory.Exists(Path.Combine(common, "refs")) || Directory.Exists(Path.Combine(common, "reftable")));
    }

    private static string? ReadSmallFile(string path)
    {
        if (!File.Exists(path)) return null;
        using var reader = new StreamReader(path);
        var buffer = new char[4097];
        var read = reader.ReadBlock(buffer, 0, buffer.Length);
        return read == buffer.Length ? null : new string(buffer, 0, read).Trim();
    }

    private static bool IsHex(string value)
    {
        foreach (var character in value)
            if (!Uri.IsHexDigit(character)) return false;
        return true;
    }
}
