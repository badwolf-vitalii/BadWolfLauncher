using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BadWolfLauncher.Core;

namespace BadWolfLauncher;

public sealed class ModeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is LaunchMode mode && string.Equals(mode.ToString(), parameter as string, StringComparison.Ordinal);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true && Enum.TryParse<LaunchMode>(parameter as string, out var mode) ? mode : Binding.DoNothing;
}

public sealed class ShortcutIconConverter : IValueConverter
{
    private readonly Dictionary<string, ImageSource> _cache = new(StringComparer.OrdinalIgnoreCase);
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not Shortcut entry) return null;
        var (path, actual) = GetIconLookup(entry);
        var key = entry.Kind + ":" + path;
        if (_cache.TryGetValue(key, out var image)) return image;
        var result = ReadIcon(path, entry.Kind == ShortcutKind.Folders, actual)
            ?? ReadIcon("file.exe", false, false)
            ?? CreateImage(System.Drawing.SystemIcons.Application.Handle);
        if (result is not null)
        {
            if (_cache.Count >= 512) _cache.Clear();
            _cache[key] = result;
        }
        return result;
    }

    // Query the actual local .lnk, not a fictional file.lnk. Windows can
    // then read its icon location or the icon of its target. This does not
    // change the launch target or request execution of the shortcut.
    internal static (string Path, bool Actual) GetIconLookup(Shortcut entry)
    {
        var path = entry.Kind switch
        {
            ShortcutKind.Folders => "Folder",
            ShortcutKind.Websites => "website.url",
            ShortcutKind.Applications when !entry.Target.StartsWith(@"\\", StringComparison.Ordinal) => entry.Target,
            _ => "file" + System.IO.Path.GetExtension(entry.Target)
        };
        return (path, entry.Kind == ShortcutKind.Applications && path == entry.Target);
    }

    private static ImageSource CreateImage(IntPtr handle)
    {
        var image = Imaging.CreateBitmapSourceFromHIcon(handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        image.Freeze();
        return image;
    }

    internal static ImageSource? ReadIcon(string path, bool folder, bool actual)
    {
        // SHGFI_ICON may include the shortcut arrow even without LINKOVERLAY.
        // For real application links, copy the base image from the system
        // image list without requesting any overlay.
        if (actual && LaunchPlanner.IsShellShortcut(path))
            return ReadBaseIcon(path);

        const uint icon = 0x100, smallIcon = 0x1, useAttributes = 0x10;
        var flags = icon | smallIcon | (actual ? 0u : useAttributes);
        var attributes = folder ? 0x10u : 0x80u;
        _ = SHGetFileInfo(path, attributes, out var info, (uint)Marshal.SizeOf<ShellFileInfo>(), flags);
        if (info.Icon == IntPtr.Zero) return null;
        try { return CreateImage(info.Icon); }
        finally { _ = DestroyIcon(info.Icon); }
    }

    internal static ImageSource? ReadBaseIcon(string path)
    {
        const uint sysIconIndex = 0x4000, smallIcon = 0x1, transparent = 0x1;
        var imageList = SHGetFileInfo(path, 0, out var info, (uint)Marshal.SizeOf<ShellFileInfo>(),
            sysIconIndex | smallIcon);
        if (imageList == IntPtr.Zero || info.IconIndex < 0) return null;

        // The Shell owns its system image list; do not modify or destroy it.
        // ImageList_GetIcon returns a separate HICON owned by this caller.
        var handle = ImageList_GetIcon(imageList, info.IconIndex, transparent);
        if (handle == IntPtr.Zero) return null;
        try { return CreateImage(handle); }
        finally { _ = DestroyIcon(handle); }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW")]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, out ShellFileInfo info, uint size, uint flags);

    [DllImport("comctl32.dll")]
    private static extern IntPtr ImageList_GetIcon(IntPtr imageList, int index, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
}
