using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using BadWolfLauncher.Core;

namespace BadWolfLauncher.Services;

// Read only the current user's system-maintained Recent category. No history
// is collected, persisted, modified, or inferred from unrelated applications.
internal sealed record RecentDocument(string Path, string Executable,
    IReadOnlyList<string> ApplicationArguments, string? WorkingDirectory)
{
    public string Name => System.IO.Path.GetFileName(Path);

    internal LaunchPlan CreatePlan(bool elevated)
    {
        if (!File.Exists(Executable))
            throw new FileNotFoundException("Application not found: " + Executable, Executable);
        if (!File.Exists(Path))
            throw new FileNotFoundException("Recent file not found: " + Path, Path);
        var arguments = ApplicationArguments.ToList();
        if (elevated && System.IO.Path.GetFileName(Executable).Equals("notepad++.exe", StringComparison.OrdinalIgnoreCase) &&
            !arguments.Contains("-multiInst", StringComparer.OrdinalIgnoreCase)) arguments.Insert(0, "-multiInst");
        if (elevated && System.IO.Path.GetFileName(Executable).Equals("firefox.exe", StringComparison.OrdinalIgnoreCase) &&
            !arguments.Contains("-no-remote", StringComparer.OrdinalIgnoreCase)) arguments.Insert(0, "-no-remote");
        arguments.Add(Path);
        return new(Executable, arguments, WorkingDirectory, elevated);
    }
}

internal static class RecentDocuments
{
    private static readonly Guid DocumentListsClass = new("86BEC222-30F2-47E0-9F25-60D11CD75C28");
    private static readonly Guid ShellLinkClass = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid UnknownId = new("00000000-0000-0000-C000-000000000046");
    private const uint FileSystemPath = 0x80058000;
    private const int BufferSize = 32768;

    private sealed record ApplicationTarget(string Executable, string Arguments, string? Directory, string? AppId);

    internal static IReadOnlyList<RecentDocument> Read(Shortcut shortcut)
    {
        if (shortcut.Kind != ShortcutKind.Applications) return Array.Empty<RecentDocument>();
        try
        {
            var target = ReadTarget(shortcut);
            if (target is null) return Array.Empty<RecentDocument>();
            var appId = target.AppId ?? FindAppId(shortcut.Target, target);
            if (string.IsNullOrWhiteSpace(appId)) return Array.Empty<RecentDocument>();
            var paths = ReadRecentPaths(appId, target.Executable);
            return BuildDocuments(target.Executable, target.Arguments, target.Directory, paths);
        }
        catch (Exception ex) when (Unavailable(ex))
        {
            return Array.Empty<RecentDocument>();
        }
    }

    private static bool Unavailable(Exception ex) =>
        ex is COMException or InvalidCastException or IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException
            or System.Security.SecurityException or System.ComponentModel.Win32Exception;

    private static bool SamePath(string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second) ||
            !System.IO.Path.IsPathFullyQualified(first) || !System.IO.Path.IsPathFullyQualified(second))
            return false;
        try
        {
            return string.Equals(System.IO.Path.GetFullPath(first), System.IO.Path.GetFullPath(second),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
    }

    private static ApplicationTarget? ReadTarget(Shortcut shortcut)
    {
        LaunchPlanner.ValidateTarget(shortcut.Kind, shortcut.Target);
        LaunchPlanner.ValidateArguments(shortcut.Kind, shortcut.Target, shortcut.LaunchArguments);
        if (!File.Exists(shortcut.Target)) return null;
        var path = System.IO.Path.GetFullPath(shortcut.Target);
        var result = LaunchPlanner.IsShellShortcut(path)
            ? ReadLinkFile(path)
            : new ApplicationTarget(path, shortcut.LaunchArguments ?? "", System.IO.Path.GetDirectoryName(path), null);
        return result is not null && System.IO.Path.IsPathFullyQualified(result.Executable) &&
            LaunchPlanner.IsExecutable(result.Executable) && File.Exists(result.Executable) ? result : null;
    }

    // Shell links are read without Resolve, saving, or launching anything.
    private static ApplicationTarget? ReadLinkFile(string path)
    {
        object? link = null;
        try
        {
            link = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellLinkClass, true)!);
            if (link is not IPersistFile persist || link is not IShellLinkW shellLink) return null;
            persist.Load(path, 0); // STGM_READ
            return ReadLink(shellLink, ReadExplicitId(link));
        }
        catch (Exception ex) when (Unavailable(ex)) { return null; }
        finally { Release(link); }
    }

    private static ApplicationTarget? ReadLink(IShellLinkW link, string? appId = null)
    {
        var path = new StringBuilder(BufferSize);
        var arguments = new StringBuilder(BufferSize);
        var directory = new StringBuilder(BufferSize);
        if (link.GetPath(path, path.Capacity, IntPtr.Zero, 0) < 0 || path.Length == 0) return null;
        if (link.GetArguments(arguments, arguments.Capacity) < 0) return null;
        _ = link.GetWorkingDirectory(directory, directory.Capacity);
        return new(path.ToString(), arguments.ToString(), directory.Length == 0 ? null : directory.ToString(), appId);
    }

    private static string? ReadExplicitId(object link)
    {
        if (link is not IPropertyStore store) return null;
        var key = new PropertyKey { FormatId = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };
        var value = default(PropVariant);
        try
        {
            return store.GetValue(ref key, out value) >= 0 && value.Type == 31
                ? Marshal.PtrToStringUni(value.Pointer) : null; // VT_LPWSTR
        }
        finally { _ = PropVariantClear(ref value); }
    }

    // AppsFolder exposes installed application IDs. Match a real target path,
    // never a display name or a guessed app-ID hash. A direct executable can
    // also inherit an explicit ID from a matching Start-menu link.
    private static string? FindAppId(string originalPath, ApplicationTarget target)
    {
        var exact = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        object? shell = null, folder = null, items = null;
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type is not null) shell = Activator.CreateInstance(type);
            if (shell is not null) folder = ((dynamic)shell).NameSpace("shell:AppsFolder");
            if (folder is not null) items = ((dynamic)folder).Items();
            if (items is not null)
            {
                var count = (int)((dynamic)items).Count;
                for (var index = 0; index < count; index++)
                {
                    object? item = null, link = null;
                    try
                    {
                        item = ((dynamic)items).Item(index);
                        if (item is null) continue;
                        var appId = Property(item, "System.AppUserModel.ID");
                        if (string.IsNullOrWhiteSpace(appId)) appId = ((dynamic)item).Path as string;
                        if (string.IsNullOrWhiteSpace(appId)) continue;
                        var path = Property(item, "System.Link.TargetParsingPath");
                        var sourcePath = Property(item, "System.ItemPathDisplay");
                        if (SamePath(sourcePath, originalPath) && LaunchPlanner.IsShellShortcut(originalPath))
                        {
                            exact.Add(appId);
                            continue;
                        }
                        if (SamePath(path, target.Executable) && string.IsNullOrWhiteSpace(target.Arguments))
                        {
                            candidates.Add(appId);
                            continue;
                        }
                        if ((bool)((dynamic)item).IsLink)
                        {
                            link = ((dynamic)item).GetLink;
                            if (link is not null && SamePath(((dynamic)link).Path as string, target.Executable) &&
                                string.Equals(((dynamic)link).Arguments as string ?? "", target.Arguments, StringComparison.Ordinal))
                                candidates.Add(appId);
                        }
                    }
                    catch (Exception ex) when (Unavailable(ex)) { }
                    finally { Release(link); Release(item); }
                }
            }
        }
        catch (Exception ex) when (Unavailable(ex)) { }
        finally { Release(items); Release(folder); Release(shell); }
        if (exact.Count != 0) return exact.Count == 1 ? exact.Single() : null;

        try
        {
            foreach (var shortcut in StartMenuCatalog.Read())
            {
                var link = ReadLinkFile(shortcut.FilePath);
                if (link is not null && !string.IsNullOrWhiteSpace(link.AppId) &&
                    SamePath(link.Executable, target.Executable) &&
                    string.Equals(link.Arguments, target.Arguments, StringComparison.Ordinal))
                    candidates.Add(link.AppId);
            }
        }
        catch (Exception ex) when (Unavailable(ex)) { }
        return candidates.Count == 1 ? candidates.Single() : null;
    }

    private static string? Property(object item, string name)
    {
        try { return ((dynamic)item).ExtendedProperty(name) as string; }
        catch (Exception ex) when (Unavailable(ex)) { return null; }
    }

    internal static IReadOnlyList<string> ReadRecentPaths(string appId, string executable)
    {
        if (string.IsNullOrWhiteSpace(appId)) return Array.Empty<string>();
        var paths = new List<string>();
        object? instance = null, collection = null;
        try
        {
            instance = Activator.CreateInstance(Type.GetTypeFromCLSID(DocumentListsClass, true)!);
            if (instance is not IApplicationDocumentLists lists || lists.SetAppID(appId) < 0)
                return paths;
            var arrayId = typeof(IObjectArray).GUID;
            if (lists.GetList(0, 100, ref arrayId, out collection) < 0 ||
                collection is not IObjectArray array || array.GetCount(out var count) < 0)
                return paths;
            for (uint index = 0; index < Math.Min(count, 100u); index++)
            {
                object? item = null;
                try
                {
                    var unknown = UnknownId;
                    if (array.GetAt(index, ref unknown, out item) < 0 || item is null) continue;
                    if (item is IShellItem shellItem)
                    {
                        var path = IntPtr.Zero;
                        try
                        {
                            if (shellItem.GetDisplayName(FileSystemPath, out path) >= 0 &&
                                Marshal.PtrToStringUni(path) is string file)
                                paths.Add(file);
                        }
                        finally { if (path != IntPtr.Zero) Marshal.FreeCoTaskMem(path); }
                    }
                    else if (item is IShellLinkW shellLink && ReadLink(shellLink) is ApplicationTarget link)
                    {
                        if (SamePath(link.Executable, executable))
                        {
                            // Only accept one unambiguous file argument from a
                            // destination belonging to this executable. Never
                            // execute the stored command or arbitrary tasks.
                            var files = ParseArguments(link.Arguments).Where(IsDocumentPath).ToArray();
                            if (files.Length == 1) paths.Add(files[0]);
                        }
                        else if (string.IsNullOrWhiteSpace(link.Arguments) && IsDocumentPath(link.Executable))
                            paths.Add(link.Executable);
                    }
                }
                catch (Exception ex) when (Unavailable(ex)) { }
                finally { Release(item); }
            }
        }
        catch (Exception ex) when (Unavailable(ex)) { }
        finally { Release(collection); Release(instance); }
        return paths;
    }

    internal static IReadOnlyList<RecentDocument> BuildDocuments(string executable, string arguments,
        string? workingDirectory, IEnumerable<string> paths)
    {
        var parsed = ParseArguments(arguments);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<RecentDocument>();
        foreach (var path in paths)
        {
            if (!IsDocumentPath(path)) continue;
            try
            {
                var fullPath = System.IO.Path.GetFullPath(path);
                if (!seen.Add(fullPath)) continue;
                result.Add(new(fullPath, executable, parsed, workingDirectory ?? System.IO.Path.GetDirectoryName(executable)));
            }
            catch (Exception ex) when (Unavailable(ex)) { }
        }
        return result;
    }

    private static bool IsDocumentPath(string path) =>
        !string.IsNullOrWhiteSpace(path) && System.IO.Path.IsPathFullyQualified(path) &&
        !LaunchPlanner.IsExecutable(path) && !LaunchPlanner.IsShellShortcut(path) &&
        // Stale/network files are validated only when selected; do not
        // synchronously probe remote destinations just to build a menu.
        (path.StartsWith(@"\\", StringComparison.Ordinal) || !Directory.Exists(path));

    private static IReadOnlyList<string> ParseArguments(string arguments) =>
        string.IsNullOrWhiteSpace(arguments) ? Array.Empty<string>() :
            WindowsLauncher.ParseCommandLine("\"launcher.exe\" " + arguments).Skip(1).ToArray();

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) _ = Marshal.ReleaseComObject(value);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { public Guid FormatId; public uint Id; }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public IntPtr Pointer;
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant variant);

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("3C594F9F-9F30-47A1-979A-C9E83D3D0A06"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationDocumentLists
    {
        [PreserveSig] int SetAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);
        [PreserveSig] int GetList(uint listType, uint desired, ref Guid iid,
            [MarshalAs(UnmanagedType.IUnknown)] out object? result);
    }

    [ComImport, Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectArray
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object? result);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr bindingContext, ref Guid handler, ref Guid iid, out IntPtr result);
        [PreserveSig] int GetParent(out IntPtr parent);
        [PreserveSig] int GetDisplayName(uint nameType, out IntPtr name);
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int length, IntPtr findData, uint flags);
        [PreserveSig] int GetIDList(out IntPtr idList);
        [PreserveSig] int SetIDList(IntPtr idList);
        [PreserveSig] int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder description, int length);
        [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
        [PreserveSig] int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder directory, int length);
        [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
        [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int length);
    }
}
