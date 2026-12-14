using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace BadWolfLauncher.Core;

public enum ShortcutKind { Folders, Files, Websites, Applications }

// Append new values: existing SQLite records and JSON archives store the numeric enum.
public enum LaunchMode { Explorer, TotalCommander, Cmd, PowerShell, Default, NotepadPlusPlus, Firefox, VisualStudio, GitExtensions }

public enum LauncherTheme { Light, Dark }

public static class LauncherZoom
{
    public const int Minimum = 60;
    public const int Maximum = 160;
    public const int Default = 100;
    public const int Step = 10;

    public static bool IsValid(int percent) =>
        percent >= Minimum && percent <= Maximum && (percent - Minimum) % Step == 0;
}

public static class LauncherBackgroundTransparency
{
    public const int Minimum = 0;
    public const int Maximum = 100;
    public const int Default = 0;

    public static bool IsValid(int percent) => percent >= Minimum && percent <= Maximum;

    public static bool AllowsClickThrough(int percent, bool requested) => percent == Maximum && requested;
}

public static class LaunchModes
{
    public static IReadOnlyList<LaunchMode> Available(ShortcutKind kind) => kind switch
    {
        ShortcutKind.Folders => new[] { LaunchMode.Explorer, LaunchMode.TotalCommander, LaunchMode.Cmd, LaunchMode.PowerShell, LaunchMode.GitExtensions },
        ShortcutKind.Files => new[] { LaunchMode.Default, LaunchMode.NotepadPlusPlus, LaunchMode.Firefox, LaunchMode.VisualStudio },
        _ => Array.Empty<LaunchMode>()
    };

    public static LaunchMode DefaultFor(ShortcutKind kind) =>
        kind == ShortcutKind.Folders ? LaunchMode.Explorer : LaunchMode.Default;

    public static bool IsAllowed(ShortcutKind kind, LaunchMode mode) => Available(kind).Contains(mode);
}

public sealed record Shortcut(Guid Id, ShortcutKind Kind, string Name, string Description, string Target, Guid? GroupId,
    int SortOrder = 0, LaunchMode? PreferredMode = null, string? LaunchArguments = null,
    long? LastLaunchUtcTicks = null, string? Tags = null, string? ProtectedNotes = null)
{
    [JsonIgnore]
    public LaunchMode EffectiveMode => PreferredMode ?? LaunchModes.DefaultFor(Kind);
}

public sealed record ShortcutGroup(Guid Id, ShortcutKind Kind, string Name, bool IsExpanded = true,
    Guid? ParentId = null, int SortOrder = 0);

public enum DropPlacement { Root, Before, After, Inside }

public sealed record TreeItem(Guid Id, ShortcutKind Kind, Guid? ParentId, int SortOrder, bool IsGroup);

public sealed record LauncherState(IReadOnlyList<ShortcutGroup> Groups, IReadOnlyList<Shortcut> Shortcuts)
{
    public const int MaxGroupDepth = 64;
    public static LauncherState Empty { get; } = new(Array.Empty<ShortcutGroup>(), Array.Empty<Shortcut>());

    public IEnumerable<TreeItem> Children(ShortcutKind kind, Guid? parent) =>
        Groups.Where(x => x.Kind == kind && x.ParentId == parent)
            .Select(x => new TreeItem(x.Id, x.Kind, x.ParentId, x.SortOrder, true))
            .Concat(Shortcuts.Where(x => x.Kind == kind && x.GroupId == parent)
                .Select(x => new TreeItem(x.Id, x.Kind, x.GroupId, x.SortOrder, false)))
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id);

    public TreeItem Find(Guid id)
    {
        if (Groups.FirstOrDefault(x => x.Id == id) is ShortcutGroup group)
            return new(group.Id, group.Kind, group.ParentId, group.SortOrder, true);
        if (Shortcuts.FirstOrDefault(x => x.Id == id) is Shortcut entry)
            return new(entry.Id, entry.Kind, entry.GroupId, entry.SortOrder, false);
        throw new InvalidOperationException("The selected item no longer exists.");
    }

    private int NextOrder(ShortcutKind kind, Guid? parent) =>
        checked(Children(kind, parent).Select(x => x.SortOrder).DefaultIfEmpty(-1).Max() + 1);

    public LauncherState SaveShortcut(Shortcut entry)
    {
        var existing = Shortcuts.FirstOrDefault(x => x.Id == entry.Id);
        entry = entry with { SortOrder = existing is not null && existing.Kind == entry.Kind && existing.GroupId == entry.GroupId
            ? existing.SortOrder : NextOrder(entry.Kind, entry.GroupId),
            LastLaunchUtcTicks = existing?.LastLaunchUtcTicks ?? entry.LastLaunchUtcTicks };
        return this with { Shortcuts = Shortcuts.Where(x => x.Id != entry.Id).Append(entry).ToArray() };
    }

    // Recency is independent of manual order and group membership.
    // Stable sorting preserves the original full tree order for equal timestamps
    // and shortcuts that have never been launched.
    public IEnumerable<Shortcut> InRecentOrder(ShortcutKind kind, string filter)
    {
        var matches = Filter(kind, filter).ToDictionary(x => x.Id);
        var ordered = new List<Shortcut>();
        Visit(null);
        return ordered.OrderByDescending(x => x.LastLaunchUtcTicks);

        void Visit(Guid? parent)
        {
            foreach (var item in Children(kind, parent))
            {
                if (item.IsGroup) Visit(item.Id);
                else if (matches.TryGetValue(item.Id, out var entry)) ordered.Add(entry);
            }
        }
    }

    public LauncherState RecordLaunch(Guid id, long utcTicks)
    {
        if (utcTicks <= 0 || utcTicks > DateTime.MaxValue.Ticks)
            throw new ArgumentOutOfRangeException(nameof(utcTicks));
        if (!Shortcuts.Any(x => x.Id == id))
            throw new InvalidOperationException("The launched shortcut no longer exists.");
        return this with { Shortcuts = Shortcuts.Select(x =>
            x.Id == id ? x with { LastLaunchUtcTicks = utcTicks } : x).ToArray() };
    }

    public LauncherState RemoveShortcut(Guid id) =>
        this with { Shortcuts = Shortcuts.Where(x => x.Id != id).ToArray() };

    public LauncherState SaveGroup(ShortcutGroup group)
    {
        var existing = Groups.FirstOrDefault(x => x.Id == group.Id);
        group = group with { SortOrder = existing is not null && existing.Kind == group.Kind && existing.ParentId == group.ParentId
            ? existing.SortOrder : NextOrder(group.Kind, group.ParentId) };
        return this with { Groups = Groups.Where(x => x.Id != group.Id).Append(group).ToArray() };
    }

    public LauncherState RemoveGroup(Guid id)
    {
        var group = Groups.Single(x => x.Id == id);
        // Promote the immediate children to the deleted group's position;
        // deeper descendants remain attached to their own groups.
        var siblings = Children(group.Kind, group.ParentId).ToList();
        var index = siblings.FindIndex(x => x.Id == id);
        siblings.RemoveAt(index);
        siblings.InsertRange(index, Children(group.Kind, id).Select(x => x with { ParentId = group.ParentId }));
        var result = this with { Groups = Groups.Where(x => x.Id != id).ToArray() };
        return result.ApplyOrder(siblings, group.ParentId);
    }

    public LauncherState Move(Guid id, Guid? parent, Guid? before = null)
    {
        var item = Find(id);
        if (parent is Guid parentId)
        {
            var target = Groups.FirstOrDefault(x => x.Id == parentId);
            if (target is null || target.Kind != item.Kind)
                throw new InvalidOperationException("Choose a group in the same tab.");
            if (item.IsGroup && (parentId == id || IsDescendant(parentId, id)))
                throw new InvalidOperationException("A group cannot be moved into itself or its descendants.");
        }
        if (before == id && parent == item.ParentId) return this;
        var siblings = Children(item.Kind, parent).Where(x => x.Id != id).ToList();
        var position = before is Guid b ? siblings.FindIndex(x => x.Id == b) : siblings.Count;
        if (position < 0) throw new InvalidOperationException("The drop target is not in the destination group.");
        siblings.Insert(position, item with { ParentId = parent });
        var result = ApplyOrder(siblings, parent);
        if (item.ParentId != parent)
            result = result.ApplyOrder(result.Children(item.Kind, item.ParentId).ToList(), item.ParentId);
        result.Validate();
        return result;
    }

    public LauncherState Drop(Guid id, Guid? targetId, DropPlacement placement)
    {
        if (placement == DropPlacement.Root) return Move(id, null);
        var source = Find(id);
        var target = Find(targetId ?? throw new InvalidOperationException("Choose a drop target."));
        if (source.Kind != target.Kind || source.Id == target.Id)
            throw new InvalidOperationException("Choose another item in the same tab.");
        if (placement == DropPlacement.Inside)
        {
            if (!target.IsGroup) throw new InvalidOperationException("Only a group can contain items.");
            return Move(id, target.Id);
        }
        if (placement == DropPlacement.Before) return Move(id, target.ParentId, target.Id);
        if (placement != DropPlacement.After) throw new ArgumentOutOfRangeException(nameof(placement));
        var siblings = Children(target.Kind, target.ParentId).Where(x => x.Id != id).ToList();
        var index = siblings.FindIndex(x => x.Id == target.Id);
        var next = index + 1 < siblings.Count ? siblings[index + 1].Id : (Guid?)null;
        return Move(id, target.ParentId, next);
    }

    public LauncherState NormalizeOrder()
    {
        var result = this;
        foreach (var kind in Enum.GetValues<ShortcutKind>())
        {
            result = result.ApplyOrder(Children(kind, null).ToList(), null);
            foreach (var group in Groups.Where(x => x.Kind == kind))
                result = result.ApplyOrder(Children(kind, group.Id).ToList(), group.Id);
        }
        return result;
    }

    public LauncherState MoveRelative(Guid id, int direction)
    {
        if (direction != -1 && direction != 1) throw new ArgumentOutOfRangeException(nameof(direction));
        var item = Find(id);
        var siblings = Children(item.Kind, item.ParentId).ToList();
        var index = siblings.FindIndex(x => x.Id == id);
        var destination = index + direction;
        if (destination < 0 || destination >= siblings.Count) return this;
        (siblings[index], siblings[destination]) = (siblings[destination], siblings[index]);
        return ApplyOrder(siblings, item.ParentId);
    }

    private LauncherState ApplyOrder(IReadOnlyList<TreeItem> siblings, Guid? parent)
    {
        var positions = siblings.Select((x, i) => (x.Id, Index: i)).ToDictionary(x => x.Id, x => x.Index);
        return this with
        {
            Groups = Groups.Select(x => positions.TryGetValue(x.Id, out var i)
                ? x with { ParentId = parent, SortOrder = i } : x).ToArray(),
            Shortcuts = Shortcuts.Select(x => positions.TryGetValue(x.Id, out var i)
                ? x with { GroupId = parent, SortOrder = i } : x).ToArray()
        };
    }

    public bool IsDescendant(Guid candidate, Guid ancestor)
    {
        var map = Groups.ToDictionary(x => x.Id);
        var visited = new HashSet<Guid>();
        Guid? current = candidate;
        while (current is Guid id && map.TryGetValue(id, out var group) && visited.Add(id))
        {
            if (id == ancestor) return true;
            current = group.ParentId;
        }
        return false;
    }

    public string GroupPath(Guid id)
    {
        var map = Groups.ToDictionary(x => x.Id);
        var names = new Stack<string>();
        var visited = new HashSet<Guid>();
        Guid? current = id;
        while (current is Guid key && map.TryGetValue(key, out var group) && visited.Add(key))
        {
            names.Push(group.Name);
            current = group.ParentId;
        }
        return string.Join(" / ", names);
    }

    public IEnumerable<Shortcut> Filter(ShortcutKind kind, string? query)
    {
        var term = query?.Trim() ?? "";
        return Shortcuts.Where(x => x.Kind == kind &&
            (term.Length == 0 ||
             x.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
             x.Description.Contains(term, StringComparison.OrdinalIgnoreCase) ||
             x.Tags?.Contains(term, StringComparison.OrdinalIgnoreCase) == true))
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id);
    }

    public void Validate()
    {
        if (Groups is null || Shortcuts is null ||
            Groups.Any(x => x is null || x.Id == Guid.Empty || !Enum.IsDefined(x.Kind) ||
                string.IsNullOrWhiteSpace(x.Name) || x.SortOrder < 0) ||
            Shortcuts.Any(x => x is null || x.Id == Guid.Empty || !Enum.IsDefined(x.Kind) ||
                string.IsNullOrWhiteSpace(x.Name) || string.IsNullOrWhiteSpace(x.Target) ||
                x.Description is null || x.SortOrder < 0 ||
                (x.LastLaunchUtcTicks is long ticks && (ticks <= 0 || ticks > DateTime.MaxValue.Ticks)) ||
                (x.PreferredMode is LaunchMode mode && !LaunchModes.IsAllowed(x.Kind, mode)) ||
                !LaunchPlanner.AreArgumentsValid(x.Kind, x.Target, x.LaunchArguments)) ||
            Groups.Select(x => x.Id).Concat(Shortcuts.Select(x => x.Id)).Distinct().Count() != Groups.Count + Shortcuts.Count)
            throw new InvalidOperationException("The saved groups or shortcuts are invalid.");

        var map = Groups.ToDictionary(x => x.Id);
        foreach (var group in Groups)
        {
            var visited = new HashSet<Guid> { group.Id };
            var depth = 1;
            var current = group.ParentId;
            while (current is Guid parentId)
            {
                if (!map.TryGetValue(parentId, out var parent) || parent.Kind != group.Kind || !visited.Add(parentId))
                    throw new InvalidOperationException("A group has an invalid or circular parent.");
                if (++depth > MaxGroupDepth)
                    throw new InvalidOperationException($"Groups may be nested up to {MaxGroupDepth} levels.");
                current = parent.ParentId;
            }
        }

        if (Shortcuts.Any(x => x.GroupId is Guid id &&
            (!map.TryGetValue(id, out var group) || group.Kind != x.Kind)))
            throw new InvalidOperationException("A shortcut has an invalid parent group.");
    }

    public LauncherState Merge(LauncherState incoming)
    {
        Validate();
        incoming.Validate();
        var ids = incoming.Groups.Select(x => x.Id).Concat(incoming.Shortcuts.Select(x => x.Id))
            .ToDictionary(x => x, _ => Guid.NewGuid());
        var groups = Groups.ToList();
        var shortcuts = Shortcuts.ToList();
        foreach (var kind in Enum.GetValues<ShortcutKind>())
        {
            Append(kind, null, null, NextOrder(kind, null));
        }
        var result = new LauncherState(groups, shortcuts);
        result.Validate();
        return result;

        void Append(ShortcutKind kind, Guid? sourceParent, Guid? destinationParent, int start)
        {
            var order = start;
            foreach (var node in incoming.Children(kind, sourceParent))
            {
                if (node.IsGroup)
                {
                    var g = incoming.Groups.Single(x => x.Id == node.Id);
                    var newId = ids[g.Id];
                    groups.Add(g with { Id = newId, ParentId = destinationParent, SortOrder = checked(order++) });
                    Append(kind, g.Id, newId, 0);
                }
                else
                {
                    var s = incoming.Shortcuts.Single(x => x.Id == node.Id);
                    shortcuts.Add(s with { Id = ids[s.Id], GroupId = destinationParent, SortOrder = checked(order++) });
                }
            }
        }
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

public sealed record WatchedProcess(string ExecutablePath, string Name, string Arguments = "");

public sealed record LauncherSettings
{
    public LauncherTheme Theme { get; init; } = LauncherTheme.Dark;
    public int ZoomPercent { get; init; } = LauncherZoom.Default;
    public int BackgroundTransparencyPercent { get; init; } = LauncherBackgroundTransparency.Default;
    public bool AllowBackgroundClickThrough { get; init; }
    public bool StartWithWindows { get; init; } = true;
    public bool EnableModifierHotkey { get; init; } = true;
    public bool HideOnAltTab { get; init; }
    public HotkeySettings Hotkey { get; init; } = new();
    public Dictionary<LaunchMode, string> ProgramPaths { get; init; } = new();
    public WatchedProcess[] WatchedProcesses { get; init; } = Array.Empty<WatchedProcess>();
}
