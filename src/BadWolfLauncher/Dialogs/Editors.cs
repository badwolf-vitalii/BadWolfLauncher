using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using BadWolfLauncher.Core;
using BadWolfLauncher.Services;
using Microsoft.Win32;

namespace BadWolfLauncher.Dialogs;

internal abstract class EditorWindow : Window
{
    protected readonly StackPanel Fields = new() { Margin = new Thickness(22) };
    private readonly double _baseWidth;
    private readonly ScrollViewer _scroll;

    protected EditorWindow(string title, double width = 560)
    {
        Title = title;
        _baseWidth = width;
        Width = width;
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        SetResourceReference(StyleProperty, typeof(Window));
        _scroll = new ScrollViewer { Content = Fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Content = _scroll;
        SourceInitialized += (_, _) =>
        {
            if (FindLauncher() is MainWindow launcher) ApplyZoom(launcher.ZoomPercent);
        };
        PreviewMouseWheel += (_, e) =>
        {
            if (FindLauncher() is MainWindow launcher && launcher.TryZoomWheel(e.Delta, Keyboard.Modifiers))
                e.Handled = true;
        };
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && (e.Key is Key.D0 or Key.NumPad0) &&
                FindLauncher() is MainWindow launcher)
            {
                launcher.ResetZoom();
                e.Handled = true;
            }
        };
    }

    private MainWindow? FindLauncher()
    {
        for (var owner = Owner; owner is not null; owner = owner.Owner)
            if (owner is MainWindow launcher) return launcher;
        return null;
    }

    internal virtual void ApplyZoom(int percent)
    {
        var scale = percent / 100.0;
        var availableWidth = SystemParameters.WorkArea.Width;
        var availableHeight = SystemParameters.WorkArea.Height;
        var handle = new WindowInteropHelper(Owner ?? this).Handle;
        if (handle != IntPtr.Zero)
        {
            var area = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
            var dpi = VisualTreeHelper.GetDpi(Owner ?? this);
            availableWidth = area.Width / dpi.DpiScaleX;
            availableHeight = area.Height / dpi.DpiScaleY;
        }
        MaxWidth = availableWidth;
        MaxHeight = availableHeight;
        Width = Math.Min(_baseWidth * scale, availableWidth);
        _scroll.LayoutTransform = new ScaleTransform(scale, scale);
    }

    protected void AddField(string label, FrameworkElement input)
    {
        Fields.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        input.Margin = new Thickness(0, 0, 0, 15);
        Fields.Children.Add(input);
    }

    protected void AddButtons(Action save, string confirmLabel = "Save")
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = confirmLabel, IsDefault = true, MinWidth = 100 };
        ok.SetResourceReference(StyleProperty, "PrimaryButton");
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 100 };
        ok.Click += (_, _) =>
        {
            try { save(); DialogResult = true; }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
        };
        panel.Children.Add(ok);
        panel.Children.Add(cancel);
        Fields.Children.Add(panel);
    }

    protected FrameworkElement BrowseRow(TextBox text, Action browse)
    {
        var panel = new DockPanel();
        var button = new Button { Content = "Browse…", Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(button, Dock.Right);
        button.Click += (_, _) =>
        {
            try { browse(); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
        };
        panel.Children.Add(button);
        panel.Children.Add(text);
        return panel;
    }

    protected string? BrowseFile(string filter, bool dereferenceLinks = true)
    {
        var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = true, DereferenceLinks = dereferenceLinks };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }
}

internal sealed class EntryEditor : EditorWindow
{
    private readonly TextBox _name = new() { Name = "NameBox" };
    private readonly TextBox _description = new();
    private readonly TextBox _tags = new() { Name = "TagsBox" };
    private readonly TextBox _notes = new()
    {
        Name = "ShortcutNotesBox", AcceptsReturn = true, AcceptsTab = true,
        TextWrapping = TextWrapping.Wrap, VerticalContentAlignment = VerticalAlignment.Top,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 128,
        IsUndoEnabled = false, Visibility = Visibility.Collapsed
    };
    private bool _notesLoaded;
    private string? _originalNotes;
    private readonly TextBox _target = new() { Name = "TargetBox" };
    private readonly TextBox _arguments = new() { Name = "ArgumentsBox" };
    private readonly ComboBox _group = new() { DisplayMemberPath = "Name" };
    public Shortcut? Result { get; private set; }

    public EntryEditor(ShortcutKind kind, Shortcut? existing, IReadOnlyList<ShortcutGroup> groups,
        Guid? defaultGroup = null, bool copy = false, Func<string, LaunchMode>? detectFileMode = null)
        : base(copy ? "Copy shortcut" : existing is null ? "Add shortcut" : "Edit shortcut", 620)
    {
        _name.Text = copy && existing is not null ? existing.Name + " (copy)" : existing?.Name ?? "";
        _description.Text = existing?.Description ?? "";
        _tags.Text = existing?.Tags ?? "";
        _target.Text = existing?.Target ?? "";
        _arguments.Text = existing?.LaunchArguments ?? "";
        var isNew = existing is null && !copy;
        var choices = GroupChoice.Build(groups);
        _group.ItemsSource = choices;
        var parent = existing is not null ? existing.GroupId : defaultGroup;
        _group.SelectedItem = choices.FirstOrDefault(x => x.Id == parent) ?? choices[0];
        AddField(kind switch
        {
            ShortcutKind.Folders => "Folder path",
            ShortcutKind.Files => "File path",
            ShortcutKind.Websites => "Website URL (https://…)",
            _ => "Application executable (.exe) or Windows shortcut (.lnk)"
        }, kind == ShortcutKind.Websites ? _target : BrowseRow(_target, () => Browse(kind)));
        if (kind == ShortcutKind.Applications)
        {
            var startMenu = new Button { Content = "Choose from Start menu…", HorizontalAlignment = HorizontalAlignment.Left };
            startMenu.Click += (_, _) =>
            {
                try
                {
                    var picker = new StartMenuPicker(StartMenuCatalog.Read()) { Owner = this };
                    if (picker.ShowDialog() == true && picker.Result is StartMenuShortcut selected)
                    {
                        _target.Text = selected.FilePath;
                        if (string.IsNullOrWhiteSpace(_name.Text)) _name.Text = selected.Name;
                    }
                }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
            };
            AddField("Installed application shortcuts", startMenu);
        }

        AddField("Name", _name);
        AddField("Short description (optional)", _description);
        _tags.ToolTip = "Optional search keywords, for example: work, development, SQL.";
        AddField("Tags (optional)", _tags);
        var notesPanel = new StackPanel();
        var notesToggle = new Button
        {
            Name = "ShortcutNotesToggle", Content = "Show / edit notes",
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6)
        };
        var notesStatus = new TextBlock
        {
            Text = existing?.ProtectedNotes is null ? "No saved notes." : "Encrypted notes saved.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6)
        };
        notesStatus.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        notesPanel.Children.Add(notesToggle);
        notesPanel.Children.Add(notesStatus);
        notesPanel.Children.Add(_notes);
        notesToggle.Click += (_, _) =>
        {
            if (_notes.Visibility == Visibility.Visible)
            {
                _notes.Visibility = Visibility.Collapsed;
                notesToggle.Content = "Show / edit notes";
                return;
            }
            if (!_notesLoaded)
            {
                try
                {
                    _originalNotes = ShortcutNotesProtection.Unprotect(existing?.ProtectedNotes);
                    _notes.Text = _originalNotes;
                    _originalNotes = _notes.Text;
                    _notesLoaded = true;
                }
                catch (Exception)
                {
                    notesStatus.Text = "These notes cannot be decrypted by the current Windows user. The encrypted data will be preserved when saving the shortcut.";
                    return;
                }
            }
            notesStatus.Text = "Private notes are encrypted for this Windows user when saved. They are not searchable.";
            _notes.Visibility = Visibility.Visible;
            notesToggle.Content = "Hide notes";
            _notes.Focus();
        };
        AddField("Private notes (optional)", notesPanel);
        Closed += (_, _) => { _notes.Clear(); _originalNotes = null; };
        if (kind == ShortcutKind.Applications)
        {
            _arguments.ToolTip = "Enter the application's command-line arguments, including any required quotes. For example: --profile \"Work profile\". Existing .lnk shortcuts use their own arguments.";
            AddField("Launch arguments (optional, .exe only)", _arguments);
        }
        AddField("Group", _group);

        if (isNew && kind != ShortcutKind.Websites)
        {
            string? lastSuggestedName = null;
            _target.TextChanged += (_, _) =>
            {
                var path = _target.Text.Trim();
                if (!Path.IsPathFullyQualified(path)) return;
                var suggested = SuggestName(kind, path);
                if (string.IsNullOrWhiteSpace(_name.Text) || _name.Text == lastSuggestedName)
                {
                    _name.Text = suggested;
                    lastSuggestedName = suggested;
                }
            };
        }

        var modes = LaunchModes.Available(kind);
        var modeButtons = new List<RadioButton>();
        if (modes.Count != 0)
        {
            var panel = new WrapPanel();
            var preferred = existing?.EffectiveMode ?? LaunchModes.DefaultFor(kind);
            foreach (var mode in modes)
            {
                var radio = new RadioButton
                {
                    Content = WindowsLauncher.DisplayName(mode),
                    GroupName = "EntryLaunchMode",
                    Tag = mode,
                    IsChecked = mode == preferred,
                    Margin = new Thickness(0, 0, 18, 8)
                };
                modeButtons.Add(radio);
                panel.Children.Add(radio);
            }
            AddField("Open with", panel);
        }

        if (kind == ShortcutKind.Files && existing is null && !copy)
        {
            // Browse assigns the same textbox as typing/paste, so both paths
            // use the actual Windows file association. A manual radio choice
            // remains until the target is changed again.
            var detect = detectFileMode ?? WindowsLauncher.DetectFileLaunchMode;
            _target.TextChanged += (_, _) =>
            {
                var target = _target.Text.Trim();
                var detected = Path.IsPathFullyQualified(target) && Path.HasExtension(target)
                    ? detect(target) : LaunchMode.Default;
                if (!LaunchModes.IsAllowed(kind, detected)) detected = LaunchMode.Default;
                var radio = modeButtons.First(x => x.Tag is LaunchMode mode && mode == detected);
                radio.IsChecked = true;
            };
        }

        AddButtons(() =>
        {
            var name = _name.Text.Trim();
            var target = _target.Text.Trim();
            if (name.Length == 0) throw new ArgumentException("Enter a name.");
            LaunchPlanner.ValidateTarget(kind, target);
            var arguments = kind == ShortcutKind.Applications && !string.IsNullOrWhiteSpace(_arguments.Text)
                ? _arguments.Text : null;
            LaunchPlanner.ValidateArguments(kind, target, arguments);
            var preferredMode = modeButtons.FirstOrDefault(x => x.IsChecked == true)?.Tag is LaunchMode chosen
                ? chosen : (LaunchMode?)null;
            Result = new Shortcut(copy ? Guid.NewGuid() : existing?.Id ?? Guid.NewGuid(), kind, name, _description.Text.Trim(),
                target, (_group.SelectedItem as GroupChoice)?.Id, PreferredMode: preferredMode, LaunchArguments: arguments,
                Tags: string.IsNullOrWhiteSpace(_tags.Text) ? null : _tags.Text.Trim(),
                ProtectedNotes: _notesLoaded && _notes.Text != _originalNotes
                    ? ShortcutNotesProtection.Protect(_notes.Text)
                    : existing?.ProtectedNotes);
        });
        Loaded += (_, _) =>
        {
            var input = isNew ? _target : _name;
            input.Focus();
            input.SelectAll();
        };
    }

    private void Browse(ShortcutKind kind)
    {
        string? selected;
        if (kind == ShortcutKind.Folders)
        {
            var dialog = new OpenFolderDialog { Title = "Choose a folder" };
            selected = dialog.ShowDialog(this) == true ? dialog.FolderName : null;
        }
        else if (kind == ShortcutKind.Applications)
            selected = BrowseFile("Applications and shortcuts (*.exe;*.lnk)|*.exe;*.lnk|Executables (*.exe)|*.exe|Windows shortcuts (*.lnk)|*.lnk",
                dereferenceLinks: false);
        else selected = BrowseFile("All files (*.*)|*.*");
        if (selected is null) return;
        _target.Text = selected;
        if (string.IsNullOrWhiteSpace(_name.Text))
        {
            _name.Text = SuggestName(kind, selected);
        }
    }

    internal static string SuggestName(ShortcutKind kind, string path)
    {
        var fileName = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        var name = kind is ShortcutKind.Files or ShortcutKind.Applications
            ? Path.GetFileNameWithoutExtension(fileName) : fileName;
        return !string.IsNullOrEmpty(name) ? name : !string.IsNullOrEmpty(fileName) ? fileName : path;
    }
}

internal sealed class StartMenuPicker : EditorWindow
{
    public StartMenuShortcut? Result { get; private set; }

    public StartMenuPicker(IReadOnlyList<StartMenuShortcut> shortcuts) : base("Choose from Start menu", 680)
    {
        var filter = new TextBox();
        var choices = new ComboBox { DisplayMemberPath = nameof(StartMenuShortcut.DisplayName), MaxDropDownHeight = 360 };
        var detail = new TextBlock { TextWrapping = TextWrapping.Wrap };
        detail.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        AddField("Filter by application name or folder", filter);
        AddField("Start menu shortcut", choices);
        AddField("Shortcut path", detail);

        void Refresh()
        {
            var query = filter.Text.Trim();
            choices.ItemsSource = shortcuts.Where(x => x.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            choices.SelectedIndex = choices.Items.Count > 0 ? 0 : -1;
        }

        choices.SelectionChanged += (_, _) =>
            detail.Text = (choices.SelectedItem as StartMenuShortcut)?.FilePath ?? "No matching shortcuts.";
        filter.TextChanged += (_, _) => Refresh();
        Refresh();
        AddButtons(() =>
        {
            if (choices.SelectedItem is not StartMenuShortcut selected)
                throw new InvalidOperationException("Select an application shortcut.");
            Result = selected;
        }, "Select");
        Loaded += (_, _) => filter.Focus();
    }
}

internal sealed record GroupChoice(Guid? Id, string Name)
{
    public static GroupChoice[] Build(IReadOnlyList<ShortcutGroup> groups, Guid? exclude = null)
    {
        var state = new LauncherState(groups, Array.Empty<Shortcut>());
        var items = groups.Where(x => exclude is not Guid id || !state.IsDescendant(x.Id, id))
            .Select(x => new GroupChoice(x.Id, state.GroupPath(x.Id)))
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var duplicateNames = items.GroupBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .Where(x => x.Count() > 1).Select(x => x.Key).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        return new[] { new GroupChoice(null, "Root (no group)") }
            .Concat(items.Select(x => duplicateNames.Contains(x.Name)
                ? x with { Name = x.Name + " [" + x.Id!.Value.ToString("N")[..8] + "]" } : x)).ToArray();
    }
}

internal sealed class GroupEditor : EditorWindow
{
    public ShortcutGroup? Result { get; private set; }

    public GroupEditor(ShortcutKind kind, ShortcutGroup? existing, IReadOnlyList<ShortcutGroup> groups, Guid? defaultParent)
        : base(existing is null ? "Add group" : "Edit group", 560)
    {
        var name = new TextBox { Text = existing?.Name ?? "" };
        var choices = GroupChoice.Build(groups, existing?.Id);
        var selectedParent = existing is not null ? existing.ParentId : defaultParent;
        var parent = new ComboBox
        {
            DisplayMemberPath = "Name", ItemsSource = choices,
            SelectedItem = choices.FirstOrDefault(x => x.Id == selectedParent) ?? choices[0]
        };
        AddField("Group name", name);
        AddField("Parent group", parent);
        AddButtons(() =>
        {
            var value = name.Text.Trim();
            if (value.Length == 0) throw new ArgumentException("Enter a group name.");
            var parentId = (parent.SelectedItem as GroupChoice)?.Id;
            Result = existing is null
                ? new ShortcutGroup(Guid.NewGuid(), kind, value, ParentId: parentId)
                : existing with { Name = value, ParentId = parentId };
        });
        Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
    }
}

internal sealed class SettingsEditor : EditorWindow
{
    private sealed record ZoomOption(int Percent, string Label);
    internal sealed record HotkeyOption(string Value, string Label);
    private readonly ComboBox _zoomChoice;

    internal override void ApplyZoom(int percent)
    {
        base.ApplyZoom(percent);
        _zoomChoice.SelectedValue = percent;
    }

    public SettingsEditor(LauncherSettings settings, Action<LauncherSettings> save,
        Action<int, bool>? previewTransparency = null) : base("BadWolfLauncher settings", 660)
    {
        var startWithWindows = new CheckBox
        {
            Content = "Start BadWolfLauncher automatically with Windows",
            IsChecked = settings.StartWithWindows
        };
        AddField("Startup", startWithWindows);

        var hideOnAltTab = new CheckBox
        {
            Name = "HideOnAltTabCheckBox",
            Content = "Hide launcher when pressing Alt+Tab",
            IsChecked = settings.HideOnAltTab,
            ToolTip = "Hide the main window to the tray when switching apps with Alt+Tab or Alt+Shift+Tab."
        };
        AddField("Window behavior", hideOnAltTab);

        var theme = new ComboBox
        {
            Name = "ThemeChoice",
            ItemsSource = Enum.GetValues<LauncherTheme>(),
            SelectedItem = settings.Theme
        };
        AddField("Appearance", theme);

        _zoomChoice = new ComboBox
        {
            Name = "ZoomChoice",
            ItemsSource = Enumerable.Range(0, (LauncherZoom.Maximum - LauncherZoom.Minimum) / LauncherZoom.Step + 1)
                .Select(index => LauncherZoom.Minimum + index * LauncherZoom.Step)
                .Select(percent => new ZoomOption(percent, $"{percent}%")).ToArray(),
            DisplayMemberPath = nameof(ZoomOption.Label),
            SelectedValuePath = nameof(ZoomOption.Percent),
            SelectedValue = settings.ZoomPercent,
            ToolTip = "Scale the interface. Ctrl+mouse wheel also changes zoom; Ctrl+0 resets it."
        };
        AddField("Interface scale", _zoomChoice);

        var transparency = new Slider
        {
            Name = "BackgroundTransparencySlider",
            Minimum = LauncherBackgroundTransparency.Minimum,
            Maximum = LauncherBackgroundTransparency.Maximum,
            Value = settings.BackgroundTransparencyPercent,
            SmallChange = 1,
            LargeChange = 10,
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            IsMoveToPointEnabled = true,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "0% is opaque; 100% is visually transparent. Only the main window background changes."
        };
        System.Windows.Automation.AutomationProperties.SetName(transparency, "Background transparency");
        var transparencyValue = new TextBlock
        {
            Name = "BackgroundTransparencyValue",
            Text = $"{(int)transparency.Value}%",
            Width = 52,
            Margin = new Thickness(12, 0, 0, 0),
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        var transparencyRow = new DockPanel();
        DockPanel.SetDock(transparencyValue, Dock.Right);
        transparencyRow.Children.Add(transparencyValue);
        transparencyRow.Children.Add(transparency);
        var clickThrough = new CheckBox
        {
            Name = "BackgroundClickThroughCheckBox",
            Content = "Allow click-through on transparent background",
            IsEnabled = settings.BackgroundTransparencyPercent == LauncherBackgroundTransparency.Maximum,
            IsChecked = LauncherBackgroundTransparency.AllowsClickThrough(
                settings.BackgroundTransparencyPercent, settings.AllowBackgroundClickThrough),
            Margin = new Thickness(0, 8, 0, 0),
            ToolTip = "Available at 100% transparency. Clicks in fully transparent areas go to the window behind the launcher."
        };
        void PreviewTransparency()
        {
            var percent = (int)Math.Round(transparency.Value);
            previewTransparency?.Invoke(percent, LauncherBackgroundTransparency.AllowsClickThrough(
                percent, clickThrough.IsChecked == true));
        }
        transparency.ValueChanged += (_, e) =>
        {
            var value = (int)Math.Round(e.NewValue);
            transparencyValue.Text = $"{value}%";
            clickThrough.IsEnabled = value == LauncherBackgroundTransparency.Maximum;
            if (!clickThrough.IsEnabled) clickThrough.IsChecked = false;
            PreviewTransparency();
        };
        clickThrough.Checked += (_, _) => PreviewTransparency();
        clickThrough.Unchecked += (_, _) => PreviewTransparency();

        var transparencyOptions = new StackPanel();
        transparencyOptions.Children.Add(transparencyRow);
        transparencyOptions.Children.Add(clickThrough);
        AddField("Background transparency", transparencyOptions);

        var ctrl = new CheckBox { Content = "Ctrl", IsChecked = settings.Hotkey.Ctrl, Margin = new Thickness(0, 0, 18, 0) };
        var alt = new CheckBox { Content = "Alt", IsChecked = settings.Hotkey.Alt, Margin = new Thickness(0, 0, 18, 0) };
        var shift = new CheckBox { Content = "Shift", IsChecked = settings.Hotkey.Shift, Margin = new Thickness(0, 0, 18, 0) };
        var win = new CheckBox { Content = "Win", IsChecked = settings.Hotkey.Win };
        var modifiers = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var item in new[] { ctrl, alt, shift, win }) modifiers.Children.Add(item);
        AddField("Global hotkey modifiers", modifiers);
        var keys = Enumerable.Range(0, 26).Select(x => ((char)('A' + x)).ToString())
            .Concat(Enumerable.Range(0, 10).Select(x => "D" + x))
            .Concat(Enumerable.Range(1, 24).Select(x => "F" + x))
            .Concat(new[] { "Space", "Tab", "Enter", "Escape", "Insert", "Delete", "Home", "End", "PageUp", "PageDown", "Left", "Right", "Up", "Down" })
            .Concat(new[] { nameof(Key.Oem3), nameof(Key.Oem7) })
            .ToArray();
        // OEM keys have multiple WPF enum aliases (Oem3/OemTilde,
        // Oem7/OemQuotes). Show one friendly option for each physical key.
        var savedKey = settings.Hotkey.Key;
        if (Enum.TryParse<Key>(savedKey, true, out var parsed))
        {
            if (parsed == Key.Oem3) savedKey = nameof(Key.Oem3);
            else if (parsed == Key.Oem7) savedKey = nameof(Key.Oem7);
        }
        var options = keys.Append(savedKey).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(value => new HotkeyOption(value, value switch
            {
                nameof(Key.Oem3) => "` / ~ (grave / tilde)",
                nameof(Key.Oem7) => "' / \" (apostrophe / quote)",
                _ => value
            })).ToArray();
        var key = new ComboBox
        {
            Name = "HotkeyChoice",
            ItemsSource = options,
            DisplayMemberPath = nameof(HotkeyOption.Label),
            SelectedValuePath = nameof(HotkeyOption.Value),
            SelectedValue = options.First(x => x.Value.Equals(savedKey, StringComparison.OrdinalIgnoreCase)).Value,
            ToolTip = "OEM punctuation keys depend on the active keyboard layout. Shift is configured separately above."
        };
        AddField("Global hotkey key", key);

        var modifierHotkey = new CheckBox
        {
            Content = "Also open with Ctrl+Alt+Win",
            IsChecked = settings.EnableModifierHotkey
        };
        AddField("Additional global shortcut", modifierHotkey);

        Fields.Children.Add(new TextBlock
        {
            Text = "External applications — leave blank for automatic detection.",
            FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 15)
        });
        var paths = new Dictionary<LaunchMode, TextBox>();
        foreach (var mode in new[] { LaunchMode.TotalCommander, LaunchMode.GitExtensions, LaunchMode.NotepadPlusPlus, LaunchMode.Firefox, LaunchMode.VisualStudio })
        {
            var box = new TextBox { Text = settings.ProgramPaths.GetValueOrDefault(mode, "") };
            paths.Add(mode, box);
            AddField(WindowsLauncher.DisplayName(mode) + " executable", BrowseRow(box, () =>
            {
                if (BrowseFile("Applications (*.exe)|*.exe") is string file) box.Text = file;
            }));
        }
        Fields.Children.Add(new TextBlock
        {
            Text = "Windows startup is enabled by default for the current user. Uncheck the startup option to disable it. The launcher remains in the tray after closing its main window.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 18)
        });

        AddButtons(() =>
        {
            var hotkey = new HotkeySettings
            {
                Key = key.SelectedValue as string ?? throw new ArgumentException("Choose a key."),
                Ctrl = ctrl.IsChecked == true,
                Alt = alt.IsChecked == true,
                Shift = shift.IsChecked == true,
                Win = win.IsChecked == true
            };
            var updated = new LauncherSettings
            {
                Hotkey = hotkey,
                Theme = theme.SelectedItem is LauncherTheme selectedTheme ? selectedTheme : settings.Theme,
                ZoomPercent = _zoomChoice.SelectedValue is int percent ? percent : settings.ZoomPercent,
                BackgroundTransparencyPercent = (int)Math.Round(transparency.Value),
                AllowBackgroundClickThrough = LauncherBackgroundTransparency.AllowsClickThrough(
                    (int)Math.Round(transparency.Value), clickThrough.IsChecked == true),
                EnableModifierHotkey = modifierHotkey.IsChecked == true,
                HideOnAltTab = hideOnAltTab.IsChecked == true,
                StartWithWindows = startWithWindows.IsChecked == true,
                WatchedProcesses = settings.WatchedProcesses
            };
            foreach (var (mode, box) in paths)
            {
                var value = box.Text.Trim();
                if (value.Length == 0) continue;
                var expanded = Environment.ExpandEnvironmentVariables(value);
                if (!Path.IsPathFullyQualified(expanded) || !LaunchPlanner.IsExecutable(expanded))
                    throw new ArgumentException("Choose an absolute executable (.exe) path for " + WindowsLauncher.DisplayName(mode) + ".");
                updated.ProgramPaths.Add(mode, value);
            }
            save(updated);
        });
    }
}
