using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace BadWolfLauncher.Core;

public sealed record LaunchPlan(string FileName, IReadOnlyList<string> Arguments, string? WorkingDirectory,
    bool Elevated, string? RawArguments = null)
{
    // Only actual Git Extensions repository plans have this metadata.
    // Explorer fallback must never trigger a fetch.
    public string? GitRepositoryRoot { get; init; }
}

public interface IProgramResolver
{
    string Resolve(LaunchMode mode);
    LaunchPlan ResolveElevatedAssociation(string file);
}

public sealed class LaunchPlanner(IProgramResolver programs)
{
    public static void ValidateTarget(ShortcutKind kind, string target)
    {
        if (string.IsNullOrWhiteSpace(target))
            throw new ArgumentException("Enter a target.");
        if (kind == ShortcutKind.Websites)
        {
            if (!Uri.TryCreate(target, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                string.IsNullOrWhiteSpace(uri.Host))
                throw new ArgumentException("Enter a valid HTTP or HTTPS website URL.");
            return;
        }
        if (!Path.IsPathFullyQualified(target))
            throw new ArgumentException("Enter an absolute file or folder path.");
        if (kind == ShortcutKind.Applications && !IsExecutable(target) && !IsShellShortcut(target))
            throw new ArgumentException("Select an executable (.exe) or Windows shortcut (.lnk).");
    }

    public static bool IsExecutable(string path) =>
        string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase);

    public static bool IsShellShortcut(string path) =>
        string.Equals(Path.GetExtension(path), ".lnk", StringComparison.OrdinalIgnoreCase);

    internal static bool AreArgumentsValid(ShortcutKind kind, string target, string? arguments) =>
        string.IsNullOrEmpty(arguments) ||
        (kind == ShortcutKind.Applications && IsExecutable(target) &&
         arguments.Length <= 32767 && arguments.IndexOfAny(new[] { '\0', '\r', '\n' }) < 0);

    public static void ValidateArguments(ShortcutKind kind, string target, string? arguments)
    {
        if (!AreArgumentsValid(kind, target, arguments))
            throw new ArgumentException("Custom launch arguments require an executable (.exe) and a single valid command line. Windows shortcuts (.lnk) retain their own arguments.");
    }

    public LaunchPlan Create(Shortcut entry, bool elevated) => Create(entry, entry.EffectiveMode, elevated);

    public LaunchPlan Create(Shortcut entry, LaunchMode mode, bool elevated)
    {
        ValidateTarget(entry.Kind, entry.Target);
        ValidateArguments(entry.Kind, entry.Target, entry.LaunchArguments);
        if (entry.Kind == ShortcutKind.Websites)
        {
            if (elevated) throw new InvalidOperationException("Websites cannot be launched as administrator.");
            return new(entry.Target, Array.Empty<string>(), null, false);
        }

        var path = Path.GetFullPath(entry.Target);
        if (entry.Kind == ShortcutKind.Folders)
        {
            if (!Directory.Exists(path)) throw new DirectoryNotFoundException($"Folder not found: {path}");
            return Folder(path, mode, elevated);
        }
        if (!File.Exists(path)) throw new FileNotFoundException($"File not found: {path}", path);
        var directory = Path.GetDirectoryName(path);
        if (entry.Kind == ShortcutKind.Applications)
        {
            // Let Windows resolve an explicitly selected shortcut's target,
            // arguments and working directory. Never retry a policy-denied
            // launch through a different target or mechanism.
            return new(path, Array.Empty<string>(), IsShellShortcut(path) ? null : directory, elevated,
                RawArguments: string.IsNullOrEmpty(entry.LaunchArguments) ? null : entry.LaunchArguments);
        }

        return mode switch
        {
            LaunchMode.Default => elevated
                ? programs.ResolveElevatedAssociation(path)
                : new(path, Array.Empty<string>(), directory, false),
            LaunchMode.NotepadPlusPlus => new(programs.Resolve(mode),
                elevated ? new[] { "-multiInst", path } : new[] { path }, directory, elevated),
            LaunchMode.Firefox => new(programs.Resolve(mode),
                elevated ? new[] { "-no-remote", path } : new[] { path }, directory, elevated),
            LaunchMode.VisualStudio => new(programs.Resolve(mode), new[] { path }, directory, elevated),
            _ => throw new ArgumentException("Choose a supported file launch mode.")
        };
    }

    private LaunchPlan Folder(string path, LaunchMode mode, bool elevated)
    {
        switch (mode)
        {
            case LaunchMode.Explorer:
                return new(programs.Resolve(mode), new[] { path }, null, false);
            case LaunchMode.GitExtensions:
                var repository = GitRepository.FindRoot(path);
                // Only an actual repository requires Git Extensions. An ordinary
                // folder follows the existing non-elevated Explorer behavior.
                return repository is null
                    ? Folder(path, LaunchMode.Explorer, elevated)
                    : new LaunchPlan(programs.Resolve(mode), new[] { "browse", repository }, repository, elevated)
                    { GitRepositoryRoot = repository };
            case LaunchMode.TotalCommander:
                return new(programs.Resolve(mode), new[] { "/N", "/L=" + path }, path, elevated);
            case LaunchMode.PowerShell:
                var script = "Set-Location -LiteralPath '" + path.Replace("'", "''") + "'";
                var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
                return new(programs.Resolve(mode), new[] { "-NoLogo", "-NoProfile", "-NoExit", "-EncodedCommand", encoded }, path, elevated);
            case LaunchMode.Cmd:
                // CMD expands percent expressions even inside double quotes.
                // For local paths containing %, rely on its working directory
                // instead of interpolating the target into a shell command.
                if (path.Contains('%'))
                {
                    if (path.StartsWith(@"\\", StringComparison.Ordinal))
                        throw new InvalidOperationException("CMD cannot safely open a UNC path containing a percent sign.");
                    return new(programs.Resolve(mode), new[] { "/D", "/V:OFF" }, path, elevated);
                }
                // /D disables AutoRun; /V:OFF disables delayed expansion.
                // pushd also supports UNC shares. A quoted absolute path cannot
                // contain a literal double quote on Windows.
                return new(programs.Resolve(mode), Array.Empty<string>(),
                    path.StartsWith(@"\\", StringComparison.Ordinal) ? null : path, elevated,
                    "/D /E:ON /V:OFF /K pushd \"" + path + "\"");
            default:
                throw new ArgumentException("Choose a supported folder launch mode.");
        }
    }
}
