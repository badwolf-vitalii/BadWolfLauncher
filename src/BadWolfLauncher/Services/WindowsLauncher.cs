using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using BadWolfLauncher.Core;
using Microsoft.Win32;

namespace BadWolfLauncher.Services;

internal sealed class WindowsLauncher(Func<LauncherSettings> settings) : IProgramResolver
{
    public static string DisplayName(LaunchMode mode) => mode switch
    {
        LaunchMode.TotalCommander => "Total Commander",
        LaunchMode.GitExtensions => "Git Extensions",
        LaunchMode.Cmd => "CMD",
        LaunchMode.PowerShell => "PowerShell",
        LaunchMode.NotepadPlusPlus => "Notepad++",
        LaunchMode.VisualStudio => "Visual Studio",
        _ => mode.ToString()
    };

    internal static ProcessStartInfo CreateStartInfo(LaunchPlan plan)
    {
        var info = new ProcessStartInfo(plan.FileName)
        {
            UseShellExecute = true,
            Verb = plan.Elevated ? "runas" : "",
            WorkingDirectory = plan.WorkingDirectory ?? ""
        };
        if (plan.RawArguments is not null) info.Arguments = plan.RawArguments;
        else foreach (var argument in plan.Arguments) info.ArgumentList.Add(argument);
        return info;
    }

    public static bool Launch(LaunchPlan plan)
    {
        var info = CreateStartInfo(plan);
        try
        {
            using var process = Process.Start(info);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return false; }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException(DescribeLaunchError(plan, ex), ex);
        }
    }

    internal static string DescribeLaunchError(LaunchPlan plan, Win32Exception error)
    {
        var details = $"Target: {plan.FileName}\n" +
            $"Requested mode: {(plan.Elevated ? "Administrator (runas)" : "Normal")}\n" +
            $"Working directory: {plan.WorkingDirectory ?? "(Windows default)"}\n" +
            $"Windows error: {error.NativeErrorCode} (0x{error.NativeErrorCode:X})\n\n" + error.Message;
        return error.NativeErrorCode == 1260
            ? "Windows blocked this launch through an application control policy. " +
              "Administrator elevation does not override these policies. " +
              "Compare the target and launch settings with the original shortcut, check AppLocker/CodeIntegrity logs, " +
              "and contact your system administrator if the policy blocks this application.\n\n" + details
            : "Windows could not open the requested target.\n\n" + details;
    }

    public string Resolve(LaunchMode mode)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var system = Environment.SystemDirectory;
        if (mode == LaunchMode.Explorer) return Require(Path.Combine(windows, "explorer.exe"), mode);
        if (mode == LaunchMode.Cmd) return Require(Path.Combine(system, "cmd.exe"), mode);
        if (mode == LaunchMode.PowerShell)
            return Require(Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe"), mode);

        if (settings().ProgramPaths.TryGetValue(mode, out var configured) && !string.IsNullOrWhiteSpace(configured))
            return Require(Environment.ExpandEnvironmentVariables(configured.Trim()), mode);

        var names = mode switch
        {
            LaunchMode.TotalCommander => new[] { "TOTALCMD64.EXE", "TOTALCMD.EXE" },
            LaunchMode.GitExtensions => new[] { "GitExtensions.exe" },
            LaunchMode.NotepadPlusPlus => new[] { "notepad++.exe" },
            LaunchMode.Firefox => new[] { "firefox.exe" },
            LaunchMode.VisualStudio => new[] { "devenv.exe" },
            _ => throw new ArgumentException("Unsupported external program.")
        };

        foreach (var name in names)
        {
            var registered = FindAppPath(name);
            if (registered is not null) return registered;
        }

        if (mode == LaunchMode.VisualStudio && FindVisualStudio() is string studio) return studio;
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetEnvironmentVariable("ProgramW6432") ?? "",
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Path.GetPathRoot(windows) ?? ""
        }.Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            var directories = mode switch
            {
                LaunchMode.TotalCommander => new[] { "totalcmd", "Total Commander" },
                LaunchMode.GitExtensions => new[] { "GitExtensions", "Git Extensions", @"Programs\GitExtensions", @"Programs\Git Extensions" },
                LaunchMode.NotepadPlusPlus => new[] { "Notepad++", @"Programs\Notepad++" },
                LaunchMode.Firefox => new[] { "Mozilla Firefox", @"Programs\Mozilla Firefox" },
                _ => Array.Empty<string>()
            };
            foreach (var directory in directories)
                foreach (var name in names)
                {
                    var path = Path.Combine(root, directory, name);
                    if (File.Exists(path)) return path;
                }
        }
        if (mode == LaunchMode.GitExtensions)
        {
            foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                var directory = entry.Trim().Trim('"');
                if (!Path.IsPathFullyQualified(directory)) continue;
                try
                {
                    var candidate = Path.Combine(directory, "GitExtensions.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException) { }
            }
        }
        throw new FileNotFoundException($"{DisplayName(mode)} was not found. Configure its executable path in Settings.");
    }

    private static string Require(string path, LaunchMode mode)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path) ||
            !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase))
            throw new FileNotFoundException($"{DisplayName(mode)} executable not found: {path}", path);
        return path;
    }

    private static string? FindAppPath(string name)
    {
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var key = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + name);
                if (key?.GetValue(null) is string value)
                {
                    var path = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
                    if (File.Exists(path)) return path;
                }
            }
        return null;
    }

    private static string? FindVisualStudio()
    {
        var locator = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (!File.Exists(locator)) return null;
        var info = new ProcessStartInfo(locator)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        };
        foreach (var arg in new[] { "-latest", "-products", "*", "-find", @"Common7\IDE\devenv.exe" })
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info);
        if (process is null) return null;
        var output = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(3000))
        {
            process.Kill();
            return null;
        }
        return output.GetAwaiter().GetResult().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim()).FirstOrDefault(File.Exists);
    }

    // Resolve the effective Windows open association, not a hard-coded
    // extension list. Unsupported or unavailable handlers keep Default.
    // This is a read-only Shell query; no program is started.
    internal static LaunchMode DetectFileLaunchMode(string file)
    {
        if (string.IsNullOrWhiteSpace(file) || !Path.IsPathFullyQualified(file))
            return LaunchMode.Default;
        var extension = Path.GetExtension(file);
        if (string.IsNullOrEmpty(extension) || extension.Length > 255)
            return LaunchMode.Default;
        return ClassifyAssociatedExecutable(QueryAssociation(2, extension));
    }

    internal static LaunchMode ClassifyAssociatedExecutable(string? executable)
    {
        if (string.IsNullOrWhiteSpace(executable)) return LaunchMode.Default;
        var name = Path.GetFileName(Environment.ExpandEnvironmentVariables(executable.Trim().Trim('"')));
        return name.ToLowerInvariant() switch
        {
            "notepad++.exe" => LaunchMode.NotepadPlusPlus,
            "firefox.exe" => LaunchMode.Firefox,
            "devenv.exe" or "vslauncher.exe" => LaunchMode.VisualStudio,
            _ => LaunchMode.Default
        };
    }

    public LaunchPlan ResolveElevatedAssociation(string file)
    {
        if (string.Equals(Path.GetExtension(file), ".exe", StringComparison.OrdinalIgnoreCase))
            return new(file, Array.Empty<string>(), Path.GetDirectoryName(file), true);

        // Query Windows for the effective default open command. Elevate the
        // actual executable rather than passing "runas" to a document verb
        // that usually does not exist. Reject unsupported association patterns.
        var extension = Path.GetExtension(file);
        if (string.IsNullOrEmpty(extension))
            throw new InvalidOperationException("No file extension is available for resolving the default application.");
        var executable = QueryAssociation(2, extension); // ASSOCSTR_EXECUTABLE
        var command = QueryAssociation(1, extension);    // ASSOCSTR_COMMAND
        if (executable is null || command is null)
            throw UnsupportedAssociation();
        executable = Environment.ExpandEnvironmentVariables(executable.Trim().Trim('"'));
        if (!File.Exists(executable) || !string.Equals(Path.GetExtension(executable), ".exe", StringComparison.OrdinalIgnoreCase))
            throw UnsupportedAssociation();

        var arguments = ParseCommandLine(Environment.ExpandEnvironmentVariables(command));
        if (arguments.Count == 0 || !string.Equals(Path.GetFileName(arguments[0]),
                Path.GetFileName(executable), StringComparison.OrdinalIgnoreCase))
            throw UnsupportedAssociation();

        var result = new List<string>();
        var includesFile = false;
        foreach (var argument in arguments.Skip(1))
        {
            if (argument is "%1" or "%L" or "%l" or "%V" or "%v")
            {
                result.Add(file);
                includesFile = true;
            }
            else if (argument == "%*") { }
            else if (argument.Contains('%')) throw UnsupportedAssociation();
            else result.Add(argument);
        }
        if (!includesFile) throw UnsupportedAssociation();
        // Packaged applications, DDE-only handlers and broker executables
        // cannot reliably provide an elevated application instance.
        var name = Path.GetFileName(executable);
        if (name.Equals("rundll32.exe", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("OpenWith.exe", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("LaunchWinApp.exe", StringComparison.OrdinalIgnoreCase) ||
            executable.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
            throw UnsupportedAssociation();

        if (name.Equals("notepad++.exe", StringComparison.OrdinalIgnoreCase) &&
            !result.Contains("-multiInst", StringComparer.OrdinalIgnoreCase)) result.Insert(0, "-multiInst");
        if (name.Equals("firefox.exe", StringComparison.OrdinalIgnoreCase) &&
            !result.Contains("-no-remote", StringComparer.OrdinalIgnoreCase)) result.Insert(0, "-no-remote");

        return new(executable, result, Path.GetDirectoryName(file), true);
    }

    private static Exception UnsupportedAssociation() => new InvalidOperationException(
        "The default file association does not support a reliable administrator launch. Select an explicit application instead.");

    internal static string? ResolveWebsiteExecutable(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https")) return null;

        // Ask the Shell for the effective URL handler, not a configured
        // external application or a guessed browser process name.
        const uint IsFullUri = 0x4000, IsProtocol = 0x1000;
        var value = QueryAssociation(2, uri.AbsoluteUri, IsFullUri) ??
                    QueryAssociation(2, uri.Scheme, IsProtocol);
        if (string.IsNullOrWhiteSpace(value)) return null;
        var path = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path) ||
            !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase))
            return null;

        // A broker does not identify the actual destination window.
        if (Path.GetFileName(path).ToLowerInvariant() is
            "explorer.exe" or "rundll32.exe" or "dllhost.exe" or "openwith.exe" or
            "applicationframehost.exe" or "launchwinapp.exe" or "systemsettings.exe")
            return null;
        return Path.GetFullPath(path);
    }

    private static string? QueryAssociation(uint type, string extension, uint flags = 0)
    {
        uint length = 0;
        _ = AssocQueryString(flags, type, extension, "open", null, ref length);
        if (length == 0 || length > 32768) return null;
        var result = new StringBuilder((int)length);
        return AssocQueryString(flags, type, extension, "open", result, ref length) == 0 ? result.ToString() : null;
    }

    internal static List<string> ParseCommandLine(string command)
    {
        var memory = CommandLineToArgvW(command, out var count);
        if (memory == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var args = new List<string>(count);
            for (var index = 0; index < count; index++)
                args.Add(Marshal.PtrToStringUni(Marshal.ReadIntPtr(memory, index * IntPtr.Size)) ?? "");
            return args;
        }
        finally { _ = LocalFree(memory); }
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, EntryPoint = "AssocQueryStringW")]
    private static extern int AssocQueryString(uint flags, uint str, string assoc, string? extra, StringBuilder? output, ref uint outputLength);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int argc);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
