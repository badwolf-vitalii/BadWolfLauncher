using System;
using System.Collections.Generic;
using System.Linq;

namespace BadWolfLauncher.Core;

public enum ShortcutKind { Folders, Files, Websites, Applications }

public enum LaunchMode { Explorer, TotalCommander, Cmd, PowerShell, Default, NotepadPlusPlus, Firefox, VisualStudio }

public sealed record Shortcut(Guid Id, ShortcutKind Kind, string Name, string Description, string Target, Guid? GroupId);

public sealed record ShortcutGroup(Guid Id, ShortcutKind Kind, string Name, bool IsExpanded = true);

public sealed record LauncherState(IReadOnlyList<ShortcutGroup> Groups, IReadOnlyList<Shortcut> Shortcuts)
{
    public static LauncherState Empty { get; } = new(Array.Empty<ShortcutGroup>(), Array.Empty<Shortcut>());

    public LauncherState SaveShortcut(Shortcut entry) =>
        this with { Shortcuts = Shortcuts.Where(x => x.Id != entry.Id).Append(entry).ToArray() };

    public LauncherState RemoveShortcut(Guid id) =>
        this with { Shortcuts = Shortcuts.Where(x => x.Id != id).ToArray() };

    public LauncherState SaveGroup(ShortcutGroup group) =>
        this with { Groups = Groups.Where(x => x.Id != group.Id).Append(group).ToArray() };

    public LauncherState RemoveGroup(Guid id) => this with
    {
        Groups = Groups.Where(x => x.Id != id).ToArray(),
        Shortcuts = Shortcuts.Select(x => x.GroupId == id ? x with { GroupId = null } : x).ToArray()
    };

    public IEnumerable<Shortcut> Filter(ShortcutKind kind, string? name) =>
        Shortcuts.Where(x => x.Kind == kind &&
            (string.IsNullOrWhiteSpace(name) || x.Name.Contains(name.Trim(), StringComparison.OrdinalIgnoreCase)))
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase);

    public void Validate()
    {
        if (Groups.Any(x => x.Id == Guid.Empty || !Enum.IsDefined(x.Kind) || string.IsNullOrWhiteSpace(x.Name)) ||
            Groups.Select(x => x.Id).Distinct().Count() != Groups.Count)
            throw new InvalidOperationException("The saved groups are invalid.");

        if (Shortcuts.Any(x => x.Id == Guid.Empty || !Enum.IsDefined(x.Kind) ||
                string.IsNullOrWhiteSpace(x.Name) || string.IsNullOrWhiteSpace(x.Target) ||
                x.Description is null ||
                (x.GroupId is Guid id && !Groups.Any(g => g.Id == id && g.Kind == x.Kind))) ||
            Shortcuts.Select(x => x.Id).Distinct().Count() != Shortcuts.Count)
            throw new InvalidOperationException("The saved shortcuts are invalid.");
    }
}

public sealed record HotkeySettings
{
    public string Key { get; init; } = "Space";
    public bool Ctrl { get; init; } = true;
    public bool Alt { get; init; } = true;
    public bool Shift { get; init; }
    public bool Win { get; init; }
}

public sealed record LauncherSettings
{
    public bool StartWithWindows { get; init; } = true;
    public HotkeySettings Hotkey { get; init; } = new();
    public Dictionary<LaunchMode, string> ProgramPaths { get; init; } = new();
}
