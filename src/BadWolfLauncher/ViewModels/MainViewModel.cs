using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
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

internal sealed class GroupViewModel : NotifyModel
{
    private bool _expanded;
    private readonly Action<bool>? _saveExpansion;

    public GroupViewModel(ShortcutGroup? group, IReadOnlyList<Shortcut> entries, bool expanded, Action<bool>? saveExpansion)
    {
        Group = group;
        Entries = entries;
        _expanded = expanded;
        _saveExpansion = saveExpansion;
    }

    public ShortcutGroup? Group { get; }
    public string Name => Group?.Name ?? "Ungrouped";
    public bool CanEdit => Group is not null;
    public string CountText => Entries.Count == 1 ? "1 shortcut" : $"{Entries.Count} shortcuts";
    public IReadOnlyList<Shortcut> Entries { get; }
    public bool IsExpanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value) return;
            _expanded = value;
            Changed();
            _saveExpansion?.Invoke(value);
        }
    }
}

internal sealed class MainViewModel : NotifyModel
{
    private readonly ShortcutStore _store;
    private readonly SettingsStore _settingsStore;
    private LauncherState _state;
    private int _selectedTab;
    private readonly string[] _filters = new string[4];
    private readonly bool[] _ungroupedExpanded = { true, true, true, true };
    private IReadOnlyList<GroupViewModel> _visibleGroups = Array.Empty<GroupViewModel>();
    private Shortcut? _selectedEntry;
    private readonly LaunchMode[] _modes = { LaunchMode.Explorer, LaunchMode.Default, LaunchMode.Default, LaunchMode.Default };

    public MainViewModel(ShortcutStore store, SettingsStore settingsStore)
    {
        _store = store;
        _settingsStore = settingsStore;
        _state = store.Load();
        Settings = settingsStore.Load();
        Array.Fill(_filters, "");
        Refresh();
    }

    public event Action<string>? Error;
    public LauncherSettings Settings { get; private set; }
    public ShortcutKind Kind => (ShortcutKind)SelectedTab;
    public int SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (value is < 0 or > 3 || _selectedTab == value) return;
            _selectedTab = value;
            Changed();
            Changed(nameof(Kind));
            Changed(nameof(Filter));
            Changed(nameof(Modes));
            Changed(nameof(ShowModes));
            Changed(nameof(CurrentMode));
            Changed(nameof(LaunchHint));
            Refresh();
        }
    }
    public string Filter
    {
        get => _filters[SelectedTab];
        set
        {
            if (_filters[SelectedTab] == value) return;
            _filters[SelectedTab] = value ?? "";
            Changed();
            Refresh();
        }
    }

    public bool ShowModes => Kind is ShortcutKind.Folders or ShortcutKind.Files;
    public IReadOnlyList<ModeOption> Modes => (Kind switch
    {
        ShortcutKind.Folders => new[] { LaunchMode.Explorer, LaunchMode.TotalCommander, LaunchMode.Cmd, LaunchMode.PowerShell },
        ShortcutKind.Files => new[] { LaunchMode.Default, LaunchMode.NotepadPlusPlus, LaunchMode.Firefox, LaunchMode.VisualStudio },
        _ => Array.Empty<LaunchMode>()
    }).Select(x => new ModeOption(x, WindowsLauncher.DisplayName(x))).ToArray();

    public LaunchMode CurrentMode
    {
        get => _modes[SelectedTab];
        set { _modes[SelectedTab] = value; Changed(); }
    }

    public string LaunchHint => Kind == ShortcutKind.Websites
        ? "Double left-click to open in your browser."
        : "Double left-click to open normally  •  Double right-click to open as administrator";
    public IReadOnlyList<GroupViewModel> VisibleGroups
    {
        get => _visibleGroups;
        private set { _visibleGroups = value; Changed(); Changed(nameof(IsEmpty)); }
    }
    public bool IsEmpty => VisibleGroups.Count == 0;
    public Shortcut? SelectedEntry
    {
        get => _selectedEntry;
        set { if (_selectedEntry == value) return; _selectedEntry = value; Changed(); Changed(nameof(HasSelection)); }
    }
    public bool HasSelection => SelectedEntry is not null;
    public IReadOnlyList<ShortcutGroup> Groups => _state.Groups.Where(x => x.Kind == Kind)
        .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

    public void SaveShortcut(Shortcut shortcut) => Commit(_state.SaveShortcut(shortcut));
    public void RemoveShortcut(Shortcut shortcut) => Commit(_state.RemoveShortcut(shortcut.Id));
    public void SaveGroup(ShortcutGroup group) => Commit(_state.SaveGroup(group));
    public void RemoveGroup(ShortcutGroup group) => Commit(_state.RemoveGroup(group.Id));

    public void SaveSettings(LauncherSettings settings)
    {
        _settingsStore.Save(settings);
        Settings = settings;
    }

    private void Commit(LauncherState state)
    {
        _store.Save(state);
        _state = state;
        Refresh();
    }

    private void SaveExpansion(Guid id, bool expanded)
    {
        try
        {
            var group = _state.Groups.Single(x => x.Id == id);
            var next = _state.SaveGroup(group with { IsExpanded = expanded });
            _store.Save(next);
            _state = next;
        }
        catch (Exception ex) { Error?.Invoke(ex.Message); }
    }

    private void Refresh()
    {
        SelectedEntry = null;
        var filtering = !string.IsNullOrWhiteSpace(Filter);
        var entries = _state.Filter(Kind, Filter).ToArray();
        var groups = new List<GroupViewModel>();
        var ungrouped = entries.Where(x => x.GroupId is null).ToArray();
        var tab = SelectedTab;
        if (ungrouped.Length > 0)
            groups.Add(new(null, ungrouped, filtering || _ungroupedExpanded[tab],
                filtering ? null : value => _ungroupedExpanded[tab] = value));
        foreach (var group in Groups)
        {
            var members = entries.Where(x => x.GroupId == group.Id).ToArray();
            if (filtering && members.Length == 0) continue;
            groups.Add(new(group, members, filtering || group.IsExpanded,
                filtering ? null : value => SaveExpansion(group.Id, value)));
        }
        VisibleGroups = groups;
    }
}
