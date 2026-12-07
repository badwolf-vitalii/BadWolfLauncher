using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace BadWolfLauncher.Services;

// Fetch uses the configured default remote/refspec just like "git fetch"
// from the repository. No shell, pull, merge, or elevated Git process.
internal static class GitFetchService
{
    internal static string ResolveGitExecutable()
    {
        // Never look for git.exe in the shortcut's working directory or a
        // relative PATH entry. Respect an explicitly configured absolute PATH.
        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var directory = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(directory)) continue;
            try
            {
                var candidate = Path.Combine(directory, "git.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { }
        }

        foreach (var root in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetEnvironmentVariable("ProgramW6432") ?? "",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs")
        })
        {
            if (!Path.IsPathFullyQualified(root)) continue;
            foreach (var subdirectory in new[] { "cmd", "bin" })
            {
                var candidate = Path.Combine(root, "Git", subdirectory, "git.exe");
                if (File.Exists(candidate)) return candidate;
            }
        }
        throw new FileNotFoundException("Git was not found. Install Git for Windows or add its executable directory to PATH.");
    }

    internal static ProcessStartInfo CreateStartInfo(string executable, string repository)
    {
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = repository,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true
        };
        info.ArgumentList.Add("-C");
        info.ArgumentList.Add(repository);
        info.ArgumentList.Add("fetch");
        // Do not let inherited repository-local overrides redirect the
        // fetch to a different worktree or object store.
        foreach (var name in new[] { "GIT_DIR", "GIT_WORK_TREE", "GIT_COMMON_DIR", "GIT_INDEX_FILE",
            "GIT_OBJECT_DIRECTORY", "GIT_ALTERNATE_OBJECT_DIRECTORIES", "GIT_NAMESPACE", "GIT_PREFIX",
            "GIT_QUARANTINE_PATH", "GIT_IMPLICIT_WORK_TREE" })
            info.Environment.Remove(name);
        // The launcher has no console for interactive credential prompts.
        // Existing credentials/SSH configuration can still be used.
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        info.Environment["GCM_INTERACTIVE"] = "never";
        return info;
    }

    internal static async Task FetchAsync(string repository, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        using var process = new Process { StartInfo = CreateStartInfo(ResolveGitExecutable(), repository) };
        timeout.Token.ThrowIfCancellationRequested();
        if (!process.Start()) throw new InvalidOperationException("Git could not be started.");
        try
        {
            process.StandardInput.Close();
            // Drain both streams concurrently without retaining remote
            // output, which may contain private repository/credential data.
            await Task.WhenAll(process.WaitForExitAsync(timeout.Token),
                process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, timeout.Token),
                process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token))
                .WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch
        {
            // Stop the fetch and its credential/transport subprocesses on
            // cancellation or failure. Never wait indefinitely for a pipe.
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            cancellationToken.ThrowIfCancellationRequested();
            if (timeout.IsCancellationRequested)
                throw new TimeoutException("Git fetch did not finish within three minutes.");
            throw;
        }

        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Git fetch failed (exit code {process.ExitCode}). Check the repository's remote and credentials by running git fetch in a terminal.");
    }
}
