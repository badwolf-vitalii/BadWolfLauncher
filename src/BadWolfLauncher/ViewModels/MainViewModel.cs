using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using BadWolfLauncher.Core;
using BadWolfLauncher.Services;

namespace BadWolfLauncher.ViewModels;

internal abstract class NotifyModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Changed([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

internal sealed record ModeOption(LaunchMode Mode, string Name);

internal sealed class TreeRowViewModel(TreeItem item, Shortcut? shortcut, ShortcutGroup? group, int depth, bool expanded) : NotifyModel
{
    private ImageSource? _websiteIcon;
    public ImageSource? WebsiteIcon
    {
        get => _websiteIcon;
        set
        {
            if (ReferenceEquals(_websiteIcon, value)) return;
            _websiteIcon = value;
            Changed();
        }
    }

    public TreeItem Item { get; } = item;
    public Guid Id => Item.Id;
    public Shortcut? Shortcut { get; } = shortcut;
    public ShortcutGroup? Group { get; } = group;
    public bool IsGroup => Group is not null;
    public bool IsShortcut => Shortcut is not null;
    public string Name => Group?.Name ?? Shortcut?.Name ?? "";
    public string Description => Shortcut?.Description ?? "";
    public string Target => Shortcut?.Target ?? "";
    public string Chevron => Expanded ? "▾" : "▸";
    public bool Expanded { get; } = expanded;
    public int Depth { get; } = depth;
}

internal sealed class MainViewModel : NotifyModel
{
    private readonly ShortcutStore _store;
    private readonly SettingsStore _settingsStore;
    private readonly string _backupDirectory;
    private LauncherState _state;
    private int _selectedTab;
    private bool _sortByRecent;
    private bool _fetchBeforeOpen;
    private string _filter = "";
    private IReadOnlyList<TreeRowViewModel> _visibleRows = Array.Empty<TreeRowViewModel>();
    private TreeRowViewModel? _selectedRow;
    private readonly LaunchMode[] _modes = { LaunchMode.Explorer, LaunchMode.Default, LaunchMode.Default, LaunchMode.Default };

    public MainViewModel(ShortcutStore store, SettingsStore settingsStore, string? backupDirectory = null)
    {
        _store = store;
        _settingsStore = settingsStore;
        _backupDirectory = backupDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BadWolfLauncher", "Backups");
        _state = store.Load();
        Settings = settingsStore.Load();
        Refresh();
    }

    public event Action<string>? Error;
    public LauncherSettings Settings { get; private set; }
    // Processes is not a shortcut kind; preserve the four persisted enum values.
    public bool IsProcessesTab => SelectedTab == 4;
    public bool IsDailyNotesTab => SelectedTab == 5;
    public bool IsLibraryTab => SelectedTab < 4;
    internal string DailyNotesPath => Path.Combine(_settingsStore.DataDirectory, "daily-notes.json");
    public ShortcutKind Kind => !IsLibraryTab ? ShortcutKind.Applications : (ShortcutKind)SelectedTab;
    public int SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (value is < 0 or > 5 || _selectedTab == value) return;
            FetchBeforeOpen = false;
            SelectedRow = null;
            _selectedTab = value;
            // Keep the shared search query when changing categories.
            // Refresh applies it to the newly selected tab.
            if (IsLibraryTab) _modes[value] = LaunchModes.DefaultFor((ShortcutKind)value);
            Changed();
            Changed(nameof(IsProcessesTab));
            Changed(nameof(IsDailyNotesTab));
            Changed(nameof(IsLibraryTab));
            Changed(nameof(Kind));
            Changed(nameof(Modes));
            Changed(nameof(ShowModes));
            Changed(nameof(CurrentMode));
            Changed(nameof(ShowGitFetch));
            Changed(nameof(LaunchHint));
            Refresh();
        }
    }

    public string Filter
    {
        get => _filter;
        set
        {
            var next = value ?? "";
            if (_filter == next) return;
            _filter = next;
            Changed();
            Changed(nameof(IsFiltering));
            Refresh();
        }
    }

    public bool IsFiltering => !string.IsNullOrWhiteSpace(Filter);
    public bool SortByRecent => _sortByRecent;
    public string SortModeLabel => SortByRecent ? "Order: Recent" : "Order: Custom";
    public bool CanArrange => IsLibraryTab && !IsFiltering && !SortByRecent;

    public void ToggleRecentOrder()
    {
        if (!IsLibraryTab) return;
        var selected = SelectedRow?.Id;
        var target = ResolveKeyboardTarget(true)?.Id;
        var mode = CurrentMode;
        var fetch = FetchBeforeOpen;
        _sortByRecent = !_sortByRecent;
        Changed(nameof(SortByRecent));
        Changed(nameof(SortModeLabel));
        Refresh(selected);
        if (target is Guid id && ResolveKeyboardTarget(true)?.Id == id)
        {
            CurrentMode = mode;
            FetchBeforeOpen = fetch;
        }
    }

    public void RecordLaunch(Guid id, long? utcTicks = null)
    {
        var ticks = utcTicks ?? DateTime.UtcNow.Ticks;
        var next = _state.RecordLaunch(id, ticks);
        // A single SQL update avoids rewriting the entire library on launch.
        _store.RecordLaunch(id, ticks);
        _state = next;
        if (SortByRecent) Refresh(SelectedRow?.Id);
    }
    public bool ShowModes => IsLibraryTab && Kind is (ShortcutKind.Folders or ShortcutKind.Files);
    public IReadOnlyList<ModeOption> Modes => LaunchModes.Available(Kind)
        .Select(x => new ModeOption(x, WindowsLauncher.DisplayName(x))).ToArray();

    public LaunchMode CurrentMode
    {
        get => !IsLibraryTab ? LaunchMode.Default : _modes[SelectedTab];
        set
        {
            if (!IsLibraryTab || !LaunchModes.IsAllowed(Kind, value) || _modes[SelectedTab] == value) return;
            if (value != LaunchMode.GitExtensions) FetchBeforeOpen = false;
            _modes[SelectedTab] = value;
            Changed();
            Changed(nameof(ShowGitFetch));
        }
    }

    public bool ShowGitFetch => Kind == ShortcutKind.Folders && CurrentMode == LaunchMode.GitExtensions;

    // This belongs to the current toolbar target, not the saved shortcut
    // or settings. Selecting another card or resetting the search clears it.
    public bool FetchBeforeOpen
    {
        get => _fetchBeforeOpen;
        set
        {
            var next = value && ShowGitFetch;
            if (_fetchBeforeOpen == next) return;
            _fetchBeforeOpen = next;
            Changed();
        }
    }

    public bool ShouldFetchGit(Shortcut entry, bool fromFilter) =>
        FetchBeforeOpen && ShowGitFetch && entry.Kind == ShortcutKind.Folders &&
        ResolveKeyboardTarget(fromFilter)?.Id == entry.Id;

    // Enter, Shift+Enter and Alt+Enter resolve the same visible target.
    // Outside the filter, never implicitly launch an unselected shortcut.
    public Shortcut? ResolveKeyboardTarget(bool fromFilter)
    {
        if (!IsLibraryTab) return null;
        if (!fromFilter) return SelectedEntry;
        var selectedId = SelectedEntry?.Id;
        return VisibleRows.FirstOrDefault(row => row.IsShortcut && row.Id == selectedId)?.Shortcut
            ?? VisibleRows.FirstOrDefault(row => row.IsShortcut)?.Shortcut;
    }

    private void ResetCurrentMode()
    {
        // With no selected shortcut, the toolbar reflects the first visible
        // shortcut's preference, i.e. the target of Enter from the filter.
        FetchBeforeOpen = false;
        if (IsLibraryTab) _modes[SelectedTab] = ResolveKeyboardTarget(true)?.EffectiveMode ?? LaunchModes.DefaultFor(Kind);
        Changed(nameof(CurrentMode));
        Changed(nameof(ShowGitFetch));
    }

    // The toolbar is a temporary override for the selected shortcut or the
    // implicit keyboard target. Do not apply it to unrelated mouse targets.
    public LaunchMode ModeForLaunch(Shortcut entry, bool fromFilter = false) =>
        entry.Kind == Kind && ResolveKeyboardTarget(fromFilter)?.Id == entry.Id ? CurrentMode : entry.EffectiveMode;

    public string LaunchHint => IsDailyNotesTab ? "Ctrl+Plus: new note  •  F3: search notes" : IsProcessesTab ? "Del: close selected process  •  Ctrl+N: add  •  F5: refresh" : Kind == ShortcutKind.Websites
        ? "Double left-click to open in your browser."
        : "Double left-click to open normally  •  Double right-click to open as administrator";

    public IReadOnlyList<TreeRowViewModel> VisibleRows
    {
        get => _visibleRows;
        private set { _visibleRows = value; Changed(); Changed(nameof(IsEmpty)); Changed(nameof(LibrarySummary)); }
    }

    public bool IsEmpty => VisibleRows.Count == 0;
    public string LibrarySummary
    {
        get
        {
            var shortcuts = VisibleRows.Count(x => x.IsShortcut);
            var groups = VisibleRows.Count - shortcuts;
            return $"{shortcuts} visible shortcut{(shortcuts == 1 ? "" : "s")}  ·  {groups} group{(groups == 1 ? "" : "s")}";
        }
    }
    public TreeRowViewModel? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (ReferenceEquals(_selectedRow, value)) return;
            _selectedRow = value;
            ResetCurrentMode();
            Changed();
            Changed(nameof(SelectedEntry));
            Changed(nameof(HasSelection));
            Changed(nameof(HasShortcutSelection));
            Changed(nameof(CanReorder));
            Changed(nameof(AddGroupLabel));
        }
    }

    public Shortcut? SelectedEntry => SelectedRow?.Shortcut;
    public bool HasSelection => SelectedRow is not null;
    public bool HasShortcutSelection => SelectedEntry is not null;
    public bool CanReorder => HasSelection && CanArrange;
    public string AddGroupLabel => SelectedRow?.IsGroup == true ? "+ Subgroup" : "+ Group";
    public Guid? SelectedParent => SelectedRow is { } row ? row.IsGroup ? row.Id : row.Item.ParentId : null;
    public IReadOnlyList<ShortcutGroup> Groups => _state.Groups.Where(x => x.Kind == Kind)
        .OrderBy(x => _state.GroupPath(x.Id), StringComparer.CurrentCultureIgnoreCase).ToArray();

    public void SaveShortcut(Shortcut shortcut) =>
        Commit(ExpandAncestors(_state.SaveShortcut(shortcut), shortcut.GroupId), shortcut.Id);

    public void RemoveShortcut(Shortcut shortcut) => Commit(_state.RemoveShortcut(shortcut.Id));
    public void SaveGroup(ShortcutGroup group) =>
        Commit(ExpandAncestors(_state.SaveGroup(group), group.ParentId), group.Id);

    public void RemoveGroup(ShortcutGroup group) => Commit(_state.RemoveGroup(group.Id), group.ParentId);

    public void ToggleGroup(Guid id)
    {
        if (!CanArrange) return;
        try
        {
            var group = _state.Groups.Single(x => x.Id == id);
            Commit(_state.SaveGroup(group with { IsExpanded = !group.IsExpanded }), id);
        }
        catch (Exception ex) { Error?.Invoke(ex.Message); }
    }

    public void MoveSelected(int direction)
    {
        if (!CanReorder || SelectedRow is not { } row) return;
        var next = _state.MoveRelative(row.Id, direction);
        if (!ReferenceEquals(next, _state)) Commit(next, row.Id);
    }

    public bool CanDrop(Guid id, Guid? targetId, DropPlacement placement)
    {
        if (!CanArrange) return false;
        try
        {
            if (_state.Find(id).Kind != Kind) return false;
            _ = _state.Drop(id, targetId, placement);
            return true;
        }
        catch (InvalidOperationException) { return false; }
    }

    public void Drop(Guid id, Guid? targetId, DropPlacement placement)
    {
        if (!CanArrange || _state.Find(id).Kind != Kind) return;
        var next = _state.Drop(id, targetId, placement);
        var destination = next.Find(id).ParentId;
        Commit(ExpandAncestors(next, destination), id);
    }

    private static LauncherState ExpandAncestors(LauncherState state, Guid? parent)
    {
        // Validate first so invalid or circular parents cannot be traversed.
        state.Validate();
        while (parent is Guid id)
        {
            var group = state.Groups.Single(x => x.Id == id);
            if (!group.IsExpanded) state = state.SaveGroup(group with { IsExpanded = true });
            parent = group.ParentId;
        }
        return state;
    }

    public void Export(string path)
    {
        var dataRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BadWolfLauncher");
        var target = Path.GetFullPath(path);
        if (new[] { "shortcuts.db", "settings.json" }.Any(x =>
            string.Equals(target, Path.Combine(dataRoot, x), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Choose an archive file outside the active database and settings files.");
        ShortcutExchange.Export(target, _state, Settings);
    }

    public string Import(LauncherArchive imported, bool replace, Action<LauncherSettings, Action> applySettings)
    {
        var next = replace ? imported.Data : _state.Merge(imported.Data);
        next.Validate();
        var backup = Path.Combine(_backupDirectory, $"launcher-{DateTime.Now:yyyyMMdd-HHmmssfff}-{Guid.NewGuid():N}.json");
        ShortcutExchange.Export(backup, _state, Settings);

        if (imported.Settings is LauncherSettings settings)
        {
            // Apply the Windows registrations using the same rollback logic as
            // the settings editor. Its persistence callback writes settings and
            // the library; a failed SQLite transaction restores the old JSON.
            var previous = Settings;
            applySettings(settings, () =>
            {
                SaveSettings(settings);
                try { _store.Save(next); }
                catch (Exception importError)
                {
                    try { SaveSettings(previous); }
                    catch (Exception restoreError)
                    {
                        throw new InvalidOperationException("Import failed and previous settings could not be restored. " +
                            "Backup: " + backup + "\n" + importError.Message + "\n" + restoreError.Message,
                            new AggregateException(importError, restoreError));
                    }
                    throw;
                }
            });
        }
        else
        {
            _store.Save(next);
        }

        _state = next;
        Refresh();
        return backup;
    }

    public void SaveSettings(LauncherSettings settings)
    {
        _settingsStore.Save(settings);
        Settings = settings;
        Changed(nameof(Settings));
    }

    private void Commit(LauncherState state, Guid? select = null)
    {
        _store.Save(state);
        _state = state;
        Refresh(select);
    }

    private void Refresh(Guid? select = null)
    {
        SelectedRow = null;
        if (!IsLibraryTab)
        {
            VisibleRows = Array.Empty<TreeRowViewModel>();
            ResetCurrentMode();
            Changed(nameof(CanArrange));
            Changed(nameof(CanReorder));
            return;
        }
        if (SortByRecent)
        {
            var recent = _state.InRecentOrder(Kind, Filter).Select(entry =>
                new TreeRowViewModel(new TreeItem(entry.Id, entry.Kind, entry.GroupId, entry.SortOrder, false),
                    entry, null, 0, false)).ToArray();
            VisibleRows = recent;
            SelectedRow = recent.FirstOrDefault(row => row.Id == select);
            if (SelectedRow is null) ResetCurrentMode();
            Changed(nameof(CanArrange));
            Changed(nameof(CanReorder));
            return;
        }
        var filtering = IsFiltering;
        var groups = _state.Groups.Where(x => x.Kind == Kind).ToDictionary(x => x.Id);
        var shortcuts = _state.Shortcuts.Where(x => x.Kind == Kind).ToDictionary(x => x.Id);
        var matches = _state.Filter(Kind, Filter).Select(x => x.Id).ToHashSet();
        var visibleGroups = new HashSet<Guid>();
        if (filtering)
        {
            foreach (var id in matches)
            {
                var parent = shortcuts[id].GroupId;
                while (parent is Guid groupId && visibleGroups.Add(groupId))
                    parent = groups[groupId].ParentId;
            }
        }
        var rows = new List<TreeRowViewModel>();
        AddRows(null, 0);
        VisibleRows = rows;
        SelectedRow = rows.FirstOrDefault(x => x.Id == select);
        if (SelectedRow is null) ResetCurrentMode();
        Changed(nameof(CanArrange));
        Changed(nameof(CanReorder));

        void AddRows(Guid? parent, int depth)
        {
            foreach (var item in _state.Children(Kind, parent))
            {
                if (item.IsGroup)
                {
                    if (filtering && !visibleGroups.Contains(item.Id)) continue;
                    var group = groups[item.Id];
                    var expanded = filtering || group.IsExpanded;
                    rows.Add(new(item, null, group, depth, expanded));
                    if (expanded) AddRows(group.Id, depth + 1);
                }
                else if (matches.Contains(item.Id))
                    rows.Add(new(item, shortcuts[item.Id], null, depth, false));
            }
        }
    }
}

