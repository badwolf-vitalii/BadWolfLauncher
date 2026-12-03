using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using BadWolfLauncher.Core;
using BadWolfLauncher.Dialogs;
using BadWolfLauncher.Services;
using BadWolfLauncher.ViewModels;
using Forms = System.Windows.Forms;

namespace BadWolfLauncher;

public partial class MainWindow : Window, IDisposable
{
    private readonly MainViewModel _model;
    private readonly LaunchPlanner _planner;
    private readonly WindowsStartup _startup = new();
    private GlobalHotkey? _hotkey;
    private Forms.NotifyIcon? _tray;
    private Forms.ContextMenuStrip? _menu;
    private ListBox? _selectedList;
    private Guid? _lastClicked;
    private MouseButton? _lastButton;
    private bool _exiting;
    private bool _disposed;

    internal MainWindow(MainViewModel model)
    {
        _model = model;
        _planner = new LaunchPlanner(new WindowsLauncher(() => _model.Settings));
        InitializeComponent();
        DataContext = model;
        _model.Error += ShowError;
        _model.PropertyChanged += Model_PropertyChanged;
    }

    internal void InitializeBackground()
    {
        var handle = new WindowInteropHelper(this).EnsureHandle();
        var source = HwndSource.FromHwnd(handle) ?? throw new InvalidOperationException("The launcher window could not be initialized.");
        _hotkey = new GlobalHotkey(source, () => Dispatcher.BeginInvoke(new Action(ShowLauncher)));

        _menu = new Forms.ContextMenuStrip();
        _menu.Items.Add("Open BadWolfLauncher", null, (_, _) => Dispatcher.BeginInvoke(new Action(ShowLauncher)));
        _menu.Items.Add("Settings", null, (_, _) => Dispatcher.BeginInvoke(new Action(() => { ShowLauncher(); ShowSettings(); })));
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add("Exit", null, (_, _) => Dispatcher.BeginInvoke(new Action(ExitLauncher)));
        _tray = new Forms.NotifyIcon
        {
            Text = "BadWolfLauncher",
            Icon = System.Drawing.SystemIcons.Application,
            ContextMenuStrip = _menu,
            Visible = true
        };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) Dispatcher.BeginInvoke(new Action(ShowLauncher));
        };

        var warnings = new System.Collections.Generic.List<string>();
        try { _startup.SetEnabled(_model.Settings.StartWithWindows); }
        catch (Exception ex) { warnings.Add("Startup: " + ex.Message); }
        try { _hotkey.Register(_model.Settings.Hotkey); }
        catch (Exception ex) { warnings.Add("Hotkey: " + ex.Message); }
        if (warnings.Count != 0)
            _tray.ShowBalloonTip(8000, "BadWolfLauncher", string.Join("\n", warnings), Forms.ToolTipIcon.Warning);
    }

    private void ShowLauncher()
    {
        if (_exiting) return;
        var modal = OwnedWindows.Cast<Window>().FirstOrDefault(x => x.IsVisible);
        if (modal is not null) { modal.Activate(); return; }
        if (IsVisible) { Activate(); return; }
        _lastClicked = null;
        _lastButton = null;
        var bounds = Forms.Screen.FromPoint(Forms.Cursor.Position).Bounds;
        Show();
        var handle = new WindowInteropHelper(this).Handle;
        // SetWindowPos accepts physical pixels, which avoids WPF DIP conversion
        // errors when the launcher is opened on a different-DPI monitor.
        _ = SetWindowPos(handle, IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0200);
        Activate();
        Tabs.Focus();
    }

    private void HideLauncher()
    {
        _lastClicked = null;
        _lastButton = null;
        if (IsVisible) Hide();
    }

    private void ExitLauncher()
    {
        _exiting = true;
        System.Windows.Application.Current.Shutdown();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_exiting)
        {
            e.Cancel = true;
            HideLauncher();
        }
        base.OnClosing(e);
    }

    private void Model_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.VisibleGroups))
        {
            _selectedList = null;
            _lastClicked = null;
            _lastButton = null;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            HideLauncher();
            return;
        }

        var modifiers = Keyboard.Modifiers;

        if (e.Key == Key.F2 && modifiers == ModifierKeys.None &&
            _model.SelectedEntry is Shortcut entry)
        {
            e.Handled = true;
            if (!e.IsRepeat)
                EditShortcut(entry);
            return;
        }

        // Ctrl+number is intentional even when the name filter has focus.
        // Unmodified number keys must remain available for normal text input.
        if (modifiers != ModifierKeys.Control) return;
        var key = e.Key;
        var tab = key switch
        {
            Key.D1 or Key.NumPad1 => 0,
            Key.D2 or Key.NumPad2 => 1,
            Key.D3 or Key.NumPad3 => 2,
            Key.D4 or Key.NumPad4 => 3,
            _ => -1
        };
        if (tab >= 0)
        {
            _model.SelectedTab = tab;
            Tabs.Focus();
            e.Handled = true;
        }
    }

    private void Entries_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox list || !ReferenceEquals(e.Source, list)) return;
        if (list.SelectedItem is Shortcut entry)
        {
            var previous = _selectedList;
            _selectedList = list;
            if (previous is not null && previous != list) previous.SelectedItem = null;
            _model.SelectedEntry = entry;
        }
        else if (_selectedList == list)
        {
            _selectedList = null;
            _model.SelectedEntry = null;
        }
    }

    private void Entry_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem item || item.DataContext is not Shortcut entry) return;
        // WPF calculates ClickCount using the Windows timing and distance
        // thresholds. Check the target and button as well, so two different
        // rows or alternating mouse buttons never form a launch gesture.
        var launch = e.ClickCount == 2 && _lastClicked == entry.Id && _lastButton == e.ChangedButton;
        _lastClicked = entry.Id;
        _lastButton = e.ChangedButton;
        item.IsSelected = true;
        item.Focus();
        e.Handled = true;
        if (launch)
        {
            _lastClicked = null;
            _lastButton = null;
            if (entry.Kind == ShortcutKind.Websites && e.ChangedButton == MouseButton.Right) return;
            TryLaunch(entry, e.ChangedButton == MouseButton.Right);
        }
    }

    private void TryLaunch(Shortcut entry, bool elevated)
    {
        TryOperation(() =>
        {
            var plan = _planner.Create(entry, _model.CurrentMode, elevated);
            if (WindowsLauncher.Launch(plan)) HideLauncher();
        });
    }

    private void Add_Click(object sender, RoutedEventArgs e) => EditShortcut(null);
    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (_model.SelectedEntry is Shortcut entry) EditShortcut(entry);
    }

    private void EditShortcut(Shortcut? entry)
    {
        TryOperation(() =>
        {
            var dialog = new EntryEditor(_model.Kind, entry, _model.Groups) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.Result is Shortcut result)
                _model.SaveShortcut(result);
        });
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_model.SelectedEntry is not Shortcut entry) return;
        if (Confirm($"Remove the shortcut \"{entry.Name}\"?\nThe original target will not be deleted."))
            TryOperation(() => _model.RemoveShortcut(entry));
    }

    private void AddGroup_Click(object sender, RoutedEventArgs e) => EditGroup(null);
    private void RenameGroup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: GroupViewModel { Group: ShortcutGroup group } })
            EditGroup(group);
    }

    private void EditGroup(ShortcutGroup? group)
    {
        TryOperation(() =>
        {
            var dialog = new GroupEditor(group, _model.Groups) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.Result is string name)
            {
                // Use the current model's expansion state (the header's group
                // record can predate an expansion change).
                var existing = group is null ? null : _model.Groups.FirstOrDefault(x => x.Id == group.Id);
                _model.SaveGroup(existing is null
                    ? new ShortcutGroup(Guid.NewGuid(), _model.Kind, name)
                    : existing with { Name = name });
            }
        });
    }

    private void DeleteGroup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: GroupViewModel { Group: ShortcutGroup group } } &&
            Confirm($"Remove group \"{group.Name}\"?\nIts shortcuts will be moved to Ungrouped."))
            TryOperation(() => _model.RemoveGroup(group));
    }

    private void ClearFilter_Click(object sender, RoutedEventArgs e) => _model.Filter = "";
    private void Hide_Click(object sender, RoutedEventArgs e) => HideLauncher();
    private void Settings_Click(object sender, RoutedEventArgs e) => ShowSettings();

    private void ShowSettings()
    {
        if (OwnedWindows.Cast<Window>().Any(x => x.IsVisible)) return;
        TryOperation(() => new SettingsEditor(_model.Settings, ApplySettings) { Owner = this }.ShowDialog());
    }

    private void ApplySettings(LauncherSettings settings)
    {
        var hotkey = _hotkey ?? throw new InvalidOperationException("Hotkey service is unavailable.");
        var previous = hotkey.Active;
        var previousStartup = _startup.ReadRegistration();
        hotkey.Register(settings.Hotkey);
        var startupApplied = false;
        try
        {
            _startup.SetEnabled(settings.StartWithWindows);
            startupApplied = true;
            _model.SaveSettings(settings);
        }
        catch (Exception saveError)
        {
            // A settings change is not committed until both the Windows
            // registration and JSON persistence have succeeded.
            var restoreErrors = new System.Collections.Generic.List<Exception>();
            if (startupApplied)
            {
                try { _startup.RestoreRegistration(previousStartup); }
                catch (Exception ex) { restoreErrors.Add(ex); }
            }

            try
            {
                if (previous is null) hotkey.Clear();
                else hotkey.Register(previous);
            }
            catch (Exception ex) { restoreErrors.Add(ex); }

            if (restoreErrors.Count > 0)
                throw new InvalidOperationException("Settings could not be saved and some previous settings could not be restored. " +
                    saveError.Message + " " + string.Join(" ", restoreErrors.Select(x => x.Message)));
            throw;
        }
    }

    private bool Confirm(string message) => MessageBox.Show(this, message, "BadWolfLauncher",
        MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void TryOperation(Action action)
    {
        try { action(); }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private void ShowError(string message)
    {
        if (IsVisible) MessageBox.Show(this, message, "BadWolfLauncher", MessageBoxButton.OK, MessageBoxImage.Warning);
        else MessageBox.Show(message, "BadWolfLauncher", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _model.Error -= ShowError;
        _model.PropertyChanged -= Model_PropertyChanged;
        _hotkey?.Dispose();
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); }
        _menu?.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
